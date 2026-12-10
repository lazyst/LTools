using System.Diagnostics;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LTools.Core.Actions;
using LTools.Core.Storage;
using LTools.Features;
using LTools.Features.Units.Web;
using LTools.Native;

namespace LTools.Core.Ai;

/// <summary>
/// MCP 的桌面 / 进程 / 只读执行 / HTTP 试探工具。
/// </summary>
/// <remarks>
/// 这些工具只给 agent 取参数与验证，不提供任何写正式库的入口：
/// 读窗口 / 进程 / 单元结果都不改系统；HTTP 试探会真的发请求，所以与真跑共用
/// <see cref="AiSettings.AllowRealRun"/> 开关。
/// </remarks>
internal static partial class AiToolHandlers
{
    // ============ 桌面 ============

    /// <summary>列出顶层窗口（z 序），给 <c>window.*</c> / <c>ui.uia</c> / 截图取参数。</summary>
    public static Dictionary<string, object?> WindowsList(string? query, bool includeHidden, int limit,
        string? fields = null)
    {
        query = (query ?? "").Trim();
        limit = Math.Clamp(limit <= 0 ? 120 : limit, 1, 500);

        IntPtr foreground = Win32.GetForegroundWindow();
        var rows = new List<Dictionary<string, object?>>();

        Win32.EnumWindows((hwnd, _) =>
        {
            if (!includeHidden && !Win32.IsWindowVisible(hwnd)) return true;
            if (WindowFinder.IsCloaked(hwnd)) return true;

            string className = WindowFinder.GetClass(hwnd);
            if (className.Length == 0 || ForegroundApp.IsShellClassName(className)) return true;

            string title = WindowFinder.GetText(hwnd);
            string exe = WindowFinder.GetProcessName(hwnd);
            if (query.Length > 0
                && !title.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !exe.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !className.Contains(query, StringComparison.OrdinalIgnoreCase))
                return true;

            Win32.GetWindowThreadProcessId(hwnd, out uint pid);
            var (x, y, w, h) = WindowFinder.GetVisibleBounds(hwnd);

            rows.Add(new Dictionary<string, object?>
            {
                ["title"] = title,
                ["exe"] = exe,
                ["class"] = className,
                ["pid"] = pid,
                ["handle"] = hwnd.ToInt64(),
                ["foreground"] = hwnd == foreground,
                ["minimized"] = Win32.IsIconic(hwnd),
                ["bounds"] = new Dictionary<string, object?>
                {
                    ["left"] = x,
                    ["top"] = y,
                    ["width"] = w,
                    ["height"] = h,
                },
            });

            return rows.Count < limit;
        }, IntPtr.Zero);

        return new Dictionary<string, object?>
        {
            ["count"] = rows.Count,
            ["windows"] = rows.Select(row => SelectFields(row, fields)).ToList(),
        };
    }

