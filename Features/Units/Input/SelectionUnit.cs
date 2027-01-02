using System;
using LTools.Core.Actions;
using LTools.Features;
using static LTools.Features.Units.Input.InputArgs;

namespace LTools.Features.Units.Input;

/// <summary>
/// 读取选中文本（例外单元 <c>input.readSelection</c>）：模拟 Ctrl+C 并还原剪贴板；
/// 虽然有副作用但可供取值内联，因此 Kind=pure；不可加入只读 probe 白名单。
/// </summary>
public sealed class SelectionUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "input.readSelection",
        Name = "读取选中文本",
        Category = "键鼠与输入",
        Icon = "selection",
        Description = "读取前台应用里当前选中的文本（模拟一次复制并还原剪贴板）；没有选中时返回空文本",
        Kind = UnitKind.pure,
        Inputs = new[]
        {
            new InputSpec("timeoutMs", "整段等待预算毫秒", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(SelectionCapture.DefaultTimeoutMs),
                Description: "整段读取预算（默认 380ms）；0 只试一次，最大 5000ms"),
        },
        Outputs = new[]
        {
            new OutputSpec("text", "文本", ValueKind.text, "selection",
                Description: "读取选中文本的结果；没选中时为空"),
            new OutputSpec("found", "成立", ValueKind.@bool,
                Description: "选区是否有内容"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        double raw = args.Written("timeoutMs")
            ? Num(args, "timeoutMs", SelectionCapture.DefaultTimeoutMs)
            : SelectionCapture.DefaultTimeoutMs;
        int timeout = (int)Math.Clamp(raw, 0, 5_000);
        string text = SelectionCapture.Capture(timeout).Text;
        ctx.SetOutput("text", Value.FromText(text));
        ctx.SetOutput("found", Value.FromBool(text.Length > 0));
    }
}
