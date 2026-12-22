using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LTools.Config;
using LTools.Features.CapturePro;

namespace LTools.Core.SelfTest;

/// <summary>
/// 翻译服务目录（OpenAI 兼容 / 微软 Edge 免费翻译）：
/// provider 归一化与默认值、免费服务的 URL / 请求头 / JSON 数组 / 响应解析 / 长行切分与分批 /
/// 429 / 5xx / 403 / 超时 / 取消 / 网络错误映射、缓存键与配置指纹包含 provider。
/// 全部用假 HTTP handler，不碰外部网络。
/// </summary>
internal static partial class CaptureProSuite
{
    private static void TranslationProviderCases()
    {
        TranslationProviderCatalogCases();
        TranslationProviderConfigCases();
        MicrosoftFreeRequestCases();
        MicrosoftFreeParseCases();
        MicrosoftFreeBatchingCases();
        MicrosoftFreeErrorCases();
        TranslationProviderDispatchCases();
    }

    private static void TranslationProviderCatalogCases()
    {
        Check.Equal(2, TranslationProviders.All.Count, "翻译服务目录 2 项");
        Check.Equal("openai", TranslationProviders.Normalize(null), "Provider 缺失按 openai 归一化");
        Check.Equal("openai", TranslationProviders.Normalize(""), "空 Provider 按 openai 归一化");
        Check.Equal("openai", TranslationProviders.Normalize("  OPENAI "), "Provider 大小写 / 空白归一化");
        Check.Equal("microsoft-free", TranslationProviders.Normalize("Microsoft-Free"),
            "微软免费 Provider 归一化");
        Check.Equal("openai", TranslationProviders.Normalize("unknown"), "未知 Provider 回落 openai");
        Check.True(TranslationProviders.IsKnown("openai"), "openai 已知");
        Check.True(TranslationProviders.IsKnown("microsoft-free"), "microsoft-free 已知");
        Check.False(TranslationProviders.IsKnown(""), "空 Provider 不算显式已知");
        Check.False(TranslationProviders.IsKnown("google"), "google 本期不在目录里");

        TranslationProviderInfo openAi = TranslationProviders.Get("openai");
        TranslationProviderInfo free = TranslationProviders.Get("microsoft-free");
        Check.True(openAi.RequiresEndpoint, "OpenAI 需要端点");
        Check.False(openAi.IsFree, "OpenAI 不是免费项");
        Check.Equal(4, openAi.DefaultConcurrency, "OpenAI 默认并发 4");
        Check.Equal(16, openAi.MaxConcurrency, "OpenAI 并发上限 16");
        Check.True(free.IsFree, "微软免费是免费项");
        Check.False(free.RequiresEndpoint, "微软免费不需要端点");
        Check.False(free.RequiresKey, "微软免费不需要密钥");
        Check.Equal(4, free.DefaultConcurrency, "微软免费默认并发 4");
        Check.Equal(8, free.MaxConcurrency, "微软免费并发上限 8");
        Check.Equal(1800, free.MaxBatchChars, "微软免费单请求 1800 字符");
        Check.Equal(50, free.MaxBatchItems, "微软免费单请求 50 条");
        Check.True(free.Hint.Contains("Microsoft"), "免费提示写明文本发给 Microsoft");
        Check.True(free.Hint.Contains("限流") && free.Hint.Contains("失效"),
            "免费提示写明可能限流或失效");
        Check.True(free.Hint.Contains("非官方"), "免费提示写明非官方接口");
        Check.Equal("微软翻译（免费）", TranslationProviders.LabelOf("microsoft-free"),
            "免费服务显示名");
        Check.True(TranslationProviders.IsFree("microsoft-free"), "IsFree 识别免费服务");
        Check.False(TranslationProviders.IsFree("openai"), "IsFree 识别 OpenAI");
    }

