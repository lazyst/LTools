using System;
using System.Collections.Generic;
using System.Text;
using LTools.Native;

namespace LTools.Features;

/// <summary>
/// 按「标题包含 / 类名精确」查找可见的顶层窗口。
/// </summary>
/// <remarks>
/// 条件里的「窗口」取值器与「窗口操作」动作共用这一套匹配语义，避免两处行为不一致：
/// 标题按包含、不区分大小写；类名按完全相等、不区分大小写；两者都留空 = 任意可见窗口。
/// <see cref="Win32.EnumWindows"/> 按 z 序回调，因此命中的是**最上面**的那个窗口。
/// </remarks>
internal static class WindowFinder
{
    /// <summary>找第一个匹配的可见窗口；找不到返回 <see cref="IntPtr.Zero"/>。</summary>
    public static IntPtr Find(string? titleFragment, string? className) =>
        Find(titleFragment, className, out _);

    /// <summary>找第一个匹配的可见窗口，并带回它的实际标题（日志 / 提示用）。</summary>
    public static IntPtr Find(string? titleFragment, string? className, out string matchedTitle)
    {
        List<IntPtr> all = FindAll(titleFragment, className, 1);
        matchedTitle = all.Count > 0 ? GetText(all[0]) : "";
        return all.Count > 0 ? all[0] : IntPtr.Zero;
    }

    /// <summary>
    /// 所有匹配的可见顶层窗口（z 序，最上面那个在前）。同一个程序开了多个同类窗口时，
    /// 调用方（<c>ui.uia</c>）按顺序挨个找控件，别只认最上面那个。
    /// </summary>
    public static List<IntPtr> FindAll(string? titleFragment, string? className, int cap = 4)
    {
        var list = new List<IntPtr>();
        if (cap <= 0) return list;

        Win32.EnumWindows((hwnd, _) =>
        {
            if (!Win32.IsWindowVisible(hwnd)) return true;
            if (!Matches(hwnd, titleFragment, className, out string _)) return true;

            list.Add(hwnd);
            return list.Count < cap;
        }, IntPtr.Zero);

        return list;
    }

    /// <summary>窗口是否满足匹配条件（<paramref name="title"/> 为该窗口的实际标题）。</summary>
    public static bool Matches(IntPtr hwnd, string? titleFragment, string? className, out string title)
    {
        title = GetText(hwnd);

        if (!string.IsNullOrWhiteSpace(titleFragment) &&
            !title.Contains(titleFragment, StringComparison.OrdinalIgnoreCase))
            return false;

        if (!string.IsNullOrWhiteSpace(className) &&
            !string.Equals(GetClass(hwnd), className, StringComparison.OrdinalIgnoreCase))
            return false;

        return true;
    }

    /// <summary>读窗口标题（无标题返回空串）。</summary>
    public static string GetText(IntPtr hwnd)
    {
        int len = Win32.GetWindowTextLength(hwnd);
        if (len <= 0) return "";
        var sb = new StringBuilder(len + 1);
        Win32.GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    /// <summary>读窗口类名。</summary>
    public static string GetClass(IntPtr hwnd)
    {
        var sb = new StringBuilder(256);
        Win32.GetClassName(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    /// <summary>
    /// 窗口实际可见的矩形（虚拟桌面物理像素）。优先 DWM 的 extended frame bounds，
    /// 不含 Windows 10+ 那圈不可见的阴影边距；最大化窗口也不会多出 -9,-9 的边框。
    /// </summary>
    public static (int X, int Y, int W, int H) GetVisibleBounds(IntPtr hwnd)
    {
        if (Win32.DwmGetWindowAttribute(hwnd, Win32.DwmwaExtendedFrameBounds,
                out Win32.Rect dwm, System.Runtime.InteropServices.Marshal.SizeOf<Win32.Rect>()) == 0)
        {
            int w = dwm.Right - dwm.Left;
            int h = dwm.Bottom - dwm.Top;
            if (w > 0 && h > 0) return (dwm.Left, dwm.Top, w, h);
        }

        if (Win32.GetWindowRect(hwnd, out var r))
            return (r.Left, r.Top, Math.Max(0, r.Right - r.Left), Math.Max(0, r.Bottom - r.Top));

        return (0, 0, 0, 0);
    }

    /// <summary>把匹配条件说成一句人话（「标题包含「记事本」」）。</summary>
    public static string Describe(string? titleFragment, string? className)
    {
        bool hasTitle = !string.IsNullOrWhiteSpace(titleFragment);
        bool hasClass = !string.IsNullOrWhiteSpace(className);

        if (hasTitle && hasClass) return $"标题包含「{titleFragment}」且类名为 {className}";
        if (hasTitle) return $"标题包含「{titleFragment}」";
        if (hasClass) return $"类名为 {className}";
        return "任意窗口";
    }

    /// <summary>
    /// 最上面的**外部**顶层窗口（z 序第一个）：跳过本进程、不可见、最小化、DWM 隐身、桌面 / 任务栏。
    /// 「窗口」录制在前台就是 LTools 自己时的兜底；找不到返回 <see cref="IntPtr.Zero"/>。
    /// </summary>
    public static IntPtr TopExternal()
    {
        uint self = (uint)Environment.ProcessId;
        IntPtr best = IntPtr.Zero;

        Win32.EnumWindows((hwnd, _) =>
        {
            if (!AcceptableExternalWindow(IsOwnProcess(hwnd, self), Win32.IsWindowVisible(hwnd),
                    Win32.IsIconic(hwnd), IsCloaked(hwnd), GetClass(hwnd)))
                return true;

            best = hwnd;
            return false;
        }, IntPtr.Zero);

        return best;
    }

    /// <summary>外部窗口候选判定（纯函数，自检直接断言）。</summary>
    internal static bool AcceptableExternalWindow(bool ownProcess, bool visible, bool minimized,
        bool cloaked, string? className) =>
        !ownProcess && visible && !minimized && !cloaked
        && !string.IsNullOrWhiteSpace(className) && !ForegroundApp.IsShellClassName(className!);

    /// <summary>句柄是否属于本进程。</summary>
    internal static bool IsOwnProcess(IntPtr hwnd, uint selfPid)
    {
        Win32.GetWindowThreadProcessId(hwnd, out uint pid);
        return pid != 0 && pid == selfPid;
    }

    /// <summary>DWM 的「隐身」标记：<c>IsWindowVisible</c> 为 true 但画面上不存在。</summary>
    public static bool IsCloaked(IntPtr hwnd)
    {
        try
        {
            return Win32.DwmGetWindowAttributeInt(hwnd, Win32.DwmwaCloaked,
                out int cloaked, sizeof(int)) == 0 && cloaked != 0;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
