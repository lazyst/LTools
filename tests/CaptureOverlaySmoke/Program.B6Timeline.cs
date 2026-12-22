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
/// B6 真窗口端到端：GitHub「Latest from our changelog」时间线卡片 13 行 OCR →
/// 10 个翻译单元（标题 / 4×(时间小字 + 正文) / 链接）→ 假流式翻译 →
/// 各单元按源行原位重绘（时间小字灰色、正文整句、时间线圆点竖线保留）→
/// 导出图 / 切原文 / 复制全部。证据截图写到 ocr-parity/b6。
/// </summary>
internal static partial class Program
{
    private static void B6TimelineSection()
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
            Line("Latest from our changelog", 17, 29, 219, 25),
            Line("10 hours ago", 53, 68, 95, 23),
            Line("Email notification fixes on github.com", 53, 92, 299, 25),
            Line("10 hours ago", 54, 131, 94, 23),
            Line("Claude Opus 5.6 and Claude Sonnet 5.6", 54, 156, 313, 23),
            Line("in GitHub Copilot", 52, 180, 145, 26),
            Line("14 hours ago", 55, 221, 93, 21),
            Line("Issue timeline preview on by default and", 52, 243, 322, 26),
            Line("draft issue status", 54, 270, 138, 23),
            Line("18 hours ago", 55, 310, 93, 20),
            Line("GPT-Ada is now in private preview for", 53, 332, 300, 25),
            Line("GitHub Copilot", 53, 358, 125, 24),
            Line("View changelog →", 53, 396, 132, 23),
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

        string evidenceDir = Path.Combine(Path.GetTempPath(), "opencode", "ocr-parity", "b6");
        Directory.CreateDirectory(evidenceDir);
        string samplePath = Path.Combine(evidenceDir, "sample-original-392x433.png");
        BitmapSource image;
        BitmapSource? sourceSample = null;
        if (File.Exists(samplePath))
        {
            var frame = BitmapFrame.Create(new Uri(samplePath), BitmapCreateOptions.None,
                BitmapCacheOption.OnLoad);
            frame.Freeze();
            // 转成不挂解码器的独立位图：后台回填线程 CopyPixels 不能碰 URI 解码器（Dispatcher 线程亲和）。
            int sampleW = frame.PixelWidth, sampleH = frame.PixelHeight;
            var converted = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
            var pixels = new byte[sampleW * sampleH * 4];
            converted.CopyPixels(pixels, sampleW * 4, 0);
            var detached = BitmapSource.Create(sampleW, sampleH, 96, 96, PixelFormats.Bgra32, null,
                pixels, sampleW * 4);
            detached.Freeze();
            image = detached;
            sourceSample = detached;
        }
        else
        {
            var pixels = new byte[392 * 433 * 4];
            for (int i = 0; i < pixels.Length; i += 4)
            {
                pixels[i] = 255;
                pixels[i + 1] = 255;
                pixels[i + 2] = 255;
                pixels[i + 3] = 255;
            }

            image = BitmapSource.Create(392, 433, 96, 96, PixelFormats.Bgra32, null, pixels, 392 * 4);
            image.Freeze();
        }

        var ocrImageType = asm.GetType("LTools.Features.CapturePro.OcrImage")!;
        object ocrImage = ocrImageType.GetMethod("FromBitmapSource", Stat)!
            .Invoke(null, new object[] { image })!;
        var ocrTextLayerType = asm.GetType("LTools.Features.CapturePro.OcrTextLayer")!;
        object textLayer = ocrTextLayerType.GetMethod("Build", Stat)!
            .Invoke(null, new object[] { lineArray, ocrImage, CancellationToken.None })!;
        Set(result, "TextLayer", textLayer);

        string configRoot = Path.Combine(_outDir, "b6-timeline-config");
        if (Directory.Exists(configRoot)) Directory.Delete(configRoot, true);
        Directory.CreateDirectory(Path.Combine(configRoot, "configs"));
        configPathSet.Invoke(null, new object[] { Path.Combine(configRoot, "LTools.json") });

