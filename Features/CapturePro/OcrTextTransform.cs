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
        Smart => "按版面（列 / 表格 / 标签 / 列表 / 行距）把断行的句子接回段落",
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

        if (format == OcrFormatting.Remove)
        {
            OcrTextLine all = AllLine(baselineTexts, baselineLayer, marks);
            return new OcrTransformResult(new[] { all.Text }, new[] { all });
        }

        if (format == OcrFormatting.Smart)
        {
            IReadOnlyList<OcrParagraph> paragraphs = OcrLayoutAnalyzer.Analyze(baselineTexts, baselineLayer);
            var texts = new List<string>(paragraphs.Count);
            var layer = new List<OcrTextLine>(paragraphs.Count);
            for (int i = 0; i < paragraphs.Count; i++)
            {
                OcrParagraph paragraph = paragraphs[i];
                string text = marks == OcrPunctuation.None
                    ? paragraph.Text
                    : ApplyPunctuation(paragraph.Text, marks);
                texts.Add(text);
                Rect sourceInk = Rect.Empty;
                if (paragraph.SourceLineIndices.Count == 1)
                {
                    int sourceIndex = paragraph.SourceLineIndices[0];
                    if (sourceIndex >= 0 && sourceIndex < baselineLayer.Count &&
                        baselineLayer[sourceIndex].Quad.Equals(paragraph.Quad))
                    {
                        sourceInk = baselineLayer[sourceIndex].SourceInkBounds;
                    }
                }

                layer.Add(new OcrTextLine
                {
                    Index = i,
                    Text = text,
                    Quad = paragraph.Quad,
                    Direction = paragraph.Direction,
                    Score = paragraph.Score,
                    ConfidenceKnown = paragraph.ConfidenceKnown,
                    SourceLineIndices = paragraph.SourceLineIndices,
                    SourceLineQuads = paragraph.SourceLineQuads,
                    SourceLineTextColors = paragraph.SourceLineTextColors,
                    SourceLineTexts = paragraph.SourceLineTexts,
                    SourceLineInkBounds = paragraph.SourceLineInkBounds,
                    SmartMergeTranslation = paragraph.IsParagraph,
                    TextColor = paragraph.TextColor,
                    HasTextColor = paragraph.HasTextColor,
                    BackgroundColor = paragraph.BackgroundColor,
                    SourceInkBounds = sourceInk,
                });
            }

            return new OcrTransformResult(texts, layer);
        }

        List<OcrTextLine> individual = Individual(baselineTexts, baselineLayer, marks);
        var lines = new List<string>(individual.Count);
        foreach (OcrTextLine line in individual) lines.Add(line.Text);
        return new OcrTransformResult(lines, individual);
    }

    /// <summary>智能排版只有它自己：把行接成段落的文本（自测与界面共用同一份版面分析）。</summary>
    public static IReadOnlyList<string> SmartTexts(IReadOnlyList<string> baselineTexts,
        IReadOnlyList<OcrTextLine> baselineLayer)
    {
        if (baselineLayer.Count == 0) return Array.Empty<string>();
        return OcrLayoutAnalyzer.ParagraphTexts(baselineTexts, baselineLayer);
    }

    // ============ 分组（smart 统一走 OcrLayoutAnalyzer，不留第二套启发式） ============

    private static List<OcrTextLine> Individual(IReadOnlyList<string> texts,
        IReadOnlyList<OcrTextLine> layer, string marks)
    {
        var result = new List<OcrTextLine>(layer.Count);
        for (int i = 0; i < layer.Count; i++)
        {
            OcrTextLine source = layer[i];
            string text = i < texts.Count ? texts[i] : source.Text;
            result.Add(Clone(source, i, marks == OcrPunctuation.None ? text : ApplyPunctuation(text, marks)));
        }

        return result;
    }

    private static OcrTextLine AllLine(IReadOnlyList<string> texts, IReadOnlyList<OcrTextLine> layer,
        string marks)
    {
        int count = Math.Max(texts.Count, layer.Count);
        var sb = new StringBuilder();
        var quads = new List<TextQuad>(layer.Count);
        var sourceQuads = new List<TextQuad>();
        var sourceColors = new List<Rgb?>();
        var sourceTexts = new List<string>();
        var sourceInks = new List<Rect>();
        var indices = new List<int>();
        for (int i = 0; i < count; i++)
        {
            string text = i < texts.Count ? texts[i] : i < layer.Count ? layer[i].Text : "";
            if (text.Length > 0) sb.Append(text);
            if (i >= layer.Count) continue;
            OcrTextLine member = layer[i];
            quads.Add(member.Quad);
            AppendSource(member, sourceQuads, sourceColors, sourceInks, sourceTexts, text);
            AppendSourceIndices(member, indices);
        }

        string mergedText = marks == OcrPunctuation.None ? sb.ToString() : ApplyPunctuation(sb.ToString(), marks);
        OcrTextLine first = layer[0];
        Rgb background = RepresentativeBackground(layer);
        Rgb? representative = OcrPalette.RepresentativeTextColor(sourceQuads, sourceColors);
        Rgb textColor = representative ?? (background.Luma > 150 ? Rgb.Black : Rgb.White);
        return new OcrTextLine
        {
            Index = 0,
            Text = mergedText,
            Quad = UnionQuads(quads, first),
            Direction = first.Direction,
            Score = first.Score,
            ConfidenceKnown = first.ConfidenceKnown,
            SourceLineIndices = indices,
            SourceLineQuads = sourceQuads,
            SourceLineTextColors = sourceColors,
            SourceLineTexts = sourceTexts,
            SourceLineInkBounds = sourceInks,
            SmartMergeTranslation = false,
            TextColor = textColor,
            HasTextColor = representative.HasValue,
            BackgroundColor = background,
            SourceInkBounds = layer.Count == 1 ? first.SourceInkBounds : Rect.Empty,
        };
    }

    private static OcrTextLine Clone(OcrTextLine source, int index, string text)
    {
        IReadOnlyList<int> indices = source.SourceLineIndices.Count > 0
            ? source.SourceLineIndices
            : new[] { source.Index };
        return new OcrTextLine
        {
            Index = index,
            Text = text,
            Quad = source.Quad,
            Direction = source.Direction,
            Score = source.Score,
            ConfidenceKnown = source.ConfidenceKnown,
            SourceLineIndices = indices,
            SourceLineQuads = source.SourceLineQuads,
            SourceLineTextColors = source.SourceLineTextColors,
            SourceLineTexts = source.SourceLineTexts,
            SourceLineInkBounds = source.SourceLineInkBounds,
            SmartMergeTranslation = source.SmartMergeTranslation,
            TextColor = source.TextColor,
            HasTextColor = source.HasTextColor,
            BackgroundColor = source.BackgroundColor,
            SourceInkBounds = source.SourceInkBounds,
        };
    }

    private static void AppendSource(OcrTextLine member, List<TextQuad> quads, List<Rgb?> colors,
        List<Rect> inks, List<string> texts, string fallbackText)
    {
        if (member.SourceLineQuads.Count > 0)
        {
            for (int i = 0; i < member.SourceLineQuads.Count; i++)
            {
                quads.Add(member.SourceLineQuads[i]);
                colors.Add(i < member.SourceLineTextColors.Count ? member.SourceLineTextColors[i] : null);
                inks.Add(i < member.SourceLineInkBounds.Count ? member.SourceLineInkBounds[i] : Rect.Empty);
                texts.Add(i < member.SourceLineTexts.Count && !string.IsNullOrEmpty(member.SourceLineTexts[i])
                    ? member.SourceLineTexts[i]
                    : i == 0 ? fallbackText : "");
            }
        }
        else
        {
            quads.Add(member.Quad);
            colors.Add(member.HasTextColor ? member.TextColor : null);
            inks.Add(member.SourceInkBounds);
            texts.Add(fallbackText);
        }
    }

    private static void AppendSourceIndices(OcrTextLine line, List<int> indices)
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

    private static TextQuad UnionQuads(IReadOnlyList<TextQuad> quads, OcrTextLine fallback)
    {
        if (quads.Count == 0) return fallback.Quad;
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

    private static Rgb RepresentativeBackground(IReadOnlyList<OcrTextLine> members)
    {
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
}
