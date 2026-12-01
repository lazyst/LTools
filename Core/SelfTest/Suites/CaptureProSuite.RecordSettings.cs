using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LTools.Features;
using LTools.Features.CapturePro;
using LTools.Views.CapturePro;

namespace LTools.Core.SelfTest;

/// <summary>CaptureProSuite 的「录屏：设置 / 裁剪 / 特效」部分。</summary>
internal static partial class CaptureProSuite
{
    // ============ 录屏：裁剪 / 倍速 ============

    /// <summary>
    /// 裁剪区间夹取、倍速档位、<c>atempo</c> 串联（单级只接受 0.5–2.0）、
    /// 导出参数与文件名；以及从 ffmpeg 输出里读时长 / 音轨。
    /// </summary>
    private static void RecordTrimRules()
    {
        // ---- 区间夹取 ----
        var all = RecordTrim.Normalize(0, 10_000, 1.0, 10_000);
        Check.Equal(0, all.StartMs, "起点");
        Check.Equal(10_000, all.EndMs, "终点");
        Check.Equal(10_000, all.SourceMs, "源时长");
        Check.Equal(10_000, all.OutputMs, "1.0x 成品时长 = 源时长");
        Check.True(all.IsFullRange(10_000), "整片 + 1.0x 是全片");

        var flipped = RecordTrim.Normalize(8_000, 2_000, 1.0, 10_000);
        Check.True(flipped.EndMs > flipped.StartMs, "终点在起点前面时被推开（不会出现负区间）");
        Check.Equal(RecordTrim.MinDurationMs, flipped.SourceMs, "至少留一帧");

        var past = RecordTrim.Normalize(0, 99_999, 1.0, 10_000);
        Check.Equal(10_000, past.EndMs, "终点不越过片长");

        var negative = RecordTrim.Normalize(-5_000, 5_000, 1.0, 10_000);
        Check.Equal(0, negative.StartMs, "起点负数收到 0");

        var fast = RecordTrim.Normalize(0, 6_000, 2.0, 10_000);
        Check.Equal(3_000, fast.OutputMs, "2.0x 成品时长减半");
        Check.False(fast.IsFullRange(10_000), "剪过就不是全片");

        var slow = RecordTrim.Normalize(0, 6_000, 0.5, 10_000);
        Check.Equal(12_000, slow.OutputMs, "0.5x 成品时长翻倍");

        // 倍速夹取 + 吸附到标准档
        Check.Equal(RecordTrim.MaxSpeed, RecordTrim.Normalize(0, 1000, 99, 1000).Speed, "倍速夹到 3.0");
        Check.Equal(RecordTrim.MinSpeed, RecordTrim.Normalize(0, 1000, 0.01, 1000).Speed, "倍速夹到 0.25");
        Check.Equal(1.5, RecordTrim.Normalize(0, 1000, 1.4, 1000).Speed, "1.4 吸附到 1.5");
        Check.Equal(1.0, RecordTrim.Normalize(0, 1000, double.NaN, 1000).Speed, "NaN 当 1.0");

        // 零长度片（读不出时长的坏文件）也不炸
        var empty = RecordTrim.Normalize(0, 0, 1.0, 0);
        Check.True(empty.EndMs >= empty.StartMs, "零长度片不会算出倒置区间");

        // ---- 文案 ----
        Check.Equal("1.0x", RecordTrim.SpeedText(1.0), "1.0 保留一位");
        Check.Equal("0.25x", RecordTrim.SpeedText(0.25), "0.25 不补零");
        Check.Equal("2.0x", RecordTrim.SpeedText(2.0), "2.0 保留一位");
        Check.Equal("00:00.000", RecordTrim.FormatSeconds(0), "零时码");
        Check.Equal("01:02.345", RecordTrim.FormatSeconds(62_345), "带毫秒的时间码");
        Check.Equal("00:16", RecordPlan.FormatClock(16_000), "摘要用整秒时码");

        // ---- atempo 串联：单级只接受 0.5–2.0 ----
        Check.Equal(0, RecordTrim.AtempoChain(1.0).Count, "1.0x 不挂音频滤镜");
        Check.Equal("2,1.5", string.Join(",", RecordTrim.AtempoChain(3.0)), "3.0x = 2.0 + 1.5");
        Check.Equal("0.5,0.5", string.Join(",", RecordTrim.AtempoChain(0.25)), "0.25x = 0.5 + 0.5");
        Check.Equal("2", string.Join(",", RecordTrim.AtempoChain(2.0)), "2.0x 一级就够");
        Check.Equal("0.5", string.Join(",", RecordTrim.AtempoChain(0.5)), "0.5x 一级就够");
        Check.Equal("1.25", string.Join(",", RecordTrim.AtempoChain(1.25)), "1.25x 一级");
        Check.Equal(0, RecordTrim.AtempoChain(0).Count, "0 不产出（调用方自己判）");

        foreach (double speed in RecordTrim.Speeds)
        {
            double product = 1;
            foreach (double factor in RecordTrim.AtempoChain(speed))
            {
                Check.True(factor is >= 0.5 and <= 2.0, $"每级 atempo 都在 0.5–2.0（{speed}x → {factor}）");
                product *= factor;
            }

            if (Math.Abs(speed - 1.0) > 0.0001)
                Check.True(Math.Abs(product - speed) < 0.001, $"{speed}x 的因子乘积等于倍速（{product}）");
        }

        // ---- 导出参数 ----
        var cut = RecordTrim.Normalize(2_000, 8_000, 1.0, 10_000);
        var cutArgs = RecordTrim.ExportArgs("in.mp4", "out.mp4", cut, hasAudio: true);
        string cutLine = string.Join(" ", cutArgs);
        Check.True(cutLine.Contains("-ss 2") && cutLine.Contains("-to 8"), "按源时间切（秒）");
        Check.True(cutLine.IndexOf("-ss", StringComparison.Ordinal)
            < cutLine.IndexOf("-i in.mp4", StringComparison.Ordinal),
            "-ss / -to 必须放在 -i 之前（否则时间基准变成输出时间轴，倍速会剪错）");
        Check.True(cutLine.Contains("-t 6"), "输出侧 -t 按成品时长收口（1.0x 剪 6 秒 = 6 秒）");
        Check.True(cutLine.IndexOf("-t 6", StringComparison.Ordinal)
            > cutLine.IndexOf("-i in.mp4", StringComparison.Ordinal),
            "-t 是输出选项，要放在 -i 之后");
        Check.True(cutLine.Contains("-c:a aac"), "声音一律重编码（切点不在音频包边界上）");
        Check.False(cutLine.Contains("setpts"), "1.0x 不改画面时间戳");
        Check.False(cutLine.Contains("atempo"), "1.0x 不挂 atempo");
        Check.True(cutLine.Contains("libx264"), "画面重编码（裁剪必须重编）");
        Check.True(cutLine.Contains("+faststart"), "导出也转 faststart");
        Check.Equal("out.mp4", cutArgs[^1], "输出在最后一个参数");

        var sped = RecordTrim.Normalize(1_000, 4_000, 2.0, 10_000);
        var spedArgs = RecordTrim.ExportArgs("in.mp4", "out.mp4", sped, hasAudio: true);
        string spedLine = string.Join(" ", spedArgs);
        Check.True(spedLine.Contains("setpts=(PTS-STARTPTS)/2"), "画面按倍速改时间戳");
        Check.True(spedLine.Contains("atempo=2"), "声音用 atempo 跟速");
        Check.True(spedLine.Contains("-t 1.5"), "成品时长按倍速换算（3 秒剪成 2 倍 = 1.5 秒）");

        var silent = RecordTrim.ExportArgs("in.mp4", "out.mp4", cut, hasAudio: false);
        Check.True(string.Join(" ", silent).Contains("-an"), "没有音轨就明确 -an");

        // ---- 导出文件名：永远不覆盖原片 ----
        string dir = Path.Combine("C:\\v", "records");
        Check.Equal(Path.Combine(dir, "rec-裁剪.mp4"), RecordTrim.OutputPath(dir, "rec", _ => false),
            "默认是「原名字-裁剪」");
        Check.Equal(Path.Combine(dir, "rec-裁剪-2.mp4"),
            RecordTrim.OutputPath(dir, "rec", p => p.EndsWith("rec-裁剪.mp4", StringComparison.Ordinal)),
            "已经存在就加序号");

        // ---- ffmpeg 输出解析（老记录 / 外部文件才需要问）----
        const string info =
            "Input #0, mov,mp4,m4a,3gp,3g2,mj2, from 'x.mp4':\n" +
            "  Duration: 00:01:02.34, start: 0.000000, bitrate: 1200 kb/s\n" +
            "  Stream #0:0[0x1](und): Video: h264 (High), yuv420p, 1920x1080, 30 fps\n" +
            "  Stream #0:1[0x2](und): Audio: aac (LC), 48000 Hz, stereo, fltp, 192 kb/s";

        Check.Equal(62_340, RecordTrimSession.ParseDurationMs(info), "从 Duration 行读毫秒");
        Check.True(RecordTrimSession.HasAudioStream(info), "有 Audio 流");
        Check.False(RecordTrimSession.HasAudioStream(
            "  Stream #0:0[0x1](und): Video: h264 (High), yuv420p, 1920x1080, 30 fps"), "只有视频流");
        Check.Equal(0, RecordTrimSession.ParseDurationMs("garbage"), "读不出时长返回 0");
        Check.Equal(0, RecordTrimSession.ParseDurationMs("Duration: N/A, start: 0"), "N/A 也返回 0");
    }

