using System;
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

/// <summary>
/// 运行内核的端到端冒烟：真 <see cref="RunCoordinator"/> + 真专用线程 + 假动作（<c>flow.delay</c>）。
/// 不注入键鼠、不弹窗口（钩子行为见 <c>docs/runtime.md</c> 的真机清单）。
/// </summary>
internal static partial class Program
{
    private static int _pass;
    private static int _fail;

    /// <summary>每次跑一个短标记，避免和上一次 / 真实动作库里的同名记录混在一起。</summary>
    private static readonly string Tag = Guid.NewGuid().ToString("N")[..6];

    private static int Main()
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;

        ActionRunConfig original = AppState.ActionRun;
        JobSupervisor.Start();
        try
        {
            Defaults();
            Exclusive();
            ConcurrentDifferent();
            ConcurrentSameAction();
            SingleInstanceDefault();
            ChildRuns();
            ScriptActionInterop();
            SubActionTitleAddressing();
            ParallelBranches();
            AsyncStepGroups();
            QueueAndDedupe();
            CancelOne();
            TrialRun();
            Resident();
            Supervised();
            StopAllClearsQueue();
            History();
        }
        catch (Exception ex)
        {
            _fail++;
            Console.WriteLine($"FAIL 冒烟本身异常：{ex}");
        }
        finally
        {
            JobSupervisor.Stop();
            RunCoordinator.CancelAll();
            WaitFor(() => RunningActions.Count == 0 && ResidentActions.Count == 0, 5000);
            AppState.ActionRun = original;
        }

