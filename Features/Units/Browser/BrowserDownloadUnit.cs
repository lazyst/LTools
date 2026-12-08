using System.Text.Json.Nodes;
using LTools.Core;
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
            BrowserInputs.Tab(),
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
            // 扩展只等「下载开始」；完成状态由下面的 LTools 轮询查，避免在 service worker 里空转。
            ["timeoutMs"] = timeout <= 0 ? 600_000 : timeout,
        };

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        JsonNode? started = BrowserUnitHelpers.CallWithWait(
            bridge, "downloads.click", parameters, timeout, interval, ctx, locator,
            callTimeoutMs: Math.Max(timeout, 30_000), gate: InputKind.Mouse);

        int id = (int)BrowserUnitHelpers.Number(started, "id");
        if (id <= 0) throw ActionErrors.Precondition("没有拿到下载 id");

        var watch = System.Diagnostics.Stopwatch.StartNew();
        JsonNode? item = started;
        while (true)
        {
            string state = BrowserUnitHelpers.Text(item, "state");
            if (state == "complete") break;
            if (state == "interrupted")
            {
                string error = BrowserUnitHelpers.Text(item, "error");
                throw ActionErrors.Precondition("下载中断：" + (error.Length > 0 ? error : "未知原因"));
            }

            if (timeout > 0 && watch.ElapsedMilliseconds >= timeout)
                throw ActionErrors.Timeout($"等待下载完成超时（{timeout}ms）");

            ctx.EnterIteration();
            if (!ctx.Wait(interval))
                throw new ActionAbortedException("已停止", userCancelled: true);

            item = BrowserUnitHelpers.Call(bridge, "downloads.get",
                new JsonObject { ["id"] = id }, 15_000, ctx.Token);
        }

        ctx.SetOutput("path", Value.FromText(BrowserUnitHelpers.Text(item, "path")));
        ctx.SetOutput("bytes", Value.FromNumber(BrowserUnitHelpers.Number(item, "bytes")));
        ctx.SetOutput("id", Value.FromNumber(id));
        ctx.SetOutput("state", Value.FromText(BrowserUnitHelpers.Text(item, "state")));
        ctx.SetOutput("url", Value.FromText(BrowserUnitHelpers.Text(item, "url")));
    }
}
