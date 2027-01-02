using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.XPath;
using HtmlAgilityPack;
using LTools.Core.Actions;
using LTools.Features.Units.Files;

namespace LTools.Features.Units.Web;

/// <summary>
/// 网络模块（单段模块名 <c>web</c>）：用默认浏览器打开网址、HTTP 请求、下载文件、
/// HTML 提取。本机长期服务 <c>server.http</c> 仍是独立例外。
/// </summary>
public sealed class WebModuleUnit : IStepUnit
{
    private static readonly string[] Methods = { "get", "post", "put", "patch", "delete" };
    private static readonly string[] Charsets = { "auto", "utf8", "gbk" };

    private static readonly ActionErrorKind[] OpenFailures =
    {
        ActionErrorKind.unknown, ActionErrorKind.precondition,
    };

    private static readonly ActionErrorKind[] RequestFailures =
    {
        ActionErrorKind.unknown, ActionErrorKind.precondition, ActionErrorKind.timeout,
    };

    private static readonly ActionErrorKind[] DownloadFailures =
    {
        ActionErrorKind.unknown, ActionErrorKind.precondition, ActionErrorKind.timeout, ActionErrorKind.notFound,
    };

    private static readonly ActionErrorKind[] HtmlFailures =
    {
        ActionErrorKind.unknown, ActionErrorKind.precondition,
    };

    private static string Ex(string op, params (string Key, string Json)[] args)
    {
        var sb = new StringBuilder();
        sb.Append("{\"name\":\"").Append(op)
            .Append("\",\"steps\":[{\"unit\":\"web\",\"in\":{\"operation\":\"").Append(op).Append('"');
        foreach ((string key, string json) in args)
            sb.Append(",\"").Append(key).Append("\":").Append(json);
        sb.Append("}}]}");
        return sb.ToString();
    }

    /// <summary>共享连接池；下载复用同一个客户端，不另建网络栈。</summary>
    internal static readonly HttpClient Client = CreateClient();

