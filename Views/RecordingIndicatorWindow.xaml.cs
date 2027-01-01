using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using LTools.Core;
using LTools.Features;
using LTools.Features.Running;
using LTools.Native;

namespace LTools.Views;

/// <summary>
/// 屏幕顶部居中的指示器：录制 / 倒计时 / **自动化运行栈**。置顶、不抢焦点。
/// </summary>
/// <remarks>
/// <para>
/// 录制 / 倒计时是单行、点击穿透（<c>WS_EX_TRANSPARENT</c>）：按钮点不到，也不该点到。
/// 自动化运行时改成最多 4 行、每行右侧 ✕（单独停这一份），并给一行「还有 N 个 · 全部…」，
/// 所以窗口默认仍然**对鼠标命中透明**：点击穿透到下层窗口，宏回放里的点击才不会被它吃掉。
/// 只有指针真正停在可点的 ✕ / 全部… 按钮上时才临时摘掉 <c>WS_EX_TRANSPARENT</c>（照全屏画布的工具条），
/// 让按钮照常可点；<c>WS_EX_NOACTIVATE</c> 一直保留（点按钮不抢前台）。
/// 宏回放期间整窗强制穿透：录制的点击可能正好落在这片区域，不能被按钮截走。
/// </para>
/// <para>
/// 行内容来自注册表（<see cref="RunningActions.Snapshot"/>），500ms 刷一次——不是由每个运行各推一份文本，
/// 并发时谁也不会把别人的行冲掉。截图前 <see cref="SuppressForCapture"/> 收整组。
/// </para>
/// <para>
/// 设置 → 通用 → 运行提示里的 <c>ShowRunIndicator</c> 控制整条窗口：关掉后录制 / 倒计时 / 自动化 /
/// 宏回放都不显示；执行器收到配置热更新后经 <see cref="ApplySetting"/> 立即隐藏，打开时按当前状态恢复。
/// </para>
/// </remarks>
public partial class RecordingIndicatorWindow : Window
{
    private const int ClickThroughPollMs = 30;

    /// <summary>最多显示几行（更多折叠成「还有 N 个」）。</summary>
    private const int MaxRows = 4;

    private static RecordingIndicatorWindow? _window;
    private static DispatcherTimer? _timer;
    private static DispatcherTimer? _automationTimer;
    private static DispatcherTimer? _clickPollTimer;
    private static bool _automation;
    private static string? _automationNote;   // 底部灰字的额外说明（停止中 / 慢步骤），随重绘保留
    private static string? _countdownText;    // 倒计时进行中（关掉设置后重开时按它恢复）
    private readonly ObservableCollection<RunRow> _rows = new();
    private bool _pointerOnButton;

    public RecordingIndicatorWindow()
    {
        InitializeComponent();
        AutomationRows.ItemsSource = _rows;
        SourceInitialized += (_, _) =>
        {
            SyncClickThrough();
            StayClickable.Attach(this);
        };
    }

    /// <summary>显示录制中指示器（由 <see cref="MacroRecorder"/> 调用）。</summary>
    public static void ShowIndicator()
    {
        _automation = false;
        _automationNote = null;
        _countdownText = null;
        _automationTimer?.Stop();
        if (!AllowsIndicator(AppState.ShowRunIndicator))
        {
            HideAll();
            return;
        }

        var w = EnsureWindow();
        w._pointerOnButton = false;
        w.RecordingPanel.Visibility = Visibility.Visible;
        w.AutomationPanel.Visibility = Visibility.Collapsed;
        w.Dot.Visibility = Visibility.Visible;
        w.UpdateRecordingText();
        StopClickThroughPolling();
        w.SyncClickThrough();
        w.ShowPill();

        var t = _timer ??= CreateTimer();
        t.Start();
    }

    /// <summary>显示回放倒计时（如「3 秒后回放…」）。</summary>
    public static void ShowCountdown(string text)
    {
        _automation = false;
        _automationNote = null;
        _countdownText = text;
        _automationTimer?.Stop();
        _timer?.Stop();
        if (!AllowsIndicator(AppState.ShowRunIndicator))
        {
            HideAll();
            return;
        }

        var w = EnsureWindow();
        w._pointerOnButton = false;
        w.RecordingPanel.Visibility = Visibility.Visible;
        w.AutomationPanel.Visibility = Visibility.Collapsed;
        w.Dot.Visibility = Visibility.Collapsed;
        w.IndicatorText.Text = $"{text} 秒后回放…";
        StopClickThroughPolling();
        w.SyncClickThrough();
        w.ShowPill();
    }

