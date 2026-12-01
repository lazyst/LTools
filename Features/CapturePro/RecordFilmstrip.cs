using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using LTools.Core;

namespace LTools.Features.CapturePro;

/// <summary>
/// 剪辑窗口轨道上的胶片缩略图：按片长均匀取 <see cref="Count"/> 帧。
/// </summary>
/// <remarks>
/// <para>
/// 每帧一条 <c>ffmpeg -ss … -frames:v 1</c>（seek 在 <c>-i</c> 之前是快 seek，不整片解码）：
/// 12 帧大约一两秒，在后台线程跑，取到一张就交给窗口摆一张，取不到就保持纯色轨道。
/// </para>
/// <para>
/// 缩略图只是锦上添花：ffmpeg 不在 / 文件坏了 / 超时，全部返回空，不挡裁剪与导出。
/// 临时文件落在 <c>cache/render/strip-&lt;id&gt;/</c>，读完即删。
/// </para>
/// </remarks>
internal static class RecordFilmstrip
{
    /// <summary>取几帧（与窗口上的固定格子数一致）。</summary>
    public const int Count = 12;

    /// <summary>每帧抽出来的像素宽（缩略图高 46，按 2× 取够 DPI 用）。</summary>
    public const int FrameWidth = 112;

    /// <summary>第 <paramref name="index"/> 帧取哪一刻：每格的中心，避开开头的过渡帧。</summary>
    public static int SampleMs(int durationMs, int count, int index)
    {
        int total = Math.Max(1, count);
        int i = Math.Clamp(index, 0, total - 1);
        return (int)((long)Math.Max(0, durationMs) * (2 * i + 1) / (2 * total));
    }

    /// <summary>取一帧的 ffmpeg 参数（自检直接比对）。</summary>
    public static IReadOnlyList<string> FrameArgs(string video, int atMs, string output) => new[]
    {
        "-y", "-hide_banner", "-loglevel", "error", "-nostats",
        "-ss", Seconds(atMs / 1000.0),
        "-i", video,
        "-frames:v", "1",
        "-vf", "scale=" + FrameWidth.ToString(CultureInfo.InvariantCulture) + ":-2",
        "-f", "image2", "-q:v", "4",
        output,
    };

    /// <summary>
    /// 后台取帧，每取到一张就回调一次（回调在后台线程上，调用方自己切回 UI 线程）。
    /// </summary>
    public static Task LoadAsync(string ffmpeg, string video, int durationMs, int count,
        Action<int, BitmapSource> onFrame, CancellationToken token)
    {
        // 不用 Task.Run 的 token 重载：取消时它会把任务变成 Canceled（没人 await，纯噪音），
        // 循环里自己看 token 就够了。
        return Task.Run(() => Load(ffmpeg, video, durationMs, count, onFrame, token));
    }

    /// <summary>同步取帧（冒烟 / 自检用；窗口走 <see cref="LoadAsync"/>）。</summary>
    public static void Load(string ffmpeg, string video, int durationMs, int count,
        Action<int, BitmapSource> onFrame, CancellationToken token = default)
    {
        if (durationMs <= 0 || !File.Exists(video)) return;

        string dir = Path.Combine(RecordRecovery.RenderDir, "strip-" + IdFactory.ShortId());
        try
        {
            Directory.CreateDirectory(dir);

            for (int i = 0; i < count; i++)
            {
                if (token.IsCancellationRequested) return;

                string output = Path.Combine(dir, $"f{i:00}.jpg");
                if (!Extract(ffmpeg, video, SampleMs(durationMs, count, i), output)) continue;

                BitmapSource? frame = LoadFrame(output);
                if (frame != null) onFrame(i, frame);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("CapturePro.Filmstrip", "取缩略图失败：" + ex.Message);
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
            catch (Exception) { /* 删不掉就留给 CleanRenderDir */ }
        }
    }

    /// <summary>临时取一帧（窗口按段重排缩略图时用；取完就把临时文件删掉）。</summary>
    public static BitmapSource? Grab(string ffmpeg, string video, int atMs)
    {
        if (!File.Exists(video)) return null;

        string file = Path.Combine(RecordRecovery.RenderDir,
            "grab-" + IdFactory.ShortId() + ".jpg");

        try
        {
            Directory.CreateDirectory(RecordRecovery.RenderDir);
            return Extract(ffmpeg, video, Math.Max(0, atMs), file) ? LoadFrame(file) : null;
        }
        catch (Exception ex)
        {
            AppLog.Warn("CapturePro.Filmstrip", "取帧失败：" + ex.Message);
            return null;
        }
        finally
        {
            try { if (File.Exists(file)) File.Delete(file); }
            catch (Exception) { /* 删不掉就留给 CleanRenderDir */ }
        }
    }

    private static BitmapSource? LoadFrame(string file)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(file, UriKind.Absolute);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex)
        {
            AppLog.Warn("CapturePro.Filmstrip", "读缩略图失败：" + ex.Message);
            return null;
        }
    }

    private static bool Extract(string ffmpeg, string video, int atMs, string output)
    {
        if (Run(ffmpeg, FrameArgs(video, atMs, output))) return true;

        // 动图（GIF / APNG / WebP）的解封装器对输入侧 seek 不总是买账：退回解码后定位。
        var fallback = new List<string>
        {
            "-y", "-hide_banner", "-loglevel", "error", "-nostats",
            "-i", video,
            "-ss", Seconds(atMs / 1000.0),
            "-frames:v", "1",
            "-vf", "scale=" + FrameWidth.ToString(CultureInfo.InvariantCulture) + ":-2",
            "-f", "image2", "-q:v", "4",
            output,
        };

        return Run(ffmpeg, fallback);
    }

    private static bool Run(string ffmpeg, IReadOnlyList<string> args)
    {
        try
        {
            var info = new ProcessStartInfo(ffmpeg)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
            };

            foreach (string arg in args) info.ArgumentList.Add(arg);

            using var process = Process.Start(info);
            if (process == null) return false;

            process.ErrorDataReceived += (_, _) => { /* 读掉，别让管子堵住 */ };
            process.BeginErrorReadLine();
            process.StandardOutput.ReadToEndAsync();

            if (!process.WaitForExit(8000))
            {
                try { process.Kill(entireProcessTree: true); } catch { /* 已经退出 */ }
                return false;
            }

            string output = args[^1];
            return process.ExitCode == 0 && File.Exists(output) && new FileInfo(output).Length > 0;
        }
        catch (Exception ex)
        {
            AppLog.Warn("CapturePro.Filmstrip", "ffmpeg 取帧失败：" + ex.Message);
            return false;
        }
    }

    private static string Seconds(double value) =>
        value.ToString("0.###", CultureInfo.InvariantCulture);
}