    public UnitSpec Spec { get; } = new()
    {
        Key = "web",
        Name = "网络",
        Category = "网络与浏览器",
        Icon = "globe",
        Description = "用浏览器打开网址 / 发 HTTP 请求 / 下载文件 / 用 XPath 提取 HTML",
        Kind = UnitKind.action,
        DefaultOperation = "html",
        Operations = new[]
        {
            new OperationSpec(
                "open", "用浏览器打开网址", new[] { "url" }, new[] { "url" },
                UnitKind.action, RequiresHuman: false, OpenFailures, Probeable: false,
                new[] { "打开网址", "浏览器", "open" },
                "用系统默认浏览器打开一个网址；只打开、不读取内容",
                Ex("open", ("url", "\"https://example.com\""))),
            new OperationSpec(
                "request", "HTTP 请求",
                new[] { "url", "method", "body", "contentType", "headers", "cookies", "saveTo", "charset", "timeoutMs" },
                new[] { "text", "status", "ok", "json", "file", "size", "setCookies" },
                UnitKind.action, RequiresHuman: false, RequestFailures, Probeable: false,
                new[] { "HTTP", "请求", "接口", "request" },
                "发 HTTP 请求；返回文本 / 状态码 / Set-Cookie，JSON 顺手解析，也能存成文件",
                Ex("request", ("url", "\"https://example.com\""), ("method", "\"get\""))),
            new OperationSpec(
                "download", "下载文件",
                new[] { "url", "savePath", "saveName", "headers", "cookie", "autoRename", "timeoutMs" },
                new[] { "file", "size", "md5", "etag", "found" },
                UnitKind.action, RequiresHuman: false, DownloadFailures, Probeable: false,
                new[] { "下载", "文件", "download" },
                "把网址下载成文件（流式写盘，不占内存）；顺手算 MD5、回传 ETag，重名可自动改名",
                Ex("download", ("url", "\"https://example.com/a.bin\""), ("savePath", "\"downloads\""))),
            new OperationSpec(
                "html", "HTML 提取", new[] { "html", "xpath", "attribute" },
                new[] { "value", "list", "count", "text", "found" },
                UnitKind.pure, RequiresHuman: false, HtmlFailures, Probeable: true,
                new[] { "HTML", "XPath", "提取", "html" },
                "用 XPath 从 HTML 里提取文本 / 属性；没命中只是 found=false，语法错是 precondition",
                Ex("html", ("html", "\"<p>hi</p>\""), ("xpath", "\"//p\""))),
        },
        Inputs = new[]
        {
            new InputSpec("url", "网址 / 地址", ValueKind.text, InputEditor.text, Required: true,
                Description: "完整网址，如 https://example.com；可写 ${变量}，open 也支持 mailto: 等系统协议"),
            new InputSpec("method", "方法", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("get"), Options: Methods,
                Labels: new Dictionary<string, string>
                {
                    ["get"] = "GET 取",
                    ["post"] = "POST 提交",
                    ["put"] = "PUT 覆盖",
                    ["patch"] = "PATCH 局部改",
                    ["delete"] = "DELETE 删除",
                },
                Description: "GET / POST / PUT / PATCH / DELETE"),
            new InputSpec("body", "请求体", ValueKind.text, InputEditor.multiline,
                Description: "JSON / 表单原文；GET 不带请求体"),
            new InputSpec("contentType", "内容类型", ValueKind.text,
                Default: Value.FromText("application/json"),
                Description: "请求体的 Content-Type；表单用 application/x-www-form-urlencoded"),
            new InputSpec("headers", "请求头", ValueKind.text, InputEditor.multiline,
                Description: "每行一条，写成「名字: 值」，如 Authorization: Bearer xxx"),
            new InputSpec("cookies", "Cookie", ValueKind.text, InputEditor.multiline,
                Description: "要带的 Cookie，写成 a=1; b=2；留空 = 不带。与「请求头」里的 Cookie 只用一处"),
            new InputSpec("saveTo", "存成文件", ValueKind.text, InputEditor.file,
                Description: "请求：填了就边下边写文件，响应文本输出为空；留空 = 读进内存",
                SpecialValues: SpecialValueList.Of(("读进内存", "", null))),
            new InputSpec("charset", "响应字符集", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("auto"), Options: Charsets, Advanced: true,
                Description: "自动 = 按响应头；中文站点没声明字符集时手选 GBK"),
            new InputSpec("timeoutMs", "超时毫秒", ValueKind.number, InputEditor.number, Advanced: true,
                Description: "请求默认 30000、下载默认 60000；1000–600000，按停止热键可以更早中断"),
            new InputSpec("savePath", "存到目录", ValueKind.text, InputEditor.folder, Required: true,
                Description: "下载到哪个文件夹；相对路径按 LTools 目录解析"),
            new InputSpec("saveName", "文件名", ValueKind.text,
                Description: "留空 = 按响应头 Content-Disposition 或网址最后一段推断；只取文件名，不会逃出目录"),
            new InputSpec("cookie", "Cookie", ValueKind.text,
                Description: "下载时整条 Cookie 值；留空不设置"),
            new InputSpec("autoRename", "重名自动改名", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(true),
                Description: "目标已存在时追加 (1) / (2)；关掉 = 直接覆盖"),
            new InputSpec("html", "HTML", ValueKind.text, InputEditor.multiline, Required: true,
                Description: "HTML 文本；一般填「HTTP 请求」的响应文本 ${text}",
                Language: CodeLanguage.html),
            new InputSpec("xpath", "XPath", ValueKind.text, Required: true,
                Description: "如 //a、//div[@class='item']；语法错才报错，没命中只是 found = false"),
            new InputSpec("attribute", "取属性", ValueKind.text,
                Description: "填了就取这个属性的值（如 href）；留空 = 取节点文本（自动解 HTML 实体）",
                SpecialValues: SpecialValueList.Of(("节点文本", "", null))),
        },
        Outputs = new[]
        {
            new OutputSpec("url", "实际网址", ValueKind.text, "url",
                Description: "实际打开的网址；打不开时本步直接失败"),
            new OutputSpec("text", "响应文本", ValueKind.text, "response",
                Description: "响应体文本；存成文件时为空；HTML 提取时是全部命中按行拼接"),
            new OutputSpec("status", "状态码", ValueKind.number, "status",
                Description: "HTTP 状态码（200 / 404 / 500…）"),
            new OutputSpec("ok", "成功", ValueKind.@bool,
                Description: "状态码是 2xx"),
            new OutputSpec("json", "JSON", ValueKind.@object,
                Description: "响应能解析成 JSON 时的对象（用 .成员 取值）；否则是空对象"),
            new OutputSpec("file", "文件", ValueKind.text,
                Description: "存成文件 / 下载后的完整路径"),
            new OutputSpec("size", "字节数", ValueKind.number,
                Description: "响应体或下载内容的字节数"),
            new OutputSpec("setCookies", "响应 Cookie", ValueKind.list,
                Description: "响应的 Set-Cookie，每行一条（原样，含属性）；没有时是空列表"),
            new OutputSpec("md5", "MD5", ValueKind.text, "downloadMd5",
                Description: "下载文件内容的 MD5（小写十六进制）"),
            new OutputSpec("etag", "ETag", ValueKind.text,
                Description: "下载响应头里的 ETag；服务器没给就为空"),
            new OutputSpec("found", "下载成功", ValueKind.@bool, "downloadFound",
                Description: "下载写盘完成为真；失败直接抛错"),
            new OutputSpec("value", "第一个", ValueKind.text, "htmlValue",
                Description: "HTML 提取第一个命中的文本；没命中为空"),
            new OutputSpec("list", "全部", ValueKind.list, "htmlList",
                Description: "HTML 提取全部命中的文本列表"),
            new OutputSpec("count", "数量", ValueKind.number, "htmlCount",
                Description: "HTML 命中节点数量"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string op = args.Text("operation").Trim().ToLowerInvariant();
        switch (op)
        {
            case "open": OpenUrl(ctx, args); break;
            case "request": Request(ctx, args); break;
            case "download": Download(ctx, args); break;
            case "html": HtmlExtract(ctx, args); break;
            default: throw new ActionException($"未知网络操作：{op}");
        }
    }

    // ============ open ============

    private static void OpenUrl(StepContext ctx, StepArgs args)
    {
        string url = args.Text("url").Trim();
        if (url.Length == 0) throw new ActionException("网址为空");
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        ctx.SetOutput("url", Value.FromText(url));
    }

    // ============ request ============

    private static void Request(StepContext ctx, StepArgs args)
    {
        string url = args.Text("url").Trim();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new ActionException($"地址要写成完整的 http(s)://…（当前：{url}）");

        string method = args.Text("method").Trim().ToLowerInvariant();
        if (!Methods.Contains(method)) throw new ActionException($"未知方法：{method}");

        int timeoutMs = (int)Math.Clamp(
            args.Has("timeoutMs") ? args.Number("timeoutMs") : 30_000, 1000, 600_000);
        string saveTo = args.Text("saveTo").Trim();

        using var request = new HttpRequestMessage(new HttpMethod(method.ToUpperInvariant()), uri);
        string body = args.Text("body");
        if (method != "get" && body.Length > 0)
        {
            var content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
            string type = args.Text("contentType").Trim();
            if (type.Length == 0) type = "application/json";
            try
            {
                content.Headers.ContentType = MediaTypeHeaderValue.Parse(type);
            }
            catch (FormatException)
            {
                throw new ActionException($"内容类型写错了：{type}");
            }
            request.Content = content;
        }

        ApplyHeaders(request, args.Text("headers"));
        string cookies = args.Text("cookies").Trim();
        if (cookies.Length > 0) request.Headers.TryAddWithoutValidation("Cookie", cookies);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ctx.Token);
        cts.CancelAfter(timeoutMs);

        using HttpResponseMessage response = Send(request, cts, ctx, timeoutMs, url);
        int status = (int)response.StatusCode;
        IReadOnlyList<Value> setCookies = ReadSetCookies(response);

        string file = "";
        long size;
        string text;
        if (saveTo.Length > 0)
        {
            string path = FileText.Resolve(saveTo, "");
            Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
            using (var source = response.Content.ReadAsStream(cts.Token))
            using (var target = File.Create(path))
            {
                source.CopyTo(target);
                size = target.Length;
            }
            file = path;
            text = "";
        }
        else
        {
            byte[] bytes;
            try
            {
                bytes = response.Content.ReadAsByteArrayAsync(cts.Token).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException) when (!ctx.Token.IsCancellationRequested)
            {
                throw ActionErrors.Timeout($"读取响应超时（{timeoutMs} ms）：{url}");
            }
            size = bytes.Length;
            text = Decode(bytes, args.Text("charset"), response);
        }

        ctx.SetOutput("text", Value.FromText(text));
        ctx.SetOutput("status", Value.FromNumber(status));
        ctx.SetOutput("ok", Value.FromBool(status is >= 200 and <= 299));
        ctx.SetOutput("json", ParseJson(text));
        ctx.SetOutput("file", Value.FromText(file));
        ctx.SetOutput("size", Value.FromNumber(size));
        ctx.SetOutput("setCookies", Value.FromList(setCookies));
    }

    internal static IReadOnlyList<Value> ReadSetCookies(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? values)
            ? values.Select(value => Value.FromText(value)).ToList()
            : Array.Empty<Value>();

    internal static HttpResponseMessage Send(HttpRequestMessage request, CancellationTokenSource cts,
        StepContext ctx, int timeoutMs, string url)
    {
        try
        {
            return Client.Send(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        }
        catch (OperationCanceledException) when (ctx.Token.IsCancellationRequested)
        {
            throw new ActionAbortedException("已停止", userCancelled: true);
        }
        catch (OperationCanceledException)
        {
            throw ActionErrors.Timeout($"请求超时（{timeoutMs} ms）：{url}");
        }
        catch (HttpRequestException ex)
        {
            throw new ActionException($"请求失败：{ex.Message}（{url}）", ex);
        }
    }

    internal static void ApplyHeaders(HttpRequestMessage request, string headers)
    {
        foreach (string raw in headers.Replace("\r\n", "\n").Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            int colon = line.IndexOf(':');
            if (colon <= 0) throw new ActionException($"请求头要写成「名字: 值」：{line}");
            string name = line[..colon].Trim();
            string value = line[(colon + 1)..].Trim();
            if (name.Length == 0) throw new ActionException($"请求头名字为空：{line}");
            AddHeader(request, name, value);
        }
    }

    internal static void ApplyHeaderMap(HttpRequestMessage request, IReadOnlyDictionary<string, string> headers)
    {
        foreach (KeyValuePair<string, string> header in headers)
            AddHeader(request, header.Key, header.Value);
    }

    private static void AddHeader(HttpRequestMessage request, string name, string value)
    {
        if (!request.Headers.TryAddWithoutValidation(name, value))
            request.Content?.Headers.TryAddWithoutValidation(name, value);
    }

    internal static string Decode(byte[] bytes, string charset, HttpResponseMessage response)
    {
        string name = (charset ?? "").Trim().ToLowerInvariant();
        if (name is "utf8" or "gbk") return FileText.GetEncoding(name).GetString(StripBom(bytes));

        string? header = response.Content.Headers.ContentType?.CharSet?.Trim('"');
        if (!string.IsNullOrWhiteSpace(header))
        {
            try { return Encoding.GetEncoding(header).GetString(StripBom(bytes)); }
            catch (ArgumentException) { /* 不认识的字符集名：落到 UTF-8 */ }
        }
        return FileText.GetEncoding("utf8").GetString(StripBom(bytes));
    }

    private static byte[] StripBom(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) return bytes[3..];
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return bytes[2..];
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) return bytes[2..];
        return bytes;
    }

