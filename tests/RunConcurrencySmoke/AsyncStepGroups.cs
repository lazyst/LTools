using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Running;
using LTools.Features;
using LTools.Features.Running;

namespace RunConcurrencySmoke;

/// <summary>异步步骤组（flow.group async=true）：立即继续、收尾汇合、失败传播、取消、隔离与限制。</summary>
internal static partial class Program
{
    private static void AsyncStepGroups()
    {
        AppState.ActionRun = new ActionRunConfig(ActionRunMode.concurrent, MaxConcurrent: 16, MaxQueued: 4);

        AsyncImmediateAndJoin();
        AsyncFailurePropagation();
        AsyncFailureCancelsSiblings();
        AsyncStopWhileJoining();
        AsyncLoopAndLimit();
        AsyncVariableIsolation();
        AsyncNestedDepth();
        AsyncModesAndTrial();
        AsyncFlowStopJoins();
        AsyncSubActionReturnJoins();
        AsyncResidentStop();

        AppState.ActionRun = new ActionRunConfig(ActionRunMode.concurrent, MaxConcurrent: 16, MaxQueued: 4);
        RunCoordinator.CancelAll();
        Check("异步组：收尾清空", WaitFor(() => RunningActions.Count == 0 && ResidentActions.Count == 0, 5000));
    }

    private static Step AsyncGroup(string title, params Step[] body)
    {
        Step group = Step.Of("flow.group").WithText("title", title)
            .With("async", StepArg.FromBool(true));
        foreach (Step step in body) group.Body.Add(step);
        return group;
    }

    private static ActionProgram AsyncProgram(string name)
    {
        var program = new ActionProgram { Name = $"{name}-{Tag}" };
        program.Variables.Add(new VariableDef { Key = "v", Type = ValueKind.text, Default = Value.FromText("") });
        return program;
    }

    private static ActionRunResult? RunProgramToEnd(string label, ActionProgram program,
        Action<StepTrace>? trace = null)
    {
        ActionRunResult? captured = null;
        RunSubmission submission = RunCoordinator.Submit(new RunJob
        {
            Program = program,
            Name = $"{label}-{Tag}",
            ActionId = $"smoke-{Tag}-async-{label}",
            Notify = false,
            RecordHistory = false,
            WriteFailureReport = false,
            Trace = trace,
            Completed = result => captured = result,
        });

        if (submission != RunSubmission.Started) return captured;
        WaitFor(() => captured != null && RunningActions.Count == 0, 8000);
        return captured;
    }

    private static void AsyncImmediateAndJoin()
    {
        ActionProgram program = AsyncProgram("异步立即继续");
        Step group = AsyncGroup("后台组",
            DelayStep(700),
            SetStep("v", "child"));
        program.Steps.Add(group);
        program.Steps.Add(DelayStep(250));
        program.Steps.Add(SetStep("v", "after"));

        var traces = new List<StepTrace>();
        var watch = Stopwatch.StartNew();
        ActionRunResult? result = RunProgramToEnd("异步立即继续", program, trace =>
        {
            lock (traces) traces.Add(trace);
        });
        watch.Stop();

        Check("异步组：父运行成功", result?.Ok == true, result?.Error);
        Check("异步组：父后续步骤写入自己的值（子不回写）", Var(result, "v") == "after", Var(result, "v"));
        Check("异步组：外层不阻塞在组步骤（总耗时约等于子组）",
            watch.ElapsedMilliseconds >= 650 && watch.ElapsedMilliseconds < 920,
            $"{watch.ElapsedMilliseconds} ms");
        int afterIndex;
        int childIndex;
        lock (traces)
        {
            afterIndex = traces.FindIndex(t => t.Path == "/steps/1");
            childIndex = traces.FindIndex(t => t.Path == "/steps/0/body/1");
        }
        Check("异步组：父后续步骤轨迹早于子组完成",
            afterIndex >= 0 && childIndex > afterIndex,
            $"after={afterIndex} child={childIndex}");
        Check("异步组：收尾无残留", RunningActions.Count == 0);
    }

