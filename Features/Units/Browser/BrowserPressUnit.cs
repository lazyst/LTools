using System.Text.Json.Nodes;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Features.Browser;

namespace LTools.Features.Units.Browser;

/// <summary>向网页发送一次按键（合成键盘事件）。</summary>
public sealed class BrowserPressUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "browser.press",
        Name = "网页按键",
        Category = "浏览器",
        Icon = "keyboard",
        Description = "向网页发送一次按键（Enter / Tab / Escape / Ctrl+A 等）；可先定位元素，留空 = 当前焦点",
        Inputs = new[]
        {
            BrowserInputs.Session(),
            BrowserInputs.Tab(),
            new InputSpec("key", "按键", ValueKind.text, InputEditor.text, Required: true,
                Description: "Enter / Tab / Escape / Backspace / ArrowUp…；组合键写 Ctrl+A、Shift+Tab"),
            new InputSpec("locator", "先定位元素", ValueKind.text,
                Pickers: PickerKind.variable | PickerKind.browserElement | PickerKind.clear,
                Description: "留空 = 当前焦点 / 页面；填了会先等元素出现再聚焦",
                SpecialValues: SpecialValueList.Of(("当前焦点 / 页面", "", null))),
            BrowserInputs.Timeout(5000),
            BrowserInputs.Interval(),
            BrowserInputs.Follow(),
        },
        Outputs = new[]
        {
            new OutputSpec("key", "按键", ValueKind.text),
            new OutputSpec("tag", "焦点元素", ValueKind.text),
            new OutputSpec("defaultPrevented", "页面已拦截", ValueKind.@bool),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string key = args.Text("key").Trim();
        if (key.Length == 0) throw ActionErrors.Precondition("按键为空");

        string rawLocator = args.Text("locator").Trim();
        int timeout = BrowserUnitHelpers.Timeout(args, 5000);
        int interval = Math.Clamp((int)Math.Round(args.Number("intervalMs")), 50, 5_000);

        var parameters = new JsonObject { ["key"] = key };
        BrowserLocator? locator = null;
        if (rawLocator.Length > 0)
        {
            locator = BrowserLocator.Parse(rawLocator);
            parameters["locator"] = locator.ToString();
        }

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        bool follow = args.Bool("follow");
        if (follow && !BrowserUnitHelpers.SupportsFollowNewTab(bridge.Host.ExtensionVersion))
        {
            throw ActionErrors.Precondition(
                "「跟随新标签页」需要浏览器扩展 1.6.3 或更新：设置 → 连接 → 浏览器连接 → 安装 / 修复扩展，再到扩展页点「重新加载」");
        }
        parameters["follow"] = follow;
        JsonNode? result = locator == null
            ? BrowserUnitHelpers.CallGated(bridge, InputKind.Keyboard, "element.press", parameters,
                timeout <= 0 ? 15_000 : timeout, ctx.Token)
            : BrowserUnitHelpers.CallWithWait(
                bridge, "element.press", parameters, timeout, interval, ctx, locator,
                gate: InputKind.Keyboard);

        ctx.SetOutput("key", Value.FromText(BrowserUnitHelpers.Text(result, "key")));
        ctx.SetOutput("tag", Value.FromText(BrowserUnitHelpers.Text(result, "tag")));
        ctx.SetOutput("defaultPrevented",
            Value.FromBool(BrowserUnitHelpers.Bool(result, "defaultPrevented")));
    }
}
