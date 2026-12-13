using System.Text.Json.Nodes;
using LTools.Core.Actions;
using LTools.Features.Browser;

namespace LTools.Features.Units.Browser;

/// <summary>在浏览器里打开网址。</summary>
public sealed class BrowserOpenUnit : IStepUnit
{
    private static readonly string[] OpenModes = { "auto", "foreground", "background" };

    private static readonly Dictionary<string, string> OpenModeLabels = new()
    {
        ["auto"] = "跟随设置",
        ["foreground"] = "前台（切过去）",
        ["background"] = "后台（不抢焦点）",
    };

    public UnitSpec Spec { get; } = new()
    {
        Key = "browser.open",
        Name = "打开网页",
        Category = "浏览器",
        Icon = "globe",
        Description = "用用户已登录的浏览器打开网址；返回标签页 id 与最终地址。浏览器没有窗口时开一个新窗口。"
                      + "可以设成后台打开：不切换你正在看的标签、不把窗口抬到前台",
        Inputs = new[]
        {
            BrowserInputs.Session(),
            new InputSpec("url", "网址", ValueKind.text, InputEditor.text, Required: true,
                Description: "完整地址，要带 http:// 或 https://；也可以打开 file://"),
            new InputSpec("newTab", "新标签页", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(true),
                Description: "勾上 = 新标签打开；不勾 = 当前标签跳转"),
            new InputSpec("active", "前台 / 后台", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("auto"), Options: OpenModes, Labels: OpenModeLabels,
                Description: "后台 = 不切换正在看的标签、不抬窗口；跟随设置 = 用设置里的「打开网页默认后台」"),
            new InputSpec("waitLoad", "等加载完成", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(true),
                Description: "等到标签页 status = complete 再继续"),
            BrowserInputs.Timeout(15000, "加载超时毫秒"),
        },
        Outputs = new[]
        {
            new OutputSpec("tab", "标签页", ValueKind.number, "tabId"),
            new OutputSpec("url", "网址", ValueKind.text, "pageUrl"),
            new OutputSpec("title", "标题", ValueKind.text, "pageTitle"),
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
        int requestTimeout = timeout < 0 ? Timeouts.MaxMs : timeout <= 0 ? 15000 : timeout;
        bool newTab = args.Bool("newTab");
        bool background = BrowserUnitHelpers.OpenInBackground(args.Text("active"));
        bool waitLoad = args.Bool("waitLoad");

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        if (background && !BrowserUnitHelpers.SupportsBackgroundOpen(bridge.Host.ExtensionVersion))
        {
            throw ActionErrors.Precondition(
                "后台打开需要浏览器扩展 1.6.2 或更新（扩展 " +
                (bridge.Host.ExtensionVersion.Length == 0 ? "版本未知" : bridge.Host.ExtensionVersion) +
                "）：设置 → 连接 → 浏览器连接 → 安装 / 修复扩展，再到扩展页点「重新加载」");
        }

        var parameters = new JsonObject
        {
            ["url"] = url,
            ["active"] = !background,
            ["waitLoad"] = waitLoad,
            ["timeoutMs"] = requestTimeout,
        };

        JsonNode? result = BrowserUnitHelpers.Call(bridge,
            newTab ? "tabs.create" : "page.navigate", parameters, requestTimeout, ctx.Token);

        JsonNode? tab = result?["tab"];
        ctx.SetOutput("tab", Value.FromNumber(BrowserUnitHelpers.Number(tab, "id")));
        ctx.SetOutput("url", Value.FromText(BrowserUnitHelpers.Text(tab, "url")));
        ctx.SetOutput("title", Value.FromText(BrowserUnitHelpers.Text(tab, "title")));
        ctx.SetOutput("session", Value.FromText(bridge.SessionId));
    }
}
