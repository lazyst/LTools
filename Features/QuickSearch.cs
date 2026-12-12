using System.Diagnostics;
using LTools.Core;

namespace LTools.Features;

/// <summary>
/// 智能搜索（对应原版 lib/QuickNote.ahk 的 QuickSearch）。
/// CapsLock+Q：读取当前选中文本 → 若为 URL 用浏览器打开；若为绝对路径用资源管理器打开；
/// 其余用 Bing 搜索。所有 IO 在后台工作线程执行（注入 Ctrl+C + 轮询剪贴板），
/// 钩子回调只 spawn 线程，绝不阻塞（防 &gt;300ms 摘钩子）。
/// </summary>
/// <remarks>
/// 取词走 <see cref="SelectionCapture"/>，与「读取选中文本」单元同一段实现：
/// 备份整份剪贴板、进注入闸、清空、模拟复制、读回、还原都在那一处。
/// 不在这里另存一份 <c>Clipboard.SetDataObject</c>：临时线程退出后延迟渲染失效，剪贴板会变空。
/// </remarks>
internal static class QuickSearch
{
    public static void Start() => RunOnWorker(DoSearch);

    private static void DoSearch()
    {
        var text = SelectionCapture.Capture(SelectionCapture.DefaultTimeoutMs).Text.Trim();
        if (text.Length == 0) return;

        // URL → 浏览器打开
        if (text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            RunShell(text);
            ShowTooltip("打开链接: " + text);
            return;
        }

        // 绝对路径 → 资源管理器打开
        if (text.Length >= 3 && text[1] == ':' && text[2] == '\\' &&
            (File.Exists(text) || Directory.Exists(text)))
        {
            RunExplorer(text);
            ShowTooltip("打开路径: " + text);
            return;
        }

        // 其余 → Bing 搜索（Uri.EscapeDataString 与 AHK _UriEncode 等价：保留 A-Za-z0-9-_.~，其余百分号编码）
        string url = "https://www.bing.com/search?q=" + Uri.EscapeDataString(text);
        RunShell(url);
        ShowTooltip("Bing 搜索: " + text);
    }

    private static void RunShell(string cmd)
    {
        try { Process.Start(new ProcessStartInfo(cmd) { UseShellExecute = true }); }
        catch (Exception ex) { CrashLog.Write("QuickSearchRun", ex); }
    }

    private static void RunExplorer(string path)
    {
        try { Process.Start("explorer.exe", "\"" + path + "\""); }
        catch (Exception ex) { CrashLog.Write("QuickSearchOpenPath", ex); }
    }

    private static void ShowTooltip(string msg) =>
        TrayService.Notify(msg);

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
