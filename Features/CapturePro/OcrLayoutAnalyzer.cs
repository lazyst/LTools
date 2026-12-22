using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;

namespace LTools.Features.CapturePro;

/// <summary>版面分析识别出来的块类型（用于归类与自测）。</summary>
internal enum OcrParagraphKind
{
    /// <summary>普通正文段落（单行或多行折行）。</summary>
    Paragraph,

    /// <summary>表格 / 网格里的单个单元格（不与相邻单元格合并，供 P3 按自己的源框排版）。</summary>
    TableCell,

    /// <summary>独立标签（短标签，与相邻正文 / 段落分离）。</summary>
    Label,

    /// <summary>列表项（行首带项目符号或编号，记号留在行首，不并入上一段）。</summary>
    ListItem,
}

/// <summary>一个版面段落：合并后的文本、源行 quad 并集与逐源行几何 / 颜色。</summary>
internal sealed class OcrParagraph
{
    public string Text { get; init; } = "";
    public OcrParagraphKind Kind { get; init; } = OcrParagraphKind.Paragraph;

    /// <summary>段落外接四边形：多行是源行 AABB 并集，单行保留原 quad。</summary>
    public TextQuad Quad { get; init; } = TextQuad.Empty;

    /// <summary>成员在输入层里的源行下标（按阅读顺序）。</summary>
    public IReadOnlyList<int> SourceLineIndices { get; init; } = Array.Empty<int>();

    /// <summary>同 <see cref="SourceLineIndices"/>（上游 <c>OcrParagraph</c> 命名）。</summary>
    public IReadOnlyList<int> SourceIndices => SourceLineIndices;

    /// <summary>逐源行 quad（阅读顺序；与 <see cref="SourceLineTextColors"/> 对齐）。</summary>
    public IReadOnlyList<TextQuad> SourceLineQuads { get; init; } = Array.Empty<TextQuad>();

    /// <summary>段落块 quad（同 <see cref="Quad"/>；单行保留原 quad，多行是源行并集）。</summary>
    public TextQuad BlockQuad => Quad;

    /// <summary>从源行几何推断的水平对齐（左 / 居中 / 右）。</summary>
    public OcrTextAlignment Alignment { get; init; } = OcrTextAlignment.Left;

    /// <summary>逐源行字色（来源行有效才带值，<c>null</c> = 无效）。</summary>
    public IReadOnlyList<Rgb?> SourceLineTextColors { get; init; } = Array.Empty<Rgb?>();

    /// <summary>逐源行原文（与 <see cref="SourceLineQuads"/> 对齐；翻译换字后仍保留）。</summary>
    public IReadOnlyList<string> SourceLineTexts { get; init; } = Array.Empty<string>();

    /// <summary>逐源行墨迹框（局部 quad 坐标，与 <see cref="SourceLineQuads"/> 对齐；空 = 未测量）。</summary>
    public IReadOnlyList<Rect> SourceLineInkBounds { get; init; } = Array.Empty<Rect>();

    /// <summary>代表字色：有效且面积最大的源行（不取首行、不混色）。</summary>
    public Rgb TextColor { get; init; } = Rgb.Black;

    public bool HasTextColor { get; init; }
    public Rgb BackgroundColor { get; init; } = Rgb.White;
    public OcrTextDirection Direction { get; init; } = OcrTextDirection.Unknown;
    public double Score { get; init; }
    public bool ConfidenceKnown { get; init; }

    /// <summary>多行或带内嵌换行 = 段落（用于 P2 段落回填与 P3 段落排版）。</summary>
    public bool IsParagraph { get; init; }
}

/// <summary>
/// P4 版面分析与分组（规则版，移植上游 <c>screenshotocrlayout.cpp</c>，纯逻辑不依赖 WPF）：
/// 列聚类（行分段）、表格 / 网格单元格、独立标签、列表记号、区域聚类与段落合并，输出 <see cref="OcrParagraph"/>。
/// <c>OcrTextTransform</c> 的 smart 排版与 <c>TranslationLayout</c> 的智能合并消费同一份结果，不再各写启发式。
/// 规则基准是源图像素坐标（行框 AABB 与方向），与缩放 / DPR / 画布无关。
/// </summary>
internal static class OcrLayoutAnalyzer
{
    // 行聚类 / 区域 / 段落合并的尺度与阈值（照上游常量，像素单位随中位行高缩放）。
    private const double SameRowOverlap = 0.55;
    private const double SameRowCenterRatio = 0.45;
    private const double TableRowGapRatio = 0.32;
    private const double ColumnClusterFactor = 1.4;
    private const double TableColumnSpan = 6.0;
    private const double TableColumnStartGap = 0.75;
    private const double RowMaxGap = 1.25;
    private const double AdornmentWidth = 1.25;
    private const double AdornmentHeight = 1.35;
    private const double RegionMaxGap = 3.2;
    private const double RegionXOverlap = 0.30;
    private const double RegionLeftOffset = 1.8;
    private const double RegionCenterOffset = 0.35;
    private const double RegionSameBandTop = 2.0;
    private const double RegionSameBandBottom = 1.5;
    private const double RegionOverlap = 0.25;
    private const double ParagraphMaxGap = 1.25;
    private const double ParagraphHeightRatio = 1.45;
    private const double ParagraphXOverlap = 0.45;
    private const double ParagraphLeftOffset = 1.2;
    private const double ParagraphShortLine = 0.82;
    private const double ParagraphTypicalShort = 0.72;
    private const double ParagraphIndentMin = 0.55;
    private const double ParagraphIndentMax = 2.5;
    private const double ParagraphGapFloor = 0.72;
    private const double ParagraphGapNormal = 0.35;
    private const double ParagraphGapSlack = 0.45;
    private const double ParagraphLeftSlack = 0.8;
    private const double ParagraphStartSlack = 0.4;
    private const double ParagraphFarLeft = 2.5;
    private const double ParagraphFarOverlap = 0.7;
    private const double ParagraphConfidence = 0.48;
    private const double ListIndentSlack = 0.8;

    // 样式 / 时间线 / 列表条目的分组阈值：
    // - 颜色亮度差（0–255）达到 30 视为标签 / 链接与正文的样式切换（灰字元信息 vs 深色正文）；
    // - 短行（宽 <= 行高 × 7）与相邻行墨迹高度比 >= 1.22 视为字号切换（有高字母 / 数字 / CJK 时）；
    // - 行距大于 max(0.45 × 行高, 常规行距 + 0.25 × 行高) 视为条目间空隙；
    // - 短标签行宽 <= 下一行宽 × 0.55 时按标签 + 正文拆开，不并入正文。
    private const double StyleLumaGap = 30.0;
    private const double StyleInkRatio = 1.22;
    private const double StyleShortAspect = 7.0;
    private const double ParagraphLooseGap = 0.45;
    private const double ParagraphLooseSlack = 0.25;
    private const double ParagraphLabelWidth = 0.55;

    private static readonly Regex ListNumberPattern =
        new(@"^\s*(\d+)(?:[.)]\s+|[、]\s*)", RegexOptions.CultureInvariant);

