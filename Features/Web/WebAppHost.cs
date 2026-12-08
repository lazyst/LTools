using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Api;
using LTools.Core.Share;
using LTools.Core.Web;
using LTools.Features.UserUi;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LTools.Features.Web;

/// <summary>
/// Web 应用服务：进程级单例，一个端口托管多个 <c>/app/&lt;key&gt;/</c>。
/// </summary>
/// <remarks>
/// <para>
/// 与 <see cref="LTools.Features.Api.ApiHost"/> 同一个套路：Kestrel 放在执行器（动作状态在这里），
/// 只绑环回、默认关闭、限流、审计、<see cref="Stop"/> 只排后台不在调用线程等。
/// </para>
/// <para>
/// 服务不跟动作步骤一一对应：<c>ui.web</c> 只负责「注册 / 关闭一个应用」，第一个应用进来时起服务，
/// 最后一个应用关掉时停服务（暴露面跟着实际使用走）。
/// </para>
/// <para>
/// 安全边界：客户端只能调应用声明过的事件（<see cref="WebAppDefinition.Events"/>），请求里带的只有
/// 事件名与表单值；handler 字符串、子动作 id、动作 id 一律不接受。登录用 HttpOnly 会话 Cookie +
/// CSRF 头，POST 还校验同源。
/// </para>
/// </remarks>
internal static class WebAppHost
{
    /// <summary>同时最多几个应用；再多就该拆机器了。</summary>
    public const int MaxApps = 32;

    private const long MaxBodyBytes = 256 * 1024;
    private const int SseQueue = 64;
    private const int RateLimit = 120;
    private const int RateWindowSeconds = 10;
    private const int LoginLimit = 5;
    private const int LoginWindowSeconds = 60;
    private const string Csp =
        "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; " +
        "img-src 'self' data:; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; " +
        "form-action 'self'";

    private static readonly object Gate = new();
    private static readonly ConcurrentDictionary<string, WebAppInstance> Apps = new(StringComparer.Ordinal);
    private static readonly ApiRateLimiter Limiter = new(RateLimit, RateWindowSeconds * 1000L);
    private static readonly ApiRateLimiter LoginLimiter = new(LoginLimit, LoginWindowSeconds * 1000L);

    private static WebApplication? _app;
    private static int _port;
    private static Task _stopTask = Task.CompletedTask;
    private static bool _allowLan;
    private static bool _https;
    private static readonly HashSet<string> LanHosts = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> LanAddresses = new(StringComparer.OrdinalIgnoreCase);

    public static bool IsRunning => _app != null;

    public static int RunningPort => _port;

    public static string? LastError { get; private set; }

    /// <summary>当前监听用的是不是 HTTPS（地址栏 / 二维码按它拼）。</summary>
    public static string Scheme => _https ? "https" : "http";

    /// <summary>这个应用在局域网里的访问地址；没开局域网时为空。</summary>
    public static IReadOnlyList<string> LanUrls(WebAppInstance instance)
    {
        if (!_allowLan) return Array.Empty<string>();
        int port = _port;
        return LanAddresses.Select(address => $"{Scheme}://{address}:{port}/app/{instance.Key}/").ToList();
    }

    /// <summary>宿主 ↔ 执行器 / 管理器用的 JSON 规则（值类型按 <c>Value</c> 的转换器走）。</summary>
    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static WebAppInstance? Find(string? key) =>
        !string.IsNullOrEmpty(key) && Apps.TryGetValue(key, out WebAppInstance? app) ? app : null;

    /// <summary>运行中的应用快照（管理器 / 状态回执用）。</summary>
    public static IReadOnlyList<WebAppInfo> Snapshot()
    {
        return Apps.Values
            .OrderBy(app => app.StartedAt)
            .Select(app => new WebAppInfo(
                app.Key,
                app.Name,
                app.Url,
                WebAppHost.LanUrls(app).FirstOrDefault(),
                app.SessionCount,
                app.RunCount,
                app.SubscriberCount,
                app.Shared,
                WebAuthModes.Name(app.Access.Auth),
                app.StartedAt,
                app.LastError))
            .ToList();
    }

