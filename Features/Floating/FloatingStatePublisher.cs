using System;
using System.Collections.Generic;
using System.Linq;
using LTools.Core;
using LTools.Core.Link;

namespace LTools.Features.Floating;

/// <summary>
/// 把「哪些动作正在悬浮」推给宿主：面板磁贴右键菜单的「悬浮 / 取消悬浮」文字靠这份状态。
/// </summary>
/// <remarks>
/// <para>
/// 悬浮项在执行器里（悬浮窗、右键菜单、合并 / 拆分都在那边改）；宿主只有
/// <see cref="PanelHostBridge.IsFloating"/> 那一份镜像。悬浮项从浮动窗自己的菜单关闭时
/// 不走 <c>panel.op</c>，所以得由这里主动把变更推过去，否则宿主菜单会一直停在旧文字
/// （用户报过：取消分组悬浮后磁贴菜单仍显示「取消悬浮」）。
/// </para>
/// <para>
/// 和运行表推送一样是「尽量送到」：没连上宿主就丢掉，重连后宿主的新快照会补回来。
/// </para>
/// </remarks>
internal static class FloatingStatePublisher
{
    private static readonly object Gate = new();
    private static bool _started;

    /// <summary>挂上悬浮库事件（幂等）。启动时在 <see cref="LinkWorker.Start"/> 之后调用。</summary>
    public static void Start()
    {
        lock (Gate)
        {
            if (_started) return;
            _started = true;
            FloatingLibrary.Changed += Publish;
        }
    }

    /// <summary>当前正在悬浮的动作引用（去重、保持悬浮库顺序）；快照与推送共用这一份。</summary>
    internal static IReadOnlyList<string> BuildSnapshot() =>
        FloatingLibrary.Items
            .SelectMany(item => item.Members)
            .Select(member => member.ActionId)
            .Where(id => !string.IsNullOrEmpty(id))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

    private static void Publish()
    {
        try
        {
            var floating = BuildSnapshot().ToList();
            _ = LinkWorker.NotifyAsync(LinkMethods.EventFloatingChanged, new FloatingStateEvent(floating));
        }
        catch (Exception ex)
        {
            AppLog.Warn("Floating", "推送悬浮状态失败：" + ex.Message);
        }
    }
}
