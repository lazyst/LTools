using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using LTools.Features.CapturePro;

namespace LTools.Views.CapturePro;

/// <summary>
/// 剪辑窗口的选区条：缩略图 / 压暗 / 删除段 / 待删范围 / 播放头，以及抓手与选区条上的拖动。
/// </summary>
public partial class RecordTrimWindow
{
    /// <summary>选区条上拖出来的、准备删掉的一段（源时间）；两个都为 null = 没框选。</summary>
    private int? _rangeStart;
    private int? _rangeEnd;

    /// <summary>正在拖范围（按下记起点，移动改终点）。</summary>
    private bool _draggingRange;

    /// <summary>这一次拖抓手已经记过撤销快照（点一下没拖就不占撤销栈）。</summary>
    private bool _gripPushed;

    /// <summary>删除段的斜纹底（红 + 透明），只画在选区内部。</summary>
    private readonly Brush _hatch = BuildHatch();

    /// <summary>待删范围的底（淡红）；边和虚线用 DangerBrush，红色只表示「会被删掉」。</summary>
    private readonly Brush _rangeFill = Freeze(new SolidColorBrush(Color.FromArgb(0x26, 0xDC, 0x26, 0x26)));

    // ============ 选区条 ============

    private void Track_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width <= 0 || e.NewSize.Height <= 0) return;

        // Border 的圆角不会裁子元素：自己给轨道一个圆角矩形裁剪
        Track.Clip = new RectangleGeometry(new Rect(0, 0, e.NewSize.Width, e.NewSize.Height), 6, 6);
        LayoutTrack();
    }

    /// <summary>按当前时间轴摆放缩略图、压暗、删除段、切点、抓手与播放头。</summary>
    private void LayoutTrack()
    {
        double width = Track.ActualWidth;
        double height = Track.ActualHeight;
        if (width <= 0 || height <= 0) return;

        Strip.Width = width;
        Strip.Height = height;
        Canvas.SetLeft(Strip, 0);
        Canvas.SetTop(Strip, 0);

        var (start, end) = _timeline.Selection;
        double startX = XOf(start);
        double endX = XOf(end);

        DimLeft.Width = Math.Max(0, startX);
        DimLeft.Height = height;
        Canvas.SetLeft(DimLeft, 0);
        Canvas.SetTop(DimLeft, 0);

        DimRight.Width = Math.Max(0, width - endX);
        DimRight.Height = height;
        Canvas.SetLeft(DimRight, endX);
        Canvas.SetTop(DimRight, 0);

        LayoutCuts(width, height, start, end);
        LayoutRange(width, height);

        StartGrip.Height = height;
        Canvas.SetLeft(StartGrip, Math.Clamp(startX - StartGrip.Width / 2, 0, Math.Max(0, width - StartGrip.Width)));
        Canvas.SetTop(StartGrip, 0);

        EndGrip.Height = height;
        Canvas.SetLeft(EndGrip, Math.Clamp(endX - EndGrip.Width / 2, 0, Math.Max(0, width - EndGrip.Width)));
        Canvas.SetTop(EndGrip, 0);

        PlayheadBar.Height = height;
        Canvas.SetTop(PlayheadBar, 0);
        UpdatePlayhead();

        UpdateTexts();
    }

    /// <summary>选区内部的删除段画红斜纹 + 右上角 ✕；两头的裁切交给压暗。</summary>
    private void LayoutCuts(double width, double height, int start, int end)
    {
        CutLayer.Children.Clear();
        CutButtons.Children.Clear();
        CutLayer.Width = width;
        CutLayer.Height = height;
        CutButtons.Width = width;
        CutButtons.Height = height;

        Brush danger = TryFindResource("DangerBrush") as Brush ?? Brushes.IndianRed;

        foreach (var (from, to) in _timeline.DeletedRanges)
        {
            if (from <= start || to >= end) continue;

            double left = XOf(from);
            double right = XOf(to);

            var bar = new Border
            {
                Width = Math.Max(2, right - left),
                Height = height,
                Background = _hatch,
                BorderBrush = danger,
                BorderThickness = new Thickness(1, 0, 1, 0),
            };
            Canvas.SetLeft(bar, left);
            Canvas.SetTop(bar, 0);
            CutLayer.Children.Add(bar);

            var close = new Button
            {
                Style = (Style)FindResource("CutClose"),
                ToolTip = "还原这一段",
            };
            close.Click += (_, _) => RestoreAt(from);
            Canvas.SetLeft(close, Math.Clamp(right - 18, 0, Math.Max(0, width - 18)));
            Canvas.SetTop(close, 2);
            CutButtons.Children.Add(close);
        }
    }

    /// <summary>拖出来的「准备删掉」范围：淡红底 + 红色虚线框（和已删的实心斜纹区分开）。</summary>
    private void LayoutRange(double width, double height)
    {
        RangeLayer.Children.Clear();
        RangeLayer.Width = width;
        RangeLayer.Height = height;

        Brush danger = TryFindResource("DangerBrush") as Brush ?? Brushes.IndianRed;

        if (HasRange)
        {
            double left = XOf(RangeFrom);
            double right = XOf(RangeTo);

            var box = new System.Windows.Shapes.Rectangle
            {
                Width = Math.Max(4, right - left),
                Height = Math.Max(4, height - 3),
                Fill = _rangeFill,
                Stroke = danger,
                StrokeThickness = 2,
                StrokeDashArray = new DoubleCollection { 4, 3 },
                RadiusX = 3,
                RadiusY = 3,
            };
            Canvas.SetLeft(box, left);
            Canvas.SetTop(box, 1.5);
            RangeLayer.Children.Add(box);
            return;
        }

        // 按了 I / O 只标了一端：给一根红竖线，别让按键看起来没反应
        if ((_rangeStart ?? _rangeEnd) is not int mark) return;

        var line = new System.Windows.Shapes.Rectangle
        {
            Width = 2,
            Height = height,
            Fill = danger,
        };
        Canvas.SetLeft(line, Math.Clamp(XOf(mark) - 1, 0, Math.Max(0, width - 2)));
        Canvas.SetTop(line, 0);
        RangeLayer.Children.Add(line);
    }

    private double XOf(int ms)
    {
        double width = Track.ActualWidth;
        if (width <= 0 || _timeline.DurationMs <= 0) return 0;
        return width * Math.Clamp(ms, 0, _timeline.DurationMs) / _timeline.DurationMs;
    }

    private int MsAt(double x)
    {
        double width = Track.ActualWidth;
        if (width <= 0 || _timeline.DurationMs <= 0) return 0;
        return (int)Math.Round(Math.Clamp(x / width, 0, 1) * _timeline.DurationMs);
    }

    private void UpdatePlayhead()
    {
        double width = Track.ActualWidth;
        if (width <= 0) return;

        // 播着的时候以播放器的真实位置为准；没播 / 放不出来时用用户拖到的位置
        if (_playing && _ready) _playheadMs = (int)Preview.Position.TotalMilliseconds;
        Canvas.SetLeft(PlayheadBar, Math.Clamp(XOf(_playheadMs) - 1, 0, Math.Max(0, width - 2)));
    }

    // ============ 抓手 ============

    private void StartGrip_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (_busy) return;

        double width = Track.ActualWidth;
        if (width <= 0) return;

        int delta = (int)Math.Round(e.HorizontalChange * _timeline.DurationMs / width);
        if (delta != 0 && !_gripPushed)
        {
            PushUndo();
            _gripPushed = true;
        }

        _timeline = _timeline.WithStart(_timeline.FirstKeptStart + delta);

        _focusGrip = StartGrip;
        _playheadMs = _timeline.FirstKeptStart;
        LayoutTrack();
        ShowGripTip(_timeline.FirstKeptStart);
        ScrubTo(_playheadMs);
    }

    private void EndGrip_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (_busy) return;

        double width = Track.ActualWidth;
        if (width <= 0) return;

        int delta = (int)Math.Round(e.HorizontalChange * _timeline.DurationMs / width);
        if (delta != 0 && !_gripPushed)
        {
            PushUndo();
            _gripPushed = true;
        }

        _timeline = _timeline.WithEnd(_timeline.LastKeptEnd + delta);

        _focusGrip = EndGrip;
        _playheadMs = _timeline.LastKeptEnd;
        LayoutTrack();
        ShowGripTip(_timeline.LastKeptEnd);
        ScrubTo(_playheadMs);
    }

    private void Grip_DragStarted(object sender, DragStartedEventArgs e)
    {
        _gripPushed = false;
        ResetRange();
        _scrubTimer.Start();
        _focusGrip = sender as Thumb;
        ScrubTo(_focusGrip == StartGrip ? _timeline.FirstKeptStart : _timeline.LastKeptEnd, immediate: true);
    }

    private void Grip_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        _scrubTimer.Stop();
        HideGripTip();
        ScrubTo(_focusGrip == StartGrip ? _timeline.FirstKeptStart : _timeline.LastKeptEnd, immediate: true);
    }

    /// <summary>拖动时在抓手上方浮出时间码（长片靠它看清落到哪一毫秒）。</summary>
    private void ShowGripTip(int ms)
    {
        GripTipText.Text = RecordTrim.FormatSeconds(ms);
        GripTip.Visibility = Visibility.Visible;

        double x = XOf(ms);
        Canvas.SetLeft(GripTip, Math.Clamp(x - GripTip.Width / 2, 0,
            Math.Max(0, Track.ActualWidth - GripTip.Width)));
        Canvas.SetTop(GripTip, 3);
    }

    private void HideGripTip() => GripTip.Visibility = Visibility.Collapsed;

    // ============ 待删范围 ============

    private bool HasRange =>
        _rangeStart is not null && _rangeEnd is not null && RangeTo - RangeFrom >= RecordTrim.MinDurationMs;

    private int RangeFrom => Math.Min(_rangeStart ?? 0, _rangeEnd ?? 0);

    private int RangeTo => Math.Max(_rangeStart ?? 0, _rangeEnd ?? 0);

    private void ResetRange()
    {
        _rangeStart = null;
        _rangeEnd = null;
    }

    /// <summary>I / O：在播放头标范围的一端（先后顺序无所谓，取两点之间）。</summary>
    private void SetRangeStart() => _rangeStart = _playheadMs;

    private void SetRangeEnd() => _rangeEnd = _playheadMs;

    // ============ 选区条上的点 / 拖 ============

    private void Track_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_busy || _timeline.DurationMs <= 0) return;

        Point point = e.GetPosition(Track);
        int ms = MsAt(point.X);

        _rangeStart = ms;
        _rangeEnd = ms;
        _draggingRange = true;
        _focusGrip = null;
        HideGripTip();

        Track.CaptureMouse();
        LayoutTrack();
        e.Handled = true;
    }

    private void Track_MouseMove(object sender, MouseEventArgs e)
    {
        if (_busy || !_draggingRange) return;

        _rangeEnd = MsAt(e.GetPosition(Track).X);
        LayoutTrack();
    }

    private void Track_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_draggingRange)
        {
            EndTrackDrag();
            return;
        }

        int ms = MsAt(e.GetPosition(Track).X);
        _draggingRange = false;

        // 没拖出一段（只是点了一下）：不框选，只把播放头挪过去
        if (!HasRange)
        {
            ResetRange();
            Seek(ms);
        }

        LayoutTrack();
        EndTrackDrag();
    }

    private void Track_LostMouseCapture(object sender, MouseEventArgs e) => EndTrackDrag();

    private void EndTrackDrag()
    {
        if (Track.IsMouseCaptured) Track.ReleaseMouseCapture();
        _draggingRange = false;
    }

    /// <summary>删除段的斜纹：红底 + 斜线，按 8×8 平铺。</summary>
    private static Brush BuildHatch()
    {
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(
            new SolidColorBrush(Color.FromArgb(0x55, 0xDC, 0x26, 0x26)), null,
            new RectangleGeometry(new Rect(0, 0, 8, 8))));

        var lines = new GeometryGroup();
        lines.Children.Add(new LineGeometry(new Point(0, 8), new Point(8, 0)));
        group.Children.Add(new GeometryDrawing(null,
            new Pen(new SolidColorBrush(Color.FromArgb(0xAA, 0xDC, 0x26, 0x26)), 2), lines));

        var brush = new DrawingBrush(group)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, 8, 8),
            ViewportUnits = BrushMappingMode.Absolute,
        };
        brush.Freeze();
        return brush;
    }

    private static Brush Freeze(SolidColorBrush brush)
    {
        brush.Freeze();
        return brush;
    }
}
