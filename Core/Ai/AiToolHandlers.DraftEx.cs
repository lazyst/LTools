using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LTools.Core.Actions;
using LTools.Core.Apps;
using LTools.Core.Storage;
using LTools.Features;
using LTools.Features.Script;

namespace LTools.Core.Ai;

/// <summary>
/// 草稿的增量写、历史 / 恢复 / 差异 / 导出、采纳预检，以及应用目录查询。
/// </summary>
internal static partial class AiToolHandlers
{
    // ============ 增量写 ============

    /// <summary>一条文本替换：按行整块匹配，缩进算内容，行尾空白忽略。</summary>
    private sealed record TextEdit(string OldText, string NewText, int? LineStart, bool ReplaceAll);

    /// <summary>
    /// 按文本增量改草稿：<c>edits[]</c> 逐条应用，一批全成或全不落盘。
    /// 任一项失败时 <c>revision</c> 不变、<c>applied</c> 为空，<c>failed[]</c> 给逐项原因。
    /// </summary>
    public static Dictionary<string, object?> StagingEdit(string draftId, JsonElement edits,
        string? expectedRevision = null, string? requestId = null)
    {
        if (Recall("ltools_staging_edit", draftId, requestId) is { } replay) return replay;

        var snapshot = DraftStore.Read(draftId);
        if (snapshot.Program == null)
            throw new AiToolException("invalid_program", snapshot.Error ?? "草稿内容不完整，无法改");

        List<TextEdit> ops = ParseEdits(edits);
        bool script = ActionShapes.IsScript(snapshot.Program);
        string current = script
            ? ScriptActionDocument.SourceOf(snapshot.Program, DraftStore.FilesDir(draftId))
            : ProgramText.Write(snapshot.Program);
        var applied = new List<object?>();

        for (int i = 0; i < ops.Count; i++)
        {
            ProgramTextEdit.Result result = ProgramTextEdit.Apply(
                current, ops[i].OldText, ops[i].NewText, ops[i].LineStart, ops[i].ReplaceAll);
            if (!result.Ok) return EditFailed(draftId, snapshot.Revision, requestId, i, result.Code, result.Message);

            if (!script && !ProgramText.TryParse(result.Text, out _, out string? parseError))
                return EditFailed(draftId, snapshot.Revision, requestId, i, "edit_invalid",
                    "改完不是合法动作文本：" + parseError);

            current = result.Text;
            applied.Add(new Dictionary<string, object?> { ["index"] = i, ["lineStart"] = result.LineStart });
        }

        (ActionProgram parsed, string revision) = WriteDraftText(draftId, current, expectedRevision);
        var validation = ActionValidator.Validate(parsed, revision, DraftStore.FilesDir(draftId), draftCheck: true);
        var payload = new Dictionary<string, object?>
        {
            ["draftId"] = draftId,
            ["revision"] = revision,
            ["shape"] = script ? ActionShape.script.ToString() : ActionShapes.Of(parsed).ToString(),
            ["applied"] = applied,
            ["blocking"] = validation.Errors,
            ["warning"] = validation.Warnings,
            ["issues"] = validation.Issues.Take(5).Select(issue => (object?)new Dictionary<string, object?>
            {
                ["path"] = issue.Path,
                ["label"] = issue.Label,
                ["message"] = issue.Message,
                ["severity"] = issue.Severity.ToString(),
            }).ToList(),
        };
        payload["next"] = validation.Errors == 0
            ? Next("ltools_staging_save", "改完没有 error：可直接保存")
            : Next("ltools_staging_edit", "改完还有 error：按 issues 再改一处，别整篇重写");
        RuleAttachments.Attach(payload, "ltools_staging_edit");
        if (requestId != null && requestId.Trim().Length > 0) payload["requestId"] = requestId.Trim();
        Remember("ltools_staging_edit", draftId, requestId, payload);
        return payload;
    }

