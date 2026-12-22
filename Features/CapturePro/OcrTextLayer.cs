using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using LTools.Features;

namespace LTools.Features.CapturePro;

/// <summary>识别文字层里的一行：原始框、估出来的字色 / 底色，以及可编辑的文字。</summary>
internal sealed class OcrTextLine
{
    /// <summary>在识别结果里的序号（0 起）。</summary>
    public int Index { get; init; }

    /// <summary>原始文字（<see cref="OcrTextEditModel"/> 的编辑不写回这里）。</summary>
    public string Text { get; init; } = "";

    /// <summary>这一行在源图片里的四边 quad；AABB 只通过 <see cref="Bounds"/> / <see cref="PixelBounds"/> 派生。</summary>
    public TextQuad Quad { get; init; } = TextQuad.Empty;

    /// <summary>方向；合并段沿用首个成员行的方向。</summary>
    public OcrTextDirection Direction { get; init; } = OcrTextDirection.Unknown;

    /// <summary>整行置信度（0..1）；系统 OCR 无置信度，恒为 0。</summary>
    public double Score { get; init; }

    /// <summary>置信度是否来自引擎（系统 OCR 为 false）。</summary>
    public bool ConfidenceKnown { get; init; }

    /// <summary>这一行由哪些源 OCR 行合并而来（单行 / 未合并时是自身序号）。</summary>
    public IReadOnlyList<int> SourceLineIndices { get; init; } = Array.Empty<int>();

    /// <summary>
    /// 智能合并 / 翻译段落里的逐源行 quad（原始 OCR 行没有合并时为空）。
    /// </summary>
    public IReadOnlyList<TextQuad> SourceLineQuads { get; init; } = Array.Empty<TextQuad>();

    /// <summary>
    /// 逐源行估出来的字色（与 <see cref="SourceLineQuads"/> 对齐；<c>null</c> = 该源行没估出可靠字色）。
    /// </summary>
    public IReadOnlyList<Rgb?> SourceLineTextColors { get; init; } = Array.Empty<Rgb?>();

    /// <summary>
    /// 逐源行原文（与 <see cref="SourceLineQuads"/> 对齐；<c>""</c> = 该源行没有原文）。
    /// 翻译换字后仍保留源文字，P3 用它按源行量字号上限（不拿译文长度反推源字号）。
    /// </summary>
    public IReadOnlyList<string> SourceLineTexts { get; init; } = Array.Empty<string>();

    /// <summary>
    /// 逐源行墨迹框（局部 quad 坐标，与 <see cref="SourceLineQuads"/> 对齐；<c>Rect.Empty</c> = 该源行未测量）。
    /// 合并行 / 键值行回填按各源行墨迹擦除，保留行间进度条 / 虚线引导线 / 表格线。
    /// </summary>
    public IReadOnlyList<Rect> SourceLineInkBounds { get; init; } = Array.Empty<Rect>();

    /// <summary>
    /// 这一行是智能合并出来的段落：回填按各源行墨迹擦除（见 <see cref="SourceLineInkBounds"/>），
    /// 模糊模式下仍按估出来的纯色铺底。
    /// </summary>
    public bool SmartMergeTranslation { get; init; }

    public Rect Bounds => Quad.Bounds;
    public Int32Rect PixelBounds => Quad.PixelBounds;

    /// <summary>估出来的字色（估不出时取对比色）。</summary>
    public Rgb TextColor { get; init; } = Rgb.Black;

    /// <summary>字色是**从像素里估出来的**（false = 用了对比色兜底）。</summary>
    public bool HasTextColor { get; init; }

    /// <summary>估出来的底色（文字层铺在它上面）。</summary>
    public Rgb BackgroundColor { get; init; } = Rgb.White;

    /// <summary>
    /// 译文扩展目标框（#3110）：原 quad 的单位坐标矩形（0..1），空 / 零面积 = 沿用原框。
    /// 只由译文排版分析派生，不写进持久化载荷；擦除、识别与估色仍只看 <see cref="Quad"/>。
    /// </summary>
    public Rect TranslationRect { get; init; } = Rect.Empty;

    public bool HasTranslationRect => !TranslationRect.IsEmpty && TranslationRect.Width > 0 &&
                                      TranslationRect.Height > 0 &&
                                      double.IsFinite(TranslationRect.X) &&
                                      double.IsFinite(TranslationRect.Y) &&
                                      double.IsFinite(TranslationRect.Width) &&
                                      double.IsFinite(TranslationRect.Height);

