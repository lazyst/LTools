using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LTools.Views.CapturePro;

namespace CaptureOverlaySmoke;

/// <summary>
/// B5 真窗口端到端：GitHub「Pin your homepage」卡片 6 行 OCR → 4 个翻译单元
/// （标题 / 合并三行正文 / 按钮 / 徽标）→ 假流式翻译 → 合并整句原位重绘 →
/// 划选 / 复制 / 导出图 / 切原文保留会话。证据截图写到 ocr-parity/b5。
/// </summary>
internal static partial class Program
{
    private static void B5MergeSection()
    {
        const BindingFlags Inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        const BindingFlags Stat = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        var asm = typeof(CaptureOverlayWindow).Assembly;
        var wordType = asm.GetType("LTools.Features.OcrWordBox")!;
        var lineType = asm.GetType("LTools.Features.OcrLineBox")!;
        var quadType = asm.GetType("LTools.Features.TextQuad")!;
        var tableType = asm.GetType("LTools.Features.CapturePro.OcrTable")!;
        var resultType = asm.GetType("LTools.Features.CapturePro.RecognizeResult")!;
        var windowType = asm.GetType("LTools.Views.CapturePro.CaptureResultWindow")!;
        var configStoreType = asm.GetType("LTools.Features.ConfigStore")!;
        var configPathProp = configStoreType.GetProperty("ConfigPath")!;
        var configPathSet = configPathProp.GetSetMethod(true)!;
        string oldConfigPath = (string)configPathProp.GetValue(null)!;

        static void Set(object target, string name, object value) =>
            target.GetType().GetProperty(name, Inst)!.SetValue(target, value);
        static object? Get(object target, string name) =>
            target.GetType().GetProperty(name, Inst)?.GetValue(target) ??
            target.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance)?.GetValue(target);
        static int CountOf(object? value) => value is IEnumerable items ? items.Cast<object>().Count() : 0;

        object Quad(double x, double y, double w, double h) =>
            quadType.GetMethod("FromRect", BindingFlags.Public | BindingFlags.Static, null,
                new[] { typeof(double), typeof(double), typeof(double), typeof(double) }, null)!
                .Invoke(null, new object[] { x, y, w, h })!;

        object Line(string text, double x, double y, double w, double h)
        {
            object quad = Quad(x, y, w, h);
            var word = Activator.CreateInstance(wordType)!;
            Set(word, "Text", text);
            Set(word, "Quad", quad);
            var words = Array.CreateInstance(wordType, 1);
            words.SetValue(word, 0);
            var line = Activator.CreateInstance(lineType)!;
            Set(line, "Text", text);
            Set(line, "Quad", quad);
            Set(line, "Words", words);
            return line;
        }

        var cardLines = new[]
        {
            Line("Pin your homepage", 27, 18, 164, 26),
            Line("New", 315, 12, 50, 33),
            Line("Choose whether github.com opens to", 26, 52, 302, 28),
            Line("Home or Feed. Select the pin next to either", 25, 79, 340, 28),
            Line("one.", 24, 105, 47, 28),
            Line("Got it", 35, 155, 55, 29),
        };
        var lineArray = Array.CreateInstance(lineType, cardLines.Length);
        for (int i = 0; i < cardLines.Length; i++) lineArray.SetValue(cardLines[i], i);
        object table = tableType.GetMethod("Build", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, new object[] { lineArray })!;
        var result = Activator.CreateInstance(resultType)!;
        Set(result, "Text", string.Join("\r\n", cardLines.Select(l => (string)Get(l, "Text")!)));
        Set(result, "Lines", lineArray);
        Set(result, "Table", table);
        Set(result, "QrText", "");
        Set(result, "QrType", "");
        Set(result, "Engine", "PP-OCRv6 小");
        Set(result, "ElapsedMs", 120L);
        Set(result, "Error", "");

