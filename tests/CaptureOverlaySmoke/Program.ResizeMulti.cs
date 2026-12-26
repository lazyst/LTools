using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LTools.Views.CapturePro;

namespace CaptureOverlaySmoke;

/// <summary>
/// 默认「移动」工具拖边框 / 四角改尺寸 + 「选择元素」空白拖框选多枚标注并整体平移。
/// </summary>
/// <remarks>
/// 纯几何（八个把手命中 / 角优先 / 最小尺寸 / 归一化 / 整组平移一步撤销）在
/// <c>--selftest</c> 的「选区把手」一组里断言；这里只验**真窗口 + 真鼠标**，
/// 并把四张验收截图写到 <c>%TEMP%\opencode\capture-resize-multiselect</c>。
/// </remarks>
internal static partial class Program
{
    private static readonly string _shotDir =
        Path.Combine(Path.GetTempPath(), "opencode", "capture-resize-multiselect");

    private static void ResizeMultiSection()
    {
        const BindingFlags Inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        const int width = 1200, height = 800;

        Directory.CreateDirectory(_shotDir);

        var shot = BuildShot(width, height);
        var window = NewOverlay(shot, new System.Drawing.Rectangle(0, 0, width, height));

        try
        {
            window.Show();
            window.Activate();
            Pump(window);

            var selField = typeof(CaptureOverlayWindow).GetField("_sel", Inst)!;
            var selectedField = typeof(CaptureOverlayWindow).GetField("_selected", Inst)!;
            var toolType = typeof(CaptureOverlayWindow).Assembly
                .GetType("LTools.Features.CapturePro.CaptureTool")!;

            Rect Sel() => selField.GetValue(window) as Rect? ?? Rect.Empty;
            int SelectedCount() => ((IList)selectedField.GetValue(window)!).Count;
            string DragMode() => Field(window, "_drag")!.ToString()!;
            bool MoveMode() => (bool)Field(window, "_moveMode")!;
            object Tool(string name) => Enum.Parse(toolType, name);
            void Select(string name) => InvokeWith(window, "SetTool", Tool(name));

            var doc = typeof(CaptureOverlayWindow).GetProperty("Document", Inst)!.GetValue(window)!;
            var marks = (IList)doc.GetType().GetProperty("Marks")!.GetValue(doc)!;
            int UndoCount() => ((IList)doc.GetType().GetProperty("UndoStack")!.GetValue(doc)!).Count;
            IReadOnlyList<Point> MarkPoints(int index) =>
                (IReadOnlyList<Point>)marks[index]!.GetType().GetProperty("Points")!
                    .GetValue(marks[index])!;

            void MoveTo(Point dip, int settle = 25)
            {
                Point at = window.PointToScreen(dip);
                SetCursorPos((int)Math.Round(at.X), (int)Math.Round(at.Y));
                Thread.Sleep(settle);
                Pump(window);
            }

            void PressAt(Point dip)
            {
                MoveTo(dip, 110);
                mouse_event(LeftDown, 0, 0, 0, (UIntPtr)0x1234ABCD);
                Thread.Sleep(60);
                Pump(window);
            }

            void Release()
            {
                mouse_event(LeftUp, 0, 0, 0, (UIntPtr)0x1234ABCD);
                Thread.Sleep(200);
                Pump(window);
            }

            void Drag(Point from, Point to, int steps = 10)
            {
                PressAt(from);
                for (int i = 1; i <= steps; i++)
                {
                    double t = (double)i / steps;
                    MoveTo(new Point(from.X + (to.X - from.X) * t, from.Y + (to.Y - from.Y) * t), 20);
                }

                Release();
            }

            string? SizeText(string name) => (Field(window, name) as TextBlock)?.Text;

            // ============ ① 默认工具就是「移动」；鼠标停在右边框上 = 水平缩放指针 ============
            Check(MoveMode(), "打开覆盖层默认停在「移动」");
            SetSelection(window, new Rect(200, 150, 400, 300));
            Pump(window);

            MoveTo(new Point(599, 300), 140);
            Check(ReferenceEquals(window.Cursor, Cursors.SizeWE), "停在右边框上：光标变成水平缩放（SizeWE）");
            SaveScreen(window, Path.Combine(_shotDir, "1-hover-right-edge.png"));

            MoveTo(new Point(599, 449), 120);
            Check(ReferenceEquals(window.Cursor, Cursors.SizeNWSE), "停在右下角：光标变成对角缩放（SizeNWSE）");
            MoveTo(new Point(201, 151), 120);
            Check(ReferenceEquals(window.Cursor, Cursors.SizeNWSE), "停在左上角：光标变成对角缩放（SizeNWSE）");
            MoveTo(new Point(400, 149), 120);
            Check(ReferenceEquals(window.Cursor, Cursors.SizeNS), "停在上边框：光标变成垂直缩放（SizeNS）");
            MoveTo(new Point(400, 300), 120);
            Check(ReferenceEquals(window.Cursor, Cursors.SizeAll), "停在框内：光标是移动手型");

            // 框内拖动仍然 = 移动（不是改尺寸）
            Rect before = Sel();
            Drag(new Point(400, 300), new Point(440, 320));
            Check(DragMode() == "None", "框内拖完手势收尾");
            Check(Math.Abs(Sel().Width - before.Width) < 1 && Math.Abs(Sel().Height - before.Height) < 1,
                $"框内拖动只挪位置，不改尺寸（{before.Width:0.#}×{before.Height:0.#} → {Sel().Width:0.#}×{Sel().Height:0.#}）");
            Check(Math.Abs(Sel().X - (before.X + 40)) < 4 && Math.Abs(Sel().Y - (before.Y + 20)) < 4,
                $"框内拖动跟着指针走了 +40 / +20（{before.TopLeft} → {Sel().TopLeft}）");

            // ============ ② 拖右边框：尺寸徽标跟着变（拖动中就截一张） ============
            SetSelection(window, new Rect(200, 150, 400, 300));
            Pump(window);
            string? widthBefore = SizeText("SelWText");
            int badgeBefore = int.TryParse(widthBefore, out int w0) ? w0 : -1;

            PressAt(new Point(599, 300));
            Check(DragMode() == "Resize", "按在右边框上进入「改尺寸」而不是「移动」" + DragMode());
            for (int i = 1; i <= 10; i++) MoveTo(new Point(599 + 12 * i, 300), 22);
            Check(Math.Abs(Sel().Width - 520) < 4, $"拖右边框：宽度 400 → {Sel().Width:0.#}");
            string? widthDuring = SizeText("SelWText");
            Check(int.TryParse(widthDuring, out int w1) && w1 > badgeBefore,
                $"拖动中尺寸徽标跟着变（{widthBefore} → {widthDuring}）");
            SaveScreen(window, Path.Combine(_shotDir, "2-resizing-with-badge.png"));
            Release();
            Check(DragMode() == "None", "松手结束改尺寸");
            Check(Math.Abs(Sel().Width - 520) < 4, $"松手后宽度留着：{Sel().Width:0.#}");

            // 拖右下角：宽高一起变
            SetSelection(window, new Rect(200, 150, 400, 300));
            Pump(window);
            Drag(new Point(599, 449), new Point(679, 529));
            Check(Math.Abs(Sel().Width - 480) < 5 && Math.Abs(Sel().Height - 380) < 5,
                $"拖右下角：宽高一起变大（{Sel().Width:0.#}×{Sel().Height:0.#}）");
            Check(Math.Abs(Sel().X - 200) < 1.5 && Math.Abs(Sel().Y - 150) < 1.5,
                $"拖右下角只动右下（左上还在 {Sel().TopLeft}）");

            // 再拖回小：改小也要能改
            Drag(new Point(679, 529), new Point(579, 449));
            Check(Math.Abs(Sel().Width - 380) < 6 && Math.Abs(Sel().Height - 300) < 6,
                $"同一对角再拖回来：宽高变小（{Sel().Width:0.#}×{Sel().Height:0.#}）");

            // 拖过头：不小于最小尺寸、不出现负宽高
            Drag(new Point(579, 449), new Point(180, 140));
            Check(Sel().Width > 0 && Sel().Height > 0 && Sel().Width >= 1 && Sel().Height >= 1,
                $"拖过头也不翻面 / 不出现 0 或负数（{Sel().Width:0.#}×{Sel().Height:0.#}）");

            // ============ ③ Esc 取消本次调整：回到按下前，覆盖层留着 ============
            SetSelection(window, new Rect(200, 150, 400, 300));
            Pump(window);
            Rect press = Sel();
            PressAt(new Point(599, 300));
            for (int i = 1; i <= 8; i++) MoveTo(new Point(599 + 15 * i, 300), 20);
            Check(Sel().Width > press.Width + 50, $"Esc 之前确实拖大了（{press.Width:0.#} → {Sel().Width:0.#}）");
            RaiseEscape(window);
            Pump(window);
            Check(window.IsVisible, "Esc 取消这次调整：覆盖层没退出");
            Check(Math.Abs(Sel().Width - press.Width) < 1.5 && Math.Abs(Sel().X - press.X) < 1.5,
                $"Esc 之后框回到按下前（{Sel()}）");
            Release();
            Check(DragMode() == "None", "Esc 之后手势已经结束");

            // ============ ④ 「选择元素」空白拖 = 框选两枚标注 ============
            SetSelection(window, new Rect(200, 150, 600, 400));
            Pump(window);

            Select("Arrow");
            Drag(new Point(300, 250), new Point(450, 300));
            Drag(new Point(500, 380), new Point(660, 430));
            Check(marks.Count >= 2, $"先画了两条箭头（实际 {marks.Count} 条标注）");
            int first = marks.Count - 2, second = marks.Count - 1;

            Select("Select");
            Pump(window);

            // 空白处按下拖出矩形：两条都框进去
            Drag(new Point(260, 220), new Point(700, 450));
            Check(SelectedCount() == 2, $"空白拖动框选到两枚标注（实际 {SelectedCount()}）");
            Check(((IList)selectedField.GetValue(window)!).Contains(first) &&
                  ((IList)selectedField.GetValue(window)!).Contains(second), "框到的正是那两条箭头");
            Invoke(window, "HidePicker");     // 光标旁那块色卡会盖住标注，截图前收起来
            Pump(window);
            SaveScreen(window, Path.Combine(_shotDir, "3-marquee-two-marks.png"));

            // ============ ⑤ 拖任一选中项 = 整体平移，一次撤销全回来 ============
            Point[] a0 = MarkPoints(first).ToArray(), b0 = MarkPoints(second).ToArray();
            int undoBefore = UndoCount();
            Point grab = a0[0];

            PressAt(new Point(grab.X + 2, grab.Y + 2));
            Check(DragMode() == "Mark", "按在选中项上 = 拖动标注" + DragMode());
            for (int i = 1; i <= 10; i++) MoveTo(new Point(grab.X + 2 + 4 * i, grab.Y + 2 + 2.5 * i), 22);
            Release();

            Point[] a1 = MarkPoints(first).ToArray(), b1 = MarkPoints(second).ToArray();
            Vector da = a1[0] - a0[0], db = b1[0] - b0[0];
            Check(da.Length > 20, $"拖的那条跟着走了（{da}）");
            Check(Math.Abs(da.X - db.X) < 1 && Math.Abs(da.Y - db.Y) < 1,
                $"没按的那条走同样的位移（{da} / {db}）");
            Check(Math.Abs((b1[0] - a1[0]).X - (b0[0] - a0[0]).X) < 0.5 &&
                  Math.Abs((b1[0] - a1[0]).Y - (b0[0] - a0[0]).Y) < 0.5,
                "两条的相对位置不变");
            Check(UndoCount() == undoBefore + 1, $"整体平移只占一步撤销（{undoBefore} → {UndoCount()}）");

            // 截图前把光标旁那块色卡收起来：它会盖住刚挪过去的那一条
            Invoke(window, "HidePicker");
            Pump(window);
            SaveScreen(window, Path.Combine(_shotDir, "4-group-moved.png"));

            doc.GetType().GetMethod("Undo")!.Invoke(doc, null);
            Invoke(window, "RefreshMarks");
            Pump(window);
            Check(MarkPoints(first)[0] == a0[0] && MarkPoints(second)[0] == b0[0],
                "一步撤销把两条都退回原位");

            // ============ ⑥ 点空白 = 清空选择 ============
            Drag(new Point(260, 220), new Point(700, 450));
            Check(SelectedCount() == 2, "再框一次还是两条");
            PointScreen(window, new Point(720, 500), 120);
            mouse_event(LeftDown, 0, 0, 0, (UIntPtr)0x1234ABCD);
            Thread.Sleep(80);
            mouse_event(LeftUp, 0, 0, 0, (UIntPtr)0x1234ABCD);
            Thread.Sleep(220);
            Pump(window);
            Check(SelectedCount() == 0, $"点空白清空选择（实际 {SelectedCount()}）");

            // ============ ⑦ 单击命中只选它（单选保留） ============
            Point single = MarkPoints(first)[0];
            PointScreen(window, new Point(single.X + 2, single.Y + 2), 120);
            mouse_event(LeftDown, 0, 0, 0, (UIntPtr)0x1234ABCD);
            Thread.Sleep(80);
            mouse_event(LeftUp, 0, 0, 0, (UIntPtr)0x1234ABCD);
            Thread.Sleep(220);
            Pump(window);
            Check(SelectedCount() == 1, $"单击命中一条只选它（实际 {SelectedCount()}）");

            Check(System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.None,
                $"跑完没有残留的修饰键（{System.Windows.Input.Keyboard.Modifiers}）");
        }
        finally
        {
            try { window.Close(); } catch { /* 已关 */ }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CURSORINFO
    {
        public int cbSize;
        public int flags;
        public IntPtr hCursor;
        public POINT ptScreenPos;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorInfo(ref CURSORINFO info);

    [DllImport("user32.dll")]
    private static extern bool DrawIconEx(IntPtr hdc, int x, int y, IntPtr hIcon, int cx, int cy,
        int step, IntPtr brush, int flags);

    /// <summary>把覆盖层那一块屏幕连同**真鼠标指针**存成 png（验收截图要看得见光标形状）。</summary>
    private static void SaveScreen(Window window, string path)
    {
        Point topLeft = window.PointToScreen(new Point(0, 0));
        Point bottomRight = window.PointToScreen(new Point(window.ActualWidth, window.ActualHeight));
        int w = Math.Max(1, (int)Math.Round(bottomRight.X - topLeft.X));
        int h = Math.Max(1, (int)Math.Round(bottomRight.Y - topLeft.Y));

        using var bitmap = new System.Drawing.Bitmap(w, h);
        using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
        {
            graphics.CopyFromScreen((int)Math.Round(topLeft.X), (int)Math.Round(topLeft.Y), 0, 0,
                new System.Drawing.Size(w, h));

            var info = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
            if (GetCursorInfo(ref info) && info.flags == 1 && info.hCursor != IntPtr.Zero)
            {
                IntPtr hdc = graphics.GetHdc();
                try
                {
                    DrawIconEx(hdc, info.ptScreenPos.X - (int)Math.Round(topLeft.X),
                        info.ptScreenPos.Y - (int)Math.Round(topLeft.Y), info.hCursor, 0, 0, 0,
                        IntPtr.Zero, 3 /* DI_NORMAL */);
                }
                finally
                {
                    graphics.ReleaseHdc(hdc);
                }
            }
        }

        bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        Console.WriteLine("写出 " + path);
    }
}
