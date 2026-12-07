using System.Text.Json.Nodes;
using LTools.Core.Actions;
using LTools.Features.Browser;

namespace LTools.Features.Units.Browser;

/// <summary>在浏览器新窗口里打开网址。</summary>
public sealed class BrowserNewWindowUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "browser.newWindow",
        Name = "新建浏览器窗口",
        Category = "浏览器",
        Icon = "window",
        Description = "开一个新浏览器窗口并打开网址；返回新窗口里的标签页",
        Inputs = new[]
        {
            BrowserInputs.Session(),
            new InputSpec("url", "网址", ValueKind.text, InputEditor.text, Required: true,
                Description: "完整地址，要带 http:// 或 https://；也可以打开 file://"),
            new InputSpec("waitLoad", "等加载完成", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(true)),
            BrowserInputs.Timeout(15000, "加载超时毫秒"),
        },
        Outputs = new[]
        {
            new OutputSpec("tab", "标签页", ValueKind.number, "tabId"),
            new OutputSpec("url", "网址", ValueKind.text, "pageUrl"),
            new OutputSpec("title", "标题", ValueKind.text, "pageTitle"),
            new OutputSpec("windowId", "窗口", ValueKind.number, "windowId"),
            new OutputSpec("session", "会话", ValueKind.text, "browserSession"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string url = args.Text("url").Trim();
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) ||
            uri.Scheme is not ("http" or "https" or "file" or "about"))
        {
            throw ActionErrors.Precondition($"网址要写成完整的 http(s)://、file: 或 about:（当前：{url}）");
        }

        int timeout = BrowserUnitHelpers.Timeout(args, 15000);
        var parameters = new JsonObject
        {
            ["url"] = url,
            ["waitLoad"] = args.Bool("waitLoad"),
            ["timeoutMs"] = timeout < 0 ? Timeouts.MaxMs : timeout <= 0 ? 15000 : timeout,
        };

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        JsonNode? result = BrowserUnitHelpers.Call(
            bridge, "tabs.newWindow", parameters, timeout < 0 ? Timeouts.MaxMs : timeout <= 0 ? 15000 : timeout, ctx.Token);

        BrowserUnitHelpers.SetTabOutputs(ctx, result);
        ctx.SetOutput("windowId", Value.FromNumber(BrowserUnitHelpers.Number(result, "windowId")));
        ctx.SetOutput("session", Value.FromText(bridge.SessionId));
    }
}

/// <summary>列出浏览器标签页。</summary>
public sealed class BrowserListTabsUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "browser.listTabs",
        Name = "列出浏览器标签页",
        Category = "浏览器",
        Icon = "globe",
        Description = "列出所有窗口里的标签页（id / 标题 / 地址 / 是否活动）",
        Inputs = new[]
        {
            BrowserInputs.Session(),
        },
        Outputs = new[]
        {
            new OutputSpec("tabs", "标签页列表", ValueKind.list, "tabs",
                Description: "每项含 id / windowId / active / url / title / status"),
            new OutputSpec("count", "数量", ValueKind.number, "tabCount"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, 5000);
        JsonNode? result = BrowserUnitHelpers.Call(
            bridge, "tabs.list", new JsonObject(), 15_000, ctx.Token);

        ctx.SetOutput("tabs", BrowserUnitHelpers.JsonValue(result?["tabs"], Value.FromList()));
        ctx.SetOutput("count", Value.FromNumber(BrowserUnitHelpers.Number(result, "count")));
    }
}

