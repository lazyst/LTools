using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LTools.Core;
using LTools.Features;
using LTools.Features.CapturePro;
using LTools.Native;

namespace LTools.Views.CapturePro;

/// <summary>
/// 长截图：覆盖层变成**透明壳**（只留小面板 + 细描边），页面自己收滚轮；
/// 进入之后就开一条**连续抓帧**的后台流水线，用户怎么滚就怎么拼。自动滚动时由程序替用户滚；
/// Enter 完成、Esc 放弃。
/// </summary>
/// <remarks>
/// <para>
/// 六条「为什么这么做」（照 snow-shot 的长截图，2026-12 按 1.6.6 源码重做）：
/// ① **覆盖层不能盖住目标窗口**。Chromium 一判定自己被整个盖住就把送进来的滚轮全丢掉
/// （投消息 / <c>WM_VSCROLL</c> / 真滚轮一起失效，页面自数的滚轮事件数一动不动）——这是
/// 「长截图拼不出 / 效果不理想」的根。所以长截图期间 <see cref="Root"/> 变透明、冻结画面收起：
/// 选区里 alpha = 0，Windows 的命中测试直接穿透到下面的页面（snow-shot 的
/// <c>scrollinput.cpp</c> 同一句注释：「Layered transparent overlays pass mouse input through」）。
/// ② **抓帧是连续的，不是滚轮触发的**。snow-shot 的 <c>ScreenshotScrollingPipeline</c> 一进长截图
/// 就按自适应帧率（1–30 fps）不断抓帧，拼不上就丢，跟滚轮事件完全解耦。所以它不在乎你怎么滚：
/// 滚轮、触控板、拖滚动条、PageDown 都一个样。滚轮触发抓帧的旧做法只能覆盖「一格一格慢慢滚」，
/// 这是「要慢慢滚才能截长图」的根。
/// ③ **抓每一帧都拼**（不丢帧、不等落定）。浏览器的平滑滚动每帧只走几十像素，帧率越高两帧的
/// 重叠越大，运动估计越不容易认错；等落定再抓会漏掉中间那一截，快滚时更是直接跳过一大段。
/// 单线程串行「抓一帧 → 拼一帧」保证**每一帧都进了拼接器**，代价只是帧率随成本降低（snow-shot
/// 用邮箱丢旧帧，我们这里没必要丢）。
/// ④ **滚轮归页面**，覆盖层不转发、不吞（<see cref="MouseHook"/> 只顺手观察一份做日志 / 判定
/// 「用户在滚」）。页面真滚到哪儿由拼接器自己算（运动估计），观察到的滚轮格数不参与拼接。
/// ⑤ 帧**优先抓屏幕上的选区**：长截图期间覆盖层是透明壳，选区里看到的就是页面本身；屏幕抓取是
/// 真正的当前画面，`PrintWindow` 对 Chromium 常常慢一拍。`PrintWindow` 只在屏幕抓取失败时兜底
/// （窗口被别的置顶窗挡住等）。
/// ⑥ **自动滚动**照 snow-shot 的 <c>ScreenshotScrollingAutoScroller</c>：投一格 → 流水线自己抓，
/// 投递先走「直接投 <c>WM_MOUSEWHEEL</c>」（<see cref="ScrollInput.WheelStepTo"/>，不动光标），
/// 窗口不认（WPF 目标）再退到真滚轮（<see cref="ScrollInput.WheelAt"/>）。
/// </para>
/// </remarks>
public partial class CaptureOverlayWindow
{
    private const int ScrollStreamTargetMs = 33;    // 连续抓帧的目标周期：约 30 帧/秒（snow-shot 的帧率上限）
    private const int ScrollPreviewEveryMs = 140;   // 预览最密多久重画一次（整张图随长度变贵）
    private const int ScrollStatusEveryMs = 90;     // 状态行最密多久刷新一次
    private const int ScrollPreviewWidth = 408;     // 小预览的采样像素上限（面板 204 DIP，按 200% 也够）
    private const int ScrollPreviewHeight = 472;
    private const int ScrollAutoDelta = 120;        // 自动滚动一次投几格（一个 WHEEL_DELTA）
    private const int ScrollAutoMaxIdleMs = 2200;   // 自动滚动：多久没有新内容就判「到底 / 抓不到」
    private const int ScrollStreamStopWaitMs = 500; // 完成时等后台那一帧收尾的上限
    private const int ScrollStartSettleMs = 100;    // 等透明壳与「抓帧排除」被 DWM 真正应用再抓首帧

