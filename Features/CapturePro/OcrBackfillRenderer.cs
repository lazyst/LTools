using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LTools.Features.CapturePro;

/// <summary>
/// P2 背景回填的统一像素渲染：纯色 / 模糊规划、只读源图、掩码合成。
/// </summary>
/// <remarks>
/// 屏幕画布（<c>CaptureOcrCanvas</c>）与导出图（<c>OcrImageRenderer</c>）都调用这里，不再各自按行拼矩形
/// 或逐行裁块模糊。背景填充（<c>background_fill</c>）永远铺不透明纯色；模糊（<c>blur</c>）只对普通行做一次
/// 降采样高斯并叠 50% 容器底色，智能合并段落仍铺纯色；纯色区域最后按行序覆盖，所以纯色赢重叠、顺序稳定。
/// </remarks>
internal static class OcrBackfillRenderer
{
    /// <summary>容器底色（模糊模式叠在上面的主题色；非 UI 线程不要调）。</summary>
    public static Color ContainerColor() =>
        (Application.Current?.TryFindResource("SurfaceBrush") as SolidColorBrush)?.Color ?? Colors.White;

    public static Rgb ToRgb(Color color) => new(color.R, color.G, color.B);

    /// <summary>按屏幕 / 导出共用的回填算法生成整张底图（纯 BGRA 版本，便于自测）。</summary>
    public static byte[] BuildBackgroundBgra(byte[]? sourcePixels, int sourceWidth, int sourceHeight,
        int width, int height, IReadOnlyList<OcrTextLine> lines, bool useSourceBase,
        bool fillBackground, string? fillStyle, double devicePixelRatio, Rgb containerColor,
        CancellationToken token = default) =>
        BuildBackgroundBgra(sourcePixels, sourceWidth, sourceHeight, width, height, lines,
            useSourceBase, fillBackground, fillStyle, devicePixelRatio, containerColor, out _, token);

    /// <summary>同 <see cref="BuildBackgroundBgra(byte[],int,int,int,int,IReadOnlyList{OcrTextLine},bool,bool,string?,double,Rgb,CancellationToken)"/>，
    /// 并返回模糊底图上逐行的背景亮度范围（纯色回填行保持空范围）。</summary>
    public static byte[] BuildBackgroundBgra(byte[]? sourcePixels, int sourceWidth, int sourceHeight,
        int width, int height, IReadOnlyList<OcrTextLine> lines, bool useSourceBase,
        bool fillBackground, string? fillStyle, double devicePixelRatio, Rgb containerColor,
        out OcrLuminanceRange[] blurRanges, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        blurRanges = new OcrLuminanceRange[lines.Count];
        for (int i = 0; i < blurRanges.Length; i++) blurRanges[i] = OcrLuminanceRange.Empty;
        if (width < 1 || height < 1) return Array.Empty<byte>();

        int stride = width * 4;
        var destination = new byte[stride * height];
        bool hasSource = sourcePixels != null && sourceWidth > 0 && sourceHeight > 0 &&
                         sourcePixels.Length >= (long)sourceWidth * sourceHeight * 4;
        bool sourceMatches = hasSource && sourceWidth == width && sourceHeight == height;

        if (useSourceBase && sourceMatches)
            Buffer.BlockCopy(sourcePixels!, 0, destination, 0, destination.Length);
        else
            FillWhite(destination);
        token.ThrowIfCancellationRequested();

        if (!fillBackground || lines.Count == 0) return destination;

        bool wantsBlur = OcrFillStyle.IsBlur(fillStyle);
        bool canBlur = wantsBlur && hasSource;
        // 没有源图可模糊时按纯色兜底（绝不把 background_fill 退成模糊）。
        OcrBackfillPlan plan = OcrBackfillPlanner.Plan(lines, width, height,
            solidBackgroundFill: !canBlur);
        token.ThrowIfCancellationRequested();

        if (canBlur)
        {
            OcrPixelRegion blur = plan.BlurRegion();
            if (!blur.IsEmpty)
            {
                OcrBlur.ApplyGaussian(sourcePixels!, sourceWidth, sourceHeight, sourceWidth * 4,
                    destination, width, height, stride, blur,
                    OcrFillStyle.DeviceSigma(devicePixelRatio), containerColor,
                    OcrFillStyle.BackgroundBlendAmount);
                token.ThrowIfCancellationRequested();
            }
        }

        foreach (OcrBackfillLinePlan entry in plan.Lines)
        {
            token.ThrowIfCancellationRequested();
            if (!entry.Solid && canBlur) continue;
            FillRegion(destination, width, height, stride, entry.Region, entry.Line.BackgroundColor, token);
        }

        if (canBlur)
        {
            token.ThrowIfCancellationRequested();
            for (int i = 0; i < plan.Lines.Count; i++)
            {
                OcrBackfillLinePlan entry = plan.Lines[i];
                if (entry.Solid) continue;
                blurRanges[i] = SampleLuminanceRange(destination, width, height, entry.Line.Quad);
            }
        }

        return destination;
    }

