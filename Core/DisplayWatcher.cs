using System;
using System.Windows.Threading;
using Microsoft.Win32;

namespace LTools.Core;

/// <summary>
/// 显示环境变化广播（DPI 变化、分辨率 / 显示器布局 / 任务栏工作区变化）：
/// 在 UI 线程防抖后统一通知窗口重算几何。
/// </summary>
/// <remarks>
/// <para>
/// 每个进程在 <c>OnStartup</c> 调一次 <see cref="Start"/>，退出时 <see cref="Stop"/>。
/// <see cref="Microsoft.Win32.SystemEvents"/> 的回调在系统线程上，必须投回 UI 线程再防抖；
/// 订阅者只负责按实时 <see cref="Native.Screens"/> 重算，不保存屏幕矩形。
/// </para>
/// <para>
/// 隐藏窗口可能收不到 <c>WM_DPICHANGED</c>，所以本广播只作为“已显示窗口立即重算”的加速；
/// 面板 / 提示等每次显示前仍会强制重新定位。
/// </para>
/// </remarks>
internal static class DisplayWatcher
{
    private const int DebounceMs = 120;

    private static bool _started;
    private static Dispatcher? _dispatcher;
    private static DispatcherTimer? _timer;

    /// <summary>显示设置 / 工作区变化（已在 UI 线程防抖合并）。</summary>
    public static event Action? Changed;

    /// <summary>启动订阅；重复调用无副作用。</summary>
    public static void Start(Dispatcher dispatcher)
    {
        if (_started) return;
        _started = true;
        _dispatcher = dispatcher;

        try
        {
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        }
        catch (Exception ex)
        {
            AppLog.Warn("DisplayWatcher", "订阅显示设置变化失败，定位仍按实时查询重算：" + ex.Message);
        }
    }

    /// <summary>退出时反订阅，避免系统事件持有静态委托。</summary>
    public static void Stop()
    {
        if (!_started) return;
        _started = false;
        try
        {
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        }
        catch { /* 进程退出阶段系统已卸载 */ }

        _timer?.Stop();
        _timer = null;
        _dispatcher = null;
    }

    /// <summary>请求一次防抖后的 UI 线程通知（窗口收到 DpiChanged 时也可调用）。</summary>
    public static void Notify() => Post();

    private static void OnDisplaySettingsChanged(object? sender, EventArgs e) => Post();

    private static void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.Desktop
            or UserPreferenceCategory.General
            or UserPreferenceCategory.VisualStyle
            or UserPreferenceCategory.Color)
        {
            Post();
        }
    }

    private static void Post()
    {
        Dispatcher? dispatcher = _dispatcher;
        if (dispatcher == null) return;

        try
        {
            if (dispatcher.CheckAccess()) Schedule();
            else dispatcher.BeginInvoke(new Action(Schedule));
        }
        catch { /* 退出中调度器已关闭 */ }
    }

    private static void Schedule()
    {
        if (_dispatcher == null) return;
        if (_timer == null)
        {
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(DebounceMs) };
            _timer.Tick += (_, _) => Raise();
        }

        _timer.Stop();
        _timer.Start();
    }

    private static void Raise()
    {
        _timer?.Stop();
        Action? handlers = Changed;
        if (handlers == null) return;

        foreach (Delegate handler in handlers.GetInvocationList())
        {
            try { ((Action)handler)(); }
            catch (Exception ex) { AppLog.Warn("DisplayWatcher", "显示变化重算失败：" + ex.Message); }
        }
    }
}
