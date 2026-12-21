using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using LTools.Features.CapturePro;

namespace LTools.Views.CapturePro;

/// <summary>
/// P3 的 WPF 排版适配与绘制：真实字体度量注入纯逻辑引擎 <see cref="OcrTypographyEngine"/>，
/// 绘制走字形轮廓几何 + 投影矩阵（支持旋转、竖排、四边投影），不再调用 <c>DrawText</c> 或框内裁剪。
/// </summary>
/// <remarks>
/// <para>
/// 字体族带中英文 fallback（<see cref="FontFamilyName"/>），合成结果与源行颜色 / 段落代表色由
/// <see cref="OcrTextLine"/>（P2）提供；字形几何与投影几何按文本 / 字号 / 字距 / 投影做 LRU 缓存，
/// 布局计划只依赖源图像素坐标，设备缩放 / DPR 只改变绘制变换，不改变断行与字号。
/// </para>
/// </remarks>
internal static class OcrTextPaint
{
    /// <summary>中英文混排字体族（不写死单一字体；缺字由 WPF 继续 fallback）。</summary>
    public const string FontFamilyName =
        "Microsoft YaHei UI, Microsoft YaHei, Segoe UI, SimSun, Arial Unicode MS, Arial";

    private static readonly FontFamily Family = new(FontFamilyName);
    private static readonly Typeface Face = new(Family, FontStyles.Normal, FontWeights.Normal,
        FontStretches.Normal);

    private static readonly OcrLruCache<(string Text, double Size, double Spacing), Geometry> GlyphCache =
        new(256);

    private static readonly OcrLruCache<ProjectedKey, Geometry> ProjectedCache = new(384);

    private static readonly Dictionary<Rgb, SolidColorBrush> BrushCache = new();

    private static readonly WpfMeasurer Wpf = new();

    /// <summary>注入纯逻辑排版引擎的真实度量实现。</summary>
    public static IOcrTextMeasurer Measurer => Wpf;

    public static int GeometryCacheHits => (int)GlyphCache.Hits + (int)ProjectedCache.Hits;

    public static int GeometryCacheMisses => (int)GlyphCache.Misses + (int)ProjectedCache.Misses;

    public static int GeometryCacheCount => GlyphCache.Count + ProjectedCache.Count;

    public static void ClearGeometryCache()
    {
        GlyphCache.Clear();
        ProjectedCache.Clear();
    }

    /// <summary>按当前行内容 / 几何 / 原文或译文标记生成排版计划（全计划在源图像素下，不依赖 DPR / 缩放）。</summary>
    public static OcrLayoutPlan Plan(string content, OcrTextLine line, bool translated,
        OcrLayoutOptions? options = null) =>
        OcrTypographyEngine.Plan(content ?? "", line, Measurer,
            options ?? new OcrLayoutOptions { Translated = translated });

    public static OcrLayoutPlan Plan(string content, OcrTextLine line, bool translated,
        double imageWidth, double imageHeight, IReadOnlyList<Rect>? avoid = null,
        bool? isParagraph = null) =>
        Plan(content, line, translated, new OcrLayoutOptions
        {
            Translated = translated,
            ImageWidth = imageWidth,
            ImageHeight = imageHeight,
            AvoidRects = avoid,
            IsParagraph = isParagraph,
        });

    /// <summary>画一个排版计划：每行取字形轮廓几何，套该行投影矩阵后填当前颜色。</summary>
    public static void Paint(DrawingContext dc, OcrLayoutPlan? plan)
    {
        if (plan == null) return;
        foreach (OcrLayoutLine row in plan.Lines)
        {
            if (string.IsNullOrEmpty(row.Text)) continue;
            Geometry geometry = ProjectedGeometry(row);
            if (geometry == null || geometry.IsEmpty()) continue;
            dc.DrawGeometry(Brush(row.TextColor), null, geometry);
        }
    }

    /// <summary>反向文字遮罩：整块铺遮罩色，按排版计划每行占用框挖空（屏幕 / 导出共用）。</summary>
    public static Geometry HighlightGeometry(IEnumerable<OcrLayoutPlan> plans, Rect bounds)
    {
        var geometry = new GeometryGroup { FillRule = FillRule.EvenOdd };
        geometry.Children.Add(new RectangleGeometry(bounds));
        foreach (OcrLayoutPlan plan in plans)
        {
            foreach (OcrLayoutLine row in plan.Lines)
            {
                if (string.IsNullOrEmpty(row.Text)) continue;
                geometry.Children.Add(RowRectGeometry(row, new Rect(0, 0, Math.Max(1, row.Width),
                    Math.Max(1, row.Height))));
            }
        }

        geometry.Freeze();
        return geometry;
    }

