using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LTools.Views.CapturePro;

namespace CaptureOverlaySmoke;

/// <summary>
/// B4 结果窗真鼠标划选：真实注入鼠标，覆盖不同 zoom、默认多列 / 合并行左右列、
/// 单击 / 拖动 / 双击整行 / Shift 扩展 / 译文选区 / 拖出画布释放安全。
/// </summary>
internal static partial class Program
{
    private static void ResultSelectionParitySection()
    {
        const BindingFlags Inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        const BindingFlags Stat = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var asm = typeof(CaptureOverlayWindow).Assembly;
        var wordType = asm.GetType("LTools.Features.OcrWordBox")!;
        var lineType = asm.GetType("LTools.Features.OcrLineBox")!;
        var quadType = asm.GetType("LTools.Features.TextQuad")!;
        var resultType = asm.GetType("LTools.Features.CapturePro.RecognizeResult")!;
        var windowType = asm.GetType("LTools.Views.CapturePro.CaptureResultWindow")!;
        var recognitionStoreType = asm.GetType("LTools.Features.CapturePro.TextRecognitionStore")!;

        static void Set(object target, string name, object value) =>
            target.GetType().GetProperty(name)!.SetValue(target, value);
        static object Prop(object target, string name) =>
            target.GetType().GetProperty(name, Inst)!.GetValue(target)!;

        object Quad(double x, double y, double w, double h) =>
            quadType.GetMethod("FromRect", BindingFlags.Public | BindingFlags.Static, null,
                new[] { typeof(double), typeof(double), typeof(double), typeof(double) }, null)!
                .Invoke(null, new object[] { x, y, w, h })!;

        object MakeLine(string text, double x, double y, double w, double h)
        {
            var word = Activator.CreateInstance(wordType)!;
            Set(word, "Text", text);
            Set(word, "Quad", Quad(x, y, w, h));
            var words = Array.CreateInstance(wordType, 1);
            words.SetValue(word, 0);
            var line = Activator.CreateInstance(lineType)!;
            Set(line, "Text", text);
            Set(line, "Quad", Quad(x, y, w, h));
            Set(line, "Words", words);
            return line;
        }

        (string Text, double X, double Y, double W, double H)[] rows =
        {
            ("Title 2026", 10, 4, 430, 20),
            ("Name", 10, 28, 60, 22),
            ("Apple 12", 260, 28, 120, 22),
            ("Count", 10, 50, 70, 22),
            ("Total 34", 260, 50, 130, 22),
            ("Size", 10, 72, 50, 22),
            ("Fast 56", 260, 72, 110, 22),
            ("Mode", 10, 94, 60, 22),
            ("Auto 78", 260, 94, 110, 22),
            ("Footer 56", 10, 118, 420, 20),
        };
        var lines = Array.CreateInstance(lineType, rows.Length);
        for (int i = 0; i < rows.Length; i++)
            lines.SetValue(MakeLine(rows[i].Text, rows[i].X, rows[i].Y, rows[i].W, rows[i].H), i);

        var result = Activator.CreateInstance(resultType)!;
        Set(result, "Text", string.Join("\n", rows.Select(r => r.Text)));
        Set(result, "Lines", lines);
        Set(result, "Engine", "B4 fixture");
        Set(result, "ElapsedMs", 1L);
        Set(result, "Error", "");

        var pixels = new byte[480 * 150 * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 0x40;
            pixels[i + 1] = 0x80;
            pixels[i + 2] = 0xD0;
            pixels[i + 3] = 0xFF;
        }

        var image = BitmapSource.Create(480, 150, 96, 96, PixelFormats.Bgra32, null, pixels, 480 * 4);
        image.Freeze();

        var window = (Window)Activator.CreateInstance(windowType,
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
            null, new object[] { result, image }, null)!;
        window.Show();
        Pump(window);
        ForceForeground(window);
        window.WindowState = WindowState.Maximized;
        PumpFor(250);
        Pump(window);

        var canvas = (FrameworkElement)Field(window, "OcrCanvas");
        var canvasType = canvas.GetType();
        var model = Prop(window, "EditModel");
        var modelType = model.GetType();
        Check(WaitUntil(() => (bool)canvasType.GetProperty("BackfillReady", Inst)!.GetValue(canvas)! &&
                              !(bool)canvasType.GetProperty("PlansPending", Inst)!.GetValue(canvas)!, 3000),
            "B4 结果窗：回填与排版计划就绪");

        void WaitIdle()
        {
            PumpFor(150);
            Pump(window);
            WaitUntil(() => (bool)canvasType.GetProperty("BackfillReady", Inst)!.GetValue(canvas)! &&
                            !(bool)canvasType.GetProperty("PlansPending", Inst)!.GetValue(canvas)!, 3000);
            PumpFor(150);
            Pump(window);
        }

        void SetZoom(double zoom)
        {
            canvasType.GetMethod("SetZoom", Inst)!.Invoke(canvas, new object[] { zoom });
            window.UpdateLayout();
            PumpFor(150);
            Pump(window);
        }

        double CurrentZoom() => (double)canvasType.GetProperty("Zoom", Inst)!.GetValue(canvas)!;
        int LineCount() => (int)modelType.GetProperty("LineCount", Inst)!.GetValue(model)!;
        string LineText(int i) => ((IReadOnlyList<string>)modelType.GetProperty("Lines", Inst)!.GetValue(model)!)[i];
        string SelectionText() => (string)modelType.GetMethod("SelectionText", Inst)!.Invoke(model, null)!;
        (int Line, int Char) Caret()
        {
            int line = (int)modelType.GetProperty("CaretLine", Inst)!.GetValue(model)!;
            int ch = (int)modelType.GetProperty("CaretChar", Inst)!.GetValue(model)!;
            return (line, ch);
        }

        object? PlanAt(int index) =>
            canvasType.GetMethod("LayoutPlanAt", Inst)!.Invoke(canvas, new object[] { index });

        List<object> PlanRows(int index)
        {
            object? plan = PlanAt(index);
            if (plan == null) return new List<object>();
            return ((IEnumerable)plan.GetType().GetProperty("Lines", Inst)!.GetValue(plan)!)
                .Cast<object>().ToList();
        }

        Point? CharCenter(int lineIndex, int charIndex)
        {
            List<object> rows = PlanRows(lineIndex);
            foreach (object row in rows)
            {
                int start = (int)row.GetType().GetProperty("Start", Inst)!.GetValue(row)!;
                int length = (int)row.GetType().GetProperty("Length", Inst)!.GetValue(row)!;
                if (charIndex < start || charIndex >= start + length) continue;
                int local = charIndex - start;
                double[] prefix = (double[])row.GetType().GetProperty("PrefixWidths", Inst)!.GetValue(row)!;
                if (prefix.Length <= 1) return null;
                double x = (prefix[local] + prefix[Math.Min(local + 1, prefix.Length - 1)]) / 2;
                double height = (double)row.GetType().GetProperty("Height", Inst)!.GetValue(row)!;
                object transform = row.GetType().GetProperty("Transform", Inst)!.GetValue(row)!;
                var map = transform.GetType().GetMethod("Map", BindingFlags.Public | BindingFlags.Instance,
                    null, new[] { typeof(Point) }, null)!;
                return (Point)map.Invoke(transform, new object[] { new Point(x, height / 2) })!;
            }

            return null;
        }

        Point LineEndPoint(int lineIndex)
        {
            List<object> rows = PlanRows(lineIndex);
            object row = rows[^1];
            double width = (double)row.GetType().GetProperty("Width", Inst)!.GetValue(row)!;
            double height = (double)row.GetType().GetProperty("Height", Inst)!.GetValue(row)!;
            object transform = row.GetType().GetProperty("Transform", Inst)!.GetValue(row)!;
            var map = transform.GetType().GetMethod("Map", BindingFlags.Public | BindingFlags.Instance,
                null, new[] { typeof(Point) }, null)!;
            // 指针停在字尾外一点：像素取整不会落回最后一个字符内部，拖选应包含整行末字。
            return (Point)map.Invoke(transform, new object[] { new Point(width + 4, height / 2) })!;
        }

        Point ScreenOf(Point source) =>
            canvas.PointToScreen(new Point(source.X * CurrentZoom(), source.Y * CurrentZoom()));

        void MoveTo(Point screen, int settle = 70)
        {
            SetCursorPos((int)Math.Round(screen.X), (int)Math.Round(screen.Y));
            Thread.Sleep(settle);
            Pump(window);
        }

        void ClickSource(Point source, bool pause = true)
        {
            if (pause) Thread.Sleep(560);     // 隔开双击间隔，避免相邻点击被当成双击整行
            Point screen = ScreenOf(source);
            MoveTo(screen, 80);
            mouse_event(LeftDown, 0, 0, 0, (UIntPtr)0x1234ABCD);
            Thread.Sleep(35);
            Pump(window);
            mouse_event(LeftUp, 0, 0, 0, (UIntPtr)0x1234ABCD);
            Thread.Sleep(120);
            Pump(window);
        }

        void DragSource(Point from, Point to, bool pause = true)
        {
            if (pause) Thread.Sleep(560);
            Point screenFrom = ScreenOf(from);
            Point screenTo = ScreenOf(to);
            MoveTo(screenFrom, 80);
            mouse_event(LeftDown, 0, 0, 0, (UIntPtr)0x1234ABCD);
            Thread.Sleep(45);
            Pump(window);
            MoveTo(screenTo, 90);
            mouse_event(LeftUp, 0, 0, 0, (UIntPtr)0x1234ABCD);
            Thread.Sleep(130);
            Pump(window);
        }

        try
        {
            Check(LineCount() == 10, $"B4 结果窗：默认 10 行（实际 {LineCount()}）");
            double[] zooms = { 0.8, 1.25 };
            foreach (double zoom in zooms)
            {
                SetZoom(zoom);
                Check(Math.Abs(CurrentZoom() - zoom) < 0.01, $"B4 结果窗：zoom 切到 {zoom}（实际 {CurrentZoom():0.###}）");
                var targets = new (int Line, int Char)[]
                {
                    (0, 0), (0, 5), (0, 9),
                    (1, 0), (1, 3),
                    (2, 0), (2, 5), (2, 7),
                    (3, 0), (3, 4),
                    (4, 0), (4, 4), (4, 7),
                    (7, 0), (7, 3),
                    (8, 0), (8, 5),
                    (9, 0), (9, 6),
                };
                int failed = 0;
                foreach ((int line, int ch) in targets)
                {
                    Point? source = CharCenter(line, ch);
                    if (source == null) { failed++; continue; }
                    ClickSource(source.Value);
                    (int actualLine, int actualChar) = Caret();
                    if (actualLine != line || actualChar != ch) failed++;
                }

                Check(failed == 0,
                    $"B4 结果窗 zoom {zoom}：标题 / 左右列标签与数值 / 底行单击全部命中目标（失败 {failed}/{targets.Length}）");
                Point? titleStart = CharCenter(0, 0);
                Point titleEnd = LineEndPoint(0);
                if (titleStart is { } ts)
                {
                    DragSource(ts, titleEnd);
                    Check(SelectionText() == LineText(0),
                        $"B4 结果窗 zoom {zoom}：标题拖动划选整行（{SelectionText()}）");
                }

                Point? valueStart = CharCenter(2, 0);
                Point valueEnd = LineEndPoint(2);
                if (valueStart is { } vs)
                {
                    DragSource(vs, valueEnd);
                    Check(SelectionText() == LineText(2),
                        $"B4 结果窗 zoom {zoom}：右列数值拖动划选整行（{SelectionText()}）");
                }

                // Shift 扩展：单击左列标签首字后 Shift+点击末字，选区覆盖两次命中之间
                Point? labelStart = CharCenter(1, 0);
                Point? labelEnd = CharCenter(1, 3);
                if (labelStart is { } ls && labelEnd is { } le)
                {
                    ClickSource(ls);
                    Thread.Sleep(560);
                    ForceForeground(window);
                    Point screen = ScreenOf(le);
                    MoveTo(screen, 100);
                    keybd_event(VkShift, 0, 0, UIntPtr.Zero);
                    Thread.Sleep(80);
                    PumpFor(50);
                    mouse_event(LeftDown, 0, 0, 0, (UIntPtr)0x1234ABCD);
                    Thread.Sleep(40);
                    Pump(window);
                    mouse_event(LeftUp, 0, 0, 0, (UIntPtr)0x1234ABCD);
                    Thread.Sleep(80);
                    Pump(window);
                    keybd_event(VkShift, 0, 2, UIntPtr.Zero);
                    Thread.Sleep(120);
                    Pump(window);
                    Check(SelectionText() == LineText(1)[0..3],
                        $"B4 结果窗 zoom {zoom}：Shift 点击扩展选区（{SelectionText()}）");
                }
            }

            // 拖出画布 / 释放安全：从标题首字拖到画布外，松手后选区夹取且捕获释放，随后单击仍准确
            SetZoom(0.8);
            Point? dragStart = CharCenter(0, 0);
            if (dragStart is { } ds)
            {
                Thread.Sleep(560);
                Point screenFrom = ScreenOf(ds);
                Point screenOut = canvas.PointToScreen(new Point(canvas.ActualWidth + 80, canvas.ActualHeight + 60));
                MoveTo(screenFrom, 80);
                mouse_event(LeftDown, 0, 0, 0, (UIntPtr)0x1234ABCD);
                Thread.Sleep(45);
                Pump(window);
                MoveTo(screenOut, 90);
                mouse_event(LeftUp, 0, 0, 0, (UIntPtr)0x1234ABCD);
                Thread.Sleep(150);
                Pump(window);
                Check(!canvas.IsMouseCaptured, "B4 结果窗：拖出画布松手后释放鼠标捕获");
                Check(!(bool)canvasType.GetField("_dragging", Inst)!.GetValue(canvas)!,
                    "B4 结果窗：拖出画布松手后拖动状态复位");
                Check(SelectionText().Contains(LineText(0)) && SelectionText().Contains(LineText(9)),
                    $"B4 结果窗：拖出画布选区夹到最近行尾（{SelectionText().Replace("\n", "/")}）");
                Point? again = CharCenter(2, 3);
                if (again is { } ag)
                {
                    ClickSource(ag);
                    Check(Caret() == (2, 3), $"B4 结果窗：拖出释放后再次单击仍命中目标（{Caret()}）");
                }
            }

            // 双击整行（真实双击）
            SetZoom(1.25);
            Point? dblPoint = CharCenter(2, 2);
            if (dblPoint is { } dp)
            {
                Thread.Sleep(560);
                Point screen = ScreenOf(dp);
                MoveTo(screen, 80);
                for (int i = 0; i < 2; i++)
                {
                    mouse_event(LeftDown, 0, 0, 0, (UIntPtr)0x1234ABCD);
                    Thread.Sleep(25);
                    mouse_event(LeftUp, 0, 0, 0, (UIntPtr)0x1234ABCD);
                    Thread.Sleep(55);
                }

                Thread.Sleep(160);
                Pump(window);
                Check(SelectionText() == LineText(2),
                    $"B4 结果窗：真实双击右列数值选中整行（{SelectionText()}）");
            }

            // 复制文本与选区一致
            try { Clipboard.Clear(); } catch { /* 剪贴板占用 */ }
            windowType.GetMethod("CopyCurrent", Inst)!.Invoke(window, null);
            Pump(window);
            string clip = "";
            for (int i = 0; i < 20 && clip.Length == 0; i++)
            {
                try { clip = Clipboard.GetText(); } catch { Thread.Sleep(30); }
                if (clip.Length == 0) Thread.Sleep(30);
            }

            Check(clip == LineText(2), $"B4 结果窗：复制文本与选区一致（{clip}）");

            // ---- 智能合并：4 行左右键值行合并 + 标题 / 底行 = 6 行 ----
            var formattingBox = (ComboBox)Field(window, "FormattingBox");
            formattingBox.SelectedIndex = 3;      // 智能排版
            Pump(window);
            WaitIdle();
            Check(LineCount() == 6,
                $"B4 结果窗：智能合并把左右键值行并成 6 行（实际 {LineCount()}：{string.Join(" / ", Enumerable.Range(0, LineCount()).Select(LineText))}）");
            if (LineCount() == 6)
            {
                foreach (double zoom in new[] { 0.8, 1.25 })
                {
                    SetZoom(zoom);
                    string merged = LineText(1);
                    int valueStart = merged.IndexOf("Apple", StringComparison.Ordinal);
                    Check(valueStart > 0, $"B4 结果窗：合并行包含左右列（{merged}）");
                    if (valueStart <= 0) continue;
                    Point? left = CharCenter(1, 1);
                    Point? right = CharCenter(1, valueStart + 2);
                    if (left is { } lp)
                    {
                        ClickSource(lp);
                        Check(Caret() == (1, 1), $"B4 结果窗 zoom {zoom}：合并行左列命中左列（{Caret()}）");
                    }

                    if (right is { } rp)
                    {
                        ClickSource(rp);
                        Check(Caret() == (1, valueStart + 2),
                            $"B4 结果窗 zoom {zoom}：合并行右列命中右列（{Caret()}）");
                    }

                    Point? rightStart = CharCenter(1, valueStart);
                    if (rightStart is { } rs)
                    {
                        DragSource(rs, LineEndPoint(1));
                        Check(SelectionText() == merged[valueStart..],
                            $"B4 结果窗 zoom {zoom}：合并行右列拖动只选右列文本（{SelectionText()}）");
                    }
                }
            }

            // ---- 译文层选区：原图作底 + 智能合并层，真实鼠标拖动命中左右列 ----
            object layer = Field(window, "_layer");
            string[] translated =
            {
                "标题 2026", "名称 Apple 12", "数量 Total 34", "规格 Fast 56", "模式 Auto 78", "页脚 56",
            };
            canvasType.GetMethod("SetTranslation", Inst)!.Invoke(canvas,
                new object?[] { translated, layer, true, null });
            WaitIdle();
            Check((bool)canvasType.GetProperty("ShowingTranslation", Inst)!.GetValue(canvas)!,
                "B4 结果窗：切到译文层");
            if ((bool)canvasType.GetProperty("ShowingTranslation", Inst)!.GetValue(canvas)! &&
                LineCount() >= 6)
            {
                SetZoom(0.8);
                int valueStart = translated[1].IndexOf("Apple", StringComparison.Ordinal);
                Point? right = CharCenter(1, valueStart);
                if (right is { } rp)
                {
                    DragSource(rp, LineEndPoint(1));
                    string selected = (string)canvasType.GetProperty("TranslationSelectionText", Inst)!
                        .GetValue(canvas)!;
                    Check(selected == translated[1][valueStart..],
                        $"B4 结果窗：译文层合并行右列拖动选区一致（{selected}）");
                }

                // 译文层拖出画布释放安全
                Point? start = CharCenter(0, 0);
                if (start is { } st)
                {
                    Thread.Sleep(560);
                    Point screenFrom = ScreenOf(st);
                    Point screenOut = canvas.PointToScreen(new Point(canvas.ActualWidth + 80,
                        canvas.ActualHeight + 60));
                    MoveTo(screenFrom, 80);
                    mouse_event(LeftDown, 0, 0, 0, (UIntPtr)0x1234ABCD);
                    Thread.Sleep(45);
                    Pump(window);
                    MoveTo(screenOut, 90);
                    mouse_event(LeftUp, 0, 0, 0, (UIntPtr)0x1234ABCD);
                    Thread.Sleep(140);
                    Pump(window);
                    Check(!canvas.IsMouseCaptured, "B4 结果窗：译文层拖出画布松手释放捕获");
                    Check(!(bool)canvasType.GetField("_translationDragging", Inst)!.GetValue(canvas)!,
                        "B4 结果窗：译文层拖出画布松手复位拖动状态");
                    string selected = (string)canvasType.GetProperty("TranslationSelectionText", Inst)!
                        .GetValue(canvas)!;
                    Check(selected.Length > 0, $"B4 结果窗：译文层拖出画布仍有夹取选区（{selected}）");
                }
            }

            Save(Render(window), System.IO.Path.Combine(_outDir, "result-selection-b4.png"));
        }
        finally
        {
            canvasType.GetMethod("SetTranslation", Inst)!.Invoke(canvas, new object?[] { null, null, false, null });
            recognitionStoreType.GetMethod("SetFormatting", Stat)!.Invoke(null, new object[] { "none" });
            recognitionStoreType.GetMethod("SetPunctuation", Stat)!.Invoke(null, new object[] { "none" });
            SetTopmost(window, false);
            window.Close();
            PumpFor(150);
        }
    }
}