    /// <summary>
    /// 显示自动化运行栈（行内容来自注册表，500ms 自动重绘）。
    /// <paramref name="note"/> 是底部灰字的额外说明（「正在停止 · 等待当前步骤返回」/「第 3 步已运行 12 秒」）；
    /// 为空时用默认那句（停止热键 + 并发提示）。**没有任何运行时直接收起**——别留一扇空窗口。
    /// </summary>
    public static void ShowAutomation(string? note = null)
    {
        // 流程在后台线程运行：窗口创建 / 更新必须回 UI 线程。
        var app = Application.Current;
        if (app == null) return;
        if (!app.Dispatcher.CheckAccess())
        {
            app.Dispatcher.BeginInvoke(() => ShowAutomation(note));
            return;
        }

        // 用户在设置里关了顶部运行提示：整条 RecordingIndicatorWindow 都不显示。
        if (!AllowsIndicator(AppState.ShowRunIndicator))
        {
            HideAll();
            return;
        }

        // 没有运行 = 没什么可显示：截图 / 识别结束后的「恢复」、停一个已经结束的运行都会走到这里。
        if (RunningActions.Count == 0)
        {
            HideAutomation();
            return;
        }

        // 全都在等用户操作（窗口动作 / 参数框）：屏幕上的窗口就是反馈，
        // 再挂一条「自动化中」只会碍眼。有「正在停止」这类说明时仍然显示。
        if (string.IsNullOrWhiteSpace(note) && AllWaitingForUser())
        {
            HideAutomation();
            return;
        }

        bool wasAutomationVisible = _automation && _window is { IsVisible: true } &&
            _window.AutomationPanel.Visibility == Visibility.Visible;
        _automation = true;
        _automationNote = note;
        _timer?.Stop();

        var w = EnsureWindow();
        w.RecordingPanel.Visibility = Visibility.Collapsed;
        w.AutomationPanel.Visibility = Visibility.Visible;
        // 已经显示自动化栈时反复调用（步骤进度 / 节点更新）不改穿透状态，
        // 否则指针压在 ✕ 上会被瞬间翻回穿透位，悬停与点击都会闪断。
        if (!wasAutomationVisible)
        {
            w._pointerOnButton = false;
            w.SyncClickThrough();
        }

        if (!w.IsVisible) w.ShowPill();
        w.RenderAutomation();
        w.Recenter();
        w.PollClickThrough();
        StartClickThroughPolling();

        var timer = _automationTimer ??= CreateAutomationTimer();
        timer.Start();
    }

    /// <summary>自动化指示器现在是不是显示着（冒烟 / 排查用）。</summary>
    public static bool IsAutomationShowing => _automation && _window?.IsVisible == true;

    /// <summary>隐藏自动化指示器（只隐藏自己这个态，避免误关录制 / 倒计时）。</summary>
    public static void HideAutomation()
    {
        var app = Application.Current;
        if (app == null) return;
        if (!app.Dispatcher.CheckAccess())
        {
            app.Dispatcher.BeginInvoke(() => HideAutomation());
            return;
        }

        if (!_automation) return;
        _automation = false;
        _automationNote = null;
        _automationTimer?.Stop();
        StopClickThroughPolling();
        HideIndicator();
    }

    /// <summary>
    /// 截图 / OCR 前临时收起自动化指示器（它是置顶窗口，会被截进画面）。
    /// 返回**它本来在不在显示**：没显示就别恢复（以前这里返回「文本」当令牌，空串恢复时
    /// 会开出一扇空窗口留在屏幕顶上——截图 Pro 的识别走的就是这条路，用户报过）。
    /// 同步等待 UI 线程完成隐藏，避免截到半透明淡出。
    /// </summary>
    public static bool HideAutomationForCapture()
    {
        var app = Application.Current;
        if (app == null || !_automation) return false;

        bool wasShowing = false;
        void HideNow()
        {
            if (!_automation) return;
            wasShowing = true;
            _automation = false;
            _automationNote = null;
            _automationTimer?.Stop();
            StopClickThroughPolling();
            HideIndicator();
        }

        if (app.Dispatcher.CheckAccess()) HideNow();
        else app.Dispatcher.Invoke(HideNow);
        return wasShowing;
    }

    /// <summary>恢复此前被 <see cref="HideAutomationForCapture"/> 收起的自动化指示器（按注册表重画）。</summary>
    public static void RestoreAutomation(bool wasShowing)
    {
        if (wasShowing) ShowAutomation();
    }

