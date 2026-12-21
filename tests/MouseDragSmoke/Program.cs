using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LTools.Core;
using LTools.Core.Actions;

namespace MouseDragSmoke;

/// <summary>
/// 「鼠标操作」的真注入冒烟：<c>dragTo</c>（拖动到指定坐标）必须真的从起点拖到终点，
/// <c>drag</c>（按位移）照旧走 <c>dx</c> / <c>dy</c>，目标没填 / 等于起点时明确失败。
/// </summary>
/// <remarks>
/// <para>
/// 这是**真 SendInput**：光标会被搬动、左键会真按下。为了不碰到用户的程序，
/// 测试窗口自己置顶铺一块白底，所有拖动都在这块区域里完成；结束后把光标放回原处。
/// </para>
/// <para>
/// 断言靠两路证据：① 光标最终停在目标点；② 窗口收到的 MouseDown / MouseMove / MouseUp
/// 落在起点 / 中间 / 终点上——只有「按下 → 逐渐移动 → 抬起」都发生了才算拖动成功。
/// </para>
/// </remarks>
internal static class Program
{
    private static int _pass, _fail;
    private static readonly Assembly Ltools = typeof(ActionProgram).Assembly;

    private static readonly List<P> Moves = new();
    private static P? _downAt;
    private static P? _upAt;
    private static bool _finished;

