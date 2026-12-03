using System.Text.Json;
using LTools.Config;
using LTools.Core.Actions;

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
        cases.Add(new("model", "重试设置随克隆复制", RetrySurvivesClone));
        cases.Add(new("model", "触发器：只有启动后允许常驻", TriggerResidentPermission));
    }

    private static void ArgKindsRoundTrip()
    {
        Step step = Step.Of("screen.capture")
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
        choice.When.Rows.Add(ConditionRow.Of(StepArg.FromText("a"), "isEmpty"));
        choice.When.Rows.Add(ConditionRow.Of(StepArg.FromVar("b"), "equals", StepArg.FromNumber(2), negate: true));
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
        Check.Equal(2, back.Steps[1].When.Rows.Count, "条件行数");
        Check.Equal("b", back.Steps[1].When.Rows[1].Left?.VariablePath, "条件左值（变量引用）");
        Check.True(back.Steps[1].When.Rows[1].Negate, "条件取反");
        Check.Equal("c", back.Steps[1].Elif[0].When.Rows[0].Right?.Literal.AsText(), "否则如果的条件");
        Check.Equal(1, back.Steps[1].Elif[0].Steps.Count, "否则如果的子步骤");
        Check.Equal(FailMode.@continue, back.Steps[0].OnFail, "失败策略");
        Check.Equal(20, back.Steps[0].DelayMs, "步骤延迟");
        Check.Equal(2, back.Steps[0].Retry, "重试次数");
        Check.Equal(800, back.Steps[0].RetryDelayMs, "重试间隔");
        Check.True(back.Steps[0].Disabled, "跳过标记");
        Check.Equal("遍历", back.Steps[0].Note, "备注");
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
        Check.Equal(Step.DefaultRetryDelayMs, Step.Of("test.echo").RetryDelayMs, "默认间隔");
    }

    /// <summary>常驻动作只能被「启动后」拉起：事件 / 定时仍拒绝。</summary>
    private static void TriggerResidentPermission()
    {
        Check.True(new TriggerRule { Kind = TriggerKind.startup }.CanStartResident, "启动后允许");
        Check.False(new TriggerRule { Kind = TriggerKind.@event }.CanStartResident, "事件拒绝");
        Check.False(new TriggerRule { Kind = TriggerKind.timer }.CanStartResident, "定时拒绝");
    }
}
