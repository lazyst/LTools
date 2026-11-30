using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using LTools.Features.Guide;
using LTools.Native;

namespace LTools.Views;

/// <summary>
/// 录制操作指南时屏幕顶部那条小浮条：步数 + 「结束」+「放弃」。
/// </summary>
/// <remarks>
/// <para>
/// 它和 <see cref="RecordingIndicatorWindow"/> 同属「录制状态指示」，所以留在提权进程（录制器旁边），
/// 零链路。点它的按钮不会被录成一步——录制器按矩形把它排除掉了。
/// </para>
/// <para>
/// 必须**不抢焦点**（<c>WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW</c> + <c>ShowActivated=False</c>）：
/// 用户正在操作别的程序，焦点不能被我们抢走。再加 <c>WDA_EXCLUDEFROMCAPTURE</c>，
/// 它自己就不会出现在每一步的截图里。
/// </para>
/// </remarks>
public partial class GuidePill : Window
{
    private const int WsExNoactivate = 0x08000000;
    private const int WsExToolwindow = 0x00000080;

    private static GuidePill? _window;
    private static DispatcherTimer? _timer;
    private static int _count;

    // 物理像素矩形（钩子线程只读这几个 int，别让它去碰 WPF 对象）
    private static double _scale = 1;
    private static int _left, _top, _right, _bottom;

    public GuidePill()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ApplyNativeStyles();
    }

    /// <summary>显示浮条（任意线程可调）。</summary>
    public static void ShowPill()
    {
        var app = Application.Current;
        if (app == null) return;
        if (!app.Dispatcher.CheckAccess())
        {
            app.Dispatcher.BeginInvoke(ShowPill);
            return;
        }

        var w = _window ??= new GuidePill();
        _count = 0;
        w.UpdateText();

        if (!w.IsVisible) w.Show();
        w.UpdateLayout();
        w.PlaceOnScreen();
        w.SyncBounds();

        var timer = _timer ??= CreateTimer();
        timer.Start();
    }

    /// <summary>收起浮条（任意线程可调）。</summary>
    public static void HidePill()
    {
        var app = Application.Current;
        if (app == null) return;
        if (!app.Dispatcher.CheckAccess())
        {
            app.Dispatcher.BeginInvoke(HidePill);
            return;
        }

        _timer?.Stop();
        _window?.Hide();
        _left = _top = _right = _bottom = 0;
    }

    /// <summary>更新步数（UI 线程）。</summary>
    public static void SetStepCount(int count)
    {
        _count = count;
        _window?.UpdateText();
    }

    /// <summary>这个屏幕点是不是落在浮条上（钩子线程调，只读整数）。</summary>
    public static bool ContainsPoint(int x, int y) =>
        _right > _left && x >= _left && x < _right && y >= _top && y < _bottom;

    private static DispatcherTimer CreateTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) =>
        {
            _window?.UpdateText();
            GuideRecorder.Tick();
        };
        return timer;
    }

    private void ApplyNativeStyles()
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        long ex = (long)Win32.GetWindowLongPtr(hwnd, Win32.GwlExstyle);
        Win32.SetWindowLongPtr(hwnd, Win32.GwlExstyle,
            (IntPtr)(ex | WsExNoactivate | WsExToolwindow));

        // 别把自己拍进每一步的截图；系统不支持就保持原样（不致命）。
        try { Win32.SetWindowDisplayAffinity(hwnd, Win32.WdaExcludeFromCapture); }
        catch { /* 老系统 */ }

        StayClickable.Attach(this);
    }

    /// <summary>顶部居中：放在光标所在那块显示器（和截图抓的是同一块）。</summary>
    /// <remarks>
    /// 用 <c>SetWindowPos</c> 按**物理像素**摆，不走 WPF 的 <c>Left/Top</c>：后者是 DIP，
    /// 多屏不同缩放时换算会偏，而 <see cref="SyncBounds"/> / 截图全都是物理像素。
    /// </remarks>
    private void PlaceOnScreen()
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        Win32.GetCursorPos(out var pt);
        var monitors = Screens.All();
        var monitor = monitors.FirstOrDefault(m =>
                            pt.X >= m.Left && pt.X < m.Left + m.Width &&
                            pt.Y >= m.Top && pt.Y < m.Top + m.Height)
                        ?? monitors.FirstOrDefault();
        if (monitor == null) return;

        _scale = monitor.Scale > 0 ? monitor.Scale : 1;
        int width = (int)Math.Round(ActualWidth * _scale);
        int x = monitor.Left + Math.Max(0, (monitor.Width - width) / 2);
        int y = monitor.Top + (int)Math.Round(24 * _scale);

        Win32.SetWindowPos(hwnd, Win32.HwndTopmost, x, y, 0, 0,
            Win32.SwpNosize | Win32.SwpNoactivate);
    }

    /// <summary>记下真实窗口矩形（物理像素）：钩子线程靠它判断「点的是不是浮条」。</summary>
    private void SyncBounds()
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || !Win32.GetWindowRect(hwnd, out var rect)) return;

        _left = rect.Left;
        _top = rect.Top;
        _right = rect.Right;
        _bottom = rect.Bottom;
    }

    private void UpdateText()
    {
        int seconds = GuideRecorder.ElapsedMs / 1000;
        string span = seconds >= 60
            ? string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}", seconds / 60, seconds % 60)
            : string.Format(CultureInfo.InvariantCulture, "0:{0:00}", seconds);

        PillText.Text = $"正在录制操作指南 · 已 {_count} 步 · {span}";
    }

    private void Finish_Click(object sender, RoutedEventArgs e) => GuideRecorder.Stop();

    private void Cancel_Click(object sender, RoutedEventArgs e) => GuideRecorder.Cancel();
}
