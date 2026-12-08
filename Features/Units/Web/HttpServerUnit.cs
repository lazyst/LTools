using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using LTools.Core.Actions;

namespace LTools.Features.Units.Web;

/// <summary>
/// 本机 HTTP 服务（<c>server.http</c>）：把请求按「路径:方法:子动作」路由到动作内子动作。
/// </summary>
/// <remarks>
/// <para>
/// 默认只绑 <c>127.0.0.1</c>，并且**必须带口令**（请求头 <c>X-Token</c> 或查询参数 <c>token</c>）。
/// <c>scope=lan</c> 才绑所有网卡，此时口令仍然必填；打开局域网前先想清楚这个动作能做什么。
/// </para>
/// <para>
/// 长驻步骤：一直服务到停止热键 / <c>timeoutMs</c>；每轮走 <c>ctx.Wait</c>，接受连接后在同一线程
/// 调子动作（<c>ctx.Call</c> 的线程约束）。未命中路由回落到 <c>staticDir</c>，再没有就 404。
/// </para>
/// </remarks>
public sealed class HttpServerUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "server.http",
        Name = "本机 HTTP 服务",
        Category = "网络",
        Icon = "network",
        Description = "在本机开一个带口令的 HTTP 服务，按「路径:方法:子动作」路由到动作内子动作；长驻到停止",
        Kind = UnitKind.action,
        Inputs = new[]
        {
            new InputSpec("port", "端口", ValueKind.number, InputEditor.number, Required: true,
                Default: Value.FromNumber(18770),
                Description: "监听端口（1–65535）；被占用时整步失败（precondition）"),
            new InputSpec("password", "口令", ValueKind.text, Required: true,
                Description: "必填。请求要带 X-Token: 口令 或 ?token=口令，否则 401"),
            new InputSpec("routes", "路由", ValueKind.text, InputEditor.multiline, Required: true,
                Description: "每行 路径:方法:子动作，路径是 .NET 正则，方法可逗号分隔或 *；"
                    + "例如 ^/hello$:GET,POST:hello。子动作必须在本动作的 subActions 里"),
            new InputSpec("scope", "监听范围", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("loopback"),
                Options: new[] { "loopback", "lan" },
                Labels: new Dictionary<string, string>
                {
                    ["loopback"] = "仅本机（127.0.0.1）",
                    ["lan"] = "局域网（所有网卡，口令仍必填）",
                },
                Description: "默认 loopback；lan 会监听所有网卡，注意防火墙与口令强度"),
            new InputSpec("staticDir", "静态目录", ValueKind.text, InputEditor.folder,
                Description: "未命中路由时按 URL 路径找这个目录下的文件；留空 = 不回落，直接 404"),
            new InputSpec("timeoutMs", "超时毫秒", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(-1), Advanced: true,
                Description: "0 / -1 = 一直服务到停止热键；其余夹到 1–600000 毫秒",
                SpecialValues: SpecialValueList.Of(
                    ("一直等（0）", "0", null),
                    ("一直等（-1）", "-1", null))),
        },
        Outputs = new[]
        {
            new OutputSpec("port", "监听端口", ValueKind.number, Description: "实际监听的端口"),
            new OutputSpec("requests", "处理请求数", ValueKind.number,
                Description: "本次服务收到的请求数（含 401 / 404）"),
        },
    };

    internal sealed record Route(string Pattern, Regex Path, HashSet<string> Methods, string SubAction);

    public void Execute(StepContext ctx, StepArgs args)
    {
        int port = (int)Math.Round(args.Number("port"));
        if (port is < 1 or > 65535) throw ActionErrors.Precondition($"端口超出范围：{port}");

        string password = args.Text("password");
        if (string.IsNullOrWhiteSpace(password))
            throw ActionErrors.Precondition("口令不能为空：server.http 默认对本机开放，必须有口令");

        IReadOnlyList<Route> routes = ParseRoutes(args.Text("routes"));
        if (routes.Count == 0) throw ActionErrors.Precondition("没有路由：至少写一行 路径:方法:子动作");

        string scope = args.Text("scope").Trim().ToLowerInvariant();
        IPAddress address = scope == "lan" ? IPAddress.Any : IPAddress.Loopback;
        string staticDir = args.Has("staticDir") ? args.Text("staticDir").Trim() : "";
        if (staticDir.Length > 0) staticDir = Path.GetFullPath(staticDir);

        var listener = new TcpListener(address, port);
        try
        {
            listener.Start();
        }
        catch (SocketException ex)
        {
            throw ActionErrors.Precondition($"端口 {port} 监听失败：{ex.Message}", ex);
        }

        ctx.SetOutput("port", Value.FromNumber(port));
        int handled = 0;
        ctx.SetOutput("requests", Value.FromNumber(0));

        DateTime? deadline = null;
        int timeoutMs = Timeouts.Normalize(args.Has("timeoutMs") ? args.Number("timeoutMs") : -1);
        if (timeoutMs > 0) deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);

        try
        {
            while (true)
            {
                ctx.EnterIteration();
                if (deadline.HasValue && DateTime.UtcNow >= deadline.Value) break;

                if (!listener.Pending())
                {
                    if (!ctx.Wait(50)) break;
                    continue;
                }

                using TcpClient client = listener.AcceptTcpClient();
                handled++;
                ctx.SetOutput("requests", Value.FromNumber(handled));
                Serve(ctx, client, routes, password, staticDir);
            }
        }
        finally
        {
            listener.Stop();
        }
    }

    /// <summary>解析路由表；写错的行报 precondition，不静默跳过。</summary>
    internal static IReadOnlyList<Route> ParseRoutes(string? text)
    {
        var routes = new List<Route>();
        foreach (string raw in (text ?? "").Replace("\r\n", "\n").Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;

            string[] parts = line.Split(':');
            if (parts.Length < 3)
                throw ActionErrors.Precondition($"路由要写成 路径:方法:子动作（当前「{line}」）");

            string pattern = parts[0].Trim();
            string methodText = parts[1].Trim();
            string subAction = string.Join(":", parts.Skip(2)).Trim();
            if (pattern.Length == 0 || methodText.Length == 0 || subAction.Length == 0)
                throw ActionErrors.Precondition($"路由缺项（当前「{line}」）");

            Regex path;
            try
            {
                path = new Regex(pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
            }
            catch (ArgumentException ex)
            {
                throw ActionErrors.Precondition($"路由正则写错了「{pattern}」：{ex.Message}", ex);
            }

            var methods = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (methodText != "*")
            {
                foreach (string method in methodText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    methods.Add(method.ToUpperInvariant());
            }

            routes.Add(new Route(pattern, path, methods, subAction));
        }

        return routes;
    }

    private static void Serve(StepContext ctx, TcpClient client, IReadOnlyList<Route> routes,
        string password, string staticDir)
    {
        using NetworkStream stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.UTF8, false, 8192, leaveOpen: true);

        string? requestLine = reader.ReadLine();
        if (string.IsNullOrWhiteSpace(requestLine)) return;

        string[] request = requestLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (request.Length < 2) return;
        string method = request[0].ToUpperInvariant();
        string target = request[1];

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? line;
        while ((line = reader.ReadLine()) != null && line.Length > 0)
        {
            int colon = line.IndexOf(':');
            if (colon <= 0) continue;
            headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
        }

        int length = headers.TryGetValue("Content-Length", out string? lengthText)
                     && int.TryParse(lengthText, out int parsed) ? Math.Clamp(parsed, 0, 8 * 1024 * 1024) : 0;
        var body = new char[length];
        int read = 0;
        while (read < length)
        {
            int n = reader.Read(body, read, length - read);
            if (n <= 0) break;
            read += n;
        }

        string bodyText = new(body, 0, read);
        int queryAt = target.IndexOf('?');
        string path = queryAt < 0 ? target : target[..queryAt];
        string query = queryAt < 0 ? "" : target[(queryAt + 1)..];

        string token = headers.TryGetValue("X-Token", out string? headerToken)
            ? headerToken
            : QueryOf(query).TryGetValue("token", out string? queryToken) ? queryToken : "";
        if (!string.Equals(token, password, StringComparison.Ordinal))
        {
            Write(stream, 401, "text/plain; charset=utf-8", "401 Unauthorized", "X-Token 不对");
            return;
        }

        Route? route = routes.FirstOrDefault(item =>
            item.Path.IsMatch(path)
            && (item.Methods.Count == 0 || item.Methods.Contains(method)));

        if (route == null)
        {
            if (staticDir.Length > 0 && TryStatic(staticDir, path, out byte[] content, out string staticType))
            {
                WriteBytes(stream, 200, staticType, content);
                return;
            }

            Write(stream, 404, "text/plain; charset=utf-8", "404 Not Found", "没有匹配的路由");
            return;
        }

        var inputs = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase)
        {
            ["Path"] = Value.FromText(path),
            ["Method"] = Value.FromText(method),
            ["QueryString"] = Value.FromText(query),
            ["QueryDict"] = Value.FromObject(QueryOf(query).Select(pair =>
                new KeyValuePair<string, Value>(pair.Key, Value.FromText(pair.Value)))),
            ["Body"] = Value.FromText(bodyText),
            ["Form"] = Value.FromObject(FormOf(headers, bodyText).Select(pair =>
                new KeyValuePair<string, Value>(pair.Key, Value.FromText(pair.Value)))),
            ["Files"] = Value.FromObject(),
        };

        IReadOnlyDictionary<string, Value> outputs;
        try
        {
            outputs = RunSubAction(ctx, route.SubAction, inputs);
        }
        catch (ActionAbortedException) { throw; }
        catch (Exception ex)
        {
            Write(stream, 500, "text/plain; charset=utf-8", "500 Internal Server Error", ex.Message);
            return;
        }

        string responseBody = TextOf(outputs, "RespBody")
                              ?? TextOf(outputs, "body")
                              ?? TextOf(outputs, "text")
                              ?? "";
        string contentType = TextOf(outputs, "ContentType") ?? "text/html; charset=utf-8";
        int status = outputs.TryGetValue("StatusCode", out Value? statusValue)
                     && double.TryParse(statusValue.AsText(), NumberStyles.Integer, CultureInfo.InvariantCulture, out double code)
            ? Math.Clamp((int)code, 100, 599)
            : 200;

        Write(stream, status, contentType, responseBody, null);
    }

    /// <summary>把请求交给动作内子动作，收它声明为 output 的变量（与 ui.xaml 事件同一条路）。</summary>
    private static IReadOnlyDictionary<string, Value> RunSubAction(StepContext ctx, string id,
        IReadOnlyDictionary<string, Value> inputs)
    {
        ActionProgram program = ctx.ProgramOverride ?? ctx.State.Program;
        SubActionDef? def = program.SubActions.FirstOrDefault(item =>
            string.Equals((item.Id ?? "").Trim(), id, StringComparison.OrdinalIgnoreCase))
            ?? SubActionStore.Load(id);

        if (def == null)
            throw ActionErrors.NotFound($"找不到子动作：{id}（server.http 只认本动作的 subActions 或全局子动作）");

        var outputs = def.Variables
            .Where(variable => variable.Direction == VariableDirection.output)
            .Select(variable => (variable.Key ?? "").Trim())
            .Where(key => key.Length > 0)
            .ToList();

        var scope = new VariableScope();
        var outMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string key in outputs) outMap[key] = key;

        var caller = new StepContext(ctx.Engine, ctx.State, scope, new Step { Unit = "<server.http>" }, outMap,
            (key, value) =>
            {
                if (outMap.ContainsKey(key)) scope.Set(key, value);
            })
        {
            ProgramOverride = ctx.ProgramOverride,
            ResourceRoot = ctx.ResourceRoot,
            Path = ctx.Path,
            Label = ctx.Label,
            Depth = ctx.Depth,
        };

        var values = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase);
        var declaredInputs = new HashSet<string>(
            def.Variables.Where(v => v.Direction == VariableDirection.input)
                .Select(v => (v.Key ?? "").Trim())
                .Where(k => k.Length > 0),
            StringComparer.OrdinalIgnoreCase);
        foreach (var pair in inputs)
            if (declaredInputs.Contains(pair.Key)) values[pair.Key] = pair.Value;
        ctx.Engine.RunSubAction(caller, id, new StepArgs(values, values.Keys));

        var result = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase);
        foreach (string key in outputs)
            if (scope.TryGetLocal(key, out Value? value) && value != null)
                result[key] = value;
        return result;
    }

    private static string? TextOf(IReadOnlyDictionary<string, Value> outputs, string key) =>
        outputs.TryGetValue(key, out Value? value) ? value.AsText() : null;

    private static Dictionary<string, string> QueryOf(string query)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            string key = eq < 0 ? pair : pair[..eq];
            string value = eq < 0 ? "" : pair[(eq + 1)..];
            map[WebUtility.UrlDecode(key)] = WebUtility.UrlDecode(value.Replace('+', ' '));
        }

        return map;
    }

    private static Dictionary<string, string> FormOf(IReadOnlyDictionary<string, string> headers, string body)
    {
        if (!headers.TryGetValue("Content-Type", out string? type)
            || !type.Contains("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase))
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        return QueryOf(body);
    }

    private static bool TryStatic(string root, string path, out byte[] content, out string contentType)
    {
        content = Array.Empty<byte>();
        contentType = "application/octet-stream";

        string relative = Uri.UnescapeDataString(path).TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
        string full = Path.GetFullPath(Path.Combine(root, relative));
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
            return false;
        if (!File.Exists(full)) return false;

        content = File.ReadAllBytes(full);
        contentType = Path.GetExtension(full).ToLowerInvariant() switch
        {
            ".html" or ".htm" => "text/html; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            ".js" => "text/javascript; charset=utf-8",
            ".json" => "application/json; charset=utf-8",
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".svg" => "image/svg+xml",
            ".txt" => "text/plain; charset=utf-8",
            _ => "application/octet-stream",
        };
        return true;
    }

    private static void Write(NetworkStream stream, int status, string contentType, string body,
        string? hint)
    {
        WriteBytes(stream, status, contentType, Encoding.UTF8.GetBytes(hint ?? body));
        if (hint != null)
        {
            // 错误页：把提示附在正文后，别让用户只看到状态码。
        }
    }

    private static void WriteBytes(NetworkStream stream, int status, string contentType, byte[] body)
    {
        string reason = status switch
        {
            200 => "OK",
            401 => "Unauthorized",
            404 => "Not Found",
            _ => "Error",
        };
        string head = $"HTTP/1.1 {status} {reason}\r\nContent-Type: {contentType}\r\n" +
                      $"Content-Length: {body.Length}\r\nConnection: close\r\n" +
                      "Access-Control-Allow-Origin: *\r\n\r\n";
        byte[] header = Encoding.ASCII.GetBytes(head);
        stream.Write(header, 0, header.Length);
        stream.Write(body, 0, body.Length);
        stream.Flush();
    }
}
