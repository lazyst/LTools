using System;
using System.Collections.Generic;
using System.Linq;

namespace LTools.Features.CapturePro;

/// <summary>剪辑时间轴上的一段：源时间半开区间 <c>[StartMs, EndMs)</c> + 这一段留不留。</summary>
internal readonly record struct TrimSegment(int StartMs, int EndMs, bool Keep)
{
    public int LengthMs => Math.Max(0, EndMs - StartMs);
}

/// <summary>
/// 剪辑窗口的唯一状态：一条连续的段序列，覆盖 <c>[0, DurationMs)</c>，每段是「保留 / 删除」。
/// </summary>
/// <remarks>
/// <para>
/// 抓手改两头、<c>切一刀</c> 插边界、<c>Delete</c> 翻转播放头所在段、点红段上的 ✕ 还原，
/// 全部落在这一个列表上；导出时 <see cref="KeptRanges"/> 就是成品，<see cref="DeletedRanges"/>
/// 就是 <see cref="VideoJob.Cuts"/>。不再有「抓手 + 标红」两套互相夺选区的语义。
/// </para>
/// <para>
/// 不可变：每个操作返回新的时间轴，窗口的撤销栈直接存快照。全部是纯函数，
/// <c>--selftest</c> 直接断言切 / 删 / 还原 / 平移 / 补集与 <see cref="RecordTrim.KeepSegments"/> 一致。
/// </para>
/// </remarks>
internal sealed class TrimTimeline
{
    private TrimTimeline(int durationMs, List<TrimSegment> segments)
    {
        DurationMs = durationMs;
        Segments = segments;
    }

    public int DurationMs { get; }

    /// <summary>按起点升序、首尾相接、至少留一段保留（时长为 0 的片没有段）。</summary>
    public IReadOnlyList<TrimSegment> Segments { get; }

    /// <summary>空时间轴（片长还没探出来时用）。</summary>
    public static TrimTimeline Empty { get; } = new(0, new List<TrimSegment>());

    /// <summary>抓手定出来的区间：两头删掉、中间保留。</summary>
    public static TrimTimeline FromRange(int durationMs, int startMs, int endMs)
    {
        int duration = Math.Max(0, durationMs);
        if (duration == 0) return Empty;

        TrimRange range = RecordTrim.Normalize(startMs, endMs, 1.0, duration);

        var raw = new List<TrimSegment>();
        if (range.StartMs > 0) raw.Add(new TrimSegment(0, range.StartMs, false));
        raw.Add(new TrimSegment(range.StartMs, range.EndMs, true));
        if (range.EndMs < duration) raw.Add(new TrimSegment(range.EndMs, duration, false));

        return Build(duration, raw);
    }

    /// <summary>只给「保留的几段」，其余都是删除（平移选区、从保留段重建时用）。</summary>
    public static TrimTimeline FromKept(int durationMs, IEnumerable<(int StartMs, int EndMs)> kept) =>
        Build(Math.Max(0, durationMs), kept.Select(r => new TrimSegment(r.StartMs, r.EndMs, true)).ToList());

    public (int StartMs, int EndMs) Selection =>
        Segments.Count == 0 ? (0, 0) : (FirstKeptStart, LastKeptEnd);

    public int FirstKeptStart
    {
        get
        {
            foreach (var segment in Segments)
                if (segment.Keep) return segment.StartMs;
            return 0;
        }
    }

    public int LastKeptEnd
    {
        get
        {
            for (int i = Segments.Count - 1; i >= 0; i--)
                if (Segments[i].Keep) return Segments[i].EndMs;
            return 0;
        }
    }

    public IReadOnlyList<(int StartMs, int EndMs)> KeptRanges =>
        Segments.Where(s => s.Keep).Select(s => (s.StartMs, s.EndMs)).ToList();

    public IReadOnlyList<(int StartMs, int EndMs)> DeletedRanges =>
        Segments.Where(s => !s.Keep).Select(s => (s.StartMs, s.EndMs)).ToList();

    public int KeptMs => Segments.Where(s => s.Keep).Sum(s => s.LengthMs);


    /// <summary>成品时长（保留段按倍速换算）。</summary>
    public int OutputMs(double speed) => (int)Math.Round(KeptMs / Math.Max(0.05, speed));

    /// <summary>播放头落在第几段；<paramref name="ms"/> 到了片尾算最后一段。</summary>
    public int IndexAt(int ms)
    {
        if (Segments.Count == 0) return -1;
        if (ms <= 0) return 0;

        for (int i = 0; i < Segments.Count; i++)
        {
            if (ms < Segments[i].EndMs) return i;
        }

        return Segments.Count - 1;
    }

    /// <summary>播放头所在的那一段（空时间轴返回 null）。</summary>
    public TrimSegment? SegmentAt(int ms)
    {
        int index = IndexAt(ms);
        return index < 0 ? null : Segments[index];
    }

    /// <summary>
    /// 删掉一段：把 <c>[start, end)</c> 从保留内容里切走（跨过已删除的部分也没关系）。
    /// 会把整条删光就拒绝，返回原时间轴。
    /// </summary>
    public TrimTimeline RemoveRange(int startMs, int endMs)
    {
        if (!CanRemoveRange(startMs, endMs)) return this;

        int from = Math.Clamp(Math.Min(startMs, endMs), 0, DurationMs);
        int to = Math.Clamp(Math.Max(startMs, endMs), 0, DurationMs);

        var kept = new List<(int StartMs, int EndMs)>();
        foreach (var range in KeptRanges)
        {
            if (range.EndMs <= from || range.StartMs >= to)
            {
                kept.Add(range);
                continue;
            }

            if (range.StartMs < from) kept.Add((range.StartMs, from));
            if (range.EndMs > to) kept.Add((to, range.EndMs));
        }

        return FromKept(DurationMs, kept);
    }

