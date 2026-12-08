using System.Diagnostics;
using System.Text.Json.Nodes;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Features.Browser;

namespace LTools.Features.Units.Browser;

/// <summary>等网页达到某个状态（元素出现 / 可见 / 文本 / 地址 / 数量）。</summary>
public sealed class BrowserWaitUnit : IStepUnit
{
    private static readonly string[] Conditions =
    {
        "exists", "visible", "hidden", "text", "url", "count",
    };

    public UnitSpec Spec { get; } = new()
    {
        Key = "browser.wait",
        Name = "等待网页状态",
        Category = "浏览器",
        Icon = "clock",
        Description = "等元素出现 / 可见 / 隐藏、文本或地址包含、元素数量等于；超时不报错，输出 done = false",
        Inputs = new[]
        {
            BrowserInputs.Session(),
            BrowserInputs.Tab(),
            new InputSpec("condition", "等什么", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("exists"), Options: Conditions,
                Labels: new Dictionary<string, string>
                {
                    ["exists"] = "元素出现",
                    ["visible"] = "元素可见",
                    ["hidden"] = "元素消失 / 不可见",
                    ["text"] = "文本包含",
                    ["url"] = "地址包含",
                    ["count"] = "元素数量等于",
                },
                OptionParams: OptionMap.Of(
                    ("exists", ["locator"]),
                    ("visible", ["locator"]),
                    ("hidden", ["locator"]),
                    ("text", ["locator", "value"]),
                    ("url", ["value"]),
                    ("count", ["locator", "value"])),
                Description: "等待类超时只把 done 置 false，不中断动作；要用失败请配「失败时停止」"),
            new InputSpec("locator", "网页元素", ValueKind.text,
                Pickers: PickerKind.variable | PickerKind.browserElement | PickerKind.clear,
                Description: "exists / visible / hidden / text / count 需要"),
            new InputSpec("value", "比较值", ValueKind.text, InputEditor.text,
                Description: "text / url 是包含的文本；count 是数量"),
            BrowserInputs.Timeout(5000),
            BrowserInputs.Interval(),
        },
        Outputs = new[]
        {
            new OutputSpec("done", "已达成", ValueKind.@bool, "waitDone"),
            new OutputSpec("count", "匹配数量", ValueKind.number),
            new OutputSpec("text", "元素文本", ValueKind.text),
            new OutputSpec("url", "当前地址", ValueKind.text),
            new OutputSpec("elapsedMs", "等了多久", ValueKind.number),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string condition = args.Text("condition").Trim().ToLowerInvariant();
        if (condition.Length == 0) condition = "exists";
        if (Array.IndexOf(Conditions, condition) < 0)
            throw ActionErrors.Precondition("未知等待条件：" + condition);

        string rawLocator = args.Text("locator").Trim();
        bool needsLocator = condition is not "url";
        if (needsLocator && rawLocator.Length == 0)
            throw ActionErrors.Precondition("这个等待条件需要网页元素选择器");

        BrowserLocator? locator = needsLocator ? BrowserLocator.Parse(rawLocator) : null;
        string wanted = args.Text("value");

        int countWanted = 0;
        if (condition == "count" &&
            (!int.TryParse(wanted.Trim(), out countWanted) || countWanted < 0))
        {
            throw ActionErrors.Precondition("元素数量要填一个非负整数");
        }

        if (condition is "text" or "url" && wanted.Length == 0)
            throw ActionErrors.Precondition("这个等待条件需要比较值");

        int timeout = BrowserUnitHelpers.Timeout(args, AppState.Browser.DefaultTimeoutMs);
        int interval = Math.Clamp((int)Math.Round(args.Number("intervalMs")), 50, 5_000);

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        var parameters = new JsonObject();
        if (locator != null) parameters["locator"] = locator.ToString();

        bool done = false;
        int count = 0;
        string text = "";
        string url = "";
        var watch = Stopwatch.StartNew();

        while (true)
        {
            try
            {
                switch (condition)
                {
                    case "exists":
                    case "visible":
                    {
                        JsonNode? found = BrowserUnitHelpers.Call(
                            bridge, "element.find", parameters, 15_000, ctx.Token);
                        count = (int)BrowserUnitHelpers.Number(found, "count");
                        bool exists = BrowserUnitHelpers.Bool(found, "found");
                        done = condition == "exists"
                            ? exists
                            : exists && BrowserUnitHelpers.Bool(found, "visible");
                        break;
                    }

                    case "hidden":
                    {
                        JsonNode? found = BrowserUnitHelpers.Call(
                            bridge, "element.find", parameters, 15_000, ctx.Token);
                        count = (int)BrowserUnitHelpers.Number(found, "count");
                        done = !BrowserUnitHelpers.Bool(found, "found") ||
                               !BrowserUnitHelpers.Bool(found, "visible");
                        break;
                    }

                    case "text":
                    {
                        JsonNode? found = BrowserUnitHelpers.Call(
                            bridge, "element.getText", parameters, 15_000, ctx.Token);
                        count = (int)BrowserUnitHelpers.Number(found, "count");
                        text = BrowserUnitHelpers.Text(found, "text");
                        done = text.Contains(wanted, StringComparison.Ordinal);
                        break;
                    }

                    case "url":
                    {
                        JsonNode? info = BrowserUnitHelpers.Call(
                            bridge, "page.info", parameters, 15_000, ctx.Token);
                        url = BrowserUnitHelpers.Text(info?["tab"], "url");
                        done = url.Contains(wanted, StringComparison.OrdinalIgnoreCase);
                        break;
                    }

                    case "count":
                    {
                        JsonNode? found = BrowserUnitHelpers.Call(
                            bridge, "element.getCount", parameters, 15_000, ctx.Token);
                        count = (int)BrowserUnitHelpers.Number(found, "count");
                        done = count == countWanted;
                        break;
                    }
                }
            }
            catch (ActionException ex)
                when (ex.Kind is ActionErrorKind.notFound or ActionErrorKind.timeout)
            {
                // 元素还没出现 / 单次探测超时：都按「还没达成」继续等，
                // 整体期限到了才由下面的 done=false 收尾。
                done = condition == "hidden" && ex.Kind == ActionErrorKind.notFound;
            }

            if (done) break;
            if (timeout == 0) break;
            if (timeout > 0 && watch.ElapsedMilliseconds >= timeout) break;

            ctx.EnterIteration();
            if (!ctx.Wait(interval))
                throw new ActionAbortedException("已停止", userCancelled: true);
        }

        ctx.SetOutput("done", Value.FromBool(done));
        ctx.SetOutput("count", Value.FromNumber(count));
        ctx.SetOutput("text", Value.FromText(text));
        ctx.SetOutput("url", Value.FromText(url));
        ctx.SetOutput("elapsedMs", Value.FromNumber(watch.ElapsedMilliseconds));
    }
}
