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
