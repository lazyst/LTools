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
using System.Windows.Media.Imaging;
using LTools.Views.CapturePro;

namespace CaptureOverlaySmoke;

/// <summary>
/// P6 译文交互（结果窗真窗口）：译文可划选 / 全选 / 复制选中或可见译文；未完成 / 部分失败
/// 禁止复制或导出译文图片并给出原因；文本复制保留已完成部分并提示缺失；部分失败可重试；
/// <c>OriginalImage</c> 新默认 <c>true</c>（显式保存值不覆盖）。
/// </summary>
internal static partial class Program
{
    private static void TranslationInteractionSection(Window window, Type windowType, object canvas,
        Button translateBtn)
    {
        const BindingFlags Inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        const BindingFlags Stat = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var asm = typeof(CaptureOverlayWindow).Assembly;
        var configStoreType = asm.GetType("LTools.Features.ConfigStore")!;
        var configPathProp = configStoreType.GetProperty("ConfigPath")!;
        var configPathSet = configPathProp.GetSetMethod(true)!;
        string oldConfigPath = (string)configPathProp.GetValue(null)!;

        string configRoot = Path.Combine(_outDir, "p6-translation-config");
        if (Directory.Exists(configRoot)) Directory.Delete(configRoot, true);
        Directory.CreateDirectory(Path.Combine(configRoot, "configs"));
        configPathSet.Invoke(null, new object[] { Path.Combine(configRoot, "LTools.json") });

        var storeType = asm.GetType("LTools.Features.CapturePro.TranslationStore")!;
        var configType = asm.GetType("LTools.Features.CapturePro.TranslationConfig")!;
        var normalize = configType.GetMethod("Normalize", Stat)!;
        var save = storeType.GetMethod("Save", Stat)!;
        var originalProp = storeType.GetProperty("OriginalImage", Stat)!;
        var copyImageProp = storeType.GetProperty("CopyAsImage", Stat)!;
        var canvasType = canvas.GetType();

        void SaveP6(string endpoint, bool originalImage, bool copyAsImage, string layout, string model) =>
            save.Invoke(null, new[]
            {
                normalize.Invoke(null, new object[] { endpoint, model, "", "zh-CN", "auto", 10000, 4, "openai" })!,
                originalImage, copyAsImage, layout, "", 60,
            });

        object Prop(string name) => windowType.GetProperty(name, Inst)!.GetValue(window)!;
        object CanvasCall(string name, params object[] args) =>
            canvasType.GetMethod(name, Inst)!.Invoke(canvas, args)!;
        bool Complete() => (bool)Prop("TranslationComplete");
        bool Incomplete() => (bool)Prop("TranslationIncomplete");
        string BlockReason() =>
            (string)windowType.GetMethod("TranslationImageBlockReason", Inst)!.Invoke(window, null)!;
        string MissingHint() =>
            (string)windowType.GetMethod("TranslationMissingHint", Inst)!.Invoke(window, null)!;
        BitmapSource? RenderImage() =>
            windowType.GetMethod("RenderTranslationImage", Inst)!.Invoke(window, null) as BitmapSource;
        string TranslationSelection() =>
            (string)canvasType.GetProperty("TranslationSelectionText", Inst)!.GetValue(canvas)!;
        IReadOnlyList<string>? Lines() =>
            windowType.GetProperty("TranslatedLines", Inst)!.GetValue(window) as IReadOnlyList<string>;
        int Failed() => (int)Prop("TranslationFailedCount");
        object model = Prop("EditModel");

        var copyBtn = (Button)Field(window, "CopyBtn");
        var retryBtn = (Button)Field(window, "RetryFailedBtn");
        var statusText = (TextBlock)Field(window, "StatusText");

        void WaitTranslation()
        {
            for (int i = 0; i < 800; i++)
            {
                Pump(window);
                if (!(bool)Prop("Translating")) return;
                Thread.Sleep(15);
            }
        }

        bool WaitFor(Func<bool> condition, int timeoutMs = 4000)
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
            Pump(window);
            var messages = new List<string>();
            foreach (Window w in Application.Current.Windows)
            {
                if (w.GetType().Name != "ToastWindow" || !w.IsVisible) continue;
                if (w.FindName("MessageText") is TextBlock tb) messages.Add(tb.Text);
            }

            return string.Join(" | ", messages);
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
                Pump(window);
                Thread.Sleep(20);
            }

