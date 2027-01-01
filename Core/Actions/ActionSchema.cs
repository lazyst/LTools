using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LTools.Core.Actions;

/// <summary>一条 JSON Schema 校验问题：<see cref="Pointer"/> 是 RFC 6901 指针。</summary>
internal sealed record SchemaIssue(
    string Pointer, string Path, string Key, string Message, IssueSeverity Severity);

/// <summary>
/// 从动作单元注册表生成动作 JSON Schema，并按它校验草稿 / 动作的 JSON。
/// </summary>
/// <remarks>
/// <para>
/// 单一真源：单元键、参数键、输出键都来自 <see cref="StepRegistry"/>，新增单元不用手改 schema。
/// 只表达**结构**（类型 / 允许的键 / 输出映射必须是字符串），不重复
/// <see cref="ActionValidator"/> 的语义检查（必填 / 可见性 / 枚举 / 变量 / 子动作）；
/// 两边同时报同一处时由调用方按路径去重。未知参数 / 输出键这里只报 warning：
/// 它们是拼错还是旧写法（<c>left</c> / <c>op</c> / 被选项收起）由语义校验器定性，schema 先给指针。
/// </para>
/// <para>
/// 校验器只实现本文件生成的关键字（type / properties / required / additionalProperties /
/// items / enum / const / allOf / if / then / else / maxItems），不引第三方 JSON Schema 库。
/// </para>
/// </remarks>
internal static class ActionSchema
{
    private static readonly Lazy<JsonObject> Cached = new(BuildCore, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>当前注册表对应的 JSON Schema（draft 2020-12 子集；每次给一份可修改的副本）。</summary>
    public static JsonObject Build() => (JsonObject)Cached.Value.DeepClone();

    /// <summary>校验一段 JSON 文本；解析失败按一条 error 报（指针为空）。</summary>
    public static IReadOnlyList<SchemaIssue> ValidateJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Array.Empty<SchemaIssue>();

        JsonNode? node;
        try
        {
            node = JsonNode.Parse(json);
        }
        catch (JsonException ex)
        {
            return new[]
            {
                new SchemaIssue("", "$", "", "JSON 解析失败：" + ex.Message, IssueSeverity.error),
            };
        }

        return node == null
            ? Array.Empty<SchemaIssue>()
            : Validate(node);
    }

    /// <summary>按当前注册表生成的 schema 校验一个 JSON 值。</summary>
    public static IReadOnlyList<SchemaIssue> Validate(JsonNode? node)
    {
        var issues = new List<SchemaIssue>();
        if (node == null) return issues;

        ValidateNode(node, Cached.Value, "", "$", issues);
        return issues;
    }

    // ============ schema ============

