using System.Text.RegularExpressions;
using LTools.Core.Actions;
using LTools.Native;

namespace LTools.Features.Units.Text;

/// <summary>读取前台应用里选中的文本（模拟一次复制，读完还原用户的剪贴板；本产品自己的窗口同样适用）。</summary>
public sealed class SelectionUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "text.selection",
        Name = "读取选中文本",
        Category = "键鼠与输入",
        Icon = "selection",
        Description = "读取前台应用里当前选中的文本；没有选中时返回空文本",
        Kind = UnitKind.pure,
        Inputs = new[]
        {
            new InputSpec("timeoutMs", "超时毫秒", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(SelectionCapture.DefaultTimeoutMs), Advanced: true,
                Description: "整段预算（注入 + 停顿 + 轮询）；夹到 0–5000 毫秒"),
        },
        Outputs = new[]
        {
            new OutputSpec("text", "文本", ValueKind.text, "selection", Description: "选中的文本；没选中时为空"),
            new OutputSpec("found", "有内容", ValueKind.@bool, Description: "是否取到选中文本"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        int timeout = (int)Math.Clamp(args.Number("timeoutMs"), 0, 5_000);
        string text = SelectionCapture.Capture(timeout).Text;
        ctx.SetOutput("text", Value.FromText(text));
        ctx.SetOutput("found", Value.FromBool(text.Length > 0));
    }
}

/// <summary>发送文本：自动（Unicode 注入）/ 键入 / 粘贴。</summary>
public sealed class SendTextUnit : IStepUnit
{
    private static readonly string[] Modes = { "auto", "type", "paste" };

    public UnitSpec Spec { get; } = new()
    {
        Key = "text.send",
        Name = "发送文本",
        Category = "键鼠与输入",
        Icon = "keyboard",
        Description = "把文本发送到当前焦点窗口；自动模式单行用注入、多行用粘贴，都不受输入法影响",
        Inputs = new[]
        {
            new InputSpec("text", "文本", ValueKind.text, InputEditor.multiline, Required: true),
            new InputSpec("mode", "方式", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("auto"), Options: Modes,
                Description: "自动：单行注入、含换行走粘贴；逐字输入：模拟真实按键（受输入法影响）；粘贴：总是走剪贴板"),
            new InputSpec("appendEnter", "末尾回车", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(false)),
            new InputSpec("focusDelayMs", "焦点延时毫秒", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(50), Advanced: true),
            new InputSpec("target", "目标窗口", ValueKind.text, InputEditor.text,
                Pickers: PickerKind.variable | PickerKind.window | PickerKind.clear,
                Description: "可选：窗口标题（包含匹配）。填了就先把它切到前台再发文本；留空 = 当前前台",
                SpecialValues: SpecialValueList.Of(("当前前台窗口", "", null))),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        // 一次「发送文本」整体占住注入闸（含剪贴板粘贴 + 等焦点），并发时不会把两段文本搅在一起。
        using var gate = LTools.Core.InputGate.Enter(LTools.Core.InputKind.Text);

        string text = args.Text("text");
        if (text.Length == 0) throw new ActionException("发送文本的内容为空");

        // 可选「目标窗口」：先切到前台再发（留空 = 当前前台）。
        RunTarget.Activate(args.Text("target"), null, "发送文本");

        int delay = (int)Math.Clamp(args.Number("focusDelayMs"), 0, 10_000);
        if (delay > 0 && !ctx.Wait(delay))
            throw new ActionAbortedException("已停止", userCancelled: true);

        string mode = args.Text("mode").Trim().ToLowerInvariant();
        TextSender.Dispatch(text, mode switch
        {
            "type" => SendTextMode.type,
            "paste" => SendTextMode.paste,
            "auto" or "" => SendTextMode.auto,
            _ => throw new ActionException($"发送方式只能是 auto / type / paste（当前 {mode}）"),
        }, "发送文本");

        if (args.Bool("appendEnter"))
            InputHelper.Tap((ushort)Win32.VkReturn);
    }
}