    /// <summary>失败回执：没有一项落盘，revision 仍是原值。</summary>
    private static Dictionary<string, object?> EditFailed(string draftId, string? revision, string? requestId,
        int index, string code, string message)
    {
        var payload = new Dictionary<string, object?>
        {
            ["ok"] = false,
            ["code"] = "edit_failed",
            ["draftId"] = draftId,
            ["revision"] = revision,
            ["applied"] = new List<object?>(),
            ["failed"] = new List<object?>
            {
                new Dictionary<string, object?>
                {
                    ["index"] = index,
                    ["code"] = code,
                    ["message"] = message,
                },
            },
        };
        payload["next"] = Next("ltools_staging_edit", "这一批没落盘：先 staging_read 重读那几行，再改");
        RuleAttachments.Attach(payload, "ltools_staging_edit");
        if (requestId != null && requestId.Trim().Length > 0) payload["requestId"] = requestId.Trim();
        Remember("ltools_staging_edit", draftId, requestId, payload);
        return payload;
    }

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary><c>edits</c> 数组：每项 <c>oldText</c> / <c>newText?</c> / <c>lineStart?</c> / <c>replaceAll?</c>。</summary>
    private static List<TextEdit> ParseEdits(JsonElement edits)
    {
        if (edits.ValueKind != JsonValueKind.Array)
            throw new AiToolException("invalid_inputs", "edits 必须是数组：[{oldText, newText, lineStart?, replaceAll?}]");

        var ops = new List<TextEdit>();
        int at = 0;
        foreach (JsonElement item in edits.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                throw new AiToolException("invalid_inputs", $"edits[{at}] 不是对象");

            string? old = GetString(item, "oldText");
            if (string.IsNullOrWhiteSpace(old))
                throw new AiToolException("invalid_inputs", $"edits[{at}] 缺少 oldText");

            int? from = null;
            if (item.TryGetProperty("lineStart", out JsonElement line) && line.ValueKind != JsonValueKind.Null)
            {
                if (line.ValueKind != JsonValueKind.Number || !line.TryGetInt32(out int number) || number < 1)
                    throw new AiToolException("invalid_inputs", $"edits[{at}].lineStart 必须是 1 起算的整数");
                from = number;
            }

            bool all = false;
            if (item.TryGetProperty("replaceAll", out JsonElement replace) && replace.ValueKind != JsonValueKind.Null)
            {
                if (replace.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    throw new AiToolException("invalid_inputs", $"edits[{at}].replaceAll 必须是布尔");
                all = replace.GetBoolean();
            }

            if (all && from != null)
                throw new AiToolException("invalid_inputs", $"edits[{at}] 的 lineStart 与 replaceAll 只能给一个");
            ops.Add(new TextEdit(old, GetString(item, "newText") ?? "", from, all));
            at++;
        }

        if (ops.Count == 0) throw new AiToolException("invalid_inputs", "edits 不能为空");
        return ops;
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

        var needsHuman = HumanSteps.Report(snapshot.Program, DraftStore.FilesDir(draftId));
        var runUnits = new List<string>();
        var steps = new List<(Step Step, string Path, string Label, int Depth)>();
        ProgramWalker.CollectSteps(snapshot.Program.Steps, "/steps", "", 1, steps);
        foreach (var (step, _, _, _) in steps)
        {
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
        IReadOnlyList<AppEntry> apps = AppCatalog.Load();
        if (apps.Count == 0)
        {
            try { apps = AppCatalog.Refresh(); }
            catch (Exception ex)
            {
                throw new AiToolException("precondition", "扫描应用目录失败：" + ex.Message);
            }
        }

        return AppsSearchResult(apps, query, limit);
    }

    /// <summary>应用目录查询的纯逻辑：喂入目录列表，返回 name / target（规范启动目标）/ kind / detail。</summary>
    internal static Dictionary<string, object?> AppsSearchResult(IReadOnlyList<AppEntry> apps, string? query, int limit)
    {
        int take = Math.Clamp(limit <= 0 ? 20 : limit, 1, 100);
        var matched = AppSearch.Filter(apps, query, null).Take(take).ToList();
        return new Dictionary<string, object?>
        {
            ["count"] = matched.Count,
            ["total"] = apps.Count,
            ["apps"] = matched.Select(entry => (object?)new Dictionary<string, object?>
            {
                ["name"] = entry.Name,
                ["target"] = entry.LaunchTarget,
                ["kind"] = entry.Kind.ToString(),
                ["detail"] = entry.Detail,
            }).ToList(),
        };
    }
}
