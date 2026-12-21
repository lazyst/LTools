using System;
using System.Windows;

namespace LTools.Features.CapturePro;

/// <summary>一次降采样高斯模糊的规划：降采样档位、三趟盒式半径与物理支持半径（源像素）。</summary>
internal readonly record struct GaussianPlan(int Factor, int FirstRadius, int SecondRadius,
    int ThirdRadius, int SupportRadius);

/// <summary>
/// 文字区域的模糊底（照上游 <c>fill_style = blur</c>）：按 sigma 分档降采样，
/// 在降采样图上做三次盒式模糊逼近高斯，再双线性上采样。
/// </summary>
/// <remarks>
/// <para>
/// 上游 <c>snow_canvas_filter_render.cpp</c> 的分档是 <c>&lt;2→1, &lt;4→2, &lt;8→4, &lt;16→8,
/// &lt;32→16, &lt;128→32, 其余 64</c>；降采样网格锚在图像绝对原点，所以只抠一块区域滤波
/// 与整张图滤波结果一致。三次盒式半径取 Kutskir fast-gaussian 推导（与上游同式）。
/// </para>
/// <para>
/// 纯像素算法直接吃 BGRA 数组：<see cref="ApplyGaussian"/> 只覆盖掩码像素并叠容器底色，
/// 掩码外的输出像素保持原样；源图是只读输入。旧「逐行裁小块调 <c>BlurRegion</c>」路径已删除。
/// </para>
/// </remarks>
internal static class OcrBlur
{
    /// <summary>
    /// 三次盒式模糊的核半径（上游 / Kutskir 的 fast-gaussian 推导）。
    /// </summary>
    public static (int First, int Second, int Third) BoxRadii(double sigma)
    {
        if (sigma <= 0 || double.IsNaN(sigma) || double.IsInfinity(sigma)) return (0, 0, 0);

        const int passes = 3;
        double ideal = Math.Sqrt(12.0 * sigma * sigma / passes + 1.0);
        int lower = (int)Math.Floor(ideal);
        if (lower % 2 == 0) lower--;
        if (lower < 1) lower = 1;
        int upper = lower + 2;

        double mIdeal = (12.0 * sigma * sigma - passes * lower * lower - 4.0 * passes * lower -
                         3.0 * passes) / (-4.0 * lower - 4.0);
        int m = (int)Math.Round(mIdeal);

        int Radius(int size) => Math.Max(0, (size - 1) / 2);
        return (Radius(m > 0 ? lower : upper), Radius(m > 1 ? lower : upper), Radius(upper));
    }

    /// <summary>按设备 sigma 生成降采样 / 盒式半径 / 支持半径规划。</summary>
    public static GaussianPlan Plan(double sigma)
    {
        if (!(sigma > 0) || double.IsNaN(sigma) || double.IsInfinity(sigma))
            return new GaussianPlan(1, 0, 0, 0, 0);

        int factor = sigma switch
        {
            < 2.0 => 1,
            < 4.0 => 2,
            < 8.0 => 4,
            < 16.0 => 8,
            < 32.0 => 16,
            < 128.0 => 32,
            _ => 64,
        };
        var radii = BoxRadii(sigma / factor);
        int reducedSupport = radii.First + radii.Second + radii.Third;
        int support = reducedSupport * factor + (factor > 1 ? 2 * factor : 0);
        return new GaussianPlan(factor, radii.First, radii.Second, radii.Third, support);
    }

    /// <summary>
    /// 对 BGRA32 像素做三次盒式模糊（就地，alpha 不动）；保留给核算法自测，不再按行裁块调用。
    /// </summary>
    public static void BlurBgra(byte[] pixels, int width, int height, int stride, double sigma)
    {
        if (pixels == null || width < 1 || height < 1 || stride < width * 4) return;
        if (pixels.Length < (long)stride * height) return;

        var (first, second, third) = BoxRadii(sigma);
        foreach (int radius in new[] { first, second, third })
        {
            if (radius <= 0) continue;
            Horizontal(pixels, width, height, stride, radius);
            Vertical(pixels, width, height, stride, radius);
        }
    }