    [STAThread]
    private static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/LTools;component/Themes/Modern.xaml", UriKind.Absolute),
        });

        int code = 1;
        app.Startup += (_, _) =>
        {
            try { code = Run(); }
            catch (Exception ex) { Console.Error.WriteLine(ex); code = 1; }
            app.Shutdown(code);
        };
        app.Run();

        Console.WriteLine();
        Console.WriteLine($"通过 {_pass} · 失败 {_fail}");
        return code;
    }

    private static int Run()
    {
        GetCursorPos(out POINT origin);

        var board = new Border { Background = Brushes.White, Focusable = true };
        board.MouseMove += (_, e) =>
        {
            if (e.LeftButton == MouseButtonState.Pressed) Moves.Add(ToScreen(board, e));
        };
        board.MouseLeftButtonDown += (_, e) => _downAt = ToScreen(board, e);
        board.MouseLeftButtonUp += (_, e) => _upAt = ToScreen(board, e);

        var window = new Window
        {
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = 140,
            Top = 220,
            Width = 640,
            Height = 420,
            Topmost = true,
            ShowInTaskbar = false,
            Content = board,
        };
        window.Show();
        window.Activate();
        Pump(500);

        RECT rect = WindowRect(window);
        Check(rect.Width > 200 && rect.Height > 150, $"测试窗口摆出来了（{rect.Width}×{rect.Height}）");

        try
        {
            DragToSection(rect);
            DragByOffsetSection(rect);
            FailureSection(rect);
            PickerSection();
        }
        finally
        {
            SetCursorPos(origin.X, origin.Y);
            window.Close();
            Pump(200);
        }

        return _fail == 0 ? 0 : 1;
    }

    /// <summary>拖动到指定坐标：起点在窗口左上区域，终点在右下区域。</summary>
    private static void DragToSection(RECT rect)
    {
        Moves.Clear();
        _downAt = _upAt = null;

        P start = new(rect.Left + rect.Width / 5, rect.Top + rect.Height / 4);
        P target = new(rect.Left + rect.Width * 3 / 4, rect.Top + rect.Height * 3 / 4);

        var program = new ActionProgram { Name = "拖动到冒烟" };
        program.Steps.Add(new Step
        {
            Unit = "input.mouse",
            In =
            {
                ["operation"] = StepArg.FromText("dragTo"),
                ["x"] = StepArg.FromNumber(start.X),
                ["y"] = StepArg.FromNumber(start.Y),
                ["toX"] = StepArg.FromNumber(target.X),
                ["toY"] = StepArg.FromNumber(target.Y),
                ["button"] = StepArg.FromText("left"),
                ["steps"] = StepArg.FromNumber(12),
                ["stepMs"] = StepArg.FromNumber(12),
            },
        });

        (ActionRunResult? result, int pressed) = Run(program, 25000);

        Check(result is { Ok: true }, "「拖动到」跑完了：" + (result?.Error ?? "没有结果"));
        Check(GetCursorPos(out POINT now) && Near(new P(now.X, now.Y), target, 4),
            $"光标停在目标点 {target.X},{target.Y}（实际 {now.X},{now.Y}）");
        Check(_downAt is { } down && Near(down, start, 4), "按下发生在起点 " + start.X + "," + start.Y);
        Check(_upAt is { } up && Near(up, target, 4), "抬起发生在终点 " + target.X + "," + target.Y);
        Check(pressed >= 3, $"拖的过程中左键一直按着（采样到 {pressed} 次按下）");
        Check(Moves.Count >= 4, $"中间一路收到了鼠标移动（{Moves.Count} 次）");
        Check(!IsDown(VkLButton), "跑完后左键已松开（不会卡住按着）");
    }

    /// <summary>按位移拖动：起点 + dx / dy，终点 = 起点 + 位移。</summary>
    private static void DragByOffsetSection(RECT rect)
    {
        Moves.Clear();
        _downAt = _upAt = null;

        P start = new(rect.Left + rect.Width / 3, rect.Top + rect.Height / 3);
        int dx = rect.Width / 6, dy = rect.Height / 6;
        P target = new(start.X + dx, start.Y + dy);

        var program = new ActionProgram { Name = "拖动位移冒烟" };
        program.Steps.Add(new Step
        {
            Unit = "input.mouse",
            In =
            {
                ["operation"] = StepArg.FromText("drag"),
                ["x"] = StepArg.FromNumber(start.X),
                ["y"] = StepArg.FromNumber(start.Y),
                ["dx"] = StepArg.FromNumber(dx),
                ["dy"] = StepArg.FromNumber(dy),
                ["button"] = StepArg.FromText("left"),
                ["steps"] = StepArg.FromNumber(10),
                ["stepMs"] = StepArg.FromNumber(12),
            },
        });

        (ActionRunResult? result, _) = Run(program, 25000);

        Check(result is { Ok: true }, "「拖动」跑完了：" + (result?.Error ?? "没有结果"));
        Check(GetCursorPos(out POINT now) && Near(new P(now.X, now.Y), target, 4),
            $"按位移拖完光标在 {target.X},{target.Y}（实际 {now.X},{now.Y}）");
        Check(_downAt is { } down && Near(down, start, 4), "按住拖动：按下发生在起点");
        Check(_upAt is { } up && Near(up, target, 4), "按住拖动：抬起发生在位移终点");
        Check(!IsDown(VkLButton), "按位移拖完左键也松开了");
    }

    /// <summary>两种「填错了」的语义：缺目标坐标 / 目标就是起点，都要当场失败并说清原因。</summary>
    private static void FailureSection(RECT rect)
    {
        var missing = new ActionProgram { Name = "拖动到缺目标" };
        missing.Steps.Add(new Step
        {
            Unit = "input.mouse",
            In =
            {
                ["operation"] = StepArg.FromText("dragTo"),
                ["x"] = StepArg.FromNumber(rect.Left + 80),
                ["y"] = StepArg.FromNumber(rect.Top + 80),
            },
        });

        (ActionRunResult? bad, _) = Run(missing, 15000);
        Check(bad is { Ok: false }, "目标坐标没填时这一步失败");
        Check(bad?.Error?.Contains("拖动到") == true, "报错说清是「拖动到」缺目标：" + bad?.Error);

        int sameX = rect.Left + 120, sameY = rect.Top + 120;
        var same = new ActionProgram { Name = "拖动到原地" };
        same.Steps.Add(new Step
        {
            Unit = "input.mouse",
            In =
            {
                ["operation"] = StepArg.FromText("dragTo"),
                ["x"] = StepArg.FromNumber(sameX),
                ["y"] = StepArg.FromNumber(sameY),
                ["toX"] = StepArg.FromNumber(sameX),
                ["toY"] = StepArg.FromNumber(sameY),
            },
        });

        (ActionRunResult? sameResult, _) = Run(same, 15000);
        Check(sameResult is { Ok: false }, "目标等于起点时这一步失败");
        Check(sameResult?.Error?.Contains("目标位置与起点相同") == true,
            "报错指向「目标位置与起点相同」：" + sameResult?.Error);
    }

    /// <summary>
    /// 「屏幕拖动…」的遮罩（不弹真遮罩，直接驱动它）：按下定起点、拖动时终点跟手、松手才确认；
    /// 只单击（位移 0）不算拖动、遮罩留着让用户接着拖。坐标要从 DIP 换算成物理像素。
    /// </summary>
    private static void PickerSection()
    {
        const int shotWidth = 500, shotHeight = 400;
        var shot = new WriteableBitmap(shotWidth, shotHeight, 96, 96, PixelFormats.Bgr32, null);
        var monitor = new System.Drawing.Rectangle(0, 0, shotWidth, shotHeight);

        var picker = new LTools.Views.ScreenPickerWindow(shot, monitor, wantColor: false, hint: "", dragMode: true);
        picker.Show();
        Pump(300);

        // 窗口按显示器矩形铺满，DIP → 物理像素要按实际尺寸换算（高 DPI 下 60 DIP 不是 60 像素）。
        double k = picker.ActualWidth > 0 ? shotWidth / picker.ActualWidth : 1;
        int Expect(double dip) => (int)Math.Round(dip * k);

        Call(picker, "StartDrag", new Point(60, 50));
        Call(picker, "UpdateDrag", new Point(300, 250));

        Check(FieldOf(picker, "_dragFromImageX") is int fx && fx == Expect(60) &&
              FieldOf(picker, "_dragFromImageY") is int fy && fy == Expect(50),
            "起点就是按下的那一点（" + FieldOf(picker, "_dragFromImageX") + "," + FieldOf(picker, "_dragFromImageY") + "）");
        Check(FieldOf(picker, "_dragToImageX") is int tx && tx == Expect(300) &&
              FieldOf(picker, "_dragToImageY") is int ty && ty == Expect(250),
            "终点跟着光标（" + FieldOf(picker, "_dragToImageX") + "," + FieldOf(picker, "_dragToImageY") + "）");
        Check(!picker.Confirmed, "拖到一半还没确认（松手才算）");
        SavePng(picker, "picker-drag.png");

        Call(picker, "ConfirmDrag");
        Check(picker.Confirmed && !picker.IsVisible, "松手确认并关掉遮罩");
        Check(picker.DragFromX == Expect(60) && picker.DragToX == Expect(300) &&
              picker.DragToY == Expect(250),
            $"交出来的就是屏幕上这两个点（{picker.DragFromX},{picker.DragFromY} → {picker.DragToX},{picker.DragToY}）");

        var single = new LTools.Views.ScreenPickerWindow(shot, monitor, wantColor: false, hint: "", dragMode: true);
        single.Show();
        Pump(300);
        Call(single, "StartDrag", new Point(120, 90));
        Call(single, "UpdateDrag", new Point(120, 90));
        Call(single, "ConfirmDrag");
        Check(!single.Confirmed && single.IsVisible, "只单击不取值，遮罩留着让人接着拖");
        single.Close();
        Pump(150);
    }

    /// <summary>
    /// 跑一个动作程序（真注入），返回结果与「拖动期间左键按着」的采样次数。
    /// 用 <see cref="Dispatcher.PushFrame"/> 等它跑完：UI 线程还得继续派发鼠标消息，
    /// 测试窗口才收得到按下 / 移动 / 抬起。
    /// </summary>
    private static (ActionRunResult? Result, int Pressed) Run(ActionProgram program, int timeoutMs)
    {
        ActionRunResult? result = null;
        _finished = false;

        MethodInfo start = Ltools.GetType("LTools.Features.AutomationRunner")!
            .GetMethod("TryRunProgram", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!;

        bool accepted = (bool)start.Invoke(null, new object?[]
        {
            program.Name, program, null, null,
            new Action<ActionRunResult>(r => { result = r; _finished = true; }),
            null, RunSource.Manual, null, null, null, false, null, null,
        })!;
        if (!accepted) return (null, 0);

        int pressed = 0;
        long started = Environment.TickCount64;
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(15), DispatcherPriority.Input,
            (_, _) =>
            {
                if (IsDown(VkLButton)) pressed++;
                if (_finished || Environment.TickCount64 - started > timeoutMs) frame.Continue = false;
            }, Dispatcher.CurrentDispatcher);
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();

        Pump(120);   // 让最后一批鼠标消息跑到窗口上
        return (result, pressed);
    }

    // ============ 小工具 ============

    private readonly record struct P(int X, int Y);

    private static P ToScreen(FrameworkElement board, MouseEventArgs e)
    {
        Point p = board.PointToScreen(e.GetPosition(board));
        return new P((int)Math.Round(p.X), (int)Math.Round(p.Y));
    }

    private static bool Near(P a, P b, int tolerance)
        => Math.Abs(a.X - b.X) <= tolerance && Math.Abs(a.Y - b.Y) <= tolerance;

    private const BindingFlags Any =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

    private static void Call(object target, string name, params object?[] args) =>
        target.GetType().GetMethod(name, Any)?.Invoke(target, args);

    private static object? FieldOf(object target, string name) =>
        target.GetType().GetField(name, Any)?.GetValue(target);

    /// <summary>把窗口内容渲染成 png（人工看一眼遮罩长什么样；不参与断言）。</summary>
    private static void SavePng(Window window, string name)
    {
        if (window.Content is not FrameworkElement content) return;
        window.UpdateLayout();   // Canvas.SetLeft / Text 改动要等一次布局才画得出来
        int w = (int)Math.Ceiling(content.ActualWidth);
        int h = (int)Math.Ceiling(content.ActualHeight);
        if (w <= 0 || h <= 0) return;

        var bitmap = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(content);

        string dir = Path.Combine(Path.GetTempPath(), "opencode", "mouse-drag-smoke");
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, name);
        using FileStream stream = File.Create(file);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        encoder.Save(stream);
        Console.WriteLine("    png: " + file);
    }

    private static void Check(bool ok, string what)
    {
        if (ok) { _pass++; Console.WriteLine("  ok   " + what); }
        else { _fail++; Console.WriteLine("  FAIL " + what); }
    }

    /// <summary>跑一会儿消息泵（窗口事件、Toast 收尾都靠它）。</summary>
    private static void Pump(int ms)
    {
        long end = Environment.TickCount64 + ms;
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(20), DispatcherPriority.Background,
            (_, _) =>
            {
                if (Environment.TickCount64 >= end) frame.Continue = false;
            }, Dispatcher.CurrentDispatcher);
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
    }

    // ============ Win32 ============

    private const int VkLButton = 0x01;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
        public readonly int Width => Right - Left;
        public readonly int Height => Bottom - Top;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vk);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    private static bool IsDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    private static RECT WindowRect(Window window)
    {
        GetWindowRect(new WindowInteropHelper(window).Handle, out RECT rect);
        return rect;
    }
}
