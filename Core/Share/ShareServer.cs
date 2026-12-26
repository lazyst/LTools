using System.Buffers;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using LTools.Views;

namespace LTools.Core.Share;

/// <summary>
/// 局域网共享服务（HTTP，Kestrel 绑 <c>0.0.0.0</c>）。
/// </summary>
/// <remarks>
/// <para>
/// 仅在主机端运行服务，连接端用浏览器打开固定地址。安全边界见 <c>docs/share.md</c>：
/// 默认关闭、浏览器只读、令牌可选；来源网络由用户自行通过防火墙或网络配置控制，
/// 服务端不按来源 IP 拒绝。
/// </para>
/// <para>
/// 线程：Kestrel 回调只碰 <see cref="ShareStore"/>（内部有锁）与文件流；写剪贴板走
/// <see cref="Native.StaRunner"/>，通知界面走 <see cref="Core.Ui.Post"/>，绝不在请求线程等 UI。
/// </para>
/// <para>
/// 关停照 <see cref="Ai.McpServer"/> 的教训：`Stop()` 只把 `StopAsync` / `DisposeAsync`
/// 排到后台任务，调用线程（可能是 UI）绝不等，否则退出会卡死托盘。
/// </para>
/// </remarks>
internal static class ShareServer
{
    /// <summary>分片追加的流式读写缓冲：1 MiB 降低 syscall 与调度开销，用 ArrayPool 避免大对象堆分配。</summary>
    private const int AppendBufferSize = 1024 * 1024;

    /// <summary>接收任务无在途请求且长时间无活动时自动取消（保留断点），避免僵尸任务卡住清除。</summary>
    private static readonly TimeSpan ReceiveIdleTimeout = TimeSpan.FromSeconds(15);

    /// <summary>在途 append 读取长时间没有新字节（半开连接）时按超时断开。</summary>
    private const int ReceiveReadStallMs = 20_000;

    /// <summary>清除接口等待正在取消/释放的接收任务进入可清除状态的上限。</summary>
    private const int PendingClearWaitMs = 2_000;

    private static readonly object Gate = new();
    private static readonly object ApplyGate = new();
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> PendingClearLocks = new(StringComparer.Ordinal);
    private static System.Threading.Timer? _receiveSweep;

    private static readonly JsonSerializerOptions JsonOut = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly JsonSerializerOptions JsonIn = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private static WebApplication? _app;
    private static Task _stopTask = Task.CompletedTask;
    private static volatile bool _running;
    private static ShareOptions _options = new();
    private static LanEndpoint? _endpoint;
    private static List<LanEndpoint> _endpoints = new();
    private static int _port;
    private static string? _lastDevice;
    private static DateTime? _lastSeen;
    private static readonly SharePeerRegistry Registry = new();

    /// <summary>「需要确认」模式下已经允许过的接收：同一个 <c>uploadId</c> 只问一次。</summary>
    private static readonly ConcurrentDictionary<string, DateTime> ApprovedUploads = new();

    /// <summary>状态 / 内容变化（窗口据此刷新）。可能在 Kestrel 线程上触发。</summary>
    public static event Action? Changed;

    public static bool IsRunning => _running;

    public static int RunningPort => _port;

    public static string? LastError { get; private set; }

    /// <summary>主机端临时昵称（空配置回落机器名）；只用于显示，不是安全认证依据。</summary>
    public static string LocalDeviceName => ShareOptions.ResolveDeviceName(Options.DeviceName);

    /// <summary>内存里的连接端临时昵称快照（重启 / 停止服务即清空）。</summary>
    public static IReadOnlyList<SharePeer> Peers => Registry.Snapshot();

    public static ShareOptions Options
    {
        get { lock (Gate) return _options; }
    }

    public static LanEndpoint? Endpoint
    {
        get { lock (Gate) return _endpoint; }
    }

    /// <summary>本机所有可用的局域网地址（第一项是主地址，二维码用它）。</summary>
    public static IReadOnlyList<LanEndpoint> Endpoints
    {
        get { lock (Gate) return _endpoints.ToArray(); }
    }

    public static string? LastDevice
    {
        get { lock (Gate) return _lastDevice; }
    }

    public static DateTime? LastSeen
    {
        get { lock (Gate) return _lastSeen; }
    }

    /// <summary>
    /// 按配置启动 / 停止。成功返回 true；请求启动但端口绑定 / 启动失败返回 false，
    /// 并把旧配置与旧服务原样恢复（<see cref="LastError"/> 留着失败原因）。
    /// </summary>
    /// <remarks>
    /// 服务原本在跑、目标仍运行且端口没变时**不重启 Kestrel**：只原地更新配置 / 接收目录，
    /// 保留连接端临时昵称注册表与进行中的请求（改上限 / 接收方式 / 令牌 / 昵称 / 目录）。
    /// 只有启动 / 停止或端口变化（含失败恢复）才走 StopCore / StartCore。
    /// </remarks>
    public static bool Apply(ShareOptions options)
    {
        lock (ApplyGate)
        {
            ShareOptions target = (options ?? new ShareOptions()).Normalized();
            ShareOptions previous;
            Task pending = Task.CompletedTask;
            bool hot = false;
            lock (Gate)
            {
                previous = _options;
                if (_running && target.Running && target.Port == _options.Port)
                {
                    _options = target;
                    ShareStore.Default.UseInbox(_options.InboxDir);
                    LastError = null;
                    hot = true;
                }
                else
                {
                    // 没启动过就不进 StopCore：StopCore 引用 WebApplication，JIT 一次就会把
                    // ASP.NET Core / Kestrel 带进界面宿主。共享默认关闭时这里完全不碰。
                    if (_running) StopCore();
                    pending = _stopTask;
                }
            }

            if (hot)
            {
                RaiseChanged();
                return true;
            }

            try { pending.Wait(TimeSpan.FromSeconds(8)); }
            catch (Exception ex) { AppLog.Warn("Share", $"等待上一次共享服务关停时出错：{ex.Message}"); }

            bool ok = true;
            lock (Gate)
            {
                _options = target;
                ShareStore.Default.UseInbox(_options.InboxDir);
                LastError = null;
                if (_options.Running)
                {
                    try
                    {
                        StartCore(_options);
                    }
                    catch (Exception ex)
                    {
                        string reason = DescribeStartError(ex, _options.Port);
                        AppLog.Error("Share", $"共享服务启动失败（端口 {_options.Port}）：{reason}", ex);
                        ok = false;
                        LastError = reason;

                        // 恢复原配置与原服务：不能把一个原本在跑的旧服务留成关闭状态。
                        ShareOptions restore = previous.Normalized();
                        _options = restore;
                        ShareStore.Default.UseInbox(_options.InboxDir);
                        if (restore.Running)
                        {
                            try
                            {
                                StartCore(restore);
                            }
                            catch (Exception ex2)
                            {
                                string reason2 = DescribeStartError(ex2, restore.Port);
                                AppLog.Error("Share", $"恢复原共享服务（端口 {restore.Port}）失败：{reason2}", ex2);
                                LastError = reason + "；恢复原服务也失败：" + reason2;
                            }
                        }
                    }
                }
            }

            if (!ok) { /* LastError 已记下原因 */ }
            else if (!target.Running) AppLog.Info("Share", "共享服务未启用");
            RaiseChanged();
            return ok;
        }
    }

