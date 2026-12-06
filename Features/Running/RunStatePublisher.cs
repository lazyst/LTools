using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using LTools.Core;
using LTools.Core.Link;

namespace LTools.Features.Running;

/// <summary>
/// 把「哪些动作正在跑、各有几份」推给宿主：面板磁贴右上角的绿色运行角标靠这份状态。
/// </summary>
/// <remarks>
/// <para>
/// 运行表在执行器里，面板在宿主里，所以只能过链路。加入 / 摘掉运行都会触发
/// <see cref="RunningActions.Changed"/> / <see cref="ResidentActions.Changed"/>；
/// 连续变化（一次停掉一串）用 60ms 定时器合并成一次推送。
/// </para>
/// <para>
/// 宿主重连时另有一份兜底：<c>panel.snapshot</c> 也带当前运行表，晚启动 / 断线重连都能立刻恢复角标。
/// 推送失败只记日志——角标不是运行的关键路径，绝不能让异常影响动作本身。
/// </para>
/// </remarks>
internal static class RunStatePublisher
{
    private static readonly object Gate = new();
    private static Timer? _timer;
    private static bool _started;

    /// <summary>挂上运行表事件（幂等）。启动时在 <see cref="LinkWorker.Start"/> 之后调用。</summary>
    public static void Start()
    {
        lock (Gate)
        {
            if (_started) return;
            _started = true;
            RunningActions.Changed += Schedule;
            ResidentActions.Changed += Schedule;
        }

        Publish();
    }

    /// <summary>当前运行表：普通 + 常驻按动作 Id 合并份数，按 Id 排序（自测也直接调它）。</summary>
    internal static IReadOnlyList<RunTileState> BuildSnapshot()
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        Merge(RunningActions.SnapshotTopLevel());
        Merge(ResidentActions.Snapshot());

        return counts
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => new RunTileState(pair.Key, pair.Value))
            .ToArray();

        void Merge(IReadOnlyList<ActionRunSession> sessions)
        {
            foreach (ActionRunSession session in sessions)
            {
                if (string.IsNullOrEmpty(session.ActionId)) continue;
                counts[session.ActionId] = counts.TryGetValue(session.ActionId, out int n) ? n + 1 : 1;
            }
        }
    }

    private static void Schedule()
    {
        lock (Gate)
        {
            if (!_started) return;
            _timer ??= new Timer(_ => Publish(), null, Timeout.Infinite, Timeout.Infinite);
            _timer.Change(60, Timeout.Infinite);
        }
    }

    private static void Publish()
    {
        try
        {
            var runs = BuildSnapshot().ToList();
            _ = LinkWorker.NotifyAsync(LinkMethods.EventRunState, new RunStateEvent(runs));
        }
        catch (Exception ex)
        {
            AppLog.Warn("RunState", "推送运行状态失败：" + ex.Message);
        }
    }
}
