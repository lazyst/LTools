using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using LTools.Core;
using LTools.Native;

namespace LTools.Views;

/// <summary>窗口在统一尺寸方案里的类别。每个窗口在 XAML 里声明一次，策略集中在这里。</summary>
public enum WindowSizeMode
{
    /// <summary>没显式声明时按窗口特征推断（过渡期兜底，新窗口应显式写）。</summary>
    Auto,

    /// <summary>
    /// <c>SizeToContent</c> 对话框：按工作区限高 / 限宽 + 把窗口夹回工作区。
    /// 内容区必须走共用 <c>DialogShell</c> 的「标题栏 / 滚动内容 / 常驻按钮栏」三行结构。
    /// </summary>
    Dialog,

    /// <summary>固定尺寸主窗口：非最大化时按工作区夹尺寸与位置；<b>不设 MaxHeight</b>（否则再也最大化不到全屏）。</summary>
    Main,

    /// <summary>全屏遮罩 / 悬浮 / Toast / 鼠标提示：故意占满屏或手动定位，完全不干预。</summary>
    Overlay,
}

/// <summary>
/// 全项目统一的窗口尺寸 / 位置约束（取代旧 <c>DialogSizing</c> 的「Loaded 设一次 MaxHeight」）。
/// </summary>
/// <remarks>
/// <para>
/// 旧机制只限高、**不限位置**：<c>SizeToContent=Height</c> 的对话框在内容动态变高时，
/// WPF 保持 <see cref="Window.Top"/> 不变向下扩展，底部跑出工作区被任务栏挡住，
/// 常驻的「确定 / 取消」按钮栏也跟着看不见。这里在 <c>Loaded / SizeChanged / LocationChanged /
/// StateChanged</c> 每次都按**所在显示器工作区**重新算尺寸与位置。
/// </para>
/// <para>
/// 位置有<b>两种夹法</b>：<b>整块</b>（打开、Dialog 内容变高）与<b>宽松</b>（用户拖动、Main 改尺寸 /
/// 状态切换）——宽松只要求「至少留 <see cref="KeepVisible"/> DIP 在工作区里 + 标题栏不出工作区顶边」，
/// 允许窗口停在屏幕外一部分（桌面工具经常要贴着别的窗口摆）。两种都保住「按钮栏不会被顶到任务栏下面」，
/// 因为 Dialog 的内容增长永远走整块那支。
/// </para>
/// <para>
/// <see cref="Mode"/> 用附加属性声明：<c>Dialog</c> 设 MaxHeight/MaxWidth（持久硬约束，
/// <c>SizeToContent</c> 重算时会被夹住，内容区 <c>*</c> 行随之压缩、ScrollViewer 才会出现）；
/// <c>Main</c> 只夹 Width/Height 与位置、不设上限（保住最大化）；<c>Overlay</c> 直接跳过。
/// 没声明的按 <c>AllowsTransparency / Topmost / Manual / SizeToContent</c> 推断。
/// </para>
/// <para>
/// 工作区：每窗口所在显示器用 <see cref="Screens"/> 实时查询（<c>GetWindowRect → MonitorFromPoint →
/// GetMonitorInfo + GetDpiForMonitor</c>），用**该显示器自己的有效 DPI** 换成 DIP；不读
/// <c>SystemParameters.WorkArea</c>、不读窗口旧 <c>GetDpiForWindow</c>。窗口 <c>DpiChanged</c> 与
/// <see cref="DisplayWatcher"/> 广播都会触发重算；隐藏窗口再次显示前也会重新夹取。
/// </para>
/// </remarks>
public static class WindowSizing
{
    /// <summary>四周留白，别顶到工作区 / 任务栏边缘。</summary>
    private const double Margin = 24;

    /// <summary>
    /// 拖动时窗口至少留在工作区里的可见量（DIP）。允许把窗口拖到屏幕外一半，
    /// 但不能整个推出去——总有一块能点回来。
    /// </summary>
    private const double KeepVisible = 80;

    /// <summary>
    /// <c>Main</c> 窗口首次显示时的默认尺寸 = 工作区 × 此比例（0.75 ≈ 屏的 3/4）。
    /// 用户觉得设置 / 动作编辑器等写死的 980×620 偏小、内容显示不全，改按屏幕比例给默认值。
    /// </summary>
    private const double MainFillRatio = 0.75;

