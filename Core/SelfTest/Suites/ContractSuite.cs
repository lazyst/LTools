using LTools.Core.Actions;
using LTools.Features.Units.Data;
using LTools.Features.Units.Text;
using LTools.Features.Units.Windows;

namespace LTools.Core.SelfTest;

/// <summary>
/// 动作单元契约（<c>docs/action-units.md</c> 建议 1-8）：说明写清「哪个 operation 写哪个输出」，
/// 声明了 <c>found</c> 的单元每步都写它，恒真的 <c>found</c> 说明失败语义，
/// 引擎在每一步执行前把 <c>out</c> 映射到的变量清成零值。
/// </summary>
/// <remarks>
/// 引擎从建议 8 起会预清输出变量，所以「读到上一步的旧值」已经不可能发生；
/// 这里改成从**轨迹**确认单元真的写了 <c>found</c>（没写就不会出现在 <c>Outputs</c> 里），
/// 两条一起才说明「值对」而不是「靠预清兜住的」。
/// </remarks>
internal static class ContractSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("contract", "data.list 的输出说明写清 operation", ListOutputDocs));
        cases.Add(new("contract", "data.list 的 found 每步都写", ListFoundWritten));
        cases.Add(new("contract", "text.process 的 found 每步都写", TextFoundWritten));
        cases.Add(new("contract", "file.operation 的 move 显示「移动」", FileOperationLabels));
        cases.Add(new("contract", "恒真的 found 说明了失败语义", AlwaysTrueFoundDocs));
        cases.Add(new("contract", "图片路径参数声明成文本", ImagePathTypes));
        cases.Add(new("contract", "枚举选项值都能被派发", OptionDispatch));
        cases.Add(new("contract", "鼠标滚轮按格发、带每格间隔", WheelInterval));
        cases.Add(new("contract", "拖动到指定坐标是独立操作", DragToSpec));
        cases.Add(new("contract", "等人步骤由引擎暂停预算", HumanWaitPausesRun));
        cases.Add(new("contract", "等待类返回 false、命中类找不到才算失败", WaitSemantics));
        cases.Add(new("contract", "执行前把 out 变量清成零值", OutputsCleared));
        cases.Add(new("contract", "预清不影响自我赋值与追加", AppendStillWorks));
    }

    private static void ListOutputDocs()
    {
        UnitSpec spec = StepRegistry.Default.Get("data.list").Spec;

        string list = Doc(spec, "list");
        Check.True(list.Contains("count") && list.Contains("removeAt"),
            "列表输出要列清哪些 operation 写它：" + list);

        string text = Doc(spec, "text");
        Check.True(text.Contains("join") && text.Contains("sum"),
            "文本输出要写清 join / sum / avg 这类来源：" + text);

        string number = Doc(spec, "number");
        Check.True(number.Contains("indexOf") && number.Contains("sum"),
            "数值输出要写清下标与求和两类来源：" + number);

        string found = Doc(spec, "found");
        Check.True(found.Contains("false"), "found 说明要写「其余操作写 false」：" + found);
    }

    private static void ListFoundWritten()
    {
        var registry = TestRegistry.Create(new ListUnit());
        var program = new ActionProgram { Name = "列表 found" };
        program.Variables.Add(Var("l", ValueKind.list));
        program.Variables.Add(Var("hit", ValueKind.@bool));
        program.Steps.Add(Step.Of("data.list")
            .WithText("operation", "split").WithText("value", "a,b").Output("list", "l"));
        program.Steps.Add(Step.Of("data.list")
            .WithText("operation", "contains").WithVar("list", "l").WithText("value", "b")
            .Output("found", "hit"));
        program.Steps.Add(Step.Of("data.list")
            .WithText("operation", "count").WithVar("list", "l").Output("found", "hit"));

        var outputs = new Dictionary<string, IReadOnlyDictionary<string, Value>>();
        ActionRunResult result = new ActionEngine(registry).Run(program, new ActionRunOptions
        {
            StepTrace = t => { lock (outputs) outputs[t.Path] = t.Outputs; },
        });

        Check.True(result.Ok, "三步都该成功：" + result.Error);
        Check.Equal(false, result.Variables["hit"].AsBool(), "count 不查找，found 应是 false");
        Check.True(outputs.TryGetValue("/steps/2", out var written) && written.ContainsKey("found"),
            "count 也要**自己写** found（靠预清兜住的 false 不算数）");
    }

    private static void TextFoundWritten()
    {
        var registry = TestRegistry.Create(new ProcessTextUnit());
        var program = new ActionProgram { Name = "文本 found" };
        program.Variables.Add(Var("hit", ValueKind.@bool));
        program.Variables.Add(Var("pos", ValueKind.number));
        program.Steps.Add(Step.Of("text.process")
            .WithText("operation", "indexOf").WithText("text", "abc").WithText("find", "b")
            .Output("found", "hit").Output("number", "pos"));
        program.Steps.Add(Step.Of("text.process")
            .WithText("operation", "trim").WithText("text", " x ").Output("found", "hit"));

        var outputs = new Dictionary<string, IReadOnlyDictionary<string, Value>>();
        ActionRunResult result = new ActionEngine(registry).Run(program, new ActionRunOptions
        {
            StepTrace = t => { lock (outputs) outputs[t.Path] = t.Outputs; },
        });

        Check.True(result.Ok, "两步都该成功：" + result.Error);
        Check.Equal(1d, result.Variables["pos"].AsNumber(), "indexOf 的位置（从 0 数）");
        Check.Equal(false, result.Variables["hit"].AsBool(), "trim 不查找，found 应是 false");
        Check.True(outputs.TryGetValue("/steps/1", out var written) && written.ContainsKey("found"),
            "trim 也要自己写 found");
    }

    private static void FileOperationLabels()
    {
        UnitSpec spec = StepRegistry.Default.Get("file.operation").Spec;
        InputSpec op = spec.Inputs.Single(i => i.Key == "operation");

        Check.Equal("移动", OptionLabels.For(op, "move"),
            "file.operation 的 move 不该跟着鼠标的「移动到」");
        Check.Equal("复制", OptionLabels.For(op, "copy"), "其余选项仍走全局表");
    }

    /// <summary>
    /// 滚轮不会再合成一条大 delta：一格一条消息，多出来的「每格间隔」只在两种滚轮操作下可见。
    /// </summary>
    private static void WheelInterval()
    {
        UnitSpec spec = StepRegistry.Default.Get("input.mouse").Spec;
        InputSpec interval = spec.Inputs.Single(i => i.Key == "wheelInterval");

        Check.True(interval.Advanced, "「每格间隔」收在高级参数里");
        Check.True(interval.Default != null && Math.Abs(interval.Default.AsNumber() - 20) < 0.001,
            "默认 20 毫秒");

        foreach (string op in new[] { "wheelUp", "wheelDown" })
        {
            Step step = Step.Of("input.mouse").WithText("operation", op);
            Check.True(VisibleWhen.IsVisible(interval, step.In, spec), $"「{op}」显示每格间隔");
        }

        Step click = Step.Of("input.mouse").WithText("operation", "click");
        Check.False(VisibleWhen.IsVisible(interval, click.In, spec), "其它操作不显示每格间隔");
    }

    /// <summary>
    /// 「拖动到」是独立操作：终点 <c>toX</c> / <c>toY</c> 只在它下面可见，
    /// 位移 <c>dx</c> / <c>dy</c> 只在「相对移动 / 拖动」下可见——两套参数不混着显示。
    /// 两个参数都挂了「屏幕拖动…」：拖一次就同时填好起点与终点 / 位移。
    /// </summary>
    private static void DragToSpec()
    {
        UnitSpec spec = StepRegistry.Default.Get("input.mouse").Spec;
        InputSpec operation = spec.Inputs.Single(i => i.Key == "operation");
        InputSpec toX = spec.Inputs.Single(i => i.Key == "toX");
        InputSpec dx = spec.Inputs.Single(i => i.Key == "dx");

        Check.Equal("拖动到", OptionLabels.For(operation, "dragTo"), "dragTo 的中文名");

        Step dragTo = Step.Of("input.mouse").WithText("operation", "dragTo");
        Check.True(VisibleWhen.IsVisible(toX, dragTo.In, spec), "「拖动到」显示目标坐标");
        Check.False(VisibleWhen.IsVisible(dx, dragTo.In, spec), "「拖动到」不显示位移");

        Step drag = Step.Of("input.mouse").WithText("operation", "drag");
        Check.True(VisibleWhen.IsVisible(dx, drag.In, spec), "「拖动」显示位移");
        Check.False(VisibleWhen.IsVisible(toX, drag.In, spec), "「拖动」不显示目标坐标");

        Check.True(dx.PickerSet.HasFlag(PickerKind.drag), "位移参数能「屏幕拖动…」一次填好起点与位移");
        Check.True(toX.PickerSet.HasFlag(PickerKind.drag), "目标坐标也能「屏幕拖动…」");
    }

    private static void AlwaysTrueFoundDocs()    {
        foreach (string key in new[] { "crypto.encrypt", "web.download", "ui.textWindow" })
        {
            string doc = Doc(StepRegistry.Default.Get(key).Spec, "found");
            Check.True(doc.Contains("报错") || doc.Contains("抛错"),
                $"单元「{key}」的 found 恒为真，说明要写清「失败整步报错」：" + doc);
        }
    }

    private static void ImagePathTypes()
    {
        foreach (string key in new[] { "clipboard.image", "image.info" })
        {
            InputSpec path = StepRegistry.Default.Get(key).Spec.Inputs.Single(i => i.Key == "path");
            Check.Equal(ValueKind.text, path.Type,
                $"单元「{key}」的 path 是文件路径，声明成 any 会让 consumes:\"text\" 反查漏掉它");
        }
    }

    private static void OptionDispatch()
    {
        UnitSpec listSpec = StepRegistry.Default.Get("data.list").Spec;
        foreach (string option in listSpec.Inputs.Single(i => i.Key == "operation").Options!)
        {
            var program = new ActionProgram { Name = "列表派发" };
            program.Variables.Add(Var("l", ValueKind.list));
            program.Steps.Add(Step.Of("data.list")
                .WithText("operation", "split").WithText("value", "1,2").Output("list", "l"));
            program.Steps.Add(Step.Of("data.list")
                .WithText("operation", option).WithVar("list", "l")
                .WithText("value", "1").With("index", StepArg.FromNumber(0)));

            ActionRunResult result = new ActionEngine(TestRegistry.Create(new ListUnit())).Run(program);
            Check.False((result.Error ?? "").Contains("未知"),
                $"data.list 的「{option}」是声明过的选项，必须能派发：" + result.Error);
        }

        UnitSpec textSpec = StepRegistry.Default.Get("text.process").Spec;
        foreach (string option in textSpec.Inputs.Single(i => i.Key == "operation").Options!)
        {
            var program = new ActionProgram { Name = "文本派发" };
            program.Steps.Add(Step.Of("text.process")
                .WithText("operation", option).WithText("text", "abc")
                .WithText("find", "b").WithText("replace", "x").WithText("separator", ",")
                .With("list", StepArg.FromValue(Value.FromList(
                    [Value.FromText("a"), Value.FromText("b")]))));

            ActionRunResult result = new ActionEngine(TestRegistry.Create(new ProcessTextUnit())).Run(program);
            Check.False((result.Error ?? "").Contains("未知"),
                $"text.process 的「{option}」是声明过的选项，必须能派发：" + result.Error);
        }
    }

    /// <summary>等人步骤在引擎层统一暂停运行时长 / 慢步骤，不需要每个单元自己调 WaitForUser。</summary>
    private static void HumanWaitPausesRun()
    {
        bool waiting = false;
        var unit = new FakeUnit("ui.confirm", "假确认", requiresHuman: true,
            run: (step, _) => waiting = step.State.IsWaitingForUser);

        var program = new ActionProgram { Name = "等人暂停" };
        program.Steps.Add(Step.Of("ui.confirm"));

        ActionRunResult result = new ActionEngine(TestRegistry.Create(unit)).Run(program);
        Check.True(result.Ok, "假确认步骤应成功：" + result.Error);
        Check.True(waiting, "执行等人步骤时运行状态应处于 WaitForUser");

        bool after = false;
        var mark = new FakeUnit("test.mark", "计数测试",
            run: (step, _) => after = step.State.IsWaitingForUser);
        var program2 = new ActionProgram { Name = "非等人" };
        program2.Steps.Add(Step.Of("test.mark"));
        ActionEngine engine = new(TestRegistry.Create(mark));
        Check.True(engine.Run(program2).Ok, "普通步骤应成功");
        Check.False(after, "非等人步骤不该暂停预算");
    }

    /// <summary>等待类超时是正常返回（done / found / changed = false）；命中类找不到才是 notFound。</summary>
    private static void WaitSemantics()
    {
        foreach (string key in new[]
                 {
                     "window.wait", "input.waitClipboard", "browser.wait", "screen.waitChange",
                     "ui.confirm", "ui.select", "browser.waitResponse",
                 })
        {
            UnitSpec spec = StepRegistry.Default.Get(key).Spec;
            Check.True(spec.Inputs.Any(input => input.Key.Equals("timeoutMs", StringComparison.OrdinalIgnoreCase)),
                $"{key} 应有 timeoutMs");
            Check.True(spec.Failures.Contains(ActionErrorKind.timeout),
                $"{key} 的失败矩阵应标 timeout");
        }

        foreach (string key in new[] { "screen.findImage", "screen.findText", "input.clickImage", "input.clickText" })
        {
            UnitSpec spec = StepRegistry.Default.Get(key).Spec;
            Check.True(spec.Failures.Contains(ActionErrorKind.notFound),
                $"{key} 找不到应是 notFound");
            Check.True(spec.Inputs.Any(input => input.Key == "untilFound"),
                $"{key} 应有「直到找到」开关");
        }

        // 等待窗口：等不到不是失败，输出 done = false（现有 EngineSuite 还覆盖五种条件）。
        var program = new ActionProgram { Name = "等待窗口超时" };
        program.Variables.Add(Var("done", ValueKind.@bool));
        program.Steps.Add(Step.Of("window.wait")
            .WithText("condition", "appear")
            .WithText("title", "绝对不存在的窗口标题-自测")
            .With("timeoutMs", StepArg.FromNumber(1))
            .Output("done", "done"));
        ActionRunResult result = new ActionEngine(TestRegistry.Create(new WindowWaitUnit())).Run(program);
        Check.True(result.Ok, "等待窗口超时不该失败：" + result.Error);
        Check.False(result.Variables["done"].AsBool(), "等不到时 done = false");
    }

    private static void OutputsCleared()
    {
        var partial = new FakeUnit("test.partial", "部分输出测试",
            inputs: new[] { new InputSpec("text", "文本") },
            outputs: new[]
            {
                new OutputSpec("text", "文本", ValueKind.text),
                new OutputSpec("found", "成立", ValueKind.@bool),
                new OutputSpec("number", "数值", ValueKind.number),
                new OutputSpec("list", "列表", ValueKind.list),
            },
            run: (step, args) => step.SetOutput("text", args.TryGet("text") ?? Value.Empty));

        var program = new ActionProgram { Name = "预清输出" };
        program.Variables.Add(Var("t", ValueKind.text));
        program.Variables.Add(Var("hit", ValueKind.@bool));
        program.Variables.Add(Var("n", ValueKind.number));
        program.Variables.Add(Var("items", ValueKind.list));

        // 先把四个变量都写成非零值，再跑一个只写 text 的步骤。
        program.Steps.Add(Step.Of("test.scope").WithText("name", "hit").With("value", StepArg.FromBool(true)));
        program.Steps.Add(Step.Of("test.scope").WithText("name", "n").With("value", StepArg.FromNumber(7)));
        program.Steps.Add(Step.Of("test.scope").WithText("name", "items")
            .With("value", StepArg.FromValue(Value.FromList([Value.FromText("a")]))));
        program.Steps.Add(Step.Of("test.partial").WithText("text", "x")
            .Output("text", "t").Output("found", "hit").Output("number", "n").Output("list", "items"));

        ActionRunResult result = new ActionEngine(TestRegistry.Create(partial)).Run(program);

        Check.True(result.Ok, "四步都该成功：" + result.Error);
        Check.Equal("x", result.Variables["t"].AsText(), "写了的输出照常");
        Check.Equal(false, result.Variables["hit"].AsBool(), "没写的布尔输出 = false");
        Check.Equal(0d, result.Variables["n"].AsNumber(), "没写的数字输出 = 0");
        Check.Equal(0, result.Variables["items"].AsList().Count, "没写的列表输出 = 空列表");
    }

    private static void AppendStillWorks()
    {
        var program = new ActionProgram { Name = "自我赋值" };
        program.Variables.Add(Var("a", ValueKind.text, Value.FromText("x")));
        program.Variables.Add(Var("l", ValueKind.list,
            Value.FromList([Value.FromText("a"), Value.FromText("b")])));

        // 参数在清空**之前**求值：追加读到的还是旧值。
        program.Steps.Add(Step.Of("flow.set").WithText("name", "a").WithText("value", "${a}")
            .With("append", StepArg.FromBool(true)));

        // 同一个变量既当输入又当输出：输入解析在清空之前，列表不该丢。
        program.Steps.Add(Step.Of("data.list").WithText("operation", "add")
            .WithVar("list", "l").WithText("value", "c").Output("list", "l"));

        ActionRunResult result = new ActionEngine(TestRegistry.Create(new ListUnit())).Run(program);

        Check.True(result.Ok, "两步都该成功：" + result.Error);
        Check.Equal("xx", result.Variables["a"].AsText(), "flow.set 追加仍读到旧值");
        Check.Equal("a,b,c", string.Join(",", result.Variables["l"].AsList().Select(v => v.AsText())),
            "既当输入又当输出的列表不该被清空吃掉");
    }

    private static string Doc(UnitSpec spec, string key) =>
        spec.Outputs.Single(o => o.Key == key).Description ?? "";

    private static VariableDef Var(string key, ValueKind kind, Value? value = null) =>
        new() { Key = key, Type = kind, Default = value };
}
