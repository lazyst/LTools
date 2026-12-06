using System;
using System.IO;
using System.Linq;
using LTools.Core;

namespace LTools.Features.CapturePro;

/// <summary>
/// 「复制图片文件到剪贴板」用的临时文件缓存：<c>cache/clipboard/</c>。
/// </summary>
/// <remarks>
/// <para>
/// 没勾「执行完自动保存」时，文件只服务剪贴板（资源管理器 / 聊天软件粘贴出文件，图库软件仍读位图），
/// 不写进用户的图片目录。勾了自动保存的复制仍走「图片」目录、与自动保存共用同一份文件。
/// </para>
/// <para>
/// 保留 24 小时 / 最多 200 份，每次写入前顺手清理；<c>cache/</c> 不进备份，也不占图片文件夹。
/// 不在复制当下删旧文件：桌面剪贴板可能还引用着上一份，留足窗口期。
/// </para>
/// </remarks>
internal static class ScreenshotClipboardCache
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromHours(24);

    private const int MaxFiles = 200;

    public static string Root => Path.Combine(AppPaths.DataRoot, "cache", "clipboard");

    /// <summary>给下一份临时文件挑一个不重名的路径，并顺手清理过期 / 超量的旧文件。</summary>
    public static string NextPath(string fileName)
    {
        Sweep();
        Directory.CreateDirectory(Root);

        string path = Path.Combine(Root, fileName);
        if (!File.Exists(path)) return path;

        string stem = Path.GetFileNameWithoutExtension(fileName);
        string ext = Path.GetExtension(fileName);
        for (int i = 2; i < 1000; i++)
        {
            path = Path.Combine(Root, $"{stem}-{i}{ext}");
            if (!File.Exists(path)) return path;
        }

        return Path.Combine(Root, $"{stem}-{DateTime.Now:ffff}{ext}");
    }

    /// <summary>删掉超过 24 小时或排在 200 份之后的旧文件；失败只记日志，不挡复制。</summary>
    public static int Sweep()
    {
        try
        {
            if (!Directory.Exists(Root)) return 0;

            DateTime cutoff = DateTime.UtcNow - MaxAge;
            var files = new DirectoryInfo(Root).GetFiles()
                .OrderByDescending(file => file.LastWriteTimeUtc)
                .ToList();

            int removed = 0;
            for (int i = 0; i < files.Count; i++)
            {
                FileInfo file = files[i];
                if (i < MaxFiles && file.LastWriteTimeUtc >= cutoff) continue;

                try
                {
                    file.Delete();
                    removed++;
                }
                catch (Exception ex)
                {
                    AppLog.Debug("CapturePro.ClipboardCache", $"清理「{file.Name}」失败：{ex.Message}");
                }
            }

            return removed;
        }
        catch (Exception ex)
        {
            AppLog.Warn("CapturePro.ClipboardCache", "清理剪贴板临时文件失败：" + ex.Message);
            return 0;
        }
    }
}
