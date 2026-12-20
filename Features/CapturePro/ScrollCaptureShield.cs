using System;
using System.Collections.Generic;
using System.Windows;
using LTools.Core;
using LTools.Native;

namespace LTools.Features.CapturePro;

/// <summary>
/// 长截图抓帧时一个当前进程可见顶层窗口的事实（句柄 / 矩形 / 状态 / 当前抓帧亲和）。
/// </summary>
/// <remarks>
/// 纯数据：由 <see cref="ScrollCaptureShield.CurrentProcessWindows"/> 枚举真窗口填出来，
/// <c>--selftest</c> 直接喂合成窗口验证「哪些要排除、哪些原样保留」。
/// </remarks>
internal readonly record struct ShieldWindow(
    IntPtr Handle,
    Int32Rect Bounds,
    bool Visible,
    bool Cloaked,
    bool Minimized,
    uint DisplayAffinity,
    bool Required = false);

/// <summary>一个需要临时改成 <c>WDA_EXCLUDEFROMCAPTURE</c> 的窗口，以及它原来的亲和值。</summary>
internal readonly record struct ShieldChange(IntPtr Handle, uint PreviousAffinity);

/// <summary>抓帧保护状态：未启用 / 屏幕抓帧安全 / 只能退回 PrintWindow。</summary>
internal enum ScrollShieldMode
{
    /// <summary>不在长截图里。</summary>
    Inactive,

    /// <summary>与选区相交的 LTools 窗口都已从屏幕抓取里排除，可以抓屏幕。</summary>
    ScreenSafe,

    /// <summary>系统不支持窗口排除（或关键窗口排除失败），屏幕抓帧会带上自己的浮层，只能 PrintWindow 抓目标窗口。</summary>
    PrintWindowOnly,
}

/// <summary>
/// 长截图抓帧保护：把当前进程里会落进选区的可见顶层窗口（覆盖层 / 侧边预览面板 / 工具条 / 提示等）
/// 临时设成 <c>WDA_EXCLUDEFROMCAPTURE</c>，退出时按原来的亲和值恢复；任何一步排除失败就整个
/// 退回 <see cref="ScrollShieldMode.PrintWindowOnly"/>，绝不抓带自己浮层的屏幕帧。
/// </summary>
/// <remarks>
/// <para>
/// 为什么不是藏窗口：长截图期间侧边预览面板就是用户看进度、按「完成 / 放弃」的地方，藏起来会断掉
/// 预览与操作；<c>WDA_EXCLUDEFROMCAPTURE</c> 只让屏幕抓取看不到窗口，屏幕上用户照常看得见、点得到。
/// </para>
/// <para>
/// 为什么不是裁掉结果右侧：目标窗口自己就可能铺满选区右侧，裁掉会丢真实内容；排除的是「本进程的
/// 窗口」，目标窗口是别的进程，完全不受影响。
/// </para>
/// <para>
/// 状态机只在这里一份：<see cref="Activate"/> 先清空上一轮，再按 <see cref="Plan"/> 逐个设亲和；
/// 失败就 <see cref="Rollback"/> 已改过的窗口并转 <see cref="ScrollShieldMode.PrintWindowOnly"/>；
/// <see cref="Deactivate"/> 逆序还原、可重复调用。注入 <c>setAffinity</c> 让 <c>--selftest</c> 不碰真窗口。
/// </para>
/// </remarks>
internal sealed class ScrollCaptureShield
{
    private readonly Func<IntPtr, uint, bool> _setAffinity;
    private readonly List<ShieldChange> _applied = new();

    public ScrollCaptureShield()
        : this((hwnd, affinity) => Win32.SetWindowDisplayAffinity(hwnd, affinity))
    {
    }

    internal ScrollCaptureShield(Func<IntPtr, uint, bool> setAffinity)
    {
        _setAffinity = setAffinity;
    }

    /// <summary>当前状态。</summary>
    public ScrollShieldMode Mode { get; private set; } = ScrollShieldMode.Inactive;

    /// <summary>现在抓屏幕是不是干净的（只有所有要排除的窗口都排除成功才为 true）。</summary>
    public bool CanCaptureScreen => Mode == ScrollShieldMode.ScreenSafe;

    /// <summary>这一轮真正改过亲和的窗口（退出时按它还原）。</summary>
    public IReadOnlyList<ShieldChange> Applied => _applied;

    /// <summary>枚举当前进程的可见顶层窗口：真窗口场景用。</summary>
    public static List<ShieldWindow> CurrentProcessWindows(IntPtr primary)
    {
        var list = new List<ShieldWindow>();
        uint self = (uint)Environment.ProcessId;
        bool sawPrimary = false;

        Win32.EnumWindows((hwnd, _) =>
        {
            Win32.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid != self) return true;
            if (!TryDescribe(hwnd, out var window)) return true;
            if (hwnd == primary) sawPrimary = true;
            list.Add(window);
            return true;
        }, IntPtr.Zero);

