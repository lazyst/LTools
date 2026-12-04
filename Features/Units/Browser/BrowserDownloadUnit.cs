using System.Text.Json.Nodes;
using LTools.Core.Actions;
using LTools.Features.Browser;

namespace LTools.Features.Units.Browser;

/// <summary>点击网页元素并等下载完成。</summary>
public sealed class BrowserDownloadUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "browser.download",
        Name = "下载网页文件",
        Category = "浏览器",
        Icon = "download",
        Description = "点击会触发下载的链接 / 按钮，等浏览器落盘；输出文件路径与字节数",
        Inputs = new[]
        {
            BrowserInputs.Session(),
            BrowserInputs.Locator(),
            BrowserInputs.Index(),
            BrowserInputs.Timeout(30000, "下载超时毫秒"),
            BrowserInputs.Interval(),
        },
        Outputs = new[]
        {
            new OutputSpec("path", "文件路径", ValueKind.text, "downloadPath"),
            new OutputSpec("bytes", "字节数", ValueKind.number, "downloadBytes"),
            new OutputSpec("id", "下载 id", ValueKind.number),
            new OutputSpec("state", "状态", ValueKind.text),
            new OutputSpec("url", "来源地址", ValueKind.text),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        BrowserLocator locator = BrowserLocator.Parse(args.Text("locator"))
            .WithIndex((int)Math.Round(args.Number("index")));
        int timeout = BrowserUnitHelpers.Timeout(args, 30000);
        int interval = Math.Clamp((int)Math.Round(args.Number("intervalMs")), 50, 5_000);

        var parameters = new JsonObject
        {
            ["locator"] = locator.ToString(),
            ["timeoutMs"] = timeout <= 0 ? 30000 : timeout,
        };

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(args, timeout);
        JsonNode? result = BrowserUnitHelpers.CallWithWait(
            bridge, "downloads.click", parameters, timeout, interval, ctx, locator,
            callTimeoutMs: Math.Max(timeout, 30_000));

        ctx.SetOutput("path", Value.FromText(BrowserUnitHelpers.Text(result, "path")));
        ctx.SetOutput("bytes", Value.FromNumber(BrowserUnitHelpers.Number(result, "bytes")));
        ctx.SetOutput("id", Value.FromNumber(BrowserUnitHelpers.Number(result, "id")));
        ctx.SetOutput("state", Value.FromText(BrowserUnitHelpers.Text(result, "state")));
        ctx.SetOutput("url", Value.FromText(BrowserUnitHelpers.Text(result, "url")));
    }
}