    private bool _scrollMode;
    private bool _scrollReady;
    private IntPtr _scrollTarget;
    private IScrollStitch _scroll = new ScrollStitch();
    private readonly ScrollCaptureShield _scrollShield = new();
    private readonly object _scrollGate = new();
    private Rect _scrollRect;          // 选区（窗口 DIP）：小面板围着它摆
    private int _scrollView;           // 沿轴的一屏长度（物理像素）
    private int _scrollWidth;          // 拼接图的宽（物理像素）
    private int _scrollHeight;         // 拼接图的高（物理像素）
    private int _scrollShown;          // 上一次拿到的拼接长度（状态行「几屏」用）
    private int _scrollStill;          // 连续「没动」的帧数
    private int _scrollMiss;           // 连续「认不出重叠」的帧数
    private bool _scrollFull;
    private StitchAxis _scrollAxis = StitchAxis.Vertical;
    private bool _scrollAuto;          // 自动滚动开着
    private bool _scrollRealWheel;     // 投消息不认 → 改成真滚轮（会把光标挪进选区）
    private int _scrollAutoInterval = ScreenshotBehavior.DefaultScrollingAutoScrollIntervalMs;
    private int _scrollAutoPosts;      // 自动滚动投了几格还没有新内容
    private readonly ScrollCadence _scrollCadence = new();
    private readonly Stopwatch _scrollAutoClock = new();   // 距上一次投滚轮过了多久（节奏按「两次投递之间」算）
    private int _scrollGen;             // 拼接代次：换方向 / 重开时 +1，旧的异步结果据此作废
    private DispatcherTimer? _scrollAutoTimer;  // 自动滚动的下一格

    // ============ 连续抓帧 ============
    private CancellationTokenSource? _scrollStream;
    private Task? _scrollStreamTask;
    private long _scrollWheelSeen;      // 收到几格手动滚轮（日志 / 排查用）
    private long _scrollLastWheelTick;  // 最近一次真滚轮的时刻（判定「用户正在滚」）
    private long _scrollLastGrowthTick; // 最近一次画布变长的时刻（自动滚动判到底）
    private int _scrollFrames;          // 抓过多少帧
    private int _scrollAccepted;        // 接上 / 落在已有范围里的帧数
    private int _scrollStillCount;      // 没动的帧数
    private int _scrollMissCount;       // 认不出重叠的帧数
    private int _scrollFailedCount;     // 抓不到的帧数
    private int _scrollDown;            // 往下接新内容的帧数（Append）
    private int _scrollUp;              // 往上补新内容的帧数（Prepend）
    private long _scrollStatusTick;     // 上一次刷新状态行的时刻

    // 后台每帧的结果只留最新一份交给 UI，UI 忙的时候不会堆一长串 BeginInvoke
    private readonly object _scrollPublishGate = new();
    private ScrollFrameResult? _scrollPendingResult;
    private bool _scrollPublishQueued;

    // 透明壳：进去时的窗口外观与光标，退出来原样还回去
    private Brush? _scrollSavedBackground;
    private Visibility _scrollSavedSurface;
    private Cursor? _scrollSavedCursor;
    private Win32.Point _scrollSavedCursorPoint;
    private bool _scrollCursorMoved;

    /// <summary>目标窗口的内存位图抓不到时用的「窗口矩形」（观察滚轮的范围）。</summary>
    private Int32Rect ScrollTargetRect()
    {
        if (_scrollTarget != IntPtr.Zero && Win32.GetWindowRect(_scrollTarget, out var r) &&
            r.Right > r.Left && r.Bottom > r.Top)
            return new Int32Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);

