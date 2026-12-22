using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace LTools.Features.CapturePro;

/// <summary>
/// 微软 Edge 免费翻译：POST <c>edge.microsoft.com/translate/translatetext</c>，
/// JSON 字符串数组、无鉴权、无 Cookie、无流式；单请求不超过 1800 字符 / 50 条。
/// </summary>
/// <remarks>
/// 这是 Edge 浏览器自带的翻译端点，不是面向第三方开发者的正式 API；可能限流、改协议或失效。
/// 文本会发送给 Microsoft，设置页会常驻提示。真机实测该端点拒绝「没有 User-Agent」的请求
/// （400 Client Browser Version not supported），但接受诚实的 <c>LTools/&lt;版本&gt;</c>，不伪装 Edge / Chrome。
/// </remarks>
internal sealed class MicrosoftFreeTranslationProvider : ITranslationProvider
{
    public const string Endpoint = "https://edge.microsoft.com/translate/translatetext";

    private const string ParseError = "免费翻译返回格式异常，接口可能已变更，请切换其他翻译服务";

    public static readonly MicrosoftFreeTranslationProvider Instance = new();

    /// <summary>诚实的客户端标识（不伪装 Edge / Chrome）；真机验证端点只要求非空 User-Agent。</summary>
    internal static string UserAgent
    {
        get
        {
            Version? version = typeof(MicrosoftFreeTranslationProvider).Assembly.GetName().Version;
            return "LTools/" + (version?.ToString() ?? "0");
        }
    }

    public string Id => TranslationProviders.MicrosoftFree;

    public Task<TranslationResult> TranslateUnitStreamingAsync(TranslationConfig config, string text,
        CancellationToken token, Action<string>? onPartial = null, HttpMessageHandler? handler = null) =>
        TranslateAsync(config, new[] { text }, token, handler);

    public async Task<TranslationResult> TranslateAsync(TranslationConfig config,
        IReadOnlyList<string> lines, CancellationToken token, HttpMessageHandler? handler = null)
    {
        if (lines.Count == 0)
            return TranslationResult.Fail("没有要翻译的内容", TranslationFailure.precondition);

        TranslationProviderInfo info = TranslationProviders.Get(Id);
        int maxChars = info.MaxBatchChars > 0 ? info.MaxBatchChars : 1800;
        int maxItems = info.MaxBatchItems > 0 ? info.MaxBatchItems : 50;

        var plans = new List<LinePlan>(lines.Count);
        var pieces = new List<PieceRef>();
        for (int i = 0; i < lines.Count; i++)
        {
            string line = lines[i] ?? "";
            var plan = new LinePlan();
            if (string.IsNullOrWhiteSpace(line))
            {
                plan.Fixed = true;
                plan.FixedText = line;
            }
            else
            {
                foreach (Piece piece in SplitLine(line, maxChars))
                {
                    plan.Pieces.Add(piece);
                    pieces.Add(new PieceRef(i, plan.Pieces.Count - 1));
                }
            }

            plans.Add(plan);
        }

        int index = 0;
        while (index < pieces.Count)
        {
            var batch = new List<PieceRef>();
            var texts = new List<string>();
            int chars = 0;
            while (index < pieces.Count && batch.Count < maxItems)
            {
                PieceRef reference = pieces[index];
                Piece piece = plans[reference.Line].Pieces[reference.Piece];
                if (batch.Count > 0 && chars + piece.Text.Length > maxChars) break;
                batch.Add(reference);
                texts.Add(piece.Text);
                chars += piece.Text.Length;
                index++;
            }

            TranslationResult result = await SendBatchAsync(config, texts, token, handler).ConfigureAwait(false);
            if (!result.Ok) return result;
            for (int j = 0; j < batch.Count; j++)
                plans[batch[j].Line].Pieces[batch[j].Piece].Translated = result.Lines[j];
        }

        var output = new string[plans.Count];
        for (int i = 0; i < plans.Count; i++)
        {
            LinePlan plan = plans[i];
            if (plan.Fixed)
            {
                output[i] = plan.FixedText;
                continue;
            }

            var sb = new StringBuilder();
            foreach (Piece piece in plan.Pieces)
                sb.Append(piece.Translated).Append(piece.Separator);
            output[i] = sb.ToString();
        }

        return TranslationResult.Success(output);
    }

    // ============ 请求 ============

    internal static string BuildUrl(TranslationConfig config)
    {
        string source = MapLanguage(TranslationLanguages.NormalizeSource(config.Source));
        string target = MapLanguage(TranslationLanguages.Normalize(config.Target));
        var sb = new StringBuilder(TranslationProviders.Get(TranslationProviders.MicrosoftFree).BuiltInEndpoint ?? Endpoint);
        sb.Append('?');
        if (source.Length > 0)
            sb.Append("from=").Append(Uri.EscapeDataString(source)).Append('&');
        sb.Append("to=").Append(Uri.EscapeDataString(target));
        sb.Append("&isEnterpriseClient=false");
        return sb.ToString();
    }

    /// <summary>LTools 语言键 → Edge 翻译端点的语言码；auto 返回空串（不传 from）。</summary>
    internal static string MapLanguage(string? key)
    {
        string text = (key ?? "").Trim();
        return text.ToLowerInvariant() switch
        {
            "" or "auto" => "",
            "zh-cn" => "zh-Hans",
            "zh-tw" or "zh-hk" => "zh-Hant",
            _ => text,
        };
    }

