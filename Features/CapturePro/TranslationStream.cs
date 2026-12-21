using System;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LTools.Features.CapturePro;

/// <summary>
/// OpenAI 兼容端点 <c>stream=true</c> 的 SSE 增量解析（纯逻辑，可自测）：
/// 按 UTF-8 字节流解码（跨 chunk 的多字节字符不丢），按 SSE 事件行拼 <c>data:</c>，
/// 识别 <c>[DONE]</c>、<c>choices[0].delta.content</c>（字符串或分段数组）、旧式 <c>choices[0].text</c>、
/// 忽略 <c>reasoning_content</c> / 空 delta；遇到错误 chunk / 非法 JSON 记失败。
/// </summary>
internal sealed class TranslationSseParser
{
    private readonly Decoder _decoder = new UTF8Encoding(false).GetDecoder();
    private readonly char[] _chars = new char[8192];
    private readonly StringBuilder _line = new();
    private readonly StringBuilder _event = new();
    private bool _lineHasData;

    /// <summary>已累积的模型正文（未解析成行，调用方最后用 <c>TryParseLines</c> 对账）。</summary>
    public StringBuilder Content { get; } = new();

    /// <summary>流内错误 / 非法 chunk；<see cref="TranslationFailure.none"/> = 没出错。</summary>
    public TranslationFailure Failure { get; private set; } = TranslationFailure.none;

    public string Error { get; private set; } = "";

    /// <summary>收到 <c>data: [DONE]</c>。</summary>
    public bool Done { get; private set; }

    /// <summary>至少解析出一个有效 chunk（含空 delta）。</summary>
    public bool SawChunk { get; private set; }

    public void Feed(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length == 0) return;
        int count = _decoder.GetChars(bytes, _chars.AsSpan(), flush: false);
        ProcessChars(_chars.AsSpan(0, count));
    }

    /// <summary>测试 / 纯字符串入口（按 UTF-8 字符直接喂，不跨 chunk 切字节）。</summary>
    public void Feed(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        ProcessChars(text.AsSpan());
    }

    /// <summary>流结束：冲掉解码器尾巴、最后一行与未派发的事件。</summary>
    public void Finish()
    {
        int count = _decoder.GetChars(ReadOnlySpan<byte>.Empty, _chars.AsSpan(), flush: true);
        if (count > 0) ProcessChars(_chars.AsSpan(0, count));
        if (_line.Length > 0)
        {
            ProcessLine(_line.ToString());
            _line.Clear();
            _lineHasData = false;
        }

        DispatchEvent();
    }

    private void ProcessChars(ReadOnlySpan<char> chars)
    {
        foreach (char c in chars)
        {
            if (c == '\n')
            {
                ProcessLine(_line.ToString());
                _line.Clear();
                _lineHasData = false;
            }
            else if (c != '\r')
            {
                _line.Append(c);
                _lineHasData = true;
            }
        }
    }

    private void ProcessLine(string line)
    {
        if (Done || Failure != TranslationFailure.none) return;
        if (!_lineHasData && line.Length == 0)
        {
            DispatchEvent();
            return;
        }

        if (line.Length == 0)
        {
            DispatchEvent();
            return;
        }

        if (line[0] == ':') return; // SSE 注释 / 心跳

        int colon = line.IndexOf(':');
        string field = colon >= 0 ? line[..colon] : line;
        string value = colon >= 0 ? line[(colon + 1)..] : "";
        if (value.StartsWith(' ')) value = value[1..];

        if (field == "data")
        {
            if (_event.Length > 0) _event.Append('\n');
            _event.Append(value);
            // 有些网关一个事件后只发空行、有些干脆不发空行：单行 JSON 在行尾就能解析。
            // 这里不立即派发，等空行或 Finish；但如果下一个 data 来了且当前已经是完整 JSON 对象，
            // DispatchEvent 会在处理下一个 data 前由空行触发；为兼容省略空行的端点，下面直接尝试。
            if (LooksCompleteJson(_event)) DispatchEvent();
        }
    }

    private static bool LooksCompleteJson(StringBuilder eventData)
    {
        if (eventData.Length == 0) return false;
        char first = eventData[0];
        if (first != '{' && first != '[') return true; // [DONE] 等立即派发
        int depth = 0;
        bool inString = false;
        bool escape = false;
        foreach (char c in eventData.ToString())
        {
            if (inString)
            {
                if (escape) escape = false;
                else if (c == '\\') escape = true;
                else if (c == '"') inString = false;
                continue;
            }

            if (c == '"') inString = true;
            else if (c == '{' || c == '[') depth++;
            else if (c == '}' || c == ']')
            {
                depth--;
                if (depth <= 0) return true;
            }
        }

        return false;
    }

    private void DispatchEvent()
    {
        if (_event.Length == 0) return;
        string payload = _event.ToString().Trim();
        _event.Clear();
        if (payload.Length == 0 || Done || Failure != TranslationFailure.none) return;

        if (payload == "[DONE]")
        {
            Done = true;
            return;
        }

        JsonNode? node;
        try
        {
            node = JsonNode.Parse(payload);
        }
        catch (JsonException)
        {
            Failure = TranslationFailure.parse;
            Error = "流式响应不是合法的 JSON";
            return;
        }

        if (node is not JsonObject root)
        {
            Failure = TranslationFailure.parse;
            Error = "流式响应不是 JSON 对象";
            return;
        }

        if (root["error"] is { } errorNode)
        {
            Failure = TranslationFailure.http;
            Error = ErrorText(errorNode);
            return;
        }

        SawChunk = true;
        if (root["choices"] is not JsonArray { Count: > 0 } choices || choices[0] is not JsonObject choice)
            return;

        string? content = null;
        if (choice["delta"] is JsonObject delta)
        {
            content = ContentOf(delta["content"]);
            // reasoning_content / reasoning 是推理块，不属于译文，忽略。
        }
        else if (choice["message"] is JsonObject message)
        {
            content = ContentOf(message["content"]);
            if (Content.Length > 0) content = null; // 已经流过 delta，不再重复追加整段 message
        }
        else if (choice["text"] is JsonValue legacy && legacy.TryGetValue(out string? plain))
        {
            content = plain;
        }

        if (!string.IsNullOrEmpty(content)) Content.Append(content);
    }

    private static string ErrorText(JsonNode node)
    {
        if (node is JsonObject obj)
        {
            string message = TextOf(obj["message"]);
            if (message.Length > 0) return "翻译端点返回错误：" + message;
        }

        string text = node.ToJsonString();
        return text.Length > 0 ? "翻译端点返回错误：" + text : "翻译端点返回错误";
    }

    private static string TextOf(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue(out string? text) ? text ?? "" : "";

    private static string? ContentOf(JsonNode? node)
    {
        if (node is JsonValue value && value.TryGetValue(out string? text)) return text;
        if (node is not JsonArray parts) return null;
        var sb = new StringBuilder();
        foreach (JsonNode? part in parts)
        {
            if (part is JsonObject item && item["text"] is JsonValue partText &&
                partText.TryGetValue(out string? piece))
            {
                sb.Append(piece);
            }
        }

        return sb.ToString();
    }
}
