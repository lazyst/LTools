using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace LTools.Core.Ai;

/// <summary>
/// stdio 桥：<c>UiHost.exe --mcp-stdio</c> 把 stdin 上的 MCP JSON-RPC 逐行转发给本机 HTTP 服务。
/// </summary>
/// <remarks>
/// <para>
/// 只支持 stdio 的 MCP 客户端（部分 IDE / CLI）用这个入口；它<b>不复制</b>动作库、也不并发写草稿——
/// 所有状态仍在正在运行的 LTools 进程里，桥只做字节转发。因此必须先启用「本机 MCP 服务」。
/// </para>
/// <para>
/// 入口在 <c>UiHost.exe</c>（asInvoker），不是 <c>LTools.exe</c>：后者的清单是
/// <c>requireAdministrator</c>，普通权限的客户端用 <c>CreateProcess</c> 拉不起来。
/// </para>
/// <para>
/// MCP 的 stdio 传输是「一行一条 JSON」；Streamable HTTP 的响应通常是 SSE（<c>data: {...}</c>），
/// 这里把 <c>data:</c> 后的内容原样写到 stdout；如果服务直接回 <c>application/json</c>，整份正文也会转发。
/// 通知（202、无正文）不回写。stdout 只能有协议数据，错误一律走 stderr。
/// </para>
/// </remarks>
internal static class McpStdioBridge
{
    public const string Switch = "--mcp-stdio";

    /// <summary>是否以 stdio 桥模式启动（不建托盘、不装钩子、不抢单实例互斥体）。</summary>
    public static bool IsRequested(string[] args) =>
        args.Any(a => string.Equals(a, Switch, StringComparison.OrdinalIgnoreCase)
                      || string.Equals(a, "mcp-stdio", StringComparison.OrdinalIgnoreCase));

    /// <summary>阻塞转发，返回进程退出码（0 = stdin 关闭）。</summary>
    public static int Run()
    {
        try
        {
            Console.InputEncoding = new UTF8Encoding(false);
            Console.OutputEncoding = new UTF8Encoding(false);
        }
        catch { /* 没有控制台句柄时忽略 */ }

        var settings = AiSettings.TryLoad(out string? settingsError);
        if (settings == null)
        {
            Console.Error.WriteLine("LTools: " + (settingsError ?? "读不到 MCP 配置。"));
            return 2;
        }

        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };

        string? line;
        while ((line = Console.In.ReadLine()) != null)
        {
            line = line.Trim();
            if (line.Length == 0) continue;

            // 令牌 / 端口可能在桥运行期间被用户改过：每条请求前重读一次，客户端不必重启。
            AiSettings current = AiSettings.TryLoad(out _) ?? settings;
            settings = current;
            string url = $"http://127.0.0.1:{settings.Port}/mcp";

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = new StringContent(line, Encoding.UTF8, "application/json"),
                };
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.Token);

                using var response = http.Send(request, HttpCompletionOption.ResponseHeadersRead);
                if (!response.IsSuccessStatusCode)
                {
                    WriteError(line, $"{(int)response.StatusCode} {response.ReasonPhrase}");
                    continue;
                }

                using var stream = response.Content.ReadAsStream();
                string? mediaType = response.Content.Headers.ContentType?.MediaType;

                // 单次 JSON 响应（服务端不一定总用 SSE）：整份正文就是一条 JSON-RPC 消息。
                if (string.Equals(mediaType, "application/json", StringComparison.OrdinalIgnoreCase))
                {
                    using var jsonReader = new StreamReader(stream, Encoding.UTF8);
                    string json = (jsonReader.ReadToEnd() ?? "").Trim();
                    if (json.Length > 0)
                    {
                        Console.Out.WriteLine(json);
                        Console.Out.Flush();
                    }
                    continue;
                }

                using var reader = new StreamReader(stream, Encoding.UTF8);
                string? payload;
                while ((payload = reader.ReadLine()) != null)
                {
                    if (payload.StartsWith("data:", StringComparison.Ordinal))
                    {
                        string json = payload[5..].Trim();
                        if (json.Length == 0) continue;
                        Console.Out.WriteLine(json);
                        Console.Out.Flush();
                    }
                }
            }
            catch (Exception ex)
            {
                WriteError(line, ex.Message);
            }
        }

        return 0;
    }

    /// <summary>发不出去时按请求 id 回一条 JSON-RPC 错误，客户端不会无限等；解析不出 id 就只写 stderr。</summary>
    private static void WriteError(string requestLine, string message)
    {
        Console.Error.WriteLine("LTools stdio 桥：" + message);
        try
        {
            using var doc = JsonDocument.Parse(requestLine);
            if (!doc.RootElement.TryGetProperty("id", out var id)) return;

            string response = JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                id = id.Clone(),
                error = new { code = -32000, message },
            });
            Console.Out.WriteLine(response);
            Console.Out.Flush();
        }
        catch { /* 不是合法 JSON 就不回执 */ }
    }
}
