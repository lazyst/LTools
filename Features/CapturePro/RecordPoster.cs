using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows.Media.Imaging;
using LTools.Core;

namespace LTools.Features.CapturePro;

/// <summary>
/// 给录屏条目补一张封面帧：从成品视频里取一帧当缩略图。
/// </summary>
/// <remarks>
/// <para>
/// 正常录屏的封面是抓帧时顺手留下的第一帧（<c>RecordEngine.Poster</c>），不需要这里。
/// 只有「只有文件、没有内存帧」的几条路径才用：中断后的残片恢复、裁剪 / 合并 / 转格式的成品。
/// </para>
/// <para>
/// 取帧失败一律返回 null（封面只是锦上添花，不能把收尾路径带崩）。
/// </para>
/// </remarks>
internal static class RecordPoster
{
    /// <summary>从第几秒取帧：开头常常是首帧过渡 / 黑场，1 秒比较稳（太短的片子会退回首帧）。</summary>
    public const double AtSeconds = 1.0;

    /// <summary>取帧用的 ffmpeg 参数（自检直接比对）。</summary>
    public static IReadOnlyList<string> Args(string video, string output, double atSeconds) => new[]
    {
        "-y", "-hide_banner", "-loglevel", "error", "-nostats",
        "-ss", atSeconds.ToString("0.###", CultureInfo.InvariantCulture),
        "-i", video,
        "-frames:v", "1",
        "-f", "image2",
        output,
    };

    /// <summary>
    /// 从视频里取一张封面帧（已 Freeze，可以直接交给 <see cref="CaptureCatalog.CreateRecord"/>）。
    /// 1 秒处取不到（片子还不到 1 秒）就退回首帧；都不行返回 null。
    /// </summary>
    public static BitmapSource? Grab(string ffmpeg, string video)
    {
        if (!File.Exists(video)) return null;

        string output = Path.Combine(Path.GetTempPath(), "ltools-poster-" + IdFactory.ShortId() + ".png");
        try
        {
            if (!Extract(ffmpeg, video, output, AtSeconds))
                if (!Extract(ffmpeg, video, output, 0)) return null;

            return CaptureCatalog.LoadImage(output, CaptureCatalog.ThumbSide * 2);
        }
        catch (Exception ex)
        {
            AppLog.Warn("CapturePro.Poster", "取封面帧失败：" + ex.Message);
            return null;
        }
        finally
        {
            try { if (File.Exists(output)) File.Delete(output); }
            catch (Exception) { /* 临时文件删不掉就算了 */ }
        }
    }

    private static bool Extract(string ffmpeg, string video, string output, double atSeconds)
    {
        try { if (File.Exists(output)) File.Delete(output); }
        catch (Exception) { /* 上一轮的残留 */ }

        try
        {
            var info = new ProcessStartInfo(ffmpeg)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
            };

            foreach (string arg in Args(video, output, atSeconds)) info.ArgumentList.Add(arg);

            using var process = Process.Start(info);
            if (process == null) return false;

            process.ErrorDataReceived += (_, _) => { /* 读掉，别让管子堵住 */ };
            process.BeginErrorReadLine();
            process.StandardOutput.ReadToEndAsync();

            if (!process.WaitForExit(15000))
            {
                try { process.Kill(entireProcessTree: true); } catch { /* 已经退出 */ }
                return false;
            }

            return process.ExitCode == 0 && File.Exists(output) && new FileInfo(output).Length > 0;
        }
        catch (Exception ex)
        {
            AppLog.Warn("CapturePro.Poster", "ffmpeg 取帧失败：" + ex.Message);
            return false;
        }
    }
}
