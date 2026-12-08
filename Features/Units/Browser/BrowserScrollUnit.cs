using System.Text.Json.Nodes;
using LTools.Core.Actions;
using LTools.Features.Browser;

namespace LTools.Features.Units.Browser;

/// <summary>滚动网页或把元素滚到可见位置。</summary>
public sealed class BrowserScrollUnit : IStepUnit
{
    private static readonly string[] Positions = { "top", "center", "bottom" };

    public UnitSpec Spec { get; } = new()
    {
        Key = "browser.scroll",
        Name = "滚动网页",
        Category = "浏览器",
        Icon = "mouse",
        Description = "把网页滚到顶部 / 底部，或把指定元素滚到可见位置",
        Inputs = new[]
        {
            BrowserInputs.Session(),
            BrowserInputs.Tab(),
            new InputSpec("locator", "网页元素", ValueKind.text,
                Pickers: PickerKind.variable | PickerKind.browserElement | PickerKind.clear,
                Description: "留空 = 滚动整个页面；填了 = 把这个元素滚进视口",
                SpecialValues: SpecialValueList.Of(("整个页面", "", null))),
            new InputSpec("to", "滚到", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("center"), Options: Positions,
                Labels: new Dictionary<string, string>
                {
                    ["top"] = "顶部",
                    ["center"] = "中间",
                    ["bottom"] = "底部",
                },
                Description: "元素用块对齐；页面只用顶部 / 底部"),
            BrowserInputs.Timeout(5000),
            BrowserInputs.Interval(),
        },
        Outputs = new[]
        {
            new OutputSpec("scrolled", "已滚动", ValueKind.@bool),
            new OutputSpec("x", "X", ValueKind.number, "scrollX"),
            new OutputSpec("y", "Y", ValueKind.number, "scrollY"),
            new OutputSpec("tag", "元素标签", ValueKind.text),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string rawLocator = args.Text("locator").Trim();
        string to = (args.Text("to").Trim().Length == 0 ? "center" : args.Text("to").Trim())
            .ToLowerInvariant();
        if (rawLocator.Length == 0 && to == "center") to = "top";
        if (to is not ("top" or "center" or "bottom"))
            throw ActionErrors.Precondition("滚到只支持 top / center / bottom");

        int timeout = BrowserUnitHelpers.Timeout(args, 5000);
        int interval = Math.Clamp((int)Math.Round(args.Number("intervalMs")), 50, 5_000);

        var parameters = new JsonObject { ["to"] = to };
        BrowserLocator? locator = null;
        if (rawLocator.Length > 0)
        {
            locator = BrowserLocator.Parse(rawLocator);
            parameters["locator"] = locator.ToString();
        }

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        JsonNode? result = locator == null
            ? BrowserUnitHelpers.Call(bridge, "element.scroll", parameters,
                timeout <= 0 ? 15_000 : timeout, ctx.Token)
            : BrowserUnitHelpers.CallWithWait(
                bridge, "element.scroll", parameters, timeout, interval, ctx, locator);

        ctx.SetOutput("scrolled", Value.FromBool(BrowserUnitHelpers.Bool(result, "scrolled")));
        ctx.SetOutput("x", Value.FromNumber(BrowserUnitHelpers.Number(result, "x")));
        ctx.SetOutput("y", Value.FromNumber(BrowserUnitHelpers.Number(result, "y")));
        ctx.SetOutput("tag", Value.FromText(BrowserUnitHelpers.Text(result, "tag")));
    }
}
