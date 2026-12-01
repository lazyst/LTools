using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using LTools.Features.CapturePro;

namespace LTools.Views.CapturePro;

/// <summary>
/// 剪辑窗口的轨道：缩略图、段之间的缝、选中段描边、游标与把手，以及抓手与轨道上的点选。
/// </summary>
public partial class RecordTrimWindow
{
    /// <summary>轨道顶部留给游标把手的空档（把手比缩略图高一截）。</summary>
    private const double CursorLane = 18;

    /// <summary>这一次拖抓手已经记过撤销快照（点一下没拖就不占撤销栈）。</summary>
    private bool _gripPushed;

    // ============ 轨道 ============

    private void Track_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width <= 0 || e.NewSize.Height <= 0) return;

        // Border 的圆角不会裁子元素：自己给轨道一个圆角矩形裁剪
        Track.Clip = new RectangleGeometry(new Rect(0, 0, e.NewSize.Width, e.NewSize.Height), 6, 6);
        LayoutTrack();
    }

    /// <summary>按当前时间轴摆放缩略图、段缝、选中描边、抓手、游标与把手。</summary>
    private void LayoutTrack()
    {
        double width = Track.ActualWidth;
        double height = Track.ActualHeight;
        if (width <= 0 || height <= 0) return;

        double lane = Math.Min(CursorLane, height / 3);
        double stripHeight = Math.Max(1, height - lane);

        Strip.Width = width;
        Strip.Height = stripHeight;
        Canvas.SetLeft(Strip, 0);
        Canvas.SetTop(Strip, lane);

        LayoutPieces(width, lane, stripHeight);

        StartGrip.Height = stripHeight;
        Canvas.SetLeft(StartGrip, 0);
        Canvas.SetTop(StartGrip, lane);

        EndGrip.Height = stripHeight;
        Canvas.SetLeft(EndGrip, Math.Max(0, width - EndGrip.Width));
        Canvas.SetTop(EndGrip, lane);

        // 游标线从把手底下一直穿到轨道底部
        PlayheadBar.Height = Math.Max(1, height - lane + 4);
        Canvas.SetTop(PlayheadBar, Math.Max(0, lane - 4));
        Canvas.SetTop(CursorGrip, 0);
        UpdatePlayhead();

        UpdateTexts();
    }

    /// <summary>
    /// 段与段之间留一条 2px 的缝；选中的段描一圈（白 2px + 黑 1px，深浅画面上都看得见）。
    /// </summary>
    private void LayoutPieces(double width, double top, double height)
    {
        PieceLayer.Children.Clear();
        PieceLayer.Width = width;
        PieceLayer.Height = height;
        Canvas.SetLeft(PieceLayer, 0);
        Canvas.SetTop(PieceLayer, top);

        Brush gap = TryFindResource("SurfaceAltBrush") as Brush ?? Brushes.WhiteSmoke;

        for (int i = 1; i < _timeline.Pieces.Count; i++)
        {
            double x = XOf(_timeline.TimelineStartOf(i));
            var separator = new Border
            {
                Width = 2,
                Height = height,
                Background = gap,
            };
            Canvas.SetLeft(separator, Math.Clamp(x - 1, 0, Math.Max(0, width - 2)));
            Canvas.SetTop(separator, 0);
            PieceLayer.Children.Add(separator);
        }

        if (_selected < 0 || _selected >= _timeline.Pieces.Count) return;

        Brush dark = TryFindResource("TextBrush") as Brush ?? Brushes.Black;
        Brush light = TryFindResource("BgBrush") as Brush ?? Brushes.White;

        int start = _timeline.TimelineStartOf(_selected);
        double left = XOf(start);
        double right = XOf(start + _timeline.Pieces[_selected].LengthMs);

        var outer = new System.Windows.Shapes.Rectangle
        {
            Width = Math.Max(4, right - left),
            Height = Math.Max(4, height),
            Stroke = dark,
            StrokeThickness = 1,
            RadiusX = 3,
            RadiusY = 3,
        };
        Canvas.SetLeft(outer, left + 0.5);
        Canvas.SetTop(outer, 0.5);
        PieceLayer.Children.Add(outer);

        var inner = new System.Windows.Shapes.Rectangle
        {
            Width = Math.Max(2, right - left - 3),
            Height = Math.Max(2, height - 3),
            Stroke = light,
            StrokeThickness = 2,
            RadiusX = 3,
            RadiusY = 3,
        };
        Canvas.SetLeft(inner, left + 2);
        Canvas.SetTop(inner, 2);
        PieceLayer.Children.Add(inner);
    }

    private double XOf(int timelineMs)
    {
        double width = Track.ActualWidth;
        if (width <= 0 || _timeline.DurationMs <= 0) return 0;
        return width * Math.Clamp(timelineMs, 0, _timeline.DurationMs) / _timeline.DurationMs;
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
        if (_playing && _ready)
        {
            int source = (int)Preview.Position.TotalMilliseconds;
            int timeline = _timeline.TimelineOf(source);
            if (timeline >= 0) _playheadMs = timeline;
        }

        double x = XOf(_playheadMs);
        Canvas.SetLeft(PlayheadBar, Math.Clamp(x - 1, 0, Math.Max(0, width - 2)));

        // 把手贴在游标线右侧（左下角那一点压在线上）；快到右边缘就贴边收住
        double handle = CursorGrip.Width > 0 ? CursorGrip.Width : 32;
        const double tip = 6;
        Canvas.SetLeft(CursorGrip, Math.Clamp(x - tip, 0, Math.Max(0, width - handle)));
    }

    // ============ 游标把手 ============

    private void CursorGrip_DragStarted(object sender, DragStartedEventArgs e)
    {
        if (_playing) Stop();

        _focusGrip = null;
        _scrubTimer.Start();
    }

    /// <summary>拖把手 = 移动游标（画面按 70ms 节流跟着走）。</summary>
    private void CursorGrip_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (_busy || _timeline.DurationMs <= 0) return;

        double width = Track.ActualWidth;
        if (width <= 0) return;

        int delta = (int)Math.Round(e.HorizontalChange * _timeline.DurationMs / width);
        if (delta == 0) return;

        _playheadMs = Math.Clamp(_playheadMs + delta, 0, _timeline.DurationMs);
        UpdatePlayhead();
        PreviewTime.Text = $"{RecordTrim.FormatSeconds(_playheadMs)} / "
            + RecordTrim.FormatSeconds(_timeline.DurationMs);
        ScrubTo(_playheadMs);
    }

    private void CursorGrip_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        _scrubTimer.Stop();
        ScrubTo(_playheadMs, immediate: true);
    }

    // ============ 抓手 ============

    private void StartGrip_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (_busy || _timeline.Pieces.Count == 0) return;

        double width = Track.ActualWidth;
        if (width <= 0) return;

        int delta = (int)Math.Round(e.HorizontalChange * _timeline.DurationMs / width);
        if (delta != 0 && !_gripPushed)
        {
            PushUndo();
            _gripPushed = true;
        }

        _timeline = _timeline.WithStart(_timeline.Pieces[0].StartMs + delta);

        _focusGrip = StartGrip;
        _playheadMs = 0;
        LayoutTrack();
        ShowGripTip(0);
        ScrubTo(0);
    }

    private void EndGrip_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (_busy || _timeline.Pieces.Count == 0) return;

        double width = Track.ActualWidth;
        if (width <= 0) return;

        int delta = (int)Math.Round(e.HorizontalChange * _timeline.DurationMs / width);
        if (delta != 0 && !_gripPushed)
        {
            PushUndo();
            _gripPushed = true;
        }

        _timeline = _timeline.WithEnd(_timeline.Pieces[^1].EndMs + delta);

        _focusGrip = EndGrip;
        _playheadMs = _timeline.DurationMs;
        LayoutTrack();
        ShowGripTip(_timeline.DurationMs);
        ScrubTo(_timeline.DurationMs);
    }

    private void Grip_DragStarted(object sender, DragStartedEventArgs e)
    {
        if (_playing) Stop();

        _gripPushed = false;
        _scrubTimer.Start();
        _focusGrip = sender as Thumb;
        ScrubTo(_focusGrip == StartGrip ? 0 : _timeline.DurationMs, immediate: true);
    }

    private void Grip_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        _scrubTimer.Stop();
        HideGripTip();
        ScrubTo(_focusGrip == StartGrip ? 0 : _timeline.DurationMs, immediate: true);
        RefreshFilmstrip();
    }

    /// <summary>拖动时在抓手上方浮出时间码（长片靠它看清落到哪一毫秒）。</summary>
    private void ShowGripTip(int timelineMs)
    {
        GripTipText.Text = RecordTrim.FormatSeconds(timelineMs);
        GripTip.Visibility = Visibility.Visible;

        double x = XOf(timelineMs);
        Canvas.SetLeft(GripTip, Math.Clamp(x - GripTip.Width / 2, 0,
            Math.Max(0, Track.ActualWidth - GripTip.Width)));
        Canvas.SetTop(GripTip, CursorLane + 3);
    }

    private void HideGripTip() => GripTip.Visibility = Visibility.Collapsed;

    // ============ 轨道上的点选 ============

    /// <summary>点一段选中它；双击顺便把游标放到那儿（移动游标主要靠上面的把手）。</summary>
    private void Track_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_busy || _timeline.DurationMs <= 0) return;

        int ms = MsAt(e.GetPosition(Track).X);

        _focusGrip = null;
        SelectPieceAt(ms);
        if (e.ClickCount == 2) Seek(ms);

        e.Handled = true;
    }

    private void SelectPieceAt(int timelineMs)
    {
        int index = _timeline.PieceIndexAt(timelineMs);
        if (index < 0) return;

        _selected = index;
        LayoutTrack();
    }
}
