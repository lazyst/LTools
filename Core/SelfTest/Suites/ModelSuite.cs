using System.Text.Json;
using LTools.Config;
using LTools.Core.Actions;
using LTools.Core.Ai;

namespace LTools.Core.SelfTest;

/// <summary>步骤模型与 JSON：三态参数、嵌套子步骤、程序整体往返。</summary>
internal static class ModelSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("model", "参数三态往返", ArgKindsRoundTrip));
        cases.Add(new("model", "整串变量写成字面量仍是字面量", LiteralVariableTextStaysLiteral));
        cases.Add(new("model", "空变量名报错", EmptyVariableNameFails));
        cases.Add(new("model", "参数里的内联取值被拒绝", InlineArgRejected));
        cases.Add(new("model", "空值按空文本读", NullArgBecomesEmptyText));
        cases.Add(new("model", "不认识的键当对象字面量", UnknownObjectIsLiteral));
        cases.Add(new("model", "程序整体往返", ProgramRoundTrip));
        cases.Add(new("model", "再次运行策略 JSON 往返与克隆", RepeatRoundTrip));
        cases.Add(new("model", "允许并发多实例：缺字段默认 false、往返、克隆与子动作归零", AllowMultipleInstancesRoundTrip));
        cases.Add(new("model", "重试设置随克隆复制", RetrySurvivesClone));
        cases.Add(new("model", "动作级默认与步骤跟随 / 显式覆盖解析", StepDefaultsResolve));
        cases.Add(new("model", "动作级默认的持久化与旧格式读取", StepDefaultsStorage));
        cases.Add(new("model", "触发器：只有启动后允许常驻", TriggerResidentPermission));
    }

    private static void ArgKindsRoundTrip()
    {
        Step step = Step.Of("screen")
            .WithText("operation", "capture")
            .WithText("mode", "rect")
            .With("count", StepArg.FromNumber(3))
            .With("flag", StepArg.FromBool(true))
            .With("list", StepArg.FromValue(Value.FromList(new[] { Value.FromText("a"), Value.FromNumber(1) })))
            .With("obj", StepArg.FromValue(Value.Object(("k", Value.FromText("v")))))
            .WithVar("path", "some.var");

        string json = JsonSerializer.Serialize(step);
        Step back = JsonSerializer.Deserialize<Step>(json)!;

        Check.Equal(StepArgKind.literal, back.In["mode"].Kind, "文本仍是字面量");
        Check.Equal(3d, back.In["count"].Literal.AsNumber(), "数字仍是数字");
        Check.Equal(true, back.In["flag"].Literal.AsBool(), "布尔仍是布尔");
        Check.Equal(ValueKind.list, back.In["list"].Literal.Kind, "列表仍是列表");
        Check.Equal(ValueKind.@object, back.In["obj"].Literal.Kind, "对象仍是对象");
        Check.Equal(StepArgKind.variable, back.In["path"].Kind, "变量仍是变量");
        Check.Equal("some.var", back.In["path"].VariablePath, "变量名");
        Check.Equal(json, JsonSerializer.Serialize(back), "往返后 JSON 应完全一致");
    }

    private static void LiteralVariableTextStaysLiteral()
    {
        Step step = Step.Of("test.echo").WithText("text", "${items}");
        string json = JsonSerializer.Serialize(step);
        Step back = JsonSerializer.Deserialize<Step>(json)!;

        Check.Equal(StepArgKind.literal, back.In["text"].Kind, "写成字面量的 ${items} 仍是字面量");
        Check.Equal("${items}", back.In["text"].Literal.AsText(), "原文保留");
    }

    private static void EmptyVariableNameFails()
    {
        Check.Throws<JsonException>(
            () => JsonSerializer.Deserialize<Step>("{\"unit\":\"x\",\"in\":{\"a\":{\"var\":\"  \"}}}"),
            "{\"var\": \"\"} 应报 JSON 错误");
    }

    private static void InlineArgRejected()
    {
        // 内联取值已移除：参数里的 {"unit": …} 要明确报错，别静默当成「对象字面量」。
        Check.Throws<JsonException>(
            () => JsonSerializer.Deserialize<Step>(
                "{\"unit\":\"flow.set\",\"in\":{\"value\":{\"unit\":\"test.echo\",\"in\":{}}}}"),
            "参数里的内联取值应被明确拒绝");
    }

    private static void NullArgBecomesEmptyText()
    {
        Step step = JsonSerializer.Deserialize<Step>("{\"unit\":\"x\",\"in\":{\"a\":null}}")!;
        Check.Equal(StepArgKind.literal, step.In["a"].Kind, "null 读成字面量");
        Check.Equal("", step.In["a"].Literal.AsText(), "null 读成空文本");
        Check.True(step.In["a"].IsEmpty, "空文本算「等于没填」");
    }

    private static void UnknownObjectIsLiteral()
    {
        Step step = JsonSerializer.Deserialize<Step>("{\"unit\":\"x\",\"in\":{\"a\":{\"foo\":1}}}")!;
        Check.Equal(StepArgKind.literal, step.In["a"].Kind, "没有 var / unit 的对象是字面量");
        Check.Equal(ValueKind.@object, step.In["a"].Literal.Kind, "对象值");
    }

    private static void ProgramRoundTrip()
    {
        var program = new ActionProgram
        {
            Id = "id1",
            Name = "往返测试",
            Icon = "star",
            Description = "一句话说明",
            Resident = true,
        };
        program.StepDefaults.OnFail = FailMode.@continue;
        program.StepDefaults.DelayMs = 15;
        program.StepDefaults.Retry = 1;
        program.StepDefaults.RetryDelayMs = 700;

        program.Variables.Add(new VariableDef
        {
            Key = "items",
            Type = ValueKind.list,
            Default = Value.FromList(new[] { Value.FromText("a") }),
            Label = "列表",
            Direction = VariableDirection.input,
        });

        Step loop = Step.Of("flow.forEach").WithVar("items", "items").Output("item", "cur");
        loop.Note = "遍历";
        loop.DelayMs = 20;
        loop.Disabled = true;
        loop.OnFail = FailMode.@continue;
        loop.Retry = 2;
        loop.RetryDelayMs = 800;
        loop.Body.Add(Step.Of("test.echo").WithText("text", "${cur}").Output("text", "last"));
        loop.Then.Add(Step.Of("flow.break"));

        Step choice = Step.Of("flow.if");
        choice.When.Match = ConditionMatch.any;
        choice.When.Rows.Add(ConditionRow.Of(StepArg.FromText("a"), "isNotEmpty"));
        choice.When.Rows.Add(ConditionRow.Of(StepArg.FromVar("b"), "equals", StepArg.FromNumber(2), negate: true));
        choice.When.Rows.Add(ConditionRow.Of(StepArg.FromVar("b"), "isFalse"));
        choice.Else.Add(Step.Of("flow.set").WithText("name", "x").WithText("value", "1"));

        var elif = new Branch();
        elif.When.Rows.Add(ConditionRow.Of(StepArg.FromText("b"), "equals", StepArg.FromText("c")));
        elif.Steps.Add(Step.Of("flow.set").WithText("name", "x").WithText("value", "2"));
        choice.Elif.Add(elif);

        program.Steps.Add(loop);
        program.Steps.Add(choice);

        string json = JsonSerializer.Serialize(program);
        ActionProgram back = JsonSerializer.Deserialize<ActionProgram>(json)!;

        Check.Equal(json, JsonSerializer.Serialize(back), "程序往返后 JSON 应完全一致");
        Check.Equal("一句话说明", back.Description, "描述字段");
        Check.True(back.Resident, "常驻标记往返");
        Check.Equal(ValueKind.list, back.Variables[0].Type, "变量类型");
        Check.Equal(VariableDirection.input, back.Variables[0].Direction, "变量方向");
        Check.Equal(1, back.Steps[0].Body.Count, "循环体");
        Check.Equal(1, back.Steps[0].Then.Count, "条件分支（then）");
        Check.Equal(1, back.Steps[1].Else.Count, "条件分支（else）");
        Check.Equal(1, back.Steps[1].Elif.Count, "条件分支（elif）");
        Check.Equal(ConditionMatch.any, back.Steps[1].When.Match, "组合方式");
        Check.Equal(3, back.Steps[1].When.Rows.Count, "条件行数");
        Check.Equal("isNotEmpty", back.Steps[1].When.Rows[0].Op, "条件不为空（显式否定）");
        Check.Equal("b", back.Steps[1].When.Rows[1].Left?.VariablePath, "条件左值（变量引用）");
        Check.True(back.Steps[1].When.Rows[1].Negate, "条件取反");
        Check.Equal("isFalse", back.Steps[1].When.Rows[2].Op, "条件为假（显式否定）往返");
        Check.False(back.Steps[1].When.Rows[2].Negate, "显式为假不带取反");
        Check.Equal("c", back.Steps[1].Elif[0].When.Rows[0].Right?.Literal.AsText(), "否则如果的条件");
        Check.Equal(1, back.Steps[1].Elif[0].Steps.Count, "否则如果的子步骤");
        Check.Equal(FailMode.@continue, back.Steps[0].OnFail, "失败策略");
        Check.Equal(20, back.Steps[0].DelayMs, "步骤延迟");
        Check.Equal(2, back.Steps[0].Retry, "重试次数");
        Check.Equal(800, back.Steps[0].RetryDelayMs, "重试间隔");
        Check.True(back.Steps[0].Disabled, "跳过标记");
        Check.Equal("遍历", back.Steps[0].Note, "备注");
        Check.Equal(FailMode.@continue, back.StepDefaults.OnFail, "动作级默认失败策略往返");
        Check.Equal(15, back.StepDefaults.DelayMs, "动作级默认等待往返");
        Check.Equal(1, back.StepDefaults.Retry, "动作级默认重试次数往返");
        Check.Equal(700, back.StepDefaults.RetryDelayMs, "动作级默认重试间隔往返");
    }

    /// <summary>再次运行策略：默认 notify、非默认 JSON 往返、克隆带上；旧 JSON 缺字段读成默认。</summary>
    private static void RepeatRoundTrip()
    {
        var defaults = new ActionProgram { Name = "默认" };
        Check.Equal(ResidentRepeat.notify, defaults.OnRepeat, "默认再次运行策略 notify");
        Check.Equal("", defaults.OnRepeatAction, "默认没有目标动作");

        var program = new ActionProgram
        {
            Name = "常驻打开设置",
            Resident = true,
            OnRepeat = ResidentRepeat.action,
            OnRepeatAction = "target-action-id",
        };
        string json = JsonSerializer.Serialize(program);
        Check.Contains(json, "\"onRepeat\":\"action\"", "JSON 写出 onRepeat");
        Check.Contains(json, "\"onRepeatAction\":\"target-action-id\"", "JSON 写出 onRepeatAction");

        ActionProgram back = JsonSerializer.Deserialize<ActionProgram>(json)!;
        Check.Equal(ResidentRepeat.action, back.OnRepeat, "再次运行策略往返");
        Check.Equal("target-action-id", back.OnRepeatAction, "目标动作往返");
        Check.Equal(json, JsonSerializer.Serialize(back), "再次运行策略往返 JSON 一致");

        ActionProgram clone = program.Clone();
        Check.Equal(ResidentRepeat.action, clone.OnRepeat, "克隆保留再次运行策略");
        Check.Equal("target-action-id", clone.OnRepeatAction, "克隆保留目标动作");

        ActionProgram absent = JsonSerializer.Deserialize<ActionProgram>("{\"name\":\"旧\"}")!;
        Check.Equal(ResidentRepeat.notify, absent.OnRepeat, "旧 JSON 缺 onRepeat = notify");
        Check.Equal("", absent.OnRepeatAction, "旧 JSON 缺 onRepeatAction = 空串");
    }

    private static void AllowMultipleInstancesRoundTrip()
    {
        Check.False(new ActionProgram { Name = "默认" }.AllowMultipleInstances, "缺省默认 false（单实例）");
        ActionProgram absent = JsonSerializer.Deserialize<ActionProgram>("{\"name\":\"旧\"}")!;
        Check.False(absent.AllowMultipleInstances, "旧 JSON 缺 allowMultipleInstances = false");

        var program = new ActionProgram { Name = "并发", AllowMultipleInstances = true };
        string json = JsonSerializer.Serialize(program);
        Check.Contains(json, "\"allowMultipleInstances\":true", "JSON 写出 allowMultipleInstances");
        ActionProgram back = JsonSerializer.Deserialize<ActionProgram>(json)!;
        Check.True(back.AllowMultipleInstances, "JSON 往返保留 true");
        Check.Equal(json, JsonSerializer.Serialize(back), "JSON 往返一致");

        ActionProgram clone = program.Clone();
        Check.True(clone.AllowMultipleInstances, "Clone 保留 allowMultipleInstances=true");
        clone.AllowMultipleInstances = false;
        Check.True(program.AllowMultipleInstances, "Clone 是独立副本");

        var subDraft = new ActionProgram { Name = "子动作", AllowMultipleInstances = true, Resident = true };
        SubActionDraft.Normalize(subDraft, "sub-x");
        Check.False(subDraft.AllowMultipleInstances, "子动作规范化把 allowMultipleInstances 归零");
        Check.False(subDraft.Resident, "子动作规范化把 resident 归零");
    }

    /// <summary>重试设置要随 <see cref="Step.Clone"/> 一起复制（编辑器「复制一份」/ 撤销快照都靠它）。</summary>
    private static void RetrySurvivesClone()
    {
        Step step = Step.Of("test.echo").WithText("text", "x");
        step.Retry = 3;
        step.RetryDelayMs = 1200;

        Step copy = step.Clone();

        Check.Equal(3, copy.Retry, "克隆应带上重试次数");
        Check.Equal(1200, copy.RetryDelayMs, "克隆应带上重试间隔");
        Check.True(Step.Of("test.echo").RetryDelayMs == null, "未设置时跟随动作默认");
        Check.Equal(Step.DefaultRetryDelayMs, Step.Of("test.echo").ResolveOptions().RetryDelayMs, "默认间隔");
    }

    private static void StepDefaultsResolve()
    {
        var program = new ActionProgram { Name = "默认值解析" };
        Step follow = Step.Of("test.echo");
        program.Steps.Add(follow);

        // 缺省 = 旧行为。
        ResolvedStepOptions defaults = program.ResolveStepOptions(follow);
        Check.Equal(FailMode.stop, defaults.OnFail, "缺省失败策略 stop");
        Check.Equal(0, defaults.DelayMs, "缺省等待 0");
        Check.Equal(0, defaults.Retry, "缺省不重试");
        Check.Equal(Step.DefaultRetryDelayMs, defaults.RetryDelayMs, "缺省重试间隔 500");

        program.StepDefaults.OnFail = FailMode.@continue;
        program.StepDefaults.DelayMs = 120;
        program.StepDefaults.Retry = 2;
        program.StepDefaults.RetryDelayMs = 700;

        ResolvedStepOptions inherited = program.ResolveStepOptions(follow);
        Check.Equal(FailMode.@continue, inherited.OnFail, "跟随动作级失败策略");
        Check.Equal(120, inherited.DelayMs, "跟随动作级等待");
        Check.Equal(2, inherited.Retry, "跟随动作级重试次数");
        Check.Equal(700, inherited.RetryDelayMs, "跟随动作级重试间隔");

        // 四个字段分别显式覆盖，只影响自己那一项。
        Step overrideFail = Step.Of("test.echo");
        overrideFail.OnFail = FailMode.stop;
        ResolvedStepOptions failOnly = program.ResolveStepOptions(overrideFail);
        Check.Equal(FailMode.stop, failOnly.OnFail, "显式覆盖失败策略");
        Check.Equal(120, failOnly.DelayMs, "覆盖失败策略不影响等待");
        Check.Equal(2, failOnly.Retry, "覆盖失败策略不影响重试次数");
        Check.Equal(700, failOnly.RetryDelayMs, "覆盖失败策略不影响重试间隔");

        Step overrideDelay = Step.Of("test.echo");
        overrideDelay.DelayMs = 0;
        ResolvedStepOptions delayOnly = program.ResolveStepOptions(overrideDelay);
        Check.Equal(FailMode.@continue, delayOnly.OnFail, "覆盖等待不影响失败策略");
        Check.Equal(0, delayOnly.DelayMs, "显式覆盖等待为 0");
        Check.Equal(2, delayOnly.Retry, "覆盖等待不影响重试次数");
        Check.Equal(700, delayOnly.RetryDelayMs, "覆盖等待不影响重试间隔");

        Step overrideRetry = Step.Of("test.echo");
        overrideRetry.Retry = 0;
        ResolvedStepOptions retryOnly = program.ResolveStepOptions(overrideRetry);
        Check.Equal(FailMode.@continue, retryOnly.OnFail, "覆盖重试不影响失败策略");
        Check.Equal(120, retryOnly.DelayMs, "覆盖重试不影响等待");
        Check.Equal(0, retryOnly.Retry, "显式覆盖重试次数为 0");
        Check.Equal(700, retryOnly.RetryDelayMs, "覆盖重试不影响重试间隔");

        Step overrideRetryDelay = Step.Of("test.echo");
        overrideRetryDelay.RetryDelayMs = 50;
        ResolvedStepOptions retryDelayOnly = program.ResolveStepOptions(overrideRetryDelay);
        Check.Equal(FailMode.@continue, retryDelayOnly.OnFail, "覆盖重试间隔不影响失败策略");
        Check.Equal(120, retryDelayOnly.DelayMs, "覆盖重试间隔不影响等待");
        Check.Equal(2, retryDelayOnly.Retry, "覆盖重试间隔不影响重试次数");
        Check.Equal(50, retryDelayOnly.RetryDelayMs, "显式覆盖重试间隔");

        Step overrideRetryDelayDefault = Step.Of("test.echo");
        overrideRetryDelayDefault.RetryDelayMs = Step.DefaultRetryDelayMs;
        Check.Equal(Step.DefaultRetryDelayMs, program.ResolveStepOptions(overrideRetryDelayDefault).RetryDelayMs,
            "显式重试间隔 500 也覆盖动作默认 700（留空才跟随）");

        // 克隆带上动作级默认，且互不影响。
        ActionProgram copy = program.Clone();
        Check.Equal(2, copy.StepDefaults.Retry, "克隆带动作级默认重试");
        copy.StepDefaults.Retry = 9;
        Check.Equal(2, program.StepDefaults.Retry, "克隆的动作级默认不共享");
    }

    private static void StepDefaultsStorage()
    {
        var program = new ActionProgram { Name = "新格式" };
        program.StepDefaults.Retry = 2;
        program.StepDefaults.DelayMs = 80;
        program.Steps.Add(Step.Of("test.echo"));

        string json = JsonSerializer.Serialize(program, ConfigBundle.Options);
        using (JsonDocument document = JsonDocument.Parse(json))
        {
            JsonElement root = document.RootElement;
            Check.True(root.TryGetProperty("stepDefaults", out JsonElement saved), "写出动作级默认");
            Check.Equal(2, saved.GetProperty("retry").GetInt32(), "写出动作级重试次数");
            Check.Equal(80, saved.GetProperty("delayMs").GetInt32(), "写出动作级等待");
            JsonElement step = root.GetProperty("steps")[0];
            Check.False(step.TryGetProperty("onFail", out _), "跟随动作时不写步骤 onFail");
            Check.False(step.TryGetProperty("delayMs", out _), "跟随动作时不写步骤 delayMs");
            Check.False(step.TryGetProperty("retry", out _), "跟随动作时不写步骤 retry");
            Check.False(step.TryGetProperty("retryDelayMs", out _), "跟随动作时不写步骤 retryDelayMs");
        }

        ActionProgram fresh = JsonSerializer.Deserialize<ActionProgram>(json, ConfigBundle.Options)!;
        Check.True(fresh.Steps[0].OnFail == null && fresh.Steps[0].DelayMs == null
                   && fresh.Steps[0].Retry == null && fresh.Steps[0].RetryDelayMs == null,
            "读回仍是跟随动作（null）");
        Check.Equal(2, fresh.StepDefaults.Retry, "读回动作级重试次数");
        Check.Equal(80, fresh.StepDefaults.DelayMs, "读回动作级等待");
        Check.Equal(Step.DefaultRetryDelayMs, fresh.StepDefaults.RetryDelayMs, "缺省重试间隔 500");

        // 旧动作：没有 stepDefaults、每个步骤显式写着旧默认值 → 读成显式覆盖，有效行为不变。
        const string legacy = """
            {"id":"old","name":"旧动作","steps":[
              {"unit":"test.echo","onFail":"stop","delayMs":0,"retry":0,"retryDelayMs":500}
            ]}
            """;
        ActionProgram old = JsonSerializer.Deserialize<ActionProgram>(legacy, ConfigBundle.Options)!;
        Check.Equal(FailMode.stop, old.StepDefaults.OnFail, "旧动作缺少 stepDefaults 用默认");
        Check.Equal(FailMode.stop, old.Steps[0].OnFail, "旧动作显式字段读成覆盖");
        Check.Equal(0, old.Steps[0].DelayMs, "旧动作显式等待读成覆盖");
        Check.Equal(0, old.Steps[0].Retry, "旧动作显式重试读成覆盖");
        Check.Equal(500, old.Steps[0].RetryDelayMs, "旧动作显式重试间隔读成覆盖");
        ResolvedStepOptions resolved = old.ResolveStepOptions(old.Steps[0]);
        Check.Equal(FailMode.stop, resolved.OnFail, "旧动作失败行为不变");
        Check.Equal(0, resolved.DelayMs, "旧动作等待不变");
        Check.Equal(0, resolved.Retry, "旧动作重试不变");
        Check.Equal(Step.DefaultRetryDelayMs, resolved.RetryDelayMs, "旧动作重试间隔不变");
    }

    /// <summary>常驻动作只能被「启动后」拉起：事件 / 定时仍拒绝。</summary>
    private static void TriggerResidentPermission()
    {
        Check.True(new TriggerRule { Kind = TriggerKind.startup }.CanStartResident, "启动后允许");
        Check.False(new TriggerRule { Kind = TriggerKind.@event }.CanStartResident, "事件拒绝");
        Check.False(new TriggerRule { Kind = TriggerKind.timer }.CanStartResident, "定时拒绝");
    }
}