    private static Value ParseJson(string text)
    {
        string trimmed = (text ?? "").Trim();
        if (trimmed.Length == 0 || (trimmed[0] != '{' && trimmed[0] != '['))
            return Value.FromObject();
        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            return ValueJsonConverter.FromElement(doc.RootElement);
        }
        catch (JsonException)
        {
            return Value.FromObject();
        }
    }

    private static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        };
        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "LTools/1.0");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "*/*");
        return client;
    }

    // ============ download ============

    private static void Download(StepContext ctx, StepArgs args)
    {
        string url = args.Text("url").Trim();
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw ActionErrors.Precondition($"地址要写成完整的 http(s)://…（当前：{url}）");

        string folder = args.Text("savePath").Trim();
        if (folder.Length == 0) throw ActionErrors.Precondition("「存到目录」不能为空");

        int timeoutMs = (int)Math.Clamp(
            args.Has("timeoutMs") ? args.Number("timeoutMs") : 60_000, 1000, 600_000);
        bool autoRename = args.Bool("autoRename");

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        ApplyHeaders(request, args.Text("headers"));
        string cookie = args.Text("cookie").Trim();
        if (cookie.Length > 0) request.Headers.TryAddWithoutValidation("Cookie", cookie);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ctx.Token);
        cts.CancelAfter(timeoutMs);

        using HttpResponseMessage response = Send(request, cts, ctx, timeoutMs, url);
        int status = (int)response.StatusCode;
        if (status == 404) throw ActionErrors.NotFound($"下载地址不存在（HTTP 404）：{url}");
        if (status is < 200 or > 299)
            throw ActionErrors.Precondition($"下载失败（HTTP {status}）：{url}");

        string etag = response.Headers.ETag?.ToString() ?? "";
        string specified = args.Text("saveName").Trim();
        string name = specified.Length > 0
            ? SanitizeFileName(specified)
            : GuessName(url, response.Content.Headers.ContentDisposition?.ToString());

        string path = Path.Combine(FileText.Resolve(folder, ""), name);
        if (autoRename) path = UniquePath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");

        string part = path + ".ltools-part";
        long size = 0;
        string md5 = "";
        try
        {
            using (var source = response.Content.ReadAsStream(cts.Token))
            using (var target = File.Create(part))
            using (var hasher = IncrementalHash.CreateHash(HashAlgorithmName.MD5))
            {
                byte[] buffer = new byte[81_920];
                int read;
                while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ctx.EnterIteration();
                    hasher.AppendData(buffer, 0, read);
                    target.Write(buffer, 0, read);
                    size += read;
                }
                target.Flush();
                md5 = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
            }
            File.Move(part, path, overwrite: true);
        }
        catch (OperationCanceledException) when (ctx.Token.IsCancellationRequested)
        {
            throw new ActionAbortedException("已停止", userCancelled: true);
        }
        catch (OperationCanceledException)
        {
            throw ActionErrors.Timeout($"下载超时（{timeoutMs} ms）：{url}");
        }
        finally
        {
            if (File.Exists(part)) TryDelete(part);
        }

        ctx.SetOutput("file", Value.FromText(path));
        ctx.SetOutput("size", Value.FromNumber(size));
        ctx.SetOutput("md5", Value.FromText(md5));
        ctx.SetOutput("etag", Value.FromText(etag));
        ctx.SetOutput("found", Value.FromBool(true));
    }

    internal static string GuessName(string url, string? contentDisposition)
    {
        string cd = contentDisposition ?? "";
        string name = "";
        int star = cd.IndexOf("filename*=", StringComparison.OrdinalIgnoreCase);
        if (star >= 0) name = DispositionName(cd[(star + "filename*=".Length)..], rfc5987: true);
        if (name.Length == 0)
        {
            int plain = cd.IndexOf("filename=", StringComparison.OrdinalIgnoreCase);
            if (plain >= 0) name = DispositionName(cd[(plain + "filename=".Length)..], rfc5987: false);
        }
        if (name.Length == 0 && Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
            name = Uri.UnescapeDataString(uri.AbsolutePath);
        return SanitizeFileName(name);
    }

    private static string DispositionName(string tail, bool rfc5987)
    {
        string raw = tail.Split(';')[0].Trim();
        if (raw.Length >= 2 && raw[0] == '"' && raw[^1] == '"') raw = raw[1..^1];
        if (rfc5987)
        {
            int quote = raw.IndexOf("''", StringComparison.Ordinal);
            if (quote >= 0) raw = raw[(quote + 2)..];
            try { raw = Uri.UnescapeDataString(raw); }
            catch (UriFormatException) { }
        }
        return raw.Trim();
    }

    internal static string SanitizeFileName(string name)
    {
        name = (name ?? "").Trim().Replace(':', '_');
        name = Path.GetFileName(name);
        foreach (char c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        name = name.Replace('/', '_').Replace('\\', '_').TrimStart('.', ' ');
        return name.Length == 0 ? "download" : name;
    }

    internal static string UniquePath(string path)
    {
        if (!File.Exists(path)) return path;
        string dir = Path.GetDirectoryName(path) ?? "";
        string stem = Path.GetFileNameWithoutExtension(path);
        string ext = Path.GetExtension(path);
        for (int i = 1; i < 10_000; i++)
        {
            string candidate = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(candidate)) return candidate;
        }
        throw ActionErrors.Precondition($"同名文件太多，改不出新名字：{path}");
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // ============ html ============

    private static void HtmlExtract(StepContext ctx, StepArgs args)
    {
        string xpath = args.Text("xpath").Trim();
        string attribute = args.Text("attribute").Trim();
        List<string> values;
        try
        {
            values = ExtractHtml(args.Text("html"), xpath, attribute);
        }
        catch (XPathException ex)
        {
            throw ActionErrors.Precondition($"XPath 写错了：{ex.Message}", ex);
        }
        catch (ActionException)
        {
            throw;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            throw ActionErrors.Precondition($"HTML 提取失败：{ex.Message}", ex);
        }

        ctx.SetOutput("value", Value.FromText(values.Count > 0 ? values[0] : ""));
        ctx.SetOutput("list", Value.FromList(values.Select(v => Value.FromText(v))));
        ctx.SetOutput("count", Value.FromNumber(values.Count));
        ctx.SetOutput("text", Value.FromText(string.Join("\n", values)));
        ctx.SetOutput("found", Value.FromBool(values.Count > 0));
    }

    internal static List<string> ExtractHtml(string html, string xpath, string attribute)
    {
        if (xpath.Trim().Length == 0) throw ActionErrors.Precondition("XPath 不能为空");
        var doc = new HtmlDocument();
        doc.LoadHtml(html);
        HtmlNodeCollection? nodes = doc.DocumentNode.SelectNodes(xpath.Trim());
        var values = new List<string>();
        if (nodes == null) return values;
        foreach (HtmlNode node in nodes)
        {
            string raw = attribute.Trim().Length > 0
                ? node.GetAttributeValue(attribute.Trim(), "")
                : node.InnerText;
            values.Add(WebUtility.HtmlDecode(raw).Trim());
        }
        return values;
    }
}