    /// <summary>
    /// 剪辑窗口的段模型：分割 / 选中删除 / 抓手裁两头 / 轨道映射，
    /// 以及导出时保留段与 <see cref="RecordTrim.KeepSegments"/> 的补集一致。
    /// </summary>
    private static void RecordTrimTimeline()
    {
        // ---- 打开 = 一整段；抓手改两头 ----
        var full = TrimTimeline.FromRange(10_000, 2_000, 8_000);
        Check.Equal(1, full.PieceCount, "打开时只有一段");
        Check.Equal(6_000, full.KeptMs, "保留时长 = 原片减去两头");
        Check.Equal(3_000, full.OutputMs(2.0), "成品时长按倍速换算");
        Check.Equal(1, full.KeptRanges.Count, "只剩一段保留");
        Check.Equal(2, full.DeletedRanges.Count, "两头各一段删除");
        Check.Equal(2_000, full.FirstPieceStart, "第一段的源起点");
        Check.Equal(8_000, full.LastPieceEnd, "最后一段的源终点");

        // 轨道 ↔ 原片映射
        Check.Equal(2_000, full.SourceAt(0), "轨道 0 = 第一段开头");
        Check.Equal(8_000, full.SourceAt(6_000), "轨道末尾 = 最后一段末尾");
        Check.Equal(0, full.TimelineOf(2_000), "源片头在轨道 0");
        Check.Equal(5_999, full.TimelineOf(7_999), "源位置换算到轨道");
        Check.Equal(-1, full.TimelineOf(1_000), "裁掉的片头不在轨道上");
        Check.Equal(-1, full.TimelineOf(8_000), "段尾（半开区间）不算在段里");

        // ---- 分割：在游标处切一刀 ----
        var cut = full.Split(3_000);
        Check.Equal(2, cut.PieceCount, "分割 → 两段");
        Check.Equal((2_000, 5_000), (cut.Pieces[0].StartMs, cut.Pieces[0].EndMs), "左段到游标为止");
        Check.Equal((5_000, 8_000), (cut.Pieces[1].StartMs, cut.Pieces[1].EndMs), "右段从游标开始");
        Check.Equal(3_000, cut.TimelineStartOf(1), "第二段紧接着第一段");
        Check.Equal(5_000, cut.SourceAt(3_000), "轨道 3 秒 = 源 5 秒");
        Check.Equal(3_000, cut.TimelineOf(5_000), "源 5 秒回到轨道 3 秒");
        Check.Equal(6_000, cut.KeptMs, "分割不改变总时长");
        Check.True(ReferenceEquals(cut.Split(0), cut), "游标在段开头不分割");
        Check.True(ReferenceEquals(cut.Split(cut.DurationMs), cut), "游标在段尾不分割");

        // ---- 点选一段删掉：后面的段接上来 ----
        var dropped = cut.RemoveAt(1);
        Check.Equal(1, dropped.PieceCount, "删掉右段只剩一段");
        Check.Equal(3_000, dropped.KeptMs, "保留时长少掉右段");
        Check.Equal(5_000, dropped.LastPieceEnd, "剩下的是前半段");
        Check.Equal(2, dropped.DeletedRanges.Count, "删除段 = 片头 + 后半段");
        Check.False(dropped.CanRemove(0), "只剩一段时不能删");
        Check.True(ReferenceEquals(dropped.RemoveAt(0), dropped), "删最后一段是空操作");
        Check.True(ReferenceEquals(dropped.RemoveAt(-1), dropped), "段号越界是空操作");

        // ---- 中间删一段：两段保留，补集与 KeepSegments 一致 ----
        var gap = full.Split(3_000).Split(5_000).RemoveAt(1);
        Check.Equal(2, gap.PieceCount, "掐掉中间 → 两段保留");
        Check.Equal(4_000, gap.KeptMs, "保留 = 头 3 秒 + 尾 1 秒");
        Check.Equal((5_000, 7_000), (gap.Pieces[0].EndMs, gap.Pieces[1].StartMs), "缝就是删掉的一段");
        Check.Equal(
            string.Join(",", RecordTrim.KeepSegments(10_000, gap.DeletedRanges)),
            string.Join(",", gap.KeptRanges),
            "保留段与 KeepSegments 的补集一致");
        Check.Equal(3_000, gap.TimelineStartOf(1), "第二段在轨道 3 秒处接上");

        // ---- 试看跨过缝：跳到下一段的开头 ----
        Check.Equal(7_000, gap.NextPieceStart(3_000), "第一段里往后找：下一段是 7 秒");
        Check.Equal(8_000, gap.NextPieceStart(7_500), "后面没有段了：返回最后一段末尾");
        Check.Equal(2_000, gap.NextPieceStart(0), "片头被裁掉也能找到第一段");
        Check.Equal(3_000, gap.TimelineOf(gap.NextPieceStart(3_000)), "跳过去落在轨道 3 秒");

        // ---- 抓手改两头 ----
        var trimmed = full.WithStart(1_000).WithEnd(9_000);
        Check.Equal((1_000, 9_000), (trimmed.FirstPieceStart, trimmed.LastPieceEnd), "两个抓手都跟手");
        Check.Equal(8_000, trimmed.KeptMs, "保留时长跟着变");
        Check.Equal(0, full.WithStart(-500).FirstPieceStart, "起点负数夹到 0");
        Check.Equal(10_000, full.WithEnd(99_999).LastPieceEnd, "终点不越过片长");
        Check.Equal(RecordTrim.MinDurationMs, full.WithStart(99_999).KeptMs, "起点推过头也至少留一帧");

        // ---- 空片 / 零长度 ----
        Check.Equal(0, TrimTimeline.FromRange(0, 0, 0).PieceCount, "零长度片没有段");
        Check.Equal(0, TrimTimeline.Empty.KeptMs, "空时间轴没有保留");
        Check.Equal(0, TrimTimeline.Empty.OutputMs(1.0), "空时间轴成品 0 秒");
        Check.Equal(RecordTrim.MinDurationMs, TrimTimeline.FromRange(10_000, 9_000, 1_000).KeptMs,
            "倒置区间由 Normalize 推开（至少留一帧）");

        // ---- 胶片缩略图：每帧一条快 seek，宽度按轨道 ----
        string args = string.Join(" ", RecordFilmstrip.FrameArgs("in.mp4", 1_500, "f.jpg"));
        Check.True(args.Contains("-ss 1.5"), "按秒定位");
        Check.True(args.IndexOf("-ss", StringComparison.Ordinal)
            < args.IndexOf("-i in.mp4", StringComparison.Ordinal), "seek 在 -i 之前（快 seek，不整片解码）");
        Check.True(args.Contains("-frames:v 1"), "只取一帧");
        Check.True(args.Contains("scale=112:-2"), "缩到轨道的宽度");
        Check.Equal(416, RecordFilmstrip.SampleMs(10_000, 12, 0), "第一格取 0.4 秒附近");
        Check.Equal(9_583, RecordFilmstrip.SampleMs(10_000, 12, 11), "最后一格取 9.58 秒附近");
    }

    /// <summary>
    /// P1：与 Snow Shot 对齐的新标注（直线 / 测距 / 测角 / 括号 / 气泡 / 放大镜 / 水印 / 矩形荧光 / 画笔滤镜）
    /// 的几何与命中。**不碰窗口、不碰位图**，纯数据断言。
    /// </summary>
}