        if (!sawPrimary && primary != IntPtr.Zero && Win32.IsWindow(primary) &&
            TryDescribe(primary, out var p))
            list.Add(p with { Required = true });

        return list;
    }

    private static bool TryDescribe(IntPtr hwnd, out ShieldWindow window)
    {
        window = default;
        if (!Win32.GetWindowRect(hwnd, out var r)) return false;

        uint affinity = 0;
        if (!Win32.GetWindowDisplayAffinity(hwnd, out affinity)) affinity = Win32.WdaNone;

        window = new ShieldWindow(
            hwnd,
            new Int32Rect(r.Left, r.Top, Math.Max(0, r.Right - r.Left), Math.Max(0, r.Bottom - r.Top)),
            Win32.IsWindowVisible(hwnd),
            WindowFinder.IsCloaked(hwnd),
            Win32.IsIconic(hwnd),
            affinity);
        return true;
    }

    /// <summary>
    /// 纯规划：从窗口事实里挑出「要临时改亲和的」窗口，并回答覆盖层（<paramref name="primary"/>）是否已被保护。
    /// 只要可见、没被 DWM 隐身、没最小化、与选区相交（或就是覆盖层本身）、且当前不是
    /// <c>WDA_EXCLUDEFROMCAPTURE</c> 就要改；已经在排除里的窗口不重复改、退出也不动它。
    /// </summary>
    public static List<ShieldChange> Plan(IReadOnlyList<ShieldWindow> windows, Int32Rect area,
        IntPtr primary, out bool primaryProtected)
    {
        primaryProtected = false;
        var changes = new List<ShieldChange>();
        var seen = new HashSet<IntPtr>();

        foreach (var w in windows)
        {
            if (w.Handle == IntPtr.Zero) continue;
            if (!w.Visible || w.Cloaked || w.Minimized) continue;

            bool required = w.Required || w.Handle == primary;
            if (!required)
            {
                if (w.Bounds.Width <= 0 || w.Bounds.Height <= 0) continue;
                if (!Intersects(w.Bounds, area)) continue;
            }

            if (!seen.Add(w.Handle)) continue;

            bool excluded = w.DisplayAffinity == Win32.WdaExcludeFromCapture;
            if (required) primaryProtected = true;
            if (excluded) continue;

            changes.Add(new ShieldChange(w.Handle, w.DisplayAffinity));
        }

        return changes;
    }

    /// <summary>对当前进程的窗口启用保护（进入长截图时调一次）。</summary>
    public void Activate(IntPtr primary, Int32Rect area) =>
        Activate(CurrentProcessWindows(primary), primary, area);

    /// <summary>对给定窗口启用保护（真窗口和自测共用同一套状态机）。</summary>
    public void Activate(IReadOnlyList<ShieldWindow> windows, IntPtr primary, Int32Rect area)
    {
        Deactivate();
        if (primary == IntPtr.Zero)
        {
            Mode = ScrollShieldMode.PrintWindowOnly;
            return;
        }

        var plan = Plan(windows, area, primary, out bool primaryProtected);
        if (!primaryProtected)
        {
            AppLog.Warn("CapturePro.Scroll", "覆盖层没有出现在要排除的窗口里，长截图改用 PrintWindow 抓帧");
            Mode = ScrollShieldMode.PrintWindowOnly;
            return;
        }

        foreach (var change in plan)
        {
            if (_setAffinity(change.Handle, Win32.WdaExcludeFromCapture))
            {
                _applied.Add(change);
                continue;
            }

            AppLog.Warn("CapturePro.Scroll",
                $"窗口 0x{change.Handle.ToInt64():X} 排除抓帧失败，长截图改用 PrintWindow 抓帧");
            Rollback();
            Mode = ScrollShieldMode.PrintWindowOnly;
            return;
        }

        Mode = ScrollShieldMode.ScreenSafe;
    }

    /// <summary>退出长截图 / 关窗时调：逆序还原这一轮改过的窗口，幂等。</summary>
    public void Deactivate()
    {
        Rollback();
        Mode = ScrollShieldMode.Inactive;
    }

    private void Rollback()
    {
        for (int i = _applied.Count - 1; i >= 0; i--)
        {
            var change = _applied[i];
            if (!_setAffinity(change.Handle, change.PreviousAffinity))
                AppLog.Warn("CapturePro.Scroll",
                    $"窗口 0x{change.Handle.ToInt64():X} 恢复抓帧亲和失败（窗口可能已关闭）");
        }
        _applied.Clear();
    }

    private static bool Intersects(Int32Rect a, Int32Rect b) =>
        a.X < b.X + b.Width && b.X < a.X + a.Width &&
        a.Y < b.Y + b.Height && b.Y < a.Y + a.Height;
}
