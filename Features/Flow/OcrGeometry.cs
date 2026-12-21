using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace LTools.Features;

/// <summary>OCR 文字方向：由几何或引擎给出；系统 OCR 只有轴对齐矩形，恒为 <see cref="Unknown"/>。</summary>
internal enum OcrTextDirection
{
    /// <summary>方向未知（系统 OCR 或无法可靠判定的近似方形框）。</summary>
    Unknown,

    /// <summary>横排（长边沿水平方向）。</summary>
    Horizontal,

    /// <summary>竖排（长边沿竖直方向）。</summary>
    Vertical,
}

/// <summary>
/// 四边文字四边形：源图像素坐标下的唯一几何真值，顺时针、点序稳定。
/// AABB（<see cref="Bounds"/> / <see cref="PixelBounds"/>）只按需派生，不作为存储字段。
/// </summary>
internal readonly record struct TextQuad(
    Point TopLeft, Point TopRight, Point BottomRight, Point BottomLeft)
{
    /// <summary>空四边形（四点全在原点）。</summary>
    public static TextQuad Empty => new(default, default, default, default);

    /// <summary>从轴对齐矩形构造（左上、右上、右下、左下）。</summary>
    public static TextQuad FromRect(double x, double y, double width, double height)
    {
        if (!(width > 0) || !(height > 0) ||
            !double.IsFinite(x) || !double.IsFinite(y) ||
            !double.IsFinite(width) || !double.IsFinite(height))
        {
            return Empty;
        }

        return new TextQuad(
            new Point(x, y),
            new Point(x + width, y),
            new Point(x + width, y + height),
            new Point(x, y + height));
    }

    /// <summary>从整数像素矩形构造。</summary>
    public static TextQuad FromRect(Int32Rect rect) => FromRect(rect.X, rect.Y, rect.Width, rect.Height);

    /// <summary>从任意外接矩形构造。</summary>
    public static TextQuad FromBounds(Rect bounds) => FromRect(bounds.X, bounds.Y, bounds.Width, bounds.Height);

    /// <summary>
    /// 从四点构造：丢弃非有限值、规范成顺时针，并按 x 分左右、各侧按 y 定上下
    /// （照 Snow Shot <c>order_clockwise</c>），得到稳定的 <c>[TL,TR,BR,BL]</c>。
    /// </summary>
    public static TextQuad FromPoints(Point a, Point b, Point c, Point d)
    {
        if (!IsFinite(a) || !IsFinite(b) || !IsFinite(c) || !IsFinite(d)) return Empty;
        return Normalize(a, b, c, d);
    }

    /// <summary>四点列表（不足四个返回空四边形）。</summary>
    public static TextQuad FromPoints(IReadOnlyList<Point>? points)
    {
        if (points == null || points.Count < 4) return Empty;
        return FromPoints(points[0], points[1], points[2], points[3]);
    }

    public bool IsEmpty => Math.Abs(SignedArea(TopLeft, TopRight, BottomRight, BottomLeft)) < 1e-9;

    /// <summary>四个顶点（顺时针顺序：左上、右上、右下、左下，起点已规范化）。</summary>
    public Point[] Points => new[] { TopLeft, TopRight, BottomRight, BottomLeft };

    /// <summary>派生轴对齐外接框（浮点，不裁剪）。</summary>
    public Rect Bounds
    {
        get
        {
            double left = Math.Min(Math.Min(TopLeft.X, TopRight.X), Math.Min(BottomRight.X, BottomLeft.X));
            double top = Math.Min(Math.Min(TopLeft.Y, TopRight.Y), Math.Min(BottomRight.Y, BottomLeft.Y));
            double right = Math.Max(Math.Max(TopLeft.X, TopRight.X), Math.Max(BottomRight.X, BottomLeft.X));
            double bottom = Math.Max(Math.Max(TopLeft.Y, TopRight.Y), Math.Max(BottomRight.Y, BottomLeft.Y));
            if (!double.IsFinite(left) || !double.IsFinite(top) || !double.IsFinite(right) || !double.IsFinite(bottom))
                return Rect.Empty;
            return new Rect(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
        }
    }

    /// <summary>派生整数像素外接框：左上向下取整、右下向上取整；空框返回 0 尺寸。</summary>
    public Int32Rect PixelBounds
    {
        get
        {
            Rect bounds = Bounds;
            if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0) return new Int32Rect(0, 0, 0, 0);

            int left = (int)Math.Floor(bounds.Left);
            int top = (int)Math.Floor(bounds.Top);
            int right = (int)Math.Ceiling(bounds.Right);
            int bottom = (int)Math.Ceiling(bounds.Bottom);
            return new Int32Rect(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
        }
    }

    /// <summary>四顶点重心。</summary>
    public Point Center => new(
        (TopLeft.X + TopRight.X + BottomRight.X + BottomLeft.X) / 4,
        (TopLeft.Y + TopRight.Y + BottomRight.Y + BottomLeft.Y) / 4);

    /// <summary>方向：长边沿水平为横排，沿竖直为竖排；近似方形或退化返回未知。</summary>
    public OcrTextDirection Direction
    {
        get
        {
            if (IsEmpty) return OcrTextDirection.Unknown;
            (double horizontal, double vertical) = AxisSpans();
            double max = Math.Max(horizontal, vertical);
            double min = Math.Min(horizontal, vertical);
            if (max < 1e-6 || max <= min * 1.05) return OcrTextDirection.Unknown;
            // 稳定起点会随旋转角换到最上角，长边对可能落在任意一组对边上；按长轴与水平线的夹角判方向。
            return Math.Abs(AngleDegrees) <= 45 ? OcrTextDirection.Horizontal : OcrTextDirection.Vertical;
        }
    }

    /// <summary>
    /// 主轴相对水平方向的夹角（度，范围约 -90..90）：横排取水平边，竖排取竖直边。
    /// </summary>
    public double AngleDegrees
    {
        get
        {
            if (IsEmpty) return 0;
            (double horizontal, double vertical) = AxisSpans();
            Point a, b;
            if (horizontal >= vertical)
            {
                a = TopLeft;
                b = TopRight;
                if (b.X < a.X) (a, b) = (b, a);
            }
            else
            {
                a = TopRight;
                b = BottomRight;
                if (b.Y < a.Y) (a, b) = (b, a);
            }

            double angle = Math.Atan2(b.Y - a.Y, b.X - a.X) * 180.0 / Math.PI;
            if (angle > 90) angle -= 180;
            if (angle <= -90) angle += 180;
            return angle;
        }
    }

    /// <summary>点是否在四边形内（含边界；按顺时针对每条边做同侧判定）。</summary>
    public bool Contains(Point point)
    {
        if (IsEmpty || !IsFinite(point)) return false;
        Point[] p = Points;
        const double epsilon = 1e-7;
        for (int i = 0; i < 4; i++)
        {
            Point a = p[i], b = p[(i + 1) % 4];
            double cross = (b.X - a.X) * (point.Y - a.Y) - (b.Y - a.Y) * (point.X - a.X);
            if (cross < -epsilon) return false;
        }

        return true;
    }

    /// <summary>像素中心是否落在四边形内（用于调色板排除文字区域）。</summary>
    public bool ContainsPixel(int x, int y) => Contains(new Point(x + 0.5, y + 0.5));

    /// <summary>
    /// 四个顶点逐点夹进 [0,width] × [0,height]，再重新规范化。
    /// 与 Snow Shot 的 <c>source_quad</c> 边界口径一致。
    /// </summary>
    public TextQuad Clamp(double width, double height)
    {
        if (IsEmpty || !(width >= 0) || !(height >= 0) ||
            !double.IsFinite(width) || !double.IsFinite(height))
        {
            return Empty;
        }

        Point ClampPoint(Point p) =>
            new(Math.Clamp(p.X, 0, width), Math.Clamp(p.Y, 0, height));

        return FromPoints(ClampPoint(TopLeft), ClampPoint(TopRight),
            ClampPoint(BottomRight), ClampPoint(BottomLeft));
    }

    /// <summary>把某条边夹进图像边界（坐标单位同源图）。</summary>
    public TextQuad Clamp(int width, int height) => Clamp((double)width, height);

    /// <summary>按四边双线性坐标（u 从左边到右边，v 从上边到下边）取点。</summary>
    public Point PointAt(double u, double v)
    {
        double x0 = TopLeft.X + (TopRight.X - TopLeft.X) * u;
        double y0 = TopLeft.Y + (TopRight.Y - TopLeft.Y) * u;
        double x1 = BottomLeft.X + (BottomRight.X - BottomLeft.X) * u;
        double y1 = BottomLeft.Y + (BottomRight.Y - BottomLeft.Y) * u;
        return new Point(x0 + (x1 - x0) * v, y0 + (y1 - y0) * v);
    }

    /// <summary>沿某条边取点（edge: 0 上边、1 右边、2 下边、3 左边）。</summary>
    public Point EdgePoint(int edge, double t)
    {
        Point[] p = Points;
        Point a = p[edge & 3], b = p[(edge + 1) & 3];
        return new Point(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
    }

    /// <summary>某条边朝内的单位法向量（从边中点指向四边形中心）。</summary>
    public Vector InwardNormal(int edge)
    {
        Point[] p = Points;
        Point a = p[edge & 3], b = p[(edge + 1) & 3];
        Point mid = new((a.X + b.X) / 2, (a.Y + b.Y) / 2);
        Point c = Center;
        double dx = c.X - mid.X, dy = c.Y - mid.Y;
        double length = Math.Sqrt(dx * dx + dy * dy);
        return length > 1e-9 ? new Vector(dx / length, dy / length) : new Vector(0, 0);
    }

    private (double Horizontal, double Vertical) AxisSpans()
    {
        double h1 = Distance(TopLeft, TopRight);
        double h2 = Distance(BottomLeft, BottomRight);
        double v1 = Distance(TopRight, BottomRight);
        double v2 = Distance(TopLeft, BottomLeft);
        return ((h1 + h2) / 2, (v1 + v2) / 2);
    }

    private static double Distance(Point a, Point b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private static bool IsFinite(Point p) => double.IsFinite(p.X) && double.IsFinite(p.Y);

    private static double SignedArea(Point a, Point b, Point c, Point d) =>
        a.X * b.Y - b.X * a.Y +
        b.X * c.Y - c.X * b.Y +
        c.X * d.Y - d.X * c.Y +
        d.X * a.Y - a.X * d.Y;

    private static TextQuad Normalize(Point a, Point b, Point c, Point d)
    {
        // Snow Shot order_clockwise：按 x 分左右两对，各对按 y 定上下。
        // 不能取「最小 Y 点」作起点——轻微上扬时右上角 Y 更小会把 quad 旋转 90°。
        Point[] points = { a, b, c, d };
        // 稳定排序（OrderBy 稳定，与 Rust slice::sort_by 一致）：x 相同保留输入顺序。
        Point[] sorted = points.OrderBy(point => point.X).ToArray();
        Point topLeft = sorted[0], bottomLeft = sorted[1];
        Point topRight = sorted[2], bottomRight = sorted[3];
        if (topLeft.Y > bottomLeft.Y) (topLeft, bottomLeft) = (bottomLeft, topLeft);
        if (topRight.Y > bottomRight.Y) (topRight, bottomRight) = (bottomRight, topRight);
        return new TextQuad(topLeft, topRight, bottomRight, bottomLeft);
    }
}

/// <summary>
/// 检测行几何：移植 Snow Shot v1.9.2 <c>prepareDetectedLineGeometry</c> / <c>alignSmallTilts</c>。
/// 只处理源图坐标下的近水平 / 近竖直小倾角行；检测框被图像边界裁过、透视畸变或倾角过大的行保持原样。
/// </summary>
internal static class OcrLineGeometry
{
    private const double VerticalAspectRatio = 1.5;

    private sealed class DetectedLine
    {
        public int Index;
        public Point Center;
        public double Length;
        public double Thickness;
        public double Drift;
        public double Angle;
        public bool Vertical;

        public bool CanAlign =>
            Drift != 0 && Math.Abs(Angle) <= 5.0 &&
            Math.Abs(Drift) <= Math.Clamp(0.2 * Thickness, 2.0, 5.0);
    }

    private sealed class Votes
    {
        public int Aligned;
        public int Total;

        public void Count(DetectedLine line, int weight = 1)
        {
            if (Math.Abs(line.Angle) <= 0.6 && Math.Abs(line.Drift) <= 1.0)
                Aligned += weight;
            Total += weight;
        }

        public bool MostlyAligned => Aligned * 3 >= Total * 2;

        public Votes Clone() => new() { Aligned = Aligned, Total = Total };
    }

    /// <summary>
    /// 对一批源图坐标 quad 做小倾角拉平，返回新数组；方向 / 尺寸以 Snow Shot 同口径计算。
    /// 输入 quad 应在 [0,width]×[0,height] 内（贴边 / 越界行不参与，避免裁切后每边角度不同）。
    /// </summary>
    public static TextQuad[] PrepareDetectedLineGeometry(IReadOnlyList<TextQuad> quads, int width, int height)
    {
        var result = new TextQuad[quads.Count];
        for (int i = 0; i < quads.Count; i++) result[i] = quads[i];
        if (quads.Count == 0 || width <= 0 || height <= 0) return result;

        var rows = new List<DetectedLine>();
        var columns = new List<DetectedLine>();
        for (int i = 0; i < result.Length; i++)
        {
            DetectedLine? measured = MeasureLine(i, result[i], width, height);
            if (measured == null) continue;
            (measured.Vertical ? columns : rows).Add(measured);
        }

        AlignSmallTilts(result, rows, width, height);
        AlignSmallTilts(result, columns, width, height);
        return result;
    }

    private static DetectedLine? MeasureLine(int index, TextQuad quad, int width, int height)
    {
        Point[] p = quad.Points;
        foreach (Point point in p)
        {
            // 被图像边界裁过的检测框每条边角度可能不同，不能拿来当同一行证据。
            if (!(point.X > 0 && point.X < width && point.Y > 0 && point.Y < height)) return null;
        }

        Point top = new(p[1].X - p[0].X, p[1].Y - p[0].Y);
        Point bottom = new(p[2].X - p[3].X, p[2].Y - p[3].Y);
        Point right = new((top.X + bottom.X) / 2, (top.Y + bottom.Y) / 2);
        Point down = new((p[2].X + p[3].X - p[0].X - p[1].X) / 2,
            (p[2].Y + p[3].Y - p[0].Y - p[1].Y) / 2);
        double edgeWidth = Hypot(right);
        double edgeHeight = Hypot(down);
        bool vertical = edgeHeight >= VerticalAspectRatio * edgeWidth;
        double length = vertical ? edgeHeight : edgeWidth;
        double thickness = vertical ? edgeWidth : edgeHeight;
        if (right.X <= 0 || down.Y <= 0 || thickness < 1 || length < 1.2 * thickness ||
            Distance(top, bottom) > 2 ||
            Math.Abs(right.X * down.X + right.Y * down.Y) > 2 * length)
        {
            return null;
        }

        double drift = vertical ? down.X : right.Y;
        double advance = vertical ? down.Y : right.X;
        if (Math.Abs(drift) >= advance) return null;
        return new DetectedLine
        {
            Index = index,
            Center = new Point((p[0].X + p[1].X + p[2].X + p[3].X) / 4,
                (p[0].Y + p[1].Y + p[2].Y + p[3].Y) / 4),
            Length = length,
            Thickness = thickness,
            Drift = drift,
            Angle = Math.Atan2(drift, advance) * 180.0 / Math.PI,
            Vertical = vertical,
        };
    }

    private static void AlignSmallTilts(TextQuad[] quads, List<DetectedLine> peers, int width, int height)
    {
        bool anyAlignable = false;
        foreach (DetectedLine line in peers)
            if (line.CanAlign) { anyAlignable = true; break; }
        if (!anyAlignable) return;

        var thicknesses = new List<double>(peers.Count);
        var page = new Votes();
        foreach (DetectedLine line in peers)
        {
            thicknesses.Add(line.Thickness);
            if (line.Length >= 3 * line.Thickness) page.Count(line);
        }

        // nth_element(begin + size/2)：偶数取上中位数。
        thicknesses.Sort();
        double medianThickness = thicknesses[thicknesses.Count / 2];
        double cellSize = Math.Max(16.0, 3 * medianThickness);
        (int X, int Y) CellFor(Point center) =>
            ((int)(center.X / cellSize), (int)(center.Y / cellSize));

        var cells = new Dictionary<(int X, int Y), Votes>();
        foreach (DetectedLine line in peers)
        {
            if (line.Length < 2 * line.Thickness) continue;
            (int X, int Y) cell = CellFor(line.Center);
            if (!cells.TryGetValue(cell, out Votes? votes))
            {
                votes = new Votes();
                cells[cell] = votes;
            }
            votes.Count(line);
        }

        foreach (DetectedLine line in peers)
        {
            if (!line.CanAlign) continue;
            (int X, int Y) cell = CellFor(line.Center);
            var local = new Votes();
            for (int y = -1; y <= 1; y++)
            {
                for (int x = -1; x <= 1; x++)
                {
                    if (!cells.TryGetValue((cell.X + x, cell.Y + y), out Votes? votes)) continue;
                    local.Aligned += votes.Aligned;
                    local.Total += votes.Total;
                }
            }

            // 排除自己的投票；先信邻域，邻域无证据再看全页。
            if (line.Length >= 2 * line.Thickness) local.Count(line, -1);
            if (local.Total == 0)
            {
                local = page.Clone();
                if (line.Length >= 3 * line.Thickness) local.Count(line, -1);
                if (local.Total < 3) local = new Votes();
            }

            if (local.Total == 0)
            {
                // 窄碎片（如折行后的两字母后缀）需要独立证据，不靠页面兜底。
                if (Math.Abs(line.Drift) > 2.0 || line.Length < 1.5 * line.Thickness) continue;
            }
            else if (!local.MostlyAligned)
            {
                continue;
            }

            double w = line.Length, h = line.Thickness;
            if (line.Vertical) (w, h) = (h, w);
            Rect level = new(line.Center.X - w / 2, line.Center.Y - h / 2, w, h);
            if (level.Left < 0 || level.Top < 0 || level.Right > width || level.Bottom > height) continue;
            quads[line.Index] = new TextQuad(
                new Point(level.Left, level.Top), new Point(level.Right, level.Top),
                new Point(level.Right, level.Bottom), new Point(level.Left, level.Bottom));
        }
    }

    private static double Hypot(Point v) => Math.Sqrt(v.X * v.X + v.Y * v.Y);

    private static double Distance(Point a, Point b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }
}