    private static void AsyncFailurePropagation()
    {
        ActionProgram program = AsyncProgram("异步失败传播");
        program.Steps.Add(AsyncGroup("会失败",
            DelayStep(120),
            new Step { Unit = "flow.set" }));
        program.Steps.Add(DelayStep(400));
        program.Steps.Add(SetStep("v", "tail"));

        var traces = new List<StepTrace>();
        var watch = Stopwatch.StartNew();
        ActionRunResult? result = RunProgramToEnd("异步失败传播", program, trace =>
        {
            lock (traces) traces.Add(trace);
        });
        watch.Stop();

        Check("异步组：子组失败使父失败", result != null && !result.Ok, result?.Error);
        Check("异步组：错误含组步骤标签、组名与子错误",
            result?.Error?.Contains("#1", StringComparison.Ordinal) == true &&
            result.Error.Contains("异步步骤组「会失败」", StringComparison.Ordinal) &&
            result.Error.Contains("失败", StringComparison.Ordinal),
            result?.Error);
        Check("异步组：失败定位到异步组步骤", result?.FailedStepLabel == "#1", result?.FailedStepLabel);
        Check("异步组：失败后不执行后续步骤", Var(result, "v") == "", Var(result, "v"));
        Check("异步组：失败在后续步骤边界被发现（不等到收尾）", watch.ElapsedMilliseconds < 1500,
            $"{watch.ElapsedMilliseconds} ms");
        bool sawChildFail;
        lock (traces)
            sawChildFail = traces.Any(t => t.Path == "/steps/0/body/1" && t.Status == StepTraceStatus.failed);
        Check("异步组：子失败轨迹回流父运行", sawChildFail);
        Check("异步组：失败后无残留", WaitFor(() => RunningActions.Count == 0, 3000));
    }

    private static void AsyncFailureCancelsSiblings()
    {
        ActionProgram program = AsyncProgram("一败取消其余");
        program.Steps.Add(AsyncGroup("失败组",
            DelayStep(120),
            new Step { Unit = "flow.set" }));
        program.Steps.Add(AsyncGroup("长任务", DelayStep(5000)));
        program.Steps.Add(DelayStep(250));

        var watch = Stopwatch.StartNew();
        ActionRunResult? result = RunProgramToEnd("一败取消其余", program);
        watch.Stop();

        Check("异步组：一败整组失败", result != null && !result.Ok, result?.Error);
        Check("异步组：错误指向失败组",
            result?.Error?.Contains("异步步骤组「失败组」", StringComparison.Ordinal) == true, result?.Error);
        Check("异步组：另一支被立刻取消（不等 5 秒）", watch.ElapsedMilliseconds < 2000,
            $"{watch.ElapsedMilliseconds} ms");
        Check("异步组：取消后无残留", WaitFor(() => RunningActions.Count == 0, 3000));
    }

    private static void AsyncStopWhileJoining()
    {
        ActionProgram program = AsyncProgram("停止汇合");
        program.Steps.Add(AsyncGroup("长任务", DelayStep(5000)));

        ActionRunResult? captured = null;
        RunSubmission submission = RunCoordinator.Submit(new RunJob
        {
            Program = program,
            Name = $"停止汇合-{Tag}",
            ActionId = $"smoke-{Tag}-async-stop",
            Notify = false,
            RecordHistory = false,
            WriteFailureReport = false,
            Completed = result => captured = result,
        });
        Check("异步组：停止测试开跑", submission == RunSubmission.Started);
        Check("异步组：进入父子并存", WaitFor(() => RunningActions.Count == 2, 3000));
        Thread.Sleep(150);

        var watch = Stopwatch.StartNew();
        int stopped = RunCoordinator.CancelNormal(out _);
        bool cleared = WaitFor(() => RunningActions.Count == 0, 3000);
        watch.Stop();
        Check("异步组：停止热键停父与子", stopped >= 1 && cleared, $"stopped={stopped} left={RunningActions.Count}");
        Check("异步组：停止等待中的父响应快", watch.ElapsedMilliseconds < 2000, $"{watch.ElapsedMilliseconds} ms");
        Check("异步组：停止记为已停止", captured != null && captured.Stopped, captured?.Error);
    }

