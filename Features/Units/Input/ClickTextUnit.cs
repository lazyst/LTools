using System;
using System.Globalization;
using LTools.Core.Actions;
using LTools.Native;

namespace LTools.Features.Units.Input;

/// <summary>文字点击：在区域里识别文字，找到就点它；找不到按失败处理。</summary>
public sealed class ClickTextUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "input.clickText",
        Name = "文字点击",
        Category = "键鼠与输入",
        Icon = "clickText",
        Description = "在区域里识别文字，点击命中的文字；找不到就是这一步失败",
        Inputs = new[]
        {
            new InputSpec("text", "要点的文字", ValueKind.text, Required: true),
            new InputSpec("region", "区域", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("foreground"), Options: LTools.Features.Units.Screen.ScreenArgs.Regions,
                OptionParams: OptionMap.Of(
                    ("foreground", []),
                    ("screen", []),
                    ("rect", ["rect"]))),
            new InputSpec("rect", "固定区域", ValueKind.text, InputEditor.region),
            new InputSpec("index", "点第几个", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(1),
                Description: "1 = 第一个（从上到下、从左到右）；同一段文字出现多次时用它点第 N 个，超出命中数就是这一步失败"),
            new InputSpec("match", "匹配方式", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("contains"), Options: new[] { "contains", "exact" },
                Description: "包含 = 「保存」也命中「保存并关闭」；完全一致 = 只认完整的一个词"),
            new InputSpec("ocrEngine", "识别引擎", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText(OcrEngines.Default),
                Options: OcrEngines.Keys, Labels: OcrEngines.Labels,
                Description: "跟随全局设置 = 用「设置 → 通用 → 截图 Pro · 文字识别」里选的模型档；也可以在这一步固定一档"),
            new InputSpec("untilFound", "直到找到", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(false),
                Description: "勾上就一直找，直到出现并点中才继续（按停止热键结束）；不勾按下面的等待时间"),
            new InputSpec("timeoutMs", "最多等待毫秒", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(0), VisibleWhen: "untilFound == false",
                Description: "最多等多久（毫秒）：0 = 只找一次；-1 = 一直等到找到（按停止热键结束）；最多 10 分钟",
                SpecialValues: SpecialValueList.Of(
                    ("只找一次", "0", null),
                    ("一直等", "-1", "按停止热键结束"))),
            new InputSpec("intervalMs", "轮询间隔毫秒", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(300), Advanced: true,
                Description: "两次识别之间隔多久（50–5000）；OCR 本身耗时远大于它"),
            new InputSpec("mouseAction", "点击方式", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("click"),
                Options: new[] { "click", "doubleClick", "rightClick", "middleClick" }),
        },
        Outputs = new[]
        {
            new OutputSpec("x", "X", ValueKind.number, "clickX", Description: "点击位置 X（屏幕坐标）"),
            new OutputSpec("y", "Y", ValueKind.number, "clickY", Description: "点击位置 Y（屏幕坐标）"),
            new OutputSpec("value", "完整结果", ValueKind.@object, Description: "整步结果（含以上各项），一般不需要，除非要整体传给子动作或打印调试"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string needle = args.Text("text").Trim();
        if (needle.Length == 0) throw new ActionException("文字点击还没有指定要点的文字");

        var result = TextClickAction.Run(new TextClickRequest
        {
            Name = "文字点击",
            Text = needle,
            Region = LTools.Features.Units.Screen.ScreenArgs.ParseRegion(args.Text("region")),
            Rect = LTools.Features.Units.Screen.ScreenArgs.ParseRect(args),
            OcrEngine = args.Text("ocrEngine").Trim(),
            TimeoutMs = Timeouts.FromArgs(args),
            IntervalMs = (int)Math.Clamp(args.Number("intervalMs"), 50, 5_000),
            MouseAction = ParseMouse(args.Text("mouseAction")),
            Index = (int)Math.Max(1, Math.Round(args.Number("index"))),
            Exact = string.Equals(args.Text("match").Trim(), "exact", StringComparison.OrdinalIgnoreCase),
        }, ProbeContext.Of(ctx));

        ctx.SetOutput("x", Value.FromNumber(result.X ?? 0));
        ctx.SetOutput("y", Value.FromNumber(result.Y ?? 0));
        ctx.SetOutput("value", UnitValues.Point(result.X ?? 0, result.Y ?? 0));
    }

    internal static MouseActionKind ParseMouse(string text) => (text ?? "").Trim().ToLowerInvariant() switch
    {
        "doubleClick" or "doubleclick" => MouseActionKind.doubleClick,
        "rightClick" or "rightclick" => MouseActionKind.rightClick,
        "middleClick" or "middleclick" => MouseActionKind.middleClick,
        _ => MouseActionKind.click,
    };
}

/// <summary>图片点击：在区域里找模板图，找到就点它；找不到就是这一步失败。</summary>
