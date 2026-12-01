using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using LTools.Core;

namespace LTools.Features.CapturePro;

/// <summary>一个视频文件能被读出来的事实：尺寸 / 时长 / 有没有音轨 / 帧率。</summary>
internal sealed record RecordMediaInfo(int Width, int Height, int DurationMs, bool HasAudio, double Fps = 0)
{
    public static readonly RecordMediaInfo Empty = new(0, 0, 0, false);

    /// <summary>读到了尺寸（能播 / 能当视频处理的最小要求）。</summary>
    public bool HasVideo => Width >= 2 && Height >= 2;
}

/// <summary>
/// 用 ffmpeg 的 <c>-i</c> 读视频事实（时长 / 尺寸 / 有没有音轨）。
/// </summary>
/// <remarks>
/// <para>
/// 历史里记的时长以前按「帧数 ÷ 帧率」算：抓帧掉过帧时它比文件长，剪辑窗口的时间轴就比视频长。
/// 现在录制收尾、裁剪导出、恢复残片、打开剪辑窗口都走这一条——**以文件为准**，
/// 读不出来才退回调用方的估算值。
/// </para>
/// <para>
/// 解析是纯函数（<see cref="TryParse"/>），<c>--selftest</c> 直接断言；只有 <see cref="Read"/> 会起进程。
/// ffmpeg 把流信息写在 stderr，所以照旧只读 stderr。
/// </para>
/// </remarks>
internal static class RecordProbe
{
    private static readonly Regex DurationRe = new(
        @"Duration:\s*(\d+):(\d{2}):(\d{2}(?:\.\d+)?)", RegexOptions.CultureInvariant);

    private static readonly Regex VideoSizeRe = new(
        @"Video:.*?(\d{2,5})x(\d{2,5})", RegexOptions.CultureInvariant);

    private static readonly Regex FpsRe = new(
        @"(\d+(?:\.\d+)?)\s*fps", RegexOptions.CultureInvariant);

    /// <summary>读一个文件的时长 / 尺寸 / 音轨；读不出来返回 <see cref="RecordMediaInfo.Empty"/>。</summary>
    public static RecordMediaInfo Read(string ffmpeg, string path) =>
        TryParse(RunInfo(ffmpeg, path), out var info) ? info : RecordMediaInfo.Empty;

    /// <summary>从 <c>ffmpeg -i</c> 的 stderr 里解析（纯函数）。</summary>
    public static bool TryParse(string? output, out RecordMediaInfo info)
    {
        info = RecordMediaInfo.Empty;

        string text = output ?? "";
        var size = VideoSizeRe.Match(text);
        if (!size.Success) return false;
        if (!int.TryParse(size.Groups[1].Value, out int width)) return false;
        if (!int.TryParse(size.Groups[2].Value, out int height)) return false;
        if (width < 2 || height < 2) return false;

        info = new RecordMediaInfo(width, height, ParseDurationMs(text), HasAudioStream(text), ParseFps(text));
        return true;
    }

    /// <summary>帧率（<c>…, 30 fps, 30 tbr, …</c>）；解析不出 / 明显离谱返回 0。</summary>
    public static double ParseFps(string? output)
    {
        var fps = FpsRe.Match(output ?? "");
        if (!fps.Success) return 0;

        return double.TryParse(fps.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture,
                   out double value) && value > 0.5 && value < 1000
            ? value
            : 0;
    }

    /// <summary>只读时长（毫秒）：没有 Duration 行 / 是 <c>N/A</c> 都返回 0。</summary>
    public static int ParseDurationMs(string? output)
    {
        var duration = DurationRe.Match(output ?? "");
        if (!duration.Success) return 0;

        if (!int.TryParse(duration.Groups[1].Value, out int hours)) return 0;
        if (!int.TryParse(duration.Groups[2].Value, out int minutes)) return 0;
        if (!double.TryParse(duration.Groups[3].Value, NumberStyles.Float,
                CultureInfo.InvariantCulture, out double seconds)) return 0;

        return (int)Math.Max(0, ((hours * 60 + minutes) * 60 + seconds) * 1000);
    }

    /// <summary>有没有音轨（<c>Stream #0:1: Audio: …</c>）。</summary>
    public static bool HasAudioStream(string? output)
    {
        foreach (string line in (output ?? "").Split('\n'))
        {
            if (line.Contains("Stream #", StringComparison.Ordinal)
                && line.Contains(": Audio:", StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    /// <summary>跑一次 <c>ffmpeg -i</c> 把 stderr 读回来（超时 / 文件不在都返回空串）。</summary>
    public static string RunInfo(string ffmpeg, string path)
    {
        if (string.IsNullOrWhiteSpace(ffmpeg) || string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return "";

        try
        {
            var info = new ProcessStartInfo(ffmpeg)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
            };
            info.ArgumentList.Add("-hide_banner");
            info.ArgumentList.Add("-i");
            info.ArgumentList.Add(path);

            using var process = Process.Start(info);
            if (process == null) return "";

            var text = new StringBuilder();
            process.ErrorDataReceived += (_, e) => { if (e.Data != null) text.AppendLine(e.Data); };
            process.BeginErrorReadLine();
            process.StandardOutput.ReadToEndAsync();

            if (!process.WaitForExit(15000))
            {
                try { process.Kill(entireProcessTree: true); } catch { /* 已经退出 */ }
            }

            return text.ToString();
        }
        catch (Exception ex)
        {
            AppLog.Warn("CapturePro.Record", "读取视频信息失败：" + ex.Message);
            return "";
        }
    }
}
