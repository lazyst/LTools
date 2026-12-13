using System.Text.Json.Nodes;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Features.Browser;

namespace LTools.Features.Units.Browser;

/// <summary>点击网页元素。</summary>
public sealed class BrowserClickUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "browser.click",
        Name = "点击网页元素",
        Category = "浏览器",
        Icon = "clickText",
        Description = "按选择器找到网页元素并点击；找不到 / 不可见 / 被禁用就是这一步失败",
        Inputs = new[]
        {
            BrowserInputs.Session(),
            BrowserInputs.Tab(),
            BrowserInputs.Locator(),
            BrowserInputs.Index(),
            BrowserInputs.Timeout(5000),
            BrowserInputs.Interval(),
            BrowserInputs.Follow(),
        },
        Outputs = new[]
        {
            new OutputSpec("found", "已找到", ValueKind.@bool),
            new OutputSpec("count", "匹配数量", ValueKind.number),
            new OutputSpec("x", "X", ValueKind.number, "clickX"),
            new OutputSpec("y", "Y", ValueKind.number, "clickY"),
            new OutputSpec("tag", "标签名", ValueKind.text),
            new OutputSpec("text", "元素文本", ValueKind.text),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        BrowserLocator locator = BrowserLocator.Parse(args.Text("locator"))
            .WithIndex((int)Math.Round(args.Number("index")));
        int timeout = BrowserUnitHelpers.Timeout(args, AppState.Browser.DefaultTimeoutMs);
        int interval = Math.Clamp((int)Math.Round(args.Number("intervalMs")), 50, 5_000);

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        bool follow = args.Bool("follow");
        if (follow && !BrowserUnitHelpers.SupportsFollowNewTab(bridge.Host.ExtensionVersion))
        {
            throw ActionErrors.Precondition(
                "「跟随新标签页」需要浏览器扩展 1.6.3 或更新：设置 → 连接 → 浏览器连接 → 安装 / 修复扩展，再到扩展页点「重新加载」");
        }

        var parameters = new JsonObject
        {
            ["locator"] = locator.ToString(),
            ["follow"] = follow,
        };

        JsonNode? result = BrowserUnitHelpers.CallWithWait(
            bridge, "element.click", parameters, timeout, interval, ctx, locator,
            gate: InputKind.Mouse);

        ctx.SetOutput("found", Value.FromBool(true));
        ctx.SetOutput("count", Value.FromNumber(BrowserUnitHelpers.Number(result, "count")));
        ctx.SetOutput("tag", Value.FromText(BrowserUnitHelpers.Text(result, "tag")));
        ctx.SetOutput("text", Value.FromText(BrowserUnitHelpers.Text(result, "text")));
        JsonNode? rect = result?["rect"];
        ctx.SetOutput("x", Value.FromNumber(BrowserUnitHelpers.Number(rect, "x")));
        ctx.SetOutput("y", Value.FromNumber(BrowserUnitHelpers.Number(rect, "y")));
    }
}
