using System;
using System.Collections.Generic;
using System.Linq;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Running;
using LTools.Features.Running;
using LTools.Core.Storage;

namespace LTools.Features.Units;

/// <summary>
/// 运行原语：启动另一个动作（不等待）、等一次运行、停一次运行。
/// </summary>
/// <remarks>
/// 异步不在引擎里：<c>run.start</c> 只是把「另一个动作」交给 <see cref="RunCoordinator"/>，
/// 拿回一个 <see cref="RunHandle"/>。子运行跟随父运行：父被停止 / 失败时一起停，父正常结束时继续。
/// 子运行只在「并发」档可用（否则既不排队也不开跑），避免父运行在 <c>run.wait</c> 里等队列。
/// </remarks>
internal static class RunUnits
{
    public sealed class RunStartUnit : IStepUnit
    {
        public UnitSpec Spec { get; } = new()
        {
            Key = "run.start",
            Name = "启动动作",
            Category = "流程",
            Icon = "play",
            Description = "启动另一个动作后立刻继续（不等待）。子运行跟随本运行：本运行被停止 / 失败时一起停。",
            DynamicInputs = true,
            Inputs = new[]
            {
                new InputSpec("action", "动作", ValueKind.text, InputEditor.text, Required: true,
                    Pickers: PickerKind.variable | PickerKind.choices | PickerKind.clear,
                    Description: "要启动的动作 Id；从「▾ 来源 → 从列表选…」挑"),
            },
            Outputs = new[]
            {
                new OutputSpec("runId", "运行句柄", ValueKind.text, "subRunId",
                    "子运行的 runId；被拒绝时这一步失败。"),
            },
        };

        public void Execute(StepContext ctx, StepArgs args)
        {
            ActionRunOptions options = ctx.State.Options;
            if (options.IsTrial)
                throw ActionErrors.Precondition("试运行里不能启动其它动作（会与独占输入互锁）");

            string id = args.Text("action").Trim();
            if (id.Length == 0)
                throw ActionErrors.Precondition("「启动动作」没有选动作");

            ActionDto? target = ActionRegistry.FindById(id);
            if (target?.Program == null)
                throw ActionErrors.NotFound($"找不到动作「{id}」");

            if (target.Program.Resident)
                throw ActionErrors.Precondition($"「{target.Name}」是常驻动作，不能用「启动动作」拉起");

            if (string.Equals(target.Id, options.ActionId, StringComparison.Ordinal) ||
                options.AncestorActionIds.Contains(target.Id, StringComparer.Ordinal))
            {
                throw ActionErrors.Precondition($"「{target.Name}」已经在调用链里，不能再启动（会无限递归）");
            }

            var ancestors = new List<string>(options.AncestorActionIds) { options.ActionId };
            if (ancestors.Count > RunLimits.MaxRunDepth)
                throw ActionErrors.Precondition($"子运行最多 {RunLimits.MaxRunDepth} 层，这一层已经超了");

            IReadOnlyList<VariableDef> inputs = ActionParams.InputsOf(target.Program);
            var byName = inputs.ToDictionary(v => v.Key, StringComparer.OrdinalIgnoreCase);
            var values = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase);
            var unknown = new List<string>();

            foreach (var pair in args.Values)
            {
                if (string.Equals(pair.Key, "action", StringComparison.OrdinalIgnoreCase)) continue;
                if (!byName.ContainsKey(pair.Key)) { unknown.Add(pair.Key); continue; }
                values[pair.Key] = pair.Value;
            }

            if (unknown.Count > 0)
                throw ActionErrors.Precondition(
                    $"「{target.Name}」没有这些输入参数：{string.Join("、", unknown)}");

            var job = new RunJob
            {
                Program = target.Program,
                Name = target.Name,
                ActionId = target.Id,
                Source = RunSource.Child,
                ParentRunId = options.RunId,
                AncestorActionIds = ancestors,
                InitialVariables = values,
                NeedsAsk = false,
                Notify = false,
                RecordHistory = false,
                WriteFailureReport = false,
                ShowInIndicator = false,
                ResourceRoot = ActionStore.ResourceRootFor(target.Id),
                CursorX = ctx.CursorX,
                CursorY = ctx.CursorY,
            };

            var (submission, handle) = RunCoordinator.SubmitCore(job);
            if (submission != RunSubmission.Started || handle == null)
                throw ActionErrors.Precondition(
                    $"没能启动「{target.Name}」：并发档未开启或已达到并发 / 子运行上限");

