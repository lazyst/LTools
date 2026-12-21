using System;
using System.Collections.Generic;
using System.Windows;

namespace LTools.Features.CapturePro;

/// <summary>像素掩码里的一条水平连续段（<see cref="X1"/> 含、<see cref="X2"/> 不含）。</summary>
internal readonly record struct OcrSpan(int Y, int X1, int X2);

/// <summary>
/// OCR 回填的像素集合：按行保存合并后的连续段，不按整张图分配布尔矩阵。
/// </summary>
/// <remarks>
/// 规划器把 quad / polygon 统一栅格化成像素中心落在多边形内的行段；同一行的并集会合并相邻段。
/// 这样矩形与任意凸 quadrilateral 走同一条路径，命中 / 渲染 / 统计只看像素集合。
/// </remarks>
internal sealed class OcrPixelRegion
{
    public static readonly OcrPixelRegion Empty = new(Array.Empty<OcrSpan>(), default, 0);

    private readonly OcrSpan[] _spans;

    private OcrPixelRegion(OcrSpan[] spans, Int32Rect bounds, int pixelCount)
    {
        _spans = spans;
        Bounds = bounds;
        PixelCount = pixelCount;
    }

    public IReadOnlyList<OcrSpan> Spans => _spans;
    public Int32Rect Bounds { get; }
    public int PixelCount { get; }
    public bool IsEmpty => _spans.Length == 0;

    /// <summary>像素中心是否在集合内。</summary>
    public bool Contains(int x, int y)
    {
        if (_spans.Length == 0 || x < Bounds.X || y < Bounds.Y ||
            x >= Bounds.X + Bounds.Width || y >= Bounds.Y + Bounds.Height)
        {
            return false;
        }

        int low = 0, high = _spans.Length;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (_spans[middle].Y < y) low = middle + 1;
            else high = middle;
        }

        for (int i = low; i < _spans.Length && _spans[i].Y == y; i++)
            if (x >= _spans[i].X1 && x < _spans[i].X2) return true;

        return false;
    }

    public static OcrPixelRegion FromPolygon(TextQuad polygon, int width, int height) =>
        FromPolygons(new[] { polygon }, width, height);

    public static OcrPixelRegion FromPolygons(IReadOnlyList<TextQuad> polygons, int width, int height)
    {
        if (width < 1 || height < 1 || polygons.Count == 0) return Empty;

        var spans = new List<OcrSpan>();
        foreach (TextQuad polygon in polygons)
        {
            if (polygon.IsEmpty) continue;
            List<Point> points = OcrPolygon.ClipToRect(polygon, width, height);
            if (points.Count < 3) continue;

            double minY = double.MaxValue, maxY = double.MinValue;
            foreach (Point p in points)
            {
                if (p.Y < minY) minY = p.Y;
                if (p.Y > maxY) maxY = p.Y;
            }

            int yStart = Math.Max(0, (int)Math.Floor(minY));
            int yEnd = Math.Min(height, (int)Math.Ceiling(maxY));
            var crossings = new List<double>(4);
            for (int y = yStart; y < yEnd; y++)
            {
                double yc = y + 0.5;
                crossings.Clear();
                for (int i = 0; i < points.Count; i++)
                {
                    Point a = points[i], b = points[(i + 1) % points.Count];
                    if ((a.Y <= yc && b.Y > yc) || (b.Y <= yc && a.Y > yc))
                    {
                        double t = (yc - a.Y) / (b.Y - a.Y);
                        crossings.Add(a.X + (b.X - a.X) * t);
                    }
                }

                if (crossings.Count < 2) continue;
                crossings.Sort();
                for (int i = 0; i + 1 < crossings.Count; i += 2)
                {
                    // 像素中心 x + 0.5 落在 [left, right) 内：x >= left - 0.5 且 x < right - 0.5。
                    int x1 = (int)Math.Ceiling(crossings[i] - 0.5);
                    int x2 = (int)Math.Ceiling(crossings[i + 1] - 0.5);
                    x1 = Math.Clamp(x1, 0, width);
                    x2 = Math.Clamp(x2, 0, width);
                    if (x2 > x1) spans.Add(new OcrSpan(y, x1, x2));
                }
            }
        }

        return Build(spans);
    }

    public static OcrPixelRegion Union(IEnumerable<OcrPixelRegion> regions)
    {
        var spans = new List<OcrSpan>();
        foreach (OcrPixelRegion region in regions)
            spans.AddRange(region._spans);
        return Build(spans);
    }

    private static OcrPixelRegion Build(List<OcrSpan> spans)
    {
        if (spans.Count == 0) return Empty;

        spans.Sort(static (a, b) =>
        {
            int byRow = a.Y.CompareTo(b.Y);
            if (byRow != 0) return byRow;
            int byStart = a.X1.CompareTo(b.X1);
            return byStart != 0 ? byStart : a.X2.CompareTo(b.X2);
        });

        var merged = new List<OcrSpan>(spans.Count);
        OcrSpan current = spans[0];
        for (int i = 1; i < spans.Count; i++)
        {
            OcrSpan next = spans[i];
            if (next.Y == current.Y && next.X1 <= current.X2)
            {
                current = current with { X2 = Math.Max(current.X2, next.X2) };
            }
            else
            {
                merged.Add(current);
                current = next;
            }
        }

        merged.Add(current);

        int left = int.MaxValue, right = int.MinValue;
        int top = int.MaxValue, bottom = int.MinValue;
        int pixels = 0;
        foreach (OcrSpan span in merged)
        {
            if (span.X2 <= span.X1) continue;
            left = Math.Min(left, span.X1);
            right = Math.Max(right, span.X2);
            top = Math.Min(top, span.Y);
            bottom = Math.Max(bottom, span.Y + 1);
            pixels += span.X2 - span.X1;
        }

        if (pixels == 0) return Empty;
        var bounds = new Int32Rect(left, top, right - left, bottom - top);
        return new OcrPixelRegion(merged.ToArray(), bounds, pixels);
    }
}

