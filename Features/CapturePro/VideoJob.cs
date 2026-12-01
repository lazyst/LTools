using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace LTools.Features.CapturePro;

/// <summary>视频任务要做什么：裁剪 / 合并 / 转格式（裁剪 + 全片换格式就是转格式）/ 分段删除。</summary>
internal enum VideoTaskKind
{
    Trim,
    Merge,
    Convert,
    Cut,
}

/// <summary>
/// 裁剪怎么剪：<see cref="Precise"/> = 重编码（切点精确到帧）；
/// <see cref="StreamCopy"/> = 直接剪字节（秒出、画质零损失，但切点落在关键帧上，可能比选区早几秒）。
/// </summary>
internal enum VideoTrimMode
{
    Precise,
    StreamCopy,
}

/// <summary>
/// 一次视频任务：几路输入 → 一个成品。**纯数据**，不带路径判断、不碰进程。
/// </summary>
/// <remarks>
/// <para>
/// 裁剪、合并、转格式、按目标体积压缩全都描述成这一个对象，ffmpeg 命令行只在
/// <see cref="VideoCompiler"/> 里拼——以前这些参数散在 <see cref="RecordTrim"/> 与
/// <see cref="RecordPlan"/> 里，加一个「拼接」就得再抄一份。
/// </para>
/// <para>
/// 输入片长 / 有没有音轨由调用方先探好（<see cref="RecordProbe"/>）：编译参数是纯函数，
/// <c>--selftest</c> 直接断言拼出来的命令行。
/// </para>
/// </remarks>
internal sealed record VideoJob
{
    public VideoTaskKind Kind { get; init; } = VideoTaskKind.Trim;

    /// <summary>输入文件（合并时至少两路）。</summary>
    public IReadOnlyList<string> Inputs { get; init; } = Array.Empty<string>();

    /// <summary>每路输入的片长（毫秒），只用来算进度与总时长。</summary>
    public IReadOnlyList<int> DurationsMs { get; init; } = Array.Empty<int>();

    /// <summary>每路输入有没有音轨（合并时缺的那几路补静音）。</summary>
    public IReadOnlyList<bool> HasAudio { get; init; } = Array.Empty<bool>();

    /// <summary>源时间轴上的区间 + 倍速（只对单路输入有意义）。</summary>
    public TrimRange Range { get; init; } = new(0, 0, 1);

    /// <summary>分段删除：要删掉的几段（源时间轴，毫秒）。只对 <see cref="VideoTaskKind.Cut"/> 有用。</summary>
    public IReadOnlyList<(int StartMs, int EndMs)> Cuts { get; init; } = Array.Empty<(int, int)>();

    /// <summary>成品格式。</summary>
    public RecordFormat Target { get; init; } = RecordFormat.Mp4;

    /// <summary>动图是否循环（GIF / APNG / WebP）。</summary>
    public bool Loop { get; init; } = true;

    /// <summary>裁剪口径：精确重编码 / 直接剪字节。</summary>
    public VideoTrimMode TrimMode { get; init; } = VideoTrimMode.Precise;

    /// <summary>目标体积（MB）；0 = 按默认质量，不压。</summary>
    public int TargetSizeMb { get; init; }

    /// <summary>成品路径（编译时只用来写进命令行）。</summary>
    public string Output { get; init; } = "";

    /// <summary>成品尺寸（合并时按它统一缩放；0 = 用第一路输入的尺寸）。</summary>
    public int Width { get; init; }

    public int Height { get; init; }

    /// <summary>成品帧率（合并 / 转格式时统一；0 = 不指定）。</summary>
    public int Fps { get; init; }

    /// <summary>先写 <c>.part.&lt;ext&gt;</c> 再改名：中途失败不会留下看着正常的半成品。</summary>
    public string PartPath =>
        Output + ".part." + VideoPresets.Extension(Target);

    /// <summary>成品时长（毫秒）：裁剪按区间换算倍速，合并 / 转格式把各路加起来，分段删除按保留段算。</summary>
    public int OutputMs => Kind switch
    {
        VideoTaskKind.Merge => DurationsMs.Sum(d => Math.Max(0, d)),
        VideoTaskKind.Convert => Math.Max(0, DurationsMs.FirstOrDefault()),
        VideoTaskKind.Cut => (int)Math.Round(
            RecordTrim.KeptMs(RecordTrim.KeepSegments(DurationsMs.FirstOrDefault(), Cuts))
            / Math.Max(0.05, Range.Speed)),
        _ => Range.OutputMs,
    };

    /// <summary>真正要编码的源时长（进度条按它走）。</summary>
    public int SourceMs => Kind switch
    {
        VideoTaskKind.Merge => DurationsMs.Sum(d => Math.Max(0, d)),
        VideoTaskKind.Convert => Math.Max(0, DurationsMs.FirstOrDefault()),
        VideoTaskKind.Cut => Math.Max(1, DurationsMs.FirstOrDefault()),
        _ => Math.Max(1, Range.EndMs - Range.StartMs),
    };

    /// <summary>有没有任何一路带声音。</summary>
    public bool AnyAudio => HasAudio.Any(a => a);

