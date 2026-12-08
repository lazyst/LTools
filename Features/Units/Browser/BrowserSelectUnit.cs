using System.Text.Json.Nodes;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Features.Browser;

namespace LTools.Features.Units.Browser;

/// <summary>选择下拉框（&lt;select&gt;）的选项。</summary>
public sealed class BrowserSelectUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "browser.select",
        Name = "选择下拉选项",
        Category = "浏览器",
        Icon = "filter",
        Description = "按 value 或显示文字选择 <select> 的选项，派发 input / change",
        Inputs = new[]
        {
            BrowserInputs.Session(),
            BrowserInputs.Tab(),
            BrowserInputs.Locator(),
            new InputSpec("value", "选项", ValueKind.text, InputEditor.text, Required: true,
                Description: "先按 value 精确匹配，再按显示文字精确 / 包含匹配"),
            BrowserInputs.Timeout(5000),
            BrowserInputs.Interval(),
        },
        Outputs = new[]
        {
            new OutputSpec("value", "选中值", ValueKind.text),
            new OutputSpec("text", "选中文字", ValueKind.text),
            new OutputSpec("index", "序号", ValueKind.number),
            new OutputSpec("count", "匹配数量", ValueKind.number),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        BrowserLocator locator = BrowserLocator.Parse(args.Text("locator"));
        string value = args.Text("value");
        if (value.Trim().Length == 0) throw ActionErrors.Precondition("要选的值为空");

        int timeout = BrowserUnitHelpers.Timeout(args, AppState.Browser.DefaultTimeoutMs);
        int interval = Math.Clamp((int)Math.Round(args.Number("intervalMs")), 50, 5_000);

        var parameters = new JsonObject
        {
            ["locator"] = locator.ToString(),
            ["value"] = value,
        };

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        JsonNode? result = BrowserUnitHelpers.CallWithWait(
            bridge, "element.select", parameters, timeout, interval, ctx, locator,
            gate: InputKind.Mouse);

        ctx.SetOutput("value", Value.FromText(BrowserUnitHelpers.Text(result, "value")));
        ctx.SetOutput("text", Value.FromText(BrowserUnitHelpers.Text(result, "text")));
        ctx.SetOutput("index", Value.FromNumber(BrowserUnitHelpers.Number(result, "index")));
        ctx.SetOutput("count", Value.FromNumber(BrowserUnitHelpers.Number(result, "count")));
    }
}
