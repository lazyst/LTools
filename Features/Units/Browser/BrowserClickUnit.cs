using System.Diagnostics;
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
            BrowserInputs.Locator(),
            BrowserInputs.Index(),
            BrowserInputs.Timeout(5000),
            BrowserInputs.Interval(),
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

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(args, timeout);
        var parameters = new JsonObject { ["locator"] = locator.ToString() };
        var watch = Stopwatch.StartNew();

        while (true)
        {
            try
            {
                JsonNode? result = BrowserUnitHelpers.Call(
                    bridge, "element.click", parameters, 15_000, ctx.Token);

                ctx.SetOutput("found", Value.FromBool(true));
                ctx.SetOutput("count", Value.FromNumber(BrowserUnitHelpers.Number(result, "count")));
                ctx.SetOutput("tag", Value.FromText(BrowserUnitHelpers.Text(result, "tag")));
                ctx.SetOutput("text", Value.FromText(BrowserUnitHelpers.Text(result, "text")));
                JsonNode? rect = result?["rect"];
                ctx.SetOutput("x", Value.FromNumber(BrowserUnitHelpers.Number(rect, "x")));
                ctx.SetOutput("y", Value.FromNumber(BrowserUnitHelpers.Number(rect, "y")));
                return;
            }
            catch (ActionException ex) when (ex.Kind == ActionErrorKind.notFound)
            {
                if (timeout == 0) throw;

                if (timeout > 0 && watch.ElapsedMilliseconds >= timeout)
                    throw ActionErrors.Timeout($"在 {timeout}ms 内没有找到可点击的元素：{locator}");

                ctx.EnterIteration();
                if (!ctx.Wait(interval))
                    throw new ActionAbortedException("已停止", userCancelled: true);
            }
        }
    }
}
