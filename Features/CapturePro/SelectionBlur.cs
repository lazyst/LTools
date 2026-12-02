using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LTools.Features.CapturePro;

/// <summary>
/// 选区背景的模糊（照上游 <c>background_blur_percent</c> + <c>snowCanvasGaussianBlurParameters</c>）：
/// 三次盒式模糊 ≈ 高斯，0–100% 映射到「短边百分之几」的半径。
/// </summary>
/// <remarks>
/// <para>
/// 只有「垫在成品后面的那张底图」会走这里：预览用缩小图（<see cref="ForPreview"/>，几十毫秒），
/// 导出用原尺寸（<see cref="Blur"/>，一次算完缓存）。
/// </para>
/// <para>
/// 截图的底图是不透明的，所以只模糊 BGR、Alpha 原样保留——省掉一遍乘除，结果一样。
/// </para>
/// </remarks>
internal static class SelectionBlur
{
    /// <summary>100% 时相对底图短边的半径比例（照上游把 0–1 的强度换成一个可见的模糊量）。</summary>
    public const double MaxRadiusRatio = 0.02;

    /// <summary>预览图的最长边（超过就先缩小再模糊）。</summary>
    public const int PreviewMaxSide = 480;

    /// <summary>0–100% 在原尺寸下对应的模糊半径（像素，至少 1）。</summary>
    public static int Radius(int percent, int width, int height)
    {
        if (percent <= 0 || width <= 0 || height <= 0) return 0;
        double side = Math.Min(width, height) * MaxRadiusRatio;
        int radius = (int)Math.Round(Math.Clamp(percent, 0, 100) / 100.0 * side);
        return Math.Max(1, radius);
    }

    /// <summary>整张图模糊（导出用；结果由调用方缓存）。</summary>
    public static BitmapSource Blur(BitmapSource source, int percent)
    {
        int radius = Radius(percent, source.PixelWidth, source.PixelHeight);
        if (radius <= 0) return source;

        var converted = source.Format == PixelFormats.Bgra32
            ? source
            : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);

        int width = converted.PixelWidth;
        int height = converted.PixelHeight;
        int stride = width * 4;
        var pixels = new byte[stride * height];
        converted.CopyPixels(pixels, stride, 0);

        Boxes(pixels, width, height, radius);

        var result = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        result.Freeze();
        return result;
    }

    /// <summary>
    /// 预览用：先按 <see cref="PreviewMaxSide"/> 缩小，再模糊。返回的小图要**拉伸**画到画布上
    /// （拉伸本身又糊了一点，正好是毛玻璃该有的样子，而且比原尺寸快一个数量级）。
    /// </summary>
    public static BitmapSource ForPreview(BitmapSource source, int percent)
    {
        if (percent <= 0) return source;

        var scaled = Downscale(source, PreviewMaxSide);
        return Blur(scaled, percent);
    }

    /// <summary>等比缩到最长边不超过 <paramref name="maxSide"/>（本来就够小就原样返回）。</summary>
    public static BitmapSource Downscale(BitmapSource source, int maxSide)
    {
        int side = Math.Max(source.PixelWidth, source.PixelHeight);
        if (side <= maxSide) return source;

        double scale = maxSide / (double)side;
        var transform = new ScaleTransform(scale, scale);
        transform.Freeze();

        var scaled = new TransformedBitmap(source, transform);
        var converted = new FormatConvertedBitmap(scaled, PixelFormats.Bgra32, null, 0);
        converted.Freeze();
        return converted;
    }

    /// <summary>三次盒式模糊（水平 + 垂直各三遍，≈ 高斯 sigma ≈ radius）。</summary>
    private static void Boxes(byte[] pixels, int width, int height, int radius)
    {
        var scratch = new byte[pixels.Length];
        for (int pass = 0; pass < 3; pass++)
        {
            BoxHorizontal(pixels, scratch, width, height, radius);
            BoxVertical(scratch, pixels, width, height, radius);
        }
    }

    private static void BoxHorizontal(byte[] source, byte[] target, int width, int height, int radius)
    {
        int window = radius * 2 + 1;
        for (int y = 0; y < height; y++)
        {
            int row = y * width * 4;
            for (int channel = 0; channel < 3; channel++)
            {
                // 边界按「复制」处理（和上游 reflect/clamp 的观感一致，图边不会发黑）
                int sum = 0;
                for (int i = -radius; i <= radius; i++)
                    sum += source[row + Math.Clamp(i, 0, width - 1) * 4 + channel];

                for (int x = 0; x < width; x++)
                {
                    target[row + x * 4 + channel] = (byte)(sum / window);
                    int add = Math.Clamp(x + radius + 1, 0, width - 1);
                    int drop = Math.Clamp(x - radius, 0, width - 1);
                    sum += source[row + add * 4 + channel] - source[row + drop * 4 + channel];
                }
            }

            for (int x = 0; x < width; x++) target[row + x * 4 + 3] = source[row + x * 4 + 3];
        }
    }

    private static void BoxVertical(byte[] source, byte[] target, int width, int height, int radius)
    {
        int window = radius * 2 + 1;
        int stride = width * 4;
        for (int x = 0; x < width; x++)
        {
            int column = x * 4;
            for (int channel = 0; channel < 3; channel++)
            {
                int sum = 0;
                for (int i = -radius; i <= radius; i++)
                    sum += source[Math.Clamp(i, 0, height - 1) * stride + column + channel];

                for (int y = 0; y < height; y++)
                {
                    target[y * stride + column + channel] = (byte)(sum / window);
                    int add = Math.Clamp(y + radius + 1, 0, height - 1);
                    int drop = Math.Clamp(y - radius, 0, height - 1);
                    sum += source[add * stride + column + channel] - source[drop * stride + column + channel];
                }
            }

            for (int y = 0; y < height; y++) target[y * stride + column + 3] = source[y * stride + column + 3];
        }
    }
}
