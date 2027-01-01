using System.Globalization;
using System.Text.Json;
using LTools.Core.Actions;

namespace LTools.Features.Units.Data;

/// <summary>数值计算。</summary>
public sealed class CalcUnit : IStepUnit
{
    private static OperationSpec Op(string key, string label, string description,
        string[]? inputs = null, bool round = false)
    {
        var opInputs = inputs ?? (round ? new[] { "digits" } : Array.Empty<string>());
        return new OperationSpec(
            key, label, opInputs, new[] { "number", "text" },
            UnitKind.pure, RequiresHuman: false,
            new[] { ActionErrorKind.precondition, ActionErrorKind.unknown },
            Probeable: true,
            new[] { label }, description);
    }

    public UnitSpec Spec { get; } = new()
    {
        Key = "data.calc",
        Name = "计算",
        Category = "文本与数据",
        Icon = "calc",
        Description = "加减乘除、取余、幂、最值、绝对值、四舍五入",
        Kind = UnitKind.pure,
        DefaultOperation = "add",
        Operations = new[]
        {
            Op("add", "加法", "A + B"),
            Op("subtract", "减法", "A − B"),
            Op("multiply", "乘法", "A × B"),
            Op("divide", "除法", "A ÷ B；除数为 0 报前置条件错误"),
            Op("modulo", "取余", "A 除以 B 的余数；除数为 0 报前置条件错误"),
            Op("power", "乘方", "A 的 B 次方"),
            Op("min", "最小值", "取 A / B 的较小值"),
            Op("max", "最大值", "取 A / B 的较大值"),
            Op("abs", "绝对值", "A 的绝对值"),
            Op("round", "四舍五入", "按小数位对 A 做银行家舍入", round: true),
        },
        Inputs = new[]
        {
            new InputSpec("a", "A", ValueKind.number, InputEditor.number, Required: true,
                Description: "数字；纯数字文本也能直接给（如正则提取出的 2.7），运行时按数字解析，不做千分位 / 货币符号清洗"),
            new InputSpec("b", "B", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(0),
                Description: "数字；同 A，纯数字文本会被解析成数字"),
            new InputSpec("digits", "小数位", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(0)),
        },
        Outputs = new[]
        {
            new OutputSpec("number", "结果", ValueKind.number, "number", Description: "计算结果（数值）"),
            new OutputSpec("text", "文本", ValueKind.text, Description: "计算结果的文本形式"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string op = args.Text("operation").Trim().ToLowerInvariant();
        double a = args.Number("a");
        double b = args.Number("b");

        double result = op switch
        {
            "add" => a + b,
            "subtract" => a - b,
            "multiply" => a * b,
            "divide" => Math.Abs(b) < double.Epsilon
                ? throw new ActionException("除数不能为 0")
                : a / b,
            "modulo" => Math.Abs(b) < double.Epsilon
                ? throw new ActionException("取余的除数不能为 0")
                : a % b,
            "power" => Math.Pow(a, b),
            "min" => Math.Min(a, b),
            "max" => Math.Max(a, b),
            "abs" => Math.Abs(a),
            // 与 data.number 共用同一套舍入规则；"banker" = Math.Round 的默认（ToEven），
            // 保持 data.calc 原有语义不变，别再各写一份。
            "round" => NumberUnit.Round(a, (int)Math.Clamp(args.Number("digits"), 0, 15), "banker"),
            _ => throw new ActionException($"未知运算：{op}"),
        };

        if (double.IsNaN(result) || double.IsInfinity(result))
            throw new ActionException($"计算结果无效（{op}）");

        ctx.SetOutput("number", Value.FromNumber(result));
        ctx.SetOutput("text", Value.FromText(
            result.ToString("0.############", CultureInfo.InvariantCulture)));
    }
}

/// <summary>时间：当前时间 / 按格式输出 / 偏移。</summary>
