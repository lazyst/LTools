using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace LTools.Features;

/// <summary>
/// 两张同尺寸位图的「变了多少」：按像素比，返回变化比例（0..1）。
/// </summary>
/// <remarks>
/// <para>
/// 「等待区域变化」每轮要截一次、比一次，所以必须是纯内存比较：逐像素的 <see cref="Bitmap.GetPixel"/>
/// 在 1080p 上要几百毫秒，用它等于每轮都在拖住线程。这里走 <c>LockBits</c> 拿一次原始字节再比。
/// </para>
/// <para>
/// 只认 32 位像素格式（<see cref="ScreenCapture.Capture"/> 给的就是它）；别的格式先转一次。
/// 尺寸不同直接算「变了」——窗口被拉大 / 分辨率变了，那块区域当然已经不是原来那块。
/// </para>
/// </remarks>
internal static class ScreenDiff
{
    /// <summary>单像素差异容差（0–255）：三个通道差值相加后要超过 <c>tolerance × 3</c> 才算这个像素变了。</summary>
    public const int DefaultTolerance = 24;

    /// <summary>变化像素的比例（0 = 一模一样，1 = 没有一个像素相同；尺寸不同也是 1）。</summary>
    /// <param name="tolerance">单像素容差，0–255；调大可以忽略抗锯齿 / 半透明阴影的细小抖动。</param>
    /// <param name="step">采样步长（1 = 每个像素都比；2、3 可以再快几倍，代价是漏掉很小的变化）。</param>
    public static double Ratio(Bitmap a, Bitmap b, int tolerance = DefaultTolerance, int step = 1)
    {
        if (a.Width != b.Width || a.Height != b.Height) return 1.0;

        step = Math.Max(1, step);
        tolerance = Math.Clamp(tolerance, 0, 255);

        Bitmap? ca = null, cb = null;
        try
        {
            return Compare(As32(a, ref ca), As32(b, ref cb), tolerance, step);
        }
        finally
        {
            ca?.Dispose();
            cb?.Dispose();
        }
    }

    private static Bitmap As32(Bitmap src, ref Bitmap? temp)
    {
        if (src.PixelFormat == PixelFormat.Format32bppArgb) return src;

        temp = new Bitmap(src.Width, src.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(temp);
        g.DrawImage(src, 0, 0, src.Width, src.Height);
        return temp;
    }

    private static double Compare(Bitmap a, Bitmap b, int tolerance, int step)
    {
        int w = a.Width, h = a.Height;
        var area = new Rectangle(0, 0, w, h);
        BitmapData da = a.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        BitmapData db = b.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            // 32 位位图的 stride 正常是正的（每行 4 字节对齐天然满足）；
            // 遇到自下而上存的就保守地算「变了」，别拿错行的字节去比。
            if (da.Stride <= 0 || db.Stride <= 0) return 1.0;

            byte[] ba = Read(da), bb = Read(db);
            int limit = tolerance * 3;
            long changed = 0, total = 0;

            for (int y = 0; y < h; y += step)
            {
                int rowA = y * da.Stride, rowB = y * db.Stride;
                for (int x = 0; x < w; x += step)
                {
                    int i = rowA + x * 4, j = rowB + x * 4;
                    int diff = Math.Abs(ba[i] - bb[j])
                             + Math.Abs(ba[i + 1] - bb[j + 1])
                             + Math.Abs(ba[i + 2] - bb[j + 2]);
                    if (diff > limit) changed++;
                    total++;
                }
            }

            return total == 0 ? 0 : (double)changed / total;
        }
        finally
        {
            a.UnlockBits(da);
            b.UnlockBits(db);
        }
    }

    private static byte[] Read(BitmapData data)
    {
        int size = Math.Abs(data.Stride) * data.Height;
        byte[] buffer = new byte[size];
        Marshal.Copy(data.Scan0, buffer, 0, size);
        return buffer;
    }
}
