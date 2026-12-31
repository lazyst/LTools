using System;
using System.IO;
using LTools.Native;

namespace LTools.Features.Panel;

/// <summary>目标窗口解析出的进程身份：完整路径（可能为空）与带 <c>.exe</c> 的文件名。</summary>
internal readonly record struct BlockedTarget(string ExePath, string ExeName);

/// <summary>
/// 「禁止弹出」在鼠标钩子鼠标弹出手势（长按右键 / 按住右键移动 / 鼠标中键）按下的判定：
/// 名单内窗口整组原样放行（与关闭超级面板一致）。
/// </summary>
/// <remarks>
/// <para>
/// 目标口径对齐 <see cref="SuperPanel.ShowCore"/>：光标下顶层窗口（<see cref="Win32.TopLevelWindowAtCursor"/>）；
/// 为空或 <see cref="ForegroundApp.IsOwnOverlay"/> 时回退前台；目标解析为空且不是前台句柄时再回退前台。
/// 按 PID 用 <see cref="Win32.TryGetProcessPath"/> 取路径（不碰 <c>Process.MainModule</c> / WPF）；
/// 取不到路径退回进程名 + <c>.exe</c>（与 <see cref="ForegroundApp.FromHandle"/> 同口径）。
/// </para>
/// <para>
/// 匹配只用 <see cref="PanelLibrary.MatchesBlocked"/> 一份实现。名单为空时直接返回 false，
/// 不调用任何窗口 / 进程查询（零开销）。纯逻辑部分可注入，selftest 直接断言。
/// </para>
/// </remarks>
internal static class BlockedGesture
{
    /// <summary>名单为空直接跳过所有解析；按目标 / 前台回退口径判断光标下窗口是否命中禁止列表（右键与中键共用）。</summary>
    public static bool ShouldPassMouseGesture(
        HookMirror.BlockedSnapshot blocked,
        IntPtr cursorTopLevel,
        IntPtr foreground,
        Func<IntPtr, bool> isOwnOverlay,
        Func<IntPtr, BlockedTarget?> resolveTarget)
    {
        if (blocked.IsEmpty) return false;

        IntPtr target = cursorTopLevel;
        if (target == IntPtr.Zero || isOwnOverlay(target)) target = foreground;

        BlockedTarget? info = target == IntPtr.Zero ? null : resolveTarget(target);
        if (info == null && target != foreground && foreground != IntPtr.Zero)
            info = resolveTarget(foreground);   // 目标已销毁 / 解析不到：退回前台句柄（对齐 ShowCore）
        if (info == null) return false;

        return PanelLibrary.MatchesBlocked(blocked.Entries, info.Value.ExeName, info.Value.ExePath);
    }

    /// <summary>钩子回调里的实机入口：Win32 查询 + 进程名兜底，不碰 WPF。</summary>
    public static bool ShouldPassMouseGesture(HookMirror.BlockedSnapshot blocked, IntPtr cursorTopLevel, IntPtr foreground)
    {
        if (blocked.IsEmpty) return false;
        return ShouldPassMouseGesture(blocked, cursorTopLevel, foreground,
            ForegroundApp.IsOwnOverlay, ResolveWindowTarget);
    }

    /// <summary>解析一个窗口的进程身份（可注入，纯逻辑可测）：PID → 路径文件名；无路径 → 进程名 + .exe。</summary>
    public static BlockedTarget? ResolveTarget(
        IntPtr hwnd,
        Func<IntPtr, uint> pidOf,
        Func<uint, string?> pathOf,
        Func<uint, string?> processNameOf)
    {
        if (hwnd == IntPtr.Zero) return null;

        uint pid;
        try { pid = pidOf(hwnd); }
        catch { return null; }
        if (pid == 0) return null;

        string path = "";
        try { path = (pathOf(pid) ?? "").Trim(); }
        catch { /* 权限不足 / 进程已退出：退回进程名 */ }
        if (path.Length > 0)
        {
            string file = Path.GetFileName(path);
            if (file.Length > 0) return new BlockedTarget(path, file);
        }

        string name = "";
        try { name = (processNameOf(pid) ?? "").Trim(); }
        catch { /* 进程已退出：解析不到身份 */ }
        if (name.Length == 0) return null;

        string leaf = Path.GetFileName(name);
        if (leaf.Length > 0) name = leaf;
        if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name += ".exe";
        return new BlockedTarget("", name);
    }

    private static BlockedTarget? ResolveWindowTarget(IntPtr hwnd) =>
        ResolveTarget(
            hwnd,
            h =>
            {
                Win32.GetWindowThreadProcessId(h, out uint pid);
                return pid;
            },
            pid => Win32.TryGetProcessPath(pid, out string path) ? path : "",
            pid =>
            {
                try
                {
                    using var process = System.Diagnostics.Process.GetProcessById((int)pid);
                    return process.ProcessName;
                }
                catch
                {
                    return "";
                }
            });
}
