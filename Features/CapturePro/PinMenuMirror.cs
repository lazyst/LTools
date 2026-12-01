using LTools.Features;

namespace LTools.Features.CapturePro;

/// <summary>
/// 执行器侧：宿主推来的「贴图右键菜单开着没」落到钩子线程读的镜像上。
/// </summary>
/// <remarks>
/// 贴图的窗口在宿主里，菜单 popup 拿不到「窗口之外」的鼠标捕获（WPF 自己的点外关闭永远不触发），
/// 所以关菜单这件事由执行器的全局鼠标钩子发现、宿主判定：钩子只在菜单开着时把点击坐标送回宿主
/// （`pin.menuClick`），要不要关由宿主按真实窗口判。这里只负责把开 / 关落到
/// <see cref="HookMirror.Pin"/>——钩子线程读一次不可变快照，不碰 WPF。
/// </remarks>
internal static class PinMenuMirror
{
    /// <summary>菜单开 / 关了（宿主推来）。</summary>
    public static void Apply(bool open) =>
        HookMirror.PublishPin(new HookMirror.PinSnapshot { MenuOpen = open });

    /// <summary>宿主断开：菜单状态是宿主推来的，一起作废（否则钩子会一直以为菜单开着）。</summary>
    public static void Drop() => HookMirror.PublishPin(HookMirror.PinSnapshot.Empty);
}