    private static void TranslationProviderConfigCases()
    {
        TranslationConfig defaultConfig = TranslationConfig.Normalize("https://x/v1", "m", "", "zh-CN", "en", 5000);
        Check.Equal("openai", defaultConfig.Provider, "Normalize 默认 provider = openai");
        Check.Equal("openai", TranslationConfig.Empty.Provider, "Empty 默认 provider = openai");
        Check.True(defaultConfig.IsReady, "OpenAI 端点 + 模型就绪");
        Check.False(TranslationConfig.Normalize("", "", "", "zh-CN", "en", 5000).IsReady,
            "OpenAI 缺端点 / 模型不就绪");

        TranslationConfig free = TranslationConfig.Normalize(null, null, null, "zh-CN", "auto", 5000, 0,
            TranslationProviders.MicrosoftFree);
        Check.Equal("microsoft-free", free.Provider, "免费配置保留 provider");
        Check.True(free.IsReady, "免费服务不需要端点与模型也算就绪");
        Check.Equal(4, free.Concurrency, "免费服务并发 0 = 默认 4");
        Check.Equal(1, TranslationConfig.Normalize(null, null, null, "zh-CN", "auto", 5000, -3,
            TranslationProviders.MicrosoftFree).Concurrency, "免费服务并发负数夹到 1");
        Check.Equal(8, TranslationConfig.Normalize(null, null, null, "zh-CN", "auto", 5000, 999,
            TranslationProviders.MicrosoftFree).Concurrency, "免费服务并发上限夹到 8");
        Check.Equal(16, TranslationConfig.Normalize("https://x/v1", "m", "", "zh-CN", "en", 5000, 999,
            TranslationProviders.OpenAi).Concurrency, "OpenAI 并发上限仍是 16");
        Check.Equal("openai", TranslationConfig.Normalize("https://x/v1", "m", "", "zh-CN", "en", 5000, 4,
            "bogus").Provider, "未知 provider 归一化成 openai");

        // 字段校验 / 归一化
        var freeSettings = new SettingsFile
        {
            Translation = new TranslationFile
            {
                Provider = TranslationProviders.MicrosoftFree,
                Endpoint = "",
                Model = "",
                Concurrency = 8,
            },
        };
        Check.Equal(0, ConfigFieldRules.ValidateSettings(freeSettings)
            .Count(issue => issue.Path.StartsWith("/translation", StringComparison.Ordinal)),
            "免费配置端点 / 模型为空、并发 8 合法");

        var unknownProvider = new SettingsFile
        {
            Translation = new TranslationFile { Provider = "google" },
        };
        Check.True(ConfigFieldRules.ValidateSettings(unknownProvider)
            .Any(issue => issue.Path == "/translation/provider"), "未知 Provider 校验报错");

        var tooManyFree = new SettingsFile
        {
            Translation = new TranslationFile
            {
                Provider = TranslationProviders.MicrosoftFree,
                Concurrency = 9,
            },
        };
        Check.True(ConfigFieldRules.ValidateSettings(tooManyFree)
            .Any(issue => issue.Path == "/translation/concurrency"), "免费服务并发 9 越界");

        var openAiMax = new SettingsFile
        {
            Translation = new TranslationFile
            {
                Provider = TranslationProviders.OpenAi,
                Endpoint = "https://x/v1",
                Model = "m",
                Concurrency = 16,
            },
        };
        Check.Equal(0, ConfigFieldRules.ValidateSettings(openAiMax)
            .Count(issue => issue.Path.StartsWith("/translation", StringComparison.Ordinal)),
            "OpenAI 并发 16 合法");

        var missingProvider = new SettingsFile
        {
            Translation = new TranslationFile { Provider = null, Concurrency = 0 },
        };
        ConfigFieldRules.NormalizeSettings(missingProvider);
        Check.Equal("openai", missingProvider.Translation!.Provider, "归一化：缺 Provider → openai");
        Check.Equal(4, missingProvider.Translation!.Concurrency, "归一化：并发 0 → 默认 4");

        var freeNormalize = new SettingsFile
        {
            Translation = new TranslationFile { Provider = "Microsoft-Free", Concurrency = 99 },
        };
        ConfigFieldRules.NormalizeSettings(freeNormalize);
        Check.Equal("microsoft-free", freeNormalize.Translation!.Provider, "归一化：Provider 小写");
        Check.Equal(8, freeNormalize.Translation!.Concurrency, "归一化：免费并发夹到 8");

        // 缓存作用域 / 会话签名 / 贴图配置指纹都要包含 provider
        TranslationConfig openCfg = TranslationConfig.Normalize("https://x/v1", "m", "", "zh-CN", "en", 5000);
        TranslationConfig freeCfg = openCfg with { Provider = TranslationProviders.MicrosoftFree };
        Check.NotEqual(TranslationSession.CacheScope(openCfg, "en"),
            TranslationSession.CacheScope(freeCfg, "en"), "缓存作用域包含 provider");
        Check.NotEqual(TranslationSession.Signature(openCfg, "en", new[] { "A" }),
            TranslationSession.Signature(freeCfg, "en", new[] { "A" }), "会话签名包含 provider");
        Check.NotEqual(PinRecognitionPayload.ConfigFingerprintOf(openCfg, "original"),
            PinRecognitionPayload.ConfigFingerprintOf(freeCfg, "original"),
            "贴图配置指纹包含 provider");
    }

