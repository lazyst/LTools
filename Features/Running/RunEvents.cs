using System;
using LTools.Core;
using LTools.Core.Running;

namespace LTools.Features.Running;

/// <summary>运行状态的一份快照（事件 / 接口 / SSE 共用）。</summary>
internal sealed record RunSnapshot(
    string RunId,
    string ActionId,
    string Label,
    string? ParentRunId,
    RunStatus Status,
    RunStopReason StopReason,
    RunSource Source,
    bool Resident,
    long StartedTick,
    long FinishedTick,
    bool Completed,
    bool Stopped,
    string? Error,
    int Steps,
    long ElapsedMs)
{
    public static RunSnapshot From(RunHandle handle) => new(
        handle.RunId,
        handle.ActionId,
        handle.Label,
        handle.ParentRunId,
        handle.Status,
        handle.StopReason,
        handle.Source,
        handle.Resident,
        handle.StartedTick,
        handle.FinishedTick,
        handle.Completed,
        handle.Stopped,
        handle.Error,
        handle.Steps,
        handle.ElapsedMs);

    public bool IsFinished =>
        Status is RunStatus.done or RunStatus.stopped or RunStatus.failed or RunStatus.cancelled;
}

/// <summary>
/// 运行状态变化：排队 / 开跑 / 结束都发一条，订阅者自己按 <see cref="RunSnapshot.Status"/> 过滤。
/// </summary>
/// <remarks>
/// 在运行线程的收尾路径上同步触发，**处理器必须轻**：不写盘、不弹窗、不同步启动新运行
/// （值守用定时器排重启）。每个订阅者单独 try/catch，谁崩了都不影响运行本身。
/// </remarks>
internal static class RunEvents
{
    public static event Action<RunSnapshot>? Changed;

    internal static void Raise(RunHandle handle)
    {
        RunSnapshot snapshot = RunSnapshot.From(handle);
        Action<RunSnapshot>? handlers = Changed;
        if (handlers == null) return;

        foreach (Action<RunSnapshot> handler in handlers.GetInvocationList())
        {
            try { ((Action<RunSnapshot>)handler)(snapshot); }
            catch { /* 订阅者的错不能影响运行 */ }
        }
    }
}