    /// <summary>
    /// 降采样 + 高斯 + 双线性上采样，把 <paramref name="mask"/> 覆盖的像素写进 destination：
    /// 模糊结果与容器底色按 <paramref name="blendAmount"/> 混合；掩码外不动。
    /// </summary>
    /// <param name="gridOriginX">降采样网格原点（源图绝对坐标；默认 0，裁剪时仍锚在整图原点）。</param>
    /// <param name="gridOriginY">同上。</param>
    public static void ApplyGaussian(byte[] sourcePixels, int sourceWidth, int sourceHeight,
        int sourceStride, byte[] destinationPixels, int destinationWidth, int destinationHeight,
        int destinationStride, OcrPixelRegion mask, double sigma, Rgb containerColor,
        double blendAmount, int gridOriginX = 0, int gridOriginY = 0)
    {
        if (sourcePixels == null || destinationPixels == null || mask.IsEmpty) return;
        if (sourceWidth < 1 || sourceHeight < 1 || destinationWidth < 1 || destinationHeight < 1)
            return;
        if (sourceStride < sourceWidth * 4 || destinationStride < destinationWidth * 4) return;
        if (sourcePixels.Length < (long)sourceStride * sourceHeight ||
            destinationPixels.Length < (long)destinationStride * destinationHeight)
        {
            return;
        }

        GaussianPlan plan = Plan(sigma);
        int factor = Math.Max(1, plan.Factor);
        int support = Math.Max(0, plan.SupportRadius);

        Int32Rect bounds = mask.Bounds;
        int requestedLeft = Math.Max(0, bounds.X - support);
        int requestedTop = Math.Max(0, bounds.Y - support);
        int requestedRight = Math.Min(sourceWidth, bounds.X + bounds.Width + support);
        int requestedBottom = Math.Min(sourceHeight, bounds.Y + bounds.Height + support);
        if (requestedRight <= requestedLeft || requestedBottom <= requestedTop) return;

        // 降采样网格锚在图像绝对坐标（gridOrigin），裁剪块用同一套网格，保证逐像素可比。
        int startCellX = FloorDiv(requestedLeft - gridOriginX, factor);
        int endCellX = CeilDiv(requestedRight - gridOriginX, factor);
        int startCellY = FloorDiv(requestedTop - gridOriginY, factor);
        int endCellY = CeilDiv(requestedBottom - gridOriginY, factor);
        int reducedWidth = Math.Max(1, endCellX - startCellX);
        int reducedHeight = Math.Max(1, endCellY - startCellY);

        int reducedStride = reducedWidth * 4;
        var reduced = new byte[reducedStride * reducedHeight];
        var sampleX = new int[2];
        var sampleY = new int[2];

        for (int y = 0; y < reducedHeight; y++)
        {
            int cellTop = gridOriginY + (startCellY + y) * factor;
            int top = Math.Clamp(cellTop, 0, sourceHeight - 1);
            int bottomExclusive = Math.Clamp(cellTop + factor, 1, sourceHeight);
            if (bottomExclusive <= top) bottomExclusive = Math.Min(sourceHeight, top + 1);
            sampleY[0] = top + (bottomExclusive - top) / 4;
            sampleY[1] = top + ((bottomExclusive - top) * 3) / 4;
            int yCount = sampleY[0] == sampleY[1] ? 1 : 2;

            for (int x = 0; x < reducedWidth; x++)
            {
                int cellLeft = gridOriginX + (startCellX + x) * factor;
                int left = Math.Clamp(cellLeft, 0, sourceWidth - 1);
                int rightExclusive = Math.Clamp(cellLeft + factor, 1, sourceWidth);
                if (rightExclusive <= left) rightExclusive = Math.Min(sourceWidth, left + 1);
                sampleX[0] = left + (rightExclusive - left) / 4;
                sampleX[1] = left + ((rightExclusive - left) * 3) / 4;
                int xCount = sampleX[0] == sampleX[1] ? 1 : 2;

                int alpha = 0, red = 0, green = 0, blue = 0;
                for (int sy = 0; sy < yCount; sy++)
                {
                    int rowOffset = sampleY[sy] * sourceStride;
                    for (int sx = 0; sx < xCount; sx++)
                    {
                        int offset = rowOffset + sampleX[sx] * 4;
                        blue += sourcePixels[offset];
                        green += sourcePixels[offset + 1];
                        red += sourcePixels[offset + 2];
                        alpha += sourcePixels[offset + 3];
                    }
                }

                int count = xCount * yCount;
                int destination = (y * reducedWidth + x) * 4;
                reduced[destination] = (byte)(blue / count);
                reduced[destination + 1] = (byte)(green / count);
                reduced[destination + 2] = (byte)(red / count);
                reduced[destination + 3] = (byte)(alpha / count);
            }
        }

        if (plan.FirstRadius > 0)
        {
            Horizontal(reduced, reducedWidth, reducedHeight, reducedStride, plan.FirstRadius);
            Vertical(reduced, reducedWidth, reducedHeight, reducedStride, plan.FirstRadius);
        }

        if (plan.SecondRadius > 0)
        {
            Horizontal(reduced, reducedWidth, reducedHeight, reducedStride, plan.SecondRadius);
            Vertical(reduced, reducedWidth, reducedHeight, reducedStride, plan.SecondRadius);
        }

        if (plan.ThirdRadius > 0)
        {
            Horizontal(reduced, reducedWidth, reducedHeight, reducedStride, plan.ThirdRadius);
            Vertical(reduced, reducedWidth, reducedHeight, reducedStride, plan.ThirdRadius);
        }

        int xStart = Math.Max(0, bounds.X);
        int xEnd = Math.Min(destinationWidth, bounds.X + bounds.Width);
        int yStart = Math.Max(0, bounds.Y);
        int yEnd = Math.Min(destinationHeight, bounds.Y + bounds.Height);
        if (xEnd <= xStart || yEnd <= yStart) return;

        var xAxes = new AxisSample[xEnd - xStart];
        for (int x = xStart; x < xEnd; x++)
        {
            double position = (x + 0.5 - gridOriginX) / factor - 0.5 - startCellX;
            xAxes[x - xStart] = Axis(position, reducedWidth);
        }

        var yAxes = new AxisSample[yEnd - yStart];
        for (int y = yStart; y < yEnd; y++)
        {
            double position = (y + 0.5 - gridOriginY) / factor - 0.5 - startCellY;
            yAxes[y - yStart] = Axis(position, reducedHeight);
        }

        int mix = (int)Math.Round(Math.Clamp(blendAmount, 0.0, 1.0) * 255.0,
            MidpointRounding.AwayFromZero);
        int inverse = 255 - mix;
        foreach (OcrSpan span in mask.Spans)
        {
            int y = span.Y;
            if (y < yStart || y >= yEnd) continue;
            AxisSample ya = yAxes[y - yStart];
            int row0 = ya.First * reducedStride;
            int row1 = ya.Second * reducedStride;
            int from = Math.Max(span.X1, xStart);
            int to = Math.Min(span.X2, xEnd);
            for (int x = from; x < to; x++)
            {
                AxisSample xa = xAxes[x - xStart];
                int x0 = xa.First * 4;
                int x1 = xa.Second * 4;

                int b0 = Lerp(reduced[row0 + x0], reduced[row0 + x1], xa.Weight);
                int g0 = Lerp(reduced[row0 + x0 + 1], reduced[row0 + x1 + 1], xa.Weight);
                int r0 = Lerp(reduced[row0 + x0 + 2], reduced[row0 + x1 + 2], xa.Weight);
                int b1 = Lerp(reduced[row1 + x0], reduced[row1 + x1], xa.Weight);
                int g1 = Lerp(reduced[row1 + x0 + 1], reduced[row1 + x1 + 1], xa.Weight);
                int r1 = Lerp(reduced[row1 + x0 + 2], reduced[row1 + x1 + 2], xa.Weight);

                int blue = Lerp(b0, b1, ya.Weight);
                int green = Lerp(g0, g1, ya.Weight);
                int red = Lerp(r0, r1, ya.Weight);

                blue = (blue * inverse + containerColor.B * mix + 127) / 255;
                green = (green * inverse + containerColor.G * mix + 127) / 255;
                red = (red * inverse + containerColor.R * mix + 127) / 255;

                int offset = y * destinationStride + x * 4;
                destinationPixels[offset] = (byte)Math.Clamp(blue, 0, 255);
                destinationPixels[offset + 1] = (byte)Math.Clamp(green, 0, 255);
                destinationPixels[offset + 2] = (byte)Math.Clamp(red, 0, 255);
                // 保持底图 alpha（不透明截图为 255），只改文字区域里的底。
            }
        }
    }