        var translationConfigType = asm.GetType("LTools.Features.CapturePro.TranslationConfig")!;
        var translationStoreType = asm.GetType("LTools.Features.CapturePro.TranslationStore")!;
        var normalize = translationConfigType.GetMethod("Normalize", Stat)!;
        var save = translationStoreType.GetMethod("Save", Stat)!;
        void SaveB6(string endpoint, string layout) =>
            save.Invoke(null, new[]
            {
                normalize.Invoke(null, new object[] { endpoint, "b6-timeline", "", "zh-CN", "auto", 10000, 4, "openai" })!,
                true, false, layout, "", 60,
            });

        const string titleTranslation = "最新更新日志";
        const string timeTranslation = "10小时前";
        const string time3Translation = "14小时前";
        const string time4Translation = "18小时前";
        const string body1Translation = "电子邮件通知修复在 github.com";
        const string body2Translation = "GitHub Copilot 中的 Claude Opus 5.6 和 Claude Sonnet 5.6";
        const string body3Translation = "默认显示问题时间线预览和问题草稿状态";
        const string body4Translation = "GPT-Ada 现已在 GitHub Copilot 中进入内部预览阶段";
        const string linkTranslation = "查看更新日志 →";
        string[] expected =
        {
            titleTranslation, timeTranslation, body1Translation, timeTranslation, body2Translation,
            time3Translation, body3Translation, time4Translation, body4Translation, linkTranslation,
        };

        string TranslateSource(string source) => source.Contains("Latest from our changelog") ? titleTranslation
            : source.Contains("Email notification fixes") ? body1Translation
            : source.Contains("Claude Opus") ? body2Translation
            : source.Contains("Issue timeline preview") ? body3Translation
            : source.Contains("GPT-Ada") ? body4Translation
            : source.Contains("14 hours ago") ? time3Translation
            : source.Contains("18 hours ago") ? time4Translation
            : source.Contains("10 hours ago") ? timeTranslation
            : source.Contains("View changelog") ? linkTranslation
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
                while (clock.ElapsedMilliseconds < 10000)
                {
                    PumpFor(window, 50);
                    if ((bool)canvasType.GetProperty("BackfillReady", Inst)!.GetValue(canvas)!) return true;
                    Thread.Sleep(10);
                }

