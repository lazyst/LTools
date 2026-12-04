using System.Text.Json.Nodes;
using LTools.Core.Actions;
using LTools.Features.Browser;

namespace LTools.Features.Units.Browser;

/// <summary>等一个网络响应完成。</summary>
public sealed class BrowserWaitResponseUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "browser.waitResponse",
        Name = "等待网页响应",
        Category = "浏览器",
        Icon = "globe",
        Description = "等当前标签发出一个匹配地址 / 状态码的网络响应；超时按失败处理",
        Inputs = new[]
        {
            BrowserInputs.Session(),
            new InputSpec("urlContains", "地址包含", ValueKind.text, InputEditor.text,
                Description: "留空 = 任意地址；如 /api/orders"),
            new InputSpec("status", "状态码", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(0), Advanced: true,
                Description: "0 = 任意状态码"),
            BrowserInputs.Tab(),
            BrowserInputs.Timeout(15000, "等待超时毫秒"),
        },
        Outputs = new[]
        {
            new OutputSpec("url", "响应地址", ValueKind.text, "responseUrl"),
            new OutputSpec("status", "状态码", ValueKind.number, "responseStatus"),
            new OutputSpec("method", "方法", ValueKind.text),
            new OutputSpec("type", "资源类型", ValueKind.text),
            new OutputSpec("elapsedMs", "等了多久", ValueKind.number),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        int timeout = BrowserUnitHelpers.Timeout(args, 15000);
        var parameters = new JsonObject
        {
            ["urlContains"] = args.Text("urlContains").Trim(),
            ["status"] = Math.Max(0, (int)Math.Round(args.Number("status"))),
            ["timeoutMs"] = timeout <= 0 ? 15000 : timeout,
        };

        string tab = args.Text("tab").Trim();
        if (int.TryParse(tab, out int tabId)) parameters["tab"] = tabId;

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(args, timeout);
        try
        {
            JsonNode? result = BrowserUnitHelpers.Call(
                bridge, "network.wait", parameters,
                timeout <= 0 ? 15000 : timeout + 5_000, ctx.Token);

            JsonNode? response = result?["response"];
            ctx.SetOutput("url", Value.FromText(BrowserUnitHelpers.Text(response, "url")));
            ctx.SetOutput("status", Value.FromNumber(BrowserUnitHelpers.Number(response, "status")));
            ctx.SetOutput("method", Value.FromText(BrowserUnitHelpers.Text(response, "method")));
            ctx.SetOutput("type", Value.FromText(BrowserUnitHelpers.Text(response, "type")));
            ctx.SetOutput("elapsedMs", Value.FromNumber(BrowserUnitHelpers.Number(result, "elapsedMs")));
        }
        catch (ActionException ex) when (ex.Kind == ActionErrorKind.timeout)
        {
            throw ActionErrors.Timeout(
                $"等待响应超时（{timeout}ms）：{args.Text("urlContains")}" +
                (args.Number("status") > 0 ? " 状态 " + (int)args.Number("status") : ""));
        }
    }
}