    /// <summary>
    /// 4×4 网格采样已渲染模糊底图（含 50% 容器底色）里的亮度最小 / 最大值：
    /// 译文只用这个范围判断原字色是否还读得清（上游 <c>ScreenshotOcrLuminanceRange::sample</c>）。
    /// </summary>
    public static OcrLuminanceRange SampleLuminanceRange(byte[] bgra, int width, int height,
        TextQuad quad)
    {
        OcrLuminanceRange range = OcrLuminanceRange.Empty;
        if (quad.IsEmpty || bgra.Length < (long)width * height * 4) return range;
        const int grid = 4;
        Point[] p = quad.Points;
        for (int y = 0; y < grid; y++)
        {
            double v = (y + 0.5) / grid;
            Point left = new(p[0].X * (1 - v) + p[3].X * v, p[0].Y * (1 - v) + p[3].Y * v);
            Point right = new(p[1].X * (1 - v) + p[2].X * v, p[1].Y * (1 - v) + p[2].Y * v);
            for (int x = 0; x < grid; x++)
            {
                double u = (x + 0.5) / grid;
                double px = left.X + (right.X - left.X) * u;
                double py = left.Y + (right.Y - left.Y) * u;
                if (!(px >= 0 && px < width && py >= 0 && py < height)) continue;
                int column = (int)px, row = (int)py;
                int offset = (row * width + column) * 4;
                if (bgra[offset + 3] != 255) continue;
                var rgb = new Rgb(bgra[offset + 2], bgra[offset + 1], bgra[offset]);
                range = range.Including(OcrContrast.RelativeLuminance(rgb));
            }
        }

        return range;
    }

    /// <summary>从已渲染的底图位图读像素，返回逐行模糊背景亮度范围（纯色行保持空范围）。</summary>
    public static OcrLuminanceRange[] SampleBlurRanges(BitmapSource background,
        IReadOnlyList<OcrTextLine> lines, bool solidBackgroundFill)
    {
        var ranges = new OcrLuminanceRange[lines.Count];
        for (int i = 0; i < ranges.Length; i++) ranges[i] = OcrLuminanceRange.Empty;
        if (background == null || solidBackgroundFill) return ranges;
        int width = background.PixelWidth, height = background.PixelHeight;
        byte[] pixels = ReadBgra(background);
        for (int i = 0; i < lines.Count; i++)
        {
            if (lines[i].SmartMergeTranslation) continue;
            ranges[i] = SampleLuminanceRange(pixels, width, height, lines[i].Quad);
        }

        return ranges;
    }

    /// <summary>屏幕 / 导出共用的背景位图（含底图或白纸 + 回填）。</summary>
    public static BitmapSource? BuildBackground(BitmapSource? source,
        IReadOnlyList<OcrTextLine> lines, int width, int height, bool useSourceBase,
        bool fillBackground, string? fillStyle, double devicePixelRatio, Color containerColor,
        CancellationToken token = default) =>
        BuildBackground(source, lines, width, height, useSourceBase, fillBackground, fillStyle,
            devicePixelRatio, containerColor, out _, token);

    public static BitmapSource? BuildBackground(BitmapSource? source,
        IReadOnlyList<OcrTextLine> lines, int width, int height, bool useSourceBase,
        bool fillBackground, string? fillStyle, double devicePixelRatio, Color containerColor,
        out OcrLuminanceRange[] blurRanges, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        blurRanges = Array.Empty<OcrLuminanceRange>();
        if (width < 1 || height < 1) return null;

        byte[]? sourcePixels = null;
        int sourceWidth = 0, sourceHeight = 0;
        if (source != null)
        {
            sourceWidth = source.PixelWidth;
            sourceHeight = source.PixelHeight;
            if (sourceWidth > 0 && sourceHeight > 0)
                sourcePixels = ReadBgra(source);
        }

        token.ThrowIfCancellationRequested();
        byte[] pixels = BuildBackgroundBgra(sourcePixels, sourceWidth, sourceHeight, width, height,
            lines, useSourceBase, fillBackground, fillStyle, devicePixelRatio, ToRgb(containerColor),
            out blurRanges, token);
        token.ThrowIfCancellationRequested();
        BitmapSource bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null,
            pixels, width * 4);
        bitmap.Freeze();
        return bitmap;
    }

    private static byte[] ReadBgra(BitmapSource source)
    {
        BitmapSource bgra = source.Format == PixelFormats.Bgra32
            ? source
            : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        int width = bgra.PixelWidth, height = bgra.PixelHeight;
        int stride = width * 4;
        var pixels = new byte[stride * height];
        bgra.CopyPixels(pixels, stride, 0);
        return pixels;
    }

    private static void FillWhite(byte[] pixels)
    {
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 255;
            pixels[i + 1] = 255;
            pixels[i + 2] = 255;
            pixels[i + 3] = 255;
        }
    }

    private static void FillRegion(byte[] pixels, int width, int height, int stride,
        OcrPixelRegion region, Rgb color, CancellationToken token = default)
    {
        if (region.IsEmpty) return;
        byte red = (byte)Math.Clamp((int)color.R, 0, 255);
        byte green = (byte)Math.Clamp((int)color.G, 0, 255);
        byte blue = (byte)Math.Clamp((int)color.B, 0, 255);
        int index = 0;
        foreach (OcrSpan span in region.Spans)
        {
            if ((index++ & 63) == 0) token.ThrowIfCancellationRequested();
            if (span.Y < 0 || span.Y >= height) continue;
            int x1 = Math.Clamp(span.X1, 0, width);
            int x2 = Math.Clamp(span.X2, 0, width);
            if (x2 <= x1) continue;
            int offset = span.Y * stride + x1 * 4;
            int end = span.Y * stride + x2 * 4;
            for (; offset < end; offset += 4)
            {
                pixels[offset] = blue;
                pixels[offset + 1] = green;
                pixels[offset + 2] = red;
                pixels[offset + 3] = 255;
            }
        }
    }
}
