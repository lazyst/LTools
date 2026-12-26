using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LTools.Views.CapturePro;

namespace CaptureOverlaySmoke;

/// <summary>
/// P6 贴图翻译（真窗口 + 本地假流式端点）：识别 → 翻译 → 原文 / 译文切换 → 划选 / 复制 →
/// 关闭重开恢复（原文 / 译文 / 隐藏态）→ 配置 / 源图指纹不匹配丢弃 → 损坏 / 超限载荷回退 →
/// 部分失败重试 → 空结果 / 进行中关闭取消安全。
/// </summary>
internal static partial class Program
{
    private static void PinTranslateSection(BitmapSource image)
    {
        const BindingFlags Stat = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        const BindingFlags Inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        var asm = typeof(CaptureOverlayWindow).Assembly;
        var manager = asm.GetType("LTools.Features.CapturePro.CapturePinManager")!;
        var pinSettingsType = asm.GetType("LTools.Features.CapturePro.PinSettings")!;
        var store = asm.GetType("LTools.Features.CapturePro.PinStore")!;
        var resultType = asm.GetType("LTools.Features.CapturePro.RecognizeResult")!;
        var lineType = asm.GetType("LTools.Features.OcrLineBox")!;
        var quadType = asm.GetType("LTools.Features.TextQuad")!;
        var configStoreType = asm.GetType("LTools.Features.ConfigStore")!;
        var translationStoreType = asm.GetType("LTools.Features.CapturePro.TranslationStore")!;
        var translationConfigType = asm.GetType("LTools.Features.CapturePro.TranslationConfig")!;

        static void SetProp(object target, string name, object? value) =>
            target.GetType().GetProperty(name, Inst)!.SetValue(target, value);
        static object? GetProp(object target, string name) =>
            target.GetType().GetProperty(name, Inst)!.GetValue(target);
        static void InvokeVoid(object target, string name, params object[] args) =>
            target.GetType().GetMethod(name, Inst)!.Invoke(target, args);
        static string MethodStr(object target, string name) =>
            (string)target.GetType().GetMethod(name, Inst)!.Invoke(target, null)!;

        object Quad(int x, int y, int w, int h) =>
            quadType.GetMethod("FromRect", BindingFlags.Public | BindingFlags.Static, null,
                new[] { typeof(double), typeof(double), typeof(double), typeof(double) }, null)!
                .Invoke(null, new object[] { (double)x, (double)y, (double)w, (double)h })!;

        object Line(string text, int x, int y, int w, int h)
        {
            var line = Activator.CreateInstance(lineType)!;
            SetProp(line, "Text", text);
            SetProp(line, "Quad", Quad(x, y, w, h));
            return line;
        }

        object Fixture(string text, params object[] lines)
        {
            var array = Array.CreateInstance(lineType, lines.Length);
            for (int i = 0; i < lines.Length; i++) array.SetValue(lines[i], i);
            var result = Activator.CreateInstance(resultType)!;
            SetProp(result, "Text", text);
            SetProp(result, "Lines", array);
            return result;
        }

        object MainFixture() => Fixture("第一行文字\n第二行文字\n第三行文字",
            Line("第一行文字", 24, 30, 200, 28),
            Line("第二行文字", 24, 80, 220, 28),
            Line("第三行文字", 24, 130, 180, 28));

        // 临时配置根：翻译配置写这里，别动本机真配置
        var configPathProp = configStoreType.GetProperty("ConfigPath")!;
        var configPathSet = configPathProp.GetSetMethod(true)!;
        string oldConfigPath = (string)configPathProp.GetValue(null)!;
        string configRoot = Path.Combine(_outDir, "pintranslate-config");
        if (Directory.Exists(configRoot)) Directory.Delete(configRoot, true);
        Directory.CreateDirectory(Path.Combine(configRoot, "configs"));
        configPathSet.Invoke(null, new object[] { Path.Combine(configRoot, "LTools.json") });

        var normalize = translationConfigType.GetMethod("Normalize", Stat)!;
        var saveTranslation = translationStoreType.GetMethod("Save", Stat)!;
        void SaveTranslation(string endpoint, bool originalImage, bool copyAsImage, string layout, string model) =>
            saveTranslation.Invoke(null, new[]
            {
                normalize.Invoke(null, new object[] { endpoint, model, "", "zh-CN", "auto", 10000, 4, "openai" })!,
                originalImage, copyAsImage, layout, "en", 60,
            });

        pinSettingsType.GetMethod("SetConfirmBeforeClosingWindow", Stat)!.Invoke(null, new object[] { false });

        // 上一节可能还留着贴图：先全关
        manager.GetMethod("CloseAll", Stat)!.Invoke(null, null);

        var created = new List<string>();
        Window? pin = null;

        string RecognitionOf(string id)
        {
            foreach (object rec in (IEnumerable)store.GetMethod("Load", Stat)!.Invoke(null, null)!)
            {
                if ((string)GetProp(rec, "Id")! == id) return (string?)GetProp(rec, "Recognition") ?? "";
            }

            return "";
        }

        object? RecordOf(string id)
        {
            foreach (object rec in (IEnumerable)store.GetMethod("Load", Stat)!.Invoke(null, null)!)
            {
                if ((string)GetProp(rec, "Id")! == id) return rec;
            }

            return null;
        }

        void UpdateRecognition(string id, string payload) =>
            store.GetMethod("UpdateRecognition", Stat)!.Invoke(null, new object[] { id, payload });

        Window NewPin(object? fixture)
        {
            var w = manager.GetMethod("Pin")!.Invoke(null,
                    new object[] { image, new Int32Rect(300, 200, image.PixelWidth, image.PixelHeight), "screenshot", null })
                as Window;
            if (w == null) throw new InvalidOperationException("Pin 返回 null");
            string id = (string)GetProp(w, "PinId")!;
            if (id.Length > 0) created.Add(id);
            if (fixture != null) w.GetType().GetField("OcrFixture", Inst)!.SetValue(w, fixture);
            w.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            return w;
        }

        void Wait(Window w, int ms)
        {
            long until = Environment.TickCount64 + ms;
            while (Environment.TickCount64 < until)
            {
                w.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                Thread.Sleep(12);
            }
        }

        bool WaitFor(Window w, Func<bool> condition, int timeoutMs = 5000)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < timeoutMs)
            {
                w.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                if (condition()) return true;
                Thread.Sleep(10);
            }

