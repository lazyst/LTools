using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using LTools.Core;
using LTools.Native;
using LTools.Views;
using LTools.Views.CapturePro;

namespace LTools.Features.CapturePro;

/// <summary>
/// 裁剪 / 倍速的会话：开窗口、探测音轨、导出、复制。
/// </summary>
/// <remarks>
/// <para>
/// 窗口只管界面（时间轴 / 预览 / 倍速），导出与文件操作都在这里，
/// 这样录制结束时的「录完直接裁剪」与采集历史里的「裁剪…」走的是同一条路。
/// </para>
/// <para>
/// 导出**永远写新文件**（<c>&lt;名字&gt;-裁剪.&lt;原格式&gt;</c>，重名加序号），原片不动——
/// 与上游「Publication uses temporary files and never replaces a source」一致。
/// </para>
/// <para>
/// 输出格式跟随源记录（MP4 / GIF / APNG / WebP）：动图记录不能写成 <c>.mp4</c>，
/// 以前全区间复制会出现「.mp4 名字里装着 GIF 字节」的坏文件。
/// </para>
/// </remarks>
internal static class RecordTrimSession
{
    /// <summary>打开裁剪窗口（**必须在 UI 线程**调用）。</summary>
    public static void Open(CaptureEntry entry)
    {
        var window = new RecordTrimWindow(entry);
        WindowFront.Show(window);
    }

    /// <summary>源记录的扩展名（小写、不含点；默认 mp4）。</summary>
    public static string ExtensionOf(CaptureEntry entry) =>
        CaptureCatalog.NormalizeRecordExtension(CaptureCatalog.ExtensionOf(entry.File));

    /// <summary>
    /// 导出用的临时路径（<c>cache/render</c>，与录制会话目录分开——开录像时不会把这里清掉）。
    /// 成功后再由 <see cref="Remember"/> 搬进采集历史，或由「另存为」直接写到用户选的位置。
    /// </summary>
    public static string TempOutput(string extension)
    {
        Directory.CreateDirectory(RecordRecovery.RenderDir);
        RecordRecovery.CleanRenderDir(TimeSpan.FromDays(1));
        return Path.Combine(RecordRecovery.RenderDir, "trim-" + IdFactory.ShortId() + "." + extension);
    }

    public static string BaseName(CaptureEntry entry)
    {
        string file = CaptureCatalog.FilePath(entry);
        string name = Path.GetFileNameWithoutExtension(file);
        return string.IsNullOrWhiteSpace(name) ? "录屏" : name;
    }

    /// <summary>
    /// 打开剪辑窗口时探一次：时长 / 尺寸 / 有没有音轨都以**文件**为准
    /// （历史里记的时长可能是「帧数 ÷ 帧率」，抓帧掉过帧时比文件长）。
    /// 读不出来返回空值，调用方退回历史里的记录。
    /// </summary>
    public static RecordMediaInfo Probe(CaptureEntry entry)
    {
        string? ffmpeg = RecordPlan.FindFfmpeg();
        if (ffmpeg == null) return RecordMediaInfo.Empty;

        return RecordProbe.Read(ffmpeg, CaptureCatalog.FilePath(entry));
    }

    /// <summary>从 ffmpeg 的流信息里判有没有音频（<c>Stream #0:1: Audio: aac…</c>）。</summary>
    internal static bool HasAudioStream(string info) => RecordProbe.HasAudioStream(info);

    /// <summary>从 <c>Duration: 00:01:23.45</c> 解析毫秒；解析不出返回 0。</summary>
    internal static int ParseDurationMs(string info) => RecordProbe.ParseDurationMs(info);

