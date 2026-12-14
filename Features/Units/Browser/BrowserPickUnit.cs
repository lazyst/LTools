using System.Text.Json.Nodes;
using LTools.Core.Actions;
using LTools.Features.Browser;

namespace LTools.Features.Units.Browser;

/// <summary>在网页里点选一个元素，生成稳定定位器。</summary>
public sealed class BrowserPickUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "browser.pick",
        Name = "拾取网页元素",
        Category = "浏览器",
        Icon = "search",
        Description = "在网页上悬停高亮、点击选中一个元素，返回生成的定位器；Esc 取消",
        RequiresHuman = true,
        Inputs = new[]
        {
            BrowserInputs.Session(),
            BrowserInputs.Tab(),
            BrowserInputs.Timeout(60000, "拾取超时毫秒"),
        },
        Outputs = new[]
        {
            new OutputSpec("locator", "定位器", ValueKind.text, "pickedLocator",
                Description: "直接填进其他网页步骤的「网页元素」"),
            new OutputSpec("css", "CSS 选择器", ValueKind.text),
            new OutputSpec("matches", "匹配数量", ValueKind.number),
            new OutputSpec("tag", "标签名", ValueKind.text),
            new OutputSpec("text", "文本", ValueKind.text),
            new OutputSpec("id", "id", ValueKind.text),
            new OutputSpec("className", "class", ValueKind.text),
            new OutputSpec("candidates", "其他候选", ValueKind.list,
                Description: "可选的多套候选定位器（每项含 kind / locator / matches）"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        int timeout = BrowserUnitHelpers.Timeout(args, 60000);
        // -1 = 一直等：页面里的拾取器不设超时；停止热键会通过 cancel 帧让它立刻收尾。
        var parameters = new JsonObject { ["timeoutMs"] = timeout < 0 ? 0 : timeout };

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        JsonNode? result = BrowserUnitHelpers.Call(
            bridge, "element.pick", parameters, timeout < 0 ? 600_000 : timeout, ctx.Token);

        ctx.SetOutput("locator", Value.FromText(BrowserUnitHelpers.Text(result, "locator")));
        ctx.SetOutput("css", Value.FromText(BrowserUnitHelpers.Text(result, "css")));
        ctx.SetOutput("matches", Value.FromNumber(BrowserUnitHelpers.Number(result, "matches")));
        ctx.SetOutput("tag", Value.FromText(BrowserUnitHelpers.Text(result, "tag")));
        ctx.SetOutput("text", Value.FromText(BrowserUnitHelpers.Text(result, "text")));
        ctx.SetOutput("id", Value.FromText(BrowserUnitHelpers.Text(result, "id")));
        ctx.SetOutput("className", Value.FromText(BrowserUnitHelpers.Text(result, "className")));
        ctx.SetOutput("candidates", BrowserUnitHelpers.JsonValue(result?["candidates"], Value.FromList()));
    }
}