    /// <summary>
    /// 截图 / 识别期间的「收起自动化指示器」作用域：<c>using var scope = SuppressForCapture();</c>
    /// 一次搞定收起与恢复，别在调用点各写一遍 <c>try / finally</c>。
    /// </summary>
    public static CaptureSuppression SuppressForCapture() => new(HideAutomationForCapture());

    /// <summary><see cref="SuppressForCapture"/> 的作用域对象，<c>Dispose</c> 时把指示器恢复回去。</summary>
    public sealed class CaptureSuppression : IDisposable
    {
        private bool _wasShowing;

        internal CaptureSuppression(bool wasShowing) => _wasShowing = wasShowing;

        /// <summary>收起前它到底有没有显示（要等桌面重绘的调用点看这个）。</summary>
        public bool WasShowing => _wasShowing;

        public void Dispose()
        {
            bool restore = _wasShowing;
            _wasShowing = false;
            RestoreAutomation(restore);
        }
    }

    /// <summary>隐藏指示器（录制 / 倒计时结束，或自动化收起）。</summary>
    public static void HideIndicator()
    {
        _countdownText = null;
        StopWindowAndTimers();
    }

    /// <summary>设置关掉时整条窗口收起：清掉自动化态并停掉所有定时器，保留倒计时文本供重开时恢复。</summary>
    private static void HideAll()
    {
        _automation = false;
        _automationNote = null;
        StopWindowAndTimers();
    }

    private static void StopWindowAndTimers()
    {
        _automationTimer?.Stop();
        _timer?.Stop();
        StopClickThroughPolling();
        try { _window?.Hide(); } catch { /* 静默 */ }
    }

    // ============ 自动化栈 ============

    /// <summary>一行：runId + 显示文本（绑定用，属性必须是 public）。</summary>
    public sealed class RunRow : INotifyPropertyChanged
    {
        public required string RunId { get; init; }

        private string _text = "";
        public string Text
        {
            get => _text;
            set
            {
                if (_text == value) return;
                _text = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Text)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private void RenderAutomation()
    {
        // 运行中把设置关掉：立即收起（外层配置热更新也会调 ApplySetting，这里兜底）。
        if (!AllowsIndicator(AppState.ShowRunIndicator))
        {
            HideAll();
            return;
        }

        IReadOnlyList<ActionRunSession> runs = RunningActions.Snapshot();

        // 运行都结束了：别留一扇空窗口（也兜住「恢复时已经没得显示」的情况）。
        if (runs.Count == 0)
        {
            HideAutomation();
            return;
        }

        // 按 RunId 原地更新已有行（与「运行中的动作」窗口同口径）：每 500ms 重设 ItemsSource
        // 会销毁并重建数据模板，指针下的 ✕ 按钮被换掉 → 悬停闪烁、按下与抬起落在两个按钮上点不动。
        var existing = _rows.ToDictionary(row => row.RunId, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int index = 0;
        foreach (ActionRunSession session in runs.Take(MaxRows))
        {
            bool stopping = session.StopRequested || session.Cts.IsCancellationRequested;
            string state = stopping
                ? " · 正在停止"
                : session.WaitingForUser
                    ? " · 等待操作"
                    : session.Step > 0 ? $" · 已执行 {session.Step} 步" : "";
            string text = session.Label + state;
            seen.Add(session.RunId);

            if (existing.TryGetValue(session.RunId, out RunRow? row))
            {
                row.Text = text;
                int old = _rows.IndexOf(row);
                if (old != index && old >= 0) _rows.Move(old, index);
            }
            else
            {
                _rows.Insert(index, new RunRow { RunId = session.RunId, Text = text });
            }
            index++;
        }

        for (int i = _rows.Count - 1; i >= 0; i--)
        {
            if (!seen.Contains(_rows[i].RunId)) _rows.RemoveAt(i);
        }

        int more = runs.Count - Math.Min(runs.Count, MaxRows);
        Visibility moreVisibility = more > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (MorePanel.Visibility != moreVisibility) MorePanel.Visibility = moreVisibility;
        string moreText = more > 0 ? $"还有 {more} 个" : "";
        if (MoreText.Text != moreText) MoreText.Text = moreText;

        string foot = string.IsNullOrWhiteSpace(_automationNote)
            ? $"按 {MacroSettings.PlaybackStopHotkeyDisplay} 停止"
            : _automationNote!;
        if (AutomationFoot.Text != foot) AutomationFoot.Text = foot;

        PollClickThrough();
    }

    /// <summary>所有运行都在等用户操作（窗口 / 参数框）：没有需要展示的自动化进度。</summary>
    private static bool AllWaitingForUser()
    {
        IReadOnlyList<ActionRunSession> runs = RunningActions.Snapshot();
        return runs.Count > 0 && runs.All(run => run.WaitingForUser);
    }

    private void StopRun_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: RunRow row }) return;
        if (string.IsNullOrEmpty(row.RunId)) return;
        RunningActions.Cancel(row.RunId);
        RenderAutomation();
    }

