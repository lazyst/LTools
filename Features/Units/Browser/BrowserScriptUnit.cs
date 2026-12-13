using System.Text.Json.Nodes;
using LTools.Core.Actions;
using LTools.Features.Browser;

namespace LTools.Features.Units.Browser;

/// <summary>在网页里执行 JavaScript。</summary>
public sealed class BrowserScriptUnit : IStepUnit
{
    private static readonly string[] Worlds = { "MAIN", "ISOLATED" };

    public UnitSpec Spec { get; } = new()
    {
        Key = "browser.script",
        Name = "执行网页脚本",
        Category = "浏览器",
        Icon = "script",
        Description = "在网页里执行一段 JavaScript，返回字符串 / 数字 / 布尔 / 对象 / 数组；受页面 CSP 限制",
        Inputs = new[]
        {
            BrowserInputs.Session(),
            BrowserInputs.Tab(),
            new InputSpec("code", "JavaScript", ValueKind.text, InputEditor.code, Required: true, Raw: true,
                Description: "最后一个表达式的结果会返回；可以用 Promise（等待解析）"),
            new InputSpec("world", "执行环境", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("MAIN"), Options: Worlds,
                Labels: new Dictionary<string, string>
                {
                    ["MAIN"] = "网页环境（MAIN）",
                    ["ISOLATED"] = "扩展环境（ISOLATED）",
                },
                Description: "MAIN = 能访问网页自己的 JS 变量，但受页面 CSP；ISOLATED = 扩展隔离环境"),
            new InputSpec("awaitPromise", "等待 Promise", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(true),
                Description: "脚本返回 Promise 时等它解析完再继续"),
            BrowserInputs.Follow(),
            BrowserInputs.Timeout(15000, "执行超时毫秒"),
        },
        Outputs = new[]
        {
            new OutputSpec("result", "结果", null, "scriptResult",
                Description: "脚本返回值（文本 / 数字 / 布尔 / 对象 / 数组）；对象 / 数组可直接 .成员 / [0] 取值"),
            new OutputSpec("json", "JSON", ValueKind.text,
                Description: "返回值的 JSON 文本；不可序列化时为空"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string code = args.Text("code");
        if (string.IsNullOrWhiteSpace(code))
            throw ActionErrors.Precondition("网页脚本为空");

        int timeout = BrowserUnitHelpers.Timeout(args, 15000);
        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);

        string world = args.Text("world").Trim().ToUpperInvariant();
        if (world.Length == 0) world = "MAIN";
        if (Array.IndexOf(Worlds, world) < 0)
            throw ActionErrors.Precondition("执行环境只支持 MAIN / ISOLATED");

        var parameters = new JsonObject
        {
            ["code"] = code,
            ["world"] = world,
            ["awaitPromise"] = args.Bool("awaitPromise"),
        };
        bool follow = args.Bool("follow");
        if (follow && !BrowserUnitHelpers.SupportsFollowNewTab(bridge.Host.ExtensionVersion))
        {
            throw ActionErrors.Precondition(
                "「跟随新标签页」需要浏览器扩展 1.6.3 或更新：设置 → 连接 → 浏览器连接 → 安装 / 修复扩展，再到扩展页点「重新加载」");
        }
        parameters["follow"] = follow;

        JsonNode? result = BrowserUnitHelpers.Call(
            bridge, "script.execute", parameters, timeout <= 0 ? 15000 : timeout, ctx.Token);

        ctx.SetOutput("result", BrowserUnitHelpers.JsonValue(result?["value"]));
        ctx.SetOutput("json", Value.FromText(BrowserUnitHelpers.Text(result, "json")));
    }
}