/// <summary>一行的回填规划：像素区域 + 走纯色还是模糊。</summary>
internal sealed class OcrBackfillLinePlan
{
    public OcrBackfillLinePlan(OcrTextLine line, OcrPixelRegion region, bool solid)
    {
        Line = line;
        Region = region;
        Solid = solid;
    }

    public OcrTextLine Line { get; }
    public OcrPixelRegion Region { get; }
    public bool Solid { get; }
}

/// <summary>一层文字的完整回填规划。</summary>
internal sealed class OcrBackfillPlan
{
    public OcrBackfillPlan(int width, int height, bool solidBackgroundFill,
        IReadOnlyList<OcrBackfillLinePlan> lines)
    {
        Width = width;
        Height = height;
        SolidBackgroundFill = solidBackgroundFill;
        Lines = lines;
    }

    public int Width { get; }
    public int Height { get; }
    public bool SolidBackgroundFill { get; }
    public IReadOnlyList<OcrBackfillLinePlan> Lines { get; }

    public OcrPixelRegion BlurRegion()
    {
        var regions = new List<OcrPixelRegion>();
        foreach (OcrBackfillLinePlan line in Lines)
            if (!line.Solid && !line.Region.IsEmpty) regions.Add(line.Region);
        return regions.Count == 0 ? OcrPixelRegion.Empty : OcrPixelRegion.Union(regions);
    }
}

/// <summary>四边形 / 多边形的小工具：裁剪到图像、求交、算面积与包围框。</summary>
internal static class OcrPolygon
{
    public static List<Point> ClipToRect(TextQuad quad, int width, int height)
    {
        var points = new List<Point>(quad.Points);
        if (points.Count < 3 || width < 1 || height < 1) return new List<Point>();

        points = ClipHalfPlane(points, p => p.X >= 0, (a, b) => IntersectX(a, b, 0));
        points = ClipHalfPlane(points, p => p.X <= width, (a, b) => IntersectX(a, b, width));
        points = ClipHalfPlane(points, p => p.Y >= 0, (a, b) => IntersectY(a, b, 0));
        points = ClipHalfPlane(points, p => p.Y <= height, (a, b) => IntersectY(a, b, height));
        return points.Count >= 3 ? points : new List<Point>();
    }

    public static bool IntersectsImage(TextQuad quad, int width, int height)
    {
        if (quad.IsEmpty || width < 1 || height < 1) return false;
        List<Point> clipped = ClipToRect(quad, width, height);
        return clipped.Count >= 3 && Math.Abs(Area(clipped)) > 1e-9;
    }

