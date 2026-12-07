using System.Text.Json.Nodes;
using LTools.Core.Actions;
using LTools.Features.Browser;

namespace LTools.Features.Units.Browser;

/// <summary>关闭浏览器标签页。</summary>
public sealed class BrowserCloseTabUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "browser.closeTab",
        Name = "关闭标签页",
        Category = "浏览器",
        Icon = "delete",
        Description = "关闭指定标签页；留空 = 最近打开 / 切换的标签（都没有才用活动标签）",
        Inputs = new[]
        {
            BrowserInputs.Session(),
            new InputSpec("tab", "标签页 id", ValueKind.text,
                Description: "browser.open 返回的 tab；留空 = 最近打开 / 切换的标签",
                SpecialValues: SpecialValueList.Of(("最近打开的标签", "", null))),
            BrowserInputs.Timeout(5000),
        },
        Outputs = new[]
        {
            new OutputSpec("closed", "已关闭", ValueKind.@bool),
            new OutputSpec("tab", "标签页", ValueKind.number),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        int timeout = BrowserUnitHelpers.Timeout(args, 5000);
        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);

        var parameters = new JsonObject();
        string tab = args.Text("tab").Trim();
        if (tab.Length > 0)
        {
            if (int.TryParse(tab, out int id)) parameters["tab"] = id;
            else parameters["tab"] = tab;
        }

        JsonNode? result = BrowserUnitHelpers.Call(
            bridge, "tabs.close", parameters, timeout <= 0 ? 5000 : timeout, ctx.Token);

        ctx.SetOutput("closed", Value.FromBool(BrowserUnitHelpers.Bool(result, "closed")));
        ctx.SetOutput("tab", Value.FromNumber(BrowserUnitHelpers.Number(result, "id")));
    }
}
