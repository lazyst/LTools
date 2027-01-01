using System;
using System.Collections.Generic;
using System.Linq;
using LTools.Core.Actions;
using LTools.Core.Running;
using LTools.Views;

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
        cases.Add(new("parallel", "变量写入：分支 out 写父变量（目标 = 键）", BranchWrites));
        cases.Add(new("parallel", "对话框：输出映射只认父变量 = 分支变量（=）", OutLines));
        cases.Add(new("parallel", "静态校验：分支名 / 输出目标 / 控制信号 / 等待方式", Validation));
        cases.Add(new("parallel", "静态校验：来源不是这一支写过的变量给提醒", OutWarning));
        cases.Add(new("parallel", "差异：分支输出按父 = 分支显示并按新方向对齐", Diff));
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
        login.Out["savedToken"] = "token";
        var waiting = new ParallelBranch { Name = "等待" };
        parallel.Branches.Add(login);
        parallel.Branches.Add(waiting);

        var program = new ActionProgram();
        program.Steps.Add(parallel);

        Step clone = parallel.Clone();
        Check.Equal(2, clone.Branches.Count, "克隆保留分支");
        Check.Equal("登录", clone.Branches[0].Name, "克隆保留分支名");
        Check.Equal("token", clone.Branches[0].Out["savedToken"], "克隆保留分支输出（父变量 = 分支变量）");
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
        login.Out["savedToken"] = "token";

        var blank = new ParallelBranch { Name = "" };
        blank.Steps.Add(Step.Of("flow.delay").WithText("ms", "100"));
        blank.Out["savedToken"] = "token";

        parallel.Branches.Add(login);
        parallel.Branches.Add(blank);

        string text = StepText.Write(new[] { parallel });
        Check.Contains(text, "flow.parallel wait=\"any\" timeoutMs=5000", "头部按声明顺序写参数");
        Check.Contains(text, "branch \"登录 窗口\" out.savedToken=token", "分支名 JSON 引号 + out 父变量=分支变量");
        Check.Contains(text, "\n  branch out.savedToken=token\n", "空名分支写裸 branch + out 父变量=分支变量");

        Check.True(StepText.TryParse(text, out List<Step> back, out string? error), "分支文本能解析：" + error);
        Check.Equal(1, back.Count, "解析出一段");
        Step parsed = back[0];
        Check.Equal(2, parsed.Branches.Count, "解析出两支");
        Check.Equal("登录 窗口", parsed.Branches[0].Name, "带空格的分支名原样");
        Check.Equal("token", parsed.Branches[0].Out["savedToken"], "分支 out 按父变量 = 分支变量原样");
        Check.Equal("flow.set", parsed.Branches[0].Steps[0].Unit, "分支步骤原样");
        Check.Equal("", parsed.Branches[1].Name, "空分支名原样");
        Check.Equal("token", parsed.Branches[1].Out["savedToken"], "空名分支的 out 也原样");
        Check.Equal(1, parsed.Branches[1].Steps.Count, "空名分支的步骤原样");
        Check.Equal(text, StepText.Write(back), "写 → 读 → 写稳定");

        var emptySource = new ParallelBranch { Name = "空来源" };
        emptySource.Out["savedToken"] = "";
        var emptyParent = new ParallelBranch { Name = "空父变量" };
        emptyParent.Out[""] = "token";
        Step withEmpty = Step.Of("flow.parallel");
        withEmpty.Branches.Add(emptySource);
        withEmpty.Branches.Add(emptyParent);
        string emptyText = StepText.Write(new[] { withEmpty });
        Check.NotContains(emptyText, "out.savedToken=", "空来源不写成 out.父变量=");
        Check.NotContains(emptyText, "out.=", "空父变量不写成 out.=分支变量");
        Check.True(StepText.TryParse(emptyText, out _, out string? emptyError), "空映射的文本仍能解析" + emptyError);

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
        Check.Contains(tokenError, "只认 out.父变量=分支变量", tokenError ?? "");

        Check.False(StepText.TryParse("flow.parallel\n  branch A out.x", out _, out string? outError),
            "分支 out 没写等号应报错");
        Check.Contains(outError, "out.父变量=分支变量", outError ?? "");

        Check.False(StepText.TryParse("flow.parallel\n  branch A out.x=y=z", out _, out string? multiError),
            "分支 out 多写等号应报错");
        Check.Contains(multiError, "out.父变量=分支变量", multiError ?? "");
    }

    // ============ 变量写入 ============

    private static void BranchWrites()
    {
        Step parallel = Parallel(
            Branch("A", "savedToken", "token"),
            Branch("B", "savedCount", "count"));
        parallel.Out["state"] = "parallelState";

        List<WrittenVariable> writes = VariableWrites.Of(parallel).ToList();
        Check.Equal(3, writes.Count, "并行步骤写出：自身 out + 各支 out");
        Check.True(writes.All(w => w.IsOutput), "都按输出写入算");
        WrittenVariable own = writes.Single(w => w.Key == "state");
        Check.Equal("parallelState", own.Name, "步骤自身 out：值是目标变量");
        WrittenVariable branch = writes.Single(w => w.Name == "savedToken");
        Check.Equal("token", branch.Key, "分支 out：键是父变量（目标），值是分支变量（来源）");
        Check.True(writes.Any(w => w.Name == "savedCount" && w.Key == "count"),
            "第二支同样按父变量 = 分支变量");
    }

    // ============ 对话框解析 ============

    private static void OutLines()
    {
        foreach (string line in new[] { "savedToken = token", "savedToken=token", "  savedToken  =  token  " })
        {
            Check.True(ParallelBranchOut.TryParseLine(line, out string parent, out string source),
                $"「{line}」能解析");
            Check.Equal("savedToken", parent, $"「{line}」左边是父变量");
            Check.Equal("token", source, $"「{line}」右边是分支变量");
        }

        Check.Equal("savedToken = token", ParallelBranchOut.Line("savedToken", "token"), "回显用父变量 = 分支变量");
        Check.Equal("savedToken = token", ParallelBranchOut.Line(" savedToken ", " token "),
            "回显两侧去掉空白");
        Check.Equal("父变量 = 分支变量", ParallelBranchOut.Shape, "提示文案写明父变量 = 分支变量");

        // 旧箭头写法、两侧留空、不写分隔符、一行写了两个等号：都报错。
        foreach (string bad in new[]
                 {
                     "", "savedToken", "savedToken =", "= token", "savedToken = token = x",
                     "savedToken == token", "token -> savedToken", "token → savedToken",
                     "savedToken -> token=x", "savedToken=token->x", "a1 -> a", "a1 → a",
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
            Branch("A", "savedToken", "token"),
            Branch("B", "savedCount", "count"));
        ActionValidationResult result = ActionValidator.Validate(Program(valid));
        Check.Equal(0, result.Errors, "合法分支不该报错：" + Describe(result));

        Step noBranches = Step.Of("flow.parallel");
        Check.True(HasError(noBranches, "至少要有一支"), "没有分支要报错");

        Step noName = Parallel(Branch("", "x", "a"));
        Check.True(HasError(noName, "要起个名字"), "分支名不能空");

        Step duplicateName = Parallel(Branch("A", "x", "a"), Branch("A", "y", "b"));
        Check.True(HasError(duplicateName, "重复"), "分支名不能重");

        Step duplicateParent = Parallel(Branch("A", "same", "a"), Branch("B", "same", "b"));
        Check.True(HasError(duplicateParent, "同时写"), "两支写同一个父变量要报错");

        Step ownOutConflict = Parallel(Branch("A", "same", "a"));
        ownOutConflict.Out["state"] = "same";
        Check.True(HasError(ownOutConflict, "同时写"), "分支父变量与步骤自身 out 相同也要报错");

        Step emptySource = Parallel(Branch("A", "savedToken", ""));
        ActionValidationResult emptyResult = ActionValidator.Validate(Program(emptySource));
        Check.True(emptyResult.Issues.Any(i => i.Severity == IssueSeverity.error
                                               && i.Path == "/steps/0/branches/1/out/savedToken"
                                               && i.Message.Contains("父变量 = 分支变量", StringComparison.Ordinal)),
            "空来源报在父变量路径并写明方向：" + Describe(emptyResult));

        Step control = Parallel(Branch("A", "x", "a"));
        control.Branches[0].Steps.Add(Step.Of("flow.stop"));
        Check.True(HasError(control, "并行分支里不能用"), "分支里的 flow.stop 要报错");

        Step badWait = Parallel(Branch("A", "x", "a"));
        badWait.In["wait"] = StepArg.FromText("sometimes");
        Check.True(HasError(badWait, "只能是 all / any"), "未知等待方式要报错");

        Step tooMany = Step.Of("flow.parallel");
        for (int i = 0; i < RunLimits.MaxChildRunsPerParent + 1; i++)
            tooMany.Branches.Add(Branch("B" + i, "o" + i, "v" + i));
        Check.True(HasError(tooMany, "最多"), "超过并发上限的分支数要报错");
    }

    /// <summary>右边必须是这一支写过的变量；静态判不出来时整支跳过，避免误报。</summary>
    private static void OutWarning()
    {
        // 分支只跑 flow.delay，没写过 a1：warning，但仍是可运行。
        Step typo = Parallel(Branch("A", "savedToken", "a1"));
        ActionValidationResult result = ActionValidator.Validate(Program(typo));
        Check.Equal(0, result.Errors, "拼错的来源只是提醒：" + Describe(result));
        Check.True(result.Issues.Any(i => i.Severity == IssueSeverity.warning
                                          && i.Path == "/steps/0/branches/1/out/savedToken"
                                          && i.Message.Contains("父变量 = 分支变量", StringComparison.Ordinal)
                                          && i.Message.Contains("不是这一支写过的变量", StringComparison.Ordinal)),
            "来源没写过的变量要警告并指明方向：" + Describe(result));
        Check.True(HasWarning(typo, "不会带回"), "警告要说明不会带回值");
        Check.True(result.Ok, "warning 不改变 check.ok");

        // 这一支用「设置变量」写过 a1：不警告。
        Step setter = Parallel(Branch("A", "savedToken", "a1"));
        setter.Branches[0].Steps.Add(Step.Of("flow.set").WithText("name", "a1").WithText("value", "x"));
        Check.False(HasWarning(setter, "不是这一支写过的变量"), "flow.set 写过就不警告");

        // 这一支用 out 映射写过 a1：不警告。
        Step mapped = Parallel(Branch("A", "savedToken", "a1"));
        mapped.Branches[0].Steps.Add(Step.Of("state").WithText("operation", "set").WithText("key", "k").Output("value", "a1"));
        Check.False(HasWarning(mapped, "不是这一支写过的变量"), "out 映射写过就不警告");

        // 输出不可静态确定：脚本能按名字写任意变量，整支不判断。
        Step scripted = Parallel(Branch("A", "savedToken", "a1"));
        scripted.Branches[0].Steps.Add(Step.Of("script.ahk").WithText("code", "LT_Set(\"a1\", 1)"));
        Check.False(HasWarning(scripted, "不是这一支写过的变量"), "分支里有脚本时不判断来源");

        // 子动作调用的输出按被调用的子动作决定，同样跳过。
        Step subCall = Parallel(Branch("A", "savedToken", "a1"));
        subCall.Branches[0].Steps.Add(Step.Of("sub.run").WithText("subAction", "other"));
        Check.False(HasWarning(subCall, "不是这一支写过的变量"), "分支里调用子动作时不判断来源");
    }

    // ============ 差异 ============

    private static void Diff()
    {
        ActionProgram before = DiffProgram("取窗口", "left", "branchLeft");
        ActionProgram after = DiffProgram("取窗口", "left", "branchRight");
        List<DiffLine> lines = ProgramDiff.Compare(before, after);
        Check.True(lines.Any(l => l.Kind == DiffKind.changed
                                  && l.Text.Contains("输出 left = branchLeft → left = branchRight",
                                      StringComparison.Ordinal)),
            "差异按父变量 = 分支变量显示：" + string.Join(" | ", lines.Select(l => l.Text)));

        // 改名但输出映射相同：按新方向 BranchOut 对齐，只报改名不报新增 / 删除。
        ActionProgram renamed = DiffProgram("新名字", "left", "branchLeft");
        List<DiffLine> nameLines = ProgramDiff.Compare(before, renamed);
        Check.True(nameLines.Any(l => l.Kind == DiffKind.changed
                                      && l.Text.Contains("并行分支「取窗口」→「新名字」", StringComparison.Ordinal)),
            "分支改名按输出映射对齐：" + string.Join(" | ", nameLines.Select(l => l.Text)));
        Check.False(nameLines.Any(l => l.Text.Contains("新增这一支", StringComparison.Ordinal)
                                       || l.Text.Contains("删掉这一支", StringComparison.Ordinal)),
            "对齐后不该报新增 / 删除分支");

        static ActionProgram DiffProgram(string branchName, string parent, string source)
        {
            var program = new ActionProgram { Name = "差异测试" };
            Step parallel = Step.Of("flow.parallel");
            var branch = new ParallelBranch { Name = branchName };
            branch.Steps.Add(Step.Of("flow.delay").WithText("ms", "1"));
            branch.Out[parent] = source;
            parallel.Branches.Add(branch);
            program.Steps.Add(parallel);
            return program;
        }
    }

    // ============ 运行期 ============

    private static void Trial()
    {
        Step parallel = Parallel(Branch("A", "x", "a"));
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

    private static ParallelBranch Branch(string name, string parent, string source)
    {
        var branch = new ParallelBranch { Name = name };
        branch.Out[parent] = source;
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
