using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Api;
using LTools.Features;
using LTools.Features.Api;
using LTools.Features.Running;

namespace ApiSmoke;

/// <summary>
/// 本地接口端到端：真起 Kestrel（环回 + 空闲端口），只用 HTTP 客户端打。
/// 鉴权 / Host / Content-Type / 404 / SSE / 只读档各走一遍。
/// </summary>
internal static class Program
{
    private const string Token = "la_" + "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    private static int _pass;
    private static int _fail;

    private static async Task<int> Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        Console.WriteLine("ApiSmoke · 本地接口端到端冒烟");

        int port = FreePort();

        try
        {
            ApiHost.Start(new ApiSettings { Enabled = true, AllowExec = true, Port = port, Token = Token });
            Check("服务已起来", ApiHost.IsRunning && ApiHost.RunningPort == port,
                $"running={ApiHost.IsRunning} port={ApiHost.RunningPort}");
            await RunWritable(port);
        }
        catch (Exception ex)
        {
            Check("可执行档跑完", false, ex.ToString());
        }
        finally
        {
            ApiHost.Stop();
        }

        await WaitPortFree(port);

        try
        {
            ApiHost.Start(new ApiSettings { Enabled = true, AllowExec = false, Port = port, Token = Token });
            await RunReadOnly(port);
        }
        catch (Exception ex)
        {
            Check("只读档跑完", false, ex.ToString());
        }
        finally
        {
            ApiHost.Stop();
        }

