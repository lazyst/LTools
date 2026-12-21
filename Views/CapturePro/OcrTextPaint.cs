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

    public const int GlyphCacheCapacity = 256;
    public const int ProjectedCacheCapacity = 384;
    public const int MeasurerCacheCapacity = 512;
    public const int BrushCacheCapacity = 256;

    private static readonly OcrLruCache<(string Text, double Size, double Spacing), Geometry> GlyphCache =
        new(GlyphCacheCapacity);

    private static readonly OcrLruCache<ProjectedKey, Geometry> ProjectedCache = new(ProjectedCacheCapacity);

    private static readonly OcrLruCache<Rgb, Brush> BrushCache = new(BrushCacheCapacity);

    private static readonly WpfMeasurer Wpf = new();

    /// <summary>注入纯逻辑排版引擎的真实度量实现。</summary>
    public static IOcrTextMeasurer Measurer => Wpf;

    public static int GeometryCacheHits => (int)GlyphCache.Hits + (int)ProjectedCache.Hits;

    public static int GeometryCacheMisses => (int)GlyphCache.Misses + (int)ProjectedCache.Misses;

    public static int GeometryCacheCount => GlyphCache.Count + ProjectedCache.Count;

    public static int GlyphCacheCount => GlyphCache.Count;

    public static int ProjectedCacheCount => ProjectedCache.Count;

    public static int BrushCacheCount => BrushCache.Count;

    public static int MeasurerCacheCount => Wpf.Count;

    public static void ClearGeometryCache()
    {
        GlyphCache.Clear();
        ProjectedCache.Clear();
    }

    /// <summary>清掉全部静态缓存（几何 / 投影 / 画刷 / 度量；自测与极端内存回收用）。</summary>
    public static void ClearCaches()
    {
        GlyphCache.Clear();
        ProjectedCache.Clear();
        BrushCache.Clear();
        Wpf.Clear();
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

    /// <summary>在后台线程预热计划的字形 / 投影几何与画刷（冻结后可跨线程绘制）。</summary>
    public static void Warm(OcrLayoutPlan? plan)
    {
        if (plan == null) return;
        foreach (OcrLayoutLine row in plan.Lines)
        {
            if (string.IsNullOrEmpty(row.Text)) continue;
            _ = ProjectedGeometry(row);
            _ = Brush(row.TextColor);
        }
    }

    /// <summary>画一个排版计划：每行取字形轮廓几何，套该行投影矩阵后填当前颜色。</summary>
    public static void Paint(DrawingContext dc, OcrLayoutPlan? plan) => PaintWithInk(dc, plan, null);

    /// <summary>
    /// 同 <see cref="Paint(DrawingContext, OcrLayoutPlan?)"/>，额外把计划的源字色映射成当前底图下的可读字色
    /// （纯色 / 模糊底 3.0 对比度回退）。保留两参数 <c>Paint</c> 以兼容既有反射调用。
    /// </summary>
    public static void PaintWithInk(DrawingContext dc, OcrLayoutPlan? plan, Func<Rgb, Rgb>? inkMap)
    {
        if (plan == null) return;
        foreach (OcrLayoutLine row in plan.Lines)
        {
            if (string.IsNullOrEmpty(row.Text)) continue;
            Geometry geometry = ProjectedGeometry(row);
            if (geometry == null || geometry.IsEmpty()) continue;
            Rgb color = inkMap != null ? inkMap(row.TextColor) : row.TextColor;
            dc.DrawGeometry(Brush(color), null, geometry);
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

    /// <summary>字色 / 底色用的画刷（冻结并缓存，绘制时不再新建；LRU 有上限）。</summary>
    public static Brush Brush(Rgb color) => BrushCache.GetOrAdd(color, key =>
    {
        var brush = new SolidColorBrush(key.ToColor());
        brush.Freeze();
        return brush;
    });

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
            Geometry? baked = TryBakeAffineGeometry(baseGeometry, projection);
            if (baked != null) return baked;
            var group = new GeometryGroup();
            group.Children.Add(baseGeometry);
            group.Transform = new MatrixTransform(new Matrix(projection.M11, projection.M12,
                projection.M21, projection.M22, projection.M13, projection.M23));
            group.Freeze();
            return group;
        }

        return ProjectPerspective(baseGeometry, projection);
    }

    /// <summary>
    /// 把仿射投影直接烘进字形轮廓（冻结 StreamGeometry）。逐帧绘制时不再对 GeometryGroup 做变换，
    /// 4K 多行文字缩放 / 平移能明显减少 WPF 栅格化开销；遇到无法烘焙的段类型时回退到变换组。
    /// </summary>
    private static Geometry? TryBakeAffineGeometry(Geometry source, OcrProjection projection)
    {
        PathGeometry path;
        try
        {
            path = PathGeometry.CreateFromGeometry(source);
        }
        catch (InvalidOperationException)
        {
            return null;
        }

        var stream = new StreamGeometry { FillRule = path.FillRule };
        using (StreamGeometryContext context = stream.Open())
        {
            foreach (PathFigure figure in path.Figures)
            {
                context.BeginFigure(projection.Map(figure.StartPoint), figure.IsFilled, figure.IsClosed);
                foreach (PathSegment segment in figure.Segments)
                {
                    switch (segment)
                    {
                        case LineSegment line:
                            context.LineTo(projection.Map(line.Point), line.IsStroked, false);
                            break;
                        case PolyLineSegment polyLine:
                            context.PolyLineTo(MapPoints(polyLine.Points, projection), polyLine.IsStroked, false);
                            break;
                        case BezierSegment bezier:
                            context.BezierTo(projection.Map(bezier.Point1), projection.Map(bezier.Point2),
                                projection.Map(bezier.Point3), bezier.IsStroked, false);
                            break;
                        case PolyBezierSegment polyBezier:
                            context.PolyBezierTo(MapPoints(polyBezier.Points, projection), polyBezier.IsStroked,
                                false);
                            break;
                        case QuadraticBezierSegment quadratic:
                            context.QuadraticBezierTo(projection.Map(quadratic.Point1),
                                projection.Map(quadratic.Point2), quadratic.IsStroked, false);
                            break;
                        case PolyQuadraticBezierSegment polyQuadratic:
                            context.PolyQuadraticBezierTo(MapPoints(polyQuadratic.Points, projection),
                                polyQuadratic.IsStroked, false);
                            break;
                        default:
                            return null;
                    }
                }
            }
        }

        stream.Freeze();
        return stream;
    }

    private static Point[] MapPoints(PointCollection points, OcrProjection projection)
    {
        var mapped = new Point[points.Count];
        for (int i = 0; i < points.Count; i++) mapped[i] = projection.Map(points[i]);
        return mapped;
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
        private readonly OcrLruCache<(string Text, double Size, double Spacing, bool Ink), OcrTextMetrics> _cache =
            new(MeasurerCacheCapacity);

        public int Count => _cache.Count;

        public void Clear() => _cache.Clear();

        public OcrTextMetrics Measure(string text, double fontSize, double letterSpacing) =>
            MeasureCoreCached(text, fontSize, letterSpacing, wantInk: true);

        public OcrTextMetrics MeasureAdvance(string text, double fontSize, double letterSpacing) =>
            MeasureCoreCached(text, fontSize, letterSpacing, wantInk: false);

        private OcrTextMetrics MeasureCoreCached(string text, double fontSize, double letterSpacing,
            bool wantInk)
        {
            text ??= "";
            fontSize = Math.Max(1, fontSize);
            // 单字符（绝大多数折行 / 前缀宽度度量）的宽度与字距无关：键里不记字距，跨行命中。
            double keySpacing = text.Length <= 1 ? 0 : Math.Round(letterSpacing, 4);
            var key = (text, Math.Round(fontSize, 4), keySpacing, wantInk);
            return _cache.GetOrAdd(key, _ => MeasureCore(text, fontSize, keySpacing, wantInk));
        }

        private static OcrTextMetrics MeasureCore(string text, double fontSize, double letterSpacing,
            bool wantInk)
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
            double inkLeft = 0, inkTop = 0, inkBottom = 0;
            if (wantInk && !string.IsNullOrWhiteSpace(text))
            {
                try
                {
                    // 墨水厚度只用于源行度量（em 比例，与字号线性相关）：用 ≤24px 的探针字号建一次
                    // 轮廓再按比例换算，避免每行在 100px 下构建整段字形路径拖慢首帧布局。
                    double probeSize = Math.Min(fontSize, 24.0);
                    double scale = fontSize / probeSize;
                    FormattedText probe = probeSize == fontSize ? formatted : Create(text, probeSize, 1.0);
                    Geometry? geometry = probe.BuildGeometry(new Point(0, 0));
                    if (geometry != null && !geometry.IsEmpty())
                    {
                        Rect bounds = geometry.Bounds;
                        if (bounds.Width > 0) inkWidth = bounds.Width * scale;
                        if (bounds.Height > 0)
                        {
                            inkHeight = bounds.Height * scale;
                            inkLeft = bounds.Left * scale;
                            inkTop = bounds.Top * scale;
                            inkBottom = bounds.Bottom * scale;
                        }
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
            if (!double.IsFinite(inkLeft)) inkLeft = 0;
            if (!double.IsFinite(inkTop)) inkTop = 0;
            if (!double.IsFinite(inkBottom)) inkBottom = 0;
            return new OcrTextMetrics(width, height, inkWidth, inkHeight, inkLeft, inkTop, inkBottom);
        }
    }
}
