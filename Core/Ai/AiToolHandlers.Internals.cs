using System.Text.Json;
using LTools.Core.Actions;
using LTools.Core.Storage;
using LTools.Features;
using LTools.Native;

namespace LTools.Core.Ai;

/// <summary>
/// MCP 工具的实际实现。所有工具共用一个回执形状与审计入口，避免每个工具各写一份 try/catch。
/// </summary>
internal static partial class AiToolHandlers
{
    // ============ 内部 ============

    private static ActionProgram ParseProgram(JsonElement element)
    {
        try
        {
            if (element.ValueKind == JsonValueKind.String)
            {
                string text = element.GetString() ?? "";
                return JsonSerializer.Deserialize<ActionProgram>(text, DraftStore.Json)
                       ?? throw new AiToolException("invalid_program", "program 是空的");
            }

            if (element.ValueKind != JsonValueKind.Object)
                throw new AiToolException("invalid_program", "program 必须是 JSON 对象");

            return element.Deserialize<ActionProgram>(DraftStore.Json)
                   ?? throw new AiToolException("invalid_program", "program 解析结果为空");
        }
        catch (JsonException ex)
        {
            throw new AiToolException("invalid_program", "program 解析失败：" + ex.Message);
        }
    }

    /// <summary>校验回执（草稿 check 与子动作 check 共用同一形状）。</summary>
    private static Dictionary<string, object?> CheckPayload(ActionValidationResult result, bool ok,
        string? parseError) => new()
        {
            ["ok"] = ok,
            ["runnable"] = ok && parseError == null,
            ["checksUnavailable"] = new List<string>(),
            ["blocking"] = result.Errors,
            ["warning"] = result.Warnings,
            ["revision"] = result.Revision,
            ["errors"] = result.Errors,
            ["warnings"] = result.Warnings,
            ["issues"] = result.Issues.Select(issue =>
            {
                var (hint, docs) = IssueAdvice(issue);
                return new Dictionary<string, object?>
                {
                    ["path"] = issue.Path,
                    ["label"] = issue.Label,
                    ["unit"] = issue.Unit,
                    ["key"] = issue.Key,
                    ["message"] = issue.Message,
                    ["severity"] = issue.Severity.ToString(),
                    ["hint"] = hint,
                    ["docs"] = docs,
                };
            }).ToList(),
            ["parseError"] = parseError,
        };

    /// <summary>一条校验问题该读哪份文档 / 下一步怎么改。</summary>
    private static (string Hint, string[] Docs) IssueAdvice(ActionIssue issue)
    {
        string key = (issue.Key ?? "").ToLowerInvariant();
        string unit = (issue.Unit ?? "").ToLowerInvariant();
        if (key is "code") return ("脚本语法错误：按报错行修；脚本里的 ${} 不是模板，别改写成变量。",
            new[] { "skills/scripts" });
        if (key is "image" || key is "file" || key is "files")
            return ("素材不在草稿 files/：用 ltools_screenshot(draftId) 产模板，或把文件放进 files/。",
                new[] { "skills/desktop-inspect", "format" });
        if (unit.Length == 0 && key is "unit")
            return ("动作单元键不存在：用 units_list 查（先试别名），别发明键。", new[] { "units", "index" });
        if (key is "in" || key is "out" || key is "required" || key is "options" || key is "type")
            return ("参数 / 输出键与声明不符：units_get(key) 看 inputs / outputs / optionParams。",
                new[] { "format", "units" });
        if (key is "when" || key is "op" || key is "regex")
            return ("条件组形状不对：看 fields/conditions 的 ops / needsRight。", new[] { "fields/conditions" });
        if (key is "subaction" or "subactionId")
            return ("子动作不存在 / 调用成环：先 subactions_list / subactions_get 确认。", new[] { "format" });
        if (key is "variables" or "variable")
            return ("变量未声明：在 variables 里声明，或改成 out 自动创建。", new[] { "format" });
        if (key is "assets")
            return ("草稿 files/ 的类型 / 大小超限：换小文件或改用脚本处理。", new[] { "format" });
        return ("按 path 回到那一步改；check 只证明结构与语法，不证明运行正确。", new[] { "rules" });
    }

    private static string Serialize(object value) => JsonSerializer.Serialize(value, JsonOpt);

    /// <summary>自测用：按真实回执格式序列化（不写审计，也不进 MCP）。</summary>
    internal static string RenderReceipt(object value) => Serialize(value);

    // ============ 幂等 / 小工具 ============

    /// <summary>requestId → 上一次成功回执（进程内；重启后失效，与 staging_run 的 requestId 边界一致）。</summary>
    private static readonly Dictionary<string, string> IdempotentResults = new(StringComparer.Ordinal);
    private static readonly object IdempotentGate = new();
    private const int IdempotentCapacity = 500;

    /// <summary>同名 requestId 的成功回执直接复用，避免断线重试时重复建草稿 / 重复写。</summary>
    private static Dictionary<string, object?>? Recall(string tool, string? draftId, string? requestId)
    {
        string key = IdempotentKey(tool, draftId, requestId);
        if (key.Length == 0) return null;
        lock (IdempotentGate)
        {
            if (!IdempotentResults.TryGetValue(key, out string? json)) return null;
            Dictionary<string, JsonElement>? stored =
                JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json, JsonOpt);
            return stored?.ToDictionary(pair => pair.Key, pair => Plain(pair.Value),
                StringComparer.Ordinal);
        }
    }

    /// <summary>JSON 元素 → 普通 CLR 值（回放回执给进程内调用方也保持 string / number / list 形状）。</summary>
    private static object? Plain(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Number => element.TryGetInt64(out long number) ? number : element.GetDouble(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Null => null,
        JsonValueKind.Array => element.EnumerateArray().Select(Plain).ToList(),
        JsonValueKind.Object => element.EnumerateObject()
            .ToDictionary(pair => pair.Name, pair => Plain(pair.Value), StringComparer.Ordinal),
        _ => element.ToString(),
    };

    private static void Remember(string tool, string? draftId, string? requestId,
        Dictionary<string, object?> payload)
    {
        string key = IdempotentKey(tool, draftId, requestId);
        if (key.Length == 0) return;
        lock (IdempotentGate)
        {
            if (IdempotentResults.Count >= IdempotentCapacity) IdempotentResults.Clear();
            IdempotentResults[key] = Serialize(payload);
        }
    }

    private static string IdempotentKey(string tool, string? draftId, string? requestId)
    {
        string id = (requestId ?? "").Trim();
        if (id.Length == 0) return "";
        return string.IsNullOrWhiteSpace(draftId) ? tool + "|" + id : tool + "|" + draftId + "|" + id;
    }

    /// <summary>步骤文本写进草稿时用的变量声明：JSON 数组 / <c>{"variables":[…]}</c>。</summary>
    private static List<VariableDef> ParseVariables(JsonElement element)
    {
        JsonElement array = element;
        if (element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty("variables", out JsonElement nested))
            array = nested;
        if (array.ValueKind != JsonValueKind.Array)
            throw new AiToolException("invalid_inputs", "variables 必须是变量声明数组（或 {\"variables\":[…]}）");

        try
        {
            return JsonSerializer.Deserialize<List<VariableDef>>(array.GetRawText(), DraftStore.Json)
                   ?? new List<VariableDef>();
        }
        catch (JsonException ex)
        {
            throw new AiToolException("invalid_inputs", "variables 解析失败：" + ex.Message);
        }
    }
}
