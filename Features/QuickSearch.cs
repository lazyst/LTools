using System;
using LTools.Core;

namespace LTools.Features;

/// <summary>
/// 快速搜索/打开（原版 lib/QuickNote.ahk 的 QuickSearch）。
/// CapsLock+Q：读取当前选中文本 → 网址用浏览器打开、文件 / 目录用资源管理器打开、
/// 其余按设置里的搜索引擎搜索。所有 IO 在后台工作线程执行（注入 Ctrl+C + 轮询剪贴板），
/// 钩子回调只 spawn 线程，绝不阻塞（防 &gt;300ms 摘钩子）。
/// </summary>
/// <remarks>
/// <para>
/// 取词走 <see cref="SelectionCapture"/>，与「读取选中文本」单元同一段实现：
/// 备份整份剪贴板、进注入闸、清空、模拟复制、读回、还原都在那一处。
/// 不在这里另存一份 <c>Clipboard.SetDataObject</c>：临时线程退出后延迟渲染失效，剪贴板会变空。
/// </para>
/// <para>
/// 分派只做三件事：网址、存在的路径、其余搜索。地址怎么拼、用哪个浏览器全在
/// <see cref="QuickSearchRules"/> / <see cref="QuickSearchSettings"/> 里，启动器可注入，自测不开窗口。
/// </para>
/// </remarks>
internal static class QuickSearch
{
    public static void Start() => RunOnWorker(() =>
        DoSearch(AppState.QuickSearch, new ShellQuickSearchLauncher(), TrayService.Notify));

    private static void DoSearch(QuickSearchSettings settings, IQuickSearchLauncher launcher,
        Action<string> notify)
    {
        var text = SelectionCapture.Capture(SelectionCapture.DefaultTimeoutMs).Text.Trim();
        Dispatch(text, settings, launcher, notify);
    }

    /// <summary>
    /// 按选中文本分派三条分支。返回 false = 空选区，什么都没做。
    /// </summary>
    /// <remarks>
    /// 路径先去掉成对引号再判断（<c>"C:\a b\c.txt"</c> 也能打开），并认 UNC（<c>\\server\share\…</c>）；
    /// 只有文件 / 目录真的存在才走「打开路径」，否则按搜索词处理。
    /// </remarks>
    internal static bool Dispatch(string? selectedText, QuickSearchSettings settings,
        IQuickSearchLauncher launcher, Action<string>? notify = null)
    {
        string text = (selectedText ?? "").Trim();
        if (text.Length == 0) return false;

        // 网址 → 浏览器打开
        if (text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            launcher.OpenUrl(text, settings.BrowserForLaunch);
            notify?.Invoke("打开链接: " + text);
            return true;
        }

        // 绝对路径（盘符 / UNC，文件或目录）→ 资源管理器打开
        if (QuickSearchRules.TryGetOpenablePath(text, out string path))
        {
            launcher.OpenPath(path);
            notify?.Invoke("打开路径: " + path);
            return true;
        }

        // 其余 → 按设置里的搜索引擎搜索（自定义模板不合法时回退 Bing）
        launcher.OpenUrl(settings.BuildUrl(text), settings.BrowserForLaunch);
        notify?.Invoke(QuickSearchRules.SearchNotice(settings.Engine, settings.UrlTemplate, text));
        return true;
    }

    /// <summary>钩子回调里只起一个后台线程：取词的停顿与轮询都不许占用钩子线程。</summary>
    private static void RunOnWorker(ThreadStart action)
    {
        var t = new Thread(() =>
        {
            try { action(); }
            catch { /* 搜索失败静默降级 */ }
        }) { IsBackground = true };
        t.Start();
    }
}
