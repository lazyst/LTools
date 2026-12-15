using System.Collections.Concurrent;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Api;
using LTools.Core.Running;
using LTools.Core.Storage;
using LTools.Features.Running;

namespace LTools.Features.Api;

/// <summary>
/// 本地接口：只绑 <c>127.0.0.1</c>、Bearer 令牌、默认关闭的 HTTP 入口。
/// </summary>
/// <remarks>
/// <para>
/// 运行真源在执行器，接口也放在这里：<c>/api/exec</c> 直接走 <see cref="RunCoordinator"/>，
/// 事件直接订阅 <see cref="RunEvents"/>，不另做一份跨进程状态。
/// </para>
/// <para>
/// 威胁模型：同用户的本地进程拿到令牌就能执行管理员动作；文件 ACL 只挡其他用户，**不宣称强隔离**。
/// 所以默认关闭、<see cref="ApiSettings.AllowExec"/> 单独开、只绑环回、限流、校验 Host / Content-Type / 请求体。
/// </para>
/// <para>
/// 关停纪律与 MCP 相同：<see cref="Stop"/> 只把关停排后台，绝不在调用线程上等（UI 线程 / 链路 5 秒超时）。
/// </para>
/// </remarks>
internal static class ApiHost
{
    private const long MaxBodyBytes = 1024 * 1024;
    private const int SseQueue = 256;

    /// <summary>一个来源 10 秒内最多 120 次请求：够脚本正常用，也不给猜令牌留空间。</summary>
    private const int RateLimit = 120;
    private const int RateWindowSeconds = 10;

    private static readonly object Gate = new();
    private static readonly object ApplyGate = new();

    private static WebApplication? _app;
    private static int _port;
    private static volatile bool _running;
    private static Task _stopTask = Task.CompletedTask;

    private static readonly ConcurrentDictionary<Guid, Channel<RunSnapshot>> Subscribers = new();

    /// <summary>先写基线快照、再登记订阅者：两件事必须原子，否则客户端可能先收到 finished 再收到过时的 started。</summary>
    private static readonly object SubGate = new();
    private static bool _subscribed;

    public static bool IsRunning => _running;

    public static int RunningPort => _port;

    public static string? LastError { get; private set; }

    /// <summary>读配置并起停（启动、设置页保存、端口变更都走这里）。</summary>
    public static void Apply()
    {
        lock (ApplyGate)
        {
            Task pending;
            lock (Gate)
            {
                // 没跑过就不进 StopCore：StopCore 引用 WebApplication，JIT 一次就会加载
                // ASP.NET Core 整套。默认关闭本地接口时不碰它。
                if (_running) StopCore();
                pending = _stopTask;
            }

            try { pending.Wait(TimeSpan.FromSeconds(8)); }
            catch (Exception ex) { AppLog.Warn("Api", $"等待上一次接口关闭超时：{ex.Message}"); }

            lock (Gate)
            {
                ApiSettings settings = ApiSettings.Load();
                LastError = null;
                if (!settings.Enabled) return;

                try
                {
                    Start(settings);
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                    AppLog.Error("Api", $"本地接口启动失败（端口 {settings.Port}）：{ex.Message}", ex);
                    try
                    {
                        settings.LastError = ex.Message;
                        settings.Save();
                    }
                    catch { /* 写配置失败不影响已失败的启动 */ }
                }
            }
        }
    }

