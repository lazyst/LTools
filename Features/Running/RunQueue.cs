using System;
using System.Collections.Generic;
using System.Linq;
using LTools.Core.Running;

namespace LTools.Features.Running;

/// <summary>
/// 一条排队中的运行：执行快照 + 已经分配好的句柄。
/// </summary>
/// <remarks>
/// **不是只存 Id**：排队期间动作体可以重读，但变量、父运行、通知标记、资源根必须原样带过去；
/// <c>RunId</c> 在提交时就定了，出队时不能另生成一个（否则接口 / <c>run.wait</c> 拿到的是空号）。
/// </remarks>
internal sealed record RunRequest(RunJob Job, RunHandle Handle)
{
    public string ActionId => Job.ActionId;

    public string DisplayName => Job.Name;

    public bool NeedsAsk => Job.NeedsAsk;
}

/// <summary>
/// 运行队列：先进先出、同名只留一条、有上限。纯数据（锁内操作，不碰线程 / 窗口）。
/// </summary>
internal static class RunQueue
{
    private static readonly object Gate = new();
    private static readonly List<RunRequest> Items = new();

    public static int Count
    {
        get { lock (Gate) return Items.Count; }
    }

    /// <summary>队列里是否已有这个动作（准入用它去重）。</summary>
    public static bool Contains(string actionId)
    {
        if (string.IsNullOrEmpty(actionId)) return false;
        lock (Gate) return Items.Any(x => string.Equals(x.ActionId, actionId, StringComparison.Ordinal));
    }

    /// <summary>入队；已有同名时不重复加，返回 false。</summary>
    public static bool TryEnqueue(RunRequest request)
    {
        lock (Gate)
        {
            if (Items.Any(x => string.Equals(x.ActionId, request.ActionId, StringComparison.Ordinal)))
                return false;
            Items.Add(request);
            return true;
        }
    }

    /// <summary>取队首（不删）。</summary>
    public static RunRequest? Peek()
    {
        lock (Gate) return Items.Count == 0 ? null : Items[0];
    }

    /// <summary>取出队首。</summary>
    public static RunRequest? TryDequeue()
    {
        lock (Gate)
        {
            if (Items.Count == 0) return null;
            RunRequest request = Items[0];
            Items.RemoveAt(0);
            return request;
        }
    }

    /// <summary>清空（停止热键 / 退出 / 切回不支持排队的档）。返回被撤掉的项，调用方负责完成句柄。</summary>
    public static IReadOnlyList<RunRequest> Clear()
    {
        lock (Gate)
        {
            RunRequest[] removed = Items.ToArray();
            Items.Clear();
            return removed;
        }
    }

    /// <summary>只读快照（给指示器 / 运行列表 / 自测用）。</summary>
    public static IReadOnlyList<RunRequest> Snapshot()
    {
        lock (Gate) return Items.ToArray();
    }

    /// <summary>撤掉指定 runId 的排队项（接口 <c>/api/runs/{id}/stop</c>、<c>run.stop</c> 用）。</summary>
    public static RunRequest? RemoveRun(string runId)
    {
        if (string.IsNullOrEmpty(runId)) return null;
        lock (Gate)
        {
            int index = Items.FindIndex(x => string.Equals(x.Handle.RunId, runId, StringComparison.Ordinal));
            if (index < 0) return null;
            RunRequest request = Items[index];
            Items.RemoveAt(index);
            return request;
        }
    }

    /// <summary>撤掉某个动作还在排队的运行（面板「停止运行」用）。</summary>
    public static IReadOnlyList<RunRequest> RemoveAction(string actionId)
    {
        if (string.IsNullOrEmpty(actionId)) return Array.Empty<RunRequest>();
        lock (Gate)
        {
            RunRequest[] removed = Items
                .Where(x => string.Equals(x.ActionId, actionId, StringComparison.Ordinal))
                .ToArray();
            if (removed.Length > 0) Items.RemoveAll(x => string.Equals(x.ActionId, actionId, StringComparison.Ordinal));
            return removed;
        }
    }

    /// <summary>撤掉某个父运行拉起的排队子项（v1 子运行不排队，保留给后续扩展）。</summary>
    public static IReadOnlyList<RunRequest> RemoveParent(string parentRunId)
    {
        if (string.IsNullOrEmpty(parentRunId)) return Array.Empty<RunRequest>();
        lock (Gate)
        {
            RunRequest[] removed = Items
                .Where(x => string.Equals(x.Job.ParentRunId, parentRunId, StringComparison.Ordinal))
                .ToArray();
            if (removed.Length > 0)
                Items.RemoveAll(x => string.Equals(x.Job.ParentRunId, parentRunId, StringComparison.Ordinal));
            return removed;
        }
    }
}
