using System.Diagnostics;
using System.Text.Json.Nodes;
using LTools.Core.Actions;
using LTools.Features.Browser;

namespace LTools.Features.Units.Browser;

/// <summary>等一个网络响应完成。</summary>
/// <remarks>
/// 轮询放在 LTools 侧（<c>network.list</c> + <c>ctx.Wait</c>）：扩展只保留最近 300 条响应，
/// 不在 service worker 里做最长 10 分钟的空转，停止热键也能立刻打断。
/// </remarks>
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
                Description: "留空 = 任意地址；如 /api/orders",
                SpecialValues: SpecialValueList.Of(("任意地址", "", null))),
            new InputSpec("status", "状态码", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(0), Advanced: true,
                Description: "0 = 任意状态码；100–599",
                SpecialValues: SpecialValueList.Of(("任意状态码", "0", null))),
            BrowserInputs.Tab(),
            BrowserInputs.Timeout(15000, "等待超时毫秒"),
            BrowserInputs.Interval(),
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
        int interval = Math.Clamp((int)Math.Round(args.Number("intervalMs")), 50, 5_000);
        string urlContains = args.Text("urlContains").Trim();
        int status = Math.Max(0, (int)Math.Round(args.Number("status")));
        if (status > 0 && (status < 100 || status > 599))
            throw ActionErrors.Precondition("状态码要在 100–599 之间（0 = 任意）");

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);

        string tabText = args.Text("tab").Trim();
        int tabId;
        if (tabText.Length > 0 && int.TryParse(tabText, out int parsed))
        {
            tabId = parsed;
        }
        else
        {
            if (tabText.Length > 0)
                throw ActionErrors.Precondition("标签页 id 必须是数字：" + tabText);
            JsonNode? info = BrowserUnitHelpers.Call(bridge, "tabs.info", new JsonObject(),
                15_000, ctx.Token);
            tabId = (int)BrowserUnitHelpers.Number(info?["tab"], "id");
            if (tabId <= 0) throw ActionErrors.Precondition("拿不到当前标签页");
        }

        var query = new JsonObject { ["tab"] = tabId };
        if (urlContains.Length > 0) query["urlContains"] = urlContains;

        JsonNode? baseline = BrowserUnitHelpers.Call(bridge, "network.list", query,
            15_000, ctx.Token);
        long startSeq = (long)BrowserUnitHelpers.Number(baseline, "seq");

        var watch = Stopwatch.StartNew();
        while (true)
        {
            JsonNode? snapshot = BrowserUnitHelpers.Call(bridge, "network.list", query,
                15_000, ctx.Token);
            JsonNode? hit = Find(snapshot?["items"] as JsonArray, startSeq, status);
            if (hit != null)
            {
                ctx.SetOutput("url", Value.FromText(BrowserUnitHelpers.Text(hit, "url")));
                ctx.SetOutput("status", Value.FromNumber(BrowserUnitHelpers.Number(hit, "status")));
                ctx.SetOutput("method", Value.FromText(BrowserUnitHelpers.Text(hit, "method")));
                ctx.SetOutput("type", Value.FromText(BrowserUnitHelpers.Text(hit, "type")));
                ctx.SetOutput("elapsedMs", Value.FromNumber(watch.ElapsedMilliseconds));
                return;
            }

            if (timeout > 0 && watch.ElapsedMilliseconds >= timeout) break;
            ctx.EnterIteration();
            if (!ctx.Wait(interval))
                throw new ActionAbortedException("已停止", userCancelled: true);
        }

        throw ActionErrors.Timeout(
            $"等待响应超时（{timeout}ms）：{urlContains}" +
            (status > 0 ? " 状态 " + status : ""));
    }

    private static JsonNode? Find(JsonArray? items, long startSeq, int status)
    {
        if (items == null) return null;
        foreach (JsonNode? item in items)
        {
            if (item == null) continue;
            if ((long)BrowserUnitHelpers.Number(item, "seq") <= startSeq) continue;
            int code = (int)BrowserUnitHelpers.Number(item, "status");
            if (status == 0 || code == status) return item;
        }
        return null;
    }
}
