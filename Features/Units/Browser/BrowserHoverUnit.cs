using System.Text.Json.Nodes;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Features.Browser;

namespace LTools.Features.Units.Browser;

/// <summary>把鼠标移到网页元素上（派发 mouseover / mouseenter / mousemove）。</summary>
public sealed class BrowserHoverUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "browser.hover",
        Name = "悬停网页元素",
        Category = "浏览器",
        Icon = "mouse",
        Description = "把鼠标移到网页元素上，触发前端框架的悬停菜单 / 提示",
        Inputs = new[]
        {
            BrowserInputs.Session(),
            BrowserInputs.Tab(),
            BrowserInputs.Locator(),
            BrowserInputs.Timeout(5000),
            BrowserInputs.Interval(),
        },
        Outputs = new[]
        {
            new OutputSpec("found", "已找到", ValueKind.@bool),
            new OutputSpec("count", "匹配数量", ValueKind.number),
            new OutputSpec("tag", "标签名", ValueKind.text),
            new OutputSpec("text", "元素文本", ValueKind.text),
            new OutputSpec("x", "X", ValueKind.number),
            new OutputSpec("y", "Y", ValueKind.number),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        BrowserLocator locator = BrowserLocator.Parse(args.Text("locator"));
        int timeout = BrowserUnitHelpers.Timeout(args, AppState.Browser.DefaultTimeoutMs);
        int interval = Math.Clamp((int)Math.Round(args.Number("intervalMs")), 50, 5_000);

        var parameters = new JsonObject { ["locator"] = locator.ToString() };
        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        JsonNode? result = BrowserUnitHelpers.CallWithWait(
            bridge, "element.hover", parameters, timeout, interval, ctx, locator,
            gate: InputKind.Mouse);

        JsonNode? rect = result?["rect"];
        ctx.SetOutput("found", Value.FromBool(true));
        ctx.SetOutput("count", Value.FromNumber(BrowserUnitHelpers.Number(result, "count")));
        ctx.SetOutput("tag", Value.FromText(BrowserUnitHelpers.Text(result, "tag")));
        ctx.SetOutput("text", Value.FromText(BrowserUnitHelpers.Text(result, "text")));
        ctx.SetOutput("x", Value.FromNumber(BrowserUnitHelpers.Number(rect, "x")));
        ctx.SetOutput("y", Value.FromNumber(BrowserUnitHelpers.Number(rect, "y")));
    }
}