        Console.WriteLine();
        Console.WriteLine($"通过 {_pass} · 失败 {_fail}");
        return _fail == 0 ? 0 : 1;
    }

    // ============ 可执行档 ============

    private static async Task RunWritable(int port)
    {
        using HttpClient http = NewClient(port);

        Reply health = await Send(http, HttpMethod.Get, "/api", token: null);
        Check("探活不要令牌", health.Status == HttpStatusCode.OK, health.Describe());
        Check("探活回名字与版本", health.Body.Contains("LTools", StringComparison.Ordinal), health.Body);

        Reply noToken = await Send(http, HttpMethod.Get, "/api/runs");
        Check("没令牌读运行 → 401", noToken.Status == HttpStatusCode.Unauthorized, noToken.Describe());

        Reply wrong = await Send(http, HttpMethod.Get, "/api/runs", token: "la_bad");
        Check("错令牌 → 401", wrong.Status == HttpStatusCode.Unauthorized, wrong.Describe());

        Reply runs = await Send(http, HttpMethod.Get, "/api/runs", Token);
        Check("对令牌能读运行", runs.Status == HttpStatusCode.OK, runs.Describe());
        Check("运行列表是 runs 数组", runs.Body.Contains("\"runs\"", StringComparison.Ordinal), runs.Body);

        Reply badHost = await Send(http, HttpMethod.Get, "/api/runs", Token, host: "evil.example");
        Check("Host 不是环回 → 403", badHost.Status == HttpStatusCode.Forbidden, badHost.Describe());

        Reply nonJson = await Send(http, HttpMethod.Post, "/api/exec", Token,
            Json("{\"action\":\"nope\"}", "text/plain"));
        Check("POST 不是 JSON → 415", nonJson.Status == HttpStatusCode.UnsupportedMediaType, nonJson.Describe());

        Reply invalid = await Send(http, HttpMethod.Post, "/api/exec", Token, Json("not json", "application/json"));
        Check("坏 JSON → 400", invalid.Status == HttpStatusCode.BadRequest, invalid.Describe());
        Check("坏 JSON 带错误码", invalid.Body.Contains("invalid_json", StringComparison.Ordinal), invalid.Body);

        Reply missing = await Send(http, HttpMethod.Post, "/api/exec", Token, Json("{}", "application/json"));
        Check("没有 action → 400", missing.Status == HttpStatusCode.BadRequest, missing.Describe());
        Check("缺 action 带错误码", missing.Body.Contains("action_required", StringComparison.Ordinal), missing.Body);

        Reply unknown = await Send(http, HttpMethod.Post, "/api/exec", Token,
            Json("{\"action\":\"no-such-action\"}", "application/json"));
        Check("动作不存在 → 404", unknown.Status == HttpStatusCode.NotFound, unknown.Describe());
        Check("动作不存在带错误码", unknown.Body.Contains("action_not_found", StringComparison.Ordinal), unknown.Body);

        Reply noRun = await Send(http, HttpMethod.Get, "/api/runs/run-nope", Token);
        Check("运行不存在 → 404", noRun.Status == HttpStatusCode.NotFound, noRun.Describe());
        Check("运行不存在带错误码", noRun.Body.Contains("run_not_found", StringComparison.Ordinal), noRun.Body);

        Reply noStop = await Send(http, HttpMethod.Post, "/api/runs/run-nope/stop", Token);
        Check("停不存在的运行 → 404", noStop.Status == HttpStatusCode.NotFound, noStop.Describe());
        Check("停不存在的运行回 stopped=false", noStop.Body.Contains("\"stopped\":false", StringComparison.Ordinal),
            noStop.Body);

        await CheckSse(http);

        await CheckSingleInstance(http);

        // 不限流：连续高频请求全部 200。
        int rejected = 0;
        for (int i = 0; i < 140; i++)
        {
            Reply reply = await Send(http, HttpMethod.Get, "/api/runs", Token);
            if (reply.Status != HttpStatusCode.OK) rejected++;
        }
        Check("连续 140 次请求不触发限流", rejected == 0, $"非 200 × {rejected}");
    }

    private static async Task CheckSse(HttpClient http)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/events");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        using HttpResponseMessage response = await http.SendAsync(request,
            HttpCompletionOption.ResponseHeadersRead, cts.Token);

        Check("SSE → 200", response.StatusCode == HttpStatusCode.OK, response.StatusCode.ToString());
        Check("SSE 的 Content-Type 正确",
            response.Content.Headers.ContentType?.MediaType == "text/event-stream",
            response.Content.Headers.ContentType?.ToString() ?? "(null)");

        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(cts.Token));
        string? first = await reader.ReadLineAsync(cts.Token);
        Check("SSE 先发 connected 注释", first == ": connected", first ?? "(null)");
    }

    private static async Task CheckSingleInstance(HttpClient http)
    {
        string tag = Guid.NewGuid().ToString("N")[..6];
        ActionDto Register(string label, bool allowMultiple)
        {
            var program = new ActionProgram { Name = label + "-" + tag, AllowMultipleInstances = allowMultiple };
            program.Steps.Add(new Step
            {
                Unit = "flow.delay",
                In = { ["ms"] = StepArg.FromNumber(1200) },
            });
            var action = new ActionDto { Id = $"api-{tag}-{label}", Name = label + "-" + tag, Program = program };
            ActionRegistry.Register(action);
            return action;
        }

        // 默认单实例：同动作第二次 → 409 single_instance，不排队。
        ActionDto single = Register("单实例", allowMultiple: false);
        Reply first = await Send(http, HttpMethod.Post, "/api/exec", Token,
            Json($"{{\"action\":\"{single.Id}\"}}", "application/json"));
        Check("默认单实例：第一次 200", first.Status == HttpStatusCode.OK, first.Describe());
        Reply second = await Send(http, HttpMethod.Post, "/api/exec", Token,
            Json($"{{\"action\":\"{single.Id}\"}}", "application/json"));
        Check("默认单实例：第二次 409", second.Status == HttpStatusCode.Conflict, second.Describe());
        Check("默认单实例：错误码 single_instance 且 submission=SingleInstance",
            second.Body.Contains("\"error\":\"single_instance\"", StringComparison.Ordinal)
            && second.Body.Contains("\"submission\":\"SingleInstance\"", StringComparison.Ordinal),
            second.Body);

        // 开启「允许动作并发多实例」：并发档下第二次 200，得到不同 runId。
        ActionDto multiple = Register("允许多实例", allowMultiple: true);
        Reply m1 = await Send(http, HttpMethod.Post, "/api/exec", Token,
            Json($"{{\"action\":\"{multiple.Id}\"}}", "application/json"));
        Reply m2 = await Send(http, HttpMethod.Post, "/api/exec", Token,
            Json($"{{\"action\":\"{multiple.Id}\"}}", "application/json"));
        Check("允许多实例：两次都 200", m1.Status == HttpStatusCode.OK && m2.Status == HttpStatusCode.OK,
            m1.Describe() + " / " + m2.Describe());
        Check("允许多实例：两次 runId 不同",
            m1.Body != m2.Body && m1.Body.Contains("\"runId\"", StringComparison.Ordinal)
            && m2.Body.Contains("\"runId\"", StringComparison.Ordinal), m1.Body + " / " + m2.Body);

        // 清理：停掉两次运行并注销临时动作。
        RunCoordinator.CancelAll();
        for (int i = 0; i < 60 && RunCoordinator.Snapshot().Count > 0; i++)
            await Task.Delay(25);
        ActionRegistry.Remove(single.Id);
        ActionRegistry.Remove(multiple.Id);
    }

    // ============ 只读档 ============

    private static async Task RunReadOnly(int port)
    {
        using HttpClient http = NewClient(port);

        Reply runs = await Send(http, HttpMethod.Get, "/api/runs", Token);
        Check("只读档仍能读运行", runs.Status == HttpStatusCode.OK, runs.Describe());

        Reply exec = await Send(http, HttpMethod.Post, "/api/exec", Token,
            Json("{\"action\":\"no-such-action\"}", "application/json"));
        Check("只读档不许 POST → 403", exec.Status == HttpStatusCode.Forbidden, exec.Describe());
        Check("只读档拒绝原因是 allow_exec_disabled",
            exec.Body.Contains("allow_exec_disabled", StringComparison.Ordinal), exec.Body);

        Reply stop = await Send(http, HttpMethod.Post, "/api/runs/run-nope/stop", Token);
        Check("只读档不许停运行 → 403", stop.Status == HttpStatusCode.Forbidden, stop.Describe());
    }

    // ============ 工具 ============

    private sealed record Reply(HttpStatusCode Status, string Body)
    {
        public string Describe() => $"{(int)Status} {Body}";
    }

    private static HttpClient NewClient(int port) => new()
    {
        BaseAddress = new Uri($"http://127.0.0.1:{port}/"),
        Timeout = TimeSpan.FromSeconds(10),
    };

    private static StringContent Json(string body, string contentType) =>
        new(body, Encoding.UTF8, contentType);

    private static async Task<Reply> Send(HttpClient http, HttpMethod method, string path, string? token = null,
        HttpContent? content = null, string? host = null)
    {
        using var request = new HttpRequestMessage(method, path) { Content = content };
        if (token != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (host != null) request.Headers.Host = host;

        using HttpResponseMessage response = await http.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();
        return new Reply(response.StatusCode, body);
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static async Task WaitPortFree(int port)
    {
        for (int i = 0; i < 120; i++)
        {
            try
            {
                var listener = new TcpListener(IPAddress.Loopback, port);
                listener.Start();
                listener.Stop();
                return;
            }
            catch (SocketException)
            {
                await Task.Delay(50);
            }
        }

        Check("旧服务及时释放端口", false, $"端口 {port} 6 秒内没释放");
    }

    private static void Check(string name, bool ok, string? detail = null)
    {
        if (ok)
        {
            _pass++;
            Console.WriteLine($"ok   {name}");
        }
        else
        {
            _fail++;
            Console.WriteLine($"FAIL {name}  {detail}");
        }
    }
}
