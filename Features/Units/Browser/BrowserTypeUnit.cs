using System.Text.Json.Nodes;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Features.Browser;

namespace LTools.Features.Units.Browser;

/// <summary>在网页输入框 / contenteditable 里填写文字。</summary>
public sealed class BrowserTypeUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "browser.type",
        Name = "填写网页输入框",
        Category = "浏览器",
        Icon = "keyboard",
        Description = "按选择器找到输入框并填写；默认先清空，派发 input / change 让前端框架收到",
        Inputs = new[]
        {
            BrowserInputs.Session(),
            BrowserInputs.Tab(),
            BrowserInputs.Locator(),
            new InputSpec("text", "要填的文字", ValueKind.text, InputEditor.text,
                Description: "可以拼变量；留空 + 勾「先清空」= 清空输入框"),
            new InputSpec("clearFirst", "先清空", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(true),
                Description: "不勾 = 在现有内容后面追加"),
            BrowserInputs.Timeout(5000),
            BrowserInputs.Interval(),
        },
        Outputs = new[]
        {
            new OutputSpec("value", "填完的值", ValueKind.text, "inputValue"),
            new OutputSpec("tag", "标签名", ValueKind.text),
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
            ["text"] = args.Text("text"),
            ["clearFirst"] = args.Bool("clearFirst"),
        };

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        JsonNode? result = BrowserUnitHelpers.CallWithWait(
            bridge, "element.type", parameters, timeout, interval, ctx, locator,
            gate: InputKind.Text);

        ctx.SetOutput("value", Value.FromText(BrowserUnitHelpers.Text(result, "value")));
        ctx.SetOutput("tag", Value.FromText(BrowserUnitHelpers.Text(result, "tag")));
        ctx.SetOutput("count", Value.FromNumber(BrowserUnitHelpers.Number(result, "count")));
    }
}
