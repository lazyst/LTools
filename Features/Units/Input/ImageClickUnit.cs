using System;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Features.Units.Screen;
using static LTools.Features.Units.Input.InputArgs;

namespace LTools.Features.Units.Input;

/// <summary>点击图片（例外单元 <c>input.clickImage</c>）：找模板图并点击命中位置。</summary>
public sealed class ImageClickUnit : IStepUnit
{
    private static readonly string[] MouseActions = { "click", "doubleClick", "rightClick", "middleClick" };

    public UnitSpec Spec { get; } = new()
    {
        Key = "input.clickImage",
        Name = "点击图片",
        Category = "键鼠与输入",
        Icon = "imageClick",
        Description = "在区域里找模板图并点击命中位置；找不到就是这一步失败",
        Kind = UnitKind.action,
        Inputs = new[]
        {
            new InputSpec("image", "模板图", ValueKind.text, InputEditor.image, Required: true,
                Description: "点击图片的模板图；按素材根解析相对路径"),
            new InputSpec("region", "区域", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("foreground"), Options: ScreenArgs.Regions,
                Description: "点击范围：前台窗口 / 整个屏幕 / 固定区域"),
            new InputSpec("rect", "固定区域", ValueKind.text, InputEditor.region,
                VisibleWhen: "region == 'rect'",
                Description: "region = rect 时的固定矩形"),
            new InputSpec("index", "点第几个", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(1),
                Description: "1 = 第一个（从上到下、从左到右）；同一目标出现多次时用它点第 N 个，超出命中数就是这一步失败"),
            new InputSpec("minScore", "最低相似度", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(0.85), Advanced: true,
                Description: "点击图片：模板匹配最低相似度（0.30–0.99）"),
            new InputSpec("untilFound", "直到找到", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(false),
                Description: "勾上就一直找，直到出现并点中才继续（按停止热键结束）；不勾按等待时间"),
            new InputSpec("timeoutMs", "超时 / 等待毫秒", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(0), VisibleWhen: "untilFound == false",
                Description: "点击 0 = 只找一次、-1 = 一直等到找到（最多 10 分钟）"),
            new InputSpec("intervalMs", "轮询间隔毫秒", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(300), Advanced: true,
                Description: "两次匹配之间隔多久（50–5000）；点击图片默认 200"),
            new InputSpec("mouseAction", "点击方式", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("click"), Options: MouseActions,
                Description: "命中后使用哪种点击方式"),
        },
        Outputs = new[]
        {
            new OutputSpec("x", "X", ValueKind.number, "mouseX",
                Description: "图片命中的 X（屏幕坐标）"),
            new OutputSpec("y", "Y", ValueKind.number, "mouseY",
                Description: "图片命中的 Y（屏幕坐标）"),
            new OutputSpec("score", "相似度", ValueKind.number, "clickScore",
                Description: "点击图片的模板匹配相似度（0–1）"),
            new OutputSpec("value", "完整结果", ValueKind.@object,
                Description: "整步结果（命中对象），一般不需要，除非要整体传给子动作或打印调试"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        var result = ImageClickAction.Run(new ImageClickRequest
        {
            Name = "点击图片",
            Image = TextArg(args, "image"),
            Region = ScreenArgs.ParseRegion(TextArg(args, "region")),
            Rect = ScreenArgs.ParseRect(args),
            MinScore = Math.Clamp(Num(args, "minScore", 0.85), 0.30, 0.99),
            TimeoutMs = Timeouts.FromArgs(args),
            IntervalMs = (int)Math.Clamp(PerOpDefault(args, "intervalMs", 200), 50, 5_000),
            MouseAction = ParseMouse(TextArg(args, "mouseAction")),
            Index = (int)Math.Max(1, Math.Round(Num(args, "index", 1))),
        }, ProbeContext.Of(ctx));

        ctx.SetOutput("x", Value.FromNumber(result.X ?? 0));
        ctx.SetOutput("y", Value.FromNumber(result.Y ?? 0));
        ctx.SetOutput("score", Value.FromNumber(result.Score ?? 0));
        ctx.SetOutput("value", UnitValues.Match(result.X ?? 0, result.Y ?? 0, result.Score ?? 0));
    }
}
