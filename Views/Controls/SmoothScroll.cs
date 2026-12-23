using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace LTools.Views.Controls;

/// <summary>
/// 全局滚轮平滑滚动：一次注册，所有 <see cref="ScrollViewer"/> 自动生效。
/// </summary>
/// <remarks>
/// <para>
/// 在冒泡之前（<c>PreviewMouseWheel</c>）接管**离鼠标最近**的那个 ScrollViewer，并标 Handled，
/// WPF 自己那一下「一格一跳」就不会发生。外层预览先到时会发现鼠标下还有内层 viewer，直接放行。
/// </para>
/// <para>
/// 动画不用 <c>DoubleAnimation</c>：每一帧按「一阶跟随」把位置拉向目标
/// （<c>pos += (target - pos) * (1 - e^(-dt/τ))</c>，τ = 60ms，约 220ms 收尾），由
/// <see cref="CompositionTarget.Rendering"/> 驱动，**一帧最多写一次偏移**。
/// 滚轮连发时只累加目标，速度是连续的（不会每次重新起一段 220ms 的缓动），
/// 也不给每一格都造一个动画对象；收尾后立刻摘掉 Rendering 钩子，空闲时零开销。
/// </para>
/// <para>
/// 不接管的：关闭的下拉框（由 <see cref="ComboBoxAssist"/> 转交给页面）、滑块、日期框，
/// 以及 <c>VirtualizingStackPanel.ScrollUnit = Item</c> 的逻辑滚动列表（分数字段对它们没意义）。
/// 展开的下拉框列表、鼠标停在滚动条上滚的列表都照常平滑（滚动条只是列表的一部分，不自己吃滚轮；
/// 拖 thumb 仍是一比一，没有动画）。
/// `ListBox` / `ListView` 的全局样式已经设成像素滚动 + 容器回收 + 一屏预取（见 <c>Themes/Modern.xaml</c>），
/// 所以长列表每帧只重排已实化的行；自己新写列表时别再改回 <c>Item</c>。
/// **判断是否像素滚动要读列表（ItemsControl）上的 <c>ScrollUnit</c>**：这个附加属性不继承，
/// 在虚拟化面板 / 滚动条上读到的永远是默认的 <c>Item</c>（照面板读会把所有列表都判成逻辑滚动，平滑直接失效）。
/// 自己用滚轮缩放的画布在窗口 / 控件上设 <c>SmoothScroll.Enabled="False"</c> 退出。
/// </para>
/// <para>
/// 跟随系统「在 Windows 中显示动画」：关闭时完全不接管。
/// </para>
/// </remarks>
internal static class SmoothScroll
{
    /// <summary>一格滚轮滚多少 DIP（≈ 3 行）。和设计稿一致。</summary>
    private const double PixelsPerNotch = 56;

    /// <summary>一阶跟随的时间常数（ms）：每帧把剩余距离吃掉约 1 - e^(-dt/τ)，约 220ms 收尾。</summary>
    private const double FollowMs = 60;

    /// <summary>离目标不到这么多像素就直接吸附，省掉几帧亚像素重排。</summary>
    private const double SnapEpsilon = 0.25;

    /// <summary>一帧里位移不到这么多像素就不写偏移（避免半像素级的无谓布局）。</summary>
    private const double ApplyEpsilon = 0.2;

    private static readonly ConditionalWeakTable<ScrollViewer, WheelState> States = new();

    private static bool _registered;

    /// <summary>应用启动时调用一次（见两个 <c>App.OnStartup</c>）。</summary>
    public static void Register()
    {
        if (_registered) return;
        _registered = true;

        EventManager.RegisterClassHandler(typeof(ScrollViewer), UIElement.PreviewMouseWheelEvent,
            new MouseWheelEventHandler(OnPreviewWheel));
    }

