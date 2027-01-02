using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using LTools.Core.Actions;

namespace LTools.UnitConversion;

internal sealed class MappingException : Exception
{
    public MappingException(string message) : base(message) { }
}

internal sealed record RenameSpec(string Key, string? Coerce = null);

internal sealed class MappingTarget
{
    public string Unit { get; init; } = "";
    public string Operation { get; init; } = "";
}

internal sealed class MappingEntry
{
    public string OldKey { get; init; } = "";
    public MappingTarget To { get; init; } = new();
    public IReadOnlyList<string> Inputs { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Outputs { get; init; } = Array.Empty<string>();
    public IReadOnlyDictionary<string, RenameSpec> ParamMap { get; init; } =
        new Dictionary<string, RenameSpec>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyDictionary<string, RenameSpec> OutputMap { get; init; } =
        new Dictionary<string, RenameSpec>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyDictionary<string, JsonNode?> Defaults { get; init; } =
        new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyDictionary<string, string> OperationMap { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    public string OldOperationParam { get; init; } = "operation";
    public string? OldDefaultOperation { get; init; }
    public string Manual { get; init; } = "";
    public string Unconvertible { get; init; } = "";
    public string Notes { get; init; } = "";

    public bool HasOldOperation => OperationMap.Count > 0;
    public bool NeedsManual => !string.IsNullOrWhiteSpace(Manual) || !string.IsNullOrWhiteSpace(Unconvertible);

    /// <summary>
    /// 旧 key 与最终单元同名且没有参数 / 输出 / 默认值 / 操作映射（如 <c>input.clickImage</c>）：
    /// 映射表保留这条覆盖记录，但步骤已是最终格式，转换时按 unchanged 原样兼容。
    /// </summary>
    public bool IsIdentity =>
        string.Equals(OldKey, To.Unit, StringComparison.OrdinalIgnoreCase) &&
        string.IsNullOrEmpty(To.Operation) &&
        !HasOldOperation &&
        ParamMap.Count == 0 &&
        OutputMap.Count == 0 &&
        Defaults.Count == 0 &&
        !NeedsManual;
}

internal sealed class MappingFile
{
    public int SchemaVersion { get; init; }
    public string SourceVersion { get; init; } = "";
    public string TargetVersion { get; init; } = "";
    public string Hash { get; init; } = "";
    public IReadOnlyDictionary<string, MappingEntry> Units { get; init; } =
        new Dictionary<string, MappingEntry>(StringComparer.OrdinalIgnoreCase);

    public static MappingFile Load(string? overridePath)
    {
        byte[] bytes;
        if (string.IsNullOrWhiteSpace(overridePath))
        {
            using Stream stream = typeof(MappingFile).Assembly.GetManifestResourceStream("mapping.json")
                ?? throw new MappingException("内置映射表缺失：mapping.json");
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            bytes = memory.ToArray();
        }
        else
        {
            if (!File.Exists(overridePath))
                throw new MappingException($"映射表不存在：{overridePath}");
            bytes = File.ReadAllBytes(overridePath);
        }

        string hash = "sha256:" + Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        JsonNode? rootNode;
        try
        {
            rootNode = JsonNode.Parse(Encoding.UTF8.GetString(bytes));
        }
        catch (Exception ex)
        {
            throw new MappingException($"映射表 JSON 解析失败：{ex.Message}");
        }

        if (rootNode is not JsonObject root)
            throw new MappingException("映射表根必须是对象");

        int schemaVersion = root["schemaVersion"]?.GetValue<int>() ?? 0;
        if (schemaVersion != 1)
            throw new MappingException($"不支持的映射表 schemaVersion：{schemaVersion}（只支持 1）");

        var units = new Dictionary<string, MappingEntry>(StringComparer.OrdinalIgnoreCase);
        if (root["units"] is not JsonObject unitsNode || unitsNode.Count == 0)
            throw new MappingException("映射表缺少 units 或 units 为空");

        foreach (var pair in unitsNode)
        {
            string oldKey = pair.Key?.Trim() ?? "";
            if (oldKey.Length == 0)
                throw new MappingException("映射表存在空旧单元键");
            if (units.ContainsKey(oldKey))
                throw new MappingException($"映射表旧单元键重复：{oldKey}");
            if (pair.Value is not JsonObject node)
                throw new MappingException($"单元「{oldKey}」的映射不是对象");

            MappingEntry entry = ParseEntry(oldKey, node);
            ValidateEntry(entry, units);
            units[oldKey] = entry;
        }

        return new MappingFile
        {
            SchemaVersion = schemaVersion,
            SourceVersion = root["sourceVersion"]?.GetValue<string>() ?? "",
            TargetVersion = root["targetVersion"]?.GetValue<string>() ?? "",
            Hash = hash,
            Units = units,
        };
    }

    private static MappingEntry ParseEntry(string oldKey, JsonObject node)
    {
        if (node["to"] is not JsonObject toNode)
            throw new MappingException($"单元「{oldKey}」缺少 to 对象");

        string unit = toNode["unit"]?.GetValue<string>()?.Trim() ?? "";
        string operation = toNode["operation"]?.GetValue<string>()?.Trim() ?? "";
        if (unit.Length == 0)
            throw new MappingException($"单元「{oldKey}」的 to.unit 为空");

        var paramMap = ParseRenameMap(oldKey, "paramMap", node["paramMap"]);
        var outputMap = ParseRenameMap(oldKey, "outputMap", node["outputMap"]);

        var defaults = new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase);
        if (node["defaults"] is { } defaultsNode)
        {
            if (defaultsNode is not JsonObject defaultsObj)
                throw new MappingException($"单元「{oldKey}」的 defaults 不是对象");
            foreach (var pair in defaultsObj)
                defaults[pair.Key] = pair.Value?.DeepClone();
        }

        var operationMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (node["operationMap"] is { } opMapNode)
        {
            if (opMapNode is not JsonObject opMapObj)
                throw new MappingException($"单元「{oldKey}」的 operationMap 不是对象");
            foreach (var pair in opMapObj)
            {
                string from = pair.Key.Trim();
                string to = pair.Value?.GetValue<string>()?.Trim() ?? "";
                if (from.Length == 0 || to.Length == 0)
                    throw new MappingException($"单元「{oldKey}」的 operationMap 存在空键或空值");
                operationMap[from] = to;
            }
        }

        string oldOperationParam = node["oldOperationParam"]?.GetValue<string>()?.Trim() ?? "";
        if (node["oldOperationParam"] is not null && oldOperationParam.Length == 0)
            throw new MappingException($"单元「{oldKey}」的 oldOperationParam 不能为空");
        if (oldOperationParam.Length == 0) oldOperationParam = "operation";

        return new MappingEntry
        {
            OldKey = oldKey,
            To = new MappingTarget { Unit = unit, Operation = operation },
            Inputs = ReadStringArray(oldKey, "inputs", node["inputs"]),
            Outputs = ReadStringArray(oldKey, "outputs", node["outputs"]),
            ParamMap = paramMap,
            OutputMap = outputMap,
            Defaults = defaults,
            OperationMap = operationMap,
            OldOperationParam = oldOperationParam,
            OldDefaultOperation = node["oldDefaultOperation"]?.GetValue<string>()?.Trim(),
            Manual = node["manual"]?.GetValue<string>() ?? "",
            Unconvertible = node["unconvertible"]?.GetValue<string>() ?? "",
            Notes = node["notes"]?.GetValue<string>() ?? "",
        };
    }

    private static IReadOnlyList<string> ReadStringArray(string oldKey, string field, JsonNode? node)
    {
        if (node is not JsonArray array)
            throw new MappingException($"单元「{oldKey}」缺少 {field} 快照数组");
        var result = new List<string>();
        foreach (JsonNode? item in array)
        {
            string text = item?.GetValue<string>()?.Trim() ?? "";
            if (text.Length == 0)
                throw new MappingException($"单元「{oldKey}」的 {field} 存在空键");
            result.Add(text);
        }
        return result;
    }

    private static Dictionary<string, RenameSpec> ParseRenameMap(string oldKey, string field, JsonNode? node)
    {
        var result = new Dictionary<string, RenameSpec>(StringComparer.OrdinalIgnoreCase);
        if (node == null) return result;
        if (node is not JsonObject obj)
            throw new MappingException($"单元「{oldKey}」的 {field} 不是对象");
        foreach (var pair in obj)
        {
            string source = pair.Key.Trim();
            if (source.Length == 0)
                throw new MappingException($"单元「{oldKey}」的 {field} 存在空源键");
            if (pair.Value is JsonValue value && value.TryGetValue<string>(out string? target))
            {
                if (string.IsNullOrWhiteSpace(target))
                    throw new MappingException($"单元「{oldKey}」的 {field}[{source}] 目标键为空");
                result[source] = new RenameSpec(target.Trim());
                continue;
            }
            if (pair.Value is JsonObject renameObj)
            {
                string targetKey = renameObj["key"]?.GetValue<string>()?.Trim() ?? "";
                string? coerce = renameObj["coerce"]?.GetValue<string>()?.Trim();
                if (targetKey.Length == 0)
                    throw new MappingException($"单元「{oldKey}」的 {field}[{source}] 缺少 key");
                result[source] = new RenameSpec(targetKey, string.IsNullOrWhiteSpace(coerce) ? null : coerce);
                continue;
            }
            throw new MappingException($"单元「{oldKey}」的 {field}[{source}] 必须是字符串或 {{key,coerce}}");
        }
        return result;
    }

    private static void ValidateEntry(MappingEntry entry, IReadOnlyDictionary<string, MappingEntry> seen)
    {
        string oldKey = entry.OldKey;
        if (StepRegistry.Default.TryGet(oldKey, out IStepUnit? oldUnit) && oldUnit.Spec.DeclaresOperations)
            throw new MappingException($"旧单元「{oldKey}」已经声明 Operations，不能作为映射来源");
        if (seen.ContainsKey(oldKey))
            throw new MappingException($"旧单元「{oldKey}」在映射表中重复");

        if (!StepRegistry.Default.TryGet(entry.To.Unit, out IStepUnit? targetUnit))
            throw new MappingException($"单元「{oldKey}」的目标单元「{entry.To.Unit}」不存在");
        UnitSpec targetSpec = targetUnit.Spec;

        var targetOps = new List<OperationSpec>();
        if (targetSpec.DeclaresOperations)
        {
            if (!string.IsNullOrWhiteSpace(entry.To.Operation))
            {
                OperationSpec? defaultOp = targetSpec.Operation(entry.To.Operation)
                    ?? throw new MappingException(
                        $"单元「{oldKey}」的 to.operation「{entry.To.Operation}」不在「{targetSpec.Key}」操作表");
                targetOps.Add(defaultOp);
            }
            if (entry.OperationMap.Count > 0)
            {
                if (string.IsNullOrWhiteSpace(entry.To.Operation))
                    throw new MappingException($"单元「{oldKey}」有 operationMap 时必须给 to.operation 默认值");
                foreach (var pair in entry.OperationMap)
                {
                    OperationSpec? op = targetSpec.Operation(pair.Value)
                        ?? throw new MappingException(
                            $"单元「{oldKey}」的 operationMap[{pair.Key}] 目标操作「{pair.Value}」不在「{targetSpec.Key}」");
                    if (!targetOps.Contains(op)) targetOps.Add(op);
                }
                // oldDefaultOperation 可以不在 operationMap 里：例如旧默认值是 toggle、只能手工拆成 start/stop，
                // 此时省略旧驱动参数（取旧默认值）的步骤在转换时进 manual[]。
            }
            if (targetOps.Count == 0)
                throw new MappingException($"单元「{oldKey}」缺少目标操作");
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(entry.To.Operation))
                throw new MappingException(
                    $"单元「{oldKey}」的目标「{targetSpec.Key}」不是模块单元，to.operation 必须为空");
            if (entry.OperationMap.Count > 0)
                throw new MappingException($"单元「{oldKey}」的目标非模块单元，不能写 operationMap");
            targetOps.Add(new OperationSpec("", targetSpec.Name, targetSpec.Inputs.Select(i => i.Key).ToArray(),
                targetSpec.Outputs.Select(o => o.Key).ToArray(), targetSpec.Kind, false,
                Array.Empty<ActionErrorKind>(), false, Array.Empty<string>(), targetSpec.Description));
        }

        var allowedInputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var allowedOutputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (OperationSpec op in targetOps)
        {
            foreach (string input in op.Inputs) allowedInputs.Add(input);
            foreach (string output in op.Outputs) allowedOutputs.Add(output);
        }
        if (!targetSpec.DeclaresOperations)
        {
            foreach (InputSpec input in targetSpec.Inputs) allowedInputs.Add(input.Key);
            foreach (OutputSpec output in targetSpec.Outputs) allowedOutputs.Add(output.Key);
        }

        var oldInputs = new HashSet<string>(entry.Inputs, StringComparer.OrdinalIgnoreCase);
        var oldOutputs = new HashSet<string>(entry.Outputs, StringComparer.OrdinalIgnoreCase);

        if (entry.HasOldOperation && !oldInputs.Contains(entry.OldOperationParam))
            throw new MappingException(
                $"单元「{oldKey}」的 oldOperationParam「{entry.OldOperationParam}」不在 inputs 快照");
        if (!string.Equals(entry.OldOperationParam, "operation", StringComparison.OrdinalIgnoreCase) &&
            !entry.HasOldOperation)
            throw new MappingException(
                $"单元「{oldKey}」写了 oldOperationParam「{entry.OldOperationParam}」但没有 operationMap");

        foreach (var pair in entry.ParamMap)
        {
            if (!oldInputs.Contains(pair.Key))
                throw new MappingException($"单元「{oldKey}」的 paramMap 源键「{pair.Key}」不在 inputs 快照");
            if (!allowedInputs.Contains(pair.Value.Key))
                throw new MappingException(
                    $"单元「{oldKey}」的 paramMap[{pair.Key}] 目标键「{pair.Value.Key}」不在目标操作输入");
            if (pair.Value.Coerce != null && pair.Value.Coerce is not ("text" or "number" or "boolean" or "list" or "json"))
                throw new MappingException(
                    $"单元「{oldKey}」的 paramMap[{pair.Key}] coerce「{pair.Value.Coerce}」不合法");
        }

        foreach (var pair in entry.OutputMap)
        {
            if (!oldOutputs.Contains(pair.Key))
                throw new MappingException($"单元「{oldKey}」的 outputMap 源键「{pair.Key}」不在 outputs 快照");
            if (!allowedOutputs.Contains(pair.Value.Key))
                throw new MappingException(
                    $"单元「{oldKey}」的 outputMap[{pair.Key}] 目标键「{pair.Value.Key}」不在目标操作输出");
        }

        // 禁止把多个旧输出合并成一个新输出（包括显式映射与同名保留的碰撞）。
        var mappedTargets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string oldOutput in entry.Outputs)
        {
            string target = entry.OutputMap.TryGetValue(oldOutput, out RenameSpec? rename) ? rename.Key : oldOutput;
            if (mappedTargets.TryGetValue(target, out string? previous) &&
                !previous.Equals(oldOutput, StringComparison.OrdinalIgnoreCase))
                throw new MappingException(
                    $"单元「{oldKey}」把输出「{previous}」与「{oldOutput}」都映射到「{target}」：禁止多对一合并");
            mappedTargets[target] = oldOutput;
        }

        foreach (var pair in entry.Defaults)
        {
            if (!allowedInputs.Contains(pair.Key))
                throw new MappingException($"单元「{oldKey}」的 defaults 键「{pair.Key}」不在目标操作输入");
            if (pair.Value is JsonValue value && value.TryGetValue<string>(out string? text) &&
                text.Contains("${", StringComparison.Ordinal))
                throw new MappingException($"单元「{oldKey}」的 defaults[{pair.Key}] 含动态变量，只能写常量");
            if (pair.Value is JsonObject obj && obj.Count == 1 && obj.ContainsKey("var"))
                throw new MappingException($"单元「{oldKey}」的 defaults[{pair.Key}] 是变量引用，只能写常量");
        }
    }
}
