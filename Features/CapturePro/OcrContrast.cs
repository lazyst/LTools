using System;

namespace LTools.Features.CapturePro;

/// <summary>
/// 亮度范围与文字对比度（照上游 <c>screenshotocrluminance.h</c> / <c>screenshotocrpresentation.cpp</c>）：
/// sRGB 相对亮度、3.0 对比度阈值、空范围 = 未采到样。
/// </summary>
/// <remarks>
/// 两端元组是「背景亮度的最小 / 最大值」，不是平均：一段文字要在背景最不利的一端仍读得清。
/// 文字色本身读得清就保留原色（红字 / 灰字不被强行改成黑或白），读不清才退到黑 / 白里对比更高的一端。
/// </remarks>
internal readonly record struct OcrLuminanceRange(double Minimum, double Maximum)
{
    public const double MinimumContrast = 3.0;

    /// <summary>空范围（没采到任何不透明样本）。</summary>
    public static OcrLuminanceRange Empty => new(1.0, 0.0);

    public bool IsEmpty => Minimum > Maximum;

    public OcrLuminanceRange Including(double luminance) =>
        new(Math.Min(Minimum, luminance), Math.Max(Maximum, luminance));

    /// <summary>这个字色在范围内是否仍达到 3.0 对比度（空范围不否决）。</summary>
    public bool Readable(double inkLuminance) =>
        IsEmpty || inkLuminance + 0.05 >= MinimumContrast * (Maximum + 0.05) ||
        Minimum + 0.05 >= MinimumContrast * (inkLuminance + 0.05);

    /// <summary>
    /// 保留读得清的原字色；缺失或对比度不足时在黑 / 白里按背景最不利的一端挑更高对比的一边。
    /// </summary>
    public Rgb ContrastingTextColor(Rgb? source)
    {
        if (IsEmpty) return source ?? Rgb.Black;
        if (source is Rgb ink && Readable(OcrContrast.RelativeLuminance(ink))) return ink;
        return (Minimum + 0.05) / 0.05 >= 1.05 / (Maximum + 0.05) ? Rgb.Black : Rgb.White;
    }
}

/// <summary>sRGB 线性化、相对亮度与回退字色（纯逻辑，自测直接断言）。</summary>
internal static class OcrContrast
{
    /// <summary>sRGB 8-bit 通道线性化（双精度，和上游 <c>linearChannel</c> 一致）。</summary>
    public static double LinearChannel(byte channel)
    {
        double value = channel / 255.0;
        return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
    }

    public static double RelativeLuminance(Rgb color) =>
        0.2126 * LinearChannel(color.R) + 0.7152 * LinearChannel(color.G) +
        0.0722 * LinearChannel(color.B);

    /// <summary>纯色背景上的文字对比色（上游 <c>screenshotOcrContrastingTextColor</c>）。</summary>
    public static Rgb ContrastingTextColor(Rgb background, Rgb? source)
    {
        double fill = RelativeLuminance(background);
        return new OcrLuminanceRange(fill, fill).ContrastingTextColor(source);
    }
}
