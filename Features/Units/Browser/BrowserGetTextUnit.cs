using System.Text.Json.Nodes;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Features.Browser;

namespace LTools.Features.Units.Browser;

/// <summary>读取网页元素文本。</summary>
public sealed class BrowserGetTextUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "browser.getText",
        Name = "读取网页文本",
        Category = "浏览器",
        Icon = "globe",
        Description = "按选择器读取网页元素的可见文本；输出第一个值和全部值的列表",
        Inputs = new[]
        {
            BrowserInputs.Session(),
            BrowserInputs.Tab(),
            BrowserInputs.Locator(),
            BrowserInputs.Index(),
            BrowserInputs.Timeout(5000),
            BrowserInputs.Interval(),
        },
        Outputs = new[]
        {
            new OutputSpec("text", "文本", ValueKind.text, "pageText"),
            new OutputSpec("values", "全部文本", ValueKind.list),
            new OutputSpec("count", "匹配数量", ValueKind.number),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        BrowserLocator locator = BrowserLocator.Parse(args.Text("locator"))
            .WithIndex((int)Math.Round(args.Number("index")));
        int timeout = BrowserUnitHelpers.Timeout(args, AppState.Browser.DefaultTimeoutMs);
        int interval = Math.Clamp((int)Math.Round(args.Number("intervalMs")), 50, 5_000);

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        var parameters = new JsonObject { ["locator"] = locator.ToString() };

        JsonNode? result = BrowserUnitHelpers.CallWithWait(
            bridge, "element.getText", parameters, timeout, interval, ctx, locator);

        ctx.SetOutput("text", Value.FromText(BrowserUnitHelpers.Text(result, "text")));
        ctx.SetOutput("values", BrowserUnitHelpers.JsonValue(result?["values"], Value.FromList()));
        ctx.SetOutput("count", Value.FromNumber(BrowserUnitHelpers.Number(result, "count")));
    }
}
