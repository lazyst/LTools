using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace LTools.Views.Controls;

/// <summary>
/// 可复用的帮助提示图标：圆圈问号，悬停时在鼠标旁显示说明，移开即消失。
/// 不抢焦点、不拦输入；说明自动换行并夹在所在栏 / 窗口内，不超出屏幕。
/// ToolTip 文案由 <see cref="Tip"/> 指定。
/// </summary>
public sealed class HelpIcon : Border
{
    public static readonly DependencyProperty TipProperty = DependencyProperty.Register(
        nameof(Tip), typeof(string), typeof(HelpIcon),
        new PropertyMetadata("", OnTipChanged));

    /// <summary>说明正文最大宽度：保证多行换行后落在右栏 / 窗口里。</summary>
    private const double MaxTipTextWidth = 240;

    private readonly TextBlock _mark;
    private readonly TextBlock _tipText;
    private readonly ToolTip _toolTip;
    private Window? _hostWindow;

    public HelpIcon()
    {
        Width = 16;
        Height = 16;
        CornerRadius = new CornerRadius(8);
        BorderThickness = new Thickness(1);
        Background = Brushes.Transparent;
        Cursor = Cursors.Help;
        Focusable = false;
        SnapsToDevicePixels = true;
        SetResourceReference(BorderBrushProperty, "HintTextBrush");

        _mark = new TextBlock
        {
            Text = "?",
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, -1, 0, 0),
            IsHitTestVisible = false,
        };
        _mark.SetResourceReference(TextBlock.ForegroundProperty, "HintTextBrush");
        Child = _mark;

        _tipText = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = MaxTipTextWidth,
        };
        _toolTip = new ToolTip
        {
            Content = _tipText,
            Placement = PlacementMode.Mouse,
            PlacementTarget = this,
            HorizontalOffset = 12,
            VerticalOffset = 12,
            // 必须保持 true：ToolTip 的 StaysOpen=false 会让 WPF Popup 进入自动关闭模式并
            // Mouse.Capture(PopupRoot)，抢走本图标的鼠标悬停而触发 MouseLeave → 隐藏 →
            // 释放捕获 → MouseEnter → 再显示（提示闪一下就消失，移出时还会在左上角补闪一次）。
            // 开关完全由本控件的 MouseEnter / MouseLeave / 隐藏清理负责。
            StaysOpen = true,
            Focusable = false,
            IsHitTestVisible = false,
        };
        _toolTip.SetResourceReference(StyleProperty, typeof(ToolTip));
        _toolTip.Opened += (_, _) => PositionTip(useActualSize: true);
        ToolTip = _toolTip;

        // 由本控件显式开关，避免 ToolTipService 与手动状态各开一次。
        ToolTipService.SetIsEnabled(this, false);
        MouseEnter += (_, _) => ShowTip();
        MouseLeave += (_, _) => HideTip();
        Loaded += (_, _) => AttachHostWindow();
        Unloaded += (_, _) =>
        {
            DetachHostWindow();
            HideTip();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) HideTip();
        };
    }

    /// <summary>悬停说明文本（同时作为 ToolTip 内容）。</summary>
    public string Tip
    {
        get => (string)GetValue(TipProperty);
        set => SetValue(TipProperty, value ?? "");
    }

    /// <summary>当前提示是否正显示（冒烟 / 自测断言用）。</summary>
    public bool IsTipOpen => _toolTip.IsOpen;

    /// <summary>打开鼠标旁的说明提示（悬停时自动调用）。</summary>
    public void ShowTip()
    {
        if (string.IsNullOrWhiteSpace(Tip)) return;
        _toolTip.PlacementTarget = this;
        PositionTip(useActualSize: false);
        _toolTip.IsOpen = true;
    }

    /// <summary>关闭说明提示（移开 / 隐藏 / 卸载 / 宿主失活时自动调用）。</summary>
    public void HideTip() => _toolTip.IsOpen = false;

    /// <summary>挂到所在窗口的失活事件：切去别的程序时收起提示，不在前景残留。</summary>
    private void AttachHostWindow()
    {
        Window? window = Window.GetWindow(this);
        if (ReferenceEquals(window, _hostWindow)) return;
        DetachHostWindow();
        _hostWindow = window;
        if (_hostWindow != null) _hostWindow.Deactivated += OnHostWindowDeactivated;
    }

    private void DetachHostWindow()
    {
        if (_hostWindow == null) return;
        _hostWindow.Deactivated -= OnHostWindowDeactivated;
        _hostWindow = null;
    }

    private void OnHostWindowDeactivated(object? sender, EventArgs e) => HideTip();

    private static void OnTipChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var icon = (HelpIcon)d;
        icon._tipText.Text = e.NewValue as string ?? "";
        if (string.IsNullOrWhiteSpace(icon.Tip)) icon._toolTip.IsOpen = false;
    }

    /// <summary>
    /// 让说明框贴着鼠标出现，但夹在最近的可滚动栏（右栏 / 参数抽屉）或窗口内；
    /// 不超出右栏，也不超出屏幕。
    /// </summary>
    private void PositionTip(bool useActualSize)
    {
        FrameworkElement? bounds = FindBoundsTarget();
        if (bounds == null) return;

        double width;
        double height;
        if (useActualSize)
        {
            width = _toolTip.ActualWidth;
            height = _toolTip.ActualHeight;
        }
        else
        {
            _tipText.Measure(new Size(MaxTipTextWidth, double.PositiveInfinity));
            width = _tipText.DesiredSize.Width + 28;
            height = _tipText.DesiredSize.Height + 24;
        }
        if (width <= 0 || height <= 0) return;

        Point cursorLocal = Mouse.GetPosition(this);
        if (cursorLocal.X < 0 || cursorLocal.X > ActualWidth
            || cursorLocal.Y < 0 || cursorLocal.Y > ActualHeight)
        {
            cursorLocal = new Point(ActualWidth / 2, ActualHeight / 2);
        }

        Point cursor = TransformToAncestor(bounds).Transform(cursorLocal);
        double left = Math.Clamp(cursor.X + 12, 6, Math.Max(6, bounds.ActualWidth - 6 - width));
        double top = cursor.Y + 12;
        if (top + height > bounds.ActualHeight - 6) top = cursor.Y - 12 - height;
        top = Math.Clamp(top, 6, Math.Max(6, bounds.ActualHeight - 6 - height));

        _toolTip.HorizontalOffset = left - cursor.X;
        _toolTip.VerticalOffset = top - cursor.Y;
    }

    /// <summary>最近的可滚动容器（右栏页面 / 参数抽屉）；找不到就用窗口内容。</summary>
    private FrameworkElement? FindBoundsTarget()
    {
        DependencyObject? node = VisualTreeHelper.GetParent(this);
        while (node != null)
        {
            if (node is ScrollViewer scroller && scroller.ActualWidth > 0 && scroller.ActualHeight > 0)
                return scroller;
            node = VisualTreeHelper.GetParent(node);
        }

        return Window.GetWindow(this)?.Content as FrameworkElement;
    }
}
