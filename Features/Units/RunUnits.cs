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

            // 标题或 Id 都认：标题只在没有同 Id 时兜底，同名多个动作直接报错。
            ActionDto? target = ActionTitles.Resolve(id);
            if (target?.Program == null)
                throw ActionErrors.NotFound($"找不到动作「{id}」（Id 或唯一标题）");

            if (target.Program.Resident)
                throw ActionErrors.Precondition($"「{target.Name}」是常驻动作，不能用「启动动作」拉起");

            if (string.Equals(target.Id, options.ActionId, StringComparison.Ordinal) ||
                options.AncestorActionIds.Contains(target.Id, StringComparer.Ordinal))
            {
                throw ActionErrors.Precondition($"「{target.Name}」已经在调用链里，不能再启动（会无限递归）");
            }

            var ancestors = new List<string>(options.AncestorActionIds) { options.ActionId };
            var ancestorRuns = new List<string>(options.AncestorRunIds) { options.RunId };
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
                AncestorRunIds = ancestorRuns,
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
                new OutputSpec("outputs", "输出变量", ValueKind.@object, "outputs",
                    "子运行变量表里声明为 output 的变量（名字 → 值）；没声明时是空对象，不报错。" +
                    "单个值超过 32 KB 截成文本并注明「已截断」。"),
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

            // waitMs=0 只是「查一次」：没结束就如实报 running / queued，不能算超时。
            bool timedOut = waitMs != 0 && !handle.IsFinished;
            ctx.SetOutput("done", Value.FromBool(handle.IsFinished));
            ctx.SetOutput("state", Value.FromText(timedOut ? "timeout" : StateText(handle.Status)));
            ctx.SetOutput("error", Value.FromText(handle.Error ?? ""));

            // 还没结束 = 还没有最终变量；给空对象而不是上一轮 / 半截值。
            Value outputs = handle.IsFinished && handle.Outputs.Count > 0
                ? Value.FromObject(handle.Outputs)
                : Value.Object();
            ctx.SetOutput("outputs", outputs);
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
    {        public UnitSpec Spec { get; } = new()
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

    /// <summary>
    /// 并行分支：每一支在独立子运行里跑（<see cref="RunSource.Child"/>），等全部 / 任一。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 只用现成的子运行通道：分支不排队，只在「并发运行」档且槽位够时开；槽位不够整组失败，
    /// 已经起来的会被立刻取消，不留半组在跑。
    /// </para>
    /// <para>
    /// 分支内禁止 <c>flow.break</c> / <c>flow.continue</c> / <c>flow.return</c> / <c>flow.stop</c>：
    /// 分支是独立运行，这些信号不会作用到父运行；静态校验拦一遍，运行时再兜一遍。
    /// </para>
    /// <para>
    /// 超时按「等待类」处理：停掉没跑完的分支，<c>state=timeout</c>，不算这一步失败。
    /// </para>
    /// </remarks>
    public sealed class RunParallelUnit : IStepUnit, IValidatingUnit
    {
        private static readonly string[] ControlUnits =
        {
            "flow.break", "flow.continue", "flow.return", "flow.stop",
        };

        void IValidatingUnit.ValidateStep(StepValidationContext ctx) =>
            ActionValidator.ValidateParallelStep(ctx.Step, ctx.Path, ctx.Label, ctx.Issues);

        public UnitSpec Spec { get; } = new()
        {
            Key = "flow.parallel",
            Name = "并行",
            Category = "流程",
            Icon = "composite",
            Description = "几段步骤各自在子运行里同时跑。只在「并发运行」档可用；分支里不能用跳出 / 继续 / 返回 / 停止。",
            Body = BodyKind.branches,
            Inputs = new[]
            {
                new InputSpec("wait", "等待", ValueKind.text, InputEditor.enumList,
                    Default: Value.FromText("all"),
                    Options: new[] { "all", "any" },
                    Labels: new Dictionary<string, string>
                    {
                        ["all"] = "全部完成",
                        ["any"] = "任一完成",
                    },
                    Description: "all = 等所有分支；any = 任一支先完成就继续（其余分支继续跑）"),
                new InputSpec("timeoutMs", "超时", ValueKind.number, InputEditor.number,
                    Default: Value.FromNumber(0),
                    Description: "0 = 不限；1–600000 毫秒。到点停掉没跑完的分支，state=timeout（不算失败）",
                    SpecialValues: SpecialValueList.Of(("不限", "0", null))),
            },
            Outputs = new[]
            {
                new OutputSpec("state", "收尾方式", ValueKind.text, "parallelState",
                    "done = 按 wait 等到了；timeout = 超时，未完成的分支已停。"),
            },
        };

        public void Execute(StepContext ctx, StepArgs args)
        {
            ActionRunOptions options = ctx.State.Options;
            if (options.IsTrial)
                throw ActionErrors.Precondition("试运行里不能开并行分支（子运行会等父运行的独占输入闸）");

            IReadOnlyList<ParallelBranch> branches = ctx.Step.Branches;
            if (branches.Count == 0)
                throw ActionErrors.Precondition("「并行」没有任何分支");
            if (branches.Count > RunLimits.MaxChildRunsPerParent)
                throw ActionErrors.Precondition(
                    $"「并行」最多 {RunLimits.MaxChildRunsPerParent} 支（现在 {branches.Count} 支）");

            var ancestors = new List<string>(options.AncestorActionIds) { options.ActionId };
            var ancestorRuns = new List<string>(options.AncestorRunIds) { options.RunId };
            if (ancestors.Count > RunLimits.MaxRunDepth)
                throw ActionErrors.Precondition($"子运行最多 {RunLimits.MaxRunDepth} 层，这一层已经超了");

            for (int i = 0; i < branches.Count; i++) EnsureNoControlSignals(branches[i], i);

            string wait = args.Text("wait").Trim().ToLowerInvariant();
            if (wait.Length == 0) wait = "all";
            if (wait is not ("all" or "any"))
                throw ActionErrors.Precondition($"「并行」的等待方式只能是 all / any（现在「{wait}」）");

            int timeoutMs = (int)Math.Clamp(Math.Round(args.Number("timeoutMs")), 0, 600_000);
            IReadOnlyDictionary<string, Value> snapshot = ctx.Scope.Snapshot();
            IReadOnlyDictionary<string, StepPosition> positions = ctx.State.Positions;

            var handles = new RunHandle?[branches.Count];
            var results = new ActionRunResult?[branches.Count];

            for (int i = 0; i < branches.Count; i++)
            {
                string name = BranchName(branches[i], i);
                int slot = i;
                ActionProgram program = BuildProgram(ctx, branches[i], name, snapshot);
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
                    StepPositions = positions,
                    PathPrefix = $"{ctx.Path}/branches/{i + 1}",
                    Budget = ctx.State.RemainingBudget(),
                    Trace = trace => ForwardTrace(ctx, trace),
                    Completed = result => results[slot] = result,
                };

                var (submission, handle) = RunCoordinator.SubmitCore(job);
                if (submission != RunSubmission.Started || handle == null)
                {
                    CancelUnfinished(handles);
                    throw ActionErrors.Precondition(
                        $"并行分支「{name}」没能启动：只在「并发运行」档、且并发 / 子运行槽位够时才能开");
                }

                handles[i] = handle;
            }

            bool timedOut = WaitBranches(ctx, handles, branches.Count, wait, timeoutMs);
            if (timedOut)
            {
                CancelUnfinished(handles);
                ctx.SetOutput("state", Value.FromText("timeout"));
                return;
            }

            int failed = -1;
            for (int i = 0; i < branches.Count; i++)
            {
                RunHandle? handle = handles[i];
                if (handle == null || !handle.IsFinished) continue;
                if (handle.Status == RunStatus.done) continue;
                failed = i;
                break;
            }

            if (failed >= 0)
            {
                RunHandle handle = handles[failed]!;
                string name = BranchName(branches[failed], failed);
                CancelUnfinished(handles, keep: failed);
                throw new ActionException(
                    $"并行分支「{name}」{StatusText(handle)}：{handle.Error ?? "没有更多说明"}");
            }

            for (int i = 0; i < branches.Count; i++)
            {
                if (handles[i]?.IsFinished != true) continue;
                ActionRunResult? result = results[i];
                if (result == null) continue;

                foreach (var pair in branches[i].Out)
                {
                    string target = (pair.Key ?? "").Trim();
                    string source = (pair.Value ?? "").Trim();
                    if (target.Length == 0 || source.Length == 0) continue;
                    if (result.Variables.TryGetValue(source, out Value? value) && value != null)
                        ctx.Scope.Set(target, value);
                }
            }

            ctx.SetOutput("state", Value.FromText("done"));
        }

        /// <summary>等到「全部完成 / 任一完成 / 超时」；任一分支失败就提前返回，交给调用方取消其余。</summary>
        private static bool WaitBranches(StepContext ctx, RunHandle?[] handles, int count, string wait,
            int timeoutMs)
        {
            long started = Environment.TickCount64;
            using IDisposable pause = ctx.State.PauseSlowWatch();

            while (true)
            {
                ctx.State.CheckBudget();

                int finished = 0;
                bool anyFailed = false;
                for (int i = 0; i < count; i++)
                {
                    RunHandle? handle = handles[i];
                    if (handle?.IsFinished != true) continue;
                    finished++;
                    if (handle.Status != RunStatus.done) anyFailed = true;
                }

                if (anyFailed) return false;
                if (finished == count) return false;
                if (wait == "any" && finished > 0) return false;
                if (timeoutMs > 0 && Environment.TickCount64 - started >= timeoutMs) return true;

                if (!ctx.Wait(200))
                    throw new ActionAbortedException("已停止", userCancelled: true);
            }
        }

        private static void CancelUnfinished(RunHandle?[] handles, int keep = -1)
        {
            for (int i = 0; i < handles.Length; i++)
            {
                if (i == keep) continue;
                RunHandle? handle = handles[i];
                if (handle == null || handle.IsFinished) continue;
                try
                {
                    RunCoordinator.Cancel(handle.RunId, RunStopReason.parent);
                    RunCoordinator.CancelFamily(handle.RunId);
                }
                catch
                {
                    /* 停止失败不影响已经决定的结果 */
                }
            }
        }

        /// <summary>合成一支的程序：父变量全量快照（全部 local）+ 分支步骤副本 + 父动作的局部子动作。</summary>
        private static ActionProgram BuildProgram(StepContext ctx, ParallelBranch branch, string name,
            IReadOnlyDictionary<string, Value> snapshot)
        {
            var program = new ActionProgram { Name = $"{ctx.State.Program.Name} · {name}" };

            foreach (var pair in snapshot)
            {
                string key = (pair.Key ?? "").Trim();
                if (key.Length == 0
                    || string.Equals(key, ActionVariables.FilesDir, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(key, ActionVariables.Resources, StringComparison.OrdinalIgnoreCase))
                    continue;

                program.Variables.Add(new VariableDef
                {
                    Key = key,
                    Type = pair.Value.Kind,
                    Default = pair.Value,
                    Direction = VariableDirection.local,
                });
            }

            foreach (Step step in branch.Steps) program.Steps.Add(step.Clone());
            foreach (SubActionDef sub in ctx.State.Program.SubActions) program.SubActions.Add(sub.Clone());
            return program;
        }

        /// <summary>子运行的轨迹回流父运行：路径已经带 <c>/branches/N</c>，只把层级改成父视角。</summary>
        private static void ForwardTrace(StepContext parent, StepTrace trace)
        {
            Action<StepTrace>? callback = parent.State.Options.StepTrace;
            if (callback == null) return;

            try { callback(trace with { Depth = parent.Depth + trace.Depth }); }
            catch
            {
                /* 订阅者出错不影响动作 */
            }
        }

        private static void EnsureNoControlSignals(ParallelBranch branch, int index)
        {
            string name = BranchName(branch, index);
            foreach (Step step in branch.Steps.SelectMany(step => step.SelfAndDescendants()))
            {
                if (!ControlUnits.Contains(step.Unit, StringComparer.OrdinalIgnoreCase)) continue;

                string label = StepRegistry.Default.TryGet(step.Unit, out IStepUnit? unit)
                    ? unit.Spec.Name
                    : step.Unit;
                throw ActionErrors.Precondition(
                    $"并行分支「{name}」里不能用「{label}」：分支是独立运行，不会作用到父运行");
            }
        }

        private static string BranchName(ParallelBranch branch, int index)
        {
            string name = (branch.Name ?? "").Trim();
            return name.Length == 0 ? $"分支 {index + 1}" : name;
        }

        private static string StatusText(RunHandle handle) => handle.Status switch
        {
            RunStatus.stopped => "被停止",
            RunStatus.failed => "失败",
            RunStatus.cancelled => "已取消",
            _ => "没有正常结束",
        };
    }
}