    private readonly record struct AxisSample(int First, int Second, int Weight);

    private static AxisSample Axis(double position, int extent)
    {
        if (extent <= 1) return new AxisSample(0, 0, 0);
        if (!(position > 0)) return new AxisSample(0, 0, 0);
        if (position >= extent - 1) return new AxisSample(extent - 1, extent - 1, 0);

        int first = (int)Math.Floor(position);
        first = Math.Clamp(first, 0, extent - 1);
        int weight = (int)Math.Round((position - first) * 256.0);
        if (weight <= 0) return new AxisSample(first, first, 0);
        if (weight >= 256)
        {
            first = Math.Min(extent - 1, first + 1);
            return new AxisSample(first, first, 0);
        }

        int second = Math.Min(extent - 1, first + 1);
        return new AxisSample(first, second, weight);
    }

    private static int Lerp(int first, int second, int weight) =>
        (first * (256 - weight) + second * weight + 128) >> 8;

    private static int FloorDiv(int value, int positiveDivisor)
    {
        int quotient = value / positiveDivisor;
        if (value % positiveDivisor < 0) quotient--;
        return quotient;
    }

    private static int CeilDiv(int value, int positiveDivisor)
    {
        int quotient = value / positiveDivisor;
        if (value % positiveDivisor > 0) quotient++;
        return quotient;
    }

