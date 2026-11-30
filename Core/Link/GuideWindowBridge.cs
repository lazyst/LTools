using System;
using LTools.Core;

namespace LTools.Core.Link;

/// <summary>
/// 操作指南窗口的**执行器侧**：录完在提权进程里写盘，界面在普通权限宿主里。
/// </summary>
/// <remarks>
/// 「开窗」是瞬时动作、不需要答复，所以走事件（与 <c>capture.window</c> 同一套）；
/// 宿主没连上时返回 <c>false</c>，调用方就地开一份（降级）。
/// </remarks>
internal static class GuideWindowBridge
{
    /// <summary>让宿主打开这份指南；<c>false</c> = 没连上。</summary>
    public static bool Show(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || !LinkWorker.IsConnected) return false;

        try
        {
            _ = LinkWorker.NotifyAsync(LinkMethods.EventGuideOpen, new GuideOpenEvent(id));
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Warn("Guide", $"转交操作指南窗口失败（{id}）：{ex.Message}");
            return false;
        }
    }
}