/// <summary>切换 / 激活浏览器标签页。</summary>
public sealed class BrowserActivateTabUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "browser.activateTab",
        Name = "切换浏览器标签页",
        Category = "浏览器",
        Icon = "globe",
        Description = "激活指定标签页并把它所在窗口带到前台；留空 = 当前活动标签",
        Inputs = new[]
        {
            BrowserInputs.Session(),
            BrowserInputs.Tab(),
            BrowserInputs.Timeout(5000),
        },
        Outputs = new[]
        {
            new OutputSpec("tab", "标签页", ValueKind.number, "tabId"),
            new OutputSpec("url", "网址", ValueKind.text, "pageUrl"),
            new OutputSpec("title", "标题", ValueKind.text, "pageTitle"),
            new OutputSpec("status", "加载状态", ValueKind.text),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        int timeout = BrowserUnitHelpers.Timeout(args, 5000);
        var parameters = BrowserUnitHelpers.TabParameters(args);
        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        JsonNode? result = BrowserUnitHelpers.Call(
            bridge, "tabs.activate", parameters, timeout <= 0 ? 15_000 : timeout, ctx.Token);

        BrowserUnitHelpers.SetTabOutputs(ctx, result);
    }
}

/// <summary>刷新浏览器标签页。</summary>
public sealed class BrowserReloadUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "browser.reload",
        Name = "刷新网页",
        Category = "浏览器",
        Icon = "refresh",
        Description = "刷新指定标签页；可跳过缓存并等加载完成",
        Inputs = new[]
        {
            BrowserInputs.Session(),
            BrowserInputs.Tab(),
            new InputSpec("bypassCache", "跳过缓存", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(false)),
            new InputSpec("waitLoad", "等加载完成", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(true)),
            BrowserInputs.Timeout(15000, "加载超时毫秒"),
        },
        Outputs = new[]
        {
            new OutputSpec("tab", "标签页", ValueKind.number, "tabId"),
            new OutputSpec("url", "网址", ValueKind.text, "pageUrl"),
            new OutputSpec("title", "标题", ValueKind.text, "pageTitle"),
            new OutputSpec("status", "加载状态", ValueKind.text),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        int timeout = BrowserUnitHelpers.Timeout(args, 15000);
        var parameters = BrowserUnitHelpers.TabParameters(args);
        parameters["bypassCache"] = args.Bool("bypassCache");
        parameters["waitLoad"] = args.Bool("waitLoad");
        parameters["timeoutMs"] = timeout < 0 ? Timeouts.MaxMs : timeout <= 0 ? 15000 : timeout;

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        JsonNode? result = BrowserUnitHelpers.Call(
            bridge, "page.reload", parameters, timeout < 0 ? Timeouts.MaxMs : timeout <= 0 ? 15000 : timeout, ctx.Token);

        BrowserUnitHelpers.SetTabOutputs(ctx, result);
    }
}

/// <summary>浏览器后退。</summary>
public sealed class BrowserBackUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "browser.back",
        Name = "网页后退",
        Category = "浏览器",
        Icon = "back",
        Description = "让指定标签页后退一页；可等加载完成",
        Inputs = new[]
        {
            BrowserInputs.Session(),
            BrowserInputs.Tab(),
            new InputSpec("waitLoad", "等加载完成", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(true)),
            BrowserInputs.Timeout(15000, "加载超时毫秒"),
        },
        Outputs = new[]
        {
            new OutputSpec("tab", "标签页", ValueKind.number, "tabId"),
            new OutputSpec("url", "网址", ValueKind.text, "pageUrl"),
            new OutputSpec("title", "标题", ValueKind.text, "pageTitle"),
            new OutputSpec("status", "加载状态", ValueKind.text),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        int timeout = BrowserUnitHelpers.Timeout(args, 15000);
        var parameters = BrowserUnitHelpers.TabParameters(args);
        parameters["waitLoad"] = args.Bool("waitLoad");
        parameters["timeoutMs"] = timeout < 0 ? Timeouts.MaxMs : timeout <= 0 ? 15000 : timeout;

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        JsonNode? result = BrowserUnitHelpers.Call(
            bridge, "page.back", parameters, timeout < 0 ? Timeouts.MaxMs : timeout <= 0 ? 15000 : timeout, ctx.Token);

        BrowserUnitHelpers.SetTabOutputs(ctx, result);
    }
}
