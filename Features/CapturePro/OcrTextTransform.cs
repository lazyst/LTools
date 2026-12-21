using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows;

namespace LTools.Features.CapturePro;

/// <summary>识别文字的「排版」选项（照上游 <c>ocrFormattingOptions</c>）。</summary>
internal static class OcrFormatting
{
    /// <summary>不做排版（原样保留 OCR 的行）。</summary>
    public const string None = "none";

    /// <summary>保留换行（与「不做排版」等价，但显式写在工具栏上）。</summary>
    public const string Keep = "keep";

    /// <summary>去掉所有换行，把整段接成一行。</summary>
    public const string Remove = "remove";

    /// <summary>智能排版：按版面把断行的句子接回段落。</summary>
    public const string Smart = "smart";

    /// <summary>下拉顺序（照上游）。</summary>
    public static readonly IReadOnlyList<string> Keys = new[] { None, Keep, Remove, Smart };

    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return None;
        string trimmed = value.Trim();
        foreach (string key in Keys)
            if (string.Equals(key, trimmed, StringComparison.OrdinalIgnoreCase)) return key;

        return None;
    }

    public static string LabelOf(string? value) => Normalize(value) switch
    {
        Keep => "保留换行",
        Remove => "去掉换行",
        Smart => "智能排版",
        _ => "不排版",
    };

    public static string Describe(string? value) => Normalize(value) switch
    {
        Keep => "原样保留 OCR 的行，不合并",
        Remove => "把所有行接成一行（适合再贴进别的编辑器）",
        Smart => "按版面把断行的句子接回段落（按行距与字号差不合并）",
        _ => "原样显示识别结果",
    };
}

/// <summary>识别文字的「标点」选项（照上游 <c>ocrPunctuationOptions</c>）。</summary>
internal static class OcrPunctuation
{
    public const string None = "none";
    public const string Half = "half";
    public const string Full = "full";

    /// <summary>下拉顺序（照上游）。</summary>
    public static readonly IReadOnlyList<string> Keys = new[] { None, Half, Full };

    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return None;
        string trimmed = value.Trim();
        foreach (string key in Keys)
            if (string.Equals(key, trimmed, StringComparison.OrdinalIgnoreCase)) return key;

        return None;
    }

    public static string LabelOf(string? value) => Normalize(value) switch
    {
        Half => "半角标点",
        Full => "全角标点",
        _ => "不转换",
    };

    public static string Describe(string? value) => Normalize(value) switch
    {
        Half => "把全角标点换成半角（，→ ,）",
        Full => "把半角标点换成全角（, → ，）",
        _ => "标点保持识别结果",
    };
}

/// <summary>一次排版转换的结果：新的行文本 + 新的文字层（行数可能与原层不同）。</summary>
internal sealed record OcrTransformResult(IReadOnlyList<string> Lines, IReadOnlyList<OcrTextLine> Layer);

/// <summary>
/// 识别文字的排版与标点转换（照上游 <c>screenshotocrtexttransform.cpp</c> + <c>screenshotocrtexteditingsession</c>）。
/// </summary>
/// <remarks>
/// <para>
/// 上游的语义是**整段重排**：第一次选择非「无」的选项时记一份基线文本，之后每次变换都从基线重算
/// （所以「半角 → 全角 → 半角」不会叠加出错）；两个选项都回到「无」= 恢复基线（这会丢掉变换期间的编辑，
/// 上游也是这个行为）。<c>smart</c> 用版面聚出来的段落文本。
/// </para>
/// <para>
/// 与上游的差别在**落点**：上游是把新文本塞回 <c>QTextDocument</c> 再重新布局；本项目的文字层是
/// 「模型行 ↔ OCR 行框」一一对应的，所以这里同时给出**合并后的行框**（段落取成员行的并集），
/// 界面据此重建文字层，文字才画在正确的位置上。
/// </para>
/// </remarks>
internal static class OcrTextTransform
{
    private const string Ascii = "!\"#$%&'()*+,-./:;<=>?@[\\]^_`{|}~";

    private const string Wide = "！＂＃＄％＆＇（）＊＋，－．／：；＜＝＞？＠［＼］＾＿｀｛｜｝～";

    /// <summary>去掉所有换行（照上游 <c>removeOcrLineBreaks</c>：只删 <c>\n</c>）。</summary>
    public static string RemoveLineBreaks(string text) =>
        (text ?? "").Replace("\r", "", StringComparison.Ordinal).Replace("\n", "", StringComparison.Ordinal);