        // 证据目录用真实重建样例图；没有时退化成白底同尺寸图，布局断言仍可跑。
        string evidenceDir = Path.Combine(Path.GetTempPath(), "opencode", "ocr-parity", "b5");
        Directory.CreateDirectory(evidenceDir);
        string samplePath = Path.Combine(evidenceDir, "sample-original-365x198.png");
        BitmapSource image;
        if (File.Exists(samplePath))
        {
            image = BitmapFrame.Create(new Uri(samplePath), BitmapCreateOptions.None,
                BitmapCacheOption.OnLoad);
            image.Freeze();
        }
        else
        {
            var pixels = new byte[365 * 198 * 4];
            for (int i = 0; i < pixels.Length; i += 4)
            {
                pixels[i] = 255;
                pixels[i + 1] = 255;
                pixels[i + 2] = 255;
                pixels[i + 3] = 255;
            }

            // 白底上按样例墨迹框铺色块，让估色 / 墨迹框 / 字号上限在没有样例图时也走同一条路径。
            (double X, double Y, double W, double H, byte R, byte G, byte B)[] inks =
            {
                (32.3, 22.1, 154.2, 18.5, 52, 53, 66),
                (320.5, 15.3, 44.1, 25.2, 54, 129, 224),
                (32.4, 57.8, 290.2, 18.3, 109, 118, 126),
                (32.3, 83.2, 331.2, 18.6, 129, 130, 143),
                (32.4, 114.5, 31, 10.2, 126, 123, 144),
                (44, 164, 37, 12, 54, 57, 60),
            };
            foreach (var ink in inks)
            {
                int x0 = (int)Math.Round(ink.X), y0 = (int)Math.Round(ink.Y);
                int x1 = (int)Math.Round(ink.X + ink.W), y1 = (int)Math.Round(ink.Y + ink.H);
                for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                {
                    if (x < 0 || y < 0 || x >= 365 || y >= 198) continue;
                    int at = (y * 365 + x) * 4;
                    pixels[at] = ink.B;
                    pixels[at + 1] = ink.G;
                    pixels[at + 2] = ink.R;
                    pixels[at + 3] = 255;
                }
            }

            image = BitmapSource.Create(365, 198, 96, 96, PixelFormats.Bgra32, null, pixels, 365 * 4);
            image.Freeze();
        }

        // 走真实识别后的文字层构建（估色 + 源墨迹框），与真 OCR 结果窗同一条路径。
        var ocrImageType = asm.GetType("LTools.Features.CapturePro.OcrImage")!;
        object ocrImage = ocrImageType.GetMethod("FromBitmapSource", Stat)!
            .Invoke(null, new object[] { image })!;
        var ocrTextLayerType = asm.GetType("LTools.Features.CapturePro.OcrTextLayer")!;
        object textLayer = ocrTextLayerType.GetMethod("Build", Stat)!
            .Invoke(null, new object[] { lineArray, ocrImage, CancellationToken.None })!;
        Set(result, "TextLayer", textLayer);

        string configRoot = Path.Combine(_outDir, "b5-merge-config");
        if (Directory.Exists(configRoot)) Directory.Delete(configRoot, true);
        Directory.CreateDirectory(Path.Combine(configRoot, "configs"));
        configPathSet.Invoke(null, new object[] { Path.Combine(configRoot, "LTools.json") });

        var translationConfigType = asm.GetType("LTools.Features.CapturePro.TranslationConfig")!;
        var translationStoreType = asm.GetType("LTools.Features.CapturePro.TranslationStore")!;
        var normalize = translationConfigType.GetMethod("Normalize", Stat)!;
        var save = translationStoreType.GetMethod("Save", Stat)!;
        void SaveB5(string endpoint, string layout) =>
            save.Invoke(null, new[]
            {
                normalize.Invoke(null, new object[] { endpoint, "b5-merge", "", "zh-CN", "auto", 10000, 4, "openai" })!,
                true, false, layout, "", 60,
            });

        const string titleTranslation = "固定到您的主页";
        const string bodyTranslation = "选择 github.com 打开时显示“主页”还是“动态”。点击任一选项旁边的图钉。";
        const string buttonTranslation = "明白了";
        const string badgeTranslation = "新建";
        string TranslateSource(string source) => source.Contains("Pin your homepage") ? titleTranslation
            : source.Contains("Choose whether") ? bodyTranslation
            : source.Contains("Got it") ? buttonTranslation
            : source.Contains("New") ? badgeTranslation
            : source;