    /// <summary>把识别层（逐行文本 + 源行几何 / 颜色）按版面变成段落列表。</summary>
    public static IReadOnlyList<OcrParagraph> Analyze(IReadOnlyList<string> texts,
        IReadOnlyList<OcrTextLine> layer)
    {
        if (layer.Count == 0) return Array.Empty<OcrParagraph>();

        var items = new List<Segment>(layer.Count);
        var preserved = new List<OcrParagraph>();
        var heights = new List<double>(layer.Count);
        for (int i = 0; i < layer.Count; i++)
        {
            OcrTextLine line = layer[i];
            string text = (i < texts.Count ? texts[i] : line.Text ?? "").Trim();
            if (text.Length == 0) continue;
            if (!CanMerge(text, line.Quad, line.Direction))
            {
                preserved.Add(PreservedParagraph(text, line, i));
                continue;
            }

            Rect bounds = line.Quad.Bounds;
            if (bounds.Width <= 0 || bounds.Height <= 0) continue;
            heights.Add(bounds.Height);
            Segment item = NewSegment(text, line, bounds, i);
            items.AddRange(SplitNumberedList(item));
        }

        if (items.Count == 0) return preserved;

        double height = Math.Max(1, Median(heights));
        List<(double Left, double Right)> columns = ColumnBands(items, height, out double contentWidth);
        // 列带只在确实有多列（至少两列各出现两行）时成立：标题 + 右侧徽标这类
        // 单行「双列」不能把正文的宽行误判成跨栏标题，否则换行段落会被逐行拆开。
        if (columns.Count >= 2 && !HasColumnStructure(items, columns)) columns.Clear();
        var spanning = new HashSet<Segment>();
        if (columns.Count >= 2)
        {
            foreach (Segment item in items)
                if (IsSpanning(item, columns, contentWidth)) spanning.Add(item);
        }

        var columnItems = items.Where(item => !spanning.Contains(item)).ToList();
        if (spanning.Count > 0 || columnItems.Count > 0)
        {
            if (TryKeyValueRows(columnItems, columns, height, out List<Group> keyValueRows))
            {
                var keyValue = new List<(OcrParagraph Paragraph, bool FullWidth)>();
                foreach (Group row in keyValueRows)
                {
                    Segment merged = MergeGroup(row, row.Lines.Count);
                    merged.KeyValueRow = true;
                    keyValue.Add((BuildSegmentParagraph(merged, layer, OcrParagraphKind.Paragraph), false));
                }

                foreach (Segment item in spanning)
                {
                    keyValue.Add((BuildSegmentParagraph(item, layer, OcrParagraphKind.Paragraph), true));
                }

                foreach (OcrParagraph item in preserved)
                    keyValue.Add((item, false));
                double tolerance = Math.Max(1, height * 0.5);
                keyValue.Sort((a, b) =>
                {
                    double topA = a.Paragraph.Quad.Bounds.Top, topB = b.Paragraph.Quad.Bounds.Top;
                    if (Math.Abs(topA - topB) <= tolerance)
                    {
                        if (a.FullWidth != b.FullWidth) return a.FullWidth ? -1 : 1;
                        return a.Paragraph.Quad.Bounds.Left.CompareTo(b.Paragraph.Quad.Bounds.Left);
                    }

                    return topA.CompareTo(topB);
                });
                return keyValue.Select(item => item.Paragraph).ToList();
            }
        }

        var result = new List<OcrParagraph>();
        if (columnItems.Count > 0)
        {
            foreach (Group region in Regions(LineSegments(columnItems, height), height))
            {
                int regionColumns = 1;
                foreach (Segment line in region.Lines) regionColumns = Math.Max(regionColumns, line.Peers);
                bool table = TableRegion(region, height, regionColumns);
                foreach (Segment segment in Paragraphs(region, height))
                    result.Add(BuildSegmentParagraph(segment, layer, Classify(segment, height, table)));
            }
        }

        if (spanning.Count > 0)
        {
            var wide = spanning.Select(item =>
                    (Paragraph: BuildSegmentParagraph(item, layer, OcrParagraphKind.Paragraph),
                        Top: item.Bounds.Top))
                .OrderBy(item => item.Top)
                .Select(item => item.Paragraph)
                .ToList();
            result.InsertRange(0, wide);
        }

        result.AddRange(preserved);
        return result;
    }

    /// <summary>只取段落文本（<c>OcrTextTransform.SmartTexts</c> 与测试共用）。</summary>
    public static IReadOnlyList<string> ParagraphTexts(IReadOnlyList<string> texts,
        IReadOnlyList<OcrTextLine> layer) =>
        Analyze(texts, layer).Select(p => p.Text).ToList();

    // ============ 文本记号（列表判定与 ConversionDocument 共用一份） ============

    internal static bool IsListItem(string text) => ConversionDocument.StartsListItem(text ?? "");

    private static bool IsLatinLetter(char c) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');

    private static bool IsCjk(char c)
    {
        int code = c;
        return (code >= 0x3400 && code <= 0x9fff) || (code >= 0x3040 && code <= 0x30ff) ||
               (code >= 0xac00 && code <= 0xd7af) || (code >= 0xf900 && code <= 0xfaff);
    }

    private static bool IsPunctuation(char c) => char.IsPunctuation(c) || char.IsSymbol(c);

    private static bool IsSentenceChar(char c) => ".!?;:。！？；：".IndexOf(c) >= 0;

    private static bool Hyphenated(string previous, string next) =>
        previous.Length >= 2 && next.Length >= 1 && previous[^1] == '-' &&
        IsLatinLetter(previous[^2]) && IsLatinLetter(next[0]) && char.IsLower(next[0]);

    private static string Join(string a, string b, bool paragraph)
    {
        if (a.Length == 0) return b;
        if (b.Length == 0) return a;
        if (paragraph && Hyphenated(a, b))
            a = a[..^1];
        else if (!char.IsWhiteSpace(a[^1]) && !char.IsWhiteSpace(b[0]) &&
                 !IsCjk(a[^1]) && !IsCjk(b[0]) &&
                 !IsPunctuation(a[^1]) && !IsPunctuation(b[0]))
            a += " ";
        return a + b;
    }

    private static bool EndsSentence(string text)
    {
        const string closing = "\"')]}”’";
        for (int i = text.Length; i > 0;)
        {
            char c = text[--i];
            if (!char.IsWhiteSpace(c) && closing.IndexOf(c) < 0) return IsSentenceChar(c);
        }

        return false;
    }

    private static bool HasSentenceEnding(string text)
    {
        foreach (char c in text)
            if (IsSentenceChar(c)) return true;
        return false;
    }

    private static bool StartsUpper(string text)
    {
        const string opening = "\"'([{“‘";
        foreach (char c in text)
        {
            if (opening.IndexOf(c) >= 0) continue;
            return c >= 'A' && c <= 'Z';
        }

        return false;
    }

    private static bool HasEmbeddedLineBreak(string text) =>
        text.IndexOfAny(new[] { '\n', '\r', '\u2028', '\u2029' }) >= 0;

    private static int WordCount(string text) =>
        text.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Length;

    private static double Luma(Rgb color) =>
        0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B;

    private static bool HasTallGlyph(string text)
    {
        foreach (char c in text)
        {
            if (char.IsDigit(c) || c is >= 'A' and <= 'Z') return true;
            if (IsCjk(c)) return true;
            if (c is 'b' or 'd' or 'f' or 'h' or 'k' or 'l' or 't' or
                'g' or 'j' or 'p' or 'q' or 'y') return true;
        }

        return false;
    }

