using System;
using System.Collections.Generic;
using System.Linq;

namespace LTools.Features.CapturePro;

/// <summary>轨道上的一段：源时间半开区间 <c>[StartMs, EndMs)</c>。段与段之间就是被删掉的部分。</summary>
internal readonly record struct TrimPiece(int StartMs, int EndMs)
{
    public int LengthMs => Math.Max(0, EndMs - StartMs);
}

/// <summary>
/// 剪辑窗口的唯一状态：一条轨道由若干段拼成，段按顺序首尾相接（删掉一段，后面的段整体前移）。
/// </summary>
/// <remarks>
/// <para>
/// 交互照剪映：<c>分割</c> 在游标处把一段切成两段、<c>点一段</c> 选中、<c>Delete</c> 删掉选中段
/// （后面的段接上来），<c>Ctrl+Z</c> 撤销。轨道时长 = 各段之和，和原片时长无关；
/// 段与原片之间的空隙就是删掉的内容，导出时作为 <see cref="DeletedRanges"/>（cuts）。
/// </para>
/// <para>
/// 不可变：每个操作返回新的时间轴，撤销栈直接存快照。全部是纯函数，
/// <c>--selftest</c> 直接断言切段 / 删段 / 两头裁切 / 映射与原片补集。
/// </para>
/// </remarks>
internal sealed class TrimTimeline
{
    private TrimTimeline(int sourceMs, List<TrimPiece> pieces)
    {
        SourceMs = sourceMs;
        Pieces = pieces;
        DurationMs = pieces.Sum(piece => piece.LengthMs);
    }

    /// <summary>原片时长（毫秒）。</summary>
    public int SourceMs { get; }

    /// <summary>轨道上的段：按顺序、首尾相接。</summary>
    public IReadOnlyList<TrimPiece> Pieces { get; }

    /// <summary>轨道时长 = 各段之和（删段会变短）。</summary>
    public int DurationMs { get; }

    /// <summary>空时间轴（片长还没探出来时用）。</summary>
    public static TrimTimeline Empty { get; } = new(0, new List<TrimPiece>());

    /// <summary>整条轨道就是原片的一段 <c>[start, end)</c>（打开窗口、拖两头抓手）。</summary>
    public static TrimTimeline FromRange(int sourceMs, int startMs, int endMs)
    {
        int source = Math.Max(0, sourceMs);
        if (source == 0) return Empty;

        TrimRange range = RecordTrim.Normalize(startMs, endMs, 1.0, source);
        return new TrimTimeline(source, new List<TrimPiece> { new(range.StartMs, range.EndMs) });
    }

    public int PieceCount => Pieces.Count;

    /// <summary>保留的源时长（= 轨道时长）。</summary>
    public int KeptMs => DurationMs;

    /// <summary>第一段在原片里的起点（裁过片头就不是 0）。</summary>
    public int FirstPieceStart => Pieces.Count > 0 ? Pieces[0].StartMs : 0;

    /// <summary>最后一段在原片里的终点（裁过片尾就不是片长）。</summary>
    public int LastPieceEnd => Pieces.Count > 0 ? Pieces[^1].EndMs : 0;

    /// <summary>成品时长（保留段按倍速换算）。</summary>
    public int OutputMs(double speed) => (int)Math.Round(DurationMs / Math.Max(0.05, speed));

    /// <summary>各段在原片里的区间（导出时只剩一段就走普通裁剪）。</summary>
    public IReadOnlyList<(int StartMs, int EndMs)> KeptRanges =>
        Pieces.Select(piece => (piece.StartMs, piece.EndMs)).ToList();

    /// <summary>原片里被删掉的区间（补集，按起点升序）；导出 <c>VideoJob.Cuts</c> 直接用它。</summary>
    public IReadOnlyList<(int StartMs, int EndMs)> DeletedRanges
    {
        get
        {
            var ranges = new List<(int StartMs, int EndMs)>();
            int cursor = 0;

            foreach (var piece in Pieces)
            {
                if (piece.StartMs > cursor) ranges.Add((cursor, piece.StartMs));
                cursor = Math.Max(cursor, piece.EndMs);
            }

            if (cursor < SourceMs) ranges.Add((cursor, SourceMs));
            return ranges;
        }
    }

