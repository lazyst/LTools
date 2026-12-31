using System;
using LTools.Features;

namespace LTools.Features.CapturePro;

/// <summary>
/// 执行器侧：宿主推来的「贴图右键菜单开着没」与「贴图窗口 / 隐藏手柄矩形」落到钩子线程读的镜像上。
/// </summary>
/// <remarks>
/// 贴图的窗口在宿主里，菜单 popup 拿不到「窗口之外」的鼠标捕获（WPF 自己的点外关闭永远不触发），
/// 所以关菜单这件事由执行器的全局鼠标钩子发现、宿主判定：钩子只在菜单开着时把点击坐标送回宿主
/// （`pin.menuClick`），要不要关由宿主按真实窗口判。这里把菜单开 / 关（`pin.menu`）与窗口矩形
/// （`pin.overlay`）落到 <see cref="HookMirror.Pin"/>——两者各自更新、合进同一份不可变快照，互不覆盖。
/// </remarks>
internal static class PinMenuMirror
{
    private static readonly object Sync = new();
    private static bool _menuOpen;
    private static HookMirror.Rect[] _windowRects = Array.Empty<HookMirror.Rect>();

    /// <summary>菜单开 / 关了（宿主推来）。</summary>
    public static void Apply(bool open)
    {
        lock (Sync)
        {
            _menuOpen = open;
            PublishLocked();
        }
    }

    /// <summary>贴图窗口 / 隐藏手柄矩形变了（宿主推来，扁平 L/T/R/B）。</summary>
    public static void ApplyOverlay(int[]? flatRects)
    {
        lock (Sync)
        {
            _windowRects = HookMirror.RectsFromFlat(flatRects);
            PublishLocked();
        }
    }

    /// <summary>宿主断开：菜单状态与矩形都是宿主推来的，一起作废。</summary>
    public static void Drop()
    {
        lock (Sync)
        {
            _menuOpen = false;
            _windowRects = Array.Empty<HookMirror.Rect>();
            HookMirror.PublishPin(HookMirror.PinSnapshot.Empty);
        }
    }

    private static void PublishLocked() =>
        HookMirror.PublishPin(new HookMirror.PinSnapshot
        {
            MenuOpen = _menuOpen,
            WindowRects = _windowRects,
        });
}