    private static TranslationConfig FreeConfig(string source = "en", string target = "zh-CN",
        int timeoutMs = 5000) =>
        TranslationConfig.Normalize(null, null, null, target, source, timeoutMs, 0,
            TranslationProviders.MicrosoftFree);

    private static void MicrosoftFreeRequestCases()
    {
        Check.Equal("zh-Hans", MicrosoftFreeTranslationProvider.MapLanguage("zh-CN"),
            "zh-CN → zh-Hans");
        Check.Equal("zh-Hant", MicrosoftFreeTranslationProvider.MapLanguage("zh-TW"),
            "zh-TW → zh-Hant");
        Check.Equal("zh-Hant", MicrosoftFreeTranslationProvider.MapLanguage("zh-HK"),
            "zh-HK → zh-Hant");
        Check.Equal("en", MicrosoftFreeTranslationProvider.MapLanguage("en"), "en 同码");
        Check.Equal("", MicrosoftFreeTranslationProvider.MapLanguage("auto"), "auto 不映射语言码");
        Check.Equal("", MicrosoftFreeTranslationProvider.MapLanguage(null), "null 不映射语言码");

        string withSource = MicrosoftFreeTranslationProvider.BuildUrl(FreeConfig("en", "zh-CN"));
        Check.Equal("https://edge.microsoft.com/translate/translatetext?from=en&to=zh-Hans&isEnterpriseClient=false",
            withSource, "微软免费 URL 带 from / to / isEnterpriseClient=false");
        string autoSource = MicrosoftFreeTranslationProvider.BuildUrl(FreeConfig("auto", "zh-TW"));
        Check.Equal("https://edge.microsoft.com/translate/translatetext?to=zh-Hant&isEnterpriseClient=false",
            autoSource, "源语言 auto 时省略 from");

        // 请求：POST / JSON 数组 / Accept */* / Content-Type application/json / 无鉴权无 Cookie
        TranslationConfig free = FreeConfig("en", "zh-CN");
        HttpMethod? method = null;
        string? contentType = null;
        string? accept = null;
        string? userAgent = null;
        bool hasAuthOrCookie = false;
        var handler = new StubHttpHandler((request, _, _) =>
        {
            method = request.Method;
            contentType = request.Content?.Headers.ContentType?.MediaType;
            accept = request.Headers.Accept.ToString();
            userAgent = request.Headers.UserAgent.ToString();
            hasAuthOrCookie = request.Headers.Authorization != null ||
                              request.Headers.Contains("Cookie");
            return Task.FromResult(JsonResponse(
                "[{\"translations\":[{\"text\":\"你好\",\"to\":\"zh-Hans\"}]}," +
                "{\"translations\":[{\"text\":\"世界\"}]}]"));
        });
        TranslationResult result = TranslationClient.TranslateAsync(free, new[] { "Hello", "World" },
            "en", CancellationToken.None, handler).GetAwaiter().GetResult();
        Check.True(result.Ok, "微软免费翻译成功");
        Check.Equal("你好,世界", string.Join(",", result.Lines), "微软免费译文按行对齐");
        Check.True(method == HttpMethod.Post, "微软免费用 POST");
        Check.True(contentType == "application/json", "微软免费 Content-Type 为 application/json");
        Check.True(accept != null && accept.Contains("*/*"), "微软免费 Accept 为 */*");
        Check.True(userAgent != null && userAgent.StartsWith("LTools/", StringComparison.Ordinal),
            "微软免费带诚实 LTools User-Agent：" + userAgent);
        Check.False(userAgent != null && (userAgent.Contains("Mozilla") || userAgent.Contains("Chrome") ||
                                          userAgent.Contains("Edg/")), "微软免费不伪装 Edge / Chrome UA");
        Check.False(hasAuthOrCookie, "微软免费不带 Authorization / Cookie");
        Check.Equal(1, handler.Requests.Count, "两个短行合成一次请求");
        Check.Equal("https://edge.microsoft.com/translate/translatetext?from=en&to=zh-Hans&isEnterpriseClient=false",
            handler.Requests[0].Url, "实际请求 URL 正确");
        Check.Equal("[\"Hello\",\"World\"]", handler.Requests[0].Body, "请求体是 JSON 字符串数组");
        Check.True(handler.Requests[0].Auth == null, "请求没有 Authorization");

        // 空行 / 空白行原样保留、不发给端点
        var blankHandler = new StubHttpHandler((_, _, _) => Task.FromResult(JsonResponse(
            "[{\"translations\":[{\"text\":\"甲\"}]},{\"translations\":[{\"text\":\"乙\"}]}]")));
        TranslationResult blanks = TranslationClient.TranslateAsync(free,
            new[] { "Hello", "", "   ", "World" }, "en", CancellationToken.None, blankHandler)
            .GetAwaiter().GetResult();
        Check.True(blanks.Ok, "含空行的翻译成功");
        Check.Equal("甲||   |乙", string.Join("|", blanks.Lines), "空行 / 空白行原样保留且不占请求项");
        Check.Equal("[\"Hello\",\"World\"]", blankHandler.Requests[0].Body, "空行不发给免费端点");

        // 全是空行：不发请求也成功
        var noRequestHandler = new StubHttpHandler((_, _, _) =>
            throw new InvalidOperationException("不应发请求"));
        TranslationResult allBlank = TranslationClient.TranslateAsync(free, new[] { "", "  " },
            "en", CancellationToken.None, noRequestHandler).GetAwaiter().GetResult();
        Check.True(allBlank.Ok, "全是空行时不发请求也成功");
        Check.Equal("|  ", string.Join("|", allBlank.Lines), "全空行原样返回");
        Check.Equal(0, noRequestHandler.Requests.Count, "全空行 0 请求");

        // 流式入口：免费服务没有流式增量，直接返回整条译文
        int partials = 0;
        var streamHandler = new StubHttpHandler((_, _, _) => Task.FromResult(JsonResponse(
            "[{\"translations\":[{\"text\":\"你好\"}]}]")));
        TranslationResult streamed = TranslationClient.TranslateUnitStreamingAsync(free, "Hello", "en",
            CancellationToken.None, _ => partials++, streamHandler).GetAwaiter().GetResult();
        Check.True(streamed.Ok && streamed.Lines[0] == "你好", "免费服务流式入口返回整条译文");
        Check.Equal(0, partials, "免费服务不回调流式增量");
        Check.Equal(1, streamHandler.Requests.Count, "免费服务流式入口只发一次请求");
        Check.Equal("https://edge.microsoft.com/translate/translatetext?from=en&to=zh-Hans&isEnterpriseClient=false",
            streamHandler.Requests[0].Url, "流式入口仍走微软免费端点");
    }