    /// <summary>
    /// 导出裁剪结果。全片 + 1.0x 直接复制字节（上游同样的「复用原文件」），其余重编码。
    /// 返回 false 时 <paramref name="error"/> 是给用户看的说明。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 重编码走与录屏收尾同一个渲染进度对话框（上游 <c>RecordingTrimSession</c> 也共用
    /// <c>RecordingRenderDialog</c>）：能看进度、能取消，失败后能重试 / 保留源文件 / 丢弃。
    /// </para>
    /// <para>
    /// 输出格式跟随源记录：MP4 走 <see cref="RecordTrim.ExportArgs"/>，动图走
    /// <see cref="RecordTrim.AnimatedExportArgs"/>（GIF 两遍调色板、APNG / WebP 同族编码器）。
    /// </para>
    /// </remarks>
    public static bool Export(CaptureEntry entry, string output, TrimRange range, bool hasAudio,
        out string error, Int32Rect anchor = default, bool loop = true, bool fast = false,
        int targetSizeMb = 0, IReadOnlyList<(int StartMs, int EndMs)>? cuts = null, int durationMs = 0)
    {
        error = "";

        string input = CaptureCatalog.FilePath(entry);
        if (!File.Exists(input))
        {
            error = "原片不在了：" + input;
            return false;
        }

        string? ffmpeg = RecordPlan.FindFfmpeg();
        if (ffmpeg == null)
        {
            error = "没找到 ffmpeg";
            return false;
        }

        string extension = ExtensionOf(entry);
        RecordFormat format = RecordPlan.ParseFormat(extension);

        bool cut = cuts != null && cuts.Count > 0;

        // 一次裁剪就是一条「视频任务」：参数拼装在 VideoCompiler，这里只管路径、进度与登记
        var job = new VideoJob
        {
            Kind = cut ? VideoTaskKind.Cut : VideoTaskKind.Trim,
            Inputs = new[] { input },
            DurationsMs = new[] { durationMs > 0 ? durationMs : Math.Max(0, entry.DurationMs) },
            HasAudio = new[] { hasAudio },
            Range = range,
            Cuts = cuts ?? Array.Empty<(int, int)>(),
            Target = format,
            Loop = loop,
            // 分段删除要逐段 trim 再拼，剪字节没有意义
            TrimMode = fast && !cut ? VideoTrimMode.StreamCopy : VideoTrimMode.Precise,
            TargetSizeMb = Math.Max(0, targetSizeMb),
            Output = output,
        };

        try
        {
            if (job.IsByteCopy)
            {
                // 全片 + 1.0x：按**源格式**复制，别把 GIF 的字节写进 .mp4 文件名
                File.Copy(input, output, true);
                return true;
            }

            // 先写 .part 再改名：导出中途失败不会留下一个看起来正常的半成品
            string part = job.PartPath;
            File.Delete(part);

            var outcome = RecordRenderRunner.Run(ffmpeg, TempDirOf(input), anchor,
                job.SourceMs, VideoCompiler.Compile(job));

            if (!outcome.Ok)
            {
                File.Delete(part);

                if (outcome.Discarded) error = "已丢弃这次导出";
                else if (outcome.Cancelled) error = "已取消导出";
                else error = "导出没有完成：" + outcome.Error;
                return false;
            }

            if (!File.Exists(part) || new FileInfo(part).Length == 0)
            {
                File.Delete(part);
                error = "导出结果是空的";
                return false;
            }

            File.Move(part, output, true);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// 「源文件保留在」那一栏：重编码时源文件是**原片**，别指向录制缓存目录
    /// （那个目录里的东西下次启动就清）。给「保留源文件」的用户看到的东西要还在。
    /// </summary>
    private static string TempDirOf(string input)
    {
        string? folder = Path.GetDirectoryName(input);
        return string.IsNullOrEmpty(folder) ? input : folder;
    }

    /// <summary>把成品放进剪贴板（文件形式，资源管理器里能直接粘贴）。</summary>
    public static bool CopyToClipboard(string path)
    {
        try
        {
            return NativeClipboard.SetFileList(new[] { path }, cut: false);
        }
        catch (Exception ex)
        {
            AppLog.Warn("CapturePro.Trim", "复制裁剪结果失败：" + ex.Message);
            return false;
        }
    }

    /// <summary>采集历史里的一条记录（导出成功后登记，让裁剪结果也能在历史里找到）。</summary>
    /// <returns>成品在采集历史里的路径；登记失败返回 null（临时文件保持原样）。</returns>
    public static string? Remember(CaptureEntry source, string tempFile, TrimRange range) =>
        RememberFile(tempFile, "录屏 · 裁剪", source.Width, source.Height, range.OutputMs);

    /// <summary>
    /// 把任意成品登记进采集历史：时长 / 尺寸以**文件**为准，读不出来才用调用方给的估算值。
    /// </summary>
    /// <param name="action">来源栏上的动作（<c>录屏 · 裁剪</c> / <c>录屏 · 合并</c>）。</param>
    public static string? RememberFile(string tempFile, string action,
        int fallbackWidth = 0, int fallbackHeight = 0, int fallbackDurationMs = 0)
    {
        try
        {
            string extension = CaptureCatalog.NormalizeRecordExtension(CaptureCatalog.ExtensionOf(tempFile));

            // 时长 / 尺寸同样以文件为准（倍速后的成品时长和区间算出来的会差几毫秒）
            string? ffmpeg = RecordPlan.FindFfmpeg();

            var info = ffmpeg != null ? RecordProbe.Read(ffmpeg, tempFile) : RecordMediaInfo.Empty;

            int durationMs = info.DurationMs > 0 ? info.DurationMs : Math.Max(0, fallbackDurationMs);
            int width = info.HasVideo ? info.Width : fallbackWidth;
            int height = info.HasVideo ? info.Height : fallbackHeight;

            // 成品只有文件、没有内存帧（裁剪 / 合并 / 转格式都是）：从视频里取一帧当封面，
            // 否则采集历史里这条卡片就是「没有封面帧」。必须在 CreateRecord 之前取——它会把文件搬走。
            var poster = ffmpeg != null ? RecordPoster.Grab(ffmpeg, tempFile) : null;

            var entry = CaptureCatalog.CreateRecord(width, height, action, extension,
                durationMs, tempFile, poster);

            return entry == null ? null : CaptureCatalog.FilePath(entry);
        }
        catch (Exception ex)
        {
            AppLog.Warn("CapturePro.Trim", "登记" + action + "结果失败：" + ex.Message);
            return null;
        }
    }
}