    /// <summary>夹取过程会改 Top/Left/Width/Height，触发 SizeChanged/LocationChanged，需防重入。</summary>
    private static bool _busy;

    /// <summary>类处理器与显示变化订阅只挂一次。</summary>
    private static bool _attached;

    public static readonly DependencyProperty ModeProperty = DependencyProperty.RegisterAttached(
        "Mode", typeof(WindowSizeMode), typeof(WindowSizing),
        new PropertyMetadata(WindowSizeMode.Auto));

    public static WindowSizeMode GetMode(Window window) => (WindowSizeMode)window.GetValue(ModeProperty);
    public static void SetMode(Window window, WindowSizeMode value) => window.SetValue(ModeProperty, value);

    /// <summary>实例级标记：默认尺寸只在窗口首次显示时给一次，之后用户拖大拖小都不再被重置。</summary>
    private static readonly DependencyProperty SizeAppliedProperty = DependencyProperty.RegisterAttached(
        "SizeApplied", typeof(bool), typeof(WindowSizing), new PropertyMetadata(false));

    private static bool GetSizeApplied(Window w) => (bool)w.GetValue(SizeAppliedProperty);
    private static void SetSizeApplied(Window w, bool v) => w.SetValue(SizeAppliedProperty, v);

    /// <summary>
    /// <c>Main</c> 窗口在正常态的几何（宽 / 高 / 左 / 上）。状态切换（最大化 → 还原）后据此原样恢复，
    /// 让 <see cref="Clamp"/> 对「状态切换」幂等——修「最大化再还原一次尺寸位置就变一次、两轮才稳定」。
    /// </summary>
    private static readonly DependencyProperty NormalBoundsProperty = DependencyProperty.RegisterAttached(
        "NormalBounds", typeof(Rect?), typeof(WindowSizing), new PropertyMetadata(null));

    private static Rect? GetNormalBounds(Window w) => (Rect?)w.GetValue(NormalBoundsProperty);
    private static void SetNormalBounds(Window w, Rect? r) => w.SetValue(NormalBoundsProperty, r);

    /// <summary>上一次是否处于最大化 / 最小化（用来识别「刚恢复正常态」）。</summary>
    private static readonly DependencyProperty WasNonNormalProperty = DependencyProperty.RegisterAttached(
        "WasNonNormal", typeof(bool), typeof(WindowSizing), new PropertyMetadata(false));

    private static bool GetWasNonNormal(Window w) => (bool)w.GetValue(WasNonNormalProperty);
    private static void SetWasNonNormal(Window w, bool v) => w.SetValue(WasNonNormalProperty, v);

    /// <summary>已挂过 LocationChanged / StateChanged，避免复用窗口每次 Loaded 重复订阅。</summary>
    private static readonly DependencyProperty HandlersAttachedProperty = DependencyProperty.RegisterAttached(
        "HandlersAttached", typeof(bool), typeof(WindowSizing), new PropertyMetadata(false));

    private static bool GetHandlersAttached(Window w) => (bool)w.GetValue(HandlersAttachedProperty);
    private static void SetHandlersAttached(Window w, bool v) => w.SetValue(HandlersAttachedProperty, v);

    /// <summary>把 NaN / 无穷（未设置的尺寸）归一成 0。</summary>
    private static double Num(double v) => double.IsNaN(v) || double.IsInfinity(v) ? 0 : v;

