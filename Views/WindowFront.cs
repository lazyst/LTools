using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using LTools.Native;

namespace LTools.Views;

/// <summary>
/// 把窗口真正提到最前：显示 / 唤起窗口一律走这里，别只写 <c>Show()</c> / <c>Activate()</c>。
/// </summary>
/// <remarks>
/// <para>
/// LTools 常驻托盘，第一次开窗时前台窗口往往还是别的程序（例如从面板点「设置」、面板本身
/// 不抢焦点）。Windows 的前台锁会把「抢焦点」压回去，窗口就开在**当前窗口后面**；
/// 而第一次 <c>Show()</c> 里的 <c>Topmost</c> 抖动又常落在布局阶段（窗口还没真显示），等于没做。
/// </para>
/// <para>
/// 这里分两步：先立刻 <c>Activate()</c>，再排到 <see cref="DispatcherPriority.Background"/>
/// 确认一次（那时窗口已经显示）；仍不行的借 <c>Topmost</c> 抬一次——**翻回原值**，
/// 像速记那种用户自己钉住的窗口不会被顺手取消——最后走
/// <see cref="Features.WindowAction.ActivateNoWait"/>（`SetForegroundWindow` + `AttachThreadInput`，不等待）。
/// </para>
/// </remarks>
internal static class WindowFront
{
    /// <summary>没开就 <c>Show()</c>，然后提到最前。</summary>
    public static void Show(Window window)
    {
        if (!window.IsVisible) window.Show();
        Bring(window);
    }

    /// <summary>
    /// 窗口是不是系统的前台窗口：最小化、被别的窗口盖住、切到别的程序都算「不在前台」。
    /// </summary>
    /// <remarks>只认 <see cref="Win32.GetForegroundWindow"/>：WPF 的 <c>IsActive</c> 在前台锁压着时也会报 true。</remarks>
    public static bool IsForeground(Window window)
        => window.IsVisible
           && IsForeground(new WindowInteropHelper(window).Handle, Win32.GetForegroundWindow());

    /// <summary>前台判定的纯逻辑：两个句柄相同才算；0 永远不算。</summary>
    internal static bool IsForeground(IntPtr window, IntPtr foreground)
        => window != IntPtr.Zero && window == foreground;

    /// <summary>把已经打开的窗口提到最前（最小化先还原）。</summary>
    public static void Bring(Window window)
    {
        if (!window.IsVisible) return;

        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        Nudge(window);

        // 第一次 Show 时窗口还在布局阶段：等一帧再确认（那时 HWND 已经真的可见）。
        window.Dispatcher.BeginInvoke(new Action(() => Nudge(window)), DispatcherPriority.Background);
    }

    /// <summary>
    /// 显示到最前，**但不抢焦点**（显示模式的文本编辑器 / 非阻塞提示）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 不能走 <see cref="Bring"/>：那里面会 <c>Activate()</c>，而「显示」这类窗口
    /// （<c>ShowActivated = false</c>）本来就是让用户接着在别的程序里操作，抢焦点会打断他。
    /// </para>
    /// <para>
    /// 只借 z 序：先把窗口抬进置顶带、再放回非置顶层——`HWND_NOTOPMOST` 会把它放在
    /// **所有普通窗口之上**，于是进程第一次开窗（不是前台进程、前台锁压着）也不会被
    /// 当前前台窗口盖住。全程 <c>SWP_NOACTIVATE</c>，焦点仍在原来的程序上。
    /// </para>
    /// </remarks>
    public static void ShowNoActivate(Window window)
    {
        if (!window.IsVisible) window.Show();
        RaiseNoActivate(window);

        // 第一次 Show 时窗口还在布局阶段：等一帧再确认（那时 HWND 已经真的可见）。
        window.Dispatcher.BeginInvoke(new Action(() => RaiseNoActivate(window)), DispatcherPriority.Background);
    }

    /// <summary>已经显示的窗口：不抢焦点地提到最前（复用同一个 key 的文本编辑器时用）。</summary>
    public static void RaiseNoActivate(Window window)
    {
        if (!window.IsVisible) return;

        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        // 用户自己钉住的窗口已经在置顶层，别去动它。
        if (window.Topmost) return;

        Win32.SetWindowPos(hwnd, Win32.HwndTopmost, 0, 0, 0, 0,
            Win32.SwpNomove | Win32.SwpNosize | Win32.SwpNoactivate);
        Win32.SetWindowPos(hwnd, Win32.HwndNoTopmost, 0, 0, 0, 0,
            Win32.SwpNomove | Win32.SwpNosize | Win32.SwpNoactivate);
    }

    /// <summary>模态窗口（<c>ShowDialog</c>）用：窗口真正显示后再提到最前。</summary>
    /// <remarks>
    /// 模态窗口在 <c>ShowDialog()</c> 里跑自己的消息循环，调用方没法在它显示之后再补一次
    /// 「提到最前」，所以挂在 <c>Loaded</c> / <c>ContentRendered</c> 上（两者都幂等）。
    /// 同一个窗口调多次只挂一次。
    /// </remarks>
    public static void Attach(Window window)
    {
        if (GetAttached(window)) return;
        SetAttached(window, true);
        window.Loaded += (_, _) => Bring(window);
        window.ContentRendered += (_, _) => Bring(window);
    }

    private static readonly DependencyProperty AttachedProperty = DependencyProperty.RegisterAttached(
        "Attached", typeof(bool), typeof(WindowFront), new PropertyMetadata(false));

    private static bool GetAttached(Window window) => (bool)window.GetValue(AttachedProperty);
    private static void SetAttached(Window window, bool value) => window.SetValue(AttachedProperty, value);

    private static void Nudge(Window window)
    {
        if (!window.IsVisible) return;

        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        // 别用 window.IsActive 判断：窗口被前台锁压在后面时，WPF 仍会报 IsActive=True。
        // 只认系统的前台窗口。
        if (Win32.GetForegroundWindow() == hwnd) return;

        window.Activate();

        // 前台锁：借 Topmost 把窗口抬进置顶带，再翻回原值——**视觉上一定在最前**，
        // 哪怕焦点还被锁在别的程序上。
        bool pinned = window.Topmost;
        window.Topmost = true;
        window.Topmost = pinned;

        if (Win32.GetForegroundWindow() == hwnd) return;

        // 最后再试一次真·抢焦点（SetForegroundWindow + AttachThreadInput，不等待）。
        Features.WindowAction.ActivateNoWait(hwnd);
    }
}