    private static void Horizontal(byte[] pixels, int width, int height, int stride, int radius)
    {
        int window = radius * 2 + 1;
        byte[] row = new byte[width * 4];

        for (int y = 0; y < height; y++)
        {
            int offset = y * stride;
            Buffer.BlockCopy(pixels, offset, row, 0, width * 4);

            for (int channel = 0; channel < 3; channel++)
            {
                int sum = 0;
                for (int i = -radius; i <= radius; i++) sum += row[Clamp(i, width) * 4 + channel];

                for (int x = 0; x < width; x++)
                {
                    pixels[offset + x * 4 + channel] = (byte)(sum / window);
                    sum += row[Clamp(x + radius + 1, width) * 4 + channel];
                    sum -= row[Clamp(x - radius, width) * 4 + channel];
                }
            }
        }
    }

    private static void Vertical(byte[] pixels, int width, int height, int stride, int radius)
    {
        int window = radius * 2 + 1;
        byte[] column = new byte[height * 4];

        for (int x = 0; x < width; x++)
        {
            for (int y = 0; y < height; y++)
                Buffer.BlockCopy(pixels, y * stride + x * 4, column, y * 4, 4);

            for (int channel = 0; channel < 3; channel++)
            {
                int sum = 0;
                for (int i = -radius; i <= radius; i++) sum += column[Clamp(i, height) * 4 + channel];

                for (int y = 0; y < height; y++)
                {
                    pixels[y * stride + x * 4 + channel] = (byte)(sum / window);
                    sum += column[Clamp(y + radius + 1, height) * 4 + channel];
                    sum -= column[Clamp(y - radius, height) * 4 + channel];
                }
            }
        }
    }

    private static int Clamp(int value, int length) =>
        value < 0 ? 0 : value >= length ? length - 1 : value;
}