    private static void MicrosoftFreeParseCases()
    {
        TranslationResult ok = MicrosoftFreeTranslationProvider.ParseResponse(
            "[{\"translations\":[{\"text\":\"你好\",\"to\":\"zh-Hans\"}]}]", 1);
        Check.True(ok.Ok && ok.Lines.Count == 1 && ok.Lines[0] == "你好", "微软免费响应解析正常");
        Check.True(ok.Lines[0] == "你好" && ok.HttpStatus == 200, "成功结果带 200");

        void ParseFails(string body, int count, string what)
        {
            TranslationResult result = MicrosoftFreeTranslationProvider.ParseResponse(body, count);
            Check.False(result.Ok, what + "：失败");
            Check.Equal(TranslationFailure.parse, result.Failure, what + "：归解析失败");
            Check.True(result.Error.Contains("切换"), what + "：提示切换其他服务");
        }

        ParseFails("", 1, "空响应");
        ParseFails("   ", 1, "空白响应");
        ParseFails("not json", 1, "非 JSON");
        ParseFails("{}", 1, "根不是数组");
        ParseFails("[]", 1, "数组长度对不上");
        ParseFails("[{\"translations\":[{\"text\":\"a\"}]},{\"translations\":[{\"text\":\"b\"}]}]", 1,
            "数组项数比输入多");
        ParseFails("[{\"translations\":[]}]", 1, "translations 为空");
        ParseFails("[{\"translations\":[{\"to\":\"zh-Hans\"}]}]", 1, "缺 text 字段");
        ParseFails("[{\"translations\":[{\"text\":123}]}]", 1, "text 不是字符串");
        ParseFails("[{\"translations\":[{\"text\":null}]}]", 1, "text 是 null");
        ParseFails("[{\"translations\":{}}]", 1, "translations 不是数组");
        ParseFails("[\"text\"]", 1, "数组项不是对象");

        // 200 但内容不是合法响应：翻译入口也归解析失败
        var bad = new StubHttpHandler((_, _, _) => Task.FromResult(JsonResponse("{\"error\":\"bad\"}")));
        TranslationResult badResult = TranslationClient.TranslateAsync(FreeConfig(), new[] { "Hello" },
            "en", CancellationToken.None, bad).GetAwaiter().GetResult();
        Check.Equal(TranslationFailure.parse, badResult.Failure, "200 非预期响应归解析失败");
        Check.True(badResult.Error.Contains("切换"), "200 非预期响应提示切换服务");
    }