    /// <summary>把一个行内局部矩形（字符范围 / 光标）映射成源图坐标系下的闭合几何。</summary>
    public static Geometry RowRectGeometry(OcrLayoutLine row, Rect localRect)
    {
        Point[] points = row.Transform.MapRectCorners(localRect);
        var geometry = new StreamGeometry();
        using (StreamGeometryContext context = geometry.Open())
        {
            context.BeginFigure(points[0], true, true);
            context.PolyLineTo(new[] { points[1], points[2], points[3] }, true, true);
        }

        geometry.Freeze();
        return geometry;
    }

    /// <summary>行内局部矩形映射到源图后的 AABB（选区 / 标注范围用）。</summary>
    public static Rect RowRectBounds(OcrLayoutLine row, Rect localRect) =>
        row.Transform.BoundsOf(localRect);

    /// <summary>字色 / 底色用的画刷（冻结并缓存，绘制时不再新建）。</summary>
    public static Brush Brush(Rgb color)
    {
        if (BrushCache.TryGetValue(color, out SolidColorBrush? cached)) return cached;
        var brush = new SolidColorBrush(color.ToColor());
        brush.Freeze();
        BrushCache[color] = brush;
        return brush;
    }

    public static FormattedText Create(string content, double size, double pixelsPerDip) =>
        new(content ?? "", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face,
            Math.Max(1, size), Brushes.Black, pixelsPerDip <= 0 ? 1 : pixelsPerDip);

    private readonly record struct ProjectedKey(
        string Text, double Size, double Spacing,
        double M11, double M12, double M13,
        double M21, double M22, double M23,
        double M31, double M32, double M33);

    private static Geometry ProjectedGeometry(OcrLayoutLine row)
    {
        OcrProjection transform = row.Transform;
        var key = new ProjectedKey(row.Text, row.FontSize, row.LetterSpacing,
            transform.M11, transform.M12, transform.M13,
            transform.M21, transform.M22, transform.M23,
            transform.M31, transform.M32, transform.M33);
        return ProjectedCache.GetOrAdd(key, _ => BuildProjectedGeometry(row.Text, row.FontSize,
            row.LetterSpacing, transform));
    }

    private static Geometry BuildProjectedGeometry(string text, double fontSize, double letterSpacing,
        OcrProjection projection)
    {
        Geometry baseGeometry = BaseGeometry(text, fontSize, letterSpacing);
        if (baseGeometry == null || baseGeometry.IsEmpty()) return Geometry.Empty;
        if (projection.IsAffine)
        {
            var group = new GeometryGroup();
            group.Children.Add(baseGeometry);
            group.Transform = new MatrixTransform(new Matrix(projection.M11, projection.M12,
                projection.M21, projection.M22, projection.M13, projection.M23));
            group.Freeze();
            return group;
        }

        return ProjectPerspective(baseGeometry, projection);
    }

    private static Geometry BaseGeometry(string text, double fontSize, double letterSpacing)
    {
        fontSize = Math.Max(1, fontSize);
        var key = (text, fontSize, Math.Round(letterSpacing, 4));
        return GlyphCache.GetOrAdd(key, _ => BuildBaseGeometry(text, fontSize, letterSpacing));
    }

    private static Geometry BuildBaseGeometry(string text, double fontSize, double letterSpacing)
    {
        if (string.IsNullOrWhiteSpace(text)) return Geometry.Empty;
        if (Math.Abs(letterSpacing) < 0.01)
        {
            FormattedText formatted = Create(text, fontSize, 1.0);
            Geometry? geometry = formatted.BuildGeometry(new Point(0, 0));
            if (geometry == null || geometry.IsEmpty()) return Geometry.Empty;
            if (geometry.CanFreeze) geometry.Freeze();
            return geometry;
        }

        var group = new GeometryGroup { FillRule = FillRule.Nonzero };
        List<int> boundaries = OcrTypographyEngine.GraphemeBoundaries(text);
        double x = 0;
        for (int i = 1; i < boundaries.Count; i++)
        {
            string grapheme = text[boundaries[i - 1]..boundaries[i]];
            FormattedText formatted = Create(grapheme, fontSize, 1.0);
            Geometry? piece = formatted.BuildGeometry(new Point(x, 0));
            if (piece != null && !piece.IsEmpty())
            {
                if (piece.CanFreeze) piece.Freeze();
                group.Children.Add(piece);
            }

            x += formatted.WidthIncludingTrailingWhitespace + letterSpacing;
        }

        if (group.Children.Count == 0) return Geometry.Empty;
        group.Freeze();
        return group;
    }