    /// <summary>列出进程，给 <c>app.launch</c> / <c>app.process</c> / 窗口动作取进程名。</summary>
    public static Dictionary<string, object?> ProcessList(string? query, int limit, string? fields = null)
    {
        string needle = WindowFinder.NormalizeExe(query);
        limit = Math.Clamp(limit <= 0 ? 80 : limit, 1, 300);

        var all = new List<(string Name, int Pid, string Path, string Title)>();
        foreach (Process process in Process.GetProcesses())
        {
            using (process)
            {
                string name;
                try { name = process.ProcessName; }
                catch { continue; }

                if (needle.Length > 0 && !name.Contains(needle, StringComparison.OrdinalIgnoreCase))
                    continue;

                string path = "";
                try { path = process.MainModule?.FileName ?? ""; }
                catch { /* 受保护 / 已退出：路径拿不到就给空 */ }

                string title = "";
                try { title = process.MainWindowTitle; }
                catch { /* 同上 */ }

                all.Add((name, process.Id, path, title));
            }
        }

        var rows = all
            .OrderBy(row => row.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(row => row.Pid)
            .Take(limit)
            .Select(row => SelectFields(new Dictionary<string, object?>
            {
                ["name"] = row.Name,
                ["pid"] = row.Pid,
                ["path"] = row.Path.Length > 0 ? row.Path : null,
                ["title"] = row.Title.Length > 0 ? row.Title : null,
            }, fields))
            .ToList();

        return new Dictionary<string, object?>
        {
            ["count"] = rows.Count,
            ["total"] = all.Count,
            ["processes"] = rows,
        };
    }

    // ============ 只读执行 ============

    /// <summary>直接执行一个白名单里的只读单元，拿真实输出。</summary>
    public static Dictionary<string, object?> Probe(string key, JsonElement? inputs, string? draftId, int timeoutMs)
    {
        if (!AiSettings.Load().AllowRealRun)
            throw new AiToolException("real_run_disabled",
                "真跑没有启用：先在 设置 → 连接 → AI 助手 打开「允许 AI 真跑」。");

        if (AutomationRunner.IsRunning)
            throw new AiToolException("busy", "已有自动化正在运行，等它结束再试（只读执行不排队）");

        var values = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase);
        if (inputs is { ValueKind: JsonValueKind.Object } obj)
        {
            foreach (JsonProperty property in obj.EnumerateObject())
                values[property.Name] = JsonToValue(property.Value);
        }
        else if (inputs is { ValueKind: not JsonValueKind.Undefined and not JsonValueKind.Null })
        {
            throw new AiToolException("invalid_inputs", "inputs 必须是 JSON 对象：{\"参数名\": 值}");
        }

        string? resourceRoot = null;
        if (!string.IsNullOrWhiteSpace(draftId))
        {
            resourceRoot = DraftStore.FilesDir(draftId.Trim());
            if (!Directory.Exists(resourceRoot))
                throw new AiToolException("not_found", $"草稿不存在：{draftId}");
        }

        return AiProbe.Run(key, values, resourceRoot, timeoutMs);
    }

    // ============ HTTP 试探 ============

    private static readonly string[] HttpMethods = { "get", "post", "put", "patch", "delete" };

