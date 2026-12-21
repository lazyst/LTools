using System;

namespace LTools.Features;

/// <summary>检测输入规划：源图 → 等比限幅内容 → 右 / 下 32 对齐的 padding 尺寸。</summary>
internal readonly record struct DetectorInputPlan(
    int SourceWidth, int SourceHeight, int ContentWidth, int ContentHeight, int Width, int Height)
{
    public double ScaleX => ContentWidth / (double)SourceWidth;
    public double ScaleY => ContentHeight / (double)SourceHeight;
    public int PadRight => Width - ContentWidth;
    public int PadBottom => Height - ContentHeight;
}

/// <summary>识别宽度规划：48 像素高下，内容自然宽度、32 对齐后的张量宽度与使用宽度。</summary>
internal readonly record struct RecognitionWidthPlan(int NaturalWidth, int TensorWidth, int ResizedWidth);

/// <summary>
/// OCR 预处理与边界口径的纯逻辑（对齐 Snow Shot 的可落地部分）：
/// 右 / 下补到 32 的倍数、超限等比缩放、识别宽度下限（精度 320 / 速度 48）与 32 对齐。
/// </summary>
/// <remarks>
/// RapidOcrNet 4.2.0 不暴露检测器原生 padding 策略与识别器 <c>min_width</c> 配置：
/// 检测输入可由调用方先按本规划补边再送入，识别宽度规则只作为口径基线与后续替换依据记录。
/// </remarks>
internal static class OcrPreprocess
{
    public const int Alignment = 32;
    public const int MaxLongSide = 8192;
    public const int MaxMapPixels = 4096 * 4096;
    public const int RecognitionHeight = 48;
    public const int RecognitionMinWidthAccuracy = 320;
    public const int RecognitionMinWidthSpeed = 48;
    public const int DetectorMinSide = 30;

    /// <summary>向上对齐到 32（至少 32）。</summary>
    public static int Align32(int value)
    {
        if (value <= 0) return Alignment;
        long aligned = ((long)value + Alignment - 1) / Alignment * Alignment;
        return (int)Math.Min(aligned, int.MaxValue / Alignment * Alignment);
    }

    /// <summary>
    /// 规划检测输入：先按 32 对齐，若对齐后的图超出共享 map 限制
    /// （长边 8192、面积 4096²）则先等比缩小内容，再在右 / 下补齐到 32。
    /// </summary>
    public static DetectorInputPlan PlanDetector(int width, int height)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width), "图像尺寸必须为正。");

        if (Fits(width, height))
            return new DetectorInputPlan(width, height, width, height, Align32(width), Align32(height));

        double low = 0, high = 1;
        for (int i = 0; i < 64; i++)
        {
            double middle = (low + high) / 2;
            int cw = Math.Max(1, (int)Math.Floor(width * middle));
            int ch = Math.Max(1, (int)Math.Floor(height * middle));
            if (Fits(cw, ch)) low = middle;
            else high = middle;
        }

        int contentWidth = Math.Max(1, (int)Math.Floor(width * low));
        int contentHeight = Math.Max(1, (int)Math.Floor(height * low));
        while ((contentWidth > 1 || contentHeight > 1) && !Fits(contentWidth, contentHeight))
        {
            contentWidth = Math.Max(1, contentWidth - 1);
            contentHeight = Math.Max(1, contentHeight - 1);
        }

        return new DetectorInputPlan(width, height, contentWidth, contentHeight,
            Align32(contentWidth), Align32(contentHeight));
    }

    /// <summary>
    /// 识别宽度：自然宽度 = ceil(48 × 宽 / 高)；精度优先下限 320、速度优先下限 48；
    /// 张量宽度向上对齐到 32，有效缩放宽度不超过自然宽度。
    /// </summary>
    public static RecognitionWidthPlan PlanRecognition(int width, int height, bool speedFirst)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width), "裁剪尺寸必须为正。");

        long natural = (long)Math.Ceiling(RecognitionHeight * (double)width / height);
        natural = Math.Max(1, Math.Min(natural, int.MaxValue - Alignment));
        long floor = speedFirst ? RecognitionMinWidthSpeed : RecognitionMinWidthAccuracy;
        long target = Math.Max(natural, floor);
        long tensor = ((target + Alignment - 1) / Alignment) * Alignment;
        int resized = (int)Math.Min(natural, tensor);
        return new RecognitionWidthPlan((int)natural, (int)tensor, resized);
    }

    /// <summary>
    /// 四角像素均值（BGRA 缓冲）：每通道 <c>(四角之和 + 2) / 4</c>，与上游 <c>corner_average</c> 一致。
    /// </summary>
    public static (byte B, byte G, byte R, byte A) CornerAverageBgra(
        ReadOnlySpan<byte> pixels, int width, int height, int stride)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width), "图像尺寸必须为正。");
        if (stride < width * 4 || pixels.Length < stride * height) throw new ArgumentException("像素缓冲不足。");

        int right = width - 1, bottom = height - 1;
        int[] offsets =
        {
            0,
            right * 4,
            bottom * stride,
            bottom * stride + right * 4,
        };

        int b = 0, g = 0, r = 0, a = 0;
        foreach (int offset in offsets)
        {
            b += pixels[offset];
            g += pixels[offset + 1];
            r += pixels[offset + 2];
            a += pixels[offset + 3];
        }

        return ((byte)((b + 2) / 4), (byte)((g + 2) / 4), (byte)((r + 2) / 4), (byte)((a + 2) / 4));
    }

    private static bool Fits(int contentWidth, int contentHeight)
    {
        int paddedWidth = Align32(contentWidth);
        int paddedHeight = Align32(contentHeight);
        return paddedWidth <= MaxLongSide && paddedHeight <= MaxLongSide &&
               (long)paddedWidth * paddedHeight <= MaxMapPixels;
    }
}
