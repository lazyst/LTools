using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using LTools.Config;
using LTools.Features;

namespace LTools.Core.Ai;

/// <summary>一条已解析的配置补丁。</summary>
internal sealed record ConfigPatchOp(string Op, string Path, JsonNode? Value, bool HasValue, string? From);

/// <summary>引擎在克隆视图上应用补丁的结果：回执用的 applied / assigned。</summary>
internal sealed class PatchDocumentResult
{
    public List<Dictionary<string, object?>> Applied { get; } = new();
    public List<Dictionary<string, object?>> Assigned { get; } = new();
}

/// <summary>
/// MCP 配置读写（<c>settings / ui / hotkeys / panel / floating / macros / triggers / ai</c>）的通用补丁引擎。
/// </summary>
/// <remarks>
/// <para>
/// 视图统一是 camelCase 的规范化 JSON；写盘仍经各域 Store（<c>ConfigIO</c> 锁内严格读 → 改 →
/// 校验 → 归一 → 写 → 运行期刷新 → 回读校验），失败不落盘。
/// </para>
/// <para>
/// 路径是 JSON Pointer 的受控扩展：对象成员按名（大小写不敏感匹配实际属性），数组段支持整数下标、
/// <c>-</c>（仅追加）与 <c>@id</c>（对象按 <c>id</c> 匹配、字符串数组按值匹配）。
/// </para>
/// </remarks>
internal static partial class ConfigPatch
{
    internal const int MaxOps = 100;

    private static readonly JsonSerializerOptions ViewJson = BuildViewJson();
    private static readonly JsonSerializerOptions CompactJson = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static JsonSerializerOptions BuildViewJson()
    {
        var options = new JsonSerializerOptions
        {
            WriteIndented = false,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            Converters = { new JsonStringEnumConverter() },
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        };
        options.TypeInfoResolver = new DefaultJsonTypeInfoResolver
        {
            Modifiers = { static info => DropReadOnlyProperties(info) },
        };
        return options;
    }

    /// <summary>视图不输出计算属性（只有 getter 的属性不是可写配置字段）。</summary>
    private static void DropReadOnlyProperties(JsonTypeInfo info)
    {
        if (info.Kind != JsonTypeInfoKind.Object) return;
        for (int i = info.Properties.Count - 1; i >= 0; i--)
        {
            if (info.Properties[i].Set == null) info.Properties.RemoveAt(i);
        }
    }

    // ============ 对外入口 ============

    internal static Dictionary<string, object?> Get(string domain, string? path)
    {
        domain = NormalizeDomain(domain);
        string anchor = ConfigStore.Anchor;
        JsonNode root = LoadViewStrict(domain, anchor);
        JsonNode value = root;
        if (!string.IsNullOrEmpty(path))
        {
            try
            {
                value = ResolveValue(root, path);
            }
            catch (AiToolException ex) when (ex.Code == "not_found")
            {
                throw new AiToolException("not_found", ex.Message, path: path);
            }
        }

        return new Dictionary<string, object?>
        {
            ["domain"] = domain,
            ["revision"] = Revision(root),
            ["value"] = value,
        };
    }

    internal static Dictionary<string, object?> Patch(string domain, JsonElement opsElement, string? expectedRevision)
    {
        domain = NormalizeDomain(domain);
        List<ConfigPatchOp> ops = ParseOps(opsElement);
        string expected = string.IsNullOrWhiteSpace(expectedRevision) ? "" : expectedRevision.Trim().ToLowerInvariant();
        return domain switch
        {
            "triggers" => PatchTriggers(domain, ConfigStore.Anchor, ops, expected),
            "hotkeys" => PatchHotkeys(domain, ConfigStore.Anchor, ops, expected),
            "settings" => PatchSettings(domain, ConfigStore.Anchor, ops, expected),
            "ui" => PatchUi(domain, ConfigStore.Anchor, ops, expected),
            "panel" => PatchPanel(domain, ConfigStore.Anchor, ops, expected),
            "floating" => PatchFloating(domain, ConfigStore.Anchor, ops, expected),
            "macros" => PatchMacros(domain, ConfigStore.Anchor, ops, expected),
            "ai" => PatchAi(domain, ops, expected),
            _ => throw new AiToolException("invalid_inputs", $"不支持的配置域：{domain}"),
        };
    }

