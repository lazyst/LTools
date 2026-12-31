using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using LTools.Core;
using LTools.Core.Link;
using LTools.Features;
using LTools.Hooks;
using LTools.Native;

namespace MouseGestureSmoke;

/// <summary>
/// 鼠标钩子来源分类与面板鼠标弹出方式（长按右键 / 按住右键移动 / 鼠标中键）的真钩子端到端冒烟：
/// 真 WH_MOUSE_LL + 真 mouse_event 注入 + 置顶白底测试窗收右键 / 中键。
/// 只在自己的窗口上操作，不动其它程序；结束时恢复 AppState / 镜像 / 光标、卸载钩子。
/// </summary>
internal static class Program
{
    private const uint RightDown = Win32.MouseeventfRightdown;
    private const uint RightUp = Win32.MouseeventfRightup;
    private const uint MiddleDown = Win32.MouseeventfMiddledown;
    private const uint MiddleUp = Win32.MouseeventfMiddleup;
    private const uint Move = Win32.MouseeventfMove;

    private static int _passed;
    private static int _failed;
    private static int _rightDown;
    private static int _rightUp;
    private static int _middleDown;
    private static int _middleUp;
    private static HwndSourceHook? _windowHook;

    [STAThread]
    private static int Main()
    {
        AppState.IsSuperPanelEnabled = true;
        AppState.SuperPanelLongPressEnabled = true;
        AppState.SuperPanelThresholdMs = 100;   // ClampThreshold 下限也是 100ms
        AppState.SuperPanelRightDragEnabled = false;
        AppState.SuperPanelRightDragThresholdPx = 10;
        AppState.SuperPanelMiddleClickEnabled = false;

        GetCursorPos(out POINT origin);
        HookDispatcher.Start();

        var app = new Application();
        Ui.Initialize(app.Dispatcher);
        var window = new Window
        {
            Title = "MouseGestureSmoke",
            Width = 320,
            Height = 220,
            WindowStyle = System.Windows.WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Topmost = true,
            Background = Brushes.White,
            Content = new Border { Background = Brushes.White },
        };
        window.Left = Math.Max(20, (SystemParameters.PrimaryScreenWidth - window.Width) / 2);
        window.Top = Math.Max(20, (SystemParameters.PrimaryScreenHeight - window.Height) / 2);
        window.Loaded += async (_, _) =>
        {
            try
            {
                // 数窗口实际收到的原生按键消息（不经 WPF 鼠标捕获 / 焦点状态影响，更稳）
                var source = HwndSource.FromHwnd(new WindowInteropHelper(window).Handle);
                _windowHook = WndProc;
                source?.AddHook(_windowHook);
                await RunAsync(window);
            }
            catch (Exception ex)
            {
                Fail("未捕获异常", ex.ToString());
            }
            finally
            {
                if (_windowHook != null)
                    HwndSource.FromHwnd(new WindowInteropHelper(window).Handle)?.RemoveHook(_windowHook);
                SetCursorPos(origin.X, origin.Y);
                HookDispatcher.Stop();
                await Task.Delay(150);
                window.Close();
                app.Shutdown(_failed == 0 ? 0 : 1);
            }
        };

        int code = app.Run(window);
        Console.WriteLine($"鼠标手势真钩子冒烟：通过 {_passed} / 失败 {_failed}");
        return code;
    }

