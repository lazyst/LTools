using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LTools.Core.Actions;
using LTools.Core.Link;
using LTools.Core.Web;
using LTools.Features;
using LTools.Features.Units.Ui;
using LTools.Features.Web;

namespace WebAppSmoke;

/// <summary>
/// Web 应用端到端：真起 Kestrel（环回 + 空闲端口），真登录、真点事件、真收 SSE。
/// </summary>
/// <remarks>
/// 跑之前先构建产品（<c>dotnet build -p:NoWin32Manifest=true</c>），再
/// <c>cd tests\WebAppSmoke; dotnet build -v q; dotnet run</c>。
/// 不进 CI：要开监听端口，CI 里容易被环境挡住。
/// </remarks>
internal static class Program
{
    private const string Password = "smoke-pw-123";
    private const string PageHtml = """
        <h1>冒烟应用</h1>
        <input name="keyword" data-lt-bind="keyword">
        <button data-lt-event="search" data-lt-action="sub:echo">搜索</button>
        <button data-lt-event="clear" data-lt-action="set:summary=">清空</button>
        <button data-lt-event="bye" data-lt-action="close">关闭</button>
        <div data-lt-bind="summary"></div>
        """;

    private const string SharedHtml = """
        <button data-lt-event="bump" data-lt-action="set:count=1">加一</button>
        <div data-lt-bind="count"></div>
        """;

    private static int _pass;
    private static int _fail;

    private static async Task<int> Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        Console.WriteLine("WebAppSmoke · Web 应用端到端冒烟");

        int port = FreePort();
        var settings = new WebSettings { Enabled = true, Port = port };

        try
        {
            await Run(port, settings);
        }
        catch (Exception ex)
        {
            Check("冒烟跑完", false, ex.ToString());
        }
        finally
        {
            WebAppHost.Stop();
            await WaitPortFree(port);
        }