    public static Rect Bounds(IReadOnlyList<Point>? points)
    {
        if (points == null || points.Count == 0) return Rect.Empty;
        double left = double.MaxValue, top = double.MaxValue;
        double right = double.MinValue, bottom = double.MinValue;
        foreach (Point p in points)
        {
            if (!double.IsFinite(p.X) || !double.IsFinite(p.Y)) continue;
            left = Math.Min(left, p.X);
            top = Math.Min(top, p.Y);
            right = Math.Max(right, p.X);
            bottom = Math.Max(bottom, p.Y);
        }

        if (left > right || top > bottom) return Rect.Empty;
        return new Rect(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
    }

    private static List<Point> ClipHalfPlane(List<Point> input, Func<Point, bool> inside,
        Func<Point, Point, Point> intersect)
    {
        var output = new List<Point>(input.Count + 2);
        if (input.Count == 0) return output;

        Point previous = input[^1];
        bool previousInside = inside(previous);
        foreach (Point current in input)
        {
            bool currentInside = inside(current);
            if (currentInside)
            {
                if (!previousInside) output.Add(intersect(previous, current));
                output.Add(current);
            }
            else if (previousInside)
            {
                output.Add(intersect(previous, current));
            }

            previous = current;
            previousInside = currentInside;
        }

        return output;
    }

    private static Point IntersectX(Point a, Point b, double x)
    {
        double dx = b.X - a.X;
        if (Math.Abs(dx) < 1e-12) return new Point(x, a.Y);
        double t = (x - a.X) / dx;
        return new Point(x, a.Y + (b.Y - a.Y) * t);
    }

    private static Point IntersectY(Point a, Point b, double y)
    {
        double dy = b.Y - a.Y;
        if (Math.Abs(dy) < 1e-12) return new Point(a.X, y);
        double t = (y - a.Y) / dy;
        return new Point(a.X + (b.X - a.X) * t, y);
    }

    private static double Area(IReadOnlyList<Point> points)
    {
        double twice = 0;
        for (int i = 0; i < points.Count; i++)
        {
            Point a = points[i], b = points[(i + 1) % points.Count];
            twice += a.X * b.Y - b.X * a.Y;
        }

        return twice / 2;
    }
}

/// <summary>
/// P2 回填规划：按 Snow Shot <c>eraseQuad</c> / <c>imageEraseRegion</c> 口径把文字行变成像素区域。
/// </summary>
/// <remarks>
/// <para>
/// 外扩按源图像素（逻辑像素），与识别置信度、画布缩放和 DPR 无关：短边 × 15% 夹到 2–6 px，再 +1 px；
/// 沿四条边内法线按斜接（miter）公式偏移角点。
/// </para>
/// <para>
/// <see cref="OcrTextLine.SourceLineQuads"/> 非空的行 / 合并段：按各源行擦除，优先用对齐的
/// <see cref="OcrTextLine.SourceLineInkBounds"/> 映射回源图，无墨迹框的源行回退对应源行 quad；
/// 不再整段铺满，保留行间进度条 / 虚线引导线 / 表格线。没有源行时退化为自己的 quad 外扩。
/// </para>
/// </remarks>
internal static class OcrBackfillPlanner
{
    public const double ExpansionFraction = 0.15;
    public const double ExpansionMinimum = 2.0;
    public const double ExpansionMaximum = 6.0;
    public const double ExpansionExtra = 1.0;

    /// <summary>按上游 <c>eraseQuad</c> 外扩一个文字 quad（像素坐标，DPR 无关）。</summary>
    public static TextQuad EraseQuad(TextQuad quad)
    {
        Point[] points = quad.Points;
        if (quad.IsEmpty || !IsConvex(points)) return quad;

        double width = Math.Max(Distance(points[0], points[1]), Distance(points[3], points[2]));
        double height = Math.Max(Distance(points[0], points[3]), Distance(points[1], points[2]));
        double margin = Math.Clamp(Math.Min(width, height) * ExpansionFraction,
            ExpansionMinimum, ExpansionMaximum) + ExpansionExtra;

        Point center = quad.Center;
        var normals = new Vector[4];
        for (int side = 0; side < 4; side++)
        {
            Point a = points[side], b = points[(side + 1) & 3];
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double length = Math.Sqrt(dx * dx + dy * dy);
            if (length < 1e-9) return quad;
            var normal = new Vector(-dy / length, dx / length);
            var toCenter = new Vector(center.X - a.X, center.Y - a.Y);
            if (normal.X * toCenter.X + normal.Y * toCenter.Y > 0) normal = -normal;
            normals[side] = normal;
        }

        var expanded = new Point[4];
        for (int corner = 0; corner < 4; corner++)
        {
            Vector a = normals[(corner + 3) & 3];
            Vector b = normals[corner];
            double denominator = Math.Max(0.25, 1.0 + a.X * b.X + a.Y * b.Y);
            expanded[corner] = new Point(
                points[corner].X + (a.X + b.X) * (margin / denominator),
                points[corner].Y + (a.Y + b.Y) * (margin / denominator));
        }

        return TextQuad.FromPoints(expanded[0], expanded[1], expanded[2], expanded[3]);
    }

