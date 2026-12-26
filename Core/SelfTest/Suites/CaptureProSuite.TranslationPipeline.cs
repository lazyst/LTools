using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LTools.Features;
using LTools.Features.CapturePro;

namespace LTools.Core.SelfTest;

/// <summary>
/// P5 翻译管线（纯逻辑）：SSE 增量解析 / 非流式回退 / 单元调度（并发 4、去重、取消代际、乱序完成、
/// 429 停派与恢复、退避、不可重试、局部失败与单单元重试、缓存命中与配置失效）。
/// 网络用注入的假 HTTP handler（不碰外部服务、不用密钥）；调度用假单元客户端 + 可控 TCS。
/// </summary>
internal static partial class CaptureProSuite
{
    private static void TranslationPipelineCases()
    {
        TranslationStreamParseCases();
        TranslationClientStreamCases();
        TranslationSessionCases();
    }

    // ============ SSE / 请求体 / 配置 ============

    private static void TranslationStreamParseCases()
    {
        TranslationConfig config = TranslationConfig.Normalize("https://x/v1", "m", "", "zh-CN", "en", 5000);
        Check.Equal(4, config.Concurrency, "默认并发上限 4");
        Check.Equal(4, TranslationConfig.Normalize("https://x/v1", "m", "", "zh-CN", "en", 5000, 0).Concurrency,
            "并发 0 = 默认 4");
        Check.Equal(1, TranslationConfig.Normalize("https://x/v1", "m", "", "zh-CN", "en", 5000, -3).Concurrency,
            "并发负数夹到 1");
        Check.Equal(16, TranslationConfig.Normalize("https://x/v1", "m", "", "zh-CN", "en", 5000, 999).Concurrency,
            "并发上限夹到 16");

        string streamBody = TranslationClient.BuildBody(config, new[] { "Hello" }, stream: true);
        Check.True(streamBody.Contains("\"stream\":true"), "stream 请求体 stream=true");
        string plainBody = TranslationClient.BuildBody(config, new[] { "Hello" });
        Check.True(plainBody.Contains("\"stream\":false"), "默认 / 回退请求体 stream=false");

        // 多 chunk + 跨 chunk UTF-8 字节（把中文 UTF-8 切开）+ 推理块 + 空 delta + [DONE]
        const string sse =
            ": keepalive\n\n" +
            "data: {\"choices\":[{\"delta\":{\"role\":\"assistant\"}}]}\n\n" +
            "data: {\"choices\":[{\"delta\":{\"reasoning_content\":\"先想一下\"}}]}\n\n" +
            "data: {\"choices\":[{\"delta\":{\"content\":\"[\\\"\"}}]}\n\n" +
            "data: {\"choices\":[{\"delta\":{\"content\":\"你好\"}}]}\n\n" +
            "data: {\"choices\":[{\"delta\":{\"content\":\"\"}}]}\n\n" +
            "data: {\"choices\":[{\"delta\":{\"content\":\"世界\\\"]\"}}]}\n\n" +
            "data: [DONE]\n\n";
        byte[] bytes = Encoding.UTF8.GetBytes(sse);
        // 故意在任意字节位置切片（会切到中文 3 字节序列中间）
        int[] cuts = { 7, 8, 9, 61, 62, 63, 120, 121, 122, bytes.Length };
        var parser = new TranslationSseParser();
        int offset = 0;
        foreach (int cut in cuts)
        {
            int end = Math.Min(bytes.Length, cut);
            if (end <= offset) continue;
            parser.Feed(bytes.AsSpan(offset, end - offset));
            offset = end;
        }

        parser.Finish();
        Check.Equal(TranslationFailure.none, parser.Failure, "SSE 正常流无失败");
        Check.True(parser.Done, "SSE 收到 [DONE]");
        Check.Equal("[\"你好世界\"]", parser.Content.ToString(), "跨 chunk 字节 / 空 delta / 推理块后正文正确");
        Check.True(TranslationClient.TryParseLines(parser.Content.ToString(), 1,
            out IReadOnlyList<string> parsed, out _), "流式正文能按行对账");
        Check.Equal("你好世界", parsed[0], "流式译文解析结果");

        // 没有空行分隔 / Finish 冲刷最后一行
        var noBlank = new TranslationSseParser();
        noBlank.Feed("data: {\"choices\":[{\"delta\":{\"content\":\"abc\"}}]}");
        noBlank.Finish();
        Check.Equal("abc", noBlank.Content.ToString(), "省略空行也能解析 data 行");

        // 错误 chunk
        var error = new TranslationSseParser();
        error.Feed("data: {\"error\":{\"message\":\"boom\"}}\n\n");
        error.Finish();
        Check.Equal(TranslationFailure.http, error.Failure, "错误 chunk 归 http 失败");
        Check.True(error.Error.Contains("boom"), "错误 chunk 带服务端原因");

        // 非法 JSON
        var bad = new TranslationSseParser();
        bad.Feed("data: not-json\n\n");
        bad.Finish();
        Check.Equal(TranslationFailure.parse, bad.Failure, "非法 chunk 归解析失败");

        // 分段 content 数组 + 旧式 text
        var parts = new TranslationSseParser();
        parts.Feed("data: {\"choices\":[{\"delta\":{\"content\":[{\"type\":\"text\",\"text\":\"A\"},{\"type\":\"text\",\"text\":\"B\"}]}}]}\n\n");
        parts.Finish();
        Check.Equal("AB", parts.Content.ToString(), "content 分段数组拼接");
        var legacy = new TranslationSseParser();
        legacy.Feed("data: {\"choices\":[{\"text\":\"old\"}]}\n\n");
        legacy.Finish();
        Check.Equal("old", legacy.Content.ToString(), "兼容旧式 choices[0].text 流");

        // 部分正文提取（流式显示用）
        Check.Equal("你好", TranslationClient.ExtractPartialSingle("[\"你好"), "部分正文取第一个 JSON 字符串");
        Check.Equal("He said \"hi\"", TranslationClient.ExtractPartialSingle("[\"He said \\\"hi\\\""),
            "部分正文处理转义引号");
        Check.Equal("", TranslationClient.ExtractPartialSingle("["), "刚开头的数组还没有正文");
        Check.Equal("", TranslationClient.ExtractPartialSingle("{\"error\""), "JSON 对象不是部分译文");
        Check.Equal("Hello world", TranslationClient.ExtractPartialSingle("```json\nHello\nworld"),
            "纯文本流式正文原样（换行折空格）");

        // 重试分类与 Retry-After
        Check.True(TranslationClient.IsRetryable(TranslationResult.Fail("超时", TranslationFailure.timeout)),
            "超时可重试");
        Check.True(TranslationClient.IsRetryable(TranslationResult.Fail("5xx", TranslationFailure.http, 503)),
            "5xx 可重试");
        Check.True(TranslationClient.IsRetryable(TranslationResult.Fail("429", TranslationFailure.http, 429)),
            "429 可重试");
        Check.True(TranslationClient.IsRetryable(TranslationResult.Fail("连不上", TranslationFailure.http, 0)),
            "网络错误可重试");
        Check.False(TranslationClient.IsRetryable(TranslationResult.Fail("密钥", TranslationFailure.http, 401)),
            "401 不重试");
        Check.False(TranslationClient.IsRetryable(TranslationResult.Fail("解析", TranslationFailure.parse)),
            "解析失败不重试");
        Check.False(TranslationClient.IsRetryable(TranslationResult.Success(new[] { "ok" })), "成功不重试");
        Check.True(TranslationClient.IsRateLimited(TranslationResult.Fail("429", TranslationFailure.http, 429)),
            "识别 429 限流");
        Check.True(TranslationClient.IsAuthFailure(TranslationResult.Fail("401", TranslationFailure.http, 401)),
            "识别鉴权失败");

        using var retryResponse = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        retryResponse.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(2));
        Check.Equal(TimeSpan.FromSeconds(2), TranslationClient.RetryAfterOf(retryResponse), "Retry-After 秒数解析");
        using var dateResponse = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        dateResponse.Headers.RetryAfter = new RetryConditionHeaderValue(DateTimeOffset.UtcNow.AddSeconds(3));
        TimeSpan? dateDelay = TranslationClient.RetryAfterOf(dateResponse);
        Check.True(dateDelay is { TotalSeconds: > 1 and <= 3 }, "Retry-After HTTP 日期解析");
    }

    // ============ 客户端：流式 / 非流式回退 ============

    private static void TranslationClientStreamCases()
    {
        TranslationConfig config = TranslationConfig.Normalize("http://stub.local/v1", "m", "sk-test",
            "zh-CN", "en", 5000);

        // 一、流式 SSE：多 chunk + 部分正文回调 + 最终按单行对账
        var partials = new List<string>();
        var streamHandler = new StubHttpHandler((_, _, _) =>
        {
            var chunks = new List<byte[]>
            {
                Encoding.UTF8.GetBytes(SseContent("[\"你")),
                Encoding.UTF8.GetBytes(SseContent("好\"")),
                Encoding.UTF8.GetBytes(SseContent("]")),
                Encoding.UTF8.GetBytes("data: [DONE]\n\n"),
            };
            return Task.FromResult(SseResponse(chunks.ToArray()));
        });
        TranslationResult streamed = TranslationClient.TranslateUnitStreamingAsync(config, "Hello", "en",
            CancellationToken.None, partial => partials.Add(partial), streamHandler).GetAwaiter().GetResult();
        Check.True(streamed.Ok, "流式请求成功");
        Check.Equal("你好", streamed.Lines.Count > 0 ? streamed.Lines[0] : "", "流式译文解析");
        Check.True(partials.Count >= 2 && partials[^1] == "你好", "流式增量回调给出部分正文");
        Check.True(streamHandler.Requests.Count == 1 && streamHandler.Requests[0].Body.Contains("\"stream\":true"),
            "流式只发一次 stream=true 请求");
        Check.Equal("Bearer sk-test", streamHandler.Requests[0].Auth ?? "", "鉴权头照旧（不写日志）");

        // 二、解析失败 → 同一单元回退非流式（总共两次请求，第二次 stream=false）
        var fallbackHandler = new StubHttpHandler((_, body, _) =>
        {
            if (body.Contains("\"stream\":true"))
                return Task.FromResult(SseResponse(Encoding.UTF8.GetBytes("data: not-json\n\n")));
            return Task.FromResult(JsonResponse(
                "{\"choices\":[{\"message\":{\"content\":\"[\\\"回退译文\\\"]\"}}]}"));
        });
        TranslationResult fallback = TranslationClient.TranslateUnitStreamingAsync(config, "Hello", "en",
            CancellationToken.None, null, fallbackHandler).GetAwaiter().GetResult();
        Check.True(fallback.Ok, "流式解析失败后回退非流式成功");
        Check.Equal("回退译文", fallback.Lines.Count > 0 ? fallback.Lines[0] : "", "回退译文正确");
        Check.Equal(2, fallbackHandler.Requests.Count, "回退只对同一单元再发一次");
        Check.True(fallbackHandler.Requests[1].Body.Contains("\"stream\":false"), "回退请求 stream=false");

        // 三、端点忽略 stream、直接返回非流式 JSON：一次请求直接成功
        var jsonHandler = new StubHttpHandler((_, _, _) => Task.FromResult(JsonResponse(
            "{\"choices\":[{\"message\":{\"content\":\"[\\\"直出\\\"]\"}}]}")));
        TranslationResult direct = TranslationClient.TranslateUnitStreamingAsync(config, "Hello", "en",
            CancellationToken.None, null, jsonHandler).GetAwaiter().GetResult();
        Check.True(direct.Ok && direct.Lines[0] == "直出", "非流式 JSON 响应仍支持");
        Check.Equal(1, jsonHandler.Requests.Count, "非流式 JSON 不需要额外回退请求");

        // 四、端点不支持流式参数（400）→ 回退非流式成功
        var unsupported = new StubHttpHandler((_, body, _) =>
        {
            if (body.Contains("\"stream\":true"))
                return Task.FromResult(JsonResponse("{\"error\":\"stream unsupported\"}", 400));
            return Task.FromResult(JsonResponse(
                "{\"choices\":[{\"message\":{\"content\":\"[\\\"兼容\\\"]\"}}]}"));
        });
        TranslationResult compatible = TranslationClient.TranslateUnitStreamingAsync(config, "Hello", "en",
            CancellationToken.None, null, unsupported).GetAwaiter().GetResult();
        Check.True(compatible.Ok && compatible.Lines[0] == "兼容", "400 不支持流式时回退非流式");
        Check.Equal(2, unsupported.Requests.Count, "400 回退也只发两次");

        // 端点在流中途断开（只发了半个 SSE 事件）：同一单元回退非流式
        var dropped = new StubHttpHandler((_, body, _) =>
        {
            if (!body.Contains("\"stream\":true"))
                return Task.FromResult(JsonResponse(
                    "{\"choices\":[{\"message\":{\"content\":\"[\\\"断流回退\\\"]\"}}]}"));
            return Task.FromResult(SseResponse(Encoding.UTF8.GetBytes(
                "data: {\"choices\":[{\"delta\":{\"content\":\"[\\\"断")));
        });
        TranslationResult droppedResult = TranslationClient.TranslateUnitStreamingAsync(config, "Hello", "en",
            CancellationToken.None, null, dropped).GetAwaiter().GetResult();
        Check.True(droppedResult.Ok && droppedResult.Lines[0] == "断流回退", "流中途截断也回退非流式");
        Check.Equal(2, dropped.Requests.Count, "断流回退仍只对同一单元发两次");

        // 五、429 带 Retry-After、401 鉴权失败
        var limited = new StubHttpHandler((_, _, _) =>
        {
            var response = new HttpResponseMessage((HttpStatusCode)429)
            {
                Content = new StringContent("{\"error\":\"slow down\"}", Encoding.UTF8, "application/json"),
            };
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(2));
            return Task.FromResult(response);
        });
        TranslationResult rate = TranslationClient.TranslateUnitStreamingAsync(config, "Hello", "en",
            CancellationToken.None, null, limited).GetAwaiter().GetResult();
        Check.Equal(TranslationFailure.http, rate.Failure, "429 归 http 失败");
        Check.Equal(429, rate.HttpStatus, "429 保留状态码");
        Check.Equal(TimeSpan.FromSeconds(2), rate.RetryAfter, "429 保留 Retry-After");
        Check.True(TranslationClient.IsRateLimited(rate), "429 可识别为限流");

        var denied = new StubHttpHandler((_, _, _) =>
            Task.FromResult(JsonResponse("{\"error\":\"bad key\"}", 401)));
        TranslationResult auth = TranslationClient.TranslateUnitStreamingAsync(config, "Hello", "en",
            CancellationToken.None, null, denied).GetAwaiter().GetResult();
        Check.Equal(401, auth.HttpStatus, "401 保留状态码");
        Check.True(TranslationClient.IsAuthFailure(auth), "401 可识别为鉴权失败");
        Check.False(TranslationClient.IsRetryable(auth), "401 不自动重试");

        // 三、取消：预先取消的 token 不假装成功
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelHandler = new StubHttpHandler(async (_, _, token) =>
        {
            await Task.Delay(50, token).ConfigureAwait(false);
            return JsonResponse("{\"choices\":[{\"message\":{\"content\":\"[\\\"x\\\"]\"}}]}");
        });
        TranslationResult cancelled = TranslationClient.TranslateUnitStreamingAsync(config, "Hello", "en",
            cts.Token, null, cancelHandler).GetAwaiter().GetResult();
        Check.Equal(TranslationFailure.cancelled, cancelled.Failure, "取消归 cancelled");

        // 四b、超时（单次请求超时）归 timeout，且可重试
        TranslationConfig fastTimeout = config with { TimeoutMs = 1000 };
        var slow = new StubHttpHandler(async (_, _, token) =>
        {
            await Task.Delay(3000, token).ConfigureAwait(false);
            return JsonResponse("{\"choices\":[{\"message\":{\"content\":\"[\\\"慢\\\"]\"}}]}");
        });
        TranslationResult timedOut = TranslationClient.TranslateUnitStreamingAsync(fastTimeout, "Hello", "en",
            CancellationToken.None, null, slow).GetAwaiter().GetResult();
        Check.Equal(TranslationFailure.timeout, timedOut.Failure, "超时归 timeout");
        Check.True(TranslationClient.IsRetryable(timedOut), "超时可重试");
    }

    private static string SseContent(string content) =>
        "data: {\"choices\":[{\"index\":0,\"delta\":{\"content\":" +
        JsonSerializer.Serialize(content) + "}}]}\n\n";

    // ============ 调度 / 状态机 ============

    private static void TranslationSessionCases()
    {
        TranslationConfig config = TranslationConfig.Normalize("http://stub.local/v1", "m", "", "zh-CN",
            "en", 5000, 4);

        // 一、并发上限 4、乱序完成、结果按源单元映射
        {
            var gates = new Dictionary<string, TaskCompletionSource<TranslationResult>>();
            var client = new StubUnitClient((text, _, _, _) =>
            {
                var gate = new TaskCompletionSource<TranslationResult>();
                lock (gates) gates[text] = gate;
                return gate.Task;
            });
            TranslationSession session = new(config, "en", MakeUnits("A", "B", "C", "D", "E", "F"),
                client, new TranslationCache());
            Task<TranslationSessionState> run = session.RunAsync();
            WaitUntil(() => { lock (gates) return gates.Count == 4; }, 3000, "首轮派发 4 个请求");
            Check.Equal(4, CountCalls(client), "默认并发上限 4：最多 4 个在途请求");
            Check.Equal(4, client.MaxActive, "同时活跃请求不超过 4");
            // 乱序完成：按文本完成，确认结果仍按源单元下标映射
            lock (gates)
            {
                gates["C"].SetResult(TranslationResult.Success(new[] { "T:C" }));
                gates["A"].SetResult(TranslationResult.Success(new[] { "T:A" }));
                gates["B"].SetResult(TranslationResult.Success(new[] { "T:B" }));
                gates["D"].SetResult(TranslationResult.Success(new[] { "T:D" }));
            }

            WaitUntil(() =>
            {
                lock (gates) return gates.ContainsKey("E") && gates.ContainsKey("F");
            }, 3000, "补派 E/F");
            lock (gates)
            {
                gates["E"].SetResult(TranslationResult.Success(new[] { "T:E" }));
                gates["F"].SetResult(TranslationResult.Success(new[] { "T:F" }));
            }

            TranslationSessionState state = run.GetAwaiter().GetResult();
            Check.Equal(TranslationSessionState.Completed, state, "6 个单元全部完成");
            TranslationSessionSnapshot snapshot = session.Snapshot();
            Check.Equal("T:A,T:B,T:C,T:D,T:E,T:F", string.Join(",", snapshot.Texts),
                "乱序完成仍按源单元下标映射");
            Check.Equal(4, client.MaxActive, "后续派发仍不超过并发上限");
        }

        // 二、去重：相同文本只请求一次，结果写回每个重复单元
        {
            var client = new StubUnitClient((text, _, _, _) =>
                Task.FromResult(TranslationResult.Success(new[] { "X:" + text })));
            TranslationSession session = new(config, "en", MakeUnits("same", "same", "other"),
                client, new TranslationCache());
            session.RunAsync().GetAwaiter().GetResult();
            Check.Equal(2, CountCalls(client), "相同文本去重：3 个单元只发 2 个请求");
            TranslationSessionSnapshot snapshot = session.Snapshot();
            Check.Equal("X:same,X:same,X:other", string.Join(",", snapshot.Texts), "去重结果写回每个重复单元");
            Check.Equal(3, snapshot.Completed, "去重后 3 个单元都完成");
        }

        // 三、取消代际：取消在途、token 传到客户端、迟到结果丢弃
        {
            var gate = new TaskCompletionSource<TranslationResult>();
            var started = new ManualResetEventSlim(false);
            var client = new StubUnitClient((_, _, _, _) =>
            {
                started.Set();
                return gate.Task;
            });
            TranslationSession session = new(config with { Concurrency = 1 }, "en", MakeUnits("A", "B"),
                client, new TranslationCache());
            Task<TranslationSessionState> run = session.RunAsync();
            Check.True(started.Wait(2000), "首个请求已开始");
            Check.Equal(1, CountCalls(client), "并发 1 只派一个");
            session.Cancel();
            TranslationSessionState state = run.GetAwaiter().GetResult();
            Check.Equal(TranslationSessionState.Cancelled, state, "取消后会话状态为 Cancelled");
            Check.True(client.Tokens.Count > 0 && client.Tokens[0].IsCancellationRequested,
                "取消会取消传给客户端的 token");
            Check.True(session.Snapshot().States.All(s => s == TranslationUnitState.Cancelled),
                "未完成单元标 Cancelled");
            gate.SetResult(TranslationResult.Success(new[] { "late" }));
            Thread.Sleep(30);
            Check.Equal("", session.Snapshot().Texts[0], "取消后迟到的结果被丢弃");
            Check.Equal(TranslationSessionState.Cancelled, session.Snapshot().State, "迟到回调不改变取消状态");
        }

        // 四、非重试错误（401）：不重试、停派后续单元、全部标失败
        {
            var client = new StubUnitClient((_, _, _, _) =>
                Task.FromResult(TranslationResult.Fail("翻译端点拒绝了这个密钥（401）",
                    TranslationFailure.http, 401)));
            TranslationSession session = new(config with { Concurrency = 2 }, "en",
                MakeUnits("A", "B", "C", "D", "E"), client, new TranslationCache());
            TranslationSessionState state = session.RunAsync().GetAwaiter().GetResult();
            Check.Equal(TranslationSessionState.Failed, state, "全失败会话状态 Failed");
            Check.Equal(2, CountCalls(client), "鉴权失败后不再派发新单元（只发首批 2 个）");
            TranslationSessionSnapshot snapshot = session.Snapshot();
            Check.Equal(5, snapshot.Failed, "未派发单元也标失败，不会永远卡在待派发");
            Check.True(snapshot.States.All(s => s == TranslationUnitState.Failed), "5 个单元都是 Failed");
            Check.True(session.LastError.Contains("密钥"), "保留可读失败原因");
        }

        // 五、退避重试：超时 / 5xx 可重试（首次 500ms 后重试成功）；指数退避上限
        {
            Check.Equal(500, TranslationSession.BackoffMs(1), "退避第 1 次 500ms");
            Check.Equal(1000, TranslationSession.BackoffMs(2), "退避第 2 次 1000ms");
            Check.Equal(8000, TranslationSession.BackoffMs(9), "退避上限 8000ms");

            var client = new StubUnitClient((text, index, _, _) => Task.FromResult(index == 0
                ? TranslationResult.Fail("翻译超时（5 秒）", TranslationFailure.timeout)
                : TranslationResult.Success(new[] { "ok" })));
            TranslationSession session = new(config, "en", MakeUnits("A"), client, new TranslationCache());
            TranslationSessionState state = session.RunAsync().GetAwaiter().GetResult();
            Check.Equal(TranslationSessionState.Completed, state, "超时重试后完成");
            Check.Equal(2, CountCalls(client), "超时重试一次");
            Check.Equal("ok", session.Snapshot().Texts[0], "重试成功结果写回");
        }

        // 六、429 停派与恢复：冷却期间不派新单元、保留已完成，Retry-After 后自动恢复
        {
            var calls = 0;
            var aCalls = 0;
            var bCalls = 0;
            var first429 = new TaskCompletionSource<TranslationResult>();
            var secondGate = new TaskCompletionSource<TranslationResult>();
            var client = new StubUnitClient((text, _, _, _) =>
            {
                Interlocked.Increment(ref calls);
                // 按源文本分派（Task.Run 的启动顺序不固定，按调用序号会把 B 的闸门套到 A 上）。
                if (text == "A" && Interlocked.Increment(ref aCalls) == 1) return first429.Task;
                if (text == "B" && Interlocked.Increment(ref bCalls) == 1) return secondGate.Task;
                return Task.FromResult(TranslationResult.Success(new[] { "T:" + text }));
            });
            TranslationSession session = new(config with { Concurrency = 2 }, "en",
                MakeUnits("A", "B", "C", "D"), client, new TranslationCache());
            Task<TranslationSessionState> run = session.RunAsync();
            WaitUntil(() => CountCalls(client) == 2, 2000, "首轮派发 A/B");
            first429.SetResult(TranslationResult.Fail("翻译端点限流（429）", TranslationFailure.http, 429,
                TimeSpan.FromMilliseconds(120)));
            WaitUntil(() => session.RateLimited, 1000, "进入 429 停派");
            Check.Equal(1, session.EffectiveConcurrency, "429 后有效并发自动降档（2 → 1）");
            secondGate.SetResult(TranslationResult.Success(new[] { "T:B" }));
            Thread.Sleep(30);
            Check.Equal(2, CountCalls(client), "429 冷却期间不派发新单元（保留已完成）");
            TranslationSessionSnapshot cooling = session.Snapshot();
            Check.Equal(1, cooling.Completed, "冷却期间已完成单元保留");
            WaitUntil(() => CountCalls(client) >= 3, 2000, "冷却结束后恢复派发");
            TranslationSessionState state = run.GetAwaiter().GetResult();
            Check.Equal(TranslationSessionState.Completed, state, "429 恢复后全部完成");
            Check.Equal(5, CountCalls(client), "429 单元重试 + 其余 2 个待派发 = 5 次请求");
            Check.Equal("T:A,T:B,T:C,T:D", string.Join(",", session.Snapshot().Texts),
                "429 恢复后结果完整");
        }

        // 六b、429 / 5xx 重试耗尽（3 次尝试）→ 该单元 Failed，其它单元照常完成
        {
            int attemptsA = 0, attemptsB = 0;
            var client = new StubUnitClient((text, _, _, _) =>
            {
                if (text == "A")
                {
                    Interlocked.Increment(ref attemptsA);
                    return Task.FromResult(TranslationResult.Success(new[] { "T:A" }));
                }

                Interlocked.Increment(ref attemptsB);
                return Task.FromResult(TranslationResult.Fail("翻译端点出错（503）",
                    TranslationFailure.http, 503));
            });
            TranslationSession session = new(config, "en", MakeUnits("A", "B"), client, new TranslationCache());
            TranslationSessionState state = session.RunAsync().GetAwaiter().GetResult();
            Check.Equal(TranslationSessionState.Partial, state, "重试耗尽后为部分完成");
            Check.Equal(3, attemptsB, "可重试错误最多 3 次尝试后标失败");
            Check.Equal(1, attemptsA, "其它成功单元不重发");
            Check.Equal(TranslationUnitState.Failed, session.UnitAt(1).State, "耗尽单元保留 Failed 状态");
        }

        // 七、局部失败 + 单单元重试：只重发失败单元
        {
            bool failB = true;
            var client = new StubUnitClient((text, _, _, _) =>
            {
                if (text == "B" && failB)
                    return Task.FromResult(TranslationResult.Fail("翻译请求被拒绝（400）",
                        TranslationFailure.http, 400));
                return Task.FromResult(TranslationResult.Success(new[] { "T:" + text }));
            });
            TranslationSession session = new(config, "en", MakeUnits("A", "B", "C"), client,
                new TranslationCache());
            TranslationSessionState state = session.RunAsync().GetAwaiter().GetResult();
            Check.Equal(TranslationSessionState.Partial, state, "局部失败会话状态 Partial");
            TranslationSessionSnapshot partial = session.Snapshot();
            Check.Equal(2, partial.Completed, "其它单元照常完成");
            Check.Equal(1, partial.Failed, "失败单元保留 Failed 状态");
            Check.Equal(TranslationUnitState.Failed, partial.States[1], "B 是失败单元");
            int callsBefore = CountCalls(client);
            failB = false;
            Check.True(session.RetryUnit(1), "单单元重试重新派发");
            TranslationSessionState retried = session.RunAsync().GetAwaiter().GetResult();
            Check.Equal(TranslationSessionState.Completed, retried, "单单元重试后全部完成");
            Check.Equal(callsBefore + 1, CountCalls(client), "只重发失败的 B（A/C 不重发）");
            Check.Equal("T:A,T:B,T:C", string.Join(",", session.Snapshot().Texts), "重试后文本完整");
        }

        // 八、缓存命中 / 配置变化失效 / Invalidate / 签名
        {
            var cache = new TranslationCache();
            int calls = 0;
            var client = new StubUnitClient((text, _, _, _) =>
            {
                Interlocked.Increment(ref calls);
                return Task.FromResult(TranslationResult.Success(new[] { "T:" + text }));
            });
            TranslationSession first = new(config, "en", MakeUnits("A", "B"), client, cache);
            first.RunAsync().GetAwaiter().GetResult();
            Check.Equal(2, calls, "首次会话请求 2 个单元");
            Check.Equal(2, cache.Count, "完成后写入 2 条缓存");

            var hitClient = new StubUnitClient((_, _, _, _) =>
                Task.FromResult(TranslationResult.Fail("不应发请求", TranslationFailure.unknown)));
            TranslationSession second = new(config, "en", MakeUnits("A", "B"), hitClient, cache);
            TranslationSessionState hitState = second.RunAsync().GetAwaiter().GetResult();
            Check.Equal(TranslationSessionState.Completed, hitState, "同配置同文本缓存命中直接完成");
            Check.Equal(0, CountCalls(hitClient), "缓存命中 0 网络请求");
            Check.Equal("T:A,T:B", string.Join(",", second.Snapshot().Texts), "缓存命中文案正确");

            var changedClient = new StubUnitClient((text, _, _, _) =>
                Task.FromResult(TranslationResult.Success(new[] { "EN:" + text })));
            TranslationConfig otherTarget = config with { Target = "en" };
            TranslationSession third = new(otherTarget, "en", MakeUnits("A", "B"), changedClient, cache);
            third.RunAsync().GetAwaiter().GetResult();
            Check.Equal(2, CountCalls(changedClient), "目标语言变化 → 缓存不命中，重新请求");
            Check.Equal("EN:A,EN:B", string.Join(",", third.Snapshot().Texts), "新配置译文正确");

            Check.False(second.Invalidate(config, "en", new[] { "A", "B" }), "配置与文本都没变不失效");
            Check.True(second.Invalidate(otherTarget, "en", new[] { "A", "B" }), "目标语言变化使会话失效");
            Check.True(second.Snapshot().States.All(s => s == TranslationUnitState.Pending),
                "失效后单元回到待派发");
            Check.True(second.Invalidate(otherTarget, "en", new[] { "A2", "B" }), "源文本变化使会话失效");
            Check.Equal("A2", second.UnitAt(0).SourceText, "失效后源文本更新");

            string sig = TranslationSession.Signature(config, "en", new[] { "A", "B" });
            Check.NotEqual(sig, TranslationSession.Signature(otherTarget, "en", new[] { "A", "B" }),
                "签名包含目标语言");
            Check.NotEqual(sig, TranslationSession.Signature(config with { Model = "m2" }, "en",
                new[] { "A", "B" }), "签名包含模型");
            Check.NotEqual(sig, TranslationSession.Signature(config, "ja", new[] { "A", "B" }),
                "签名包含源语言");
            Check.NotEqual(sig, TranslationSession.Signature(config, "en", new[] { "A2", "B" }),
                "签名包含源文本");
        }

        // 九、空文本单元不请求
        {
            var client = new StubUnitClient((text, _, _, _) =>
                Task.FromResult(TranslationResult.Success(new[] { "T:" + text })));
            TranslationSession session = new(config, "en", MakeUnits("A", "  ", "C"), client,
                new TranslationCache());
            session.RunAsync().GetAwaiter().GetResult();
            Check.Equal(2, CountCalls(client), "空白单元不请求");
            Check.Equal("T:A,,T:C", string.Join(",", session.Snapshot().Texts), "空白单元保留空译文");
            Check.True(session.Snapshot().States[1] == TranslationUnitState.Completed,
                "空白单元直接完成");
        }
    }

    private static List<TranslationUnit> MakeUnits(params string[] texts)
    {
        var units = new List<TranslationUnit>(texts.Length);
        for (int i = 0; i < texts.Length; i++)
        {
            units.Add(new TranslationUnit
            {
                Index = i,
                SourceText = texts[i],
                Line = new OcrTextLine
                {
                    Index = i,
                    Text = texts[i],
                    Quad = TextQuad.FromRect(0, i * 24, 200, 20),
                    Direction = OcrTextDirection.Horizontal,
                    TextColor = Rgb.Black,
                    BackgroundColor = Rgb.White,
                },
            });
        }

        return units;
    }

    private static int CountCalls(StubUnitClient client)
    {
        lock (client.Calls) return client.Calls.Count;
    }

    private static void WaitUntil(Func<bool> condition, int timeoutMs, string what)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.ElapsedMilliseconds >= timeoutMs)
            {
                Check.True(false, "等待超时：" + what);
                return;
            }

            Thread.Sleep(2);
        }
    }

    private sealed class StubUnitClient : ITranslationUnitClient
    {
        private readonly Func<string, int, CancellationToken, Action<string>, Task<TranslationResult>> _handler;
        private readonly object _gate = new();

        public StubUnitClient(Func<string, int, CancellationToken, Action<string>, Task<TranslationResult>> handler)
        {
            _handler = handler;
        }

        public List<(string Text, string SourceKey, TranslationConfig Config)> Calls { get; } = new();

        public List<CancellationToken> Tokens { get; } = new();

        public int Active { get; private set; }

        public int MaxActive { get; private set; }

        public async Task<TranslationResult> TranslateUnitAsync(TranslationConfig config, string sourceText,
            string sourceKey, CancellationToken token, Action<string> onPartial)
        {
            int index;
            lock (_gate)
            {
                index = Calls.Count;
                Calls.Add((sourceText, sourceKey, config));
                Tokens.Add(token);
                Active++;
                if (Active > MaxActive) MaxActive = Active;
            }

            try
            {
                return await _handler(sourceText, index, token, onPartial).ConfigureAwait(false);
            }
            finally
            {
                lock (_gate) Active--;
            }
        }
    }

    private sealed class StubHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, string, CancellationToken, Task<HttpResponseMessage>> _handler;

        public StubHttpHandler(
            Func<HttpRequestMessage, string, CancellationToken, Task<HttpResponseMessage>> handler)
        {
            _handler = handler;
        }

        public List<(string Url, string Body, bool Stream, string? Auth)> Requests { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            string body = request.Content == null
                ? ""
                : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            lock (Requests)
            {
                Requests.Add((request.RequestUri?.ToString() ?? "", body, body.Contains("\"stream\":true"),
                    request.Headers.Authorization?.ToString()));
            }

            return await _handler(request, body, cancellationToken).ConfigureAwait(false);
        }
    }

    private static HttpResponseMessage JsonResponse(string json, int status = 200) =>
        new((HttpStatusCode)status)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

    private static HttpResponseMessage SseResponse(params byte[][] chunks)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new ChunkedReadStream(chunks)),
        };
        response.Content.Headers.ContentType = new MediaTypeHeaderValue("text/event-stream");
        return response;
    }

    private sealed class ChunkedReadStream : Stream
    {
        private readonly Queue<byte[]> _chunks;
        private byte[]? _current;
        private int _offset;

        public ChunkedReadStream(byte[][] chunks)
        {
            _chunks = new Queue<byte[]>(chunks);
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_current == null || _offset >= _current.Length)
            {
                if (_chunks.Count == 0) return 0;
                _current = _chunks.Dequeue();
                _offset = 0;
            }

            int n = Math.Min(count, _current.Length - _offset);
            Buffer.BlockCopy(_current, _offset, buffer, offset, n);
            _offset += n;
            return n;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
