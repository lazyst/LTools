using System;
using System.Threading;
using System.Threading.Tasks;

namespace LTools.Core.Link;

/// <summary>
/// 提权进程这一侧的链路客户端：随 LTools 启动，后台反复试连宿主的管道，
/// 连上后用 <see cref="PanelHost"/> 应答面板命令。
/// </summary>
/// <remarks>
/// <para>
/// 方向是「宿主（普通权限）做服务端、提权进程做客户端」——中完整性进程不能写高完整性的命名管道，
/// 反过来可以（见 <see cref="LinkServer"/> 的说明与 <c>docs/architecture.md</c>）。
/// </para>
/// <para>
/// 宿主可能晚启动 / 重启：这里带退避重连（250ms → 最多 5s）。启动与关停都不阻塞 UI；
/// 关停只取消重连循环，不等它退出。
/// </para>
/// </remarks>
internal static class LinkWorker
{
    private static CancellationTokenSource? _cts;
    private static LinkClient? _client;

    // 上一次连不上的原因与时间：同一句错误 30 秒内只记一次。
    private static string? _lastConnectError;
    private static long _lastConnectErrorAt;

    /// <summary>后台重连循环已启动。</summary>
    public static bool IsRunning => Volatile.Read(ref _cts) != null;

    /// <summary>当前连着宿主。</summary>
    public static bool IsConnected => Volatile.Read(ref _client) is { IsOpen: true };

    /// <summary>启动后台重连（幂等）。</summary>
    public static void Start()
    {
        var cts = new CancellationTokenSource();
        if (Interlocked.CompareExchange(ref _cts, cts, null) != null)
        {
            cts.Dispose();
            return;
        }

        CancellationToken token = cts.Token;

        // 令牌由提权进程写（可信写入方）：宿主只读它。同步写，保证随后拉起的宿主能读到。
        LinkToken.Ensure();

        _ = Task.Run(() => RunAsync(token));
    }

    /// <summary>给宿主推一条事件；没有宿主就丢掉（通知是「尽量送到」）。</summary>
    public static Task NotifyAsync(string method, object? payload = null, CancellationToken cancellationToken = default) =>
        Volatile.Read(ref _client)?.NotifyAsync(method, payload, cancellationToken) ?? Task.CompletedTask;

    /// <summary>
    /// 向宿主发一条请求（交互类动作单元用它弹窗：界面归宿主）。
    /// 没连上时抛 <see cref="InvalidOperationException"/>，调用方据此退回本地弹窗。
    /// </summary>
    public static Task<LinkMessage> RequestAsync(string method, object? payload = null,
        int timeoutMs = 5000, CancellationToken cancellationToken = default)
    {
        LinkClient? client = Volatile.Read(ref _client);
        if (client is not { IsOpen: true })
            return Task.FromException<LinkMessage>(new InvalidOperationException("没连上界面宿主"));

        return client.RequestAsync(method, payload, timeoutMs, cancellationToken);
    }

    /// <summary>
    /// 把「显示面板」交给宿主。宿主还没连上（主程序刚启动那几秒）就**记着**，连上后补发——
    /// 面板只有一个家（普通权限宿主），提权进程不再自己开一份。
    /// 光标坐标在这里取，宿主拿到的就是唤起瞬间的位置。
    /// </summary>
    public static void RequestShow(IntPtr contextHwnd, string? page = null)
    {
        int x = 0, y = 0;
        try
        {
            if (LTools.Native.Win32.GetCursorPos(out LTools.Native.Win32.Point pt)) { x = pt.X; y = pt.Y; }
        }
        catch { /* 取不到就让宿主自己定位 */ }

        Interlocked.Exchange(ref _pendingShow, new PendingShow(contextHwnd, x, y, page));
        FlushPending();
    }

    /// <summary>主动关闭面板（动作单元「关闭面板」）：钉住时也真关。没连上就丢掉。</summary>
    public static void RequestPanelClose()
    {
        if (Volatile.Read(ref _client) is not { IsOpen: true }) return;
        _ = NotifyAsync(LinkMethods.EventPanelClose);
    }

    /// <summary>把「开 / 关面板」交给宿主；没连上同样记着，连上后补发。</summary>
    public static void RequestToggle()
    {
        Interlocked.Exchange(ref _pendingToggle, 1);
        FlushPending();
    }