    /// <summary>全片 + 原样 + 不压缩：可以直接复制字节，不用 ffmpeg。</summary>
    public bool IsByteCopy => Kind == VideoTaskKind.Trim && TargetSizeMb <= 0
        && Inputs.Count == 1
        && Range.IsFullRange(Math.Max(Range.EndMs, DurationsMs.FirstOrDefault()))
        && VideoPresets.FormatOf(Inputs[0]) == Target;

    /// <summary>
    /// 能不能「剪字节不重编码」：同格式 MP4、不改倍速、不压体积。
    /// 动图 / 换格式 / 改倍速都必须重编码（时间戳和编码器都得换）。
    /// </summary>
    public bool CanStreamCopy => Kind == VideoTaskKind.Trim && TargetSizeMb <= 0
        && Inputs.Count == 1
        && Target == RecordFormat.Mp4
        && VideoPresets.FormatOf(Inputs[0]) == RecordFormat.Mp4
        && Math.Abs(Range.Speed - 1.0) < 0.0001;

    /// <summary>
    /// 能不能这么干：合并至少两路、动图只做单路、按体积压只对 MP4。
    /// **纯形状判断，不读盘**（文件在不在由 <see cref="MissingInput"/> 单独问，
    /// 这样自检 / 冒烟可以只验参数形状，不必先造真实素材）。
    /// 返回空串 = 可以；否则是给用户看的一句话。
    /// </summary>
    public string Validate()
    {
        if (Inputs.Count == 0) return "没有输入文件";

        if (Kind == VideoTaskKind.Merge && Inputs.Count < 2) return "合并至少要两条";

        if (Kind == VideoTaskKind.Cut)
        {
            if (Inputs.Count != 1) return "分段删除只对单条录屏";
            if (Cuts.Count == 0) return "还没有要删的段落";
            if (RecordTrim.KeepSegments(DurationsMs.FirstOrDefault(), Cuts).Count == 0) return "整条都被删光了";
            if (Target != RecordFormat.Mp4) return "分段删除只支持 MP4";
        }

        bool animated = Target != RecordFormat.Mp4;
        if (animated && Inputs.Count > 1) return "动图（GIF / APNG / WebP）只能一条一条处理";

        if (TargetSizeMb > 0 && animated) return "按体积压缩只支持 MP4";

        if (Output.Length == 0) return "没有成品路径";

        return "";
    }

    /// <summary>第一路不存在的输入（没有就返回 null）。要读盘，所以和 <see cref="Validate"/> 分开。</summary>
    public string? MissingInput() => Inputs.FirstOrDefault(path => !File.Exists(path));

    /// <summary>合并 / 转格式时统一到的尺寸：奇数会踩 yuv420p 的色度采样，往下取偶。</summary>
    public (int Width, int Height) EvenSize() => (Even(Width), Even(Height));

    private static int Even(int value) => value < 2 ? 0 : value - (value % 2);
}

/// <summary>
/// 格式口径：扩展名、中文名、动图判定、按目标体积换算码率。
/// </summary>
/// <remarks>录制、裁剪、合并、转格式都从这里取，别再各写一份 switch。</remarks>
internal static class VideoPresets
{
    /// <summary>支持的成品格式（顺序即界面上出现的顺序）。</summary>
    public static readonly IReadOnlyList<RecordFormat> All = new[]
    {
        RecordFormat.Mp4, RecordFormat.Gif, RecordFormat.Apng, RecordFormat.Webp,
    };

    public static string Extension(RecordFormat format) => format switch
    {
        RecordFormat.Gif => "gif",
        RecordFormat.Apng => "apng",
        RecordFormat.Webp => "webp",
        _ => "mp4",
    };

    /// <summary>从扩展名（不带点、大小写随意）反推格式。</summary>
    public static RecordFormat Parse(string? extension) => extension?.Trim().TrimStart('.').ToLowerInvariant() switch
    {
        "gif" => RecordFormat.Gif,
        "apng" => RecordFormat.Apng,
        "webp" => RecordFormat.Webp,
        _ => RecordFormat.Mp4,
    };

    /// <summary>从文件路径反推格式（认不出的按 MP4，与采集历史的扩展名归一一致）。</summary>
    public static RecordFormat FormatOf(string? path) => Parse(Path.GetExtension(path ?? ""));

    public static bool IsAnimated(RecordFormat format) => format != RecordFormat.Mp4;

    /// <summary>动图的帧率上限（再高文件大得离谱、看起来也没区别）。</summary>
    public const int AnimatedMaxFps = 15;

    /// <summary>动图的宽度上限。</summary>
    public const int AnimatedMaxWidth = 960;

    /// <summary>音频轨大概占多少码率（kbps）：按体积压时从总预算里先扣掉。</summary>
    public const int AudioKbps = 192;

    /// <summary>
    /// 按目标体积换算视频码率（kbps）：<c>MB × 8192 / 秒数</c> 再扣掉音轨。
    /// 结果夹在 150 kbps – 40 Mbps 之间（太低画质没法看，太高还不如不压）。
    /// </summary>
    public static int TargetKbps(int targetSizeMb, int seconds, bool hasAudio)
    {
        if (targetSizeMb <= 0 || seconds <= 0) return 0;

        double totalKbps = targetSizeMb * 8192.0 / seconds;
        double video = totalKbps - (hasAudio ? AudioKbps : 0);
        return (int)Math.Clamp(video, 150, 40000);
    }
}
