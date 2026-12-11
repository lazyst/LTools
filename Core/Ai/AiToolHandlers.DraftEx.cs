using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LTools.Core.Actions;
using LTools.Core.Apps;
using LTools.Core.Storage;
using LTools.Features;

namespace LTools.Core.Ai;

/// <summary>
/// 草稿的增量写、历史 / 恢复 / 差异 / 导出、采纳预检，以及应用目录查询。
/// </summary>
internal static partial class AiToolHandlers
{
    // ============ 增量写 ============

    public static Dictionary<string, object?> StagingPatch(string draftId, JsonElement patch, string? expectedRevision,
        bool diff = false, string? requestId = null)
    {
        if (Recall("ltools_staging_patch", draftId, requestId) is { } replay) return replay;

        var snapshot = DraftStore.Read(draftId);
        if (snapshot.Program == null)
            throw new AiToolException("invalid_program", snapshot.Error ?? "草稿内容不完整，无法 patch");

        if (patch.ValueKind != JsonValueKind.Array)
            throw new AiToolException("invalid_patch", "patch 必须是操作数组：[{\"op\":\"set\",\"path\":\"…\",\"value\":…}]");

        JsonNode root = JsonNode.Parse(JsonSerializer.Serialize(snapshot.Program, DraftStore.Json))!.AsObject();
        var changed = new List<string>();
        int index = 0;

        foreach (JsonElement operation in patch.EnumerateArray())
        {
            index++;
            if (operation.ValueKind != JsonValueKind.Object)
                throw new AiToolException("invalid_patch", $"第 {index} 个操作不是对象");

            string op = GetString(operation, "op")?.Trim().ToLowerInvariant() ?? "";
            string path = GetString(operation, "path") ?? "";
            ValidatePointer(path, index);

            switch (op)
            {
                case "set":
                case "add":
                    if (!operation.TryGetProperty("value", out JsonElement value))
                        throw new AiToolException("invalid_patch", $"第 {index} 个操作缺少 value");
                    ApplySet(root, Tokens(path), JsonNode.Parse(value.GetRawText()), add: op == "add", index);
                    changed.Add(path);
                    break;

                case "remove":
                    ApplyRemove(root, Tokens(path), index);
                    changed.Add(path);
                    break;

                case "move":
                {
                    string from = GetString(operation, "from") ?? "";
                    ValidatePointer(from, index);
                    JsonNode? moved = Get(root, Tokens(from));
                    if (moved == null) throw new AiToolException("invalid_patch", $"第 {index} 个操作：from 路径不存在：{from}");
                    JsonNode clone = moved.DeepClone();
                    ApplyRemove(root, Tokens(from), index);
                    ApplySet(root, Tokens(path), clone, add: true, index);
                    changed.Add(path);
                    break;
                }

                default:
                    throw new AiToolException("invalid_patch", $"第 {index} 个操作的 op 不认识：{op}（set/add/remove/move）");
            }
        }

        ActionProgram parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<ActionProgram>(root.ToJsonString(), DraftStore.Json)
                     ?? throw new AiToolException("invalid_program", "patch 后的 program 解析结果为空");
        }
        catch (JsonException ex)
        {
            throw new AiToolException("invalid_program", "patch 后的 program 解析失败：" + ex.Message);
        }