        return _doc.Area;
    }

    // ============ 进出 ============

    /// <summary>
    /// 进入长截图：等用户自己滚（或打开自动滚动）。返回 false 时留在普通框选（原因已经用 toast 说过）。
    /// </summary>
    private bool StartScrollMode()
    {
        if (EditOnly || _scrollMode || BrowsingHistory) return false;

        // 预选态直接进长截图：先把这块预选落成普通选区（智能选区暂停）
        EndSmartPreviewKeepingSelection();

        if (_sel is not Rect sel || !IsValid(sel)) return false;

        if (SelectionGeometry() == null)
        {
            ToastService.Show("选区被减区挖空了，没有能拼接的内容", "长截图", 2600,
                ToastKind.warning, key: "capture-scroll-empty");
            return false;
        }

        SyncArea();
        var area = _doc.Area;
        if (area.Width < 16 || area.Height < 16)
        {
            ToastService.Show("选区太小了，长截图至少要 16 × 16 像素", "长截图", 2600,
                ToastKind.warning, key: "capture-scroll-small");
            return false;
        }

        // 目标窗口：覆盖层自己是全屏置顶，按「别的进程 + 屏幕坐标」找它下面那个顶层窗口
        int cx = area.X + area.Width / 2;
        int cy = area.Y + area.Height / 2;
        var hwnd = ScreenSnapTargets.TopWindowAtPoint(_hwnd, new System.Drawing.Point(cx, cy));
        if (hwnd == IntPtr.Zero || ForegroundApp.IsShellWindow(hwnd))
        {
            ToastService.Show("没找到能滚动的窗口：请框住页面正文再试", "长截图", 2800,
                ToastKind.warning, key: "capture-scroll-target");
            return false;
        }

        _scrollMode = true;
        _scrollReady = false;
        _scrollTarget = hwnd;
        AppLog.Info("CapturePro.Scroll",
            $"进入长截图：目标窗口 0x{hwnd.ToInt64():X}，选区 {area.X},{area.Y} {area.Width}×{area.Height}");
        AppLog.Info("CapturePro.Scroll", "拼接引擎：" + ScrollStitchFactory.Backend);
        _scrollRect = sel;
        _scrollView = _scrollAxis == StitchAxis.Vertical ? area.Height : area.Width;
        _scrollWidth = area.Width;
        _scrollHeight = 0;
        _scrollShown = 0;
        ResetScrollCounters();
        _scrollFull = false;
        _scrollAuto = false;
        _scrollRealWheel = false;
        _scrollCursorMoved = false;
        _scrollAutoInterval = ScreenshotBehavior.ScrollingAutoScrollIntervalMs;
        _scrollCadence.Reset();
        StopAutoTimer();
        StopScrollStream(wait: false);
        _scrollGen++;
        ReplaceScrollStitch();

        EnterScrollShell();
        ScrollPreview.Source = null;
        UpdateScrollAutoChrome();
        UpdateChrome();                     // 收起框选那套，摆好小面板
        UpdateScrollStatus();

        _ = LoadScrollStart(area);
        return true;
    }

    /// <summary>把这一轮长截图的计数清空（进入 / 重开时用）。</summary>
    private void ResetScrollCounters()
    {
        _scrollStill = 0;
        _scrollMiss = 0;
        _scrollAutoPosts = 0;
        _scrollWheelSeen = 0;
        _scrollLastWheelTick = 0;
        _scrollLastGrowthTick = Environment.TickCount64;
        _scrollStatusTick = 0;
        _scrollFrames = 0;
        _scrollAccepted = 0;
        _scrollStillCount = 0;
        _scrollMissCount = 0;
        _scrollFailedCount = 0;
        _scrollDown = 0;
        _scrollUp = 0;
    }

    // ============ 透明壳 ============

    /// <summary>
    /// 进长截图：覆盖层不再画冻结画面与压暗，只留小面板 + 细描边 —— 页面自己收滚轮才滚得动。
    /// 同时把要观察的滚轮范围（目标窗口矩形）与三个键交给钩子。
    /// </summary>
    private void EnterScrollShell()
    {
        _scrollSavedBackground = Root.Background;
        _scrollSavedSurface = Surface.Visibility;
        _scrollSavedCursor = Cursor;
        _scrollSavedCursorPoint = default;
        if (Win32.GetCursorPos(out var point)) _scrollSavedCursorPoint = point;

        Root.Background = Brushes.Transparent;
        Surface.Visibility = Visibility.Collapsed;
        Cursor = Cursors.Arrow;

        var watch = ScrollTargetRect();
        ScrollCaptureHookState.Start(
            watch.X, watch.Y, watch.X + watch.Width, watch.Y + watch.Height,
            OnScrollWheelObserved, OnScrollKey);

        // 长截图期间：整窗透明 + 冻结画面收起（页面自己收滚轮才滚得动），小面板留在选区外面。
        FocusScrollTarget();

        // 抓帧保护：把覆盖层（含侧边预览面板 / 描边 / 提示）和本进程其他可见窗口从屏幕抓取里排除。
        // 只影响抓屏，不影响屏幕上用户照常看预览、点按钮；任何窗口排除失败就只走 PrintWindow。
        _scrollShield.Activate(_hwnd, _doc.Area);
        AppLog.Info("CapturePro.Scroll", _scrollShield.CanCaptureScreen
            ? "抓帧保护：LTools 自己的窗口已从屏幕抓取排除"
            : "抓帧保护：当前系统不支持排除窗口，改用 PrintWindow 抓目标窗口");
    }

    /// <summary>退出长截图：还回覆盖层原来的样子（冻结画面、压暗、光标），并让钩子恢复原状。</summary>
    private void ExitScrollShell()
    {
        ScrollCaptureHookState.Stop();
        _scrollShield.Deactivate();
        RestoreScrollCursor();

        Root.Background = _scrollSavedBackground ?? Brushes.Transparent;
        Surface.Visibility = _scrollSavedSurface;
        Cursor = _scrollSavedCursor ?? CrossCursor;
        _scrollSavedBackground = null;
        _scrollSavedCursor = null;
    }

    /// <summary>
    /// 把目标窗口抬到前台：真滚轮要么按「光标下的窗口」路由、要么按「前台窗口」路由，
    /// 两条路都要落到页面上（另外用户点过小面板之后前台会变成覆盖层，得顶回去）。
    /// </summary>
    private void FocusScrollTarget()
    {
        if (_scrollTarget == IntPtr.Zero) return;
        if (Win32.GetForegroundWindow() == _scrollTarget) return;
        WindowAction.ActivateNoWait(_scrollTarget);
    }

    /// <summary>兜底真滚轮会把光标挪进选区：用完还回用户原来停的地方。</summary>
    private void RestoreScrollCursor()
    {
        if (!_scrollCursorMoved) return;
        _scrollCursorMoved = false;
        if (_scrollSavedCursorPoint.X != 0 || _scrollSavedCursorPoint.Y != 0)
            Win32.SetCursorPos(_scrollSavedCursorPoint.X, _scrollSavedCursorPoint.Y);
    }

    // ============ 钩子回调（UI 线程） ============

    /// <summary>
    /// 钩子观察到一格**真滚轮**落在目标窗口里（页面自己已经滚了）。
    /// 抓帧是连续跑的，这里只记一笔给日志 / 状态行用，不触发抓帧。
    /// </summary>
    private void OnScrollWheelObserved(int delta)
    {
        if (!_scrollMode) return;

        _scrollLastWheelTick = Environment.TickCount64;
        if (_scrollWheelSeen++ == 0)
        {
            var fg = Win32.GetForegroundWindow();
            AppLog.Info("CapturePro.Scroll",
                $"收到第一格手动滚轮（前台 0x{fg.ToInt64():X}，目标 0x{_scrollTarget.ToInt64():X}" +
                $"{(fg == _scrollTarget ? "，一致" : "，不一致")}）");
        }

        if (_scrollAuto)
            UpdateScrollStatus("自动滚动中：按空格停下就能自己滚");
    }

    /// <summary>钩子吞下来的三个键：Enter 完成 / Esc 放弃 / 空格开关自动滚动。</summary>
    private void OnScrollKey(ScrollCaptureHookState.Key key)
    {
        if (!_scrollMode) return;

        switch (key)
        {
            case ScrollCaptureHookState.Key.Finish: FinishScroll(); break;
            case ScrollCaptureHookState.Key.Cancel: CancelScroll(); break;
            case ScrollCaptureHookState.Key.AutoScroll: ToggleAutoScroll(); break;
        }
    }

    /// <summary>首帧：从目标窗口取一屏，交给拼接器当起点（后台做，抓一帧可能几十毫秒）。</summary>
    private async Task LoadScrollStart(Int32Rect area)
    {
        // 先进长截图、再抓首帧：覆盖层刚变透明壳、抓帧排除也刚设上，等 DWM 真正应用再抓
        // （否则首帧抓到的还是压暗的冻结画面 / 侧边预览面板）。
        await Task.Delay(ScrollStartSettleMs);

        var hwnd = _scrollTarget;
        int gen = _scrollGen;
        bool allowScreen = _scrollShield.CanCaptureScreen;
        BitmapSource? preview = null;
        try
        {
            preview = await Task.Run(() =>
            {
                // 抓帧在锁外（可能几十毫秒，别把拼接器锁住），落进拼接器时再确认方向没换过
                var frame = ScreenShot.CaptureRegion(hwnd, area, allowScreen);
                if (frame == null) return null;

                lock (_scrollGate)
                {
                    if (gen != _scrollGen) return null;
                    _scroll.Start(frame);
                    return _scroll.Preview(ScrollPreviewWidth, ScrollPreviewHeight);
                }
            });
        }
        catch (Exception ex)
        {
            AppLog.Warn("CapturePro.Scroll", $"首帧抓取失败：{ex.Message}");
            CrashLog.Write("CapturePro.ScrollStart", ex);
        }

        // 换方向 / 退出之后这一帧作废（否则会把旧方向的图贴到新拼接上）
        if (!_scrollMode || gen != _scrollGen) return;

        if (preview == null)
        {
            AppLog.Info("CapturePro.Scroll",
                $"首帧没有内容：窗口 0x{hwnd.ToInt64():X}，区域 {area.X},{area.Y} {area.Width}×{area.Height}");
            ExitScrollMode("没抓到页面画面（这个窗口可能不允许后台截取），已回到普通截图");
            return;
        }

        _scrollReady = true;
        _scrollWidth = _scroll.OutputWidth;
        _scrollHeight = _scroll.OutputHeight;
        _scrollShown = _scroll.Extent;
        _scrollLastGrowthTick = Environment.TickCount64;
        _scrollFrames = 1;

        ScrollPreview.Source = preview;
        UpdateScrollStatus();
        UpdateScrollAutoChrome();

        // 流水线开起来：从这里开始不看滚轮，一直抓 / 一直拼，直到退出长截图
        StartScrollStream(gen, hwnd, area, allowScreen);

        // 换方向前自动滚动开着：读完首帧接着滚，别让用户再按一次空格
        if (_scrollAuto) AutoScrollKick();
    }

    /// <summary>
    /// 重开一次拼接（换方向时用）：从当前画面重新开始，已经拼到的内容作废。
    /// 自动滚动开着的话，读完首帧接着自动滚（用户不用再按一次空格）。
    /// </summary>
    private void RestartScroll()
    {
        if (!_scrollMode) return;

        StopAutoTimer();
        StopScrollStream(wait: true);
        _scrollReady = false;
        ResetScrollCounters();
        _scrollFull = false;
        _scrollCadence.Reset();
        _scrollAutoClock.Reset();
        _scrollWidth = 0;
        _scrollHeight = 0;
        _scrollShown = 0;
        ScrollPreview.Source = null;

        _scrollGen++;                       // 旧的抓帧结果作废
        ReplaceScrollStitch();

        var area = _doc.Area;
        _scrollView = _scrollAxis == StitchAxis.Vertical ? area.Height : area.Width;

        UpdateScrollAutoChrome();
        UpdateScrollStatus("已重新开始拼接");
        _ = LoadScrollStart(area);
    }

    /// <summary>退出长截图，回到普通框选（原截图与选区都还在，没有丢）。</summary>
    private void ExitScrollMode(string? message = null)
    {
        StopAutoTimer();
        StopScrollStream(wait: true);
        _scrollMode = false;
        _scrollReady = false;
        _scrollTarget = IntPtr.Zero;
        _scrollShown = 0;
        _scrollStill = 0;
        _scrollMiss = 0;
        _scrollAuto = false;
        _scrollRealWheel = false;
        _scrollFull = false;

        _scrollGen++;                       // 还在飞的那一帧作废
        ReplaceScrollStitch();

        ExitScrollShell();
        ScrollPreview.Source = null;
        ScrollFrame.Visibility = Visibility.Collapsed;
        ScrollPanel.Visibility = Visibility.Collapsed;

        UpdateChrome();

        if (message != null)
            ToastService.Show(message, "长截图", 3000, ToastKind.warning, key: "capture-scroll");
    }

    /// <summary>
    /// 换一个拼接器：原生引擎在就用原生，不在就退回 C# 实现；旧的立刻释放。
    /// 调用前必须保证后台抓帧已经停下（<see cref="StopScrollStream"/> 传 <c>wait: true</c>），
    /// 否则可能把原生会话释放到一半、后台还在往里推帧。
    /// </summary>
    private void ReplaceScrollStitch()
    {
        IScrollStitch previous;
        lock (_scrollGate)
        {
            previous = _scroll;
            _scroll = ScrollStitchFactory.Create(_scrollAxis);
        }

        previous.Dispose();
    }

    // ============ 连续抓帧流水线 ============

    /// <summary>
    /// 开一条连续抓帧的后台任务：一直「抓一帧 → 拼一帧」，直到退出长截图 / 换方向 / 完成。
    /// 这是照 snow-shot <c>ScreenshotScrollingPipeline</c> 的做法：抓帧与滚轮解耦，帧率自适应。
    /// </summary>
    private void StartScrollStream(int gen, IntPtr hwnd, Int32Rect area, bool allowScreen)
    {
        StopScrollStream(wait: false);
        if (!_scrollMode || !_scrollReady) return;

        var cts = new CancellationTokenSource();
        _scrollStream = cts;
        var stitch = _scroll;

        AppLog.Info("CapturePro.Scroll",
            $"连续抓帧启动：代次 {gen}，目标 {ScrollStreamTargetMs} ms/帧（{_scrollWidth}×{_scrollView}），" +
            (allowScreen ? "抓屏幕" : "PrintWindow"));

        _scrollStreamTask = Task.Run(() => ScrollStreamLoop(gen, hwnd, area, allowScreen, stitch, cts.Token));
        _ = _scrollStreamTask.ContinueWith(task =>
        {
            if (task.IsFaulted && task.Exception != null)
            {
                AppLog.Error("CapturePro.Scroll", "连续抓帧异常退出：" + task.Exception.GetBaseException().Message);
                CrashLog.Write("CapturePro.ScrollStreamTask", task.Exception.GetBaseException());
            }
        }, TaskScheduler.Default);
    }

    /// <summary>
    /// 停掉连续抓帧。<paramref name="wait"/> = 完成 / 收尾时要等它把手上这一帧放回去。
    /// </summary>
    /// <remarks>
    /// 不等待时不能马上 Dispose <see cref="CancellationTokenSource"/>：后台循环可能正卡在
    /// <c>token.WaitHandle.WaitOne</c> 上，Dispose 会把它炸成 <see cref="ObjectDisposedException"/>。
    /// 改成「任务结束后再 Dispose」。
    /// </remarks>
    private void StopScrollStream(bool wait)
    {
        var cts = Interlocked.Exchange(ref _scrollStream, null);
        var task = _scrollStreamTask;
        _scrollStreamTask = null;
        if (cts == null) return;

        try { cts.Cancel(); } catch (ObjectDisposedException) { }

        if (task == null)
        {
            try { cts.Dispose(); } catch { }
            return;
        }

        if (wait)
        {
            try { task.Wait(ScrollStreamStopWaitMs); } catch { /* 收尾时忽略 */ }
            try { cts.Dispose(); } catch { }
            return;
        }

        _ = task.ContinueWith(_ =>
        {
            try { cts.Dispose(); } catch { }
        }, TaskScheduler.Default);
    }

    /// <summary>
    /// 后台主循环：抓一帧 → 交给拼接器 → 把结果（最多一份待处理）交给 UI → 有余量就歇一下。
    /// 周期**上限**是 30 fps（<see cref="ScrollStreamTargetMs"/>）；抓帧 + 拼接比这还慢就背靠背跑，
    /// 不额外等——但**每一帧都拼**，不会像邮箱那样丢帧、也不会漏掉快滚中间那一段。
    /// </summary>
    private void ScrollStreamLoop(int gen, IntPtr hwnd, Int32Rect area, bool allowScreen,
        IScrollStitch stitch, CancellationToken token)
    {
        long lastPreview = 0;
        var streamClock = Stopwatch.StartNew();

        while (!token.IsCancellationRequested)
        {
            if (!_scrollMode || gen != _scrollGen) return;

            var iteration = Stopwatch.StartNew();
            var clock = Stopwatch.StartNew();
            BitmapSource? frame = null;
            try
            {
                frame = ScreenShot.CaptureRegion(hwnd, area, allowScreen);
            }
            catch (Exception ex)
            {
                CrashLog.Write("CapturePro.ScrollStream", ex);
            }

            double captureMs = clock.Elapsed.TotalMilliseconds;
            if (token.IsCancellationRequested || !_scrollMode || gen != _scrollGen) return;

            bool wantPreview = streamClock.ElapsedMilliseconds - lastPreview >= ScrollPreviewEveryMs;
            if (wantPreview) lastPreview = streamClock.ElapsedMilliseconds;

            ScrollFrameResult result;
            try
            {
                lock (_scrollGate)
                {
                    if (gen != _scrollGen || token.IsCancellationRequested) return;
                    result = StitchScrollFrame(stitch, frame, wantPreview, captureMs);
                }
            }
            catch (Exception ex)
            {
                // 拼接这一帧出问题（尺寸变了 / 不变量被破坏）：记下来并收尾，别让后台任务悄悄死掉。
                AppLog.Error("CapturePro.Scroll", "拼接这一帧失败：" + ex.Message);
                CrashLog.Write("CapturePro.ScrollFrame", ex);
                return;
            }

            PublishScrollFrame(gen, result);

            // 这一轮（抓帧 + 拼接）没占满 33ms 才睡；占满了就直接抓下一帧，不人为降速。
            int wait = (int)Math.Round(ScrollStreamTargetMs - iteration.Elapsed.TotalMilliseconds);
            if (wait > 0 && token.WaitHandle.WaitOne(wait)) return;
        }
    }

    /// <summary>
    /// 一帧接进拼接器（调用方持有 <see cref="_scrollGate"/>），返回这一帧的去向。
    /// 抓帧本身在锁外做，这里只做拼接 + 按需生成预览。
    /// </summary>
    private ScrollFrameResult StitchScrollFrame(IScrollStitch stitch, BitmapSource? frame,
        bool wantPreview, double captureMs)
    {
        if (frame == null)
            return new ScrollFrameResult(ScrollFrameStatus.Failed, 0, stitch.Extent,
                stitch.OutputWidth, null, stitch.Full, captureMs, 0);

        var clock = Stopwatch.StartNew();
        int before = stitch.Extent;
        int? shift = stitch.Append(frame);
        int after = stitch.Extent;
        bool full = stitch.Full;
        int width = stitch.OutputWidth;
        int height = stitch.OutputHeight;

        if (shift == null)
        {
            return new ScrollFrameResult(ScrollFrameStatus.Unrecognized, 0, after, width, null, full,
                captureMs, clock.Elapsed.TotalMilliseconds);
        }

        if (shift.Value == 0)
        {
            return new ScrollFrameResult(ScrollFrameStatus.Still, 0, after, width, null, full,
                captureMs, clock.Elapsed.TotalMilliseconds);
        }

        if (after <= before)
        {
            return new ScrollFrameResult(ScrollFrameStatus.Contained, shift.Value, after, width, null, full,
                captureMs, clock.Elapsed.TotalMilliseconds);
        }

        var preview = wantPreview ? stitch.Preview(ScrollPreviewWidth, ScrollPreviewHeight) : null;
        return new ScrollFrameResult(ScrollFrameStatus.Accepted, shift.Value, after, width,
            preview, full, captureMs, clock.Elapsed.TotalMilliseconds, height);
    }

    /// <summary>把后台那一帧的结果交给 UI；UI 忙时只保留最新一份，不排长队。</summary>
    private void PublishScrollFrame(int gen, ScrollFrameResult result)
    {
        lock (_scrollPublishGate)
        {
            _scrollPendingResult = result;
            if (_scrollPublishQueued) return;
            _scrollPublishQueued = true;
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            ScrollFrameResult? pending;
            lock (_scrollPublishGate)
            {
                pending = _scrollPendingResult;
                _scrollPendingResult = null;
                _scrollPublishQueued = false;
            }

            if (pending == null || !_scrollMode || gen != _scrollGen) return;
            ApplyScrollFrame(pending);
        }));
    }

    /// <summary>一帧的结果搬到界面上：预览换掉、状态行说清楚（UI 线程）。</summary>
    private void ApplyScrollFrame(ScrollFrameResult result)
    {
        _scrollFrames++;
        _scrollFull = result.Full;
        if (result.CaptureMs > 0) _scrollCadence.RecordCapture(result.CaptureMs);
        if (result.StitchMs > 0) _scrollCadence.RecordStitch(result.StitchMs);

        long now = Environment.TickCount64;
        bool userScrolling = now - _scrollLastWheelTick < 1500;

        switch (result.Status)
        {
            case ScrollFrameStatus.Failed:
                _scrollFailedCount++;
                _scrollCadence.NoteProgress(false);
                if (_scrollAuto && now - _scrollLastGrowthTick > ScrollAutoMaxIdleMs)
                {
                    StopAutoScroll("抓不到画面了（窗口可能最小化了），自动滚动已停");
                    return;
                }

                if (_scrollFailedCount == 1)
                    AppLog.Warn("CapturePro.Scroll", "这一帧没抓到（窗口可能最小化了 / 选区跨出了窗口）");
                break;

            case ScrollFrameStatus.Unrecognized:
                _scrollMissCount++;
                _scrollMiss++;
                _scrollStill = 0;
                _scrollCadence.NoteProgress(false);
                if (_scrollAuto || userScrolling)
                    NoteScrollStatus(now, _scrollMiss >= 3
                        ? "认不出重叠：慢一点，或者把选区往正文里挪"
                        : "这一帧没认出重叠，继续滚就行");
                break;

            case ScrollFrameStatus.Still:
                _scrollStillCount++;
                _scrollStill++;
                _scrollMiss = 0;
                // 常驻流水线每帧都在抓：用户没滚的时候「没动」是正常的，不能算「拼不上」去拖慢节奏。
                // 只有自动滚动投了滚轮还没动，才说明页面不配合，按退避放慢。
                if (_scrollAuto && _scrollAutoPosts > 0) _scrollCadence.NoteProgress(false);
                if (_scrollAuto && now - _scrollLastGrowthTick > ScrollAutoMaxIdleMs)
                {
                    StopAutoScroll("到底了，自动滚动已停");
                    return;
                }

                if (_scrollAuto || userScrolling)
                    NoteScrollStatus(now, "页面还没动，继续接……");
                break;

            default:
                // Contained（往回滚，内容已经在画布里）与 Accepted（接上新内容）都算「滚动有效」
                _scrollAccepted++;
                _scrollStill = 0;
                _scrollMiss = 0;
                _scrollCadence.NoteProgress(true);
                if (result.Status == ScrollFrameStatus.Accepted)
                {
                    _scrollLastGrowthTick = now;
                    _scrollAutoPosts = 0;
                    if (result.Shift < 0) _scrollDown++;
                    else if (result.Shift > 0) _scrollUp++;
                }

                _scrollHeight = result.Height > 0 ? result.Height : _scrollHeight;
                _scrollWidth = result.Width > 0 ? result.Width : _scrollWidth;
                _scrollShown = result.Extent;

                if (result.Preview != null) ScrollPreview.Source = result.Preview;
                NoteScrollStatus(now, null, force: true);

                if (_scrollFull && _scrollAuto) StopAutoScroll("已到长度上限，自动滚动已停");
                break;
        }
    }

    /// <summary>状态行限流：每 <see cref="ScrollStatusEveryMs"/> 最多刷一次，别让 30 fps 把 UI 拖死。</summary>
    private void NoteScrollStatus(long now, string? note, bool force = false)
    {
        if (!force && now - _scrollStatusTick < ScrollStatusEveryMs) return;
        _scrollStatusTick = now;
        UpdateScrollStatus(note);
    }

    // ============ 滚轮 → 页面（只有自动滚动会用） ============

    /// <summary>
    /// 自动滚动投一格滚轮给目标窗口。返回 false = 没投出去（状态行已经说明原因）。
    /// <paramref name="delta"/> 是纵向滚轮的原始值（负数 = 往下）；横向时换算成往右。
    /// </summary>
    private bool PostScrollStep(int delta)
    {
        int cx = _doc.Area.X + _doc.Area.Width / 2;
        int cy = _doc.Area.Y + _doc.Area.Height / 2;

        bool horizontal = _scrollAxis == StitchAxis.Horizontal;
        // 横向：往右 = +120（WM_MOUSEHWHEEL 的正方向）；纵向：往下 = -120（WM_MOUSEWHEEL 的负方向）
        int step = horizontal ? Math.Abs(delta) : -Math.Abs(delta);

        if (!_scrollRealWheel)
        {
            var posted = ScrollInput.WheelStepTo(_scrollTarget, cx, cy, step, horizontal);
            if (posted == ScrollInput.Status.Posted) return true;

            if (posted == ScrollInput.Status.TargetNotFound)
            {
                UpdateScrollStatus("这个窗口滚不动了（关了 / 最小化了）");
                return false;
            }

            // 窗口不认投递的滚轮（WPF 目标）：改成真滚轮，光标会挪进选区
            _scrollRealWheel = true;
            UpdateScrollStatus("这个窗口不认投递的滚轮：改用真滚轮");
        }

        var status = ScrollInput.WheelAt(cx, cy, step, horizontal);
        if (status == ScrollInput.Status.Sent)
        {
            _scrollCursorMoved = true;
            return true;
        }

        UpdateScrollStatus(status == ScrollInput.Status.CoordinateFailure
            ? "光标挪不进选区：先点一下页面再试"
            : "这一格滚轮发不出去");
        return false;
    }

    // ============ 完成 / 放弃 ============

    /// <summary>长截图完成之后去哪儿：直接复制走 / 交给图片编辑 / 交给切图。</summary>
    internal enum ScrollExit
    {
        Copy,
        Edit,
        Split,
    }

    /// <summary>这次长截图完成后要做什么（<see cref="FinishKind.Scroll"/> 的出口才知道）。</summary>
    internal ScrollExit ScrollAfter { get; private set; } = ScrollExit.Copy;

    private void ScrollDone_Click(object sender, RoutedEventArgs e) => FinishScroll(ScrollExit.Copy);

    private void ScrollEdit_Click(object sender, RoutedEventArgs e) => FinishScroll(ScrollExit.Edit);

    private void ScrollSplit_Click(object sender, RoutedEventArgs e) => FinishScroll(ScrollExit.Split);

    private void ScrollCancel_Click(object sender, RoutedEventArgs e) => CancelScroll();

    /// <summary>
    /// 完成：拼好的长图当成品交回（<see cref="CaptureSession"/> 负责复制 + 提示）。
    /// 「编辑 / 切图」同样先收尾拼图，只是交回之后由会话把图交给对应的窗口。
    /// </summary>
    private void FinishScroll(ScrollExit exit = ScrollExit.Copy)
    {
        if (!_scrollMode) return;

        if (!_scrollReady || _scrollHeight <= 0)
        {
            ToastService.Show("还没读到页面画面，稍等一下再完成", "长截图", 2400,
                ToastKind.warning, key: "capture-scroll-wait");
            return;
        }

        StopAutoTimer();
        StopScrollStream(wait: true);

        // 用户很可能「刚滚完 / 还在滚」就按 Enter：先让后台停下来，再自己抓最后一帧。
        // 这一帧与拼接器完全同一套抓帧 + 拼接：画面变了就补上，没变就是 Still（幂等）。
        int gen = ++_scrollGen;             // 让任何还在飞的帧作废（它们进锁时会看代次）
        BitmapSource? lastFrame = null;
        try
        {
            lastFrame = ScreenShot.CaptureRegion(_scrollTarget, _doc.Area, _scrollShield.CanCaptureScreen);
        }
        catch (Exception ex)
        {
            CrashLog.Write("CapturePro.ScrollFinalFrame", ex);
        }

        BitmapSource image;
        try
        {
            lock (_scrollGate)
            {
                if (gen != _scrollGen) return;
                var last = StitchScrollFrame(_scroll, lastFrame, wantPreview: false, 0);
                if (last.Extent > _scrollHeight) _scrollHeight = last.Extent;

                _scroll.Finish();       // 收尾（固定条已经算在 Extent 里，重复调用无害）
                image = _scroll.Render();
                AppLog.Info("CapturePro.Scroll",
                    $"编辑/切图出口 {exit}：成品 {image.PixelWidth}×{image.PixelHeight}（画布 {_scroll.OutputWidth}×{_scroll.OutputHeight}）");
            }
        }
        catch (Exception ex)
        {
            CrashLog.Write("CapturePro.ScrollRender", ex);
            ToastService.Show("长截图导出失败：" + ex.Message, "长截图",
                ToastService.LongMs, ToastKind.error, key: "capture:scroll-render",
                onClick: AutomationRunner.OpenLogsFolder, actionText: "查看日志");
            return;
        }

        _doc.Area = new Int32Rect(_doc.Area.X, _doc.Area.Y, image.PixelWidth, image.PixelHeight);
        AppLog.Info("CapturePro.Scroll",
            $"完成：成品 {image.PixelWidth}×{image.PixelHeight}（一屏 {_scrollView} 高，" +
            $"抓帧 {_scrollFrames} / 接上 {_scrollAccepted}（下 {_scrollDown} · 上 {_scrollUp}）/ " +
            $"没动 {_scrollStillCount} / 认不出 {_scrollMissCount} / 抓不到 {_scrollFailedCount}，" +
            $"平均 抓帧 {_scrollCadence.CaptureMs:0} ms + 拼接 {_scrollCadence.StitchMs:0} ms）");

        ExitScrollMode();
        ScrollAfter = exit;
        ScrollRequested = exit == ScrollExit.Copy;
        ResultImage = image;
        Finish = FinishKind.Scroll;
        _confirmed = true;
        try { DialogResult = true; }
        catch (InvalidOperationException) { Close(); }
    }

    /// <summary>放弃：回到普通框选（原截图、选区、标注都还在）。</summary>
    private void CancelScroll() => ExitScrollMode("已放弃这次长截图，回到框选");

    /// <summary>窗口关掉时把计时器、连续抓帧与钩子状态停掉（正常出口都会先 <see cref="ExitScrollMode"/>，这里是兜底）。</summary>
    private void Window_Closed(object sender, EventArgs e)
    {
        // 退出那一下（右键 / Esc / Enter）的抬起别漏给下面的程序
        ExitInput.Swallow();
        // 并松开鼠标捕获：抬起被吞掉、捕获不松就会「左键点哪儿都没反应」
        ExitInput.ReleaseMouseCapture();

        StopAutoTimer();
        StopScrollStream(wait: true);
        _scrollShield.Deactivate();
        lock (_scrollGate)
        {
            _scroll.Dispose();
            _scroll = new ScrollStitch();
        }

        StopSmartTicker();
        ScrollCaptureHookState.Stop();
        _scrollMode = false;
        _scrollReady = false;
        _scrollAuto = false;

        SelectionStore.Flush();     // 选区外观是防抖写的，别把最后一下丢在缓存里
    }

    /// <summary>一帧的去向（<see cref="ScrollFrameStatus"/>）：抓不到 / 认不出 / 没动 / 往回滚 / 接上了。</summary>
    private enum ScrollFrameStatus
    {
        /// <summary>这一帧没抓到（窗口关了 / 最小化了）。</summary>
        Failed,

        /// <summary>和上一帧找不到重叠（页面不配合 / 惯性滚动还没落定）。</summary>
        Unrecognized,

        /// <summary>画面没动（到底了 / 还没开始滚）。</summary>
        Still,

        /// <summary>往回滚了：内容已经在画布里，成品不变长。</summary>
        Contained,

        /// <summary>接上了新内容，成品变长。</summary>
        Accepted,
    }

    /// <summary>
    /// 一帧的处理结果。<see cref="Shift"/> 是运动估计给出的带符号位移（负数 = 往下滚 / 往右滚），
    /// 只用于诊断；界面只认 <see cref="Status"/>。
    /// <see cref="CaptureMs"/> / <see cref="StitchMs"/> 给自动滚动 / 诊断算节奏用。
    /// </summary>
    private sealed record ScrollFrameResult(ScrollFrameStatus Status, int Shift, int Extent, int Width,
        BitmapSource? Preview, bool Full,
        double CaptureMs = 0, double StitchMs = 0, int Height = 0);
}