    private static void MicrosoftFreeBatchingCases()
    {
        // 长行切分：每片不超过 1800 字符，分隔符保留，拼回原文
        string longLine = string.Join("。", Enumerable.Repeat(
            "This is a long sentence used to test splitting and joining translation pieces with spaces.", 30));
        Check.True(longLine.Length > 1800, "测试长行超过单请求 1800 字符");
        List<MicrosoftFreeTranslationProvider.Piece> pieces =
            MicrosoftFreeTranslationProvider.SplitLine(longLine, 1800);
        Check.True(pieces.Count >= 2, "长行被切成多片");
        Check.True(pieces.All(piece => piece.Text.Length <= 1800), "每片都不超过 1800 字符");
        Check.Equal(longLine, string.Concat(pieces.Select(piece => piece.Text + piece.Separator)),
            "切分保留分隔符且能原样拼回");

        // 长行翻译：响应原样返回时拼回原文，请求分批不超限
        var echo = new StubHttpHandler((_, body, _) => Task.FromResult(JsonResponse(EchoArray(body))));
        string[] multiLines = { longLine, "", "Second line", longLine };
        TranslationResult longResult = TranslationClient.TranslateAsync(FreeConfig(), multiLines,
            "en", CancellationToken.None, echo).GetAwaiter().GetResult();
        Check.True(longResult.Ok, "长行 + 空行 + 多行翻译成功");
        Check.Equal(string.Join("|", multiLines), string.Join("|", longResult.Lines),
            "长行切片拼回与多行顺序 / 空行都正确");
        Check.True(echo.Requests.Count >= 2, "长行拆成多次请求");
        foreach (string requestBody in echo.Requests.Select(request => request.Body))
        {
            JsonElement array = JsonDocument.Parse(requestBody).RootElement;
            int count = array.GetArrayLength();
            int chars = 0;
            foreach (JsonElement item in array.EnumerateArray())
                chars += (item.GetString() ?? "").Length;
            Check.True(count <= 50, "单请求不超过 50 条");
            Check.True(chars <= 1800, "单请求总字符不超过 1800");
        }

        // 60 个短行：按 50 条分批，顺序与结果完整
        var manyHandler = new StubHttpHandler((_, body, _) => Task.FromResult(JsonResponse(PrefixArray(body, "T:"))));
        string[] many = Enumerable.Range(0, 60).Select(i => "line " + i).ToArray();
        TranslationResult manyResult = TranslationClient.TranslateAsync(FreeConfig(), many, "en",
            CancellationToken.None, manyHandler).GetAwaiter().GetResult();
        Check.True(manyResult.Ok, "60 个短行翻译成功");
        Check.Equal(2, manyHandler.Requests.Count, "60 条按 50 条上限分成 2 次请求");
        Check.Equal(50, JsonDocument.Parse(manyHandler.Requests[0].Body).RootElement.GetArrayLength(),
            "第一批 50 条");
        Check.Equal(10, JsonDocument.Parse(manyHandler.Requests[1].Body).RootElement.GetArrayLength(),
            "第二批 10 条");
        Check.Equal("T:line 0,T:line 59", manyResult.Lines[0] + "," + manyResult.Lines[59],
            "跨批结果按原顺序接回");

        // 4 条各 600 字符：按 1800 字符分批成 3 + 1
        var charHandler = new StubHttpHandler((_, body, _) => Task.FromResult(JsonResponse(EchoArray(body))));
        string[] chunks = Enumerable.Repeat(new string('a', 600), 4).ToArray();
        TranslationResult charResult = TranslationClient.TranslateAsync(FreeConfig(), chunks, "en",
            CancellationToken.None, charHandler).GetAwaiter().GetResult();
        Check.True(charResult.Ok, "按字符分批翻译成功");
        Check.Equal(2, charHandler.Requests.Count, "4 × 600 字符按 1800 上限分成 2 次请求");
        Check.Equal(3, JsonDocument.Parse(charHandler.Requests[0].Body).RootElement.GetArrayLength(),
            "字符批次第一批 3 条");
        Check.Equal(1, JsonDocument.Parse(charHandler.Requests[1].Body).RootElement.GetArrayLength(),
            "字符批次第二批 1 条");
        Check.Equal(string.Join("|", chunks), string.Join("|", charResult.Lines), "字符分批结果完整");
    }