    /// <summary>半角 ↔ 全角标点（照上游 <c>convertOcrPunctuation</c> 的 32 个字符表）。</summary>
    public static string ConvertPunctuation(string text, bool fullWidth)
    {
        string source = text ?? "";
        var sb = new StringBuilder(source.Length);
        foreach (char c in source)
        {
            if (fullWidth)
            {
                int index = Ascii.IndexOf(c, StringComparison.Ordinal);
                if (index >= 0)
                {
                    sb.Append(Wide[index]);
                    continue;
                }
            }
            else
            {
                int index = Wide.IndexOf(c, StringComparison.Ordinal);
                if (index >= 0)
                {
                    sb.Append(Ascii[index]);
                    continue;
                }
            }

            sb.Append(c);
        }

        return sb.ToString();
    }

    /// <summary>只做标点转换（排版另外算）。</summary>
    public static string ApplyPunctuation(string text, string punctuation) =>
        OcrPunctuation.Normalize(punctuation) switch
        {
            OcrPunctuation.Half => ConvertPunctuation(text, false),
            OcrPunctuation.Full => ConvertPunctuation(text, true),
            _ => text ?? "",
        };

    /// <summary>
    /// 从基线算一次变换。返回的新文字层行数可能与基线不同（<c>remove</c> 合成一行、<c>smart</c> 按段落合并）。
    /// </summary>
    public static OcrTransformResult Apply(IReadOnlyList<string> baselineTexts,
        IReadOnlyList<OcrTextLine> baselineLayer, string formatting, string punctuation)
    {
        string format = OcrFormatting.Normalize(formatting);
        string marks = OcrPunctuation.Normalize(punctuation);

        if (baselineLayer.Count == 0)
            return new OcrTransformResult(Array.Empty<string>(), Array.Empty<OcrTextLine>());

        List<Span> spans = format switch
        {
            OcrFormatting.Remove => new List<Span> { All(baselineTexts, baselineLayer) },
            OcrFormatting.Smart => Paragraphs(baselineTexts, baselineLayer),
            _ => Individual(baselineTexts, baselineLayer),
        };

        var texts = new List<string>(spans.Count);
        var layer = new List<OcrTextLine>(spans.Count);
        for (int i = 0; i < spans.Count; i++)
        {
            Span span = spans[i];
            string text = marks == OcrPunctuation.None ? span.Text : ApplyPunctuation(span.Text, marks);
            texts.Add(text);
            layer.Add(new OcrTextLine
            {
                Index = i,
                Text = text,
                Quad = span.Quad,
                Direction = span.Direction,
                Score = span.Score,
                ConfidenceKnown = span.ConfidenceKnown,
                SourceLineIndices = span.SourceLineIndices,
                SourceLineQuads = span.SourceLineQuads,
                SourceLineTextColors = span.SourceLineTextColors,
                SmartMergeTranslation = span.SmartMergeTranslation,
                TextColor = span.TextColor,
                HasTextColor = span.HasTextColor,
                BackgroundColor = span.BackgroundColor,
                FontSize = span.FontSize,
            });
        }

        return new OcrTransformResult(texts, layer);
    }

    /// <summary>智能排版只有它自己：把行接成段落的文本（自测与界面共用）。</summary>
    public static IReadOnlyList<string> SmartTexts(IReadOnlyList<string> baselineTexts,
        IReadOnlyList<OcrTextLine> baselineLayer)
    {
        if (baselineLayer.Count == 0) return Array.Empty<string>();
        List<Span> spans = Paragraphs(baselineTexts, baselineLayer);
        var texts = new List<string>(spans.Count);
        foreach (Span span in spans) texts.Add(span.Text);
        return texts;
    }

    // ============ 分组 ============

    private static List<Span> Individual(IReadOnlyList<string> texts, IReadOnlyList<OcrTextLine> layer)
    {
        var spans = new List<Span>(layer.Count);
        for (int i = 0; i < layer.Count; i++)
        {
            OcrTextLine line = layer[i];
            spans.Add(new Span(i < texts.Count ? texts[i] : line.Text, line));
        }

        return spans;
    }

    private static Span All(IReadOnlyList<string> texts, IReadOnlyList<OcrTextLine> layer)
    {
        int count = Math.Max(texts.Count, layer.Count);
        var sb = new StringBuilder();
        var quads = new List<TextQuad>(layer.Count);
        for (int i = 0; i < count; i++)
        {
            string text = i < texts.Count ? texts[i] : i < layer.Count ? layer[i].Text : "";
            if (text.Length > 0) sb.Append(text);
            if (i < layer.Count) quads.Add(layer[i].Quad);
        }

        return Merged(sb.ToString(), Union(quads, layer), layer, layer.Count > 0 ? layer[0] : null,
            MedianBaseFont(layer), CollectSourceIndices(layer), smart: false);
    }