        string revision = DraftStore.WriteProgram(draftId, parsed, expectedRevision);
        var validation = ActionValidator.Validate(parsed, revision, DraftStore.FilesDir(draftId), draftCheck: true);
        var payload = new Dictionary<string, object?>
        {
            ["draftId"] = draftId,
            ["revision"] = revision,
            ["changed"] = changed,
            ["blocking"] = validation.Errors,
            ["warning"] = validation.Warnings,
            ["issues"] = validation.Issues.Take(5).Select(issue =>
            {
                var row = new Dictionary<string, object?>
                {
                    ["path"] = issue.Path,
                    ["label"] = issue.Label,
                    ["message"] = issue.Message,
                    ["severity"] = issue.Severity.ToString(),
                };
                if (IssueFix(issue, root) is { } fix) row["fix"] = fix;
                return (object?)row;
            }).ToList(),
        };
        bool clean = validation.Errors == 0;
        if (clean) payload["checkToken"] = CheckTokenOf(revision);
        payload["pipeline"] = clean ? Pipeline("checked", "save", "check") : Pipeline("written", "patch");
        if (diff) payload["diff"] = ProgramDiff.Describe(snapshot.Program, parsed);
        if (requestId != null && requestId.Trim().Length > 0) payload["requestId"] = requestId.Trim();
        Remember("ltools_staging_patch", draftId, requestId, payload);
        return payload;
    }

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static void ValidatePointer(string path, int index)
    {
        if (string.IsNullOrEmpty(path) || path[0] != '/')
            throw new AiToolException("invalid_patch", $"第 {index} 个操作的 path 必须以 / 开头：{path}");
    }

    private static List<string> Tokens(string pointer) =>
        pointer.TrimStart('/').Split('/', StringSplitOptions.None)
            .Select(token => token.Replace("~1", "/").Replace("~0", "~"))
            .ToList();

    private static JsonNode? Get(JsonNode root, IReadOnlyList<string> tokens)
    {
        JsonNode? node = root;
        foreach (string token in tokens)
        {
            if (node == null) return null;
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

    private static void ApplySet(JsonNode root, IReadOnlyList<string> tokens, JsonNode? value, bool add, int index)
    {
        if (tokens.Count == 0)
            throw new AiToolException("invalid_patch", $"第 {index} 个操作不能替换整份 program，改具体字段");

        JsonNode? parent = Get(root, tokens.Take(tokens.Count - 1).ToList());
        string last = tokens[^1];
        if (parent is JsonObject obj)
        {
            if (!add && !obj.ContainsKey(last))
                throw new AiToolException("invalid_patch", $"第 {index} 个操作：path 不存在：{string.Join('/', tokens)}");
            obj[last] = value?.DeepClone();
        }
        else if (parent is JsonArray array)
        {
            if (add && last == "-")
            {
                array.Add(value?.DeepClone());
                return;
            }

            if (!int.TryParse(last, out int at) || at < 0)
                throw new AiToolException("invalid_patch", $"第 {index} 个操作：数组下标不合法：{last}");

            if (add)
            {
                if (at > array.Count) throw new AiToolException("invalid_patch", $"第 {index} 个操作：数组越界：{at}");
                array.Insert(at, value?.DeepClone());
            }
            else
            {
                if (at >= array.Count) throw new AiToolException("invalid_patch", $"第 {index} 个操作：数组越界：{at}");
                array[at] = value?.DeepClone();
            }
        }
        else
        {
            throw new AiToolException("invalid_patch", $"第 {index} 个操作：父路径不存在：{string.Join('/', tokens)}");
        }
    }

    private static void ApplyRemove(JsonNode root, IReadOnlyList<string> tokens, int index)
    {
        if (tokens.Count == 0)
            throw new AiToolException("invalid_patch", $"第 {index} 个操作不能删除整份 program");

        JsonNode? parent = Get(root, tokens.Take(tokens.Count - 1).ToList());
        string last = tokens[^1];
        if (parent is JsonObject obj)
        {
            if (!obj.Remove(last))
                throw new AiToolException("invalid_patch", $"第 {index} 个操作：path 不存在：{string.Join('/', tokens)}");
        }
        else if (parent is JsonArray array)
        {
            if (!int.TryParse(last, out int at) || at < 0 || at >= array.Count)
                throw new AiToolException("invalid_patch", $"第 {index} 个操作：数组下标不合法：{last}");
            array.RemoveAt(at);
        }
        else
        {
            throw new AiToolException("invalid_patch", $"第 {index} 个操作：父路径不存在：{string.Join('/', tokens)}");
        }
    }

    // ============ 历史 / 恢复 / 差异 / 导出 ============

    public static Dictionary<string, object?> StagingHistory(string draftId)
    {
        var snapshot = DraftStore.Read(draftId);
        string dir = DraftStore.HistoryDir(snapshot.Meta.Id);
        var rows = new List<object>();
        if (Directory.Exists(dir))
        {
            foreach (string item in Directory.EnumerateDirectories(dir)
                         .OrderByDescending(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase))
            {
                string name = Path.GetFileName(item);
                string programPath = Path.Combine(item, "program.json");
                string revision = File.Exists(programPath) ? HashFile(programPath) : "";
                bool isSaved = string.Equals(name, snapshot.Meta.SavedSnapshot, StringComparison.OrdinalIgnoreCase);
                rows.Add(new Dictionary<string, object?>
                {
                    ["snapshot"] = name,
                    ["savedAt"] = ParseSavedAt(name),
                    ["programRevision"] = revision,
                    ["summary"] = isSaved ? snapshot.Meta.Summary : null,
                    ["isSaved"] = isSaved,
                });
            }
        }

        return new Dictionary<string, object?>
        {
            ["draftId"] = draftId,
            ["savedRevision"] = snapshot.Meta.SavedRevision,
            ["savedSnapshot"] = snapshot.Meta.SavedSnapshot,
            ["history"] = rows,
        };
    }

    private static string ParseSavedAt(string name)
    {
        // 目录名：yyyyMMdd-HHmmss-<rev>
        if (name.Length >= 15 && DateTime.TryParseExact(name[..15], "yyyyMMdd-HHmmss",
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None,
                out DateTime at))
            return at.ToString("o");
        return name;
    }

    public static Dictionary<string, object?> StagingRestore(string draftId, string snapshotName, string? expectedRevision)
    {
        var snapshot = DraftStore.Read(draftId);
        string name = (snapshotName ?? "").Trim();
        if (name.Length == 0 || name.IndexOfAny(new[] { '/', '\\', ':' }) >= 0 || name.Contains("..", StringComparison.Ordinal))
            throw new AiToolException("invalid_inputs", "snapshot 只能是 staging_history 返回的快照名");

        string dir = Path.Combine(DraftStore.HistoryDir(snapshot.Meta.Id), name);
        if (!Directory.Exists(dir))
            throw new AiToolException("not_found", $"快照不存在：{name}");

        string? current = DraftStore.ComputeRevision(snapshot.Meta.Id);
        if (!string.IsNullOrWhiteSpace(expectedRevision) && current != null &&
            !string.Equals(expectedRevision.Trim(), current, StringComparison.OrdinalIgnoreCase))
            throw new DraftConflictException("草稿内容已被改动（期望的 revision 与当前不一致），先重新读取");

        string sourceProgram = Path.Combine(dir, "program.json");
        if (!File.Exists(sourceProgram))
            throw new AiToolException("not_found", $"快照缺少 program.json：{name}");
        File.Copy(sourceProgram, DraftStore.ProgramPath(snapshot.Meta.Id), overwrite: true);

        string filesDir = DraftStore.FilesDir(snapshot.Meta.Id);
        if (Directory.Exists(filesDir)) Directory.Delete(filesDir, recursive: true);
        string sourceFiles = Path.Combine(dir, "files");
        if (Directory.Exists(sourceFiles)) CopyDir(sourceFiles, filesDir);
        else Directory.CreateDirectory(filesDir);

        return new Dictionary<string, object?>
        {
            ["draftId"] = draftId,
            ["restoredFrom"] = name,
            ["revision"] = DraftStore.ComputeRevision(snapshot.Meta.Id),
        };
    }

    public static Dictionary<string, object?> StagingDiff(string draftId, string? against)
    {
        var snapshot = DraftStore.Read(draftId);
        string mode = (against ?? "saved").Trim().ToLowerInvariant();
        ActionProgram? reference = null;
        string label = mode;

        if (mode == "source")
        {
            (reference, label) = SourceProgram(snapshot);
        }
        else if (mode == "saved")
        {
            var saved = ReadSavedProgram(snapshot);
            reference = saved?.Program;
            label = "saved";
        }
        else
        {
            throw new AiToolException("invalid_inputs", "against 只能是 saved 或 source");
        }

        if (reference == null)
            return new Dictionary<string, object?>
            {
                ["draftId"] = draftId,
                ["against"] = label,
                ["available"] = false,
                ["message"] = mode == "saved" ? "还没有保存版本" : "这个草稿不是从正式动作 / 子动作复制的",
            };

        return new Dictionary<string, object?>
        {
            ["draftId"] = draftId,
            ["against"] = label,
            ["available"] = true,
            ["diff"] = ProgramDiff.Describe(reference, snapshot.Program),
        };
    }

    private static ActionProgram ToProgram(SubActionDef def)
    {
        var program = new ActionProgram { Name = def.Name ?? "", Description = def.Description ?? "" };
        foreach (VariableDef variable in def.Variables) program.Variables.Add(variable.Clone());
        foreach (Step step in def.Steps) program.Steps.Add(step.Clone());
        return program;
    }

    public static Dictionary<string, object?> StagingExport(string draftId)
    {
        var snapshot = DraftStore.Read(draftId);
        if (snapshot.Program == null)
            throw new AiToolException("invalid_program", snapshot.Error ?? "草稿内容不完整，无法导出");

        string exportDir = Path.Combine(snapshot.Directory, "exports");
        Directory.CreateDirectory(exportDir);
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        string zipPath = Path.Combine(exportDir, $"draft-{stamp}.zip");
        int entries = 0;
        long bytes = 0;

        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            string programPath = DraftStore.ProgramPath(snapshot.Meta.Id);
            zip.CreateEntryFromFile(programPath, "program.json");
            entries++;

            string filesDir = DraftStore.FilesDir(snapshot.Meta.Id);
            if (Directory.Exists(filesDir))
            {
                foreach (string file in Directory.EnumerateFiles(filesDir, "*", SearchOption.AllDirectories))
                {
                    string relative = Path.GetRelativePath(filesDir, file).Replace('\\', '/');
                    zip.CreateEntryFromFile(file, "files/" + relative);
                    entries++;
                    bytes += new FileInfo(file).Length;
                }
            }

            var meta = new JsonObject
            {
                ["draftId"] = snapshot.Meta.Id,
                ["title"] = snapshot.Meta.Title ?? "",
                ["kind"] = snapshot.Meta.Kind.ToString(),
                ["revision"] = snapshot.Revision ?? "",
                ["exportedAt"] = DateTime.UtcNow.ToString("o"),
            };
            ZipArchiveEntry entry = zip.CreateEntry("draft.json");
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            writer.Write(meta.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            entries++;
        }

        return new Dictionary<string, object?>
        {
            ["draftId"] = draftId,
            ["path"] = zipPath,
            ["entries"] = entries,
            ["fileBytes"] = bytes,
            ["bytes"] = new FileInfo(zipPath).Length,
        };
    }

    public static Dictionary<string, object?> StagingAdoptionPreview(string draftId)
    {
        var snapshot = DraftStore.Read(draftId);
        if (snapshot.Program == null)
            return new Dictionary<string, object?>
            {
                ["draftId"] = draftId,
                ["canAdopt"] = false,
                ["blocking"] = 1,
                ["issues"] = new List<object> { new Dictionary<string, object?> { ["message"] = snapshot.Error ?? "草稿内容不完整" } },
            };

        var validation = snapshot.Meta.Kind == DraftKind.subaction
            ? SubActionDraftRunner.Check(snapshot)
            : ActionValidator.Validate(snapshot.Program, snapshot.Revision, DraftStore.FilesDir(draftId), draftCheck: true);
        var issues = validation.Issues.ToList();
        if (snapshot.Meta.Kind == DraftKind.action)
            issues.AddRange(DraftStore.ValidateAssets(draftId));

        var needsHuman = new List<object>();
        var runUnits = new List<string>();
        var steps = new List<(Step Step, string Path, string Label, int Depth)>();
        ProgramWalker.CollectSteps(snapshot.Program.Steps, "/steps", "", 1, steps);
        foreach (var (step, path, label, _) in steps)
        {
            if (HumanSteps.IsHuman(step))
                needsHuman.Add(new Dictionary<string, object?> { ["path"] = path, ["label"] = label, ["unit"] = step.Unit });
            if (step.Unit is "run.start" or "run.wait" or "run.stop" && !runUnits.Contains(step.Unit))
                runUnits.Add(step.Unit);
        }

        var duplicateIds = snapshot.Program.SubActions
            .Select(sub => (sub.Id ?? "").Trim())
            .Where(id => id.Length > 0)
            .GroupBy(id => id, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToList();

        var scripts = snapshot.Files
            .Where(file => file.Name.EndsWith(".py", StringComparison.OrdinalIgnoreCase)
                           || file.Name.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase)
                           || file.Name.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                           || file.Name.EndsWith(".csx", StringComparison.OrdinalIgnoreCase)
                           || file.Name.EndsWith(".ahk", StringComparison.OrdinalIgnoreCase)
                           || file.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            .Select(file => file.Name)
            .ToList();

        return new Dictionary<string, object?>
        {
            ["draftId"] = draftId,
            ["canAdopt"] = validation.Ok && duplicateIds.Count == 0,
            ["blocking"] = issues.Count(issue => issue.Severity == IssueSeverity.error),
            ["warning"] = issues.Count(issue => issue.Severity == IssueSeverity.warning),
            ["issues"] = issues.Take(30).Select(issue => (object?)new Dictionary<string, object?>
            {
                ["path"] = issue.Path,
                ["label"] = issue.Label,
                ["message"] = issue.Message,
                ["severity"] = issue.Severity.ToString(),
            }).ToList(),
            ["needsHuman"] = needsHuman,
            ["runUnits"] = runUnits,
            ["duplicateIds"] = duplicateIds,
            ["scripts"] = scripts,
            ["files"] = snapshot.Files.Select(file => (object?)new Dictionary<string, object?>
            {
                ["name"] = file.Name,
                ["bytes"] = file.Bytes,
            }).ToList(),
        };
    }

    private static string HashFile(string path)
    {
        byte[] hash = System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path));
        return Convert.ToHexString(hash)[..16].ToLowerInvariant();
    }

    private static void CopyDir(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string file in Directory.EnumerateFiles(source))
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: true);
        foreach (string dir in Directory.EnumerateDirectories(source))
            CopyDir(dir, Path.Combine(destination, Path.GetFileName(dir)));
    }

    // ============ 应用目录 ============

    public static Dictionary<string, object?> AppsSearch(string? query, int limit)
    {
        limit = Math.Clamp(limit <= 0 ? 20 : limit, 1, 100);
        IReadOnlyList<AppEntry> apps = AppCatalog.Load();
        if (apps.Count == 0)
        {
            try { apps = AppCatalog.Refresh(); }
            catch (Exception ex)
            {
                throw new AiToolException("precondition", "扫描应用目录失败：" + ex.Message);
            }
        }

        var matched = AppSearch.Filter(apps, query, null).Take(limit).ToList();
        return new Dictionary<string, object?>
        {
            ["count"] = matched.Count,
            ["total"] = apps.Count,
            ["apps"] = matched.Select(entry => (object?)new Dictionary<string, object?>
            {
                ["name"] = entry.Name,
                ["target"] = entry.Target,
                ["kind"] = entry.Kind.ToString(),
                ["detail"] = entry.Detail,
            }).ToList(),
        };
    }
}
