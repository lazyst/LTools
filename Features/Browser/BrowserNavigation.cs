using System.Text.Json.Nodes;
using LTools.Core;
using LTools.Core.Actions;

namespace LTools.Features.Browser;

/// <summary>
/// MCP 直连浏览器导航（<c>ltools_browser_open</c> / <c>ltools_browser_tabs</c>）：
/// 让 agent 在探索阶段直接打开 / 切换 / 关闭标签页，不必为了看一眼页面建一个临时动作。
/// </summary>
/// <remarks>
/// 只做导航与标签页，不做点击 / 输入；真正的自动化步骤仍写进草稿。所有调用都受
/// <see cref="AppState.Browser"/> 开关与扩展侧站点白名单管，错误照扩展的 code 返回。
/// </remarks>
internal static class BrowserNavigation
{
    private const int DefaultTimeoutMs = 15_000;

    public static JsonNode? Open(string? session, string? url, bool newTab, bool waitLoad, int timeoutMs)
    {
        BrowserAccess.RequireEnabled();

        string target = (url ?? "").Trim();
        if (!Uri.TryCreate(target, UriKind.Absolute, out Uri? uri) ||
            uri.Scheme is not ("http" or "https" or "file" or "about"))
        {
            throw ActionErrors.Precondition(
                $"网址要写成完整的 http(s)://、file: 或 about:（当前：{target}）");
        }

        int timeout = NormalizeTimeout(timeoutMs);
        BrowserBridge bridge = BrowserSessions.Require(Session(session), Math.Max(3_000, timeout));
        // 直连 / MCP 调用不属于哪次运行：不沿用动作记下的「当前标签」。
        bridge.RunScope = "";
        var parameters = new JsonObject
        {
            ["url"] = target,
            ["active"] = !AppState.Browser.OpenInBackground,
            ["waitLoad"] = waitLoad,
            ["timeoutMs"] = timeout,
        };

        JsonNode? result = bridge.Call(
            newTab ? "tabs.create" : "page.navigate", parameters, timeout, CancellationToken.None);

        var payload = new JsonObject { ["session"] = bridge.SessionId };
        if (result?["tab"] is JsonNode tab) payload["tab"] = tab.DeepClone();
        return payload;
    }

    /// <param name="action"><c>list</c> / <c>activate</c> / <c>close</c>。</param>
    /// <param name="tab">标签页 id；为空 = 最近打开 / 切换的标签，都没有才用活动标签。</param>
    public static JsonNode? Tabs(string? session, string? action, int? tab, int timeoutMs)
    {
        BrowserAccess.RequireEnabled();

        string method = (action ?? "list").Trim().ToLowerInvariant() switch
        {
            "list" => "tabs.list",
            "activate" => "tabs.activate",
            "close" => "tabs.close",
            _ => throw ActionErrors.Precondition("tabs 的 action 只能是 list / activate / close"),
        };

        int timeout = NormalizeTimeout(timeoutMs);
        BrowserBridge bridge = BrowserSessions.Require(Session(session), Math.Max(3_000, timeout));
        // 直连 / MCP 调用不属于哪次运行：不沿用动作记下的「当前标签」。
        bridge.RunScope = "";
        var parameters = new JsonObject();
        if (tab is > 0) parameters["tab"] = tab.Value;

        JsonNode? result = bridge.Call(method, parameters, timeout, CancellationToken.None);
        if (result is JsonObject payload)
        {
            payload["session"] = bridge.SessionId;
            return payload;
        }

        return new JsonObject
        {
            ["session"] = bridge.SessionId,
            ["result"] = result?.DeepClone(),
        };
    }

    private static string? Session(string? session) =>
        string.IsNullOrWhiteSpace(session) ? null : session.Trim();

    private static int NormalizeTimeout(int timeoutMs) =>
        timeoutMs <= 0 ? DefaultTimeoutMs : Math.Clamp(timeoutMs, 1_000, 600_000);
}
