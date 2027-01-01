using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Link;
using LTools.Core.Storage;
using LTools.Features;
using LTools.Features.CapturePro;
using LTools.Views.CapturePro;

namespace PinSmoke;

/// <summary>
/// 贴图单元（<c>ltools.pins#pin</c>）的真机冒烟：进程内同时扮演宿主与执行器，
/// 走真链路真跑动作单元，再验孤儿图回收的两条。
/// </summary>
/// <remarks>
/// <para>
/// 断言全部拿自己的 P/Invoke 读一遍：贴图窗口在不在（本进程的 <see cref="CapturePinWindow"/>）、
/// <c>GetWindowRect</c> 的尺寸对不对、截图里能不能看见这张图；不信任单元自己报的数。
/// </para>
/// <para>
/// 临时图、截图与孤儿图夹具都在 <c>%TEMP%\opencode\pin-smoke\</c>，跑完保留截图供人工核对。
/// 贴图历史写在开发数据根的 <c>pins/</c>（已 gitignore），与手工贴图同一条路径。
/// </para>
/// </remarks>
internal static class Program
{
    private static int _pass, _fail;
    private static LinkServer? _server;

    private static readonly string Out = Path.Combine(Path.GetTempPath(), "opencode", "pin-smoke");

    [STAThread]
    private static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        SetProcessDpiAwarenessContext(new IntPtr(-4));   // PerMonitorV2：与产品同一套物理像素

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/LTools;component/Themes/Modern.xaml"),
        });

        int code = 1;
        app.Startup += async (_, _) =>
        {
            try { code = await RunAsync(); }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                code = 1;
            }

            LinkWorker.Stop();
            if (_server != null) await _server.DisposeAsync();
            app.Shutdown(code);
        };
        app.Run();
        return code;
    }

    private static async Task<int> RunAsync()
    {
        Directory.CreateDirectory(Out);

        Ui.Initialize(Application.Current.Dispatcher);
        string secret = LinkToken.Ensure();
        _server = new LinkServer(LinkToken.PipeName, secret, Handle);
        _server.Start();
        LinkWorker.Start();

        await WaitUntil(() => LinkWorker.IsConnected, 8000);
        Check(LinkWorker.IsConnected, "执行器连上宿主（链路环回）");
        if (!LinkWorker.IsConnected) return _fail == 0 ? 0 : 1;

        string png = Path.Combine(Out, "pin-source.png");
        WritePng(png, 160, 90);

        // —— 指定落点 + 缩放：贴上、尺寸 = 图片像素 × 1.5、输出 = 窗口真实矩形 ——
        ActionRunResult pinned = await Task.Run(() => RunUnit("ltools.pins",
            ("operation", StepArg.FromText("pin")),
            ("path", StepArg.FromText(png)),
            ("x", StepArg.FromNumber(120)), ("y", StepArg.FromNumber(80)),
            ("scale", StepArg.FromNumber(1.5))));
        Check(pinned.Ok, "ltools.pins#pin 贴图成功：" + pinned.Error);
        Check(pinned.Ok && pinned.Variables["shown"].AsBool(), "shown = true");
        CheckNear(pinned.Variables, "x", 120, "贴图左上角 X = 请求的 120");
        CheckNear(pinned.Variables, "y", 80, "贴图左上角 Y = 请求的 80");
        CheckNear(pinned.Variables, "w", 240, "贴图宽 = 160 × 1.5");
        CheckNear(pinned.Variables, "h", 135, "贴图高 = 90 × 1.5");

        CapturePinWindow? positioned = Application.Current.Windows.OfType<CapturePinWindow>().LastOrDefault();
        Check(positioned != null, "屏幕上出现了一扇贴图窗口");
        if (positioned != null)
        {
            RECT rect = WindowRect(positioned);
            Console.WriteLine($"贴图窗口：{rect.Left},{rect.Top} {rect.Width}×{rect.Height}");
            Check(Math.Abs(rect.Width - 240) <= 1 && Math.Abs(rect.Height - 135) <= 1,
                $"窗口尺寸 = 240×135（实际 {rect.Width}×{rect.Height}）");
            Check(pinned.Ok &&
                  Math.Abs(rect.Left - pinned.Variables["x"].AsNumber()) <= 1 &&
                  Math.Abs(rect.Top - pinned.Variables["y"].AsNumber()) <= 1 &&
                  Math.Abs(rect.Width - pinned.Variables["w"].AsNumber()) <= 1 &&
                  Math.Abs(rect.Height - pinned.Variables["h"].AsNumber()) <= 1,
                "输出 = GetWindowRect 的真实矩形");

            string shot = Path.Combine(Out, "pin-positioned.png");
            Shoot(rect, shot);
            string color = "";
            bool painted = HasColor(shot, out color);
            Check(File.Exists(shot) && painted, $"屏幕上真的看得见贴图（{color}）：{shot}");
            Console.WriteLine($"贴图截图：{shot}");

            positioned.Close();
            Pump(150);
        }

        // —— 居中：不给落点，窗口在工作区内，尺寸 = 原图像素（装得下） ——
        ActionRunResult centered = await Task.Run(() => RunUnit("ltools.pins",
            ("operation", StepArg.FromText("pin")),
            ("path", StepArg.FromText(png))));
        Check(centered.Ok, "居中贴图成功：" + centered.Error);
        CapturePinWindow? middle = Application.Current.Windows.OfType<CapturePinWindow>().LastOrDefault();
        Check(middle != null, "居中时也出现贴图窗口");
        if (middle != null)
        {
            RECT rect = WindowRect(middle);
            Check(Math.Abs(rect.Width - 160) <= 2 && Math.Abs(rect.Height - 90) <= 2,
                $"居中贴图尺寸 = 160×90（实际 {rect.Width}×{rect.Height}）");
            Check(rect.Left >= 0 || rect.Right > 0, $"居中落点在屏幕上（{rect.Left},{rect.Top}）");
            middle.Close();
            Pump(150);
        }

        // —— 失败语义 ——
        ActionRunResult missing = await Task.Run(() => RunUnit("ltools.pins",
            ("operation", StepArg.FromText("pin")),
            ("path", StepArg.FromText(Path.Combine(Out, "no-such.png")))));
        Check(!missing.Ok && missing.ErrorKind == ActionErrorKind.notFound,
            $"图片不存在是 notFound（实际 {missing.ErrorKind}）：{missing.Error}");

        string text = Path.Combine(Out, "not-image.txt");
        File.WriteAllText(text, "x");
        ActionRunResult notImage = await Task.Run(() => RunUnit("ltools.pins",
            ("operation", StepArg.FromText("pin")),
            ("path", StepArg.FromText(text))));
        Check(!notImage.Ok && notImage.ErrorKind == ActionErrorKind.precondition,
            $"不是图片是 precondition（实际 {notImage.ErrorKind}）：{notImage.Error}");

        ActionRunResult halfPosition = await Task.Run(() => RunUnit("ltools.pins",
            ("operation", StepArg.FromText("pin")),
            ("path", StepArg.FromText(png)), ("x", StepArg.FromNumber(10))));
        Check(!halfPosition.Ok && halfPosition.ErrorKind == ActionErrorKind.precondition,
            $"只给 X 不给 Y 是 precondition（实际 {halfPosition.ErrorKind}）：{halfPosition.Error}");

        OrphanFacts();
        PinOcrHitFacts();
        PinDragFacts(png);
        Check(Application.Current.Windows.OfType<CapturePinWindow>().Count() == 0, "测试结束没有残留贴图窗口");

        Console.WriteLine($"通过 {_pass} / 失败 {_fail}");
        return _fail == 0 ? 0 : 1;
    }

    /// <summary>
    /// 孤儿图两条：步骤引用着 <c>files/pin.png</c> 时回收不动它；把步骤去掉之后同一张图被搬进 trash。
    /// </summary>
    private static void OrphanFacts()
    {
        string root = Path.Combine(Out, "orphan");
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);

        string anchor = Path.Combine(root, "configs", "LTools.json");
        string previous = ActionStore.Anchor;
        const string Id = "01j0pinsmokeaction00000000";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(anchor)!);
            ActionStore.Anchor = anchor;

            string files = ActionStore.FilesDir(anchor, Id);
            Directory.CreateDirectory(files);
            string image = Path.Combine(files, "pin.png");
            File.WriteAllText(image, "p");
            File.SetLastWriteTime(image, DateTime.Now.AddDays(-2));

            var pinStep = new Step { Unit = "ltools.pins" };
            pinStep.In["operation"] = StepArg.FromText("pin");
            pinStep.In["path"] = StepArg.FromText("files/pin.png");
            var pinProgram = new ActionProgram { Id = Id, Name = "贴图动作" };
            pinProgram.Steps.Add(pinStep);
            var pinDto = new ActionDto { Id = Id, Name = "贴图动作", Program = pinProgram };

            int kept = OrphanFiles.Collect(anchor, new[] { pinDto }, TimeSpan.FromDays(1));
            Check(kept == 0 && File.Exists(image), "ltools.pins#pin 引用着这张图时不回收");

            var plainProgram = new ActionProgram { Id = Id, Name = "不再贴图" };
            plainProgram.Steps.Add(new Step
            {
                Unit = "input",
                In = { ["operation"] = StepArg.FromText("cursor") },
            });
            var plainDto = new ActionDto { Id = Id, Name = "不再贴图", Program = plainProgram };

            OrphanFiles.Collect(anchor, new[] { plainDto }, TimeSpan.FromDays(1));
            Check(!File.Exists(image), "去掉 ltools.pins 引用后，图被回收（移进 trash）");
            Check(Directory.Exists(Path.Combine(ActionStore.TrashDir(anchor))), "回收走 trash 目录，不直接删");
        }
        catch (Exception ex)
        {
            Check(false, "孤儿图两条没有抛异常：" + ex);
        }
        finally
        {
            ActionStore.Anchor = previous;
        }
    }

    // ============ 基础设施 ============

    /// <summary>
    /// B4：贴图文字层在 _zoom / _scale 非 1（如 125% 屏的 0.8）时，真鼠标单击与拖动命中仍与
    /// <see cref="CaptureOcrCanvas.HitTest(Point)"/> 同源（排版计划几何）。
    /// </summary>
    private static void PinOcrHitFacts()
    {
        string png = Path.Combine(Out, "pin-ocr-source.png");
        WritePng(png, 320, 240);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.UriSource = new Uri(png);
        image.EndInit();
        image.Freeze();

        CapturePinManager.CloseAll();
        CapturePinWindow pin = CapturePinManager.Pin(image,
            new Int32Rect(200, 150, 320, 240), "screenshot", null);
        pin.OcrFixture = new RecognizeResult
        {
            Text = "First line\nSecond line\nThird line",
            Lines = new[]
            {
                new OcrLineBox { Text = "First line", Quad = TextQuad.FromRect(24, 40, 200, 28) },
                new OcrLineBox { Text = "Second line", Quad = TextQuad.FromRect(24, 90, 220, 28) },
                new OcrLineBox { Text = "Third line", Quad = TextQuad.FromRect(24, 140, 180, 28) },
            },
            Engine = "PinSmoke fixture",
            ElapsedMs = 1,
        };
        try
        {
            pin.Topmost = true;
            pin.Activate();
            SetForegroundWindow(new WindowInteropHelper(pin).Handle);
            Pump(250);
            pin.ToggleOcrMode();
            Pump(450);

            CaptureOcrCanvas canvas = pin.OcrCanvas;
            long until = Environment.TickCount64 + 3000;
            while (Environment.TickCount64 < until && (!canvas.BackfillReady || canvas.PlansPending))
                Pump(30);
            Check(pin.OcrMode && pin.OcrActive, "贴图文字层 B4：夹具识别就绪");
            Check(pin.OcrLineCount == 3 && canvas.BackfillReady && !canvas.PlansPending,
                $"贴图文字层 B4：3 行排版计划就绪（实际 {pin.OcrLineCount}）");

            double zoom = canvas.Zoom;
            if (Math.Abs(zoom - 1) < 0.001)
            {
                canvas.SetZoom(0.8);
                Pump(120);
                zoom = canvas.Zoom;
            }

            object? model = typeof(CapturePinWindow)
                .GetField("_ocrModel", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(pin);
            Check(model != null, "贴图文字层 B4：可编辑模型存在");
            if (model == null) return;

            (int Line, int Char) Caret()
            {
                int line = (int)model.GetType().GetProperty("CaretLine")!.GetValue(model)!;
                int ch = (int)model.GetType().GetProperty("CaretChar")!.GetValue(model)!;
                return (line, ch);
            }

            void ClickSource(double x, double y)
            {
                System.Windows.Point screen = canvas.PointToScreen(new System.Windows.Point(x * zoom, y * zoom));
                SetCursorPos((int)Math.Round(screen.X), (int)Math.Round(screen.Y));
                Pump(80);
                mouse_event(0x0002, 0, 0, 0, (UIntPtr)0x1234ABCD);
                Pump(35);
                mouse_event(0x0004, 0, 0, 0, (UIntPtr)0x1234ABCD);
                Pump(120);
            }

            (double X, double Y, int Line)[] targets = { (60, 54, 0), (180, 104, 1), (60, 154, 2) };
            int failures = 0;
            foreach ((double tx, double ty, int expectedLine) in targets)
            {
                var expected = canvas.HitTest(new System.Windows.Point(tx, ty));
                if (expected.Line != expectedLine) { failures++; continue; }
                Pump(560);
                ClickSource(tx, ty);
                if (Caret() != expected) failures++;
            }

            Check(failures == 0,
                $"贴图文字层 B4：zoom {zoom:0.###} 真鼠标单击三行全部命中目标（失败 {failures}）");

            var dragFrom = canvas.HitTest(new System.Windows.Point(60, 54));
            var dragTo = canvas.HitTest(new System.Windows.Point(180, 104));
            var lines = (IReadOnlyList<string>)model.GetType().GetProperty("Lines")!.GetValue(model)!;
            string expectedDrag = dragFrom.Line == dragTo.Line
                ? lines[dragFrom.Line][dragFrom.Char..dragTo.Char]
                : string.Join("\n", new[]
                {
                    lines[dragFrom.Line][dragFrom.Char..],
                    lines[dragTo.Line][..dragTo.Char],
                });
            Pump(560);
            System.Windows.Point from = canvas.PointToScreen(new System.Windows.Point(60 * zoom, 54 * zoom));
            System.Windows.Point to = canvas.PointToScreen(new System.Windows.Point(180 * zoom, 104 * zoom));
            SetCursorPos((int)Math.Round(from.X), (int)Math.Round(from.Y));
            Pump(80);
            mouse_event(0x0002, 0, 0, 0, (UIntPtr)0x1234ABCD);
            Pump(45);
            SetCursorPos((int)Math.Round(to.X), (int)Math.Round(to.Y));
            Pump(90);
            mouse_event(0x0004, 0, 0, 0, (UIntPtr)0x1234ABCD);
            Pump(140);
            Check(pin.OcrSelectionText == expectedDrag,
                $"贴图文字层 B4：zoom {zoom:0.###} 真鼠标拖动选区与命中几何一致（{pin.OcrSelectionText.Replace("\n", "/")} vs {expectedDrag.Replace("\n", "/")}）");
        }
        finally
        {
            pin.OcrFixture = null;
            CapturePinManager.CloseAll();
            Pump(150);
        }
    }

    /// <summary>
    /// 贴图物理像素拖动：成组 / 多选 / DragTo 绝对位移 / 夹边留白 / 穿透控制栏移动。
    /// 真窗口 + <c>SetWindowPos</c>，只用当前显示器（真实双屏异 DPI 跨屏仍需双屏环境手测，
    /// 跨屏位移不累积与混合 DPI 夹取由 <c>--selftest --filter screen</c> 的纯逻辑断言守住）。
    /// </summary>
    private static void PinDragFacts(string png)
    {
        const BindingFlags Inst = BindingFlags.Instance | BindingFlags.NonPublic;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.UriSource = new Uri(png);
        image.EndInit();
        image.Freeze();

        void Place(CapturePinWindow pin, double left, double top)
        {
            pin.Left = left;
            pin.Top = top;
            Pump(60);
        }

        CapturePinManager.CloseAll();
        CapturePinWindow p1 = CapturePinManager.Pin(image, new Int32Rect(200, 150, 160, 90), "screenshot", null);
        CapturePinWindow p2 = CapturePinManager.Pin(image, new Int32Rect(500, 250, 160, 90), "screenshot", null);
        try
        {
            Pump(250);
            Check(p1.IsVisible && p2.IsVisible, "物理拖动夹具：两张贴图出现");
            double scale = System.Windows.Media.VisualTreeHelper.GetDpi(p1).DpiScaleX;
            if (scale <= 0) scale = 1;
            var dragTo = typeof(CapturePinWindow).GetMethod("DragTo", Inst)!;
            var moveStartField = typeof(CapturePinWindow).GetField("_moveStartPx", Inst)!;

            // ---- 成组移动：两张按同一物理位移走，WPF Left/Top 同步成所在屏 DIP ----
            Place(p1, 100, 100);
            Place(p2, 500, 300);
            RECT g1 = WindowRect(p1), g2 = WindowRect(p2);
            int gx = (int)Math.Round(24 * scale), gy = (int)Math.Round(16 * scale);
            CapturePinManager.GroupMove = true;
            CapturePinManager.BeginMove(p1);
            CapturePinManager.MoveBy(p1, 24 * scale, 16 * scale, scale);
            RECT g1a = WindowRect(p1), g2a = WindowRect(p2);
            CapturePinManager.EndMove();
            CapturePinManager.GroupMove = false;
            Check(g1a.Left - g1.Left == gx && g1a.Top - g1.Top == gy &&
                  g2a.Left - g2.Left == gx && g2a.Top - g2.Top == gy,
                $"物理成组移动：两张位移一致（{g1a.Left - g1.Left},{g1a.Top - g1.Top} / {g2a.Left - g2.Left},{g2a.Top - g2.Top}）");
            Check(Math.Abs(p1.Left - 124) < 0.6 && Math.Abs(p2.Left - 524) < 0.6,
                $"物理成组移动：WPF Left 同步为 DIP（{p1.Left:0.#} / {p2.Left:0.#}）");

            // ---- 多选拖动：选中的两张一起走，物理位移相同 ----
            Place(p1, 100, 100);
            Place(p2, 400, 300);
            CapturePinManager.ClearSelection();
            CapturePinManager.ToggleSelect(p1);
            CapturePinManager.ToggleSelect(p2);
            RECT m1 = WindowRect(p1), m2 = WindowRect(p2);
            int mx = (int)Math.Round(30 * scale), my = (int)Math.Round(20 * scale);
            CapturePinManager.BeginMove(p1);
            CapturePinManager.MoveBy(p1, 30 * scale, 20 * scale, scale);
            RECT m1a = WindowRect(p1), m2a = WindowRect(p2);
            CapturePinManager.EndMove();
            CapturePinManager.ClearSelection();
            Check(m1a.Left - m1.Left == mx && m1a.Top - m1.Top == my &&
                  m2a.Left - m2.Left == mx && m2a.Top - m2.Top == my,
                "物理多选拖动：选中的两张同位移");

            // ---- DragTo：物理位移绝对值，回到起点精确复位（不累积） ----
            Place(p1, 300, 200);
            RECT d0 = WindowRect(p1);
            double cursorScale = PinMath.ScaleAt(new System.Windows.Point(1000, 1000));
            moveStartField.SetValue(p1, new System.Windows.Point(1000, 1000));
            CapturePinManager.BeginMove(p1);
            dragTo.Invoke(p1, new object[]
            {
                new System.Windows.Point(Math.Round(1000 + 100 * cursorScale), Math.Round(1000 + 50 * cursorScale)),
            });
            RECT d1 = WindowRect(p1);
            dragTo.Invoke(p1, new object[] { new System.Windows.Point(1000, 1000) });
            RECT d2 = WindowRect(p1);
            CapturePinManager.EndMove();
            Check(d1.Left - d0.Left == (int)Math.Round(100 * cursorScale) &&
                  d1.Top - d0.Top == (int)Math.Round(50 * cursorScale),
                $"DragTo 物理位移：右 100×缩放 / 下 50×缩放（{d1.Left - d0.Left},{d1.Top - d0.Top}）");
            Check(d2.Left == d0.Left && d2.Top == d0.Top,
                "DragTo 回到物理起点：窗口精确复位（不是累加）");

            // ---- 夹边：物理桌面右 / 下缘至少留 KeepVisible DIP（按光标屏缩放换成物理像素） ----
            Place(p1, 100, 100);
            Rect desktop = PinMath.VirtualDesktopPhysical;
            double margin = PinMath.KeepVisiblePixels(scale);
            CapturePinManager.BeginMove(p1);
            CapturePinManager.MoveBy(p1, 100000, 100000, scale);
            RECT edge = WindowRect(p1);
            CapturePinManager.EndMove();
            Check(desktop.Width > 0 &&
                  Math.Abs(edge.Left - (desktop.Right - margin)) <= 1 &&
                  Math.Abs(edge.Top - (desktop.Bottom - margin)) <= 1,
                $"物理拖动夹边：停在桌面右/下缘 − {margin:0.#}px（可见 {PinMath.KeepVisible:0} DIP）");

            // ---- 穿透控制栏：事件传物理像素，贴图按物理位移走 ----
            Place(p1, 300, 200);
            CapturePinManager.ClearSelection();
            p1.SetClickThrough(true);
            Pump(150);
            RECT c0 = WindowRect(p1);
            var ctStart = typeof(CapturePinWindow).GetMethod("OnClickThroughMoveStart", Inst)!;
            var ctMove = typeof(CapturePinWindow).GetMethod("OnClickThroughMove", Inst)!;
            var ctEnd = typeof(CapturePinWindow).GetMethod("OnClickThroughMoveEnd", Inst)!;
            double ctScale = PinMath.ScaleAt(new System.Windows.Point(c0.Left + 8, c0.Top + 8));
            ctStart.Invoke(p1, new object[] { new System.Windows.Point(500, 500) });
            ctMove.Invoke(p1, new object[]
            {
                new System.Windows.Point(Math.Round(500 + 40 * ctScale), Math.Round(500 + 20 * ctScale)),
            });
            RECT c1 = WindowRect(p1);
            ctEnd.Invoke(p1, null);
            p1.SetClickThrough(false);
            Pump(120);
            Check(c1.Left - c0.Left == (int)Math.Round(40 * ctScale) &&
                  c1.Top - c0.Top == (int)Math.Round(20 * ctScale),
                $"穿透控制栏物理拖动：位移 {c1.Left - c0.Left},{c1.Top - c0.Top}px");
        }
        finally
        {
            try { p1.SetClickThrough(false); } catch { /* 已退出 */ }
            CapturePinManager.CloseAll();
            Pump(150);
        }
    }

    private static Task<LinkMessage> Handle(LinkChannel channel, LinkMessage request) =>
        PinHost.TryHandleAsync(request)
        ?? Task.FromResult(LinkMessage.Response(request, error: "未知请求"));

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

    private static async Task WaitUntil(Func<bool> condition, int timeoutMs)
    {
        long started = Environment.TickCount64;
        while (!condition() && Environment.TickCount64 - started < timeoutMs)
            await Task.Delay(50);
    }

    private static void WritePng(string path, int width, int height)
    {
        using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (Graphics graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(Color.FromArgb(0xFF, 0x33, 0x66, 0xCC));
            using var brush = new SolidBrush(Color.FromArgb(0xFF, 0xF2, 0xC4, 0x0C));
            graphics.FillRectangle(brush, width / 4, height / 4, width / 2, height / 2);
        }
        bitmap.Save(path, ImageFormat.Png);
    }

    private static void Shoot(RECT rect, string path)
    {
        using var bitmap = new Bitmap(Math.Max(1, rect.Width), Math.Max(1, rect.Height));
        using (Graphics graphics = Graphics.FromImage(bitmap))
            graphics.CopyFromScreen(rect.Left, rect.Top, 0, 0, new System.Drawing.Size(bitmap.Width, bitmap.Height));
        bitmap.Save(path, ImageFormat.Png);
    }

    /// <summary>截图里除了纯黑 / 纯透明之外要有真实颜色（贴图真的画出来了）。</summary>
    private static bool HasColor(string path, out string color)
    {
        color = "读不出来";
        try
        {
            using var bitmap = new Bitmap(path);
            var seen = new HashSet<int>();
            int opaque = 0;
            for (int y = 0; y < bitmap.Height; y += Math.Max(1, bitmap.Height / 20))
            for (int x = 0; x < bitmap.Width; x += Math.Max(1, bitmap.Width / 20))
            {
                System.Drawing.Color pixel = bitmap.GetPixel(x, y);
                seen.Add(pixel.ToArgb());
                if (pixel.A == 255) opaque++;
            }

            System.Drawing.Color middle = bitmap.GetPixel(bitmap.Width / 2, bitmap.Height / 2);
            color = $"中心 {middle.R},{middle.G},{middle.B}，取样 {seen.Count} 色";
            return seen.Count >= 2 && opaque > 0;
        }
        catch (Exception ex)
        {
            color = ex.Message;
            return false;
        }
    }

    private static RECT WindowRect(Window window)
    {
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        return hwnd != IntPtr.Zero && GetWindowRect(hwnd, out RECT rect) ? rect : default;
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

    private static void CheckNear(IReadOnlyDictionary<string, Value> values, string key, int expected, string what)
    {
        double actual = values[key].AsNumber();
        Check(Math.Abs(actual - expected) <= 1, $"{what}（{actual} vs {expected}，±1px）");
    }

    private static void Check(bool condition, string what)
    {
        if (condition) { _pass++; Console.WriteLine("  ok  " + what); }
        else { _fail++; Console.WriteLine("FAIL  " + what); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    [DllImport("user32.dll")]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr context);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint flags, int dx, int dy, uint data, UIntPtr extra);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);
}