    /// <summary>
    /// 源图像素里量到的实际墨迹外接框（局部 quad 坐标 0..宽 / 0..高；空 = 未测量）。
    /// 字号上限与垂直居中用它代替检测框高粗估。
    /// </summary>
    public Rect SourceInkBounds { get; init; } = Rect.Empty;

    public bool HasSourceInkBounds => IsUsableInkBounds(SourceInkBounds);

    public static bool IsUsableInkBounds(Rect rect) =>
        !rect.IsEmpty && rect.Width > 0 && rect.Height > 0 &&
        double.IsFinite(rect.X) && double.IsFinite(rect.Y) &&
        double.IsFinite(rect.Width) && double.IsFinite(rect.Height);

    /// <summary>复制这一行并换一个译文目标框（其余字段原样保留）。</summary>
    public OcrTextLine WithTranslationRect(Rect translationRect) => new()
    {
        Index = Index,
        Text = Text,
        Quad = Quad,
        Direction = Direction,
        Score = Score,
        ConfidenceKnown = ConfidenceKnown,
        SourceLineIndices = SourceLineIndices,
        SourceLineQuads = SourceLineQuads,
        SourceLineTextColors = SourceLineTextColors,
        SourceLineTexts = SourceLineTexts,
        SourceLineInkBounds = SourceLineInkBounds,
        SmartMergeTranslation = SmartMergeTranslation,
        TextColor = TextColor,
        HasTextColor = HasTextColor,
        BackgroundColor = BackgroundColor,
        TranslationRect = translationRect,
        SourceInkBounds = SourceInkBounds,
    };

    /// <summary>复制这一行并换一份源图墨迹框（可同时替换逐源行墨迹框，其余字段原样保留）。</summary>
    public OcrTextLine WithSourceInkBounds(Rect sourceInkBounds,
        IReadOnlyList<Rect>? sourceLineInkBounds = null) => new()
    {
        Index = Index,
        Text = Text,
        Quad = Quad,
        Direction = Direction,
        Score = Score,
        ConfidenceKnown = ConfidenceKnown,
        SourceLineIndices = SourceLineIndices,
        SourceLineQuads = SourceLineQuads,
        SourceLineTextColors = SourceLineTextColors,
        SourceLineTexts = SourceLineTexts,
        SourceLineInkBounds = sourceLineInkBounds ?? SourceLineInkBounds,
        SmartMergeTranslation = SmartMergeTranslation,
        TextColor = TextColor,
        HasTextColor = HasTextColor,
        BackgroundColor = BackgroundColor,
        TranslationRect = TranslationRect,
        SourceInkBounds = sourceInkBounds,
    };
}

/// <summary>
/// 把 OCR 的行框变成「可重排的文字层」：每行一个槽位，字色 / 底色从原图像素里估。
/// </summary>
/// <remarks>
/// <para>
/// 上游 <c>screenshotocrvisuals.cpp</c> 是「逐行拟合并估算颜色」重排文字，本文件只负责
/// **数据**（槽位 + 颜色）；排版由 P3 的纯逻辑引擎 <see cref="OcrTypographyEngine"/> 统一计算
/// （真实度量走 WPF <c>OcrTextPaint</c>，自测用假度量）。
/// </para>
/// <para>
/// 颜色估算失败（花底 / 证据不足）不报错：字色退回「浅底黑字、深底白字」的对比色，
/// 底色退回白色。上游在这种情况下用主题字色，这里改对比色是因为文字层会**铺满底色**，
/// 主题字色可能正好和底色融在一起。
/// </para>
/// </remarks>
internal static class OcrTextLayer
{
    /// <summary>按行框估色，产出文字层数据（在后台线程跑：只碰像素，不碰 WPF）。</summary>
    public static IReadOnlyList<OcrTextLine> Build(IReadOnlyList<OcrLineBox> lines, OcrImage image,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (lines.Count == 0) return Array.Empty<OcrTextLine>();

        var quads = new TextQuad[lines.Count];
        for (int i = 0; i < lines.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            quads[i] = lines[i].Quad.Clamp(image.Width, image.Height);
        }

        // 对齐 Snow Shot prepareDetectedLineGeometry：颜色 / 版面 / 排版前统一拉平近水平小倾角行。
        quads = OcrLineGeometry.PrepareDetectedLineGeometry(quads, image.Width, image.Height);

        var result = new List<OcrTextLine>(lines.Count);
        for (int i = 0; i < lines.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            OcrLineBox line = lines[i];
            TextQuad quad = quads[i];
            Int32Rect box = quad.PixelBounds;

            if (box.Width <= 0 || box.Height <= 0)
            {
                result.Add(new OcrTextLine
                {
                    Index = i,
                    Text = line.Text,
                    Quad = quad.IsEmpty ? line.Quad : quad,
                    Direction = line.Direction,
                    Score = line.Score,
                    ConfidenceKnown = line.ConfidenceKnown,
                    SourceLineIndices = new[] { i },
                    BackgroundColor = Rgb.White,
                    TextColor = Rgb.Black,
                });
                continue;
            }

            Rgb classificationBackground = OcrPalette.EstimateBackground(image, quad, quads, token);
            TextQuad colorQuad = OcrPalette.TextColorSampleQuad(quad);
            Rgb? text = OcrPalette.EstimateTextColor(image, colorQuad, classificationBackground, quads, token);
            // 纯色回填在知道字色后重估：把贴近字色的粗笔画样本排除，避免字变成底色（#3039）。
            Rgb background = OcrPalette.EstimateBackground(image, quad, quads, text, token);
            Rgb textColor = text ?? OcrContrast.ContrastingTextColor(background, null);
            Rect sourceInk = OcrPalette.MeasureInkBounds(image, quad, background, textColor, token);

            result.Add(new OcrTextLine
            {
                Index = i,
                Text = line.Text,
                Quad = quad,
                Direction = line.Direction,
                Score = line.Score,
                ConfidenceKnown = line.ConfidenceKnown,
                SourceLineIndices = new[] { i },
                BackgroundColor = background,
                TextColor = textColor,
                HasTextColor = text.HasValue,
                SourceInkBounds = sourceInk,
            });
        }

        return result;
    }

