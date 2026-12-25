using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Running;
using LTools.Features.Running;

namespace LTools.Features.Units;

/// <summary>一次异步步骤组的失败信息（由子运行句柄整理，交给父运行收口）。</summary>
internal sealed record AsyncGroupFailure(
    string StepPath,
    string StepLabel,
    string GroupName,
    string Message,
    Exception Exception,
    ActionErrorKind Kind);

/// <summary>
/// 异步步骤组：把 <c>flow.group</c> 的组体复制成一个 <see cref="RunSource.Child"/> 子运行，提交后立即返回；
/// 父运行在步骤边界检查失败、收尾时汇合。复用并行分支的构造、轨迹、预算与运行器限制。
/// </summary>
internal static class AsyncGroupRuns
{
    /// <summary>启动异步组并登记到当前运行；调用后本步立即返回。</summary>
    public static void Launch(StepContext ctx, string groupName)
    {
        ActionRunOptions options = ctx.State.Options;
        if (options.IsTrial)
            throw ActionErrors.Precondition("试运行里不能开异步步骤组（子运行会等父运行的独占输入闸）");

        if (ctx.Step.Body.Count == 0) return;

        Step? bad = ControlSignalRules.Find(ctx.Step.Body);
        if (bad != null)
        {
            throw ActionErrors.Precondition(ControlSignalRules.Report(
                $"异步步骤组「{groupName}」", bad.Unit, "子组是独立运行，不会作用到外层的跳出 / 继续 / 返回 / 停止"));
        }

        var ancestors = new List<string>(options.AncestorActionIds) { options.ActionId };
        var ancestorRuns = new List<string>(options.AncestorRunIds) { options.RunId };
        if (ancestors.Count > RunLimits.MaxRunDepth)
            throw ActionErrors.Precondition($"子运行最多 {RunLimits.MaxRunDepth} 层，这一层已经超了");

        IReadOnlyDictionary<string, Value> snapshot = ctx.Scope.Snapshot();
        ActionProgram program = RunUnits.BuildChildProgram(ctx, ctx.Step.Body, groupName, snapshot);
        var job = new RunJob
        {
            Program = program,
            Name = program.Name,
            ActionId = options.ActionId,
            Source = RunSource.Child,
            ParentRunId = options.RunId,
            AncestorActionIds = ancestors,
            AncestorRunIds = ancestorRuns,
            InitialVariables = snapshot,
            NeedsAsk = false,
            Notify = false,
            RecordHistory = false,
            WriteFailureReport = false,
            ShowInIndicator = false,
            ResourceRoot = ctx.ResourceRoot,
            CursorX = ctx.CursorX,
            CursorY = ctx.CursorY,
            StepPositions = ctx.State.Positions,
            PathPrefix = $"{ctx.Path}/body",
            Budget = ctx.State.RemainingBudget(),
            Trace = trace => RunUnits.ForwardTrace(ctx, trace),
        };

        var (submission, handle) = RunCoordinator.SubmitCore(job);
        if (submission != RunSubmission.Started || handle == null)
        {
            throw ActionErrors.Precondition(
                $"异步步骤组「{groupName}」没能启动：只在「并发运行」档、且总并发 / 子运行槽位" +
                $"（同一父最多 {RunLimits.MaxChildRunsPerParent} 个同时、累计 {RunLimits.MaxChildStartsPerParent} 次）" +
                $"/ 层数（最多 {RunLimits.MaxRunDepth} 层）未满时才能开");
        }

        string runId = handle.RunId;
        var pending = new PendingAsyncGroup
        {
            Handle = handle,
            StepPath = ctx.Path,
            StepLabel = ctx.Label,
            GroupName = groupName,
            Cancel = reason =>
            {
                RunCoordinator.Cancel(runId, reason);
                RunCoordinator.CancelFamily(runId);
            },
        };

        try { ctx.State.RegisterAsyncGroup(pending); }
        catch
        {
            try
            {
                RunCoordinator.Cancel(runId, RunStopReason.parent);
                RunCoordinator.CancelFamily(runId);
            }
            catch { /* 登记失败后尽力取消 */ }
            throw;
        }
    }

    /// <summary>每步开始前调用：已有异步组结束且不是 done 时，取消其余并按父失败抛出。</summary>
    public static void ThrowIfFailed(StepContext parent)
    {
        PendingAsyncGroup? failed = parent.State.FindFailedAsyncGroup();
        if (failed == null) return;

        parent.State.CancelAsyncGroups(RunStopReason.parent, except: failed);
        AsyncGroupFailure failure = FailureOf(failed);
        parent.State.FailedStepLabel = failure.StepLabel;
        throw new StepFailureException(failure.Message, failure.Exception, failure.Kind);
    }

    /// <summary>
    /// 父运行正常收尾时等待全部异步组：全部 done 返回 null；任一失败则取消其余并返回失败信息。
    /// 等待期间走 <see cref="StepContext.Wait"/> 与预算检查，停止热键 / 超时可中断。
    /// </summary>
    public static AsyncGroupFailure? Join(StepContext ctx)
    {
        IReadOnlyList<PendingAsyncGroup> groups = ctx.State.AsyncGroups();
        if (groups.Count == 0) return null;

        using IDisposable pause = ctx.State.PauseSlowWatch();
        while (true)
        {
            ctx.State.CheckBudget();

            bool allDone = true;
            PendingAsyncGroup? failed = null;
            foreach (PendingAsyncGroup group in groups)
            {
                if (!group.IsFinished)
                {
                    allDone = false;
                    continue;
                }

                if (group.Handle.Status != RunStatus.done && failed == null)
                    failed = group;
            }

            if (failed != null)
            {
                ctx.State.CancelAsyncGroups(RunStopReason.parent, except: failed);
                return FailureOf(failed);
            }

            if (allDone) return null;

            if (!ctx.Wait(200))
                throw new ActionAbortedException("已停止", userCancelled: true);
        }
    }

    private static AsyncGroupFailure FailureOf(PendingAsyncGroup group)
    {
        RunHandle handle = group.Handle;
        string status = RunUnits.StatusText(handle);
        string reason = string.IsNullOrWhiteSpace(handle.Error) ? "没有更多说明" : handle.Error!;
        string message =
            $"{group.StepLabel}「步骤组」失败：异步步骤组「{group.GroupName}」{status}：{reason}";
        ActionErrorKind kind = handle.ErrorKind;
        var inner = new ActionException(message, kind);
        return new AsyncGroupFailure(group.StepPath, group.StepLabel, group.GroupName, message, inner, kind);
    }
}
