using System.Text.Json.Nodes;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Features.Browser;

namespace LTools.Features.Units.Browser;

/// <summary>勾选 / 取消网页复选框或单选按钮。</summary>
public sealed class BrowserCheckUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "browser.check",
        Name = "勾选网页控件",
        Category = "浏览器",
        Icon = "confirm",
        Description = "勾上 / 取消复选框、单选按钮；派发 input / change",
        Inputs = new[]
        {
            BrowserInputs.Session(),
            BrowserInputs.Tab(),
            BrowserInputs.Locator(),
            new InputSpec("checked", "勾上", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(true),
                Description: "不勾 = 取消选中"),
            BrowserInputs.Timeout(5000),
            BrowserInputs.Interval(),
        },
        Outputs = new[]
        {
            new OutputSpec("checked", "当前选中", ValueKind.@bool),
            new OutputSpec("tag", "标签名", ValueKind.text),
            new OutputSpec("text", "文字", ValueKind.text),
            new OutputSpec("count", "匹配数量", ValueKind.number),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        BrowserLocator locator = BrowserLocator.Parse(args.Text("locator"));
        int timeout = BrowserUnitHelpers.Timeout(args, AppState.Browser.DefaultTimeoutMs);
        int interval = Math.Clamp((int)Math.Round(args.Number("intervalMs")), 50, 5_000);

        var parameters = new JsonObject
        {
            ["locator"] = locator.ToString(),
            ["checked"] = args.Bool("checked"),
        };

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        JsonNode? result = BrowserUnitHelpers.CallWithWait(
            bridge, "element.check", parameters, timeout, interval, ctx, locator,
            gate: InputKind.Mouse);

        ctx.SetOutput("checked", Value.FromBool(BrowserUnitHelpers.Bool(result, "checked")));
        ctx.SetOutput("tag", Value.FromText(BrowserUnitHelpers.Text(result, "tag")));
        ctx.SetOutput("text", Value.FromText(BrowserUnitHelpers.Text(result, "text")));
        ctx.SetOutput("count", Value.FromNumber(BrowserUnitHelpers.Number(result, "count")));
    }
}
