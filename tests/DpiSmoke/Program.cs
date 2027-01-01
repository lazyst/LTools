using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using H.NotifyIcon;
using LTools.Config;
using LTools.Core;

namespace DpiSmoke;

/// <summary>DPI / 显示变化冒烟：清单、进程感知、隐藏待命面板显示重算、提示卡片物理落点。</summary>
internal static class Program
{
    private const BindingFlags Any =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    private static readonly Assembly Lt = typeof(PanelConfig).Assembly;
    private static int _pass, _fail;

    [STAThread]
    private static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { }

        Console.WriteLine($"自身进程 DPI 感知 = {Awareness(GetCurrentProcessId())}（期望 2）");
        _pass++;
        if (Awareness(GetCurrentProcessId()) != 2) Fail("进程未进入 PerMonitor 感知");

        CheckManifests();

        string root = Path.Combine(Path.GetTempPath(), "ltools-dpi-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        string configPath = Path.Combine(root, "LTools.json");

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/LTools;component/Themes/Modern.xaml", UriKind.Absolute),
        });
        Lt.GetType("LTools.Core.Ui", true)!.GetMethod("Initialize", Any)!.Invoke(null, new object?[] { app.Dispatcher });

        Window? panel = null;
        try
        {
            SetupTempPanel(configPath);
            panel = PanelSmoke();
            ToastSmoke();
            TrayMenuSmoke();
            app.Shutdown(0);
            return Finish();
        }
        catch (Exception ex)
        {
            Fail(ex.ToString());
            return Finish();
        }
        finally
        {
            try { panel?.Close(); } catch { }
        }
    }

    private static void SetupTempPanel(string configPath)
    {
        Type store = Lt.GetType("LTools.Features.ConfigStore", true)!;
        Type panels = Lt.GetType("LTools.Features.Panel.PanelLibrary", true)!;
        Call(store, "Initialize", new object?[] { configPath });

        var panel = (PanelConfig)Get(panels, "Current")!;
        panel.Preferences.Width = 760;
        panel.Preferences.Height = 560;
        panel.Preferences.ShowGroupTitles = true;
        Call(panels, "Save", Array.Empty<object?>());
    }

    private static Window PanelSmoke()
    {
        Type panelType = Lt.GetType("LTools.Views.SuperPanelWindow", true)!;
        var screen = CurrentScreenAtCursor(out int cx, out int cy);
        int pxW = (int)Math.Round(760 * screen.Scale);
        int pxH = (int)Math.Round(560 * screen.Scale);

        var window = (Window)Activator.CreateInstance(panelType, Any, null,
            new object?[] { null, cx, cy }, null)!;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.ShowInTaskbar = false;
        window.Show();
        Invoke(window, "ConfirmPlacement");
        Pump(160);

        RectI rect = RectOf(window);
        Check("面板首次显示：物理尺寸 = DIP×目标屏缩放", Near(rect.W, pxW, 2) && Near(rect.H, pxH, 2),
            $"期望 {pxW}×{pxH}，实际 {rect.W}×{rect.H}（scale={screen.Scale:0.###}）");
        Check("面板首次显示：整块在工作区内", Inside(rect, screen.Work));
        Check("面板首次显示：WPF 根 DPI 与所在显示器一致",
            Near(VisualTreeHelper.GetDpi(window).DpiScaleX, screen.Scale, 0.002),
            $"实际 {VisualTreeHelper.GetDpi(window).DpiScaleX:0.###} / 目标 {screen.Scale:0.###}");
        Check("面板首次显示：逻辑尺寸保持偏好 DIP", Near(window.ActualWidth, 760, 1.5) && Near(window.ActualHeight, 560, 1.5),
            $"实际 {window.ActualWidth:0.##}×{window.ActualHeight:0.##}");

        // 隐藏待命 + 模拟 DPI 变化历史：再次显示仍按实时目标显示器物理工作区钉位，不累积放大；
        // 且显示后 WPF DPI / 逻辑尺寸回到当前显示器口径（隐藏期间错过的 DPI 变化被补同步）。
        foreach (double fakeScale in new[] { 1.5, 1.25, 1.0, 2.0 })
        {
            window.Hide();
            Pump(20);
            VisualTreeHelper.SetRootDpi(window, new DpiScale(fakeScale, fakeScale));
            window.UpdateLayout();
            Pump(20);

            Invoke(window, "PlaceAtCursor", cx, cy);
            window.Show();
            Invoke(window, "ConfirmPlacement");
            Pump(80);

            RectI again = RectOf(window);
            Check($"隐藏后模拟 DPI {fakeScale:0.00} 再显示：物理尺寸不漂移",
                Near(again.W, pxW, 2) && Near(again.H, pxH, 2),
                $"期望 {pxW}×{pxH}，实际 {again.W}×{again.H}");
            Check($"隐藏后模拟 DPI {fakeScale:0.00} 再显示：位置在工作区内", Inside(again, screen.Work));
            Check($"隐藏后模拟 DPI {fakeScale:0.00} 再显示：根 DPI 同步到实时显示器",
                Near(VisualTreeHelper.GetDpi(window).DpiScaleX, screen.Scale, 0.002),
                $"实际 {VisualTreeHelper.GetDpi(window).DpiScaleX:0.###} / 目标 {screen.Scale:0.###}");
            Check($"隐藏后模拟 DPI {fakeScale:0.00} 再显示：逻辑尺寸仍是偏好 DIP",
                Near(window.ActualWidth * screen.Scale, pxW, 2) && Near(window.ActualHeight * screen.Scale, pxH, 2),
                $"实际 {window.ActualWidth:0.##}×{window.ActualHeight:0.##} DIP");
        }

        // 显示期间收到系统 DPI 消息且建议矩形被夹小（放大到 200% 时系统 max-track 把高度压小）：
        // 面板按偏好 DIP 现算恢复，不把临时夹取值当新尺寸；DPI 仍以所在显示器实时缩放为准。
        uint realDpi = (uint)Math.Round(96 * screen.Scale);
        int clampedH = Math.Max(1, pxH - 18);
        RectI beforeClamp = RectOf(window);
        SendDpiChanged(window, realDpi, new RECT
        {
            Left = beforeClamp.L, Top = beforeClamp.T, Right = beforeClamp.L + pxW, Bottom = beforeClamp.T + clampedH,
        });
        Pump(160);
        RectI restored = RectOf(window);
        Check("系统夹小建议矩形（DPI 变化）后：高度恢复偏好 DIP，不停留在夹小值",
            Near(restored.W, pxW, 2) && Near(restored.H, pxH, 2),
            $"期望 {pxW}×{pxH}，实际 {restored.W}×{restored.H}");
        Check("系统夹小后：逻辑尺寸仍是偏好 DIP",
            Near(window.ActualWidth, 760, 1.5) && Near(window.ActualHeight, 560, 1.5),
            $"实际 {window.ActualWidth:0.##}×{window.ActualHeight:0.##}");
        Check("系统夹小后：整块仍在工作区内", Inside(restored, screen.Work));

        // 显示期间收到异 DPI 消息（模拟 200% 但本机仍是当前缩放）：按实时显示器重新收敛，
        // 不留下放大后的像素尺寸 / 比例。
        uint wrongDpi = screen.Scale >= 1.75 ? 96u : 192u;
        SendDpiChanged(window, wrongDpi, new RECT
        {
            Left = restored.L, Top = restored.T,
            Right = restored.L + Math.Max(pxW, (int)Math.Round(760 * 2.0)),
            Bottom = restored.T + (int)Math.Round(560 * 2.0),
        });
        Pump(180);
        RectI synced = RectOf(window);
        Check("异 DPI 消息后：物理尺寸收敛回当前显示器缩放", Near(synced.W, pxW, 2) && Near(synced.H, pxH, 2),
            $"期望 {pxW}×{pxH}，实际 {synced.W}×{synced.H}");
        Check("异 DPI 消息后：根 DPI 回到当前显示器缩放",
            Near(VisualTreeHelper.GetDpi(window).DpiScaleX, screen.Scale, 0.002),
            $"实际 {VisualTreeHelper.GetDpi(window).DpiScaleX:0.###} / 目标 {screen.Scale:0.###}");
        Check("异 DPI 消息后：整块仍在工作区内", Inside(synced, screen.Work));

        // 用户手动拖边框改大小（WM_SIZING → 物理尺寸 → WM_EXITSIZEMOVE）：偏好 DIP 按实时缩放更新，
        // 随后 DPI 变化仍用新的偏好尺寸。
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        int userW = 640, userH = 500;
        int userPxW = (int)Math.Round(userW * screen.Scale);
        int userPxH = (int)Math.Round(userH * screen.Scale);
        SendRectMessage(hwnd, 0x0214, new RECT
        {
            Left = synced.L, Top = synced.T, Right = synced.L + userPxW, Bottom = synced.T + userPxH,
        }); // WM_SIZING
        SetWindowPos(hwnd, IntPtr.Zero, synced.L, synced.T, userPxW, userPxH, 0x0004 | 0x0010);
        Pump(60);
        SendMessage(hwnd, 0x0232, IntPtr.Zero, IntPtr.Zero); // WM_EXITSIZEMOVE
        Pump(60);
        Invoke(window, "SavePreferences");
        Type panels = Lt.GetType("LTools.Features.Panel.PanelLibrary", true)!;
        var cfg = (PanelConfig)Get(panels, "Current")!;
        Check("手动改大小后：偏好尺寸按实时缩放折回 DIP 保存",
            Near((int)Math.Round(cfg.Preferences.Width), userW, 1) &&
            Near((int)Math.Round(cfg.Preferences.Height), userH, 1),
            $"实际 {cfg.Preferences.Width:0.##}×{cfg.Preferences.Height:0.##}");
        SendDpiChanged(window, realDpi, new RECT
        {
            Left = synced.L, Top = synced.T, Right = synced.L + userPxW, Bottom = synced.T + userPxH - 12,
        });
        Pump(160);
        RectI afterUser = RectOf(window);
        Check("手动改大小后再遇 DPI 夹取：按新的偏好 DIP 恢复",
            Near(afterUser.W, userPxW, 2) && Near(afterUser.H, userPxH, 2),
            $"期望 {userPxW}×{userPxH}，实际 {afterUser.W}×{afterUser.H}");
        Check("手动改大小后再遇 DPI 夹取：整块仍在工作区内", Inside(afterUser, screen.Work));

        return window;
    }

    private static void SendDpiChanged(Window window, uint dpi, RECT suggested) =>
        SendRectMessage(new WindowInteropHelper(window).Handle, 0x02E0,
            suggested, new IntPtr((int)(dpi | (dpi << 16))));

    private static void SendRectMessage(IntPtr hwnd, uint msg, RECT rect, IntPtr wParam = default)
    {
        IntPtr ptr = Marshal.AllocHGlobal(Marshal.SizeOf<RECT>());
        try
        {
            Marshal.StructureToPtr(rect, ptr, false);
            SendMessage(hwnd, msg, wParam, ptr);
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    private static void ToastSmoke()
    {
        Type toast = Lt.GetType("LTools.Core.ToastService", true)!;
        Type kind = Lt.GetType("LTools.Core.ToastKind", true)!;
        Type pos = Lt.GetType("LTools.Core.ToastPosition", true)!;
        MethodInfo? show = toast.GetMethods(Any).FirstOrDefault(m => m.Name == "Show" && m.GetParameters().Length == 8);
        if (show == null) { Fail("找不到 ToastService.Show"); return; }

        show.Invoke(null, new object?[]
        {
            "DPI 冒烟提示", "提示", 8000,
            Enum.Parse(kind, "info"), "dpi-base", null, null, Enum.Parse(pos, "bottomRight"),
        });
        Pump(350);

        Window? toastWindow = Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsVisible && w.GetType().Name == "ToastWindow");
        if (toastWindow == null) { Fail("提示卡片窗口没出现"); return; }

        ScreenRect screen = PrimaryScreen();
        RectI rect = RectOf(toastWindow);
        int margin = (int)Math.Round(12 * screen.Scale);
        int rightGap = screen.Work.R - rect.R;
        int bottomGap = screen.Work.B - rect.B;
        Check("提示卡片：贴主屏工作区右下（物理边距 = 12×缩放）",
            Math.Abs(rightGap - margin) <= 4 && Math.Abs(bottomGap - margin) <= 4,
            $"右距 {rightGap} 下距 {bottomGap}，期望约 {margin}");

        // 回归：窗口 WPF DPI 落后 / 领先于目标屏实时 DPI（1.5 / 2.0 对 1.25）时，
        // 旧实现写 Left/Top（DIP）会被窗口 DPI 换算到屏外；物理钉位必须仍贴主屏右下工作区。
        foreach (double fakeScale in new[] { 1.5, 2.0 })
        {
            VisualTreeHelper.SetRootDpi(toastWindow, new DpiScale(fakeScale, fakeScale));
            toastWindow.UpdateLayout();
            Pump(40);
            InvokeStatic(toast, "RequestReflow");
            Pump(120);

            RectI mismatched = RectOf(toastWindow);
            int gapR = screen.Work.R - mismatched.R;
            int gapB = screen.Work.B - mismatched.B;
            Check($"Toast DPI 失配（窗口 {fakeScale:0.00} / 主屏 {screen.Scale:0.###}）：完整在工作区内",
                Inside(mismatched, screen.Work),
                $"rect=({mismatched.L},{mismatched.T},{mismatched.W},{mismatched.H}) work=({screen.Work.L},{screen.Work.T},{screen.Work.W},{screen.Work.H})");
            Check($"Toast DPI 失配（窗口 {fakeScale:0.00}）：右下边距 = 12×实时主屏缩放",
                Math.Abs(gapR - margin) <= 4 && Math.Abs(gapB - margin) <= 4,
                $"右距 {gapR} 下距 {gapB}，期望约 {margin}");
        }

        // 回归：窗口被挪到屏外后 RequestReflow 必须物理拉回工作区。
        try
        {
            IntPtr hwnd = new WindowInteropHelper(toastWindow).Handle;
            SetWindowPos(hwnd, IntPtr.Zero, screen.Work.R + 600, screen.Work.B + 600, 0, 0,
                0x0001 | 0x0004 | 0x0010); // NOSIZE | NOZORDER | NOACTIVATE
            Pump(30);
            InvokeStatic(toast, "RequestReflow");
            Pump(120);
            RectI pulled = RectOf(toastWindow);
            int gapR = screen.Work.R - pulled.R;
            int gapB = screen.Work.B - pulled.B;
            Check("Toast 被移到屏外后 RequestReflow：完整拉回主屏工作区并贴右下边距",
                Inside(pulled, screen.Work) && Math.Abs(gapR - margin) <= 4 && Math.Abs(gapB - margin) <= 4,
                $"rect=({pulled.L},{pulled.T},{pulled.W},{pulled.H}) 右距 {gapR} 下距 {gapB}");
        }
        catch (Exception ex) { Fail("Toast 屏外拉回：" + ex.Message); }

        Call(toast, "Close", new object?[] { "dpi-base" });
        Pump(180);

        // 多条同方向 Toast 堆叠：都在主屏工作区内、互不重叠、边距 / 间距按实时缩放。
        show.Invoke(null, new object?[]
        {
            "堆叠 1", "提示", 8000,
            Enum.Parse(kind, "info"), "dpi-stack-1", null, null, Enum.Parse(pos, "bottomRight"),
        });
        show.Invoke(null, new object?[]
        {
            "堆叠 2", "提示", 8000,
            Enum.Parse(kind, "info"), "dpi-stack-2", null, null, Enum.Parse(pos, "bottomRight"),
        });
        Pump(350);
        var stack = Application.Current?.Windows.OfType<Window>()
            .Where(w => w.IsVisible && w.GetType().Name == "ToastWindow")
            .Select(RectOf).OrderBy(r => r.T).ToList() ?? new List<RectI>();
        Check($"多条 Toast 堆叠：出现 2 条（实际 {stack.Count}）", stack.Count == 2);
        if (stack.Count == 2)
        {
            RectI upper = stack[0];
            RectI lower = stack[1];
            int gap = lower.T - upper.B;
            Check("多条 Toast 堆叠：两条都完整在主屏工作区内",
                Inside(upper, screen.Work) && Inside(lower, screen.Work));
            Check("多条 Toast 堆叠：两条互不重叠且间距 ≈ 8×缩放",
                gap >= -1 && Math.Abs(gap - (int)Math.Round(8 * screen.Scale)) <= 4,
                $"间距 {gap}，期望约 {Math.Round(8 * screen.Scale)}");
            Check("多条 Toast 堆叠：最新一条贴主屏工作区右下",
                Math.Abs(screen.Work.R - lower.R - margin) <= 4 &&
                Math.Abs(screen.Work.B - lower.B - margin) <= 4,
                $"右距 {screen.Work.R - lower.R} 下距 {screen.Work.B - lower.B}");
        }
        Call(toast, "Close", new object?[] { "dpi-stack-1" });
        Call(toast, "Close", new object?[] { "dpi-stack-2" });
        Pump(180);
    }

    /// <summary>
    /// 托盘菜单接管回归：真 TaskbarIcon 走库的 <c>ShowContextMenu(Point)</c>（故意传 -99999 模拟库的
    /// 过期 DpiFactor 算出的错误坐标），断言 Preview 接管后菜单在实时光标所在显示器工作区内且贴近光标。
    /// </summary>
    private static void TrayMenuSmoke()
    {
        ScreenRect screen = PrimaryScreen();
        int cursorX = screen.Work.R - 80;
        int cursorY = screen.Work.B - 80;
        GetCursorPos(out POINT old);
        Type trayMenuType = Lt.GetType("LTools.Core.TrayMenu", true)!;
        object? trayMenu = null;
        TaskbarIcon? icon = null;
        try
        {
            SetCursorPos(cursorX, cursorY);
            Pump(60);
            if (GetCursorPos(out POINT now))
            {
                cursorX = now.X;
                cursorY = now.Y;
            }

            trayMenu = Activator.CreateInstance(trayMenuType, Any, null,
                new object?[] { (Action)(() => { }), (Action)(() => { }) }, null);
            var menu = (System.Windows.Controls.ContextMenu)trayMenuType
                .GetProperty("Menu", Any)!.GetValue(trayMenu)!;
            var openAtCursor = trayMenuType.GetMethod("OpenAtCursor", Any)!;

            icon = new TaskbarIcon { ContextMenu = menu };
            icon.PreviewTrayContextMenuOpen += (_, e) =>
            {
                e.Handled = true;
                openAtCursor.Invoke(trayMenu, null);
            };

            icon.ShowContextMenu(new System.Drawing.Point(-99999, -99999));
            Pump(260);

            Check("托盘菜单接管：库 ShowContextMenu(-99999) 仍被接管打开", menu.IsOpen);
            if (menu.IsOpen)
            {
                bool ready = PresentationSource.FromVisual(menu) is HwndSource probe && probe.Handle != IntPtr.Zero;
                if (!ready)
                {
                    // 给 popup 一帧机会完成 HWND 创建。
                    Pump(120);
                }

                IntPtr hwnd = PresentationSource.FromVisual(menu) is HwndSource src ? src.Handle : IntPtr.Zero;
                Check("托盘菜单接管：popup HWND 已创建", hwnd != IntPtr.Zero);
                if (hwnd != IntPtr.Zero)
                {
                    ScreenRect atCursor = ReadScreen(MonitorFromPoint(new POINT { X = cursorX, Y = cursorY }, 2)) ?? screen;
                    RectI menuRect = RectOfHwnd(hwnd);
                    bool inside = Inside(menuRect, atCursor.Work);
                    bool nearCursor = cursorX >= menuRect.L - 4 && cursorX <= menuRect.R + 4 &&
                                      cursorY >= menuRect.T - 4 && cursorY <= menuRect.B + 4;
                    Check("托盘菜单接管：popup 物理矩形在工作区内", inside,
                        $"rect=({menuRect.L},{menuRect.T},{menuRect.W},{menuRect.H}) work=({atCursor.Work.L},{atCursor.Work.T},{atCursor.Work.W},{atCursor.Work.H})");
                    Check("托盘菜单接管：popup 贴近物理光标（错误坐标未生效）", nearCursor,
                        $"cursor=({cursorX},{cursorY}) rect=({menuRect.L},{menuRect.T},{menuRect.W},{menuRect.H})");

                    menu.IsOpen = false;
                    Pump(120);
                    Check("托盘菜单接管：菜单可正常关闭", !menu.IsOpen);
                }
                else
                {
                    try { menu.IsOpen = false; } catch { }
                }
            }
        }
        catch (Exception ex)
        {
            Fail("托盘菜单接管回归：" + ex.Message);
        }
        finally
        {
            try { icon?.Dispose(); } catch { }
            try { (trayMenu as IDisposable)?.Dispose(); } catch { }
            SetCursorPos(old.X, old.Y);
        }
    }

    private static object? InvokeStatic(Type type, string name) =>
        type.GetMethod(name, Any)!.Invoke(null, null);

    private static void CheckManifests()
    {
        string repo = FindRepo();
        foreach (string name in new[] { "UiHost.exe", "LTools.ScriptHost.exe" })
        {
            string exe = Path.Combine(repo, "bin", "Release", "net10.0-windows10.0.19041.0", name);
            if (!File.Exists(exe))
            {
                Console.WriteLine($"跳过（未构建 Release）：{name}");
                continue;
            }

            string text = Encoding.ASCII.GetString(File.ReadAllBytes(exe));
            Check($"{name} 清单：asInvoker", text.Contains("level=\"asInvoker\"", StringComparison.Ordinal)
                && !text.Contains("level=\"requireAdministrator\"", StringComparison.Ordinal));
            Check($"{name} 清单：PerMonitorV2", text.Contains("PerMonitorV2", StringComparison.Ordinal));
        }

        // UiHost 运行时 DPI 感知：由调用脚本另行用临时数据根拉起验证（这里只测清单与当前进程）。
    }

    private static ScreenRect CurrentScreenAtCursor(out int cx, out int cy)
    {
        ScreenRect primary = PrimaryScreen();
        cx = primary.Work.L + primary.Work.W / 2;
        cy = primary.Work.T + primary.Work.H / 2;

        var pt = new POINT { X = cx, Y = cy };
        IntPtr mon = MonitorFromPoint(pt, 2);
        return ReadScreen(mon) ?? primary;
    }

    private static ScreenRect PrimaryScreen()
    {
        IntPtr mon = MonitorFromPoint(new POINT { X = 0, Y = 0 }, 2);
        return ReadScreen(mon) ?? new ScreenRect(new RectI(0, 0, 1920, 1040), new RectI(0, 0, 1920, 1040), 96);
    }

    private static ScreenRect? ReadScreen(IntPtr mon)
    {
        if (mon == IntPtr.Zero) return null;
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(mon, ref mi)) return null;
        uint dpi = 96;
        try { if (GetDpiForMonitor(mon, 0, out uint x, out _) == 0 && x > 0) dpi = x; } catch { }
        return new ScreenRect(
            new RectI(mi.mon.Left, mi.mon.Top, mi.mon.Right - mi.mon.Left, mi.mon.Bottom - mi.mon.Top),
            new RectI(mi.work.Left, mi.work.Top, mi.work.Right - mi.work.Left, mi.work.Bottom - mi.work.Top),
            dpi);
    }

    private static RectI RectOf(Window w) => RectOfHwnd(new WindowInteropHelper(w).Handle);

    private static RectI RectOfHwnd(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out RECT r)) return default;
        return new RectI(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
    }

    private static bool Inside(RectI r, RectI work) =>
        r.L >= work.L - 1 && r.T >= work.T - 1 && r.R <= work.R + 1 && r.B <= work.B + 1;

    private static bool Near(int a, int b, int eps) => Math.Abs(a - b) <= eps;

    private static bool Near(double a, double b, double eps) => Math.Abs(a - b) <= eps;

    private static void Invoke(object target, string method, params object?[] args)
    {
        MethodInfo? mi = target.GetType().GetMethods(Any)
            .FirstOrDefault(m => m.Name == method && m.GetParameters().Length == args.Length);
        if (mi == null) throw new MissingMethodException(target.GetType().Name, method);
        mi.Invoke(target, args);
    }

    private static object? Call(Type type, string name, object?[] args) =>
        type.GetMethod(name, Any)!.Invoke(null, args);

    private static object? Get(Type type, string name) => type.GetProperty(name, Any)!.GetValue(null);

    private static void Pump(int ms)
    {
        var frame = new DispatcherFrame();
        var stop = new DispatcherTimer(TimeSpan.FromMilliseconds(ms), DispatcherPriority.Background,
            (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
        stop.Start();
        Dispatcher.PushFrame(frame);
        stop.Stop();
    }

    private static string FindRepo()
    {
        DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "LTools.example.json"))) return dir.FullName;
            dir = dir.Parent;
        }
        return AppContext.BaseDirectory;
    }

    private static int Awareness(int pid)
    {
        IntPtr h = OpenProcess(0x1000, false, pid);
        if (h == IntPtr.Zero) return -1;
        try { return GetProcessDpiAwareness(h, out int v) == 0 ? v : -1; }
        finally { CloseHandle(h); }
    }

    private static void Check(string name, bool ok, string? detail = null)
    {
        if (ok) { _pass++; Console.WriteLine("ok   " + name); }
        else { _fail++; Console.WriteLine("FAIL " + name + (detail == null ? "" : " · " + detail)); }
    }

    private static void Fail(string what) => Check(what, false);

    private static int Finish()
    {
        Console.WriteLine($"结果：pass={_pass} fail={_fail}");
        return _fail == 0 ? 0 : 1;
    }

    private readonly record struct RectI(int L, int T, int W, int H)
    {
        public int R => L + W;
        public int B => T + H;
    }

    private readonly record struct ScreenRect(RectI Mon, RectI Work, uint Dpi)
    {
        public double Scale => Dpi > 0 ? Dpi / 96.0 : 1.0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT mon;
        public RECT work;
        public uint dwFlags;
    }

    [DllImport("user32.dll")] private static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT pt, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO mi);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT pt);
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr mon, int type, out uint x, out uint y);
    [DllImport("shcore.dll")] private static extern int GetProcessDpiAwareness(IntPtr process, out int awareness);
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] private static extern int GetCurrentProcessId();
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
}
