using System.Text.Json.Nodes;
using LTools.Core;
using LTools.Core.Actions;

namespace LTools.Features.Browser;

/// <summary>
/// 只读浏览器探针（MCP <c>ltools_browser_inspect</c>）：按定位器找元素，返回页面地址 / 标题 /
/// 匹配数与前几个元素的标签、id、class、文本、属性和矩形。
/// </summary>
/// <remarks>
/// 不点击、不滚动、不等待：agent 在写 <c>browser.click</c> / <c>browser.type</c> 之前先用它确认
/// 定位器与页面状态，比真跑一遍再去 <c>ltools_run_output</c> 里猜便宜得多。
/// 走的是扩展 <c>element.probe</c>；错误照扩展的 <c>notfound</c> / <c>precondition</c> 原样抛出。
/// </remarks>
internal static class BrowserProbe
{
    public static JsonNode? Inspect(string? session, string? locator, int limit)
    {
        if (!AppState.Browser.Enabled)
        {
            throw ActionErrors.Precondition(
                "浏览器自动化没有开启：设置 → 浏览器自动化 → 勾选「允许动作控制浏览器」。");
        }

        string selector = (locator ?? "").Trim();
        if (selector.Length == 0) throw ActionErrors.Precondition("网页元素选择器为空");

        var parameters = new JsonObject
        {
            ["locator"] = selector,
            ["limit"] = Math.Clamp(limit, 1, 50),
        };

        BrowserBridge bridge = BrowserSessions.Require(
            string.IsNullOrWhiteSpace(session) ? null : session.Trim(), 5_000);
        return bridge.Call("element.probe", parameters, 15_000, CancellationToken.None);
    }
}