    /// <summary>把「显示面板并停在暂存区」交给宿主（同样可以在没连上时先记着）。</summary>
    public static void RequestStash()
    {
        Interlocked.Exchange(ref _pendingStash, 1);
        FlushPending();
    }

    /// <summary>
    /// 收起面板（点悬浮按钮那一下算「用完即收」）。**不排队**：宿主没连上时直接丢掉——
    /// 等连上再收会收掉后面新开的那一扇。
    /// </summary>
    public static void RequestDismiss()
    {
        if (Volatile.Read(ref _client) is not { IsOpen: true }) return;
        _ = NotifyAsync(LinkMethods.EventPanelDismiss);
    }

    /// <summary>
    /// 贴图菜单开着时来了一下鼠标按下：把坐标交给宿主，由它按真实 WPF 状态判「点在菜单里还是外面」。
    /// </summary>
    /// <remarks>
    /// 从鼠标钩子线程调用：只排队发一条通知，不等答复（钩子不能阻塞）。没连上就丢掉——
    /// 菜单在宿主里，宿主不在就没人能关它。
    /// </remarks>
    public static void ReportPinMenuClick(int x, int y)
    {
        if (Volatile.Read(ref _client) is not { IsOpen: true }) return;
        _ = NotifyAsync(LinkMethods.EventPinMenuClick, new PinMenuClickEvent(x, y));
    }

    /// <summary>
    /// 把「开关速记」交给宿主（窗口只有一个家，见 <see cref="Features.QuickNote.Toggle"/>）。
    /// 没连上同样先记着，连上后补发。
    /// </summary>
    public static void RequestNote()
    {
        Interlocked.Exchange(ref _pendingNote, 1);
        FlushPending();
    }

    /// <summary>把「开关辅助工具」交给宿主（窗口只有一个家，见 <see cref="Views.InfoHelperWindow.Toggle"/>）。</summary>
    public static void RequestInfoHelper()
    {
        Interlocked.Exchange(ref _pendingInfoHelper, 1);
        FlushPending();
    }

    /// <summary>
    /// 把「开 / 切 / 关设置窗口」交给宿主（窗口只有一个家，见 <see cref="Features.ConfigHelper"/>）。
    /// 没连上同样先记着，连上后补发。
    /// </summary>
    public static void RequestSettings(SettingsOpenRequest request)
    {
        Interlocked.Exchange(ref _pendingSettings, request);
        FlushPending();
    }

    private sealed record PendingShow(IntPtr Hwnd, int X, int Y, string? Page = null);

    private static PendingShow? _pendingShow;
    private static int _pendingToggle;
    private static int _pendingStash;
    private static int _pendingNote;
    private static int _pendingInfoHelper;
    private static SettingsOpenRequest? _pendingSettings;

    /// <summary>宿主连上了 / 刚被要求：把攒着的那一次补发出去（同一件事只留最后一次）。</summary>
    private static void FlushPending()
    {
        if (Volatile.Read(ref _client) is not { IsOpen: true }) return;

        if (Interlocked.Exchange(ref _pendingToggle, 0) != 0)
            _ = NotifyAsync(LinkMethods.EventPanelToggle);

        if (Interlocked.Exchange(ref _pendingStash, 0) != 0)
            _ = NotifyAsync(LinkMethods.EventPanelStash);

        if (Interlocked.Exchange(ref _pendingShow, null) is { } show)
            _ = NotifyAsync(LinkMethods.EventPanelShow, new PanelShowRequest(show.Hwnd.ToInt64(), show.X, show.Y, show.Page));

        if (Interlocked.Exchange(ref _pendingNote, 0) != 0)
            _ = NotifyAsync(NoteMethods.Toggle);

        if (Interlocked.Exchange(ref _pendingInfoHelper, 0) != 0)
            _ = NotifyAsync(LinkMethods.EventInfoHelper);

        if (Interlocked.Exchange(ref _pendingSettings, null) is { } settings)
            _ = NotifyAsync(SettingsMethods.Show, settings);
    }