    public static OcrBackfillPlan Plan(IReadOnlyList<OcrTextLine> lines, int width, int height,
        bool solidBackgroundFill)
    {
        if (width < 1 || height < 1 || lines.Count == 0)
        {
            return new OcrBackfillPlan(Math.Max(0, width), Math.Max(0, height),
                solidBackgroundFill, Array.Empty<OcrBackfillLinePlan>());
        }

        var entries = new List<OcrBackfillLinePlan>(lines.Count);
        foreach (OcrTextLine line in lines)
        {
            bool solid = solidBackgroundFill || line.SmartMergeTranslation;
            OcrPixelRegion region = PlanLine(line, width, height, solid);
            entries.Add(new OcrBackfillLinePlan(line, region, solid));
        }

        return new OcrBackfillPlan(width, height, solidBackgroundFill, entries);
    }

    /// <summary>单行（或段落行）的像素区域；<paramref name="solid"/> = 纯色填充策略。</summary>
    public static OcrPixelRegion PlanLine(OcrTextLine line, int width, int height, bool solid)
    {
        if (width < 1 || height < 1) return OcrPixelRegion.Empty;

        bool hasSourceRows = line.SourceLineQuads.Count > 0;
        var polygons = new List<TextQuad>();

        if (hasSourceRows)
        {
            // 合并行 / 段落：整段 quad 只作为相交判定，不再整块铺满；逐源行按墨迹框（无则源行 quad）外扩。
            if (!OcrPolygon.IntersectsImage(line.Quad, width, height))
                return OcrPixelRegion.Empty;

            for (int i = 0; i < line.SourceLineQuads.Count; i++)
            {
                TextQuad row = line.SourceLineQuads[i];
                if (solid && !OcrPolygon.IntersectsImage(row, width, height)) continue;
                Rect ink = i < line.SourceLineInkBounds.Count ? line.SourceLineInkBounds[i] : Rect.Empty;
                polygons.Add(EraseQuad(InkBoundsQuad(row, ink)));
            }
        }
        else
        {
            if (solid && !OcrPolygon.IntersectsImage(line.Quad, width, height))
                return OcrPixelRegion.Empty;
            polygons.Add(EraseQuad(InkBoundsQuad(line.Quad, line.SourceInkBounds)));
        }

        return OcrPixelRegion.FromPolygons(polygons, width, height);
    }

    private static TextQuad InkBoundsQuad(TextQuad quad, Rect inkBounds)
    {
        if (!OcrTextLine.IsUsableInkBounds(inkBounds)) return quad;
        Size size = OcrProjection.QuadSize(quad);
        if (!(size.Width > 0) || !(size.Height > 0)) return quad;
        OcrProjection projection = OcrProjection.FromQuad(quad, size.Width, size.Height);
        Point[] corners = projection.MapRectCorners(inkBounds);
        TextQuad ink = TextQuad.FromPoints(corners);
        return ink.IsEmpty ? quad : ink;
    }

    private static bool IsConvex(Point[] points)
    {
        if (points.Length != 4) return false;
        double sign = 0;
        for (int i = 0; i < 4; i++)
        {
            Point a = points[i], b = points[(i + 1) & 3], c = points[(i + 2) & 3];
            if (!double.IsFinite(a.X) || !double.IsFinite(a.Y)) return false;
            double cross = (b.X - a.X) * (c.Y - b.Y) - (b.Y - a.Y) * (c.X - b.X);
            if (Math.Abs(cross) < 1e-12) continue;
            if (sign == 0) sign = cross;
            else if (sign * cross < 0) return false;
        }

        return sign != 0;
    }

    private static double Distance(Point a, Point b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }
}