    private static async Task<TranslationResult> SendBatchAsync(TranslationConfig config,
        IReadOnlyList<string> texts, CancellationToken token, HttpMessageHandler? handler)
    {
        string json = JsonSerializer.Serialize(texts, TranslationClient.JsonOptions);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(config.TimeoutMs));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, timeout.Token);

        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, BuildUrl(config))
            {
                Content = new StringContent(json, Encoding.UTF8),
            };
            message.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));
            message.Headers.UserAgent.ParseAdd(UserAgent);

            using HttpResponseMessage response =
                await TranslationClient.SendAsync(message, HttpCompletionOption.ResponseContentRead,
                    linked.Token, handler).ConfigureAwait(false);
            string responseBody = await response.Content.ReadAsStringAsync(linked.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return TranslationClient.HttpFailure(response, responseBody, Describe);

            return ParseResponse(responseBody, texts.Count);
        }
        catch (OperationCanceledException)
        {
            return token.IsCancellationRequested
                ? TranslationResult.Fail("已取消翻译", TranslationFailure.cancelled)
                : TranslationResult.Fail(
                    string.Format(CultureInfo.CurrentCulture, "免费翻译超时（{0} 秒）",
                        Math.Max(1, config.TimeoutMs / 1000)), TranslationFailure.timeout);
        }
        catch (HttpRequestException ex)
        {
            return TranslationResult.Fail("连不上免费翻译服务：" + ex.Message, TranslationFailure.http);
        }
        catch (Exception ex)
        {
            return TranslationResult.Fail("免费翻译失败：" + ex.Message, TranslationFailure.unknown);
        }
    }

    internal static TranslationResult ParseResponse(string? body, int expectedCount)
    {
        if (string.IsNullOrWhiteSpace(body))
            return TranslationResult.Fail(ParseError, TranslationFailure.parse);

        try
        {
            JsonNode? root = JsonNode.Parse(body);
            if (root is not JsonArray array || array.Count != expectedCount)
                return TranslationResult.Fail(ParseError, TranslationFailure.parse);

            var lines = new List<string>(expectedCount);
            foreach (JsonNode? item in array)
            {
                if (item is not JsonObject obj ||
                    obj["translations"] is not JsonArray { Count: > 0 } translations ||
                    translations[0] is not JsonObject first ||
                    first["text"] is not JsonValue value ||
                    !value.TryGetValue(out string? text))
                {
                    return TranslationResult.Fail(ParseError, TranslationFailure.parse);
                }

                lines.Add(text);
            }

            return TranslationResult.Success(lines);
        }
        catch (JsonException)
        {
            return TranslationResult.Fail(ParseError, TranslationFailure.parse);
        }
    }

    internal static string Describe(HttpStatusCode status, string? body)
    {
        int code = (int)status;
        string reason = code switch
        {
            400 => "免费翻译请求被拒绝（400）",
            401 or 403 => "免费翻译端点拒绝了请求（" + code + "），可能已限流或接口变更，请切换其他翻译服务",
            404 => "免费翻译端点路径不对（404），接口可能已变更",
            429 => "免费翻译被限流，稍后重试或切换其他服务",
            >= 500 => "免费翻译端点出错（" + code + "）",
            _ => "免费翻译端点返回 " + code,
        };

        bool includeSnippet = code is not (401 or 403 or 404 or 429);
        string snippet = includeSnippet ? TranslationClient.Snippet(body) : "";
        return snippet.Length > 0 ? reason + "：" + snippet : reason;
    }

    // ============ 长行切分 ============

    internal sealed class Piece
    {
        public string Text { get; init; } = "";
        public string Separator { get; init; } = "";
        public string Translated { get; set; } = "";
    }

    private sealed class LinePlan
    {
        public bool Fixed { get; set; }
        public string FixedText { get; set; } = "";
        public List<Piece> Pieces { get; } = new();
    }

    private readonly record struct PieceRef(int Line, int Piece);

    /// <summary>
    /// 把一行切成不超过 <paramref name="maxChars"/> 的片段：优先段落 / 句末标点 / 空白处切，
    /// 分隔符单独保留，拼回时原样接上；找不到边界才硬切（不拆代理对）。
    /// </summary>
    internal static List<Piece> SplitLine(string line, int maxChars)
    {
        var pieces = new List<Piece>();
        if (string.IsNullOrEmpty(line)) return pieces;
        if (maxChars <= 0) maxChars = 1800;

        int start = 0;
        while (start < line.Length)
        {
            if (line.Length - start <= maxChars)
            {
                pieces.Add(new Piece { Text = line[start..], Separator = "" });
                break;
            }

            int end = FindSplit(line, start, maxChars);
            int sepEnd = end;
            while (sepEnd < line.Length && char.IsWhiteSpace(line[sepEnd])) sepEnd++;
            pieces.Add(new Piece { Text = line[start..end], Separator = line[end..sepEnd] });
            start = sepEnd;
        }

        return pieces;
    }

    private static int FindSplit(string line, int start, int maxChars)
    {
        int limit = Math.Min(line.Length, start + maxChars);
        int minimum = start + Math.Max(1, maxChars / 2);
        for (int i = limit - 1; i >= minimum; i--)
        {
            char c = line[i];
            if (c == '\n' || c == '\r' || char.IsWhiteSpace(c)) return i;
            if (c is '。' or '！' or '？' or '；' or '，' or '!' or '?' or ';' or ',' or '、')
                return i + 1;
            if (c == '.' && (i + 1 >= line.Length || char.IsWhiteSpace(line[i + 1])))
                return i + 1;
        }

        int cut = limit;
        if (cut > start + 1 && cut < line.Length &&
            char.IsHighSurrogate(line[cut - 1]) && char.IsLowSurrogate(line[cut]))
        {
            cut--;
        }

        return Math.Max(start + 1, cut);
    }
}