    /// <summary>发一次真实 HTTP 请求（受真跑开关），用来试探接口 / 登录态 / 响应形状。</summary>
    public static Dictionary<string, object?> Http(string? url, string? method, JsonElement? headers,
        string? body, string? contentType, int maxChars, int maxBytes, int timeoutMs)
    {
        string address = (url ?? "").Trim();
        if (!Uri.TryCreate(address, UriKind.Absolute, out Uri? uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new AiToolException("invalid_url",
                $"地址要写成完整的 http(s)://…（当前：{address}）");

        string verb = string.IsNullOrWhiteSpace(method) ? "get" : method.Trim().ToLowerInvariant();
        if (!HttpMethods.Contains(verb))
            throw new AiToolException("invalid_method", $"未知方法：{method}（只能是 get/post/put/patch/delete）");

        Dictionary<string, string> requestHeaders = ParseHeaders(headers);
        maxChars = Math.Clamp(maxChars <= 0 ? 4000 : maxChars, 200, 20_000);
        maxBytes = Math.Clamp(maxBytes <= 0 ? 256 * 1024 : maxBytes, 1024, 4 * 1024 * 1024);
        timeoutMs = Math.Clamp(timeoutMs <= 0 ? 30_000 : timeoutMs, 1_000, 120_000);

        if (!AiSettings.Load().AllowRealRun)
            throw new AiToolException("real_run_disabled",
                "真跑没有启用：先在 设置 → 连接 → AI 助手 打开「允许 AI 真跑」。");

        using var request = new HttpRequestMessage(new HttpMethod(verb.ToUpperInvariant()), uri);
        string content = body ?? "";
        if (verb != "get" && content.Length > 0)
        {
            var payload = new ByteArrayContent(Encoding.UTF8.GetBytes(content));
            string type = string.IsNullOrWhiteSpace(contentType) ? "application/json" : contentType.Trim();
            try { payload.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse(type); }
            catch (FormatException)
            {
                throw new AiToolException("invalid_headers", $"内容类型写错了：{type}");
            }
            request.Content = payload;
        }

        WebRequestUnit.ApplyHeaderMap(request, requestHeaders);

        using var cts = new CancellationTokenSource(timeoutMs);
        long started = Environment.TickCount64;
        try
        {
            using HttpResponseMessage response = WebRequestUnit.Client.Send(
                request, HttpCompletionOption.ResponseHeadersRead, cts.Token);

            byte[] bytes = ReadAtMost(response, maxBytes, cts.Token, out bool more);
            string text = WebRequestUnit.Decode(bytes, "auto", response);
            bool truncated = more || text.Length > maxChars;
            if (text.Length > maxChars) text = text[..maxChars] + "…";

            JsonNode? json = null;
            if (!truncated)
            {
                try { json = JsonNode.Parse(text); }
                catch (JsonException) { /* 不是 JSON：给 null，不报错 */ }
            }

            return new Dictionary<string, object?>
            {
                ["status"] = (int)response.StatusCode,
                ["ok"] = response.IsSuccessStatusCode,
                ["headers"] = ResponseHeaders(response),
                ["size"] = bytes.Length,
                ["totalBytes"] = response.Content.Headers.ContentLength,
                ["text"] = text,
                ["truncated"] = truncated,
                ["json"] = json,
                ["elapsedMs"] = Environment.TickCount64 - started,
            };
        }
        catch (OperationCanceledException)
        {
            throw new AiToolException("timeout", $"请求超时（{timeoutMs} ms）：{address}");
        }
        catch (HttpRequestException ex)
        {
            throw new AiToolException("request_failed", $"请求失败：{ex.Message}（{address}）");
        }
        catch (IOException ex)
        {
            throw new AiToolException("request_failed", $"读取响应失败：{ex.Message}（{address}）");
        }
    }

    /// <summary>最多读 <paramref name="maxBytes"/> 字节；<paramref name="more"/> 表示响应体还没完。</summary>
    private static byte[] ReadAtMost(HttpResponseMessage response, int maxBytes, CancellationToken token,
        out bool more)
    {
        using Stream stream = response.Content.ReadAsStream(token);
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[16 * 1024];
        more = false;

        while (buffer.Length < maxBytes)
        {
            int want = (int)Math.Min(chunk.Length, maxBytes - buffer.Length);
            int read = stream.Read(chunk, 0, want);
            if (read <= 0) return buffer.ToArray();
            buffer.Write(chunk, 0, read);
        }

        more = stream.ReadByte() >= 0;
        return buffer.ToArray();
    }

    private static Dictionary<string, string> ParseHeaders(JsonElement? headers)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (headers is not { } element) return result;
        if (element.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) return result;
        if (element.ValueKind != JsonValueKind.Object)
            throw new AiToolException("invalid_headers", "headers 必须是 JSON 对象：{\"名字\": \"值\"}");

        foreach (JsonProperty property in element.EnumerateObject())
        {
            string name = property.Name.Trim();
            if (!IsHeaderName(name))
                throw new AiToolException("invalid_headers", $"请求头名字不合法：{property.Name}");

            string value = property.Value.ValueKind == JsonValueKind.String
                ? property.Value.GetString() ?? ""
                : property.Value.GetRawText();
            if (value.Contains('\r') || value.Contains('\n'))
                throw new AiToolException("invalid_headers", $"请求头「{name}」的值不能换行");

            result[name] = value;
        }

        return result;
    }

    private static bool IsHeaderName(string name)
    {
        if (name.Length == 0) return false;
        foreach (char c in name)
        {
            if (!char.IsLetterOrDigit(c) && "!#$%&'*+-.^_`|~".IndexOf(c) < 0) return false;
        }
        return true;
    }

    private static Dictionary<string, object?> ResponseHeaders(HttpResponseMessage response)
    {
        var result = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, IEnumerable<string>> header in response.Headers)
            result[header.Key] = string.Join(", ", header.Value);
        foreach (KeyValuePair<string, IEnumerable<string>> header in response.Content.Headers)
            result[header.Key] = string.Join(", ", header.Value);
        return result;
    }
}
