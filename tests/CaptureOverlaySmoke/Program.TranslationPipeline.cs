using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace CaptureOverlaySmoke;

/// <summary>
/// P5 翻译管线真窗口冒烟：流式增量发布 + 33ms 节流 + 切原文保留 / 切回 0 请求 + 局部失败与单单元重试。
/// 用本地假 SSE 端点（不碰外部服务），断言基于状态 / 计数，不写脆弱耗时阈值。
/// </summary>
internal static partial class Program
{
    private static void TranslationPipelineSection(Window window, Type windowType, object canvas,
        Button translateBtn, Action<string, bool, bool, string> saveTranslation)
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        object Prop(string name) => windowType.GetProperty(name, Private)!.GetValue(window)!;
        object Get(object target, string name) =>
            target.GetType().GetProperty(name, Private)!.GetValue(target)!;
        IReadOnlyList<string>? Lines() => Prop("TranslatedLines") as IReadOnlyList<string>;
        void WaitDone()
        {
            for (int i = 0; i < 800; i++)
            {
                Pump(window);
                if (!(bool)Prop("Translating")) return;
                Thread.Sleep(15);
            }
        }

        bool WaitFor(Func<bool> condition, int timeoutMs = 3000)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < timeoutMs)
            {
                Pump(window);
                if (condition()) return true;
                Thread.Sleep(5);
            }

            Pump(window);
            return condition();
        }

        var retryBtn = (Button)Field(window, "RetryFailedBtn");
        var viewBtn = (Button)Field(window, "TranslationViewBtn");
        Check(retryBtn.Visibility != Visibility.Visible, "重试失败按钮默认收起");
        Check(viewBtn.Visibility != Visibility.Visible, "流式视图切换按钮默认收起");

        // ============ ① 流式增量：先出部分译文、未完成时切原文保留会话、切回 0 请求 ============
        using (var partialGate = new ManualResetEventSlim(false))
        using (var partialSent = new ManualResetEventSlim(false))
        using (var server = new FakeStreamingServer(async (body, index, stream, token) =>
               {
                   await FakeStreamingServer.WriteSseHeadAsync(stream, token);
                   await FakeStreamingServer.WriteSseContentAsync(stream, "[\"流式", token);
                   partialSent.Set();
                   await Task.Run(() => partialGate.Wait(5000), token);
                   await FakeStreamingServer.WriteSseContentAsync(stream, "译文\"]", token);
                   await FakeStreamingServer.WriteSseDoneAsync(stream, token);
               }))
        {
            saveTranslation(server.Url, false, false, "smart_merge");
            translateBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Check(translateBtn.Content as string == "取消", "流式翻译期间按钮变「取消」");
            Check(WaitFor(() =>
            {
                IReadOnlyList<string>? lines = Lines();
                return lines != null && lines.Count == 1 && lines[0] == "流式";
            }), "流式首个增量在完成前已显示到译文层");
            Check((bool)Get(canvas, "ShowingTranslation"), "流式过程中画布显示译文视图");
            Check((bool)Prop("Translating"), "流式过程中会话仍在进行");
            Check(server.Requests == 1, $"流式只发 1 次请求（实际 {server.Requests}）");
            int partialPublishes = (int)Prop("TranslationPublishCount");
            Check(partialPublishes >= 1, "增量发布计数增加");

            // 流式进行中切原文：保留会话与进行中状态，不取消
            viewBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump(window);
            Check(Lines() == null, "流式过程中切回原文，画面回到原文");
            Check(!(bool)Get(canvas, "ShowingTranslation"), "切回原文后画布不再显示译文");
            Check((bool)Prop("Translating"), "切回原文不取消进行中的翻译");
            Check((bool)Prop("TranslationHasSession"), "切回原文保留会话");
            Check(server.Requests == 1, "切原文不产生新请求");

            partialGate.Set();
            WaitDone();
            Pump(window);
            Check(Lines() == null, "后台完成后仍停在原文视图");
            Check(server.Requests == 1, "后台完成不重复请求");

            // 切回译文：复用已有结果，0 网络请求
            Check(translateBtn.Content as string == "译文", "有保留会话时原文视图按钮提示切回译文");
            translateBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump(window);
            IReadOnlyList<string>? restored = Lines();
            Check(restored != null && restored.Count == 1 && restored[0] == "流式译文",
                "切回译文立即复用已有结果：" + (restored == null ? "null" : string.Join("/", restored)));
            Check((bool)Get(canvas, "ShowingTranslation"), "切回译文后画布显示译文");
            Check(server.Requests == 1, "切回译文 0 网络请求");
            Check(translateBtn.Content as string == "原文", "译文视图按钮变「原文」");

            // 完成后切原文再切回：仍然保留、0 请求
            translateBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump(window);
            Check(Lines() == null, "完成后切回原文");
            translateBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump(window);
            Check(Lines() is { Count: 1 } again && again[0] == "流式译文", "完成后再次切回译文复用结果");
            Check(server.Requests == 1, "完成后来回切换 0 网络请求");
            translateBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); // 回到原文
            Pump(window);
        }

        // ============ ② 并发流式 + 33ms 节流 + 排版缓存复用（多 chunk） ============
        using (var release = new ManualResetEventSlim(false))
        using (var server = new FakeStreamingServer(async (body, index, stream, token) =>
               {
                   string source = SourceTextOf(body);
                   string translated = source.Contains("苹果") ? "Apple 12" : "Name Count";
                   string content = JsonSerializer.Serialize(new[] { translated });
                   int half = Math.Max(1, content.Length / 2);
                   await FakeStreamingServer.WriteSseHeadAsync(stream, token);
                   for (int i = 0; i < half; i++)
                       await FakeStreamingServer.WriteSseContentAsync(stream, content[i].ToString(), token);
                   await Task.Run(() => release.Wait(5000), token);
                   for (int i = half; i < content.Length; i++)
                       await FakeStreamingServer.WriteSseContentAsync(stream, content[i].ToString(), token);
                   await FakeStreamingServer.WriteSseDoneAsync(stream, token);
               }))
        {
            saveTranslation(server.Url, false, false, "original");
            translateBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Check(WaitFor(() => (int)Prop("TranslationPublishCount") >= 2, 3000),
                "流式增量按节流合并发布（至少一次中途发布）");
            int midPublishes = (int)Prop("TranslationPublishCount");
            int midCache = (int)Get(canvas, "LayoutCacheCount");
            Check(midCache >= 2, $"中途发布已生成 2 行排版计划（实际 {midCache}）");

            release.Set();
            WaitDone();
            Pump(window);
            IReadOnlyList<string>? lines = Lines();
            Check(lines != null && lines.Count == 2 && lines[0] == "Name Count" && lines[1] == "Apple 12",
                "并发按原行翻译 2 行：" + (lines == null ? "null" : string.Join("/", lines)));
            Check(server.Requests == 2, $"按单元并发请求：2 行 = 2 个请求（实际 {server.Requests}）");
            int changes = (int)Prop("TranslationChangeCount");
            int publishes = (int)Prop("TranslationPublishCount");
            Check(changes >= 8, $"流式多 chunk 产生多次状态变化（实际 {changes}）");
            Check(publishes < changes, $"33ms 节流合并发布：发布 {publishes} 次 < 变化 {changes} 次");
            Check(publishes >= midPublishes + 1, "完成时补发最终译文");
            int finalCache = (int)Get(canvas, "LayoutCacheCount");
            int finalSlots = (int)Get(canvas, "LayoutSlotCount");
            Check(finalCache >= midCache && finalCache == 4 && finalSlots == 4,
                $"增量发布保留原文 / 译文两层排版槽（中途 {midCache} → 完成 {finalCache}，槽位 {finalSlots}，未清空重算）");

            translateBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); // 回到原文，准备局部失败用例
            Pump(window);
            Check(Lines() == null, "多 chunk 用例收尾切回原文");
        }

        // ============ ③ 局部失败 + 单单元重试（只重发失败单元） ============
        using (var allowRetry = new ManualResetEventSlim(false))
        using (var server = new FakeStreamingServer(async (body, index, stream, token) =>
               {
                   string source = SourceTextOf(body);
                   if (source.Contains("名称") && !allowRetry.IsSet)
                   {
                       await FakeStreamingServer.WriteJsonAsync(stream, 400,
                           "{\"error\":\"bad request\"}", token);
                       return;
                   }

                   string translated = source.Contains("苹果") ? "Apple 12" : "Name Count";
                   await FakeStreamingServer.WriteSseHeadAsync(stream, token);
                   await FakeStreamingServer.WriteSseContentAsync(stream,
                       JsonSerializer.Serialize(new[] { translated }), token);
                   await FakeStreamingServer.WriteSseDoneAsync(stream, token);
               }))
        {
            saveTranslation(server.Url, false, false, "original");
            translateBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            WaitDone();
            Pump(window);

            IReadOnlyList<string>? lines = Lines();
            Check(lines != null && lines.Count == 2, "局部失败时仍显示已完成的译文层");
            Check(lines != null && lines[0] == "" && lines[1] == "Apple 12",
                "局部失败只影响失败单元：" + (lines == null ? "null" : string.Join("/", lines)));
            Check((bool)Prop("TranslationHasSession"), "局部失败保留会话与失败状态");
            Check((int)Prop("TranslationFailedCount") == 1, "失败单元计数 = 1");
            Check(server.Requests == 3,
                $"400 不自动重试（失败单元流式 + 回退非流式，加另一单元 = 3 次，实际 {server.Requests}）");
            Check(retryBtn.Visibility == Visibility.Visible && (retryBtn.Content as string ?? "").Contains("1"),
                "失败时露出「重试失败 (1)」按钮：" + retryBtn.Content);
            Check(((TextBlock)Field(window, "StatusText")).Text.Contains("失败"),
                "状态行标出失败单元：" + ((TextBlock)Field(window, "StatusText")).Text);

            // 画布上失败单元可命中（点击标红单元走同一单单元重试）
            var layer = ((System.Collections.IEnumerable)Get(canvas, "TranslationLayer")).Cast<object>().ToList();
            object quad = Get(layer[0], "Quad");
            Rect bounds = (Rect)Get(quad, "Bounds");
            double zoom = (double)Get(canvas, "Zoom");
            Point dip = new((bounds.X + bounds.Width / 2) * zoom, (bounds.Y + bounds.Height / 2) * zoom);
            int hit = (int)canvas.GetType().GetMethod("HitTestTranslationFailed", Private)!
                .Invoke(canvas, new object[] { dip })!;
            Check(hit == 0, $"失败单元在画布上可命中（实际 {hit}）");

            allowRetry.Set();
            retryBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump(window);
            WaitDone();
            Pump(window);
            lines = Lines();
            Check(server.Requests == 4, $"单单元重试只重发失败单元（共 4 次请求，实际 {server.Requests}）");
            Check(lines != null && lines.Count == 2 && lines[0] == "Name Count" && lines[1] == "Apple 12",
                "重试后两行译文齐全：" + (lines == null ? "null" : string.Join("/", lines)));
            Check((int)Prop("TranslationFailedCount") == 0, "重试成功后失败计数归零");
            Check(retryBtn.Visibility != Visibility.Visible, "全部成功后重试按钮收起");
            Check(((TextBlock)Field(window, "StatusText")).Text.Contains("译文"),
                "成功后状态行回到译文统计");
            Check(!(bool)Prop("TranslationIncomplete"), "全部完成后不再标记未完成");

            translateBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); // 收尾回原文
            Pump(window);
            Check(Lines() == null && !(bool)Get(canvas, "ShowingTranslation"), "收尾切回原文");
        }
    }

    private static string SourceTextOf(string body)
    {
        string[] lines = FakeOpenAiServer.RequestLines(body);
        return lines.Length > 0 ? lines[0] : "";
    }

    /// <summary>本地假流式翻译端点：每个连接独立线程，支持并发、SSE 分块与 HTTP 错误。</summary>
    private sealed class FakeStreamingServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly Thread _thread;
        private readonly Func<string, int, NetworkStream, CancellationToken, Task> _respond;
        private readonly Action? _onAccepted;
        private readonly CancellationTokenSource _cts = new();
        private int _requests;

        public FakeStreamingServer(Func<string, int, NetworkStream, CancellationToken, Task> respond,
            Action? onAccepted = null)
        {
            _respond = respond;
            _onAccepted = onAccepted;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            _thread = new Thread(AcceptLoop) { IsBackground = true };
            _thread.Start();
        }

        public string Url => "http://127.0.0.1:" +
            ((IPEndPoint)_listener.LocalEndpoint).Port + "/v1";

        public int Requests => Volatile.Read(ref _requests);

        private void AcceptLoop()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = _listener.AcceptTcpClient();
                }
                catch (Exception)
                {
                    return;
                }

                _onAccepted?.Invoke();
                _ = Task.Run(() => ServeAsync(client));
            }
        }

        private async Task ServeAsync(TcpClient client)
        {
            try
            {
                using (client)
                using (NetworkStream stream = client.GetStream())
                {
                    string body = await ReadRequestAsync(stream, _cts.Token).ConfigureAwait(false);
                    int index = Interlocked.Increment(ref _requests) - 1;
                    await _respond(body, index, stream, _cts.Token).ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
                // 客户端取消 / 提前断开：忽略
            }
        }

        private static async Task<string> ReadRequestAsync(NetworkStream stream, CancellationToken token)
        {
            var head = new List<byte>();
            while (head.Count < 64 * 1024)
            {
                byte[] one = new byte[1];
                int read = await stream.ReadAsync(one.AsMemory(0, 1), token).ConfigureAwait(false);
                if (read <= 0) break;
                head.Add(one[0]);
                int n = head.Count;
                if (n >= 4 && head[n - 4] == 13 && head[n - 3] == 10 && head[n - 2] == 13 &&
                    head[n - 1] == 10)
                {
                    break;
                }
            }

            string header = Encoding.ASCII.GetString(head.ToArray());
            int length = 0;
            foreach (string line in header.Split("\r\n"))
            {
                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase) &&
                    int.TryParse(line.Substring(15).Trim(), out int parsed))
                {
                    length = parsed;
                }
            }

            byte[] body = new byte[Math.Max(0, length)];
            int total = 0;
            while (total < body.Length)
            {
                int read = await stream.ReadAsync(body.AsMemory(total, body.Length - total), token)
                    .ConfigureAwait(false);
                if (read <= 0) break;
                total += read;
            }

            return Encoding.UTF8.GetString(body, 0, total);
        }

        public static async Task WriteSseHeadAsync(NetworkStream stream, CancellationToken token)
        {
            byte[] head = Encoding.ASCII.GetBytes(
                "HTTP/1.1 200 OK\r\n" +
                "Content-Type: text/event-stream; charset=utf-8\r\n" +
                "Cache-Control: no-cache\r\n" +
                "Connection: close\r\n\r\n");
            await stream.WriteAsync(head, token).ConfigureAwait(false);
            await stream.FlushAsync(token).ConfigureAwait(false);
        }

        public static async Task WriteSseContentAsync(NetworkStream stream, string content,
            CancellationToken token)
        {
            string payload = "data: {\"choices\":[{\"index\":0,\"delta\":{\"content\":" +
                             JsonSerializer.Serialize(content) + "}}]}\n\n";
            byte[] bytes = Encoding.UTF8.GetBytes(payload);
            await stream.WriteAsync(bytes, token).ConfigureAwait(false);
            await stream.FlushAsync(token).ConfigureAwait(false);
        }

        public static async Task WriteSseDoneAsync(NetworkStream stream, CancellationToken token)
        {
            byte[] bytes = Encoding.UTF8.GetBytes("data: [DONE]\n\n");
            await stream.WriteAsync(bytes, token).ConfigureAwait(false);
            await stream.FlushAsync(token).ConfigureAwait(false);
        }

        public static async Task WriteJsonAsync(NetworkStream stream, int status, string json,
            CancellationToken token)
        {
            byte[] payload = Encoding.UTF8.GetBytes(json);
            string statusText = status == 200 ? "200 OK" : status + " Error";
            byte[] head = Encoding.ASCII.GetBytes(
                "HTTP/1.1 " + statusText + "\r\n" +
                "Content-Type: application/json; charset=utf-8\r\n" +
                "Content-Length: " + payload.Length + "\r\n" +
                "Connection: close\r\n\r\n");
            await stream.WriteAsync(head, token).ConfigureAwait(false);
            await stream.WriteAsync(payload, token).ConfigureAwait(false);
            await stream.FlushAsync(token).ConfigureAwait(false);
        }

        public void Dispose()
        {
            try
            {
                _cts.Cancel();
                _listener.Stop();
            }
            catch (Exception)
            {
                // 已停
            }

            _thread.Join(500);
        }
    }
}
