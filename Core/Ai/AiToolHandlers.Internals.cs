using System.Text.Json;
using System.Text.Json.Nodes;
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
        string? parseError, JsonNode? program = null) => new()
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
                var row = new Dictionary<string, object?>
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
                if (IssueFix(issue, program) is { } fix) row["fix"] = fix;
                return row;
            }).ToList(),
            ["parseError"] = parseError,
        };

    /// <summary>一条校验问题该读哪份文档 / 下一步怎么改。</summary>
    private static (string Hint, string[] Docs) IssueAdvice(ActionIssue issue)
    {
        string key = (issue.Key ?? "").ToLowerInvariant();
        string unit = (issue.Unit ?? "").ToLowerInvariant();
        string message = issue.Message ?? "";
        if (message.Contains("与 Main 参数同名", StringComparison.Ordinal))
            return ("变量与参数同名：删掉这条变量；参数只在 Main 签名里声明。",
                new[] { "skills/script-action" });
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

    /// <summary>主循环回执的 pipeline：现在在哪一步、下一步做什么、哪些步骤可以跳。</summary>
    private static Dictionary<string, object?> Pipeline(string stage, string next, params string[] canSkip) => new()
    {
        ["stage"] = stage,
        ["next"] = next,
        ["canSkip"] = canSkip.ToList(),
    };

    /// <summary>
    /// 机械错误 → 可直接交给 <c>staging_patch</c> 的修法：RFC 6901 指针 + op + 候选值。
    /// 只在能定位到指针、且候选值真实存在时给；语义错误（需要人判断）不给 fix。
    /// </summary>
    private static Dictionary<string, object?>? IssueFix(ActionIssue issue, JsonNode? program)
    {
        if (program == null || string.IsNullOrEmpty(issue.Path)) return null;
        string pointer = issue.Path;
        string message = issue.Message ?? "";

        // 变量表里的条目：与 Main 参数同名的那条删掉即可（参数由签名重建）。
        if (pointer.StartsWith("/variables/", StringComparison.Ordinal))
            return Fix(pointer, "remove");

        // 未知单元：schema 落在 /…/unit，ActionValidator 落在步骤对象上。
        if (pointer.EndsWith("/unit", StringComparison.Ordinal) ||
            message.Contains("未知的动作单元", StringComparison.Ordinal) ||
            message.Contains("缺少动作单元键", StringComparison.Ordinal))
        {
            string unitPointer = pointer.EndsWith("/unit", StringComparison.Ordinal) ? pointer : pointer + "/unit";
            if (NodeAt(program, unitPointer) is JsonValue unitValue
                && unitValue.GetValueKind() == JsonValueKind.String)
            {
                List<string> options = UnitCandidates(unitValue.GetValue<string>());
                return options.Count == 0 ? null : Fix(unitPointer, "set", options);
            }

            return null;
        }

        // 枚举：schema 生成的合法值就在消息括号里。
        if (message.Contains("不在允许的选项里", StringComparison.Ordinal))
        {
            List<string> options = OptionsOf(message);
            if (options.Count > 0) return Fix(pointer, "set", options);
        }

        int at = pointer.LastIndexOf("/in/", StringComparison.Ordinal);
        if (at <= 0) return null;

        string stepPointer = pointer[..at];
        string unit = NodeAt(program, stepPointer + "/unit") is JsonValue uv
                      && uv.GetValueKind() == JsonValueKind.String
            ? uv.GetValue<string>()
            : issue.Unit;
        string key = issue.Key.Length > 0 ? issue.Key : pointer[(at + 4)..];
        if (string.IsNullOrWhiteSpace(unit) || !StepRegistry.Default.TryGet(unit, out IStepUnit stepUnit)) return null;

        if (message.Contains("没有参数", StringComparison.Ordinal))
        {
            List<string> options = Closest(stepUnit.Spec.Inputs.Select(input => input.Key), key);
            return options.Count > 0 ? Fix(pointer, "set", options) : Fix(pointer, "remove");
        }

        InputSpec? input = stepUnit.Spec.Inputs
            .FirstOrDefault(item => string.Equals(item.Key, key, StringComparison.OrdinalIgnoreCase));

        if (message.Contains("缺少必填参数", StringComparison.Ordinal) ||
            message.Contains("还是空的", StringComparison.Ordinal))
        {
            List<string> options = input?.Options?.Take(5).ToList() ?? new List<string>();
            return Fix(pointer, "add", options);
        }

        if (!message.Contains("类型不对", StringComparison.Ordinal)) return null;

        // 字面量类型不对：能从消息里的「应为 X」转换就直接给值，否则只给指针 + op。
        object? value = Coerce(NodeAt(program, pointer), ExpectedTypeOf(message));
        return value == null ? Fix(pointer, "set") : Fix(pointer, "set", new List<string>(), value);
    }

    private static Dictionary<string, object?> Fix(string pointer, string op, List<string>? options = null,
        object? value = null)
    {
        var fix = new Dictionary<string, object?> { ["pointer"] = pointer, ["op"] = op };
        if (value != null) fix["value"] = value;
        if (options is { Count: > 0 }) fix["options"] = options.Take(5).ToList();
        return fix;
    }

    private static JsonNode? NodeAt(JsonNode root, string pointer)
    {
        JsonNode? node = root;
        foreach (string raw in pointer.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            string token = raw.Replace("~1", "/").Replace("~0", "~");
            if (node is JsonObject obj)
            {
                if (!obj.TryGetPropertyValue(token, out node)) return null;
            }
            else if (node is JsonArray array && int.TryParse(token, out int at) && at >= 0 && at < array.Count)
            {
                node = array[at];
            }
            else
            {
                return null;
            }
        }

        return node;
    }

    /// <summary>同前缀单元键（或拼写很近的键），最多 5 个。</summary>
    private static List<string> UnitCandidates(string bad)
    {
        var keys = StepRegistry.Default.Units.Select(unit => unit.Spec.Key).ToList();
        int dot = bad.LastIndexOf('.');
        if (dot > 0)
        {
            string prefix = bad[..(dot + 1)];
            var same = keys.Where(key => key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
            if (same.Count > 0) return Closest(same, bad);
        }

        return new List<string>();
    }

    /// <summary>候选值只给拼写接近的真实键（编辑距离 ≤3，最多 5 个）。</summary>
    private static List<string> Closest(IEnumerable<string> keys, string bad)
    {
        string wanted = bad.ToLowerInvariant();
        return keys
            .Select(key => (Key: key, Distance: Distance(wanted, key.ToLowerInvariant())))
            .Where(item => item.Distance <= 3)
            .OrderBy(item => item.Distance)
            .ThenBy(item => item.Key, StringComparer.Ordinal)
            .Take(5)
            .Select(item => item.Key)
            .ToList();
    }

    private static int Distance(string left, string right)
    {
        var previous = new int[right.Length + 1];
        var current = new int[right.Length + 1];
        for (int j = 0; j <= right.Length; j++) previous[j] = j;
        for (int i = 1; i <= left.Length; i++)
        {
            current[0] = i;
            for (int j = 1; j <= right.Length; j++)
            {
                int cost = left[i - 1] == right[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
            }

            (previous, current) = (current, previous);
        }

        return previous[right.Length];
    }

    private static List<string> OptionsOf(string message)
    {
        int open = message.LastIndexOf('（');
        int close = message.LastIndexOf('）');
        if (open < 0 || close <= open) return new List<string>();
        return message[(open + 1)..close]
            .Split(" / ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Take(5)
            .ToList();
    }

    private static string FixedTypeOf(string message)
    {
        int at = message.IndexOf("应为 ", StringComparison.Ordinal);
        if (at < 0) return "";
        string rest = message[(at + 3)..];
        int slash = rest.IndexOf(' ');
        return slash < 0 ? rest.Trim() : rest[..slash].Trim();
    }

    private static string ExpectedTypeOf(string message)
    {
        string first = FixedTypeOf(message).Split('/')[0].Trim();
        return first;
    }

    private static object? Coerce(JsonNode? node, string type)
    {
        if (node is not JsonValue value || value.GetValueKind() != JsonValueKind.String) return null;
        string text = value.GetValue<string>();
        if (type is "integer" or "number")
            return double.TryParse(text, System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture, out double number)
                ? number
                : null;
        if (type == "boolean" && bool.TryParse(text, out bool flag)) return flag;
        return null;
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