    private static void AsyncLoopAndLimit()
    {
        // 循环 8 次：父 + 8 个子运行并存，全部收尾。
        ActionProgram eight = AsyncProgram("循环8组");
        Step loop8 = Step.Of("flow.repeat").With("count", StepArg.FromNumber(8));
        loop8.Body.Add(AsyncGroup("循环组", DelayStep(280)));
        eight.Steps.Add(loop8);

        ActionRunResult? eightResult = null;
        RunSubmission started = RunCoordinator.Submit(new RunJob
        {
            Program = eight,
            Name = $"循环8组-{Tag}",
            ActionId = $"smoke-{Tag}-async-loop8",
            Notify = false,
            RecordHistory = false,
            WriteFailureReport = false,
            Completed = result => eightResult = result,
        });
        Check("异步组：循环 8 组开跑", started == RunSubmission.Started);
        Check("异步组：同父最多 8 个子运行并存",
            WaitFor(() => RunningActions.Snapshot().Count(s => s.Job.ParentRunId != null) == 8, 2500),
            $"children={RunningActions.Snapshot().Count(s => s.Job.ParentRunId != null)}");
        Check("异步组：循环 8 组收尾", WaitFor(() => eightResult != null && RunningActions.Count == 0, 5000));
        Check("异步组：循环 8 组成功", eightResult?.Ok == true, eightResult?.Error);

        // 循环 10 次：第 9 个启动 precondition 失败，不排队、不降级同步。
        ActionProgram nine = AsyncProgram("循环10组");
        Step loop9 = Step.Of("flow.repeat").With("count", StepArg.FromNumber(10));
        loop9.Body.Add(AsyncGroup("循环组", DelayStep(280)));
        nine.Steps.Add(loop9);
        nine.Steps.Add(SetStep("v", "tail"));

        ActionRunResult? nineResult = RunProgramToEnd("循环10组", nine);
        Check("异步组：第 9 个同时组启动失败", nineResult != null && !nineResult.Ok, nineResult?.Error);
        Check("异步组：启动失败说明槽位与上限",
            nineResult?.Error?.Contains("没能启动", StringComparison.Ordinal) == true &&
            nineResult.Error.Contains("8", StringComparison.Ordinal),
            nineResult?.Error);
        Check("异步组：第 9 个失败后不执行组后步骤", Var(nineResult, "v") == "", Var(nineResult, "v"));
        Check("异步组：循环失败后无残留", WaitFor(() => RunningActions.Count == 0, 3000));
    }

