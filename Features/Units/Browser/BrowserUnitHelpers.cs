using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Features.Browser;

namespace LTools.Features.Units.Browser;

/// <summary>浏览器动作单元共用的小工具：超时、会话、错误翻译、JSON → Value。</summary>
internal static class BrowserUnitHelpers
{
    /// <summary>
    /// <c>timeoutMs</c>：0 = 用设置里的默认值；-1 = 一直等；正数 = 毫秒。
    /// </summary>
    public static int Timeout(StepArgs args, int fallback)
    {
        double raw = args.Has("timeoutMs") ? args.Number("timeoutMs") : 0;
        if (raw < 0) return -1;
        if (raw == 0) return Math.Clamp(fallback, 100, Timeouts.MaxMs);
        return (int)Math.Clamp(Math.Round(raw), 1, Timeouts.MaxMs);
    }

    public static BrowserBridge Bridge(StepArgs args, int timeoutMs)
    {
        if (!AppState.Browser.Enabled)
        {
            throw ActionErrors.Precondition(
                "浏览器自动化没有开启：设置 → 浏览器自动化 → 勾选「允许动作控制浏览器」。");
        }

        string session = args.Text("session").Trim();
        try
        {
            return BrowserSessions.Require(session, Math.Max(3_000, timeoutMs > 0 ? timeoutMs : 5_000));
        }
        catch (BrowserException ex)
        {
            throw Translate(ex);
        }
    }

    public static JsonNode? Call(BrowserBridge bridge, string method, JsonObject parameters,
        int timeoutMs, CancellationToken token)
    {
        try
        {
            return bridge.Call(method, parameters, timeoutMs, token);
        }
        catch (BrowserException ex)
        {
            throw Translate(ex);
        }
    }

    public static ActionException Translate(BrowserException ex) => ex.Code switch
    {
        "notfound" => ActionErrors.NotFound(ex.Message, ex),
        "timeout" => ActionErrors.Timeout(ex.Message, ex),
        _ => ActionErrors.Precondition(ex.Message, ex),
    };

    /// <summary>
    /// 反复调用一个命中类命令，直到成功或超时；超时抛 <see cref="ActionErrors.Timeout"/>。
    /// </summary>
    /// <remarks>
    /// <c>timeoutMs</c>：<c>0</c> 只试一次，<c>-1</c> 一直等（按停止热键结束），正数 = 毫秒。
    /// 轮询走 <c>ctx.Wait</c>，停止热键能打断。
    /// </remarks>
    public static JsonNode? CallWithWait(BrowserBridge bridge, string method, JsonObject parameters,
        int timeoutMs, int intervalMs, StepContext ctx, BrowserLocator locator,
        int callTimeoutMs = 15_000)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                return Call(bridge, method, parameters, callTimeoutMs, ctx.Token);
            }
            catch (ActionException ex) when (ex.Kind == ActionErrorKind.notFound)
            {
                if (timeoutMs == 0) throw;
                if (timeoutMs > 0 && watch.ElapsedMilliseconds >= timeoutMs)
                    throw ActionErrors.Timeout($"在 {timeoutMs}ms 内没有找到网页元素：{locator}");

                ctx.EnterIteration();
                if (!ctx.Wait(Math.Clamp(intervalMs, 50, 5_000)))
                    throw new ActionAbortedException("已停止", userCancelled: true);
            }
        }
    }

    /// <summary>标签页类命令的参数：<c>tab</c> 留空 = 当前活动标签。</summary>
    public static JsonObject TabParameters(StepArgs args)
    {
        var parameters = new JsonObject();
        string tab = args.Text("tab").Trim();
        if (tab.Length == 0) return parameters;

        if (int.TryParse(tab, out int id)) parameters["tab"] = id;
        else parameters["tab"] = tab;
        return parameters;
    }

    public static void SetTabOutputs(StepContext ctx, JsonNode? result)
    {
        JsonNode? tab = result?["tab"];
        ctx.SetOutput("tab", Value.FromNumber(Number(tab, "id")));
        ctx.SetOutput("url", Value.FromText(Text(tab, "url")));
        ctx.SetOutput("title", Value.FromText(Text(tab, "title")));
        ctx.SetOutput("status", Value.FromText(Text(tab, "status")));
    }

    public static Value JsonValue(JsonNode? node, Value? fallback = null)
    {
        if (node == null) return fallback ?? Value.Empty;

        try
        {
            using JsonDocument doc = JsonDocument.Parse(node.ToJsonString());
            return ValueJsonConverter.FromElement(doc.RootElement.Clone());
        }
        catch
        {
            return Value.FromText(node.ToString());
        }
    }

    public static Value Rect(JsonNode? node) =>
        Value.FromObject(new Dictionary<string, Value>
        {
            ["x"] = Value.FromNumber(BrowserBridge.Number(node, "x")),
            ["y"] = Value.FromNumber(BrowserBridge.Number(node, "y")),
            ["width"] = Value.FromNumber(BrowserBridge.Number(node, "width")),
            ["height"] = Value.FromNumber(BrowserBridge.Number(node, "height")),
        });

    public static string Text(JsonNode? node, string key) => BrowserBridge.Text(node, key);

    public static double Number(JsonNode? node, string key) => BrowserBridge.Number(node, key);

    public static bool Bool(JsonNode? node, string key) =>
        node?[key]?.GetValue<bool>() ?? false;
}