    /// <summary>四边投影（非仿射）：把字形几何展平后逐点套 3×3 单应矩阵，再组成填充路径。</summary>
    private static Geometry ProjectPerspective(Geometry source, OcrProjection projection)
    {
        PathGeometry flat = source.GetFlattenedPathGeometry(0.12, ToleranceType.Absolute);
        var result = new PathGeometry { FillRule = flat.FillRule };
        foreach (PathFigure figure in flat.Figures)
        {
            var mapped = new PathFigure
            {
                StartPoint = projection.Map(figure.StartPoint),
                IsClosed = figure.IsClosed,
                IsFilled = figure.IsFilled,
            };
            foreach (PathSegment segment in figure.Segments)
            {
                switch (segment)
                {
                    case LineSegment line:
                        mapped.Segments.Add(new LineSegment(projection.Map(line.Point), line.IsStroked));
                        break;
                    case PolyLineSegment polyLine:
                        mapped.Segments.Add(new PolyLineSegment(
                            polyLine.Points.Select(projection.Map), polyLine.IsStroked));
                        break;
                    case BezierSegment bezier:
                        mapped.Segments.Add(new BezierSegment(projection.Map(bezier.Point1),
                            projection.Map(bezier.Point2), projection.Map(bezier.Point3),
                            bezier.IsStroked));
                        break;
                    case PolyBezierSegment polyBezier:
                        mapped.Segments.Add(new PolyBezierSegment(
                            polyBezier.Points.Select(projection.Map), polyBezier.IsStroked));
                        break;
                    case QuadraticBezierSegment quadratic:
                        mapped.Segments.Add(new QuadraticBezierSegment(projection.Map(quadratic.Point1),
                            projection.Map(quadratic.Point2), quadratic.IsStroked));
                        break;
                    case PolyQuadraticBezierSegment polyQuadratic:
                        mapped.Segments.Add(new PolyQuadraticBezierSegment(
                            polyQuadratic.Points.Select(projection.Map), polyQuadratic.IsStroked));
                        break;
                }
            }

            if (mapped.Segments.Count > 0) result.Figures.Add(mapped);
        }

        result.Freeze();
        return result;
    }

    /// <summary>真实 WPF 度量适配：FormattedText 量宽 / 行高，BuildGeometry 取墨水厚度。</summary>
    private sealed class WpfMeasurer : IOcrTextMeasurer
    {
        private readonly OcrLruCache<(string Text, double Size, double Spacing), OcrTextMetrics> _cache =
            new(512);

        public OcrTextMetrics Measure(string text, double fontSize, double letterSpacing)
        {
            text ??= "";
            fontSize = Math.Max(1, fontSize);
            var key = (text, Math.Round(fontSize, 4), Math.Round(letterSpacing, 4));
            return _cache.GetOrAdd(key, _ => MeasureCore(text, fontSize, letterSpacing));
        }

        private static OcrTextMetrics MeasureCore(string text, double fontSize, double letterSpacing)
        {
            if (text.Length == 0)
            {
                FormattedText blank = Create("Ag", fontSize, 1.0);
                return new OcrTextMetrics(0, blank.Height, 0, 0);
            }

            FormattedText formatted = Create(text, fontSize, 1.0);
            int graphemeCount = OcrTypographyEngine.CountGraphemes(text);
            double width = formatted.WidthIncludingTrailingWhitespace +
                           Math.Max(0, letterSpacing) * Math.Max(0, graphemeCount - 1);
            double inkWidth = formatted.Width;
            double inkHeight = 0;
            if (!string.IsNullOrWhiteSpace(text))
            {
                try
                {
                    Geometry? geometry = formatted.BuildGeometry(new Point(0, 0));
                    if (geometry != null && !geometry.IsEmpty())
                    {
                        Rect bounds = geometry.Bounds;
                        if (bounds.Width > 0) inkWidth = bounds.Width;
                        if (bounds.Height > 0) inkHeight = bounds.Height;
                    }
                }
                catch (Exception)
                {
                    inkHeight = fontSize * 0.72;
                }
            }

            if (!double.IsFinite(width) || width < 0) width = 0;
            double height = formatted.Height > 0 && double.IsFinite(formatted.Height)
                ? formatted.Height
                : fontSize * 1.2;
            if (!double.IsFinite(inkWidth) || inkWidth < 0) inkWidth = width;
            if (!double.IsFinite(inkHeight) || inkHeight < 0) inkHeight = 0;
            return new OcrTextMetrics(width, height, inkWidth, inkHeight);
        }
    }
}
