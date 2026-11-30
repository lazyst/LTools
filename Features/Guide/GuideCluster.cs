using System;
using System.Collections.Generic;
using LTools.Core;
using LTools.Native;

namespace LTools.Features.Guide;

/// <summary>
/// 把原始键鼠事件聚成「步骤」的纯状态机（不碰屏幕、不碰窗口、不写盘）。
/// </summary>
/// <remarks>
/// <para>
/// 一条铁律：<b>开始一步的那一次调用永远不关闭它</b>。调用方在返回 <c>true</c> 时抓图，
/// 抓完图才把「这一步」写进文档；关闭发生在**下一次输入**或 <see cref="Flush"/>。
/// 这样「抓图 = 操作前那一帧」是确定的，不会出现「先关步、再抓图」拍到结果画面。
/// </para>
/// <para>
/// 归类规则（改这里之前先跑 <c>--selftest --filter guide</c>）：
/// 点击 / 双击（350ms 内同点再按）/ 右键 / 拖动（按下后位移超过 6 像素）/ 滚动（同窗口 800ms 内合并）/
/// 输入（2s 内连续字符合并）/ 快捷键（按下 Ctrl/Alt/Win 或功能键，一次就是一步）。
/// 前台窗口一变（按顶层根窗口句柄比）立刻结束上一步。
/// </para>
/// </remarks>
internal sealed class GuideCluster
{
    private const int DoubleClickMs = 350;
    private const int DoubleClickSlop = 4;
    private const int DragSlop = 10;
    private const int WheelMergeMs = 800;
    private const int TypingGapMs = 2000;

    private sealed class Pending
    {
        public GuideStepKind Kind;
        public int StartMs;
        public int LastMs;
        public int X, Y, ToX, ToY, Delta, Chars, Button;
        public long Hwnd;
        public string Keys = "";
    }

    private Pending? _pending;

    /// <summary>当前还按着的鼠标键（1 左 / 2 右 / 3 中，0 = 没按）。</summary>
    /// <remarks>
    /// 「点击升级成拖动」只在**键还按着**时才允许：松开之后光标继续走是很常见的（用户点完
    /// 就把鼠标移开），不拦的话每一次普通点击都会被后随的移动改判成拖动。
    /// </remarks>
    private int _downButton;

    /// <summary>现在有没有还没结束的步骤。</summary>
    public bool HasPending => _pending != null;

    public void Reset()
    {
        _pending = null;
        _downButton = 0;
    }

    /// <summary>
    /// 鼠标按下。<c>true</c> = 从这里开始新的一步，调用方**现在**抓图。
    /// <paramref name="closed"/> 是这一拍顺带结束的上一步（没有则 null）。
    /// </summary>
    /// <param name="button">1 = 左 / 2 = 右 / 3 = 中。</param>
    public bool MouseDown(int atMs, int x, int y, int button, long hwnd, out GuideStep? closed)
    {
        closed = ClosedByWindowChange(atMs, hwnd);
        _downButton = button;

        if (_pending is { } p)
        {
            bool sameSpot = Math.Abs(x - p.X) <= DoubleClickSlop && Math.Abs(y - p.Y) <= DoubleClickSlop;
            if (p.Kind is GuideStepKind.Click or GuideStepKind.RightClick
                && p.Button == button && sameSpot && atMs - p.LastMs <= DoubleClickMs)
            {
                // 双击的第二下：算同一步，复用第一下的图（那张才是「点之前」）。
                p.Kind = GuideStepKind.DoubleClick;
                p.LastMs = atMs;
                return false;
            }

            closed = Close();
        }

        _pending = new Pending
        {
            Kind = button == 2 ? GuideStepKind.RightClick : GuideStepKind.Click,
            StartMs = atMs,
            LastMs = atMs,
            X = x,
            Y = y,
            Button = button,
            Hwnd = hwnd,
        };
        return true;
    }

    /// <summary>
    /// 鼠标抬起。点击 / 右键在这里**不结束**（还要等 350ms 判双击），拖动立即结束。
    /// 返回被结束的一步（通常为 null）。
    /// </summary>
    public GuideStep? MouseUp(int atMs, int x, int y, int button)
    {
        if (_downButton == button) _downButton = 0;
        if (_pending is not { } p || p.Button != button) return null;

        if (p.Kind is GuideStepKind.Click or GuideStepKind.RightClick)
        {
            p.LastMs = atMs;
            return null;
        }

        if (p.Kind == GuideStepKind.Drag)
        {
            p.ToX = x;
            p.ToY = y;
            return Close();
        }

        return null;
    }

