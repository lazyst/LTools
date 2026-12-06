using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using LTools.Core.Running;

namespace LTools.Features.Running;

/// <summary>
/// 常驻运行的注册表：与 <see cref="RunningActions"/> 分开，普通运行的准入、指示器、钩子、
/// 自动触发、宏录制都只数普通运行，常驻不会把它们长期挡住。
/// </summary>
/// <remarks>
/// <para>
/// 同一个动作只允许一份常驻（按 <see cref="ActionRunSession.ActionId"/> 去重）：用户按第二次时
/// 直接拒绝并提示，而不是像普通运行那样开 #2 / #3。
/// </para>
/// <para>
/// 常驻停止键 / 「全部停止」会停常驻；也可以在运行列表里按 <see cref="RunCoordinator.CancelRun"/> 单独停。
/// </para>
/// </remarks>
internal static class ResidentActions
{
    private static readonly ConcurrentDictionary<string, ActionRunSession> Sessions =
        new(StringComparer.Ordinal);

    private static readonly ConcurrentDictionary<string, int> Copies =
        new(StringComparer.Ordinal);

    /// <summary>常驻运行数（只算常驻）。</summary>
    public static int Count => Sessions.Count;

    /// <summary>是否有常驻在跑（停止热键 / 托盘提示用）。</summary>
    public static bool IsAny => !Sessions.IsEmpty;

    /// <summary>这个动作是否已经有一份常驻在跑。</summary>
    public static bool IsRunning(string actionId) =>
        !string.IsNullOrEmpty(actionId) && Copies.ContainsKey(actionId);

    /// <summary>常驻运行表变了（加入 / 摘掉）：推送运行状态给宿主用。</summary>
    public static event Action? Changed;

    /// <summary>登记一份常驻；<c>false</c> = 同一个 runId 已在册。</summary>
    public static bool TryAdd(ActionRunSession session)
    {
        if (!Sessions.TryAdd(session.RunId, session)) return false;
        if (!string.IsNullOrEmpty(session.ActionId))
            Copies.AddOrUpdate(session.ActionId, 1, static (_, n) => n + 1);
        RaiseChanged();
        return true;
    }

    /// <summary>摘掉一份常驻（无论停止 / 失败 / 正常结束）。</summary>
    public static void Remove(ActionRunSession session)
    {
        if (!Sessions.TryRemove(session.RunId, out _)) return;

        if (!string.IsNullOrEmpty(session.ActionId))
        {
            int left = Copies.AddOrUpdate(session.ActionId, 0, static (_, n) => n - 1);
            if (left <= 0) Copies.TryRemove(session.ActionId, out _);
        }
        RaiseChanged();
    }

    private static void RaiseChanged()
    {
        // 事件处理器在运行线程上跑：谁抛异常都不能影响运行本身。
        try { Changed?.Invoke(); } catch { /* 忽略 */ }
    }

    /// <summary>常驻快照（按开始时间排序）。</summary>
    public static IReadOnlyList<ActionRunSession> Snapshot() =>
        Sessions.Values.OrderBy(x => x.StartedTick).ToArray();

    public static bool TryGet(string? runId, out ActionRunSession? session)
    {
        session = null;
        return !string.IsNullOrEmpty(runId) && Sessions.TryGetValue(runId, out session);
    }

    /// <summary>停一份常驻（运行列表每行的「停止」）。</summary>
    public static bool Cancel(string runId) => Cancel(runId, RunStopReason.user);

    public static bool Cancel(string runId, RunStopReason reason)
    {
        if (string.IsNullOrEmpty(runId) || !Sessions.TryGetValue(runId, out ActionRunSession? session))
            return false;

        session.MarkStop(reason);
        try { session.Cts.Cancel(); } catch { /* 已释放 */ }
        return true;
    }

    /// <summary>停全部常驻（「全部停止」/ 退出）。返回请求停掉的条数。</summary>
    public static int CancelAll() => CancelAll(RunStopReason.user);

    public static int CancelAll(RunStopReason reason)
    {
        int cancelled = 0;
        foreach (ActionRunSession session in Sessions.Values)
        {
            session.MarkStop(reason);
            try { session.Cts.Cancel(); } catch { /* 已释放 */ }
            cancelled++;
        }

        return cancelled;
    }
}
