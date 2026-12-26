using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;

namespace LTools.Native;

/// <summary>一块显示器的物理矩形、工作区与有效 DPI。</summary>
/// <remarks>
/// 坐标一律**物理像素**，与截图 / 找图 / 鼠标注入同一套坐标系（<see cref="ScreenCapture"/> 也是物理像素）。
/// DIP 换算只允许用本记录的 <see cref="Scale"/>（该显示器有效 DPI ÷ 96），不要用进程系统 DPI、
/// 窗口旧 DPI 或 <c>SystemParameters</c>。
/// </remarks>
internal sealed record ScreenGeometry(
    int Left, int Top, int Width, int Height,
    int WorkLeft, int WorkTop, int WorkWidth, int WorkHeight,
    uint Dpi, bool Primary)
{
    /// <summary>缩放比例（96 DPI = 1.0）。写 DIP 换算时用这个。</summary>
    public double Scale => Dpi > 0 ? Dpi / 96.0 : 1.0;

    /// <summary>整块显示器物理矩形（虚拟桌面坐标，副屏可为负）。</summary>
    public Int32Rect Bounds => new(Left, Top, Width, Height);

    /// <summary>可用工作区物理矩形（已扣任务栏，副屏可为负）。</summary>
    public Int32Rect WorkBounds => new(WorkLeft, WorkTop, WorkWidth, WorkHeight);

    /// <summary>该显示器工作区的 DIP 矩形（用本显示器自己的 Scale 换算）。</summary>
    public Rect WorkAreaDip => new(WorkLeft / Scale, WorkTop / Scale, WorkWidth / Scale, WorkHeight / Scale);

    /// <summary>物理像素坐标 → 本显示器的 DIP 坐标。</summary>
    public Point ToDip(int px, int py) => new(px / Scale, py / Scale);

    /// <summary>DIP 尺寸 → 本显示器物理像素尺寸。</summary>
    public System.Windows.Size ToPixels(double dipWidth, double dipHeight) =>
        new(dipWidth * Scale, dipHeight * Scale);

    /// <summary>物理像素矩形 → 本显示器的 DIP 矩形。</summary>
    public Rect ToDipRect(Int32Rect physical) => new(
        physical.X / Scale, physical.Y / Scale,
        physical.Width / Scale, physical.Height / Scale);
}

/// <summary>
/// 显示器几何唯一入口：最近显示器、工作区与有效 DPI 都**实时**向系统查询，不缓存。
/// </summary>
/// <remarks>
/// 虚拟桌面整体矩形用 <see cref="ScreenCapture"/> 的 <c>Virtual*</c>（GetSystemMetrics），
/// 这里回答「有哪几块屏、各自的矩形 / 工作区 / DPI」以及按点的实时查询。
/// 多屏时 <c>Left</c> / <c>Top</c> 可能是负数（主屏左侧副屏），别假设从 0 开始。
/// </remarks>
internal static class Screens
{
    /// <summary>显示器矩形的物理像素（虚拟桌面坐标）。</summary>
    public readonly record struct MonitorRect(int Left, int Top, int Width, int Height);

    /// <summary>包含这个点（或离它最近）的显示器句柄。</summary>
    public static IntPtr MonitorAt(int x, int y) =>
        Win32.MonitorFromPoint(new Win32.Point { X = x, Y = y }, Win32.MonitorDefaultToNearest);

    /// <summary>显示器整块矩形（物理像素）；读不出来返回全 0。</summary>
    public static MonitorRect MonitorBounds(IntPtr monitor)
    {
        var info = new Win32.MonitorInfo { cbSize = Marshal.SizeOf<Win32.MonitorInfo>() };
        if (!Win32.GetMonitorInfo(monitor, ref info)) return default;

        return new MonitorRect(info.rcMonitor.Left, info.rcMonitor.Top,
            info.rcMonitor.Right - info.rcMonitor.Left, info.rcMonitor.Bottom - info.rcMonitor.Top);
    }

