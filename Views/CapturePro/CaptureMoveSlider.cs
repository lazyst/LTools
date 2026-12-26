using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace LTools.Views.CapturePro;

/// <summary>
/// 移动参数条上「数字按钮」的悬停滑杆（照 Snow Shot 的 <c>NumericSlider</c>）：
/// 悬停按钮弹出来，按住拖就实时改；一行一个字段（背景不透明度那格是两行：不透明度 + 背景模糊）。
/// </summary>
/// <remarks>
/// 只负责交互与显示：值从 <c>read</c> 拿、松手回 <c>commit</c>；
/// 拖动过程中的每一步走 <c>preview</c>（按钮上的数字跟着变）。
/// 笔刷一律在**锚点元素**上查（弹层不在可视树里，<see cref="FrameworkElement.FindResource(string)"/> 照样能查到它所在的字典）。
/// </remarks>
internal sealed class MoveSlider
{
    private const double TrackWidth = 132;
    private const double TrackHeight = 16;
    private const double KnobSize = 12;

    private readonly Popup _popup;
    private readonly Border _card;
    private readonly StackPanel _rows = new();
    private readonly System.Windows.Threading.DispatcherTimer _close;
    private readonly List<Action> _places = new();

    internal MoveSlider(FrameworkElement anchor)
    {
        _card = new Border
        {
            Background = Brush(anchor, "ChromePanel", Colors.White),
            BorderBrush = Brush(anchor, "ChromeBorder", Color.FromRgb(0xE5, 0xE6, 0xEB)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8, 10, 8),
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 18,
                ShadowDepth = 3,
                Opacity = 0.28,
                Color = Colors.Black,
            },
            Child = _rows,
        };

        _popup = new Popup
        {
            PlacementTarget = anchor,
            Placement = PlacementMode.Custom,
            StaysOpen = true,
            AllowsTransparency = true,
            PopupAnimation = PopupAnimation.Fade,
            Child = _card,
            IsOpen = false,
        };

        const double gap = 8;
        _popup.CustomPopupPlacementCallback = (popupSize, targetSize, _) =>
        {
            double x = Math.Max(0, (targetSize.Width - popupSize.Width) / 2);
            var above = new CustomPopupPlacement(new Point(x, -popupSize.Height - gap),
                PopupPrimaryAxis.Horizontal);
            var below = new CustomPopupPlacement(new Point(x, targetSize.Height + gap),
                PopupPrimaryAxis.Horizontal);
            return new[] { above, below };
        };

        _close = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _close.Tick += (_, _) =>
        {
            _close.Stop();
            if (_card.IsMouseOver) return;
            Hide();
        };

        _card.MouseEnter += (_, _) => _close.Stop();
        _card.MouseLeave += (_, _) => CloseSoon();
    }

    /// <summary>滑杆收起来了（按钮上的数字要回到真实值）。</summary>
    internal event Action? Closed;

    /// <summary>加一行：<paramref name="preview"/> 是拖动中的即时回调（可为 null）。</summary>
    internal void Add(FrameworkElement anchor, string label, int maximum,
        Func<int> read, Action<int> commit, Action<int>? preview = null)
    {
        var caption = new TextBlock
        {
            Text = label,
            FontSize = 12,
            Foreground = Brush(anchor, "CaptureTextSecondary", Color.FromRgb(0x6B, 0x72, 0x80)),
            VerticalAlignment = VerticalAlignment.Center,
        };

        var value = new TextBlock
        {
            Text = read().ToString(),
            FontSize = 12,
            MinWidth = 34,
            TextAlignment = TextAlignment.Right,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Brush(anchor, "CaptureText", Color.FromRgb(0x1B, 0x1F, 0x27)),
        };

        var header = new Grid { Margin = new Thickness(0, 0, 0, 2) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(caption);
        Grid.SetColumn(value, 1);
        header.Children.Add(value);

        var fill = new Border
        {
            Height = 4,
            Width = 0,
            CornerRadius = new CornerRadius(2),
            Background = Brush(anchor, "CapturePrimary", Color.FromRgb(0x4D, 0x6B, 0xFE)),
            IsHitTestVisible = false,
        };
        Canvas.SetTop(fill, (TrackHeight - 4) / 2);

        var well = new Border
        {
            Height = 4,
            Width = TrackWidth,
            CornerRadius = new CornerRadius(2),
            Background = Brush(anchor, "ChromeWell", Color.FromRgb(0xF2, 0xF3, 0xF5)),
            IsHitTestVisible = false,
        };
        Canvas.SetTop(well, (TrackHeight - 4) / 2);

        var knob = new Ellipse
        {
            Width = KnobSize,
            Height = KnobSize,
            Fill = Brushes.White,
            Stroke = Brush(anchor, "CapturePrimary", Color.FromRgb(0x4D, 0x6B, 0xFE)),
            StrokeThickness = 2,
            IsHitTestVisible = false,
        };
        Canvas.SetTop(knob, (TrackHeight - KnobSize) / 2);

        var track = new Canvas
        {
            Width = TrackWidth,
            Height = TrackHeight,
            Background = Brushes.Transparent,
            Cursor = Cursors.Arrow,
        };
        track.Children.Add(well);
        track.Children.Add(fill);
        track.Children.Add(knob);

        void Place()
        {
            int current = read();
            double ratio = maximum <= 0 ? 0 : Math.Clamp(current / (double)maximum, 0, 1);
            fill.Width = TrackWidth * ratio;
            Canvas.SetLeft(knob, Math.Max(0, TrackWidth * ratio - KnobSize / 2));
            value.Text = current.ToString();
        }

        void Drag(Point point, bool apply)
        {
            double ratio = Math.Clamp(point.X / TrackWidth, 0, 1);
            int next = (int)Math.Round(ratio * maximum);
            preview?.Invoke(next);
            fill.Width = TrackWidth * ratio;
            Canvas.SetLeft(knob, Math.Max(0, TrackWidth * ratio - KnobSize / 2));
            value.Text = next.ToString();
            if (apply) commit(next);
        }

        track.MouseLeftButtonDown += (_, e) =>
        {
            track.CaptureMouse();
            Drag(e.GetPosition(track), apply: false);
            e.Handled = true;
        };
        track.MouseMove += (_, e) =>
        {
            if (track.IsMouseCaptured) Drag(e.GetPosition(track), apply: false);
        };
        track.MouseLeftButtonUp += (_, e) =>
        {
            if (!track.IsMouseCaptured) return;
            track.ReleaseMouseCapture();
            Drag(e.GetPosition(track), apply: true);
            e.Handled = true;
        };

        // 捕获丢了（点了别处 / 弹层被收起）：跟着收，别继续吃鼠标事件
        track.LostMouseCapture += (_, _) => CloseSoon();

        _places.Add(Place);

        var block = new StackPanel { Margin = new Thickness(0, _places.Count > 1 ? 8 : 0, 0, 0) };
        block.Children.Add(header);
        block.Children.Add(track);
        _rows.Children.Add(block);
    }

    internal void Show()
    {
        foreach (var place in _places) place();
        _popup.IsOpen = true;
    }

    internal void CloseSoon()
    {
        _close.Stop();
        _close.Start();
    }

    internal void Hide()
    {
        _close.Stop();
        if (!_popup.IsOpen) return;
        _popup.IsOpen = false;
        Closed?.Invoke();
    }

    private static Brush Brush(FrameworkElement anchor, string key, Color fallback) =>
        anchor.TryFindResource(key) as Brush ?? new SolidColorBrush(fallback);
}
