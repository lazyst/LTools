using System;
using System.Windows;

namespace LTools.Features.CapturePro;

/// <summary>
/// OCR 画布的唯一坐标换算口径：
/// 文档坐标 = 源图像素（文字层 / 排版计划 / 选区模型都在这一层）；
/// 画布坐标 = 画布局部 DIP（源图像素 × <see cref="Zoom"/>，不含滚动与 RenderTransform）；
/// 物理坐标 = 屏幕物理像素（DIP × DPR，另加画布在窗口 / 屏幕上的 DIP 原点）。
/// 命中、绘制、选区高亮、复制与真鼠标注入都走这里，不允许各算一套。
/// </summary>
internal static class OcrCanvasCoordinates
{
    public const double MinimumZoom = 0.05;
    public const double MaximumZoom = 8.0;

    public static double SafeZoom(double zoom) =>
        double.IsFinite(zoom) && zoom > 0.0001 ? zoom : 1.0;

    public static double SafeDpr(double dpr) =>
        double.IsFinite(dpr) && dpr > 0 ? dpr : 1.0;

    /// <summary>源图像素（文档坐标）→ 画布局部 DIP。</summary>
    public static Point DocumentToCanvas(Point document, double zoom)
    {
        double scale = SafeZoom(zoom);
        return new Point(document.X * scale, document.Y * scale);
    }

    /// <summary>画布局部 DIP → 源图像素（文档坐标）。</summary>
    public static Point CanvasToDocument(Point canvas, double zoom)
    {
        double scale = SafeZoom(zoom);
        return new Point(canvas.X / scale, canvas.Y / scale);
    }

    public static Rect DocumentToCanvas(Rect document, double zoom)
    {
        Point topLeft = DocumentToCanvas(document.TopLeft, zoom);
        Point bottomRight = DocumentToCanvas(document.BottomRight, zoom);
        return new Rect(topLeft.X, topLeft.Y, Math.Max(0, bottomRight.X - topLeft.X),
            Math.Max(0, bottomRight.Y - topLeft.Y));
    }

    public static Rect CanvasToDocument(Rect canvas, double zoom)
    {
        Point topLeft = CanvasToDocument(canvas.TopLeft, zoom);
        Point bottomRight = CanvasToDocument(canvas.BottomRight, zoom);
        return new Rect(topLeft.X, topLeft.Y, Math.Max(0, bottomRight.X - topLeft.X),
            Math.Max(0, bottomRight.Y - topLeft.Y));
    }

    /// <summary>DIP → 屏幕物理像素（不含窗口 / 画布原点）。</summary>
    public static Point DipToPhysical(Point dip, double dpr)
    {
        double scale = SafeDpr(dpr);
        return new Point(dip.X * scale, dip.Y * scale);
    }

    /// <summary>屏幕物理像素 → DIP（不含窗口 / 画布原点）。</summary>
    public static Point PhysicalToDip(Point physical, double dpr)
    {
        double scale = SafeDpr(dpr);
        return new Point(physical.X / scale, physical.Y / scale);
    }

    /// <summary>屏幕物理像素 → 画布局部 DIP；<paramref name="canvasOriginDip"/> 是画布左上角在 DIP 坐标系的位置。</summary>
    public static Point PhysicalToCanvas(Point physical, double dpr, Point canvasOriginDip)
    {
        Point dip = PhysicalToDip(physical, dpr);
        return new Point(dip.X - canvasOriginDip.X, dip.Y - canvasOriginDip.Y);
    }

    /// <summary>画布局部 DIP → 屏幕物理像素；<paramref name="canvasOriginDip"/> 同上。</summary>
    public static Point CanvasToPhysical(Point canvas, double dpr, Point canvasOriginDip)
    {
        Point dip = new(canvas.X + canvasOriginDip.X, canvas.Y + canvasOriginDip.Y);
        return DipToPhysical(dip, dpr);
    }

    /// <summary>屏幕物理像素 → 源图像素（文档坐标）。</summary>
    public static Point PhysicalToDocument(Point physical, double dpr, double zoom, Point canvasOriginDip) =>
        CanvasToDocument(PhysicalToCanvas(physical, dpr, canvasOriginDip), zoom);

    /// <summary>源图像素（文档坐标）→ 屏幕物理像素。</summary>
    public static Point DocumentToPhysical(Point document, double dpr, double zoom, Point canvasOriginDip) =>
        CanvasToPhysical(DocumentToCanvas(document, zoom), dpr, canvasOriginDip);
}