    /// <summary>由显示器句柄读实时几何（物理矩形 + rcWork + 有效 DPI）；读不到返回 null。</summary>
    public static ScreenGeometry? FromMonitor(IntPtr monitor)
    {
        if (monitor == IntPtr.Zero) return null;

        var info = new Win32.MonitorInfo { cbSize = Marshal.SizeOf<Win32.MonitorInfo>() };
        if (!Win32.GetMonitorInfo(monitor, ref info)) return null;

        uint dpi = EffectiveDpi(monitor);
        return new ScreenGeometry(
            info.rcMonitor.Left, info.rcMonitor.Top,
            info.rcMonitor.Right - info.rcMonitor.Left,
            info.rcMonitor.Bottom - info.rcMonitor.Top,
            info.rcWork.Left, info.rcWork.Top,
            info.rcWork.Right - info.rcWork.Left,
            info.rcWork.Bottom - info.rcWork.Top,
            dpi, (info.dwFlags & Win32.MonitorInfofPrimary) != 0);
    }

    /// <summary>包含该物理点（或最近）的显示器实时几何；显示器枚举失败返回 null。</summary>
    public static ScreenGeometry? At(int x, int y) => FromMonitor(MonitorAt(x, y));

    /// <summary>窗口所在显示器（<c>MonitorFromWindow</c>）实时几何；句柄为 0 时返回 null。</summary>
    public static ScreenGeometry? FromWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return null;
        return FromMonitor(Win32.MonitorFromWindow(hwnd, Win32.MonitorDefaultToNearest));
    }

    /// <summary>物理矩形中心所在的显示器实时几何。</summary>
    public static ScreenGeometry? AtRectCenter(Win32.Rect rect) =>
        At((rect.Left + rect.Right) / 2, (rect.Top + rect.Bottom) / 2);

    /// <summary>主显示器实时几何；没有标 primary 的（异常）退回枚举到的第一块。</summary>
    public static ScreenGeometry? Primary()
    {
        List<ScreenGeometry> all = All();
        foreach (ScreenGeometry screen in all)
            if (screen.Primary) return screen;
        return all.Count > 0 ? all[0] : null;
    }

    /// <summary>
    /// 虚拟桌面（所有显示器物理矩形的并集）的 DIP 矩形。
    /// 按主显示器缩放换算（WPF 进程级虚拟屏幕口径的实时替代）。
    /// </summary>
    public static Rect VirtualDesktopDip()
    {
        List<ScreenGeometry> all = All();
        if (all.Count == 0) return Rect.Empty;

        ScreenGeometry primary = all[0];
        foreach (ScreenGeometry screen in all)
            if (screen.Primary) { primary = screen; break; }

        Int32Rect bounds = UnionBounds(all);
        double scale = primary.Scale;
        return new Rect(bounds.X / scale, bounds.Y / scale,
            bounds.Width / scale, bounds.Height / scale);
    }

    /// <summary>虚拟桌面（所有显示器物理矩形的并集，可能为负；空表返回空矩形）。定位 / 拖动统一用物理像素。</summary>
    public static Int32Rect VirtualDesktopBounds() => UnionBounds(All());

    /// <summary>把一组显示器几何求物理并集（纯函数，自测直接断言负坐标副屏的并集；空表返回空矩形）。</summary>
    internal static Int32Rect UnionBounds(IReadOnlyList<ScreenGeometry> screens)
    {
        if (screens.Count == 0) return Int32Rect.Empty;

        int left = int.MaxValue, top = int.MaxValue, right = int.MinValue, bottom = int.MinValue;
        foreach (ScreenGeometry screen in screens)
        {
            left = Math.Min(left, screen.Left);
            top = Math.Min(top, screen.Top);
            right = Math.Max(right, screen.Left + screen.Width);
            bottom = Math.Max(bottom, screen.Top + screen.Height);
        }

        return new Int32Rect(left, top, right - left, bottom - top);
    }

    /// <summary>当前所有显示器（顺序按系统枚举，至少一块）。</summary>
    public static List<ScreenGeometry> All()
    {
        var list = new List<ScreenGeometry>();

        bool Collect(IntPtr monitor, IntPtr hdc, ref Win32.Rect rect, IntPtr data)
        {
            ScreenGeometry? screen = FromMonitor(monitor);
            if (screen != null) list.Add(screen);
            return true;
        }

        Win32.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, Collect, IntPtr.Zero);
        return list;
    }

    private static uint EffectiveDpi(IntPtr monitor)
    {
        uint dpi = 96;
        try
        {
            // shcore 在 Win8.1+ 才有；拿不到就当 96（1.0 倍），别让整块信息失败。
            if (Win32.GetDpiForMonitor(monitor, Win32.MdtEffectiveDpi, out uint x, out _) == 0 && x > 0)
                dpi = x;
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
        return dpi;
    }
}
