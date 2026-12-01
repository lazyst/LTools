using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace LTools.Features.CapturePro;

/// <summary>
/// <see cref="VideoJob"/> → 一组 ffmpeg 步骤。视频相关的命令行只在这里拼。
/// </summary>
/// <remarks>
/// <para>
/// 分三支：裁剪（单路取区间 / 倍速）、合并（多路先统一尺寸与帧率再 <c>concat</c>）、
/// 转格式（全片换格式，等同「裁剪全片 + 换格式」）。
/// </para>
/// <para>
/// 已有的两条「调过很多次才对」的口径原样复用，不重写：
/// 同格式 MP4 裁剪走 <see cref="RecordTrim.ExportArgs"/>（输入侧 <c>-ss/-to</c> + 输出侧 <c>-t</c> 收口），
/// 同格式动图裁剪走 <see cref="RecordTrim.AnimatedExportArgs"/>（<c>trim</c> 滤镜、GIF 两遍调色板）。
/// 新加的只有「换格式」与「合并」两套参数。
/// </para>
/// <para>
/// 纯函数：<c>--selftest</c> 直接断言参数形状，真正跑进程的是 <see cref="RecordRenderRunner"/>。
/// </para>
/// </remarks>
internal static class VideoCompiler
{
    /// <summary>把任务编译成渲染步骤；任务本身不合法时抛 <see cref="InvalidOperationException"/>。</summary>
    public static IReadOnlyList<RecordRenderStep> Compile(VideoJob job)
    {
        string problem = job.Validate();
        if (problem.Length > 0) throw new InvalidOperationException(problem);

        return new[] { RecordRenderStep.Of(Args(job), job.PartPath) };
    }

    /// <summary>只要参数（冒烟与自检直接比对它）。</summary>
    public static IReadOnlyList<string> Args(VideoJob job) => job.Kind switch
    {
        VideoTaskKind.Merge => MergeArgs(job),
        VideoTaskKind.Convert => ConvertArgs(job),
        VideoTaskKind.Cut => CutArgs(job),
        _ => TrimArgs(job),
    };

    // ============ 分段删除 ============

