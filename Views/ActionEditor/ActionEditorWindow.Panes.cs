using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using LTools.Config;
using LTools.Core;
using LTools.Features;
using LTools.Views.Controls;

namespace LTools.Views;

/// <summary>
/// 动作编辑器左右栏的收起 / 展开：边缘把手、双击分隔线、16px 窄轨、宽度动画与记忆。
/// </summary>
/// <remarks>
/// <para>
/// 收起不是 <c>Visibility.Collapsed</c>：栏位动到 16px 的窄轨，把手留在分隔线旁边，
/// 一眼能找到展开入口；中栏（<c>*</c>）跟着吃满剩下的宽度。
/// </para>
/// <para>
/// 左右栏的宽度用 <see cref="GridLengthAnimation"/> 动 <see cref="ColumnDefinition.Width"/>；
/// 内容同步淡出 / 淡入，收起后置 <c>IsHitTestVisible=false</c>，避免在 16px 里还能 Tab / 点到控件。
/// 展开宽度：左栏固定 242；右栏有抽屉时用记住的抽屉宽度，否则回到变量页的 360。
/// </para>
/// <para>
/// 状态记在 <c>configs/ui.json</c> 的 <c>EditorLeftCollapsed</c> / <c>EditorRightCollapsed</c>；
/// 只有初始化过 <see cref="ConfigStore.ConfigPath"/> 的宿主才落盘（冒烟 / 预览宿主不碰磁盘）。
/// </para>
/// </remarks>
public partial class ActionEditorWindow
{
    /// <summary>收起后保留的窄轨宽度（DIP）。把手 14 宽，留 1px 呼吸。</summary>
    private const double CollapsedPaneWidth = 16;

    /// <summary>左栏展开宽度（和 XAML 的 242 一致；左栏没有拖动分隔条）。</summary>
    private const double LeftExpandedWidth = 242;

    private const double LeftExpandedMinWidth = 200;
    private const double RightExpandedMinWidth = 240;

    private const int PaneAnimationMs = 180;
    private const int PaneFadeMs = 120;

    private bool _leftCollapsed;
    private bool _rightCollapsed;

    /// <summary>两侧栏宽动画的代号：直接改宽度 / 换目标时递增，旧动画的 Completed 不许再覆盖。</summary>
    private int _leftPaneAnimation;
    private int _rightPaneAnimation;

    /// <summary>右栏正在播展开 / 收起动画（此时别再按抽屉宽度直接改列宽）。</summary>
    private bool _rightPaneAnimating;

    /// <summary>右栏展开宽度：抽屉开着用记住的抽屉宽度，否则回到变量页的 360。</summary>
    private double RightExpandedWidth => DrawerOpen
        ? Math.Clamp(_drawerWidth, MinDrawerWidth,
            Math.Max(MinDrawerWidth, Math.Min(MaxDrawerWidth, MaxFittingRightWidth())))
        : VariablesColumnWidth;

    // ============ 入口 ============

    private void ApplyPaneState(bool animate)
    {
        ApplyPane(left: true, _leftCollapsed, animate);
        ApplyPane(left: false, _rightCollapsed, animate);
    }

    /// <summary>停掉一侧的宽度动画并让旧 Completed 失效。</summary>
    private void StopPaneWidthAnimation(bool left)
    {
        if (left) _leftPaneAnimation++;
        else
        {
            _rightPaneAnimation++;
            _rightPaneAnimating = false;
        }

        (left ? LeftColumn : RightColumn).BeginAnimation(ColumnDefinition.WidthProperty, null);
    }