        Window? window = null;
        try
        {
            window = (Window)Activator.CreateInstance(windowType,
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null,
                new object[] { result, image }, null)!;
            window.Show();
            Pump(window);
            SetTopmost(window, true);
            Pump(window);

            var canvas = Field(window, "OcrCanvas");
            var canvasType = canvas.GetType();
            object Prop(string name) => windowType.GetProperty(name, Inst)!.GetValue(window)!;
            bool Complete() => (bool)Prop("TranslationComplete");
            bool Incomplete() => (bool)Prop("TranslationIncomplete");
            IReadOnlyList<string>? Lines() => Prop("TranslatedLines") as IReadOnlyList<string>;
            string Selection() =>
                (string)canvasType.GetProperty("TranslationSelectionText", Inst)!.GetValue(canvas)!;
            BitmapSource? RenderTranslation() =>
                windowType.GetMethod("RenderTranslationImage", Inst)!.Invoke(window, null) as BitmapSource;
            void WaitTranslation()
            {
                for (int i = 0; i < 800; i++)
                {
                    Pump(window);
                    if (!(bool)Prop("Translating")) return;
                    Thread.Sleep(15);
                }
            }

            bool WaitFor(Func<bool> condition, int timeoutMs = 5000)
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (clock.ElapsedMilliseconds < timeoutMs)
                {
                    Pump(window);
                    if (condition()) return true;
                    Thread.Sleep(10);
                }

                Pump(window);
                return condition();
            }

            bool WaitBackfill()
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (clock.ElapsedMilliseconds < 3000)
                {
                    Pump(window);
                    if ((bool)canvasType.GetProperty("BackfillReady", Inst)!.GetValue(canvas)!) return true;
                    Thread.Sleep(10);
                }