    /// <summary>
    /// 删掉中间几段：把保留的每一段 <c>trim</c> 出来（时间戳归零），再按路交错 <c>concat</c>。
    /// 只保留一段时退化成普通裁剪。音频同样分段 <c>atrim</c>（没有音轨就只拼画面）。
    /// </summary>
    private static IReadOnlyList<string> CutArgs(VideoJob job)
    {
        string input = job.Inputs[0];
        int duration = Math.Max(0, job.DurationsMs.FirstOrDefault());
        var kept = RecordTrim.KeepSegments(duration, job.Cuts);

        if (kept.Count == 0) throw new InvalidOperationException("整条都被删光了");

        bool hasAudio = job.HasAudio.Count > 0 && job.HasAudio[0];
        double speed = Math.Abs(job.Range.Speed - 1.0) > 0.0001 ? job.Range.Speed : 1.0;

        var args = new List<string> { "-y", "-hide_banner", "-loglevel", "error", "-nostats", "-i", input };

        var filters = new List<string>();
        for (int i = 0; i < kept.Count; i++)
        {
            filters.Add($"[0:v]trim=start={Seconds(kept[i].StartMs / 1000.0)}:end={Seconds(kept[i].EndMs / 1000.0)},"
                + $"setpts=PTS-STARTPTS[v{i}]");
        }

        string concatOut = speed > 1.0 || speed < 1.0 ? "[vc]" : "[v]";
        string concatInputs = string.Concat(Enumerable.Range(0, kept.Count).Select(i => $"[v{i}]"));

        if (!hasAudio)
        {
            filters.Add(concatInputs + $"concat=n={kept.Count}:v=1:a=0{concatOut}");
            if (concatOut != "[v]")
                filters.Add($"[vc]setpts=PTS/{speed.ToString("0.####", CultureInfo.InvariantCulture)}[v]");

            args.AddRange(new[] { "-filter_complex", string.Join(";", filters), "-map", "[v]", "-an" });
        }
        else
        {
            for (int i = 0; i < kept.Count; i++)
            {
                filters.Add($"[0:a]atrim=start={Seconds(kept[i].StartMs / 1000.0)}:end={Seconds(kept[i].EndMs / 1000.0)},"
                    + $"asetpts=PTS-STARTPTS[a{i}]");
            }

            filters.Add(string.Concat(Enumerable.Range(0, kept.Count).Select(i => $"[v{i}][a{i}]"))
                + $"concat=n={kept.Count}:v=1:a=1{concatOut}[ac]");

            if (concatOut != "[v]")
            {
                filters.Add($"[vc]setpts=PTS/{speed.ToString("0.####", CultureInfo.InvariantCulture)}[v]");
                filters.Add("[ac]" + string.Join(",", RecordTrim.AtempoChain(speed)
                    .Select(f => "atempo=" + f.ToString("0.####", CultureInfo.InvariantCulture))) + "[a]");
            }
            else
            {
                filters.Add("[ac]anull[a]");
            }

            args.AddRange(new[] { "-filter_complex", string.Join(";", filters), "-map", "[v]", "-map", "[a]" });
        }

        args.AddRange(new[] { "-t", Seconds(job.OutputMs / 1000.0) });
        AddVideoEncoder(args, job, hasAudio);
        AddAudio(args, job, hasAudio, 1.0);   // 倍速在上面已经按段处理过
        args.AddRange(new[] { "-movflags", "+faststart", job.PartPath });
        return args;
    }

    // ============ 裁剪 ============

    private static IReadOnlyList<string> TrimArgs(VideoJob job)
    {
        string input = job.Inputs[0];
        RecordFormat source = VideoPresets.FormatOf(input);
        bool hasAudio = job.HasAudio.Count > 0 && job.HasAudio[0];

        // 快速无损：直接剪字节（秒出、画质零损失）。切点落在关键帧上，起点可能比选区早一点。
        if (job.TrimMode == VideoTrimMode.StreamCopy && job.CanStreamCopy)
        {
            return new[]
            {
                "-y", "-hide_banner", "-loglevel", "error", "-nostats",
                "-ss", Seconds(job.Range.StartMs / 1000.0),
                "-to", Seconds(job.Range.EndMs / 1000.0),
                "-i", input,
                "-c", "copy",
                "-avoid_negative_ts", "make_zero",
                "-movflags", "+faststart",
                job.PartPath,
            };
        }

        // 同格式 MP4：沿用调好的那条（输入侧 seek + 输出侧 -t 收口），只有「按体积压」要换码率
        if (job.Target == RecordFormat.Mp4 && source == RecordFormat.Mp4 && job.TargetSizeMb <= 0)
            return RecordTrim.ExportArgs(input, job.PartPath, job.Range, hasAudio);

        // 同格式动图：沿用调好的那条（trim 滤镜取区间，GIF 两遍调色板）
        if (job.Target == source && VideoPresets.IsAnimated(source) && job.TargetSizeMb <= 0)
            return RecordTrim.AnimatedExportArgs(input, job.PartPath, job.Target, job.Range, job.Loop);

        // 换格式（含动图 → MP4、MP4 → 动图）与按体积压：解码后 trim，再按目标编码
        return Reencode(job, input, source, job.Range, hasAudio, seekBeforeInput: source == RecordFormat.Mp4);
    }

    // ============ 转格式（全片换格式）============

    private static IReadOnlyList<string> ConvertArgs(VideoJob job)
    {
        string input = job.Inputs[0];
        RecordFormat source = VideoPresets.FormatOf(input);
        bool hasAudio = job.HasAudio.Count > 0 && job.HasAudio[0];

        if (job.Target == source)
            throw new InvalidOperationException("源和目标都是 " + RecordPlan.FormatName(source) + "，不用转");

        bool animatedSource = VideoPresets.IsAnimated(source);
        return Reencode(job, input, source,
            new TrimRange(0, Math.Max(1, job.DurationsMs.FirstOrDefault()), 1.0),
            hasAudio, seekBeforeInput: !animatedSource);
    }

    /// <summary>
    /// 解码后重编码到目标格式：<paramref name="seekBeforeInput"/> 时用输入侧 <c>-ss/-to</c>（快），
    /// 否则用 <c>trim</c> 滤镜（动图 seek 会坏）。
    /// </summary>
    private static IReadOnlyList<string> Reencode(VideoJob job, string input, RecordFormat source,
        TrimRange range, bool hasAudio, bool seekBeforeInput)
    {
        var args = new List<string> { "-y", "-hide_banner", "-loglevel", "error", "-nostats" };

        if (seekBeforeInput)
        {
            args.AddRange(new[] { "-ss", Seconds(range.StartMs / 1000.0), "-to", Seconds(range.EndMs / 1000.0) });
        }

        args.AddRange(new[] { "-i", input });

        var video = new List<string>();
        if (!seekBeforeInput)
            video.Add($"trim=start={Seconds(range.StartMs / 1000.0)}:end={Seconds(range.EndMs / 1000.0)}");

        video.Add(Math.Abs(range.Speed - 1.0) > 0.0001
            ? "setpts=(PTS-STARTPTS)/" + range.Speed.ToString("0.####", CultureInfo.InvariantCulture)
            : "setpts=PTS-STARTPTS");

        bool animated = VideoPresets.IsAnimated(job.Target);
        int fps = AnimatedFps(job);
        if (fps > 0) video.Add("fps=" + fps.ToString(CultureInfo.InvariantCulture));

        if (animated && job.Width >= 2)
            video.Add("scale=" + job.Width.ToString(CultureInfo.InvariantCulture) + ":-2");

        args.AddRange(new[] { "-t", Seconds(job.OutputMs / 1000.0) });

        if (animated) args.Add("-an");

        if (job.Target == RecordFormat.Gif)
        {
            string pre = string.Join(",", video) + ",";
            args.AddRange(new[]
            {
                "-filter_complex",
                $"[0:v]{pre}split[a][b];[a]palettegen=stats_mode=diff[p];"
                + "[b][p]paletteuse=dither=sierra2_4a:diff_mode=rectangle",
                "-loop", job.Loop ? "0" : "1",
                job.PartPath,
            });
            return args;
        }

        args.AddRange(new[] { "-vf", string.Join(",", video) });

        if (job.Target == RecordFormat.Apng)
        {
            args.AddRange(new[] { "-plays", job.Loop ? "0" : "1", "-c:v", "apng" });
        }
        else if (job.Target == RecordFormat.Webp)
        {
            args.AddRange(new[]
            {
                "-c:v", "libwebp_anim", "-lossless", "0", "-q:v", "75", "-loop", job.Loop ? "0" : "1",
            });
        }
        else
        {
            // MP4：H.264 + AAC（有条音轨就编码，没有就 -an）
            AddVideoEncoder(args, job, hasAudio);
            AddAudio(args, job, hasAudio, range.Speed);
            args.AddRange(new[] { "-movflags", "+faststart" });
        }

        args.Add(job.PartPath);
        return args;
    }

    // ============ 合并 ============

    /// <summary>
    /// 多路合并：每路先统一尺寸（缩放 + 补边）、帧率、像素格式，再 <c>concat</c>。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 不赌「各路参数一致」——分辨率 / 帧率 / 采样率只要有一路不同，<c>concat</c> 就会错帧或者直接失败。
    /// 缺音轨的那几路补 <c>anullsrc</c>（长度就是那一路的时长），不然音频条的序号会错位。
    /// </para>
    /// <para>
    /// 合并一律重编码：直接 <c>-c copy</c> 只在参数完全一致的理想情况下成立，而用户的素材往往不是。
    /// </para>
    /// </remarks>
    private static IReadOnlyList<string> MergeArgs(VideoJob job)
    {
        int count = job.Inputs.Count;
        var (width, height) = job.EvenSize();
        if (width < 2 || height < 2) throw new InvalidOperationException("合并要有成品尺寸（取第一条的宽度与高度）");

        int fps = job.Fps > 0 ? job.Fps : RecordPlan.DefaultFps;
        bool anyAudio = job.AnyAudio;

        var args = new List<string> { "-y", "-hide_banner", "-loglevel", "error", "-nostats" };

        // 输入 + 缺音轨那几路的静音源
        for (int i = 0; i < count; i++) args.AddRange(new[] { "-i", job.Inputs[i] });

        var silence = new Dictionary<int, int>();   // 输入序号 → 静音源在 -i 列表里的下标
        if (anyAudio)
        {
            for (int i = 0; i < count; i++)
            {
                if (HasAudioAt(job, i)) continue;

                silence[i] = count + silence.Count;
                int ms = Math.Max(1, DurationAt(job, i));
                args.AddRange(new[]
                {
                    "-f", "lavfi", "-t", Seconds(ms / 1000.0),
                    "-i", "anullsrc=r=48000:cl=stereo",
                });
            }
        }

        var filters = new List<string>();
        for (int i = 0; i < count; i++)
        {
            filters.Add($"[{i}:v]scale={width}:{height}:force_original_aspect_ratio=decrease,"
                + $"pad={width}:{height}:(ow-iw)/2:(oh-ih)/2,setsar=1,fps={fps},format=yuv420p[v{i}]");
        }

        if (!anyAudio)
        {
            filters.Add(string.Concat(Enumerable.Range(0, count).Select(i => $"[v{i}]"))
                + $"concat=n={count}:v=1:a=0[v]");

            args.AddRange(new[] { "-filter_complex", string.Join(";", filters), "-map", "[v]", "-an" });
        }
        else
        {
            for (int i = 0; i < count; i++)
            {
                string index = HasAudioAt(job, i) ? $"{i}:a" : $"{silence[i]}:a";
                filters.Add($"[{index}]aresample=48000,aformat=sample_fmts=fltp:channel_layouts=stereo[a{i}]");
            }

            // concat 要**按路交错**喂：v0 a0 v1 a1 …（只给 [v0][v1] 再声明 a=1 会直接失败）
            filters.Add(string.Concat(Enumerable.Range(0, count).Select(i => $"[v{i}][a{i}]"))
                + $"concat=n={count}:v=1:a=1[v][a]");

            args.AddRange(new[] { "-filter_complex", string.Join(";", filters), "-map", "[v]", "-map", "[a]" });
        }

        args.AddRange(new[] { "-t", Seconds(job.OutputMs / 1000.0) });
        AddVideoEncoder(args, job, anyAudio);
        AddAudio(args, job, anyAudio, 1.0);
        args.AddRange(new[] { "-movflags", "+faststart", job.PartPath });
        return args;
    }

    // ============ 共用 ============

    /// <summary>视频编码器：按目标体积压就给码率，否则用恒定质量的 CRF。</summary>
    private const string Crf = "18";   // 与 RecordTrim.ExportArgs 的裁剪质量一致（视觉无损、体积可控）

    private static void AddVideoEncoder(List<string> args, VideoJob job, bool hasAudio)
    {
        args.AddRange(new[] { "-c:v", "libx264", "-preset", "veryfast", "-pix_fmt", "yuv420p" });

        int kbps = VideoPresets.TargetKbps(job.TargetSizeMb, job.OutputMs / 1000, hasAudio);
        if (kbps <= 0)
        {
            args.AddRange(new[] { "-crf", Crf });
            return;
        }

        args.AddRange(new[]
        {
            "-b:v", kbps.ToString(CultureInfo.InvariantCulture) + "k",
            "-maxrate", (kbps * 3 / 2).ToString(CultureInfo.InvariantCulture) + "k",
            "-bufsize", (kbps * 2).ToString(CultureInfo.InvariantCulture) + "k",
        });
    }

    private static void AddAudio(List<string> args, VideoJob job, bool hasAudio, double speed)
    {
        if (!hasAudio || VideoPresets.IsAnimated(job.Target))
        {
            args.Add("-an");
            return;
        }

        var chain = Math.Abs(speed - 1.0) > 0.0001 ? RecordTrim.AtempoChain(speed) : Array.Empty<double>();
        if (chain.Count > 0)
            args.AddRange(new[] { "-af", string.Join(",", chain.Select(f => "atempo=" + f.ToString("0.####", CultureInfo.InvariantCulture))) });

        args.AddRange(new[] { "-c:a", "aac", "-b:a", "192k" });
    }

    /// <summary>动图目标的帧率：按格式上限压（GIF 15fps、其它用调用方给的）。0 = 不动帧率。</summary>
    private static int AnimatedFps(VideoJob job)
    {
        if (!VideoPresets.IsAnimated(job.Target)) return job.Fps > 0 ? RecordPlan.NormalizeFps(job.Fps) : 0;
        int fps = job.Fps > 0 ? job.Fps : VideoPresets.AnimatedMaxFps;
        return Math.Clamp(fps, RecordPlan.MinFps, VideoPresets.AnimatedMaxFps);
    }

    private static bool HasAudioAt(VideoJob job, int index) =>
        index < job.HasAudio.Count && job.HasAudio[index];

    private static int DurationAt(VideoJob job, int index) =>
        index < job.DurationsMs.Count ? Math.Max(1, job.DurationsMs[index]) : 1;

    private static string Seconds(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