    /// <summary>
    /// 智能排版的分组：纵向间距超过中位行高的 0.75、或行高差超过 1.6 倍就另起一段；
    /// 以列表记号开头的行自己一段（不再与上一行接起来）。
    /// </summary>
    private static List<Span> Paragraphs(IReadOnlyList<string> texts, IReadOnlyList<OcrTextLine> layer)
    {
        var spans = new List<Span>();
        var heights = new List<int>(layer.Count);
        foreach (OcrTextLine line in layer) heights.Add(Math.Max(1, line.PixelBounds.Height));
        heights.Sort();
        int median = Math.Max(1, heights[heights.Count / 2]);
        int maxGap = Math.Max(2, (int)Math.Round(median * 0.75));

        var current = new StringBuilder();
        var quads = new List<TextQuad>(4);
        var members = new List<OcrTextLine>(4);
        OcrTextLine? first = null;
        int currentHeight = 0;
        int bottom = 0;

        void Flush()
        {
            if (current.Length == 0 && quads.Count == 0) return;
            spans.Add(Merged(current.ToString(), Union(quads, layer), members, first,
                MedianBaseFont(members), CollectSourceIndices(members), smart: true));
            current.Clear();
            quads.Clear();
            members.Clear();
            first = null;
            currentHeight = 0;
            bottom = 0;
        }

        for (int i = 0; i < layer.Count; i++)
        {
            OcrTextLine line = layer[i];
            string text = (i < texts.Count ? texts[i] : line.Text).Trim();
            if (text.Length == 0) continue;

            Int32Rect bounds = line.PixelBounds;
            bool listItem = ConversionDocument.StartsListItem(text);
            if (quads.Count > 0)
            {
                int gap = bounds.Y - bottom;
                bool tooFar = gap > maxGap;
                bool differentSize = currentHeight > 0 &&
                                     (bounds.Height > currentHeight * 1.6 ||
                                      bounds.Height * 1.6 < currentHeight);
                if (tooFar || differentSize || listItem) Flush();
            }

            if (current.Length > 0) ConversionDocument.JoinText(current, text);
            else current.Append(text);

            first ??= line;
            quads.Add(line.Quad);
            members.Add(line);
            currentHeight = bounds.Height;
            bottom = bounds.Y + bounds.Height;
        }

        Flush();
        return spans;
    }

    /// <summary>
    /// 合并出来的段用哪个起始字号：成员行字号（槽高 82%）的中位数。
    /// </summary>
    /// <remarks>
    /// 照上游 <c>setScreenshotOcrTranslationFontCaps</c>（<c>fontSizeCapRatio</c> = 成员行字号的
    /// 中位数）：段框比单行高得多，按框高给字号会把一段字撑成一两行巨字。
    /// 单行段返回 <c>null</c>，仍按槽高算（与不合并时完全一致）。
    /// </remarks>
    private static double? MedianBaseFont(IReadOnlyList<OcrTextLine> lines)
    {
        if (lines.Count <= 1) return null;

        var sizes = new List<double>(lines.Count);
        foreach (OcrTextLine line in lines)
            sizes.Add(line.FontSize is > 0
                ? line.FontSize.Value
                : Math.Max(6, line.PixelBounds.Height * 0.82));

        sizes.Sort();
        return (sizes[(sizes.Count - 1) / 2] + sizes[sizes.Count / 2]) / 2;
    }

    private static TextQuad Union(List<TextQuad> quads, IReadOnlyList<OcrTextLine> layer)
    {
        if (quads.Count == 0) return layer.Count > 0 ? layer[0].Quad : TextQuad.Empty;

        int left = int.MaxValue, top = int.MaxValue, right = int.MinValue, bottom = int.MinValue;
        foreach (TextQuad quad in quads)
        {
            Int32Rect box = quad.PixelBounds;
            left = Math.Min(left, box.X);
            top = Math.Min(top, box.Y);
            right = Math.Max(right, box.X + Math.Max(1, box.Width));
            bottom = Math.Max(bottom, box.Y + Math.Max(1, box.Height));
        }

        return TextQuad.FromRect(left, top, Math.Max(1, right - left), Math.Max(1, bottom - top));
    }

    private static IReadOnlyList<int> CollectSourceIndices(IReadOnlyList<OcrTextLine> lines)
    {
        var indices = new List<int>();
        foreach (OcrTextLine line in lines)
        {
            if (line.SourceLineIndices.Count > 0)
            {
                foreach (int source in line.SourceLineIndices)
                    if (!indices.Contains(source)) indices.Add(source);
            }
            else if (!indices.Contains(line.Index))
            {
                indices.Add(line.Index);
            }
        }

        return indices;
    }