        Console.WriteLine();
        Console.WriteLine($"通过 {_pass} / 失败 {_fail}");
        return _fail == 0 ? 0 : 1;
    }

    // ============ 各段 ============

    private static void Defaults()
    {
        Check("默认档是「并发运行」", ActionRunConfig.Default.Mode == ActionRunMode.concurrent);
        Check("默认并发数 = 上限 32", ActionRunConfig.Default.MaxConcurrent == RunLimits.MaxConcurrentCeiling);
        Check("默认队列 8", ActionRunConfig.Default.MaxQueued == RunLimits.DefaultMaxQueued);
        Check("没有运行时托盘提示就是 LTools", TrayMenu.TooltipText() == "LTools");
    }

    private static void Exclusive()
    {
        AppState.ActionRun = new ActionRunConfig(ActionRunMode.exclusive);

        ActionDto a = Make("独占A", 600);
        ActionDto b = Make("独占B", 100);

        Check("独占：第一个开跑", Submit(a) == RunSubmission.Started);
        Check("独占：它在跑", WaitFor(() => RunningActions.Count == 1));
        Check("独占：第二个被拒", Submit(b) == RunSubmission.Rejected);
        Check("独占：仍然只有一个", RunningActions.Count == 1);

        RunCoordinator.CancelAll();
        Check("独占：停止后清空", WaitFor(() => RunningActions.Count == 0, 3000));
    }

    private static void ConcurrentDifferent()
    {
        AppState.ActionRun = new ActionRunConfig(ActionRunMode.concurrent, MaxConcurrent: 4, MaxQueued: 4);

        ActionDto a = Make("并发A", 800);
        ActionDto b = Make("并发B", 800);

        Check("并发：两个都开跑",
            Submit(a) == RunSubmission.Started && Submit(b) == RunSubmission.Started);
        Check("并发：两份同时在跑", WaitFor(() => RunningActions.Count == 2));

        var snapshot = RunCoordinator.Snapshot();
        Check("并发：runId 各是各的", snapshot.Select(x => x.RunId).Distinct().Count() == 2);
        Check("并发：动作各是各的", snapshot.Select(x => x.ActionId).Distinct().Count() == 2);
        Check("并发：托盘提示带个数", TrayMenu.TooltipText().Contains("2 个动作", StringComparison.Ordinal),
            TrayMenu.TooltipText());

        RunCoordinator.CancelAll();
        Check("并发：全停后清空", WaitFor(() => RunningActions.Count == 0, 3000));
    }

    private static void ConcurrentSameAction()
    {
        AppState.ActionRun = new ActionRunConfig(ActionRunMode.concurrent, MaxConcurrent: 4, MaxQueued: 4);

        ActionDto x = Make("同动作", 800);
        x.Program!.AllowMultipleInstances = true;   // 开启「允许动作并发多实例」才并发
        Check("同动作：第一份开跑", Submit(x) == RunSubmission.Started);
        Check("同动作：开启开关后第二份也开跑", Submit(x) == RunSubmission.Started);
        Check("同动作：两份并存",
            WaitFor(() => RunningActions.Count == 2 && RunningActions.CountOf(x.Id) == 2));

        var labels = RunCoordinator.Snapshot()
            .Where(s => s.ActionId == x.Id)
            .Select(s => s.Label)
            .ToList();
        Check("同动作：第二份标 #2", labels.Any(l => l.EndsWith("#2", StringComparison.Ordinal)),
            string.Join(" / ", labels));

        RunCoordinator.CancelAll();
        Check("同动作：全停后清空", WaitFor(() => RunningActions.Count == 0, 3000));
    }

    /// <summary>默认单实例：运行中 / 排队中拒绝，开关后的档位行为、常驻与试运行规则。</summary>
    private static void SingleInstanceDefault()
    {
        // 默认（allowMultipleInstances=false）：并发档同动作第二次直接拒，不排队、不生成第二份。
        AppState.ActionRun = new ActionRunConfig(ActionRunMode.concurrent, MaxConcurrent: 4, MaxQueued: 4);
        ActionDto a = Make("默认单实例", 800);
        Check("默认单实例：第一份开跑", Submit(a) == RunSubmission.Started);
        Check("默认单实例：第二份被单实例拒绝", Submit(a) == RunSubmission.SingleInstance);
        Check("默认单实例：仍只有一份", WaitFor(() => RunningActions.Count == 1)
                                      && RunningActions.CountOf(a.Id) == 1 && RunQueue.Count == 0);

        // 试运行规则不变：开关不作用于试运行，有运行就拒。
        Check("试运行规则：默认单实例动作在跑时试运行被拒",
            !AutomationRunner.TryRunProgram("默认单实例旁试运行", FakeProgram(50), null, null, null));
        RunCoordinator.CancelAll();
        Check("默认单实例：停止后清空", WaitFor(() => RunningActions.Count == 0, 3000));
        Check("默认单实例：停止后可再次开跑", Submit(a) == RunSubmission.Started);
        RunCoordinator.CancelAll();
        Check("默认单实例：再次停止清空", WaitFor(() => RunningActions.Count == 0, 3000));

        // 排队档：默认单实例不排队；开开关后第二次入队一次，第三次同动作去重。
        AppState.ActionRun = new ActionRunConfig(ActionRunMode.queue, MaxConcurrent: 1, MaxQueued: 4);
        ActionDto qDefault = Make("排队默认单实例", 700);
        Check("排队档默认单实例：第一份开跑", Submit(qDefault) == RunSubmission.Started);
        Check("排队档默认单实例：第二份被单实例拒绝而不是入队",
            Submit(qDefault) == RunSubmission.SingleInstance && RunQueue.Count == 0);
        RunCoordinator.CancelAll();
        Check("排队档默认单实例：停止后清空运行与队列",
            WaitFor(() => RunningActions.Count == 0 && RunQueue.Count == 0, 3000));

        ActionDto qAllow = Make("排队允许多实例", 700);
        qAllow.Program!.AllowMultipleInstances = true;
        Check("排队档开开关：第一份开跑", Submit(qAllow) == RunSubmission.Started);
        Check("排队档开开关：第二份入队", Submit(qAllow) == RunSubmission.Queued && RunQueue.Count == 1);
        Check("排队档开开关：第三份同动作去重", Submit(qAllow) == RunSubmission.AlreadyQueued
                                               && RunQueue.Count == 1);
        RunCoordinator.CancelAll();
        Check("排队档开开关：全停清空运行与队列",
            WaitFor(() => RunningActions.Count == 0 && RunQueue.Count == 0, 3000));

        // 独占 / 互操作档：即使开了开关也按全局档位拒绝（不是单实例错误码）。
        foreach (ActionRunMode mode in new[] { ActionRunMode.exclusive, ActionRunMode.interop })
        {
            AppState.ActionRun = new ActionRunConfig(mode, MaxConcurrent: 4, MaxQueued: 4);
            ActionDto g = Make("全局档" + mode, 300);
            g.Program!.AllowMultipleInstances = true;
            Check($"{mode}：开开关第一份开跑", Submit(g) == RunSubmission.Started);
            Check($"{mode}：开开关第二份仍按全局拒绝", Submit(g) == RunSubmission.Rejected);
            RunCoordinator.CancelAll();
            WaitFor(() => RunningActions.Count == 0, 3000);
        }

        // 常驻固定单实例：即使模型里同时写了 allowMultipleInstances=true，重复启动仍走常驻拒绝。
        AppState.ActionRun = new ActionRunConfig(ActionRunMode.concurrent, MaxConcurrent: 4, MaxQueued: 4);
        ActionDto resident = Make("常驻多实例开关", 3000);
        resident.Program!.Resident = true;
        resident.Program.AllowMultipleInstances = true;
        Check("常驻固定单实例：开跑", Submit(resident) == RunSubmission.Started);
        Check("常驻固定单实例：已登记", WaitFor(() => ResidentActions.Count == 1));
        Check("常驻固定单实例：重复提交按常驻拒绝而非新开", Submit(resident) == RunSubmission.Rejected
                                                       && ResidentActions.Count == 1);
        Check("常驻固定单实例：不进普通注册表", RunningActions.Count == 0);
        RunCoordinator.CancelAll();
        Check("常驻固定单实例：停止清空", WaitFor(() => ResidentActions.Count == 0, 3000));

        // Child 子运行不受单实例约束：父动作默认单实例（false），并行分支复用父 ActionId 仍照常跑。
        ActionProgram parentProgram = new() { Name = "子运行单实例-" + Tag };
        var parallel = new Step { Unit = "flow.parallel" };
        parallel.In["wait"] = StepArg.FromText("all");
        var branch = new ParallelBranch { Name = "支" };
        branch.Steps.Add(DelayStep(80));
        parallel.Branches.Add(branch);
        parentProgram.Steps.Add(parallel);
        ActionRunResult? childResult = RunToEnd("子运行单实例", parentProgram);
        Check("Child 不受单实例限制：并行分支照常跑完", childResult?.Ok == true, childResult?.Error);
    }

    private static void ChildRuns()
    {
        AppState.ActionRun = new ActionRunConfig(ActionRunMode.concurrent, MaxConcurrent: 4, MaxQueued: 4);

        ActionDto child = Make("子运行", 400);
        var parent = new ActionDto
        {
            Id = $"smoke-{Tag}-父运行",
            Name = $"父运行-{Tag}",
        };

        var program = new ActionProgram { Name = parent.Name };
        program.Variables.Add(new VariableDef { Key = "subRunId", Type = ValueKind.text });

        var start = new Step { Unit = "run.start" };
        start.In["action"] = StepArg.FromText(child.Id);
        start.Out["runId"] = "subRunId";
        program.Steps.Add(start);

        var wait = new Step { Unit = "run.wait" };
        wait.In["run"] = StepArg.FromVar("subRunId");
        wait.In["waitMs"] = StepArg.FromNumber(-1);
        program.Steps.Add(wait);

        parent.Program = program;
        ActionRegistry.Register(parent);

        Check("子运行：父动作开跑", Submit(parent) == RunSubmission.Started);
        Check("子运行：父等子结束后收尾", WaitFor(() => RunningActions.Count == 0, 6000));

        bool childInHistory = RunHistory.Load().Any(r =>
            r.Action.Contains("子运行-" + Tag, StringComparison.Ordinal));
        Check("子运行：子运行不写运行历史", !childInHistory);

        RunCoordinator.CancelAll();
        Check("子运行：全停后清空", WaitFor(() => RunningActions.Count == 0, 3000));
    }

    /// <summary>
    /// 脚本动作 ↔ 组合动作：脚本用 <c>lt.Actions.Call</c> 调组合，组合用 <c>run.start / run.wait</c> 调脚本；
    /// 两个互相调用时，调用链检查必须拒绝，不能无限递归。
    /// </summary>
    private static void ScriptActionInterop()
    {
        AppState.ActionRun = new ActionRunConfig(ActionRunMode.concurrent, MaxConcurrent: 4, MaxQueued: 4);

        // 组合 C1：data.calc 2 + 3 → out（声明为输出）。
        var combo = new ActionDto { Id = $"smoke-{Tag}-组合", Name = $"组合-{Tag}" };
        var comboProgram = new ActionProgram { Name = combo.Name };
        comboProgram.Variables.Add(new VariableDef
        {
            Key = "out", Type = ValueKind.text, Direction = VariableDirection.output,
        });
        var calc = Step.Of("data.calc").WithText("operation", "add")
            .With("a", StepArg.FromNumber(2)).With("b", StepArg.FromNumber(3));
        calc.Out["text"] = "out";
        comboProgram.Steps.Add(calc);
        combo.Program = comboProgram;
        ActionRegistry.Register(combo);

        // 脚本 S1：调组合，拿组合声明的输出。
        var script = new ActionDto { Id = $"smoke-{Tag}-脚本", Name = $"脚本-{Tag}" };
        var scriptProgram = new ActionProgram { Name = script.Name };
        scriptProgram.Variables.Add(new VariableDef
        {
            Key = "answer", Type = ValueKind.text, Direction = VariableDirection.output,
        });
        var scriptStep = new Step { Unit = "script.action" };
        scriptStep.In["permission"] = StepArg.FromText("inherit");
        scriptStep.In["source"] = StepArg.FromText($$"""
            string Main()
            {
                var r = lt.Actions.Call("{{combo.Name}}");
                if (!r.Done || r.State != "done") throw new System.Exception(r.Error);
                return r.Outputs["out"].AsText();
            }
            """);
        scriptStep.Out["value"] = "answer";
        scriptProgram.Steps.Add(scriptStep);
        script.Program = scriptProgram;
        ActionRegistry.Register(script);

        ActionRunResult? scriptResult = RunActionToEnd(script);
        Check("脚本调组合：成功", scriptResult?.Ok == true, scriptResult?.Error);
        Check("脚本调组合：输出 5", Var(scriptResult, "answer") == "5", Var(scriptResult, "answer"));

        // lt.Actions.CallSub：脚本按唯一标题调动作内子动作。
        var subHost = new ActionDto { Id = $"smoke-{Tag}-CallSub", Name = $"CallSub-{Tag}" };
        var subProgram = new ActionProgram { Name = subHost.Name };
        subProgram.Variables.Add(new VariableDef
        {
            Key = "subAnswer", Type = ValueKind.text, Direction = VariableDirection.output,
        });
        var local = new SubActionDef { Id = "local-call", Name = $"本地子动作-{Tag}" };
        local.Variables.Add(new VariableDef
        {
            Key = "y", Type = ValueKind.text, Direction = VariableDirection.output,
        });
        local.Steps.Add(Step.Of("flow.set").WithText("name", "y").WithText("value", "called"));
        subProgram.SubActions.Add(local);
        var callSubStep = new Step { Unit = "script.action" };
        callSubStep.In["permission"] = StepArg.FromText("inherit");
        callSubStep.In["source"] = StepArg.FromText($$"""
            string Main()
            {
                var r = lt.Actions.CallSub("{{local.Name}}");
                return r["y"].AsText();
            }
            """);
        callSubStep.Out["value"] = "subAnswer";
        subProgram.Steps.Add(callSubStep);
        subHost.Program = subProgram;
        ActionRegistry.Register(subHost);

        ActionRunResult? subResult = RunActionToEnd(subHost);
        Check("lt.Actions.CallSub：成功", subResult?.Ok == true, subResult?.Error);
        Check("lt.Actions.CallSub：输出 called", Var(subResult, "subAnswer") == "called", Var(subResult, "subAnswer"));

        // 脚本 S2：只返回一个值，供组合 C2 通过 run.start / run.wait 取回。
        var leaf = new ActionDto { Id = $"smoke-{Tag}-叶子", Name = $"脚本叶子-{Tag}" };
        var leafProgram = new ActionProgram { Name = leaf.Name };
        leafProgram.Variables.Add(new VariableDef
        {
            Key = "answer", Type = ValueKind.text, Direction = VariableDirection.output,
        });
        var leafStep = new Step { Unit = "script.action" };
        leafStep.In["permission"] = StepArg.FromText("inherit");
        leafStep.In["source"] = StepArg.FromText("string Main() { return \"42\"; }");
        leafStep.Out["value"] = "answer";
        leafProgram.Steps.Add(leafStep);
        leaf.Program = leafProgram;
        ActionRegistry.Register(leaf);

        var parent = new ActionDto { Id = $"smoke-{Tag}-父组合", Name = $"父组合-{Tag}" };
        var parentProgram = new ActionProgram { Name = parent.Name };
        parentProgram.Variables.Add(new VariableDef { Key = "subRunId", Type = ValueKind.text });
        parentProgram.Variables.Add(new VariableDef { Key = "childOut", Type = ValueKind.@object });
        var start = new Step { Unit = "run.start" };
        start.In["action"] = StepArg.FromText(leaf.Name);
        start.Out["runId"] = "subRunId";
        parentProgram.Steps.Add(start);
        var wait = new Step { Unit = "run.wait" };
        wait.In["run"] = StepArg.FromVar("subRunId");
        wait.In["waitMs"] = StepArg.FromNumber(-1);
        wait.Out["outputs"] = "childOut";
        parentProgram.Steps.Add(wait);
        parent.Program = parentProgram;
        ActionRegistry.Register(parent);

        ActionRunResult? parentResult = RunActionToEnd(parent);
        string childAnswer = "";
        if (parentResult != null && parentResult.Variables.TryGetValue("childOut", out Value? child) &&
            child != null && child.Members.TryGetValue("answer", out Value? answer) && answer != null)
            childAnswer = answer.AsText();
        Check("组合调脚本：成功", parentResult?.Ok == true, parentResult?.Error);
        Check("组合调脚本：拿到 42", childAnswer == "42", childAnswer);

        // 成环：组合 C3 的 run.start 指向脚本 S3，S3 又用 lt.Actions.Call 调 C3。
        var loopCombo = new ActionDto { Id = $"smoke-{Tag}-循环组合", Name = $"循环组合-{Tag}" };
        var loopProgram = new ActionProgram { Name = loopCombo.Name };
        loopProgram.Variables.Add(new VariableDef { Key = "loopRunId", Type = ValueKind.text });
        var loopStart = new Step { Unit = "run.start" };
        loopStart.In["action"] = StepArg.FromText($"脚本循环-{Tag}");
        loopStart.Out["runId"] = "loopRunId";
        loopProgram.Steps.Add(loopStart);
        var loopWait = new Step { Unit = "run.wait" };
        loopWait.In["run"] = StepArg.FromVar("loopRunId");
        loopWait.In["waitMs"] = StepArg.FromNumber(-1);
        loopProgram.Steps.Add(loopWait);
        loopCombo.Program = loopProgram;
        ActionRegistry.Register(loopCombo);

        var loopScript = new ActionDto { Id = $"smoke-{Tag}-循环脚本", Name = $"脚本循环-{Tag}" };
        var loopScriptProgram = new ActionProgram { Name = loopScript.Name };
        var loopStep = new Step { Unit = "script.action" };
        loopStep.In["permission"] = StepArg.FromText("inherit");
        loopStep.In["source"] = StepArg.FromText($$"""
            string Main()
            {
                var r = lt.Actions.Call("{{loopCombo.Name}}");
                if (!r.Done || r.State != "done") throw new System.Exception(r.Error);
                return "should not run";
            }
            """);
        loopScriptProgram.Steps.Add(loopStep);
        loopScript.Program = loopScriptProgram;
        ActionRegistry.Register(loopScript);

        ActionRunResult? loopResult = RunActionToEnd(loopScript);
        Check("脚本 ↔ 组合成环：被拒", loopResult?.Ok == false, loopResult?.Error);
        Check("成环错误说明调用链",
            (loopResult?.Error ?? "").Contains("调用链", StringComparison.Ordinal) ||
            (loopResult?.Error ?? "").Contains("递归", StringComparison.Ordinal),
            loopResult?.Error);

        RunCoordinator.CancelAll();
        WaitFor(() => RunningActions.Count == 0, 3000);
    }

    /// <summary>sub.run 的标题寻址：输入写子动作名称（不是 Id）也能调用，同名多个要拒绝。</summary>
    private static void SubActionTitleAddressing()
    {
        var host = new ActionDto { Id = $"smoke-{Tag}-子动作宿主", Name = $"子动作宿主-{Tag}" };
        var program = new ActionProgram { Name = host.Name };
        program.Variables.Add(new VariableDef
        {
            Key = "out", Type = ValueKind.text, Direction = VariableDirection.output,
        });

        var sub = new SubActionDef { Id = "local-sub", Name = $"本地子动作-{Tag}" };
        sub.Variables.Add(new VariableDef
        {
            Key = "y", Type = ValueKind.text, Direction = VariableDirection.output,
        });
        var set = new Step { Unit = "flow.set" };
        set.In["name"] = StepArg.FromText("y");
        set.In["value"] = StepArg.FromText("done");
        sub.Steps.Add(set);
        program.SubActions.Add(sub);

        var run = new Step { Unit = "sub.run" };
        run.In["subAction"] = StepArg.FromText(sub.Name);
        run.Out["y"] = "out";
        program.Steps.Add(run);
        host.Program = program;
        ActionRegistry.Register(host);

        ActionRunResult? result = RunActionToEnd(host);
        Check("sub.run 标题寻址：成功", result?.Ok == true, result?.Error);
        Check("sub.run 标题寻址：输出回写", Var(result, "out") == "done", Var(result, "out"));
    }

    private static ActionRunResult? RunActionToEnd(ActionDto action)
    {
        ActionRunResult? captured = null;
        RunSubmission submission = RunCoordinator.Submit(new RunJob
        {
            Program = action.Program!,
            Name = action.Name,
            ActionId = action.Id,
            Notify = false,
            RecordHistory = false,
            WriteFailureReport = false,
            Completed = result => captured = result,
        });

        if (submission != RunSubmission.Started) return captured;
        WaitFor(() => captured != null && RunningActions.Count == 0, 10000);
        return captured;
    }

    private static void ParallelBranches()
    {
        AppState.ActionRun = new ActionRunConfig(ActionRunMode.concurrent, MaxConcurrent: 4, MaxQueued: 4);

        // ---- 两支各睡 1s：并发的总耗时应该明显小于 2s；每支的输出经 out 合并回父运行。 ----
        ActionProgram both = new() { Name = "并行-" + Tag };
        both.Variables.Add(new VariableDef { Key = "left", Type = ValueKind.text });
        both.Variables.Add(new VariableDef { Key = "right", Type = ValueKind.text });
        both.Variables.Add(new VariableDef { Key = "parallelState", Type = ValueKind.text });

        var parallel = new Step { Unit = "flow.parallel" };
        parallel.In["wait"] = StepArg.FromText("all");
        parallel.Out["state"] = "parallelState";

        var left = new ParallelBranch { Name = "左" };
        left.Steps.Add(DelayStep(1000));
        left.Steps.Add(SetStep("branchLeft", "L"));
        left.Out["left"] = "branchLeft";

        var right = new ParallelBranch { Name = "右" };
        right.Steps.Add(DelayStep(1000));
        right.Steps.Add(SetStep("branchRight", "R"));
        right.Out["right"] = "branchRight";

        parallel.Branches.Add(left);
        parallel.Branches.Add(right);
        both.Steps.Add(parallel);

        var watch = Stopwatch.StartNew();
        ActionRunResult? bothResult = RunToEnd("并行两支", both);
        watch.Stop();

        Check("并行：两支用时 < 1.9s（真的同时跑）", watch.ElapsedMilliseconds < 1900,
            $"{watch.ElapsedMilliseconds} ms");
        Check("并行：父运行正常结束", bothResult?.Ok == true, bothResult?.Error);
        Check("并行：收尾方式 = done", Var(bothResult, "parallelState") == "done",
            Var(bothResult, "parallelState"));
        Check("并行：左支输出合并回父变量", Var(bothResult, "left") == "L", Var(bothResult, "left"));
        Check("并行：右支输出合并回父变量", Var(bothResult, "right") == "R", Var(bothResult, "right"));

        // ---- 一支失败：另一支被取消，整组失败，别等它睡满 5s。 ----
        ActionProgram failing = new() { Name = "并行失败-" + Tag };
        var failParallel = new Step { Unit = "flow.parallel" };
        failParallel.In["wait"] = StepArg.FromText("all");

        var longBranch = new ParallelBranch { Name = "慢" };
        longBranch.Steps.Add(DelayStep(5000));
        var badBranch = new ParallelBranch { Name = "坏" };
        badBranch.Steps.Add(new Step { Unit = "flow.set" });

        failParallel.Branches.Add(longBranch);
        failParallel.Branches.Add(badBranch);
        failing.Steps.Add(failParallel);

        watch.Restart();
        ActionRunResult? failResult = RunToEnd("并行失败", failing);
        watch.Stop();

        Check("并行：一支失败 → 整组失败", failResult != null && !failResult.Ok, failResult?.Error);
        Check("并行：失败后停掉没跑完的支（< 2.5s）", watch.ElapsedMilliseconds < 2500,
            $"{watch.ElapsedMilliseconds} ms");
        Check("并行：错误指明是哪一支",
            failResult?.Error?.Contains("并行分支「坏」", StringComparison.Ordinal) == true,
            failResult?.Error);

        // ---- 超时：停未完成的支，state=timeout，不算步骤失败。 ----
        ActionProgram timed = new() { Name = "并行超时-" + Tag };
        timed.Variables.Add(new VariableDef { Key = "timeoutState", Type = ValueKind.text });
        var timeoutParallel = new Step { Unit = "flow.parallel" };
        timeoutParallel.In["wait"] = StepArg.FromText("all");
        timeoutParallel.In["timeoutMs"] = StepArg.FromNumber(300);
        timeoutParallel.Out["state"] = "timeoutState";
        var sleeper = new ParallelBranch { Name = "睡" };
        sleeper.Steps.Add(DelayStep(5000));
        timeoutParallel.Branches.Add(sleeper);
        timed.Steps.Add(timeoutParallel);

        watch.Restart();
        ActionRunResult? timeoutResult = RunToEnd("并行超时", timed);
        watch.Stop();

        Check("并行：超时按正常收场", timeoutResult?.Ok == true, timeoutResult?.Error);
        Check("并行：超时写 state=timeout", Var(timeoutResult, "timeoutState") == "timeout",
            Var(timeoutResult, "timeoutState"));
        Check("并行：超时立刻停（< 2s）", watch.ElapsedMilliseconds < 2000,
            $"{watch.ElapsedMilliseconds} ms");

        // ---- 非并发档：整组 precondition 失败，不启动任何一支。 ----
        AppState.ActionRun = new ActionRunConfig(ActionRunMode.exclusive);
        ActionProgram blocked = new() { Name = "并行独占-" + Tag };
        var blockedParallel = new Step { Unit = "flow.parallel" };
        var onlyBranch = new ParallelBranch { Name = "一" };
        onlyBranch.Steps.Add(DelayStep(10));
        blockedParallel.Branches.Add(onlyBranch);
        blocked.Steps.Add(blockedParallel);

        ActionRunResult? blockedResult = RunToEnd("并行独占", blocked);
        Check("并行：非并发档整组失败", blockedResult != null && !blockedResult.Ok);
        Check("并行：失败说明槽位 / 档位",
            blockedResult?.Error?.Contains("并发", StringComparison.Ordinal) == true,
            blockedResult?.Error);

        // ---- 分支里的控制信号：运行时也拦住。 ----
        AppState.ActionRun = new ActionRunConfig(ActionRunMode.concurrent, MaxConcurrent: 4, MaxQueued: 4);
        ActionProgram control = new() { Name = "并行控制-" + Tag };
        var controlParallel = new Step { Unit = "flow.parallel" };
        var breakBranch = new ParallelBranch { Name = "跳出" };
        breakBranch.Steps.Add(new Step { Unit = "flow.break" });
        controlParallel.Branches.Add(breakBranch);
        control.Steps.Add(controlParallel);

        ActionRunResult? controlResult = RunToEnd("并行控制", control);
        Check("并行：分支里的「跳出」被拦", controlResult != null && !controlResult.Ok);
        Check("并行：拦截说明不能用",
            controlResult?.Error?.Contains("不能用", StringComparison.Ordinal) == true,
            controlResult?.Error);

        RunCoordinator.CancelAll();
        Check("并行：收尾清空", WaitFor(() => RunningActions.Count == 0, 5000));
    }

    /// <summary>提交一个临时动作并等它结束，拿回结果（不走动作库）。</summary>
    private static ActionRunResult? RunToEnd(string label, ActionProgram program)
    {
        ActionRunResult? captured = null;
        RunSubmission submission = RunCoordinator.Submit(new RunJob
        {
            Program = program,
            Name = $"{label}-{Tag}",
            ActionId = $"smoke-{Tag}-{label}",
            Notify = false,
            RecordHistory = false,
            WriteFailureReport = false,
            Completed = result => captured = result,
        });

        if (submission != RunSubmission.Started) return captured;
        // 回调在注册表摘除之前触发；多等一下，别让下一段撞上上一份还没腾出的槽位。
        WaitFor(() => captured != null && RunningActions.Count == 0, 8000);
        return captured;
    }

    private static Step DelayStep(int ms) =>
        Step.Of("flow.delay").With("ms", StepArg.FromNumber(ms));

    private static Step SetStep(string name, string value) =>
        Step.Of("flow.set").WithText("name", name).WithText("value", value);

    private static string Var(ActionRunResult? result, string key) =>
        result != null && result.Variables.TryGetValue(key, out Value? value) ? value.AsText() : "";

    private static void QueueAndDedupe()
    {
        AppState.ActionRun = new ActionRunConfig(ActionRunMode.queue, MaxConcurrent: 1, MaxQueued: 4);

        ActionDto a = Make("排队A", 700);
        ActionDto b = Make("排队B", 150);
        b.Program!.AllowMultipleInstances = true;   // 同动作重复排队去重需要先允许并发多实例

        Check("排队：A 开跑", Submit(a) == RunSubmission.Started);
        Check("排队：B 入队", Submit(b) == RunSubmission.Queued);
        Check("排队：队列里有 1 条", WaitFor(() => RunQueue.Count == 1));

        Check("排队：B 再按不重复入队",
            Submit(b) == RunSubmission.AlreadyQueued && RunQueue.Count == 1);

        Check("排队：A 结束后 B 自动跑完",
            WaitFor(() => RunningActions.Count == 0 && RunQueue.Count == 0, 6000));
    }

    private static void CancelOne()
    {
        AppState.ActionRun = new ActionRunConfig(ActionRunMode.concurrent, MaxConcurrent: 4, MaxQueued: 4);

        ActionDto a = Make("停A", 1500);
        ActionDto b = Make("停B", 1500);

        Submit(a);
        Submit(b);
        Check("停一个：两份都在跑", WaitFor(() => RunningActions.Count == 2));

        ActionRunSession? first = RunCoordinator.Snapshot().FirstOrDefault(s => s.ActionId == a.Id);
        Check("停一个：找得到 A", first != null);
        if (first != null) RunCoordinator.Cancel(first.RunId);

        Check("停一个：A 退出、B 还在",
            WaitFor(() => RunningActions.Count == 1
                          && RunCoordinator.Snapshot()[0].ActionId == b.Id, 3000));

        RunCoordinator.CancelAll();
        Check("停一个：最后全停", WaitFor(() => RunningActions.Count == 0, 3000));
    }

    private static void TrialRun()
    {
        AppState.ActionRun = new ActionRunConfig(ActionRunMode.queue, MaxConcurrent: 1, MaxQueued: 4);

        ActionDto a = Make("试运行占用", 800);
        Submit(a);
        WaitFor(() => RunningActions.Count == 1);

        bool busy = AutomationRunner.TryRunProgram("试运行忙碌", FakeProgram(100), null, null, null);
        Check("试运行：忙碌直接拒", !busy);

        RunCoordinator.CancelAll();
        WaitFor(() => RunningActions.Count == 0, 3000);

        bool idle = AutomationRunner.TryRunProgram("试运行空闲", FakeProgram(100), null, null, null);
        Check("试运行：空闲能跑", idle);
        Check("试运行：跑完", WaitFor(() => RunningActions.Count == 0, 3000));
    }

    private static void Resident()
    {
        AppState.ActionRun = new ActionRunConfig(ActionRunMode.concurrent, MaxConcurrent: 4, MaxQueued: 4);

        ActionDto monitor = Make("常驻监控", 5000);
        monitor.Program!.Resident = true;

        Check("常驻：开跑", Submit(monitor) == RunSubmission.Started);
        Check("常驻：单独登记", WaitFor(() => ResidentActions.Count == 1));
        Check("常驻：不占普通注册表", RunningActions.Count == 0);
        Check("常驻：快照合并", RunCoordinator.SnapshotAll().Any(s => s.Resident),
            $"共 {RunCoordinator.SnapshotAll().Count} 份");
        Check("常驻：托盘提示带常驻",
            TrayMenu.TooltipText().Contains("常驻", StringComparison.Ordinal), TrayMenu.TooltipText());

        Check("常驻：重复启动被拒", Submit(monitor) == RunSubmission.Rejected);
        Check("常驻：停止热键认得出",
            AutomationRunner.IsAnyRunning && !AutomationRunner.IsRunning,
            $"any={AutomationRunner.IsAnyRunning} normal={AutomationRunner.IsRunning}");

        bool trial = AutomationRunner.TryRunProgram("常驻旁的试运行", FakeProgram(100), null, null, null);
        Check("常驻：试运行被拒（输入会互相干扰）", !trial);
        Check("常驻：被拒后普通注册表仍空", RunningActions.Count == 0);

        ActionDto viaTrigger = Make("常驻旁的事件", 200);
        Check("常驻：普通自动触发照常开",
            RunCoordinator.SubmitAction(viaTrigger, 0, 0, null, RunSource.Trigger) == RunSubmission.Started);
        Check("常驻：普通触发也会跑完", WaitFor(() => RunningActions.Count == 0, 3000));

        ActionDto normal = Make("常驻旁的普通", 1500);
        Check("常驻：普通运行照常开", Submit(normal) == RunSubmission.Started);
        Check("常驻：两份并存",
            WaitFor(() => RunningActions.Count == 1 && ResidentActions.Count == 1));

        AutomationRunner.Stop();
        Check("停止热键：普通与常驻都停",
            WaitFor(() => RunningActions.Count == 0 && ResidentActions.Count == 0, 5000));

        // 两套停止键：普通键只停普通（含队列），常驻键只停常驻。
        ActionDto residentOnly = Make("只停常驻", 5000);
        residentOnly.Program!.Resident = true;
        Check("停止拆分：常驻开跑", Submit(residentOnly) == RunSubmission.Started);
        Check("停止拆分：常驻已登记", WaitFor(() => ResidentActions.Count == 1));

        ActionDto normalOnly = Make("只停普通", 5000);
        Check("停止拆分：普通开跑", Submit(normalOnly) == RunSubmission.Started);
        Check("停止拆分：两份并存",
            WaitFor(() => RunningActions.Count == 1 && ResidentActions.Count == 1));

        AutomationRunner.StopNormal();
        Check("普通停止键：普通停了、常驻还在",
            WaitFor(() => RunningActions.Count == 0 && ResidentActions.Count == 1, 5000),
            $"normal={RunningActions.Count} resident={ResidentActions.Count}");

        AutomationRunner.StopResident();
        Check("常驻停止键：常驻也停了",
            WaitFor(() => ResidentActions.Count == 0, 5000), $"resident={ResidentActions.Count}");

        ActionDto triggered = Make("常驻触发", 100);
        triggered.Program!.Resident = true;
        Check("常驻：事件 / 定时触发被拒",
            RunCoordinator.SubmitAction(triggered, 0, 0, null, RunSource.Trigger) == RunSubmission.Rejected);

        ActionDto startup = Make("启动常驻", 100);
        startup.Program!.Resident = true;
        Check("常驻：启动后触发允许",
            RunCoordinator.SubmitAction(startup, 0, 0, null, RunSource.Trigger, allowResident: true)
                == RunSubmission.Started);
        Check("常驻：启动后触发跑完", WaitFor(() => ResidentActions.Count == 0, 3000));

        RunCoordinator.CancelAll();
        Check("全部停止：常驻也停", WaitFor(() => ResidentActions.Count == 0, 5000));

        // 再次运行策略：ignore / action / 失效目标回落 / AllowResident 静默跳过。
        ActionDto quiet = Make("再次忽略", 5000);
        quiet.Program!.Resident = true;
        quiet.Program.OnRepeat = ResidentRepeat.ignore;
        Check("再次运行：ignore 开跑", Submit(quiet) == RunSubmission.Started);
        Check("再次运行：ignore 已登记", WaitFor(() => ResidentActions.Count == 1));
        Check("再次运行：ignore 重复被拒", Submit(quiet) == RunSubmission.Rejected);
        Thread.Sleep(120);
        Check("再次运行：ignore 不新建运行", RunningActions.Count == 0 && ResidentActions.Count == 1,
            $"normal={RunningActions.Count} resident={ResidentActions.Count}");
        RunCoordinator.CancelResident();
        Check("再次运行：ignore 停止后清空", WaitFor(() => ResidentActions.Count == 0, 3000));

        ActionDto target = Make("设置目标", 600);
        ActionDto opener = Make("再次打开", 5000);
        opener.Program!.Resident = true;
        opener.Program.OnRepeat = ResidentRepeat.action;
        opener.Program.OnRepeatAction = target.Id;
        Check("再次运行：action 常驻开跑", Submit(opener) == RunSubmission.Started);
        Check("再次运行：action 常驻已登记", WaitFor(() => ResidentActions.Count == 1));
        Check("再次运行：action 重复提交返回拒绝", Submit(opener) == RunSubmission.Rejected);
        Check("再次运行：action 启动目标普通动作且来源再次触发",
            WaitFor(() => RunningActions.Snapshot().Any(s => s.ActionId == target.Id && s.Source == RunSource.Repeat), 2000),
            string.Join(",", RunningActions.Snapshot().Select(s => s.ActionId + "/" + s.Source)));
        Check("再次运行：常驻仍只有一份",
            ResidentActions.Count == 1 && ResidentActions.Snapshot().Count(s => s.ActionId == opener.Id) == 1);
        Check("再次运行：AllowResident 重复静默跳过（不跑目标）",
            RunCoordinator.SubmitAction(opener, 0, 0, null, RunSource.Trigger, allowResident: true) == RunSubmission.Rejected);
        Check("再次运行：目标跑完、常驻还在",
            WaitFor(() => RunningActions.Count == 0, 3000) && ResidentActions.Count == 1);
        RunCoordinator.CancelAll();
        Check("再次运行：action 停止后清空", WaitFor(() => ResidentActions.Count == 0, 3000));

        ActionDto dangling = Make("再次悬空", 5000);
        dangling.Program!.Resident = true;
        dangling.Program.OnRepeat = ResidentRepeat.action;
        dangling.Program.OnRepeatAction = "no-such-target-" + Tag;
        Check("再次运行：悬空目标常驻开跑", Submit(dangling) == RunSubmission.Started);
        Check("再次运行：悬空目标已登记", WaitFor(() => ResidentActions.Count == 1));
        Check("再次运行：悬空目标重复被拒并回落", Submit(dangling) == RunSubmission.Rejected);
        Thread.Sleep(120);
        Check("再次运行：悬空目标不启动任何普通动作", RunningActions.Count == 0 && ResidentActions.Count == 1);
        RunCoordinator.CancelResident();
        Check("再次运行：悬空目标停止后清空", WaitFor(() => ResidentActions.Count == 0, 3000));

        ActionDto target2 = Make("变常驻目标", 300);
        ActionDto pointer = Make("再次变常驻", 5000);
        pointer.Program!.Resident = true;
        pointer.Program.OnRepeat = ResidentRepeat.action;
        pointer.Program.OnRepeatAction = target2.Id;
        Check("再次运行：变常驻用例开跑", Submit(pointer) == RunSubmission.Started);
        Check("再次运行：变常驻用例已登记", WaitFor(() => ResidentActions.Count == 1));
        target2.Program!.Resident = true; // 目标后来被改成常驻：重复提交要回落提示、不跑目标
        Check("再次运行：目标变常驻时重复被拒", Submit(pointer) == RunSubmission.Rejected);
        Thread.Sleep(120);
        Check("再次运行：目标变常驻时不启动目标", RunningActions.Count == 0 && ResidentActions.Count == 1);
        RunCoordinator.CancelAll();
        Check("再次运行：变常驻用例停止后清空", WaitFor(() => ResidentActions.Count == 0, 3000));
    }

    private static void Supervised()
    {
        AppState.ActionRun = new ActionRunConfig(ActionRunMode.concurrent, MaxConcurrent: 4, MaxQueued: 4);

        var action = new ActionDto
        {
            Id = $"smoke-{Tag}-值守",
            Name = $"值守-{Tag}",
        };
        var program = new ActionProgram
        {
            Name = action.Name,
            Resident = true,
            Restart = RestartMode.always,
            RestartBackoffMs = 500,
        };
        var delay = new Step { Unit = "flow.delay" };
        delay.In["ms"] = StepArg.FromNumber(1200);
        program.Steps.Add(delay);
        action.Program = program;
        ActionRegistry.Register(action);

        Check("值守：首份常驻开跑", Submit(action) == RunSubmission.Started);
        Check("值守：记录已登记", WaitFor(() => JobSupervisor.IsSupervised(action.Id), 2000));

        Check("值守：结束后按退避自动重启",
            WaitFor(() => RunCoordinator.SnapshotAll()
                .Any(s => s.ActionId == action.Id && s.Source == RunSource.Supervisor), 7000));
        Check("值守：重启次数记为 1", JobSupervisor.Attempts(action.Id) >= 1,
            $"{JobSupervisor.Attempts(action.Id)}");
        Check("值守：状态写进 job-state.json",
            WaitFor(() => File.Exists(JobStateStore.FilePath)
                          && File.ReadAllText(JobStateStore.FilePath)
                              .Contains(action.Id, StringComparison.Ordinal), 3000));
        Check("值守：托盘提示带值守",
            TrayMenu.TooltipText().Contains("值守中", StringComparison.Ordinal), TrayMenu.TooltipText());

        RunCoordinator.CancelResident();
        Check("值守：用户停止后常驻清空", WaitFor(() => ResidentActions.Count == 0, 5000));
        Check("值守：用户停止后清掉记录",
            WaitFor(() => !JobSupervisor.IsSupervised(action.Id), 3000));

        Thread.Sleep(1200);
        Check("值守：用户停止后不再拉起",
            ResidentActions.Count == 0 && !JobSupervisor.IsSupervised(action.Id),
            $"resident={ResidentActions.Count}");
    }

    private static void StopAllClearsQueue()
    {
        AppState.ActionRun = new ActionRunConfig(ActionRunMode.queue, MaxConcurrent: 1, MaxQueued: 4);

        ActionDto a = Make("全停A", 1500);
        ActionDto b = Make("全停B", 300);

        Submit(a);
        Submit(b);
        Check("全停：B 已排队", WaitFor(() => RunQueue.Count == 1));

        int cancelled = RunCoordinator.CancelAll();
        Check("全停：停掉当前这个", cancelled >= 1);
        Check("全停：队列被清空", RunQueue.Count == 0);
        Check("全停：当前也退出", WaitFor(() => RunningActions.Count == 0, 3000));
    }

    private static void History()
    {
        var rows = RunHistory.Load()
            .Where(r => r.Action.Contains(Tag, StringComparison.Ordinal))
            .ToList();

        Check("运行历史：每次运行记一行", rows.Count >= 8, $"共 {rows.Count} 行");
        Check("运行历史：同名副本能区分", rows.Any(r => r.Action.Contains("#2", StringComparison.Ordinal)));
        Check("运行历史：来源正确", rows.All(r => r.Source is "panel" or "trigger" or "supervisor" or "repeat"),
            string.Join(",", rows.Select(r => r.Source).Distinct()));
        Check("运行历史：面板与触发都记",
            rows.Any(r => r.Source == "panel") && rows.Any(r => r.Source == "trigger"));
        Check("运行历史：再次运行策略的目标来源是再次触发",
            rows.Any(r => r.Source == "repeat" && r.Action.Contains("设置目标", StringComparison.Ordinal)),
            string.Join(",", rows.Select(r => r.Source + ":" + r.Action)));
    }

    // ============ 工具 ============

    private static ActionDto Make(string label, int delayMs)
    {
        var dto = new ActionDto
        {
            Id = $"smoke-{Tag}-{label}",
            Name = $"{label}-{Tag}",
        };

        ActionProgram program = FakeProgram(delayMs);
        dto.Program = program;

        ActionRegistry.Register(dto);
        return dto;
    }

    private static ActionProgram FakeProgram(int delayMs)
    {
        var program = new ActionProgram { Name = "smoke-" + Tag };
        var step = new Step { Unit = "flow.delay" };
        step.In["ms"] = StepArg.FromNumber(delayMs);
        program.Steps.Add(step);
        return program;
    }

    private static RunSubmission Submit(ActionDto action) =>
        RunCoordinator.SubmitAction(action, 0, 0, null, RunSource.Panel);

    private static bool WaitFor(Func<bool> condition, int timeoutMs = 4000)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (condition()) return true;
            Thread.Sleep(20);
        }
        return condition();
    }

    private static void Check(string what, bool ok, string? detail = null)
    {
        if (ok)
        {
            _pass++;
            Console.WriteLine($"ok   {what}");
            return;
        }

        _fail++;
        Console.WriteLine($"FAIL {what}{(detail == null ? "" : " · " + detail)}");
    }
}