    private static async Task RunAsync(Window window)
    {
        window.Activate();
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        SetForegroundWindow(hwnd);

        // 把光标放到测试窗中心（Physical 像素）
        Point center = window.PointToScreen(new Point(window.ActualWidth / 2, window.ActualHeight / 2));
        SetCursorPos((int)Math.Round(center.X), (int)Math.Round(center.Y));
        await Task.Delay(150);
        if (!GetCursorPos(out POINT p) || !window.IsMouseOver)
            Console.WriteLine($"提示：光标 ({p.X},{p.Y}) 未落在测试窗内，后续以实际收到的 WPF 右键事件为准");

        bool origEnabled = AppState.IsSuperPanelEnabled;
        bool origLongPress = AppState.SuperPanelLongPressEnabled;
        int origThreshold = AppState.SuperPanelThresholdMs;
        bool origRightDrag = AppState.SuperPanelRightDragEnabled;
        int origDragPx = AppState.SuperPanelRightDragThresholdPx;
        bool origMiddle = AppState.SuperPanelMiddleClickEnabled;
        try
        {
            await TestOwnTagLongPress(window);
            await TestForeignAutomationLongPress(window);
            await TestRemoteLongPress(window);
            await TestRemoteShortPressRestores(window);
            await TestTouchPenLongPress(window);

            await TestRightDragPopup(window);
            await TestRightLongPressWithBothModes(window);
            await TestRightLongPressThenMoveStaysSingle(window);
            await TestRightDragLongHoldWithoutMoveRestores(window);
            await TestRightDragAfterThresholdMoveDoesNotTrigger(window);
            await TestRightDragShortPressRestores(window);
            await TestRightDragTouchPen(window);
            await TestRightModesOffPasses(window);
            await TestForeignAutomationRightDragPasses(window);

            await TestMiddleClickPopup(window);
            await TestMiddleClickDisabledPasses(window);
            await TestMiddleOwnOverlayPasses(window);
            await TestMiddlePinOverlayPasses(window);
            await TestMiddleBlockedPasses(window);
            await TestPanelOpenPasses(window);
        }
        finally
        {
            ResetMirrors();
            AppState.IsSuperPanelEnabled = origEnabled;
            AppState.SuperPanelLongPressEnabled = origLongPress;
            AppState.SuperPanelThresholdMs = origThreshold;
            AppState.SuperPanelRightDragEnabled = origRightDrag;
            AppState.SuperPanelRightDragThresholdPx = origDragPx;
            AppState.SuperPanelMiddleClickEnabled = origMiddle;
            MouseHook.CancelPendingGesture();
            await Task.Delay(120);
        }
    }

    private static void SetPopup(bool enabled, bool longPress, bool rightDrag, int dragPx, bool middle, int longPressMs = 100)
    {
        AppState.IsSuperPanelEnabled = enabled;
        AppState.SuperPanelLongPressEnabled = longPress;
        AppState.SuperPanelThresholdMs = longPressMs;
        AppState.SuperPanelRightDragEnabled = rightDrag;
        AppState.SuperPanelRightDragThresholdPx = dragPx;
        AppState.SuperPanelMiddleClickEnabled = middle;
    }

    private static void ResetMirrors()
    {
        HookMirror.PublishPanel(HookMirror.PanelSnapshot.Empty);
        HookMirror.PublishFloat(HookMirror.FloatSnapshot.Empty);
        LTools.Features.CapturePro.PinMenuMirror.Drop();
        HookMirror.PublishBlocked(HookMirror.BlockedSnapshot.Empty);
    }

    /// <summary>冒烟没连宿主：面板显示请求会留在这里；用对象引用数「弹了几次」。</summary>
    private static readonly FieldInfo? PendingShowField =
        typeof(LinkWorker).GetField("_pendingShow", BindingFlags.Static | BindingFlags.NonPublic);

    private static object? PendingShow() => PendingShowField?.GetValue(null);

    private static void ResetPendingShow() => PendingShowField?.SetValue(null, null);

    private static async Task<object?> WaitPendingShowAsync(int timeoutMs = 900)
    {
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < timeoutMs)
        {
            object? show = PendingShow();
            if (show != null) return show;
            await Task.Delay(15);
        }