    /// <summary>停止重连并断开（幂等）。不等后台任务退出。</summary>
    public static void Stop()
    {
        CancellationTokenSource? cts = Interlocked.Exchange(ref _cts, null);
        try { cts?.Cancel(); } catch { /* 已释放 */ }

        LinkClient? client = Interlocked.Exchange(ref _client, null);
        if (client != null) _ = client.DisposeAsync();
    }

    /// <summary>
    /// 宿主发来的事件：面板 / 点选器 / 贴图菜单状态（钩子靠它们让开面板鼠标弹出手势）、
    /// 遮罩关窗要吞掉的抬起、录屏跑完的通知。
    /// </summary>
    private static void HandleHostEvent(LinkMessage message)
    {
        try
        {
            if (message.Method == LinkMethods.EventPanelState && message.Read<PanelStateEvent>() is { } state)
                PanelHostBridge.ApplyPanelState(state);
            else if (message.Method == LinkMethods.EventPickerActive
                     && message.Read<PickerActiveEvent>() is { } picker)
                Hooks.MouseHook.SetWindowPickerActive(picker.Active);
            else if (message.Method == LinkMethods.EventInputSwallow
                     && message.Read<SwallowInputEvent>() is { } swallow)
                Features.CapturePro.ExitInput.Apply(swallow);
            else if (message.Method == LinkMethods.EventInputSuspend
                     && message.Read<InputSuspendEvent>() is { } suspend)
                InputGuard.Apply(suspend);
            else if (message.Method == LinkMethods.EventHotkeyCapture
                     && message.Read<InputCaptureEvent>() is { } capture)
            {
                Features.HotkeyCapture.ApplyRemote(capture.Capturing);
                AppLog.Info("Link", capture.Capturing ? "快捷键录入中：键盘钩子让路" : "快捷键录入结束：钩子恢复");
            }
            else if (message.Method == LinkMethods.EventPinState
                     && message.Read<PinStateEvent>() is { } pin)
                Features.CapturePro.PinShortcutRoute.ApplyState(pin.Hwnd, pin.State);
            else if (message.Method == LinkMethods.EventPinMenu
                     && message.Read<PinMenuEvent>() is { } pinMenu)
                Features.CapturePro.PinMenuMirror.Apply(pinMenu.Open);
            else if (message.Method == LinkMethods.EventPinOverlay
                     && message.Read<PinOverlayEvent>() is { } pinOverlay)
                Features.CapturePro.PinMenuMirror.ApplyOverlay(pinOverlay.Rects);
            else if (message.Method == LinkMethods.EventRecordKeys
                     && message.Read<RecordKeysEvent>() is { } recordKeys)
                Features.CapturePro.RecordShortcutRoute.ApplyState(recordKeys);
            else if (message.Method == LinkMethods.EventScrollCapture
                     && message.Read<ScrollCaptureEvent>() is { } scroll)
            {
                // 长截图在宿主里跑、钩子在这里：宿主推来「在观察 + 目标窗口矩形」，滚轮只观察不吞，
                // 观察到的输入再送回宿主触发抓帧（静态状态不跨进程，只让宿主设是没用的）。
                if (scroll.Active)
                {
                    AppLog.Info("Link", $"长截图：观察滚轮（窗口 {scroll.Left},{scroll.Top}–{scroll.Right},{scroll.Bottom}）");
                    Features.CapturePro.ScrollCaptureHookState.Start(
                        scroll.Left, scroll.Top, scroll.Right, scroll.Bottom,
                        delta => ReportScrollInput(ScrollInputKinds.Wheel, delta),
                        key => ReportScrollInput(key switch
                        {
                            Features.CapturePro.ScrollCaptureHookState.Key.Finish => ScrollInputKinds.Finish,
                            Features.CapturePro.ScrollCaptureHookState.Key.Cancel => ScrollInputKinds.Cancel,
                            _ => ScrollInputKinds.AutoScroll,
                        }));
                }
                else
                {
                    Features.CapturePro.ScrollCaptureHookState.Stop();
                }
            }
            else if (message.Method == LinkMethods.EventCaptureRecordDone)
                CaptureBridge.OnRecordingFinished();
            else if (message.Method == LinkMethods.EventConfigChanged)
                ConfigChangedHost.OnEvent(message);
            else if (message.Method == UiXamlMethods.Event)
                Features.UserUi.UiXamlBridge.HandleHostEvent(message);
            else if (message.Method == UiXamlMethods.Closed)
                Features.UserUi.UiXamlBridge.HandleHostClosed(message);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Link", $"处理宿主事件失败（{message.Method}）：{ex.Message}");
        }
    }