    /// <summary>
    /// 几何正在被状态切换改写（最大化 / 最小化 / 还原的那一拍）：此时的 <c>Left</c> / <c>Top</c> /
    /// <c>Width</c> / <c>Height</c> 都不是真值，既不能拿来夹取，也不能记成「正常态基准」。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 两种来源：① WPF 的最小化 / 最大化在 <c>StateChanged</c> 之前就把几何改写成「只剩标题栏」
    /// 的小尺寸（实测 1400×768 → 159×27），由 <see cref="WasNonNormal"/> 记着；
    /// ② 任务栏收起走的是 Win32 <c>ShowWindow(SW_MINIMIZE)</c>，它先把窗口挪到
    /// <c>(-32000, -32000)</c> 的哨兵坐标再发 <c>LocationChanged</c>，此刻
    /// <see cref="Window.WindowState"/> **还是 <c>Normal</c>**、<c>StateChanged</c> 还没来，
    /// 只有 Win32 的 <c>IsIconic</c> 已经是 true（实测）。
    /// </para>
    /// <para>
    /// **别看 <c>WindowState</c> 就以为挡得住**（它滞后一整拍）；也**别写死 -32000 这类阈值**——
    /// <c>Left</c> 是 DIP，同一个物理坐标在不同缩放下数值不同（100% 是 -32000、125% 是 -25600），
    /// 写死必然在某台机器上漏掉。
    /// </para>
    /// </remarks>
    private static bool InStateTransition(Window window)
    {
        if (GetWasNonNormal(window)) return true;
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        return hwnd != IntPtr.Zero && Win32.IsIconic(hwnd);
    }