        return PendingShow();
    }

    private static async Task PlaceCursorInWindow(Window window)
    {
        window.Activate();
        SetForegroundWindow(new WindowInteropHelper(window).Handle);
        Point center = window.PointToScreen(new Point(window.ActualWidth / 2, window.ActualHeight / 2));
        SetCursorPos((int)Math.Round(center.X), (int)Math.Round(center.Y));
        await Task.Delay(120);
    }

    private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32.WmRbuttondown) Interlocked.Increment(ref _rightDown);
        else if (msg == Win32.WmRbuttonup) Interlocked.Increment(ref _rightUp);
        else if (msg == Win32.WmMbuttondown) Interlocked.Increment(ref _middleDown);
        else if (msg == Win32.WmMbuttonup) Interlocked.Increment(ref _middleUp);
        return IntPtr.Zero;
    }

    /// <summary>自身注入（Win32.InjectionTag）长按：原样到达测试窗，不被吞、不启动长按手势。</summary>
    private static async Task TestOwnTagLongPress(Window window)
    {
        await PlaceCursorInWindow(window);
        int d0 = Volatile.Read(ref _rightDown), u0 = Volatile.Read(ref _rightUp);
        mouse_event(RightDown, 0, 0, 0, Win32.InjectionTag);
        await Task.Delay(60);
        int d1 = Volatile.Read(ref _rightDown);
        await Task.Delay(280);   // 超过 100ms 长按阈值
        mouse_event(RightUp, 0, 0, 0, Win32.InjectionTag);
        await Task.Delay(180);
        int d2 = Volatile.Read(ref _rightDown), u2 = Volatile.Read(ref _rightUp);

        Check(d1 - d0 == 1, "自身标记：按下立即到达测试窗（未被吞）", $"down {d0}->{d1}");
        Check(d2 - d0 == 1 && u2 - u0 == 1, "自身标记：长按后抬起也原样到达（不触发手势 / 不补注入）",
            $"down {d0}->{d2}, up {u0}->{u2}");
    }

    /// <summary>第三方自动化注入（非零未知 tag）长按：默认忽略，原样到达测试窗。</summary>
    private static async Task TestForeignAutomationLongPress(Window window)
    {
        await PlaceCursorInWindow(window);
        IntPtr foreignTag = unchecked((IntPtr)(long)0xDEADBEEFL);
        int d0 = Volatile.Read(ref _rightDown), u0 = Volatile.Read(ref _rightUp);
        mouse_event(RightDown, 0, 0, 0, foreignTag);
        await Task.Delay(60);
        int d1 = Volatile.Read(ref _rightDown);
        await Task.Delay(280);
        mouse_event(RightUp, 0, 0, 0, foreignTag);
        await Task.Delay(180);
        int d2 = Volatile.Read(ref _rightDown), u2 = Volatile.Read(ref _rightUp);

        Check(d1 - d0 == 1, "第三方自动化标记：按下到达测试窗（未被当用户长按吞掉）", $"down {d0}->{d1}");
        Check(d2 - d0 == 1 && u2 - u0 == 1, "第三方自动化标记：长按抬起也原样到达", $"down {d0}->{d2}, up {u0}->{u2}");
    }

    /// <summary>远程无标签注入（UU / 远程 SendInput 的预期形态）长按：down/up 都被吞，且不还原原生右键。</summary>
    private static async Task TestRemoteLongPress(Window window)
    {
        await PlaceCursorInWindow(window);
        int d0 = Volatile.Read(ref _rightDown), u0 = Volatile.Read(ref _rightUp);
        mouse_event(RightDown, 0, 0, 0, IntPtr.Zero);
        await Task.Delay(360);   // 等长按计时成立、置右键已触发
        mouse_event(RightUp, 0, 0, 0, IntPtr.Zero);
        await Task.Delay(220);
        int d1 = Volatile.Read(ref _rightDown), u1 = Volatile.Read(ref _rightUp);

        Check(d1 - d0 == 0 && u1 - u0 == 0, "远程无标签注入长按：down/up 均被吞（超级面板手势成立）",
            $"down {d0}->{d1}, up {u0}->{u1}");
    }

    /// <summary>远程无标签注入短按：原 down/up 被吞，延迟还原一次自身标记的右键（不递归）。</summary>
    private static async Task TestRemoteShortPressRestores(Window window)
    {
        await PlaceCursorInWindow(window);
        int d0 = Volatile.Read(ref _rightDown), u0 = Volatile.Read(ref _rightUp);
        mouse_event(RightDown, 0, 0, 0, IntPtr.Zero);
        mouse_event(RightUp, 0, 0, 0, IntPtr.Zero);
        await Task.Delay(320);
        int d1 = Volatile.Read(ref _rightDown), u1 = Volatile.Read(ref _rightUp);
        await Task.Delay(260);
        int d2 = Volatile.Read(ref _rightDown), u2 = Volatile.Read(ref _rightUp);

        Check(d1 - d0 == 1 && u1 - u0 == 1, "远程无标签注入短按：还原一次原生右键（down/up 各一次）",
            $"down {d0}->{d1}, up {u0}->{u1}");
        Check(d2 == d1 && u2 == u1, "远程无标签注入短按：还原注入不再触发第二次（无递归）",
            $"down {d1}->{d2}, up {u1}->{u2}");
    }

    /// <summary>触控 / 笔签名（0xFF515700）注入长按：按真实用户输入处理，down/up 都被吞。</summary>
    private static async Task TestTouchPenLongPress(Window window)
    {
        await PlaceCursorInWindow(window);
        IntPtr touch = new IntPtr(0xFF515700);   // .NET IntPtr(int) 符号扩展；分类按低 32 位比较
        int d0 = Volatile.Read(ref _rightDown), u0 = Volatile.Read(ref _rightUp);
        mouse_event(RightDown, 0, 0, 0, touch);
        await Task.Delay(360);
        mouse_event(RightUp, 0, 0, 0, touch);
        await Task.Delay(220);
        int d1 = Volatile.Read(ref _rightDown), u1 = Volatile.Read(ref _rightUp);

        Check(d1 - d0 == 0 && u1 - u0 == 0, "触控/笔签名注入长按：down/up 均被吞（按用户输入处理）",
            $"down {d0}->{d1}, up {u0}->{u1}");
    }

    /// <summary>长按阈值前按住右键快速移动过阈值：立即弹出一次并吞掉 up，不还原原生右键。</summary>
    private static async Task TestRightDragPopup(Window window)
    {
        ResetMirrors();
        ResetPendingShow();
        SetPopup(enabled: true, longPress: true, rightDrag: true, dragPx: 10, middle: false, longPressMs: 800);
        await PlaceCursorInWindow(window);
        int d0 = Volatile.Read(ref _rightDown), u0 = Volatile.Read(ref _rightUp);

        mouse_event(RightDown, 0, 0, 0, IntPtr.Zero);
        await Task.Delay(30);
        mouse_event(Move, 30, 0, 0, IntPtr.Zero);
        await Task.Delay(70);   // 远小于长按阈值 800ms：只能由移动触发
        mouse_event(RightUp, 0, 0, 0, IntPtr.Zero);
        await Task.Delay(260);  // 若未触发会走短按还原注入；这里不该出现
        int d1 = Volatile.Read(ref _rightDown), u1 = Volatile.Read(ref _rightUp);

        Check(d1 - d0 == 0 && u1 - u0 == 0, "按住右键移动过阈值：down/up 均被吞且不还原原生右键",
            $"down {d0}->{d1}, up {u0}->{u1}");
        Check(PendingShow() != null, "按住右键移动过阈值：弹出一次面板",
            PendingShow()?.ToString() ?? "(没有弹出请求)");
    }

    /// <summary>长按仍可用：两种右键方式同时开时按住不动，到点触发并吞 up（不还原）。</summary>
    private static async Task TestRightLongPressWithBothModes(Window window)
    {
        ResetMirrors();
        ResetPendingShow();
        SetPopup(enabled: true, longPress: true, rightDrag: true, dragPx: 10, middle: false, longPressMs: 100);
        await PlaceCursorInWindow(window);
        int d0 = Volatile.Read(ref _rightDown), u0 = Volatile.Read(ref _rightUp);

        mouse_event(RightDown, 0, 0, 0, IntPtr.Zero);
        await Task.Delay(300);
        mouse_event(RightUp, 0, 0, 0, IntPtr.Zero);
        await Task.Delay(220);
        int d1 = Volatile.Read(ref _rightDown), u1 = Volatile.Read(ref _rightUp);

        Check(d1 - d0 == 0 && u1 - u0 == 0, "都开时长按不动：到点触发并吞 up（长按仍可用）",
            $"down {d0}->{d1}, up {u0}->{u1}");
    }

    /// <summary>长按到点触发后继续移动：不再重复弹面板，up 仍只吞一次。</summary>
    private static async Task TestRightLongPressThenMoveStaysSingle(Window window)
    {
        ResetMirrors();
        ResetPendingShow();
        SetPopup(enabled: true, longPress: true, rightDrag: true, dragPx: 10, middle: false, longPressMs: 100);
        await PlaceCursorInWindow(window);
        int d0 = Volatile.Read(ref _rightDown), u0 = Volatile.Read(ref _rightUp);

        mouse_event(RightDown, 0, 0, 0, IntPtr.Zero);
        object? first = await WaitPendingShowAsync();
        Check(first != null, "都开：长按到点弹出一次面板", first?.ToString() ?? "(没有弹出请求)");
        await Task.Delay(40);
        mouse_event(Move, 40, 0, 0, IntPtr.Zero);
        await Task.Delay(90);
        object? afterMove = PendingShow();
        Check(first != null && ReferenceEquals(first, afterMove),
            "长按到点后再移动不重复弹面板",
            $"first={first} afterMove={afterMove}");
        mouse_event(RightUp, 0, 0, 0, IntPtr.Zero);
        await Task.Delay(260);
        object? afterUp = PendingShow();
        Check(first != null && ReferenceEquals(first, afterUp),
            "长按到点后移动再抬起仍只弹一次",
            $"first={first} afterUp={afterUp}");
        int d1 = Volatile.Read(ref _rightDown), u1 = Volatile.Read(ref _rightUp);
        Check(d1 - d0 == 0 && u1 - u0 == 0, "都开：长按到点后移动并抬起，down/up 仍被吞",
            $"down {d0}->{d1}, up {u0}->{u1}");
    }

    /// <summary>仅开右键移动：按住超过长按阈值后抬起（未触发移动）仍还原一次原生右键。</summary>
    private static async Task TestRightDragLongHoldWithoutMoveRestores(Window window)
    {
        ResetMirrors();
        ResetPendingShow();
        SetPopup(enabled: true, longPress: false, rightDrag: true, dragPx: 10, middle: false, longPressMs: 100);
        await PlaceCursorInWindow(window);
        int d0 = Volatile.Read(ref _rightDown), u0 = Volatile.Read(ref _rightUp);

        mouse_event(RightDown, 0, 0, 0, IntPtr.Zero);
        await Task.Delay(260);   // 超过阈值 100ms：长按关，不弹面板，只关闭移动时间窗
        Check(PendingShow() == null, "仅移动模式按住超阈值未移动：不弹面板",
            PendingShow()?.ToString() ?? "(null)");
        mouse_event(RightUp, 0, 0, 0, IntPtr.Zero);
        await Task.Delay(320);
        int d1 = Volatile.Read(ref _rightDown), u1 = Volatile.Read(ref _rightUp);
        await Task.Delay(220);
        int d2 = Volatile.Read(ref _rightDown), u2 = Volatile.Read(ref _rightUp);

        Check(d1 - d0 == 1 && u1 - u0 == 1, "仅移动模式超阈值后抬起：还原一次原生右键",
            $"down {d0}->{d1}, up {u0}->{u1}");
        Check(d2 == d1 && u2 == u1, "仅移动模式超阈值还原：不再递归",
            $"down {d1}->{d2}, up {u1}->{u2}");
    }

    /// <summary>仅开右键移动：超过长按阈值后再移动不触发弹出，抬起仍还原一次原生右键。</summary>
    private static async Task TestRightDragAfterThresholdMoveDoesNotTrigger(Window window)
    {
        ResetMirrors();
        ResetPendingShow();
        SetPopup(enabled: true, longPress: false, rightDrag: true, dragPx: 10, middle: false, longPressMs: 100);
        await PlaceCursorInWindow(window);
        int d0 = Volatile.Read(ref _rightDown), u0 = Volatile.Read(ref _rightUp);

        mouse_event(RightDown, 0, 0, 0, IntPtr.Zero);
        await Task.Delay(260);   // 先过阈值
        mouse_event(Move, 40, 0, 0, IntPtr.Zero);
        await Task.Delay(90);
        Check(PendingShow() == null, "仅移动模式超阈值后移动：不触发弹出",
            PendingShow()?.ToString() ?? "(null)");
        mouse_event(RightUp, 0, 0, 0, IntPtr.Zero);
        await Task.Delay(320);
        int d1 = Volatile.Read(ref _rightDown), u1 = Volatile.Read(ref _rightUp);
        await Task.Delay(220);
        int d2 = Volatile.Read(ref _rightDown), u2 = Volatile.Read(ref _rightUp);

        Check(PendingShow() == null, "仅移动模式超阈值后移动再抬起：仍没有弹出请求",
            PendingShow()?.ToString() ?? "(null)");
        Check(d1 - d0 == 1 && u1 - u0 == 1, "仅移动模式超阈值移动后抬起：还原一次原生右键",
            $"down {d0}->{d1}, up {u0}->{u1}");
        Check(d2 == d1 && u2 == u1, "仅移动模式超阈值移动还原：不再递归",
            $"down {d1}->{d2}, up {u1}->{u2}");
    }

    /// <summary>仅开按住右键移动：未过阈值的短按仍还原一次原生右键（不递归），且迟到计时不再弹。</summary>
    private static async Task TestRightDragShortPressRestores(Window window)
    {
        ResetMirrors();
        ResetPendingShow();
        SetPopup(enabled: true, longPress: false, rightDrag: true, dragPx: 10, middle: false, longPressMs: 100);
        await PlaceCursorInWindow(window);
        int d0 = Volatile.Read(ref _rightDown), u0 = Volatile.Read(ref _rightUp);

        mouse_event(RightDown, 0, 0, 0, IntPtr.Zero);
        await Task.Delay(30);
        mouse_event(Move, 4, 0, 0, IntPtr.Zero);
        await Task.Delay(30);
        mouse_event(RightUp, 0, 0, 0, IntPtr.Zero);
        await Task.Delay(320);   // 也已超过阈值 100ms：迟到计时不能再弹面板
        int d1 = Volatile.Read(ref _rightDown), u1 = Volatile.Read(ref _rightUp);
        await Task.Delay(220);
        int d2 = Volatile.Read(ref _rightDown), u2 = Volatile.Read(ref _rightUp);

        Check(d1 - d0 == 1 && u1 - u0 == 1, "仅移动模式短按（4px 未过阈值）：还原一次原生右键",
            $"down {d0}->{d1}, up {u0}->{u1}");
        Check(d2 == d1 && u2 == u1, "仅移动模式短按：还原注入不再递归",
            $"down {d1}->{d2}, up {u1}->{u2}");
        Check(PendingShow() == null, "仅移动模式短按还原后：迟到计时不再弹面板",
            PendingShow()?.ToString() ?? "(null)");
    }

    /// <summary>触控 / 笔签名按住右键移动同样按用户输入触发。</summary>
    private static async Task TestRightDragTouchPen(Window window)
    {
        ResetMirrors();
        SetPopup(enabled: true, longPress: true, rightDrag: true, dragPx: 10, middle: false, longPressMs: 800);
        await PlaceCursorInWindow(window);
        IntPtr touch = new IntPtr(0xFF515700);
        int d0 = Volatile.Read(ref _rightDown), u0 = Volatile.Read(ref _rightUp);

        mouse_event(RightDown, 0, 0, 0, touch);
        await Task.Delay(30);
        mouse_event(Move, 30, 0, 0, touch);
        await Task.Delay(70);
        mouse_event(RightUp, 0, 0, 0, touch);
        await Task.Delay(260);
        int d1 = Volatile.Read(ref _rightDown), u1 = Volatile.Read(ref _rightUp);

        Check(d1 - d0 == 0 && u1 - u0 == 0, "触控/笔签名右键移动：同样按用户输入触发并吞 up",
            $"down {d0}->{d1}, up {u0}->{u1}");
    }

    /// <summary>总开关开但两种右键方式都关：右键整组原样放行（不吞、不还原注入）。</summary>
    private static async Task TestRightModesOffPasses(Window window)
    {
        ResetMirrors();
        SetPopup(enabled: true, longPress: false, rightDrag: false, dragPx: 10, middle: false);
        await PlaceCursorInWindow(window);
        int d0 = Volatile.Read(ref _rightDown), u0 = Volatile.Read(ref _rightUp);

        mouse_event(RightDown, 0, 0, 0, IntPtr.Zero);
        await Task.Delay(40);
        mouse_event(RightUp, 0, 0, 0, IntPtr.Zero);
        await Task.Delay(220);
        int d1 = Volatile.Read(ref _rightDown), u1 = Volatile.Read(ref _rightUp);

        Check(d1 - d0 == 1 && u1 - u0 == 1, "两种右键方式都关：右键 down/up 原样到达窗口",
            $"down {d0}->{d1}, up {u0}->{u1}");
    }

    /// <summary>第三方自动化带标签注入右键移动：整体忽略，原样到达窗口。</summary>
    private static async Task TestForeignAutomationRightDragPasses(Window window)
    {
        ResetMirrors();
        SetPopup(enabled: true, longPress: true, rightDrag: true, dragPx: 10, middle: false, longPressMs: 800);
        await PlaceCursorInWindow(window);
        IntPtr foreign = unchecked((IntPtr)(long)0xDEADBEEFL);
        int d0 = Volatile.Read(ref _rightDown), u0 = Volatile.Read(ref _rightUp);

        mouse_event(RightDown, 0, 0, 0, foreign);
        await Task.Delay(30);
        mouse_event(Move, 30, 0, 0, foreign);
        await Task.Delay(60);
        mouse_event(RightUp, 0, 0, 0, foreign);
        await Task.Delay(200);
        int d1 = Volatile.Read(ref _rightDown), u1 = Volatile.Read(ref _rightUp);

        Check(d1 - d0 == 1 && u1 - u0 == 1, "第三方自动化右键移动：原样到达窗口，不触发面板",
            $"down {d0}->{d1}, up {u0}->{u1}");
    }

    /// <summary>鼠标中键按下立即弹出：down/up 成对吞掉（远程无标签 / 触控签名按用户输入处理）。</summary>
    private static async Task TestMiddleClickPopup(Window window)
    {
        ResetMirrors();
        SetPopup(enabled: true, longPress: true, rightDrag: false, dragPx: 10, middle: true);
        await PlaceCursorInWindow(window);
        int d0 = Volatile.Read(ref _middleDown), u0 = Volatile.Read(ref _middleUp);

        // 远程无标签注入（extra=0）
        mouse_event(MiddleDown, 0, 0, 0, IntPtr.Zero);
        await Task.Delay(40);
        mouse_event(MiddleUp, 0, 0, 0, IntPtr.Zero);
        await Task.Delay(160);
        int d1 = Volatile.Read(ref _middleDown), u1 = Volatile.Read(ref _middleUp);
        Check(d1 - d0 == 0 && u1 - u0 == 0, "鼠标中键（远程无标签）：down/up 成对吞掉",
            $"down {d0}->{d1}, up {u0}->{u1}");

        // 触控 / 笔签名
        IntPtr touch = new IntPtr(0xFF515700);
        mouse_event(MiddleDown, 0, 0, 0, touch);
        await Task.Delay(40);
        mouse_event(MiddleUp, 0, 0, 0, touch);
        await Task.Delay(160);
        int d2 = Volatile.Read(ref _middleDown), u2 = Volatile.Read(ref _middleUp);
        Check(d2 - d1 == 0 && u2 - u1 == 0, "鼠标中键（触控/笔签名）：down/up 成对吞掉",
            $"down {d1}->{d2}, up {u1}->{u2}");
    }

    /// <summary>中键方式关闭：中键原样到达窗口。</summary>
    private static async Task TestMiddleClickDisabledPasses(Window window)
    {
        ResetMirrors();
        SetPopup(enabled: true, longPress: true, rightDrag: false, dragPx: 10, middle: false);
        await PlaceCursorInWindow(window);
        int d0 = Volatile.Read(ref _middleDown), u0 = Volatile.Read(ref _middleUp);

        mouse_event(MiddleDown, 0, 0, 0, IntPtr.Zero);
        await Task.Delay(40);
        mouse_event(MiddleUp, 0, 0, 0, IntPtr.Zero);
        await Task.Delay(160);
        int d1 = Volatile.Read(ref _middleDown), u1 = Volatile.Read(ref _middleUp);

        Check(d1 - d0 == 1 && u1 - u0 == 1, "鼠标中键关闭：down/up 原样到达窗口",
            $"down {d0}->{d1}, up {u0}->{u1}");
    }

    /// <summary>光标在悬浮项窗口上：中键让路（不弹面板，原样到达窗口）。</summary>
    private static async Task TestMiddleOwnOverlayPasses(Window window)
    {
        ResetMirrors();
        SetPopup(enabled: true, longPress: true, rightDrag: false, dragPx: 10, middle: true);
        await PlaceCursorInWindow(window);
        Point topLeft = window.PointToScreen(new Point(0, 0));
        Point bottomRight = window.PointToScreen(new Point(window.ActualWidth, window.ActualHeight));
        HookMirror.PublishFloat(new HookMirror.FloatSnapshot
        {
            WindowRects = new[]
            {
                new HookMirror.Rect((int)topLeft.X - 10, (int)topLeft.Y - 10,
                    (int)bottomRight.X + 10, (int)bottomRight.Y + 10),
            },
        });
        int d0 = Volatile.Read(ref _middleDown), u0 = Volatile.Read(ref _middleUp);

        mouse_event(MiddleDown, 0, 0, 0, IntPtr.Zero);
        await Task.Delay(40);
        mouse_event(MiddleUp, 0, 0, 0, IntPtr.Zero);
        await Task.Delay(160);
        int d1 = Volatile.Read(ref _middleDown), u1 = Volatile.Read(ref _middleUp);

        Check(d1 - d0 == 1 && u1 - u0 == 1, "光标在悬浮项矩形内：中键让路到达窗口",
            $"down {d0}->{d1}, up {u0}->{u1}");
        HookMirror.PublishFloat(HookMirror.FloatSnapshot.Empty);
    }

    /// <summary>光标在贴图窗口 / 隐藏手柄矩形上：中键让路（宿主推来的矩形快照）。</summary>
    private static async Task TestMiddlePinOverlayPasses(Window window)
    {
        ResetMirrors();
        SetPopup(enabled: true, longPress: true, rightDrag: false, dragPx: 10, middle: true);
        await PlaceCursorInWindow(window);
        Point topLeft = window.PointToScreen(new Point(0, 0));
        Point bottomRight = window.PointToScreen(new Point(window.ActualWidth, window.ActualHeight));
        LTools.Features.CapturePro.PinMenuMirror.ApplyOverlay(new[]
        {
            (int)topLeft.X - 10, (int)topLeft.Y - 10,
            (int)bottomRight.X + 10, (int)bottomRight.Y + 10,
        });
        int d0 = Volatile.Read(ref _middleDown), u0 = Volatile.Read(ref _middleUp);

        mouse_event(MiddleDown, 0, 0, 0, IntPtr.Zero);
        await Task.Delay(40);
        mouse_event(MiddleUp, 0, 0, 0, IntPtr.Zero);
        await Task.Delay(160);
        int d1 = Volatile.Read(ref _middleDown), u1 = Volatile.Read(ref _middleUp);

        Check(d1 - d0 == 1 && u1 - u0 == 1, "光标在贴图 / 隐藏手柄矩形内：中键让路到达窗口",
            $"down {d0}->{d1}, up {u0}->{u1}");
        LTools.Features.CapturePro.PinMenuMirror.Drop();
    }

    /// <summary>禁止弹出名单命中：中键与右键都整组原样放行（不吞、不注入、不触发面板）。</summary>
    private static async Task TestMiddleBlockedPasses(Window window)
    {
        ResetMirrors();
        SetPopup(enabled: true, longPress: true, rightDrag: true, dragPx: 10, middle: true, longPressMs: 800);
        await PlaceCursorInWindow(window);
        string exe = Path.GetFileName(Environment.ProcessPath ?? "MouseGestureSmoke.exe");
        HookMirror.PublishBlocked(new HookMirror.BlockedSnapshot(new[] { exe }));

        int md0 = Volatile.Read(ref _middleDown), mu0 = Volatile.Read(ref _middleUp);
        mouse_event(MiddleDown, 0, 0, 0, IntPtr.Zero);
        await Task.Delay(40);
        mouse_event(MiddleUp, 0, 0, 0, IntPtr.Zero);
        await Task.Delay(160);
        int md1 = Volatile.Read(ref _middleDown), mu1 = Volatile.Read(ref _middleUp);
        Check(md1 - md0 == 1 && mu1 - mu0 == 1, "禁止弹出名单内：中键原样放行",
            $"down {md0}->{md1}, up {mu0}->{mu1}");

        int rd0 = Volatile.Read(ref _rightDown), ru0 = Volatile.Read(ref _rightUp);
        mouse_event(RightDown, 0, 0, 0, IntPtr.Zero);
        await Task.Delay(30);
        mouse_event(Move, 30, 0, 0, IntPtr.Zero);
        await Task.Delay(40);
        mouse_event(RightUp, 0, 0, 0, IntPtr.Zero);
        await Task.Delay(200);
        int rd1 = Volatile.Read(ref _rightDown), ru1 = Volatile.Read(ref _rightUp);
        Check(rd1 - rd0 == 1 && ru1 - ru0 == 1, "禁止弹出名单内：右键移动整组原样放行",
            $"down {rd0}->{rd1}, up {ru0}->{ru1}");
        HookMirror.PublishBlocked(HookMirror.BlockedSnapshot.Empty);
    }

    /// <summary>面板已打开：右键与中键都不被弹出逻辑拦截（交给面板 / 系统自身逻辑）。</summary>
    private static async Task TestPanelOpenPasses(Window window)
    {
        ResetMirrors();
        SetPopup(enabled: true, longPress: true, rightDrag: true, dragPx: 10, middle: true, longPressMs: 800);
        await PlaceCursorInWindow(window);
        HookMirror.PublishPanel(new HookMirror.PanelSnapshot { Open = true, Pinned = true, Hwnd = IntPtr.Zero });

        int md0 = Volatile.Read(ref _middleDown), mu0 = Volatile.Read(ref _middleUp);
        mouse_event(MiddleDown, 0, 0, 0, IntPtr.Zero);
        await Task.Delay(40);
        mouse_event(MiddleUp, 0, 0, 0, IntPtr.Zero);
        await Task.Delay(160);
        int md1 = Volatile.Read(ref _middleDown), mu1 = Volatile.Read(ref _middleUp);
        Check(md1 - md0 == 1 && mu1 - mu0 == 1, "面板已打开：中键不拦截、到达窗口",
            $"down {md0}->{md1}, up {mu0}->{mu1}");

        int rd0 = Volatile.Read(ref _rightDown), ru0 = Volatile.Read(ref _rightUp);
        mouse_event(RightDown, 0, 0, 0, IntPtr.Zero);
        await Task.Delay(30);
        mouse_event(Move, 30, 0, 0, IntPtr.Zero);
        await Task.Delay(40);
        mouse_event(RightUp, 0, 0, 0, IntPtr.Zero);
        await Task.Delay(200);
        int rd1 = Volatile.Read(ref _rightDown), ru1 = Volatile.Read(ref _rightUp);
        Check(rd1 - rd0 == 1 && ru1 - ru0 == 1, "面板已打开：右键整组不拦截、到达窗口",
            $"down {rd0}->{rd1}, up {ru0}->{ru1}");
        HookMirror.PublishPanel(HookMirror.PanelSnapshot.Empty);
    }

    private static void Check(bool ok, string what, string detail)
    {
        if (ok)
        {
            _passed++;
            Console.WriteLine($"ok   {what}");
        }
        else
        {
            Fail(what, detail);
        }
    }

    private static void Fail(string what, string detail)
    {
        _failed++;
        Console.WriteLine($"FAIL {what} —— {detail}");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint flags, uint dx, uint dy, uint data, IntPtr extra);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}
