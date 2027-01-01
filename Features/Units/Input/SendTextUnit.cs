using System;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Native;
using static LTools.Features.Units.Input.InputArgs;

namespace LTools.Features.Units.Input;

/// <summary>发送文本（例外单元 <c>input.sendText</c>）：单行注入 / 多行粘贴 / 逐字输入。</summary>
public sealed class SendTextUnit : IStepUnit
{
    private static readonly string[] SendModes = { "auto", "type", "paste" };

    public UnitSpec Spec { get; } = new()
    {
        Key = "input.sendText",
        Name = "发送文本",
        Category = "键鼠与输入",
        Icon = "send",
        Description = "把文本发送到当前焦点窗口；自动模式单行用注入、多行用粘贴，都不受输入法影响",
        Kind = UnitKind.action,
        Inputs = new[]
        {
            new InputSpec("text", "文本", ValueKind.text, InputEditor.multiline, Required: true,
                Description: "要发送到当前焦点窗口的文本"),
            new InputSpec("mode", "方式", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("auto"), Options: SendModes,
                Description: "自动单行注入 / 含换行走粘贴；逐字输入受输入法影响；粘贴总走剪贴板"),
            new InputSpec("appendEnter", "末尾回车", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(false), Description: "发送文本后补一个回车"),
            new InputSpec("focusDelayMs", "焦点延时毫秒", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(50), Advanced: true,
                Description: "发送前等多久，给目标窗口切到前台的时间"),
            new InputSpec("target", "目标窗口", ValueKind.text, InputEditor.text,
                Pickers: PickerKind.variable | PickerKind.window | PickerKind.clear,
                Description: "可选：窗口标题（包含匹配）。填了就先把它切到前台再输入；留空 = 当前前台",
                SpecialValues: SpecialValueList.Of(("当前前台窗口", "", null))),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        // 一次「发送文本」整体占住注入闸（含剪贴板粘贴 + 等焦点），并发时不会把两段文本搅在一起。
        using var gate = LTools.Core.InputGate.Enter(LTools.Core.InputKind.Text);

        string text = TextArg(args, "text");
        if (text.Length == 0) throw new ActionException("发送文本的内容为空");

        RunTarget.Activate(TextArg(args, "target"), null, "发送文本");

        int delay = (int)Math.Clamp(Num(args, "focusDelayMs", 50), 0, 10_000);
        if (delay > 0 && !ctx.Wait(delay))
            throw new ActionAbortedException("已停止", userCancelled: true);

        string mode = TextArg(args, "mode").Trim().ToLowerInvariant();
        TextSender.Dispatch(text, mode switch
        {
            "type" => SendTextMode.type,
            "paste" => SendTextMode.paste,
            "auto" or "" => SendTextMode.auto,
            _ => throw new ActionException($"发送方式只能是 auto / type / paste（当前 {mode}）"),
        }, "发送文本");

        if (BoolArg(args, "appendEnter", false))
            InputHelper.Tap((ushort)Win32.VkReturn);
    }
}
