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
            new OutputSpec("lastReason", "最后原因", ValueKind.text,
                Description: "没等到时最后一次没达成的原因（如不可见 / 被遮挡 / 没有找到元素）"),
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
        string lastReason = "";
        var watch = Stopwatch.StartNew();

        while (true)
        {
            string iterationReason = "";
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
                        bool visible = BrowserUnitHelpers.Bool(found, "visible");
                        done = condition == "exists"
                            ? exists
                            : exists && visible;
                        if (!done)
                        {
                            if (!exists)
                                iterationReason = $"没有找到元素：{locator}（共 0 个匹配）";
                            else if (condition == "visible" && !visible)
                                iterationReason = BrowserUnitHelpers.Text(found, "reason") is { Length: > 0 } r
                                    ? r
                                    : $"匹配 {count} 个元素，但没有一个可见";
                            else if (condition == "visible")
                                iterationReason = $"匹配 {count} 个元素，选中的元素不可见";
                        }
                        break;
                    }

                    case "hidden":
                    {
                        JsonNode? found = BrowserUnitHelpers.Call(
                            bridge, "element.find", parameters, 15_000, ctx.Token);
                        count = (int)BrowserUnitHelpers.Number(found, "count");
                        bool exists = BrowserUnitHelpers.Bool(found, "found");
                        bool visible = BrowserUnitHelpers.Bool(found, "visible");
                        done = !exists || !visible;
                        if (!done)
                            iterationReason = $"匹配 {count} 个元素，元素仍然可见";
                        break;
                    }

                    case "text":
                    {
                        JsonNode? found = BrowserUnitHelpers.Call(
                            bridge, "element.getText", parameters, 15_000, ctx.Token);
                        count = (int)BrowserUnitHelpers.Number(found, "count");
                        text = BrowserUnitHelpers.Text(found, "text");
                        done = text.Contains(wanted, StringComparison.Ordinal);
                        if (!done)
                            iterationReason = $"文本不包含「{wanted}」（当前文本：{text}；匹配 {count} 个元素）";
                        break;
                    }

                    case "url":
                    {
                        JsonNode? info = BrowserUnitHelpers.Call(
                            bridge, "page.info", parameters, 15_000, ctx.Token);
                        url = BrowserUnitHelpers.Text(info?["tab"], "url");
                        done = url.Contains(wanted, StringComparison.OrdinalIgnoreCase);
                        if (!done)
                            iterationReason = $"地址不包含「{wanted}」（当前地址：{url}）";
                        break;
                    }

                    case "count":
                    {
                        JsonNode? found = BrowserUnitHelpers.Call(
                            bridge, "element.getCount", parameters, 15_000, ctx.Token);
                        count = (int)BrowserUnitHelpers.Number(found, "count");
                        done = count == countWanted;
                        if (!done)
                            iterationReason = $"当前匹配 {count} 个元素，要等 {countWanted} 个";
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
                if (!done) iterationReason = ex.Message;
            }

            if (done)
            {
                lastReason = "";
                break;
            }
            if (iterationReason.Length > 0) lastReason = iterationReason;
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
        ctx.SetOutput("lastReason", Value.FromText(done ? "" : lastReason));
    }
}