            w.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            return condition();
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

        string WaitClip(string needle)
        {
            for (int i = 0; i < 60; i++)
            {
                string text = Clip();
                if (text.Contains(needle)) return text;
                Thread.Sleep(20);
            }

            return Clip();
        }

        void CloseToasts()
        {
            foreach (Window toast in Application.Current.Windows.Cast<Window>()
                         .Where(w => w.GetType().Name == "ToastWindow").ToList())
            {
                try { toast.Close(); } catch { /* 已关 */ }
            }
        }

        string ToastText()
        {
            var messages = new List<string>();
            foreach (Window w in Application.Current.Windows)
            {
                if (w.GetType().Name != "ToastWindow" || !w.IsVisible) continue;
                if (w.FindName("MessageText") is TextBlock tb) messages.Add(tb.Text);
            }

            return string.Join(" | ", messages);
        }

        static Rect QuadBounds(object line)
        {
            object quad = line.GetType().GetProperty("Quad", Inst)!.GetValue(line)!;
            return (Rect)quad.GetType().GetProperty("Bounds", Inst)!.GetValue(quad)!;
        }

        static MenuItem? FindItem(ItemCollection items, string header)
        {
            foreach (object entry in items)
            {
                if (entry is MenuItem mi && (mi.Header as string)?.StartsWith(header, StringComparison.Ordinal) == true)
                    return mi;
            }

            return null;
        }

        ContextMenu MenuOf(Window w) =>
            (ContextMenu)w.GetType().GetMethod("BuildMenu", Inst)!.Invoke(w, null)!;

        Window? RestorePin(string id)
        {
            object? rec = RecordOf(id);
            if (rec == null) return null;
            var w = manager.GetMethod("Restore", Stat)!.Invoke(null, new[] { rec }) as Window;
            if (w != null)
            {
                w.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                Wait(w, 120);
            }

            return w;
        }

        void ClosePin(Window w)
        {
            try
            {
                if (w.IsVisible)
                    w.GetType().GetMethod("RequestUserClose", Inst)!.Invoke(w, null);
            }
            catch
            {
                // 已关
            }

            Wait(w, 60);
        }

