using System;
using System.Windows;
using System.Windows.Interop;
using LTools.Native;

namespace LTools.Views;

/// <summary>
/// 把实时算出的**物理像素矩形**应用到 WPF 顶层窗口（定位 / 尺寸校正的唯一入口）。
/// </summary>
/// <remarks>
/// 覆盖层 / 提示 / 面板这类手动定位窗口不把 <c>Window.Left/Top/Width/Height</c> 的 DIP 换算
/// 当成可信来源（隐藏待命窗口的 HwndSource DPI 可能落后于目标显示器）；先用
/// <see cref="SetWindowPos"/> 在物理像素上钉住目标矩形，WPF 自己在 <c>WM_DPICHANGED</c> 后
/// 会同步回 DIP 状态。调用方负责确保窗口已创建句柄且已经 Show。
/// </remarks>
internal static class WindowPlacement
{
    /// <summary>读取窗口当前物理矩形；句柄未创建返回 null。</summary>
    internal static Int32Rect? PhysicalRect(Window window)
    {
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero || !Win32.GetWindowRect(hwnd, out Win32.Rect rect)) return null;
        return new Int32Rect(rect.Left, rect.Top,
            Math.Max(1, rect.Right - rect.Left), Math.Max(1, rect.Bottom - rect.Top));
    }

    /// <summary>按物理像素设置窗口位置与尺寸（不改 Z 序、不抢焦点）。返回是否成功。</summary>
    internal static bool ApplyPhysical(Window window, Int32Rect rect)
    {
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return false;
        if (rect.Width < 1) rect.Width = 1;
        if (rect.Height < 1) rect.Height = 1;

        return Win32.SetWindowPos(hwnd, IntPtr.Zero, rect.X, rect.Y, rect.Width, rect.Height,
            Win32.SwpNozorder | Win32.SwpNoactivate);
    }

    /// <summary>只按物理像素挪窗口、不改尺寸。</summary>
    internal static bool MovePhysical(Window window, int x, int y)
    {
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return false;
        return Win32.SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0,
            Win32.SwpNozorder | Win32.SwpNoactivate | Win32.SwpNosize);
    }

    /// <summary>
    /// 光标当前位置（物理屏幕像素）。<c>GetCursorPos</c> 失败时退回窗口当前物理左上角；不改窗口、不抢焦点。
    /// 贴图拖动 / 穿透控制栏移动都直接传物理像素，不再经窗口 <c>TransformFromDevice</c> 折 DIP。
    /// </summary>
    internal static Point CursorPixels(Window window)
    {
        if (Win32.GetCursorPos(out var pt)) return new Point(pt.X, pt.Y);
        if (PhysicalRect(window) is Int32Rect rect) return new Point(rect.X, rect.Y);
        return new Point(window.Left, window.Top);
    }
}
