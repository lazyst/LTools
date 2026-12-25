using LTools.Core.Actions;
using LTools.Views;

namespace LTools.Core.SelfTest;

/// <summary>
/// P4「结构统一」的纯逻辑：可见性单一模型（选项门槛 + 附加条件 + 声明自检）、
/// 子步骤归属（<see cref="StepBody"/>）在引擎 / 校验器 / 步骤文本三处同一口径。
/// </summary>
internal static class StructureSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("structure", "可见性：选项门槛与附加条件", Visibility));
        cases.Add(new("structure", "可见性：声明自检拦坏声明", VisibilityLint));
        cases.Add(new("structure", "条件：右值只给二元比较", ConditionRight));
        cases.Add(new("structure", "子步骤：声明之外的子列表", BodyRules));
        cases.Add(new("structure", "子步骤：步骤组规则与分组链", GroupRules));
        cases.Add(new("structure", "子步骤：位置与首条问题", BodyFirstProblem));
        cases.Add(new("structure", "步骤位置：扁平步号 + 分支链", LocatorPositions));
        cases.Add(new("structure", "子步骤：步骤文本解析拒绝", BodyStepText));
        cases.Add(new("structure", "子步骤：校验器报 error", BodyValidator));
        cases.Add(new("structure", "子步骤：引擎不静默忽略", BodyEngine));
        cases.Add(new("structure", "参数冻结：三态与改用固定值", ArgFreezeStates));
        cases.Add(new("structure", "参数冻结：来源文案", ArgFreezeSources));
        cases.Add(new("structure", "失败分类：解析 / 规范化 / 重试判定", ErrorKinds));
    }

    // ============ 可见性 ============

    private static void Visibility()
    {
        UnitSpec spec = VisibilitySpec();

        var click = Args(("operation", "click"));
        Check.True(VisibleWhen.IsVisible(spec.Inputs[1], click, spec), "单击：x 可见");
        Check.False(VisibleWhen.IsVisible(spec.Inputs[2], click, spec), "单击：y 不可见");

        var drag = Args(("operation", "drag"));
        Check.True(VisibleWhen.IsVisible(spec.Inputs[2], drag, spec), "拖动：y 可见");

        var missing = Args();
        Check.False(VisibleWhen.IsVisible(spec.Inputs[2], missing, spec), "驱动键缺失时按默认值判定");

        var unknown = Args(("operation", "weird"));
        Check.True(VisibleWhen.IsVisible(spec.Inputs[2], unknown, spec), "认不出的旧值按可见处理");

        // 附加条件与选项门槛按 AND：布尔开关成立、但选项没启用该参数时仍然隐藏。
        var extraOn = Args(("operation", "click"));
        extraOn["flag"] = StepArg.FromBool(true);
        Check.True(VisibleWhen.IsVisible(spec.Inputs[3], extraOn, spec), "附加条件成立且没被选项管：显示");

        var gatedOff = Args(("operation", "click"));
        gatedOff["flag"] = StepArg.FromBool(true);
        Check.False(VisibleWhen.IsVisible(spec.Inputs[4], gatedOff, spec), "选项没启用时附加条件成立也不显示");

        var gatedOn = Args(("operation", "drag"));
        gatedOn["flag"] = StepArg.FromBool(true);
        Check.True(VisibleWhen.IsVisible(spec.Inputs[4], gatedOn, spec), "选项启用 + 附加条件成立：显示");
    }

    private static void VisibilityLint()
    {
        // 引用不存在的参数：注册时就该报，而不是运行期「某个参数永远不显示」。
        ActionException missingKey = Check.Throws<ActionException>(
            () => VisibilitySpec(extraWhen: "nope == true").Validate(), "引用不存在的参数应报错");
        Check.Contains(missingKey.Message, "不存在的参数");

        // 解析不了的写法。
        ActionException bad = Check.Throws<ActionException>(
            () => VisibilitySpec(extraWhen: "flag = true").Validate(), "解析不了的可见条件应报错");
        Check.Contains(bad.Message, "解析不了");

        // 带引号的枚举字面量必须在 Options 里。
        ActionException notOption = Check.Throws<ActionException>(
            () => VisibilitySpec(extraWhen: "operation == 'nope'").Validate(), "枚举字面量不在 Options 里应报错");
        Check.Contains(notOption.Message, "不是");

        // 合法声明不报错（含 || 与 in）。
        VisibilitySpec(extraWhen: "operation in ('click','drag') || flag == true").Validate();
        Check.True(true, "合法声明通过自检");

        // 真实动作单元：右值改走 OptionParams 之后声明仍然自检通过。
        StepRegistry.Default.TryGet("flow.if", out var flowIf);
        flowIf.Spec.Validate();
        Check.True(true, "flow.if 声明自检通过");
    }

    private static void ConditionRight()
    {
        StepRegistry.Default.TryGet("flow.if", out var unit);
        UnitSpec spec = unit.Spec;

        // 条件不是步骤参数：in 里不再有 left / op / right / negate
        Check.True(spec.Conditioned, "flow.if 带条件组");
        Check.False(spec.Inputs.Any(i => i.Key is "left" or "op" or "right" or "negate"),
            "条件不再声明成参数");

        // 比较方式的候选与「要不要右值」都只有一份；显式否定可用，found / active 类不保留。
        Check.Equal(
            "equals,notEquals,contains,notContains,startsWith,endsWith,regex,isEmpty,isNotEmpty,greater,less,greaterOrEqual,lessOrEqual,isTrue,isFalse",
            string.Join(",", FlowUnits.Compare.Ops), "比较方式共 15 项");
        Check.Equal(
            "equals,notEquals,contains,notContains,startsWith,endsWith,regex,greater,less,greaterOrEqual,lessOrEqual",
            string.Join(",", FlowUnits.Compare.BinaryOps), "需要右值的比较方式 11 项");
        Check.Equal(string.Join(",", FlowUnits.Compare.Ops),
            string.Join(",", ConditionsOpOptions()), "条件编辑器的比较方式就是 Compare.Ops");

        foreach (string op in FlowUnits.Compare.Ops)
        {
            bool binary = FlowUnits.Compare.BinaryOps.Contains(op, StringComparer.OrdinalIgnoreCase);
            Check.Equal(binary, FlowUnits.Compare.NeedsRight(op), $"「{op}」要不要右值");
        }

        foreach (string retired in new[] { "found", "notFound", "active", "notActive" })
        {
            Check.False(FlowUnits.Compare.Ops.Contains(retired, StringComparer.OrdinalIgnoreCase),
                $"旧比较方式「{retired}」不应再出现在候选里");
            Check.False(FlowUnits.Compare.BinaryOps.Contains(retired, StringComparer.OrdinalIgnoreCase),
                $"旧比较方式「{retired}」不应再出现在右值清单里");
        }

        // 条件行三个值字段的声明（编辑器与知识包共用）
        Check.True(ConditionSpecs.Left.Required, "左值必填");
        Check.True(ConditionSpecs.Op.Default != null, "比较方式有默认值（等于）");
        Check.True(ConditionSpecs.Right.Type == null, "右值不限类型（任意值都能比）");
    }

    private static IEnumerable<string> ConditionsOpOptions() =>
        ConditionSpecs.Op.Options ?? Array.Empty<string>();

    // ============ 子步骤 ============

    private static void BodyRules()
    {
        // 普通步骤：任何子列表都不行。
        var plain = Step.Of("flow.set");
        Check.True(StepBody.Problem(plain) == null, "普通步骤没有子列表时合规");

        var plainThen = Step.Of("flow.set");
        plainThen.Then.Add(Step.Of("flow.delay"));
        Check.Contains(StepBody.Problem(plainThen), "不带子步骤", "普通步骤带 then 应报错");

        var plainElse = Step.Of("flow.set");
        plainElse.Else.Add(Step.Of("flow.delay"));
        Check.Contains(StepBody.Problem(plainElse), "不带子步骤", "普通步骤带 else 应报错");

        // 循环：只认 body。
        var loop = Step.Of("flow.repeat");
        Check.True(StepBody.Problem(loop) == null, "循环体可空");
        loop.Body.Add(Step.Of("flow.delay"));
        Check.True(StepBody.Problem(loop) == null, "循环带 body 合规");

        var loopThen = Step.Of("flow.repeat");
        loopThen.Then.Add(Step.Of("flow.delay"));
        Check.Contains(StepBody.Problem(loopThen), "只有循环体", "循环带 then 应报错");

        // 如果：只认 then / else。
        var branch = Step.Of("flow.if");
        branch.Then.Add(Step.Of("flow.delay"));
        branch.Else.Add(Step.Of("flow.delay"));
        Check.True(StepBody.Problem(branch) == null, "如果带 then / else 合规");

        var branchBody = Step.Of("flow.if");
        branchBody.Body.Add(Step.Of("flow.delay"));
        Check.Contains(StepBody.Problem(branchBody), "不认循环体", "如果带 body 应报错");

        // 未知动作单元不判定（照读照写，交给「未知的动作单元」那条错误）。
        var unknown = Step.Of("nope.nothing");
        unknown.Body.Add(Step.Of("flow.delay"));
        Check.True(StepBody.Problem(unknown) == null, "未知单元不判子步骤");
    }

    private static void GroupRules()
    {
        StepRegistry.Default.TryGet("flow.group", out var groupUnit);
        UnitSpec? spec = groupUnit?.Spec;
        Check.True(spec != null, "flow.group 应已注册");
        if (spec != null)
        {
            Check.Equal("步骤组", spec.Name, "名称");
            Check.Equal(BodyKind.group, spec.Body, "只带可读性分组体");
            Check.False(spec.Conditioned, "步骤组不带条件");
            InputSpec title = spec.Inputs.Single(i => i.Key == "title");
            Check.False(title.Required, "组名可选");
            Check.True(title.Raw, "组名原样保存、不求值 ${…}");

            InputSpec async = spec.Inputs.Single(i => i.Key == "async");
            Check.Equal("异步运行", async.Label, "异步开关标签");
            Check.Equal(ValueKind.@bool, async.Type, "异步开关是布尔");
            Check.Equal(InputEditor.boolean, async.Editor, "异步开关用勾选框");
            Check.False(async.Required, "异步开关非必填");
            Check.True(async.Default != null && !async.Default.AsBool(), "异步开关默认关");
            Check.Equal("title", spec.Inputs[0].Key, "组名仍是第一个参数");
            Check.Equal("async", spec.Inputs[1].Key, "异步开关排在组名后");
            Step built = StepDefaults.Build("flow.group");
            Check.True(built.In.TryGetValue("async", out StepArg? builtAsync)
                       && builtAsync.Kind == StepArgKind.literal && !builtAsync.Literal.AsBool(),
                "新建步骤套上默认 false（保存时由表单省略）");
        }

        Step oldGroup = Step.Of("flow.group");
        Check.False(ProgramWalker.LiteralBool(oldGroup, "async") ?? false, "旧步骤缺 async 按 false");
        Check.Equal(true, ProgramWalker.LiteralBool(Step.Of("flow.group").With("async", StepArg.FromBool(true)), "async"),
            "字面量 true 可静态识别");

        var group = Step.Of("flow.group");
        Check.True(StepBody.Problem(group) == null, "步骤组可空");
        group.Body.Add(Step.Of("flow.delay"));
        Check.True(StepBody.Problem(group) == null, "步骤组带 body 合规");

        var strayThen = Step.Of("flow.group");
        strayThen.Then.Add(Step.Of("flow.delay"));
        Check.Contains(StepBody.Problem(strayThen), "只有步骤组", "步骤组带 then 应报错");

        var strayBranch = Step.Of("flow.group");
        strayBranch.Branches.Add(new ParallelBranch { Name = "A" });
        Check.Contains(StepBody.Problem(strayBranch), "只有步骤组", "步骤组带 branches 应报错");

        // 位置链：步骤组的 body 链写「分组」，路径仍是 /body。
        Step titled = Step.Of("flow.group").WithText("title", "准备");
        titled.Body.Add(Step.Of("flow.delay"));
        Step after = Step.Of("ui.toast");
        List<StepLocation> located = StepLocator.Locate(new List<Step> { titled, after });
        Check.Equal("#2 · 分组 › 第 1 个", located[1].Position.Display, "分组子步骤链");
        Check.Equal("/steps/0/body/0", located[1].Path, "分组子步骤路径");
        Check.Equal("#3", located[2].Position.Display, "分组之后的顶层步骤号不被分组影响");

        // 嵌套问题位置：步骤组里的子步骤用「分组」链。
        var bad = Step.Of("flow.set").WithText("name", "x");
        bad.Then.Add(Step.Of("flow.delay"));
        var outer = Step.Of("flow.group");
        outer.Body.Add(bad);
        string? problem = StepBody.FirstProblem(new List<Step> { outer });
        Check.Contains(problem, "第 1 个 › 分组 › 第 1 个", "嵌套位置带分组链");
    }

    /// <summary>唯一遍历：顺序 Then → Elif → Else → Body，禁用 / 折叠不影响号。</summary>
    private static void LocatorPositions()
    {
        var first = Step.Of("flow.delay");
        var branch = Step.Of("flow.if");
        branch.Then.Add(Step.Of("flow.delay"));
        branch.Then.Add(Step.Of("flow.delay"));
        var elif = new Branch();
        elif.Steps.Add(Step.Of("flow.delay"));
        branch.Elif.Add(elif);
        branch.Else.Add(Step.Of("flow.delay"));
        var last = Step.Of("flow.delay");

        var steps = new List<Step> { first, branch, last };
        List<StepLocation> located = StepLocator.Locate(steps);

        Check.Equal(7, located.Count, "含嵌套与分支的全部步骤");
        Check.Equal("#1", located[0].Position.Display, "顶层第一步");
        Check.Equal("#2", located[1].Position.Display, "顶层 if");
        Check.Equal("#3 · 满足时 › 第 1 个", located[2].Position.Display, "满足时第一支");
        Check.Equal("#5 · 否则如果 1 › 第 1 个", located[4].Position.Display, "elif 在 else 之前");
        Check.Equal("#6 · 否则 › 第 1 个", located[5].Position.Display, "else 在 elif 之后");
        Check.Equal("#7", located[6].Position.Display, "分支之后的顶层步骤");
        Check.Equal("/steps/1/elif1/0", located[4].Path, "elif 路径");
        Check.Equal("/steps/1/else/0", located[5].Path, "else 路径");

        // 禁用 / 折叠只是执行与显示层的事，不改变位置号。
        branch.Then[1].Disabled = true;
        List<StepLocation> again = StepLocator.Locate(steps);
        Check.Equal("#4 · 满足时 › 第 2 个", again[3].Position.Display, "禁用步骤照样占号");

        var loop = Step.Of("flow.repeat");
        loop.Body.Add(Step.Of("flow.delay"));
        List<StepLocation> loopLocated = StepLocator.Locate(new List<Step> { loop });
        Check.Equal("#2 · 循环体 › 第 1 个", loopLocated[1].Position.Display, "循环体编号");

        Check.Equal("第 5 步（满足时 › 第 1 个）", StepLabel.Prose("#5 · 满足时 › 第 1 个"),
            "失败正文写「第 N 步（链）」");
        Check.Equal("子动作「X」 › 第 1 个", StepLabel.Prose("#— · 子动作「X」 › 第 1 个"),
            "子动作不假造步号");
    }

    private static void BodyFirstProblem()
    {
        var ok = Step.Of("flow.repeat");
        ok.Body.Add(Step.Of("flow.delay"));

        var bad = Step.Of("flow.set").WithText("name", "x");
        bad.Else.Add(Step.Of("flow.delay"));

        Check.True(StepBody.FirstProblem(new List<Step> { ok }) == null, "全是合规步骤时没有问题");

        string? problem = StepBody.FirstProblem(new List<Step> { ok, bad });
        Check.Contains(problem, "第 2 个", "位置指向那条步骤");
        Check.Contains(problem, "设置变量", "说明里带动作单元名");
        Check.Contains(problem, "1 步", "说明里带「有几步没地方执行」");

        // 嵌套：问题在分支里时位置要带分支名。
        var outer = Step.Of("flow.if");
        outer.Then.Add(bad);
        string? nested = StepBody.FirstProblem(new List<Step> { outer });
        Check.Contains(nested, "第 1 个 › 满足时 › 第 1 个", "嵌套位置带分支名");
    }

    private static void BodyStepText()
    {
        // 非循环 / 分支的步骤下面缩进：解析直接报错，而不是悄悄挪到别处。
        Check.False(StepText.TryParse("flow.set name=x\n  flow.delay ms=10", out _, out string? error),
            "给普通步骤缩进子步骤应失败");
        Check.Contains(error, "不能带子步骤", "错误说明该说清原因");

        // 循环体照常可解析。
        Check.True(StepText.TryParse("flow.repeat count=2\n  flow.delay ms=10", out List<Step> steps,
            out _), "循环体可以带子步骤");
        Check.Equal(1, steps.Count, "只有一条顶层步骤");
        Check.Equal(1, steps[0].Body.Count, "子步骤落在循环体里");
    }

    private static void BodyValidator()
    {
        var bad = Step.Of("flow.set").WithText("name", "x");
        bad.Body.Add(Step.Of("flow.delay"));

        var program = new ActionProgram { Name = "结构测试" };
        program.Steps.Add(bad);

        ActionValidationResult result = ActionValidator.Validate(program);
        Check.True(result.Issues.Any(i =>
                i.Severity == IssueSeverity.error && i.Message.Contains("不带子步骤", StringComparison.Ordinal)),
            "校验器把「声明之外的子步骤」判为 error：" + Describe(result));
        Check.True(result.Issues.Any(i => i.Path == "/steps/0"),
            "问题挂在出问题的那一步上：" + Describe(result));
    }

    private static void BodyEngine()
    {
        var bad = Step.Of("flow.set").WithText("name", "x");
        bad.Body.Add(Step.Of("flow.delay"));

        var program = new ActionProgram { Name = "结构测试" };
        program.Steps.Add(bad);

        ActionRunResult result = new ActionEngine(StepRegistry.Default).Run(program, new ActionRunOptions());
        Check.False(result.Ok, "引擎拒绝执行「子步骤没地方跑」的动作");
        Check.Contains(result.Error, "不带子步骤", "错误说明与校验器一致");

        // 合规的循环照常跑（回归：这条检查不能误伤真正的循环体）。
        var loop = Step.Of("flow.repeat").WithText("count", "2");
        loop.Body.Add(Step.Of("flow.delay").WithText("ms", "1"));
        var fine = new ActionProgram { Name = "结构测试" };
        fine.Steps.Add(loop);
        ActionRunResult ok = new ActionEngine(StepRegistry.Default).Run(fine, new ActionRunOptions());
        Check.True(ok.Ok, "循环体照常执行：" + ok.Error);
    }

    // ============ 参数冻结（布尔 / 选项 / 多选遇到变量或取值） ============

    private static void ArgFreezeStates()
    {
        // 字面量：可编辑，读回控件当前值。
        var literal = new ArgFreezeState(StepArg.FromText("abc"));
        Check.False(literal.Frozen, "字面量不冻结");
        Check.Equal("x", literal.Read(() => StepArg.FromText("x"))?.Literal.AsText(), "不冻结时读控件当前值");

        // 变量引用：冻结，读回原引用（控件里选什么都不算数）。
        var variable = new ArgFreezeState(StepArg.FromVar("n"));
        Check.True(variable.Frozen, "变量引用冻结");
        Check.Equal("n", variable.Read(() => StepArg.FromText("x"))?.VariablePath, "冻结时读回原引用");

        // 点「改用固定值」之后：读控件当前值，引用丢掉。
        variable.Thaw();
        Check.False(variable.Frozen, "解冻后不再冻结");
        Check.Equal("x", variable.Read(() => StepArg.FromText("x"))?.Literal.AsText(), "解冻后读控件当前值");

        // 空值与非文本字面量都不该冻结（数字 / 开关照常可编辑）。
        Check.False(new ArgFreezeState(null).Frozen, "空值不冻结");
        Check.False(ArgFreezeState.IsFrozen(StepArg.FromNumber(1)), "数字字面量不冻结");
        Check.False(ArgFreezeState.IsFrozen(StepArg.FromBool(false)), "开关字面量不冻结");
    }

    private static void ArgFreezeSources()
    {
        Check.Equal("变量 ${n}", ArgFreeze.Source(StepArg.FromVar("n")), "变量的来源文案");
        Check.Equal("固定值", ArgFreeze.Source(StepArg.FromText("x")), "字面量的来源文案");
    }

    // ============ 失败分类（P5：retryOn / 提示文案） ============

    private static void ErrorKinds()
    {
        // 解析：认键、大小写不敏感、空白不算内容。
        Check.True(ActionErrors.TryParse(" notFound , TIMEOUT ", out var kinds), "认这些键");
        Check.Equal(2, kinds.Count, "两个键");
        Check.False(ActionErrors.TryParse("notfound2", out _), "认不出的键要报错");
        Check.True(ActionErrors.TryParse("", out var none) && none.Count == 0, "空 = 没条件");
        Check.True(ActionErrors.TryParse(null, out var blank) && blank.Count == 0, "null = 没条件");

        // 规范化：固定顺序（notFound → timeout → precondition → unknown），去重、去空白。
        Check.Equal("notFound,timeout", ActionErrors.Normalize(" timeout , notFound "), "存盘形状按固定顺序");
        Check.Equal("notFound", ActionErrors.Normalize("notfound"), "大小写归一");
        Check.Equal("", ActionErrors.Normalize("  "), "空还是空");
        Check.Equal("", ActionErrors.Normalize("bogus"), "认不出的键不写进存盘形状");

        // 可读文案（编辑器 chip）：只列命中的那些类。
        Check.Equal("仅未找到", ActionErrors.Describe("notFound"), "单条件文案");
        Check.Equal("仅未找到·超时", ActionErrors.Describe("timeout,notFound"), "按固定顺序拼");
        Check.Equal("", ActionErrors.Describe(null), "没条件时没有文案");

        // 性质判定的唯一入口。
        Check.Equal(ActionErrorKind.notFound, ActionErrors.KindOf(ActionErrors.NotFound("x")), "普通异常");
        Check.Equal(ActionErrorKind.timeout,
            ActionErrors.KindOf(new StepFailureException("#1 失败", ActionErrors.Timeout("t"))),
            "包了一层的步骤失败要往下看内层");
        Check.Equal(ActionErrorKind.aborted,
            ActionErrors.KindOf(new ActionAbortedException("已停止", userCancelled: true)), "已停止");
        Check.Equal(ActionErrorKind.unknown, ActionErrors.KindOf(new InvalidOperationException("x")), "没分类");

        // 重试判定：空条件 = 任何失败；写了条件只认命中的；已停止永不重试。
        Check.True(ActionErrors.ShouldRetry(null, ActionErrors.Precondition("p")), "没写条件时任何失败都重试");
        Check.True(ActionErrors.ShouldRetry("notFound,timeout", ActionErrors.NotFound("n")), "命中范围");
        Check.False(ActionErrors.ShouldRetry("notFound,timeout", ActionErrors.Precondition("p")), "不在范围");
        Check.False(ActionErrors.ShouldRetry("", new ActionAbortedException("已停止")), "已停止永不重试");
        Check.True(ActionErrors.ShouldRetry("unknown", new InvalidOperationException("x")), "unknown 也是一类");
    }

    // ============ 夹具 ============

    private static UnitSpec VisibilitySpec(string? extraWhen = null) => new()
    {
        Key = "test.visibility",
        Name = "可见性测试",
        Inputs = new[]
        {
            new InputSpec("operation", "操作", ValueKind.text, InputEditor.enumList,
                Required: true, Default: Value.FromText("click"),
                Options: new[] { "click", "drag" },
                OptionParams: OptionMap.Of(
                    ("click", new[] { "x" }),
                    ("drag", new[] { "x", "y", "gated" }))),
            new InputSpec("x", "X", ValueKind.number, InputEditor.number),
            new InputSpec("y", "Y", ValueKind.number, InputEditor.number),
            new InputSpec("extra", "附加", ValueKind.text, VisibleWhen: extraWhen),
            new InputSpec("gated", "受管 + 附加", ValueKind.text, VisibleWhen: "flag == true"),
            new InputSpec("flag", "开关", ValueKind.@bool, InputEditor.boolean, Default: Value.FromBool(false)),
        },
    };

    private static Dictionary<string, StepArg> Args(params (string Key, string Value)[] pairs)
    {
        var args = new Dictionary<string, StepArg>(StringComparer.OrdinalIgnoreCase);
        foreach ((string key, string value) in pairs) args[key] = StepArg.FromText(value);
        return args;
    }

    private static string Describe(ActionValidationResult result) =>
        string.Join(" | ", result.Issues.Select(i => $"{i.Severity} {i.Path} {i.Message}"));
}