    /// <summary>在 <c>App.OnStartup</c> 里调用一次，之后新建的窗口自动生效。</summary>
    public static void Attach()
    {
        if (_attached) return;
        _attached = true;

        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler(OnLoaded));
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.SizeChangedEvent,
            new RoutedEventHandler(OnSizeChanged));
        DisplayWatcher.Changed += OnDisplayChanged;
    }

    private static void OnDisplayChanged()
    {
        var app = Application.Current;
        if (app == null) return;

        foreach (Window window in app.Windows)
        {
            try
            {
                if (!window.IsVisible) continue;
                Apply(window, moving: Resolve(window) == WindowSizeMode.Main);
            }
            catch { /* 关闭中 / 已销毁的窗口 */ }
        }
    }

    /// <summary>
    /// 没有可用宿主窗口时：<see cref="WindowStartupLocation.CenterOwner"/> 会被 WPF 当手动定位摆到左上角
    /// （用户报过「面板右键删除动作，确认框出现在左上方」），改成屏幕居中并作为普通窗口给任务栏按钮。
    /// 有可见宿主时什么都不做（归 <see cref="WindowDialogs.ShowDialog"/> 统一设置归属）。
    /// </summary>
    public static void CenterWhenNoOwner(Window window, Window? owner)
    {
        if (owner is { IsLoaded: true, IsVisible: true } && owner.WindowState != WindowState.Minimized) return;
        window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        window.ShowInTaskbar = true;
    }

    private static void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Window window) return;
        // 拖动归拖动：允许一部分出界（见 Apply 的 moving）。打开时仍整块夹进工作区。
        // 隐藏 / 复用窗口可能再次触发 Loaded：事件只挂一次，否则会累积。
        if (!GetHandlersAttached(window))
        {
            SetHandlersAttached(window, true);
            window.LocationChanged += (_, _) => Apply(window, moving: true);
            window.StateChanged += (_, _) => OnStateChanged(window);
            window.DpiChanged += (_, _) =>
            {
                if (window.IsVisible) Apply(window, moving: Resolve(window) == WindowSizeMode.Main);
            };
            window.IsVisibleChanged += (_, _) =>
            {
                if (window.IsVisible) Apply(window, moving: Resolve(window) == WindowSizeMode.Main);
            };
        }
        CenterIfOwnerMissing(window);
        Clamp(window);
    }

    /// <summary>
    /// <see cref="WindowStartupLocation.CenterOwner"/> 但没有 <c>Owner</c> 时，WPF 把它当成手动定位、
    /// 窗口落到屏幕左上角（用户报过「面板右键删除动作，确认框出现在左上方」）。
    /// 这里是**全局兜底**：新窗口只要漏写 <c>WindowSizing.CenterWhenNoOwner</c> 也不会落错地方，
    /// 顺便把「没有宿主的对话框要给任务栏按钮」也补上。只对「CenterOwner + 没有宿主」生效，
    /// 别的窗口（工具层遮罩 / Toast / 代码算位置的浮窗）一律不碰。
    /// </summary>
    private static void CenterIfOwnerMissing(Window window)
    {
        if (window.WindowStartupLocation != WindowStartupLocation.CenterOwner) return;
        if (window.Owner != null || window.WindowState != WindowState.Normal) return;

        // 没有宿主的对话框是普通窗口：任务栏要有按钮（能切走再切回）。
        if (!window.ShowInTaskbar) window.ShowInTaskbar = true;

        Rect work = WorkArea(window);
        double w = window.ActualWidth > 0 ? window.ActualWidth : window.Width;
        double h = window.ActualHeight > 0 ? window.ActualHeight : window.Height;
        if (double.IsNaN(w) || double.IsNaN(h) || w <= 0 || h <= 0) return;

        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = work.Left + (work.Width - w) / 2;
        window.Top = work.Top + (work.Height - h) / 2;
    }

    private static void OnSizeChanged(object sender, RoutedEventArgs e)
    {
        if (sender is not Window window) return;
        // Main：尺寸变化只来自用户（窗体内部用 ScrollViewer 吸收），宽松夹取——把窗口拖到边上再改大小
        // 不该被弹回屏幕中间。Dialog：Height 由 SizeToContent 跟着内容走，必须整块夹回工作区，
        // 否则「切到某类参数后窗口变高、确定 / 取消被顶到任务栏下面」（这个 bug 就是这么修的）。
        Apply(window, moving: Resolve(window) == WindowSizeMode.Main);
    }

    /// <summary>
    /// 状态切换（最大化 / 最小化 ↔ 正常）时 WPF 会改写窗口几何，而 <see cref="Clamp"/> 若在还原那一拍
    /// 用滞后的 <c>ActualWidth/ActualHeight</c> 再夹一次，就会把尺寸 / 位置改掉——表现为
    /// 「最大化再还原一次，窗口尺寸和位置就变一次，要两轮才稳定」。
    /// 这里在进入非 Normal 态前记下正常态几何，回到 Normal 时先原样恢复，再走夹取，使状态切换对几何幂等；
    /// 用户手动拖过的大 / 小也照样保留（记的就是最大化前的实际值，不是首次默认值）。
    /// </summary>
    private static void OnStateChanged(Window window)
    {
        WindowSizeMode mode = Resolve(window);
        if (mode != WindowSizeMode.Main) { Clamp(window); return; }

        if (window.WindowState != WindowState.Normal)
        {
            // 基准由最后一次正常态 Clamp 记录（见下），这里不读几何：状态切换那一拍的
            // Width/Height/Left/Top 可能已被改写成全屏值，读进来会把基准本身弄坏。
            SetWasNonNormal(window, true);
            return;                         // 最大化 / 最小化期间不夹取
        }
        if (GetWasNonNormal(window))
        {
            SetWasNonNormal(window, false);
            RestoreNormalBounds(window);    // 还原那一拍先把几何拉回正常态基准
        }
        // 宽松夹取：用户把窗口停在屏幕外一半再最大化 → 还原，几何要原样回来，不能被拽回屏幕内。
        // 尺寸仍受工作区上限约束（只是位置那一支宽松），所以「还原后按钮栏被顶出屏幕」不会发生。
        Apply(window, moving: true);
    }

    /// <summary>记下当前正常态几何（只在 <see cref="Clamp"/> 的正常态末尾调用）。</summary>
    private static void SaveNormalBounds(Window window)
    {
        double w = Num(window.Width), h = Num(window.Height);
        double l = window.Left, t = window.Top;
        if (w <= 0 || h <= 0 || double.IsNaN(l) || double.IsNaN(t)) return;

        // 正常态不可能比窗口的最小尺寸还小。最小化那一拍 WPF 会把 Width/Height 改写成
        // 「只剩标题栏」的小尺寸（实测 1400×768 → 159×27），小于 Min 的一定是过渡期的临时值，
        // 别拿它污染还原基准（否则最小化 → 还原一次，窗口就小一圈）。
        if (w + 0.5 < Num(window.MinWidth) || h + 0.5 < Num(window.MinHeight)) return;

        SetNormalBounds(window, new Rect(l, t, w, h));
    }

    /// <summary>把几何原样恢复成 <see cref="SaveNormalBounds"/> 记下的正常态值（_busy 挡住联动事件）。</summary>
    private static void RestoreNormalBounds(Window window)
    {
        if (GetNormalBounds(window) is not { } r) return;
        _busy = true;
        try
        {
            if (Math.Abs(Num(window.Width) - r.Width) > 0.5) window.Width = r.Width;
            if (Math.Abs(Num(window.Height) - r.Height) > 0.5) window.Height = r.Height;
            if (Math.Abs(window.Left - r.Left) > 0.5) window.Left = r.Left;
            if (Math.Abs(window.Top - r.Top) > 0.5) window.Top = r.Top;
        }
        finally { _busy = false; }
    }

    /// <summary>
    /// 按窗口所在显示器工作区夹取尺寸与位置。动态内容变高 / 切显示器 / 改缩放后会自动重算，
    /// 也可由调用方主动调一次（如切换触发方式、展开 Expander）。
    /// </summary>
    /// <remarks>
    /// 这是「整块」那支：尺寸与位置一起夹进工作区（含 24 DIP 留白），常驻按钮栏不会被内容变高顶到
    /// 任务栏下面。**拖动不走它**——拖动走 <see cref="Apply"/> 的宽松那支（<c>moving</c>），
    /// 允许窗口停在屏幕外一部分，否则屏幕上像有一堵看不见的墙。
    /// </remarks>
    public static void Clamp(Window window) => Apply(window, moving: false);

    /// <summary>窗口所在显示器工作区（DIP）；贴图的「局部显示」按它决定取景框能有多大。</summary>
    internal static Rect WorkAreaOf(Window window) => WorkArea(window);

    /// <param name="moving">true = 用户拖动 / Main 改尺寸 / 状态切换还原：只保「至少有一块留在工作区」，
    /// 不把位置整块夹回；false = 打开窗口 / Dialog 内容变高：整块夹进工作区。</param>
    private static void Apply(Window window, bool moving)
    {
        if (_busy) return;
        WindowSizeMode mode = Resolve(window);
        if (mode == WindowSizeMode.Overlay) return;
        if (window.WindowState is WindowState.Maximized or WindowState.Minimized) return;

        // 状态切换那一拍不夹取、也不记基准：那时几何被临时改成「只剩标题栏」或 -32000 哨兵坐标，
        // 且 LocationChanged 比 StateChanged 先到。照旧夹一次就会把假值当正常态几何存下来——
        // 「框选截图 / 屏幕取点之后窗口一次比一次小」与「任务栏收起再打开跑到屏幕左缘」都是这么来的。
        // 等 StateChanged 回到 Normal（那里先 RestoreNormalBounds 再 Clamp）才用真实几何。
        if (InStateTransition(window)) return;

        if (!TryWorkArea(window, out Rect work)) return;       // 拿不到显示器几何：不乱动
        if (work.Width < 240 || work.Height < 200) return;   // 极小屏，别乱动

        _busy = true;
        try
        {
            double maxW = Math.Max(240, work.Width - Margin * 2);
            double maxH = Math.Max(200, work.Height - Margin * 2);

            // Main 首次显示：按工作区比例给一个更大的默认尺寸（见 ApplyDefaultSize）。
            // 放在 Clamp 内可复用 _busy 防重入与工作区计算；SizeApplied 保证只跑一次。
            if (mode == WindowSizeMode.Main)
                ApplyDefaultSize(window, work, maxW, maxH);

            if (mode == WindowSizeMode.Dialog)
            {
                // 持久硬约束：SizeToContent 每次重算窗口高度都会被它夹住，
                // 内容区 * 行被压缩、ScrollViewer 出现、按钮栏留在可视区。
                if (double.IsNaN(window.MaxWidth) || double.IsPositiveInfinity(window.MaxWidth) || window.MaxWidth > maxW)
                    window.MaxWidth = maxW;
                if (double.IsNaN(window.MaxHeight) || double.IsPositiveInfinity(window.MaxHeight) || window.MaxHeight > maxH)
                    window.MaxHeight = maxH;
            }
            else
            {
                // Main：绝不设 MaxHeight/MaxWidth（否则最大化不到全屏、关闭按钮被挤）。
                if (window.Width > maxW) window.Width = maxW;
                if (window.Height > maxH) window.Height = maxH;
            }

            // Main 用显式 Width/Height：最大化 / 还原那一拍 ActualWidth/ActualHeight 还是全屏值，
            // 拿它算边界会把 maxTop/maxLeft 压到下限，Left/Top 被夹到工作区左上角，而 Math.Clamp
            // 不会把已在范围内的小值推回中心 → 窗口再回不来。Dialog 是 SizeToContent（Height 为 NaN），
            // 仍按内容的 Actual* 算，行为不变。
            double h, w;
            if (mode == WindowSizeMode.Main)
            {
                h = Num(window.Height) > 0 ? window.Height : window.ActualHeight;
                w = Num(window.Width) > 0 ? window.Width : window.ActualWidth;
            }
            else
            {
                h = window.ActualHeight > 0 ? window.ActualHeight : Num(window.Height);
                w = window.ActualWidth > 0 ? window.ActualWidth : Num(window.Width);
            }
            if (double.IsNaN(h) || h <= 0) h = Math.Min(400, maxH);
            if (double.IsNaN(w) || w <= 0) w = Math.Min(400, maxW);

            var (top, left) = moving
                ? ClampMovedPosition(work, w, h, window.Top, window.Left)
                : ClampPosition(work, w, h, window.Top, window.Left);
            if (Math.Abs(top - window.Top) > 0.5) window.Top = top;
            if (Math.Abs(left - window.Left) > 0.5) window.Left = left;

            // 正常态的几何就是「还原基准」：用户手动拖过的大 / 小 / 停在屏幕外一半也在这里更新，
            // 状态切换不丢（还原时走宽松夹取，不会把它拽回屏幕中间）。
            if (mode == WindowSizeMode.Main) SaveNormalBounds(window);
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>按工作区把位置夹回可视区（纯函数，便于无头冒烟直接断言滞后尺寸会把窗口夹到左上角）。</summary>
    internal static (double Top, double Left) ClampPosition(
        Rect work, double w, double h, double top, double left)
    {
        double minTop = work.Top + Margin;
        double maxTop = Math.Max(minTop, work.Bottom - h - Margin);
        double minLeft = work.Left + Margin;
        double maxLeft = Math.Max(minLeft, work.Right - w - Margin);
        return (Math.Clamp(top, minTop, maxTop), Math.Clamp(left, minLeft, maxLeft));
    }

    /// <summary>
    /// 拖动时的宽松夹取（纯函数）：允许窗口一部分在屏幕外，但至少要留 <see cref="KeepVisible"/> DIP
    /// 在工作区里，而且**标题栏不许跑到工作区顶边之上**（否则鼠标再也点不到它，只能靠任务栏去捞）。
    /// </summary>
    /// <remarks>
    /// 为什么不像 <see cref="ClampPosition"/> 那样整块夹进来：桌面工具经常要「停在边上」——
    /// 旁边留一块参考窗口、把速记推到屏幕右缘之外只露一条，都是正常用法。整块夹取会让屏幕上
    /// 像有一堵看不见的墙，拖到边缘就弹回来。内容变高那一类自动变化仍走整块夹取，所以
    /// 「确定 / 取消被顶到任务栏下面」那个老问题不会回来。
    /// </remarks>
    internal static (double Top, double Left) ClampMovedPosition(
        Rect work, double w, double h, double top, double left)
    {
        // 比 80 还小的窗口就按它自己的大小算，别算出「留 80 但窗口只有 40」的矛盾区间。
        double keepX = Math.Min(KeepVisible, Math.Max(1, w));
        double keepY = Math.Min(KeepVisible, Math.Max(1, h));

        double minTop = work.Top;
        double maxTop = Math.Max(minTop, work.Bottom - keepY);
        double minLeft = work.Left - w + keepX;
        double maxLeft = Math.Max(minLeft, work.Right - keepX);

        return (Math.Clamp(top, minTop, maxTop), Math.Clamp(left, minLeft, maxLeft));
    }

    /// <summary>
    /// <c>Main</c> 窗口首次显示时按工作区比例给一个更大的默认尺寸（用户嫌 980×620 偏小）。
    /// 只在首次生效（<see cref="SizeAppliedProperty"/>）：之后用户手动改大小 / 位置不再被重置；
    /// 「不记住」= 不落盘，每个新窗口实例按当前屏幕重新算。
    /// </summary>
    /// <remarks>
    /// <para><c>Dialog</c> / <c>Overlay</c> 不走这里；<c>WindowStartupLocation=Manual</c> 表示已有代码
    /// 显式定位（<c>TextWindowService</c> 记住的位置尺寸、悬浮 / 面板的手动定位），必须尊重、不覆盖。</para>
    /// <para>只放大不缩小：取「工作区 × 比例」与 XAML 声明值、<c>MinWidth/MinHeight</c> 的较大者，
    /// 再夹到工作区上限。改尺寸后 WPF 的 <c>CenterScreen/CenterOwner</c> 不会重新居中，这里主动对齐工作区中心。</para>
    /// </remarks>
    private static void ApplyDefaultSize(Window window, Rect work, double maxW, double maxH)
    {
        if (GetSizeApplied(window)) return;
        SetSizeApplied(window, true);
        if (window.WindowStartupLocation == WindowStartupLocation.Manual) return;

        double w = Math.Max(work.Width * MainFillRatio,
            Math.Max(Num(window.Width), Num(window.MinWidth)));
        double h = Math.Max(work.Height * MainFillRatio,
            Math.Max(Num(window.Height), Num(window.MinHeight)));
        w = Math.Min(w, maxW);
        h = Math.Min(h, maxH);
        if (w <= 0 || h <= 0) return;

        window.Width = Math.Round(w);
        window.Height = Math.Round(h);

        // CenterOwner 相对宿主窗口居中；CenterScreen 相对工作区居中。两者都夹回工作区，
        // 避免宿主贴近屏幕边缘时新尺寸越界（LocationChanged 会再触发一次 Clamp 兜底）。
        double cx, cy;
        var owner = window.WindowStartupLocation == WindowStartupLocation.CenterOwner
            ? window.Owner : null;
        if (owner != null && owner.ActualWidth > 0 && owner.ActualHeight > 0)
        {
            cx = owner.Left + owner.ActualWidth / 2;
            cy = owner.Top + owner.ActualHeight / 2;
        }
        else
        {
            cx = work.Left + work.Width / 2;
            cy = work.Top + work.Height / 2;
        }
        double left = Math.Clamp(cx - window.Width / 2, work.Left + Margin, work.Right - window.Width - Margin);
        double top = Math.Clamp(cy - window.Height / 2, work.Top + Margin, work.Bottom - window.Height - Margin);
        window.Left = left;
        window.Top = top;

        // 首帧几何也作为「正常态基准」：之后最大化 → 还原据此原样恢复（见 OnStateChanged）。
        SetNormalBounds(window, new Rect(left, top, window.Width, window.Height));
    }

    private static WindowSizeMode Resolve(Window window)
    {
        WindowSizeMode mode = GetMode(window);
        if (mode != WindowSizeMode.Auto) return mode;
        if (window.AllowsTransparency || window.Topmost
            || window.WindowStartupLocation == WindowStartupLocation.Manual)
            return WindowSizeMode.Overlay;
        return window.SizeToContent != SizeToContent.Manual
            ? WindowSizeMode.Dialog : WindowSizeMode.Main;
    }

    /// <summary>窗口当前所在显示器的工作区（DIP）；拿不到返回空矩形。</summary>
    private static Rect WorkArea(Window window) =>
        TryWorkArea(window, out Rect work) ? work : Rect.Empty;

    /// <summary>
    /// 按窗口当前物理矩形中心实时查询所在显示器工作区，并用该显示器有效 DPI 换成 DIP。
    /// 不用 <c>GetDpiForWindow</c>（System DPI Aware 进程 / 隐藏窗口会给旧值），不退回 <c>SystemParameters.WorkArea</c>。
    /// </summary>
    private static bool TryWorkArea(Window window, out Rect work)
    {
        work = default;
        try
        {
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero || !Win32.GetWindowRect(hwnd, out var rect)) return false;

            ScreenGeometry? screen = Screens.At((rect.Left + rect.Right) / 2, (rect.Top + rect.Bottom) / 2);
            if (screen == null) return false;

            work = screen.WorkAreaDip;
            return work.Width > 0 && work.Height > 0;
        }
        catch (Exception ex)
        {
            AppLog.Warn("WindowSizing", "取显示器工作区失败：" + ex.Message);
            return false;
        }
    }
}