    private static string EchoArray(string requestBody)
    {
        var items = JsonDocument.Parse(requestBody).RootElement.EnumerateArray()
            .Select(item => item.GetString() ?? "").ToList();
        return "[" + string.Join(",", items.Select(text =>
            "{\"translations\":[{\"text\":" + JsonSerializer.Serialize(text, TranslationClient.JsonOptions) + "}]}")) + "]";
    }

    private static string PrefixArray(string requestBody, string prefix)
    {
        var items = JsonDocument.Parse(requestBody).RootElement.EnumerateArray()
            .Select(item => prefix + (item.GetString() ?? "")).ToList();
        return "[" + string.Join(",", items.Select(text =>
            "{\"translations\":[{\"text\":" + JsonSerializer.Serialize(text, TranslationClient.JsonOptions) + "}]}")) + "]";
    }

    private static void MicrosoftFreeErrorCases()
    {
        TranslationConfig free = FreeConfig();

        // 429 + Retry-After
        var limited = new StubHttpHandler((_, _, _) =>
        {
            var response = new HttpResponseMessage((HttpStatusCode)429)
            {
                Content = new StringContent("{\"error\":\"slow down\"}", Encoding.UTF8, "application/json"),
            };
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(3));
            return Task.FromResult(response);
        });
        TranslationResult rate = TranslationClient.TranslateAsync(free, new[] { "Hello" }, "en",
            CancellationToken.None, limited).GetAwaiter().GetResult();
        Check.Equal(TranslationFailure.http, rate.Failure, "429 归 http 失败");
        Check.Equal(429, rate.HttpStatus, "429 保留状态码");
        Check.Equal(TimeSpan.FromSeconds(3), rate.RetryAfter, "429 保留 Retry-After");
        Check.True(rate.Error.Contains("限流") && rate.Error.Contains("切换"),
            "429 提示限流并建议切换");
        Check.True(TranslationClient.IsRateLimited(rate), "429 可识别为限流");
        Check.True(TranslationClient.IsRetryable(rate), "429 可重试");

