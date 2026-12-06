using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

namespace LTools.Core.Running;

/// <summary>
/// 运行句柄的登记处：还在跑的（含排队）+ 最近结束的少量结果。
/// </summary>
/// <remarks>
/// <para>
/// 只做「按 runId 找得到 / 拿得到结果摘要」，不负责线程与准入（那些在
/// <c>RunCoordinator</c> / <c>RunningActions</c>）。两处不要互相替代。
/// </para>
/// <para>
/// 最近结果用有界 LRU（256 条 / 10 分钟），访问时顺手修剪，**不起后台清理线程**。
/// 被 <c>run.wait</c> 钉住（<see cref="RunHandle.IsPinned"/>）的不淘汰。
/// </para>
/// </remarks>
public static class RunRegistry
{
    private const int MaxRecent = 256;
    private static readonly TimeSpan RecentTtl = TimeSpan.FromMinutes(10);

    private static readonly ConcurrentDictionary<string, RunHandle> Active = new(StringComparer.Ordinal);
    private static readonly object RecentGate = new();
    private static readonly List<RunHandle> Recent = new();

    /// <summary>还在跑（含排队）的句柄数；清运行期截图、判断运行族是否空闲时看它。</summary>
    public static int ActiveCount => Active.Count;

    public static bool HasActive => !Active.IsEmpty;

    internal static void Register(RunHandle handle)
    {
        if (string.IsNullOrEmpty(handle.RunId)) return;
        Active[handle.RunId] = handle;
    }

    internal static void MarkFinished(RunHandle handle)
    {
        Active.TryRemove(handle.RunId, out _);

        lock (RecentGate)
        {
            Recent.RemoveAll(x => string.Equals(x.RunId, handle.RunId, StringComparison.Ordinal));
            Recent.Insert(0, handle);
            TrimLocked();
        }
    }

    public static bool TryGet(string? runId, out RunHandle? handle)
    {
        handle = null;
        if (string.IsNullOrEmpty(runId)) return false;

        if (Active.TryGetValue(runId, out handle)) return true;

        lock (RecentGate)
        {
            TrimLocked();
            handle = Recent.FirstOrDefault(x => string.Equals(x.RunId, runId, StringComparison.Ordinal));
            return handle != null;
        }
    }

    public static IReadOnlyList<RunHandle> SnapshotActive() =>
        Active.Values.OrderBy(x => x.StartedTick).ToArray();

    public static IReadOnlyList<RunHandle> SnapshotRecent()
    {
        lock (RecentGate)
        {
            TrimLocked();
            return Recent.ToArray();
        }
    }

    private static void TrimLocked()
    {
        long cutoff = Environment.TickCount64 - (long)RecentTtl.TotalMilliseconds;

        for (int i = Recent.Count - 1; i >= 0; i--)
        {
            RunHandle handle = Recent[i];
            bool expired = handle.FinishedTick != 0 && handle.FinishedTick < cutoff;
            bool overLimit = i >= MaxRecent;
            if ((expired || overLimit) && !handle.IsPinned) Recent.RemoveAt(i);
        }

        // 超出上限的再从尾部削（同样跳过被钉住的）。
        while (Recent.Count > MaxRecent)
        {
            int last = Recent.FindLastIndex(x => !x.IsPinned);
            if (last < 0) break;
            Recent.RemoveAt(last);
        }
    }
}
