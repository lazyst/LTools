using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using LTools.Core;

namespace LTools.Views.CapturePro;

/// <summary>
/// 覆盖层 / 画布上的十字准星光标（照上游的 <c>crosshair_cursor_image</c>）：
/// <b>白线 + 黑描边</b>，热点在正中心。
/// </summary>
/// <remarks>
/// <para>
/// 系统 <see cref="Cursors.Cross"/> 是一根纯黑的细十字：覆盖层把选区外压暗 50%
/// （<c>OverlayUiSettings.DefaultSelectionMaskColor</c>）之后，黑十字压在暗底上就看不见了。
/// 上游同样不用系统十字，而是自带一张 32×32 的图 —— 白线保证暗底看得见，黑描边保证亮底看得见。
/// </para>
/// <para>
/// Windows 的光标位图是<b>物理像素</b>，同一张图在 150% 上就显得细一倍，所以按显示缩放各烘一张
/// （边长 = 2 × round(16 × 缩放)，热点正中心），按边长缓存。
/// </para>
/// </remarks>
internal static class CaptureCrossCursor
{
    /// <summary>上游底图边长；热点 = 边长的一半。</summary>
    private const int BaseSize = 32;

    private static readonly Dictionary<int, Cursor> Cache = new();

    /// <summary>按这个元素所在显示器的缩放取一张（还没进可视化树时按 100%）。</summary>
    internal static Cursor Get(Visual? visual)
    {
        double scale = 1;
        try
        {
            if (visual != null && PresentationSource.FromVisual(visual)?.CompositionTarget is { } target)
                scale = target.TransformToDevice.M11;
        }
        catch (Exception)
        {
            // 还没进可视化树：按 100% 给一张，进了树之后的调用会拿到正确那档
        }
        return Get(scale);
    }

    /// <summary>按显示缩放取一张（按烘出来的边长缓存，同一档只有一份）。</summary>
    internal static Cursor Get(double scale)
    {
        int size = SizeFor(scale);
        lock (Cache)
        {
            if (Cache.TryGetValue(size, out var cached)) return cached;

            Cursor cursor;
            try
            {
                cursor = new Cursor(new MemoryStream(BuildCursor(size)));
            }
            catch (Exception ex)
            {
                // 极端情况下（系统不允许 32bpp 光标）退回系统十字，至少还能用
                AppLog.Warn("CapturePro", "自绘十字光标失败，退回系统十字：" + ex.Message);
                cursor = Cursors.Cross;
            }

            Cache[size] = cursor;
            return cursor;
        }
    }

    /// <summary>这张光标是不是自绘的那几档之一（冒烟用）。</summary>
    internal static bool IsCustom(Cursor? cursor)
    {
        if (cursor == null) return false;
        lock (Cache)
        {
            foreach (var value in Cache.Values)
                if (ReferenceEquals(value, cursor)) return true;
        }
        return false;
    }

    /// <summary>缩放 → 光标边长（偶数，热点正好在中心的那个像素）。</summary>
    private static int SizeFor(double scale)
    {
        if (double.IsNaN(scale) || scale <= 0 || scale > 8) scale = 1;
        return 2 * Math.Max(1, (int)Math.Round(BaseSize / 2 * scale));
    }

    /// <summary>
    /// 烘一张十字准星：<paramref name="size"/>×<paramref name="size"/>，BGRA、行优先、<b>自上而下</b>。
    /// 中间一行 / 一列是白线（1px），往外各一圈是黑描边，其余透明 —— 和上游那张 32×32 的一致。
    /// </summary>
    internal static byte[] Artwork(int size)
    {
        if (size < 4) throw new ArgumentOutOfRangeException(nameof(size));

        var pixels = new byte[size * size * 4];
        int center = size / 2;

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                int dx = Math.Abs(x - center);
                int dy = Math.Abs(y - center);

                int at = (y * size + x) * 4;
                if (dx == 0 || dy == 0)             // 白线
                {
                    pixels[at] = 0xFF; pixels[at + 1] = 0xFF; pixels[at + 2] = 0xFF; pixels[at + 3] = 0xFF;
                }
                else if (dx == 1 || dy == 1)        // 黑描边
                {
                    pixels[at] = 0x00; pixels[at + 1] = 0x00; pixels[at + 2] = 0x00; pixels[at + 3] = 0xFF;
                }
            }
        }

        return pixels;
    }

    /// <summary>把准星图包成一张 <c>.cur</c>（ICONDIR + 32bpp 的 DIB，DIB 自下而上）。</summary>
    private static byte[] BuildCursor(int size)
    {
        byte[] pixels = Artwork(size);
        int hotspot = size / 2;
        int maskStride = (size + 31) / 32 * 4;              // AND 掩码按 4 字节对齐
        int dibSize = 40 + size * size * 4 + maskStride * size;

        using var buffer = new MemoryStream(6 + 16 + dibSize);
        using var writer = new BinaryWriter(buffer);

        writer.Write((ushort)0);                            // reserved
        writer.Write((ushort)2);                            // 2 = 光标
        writer.Write((ushort)1);                            // 一张图
        writer.Write((byte)(size >= 256 ? 0 : size));       // 0 = 256
        writer.Write((byte)(size >= 256 ? 0 : size));
        writer.Write((byte)0);                              // 调色板颜色数（32bpp 不用）
        writer.Write((byte)0);                              // reserved
        writer.Write((ushort)hotspot);
        writer.Write((ushort)hotspot);
        writer.Write(dibSize);
        writer.Write(22);                                   // 图像数据从头之后 22 字节开始

        writer.Write(40);                                   // BITMAPINFOHEADER
        writer.Write(size);
        writer.Write(size * 2);                             // 颜色 + 掩码
        writer.Write((ushort)1);
        writer.Write((ushort)32);
        writer.Write(0);                                    // BI_RGB
        writer.Write(size * size * 4 + maskStride * size);  // biSizeImage
        writer.Write(0);
        writer.Write(0);
        writer.Write(0);
        writer.Write(0);

        for (int y = size - 1; y >= 0; y--)                 // DIB 自下而上
            writer.Write(pixels, y * size * 4, size * 4);

        writer.Write(new byte[maskStride * size]);          // AND 掩码全 0：交给 alpha
        writer.Flush();
        return buffer.ToArray();
    }
}