    /// <summary>窗口 / 自定义画布可以设 <c>False</c> 退出平滑滚动（向下继承）。</summary>
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(SmoothScroll),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.Inherits));

    public static bool GetEnabled(DependencyObject element) => (bool)element.GetValue(EnabledProperty);

    public static void SetEnabled(DependencyObject element, bool value) =>
        element.SetValue(EnabledProperty, value);

    /// <summary>
    /// 横向滚轮：设成 <c>True</c> 的 ScrollViewer（场景标签条）把普通滚轮直接映射成横向滚动，
    /// 不需要按 Shift；到最左 / 最右边界不吞事件，沿用同一条 60ms 一阶跟随动画。
    /// 其它 ScrollViewer 仍按原口径：普通滚轮纵向、Shift+滚轮横向。
    /// </summary>
    public static readonly DependencyProperty HorizontalProperty = DependencyProperty.RegisterAttached(
        "Horizontal", typeof(bool), typeof(SmoothScroll), new FrameworkPropertyMetadata(false));

    public static bool GetHorizontal(DependencyObject element) => (bool)element.GetValue(HorizontalProperty);

    public static void SetHorizontal(DependencyObject element, bool value) =>
        element.SetValue(HorizontalProperty, value);

    private sealed class WheelState
    {
        /// <summary>这一轮动画的当前位置（视觉上已经在哪）。</summary>
        public double VisualV;
        public double VisualH;

        /// <summary>累加出来的目标位置。</summary>
        public double TargetV;
        public double TargetH;

        /// <summary>最后一次真正写给 ScrollViewer 的位置，用来分辨「自己滚的」和「用户拖的」。</summary>
        public double AppliedV;
        public double AppliedH;

        public bool Active;
        public EventHandler? Tick;
        public VirtualizingPanel? Panel;
        public readonly Stopwatch Clock = new();
    }

    private static WheelState StateOf(ScrollViewer viewer) => States.GetValue(viewer, v =>
    {
        var state = new WheelState
        {
            VisualV = v.VerticalOffset,
            VisualH = v.HorizontalOffset,
            AppliedV = v.VerticalOffset,
            AppliedH = v.HorizontalOffset,
            TargetV = v.VerticalOffset,
            TargetH = v.HorizontalOffset,
        };
        v.ScrollChanged += (_, e) => OnScrollChanged(v, state, e);
        // 滚到一半控件被卸掉（切页 / 关抽屉 / 关窗）：摘钩子，别把 viewer 吊在静态事件上。
        v.Unloaded += (_, _) => StopTick(state);
        return state;
    });

    private static void StopTick(WheelState state)
    {
        if (state.Tick == null) return;
        CompositionTarget.Rendering -= state.Tick;
        state.Tick = null;
        state.Active = false;
    }

    private static void OnPreviewWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || sender is not ScrollViewer viewer) return;
        if (!_registered || !SystemParameters.ClientAreaAnimation || !GetEnabled(viewer)) return;

        DependencyObject? source = e.OriginalSource as DependencyObject;
        // 外层 viewer 的预览先到：鼠标下还有内层 viewer 就让它处理。
        if (!ReferenceEquals(NearestScrollViewer(source, viewer), viewer)) return;
        // 下拉框 / 滑块 / 滚动条 / 日期框自己要用滚轮。
        if (WheelOwnedByControl(source, viewer)) return;

        WheelState state = StateOf(viewer);
        if (!IsPixelScrolling(viewer, state)) return;

        // 场景标签条：普通滚轮直接横向（不需要 Shift）；到头不吞，交回冒泡。
        if (GetHorizontal(viewer))
        {
            if (ScrollBy(viewer, state, vertical: false, e.Delta)) e.Handled = true;
            return;
        }

        bool horizontal = (Keyboard.Modifiers & ModifierKeys.Shift) != 0
                          && viewer.ScrollableWidth > 0.5;
        if (ScrollBy(viewer, state, vertical: !horizontal, e.Delta))
        {
            e.Handled = true;
            return;
        }

        // 这个 viewer 到头了：让外层也按平滑滚。放行给原生的话外圈会「一格跳」，
        // 和里面平滑的手感割裂（内层列表滚到底、外面还整页可滚时最明显）。
        if (horizontal) return;
        for (DependencyObject? p = ParentOf(viewer); p != null; p = ParentOf(p))
        {
            if (p is ScrollViewer outer && Nudge(outer, e.Delta))
            {
                e.Handled = true;
                return;
            }
        }
    }

    /// <summary>
    /// 下拉框 / 审计表格把滚轮转交给页面时调用：没有「默认滚动」可退，直接从当前位置动。
    /// 返回 false = 不适合平滑（没注册 / 关动画 / 逻辑滚动 / 到底了），调用方按原样重发滚轮。
    /// </summary>
    internal static bool Nudge(ScrollViewer viewer, int delta)
    {
        if (!_registered || !SystemParameters.ClientAreaAnimation || !GetEnabled(viewer)) return false;

        WheelState state = StateOf(viewer);
        return IsPixelScrolling(viewer, state) && ScrollBy(viewer, state, vertical: true, delta);
    }

    /// <summary>把一格滚轮换算成滚动后的目标位置（纯函数：横向/纵向、贴边夹回、到底返回原值）。</summary>
    internal static double WheelTarget(double current, double max, int delta, int deltaPerLine)
    {
        if (max <= 0.5 || deltaPerLine <= 0) return current;
        double pixels = -delta / (double)deltaPerLine * PixelsPerNotch;
        return Math.Clamp(current + pixels, 0, max);
    }

    /// <summary>把一格滚轮累加进目标；返回 false = 这一格滚不动（已在边界）。</summary>
    private static bool ScrollBy(ScrollViewer viewer, WheelState state, bool vertical, int delta)
    {
        double max = vertical ? viewer.ScrollableHeight : viewer.ScrollableWidth;
        if (max <= 0.5) return false;

        double current = state.Active
            ? vertical ? state.TargetV : state.TargetH
            : vertical ? viewer.VerticalOffset : viewer.HorizontalOffset;
        double target = WheelTarget(current, max, delta, Math.Max(1, Mouse.MouseWheelDeltaForOneLine));
        if (Math.Abs(target - current) < 0.01) return false;

        if (!state.Active)
        {
            // 从眼下真正可见的位置起步（用户可能刚拖过滚动条 / 键盘翻过页）。
            state.VisualV = state.AppliedV = viewer.VerticalOffset;
            state.VisualH = state.AppliedH = viewer.HorizontalOffset;
            state.TargetV = state.VisualV;
            state.TargetH = state.VisualH;
        }

        if (vertical) state.TargetV = target;
        else state.TargetH = target;

        Start(viewer, state);
        return true;
    }

    private static void Start(ScrollViewer viewer, WheelState state)
    {
        if (state.Active) return;

        state.Active = true;
        state.Clock.Restart();

        EventHandler tick = (_, _) => OnFrame(viewer, state);
        state.Tick = tick;
        CompositionTarget.Rendering += tick;
    }

    private static void OnFrame(ScrollViewer viewer, WheelState state)
    {
        if (!state.Active) return;
        if (!GetEnabled(viewer) || !viewer.IsVisible)
        {
            End(viewer, state, snap: true);
            return;
        }

        double dt = state.Clock.Elapsed.TotalMilliseconds;
        state.Clock.Restart();
        if (dt <= 0) return;
        // 窗口切换 / 卡了一下的第一帧别一口气追完，最多按 100ms 补。
        if (dt > 100) dt = 100;

        double k = 1 - Math.Exp(-dt / FollowMs);
        state.VisualV += (state.TargetV - state.VisualV) * k;
        state.VisualH += (state.TargetH - state.VisualH) * k;

        bool doneV = Math.Abs(state.TargetV - state.VisualV) <= SnapEpsilon;
        bool doneH = Math.Abs(state.TargetH - state.VisualH) <= SnapEpsilon;
        if (doneV) state.VisualV = state.TargetV;
        if (doneH) state.VisualH = state.TargetH;

        Apply(viewer, state);

        if (doneV && doneH) End(viewer, state, snap: true);
    }

    /// <summary>把当前位置写给 ScrollViewer；一帧里每个轴最多一次，且不足 <see cref="ApplyEpsilon"/> 就跳过。</summary>
    private static void Apply(ScrollViewer viewer, WheelState state)
    {
        if (Math.Abs(state.VisualV - state.AppliedV) >= ApplyEpsilon)
        {
            state.AppliedV = state.VisualV;
            viewer.ScrollToVerticalOffset(state.VisualV);
        }

        if (Math.Abs(state.VisualH - state.AppliedH) >= ApplyEpsilon)
        {
            state.AppliedH = state.VisualH;
            viewer.ScrollToHorizontalOffset(state.VisualH);
        }
    }

    /// <summary>结束这一轮：摘钩子、对齐变量；<paramref name="snap"/> = 落到目标。</summary>
    private static void End(ScrollViewer viewer, WheelState state, bool snap)
    {
        if (!state.Active) return;

        StopTick(state);

        if (snap)
        {
            // 目标可能已经超出（内容变短 / 窗口变小），按实际可滚范围夹回来再落。
            state.TargetV = Math.Clamp(state.TargetV, 0, Math.Max(0, viewer.ScrollableHeight));
            state.TargetH = Math.Clamp(state.TargetH, 0, Math.Max(0, viewer.ScrollableWidth));
            state.VisualV = state.TargetV;
            state.VisualH = state.TargetH;

            Apply(viewer, state);
        }

        state.VisualV = state.AppliedV = viewer.VerticalOffset;
        state.VisualH = state.AppliedH = viewer.HorizontalOffset;
        state.TargetV = state.VisualV;
        state.TargetH = state.VisualH;
    }

    private static void OnScrollChanged(ScrollViewer viewer, WheelState state, ScrollChangedEventArgs e)
    {
        if (!state.Active) return;

        // 内容 / 视口尺寸变了：把目标夹回能滚的范围，继续滚完。
        if (e.ExtentHeightChange != 0 || e.ExtentWidthChange != 0
            || e.ViewportHeightChange != 0 || e.ViewportWidthChange != 0)
        {
            state.TargetV = Math.Clamp(state.TargetV, 0, Math.Max(0, viewer.ScrollableHeight));
            state.TargetH = Math.Clamp(state.TargetH, 0, Math.Max(0, viewer.ScrollableWidth));
            return;
        }

        // 不是我们写的偏移：用户拖了滚动条 / 键盘翻页 / BringIntoView。让位，别抢。
        if (Math.Abs(e.VerticalOffset - state.AppliedV) > 0.75
            || Math.Abs(e.HorizontalOffset - state.AppliedH) > 0.75)
            End(viewer, state, snap: false);
    }

    /// <summary>从事件源往上找最近的 ScrollViewer（最多找到当前 sender）。</summary>
    private static ScrollViewer? NearestScrollViewer(DependencyObject? d, ScrollViewer stopAt)
    {
        while (d != null)
        {
            if (ReferenceEquals(d, stopAt)) return stopAt;
            if (d is ScrollViewer viewer) return viewer;
            d = ParentOf(d);
        }

        return null;
    }

    /// <summary>事件源到 viewer 之间有没有自己吃滚轮的控件。</summary>
    private static bool WheelOwnedByControl(DependencyObject? d, ScrollViewer viewer)
    {
        while (d != null && !ReferenceEquals(d, viewer))
        {
            // 滚动条不算：鼠标停在滚动条上滚轮，滚的仍是它所在的列表（走平滑动画）。
            if (d is ComboBox or Slider or DatePicker) return true;
            d = ParentOf(d);
        }

        return false;
    }

    private static DependencyObject? ParentOf(DependencyObject d) =>
        d is Visual or System.Windows.Media.Media3D.Visual3D
            ? VisualTreeHelper.GetParent(d)
            : LogicalTreeHelper.GetParent(d);

    /// <summary>是否按像素滚动（逻辑滚动的列表返回 false）。</summary>
    private static bool IsPixelScrolling(ScrollViewer viewer, WheelState state)
    {
        if (!viewer.CanContentScroll) return true;

        state.Panel ??= FindVirtualizingPanel(viewer);
        // 没有虚拟化面板：内容就是普通元素，ScrollViewer 本来就是像素滚动。
        if (state.Panel == null) return true;

        // <c>ScrollUnit</c> 是挂在**列表**（ItemsControl）上的附加属性，面板自己读到的是默认值 Item；
        // 所以沿视觉树往上找最近的列表（面板 → ItemsPresenter → ScrollViewer → … → ListBox/ListView/DataGrid）再读。
        // 注意不能在内层 ScrollViewer 处停下：那个 ScrollViewer 就是列表模板里自己的。
        for (DependencyObject? d = state.Panel; d != null; d = ParentOf(d))
        {
            if (d is ItemsControl items)
                return VirtualizingPanel.GetScrollUnit(items) == ScrollUnit.Pixel;
        }

        return VirtualizingPanel.GetScrollUnit(state.Panel) == ScrollUnit.Pixel;
    }

    private static VirtualizingPanel? FindVirtualizingPanel(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is VirtualizingPanel panel) return panel;

            if (FindVirtualizingPanel(child) is { } found) return found;
        }

        return null;
    }
}
