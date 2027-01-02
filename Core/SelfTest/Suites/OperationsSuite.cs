using System;
using System.Collections.Generic;
using System.Linq;
using LTools.Core.Actions;
using LTools.Core.Ai;
using LTools.Views;

namespace LTools.Core.SelfTest;

/// <summary>
/// 模块单元与操作级声明表（<see cref="OperationSpec"/>）的自检：声明校验、派生唯一来源、
/// 操作级校验 / 输出 / 人工 / 失败性质 / probe / 卡片 / 搜索 / 收藏 token。
/// </summary>
internal static class OperationsSuite
{
    private static readonly string[] DeclaredModuleUnits =
    {
        "text", "data", "state", "crypto", "web", "keyboard", "mouse", "clipboard", "file", "path",
        "ltools.note", "browser", "window", "app", "system", "screen", "image", "ltools.share",
        "ltools.panel", "ltools.stash", "ltools.backup", "ltools.pins",
    };

    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("operations", "声明：Operations 派生唯一 operation 输入（Options/Labels/OptionParams/Default）", DerivedDriver));
        cases.Add(new("operations", "声明：不合法 Operations 在 Validate 被拒绝", ValidationRules));
        cases.Add(new("operations", "失败性质：操作级 FailureMatrix 与单元级并集", FailureKinds));
        cases.Add(new("operations", "校验：未知 operation 是 error；输出按当前 operation；必填 / 可见性不变", ValidatorRules));
        cases.Add(new("operations", "人工判定：操作级 RequiresHuman / HumanWhen 与变量保守口径", HumanOperations));
        cases.Add(new("operations", "摘要：operation（含默认值）始终显示中文标签", SummaryShowsOperation));
        cases.Add(new("operations", "目录：operation 级搜索 / 默认插入 / pure 内联 / unit#operation token", CatalogAndTokens));
        cases.Add(new("operations", "知识包：operation 卡片覆盖 / 查询 / 预算 / 索引结构", OperationCards));
        cases.Add(new("operations", "只读 probe：按 (unit, operation) 判定与执行，默认 operation 可用", ProbeOperations));
    }

    // ============ 声明 ============

    private static void DerivedDriver()
    {
        int totalOperations = 0;
        foreach (string key in DeclaredModuleUnits)
        {
            UnitSpec spec = StepRegistry.Default.Get(key).Spec;
            Check.True(spec.DeclaresOperations, $"{key} 应声明 Operations");
            Check.True(spec.Operations.Count > 0, $"{key} 的操作表非空");
            totalOperations += spec.Operations.Count;

            InputSpec driver = spec.Inputs[0];
            Check.Equal("operation", driver.Key, $"{key} 的派生 operation 输入排第一");
            Check.Equal(InputEditor.enumList, driver.Editor, $"{key} 的 operation 是枚举");
            Check.True(driver.Required, $"{key} 的 operation 必填");
            Check.True(driver.OptionParams != null && driver.OptionParams.Count == spec.Operations.Count,
                $"{key} 的 OptionParams 覆盖全部操作");
            Check.Equal(string.Join(",", spec.Operations.Select(o => o.Key)),
                string.Join(",", driver.Options ?? Array.Empty<string>()),
                $"{key} 的 Options 与 Operations 同序同集合");
            Check.Equal(spec.DefaultOperation, driver.Default?.AsText(), $"{key} 的默认 operation 来自 DefaultOperation");
            Check.True(spec.DefaultOperationSpec != null, $"{key} 的 DefaultOperationSpec 可解析");
            Check.Equal(1, spec.Inputs.Count(i => i.Key == "operation"), $"{key} 只有一个 operation 输入（单一来源）");

            foreach (OperationSpec operation in spec.Operations)
            {
                Check.True(driver.Labels != null && driver.Labels.TryGetValue(operation.Key, out string? label) &&
                           label == operation.Label, $"{key} 的操作「{operation.Key}」标签来自声明");
                Check.True(driver.OptionParams != null &&
                           driver.OptionParams.TryGetValue(operation.Key, out IReadOnlyList<string>? keys) &&
                           string.Join(",", keys) == string.Join(",", operation.Inputs),
                    $"{key} 的操作「{operation.Key}」OptionParams 来自声明");
                Check.True(spec.Outputs.Count > 0 || operation.Outputs.Count == 0,
                    $"{key} 的操作「{operation.Key}」单元输出存在");
                foreach (string output in operation.Outputs)
                    Check.True(spec.Outputs.Any(o => string.Equals(o.Key, output, StringComparison.OrdinalIgnoreCase)),
                        $"{key} 的操作「{operation.Key}」输出「{output}」是单元输出子集");
            }

            spec.Validate();   // 幂等自校验
        }

        Check.Equal(233, totalOperations,
            "当前 22 个模块单元共声明 233 个操作（text 23 + data 43 + state 2 + crypto 2 + web 4 + keyboard 5 + mouse 13 + clipboard 11 + file 19 + path 4 + ltools.note 8 + browser 35 + window 15 + app 7 + system 2 + screen 12 + image 12 + ltools.share 10 + ltools.panel 2 + ltools.stash 2 + ltools.backup 1 + ltools.pins 1）");
        Check.Equal(63, StepRegistry.Default.Units.Count, "键鼠拆分后注册单元为 63 个（41 例外 + 22 模块）");
    }

    private static void ValidationRules()
    {
        ModuleSpec().Validate();

        Check.Throws<ActionException>(() => ModuleSpec(defaultOperation: null).Validate(), "缺 DefaultOperation");
        Check.Throws<ActionException>(() => ModuleSpec(defaultOperation: "missing").Validate(), "DefaultOperation 不在操作表");
        Check.Throws<ActionException>(() => ModuleSpec(requiresHuman: true).Validate(), "模块单元不能把 RequiresHuman 留在单元级");
        Check.Throws<ActionException>(() =>
            ModuleSpec(operations: new[] { Op("a"), Op("a") }, defaultOperation: "a").Validate(), "操作键重复");
        Check.Throws<ActionException>(() => ModuleSpec(operations: new[] { Op("Add") }, defaultOperation: "Add").Validate(), "操作键格式");
        Check.Throws<ActionException>(() => ModuleSpec(operations: new[] { Op("a", label: "") }, defaultOperation: "a").Validate(), "缺中文标签");
        Check.Throws<ActionException>(() => ModuleSpec(operations: new[] { Op("a", description: "") }, defaultOperation: "a").Validate(), "缺说明");
        Check.Throws<ActionException>(() => ModuleSpec(operations: new[] { Op("a", keywords: Array.Empty<string>()) }, defaultOperation: "a").Validate(), "缺关键词");
        Check.Throws<ActionException>(() => ModuleSpec(operations: new[] { Op("a", failures: Array.Empty<ActionErrorKind>()) }, defaultOperation: "a").Validate(), "缺失败性质");
        Check.Throws<ActionException>(() =>
            ModuleSpec(operations: new[] { Op("a", failures: new[] { ActionErrorKind.precondition }) }, defaultOperation: "a").Validate(),
            "失败性质缺 unknown");
        Check.Throws<ActionException>(() => ModuleSpec(operations: new[] { Op("a", outputs: new[] { "bogus" }) }, defaultOperation: "a").Validate(), "操作输出不在单元输出");
        Check.Throws<ActionException>(() => ModuleSpec(operations: new[] { Op("a", inputs: new[] { "nope" }) }, defaultOperation: "a").Validate(), "操作输入不存在");
        Check.Throws<ActionException>(() => ModuleSpec(operations: new[] { Op("a", inputs: new[] { "operation" }) }, defaultOperation: "a").Validate(), "操作输入不能列 operation 自己");
        Check.Throws<ActionException>(() => ModuleSpec(inputs: new InputSpec[]
        {
            new("operation", "操作", ValueKind.text, InputEditor.enumList),
            new("x", "X"),
        }).Validate(), "声明了 Operations 不得手写 operation 输入");
        Check.Throws<ActionException>(() => ModuleSpec(operations: new[] { Op("a", kind: UnitKind.action, probeable: true) },
            defaultOperation: "a", unitKind: UnitKind.action).Validate(), "action 操作不能 Probeable");
        Check.Throws<ActionException>(() => ModuleSpec(operations: new[] { Op("a", requiresHuman: true, probeable: true) },
            defaultOperation: "a").Validate(), "等人的操作不能 Probeable");
        Check.Throws<ActionException>(() => ModuleSpec(operations: new[] { Op("a", kind: UnitKind.action) },
            defaultOperation: "a", unitKind: UnitKind.pure).Validate(), "单元 Kind 与 Operations 不一致");

        // 条件型人工声明要引用真实参数、值非空。
        Check.Throws<ActionException>(() => ModuleSpec(operations: new[]
            {
                Op("a", humanWhen: new Dictionary<string, IReadOnlyList<string>> { ["mode"] = new[] { "wait" } }),
            }, defaultOperation: "a", inputs: new InputSpec[] { new("x", "X") }).Validate(),
            "HumanWhen 引用了不存在的参数");
    }

    private static UnitSpec ModuleSpec(
        string? defaultOperation = "a",
        IReadOnlyList<OperationSpec>? operations = null,
        InputSpec[]? inputs = null,
        OutputSpec[]? outputs = null,
        UnitKind unitKind = UnitKind.pure,
        bool requiresHuman = false) => new()
    {
        Key = "test.module",
        Name = "测试模块",
        Category = "测试",
        Icon = "test",
        Kind = unitKind,
        RequiresHuman = requiresHuman,
        DefaultOperation = defaultOperation,
        Operations = operations ?? new[] { Op("a") },
        Inputs = inputs ?? Array.Empty<InputSpec>(),
        Outputs = outputs ?? new[] { new OutputSpec("x", "结果"), new OutputSpec("y", "另一结果") },
    };

    private static OperationSpec Op(
        string key,
        string label = "操作",
        string description = "测试操作说明",
        string[]? inputs = null,
        string[]? outputs = null,
        UnitKind kind = UnitKind.pure,
        bool requiresHuman = false,
        ActionErrorKind[]? failures = null,
        bool probeable = false,
        string[]? keywords = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? humanWhen = null) => new(
        key, label, inputs ?? Array.Empty<string>(), outputs ?? new[] { "x" },
        kind, requiresHuman,
        failures ?? new[] { ActionErrorKind.precondition, ActionErrorKind.unknown },
        probeable, keywords ?? new[] { "测试" }, description, null, humanWhen);

    // ============ 失败性质 ============

    private static void FailureKinds()
    {
        UnitSpec data = StepRegistry.Default.Get("data").Spec;
        OperationSpec round = data.Operation("round")!;
        IReadOnlyList<ActionErrorKind> roundFailures = FailureMatrix.Of(data, round.Key);
        Check.True(roundFailures.Contains(ActionErrorKind.precondition), "data#round 失败性质含 precondition");
        Check.True(roundFailures.Contains(ActionErrorKind.unknown), "data#round 失败性质含 unknown");
        Check.True(FailureMatrix.Of(data, "ROUND").SequenceEqual(FailureMatrix.Of(data, round.Key)),
            "按操作键大小写不敏感解析");

        UnitSpec synthetic = ModuleSpec(operations: new[]
        {
            Op("a", outputs: new[] { "x" }, failures: new[]
            {
                ActionErrorKind.unknown, ActionErrorKind.precondition, ActionErrorKind.notFound,
            }),
            Op("b", outputs: new[] { "y" }, kind: UnitKind.action, failures: new[]
            {
                ActionErrorKind.unknown, ActionErrorKind.precondition, ActionErrorKind.timeout,
            }),
        }, defaultOperation: "a", unitKind: UnitKind.action, outputs: new[]
        {
            new OutputSpec("x", "结果"), new OutputSpec("y", "另一结果"),
        });
        IReadOnlyList<ActionErrorKind> all = FailureMatrix.Of(synthetic);
        Check.True(all.Contains(ActionErrorKind.notFound) && all.Contains(ActionErrorKind.timeout),
            "单元级失败性质是全部操作的并集");
        Check.True(FailureMatrix.Of(synthetic, "a").Contains(ActionErrorKind.notFound), "按操作取失败性质 a");
        Check.True(FailureMatrix.Of(synthetic, "b").Contains(ActionErrorKind.timeout), "按操作取失败性质 b");
        Check.False(FailureMatrix.Of(synthetic, "a").Contains(ActionErrorKind.timeout), "a 不继承 b 的 timeout");
    }

    // ============ 校验器 ============

    private static void ValidatorRules()
    {
        ActionValidationResult unknown = Validate(Step.Of("data").WithText("operation", "nosuch")
            .With("a", StepArg.FromNumber(1)));
        Check.False(unknown.Ok, "未知 operation 应让校验失败");
        ActionIssue? opIssue = unknown.Issues.FirstOrDefault(i =>
            i.Severity == IssueSeverity.error && i.Path.EndsWith("/in/operation", StringComparison.Ordinal));
        Check.True(opIssue != null, "未知 operation 报在 /in/operation 且为 error：" + Describe(unknown));
        Check.Contains(opIssue?.Message, "未知操作", "未知 operation 的提示写明「未知操作」");

        // 未知 operation 收起受管参数，不连带报必填缺失。
        Check.False(unknown.Issues.Any(i => i.Path.Contains("/in/a", StringComparison.Ordinal)),
            "未知 operation 不应连带报 a 缺失：" + Describe(unknown));

        // 默认 now 无必填输入；显式 add 缺 a 仍是必填错误。
        ActionValidationResult defaultNow = Validate(Step.Of("data").WithText("format", "yyyy"));
        Check.True(defaultNow.Ok, "data 默认 now 无必填参数：" + Describe(defaultNow));
        ActionValidationResult missing = Validate(Step.Of("data").WithText("operation", "add"));
        Check.True(HasError(missing, "/in/a"), "data#add 缺必填 a：" + Describe(missing));

        // 输出按当前操作：join 只写 text / found，不允许映射 list。
        ActionProgram joinBad = Program("joinBad",
            new[] { Var("l", ValueKind.list) },
            Step.Of("data").WithText("operation", "join").WithVar("list", "l").Output("list", "l"));
        ActionValidationResult joinResult = Validate(joinBad);
        Check.True(HasError(joinResult, "/out/list"), "data#join 不能写 list 输出：" + Describe(joinResult));

        ActionProgram joinOk = Program("joinOk",
            new[] { Var("t", ValueKind.text) },
            Step.Of("data").WithText("operation", "join").WithVar("list", "l2").Output("text", "t"));
        // l2 未声明会另有变量 warning；只看 out 键本身无 error。
        Check.False(Validate(joinOk).Issues.Any(i => i.Severity == IssueSeverity.error &&
                                                     i.Path.Contains("/out/", StringComparison.Ordinal)),
            "data#join 写 text 输出应允许");

        // count 可以写 list；group 可以写 lists / keys。
        ActionProgram groupOk = Program("groupOk",
            new[] { Var("l", ValueKind.list), Var("g", ValueKind.list), Var("k", ValueKind.list) },
            Step.Of("data").WithText("operation", "group").WithVar("list", "l")
                .Output("lists", "g").Output("keys", "k"));
        Check.False(Validate(groupOk).Issues.Any(i => i.Severity == IssueSeverity.error),
            "data#group 写 lists / keys 应通过：" + Describe(Validate(groupOk)));

        // 可见性按操作：mouseDown 不显示 x，写 x 只 warning 且不要求 x/y 同时填。
        ActionValidationResult down = Validate(Step.Of("mouse").WithText("operation", "mouseDown")
            .With("x", StepArg.FromNumber(10)));
        Check.True(down.Ok, "mouseDown 带隐藏 x 只是提醒：" + Describe(down));
        Check.True(HasWarning(down, "/in/x"), "mouseDown 的 x 不可见提醒：" + Describe(down));
        Check.False(down.Issues.Any(i => i.Severity == IssueSeverity.error), "mouseDown 不误报错误");

        // round 才显示 digits；add 写 digits 是提醒。
        ActionValidationResult addDigits = Validate(Step.Of("data").WithText("operation", "add")
            .With("a", StepArg.FromNumber(1)).With("b", StepArg.FromNumber(2))
            .With("digits", StepArg.FromNumber(2)));
        Check.True(addDigits.Ok, "data#add 写隐藏 digits 只是提醒：" + Describe(addDigits));
        Check.True(HasWarning(addDigits, "/in/digits"), "data#add 的 digits 不可见提醒");
    }

    // ============ 人工判定 ============

    private sealed class OperationTestUnit : IStepUnit
    {
        public OperationTestUnit(UnitSpec spec) => Spec = spec;
        public UnitSpec Spec { get; }
        public void Execute(StepContext ctx, StepArgs args) { }
    }

    private static void HumanOperations()
    {
        OperationSpec idle = Op("idle");
        OperationSpec ask = Op("ask", requiresHuman: true);
        OperationSpec conditional = Op("capture", kind: UnitKind.action, humanWhen:
            new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
            {
                ["mode"] = new[] { "interactive", "" },
            });
        var spec = new UnitSpec
        {
            Key = "test.humanmodule",
            Name = "人工测试模块",
            Category = "测试",
            Icon = "test",
            Kind = UnitKind.action,
            DefaultOperation = "idle",
            Operations = new[] { idle, ask, conditional },
            Inputs = new[]
            {
                new InputSpec("mode", "方式", ValueKind.text, InputEditor.enumList,
                    Default: Value.FromText("interactive"),
                    Options: new[] { "interactive", "screen" }),
            },
            Outputs = new[] { new OutputSpec("x", "结果") },
        };
        spec.Validate();

        var registry = new StepRegistry();
        FlowUnits.RegisterAll(registry);
        registry.Register(new OperationTestUnit(spec));

        Check.False(HumanSteps.IsHuman(Step.Of("test.humanmodule"), registry), "默认 idle 不等人");
        Check.True(HumanSteps.IsHuman(Step.Of("test.humanmodule").WithText("operation", "ask"), registry),
            "操作 ask 整步等人");
        Check.False(HumanSteps.IsHuman(Step.Of("test.humanmodule").WithText("operation", "capture")
            .WithText("mode", "screen"), registry), "capture(mode=screen) 不等人");
        Check.True(HumanSteps.IsHuman(Step.Of("test.humanmodule").WithText("operation", "capture"), registry),
            "capture 缺省 mode=interactive 等人");
        Check.True(HumanSteps.IsHuman(Step.Of("test.humanmodule").WithText("operation", "capture")
            .WithVar("mode", "m"), registry), "capture mode 是变量时按会等保守处理");
        Check.True(HumanSteps.IsHuman(Step.Of("test.humanmodule").WithVar("operation", "op"), registry),
            "operation 是变量时只要模块有会等人的操作就保守处理");

        // 现有旧单元的行为不变：按 key 的条件型判定仍保留给例外 / 非模块单元。
        Check.True(HumanSteps.IsHuman(Step.Of("ui.textWindow").WithText("mode", "read")), "ui.textWindow(read) 仍等人");
        Check.False(HumanSteps.IsHuman(Step.Of("screen").WithText("operation", "capture").WithText("mode", "screen")),
            "screen#capture(screen) 不等人");
        Check.True(HumanSteps.IsHuman(Step.Of("keyboard").WithText("operation", "waitKey")),
            "keyboard#waitKey 按整步等人");
        Check.False(HumanSteps.IsHuman(Step.Of("keyboard")), "keyboard 默认 tap 不等人");
        Check.False(HumanSteps.IsHuman(Step.Of("mouse")), "mouse 默认 click 不等人");
        Check.False(HumanSteps.IsHuman(Step.Of("input.readSelection")), "input.readSelection 不等人");
    }

    // ============ 摘要 ============

    private static void SummaryShowsOperation()
    {
        string defaultNow = StepSummary.Describe(Step.Of("data").WithText("format", "yyyy"));
        Check.Contains(defaultNow, "当前时间", "未显式写 operation 时摘要显示默认操作中文名");

        string round = StepSummary.Describe(Step.Of("data").WithText("operation", "round")
            .With("a", StepArg.FromNumber(2.5)));
        Check.Contains(round, "四舍五入", "显式 operation 显示中文名");
        Check.Contains(round, "A 2.5", "摘要继续显示非默认参数");

        string dragTo = StepSummary.Describe(Step.Of("mouse").WithText("operation", "dragTo")
            .With("toX", StepArg.FromNumber(100)));
        Check.Contains(dragTo, "拖动到", "mouse#dragTo 操作摘要显示中文名");
        string tap = StepSummary.Describe(Step.Of("keyboard").WithText("operation", "tap")
            .WithText("key", "s").WithText("mods", "ctrl"));
        Check.Contains(tap, "短按", "keyboard#tap 默认操作摘要显示中文名");
        Check.Contains(tap, "Ctrl+S", "keyboard#tap 摘要仍为「短按 Ctrl+S」");
    }

    // ============ 目录 / 搜索 / token ============

    private static void CatalogAndTokens()
    {
        IReadOnlyList<UnitCatalogEntry> dataCatalog = UnitCatalog.EntriesFor(StepRegistry.Default.Get("data").Spec).ToList();
        Check.Equal(43, dataCatalog.Count, "data 展开 43 个操作项");
        Check.Equal("data#now", dataCatalog[0].Token, "默认操作排第一");
        Check.Equal("数据 · 当前时间", dataCatalog[0].Label, "操作项显示名带模块名与操作中文名");

        UnitCatalogEntry add = dataCatalog.First(e => e.Operation?.Key == "add");
        Check.True(UnitCatalog.Matches(add, "加法"), "搜索命中操作中文名");
        Check.True(UnitCatalog.Matches(add, "add"), "搜索命中操作键");
        Check.True(UnitCatalog.Matches(add, "数据"), "搜索命中单元名");
        Check.False(UnitCatalog.Matches(add, "绝不匹配词"), "不匹配词返回 false");

        UnitCatalogEntry dragTo = UnitCatalog.StepEntries()
            .Single(e => e.Spec.Key == "mouse" && e.Operation?.Key == "dragTo");
        Check.True(UnitCatalog.Matches(dragTo, "拖动到"), "搜索命中 mouse 的 dragTo 标签");

        IReadOnlyList<UnitCatalogEntry> pure = UnitCatalog.PureEntries();
        Check.True(pure.Any(e => e.Token == "data#roundNumber"), "pure 内联含 data#roundNumber");
        Check.True(pure.Any(e => e.Token == "data#append"), "pure 内联含 data#append");
        Check.True(pure.Any(e => e.Token == "text#trim"), "pure 内联含 text#trim");
        Check.True(pure.Any(e => e.Token == "mouse#cursor"), "pure 内联含 mouse#cursor");
        Check.True(pure.Any(e => e.Token == "input.readSelection"), "pure 内联含 input.readSelection");
        Check.False(pure.Any(e => e.Token == "keyboard#tap"), "pure 内联不含 action 操作 keyboard#tap");
        Check.False(pure.Any(e => e.Token == "mouse#click"), "pure 内联不含 action 操作 mouse#click");
        Check.True(pure.Any(e => e.Token == "clipboard#waitChange"), "pure 内联含 clipboard#waitChange");

        Check.Equal("data#roundNumber", UnitCatalog.FirstPureEntry(new[] { "data#roundNumber" })?.Token,
            "默认取值项可按 operation 偏好选中");

        Step roundStep = UnitCatalog.BuildStep(UnitCatalog.ResolveToken("data#roundNumber")!);
        Check.Equal("data", roundStep.Unit, "按项建步：单元键");
        Check.Equal("roundNumber", ProgramWalker.LiteralText(roundStep, "operation"), "按项建步：写入选中 operation");
        Check.True(roundStep.In.ContainsKey("digits"), "按选中 operation 套该操作可见参数的默认值");

        Step clickStep = UnitCatalog.BuildStep("data", "add");
        Check.False(clickStep.In.ContainsKey("digits"), "add 不带 roundNumber 专属默认参数");

        Step mouse = UnitCatalog.BuildStep(UnitCatalog.ResolveToken("mouse#mouseDown")!);
        Check.Equal("mouseDown", UnitCatalog.StepOperationKey(mouse), "StepOperationKey 取步骤操作");
        Check.Equal("mouse#mouseDown", UnitCatalog.StepToken(mouse), "收藏 / 最近 token 按 unit#operation");
        Check.Equal("ui.toast", UnitCatalog.StepToken(Step.Of("ui.toast")), "例外单元 token 仍是单元键");

        var parsed = UnitCatalog.ParseToken("mouse#dragTo");
        Check.Equal("mouse", parsed.UnitKey, "token 拆单元键");
        Check.Equal("dragTo", parsed.OperationKey, "token 拆操作键");
        Check.Equal("data#now", UnitCatalog.ResolveToken("data")?.Token,
            "只写单元键的旧记录回落到默认操作");
        Check.True(UnitCatalog.ResolveToken("no.such") == null, "未知 token 解析为空");

        // 模块行共用 helper：默认项 / 默认操作标签 / 操作数 / tooltip / 同名去重标题。
        UnitSpec imageSpec = StepRegistry.Default.Get("image").Spec;
        UnitCatalogEntry defaultImage = UnitCatalog.DefaultEntry(imageSpec);
        Check.Equal("image#info", defaultImage.Token, "模块默认项取 DefaultOperation（image#info）");
        Check.Equal("info", defaultImage.Operation?.Key, "模块默认项的 Operation 是默认操作");
        Check.Equal("图片 · 图片信息", defaultImage.Label, "默认项 Label 保持操作行口径");
        Check.Equal("图片信息", UnitCatalog.DefaultOperationLabel(imageSpec), "默认操作中文标签");
        Check.Equal(12, UnitCatalog.OperationCount(imageSpec), "image 操作数为 12");
        string imageHint = UnitCatalog.ModuleHint(imageSpec);
        Check.Contains(imageHint, "单击插入默认操作", "模块提示说明单击行为");
        Check.Contains(imageHint, "图片信息", "模块提示带默认操作名");
        Check.Contains(imageHint, "并打开参数抽屉", "模块提示说明打开抽屉");
        Check.Contains(imageHint, "12 个操作", "模块提示带操作数");
        Check.Equal("图片操作", UnitCatalog.ModuleMenuTitle(imageSpec, "图片"),
            "同名兜底保留：分类名与模块名相同时菜单模块标题显示「{模块名}操作」");
        Check.Equal("数据", UnitCatalog.ModuleMenuTitle(StepRegistry.Default.Get("data").Spec, "文本与数据"),
            "分类名与模块名不同时菜单模块标题保持模块名");
        foreach (IStepUnit unit in StepRegistry.Default.Units)
            Check.Equal(unit.Spec.Name, UnitCatalog.ModuleMenuTitle(unit.Spec, unit.Spec.Category),
                $"当前分类不再与模块「{unit.Spec.Key}」同名，标题保持原名");
        UnitCatalogEntry defaultException = UnitCatalog.DefaultEntry(StepRegistry.Default.Get("ui.toast").Spec);
        Check.Equal("ui.toast", defaultException.Token, "例外单元默认项 token 仍是单元键");
        Check.True(defaultException.Operation == null, "例外单元默认项没有 operation");

        Step imageDefault = StepDefaults.Build("image");
        Step imageExplicit = StepDefaults.Build("image", "info");
        Check.Equal("info", UnitCatalog.StepOperationKey(imageDefault), "StepDefaults.Build(image) 落默认操作 info");
        Check.Equal(string.Join(",", imageDefault.In.Keys.OrderBy(k => k, StringComparer.Ordinal)),
            string.Join(",", imageExplicit.In.Keys.OrderBy(k => k, StringComparer.Ordinal)),
            "默认操作路径带出该默认操作可见参数的默认值");

        UnitSpec keyboardSpec = StepRegistry.Default.Get("keyboard").Spec;
        UnitSpec mouseSpec = StepRegistry.Default.Get("mouse").Spec;
        Check.Equal("tap", keyboardSpec.DefaultOperation, "keyboard 默认操作 tap");
        Check.Equal("click", mouseSpec.DefaultOperation, "mouse 默认操作 click");
        Check.Equal(5, keyboardSpec.Operations.Count, "keyboard 5 个操作");
        Check.Equal(13, mouseSpec.Operations.Count, "mouse 13 个操作");
        Step keyboardDefault = StepDefaults.Build("keyboard");
        Check.Equal("tap", UnitCatalog.StepOperationKey(keyboardDefault),
            "StepDefaults.Build(keyboard) 落默认操作 tap");
        Check.True(keyboardDefault.In.ContainsKey("holdMs") && keyboardDefault.In.ContainsKey("repeat"),
            "keyboard 默认操作带出 tap 可见参数默认值");
        Step mouseDefault = StepDefaults.Build("mouse");
        Check.Equal("click", UnitCatalog.StepOperationKey(mouseDefault),
            "StepDefaults.Build(mouse) 落默认操作 click");
        Check.False(mouseDefault.In.ContainsKey("x") || mouseDefault.In.ContainsKey("y"),
            "mouse 默认操作 click 不写无默认值的 x / y");
    }

    // ============ 知识包 ============

    private static void OperationCards()
    {
        int declared = StepRegistry.Default.Units
            .Where(u => u.Spec.DeclaresOperations)
            .Sum(u => u.Spec.Operations.Count);
        Check.Equal(declared, KnowledgePack.OperationCards.Count,
            "操作卡片覆盖全部已声明 operation");
        Check.Equal(233, declared, "当前已声明 operation 共 233 个");
        foreach (var pair in KnowledgePack.OperationCards)
        {
            Check.True(!string.IsNullOrWhiteSpace(pair.Value.Summary), $"操作卡「{pair.Key}」有摘要");
            Check.True(pair.Value.Pitfalls.Count > 0, $"操作卡「{pair.Key}」有坑");
        }

        Dictionary<string, object?> roundCard = CardRow("data", "roundNumber");
        Check.Equal("roundNumber", (string?)roundCard["operation"], "操作卡回传 operation");
        Check.Equal("pure", (string?)roundCard["kind"], "操作卡带 Kind");

        Check.True(InputsOf(roundCard).Any(i => (string?)i["key"] == "digits"), "roundNumber 操作卡含 digits");
        Check.False(InputsOf(roundCard).Any(i => (string?)i["key"] == "index"), "操作卡不含无关参数");
        Check.True(roundCard.TryGetValue("probeable", out object? roundProbe) && roundProbe is true,
            "data#roundNumber probeable");
        Check.True(roundCard.TryGetValue("failures", out object? failureValue) &&
                   failureValue is List<string> failures &&
                   failures.Contains("precondition") && failures.Contains("unknown"),
            "操作卡带失败性质");

        Dictionary<string, object?> nowCard = CardRow("data", "now");
        Check.True(nowCard.TryGetValue("default", out object? defaultFlag) && defaultFlag is true,
            "默认操作 now 卡标 default=true");
        Dictionary<string, object?> addCard = CardRow("data", "add");
        Check.False(addCard.TryGetValue("default", out object? addDefault) && addDefault is true,
            "非默认操作 add 卡不标默认");
        Check.False(InputsOf(addCard).Any(i => (string?)i["key"] == "digits"), "add 操作卡不含 digits");
        Check.True(InputsOf(addCard).Any(i => (string?)i["key"] == "a") &&
                   InputsOf(addCard).Any(i => (string?)i["key"] == "b"), "add 操作卡含 a / b");

        Dictionary<string, object?> joinCard = CardRow("data", "join");
        Check.Equal(string.Join(",", new[] { "text", "found" }),
            string.Join(",", OutputsOf(joinCard).Select(o => (string)o["key"]!)),
            "join 操作卡只列 text / found 输出");
        Check.True(InputsOf(joinCard).Any(i => (string?)i["key"] == "separator"), "join 操作卡含 separator");

        Dictionary<string, object?> appendCard = CardRow("data", "append");
        Check.True(InputsOf(appendCard).Any(i => (string?)i["key"] == "value"), "data#append 操作卡含 value");

        Dictionary<string, object?> regexCard = CardRow("text", "regex");
        Check.True(InputsOf(regexCard).Any(i => (string?)i["key"] == "pattern"), "text#regex 操作卡含 pattern");
        Check.Equal("text", (string?)regexCard["key"], "text#regex 操作卡回传单元键");

        Dictionary<string, object?> dragToCard = CardRow("mouse", "dragTo");
        Check.True(InputsOf(dragToCard).Any(i => (string?)i["key"] == "toX"), "dragTo 操作卡含 toX");
        Check.False(InputsOf(dragToCard).Any(i => (string?)i["key"] == "dx"), "dragTo 操作卡不含 dx");
        Check.False(dragToCard.TryGetValue("probeable", out object? mouseProbe) && mouseProbe is true,
            "mouse#dragTo 操作不可 probe");

        Dictionary<string, object?> clickCard = CardRow("mouse", "click");
        Check.True(clickCard.TryGetValue("default", out object? clickDefault) && clickDefault is true,
            "mouse#click 是默认操作");
        Check.True(InputsOf(clickCard).Any(i => (string?)i["key"] == "target"),
            "mouse#click 操作卡含 target");
        Dictionary<string, object?> tapCard = CardRow("keyboard", "tap");
        Check.True(tapCard.TryGetValue("default", out object? tapDefault) && tapDefault is true,
            "keyboard#tap 是默认操作");
        Dictionary<string, object?> waitKeyCard = CardRow("keyboard", "waitKey");
        Check.True(waitKeyCard.TryGetValue("requiresHuman", out object? waitHuman) && waitHuman is true,
            "keyboard#waitKey 操作卡标 requiresHuman");

        Dictionary<string, object?> readTextCard = CardRow("clipboard", "readText");
        Check.True(readTextCard.TryGetValue("default", out object? clipboardDefault) && clipboardDefault is true,
            "默认操作 readText 卡标 default=true");
        Check.Equal("clipboard", (string?)readTextCard["key"], "clipboard#readText 操作卡回传单元键");
        Check.Equal("text,ok,value",
            string.Join(",", OutputsOf(readTextCard).Select(o => (string)o["key"]!)),
            "readText 操作卡只列 text / ok / value 输出");
        Check.True(InputsOf(readTextCard).Any(i => (string?)i["key"] == "format"),
            "readText 操作卡含 format");
        Check.False(readTextCard.TryGetValue("probeable", out object? clipboardProbe) && clipboardProbe is true,
            "clipboard#readText 操作不可 probe");

        Dictionary<string, object?> waitChangeCard = CardRow("clipboard", "waitChange");
        Check.True(InputsOf(waitChangeCard).Any(i => (string?)i["key"] == "timeoutMs"),
            "waitChange 操作卡含 timeoutMs");
        Check.Equal("", string.Join(",", new[] { "changed", "text", "elapsed", "found" }
                .Where(_ => !OutputsOf(waitChangeCard).Any(o => (string?)o["key"] is "changed" or "text" or "elapsed" or "found"))),
            "waitChange 操作卡列 changed / text / elapsed / found 输出");

        // 预算：全部操作卡回执 ≤ 1300 字符。
        int maxCard = 0;
        string maxKey = "";
        foreach (string unitKey in DeclaredModuleUnits)
        {
            UnitSpec spec = StepRegistry.Default.Get(unitKey).Spec;
            foreach (OperationSpec operation in spec.Operations)
            {
                string receipt = AiToolHandlers.Call("ltools_units", null,
                    () => AiToolHandlers.Units(null, unitKey, null, null, null, 30, operation.Key));
                if (receipt.Length <= maxCard) continue;
                maxCard = receipt.Length;
                maxKey = $"{unitKey}#{operation.Key}";
            }
        }
        Check.True(maxCard <= 1300, $"操作卡最大 {maxCard} 字符（{maxKey}）超过 1,300");
        Check.Note($"操作卡最大 {maxKey} {maxCard}/1300");

        // 索引：模块单元行带 operations / defaultOperation；query 能按操作中文名找到单元。
        Dictionary<string, object?> index = AiToolHandlers.Units("加法", null, null, null, null, 30);
        Dictionary<string, object?>? dataRow = ((IEnumerable<Dictionary<string, object?>>)index["units"]!)
            .FirstOrDefault(r => (string?)r["key"] == "data");
        Check.True(dataRow != null && dataRow.TryGetValue("operations", out object? opsValue) &&
                   opsValue is List<string> ops && ops.Contains("add") && ops.Contains("roundNumber"),
            "索引行带 operations 列表");
        Check.Equal("now", (string?)dataRow?["defaultOperation"], "索引行带 defaultOperation");
        Dictionary<string, object?> search = AiToolHandlers.Units("加法", null, null, null, null, 30);
        Check.True(((IEnumerable<Dictionary<string, object?>>)search["units"]!)
            .Any(r => (string?)r["key"] == "data"), "query 按操作中文名命中模块单元");

        AiToolException unknown = Check.Throws<AiToolException>(
            () => AiToolHandlers.Units(null, "data", null, null, null, 30, "nosuch"),
            "查询未知操作");
        Check.Equal("unknown_operation", unknown.Code, "未知操作卡片错误码");
    }

    // ============ Probe ============

    private static void ProbeOperations()
    {
        Check.True(AiProbe.IsProbeable("data", "add"), "data#add 可 probe");
        Check.True(AiProbe.IsProbeable("data", "roundNumber"), "data#roundNumber 可 probe");
        Check.False(AiProbe.IsProbeable("data", "nosuch"), "未知操作不可 probe");
        Check.False(AiProbe.IsProbeable("mouse", "click"), "mouse#click 操作不可 probe");
        Check.True(AiProbe.IsProbeable("mouse", "cursor"), "mouse#cursor 可 probe");
        Check.True(AiProbe.IsProbeable("keyboard", "keyState"), "keyboard#keyState 可 probe");
        Check.False(AiProbe.IsProbeable("keyboard", "tap"), "keyboard#tap 不可 probe");
        Check.False(AiProbe.IsProbeable("input.readSelection"), "input.readSelection 有注入副作用不可 probe");
        Check.False(AiProbe.IsProbeable("input.sendText"), "input.sendText 会注入不可 probe");
        Check.False(AiProbe.IsProbeable("input.clickImage"), "input.clickImage 会点击不可 probe");
        Check.False(AiProbe.IsProbeable("input.clickText"), "input.clickText 会点击不可 probe");
        Check.False(AiProbe.IsProbeable("clipboard", "readText"), "clipboard#readText 操作不可 probe");
        Check.False(AiProbe.IsProbeable("clipboard", "waitChange"), "clipboard#waitChange 等待类不可 probe");
        Check.True(AiProbe.IsProbeable("data"), "索引级 probeable：有可 probe 操作");
        Check.True(AiProbe.IsProbeable("web", "html") && !AiProbe.IsProbeable("web", "download"),
            "web 的 html / download 操作级 probe 生效");
        Check.True(AiProbe.IsProbeable("window", "find") && AiProbe.IsProbeable("window", "list"),
            "window 的 find / list 操作可 probe");
        Check.False(AiProbe.IsProbeable("window", "wait") || AiProbe.IsProbeable("window", "uia"),
            "window 的 wait / uia 不可 probe");
        Check.True(AiProbe.IsProbeable("app", "list") && AiProbe.IsProbeable("app", "count"),
            "app 的 list / count 操作可 probe");
        Check.False(AiProbe.IsProbeable("app", "runCommand"), "app 的 runCommand 不可 probe");
        Check.True(AiProbe.IsProbeable("system", "registryRead"), "system 的 registryRead 可 probe");
        Check.False(AiProbe.IsProbeable("system", "playSound"), "system 的 playSound 不可 probe");
        Check.True(AiProbe.IsProbeable("file", "read") && AiProbe.IsProbeable("file", "list"),
            "file 的 read / list 操作级 probe 生效");
        Check.False(AiProbe.IsProbeable("file", "write") && AiProbe.IsProbeable("file", "select"),
            "file 的写 / 等人操作不可 probe");
        Check.True(AiProbe.IsProbeable("path", "parse") && AiProbe.IsProbeable("path", "folder"),
            "path 操作级 probe 生效");
        Check.True(AiProbe.IsProbeable("ltools.note", "read"), "ltools.note 的 read 操作可 probe");
        Check.False(AiProbe.IsProbeable("ltools.note", "write"), "ltools.note 的 write 操作不可 probe");
        Check.False(AiProbe.IsProbeable("ltools.share", "status"), "ltools.share 的 status 含令牌不可 probe");
        Check.False(AiProbe.IsProbeable("ltools.share", "list"), "ltools.share 的 list 依赖宿主不可 probe");
        Check.True(AiProbe.IsProbeable("ltools.stash", "list"), "ltools.stash 的 list 只读可 probe");
        Check.False(AiProbe.IsProbeable("ltools.stash", "run"), "ltools.stash 的 run 有副作用不可 probe");
        Check.False(AiProbe.IsProbeable("ltools.pins", "pin"), "ltools.pins 的 pin 不可 probe");

        // 每个声明的 Probeable 都必须安全：pure、不等人、无子步骤。
        foreach (var (spec, operation) in AiProbe.DeclaredProbeables())
        {
            Check.Equal(UnitKind.pure, operation.Kind, $"{spec.Key}#{operation.Key} probeable 必须 pure");
            Check.False(operation.RequiresHuman, $"{spec.Key}#{operation.Key} probeable 不能等人");
            Check.Equal(BodyKind.none, spec.Body, $"{spec.Key} probeable 不能带子步骤");
        }

        Dictionary<string, object?> calc = AiProbe.Run("data",
            Args(("operation", Value.FromText("multiply")), ("a", Value.FromNumber(3)), ("b", Value.FromNumber(4))),
            null, 5_000);
        Check.Equal("multiply", (string?)calc["operation"], "probe 回执带回实际 operation");
        var outputs = (Dictionary<string, object?>)calc["outputs"]!;
        Check.True(Math.Abs(Convert.ToDouble(outputs["number"]) - 12) < 0.0001, "3 × 4 = 12");

        Dictionary<string, object?> defaultOp = AiProbe.Run("data",
            Args(("format", Value.FromText("yyyy"))), null, 5_000);
        Check.Equal("now", (string?)defaultOp["operation"], "不写 operation 用默认操作 now");
        var defaultOutputs = (Dictionary<string, object?>)defaultOp["outputs"]!;
        Check.Equal(4, ((string?)defaultOutputs["text"] ?? "").Length, "默认 now：按格式输出四位年份");

        Dictionary<string, object?> addOp = AiProbe.Run("data",
            Args(("operation", Value.FromText("add")), ("a", Value.FromNumber(2)), ("b", Value.FromNumber(5))),
            null, 5_000);
        var addOutputs = (Dictionary<string, object?>)addOp["outputs"]!;
        Check.True(Math.Abs(Convert.ToDouble(addOutputs["number"]) - 7) < 0.0001, "add：2 + 5 = 7");

        AiToolException unknown = Check.Throws<AiToolException>(
            () => AiProbe.Run("data", Args(("operation", Value.FromText("nosuch"))), null, 1_000),
            "probe 未知操作");
        Check.Equal("unknown_operation", unknown.Code, "probe 未知操作错误码");

        AiToolException mouse = Check.Throws<AiToolException>(
            () => AiProbe.Run("mouse", Args(("operation", Value.FromText("move"))), null, 1_000),
            "probe 非只读模块操作");
        Check.Equal("not_probeable", mouse.Code, "mouse#move 被只读资格拦住");

        Dictionary<string, object?> cursor = AiProbe.Run("mouse",
            Args(("operation", Value.FromText("cursor"))), null, 5_000);
        Check.Equal("cursor", (string?)cursor["operation"], "probe mouse 回执带回实际 operation");
        var cursorOutputs = (Dictionary<string, object?>)cursor["outputs"]!;
        Check.True(cursorOutputs.ContainsKey("x") && cursorOutputs.ContainsKey("y"),
            "probe mouse#cursor 返回坐标");
    }

    // ============ 小工具 ============

    private static Dictionary<string, Value> Args(params (string Key, Value Value)[] items)
    {
        var args = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in items) args[pair.Key] = pair.Value;
        return args;
    }

    private static Dictionary<string, object?> CardRow(string unit, string operation)
    {
        Dictionary<string, object?> payload = AiToolHandlers.Units(null, unit, null, null, null, 30, operation);
        return ((IEnumerable<Dictionary<string, object?>>)payload["units"]!).First();
    }

    private static List<Dictionary<string, object?>> InputsOf(Dictionary<string, object?> card) =>
        card.TryGetValue("inputs", out object? value) && value is List<Dictionary<string, object?>> inputs
            ? inputs
            : new List<Dictionary<string, object?>>();

    private static List<Dictionary<string, object?>> OutputsOf(Dictionary<string, object?> card) =>
        card.TryGetValue("outputs", out object? value) && value is List<Dictionary<string, object?>> outputs
            ? outputs
            : new List<Dictionary<string, object?>>();

    private static VariableDef Var(string key, ValueKind kind) => new() { Key = key, Type = kind };

    private static ActionProgram Program(string name, VariableDef[] variables, params Step[] steps)
    {
        var program = new ActionProgram { Name = name };
        program.Variables.AddRange(variables);
        program.Steps.AddRange(steps);
        return program;
    }

    private static ActionValidationResult Validate(ActionProgram program) =>
        ActionValidator.Validate(program, null, null, draftCheck: false);

    private static ActionValidationResult Validate(Step step) =>
        Validate(Program("校验", Array.Empty<VariableDef>(), step));

    private static bool HasError(ActionValidationResult result, string suffix) =>
        result.Issues.Any(i => i.Severity == IssueSeverity.error && i.Path.EndsWith(suffix, StringComparison.Ordinal));

    private static bool HasWarning(ActionValidationResult result, string suffix) =>
        result.Issues.Any(i => i.Severity == IssueSeverity.warning && i.Path.EndsWith(suffix, StringComparison.Ordinal));

    private static string Describe(ActionValidationResult result) =>
        string.Join(" | ", result.Issues.Select(i => $"{i.Severity} {i.Path} {i.Message}"));
}