                Pump(window);
                return (bool)canvasType.GetProperty("BackfillReady", Inst)!.GetValue(canvas)!;
            }

            Check(WaitBackfill(), "B6 真窗口：源图 OCR 层回填就绪");
            var statusText = (TextBlock)Field(window, "StatusText");
            Check((int)Prop("TextLineCount") == 13, "B6 真窗口：识别结果有 13 行");
            Save(Render(window), Path.Combine(evidenceDir, "b6-source-window.png"));

            using var bodyGate = new ManualResetEventSlim(false);
            using var bodyPartialSent = new ManualResetEventSlim(false);
            using var server = new FakeStreamingServer(async (body, index, stream, token) =>
            {
                string[] sources = FakeOpenAiServer.RequestLines(body);
                string[] translated = sources.Select(TranslateSource).ToArray();
                string full = System.Text.Json.JsonSerializer.Serialize(translated);
                await FakeStreamingServer.WriteSseHeadAsync(stream, token);
                if (sources.Any(s => s.Contains("Claude Opus")))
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

            SaveB6(server.Url, "smart_merge");
            var translateBtn = (Button)Field(window, "TranslateBtn");
            var copyBtn = (Button)Field(window, "CopyBtn");
            translateBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

            Check(WaitFor(() =>
            {
                IReadOnlyList<string>? lines = Lines();
                return bodyPartialSent.IsSet && lines != null && lines.Count == 10 &&
                       lines[0] == titleTranslation && lines.Any(l => l.Length > 0);
            }, 5000), "B6 真窗口：流式增量到达（10 个单元已建，部分译文可见）");
            Check((bool)Prop("Translating") && !Complete() && Incomplete(),
                "B6 真窗口：流式未完成时状态正确");
            Check((bool)canvasType.GetProperty("ShowingTranslation", Inst)!.GetValue(canvas)!,
                "B6 真窗口：流式期间已显示译文层");
            Save(Render(window), Path.Combine(evidenceDir, "b6-streaming-window.png"));

            bodyGate.Set();
            WaitTranslation();
            Pump(window);
            Check(Complete() && !Incomplete(), "B6 真窗口：10 个单元全部翻译完成");
            Check(server.Requests >= 1, $"B6 真窗口：假翻译服务收到请求（{server.Requests}）");
            IReadOnlyList<string>? doneLines = Lines();
            Check(doneLines != null && doneLines.SequenceEqual(expected),
                "B6 真窗口：10 个译文单元与预期一致（标题 / 4×(时间+正文) / 链接）");
            Check(statusText.Text.Contains("10 段") || statusText.Text.Contains("10 行"),
                $"B6 真窗口：状态栏显示 10 个单元（{statusText.Text}）");
            Check((string)copyBtn.Content == "复制译文", "B6 真窗口：复制按钮为复制译文");

            var layer = ((IEnumerable)Get(Prop("TranslationOverlay"), "Layer")!).Cast<object>().ToList();
            Check(layer.Count == 10, $"B6 真窗口：译文层 10 个单元（{layer.Count}）");
            if (layer.Count == 10)
            {
                string mapping = string.Join("|", layer.Select(l =>
                    string.Join(",", ((IEnumerable)Get(l, "SourceLineIndices")!).Cast<object>())));
                Check(mapping == "0|1|2|3|4,5|6|7,8|9|10,11|12",
                    $"B6 真窗口：源行映射 标题 / 4×(时间+正文) / 链接（{mapping}）");
                Check((bool)Get(layer[4], "SmartMergeTranslation")! &&
                      (bool)Get(layer[6], "SmartMergeTranslation")! &&
                      (bool)Get(layer[8], "SmartMergeTranslation")!,
                    "B6 真窗口：三条折行正文带合并标记");
                Check(!(bool)Get(layer[1], "SmartMergeTranslation")! &&
                      !(bool)Get(layer[3], "SmartMergeTranslation")! &&
                      !(bool)Get(layer[5], "SmartMergeTranslation")! &&
                      !(bool)Get(layer[7], "SmartMergeTranslation")! &&
                      !(bool)Get(layer[9], "SmartMergeTranslation")!,
                    "B6 真窗口：时间行 / 链接行不是合并段");
                Check(CountOf(Get(layer[4], "SourceLineQuads")) == 2 &&
                      CountOf(Get(layer[4], "SourceLineInkBounds")) == 2 &&
                      CountOf(Get(layer[4], "SourceLineTexts")) == 2,
                    "B6 真窗口：第 2 条正文保留 2 条源行 quad / 墨迹 / 原文");
                Check(string.Join("|", ((IEnumerable)Get(layer[4], "SourceLineTexts")!).Cast<object>()) ==
                      "Claude Opus 5.6 and Claude Sonnet 5.6|in GitHub Copilot",
                    "B6 真窗口：第 2 条正文逐源行原文保留");
                Check(string.Join("|", ((IEnumerable)Get(layer[6], "SourceLineTexts")!).Cast<object>()) ==
                      "Issue timeline preview on by default and|draft issue status",
                    "B6 真窗口：第 3 条正文逐源行原文保留");
                Check(string.Join("|", ((IEnumerable)Get(layer[8], "SourceLineTexts")!).Cast<object>()) ==
                      "GPT-Ada is now in private preview for|GitHub Copilot",
                    "B6 真窗口：第 4 条正文逐源行原文保留");
            }

            double[] caps = new double[10];
            for (int i = 0; i < 10; i++)
            {
                object? plan = canvasType.GetMethod("LayoutPlanAt", Inst)!.Invoke(canvas, new object[] { i });
                Check(plan != null, $"B6 真窗口：单元 {i} 排版计划存在");
                if (plan == null) continue;
                var planLines = ((IEnumerable)Get(plan, "Lines")!).Cast<object>().ToList();
                double cap = (double)Get(plan, "FontSizeCap")!;
                double font = (double)Get(plan, "FontSize")!;
                caps[i] = cap;
                bool overflowed = (bool)Get(plan, "Overflowed")!;
                Check(font <= cap + 0.01 && !overflowed,
                    $"B6 真窗口：单元 {i} 字号不超上限且不溢出（cap {cap:0.##} / {font:0.##}）");
                string joined = string.Concat(planLines.Select(l => (string)Get(l, "Text")!))
                    .Replace(" ", "");
                Check(joined == expected[i].Replace(" ", ""),
                    $"B6 真窗口：单元 {i} 译文全部字符保留");
                Rect first = (Rect)Get(planLines[0], "Bounds")!;
                double sourceTop = i switch
                {
                    0 => 29, 1 => 68, 2 => 92, 3 => 131, 4 => 156, 5 => 221,
                    6 => 243, 7 => 310, 8 => 332, 9 => 396, _ => 0,
                };
                Check(Math.Abs(first.Top - sourceTop) <= 6,
                    $"B6 真窗口：单元 {i} 首行回到源位置（{first.Top:0.##} / 源 {sourceTop}）");
            }
            Check(caps[1] > 0 && caps[1] < caps[2] - 2 && caps[3] < caps[4] - 2 &&
                  caps[5] < caps[6] - 2 && caps[7] < caps[8] - 2 && caps[9] < caps[2] - 2,
                $"B6 真窗口：时间 / 链接字号明显小于正文（时间 {caps[1]:0.##} / 正文 {caps[2]:0.##}）");

            BitmapSource? exported = RenderTranslation();
            Check(exported != null, "B6 真窗口：译文导出图渲染成功");
            if (exported != null)
            {
                Check(exported.PixelWidth == 392 && exported.PixelHeight == 433,
                    $"B6 真窗口：导出图尺寸 392×433（{exported.PixelWidth}×{exported.PixelHeight}）");
                if (sourceSample != null)
                {
                    (int X, int Y)[] dots = { (27, 78), (27, 142), (27, 230), (27, 318), (27, 200), (27, 280) };
                    bool preserved = dots.All(p => PixelAt(exported, p.X, p.Y) == PixelAt(sourceSample, p.X, p.Y));
                    Check(preserved, "B6 真窗口：导出图保留时间线圆点与竖线（非文字图形）");
                }

                Save(exported, Path.Combine(evidenceDir, "b6-after-render.png"));
            }

            // 切原文：会话保留、译文层收起；切回译文 0 重发。
            int requestsBeforeToggle = server.Requests;
            translateBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump(window);
            Check(Lines() == null && !(bool)canvasType.GetProperty("ShowingTranslation", Inst)!
                      .GetValue(canvas)!, "B6 真窗口：切原文隐藏译文层");
            Save(Render(window), Path.Combine(evidenceDir, "b6-source-toggle-window.png"));
            translateBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump(window);
            IReadOnlyList<string>? restored = Lines();
            Check(restored != null && restored.Count == 10 && restored.SequenceEqual(expected),
                "B6 真窗口：切回译文恢复 10 个单元且内容不丢");
            Check(server.Requests == requestsBeforeToggle, "B6 真窗口：原文 / 译文来回切不重发请求");
            Check(Complete(), "B6 真窗口：切回译文仍是完成态");

            // 复制全部：包含标题 / 时间 / 正文 / 链接。
            try { Clipboard.Clear(); } catch { /* 占用 */ }
            copyBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump(window);
            string copiedAll = WaitClipboardText(t => t.Contains("最新更新日志") && t.Contains("查看更新日志"), 1500);
            Check(copiedAll.Contains(body1Translation) && copiedAll.Contains(body2Translation) &&
                  copiedAll.Contains(body3Translation) && copiedAll.Contains(body4Translation) &&
                  copiedAll.Contains(timeTranslation) && copiedAll.Contains(time3Translation) &&
                  copiedAll.Contains(time4Translation) && copiedAll.Contains(linkTranslation),
                "B6 真窗口：复制全部包含 10 个译文单元");

            var originalToggle = (CheckBox)Field(window, "OriginalToggle");
            if (originalToggle.IsChecked != true)
            {
                originalToggle.IsChecked = true;
                Pump(window);
                Pump(window);
            }

            Save(Render(window), Path.Combine(evidenceDir, "b6-after-window.png"));
            Save(Render(window), Path.Combine(_outDir, "b6-after-window.png"));

            translateBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump(window);
            Check(Lines() == null, "B6 真窗口：收尾切回原文");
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
