using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows;

namespace LTools.Features.CapturePro;

/// <summary>排版水平对齐方式（从源行几何推断，也可由版面规则给出）。</summary>
internal enum OcrTextAlignment
{
    Left,
    Center,
    Right,
}

/// <summary>
/// 一次文本度量（字号为源图像素；宽度含字距，高度是行盒高度）。
/// InkLeft / InkTop / InkBottom 是字形墨迹相对行盒左上角的偏移（像素），用于对齐源行墨迹。
/// </summary>
internal readonly record struct OcrTextMetrics(double Width, double Height, double InkWidth, double InkHeight,
    double InkLeft = 0, double InkTop = 0, double InkBottom = 0);

/// <summary>
/// 度量注入接口：真实实现走 WPF <c>FormattedText</c>（<c>Views/CapturePro/OcrTextPaint</c>），
/// 自测用确定性的假度量。引擎本身不引用任何 WPF 渲染 / 排版类型。
/// </summary>
internal interface IOcrTextMeasurer
{
    OcrTextMetrics Measure(string text, double fontSize, double letterSpacing);

    /// <summary>只量宽 / 行高（不需要墨水厚度）：默认回退 <see cref="Measure"/>，假度量无需单独实现。</summary>
    OcrTextMetrics MeasureAdvance(string text, double fontSize, double letterSpacing) =>
        Measure(text, fontSize, letterSpacing);
}

/// <summary>
/// 二维投影（3×3 齐次矩阵，纯逻辑）。<c>(x,y)</c> → <c>(m11 x + m12 y + m13, m21 x + m22 y + m23) / (m31 x + m32 y + m33)</c>。
/// 用于旋转、竖排与四边投影（等价 Snow Shot 的 <c>QTransform</c> / <c>quadToQuad</c>）。
/// </summary>
internal readonly record struct OcrProjection(
    double M11, double M12, double M13,
    double M21, double M22, double M23,
    double M31, double M32, double M33)
{
    public static OcrProjection Identity => new(1, 0, 0, 0, 1, 0, 0, 0, 1);

    public static OcrProjection Translate(double x, double y) => new(1, 0, x, 0, 1, y, 0, 0, 1);

    public static OcrProjection Scale(double sx, double sy = double.NaN) =>
        new(sx, 0, 0, 0, double.IsNaN(sy) ? sx : sy, 0, 0, 0, 1);

    public static OcrProjection RotateDegrees(double degrees)
    {
        double radians = degrees * Math.PI / 180.0;
        double cos = Math.Cos(radians), sin = Math.Sin(radians);
        return new OcrProjection(cos, -sin, 0, sin, cos, 0, 0, 0, 1);
    }

    public bool IsFinite =>
        double.IsFinite(M11) && double.IsFinite(M12) && double.IsFinite(M13) &&
        double.IsFinite(M21) && double.IsFinite(M22) && double.IsFinite(M23) &&
        double.IsFinite(M31) && double.IsFinite(M32) && double.IsFinite(M33);

    public bool IsAffine => Math.Abs(M31) < 1e-12 && Math.Abs(M32) < 1e-12 &&
                            Math.Abs(M33) > 1e-12 && Math.Abs(M33 - 1.0) < 1e-9;

    public Point Map(Point point)
    {
        double denominator = M31 * point.X + M32 * point.Y + M33;
        if (!double.IsFinite(denominator) || Math.Abs(denominator) < 1e-12) denominator = 1e-12;
        return new Point(
            (M11 * point.X + M12 * point.Y + M13) / denominator,
            (M21 * point.X + M22 * point.Y + M23) / denominator);
    }

    public Point Map(double x, double y) => Map(new Point(x, y));

    /// <summary>先应用 <paramref name="other"/>，再应用当前投影（矩阵乘积 this × other）。</summary>
    public OcrProjection Then(OcrProjection other) => new(
        M11 * other.M11 + M12 * other.M21 + M13 * other.M31,
        M11 * other.M12 + M12 * other.M22 + M13 * other.M32,
        M11 * other.M13 + M12 * other.M23 + M13 * other.M33,
        M21 * other.M11 + M22 * other.M21 + M23 * other.M31,
        M21 * other.M12 + M22 * other.M22 + M23 * other.M32,
        M21 * other.M13 + M22 * other.M23 + M23 * other.M33,
        M31 * other.M11 + M32 * other.M21 + M33 * other.M31,
        M31 * other.M12 + M32 * other.M22 + M33 * other.M32,
        M31 * other.M13 + M32 * other.M23 + M33 * other.M33);

    public bool TryInverse(out OcrProjection inverse)
    {
        inverse = Identity;
        if (!IsFinite) return false;
        double a = M11, b = M12, c = M13, d = M21, e = M22, f = M23, g = M31, h = M32, i = M33;
        double det = a * (e * i - f * h) - b * (d * i - f * g) + c * (d * h - e * g);
        if (!double.IsFinite(det) || Math.Abs(det) < 1e-15) return false;
        double inv = 1.0 / det;
        inverse = new OcrProjection(
            (e * i - f * h) * inv, (c * h - b * i) * inv, (b * f - c * e) * inv,
            (f * g - d * i) * inv, (a * i - c * g) * inv, (c * d - a * f) * inv,
            (d * h - e * g) * inv, (b * g - a * h) * inv, (a * e - b * d) * inv);
        return true;
    }

    public Rect BoundsOf(Rect local)
    {
        Point a = Map(local.Left, local.Top), b = Map(local.Right, local.Top),
            c = Map(local.Right, local.Bottom), d = Map(local.Left, local.Bottom);
        double left = Math.Min(Math.Min(a.X, b.X), Math.Min(c.X, d.X));
        double top = Math.Min(Math.Min(a.Y, b.Y), Math.Min(c.Y, d.Y));
        double right = Math.Max(Math.Max(a.X, b.X), Math.Max(c.X, d.X));
        double bottom = Math.Max(Math.Max(a.Y, b.Y), Math.Max(c.Y, d.Y));
        return new Rect(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
    }

    public Point[] MapRectCorners(Rect local) => new[]
    {
        Map(local.Left, local.Top), Map(local.Right, local.Top),
        Map(local.Right, local.Bottom), Map(local.Left, local.Bottom),
    };

    /// <summary>四点求单应矩阵（源点 → 目标点；顺序一致）。退化 / 非有限返回 false。</summary>
    public static bool TryQuadToQuad(IReadOnlyList<Point> source, IReadOnlyList<Point> destination,
        out OcrProjection projection)
    {
        projection = Identity;
        if (source == null || destination == null || source.Count != 4 || destination.Count != 4)
            return false;
        double[,] matrix = new double[8, 9];
        for (int index = 0; index < 4; index++)
        {
            double x = source[index].X, y = source[index].Y;
            double u = destination[index].X, v = destination[index].Y;
            if (!double.IsFinite(x) || !double.IsFinite(y) ||
                !double.IsFinite(u) || !double.IsFinite(v))
                return false;
            int row = index * 2;
            matrix[row, 0] = x; matrix[row, 1] = y; matrix[row, 2] = 1;
            matrix[row, 6] = -u * x; matrix[row, 7] = -u * y; matrix[row, 8] = u;
            matrix[row + 1, 3] = x; matrix[row + 1, 4] = y; matrix[row + 1, 5] = 1;
            matrix[row + 1, 6] = -v * x; matrix[row + 1, 7] = -v * y; matrix[row + 1, 8] = v;
        }

        for (int column = 0; column < 8; column++)
        {
            int pivot = column;
            for (int row = column + 1; row < 8; row++)
                if (Math.Abs(matrix[row, column]) > Math.Abs(matrix[pivot, column])) pivot = row;
            if (Math.Abs(matrix[pivot, column]) < 1e-12) return false;
            if (pivot != column)
                for (int c = column; c < 9; c++)
                    (matrix[column, c], matrix[pivot, c]) = (matrix[pivot, c], matrix[column, c]);
            double divisor = matrix[column, column];
            for (int c = column; c < 9; c++) matrix[column, c] /= divisor;
            for (int row = 0; row < 8; row++)
            {
                if (row == column) continue;
                double factor = matrix[row, column];
                if (factor == 0) continue;
                for (int c = column; c < 9; c++) matrix[row, c] -= factor * matrix[column, c];
            }
        }

        var result = new OcrProjection(
            matrix[0, 8], matrix[1, 8], matrix[2, 8],
            matrix[3, 8], matrix[4, 8], matrix[5, 8],
            matrix[6, 8], matrix[7, 8], 1.0);
        if (!result.IsFinite) return false;
        projection = result;
        return true;
    }

    /// <summary>把局部矩形 (0,0,w,h) 的四个角映射到目标四边形（左上 / 右上 / 右下 / 左下）。</summary>
    public static OcrProjection FromQuad(TextQuad quad, double width, double height)
    {
        if (quad.IsEmpty || !(width > 0) || !(height > 0)) return Identity;
        Point[] source =
        {
            new(0, 0), new(width, 0), new(width, height), new(0, height),
        };
        Point[] destination = quad.Points;
        return TryQuadToQuad(source, destination, out OcrProjection projection) ? projection : Identity;
    }

    public static double EdgeLength(Point a, Point b) =>
        Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));

    public static Size QuadSize(TextQuad quad)
    {
        if (quad.IsEmpty) return Size.Empty;
        double width = (EdgeLength(quad.TopLeft, quad.TopRight) +
                        EdgeLength(quad.BottomLeft, quad.BottomRight)) / 2;
        double height = (EdgeLength(quad.TopLeft, quad.BottomLeft) +
                         EdgeLength(quad.TopRight, quad.BottomRight)) / 2;
        return new Size(width, height);
    }

    /// <summary>
    /// 等价 Snow Shot <c>aspectFitQuadTransform</c>：把大小为 (sourceWidth,sourceHeight) 的排版结果
    /// 等比放进目标 quad，受 <paramref name="maximumScale"/> 约束，按对齐方式放在目标框里
    /// （竖向 <paramref name="alignTop"/> = 顶对齐，否则垂直居中）。
    /// </summary>
    public static bool TryAspectFit(TextQuad destination, double sourceWidth, double sourceHeight,
        double maximumScale, OcrTextAlignment alignment, bool alignTop,
        out OcrProjection transform, out double fittedScale)
    {
        transform = Identity;
        fittedScale = 0;
        if (destination.IsEmpty || !(sourceWidth > 0) || !(sourceHeight > 0) ||
            !double.IsFinite(maximumScale) || maximumScale <= 0)
            return false;
        Size box = QuadSize(destination);
        if (!(box.Width > 0) || !(box.Height > 0)) return false;
        double scale = Math.Min(Math.Min(box.Width / sourceWidth, box.Height / sourceHeight), maximumScale);
        if (!(scale > 0) || !double.IsFinite(scale)) return false;
        double fittedWidth = sourceWidth * scale, fittedHeight = sourceHeight * scale;
        double offsetX = alignment switch
        {
            OcrTextAlignment.Center => (box.Width - fittedWidth) / 2,
            OcrTextAlignment.Right => box.Width - fittedWidth,
            _ => 0,
        };
        double offsetY = alignTop ? 0 : (box.Height - fittedHeight) / 2;
        OcrProjection boxToQuad = FromQuad(destination, box.Width, box.Height);
        if (!boxToQuad.IsFinite) return false;
        transform = boxToQuad
            .Then(Translate(offsetX, offsetY))
            .Then(Scale(scale, scale));
        fittedScale = scale;
        return true;
    }
}

