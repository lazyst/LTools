using LTools.Core.Running;

namespace LTools.Core.Actions;

/// <summary>
/// 一次运行发起、等待收尾汇合的异步步骤组。挂在 <see cref="ActionRunState"/> 上，不设静态状态。
/// </summary>
internal sealed class PendingAsyncGroup
{
    public required RunHandle Handle { get; init; }

    /// <summary>异步组步骤自己的路径与位置标签（失败定位用）。</summary>
    public required string StepPath { get; init; }

    public required string StepLabel { get; init; }

    /// <summary>组名（title 为空时是「步骤组」）。</summary>
    public required string GroupName { get; init; }

    /// <summary>取消这个子运行及其后代；由运行器提供，避免引擎直接依赖调度实现。</summary>
    public required Action<RunStopReason> Cancel { get; init; }

    public bool IsFinished => Handle.IsFinished;

    public bool Failed => IsFinished && Handle.Status != RunStatus.done;
}
