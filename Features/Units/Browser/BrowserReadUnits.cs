using System.Text.Json.Nodes;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Features.Browser;

namespace LTools.Features.Units.Browser;

/// <summary>读取网页元素的属性。</summary>
public sealed class BrowserGetAttributeUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "browser.getAttribute",
        Name = "读取网页属性",
        Category = "浏览器",
        Icon = "text",
        Description = "读取网页元素的属性（attribute）或 JS 属性（property）；输出第一个值和全部值",
        Inputs = new[]
        {
            BrowserInputs.Session(),
            BrowserInputs.Tab(),
            BrowserInputs.Locator(),
            new InputSpec("attribute", "属性名", ValueKind.text, InputEditor.text, Required: true,
                Description: "如 href / value / data-id；勾「JS 属性」时读 el[属性名]"),
            new InputSpec("property", "JS 属性", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(false),
                Description: "不勾 = getAttribute；勾上 = 直接读 DOM 属性（如 checked、selectedIndex）"),
            BrowserInputs.Timeout(5000),
            BrowserInputs.Interval(),
        },
        Outputs = new[]
        {
            new OutputSpec("value", "属性值", ValueKind.text, "attributeValue"),
            new OutputSpec("values", "全部值", ValueKind.list),
            new OutputSpec("count", "匹配数量", ValueKind.number),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        BrowserLocator locator = BrowserLocator.Parse(args.Text("locator"));
        string attribute = args.Text("attribute").Trim();
        if (attribute.Length == 0) throw ActionErrors.Precondition("属性名为空");

        int timeout = BrowserUnitHelpers.Timeout(args, AppState.Browser.DefaultTimeoutMs);
        int interval = Math.Clamp((int)Math.Round(args.Number("intervalMs")), 50, 5_000);

        var parameters = new JsonObject
        {
            ["locator"] = locator.ToString(),
            ["attribute"] = attribute,
            ["property"] = args.Bool("property"),
        };

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        JsonNode? result = BrowserUnitHelpers.CallWithWait(
            bridge, "element.getAttribute", parameters, timeout, interval, ctx, locator);

        ctx.SetOutput("value", Value.FromText(BrowserUnitHelpers.Text(result, "value")));
        ctx.SetOutput("values", BrowserUnitHelpers.JsonValue(result?["values"], Value.FromList()));
        ctx.SetOutput("count", Value.FromNumber(BrowserUnitHelpers.Number(result, "count")));
    }
}

/// <summary>读取网页输入框 / 复选框 / 元素的值。</summary>
public sealed class BrowserGetValueUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "browser.getValue",
        Name = "读取网页值",
        Category = "浏览器",
        Icon = "text",
        Description = "读取输入框的 value / 复选框的选中状态 / 普通元素的可见文本",
        Inputs = new[]
        {
            BrowserInputs.Session(),
            BrowserInputs.Tab(),
            BrowserInputs.Locator(),
            BrowserInputs.Timeout(5000),
            BrowserInputs.Interval(),
        },
        Outputs = new[]
        {
            new OutputSpec("value", "值", ValueKind.text, "pageValue"),
            new OutputSpec("count", "匹配数量", ValueKind.number),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        BrowserLocator locator = BrowserLocator.Parse(args.Text("locator"));
        int timeout = BrowserUnitHelpers.Timeout(args, AppState.Browser.DefaultTimeoutMs);
        int interval = Math.Clamp((int)Math.Round(args.Number("intervalMs")), 50, 5_000);

        var parameters = new JsonObject { ["locator"] = locator.ToString() };
        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        JsonNode? result = BrowserUnitHelpers.CallWithWait(
            bridge, "element.getValue", parameters, timeout, interval, ctx, locator);

        ctx.SetOutput("value", Value.FromText(BrowserUnitHelpers.Text(result, "value")));
        ctx.SetOutput("count", Value.FromNumber(BrowserUnitHelpers.Number(result, "count")));
    }
}