    internal static readonly string[] Domains =
    {
        "settings", "ui", "hotkeys", "panel", "floating", "macros", "triggers", "ai",
    };

    private static string NormalizeDomain(string domain)
    {
        string key = (domain ?? "").Trim().ToLowerInvariant();
        return key switch
        {
            "settings" or "ui" or "hotkeys" or "panel" or "floating" or "macros" or "triggers" or "ai" => key,
            _ => throw new AiToolException("invalid_inputs",
                $"domain 只能是 {string.Join(" / ", Domains)}：{domain}"),
        };
    }

    // ============ 视图 / revision ============

    internal static JsonNode View(object model) =>
        JsonNode.Parse(JsonSerializer.Serialize(model, ViewJson))
        ?? throw new InvalidOperationException("配置视图序列化为空");

    internal static string ViewText(object model) => JsonSerializer.Serialize(model, ViewJson);

    internal static T Deserialize<T>(JsonNode view) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(view.ToJsonString(CompactJson), ViewJson)
                   ?? throw new JsonException("解析结果为空");
        }
        catch (JsonException ex)
        {
            string pointer = PointerFromJsonPath(ex.Path);
            throw InvalidConfig("配置结构无效：" + ex.Message,
                new[] { new ConfigIssue(pointer, "invalid_value", ex.Message) });
        }
    }

    internal static string Revision(JsonNode view)
    {
        JsonNode canonical = Canonicalize(view) ?? throw new InvalidOperationException("配置视图为空");
        string json = canonical.ToJsonString(CompactJson);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
    }

    private static JsonNode? Canonicalize(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            var result = new JsonObject();
            foreach ((string key, JsonNode? value) in obj
                         .OrderBy(pair => pair.Key, StringComparer.Ordinal))
                result[key] = Canonicalize(value);
            return result;
        }
        if (node is JsonArray array)
        {
            var result = new JsonArray();
            foreach (JsonNode? item in array) result.Add(Canonicalize(item));
            return result;
        }
        return node?.DeepClone();
    }

    private static JsonNode LoadViewStrict(string domain, string anchor)
    {
        try
        {
            return domain switch
            {
                "triggers" => View(LoadTriggersStrict(anchor)),
                "hotkeys" => View(LoadHotkeysStrict(anchor)),
                "settings" => SettingsView(ConfigBundle.ReadSettingsStrict(anchor)),
                "ui" => View(ConfigBundle.ReadUiStrict(anchor)),
                "panel" => View(ConfigBundle.ReadPanelStrict(anchor)),
                "floating" => View(EnsureFloating(ConfigBundle.ReadFloatingStrict(anchor))),
                "macros" => View(EnsureMacros(ConfigBundle.ReadMacrosStrict(anchor))),
                "ai" => AiView(AiSettings.LoadStrict()),
                _ => throw new AiToolException("invalid_inputs", $"不支持的配置域：{domain}"),
            };
        }
        catch (InvalidOperationException ex) when (IsConfigParseError(ex))
        {
            throw new AiToolException("config_invalid", "配置文件无法解析，本次未读写（原文件保留）：" + ex.Message);
        }
    }

    private static TriggersFile LoadTriggersStrict(string anchor)
    {
        TriggersFile file = ConfigBundle.ReadTriggersStrict(anchor);
        file.Normalize();
        return file;
    }

    private static HotkeyFile LoadHotkeysStrict(string anchor)
    {
        HotkeyFile file = ConfigBundle.ReadHotkeysStrict(anchor);
        file.Normalize();
        return file;
    }

    private static bool IsConfigParseError(Exception ex) =>
        ex is InvalidOperationException
        && (ex.Message.Contains("配置文件无法解析", StringComparison.Ordinal)
            || ex.Message.Contains("示例配置无法解析", StringComparison.Ordinal));

    // ============ 路径 ============

    internal static List<string> ParsePointer(string path)
    {
        if (string.IsNullOrEmpty(path) || path[0] != '/')
            throw new AiToolException("invalid_inputs", "配置路径必须以 / 开头（JSON Pointer）。");
        string[] raw = path[1..].Split('/');
        var tokens = new List<string>(raw.Length);
        foreach (string part in raw)
        {
            var sb = new StringBuilder(part.Length);
            for (int i = 0; i < part.Length; i++)
            {
                char ch = part[i];
                if (ch != '~')
                {
                    sb.Append(ch);
                    continue;
                }
                if (i + 1 >= part.Length)
                    throw new AiToolException("invalid_inputs", $"配置路径转义不完整：{path}");
                char next = part[++i];
                if (next == '0') sb.Append('~');
                else if (next == '1') sb.Append('/');
                else throw new AiToolException("invalid_inputs", $"配置路径转义只能是 ~0 / ~1：{path}");
            }
            tokens.Add(sb.ToString());
        }
        return tokens;
    }

    internal static string EscapePointer(string token) =>
        token.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);

    private static JsonNode ResolveValue(JsonNode root, string path)
    {
        List<string> tokens = ParsePointer(path);
        JsonNode? current = root;
        foreach (string token in tokens)
        {
            if (current is JsonObject obj)
            {
                string? key = FindPropertyName(obj, token);
                if (key == null || obj[key] is not { } next)
                    throw NotFound(path);
                current = next;
            }
            else if (current is JsonArray array)
            {
                int index = ResolveIndex(array, token, path, forAdd: false);
                if (array[index] is not { } next) throw NotFound(path);
                current = next;
            }
            else
            {
                throw NotFound(path);
            }
        }
        return current;
    }

    private static JsonNode NavigateParent(JsonNode root, IReadOnlyList<string> tokens, string opPath)
    {
        JsonNode? current = root;
        for (int i = 0; i < tokens.Count - 1; i++)
        {
            string token = tokens[i];
            if (current is JsonObject obj)
            {
                string? key = FindPropertyName(obj, token);
                if (key == null || obj[key] is not { } next) throw NotFound(opPath);
                current = next;
            }
            else if (current is JsonArray array)
            {
                int index = ResolveIndex(array, token, opPath, forAdd: false);
                if (array[index] is not { } next) throw NotFound(opPath);
                current = next;
            }
            else
            {
                throw NotFound(opPath);
            }
        }

        if (current is JsonObject or JsonArray) return current;
        throw NotFound(opPath);
    }

    private static string? FindPropertyName(JsonObject obj, string token)
    {
        if (obj.ContainsKey(token)) return token;
        string? found = null;
        foreach ((string key, JsonNode? _) in obj)
        {
            if (!string.Equals(key, token, StringComparison.OrdinalIgnoreCase)) continue;
            if (found != null) return null;
            found = key;
        }
        return found;
    }

    private static int ResolveIndex(JsonArray array, string token, string path, bool forAdd)
    {
        if (token == "-")
        {
            if (forAdd) return array.Count;
            throw NotFound(path);
        }
        if (token.StartsWith('@'))
        {
            string id = token[1..];
            if (id.Length == 0) throw new AiToolException("invalid_inputs", $"@id 不能为空：{path}");
            var hits = new List<int>();
            for (int i = 0; i < array.Count; i++)
            {
                if (array[i] is JsonObject obj)
                {
                    if (string.Equals(GetId(obj), id, StringComparison.Ordinal)) hits.Add(i);
                }
                else if (array[i] is JsonValue value && value.TryGetValue(out string? text)
                         && string.Equals(text, id, StringComparison.Ordinal))
                {
                    hits.Add(i);
                }
            }
            if (hits.Count == 0) throw NotFound(path);
            if (hits.Count > 1)
                throw InvalidConfig("路径 @id 命中了多条记录",
                    new[] { new ConfigIssue(path, "ambiguous_id", $"@id「{id}」在数组中不唯一。") });
            return hits[0];
        }
        if (!int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out int index) || index < 0)
            throw NotFound(path);
        if (forAdd ? index > array.Count : index >= array.Count) throw NotFound(path);
        return index;
    }

    private static AiToolException NotFound(string path) =>
        new("not_found", $"配置路径不存在：{path}", path: path);

    // ============ ops ============

    internal static List<ConfigPatchOp> ParseOps(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Array)
            throw new AiToolException("invalid_inputs", "ops 必须是数组（1–100 项）。");
        int count = element.GetArrayLength();
        if (count < 1 || count > MaxOps)
            throw new AiToolException("invalid_inputs", $"ops 必须有 1–{MaxOps} 项（实际 {count}）。");

        var result = new List<ConfigPatchOp>(count);
        foreach (JsonElement item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                throw new AiToolException("invalid_inputs", "ops 的每一项必须是对象。");
            string op = GetRequiredString(item, "op", "ops[].op").Trim().ToLowerInvariant();
            if (op is not ("add" or "replace" or "remove" or "move"))
                throw new AiToolException("invalid_inputs", $"不支持的 op：{op}（可用 add / replace / remove / move）。");
            string path = GetRequiredString(item, "path", "ops[].path");
            _ = ParsePointer(path);

            bool hasValue = item.TryGetProperty("value", out JsonElement value);
            JsonNode? node = hasValue ? JsonNode.Parse(value.GetRawText()) : null;
            string? from = null;
            if (op == "move")
            {
                from = GetRequiredString(item, "from", "ops[].from");
                _ = ParsePointer(from);
            }
            else if (op is "add" or "replace" && !hasValue)
            {
                throw new AiToolException("invalid_inputs", $"{op} 必须带 value（可为 null）。");
            }
            result.Add(new ConfigPatchOp(op, path, node, hasValue, from));
        }

        return result;
    }

    private static string GetRequiredString(JsonElement obj, string name, string label)
    {
        if (!obj.TryGetProperty(name, out JsonElement value) || value.ValueKind != JsonValueKind.String)
            throw new AiToolException("invalid_inputs", $"{label} 必须是非空字符串。");
        string text = value.GetString() ?? "";
        if (text.Length == 0)
            throw new AiToolException("invalid_inputs", $"{label} 不能为空。");
        return text;
    }

    /// <summary>在克隆视图上顺序应用全部 ops，并补齐 / 校验对象 id。返回 applied / assigned。</summary>
    internal static PatchDocumentResult ApplyDocument(JsonNode root, IReadOnlyList<ConfigPatchOp> ops,
        Func<string, string> newId)
    {
        var result = new PatchDocumentResult();
        HashSet<string> oldIds = CollectIds(root);
        var generated = new HashSet<string>(StringComparer.Ordinal);
        var added = new HashSet<JsonObject>();

        string Fresh(string kind)
        {
            for (int attempt = 0; attempt < 100; attempt++)
            {
                string id = newId(kind);
                if (string.IsNullOrWhiteSpace(id))
                    throw new InvalidOperationException("Id 生成器返回空值");
                if (oldIds.Contains(id) || !generated.Add(id)) continue;
                return id;
            }
            throw new InvalidOperationException("无法生成不重复的对象 id");
        }

        foreach (ConfigPatchOp op in ops)
        {
            List<string> tokens = ParsePointer(op.Path);
            int beforeAssigned = result.Assigned.Count;
            switch (op.Op)
            {
                case "add":
                    ApplyAdd(root, tokens, op, added, result);
                    break;
                case "replace":
                    ApplyReplace(root, tokens, op);
                    break;
                case "remove":
                    ApplyRemove(root, tokens, op);
                    break;
                case "move":
                    ApplyMove(root, op);
                    break;
            }

            var row = new Dictionary<string, object?> { ["op"] = op.Op, ["path"] = op.Path };
            if (op.Op == "move") row["from"] = op.From;
            if (result.Assigned.Count > beforeAssigned)
            {
                row["kind"] = result.Assigned[beforeAssigned]["kind"];
                row["id"] = result.Assigned[beforeAssigned]["id"];
            }
            result.Applied.Add(row);
        }

        FinalizeIds(root, oldIds, generated, added, Fresh, result);
        return result;
    }

    private static void ApplyAdd(JsonNode root, List<string> tokens, ConfigPatchOp op,
        HashSet<JsonObject> added, PatchDocumentResult result)
    {
        JsonNode parent = NavigateParent(root, tokens, op.Path);
        string token = tokens[^1];
        JsonNode? value = op.Value?.DeepClone();
        if (parent is JsonObject obj)
        {
            string key = FindPropertyName(obj, token) ?? token;
            obj[key] = value;
            if (IdKind(key) != null) MarkAllObjects(value, added);
            return;
        }

        var array = (JsonArray)parent;
        int index = ResolveIndex(array, token, op.Path, forAdd: true);
        if (tokens.Count >= 2 && IdKind(tokens[^2]) != null) MarkAllObjects(value, added);
        array.Insert(index, value);
    }

    private static void ApplyReplace(JsonNode root, List<string> tokens, ConfigPatchOp op)
    {
        JsonNode parent = NavigateParent(root, tokens, op.Path);
        string token = tokens[^1];
        JsonNode? value = op.Value?.DeepClone();
        if (parent is JsonObject obj)
        {
            string? key = FindPropertyName(obj, token);
            if (key == null) throw NotFound(op.Path);
            JsonNode? old = obj[key];
            obj[key] = PreserveId(old, value, op.Path);
            return;
        }

        var array = (JsonArray)parent;
        int index = ResolveIndex(array, token, op.Path, forAdd: false);
        JsonNode? oldItem = array[index];
        array[index] = PreserveId(oldItem, value, op.Path);
    }

    private static JsonNode? PreserveId(JsonNode? old, JsonNode? value, string path)
    {
        if (old is not JsonObject oldObj || value is not JsonObject newObj) return value;
        string oldId = GetId(oldObj) ?? "";
        if (oldId.Length == 0) return value;

        JsonPropertyLookup lookup = FindIdProperty(newObj);
        if (lookup.NonString)
            throw InvalidConfig("对象 id 必须是字符串",
                new[] { new ConfigIssue(path + "/id", "client_id", "对象 id 必须是字符串。") });
        if (lookup.Value is { Length: > 0 } given
            && !string.Equals(given, oldId, StringComparison.Ordinal))
        {
            throw InvalidConfig("不能改已有对象的 id",
                new[] { new ConfigIssue(path + "/id", "id_changed", $"已有对象的 id 是「{oldId}」，不能替换成「{given}」。") });
        }

        RemoveIdProperties(newObj);
        newObj["id"] = oldId;
        return newObj;
    }

    private static void ApplyRemove(JsonNode root, List<string> tokens, ConfigPatchOp op)
    {
        JsonNode parent = NavigateParent(root, tokens, op.Path);
        string token = tokens[^1];
        if (parent is JsonObject obj)
        {
            string? key = FindPropertyName(obj, token);
            if (key == null) throw NotFound(op.Path);
            obj.Remove(key);
            return;
        }

        var array = (JsonArray)parent;
        int index = ResolveIndex(array, token, op.Path, forAdd: false);
        array.RemoveAt(index);
    }

    private static void ApplyMove(JsonNode root, ConfigPatchOp op)
    {
        if (string.IsNullOrEmpty(op.From)) throw new AiToolException("invalid_inputs", "move 必须带 from。");
        if (string.Equals(op.From, op.Path, StringComparison.Ordinal)) return;

        List<string> fromTokens = ParsePointer(op.From);
        List<string> toTokens = ParsePointer(op.Path);
        JsonNode fromParent = NavigateParent(root, fromTokens, op.From);
        string fromKey = fromTokens[^1];
        JsonNode? moved;
        if (fromParent is JsonObject fromObj)
        {
            string? actual = FindPropertyName(fromObj, fromKey);
            if (actual == null) throw NotFound(op.From);
            moved = fromObj[actual];
            fromObj.Remove(actual);
        }
        else
        {
            var fromArray = (JsonArray)fromParent;
            int index = ResolveIndex(fromArray, fromKey, op.From, forAdd: false);
            moved = fromArray[index];
            fromArray.RemoveAt(index);
        }

        JsonNode toParent = NavigateParent(root, toTokens, op.Path);
        string toKey = toTokens[^1];
        if (toParent is JsonObject toObj)
        {
            string key = FindPropertyName(toObj, toKey) ?? toKey;
            toObj[key] = moved;
            return;
        }

        var toArray = (JsonArray)toParent;
        int insertAt = ResolveIndex(toArray, toKey, op.Path, forAdd: true);
        toArray.Insert(insertAt, moved);
    }

    // ============ 对象 id ============

    private static string? IdKind(string propertyName) => propertyName.ToLowerInvariant() switch
    {
        "rules" => "rule",
        "groups" => "group",
        "bindings" => "binding",
        "scenes" => "scene",
        "common" => "group",
        _ => null,
    };

    private static void MarkAllObjects(JsonNode? node, HashSet<JsonObject> added)
    {
        switch (node)
        {
            case JsonObject obj:
                added.Add(obj);
                foreach ((string _, JsonNode? value) in obj) MarkAllObjects(value, added);
                break;
            case JsonArray array:
                foreach (JsonNode? item in array) MarkAllObjects(item, added);
                break;
        }
    }

    private readonly record struct JsonPropertyLookup(bool Missing, string? Value, bool NonString);

    private static JsonPropertyLookup FindIdProperty(JsonObject obj)
    {
        foreach ((string key, JsonNode? value) in obj)
        {
            if (!string.Equals(key, "id", StringComparison.OrdinalIgnoreCase)) continue;
            if (value == null) return new JsonPropertyLookup(false, "", false);
            if (value is JsonValue scalar && scalar.TryGetValue(out string? text))
                return new JsonPropertyLookup(false, text ?? "", false);
            return new JsonPropertyLookup(false, null, true);
        }
        return new JsonPropertyLookup(true, null, false);
    }

    private static string? GetId(JsonObject obj)
    {
        JsonPropertyLookup lookup = FindIdProperty(obj);
        return lookup.Missing || lookup.NonString ? null : lookup.Value;
    }

    private static void RemoveIdProperties(JsonObject obj)
    {
        foreach (string key in obj.Select(pair => pair.Key)
                     .Where(key => string.Equals(key, "id", StringComparison.OrdinalIgnoreCase))
                     .ToList())
            obj.Remove(key);
    }

    private static void SetId(JsonObject obj, string id)
    {
        RemoveIdProperties(obj);
        obj["id"] = id;
    }

    private static HashSet<string> CollectIds(JsonNode root)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        void Walk(JsonNode? node)
        {
            if (node is JsonObject obj)
            {
                foreach ((string key, JsonNode? value) in obj)
                {
                    if (value is JsonArray array && IdKind(key) != null)
                    {
                        foreach (JsonNode? item in array)
                            if (item is JsonObject itemObj && GetId(itemObj) is { Length: > 0 } id)
                                ids.Add(id);
                    }
                    Walk(value);
                }
            }
            else if (node is JsonArray array)
            {
                foreach (JsonNode? item in array) Walk(item);
            }
        }
        Walk(root);
        return ids;
    }

    private static void FinalizeIds(JsonNode root, HashSet<string> oldIds, HashSet<string> generated,
        HashSet<JsonObject> added, Func<string, string> fresh, PatchDocumentResult result)
    {
        var issues = new List<ConfigIssue>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void Assign(string kind, string id, string path, string? parentId)
        {
            var row = new Dictionary<string, object?> { ["kind"] = kind, ["id"] = id, ["path"] = path };
            if (!string.IsNullOrEmpty(parentId)) row["parentId"] = parentId;
            result.Assigned.Add(row);
        }

        void Walk(JsonNode? node, string path, string? sceneId)
        {
            if (node is JsonObject obj)
            {
                foreach ((string key, JsonNode? value) in obj.ToList())
                {
                    string childPath = path + "/" + EscapePointer(key);
                    if (value is JsonArray array && IdKind(key) is { } kind)
                    {
                        for (int i = 0; i < array.Count; i++)
                        {
                            if (array[i] is not JsonObject item)
                            {
                                Walk(array[i], childPath + "/" + i, sceneId);
                                continue;
                            }

                            JsonPropertyLookup lookup = FindIdProperty(item);
                            string given = lookup.NonString ? "" : lookup.Value ?? "";
                            if (lookup.NonString)
                            {
                                issues.Add(new ConfigIssue(childPath + "/" + i + "/id", "client_id",
                                    "对象 id 必须是字符串；新增对象请省略 id。"));
                                continue;
                            }
                            if (added.Contains(item) && given.Length > 0)
                            {
                                issues.Add(new ConfigIssue(childPath + "/" + i + "/id", "client_id",
                                    "新增对象不能自带 id：省略后由服务端生成。"));
                                continue;
                            }

                            string id;
                            if (given.Length == 0)
                            {
                                id = fresh(kind);
                                SetId(item, id);
                                Assign(kind, id, childPath + "/" + i, kind == "group" ? sceneId : null);
                            }
                            else if (!oldIds.Contains(given) && !generated.Contains(given))
                            {
                                issues.Add(new ConfigIssue(childPath + "/" + i + "/id", "client_id",
                                    $"不能自带新对象 id「{given}」：省略后由服务端生成。"));
                                continue;
                            }
                            else if (!seen.Add(given))
                            {
                                id = fresh(kind);
                                SetId(item, id);
                                Assign(kind, id, childPath + "/" + i, kind == "group" ? sceneId : null);
                            }
                            else
                            {
                                id = given;
                            }

                            seen.Add(id);
                            string? childSceneId = kind == "scene" ? id : sceneId;
                            Walk(item, childPath + "/@" + id, childSceneId);
                        }
                    }
                    else
                    {
                        Walk(value, childPath, sceneId);
                    }
                }
            }
            else if (node is JsonArray array)
            {
                for (int i = 0; i < array.Count; i++) Walk(array[i], path + "/" + i, sceneId);
            }
        }

        Walk(root, "", null);
        if (issues.Count > 0) throw InvalidConfig("配置对象 id 校验失败：" + issues[0].Message, issues);
    }

    // ============ 只读字段 ============

    private static void RejectReadOnlyWrites(string domain, IReadOnlyList<ConfigPatchOp> ops)
    {
        var issues = new List<ConfigIssue>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        switch (domain)
        {
            case "triggers":
                names.UnionWith(new[] { "schemaVersion", "lastEditTimeUtc", "canStartResident" });
                break;
            case "hotkeys":
                names.UnionWith(new[] { "schemaVersion", "seedVersion", "captureSeedVersion" });
                break;
            case "macros":
                names.UnionWith(new[] { "schemaVersion", "hotkeyDefaultsVersion" });
                break;
            case "ai":
                names.UnionWith(new[] { "schemaVersion", "allowRealRun", "token" });
                break;
            default:
                names.UnionWith(new[] { "schemaVersion" });
                break;
        }

        void CheckValue(JsonNode? node, string path)
        {
            if (node is JsonObject obj)
            {
                foreach ((string key, JsonNode? value) in obj)
                {
                    string childPath = path + "/" + EscapePointer(key);
                    if (names.Contains(key))
                    {
                        issues.Add(new ConfigIssue(childPath, "readonly_field", $"字段 {key} 只读，不能写入。"));
                        continue;
                    }
                    CheckValue(value, childPath);
                }
            }
            else if (node is JsonArray array)
            {
                for (int i = 0; i < array.Count; i++) CheckValue(array[i], path + "/" + i);
            }
        }

        foreach (ConfigPatchOp op in ops)
        {
            foreach (string token in ParsePointer(op.Path))
            {
                if (names.Contains(token))
                {
                    issues.Add(new ConfigIssue(op.Path, "readonly_field", $"字段 {token} 只读，不能写入。"));
                    break;
                }
            }
            if (op.Op == "move" && op.From != null)
            {
                foreach (string token in ParsePointer(op.From))
                {
                    if (!names.Contains(token)) continue;
                    issues.Add(new ConfigIssue(op.From, "readonly_field", $"字段 {token} 只读，不能移动。"));
                    break;
                }
            }
            if (op.HasValue) CheckValue(op.Value, op.Path);
        }

        if (issues.Count > 0)
            throw InvalidConfig("只读字段不能修改：" + issues[0].Message, issues);
    }

    // ============ 回执 / 异常 ============

    internal static AiToolException InvalidConfig(string message, IEnumerable<ConfigIssue> issues) =>
        new("invalid_config", message, issues.ToList());

    internal static AiToolException Rejected(string code, string message, IEnumerable<ConfigIssue> issues) =>
        new(code, message, issues.ToList());

    internal static List<Dictionary<string, object?>> IssueRows(IEnumerable<ConfigIssue> issues) =>
        issues.Select(issue => new Dictionary<string, object?>
        {
            ["path"] = issue.Path,
            ["code"] = issue.Code,
            ["message"] = issue.Message,
            ["severity"] = "error",
        }).ToList();

    private static string PointerFromJsonPath(string? jsonPath)
    {
        if (string.IsNullOrEmpty(jsonPath) || jsonPath == "$") return "/";
        var sb = new StringBuilder();
        int i = jsonPath[0] == '$' ? 1 : 0;
        while (i < jsonPath.Length)
        {
            if (jsonPath[i] == '.')
            {
                i++;
                int start = i;
                while (i < jsonPath.Length && jsonPath[i] != '.' && jsonPath[i] != '[') i++;
                sb.Append('/').Append(EscapePointer(jsonPath[start..i]));
            }
            else if (jsonPath[i] == '[')
            {
                int end = jsonPath.IndexOf(']', i);
                if (end < 0) break;
                string token = jsonPath[(i + 1)..end];
                if (token.Length >= 2
                    && ((token[0] == '\'' && token[^1] == '\'') || (token[0] == '"' && token[^1] == '"')))
                    token = token[1..^1].Replace("\\'", "'", StringComparison.Ordinal)
                        .Replace("\\\"", "\"", StringComparison.Ordinal);
                sb.Append('/').Append(EscapePointer(token));
                i = end + 1;
            }
            else
            {
                i++;
            }
        }
        return sb.Length == 0 ? "/" : sb.ToString();
    }

    // ============ 域适配器 ============

    private static void CheckExpected(string expected, string current)
    {
        if (expected.Length > 0 && !string.Equals(expected, current, StringComparison.OrdinalIgnoreCase))
        {
            throw new AiToolException("version_conflict",
                $"配置已变化：当前 revision 是 {current}，请先 config_get 重读后再改。");
        }
    }
}