/// <summary>一条已经算好位置（源图坐标 + 投影）的文字行 / 竖排字格。</summary>
internal sealed class OcrLayoutLine
{
    public int Start { get; init; }
    public int Length { get; init; }
    public string Text { get; init; } = "";
    public double FontSize { get; init; }
    public double LetterSpacing { get; init; }
    public double Width { get; init; }
    public double Height { get; init; }
    public double[] PrefixWidths { get; init; } = Array.Empty<double>();
    public OcrProjection Transform { get; init; } = OcrProjection.Identity;
    public Rect Bounds { get; init; }
    public Rgb TextColor { get; init; } = Rgb.Black;
    public int SourceRowIndex { get; init; } = -1;
    public bool Rotated { get; init; }
    public bool Expanded { get; init; }

    public int CharAtLocalX(double x)
    {
        if (PrefixWidths.Length <= 1) return 0;
        if (x <= 0) return 0;
        if (x >= PrefixWidths[^1]) return PrefixWidths.Length - 1;
        int low = 0, high = PrefixWidths.Length - 1;
        while (low < high)
        {
            int middle = (low + high + 1) / 2;
            if (PrefixWidths[middle] <= x) low = middle;
            else high = middle - 1;
        }
        return Math.Clamp(low, 0, PrefixWidths.Length - 1);
    }

    public bool TryLocalPoint(Point source, out Point local)
    {
        local = default;
        if (!Transform.TryInverse(out OcrProjection inverse)) return false;
        local = inverse.Map(source);
        return double.IsFinite(local.X) && double.IsFinite(local.Y);
    }

    public bool ContainsLocal(Point local, double slop = 0.75) =>
        local.X >= -slop && local.X <= Width + slop &&
        local.Y >= -slop && local.Y <= Height + slop;

    /// <summary>局部矩形（行内坐标）映射到源图后的四角点。</summary>
    public Point[] MapLocalRect(Rect local) => Transform.MapRectCorners(local);

    public Rect LocalRangeRect(int fromLocal, int toLocal)
    {
        if (PrefixWidths.Length <= 1) return new Rect(0, 0, Math.Max(1, Width), Height);
        fromLocal = Math.Clamp(fromLocal, 0, PrefixWidths.Length - 1);
        toLocal = Math.Clamp(toLocal, fromLocal, PrefixWidths.Length - 1);
        double x1 = PrefixWidths[fromLocal], x2 = PrefixWidths[toLocal];
        if (x2 - x1 < 1.5) x2 = x1 + 1.5;
        return new Rect(x1, 0, Math.Max(0.1, x2 - x1), Math.Max(1, Height));
    }
}

/// <summary>一次排版的结果：所有行几何 / 字号 / 颜色 / 溢出与扩展标记。</summary>
internal sealed record OcrLayoutPlan
{
    public string Text { get; init; } = "";
    public IReadOnlyList<OcrLayoutLine> Lines { get; init; } = Array.Empty<OcrLayoutLine>();
    public Rect Bounds { get; init; }
    public Rect BlockBounds { get; init; }
    public bool Overflowed { get; init; }
    public bool Expanded { get; init; }
    public double ExpandedHeight { get; init; }
    public int ScaleSteps { get; init; }
    public double FontSizeCap { get; init; }
    public double FontSize { get; init; }
    public double LetterSpacing { get; init; }
    public double LineAdvance { get; init; }
    public OcrTextAlignment Alignment { get; init; }
    public OcrTextDirection Direction { get; init; }
    public bool Translated { get; init; }
    public OcrSourceMetrics SourceMetrics { get; init; } = OcrSourceMetrics.Empty;

    public bool TryHit(Point source, out int charIndex)
    {
        charIndex = 0;
        foreach (OcrLayoutLine row in Lines)
        {
            if (!row.TryLocalPoint(source, out Point local)) continue;
            if (!row.ContainsLocal(local)) continue;
            charIndex = Math.Clamp(row.Start + row.CharAtLocalX(local.X), 0, Text.Length);
            return true;
        }

        return false;
    }

    public int NearestChar(Point source)
    {
        if (Lines.Count == 0) return 0;
        OcrLayoutLine best = Lines[0];
        Point bestLocal = default;
        double bestDistance = double.PositiveInfinity;
        foreach (OcrLayoutLine row in Lines)
        {
            if (!row.TryLocalPoint(source, out Point local))
                local = new Point(0, 0);
            double dx = local.X < 0 ? -local.X : local.X > row.Width ? local.X - row.Width : 0;
            double dy = local.Y < 0 ? -local.Y : local.Y > row.Height ? local.Y - row.Height : 0;
            double distance = dx * dx + dy * dy;
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = row;
                bestLocal = local;
            }
        }

        return Math.Clamp(best.Start + best.CharAtLocalX(bestLocal.X), 0, Text.Length);
    }

    public OcrLayoutLine? NearestRow(Point source)
    {
        if (Lines.Count == 0) return null;
        OcrLayoutLine best = Lines[0];
        double bestDistance = double.PositiveInfinity;
        foreach (OcrLayoutLine row in Lines)
        {
            Point local = row.TryLocalPoint(source, out Point mapped) ? mapped : new Point(0, 0);
            double dx = local.X < 0 ? -local.X : local.X > row.Width ? local.X - row.Width : 0;
            double dy = local.Y < 0 ? -local.Y : local.Y > row.Height ? local.Y - row.Height : 0;
            double distance = dx * dx + dy * dy;
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = row;
            }
        }

        return best;
    }
}

/// <summary>从源行估计出来的排版度量（字号上限、字距、行距节奏、对齐与首行缩进）。</summary>
internal readonly record struct OcrSourceMetrics(
    double FontSizeCap,
    double InkThickness,
    double InkHeightEm,
    double SpacingPx,
    double SpacingEm,
    double LineAdvance,
    double FirstLineIndent,
    OcrTextAlignment Alignment)
{
    public static OcrSourceMetrics Empty => new(6, 4, 0.7, 0, 0, 8, 0, OcrTextAlignment.Left);
}

/// <summary>排版选项：是原文还是译文、图片边界与需要避让的相邻内容（段落 / 磁贴）。</summary>
internal sealed class OcrLayoutOptions
{
    public bool Translated { get; init; }
    public double ImageWidth { get; init; }
    public double ImageHeight { get; init; }
    public IReadOnlyList<Rect>? AvoidRects { get; init; }
    public bool AllowExpandDown { get; init; } = true;
    public double ExpansionGap { get; init; } = 1.0;
    public bool? IsParagraph { get; init; }
}

/// <summary>
/// P3 纯逻辑文字排版引擎（不依赖 WPF 渲染 / 排版）：
/// 源行槽位与均衡宽度、源度量与字号上限、按空格 / 任意位置折行、最多 16 次二分缩放（下限 6px）、
/// 左 / 中 / 右对齐、首行缩进、行距节奏、竖排、四边投影、向下扩展与溢出标记。
/// 所有坐标在原图源像素下计算，设备 DPR / 窗口缩放只影响绘制变换，不影响断行。
/// </summary>
internal static class OcrTypographyEngine
{
    public const double MinFontSize = 6.0;
    public const int MaxScaleSteps = 16;
    public const double SourceRowMinimumScale = 0.65;
    public const double VerticalCellAdvanceEm = 1.1;
    public const double CompactGapEm = 0.14;
    private const double FitEpsilon = 0.25;

