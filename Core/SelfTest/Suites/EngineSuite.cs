using LTools.Core.Actions;
using LTools.Core.Ai;
using LTools.Features;
using LTools.Features.Units.Windows;

namespace LTools.Core.SelfTest;

/// <summary>
/// 引擎语义：预算、嵌套、失败策略、子动作、分步执行、轨迹。
/// 用假单元跑，不注入键鼠、不读写磁盘。
/// </summary>
internal static class EngineSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("engine", "字面量与输出映射", LiteralAndOutput));
        cases.Add(new("engine", "模板渲染变量与列表下标", TemplateRender));
        cases.Add(new("engine", "整串变量保留列表类型", WholeVariableKeepsType));
        cases.Add(new("engine", "如果否则分支", IfElse));
        cases.Add(new("engine", "如果 / 否则如果 / 否则", IfElifElse));
        cases.Add(new("engine", "条件组：范围 / 或 / 取反 / 循环", ConditionGroups));
        cases.Add(new("engine", "重复指定次数", Repeat));
        cases.Add(new("engine", "遍历列表项与下标", ForEach));
        cases.Add(new("engine", "条件循环", While));
        cases.Add(new("engine", "跳出与继续下一次", BreakContinue));
        cases.Add(new("engine", "顶层跳出循环报错", BreakAtTop));
        cases.Add(new("engine", "跳过的步骤不执行", DisabledStep));
        cases.Add(new("engine", "步骤组：顺序执行 / 步数与轨迹 / Raw 组名", GroupExecution));
        cases.Add(new("engine", "步骤组：控制信号传播 / 跳过 / 失败与重试 / RunUnit 拒绝", GroupSemantics));
        cases.Add(new("engine", "步骤组：异步开关的试运行 / 空组 / 控制信号拦截", GroupAsyncRules));
        cases.Add(new("engine", "失败继续与上一步错误", FailContinue));
        cases.Add(new("engine", "失败中止带位置", FailLabel));
        cases.Add(new("engine", "嵌套失败不重复前缀", NestedLabel));
        cases.Add(new("engine", "嵌套失败：扁平步号 + 分支链", NestedPosition));
        cases.Add(new("engine", "临时路径映射回原步号", RemappedPositions));
        cases.Add(new("engine", "步数预算", StepBudget));
        cases.Add(new("engine", "循环轮次预算", LoopBudget));
        cases.Add(new("engine", "常驻：跳过时间 / 步数 / 轮次预算", UnlimitedBudgets));
        cases.Add(new("engine", "子动作调用与作用域隔离", SubAction));
        cases.Add(new("engine", "动作内子动作本地优先", LocalSubAction));
        cases.Add(new("engine", "暂存草稿内联运行（含草稿自己的本地子动作）", InlineDraft));
        cases.Add(new("engine", "暂存子动作草稿内联运行（默认输入 + 输出）", InlineSubActionDraft));
        cases.Add(new("engine", "子动作递归深度上限", SubActionDepth));
        cases.Add(new("engine", "从指定步骤开始", StartPath));
        cases.Add(new("engine", "跑到停止点之前收尾", StopBeforePath));
        cases.Add(new("engine", "初始变量按声明类型注入", InitialVariables));
        cases.Add(new("engine", "内置变量：__files / __resources 由引擎注入", BuiltInVariables));
        cases.Add(new("engine", "注释步骤：运行期跳过、不占步数", CommentSkipped));
        cases.Add(new("engine", "轨迹路径与解析后的输入", Trace));
        cases.Add(new("engine", "停止信号打断步骤延迟", StopCancelsDelay));
        cases.Add(new("engine", "停止信号打断每轮间隔", StopCancelsLoopInterval));
        cases.Add(new("engine", "执行后等待真的等了（普通 / 流程）", DelayElapses));
        cases.Add(new("engine", "流程停止正常收尾", FlowStop));
        cases.Add(new("engine", "返回只能用在子动作里", ReturnAtTop));
        cases.Add(new("engine", "未知动作单元报错", UnknownUnit));
        cases.Add(new("engine", "慢步骤报警一次", SlowStepReported));
        cases.Add(new("engine", "同一行慢步骤只报一次", SlowStepOncePerPath));
        cases.Add(new("engine", "快步骤不报警", SlowStepFast));
        cases.Add(new("engine", "等待用户期间不报慢步骤", UserWaitPausesSlowWatch));
        cases.Add(new("engine", "关掉看门狗不报警", SlowStepOff));
        cases.Add(new("engine", "重试后成功", RetrySucceeds));
        cases.Add(new("engine", "重试用尽按失败策略收尾", RetryExhausted));
        cases.Add(new("engine", "重试间隔里按停止立刻响应", RetryWaitCancellable));
        cases.Add(new("engine", "重试条件：命中的才重试", RetryOnMatches));
        cases.Add(new("engine", "重试条件：不在范围不重试", RetryOnSkips));
        cases.Add(new("engine", "重试条件：空 = 任何失败", RetryOnEmptyRetriesAny));
        cases.Add(new("engine", "上一次失败的步骤", LastErrorStepRecorded));
        cases.Add(new("engine", "动作级默认：失败继续 / 等待 / 重试生效", StepDefaultsApplied));
        cases.Add(new("engine", "步骤显式覆盖优先于动作级默认", StepOverridesDefaults));
        cases.Add(new("engine", "子动作使用内置默认 / 脚本与内联草稿沿用上下文", StepDefaultsPropagation));
        cases.Add(new("engine", "等待窗口：至少填标题 / 进程名 / 类名", WindowWaitNeedsTarget));
        cases.Add(new("engine", "等待窗口：等不到不算失败", WindowWaitMissingIsNotFailure));
        cases.Add(new("engine", "等待窗口：五种条件与进程名判定", WindowWaitConditions));
        cases.Add(new("engine", "等待窗口：按进程名找不存在的进程", WindowWaitByProcess));
        cases.Add(new("engine", "等待窗口：未知条件报错", WindowWaitUnknownCondition));
    }

    // ============ 用例 ============

    private static void LiteralAndOutput()
    {
        ActionRunResult result = Run(Program(Echo("你好").Output("text", "v")));

        Check.True(result.Ok, "结果应成功：" + result.Error);
        Check.Equal("你好", result.Variables["v"].AsText(), "输出应写入变量");
        Check.Equal(1, result.Steps, "执行步数");
    }

    private static void TemplateRender()
    {
        VariableDef[] variables =
        {
            Var("items", ValueKind.list, Value.FromList(new[] { Value.FromText("a"), Value.FromText("b") })),
            Var("name", ValueKind.text, Value.FromText("阿呆")),
        };

        ActionRunResult result = Run(Program(variables,
            Echo("${name}-${items[1]}").Output("text", "v")));

        Check.True(result.Ok, "结果应成功：" + result.Error);
        Check.Equal("阿呆-b", result.Variables["v"].AsText(), "模板里的变量与下标都应展开");
    }

    private static void WholeVariableKeepsType()
    {
        VariableDef[] variables =
        {
            Var("items", ValueKind.list, Value.FromList(new[] { Value.FromText("a"), Value.FromText("b") })),
        };

        ActionRunResult result = Run(Program(variables,
            Step.Of("test.echo").WithText("text", "${items}").Output("value", "kind")));

        Check.True(result.Ok, "结果应成功：" + result.Error);
        Check.Equal(ValueKind.list, result.Variables["kind"].Kind, "整串 ${items} 应按引用求值、保留列表类型");
    }

    private static void IfElse()
    {
        Step hit = Condition("abc", "equals", "abc");
        hit.Then.Add(Write("flag", "then"));
        hit.Else.Add(Write("flag", "else"));

        ActionRunResult yes = Run(Program(hit));
        Check.True(yes.Ok, "条件成立应成功：" + yes.Error);
        Check.Equal("then", yes.Variables["flag"].AsText(), "条件成立应走满足时分支");

        Step miss = Condition("abc", "equals", "abd");
        miss.Then.Add(Write("flag", "then"));
        miss.Else.Add(Write("flag", "else"));

        ActionRunResult no = Run(Program(miss));
        Check.True(no.Ok, "条件不成立应成功：" + no.Error);
        Check.Equal("else", no.Variables["flag"].AsText(), "条件不成立应走否则分支");
    }

    /// <summary>一串「如果 / 否则如果 / 否则」：按顺序判，第一个成立的执行。</summary>
    private static void IfElifElse()
    {
        static Branch Arm(string value, string result)
        {
            var branch = new Branch();
            branch.When.Rows.Add(ConditionRow.Of(
                StepArg.FromText(value), "equals", StepArg.FromText(result)));
            branch.Steps.Add(Write("flag", result));
            return branch;
        }

        static Step Chain(string value)
        {
            Step step = Condition(value, "equals", "A");
            step.Then.Add(Write("flag", "A"));
            step.Elif.Add(Arm(value, "B"));
            step.Elif.Add(Arm(value, "C"));
            step.Else.Add(Write("flag", "none"));
            return step;
        }

        ActionRunResult a = Run(Program(Chain("A")));
        Check.True(a.Ok, "if/elif：A 应成功：" + a.Error);
        Check.Equal("A", a.Variables["flag"].AsText(), "命中 if 那一支");

        ActionRunResult b = Run(Program(Chain("B")));
        Check.True(b.Ok, "if/elif：B 应成功：" + b.Error);
        Check.Equal("B", b.Variables["flag"].AsText(), "走第一条否则如果");

        ActionRunResult c = Run(Program(Chain("C")));
        Check.True(c.Ok, "if/elif：C 应成功：" + c.Error);
        Check.Equal("C", c.Variables["flag"].AsText(), "走第二条否则如果");

        ActionRunResult other = Run(Program(Chain("Z")));
        Check.True(other.Ok, "if/elif：都不命中应成功：" + other.Error);
        Check.Equal("none", other.Variables["flag"].AsText(), "都不命中走否则");

        // 没填比较方式的「否则如果」要明确报是哪一支，而不是含糊的引擎错误
        Step broken = Condition("a", "equals", "b");
        broken.Then.Add(Write("flag", "then"));
        var empty = new Branch();
        empty.When.Rows.Add(new ConditionRow { Left = StepArg.FromText("a") });
        empty.Steps.Add(Write("flag", "elif"));
        broken.Elif.Add(empty);
        broken.Else.Add(Write("flag", "else"));

        ActionRunResult bad = Run(Program(broken));
        Check.True(!bad.Ok, "否则如果 没填比较方式应失败");
        Check.Contains(bad.Error, "否则如果 1");
    }

    /// <summary>条件组：数值范围（且）、任一满足（或）、逐行取反。</summary>
    private static void ConditionGroups()
    {
        static Step Range()
        {
            Step step = Step.Of("flow.if");
            step.When.Rows.Add(ConditionRow.Of(StepArg.FromVar("count"), "greaterOrEqual", StepArg.FromNumber(1)));
            step.When.Rows.Add(ConditionRow.Of(StepArg.FromVar("count"), "lessOrEqual", StepArg.FromNumber(10)));
            step.Then.Add(Write("flag", "in"));
            step.Else.Add(Write("flag", "out"));
            return step;
        }

        static ActionProgram Ranged(int count) =>
            Program(new[] { Var("count", ValueKind.number, Value.FromNumber(count)) }, Range());

        ActionRunResult inRange = Run(Ranged(5));
        Check.True(inRange.Ok, "范围判断应成功：" + inRange.Error);
        Check.Equal("in", inRange.Variables["flag"].AsText(), "1 ≤ 5 ≤ 10 → 满足");

        Check.Equal("out", Run(Ranged(11)).Variables["flag"].AsText(), "11 > 10 → 不满足");
        Check.Equal("out", Run(Ranged(0)).Variables["flag"].AsText(), "0 < 1 → 不满足");

        // 任一满足（或）：mode = any
        static Step Any(string value)
        {
            Step step = Step.Of("flow.if");
            step.When.Match = ConditionMatch.any;
            step.When.Rows.Add(ConditionRow.Of(StepArg.FromText(value), "equals", StepArg.FromText("A")));
            step.When.Rows.Add(ConditionRow.Of(StepArg.FromText(value), "equals", StepArg.FromText("B")));
            step.Then.Add(Write("flag", "yes"));
            step.Else.Add(Write("flag", "no"));
            return step;
        }

        Check.Equal("yes", Run(Program(Any("A"))).Variables["flag"].AsText(), "或：命中第一行");
        Check.Equal("yes", Run(Program(Any("B"))).Variables["flag"].AsText(), "或：命中第二行");
        Check.Equal("no", Run(Program(Any("C"))).Variables["flag"].AsText(), "或：都不命中");

        // 显式否定 + 取反：count 不为空（isNotEmpty）且 不是 3
        Step mixed = Step.Of("flow.if");
        mixed.When.Rows.Add(ConditionRow.Of(StepArg.FromVar("count"), "isNotEmpty"));
        mixed.When.Rows.Add(ConditionRow.Of(StepArg.FromVar("count"), "equals", StepArg.FromNumber(3), negate: true));
        mixed.Then.Add(Write("flag", "ok"));
        mixed.Else.Add(Write("flag", "bad"));

        Check.Equal("ok", Run(Program(new[] { Var("count", ValueKind.number, Value.FromNumber(5)) }, mixed))
            .Variables["flag"].AsText(), "isNotEmpty 且取反：5 非空且不是 3 → 满足");
        Check.Equal("bad", Run(Program(new[] { Var("count", ValueKind.number, Value.FromNumber(3)) }, mixed))
            .Variables["flag"].AsText(), "isNotEmpty 且取反：3 是 3 → 不满足");

        // 显式 isFalse 与 isTrue + 取反 等价（为假的两种写法都可用）
        Step explicitFalse = Step.Of("flow.if");
        explicitFalse.When.Rows.Add(ConditionRow.Of(StepArg.FromVar("done"), "isFalse"));
        explicitFalse.Then.Add(Write("flag", "falseBranch"));
        explicitFalse.Else.Add(Write("flag", "trueBranch"));
        Check.Equal("falseBranch", Run(Program(new[] { Var("done", ValueKind.@bool, Value.FromBool(false)) }, explicitFalse))
            .Variables["flag"].AsText(), "isFalse：false 满足");
        Check.Equal("trueBranch", Run(Program(new[] { Var("done", ValueKind.@bool, Value.FromBool(true)) }, explicitFalse))
            .Variables["flag"].AsText(), "isFalse：true 不满足");

        // isTrue + 取反 = 为假（保留 op + negate 的等价语义）
        Step notFlag = Step.Of("flow.if");
        notFlag.When.Rows.Add(ConditionRow.Of(StepArg.FromVar("done"), "isTrue", negate: true));
        notFlag.Then.Add(Write("flag", "falseBranch"));
        notFlag.Else.Add(Write("flag", "trueBranch"));
        Check.Equal("falseBranch", Run(Program(new[] { Var("done", ValueKind.@bool, Value.FromBool(false)) }, notFlag))
            .Variables["flag"].AsText(), "isTrue + 取反：false 满足");
        Check.Equal("trueBranch", Run(Program(new[] { Var("done", ValueKind.@bool, Value.FromBool(true)) }, notFlag))
            .Variables["flag"].AsText(), "isTrue + 取反：true 不满足");
    }

    private static Step Condition(string left, string op, string? right = null)
    {
        Step step = Step.Of("flow.if");
        step.When.Rows.Add(ConditionRow.Of(StepArg.FromText(left), op,
            right == null ? null : StepArg.FromText(right)));
        return step;
    }

    private static void Repeat()
    {
        FakeUnit mark = TestRegistry.Mark();
        Step loop = Step.Of("flow.repeat").With("count", StepArg.FromNumber(3));
        loop.Body.Add(Step.Of("test.mark"));

        ActionRunResult result = Run(Program(loop), TestRegistry.Create(mark));

        Check.True(result.Ok, "结果应成功：" + result.Error);
        Check.Equal(3, mark.Calls, "重复 3 次应执行 3 轮");
    }

    private static void ForEach()
    {
        VariableDef[] variables =
        {
            Var("items", ValueKind.list, Value.FromList(new[] { Value.FromText("a"), Value.FromText("b") })),
        };

        Step loop = Step.Of("flow.forEach")
            .WithVar("items", "items")
            .Output("item", "cur")
            .Output("index", "idx");
        loop.Body.Add(Step.Of("test.echo").WithVar("text", "cur").Output("text", "last"));

        ActionRunResult result = Run(Program(variables, loop));

        Check.True(result.Ok, "结果应成功：" + result.Error);
        Check.Equal("b", result.Variables["last"].AsText(), "循环结束后应保留最后一项");
        Check.Equal(1d, result.Variables["idx"].AsNumber(), "下标应是最后一轮的下标");
    }

    private static void While()
    {
        VariableDef[] variables = { Var("go", ValueKind.@bool, Value.FromBool(true)) };
        FakeUnit mark = TestRegistry.Mark();

        Step loop = Step.Of("flow.while");
        loop.When.Rows.Add(ConditionRow.Of(StepArg.FromVar("go"), "isTrue"));
        loop.Body.Add(Step.Of("test.mark"));
        loop.Body.Add(Write("go", "false"));

        ActionRunResult result = Run(Program(variables, loop), TestRegistry.Create(mark));

        Check.True(result.Ok, "结果应成功：" + result.Error);
        Check.Equal(1, mark.Calls, "条件在循环体里被改成假之后应只跑一轮");
    }

    private static void BreakContinue()
    {
        VariableDef[] variables = { Var("items", ValueKind.list, Value.FromList(new[] { Value.FromText("a"), Value.FromText("b") })) };

        FakeUnit broken = TestRegistry.Mark("test.mark", "计数测试");
        Step breakLoop = Step.Of("flow.forEach").WithVar("items", "items");
        breakLoop.Body.Add(Step.Of("test.mark"));
        breakLoop.Body.Add(Step.Of("flow.break"));

        ActionRunResult stopped = Run(Program(variables, breakLoop), TestRegistry.Create(broken));
        Check.True(stopped.Ok, "跳出循环应正常结束：" + stopped.Error);
        Check.Equal(1, broken.Calls, "跳出循环前应先执行一轮");

        FakeUnit skipped = TestRegistry.Mark("test.mark", "计数测试");
        Step continueLoop = Step.Of("flow.forEach").WithVar("items", "items");
        continueLoop.Body.Add(Step.Of("flow.continue"));
        continueLoop.Body.Add(Step.Of("test.mark"));

        ActionRunResult continued = Run(Program(variables, continueLoop), TestRegistry.Create(skipped));
        Check.True(continued.Ok, "继续下一次应正常结束：" + continued.Error);
        Check.Equal(0, skipped.Calls, "「继续下一次」之后的步骤不该执行");
    }

    private static void BreakAtTop()
    {
        ActionRunResult result = Run(Program(Step.Of("flow.break")));

        Check.False(result.Ok, "顶层跳出循环应失败");
        Check.Contains(result.Error, "只能出现在循环体里");
    }

    private static void DisabledStep()
    {
        FakeUnit mark = TestRegistry.Mark();
        Step step = Step.Of("test.mark");
        step.Disabled = true;

        ActionRunResult result = Run(Program(step), TestRegistry.Create(mark));

        Check.True(result.Ok, "结果应成功：" + result.Error);
        Check.Equal(0, mark.Calls, "跳过的步骤不该执行");
        Check.Equal(0, result.Steps, "跳过的步骤不该计入步数");
    }

    private static void GroupExecution()
    {
        VariableDef[] variables = { Var("x", ValueKind.text, Value.FromText("hi")) };
        FakeUnit mark = TestRegistry.Mark();
        var traces = new List<StepTrace>();
        var options = new ActionRunOptions { StepTrace = t => { lock (traces) traces.Add(t); } };

        Step group = Step.Of("flow.group").WithText("title", "${x}");
        group.Body.Add(Write("a", "1"));
        group.Body.Add(Step.Of("test.mark"));
        group.Body.Add(Write("b", "2"));

        ActionRunResult result = Run(Program(variables, group, Write("c", "3")), TestRegistry.Create(mark), options);

        Check.True(result.Ok, "步骤组应成功：" + result.Error);
        Check.Equal("1", result.Variables["a"].AsText(), "组内第一步写入");
        Check.Equal("2", result.Variables["b"].AsText(), "组内第二步写入");
        Check.Equal("3", result.Variables["c"].AsText(), "组后步骤继续执行");
        Check.Equal(1, mark.Calls, "组内假单元执行一次");
        Check.Equal(5, result.Steps, "组本身占 1 步 + 组内 3 步 + 组后 1 步");
        Check.Equal(5, traces.Count, "组本身记 1 条轨迹，组内各记 1 条");

        StepTrace? groupTrace = traces.FirstOrDefault(t => t.UnitKey == "flow.group");
        Check.True(groupTrace != null, "组的轨迹存在");
        if (groupTrace != null)
        {
            Check.Equal("/steps/0", groupTrace.Path, "组轨迹路径");
            Check.Equal("#1", groupTrace.Label, "组轨迹标签");
            Check.Equal("${x}", groupTrace.Inputs["title"].AsText(), "Raw 组名不求值 ${变量}");
            Check.Equal(StepTraceStatus.ok, groupTrace.Status, "组轨迹状态");
        }

        StepTrace? child = traces.FirstOrDefault(t => t.Path == "/steps/0/body/0");
        Check.True(child != null, "组内第一步轨迹存在");
        if (child != null)
        {
            Check.Equal("#2 · 分组 › 第 1 个", child.Label, "组内步骤标签带分组链");
            Check.Equal(StepTraceStatus.ok, child.Status, "组内步骤状态");
        }

        // 轨迹后序：组内步骤先到，组本身后到，再到组后的步骤。
        Check.Equal("test.scope", traces[0].UnitKey, "第一条是组内第一步");
        Check.Equal("flow.group", traces[3].UnitKey, "组轨迹在组内步骤之后");
        Check.Equal("/steps/1", traces[4].Path, "组后的顶层步骤路径");

        // 空的步骤组：运行什么都不做，但仍占 1 步 / 1 条轨迹。
        var emptyTraces = new List<StepTrace>();
        ActionRunResult empty = Run(Program(Step.Of("flow.group")), null,
            new ActionRunOptions { StepTrace = t => { lock (emptyTraces) emptyTraces.Add(t); } });
        Check.True(empty.Ok, "空步骤组应正常跑完：" + empty.Error);
        Check.Equal(1, empty.Steps, "空组仍占 1 个执行步数");
        Check.Equal(1, emptyTraces.Count, "空组仍发 1 条轨迹");
    }

    private static void GroupSemantics()
    {
        VariableDef[] variables = { Var("items", ValueKind.list, Value.FromList(new[] { Value.FromText("a"), Value.FromText("b") })) };

        // break 穿过组，由外层循环收掉：组不捕获控制信号。
        FakeUnit broken = TestRegistry.Mark();
        Step breakGroup = Step.Of("flow.group");
        breakGroup.Body.Add(Step.Of("test.mark"));
        breakGroup.Body.Add(Step.Of("flow.break"));
        breakGroup.Body.Add(Step.Of("test.mark"));
        Step loop = Step.Of("flow.repeat").With("count", StepArg.FromNumber(3));
        loop.Body.Add(breakGroup);
        ActionRunResult breakRun = Run(Program(loop), TestRegistry.Create(broken));
        Check.True(breakRun.Ok, "组内跳出循环应正常结束：" + breakRun.Error);
        Check.Equal(1, broken.Calls, "跳出循环只执行了前一步");

        // continue 穿过组，跳过本轮剩余步骤。
        FakeUnit skipped = TestRegistry.Mark();
        Step continueGroup = Step.Of("flow.group");
        continueGroup.Body.Add(Step.Of("flow.continue"));
        continueGroup.Body.Add(Step.Of("test.mark"));
        Step each = Step.Of("flow.forEach").WithVar("items", "items");
        each.Body.Add(continueGroup);
        ActionRunResult continueRun = Run(Program(variables, each), TestRegistry.Create(skipped));
        Check.True(continueRun.Ok, "组内继续下一次应正常结束：" + continueRun.Error);
        Check.Equal(0, skipped.Calls, "「继续下一次」之后不执行");

        // stop 穿过组：停止整个动作，后续（包括组内）都不执行。
        Step stopGroup = Step.Of("flow.group");
        stopGroup.Body.Add(Write("a", "1"));
        stopGroup.Body.Add(Step.Of("flow.stop"));
        stopGroup.Body.Add(Write("b", "2"));
        ActionRunResult stopRun = Run(Program(stopGroup, Write("c", "3")));
        Check.True(stopRun.Stopped, "组内停止应记为已停止");
        Check.False(stopRun.Ok, "已停止不算成功");
        Check.Equal("1", stopRun.Variables["a"].AsText(), "停止前组内步骤已执行");
        Check.False(stopRun.Variables.ContainsKey("b"), "停止后组内步骤不执行");
        Check.False(stopRun.Variables.ContainsKey("c"), "停止后组外步骤不执行");

        // return 穿过组，由子动作成功收尾；顶层仍按原规则失败。
        Step returnGroup = Step.Of("flow.group");
        returnGroup.Body.Add(Write("a", "1"));
        returnGroup.Body.Add(Step.Of("flow.return"));
        returnGroup.Body.Add(Write("b", "2"));
        ActionRunResult returnRun = Run(Program(returnGroup, Write("c", "3")), null,
            new ActionRunOptions { AllowReturn = true });
        Check.True(returnRun.Ok, "子动作里组内返回应成功：" + returnRun.Error);
        Check.Equal("1", returnRun.Variables["a"].AsText(), "返回前执行");
        Check.False(returnRun.Variables.ContainsKey("b"), "返回后组内不执行");
        Check.False(returnRun.Variables.ContainsKey("c"), "返回后组外不执行");

        ActionRunResult topReturn = Run(Program(returnGroup));
        Check.False(topReturn.Ok, "顶层组内返回仍应失败");
        Check.Contains(topReturn.Error, "只能出现在子动作里");

        // 跳过整组：组本身与组内步骤都不执行、不计步数。
        FakeUnit skippedMark = TestRegistry.Mark();
        Step disabled = Step.Of("flow.group");
        disabled.Disabled = true;
        disabled.Body.Add(Step.Of("test.mark"));
        ActionRunResult disabledRun = Run(Program(disabled, Write("c", "1")), TestRegistry.Create(skippedMark));
        Check.True(disabledRun.Ok, "跳过的步骤组应正常跑完：" + disabledRun.Error);
        Check.Equal(0, skippedMark.Calls, "禁用的组不执行组内步骤");
        Check.Equal(1, disabledRun.Steps, "禁用的组不占步数，只有组后一步");

        // 组内失败：定位带分组链，且不重复前缀。
        Step failGroup = Step.Of("flow.group");
        failGroup.Body.Add(Step.Of("test.fail").WithText("message", "boom"));
        ActionRunResult failed = Run(Program(failGroup, Step.Of("flow.delay")));
        Check.False(failed.Ok, "组内失败应中止");
        Check.Equal("#2 · 分组 › 第 1 个", failed.FailedStepLabel, "失败位置带分组链");
        Check.Contains(failed.Error, "#2 · 分组 › 第 1 个「失败测试」失败：boom");
        Check.Equal(2, failed.Error!.Split("失败：").Length, "失败前缀只出现一次");

        // onFail / retry 作用在整组上：retry = 1 会再把整个组跑一遍。
        FakeUnit flaky = TestRegistry.Flaky(failures: 1);
        Step retryGroup = Step.Of("flow.group");
        retryGroup.Retry = 1;
        retryGroup.RetryDelayMs = 5;
        retryGroup.Body.Add(Step.Of("test.flaky").WithText("message", "再来一次"));
        ActionRunResult retried = Run(Program(retryGroup), TestRegistry.Create(flaky));
        Check.True(retried.Ok, "步骤组重试后应成功：" + retried.Error);
        Check.Equal(2, flaky.Calls, "组重试 1 次会把组内步骤再跑一遍");

        Step continueGroupFail = Step.Of("flow.group");
        continueGroupFail.OnFail = FailMode.@continue;
        continueGroupFail.Body.Add(Step.Of("test.fail").WithText("message", "boom"));
        ActionRunResult continued = Run(Program(continueGroupFail, Write("tail", "ok")));
        Check.True(continued.Ok, "步骤组失败继续后应接着跑：" + continued.Error);
        Check.Equal("ok", continued.Variables["tail"].AsText(), "组失败继续后执行下一步");
        Check.Equal(3, continued.Steps, "组 + 组内失败步 + 组后一步");

        // 脚本单步调用：带 body 的单元一律拒绝（flow.group 也走同一条规则）。
        var engine = new ActionEngine(TestRegistry.Create());
        var state = new ActionRunState(new ActionRunOptions(), new ActionProgram { Name = "rununit" });
        var caller = new StepContext(engine, state, new VariableScope(), Step.Of("test.mark"));
        ActionException ex = Check.Throws<ActionException>(
            () => engine.RunUnit(caller, "flow.group", new Dictionary<string, Value>()),
            "RunUnit 不能单步调用步骤组");
        Check.Contains(ex.Message, "带子步骤");
    }

    private static void GroupAsyncRules()
    {
        // 试运行：异步组直接 precondition 失败。
        Step trialGroup = Step.Of("flow.group").With("async", StepArg.FromBool(true));
        trialGroup.Body.Add(Step.Of("flow.delay").WithText("ms", "1"));
        ActionRunResult trial = Run(Program(trialGroup), null,
            new ActionRunOptions { IsTrial = true });
        Check.False(trial.Ok, "试运行里不能开异步步骤组");
        Check.Contains(trial.Error, "试运行里不能开异步步骤组", trial.Error ?? "");

        // 空异步组：不启动子运行，仍占 1 步 / 1 条轨迹。
        var emptyTraces = new List<StepTrace>();
        Step emptyGroup = Step.Of("flow.group").With("async", StepArg.FromBool(true));
        ActionRunResult empty = Run(Program(emptyGroup), null,
            new ActionRunOptions { StepTrace = t => { lock (emptyTraces) emptyTraces.Add(t); } });
        Check.True(empty.Ok, "空异步组应正常跳过：" + empty.Error);
        Check.Equal(1, empty.Steps, "空异步组仍占 1 步");
        Check.Equal(1, emptyTraces.Count, "空异步组仍发 1 条轨迹");

        // 控制信号：运行期兜底，先于启动子运行被拦。
        foreach (string control in new[] { "flow.break", "flow.continue", "flow.return", "flow.stop" })
        {
            Step badGroup = Step.Of("flow.group").With("async", StepArg.FromBool(true));
            Step inner = Step.Of("flow.group");
            inner.Body.Add(Step.Of(control));
            badGroup.Body.Add(inner);
            ActionRunResult bad = Run(Program(badGroup));
            Check.False(bad.Ok, $"异步组内 {control} 应被运行期拦下");
            Check.Contains(bad.Error, "不能用", bad.Error ?? "");
            Check.Contains(bad.Error, "异步步骤组", bad.Error ?? "");
        }

        // 没有正式父运行会话时，真实子运行无法启动，明确 precondition 失败。
        Step unhosted = Step.Of("flow.group").With("async", StepArg.FromBool(true));
        unhosted.Body.Add(Step.Of("flow.delay").WithText("ms", "1"));
        ActionRunResult rejected = Run(Program(unhosted));
        Check.False(rejected.Ok, "脱离运行器直接跑异步组应明确失败");
        Check.Contains(rejected.Error, "没能启动", rejected.Error ?? "");
    }

    private static void FailContinue()
    {
        Step fail = Step.Of("test.fail").WithText("message", "boom");
        fail.OnFail = FailMode.@continue;

        ActionRunResult result = Run(Program(fail, Step.Of("flow.lastError").Output("text", "err")));

        Check.True(result.Ok, "失败继续应让整个动作成功：" + result.Error);
        Check.Equal("boom", result.Variables["err"].AsText(), "上一步的错误应能读到");
    }

    private static void FailLabel()
    {
        ActionRunResult result = Run(Program(
            Echo("x").Output("text", "a"),
            Step.Of("test.fail").WithText("message", "boom")));

        Check.False(result.Ok, "失败应中止");
        Check.Equal("#2", result.FailedStepLabel, "失败位置应是第 2 步");
        Check.Contains(result.Error, "#2「失败测试」失败：boom");
    }

    private static void NestedLabel()
    {
        VariableDef[] variables = { Var("items", ValueKind.list, Value.FromList(new[] { Value.FromText("a") })) };
        Step loop = Step.Of("flow.forEach").WithVar("items", "items");
        loop.Body.Add(Step.Of("test.fail").WithText("message", "boom"));

        ActionRunResult result = Run(Program(variables, loop));

        Check.False(result.Ok, "失败应中止");
        Check.Contains(result.Error, "循环体 › 第 1 个");
        Check.Equal(2, result.Error!.Split("失败：").Length, "失败前缀只能出现一次（内层已经带好位置）");
    }

    /// <summary>嵌套步骤：位置号是全局扁平号，分支链只补充「从哪进来」。</summary>
    private static void NestedPosition()
    {
        Step branch = Condition("a", "equals", "a");
        branch.Then.Add(Step.Of("test.fail").WithText("message", "boom"));

        ActionRunResult result = Run(Program(branch, Step.Of("flow.delay")));

        Check.False(result.Ok, "失败应中止");
        Check.Equal("#2 · 满足时 › 第 1 个", result.FailedStepLabel, "失败位置 = 扁平步号 + 分支链");
        Check.Contains(result.Error, "#2 · 满足时 › 第 1 个「失败测试」失败：boom");
    }

    /// <summary>「只运行选中」压紧临时动作：临时路径映射回原程序步号。</summary>
    private static void RemappedPositions()
    {
        var options = new ActionRunOptions
        {
            StepPositions = new Dictionary<string, StepPosition>
            {
                ["/steps/0"] = new(5, ""),
            },
        };

        ActionRunResult result = Run(
            Program(Step.Of("test.fail").WithText("message", "boom")), null, options);

        Check.False(result.Ok, "失败应中止");
        Check.Equal("#5", result.FailedStepLabel, "临时动作的 /steps/0 应显示原第 5 步");
        Check.Contains(result.Error, "#5「失败测试」失败：boom");
    }

    private static void StepBudget()
    {
        var options = new ActionRunOptions { MaxSteps = 2 };
        ActionRunResult result = Run(Program(Write("a", "1"), Write("b", "2"), Write("c", "3")), null, options);

        Check.False(result.Ok, "超过步数预算应失败");
        Check.True(result.Stopped, "预算用尽按「已停止」收场");
        Check.Contains(result.Error, "步数超过上限（2 步）");
    }

    private static void UnlimitedBudgets()
    {
        // 步数：3 步 > MaxSteps=2，常驻跳过。
        ActionRunResult steps = Run(
            Program(Write("a", "1"), Write("b", "2"), Write("c", "3")), null,
            new ActionRunOptions { Unlimited = true, MaxSteps = 2 });

        Check.True(steps.Ok, "常驻跳过步数上限");

        // 循环：3 项 > MaxLoopIterations=1，常驻跳过。
        VariableDef[] variables =
        {
            Var("items", ValueKind.list, Value.FromList(new[]
            {
                Value.FromText("a"), Value.FromText("b"), Value.FromText("c"),
            })),
        };
        Step loop = Step.Of("flow.forEach").WithVar("items", "items");
        loop.Body.Add(Write("seen", "x"));

        ActionRunResult loops = Run(Program(variables, loop), null,
            new ActionRunOptions { Unlimited = true, MaxLoopIterations = 1 });
        Check.True(loops.Ok, "常驻跳过循环轮次上限");

        // 时间：40 步跨过 32 步的检查边界，MaxDuration=0 也常驻不中止。
        var many = new List<Step>();
        for (int i = 0; i < 40; i++) many.Add(Write("n" + i, "x"));
        ActionRunResult time = Run(Program(many.ToArray()), null,
            new ActionRunOptions { Unlimited = true, MaxDuration = TimeSpan.Zero });
        Check.True(time.Ok, "常驻跳过时间上限");

        // 同样的 40 步，不常驻时必须被时间预算停掉。
        ActionRunResult normal = Run(Program(many.ToArray()), null,
            new ActionRunOptions { MaxDuration = TimeSpan.Zero });
        Check.True(normal.Stopped, "普通动作仍受时间上限约束");
        Check.Contains(normal.Error, "执行时间超过上限");
    }

    private static void LoopBudget()
    {
        VariableDef[] variables =
        {
            Var("items", ValueKind.list, Value.FromList(new[] { Value.FromText("a"), Value.FromText("b"), Value.FromText("c") })),
        };
        Step loop = Step.Of("flow.forEach").WithVar("items", "items");
        loop.Body.Add(Write("seen", "x"));

        var options = new ActionRunOptions { MaxLoopIterations = 2 };
        ActionRunResult result = Run(Program(variables, loop), null, options);

        Check.False(result.Ok, "超过循环轮次预算应失败");
        Check.Contains(result.Error, "循环已执行 2 轮");
    }

    private static void SubAction()
    {
        var sub = new SubActionDef { Id = "sub1", Name = "打招呼" };
        sub.Variables.Add(new VariableDef
        {
            Key = "who", Type = ValueKind.text, Direction = VariableDirection.input,
            Default = Value.FromText("世界"),
        });
        sub.Variables.Add(new VariableDef
        {
            Key = "msg", Type = ValueKind.text, Direction = VariableDirection.output,
        });
        sub.Steps.Add(Step.Of("test.echo").WithText("text", "你好 ${who}").Output("text", "msg"));
        sub.Steps.Add(Write("private", "only-inside"));

        Step call = Step.Of("sub.run")
            .WithText("subAction", "sub1")
            .WithText("who", "阿呆")
            .Output("msg", "out");

        var options = new ActionRunOptions
        {
            SubActionResolver = id => id == "sub1" ? sub : null,
        };
        ActionRunResult result = Run(Program(call), null, options);

        Check.True(result.Ok, "子动作应成功：" + result.Error);
        Check.Equal("你好 阿呆", result.Variables["out"].AsText(), "输入按名字传入、输出按 out 映射写回");
        Check.False(result.Variables.ContainsKey("private"), "子动作的内部变量不该漏到调用方作用域");
    }

    /// <summary>
    /// 暂存区「运行暂存」= 在本次运行里内联跑草稿：草稿自己的本地子动作按草稿程序解析，
    /// 变量表默认值播种，输出变量回给调用方；不另起一次运行（不抢互斥）。
    /// </summary>
    private static void InlineDraft()
    {
        DraftMeta? meta = null;
        try
        {
            meta = DraftStore.Create("自测内联草稿");

            var inner = new SubActionDef { Id = "inner", Name = "行内子动作" };
            inner.Variables.Add(new VariableDef
            {
                Key = "msg", Type = ValueKind.text, Direction = VariableDirection.output,
            });
            inner.Variables.Add(new VariableDef
            {
                Key = "files", Type = ValueKind.text, Direction = VariableDirection.output,
            });
            inner.Steps.Add(Step.Of("text").WithText("operation", "upper")
                .WithText("text", "行内").Output("text", "msg"));
            inner.Steps.Add(Step.Of("text").WithText("operation", "trim")
                .WithText("text", "${__files}").Output("text", "files"));

            var draft = new ActionProgram { Name = "自测内联草稿" };
            draft.SubActions.Add(inner);
            draft.Variables.Add(new VariableDef
            {
                Key = "msg", Type = ValueKind.text, Direction = VariableDirection.output,
            });
            draft.Variables.Add(new VariableDef
            {
                Key = "files", Type = ValueKind.text, Direction = VariableDirection.output,
            });
            draft.Steps.Add(Step.Of("sub.run").WithText("subAction", "inner")
                .Output("msg", "msg").Output("files", "files"));
            DraftStore.WriteProgram(meta.Id, draft);

            var registry = TestRegistry.Create(new LTools.Features.Units.Tools.StashModuleUnit(),
                new LTools.Features.Units.Text.TextModuleUnit());
            ActionRunResult result = Run(
                Program(Step.Of("ltools.stash").WithText("operation", "run").WithText("target", meta.Id)
                    .Output("outputs", "out")),
                registry);

            Check.True(result.Ok, "内联跑草稿应成功：" + result.Error);
            Check.Equal("行内", result.Variables["out"].GetMember("msg").AsText(),
                "草稿的本地子动作能解析，输出变量回给调用方");
            Check.Equal(Path.GetFullPath(DraftStore.FilesDir(meta.Id)),
                Path.GetFullPath(result.Variables["out"].GetMember("files").AsText()),
                "草稿里的本地子动作用草稿的 files/ 当 __files，不落到全局子动作库");
            Check.False(result.Variables.ContainsKey("msg"), "草稿变量不漏到调用方作用域");
        }
        finally
        {
            if (meta != null) DraftStore.Delete(meta.Id, force: true);
        }
    }

    /// <summary>子动作草稿：按默认输入内联跑，声明为 output 的变量回到步骤输出。</summary>
    private static void InlineSubActionDraft()
    {
        DraftMeta? meta = null;
        try
        {
            meta = DraftStore.CreateSubAction("自测内联子动作草稿");
            var draft = new ActionProgram { Name = "自测内联子动作草稿" };
            draft.Variables.Add(new VariableDef
            {
                Key = "who", Type = ValueKind.text, Direction = VariableDirection.input,
                Default = Value.FromText("阿呆"),
            });
            draft.Variables.Add(new VariableDef
            {
                Key = "msg", Type = ValueKind.text, Direction = VariableDirection.output,
            });
            draft.Steps.Add(Step.Of("text").WithText("operation", "upper")
                .WithText("text", "${who}").Output("text", "msg"));
            DraftStore.WriteProgram(meta.Id, draft);

            var registry = TestRegistry.Create(new LTools.Features.Units.Tools.StashModuleUnit(),
                new LTools.Features.Units.Text.TextModuleUnit());
            ActionRunResult result = Run(
                Program(Step.Of("ltools.stash").WithText("operation", "run").WithText("target", meta.Id)
                    .Output("outputs", "out")),
                registry);

            Check.True(result.Ok, "内联跑子动作草稿应成功：" + result.Error);
            Check.Equal("阿呆", result.Variables["out"].GetMember("msg").AsText(),
                "默认输入被播种，output 变量回到步骤输出");
        }
        finally
        {
            if (meta != null) DraftStore.Delete(meta.Id, force: true);
        }
    }

    private static void LocalSubAction()
    {
        var local = new SubActionDef { Id = "print", Name = "本地打印" };
        local.Variables.Add(new VariableDef
        {
            Key = "who", Type = ValueKind.text, Direction = VariableDirection.input,
        });
        local.Variables.Add(new VariableDef
        {
            Key = "msg", Type = ValueKind.text, Direction = VariableDirection.output,
        });
        local.Steps.Add(Step.Of("test.echo").WithText("text", "本地 ${who}").Output("text", "msg"));

        Step call = Step.Of("sub.run")
            .WithText("subAction", "print")
            .WithText("who", "阿呆")
            .Output("msg", "out");

        var program = Program(call);
        program.SubActions.Add(local);

        // 同 id 的全局子动作：本地必须盖住它，证明解析顺序。
        var global = new SubActionDef { Id = "print", Name = "全局打印" };
        global.Variables.Add(new VariableDef
        {
            Key = "who", Type = ValueKind.text, Direction = VariableDirection.input,
        });
        global.Variables.Add(new VariableDef
        {
            Key = "msg", Type = ValueKind.text, Direction = VariableDirection.output,
        });
        global.Steps.Add(Step.Of("test.echo").WithText("text", "全局 ${who}").Output("text", "msg"));

        var options = new ActionRunOptions
        {
            SubActionResolver = id => id == "print" ? global : null,
        };
        ActionRunResult result = Run(program, null, options);

        Check.True(result.Ok, "动作内子动作应成功：" + result.Error);
        Check.Equal("本地 阿呆", result.Variables["out"].AsText(), "本地子动作应优先于同 id 的全局子动作");
    }

    private static void SubActionDepth()
    {
        var recursive = new SubActionDef { Id = "loop", Name = "递归" };
        recursive.Steps.Add(Step.Of("sub.run").WithText("subAction", "loop"));

        var options = new ActionRunOptions
        {
            SubActionResolver = id => id == "loop" ? recursive : null,
        };
        ActionRunResult result = Run(Program(Step.Of("sub.run").WithText("subAction", "loop")), null, options);

        Check.False(result.Ok, "无限递归应失败");
        Check.Contains(result.Error, "子动作调用层数超过上限（8）");
    }

    private static void StartPath()
    {
        var options = new ActionRunOptions { StartPath = "/steps/1" };
        ActionRunResult result = Run(Program(Write("a", "1"), Write("b", "2")), null, options);

        Check.True(result.Ok, "结果应成功：" + result.Error);
        Check.False(result.Variables.ContainsKey("a"), "起点之前的步骤应被跳过");
        Check.Equal("2", result.Variables["b"].AsText(), "起点那一步应执行");

        var bad = new ActionRunOptions { StartPath = "/steps/9" };
        ActionRunResult missing = Run(Program(Write("a", "1")), null, bad);
        Check.Contains(missing.Error, "找不到起点步骤");
    }

    private static void StopBeforePath()
    {
        var traces = new List<StepTrace>();
        var options = new ActionRunOptions { StopBeforePath = "/steps/1", StepTrace = traces.Add };

        ActionRunResult result = Run(Program(Write("a", "1"), Write("b", "2")), null, options);

        Check.True(result.Ok, "结果应成功：" + result.Error);
        Check.Equal("1", result.Variables["a"].AsText(), "停止点之前的步骤应执行");
        Check.False(result.Variables.ContainsKey("b"), "停止点那一步不该执行");
        Check.Equal(1, result.Steps, "只执行停止点之前的步骤");
        Check.Equal(1, traces.Count, "只有停止点之前的轨迹");

        var bad = new ActionRunOptions { StopBeforePath = "/steps/9" };
        ActionRunResult missing = Run(Program(Write("a", "1")), null, bad);
        Check.Contains(missing.Error, "找不到停止点步骤");
    }

    private static void CommentSkipped()
    {
        var echo = TestRegistry.Echo();
        var traces = new List<StepTrace>();

        Step comment = Step.Of("flow.comment").WithText("text", "这里写说明，${不是变量} 也不该被求值");
        Step work = Step.Of("test.echo").WithText("text", "x").Output("text", "out");

        ActionRunResult result = Run(
            Program((VariableDef[]?)null, comment, work),
            TestRegistry.Create(echo),
            new ActionRunOptions { StepTrace = traces.Add });

        Check.True(result.Ok, "结果应成功：" + result.Error);
        Check.Equal(1, echo.Calls, "注释不执行任何动作单元");
        Check.Equal(1, traces.Count, "注释不进轨迹");
        Check.Equal(1, result.Steps, "注释不占执行步数");
    }

    private static void BuiltInVariables()
    {
        const string files = @"C:\ltools-selftest\files";
        var options = new ActionRunOptions { ResourceRoot = files };

        ActionRunResult result = Run(
            Program((VariableDef[]?)null, Write("files", "${__files}"), Write("res", "${__resources}")),
            null, options);

        Check.True(result.Ok, "结果应成功：" + result.Error);
        Check.Equal(files, result.Variables["files"].AsText(), "__files 注入当前资源根");
        Check.Equal(AppPaths.ResourceDir, result.Variables["res"].AsText(),
            "__resources 注入用户资源目录");

        ActionRunResult rejected = Run(Program(new[] { Var("__resources", ValueKind.text) }, Write("x", "1")));
        Check.False(rejected.Ok, "把内置变量声明成用户变量应被拒绝");

        ActionRunResult badOut = Run(Program((VariableDef[]?)null,
            Step.Of("test.echo").WithText("text", "x").Output("text", "__files")));
        Check.False(badOut.Ok, "把输出写进内置变量应被拒绝");
    }

    private static void InitialVariables()
    {
        VariableDef[] variables = { Var("x", ValueKind.number) };
        var options = new ActionRunOptions
        {
            InitialVariables = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase)
            {
                ["x"] = Value.FromText("42"),
                ["undeclared"] = Value.FromText("忽略"),
            },
        };

        ActionRunResult result = Run(Program(variables, Write("done", "1")), null, options);

        Check.True(result.Ok, "结果应成功：" + result.Error);
        Check.Equal(ValueKind.number, result.Variables["x"].Kind, "初始变量应按声明类型转换");
        Check.Equal(42d, result.Variables["x"].AsNumber(), "初始变量值");
        Check.False(result.Variables.ContainsKey("undeclared"), "未声明的初始变量应被忽略");
    }

    private static void Trace()
    {
        VariableDef[] variables = { Var("items", ValueKind.list, Value.FromList(new[] { Value.FromText("a") })) };
        var traces = new List<StepTrace>();
        var options = new ActionRunOptions { StepTrace = traces.Add };

        Step loop = Step.Of("flow.forEach").WithVar("items", "items").Output("item", "cur");
        loop.Body.Add(Step.Of("test.echo").WithVar("text", "cur").Output("text", "last"));

        ActionRunResult result = Run(Program(variables, loop), TestRegistry.Create(), options);

        Check.True(result.Ok, "结果应成功：" + result.Error);
        Check.Equal(2, traces.Count, "一步循环体应各记一条轨迹");

        // 轨迹在步骤**跑完之后**回调（后序）：循环体先到，外层「遍历列表」后到。
        StepTrace body = traces[0];
        StepTrace owner = traces[1];

        Check.Equal("/steps/0/body/0", body.Path, "循环体步骤路径");
        Check.Equal("/steps/0", owner.Path, "顶层步骤路径");
        Check.Contains(body.Label, "循环体");
        Check.True(body.Inputs.ContainsKey("text"), "轨迹应带解析后的参数");
        Check.Equal("a", body.Inputs["text"].AsText(), "参数应是变量展开后的值");
        Check.True(body.Outputs.ContainsKey("text"), "轨迹应带这一步写出的输出键（`out` 的键，不是变量名）");
        Check.Equal("a", body.Outputs["text"].AsText(), "输出键对应运行时写出的值");
    }

    /// <summary>
    /// 「执行后等待」永远只管这一步本身；循环要「每轮歇一下」用它自己的「每轮间隔」。
    /// 用户报过「条件循环上配了执行后等待却看不到任何停顿」——两个设置现在各管各的。
    /// </summary>
    private static void DelayElapses()
    {
        foreach (string unit in new[] { "flow.repeat", "flow.forEach", "flow.while" })
        {
            UnitSpec spec = StepRegistry.Default.Get(unit).Spec;
            InputSpec? interval = spec.Inputs.FirstOrDefault(i => i.Key == "intervalMs");
            Check.True(interval != null, unit + " 应有「每轮间隔」参数");
            Check.False(interval?.Advanced ?? true, unit + " 的「每轮间隔」不该收进高级参数");
        }

        var variables = new[]
        {
            Var("v", ValueKind.text, Value.FromText("")),
            Var("items", ValueKind.list,
                Value.FromList(new[]
                {
                    Value.FromText("a"), Value.FromText("b"), Value.FromText("c"), Value.FromText("d"),
                })),
            Var("n", ValueKind.number, Value.FromNumber(0)),
        };

        // 步骤级等待：循环步骤上填的仍是**整段**跑完后等一次（3 轮 × 250 若按轮会是 750）。
        Step repeatWithDelay = Step.Of("flow.repeat").With("count", StepArg.FromNumber(3));
        repeatWithDelay.DelayMs = 250;

        // 循环体里的「如果」配执行后等待：它是普通步骤，两轮各等一次。
        Step bodyIf = Condition("a", "equals", "a");
        bodyIf.DelayMs = 250;
        bodyIf.Then.Add(Step.Of("test.mark"));
        Step repeatWithIf = Step.Of("flow.repeat").With("count", StepArg.FromNumber(2));
        repeatWithIf.Body.Add(bodyIf);

        // 「每轮间隔」：n 轮只等 n-1 次（最后一轮跑完不等）。4 轮 → 3 次 = 600ms。
        Step repeatInterval = Step.Of("flow.repeat")
            .With("count", StepArg.FromNumber(4))
            .With("intervalMs", StepArg.FromNumber(200));
        Step forEachInterval = Step.Of("flow.forEach")
            .WithVar("items", "items")
            .With("intervalMs", StepArg.FromNumber(200));

        // 条件循环：n 从 0 数到 4，每轮 +1（假单元自增，不碰真实取值单元）。
        var increment = new FakeUnit("test.inc", "自增测试",
            inputs: new[] { new InputSpec("value", "值", ValueKind.number, Default: Value.FromNumber(0)) },
            outputs: new[] { new OutputSpec("value", "值", ValueKind.number) },
            run: (step, args) => step.SetOutput("value", Value.FromNumber(args.Number("value") + 1)));
        Step whileInterval = Step.Of("flow.while")
            .With("intervalMs", StepArg.FromNumber(200));
        whileInterval.When.Rows.Add(ConditionRow.Of(StepArg.FromVar("n"), "less", StepArg.FromNumber(4)));
        whileInterval.Body.Add(Step.Of("test.inc").WithVar("value", "n").Output("value", "n"));

        // 第一轮就跳出：一次间隔都不该等（间隔只发生在两轮之间）。
        Step breakFirst = Step.Of("flow.repeat")
            .With("count", StepArg.FromNumber(5))
            .With("intervalMs", StepArg.FromNumber(5_000));
        breakFirst.Body.Add(Step.Of("flow.break"));

        // 不填「每轮间隔」（默认 0）：一轮都不等。
        Step noInterval = Step.Of("flow.repeat").With("count", StepArg.FromNumber(3));

        foreach (var (name, step, vars, least, atMost) in new (string, Step, VariableDef[], int, int)[]
                 {
                     ("普通单元的执行后等待", StepOfWithDelay("test.mark", 250), Array.Empty<VariableDef>(), 200, 0),
                     ("流程单元（设置变量）", StepOfWithDelay("flow.set", 250)
                         .WithText("name", "v").WithText("value", "x"), variables, 200, 0),
                     ("循环步骤的执行后等待（整段一次）", repeatWithDelay, Array.Empty<VariableDef>(), 200, 600),
                     ("循环体里的如果（两轮各等一次）", repeatWithIf, Array.Empty<VariableDef>(), 400, 0),
                     ("重复的每轮间隔（4 轮 3 次）", repeatInterval, Array.Empty<VariableDef>(), 550, 750),
                     ("遍历列表的每轮间隔（4 项 3 次）", forEachInterval, variables, 550, 750),
                     ("条件循环的每轮间隔（4 轮 3 次）", whileInterval, variables, 550, 750),
                     ("第一轮就跳出不等间隔", breakFirst, Array.Empty<VariableDef>(), 0, 200),
                     ("每轮间隔默认 0", noInterval, Array.Empty<VariableDef>(), 0, 200),
                 })
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            ActionRunResult result = Run(Program(vars, step),
                TestRegistry.Create(TestRegistry.Mark(), increment));
            watch.Stop();
            Check.True(result.Ok, name + "应成功：" + result.Error);
            if (least > 0)
                Check.True(watch.ElapsedMilliseconds >= least,
                    $"{name}应至少等 {least} 毫秒（实测 {watch.ElapsedMilliseconds}）");
            if (atMost > 0)
                Check.True(watch.ElapsedMilliseconds < atMost,
                    $"{name}不该多等（上限 {atMost}，实测 {watch.ElapsedMilliseconds}）");
        }

        static Step StepOfWithDelay(string unit, int ms)
        {
            Step step = Step.Of(unit);
            step.DelayMs = ms;
            return step;
        }
    }

    private static void StopCancelsDelay()
    {
        using var cts = new CancellationTokenSource();
        var cancel = new FakeUnit("test.cancel", "取消测试", run: (_, _) => cts.Cancel());
        Step step = Step.Of("test.cancel");
        step.DelayMs = 5_000;

        ActionRunResult result = Run(Program(step), TestRegistry.Create(cancel),
            new ActionRunOptions { Token = cts.Token });

        Check.True(result.Stopped, "token 取消后应记为已停止");
        Check.Contains(result.Error, "已停止");
    }

    /// <summary>「每轮间隔」也是可取消的等待：按停止热键不该再把 5 秒等完。</summary>
    private static void StopCancelsLoopInterval()
    {
        using var cts = new CancellationTokenSource();
        var cancel = new FakeUnit("test.cancel", "取消测试", run: (_, _) => cts.Cancel());
        Step loop = Step.Of("flow.repeat")
            .With("count", StepArg.FromNumber(3))
            .With("intervalMs", StepArg.FromNumber(5_000));
        loop.Body.Add(Step.Of("test.cancel"));

        var watch = System.Diagnostics.Stopwatch.StartNew();
        ActionRunResult result = Run(Program(loop), TestRegistry.Create(cancel),
            new ActionRunOptions { Token = cts.Token });
        watch.Stop();

        Check.True(result.Stopped, "每轮间隔应按停止热键中止");
        Check.True(watch.ElapsedMilliseconds < 2_000,
            $"取消之后不该再把 5 秒等完（实测 {watch.ElapsedMilliseconds}）");
    }

    private static void FlowStop()
    {
        FakeUnit mark = TestRegistry.Mark();
        ActionRunResult result = Run(Program(Step.Of("flow.stop"), Step.Of("test.mark")), TestRegistry.Create(mark));

        Check.True(result.Stopped, "流程停止应记为已停止");
        Check.False(result.Ok, "已停止不算成功");
        Check.Equal(0, mark.Calls, "停止之后的步骤不该执行");
    }

    private static void ReturnAtTop()
    {
        ActionRunResult result = Run(Program(Step.Of("flow.return")));

        Check.False(result.Ok, "动作里用返回应失败");
        Check.Contains(result.Error, "只能出现在子动作里");
    }

    private static void UnknownUnit()
    {
        ActionRunResult result = Run(Program(Step.Of("nope.nothing")));

        Check.False(result.Ok, "未知动作单元应失败");
        Check.Contains(result.Error, "未知的动作单元");
    }

    // ============ 慢步骤看门狗（P1） ============

    private static void SlowStepReported()
    {
        var reports = new List<SlowStepInfo>();
        var options = new ActionRunOptions
        {
            SlowStepWarn = TimeSpan.FromMilliseconds(250),
            OnSlowStep = info => { lock (reports) reports.Add(info); },
        };

        Step step = Step.Of("test.slow").With("ms", StepArg.FromNumber(1500));
        ActionRunResult result = Run(Program(step), null, options);

        Check.True(result.Ok, "慢步骤本身应正常跑完：" + result.Error);
        Check.Equal(1, reports.Count, "1.5 秒的步骤应恰好报一次");
        if (reports.Count == 0) return;

        Check.Equal("/steps/0", reports[0].Path, "步骤路径");
        Check.Equal("#1", reports[0].Label, "慢步骤位置应是第 1 步");
        Check.Equal("test.slow", reports[0].UnitKey, "动作单元键");
        Check.True(reports[0].Elapsed >= TimeSpan.FromSeconds(1), "报告时的耗时应该已经超过 1 秒");
    }

    private static void SlowStepOncePerPath()
    {
        var reports = new List<SlowStepInfo>();
        var options = new ActionRunOptions
        {
            SlowStepWarn = TimeSpan.FromMilliseconds(250),
            OnSlowStep = info => { lock (reports) reports.Add(info); },
        };

        Step loop = Step.Of("flow.repeat").With("count", StepArg.FromNumber(3));
        loop.Body.Add(Step.Of("test.slow").With("ms", StepArg.FromNumber(700)));

        ActionRunResult result = Run(Program(loop), null, options);

        Check.True(result.Ok, "循环应正常跑完：" + result.Error);
        Check.Equal(1, reports.Count, "同一行循环多轮只报一次（按步骤路径去重）");
        if (reports.Count > 0)
            Check.Equal("/steps/0/body/0", reports[0].Path, "报的是循环体里那一行");
    }

    private static void SlowStepFast()
    {
        var reports = new List<SlowStepInfo>();
        var options = new ActionRunOptions
        {
            SlowStepWarn = TimeSpan.FromMilliseconds(200),
            OnSlowStep = info => { lock (reports) reports.Add(info); },
        };

        Step step = Step.Of("test.slow").With("ms", StepArg.FromNumber(20));
        ActionRunResult result = Run(Program(step), null, options);

        Check.True(result.Ok, "快步骤应成功：" + result.Error);
        Check.Equal(0, reports.Count, "20 毫秒的步骤不该报慢");
    }

    /// <summary>
    /// 等用户（窗口动作 / 参数框）不是慢步骤：等待期不报；恢复后按实际执行时间算。
    /// </summary>
    private static void UserWaitPausesSlowWatch()
    {
        // 只看等待期：跑 1.5 秒但整段都在等用户，不该报。
        var waitingReports = new List<SlowStepInfo>();
        int waits = 0;
        var waitUnit = new FakeUnit("test.wait", "等用户", run: (step, _) =>
        {
            using (step.State.WaitForUser()) Thread.Sleep(1500);
        });
        var waitingOptions = new ActionRunOptions
        {
            SlowStepWarn = TimeSpan.FromMilliseconds(100),
            OnSlowStep = info => { lock (waitingReports) waitingReports.Add(info); },
            OnUserWait = value => { if (value) Interlocked.Increment(ref waits); else Interlocked.Decrement(ref waits); },
        };

        ActionRunResult result = Run(Program(Step.Of("test.wait")),
            TestRegistry.Create(waitUnit), waitingOptions);

        Check.True(result.Ok, "等用户不应中断运行：" + result.Error);
        Check.Equal(0, waitingReports.Count, "等待期不计慢步骤");
        Check.Equal(0, Volatile.Read(ref waits), "等待结束后状态复位");

        // 恢复后再跑 1 秒：报一次，且耗时不含前面等用户的 0.8 秒。
        var afterReports = new List<SlowStepInfo>();
        var afterUnit = new FakeUnit("test.wait", "等用户", run: (step, _) =>
        {
            using (step.State.WaitForUser()) Thread.Sleep(800);
            Thread.Sleep(1000);
        });
        var afterOptions = new ActionRunOptions
        {
            SlowStepWarn = TimeSpan.FromMilliseconds(100),
            OnSlowStep = info => { lock (afterReports) afterReports.Add(info); },
        };

        ActionRunResult after = Run(Program(Step.Of("test.wait")),
            TestRegistry.Create(afterUnit), afterOptions);

        Check.True(after.Ok, "等待后继续执行应成功：" + after.Error);
        Check.Equal(1, afterReports.Count, "恢复后跑满阈值应恰好报一次");
        if (afterReports.Count > 0)
            Check.True(afterReports[0].Elapsed < TimeSpan.FromMilliseconds(700),
                "报告耗时不该包含等待用户的 0.8 秒（实际 " + afterReports[0].Elapsed.TotalMilliseconds.ToString("F0") + " ms）");
    }

    private static void SlowStepOff()
    {
        var reports = new List<SlowStepInfo>();
        var options = new ActionRunOptions
        {
            SlowStepWarn = TimeSpan.Zero,   // 0 = 关掉看门狗
            OnSlowStep = info => { lock (reports) reports.Add(info); },
        };

        Step step = Step.Of("test.slow").With("ms", StepArg.FromNumber(1200));
        ActionRunResult result = Run(Program(step), null, options);

        Check.True(result.Ok, "关掉看门狗后慢步骤照常跑完：" + result.Error);
        Check.Equal(0, reports.Count, "SlowStepWarn = 0 时不该有任何回调");
    }

    // ============ 失败重试（P2） ============

    private static void RetrySucceeds()
    {
        FakeUnit unit = TestRegistry.Flaky(failures: 2);
        var traces = new List<StepTrace>();
        var options = new ActionRunOptions { StepTrace = t => { lock (traces) traces.Add(t); } };

        Step step = Step.Of("test.flaky").WithText("message", "还没出现");
        step.Retry = 2;
        step.RetryDelayMs = 10;

        ActionRunResult result = Run(Program(step), TestRegistry.Create(unit), options);

        Check.True(result.Ok, "前两次失败、第三次应成功：" + result.Error);
        Check.Equal(3, unit.Calls, "应尝试 3 次");
        Check.Equal(1, traces.Count, "一步只发一条轨迹（中间的重试不各自成行）");

        if (traces.Count == 0) return;
        Check.Equal(StepTraceStatus.ok, traces[0].Status, "最终状态是成功");
        Check.Equal(3, traces[0].Attempt, "轨迹记第几次尝试");
        Check.Equal(3, traces[0].MaxAttempts, "retry = 2 → 最多 3 次");
    }

    private static void RetryExhausted()
    {
        var traces = new List<StepTrace>();
        var options = new ActionRunOptions { StepTrace = t => { lock (traces) traces.Add(t); } };

        FakeUnit stopUnit = TestRegistry.Flaky(failures: 99);
        Step stopStep = Step.Of("test.flaky").WithText("message", "一直没好");
        stopStep.Retry = 2;
        stopStep.RetryDelayMs = 5;

        ActionRunResult stop = Run(Program(stopStep), TestRegistry.Create(stopUnit), options);

        Check.False(stop.Ok, "一直失败、默认策略是中止");
        Check.Equal(3, stopUnit.Calls, "1 次 + 重试 2 次");
        Check.True(traces.Count > 0, "应有一条轨迹");
        if (traces.Count > 0)
        {
            Check.Equal(StepTraceStatus.failed, traces[^1].Status, "最终状态是失败");
            Check.Equal(3, traces[^1].Attempt, "最后一次尝试");
        }

        FakeUnit continueUnit = TestRegistry.Flaky(failures: 99);
        Step continueStep = Step.Of("test.flaky").WithText("message", "一直没好");
        continueStep.Retry = 1;
        continueStep.RetryDelayMs = 5;
        continueStep.OnFail = FailMode.@continue;

        ActionRunResult cont = Run(Program(continueStep), TestRegistry.Create(continueUnit));

        Check.True(cont.Ok, "「失败继续」时整体仍算成功：" + cont.Error);
        Check.Equal(2, continueUnit.Calls, "retry = 1 → 共尝试 2 次");
    }

    private static void RetryWaitCancellable()
    {
        using var cts = new CancellationTokenSource();
        var unit = new FakeUnit("test.cancel", "取消测试", run: (_, _) =>
        {
            cts.Cancel();
            throw new ActionException("先失败一次");
        });

        Step step = Step.Of("test.cancel");
        step.Retry = 5;
        step.RetryDelayMs = 30_000;   // 真等下去自测会卡半分钟

        long started = Environment.TickCount64;
        ActionRunResult result = Run(Program(step), TestRegistry.Create(unit),
            new ActionRunOptions { Token = cts.Token });
        long elapsed = Environment.TickCount64 - started;

        Check.True(result.Stopped, "重试等待期间被停止应算「已停止」");
        Check.Equal(1, unit.Calls, "停止后不再重试");
        Check.True(elapsed < 5000, $"不该等满 30 秒（实际 {elapsed} ms）");
    }

    // ============ 重试条件（retryOn，P5） ============

    private static void RetryOnMatches()
    {
        FakeUnit unit = TestRegistry.Flaky(failures: 2, kind: ActionErrorKind.notFound);
        Step step = Step.Of("test.flaky").WithText("message", "还没出来");
        step.Retry = 2;
        step.RetryDelayMs = 5;
        step.RetryOn = "notFound,timeout";

        ActionRunResult result = Run(Program(step), TestRegistry.Create(unit));

        Check.True(result.Ok, "「未找到」在重试范围里，应该重试到成功：" + result.Error);
        Check.Equal(3, unit.Calls, "应该试 3 次");
    }

    private static void RetryOnSkips()
    {
        FakeUnit unit = TestRegistry.Flaky(failures: 99, kind: ActionErrorKind.precondition);
        Step step = Step.Of("test.flaky").WithText("message", "参数不对");
        step.Retry = 5;
        step.RetryDelayMs = 5;
        step.RetryOn = "notFound,timeout";

        ActionRunResult result = Run(Program(step), TestRegistry.Create(unit));

        Check.False(result.Ok, "前置条件不在重试范围，应该直接失败");
        Check.Equal(1, unit.Calls, "不在重试范围时只试一次，别白等 5 次");
        Check.Equal(ActionErrorKind.precondition, result.ErrorKind, "失败性质要带上来");
    }

    private static void RetryOnEmptyRetriesAny()
    {
        FakeUnit unit = TestRegistry.Flaky(failures: 1, kind: ActionErrorKind.precondition);
        Step step = Step.Of("test.flaky").WithText("message", "再来一次就好");
        step.Retry = 1;
        step.RetryDelayMs = 5;

        ActionRunResult result = Run(Program(step), TestRegistry.Create(unit));

        Check.True(result.Ok, "没写重试条件 = 任何失败都重试（老行为）：" + result.Error);
        Check.Equal(2, unit.Calls, "应该试 2 次");
    }

    private static void LastErrorStepRecorded()
    {
        Step failing = Step.Of("test.flaky").WithText("message", "没找到窗口");
        failing.OnFail = FailMode.@continue;

        Step read = Step.Of("flow.lastErrorStep")
            .Output("label", "where")
            .Output("unit", "who")
            .Output("kind", "why");

        var options = new ActionRunOptions();
        ActionRunResult result = Run(Program(failing, read), TestRegistry.Create(
            TestRegistry.Flaky(failures: 99, kind: ActionErrorKind.notFound)), options);

        Check.True(result.Ok, "失败继续之后这一步应该能读到结果：" + result.Error);
        Check.Equal("#1", result.Variables["where"].AsText(), "位置要指到失败的那一步");
        Check.Equal("时好时坏测试", result.Variables["who"].AsText(), "动作单元名");
        Check.Equal("未找到", result.Variables["why"].AsText(), "失败性质");
    }


    // ============ 动作级默认步骤选项 ============

    private static void StepDefaultsApplied()
    {
        var contProgram = Program(
            new Step { Unit = "test.fail", In = { ["message"] = StepArg.FromText("boom") } },
            Step.Of("flow.lastError").Output("text", "err"));
        contProgram.StepDefaults.OnFail = FailMode.@continue;

        ActionRunResult cont = Run(contProgram);
        Check.True(cont.Ok, "动作级默认失败继续应继续下一步：" + cont.Error);
        Check.Equal("boom", cont.Variables["err"].AsText(), "动作级默认失败继续后能读到错误");

        FakeUnit flaky = TestRegistry.Flaky(failures: 2);
        var retryProgram = Program(Step.Of("test.flaky").WithText("message", "默认重试"));
        retryProgram.StepDefaults.Retry = 2;
        retryProgram.StepDefaults.RetryDelayMs = 5;

        ActionRunResult retried = Run(retryProgram, TestRegistry.Create(flaky));
        Check.True(retried.Ok, "动作级默认重试应生效：" + retried.Error);
        Check.Equal(3, flaky.Calls, "动作级默认重试 2 次 = 共 3 次尝试");

        var delayProgram = Program(Write("v", "1"));
        delayProgram.StepDefaults.DelayMs = 150;
        long started = Environment.TickCount64;
        ActionRunResult delayed = Run(delayProgram);
        long elapsed = Environment.TickCount64 - started;
        Check.True(delayed.Ok, "动作级默认等待后应成功：" + delayed.Error);
        Check.True(elapsed >= 120, $"动作级默认等待应真的等 150ms（实际 {elapsed}ms）");

        // 循环体里的步骤同样沿用动作级默认。
        Step loop = Step.Of("flow.repeat").With("count", StepArg.FromNumber(2));
        loop.Body.Add(new Step { Unit = "test.fail", In = { ["message"] = StepArg.FromText("loop") } });
        var nested = Program(loop);
        nested.StepDefaults.OnFail = FailMode.@continue;
        ActionRunResult nestedRun = Run(nested);
        Check.True(nestedRun.Ok, "循环体应继承动作级失败继续：" + nestedRun.Error);
    }

    private static void StepOverridesDefaults()
    {
        FakeUnit flaky = TestRegistry.Flaky(failures: 99);
        Step step = Step.Of("test.flaky").WithText("message", "显式覆盖");
        step.OnFail = FailMode.stop;
        step.DelayMs = 0;
        step.Retry = 0;
        step.RetryDelayMs = 5;

        var program = Program(step);
        program.StepDefaults.OnFail = FailMode.@continue;
        program.StepDefaults.DelayMs = 1000;
        program.StepDefaults.Retry = 3;
        program.StepDefaults.RetryDelayMs = 500;

        long started = Environment.TickCount64;
        ActionRunResult result = Run(program, TestRegistry.Create(flaky));
        long elapsed = Environment.TickCount64 - started;

        Check.False(result.Ok, "显式失败停止覆盖动作默认继续");
        Check.Equal(1, flaky.Calls, "显式重试 0 覆盖动作默认重试 3 次");
        Check.True(elapsed < 500, $"显式等待 0 覆盖动作默认 1000ms（实际 {elapsed}ms）");

        Step cont = new() { Unit = "test.fail", In = { ["message"] = StepArg.FromText("boom") } };
        cont.OnFail = FailMode.@continue;
        var contProgram = Program(cont, Step.Of("flow.lastError").Output("text", "err"));
        contProgram.StepDefaults.OnFail = FailMode.stop;
        ActionRunResult contResult = Run(contProgram);
        Check.True(contResult.Ok, "显式失败继续覆盖动作默认停止：" + contResult.Error);
        Check.Equal("boom", contResult.Variables["err"].AsText(), "显式覆盖后继续执行下一步");

        FakeUnit flaky2 = TestRegistry.Flaky(failures: 1);
        Step retryStep = Step.Of("test.flaky").WithText("message", "显式重试");
        retryStep.Retry = 1;
        retryStep.RetryDelayMs = 5;
        var retryProgram = Program(retryStep);
        retryProgram.StepDefaults.Retry = 0;
        ActionRunResult retryResult = Run(retryProgram, TestRegistry.Create(flaky2));
        Check.True(retryResult.Ok, "显式重试覆盖动作默认 0：" + retryResult.Error);
        Check.Equal(2, flaky2.Calls, "显式重试 1 次 = 共 2 次尝试");
    }

    private static void StepDefaultsPropagation()
    {
        // 子动作没有动作级默认：用内置默认，不继承调用方动作的默认等待。
        var sub = new SubActionDef { Id = "fast-sub", Name = "子动作默认" };
        sub.Steps.Add(Echo("子动作"));
        var program = new ActionProgram { Name = "调用子动作" };
        program.SubActions.Add(sub);
        Step call = Step.Of("sub.run").WithText("subAction", "fast-sub");
        call.DelayMs = 0;
        program.Steps.Add(call);
        program.StepDefaults.DelayMs = 500;

        long started = Environment.TickCount64;
        ActionRunResult result = Run(program);
        long elapsed = Environment.TickCount64 - started;
        Check.True(result.Ok, "子动作应按内置默认跑完：" + result.Error);
        Check.True(elapsed < 350, $"子动作不继承调用方默认等待 500ms（实际 {elapsed}ms）");

        // 脚本里按单元调用（RunUnit）继承调用方上下文的默认。
        var engine = new ActionEngine(TestRegistry.Create());
        var state = new ActionRunState(new ActionRunOptions(), new ActionProgram { Name = "脚本调用" });
        var caller = new StepContext(engine, state, new VariableScope(), Step.Of("test.fail"))
        {
            StepDefaults = new ActionStepDefaults { OnFail = FailMode.@continue },
        };
        Dictionary<string, Value> unitResult = engine.RunUnit(caller, "test.fail",
            new Dictionary<string, Value> { ["message"] = Value.FromText("boom") });
        Check.Equal(0, unitResult.Count, "RunUnit 继承上下文默认失败继续，不抛错");

        // 内联草稿用草稿自己的 StepDefaults，不受调用方默认干扰。
        var draft = new ActionProgram { Name = "内联草稿" };
        draft.StepDefaults.OnFail = FailMode.@continue;
        draft.Steps.Add(new Step { Unit = "test.fail", In = { ["message"] = StepArg.FromText("draft") } });
        var stopCaller = new StepContext(engine, new ActionRunState(new ActionRunOptions(), program),
            new VariableScope(), Step.Of("flow.stop"))
        {
            StepDefaults = new ActionStepDefaults { OnFail = FailMode.stop },
        };
        IReadOnlyDictionary<string, Value> inline = engine.RunProgramInline(stopCaller, draft, "草稿", null);
        Check.True(inline.ContainsKey(ActionVariables.FilesDir),
            "RunProgramInline 用草稿动作级默认继续，不按调用方默认停止");
    }

    // ============ 等待窗口（window 的 wait 操作，P5-B） ============

    private static void WindowWaitNeedsTarget()
    {
        var registry = new StepRegistry();
        registry.Register(new LTools.Features.Units.Windows.WindowModuleUnit());

        ActionRunResult result = Run(Program(Step.Of("window").WithText("operation", "wait")), registry);

        Check.False(result.Ok, "标题和类名都没填应当报错");
        Check.Equal(ActionErrorKind.precondition, result.ErrorKind, "缺参数是前置条件");
        Check.Contains(result.Error, "标题包含");
    }

    private static void WindowWaitMissingIsNotFailure()
    {
        var registry = new StepRegistry();
        registry.Register(new LTools.Features.Units.Windows.WindowModuleUnit());

        Step step = Step.Of("window").WithText("operation", "wait")
            .WithText("title", "LTools 自测里不存在的窗口标题 0xNOPE")
            .With("timeoutMs", StepArg.FromNumber(0))
            .With("intervalMs", StepArg.FromNumber(20))
            .Output("found", "waitFound")
            .Output("title", "waitTitle")
            .Output("handle", "waitHandle")
            .Output("elapsed", "waitElapsed");

        ActionRunResult result = Run(Program(step), registry);

        Check.True(result.Ok, "等不到窗口只是 found = false，不该失败：" + result.Error);
        Check.False(result.Variables["waitFound"].AsBool(), "found = false");
        Check.Equal("", result.Variables["waitTitle"].AsText(), "没找到时标题为空");
        Check.Equal(0, result.Variables["waitHandle"].AsNumber(), "没找到时句柄为 0");
        Check.True(result.Variables["waitElapsed"].AsNumber() >= 0, "等了多久要写出来（超时也是 0 起算）");
    }

    /// <summary>五种等待条件的判定与进程名归一（纯函数，不依赖屏幕上真有什么窗口）。</summary>
    private static void WindowWaitConditions()
    {
        Check.Equal(WindowModuleUnit.WindowWaitCondition.appear, WindowModuleUnit.ParseCondition(null), "没填条件按「出现」");
        Check.Equal(WindowModuleUnit.WindowWaitCondition.gone, WindowModuleUnit.ParseCondition(" GONE "), "英文键不区分大小写");
        Check.Equal(WindowModuleUnit.WindowWaitCondition.foreground, WindowModuleUnit.ParseCondition("foreground"), "成为前台");
        Check.Equal(WindowModuleUnit.WindowWaitCondition.minimized, WindowModuleUnit.ParseCondition("minimized"), "最小化");
        Check.Equal(WindowModuleUnit.WindowWaitCondition.restored, WindowModuleUnit.ParseCondition("restored"), "恢复");

        Check.True(WindowModuleUnit.Satisfied(WindowModuleUnit.WindowWaitCondition.appear, 1, false, false, true), "出现：有窗口就算到");
        Check.False(WindowModuleUnit.Satisfied(WindowModuleUnit.WindowWaitCondition.appear, 0, false, false, true), "出现：没有窗口不算");
        Check.True(WindowModuleUnit.Satisfied(WindowModuleUnit.WindowWaitCondition.gone, 0, false, false, false), "消失：一个都没有才算到");
        Check.False(WindowModuleUnit.Satisfied(WindowModuleUnit.WindowWaitCondition.gone, 1, false, true, false), "消失：还有窗口不算");
        Check.True(WindowModuleUnit.Satisfied(WindowModuleUnit.WindowWaitCondition.foreground, 1, true, false, true), "前台：前台窗口匹配");
        Check.False(WindowModuleUnit.Satisfied(WindowModuleUnit.WindowWaitCondition.foreground, 1, false, false, true), "前台：有窗口但不在前台");
        Check.True(WindowModuleUnit.Satisfied(WindowModuleUnit.WindowWaitCondition.minimized, 2, false, true, true), "最小化：任意一个最小化");
        Check.False(WindowModuleUnit.Satisfied(WindowModuleUnit.WindowWaitCondition.minimized, 1, false, false, true), "最小化：都不最小化");
        Check.True(WindowModuleUnit.Satisfied(WindowModuleUnit.WindowWaitCondition.restored, 2, false, true, true), "恢复：有没最小化的就行");
        Check.False(WindowModuleUnit.Satisfied(WindowModuleUnit.WindowWaitCondition.restored, 1, false, true, false), "恢复：全都最小化不算");

        Check.Throws<ActionException>(() => WindowModuleUnit.ParseCondition("bogus"), "未知条件要报错");

        Check.Equal("Notepad", WindowFinder.NormalizeExe(" Notepad.EXE "), "进程名去掉 .exe 与空白");
        Check.Equal("", WindowFinder.NormalizeExe("   "), "空进程名仍是空");
    }

    /// <summary>只填进程名也算指定了目标；找不到就是 done = false，不报错。</summary>
    private static void WindowWaitByProcess()
    {
        var registry = new StepRegistry();
        registry.Register(new LTools.Features.Units.Windows.WindowModuleUnit());

        Step step = Step.Of("window").WithText("operation", "wait")
            .WithText("exe", "ltools-selftest-no-such-process")
            .WithText("condition", "minimized")
            .With("timeoutMs", StepArg.FromNumber(0))
            .Output("done", "waitDone")
            .Output("count", "waitCount")
            .Output("foreground", "waitForeground")
            .Output("exe", "waitExe");

        ActionRunResult result = Run(Program(step), registry);

        Check.True(result.Ok, "只填进程名也算指定了目标：" + result.Error);
        Check.False(result.Variables["waitDone"].AsBool(), "没有这个进程：没等到最小化");
        Check.Equal(0, result.Variables["waitCount"].AsNumber(), "匹配数为 0");
        Check.False(result.Variables["waitForeground"].AsBool(), "前台窗口不是它");
        Check.Equal("", result.Variables["waitExe"].AsText(), "没找到时进程名为空");
    }

    private static void WindowWaitUnknownCondition()
    {
        var registry = new StepRegistry();
        registry.Register(new LTools.Features.Units.Windows.WindowModuleUnit());

        Step step = Step.Of("window").WithText("operation", "wait")
            .WithText("title", "LTools 自测里不存在的窗口标题 0xNOPE")
            .WithText("condition", "bogus")
            .With("timeoutMs", StepArg.FromNumber(0));

        ActionRunResult result = Run(Program(step), registry);

        Check.False(result.Ok, "未知条件要报错");
        Check.Equal(ActionErrorKind.precondition, result.ErrorKind, "未知条件是前置条件");
        Check.Contains(result.Error, "未知等待条件");
    }

    // ============ 工具 ============
    private static ActionRunResult Run(ActionProgram program, StepRegistry? registry = null, ActionRunOptions? options = null) =>
        new ActionEngine(registry ?? TestRegistry.Create()).Run(program, options);

    private static ActionProgram Program(params Step[] steps) => Program(null, steps);

    private static ActionProgram Program(VariableDef[]? variables, params Step[] steps)
    {
        var program = new ActionProgram { Name = "测试动作" };
        if (variables != null) program.Variables.AddRange(variables);
        program.Steps.AddRange(steps);
        return program;
    }

    private static VariableDef Var(string key, ValueKind kind, Value? value = null) =>
        new() { Key = key, Type = kind, Default = value };

    private static Step Echo(string text) => Step.Of("test.echo").WithText("text", text);

    private static Step Write(string name, string value) =>
        Step.Of("test.scope").WithText("name", name).WithText("value", value);
}
