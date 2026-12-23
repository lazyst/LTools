using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LTools.Views;

/// <summary>
/// 自定义图标的冻结位图缓存（<c>icons/*.png</c>）：按绝对路径 + mtime + 文件大小失效，
/// 读取失败不缓存坏结果（下次可重试），文件缺失 / 损坏返回 null 交给调用方回退内置图标。
/// </summary>
internal static class CustomIconCache
{
    private sealed record Entry(DateTime ModifiedUtc, long Length, BitmapSource Image);

    private static readonly object Gate = new();
    private static readonly Dictionary<string, Entry> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static ImageSource? Load(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            string full = Path.GetFullPath(path);
            if (!File.Exists(full)) return null;
            var info = new FileInfo(full);
            if (info.Length <= 0) return null;

            lock (Gate)
            {
                if (Cache.TryGetValue(full, out Entry? hit)
                    && hit.ModifiedUtc == info.LastWriteTimeUtc
                    && hit.Length == info.Length)
                    return hit.Image;
            }

            BitmapSource image;
            using (var stream = new FileStream(full, FileMode.Open, FileAccess.Read,
                       FileShare.ReadWrite | FileShare.Delete))
            {
                BitmapDecoder decoder = BitmapDecoder.Create(stream,
                    BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                if (decoder.Frames.Count == 0) return null;
                BitmapSource frame = decoder.Frames[0];
                if (frame.CanFreeze)
                {
                    frame.Freeze();
                    image = frame;
                }
                else
                {
                    var copy = frame.Clone();
                    copy.Freeze();
                    image = copy;
                }
            }

            lock (Gate) Cache[full] = new Entry(info.LastWriteTimeUtc, info.Length, image);
            return image;
        }
        catch
        {
            // 缺失 / 损坏 / 被占用：不缓存失败结果，交给调用方回退内置矢量。
            return null;
        }
    }

    public static void Clear()
    {
        lock (Gate) Cache.Clear();
    }
}
