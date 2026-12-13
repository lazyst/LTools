using System;
using System.Diagnostics;
using LTools.Core;

namespace LTools.Features;

/// <summary>
/// 快速搜索/打开最后一步：把网址交给浏览器、把路径交给资源管理器。
/// </summary>
/// <remarks>
/// 抽成接口只为可断言：自测用假启动器记录收到的地址与浏览器，**不真的开窗口**。
/// 真实现走 shell（系统默认浏览器 / explorer.exe），与加设置之前一致。
/// </remarks>
internal interface IQuickSearchLauncher
{
    /// <summary>打开网址；<paramref name="browserPath"/> 为空 = 系统默认浏览器。</summary>
    void OpenUrl(string url, string browserPath);

    /// <summary>用资源管理器打开文件或目录。</summary>
    void OpenPath(string path);
}

/// <summary>默认启动器：<c>UseShellExecute = true</c>；指定浏览器失败时回退系统默认。</summary>
internal sealed class ShellQuickSearchLauncher : IQuickSearchLauncher
{
    public void OpenUrl(string url, string browserPath)
    {
        string browser = (browserPath ?? "").Trim();
        if (browser.Length > 0)
        {
            try
            {
                Process.Start(new ProcessStartInfo(browser, "\"" + url + "\"") { UseShellExecute = true });
                return;
            }
            catch (Exception ex)
            {
                // 配置的浏览器可能被删 / 改名 / 拒绝参数：不让搜索因此失败，回退系统默认。
                CrashLog.Write("QuickSearchBrowser", ex);
            }
        }

        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { CrashLog.Write("QuickSearchRun", ex); }
    }

    public void OpenPath(string path)
    {
        try { Process.Start("explorer.exe", "\"" + path + "\""); }
        catch (Exception ex) { CrashLog.Write("QuickSearchOpenPath", ex); }
    }
}