    private void OpenList_Click(object sender, RoutedEventArgs e)
    {
        // 运行列表窗口与注册表在同一个进程（提权进程）：直接开。
        RunningActionsWindow.Toggle();
    }

    private void Recenter()
    {
        if (!IsVisible) return;
        UpdateLayout();
        Rect wa = PrimaryWorkAreaDip();
        Left = wa.Left + (wa.Width - ActualWidth) / 2;
        Top = wa.Top + 12;
    }

    /// <summary>主显示器实时工作区（DIP）；读不到用安全矩形，不读 <c>SystemParameters.WorkArea</c>。</summary>
    private static Rect PrimaryWorkAreaDip() =>
        Screens.Primary()?.WorkAreaDip ?? new Rect(0, 0, 1920, 1040);

    // ============ 基础设施 ============

    private static RecordingIndicatorWindow EnsureWindow()
    {
        if (_window == null)
        {
            _window = new RecordingIndicatorWindow();
            _window.Closed += (_, _) => _window = null;
        }
        return _window;
    }

    private static DispatcherTimer CreateTimer()
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        t.Tick += (_, _) => _window?.UpdateRecordingText();
        return t;
    }

    private static DispatcherTimer CreateAutomationTimer()
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        t.Tick += (_, _) =>
        {
            if (!_automation) { t.Stop(); return; }

            // 运行都结束了（哪怕收尾时漏了一次隐藏）：自己收起来，别在屏幕顶上留一扇空窗口。
            if (RunningActions.Count == 0) { HideAutomation(); return; }
            _window?.RenderAutomation();
        };
        return t;
    }

    private static DispatcherTimer CreateClickPollTimer()
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ClickThroughPollMs) };
        t.Tick += (_, _) =>
        {
            if (!_automation || _window is not { IsVisible: true }) { t.Stop(); return; }
            _window.PollClickThrough();
        };
        return t;
    }

    private static void StartClickThroughPolling()
    {
        var t = _clickPollTimer ??= CreateClickPollTimer();
        if (!t.IsEnabled) t.Start();
    }

    private static void StopClickThroughPolling() => _clickPollTimer?.Stop();

    private void UpdateRecordingText()
    {
        int totalSeconds = MacroRecorder.ElapsedMs / 1000;
        // 录制中热键一定是可用的（停止不受编辑器会话限制），直接提示热键。
        IndicatorText.Text =
            $"录制中 {totalSeconds / 60:00}:{totalSeconds % 60:00} · {MacroRecorder.EventCount} 事件 · {MacroSettings.RecordHotkeyDisplay} 停止";
    }

    private void ShowPill()
    {
        // 先离屏显示让 SizeToContent 量出真实尺寸，再定位到屏幕顶部居中，避免闪现错位。
        Left = -10000;
        Top = -10000;
        Show();
        UpdateLayout();

        Rect wa = PrimaryWorkAreaDip();
        Left = wa.Left + (wa.Width - ActualWidth) / 2;
        Top = wa.Top + 12;
    }

    /// <summary>运行提示窗的总开关（录制 / 倒计时 / 自动化 / 宏回放共用）；纯判定，自测也用它。</summary>
    internal static bool AllowsIndicator(bool showRunIndicator) => showRunIndicator;

    /// <summary>设置热更新 / 重开时该恢复哪个显示状态（纯判定，自测直接断言）。</summary>
    internal enum IndicatorRestore
    {
        Hidden,
        Recording,
        Countdown,
        Automation,
        Keep,
    }

    internal static IndicatorRestore DecideRestore(
        bool showRunIndicator,
        bool recording,
        bool countdownActive,
        bool automationShowing,
        int runningCount,
        bool allWaitingForUser)
    {
        if (!AllowsIndicator(showRunIndicator)) return IndicatorRestore.Hidden;
        if (recording) return IndicatorRestore.Recording;
        if (countdownActive) return IndicatorRestore.Countdown;
        if (automationShowing) return IndicatorRestore.Keep;
        if (runningCount > 0 && !allWaitingForUser) return IndicatorRestore.Automation;
        return IndicatorRestore.Hidden;
    }

    /// <summary>
    /// 配置热更新后立即套用「显示顶部运行提示」：关掉时收起并停定时器；打开时按当前录制 / 倒计时 /
    /// 运行状态恢复，不重开一个空窗口。执行器由 <c>ConfigStore.ApplyRuntime</c> 调用。
    /// </summary>
    internal static void ApplySetting()
    {
        var app = Application.Current;
        if (app == null) return;
        if (!app.Dispatcher.CheckAccess())
        {
            app.Dispatcher.BeginInvoke(new Action(ApplySetting));
            return;
        }

        bool running = RunningActions.Count > 0;
        IndicatorRestore plan = DecideRestore(
            AppState.ShowRunIndicator,
            MacroRecorder.IsRecording,
            _countdownText != null,
            _automation && _window?.IsVisible == true,
            RunningActions.Count,
            running && AllWaitingForUser());
        switch (plan)
        {
            case IndicatorRestore.Recording:
                ShowIndicator();
                break;
            case IndicatorRestore.Countdown:
                ShowCountdown(_countdownText!);
                break;
            case IndicatorRestore.Automation:
                ShowAutomation();
                break;
            case IndicatorRestore.Keep:
                break;
            default:
                HideAll();
                break;
        }
    }

    /// <summary>
    /// 运行 / 回放期间的窗口要不要鼠标穿透：录制 / 倒计时恒穿透；自动化态默认穿透，
    /// 只有指针停在可点按钮上（且不在宏回放中）时才临时可点。纯判定，自测也用它。
    /// </summary>
    internal static bool WantsClickThrough(bool automation, bool pointerOnButton, bool macroPlaying) =>
        !(automation && pointerOnButton && !macroPlaying);

    /// <summary>轮询指针是否停在 ✕ / 全部… 按钮上；状态变了才改扩展样式。</summary>
    private void PollClickThrough()
    {
        if (!IsVisible) return;
        bool onButton = _automation && !MacroPlayer.IsPlaying && PointerOnButton();
        if (onButton == _pointerOnButton) return;
        _pointerOnButton = onButton;
        SyncClickThrough();
    }

    /// <summary>指针（物理像素）是否真的落在窗口里的交互按钮上（胶囊底色 / 文字不算）。</summary>
    private bool PointerOnButton()
    {
        if (!IsVisible || ActualWidth <= 0 || ActualHeight <= 0) return false;
        if (!Win32.GetCursorPos(out var cursor)) return false;

        Point origin = PointToScreen(new Point(0, 0));
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        if (dpi.DpiScaleX <= 0 || dpi.DpiScaleY <= 0) return false;
        var local = new Point((cursor.X - origin.X) / dpi.DpiScaleX, (cursor.Y - origin.Y) / dpi.DpiScaleY);
        if (local.X < 0 || local.Y < 0 || local.X > ActualWidth || local.Y > ActualHeight) return false;

        DependencyObject? hit = InputHitTest(local) as DependencyObject;
        while (hit != null)
        {
            if (hit is ButtonBase) return true;
            hit = hit is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(hit)
                : LogicalTreeHelper.GetParent(hit);
        }
        return false;
    }

    /// <summary>
    /// 运行 / 回放态对鼠标命中透明（<c>WS_EX_TRANSPARENT | WS_EX_LAYERED</c>）：点击穿透到下层窗口；
    /// 指针停在可点按钮上时临时摘掉穿透让 ✕ / 全部… 能用，宏回放期间整窗强制穿透。
    /// <c>WS_EX_NOACTIVATE</c> 一直保留（点按钮不抢焦点）。
    /// </summary>
    private void SyncClickThrough()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        long ex = Win32.GetWindowLongPtr(hwnd, Win32.GwlExstyle).ToInt64();
        long next = WantsClickThrough(_automation, _pointerOnButton, MacroPlayer.IsPlaying)
            ? ex | Win32.WsExTransparent
            : ex & ~Win32.WsExTransparent;
        next |= Win32.WsExLayered | Win32.WsExNoactivate | Win32.WsExToolwindow;

        if (next != ex) Win32.SetWindowLongPtr(hwnd, Win32.GwlExstyle, new IntPtr(next));
    }
}