    private static void AsyncVariableIsolation()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "opencode", "async-step-group");
        Directory.CreateDirectory(tempDir);
        string file = Path.Combine(tempDir, $"isolation-{Tag}.txt");
        try
        {
            ActionProgram program = AsyncProgram("变量隔离");
            program.Variables[0].Default = Value.FromText("父初始");
            program.Steps.Add(AsyncGroup("后台组",
                DelayStep(100),
                Step.Of("file").WithText("operation", "write").WithText("path", file).WithText("text", "${v}"),
                SetStep("v", "子修改")));
            program.Steps.Add(SetStep("v", "父后续"));

            ActionRunResult? result = RunProgramToEnd("变量隔离", program);
            Check("异步组：变量隔离父运行成功", result?.Ok == true, result?.Error);
            Check("异步组：子修改不回写父变量", Var(result, "v") == "父后续", Var(result, "v"));
            string seen = File.Exists(file) ? File.ReadAllText(file) : "";
            Check("异步组：子看到启动时快照（看不到父后续修改）", seen == "父初始", $"实际「{seen}」");
        }
        finally
        {
            try { File.Delete(file); } catch { /* 临时文件 */ }
        }
    }

    private static void AsyncNestedDepth()
    {
        // 两层嵌套：顶层 -> 子 -> 孙。
        ActionProgram two = AsyncProgram("嵌套2层");
        two.Steps.Add(AsyncGroup("外层",
            AsyncGroup("内层", DelayStep(60), SetStep("v", "inner"))));
        ActionRunResult? twoResult = RunProgramToEnd("嵌套2层", two);
        Check("异步组：两层嵌套成功", twoResult?.Ok == true, twoResult?.Error);
        Check("异步组：两层级联收尾无残留", WaitFor(() => RunningActions.Count == 0, 3000));

        // 三层嵌套：再往下超过 MaxRunDepth=2。
        ActionProgram three = AsyncProgram("嵌套3层");
        three.Steps.Add(AsyncGroup("第一层",
            AsyncGroup("第二层",
                AsyncGroup("第三层", DelayStep(10)))));
        ActionRunResult? threeResult = RunProgramToEnd("嵌套3层", three);
        Check("异步组：超过深度上限失败", threeResult != null && !threeResult.Ok, threeResult?.Error);
        Check("异步组：深度错误写明最多 2 层",
            threeResult?.Error?.Contains("2 层", StringComparison.Ordinal) == true, threeResult?.Error);
        Check("异步组：深度失败后无残留", WaitFor(() => RunningActions.Count == 0, 3000));
    }

    private static void AsyncModesAndTrial()
    {
        foreach (ActionRunMode mode in new[] { ActionRunMode.exclusive, ActionRunMode.interop, ActionRunMode.queue })
        {
            AppState.ActionRun = new ActionRunConfig(mode);

            ActionProgram sync = AsyncProgram("同步组" + mode);
            Step syncGroup = Step.Of("flow.group").WithText("title", "同步组");
            syncGroup.Body.Add(SetStep("v", "sync"));
            sync.Steps.Add(syncGroup);
            ActionRunResult? syncResult = RunProgramToEnd("同步组-" + mode, sync);
            Check($"异步组：{mode} 档同步组照常成功", syncResult?.Ok == true && Var(syncResult, "v") == "sync",
                syncResult?.Error);

            ActionProgram async = AsyncProgram("异步组-" + mode);
            async.Steps.Add(AsyncGroup("后台组", DelayStep(10)));
            ActionRunResult? asyncResult = RunProgramToEnd("异步组-" + mode, async);
            Check($"异步组：{mode} 档启动被拒",
                asyncResult != null && !asyncResult.Ok &&
                asyncResult.Error?.Contains("没能启动", StringComparison.Ordinal) == true,
                asyncResult?.Error);
            Check($"异步组：{mode} 档不启动子运行", RunningActions.Count == 0);
        }

        AppState.ActionRun = new ActionRunConfig(ActionRunMode.concurrent, MaxConcurrent: 16, MaxQueued: 4);
        ActionProgram trialProgram = AsyncProgram("试运行异步组");
        trialProgram.Steps.Add(AsyncGroup("后台组", DelayStep(10)));

        ActionRunResult? trialResult = null;
        bool started = RunCoordinator.SubmitTrial(new RunJob
        {
            Program = trialProgram,
            Name = $"试运行异步组-{Tag}",
            ActionId = $"smoke-{Tag}-async-trial",
            Notify = false,
            RecordHistory = false,
            WriteFailureReport = false,
            Completed = result => trialResult = result,
        }, out string? trialError);
        Check("异步组：试运行可提交", started, trialError);
        Check("异步组：试运行跑完", WaitFor(() => trialResult != null && RunningActions.Count == 0, 4000));
        Check("异步组：试运行里异步组失败并说明原因",
            trialResult != null && !trialResult.Ok &&
            trialResult.Error?.Contains("试运行里不能开异步步骤组", StringComparison.Ordinal) == true,
            trialResult?.Error);
    }

    private static void AsyncFlowStopJoins()
    {
        ActionProgram program = AsyncProgram("流程停止汇合");
        program.Steps.Add(AsyncGroup("后台组", DelayStep(300)));
        program.Steps.Add(Step.Of("flow.stop"));

        var watch = Stopwatch.StartNew();
        ActionRunResult? result = RunProgramToEnd("流程停止汇合", program);
        watch.Stop();

        Check("异步组：flow.stop 先等异步组完成",
            watch.ElapsedMilliseconds >= 250, $"{watch.ElapsedMilliseconds} ms");
        Check("异步组：flow.stop 正常停止并收尾",
            result != null && result.Completed && result.Stopped &&
            result.StopReason == RunStopReason.flowStop, result?.Error);
        Check("异步组：flow.stop 后无残留", WaitFor(() => RunningActions.Count == 0, 3000));
    }

    private static void AsyncSubActionReturnJoins()
    {
        ActionProgram program = AsyncProgram("子动作返回汇合");
        program.Variables.Add(new VariableDef { Key = "after", Type = ValueKind.text });
        var sub = new SubActionDef { Id = "bg", Name = "后台子动作" };
        sub.Steps.Add(AsyncGroup("子动作后台", DelayStep(250)));
        sub.Steps.Add(Step.Of("flow.return"));
        program.SubActions.Add(sub);

        Step call = Step.Of("sub.run").WithText("subAction", "bg");
        program.Steps.Add(call);
        program.Steps.Add(Step.Of("flow.set").WithText("name", "after").WithText("value", "ok"));

        var watch = Stopwatch.StartNew();
        ActionRunResult? result = RunProgramToEnd("子动作返回汇合", program);
        watch.Stop();
        Check("异步组：子动作返回后继续跑，整次运行收尾汇合",
            result?.Ok == true && Var(result, "after") == "ok" &&
            watch.ElapsedMilliseconds >= 200 && RunningActions.Count == 0,
            $"ok={result?.Ok} after={Var(result, "after")} ms={watch.ElapsedMilliseconds} err={result?.Error}");
    }

    private static void AsyncResidentStop()
    {
        ActionProgram program = AsyncProgram("常驻异步组");
        program.Resident = true;
        program.Steps.Add(AsyncGroup("常驻后台", DelayStep(5000)));

        RunSubmission submission = RunCoordinator.Submit(new RunJob
        {
            Program = program,
            Name = $"常驻异步组-{Tag}",
            ActionId = $"smoke-{Tag}-async-resident",
            Source = RunSource.Manual,
            Resident = true,
            Notify = false,
            RecordHistory = false,
            WriteFailureReport = false,
        });
        Check("异步组：常驻父可开", submission == RunSubmission.Started);
        Check("异步组：常驻与子运行并存",
            WaitFor(() => ResidentActions.Count == 1 && RunningActions.Count == 1, 3000));
        RunCoordinator.CancelResident();
        Check("异步组：常驻停止键级联停子运行",
            WaitFor(() => ResidentActions.Count == 0 && RunningActions.Count == 0, 4000));

        // 常驻循环里子组失败：下一个步骤边界让常驻失败并退出，不残留子运行。
        ActionProgram failing = AsyncProgram("常驻异步失败");
        failing.Resident = true;
        failing.Steps.Add(AsyncGroup("常驻后台失败", DelayStep(60), new Step { Unit = "flow.set" }));
        Step keepAlive = Step.Of("flow.repeat").With("count", StepArg.FromNumber(100));
        keepAlive.Body.Add(DelayStep(100));
        failing.Steps.Add(keepAlive);

        ActionRunResult? failedResult = null;
        RunSubmission failedSubmit = RunCoordinator.Submit(new RunJob
        {
            Program = failing,
            Name = $"常驻异步失败-{Tag}",
            ActionId = $"smoke-{Tag}-async-resident-fail",
            Source = RunSource.Manual,
            Resident = true,
            Notify = false,
            RecordHistory = false,
            WriteFailureReport = false,
            Completed = result => failedResult = result,
        });
        Check("异步组：常驻失败用例开跑", failedSubmit == RunSubmission.Started);
        Check("异步组：常驻在子组失败后退出",
            WaitFor(() => failedResult != null && ResidentActions.Count == 0 && RunningActions.Count == 0, 4000),
            $"resident={ResidentActions.Count} running={RunningActions.Count}");
        Check("异步组：常驻失败结果指向失败组",
            failedResult != null && !failedResult.Ok &&
            failedResult.Error?.Contains("常驻后台失败", StringComparison.Ordinal) == true,
            failedResult?.Error);
        Check("异步组：常驻失败无残留", WaitFor(() => ResidentActions.Count == 0 && RunningActions.Count == 0, 3000));
    }
}
