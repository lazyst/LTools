using System;
using System.Collections.Generic;
using System.Linq;
using LTools.Core.Actions;
using LTools.Core.Running;

namespace LTools.Core.SelfTest;

/// <summary>
/// 并行分支的纯逻辑：模型 / 定位 / 子步骤归属 / 步骤文本 / 静态校验 / 试运行 / 预算与路径前缀。
/// 真并发运行靠 <c>tests/RunConcurrencySmoke</c> 的并行段。
/// </summary>
internal static class ParallelSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("parallel", "模型：分支随 Clone / 遍历走，路径与步号一致", Model));
        cases.Add(new("parallel", "子步骤归属：branches 只给并行，别的列表要报错", Body));
        cases.Add(new("parallel", "步骤文本：分支往返保真，错写法给出行号", Text));
        cases.Add(new("parallel", "对话框：输出映射认 =、->、→ 三种写法", OutLines));
        cases.Add(new("parallel", "静态校验：分支名 / 输出目标 / 控制信号 / 等待方式", Validation));
        cases.Add(new("parallel", "静态校验：左边不是这一支写过的变量给提醒", OutWarning));
        cases.Add(new("parallel", "运行期：试运行不做并行", Trial));
        cases.Add(new("parallel", "预算：子运行继承剩余步数，常驻父不限", Budgets));
        cases.Add(new("parallel", "路径前缀：子运行的轨迹路径与位置标签对得上", PathPrefix));
    }

    // ============ 模型 ============

    private static void Model()
    {
        Step parallel = Step.Of("flow.parallel").WithText("wait", "all");
        var login = new ParallelBranch { Name = "登录" };
        login.Steps.Add(Step.Of("flow.delay").WithText("ms", "1"));
        login.Out["token"] = "tk";
        var waiting = new ParallelBranch { Name = "等待" };
        parallel.Branches.Add(login);
        parallel.Branches.Add(waiting);

        var program = new ActionProgram();
        program.Steps.Add(parallel);

        Step clone = parallel.Clone();
        Check.Equal(2, clone.Branches.Count, "克隆保留分支");
        Check.Equal("登录", clone.Branches[0].Name, "克隆保留分支名");
        Check.Equal("tk", clone.Branches[0].Out["token"], "克隆保留分支输出");
        Check.Equal(1, clone.Branches[0].Steps.Count, "克隆保留分支步骤");
        Check.True(!ReferenceEquals(clone.Branches[0].Steps[0], login.Steps[0]), "分支步骤是深拷贝");

        var walk = parallel.SelfAndDescendants().ToList();
        Check.Equal(2, walk.Count, "自身 + 分支里那一步（空分支不算）");
        Check.True(ReferenceEquals(walk[1], login.Steps[0]), "遍历顺序先分支步骤");

        var locations = StepLocator.Locate(program.Steps);
        Check.Equal(2, locations.Count, "定位器列出并行步骤与分支步骤");
        StepLocation branchStep = locations.Single(l => l.Path.Contains("/branches/", StringComparison.Ordinal));
        Check.Equal("/steps/0/branches/1/0", branchStep.Path, "分支路径用 1 基 /branches/N");
        Check.Equal(2, branchStep.Depth, "分支步骤比并行步骤深一层");
        Check.Equal("#2 · 分支「登录」 › 第 1 个", branchStep.Position.Display, "步号 + 分支链");

        var numbers = StepLocator.Numbers(program.Steps);
        Check.Equal(1, numbers[parallel], "并行步骤是第 1 步");
        Check.Equal(2, numbers[login.Steps[0]], "分支里的步骤接着编号");
    }

    // ============ 子步骤归属 ============

    private static void Body()
    {
        var ok = Step.Of("flow.parallel");
        ok.Branches.Add(new ParallelBranch { Name = "A" });
        Check.True(StepBody.Problem(ok) == null, "并行只带 branches 合法");

        var strayBody = Step.Of("flow.parallel");
        strayBody.Branches.Add(new ParallelBranch { Name = "A" });
        strayBody.Body.Add(Step.Of("flow.delay"));
        Check.Contains(StepBody.Problem(strayBody), "不认循环体", "并行下面的 body 要报出来");

        var strayThen = Step.Of("flow.parallel");
        strayThen.Branches.Add(new ParallelBranch { Name = "A" });
        strayThen.Then.Add(Step.Of("flow.delay"));
        Check.Contains(StepBody.Problem(strayThen), "不认循环体", "并行下面的 then 要报出来");

        var strayBranch = Step.Of("flow.delay");
        strayBranch.Branches.Add(new ParallelBranch { Name = "A" });
        Check.Contains(StepBody.Problem(strayBranch), "不带子步骤", "普通单元带 branches 要报出来");
    }

    // ============ 步骤文本 ============

    private static void Text()
    {
        Step parallel = Step.Of("flow.parallel")
            .WithText("wait", "any")
            .With("timeoutMs", StepArg.FromNumber(5000));
        parallel.Output("state", "parallelState");

        var login = new ParallelBranch { Name = "登录 窗口" };
        login.Steps.Add(Step.Of("flow.set").WithText("name", "token").WithText("value", "abc"));
        login.Out["token"] = "savedToken";

        var blank = new ParallelBranch { Name = "" };
        blank.Steps.Add(Step.Of("flow.delay").WithText("ms", "100"));
        blank.Out["token"] = "savedToken";

        parallel.Branches.Add(login);
        parallel.Branches.Add(blank);

        string text = StepText.Write(new[] { parallel });
        Check.Contains(text, "flow.parallel wait=\"any\" timeoutMs=5000", "头部按声明顺序写参数");
        Check.Contains(text, "branch \"登录 窗口\" out.token=savedToken", "分支名 JSON 引号 + out 映射");
        Check.Contains(text, "\n  branch out.token=savedToken\n", "空名分支写裸 branch + out 映射");

        Check.True(StepText.TryParse(text, out List<Step> back, out string? error), "分支文本能解析：" + error);
        Check.Equal(1, back.Count, "解析出一段");
        Step parsed = back[0];
        Check.Equal(2, parsed.Branches.Count, "解析出两支");
        Check.Equal("登录 窗口", parsed.Branches[0].Name, "带空格的分支名原样");
        Check.Equal("savedToken", parsed.Branches[0].Out["token"], "分支 out 原样");
        Check.Equal("flow.set", parsed.Branches[0].Steps[0].Unit, "分支步骤原样");
        Check.Equal("", parsed.Branches[1].Name, "空分支名原样");
        Check.Equal("savedToken", parsed.Branches[1].Out["token"], "空名分支的 out 也原样");
        Check.Equal(1, parsed.Branches[1].Steps.Count, "空名分支的步骤原样");
        Check.Equal(text, StepText.Write(back), "写 → 读 → 写稳定");

        var emptyTarget = new ParallelBranch { Name = "空目标" };
        emptyTarget.Out["token"] = "";
        Step withEmpty = Step.Of("flow.parallel");
        withEmpty.Branches.Add(emptyTarget);
        string emptyText = StepText.Write(new[] { withEmpty });
        Check.NotContains(emptyText, "out.token=", "空目标不写成 out.k=");
        Check.True(StepText.TryParse(emptyText, out _, out string? emptyError), "空目标的文本仍能解析" + emptyError);

        Check.False(StepText.TryParse("branch A", out _, out string? rootError), "顶层 branch 应报错");
        Check.Contains(rootError, "前面没有对应的「并行」步骤", rootError ?? "");

        Check.False(StepText.TryParse("flow.delay ms=1\n  branch A", out _, out string? underError),
            "顶层步骤下面写 branch 应报错");
        Check.Contains(underError, "前面没有对应的「并行」步骤", underError ?? "");

        Check.False(StepText.TryParse("flow.repeat count=1\n  branch A", out _, out string? repeatError),
            "循环下面写 branch 应报错");
        Check.Contains(repeatError, "没有并行分支", repeatError ?? "");

        Check.False(StepText.TryParse("flow.parallel wait=all\n  flow.delay ms=1", out _, out string? directError),
            "并行下面直接写步骤应报错");
        Check.Contains(directError, "要先写 branch", directError ?? "");

        Check.True(StepText.TryParse("flow.parallel wait=all\n  branch 登录\n    flow.delay ms=1",
            out List<Step> bare, out string? bareError), "裸词分支名能读：" + bareError);
        Check.Equal("登录", bare[0].Branches[0].Name, "裸词分支名原样");

        Check.False(StepText.TryParse("flow.parallel\n  branch A bogus", out _, out string? tokenError),
            "分支头里的多余词应报错");
        Check.Contains(tokenError, "只认 out.", tokenError ?? "");

        Check.False(StepText.TryParse("flow.parallel\n  branch A out.x", out _, out string? outError),
            "分支 out 没写等号应报错");
        Check.Contains(outError, "out.键=变量", outError ?? "");
    }

    // ============ 对话框解析 ============

    private static void OutLines()
    {
        foreach (string line in new[] { "a1 -> a", "a1 → a", "a1=a", "  a1  ->  a  " })
        {
            Check.True(ParallelBranchOut.TryParseLine(line, out string key, out string target),
                $"「{line}」能解析");
            Check.Equal("a1", key, $"「{line}」左边是分支变量");
            Check.Equal("a", target, $"「{line}」右边是父变量");
        }

        Check.Equal("a1 → a", ParallelBranchOut.Line("a1", "a"), "回显 / 行头用箭头");

        // 两侧留空、不写分隔符、一行写了两个分隔符：都按原提示报错。
        foreach (string bad in new[]
                 {
                     "", "a1", "a1 ->", "-> a", "=a", "a=",
                     "a1 -> a=b", "a1=b->c", "a1 -> a -> b", "a1 → → b",
                 })
        {
            Check.False(ParallelBranchOut.TryParseLine(bad, out _, out _), $"「{bad}」应报错");
        }
    }

    // ============ 静态校验 ============

    private static void Validation()
    {
        Step valid = Parallel(
            Branch("A", "token", "savedToken"),
            Branch("B", "count", "savedCount"));
        ActionValidationResult result = ActionValidator.Validate(Program(valid));
        Check.Equal(0, result.Errors, "合法分支不该报错：" + Describe(result));

        Step noBranches = Step.Of("flow.parallel");
        Check.True(HasError(noBranches, "至少要有一支"), "没有分支要报错");

        Step noName = Parallel(Branch("", "a", "x"));
        Check.True(HasError(noName, "要起个名字"), "分支名不能空");

        Step duplicateName = Parallel(Branch("A", "a", "x"), Branch("A", "b", "y"));
        Check.True(HasError(duplicateName, "重复"), "分支名不能重");

        Step duplicateTarget = Parallel(Branch("A", "a", "same"), Branch("B", "b", "same"));
        Check.True(HasError(duplicateTarget, "同时写"), "两支写同一个父变量要报错");

        Step control = Parallel(Branch("A", "a", "x"));
        control.Branches[0].Steps.Add(Step.Of("flow.stop"));
        Check.True(HasError(control, "并行分支里不能用"), "分支里的 flow.stop 要报错");

        Step badWait = Parallel(Branch("A", "a", "x"));
        badWait.In["wait"] = StepArg.FromText("sometimes");
        Check.True(HasError(badWait, "只能是 all / any"), "未知等待方式要报错");

        Step tooMany = Step.Of("flow.parallel");        for (int i = 0; i < RunLimits.MaxChildRunsPerParent + 1; i++)
            tooMany.Branches.Add(Branch("B" + i, "v" + i, "o" + i));
        Check.True(HasError(tooMany, "最多"), "超过并发上限的分支数要报错");
    }

    /// <summary>左边必须是这一支写过的变量；静态判不出来时整支跳过，避免误报。</summary>
    private static void OutWarning()
    {
        // 分支只跑 flow.delay，没写过 a1：warning，但仍是可运行。
        Step typo = Parallel(Branch("A", "a1", "savedToken"));
        ActionValidationResult result = ActionValidator.Validate(Program(typo));
        Check.Equal(0, result.Errors, "拼错的左边只是提醒：" + Describe(result));
        Check.True(HasWarning(typo, "不是这一支写过的变量"), "左边没写过的变量要警告");
        Check.True(HasWarning(typo, "不会带回"), "警告要说明不会带回值");
        Check.True(result.Ok, "warning 不改变 check.ok");

        // 这一支用「设置变量」写过 a1：不警告。
        Step setter = Parallel(Branch("A", "a1", "savedToken"));
        setter.Branches[0].Steps.Add(Step.Of("flow.set").WithText("name", "a1").WithText("value", "x"));
        Check.False(HasWarning(setter, "不是这一支写过的变量"), "flow.set 写过就不警告");

        // 这一支用 out 映射写过 a1：不警告。
        Step mapped = Parallel(Branch("A", "a1", "savedToken"));
        mapped.Branches[0].Steps.Add(Step.Of("state.set").WithText("key", "k").Output("value", "a1"));
        Check.False(HasWarning(mapped, "不是这一支写过的变量"), "out 映射写过就不警告");

        // 输出不可静态确定：脚本能按名字写任意变量，整支不判断。
        Step scripted = Parallel(Branch("A", "a1", "savedToken"));
        scripted.Branches[0].Steps.Add(Step.Of("script.ahk").WithText("code", "LT_Set(\"a1\", 1)"));
        Check.False(HasWarning(scripted, "不是这一支写过的变量"), "分支里有脚本时不判断左边");

        // 子动作调用的输出按被调用的子动作决定，同样跳过。
        Step subCall = Parallel(Branch("A", "a1", "savedToken"));
        subCall.Branches[0].Steps.Add(Step.Of("sub.run").WithText("subAction", "other"));
        Check.False(HasWarning(subCall, "不是这一支写过的变量"), "分支里调用子动作时不判断左边");
    }

    // ============ 运行期 ============

    private static void Trial()
    {
        Step parallel = Parallel(Branch("A", "a", "x"));
        var program = new ActionProgram { Name = "并行试运行" };
        program.Steps.Add(parallel);

        ActionRunResult result = new ActionEngine().Run(program, new ActionRunOptions { IsTrial = true });
        Check.False(result.Ok, "试运行里并行应失败");
        Check.Contains(result.Error, "试运行里不能开并行", result.Error ?? "");
    }

    // ============ 预算 ============

    private static void Budgets()
    {
        var program = new ActionProgram();
        program.Steps.Add(Step.Of("flow.delay").WithText("ms", "0"));

        var state = new ActionRunState(new ActionRunOptions { MaxSteps = 10 }, program);
        state.EnterStep();
        state.EnterStep();
        state.EnterStep();
        RunBudget left = state.RemainingBudget();
        Check.False(left.Unlimited, "普通运行不是不限");
        Check.Equal(7, left.RemainingSteps, "用掉 3 步还剩 7 步");

        var limited = new ActionRunState(new ActionRunOptions
        {
            Budget = new RunBudget { RemainingSteps = 2 },
        }, program);
        limited.EnterStep();
        limited.EnterStep();
        Check.Throws<ActionAbortedException>(() => limited.EnterStep(), "剩余步数用完要停");
        Check.Equal(0, limited.RemainingBudget().RemainingSteps, "预算不会算成负数");

        var unlimited = new ActionRunState(new ActionRunOptions
        {
            Budget = new RunBudget { Unlimited = true, RemainingSteps = 0 },
        }, program);
        for (int i = 0; i < 20; i++) unlimited.EnterStep();
        Check.True(unlimited.RemainingBudget().Unlimited, "常驻父交给分支的是「不限」");
        Check.Equal(int.MaxValue, unlimited.MaxLoopIterations, "不限预算时轮次也不限");
    }

    // ============ 路径前缀 ============

    private static void PathPrefix()
    {
        var traces = new List<StepTrace>();
        var program = new ActionProgram();
        program.Steps.Add(Step.Of("flow.delay").WithText("ms", "0"));

        var positions = new Dictionary<string, StepPosition>(StringComparer.Ordinal)
        {
            ["/steps/0/branches/1/0"] = new(7, "分支「A」 › 第 1 个"),
        };

        ActionRunResult result = new ActionEngine().Run(program, new ActionRunOptions
        {
            PathPrefix = "/steps/0/branches/1",
            StepPositions = positions,
            StepTrace = traces.Add,
        });

        Check.True(result.Ok, "带路径前缀也能跑：" + result.Error);
        Check.Equal(1, traces.Count, "收到一条轨迹");
        Check.Equal("/steps/0/branches/1/0", traces[0].Path, "轨迹路径带分支段");
        Check.Equal("#7 · 分支「A」 › 第 1 个", traces[0].Label, "标签取自父运行的位置表");
    }

    // ============ 工具 ============

    private static Step Parallel(params ParallelBranch[] branches)
    {
        Step step = Step.Of("flow.parallel").WithText("wait", "all");
        foreach (ParallelBranch branch in branches) step.Branches.Add(branch);
        return step;
    }

    private static ParallelBranch Branch(string name, string key, string target)
    {
        var branch = new ParallelBranch { Name = name };
        branch.Out[key] = target;
        branch.Steps.Add(Step.Of("flow.delay").WithText("ms", "0"));
        return branch;
    }

    private static ActionProgram Program(Step step)
    {
        var program = new ActionProgram();
        program.Variables.Add(new VariableDef { Key = "savedToken", Type = ValueKind.text });
        program.Variables.Add(new VariableDef { Key = "savedCount", Type = ValueKind.number });
        program.Steps.Add(step);
        return program;
    }

    private static bool HasError(Step step, string text)
    {
        ActionValidationResult result = ActionValidator.Validate(Program(step));
        return result.Issues.Any(i => i.Severity == IssueSeverity.error
            && i.Message.Contains(text, StringComparison.Ordinal));
    }

    private static bool HasWarning(Step step, string text)
    {
        ActionValidationResult result = ActionValidator.Validate(Program(step));
        return result.Issues.Any(i => i.Severity == IssueSeverity.warning
            && i.Message.Contains(text, StringComparison.Ordinal));
    }

    private static string Describe(ActionValidationResult result) =>
        string.Join(" | ", result.Issues.Select(i => $"{i.Severity} {i.Path} {i.Message}"));
}
