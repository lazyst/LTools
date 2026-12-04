using LTools.Core;
using LTools.Core.Actions;

namespace LTools.Features.Browser;

/// <summary>MCP 直连浏览器工具共用的开关检查（探索 / 只读工具不经过动作单元）。</summary>
internal static class BrowserAccess
{
    public static void RequireEnabled()
    {
        if (!AppState.Browser.Enabled)
        {
            throw ActionErrors.Precondition(
                "浏览器自动化没有开启：设置 → 浏览器自动化 → 勾选「允许动作控制浏览器」。");
        }
    }
}