/// <summary>数一数网页元素匹配多少个。</summary>
public sealed class BrowserGetCountUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "browser.getCount",
        Name = "数网页元素",
        Category = "浏览器",
        Icon = "search",
        Description = "按选择器数网页元素匹配数量；找不到返回 0（不是失败）",
        Inputs = new[]
        {
            BrowserInputs.Session(),
            BrowserInputs.Tab(),
            BrowserInputs.Locator(),
            BrowserInputs.Timeout(5000),
        },
        Outputs = new[]
        {
            new OutputSpec("count", "数量", ValueKind.number, "elementCount"),
            new OutputSpec("found", "至少一个", ValueKind.@bool),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        BrowserLocator locator = BrowserLocator.Parse(args.Text("locator"));
        int timeout = BrowserUnitHelpers.Timeout(args, AppState.Browser.DefaultTimeoutMs);

        var parameters = new JsonObject { ["locator"] = locator.ToString() };
        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        JsonNode? result = BrowserUnitHelpers.Call(
            bridge, "element.getCount", parameters, timeout <= 0 ? 15_000 : timeout, ctx.Token);

        ctx.SetOutput("count", Value.FromNumber(BrowserUnitHelpers.Number(result, "count")));
        ctx.SetOutput("found", Value.FromBool(BrowserUnitHelpers.Bool(result, "found")));
    }
}

/// <summary>读取网页 HTML（整页或某个元素）。</summary>
public sealed class BrowserGetHtmlUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "browser.getHtml",
        Name = "读取网页 HTML",
        Category = "浏览器",
        Icon = "script",
        Description = "读取整页或指定元素的 innerHTML / outerHTML；超过上限会截断并标记",
        Inputs = new[]
        {
            BrowserInputs.Session(),
            BrowserInputs.Tab(),
            new InputSpec("locator", "网页元素", ValueKind.text,
                Pickers: PickerKind.variable | PickerKind.browserElement | PickerKind.clear,
                Description: "留空 = 整页 <html>；填了 = 这个元素",
                SpecialValues: SpecialValueList.Of(("整页 <html>", "", null))),
            new InputSpec("outer", "包含元素本身", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(false),
                Description: "不勾 = innerHTML；勾上 = outerHTML"),
            new InputSpec("maxChars", "最多字符", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(200000), Advanced: true,
                Description: "默认 20 万，最多 400 万；超出会截断"),
            BrowserInputs.Timeout(5000),
            BrowserInputs.Interval(),
        },
        Outputs = new[]
        {
            new OutputSpec("html", "HTML", ValueKind.text, "pageHtml"),
            new OutputSpec("length", "原始长度", ValueKind.number),
            new OutputSpec("truncated", "已截断", ValueKind.@bool),
            new OutputSpec("tag", "元素标签", ValueKind.text),
            new OutputSpec("count", "匹配数量", ValueKind.number),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string rawLocator = args.Text("locator").Trim();
        int timeout = BrowserUnitHelpers.Timeout(args, AppState.Browser.DefaultTimeoutMs);
        int interval = Math.Clamp((int)Math.Round(args.Number("intervalMs")), 50, 5_000);
        int maxChars = Math.Clamp((int)Math.Round(args.Number("maxChars")), 100, 4_000_000);

        var parameters = new JsonObject
        {
            ["outer"] = args.Bool("outer"),
            ["maxChars"] = maxChars,
        };

        BrowserLocator? locator = null;
        if (rawLocator.Length > 0)
        {
            locator = BrowserLocator.Parse(rawLocator);
            parameters["locator"] = locator.ToString();
        }

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        JsonNode? result = locator == null
            ? BrowserUnitHelpers.Call(bridge, "element.getHtml", parameters,
                timeout <= 0 ? 15_000 : timeout, ctx.Token)
            : BrowserUnitHelpers.CallWithWait(
                bridge, "element.getHtml", parameters, timeout, interval, ctx, locator);

        ctx.SetOutput("html", Value.FromText(BrowserUnitHelpers.Text(result, "html")));
        ctx.SetOutput("length", Value.FromNumber(BrowserUnitHelpers.Number(result, "length")));
        ctx.SetOutput("truncated", Value.FromBool(BrowserUnitHelpers.Bool(result, "truncated")));
        ctx.SetOutput("tag", Value.FromText(BrowserUnitHelpers.Text(result, "tag")));
        ctx.SetOutput("count", Value.FromNumber(BrowserUnitHelpers.Number(result, "count")));
    }
}
