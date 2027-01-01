using LTools.Core.Actions;

namespace LTools.Features.Units.Data;

/// <summary>
/// 跨动作状态模块（单段模块名 <c>state</c>）：读 / 写跨动作持久状态表。
/// </summary>
public sealed class StateModuleUnit : IStepUnit
{
    private static readonly ActionErrorKind[] Failures =
    {
        ActionErrorKind.unknown, ActionErrorKind.precondition,
    };

    private static string Ex(string op, params (string Key, string Json)[] args)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append("{\"name\":\"").Append(op)
            .Append("\",\"steps\":[{\"unit\":\"state\",\"in\":{\"operation\":\"").Append(op).Append('"');
        foreach ((string key, string json) in args)
            sb.Append(",\"").Append(key).Append("\":").Append(json);
        sb.Append("}}]}");
        return sb.ToString();
    }

    public UnitSpec Spec { get; } = new()
    {
        Key = "state",
        Name = "状态",
        Category = "文本与数据",
        Icon = "pin",
        Description = "跨动作持久状态（state/values.json）：存状态 / 读状态，保留类型，重启后还能读到",
        Kind = UnitKind.action,
        DefaultOperation = "get",
        Operations = new[]
        {
            new OperationSpec(
                "set", "存状态", new[] { "key", "value" }, new[] { "value", "replaced" },
                UnitKind.action, RequiresHuman: false, Failures, Probeable: false,
                new[] { "存状态", "set", "写状态" },
                "把值存进跨动作状态表（state/values.json）；下次运行、重启后还能读到",
                Ex("set", ("key", "\"counter\""), ("value", "1"))),
            new OperationSpec(
                "get", "读状态", new[] { "key", "defaultValue" }, new[] { "value", "found" },
                UnitKind.pure, RequiresHuman: false, Failures, Probeable: true,
                new[] { "读状态", "get", "取状态" },
                "从跨动作状态表里取值；键不存在时 found = false，并给出默认值",
                Ex("get", ("key", "\"counter\""))),
        },
        Inputs = new[]
        {
            new InputSpec("key", "键", ValueKind.text, InputEditor.text, Required: true,
                Description: "自己定的名字，如 lastRun / counter；同一个键就是同一格"),
            new InputSpec("value", "值", null, InputEditor.multiline,
                Description: "要存的值；填变量时保留列表 / 对象类型，直接写文本就是文本"),
            new InputSpec("defaultValue", "默认值", null, InputEditor.text,
                Description: "键不存在时用它；留空就是空文本"),
        },
        Outputs = new[]
        {
            new OutputSpec("value", "值", null, "value",
                Description: "存进去的值（类型保留）；不存在时是默认值"),
            new OutputSpec("replaced", "覆盖了旧值", ValueKind.@bool,
                Description: "这个键原来就有值时为真"),
            new OutputSpec("found", "存在", ValueKind.@bool,
                Description: "这个键是否有值"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string op = args.Text("operation").Trim().ToLowerInvariant();
        switch (op)
        {
            case "set":
            {
                string key = args.Text("key").Trim();
                var value = args.TryGet("value") ?? Value.Empty;
                var old = ActionStateStore.Set(key, value);
                ctx.SetOutput("value", value);
                ctx.SetOutput("replaced", Value.FromBool(old != null));
                break;
            }
            case "get":
            {
                string key = args.Text("key").Trim();
                if (ActionStateStore.TryGet(key, out var value))
                {
                    ctx.SetOutput("value", value);
                    ctx.SetOutput("found", Value.FromBool(true));
                    return;
                }
                ctx.SetOutput("value", args.TryGet("defaultValue") ?? Value.Empty);
                ctx.SetOutput("found", Value.FromBool(false));
                break;
            }
            default:
                throw new ActionException($"未知状态操作：{op}");
        }
    }
}