            ctx.SetOutput("runId", Value.FromText(handle.RunId));
        }
    }

    public sealed class RunWaitUnit : IStepUnit
    {
        public UnitSpec Spec { get; } = new()
        {
            Key = "run.wait",
            Name = "等待运行",
            Category = "流程",
            Icon = "hourglass",
            Description = "等一次运行收尾。0 = 只查一次；-1 = 一直等；其余毫秒为上限。超时 done=false（不算失败）。",
            Inputs = new[]
            {
                new InputSpec("run", "运行句柄", ValueKind.text, InputEditor.text, Required: true,
                    Pickers: PickerKind.variable | PickerKind.clear,
                    Description: "run.start 输出的 runId"),
                new InputSpec("waitMs", "最多等待", ValueKind.number, InputEditor.number,
                    Default: Value.FromNumber(-1),
                    Description: "0 = 只查一次；-1 = 一直等；其余 1–600000 毫秒",
                    SpecialValues: SpecialValueList.Of(
                        ("只查一次", "0", null), ("一直等", "-1", null))),
            },
            Outputs = new[]
            {
                new OutputSpec("done", "已结束", ValueKind.@bool, "done",
                    "true = 已经结束；false = 还在跑或超时。"),
                new OutputSpec("state", "状态", ValueKind.text, "state",
                    "queued / running / done / stopped / failed / cancelled / timeout"),
                new OutputSpec("error", "错误", ValueKind.text, "error", "失败 / 停止的原因；没有就是空。"),
            },
        };

        public void Execute(StepContext ctx, StepArgs args)
        {
            ActionRunOptions options = ctx.State.Options;
            if (options.IsTrial)
                throw ActionErrors.Precondition("试运行里不能等待其它运行");

            string runId = args.Text("run").Trim();
            if (runId.Length == 0)
                throw ActionErrors.Precondition("「等待运行」没有填 runId");
            if (string.Equals(runId, options.RunId, StringComparison.Ordinal))
                throw ActionErrors.Precondition("不能等待当前运行自己");

            if (!RunRegistry.TryGet(runId, out RunHandle? handle) || handle == null)
                throw ActionErrors.NotFound($"找不到运行「{runId}」（可能已经超过保留时间）");

            int waitMs = (int)Math.Round(args.Number("waitMs"));
            if (waitMs < -1) waitMs = -1;
            if (waitMs > 600_000) waitMs = 600_000;

            using IDisposable pin = handle.Pin();

            if (!handle.IsFinished && waitMs != 0)
            {
                using IDisposable pause = ctx.State.PauseSlowWatch();
                long started = Environment.TickCount64;

                while (!handle.IsFinished)
                {
                    ctx.State.CheckBudget();

                    int slice = 200;
                    if (waitMs > 0)
                    {
                        long left = waitMs - (Environment.TickCount64 - started);
                        if (left <= 0) break;
                        slice = (int)Math.Min(200, left);
                    }

                    if (!ctx.Wait(slice))
                        throw new ActionAbortedException("已停止", userCancelled: true);
                }
            }

            bool timedOut = !handle.IsFinished;
            ctx.SetOutput("done", Value.FromBool(handle.IsFinished));
            ctx.SetOutput("state", Value.FromText(timedOut ? "timeout" : StateText(handle.Status)));
            ctx.SetOutput("error", Value.FromText(handle.Error ?? ""));
        }

        private static string StateText(RunStatus status) => status switch
        {
            RunStatus.queued => "queued",
            RunStatus.running => "running",
            RunStatus.done => "done",
            RunStatus.stopped => "stopped",
            RunStatus.failed => "failed",
            RunStatus.cancelled => "cancelled",
            _ => "running",
        };
    }

    public sealed class RunStopUnit : IStepUnit
    {
        public UnitSpec Spec { get; } = new()
        {
            Key = "run.stop",
            Name = "停止运行",
            Category = "流程",
            Icon = "stop",
            Description = "停掉一次运行（含它拉起的子运行）。停自己用「停止」步骤，不在这里。",
            Inputs = new[]
            {
                new InputSpec("run", "运行句柄", ValueKind.text, InputEditor.text, Required: true,
                    Pickers: PickerKind.variable | PickerKind.clear,
                    Description: "要停的 runId"),
            },
            Outputs = new[]
            {
                new OutputSpec("count", "停掉的个数", ValueKind.number, "count",
                    "1 = 确实请求停止；0 = 它已经结束或找不到。"),
            },
        };

        public void Execute(StepContext ctx, StepArgs args)
        {
            ActionRunOptions options = ctx.State.Options;
            if (options.IsTrial)
                throw ActionErrors.Precondition("试运行里不能停止其它运行");

            string runId = args.Text("run").Trim();
            if (runId.Length == 0)
                throw ActionErrors.Precondition("「停止运行」没有填 runId");
            if (string.Equals(runId, options.RunId, StringComparison.Ordinal))
                throw ActionErrors.Precondition("不能停当前运行自己；要结束本运行请用「停止」步骤");

            bool cancelled = RunCoordinator.Cancel(runId, RunStopReason.user);
            if (cancelled) RunCoordinator.CancelFamily(runId);
            ctx.SetOutput("count", Value.FromNumber(cancelled ? 1 : 0));
        }
    }
}