    /// <summary>
    /// 合并出来的段：收集每个源行 quad / 字色，代表字色取有效且面积最大的源行（不取首行、不混色）；
    /// 背景色同样取面积最大的来源行，避免段落底色跟着首行跑。
    /// </summary>
    private static Span Merged(string text, TextQuad quad, IReadOnlyList<OcrTextLine> members,
        OcrTextLine? first, double? fontSize, IReadOnlyList<int> sourceIndices, bool smart)
    {
        var sourceQuads = new List<TextQuad>();
        var sourceColors = new List<Rgb?>();
        foreach (OcrTextLine member in members)
        {
            if (member.SourceLineQuads.Count > 0)
            {
                for (int i = 0; i < member.SourceLineQuads.Count; i++)
                {
                    sourceQuads.Add(member.SourceLineQuads[i]);
                    sourceColors.Add(i < member.SourceLineTextColors.Count
                        ? member.SourceLineTextColors[i]
                        : null);
                }
            }
            else
            {
                sourceQuads.Add(member.Quad);
                sourceColors.Add(member.HasTextColor ? member.TextColor : null);
            }
        }

        Rgb background = RepresentativeBackground(members);
        Rgb? representative = OcrPalette.RepresentativeTextColor(sourceQuads, sourceColors);
        Rgb textColor = representative ?? (background.Luma > 150 ? Rgb.Black : Rgb.White);
        return new Span(text, quad, first, fontSize, sourceIndices, sourceQuads, sourceColors,
            smart, background, textColor, representative.HasValue);
    }

    private static Rgb RepresentativeBackground(IReadOnlyList<OcrTextLine> members)
    {
        if (members.Count == 0) return Rgb.White;
        Rgb best = members[0].BackgroundColor;
        double bestArea = -1;
        foreach (OcrTextLine member in members)
        {
            double area = member.SourceLineQuads.Count > 0
                ? member.SourceLineQuads.Max(q => q.Bounds.Width * q.Bounds.Height)
                : member.Bounds.Width * member.Bounds.Height;
            if (area > bestArea)
            {
                bestArea = area;
                best = member.BackgroundColor;
            }
        }

        return best;
    }

    /// <summary>分组结果：合并出来的文本 + 成员 quad 的并集 + 来源行几何 / 颜色。</summary>
    private sealed class Span
    {
        public Span(string text, TextQuad quad, OcrTextLine? first, double? fontSize,
            IReadOnlyList<int> sourceIndices, IReadOnlyList<TextQuad>? sourceLineQuads,
            IReadOnlyList<Rgb?>? sourceLineTextColors, bool smartMergeTranslation,
            Rgb background, Rgb textColor, bool hasTextColor)
        {
            Text = text;
            Quad = quad;
            FontSize = fontSize;
            SourceLineIndices = sourceIndices;
            SourceLineQuads = sourceLineQuads ?? Array.Empty<TextQuad>();
            SourceLineTextColors = sourceLineTextColors ?? Array.Empty<Rgb?>();
            SmartMergeTranslation = smartMergeTranslation;
            BackgroundColor = background;
            TextColor = textColor;
            HasTextColor = hasTextColor;
            if (first == null) return;

            Direction = first.Direction;
            Score = first.Score;
            ConfidenceKnown = first.ConfidenceKnown;
            FontSize ??= first.FontSize;
        }

        public Span(string text, OcrTextLine source)
            : this(text, source.Quad, source, source.FontSize,
                CollectSourceIndices(new[] { source }), source.SourceLineQuads,
                source.SourceLineTextColors, source.SmartMergeTranslation, source.BackgroundColor,
                source.TextColor, source.HasTextColor)
        {
        }

        public string Text { get; }
        public TextQuad Quad { get; }
        public OcrTextDirection Direction { get; } = OcrTextDirection.Unknown;
        public double Score { get; }
        public bool ConfidenceKnown { get; }
        public IReadOnlyList<int> SourceLineIndices { get; }
        public IReadOnlyList<TextQuad> SourceLineQuads { get; }
        public IReadOnlyList<Rgb?> SourceLineTextColors { get; }
        public bool SmartMergeTranslation { get; }
        public Rgb TextColor { get; } = Rgb.Black;
        public bool HasTextColor { get; }
        public Rgb BackgroundColor { get; } = Rgb.White;
        public double? FontSize { get; }
    }
}