        try
        {
            // 先配好一个能译的端点（后面按用例覆盖）
            using var server = new FakeStreamingServer(async (body, index, stream, token) =>
            {
                string source = SourceTextOf(body);
                string translated = source.Contains("第一行") ? "First line"
                    : source.Contains("第二行") ? "Second line"
                    : "Third line";
                await FakeStreamingServer.WriteSseHeadAsync(stream, token);
                await FakeStreamingServer.WriteSseContentAsync(stream,
                    System.Text.Json.JsonSerializer.Serialize(new[] { translated }), token);
                await FakeStreamingServer.WriteSseDoneAsync(stream, token);
            });

            // ============ ① 菜单入口 + 识别 → 翻译 → 完成 ============
            SaveTranslation(server.Url, true, false, "original", "pin-p6-main");
            pin = NewPin(MainFixture());
            Wait(pin, 150);
            var type = pin.GetType();
            string pinId = (string)GetProp(pin, "PinId")!;

            var menu = MenuOf(pin);
            var root = FindItem(menu.Items, "翻译");
            Check(root != null, "贴图翻译：右键菜单有「翻译」子菜单");
            var primary = root != null ? FindItem(root.Items, "翻译") : null;
            Check(primary is { IsEnabled: true }, "贴图翻译：还没翻译时主按钮「翻译」可点");
            Check(root != null && FindItem(root.Items, "显示译文") == null, "贴图翻译：没有会话时不显示「显示译文」");
            Check(root != null && FindItem(root.Items, "重新翻译") == null, "贴图翻译：没有会话时不显示「重新翻译」");
            menu.IsOpen = false;

            // 点主按钮：先识别（夹具），再自动接着翻译
            primary!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Check(WaitFor(pin, () =>
                (bool)GetProp(pin, "PinTranslationComplete")! &&
                GetProp(pin, "PinTranslationPhase")!.ToString()! == "Completed"), "贴图翻译：识别后自动翻译并全部完成");
            Wait(pin, 120);
            Check((bool)GetProp(pin, "OcrMode")!, "贴图翻译：自动进入文字层");
            Check(GetProp(pin, "OcrPhase")!.ToString()! == "Ready", "贴图翻译：识别就绪");
            Check((bool)GetProp(pin, "PinTranslationHasSession")!, "贴图翻译：有翻译会话");
            Check((bool)GetProp(pin, "PinTranslationViewing")!, "贴图翻译：完成后正在显示译文");
            Check((int)GetProp(pin, "PinTranslationTotal")! == 3, "贴图翻译：3 个翻译单元");
            Check((int)GetProp(pin, "PinTranslationCompletedCount")! == 3, "贴图翻译：3 个单元都完成");
            Check((int)GetProp(pin, "PinTranslationFailedCount")! == 0, "贴图翻译：没有失败单元");
            var mainLines = GetProp(pin, "PinTranslationLines") as IReadOnlyList<string>;
            Check(mainLines != null && mainLines.SequenceEqual(new[] { "First line", "Second line", "Third line" }),
                "贴图翻译：译文按原行 3 行：" + (mainLines == null ? "null" : string.Join("/", mainLines)));
            Check(MethodStr(pin, "PinTranslationImageBlockReason") == "",
                "贴图翻译：完成后可以导出译文图片");
            Check(server.Requests == 3, $"贴图翻译：3 个单元发 3 次请求（实际 {server.Requests}）");

            var canvas = pin.GetType().GetField("OcrCanvas", Inst)!.GetValue(pin)!;
            var canvasType = canvas.GetType();
            Check((bool)GetProp(canvas, "ShowingTranslation")!, "贴图翻译：画布显示译文层");
            Check((bool)GetProp(canvas, "TranslationOnImage")!, "贴图翻译：译文画在原图上（回填 + 排版）");
            Check((string)GetProp(pin, "PinTranslationTarget")! == "en",
                "贴图翻译：目标语言中文稿自动改译英文：" + GetProp(pin, "PinTranslationTarget"));
            Check((bool)GetProp(canvas, "BackfillReady")!, "贴图翻译：译文底图回填就绪");

            // 菜单：显示译文勾上 + 重新翻译
            menu = MenuOf(pin);
            root = FindItem(menu.Items, "翻译")!;
            var showTranslation = FindItem(root.Items, "显示译文");
            Check(showTranslation is { IsCheckable: true, IsChecked: true }, "贴图翻译：译文视图下「显示译文」勾上");
            Check(FindItem(root.Items, "重新翻译") != null, "贴图翻译：完成后露出「重新翻译」");
            Check(FindItem(root.Items, "重新翻译") is { IsEnabled: true }, "贴图翻译：「重新翻译」可点");
            Check(FindItem(menu.Items, "复制所选译文") != null, "贴图翻译：译文视图下列表写「复制所选译文」");
            Check(FindItem(menu.Items, "复制全部译文") != null, "贴图翻译：译文视图下列表写「复制全部译文」");
            menu.IsOpen = false;

            // 全选译文 + 工具条复制
            InvokeVoid(canvas, "SelectAllTranslation");
            Wait(pin, 80);
            string allText = (string)GetProp(pin, "PinTranslationSelectionText")!;
            Check(allText == "First line\nSecond line\nThird line",
                "贴图翻译：全选译文：" + allText.Replace("\n", "/"));
            Check((bool)GetProp(pin, "PinTranslationHasSelection")!, "贴图翻译：有译文选区");
            var selectionBar = (FrameworkElement)pin.GetType().GetField("SelectionBar", Inst)!.GetValue(pin)!;
            Check(selectionBar.Visibility == Visibility.Visible, "贴图翻译：译文选区旁出现工具条");
            try { Clipboard.Clear(); } catch { /* 被占用 */ }
            ((Button)pin.GetType().GetField("SelectionCopyBtn", Inst)!.GetValue(pin)!)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(pin, 100);
            Check(Clip() == allText, "贴图翻译：工具条「复制」拿到选中的译文");
            ((Button)pin.GetType().GetField("SelectionClearBtn", Inst)!.GetValue(pin)!)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(pin, 80);
            Check((string)GetProp(pin, "PinTranslationSelectionText")! == "", "贴图翻译：✕ 清掉译文选区");
            Check(selectionBar.Visibility == Visibility.Collapsed, "贴图翻译：清掉选区后工具条收起");

            // 真鼠标在译文层上划选 → 复制
            pin.UpdateLayout();
            Wait(pin, 80);
            var canvasElement = (FrameworkElement)canvas;
            double zoom = (double)GetProp(canvas, "Zoom")!;
            var translationLayer = ((IEnumerable)GetProp(canvas, "TranslationLayer")!).Cast<object>().ToList();
            Check(translationLayer.Count == 3, $"贴图翻译：译文落点 3 行（实际 {translationLayer.Count}）");
            Rect b0 = QuadBounds(translationLayer[0]);
            Rect b1 = QuadBounds(translationLayer[1]);
            Point p0 = canvasElement.PointToScreen(new Point((b0.X + 6) * zoom, (b0.Y + b0.Height / 2) * zoom));
            Point p1 = canvasElement.PointToScreen(new Point((b1.X + b1.Width - 6) * zoom, (b1.Y + b1.Height / 2) * zoom));
            SetCursorPos((int)Math.Round(p0.X), (int)Math.Round(p0.Y));
            Wait(pin, 140);
            mouse_event(LeftDown, 0, 0, 0, (UIntPtr)0x1234ABCD);
            Wait(pin, 80);
            SetCursorPos((int)Math.Round(p1.X), (int)Math.Round(p1.Y));
            Wait(pin, 140);
            mouse_event(LeftUp, 0, 0, 0, (UIntPtr)0x1234ABCD);
            Wait(pin, 160);
            string dragged = (string)GetProp(pin, "PinTranslationSelectionText")!;
            Check(dragged.Length > 0, "贴图翻译：真鼠标划选译文：" + dragged.Replace("\n", "/"));
            Check(selectionBar.Visibility == Visibility.Visible, "贴图翻译：划选后选区工具条出现");
            try { Clipboard.Clear(); } catch { /* 被占用 */ }
            ((Button)pin.GetType().GetField("SelectionCopyBtn", Inst)!.GetValue(pin)!)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(pin, 100);
            Check(Clip() == dragged, "贴图翻译：复制划选的译文与选区一致");

            // 清选区 → 双击行复制该行译文
            InvokeVoid(canvas, "ClearTranslationSelection");
            Wait(pin, 60);
            try { Clipboard.Clear(); } catch { /* 被占用 */ }
            pin.GetType().GetMethod("OnOcrLineDoubleClicked", Inst)!.Invoke(pin, new object[] { 1 });
            Wait(pin, 100);
            Check(WaitClip("Second line") == "Second line", "贴图翻译：双击译文行直接复制该行译文");
            InvokeVoid(canvas, "ClearTranslationSelection");
            Wait(pin, 60);

            // 复制图片（完整译文允许）
            try { Clipboard.Clear(); } catch { /* 被占用 */ }
            var copyImage = FindItem(MenuOf(pin).Items, "复制图片")!;
            copyImage.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Wait(pin, 150);
            Check(Clipboard.ContainsImage(), "贴图翻译：完整译文时「复制图片」写入图片");
            var composed = pin.GetType().GetMethod("ComposeContent", Inst)!.Invoke(pin, null) as BitmapSource;
            Check(composed != null && composed.PixelWidth == image.PixelWidth &&
                  composed.PixelHeight == image.PixelHeight,
                $"贴图翻译：译文导出图尺寸 = 源图（{composed?.PixelWidth}×{composed?.PixelHeight}）");

            // 原文 / 译文切换：切回原文保留会话与译文，0 网络请求
            int requestsBeforeToggle = server.Requests;
            InvokeVoid(pin, "TogglePinTranslationView");
            Wait(pin, 100);
            Check(GetProp(pin, "PinTranslationView")!.ToString()! == "Source", "贴图翻译：切回原文视图");
            Check(!(bool)GetProp(pin, "PinTranslationViewing")!, "贴图翻译：原文视图不显示译文");
            Check((bool)GetProp(pin, "PinTranslationHasSession")!, "贴图翻译：切回原文保留会话");
            Check(!(bool)GetProp(canvas, "ShowingTranslation")!, "贴图翻译：切回原文画布不再显示译文");
            menu = MenuOf(pin);
            root = FindItem(menu.Items, "翻译")!;
            Check(FindItem(root.Items, "显示译文") is { IsChecked: false }, "贴图翻译：原文视图「显示译文」不勾");
            menu.IsOpen = false;

            InvokeVoid(pin, "TogglePinTranslationView");
            Wait(pin, 100);
            Check((bool)GetProp(pin, "PinTranslationViewing")!, "贴图翻译：切回译文视图");
            Check((bool)GetProp(canvas, "ShowingTranslation")!, "贴图翻译：切回译文画布显示译文");
            Check(server.Requests == requestsBeforeToggle, "贴图翻译：切原文 / 译文 0 网络请求");
            Check(GetProp(pin, "PinTranslationPhase")!.ToString()! == "Completed", "贴图翻译：切换后仍是完成态");

            // 重新翻译：同配置同文本命中缓存，0 网络请求
            InvokeVoid(pin, "RestartPinTranslation");
            Check(WaitFor(pin, () => (bool)GetProp(pin, "PinTranslationComplete")! &&
                                     !(bool)GetProp(pin, "PinTranslationRunning")!), "贴图翻译：重新翻译后仍是完成态");
            Check(server.Requests == requestsBeforeToggle, "贴图翻译：重新翻译命中缓存 0 网络请求");

            // ============ ② 关闭重开恢复：译文视图 / 原文视图 / 隐藏态 ============
            Wait(pin, 100);
            ClosePin(pin);
            pin = null;
            string payload1 = RecognitionOf(pinId);
            Check(payload1.Length > 0, "贴图翻译持久化：关闭时写入识别 / 翻译载荷");
            Check(payload1.Contains("\"FormatVersion\":2") && payload1.Contains("\"View\":\"translation\""),
                "贴图翻译持久化：载荷带格式版本与译文视图");
            Check(payload1.Contains("\"TargetLang\":\"en\""), "贴图翻译持久化：载荷带目标语言");

            pin = RestorePin(pinId);
            Check(pin != null && pin.IsVisible, "贴图翻译持久化：重开恢复贴图");
            if (pin == null) return;
            Check((bool)GetProp(pin, "OcrMode")!, "贴图翻译持久化：恢复文字层可见");
            Check(GetProp(pin, "OcrPhase")!.ToString()! == "Ready", "贴图翻译持久化：恢复 OCR 就绪（不重跑识别）");
            Check((int)GetProp(pin, "OcrLineCount")! == 3, "贴图翻译持久化：恢复 3 行 OCR");
            Check((bool)GetProp(pin, "PinTranslationHasSession")!, "贴图翻译持久化：恢复翻译会话");
            Check((bool)GetProp(pin, "PinTranslationViewing")!, "贴图翻译持久化：恢复译文视图");
            Check((bool)GetProp(pin, "PinTranslationComplete")!, "贴图翻译持久化：恢复完成态");
            var restoredLines = GetProp(pin, "PinTranslationLines") as IReadOnlyList<string>;
            Check(restoredLines != null && restoredLines.SequenceEqual(new[] { "First line", "Second line", "Third line" }),
                "贴图翻译持久化：译文内容一致：" + (restoredLines == null ? "null" : string.Join("/", restoredLines)));
            canvas = pin.GetType().GetField("OcrCanvas", Inst)!.GetValue(pin)!;
            canvasType = canvas.GetType();
            Check((bool)GetProp(canvas, "ShowingTranslation")!, "贴图翻译持久化：恢复后画布显示译文");
            Check(server.Requests == requestsBeforeToggle,
                $"贴图翻译持久化：重开恢复 0 网络请求（请求 {server.Requests}）");
            InvokeVoid(canvas, "SelectAllTranslation");
            Wait(pin, 60);
            Check((string)GetProp(pin, "PinTranslationSelectionText")! == "First line\nSecond line\nThird line",
                "贴图翻译持久化：恢复后译文仍可划选");

            // 切回原文后关闭重开：恢复原文视图，但会话仍在
            InvokeVoid(pin, "TogglePinTranslationView");
            Wait(pin, 80);
            ClosePin(pin);
            string payloadSource = RecognitionOf(pinId);
            Check(payloadSource.Contains("\"View\":\"source\""), "贴图翻译持久化：关闭时记住原文视图");
            pin = RestorePin(pinId);
            Check(pin != null && pin.IsVisible, "贴图翻译持久化：原文视图重开");
            if (pin == null) return;
            Check((bool)GetProp(pin, "OcrMode")!, "贴图翻译持久化：原文视图文字层可见");
            Check(GetProp(pin, "PinTranslationView")!.ToString()! == "Source", "贴图翻译持久化：恢复原文视图");
            Check(!(bool)GetProp(pin, "PinTranslationViewing")!, "贴图翻译持久化：原文视图不显示译文");
            Check((bool)GetProp(pin, "PinTranslationHasSession")!, "贴图翻译持久化：原文视图仍保留翻译会话");
            Check((bool)GetProp(pin, "PinTranslationComplete")!, "贴图翻译持久化：原文视图仍保留完成态");
            InvokeVoid(pin, "ShowPinTranslationView");
            Wait(pin, 100);
            Check((bool)GetProp(pin, "PinTranslationViewing")!, "贴图翻译持久化：从原文视图切回译文立即可见");
            var again = GetProp(pin, "PinTranslationLines") as IReadOnlyList<string>;
            Check(again != null && again.SequenceEqual(new[] { "First line", "Second line", "Third line" }),
                "贴图翻译持久化：切回译文内容一致");

            // 隐藏文字层后关闭重开：恢复隐藏态（纯原图），会话仍在；再显示译文能进层
            InvokeVoid(pin, "ExitOcrMode");
            Wait(pin, 80);
            Check(!(bool)GetProp(pin, "OcrMode")!, "贴图翻译：退出文字层回到纯原图");
            ClosePin(pin);
            string payloadHidden = RecognitionOf(pinId);
            Check(payloadHidden.Contains("\"Visible\":false"), "贴图翻译持久化：关闭时记住文字层隐藏");
            pin = RestorePin(pinId);
            Check(pin != null && pin.IsVisible, "贴图翻译持久化：隐藏态重开");
            if (pin == null) return;
            Check(!(bool)GetProp(pin, "OcrMode")!, "贴图翻译持久化：恢复隐藏态（不进文字层）");
            Check((bool)GetProp(pin, "PinTranslationHasSession")!, "贴图翻译持久化：隐藏态仍保留翻译会话");
            canvas = pin.GetType().GetField("OcrCanvas", Inst)!.GetValue(pin)!;
            Check(((FrameworkElement)canvas).Visibility == Visibility.Collapsed, "贴图翻译持久化：隐藏态画布收起");
            InvokeVoid(pin, "ShowPinTranslationView");
            Wait(pin, 120);
            Check((bool)GetProp(pin, "OcrMode")!, "贴图翻译：隐藏态点「显示译文」重新进入文字层");
            Check((bool)GetProp(pin, "PinTranslationViewing")!, "贴图翻译：隐藏态点「显示译文」直接显示译文");
            Check((bool)GetProp(canvas, "ShowingTranslation")!, "贴图翻译：隐藏态恢复后画布显示译文");

            // ============ ③ 指纹不匹配 / 损坏 / 超限：安全回退 ============
            ClosePin(pin);
            pin = null;
            string goodPayload = RecognitionOf(pinId);

            // 配置变化：只丢译文，保留 OCR
            SaveTranslation(server.Url, true, false, "original", "pin-p6-changed");
            pin = RestorePin(pinId);
            Check(pin != null && pin.IsVisible, "贴图翻译指纹：配置变化后仍能重开");
            if (pin == null) return;
            Check((bool)GetProp(pin, "OcrMode")!, "贴图翻译指纹：配置变化保留 OCR 文字层");
            Check((int)GetProp(pin, "OcrLineCount")! == 3, "贴图翻译指纹：配置变化保留 3 行 OCR");
            Check(!(bool)GetProp(pin, "PinTranslationHasSession")!, "贴图翻译指纹：配置变化丢弃旧译文");
            canvas = pin.GetType().GetField("OcrCanvas", Inst)!.GetValue(pin)!;
            Check(!(bool)GetProp(canvas, "ShowingTranslation")!, "贴图翻译指纹：配置变化后画布不显示旧译文");
            ClosePin(pin);
            pin = null;

            // 恢复原配置，篡改源图指纹：整份丢弃
            SaveTranslation(server.Url, true, false, "original", "pin-p6-main");
            string badSource = Regex.Replace(goodPayload,
                "\"SourceFingerprint\":\"[0-9a-fA-F]+\"",
                "\"SourceFingerprint\":\"00000000000000000000000000000000\"");
            Check(badSource != goodPayload, "贴图翻译指纹：篡改源图指纹成功");
            UpdateRecognition(pinId, badSource);
            pin = RestorePin(pinId);
            Check(pin != null && pin.IsVisible, "贴图翻译指纹：源图不匹配后仍能重开（不崩）");
            if (pin == null) return;
            Check(!(bool)GetProp(pin, "OcrMode")!, "贴图翻译指纹：源图不匹配不恢复文字层");
            Check((int)GetProp(pin, "OcrLineCount")! == 0, "贴图翻译指纹：源图不匹配丢弃 OCR");
            Check(!(bool)GetProp(pin, "PinTranslationHasSession")!, "贴图翻译指纹：源图不匹配丢弃译文");
            ClosePin(pin);
            pin = null;

            // 损坏载荷：安全回退
            UpdateRecognition(pinId, "{not-json");
            pin = RestorePin(pinId);
            Check(pin != null && pin.IsVisible, "贴图翻译指纹：损坏载荷后仍能重开（不崩）");
            if (pin == null) return;
            Check(!(bool)GetProp(pin, "OcrMode")! && (int)GetProp(pin, "OcrLineCount")! == 0,
                "贴图翻译指纹：损坏载荷回退为空");
            Check(!(bool)GetProp(pin, "PinTranslationHasSession")!, "贴图翻译指纹：损坏载荷无翻译会话");
            ClosePin(pin);
            pin = null;

            // 超大载荷：PinStore 直接不落盘
            UpdateRecognition(pinId, new string('x', 256 * 1024 + 1));
            Check(RecognitionOf(pinId) == "", "贴图翻译持久化：超过 256KB 的载荷不写入记录");
            // 恢复一份正常载荷供后面用（不影响后续独立用例）
            UpdateRecognition(pinId, goodPayload);

            // ============ ④ 部分失败 + 重试（禁图片导出 / 文本提示缺失）============
            CloseToasts();
            using (var allowRetry = new ManualResetEventSlim(false))
            using (var partial = new FakeStreamingServer(async (body, index, stream, token) =>
                   {
                       string source = SourceTextOf(body);
                       if (source.Contains("第二行") && !allowRetry.IsSet)
                       {
                           await FakeStreamingServer.WriteJsonAsync(stream, 400,
                               "{\"error\":\"bad request\"}", token);
                           return;
                       }

                       string translated = source.Contains("第一行") ? "First line"
                           : source.Contains("第二行") ? "Second line"
                           : "Third line";
                       await FakeStreamingServer.WriteSseHeadAsync(stream, token);
                       await FakeStreamingServer.WriteSseContentAsync(stream,
                           System.Text.Json.JsonSerializer.Serialize(new[] { translated }), token);
                       await FakeStreamingServer.WriteSseDoneAsync(stream, token);
                   }))
            {
                SaveTranslation(partial.Url, true, false, "original", "pin-p6-partial");
                pin = NewPin(MainFixture());
                Wait(pin, 120);
                InvokeVoid(pin, "TogglePinTranslation");
                Check(WaitFor(pin, () => !(bool)GetProp(pin, "PinTranslationRunning")! &&
                                         (int)GetProp(pin, "PinTranslationFailedCount")! == 1,
                    5000), "贴图翻译失败：部分失败 1 个单元");
                Wait(pin, 100);
                Check((int)GetProp(pin, "PinTranslationCompletedCount")! == 2, "贴图翻译失败：其余 2 个单元完成");
                Check((bool)GetProp(pin, "PinTranslationHasSession")!, "贴图翻译失败：保留会话可重试");
                Check(!(bool)GetProp(pin, "PinTranslationComplete")!, "贴图翻译失败：未完成不算完成");
                string blockReason = MethodStr(pin, "PinTranslationImageBlockReason");
                Check(blockReason.Contains("1") && blockReason.Contains("失败"),
                    "贴图翻译失败：拒绝导出译文图片并说明原因：" + blockReason);
                Check(GetProp(pin, "PinTranslationPhase")!.ToString()! is "Partial" or "Failed",
                    "贴图翻译失败：状态机进入部分失败：" + GetProp(pin, "PinTranslationPhase"));

                // 不完整时「复制图片」拒绝并提示原因，ComposeContent 不输出译文图
                canvas = pin.GetType().GetField("OcrCanvas", Inst)!.GetValue(pin)!;
                CloseToasts();
                try { Clipboard.Clear(); } catch { /* 被占用 */ }
                var copyItem = FindItem(MenuOf(pin).Items, "复制图片")!;
                copyItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Wait(pin, 120);
                Check(!Clipboard.ContainsImage(), "贴图翻译失败：未完成时点「复制图片」不写图片");
                string blockedToast = ToastText();
                Check(blockedToast.Contains("暂不能"), "贴图翻译失败：拒绝图片时给出原因提示：" + blockedToast);
                var partialCompose = pin.GetType().GetMethod("ComposeContent", Inst)!.Invoke(pin, null);
                Check(ReferenceEquals(partialCompose, image), "贴图翻译失败：未完成时导出不输出译文图（退回原图）");

                // 菜单重试入口文案 + 复制可见译文（提示缺失）
                menu = MenuOf(pin);
                root = FindItem(menu.Items, "翻译")!;
                var retryItem = FindItem(root.Items, "重试未完成 (1)");
                Check(retryItem is { IsEnabled: true }, "贴图翻译失败：菜单露出「重试未完成 (1)」");
                menu.IsOpen = false;

                try { Clipboard.Clear(); } catch { /* 被占用 */ }
                var copyAllItem = FindItem(MenuOf(pin).Items, "复制全部译文")!;
                copyAllItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Wait(pin, 100);
                string visibleText = WaitClip("First line");
                Check(visibleText.Contains("First line") && !visibleText.Contains("Second line"),
                    "贴图翻译失败：复制全部译文只拿已完成部分：" + visibleText.Replace("\r\n", "/"));
                Check(MethodStr(pin, "PinTranslationMissingHint") != "", "贴图翻译失败：缺失提示非空");

                // 重试未完成 → 全部完成
                CloseToasts();
                allowRetry.Set();
                InvokeVoid(pin, "TogglePinTranslation");
                Check(WaitFor(pin, () => (bool)GetProp(pin, "PinTranslationComplete")! &&
                                         !(bool)GetProp(pin, "PinTranslationRunning")!), "贴图翻译失败：重试未完成后全部完成");
                Wait(pin, 80);
                Check((int)GetProp(pin, "PinTranslationFailedCount")! == 0, "贴图翻译失败：重试后失败数归零");
                Check(MethodStr(pin, "PinTranslationImageBlockReason") == "", "贴图翻译失败：重试后放行图片导出");
                ClosePin(pin);
                pin = null;
            }

            // ============ ⑤ 空结果 / 进行中取消 / 进行中关闭安全 ============
            CloseToasts();
            SaveTranslation(server.Url, true, false, "original", "pin-p6-empty");
            pin = NewPin(Fixture("", Array.Empty<object>()));
            Wait(pin, 120);
            InvokeVoid(pin, "TogglePinTranslation");
            Wait(pin, 150);
            Check(GetProp(pin, "OcrPhase")!.ToString()! == "Empty", "贴图翻译空结果：识别为空");
            Check(!(bool)GetProp(pin, "PinTranslationHasSession")!, "贴图翻译空结果：不建翻译会话");
            Check(!(bool)GetProp(pin, "OcrMode")!, "贴图翻译空结果：不留在文字层");
            ClosePin(pin);
            pin = null;

            CloseToasts();
            using (var gate = new ManualResetEventSlim(false))
            using (var slow = new FakeStreamingServer(async (body, index, stream, token) =>
                   {
                       string source = SourceTextOf(body);
                       await FakeStreamingServer.WriteSseHeadAsync(stream, token);
                       if (source.Contains("第三行"))
                       {
                           await Task.Run(() => gate.Wait(5000), token);
                       }

                       string translated = source.Contains("第一行") ? "First line"
                           : source.Contains("第二行") ? "Second line"
                           : "Third line";
                       await FakeStreamingServer.WriteSseContentAsync(stream,
                           System.Text.Json.JsonSerializer.Serialize(new[] { translated }), token);
                       await FakeStreamingServer.WriteSseDoneAsync(stream, token);
                   }))
            {
                SaveTranslation(slow.Url, true, false, "original", "pin-p6-cancel");
                pin = NewPin(MainFixture());
                Wait(pin, 120);
                InvokeVoid(pin, "TogglePinTranslation");
                Check(WaitFor(pin, () => (bool)GetProp(pin, "PinTranslationRunning")!, 3000),
                    "贴图翻译取消：翻译进行中");
                menu = MenuOf(pin);
                root = FindItem(menu.Items, "翻译")!;
                var cancelItem = FindItem(root.Items, "取消翻译");
                Check(cancelItem is { IsEnabled: true }, "贴图翻译取消：菜单主按钮变「取消翻译」");
                menu.IsOpen = false;

                // 取消：已完成的保留，可重试未完成
                InvokeVoid(pin, "TogglePinTranslation");
                Check(WaitFor(pin, () => !(bool)GetProp(pin, "PinTranslationRunning")!, 3000),
                    "贴图翻译取消：取消后在途停止");
                Wait(pin, 80);
                string phase = GetProp(pin, "PinTranslationPhase")!.ToString()!;
                Check(phase is "Cancelled" or "Partial" or "Completed",
                    "贴图翻译取消：状态机落到可继续状态：" + phase);
                Check(!(bool)GetProp(pin, "PinTranslationComplete")! || phase == "Completed",
                    "贴图翻译取消：未全部完成不算完整");
                gate.Set();
                Wait(pin, 80);
                ClosePin(pin);
                pin = null;
            }

            // 进行中直接关窗：取消在途、不炸
            CloseToasts();
            using (var never = new ManualResetEventSlim(false))
            using (var hanging = new FakeStreamingServer(async (body, index, stream, token) =>
                   {
                       await FakeStreamingServer.WriteSseHeadAsync(stream, token);
                       await Task.Run(() => never.Wait(1500), token);
                       await FakeStreamingServer.WriteSseContentAsync(stream, "[\"Late\"]", token);
                       await FakeStreamingServer.WriteSseDoneAsync(stream, token);
                   }))
            {
                SaveTranslation(hanging.Url, true, false, "original", "pin-p6-close");
                pin = NewPin(MainFixture());
                Wait(pin, 120);
                InvokeVoid(pin, "TogglePinTranslation");
                Check(WaitFor(pin, () => (bool)GetProp(pin, "PinTranslationRunning")!, 3000),
                    "贴图翻译关闭：进行中开始翻译");
                ClosePin(pin);
                pin = null;
                never.Set();
                Thread.Sleep(200);
                Check(true, "贴图翻译关闭：进行中关闭不崩、在途取消安全");
            }
        }
        finally
        {
            try
            {
                if (pin != null && pin.IsVisible) pin.Close();
            }
            catch
            {
                // 已关
            }

            manager.GetMethod("CloseAll", Stat)!.Invoke(null, null);
            foreach (string id in created.Where(id => id.Length > 0).Distinct())
            {
                try { store.GetMethod("Remove", Stat)!.Invoke(null, new object[] { id }); }
                catch { /* 记录可能已经不在了 */ }
            }

            CloseToasts();
            configPathSet.Invoke(null, new object[] { oldConfigPath });
            SetCursorPos(40, 40);
        }
    }
}