    private static string DescribeStartError(Exception ex, int port)
    {
        for (Exception? node = ex; node != null; node = node.InnerException)
        {
            if (node is System.Net.Sockets.SocketException socket)
            {
                if (socket.SocketErrorCode == System.Net.Sockets.SocketError.AddressAlreadyInUse
                    || socket.ErrorCode == 10048)
                    return $"端口 {port} 已被占用";
                if (socket.SocketErrorCode == System.Net.Sockets.SocketError.AccessDenied
                    || socket.ErrorCode == 10013)
                    return $"端口 {port} 没有权限绑定（可能被系统保留）";
            }
        }

        Exception root = ex;
        while (root.InnerException != null) root = root.InnerException;
        string message = root.Message;
        if (message.Contains("address already in use", StringComparison.OrdinalIgnoreCase)
            || message.Contains("only one usage of each socket address", StringComparison.OrdinalIgnoreCase)
            || message.Contains("通常每个套接字地址", StringComparison.Ordinal)
            || message.Contains("已被占用", StringComparison.Ordinal)
            || root.GetType().Name.Contains("AddressInUse", StringComparison.OrdinalIgnoreCase))
            return $"端口 {port} 已被占用";
        if (message.Contains("access is denied", StringComparison.OrdinalIgnoreCase)
            || message.Contains("permission", StringComparison.OrdinalIgnoreCase)
            || message.Contains("权限", StringComparison.Ordinal))
            return $"端口 {port} 没有权限绑定（可能被系统保留）";
        return string.IsNullOrWhiteSpace(message) ? ex.Message : message;
    }

    /// <summary>只停服务（退出时用）。绝不在调用线程上等关停。</summary>
    public static void Stop()
    {
        lock (Gate)
        {
            if (_running) StopCore();
            Registry.Clear();
            _lastDevice = null;
            _lastSeen = null;
        }
        RaiseChanged();
    }

    /// <summary>修改主机端临时昵称（不需要重启服务；持久化由调用方写入设置）。</summary>
    public static void SetDeviceName(string? name)
    {
        string cleaned = ShareOptions.CleanDeviceName(name, "");
        ShareOptions next;
        lock (Gate)
        {
            ShareOptions current = _options;
            next = new ShareOptions
            {
                Port = current.Port,
                Running = current.Running,
                Inbound = current.Inbound,
                InboxDir = current.InboxDir,
                MaxUploadBytes = current.MaxUploadBytes,
                RequireToken = current.RequireToken,
                Token = current.Token,
                DeviceName = cleaned,
            };
            _options = next;
        }
        RaiseChanged();
    }

    private static void RaiseChanged()
    {
        try { Changed?.Invoke(); } catch { /* 界面回调失败不影响服务 */ }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void StopCore()
    {
        _running = false;
        _receiveSweep?.Dispose();
        _receiveSweep = null;
        ShareTransfers.Default.CancelAllNetwork();
        Registry.Clear();
        _lastDevice = null;
        _lastSeen = null;
        var app = _app;
        _app = null;
        _port = 0;
        if (app == null) return;

        var previous = _stopTask;
        _stopTask = Task.Run(async () =>
        {
            try { await previous.ConfigureAwait(false); }
            catch { /* 上一次关停失败不影响这一次 */ }

            var sw = System.Diagnostics.Stopwatch.StartNew();
            try { await app.StopAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); }
            catch (Exception ex) { AppLog.Warn("Share", $"停止共享服务时出错：{ex.Message}"); }
            try { await app.DisposeAsync().ConfigureAwait(false); }
            catch { /* 已释放 */ }

            AppLog.Info("Share", $"共享服务已停止（{sw.ElapsedMilliseconds} ms）");
        });
    }