    /// <summary>能不能删这一段：至少一帧，且删完还得留下点内容。</summary>
    public bool CanRemoveRange(int startMs, int endMs)
    {
        int from = Math.Clamp(Math.Min(startMs, endMs), 0, DurationMs);
        int to = Math.Clamp(Math.Max(startMs, endMs), 0, DurationMs);
        if (to - from < RecordTrim.MinDurationMs) return false;

        int kept = 0;
        foreach (var range in KeptRanges)
        {
            if (range.EndMs <= from || range.StartMs >= to)
            {
                kept += range.EndMs - range.StartMs;
                continue;
            }

            if (range.StartMs < from) kept += from - range.StartMs;
            if (range.EndMs > to) kept += range.EndMs - to;
        }

        return kept >= RecordTrim.MinDurationMs;
    }

    /// <summary>
    /// 翻转播放头所在段（保留 ↔ 删除）。会删光就拒绝，返回原时间轴。
    /// </summary>
    public TrimTimeline Toggle(int atMs)
    {
        int index = IndexAt(atMs);
        if (index < 0) return this;

        TrimSegment segment = Segments[index];
        if (segment.Keep && KeptRanges.Count == 1) return this;

        var list = Segments.ToList();
        list[index] = segment with { Keep = !segment.Keep };

        // 翻转后与同标志的邻居并起来：删掉中间一段会并进相邻的删除段，
        // 还原一段也会重新接回保留段（那条切出来的边界就没意义了）。
        list = MergeAdjacent(list);
        return new TrimTimeline(DurationMs, list);
    }


    /// <summary>拖左手抓：只改第一段保留的起点（中间切出来的段不动）。</summary>
    public TrimTimeline WithStart(int ms)
    {
        var kept = KeptRanges;
        if (kept.Count == 0) return this;

        int end = kept[0].EndMs;
        int start = Math.Clamp(ms, 0, Math.Max(0, end - RecordTrim.MinDurationMs));

        var ranges = kept.ToList();
        ranges[0] = (start, end);
        return FromKept(DurationMs, ranges);
    }

    /// <summary>拖右手抓：只改最后一段保留的终点。</summary>
    public TrimTimeline WithEnd(int ms)
    {
        var kept = KeptRanges;
        if (kept.Count == 0) return this;

        int start = kept[^1].StartMs;
        int end = Math.Clamp(ms, Math.Min(DurationMs, start + RecordTrim.MinDurationMs), DurationMs);

        var ranges = kept.ToList();
        ranges[^1] = (start, end);
        return FromKept(DurationMs, ranges);
    }


    /// <summary>
    /// 试看时跳过删除段：落在删除段里就跳到它的末尾；落在保留段里原样返回；
    /// 到了片尾返回 <see cref="LastKeptEnd"/>（调用方据此回到开头）。
    /// </summary>
    public int NextKept(int ms)
    {
        int last = LastKeptEnd;
        if (ms >= last) return last;

        foreach (var segment in Segments)
        {
            if (ms < segment.StartMs) return Math.Min(segment.StartMs, last);
            if (ms < segment.EndMs) return segment.Keep ? ms : Math.Min(segment.EndMs, last);
        }

        return last;
    }


    /// <summary>按段序列重建：夹到片内、补空隙（空隙算删除）、丢掉空段、并同标志邻居。</summary>
    private static TrimTimeline Build(int durationMs, List<TrimSegment> raw)
    {
        int duration = Math.Max(0, durationMs);
        if (duration == 0) return Empty;

        var clamped = new List<TrimSegment>(raw.Count);
        foreach (var segment in raw)
        {
            int start = Math.Clamp(Math.Min(segment.StartMs, segment.EndMs), 0, duration);
            int end = Math.Clamp(Math.Max(segment.StartMs, segment.EndMs), 0, duration);
            if (end > start) clamped.Add(new TrimSegment(start, end, segment.Keep));
        }

        clamped.Sort((a, b) => a.StartMs.CompareTo(b.StartMs));

        var list = new List<TrimSegment>(clamped.Count + 2);
        int cursor = 0;
        foreach (var segment in clamped)
        {
            if (segment.EndMs <= cursor) continue;
            int start = Math.Max(segment.StartMs, cursor);
            if (start > cursor) list.Add(new TrimSegment(cursor, start, false));
            list.Add(new TrimSegment(start, segment.EndMs, segment.Keep));
            cursor = segment.EndMs;
        }

        if (cursor < duration) list.Add(new TrimSegment(cursor, duration, false));

        list = MergeAdjacent(list);

        // 兜底：整条都被删光时按全片保留（调用方本来就会拦，这里只保证不变式）
        if (!list.Any(s => s.Keep))
            list = new List<TrimSegment> { new(0, duration, true) };

        return new TrimTimeline(duration, list);
    }

    private static List<TrimSegment> MergeAdjacent(List<TrimSegment> list)
    {
        var merged = new List<TrimSegment>(list.Count);
        foreach (var segment in list)
        {
            if (segment.LengthMs == 0) continue;

            if (merged.Count > 0 && merged[^1].Keep == segment.Keep && merged[^1].EndMs == segment.StartMs)
                merged[^1] = merged[^1] with { EndMs = segment.EndMs };
            else
                merged.Add(segment);
        }

        return merged;
    }
}
