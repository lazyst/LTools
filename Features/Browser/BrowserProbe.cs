using System.Text.Json.Nodes;
using LTools.Core.Actions;
using LTools.Features.Units.Browser;

namespace LTools.Features.Browser;

/// <summary>
/// 只读浏览器工具（MCP <c>ltools_browser_inspect</c>）：不带定位器时给页面大纲（可交互元素 /
/// 标题 / 地标 / 高频 class），带定位器时验证匹配、看元素详情，带 <c>fields</c> 时批量取字段。
/// </summary>
/// <remarks>
/// 不点击、不滚动、不等待：agent 在写 <c>browser.*</c> 之前用它代替「建一个临时动作看页面」。
/// 走的是扩展 <c>element.probe</c>；错误照扩展的 <c>notfound</c> / <c>precondition</c> 原样抛出。
/// </remarks>
internal static class BrowserProbe
{
    /// <param name="locator">为空 = 页面大纲。</param>
    /// <param name="fields">字段映射（JSON 对象），只有带定位器时有效。</param>
    /// <param name="tab">目标标签页；为空 = 最近打开 / 切换的标签，都没有才用活动标签。</param>
    /// <param name="limit">0 = 自动：大纲 60 个、定位器 10 个。</param>
    public static JsonNode? Inspect(string? session, string? locator, JsonNode? fields, int? tab, int limit)
    {
        BrowserAccess.RequireEnabled();

        string selector = (locator ?? "").Trim();
        if (fields != null && selector.Length == 0)
            throw ActionErrors.Precondition("fields 需要同时给 locator（先说是哪一组元素）");

        int take = limit > 0
            ? Math.Clamp(limit, 1, 200)
            : (selector.Length == 0 ? 60 : 10);

        var parameters = new JsonObject { ["limit"] = take };
        if (selector.Length > 0) parameters["locator"] = selector;
        if (fields != null) parameters["fields"] = fields.DeepClone();
        if (tab is > 0) parameters["tab"] = tab.Value;

        BrowserBridge bridge = BrowserSessions.Require(
            string.IsNullOrWhiteSpace(session) ? null : session.Trim(), 5_000);
        // 探索工具不属于哪次运行：不沿用动作记下的「当前标签」。
        bridge.RunScope = "";
        BrowserUnitHelpers.RequireElementExtension(bridge.Host.ExtensionVersion, "只读探针");
        return bridge.Call("element.probe", parameters, 20_000, CancellationToken.None);
    }
}
