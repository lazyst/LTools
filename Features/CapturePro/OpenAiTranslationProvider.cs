using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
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
/// OpenAI 兼容的 <c>/chat/completions</c> 翻译客户端：请求体是「同长度 JSON 字符串数组」，
/// 优先 SSE 流式、解析失败 / 不支持流式时对同一单元回退非流式。
/// </summary>
internal sealed class OpenAiTranslationProvider : ITranslationProvider
{
    public static readonly OpenAiTranslationProvider Instance = new();

    public string Id => TranslationProviders.OpenAi;

    public Task<TranslationResult> TranslateAsync(TranslationConfig config, IReadOnlyList<string> lines,
        CancellationToken token, HttpMessageHandler? handler = null) =>
        SendNonStreamingAsync(config, lines, token, handler);

    public Task<TranslationResult> TranslateUnitStreamingAsync(TranslationConfig config, string text,
        CancellationToken token, Action<string>? onPartial = null, HttpMessageHandler? handler = null) =>
        SendStreamingWithFallbackAsync(config, new[] { text }, token, onPartial, handler);

    // ============ 端点 / 请求 ============

    /// <summary><c>/chat/completions</c> 的完整地址：端点写没写这一段都认。</summary>
    internal static string ChatUrl(string endpoint)
    {
        string value = (endpoint ?? "").Trim().TrimEnd('/');
        return value.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)
            ? value
            : value + "/chat/completions";
    }

    /// <summary>请求体：系统提示要求「同长度 JSON 字符串数组」，用户内容就是行数组本身。</summary>
    internal static string BuildBody(TranslationConfig config, IReadOnlyList<string> lines,
        bool stream = false)
    {
        var array = new JsonArray();
        foreach (string line in lines) array.Add(line ?? "");

        string target = TranslationLanguages.PromptOf(config.Target);
        string source = config.Source == TranslationLanguages.Auto
            ? "源语言请你按内容判断"
            : "源语言是 " + TranslationLanguages.PromptOf(config.Source);

        string system =
            "你是专业的翻译引擎。把用户给的 JSON 字符串数组里的每一项翻译成" + target + "；" + source +
            "。只输出一个 JSON 字符串数组：元素个数与输入相同、顺序不变、每项是一行译文；" +
            "不要解释、不要加任何前后缀、不要代码块。输入里的空字符串原样返回空字符串。";

        var messages = new JsonArray
        {
            new JsonObject { ["role"] = "system", ["content"] = system },
            new JsonObject { ["role"] = "user", ["content"] = array.ToJsonString(TranslationClient.JsonOptions) },
        };

        var root = new JsonObject
        {
            ["model"] = config.Model,
            ["temperature"] = 0,
            ["stream"] = stream,
            ["messages"] = messages,
        };

        return root.ToJsonString(TranslationClient.JsonOptions);
    }

    // ============ 响应解析 ============

    /// <summary>从 OpenAI 兼容响应里取出正文（<c>choices[0].message.content</c>，兼容分段与旧式 <c>text</c>）。</summary>
    internal static string? ExtractContent(string? responseBody)
    {
        if (string.IsNullOrWhiteSpace(responseBody)) return null;

        try
        {
            JsonNode? root = JsonNode.Parse(responseBody);
            if (root is not JsonObject obj) return null;
            if (obj["choices"] is not JsonArray { Count: > 0 } choices) return null;
            if (choices[0] is not JsonObject choice) return null;

            if (choice["message"] is JsonObject message)
            {
                JsonNode? content = message["content"];
                if (content is JsonValue value && value.TryGetValue(out string? text)) return text;
                if (content is JsonArray parts)
                {
                    var sb = new StringBuilder();
                    foreach (JsonNode? part in parts)
                    {
                        if (part is JsonObject item && item["text"] is JsonValue partText &&
                            partText.TryGetValue(out string? piece))
                        {
                            sb.Append(piece);
                        }
                    }

                    return sb.Length > 0 ? sb.ToString() : null;
                }
            }

            if (choice["text"] is JsonValue legacy && legacy.TryGetValue(out string? plain)) return plain;
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>去掉 ```json 围栏（模型经常忍不住加）。</summary>
    internal static string StripFence(string content)
    {
        string text = (content ?? "").Trim();
        if (!text.StartsWith("```", StringComparison.Ordinal)) return text;

        int firstLine = text.IndexOf('\n');
        if (firstLine < 0) return text.TrimStart('`').Trim();
        text = text[(firstLine + 1)..];
        int closing = text.LastIndexOf("```", StringComparison.Ordinal);
        if (closing >= 0) text = text[..closing];
        return text.Trim();
    }

    /// <summary>
    /// 把模型返回的正文解成 <paramref name="count"/> 行。先按 JSON 数组，再按行切（去掉「1. 」这类序号）；
    /// 行数对不上就是失败——宁可让人看见「行数不是 N」，也不把译文错位塞进别的行框。
    /// </summary>
    internal static bool TryParseLines(string? content, int count, out IReadOnlyList<string> lines,
        out string error)
    {
        lines = Array.Empty<string>();
        error = "";
        if (count <= 0)
        {
            error = "没有要翻译的内容";
            return false;
        }

        string text = StripFence(content ?? "");
        if (text.Length == 0)
        {
            error = "模型返回了空内容";
            return false;
        }

        if (TryParseArray(text, count, out lines, out error)) return true;
        if (error.Length > 0) return false;

        // 只有一行：整段就是译文（模型有时直接回纯文本）
        if (count == 1)
        {
            lines = new[] { text.Replace("\r", "").Replace("\n", " ") };
            return true;
        }

        // 按行切，去掉行首的编号 / 列表记号
        var parts = new List<string>();
        foreach (string raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            string line = StripNumbering(raw);
            if (line.Length == 0 && parts.Count == 0) continue;
            parts.Add(line);
        }

        while (parts.Count > count && parts[^1].Length == 0) parts.RemoveAt(parts.Count - 1);

        if (parts.Count == count)
        {
            lines = parts;
            return true;
        }

        error = string.Format(CultureInfo.CurrentCulture,
            "模型返回的译文是 {0} 行，与输入的 {1} 行对不上", parts.Count, count);
        return false;
    }

    private static bool TryParseArray(string text, int count, out IReadOnlyList<string> lines,
        out string error)
    {
        lines = Array.Empty<string>();
        error = "";
        if (text[0] != '[') return false;

        JsonNode? node;
        try
        {
            node = JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            error = "模型返回的不是合法的 JSON 数组";
            return false;
        }

        if (node is not JsonArray array)
        {
            error = "模型返回的不是 JSON 数组";
            return false;
        }

        var result = new List<string>(array.Count);
        foreach (JsonNode? item in array)
        {
            if (item is JsonValue value && value.TryGetValue(out string? line))
                result.Add(line.Replace("\r", "").Replace("\n", " "));
            else result.Add(item?.ToJsonString() ?? "");
        }

        if (result.Count != count)
        {
            error = string.Format(CultureInfo.CurrentCulture,
                "模型返回的译文是 {0} 项，与输入的 {1} 行对不上", result.Count, count);
            return false;
        }

        lines = result;
        return true;
    }

    /// <summary>行首的「1. 」「2、」「- 」这类序号去掉（按行切时的兜底）。</summary>
    internal static string StripNumbering(string line)
    {
        string text = (line ?? "").Trim();
        int index = 0;
        while (index < text.Length && (char.IsDigit(text[index]))) index++;
        if (index > 0 && index < text.Length && (text[index] is '.' or '、' or ')' or '．'))
        {
            int start = index + 1;
            while (start < text.Length && text[start] == ' ') start++;
            return text[start..].Trim();
        }

        if (text.Length > 1 && (text[0] is '-' or '*' or '•') && text[1] == ' ')
            return text[2..].Trim();

        return text;
    }

    // ============ 网络 ============

    private static async Task<TranslationResult> SendNonStreamingAsync(TranslationConfig config,
        IReadOnlyList<string> lines, CancellationToken token, HttpMessageHandler? handler)
    {
        string body = BuildBody(config, lines, stream: false);

        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(config.TimeoutMs));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, timeout.Token);

        try
        {
            using var message = BuildRequest(config, body);
            using HttpResponseMessage response =
                await TranslationClient.SendAsync(message, HttpCompletionOption.ResponseContentRead, linked.Token, handler)
                    .ConfigureAwait(false);

            string responseBody = await response.Content.ReadAsStringAsync(linked.Token)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
                return TranslationClient.HttpFailure(response, responseBody);

            string? content = ExtractContent(responseBody);
            if (content == null)
                return TranslationResult.Fail("翻译端点返回的内容里没有 choices[0].message.content",
                    TranslationFailure.parse);

            return TryParseLines(content, lines.Count, out IReadOnlyList<string> translated,
                out string parseError)
                ? TranslationResult.Success(translated)
                : TranslationResult.Fail(parseError, TranslationFailure.parse);
        }
        catch (OperationCanceledException)
        {
            return token.IsCancellationRequested
                ? TranslationResult.Fail("已取消翻译", TranslationFailure.cancelled)
                : TranslationResult.Fail(
                    string.Format(CultureInfo.CurrentCulture, "翻译超时（{0} 秒）",
                        Math.Max(1, config.TimeoutMs / 1000)), TranslationFailure.timeout);
        }
        catch (HttpRequestException ex)
        {
            return TranslationResult.Fail("连不上翻译端点：" + ex.Message, TranslationFailure.http);
        }
        catch (Exception ex)
        {
            return TranslationResult.Fail("翻译失败：" + ex.Message, TranslationFailure.unknown);
        }
    }

    private static async Task<TranslationResult> SendStreamingWithFallbackAsync(TranslationConfig config,
        IReadOnlyList<string> lines, CancellationToken token, Action<string>? onPartial,
        HttpMessageHandler? handler)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(config.TimeoutMs));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, timeout.Token);

        try
        {
            using var message = BuildRequest(config, BuildBody(config, lines, stream: true));
            using HttpResponseMessage response =
                await TranslationClient.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, linked.Token, handler)
                    .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                string errorBody = await response.Content.ReadAsStringAsync(linked.Token).ConfigureAwait(false);
                // 端点明确不支持流式参数（400/404/405/415/422）→ 同一单元回退非流式。
                if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound or
                    HttpStatusCode.MethodNotAllowed or HttpStatusCode.UnsupportedMediaType or
                    HttpStatusCode.UnprocessableEntity)
                {
                    return await SendNonStreamingAsync(config, lines, token, handler).ConfigureAwait(false);
                }

                return TranslationClient.HttpFailure(response, errorBody);
            }

            string mediaType = response.Content.Headers.ContentType?.MediaType ?? "";
            if (!mediaType.Contains("text/event-stream", StringComparison.OrdinalIgnoreCase))
            {
                string responseBody = await response.Content.ReadAsStringAsync(linked.Token).ConfigureAwait(false);
                string? content = ExtractContent(responseBody);
                if (content != null && TryParseLines(content, lines.Count, out IReadOnlyList<string> direct, out _))
                    return TranslationResult.Success(direct);

                // 有些网关不发 Content-Type 但正文是 SSE：按 SSE 再试一次；仍不行才回退非流式请求。
                string trimmed = responseBody.TrimStart();
                if (trimmed.StartsWith("data:", StringComparison.Ordinal))
                {
                    var bodyParser = new TranslationSseParser();
                    bodyParser.Feed(responseBody);
                    bodyParser.Finish();
                    if (bodyParser.Failure == TranslationFailure.none &&
                        TryParseLines(bodyParser.Content.ToString(), lines.Count,
                            out IReadOnlyList<string> sseLines, out _))
                    {
                        return TranslationResult.Success(sseLines);
                    }
                }

                return await SendNonStreamingAsync(config, lines, token, handler).ConfigureAwait(false);
            }

            var parser = new TranslationSseParser();
            string lastPartial = "";
            try
            {
                using Stream stream = await response.Content.ReadAsStreamAsync(linked.Token).ConfigureAwait(false);
                byte[] buffer = new byte[4096];
                while (!parser.Done && parser.Failure == TranslationFailure.none)
                {
                    int read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), linked.Token)
                        .ConfigureAwait(false);
                    if (read <= 0) break;
                    parser.Feed(buffer.AsSpan(0, read));
                    if (parser.Failure != TranslationFailure.none) break;
                    if (parser.Content.Length == 0) continue;
                    string partial = ExtractPartialSingle(parser.Content.ToString());
                    if (partial.Length == 0 || string.Equals(partial, lastPartial, StringComparison.Ordinal))
                        continue;
                    lastPartial = partial;
                    NotifyPartial(onPartial, partial);
                }
            }
            catch (IOException)
            {
                // 流中途断了：同一单元回退非流式请求（不是整页重发）。
                return await SendNonStreamingAsync(config, lines, token, handler).ConfigureAwait(false);
            }

            parser.Finish();
            if (parser.Failure != TranslationFailure.none)
            {
                if (parser.Failure is TranslationFailure.cancelled or TranslationFailure.timeout)
                    return TranslationResult.Fail(parser.Error, parser.Failure);
                if (parser.Failure == TranslationFailure.http)
                    return TranslationResult.Fail(parser.Error, TranslationFailure.http, 0);
                return await SendNonStreamingAsync(config, lines, token, handler).ConfigureAwait(false);
            }

            string streamed = parser.Content.ToString();
            if (streamed.Length == 0 ||
                !TryParseLines(streamed, lines.Count, out IReadOnlyList<string> translated, out _))
            {
                return await SendNonStreamingAsync(config, lines, token, handler).ConfigureAwait(false);
            }

            return TranslationResult.Success(translated);
        }
        catch (OperationCanceledException)
        {
            return token.IsCancellationRequested
                ? TranslationResult.Fail("已取消翻译", TranslationFailure.cancelled)
                : TranslationResult.Fail(
                    string.Format(CultureInfo.CurrentCulture, "翻译超时（{0} 秒）",
                        Math.Max(1, config.TimeoutMs / 1000)), TranslationFailure.timeout);
        }
        catch (HttpRequestException ex)
        {
            return TranslationResult.Fail("连不上翻译端点：" + ex.Message, TranslationFailure.http);
        }
        catch (Exception ex)
        {
            return TranslationResult.Fail("翻译失败：" + ex.Message, TranslationFailure.unknown);
        }
    }

    private static void NotifyPartial(Action<string>? onPartial, string text)
    {
        if (onPartial == null) return;
        try
        {
            onPartial(text);
        }
        catch (Exception)
        {
            // 界面回调失败不能把网络流带崩；最终结果仍按完整正文交付。
        }
    }

    private static HttpRequestMessage BuildRequest(TranslationConfig config, string body)
    {
        var message = new HttpRequestMessage(HttpMethod.Post, ChatUrl(config.Endpoint))
        {
            Content = new StringContent(body, new UTF8Encoding(false), "application/json"),
        };
        if (config.ApiKey.Length > 0)
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.ApiKey);
        return message;
    }

    /// <summary>
    /// 从流式增量正文里取单行译文的可见部分（用于边流边显示）：<c>["译...</c> 解出第一个 JSON 字符串，
    /// 纯文本则原样返回；还没有可显示内容返回空串。
    /// </summary>
    internal static string ExtractPartialSingle(string? raw)
    {
        string text = (raw ?? "").TrimStart();
        if (text.StartsWith("```", StringComparison.Ordinal))
        {
            int newline = text.IndexOf('\n');
            if (newline < 0) return "";
            text = text[(newline + 1)..].TrimStart();
        }

        if (text.Length == 0) return "";
        if (text[0] == '[')
        {
            int index = 1;
            while (index < text.Length && char.IsWhiteSpace(text[index])) index++;
            if (index >= text.Length || text[index] != '"') return "";
            return ReadJsonStringPrefix(text, index);
        }

        if (text[0] == '{') return "";
        string plain = text.Replace("```", "").Trim();
        return plain.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');
    }

    private static string ReadJsonStringPrefix(string text, int quoteIndex)
    {
        var sb = new StringBuilder();
        int i = quoteIndex + 1;
        while (i < text.Length)
        {
            char c = text[i++];
            if (c == '"') break;
            if (c != '\\')
            {
                sb.Append(c);
                continue;
            }

            if (i >= text.Length) break;
            char escape = text[i++];
            switch (escape)
            {
                case '"': sb.Append('"'); break;
                case '\\': sb.Append('\\'); break;
                case '/': sb.Append('/'); break;
                case 'b': sb.Append('\b'); break;
                case 'f': sb.Append('\f'); break;
                case 'n': sb.Append(' '); break;
                case 'r': break;
                case 't': sb.Append('\t'); break;
                case 'u':
                    if (i + 4 > text.Length) return NormalizePartial(sb);
                    string hex = text.Substring(i, 4);
                    if (!int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code))
                        return NormalizePartial(sb);
                    sb.Append((char)code);
                    i += 4;
                    break;
                default:
                    sb.Append(escape);
                    break;
            }
        }

        return NormalizePartial(sb);
    }

    private static string NormalizePartial(StringBuilder sb) =>
        sb.ToString().Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');
}