    /// <summary>
    /// 长截图的滚轮 / 键（钩子线程 → 宿主 UI 线程）：断线时丢掉，宿主那边的模式也一起没了。
    /// </summary>
    private static void ReportScrollInput(string kind, int delta = 0)
    {
        if (Volatile.Read(ref _client) is not { IsOpen: true }) return;
        _ = NotifyAsync(LinkMethods.EventScrollInput, new ScrollInputEvent(kind, delta));
    }

    /// <summary>
    /// 连不上宿主的日志：同一句错误 30 秒内只记一次。握手被拒（令牌 / 数据目录 / 版本）记警告，
    /// 排队等宿主起来记信息——「窗口永远不出来」要能从日志里一眼看出来。
    /// </summary>
    private static void ReportConnectFailure(Exception ex)
    {
        Exception root = ex.GetBaseException();
        string message = root.Message;

        long now = Environment.TickCount64;
        if (string.Equals(message, _lastConnectError, StringComparison.Ordinal)
            && now - _lastConnectErrorAt < 30_000)
        {
            return;
        }

        _lastConnectError = message;
        _lastConnectErrorAt = now;

        if (root is LinkException) AppLog.Warn("Link", $"连不上界面宿主：{message}");
        else AppLog.Info("Link", $"等界面宿主（{message}）");
    }

    private static async Task RunAsync(CancellationToken token)
    {
        int delay = 250;

        while (!token.IsCancellationRequested)
        {
            LinkClient? client = null;
            try
            {
                // 令牌由提权进程写（宿主只读）：还没写就等一等，别猜。
                string? secret = LinkToken.Read();
                if (secret == null)
                {
                    await Task.Delay(500, token).ConfigureAwait(false);
                    continue;
                }

                client = await LinkClient.ConnectAsync(LinkToken.PipeName, secret, "worker",
                    onEvent: HandleHostEvent, timeoutMs: 800, cancellationToken: token,
                    handler: PanelHost.HandleAsync)
                    .ConfigureAwait(false);

                Volatile.Write(ref _client, client);
                delay = 250;
                _lastConnectError = null;

                // 连上之前按的「显示 / 切换面板」不能丢：补发出去（面板只有一个家）。
                FlushPending();

                try { await client.NotifyAsync(LinkMethods.EventClientReady, cancellationToken: token).ConfigureAwait(false); }
                catch (Exception ex) { AppLog.Warn("Link", $"通知宿主就绪失败：{ex.Message}"); }

                AppLog.Info("Link", "已连上界面宿主");

                // 断开（宿主退出 / 重启）就回去重连。
                await client.WhenClosed.WaitAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                // 宿主还没起 / 正在重启是常态，不按秒刷日志；但「握手被拒」这类硬伤
                // 不能悄悄吞掉——否则界面永远不出来，日志里还一片安静。
                ReportConnectFailure(ex);
            }
            finally
            {
                if (client != null)
                {
                    Interlocked.CompareExchange(ref _client, null, client);
                    PanelHostBridge.DropPanelState();            // 断开就当面板没了
                    InputGuard.Reset();                          // 画布 / 快捷键挂起是宿主推来的，一起作废
                    Features.HotkeyCapture.ResetRemote();        // 宿主里的录入框状态同理
                    Features.CapturePro.PinShortcutRoute.DropRemote();   // 宿主里的贴图影子也作废
                    Features.CapturePro.PinMenuMirror.Drop();     // 贴图菜单开合是宿主推来的，一起作废
                    Features.CapturePro.RecordShortcutRoute.DropRemote(); // 录屏条的快捷键盘快照同理
                    Features.CapturePro.ScrollCaptureHookState.Stop();    // 长截图观察也是宿主推来的
                    Features.UserUi.UiXamlSession.StopAll();              // 宿主没了，用户窗口的会话一起收掉
                    try { await client.DisposeAsync().ConfigureAwait(false); } catch { /* 已断开 */ }
                }
            }

            try { await Task.Delay(delay, token).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }

            delay = Math.Min(delay * 2, 5000);
        }
    }
}
