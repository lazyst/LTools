using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LTools.Features.CapturePro;

/// <summary>一次翻译的配置（服务 / 端点 / 模型 / 密钥 / 源与目标语言 / 超时 / 并发上限）。</summary>
internal sealed record TranslationConfig(string Endpoint, string Model, string ApiKey, string Target,
    string Source, int TimeoutMs, int Concurrency = 4, string Provider = TranslationProviders.OpenAi)
{
    /// <summary>默认并发上限（方案拍板：默认 4）。</summary>
    public const int DefaultConcurrency = 4;

    public const int MinConcurrency = 1;

    public const int MaxConcurrency = 16;

    /// <summary>OpenAI 兼容服务要端点与模型都填；免费服务不需要。</summary>
    public bool IsReady =>
        !TranslationProviders.Get(Provider).RequiresEndpoint ||
        (Endpoint.Length > 0 && Model.Length > 0);

    public static int NormalizeConcurrency(int value, string? provider = null)
    {
        TranslationProviderInfo info = TranslationProviders.Get(provider);
        return value == 0
            ? info.DefaultConcurrency
            : Math.Clamp(value, MinConcurrency, info.MaxConcurrency);
    }

    public static TranslationConfig Normalize(string? endpoint, string? model, string? apiKey,
        string? target, string? source, int timeoutMs, int concurrency = 0, string? provider = null)
    {
        string normalizedProvider = TranslationProviders.Normalize(provider);
        return new(
            (endpoint ?? "").Trim().TrimEnd('/'),
            (model ?? "").Trim(),
            (apiKey ?? "").Trim(),
            TranslationLanguages.Normalize(target),
            TranslationLanguages.NormalizeSource(source),
            Math.Clamp(timeoutMs <= 0 ? 30000 : timeoutMs, 1000, 120000),
            NormalizeConcurrency(concurrency, normalizedProvider),
            normalizedProvider);
    }

    public static readonly TranslationConfig Empty = new("", "", "", TranslationLanguages.DefaultTarget,
        TranslationLanguages.Auto, 30000, DefaultConcurrency, TranslationProviders.OpenAi);
}

/// <summary>失败的性质：调用方据此决定是「前置条件 / 超时 / 取消」还是普通失败。</summary>
/// <remarks>
/// 文字是给最终用户看的，程序按性质分支时读这里，别按 <see cref="TranslationResult.Error"/> 猜。
/// </remarks>
internal enum TranslationFailure
{
    none,

    /// <summary>端点 / 模型没配，或参数本身不成立。</summary>
    precondition,

    /// <summary>用户按了取消 / 关了窗。</summary>
    cancelled,

    /// <summary>超过配置里的单次请求超时。</summary>
    timeout,

    /// <summary>连不上，或端点回了非 2xx。</summary>
    http,

    /// <summary>回包解析不出译文（没有正文 / 行数对不上）。</summary>
    parse,

    /// <summary>其它未分类失败。</summary>
    unknown,
}

/// <summary>一次翻译的结果（失败时 <see cref="Error"/> 是能直接给人看的中文原因）。</summary>
/// <remarks>
/// <see cref="HttpStatus"/> 与 <see cref="RetryAfter"/> 给调度器判断可重试 / 429 停派 / 退避用；
/// 失败性质仍然只看 <see cref="Failure"/>，别按错误文本猜。
/// </remarks>
internal sealed record TranslationResult(bool Ok, IReadOnlyList<string> Lines, string Error,
    TranslationFailure Failure = TranslationFailure.unknown, int HttpStatus = 0,
    TimeSpan? RetryAfter = null)
{
    public static TranslationResult Fail(string error,
        TranslationFailure failure = TranslationFailure.unknown, int httpStatus = 0,
        TimeSpan? retryAfter = null) =>
        new(false, Array.Empty<string>(), error, failure, httpStatus, retryAfter);

    public static TranslationResult Success(IReadOnlyList<string> lines) =>
        new(true, lines, "", TranslationFailure.none, 200);
}

/// <summary>翻译 provider 的客户端实现：按行翻译、行数对齐；具体协议由各 provider 负责。</summary>
internal interface ITranslationProvider
{
    string Id { get; }

    Task<TranslationResult> TranslateAsync(TranslationConfig config, IReadOnlyList<string> lines,
        CancellationToken token, HttpMessageHandler? handler = null);

    Task<TranslationResult> TranslateUnitStreamingAsync(TranslationConfig config, string text,
        CancellationToken token, Action<string>? onPartial = null, HttpMessageHandler? handler = null);
}

