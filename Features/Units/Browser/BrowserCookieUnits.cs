using System.Text.Json.Nodes;
using LTools.Core.Actions;
using LTools.Features.Browser;

namespace LTools.Features.Units.Browser;

/// <summary>读取当前页面的 Cookie。</summary>
public sealed class BrowserGetCookiesUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "browser.getCookies",
        Name = "读取网页 Cookie",
        Category = "浏览器",
        Icon = "globe",
        Description = "读取指定网址（默认当前标签）的 Cookie；值按原样输出，注意别写进日志",
        Inputs = new[]
        {
            BrowserInputs.Session(),
            new InputSpec("url", "网址", ValueKind.text, InputEditor.text,
                Description: "留空 = 最近打开的标签的网址（没有才用活动标签）",
                SpecialValues: SpecialValueList.Of(("最近打开的标签的网址", "", null))),
            BrowserInputs.Timeout(5000),
        },
        Outputs = new[]
        {
            new OutputSpec("cookies", "Cookie 列表", ValueKind.list, "cookies",
                Description: "每项含 name / value / domain / path / secure / httpOnly / sameSite / session / expirationDate"),
            new OutputSpec("count", "数量", ValueKind.number, "cookieCount"),
            new OutputSpec("url", "查询网址", ValueKind.text),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        int timeout = BrowserUnitHelpers.Timeout(args, 5000);
        var parameters = new JsonObject();
        string url = args.Text("url").Trim();
        if (url.Length > 0) parameters["url"] = url;

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        JsonNode? result = BrowserUnitHelpers.Call(
            bridge, "cookies.get", parameters, timeout <= 0 ? 15_000 : timeout, ctx.Token);

        ctx.SetOutput("cookies", BrowserUnitHelpers.JsonValue(result?["cookies"], Value.FromList()));
        ctx.SetOutput("count", Value.FromNumber(BrowserUnitHelpers.Number(result, "count")));
        ctx.SetOutput("url", Value.FromText(BrowserUnitHelpers.Text(result, "url")));
    }
}

/// <summary>写一个 Cookie。</summary>
public sealed class BrowserSetCookieUnit : IStepUnit
{
    private static readonly string[] SameSites = { "unspecified", "lax", "strict", "no_restriction" };

    public UnitSpec Spec { get; } = new()
    {
        Key = "browser.setCookie",
        Name = "写入网页 Cookie",
        Category = "浏览器",
        Icon = "save",
        Description = "设置一个 Cookie（URL 默认当前标签）；域名 / 路径 / SameSite 可留空",
        Inputs = new[]
        {
            BrowserInputs.Session(),
            new InputSpec("name", "名称", ValueKind.text, InputEditor.text, Required: true),
            new InputSpec("value", "值", ValueKind.text, InputEditor.text,
                Description: "可以拼变量；注意别把敏感值写进动作注释"),
            new InputSpec("url", "网址", ValueKind.text, InputEditor.text,
                Description: "留空 = 最近打开的标签；设置跨域 Cookie 时必须写",
                SpecialValues: SpecialValueList.Of(("最近打开的标签的网址", "", null))),
            new InputSpec("domain", "域", ValueKind.text, InputEditor.text, Advanced: true),
            new InputSpec("path", "路径", ValueKind.text, InputEditor.text, Advanced: true,
                Default: Value.FromText("/")),
            new InputSpec("sameSite", "SameSite", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("unspecified"), Options: SameSites,
                Labels: new Dictionary<string, string>
                {
                    ["unspecified"] = "不指定",
                    ["lax"] = "Lax",
                    ["strict"] = "Strict",
                    ["no_restriction"] = "None",
                }, Advanced: true),
            new InputSpec("secure", "Secure", ValueKind.@bool, InputEditor.boolean, Advanced: true),
            new InputSpec("httpOnly", "HttpOnly", ValueKind.@bool, InputEditor.boolean, Advanced: true),
            new InputSpec("expirationDays", "有效天数", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(0), Advanced: true,
                Description: "0 = 会话 Cookie",
                SpecialValues: SpecialValueList.Of(("会话 Cookie", "0", "浏览器关闭即失效"))),
            BrowserInputs.Timeout(5000),
        },
        Outputs = new[]
        {
            new OutputSpec("cookie", "Cookie", ValueKind.@object, "cookie"),
            new OutputSpec("name", "名称", ValueKind.text),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string name = args.Text("name").Trim();
        if (name.Length == 0) throw ActionErrors.Precondition("Cookie 名为空");

        int timeout = BrowserUnitHelpers.Timeout(args, 5000);
        var parameters = new JsonObject
        {
            ["name"] = name,
            ["value"] = args.Text("value"),
            ["path"] = args.Text("path"),
            ["sameSite"] = args.Text("sameSite"),
            ["secure"] = args.Bool("secure"),
            ["httpOnly"] = args.Bool("httpOnly"),
            ["expirationDays"] = args.Number("expirationDays"),
        };

        string url = args.Text("url").Trim();
        if (url.Length > 0) parameters["url"] = url;
        string domain = args.Text("domain").Trim();
        if (domain.Length > 0) parameters["domain"] = domain;

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        JsonNode? result = BrowserUnitHelpers.Call(
            bridge, "cookies.set", parameters, timeout <= 0 ? 15_000 : timeout, ctx.Token);

        ctx.SetOutput("cookie", BrowserUnitHelpers.JsonValue(result?["cookie"]));
        ctx.SetOutput("name", Value.FromText(BrowserUnitHelpers.Text(result?["cookie"], "name")));
    }
}

/// <summary>删除一个 Cookie。</summary>
public sealed class BrowserDeleteCookiesUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "browser.deleteCookies",
        Name = "删除网页 Cookie",
        Category = "浏览器",
        Icon = "delete",
        Description = "按名称删除指定网址（默认当前标签）的 Cookie",
        Inputs = new[]
        {
            BrowserInputs.Session(),
            new InputSpec("name", "名称", ValueKind.text, InputEditor.text, Required: true),
            new InputSpec("url", "网址", ValueKind.text, InputEditor.text,
                Description: "留空 = 最近打开的标签（没有才用活动标签）",
                SpecialValues: SpecialValueList.Of(("最近打开的标签", "", null))),
            BrowserInputs.Timeout(5000),
        },
        Outputs = new[]
        {
            new OutputSpec("removed", "已删除", ValueKind.@bool),
            new OutputSpec("name", "名称", ValueKind.text),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string name = args.Text("name").Trim();
        if (name.Length == 0) throw ActionErrors.Precondition("Cookie 名为空");

        int timeout = BrowserUnitHelpers.Timeout(args, 5000);
        var parameters = new JsonObject { ["name"] = name };
        string url = args.Text("url").Trim();
        if (url.Length > 0) parameters["url"] = url;

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        JsonNode? result = BrowserUnitHelpers.Call(
            bridge, "cookies.delete", parameters, timeout <= 0 ? 15_000 : timeout, ctx.Token);

        ctx.SetOutput("removed", Value.FromBool(BrowserUnitHelpers.Bool(result, "removed")));
        ctx.SetOutput("name", Value.FromText(BrowserUnitHelpers.Text(result, "name")));
    }
}