    private static double InkHeight(Segment line)
    {
        double height = 0;
        foreach (Rect ink in line.SourceLineInkBounds)
            if (ink.Height > height) height = ink.Height;
        return height > 0 ? height : line.Bounds.Height;
    }

    private static bool IsShortLine(Segment line, double height) =>
        line.Bounds.Width <= height * StyleShortAspect;

    /// <summary>
    /// 样式切换：颜色亮度明显不同（灰字元信息 / 链接 vs 正文），或短标签行与相邻行墨迹高度差明显。
    /// 只比较有高字母 / 数字 / CJK 的行，避免「one.」这类纯 x-height 短尾行被误判成小字号。
    /// </summary>
    private static bool StyleBreak(Segment previous, Segment current, double height)
    {
        if (previous.SourceColor is { } previousColor && current.SourceColor is { } currentColor &&
            Math.Abs(Luma(previousColor) - Luma(currentColor)) >= StyleLumaGap)
            return true;
        if (!HasTallGlyph(previous.Text) || !HasTallGlyph(current.Text)) return false;
        if (!IsShortLine(previous, height) && !IsShortLine(current, height)) return false;
        double previousInk = InkHeight(previous);
        double currentInk = InkHeight(current);
        if (previousInk <= 0 || currentInk <= 0) return false;
        return Math.Max(previousInk, currentInk) / Math.Min(previousInk, currentInk) >= StyleInkRatio;
    }

    // ============ 可合并判定 / 行聚类 / 列 ============

    private static bool CanMerge(string text, TextQuad quad, OcrTextDirection direction)
    {
        // Unknown（Windows OCR 的保守轴对齐行）按水平处理；显式竖排 / 倾斜 / 旋转行保留为原样单元。
        if (direction == OcrTextDirection.Vertical || string.IsNullOrWhiteSpace(text) || quad.IsEmpty)
            return false;
        foreach (Point p in quad.Points)
            if (!double.IsFinite(p.X) || !double.IsFinite(p.Y)) return false;
        Rect bounds = quad.Bounds;
        if (bounds.Width <= 0 || bounds.Height <= 0) return false;
        Point[] points = quad.Points;
        return Math.Abs(points[0].Y - points[1].Y) <= bounds.Height * 0.1 &&
               Math.Abs(points[2].Y - points[3].Y) <= bounds.Height * 0.1;
    }

    private static OcrParagraph PreservedParagraph(string text, OcrTextLine line, int layerIndex)
    {
        (List<int> indices, List<TextQuad> quads, List<Rgb?> colors, List<Rect> inks, List<string> sourceTexts) =
            FlattenSource(line, layerIndex, text);
        return new OcrParagraph
        {
            Text = text,
            Kind = OcrParagraphKind.Paragraph,
            Quad = line.Quad,
            SourceLineIndices = indices,
            SourceLineQuads = quads,
            SourceLineTextColors = colors,
            SourceLineTexts = sourceTexts,
            SourceLineInkBounds = inks,
            Alignment = InferAlignment(quads),
            TextColor = line.TextColor,
            HasTextColor = line.HasTextColor,
            BackgroundColor = line.BackgroundColor,
            Direction = line.Direction,
            Score = line.Score,
            ConfidenceKnown = line.ConfidenceKnown,
            IsParagraph = HasEmbeddedLineBreak(text),
        };
    }

    private static OcrTextAlignment InferAlignment(IReadOnlyList<TextQuad> quads)
    {
        if (quads.Count < 2) return OcrTextAlignment.Left;
        var boxes = new List<Rect>(quads.Count);
        Rect block = Rect.Empty;
        foreach (TextQuad quad in quads)
        {
            Rect bounds = quad.Bounds;
            if (bounds.Width <= 0 || bounds.Height <= 0) continue;
            boxes.Add(bounds);
            block = block.IsEmpty ? bounds : Rect.Union(block, bounds);
        }

        if (boxes.Count < 2 || block.Width <= 0) return OcrTextAlignment.Left;
        double tolerance = Math.Max(1, Median(boxes.Select(b => b.Height).ToList()) * 0.15);
        double leftSum = 0, centerSum = 0, rightSum = 0;
        int evidence = 0;
        foreach (Rect bounds in boxes)
        {
            if (block.Width - bounds.Width <= 2 * tolerance) continue;
            leftSum += Math.Abs(bounds.Left - block.Left);
            centerSum += Math.Abs((bounds.Left + bounds.Right) / 2 - (block.Left + block.Right) / 2);
            rightSum += Math.Abs(bounds.Right - block.Right);
            evidence++;
        }

        if (evidence == 0) return OcrTextAlignment.Left;
        double tied = tolerance * evidence;
        bool center = centerSum <= tied && centerSum + tied < leftSum && centerSum + tied < rightSum;
        bool right = rightSum <= tied && rightSum + tied < leftSum && rightSum + tied < centerSum;
        if (center) return OcrTextAlignment.Center;
        if (right) return OcrTextAlignment.Right;
        return OcrTextAlignment.Left;
    }

    private static (List<int> Indices, List<TextQuad> Quads, List<Rgb?> Colors, List<Rect> Inks, List<string> Texts)
        FlattenSource(OcrTextLine line, int layerIndex, string? fallbackText = null)
    {
        var indices = new List<int>();
        if (line.SourceLineIndices.Count > 0)
        {
            foreach (int index in line.SourceLineIndices)
                if (!indices.Contains(index)) indices.Add(index);
        }
        else
        {
            indices.Add(layerIndex >= 0 ? layerIndex : line.Index);
        }

        var quads = new List<TextQuad>();
        var colors = new List<Rgb?>();
        var inks = new List<Rect>();
        var texts = new List<string>();
        string source = fallbackText ?? line.Text ?? "";
        if (line.SourceLineQuads.Count > 0)
        {
            for (int i = 0; i < line.SourceLineQuads.Count; i++)
            {
                quads.Add(line.SourceLineQuads[i]);
                colors.Add(i < line.SourceLineTextColors.Count ? line.SourceLineTextColors[i] : null);
                inks.Add(i < line.SourceLineInkBounds.Count ? line.SourceLineInkBounds[i] : Rect.Empty);
                texts.Add(i < line.SourceLineTexts.Count && !string.IsNullOrEmpty(line.SourceLineTexts[i])
                    ? line.SourceLineTexts[i]
                    : i == 0 ? source : "");
            }
        }
        else
        {
            quads.Add(line.Quad);
            colors.Add(line.HasTextColor ? line.TextColor : null);
            inks.Add(line.SourceInkBounds);
            texts.Add(source);
        }

        return (indices, quads, colors, inks, texts);
    }