        // 500
        var serverError = new StubHttpHandler((_, _, _) =>
            Task.FromResult(JsonResponse("{\"error\":\"boom\"}", 500)));
        TranslationResult server = TranslationClient.TranslateAsync(free, new[] { "Hello" }, "en",
            CancellationToken.None, serverError).GetAwaiter().GetResult();
        Check.Equal(500, server.HttpStatus, "500 保留状态码");
        Check.True(server.Error.Contains("500") && server.Error.Contains("boom"),
            "500 提示状态码并带响应片段");
        Check.True(TranslationClient.IsRetryable(server), "500 可重试");

        // 403：鉴权类失败不重试、提示切换（不贴响应体）
        var forbidden = new StubHttpHandler((_, _, _) =>
            Task.FromResult(JsonResponse("denied-detail", 403)));
        TranslationResult denied = TranslationClient.TranslateAsync(free, new[] { "Hello" }, "en",
            CancellationToken.None, forbidden).GetAwaiter().GetResult();
        Check.Equal(403, denied.HttpStatus, "403 保留状态码");
        Check.True(denied.Error.Contains("403") && denied.Error.Contains("切换"),
            "403 提示状态码并建议切换");
        Check.False(denied.Error.Contains("denied-detail"), "403 不贴响应体");
        Check.True(TranslationClient.IsAuthFailure(denied), "403 识别为鉴权类失败");
        Check.False(TranslationClient.IsRetryable(denied), "403 不自动重试");

        // 400 / 404
        var badRequest = new StubHttpHandler((_, _, _) =>
            Task.FromResult(JsonResponse("bad-input", 400)));
        TranslationResult bad = TranslationClient.TranslateAsync(free, new[] { "Hello" }, "en",
            CancellationToken.None, badRequest).GetAwaiter().GetResult();
        Check.True(bad.Error.Contains("400") && bad.Error.Contains("bad-input"),
            "400 提示状态码并带响应片段");
        var notFound = new StubHttpHandler((_, _, _) => Task.FromResult(JsonResponse("", 404)));
        TranslationResult missing = TranslationClient.TranslateAsync(free, new[] { "Hello" }, "en",
            CancellationToken.None, notFound).GetAwaiter().GetResult();
        Check.True(missing.Error.Contains("404"), "404 提示状态码");
        Check.False(TranslationClient.IsRetryable(missing), "404 不自动重试");

        // 网络错误
        var offline = new StubHttpHandler((_, _, _) =>
            throw new HttpRequestException("offline-test"));
        TranslationResult network = TranslationClient.TranslateAsync(free, new[] { "Hello" }, "en",
            CancellationToken.None, offline).GetAwaiter().GetResult();
        Check.Equal(TranslationFailure.http, network.Failure, "网络错误归 http");
        Check.Equal(0, network.HttpStatus, "网络错误状态码 0");
        Check.True(network.Error.Contains("连不上免费翻译服务") && network.Error.Contains("offline-test"),
            "网络错误说明连不上免费翻译服务");
        Check.True(TranslationClient.IsRetryable(network), "网络错误可重试");

        // 超时
        var slow = new StubHttpHandler(async (_, _, token) =>
        {
            await Task.Delay(3000, token).ConfigureAwait(false);
            return JsonResponse("[{\"translations\":[{\"text\":\"慢\"}]}]");
        });
        TranslationResult timeout = TranslationClient.TranslateAsync(free with { TimeoutMs = 1000 },
            new[] { "Hello" }, "en", CancellationToken.None, slow).GetAwaiter().GetResult();
        Check.Equal(TranslationFailure.timeout, timeout.Failure, "超时归 timeout");
        Check.True(timeout.Error.Contains("超时"), "超时文案写明超时");
        Check.True(TranslationClient.IsRetryable(timeout), "超时可重试");