    public static OcrLayoutPlan Plan(string text, OcrTextLine line, IOcrTextMeasurer measurer,
        OcrLayoutOptions? options = null)
    {
        text ??= "";
        options ??= new OcrLayoutOptions();
        Size quadSize = OcrProjection.QuadSize(line.Quad);
        if (line.Quad.IsEmpty || !(quadSize.Width > 0) || !(quadSize.Height > 0))
        {
            return new OcrLayoutPlan
            {
                Text = text,
                Direction = line.Direction,
                Translated = options.Translated,
            };
        }

        OcrProjection localToSource = OcrProjection.FromQuad(line.Quad, quadSize.Width, quadSize.Height);
        double boxWidth = quadSize.Width, boxHeight = quadSize.Height;
        double layoutWidth = boxWidth, layoutHeight = boxHeight;
        OcrProjection layoutToSource = localToSource;
        double targetOriginX = 0, targetOriginY = 0;
        bool hasTranslationRect = options.Translated && line.HasTranslationRect;
        if (hasTranslationRect)
        {
            // #3110：译文目标框是原 quad 的单位坐标矩形；文字按目标框排版，原始 quad 仍用于擦除 / 估色 / 持久化。
            Rect target = line.TranslationRect;
            targetOriginX = target.X * boxWidth;
            targetOriginY = target.Y * boxHeight;
            layoutWidth = Math.Max(1, target.Width * boxWidth);
            layoutHeight = Math.Max(1, target.Height * boxHeight);
            layoutToSource = localToSource.Then(OcrProjection.Translate(targetOriginX, targetOriginY));
        }

        bool isParagraph = options.IsParagraph ??
                           (line.SmartMergeTranslation || line.SourceLineQuads.Count > 1 ||
                            line.Direction == OcrTextDirection.Vertical && line.SourceLineQuads.Count > 1);
        double sourceMetricsCap = line.Direction == OcrTextDirection.Vertical
            ? EstimateVerticalCap(text, measurer, boxWidth, boxHeight)
            : 0;
        if (line.Direction == OcrTextDirection.Vertical)
            return PlanVertical(text, line, measurer, options, layoutToSource, layoutWidth, layoutHeight,
                isParagraph, sourceMetricsCap);

        List<OcrSourceRow> sourceRows = ExtractHorizontalRows(line, localToSource, boxWidth, boxHeight);
        OcrSourceMetrics metrics = EstimateHorizontalMetrics(line, text, measurer,
            localToSource, boxWidth, boxHeight, sourceRows, options.Translated);
        double fontSizeCap = Math.Max(1.0, metrics.FontSizeCap);
        double minFont = Math.Min(MinFontSize, fontSizeCap);

        string content = text;
        if (content.Length == 0)
        {
            return new OcrLayoutPlan
            {
                Text = content,
                BlockBounds = layoutToSource.BoundsOf(new Rect(0, 0, layoutWidth, layoutHeight)),
                Bounds = layoutToSource.BoundsOf(new Rect(0, 0, layoutWidth, layoutHeight)),
                FontSizeCap = fontSizeCap,
                FontSize = fontSizeCap,
                Alignment = metrics.Alignment,
                Direction = line.Direction,
                Translated = options.Translated,
                SourceMetrics = metrics,
                LetterSpacing = metrics.SpacingPx,
                LineAdvance = metrics.LineAdvance,
            };
        }

        // 先按源行槽位与空格折行（原文模式 / 译文尝试保留源行节奏）；失败再按整段宽度重排 + 二分缩字。
        // 已有扩展目标框时直接按目标框重排，才能用上左右 / 上方借来的空间。
        if (!hasTranslationRect && sourceRows.Count >= 2 &&
            TrySourceRowLayout(content, line, measurer, options, layoutToSource,
                layoutWidth, layoutHeight, sourceRows, metrics, fontSizeCap, minFont, out OcrLayoutPlan? slotPlan)
            && slotPlan != null)
            return slotPlan;

        double horizontalIndent = metrics.Alignment == OcrTextAlignment.Left
            ? Math.Clamp(metrics.FirstLineIndent, 0, layoutWidth * 0.45)
            : 0;
        double sourceAdvance = metrics.LineAdvance > 0 ? metrics.LineAdvance : layoutHeight;
        double sourceSpacing = options.Translated
            ? Math.Clamp(metrics.SpacingPx, 0, fontSizeCap * 0.12)
            : metrics.SpacingPx;
        bool alignSourceInk = !options.Translated && sourceRows.Count == 1 &&
                              TrySourceInk(line, boxWidth, boxHeight, out Rect sourceInk);

        OcrLayoutPlan? BuildAtFont(double fontSize, double targetHeight, out double blockHeight)
        {
            blockHeight = 0;
            if (fontSize <= 0) return null;
            double spacing = sourceSpacing * (fontSize / fontSizeCap);
            double naturalHeight = Math.Max(1, measurer.MeasureAdvance("Ag", fontSize, 0).Height);
            double advance = sourceRows.Count >= 2
                ? Math.Max(naturalHeight, sourceAdvance * (fontSize / fontSizeCap))
                : naturalHeight;
            List<OcrWrapRow> rows = Wrap(content, fontSize, spacing, layoutWidth, horizontalIndent,
                measurer);
            if (rows.Count == 0) return null;
            foreach (OcrWrapRow row in rows)
            {
                if (row.Width > layoutWidth - (row == rows[0] ? horizontalIndent : 0) + FitEpsilon)
                    return null;
            }

            double totalHeight;
            if (rows.Count == 1)
            {
                totalHeight = rows[0].Height;
            }
            else
            {
                double top = 0;
                for (int i = 0; i < rows.Count - 1; i++) top += advance;
                totalHeight = top + rows[^1].Height;
            }

            blockHeight = totalHeight;
            if (totalHeight > targetHeight + FitEpsilon) return null;
            double yStart;
            double sourceInkOffsetX = 0;
            if (alignSourceInk && rows.Count == 1)
            {
                OcrWrapRow row = rows[0];
                OcrTextMetrics rowMetrics = measurer.Measure(row.Text, fontSize, spacing);
                double glyphInkCenter = rowMetrics.InkBottom > rowMetrics.InkTop
                    ? (rowMetrics.InkTop + rowMetrics.InkBottom) / 2
                    : row.Height / 2;
                yStart = sourceInk.Top + sourceInk.Height / 2 - glyphInkCenter;
                yStart = totalHeight <= layoutHeight
                    ? Math.Clamp(yStart, 0, layoutHeight - totalHeight)
                    : Math.Max(0, yStart);
                double inkLeft = rowMetrics.InkLeft > 0 && rowMetrics.InkLeft < row.Width
                    ? rowMetrics.InkLeft
                    : 0;
                sourceInkOffsetX = Math.Clamp(sourceInk.Left - inkLeft, 0,
                    Math.Max(0, layoutWidth - row.Width));
            }
            else if (isParagraph)
            {
                yStart = 0;
            }
            else
            {
                yStart = Math.Max(0, (layoutHeight - totalHeight) / 2);
            }

            var lines = new List<OcrLayoutLine>(rows.Count);
            double y = yStart;
            for (int i = 0; i < rows.Count; i++)
            {
                OcrWrapRow row = rows[i];
                double offsetX = metrics.Alignment switch
                {
                    OcrTextAlignment.Center => Math.Max(0, (layoutWidth - row.Width) / 2),
                    OcrTextAlignment.Right => Math.Max(0, layoutWidth - row.Width),
                    _ => i == 0 ? horizontalIndent : 0,
                };
                if (alignSourceInk && rows.Count == 1) offsetX = sourceInkOffsetX;
                OcrProjection transform = layoutToSource.Then(OcrProjection.Translate(offsetX, y));
                Rect sourceBounds = transform.BoundsOf(new Rect(0, 0, row.Width, row.Height));
                lines.Add(new OcrLayoutLine
                {
                    Start = row.Start,
                    Length = row.Length,
                    Text = row.Text,
                    FontSize = fontSize,
                    LetterSpacing = spacing,
                    Width = row.Width,
                    Height = row.Height,
                    PrefixWidths = row.PrefixWidths,
                    Transform = transform,
                    Bounds = sourceBounds,
                    TextColor = line.TextColor,
                    SourceRowIndex = -1,
                });
                if (i < rows.Count - 1) y += advance;
            }

            Rect blockLocal = new(0, 0, layoutWidth, isParagraph ? Math.Max(layoutHeight, totalHeight) : layoutHeight);
            return new OcrLayoutPlan
            {
                Text = content,
                Lines = lines,
                Bounds = UnionLineBounds(lines, layoutToSource.BoundsOf(new Rect(0, 0, layoutWidth, layoutHeight))),
                BlockBounds = layoutToSource.BoundsOf(blockLocal),
                FontSizeCap = fontSizeCap,
                FontSize = fontSize,
                LetterSpacing = spacing,
                LineAdvance = advance,
                Alignment = metrics.Alignment,
                Direction = line.Direction,
                Translated = options.Translated,
                SourceMetrics = metrics,
                ScaleSteps = 0,
                Expanded = false,
                ExpandedHeight = layoutHeight,
            };
        }

        int scaleSteps = 0;
        OcrLayoutPlan? fit = BuildAtFont(fontSizeCap, layoutHeight, out _);
        if (fit != null)
            return fit with { ScaleSteps = 0 };

        // 二分缩放：上限源字号上限，下限 6px（源字号本身更小时按源字号），最多 16 次。
        double low = minFont, high = fontSizeCap;
        OcrLayoutPlan? best = null;
        if (BuildAtFont(minFont, layoutHeight, out _) != null)
        {
            for (int iteration = 0; iteration < MaxScaleSteps; iteration++)
            {
                scaleSteps++;
                double middle = (low + high) / 2;
                OcrLayoutPlan? candidate = BuildAtFont(middle, layoutHeight, out _);
                if (candidate != null)
                {
                    low = middle;
                    best = candidate;
                }
                else
                {
                    high = middle;
                }
            }

            if (best != null) return best with { ScaleSteps = scaleSteps };
            OcrLayoutPlan? fallbackMin = BuildAtFont(minFont, layoutHeight, out _);
            if (fallbackMin != null) return fallbackMin with { ScaleSteps = scaleSteps };
        }

        // 最小 6px 仍放不下：按已拍板策略向下扩展，限定图片边界与相邻段 / 磁贴间隙。
        OcrLayoutPlan? minLayout = BuildAtFont(minFont, double.PositiveInfinity, out double minBlockHeight);
        if (minLayout == null)
        {
            minLayout = BuildAtFont(minFont, double.PositiveInfinity, out minBlockHeight) ??
                        BuildAtFont(minFont, layoutHeight, out minBlockHeight);
        }

        if (minLayout != null)
        {
            minLayout = minLayout with { ScaleSteps = MaxScaleSteps };
            if (options.AllowExpandDown && minBlockHeight > layoutHeight + FitEpsilon)
            {
                double maxHeight = MaxExpandedLocalHeight(line.Quad, layoutToSource, layoutWidth,
                    layoutHeight, options);
                if (maxHeight >= minBlockHeight - FitEpsilon)
                {
                    OcrLayoutPlan? expanded = BuildAtFont(minFont, maxHeight, out double usedHeight);
                    if (expanded != null)
                    {
                        return expanded with
                        {
                            ScaleSteps = MaxScaleSteps,
                            Expanded = true,
                            ExpandedHeight = Math.Max(layoutHeight, usedHeight),
                        };
                    }
                }

                if (maxHeight > layoutHeight + FitEpsilon)
                {
                    // 仍放不下：保留完整文字布局（不裁剪），扩展能扩到的边界并标 Overflowed。
                    OcrLayoutPlan wide = minLayout;
                    return wide with
                    {
                        ScaleSteps = MaxScaleSteps,
                        Expanded = true,
                        ExpandedHeight = maxHeight,
                        Overflowed = true,
                    };
                }
            }

            return minLayout with { ScaleSteps = MaxScaleSteps, Overflowed = true };
        }

        return new OcrLayoutPlan
        {
            Text = content,
            Direction = line.Direction,
            Translated = options.Translated,
            Overflowed = true,
            ScaleSteps = MaxScaleSteps,
            FontSizeCap = fontSizeCap,
            FontSize = minFont,
            Alignment = metrics.Alignment,
            SourceMetrics = metrics,
        };
    }

    private static Rect UnionLineBounds(IReadOnlyList<OcrLayoutLine> lines, Rect fallback)
    {
        Rect bounds = Rect.Empty;
        foreach (OcrLayoutLine line in lines)
            bounds = bounds.IsEmpty ? line.Bounds : Rect.Union(bounds, line.Bounds);
        if (bounds.IsEmpty || !bounds.IsEmpty && (bounds.Width <= 0 || bounds.Height <= 0))
            return fallback;
        return bounds;
    }

    // ============ 横向源行 / 源度量 ============

    private sealed record OcrSourceRow(Rect Slot, Rgb? Color);