    /// <summary>轨道位置落在第几段；片尾算最后一段，空轨道返回 -1。</summary>
    public int PieceIndexAt(int timelineMs)
    {
        if (Pieces.Count == 0) return -1;
        if (timelineMs < 0) return 0;

        int offset = 0;
        for (int i = 0; i < Pieces.Count; i++)
        {
            int end = offset + Pieces[i].LengthMs;
            if (timelineMs < end) return i;
            offset = end;
        }

        return Pieces.Count - 1;
    }

    /// <summary>第 <paramref name="pieceIndex"/> 段在轨道上的起点。</summary>
    public int TimelineStartOf(int pieceIndex)
    {
        int offset = 0;
        for (int i = 0; i < pieceIndex && i < Pieces.Count; i++) offset += Pieces[i].LengthMs;
        return offset;
    }

    /// <summary>轨道位置 → 原片位置（游标 / 试看定位）。</summary>
    public int SourceAt(int timelineMs)
    {
        if (Pieces.Count == 0) return 0;

        int t = Math.Clamp(timelineMs, 0, DurationMs);
        int offset = 0;
        foreach (var piece in Pieces)
        {
            int end = offset + piece.LengthMs;
            if (t < end) return piece.StartMs + (t - offset);
            offset = end;
        }

        return Pieces[^1].EndMs;
    }

    /// <summary>原片位置 → 轨道位置；落在被删掉的部分返回 -1。</summary>
    public int TimelineOf(int sourceMs)
    {
        int offset = 0;
        foreach (var piece in Pieces)
        {
            if (sourceMs >= piece.StartMs && sourceMs < piece.EndMs)
                return offset + (sourceMs - piece.StartMs);

            offset += piece.LengthMs;
        }

        return -1;
    }

    /// <summary>在游标处把一段切成两段（游标正好在段边界就不动）。</summary>
    public TrimTimeline Split(int timelineMs)
    {
        if (Pieces.Count == 0) return this;

        int t = Math.Clamp(timelineMs, 0, DurationMs);
        int index = PieceIndexAt(t);
        if (index < 0) return this;

        TrimPiece piece = Pieces[index];
        int offset = t - TimelineStartOf(index);
        if (offset <= 0 || offset >= piece.LengthMs) return this;

        var pieces = Pieces.ToList();
        pieces[index] = piece with { EndMs = piece.StartMs + offset };
        pieces.Insert(index + 1, new TrimPiece(piece.StartMs + offset, piece.EndMs));
        return new TrimTimeline(SourceMs, pieces);
    }

    /// <summary>删掉一整段（后面的段整体前移）。只剩一段时拒绝。</summary>
    public TrimTimeline RemoveAt(int pieceIndex)
    {
        if (!CanRemove(pieceIndex)) return this;

        var pieces = Pieces.ToList();
        pieces.RemoveAt(pieceIndex);
        return new TrimTimeline(SourceMs, pieces);
    }

    /// <summary>能不能删这一段：只剩一段时不能把整条删光。</summary>
    public bool CanRemove(int pieceIndex) =>
        pieceIndex >= 0 && pieceIndex < Pieces.Count && Pieces.Count > 1;

    /// <summary>拖左手抓：只改第一段的源头（轨道起点永远是 0）。</summary>
    public TrimTimeline WithStart(int sourceMs)
    {
        if (Pieces.Count == 0) return this;

        TrimPiece first = Pieces[0];
        int start = Math.Clamp(sourceMs, 0, Math.Max(0, first.EndMs - RecordTrim.MinDurationMs));

        var pieces = Pieces.ToList();
        pieces[0] = first with { StartMs = start };
        return new TrimTimeline(SourceMs, pieces);
    }

    /// <summary>拖右手抓：只改最后一段的尾。</summary>
    public TrimTimeline WithEnd(int sourceMs)
    {
        if (Pieces.Count == 0) return this;

        TrimPiece last = Pieces[^1];
        int end = Math.Clamp(sourceMs,
            Math.Min(SourceMs, last.StartMs + RecordTrim.MinDurationMs), SourceMs);

        var pieces = Pieces.ToList();
        pieces[^1] = last with { EndMs = end };
        return new TrimTimeline(SourceMs, pieces);
    }

    /// <summary>
    /// 从原片某点往后，下一段的起点（试看跨过被删掉的部分时跳到它）；
    /// 后面没有段了就返回最后一段的终点（调用方据此回到开头）。
    /// </summary>
    public int NextPieceStart(int sourceMs)
    {
        foreach (var piece in Pieces)
        {
            if (piece.StartMs > sourceMs) return piece.StartMs;
        }

        return Pieces.Count > 0 ? Pieces[^1].EndMs : 0;
    }
}