    /// <summary>鼠标移动：按住期间位移超过阈值才把待定的点击升级成拖动（不再另抓图）。</summary>
    public void MouseMove(int atMs, int x, int y)
    {
        if (_pending is not { } p) return;

        if (p.Kind is GuideStepKind.Click or GuideStepKind.RightClick)
        {
            // 只认「这个键还按着」的移动：松开之后光标继续走是常态，别把点击改判成拖动。
            if (_downButton != p.Button) return;
            if (Math.Abs(x - p.X) <= DragSlop && Math.Abs(y - p.Y) <= DragSlop) return;
            p.Kind = GuideStepKind.Drag;
            p.ToX = x;
            p.ToY = y;
            p.LastMs = atMs;
            return;
        }

        if (p.Kind == GuideStepKind.Drag)
        {
            p.ToX = x;
            p.ToY = y;
            p.LastMs = atMs;
        }
    }

    /// <summary>滚轮：同窗口、间隔 800ms 内合并成一步。</summary>
    public bool Wheel(int atMs, int x, int y, int delta, long hwnd, out GuideStep? closed)
    {
        closed = ClosedByWindowChange(atMs, hwnd);

        if (_pending is { } p)
        {
            if (p.Kind == GuideStepKind.Wheel && atMs - p.LastMs <= WheelMergeMs)
            {
                p.Delta += delta;
                p.LastMs = atMs;
                return false;
            }
            closed = Close();
        }

        _pending = new Pending
        {
            Kind = GuideStepKind.Wheel,
            StartMs = atMs,
            LastMs = atMs,
            X = x,
            Y = y,
            Delta = delta,
            Hwnd = hwnd,
        };
        return true;
    }

    /// <summary>
    /// 键盘按下（抬起直接忽略）。<c>true</c> = 从这里开始新的一步。
    /// <paramref name="mods"/> 是那一刻的修饰键快照（<see cref="KeyState.Modifiers"/>）。
    /// </summary>
    public bool Key(int atMs, int x, int y, ushort vk, bool down, KeyMods mods, long hwnd,
        out GuideStep? closed)
    {
        closed = null;
        if (!down || IsModifier(vk)) return false;

        closed = ClosedByWindowChange(atMs, hwnd);

        bool shortcut = (mods & (KeyMods.Ctrl | KeyMods.Alt | KeyMods.Win)) != 0 || IsCommandKey(vk);

        if (_pending is { } p)
        {
            if (!shortcut && p.Kind == GuideStepKind.Typing && atMs - p.LastMs <= TypingGapMs)
            {
                p.Chars++;
                p.LastMs = atMs;
                return false;
            }
            closed = Close();
        }

        _pending = new Pending
        {
            Kind = shortcut ? GuideStepKind.Shortcut : GuideStepKind.Typing,
            StartMs = atMs,
            LastMs = atMs,
            X = x,
            Y = y,
            Hwnd = hwnd,
            Chars = shortcut ? 0 : 1,
            Keys = shortcut ? Chord(vk, mods) : "",
        };
        return true;
    }

    /// <summary>结束当前这一步（空闲超时 / 停止录制）。没有就返回 null。</summary>
    public GuideStep? Flush() => Close();

    private GuideStep? ClosedByWindowChange(int atMs, long hwnd)
    {
        if (_pending is not { } p) return null;
        // 取不到句柄时别乱切步：宁可并进当前这一步。
        if (hwnd == 0 || p.Hwnd == 0 || p.Hwnd == hwnd) return null;
        return Close();
    }

    private GuideStep? Close()
    {
        if (_pending is not { } p) return null;
        _pending = null;
        return new GuideStep
        {
            AtMs = p.StartMs,
            Kind = p.Kind,
            X = p.X,
            Y = p.Y,
            ToX = p.ToX,
            ToY = p.ToY,
            Delta = p.Delta,
            Chars = p.Chars,
            Keys = p.Keys,
        };
    }

    private static bool IsModifier(ushort vk) => vk is
        0x10 or 0x11 or 0x12 or 0x5B or 0x5C or
        0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5;

    /// <summary>
    /// 单独按一下就是「一个动作」的键（会另起一步）；普通字符算输入。
    /// <c>Backspace</c> 刻意不在里面：打字中途退格仍算那一段输入。
    /// </summary>
    private static bool IsCommandKey(ushort vk) =>
        vk is 0x0D or 0x09 or 0x1B or 0x2D or 0x2E or 0x24 or 0x23 or 0x21 or 0x22
            or 0x26 or 0x28 or 0x25 or 0x27 or 0x2C
        || vk is >= 0x70 and <= 0x87;   // F1–F24

    /// <summary>快捷键文本：<c>Ctrl+Shift+S</c>（键名走 <see cref="HotkeyChord.NameOf"/>，全项目一份）。</summary>
    private static string Chord(ushort vk, KeyMods mods)
    {
        var parts = new List<string>(4);
        if ((mods & KeyMods.Ctrl) != 0) parts.Add("Ctrl");
        if ((mods & KeyMods.Shift) != 0) parts.Add("Shift");
        if ((mods & KeyMods.Alt) != 0) parts.Add("Alt");
        if ((mods & KeyMods.Win) != 0) parts.Add("Win");
        parts.Add(HotkeyChord.NameOf(vk));
        return string.Join("+", parts);
    }
}
