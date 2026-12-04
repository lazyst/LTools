using System.Text.Json.Nodes;
using LTools.Core.Actions;
using LTools.Features.Browser;

namespace LTools.Features.Units.Browser;

/// <summary>把焦点放到网页元素上。</summary>
public sealed class BrowserFocusUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "browser.focus",
        Name = "聚焦网页元素",
        Category = "浏览器",
        Icon = "clickText",
        Description = "把焦点放到输入框 / 按钮上，便于后续按键",
        Inputs = new[]
        {
            BrowserInputs.Session(),
            BrowserInputs.Locator(),
            BrowserInputs.Timeout(5000),
            BrowserInputs.Interval(),
        },
        Outputs = new[]
        {
            new OutputSpec("focused", "已聚焦", ValueKind.@bool),
            new OutputSpec("tag", "标签名", ValueKind.text),
            new OutputSpec("count", "匹配数量", ValueKind.number),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        BrowserLocator locator = BrowserLocator.Parse(args.Text("locator"));
        int timeout = BrowserUnitHelpers.Timeout(args, 5000);
        int interval = Math.Clamp((int)Math.Round(args.Number("intervalMs")), 50, 5_000);

        var parameters = new JsonObject { ["locator"] = locator.ToString() };
        BrowserBridge bridge = BrowserUnitHelpers.Bridge(args, timeout);
        JsonNode? result = BrowserUnitHelpers.CallWithWait(
            bridge, "element.focus", parameters, timeout, interval, ctx, locator);

        ctx.SetOutput("focused", Value.FromBool(BrowserUnitHelpers.Bool(result, "focused")));
        ctx.SetOutput("tag", Value.FromText(BrowserUnitHelpers.Text(result, "tag")));
        ctx.SetOutput("count", Value.FromNumber(BrowserUnitHelpers.Number(result, "count")));
    }
}