            return Clip();
        }

        void ClickCopy()
        {
            copyBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump(window);
        }

        static Rect QuadBounds(object line)
        {
            object quad = line.GetType().GetProperty("Quad", Inst)!.GetValue(line)!;
            return (Rect)quad.GetType().GetProperty("Bounds", Inst)!.GetValue(quad)!;
        }

        try
        {
            // ============ ① OriginalImage 新默认 = true；显式保存值不被覆盖 ============
            Check((bool)originalProp.GetValue(null)!, "P6：缺省配置下「译文画进原图」默认开（新默认 true）");
            Check(!(bool)copyImageProp.GetValue(null)!, "P6：缺省配置下「复制成图片」默认关");
            SaveP6("http://127.0.0.1:1/v1", false, false, "original", "p6-default");
            Check(!(bool)originalProp.GetValue(null)!, "P6：显式保存 OriginalImage=false 不被默认值覆盖");
            SaveP6("http://127.0.0.1:1/v1", true, false, "original", "p6-default");
            Check((bool)originalProp.GetValue(null)!, "P6：显式保存 OriginalImage=true 生效");

            // ============ ② 完整译文：可选 / 可复制；原文与译文选区各自保留 ============
            using (var server = new FakeOpenAiServer("", 200, openAiShape: true,
                       translate: lines => lines.Select(l => l.Contains("苹果") ? "Apple 12" : "Name Count").ToArray()))
            {
                SaveP6(server.Url, true, false, "original", "p6-complete");
                translateBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                WaitTranslation();
                Pump(window);
                Check(Complete() && !Incomplete(), "P6：全部完成 → TranslationComplete，不再标记未完成");
                Check(BlockReason().Length == 0, "P6：全部完成后没有导出阻止原因：" + BlockReason());
                Check(RenderImage() != null, "P6：全部完成后能渲染译文图片");

                // 全选译文 → 复制选中
                CanvasCall("SelectAllTranslation");
                Pump(window);
                string all = TranslationSelection();
                Check(all == "Name Count\nApple 12", "P6：全选译文拿到两行译文：" + all.Replace("\n", "/"));
                try { Clipboard.Clear(); } catch { /* 被占用 */ }
                ClickCopy();
                string copiedSelection = Clip();
                Check(copiedSelection == all, "P6：有译文选区时「复制译文」只复制选区：" +
                                             copiedSelection.Replace("\n", "/"));

                // 清掉选区 → 复制全部可见译文
                CanvasCall("ClearTranslationSelection");
                Pump(window);
                Check(TranslationSelection().Length == 0, "P6：清空译文选区");
                try { Clipboard.Clear(); } catch { /* 被占用 */ }
                ClickCopy();
                string copiedAll = WaitClip("Apple 12");
                Check(copiedAll.Contains("Name Count") && copiedAll.Contains("Apple 12"),
                    "P6：没有选区时复制全部译文：" + copiedAll.Replace("\r\n", "/"));

                // 真鼠标在译文层上拖选
                ForceForeground(window);
                Pump(window);
                double zoom = (double)canvasType.GetProperty("Zoom", Inst)!.GetValue(canvas)!;
                object overlay = Prop("TranslationOverlay");
                var layer = ((IEnumerable)overlay.GetType().GetProperty("Layer")!.GetValue(overlay)!)
                    .Cast<object>().ToList();
                Check(layer.Count == 2, $"P6：译文落点 2 行（实际 {layer.Count}）");
                Rect b0 = QuadBounds(layer[0]);
                Rect b1 = QuadBounds(layer[1]);
                Point p0 = ((FrameworkElement)canvas).PointToScreen(
                    new Point((b0.X + 8) * zoom, (b0.Y + b0.Height / 2) * zoom));
                Point p1 = ((FrameworkElement)canvas).PointToScreen(
                    new Point((b1.X + b1.Width - 8) * zoom, (b1.Y + b1.Height / 2) * zoom));
                SetCursorPos((int)Math.Round(p0.X), (int)Math.Round(p0.Y));
                Thread.Sleep(180);
                mouse_event(LeftDown, 0, 0, 0, (UIntPtr)0x1234ABCD);
                Thread.Sleep(100);
                Pump(window);
                SetCursorPos((int)Math.Round(p1.X), (int)Math.Round(p1.Y));
                Thread.Sleep(160);
                Pump(window);
                mouse_event(LeftUp, 0, 0, 0, (UIntPtr)0x1234ABCD);
                Thread.Sleep(180);
                Pump(window);
                string dragged = TranslationSelection();
                Check(dragged.Length > 0, "P6：译文层真鼠标拖选得到译文：" + dragged.Replace("\n", "/"));
                Check(statusText.Text.Contains("已选中"), "P6：译文选区在状态行报选中字数：" + statusText.Text);

                // 切回原文保留译文选区；原文选区与译文选区各自独立
                translateBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Pump(window);
                Check(Lines() == null, "P6：点「原文」切回原文");
                Check(!(bool)canvasType.GetProperty("ShowingTranslation", Inst)!.GetValue(canvas)!,
                    "P6：切回原文后画布不再显示译文");
                Check(TranslationSelection().Length == 0, "P6：原文视图下不露译文选区");
                canvasType.GetMethod("SelectLine", Inst)!.Invoke(canvas, new object[] { 0 });
                Pump(window);
                string sourceSelection = (string)model.GetType().GetMethod("SelectionText")!.Invoke(model, null)!;
                Check(sourceSelection.Contains("名称"), "P6：原文里能单独选行：" + sourceSelection);

                // 切回译文：译文选区还在，原文选区也还在
                translateBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Pump(window);
                Check(Lines() != null && TranslationSelection() == dragged,
                    "P6：切回译文保留译文选区（原文选区互不覆盖）");
                Check((bool)model.GetType().GetProperty("HasSelection")!.GetValue(model)! &&
                      (string)model.GetType().GetMethod("SelectionText")!.Invoke(model, null)! == sourceSelection,
                    "P6：切回译文后原文选区保持独立");
                Check(server.Requests >= 2, $"P6：切原文 / 译文不重复请求（请求 {server.Requests}）");

                translateBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));   // 收尾切回原文
                Pump(window);
                Check(Lines() == null, "P6：完整用例收尾切回原文");
            }

            // ============ ③ 部分失败：禁图片导出 / 文本提示缺失 / 可重试 ============
            CloseToasts();
            using (var allowRetry = new ManualResetEventSlim(false))
            using (var server = new FakeStreamingServer(async (body, index, stream, token) =>
                   {
                       string source = SourceTextOf(body);
                       if (source.Contains("苹果") && !allowRetry.IsSet)
                       {
                           await FakeStreamingServer.WriteJsonAsync(stream, 400,
                               "{\"error\":\"bad request\"}", token);
                           return;
                       }

                       string translated = source.Contains("苹果") ? "Apple 12" : "Name Count";
                       await FakeStreamingServer.WriteSseHeadAsync(stream, token);
                       await FakeStreamingServer.WriteSseContentAsync(stream,
                           System.Text.Json.JsonSerializer.Serialize(new[] { translated }), token);
                       await FakeStreamingServer.WriteSseDoneAsync(stream, token);
                   }))
            {
                SaveP6(server.Url, true, true, "original", "p6-partial");
                translateBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                WaitTranslation();
                Pump(window);

                Check(Failed() == 1, $"P6：部分失败计数 = 1（实际 {Failed()}）");
                Check(Incomplete() && !Complete(), "P6：部分失败标记未完成");
                string reason = BlockReason();
                Check(reason.Contains("1") && reason.Contains("失败"), "P6：部分失败拒绝图片导出并说明原因：" + reason);
                Check(RenderImage() == null, "P6：部分失败时译文图渲染被拒绝（返回 null）");
                Check(retryBtn.Visibility == Visibility.Visible && (retryBtn.Content as string ?? "").Contains("1"),
                    "P6：部分失败保留重试入口：" + retryBtn.Content);
                Check(statusText.Text.Contains("失败"), "P6：状态行报失败：" + statusText.Text);

                // 开了「复制成图片」：部分失败拒绝复制图片并提示原因
                try { Clipboard.Clear(); } catch { /* 被占用 */ }
                ClickCopy();
                Check(!Clipboard.ContainsImage(), "P6：部分失败时点复制不会写图片到剪贴板");
                string blockedToast = ToastText();
                Check(blockedToast.Contains("暂不能"), "P6：拒绝复制图片时给出原因提示：" + blockedToast);

                // 文本模式：复制当前可见 / 已完成部分，并提示缺失单元
                SaveP6(server.Url, true, false, "original", "p6-partial");
                CloseToasts();
                try { Clipboard.Clear(); } catch { /* 被占用 */ }
                ClickCopy();
                string partialText = WaitClip("Name Count");
                Check(partialText.Contains("Name Count") && !partialText.Contains("Apple 12"),
                    "P6：部分失败文本复制只拿已完成译文：" + partialText.Replace("\r\n", "/"));
                string missingToast = ToastText();
                Check(missingToast.Contains("未完成") || missingToast.Contains("失败"),
                    "P6：部分失败文本复制提示缺失单元：" + missingToast);
                Check(MissingHint().Contains("1"), "P6：缺失提示报出未完成单元数：" + MissingHint());

                // 重试失败单元 → 全部完成 → 图片导出恢复可用
                CloseToasts();
                allowRetry.Set();
                retryBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                WaitTranslation();
                Pump(window);
                Check(Complete() && Failed() == 0, "P6：重试失败单元后全部完成");
                Check(BlockReason().Length == 0, "P6：重试完成后解除导出阻止");
                Check(RenderImage() != null, "P6：重试完成后能渲染译文图片");
                Check(retryBtn.Visibility != Visibility.Visible, "P6：全部完成后重试按钮收起");
                Check(server.Requests == 4, $"P6：部分失败 + 重试只重发失败单元（请求 {server.Requests}）");

                translateBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Pump(window);
                Check(Lines() == null, "P6：部分失败用例收尾切回原文");
            }

            // ============ ④ 进行中（流式）：禁图片导出 / 文本提示缺失 / 完成后放行 ============
            CloseToasts();
            using (var gate = new ManualResetEventSlim(false))
            using (var server = new FakeStreamingServer(async (body, index, stream, token) =>
                   {
                       string source = SourceTextOf(body);
                       if (source.Contains("苹果"))
                       {
                           await FakeStreamingServer.WriteSseHeadAsync(stream, token);
                           await FakeStreamingServer.WriteSseContentAsync(stream, "[\"Apple", token);
                           await Task.Run(() => gate.Wait(5000), token);
                           await FakeStreamingServer.WriteSseContentAsync(stream, " 12\"]", token);
                           await FakeStreamingServer.WriteSseDoneAsync(stream, token);
                           return;
                       }

                       await FakeStreamingServer.WriteSseHeadAsync(stream, token);
                       await FakeStreamingServer.WriteSseContentAsync(stream, "[\"Name Count\"]", token);
                       await FakeStreamingServer.WriteSseDoneAsync(stream, token);
                   }))
            {
                SaveP6(server.Url, true, false, "original", "p6-stream");
                translateBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Check(translateBtn.Content as string == "取消", "P6：进行中「翻译」按钮变「取消」");
                Check(WaitFor(() =>
                {
                    IReadOnlyList<string>? lines = Lines();
                    return (bool)Prop("Translating") && lines != null && lines.Any(l => l == "Name Count");
                }, 4000), "P6：进行中第一行已完成，第二行仍在流式");
                Check(Incomplete() && !Complete(), "P6：进行中标记未完成");
                string reason = BlockReason();
                Check(reason.Contains("尚未全部完成"), "P6：进行中拒绝图片导出并说明原因：" + reason);
                Check(RenderImage() == null, "P6：进行中译文图渲染被拒绝");

                CloseToasts();
                try { Clipboard.Clear(); } catch { /* 被占用 */ }
                ClickCopy();
                string streamingText = WaitClip("Name Count");
                Check(streamingText.Length > 0, "P6：进行中文本复制可拿当前可见译文：" +
                                               streamingText.Replace("\r\n", "/"));
                string streamingToast = ToastText();
                Check(streamingToast.Contains("未完成"), "P6：进行中文本复制提示还有未完成单元：" + streamingToast);

                gate.Set();
                WaitTranslation();
                Pump(window);
                Check(Complete() && RenderImage() != null, "P6：流式全部完成后放行译文图片");
                Check(BlockReason().Length == 0, "P6：流式完成后没有阻止原因");

                translateBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Pump(window);
                Check(Lines() == null, "P6：进行中用例收尾切回原文");
            }
        }
        finally
        {
            CloseToasts();
            configPathSet.Invoke(null, new object[] { oldConfigPath });
        }
    }
}