        // 取消
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelHandler = new StubHttpHandler(async (_, _, token) =>
        {
            await Task.Delay(50, token).ConfigureAwait(false);
            return JsonResponse("[{\"translations\":[{\"text\":\"x\"}]}]");
        });
        TranslationResult cancelled = TranslationClient.TranslateAsync(free, new[] { "Hello" }, "en",
            cts.Token, cancelHandler).GetAwaiter().GetResult();
        Check.Equal(TranslationFailure.cancelled, cancelled.Failure, "取消归 cancelled");
        Check.True(cancelled.Error.Contains("取消"), "取消文案写明已取消");

        // 描述函数边界
        Check.True(MicrosoftFreeTranslationProvider.Describe(HttpStatusCode.TooManyRequests, "x")
            .Contains("限流"), "Describe 429 写限流");
        Check.True(MicrosoftFreeTranslationProvider.Describe(HttpStatusCode.Forbidden, "x")
            .Contains("403"), "Describe 403 写状态码");
        Check.True(MicrosoftFreeTranslationProvider.Describe(HttpStatusCode.BadRequest, "detail")
            .Contains("detail"), "Describe 400 带响应片段");
    }

    private static void TranslationProviderDispatchCases()
    {
        TranslationConfig free = FreeConfig();
        var handler = new StubHttpHandler((request, _, _) =>
        {
            bool isMicrosoft = request.RequestUri?.Host == "edge.microsoft.com";
            string text = isMicrosoft ? "免费译文" : "OpenAI 译文";
            return Task.FromResult(JsonResponse(isMicrosoft
                ? "[{\"translations\":[{\"text\":\"" + text + "\"}]}]"
                : "{\"choices\":[{\"message\":{\"content\":\"[\\\"" + text + "\\\"]\"}}]}"));
        });
        TranslationResult freeResult = TranslationClient.TranslateAsync(free, new[] { "Hello" }, "en",
            CancellationToken.None, handler).GetAwaiter().GetResult();
        Check.True(freeResult.Ok && freeResult.Lines[0] == "免费译文", "免费 provider 分发到微软端点");

        TranslationConfig open = TranslationConfig.Normalize("https://api.example.com/v1", "m", "",
            "zh-CN", "en", 5000, 4, TranslationProviders.OpenAi);
        TranslationResult openResult = TranslationClient.TranslateAsync(open, new[] { "Hello" }, "en",
            CancellationToken.None, handler).GetAwaiter().GetResult();
        Check.True(openResult.Ok && openResult.Lines[0] == "OpenAI 译文",
            "OpenAI provider 分发到 chat/completions");
        Check.Equal(2, handler.Requests.Count, "两种 provider 各发一次请求");
        Check.Equal("https://api.example.com/v1/chat/completions", handler.Requests[1].Url,
            "OpenAI provider URL 照旧");

        // OpenAI 未配置：前置条件失败，并提示可选用免费翻译
        TranslationResult unconfigured = TranslationClient.TranslateAsync(
            TranslationConfig.Normalize("", "", "", "zh-CN", "auto", 5000), new[] { "Hello" },
            "en", CancellationToken.None, handler).GetAwaiter().GetResult();
        Check.Equal(TranslationFailure.precondition, unconfigured.Failure, "OpenAI 未配置归前置条件");
        Check.True(unconfigured.Error.Contains("免费"), "未配置提示可选用免费翻译");

        // 空输入
        TranslationResult empty = TranslationClient.TranslateAsync(free, Array.Empty<string>(), "en",
            CancellationToken.None, handler).GetAwaiter().GetResult();
        Check.Equal(TranslationFailure.precondition, empty.Failure, "没有要翻译的内容归前置条件");
    }
}
