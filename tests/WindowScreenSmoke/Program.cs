using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using LTools.Core.Actions;
using LTools.Views;

namespace WindowScreenSmoke;

/// <summary>
/// 窗口与屏幕事实的真机冒烟：<c>screen.captureWindow</c>（被遮挡也能截）/ <c>window.topmost</c> /
/// <c>window.find</c> 的矩形 / <c>screen.info</c> / <c>text.initials</c> / <c>system.playSound</c> /
/// <c>data.dict</c>。
/// </summary>
/// <remarks>
/// 用真记事本窗口 + 一扇洋红 WPF 盖板：截图必须截到记事本（盖板颜色不能出现在图里），
/// 尺寸必须等于 DWM 可见边界。所有断言都拿自己的 P/Invoke 读一遍，不信任单元自己的输出。
/// 跑法见 tests/README.md；输出图在 <c>%TEMP%\opencode\window-screen-smoke\</c>。
/// </remarks>
internal static class Program
{
    private static int _pass, _fail;

    private const int SwpShowwindow = 0x0040;
    private const uint WmClose = 0x0010;

    private static readonly IntPtr HwndTopmost = new(-1);

    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        SetProcessDpiAwarenessContext(new IntPtr(-4));   // PerMonitorV2：与产品同一套物理像素