    /// <summary>贴图恢复路径没有原始识别层时，用源图重新量每行的墨迹外接框。</summary>
    public static IReadOnlyList<OcrTextLine> WithMeasuredSourceInk(IReadOnlyList<OcrTextLine> lines,
        OcrImage image, CancellationToken token = default)
    {
        if (lines.Count == 0) return lines;
        var result = new List<OcrTextLine>(lines.Count);
        foreach (OcrTextLine line in lines)
        {
            token.ThrowIfCancellationRequested();
            if (line.Quad.IsEmpty && line.SourceLineQuads.Count == 0)
            {
                result.Add(line);
                continue;
            }

            if (line.SourceLineQuads.Count > 0)
            {
                IReadOnlyList<TextQuad> regions = line.SourceLineQuads;
                var rowInks = new Rect[regions.Count];
                for (int i = 0; i < regions.Count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    TextQuad row = regions[i];
                    if (row.IsEmpty)
                    {
                        rowInks[i] = Rect.Empty;
                        continue;
                    }

                    Rgb? rowColor = i < line.SourceLineTextColors.Count
                        ? line.SourceLineTextColors[i]
                        : line.HasTextColor ? line.TextColor : null;
                    Rgb rowBackground = OcrPalette.EstimateBackground(image, row, regions, rowColor, token);
                    rowInks[i] = OcrPalette.MeasureInkBounds(image, row, rowBackground, rowColor, token);
                }

                Rect singleInk = line.SourceInkBounds;
                if (regions.Count == 1 && !line.HasSourceInkBounds &&
                    OcrTextLine.IsUsableInkBounds(rowInks[0]) && line.Quad.Equals(regions[0]))
                {
                    singleInk = rowInks[0];
                }

                result.Add(line.WithSourceInkBounds(singleInk, rowInks));
                continue;
            }

            Rect ink = OcrPalette.MeasureInkBounds(image, line.Quad, line.BackgroundColor,
                line.HasTextColor ? line.TextColor : null, token);
            result.Add(line.WithSourceInkBounds(ink));
        }

        return result;
    }

    /// <summary>
    /// 没有像素可估时（冒烟 / 自检直接灌结果）的一层：白底黑字，框照行框。
    /// </summary>
    public static IReadOnlyList<OcrTextLine> FromLines(IReadOnlyList<OcrLineBox> lines)
    {
        var result = new List<OcrTextLine>(lines.Count);
        for (int i = 0; i < lines.Count; i++)
        {
            OcrLineBox line = lines[i];
            result.Add(new OcrTextLine
            {
                Index = i,
                Text = line.Text,
                Quad = line.Quad,
                Direction = line.Direction,
                Score = line.Score,
                ConfidenceKnown = line.ConfidenceKnown,
                SourceLineIndices = new[] { i },
                BackgroundColor = Rgb.White,
                TextColor = Rgb.Black,
            });
        }

        return result;
    }
}
