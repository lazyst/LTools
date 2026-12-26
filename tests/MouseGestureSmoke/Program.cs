using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using LTools.Core;
using LTools.Hooks;
using LTools.Native;

namespace MouseGestureSmoke;

/// <summary>
/// 鼠标钩子来源分类的真钩子端到端冒烟：真 WH_MOUSE_LL + 真 mouse_event 注入 + 置顶白底测试窗收右键。
/// 只在自己的窗口上点右键，不动其它程序；结束时恢复光标、卸载钩子。
/// </summary>
internal static class Program
{
    private const uint RightDown = Win32.MouseeventfRightdown;
    private const uint RightUp = Win32.MouseeventfRightup;

    private static int _passed;
    private static int _failed;
    private static int _rightDown;
    private static int _rightUp;

    [STAThread]
    private static int Main()
    {
        AppState.IsSuperPanelEnabled = true;
        AppState.SuperPanelThresholdMs = 100;   // ClampThreshold 下限也是 100ms

        GetCursorPos(out POINT origin);
        HookDispatcher.Start();

        var app = new Application();
        var window = new Window
        {
            Title = "MouseGestureSmoke",
            Width = 320,
            Height = 220,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Topmost = true,
            Background = Brushes.White,
            Content = new Border { Background = Brushes.White },
        };
        window.Left = Math.Max(20, (SystemParameters.PrimaryScreenWidth - window.Width) / 2);
        window.Top = Math.Max(20, (SystemParameters.PrimaryScreenHeight - window.Height) / 2);
        window.MouseDown += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Right) Interlocked.Increment(ref _rightDown);
        };
        window.MouseUp += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Right) Interlocked.Increment(ref _rightUp);
        };

        window.Loaded += async (_, _) =>
        {
            try
            {
                await RunAsync(window);
            }
            catch (Exception ex)
            {
                Fail("未捕获异常", ex.ToString());
            }
            finally
            {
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

        await TestOwnTagLongPress();
        await TestForeignAutomationLongPress();
        await TestRemoteLongPress();
        await TestRemoteShortPressRestores();
        await TestTouchPenLongPress();
    }

    /// <summary>自身注入（Win32.InjectionTag）长按：原样到达测试窗，不被吞、不启动长按手势。</summary>
    private static async Task TestOwnTagLongPress()
    {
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
    private static async Task TestForeignAutomationLongPress()
    {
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
    private static async Task TestRemoteLongPress()
    {
        int d0 = Volatile.Read(ref _rightDown), u0 = Volatile.Read(ref _rightUp);
        mouse_event(RightDown, 0, 0, 0, IntPtr.Zero);
        await Task.Delay(360);   // 等长按计时成立、置 _suppressRButtonUp
        mouse_event(RightUp, 0, 0, 0, IntPtr.Zero);
        await Task.Delay(220);
        int d1 = Volatile.Read(ref _rightDown), u1 = Volatile.Read(ref _rightUp);

        Check(d1 - d0 == 0 && u1 - u0 == 0, "远程无标签注入长按：down/up 均被吞（超级面板手势成立）",
            $"down {d0}->{d1}, up {u0}->{u1}");
    }

    /// <summary>远程无标签注入短按：原 down/up 被吞，延迟还原一次自身标记的右键（不递归）。</summary>
    private static async Task TestRemoteShortPressRestores()
    {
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
    private static async Task TestTouchPenLongPress()
    {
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

    private static void Check(bool ok, string what, string detail)
    {
        if (ok)
        {
            _passed++;
            Console.WriteLine($"ok   {what}");
        }
        else
        {
            _failed++;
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
