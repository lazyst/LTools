using System;
using System.Windows;
using LTools.Core.Link;

namespace LTools.Views;

/// <summary>
/// 「▾ 来源 → 拾取网页元素…」：在浏览器里点一个元素，把定位器填进当前参数。
/// </summary>
/// <remarks>
/// 浏览器会话在执行器（<c>LTools.exe</c>），编辑器在宿主：<see cref="BrowserPickBridge"/> 走链路，
/// 这里只负责开等待窗口、回填和匹配数提示。写入走 <see cref="SetLiteral"/>，与手输 / 变量回填同一条路。
/// </remarks>
public partial class ValueField
{
    private string _browserPickNote = "";
    private bool _browserPickWarn;

    private void PickBrowserElement()
    {
        BrowserPickResultDto? picked = BrowserPickProgressWindow.Pick(Window.GetWindow(this));
        if (picked == null || string.IsNullOrWhiteSpace(picked.Locator)) return;

        SetLiteral(picked.Locator);

        _browserPickWarn = picked.Matches > 1;
        _browserPickNote = picked.Matches > 1
            ? $"匹配 {picked.Matches} 个，可能不唯一；可在页面里用滚轮收窄到具体元素"
            : "匹配 1 个";
        UpdateStatus();
    }

    /// <summary>用户又改了文本：上一条拾取提示不再成立。</summary>
    private void ClearBrowserPickNote()
    {
        if (_browserPickNote.Length == 0) return;
        _browserPickNote = "";
        _browserPickWarn = false;
    }
}
