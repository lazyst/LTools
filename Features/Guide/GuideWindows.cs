using LTools.Core;
using LTools.Core.Link;
using LTools.Views.Guide;

namespace LTools.Features.Guide;

/// <summary>
/// 操作指南窗口的唯一入口：宿主里直接开，提权进程经 <c>guide.open</c> 转过去，
/// 没连上才降级本地开一份（照 <c>CaptureWindows</c> 的写法）。
/// </summary>
internal static class GuideWindows
{
    public static void Open(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        if (AppRole.IsUiHost || !GuideWindowBridge.Show(id)) OpenLocal(id);
    }

    /// <summary>在本进程里真正开窗（宿主用；提权进程里只在「宿主没连上」时被调）。</summary>
    public static void OpenLocal(string id) => Ui.Run(() => GuideWindow.Show(id));
}
