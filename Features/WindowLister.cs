using System;
using System.Collections.Generic;
using LTools.Native;

namespace LTools.Features;

/// <summary>枚举到的一个顶层窗口（一行 = 一个窗口）。</summary>
/// <param name="Handle">窗口句柄。</param>
/// <param name="Title">窗口标题（可能为空）。</param>
/// <param name="Exe">进程名（<c>notepad.exe</c>；读不到为空串）。</param>
/// <param name="Class">窗口类名。</param>
/// <param name="Pid">进程号。</param>
/// <param name="Visible"><c>IsWindowVisible</c>。含隐藏窗口时才可能为 false。</param>
/// <param name="Foreground">是否当前前台窗口。</param>
/// <param name="Minimized">是否最小化。</param>
/// <param name="X">可见边界左上角 X（物理像素）。</param>
/// <param name="Y">可见边界左上角 Y（物理像素）。</param>
/// <param name="W">可见边界宽度。</param>
/// <param name="H">可见边界高度。</param>
internal readonly record struct WindowEntry(
    long Handle, string Title, string Exe, string Class, uint Pid,
    bool Visible, bool Foreground, bool Minimized,
    int X, int Y, int W, int H);

/// <summary>窗口列表的过滤条件。</summary>
/// <remarks>
/// 三个具名过滤按「包含（不区分大小写）」**取交集**；<see cref="Any"/> 是「任一字段包含」，
/// 只给 MCP 的 <c>ltools_windows_list(query)</c> 用——那是一个宽松检索词，不是窗口动作的目标条件。
/// 目标窗口的匹配语义（标题包含 / 类名相等 / 进程名相等）只有 <see cref="WindowFinder"/> 一份，
/// 列表不参与「找一个窗口」。
/// </remarks>
internal readonly record struct WindowListFilter(
    string? Title = null,
    string? Exe = null,
    string? Class = null,
    string? Any = null,
    bool IncludeHidden = false);

/// <summary>
/// 顶层窗口枚举：z 序一行一个窗口，按过滤条件取交集、按上限截断。
/// </summary>
/// <remarks>
/// <para>
/// <c>window.list</c> 动作单元与 MCP 的 <c>ltools_windows_list</c> **共用这一份实现**，
/// 免得两处挑窗口的口径慢慢跑偏。
/// </para>
/// <para>
/// 一律跳过：DWM 隐身窗口（UWP 外壳 / 输入面板，看不见却占着一大块矩形）、没有类名的窗口、
/// 桌面 / 任务栏这类壳窗口。含隐藏窗口时只是不再按 <c>IsWindowVisible</c> 过滤，
/// 上面这三类仍然不算——它们不是「用户的窗口」。
/// </para>
/// </remarks>
internal static class WindowLister
{
    /// <summary>动作单元的默认上限：几百个窗口全塞进变量既没用又难读。</summary>
    public const int DefaultLimit = 50;

    /// <summary>MCP <c>ltools_windows_list</c> 的默认上限（列表回执比变量宽松一点）。</summary>
    public const int McpDefaultLimit = 120;

    /// <summary>上限封顶：再高也只给这么多行。</summary>
    public const int MaxLimit = 500;

    /// <summary>把「0 = 用默认值」与越界都归到一个合法上限。</summary>
    public static int ClampLimit(int limit, int fallback) =>
        Math.Clamp(limit <= 0 ? fallback : limit, 1, MaxLimit);

    /// <summary>枚举顶层窗口（z 序，最上面那个在前），按 <paramref name="filter"/> 过滤后截断到 <paramref name="limit"/>。</summary>
    public static List<WindowEntry> List(WindowListFilter filter, int limit)
    {
        var rows = new List<WindowEntry>();

        Win32.EnumWindows((hwnd, _) =>
        {
            WindowEntry? entry = Describe(hwnd);
            if (entry != null) rows.Add(entry.Value);
            return true;
        }, IntPtr.Zero);

        return Take(rows, filter, limit);
    }

    /// <summary>纯过滤 + 截断（自测直接喂一串窗口行断言，不碰真窗口）。</summary>
    public static List<WindowEntry> Take(IEnumerable<WindowEntry> all, WindowListFilter filter, int limit)
    {
        int cap = ClampLimit(limit, DefaultLimit);
        var list = new List<WindowEntry>();

        foreach (WindowEntry entry in all)
        {
            if (!filter.IncludeHidden && !entry.Visible) continue;
            if (!Matches(entry, filter)) continue;

            list.Add(entry);
            if (list.Count >= cap) break;
        }

        return list;
    }

    /// <summary>窗口是否满足过滤条件（三个具名过滤取交集；<see cref="WindowListFilter.Any"/> 命中任一字段即可）。</summary>
    public static bool Matches(WindowEntry entry, WindowListFilter filter)
    {
        string any = (filter.Any ?? "").Trim();
        if (any.Length > 0
            && !Contains(entry.Title, any)
            && !Contains(entry.Exe, any)
            && !Contains(entry.Class, any))
            return false;

        if (!string.IsNullOrWhiteSpace(filter.Title) && !Contains(entry.Title, filter.Title!)) return false;
        if (!string.IsNullOrWhiteSpace(filter.Exe) && !Contains(entry.Exe, filter.Exe!)) return false;
        if (!string.IsNullOrWhiteSpace(filter.Class) && !Contains(entry.Class, filter.Class!)) return false;

        return true;
    }

    /// <summary>读一个窗口的当前事实；不该列出来的（壳 / 隐身 / 无类名）返回 <c>null</c>。</summary>
    private static WindowEntry? Describe(IntPtr hwnd)
    {
        string className = WindowFinder.GetClass(hwnd);
        if (className.Length == 0 || ForegroundApp.IsShellClassName(className)) return null;
        if (WindowFinder.IsCloaked(hwnd)) return null;

        string title = WindowFinder.GetText(hwnd);
        string exe = WindowFinder.GetProcessName(hwnd);
        Win32.GetWindowThreadProcessId(hwnd, out uint pid);
        var (x, y, w, h) = WindowFinder.GetVisibleBounds(hwnd);

        return new WindowEntry(
            hwnd.ToInt64(), title, exe, className, pid,
            Win32.IsWindowVisible(hwnd),
            hwnd == Win32.GetForegroundWindow(),
            Win32.IsIconic(hwnd),
            x, y, w, h);
    }

    private static bool Contains(string? text, string needle) =>
        (text ?? "").Contains(needle.Trim(), StringComparison.OrdinalIgnoreCase);
}
