using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace LTools.UiKit;

/// <summary>
/// 裁剪框：在图上拖出一块矩形，<see cref="Crop"/> 用**归一化坐标**（0–1）表示。
/// </summary>
/// <remarks>
/// 归一化是为了让同一份状态在任意尺寸的预览里都对得上；真正裁剪时按原图像素换算。
/// 拖框内 = 移动，拖边 / 角 = 缩放，拖空白 = 重新框选。
/// </remarks>
public class CropBox : Control
{
    private const double Handle = 10;

    internal enum DragMode { None, Create, Move, Left, Right, Top, Bottom, TopLeft, TopRight, BottomLeft, BottomRight }

    private DragMode _mode;
    private Point _start;
    private Rect _startCrop;

    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(ImageSource), typeof(CropBox),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CropProperty = DependencyProperty.Register(
        nameof(Crop), typeof(Rect), typeof(CropBox),
        new FrameworkPropertyMetadata(new Rect(0, 0, 1, 1),
            FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
            null, CoerceCrop));

    public static readonly DependencyProperty OverlayProperty = DependencyProperty.Register(
        nameof(Overlay), typeof(Brush), typeof(CropBox),
        new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)),
            FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(
        nameof(Stroke), typeof(Brush), typeof(CropBox),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));

    public ImageSource? Source
    {
        get => (ImageSource?)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    /// <summary>归一化裁剪矩形（0–1）。</summary>
    public Rect Crop
    {
        get => (Rect)GetValue(CropProperty);
        set => SetValue(CropProperty, value);
    }

    public Brush Overlay
    {
        get => (Brush)GetValue(OverlayProperty);
        set => SetValue(OverlayProperty, value);
    }

    public Brush Stroke
    {
        get => (Brush)GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    public CropBox()
    {
        Focusable = true;
        ClipToBounds = true;
        Background = Brushes.Transparent;
        Cursor = Cursors.Cross;
    }

    private static object CoerceCrop(DependencyObject d, object baseValue)
    {
        Rect rect = (Rect)baseValue;
        double x = Math.Clamp(Math.Min(rect.Left, rect.Right), 0, 1);
        double y = Math.Clamp(Math.Min(rect.Top, rect.Bottom), 0, 1);
        double r = Math.Clamp(Math.Max(rect.Left, rect.Right), 0, 1);
        double b = Math.Clamp(Math.Max(rect.Top, rect.Bottom), 0, 1);
        return new Rect(x, y, Math.Max(0.0001, r - x), Math.Max(0.0001, b - y));
    }

    protected override void OnRender(DrawingContext dc)
    {
        var bounds = new Rect(RenderSize);
        if (bounds.Width <= 0 || bounds.Height <= 0) return;

        if (Background != null) dc.DrawRectangle(Background, null, bounds);
        if (Source == null) return;

        Rect image = ImagePreview.ImageRect(Source, bounds, Stretch.Uniform);
        dc.DrawImage(Source, image);

        Rect crop = ToScreen(Crop, image);
        var overlay = Overlay ?? Brushes.Black;

        // 四周压暗；裁剪区内保持原样。
        dc.DrawRectangle(overlay, null, new Rect(image.Left, image.Top, image.Width, Math.Max(0, crop.Top - image.Top)));
        dc.DrawRectangle(overlay, null, new Rect(image.Left, crop.Bottom, image.Width, Math.Max(0, image.Bottom - crop.Bottom)));
        dc.DrawRectangle(overlay, null, new Rect(image.Left, crop.Top, Math.Max(0, crop.Left - image.Left), crop.Height));
        dc.DrawRectangle(overlay, null, new Rect(crop.Right, crop.Top, Math.Max(0, image.Right - crop.Right), crop.Height));

        var pen = new Pen(Stroke ?? Brushes.White, 1.5);
        dc.DrawRectangle(null, pen, crop);

        var handleBrush = Stroke ?? Brushes.White;
        foreach (Point corner in Corners(crop))
            dc.DrawEllipse(handleBrush, null, corner, 3.5, 3.5);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (Source == null) return;

        Point point = e.GetPosition(this);
        Rect image = ImagePreview.ImageRect(Source, new Rect(RenderSize), Stretch.Uniform);
        if (!image.Contains(point)) return;

        _mode = HitTestCrop(point, ToScreen(Crop, image), image);
        _start = ClampToImage(point, image);
        _startCrop = Crop;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_mode == DragMode.None) return;
        if (e.LeftButton != MouseButtonState.Pressed) { EndDrag(); return; }

        Rect image = ImagePreview.ImageRect(Source!, new Rect(RenderSize), Stretch.Uniform);
        Point point = ClampToImage(e.GetPosition(this), image);
        double nx = (point.X - image.Left) / image.Width;
        double ny = (point.Y - image.Top) / image.Height;
        double sx = (_start.X - image.Left) / image.Width;
        double sy = (_start.Y - image.Top) / image.Height;
        double dx = nx - sx, dy = ny - sy;

        switch (_mode)
        {
            case DragMode.Create:
            case DragMode.Left:
            case DragMode.Right:
            case DragMode.Top:
            case DragMode.Bottom:
            case DragMode.TopLeft:
            case DragMode.TopRight:
            case DragMode.BottomLeft:
            case DragMode.BottomRight:
                Crop = new Rect(Math.Min(sx, nx), Math.Min(sy, ny), Math.Abs(dx), Math.Abs(dy));
                break;

            case DragMode.Move:
                double x = Math.Clamp(_startCrop.X + dx, 0, 1 - _startCrop.Width);
                double y = Math.Clamp(_startCrop.Y + dy, 0, 1 - _startCrop.Height);
                Crop = new Rect(x, y, _startCrop.Width, _startCrop.Height);
                break;
        }

        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_mode == DragMode.None) return;
        EndDrag();
        e.Handled = true;
    }

    private void EndDrag()
    {
        _mode = DragMode.None;
        if (IsMouseCaptured) ReleaseMouseCapture();
    }

    internal static DragMode HitTestCrop(Point point, Rect crop, Rect image)
    {
        bool left = Math.Abs(point.X - crop.Left) <= Handle;
        bool right = Math.Abs(point.X - crop.Right) <= Handle;
        bool top = Math.Abs(point.Y - crop.Top) <= Handle;
        bool bottom = Math.Abs(point.Y - crop.Bottom) <= Handle;

        if (left && top) return DragMode.TopLeft;
        if (right && top) return DragMode.TopRight;
        if (left && bottom) return DragMode.BottomLeft;
        if (right && bottom) return DragMode.BottomRight;
        if (left) return DragMode.Left;
        if (right) return DragMode.Right;
        if (top) return DragMode.Top;
        if (bottom) return DragMode.Bottom;

        // 整图裁剪没有可移动的余量：点里面也按「重新框选」，否则第一次拖拽永远没反应。
        if (crop.Contains(point) && (crop.Width < image.Width * 0.999 || crop.Height < image.Height * 0.999))
            return DragMode.Move;

        return DragMode.Create;
    }

    private static Point ClampToImage(Point point, Rect image) =>
        new(Math.Clamp(point.X, image.Left, image.Right),
            Math.Clamp(point.Y, image.Top, image.Bottom));

    private static Rect ToScreen(Rect normalized, Rect image) => new(
        image.Left + normalized.X * image.Width,
        image.Top + normalized.Y * image.Height,
        normalized.Width * image.Width,
        normalized.Height * image.Height);

    private static IEnumerable<Point> Corners(Rect rect) => new[]
    {
        rect.TopLeft, rect.TopRight, rect.BottomLeft, rect.BottomRight,
    };
}
