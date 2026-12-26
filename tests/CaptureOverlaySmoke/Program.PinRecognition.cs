using System;
using System.Collections.Generic;
using System.IO;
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
/// 贴图「显示文字」关闭态 / 文字层与「重复内容」（P9-d2，照上游 <c>pin_to_screen/*</c>）：
/// 关闭态纯原图（文字位置上拖动移动窗口）、开启后文字能直接拖选 + 复制、重复内容四动作、
/// 抖动提醒、关掉自动缩小按 100% 贴出。
/// </summary>
/// <remarks>
/// 识别本身不跑：夹具 <c>OcrFixture</c> 直接灌一份结果，与真识别走同一条 <c>StoreOcrResult</c> 路径。
/// 拖选 / 点工具条都是真鼠标。配置根指到本段临时目录，收尾恢复并删掉本段建的贴图记录。
/// </remarks>
internal static partial class Program
{
    private static void PinRecognitionSection(BitmapSource image)
    {
        const BindingFlags Stat = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        const BindingFlags Inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        var asm = typeof(CaptureOverlayWindow).Assembly;
        var manager = asm.GetType("LTools.Features.CapturePro.CapturePinManager")!;
        var pinSettingsType = asm.GetType("LTools.Features.CapturePro.PinSettings")!;
        var identity = asm.GetType("LTools.Features.CapturePro.PinContentIdentity")!;
        var store = asm.GetType("LTools.Features.CapturePro.PinStore")!;
        var resultType = asm.GetType("LTools.Features.CapturePro.RecognizeResult")!;
        var lineType = asm.GetType("LTools.Features.OcrLineBox")!;
        var quadType = asm.GetType("LTools.Features.TextQuad")!;
        var configStoreType = asm.GetType("LTools.Features.ConfigStore")!;
        var pinType = asm.GetType("LTools.Views.CapturePro.CapturePinWindow")!;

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

        void PinSet(string method, params object?[] args) =>
            pinSettingsType.GetMethod(method, Stat)!.Invoke(null, args);

        void Invalidate() => pinSettingsType.GetMethod("Invalidate", Stat)!.Invoke(null, null);
        var configPathProp = configStoreType.GetProperty("ConfigPath")!;
        var configPathSet = configPathProp.GetSetMethod(true)!;
        string oldConfigPath = (string)configPathProp.GetValue(null)!;

        string configRoot = Path.Combine(_outDir, "pinrecognition-config");
        if (Directory.Exists(configRoot)) Directory.Delete(configRoot, true);
        Directory.CreateDirectory(Path.Combine(configRoot, "configs"));
        string configPath = Path.Combine(configRoot, "LTools.json");

        // 上一节可能还留着贴图：先全关
        manager.GetMethod("CloseAll", Stat)!.Invoke(null, null);

        var created = new List<string>();
        Window? pin = null;
        Window? dup = null;
        Window? big = null;

        configPathSet.Invoke(null, new object[] { configPath });
        Invalidate();

        try
        {
            // 回到上游默认（自动缩小开、重复内容「抖一下」）
            PinSet("SetAutoResizeWindow", true);
            PinSet("SetDuplicateMode", "shake_window");
            Invalidate();

            // ============ ① 关闭态 = 纯原图：不铺任何文字层，拖动移动窗口 ============
            pin = manager.GetMethod("Pin")!.Invoke(null,
                    new object[] { image, new Int32Rect(300, 200, image.PixelWidth, image.PixelHeight), "screenshot", null })
                as Window;
            Check(pin != null && pin.IsVisible, "贴图划选：先贴一张图");
            if (pin == null) return;
            created.Add((string)pin.GetType().GetProperty("PinId", Inst)!.GetValue(pin)!);

            var type = pin.GetType();
            object Call(string name, params object[] args) => type.GetMethod(name, Inst)!.Invoke(pin, args);
            bool Active() => (bool)type.GetProperty("AnnotationOverlayVisible", Inst)!.GetValue(pin)!;
            bool Mode() => (bool)type.GetProperty("OcrMode", Inst)!.GetValue(pin)!;
            string SelectionText() => (string)type.GetProperty("OcrSelectionText", Inst)!.GetValue(pin)!;
            string Phase() => type.GetProperty("OcrPhase", Inst)!.GetValue(pin)!.ToString()!;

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

            string Clip()
            {
                for (int i = 0; i < 20; i++)
                {
                    try { return Clipboard.GetText(); }
                    catch { Thread.Sleep(30); }
                }

                return "";
            }

            var canvas = (FrameworkElement)Field(pin, "OcrCanvas")!;
            var canvasType = canvas.GetType();
            var selectionBar = (FrameworkElement)Field(pin, "SelectionBar")!;

            Wait(150);
            Layout();

            // 还没识别 / 关闭态：完全收起，没有任何可划选层
            Check(!Mode(), "贴图关闭态：默认不在文字层");
            Check(!Active(), "贴图关闭态：没注记就不铺标注覆盖层");
            Check(canvas.Visibility == Visibility.Collapsed, "贴图关闭态：画布收起（纯原图）");
            Check(selectionBar.Visibility == Visibility.Collapsed, "贴图关闭态：无选区工具条");
            Check(SelectionText().Length == 0, "贴图关闭态：没有选中文字");

            // 关闭态在（将来的）文字位置上起手拖动：移动窗口，不选中任何文字
            double scale = (double)Field(pin, "_scale")!;
            if (scale <= 0) scale = 1;
            int ox = (int)Math.Round(pin.Left * scale);
            int oy = (int)Math.Round(pin.Top * scale);
            double beforeLeft = pin.Left, beforeTop = pin.Top;
            SetCursorPos(ox + 60, oy + 54);
            Wait(60);
            mouse_event(0x0002 /* 左键按下 */, 0, 0, 0, (UIntPtr)0x1234ABCD);
            Wait(40);
            SetCursorPos(ox + 92, oy + 74);
            Wait(80);
            mouse_event(0x0004 /* 左键抬起 */, 0, 0, 0, (UIntPtr)0x1234ABCD);
            Wait(150);
            Check(Math.Abs(pin.Left - beforeLeft) > 2 || Math.Abs(pin.Top - beforeTop) > 2,
                $"贴图关闭态：文字位置起手拖动移动的是窗口（{beforeLeft:0.#},{beforeTop:0.#} -> {pin.Left:0.#},{pin.Top:0.#}）");
            Check(SelectionText().Length == 0, "贴图关闭态：拖动不会产生文字选区");
            Check(selectionBar.Visibility == Visibility.Collapsed, "贴图关闭态：拖动后仍无工具条");

            // 灌夹具并点「显示文字」：文字层正常铺出来、可划选
            object fixture = Fixture("第一行文字\n第二行文字\n第三行文字",
                Line("第一行文字", 24, 40, 200, 28),
                Line("第二行文字", 24, 90, 220, 28),
                Line("第三行文字", 24, 140, 180, 28));
            type.GetField("OcrFixture", Inst)!.SetValue(pin, fixture);
            Call("ToggleOcrMode");
            Wait(180);
            Layout();

            Check(Mode(), "贴图文字层：点「显示文字」进入文字层");
            Check(Phase() == "Ready", $"贴图文字层：有了识别结果（实际 {Phase()}）");
            Check(canvas.Visibility == Visibility.Visible, "贴图文字层：画布显示出来");
            Check(canvas.IsHitTestVisible, "贴图文字层：画布能接鼠标（要划选）");
            Check(!(bool)canvasType.GetProperty("AnnotationsOnly", Inst)!.GetValue(canvas)!,
                "贴图文字层：是完整文字层，不是只画标注模式");
            Check(!Active(), "贴图文字层：开着时不铺关闭态覆盖层");
            Check(selectionBar.Visibility == Visibility.Collapsed, "贴图文字层：还没选时无工具条");

            // 原图作底：左上角是深色底（白纸页会是白的）
            var shot = Render(pin);
            Save(shot, Path.Combine(_outDir, "pin-recognition-text.png"));
            var pagePixel = new byte[4];
            shot.CopyPixels(new Int32Rect(3, 3, 1, 1), pagePixel, 4, 0);
            Check(pagePixel[2] < 120 && pagePixel[1] < 120 && pagePixel[0] < 120,
                $"贴图文字层：原图作底，不铺白纸（{pagePixel[2]},{pagePixel[1]},{pagePixel[0]}）");

            // ============ ② 真鼠标拖选文字 ============
            scale = (double)Field(pin, "_scale")!;
            if (scale <= 0) scale = 1;
            ox = (int)Math.Round(pin.Left * scale);
            oy = (int)Math.Round(pin.Top * scale);
            beforeLeft = pin.Left;
            beforeTop = pin.Top;
            SetCursorPos(ox + 60, oy + 54);          // 第 1 行中间
            Wait(60);
            mouse_event(0x0002, 0, 0, 0, (UIntPtr)0x1234ABCD);
            Wait(40);
            SetCursorPos(ox + 180, oy + 104);        // 拖到第 2 行
            Wait(80);
            mouse_event(0x0004, 0, 0, 0, (UIntPtr)0x1234ABCD);
            Wait(160);

            Check(Math.Abs(pin.Left - beforeLeft) < 0.5 && Math.Abs(pin.Top - beforeTop) < 0.5,
                $"贴图文字层：文字上拖动选字不搬窗口（{pin.Left:0.#},{pin.Top:0.#}）");
            string selection = SelectionText();
            Check(selection.Length > 0, $"贴图文字层：真鼠标拖过之后选中了「{selection}」");
            Check(selectionBar.Visibility == Visibility.Visible, "贴图文字层：选中后选区旁出现复制 / 标注工具条");
            Check(canvas.Visibility == Visibility.Visible, "贴图文字层：有选区时画布仍在");

            // ============ ③ 工具条上的「复制 / ✕」 ============
            var copyBtn = (Button)Field(pin, "SelectionCopyBtn")!;
            var clearBtn = (Button)Field(pin, "SelectionClearBtn")!;

            try { Clipboard.Clear(); } catch { /* 被别的程序占着 */ }
            copyBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(120);
            Check(Clip() == selection, $"贴图文字层：点工具条「复制」拿到「{selection}」");

            clearBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(100);
            Check(SelectionText().Length == 0, "贴图文字层：点 ✕ 清掉选区");
            Check(selectionBar.Visibility == Visibility.Collapsed, "贴图文字层：清掉选区后工具条收起");

            // ============ ④ 关闭「显示文字」：纯原图，文字位置上拖动还是移动窗口 ============
            Call("ToggleOcrMode");
            Wait(140);
            Layout();
            Check(!Mode(), "贴图关闭态：再点「显示文字」退出文字层");
            Check(canvas.Visibility == Visibility.Collapsed, "贴图关闭态：画布收起，不再画文字");
            Check(!(bool)canvasType.GetProperty("AnnotationsOnly", Inst)!.GetValue(canvas)!,
                "贴图关闭态：不是只画标注模式");
            Check(!Active(), "贴图关闭态：无注记不铺覆盖层");
            Check(SelectionText().Length == 0, "贴图关闭态：退出时清空选区");
            Check(selectionBar.Visibility == Visibility.Collapsed, "贴图关闭态：无工具条");

            beforeLeft = pin.Left;
            beforeTop = pin.Top;
            SetCursorPos(ox + 60, oy + 54);
            Wait(60);
            mouse_event(0x0002, 0, 0, 0, (UIntPtr)0x1234ABCD);
            Wait(40);
            SetCursorPos(ox + 92, oy + 74);
            Wait(80);
            mouse_event(0x0004, 0, 0, 0, (UIntPtr)0x1234ABCD);
            Wait(150);
            Check(Math.Abs(pin.Left - beforeLeft) > 2 || Math.Abs(pin.Top - beforeTop) > 2,
                $"贴图关闭态：文字位置起手拖动移动的是窗口（{beforeLeft:0.#},{beforeTop:0.#} -> {pin.Left:0.#},{pin.Top:0.#}）");
            Check(SelectionText().Length == 0, "贴图关闭态：不会选中到文字");
            Check(selectionBar.Visibility == Visibility.Collapsed, "贴图关闭态：不会冒出工具条");

            // 关闭态滚轮照常缩放
            double closedZoom = (double)Field(pin, "_zoom")!;
            SetCursorPos((int)Math.Round((pin.Left + pin.Width / 2) * scale),
                (int)Math.Round((pin.Top + pin.Height / 2) * scale));
            Wait(60);
            mouse_event(0x0800 /* 滚轮 */, 0, 0, 120, (UIntPtr)0x1234ABCD);
            Wait(140);
            Check(Math.Abs((double)Field(pin, "_zoom")! - closedZoom) > 0.001,
                "贴图关闭态：滚轮照常缩放");

            type.GetField("OcrFixture", Inst)!.SetValue(pin, null);

            // ============ ⑤ 抖动提醒 ============
            double origin = pin.Left;
            Call("ShakeForAttention");
            Check((bool)type.GetProperty("AttentionShaking", Inst)!.GetValue(pin)!,
                "抖动提醒：调一下就抖起来");
            Wait(120);
            Wait(400);
            Check(!(bool)type.GetProperty("AttentionShaking", Inst)!.GetValue(pin)!,
                "抖动提醒：300ms 之后自己停");
            Check(Math.Abs(pin.Left - origin) < 0.5, $"抖动提醒：停后回到原位（{pin.Left:0.#} vs {origin:0.#}）");

            // 锁定的贴图不抖
            type.GetMethod("SetLocked", Inst)!.Invoke(pin, new object[] { true });
            Call("ShakeForAttention");
            Check(!(bool)type.GetProperty("AttentionShaking", Inst)!.GetValue(pin)!,
                "抖动提醒：锁定的贴图不抖");
            type.GetMethod("SetLocked", Inst)!.Invoke(pin, new object[] { false });

            // ============ ⑥ 重复内容四动作 ============
            manager.GetMethod("CloseAll", Stat)!.Invoke(null, null);
            Wait(120);

            string key = (string)CallStatic(identity, "ClipboardKey", 1234u)!;
            Check((bool)CallStatic(identity, "IsClipboardKey", key)!, "重复内容：剪贴板身份认得出");

            Window PinDup(string sourceKey)
            {
                var w = manager.GetMethod("PinClipboardImage")!.Invoke(null,
                    new object[] { image, 1.0, new Rect(0, 0, 1920, 1020), "clipboard", null, sourceKey }) as Window;
                if (w != null)
                {
                    created.Add((string)w.GetType().GetProperty("PinId", Inst)!.GetValue(w)!);
                    Pump(w);
                }

                return w!;
            }

            string Outcome(string sourceKey) =>
                CallStatic(manager, "HandleDuplicate", sourceKey)!.ToString()!;

            // 第一次贴：没有重复
            dup = PinDup(key);
            Check(dup != null, "重复内容：第一张贴出来");
            Wait(100);
            Check(Outcome(key) == "Handled" || Outcome(key) == "Proceed", "重复内容：有身份时能判定");

            // 照常再贴
            PinSet("SetDuplicateMode", "repeat_action");
            Invalidate();
            Check(Outcome(key) == "Proceed", "重复内容「照常再贴」= 放行");

            // 抖一下已有的那张
            PinSet("SetDuplicateMode", "shake_window");
            Invalidate();
            int beforeCount = (int)manager.GetProperty("Count", Stat)!.GetValue(null)!;
            Check(Outcome(key) == "Handled", "重复内容「抖一下」= 拦下、不新建");
            Check((int)manager.GetProperty("Count", Stat)!.GetValue(null)! == beforeCount,
                "重复内容「抖一下」：窗口数量不变");
            Check((bool)dup.GetType().GetProperty("AttentionShaking", Inst)!.GetValue(dup)!,
                "重复内容「抖一下」：已有的那张抖起来");
            Wait(420);

            // 不贴
            PinSet("SetDuplicateMode", "none");
            Invalidate();
            Check(Outcome(key) == "Handled", "重复内容「不贴」= 拦下");
            Check((int)manager.GetProperty("Count", Stat)!.GetValue(null)! == beforeCount,
                "重复内容「不贴」：窗口数量不变");

            // 贴回最近关闭
            PinSet("SetDuplicateMode", "restore_last_closed_window");
            Invalidate();
            Check(Outcome(key) == "Handled", "重复内容「贴回最近关闭」= 拦下");

            // 没有身份（截图 / 历史贴图）时永远放行
            Check(Outcome("") == "Proceed", "重复内容：没有身份的贴图永远放行");

            // ============ ⑦ 关掉自动缩小：大图按 100% 贴出 ============
            PinSet("SetDuplicateMode", "repeat_action");   // 免得被重复规则拦住
            PinSet("SetAutoResizeWindow", false);
            Invalidate();

            var wide = new WriteableBitmap(3000, 2000, 96, 96, PixelFormats.Pbgra32, null);
            wide.Freeze();

            Window MakeBig()
            {
                var w = manager.GetMethod("PinClipboardImage")!.Invoke(null,
                    new object[] { wide, 1.0, new Rect(0, 0, 1920, 1020), "clipboard", null, "" }) as Window;
                if (w != null)
                {
                    created.Add((string)w.GetType().GetProperty("PinId", Inst)!.GetValue(w)!);
                    Pump(w);
                }

                return w!;
            }

            big = MakeBig();
            Check(big != null && big.IsVisible, "自动缩小：大图也能贴出来");
            if (big != null)
            {
                double zoom = (double)Field(big, "_zoom")!;
                double baseWidth = (double)Field(big, "_baseWidth")!;
                Check(Math.Abs(zoom - 1.0) < 0.001, $"自动缩小关掉 = 100%（实际 {zoom:0.###}）");
                Check(Math.Abs(baseWidth - 3000) < 2,
                    $"自动缩小关掉：内容按原始尺寸（{baseWidth:0.#}）");
                big.GetType().GetMethod("RequestUserClose", Inst)!.Invoke(big, null);
                big = null;
            }

            // 打开自动缩小：同一张大图会等比缩到工作区里
            PinSet("SetAutoResizeWindow", true);
            Invalidate();
            big = MakeBig();
            Check(big != null, "自动缩小：打开后也能贴出来");
            if (big != null)
            {
                double zoom = (double)Field(big, "_zoom")!;
                Check(zoom < 1.0, $"自动缩小打开：大图等比缩到工作区里（{zoom:0.###}）");
                Check(big.Width <= 1920 + 1, $"自动缩小打开：宽度不超过工作区（{big.Width:0.#}）");
            }
        }
        finally
        {

            try { if (pin != null && pin.IsVisible) pin.GetType().GetMethod("RequestUserClose", Inst)!.Invoke(pin, null); }
            catch { /* 已经关了 */ }

            manager.GetMethod("CloseAll", Stat)!.Invoke(null, null);

            foreach (string id in created.Where(id => id.Length > 0).Distinct())
            {
                try { store.GetMethod("Remove", Stat)!.Invoke(null, new object[] { id }); }
                catch { /* 记录可能已经不在了 */ }
            }

            configPathSet.Invoke(null, new object[] { oldConfigPath });
            Invalidate();
            SetCursorPos(40, 40);
        }
    }
}
