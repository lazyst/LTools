using System;
using System.Collections.Generic;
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
    /// 这一行是智能合并出来的段落：填充整段 quad，并叠加每个 <see cref="SourceLineQuads"/> 的外扩区；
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
    /// 起始字号（源图像素）；<c>null</c> = 按槽高的 82% 算。
    /// </summary>
    /// <remarks>
    /// 排版 / 翻译把多行合并成一段时，段框比单行高得多，再按槽高给字号会大得离谱
    /// （上游用 <c>fontSizeCapRatio</c> 取成员行字号的中位数，并在段框里折行）。这里就是那个中位数：
    /// 设了它之后行内文字按这个字号排版并在框里折行，不再按单行宽度缩。
    /// </remarks>
    public double? FontSize { get; init; }
}

/// <summary>
/// 把 OCR 的行框变成「可重排的文字层」：每行一个槽位，字色 / 底色从原图像素里估。
/// </summary>
/// <remarks>
/// <para>
/// 上游 <c>screenshotocrvisuals.cpp</c> 是「逐行拟合并估算颜色」重排文字，本文件只负责
/// **数据**（槽位 + 颜色）；字号拟合在界面层（<c>CaptureOcrCanvas</c>）用真实
/// <see cref="System.Windows.Media.FormattedText"/> 量宽，因为字体度量必须跑在 UI 线程。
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
    public static IReadOnlyList<OcrTextLine> Build(IReadOnlyList<OcrLineBox> lines, OcrImage image)
    {
        if (lines.Count == 0) return Array.Empty<OcrTextLine>();

        var quads = new TextQuad[lines.Count];
        for (int i = 0; i < lines.Count; i++)
            quads[i] = lines[i].Quad.Clamp(image.Width, image.Height);

        var result = new List<OcrTextLine>(lines.Count);
        for (int i = 0; i < lines.Count; i++)
        {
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

            Rgb background = OcrPalette.EstimateBackground(image, quad, quads);
            Rgb? text = OcrPalette.EstimateTextColor(image, quad, background, quads);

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
                TextColor = text ?? (background.Luma > 150 ? Rgb.Black : Rgb.White),
                HasTextColor = text.HasValue,
            });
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

    /// <summary>
    /// 一行的**起始字号**（源图像素）：槽高的 82%，再按量出来的宽度收回。
    /// </summary>
    /// <remarks>
    /// 上游是「整段行内缩放 + 保持行距」，本项目的识别结果没有段落信息（只有逐行框），
    /// 所以逐行拟合：字号先按槽高给，量出来太宽就等比缩，最小 6 px。
    /// </remarks>
    public static double FitFontSize(double baseSize, double measuredWidth, double availableWidth)
    {
        if (baseSize <= 0) return 6;
        if (measuredWidth <= 0 || availableWidth <= 0) return baseSize;
        double limit = availableWidth * 0.98;
        return measuredWidth <= limit ? baseSize : Math.Max(6, baseSize * limit / measuredWidth);
    }
}