        Console.WriteLine();
        Console.WriteLine($"通过 {_pass} · 失败 {_fail}");
        return _fail == 0 ? 0 : 1;
    }

    private static async Task Run(int port, WebSettings settings)
    {
        StepContext ctx = BuildContext();
        WebAppAccess access = NewAccess();

        WebAppInstance app = Register(settings, "smoke", "冒烟应用", PageHtml, access, shared: false, ctx);
        Check("应用已注册", WebAppHost.IsRunning && WebAppHost.RunningPort == port,
            $"running={WebAppHost.IsRunning} port={WebAppHost.RunningPort}");
        Check("对外地址是本机 /app/smoke/", app.Url.EndsWith("/app/smoke/", StringComparison.Ordinal), app.Url);

        var jar = new CookieContainer();
        using HttpClient http = Client(port, jar);

        // —— 未登录：登录页，不泄露页面内容 ——
        string anonymous = await GetString(http, "/app/smoke/");
        Check("未登录给登录页", anonymous.Contains("访问密码", StringComparison.Ordinal), First(anonymous));
        Check("登录页不含应用内容", !anonymous.Contains("data-lt-event", StringComparison.Ordinal), "没有把页面发出去");

        string runtime = await GetString(http, "/app/smoke/runtime.js");
        Check("运行时脚本可取", runtime.Contains("data-lt-event", StringComparison.Ordinal), First(runtime));
        string css = await GetString(http, "/app/smoke/style.css");
        Check("样式可取", css.Contains("lt-login", StringComparison.Ordinal), First(css));

        // —— 错误密码 ——
        Reply bad = await PostForm(http, "/app/smoke/login", "wrong");
        Check("密码不对 → 401", bad.Status == HttpStatusCode.Unauthorized, $"status={(int)bad.Status}");

        // —— 正确密码 → 会话 Cookie + CSRF ——
        string csrf = await Login(http, "smoke");
        string shell = await GetString(http, "/app/smoke/");
        Check("登录后有页面", shell.Contains("冒烟应用</h1>", StringComparison.Ordinal), First(shell));
        Check("页面壳带运行时", shell.Contains("runtime.js", StringComparison.Ordinal), "有脚本");

        Reply state = await Get(http, "/app/smoke/state");
        Check("state 需要登录才有数据", state.Status == HttpStatusCode.OK, state.Describe());
        Check("state 角色是 operator", state.Body.Contains("\"role\":\"operator\"", StringComparison.Ordinal), First(state.Body));
        Check("初始数据带到页面", state.Body.Contains("\"keyword\"", StringComparison.Ordinal), First(state.Body));

        // —— 事件：表单值 → 子动作 → 输出回写 ——
        Reply search = await PostJson(http, "/app/smoke/event",
            new { @event = "search", values = new { keyword = "abc" } }, csrf);
        Check("事件成功", search.Status == HttpStatusCode.OK && search.Body.Contains("\"ok\":true", StringComparison.Ordinal),
            search.Describe());
        Check("子动作输出回写到会话", search.Body.Contains("共 abc 条", StringComparison.Ordinal), First(search.Body));

        Reply afterState = await Get(http, "/app/smoke/state");
        Check("state 跟着变", afterState.Body.Contains("共 abc 条", StringComparison.Ordinal), First(afterState.Body));

        // —— set: ——
        Reply clear = await PostJson(http, "/app/smoke/event", new { @event = "clear" }, csrf);
        Check("set: 事件成功", clear.Status == HttpStatusCode.OK, clear.Describe());
        Check("set: 清空值", clear.Body.Contains("\"summary\":\"\"", StringComparison.Ordinal), First(clear.Body));

        // —— 拒识别的请求 ——
        Reply noCsrf = await PostJson(http, "/app/smoke/event", new { @event = "search" }, csrf: null);
        Check("缺 CSRF → 403", noCsrf.Status == HttpStatusCode.Forbidden, noCsrf.Describe());

        Reply unknown = await PostJson(http, "/app/smoke/event", new { @event = "hack" }, csrf);
        Check("未声明事件 → 404", unknown.Status == HttpStatusCode.NotFound, unknown.Describe());

        Reply noToken = await Get(http, "/app/other/state");
        Check("别的应用 key → 404", noToken.Status == HttpStatusCode.NotFound, noToken.Describe());

        // —— SSE：另一个标签页能收到状态变化 ——
        using (HttpClient sse = Client(port, jar))
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/app/smoke/events");
            using HttpResponseMessage response = await sse.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
            Check("SSE 连上", response.StatusCode == HttpStatusCode.OK, $"status={(int)response.StatusCode}");

            using var stream = await response.Content.ReadAsStreamAsync();
            using var reader = new StreamReader(stream);

            Reply pushed = await PostJson(http, "/app/smoke/event",
                new { @event = "search", values = new { keyword = "推送" } }, csrf);
            Check("SSE 期间事件照常执行", pushed.Status == HttpStatusCode.OK, pushed.Describe());

            string? frame = await ReadFrame(reader, "共 推送 条", TimeSpan.FromSeconds(5));
            Check("SSE 推来状态变化", frame != null, frame ?? "5 秒没收到");
        }

        // —— shared 作用域：两个会话共用一份数据 ——
        WebAppInstance shared = Register(settings, "shared", "共享应用", SharedHtml, NewAccess(), shared: true, ctx);
        using HttpClient a = Client(port);
        using HttpClient b = Client(port);
        string csrfA = await Login(a, "shared");
        await Login(b, "shared");

        Reply bump = await PostJson(a, "/app/shared/event", new { @event = "bump" }, csrfA);
        Check("shared 事件成功", bump.Status == HttpStatusCode.OK, bump.Describe());

        Reply seenByB = await Get(b, "/app/shared/state");
        Check("另一个会话看到共享数据", seenByB.Body.Contains("\"count\":1", StringComparison.Ordinal), First(seenByB.Body));

        // —— 替换：同 key 重跑，旧实例关掉、旧会话失效 ——
        WebAppInstance? previous = WebAppHost.Find("shared");
        WebAppInstance replaced = Register(settings, "shared", "共享应用", SharedHtml, NewAccess(), shared: true, ctx);
        Check("同 key 重跑替换旧实例", previous != null && previous.Closed.IsCompleted, "旧实例应已关闭");
        Check("旧实例的会话被清掉", previous!.SessionCount == 0, $"sessions={previous.SessionCount}");
        Check("新实例在跑", ReferenceEquals(WebAppHost.Find("shared"), replaced), "注册表应指向新实例");

        Reply stale = await Get(b, "/app/shared/state");
        Check("旧 Cookie 失效", stale.Status == HttpStatusCode.Unauthorized, stale.Describe());

        // —— 无密码模式：直接建会话并跳转 ——
        WebAppInstance open = Register(settings, "open", "无密码应用", SharedHtml, AnonymousAccess(), shared: false, ctx);
        var openJar = new CookieContainer();
        using HttpClient opener = Client(port, openJar);
        Reply firstOpen = await Get(opener, "/app/open/");
        Check("无密码首访跳转", firstOpen.Status is HttpStatusCode.Redirect or HttpStatusCode.Found,
            firstOpen.Describe());
        Reply secondOpen = await Get(opener, "/app/open/");
        Check("无密码第二次就进页面", secondOpen.Status == HttpStatusCode.OK
            && secondOpen.Body.Contains("data-lt-event", StringComparison.Ordinal), secondOpen.Describe());
        Check("无密码应用有会话", open.SessionCount == 1, $"sessions={open.SessionCount}");

        // —— 端口被占：注册失败但旧服务照常跑 ——
        var blocker = new TcpListener(IPAddress.Loopback, 0);
        blocker.Start();
        int busyPort = ((IPEndPoint)blocker.LocalEndpoint).Port;
        try
        {
            bool rejected = false;
            string? reason = null;
            try
            {
                Register(new WebSettings { Enabled = true, Port = busyPort }, "busy", "占用端口",
                    SharedHtml, NewAccess(), shared: false, ctx);
            }
            catch (InvalidOperationException ex)
            {
                rejected = true;
                reason = ex.Message;
            }

            Check("端口被占 → 注册失败", rejected, reason ?? "没有抛错");
            Check("旧服务不受影响", WebAppHost.IsRunning && WebAppHost.RunningPort == port,
                $"running={WebAppHost.IsRunning} port={WebAppHost.RunningPort}");
            Check("旧应用还在", WebAppHost.Find("open") != null, "不应被失败的重启带停");
        }
        finally
        {
            blocker.Stop();
        }

        // —— 单元 serve + 停止热键：真跑一步，取消后应用跟着关 ——
        await UnitServeAndCancel(port);

        // —— 应用令牌 / manifest / action: / 多用户 ——
        await TokenUsersAndAction(port, settings, ctx);
        // —— 关闭：页面 404，serve 的等待被唤醒 ——
        Check("按 key 关闭应用", WebAppHost.Close("smoke", "冒烟结束"), "应返回 true");
        Check("关闭唤醒 serve", app.Closed.IsCompleted, "Closed 任务应已完成");

        Reply gone = await Get(http, "/app/smoke/state");
        Check("关闭后接口 404", gone.Status == HttpStatusCode.NotFound, gone.Describe());

        Check("shared 应用还在", WebAppHost.Find("shared") != null, "另一个应用不受影响");
        WebAppHost.Close("shared", "冒烟结束");
        WebAppHost.Close("open", "冒烟结束");
        Check("全部关闭后服务停止", !WebAppHost.IsRunning, $"running={WebAppHost.IsRunning}");

        await HttpsSmoke(FreePort());

        await CredentialLiveSmoke(FreePort());

        await LanRebindSmoke(FreePort());
    }

    /// <summary>
    /// 「允许局域网」是即时生效的：同端口只换绑定，必须先停再起。
    /// 这里确认换完服务和应用都还在、请求还能通（起不来时旧绑定要回滚，不能两个都没了）。
    /// </summary>
    private static async Task LanRebindSmoke(int port)
    {
        WebSettings settings = WebSettings.Load();
        settings.Enabled = true;
        settings.Port = port;
        settings.AllowLan = false;
        WebAppHost.ApplySettings(settings);

        StepContext ctx = BuildContext();
        WebAppAccess access = NewAccess();
        Register(settings, "lan", "局域网应用", PageHtml, access, shared: false, ctx);

        using (HttpClient before = Client(port))
            Check("换绑定前能访问", (await Get(before, "/app/lan/runtime.js")).Status == HttpStatusCode.OK, "runtime.js");

        settings.AllowLan = true;
        WebAppHost.ApplySettings(settings);
        Check("打开局域网后服务还在", WebAppHost.IsRunning && WebAppHost.RunningPort == port,
            $"running={WebAppHost.IsRunning} port={WebAppHost.RunningPort}");
        Check("打开局域网后应用还在", WebAppHost.Find("lan") != null, "应用被带停了");
        using (HttpClient after = Client(port))
            Check("打开局域网后还能访问", (await Get(after, "/app/lan/runtime.js")).Status == HttpStatusCode.OK, "runtime.js");

        // 只有全局开关：应用本身没有「对外许可」，开了就给出局域网地址、直接能连（登录方式照旧）。
        WebAppInstance? lanApp = WebAppHost.Find("lan");
        Check("开局域网后给出局域网地址", lanApp is { LanUrls.Count: > 0 },
            $"lanUrls={lanApp?.LanUrls.Count ?? 0}");
        if (lanApp is { LanUrls.Count: > 0 })
        {
            using HttpClient viaLan = Client(port, baseUrl: lanApp.LanUrls[0]);
            Check("用局域网地址直接能打开", (await Get(viaLan, "runtime.js")).Status == HttpStatusCode.OK,
                lanApp.LanUrls[0]);
        }

        settings.AllowLan = false;
        WebAppHost.ApplySettings(settings);
        Check("关回仅本机后服务还在", WebAppHost.IsRunning && WebAppHost.RunningPort == port,
            $"running={WebAppHost.IsRunning} port={WebAppHost.RunningPort}");
        using (HttpClient back = Client(port))
            Check("关回仅本机后还能访问", (await Get(back, "/app/lan/runtime.js")).Status == HttpStatusCode.OK, "runtime.js");

        WebAppHost.Close("lan", "冒烟结束");
    }

    private const string ApiHtml = """
        <button data-lt-event="search" data-lt-action="sub:echo">搜索</button>
        <button data-lt-event="launch" data-lt-action="action:no-such-action">跑</button>
        """;

    /// <summary>应用令牌 / manifest / action: 事件 / 多用户角色。</summary>
    private static async Task TokenUsersAndAction(int port, WebSettings settings, StepContext ctx)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        WebAppAccess access = NewAccess();
        WebAppInstance apiApp = Register(settings, "api", "接口应用", ApiHtml, access, shared: false, ctx);
        using HttpClient http = Client(port);

        Reply anon = await Get(http, "/app/api/manifest");
        Check("manifest 要令牌或会话", anon.Status == HttpStatusCode.Unauthorized, anon.Describe());

        Reply manifest = await Get(http, "/app/api/manifest", access.Token);
        Check("manifest 用令牌可取", manifest.Status == HttpStatusCode.OK
            && manifest.Body.Contains("\"events\"", StringComparison.Ordinal), manifest.Describe());
        Check("manifest 带子动作输入输出", manifest.Body.Contains("\"inputs\":[\"keyword\"]", StringComparison.Ordinal)
            && manifest.Body.Contains("\"outputs\":[\"summary\"]", StringComparison.Ordinal), First(manifest.Body));
        Check("manifest 不泄露令牌", !manifest.Body.Contains(access.Token, StringComparison.Ordinal), "不该带令牌");

        Reply noToken = await PostJson(http, "/app/api/api/search", new { values = new { keyword = "x" } }, csrf: null);
        Check("事件 API 没令牌 401", noToken.Status == HttpStatusCode.Unauthorized, noToken.Describe());

        Reply badToken = await PostJson(http, "/app/api/api/search",
            new { values = new { keyword = "x" } }, csrf: null, token: "wa_bad");
        Check("事件 API 错令牌 401", badToken.Status == HttpStatusCode.Unauthorized, badToken.Describe());

        Reply ok = await PostJson(http, "/app/api/api/search",
            new { values = new { keyword = "接口" } }, csrf: null, token: access.Token);
        Check("事件 API 带令牌成功", ok.Status == HttpStatusCode.OK
            && ok.Body.Contains("共 接口 条", StringComparison.Ordinal), ok.Describe());

        Reply unknown = await PostJson(http, "/app/api/api/nope", new { }, csrf: null, token: access.Token);
        Check("事件 API 未声明事件 404", unknown.Status == HttpStatusCode.NotFound, unknown.Describe());

        Reply missingAction = await PostJson(http, "/app/api/api/launch", new { }, csrf: null, token: access.Token);
        Check("action: 目标不存在 → 409", missingAction.Status == HttpStatusCode.Conflict
            && missingAction.Body.Contains("动作不存在", StringComparison.Ordinal), missingAction.Describe());

        Reply ghostRun = await Get(http, "/app/api/runs/run-nope", access.Token);
        Check("不是本应用拉起的运行 404", ghostRun.Status == HttpStatusCode.NotFound, ghostRun.Describe());

        Check("应用记录了运行（无）", apiApp.RunCount == 0, $"runs={apiApp.RunCount}");

        var users = new WebAppAccess { Auth = WebAuthMode.Users };
        users.Prepare(now);
        users.AddUser("viewer", WebRole.Viewer, "viewer-pw", now);
        users.AddUser("operator", WebRole.Operator, "operator-pw", now);
        Register(settings, "users", "多用户应用", PageHtml, users, shared: false, ctx);

        using HttpClient asViewer = Client(port);
        using HttpClient asOperator = Client(port);
        string viewerCsrf = await Login(asViewer, "users", "viewer", "viewer-pw");
        string operatorCsrf = await Login(asOperator, "users", "operator", "operator-pw");

        Reply denied = await PostJson(asViewer, "/app/users/event",
            new { @event = "search", values = new { keyword = "只读" } }, viewerCsrf);
        Check("viewer 不能调事件", denied.Status == HttpStatusCode.Forbidden, denied.Describe());

        Reply allowed = await PostJson(asOperator, "/app/users/event",
            new { @event = "search", values = new { keyword = "可写" } }, operatorCsrf);
        Check("operator 能调事件", allowed.Status == HttpStatusCode.OK, allowed.Describe());

        WebAppHost.Close("api", "冒烟结束");
        WebAppHost.Close("users", "冒烟结束");
    }

    /// <summary>
    /// 管理器改完密码要立刻生效：改的是盘上那份，运行中的实例握着 serve 时那份。
    /// 回归「填写了密码也不对」——只写盘没同步给实例。
    /// </summary>
    private static async Task CredentialLiveSmoke(int port)
    {
        WebSettings disk = WebSettings.Load();
        disk.Enabled = true;
        disk.Port = port;
        disk.Apps.Remove("live");

        var access = new WebAppAccess { Auth = WebAuthMode.Password };
        access.Prepare(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        string initial = access.TakeGeneratedPassword() ?? "";
        disk.Apps["live"] = access;
        disk.Save();

        WebState configured = WebLinkHost.Status();
        Check("没在跑的应用也列出来", configured.Apps.Any(app => app.Key == "live" && !app.Running),
            string.Join(",", configured.Apps.Select(app => $"{app.Key}:{app.Running}")));

        // key 默认就是动作 Id：没运行的时候也要显示动作名，别只甩一串 id。
        LTools.Features.ActionLibrary.Add(new ActionDto { Id = "live", Name = "运行中改密码" });
        Check("没跑的应用显示动作名",
            WebLinkHost.Status().Apps.Any(app => app.Key == "live" && app.Name == "运行中改密码"),
            string.Join(",", WebLinkHost.Status().Apps.Select(app => $"{app.Key}={app.Name}")));

        StepContext ctx = BuildContext();
        WebAppInstance app = Register(disk, "live", "运行中改密码", PageHtml, access, shared: false, ctx);

        WebState running = WebLinkHost.Status();
        Check("跑起来后标成运行中", running.Apps.Any(item => item.Key == "live" && item.Running),
            string.Join(",", running.Apps.Select(item => $"{item.Key}:{item.Running}")));

        try
        {
            LinkMessage reply = WebLinkHost.Handle(LinkMessage.Request(50, WebMethods.SetPassword,
                new WebSetPasswordRequest("live", "123456")));
            Check("管理器改密码：链路成功", reply.Ok, reply.Error);
            Check("实例与登记的是同一个", ReferenceEquals(WebAppHost.Find("live"), app),
                WebAppHost.Find("live")?.Key ?? "null");
            Check("实例内存里的密码也换了", app.Access.VerifyPassword("123456"),
                $"old={app.Access.VerifyPassword(initial)}");

            using HttpClient http = Client(port);
            Reply oldLogin = await PostForm(http, "/app/live/login", initial);
            Check("旧密码登不进", oldLogin.Status == HttpStatusCode.Unauthorized,
                $"status={(int)oldLogin.Status}");

            Reply newLogin = await PostForm(http, "/app/live/login", "123456");
            Check("新密码立刻能登录",
                newLogin.Status is HttpStatusCode.Redirect or HttpStatusCode.Found,
                $"status={(int)newLogin.Status}");
        }
        finally
        {
            WebAppHost.Close("live", "冒烟结束");
            WebSettings clean = WebSettings.Load();
            clean.Apps.Remove("live");
            clean.Save();
        }
    }
    /// <summary>HTTPS：自签名证书、真 TLS 握手能拿到页面，证书落在 api/ 下。</summary>
    private static async Task HttpsSmoke(int port)
    {
        var settings = new WebSettings { Enabled = true, Port = port, Tls = WebTlsMode.Auto };
        StepContext ctx = BuildContext();
        Register(settings, "tls", "TLS 应用", PageHtml, NewAccess(), shared: false, ctx);

        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = true,
            CookieContainer = new CookieContainer(),
            ServerCertificateCustomValidationCallback = (_, _, _, _) => true,
        };

        using var https = new HttpClient(handler) { BaseAddress = new Uri($"https://127.0.0.1:{port}") };
        Reply page;
        try { page = await Get(https, "/app/tls/"); }
        catch (Exception ex) { Check("HTTPS 能连上", false, ex.GetBaseException().Message); WebAppHost.Close("tls", "冒烟结束"); return; }
        Check("HTTPS 能连上", page.Status == HttpStatusCode.OK
            && page.Body.Contains("访问密码", StringComparison.Ordinal), page.Describe());

        string cert = Path.Combine(AppContext.BaseDirectory, "api", "web-cert.pfx");
        Check("证书落在 api/ 下", File.Exists(cert), cert);

        WebAppHost.Close("tls", "冒烟结束");
    }

    private static WebAppAccess AnonymousAccess()
    {
        var access = new WebAppAccess { Auth = WebAuthMode.None };
        access.Prepare(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        return access;
    }

    /// <summary>真跑一次 <c>ui.web</c> 的 <c>serve</c>，再用取消令牌当「停止热键」。</summary>
    private static async Task UnitServeAndCancel(int port)
    {
        WebSettings settings = WebSettings.Load();
        settings.Enabled = true;
        settings.Port = port;
        settings.AllowLan = false;
        settings.Save();

        var program = new ActionProgram { Id = "unit-smoke", Name = "单元冒烟" };
        program.SubActions.Add(new SubActionDef { Id = "noop", Name = "空" });

        var engine = new ActionEngine();
        using var cts = new CancellationTokenSource();
        var state = new ActionRunState(new ActionRunOptions { Token = cts.Token }, program);
        var outputs = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase);
        var context = new StepContext(engine, state, new VariableScope(), Step.Of("ui.web"),
            new Dictionary<string, string>(), (key, value) => outputs[key] = value);

        var args = new StepArgs(new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase)
        {
            ["ui"] = Value.FromText("<button data-lt-event=\"ok\" data-lt-action=\"sub:noop\">ok</button>"),
            ["mode"] = Value.FromText("serve"),
            ["auth"] = Value.FromText("none"),
            ["dataScope"] = Value.FromText("session"),
            ["key"] = Value.FromText("unit-serve"),
            ["open"] = Value.FromBool(false),
        }, new[] { "ui", "mode", "auth", "dataScope", "key", "open" });

        var unit = new WebAppUnit();
        Exception? failure = null;
        Task task = Task.Run(() =>
        {
            try { unit.Execute(context, args); }
            catch (OperationCanceledException) { /* 停止热键：正常结束 */ }
            catch (Exception ex) { failure = ex; }
        });

        for (int i = 0; i < 80 && WebAppHost.Find("unit-serve") == null; i++) await Task.Delay(50);

        Check("单元 serve 注册了应用", WebAppHost.Find("unit-serve") != null, "4 秒内没注册");
        Check("单元输出了访问地址", outputs.ContainsKey("url") && outputs["url"].AsText().Contains("/app/unit-serve/", StringComparison.Ordinal),
            outputs.TryGetValue("url", out Value? url) ? url.AsText() : "没有 url");
        Check("单元输出了 appId", outputs.TryGetValue("appId", out Value? appId) && appId.AsText() == "unit-serve",
            "appId 不对");

        cts.Cancel();
        Task done = await Task.WhenAny(task, Task.Delay(5000));
        Check("取消后 serve 结束", ReferenceEquals(done, task), "5 秒还没结束");
        Check("取消后应用注销", WebAppHost.Find("unit-serve") == null, "应用还在");
        Check("单元没有别的异常", failure == null, failure?.ToString() ?? "");

        var closeOutputs = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase);
        var closeContext = new StepContext(engine, new ActionRunState(new ActionRunOptions(), program),
            new VariableScope(), Step.Of("ui.web"), new Dictionary<string, string>(),
            (key, value) => closeOutputs[key] = value);

        unit.Execute(closeContext, new StepArgs(new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase)
        {
            ["mode"] = Value.FromText("close"),
            ["key"] = Value.FromText("unit-serve"),
        }, new[] { "mode", "key" }));

        Check("close 模式报告没有可关的应用",
            closeOutputs.TryGetValue("closed", out Value? closed) && !closed.AsBool(), "closed 应为 false");
    }

    private static StepContext BuildContext()
    {
        var program = new ActionProgram { Id = "smoke", Name = "冒烟" };

        var echo = new SubActionDef { Id = "echo", Name = "回声" };
        echo.Variables.Add(new VariableDef
        {
            Key = "keyword", Type = ValueKind.text, Direction = VariableDirection.input,
        });
        echo.Variables.Add(new VariableDef
        {
            Key = "summary", Type = ValueKind.text, Direction = VariableDirection.output,
        });
        echo.Steps.Add(Step.Of("flow.set").WithText("name", "summary").WithText("value", "共 ${keyword} 条"));
        program.SubActions.Add(echo);

        var engine = new ActionEngine();
        var state = new ActionRunState(new ActionRunOptions(), program);
        return new StepContext(engine, state, new VariableScope(), new Step { Unit = "selftest" });
    }

    private static WebAppAccess NewAccess()
    {
        var access = new WebAppAccess { Auth = WebAuthMode.Password };
        access.Prepare(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        access.SetPassword(Password);
        return access;
    }

    private static WebAppInstance Register(WebSettings settings, string key, string name, string html,
        WebAppAccess access, bool shared, StepContext ctx)
    {
        WebAppDefinition definition = WebAppDefinition.Parse(html);
        var initial = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase)
        {
            ["keyword"] = Value.Empty,
            ["summary"] = Value.Empty,
            ["count"] = Value.Empty,
        };

        return WebAppHost.Register(
            new WebAppRegistration(key, name, definition, access, shared, initial, ctx.Engine, ctx.State),
            settings);
    }

    // ============ HTTP ============

    private static HttpClient Client(int port, CookieContainer? jar = null, string? baseUrl = null) =>
        new(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = true,
            CookieContainer = jar ?? new CookieContainer(),
        })
        {
            BaseAddress = new Uri(baseUrl ?? $"http://127.0.0.1:{port}"),
        };

    private static async Task<string> Login(HttpClient http, string key, string? user = null, string? password = null)
    {
        Reply reply = await PostForm(http, $"/app/{key}/login", password ?? Password, user);
        Check($"{key} 登录跳转", reply.Status is HttpStatusCode.Redirect or HttpStatusCode.Found,
            $"status={(int)reply.Status}");

        string shell = await GetString(http, $"/app/{key}/");
        Match match = Regex.Match(shell, "name=\"lt-csrf\" content=\"([^\"]+)\"");
        Check($"{key} 页面壳带 CSRF", match.Success, First(shell));
        return match.Success ? match.Groups[1].Value : "";
    }

    private static async Task<Reply> PostForm(HttpClient http, string path, string password, string? user = null)
    {
        var fields = new List<KeyValuePair<string, string>>
        {
            new("password", password),
        };
        if (user != null) fields.Add(new KeyValuePair<string, string>("user", user));

        using var form = new FormUrlEncodedContent(fields);
        using HttpResponseMessage response = await http.PostAsync(path, form);
        return new Reply(response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task<Reply> PostJson(HttpClient http, string path, object body, string? csrf, string? token = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
        if (csrf != null) request.Headers.Add("X-LTools-CSRF", csrf);
        if (token != null) request.Headers.Add("Authorization", "Bearer " + token);

        using HttpResponseMessage response = await http.SendAsync(request);
        return new Reply(response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task<Reply> Get(HttpClient http, string path, string? token = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (token != null) request.Headers.Add("Authorization", "Bearer " + token);
        using HttpResponseMessage response = await http.SendAsync(request);
        return new Reply(response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task<string> GetString(HttpClient http, string path) => (await Get(http, path)).Body;

    private static async Task<string?> ReadFrame(StreamReader reader, string needle, TimeSpan timeout)
    {
        using var cancel = new CancellationTokenSource(timeout);
        try
        {
            while (!cancel.IsCancellationRequested)
            {
                Task<string?> line = reader.ReadLineAsync(cancel.Token).AsTask();
                string? text = await line;
                if (text == null) return null;
                if (text.Contains(needle, StringComparison.Ordinal)) return text;
            }
        }
        catch (OperationCanceledException)
        {
            /* 超时：返回 null，由断言报出来 */
        }

        return null;
    }

    // ============ 环境 ============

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
        for (int i = 0; i < 40; i++)
        {
            try
            {
                using var probe = new TcpClient();
                await probe.ConnectAsync(IPAddress.Loopback, port);
            }
            catch (SocketException)
            {
                return;
            }

            await Task.Delay(100);
        }
    }

    private static string First(string text) => text.Length <= 200 ? text : text[..200] + "…";

    private static void Check(string what, bool ok, string detail)
    {
        if (ok) { _pass++; Console.WriteLine($"  ok   {what}"); return; }

        _fail++;
        Console.WriteLine($"  FAIL {what} — {detail}");
    }

    private sealed record Reply(HttpStatusCode Status, string Body)
    {
        public string Describe() => $"status={(int)Status} body={First(Body)}";
    }
}
