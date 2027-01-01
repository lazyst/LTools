using System;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Features.Units.Screen;
using static LTools.Features.Units.Input.InputArgs;

namespace LTools.Features.Units.Input;

/// <summary>文字点击（例外单元 <c>input.textClick</c>）：OCR 找字并点击命中位置。</summary>
public sealed class TextClickUnit : IStepUnit
{
    private static readonly string[] MatchModes = { "contains", "exact" };
    private static readonly string[] MouseActions = { "click", "doubleClick", "rightClick", "middleClick" };

    public UnitSpec Spec { get; } = new()
    {
        Key = "input.textClick",
        Name = "文字点击",
        Category = "键鼠与输入",
        Icon = "clickText",
        Description = "在区域里识别文字，点击命中的文字；找不到就是这一步失败",
        Kind = UnitKind.action,
        Inputs = new[]
        {
            new InputSpec("text", "文本", ValueKind.text, InputEditor.multiline, Required: true,
                Description: "文字点击要识别的文字"),
            new InputSpec("region", "区域", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("foreground"), Options: ScreenArgs.Regions,
                Description: "点击范围：前台窗口 / 整个屏幕 / 固定区域"),
            new InputSpec("rect", "固定区域", ValueKind.text, InputEditor.region,
                VisibleWhen: "region == 'rect'",
                Description: "region = rect 时的固定矩形"),
            new InputSpec("index", "点第几个", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(1),
                Description: "1 = 第一个（从上到下、从左到右）；同一目标出现多次时用它点第 N 个，超出命中数就是这一步失败"),
            new InputSpec("match", "匹配方式", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("contains"), Options: MatchModes,
                Description: "文字点击：包含 = 「保存」也命中「保存并关闭」；完全一致 = 只认完整的一个词"),
            new InputSpec("ocrEngine", "识别引擎", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText(OcrEngines.Default),
                Options: OcrEngines.Keys, Labels: OcrEngines.Labels,
                Description: "文字点击：跟随全局设置或固定一档 OCR 模型"),
            new InputSpec("untilFound", "直到找到", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(false),
                Description: "勾上就一直找，直到出现并点中才继续（按停止热键结束）；不勾按等待时间"),
            new InputSpec("timeoutMs", "超时 / 等待毫秒", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(0), VisibleWhen: "untilFound == false",
                Description: "点击 0 = 只找一次、-1 = 一直等到找到（最多 10 分钟）"),
            new InputSpec("intervalMs", "轮询间隔毫秒", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(300), Advanced: true,
                Description: "两次识别之间隔多久（50–5000）；文字点击默认 300"),
            new InputSpec("mouseAction", "点击方式", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("click"), Options: MouseActions,
                Description: "命中后使用哪种点击方式"),
        },
        Outputs = new[]
        {
            new OutputSpec("x", "X", ValueKind.number, "mouseX",
                Description: "文字命中的 X（屏幕坐标）"),
            new OutputSpec("y", "Y", ValueKind.number, "mouseY",
                Description: "文字命中的 Y（屏幕坐标）"),
            new OutputSpec("value", "完整结果", ValueKind.@object,
                Description: "整步结果（命中对象），一般不需要，除非要整体传给子动作或打印调试"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string needle = TextArg(args, "text").Trim();
        if (needle.Length == 0) throw new ActionException("文字点击还没有指定要点的文字");

        string ocr = TextArg(args, "ocrEngine").Trim();
        if (ocr.Length == 0) ocr = OcrEngines.Default;

        var result = TextClickAction.Run(new TextClickRequest
        {
            Name = "文字点击",
            Text = needle,
            Region = ScreenArgs.ParseRegion(TextArg(args, "region")),
            Rect = ScreenArgs.ParseRect(args),
            OcrEngine = ocr,
            TimeoutMs = Timeouts.FromArgs(args),
            IntervalMs = (int)Math.Clamp(PerOpDefault(args, "intervalMs", 300), 50, 5_000),
            MouseAction = ParseMouse(TextArg(args, "mouseAction")),
            Index = (int)Math.Max(1, Math.Round(Num(args, "index", 1))),
            Exact = string.Equals(TextArg(args, "match").Trim(), "exact", StringComparison.OrdinalIgnoreCase),
        }, ProbeContext.Of(ctx));

        ctx.SetOutput("x", Value.FromNumber(result.X ?? 0));
        ctx.SetOutput("y", Value.FromNumber(result.Y ?? 0));
        ctx.SetOutput("value", UnitValues.Point(result.X ?? 0, result.Y ?? 0));
    }
}