    /// <summary>把一侧栏位放到目标状态；<paramref name="animate"/> = 构造时恢复不播动画。</summary>
    private void ApplyPane(bool left, bool collapsed, bool animate)
    {
        ColumnDefinition column = left ? LeftColumn : RightColumn;
        FrameworkElement body = left ? LeftPaneBody : RightPaneBody;
        Button handle = left ? LeftPaneHandle : RightPaneHandle;
        double expandedWidth = left ? LeftExpandedWidth : RightExpandedWidth;
        double target = collapsed ? CollapsedPaneWidth : expandedWidth;

        double finalMin = collapsed
            ? CollapsedPaneWidth
            : left ? LeftExpandedMinWidth : RightExpandedMinWidth;

        StopPaneWidthAnimation(left);
        // 展开动画期间不能让 MinWidth 把宽度顶回去；动画结束再恢复。
        column.MinWidth = animate || collapsed ? CollapsedPaneWidth : finalMin;

        if (!animate)
        {
            column.Width = new GridLength(target);
            column.MinWidth = finalMin;
            body.BeginAnimation(OpacityProperty, null);
            body.Opacity = collapsed ? 0 : 1;
        }
        else
        {
            int generation = left ? _leftPaneAnimation : _rightPaneAnimation;
            if (!left) _rightPaneAnimating = true;
            double from = column.ActualWidth > 0 ? column.ActualWidth : column.Width.Value;
            var animation = new GridLengthAnimation
            {
                From = new GridLength(from),
                To = new GridLength(target),
                Duration = TimeSpan.FromMilliseconds(PaneAnimationMs),
            };
            animation.Completed += (_, _) =>
            {
                if (generation != (left ? _leftPaneAnimation : _rightPaneAnimation)) return;
                if (!left) _rightPaneAnimating = false;
                column.BeginAnimation(ColumnDefinition.WidthProperty, null);
                column.Width = new GridLength(target);
                column.MinWidth = finalMin;
                // 动画的 180ms 里窗口可能被拉窄：收尾再夹一次，别让右栏顶出窗口。
                if (!left) ClampRightColumn();
            };
            column.BeginAnimation(ColumnDefinition.WidthProperty, animation);

            body.BeginAnimation(OpacityProperty, new DoubleAnimation(collapsed ? 0 : 1,
                TimeSpan.FromMilliseconds(PaneFadeMs))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            });
        }

        if (collapsed && body.IsKeyboardFocusWithin) StepList.Focus();
        body.IsHitTestVisible = !collapsed;
        body.IsEnabled = !collapsed;

        if (!left)
            RightSplitter.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;

        // 左把手展开时贴在中栏左缘（只压到工具箱滚动条 2px，不压步骤行）；收起时缩进 16px 窄轨里。
        if (left)
        {
            handle.Margin = collapsed
                ? new Thickness(-15, 0, 0, 0)
                : new Thickness(-4, 0, 0, 0);
        }

        // 箭头指向「点了会往哪边收」。
        handle.Content = left
            ? collapsed ? "›" : "‹"
            : collapsed ? "‹" : "›";
        // 右栏收起时分隔条一起隐藏，双击入口只剩左栏和中 / 右分隔线（展开态），提示别写做不到的事。
        handle.ToolTip = left
            ? collapsed ? "展开左栏（双击分隔线同效）" : "收起左栏（双击分隔线同效）"
            : collapsed ? "展开右栏" : "收起右栏（双击分隔线同效）";
    }

    private void ToggleLeftPane()
    {
        _leftCollapsed = !_leftCollapsed;
        ApplyPane(left: true, _leftCollapsed, animate: true);
        SavePaneState();
    }

    private void ToggleRightPane()
    {
        _rightCollapsed = !_rightCollapsed;
        ApplyPane(left: false, _rightCollapsed, animate: true);
        SavePaneState();
    }

    private void LeftPaneHandle_Click(object sender, RoutedEventArgs e) => ToggleLeftPane();

    private void RightPaneHandle_Click(object sender, RoutedEventArgs e) => ToggleRightPane();

    /// <summary>双击左栏分隔线（靠右 8px 内）收起 / 展开左栏。</summary>
    private void LeftPane_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2) return;
        if (e.GetPosition(LeftPane).X < LeftPane.ActualWidth - 8) return;

        e.Handled = true;
        ToggleLeftPane();
    }

    /// <summary>双击中 / 右分隔线收起 / 展开右栏（和拖动分隔条共用同一条线）。</summary>
    private void RightSplitter_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2) return;

        e.Handled = true;
        ToggleRightPane();
    }

    // ============ 记忆 ============

    private void SavePaneState()
    {
        // 冒烟 / 预览宿主没有初始化 ConfigStore：只记内存，不碰真实用户配置。
        if (string.IsNullOrWhiteSpace(ConfigStore.ConfigPath)) return;

        try
        {
            UiStore.Modify(ui =>
            {
                ui.EditorLeftCollapsed = _leftCollapsed;
                ui.EditorRightCollapsed = _rightCollapsed;
            });
        }
        catch (Exception ex)
        {
            AppLog.Warn("Editor", $"记左右栏收起状态失败：{ex.Message}");
        }
    }
}
