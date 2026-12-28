using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LTools.Views.CapturePro;

namespace CaptureOverlaySmoke;

/// <summary>
/// 贴图「显示文字识别结果」（P4-j，照上游 <c>show_text_recognition_results</c>）：
/// 右键菜单入口 → 识别结果铺回原图 → 拖动划选 / 复制 → 退出回到贴图 → 指针动作秒开缓存 →
/// 超出 3840×2160 的图不给识别。
/// </summary>
/// <remarks>
/// 识别本身不跑（一两秒 + 依赖 OCR 模型）：夹具 <c>OcrFixture</c> 直接灌一份结果，
/// 与真识别走同一条 <c>ApplyOcrResult</c> 路径。坐标 / 拖动 / 滚轮都是真鼠标。
/// </remarks>
internal static partial class Program
{
    private static void PinOcrSection(BitmapSource image)
    {
        const BindingFlags Stat = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        const BindingFlags Inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        var asm = typeof(CaptureOverlayWindow).Assembly;
        var manager = asm.GetType("LTools.Features.CapturePro.CapturePinManager")!;
        var resultType = asm.GetType("LTools.Features.CapturePro.RecognizeResult")!;
        var lineType = asm.GetType("LTools.Features.OcrLineBox")!;
        var quadType = asm.GetType("LTools.Features.TextQuad")!;
        var actionType = asm.GetType("LTools.Features.CapturePro.PinPointerAction")!;

        static void Set(object target, string name, object value) =>
            target.GetType().GetProperty(name)!.SetValue(target, value);

        object Quad(int x, int y, int w, int h) =>
            quadType.GetMethod("FromRect", BindingFlags.Public | BindingFlags.Static, null,
                new[] { typeof(double), typeof(double), typeof(double), typeof(double) }, null)!
                .Invoke(null, new object[] { (double)x, (double)y, (double)w, (double)h })!;

        object Line(string text, int x, int y, int w, int h)
        {
            var line = Activator.CreateInstance(lineType)!;
            Set(line, "Text", text);
            Set(line, "Quad", Quad(x, y, w, h));
            return line;
        }

        object Fixture(string text, params object[] lines)
        {
            var array = Array.CreateInstance(lineType, lines.Length);
            for (int i = 0; i < lines.Length; i++) array.SetValue(lines[i], i);
            var result = Activator.CreateInstance(resultType)!;
            Set(result, "Text", text);
            Set(result, "Lines", array);
            return result;
        }

        // 前一节可能还留着贴图：先全关
        manager.GetMethod("CloseAll", Stat)!.Invoke(null, null);

        var pin = manager.GetMethod("Pin")!.Invoke(null,
                new object[]
                {
                    image, new Int32Rect(300, 200, image.PixelWidth, image.PixelHeight), "screenshot", null,
                })
            as Window;
        Check(pin != null && pin.IsVisible, "贴图文字：先贴一张图");
        if (pin == null) return;

        var type = pin.GetType();
        object Call(string name, params object[] args) => type.GetMethod(name, Inst)!.Invoke(pin, args);

        bool Mode() => (bool)type.GetProperty("OcrMode", Inst)!.GetValue(pin)!;
        string Phase() => type.GetProperty("OcrPhase", Inst)!.GetValue(pin)!.ToString()!;
        int LineCount() => (int)type.GetProperty("OcrLineCount", Inst)!.GetValue(pin)!;
        string FullText() => (string)type.GetProperty("OcrText", Inst)!.GetValue(pin)!;

        void Wait(int ms)
        {
            long until = Environment.TickCount64 + ms;
            while (Environment.TickCount64 < until)
            {
                pin.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                Thread.Sleep(12);
            }
        }

        void Layout()
        {
            pin.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            pin.UpdateLayout();
        }

        MenuItem Item(ContextMenu menu, string header)
        {
            foreach (var entry in menu.Items)
                if (entry is MenuItem mi && (mi.Header as string)?.StartsWith(header, StringComparison.Ordinal) == true)
                    return mi;
            return null;
        }

        string Clip()
        {
            for (int i = 0; i < 20; i++)
            {
                try { return Clipboard.GetText(); }
                catch { Thread.Sleep(30); }
            }

            return "";
        }

        var canvas = Field(pin, "OcrCanvas")!;
        var canvasType = canvas.GetType();
        bool BackfillReady() =>
            (bool)canvasType.GetProperty("BackfillReady", Inst)!.GetValue(canvas)!;
        bool WaitBackfill(int maxMs = 2000)
        {
            long until = Environment.TickCount64 + maxMs;
            while (Environment.TickCount64 < until)
            {
                if (BackfillReady()) return true;
                Wait(20);
            }

            return BackfillReady();
        }

        double scale = (double)Field(pin, "_scale")!;
        if (scale <= 0) scale = 1;

        try
        {
            Wait(150);
            Layout();

            // ============ 菜单：还没识别时「显示文字」可点、没勾 ============
            var menu = (ContextMenu)Call("BuildMenu")!;
            var ocrItem = Item(menu, "显示文字");
            Check(ocrItem != null, "贴图文字：右键菜单里有「显示文字」");
            Check(ocrItem is { IsEnabled: true }, "贴图文字：还没识别时菜单项可点");
            Check(ocrItem is { IsChecked: false }, "贴图文字：还没识别时菜单项没勾");
            Check(Item(menu, "复制所选文字") == null && Item(menu, "复制全部文字") == null,
                "贴图文字：没进文字层时不列复制项");
            menu.IsOpen = false;

            // ============ 进入：夹具识别结果铺回原图 ============
            object fixture = Fixture("第一行文字\n第二行文字\n第三行文字",
                Line("第一行文字", 24, 40, 200, 28),
                Line("第二行文字", 24, 90, 220, 28),
                Line("第三行文字", 24, 140, 180, 28));
            type.GetField("OcrFixture", Inst)!.SetValue(pin, fixture);

            Call("ToggleOcrMode");
            Wait(150);
            Layout();

            Check(Mode(), "贴图文字：点「显示文字」进入文字层");
            Check(Phase() == "Ready", $"贴图文字：识别结果已就绪（实际 {Phase()}）");
            Check(LineCount() == 3, $"贴图文字：铺了 3 行（实际 {LineCount()}）");
            Check(FullText() == "第一行文字\n第二行文字\n第三行文字", "贴图文字：全文按行拼起来");
            Check(WaitBackfill(), "贴图文字：文字层背景回填已就绪（后台整张底图）");
            // 照上游：贴图上的文字层没有常驻底栏（出口在右键菜单与双击上）
            Check(pin.FindName("OcrBar") == null, "贴图文字：文字层没有常驻底栏");

            var canvasElement = (FrameworkElement)canvas;
            Check(canvasElement.Visibility == Visibility.Visible, "贴图文字：文字层画布显示出来了");
            Check(canvasElement.IsHitTestVisible, "贴图文字：文字层能接鼠标（要划选）");
            Check((int)canvasType.GetProperty("ImageWidth", Inst)!.GetValue(canvas)! == image.PixelWidth,
                "贴图文字：画布宽度 = 源图像素宽");
            Check((bool)canvasType.GetProperty("ImageBase", Inst)!.GetValue(canvas)!,
                "贴图文字：原图作底（上游 BackgroundAndText，不是白纸页）");

            double expectedZoom = 1.0 / scale;
            double zoom = (double)canvasType.GetProperty("Zoom", Inst)!.GetValue(canvas)!;
            Check(Math.Abs(zoom - expectedZoom) < 0.001,
                $"贴图文字：画布缩放 = 1 ÷ 屏幕缩放（{zoom:0.####} vs {expectedZoom:0.####}）");
            Check(Math.Abs(canvasElement.ActualWidth - pin.Width) <= 1.5,
                $"贴图文字：文字层宽度与贴图内容一致（{canvasElement.ActualWidth:0.#} vs {pin.Width:0.#}）");

            // ============ 菜单：铺着结果时勾上，多出两个复制项 ============
            menu = (ContextMenu)Call("BuildMenu")!;
            ocrItem = Item(menu, "显示文字");
            Check(ocrItem is { IsChecked: true }, "贴图文字：文字层开着时菜单项勾上");
            var copySelection = Item(menu, "复制所选文字");
            var copyAll = Item(menu, "复制全部文字");
            Check(copySelection != null, "贴图文字：菜单里有「复制所选文字」");
            Check(copyAll is { IsEnabled: true }, "贴图文字：菜单里「复制全部文字」可点");
            Check(copySelection is { IsEnabled: false }, "贴图文字：没选区时菜单「复制所选」不可点");
            menu.IsOpen = false;

            // ============ 滚轮：文字层里不改缩放 ============
            int ox = (int)Math.Round(pin.Left * scale);
            int oy = (int)Math.Round(pin.Top * scale);
            SetCursorPos(ox + image.PixelWidth / 2, oy + image.PixelHeight / 2);
            Wait(80);
            double beforeZoom = (double)Field(pin, "_zoom")!;
            mouse_event(0x0800 /* 滚轮 */, 0, 0, 120, (UIntPtr)0x1234ABCD);
            Wait(150);
            Check(Math.Abs((double)Field(pin, "_zoom")! - beforeZoom) < 0.0001,
                $"贴图文字：文字层里滚轮不动缩放（{(double)Field(pin, "_zoom")!:0.##}）");

            // ============ 拖动：划选文字，不移动窗口 ============
            double beforeLeft = pin.Left, beforeTop = pin.Top;
            int sx = ox + 60, sy = oy + 54;
            int ex = ox + 180, ey = oy + 104;      // 从第 1 行拖到第 2 行
            SetCursorPos(sx, sy);
            Wait(60);
            mouse_event(0x0002 /* 左键按下 */, 0, 0, 0, (UIntPtr)0x1234ABCD);
            Wait(40);
            SetCursorPos(ex, ey);
            Wait(80);
            mouse_event(0x0004 /* 左键抬起 */, 0, 0, 0, (UIntPtr)0x1234ABCD);
            Wait(150);

            Check(Math.Abs(pin.Left - beforeLeft) < 0.5 && Math.Abs(pin.Top - beforeTop) < 0.5,
                $"贴图文字：文字层里拖动不搬窗口（{pin.Left:0.#},{pin.Top:0.#}）");
            var model = Field(pin, "_ocrModel");
            Check(model != null, "贴图文字：文字层有可编辑模型");
            if (model == null) return;
            bool hasSelection = (bool)model.GetType().GetProperty("HasSelection", Inst)!.GetValue(model)!;
            Check(hasSelection, "贴图文字：真鼠标拖过之后有选区");
            string selection = (string)model.GetType().GetMethod("SelectionText", Inst)!
                .Invoke(model, null)!;
            Check(selection.Length > 0, $"贴图文字：选中了「{selection}」");

            var shot = Render(pin);
            Save(shot, System.IO.Path.Combine(_outDir, "pin-ocr.png"));

            // 上游进入文字层是「原图 + 每行填充 + 文字」（OcrPresentationMode::BackgroundAndText）：
            // 这里必须是原图那块（左上角是深色底），而不是白纸页
            var pagePixel = new byte[4];
            shot.CopyPixels(new Int32Rect(3, 3, 1, 1), pagePixel, 4, 0);
            Check(pagePixel[2] < 120 && pagePixel[1] < 120 && pagePixel[0] < 120,
                $"贴图文字：文字层用原图作底、不铺白纸（{pagePixel[2]},{pagePixel[1]},{pagePixel[0]}）");

            // ============ 复制所选 / 复制全文 ============
            try { Clipboard.Clear(); } catch { /* 被别的程序占着 */ }
            Call("CopyOcrSelection");
            Wait(120);
            Check(Clip() == selection, $"贴图文字：复制所选拿到「{selection}」");

            // ============ 双击一行：选整行 + 直接复制（照上游 mouseDoubleClickEvent） ============
            try { Clipboard.Clear(); } catch { /* 被别的程序占着 */ }
            SetCursorPos(ox + 60, oy + 54);          // 第 1 行
            Wait(60);
            for (int i = 0; i < 2; i++)
            {
                mouse_event(0x0002 /* 左键按下 */, 0, 0, 0, (UIntPtr)0x1234ABCD);
                Wait(20);
                mouse_event(0x0004 /* 左键抬起 */, 0, 0, 0, (UIntPtr)0x1234ABCD);
                Wait(60);
            }

            Wait(200);
            Check(Clip() == "第一行文字", $"贴图文字：双击一行直接复制（「{Clip()}」）");
            Check((string)model.GetType().GetMethod("SelectionText", Inst)!.Invoke(model, null)! == "第一行文字",
                "贴图文字：双击后选中了整行");

            var selectAll = model.GetType().GetMethod("SelectAll", Inst)!;
            selectAll.Invoke(model, null);
            Wait(80);
            Check((bool)model.GetType().GetProperty("HasSelection", Inst)!.GetValue(model)!,
                "贴图文字：全选之后有选区");

            try { Clipboard.Clear(); } catch { /* 被别的程序占着 */ }
            Call("CopyOcrAll");
            Wait(120);
            Check(Clip() == FullText(), "贴图文字：复制全文拿到整段文字");

            // ============ B4：真鼠标命中（zoom ≠ 1 时坐标换算仍与排版计划同源） ============
            double canvasZoom = (double)canvasType.GetProperty("Zoom", Inst)!.GetValue(canvas)!;
            Point ScreenOfSource(double x, double y) =>
                canvasElement.PointToScreen(new Point(x * canvasZoom, y * canvasZoom));
            (int Line, int Char) HitSource(double x, double y) =>
                ((int Line, int Char))canvasType.GetMethod("HitTest", Inst, null,
                    new[] { typeof(Point) }, null)!
                    .Invoke(canvas, new object[] { new Point(x, y) })!;
            (int Line, int Char) Caret()
            {
                int line = (int)model.GetType().GetProperty("CaretLine", Inst)!.GetValue(model)!;
                int ch = (int)model.GetType().GetProperty("CaretChar", Inst)!.GetValue(model)!;
                return (line, ch);
            }

            var modelLines = (IReadOnlyList<string>)model.GetType().GetProperty("Lines", Inst)!.GetValue(model)!;
            (double X, double Y, int Line)[] sourceTargets = { (60, 54, 0), (180, 104, 1), (60, 154, 2) };
            int hitFailures = 0;
            foreach ((double tx, double ty, int expectedLine) in sourceTargets)
            {
                var expected = HitSource(tx, ty);
                if (expected.Line != expectedLine) { hitFailures++; continue; }
                Wait(560);
                Point screen = ScreenOfSource(tx, ty);
                SetCursorPos((int)Math.Round(screen.X), (int)Math.Round(screen.Y));
                Wait(80);
                mouse_event(0x0002, 0, 0, 0, (UIntPtr)0x1234ABCD);
                Wait(35);
                mouse_event(0x0004, 0, 0, 0, (UIntPtr)0x1234ABCD);
                Wait(120);
                if (Caret() != expected) hitFailures++;
            }

            Check(hitFailures == 0,
                $"贴图文字层：zoom {canvasZoom:0.###} 真鼠标单击三行全部命中目标（失败 {hitFailures}）");

            // 精确拖动：从第 1 行拖到第 2 行，选区文本与两端 HitTest 完全一致
            var dragFrom = HitSource(60, 54);
            var dragTo = HitSource(180, 104);
            Wait(560);
            Point dragScreenFrom = ScreenOfSource(60, 54);
            Point dragScreenTo = ScreenOfSource(180, 104);
            SetCursorPos((int)Math.Round(dragScreenFrom.X), (int)Math.Round(dragScreenFrom.Y));
            Wait(80);
            mouse_event(0x0002, 0, 0, 0, (UIntPtr)0x1234ABCD);
            Wait(45);
            SetCursorPos((int)Math.Round(dragScreenTo.X), (int)Math.Round(dragScreenTo.Y));
            Wait(90);
            mouse_event(0x0004, 0, 0, 0, (UIntPtr)0x1234ABCD);
            Wait(140);
            string expectedDrag = dragFrom.Line == dragTo.Line
                ? modelLines[dragFrom.Line][dragFrom.Char..dragTo.Char]
                : string.Join("\n", new[]
                {
                    modelLines[dragFrom.Line][dragFrom.Char..],
                    modelLines[dragTo.Line][..dragTo.Char],
                });
            string actualDrag = (string)model.GetType().GetMethod("SelectionText", Inst)!
                .Invoke(model, null)!;
            Check(actualDrag == expectedDrag,
                $"贴图文字层：zoom {canvasZoom:0.###} 真鼠标拖动选区与命中几何一致（{actualDrag.Replace("\n", "/")} vs {expectedDrag.Replace("\n", "/")}）");


            // ============ 退出文字层：纯原图，文字层 / 选区 / 工具条全部收起 ============
            Call("ToggleOcrMode");
            Wait(120);
            Check(!Mode(), "贴图文字：再点一次「显示文字」退出，回到可拖动的贴图");
            Check(canvasElement.Visibility == Visibility.Collapsed,
                "贴图文字：退出后画布收起（不再铺任何文字层）");
            Check(!(bool)canvasType.GetProperty("AnnotationsOnly", Inst)!.GetValue(canvas)!,
                "贴图文字：退出后不是只画标注模式（没有可划选层）");
            Check(!(bool)type.GetProperty("AnnotationOverlayVisible", Inst)!.GetValue(pin)!,
                "贴图文字：无注记时关闭态不铺标注覆盖层");
            Check((string)type.GetProperty("OcrSelectionText", Inst)!.GetValue(pin)! == "",
                "贴图文字：退出时清空选区");
            var hiddenBar = (FrameworkElement)Field(pin, "SelectionBar")!;
            Check(hiddenBar.Visibility == Visibility.Collapsed, "贴图文字：退出后选区工具条收起");
            var offMenu = (ContextMenu)Call("BuildMenu")!;
            var offOcrItem = Item(offMenu, "显示文字");
            Check(offOcrItem is { IsChecked: false },
                "贴图文字：识别缓存仍在但文字层关闭时，菜单不再勾选");
            Check(offOcrItem is { IsEnabled: true }, "贴图文字：关闭后菜单仍可点（再次开启）");
            offMenu.IsOpen = false;

            // 关闭态在文字位置上起手拖动：移动的是窗口，不会选中文字
            double closedLeft = pin.Left, closedTop = pin.Top;
            SetCursorPos(ox + 60, oy + 54);          // 第 1 行文字所在位置
            Wait(60);
            mouse_event(0x0002 /* 左键按下 */, 0, 0, 0, (UIntPtr)0x1234ABCD);
            Wait(40);
            SetCursorPos(ox + 92, oy + 74);
            Wait(80);
            mouse_event(0x0004 /* 左键抬起 */, 0, 0, 0, (UIntPtr)0x1234ABCD);
            Wait(140);
            Check(Math.Abs(pin.Left - closedLeft) > 2 || Math.Abs(pin.Top - closedTop) > 2,
                $"贴图文字：关闭态在文字位置拖动移动的是窗口（{closedLeft:0.#},{closedTop:0.#} -> {pin.Left:0.#},{pin.Top:0.#}）");
            Check((string)type.GetProperty("OcrSelectionText", Inst)!.GetValue(pin)! == "",
                "贴图文字：关闭态拖动不会选中文字");
            ox = (int)Math.Round(pin.Left * scale);
            oy = (int)Math.Round(pin.Top * scale);

            // ============ 指针动作（双击 / 中键设置）：走缓存秒开 ============
            object textRecognition = Enum.Parse(actionType, "TextRecognition");
            type.GetMethod("ExecutePointerAction", Inst)!.Invoke(pin, new[] { textRecognition });
            Wait(120);
            Layout();
            Check(Mode(), "贴图文字：双击动作「显示文字识别结果」能进文字层");
            Check(Phase() == "Ready" && LineCount() == 3,
                $"贴图文字：再进时直接用缓存（{Phase()} / {LineCount()} 行）");
            Check(WaitBackfill(), "贴图文字：再次进入文字层时背景回填就绪");

            // ============ 真鼠标右键菜单里退出（贴图不抢焦点，右键菜单是主出口） ============
            Call("BuildMenu");
            var exitMenu = (ContextMenu?)type.GetField("_menu", Inst)!.GetValue(pin);
            var exitItem = exitMenu == null ? null : Item(exitMenu, "显示文字");
            Check(exitItem is { IsChecked: true }, "贴图文字：文字层开着时菜单项勾上（再点即退出）");
            if (exitItem != null) exitItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Wait(150);
            Check(!Mode(), "贴图文字：点菜单「显示文字」能退出");
            Check(canvasElement.Visibility == Visibility.Collapsed, "贴图文字：菜单退出后画布收起");
            var afterExitMenu = (ContextMenu)Call("BuildMenu")!;
            Check(Item(afterExitMenu, "显示文字") is { IsChecked: false },
                "贴图文字：真菜单退出后再开菜单不勾");
            afterExitMenu.IsOpen = false;

            Call("ToggleOcrMode");
            Wait(80);
            Check(Mode(), "贴图文字：再进一次（缓存秒开）");
            var reopenedMenu = (ContextMenu)Call("BuildMenu")!;
            Check(Item(reopenedMenu, "显示文字") is { IsChecked: true },
                "贴图文字：再开后菜单重新勾上");
            reopenedMenu.IsOpen = false;
            Call("ToggleOcrMode");
            Wait(80);
            Check(!Mode(), "贴图文字：再点一次菜单也能退出");
            Check(canvasElement.Visibility == Visibility.Collapsed, "贴图文字：再退出后画布仍收起");
        }
        finally
        {
            type.GetField("OcrFixture", Inst)!.SetValue(pin, null);
            manager.GetMethod("CloseAll", Stat)!.Invoke(null, null);
        }

        // ============ 贴图文字层 >64 行（67 行）：槽位常驻、隐藏取消、切回无重算 ============
        Window? manyPin = null;
        try
        {
            BitmapSource manyImage = BuildShot(730, 800);
            manyPin = manager.GetMethod("Pin")!.Invoke(null,
                    new object[]
                    {
                        manyImage, new Int32Rect(20, 10, manyImage.PixelWidth, manyImage.PixelHeight),
                        "screenshot", null,
                    })
                as Window;
            Check(manyPin != null && manyPin.IsVisible, "贴图文字（67 行）：先贴一张图");
            if (manyPin != null)
            {
                var manyType = manyPin.GetType();
                object ManyCall(string name, params object[] args) =>
                    manyType.GetMethod(name, Inst)!.Invoke(manyPin, args);
                bool ManyMode() => (bool)manyType.GetProperty("OcrMode", Inst)!.GetValue(manyPin)!;
                var manyCanvas = Field(manyPin, "OcrCanvas")!;
                var manyCanvasType = manyCanvas.GetType();
                T Many<T>(string name) =>
                    (T)manyCanvasType.GetProperty(name, Inst)!.GetValue(manyCanvas)!;
                void WaitMany(int ms)
                {
                    long until = Environment.TickCount64 + ms;
                    while (Environment.TickCount64 < until)
                    {
                        manyPin.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                        Thread.Sleep(12);
                    }
                }

                string[] texts = Enumerable.Range(0, 67)
                    .Select(i => $"Row {i + 1} content sample text for pin ocr idle check")
                    .ToArray();
                object[] manyLines = texts.Select((t, i) => Line(t, 20, 10 + i * 11, 580, 8)).ToArray();
                manyType.GetField("OcrFixture", Inst)!.SetValue(manyPin,
                    Fixture(string.Join("\n", texts), manyLines));

                WaitMany(120);
                manyPin.UpdateLayout();
                ManyCall("ToggleOcrMode");
                long readyUntil = Environment.TickCount64 + 5000;
                while (Environment.TickCount64 < readyUntil)
                {
                    WaitMany(10);
                    if (Many<bool>("BackfillReady") && !Many<bool>("PlansPending")) break;
                }

                Check(ManyMode(), "贴图文字（67 行）：进入文字层");
                Check(Many<bool>("BackfillReady") && !Many<bool>("PlansPending") &&
                      !Many<bool>("BackfillPending"),
                    "贴图文字（67 行）：文字层排版计划与后台回填在 5 秒内就绪");
                int cap = Many<int>("LayoutCacheCapacity");
                int count = Many<int>("LayoutCacheCount");
                Check(cap == 67, $"贴图文字（67 行）：当前层槽容量 = 67（实际 {cap}）");
                Check(count == 67, $"贴图文字（67 行）：67 行计划常驻槽位（实际 {count}）");

                int jobs0 = Many<int>("PlanJobsStarted");
                int built0 = Many<int>("PlansBuilt");
                int renders0 = Many<int>("RenderCount");
                int invalidates0 = Many<int>("PlanInvalidateCount");
                WaitMany(600);
                Check(Many<int>("PlanJobsStarted") == jobs0 && Many<int>("PlansBuilt") == built0 &&
                      Many<int>("PlanInvalidateCount") == invalidates0,
                    $"贴图文字（67 行）：文字层空闲 600ms 不重启计划任务 / 不重建计划（{jobs0}/{built0}）");
                Check(Many<int>("RenderCount") <= renders0 + 1,
                    $"贴图文字（67 行）：文字层空闲 600ms 无持续重绘（+{Many<int>("RenderCount") - renders0}）");

                // 退出文字层：只隐藏 / 取消在途，不丢已算好的当前层槽位。
                ManyCall("ToggleOcrMode");
                WaitMany(150);
                Check(!ManyMode(), "贴图文字（67 行）：退出文字层");
                Check(Many<int>("LayoutCacheCount") == 67,
                    $"贴图文字（67 行）：退出文字层保留已算好的槽位（实际 {Many<int>("LayoutCacheCount")}）");
                int jobsExit = Many<int>("PlanJobsStarted");
                int builtExit = Many<int>("PlansBuilt");
                int rendersExit = Many<int>("RenderCount");
                WaitMany(600);
                Check(!Many<bool>("PlansPending") && !Many<bool>("BackfillPending"),
                    "贴图文字（67 行）：退出文字层后无在途计划 / 回填");
                Check(Many<int>("PlanJobsStarted") == jobsExit && Many<int>("PlansBuilt") == builtExit &&
                      Many<int>("PlanInvalidateCount") == invalidates0,
                    "贴图文字（67 行）：退出文字层空闲 600ms 无新计划任务 / 排版回调");
                Check(Many<int>("RenderCount") == rendersExit,
                    $"贴图文字（67 行）：退出文字层空闲 600ms 无文字层重绘（+{Many<int>("RenderCount") - rendersExit}）");

                // 切回文字层：Attach 不再重建槽位，所有行命中已有槽（0 新任务 / 0 新计划）。
                ManyCall("ToggleOcrMode");
                WaitMany(300);
                Check(ManyMode(), "贴图文字（67 行）：能切回文字层");
                Check(!Many<bool>("PlansPending") && !Many<bool>("BackfillPending"),
                    "贴图文字（67 行）：切回文字层后无在途计划 / 回填");
                Check(Many<int>("LayoutCacheCapacity") == 67 && Many<int>("LayoutCacheCount") == 67,
                    $"贴图文字（67 行）：切回文字层仍复用 67 个槽位（{Many<int>("LayoutCacheCount")}/{Many<int>("LayoutCacheCapacity")}）");
                Check(Many<int>("PlanJobsStarted") == jobsExit && Many<int>("PlansBuilt") == builtExit &&
                      Many<int>("PlanInvalidateCount") == invalidates0,
                    $"贴图文字（67 行）：切回文字层不重启计划任务 / 不重建计划（jobs={Many<int>("PlanJobsStarted")} built={Many<int>("PlansBuilt")}）");
                int rendersBack = Many<int>("RenderCount");
                WaitMany(600);
                Check(Many<int>("RenderCount") <= rendersBack + 1 &&
                      Many<int>("PlanJobsStarted") == jobsExit && Many<int>("PlansBuilt") == builtExit,
                    "贴图文字（67 行）：切回后空闲 600ms 无持续重绘 / 新计划");

                // ReleaseCaches（换图 / 关窗路径）：槽位、回填与在途任务全部清空。
                ManyCall("ToggleOcrMode");
                WaitMany(100);
                manyCanvasType.GetMethod("ReleaseCaches", Inst)!.Invoke(manyCanvas, null);
                WaitMany(100);
                Check(Many<int>("LayoutCacheCapacity") == 0 && Many<int>("LayoutCacheCount") == 0 &&
                      Many<int>("CacheEntryCount") == 0 && !Many<bool>("PlansPending") &&
                      !Many<bool>("BackfillPending"),
                    "贴图文字（67 行）：ReleaseCaches 后槽位 / 回填 / 在途任务归零");
            }
        }
        finally
        {
            if (manyPin != null)
            {
                try
                {
                    manyPin.GetType().GetField("OcrFixture", Inst)?.SetValue(manyPin, null);
                }
                catch { /* 已关闭 */ }
            }

            manager.GetMethod("CloseAll", Stat)!.Invoke(null, null);
        }

        // ============ 超过 3840×2160 的图不给识别 ============
        try
        {
            var big = new WriteableBitmap(3841, 2160, 96, 96, PixelFormats.Pbgra32, null);
            big.Freeze();

            var bigPin = manager.GetMethod("Pin")!.Invoke(null,
                    new object[] { big, new Int32Rect(0, 0, big.PixelWidth, big.PixelHeight), "screenshot", null })
                as Window;
            Check(bigPin != null && bigPin.IsVisible, "贴图文字：超大图也能贴出来");
            if (bigPin != null)
            {
                var bigType = bigPin.GetType();
                Wait(120);
                string bigPhase = bigType.GetProperty("OcrPhase", Inst)!.GetValue(bigPin)!.ToString()!;
                Check(bigPhase == "TooLarge",
                    $"贴图文字：3841×2160 超出识别上限（实际 {bigPhase}）");

                var bigMenu = (ContextMenu)bigType.GetMethod("BuildMenu", Inst)!.Invoke(bigPin, null)!;
                var bigItem = Item(bigMenu, "图片尺寸过大");
                Check(bigItem != null, "贴图文字：超限时菜单项写「图片尺寸过大」");
                Check(bigItem is { IsEnabled: false }, "贴图文字：超限时菜单项不可点");
                bigMenu.IsOpen = false;

                bigType.GetMethod("ToggleOcrMode", Inst)!.Invoke(bigPin, null);
                Wait(80);
                Check(!(bool)bigType.GetProperty("OcrMode", Inst)!.GetValue(bigPin)!,
                    "贴图文字：超限时点了也不进文字层");
            }
        }
        finally
        {
            manager.GetMethod("CloseAll", Stat)!.Invoke(null, null);
            SetCursorPos(40, 40);
        }
    }
}