    /// <summary>按给定配置起服务（自测 / 冒烟用；正式入口只有 <see cref="Apply"/>）。</summary>
    internal static void Start(ApiSettings settings)
    {
        string url = $"http://127.0.0.1:{settings.Port}";
        string token = settings.Token;
        bool allowExec = settings.AllowExec;
        ApiRateLimiter limiter = new(RateLimit, RateWindowSeconds * 1000L);

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(ApiHost).Assembly.GetName().Name ?? "LTools",
            EnvironmentName = Environments.Production,
            Args = Array.Empty<string>(),
        });

        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls(url);
        builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = MaxBodyBytes);

        var app = builder.Build();

        app.Use(async (ctx, next) =>
        {
            if (ctx.Connection.RemoteIpAddress is { } remote && !IPAddress.IsLoopback(remote))
            {
                ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            string host = ctx.Request.Host.Host;
            if (!(host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)
                  || host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                  || host.Equals("::1", StringComparison.Ordinal)))
            {
                ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            if (!ctx.Request.Path.StartsWithSegments("/api"))
            {
                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            if (ctx.Request.ContentLength is > MaxBodyBytes)
            {
                ctx.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
                return;
            }

            string client = ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            long now = Environment.TickCount64;
            if (!limiter.TryAcquire(client, now))
            {
                ctx.Response.Headers.RetryAfter = limiter.RetryAfterSeconds(client, now).ToString();
                ctx.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                return;
            }

            // /api 是唯一不要令牌的地址（只回名字 / 版本，给 curl 探活）。
            if (HttpMethods.IsGet(ctx.Request.Method) && ctx.Request.Path.Equals("/api", StringComparison.Ordinal))
            {
                await next();
                return;
            }

            if (!ApiSettings.TokenEquals(ProvidedToken(ctx), token))
            {
                ApiAudit.Write("auth", ctx.Request.Path.Value ?? "", "unauthorized", 0, ctx);
                ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await ctx.Response.WriteAsync("unauthorized");
                return;
            }

            if (HttpMethods.IsPost(ctx.Request.Method) && !allowExec)
            {
                ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                await ctx.Response.WriteAsync("allow_exec_disabled");
                return;
            }

            // 只有带请求体的 POST 才要求 JSON；停止运行这类空 POST 不逼客户端造一个 Content-Type。
            bool hasBody = ctx.Request.ContentLength is > 0 ||
                           ctx.Request.Headers.ContainsKey("Transfer-Encoding");
            if (HttpMethods.IsPost(ctx.Request.Method) && hasBody && !ctx.Request.HasJsonContentType())
            {
                ctx.Response.StatusCode = StatusCodes.Status415UnsupportedMediaType;
                return;
            }

            await next();
        });

        app.MapGet("/api", () => Results.Json(new { name = "LTools", version = "1" }));

        app.MapPost("/api/exec", async (HttpContext ctx) =>
        {
            long started = Environment.TickCount64;
            ApiExecRequest? request;
            try
            {
                request = await JsonSerializer.DeserializeAsync<ApiExecRequest>(
                    ctx.Request.Body, JsonOptions, ctx.RequestAborted);
            }
            catch (Exception)
            {
                return Json(400, new { error = "invalid_json" });
            }

            if (request == null || string.IsNullOrWhiteSpace(request.Action))
                return Json(400, new { error = "action_required" });

            ActionDto? action = ActionRegistry.FindById(request.Action.Trim());
            if (action?.Program == null)
                return Json(404, new { error = "action_not_found" });

            if (action.Program.Resident)
                return Json(409, new { error = "resident_action" });

            IReadOnlyList<VariableDef> inputs = ActionParams.InputsOf(action.Program);
            var byName = inputs.ToDictionary(v => v.Key, StringComparer.OrdinalIgnoreCase);
            var values = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase);

            if (request.Variables != null)
            {
                foreach (var pair in request.Variables)
                {
                    if (!byName.ContainsKey(pair.Key))
                        return Json(400, new { error = "unknown_variable", name = pair.Key });
                    values[pair.Key] = pair.Value;
                }
            }

            var job = new RunJob
            {
                Program = action.Program,
                Name = action.Name,
                ActionId = action.Id,
                Source = RunSource.Api,
                InitialVariables = values,
                NeedsAsk = false,
                Notify = false,
                ResourceRoot = ActionStore.ResourceRootFor(action.Id),
            };

            var (submission, handle) = RunCoordinator.SubmitCore(job);
            if (submission is not (RunSubmission.Started or RunSubmission.Queued) || handle == null)
            {
                ApiAudit.Write("exec", action.Id, "rejected", Environment.TickCount64 - started, ctx);
                return Json(409, new { error = "not_started", submission = submission.ToString() });
            }

            object response = new
            {
                runId = handle.RunId,
                status = handle.Status.ToString(),
                action = action.Id,
            };

            if (request.Wait)
            {
                bool finished = await handle.WaitAsync(TimeSpan.FromSeconds(60), ctx.RequestAborted);
                ApiAudit.Write("exec", action.Id, finished ? "finished" : "accepted",
                    Environment.TickCount64 - started, ctx);
                if (ctx.RequestAborted.IsCancellationRequested) return Results.Empty;
                if (!finished)
                    return Json(202, new { runId = handle.RunId, status = handle.Status.ToString() });

                return Json(200, Snapshot(handle));
            }

            ApiAudit.Write("exec", action.Id, "accepted", Environment.TickCount64 - started, ctx);
            return Json(submission == RunSubmission.Queued ? 202 : 200, response);
        });

        app.MapGet("/api/runs", () =>
        {
            var all = RunRegistry.SnapshotActive()
                .Concat(RunRegistry.SnapshotRecent())
                .GroupBy(h => h.RunId, StringComparer.Ordinal)
                .Select(g => g.First())
                .OrderByDescending(h => h.StartedTick)
                .Take(100)
                .Select(Snapshot)
                .ToArray();
            return Results.Json(new { runs = all }, JsonOptions);
        });

        app.MapGet("/api/runs/{id}", (string id) =>
        {
            if (!RunRegistry.TryGet(id, out RunHandle? handle) || handle == null)
                return Results.Json(new { error = "run_not_found" }, JsonOptions, statusCode: 404);
            return Results.Json(Snapshot(handle), JsonOptions);
        });

        app.MapPost("/api/runs/{id}/stop", (string id, HttpContext ctx) =>
        {
            long started = Environment.TickCount64;
            bool stopped = RunCoordinator.Cancel(id, RunStopReason.user);
            if (stopped) RunCoordinator.CancelFamily(id);
            ApiAudit.Write("stop", id, stopped ? "stopped" : "not_found",
                Environment.TickCount64 - started, ctx);
            return Results.Json(new { runId = id, stopped }, JsonOptions, statusCode: stopped ? 200 : 404);
        });

        app.MapGet("/api/events", async (HttpContext ctx) =>
        {
            ctx.Response.StatusCode = StatusCodes.Status200OK;
            ctx.Response.ContentType = "text/event-stream";
            ctx.Response.Headers.CacheControl = "no-cache";
            await ctx.Response.WriteAsync(": connected\n\n");
            await ctx.Response.Body.FlushAsync(ctx.RequestAborted);

            var id = Guid.NewGuid();
            var channel = Channel.CreateBounded<RunSnapshot>(new BoundedChannelOptions(SseQueue)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = false,
            });
            try
            {
                // 订阅之前已经在跑的，先补一遍当前状态（客户端按 started/queued 当快照用）。
                // 补基线 + 登记订阅者要在同一把锁里：否则发布会把新事件插在基线前面。
                lock (SubGate)
                {
                    foreach (RunHandle running in RunRegistry.SnapshotActive())
                        channel.Writer.TryWrite(RunSnapshot.From(running));
                    Subscribers[id] = channel;
                }
                await Flush(ctx, channel);

                while (!ctx.RequestAborted.IsCancellationRequested)
                {
                    using var delay = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
                    delay.CancelAfter(TimeSpan.FromSeconds(15));

                    try
                    {
                        if (!await channel.Reader.WaitToReadAsync(delay.Token)) break;
                        await Flush(ctx, channel);
                    }
                    catch (OperationCanceledException) when (!ctx.RequestAborted.IsCancellationRequested)
                    {
                        await ctx.Response.WriteAsync(": ping\n\n", ctx.RequestAborted);
                        await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
                    }
                }
            }
            catch (OperationCanceledException) { /* 客户端断开 */ }
            finally
            {
                Subscribers.TryRemove(id, out _);
                try { channel.Writer.TryComplete(); } catch { /* 已释放 */ }
            }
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
        _running = true;
        LastError = null;
        Subscribe();

        if (!string.IsNullOrWhiteSpace(settings.LastError))
        {
            try
            {
                settings.LastError = null;
                settings.Save();
            }
            catch { /* 写配置失败不影响已启动的服务 */ }
        }

        _ = app.WaitForShutdownAsync().ContinueWith(t =>
        {
            if (t.IsFaulted) AppLog.Warn("Api", $"本地接口意外结束：{t.Exception?.GetBaseException().Message}");
        }, TaskScheduler.Default);

        AppLog.Info("Api", $"本地接口已启动：{url}/api（执行开关 {(allowExec ? "开" : "关")}）");
    }

    /// <summary>停服务（退出 / 改端口）：只排后台，不在调用线程等。</summary>
    public static void Stop()
    {
        lock (Gate)
        {
            if (_running) StopCore();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void StopCore()
    {
        _running = false;
        Unsubscribe();
        CloseSubscribers();

        var app = _app;
        _app = null;
        _port = 0;
        if (app == null) return;

        Task previous = _stopTask;
        _stopTask = Task.Run(async () =>
        {
            try { await previous.ConfigureAwait(false); } catch { /* 上一轮失败不影响这一轮 */ }
            try { await app.StopAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); }
            catch (Exception ex) { AppLog.Warn("Api", $"停止本地接口超时：{ex.Message}"); }
            try { await app.DisposeAsync().ConfigureAwait(false); }
            catch { /* 进程退出 / 已释放 */ }
        });
    }

    private static void Subscribe()
    {
        if (_subscribed) return;
        RunEvents.Changed += OnRunChanged;
        _subscribed = true;
    }

    private static void Unsubscribe()
    {
        if (!_subscribed) return;
        RunEvents.Changed -= OnRunChanged;
        _subscribed = false;
    }

    private static void OnRunChanged(RunSnapshot snapshot)
    {
        // 与 /api/events 的「补基线 + 登记」互斥，保证基线一定排在新事件前面。
        lock (SubGate)
        {
            foreach (Channel<RunSnapshot> channel in Subscribers.Values)
            {
                try { channel.Writer.TryWrite(snapshot); }
                catch { /* 慢客户端已断开 */ }
            }
        }
    }

    private static void CloseSubscribers()
    {
        lock (SubGate)
        {
            foreach (var pair in Subscribers)
            {
                Subscribers.TryRemove(pair.Key, out _);
                try { pair.Value.Writer.TryComplete(); } catch { /* 已释放 */ }
            }
        }
    }

    private static async Task Flush(HttpContext ctx, Channel<RunSnapshot> channel)
    {
        while (channel.Reader.TryRead(out RunSnapshot? snapshot))
            await WriteSse(ctx, snapshot);
        await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
    }

    private static async Task WriteSse(HttpContext ctx, RunSnapshot snapshot)
    {
        string json = JsonSerializer.Serialize(snapshot, JsonOptions);
        await ctx.Response.WriteAsync($"event: {EventName(snapshot)}\ndata: {json}\n\n", ctx.RequestAborted);
    }

    internal static string EventName(RunSnapshot snapshot) => snapshot.Status switch
    {
        RunStatus.queued => "queued",
        RunStatus.running => "started",
        RunStatus.cancelled => "cancelled",
        _ => "finished",
    };

    private static object Snapshot(RunHandle handle) => new
    {
        runId = handle.RunId,
        action = handle.ActionId,
        label = handle.Label,
        parentRunId = handle.ParentRunId,
        status = handle.Status.ToString(),
        stopReason = handle.StopReason.ToString(),
        done = handle.IsFinished,
        completed = handle.Completed,
        stopped = handle.Stopped,
        error = handle.Error,
        steps = handle.Steps,
        elapsedMs = handle.ElapsedMs,
    };

    private static IResult Json(int status, object body) =>
        Results.Json(body, JsonOptions, statusCode: status);

    private static string ProvidedToken(HttpContext ctx)
    {
        string auth = ctx.Request.Headers.Authorization.ToString();
        if (auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return auth[7..].Trim();

        string header = ctx.Request.Headers["X-LTools-Token"].ToString();
        return header.Length > 0 ? header.Trim() : "";
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private sealed record ApiExecRequest(string? Action, Dictionary<string, Value>? Variables, bool Wait);
}