        if (args.Length >= 7 && args[0] == "--color-window")
            return ColorWindow(args);

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        int code = 1;
        app.Startup += (_, _) =>
        {
            try { code = Run(); }
            catch (Exception ex) { Console.Error.WriteLine(ex); code = 1; }
            app.Shutdown(code);
        };
        app.Run();
        return code;
    }

    /// <summary>
    /// 子进程模式：在指定物理矩形里显示一块纯色窗口（取色的「已知颜色」来自另一个进程，
    /// 免得 <c>TransientMinimize</c> 把它一起收起来），写一个 ready 文件后一直开着。
    /// </summary>
    private static int ColorWindow(string[] args)
    {
        int x = int.Parse(args[1]), y = int.Parse(args[2]);
        int w = int.Parse(args[3]), h = int.Parse(args[4]);
        string hex = args[5];
        string ready = args[6];

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += (_, _) =>
        {
            System.Windows.Media.Color color = (System.Windows.Media.Color)
                System.Windows.Media.ColorConverter.ConvertFromString(hex);
            var window = new Window
            {
                Title = "WindowScreenSmoke 取色块",
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Topmost = true,
                Background = new SolidColorBrush(color),
            };
            window.Show();
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            SetWindowPos(hwnd, HwndTopmost, x, y, w, h, SwpShowwindow);
            File.WriteAllText(ready, "ready");
        };
        app.Run();
        return 0;
    }

    private static int Run()
    {
        string root = Path.Combine(Path.GetTempPath(), "opencode", "window-screen-smoke");
        Directory.CreateDirectory(root);

        string stem = "ltools-window-" + Guid.NewGuid().ToString("N")[..8];
        string textFile = Path.Combine(root, stem + ".txt");
        File.WriteAllText(textFile, "LTools WindowScreenSmoke\n" + new string('x', 400));

        IntPtr hwnd = IntPtr.Zero;
        Window? cover = null;
        Window? block = null;
        Process? colorChild = null;
        try
        {
            Process.Start(new ProcessStartInfo("notepad.exe", $"\"{textFile}\"") { UseShellExecute = true });
            ActionRunResult find = WaitForWindow(stem, 12_000)!;
            bool windowFound = find.Ok && find.Variables["found"].AsBool();
            Check(windowFound, windowFound ? "找到记事本窗口" : "找不到记事本窗口：" + (find.Error ?? "超时"));

            if (!windowFound)
            {
                Console.WriteLine("提示：找不到记事本窗口时，这台机器上的记事本可能被改成别的标题 / 入口。");
                return _fail == 0 ? 0 : 1;
            }

            hwnd = (IntPtr)(long)find.Variables["handle"].AsNumber();
            RECT visible = VisibleBounds(hwnd);
            Console.WriteLine($"记事本：handle={hwnd} 可见边界={visible.Left},{visible.Top} {visible.Width}×{visible.Height}");

            // —— window.find 的新矩形输出 ——
            CheckInt(find.Variables, "x", visible.Left, "window.find.x = DWM 可见边界");
            CheckInt(find.Variables, "y", visible.Top, "window.find.y = DWM 可见边界");
            CheckInt(find.Variables, "width", visible.Width, "window.find.width = DWM 可见边界");
            CheckInt(find.Variables, "height", visible.Height, "window.find.height = DWM 可见边界");

            // —— window.topmost ——
            ActionRunResult on = RunUnit("window.topmost",
                ("title", StepArg.FromText(stem)), ("topmost", StepArg.FromBool(true)));
            Check(on.Ok, "window.topmost 置顶成功：" + on.Error);
            Check(on.Ok && on.Variables["topmost"].AsBool(), "window.topmost 输出 true");
            Check(IsTopmost(hwnd), "GetWindowLong(WS_EX_TOPMOST) 读回 true");

            ActionRunResult off = RunUnit("window.topmost",
                ("title", StepArg.FromText(stem)), ("topmost", StepArg.FromBool(false)));
            Check(off.Ok, "window.topmost 取消置顶成功：" + off.Error);
            Check(off.Ok && !off.Variables["topmost"].AsBool(), "window.topmost 输出 false");
            Check(!IsTopmost(hwnd), "GetWindowLong(WS_EX_TOPMOST) 读回 false");

            // —— 用一扇洋红窗口盖住记事本 ——
            cover = new Window
            {
                Title = "WindowScreenSmoke 盖板",
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Topmost = true,
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(255, 0, 255)),
                Content = new System.Windows.Controls.TextBlock
                {
                    Text = "覆盖层",
                    Foreground = System.Windows.Media.Brushes.White,
                    FontSize = 32,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            cover.Show();
            cover.UpdateLayout();
            IntPtr coverHwnd = new WindowInteropHelper(cover).Handle;
            SetWindowPos(coverHwnd, HwndTopmost, visible.Left, visible.Top,
                visible.Width, visible.Height, SwpShowwindow);
            Pump(200);

            var center = new POINT { X = visible.Left + visible.Width / 2, Y = visible.Top + visible.Height / 2 };
            IntPtr under = GetAncestor(WindowFromPoint(center), 2);
            Check(IsWindowVisible(hwnd), "记事本仍然可见（只是被盖住）");
            Check(under == coverHwnd, $"盖板真的在记事本上面（命中 {under}，盖板 {coverHwnd}）");

            // —— screen.captureWindow ——
            string shotPath = Path.Combine(root, "notepad-covered.png");
            if (File.Exists(shotPath)) File.Delete(shotPath);
            ActionRunResult capture = RunUnit("screen.captureWindow",
                ("title", StepArg.FromText(stem)), ("target", StepArg.FromText(shotPath)),
                ("delayMs", StepArg.FromNumber(150)));
            Check(capture.Ok, "screen.captureWindow 成功：" + capture.Error);
            Check(capture.Ok && capture.Variables["saved"].AsBool(), "screen.captureWindow.saved = true");
            Check(capture.Ok &&
                  string.Equals(capture.Variables["path"].AsText(), shotPath, StringComparison.OrdinalIgnoreCase),
                "screen.captureWindow.path = 指定路径：" +
                (capture.Ok ? capture.Variables["path"].AsText() : capture.Error));

            if (capture.Ok)
            {
                Value bounds = capture.Variables["bounds"];
                CheckInt(bounds, "x", visible.Left, "captureWindow.bounds.x = DWM 可见边界");
                CheckInt(bounds, "y", visible.Top, "captureWindow.bounds.y = DWM 可见边界");
                CheckInt(bounds, "w", visible.Width, "captureWindow.bounds.w = DWM 可见边界");
                CheckInt(bounds, "h", visible.Height, "captureWindow.bounds.h = DWM 可见边界");
            }

            Check(File.Exists(shotPath), "截图文件真的写出来了：" + shotPath);
            if (File.Exists(shotPath))
            {
                using var shot = new Bitmap(shotPath);
                Check(shot.Width == visible.Width && shot.Height == visible.Height,
                    $"图片尺寸 = 可见边界（{shot.Width}×{shot.Height} vs {visible.Width}×{visible.Height}）");

                var colors = new HashSet<int>();
                int sampled = 0, opaque = 0;
                for (int y = 0; y < shot.Height; y += Math.Max(1, shot.Height / 30))
                for (int x = 0; x < shot.Width; x += Math.Max(1, shot.Width / 30))
                {
                    System.Drawing.Color pixel = shot.GetPixel(x, y);
                    colors.Add(pixel.ToArgb());
                    sampled++;
                    if (pixel.A == 255) opaque++;
                }

                System.Drawing.Color middle = shot.GetPixel(shot.Width / 2, shot.Height / 2);
                bool magenta = middle.R > 240 && middle.G < 60 && middle.B > 240;
                Check(colors.Count >= 3, $"截图不是纯色 / 全黑（取样 {colors.Count} 种颜色）");
                Check(opaque == sampled, $"截图不是全透明（{opaque}/{sampled} 不透明）");
                Check(!magenta, $"截到的是被盖住的记事本，不是洋红盖板（中心 {middle.R},{middle.G},{middle.B}）");
                Console.WriteLine($"截图：{shotPath}（{shot.Width}×{shot.Height}，中心 {middle.R},{middle.G},{middle.B}，" +
                                  $"取样 {colors.Count} 色）");
            }

            cover.Close();
            cover = null;
            Pump(100);

            // —— screen.findColor：一扇 32×32 洋红窗口，按区域取色 ——
            block = new Window
            {
                Title = "WindowScreenSmoke 色块",
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Topmost = true,
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(255, 0, 255)),
            };
            block.Show();
            block.UpdateLayout();
            IntPtr blockHwnd = new WindowInteropHelper(block).Handle;
            SetWindowPos(blockHwnd, HwndTopmost, 40, 40, 32, 32, SwpShowwindow);
            Pump(300);

            RECT blockRect = VisibleBounds(blockHwnd);
            Console.WriteLine($"色块：{blockRect.Left},{blockRect.Top} {blockRect.Width}×{blockRect.Height}");

            static (string Key, StepArg Value)[] BlockArgs(RECT rect, string color, int step) => new[]
            {
                ("color", StepArg.FromText(color)),
                ("tolerance", StepArg.FromNumber(0)),
                ("x", StepArg.FromNumber(rect.Left)), ("y", StepArg.FromNumber(rect.Top)),
                ("width", StepArg.FromNumber(rect.Width)), ("height", StepArg.FromNumber(rect.Height)),
                ("step", StepArg.FromNumber(step)),
            };

            ActionRunResult one = RunUnit("screen.findColor", BlockArgs(blockRect, "#FF00FF", 1));
            Check(one.Ok, "screen.findColor 找洋红成功：" + one.Error);
            if (one.Ok)
            {
                int hitX = (int)one.Variables["x"].AsNumber();
                int hitY = (int)one.Variables["y"].AsNumber();
                Check(hitX >= blockRect.Left && hitX < blockRect.Right &&
                      hitY >= blockRect.Top && hitY < blockRect.Bottom,
                    $"第一个命中点落在色块内（{hitX},{hitY}）");
                int expected = blockRect.Width * blockRect.Height;
                Check(Math.Abs(one.Variables["count"].AsNumber() - expected) < 0.5,
                    $"step=1 的命中点数 = {expected}（实际 {one.Variables["count"].AsNumber()}）");
            }

            ActionRunResult four = RunUnit("screen.findColor", BlockArgs(blockRect, "FF00FF", 4));
            Check(four.Ok, "screen.findColor（step=4）成功：" + four.Error);
            if (four.Ok)
            {
                int expected = ((blockRect.Width + 3) / 4) * ((blockRect.Height + 3) / 4);
                Check(Math.Abs(four.Variables["count"].AsNumber() - expected) < 0.5,
                    $"step=4 的命中点数 = {expected}（实际 {four.Variables["count"].AsNumber()}）");
            }

            ActionRunResult absent = RunUnit("screen.findColor", BlockArgs(blockRect, "#123456", 1));
            Check(!absent.Ok && absent.ErrorKind == ActionErrorKind.notFound,
                $"找不到颜色是 notFound（实际 {absent.ErrorKind}）：{absent.Error}");

            block.Close();
            block = null;
            Pump(100);

            // —— screen.info ——
            ActionRunResult info = RunUnit("screen.info");
            Check(info.Ok, "screen.info 成功：" + info.Error);
            if (info.Ok)
            {
                IReadOnlyList<Value> list = info.Variables["list"].AsList();
                Check(list.Count >= 1, $"至少 1 块显示器（{list.Count}）");
                Check(Math.Abs(info.Variables["count"].AsNumber() - list.Count) < 0.5, "screen.info.count = 列表长度");
                int primary = 0;
                foreach (Value item in list)
                {
                    Check(item.Members["width"].AsNumber() > 0 && item.Members["height"].AsNumber() > 0,
                        $"显示器 {item.Members["index"].AsText()} 宽高 > 0");
                    Check(item.Members["dpi"].AsNumber() > 0, $"显示器 {item.Members["index"].AsText()} DPI > 0");
                    Check(item.Members["workWidth"].AsNumber() > 0, $"显示器 {item.Members["index"].AsText()} 工作区宽 > 0");
                    if (item.Members["primary"].AsBool()) primary++;
                }

                Check(primary == 1, $"主屏恰好 1 块（{primary}）");
                CheckInt(list[0].Members, "index", 1, "screen.info 序号从 1 起");
                Console.WriteLine("显示器：" + string.Join("；", list.Select(item =>
                    $"{item.Members["index"].AsText()}{(item.Members["primary"].AsBool() ? " 主" : "")} " +
                    $"{item.Members["width"].AsText()}×{item.Members["height"].AsText()} @ {item.Members["dpi"].AsText()} DPI")));
            }

            // —— text.initials ——
            CheckText("中华人民共和国", "zhrmghg");
            CheckText("计算器", "jsq");
            CheckText("打开 Chrome 2!", "dkChrome2");

            // —— data.dict → data.jsonEncode ——
            ActionRunResult dict = RunUnit("data.dict",
                ("text", StepArg.FromText("a=1\nname=表\nlink=x=y\n")));
            Check(dict.Ok, "data.dict 成功：" + dict.Error);
            if (dict.Ok)
            {
                Check(dict.Variables["count"].AsNumber() == 3, "data.dict 计数 3");
                ActionRunResult json = RunUnit("data.jsonEncode",
                    ("value", StepArg.FromValue(dict.Variables["value"])));
                Check(json.Ok && json.Variables["text"].AsText() == "{\"a\":\"1\",\"name\":\"表\",\"link\":\"x=y\"}",
                    "data.dict → data.jsonEncode：" + (json.Ok ? json.Variables["text"].AsText() : json.Error));
            }

            // —— system.playSound ——
            ActionRunResult missing = RunUnit("system.playSound",
                ("sound", StepArg.FromText(Path.Combine(root, "no-such.wav"))));
            Check(!missing.Ok && missing.ErrorKind == ActionErrorKind.notFound,
                "system.playSound 文件不存在 → notFound");

            string wav = Path.Combine(root, "silence.wav");
            WriteSilentWav(wav);
            ActionRunResult played = RunUnit("system.playSound", ("sound", StepArg.FromText(wav)));
            Check(played.Ok && played.Variables["played"].AsBool(), "system.playSound 播放存在的 wav：" + played.Error);
            ActionRunResult named = RunUnit("system.playSound", ("sound", StepArg.FromText("beep")));
            Check(named.Ok && named.Variables["played"].AsBool(), "system.playSound 播放系统声音 beep：" + named.Error);

            Console.WriteLine("提示：无法用断言确认「真的听见了声音」，这里只验证播放请求被接受。");

            // —— screen.pickColor：另一进程里的已知色块 + 程序化点击 / 右键取消 ——
            string ready = Path.Combine(root, "pickcolor-ready.txt");
            if (File.Exists(ready)) File.Delete(ready);
            string self = Process.GetCurrentProcess().MainModule?.FileName ?? "WindowScreenSmoke.exe";
            colorChild = Process.Start(new ProcessStartInfo(self,
                $"--color-window 100 100 240 160 #3366CC \"{ready}\"") { UseShellExecute = false });
            for (int i = 0; i < 300 && !File.Exists(ready); i++) Pump(50);
            bool colorReady = File.Exists(ready);
            Check(colorReady, "取色色块子进程已就绪");
            Pump(200);

            const int colorX = 220, colorY = 180;
            if (colorReady)
            {
                SetCursorPos(colorX, colorY);
                Pump(100);

                ActionRunResult reference = RunUnit("screen.pixel",
                    ("x", StepArg.FromNumber(colorX)), ("y", StepArg.FromNumber(colorY)));
                Check(reference.Ok, "取色前先读一次参考像素：" + reference.Error);
                string expectedColor = reference.Ok ? reference.Variables["color"].AsText() : "";

                string overlayShot = Path.Combine(root, "pickcolor-overlay.png");
                ActionRunResult picked = RunWithOverlay("screen.pickColor", colorX, colorY, overlayShot, confirm: true);
                Check(picked.Ok, "screen.pickColor 真跑成功：" + picked.Error);
                Check(picked.Ok && picked.Variables["found"].AsBool(), "取色时 found = true");
                Check(!string.IsNullOrEmpty(expectedColor) &&
                      string.Equals(picked.Variables["color"].AsText(), expectedColor, StringComparison.OrdinalIgnoreCase),
                    $"取到的颜色 = 该点像素（{picked.Variables["color"].AsText()} vs {expectedColor}）");
                Check(Math.Abs(picked.Variables["x"].AsNumber() - colorX) <= 2 &&
                      Math.Abs(picked.Variables["y"].AsNumber() - colorY) <= 2,
                    $"取色坐标在点击位置 ±2px（{picked.Variables["x"].AsNumber()},{picked.Variables["y"].AsNumber()}）");
                Check(File.Exists(overlayShot), "取色遮罩截图写出了：" + overlayShot);

                ActionRunResult cancelled = RunWithOverlay("screen.pickColor", colorX, colorY, null, confirm: false);
                Check(cancelled.Ok, "取消取色不算失败：" + cancelled.Error);
                Check(!cancelled.Variables["found"].AsBool(), "取消取色 found = false");
                Check(cancelled.Variables["color"].AsText().Length == 0, "取消取色 color 为空串");

                ActionRunResult pointCancelled = RunWithOverlay("screen.pickPoint", colorX, colorY, null, confirm: false);
                Check(pointCancelled.Ok, "取消取点不算失败：" + pointCancelled.Error);
                Check(!pointCancelled.Variables["found"].AsBool(), "取消取点 found = false");
                Check(cancelled.Ok == pointCancelled.Ok &&
                      cancelled.Variables["found"].AsBool() == pointCancelled.Variables["found"].AsBool(),
                    "取色与取点的取消路径同性质（都不失败、found=false）");
            }
        }
        finally
        {
            cover?.Close();
            block?.Close();
            try { colorChild?.Kill(); } catch { /* 已经退出 */ }
            CloseNotepad(hwnd, stem);
            try { File.Delete(textFile); } catch { /* 记事本可能还占着 */ }
        }

        Console.WriteLine($"通过 {_pass} / 失败 {_fail}");
        return _fail == 0 ? 0 : 1;
    }

    private static ActionRunResult? WaitForWindow(string stem, int timeoutMs)
    {
        long started = Environment.TickCount64;
        ActionRunResult? last = null;
        while (Environment.TickCount64 - started < timeoutMs)
        {
            last = RunUnit("window.find",
                ("title", StepArg.FromText(stem)), ("exe", StepArg.FromText("notepad")));
            if (last.Ok && last.Variables["found"].AsBool()) return last;
            Thread.Sleep(300);
        }

        return last;
    }

    private static void CheckText(string text, string expected)
    {
        ActionRunResult result = RunUnit("text.initials", ("text", StepArg.FromText(text)));
        string actual = result.Ok ? result.Variables["initials"].AsText() : "<失败：" + result.Error + ">";
        Check(result.Ok && actual == expected, $"text.initials(\"{text}\") = {actual}（期望 {expected}）");
    }

    private static ActionRunResult RunUnit(string key, params (string Key, StepArg Value)[] args)
    {
        IStepUnit unit = StepRegistry.Default.Get(key);
        Step step = Step.Of(key);
        foreach (var (argKey, value) in args) step.In[argKey] = value;
        foreach (OutputSpec output in unit.Spec.Outputs) step.Out[output.Key] = output.Key;

        var program = new ActionProgram { Name = key };
        program.Steps.Add(step);
        return new ActionEngine().Run(program);
    }

    /// <summary>
    /// 跑到遮罩类单元上：单元在后台线程里弹遮罩（本进程本地兜底），另起一个点击线程——
    /// 遮罩是模态 ShowDialog，主线程泵消息时会一直卡在它里面，只有另一个线程能在遮罩开着时点它。
    /// 查到遮罩后等它 Loaded，把光标钉在 <paramref name="x"/> / <paramref name="y"/> 再点。
    /// </summary>
    private static ActionRunResult RunWithOverlay(string unit, int x, int y, string? shotPath, bool confirm)
    {
        Task<ActionRunResult> task = Task.Run(() => RunUnit(unit));
        var clicker = new Thread(() =>
        {
            long started = Environment.TickCount64;
            while (!task.IsCompleted && Environment.TickCount64 - started < 20_000)
            {
                Thread.Sleep(100);
                bool open;
                try
                {
                    open = Application.Current?.Dispatcher.Invoke(OverlayOpen) == true;
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[clicker] " + ex.GetType().Name + "：" + ex.Message);
                    return;
                }

                if (!open) continue;

                Thread.Sleep(300);                      // 等 Loaded 里的 PinToMonitor / 十字准线
                if (shotPath != null) ShootVirtual(shotPath);

                // 多试几下：注入点击在「窗口刚显示、还没拿到前台」的那一拍可能被吞掉。
                for (int n = 0; n < 3 && !task.IsCompleted; n++)
                {
                    SetCursorPos(x, y);
                    Thread.Sleep(80);
                    GetCursorPos(out var at);
                    Console.WriteLine($"click at {at.X},{at.Y}");
                    Click(confirm);                     // 左键确认取点，右键取消
                    Thread.Sleep(400);
                }
                return;
            }
        })
        { IsBackground = true };

        clicker.Start();
        long waited = Environment.TickCount64;
        while (!task.IsCompleted && Environment.TickCount64 - waited < 25_000) Pump(80);

        if (!task.IsCompleted) throw new TimeoutException($"{unit} 的遮罩没有在 20 秒内结束");
        return task.Result;
    }

    /// <summary>取点 / 取色遮罩在本进程里弹出来了吗。</summary>
    private static bool OverlayOpen() =>
        Application.Current?.Windows.OfType<ScreenPickerWindow>().Any() == true;

    private static void Click(bool confirm)
    {
        uint down = confirm ? MouseLeftDown : MouseRightDown;
        uint up = confirm ? MouseLeftUp : MouseRightUp;
        mouse_event(down, 0, 0, 0, IntPtr.Zero);
        Thread.Sleep(40);
        mouse_event(up, 0, 0, 0, IntPtr.Zero);
        Thread.Sleep(40);
    }

    /// <summary>把整个虚拟桌面截下来（遮罩开着的时候 = 冻结画面 + 遮罩本身）。</summary>
    private static void ShootVirtual(string path)
    {
        int left = GetSystemMetrics(76);    // SM_XVIRTUALSCREEN
        int top = GetSystemMetrics(77);     // SM_YVIRTUALSCREEN
        int width = Math.Max(1, GetSystemMetrics(78));
        int height = Math.Max(1, GetSystemMetrics(79));
        using var bitmap = new Bitmap(width, height);
        using (Graphics graphics = Graphics.FromImage(bitmap))
            graphics.CopyFromScreen(left, top, 0, 0, new System.Drawing.Size(width, height));
        bitmap.Save(path, ImageFormat.Png);
    }

    private static void CheckInt(IReadOnlyDictionary<string, Value> values, string key, int expected, string what)
    {
        double actual = values[key].AsNumber();
        Check(Math.Abs(actual - expected) <= 1, $"{what}（{actual} vs {expected}，±1px）");
    }

    private static void CheckInt(Value value, string key, int expected, string what) =>
        CheckInt(value.Members, key, expected, what);

    private static void Check(bool ok, string message)
    {
        if (ok) { _pass++; Console.WriteLine("  ok  " + message); }
        else { _fail++; Console.WriteLine("FAIL  " + message); }
    }

    private static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(milliseconds), DispatcherPriority.Background,
            (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
    }

    private static void CloseNotepad(IntPtr hwnd, string stem)
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return;

        PostMessage(hwnd, WmClose, IntPtr.Zero, IntPtr.Zero);
        for (int i = 0; i < 10 && IsWindow(hwnd); i++) Thread.Sleep(150);

        if (!IsWindow(hwnd))
        {
            Console.WriteLine("记事本已关闭。");
            return;
        }

        // 关不掉才按窗口标题确认是我们开的那个，再结束它的进程（不碰用户别的记事本）。
        string title = WindowTitle(hwnd);
        if (!title.Contains(stem, StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine("记事本标题已变，留给你自己处理：" + title);
            return;
        }

        GetWindowThreadProcessId(hwnd, out uint pid);
        try
        {
            if (pid != 0) Process.GetProcessById((int)pid).Kill(entireProcessTree: true);
            Console.WriteLine("记事本 WM_CLOSE 没关掉，已结束进程 " + pid);
        }
        catch (Exception ex) { Console.WriteLine("结束记事本失败：" + ex.Message); }
    }

    private static void WriteSilentWav(string path)
    {
        const int rate = 8000;
        const int samples = rate;             // 1 秒静音
        int dataLength = samples * 2;

        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var writer = new BinaryWriter(stream);
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36 + dataLength);
        writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
        writer.Write(16);
        writer.Write((short)1);              // PCM
        writer.Write((short)1);              // 单声道
        writer.Write(rate);
        writer.Write(rate * 2);              // 字节率
        writer.Write((short)2);              // 块对齐
        writer.Write((short)16);             // 位深
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(dataLength);
        for (int i = 0; i < samples; i++) writer.Write((short)0);
    }

    // ============ Win32 ============

    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    private struct POINT
    {
        public int X;
        public int Y;
    }

    private static RECT VisibleBounds(IntPtr hwnd)
    {
        if (DwmGetWindowAttribute(hwnd, 9, out RECT dwm, Marshal.SizeOf<RECT>()) == 0 &&
            dwm.Width > 0 && dwm.Height > 0)
            return dwm;

        return GetWindowRect(hwnd, out RECT rect) ? rect : default;
    }

    private static bool IsTopmost(IntPtr hwnd) =>
        (GetWindowLongPtr(hwnd, -20).ToInt64() & 0x8) != 0;

    private static string WindowTitle(IntPtr hwnd)
    {
        var sb = new StringBuilder(512);
        GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    [DllImport("user32.dll")]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr context);

    private const uint MouseLeftDown = 0x0002;
    private const uint MouseLeftUp = 0x0004;
    private const uint MouseRightDown = 0x0008;
    private const uint MouseRightUp = 0x0010;

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint flags, int dx, int dy, uint data, IntPtr extra);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out RECT rect, int size);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after,
        int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(POINT point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);
}