    private static JsonObject BuildCore()
    {
        var defs = new JsonObject
        {
            ["variable"] = VariableSchema(),
            ["branch"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["when"] = new JsonObject { ["type"] = "object" },
                    ["steps"] = StepsSchema(),
                },
            },
            ["parallelBranch"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["name"] = new JsonObject { ["type"] = "string" },
                    ["steps"] = StepsSchema(),
                    ["out"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["description"] = "父变量 → 分支变量（键 = 父运行变量，值 = 分支变量；写法 父变量 = 分支变量）",
                        ["additionalProperties"] = new JsonObject { ["type"] = "string" },
                    },
                },
            },
        };

        defs["step"] = StepSchema(defs);
        defs["subAction"] = SubActionSchema();

        return new JsonObject
        {
            ["$schema"] = "https://json-schema.org/draft/2020-12/schema",
            ["title"] = "LTools ActionProgram",
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["id"] = new JsonObject { ["type"] = "string" },
                ["name"] = new JsonObject { ["type"] = "string" },
                ["icon"] = new JsonObject { ["type"] = "string" },
                ["description"] = new JsonObject { ["type"] = "string" },
                ["resident"] = new JsonObject { ["type"] = "boolean" },
                ["allowMultipleInstances"] = new JsonObject { ["type"] = "boolean" },
                ["restart"] = EnumSchema(Enum.GetNames<RestartMode>()),
                ["restartBackoffMs"] = new JsonObject { ["type"] = "integer" },
                ["onRepeat"] = EnumSchema(Enum.GetNames<ResidentRepeat>()),
                ["onRepeatAction"] = new JsonObject { ["type"] = "string" },
                ["stepDefaults"] = StepDefaultsSchema(),
                ["variables"] = VariablesSchema(),
                ["steps"] = StepsSchema(),
                ["subActions"] = new JsonObject
                {
                    ["type"] = "array",
                    ["items"] = new JsonObject { ["$ref"] = "#/$defs/subAction" },
                },
            },
            ["$defs"] = defs,
        };
    }

    private static JsonObject VariableSchema() => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["key"] = new JsonObject { ["type"] = "string" },
            ["type"] = EnumSchema(Enum.GetNames<ValueKind>()),
            ["direction"] = EnumSchema(Enum.GetNames<VariableDirection>()),
            ["label"] = new JsonObject { ["type"] = "string" },
            ["description"] = new JsonObject { ["type"] = "string" },
            ["options"] = new JsonObject { ["type"] = "string" },
            ["multiLine"] = new JsonObject { ["type"] = "boolean" },
            ["required"] = new JsonObject { ["type"] = "boolean" },
        },
    };

    private static JsonObject VariablesSchema() => new()
    {
        ["type"] = "array",
        ["items"] = new JsonObject { ["$ref"] = "#/$defs/variable" },
    };

    private static JsonObject StepsSchema() => new()
    {
        ["type"] = "array",
        ["items"] = new JsonObject { ["$ref"] = "#/$defs/step" },
    };

    private static JsonObject SubActionSchema() => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["id"] = new JsonObject { ["type"] = "string" },
            ["name"] = new JsonObject { ["type"] = "string" },
            ["icon"] = new JsonObject { ["type"] = "string" },
            ["description"] = new JsonObject { ["type"] = "string" },
            ["variables"] = VariablesSchema(),
            ["steps"] = StepsSchema(),
        },
    };

    private static JsonObject StepSchema(JsonObject defs)
    {
        var unitKeys = StepRegistry.Default.Units
            .Select(unit => unit.Spec.Key)
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToArray();

        var baseProperties = new JsonObject
        {
            ["unit"] = EnumSchema(unitKeys),
            ["in"] = new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = new JsonObject(),
            },
            ["out"] = new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = new JsonObject { ["type"] = "string" },
            },
            ["when"] = new JsonObject { ["type"] = "object" },
            ["body"] = StepsSchema(),
            ["then"] = StepsSchema(),
            ["else"] = StepsSchema(),
            ["elif"] = new JsonObject
            {
                ["type"] = "array",
                ["items"] = new JsonObject { ["$ref"] = "#/$defs/branch" },
            },
            ["branches"] = new JsonObject
            {
                ["type"] = "array",
                ["items"] = new JsonObject { ["$ref"] = "#/$defs/parallelBranch" },
            },
            ["note"] = TypeSchema("string", "null"),
            ["disabled"] = new JsonObject { ["type"] = "boolean" },
            ["onFail"] = NullableEnumSchema(Enum.GetNames<FailMode>()),
            ["delayMs"] = TypeSchema("integer", "null"),
            ["retry"] = TypeSchema("integer", "null"),
            ["retryDelayMs"] = TypeSchema("integer", "null"),
            ["retryOn"] = TypeSchema("string", "null"),
        };

        var cases = new JsonArray();
        foreach (IStepUnit unit in StepRegistry.Default.Units
                     .OrderBy(item => item.Spec.Key, StringComparer.Ordinal))
        {
            UnitSpec spec = unit.Spec;

            var inProperties = new JsonObject();
            foreach (InputSpec input in spec.Inputs) inProperties[input.Key] = new JsonObject();
            var inSchema = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = inProperties,
                ["additionalProperties"] = spec.DynamicInputs,
                // 未知参数由 ActionValidator 按「必填 / 可见性 / 拼写」判死活，这里只提醒；
                // 否则 schema 会把语义上能跑的草稿判成 error。
                ["x-unknown"] = "warning",
            };

            // sub.run 的输出键来自被调子动作，声明里没有；其余单元只允许声明的输出键。
            JsonObject outSchema;
            if (spec.DynamicInputs && spec.Outputs.Count == 0)
            {
                outSchema = new JsonObject
                {
                    ["type"] = "object",
                    ["additionalProperties"] = new JsonObject { ["type"] = "string" },
                };
            }
            else
            {
                var outProperties = new JsonObject();
                foreach (OutputSpec output in spec.Outputs)
                    outProperties[output.Key] = new JsonObject { ["type"] = "string" };
                outSchema = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = outProperties,
                    ["additionalProperties"] = false,
                    ["x-unknown"] = "warning",
                };
            }

            var thenProperties = new JsonObject
            {
                ["in"] = inSchema,
                ["out"] = outSchema,
            };
            var thenSchema = new JsonObject { ["properties"] = thenProperties };

            // 模块单元：按 operation 收窄输出集合（校验器与 schema 同一口径）。
            if (spec.DeclaresOperations)
            {
                var operationCases = new JsonArray();
                foreach (OperationSpec operation in spec.Operations)
                {
                    var operationOut = new JsonObject();
                    foreach (OutputSpec output in spec.Outputs)
                    {
                        if (!operation.Outputs.Contains(output.Key, StringComparer.OrdinalIgnoreCase)) continue;
                        operationOut[output.Key] = new JsonObject { ["type"] = "string" };
                    }

                    operationCases.Add(new JsonObject
                    {
                        ["if"] = new JsonObject
                        {
                            ["required"] = new JsonArray("in"),
                            ["properties"] = new JsonObject
                            {
                                ["in"] = new JsonObject
                                {
                                    ["required"] = new JsonArray("operation"),
                                    ["properties"] = new JsonObject
                                    {
                                        ["operation"] = new JsonObject { ["const"] = operation.Key },
                                    },
                                },
                            },
                        },
                        ["then"] = new JsonObject
                        {
                            ["properties"] = new JsonObject
                            {
                                ["out"] = new JsonObject
                                {
                                    ["type"] = "object",
                                    ["properties"] = operationOut,
                                    ["additionalProperties"] = false,
                                    ["x-unknown"] = "warning",
                                },
                            },
                        },
                    });
                }

                thenSchema["allOf"] = operationCases;
            }

            cases.Add(new JsonObject
            {
                ["if"] = new JsonObject
                {
                    ["properties"] = new JsonObject { ["unit"] = new JsonObject { ["const"] = spec.Key } },
                    ["required"] = new JsonArray("unit"),
                },
                ["then"] = thenSchema,
            });
        }

        return new JsonObject
        {
            ["type"] = "object",
            ["properties"] = baseProperties,
            ["required"] = new JsonArray("unit"),
            ["allOf"] = cases,
        };
    }

    private static JsonObject EnumSchema(IEnumerable<string> values)
    {
        var array = new JsonArray();
        foreach (string value in values) array.Add(JsonValue.Create(value));
        return new JsonObject { ["enum"] = array };
    }

    /// <summary>可空枚举（步骤字段 null = 跟随动作级默认）。</summary>
    private static JsonObject NullableEnumSchema(IEnumerable<string> values)
    {
        JsonObject schema = EnumSchema(values);
        schema["type"] = TypeSchema("string", "null");
        return schema;
    }

    /// <summary>动作级默认步骤选项：四个字段都可省略，缺省即 stop / 0 / 0 / 500。</summary>
    private static JsonObject StepDefaultsSchema() => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["onFail"] = EnumSchema(Enum.GetNames<FailMode>()),
            ["delayMs"] = new JsonObject { ["type"] = "integer" },
            ["retry"] = new JsonObject { ["type"] = "integer" },
            ["retryDelayMs"] = new JsonObject { ["type"] = "integer" },
        },
    };

    private static JsonObject TypeSchema(params string[] types)
    {
        var array = new JsonArray();
        foreach (string type in types) array.Add(JsonValue.Create(type));
        return new JsonObject { ["type"] = array };
    }

    // ============ validate ============

    private static void ValidateNode(JsonNode? node, JsonObject schema, string pointer, string path,
        List<SchemaIssue> issues)
    {
        if (schema["$ref"] is JsonValue reference && reference.TryGetValue<string>(out string? refPath))
        {
            JsonNode? target = ResolveRef(refPath);
            if (target is JsonObject targetSchema) ValidateNode(node, targetSchema, pointer, path, issues);
            return;
        }

        if (schema["type"] is JsonNode typeNode && !MatchesType(node, typeNode))
        {
            issues.Add(new SchemaIssue(pointer, path, KeyOf(pointer),
                $"类型不对：应为 {DescribeType(typeNode)}", IssueSeverity.error));
            return;
        }

        if (schema["enum"] is JsonArray allowed && node != null
            && !allowed.Any(item => JsonNode.DeepEquals(item, node)))
        {
            issues.Add(new SchemaIssue(pointer, path, KeyOf(pointer),
                $"值「{node.ToJsonString()}」不在允许的选项里（{string.Join(" / ", allowed.Select(Text))}）",
                IssueSeverity.error));
            return;
        }

        if (schema["const"] is JsonNode constant && node != null && !JsonNode.DeepEquals(constant, node))
        {
            issues.Add(new SchemaIssue(pointer, path, KeyOf(pointer),
                $"值应为「{Text(constant)}」", IssueSeverity.error));
            return;
        }

        if (node is JsonObject obj)
        {
            ValidateObject(obj, schema, pointer, path, issues);
        }
        else if (node is JsonArray array)
        {
            if (schema["maxItems"] is JsonValue max && max.TryGetValue<int>(out int limit)
                && array.Count > limit)
                issues.Add(new SchemaIssue(pointer, path, KeyOf(pointer),
                    $"最多 {limit} 项（当前 {array.Count}）", IssueSeverity.error));

            if (schema["items"] is JsonObject itemSchema)
            {
                for (int i = 0; i < array.Count; i++)
                {
                    if (array[i] == null) continue;
                    ValidateNode(array[i], itemSchema, pointer + "/" + i, path + "/" + i, issues);
                }
            }
        }

        if (schema["allOf"] is JsonArray all)
            foreach (JsonNode? part in all)
                if (part is JsonObject partSchema) ValidateNode(node, partSchema, pointer, path, issues);

        // 条件分支（注册表生成的「哪类单元」规则）：只走命中的那一支。
        if (schema["if"] is JsonObject condition && schema["then"] is JsonObject thenSchema)
        {
            JsonObject branch = Matches(node, condition) ? thenSchema : schema["else"] as JsonObject ?? new JsonObject();
            if (branch.Count > 0) ValidateNode(node, branch, pointer, path, issues);
        }
    }

    private static void ValidateObject(JsonObject obj, JsonObject schema, string pointer, string path,
        List<SchemaIssue> issues)
    {
        if (schema["required"] is JsonArray required)
        {
            foreach (JsonNode? name in required)
            {
                string key = Text(name);
                if (key.Length == 0 || obj.ContainsKey(key)) continue;
                issues.Add(new SchemaIssue($"{pointer}/{Escape(key)}", path, key,
                    $"缺少必填键「{key}」", IssueSeverity.error));
            }
        }

        if (schema["properties"] is JsonObject properties)
        {
            foreach (var pair in properties)
            {
                if (!obj.TryGetPropertyValue(pair.Key, out JsonNode? value) || value == null) continue;
                if (pair.Value is JsonObject propertySchema)
                    ValidateNode(value, propertySchema,
                        $"{pointer}/{Escape(pair.Key)}", $"{path}/{pair.Key}", issues);
            }
        }

        if (schema["additionalProperties"] is JsonValue allowed && allowed.TryGetValue<bool>(out bool ok) && !ok
            && schema["properties"] is JsonObject declared)
        {
            // 「未知」按声明键大小写不敏感判：运行时 Step.In / Out 是 OrdinalIgnoreCase，
            // 「SubAction」能跑，别让 schema 把它报成拼错。
            // 严重度可由 x-unknown 指定：参数 / 输出键的未知最终由 ActionValidator 定性，
            // schema 只负责把指针先给出来（AI 读回执时能立刻定位）。
            IssueSeverity severity =
                schema["x-unknown"] is JsonValue mark && mark.TryGetValue<string>(out string? level)
                && string.Equals(level, "warning", StringComparison.OrdinalIgnoreCase)
                    ? IssueSeverity.warning
                    : IssueSeverity.error;

            foreach (var pair in obj)
            {
                if (declared.Any(item => string.Equals(item.Key, pair.Key, StringComparison.OrdinalIgnoreCase)))
                    continue;
                issues.Add(new SchemaIssue($"{pointer}/{Escape(pair.Key)}", $"{path}/{pair.Key}", pair.Key,
                    $"未知的键「{pair.Key}」", severity));
            }
        }
        else if (schema["additionalProperties"] is JsonObject extraSchema)
        {
            foreach (var pair in obj)
            {
                if (schema["properties"] is JsonObject known && known.ContainsKey(pair.Key)) continue;
                if (pair.Value == null) continue;
                ValidateNode(pair.Value, extraSchema,
                    $"{pointer}/{Escape(pair.Key)}", $"{path}/{pair.Key}", issues);
            }
        }
    }

    /// <summary>只用于 if 判定：结构匹配就算（不收集问题）。</summary>
    private static bool Matches(JsonNode? node, JsonObject schema)
    {
        if (schema["$ref"] is JsonValue reference && reference.TryGetValue<string>(out string? refPath)
            && ResolveRef(refPath) is JsonObject target)
            return Matches(node, target);

        if (schema["type"] is JsonNode typeNode && !MatchesType(node, typeNode)) return false;
        if (schema["const"] is JsonNode constant && node != null && !JsonNode.DeepEquals(constant, node)) return false;
        if (schema["enum"] is JsonArray allowed && node != null
            && !allowed.Any(item => JsonNode.DeepEquals(item, node))) return false;

        if (node is JsonObject obj)
        {
            if (schema["required"] is JsonArray required)
                foreach (JsonNode? name in required)
                    if (!obj.ContainsKey(Text(name))) return false;

            if (schema["properties"] is JsonObject properties)
                foreach (var pair in properties)
                    if (obj.TryGetPropertyValue(pair.Key, out JsonNode? value) && value != null
                        && pair.Value is JsonObject propertySchema && !Matches(value, propertySchema))
                        return false;
        }

        if (schema["allOf"] is JsonArray all)
            foreach (JsonNode? part in all)
                if (part is JsonObject partSchema && !Matches(node, partSchema)) return false;

        return true;
    }

    private static bool MatchesType(JsonNode? node, JsonNode typeNode)
    {
        if (typeNode is JsonArray types)
            return types.Any(item => MatchesType(node, item!));

        string type = Text(typeNode);
        return type switch
        {
            "object" => node is JsonObject,
            "array" => node is JsonArray,
            "string" => node is JsonValue value && value.GetValueKind() == JsonValueKind.String,
            "number" => node is JsonValue number && number.GetValueKind() == JsonValueKind.Number,
            "integer" => node is JsonValue integer && integer.GetValueKind() == JsonValueKind.Number
                         && integer.TryGetValue<decimal>(out decimal d) && d == decimal.Truncate(d),
            "boolean" => node is JsonValue flag && flag.GetValueKind() is JsonValueKind.True or JsonValueKind.False,
            "null" => node == null || (node is JsonValue nil && nil.GetValueKind() == JsonValueKind.Null),
            _ => true,
        };
    }

    private static string DescribeType(JsonNode typeNode) =>
        typeNode is JsonArray types ? string.Join(" / ", types.Select(Text)) : Text(typeNode);

    private static JsonNode? ResolveRef(string reference)
    {
        if (!reference.StartsWith("#/", StringComparison.Ordinal)) return null;
        JsonNode? node = Cached.Value;
        foreach (string token in reference[2..].Split('/'))
        {
            string key = token.Replace("~1", "/").Replace("~0", "~");
            if (node is not JsonObject obj || !obj.TryGetPropertyValue(key, out node)) return null;
        }

        return node;
    }

    private static string Text(JsonNode? node) =>
        node is JsonValue value
            ? value.GetValueKind() == JsonValueKind.String
                ? value.GetValue<string>()
                : value.ToJsonString()
            : "";

    private static string Escape(string token) =>
        token.Replace("~", "~0").Replace("/", "~1");

    private static string KeyOf(string pointer)
    {
        int slash = pointer.LastIndexOf('/');
        return slash < 0 ? "" : pointer[(slash + 1)..].Replace("~1", "/").Replace("~0", "~");
    }
}