    /// <summary>
    /// 注册一个应用（<c>ui.web</c> 的 <c>serve</c>）。同 key 的旧应用会被关掉，旧会话全部失效。
    /// </summary>
    /// <exception cref="InvalidOperationException">应用数到上限 / 服务起不来（端口被占等）。</exception>
    public static WebAppInstance Register(WebAppRegistration registration, WebSettings settings)
    {
        ArgumentNullException.ThrowIfNull(registration);
        ArgumentNullException.ThrowIfNull(settings);

        lock (Gate)
        {
            if (!Apps.ContainsKey(registration.Key) && Apps.Count >= MaxApps)
                throw new InvalidOperationException($"最多同时开 {MaxApps} 个 Web 应用：先关掉不用的");

            EnsureStarted(settings);

            if (Apps.TryRemove(registration.Key, out WebAppInstance? previous))
                previous.Close("被同 key 的新应用替换");

            var instance = new WebAppInstance(registration.Key, registration.Name, registration.Definition,
                registration.Access, registration.Shared, registration.Initial,
                registration.Engine, registration.State);

            Apps[registration.Key] = instance;
            WebAudit.Default.Append(new WebAuditEntry(
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), registration.Key, null, "serve", "ok", 0, null,
                registration.Shared ? "shared" : "session"));
            return instance;
        }
    }

    /// <summary>按 key 关应用（<c>close</c> 模式 / 事件里的 <c>close:</c> / 管理器）。</summary>
    public static bool Close(string key, string reason)
    {
        if (!Apps.TryRemove(key ?? "", out WebAppInstance? app)) return false;

        app.Close(reason);

        lock (Gate)
        {
            if (Apps.IsEmpty) StopCore();
        }

        return true;
    }

    /// <summary>
    /// 关掉「就是这个实例」的应用：只剩自己还挂在注册表上时才关。
    /// 步骤被停止 / 失败时用它——如果同 key 已经被新应用替换，别把新应用带停。
    /// </summary>
    public static bool CloseIf(string key, WebAppInstance instance, string reason)
    {
        if (instance == null) return false;
        if (((ICollection<KeyValuePair<string, WebAppInstance>>)Apps)
            .Remove(new KeyValuePair<string, WebAppInstance>(key ?? "", instance)))
        {
            instance.Close(reason);
            lock (Gate) { if (Apps.IsEmpty) StopCore(); }
            return true;
        }

        // 注册表里已经不是它了：替换时旧实例早就被关过，这里只确认状态。
        instance.Close(reason);
        return false;
    }

    /// <summary>关掉全部应用并停服务（退出 / 设置里「全部停止」）。</summary>
    public static void CloseAll(string reason)
    {
        foreach (string key in Apps.Keys.ToList()) Close(key, reason);
    }

    /// <summary>设置页改了开关 / 端口：关掉应用、按新配置起服务。</summary>
    /// <remarks>
    /// 关掉总开关等于「全部停止」：应用、会话、端口都收掉，别让用户以为关了还在监听。
    /// </remarks>
    public static void ApplySettings(WebSettings settings)
    {
        if (!settings.Enabled)
        {
            CloseAll("总开关关闭");
            lock (Gate) StopCore();
            LastError = null;
            return;
        }

        lock (Gate)
        {
            try
            {
                EnsureStarted(settings);
                LastError = null;
            }
            catch (InvalidOperationException ex)
            {
                LastError = ex.Message;
            }
        }
    }
    /// <summary>停服务（退出 / 改端口）：只排后台，不在调用线程等。</summary>
    public static void Stop()
    {
        CloseAll("服务停止");
        lock (Gate) StopCore();
    }

    /// <summary>按给定配置起服务（自测 / 冒烟用；正式入口是 <see cref="Register"/>）。</summary>
    internal static void Start(WebSettings settings)
    {
        bool https = settings.Tls == WebTlsMode.Auto;
        _allowLan = settings.AllowLan;
        _https = https;
        LanHosts.Clear();
        LanAddresses.Clear();
        foreach (LanEndpoint endpoint in LanAddress.Candidates())
        {
            LanHosts.Add(endpoint.Address);
            LanAddresses.Add(endpoint.Address);
        }

        string url = $"{(https ? "https" : "http")}://127.0.0.1:{settings.Port}/app/";

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(WebAppHost).Assembly.GetName().Name ?? "LTools",
            EnvironmentName = Environments.Production,
            Args = Array.Empty<string>(),
        });

        builder.Logging.ClearProviders();
        X509Certificate2? cert = https
            ? WebTls.LoadOrCreate(settings, LanAddresses.ToList())
            : null;
        IPAddress bind = settings.AllowLan ? IPAddress.Any : IPAddress.Loopback;

        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Limits.MaxRequestBodySize = MaxBodyBytes;
            options.Listen(bind, WebSettings.NormalizePort(settings.Port), listen =>
            {
                if (cert != null) listen.UseHttps(cert);
            });
        });

        var app = builder.Build();

        app.Use(async (ctx, next) =>
        {
            // 只有 /app/ 下的应用页；根路径不做应用目录，避免未认证枚举。
            if (!ctx.Request.Path.StartsWithSegments("/app"))
            {
                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            // 环回永远可以；其它地址只要全局开了局域网、来源在某块本机网段就放行（开关只有这一个）。
            if (ctx.Connection.RemoteIpAddress is { } remote && !IPAddress.IsLoopback(remote))
            {
                bool allowed = _allowLan && IsLanAddress(remote)
                               && Find(KeyFromPath(ctx.Request.Path)) != null;
                if (!allowed)
                {
                    ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return;
                }
            }

            string host = ctx.Request.Host.Host;
            if (!IsLocalHost(host) && !(_allowLan && LanHosts.Contains(host)))
            {
                ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            if (ctx.Request.ContentLength is > MaxBodyBytes)
            {
                ctx.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
                return;
            }

            string client = ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            long now = Environment.TickCount64;
            if (!Limiter.TryAcquire(client, now))
            {
                ctx.Response.Headers.RetryAfter = Limiter.RetryAfterSeconds(client, now).ToString();
                ctx.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                return;
            }

            ctx.Response.Headers.XContentTypeOptions = "nosniff";
            ctx.Response.Headers["X-Frame-Options"] = "DENY";
            ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
            ctx.Response.Headers.CacheControl = "no-store";

            // 少了斜杠先补上：页面里的相对地址（runtime.js / style.css）要能对上。
            // 只补 `/app/<key>` 这一层；`/state`、`/event` 这些子路径不能被改写。
            string path = ctx.Request.Path.Value ?? "";
            if (path.StartsWith("/app/", StringComparison.Ordinal) && !path.EndsWith('/')
                && path.IndexOf('/', 5) < 0)
            {
                ctx.Response.Redirect(path + "/");
                return;
            }

            await next();
        });

        app.MapGet("/app/{key}/style.css", (string key) =>
        {
            if (Find(key) == null) return Results.NotFound();
            return Results.Text(WebAppAssets.Css, "text/css; charset=utf-8");
        });

        app.MapGet("/app/{key}/runtime.js", (string key) =>
        {
            if (Find(key) == null) return Results.NotFound();
            return Results.Text(WebAppAssets.Runtime, "application/javascript; charset=utf-8");
        });

        app.MapGet("/app/{key}/", async (HttpContext ctx) =>
        {
            string key = RouteKey(ctx);
            WebAppInstance? instance = Find(key);
            if (instance == null) { await NotFoundPage(ctx, "应用没在运行"); return Results.Empty; }

            WebAppSession? session = SessionOf(ctx, instance);
            if (session == null)
            {
                if (instance.Access.Auth != WebAuthMode.None) { await LoginPage(ctx, instance, null, 200); return Results.Empty; }

                session = instance.Login(null, WebRole.Operator);
                if (session == null) { await NotFoundPage(ctx, "应用已关闭"); return Results.Empty; }

                SetCookie(ctx, instance, session.Record.Id);
                ctx.Response.Redirect($"/app/{instance.Key}/");
                return Results.Empty;
            }

            bool readOnly = session.Record.Role != WebRole.Operator;
            string html = WebAppAssets.Shell(instance.Name, instance.Key,
                instance.Definition.Html, session.Record.Csrf, readOnly);

            ctx.Response.ContentType = "text/html; charset=utf-8";
            ctx.Response.Headers["Content-Security-Policy"] = Csp;
            await ctx.Response.WriteAsync(html);
            return Results.Empty;
        });

        app.MapPost("/app/{key}/login", async (HttpContext ctx) =>
        {
            string key = RouteKey(ctx);
            WebAppInstance? instance = Find(key);
            if (instance == null) { await NotFoundPage(ctx, "应用没在运行"); return Results.Empty; }

            if (instance.Access.Auth == WebAuthMode.None)
            {
                ctx.Response.Redirect($"/app/{instance.Key}/");
                return Results.Empty;
            }

            string client = ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            string limitKey = client + "|" + key;
            long now = Environment.TickCount64;
            if (!LoginLimiter.TryAcquire(limitKey, now))
            {
                ctx.Response.Headers.RetryAfter = LoginLimiter.RetryAfterSeconds(limitKey, now).ToString();
                await LoginPage(ctx, instance, "试太多次了：等一会儿再试", 429);
                return Results.Empty;
            }

            IFormCollection form;
            try { form = await ctx.Request.ReadFormAsync(ctx.RequestAborted); }
            catch { await LoginPage(ctx, instance, "表单读不出来", 400); return Results.Empty; }

            string password = form["password"].ToString();
            string user = form["user"].ToString();

            string? name = null;
            WebRole role = WebRole.Operator;
            bool ok;

            if (instance.Access.Auth == WebAuthMode.Users)
            {
                WebUser? found = instance.Access.FindUser(user);
                ok = found != null && found.Verify(password);
                if (found != null)
                {
                    name = found.Name;
                    role = found.Role;
                    if (ok) found.LastLoginAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                }
            }
            else
            {
                ok = instance.Access.VerifyPassword(password);
            }

            if (!ok)
            {
                WebAudit.Default.Append(new WebAuditEntry(
                    DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), instance.Key,
                    name ?? user, "login", "denied", 0, client, null));
                await LoginPage(ctx, instance, "密码不对", 401);
                return Results.Empty;
            }

            WebAppSession? session = instance.Login(name, role);
            if (session == null) { await NotFoundPage(ctx, "应用已关闭"); return Results.Empty; }

            WebAudit.Default.Append(new WebAuditEntry(
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), instance.Key,
                session.Record.User, "login", "ok", 0, client, null));

            SetCookie(ctx, instance, session.Record.Id);
            ctx.Response.Redirect($"/app/{instance.Key}/");
            return Results.Empty;
        });

        app.MapPost("/app/{key}/logout", (HttpContext ctx) =>
        {
            string key = RouteKey(ctx);
            WebAppInstance? instance = Find(key);
            if (instance == null) return Results.NotFound();

            WebAppSession? session = SessionOf(ctx, instance);
            if (session != null) instance.Logout(session);

            ClearCookie(ctx, key);
            ctx.Response.Redirect($"/app/{instance.Key}/");
            return Results.Empty;
        });

        app.MapGet("/app/{key}/state", async (HttpContext ctx) =>
        {
            string key = RouteKey(ctx);
            WebAppInstance? instance = Find(key);
            if (instance == null) return Results.NotFound();

            WebAppSession? session = SessionOf(ctx, instance);
            if (session == null)
                return Results.Json(new { ok = false, kind = "unauthorized", message = "请先登录" }, Json, statusCode: 401);

            return Results.Json(new
            {
                ok = true,
                data = instance.DataOf(session),
                user = session.Record.User,
                role = WebAuthModes.Name(session.Record.Role),
            }, Json);
        });

        app.MapGet("/app/{key}/manifest", (HttpContext ctx) =>
        {
            string key = RouteKey(ctx);
            WebAppInstance? instance = Find(key);
            if (instance == null) return Results.NotFound();

            if (!TokenOk(ctx, instance) && SessionOf(ctx, instance) == null)
                return Results.Json(new { ok = false, kind = "unauthorized", message = "需要会话或应用令牌" },
                    Json, statusCode: 401);

            return Results.Json(Manifest(instance), Json);
        });

        app.MapPost("/app/{key}/api/{event}", async (HttpContext ctx) =>
        {
            long started = Environment.TickCount64;
            string key = RouteKey(ctx);
            string eventName = ctx.Request.RouteValues["event"]?.ToString() ?? "";

            WebAppInstance? instance = Find(key);
            if (instance == null) return Results.NotFound();

            if (!TokenOk(ctx, instance))
                return Results.Json(new { ok = false, kind = "unauthorized", message = "应用令牌不对" },
                    Json, statusCode: 401);

            if (!instance.Definition.Events.TryGetValue(eventName, out WebEventHandler? handler))
                return Results.Json(new { ok = false, kind = "notFound", message = "没有这个事件" },
                    Json, statusCode: 404);

            Dictionary<string, Value>? values = null;
            if (ctx.Request.ContentLength is > 0 || ctx.Request.Headers.ContainsKey("Transfer-Encoding"))
            {
                if (!ctx.Request.HasJsonContentType())
                    return Results.Json(new { ok = false, kind = "invalid", message = "请求要是 JSON" },
                        Json, statusCode: 415);

                try
                {
                    WebEventRequest? body = await JsonSerializer.DeserializeAsync<WebEventRequest>(
                        ctx.Request.Body, Json, ctx.RequestAborted);
                    values = body?.Values;
                }
                catch (Exception)
                {
                    return Results.Json(new { ok = false, kind = "invalid", message = "请求内容看不懂" },
                        Json, statusCode: 400);
                }
            }

            if (handler.Kind == WebEventKind.Action)
            {
                (bool ok, string? runId, string message) = WebActionRunner.Start(handler.Target, values);
                instance.TrackRun(runId);
                WebAudit.Default.Append(new WebAuditEntry(
                    DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), instance.Key, null, eventName,
                    ok ? "ok" : "busy", (int)Math.Max(0, Environment.TickCount64 - started), null, "api"));

                return ok
                    ? Results.Json(new { ok = true, runId, status = message }, Json)
                    : Results.Json(new { ok = false, kind = "busy", message }, Json, statusCode: 409);
            }

            WebAppSession? session = instance.ApiSession();
            if (session == null) return Results.NotFound();

            string action = handler.Kind switch
            {
                WebEventKind.Sub => "sub:" + handler.Target,
                WebEventKind.Set => "set:" + handler.Target + "=" + (handler.Value ?? ""),
                _ => handler.Target.Length == 0 ? "close" : "close:" + handler.Target,
            };

            var done = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
            Dictionary<string, Value> eventState = instance.DataOf(session);
            if (values is { Count: > 0 })
            {
                int count = 0;
                foreach (KeyValuePair<string, Value> pair in values)
                {
                    if (++count > 128) break;
                    if (string.IsNullOrWhiteSpace(pair.Key)) continue;
                    eventState[pair.Key] = pair.Value;
                }
            }

            if (!instance.TryEnqueue(session,
                    new UiEvent("api", "api", action, State: eventState, Done: done)))
                return Results.Json(new { ok = false, kind = "busy", message = "这个应用正忙：稍等一下" },
                    Json, statusCode: 429);

            Exception? failure;
            try
            {
                failure = await done.Task.WaitAsync(TimeSpan.FromSeconds(60), ctx.RequestAborted);
            }
            catch (TimeoutException)
            {
                return Results.Json(new { ok = false, kind = "timeout", message = "事件执行超过 60 秒" },
                    Json, statusCode: 504);
            }
            catch (OperationCanceledException) when (!ctx.RequestAborted.IsCancellationRequested)
            {
                return Results.Json(new { ok = false, kind = "busy", message = "事件被更新的请求挤掉了" },
                    Json, statusCode: 429);
            }

            if (failure != null)
            {
                (int status, string kind, string message) = MapFailure(failure);
                WebAudit.Default.Append(new WebAuditEntry(
                    DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), instance.Key, null, eventName,
                    "failed", (int)Math.Max(0, Environment.TickCount64 - started), null, kind));
                return Results.Json(new { ok = false, kind, message }, Json, statusCode: status);
            }

            WebAudit.Default.Append(new WebAuditEntry(
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), instance.Key, null, eventName,
                "ok", (int)Math.Max(0, Environment.TickCount64 - started), null, "api"));

            return Results.Json(new
            {
                ok = true,
                data = instance.DataOf(session),
                closed = instance.IsClosed,
            }, Json);
        });

        app.MapGet("/app/{key}/runs/{id}", (HttpContext ctx) =>
        {
            string key = RouteKey(ctx);
            string runId = ctx.Request.RouteValues["id"]?.ToString() ?? "";

            WebAppInstance? instance = Find(key);
            if (instance == null) return Results.NotFound();

            if (!TokenOk(ctx, instance) && SessionOf(ctx, instance) == null)
                return Results.Json(new { ok = false, kind = "unauthorized", message = "需要会话或应用令牌" },
                    Json, statusCode: 401);

            if (!instance.OwnsRun(runId))
                return Results.Json(new { ok = false, kind = "notFound", message = "不是这个应用拉起的运行" },
                    Json, statusCode: 404);

            string status = WebActionRunner.Status(runId) ?? "finished";
            return Results.Json(new { ok = true, runId, status }, Json);
        });

        app.MapPost("/app/{key}/runs/{id}/stop", (HttpContext ctx) =>
        {
            string key = RouteKey(ctx);
            string runId = ctx.Request.RouteValues["id"]?.ToString() ?? "";

            WebAppInstance? instance = Find(key);
            if (instance == null) return Results.NotFound();

            if (!TokenOk(ctx, instance) && SessionOf(ctx, instance) == null)
                return Results.Json(new { ok = false, kind = "unauthorized", message = "需要会话或应用令牌" },
                    Json, statusCode: 401);

            if (!instance.OwnsRun(runId))
                return Results.Json(new { ok = false, kind = "notFound", message = "不是这个应用拉起的运行" },
                    Json, statusCode: 404);

            bool stopped = WebActionRunner.Stop(runId);
            return Results.Json(new { ok = true, runId, stopped }, Json);
        });
        app.MapPost("/app/{key}/event", async (HttpContext ctx) =>
        {
            string key = RouteKey(ctx);
            long started = Environment.TickCount64;
            WebAppInstance? instance = Find(key);
            if (instance == null) return Results.NotFound();

            WebAppSession? session = SessionOf(ctx, instance);
            if (session == null)
                return Results.Json(new { ok = false, kind = "unauthorized", message = "请先登录" }, Json, statusCode: 401);

            if (!ctx.Request.HasJsonContentType())
                return Results.Json(new { ok = false, kind = "invalid", message = "请求要是 JSON" }, Json, statusCode: 415);

            if (!CsrfOk(ctx, session))
            {
                Audit(instance, session, "event", "denied", started, "csrf");
                return Results.Json(new { ok = false, kind = "forbidden", message = "会话校验失败：刷新页面再试" }, Json, statusCode: 403);
            }

            if (!SameOrigin(ctx))
            {
                Audit(instance, session, "event", "denied", started, "origin");
                return Results.Json(new { ok = false, kind = "forbidden", message = "只接受同源请求" }, Json, statusCode: 403);
            }

            if (session.Record.Role != WebRole.Operator)
            {
                Audit(instance, session, "event", "denied", started, "readonly");
                return Results.Json(new { ok = false, kind = "forbidden", message = "只读账号不能操作" }, Json, statusCode: 403);
            }

            WebEventRequest? request;
            try
            {
                request = await JsonSerializer.DeserializeAsync<WebEventRequest>(
                    ctx.Request.Body, Json, ctx.RequestAborted);
            }
            catch (Exception)
            {
                return Results.Json(new { ok = false, kind = "invalid", message = "请求内容看不懂" }, Json, statusCode: 400);
            }

            string eventName = (request?.Event ?? "").Trim();
            if (eventName.Length == 0)
                return Results.Json(new { ok = false, kind = "invalid", message = "缺少事件名" }, Json, statusCode: 400);

            if (!instance.Definition.Events.TryGetValue(eventName, out WebEventHandler? handler))
            {
                Audit(instance, session, eventName, "denied", started, "unknown_event");
                return Results.Json(new { ok = false, kind = "notFound", message = "没有这个事件" }, Json, statusCode: 404);
            }

            if (handler.Kind == WebEventKind.Action)
            {
                (bool ok, string? runId, string message) = WebActionRunner.Start(handler.Target, request?.Values);
                instance.TrackRun(runId);
                Audit(instance, session, eventName, ok ? "ok" : "busy", started, "action");

                return ok
                    ? Results.Json(new { ok = true, runId, status = message }, Json)
                    : Results.Json(new { ok = false, kind = "busy", message }, Json, statusCode: 409);
            }

            string action = handler.Kind switch
            {
                WebEventKind.Sub => "sub:" + handler.Target,
                WebEventKind.Set => "set:" + handler.Target + "=" + (handler.Value ?? ""),
                _ => handler.Target.Length == 0 ? "close" : "close:" + handler.Target,
            };

            var done = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);

            // 页面提交的表单值并进这次事件的状态：子动作读到的就是用户刚填的东西。
            // 只做增量覆盖，不写回会话数据——回写的只有子动作声明的输出。
            Dictionary<string, Value> eventState = instance.DataOf(session);
            if (request?.Values is { Count: > 0 } values)
            {
                int count = 0;
                foreach (KeyValuePair<string, Value> pair in values)
                {
                    if (++count > 128) break;
                    if (string.IsNullOrWhiteSpace(pair.Key)) continue;
                    eventState[pair.Key] = pair.Value;
                }
            }

            var uiEvent = new UiEvent(
                string.IsNullOrWhiteSpace(request?.Kind) ? "click" : request!.Kind!,
                request?.Control,
                action,
                State: eventState,
                Done: done);

            if (!instance.TryEnqueue(session, uiEvent))
            {
                Audit(instance, session, eventName, "busy", started, null);
                return Results.Json(new { ok = false, kind = "busy", message = "这个应用正忙：稍等一下再点" }, Json, statusCode: 429);
            }

            Exception? failure;
            try
            {
                failure = await done.Task.WaitAsync(TimeSpan.FromSeconds(60), ctx.RequestAborted);
            }
            catch (TimeoutException)
            {
                Audit(instance, session, eventName, "failed", started, "timeout");
                return Results.Json(new { ok = false, kind = "timeout", message = "事件执行超过 60 秒" }, Json, statusCode: 504);
            }
            catch (OperationCanceledException) when (!ctx.RequestAborted.IsCancellationRequested)
            {
                Audit(instance, session, eventName, "busy", started, "dropped");
                return Results.Json(new { ok = false, kind = "busy", message = "事件被更新的请求挤掉了" }, Json, statusCode: 429);
            }

            if (failure != null)
            {
                (int status, string kind, string message) = MapFailure(failure);
                Audit(instance, session, eventName, "failed", started, kind);
                return Results.Json(new { ok = false, kind, message }, Json, statusCode: status);
            }

            Audit(instance, session, eventName, "ok", started, null);
            return Results.Json(new
            {
                ok = true,
                data = instance.DataOf(session),
                closed = instance.IsClosed,
            }, Json);
        });

        app.MapGet("/app/{key}/events", async (HttpContext ctx) =>
        {
            string key = RouteKey(ctx);
            WebAppInstance? instance = Find(key);
            if (instance == null) return Results.NotFound();

            WebAppSession? session = SessionOf(ctx, instance);
            if (session == null) return Results.Json(new { ok = false, message = "请先登录" }, Json, statusCode: 401);

            ctx.Response.StatusCode = StatusCodes.Status200OK;
            ctx.Response.ContentType = "text/event-stream";
            ctx.Response.Headers.CacheControl = "no-cache";
            await ctx.Response.WriteAsync(": connected\n\n");
            await ctx.Response.Body.FlushAsync(ctx.RequestAborted);

            var channel = Channel.CreateBounded<string>(new BoundedChannelOptions(SseQueue)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = false,
            });

            Guid id = instance.Subscribe(session.Record.Id, channel);
            try
            {
                // 先补一份当前状态：另一个标签页 / 刚打开时不用等下一次变化。
                string data = JsonSerializer.Serialize(instance.DataOf(session), Json);
                await ctx.Response.WriteAsync($"event: data\ndata: {data}\n\n", ctx.RequestAborted);
                await ctx.Response.Body.FlushAsync(ctx.RequestAborted);

                while (!ctx.RequestAborted.IsCancellationRequested)
                {
                    using var delay = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
                    delay.CancelAfter(TimeSpan.FromSeconds(15));

                    try
                    {
                        if (!await channel.Reader.WaitToReadAsync(delay.Token)) break;

                        while (channel.Reader.TryRead(out string? frame))
                            await ctx.Response.WriteAsync(frame, ctx.RequestAborted);

                        await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
                    }
                    catch (OperationCanceledException) when (!ctx.RequestAborted.IsCancellationRequested)
                    {
                        await ctx.Response.WriteAsync(": ping\n\n", ctx.RequestAborted);
                        await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
                    }
                }
            }
            catch (OperationCanceledException) { /* 页面关了 */ }
            finally
            {
                instance.Unsubscribe(id);
                try { channel.Writer.TryComplete(); } catch { /* 已释放 */ }
            }

            return Results.Empty;
        });

        try
        {
            app.StartAsync().GetAwaiter().GetResult();
        }
        catch
        {
            // 端口被占等：StartAsync 失败时 WebApplication 不会被 StopCore 接管，必须在这里释放。
            try { app.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
            catch { /* 释放失败不掩盖原始异常 */ }
            throw;
        }

        _app = app;
        _port = settings.Port;
        LastError = null;

        _ = app.WaitForShutdownAsync().ContinueWith(t =>
        {
            if (t.IsFaulted) AppLog.Warn("Web", $"Web 应用服务意外结束：{t.Exception?.GetBaseException().Message}");
        }, TaskScheduler.Default);

        AppLog.Info("Web", $"Web 应用服务已启动：{url}/app/");
    }

    /// <summary>
    /// 端口 / 绑定变了要换服务。换端口是「先在新端口起好，再停旧的」——新端口起不来时旧服务照常跑，
    /// 不能先把用户正在用的应用弄停；同端口只换绑定（局域网开关 / HTTPS）没法并存两个 listener，
    /// 只能先停再起，起不来按旧绑定回滚。
    /// </summary>
    private static void EnsureStarted(WebSettings settings)
    {
        int port = WebSettings.NormalizePort(settings.Port);
        bool https = settings.Tls == WebTlsMode.Auto;
        if (_app != null && _port == port && _allowLan == settings.AllowLan && _https == https) return;

        if (_app != null && _port == port)
        {
            bool oldAllowLan = _allowLan;
            bool oldHttps = _https;
            StopCore();
            try
            {
                Start(settings);
            }
            catch (Exception ex)
            {
                RestoreBinding(settings, port, oldAllowLan, oldHttps);
                LastError = ex.Message;
                throw new InvalidOperationException(
                    $"Web 应用服务换绑定失败（端口 {port}）：{ex.Message}", ex);
            }

            return;
        }

        WebApplication? previous = _app;
        int previousPort = _port;
        _app = null;
        _port = 0;

        try
        {
            Start(settings);
        }
        catch (Exception ex)
        {
            _app = previous;
            _port = previousPort;
            LastError = ex.Message;
            throw new InvalidOperationException(
                $"Web 应用服务起不来（端口 {port} 可能被占用）：{ex.Message}", ex);
        }

        if (previous != null) StopApp(previous);
    }

    /// <summary>同端口换绑定失败后用旧值把服务拉回来：宁可用旧的，也别两个都没了。</summary>
    private static void RestoreBinding(WebSettings settings, int port, bool allowLan, bool https)
    {
        try
        {
            Start(new WebSettings
            {
                Enabled = settings.Enabled,
                Port = port,
                AllowLan = allowLan,
                Tls = https ? WebTlsMode.Auto : WebTlsMode.Off,
                CertificatePath = settings.CertificatePath,
                CertificatePassword = settings.CertificatePassword,
            });
        }
        catch (Exception ex)
        {
            AppLog.Warn("Web", $"Web 应用服务回滚绑定失败：{ex.Message}");
        }
    }

    private static void StopCore()
    {
        var app = _app;
        _app = null;
        _port = 0;
        if (app != null) StopApp(app);
    }

    private static void StopApp(WebApplication app)
    {
        Task previous = _stopTask;
        _stopTask = Task.Run(async () =>
        {
            try { await previous.ConfigureAwait(false); } catch { /* 上一轮失败不影响这一轮 */ }
            try { await app.StopAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); }
            catch (Exception ex) { AppLog.Warn("Web", $"停止 Web 应用服务超时：{ex.Message}"); }
            try { await app.DisposeAsync().ConfigureAwait(false); }
            catch { /* 进程退出 / 已释放 */ }
        });
    }

    /// <summary>应用级令牌：<c>Authorization: Bearer wa_…</c> 或 <c>X-LTools-Token</c>。</summary>
    private static bool TokenOk(HttpContext ctx, WebAppInstance instance)
    {
        string provided = ctx.Request.Headers.Authorization.ToString();
        if (provided.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            provided = provided[7..].Trim();
        else
            provided = ctx.Request.Headers["X-LTools-Token"].ToString().Trim();

        return TokenUtil.Equals(provided, instance.Access.Token);
    }

    /// <summary>事件与输入输出声明（第三方接入用）；不返回密码 / 令牌。</summary>
    private static object Manifest(WebAppInstance instance)
    {
        var events = new List<object>();

        foreach (KeyValuePair<string, WebEventHandler> pair in instance.Definition.Events)
        {
            WebEventHandler handler = pair.Value;
            var inputs = new List<string>();
            var outputs = new List<string>();

            if (handler.Kind == WebEventKind.Sub)
            {
                SubActionDef? def = instance.Engine.ResolveSubAction(instance.State, handler.Target);
                if (def != null)
                {
                    foreach (VariableDef variable in def.Variables)
                    {
                        if (string.IsNullOrWhiteSpace(variable.Key)) continue;
                        if (variable.Direction == VariableDirection.input) inputs.Add(variable.Key);
                        else if (variable.Direction == VariableDirection.output) outputs.Add(variable.Key);
                    }
                }
            }

            events.Add(new
            {
                name = pair.Key,
                kind = handler.Kind.ToString().ToLowerInvariant(),
                target = handler.Target,
                value = handler.Value,
                inputs,
                outputs,
            });
        }

        return new
        {
            ok = true,
            app = new
            {
                key = instance.Key,
                name = instance.Name,
                auth = WebAuthModes.Name(instance.Access.Auth),
                dataScope = instance.Shared ? "shared" : "session",
                url = instance.Url,
            },
            events,
        };
    }
    private static string RouteKey(HttpContext ctx) =>
        ctx.Request.RouteValues["key"]?.ToString() ?? "";

    private static WebAppSession? SessionOf(HttpContext ctx, WebAppInstance instance)
    {
        string? id = ctx.Request.Cookies[CookieName(instance.Key)];
        return instance.FindSession(id);
    }

    private static string CookieName(string key) => "ltw_" + key;

    private static void SetCookie(HttpContext ctx, WebAppInstance instance, string sessionId)
    {
        ctx.Response.Cookies.Append(CookieName(instance.Key), sessionId, new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Strict,
            Secure = ctx.Request.IsHttps,
            Path = "/app/" + instance.Key,
            IsEssential = true,
            MaxAge = TimeSpan.FromHours(12),
        });
    }

    private static void ClearCookie(HttpContext ctx, string key) =>
        ctx.Response.Cookies.Delete(CookieName(key), new CookieOptions { Path = "/app/" + key });

    private static bool CsrfOk(HttpContext ctx, WebAppSession session)
    {
        string provided = ctx.Request.Headers["X-LTools-CSRF"].ToString();
        return provided.Length > 0
               && string.Equals(provided, session.Record.Csrf, StringComparison.Ordinal);
    }

    /// <summary>带 Origin 的 POST 必须是同源；不带 Origin（curl / 脚本）放行，令牌在 Cookie 里。</summary>
    private static bool SameOrigin(HttpContext ctx)
    {
        string origin = ctx.Request.Headers.Origin.ToString();
        if (origin.Length == 0) return true;

        return Uri.TryCreate(origin, UriKind.Absolute, out Uri? uri)
               && string.Equals(uri.Host, ctx.Request.Host.Host, StringComparison.OrdinalIgnoreCase)
               && uri.Port == ctx.Request.Host.Port;
    }

    private static string KeyFromPath(PathString path)
    {
        string[] parts = (path.Value ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 && parts[0].Equals("app", StringComparison.OrdinalIgnoreCase) ? parts[1] : "";
    }

    private static bool IsLanAddress(IPAddress remote)
    {
        if (remote.IsIPv4MappedToIPv6) remote = remote.MapToIPv4();

        foreach (LanEndpoint endpoint in LanAddress.Candidates())
            if (endpoint.Contains(remote)) return true;

        return false;
    }

    private static bool IsLocalHost(string host) =>
        host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)
        || host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || host.Equals("::1", StringComparison.Ordinal)
        || host.Equals("[::1]", StringComparison.Ordinal);

    private static async Task LoginPage(HttpContext ctx, WebAppInstance instance,
        string? error, int status)
    {
        bool withUser = instance.Access.Auth == WebAuthMode.Users;
        string html = WebAppAssets.Login(instance.Name, withUser, error);

        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "text/html; charset=utf-8";
        ctx.Response.Headers["Content-Security-Policy"] = Csp;
        await ctx.Response.WriteAsync(html);
    }

    private static async Task NotFoundPage(HttpContext ctx, string message)
    {
        ctx.Response.StatusCode = StatusCodes.Status404NotFound;
        ctx.Response.ContentType = "text/html; charset=utf-8";
        await ctx.Response.WriteAsync(
            "<!doctype html><meta charset=\"utf-8\"><title>LTools</title>" +
            "<p style=\"font:15px system-ui;padding:24px\">" + WebUtility.HtmlEncode(message) + "</p>");
    }

    private static (int Status, string Kind, string Message) MapFailure(Exception failure) => failure switch
    {
        ActionException action => action.Kind switch
        {
            ActionErrorKind.notFound => (404, "notFound", action.Message),
            ActionErrorKind.precondition => (400, "precondition", action.Message),
            ActionErrorKind.timeout => (504, "timeout", action.Message),
            _ => (400, "failed", action.Message),
        },
        OperationCanceledException => (429, "busy", "事件被取消了：稍后再试"),
        _ => (500, "failed", "事件执行失败：" + failure.Message),
    };

    private static void Audit(WebAppInstance instance, WebAppSession session, string @event,
        string result, long started, string? detail)
    {
        WebAudit.Default.Append(new WebAuditEntry(
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            instance.Key,
            session.Record.User,
            @event,
            result,
            (int)Math.Max(0, Environment.TickCount64 - started),
            null,
            detail));
    }
}

/// <summary>注册一个 Web 应用需要的东西：定义、凭据、初始状态、执行上下文。</summary>
internal sealed record WebAppRegistration(
    string Key,
    string Name,
    WebAppDefinition Definition,
    WebAppAccess Access,
    bool Shared,
    Dictionary<string, Value> Initial,
    ActionEngine Engine,
    ActionRunState State);

/// <summary>运行中的应用（管理器 / 状态回执）。</summary>
internal sealed record WebAppInfo(
    string Key,
    string Name,
    string Url,
    string? LanUrl,
    int Sessions,
    int Runs,
    int Subscribers,
    bool Shared,
    string Auth,
    long StartedAt,
    string? LastError);

/// <summary>页面事件请求体：只有事件名与表单值，**不接受 handler / 动作 id**。</summary>
internal sealed record WebEventRequest(
    string? Event,
    Dictionary<string, Value>? Values,
    string? Kind,
    string? Control);