/// <summary>
/// 识别结果的在线翻译入口：按配置里的 <see cref="TranslationConfig.Provider"/> 分发到
/// OpenAI 兼容端点或内置免费翻译服务；公共的端点校验、重试判定与错误映射也在这里。
/// </summary>
/// <remarks>
/// <para>
/// 照上游 <c>translationservice</c> / <c>translationjob</c> 的语义：**按行翻译、行数对齐**，
/// 这样译文能摆回原来的行框里（<c>ScreenshotOcrTextLayer</c> 的 overlay translation）。
/// </para>
/// <para>
/// 失败从不假装成功：调用方拿到 <c>Ok = false</c> 就把原因显示出来。
/// </para>
/// </remarks>
internal static class TranslationClient
{
    private const int MaxErrorText = 200;

    private static readonly HttpClient Http = new()
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };

    /// <summary>请求体保留中文（默认编码器会把每个汉字转成 <c>\uXXXX</c>，既费字节也不便排查）。</summary>
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    // ============ 端点 / 公共判定 ============

    /// <summary>端点校验（照上游 <c>validTranslationEndpoint</c>：绝对 http(s)、有主机、不带 fragment）。</summary>
    public static bool ValidateEndpoint(string? endpoint, out string error)
    {
        error = "";
        string value = (endpoint ?? "").Trim();
        if (value.Length == 0)
        {
            error = "请填端点地址（例如 https://api.openai.com/v1）";
            return false;
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) || uri == null)
        {
            error = "端点不是合法的网址";
            return false;
        }

        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
        {
            error = "端点必须以 http:// 或 https:// 开头";
            return false;
        }

        if (uri.Host.Length == 0)
        {
            error = "端点缺少主机名";
            return false;
        }

        if (!string.IsNullOrEmpty(uri.Fragment))
        {
            error = "端点不能带 #fragment";
            return false;
        }

        return true;
    }

    internal static ITranslationProvider ProviderFor(string? providerId) =>
        TranslationProviders.Normalize(providerId) switch
        {
            TranslationProviders.MicrosoftFree => MicrosoftFreeTranslationProvider.Instance,
            _ => OpenAiTranslationProvider.Instance,
        };

    // ============ OpenAI 兼容辅助入口（自测与旧调用方共用） ============

    public static string ChatUrl(string endpoint) => OpenAiTranslationProvider.ChatUrl(endpoint);

    public static string BuildBody(TranslationConfig config, IReadOnlyList<string> lines,
        bool stream = false) => OpenAiTranslationProvider.BuildBody(config, lines, stream);

    public static string? ExtractContent(string? responseBody) =>
        OpenAiTranslationProvider.ExtractContent(responseBody);

    public static string StripFence(string content) => OpenAiTranslationProvider.StripFence(content);

    public static bool TryParseLines(string? content, int count, out IReadOnlyList<string> lines,
        out string error) => OpenAiTranslationProvider.TryParseLines(content, count, out lines, out error);

    public static string StripNumbering(string line) => OpenAiTranslationProvider.StripNumbering(line);

    public static string ExtractPartialSingle(string? raw) =>
        OpenAiTranslationProvider.ExtractPartialSingle(raw);

    // ============ 网络入口 ============

    /// <summary>
    /// 翻译一组行（非流式批量：动作 <c>text.translate</c> / 设置页测试按钮用）；取消（用户按取消 / 关窗）
    /// 返回 <c>Failed</c> 且原因写「已取消」。<paramref name="handler"/> 只给自测注入假 HTTP 用。
    /// </summary>
    public static Task<TranslationResult> TranslateAsync(TranslationConfig config,
        IReadOnlyList<string> lines, string sourceKey, CancellationToken token,
        HttpMessageHandler? handler = null)
    {
        TranslationProviderInfo info = TranslationProviders.Get(config.Provider);
        if (!config.IsReady)
            return Task.FromResult(TranslationResult.Fail("还没配置翻译端点或模型（也可切换到微软翻译（免费））", TranslationFailure.precondition));
        if (info.RequiresEndpoint && !ValidateEndpoint(config.Endpoint, out string endpointError))
            return Task.FromResult(TranslationResult.Fail(endpointError, TranslationFailure.precondition));
        if (lines.Count == 0)
            return Task.FromResult(TranslationResult.Fail("没有要翻译的内容", TranslationFailure.precondition));

        TranslationConfig request = config with
        {
            Provider = info.Id,
            Source = TranslationLanguages.NormalizeSource(sourceKey),
        };
        return ProviderFor(info.Id).TranslateAsync(request, lines, token, handler);
    }

    /// <summary>
    /// 翻译单个翻译单元（段落 / 行）：OpenAI 兼容服务优先 <c>stream=true</c> 走 SSE 增量回调
    /// <paramref name="onPartial"/>，解析失败 / 端点不支持流式时对**同一单元**回退一次非流式请求；
    /// 免费服务没有流式，直接返回整条译文。
    /// </summary>
    public static Task<TranslationResult> TranslateUnitStreamingAsync(TranslationConfig config,
        string text, string sourceKey, CancellationToken token, Action<string>? onPartial = null,
        HttpMessageHandler? handler = null)
    {
        TranslationProviderInfo info = TranslationProviders.Get(config.Provider);
        if (!config.IsReady)
            return Task.FromResult(TranslationResult.Fail("还没配置翻译端点或模型（也可切换到微软翻译（免费））", TranslationFailure.precondition));
        if (info.RequiresEndpoint && !ValidateEndpoint(config.Endpoint, out string endpointError))
            return Task.FromResult(TranslationResult.Fail(endpointError, TranslationFailure.precondition));
        if (string.IsNullOrEmpty(text))
            return Task.FromResult(TranslationResult.Fail("没有要翻译的内容", TranslationFailure.precondition));

        TranslationConfig request = config with
        {
            Provider = info.Id,
            Source = TranslationLanguages.NormalizeSource(sourceKey),
        };
        return ProviderFor(info.Id).TranslateUnitStreamingAsync(request, text, token, onPartial, handler);
    }

    /// <summary>失败是否值得自动重试：超时 / 网络错误 / 408 / 429 / 5xx；鉴权 / 参数 / 解析失败不重试。</summary>
    public static bool IsRetryable(TranslationResult result)
    {
        if (result.Ok) return false;
        return result.Failure switch
        {
            TranslationFailure.timeout => true,
            TranslationFailure.http => result.HttpStatus == 0 || result.HttpStatus == 408 ||
                                      result.HttpStatus == 429 || result.HttpStatus >= 500,
            _ => false,
        };
    }

    public static bool IsRateLimited(TranslationResult result) =>
        !result.Ok && result.Failure == TranslationFailure.http && result.HttpStatus == 429;

    public static bool IsAuthFailure(TranslationResult result) =>
        !result.Ok && result.Failure == TranslationFailure.http &&
        result.HttpStatus is 401 or 402 or 403;

    // ============ 共享 HTTP 辅助 ============

    internal static Task<HttpResponseMessage> SendAsync(HttpRequestMessage message,
        HttpCompletionOption completion, CancellationToken token, HttpMessageHandler? handler)
    {
        if (handler == null)
            return Http.SendAsync(message, completion, token);
        // 自测注入的假 handler 不参与真实连接池；invoker 不拥有 handler，不释放它。
        var invoker = new HttpMessageInvoker(handler, disposeHandler: false);
        return invoker.SendAsync(message, token);
    }

    internal static TranslationResult HttpFailure(HttpResponseMessage response, string? body,
        Func<HttpStatusCode, string?, string>? describe = null)
    {
        int status = (int)response.StatusCode;
        string message = (describe ?? Describe)(response.StatusCode, body);
        return TranslationResult.Fail(message, TranslationFailure.http, status, RetryAfterOf(response));
    }

    /// <summary>解析 <c>Retry-After</c>（秒数或 HTTP 日期，夹到 0–120 秒）；没有则 <c>null</c>。</summary>
    public static TimeSpan? RetryAfterOf(HttpResponseMessage response)
    {
        RetryConditionHeaderValue? header = response.Headers.RetryAfter;
        TimeSpan? value = null;
        if (header?.Delta is { } delta) value = delta;
        else if (header?.Date is { } date) value = date - DateTimeOffset.UtcNow;
        else if (response.Headers.TryGetValues("retry-after-ms", out IEnumerable<string>? values))
        {
            foreach (string raw in values)
            {
                if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double ms))
                {
                    value = TimeSpan.FromMilliseconds(ms);
                    break;
                }
            }
        }

        if (value == null) return null;
        double totalMs = Math.Clamp(value.Value.TotalMilliseconds, 0, 120000);
        return TimeSpan.FromMilliseconds(totalMs);
    }

    /// <summary>状态码 → 人话（带一小段响应体，便于看出是键错了还是路径错了）。</summary>
    public static string Describe(HttpStatusCode status, string? body)
    {
        int code = (int)status;
        string snippet = Snippet(body);
        string reason = code switch
        {
            400 => "翻译请求被拒绝（400）",
            401 or 403 => "翻译端点拒绝了这个密钥（" + code + "）",
            404 => "端点路径不对（404），地址应填到 …/v1",
            429 => "翻译端点限流（429），稍后再试",
            >= 500 => "翻译端点出错（" + code + "）",
            _ => "翻译端点返回 " + code,
        };

        return snippet.Length > 0 ? reason + "：" + snippet : reason;
    }

    internal static string Snippet(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return "";
        string text = body.Replace("\r", " ").Replace("\n", " ").Trim();
        if (text.Length > MaxErrorText) text = text[..MaxErrorText] + "…";
        return text;
    }
}