                Pump(window);
                return (bool)canvasType.GetProperty("BackfillReady", Inst)!.GetValue(canvas)!;
            }

            Check(WaitBackfill(), "B5 真窗口：源图 OCR 层回填就绪");
            var statusText = (TextBlock)Field(window, "StatusText");
            Check((int)Prop("TextLineCount") == 6, "B5 真窗口：识别结果有 6 行");
            Save(Render(window), Path.Combine(evidenceDir, "b5-source-window.png"));

            using var bodyGate = new ManualResetEventSlim(false);
            using var bodyPartialSent = new ManualResetEventSlim(false);
            using var server = new FakeStreamingServer(async (body, index, stream, token) =>
            {
                string[] sources = FakeOpenAiServer.RequestLines(body);
                string[] translated = sources.Select(TranslateSource).ToArray();
                string full = System.Text.Json.JsonSerializer.Serialize(translated);
                await FakeStreamingServer.WriteSseHeadAsync(stream, token);
                if (sources.Any(s => s.Contains("Choose whether")))
                {
                    int mid = Math.Max(1, full.Length / 2);
                    await FakeStreamingServer.WriteSseContentAsync(stream, full[..mid], token);
                    bodyPartialSent.Set();
                    await Task.Run(() => bodyGate.Wait(5000), token);
                    await FakeStreamingServer.WriteSseContentAsync(stream, full[mid..], token);
                }
                else
                {
                    await FakeStreamingServer.WriteSseContentAsync(stream, full, token);
                }

                await FakeStreamingServer.WriteSseDoneAsync(stream, token);
            });

            SaveB5(server.Url, "smart_merge");
            var translateBtn = (Button)Field(window, "TranslateBtn");
            var copyBtn = (Button)Field(window, "CopyBtn");
            translateBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

            Check(WaitFor(() =>
            {
                IReadOnlyList<string>? lines = Lines();
                return bodyPartialSent.IsSet && lines != null && lines.Count == 4 &&
                       lines[0] == titleTranslation && lines[1].Length > 0 &&
                       lines[1].Contains("选择");
            }, 5000), "B5 真窗口：正文流式增量到达（4 个单元已建，正文首段可见）");
            Check((bool)Prop("Translating") && !Complete() && Incomplete(),
                "B5 真窗口：流式未完成时状态正确");
            Check((bool)canvasType.GetProperty("ShowingTranslation", Inst)!.GetValue(canvas)!,
                "B5 真窗口：流式期间已显示译文层");
            Save(Render(window), Path.Combine(evidenceDir, "b5-streaming-window.png"));

            bodyGate.Set();
            WaitTranslation();
            Pump(window);
            Check(Complete() && !Incomplete(), "B5 真窗口：4 个单元全部翻译完成");
            Check(server.Requests >= 1, $"B5 真窗口：假翻译服务收到请求（{server.Requests}）");
            IReadOnlyList<string>? doneLines = Lines();
            Check(doneLines != null && doneLines.SequenceEqual(new[]
            {
                titleTranslation, bodyTranslation, buttonTranslation, badgeTranslation,
            }), "B5 真窗口：4 个译文单元与预期一致（正文合并为整句）");
            Check((string)copyBtn.Content == "复制译文", "B5 真窗口：复制按钮为复制译文");

            var layer = ((IEnumerable)Get(Prop("TranslationOverlay"), "Layer")!).Cast<object>().ToList();
            Check(layer.Count == 4, $"B5 真窗口：译文层 4 个单元（{layer.Count}）");
            if (layer.Count == 4)
            {
                Check((bool)Get(layer[1], "SmartMergeTranslation")!, "B5 真窗口：正文单元带合并标记");
                Check(CountOf(Get(layer[1], "SourceLineQuads")) == 3, "B5 真窗口：正文单元保留 3 条源行 quad");
                Check(CountOf(Get(layer[1], "SourceLineInkBounds")) == 3, "B5 真窗口：正文单元保留 3 条源行墨迹框");
                Check(CountOf(Get(layer[1], "SourceLineTexts")) == 3, "B5 真窗口：正文单元保留 3 条源行原文");
                Check(string.Join(",", ((IEnumerable)Get(layer[1], "SourceLineIndices")!).Cast<object>()) == "2,3,4",
                    "B5 真窗口：正文单元源行索引 2,3,4");
                Check(string.Join("|", ((IEnumerable)Get(layer[1], "SourceLineTexts")!).Cast<object>()) ==
                      "Choose whether github.com opens to|Home or Feed. Select the pin next to either|one.",
                    "B5 真窗口：正文单元逐源行原文保留");
            }

            object? bodyPlan = canvasType.GetMethod("LayoutPlanAt", Inst)!
                .Invoke(canvas, new object[] { 1 });
            Check(bodyPlan != null, "B5 真窗口：正文单元排版计划存在");
            if (bodyPlan != null)
            {
                var planLines = ((IEnumerable)Get(bodyPlan, "Lines")!).Cast<object>().ToList();
                double cap = (double)Get(bodyPlan, "FontSizeCap")!;
                double font = (double)Get(bodyPlan, "FontSize")!;
                bool overflowed = (bool)Get(bodyPlan, "Overflowed")!;
                Check(planLines.Count == 2, $"B5 真窗口：正文译文折成 2 行（{planLines.Count}）");
                Check(font <= cap + 0.01 && font >= cap * 0.95,
                    $"B5 真窗口：正文译文贴近源字号上限（cap {cap:0.##} / {font:0.##}）");
                Check(!overflowed, "B5 真窗口：正文译文不溢出");
                Rect first = (Rect)Get(planLines[0], "Bounds")!;
                Check(first.Top >= 51 && first.Top <= 54,
                    $"B5 真窗口：正文译文首行在原位置（{first.Top:0.##}）");
                string secondLine = (string)Get(planLines[1], "Text")!;
                Check(!"，。！？；：、）】》」』”’".Contains(secondLine[0]),
                    "B5 真窗口：正文译文续行不以收尾标点开头");
            }

            BitmapSource? exported = RenderTranslation();
            Check(exported != null, "B5 真窗口：译文导出图渲染成功");
            if (exported != null)
            {
                Check(exported.PixelWidth == 365 && exported.PixelHeight == 198,
                    $"B5 真窗口：导出图尺寸 365×198（{exported.PixelWidth}×{exported.PixelHeight}）");
                Save(exported, Path.Combine(evidenceDir, "b5-after-render.png"));
            }

            // 切原文：会话保留、译文层收起；切回译文 0 重发。
            int requestsBeforeToggle = server.Requests;
            translateBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump(window);
            Check(Lines() == null && !(bool)canvasType.GetProperty("ShowingTranslation", Inst)!
                      .GetValue(canvas)!, "B5 真窗口：切原文隐藏译文层");
            Check(statusText.Text.Contains("原文") || statusText.Text.Contains("6"), "B5 真窗口：状态回到原文");
            Save(Render(window), Path.Combine(evidenceDir, "b5-source-toggle-window.png"));
            translateBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump(window);
            IReadOnlyList<string>? restored = Lines();
            Check(restored != null && restored.Count == 4 && restored[1] == bodyTranslation,
                "B5 真窗口：切回译文恢复 4 个单元且内容不丢");
            Check(server.Requests == requestsBeforeToggle, "B5 真窗口：原文 / 译文来回切不重发请求");
            Check(Complete(), "B5 真窗口：切回译文仍是完成态");

            // 真实鼠标划选正文合并单元的两行，再复制选区 / 全选复制。
            ForceForeground(window);
            Pump(window);
            double zoom = (double)canvasType.GetProperty("Zoom", Inst)!.GetValue(canvas)!;
            object bodyQuad = Get(layer[1], "Quad")!;
            Rect bodyBounds = (Rect)bodyQuad.GetType().GetProperty("Bounds", Inst)!.GetValue(bodyQuad)!;
            Point p0 = ((FrameworkElement)canvas).PointToScreen(
                new Point((bodyBounds.X + 10) * zoom, (bodyBounds.Y + 14) * zoom));
            Point p1 = ((FrameworkElement)canvas).PointToScreen(
                new Point((bodyBounds.X + 300) * zoom, (bodyBounds.Y + 60) * zoom));
            SetCursorPos((int)Math.Round(p0.X), (int)Math.Round(p0.Y));
            Thread.Sleep(200);
            mouse_event(LeftDown, 0, 0, 0, (UIntPtr)0x1234ABCD);
            Thread.Sleep(110);
            Pump(window);
            SetCursorPos((int)Math.Round(p1.X), (int)Math.Round(p1.Y));
            Thread.Sleep(180);
            Pump(window);
            mouse_event(LeftUp, 0, 0, 0, (UIntPtr)0x1234ABCD);
            Thread.Sleep(200);
            Pump(window);
            string dragged = Selection();
            Check(dragged.Length > 0 && (dragged.Contains("选择") || dragged.Contains("github")),
                "B5 真窗口：鼠标划选正文合并译文（" + dragged.Replace("\n", "/") + "）");

            try { Clipboard.Clear(); } catch { /* 占用 */ }
            copyBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump(window);
            string copiedSelection = WaitClipboardText(t => t.Length > 0, 1500);
            Check(copiedSelection == dragged, "B5 真窗口：有选区时复制选区译文");
            canvasType.GetMethod("ClearTranslationSelection", Inst)!.Invoke(canvas, null);
            Pump(window);
            try { Clipboard.Clear(); } catch { /* 占用 */ }
            copyBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump(window);
            string copiedAll = WaitClipboardText(t => t.Contains("选择 github.com") && t.Contains("图钉"), 1500);
            Check(copiedAll.Contains(titleTranslation) && copiedAll.Contains(bodyTranslation) &&
                  copiedAll.Contains(buttonTranslation) && copiedAll.Contains(badgeTranslation),
                "B5 真窗口：无选区时复制全部 4 个译文单元");

            // 打开原图预览，保存真窗口修复后截图（左侧译文 + 右侧原文对照）。
            var originalToggle = (CheckBox)Field(window, "OriginalToggle");
            if (originalToggle.IsChecked != true)
            {
                originalToggle.IsChecked = true;
                Pump(window);
                Pump(window);
            }

            Save(Render(window), Path.Combine(evidenceDir, "b5-after-window.png"));
            Save(Render(window), Path.Combine(_outDir, "b5-after-window.png"));

            translateBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump(window);
            Check(Lines() == null, "B5 真窗口：收尾切回原文");
        }
        finally
        {
            if (window != null)
            {
                try
                {
                    SetTopmost(window, false);
                    window.Close();
                }
                catch
                {
                    // 已关
                }
            }

            configPathSet.Invoke(null, new object[] { oldConfigPath });
            SetCursorPos(40, 40);
        }
    }
}