    private static double VerticalOverlap(Rect a, Rect b) =>
        Math.Max(0, Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top)) /
        Math.Max(1, Math.Min(a.Height, b.Height));

    private static double HorizontalOverlap(Rect a, Rect b) =>
        Math.Max(0, Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left)) /
        Math.Max(1, Math.Min(a.Width, b.Width));

    private static double Gap(Rect a, Rect b) => Math.Max(0, b.Top - a.Bottom);

    private static bool SameRow(Rect a, Rect b) =>
        VerticalOverlap(a, b) >= SameRowOverlap ||
        Math.Abs((a.Top + a.Bottom) / 2 - (b.Top + b.Bottom) / 2) <=
        Math.Min(a.Height, b.Height) * SameRowCenterRatio;

    private static bool TopLeft(Segment a, Segment b) =>
        Math.Abs(a.Bounds.Top - b.Bounds.Top) > 1e-9
            ? a.Bounds.Top < b.Bounds.Top
            : a.Bounds.Left < b.Bounds.Left;

    private static double Median(List<double> values)
    {
        values.RemoveAll(v => v <= 0);
        if (values.Count == 0) return 0;
        values.Sort();
        int middle = values.Count / 2;
        return values.Count % 2 == 1 ? values[middle] : (values[middle - 1] + values[middle]) / 2;
    }

    private static List<Group> Rows(List<Segment> lines)
    {
        var ordered = lines.OrderBy(l => (l.Bounds.Top + l.Bounds.Bottom) / 2)
            .ThenBy(l => l.Bounds.Left).ToList();
        var result = new List<Group>();
        foreach (Segment line in ordered)
        {
            int best = -1;
            double overlap = -1, delta = double.MaxValue;
            for (int i = 0; i < result.Count; i++)
            {
                Rect bounds = result[i].Bounds;
                double candidateOverlap = VerticalOverlap(bounds, line.Bounds);
                double candidateDelta = Math.Abs((bounds.Top + bounds.Bottom) / 2 -
                                                 (line.Bounds.Top + line.Bounds.Bottom) / 2);
                if (SameRow(bounds, line.Bounds) &&
                    (candidateOverlap > overlap ||
                     Math.Abs(candidateOverlap - overlap) < 1e-12 && candidateDelta < delta))
                {
                    best = i;
                    overlap = candidateOverlap;
                    delta = candidateDelta;
                }
            }

            if (best < 0)
            {
                result.Add(new Group());
                best = result.Count - 1;
            }

            result[best].Add(line);
        }

        return result;
    }

    private static double RowGap(List<Group> groups)
    {
        var ordered = groups.OrderBy(g => g.Bounds.Top).ToList();
        var gaps = new List<double>(Math.Max(0, ordered.Count - 1));
        for (int i = 1; i < ordered.Count; i++) gaps.Add(Gap(ordered[i - 1].Bounds, ordered[i].Bounds));
        return Median(gaps);
    }

    private sealed class Cluster
    {
        public double Center;
        public int Count;
    }

    private static List<Cluster> Clusters(List<double> positions, double tolerance)
    {
        positions.Sort();
        var result = new List<Cluster>();
        foreach (double position in positions)
        {
            int best = -1;
            double distance = double.MaxValue;
            for (int i = 0; i < result.Count; i++)
            {
                double delta = Math.Abs(result[i].Center - position);
                if (delta <= tolerance && delta < distance)
                {
                    best = i;
                    distance = delta;
                }
            }

            if (best < 0)
            {
                result.Add(new Cluster { Center = position, Count = 1 });
            }
            else
            {
                Cluster cluster = result[best];
                cluster.Center = (cluster.Center * cluster.Count + position) / (cluster.Count + 1);
                cluster.Count++;
            }
        }

        return result;
    }

    private static List<Segment> SplitNumberedList(Segment item)
    {
        string normalized = item.Text.Replace("\r\n", "\n").Replace('\r', '\n');
        string[] lines = normalized.Split('\n');
        var starts = new List<int>();
        int previous = -1, firstText = -1;
        for (int i = 0; i < lines.Length; i++)
        {
            if (firstText < 0 && !string.IsNullOrWhiteSpace(lines[i])) firstText = i;
            int number = ListNumber(lines[i]);
            if (number < 0) continue;
            if (previous >= 0 && number != previous + 1) return new List<Segment> { item };
            previous = number;
            starts.Add(i);
        }

        if (starts.Count < 2 || starts[0] != firstText) return new List<Segment> { item };
        var result = new List<Segment>(starts.Count);
        for (int i = 0; i < starts.Count; i++)
        {
            int start = starts[i];
            int end = i + 1 < starts.Count ? starts[i + 1] : lines.Length;
            string text = "";
            int textRows = 0;
            for (int j = start; j < end; j++)
            {
                string row = lines[j].Trim();
                if (row.Length == 0) continue;
                text = text.Length == 0 ? row : Join(text, row, paragraph: true);
                textRows++;
            }

            Segment part = item.WithText(text, paragraph: textRows > 1);
            part.Bounds = new Rect(item.Bounds.Left,
                item.Bounds.Top + item.Bounds.Height * start / (double)lines.Length,
                item.Bounds.Width,
                item.Bounds.Height * (end - start) / (double)lines.Length);
            part.Quad = TextQuad.FromBounds(part.Bounds);
            result.Add(part);
        }

        return result;
    }

    internal static int ListNumber(string text)
    {
        Match match = ListNumberPattern.Match(text);
        if (!match.Success) return -1;
        return int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture,
            out int value) ? value : -1;
    }

    // ============ 列切分 / 全宽标题 / 键值行 ============

    /// <summary>
    /// 按 x 投影切列：排除明显跨栏的宽行后，把剩余行框的 x 区间合并成列带。
    /// 单列版面返回空（不启用列切分）。
    /// </summary>
    private static List<(double Left, double Right)> ColumnBands(List<Segment> items, double height,
        out double contentWidth)
    {
        contentWidth = 0;
        var intervals = new List<(double Left, double Right)>();
        if (items.Count == 0) return new List<(double, double)>();
        double left = items.Min(item => item.Bounds.Left);
        double right = items.Max(item => item.Bounds.Right);
        contentWidth = right - left;
        if (!(contentWidth > 1)) return new List<(double, double)>();

        double wideThreshold = contentWidth * 0.55;
        foreach (Segment item in items)
        {
            if (item.Bounds.Width >= wideThreshold) continue;
            intervals.Add((item.Bounds.Left, item.Bounds.Right));
        }

        if (intervals.Count == 0) return new List<(double, double)>();
        intervals.Sort((a, b) => a.Left.CompareTo(b.Left));
        var merged = new List<(double Left, double Right)>();
        double tolerance = Math.Max(1, height * 0.5);
        foreach ((double start, double end) in intervals)
        {
            if (merged.Count == 0 || start > merged[^1].Right + tolerance)
            {
                merged.Add((start, end));
            }
            else if (end > merged[^1].Right)
            {
                merged[^1] = (merged[^1].Left, end);
            }
        }

        return merged;
    }

    private static bool IsSpanning(Segment item, List<(double Left, double Right)> columns,
        double contentWidth)
    {
        if (columns.Count >= 2)
        {
            for (int i = 0; i + 1 < columns.Count; i++)
            {
                if (item.Bounds.Left < columns[i].Right - 0.5 &&
                    item.Bounds.Right > columns[i + 1].Left + 0.5)
                {
                    return true;
                }
            }
        }

        return contentWidth > 1 && item.Bounds.Width >= contentWidth * 0.75;
    }

    /// <summary>
    /// 键值 / 多列短行布局：同一视觉行有多列、行距紧（不是表格），且存在短标签列。
    /// 命中后按视觉行合并（左→右），而不是把各列纵向拼成段落。
    /// </summary>
    private static bool TryKeyValueRows(List<Segment> items, List<(double Left, double Right)> columns,
        double height, out List<Group> rows)
    {
        rows = new List<Group>();
        if (columns.Count < 2 || items.Count < 2) return false;
        List<Group> visualRows = Rows(items);
        if (visualRows.Count < 2) return false;
        if (RowGap(visualRows) >= height * TableRowGapRatio) return false;

        int peerRows = 0;
        foreach (Group row in visualRows)
        {
            var used = new HashSet<int>();
            foreach (Segment line in row.Lines)
            {
                int column = ColumnOf(line, columns);
                if (column >= 0) used.Add(column);
            }

            if (used.Count >= 2) peerRows++;
        }

        if (peerRows < 2) return false;

        var columnItems = new List<Segment>[columns.Count];
        for (int i = 0; i < columns.Count; i++) columnItems[i] = new List<Segment>();
        foreach (Segment line in items)
        {
            int column = ColumnOf(line, columns);
            if (column >= 0) columnItems[column].Add(line);
        }

        bool shortLabel = false;
        foreach (List<Segment> column in columnItems)
        {
            if (column.Count == 0) continue;
            double medianWidth = Median(column.Select(line => line.Bounds.Width).ToList());
            double medianLength = Median(column.Select(line => (double)line.Text.Length).ToList());
            if (medianWidth > 0 && medianWidth <= height * 6.0 && medianLength <= 18)
            {
                shortLabel = true;
                break;
            }
        }

        if (!shortLabel) return false;
        foreach (Group row in visualRows)
        {
            var ordered = new Group();
            foreach (Segment line in row.Lines.OrderBy(line => line.Bounds.Left))
                ordered.Add(line);
            rows.Add(ordered);
        }

        return true;
    }

    private static bool HasColumnStructure(List<Segment> items, List<(double Left, double Right)> columns)
    {
        if (columns.Count < 2) return false;
        var counts = new int[columns.Count];
        foreach (Segment line in items)
        {
            int column = ColumnOf(line, columns);
            if (column >= 0 && column < counts.Length) counts[column]++;
        }

        int populated = 0;
        foreach (int count in counts)
            if (count >= 2) populated++;
        return populated >= 2;
    }

    private static int ColumnOf(Segment line, List<(double Left, double Right)> columns)
    {
        int best = -1;
        double bestOverlap = 0;
        for (int i = 0; i < columns.Count; i++)
        {
            double overlap = Math.Min(line.Bounds.Right, columns[i].Right) -
                             Math.Max(line.Bounds.Left, columns[i].Left);
            if (overlap > bestOverlap)
            {
                bestOverlap = overlap;
                best = i;
            }
        }

        if (best >= 0) return best;
        double center = (line.Bounds.Left + line.Bounds.Right) / 2;
        double nearest = double.MaxValue;
        for (int i = 0; i < columns.Count; i++)
        {
            double distance = Math.Abs(center - (columns[i].Left + columns[i].Right) / 2);
            if (distance < nearest)
            {
                nearest = distance;
                best = i;
            }
        }

        return best;
    }

    // ============ 行分段：列聚类 + 表格单元格合并 ============

    private static List<Segment> LineSegments(List<Segment> items, double height)
    {
        List<Group> visualRows = Rows(items);
        var heights = new List<double>();
        var positions = new List<double>();
        int peerRows = 0;
        foreach (Group row in visualRows)
        {
            if (row.Lines.Count >= 2) peerRows++;
            foreach (Segment line in row.Lines)
            {
                heights.Add(line.Bounds.Height);
                if (row.Lines.Count >= 2) positions.Add(line.Bounds.Left);
            }
        }

        double rowHeight = Math.Max(1, Median(heights));
        List<Cluster> columns = Clusters(positions, Math.Max(1, rowHeight * ColumnClusterFactor));
        columns.RemoveAll(c => c.Count < 3);
        bool table = peerRows >= 3 && RowGap(visualRows) >= rowHeight * TableRowGapRatio &&
                     columns.Count >= 2 &&
                     columns[^1].Center - columns[0].Center >= rowHeight * TableColumnSpan;

        var result = new List<Segment>();
        foreach (Group row in visualRows)
        {
            List<Segment> ordered = row.Lines.OrderBy(l => l.Bounds.Left).ToList();
            double h = Math.Max(1, Median(ordered.Select(l => l.Bounds.Height).ToList()));
            var groups = new List<Group>();
            foreach (Segment item in ordered)
            {
                bool split = groups.Count == 0;
                if (!split)
                {
                    Group group = groups[^1];
                    Segment previous = group.Lines[^1];
                    double maxGap = Math.Max(h * RowMaxGap, Math.Min(h * 2,
                        Math.Min(previous.Bounds.Width, item.Bounds.Width) * 0.75));
                    bool adornment = group.Bounds.Width <= h * AdornmentWidth &&
                                     group.Bounds.Height <= h * AdornmentHeight;
                    bool columnStart = columns.Any(c => Math.Abs(c.Center - item.Bounds.Left) <=
                                                           Math.Max(1, h * ColumnClusterFactor));
                    split = item.Bounds.Left - previous.Bounds.Right > maxGap ||
                            (table && !adornment &&
                             item.Bounds.Left - group.Bounds.Right >= h * TableColumnStartGap &&
                             columnStart);
                }

                if (split) groups.Add(new Group());
                groups[^1].Add(item);
            }

            foreach (Group group in groups)
                result.Add(MergeGroup(group, groups.Count));
        }

        result.Sort((a, b) => TopLeft(a, b) ? (TopLeft(b, a) ? 0 : -1) : 1);
        return result;
    }

    private static Segment MergeGroup(Group group, int peers)
    {
        Segment first = group.Lines[0];
        Segment segment = first.WithText("", false);
        bool paragraph = false;
        var quads = new List<TextQuad>();
        var colors = new List<Rgb?>();
        var texts = new List<string>();
        var inks = new List<Rect>();
        var indices = new List<int>();
        var layerIndices = new List<int>();
        foreach (Segment source in group.Lines)
        {
            paragraph |= source.Paragraph;
            quads.AddRange(source.SourceLineQuads);
            colors.AddRange(source.SourceLineTextColors);
            texts.AddRange(source.SourceLineTexts);
            inks.AddRange(source.SourceLineInkBounds);
            foreach (int index in source.SourceLineIndices)
                if (!indices.Contains(index)) indices.Add(index);
            foreach (int index in source.LayerIndices)
                if (!layerIndices.Contains(index)) layerIndices.Add(index);
        }

        string text = "";
        foreach (Segment source in group.Lines)
            text = text.Length == 0 ? source.Text : Join(text, source.Text, paragraph: false);

        segment.Text = text;
        segment.Paragraph = paragraph;
        segment.Bounds = group.Bounds;
        segment.Quad = group.Lines.Count > 1 ? TextQuad.FromBounds(group.Bounds) : first.Quad;
        segment.SourceLineQuads = quads;
        segment.SourceLineTextColors = colors;
        segment.SourceLineTexts = texts;
        segment.SourceLineInkBounds = inks;
        segment.SourceLineIndices = indices;
        segment.LayerIndices = layerIndices;
        segment.SourceColor = group.Lines.Any(line => line.SourceColor.HasValue)
            ? RepresentativeColor(group)
            : null;
        segment.Peers = peers;
        return segment;
    }

    // ============ 表格 / 网格 ============

    private static bool NumericOrStatusText(string text)
    {
        foreach (char c in text)
        {
            if (char.IsDigit(c) || c is '≈' or '$' or '%' or '·' or '/' or '+' or '-' or ',' or '.' or ':' or '×')
                return true;
        }

        return false;
    }

    private static bool TableItem(Segment line, double height, int columns)
    {
        bool numeric = NumericOrStatusText(line.Text);
        int maxWords = columns >= 3 ? 6 : numeric ? 6 : 3;
        int maxLength = columns >= 3 ? 72 : numeric ? 64 : 48;
        double maxAspect = columns >= 3 ? 18 : numeric ? 16 : 12;
        return line.Peers > 1 && !IsListItem(line.Text) &&
               (numeric || !HasSentenceEnding(line.Text)) &&
               WordCount(line.Text) <= maxWords &&
               line.Text.Length <= maxLength &&
               line.Bounds.Width / Math.Max(height, 1) <= maxAspect;
    }

    private static bool GridCell(Segment line, double height) =>
        line.Peers > 1 && !IsListItem(line.Text) && !HasSentenceEnding(line.Text) &&
        WordCount(line.Text) <= 3 && line.Text.Length <= 32 &&
        line.Bounds.Width <= height * 6;

    private static bool Standalone(Segment line)
    {
        string text = line.Text;
        if (IsListItem(text) || text.Length == 0 || text.Length > 14) return false;
        foreach (char c in text)
            if (char.IsWhiteSpace(c)) return false;
        if (HasSentenceEnding(text)) return false;
        return line.Bounds.Width / Math.Max(line.Bounds.Height, 1) <= 6.2;
    }

    private static bool Recurring(List<double> positions, double height)
    {
        List<Cluster> values = Clusters(new List<double>(positions), Math.Max(height * ColumnClusterFactor, 1));
        return values.Any(c => c.Count >= 3);
    }

    private static bool TableRegion(Group region, double height, int columns)
    {
        List<Group> tableRows = Rows(region.Lines);
        if (tableRows.Count < 3 || RowGap(tableRows) < height * TableRowGapRatio || columns < 2) return false;
        int peerRows = 0, itemRows = 0, count = 0;
        var lefts = new List<double>();
        var centers = new List<double>();
        foreach (Group row in tableRows)
        {
            bool peer = false, item = false;
            foreach (Segment line in row.Lines)
            {
                peer |= line.Peers > 1;
                if (TableItem(line, height, columns))
                {
                    item = true;
                    count++;
                    lefts.Add(line.Bounds.Left);
                    centers.Add((line.Bounds.Left + line.Bounds.Right) / 2);
                }
            }

            if (peer) peerRows++;
            if (item) itemRows++;
        }

        if (count < 3 || peerRows < 3 || itemRows < 3) return false;
        return Recurring(lefts, height) || Recurring(centers, height);
    }

    // ============ 区域聚类 ============

    private static double NormalGap(List<Segment> lines, double height)
    {
        var ordered = lines.ToList();
        ordered.Sort((a, b) => TopLeft(a, b) ? (TopLeft(b, a) ? 0 : -1) : 1);
        var gaps = new List<double>();
        var normal = new List<double>();
        for (int i = 1; i < ordered.Count; i++)
        {
            if (VerticalOverlap(ordered[i - 1].Bounds, ordered[i].Bounds) > RegionOverlap) continue;
            double value = Gap(ordered[i - 1].Bounds, ordered[i].Bounds);
            gaps.Add(value);
            if (value <= height * 0.65) normal.Add(value);
        }

        if (normal.Count > 0) return Median(normal);
        gaps.Sort();
        if (gaps.Count > 0)
        {
            int keep = Math.Max(1, gaps.Count / 2);
            gaps.RemoveRange(keep, gaps.Count - keep);
        }

        return Median(gaps);
    }

    private static List<Group> Regions(List<Segment> lines, double height)
    {
        var result = new List<Group>();
        foreach (Segment line in lines)
        {
            int best = -1;
            double bestScore = -1;
            for (int i = 0; i < result.Count; i++)
            {
                List<Segment> references = result[i].Lines;
                for (int j = Math.Max(0, references.Count - 4); j < references.Count; j++)
                {
                    Rect reference = references[j].Bounds;
                    Rect bounds = line.Bounds;
                    double distance = Gap(reference, bounds);
                    if (bounds.Top < reference.Top - height * 0.35 || distance > height * RegionMaxGap)
                        continue;
                    double overlap = HorizontalOverlap(reference, bounds);
                    double left = Math.Abs(reference.Left - bounds.Left);
                    double center = Math.Abs((reference.Left + reference.Right) / 2 -
                                             (bounds.Left + bounds.Right) / 2);
                    double width = Math.Max(reference.Width, bounds.Width);
                    if (overlap < RegionXOverlap && left > height * RegionLeftOffset &&
                        center > width * RegionCenterOffset)
                        continue;
                    double score = overlap * 4 +
                                   (1 - Math.Min(1, left / Math.Max(height * 2, 1))) * 2 +
                                   1 - Math.Min(1, center / Math.Max(width, 1)) +
                                   1 - Math.Min(1, distance / Math.Max(height * RegionMaxGap, 1)) +
                                   1 - Math.Min(1, Math.Abs(reference.Width - bounds.Width) / Math.Max(width, 1));
                    if (score > bestScore)
                    {
                        bestScore = score;
                        best = i;
                    }
                }
            }

            if (best < 0)
            {
                result.Add(new Group());
                best = result.Count - 1;
            }

            result[best].Add(line);
        }

        result.Sort((a, b) =>
        {
            int top = a.Bounds.Top.CompareTo(b.Bounds.Top);
            return top != 0 ? top : a.Bounds.Left.CompareTo(b.Bounds.Left);
        });
        var ordered = new List<Group>();
        while (result.Count > 0)
        {
            Group first = result[0];
            result.RemoveAt(0);
            var band = new List<Group> { first };
            Rect bounds = first.Bounds;
            for (int i = 0; i < result.Count;)
            {
                Rect candidate = result[i].Bounds;
                if (VerticalOverlap(bounds, candidate) >= RegionOverlap ||
                    (Math.Abs(bounds.Top - candidate.Top) <= height * RegionSameBandTop &&
                     candidate.Top <= bounds.Bottom + height * RegionSameBandBottom))
                {
                    bounds = Rect.Union(bounds, candidate);
                    band.Add(result[i]);
                    result.RemoveAt(i);
                }
                else
                {
                    i++;
                }
            }

            band.Sort((a, b) =>
            {
                int left = a.Bounds.Left.CompareTo(b.Bounds.Left);
                return left != 0 ? left : a.Bounds.Top.CompareTo(b.Bounds.Top);
            });
            ordered.AddRange(band);
        }

        return ordered;
    }

    // ============ 段落合并 ============

    private static double AppendConfidence(Group paragraph, Segment current, double height, double normal,
        bool looseStart)
    {
        Segment previous = paragraph.Lines[^1];
        Rect a = previous.Bounds;
        Rect b = current.Bounds;
        double distance = Gap(a, b);
        if (distance > height * ParagraphMaxGap || IsListItem(current.Text)) return -1;
        if (IsListItem(previous.Text) && b.Left > a.Left + height * ListIndentSlack) return 0.95;
        if (Math.Max(a.Height, b.Height) > Math.Min(a.Height, b.Height) * ParagraphHeightRatio) return -1;
        double overlap = HorizontalOverlap(a, b);
        double left = Math.Abs(a.Left - b.Left);
        if (overlap < ParagraphXOverlap && left > height * ParagraphLeftOffset) return -1;
        if (Hyphenated(previous.Text, current.Text)) return 0.95;
        if (StyleBreak(previous, current, height)) return -1;
        // 同列段落行宽应稳定：行宽突变且左边界也换了列，不当同一段续行。
        double widthRatio = Math.Max(a.Width, b.Width) / Math.Max(1.0, Math.Min(a.Width, b.Width));
        if (widthRatio > 1.8 && left > height * ParagraphLeftSlack) return -1;
        // 短标签行（时间 / 元信息 / 小标题）后紧跟宽正文：标签独立成单元，不并进正文。
        if (!IsListItem(previous.Text) && !IsListItem(current.Text) &&
            IsShortLine(previous, height) &&
            previous.Bounds.Width <= current.Bounds.Width * ParagraphLabelWidth &&
            overlap >= 0.35)
            return -1;

        var bodyLefts = new List<double>();
        var widths = new List<double>();
        for (int i = 0; i < paragraph.Lines.Count; i++)
        {
            widths.Add(paragraph.Lines[i].Bounds.Width);
            if (i > 0) bodyLefts.Add(paragraph.Lines[i].Bounds.Left);
        }

        double bodyLeft = bodyLefts.Count == 0 ? paragraph.Lines[0].Bounds.Left : Median(bodyLefts);
        double typicalWidth = Median(widths);
        bool shortLine = a.Width <= b.Width * ParagraphShortLine ||
                         (paragraph.Lines.Count >= 2 && typicalWidth >= height * 6 &&
                          a.Width <= typicalWidth * ParagraphTypicalShort &&
                          typicalWidth - a.Width >= height * 2.2);
        double indent = b.Left - bodyLeft;
        bool firstIndent = indent >= height * ParagraphIndentMin && indent <= height * ParagraphIndentMax;
        if (!IsListItem(previous.Text) && !IsListItem(current.Text))
        {
            // 条目间空隙：新行前比常规行距明显更松，且新行是短行（时间 / 链接 / 按钮）或上一行收句 / 新行大写开头。
            if (looseStart && (IsShortLine(current, height) || EndsSentence(previous.Text) ||
                               StartsUpper(current.Text)))
                return -1;
            if (shortLine && a.Left <= bodyLeft + height * ParagraphGapSlack && firstIndent &&
                overlap >= 0.35) return -1;
            // 同一行带并列徽标的短标题（如标题 + 右侧 New）与下一行正文不是同一段。
            if (previous.Peers > 1 && current.Peers <= 1 && shortLine &&
                left <= height * ParagraphLeftSlack)
                return -1;
            // 标题 / 按钮这类短行与下一行之间只要比正文行距明显更松，就按独立块处理；
            // OCR 框常比字高，紧贴的正文行距可能接近 0，不能再只靠 height*0.8 的固定下限。
            if (shortLine && distance > normal + height * 0.2 &&
                (EndsSentence(previous.Text) || StartsUpper(current.Text)) &&
                (left <= height * ParagraphLeftSlack || b.Left > a.Left + height * ParagraphLeftSlack))
                return -1;
            double threshold = Math.Max(height * ParagraphGapFloor,
                Math.Min(normal, height * ParagraphGapNormal) + height * ParagraphGapSlack);
            if (distance > threshold &&
                ((EndsSentence(previous.Text) &&
                  (left <= height * ParagraphLeftSlack || b.Left > a.Left + height * ParagraphLeftSlack)) ||
                 (StartsUpper(current.Text) &&
                  (left <= height * ParagraphLeftSlack || firstIndent)) ||
                 (shortLine && b.Left <= a.Left + height * ParagraphStartSlack &&
                  overlap >= ParagraphXOverlap)))
                return -1;
        }

        if (GridCell(previous, height) && GridCell(current, height) || Standalone(previous) ||
            Standalone(current))
            return -1;
        if (left > height * ParagraphFarLeft && overlap < ParagraphFarOverlap) return -1;
        double leftAffinity = 1 - Math.Min(1, left / Math.Max(height * ParagraphLeftOffset, 1));
        double gapAffinity = 1 - Math.Min(1, distance / Math.Max(height * ParagraphMaxGap, 1));
        double heightAffinity = Math.Min(a.Height, b.Height) / Math.Max(Math.Max(a.Height, b.Height), 1);
        double confidence = Math.Clamp(Math.Max(overlap, leftAffinity) * 0.45 + gapAffinity * 0.35 +
                                       heightAffinity * 0.20, 0, 1);
        return confidence >= ParagraphConfidence ? confidence : -1;
    }

    private static List<Segment> Paragraphs(Group region, double height)
    {
        double normal = NormalGap(region.Lines, height);
        double looseThreshold = Math.Max(height * ParagraphLooseGap,
            normal + height * ParagraphLooseSlack);
        int columns = 1;
        foreach (Segment line in region.Lines) columns = Math.Max(columns, line.Peers);
        bool table = TableRegion(region, height, columns);
        var groups = new List<Group>();
        for (int lineIndex = 0; lineIndex < region.Lines.Count; lineIndex++)
        {
            Segment line = region.Lines[lineIndex];
            bool looseStart = false;
            if (lineIndex > 0)
            {
                Segment predecessor = region.Lines[lineIndex - 1];
                looseStart = Gap(predecessor.Bounds, line.Bounds) > looseThreshold;
            }

            int best = -1;
            double bestScore = -1;
            for (int i = 0; i < groups.Count; i++)
            {
                Segment previous = groups[i].Lines[^1];
                if (line.Bounds.Top < previous.Bounds.Top) continue;
                if (table && TableItem(previous, height, columns) && TableItem(line, height, columns))
                    continue;
                double confidence = AppendConfidence(groups[i], line, height, normal, looseStart);
                if (confidence < 0) continue;
                double score = HorizontalOverlap(previous.Bounds, line.Bounds) * 3 + 1 -
                               Math.Min(1, Math.Abs(previous.Bounds.Left - line.Bounds.Left) / height) +
                               1 - Math.Min(1, Gap(previous.Bounds, line.Bounds) / height) + confidence;
                if (score > bestScore)
                {
                    bestScore = score;
                    best = i;
                }
            }

            if (best < 0)
            {
                groups.Add(new Group());
                best = groups.Count - 1;
            }

            groups[best].Add(line);
        }

        groups.Sort((a, b) =>
        {
            int top = a.Bounds.Top.CompareTo(b.Bounds.Top);
            return top != 0 ? top : a.Bounds.Left.CompareTo(b.Bounds.Left);
        });
        var result = new List<Segment>(groups.Count);
        foreach (Group group in groups)
        {
            Segment output = group.Lines[0];
            bool legacyParagraph = group.Lines.Count > 1 || HasEmbeddedLineBreak(output.Text);
            var quads = new List<TextQuad>();
            var colors = new List<Rgb?>();
            var texts = new List<string>();
            var inks = new List<Rect>();
            var indices = new List<int>();
            var layerIndices = new List<int>();
            string text = "";
            for (int i = 0; i < group.Lines.Count; i++)
            {
                Segment line = group.Lines[i];
                text = i == 0 ? line.Text : Join(text, line.Text, paragraph: true);
                quads.AddRange(line.SourceLineQuads);
                colors.AddRange(line.SourceLineTextColors);
                texts.AddRange(line.SourceLineTexts);
                inks.AddRange(line.SourceLineInkBounds);
                foreach (int source in line.SourceLineIndices)
                    if (!indices.Contains(source)) indices.Add(source);
                foreach (int layerIndex in line.LayerIndices)
                    if (!layerIndices.Contains(layerIndex)) layerIndices.Add(layerIndex);
            }

            output.Text = text;
            output.Quad = group.Lines.Count > 1 ? TextQuad.FromBounds(group.Bounds) : group.Lines[0].Quad;
            output.Bounds = group.Bounds;
            output.SourceLineQuads = quads;
            output.SourceLineTextColors = colors;
            output.SourceLineTexts = texts;
            output.SourceLineInkBounds = inks;
            output.SourceLineIndices = indices;
            output.LayerIndices = layerIndices;
            output.SourceColor = RepresentativeColor(group);
            output.Paragraph = output.Paragraph || legacyParagraph || HasEmbeddedLineBreak(output.Text);
            result.Add(output);
        }

        return result;
    }

    private static OcrParagraphKind Classify(Segment paragraph, double height, bool table)
    {
        if (IsListItem(paragraph.Text)) return OcrParagraphKind.ListItem;
        if (table && paragraph.Peers > 1 && TableItem(paragraph, height, Math.Max(2, paragraph.Peers)))
            return OcrParagraphKind.TableCell;
        if (Standalone(paragraph)) return OcrParagraphKind.Label;
        return OcrParagraphKind.Paragraph;
    }

    private static Rgb RepresentativeColor(Group group)
    {
        Rgb? color = null;
        double largestArea = -1;
        foreach (Segment line in group.Lines)
        {
            if (line.SourceColor is not { } source) continue;
            double area = line.Bounds.Width * line.Bounds.Height;
            if (area > largestArea)
            {
                color = source;
                largestArea = area;
            }
        }

        if (color is { } picked) return picked;
        foreach (Segment line in group.Lines)
            if (line.SourceColor is { } fallback) return fallback;
        return Rgb.Black;
    }

    private static OcrParagraph BuildSegmentParagraph(Segment segment, IReadOnlyList<OcrTextLine> layer,
        OcrParagraphKind kind)
    {
        OcrTextLine first = FirstMember(segment, layer);
        Rgb background = RepresentativeBackground(segment, layer);
        IReadOnlyList<Rgb?> colors = segment.SourceLineTextColors;
        Rgb? representative = OcrPalette.RepresentativeTextColor(segment.SourceLineQuads, colors);
        Rgb textColor = representative ?? (background.Luma > 150 ? Rgb.Black : Rgb.White);
        bool hasColor = representative.HasValue;
        if (!hasColor && segment.LayerIndices.Count == 1 && first.HasTextColor)
        {
            textColor = first.TextColor;
            hasColor = true;
        }

        return new OcrParagraph
        {
            Text = segment.Text,
            Kind = kind,
            Quad = segment.Quad,
            SourceLineIndices = segment.SourceLineIndices,
            SourceLineQuads = segment.SourceLineQuads,
            SourceLineTextColors = segment.SourceLineTextColors,
            SourceLineTexts = segment.SourceLineTexts,
            SourceLineInkBounds = segment.SourceLineInkBounds,
            Alignment = InferAlignment(segment.SourceLineQuads),
            TextColor = textColor,
            HasTextColor = hasColor,
            BackgroundColor = background,
            Direction = first.Direction,
            Score = first.Score,
            ConfidenceKnown = first.ConfidenceKnown,
            IsParagraph = segment.Paragraph || segment.SourceLineIndices.Count > 1 ||
                          HasEmbeddedLineBreak(segment.Text),
        };
    }

    private static OcrTextLine FirstMember(Segment segment, IReadOnlyList<OcrTextLine> layer)
    {
        foreach (int index in segment.LayerIndices)
            if (index >= 0 && index < layer.Count) return layer[index];
        return layer.Count > 0 ? layer[0] : new OcrTextLine();
    }

    private static Rgb RepresentativeBackground(Segment segment, IReadOnlyList<OcrTextLine> layer)
    {
        var members = new List<OcrTextLine>();
        foreach (int index in segment.LayerIndices)
            if (index >= 0 && index < layer.Count) members.Add(layer[index]);
        if (members.Count == 0) return Rgb.White;
        OcrTextLine best = members[0];
        double bestArea = -1;
        foreach (OcrTextLine member in members)
        {
            double area = member.SourceLineQuads.Count > 0
                ? member.SourceLineQuads.Max(q => q.Bounds.Width * q.Bounds.Height)
                : member.Bounds.Width * member.Bounds.Height;
            if (area > bestArea)
            {
                bestArea = area;
                best = member;
            }
        }

        return best.BackgroundColor;
    }

    // ============ 中间结构 ============

    private static Segment NewSegment(string text, OcrTextLine line, Rect bounds, int layerIndex)
    {
        (List<int> indices, List<TextQuad> quads, List<Rgb?> colors, List<Rect> inks, List<string> sourceTexts) =
            FlattenSource(line, layerIndex, text);
        return new Segment
        {
            Text = text,
            Quad = line.Quad,
            Bounds = bounds,
            LayerIndices = new List<int> { layerIndex },
            SourceLineIndices = indices,
            SourceLineQuads = quads,
            SourceLineTextColors = colors,
            SourceLineTexts = sourceTexts,
            SourceLineInkBounds = inks,
            SourceColor = line.HasTextColor ? line.TextColor : null,
            Paragraph = line.SmartMergeTranslation,
            Peers = 1,
        };
    }

    private sealed class Segment
    {
        public string Text = "";
        public TextQuad Quad = TextQuad.Empty;
        public Rect Bounds;
        public int Peers = 1;
        public bool Paragraph;
        public bool KeyValueRow;
        public List<int> LayerIndices = new();
        public IReadOnlyList<int> SourceLineIndices = Array.Empty<int>();
        public IReadOnlyList<TextQuad> SourceLineQuads = Array.Empty<TextQuad>();
        public IReadOnlyList<Rgb?> SourceLineTextColors = Array.Empty<Rgb?>();
        public IReadOnlyList<string> SourceLineTexts = Array.Empty<string>();
        public IReadOnlyList<Rect> SourceLineInkBounds = Array.Empty<Rect>();
        public Rgb? SourceColor;

        public Segment WithText(string text, bool paragraph)
        {
            return new Segment
            {
                Text = text,
                Quad = Quad,
                Bounds = Bounds,
                Peers = Peers,
                Paragraph = paragraph,
                LayerIndices = new List<int>(LayerIndices),
                SourceLineIndices = new List<int>(SourceLineIndices),
                SourceLineQuads = new List<TextQuad>(SourceLineQuads),
                SourceLineTextColors = new List<Rgb?>(SourceLineTextColors),
                SourceLineTexts = new List<string>(SourceLineTexts),
                SourceLineInkBounds = new List<Rect>(SourceLineInkBounds),
                SourceColor = SourceColor,
                KeyValueRow = KeyValueRow,
            };
        }
    }

    private sealed class Group
    {
        public readonly List<Segment> Lines = new();
        public Rect Bounds;

        public void Add(Segment line)
        {
            Bounds = Lines.Count == 0 ? line.Bounds : Rect.Union(Bounds, line.Bounds);
            Lines.Add(line);
        }
    }
}