    private static void StartCore(ShareOptions options)
    {
        ShareStore.Default.EnsureLayout();
        ShareTransfers.Default.ClearReceiveCancelled();
        ApprovedUploads.Clear();
        Registry.Clear();
        _lastDevice = null;
        _lastSeen = null;
        _endpoints = LanAddress.Candidates().ToList();
        _endpoint = _endpoints.FirstOrDefault();
        _port = options.Port;

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(ShareServer).Assembly.GetName().Name ?? "LTools",
            EnvironmentName = Environments.Production,
            Args = Array.Empty<string>(),
        });

        // WinExe 没有控制台；共享服务不落 ASP.NET 日志文件，错误统一走 AppLog。
        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(Microsoft.Extensions.Logging.LogLevel.Warning);
        builder.WebHost.UseUrls($"http://0.0.0.0:{options.Port}");

        var app = builder.Build();

        app.Use(async (ctx, next) =>
        {
            PathString path = ctx.Request.Path;
            bool known = path == "/" || path.StartsWithSegments("/s") || path.StartsWithSegments("/api");
            if (!known)
            {
                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            IPAddress? remote = Normalize(ctx.Connection.RemoteIpAddress);

            // 每个连接端带持久 clientId + 临时昵称（优先请求头，原生下载退回查询参数）；
            // 只用于显示「来自谁」，不是鉴权。
            RememberPeer(ctx, remote);

            ShareOptions current = Options;
            if (current.RequireToken)
            {
                if (path == "/")
                {
                    ctx.Response.ContentType = "text/html; charset=utf-8";
                    await ctx.Response.WriteAsync(TokenHintHtml);
                    return;
                }

                if (!TokenEquals(ProvidedToken(ctx), current.Token))
                {
                    ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    await ctx.Response.WriteAsync("unauthorized");
                    return;
                }
            }

            await next();
        });

        app.MapGet("/", (HttpContext ctx) => Page(ctx));
        app.MapGet("/s/{token}", (HttpContext ctx, string token) => Page(ctx));
        app.MapGet("/api/state", GetState);
        app.MapGet("/api/raw/item/{id}", (HttpContext ctx, string id) => GetRawItem(ctx, id));
        app.MapGet("/api/raw/inbox/{name}", (HttpContext ctx, string name) => GetRawInbox(ctx, name));
        app.MapPost("/api/text", (Delegate)(Func<HttpContext, Task<IResult>>)PostText);
        app.MapPost("/api/upload/init", (Delegate)(Func<HttpContext, Task<IResult>>)PostUploadInit);
        app.MapPost("/api/upload/append", (Delegate)(Func<HttpContext, Task<IResult>>)PostUploadAppend);
        app.MapPost("/api/upload/finish", (Delegate)(Func<HttpContext, Task<IResult>>)PostUploadFinish);
        app.MapPost("/api/upload/cancel", (Delegate)(Func<HttpContext, Task<IResult>>)PostUploadCancel);
        app.MapGet("/api/upload/pending", GetUploadPending);
        app.MapPost("/api/upload/pending/clear", (Delegate)(Func<HttpContext, Task<IResult>>)PostUploadPendingClear);

        try
        {
            app.StartAsync().GetAwaiter().GetResult();
        }
        catch
        {
            try { app.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { /* 清理失败不覆盖原因 */ }
            _port = 0;
            throw;
        }
        _app = app;
        _running = true;
        _receiveSweep?.Dispose();
        _receiveSweep = new System.Threading.Timer(_ =>
        {
            try { ShareTransfers.Default.SweepIdleReceives(DateTime.UtcNow, ReceiveIdleTimeout); }
            catch { /* 清理扫描失败不影响服务 */ }
        }, null, 2000, 2000);

        _ = app.WaitForShutdownAsync().ContinueWith(t =>
        {
            if (t.IsFaulted) AppLog.Warn("Share", $"共享服务意外结束：{t.Exception?.GetBaseException().Message}");
        }, TaskScheduler.Default);

        string url = _endpoint?.Url(options.Port) ?? $"http://127.0.0.1:{options.Port}/";
        AppLog.Info("Share",
            $"共享服务已启动：{url}（令牌 {(options.RequireToken ? "开" : "关")}，接收 {ShareOptions.LabelInbound(options.Inbound)}，单文件上限 {ShareOptions.DescribeUploadLimit(options.MaxUploadBytes)}）");
    }

    // ============ 页面 ============

    private static IResult Page(HttpContext ctx)
    {
        if (Options.RequireToken && !ctx.Request.Path.StartsWithSegments("/s"))
            return Results.Content(TokenHintHtml, "text/html; charset=utf-8");

        return Results.Content(ShareAssets.IndexHtml, "text/html; charset=utf-8");
    }

    // ============ 状态 ============

    private static IResult GetState()
    {
        ShareStore store = ShareStore.Default;
        var items = store.Items()
            .Select(i => new
            {
                id = i.Id,
                name = i.Name,
                size = i.Size,
                mime = i.Mime,
                added = i.AddedAt.ToString("o"),
                stale = !i.Exists,
                copied = i.Copied,
                text = TextPreview(i),
            })
            .ToList();

        var inbox = store.Inbox()
            .Select(f => new
            {
                name = f.Name,
                size = f.Size,
                mime = f.Mime,
                modified = f.Modified.ToString("o"),
                from = f.FromName,
                fromClientId = f.FromClientId,
                receivedAt = (f.ReceivedAt ?? f.Modified).ToString("o"),
            })
            .ToList();

        ShareOptions o = Options;
        var peers = Registry.Snapshot()
            .Select(p => new
            {
                clientId = p.ClientId,
                name = p.Name,
                lastSeen = p.LastSeen.ToString("o"),
            })
            .ToList();

        (long freeBytes, string freeText) = InboxFreeSpace();

        return WriteJson(new
        {
            ok = true,
            title = Environment.MachineName,
            deviceName = ShareOptions.ResolveDeviceName(o.DeviceName),
            inbound = o.Inbound.ToString(),
            requireToken = o.RequireToken,
            maxUploadBytes = o.MaxUploadBytes,
            uploadLimitText = ShareOptions.DescribeUploadLimit(o.MaxUploadBytes),
            freeBytes,
            freeText,
            lastDevice = LastDevice,
            lastSeen = LastSeen?.ToString("o"),
            peers,
            items,
            inbox,
            version = 1,
        });
    }

    /// <summary>主机「接收目录」所在磁盘的剩余空间（读取失败按未知 0 /「未知」）。</summary>
    private static (long Bytes, string Text) InboxFreeSpace()
    {
        try
        {
            string full = Path.GetFullPath(ShareStore.Default.InboxDir);
            string? root = Path.GetPathRoot(full);
            if (!string.IsNullOrEmpty(root))
            {
                var drive = new DriveInfo(root);
                if (drive.IsReady)
                {
                    long free = drive.AvailableFreeSpace;
                    if (free > 0) return (free, ShareStore.FormatSize(free));
                }
            }
        }
        catch
        {
            // 目录 / 盘符读取失败按未知处理，不拦状态接口。
        }
        return (0, "未知");
    }

    private static string? TextPreview(ShareItem item)
    {
        if (item.Size > 64 * 1024) return null;
        if (!item.Mime.StartsWith("text/", StringComparison.OrdinalIgnoreCase)) return null;
        if (!item.Exists) return null;
        try { return File.ReadAllText(item.Path); }
        catch { return null; }
    }

    // ============ 下载 ============

    private static bool IsPreviewRequest(HttpContext ctx) =>
        ctx.Request.Query["preview"].ToString() == "1";

    private static IResult GetRawItem(HttpContext ctx, string id)
    {
        ShareItem? item = ShareStore.Default.Find(id);
        if (item == null || !item.Exists) return Results.NotFound();
        bool preview = IsPreviewRequest(ctx);
        return new DownloadResult(item.Path, item.Mime, item.Name, preview ? "" : PeerOf(ctx).Name, preview);
    }

    private static IResult GetRawInbox(HttpContext ctx, string name)
    {
        if (!ShareStore.IsPlainName(name)) return Results.NotFound();
        ShareStore store = ShareStore.Default;
        if (!store.HasInboxFile(name)) return Results.NotFound();
        string path = Path.Combine(store.InboxDir, name);
        if (!File.Exists(path)) return Results.NotFound();
        bool preview = IsPreviewRequest(ctx);
        return new DownloadResult(path, ShareStore.MimeFor(name), name, preview ? "" : PeerOf(ctx).Name, preview);
    }

    /// <summary>共享内容下载：支持 Range / Accept-Ranges，流式写出时按实际写出字节上报传输任务；
    /// 主机取消会中止响应流，连接端断开则安静清理任务。
    /// <c>preview=1</c> 的缩略图 / 预览请求只返回字节，不建传输任务、不带 Content-Disposition、不触发完成提示。
    /// </summary>
    private sealed class DownloadResult : IResult
    {
        private const int BufferSize = 128 * 1024;
        private readonly string _path;
        private readonly string _contentType;
        private readonly string _name;
        private readonly string _peerName;
        private readonly bool _preview;

        public DownloadResult(string path, string contentType, string name, string peerName, bool preview)
        {
            _path = path;
            _contentType = string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType;
            _name = name;
            _peerName = peerName;
            _preview = preview;
        }

        public async Task ExecuteAsync(HttpContext ctx)
        {
            long total;
            try { total = new FileInfo(_path).Length; }
            catch
            {
                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            if (!TryResolveRange(ctx.Request.Headers.Range.ToString(), total, out long start, out long length, out bool partial))
            {
                ctx.Response.StatusCode = StatusCodes.Status416RangeNotSatisfiable;
                ctx.Response.Headers.ContentRange = $"bytes */{total}";
                ctx.Response.ContentLength = 0;
                return;
            }

            bool track = !_preview;
            ctx.Response.StatusCode = partial ? StatusCodes.Status206PartialContent : StatusCodes.Status200OK;
            ctx.Response.ContentType = _contentType;
            ctx.Response.Headers.AcceptRanges = "bytes";
            ctx.Response.ContentLength = length;
            if (partial) ctx.Response.Headers.ContentRange = $"bytes {start}-{start + length - 1}/{total}";
            if (track) ctx.Response.Headers.ContentDisposition = BuildDisposition(_name);

            ShareTransferHandle? handle = track ? ShareTransfers.Default.StartSend(_name, _peerName, length) : null;
            if (length == 0)
            {
                handle?.Complete();
                return;
            }

            using CancellationTokenSource? linked = handle != null
                ? CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted, handle.Token)
                : null;
            CancellationToken token = linked?.Token ?? ctx.RequestAborted;
            try
            {
                await using var input = new FileStream(_path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete, BufferSize,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
                input.Seek(start, SeekOrigin.Begin);

                byte[] buffer = new byte[BufferSize];
                long remaining = length;
                long sent = 0;
                while (remaining > 0)
                {
                    token.ThrowIfCancellationRequested();
                    int want = (int)Math.Min(buffer.Length, remaining);
                    int read = await input.ReadAsync(buffer.AsMemory(0, want), token).ConfigureAwait(false);
                    if (read <= 0) break;
                    await ctx.Response.Body.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                    sent += read;
                    remaining -= read;
                    handle?.Report(sent);
                }

                if (remaining > 0)
                {
                    handle?.Fail("文件读取中断");
                    ctx.Abort();
                    return;
                }

                handle?.Complete();
            }
            catch (OperationCanceledException)
            {
                if (handle != null)
                {
                    if (handle.Token.IsCancellationRequested) handle.Cancelled("已取消");
                    else handle.AbortByPeer();
                }
                ctx.Abort();
            }
            catch (Exception ex)
            {
                if (ctx.RequestAborted.IsCancellationRequested)
                {
                    handle?.AbortByPeer();
                }
                else if (handle != null)
                {
                    AppLog.Warn("Share", $"下载传输中断：{ex.Message}");
                    handle.Fail("连接中断");
                }
                ctx.Abort();
            }
        }

        private static string BuildDisposition(string name)
        {
            var ascii = new System.Text.StringBuilder(name.Length);
            foreach (char c in name)
                ascii.Append(c is >= (char)32 and < (char)127 && c != '"' && c != '\\' ? c : '_');
            return $"attachment; filename=\"{ascii}\"; filename*=UTF-8''{Uri.EscapeDataString(name)}";
        }

        private static bool TryResolveRange(string header, long total, out long start, out long length, out bool partial)
        {
            start = 0;
            length = total;
            partial = false;
            if (string.IsNullOrWhiteSpace(header) || total <= 0) return true;

            string value = header.Trim();
            if (!value.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)) return true;
            string spec = value[6..].Trim();
            if (spec.Contains(',')) return true;   // 多段 Range 回落为完整 200
            int dash = spec.IndexOf('-');
            if (dash < 0) return false;

            string left = spec[..dash].Trim();
            string right = spec[(dash + 1)..].Trim();
            long end;
            if (left.Length == 0)
            {
                if (!long.TryParse(right, out long suffix) || suffix <= 0) return false;
                start = Math.Max(0, total - suffix);
                end = total - 1;
            }
            else
            {
                if (!long.TryParse(left, out start) || start < 0 || start >= total) return false;
                if (right.Length == 0)
                {
                    end = total - 1;
                }
                else if (!long.TryParse(right, out end) || end < start)
                {
                    return false;
                }
                else
                {
                    end = Math.Min(end, total - 1);
                }
            }

            length = end - start + 1;
            partial = true;
            return length > 0;
        }
    }

    // ============ 接收 ============

    private sealed class TextBody
    {
        public string? Text { get; set; }
    }

    private static async Task<IResult> PostText(HttpContext ctx)
    {
        TextBody? body = await ReadJson<TextBody>(ctx);
        string text = body?.Text ?? "";
        if (text.Length == 0) return BadRequest("empty");

        SharePeer peer = PeerOf(ctx);
        if (GateInbound(ctx, $"文本（{text.Length} 字）") is { } refused) return refused;

        bool ok = Native.StaRunner.Run(() => Native.NativeClipboard.SetText(text), 3000) == true;
        if (!ok) return Results.StatusCode(StatusCodes.Status500InternalServerError);

        try
        {
            ShareStore.Default.AddInboxText(text, $"文字 {ShareStore.Stamp()}.txt", peer.ClientId, peer.Name);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Share", $"文本保存失败：{ex.Message}");
            return Refuse(StatusCodes.Status507InsufficientStorage, "storage");
        }

        Ui.Post(RaiseChanged);
        return WriteJson(new { ok = true });
    }

    private sealed class InitBody
    {
        public string? Name { get; set; }
        public long Size { get; set; }
        public string? Sha256 { get; set; }
        public string? UploadId { get; set; }
    }

    /// <summary>未完成接收的元数据（<c>.partial/&lt;id&gt;.json</c>），页面据此显示未完成项。</summary>
    private sealed class PartialMeta
    {
        public string? Name { get; set; }
        public long Size { get; set; }
        public string? ClientId { get; set; }
        public string? FromName { get; set; }
    }

    private sealed class ClearPendingBody
    {
        public string? UploadId { get; set; }
    }

    private sealed class CancelBody
    {
        public string? UploadId { get; set; }
        public string? SessionId { get; set; }
    }

    private static async Task<IResult> PostUploadInit(HttpContext ctx)
    {
        ShareOptions o = Options;
        InitBody? body = await ReadJson<InitBody>(ctx);
        if (body == null || string.IsNullOrWhiteSpace(body.Name)) return BadRequest("name");
        if (body.Size <= 0) return Refuse(StatusCodes.Status400BadRequest, "size");

        long max = o.MaxUploadBytes;
        if (max > 0 && body.Size > max)
        {
            return WriteJson(new
            {
                ok = false,
                error = "too_large",
                limitBytes = max,
                limitText = ShareOptions.DescribeUploadLimit(max),
            }, StatusCodes.Status413PayloadTooLarge);
        }

        ShareStore store = ShareStore.Default;
        store.EnsureLayout();

        string rawId = (body.UploadId ?? "").Trim();
        string id = rawId.Length > 0 ? ShareStore.SafeName(rawId) : "";
        if (id.Length == 0) id = ShareOptions.NewToken();

        SharePeer peer = PeerOf(ctx);

        if (ShareTransfers.Default.IsReceiveResidual(id))
            return Refuse(StatusCodes.Status409Conflict, "residual");

        // 「需要确认」就卡在这里：允许之后才开始传字节，拒绝 / 超时都不落半截文件。
        if (GateInbound(ctx, $"文件「{body.Name}」（{ShareStore.FormatSize(body.Size)}）", id) is { } refused)
            return refused;
        if (ctx.RequestAborted.IsCancellationRequested) return Results.Empty;

        string partialDir = store.PartialDir;
        store.EnsurePartialDir();
        string part = store.PartialPath(id);
        string metaPath = Path.Combine(partialDir, id + ".json");
        long offset = File.Exists(part) ? new FileInfo(part).Length : 0;
        if (offset > body.Size)
        {
            ShareFileCleanupResult cleanup = DeleteReceiveFiles(part, metaPath, partialDir);
            if (!cleanup.Ok)
                return Refuse(StatusCodes.Status409Conflict, "residual");
            offset = 0;
            store.EnsurePartialDir();
        }

        try
        {
            File.WriteAllText(metaPath,
                JsonSerializer.Serialize(new PartialMeta
                {
                    Name = body.Name, Size = body.Size, ClientId = peer.ClientId, FromName = peer.Name,
                }, JsonOut));
        }
        catch
        {
            // 元数据只服务「未完成」提示，写不进不影响接收；空目录不保留。
            ShareStore.TryDeleteEmptyDirectory(partialDir);
        }

        string sessionId = ShareOptions.NewToken();
        if (ctx.RequestAborted.IsCancellationRequested)
        {
            ShareStore.TryDeleteEmptyDirectory(partialDir);
            return Results.Empty;
        }

        // 经接收确认后建立接收任务；等待确认期间不建立任务，也不记字节。
        ShareTransfers.Default.StartReceive(id, body.Name!, peer.Name, body.Size, offset, sessionId, peer.ClientId,
            () => DeleteReceiveFiles(part, metaPath, partialDir));
        return WriteJson(new { ok = true, uploadId = id, offset, sessionId });
    }

    private static async Task<IResult> PostUploadAppend(HttpContext ctx)
    {
        ShareOptions o = Options;
        if (o.Inbound == ShareInbound.block) return Refuse(StatusCodes.Status403Forbidden, "paused");

        string id = ctx.Request.Query["uploadId"].ToString();
        if (!long.TryParse(ctx.Request.Query["offset"].ToString(), out long offset) || offset < 0)
            return BadRequest("offset");
        string sessionId = ctx.Request.Query["sessionId"].ToString();

        if (!UploadApproved(id)) return Refuse(StatusCodes.Status403Forbidden, "unapproved");
        if (ShareTransfers.Default.IsReceiveResidual(id))
            return Refuse(StatusCodes.Status409Conflict, "residual");
        if (ShareTransfers.Default.IsReceiveCancelled(id))
        {
            await DrainRequestBodyAsync(ctx).ConfigureAwait(false);
            return Refuse(StatusCodes.Status409Conflict, "cancelled");
        }

        ShareTransferHandle? handle = ShareTransfers.Default.FindReceiveHandle(id);
        if (handle == null || !string.Equals(handle.SessionId, sessionId, StringComparison.Ordinal))
            return Refuse(StatusCodes.Status409Conflict, "stale");
        ShareTransferRequestLease? lease = handle.TryBeginRequest();
        if (lease == null)
        {
            if (ShareTransfers.Default.IsReceiveResidual(id))
                return Refuse(StatusCodes.Status409Conflict, "residual");
            if (ShareTransfers.Default.IsReceiveCancelled(id))
            {
                await DrainRequestBodyAsync(ctx).ConfigureAwait(false);
                return Refuse(StatusCodes.Status409Conflict, "cancelled");
            }
            return Refuse(StatusCodes.Status409Conflict, "stale");
        }

        using (lease)
        {
            ShareStore store = ShareStore.Default;
            store.EnsureLayout();
            string part = store.PartialPath(id);
            bool existed = File.Exists(part);
            if (!existed && offset != 0) return Refuse(StatusCodes.Status409Conflict, "offset");
            if (!existed && o.MaxUploadBytes > 0 && ctx.Request.ContentLength is { } initialLength
                && initialLength > o.MaxUploadBytes)
                return TooLargeResult(o);

            FileStream? fs = null;
            bool hostCancel = false;
            bool peerCancel = false;
            bool readTimeout = false;
            string? failure = null;
            try
            {
                try
                {
                    store.EnsurePartialDir();
                    fs = existed
                        ? new FileStream(part, FileMode.Open, FileAccess.Write, FileShare.None,
                            AppendBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan)
                        : new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                            AppendBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);

                    long current = fs.Length;
                    if (current != offset) return Refuse(StatusCodes.Status409Conflict, "offset");
                    if (o.MaxUploadBytes > 0 && ctx.Request.ContentLength is { } length
                        && current + length > o.MaxUploadBytes)
                        return TooLargeResult(o);

                    using var linked = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted, handle.Token);
                    CancellationToken token = linked.Token;
                    byte[] buffer = ArrayPool<byte>.Shared.Rent(AppendBufferSize);
                    long written = 0;

                    try
                    {
                        fs.Seek(0, SeekOrigin.End);
                        while (true)
                        {
                            token.ThrowIfCancellationRequested();
                            int read;
                            // 请求体读取跟随客户端断开；另加无数据超时，避免半开连接永久占住 .part 句柄。
                            using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
                            readCts.CancelAfter(ReceiveReadStallMs);
                            try
                            {
                                read = await ctx.Request.Body.ReadAsync(buffer.AsMemory(0, AppendBufferSize), readCts.Token)
                                    .ConfigureAwait(false);
                            }
                            catch (OperationCanceledException) when (!ctx.RequestAborted.IsCancellationRequested
                                                                     && !token.IsCancellationRequested)
                            {
                                readTimeout = true;
                                break;
                            }
                            if (read <= 0) break;
                            token.ThrowIfCancellationRequested();
                            await fs.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                            written += read;
                            handle.Report(current + written);
                        }

                        if (readTimeout)
                        {
                            handle.MarkPeerStopped(ShareTransferCancelReason.Timeout);
                            ctx.Abort();
                            return Results.Empty;
                        }

                        await fs.FlushAsync(token).ConfigureAwait(false);
                        long newLength = current + written;
                        handle.Report(newLength);
                        return WriteJson(new { ok = true, offset = newLength });
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(buffer);
                    }
                }
                catch (OperationCanceledException)
                {
                    if (ctx.RequestAborted.IsCancellationRequested)
                    {
                        handle.MarkPeerStopped(ShareTransferCancelReason.Disconnected);
                        return Results.Empty;
                    }
                    if (handle.Token.IsCancellationRequested)
                    {
                        ShareTransferCancelReason reason = handle.CancelReason;
                        if (reason == ShareTransferCancelReason.Host)
                        {
                            hostCancel = true;
                        }
                        else
                        {
                            handle.MarkPeerStopped(reason == ShareTransferCancelReason.None
                                ? ShareTransferCancelReason.Peer
                                : reason);
                            peerCancel = true;
                        }
                    }
                    else
                    {
                        failure = "storage";
                    }
                }
                catch (Exception ex)
                {
                    if (ctx.RequestAborted.IsCancellationRequested)
                    {
                        handle.MarkPeerStopped(ShareTransferCancelReason.Disconnected);
                        return Results.Empty;
                    }
                    if (handle.Token.IsCancellationRequested)
                    {
                        if (handle.CancelReason == ShareTransferCancelReason.Host) hostCancel = true;
                        else
                        {
                            ShareTransferCancelReason reason = handle.CancelReason;
                            handle.MarkPeerStopped(reason == ShareTransferCancelReason.None
                                ? ShareTransferCancelReason.Peer
                                : reason);
                            peerCancel = true;
                        }
                    }
                    else
                    {
                        AppLog.Warn("Share", $"分片写入失败：{ex.Message}");
                        failure = "storage";
                    }
                }
            }
            finally
            {
                if (fs != null)
                {
                    try { await fs.DisposeAsync().ConfigureAwait(false); } catch { /* 已结束 */ }
                }
            }

            if (hostCancel)
            {
                // 先关流释放 .part，再读完当前分片剩余请求体并回执，确保连接端收到可读取消原因；
                // lease 释放时任务表才执行主机取消的临时文件删除。
                await DrainRequestBodyAsync(ctx).ConfigureAwait(false);
                return Refuse(StatusCodes.Status409Conflict, "cancelled");
            }
            if (peerCancel)
            {
                ctx.Abort();
                return Results.Empty;
            }
            if (failure == "storage")
            {
                store.TryDeleteEmptyPartialDir();
                handle.Fail("storage");
                return Refuse(StatusCodes.Status507InsufficientStorage, "storage");
            }
            return Refuse(StatusCodes.Status409Conflict, "offset");
        }
    }

    private static IResult TooLargeResult(ShareOptions o) => WriteJson(new
    {
        ok = false,
        error = "too_large",
        limitBytes = o.MaxUploadBytes,
        limitText = ShareOptions.DescribeUploadLimit(o.MaxUploadBytes),
    }, StatusCodes.Status413PayloadTooLarge);

    /// <summary>丢弃当前请求尚未读取的请求体（有上限与超时），确保后续回执能送达连接端。</summary>
    private static async Task DrainRequestBodyAsync(HttpContext ctx)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
            cts.CancelAfter(5000);
            byte[] sink = new byte[64 * 1024];
            long total = 0;
            while (total < 32L * 1024 * 1024)
            {
                int read = await ctx.Request.Body.ReadAsync(sink, cts.Token).ConfigureAwait(false);
                if (read <= 0) break;
                total += read;
            }
        }
        catch
        {
            // 连接断开或超时：不再等待。
        }
    }

    private static async Task<IResult> PostUploadFinish(HttpContext ctx)
    {
        if (Options.Inbound == ShareInbound.block) return Refuse(StatusCodes.Status403Forbidden, "paused");

        string id = ctx.Request.Query["uploadId"].ToString();
        string name = ctx.Request.Query["name"].ToString();
        string sha = ctx.Request.Query["sha256"].ToString();
        string sessionId = ctx.Request.Query["sessionId"].ToString();
        long size = long.TryParse(ctx.Request.Query["size"].ToString(), out long s) ? s : -1;

        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name) || size < 0)
            return BadRequest("params");

        if (!UploadApproved(id)) return Refuse(StatusCodes.Status403Forbidden, "unapproved");
        if (ShareTransfers.Default.IsReceiveResidual(id))
            return Refuse(StatusCodes.Status409Conflict, "residual");
        if (ShareTransfers.Default.IsReceiveCancelled(id))
            return Refuse(StatusCodes.Status409Conflict, "cancelled");

        ShareTransferHandle? handle = ShareTransfers.Default.FindReceiveHandle(id);
        if (handle == null || !string.Equals(handle.SessionId, sessionId, StringComparison.Ordinal))
            return Refuse(StatusCodes.Status409Conflict, "stale");
        ShareTransferRequestLease? lease = handle.TryBeginRequest();
        if (lease == null)
        {
            if (ShareTransfers.Default.IsReceiveCancelled(id))
                return Refuse(StatusCodes.Status409Conflict, "cancelled");
            return Refuse(StatusCodes.Status409Conflict, "stale");
        }

        using (lease)
        {
            ShareStore store = ShareStore.Default;
            string part = store.PartialPath(id);
            string metaPath = Path.Combine(store.PartialDir, id + ".json");
            if (!File.Exists(part))
            {
                handle.FailWithCleanup("not_found");
                return Results.NotFound();
            }

            var info = new FileInfo(part);
            if (info.Length != size)
            {
                handle.FailWithCleanup("size_mismatch");
                return Refuse(StatusCodes.Status422UnprocessableEntity, "size_mismatch");
            }

            if (!string.IsNullOrWhiteSpace(sha) && !Sha256Matches(part, sha))
            {
                handle.FailWithCleanup("checksum");
                return Refuse(StatusCodes.Status422UnprocessableEntity, "checksum");
            }

            SharePeer peer = PeerOf(ctx);
            PartialMeta? meta = TryReadMeta(store, id);
            string sourceId = !string.IsNullOrWhiteSpace(meta?.ClientId) ? meta!.ClientId! : peer.ClientId;
            string sourceName = !string.IsNullOrWhiteSpace(meta?.FromName) ? meta!.FromName! : peer.Name;

            string dest = "";
            bool committed;
            try
            {
                committed = handle.CompleteWithResult(() =>
                {
                    dest = store.CommitInboxFile(part, name, sourceId, sourceName);
                    return Path.GetFileName(dest);
                });
            }
            catch (Exception ex)
            {
                AppLog.Warn("Share", $"接收落盘失败：{ex.Message}");
                handle.Fail("storage");
                return Refuse(StatusCodes.Status507InsufficientStorage, "storage");
            }

            if (!committed)
            {
                if (ShareTransfers.Default.IsReceiveResidual(id))
                    return Refuse(StatusCodes.Status409Conflict, "residual");
                return Refuse(StatusCodes.Status409Conflict, "cancelled");
            }

            TryDelete(metaPath);
            store.TryDeleteEmptyPartialDir();
            ApprovedUploads.TryRemove(id, out _);
            Ui.Post(RaiseChanged);
            return WriteJson(new { ok = true, name = Path.GetFileName(dest) });
        }
    }

    private static async Task<IResult> PostUploadCancel(HttpContext ctx)
    {
        CancelBody? body = await ReadJson<CancelBody>(ctx);
        string id = (body?.UploadId ?? "").Trim();
        string sessionId = (body?.SessionId ?? "").Trim();
        if (!IsSafeUploadId(id) || !IsSafeUploadId(sessionId))
            return WriteJson(new { ok = false, error = "params" }, StatusCodes.Status400BadRequest);

        string me = ClientIdOf(ctx);
        if (me.Length == 0)
            return WriteJson(new { ok = false, error = "not_found" }, StatusCodes.Status404NotFound);

        SharePeerCancelResult result = ShareTransfers.Default.CancelReceiveByPeer(
            id, sessionId, me, ShareTransferCancelReason.Peer, out Task settled);
        if (result == SharePeerCancelResult.NotFound)
            return WriteJson(new { ok = false, error = "not_found" }, StatusCodes.Status404NotFound);
        if (result == SharePeerCancelResult.Stale)
            return WriteJson(new { ok = false, error = "stale" }, StatusCodes.Status409Conflict);
        if (result == SharePeerCancelResult.Residual)
            return WriteJson(new { ok = false, error = "residual" }, StatusCodes.Status409Conflict);

        try
        {
            await settled.WaitAsync(TimeSpan.FromSeconds(2), ctx.RequestAborted).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 仍在收尾/断连；任务已标记取消，后续清除会等待或按 active 准确反馈。
        }

        return WriteJson(new { ok = true, cancelled = true });
    }

    private enum PendingClearStatus
    {
        Cleared,
        AlreadyGone,
        NotFound,
        Active,
        Residual,
        Failed,
    }

    private readonly record struct PendingClearOutcome(PendingClearStatus Status, string Detail);

    private static async Task<IResult> PostUploadPendingClear(HttpContext ctx)
    {
        string me = ClientIdOf(ctx);
        ShareStore store = ShareStore.Default;
        store.EnsureLayout();

        ClearPendingBody? body = await ReadJson<ClearPendingBody>(ctx);
        string requested = (body?.UploadId ?? "").Trim();

        if (requested.Length > 0)
        {
            if (!IsSafeUploadId(requested) || me.Length == 0)
                return WriteJson(new { ok = false, error = "not_found" }, StatusCodes.Status404NotFound);

            PendingClearOutcome outcome = await ClearPendingOneAsync(store, requested, me, ctx.RequestAborted)
                .ConfigureAwait(false);
            return outcome.Status switch
            {
                PendingClearStatus.Cleared => WriteJson(new { ok = true, cleared = 1 }),
                PendingClearStatus.AlreadyGone => WriteJson(new { ok = true, cleared = 0, already = true }),
                PendingClearStatus.Active => WriteJson(new { ok = false, error = "active", uploadId = requested },
                    StatusCodes.Status409Conflict),
                PendingClearStatus.Residual => WriteJson(new { ok = false, error = "residual", uploadId = requested },
                    StatusCodes.Status409Conflict),
                PendingClearStatus.Failed => WriteJson(new
                {
                    ok = false, error = "delete_failed", detail = outcome.Detail, uploadId = requested,
                }, StatusCodes.Status500InternalServerError),
                _ => WriteJson(new { ok = false, error = "not_found" }, StatusCodes.Status404NotFound),
            };
        }

        // 不指定 uploadId：清除当前连接端名下所有不在活跃接收中的未完成项。
        var cleared = new List<string>();
        var blocked = new List<string>();
        var residual = new List<string>();
        var failed = new List<string>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (me.Length > 0 && Directory.Exists(store.PartialDir))
        {
            foreach (string path in Directory.EnumerateFiles(store.PartialDir))
            {
                string name = Path.GetFileName(path);
                string id;
                if (name.EndsWith(".part", StringComparison.Ordinal))
                    id = name[..^5];
                else if (name.EndsWith(".json", StringComparison.Ordinal))
                    id = name[..^5];
                else
                    continue;
                if (IsSafeUploadId(id)) ids.Add(id);
            }
        }

        foreach (string id in ids.OrderBy(x => x, StringComparer.Ordinal))
        {
            PendingClearOutcome outcome = await ClearPendingOneAsync(store, id, me, ctx.RequestAborted)
                .ConfigureAwait(false);
            switch (outcome.Status)
            {
                case PendingClearStatus.Cleared:
                    cleared.Add(id);
                    break;
                case PendingClearStatus.Active:
                    blocked.Add(id);
                    break;
                case PendingClearStatus.Residual:
                    residual.Add(id);
                    break;
                case PendingClearStatus.Failed:
                    failed.Add(id);
                    break;
            }
        }

        bool ok = failed.Count == 0;
        return WriteJson(new
        {
            ok,
            error = ok ? null : "delete_failed",
            cleared = cleared.Count,
            clearedIds = cleared,
            blocked,
            residual,
            failed,
        }, ok ? StatusCodes.Status200OK : StatusCodes.Status500InternalServerError);
    }

    private static async Task<PendingClearOutcome> ClearPendingOneAsync(ShareStore store, string id, string me,
        CancellationToken ct)
    {
        SemaphoreSlim clearLock = PendingClearLocks.GetOrAdd(id, _ => new SemaphoreSlim(1, 1));
        try
        {
            await clearLock.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new PendingClearOutcome(PendingClearStatus.Active, "");
        }

        try
        {
            string part = store.PartialPath(id);
            string metaPath = Path.Combine(store.PartialDir, id + ".json");
            PartialMeta? meta = TryReadMeta(store, id);
            if (meta == null)
            {
                if (File.Exists(part) || File.Exists(metaPath))
                    return new PendingClearOutcome(PendingClearStatus.NotFound, "");
                return new PendingClearOutcome(PendingClearStatus.AlreadyGone, "");
            }
            if (ClearPendingOwnCheck(id, meta, me) != null)
                return new PendingClearOutcome(PendingClearStatus.NotFound, "");

            // 取消/断线后任务可能仍在收尾：等待正在取消的代际释放流并进入终态；
            // 真正还在 Active 上传（未取消）立即返回 active，不能误杀。
            DateTime started = DateTime.UtcNow;
            while (true)
            {
                if (ShareTransfers.Default.IsReceiveResidual(id))
                    return new PendingClearOutcome(PendingClearStatus.Residual, "");
                bool active = ShareTransfers.Default.IsReceiveActive(id);
                bool requests = ShareTransfers.Default.HasActiveRequests(id);
                if (!active && !requests) break;

                ShareTransfers.Default.TryGetReceiveState(id, out ShareTransferState state, out _);
                if (state == ShareTransferState.Active && !ShareTransfers.Default.IsReceiveCancelled(id))
                    return new PendingClearOutcome(PendingClearStatus.Active, "");
                if ((DateTime.UtcNow - started).TotalMilliseconds >= PendingClearWaitMs)
                    return new PendingClearOutcome(PendingClearStatus.Active, "");
                try
                {
                    await Task.Delay(40, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return new PendingClearOutcome(PendingClearStatus.Active, "");
                }
            }

            if (ShareTransfers.Default.IsReceiveResidual(id))
                return new PendingClearOutcome(PendingClearStatus.Residual, "");
            meta = TryReadMeta(store, id);
            if (meta == null)
            {
                if (File.Exists(part) || File.Exists(metaPath))
                    return new PendingClearOutcome(PendingClearStatus.NotFound, "");
                return new PendingClearOutcome(PendingClearStatus.AlreadyGone, "");
            }
            if (ClearPendingOwnCheck(id, meta, me) != null)
                return new PendingClearOutcome(PendingClearStatus.NotFound, "");

            ShareFileCleanupResult cleanup = DeleteReceiveFiles(part, metaPath, store.PartialDir);
            return cleanup.Ok
                ? new PendingClearOutcome(PendingClearStatus.Cleared, "")
                : new PendingClearOutcome(PendingClearStatus.Failed, cleanup.Error);
        }
        finally
        {
            clearLock.Release();
        }
    }

    /// <summary>校验 meta 存在且确实属于当前连接端；不满足返回错误码（不泄露别人的文件名）。</summary>
    private static string? ClearPendingOwnCheck(string id, PartialMeta? meta, string me)
    {
        if (string.IsNullOrEmpty(id) || meta == null || string.IsNullOrEmpty(meta.ClientId)
            || !string.Equals(meta.ClientId, me, StringComparison.Ordinal))
            return "not_found";
        return null;
    }

    /// <summary>删除一个未完成接收的 .part 与 .json（任一步失败都报告），并在目录为空时删掉 .partial。</summary>
    private static ShareFileCleanupResult DeleteReceiveFiles(string partPath, string metaPath, string partialDir)
    {
        var errors = new List<string>();
        DeleteOneFile(partPath, errors);
        DeleteOneFile(metaPath, errors);
        ShareStore.TryDeleteEmptyDirectory(partialDir);
        return errors.Count == 0
            ? ShareFileCleanupResult.Success
            : ShareFileCleanupResult.Failed(string.Join("；", errors));
    }

    private static void DeleteOneFile(string path, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (FileNotFoundException)
        {
            // 已经不存在视为删除成功。
        }
        catch (DirectoryNotFoundException)
        {
            // 已经不存在视为删除成功。
        }
        catch (Exception ex)
        {
            errors.Add(Path.GetFileName(path) + "：" + ex.Message);
        }
    }

    /// <summary>只接受形如 <c>[A-Za-z0-9._-]</c> 的纯 uploadId（与 init 落盘时同一口径）。</summary>
    private static bool IsSafeUploadId(string? raw)
    {
        string id = raw ?? "";
        if (id.Length == 0 || id.Length > 120) return false;
        if (id != id.Trim() || id.Trim('.', ' ').Length == 0) return false;
        if (!ShareStore.IsPlainName(id)) return false;
        return string.Equals(id, ShareStore.SafeName(id), StringComparison.Ordinal);
    }

    private static IResult GetUploadPending(HttpContext ctx)
    {
        ShareStore store = ShareStore.Default;
        store.EnsureLayout();

        string me = ClientIdOf(ctx);
        var list = new List<object>();
        if (me.Length > 0 && Directory.Exists(store.PartialDir))
        {
            foreach (string path in Directory.EnumerateFiles(store.PartialDir, "*.part"))
            {
                string id = Path.GetFileNameWithoutExtension(path);
                if (!IsSafeUploadId(id)) continue;
                // 只返回自己名下的未完成项；旧无主（无 ClientId）meta 不归任何连接端。
                PartialMeta? meta = TryReadMeta(store, id);
                if (meta == null || string.IsNullOrEmpty(meta.ClientId)
                    || !string.Equals(meta.ClientId, me, StringComparison.Ordinal))
                    continue;
                // 活跃/取消中/主机残留清理中的条目不是可续传的「未完成传输」。
                if (ShareTransfers.Default.IsReceiveActive(id) || ShareTransfers.Default.IsReceiveResidual(id))
                    continue;
                var f = new FileInfo(path);
                if (!f.Exists) continue;
                list.Add(new
                {
                    uploadId = id,
                    name = meta.Name,
                    size = meta.Size,
                    received = f.Length,
                    modified = f.LastWriteTime.ToString("o"),
                });
            }
        }

        return WriteJson(new { ok = true, pending = list });
    }

    private static PartialMeta? TryReadMeta(ShareStore store, string id)
    {
        try
        {
            string path = Path.Combine(store.PartialDir, id + ".json");
            return File.Exists(path)
                ? JsonSerializer.Deserialize<PartialMeta>(File.ReadAllText(path), JsonIn)
                : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool Sha256Matches(string path, string expected)
    {
        try
        {
            using var stream = File.OpenRead(path);
            byte[] hash = SHA256.HashData(stream);
            return Convert.ToHexString(hash).Equals(expected.Trim(), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    // ============ 接收这一关 ============

    /// <summary>
    /// 「对方发来内容」要先过的关：<c>block</c> 直接拒，<c>confirm</c> 要在本机点允许。
    /// 返回 null = 放行；否则就是给浏览器的回执。
    /// </summary>
    /// <param name="uploadId">接收请求时给定，同一个 id 只问一次（续传 / 重试不再打扰）。</param>
    private static IResult? GateInbound(HttpContext ctx, string what, string? uploadId = null)
    {
        ShareOptions o = Options;
        if (o.Inbound == ShareInbound.block) return Refuse(StatusCodes.Status403Forbidden, "paused");
        if (o.Inbound != ShareInbound.confirm) return null;
        if (uploadId != null && ApprovedUploads.ContainsKey(uploadId)) return null;

        SharePeer peer = PeerOf(ctx);
        InboundAnswer answer = ShareInboundPrompt.Ask(peer.Name, what, ctx.RequestAborted);
        if (answer != InboundAnswer.Allowed)
        {
            return answer switch
            {
                InboundAnswer.Timeout => Refuse(StatusCodes.Status408RequestTimeout, "timeout"),
                InboundAnswer.Busy => Refuse(StatusCodes.Status429TooManyRequests, "busy"),
                _ => Refuse(StatusCodes.Status403Forbidden, "declined"),
            };
        }

        if (uploadId != null) Approve(uploadId);
        return null;
    }

    /// <summary>「需要确认」模式下这个接收是否已经被允许过（其它模式一律放行）。</summary>
    private static bool UploadApproved(string uploadId) =>
        Options.Inbound != ShareInbound.confirm || ApprovedUploads.ContainsKey(uploadId);

    private static void Approve(string uploadId)
    {
        DateTime now = DateTime.UtcNow;

        // 只记「问过一次」，顺手把六小时前的清掉；丢了的代价是最多再问一遍。
        foreach (var pair in ApprovedUploads)
            if (now - pair.Value > TimeSpan.FromHours(6)) ApprovedUploads.TryRemove(pair.Key, out _);

        ApprovedUploads[uploadId] = now;
    }

    /// <summary>当前请求里的连接端 clientId：优先请求头，其次查询参数（清洗后最长 64）。</summary>
    private static string ClientIdOf(HttpContext ctx)
    {
        string id = SharePeerRegistry.CleanClientId(ctx.Request.Headers["X-Share-Client"].ToString());
        if (id.Length == 0) id = SharePeerRegistry.CleanClientId(ctx.Request.Query["client"].ToString());
        return id;
    }

    /// <summary>
    /// 连接端身份键：优先请求头 <c>X-Share-Client</c>，其次查询参数 <c>client</c>
    /// （原生 &lt;a download&gt; 下载无法带自定义头）；都没有就用来源 IP 兜底。
    /// 只是显示分组，不是认证。
    /// </summary>
    private static string PeerKey(HttpContext ctx, IPAddress? remote = null)
    {
        string id = ClientIdOf(ctx);
        if (id.Length > 0) return id;
        IPAddress? ip = remote ?? Normalize(ctx.Connection.RemoteIpAddress);
        return "ip:" + (ip?.ToString() ?? "unknown");
    }

    /// <summary>
    /// 连接端临时昵称：优先头 <c>X-Share-Device</c>（URL 编码的 UTF-8，HTTP 头只允许 ASCII），
    /// 其次查询参数 <c>device</c>（已由框架解码）；统一清洗并限长，只用于显示，不作鉴权。
    /// </summary>
    private static string HeaderDeviceName(HttpContext ctx)
    {
        string raw = ctx.Request.Headers["X-Share-Device"].ToString();
        if (raw.Length > 0)
        {
            try { return Uri.UnescapeDataString(raw); }
            catch { return raw; }
        }
        return ctx.Request.Query["device"].ToString();
    }

    /// <summary>每个请求的临时昵称登记（只用于界面显示「来自谁」）。</summary>
    private static void RememberPeer(HttpContext ctx, IPAddress? remote)
    {
        string name = HeaderDeviceName(ctx);
        SharePeer peer = Registry.Register(PeerKey(ctx, remote), name);
        lock (Gate)
        {
            _lastDevice = peer.Name;
            _lastSeen = DateTime.Now;
        }
    }

    /// <summary>取当前请求对应的连接端（含昵称）；尚未登记就顺手登记一次。</summary>
    private static SharePeer PeerOf(HttpContext ctx) =>
        Registry.Register(PeerKey(ctx), HeaderDeviceName(ctx));

    private static IResult Refuse(int status, string error) =>
        WriteJson(new { ok = false, error }, status);

    // ============ 工具 ============

    private static async Task<T?> ReadJson<T>(HttpContext ctx) where T : class
    {
        try
        {
            return await JsonSerializer.DeserializeAsync<T>(ctx.Request.Body, JsonIn, ctx.RequestAborted);
        }
        catch
        {
            return null;
        }
    }

    private static IResult WriteJson(object value) =>
        Results.Text(JsonSerializer.Serialize(value, JsonOut), "application/json; charset=utf-8");

    private static IResult WriteJson(object value, int statusCode) =>
        Results.Text(JsonSerializer.Serialize(value, JsonOut), "application/json; charset=utf-8", statusCode: statusCode);

    private static IResult BadRequest(string error) =>
        WriteJson(new { ok = false, error });

    private static IPAddress? Normalize(IPAddress? ip)
    {
        if (ip == null) return null;
        return ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;
    }

    private static string ProvidedToken(HttpContext ctx)
    {
        string path = ctx.Request.Path.Value ?? "";
        if (path.StartsWith("/s/", StringComparison.Ordinal))
            return Uri.UnescapeDataString(path[3..].Trim('/'));

        string auth = ctx.Request.Headers.Authorization.ToString();
        if (auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return auth[7..].Trim();

        string header = ctx.Request.Headers["X-Share-Token"].ToString();
        if (header.Length > 0) return header.Trim();

        return ctx.Request.Query["k"].ToString();
    }

    /// <summary>定长比较（同 <see cref="Ai.AiSettings.TokenEquals"/>）。</summary>
    private static bool TokenEquals(string? provided, string? expected)
    {
        if (string.IsNullOrEmpty(provided) || string.IsNullOrEmpty(expected)) return false;
        if (provided.Length != expected.Length) return false;

        int diff = 0;
        for (int i = 0; i < provided.Length; i++) diff |= provided[i] ^ expected[i];
        return diff == 0;
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* 删除失败不影响已提交结果 */ }
    }

    private const string TokenHintHtml =
        "<!doctype html><meta charset=\"utf-8\">" +
        "<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">" +
        "<body style=\"font:14px/1.6 system-ui;padding:32px;color:#1B1F27;background:#F9FAFB\">" +
        "<h3 style=\"font-size:16px\">此共享需要访问令牌</h3>" +
        "<p style=\"color:#6B7280\">请使用带令牌的完整地址，或扫描主机上显示的二维码。</p>" +
        "</body>";

}