    private static List<OcrSourceRow> ExtractHorizontalRows(OcrTextLine line, OcrProjection localToSource,
        double boxWidth, double boxHeight)
    {
        var fallback = new List<OcrSourceRow>
        {
            new(new Rect(0, 0, boxWidth, boxHeight), null),
        };
        if (line.SourceLineQuads.Count < 2 || !localToSource.TryInverse(out OcrProjection inverse))
            return fallback;
        var boxes = new List<(Rect Bounds, Rgb? Color)>();
        for (int i = 0; i < line.SourceLineQuads.Count; i++)
        {
            TextQuad quad = line.SourceLineQuads[i];
            if (quad.IsEmpty) continue;
            Point[] points = quad.Points.Select(p => inverse.Map(p)).ToArray();
            if (points.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y))) return fallback;
            double left = points.Min(p => p.X), right = points.Max(p => p.X);
            double top = points.Min(p => p.Y), bottom = points.Max(p => p.Y);
            Rect bounds = Rect.Intersect(new Rect(left, top, Right(left, right), Bottom(top, bottom)),
                new Rect(-0.01, -0.01, boxWidth + 0.02, boxHeight + 0.02));
            if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0) continue;
            Rgb? color = i < line.SourceLineTextColors.Count ? line.SourceLineTextColors[i] : null;
            boxes.Add((bounds, color));
        }

        if (boxes.Count < 2) return fallback;
        boxes.Sort((a, b) => a.Bounds.Top.CompareTo(b.Bounds.Top));
        var rows = new List<(Rect Bounds, Rgb? Color)>();
        foreach ((Rect bounds, Rgb? color) in boxes)
        {
            if (rows.Count > 0)
            {
                (Rect last, Rgb? lastColor) = rows[^1];
                double tolerance = Math.Min(last.Height, bounds.Height) * 0.4;
                if (Math.Abs(last.Top + last.Height / 2 - (bounds.Top + bounds.Height / 2)) <= tolerance)
                {
                    double lastArea = last.Width * last.Height;
                    double area = bounds.Width * bounds.Height;
                    Rgb? keepColor = color.HasValue && (!lastColor.HasValue || area > lastArea) ? color : lastColor;
                    rows[^1] = (Rect.Union(last, bounds), keepColor);
                    continue;
                }
            }

            rows.Add((bounds, color));
        }

        if (rows.Count < 2) return fallback;
        return rows.Select(r => new OcrSourceRow(r.Bounds, r.Color)).ToList();

        static double Right(double left, double right) => Math.Max(0, right - left);
        static double Bottom(double top, double bottom) => Math.Max(0, bottom - top);
    }

    private static bool TrySourceInk(OcrTextLine line, double boxWidth, double boxHeight, out Rect ink)
    {
        ink = Rect.Empty;
        if (!line.HasSourceInkBounds) return false;
        Rect clipped = Rect.Intersect(line.SourceInkBounds, new Rect(0, 0, boxWidth, boxHeight));
        if (clipped.IsEmpty || clipped.Width < 1 || clipped.Height < 1 ||
            !double.IsFinite(clipped.Width) || !double.IsFinite(clipped.Height))
        {
            return false;
        }

        ink = clipped;
        return true;
    }

    private static OcrSourceMetrics EstimateHorizontalMetrics(OcrTextLine line, string text,
        IOcrTextMeasurer measurer, OcrProjection localToSource, double boxWidth, double boxHeight,
        List<OcrSourceRow> rows, bool translated)
    {
        const double referenceSize = 100.0;
        OcrTextMetrics reference = measurer.Measure("Ag", referenceSize, 0);
        double lineHeightEm = reference.Height > 0 ? reference.Height / referenceSize : 1.2;
        double inkHeightEm = reference.InkHeight > 0 ? reference.InkHeight / referenceSize : 0.72;

        double medianRowHeight = Median(rows.Select(r => r.Slot.Height).ToList());
        double capByHeight = medianRowHeight > 0 ? medianRowHeight / Math.Max(0.1, lineHeightEm) : 0;

        double lineAdvance = boxHeight;
        if (rows.Count >= 2)
        {
            var advances = new List<double>(rows.Count - 1);
            for (int i = 1; i < rows.Count; i++)
                advances.Add(Math.Max(0, rows[i].Slot.Top - rows[i - 1].Slot.Top));
            double medianAdvance = Median(advances);
            if (medianAdvance > 0) lineAdvance = medianAdvance;
        }

        double firstIndent = 0;
        if (rows.Count >= 2)
        {
            double blockLeft = rows.Min(row => row.Slot.Left);
            firstIndent = Math.Max(0, rows[0].Slot.Left - blockLeft);
        }
        OcrTextAlignment alignment = InferAlignment(rows, boxWidth, medianRowHeight);

        string sourceText = !string.IsNullOrEmpty(line.Text) ? line.Text : text;
        if (line.SourceLineTexts.Count == 1 && !string.IsNullOrEmpty(line.SourceLineTexts[0]))
            sourceText = line.SourceLineTexts[0];
        bool singleSourceInk = rows.Count == 1 && !string.IsNullOrWhiteSpace(sourceText) &&
                               TrySourceInk(line, boxWidth, boxHeight, out Rect sourceInk);
        double inkCap = double.PositiveInfinity;
        if (singleSourceInk)
        {
            // Snow Shot 源行字号 = min(源墨迹宽 / glyph 墨迹宽, 源墨迹高 / glyph 墨迹高)。
            OcrTextMetrics glyph = measurer.Measure(sourceText, referenceSize, 0);
            double glyphInkHeightEm = glyph.InkHeight > 0 ? glyph.InkHeight / referenceSize : inkHeightEm;
            double glyphInkWidthEm = glyph.InkWidth > 0
                ? glyph.InkWidth / referenceSize
                : glyph.Width / referenceSize;
            if (!(glyphInkHeightEm > 1e-6)) glyphInkHeightEm = inkHeightEm;
            double heightCap = sourceInk.Height / Math.Max(0.1, glyphInkHeightEm);
            double widthCap = glyphInkWidthEm > 1e-6
                ? sourceInk.Width / glyphInkWidthEm
                : double.PositiveInfinity;
            double candidate = Math.Min(heightCap, widthCap);
            if (double.IsFinite(candidate) && candidate > 0)
            {
                inkCap = candidate;
                inkHeightEm = glyphInkHeightEm;
            }
            else
            {
                singleSourceInk = false;
            }
        }

        // 合并段落：逐源行按各自原文 + 源墨迹框量字号，按源行宽度加权中位（上游 sourceTextMetrics 口径）。
        double translatedInkCap = singleSourceInk ? inkCap : double.PositiveInfinity;
        if (!singleSourceInk && translated &&
            TrySourceRowInkCap(line, measurer, referenceSize, inkHeightEm, out double rowCap, out double rowInkEm))
        {
            translatedInkCap = rowCap;
            inkHeightEm = rowInkEm;
        }

        // 译文：源字号上限只由源行墨迹 / 几何决定，与译文长短无关；宽度由槽位 / 均衡折行与二分缩字处理。
        if (translated)
        {
            double translatedCap = double.IsFinite(translatedInkCap) && translatedInkCap > 0
                ? translatedInkCap
                : capByHeight > 0 && double.IsFinite(capByHeight) ? capByHeight : 12;
            translatedCap = Math.Max(1, translatedCap);
            return new OcrSourceMetrics(translatedCap, Math.Max(1, translatedCap * inkHeightEm), inkHeightEm,
                0, 0, lineAdvance, firstIndent, alignment);
        }

        // 单行原文：按源图实际墨迹定字号，并按上游 expandSourceLine 撑满源行宽度（1/64px 向下取整）。
        if (singleSourceInk)
        {
            double sourceCap = Math.Max(1, inkCap);
            double sourceSpacingPx = FitSourceSpacing(sourceText, sourceCap, sourceInk.Width, measurer);
            return new OcrSourceMetrics(sourceCap, Math.Max(1, sourceCap * inkHeightEm), inkHeightEm,
                sourceSpacingPx, sourceSpacingPx / sourceCap, lineAdvance, firstIndent, alignment);
        }

        double capByWidth = double.PositiveInfinity;
        double weightedSpacing = 0, spacingWeight = 0;
        double weightedInk = 0, inkWeight = 0;

        List<string> segments = SplitTextAcrossRows(sourceText, rows, measurer);
        for (int i = 0; i < rows.Count && i < segments.Count; i++)
        {
            string segment = segments[i];
            OcrSourceRow row = rows[i];
            double weight = Math.Max(1, row.Slot.Width);
            if (segment.Length > 0)
            {
                // 宽度只要前进宽度（不走字形轮廓）；墨水厚度沿用参考行高的 em 比例。
                OcrTextMetrics metrics = measurer.MeasureAdvance(segment, referenceSize, 0);
                double widthEm = metrics.Width / referenceSize;
                if (widthEm > 1e-6 && row.Slot.Width > 0)
                {
                    double widthCap = row.Slot.Width / widthEm;
                    if (double.IsFinite(widthCap) && widthCap > 0)
                        capByWidth = Math.Min(capByWidth, widthCap);
                }

                double rowInk = reference.InkHeight > 0 ? reference.InkHeight / referenceSize : inkHeightEm;
                weightedInk += rowInk * weight;
                inkWeight += weight;
            }
        }

        double cap = Math.Min(capByHeight, capByWidth);
        if (!double.IsFinite(cap) || cap <= 0) cap = Math.Max(1, capByHeight > 0 ? capByHeight : 12);
        cap = Math.Max(1, cap);
        double spacingPx = 0;
        if (segments.Count > 0)
        {
            for (int i = 0; i < rows.Count && i < segments.Count; i++)
            {
                string segment = segments[i].Trim();
                int graphemes = CountGraphemes(segment);
                if (graphemes <= 1) continue;
                double natural = measurer.MeasureAdvance(segment, cap, 0).Width;
                double extra = rows[i].Slot.Width - natural;
                if (extra <= 0) continue;
                double weight = Math.Max(1, rows[i].Slot.Width);
                weightedSpacing += extra / (graphemes - 1) * weight;
                spacingWeight += weight;
            }
        }

        if (spacingWeight > 0) spacingPx = weightedSpacing / spacingWeight;
        spacingPx = spacingPx > 0 && double.IsFinite(spacingPx) ? spacingPx : 0;
        if (inkWeight > 0) inkHeightEm = weightedInk / inkWeight;
        if (!double.IsFinite(inkHeightEm) || inkHeightEm <= 0) inkHeightEm = 0.72;

        return new OcrSourceMetrics(
            cap,
            Math.Max(1, cap * inkHeightEm),
            inkHeightEm,
            spacingPx,
            cap > 0 ? spacingPx / cap : 0,
            lineAdvance,
            firstIndent,
            alignment);
    }

    private static bool TrySourceRowInkCap(OcrTextLine line, IOcrTextMeasurer measurer,
        double referenceSize, double fallbackInkHeightEm, out double cap, out double inkHeightEm)
    {
        cap = 0;
        inkHeightEm = fallbackInkHeightEm;
        int count = Math.Min(line.SourceLineQuads.Count, line.SourceLineTexts.Count);
        if (count < 2) return false;
        var caps = new List<(double Value, double Weight)>(count);
        var inks = new List<(double Value, double Weight)>(count);
        for (int i = 0; i < count; i++)
        {
            string text = line.SourceLineTexts[i];
            if (string.IsNullOrWhiteSpace(text)) continue;
            Rect ink = i < line.SourceLineInkBounds.Count ? line.SourceLineInkBounds[i] : Rect.Empty;
            if (!OcrTextLine.IsUsableInkBounds(ink)) continue;
            OcrTextMetrics glyph = measurer.Measure(text, referenceSize, 0);
            double glyphInkHeightEm = glyph.InkHeight > 0 ? glyph.InkHeight / referenceSize : fallbackInkHeightEm;
            double glyphInkWidthEm = glyph.InkWidth > 0
                ? glyph.InkWidth / referenceSize
                : glyph.Width / referenceSize;
            if (!(glyphInkHeightEm > 1e-6)) glyphInkHeightEm = fallbackInkHeightEm;
            double heightCap = ink.Height / Math.Max(0.1, glyphInkHeightEm);
            double widthCap = glyphInkWidthEm > 1e-6
                ? ink.Width / glyphInkWidthEm
                : double.PositiveInfinity;
            double rowCap = Math.Min(heightCap, widthCap);
            if (!double.IsFinite(rowCap) || rowCap <= 0) continue;
            double weight = Math.Max(1, line.SourceLineQuads[i].Bounds.Width);
            caps.Add((rowCap, weight));
            inks.Add((ink.Height, weight));
        }

        if (caps.Count == 0) return false;
        cap = WeightedMedian(caps);
        double medianInk = WeightedMedian(inks);
        if (cap > 0 && medianInk > 0) inkHeightEm = medianInk / cap;
        return cap > 0;
    }

    private static double WeightedMedian(List<(double Value, double Weight)> samples)
    {
        if (samples.Count == 0) return 0;
        samples.Sort((a, b) => a.Value.CompareTo(b.Value));
        double total = 0;
        foreach ((double _, double weight) in samples) total += Math.Max(0, weight);
        if (!(total > 0)) return samples[samples.Count / 2].Value;
        double cumulative = 0;
        for (int i = 0; i + 1 < samples.Count; i++)
        {
            cumulative += Math.Max(0, samples[i].Weight);
            if (cumulative >= total / 2)
                return cumulative == total / 2
                    ? (samples[i].Value + samples[i + 1].Value) / 2
                    : samples[i].Value;
        }

        return samples[^1].Value;
    }

    private static List<string> SplitTextAcrossRows(string text, List<OcrSourceRow> rows,
        IOcrTextMeasurer measurer)
    {
        var result = new List<string>(rows.Count);
        if (rows.Count == 1) return new List<string> { text };
        List<int> boundaries = GraphemeBoundaries(text);
        int graphemeCount = Math.Max(0, boundaries.Count - 1);
        if (graphemeCount == 0) return rows.Select(_ => "").ToList();
        double totalWidth = rows.Sum(r => Math.Max(0, r.Slot.Width));
        if (totalWidth <= 0) totalWidth = rows.Count;
        int cursor = 0;
        for (int i = 0; i < rows.Count; i++)
        {
            if (i == rows.Count - 1)
            {
                result.Add(text[boundaries[cursor]..]);
                break;
            }

            double share = rows[i].Slot.Width / totalWidth;
            int remainingRows = rows.Count - i - 1;
            int remainingGraphemes = graphemeCount - cursor;
            int take = (int)Math.Round(share * graphemeCount);
            take = Math.Clamp(take, remainingGraphemes > remainingRows ? 1 : 0,
                Math.Max(0, remainingGraphemes - remainingRows));
            if (cursor + take > graphemeCount) take = graphemeCount - cursor;
            int startChar = boundaries[Math.Min(cursor, graphemeCount)];
            int endChar = boundaries[Math.Min(cursor + take, graphemeCount)];
            result.Add(text[startChar..endChar]);
            cursor += take;
        }

        if (result.Count < rows.Count)
            result.AddRange(rows.Skip(result.Count).Select(_ => ""));
        return result;
    }

    private static OcrTextAlignment InferAlignment(List<OcrSourceRow> rows, double boxWidth,
        double medianRowHeight)
    {
        if (rows.Count <= 1) return OcrTextAlignment.Left;
        double tolerance = Math.Max(1, medianRowHeight * 0.15);
        double leftSum = 0, centerSum = 0, rightSum = 0;
        int evidence = 0;
        foreach (OcrSourceRow row in rows)
        {
            Rect box = row.Slot;
            if (boxWidth - box.Width <= 2 * tolerance) continue;
            leftSum += box.Left;
            centerSum += Math.Abs(box.Left + box.Width / 2 - boxWidth / 2);
            rightSum += boxWidth - box.Right;
            evidence++;
        }

        if (evidence == 0) return OcrTextAlignment.Left;
        double tied = tolerance * evidence;
        bool center = centerSum <= tied && centerSum + tied < leftSum && centerSum + tied < rightSum;
        bool right = rightSum <= tied && rightSum + tied < leftSum && rightSum + tied < centerSum &&
                     !(evidence == 1 && boxWidth - rows[0].Slot.Width > 2 * tolerance);
        if (center) return OcrTextAlignment.Center;
        if (right) return OcrTextAlignment.Right;
        return OcrTextAlignment.Left;
    }

    // ============ 源行槽位布局 ============

    private static bool TrySourceRowLayout(string content, OcrTextLine line, IOcrTextMeasurer measurer,
        OcrLayoutOptions options, OcrProjection localToSource, double boxWidth, double boxHeight,
        List<OcrSourceRow> rows, OcrSourceMetrics metrics, double fontSizeCap, double minFont,
        out OcrLayoutPlan? plan)
    {
        plan = null;
        int rowCount = rows.Count;
        double sourceAdvance = metrics.LineAdvance > 0 ? metrics.LineAdvance : boxHeight;
        // 上游 fitSourceRows：缩到理想行高字号（槽位高 ÷ 行高）的 65% 以下就放弃槽位，
        // 让长译文按整段宽度重排，而不是硬塞进某个很短的最后源行。
        OcrTextMetrics reference = measurer.MeasureAdvance("Ag", 100, 0);
        double lineHeightEm = reference.Height > 0 ? reference.Height / 100.0 : 1.2;
        double idealFont = rows.Min(r => r.Slot.Height) / Math.Max(0.1, lineHeightEm);
        double minimumSlotFont = Math.Max(minFont, idealFont * SourceRowMinimumScale);
        if (fontSizeCap < minimumSlotFont - FitEpsilon) return false;
        double minAcceptedFont = Math.Min(fontSizeCap, minimumSlotFont);
        double spacingAtCap = options.Translated
            ? Math.Clamp(metrics.SpacingPx, 0, fontSizeCap * 0.12)
            : metrics.SpacingPx;

        double low = minAcceptedFont, high = fontSizeCap;
        OcrLayoutPlan? best = null;
        int steps = 0;
        bool TryAt(double fontSize, out OcrLayoutPlan? candidate, out bool withinSlots)
        {
            candidate = null;
            withinSlots = false;
            if (fontSize <= 0)
                return false;
            double spacing = spacingAtCap * (fontSize / fontSizeCap);
            if (TryBalancedRows(content, fontSize, spacing, rows, rowCount, measurer, out List<OcrWrapRow> lines))
            {
                bool fits = lines.Count == rowCount;
                for (int i = 0; fits && i < lines.Count; i++)
                {
                    OcrWrapRow lineRow = lines[i];
                    if (lineRow.Width > rows[i].Slot.Width + FitEpsilon ||
                        lineRow.Height > rows[i].Slot.Height + FitEpsilon)
                        fits = false;
                }

                if (fits)
                {
                    withinSlots = true;
                    var layoutLines = new List<OcrLayoutLine>(lines.Count);
                    for (int i = 0; i < lines.Count && i < rows.Count; i++)
                    {
                        OcrWrapRow wrap = lines[i];
                        OcrSourceRow slot = rows[i];
                        double lineSpacing = spacing;
                        if (!options.Translated && wrap.Text.Length > 1)
                            lineSpacing = FitLetterSpacing(wrap.Text, fontSize, slot.Slot.Width, measurer);
                        OcrWrapRow finalRow = lineSpacing != wrap.LetterSpacing
                            ? MeasureRow(wrap.Start, wrap.Text, fontSize, lineSpacing, wrap.Height, measurer)
                            : wrap;
                        if (finalRow.Width > boxWidth + FitEpsilon) finalRow = wrap;
                        double offsetX;
                        if (options.Translated)
                        {
                            offsetX = metrics.Alignment switch
                            {
                                OcrTextAlignment.Center => Math.Max(0, (boxWidth - finalRow.Width) / 2),
                                OcrTextAlignment.Right => Math.Max(0, boxWidth - finalRow.Width),
                                _ => slot.Slot.Left,
                            };
                        }
                        else
                        {
                            offsetX = slot.Slot.Left;
                        }

                        double offsetY = slot.Slot.Top + Math.Max(0, (slot.Slot.Height - finalRow.Height) / 2);
                        OcrProjection transform = localToSource
                            .Then(OcrProjection.Translate(offsetX, offsetY));
                        layoutLines.Add(new OcrLayoutLine
                        {
                            Start = finalRow.Start,
                            Length = finalRow.Length,
                            Text = finalRow.Text,
                            FontSize = fontSize,
                            LetterSpacing = lineSpacing,
                            Width = finalRow.Width,
                            Height = finalRow.Height,
                            PrefixWidths = finalRow.PrefixWidths,
                            Transform = transform,
                            Bounds = transform.BoundsOf(new Rect(0, 0, finalRow.Width, finalRow.Height)),
                            TextColor = slot.Color ?? line.TextColor,
                            SourceRowIndex = i,
                        });
                    }

                    candidate = new OcrLayoutPlan
                    {
                        Text = content,
                        Lines = layoutLines,
                        Bounds = UnionLineBounds(layoutLines,
                            localToSource.BoundsOf(new Rect(0, 0, boxWidth, boxHeight))),
                        BlockBounds = localToSource.BoundsOf(new Rect(0, 0, boxWidth, boxHeight)),
                        FontSizeCap = fontSizeCap,
                        FontSize = fontSize,
                        LetterSpacing = spacing,
                        LineAdvance = sourceAdvance * (fontSize / fontSizeCap),
                        Alignment = metrics.Alignment,
                        Direction = line.Direction,
                        Translated = options.Translated,
                        SourceMetrics = metrics,
                        ScaleSteps = steps,
                    };
                    return true;
                }
            }

            // 该字号不能全部放进源行槽位；二分继续找更小字号。
            return false;
        }

        bool initial = TryAt(fontSizeCap, out OcrLayoutPlan? initialPlan, out _);
        if (initial)
        {
            plan = initialPlan! with { ScaleSteps = 0 };
            return true;
        }

        if (!TryAt(minAcceptedFont, out _, out _))
        {
            // 低于源行槽位最小可用缩放：放弃槽位布局，退回均衡重排。
            return false;
        }

        for (int iteration = 0; iteration < MaxScaleSteps; iteration++)
        {
            steps++;
            double middle = (low + high) / 2;
            if (TryAt(middle, out OcrLayoutPlan? candidate, out _))
            {
                best = candidate;
                low = middle;
            }
            else
            {
                high = middle;
            }
        }

        if (best != null)
        {
            plan = best with { ScaleSteps = steps };
            return true;
        }

        return false;
    }

    private static bool TryBalancedRows(string content, double fontSize, double spacing,
        List<OcrSourceRow> rows, int rowCount, IOcrTextMeasurer measurer,
        out List<OcrWrapRow> result)
    {
        result = new List<OcrWrapRow>(rowCount);
        if (rowCount < 2) return false;
        // 硬换行数超过源行槽数：本字号无法维持源行节奏，交给通用折行 / 二分缩字。
        if (SplitHardLines(content).Count > rowCount) return false;
        string flattened = content;
        double remainingNatural = measurer.MeasureAdvance(flattened, fontSize, spacing).Width;
        double remainingSlotWidth = rows.Sum(r => Math.Max(0, r.Slot.Width));
        int lineIndex = 0;
        int cursor = 0;
        while (cursor < flattened.Length && lineIndex < rowCount)
        {
            bool lastRow = lineIndex == rowCount - 1;
            OcrSourceRow slot = rows[lineIndex];
            double share = remainingSlotWidth > 0
                ? Math.Max(0, slot.Slot.Width / remainingSlotWidth)
                : 1.0 / (rowCount - lineIndex);
            double targetBand = lastRow
                ? Math.Max(slot.Slot.Width, remainingNatural + 1)
                : Math.Min(slot.Slot.Width, remainingNatural * share);

            string rest = flattened[cursor..];
            if (string.IsNullOrWhiteSpace(rest))
            {
                result.Add(MeasureRow(cursor, rest, fontSize, spacing, 0, measurer));
                cursor += rest.Length;
                break;
            }

            int take = BreakPrefix(flattened, cursor, targetBand, fontSize, spacing, measurer,
                remainingRows: rowCount - lineIndex - 1, forceTakeRemainder: lastRow);
            if (take <= 0) return false;
            string chunk = flattened.Substring(cursor, take);
            int trimmedStart = 0, trimmedEnd = chunk.Length;
            while (trimmedStart < trimmedEnd && char.IsWhiteSpace(chunk[trimmedStart])) trimmedStart++;
            while (trimmedEnd > trimmedStart && char.IsWhiteSpace(chunk[trimmedEnd - 1])) trimmedEnd--;

            string trimmed = chunk[trimmedStart..trimmedEnd];
            if (trimmed.Length > 0)
            {
                OcrWrapRow row = MeasureRow(cursor + trimmedStart, trimmed, fontSize, spacing,
                    measurer.MeasureAdvance(trimmed, fontSize, spacing).Height, measurer);
                if (row.Width > slot.Slot.Width + FitEpsilon)
                    return false;
                result.Add(row);
            }
            else
            {
                result.Add(MeasureRow(cursor + trimmedStart, "", fontSize, spacing, 0, measurer));
            }

            cursor += take;
            remainingNatural = cursor < flattened.Length
                ? measurer.MeasureAdvance(flattened[cursor..], fontSize, spacing).Width
                : 0;
            remainingSlotWidth -= slot.Slot.Width;
            lineIndex++;
        }

        if (cursor < flattened.Length && !string.IsNullOrWhiteSpace(flattened[cursor..]))
            return false;

        if (result.Count < rowCount) return false;
        while (result.Count > rowCount) result.RemoveAt(result.Count - 1);
        return true;
    }

    private static int BreakPrefix(string text, int start, double targetWidth, double fontSize,
        double spacing, IOcrTextMeasurer measurer, int remainingRows, bool forceTakeRemainder)
    {
        if (forceTakeRemainder) return Math.Max(1, text.Length - start);
        if (start >= text.Length) return 0;
        List<int> boundaries = GraphemeBoundaries(text, start);
        int graphemeCount = Math.Max(0, boundaries.Count - 1);
        if (graphemeCount <= 0) return 0;
        double width = 0;
        int lastBreak = -1;
        int chosen = 0;
        double maxWidth = Math.Max(0.1, targetWidth);
        for (int gi = 0; gi < graphemeCount; gi++)
        {
            int b0 = boundaries[gi], b1 = boundaries[gi + 1];
            string grapheme = text[b0..b1];
            double gw = measurer.MeasureAdvance(grapheme, fontSize, spacing).Width;
            double next = width + gw;
            if (gi > 0) next += spacing;
            // 至少给剩余行留出字符（不能把文本全吃光）。
            bool wouldStarve = remainingRows > 0 && gi >= graphemeCount - remainingRows;
            if (next > maxWidth + FitEpsilon && gi > 0 || wouldStarve)
            {
                if (lastBreak > start)
                    chosen = lastBreak;
                else
                    chosen = b0;
                break;
            }

            width = next;
            chosen = b1;
            if (char.IsWhiteSpace(grapheme, 0))
                lastBreak = b1;
        }

        if (chosen <= start) chosen = boundaries[Math.Min(graphemeCount, 1)];
        return Math.Max(0, chosen - start);
    }

    private static OcrWrapRow MeasureRow(int start, string text, double fontSize, double letterSpacing,
        double measuredHeight, IOcrTextMeasurer measurer)
    {
        OcrTextMetrics metrics = measurer.MeasureAdvance(text, fontSize, letterSpacing);
        double width = Math.Max(0, metrics.Width);
        double height = measuredHeight > 0 ? measuredHeight : Math.Max(1, metrics.Height);
        double[] prefix = ComputePrefixWidths(text, fontSize, letterSpacing, width, measurer);
        return new OcrWrapRow(start, text.Length, text, fontSize, letterSpacing, width, height, prefix);
    }

    private static double FitLetterSpacing(string text, double fontSize, double targetWidth,
        IOcrTextMeasurer measurer)
    {
        int graphemes = CountGraphemes(text);
        if (graphemes <= 1) return 0;
        double natural = measurer.MeasureAdvance(text, fontSize, 0).Width;
        if (!(targetWidth > natural)) return 0;
        double spacing = (targetWidth - natural) / (graphemes - 1);
        spacing = Math.Floor(spacing * 64.0) / 64.0;
        if (!(spacing >= 1.0 / 64.0) || !double.IsFinite(spacing) || targetWidth >= 1e7) return 0;
        return spacing;
    }

    /// <summary>
    /// 照上游 <c>expandSourceLine</c>：源行按 1/64px 向下取整扩字距撑满目标宽，不超目标宽。
    /// 上游测试允许 0.75em CJK，不设任意 em 上限。
    /// </summary>
    private static double FitSourceSpacing(string text, double fontSize, double targetWidth,
        IOcrTextMeasurer measurer)
    {
        string trimmed = (text ?? "").Trim();
        int graphemes = CountGraphemes(trimmed);
        if (graphemes <= 1 || !(targetWidth > 0) || !double.IsFinite(targetWidth) || targetWidth >= 1e7)
            return 0;
        double natural = measurer.MeasureAdvance(trimmed, fontSize, 0).Width;
        if (!(targetWidth > natural) || !double.IsFinite(natural)) return 0;
        double spacing = Math.Floor((targetWidth - natural) / (graphemes - 1) * 64.0) / 64.0;
        if (!(spacing >= 1.0 / 64.0) || !double.IsFinite(spacing)) return 0;
        // 塑形可能改变实际前进宽度：超目标就逐档退 1/64px，保证不溢出。
        for (int attempt = 0; attempt < 4 && spacing >= 1.0 / 64.0; attempt++)
        {
            double width = measurer.MeasureAdvance(trimmed, fontSize, spacing).Width;
            if (width <= targetWidth + 1e-6) break;
            spacing -= 1.0 / 64.0;
        }

        return spacing >= 1.0 / 64.0 ? spacing : 0;
    }

    // ============ 折行（按空格 / 任意字符） ============

    private sealed record OcrWrapRow(int Start, int Length, string Text, double FontSize,
        double LetterSpacing, double Width, double Height, double[] PrefixWidths);

    private static bool IsClosingPunctuation(string grapheme)
    {
        if (string.IsNullOrEmpty(grapheme)) return false;
        char c = grapheme[0];
        return "，。！？；：、）】》」』”’…,.!?;:)]}".IndexOf(c) >= 0;
    }

    private static bool IsOpeningPunctuation(string grapheme)
    {
        if (string.IsNullOrEmpty(grapheme)) return false;
        char c = grapheme[0];
        return "（【《「『“‘([{".IndexOf(c) >= 0;
    }

    private static bool IsBreakOpportunity(string grapheme, string nextGrapheme)
    {
        if (string.IsNullOrEmpty(grapheme)) return false;
        char c = grapheme[^1];
        bool breakable = char.IsWhiteSpace(c) || c == '-' ||
                         (c >= 0x3400 && c <= 0x9fff) ||
                         (c >= 0x3040 && c <= 0x30ff) ||
                         (c >= 0xac00 && c <= 0xd7af) ||
                         (c >= 0xf900 && c <= 0xfaff) ||
                         "，。！？；：、）】》」』”’…".IndexOf(c) >= 0;
        if (!breakable || IsOpeningPunctuation(grapheme)) return false;
        if (!string.IsNullOrEmpty(nextGrapheme) && IsClosingPunctuation(nextGrapheme))
            return false;
        return true;
    }

    private static List<OcrWrapRow> Wrap(string text, double fontSize, double spacing,
        double width, double firstIndent, IOcrTextMeasurer measurer)
    {
        var rows = new List<OcrWrapRow>();
        int cursor = 0;
        while (cursor < text.Length)
        {
            int breakIndex = -1;
            for (int i = cursor; i < text.Length; i++)
            {
                if (IsHardBreak(text[i]))
                {
                    breakIndex = i;
                    break;
                }
            }

            string paragraph = breakIndex >= 0 ? text[cursor..breakIndex] : text[cursor..];
            int paragraphStart = cursor;
            if (paragraph.Length == 0)
            {
                rows.Add(MeasureRow(paragraphStart, "", fontSize, spacing, 0, measurer));
            }
            else
            {
                int local = 0;
                bool firstVisualLine = true;
                while (local < paragraph.Length)
                {
                    double available = Math.Max(1, width - (firstVisualLine ? firstIndent : 0));
                    int remaining = paragraph.Length - local;
                    List<int> boundaries = GraphemeBoundaries(paragraph, local);
                    int graphemeCount = Math.Max(0, boundaries.Count - 1);
                    if (graphemeCount <= 0) break;
                    int endLocal = local;
                    int lastBreak = -1;
                    double used = 0;
                    bool any = false;
                    for (int gi = 0; gi < graphemeCount; gi++)
                    {
                        int b0 = boundaries[gi], b1 = boundaries[gi + 1];
                        string grapheme = paragraph[b0..b1];
                        double gw = measurer.MeasureAdvance(grapheme, fontSize, spacing).Width;
                        double next = used + gw + (any ? spacing : 0);
                        if (next > available + FitEpsilon && any)
                        {
                            // 优先在空格 / CJK 字间断开（对齐 Qt WrapAtWordBoundaryOrAnywhere）；
                            // 收尾标点不放到行首，break 机会已跳过它前面的字。
                            endLocal = lastBreak > local ? lastBreak : b0;
                            break;
                        }

                        used = next;
                        endLocal = b1;
                        any = true;
                        string nextGrapheme = gi + 1 < graphemeCount
                            ? paragraph[b1..boundaries[gi + 2]]
                            : "";
                        if (IsBreakOpportunity(grapheme, nextGrapheme)) lastBreak = b1;
                    }

                    if (endLocal <= local)
                    {
                        // 单字也放不下：仍拿一个字符，避免死循环；后面按宽度缩字号或溢出。
                        endLocal = boundaries[Math.Min(1, graphemeCount)];
                    }

                    string chunk = paragraph[local..endLocal];
                    int leading = 0, trailing = chunk.Length;
                    while (leading < trailing && char.IsWhiteSpace(chunk[leading])) leading++;
                    while (trailing > leading && char.IsWhiteSpace(chunk[trailing - 1])) trailing--;
                    int trimStart = local + leading;
                    int trimLength = trailing - leading;
                    string trimmed = chunk.Substring(leading, trimLength);
                    OcrTextMetrics measured = measurer.MeasureAdvance(trimmed, fontSize, spacing);
                    rows.Add(MeasureRow(paragraphStart + trimStart, trimmed, fontSize, spacing,
                        measured.Height, measurer));
                    local = endLocal;
                    firstVisualLine = false;
                    if (trimLength == 0 && local >= paragraph.Length) break;
                }
            }

            if (breakIndex >= 0)
            {
                cursor = breakIndex + 1;
                if (text[breakIndex] == '\r' && cursor < text.Length && text[cursor] == '\n') cursor++;
                if (cursor == text.Length)
                    rows.Add(MeasureRow(cursor, "", fontSize, spacing, 0, measurer));
            }
            else
            {
                cursor = text.Length;
            }
        }

        // 去掉末尾硬换行带出的空行（至少留一行，空文本仍有一行高）。
        while (rows.Count > 0 && rows[^1].Text.Length == 0 && rows.Count > 1)
            rows.RemoveAt(rows.Count - 1);
        return rows;
    }

    private static List<(int Start, int End)> SplitHardLines(string text)
    {
        var pieces = new List<(int, int)>();
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (!IsHardBreak(text[i])) continue;
            pieces.Add((start, i));
            if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
            start = i + 1;
        }

        pieces.Add((start, text.Length));
        return pieces;
    }

    // ============ 竖排 ============

    private static OcrLayoutPlan PlanVertical(string text, OcrTextLine line, IOcrTextMeasurer measurer,
        OcrLayoutOptions options, OcrProjection localToSource, double boxWidth, double boxHeight,
        bool isParagraph, double sourceMetricsCap)
    {
        List<int> boundaries = GraphemeBoundaries(text);
        int count = Math.Max(0, boundaries.Count - 1);
        OcrTextMetrics reference = measurer.MeasureAdvance("Ag", 100, 0);
        double heightEm = reference.Height > 0 ? reference.Height / 100.0 : 1.2;
        double verticalCellEm = Math.Max(heightEm, VerticalCellAdvanceEm);
        var sourceMetrics = new OcrSourceMetrics(sourceMetricsCap, sourceMetricsCap * 0.72, 0.72,
            0, 0, boxHeight, 0, OcrTextAlignment.Left);
        if (count == 0)
        {
            return new OcrLayoutPlan
            {
                Text = text,
                Direction = OcrTextDirection.Vertical,
                FontSizeCap = sourceMetricsCap,
                FontSize = sourceMetricsCap,
                SourceMetrics = sourceMetrics,
                Translated = options.Translated,
                BlockBounds = localToSource.BoundsOf(new Rect(0, 0, boxWidth, boxHeight)),
                Bounds = localToSource.BoundsOf(new Rect(0, 0, boxWidth, boxHeight)),
            };
        }

        double fontSizeCap = Math.Max(1, sourceMetricsCap);
        double minFont = Math.Min(MinFontSize, fontSizeCap);

        OcrLayoutPlan? BuildAtFont(double fontSize, double targetHeight, out double usedHeight)
        {
            usedHeight = 0;
            if (fontSize <= 0) return null;
            double cellAdvance = Math.Max(1, measurer.MeasureAdvance("Ag", fontSize, 0).Height);
            cellAdvance = Math.Max(cellAdvance, fontSize * VerticalCellAdvanceEm);
            double columnWidth = 0;
            var glyphs = new List<VerticalGlyph>(count);
            for (int gi = 0; gi < count; gi++)
            {
                int start = boundaries[gi], end = boundaries[gi + 1];
                string grapheme = text[start..end];
                if (string.IsNullOrWhiteSpace(grapheme))
                {
                    glyphs.Add(new VerticalGlyph(start, end - start, " ", false, 0, fontSize * 0.4,
                        cellAdvance));
                    continue;
                }

                string display = VerticalDisplayText(grapheme, out bool rotated);
                OcrTextMetrics metrics = measurer.MeasureAdvance(display, fontSize, 0);
                double orientedWidth = rotated ? metrics.Height : Math.Max(1, metrics.Width);
                double orientedHeight = rotated ? Math.Max(1, metrics.Width) : metrics.Height;
                double cellWidth = Math.Max(1, orientedWidth);
                double cellHeight = Math.Max(cellAdvance, orientedHeight);
                columnWidth = Math.Max(columnWidth, cellWidth);
                glyphs.Add(new VerticalGlyph(start, end - start, display, rotated,
                    Math.Max(1, metrics.Width), Math.Max(1, metrics.Height), cellHeight));
            }

            if (columnWidth <= 0) columnWidth = Math.Max(1, fontSize);
            double cellStep = Math.Max(cellAdvance, fontSize * VerticalCellAdvanceEm);
            int cellsPerColumn = Math.Max(1, (int)Math.Floor(targetHeight / cellStep));
            int columns = (count + cellsPerColumn - 1) / cellsPerColumn;
            double gap = Math.Max(0, fontSize * CompactGapEm);
            double usedWidth = columns * columnWidth + (columns - 1) * gap;
            usedHeight = Math.Min(targetHeight, (Math.Min(count, cellsPerColumn)) * cellStep);
            if (usedWidth > boxWidth + FitEpsilon || (count > columns * cellsPerColumn))
                return null;

            int longColumns = count % columns;
            double startX = Math.Max(0, (boxWidth - usedWidth) / 2);
            double totalHeight = (1 + (count - 1) / columns) * cellStep;
            if (totalHeight > targetHeight + FitEpsilon)
            {
                // 重新按实际每列容量检查
                int maxCells = (int)Math.Floor(targetHeight / cellStep);
                if (maxCells * columns < count) return null;
            }

            var lines = new List<OcrLayoutLine>(count);
            int index = 0;
            for (int column = 0; column < columns; column++)
            {
                int length = count / columns + (column < longColumns ? 1 : 0);
                double columnLeft = startX + (columns - 1 - column) * (columnWidth + gap);
                for (int cell = 0; cell < length && index < glyphs.Count; cell++, index++)
                {
                    VerticalGlyph glyph = glyphs[index];
                    double cellTop = cell * cellStep;
                    double cx = columnLeft + columnWidth / 2;
                    double cy = cellTop + cellStep / 2;
                    OcrProjection cellTransform;
                    if (glyph.Rotated)
                    {
                        // 拉丁等西文竖排旋转 90°（顺时针），以字格中心为轴。
                        cellTransform = localToSource
                            .Then(OcrProjection.Translate(cx, cy))
                            .Then(OcrProjection.RotateDegrees(90))
                            .Then(OcrProjection.Translate(-glyph.Width / 2, -glyph.Height / 2));
                    }
                    else
                    {
                        cellTransform = localToSource
                            .Then(OcrProjection.Translate(cx - glyph.Width / 2, cy - glyph.Height / 2));
                    }

                    Rect bounds = cellTransform.BoundsOf(new Rect(0, 0, glyph.Width, glyph.Height));
                    Rgb color = line.TextColor;
                    int sourceColumn = columns - 1 - column;
                    if (sourceColumn < line.SourceLineTextColors.Count &&
                        line.SourceLineTextColors[sourceColumn] is Rgb rowColor)
                        color = rowColor;
                    double[] prefix = ComputePrefixWidths(glyph.Display, fontSize, 0, glyph.Width, measurer);
                    lines.Add(new OcrLayoutLine
                    {
                        Start = glyph.Start,
                        Length = glyph.Length,
                        Text = glyph.Display,
                        FontSize = fontSize,
                        LetterSpacing = 0,
                        Width = glyph.Width,
                        Height = glyph.Height,
                        PrefixWidths = prefix,
                        Transform = cellTransform,
                        Bounds = bounds,
                        TextColor = color,
                        SourceRowIndex = sourceColumn,
                        Rotated = glyph.Rotated,
                    });
                }
            }

            return new OcrLayoutPlan
            {
                Text = text,
                Lines = lines,
                Bounds = UnionLineBounds(lines, localToSource.BoundsOf(new Rect(0, 0, boxWidth, boxHeight))),
                BlockBounds = localToSource.BoundsOf(new Rect(0, 0, boxWidth, boxHeight)),
                FontSizeCap = fontSizeCap,
                FontSize = fontSize,
                LineAdvance = cellStep,
                Alignment = OcrTextAlignment.Left,
                Direction = OcrTextDirection.Vertical,
                Translated = options.Translated,
                SourceMetrics = sourceMetrics,
                ScaleSteps = 0,
                Expanded = false,
                ExpandedHeight = boxHeight,
            };
        }

        int steps = 0;
        OcrLayoutPlan? initial = BuildAtFont(fontSizeCap, boxHeight, out _);
        if (initial != null) return initial;

        double low = minFont, high = fontSizeCap;
        OcrLayoutPlan? best = null;
        if (BuildAtFont(minFont, boxHeight, out _) != null)
        {
            for (int iteration = 0; iteration < MaxScaleSteps; iteration++)
            {
                steps++;
                double middle = (low + high) / 2;
                OcrLayoutPlan? candidate = BuildAtFont(middle, boxHeight, out _);
                if (candidate != null)
                {
                    best = candidate;
                    low = middle;
                }
                else
                {
                    high = middle;
                }
            }

            if (best != null) return best with { ScaleSteps = steps };
        }

        OcrLayoutPlan? minLayout = BuildAtFont(minFont, float.MaxValue, out double minHeight);
        if (minLayout == null) minLayout = BuildAtFont(minFont, double.PositiveInfinity, out minHeight);
        if (minLayout == null)
        {
            return new OcrLayoutPlan
            {
                Text = text,
                Direction = OcrTextDirection.Vertical,
                FontSizeCap = fontSizeCap,
                FontSize = minFont,
                ScaleSteps = MaxScaleSteps,
                Overflowed = true,
                SourceMetrics = sourceMetrics,
                Translated = options.Translated,
            };
        }

        minLayout = minLayout with { ScaleSteps = MaxScaleSteps };
        if (options.AllowExpandDown)
        {
            double maxHeight = MaxExpandedLocalHeight(line.Quad, localToSource, boxWidth, boxHeight,
                options);
            if (maxHeight >= minHeight - FitEpsilon)
            {
                OcrLayoutPlan? expanded = BuildAtFont(minFont, maxHeight, out _);
                if (expanded != null)
                    return expanded with
                    {
                        ScaleSteps = MaxScaleSteps,
                        Expanded = true,
                        ExpandedHeight = maxHeight,
                    };
            }
        }

        return minLayout with { ScaleSteps = MaxScaleSteps, Overflowed = true };
    }

    private static double EstimateVerticalCap(string text, IOcrTextMeasurer measurer, double boxWidth,
        double boxHeight)
    {
        List<int> boundaries = GraphemeBoundaries(text);
        int count = Math.Max(1, boundaries.Count - 1);
        double maxWidthEm = 0.1, maxHeightEm = 0.1;
        for (int i = 0; i < boundaries.Count - 1; i++)
        {
            string grapheme = text[boundaries[i]..boundaries[i + 1]];
            if (string.IsNullOrWhiteSpace(grapheme)) continue;
            string display = VerticalDisplayText(grapheme, out bool rotated);
            OcrTextMetrics metrics = measurer.MeasureAdvance(display, 100, 0);
            double orientedWidth = rotated ? metrics.Height : metrics.Width;
            double orientedHeight = rotated ? metrics.Width : metrics.Height;
            maxWidthEm = Math.Max(maxWidthEm, orientedWidth / 100.0);
            maxHeightEm = Math.Max(maxHeightEm, orientedHeight / 100.0);
        }

        OcrTextMetrics reference = measurer.MeasureAdvance("Ag", 100, 0);
        double heightEm = reference.Height > 0 ? reference.Height / 100.0 : 1.2;
        double cellEm = Math.Max(heightEm, VerticalCellAdvanceEm);
        double capByWidth = maxWidthEm > 0 ? boxWidth / maxWidthEm : boxWidth;
        double capByHeight = boxHeight / (count * cellEm);
        double cap = Math.Min(capByWidth, capByHeight);
        return cap > 0 && double.IsFinite(cap) ? cap : Math.Max(1, boxHeight / (count * cellEm));
    }

    private sealed record VerticalGlyph(int Start, int Length, string Display, bool Rotated,
        double Width, double Height, double CellHeight);

    public static string VerticalDisplayText(string grapheme, out bool rotated)
    {
        rotated = false;
        if (string.IsNullOrEmpty(grapheme)) return grapheme;
        if (grapheme.Length == 1)
        {
            char mapped = VerticalPunctuation(grapheme[0]);
            if (mapped != '\0') return mapped.ToString();
        }

        int codePoint = char.ConvertToUtf32(grapheme, 0);
        rotated = codePoint <= 0x02ff || (codePoint >= 0x0370 && codePoint <= 0x052f) ||
                  (codePoint >= 0x0590 && codePoint <= 0x10ff);
        return grapheme;
    }

    private static char VerticalPunctuation(char character) => character switch
    {
        ',' or '\uff0c' => '\ufe10',
        '\u3001' => '\ufe11',
        '.' or '\u3002' => '\ufe12',
        ':' or '\uff1a' => '\ufe13',
        ';' or '\uff1b' => '\ufe14',
        '!' or '\uff01' => '\ufe15',
        '?' or '\uff1f' => '\ufe16',
        '\u3016' => '\ufe17',
        '\u3017' => '\ufe18',
        '\u2026' => '\ufe19',
        '\u2014' => '\ufe31',
        '\u2013' => '\ufe32',
        '_' or '\uff3f' => '\ufe33',
        '(' or '\uff08' => '\ufe35',
        ')' or '\uff09' => '\ufe36',
        '{' or '\uff5b' => '\ufe37',
        '}' or '\uff5d' => '\ufe38',
        '\u3014' => '\ufe39',
        '\u3015' => '\ufe3a',
        '\u3010' => '\ufe3b',
        '\u3011' => '\ufe3c',
        '\u300a' => '\ufe3d',
        '\u300b' => '\ufe3e',
        '\u3008' => '\ufe3f',
        '\u3009' => '\ufe40',
        '\u300c' => '\ufe41',
        '\u300d' => '\ufe42',
        '\u300e' => '\ufe43',
        '\u300f' => '\ufe44',
        '[' or '\uff3b' => '\ufe47',
        ']' or '\uff3d' => '\ufe48',
        _ => '\0',
    };

    // ============ 向下扩展边界 ============

    /// <summary>
    /// 计算段落向下可扩展到的最大局部高度：投影后的扩展框必须留在图片内，且不压到相邻段 / 磁贴。
    /// </summary>
    internal static double MaxExpandedLocalHeight(TextQuad lineQuad, OcrProjection localToSource,
        double boxWidth, double boxHeight, OcrLayoutOptions options)
    {
        if (!options.AllowExpandDown) return boxHeight;
        double maxLimit = boxHeight + Math.Max(boxHeight, Math.Max(options.ImageHeight, options.ImageWidth) > 0
            ? Math.Max(options.ImageHeight, options.ImageWidth)
            : boxHeight * 4);
        bool Allowed(double candidateHeight)
        {
            Point[] corners = localToSource.MapRectCorners(new Rect(0, 0, boxWidth, candidateHeight));
            double left = corners.Min(p => p.X), right = corners.Max(p => p.X);
            double top = corners.Min(p => p.Y), bottom = corners.Max(p => p.Y);
            if (!double.IsFinite(left) || !double.IsFinite(right) ||
                !double.IsFinite(top) || !double.IsFinite(bottom))
                return false;
            if (options.ImageWidth > 0 && options.ImageHeight > 0)
            {
                if (left < -0.05 || top < -0.05 ||
                    right > options.ImageWidth + 0.05 || bottom > options.ImageHeight + 0.05)
                    return false;
            }

            Rect expanded = new(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
            if (options.AvoidRects != null)
            {
                foreach (Rect avoid in options.AvoidRects)
                {
                    if (avoid.IsEmpty) continue;
                    Rect padded = new(avoid.X - options.ExpansionGap, avoid.Y - options.ExpansionGap,
                        avoid.Width + options.ExpansionGap * 2, avoid.Height + options.ExpansionGap * 2);
                    if (padded.Width <= 0 || padded.Height <= 0) continue;
                    Rect overlap = Rect.Intersect(expanded, padded);
                    if (!overlap.IsEmpty && overlap.Width > 0.01 && overlap.Height > 0.01)
                        return false;
                }
            }

            return true;
        }

        if (!Allowed(boxHeight)) return boxHeight;
        if (Allowed(maxLimit)) return maxLimit;
        double low = boxHeight, high = maxLimit;
        for (int iteration = 0; iteration < 24; iteration++)
        {
            double middle = (low + high) / 2;
            if (Allowed(middle)) low = middle;
            else high = middle;
        }

        return low;
    }

    // ============ 公共工具 ============

    public static List<int> GraphemeBoundaries(string text)
    {
        text ??= "";
        var boundaries = new List<int> { 0 };
        int[] starts = StringInfo.ParseCombiningCharacters(text);
        foreach (int start in starts)
        {
            if (start > boundaries[^1]) boundaries.Add(start);
        }

        if (boundaries[^1] != text.Length) boundaries.Add(text.Length);
        return boundaries;
    }

    private static List<int> GraphemeBoundaries(string text, int start)
    {
        string suffix = text[start..];
        List<int> local = GraphemeBoundaries(suffix);
        for (int i = 0; i < local.Count; i++) local[i] += start;
        return local;
    }

    public static int CountGraphemes(string text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        return Math.Max(0, GraphemeBoundaries(text).Count - 1);
    }

    public static double[] ComputePrefixWidths(string text, double fontSize, double letterSpacing,
        double totalWidth, IOcrTextMeasurer measurer)
    {
        text ??= "";
        if (text.Length == 0) return new[] { 0.0 };
        List<int> boundaries = GraphemeBoundaries(text);
        var raw = new double[boundaries.Count];
        double cumulative = 0;
        for (int i = 1; i < boundaries.Count; i++)
        {
            string grapheme = text[boundaries[i - 1]..boundaries[i]];
            OcrTextMetrics metrics = measurer.MeasureAdvance(grapheme, fontSize, letterSpacing);
            cumulative += Math.Max(0, metrics.Width);
            if (i > 1) cumulative += Math.Max(0, letterSpacing);
            raw[i] = cumulative;
        }

        double scale = cumulative > 1e-9 && totalWidth > 0 ? totalWidth / cumulative : 1;
        var widths = new double[text.Length + 1];
        for (int i = 1; i < boundaries.Count; i++)
        {
            double value = raw[i] * scale;
            int from = boundaries[i - 1], to = boundaries[i];
            for (int index = from + 1; index <= to && index < widths.Length; index++)
                widths[index] = value;
        }

        for (int i = 0; i < widths.Length; i++)
            if (!double.IsFinite(widths[i])) widths[i] = 0;
        if (widths.Length > 1 && totalWidth > 0) widths[^1] = totalWidth;
        return widths;
    }

    private static bool IsHardBreak(char c) =>
        c == '\n' || c == '\r' || c == '\u2028' || c == '\u2029';

    private static double Median(List<double> values)
    {
        if (values.Count == 0) return 0;
        values.Sort();
        return (values[(values.Count - 1) / 2] + values[values.Count / 2]) / 2;
    }
}


