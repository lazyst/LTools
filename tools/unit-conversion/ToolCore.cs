using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using LTools.Config;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Ai;
using LTools.Features;

namespace LTools.UnitConversion;

internal sealed class ToolOptions
{
    public string Root { get; set; } = "";
    public bool DryRun { get; set; }
    public string? ReportPath { get; set; }
    public string? MappingPath { get; set; }
    public bool IncludeSamples { get; set; }
    public bool Yes { get; set; }
}

internal sealed class ToolResult
{
    public int ExitCode { get; init; }
    public ConversionReport? Report { get; init; }
    public string? Error { get; init; }
}

internal sealed class ToolException : Exception
{
    public ToolException(string message) : base(message) { }
}

internal static class ToolCore
{
    private static readonly string[] ExcludedDirs =
    {
        "backups", "cache", "logs", "trash", "state", "resources", "icons", "ai", "api",
        "ui-host", "share", "ocr-models", "app", ".git", "node_modules", "bin", "obj",
    };

    private static readonly JsonSerializerOptions NodeWriteJson = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private sealed class PendingWrite
    {
        public string RelPath { get; init; } = "";
        public string FullPath { get; init; } = "";
        public byte[] OriginalBytes { get; init; } = Array.Empty<byte>();
        public byte[] NewBytes { get; init; } = Array.Empty<byte>();
    }

    /// <summary>
    /// 让校验按目标数据根解析外部子动作（<c>sub.run</c> / <c>ui.xaml</c> 的 sub: 与 tickAction），
    /// 而不是按工具进程自己的 <see cref="AppPaths.DataRoot"/>。子动作定义先只读复制到临时目录再交给
    /// <see cref="SubActionStore"/>，避免它隔离坏文件时改写目标根（dry-run 必须零写盘）。
    /// </summary>
    private sealed class ValidationDataRootScope : IDisposable
    {
        private readonly IDisposable _dataRoot;
        private readonly string _tempSubActions;
        private IDisposable? _subActions;
        private bool _disposed;

        private ValidationDataRootScope(string dataRoot)
        {
            _dataRoot = AppPaths.UseDataRootForTests(dataRoot);
            _tempSubActions = Path.Combine(Path.GetTempPath(), "ltools-unit-conversion-subactions-",
                Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(_tempSubActions);
                string source = Path.Combine(dataRoot, "subactions");
                if (Directory.Exists(source))
                {
                    foreach (string file in Directory.EnumerateFiles(source, "*.json", SearchOption.TopDirectoryOnly))
                        File.Copy(file, Path.Combine(_tempSubActions, Path.GetFileName(file)), overwrite: true);
                }
                _subActions = SubActionStore.UseDirectoryForTests(_tempSubActions);
            }
            catch
            {
                try { Directory.Delete(_tempSubActions, recursive: true); } catch { /* 清理失败不掩盖原异常 */ }
                _dataRoot.Dispose();
                throw;
            }
        }

        public static ValidationDataRootScope? Enter(string root)
        {
            string? dataRoot = FindDataRoot(root);
            return dataRoot == null ? null : new ValidationDataRootScope(dataRoot);
        }

        private static string? FindDataRoot(string root)
        {
            if (LooksLikeDataRoot(root)) return root;

            // --root 是单个动作目录（<数据根>/actions/<id>）时，按目录结构回到真正的数据根。
            string? actionsDir = Path.GetDirectoryName(root);
            if (actionsDir != null &&
                Path.GetFileName(actionsDir).Equals("actions", StringComparison.OrdinalIgnoreCase))
            {
                string? candidate = Path.GetDirectoryName(actionsDir);
                if (!string.IsNullOrEmpty(candidate) && LooksLikeDataRoot(candidate))
                    return candidate;
            }
            return null;
        }

        private static bool LooksLikeDataRoot(string dir) =>
            Directory.Exists(Path.Combine(dir, "actions")) ||
            Directory.Exists(Path.Combine(dir, "subactions")) ||
            Directory.Exists(Path.Combine(dir, "staging"));

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _subActions?.Dispose();
            _dataRoot.Dispose();
            try { Directory.Delete(_tempSubActions, recursive: true); } catch { /* 临时目录清理失败忽略 */ }
        }
    }

    private sealed class FileContext
    {
        public required ConversionReport Total { get; init; }
        public required MappingFile Mapping { get; init; }
        public required bool DryRun { get; init; }
        public string RelFile { get; init; } = "";
        public FileReport Entry { get; init; } = new();
        public bool Changed { get; set; }
        public int Scanned { get; set; }
        public int Converted { get; set; }
        public HashSet<string> SkippedUnits { get; } = new(StringComparer.OrdinalIgnoreCase);

        public void AddManual(string path, string unit, string issue, string suggestion) =>
            Total.Manual.Add(new ManualItem
            {
                File = RelFile,
                Path = path,
                Unit = unit,
                Issue = issue,
                Suggestion = suggestion,
            });

        public void AddIssue(string path, string kind, string message) =>
            Total.Issues.Add(new IssueItem
            {
                File = RelFile,
                Path = path,
                Kind = kind,
                Message = message,
            });

        public void AddSkipped(string path, string unit)
        {
            SkippedUnits.Add(unit);
            Total.Skipped.Add(new SkippedItem
            {
                File = RelFile,
                Path = path,
                Unit = unit,
                Reason = "unknown_unit",
            });
        }
    }

    public static ToolResult Run(ToolOptions options)
    {
        MappingFile mapping;
        try
        {
            mapping = MappingFile.Load(options.MappingPath);
        }
        catch (Exception ex) when (ex is MappingException or IOException or UnauthorizedAccessException)
        {
            return new ToolResult { ExitCode = 1, Error = ex.Message };
        }

        string root;
        try
        {
            if (string.IsNullOrWhiteSpace(options.Root))
                throw new ToolException("缺少 --root <目录>");
            root = Path.GetFullPath(options.Root);
            if (!Directory.Exists(root))
                throw new ToolException($"目录不存在：{root}");
        }
        catch (Exception ex) when (ex is ToolException or IOException or UnauthorizedAccessException)
        {
            return new ToolResult { ExitCode = 1, Error = ex.Message };
        }

        var report = new ConversionReport
        {
            Mode = options.DryRun ? "dry-run" : "convert",
            StartedAt = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
            MappingHash = mapping.Hash,
        };

        var pending = new Dictionary<string, PendingWrite>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using ValidationDataRootScope? validationScope = ValidationDataRootScope.Enter(root);
            List<ScanTarget> targets = CollectTargets(root, options.IncludeSamples);
            foreach (ScanTarget target in targets)
                ConvertTarget(root, target, mapping, options.DryRun, report, pending);

            if (!options.DryRun && pending.Count > 0)
            {
                if (!options.Yes && !Confirm(report, pending.Count))
                    return new ToolResult
                    {
                        ExitCode = 1,
                        Report = report,
                        Error = "用户取消：未写入任何文件",
                    };

                string backupRel = CreateBackup(root, pending.Values.ToList(), mapping.Hash);
                report.BackupDir = backupRel;

                foreach (PendingWrite write in pending.Values.OrderBy(p => p.RelPath, StringComparer.Ordinal))
                {
                    try
                    {
                        WriteAtomic(write.FullPath, write.NewBytes);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        report.Status = "partial";
                        report.Issues.Add(new IssueItem
                        {
                            File = write.RelPath,
                            Path = "",
                            Kind = "write_failed",
                            Message = $"写入失败：{ex.Message}",
                        });
                        return new ToolResult { ExitCode = 1, Report = report, Error = $"写入失败：{write.RelPath}：{ex.Message}" };
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(options.ReportPath) || !options.DryRun)
            {
                string reportPath = string.IsNullOrWhiteSpace(options.ReportPath)
                    ? Path.Combine(root, "unit-conversion-report.json")
                    : Path.GetFullPath(options.ReportPath);
                string? dir = Path.GetDirectoryName(reportPath);
                if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
                WriteAtomic(reportPath, Encoding.UTF8.GetBytes(ToolInfo.SerializeReport(report)));
            }

            int exit = report.Manual.Count > 0 || report.Issues.Count > 0 ? 2 : 0;
            return new ToolResult { ExitCode = exit, Report = report };
        }
        catch (Exception ex) when (ex is ToolException or IOException or UnauthorizedAccessException or JsonException)
        {
            return new ToolResult { ExitCode = 1, Report = report, Error = ex.Message };
        }
    }

    private static bool Confirm(ConversionReport report, int files)
    {
        Console.Error.WriteLine($"将改写 {files} 个文件、{report.Converted} 个步骤；manual={report.Manual.Count} issues={report.Issues.Count}");
        Console.Error.Write("继续？[y/N] ");
        string? answer = Console.ReadLine();
        return answer != null && (answer.Trim().Equals("y", StringComparison.OrdinalIgnoreCase) ||
                                  answer.Trim().Equals("yes", StringComparison.OrdinalIgnoreCase));
    }

    private enum TargetKind
    {
        ActionFile,
        SubActionFile,
        ProgramFile,
        Package,
        ExampleFile,
    }

    private sealed record ScanTarget(TargetKind Kind, string FullPath, string RelPath);

    private static List<ScanTarget> CollectTargets(string root, bool includeSamples)
    {
        var targets = new List<ScanTarget>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(TargetKind kind, string fullPath)
        {
            string full = Path.GetFullPath(fullPath);
            string rel = Path.GetRelativePath(root, full).Replace('\\', '/');
            if (!seen.Add(rel)) return;
            targets.Add(new ScanTarget(kind, full, rel));
        }

        // 1. actions/<id>/action.json（以及 root 本身就是一个动作目录）
        string actionsDir = Path.Combine(root, "actions");
        if (Directory.Exists(actionsDir))
        {
            foreach (string dir in Directory.EnumerateDirectories(actionsDir)
                         .OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase))
            {
                string file = Path.Combine(dir, "action.json");
                if (File.Exists(file)) Add(TargetKind.ActionFile, file);
            }
        }
        if (File.Exists(Path.Combine(root, "action.json")))
            Add(TargetKind.ActionFile, Path.Combine(root, "action.json"));

        // 2. subactions/*.json
        string subDir = Path.Combine(root, "subactions");
        if (Directory.Exists(subDir))
        {
            foreach (string file in Directory.EnumerateFiles(subDir, "*.json", SearchOption.TopDirectoryOnly)
                         .OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase))
                Add(TargetKind.SubActionFile, file);
        }

        // 3. staging/<id>/program.json
        string stagingDir = Path.Combine(root, "staging");
        if (Directory.Exists(stagingDir))
        {
            foreach (string dir in Directory.EnumerateDirectories(stagingDir)
                         .OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase))
            {
                string file = Path.Combine(dir, "program.json");
                if (File.Exists(file)) Add(TargetKind.ProgramFile, file);
            }
        }

        // 4. .ltact / .ltag 动作包（排除备份 / 缓存 / 历史等目录）
        foreach (string file in EnumeratePackageFiles(root, includeSamples)
                     .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
            Add(TargetKind.Package, file);

        // 5. 仓库样例（--include-samples）
        if (includeSamples)
        {
            string samplesDir = Path.Combine(root, "docs", "samples");
            if (Directory.Exists(samplesDir))
            {
                foreach (string file in Directory.EnumerateFiles(samplesDir, "action.json", SearchOption.AllDirectories)
                             .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
                    Add(TargetKind.ActionFile, file);
            }
            string example = Path.Combine(root, "LTools.example.json");
            if (File.Exists(example)) Add(TargetKind.ExampleFile, example);
        }

        return targets;
    }

    private static IEnumerable<string> EnumeratePackageFiles(string dir, bool includeSamples)
    {
        bool repoRoot = Directory.Exists(Path.Combine(dir, "docs")) ||
                        File.Exists(Path.Combine(dir, "LTools.csproj"));
        foreach (string entry in Directory.EnumerateFileSystemEntries(dir))
        {
            string name = Path.GetFileName(entry);
            if (Directory.Exists(entry))
            {
                if (ExcludedDirs.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                if (!includeSamples && repoRoot && name.Equals("docs", StringComparison.OrdinalIgnoreCase)) continue;
                foreach (string nested in EnumeratePackageFiles(entry, includeSamples)) yield return nested;
            }
            else if (name.EndsWith(".ltact", StringComparison.OrdinalIgnoreCase) ||
                     name.EndsWith(".ltag", StringComparison.OrdinalIgnoreCase))
            {
                yield return entry;
            }
        }
    }

    private static void ConvertTarget(string root, ScanTarget target, MappingFile mapping, bool dryRun,
        ConversionReport report, Dictionary<string, PendingWrite> pending)
    {
        switch (target.Kind)
        {
            case TargetKind.ActionFile:
                ConvertActionFile(target.FullPath, target.RelPath, mapping, dryRun, report, pending);
                return;
            case TargetKind.SubActionFile:
                ConvertSubActionFile(target.FullPath, target.RelPath, mapping, dryRun, report, pending);
                return;
            case TargetKind.ProgramFile:
                ConvertProgramFile(target.FullPath, target.RelPath, mapping, dryRun, report, pending);
                return;
            case TargetKind.Package:
                ConvertPackage(target.FullPath, target.RelPath, mapping, dryRun, report, pending);
                return;
            case TargetKind.ExampleFile:
                ConvertExampleFile(target.FullPath, target.RelPath, mapping, dryRun, report, pending);
                return;
        }
    }

    private static void ConvertActionFile(string fullPath, string relPath, MappingFile mapping, bool dryRun,
        ConversionReport report, Dictionary<string, PendingWrite> pending)
    {
        byte[] original = File.ReadAllBytes(fullPath);
        string text = Encoding.UTF8.GetString(original);
        ActionDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<ActionDto>(text, ConfigBundle.Options);
        }
        catch (JsonException ex)
        {
            throw new ToolException($"解析失败：{relPath}：{ex.Message}");
        }

        if (dto?.Program == null) return;
        var ctx = new FileContext
        {
            Total = report,
            Mapping = mapping,
            DryRun = dryRun,
            RelFile = relPath,
            Entry = new FileReport { File = relPath },
        };
        int manualBefore = report.Manual.Count;
        int issueBefore = report.Issues.Count;
        bool changed = ConvertProgram(dto.Program, ctx, "steps");
        if (ctx.Scanned == 0 && !changed)
        {
            // 没有步骤也记一条 unchanged，便于核对扫描清单。
            report.Files.Add(ctx.Entry);
            return;
        }

        if (report.Manual.Count == manualBefore && report.Issues.Count == issueBefore)
            ValidateIfClean(dto.Program, ctx, originalTextStart: null, subAction: null);
        if (changed)
        {
            byte[] newBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(dto, ConfigBundle.Options));
            AddPending(pending, relPath, fullPath, original, newBytes);
            ctx.Entry.Status = dryRun ? "would-convert" : "converted";
        }
        report.Files.Add(ctx.Entry);
    }

    private static void ConvertSubActionFile(string fullPath, string relPath, MappingFile mapping, bool dryRun,
        ConversionReport report, Dictionary<string, PendingWrite> pending)
    {
        byte[] original = File.ReadAllBytes(fullPath);
        SubActionDef? def;
        try
        {
            def = JsonSerializer.Deserialize<SubActionDef>(Encoding.UTF8.GetString(original), SubActionStore.JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new ToolException($"解析失败：{relPath}：{ex.Message}");
        }
        if (def == null) return;

        var ctx = new FileContext
        {
            Total = report,
            Mapping = mapping,
            DryRun = dryRun,
            RelFile = relPath,
            Entry = new FileReport { File = relPath },
        };
        int manualBefore = report.Manual.Count;
        int issueBefore = report.Issues.Count;
        bool changed = ConvertSteps(def.Steps, "steps", ctx);
        if (report.Manual.Count == manualBefore && report.Issues.Count == issueBefore)
            ValidateIfClean(null, ctx, originalTextStart: null, subAction: def);
        if (changed)
        {
            byte[] newBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(def, SubActionStore.JsonOptions));
            AddPending(pending, relPath, fullPath, original, newBytes);
            ctx.Entry.Status = dryRun ? "would-convert" : "converted";
        }
        report.Files.Add(ctx.Entry);
    }

    private static void ConvertProgramFile(string fullPath, string relPath, MappingFile mapping, bool dryRun,
        ConversionReport report, Dictionary<string, PendingWrite> pending)
    {
        byte[] original = File.ReadAllBytes(fullPath);
        ActionProgram? program;
        try
        {
            program = JsonSerializer.Deserialize<ActionProgram>(Encoding.UTF8.GetString(original), DraftStore.Json);
        }
        catch (JsonException ex)
        {
            throw new ToolException($"解析失败：{relPath}：{ex.Message}");
        }
        if (program == null) return;

        var ctx = new FileContext
        {
            Total = report,
            Mapping = mapping,
            DryRun = dryRun,
            RelFile = relPath,
            Entry = new FileReport { File = relPath },
        };
        int manualBefore = report.Manual.Count;
        int issueBefore = report.Issues.Count;
        bool changed = ConvertProgram(program, ctx, "steps");
        if (report.Manual.Count == manualBefore && report.Issues.Count == issueBefore)
            ValidateIfClean(program, ctx, originalTextStart: null, subAction: null);
        if (changed)
        {
            byte[] newBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(program, DraftStore.Json));
            AddPending(pending, relPath, fullPath, original, newBytes);
            ctx.Entry.Status = dryRun ? "would-convert" : "converted";
        }
        report.Files.Add(ctx.Entry);
    }

    private static void ConvertExampleFile(string fullPath, string relPath, MappingFile mapping, bool dryRun,
        ConversionReport report, Dictionary<string, PendingWrite> pending)
    {
        byte[] original = File.ReadAllBytes(fullPath);
        JsonNode? rootNode;
        try
        {
            rootNode = JsonNode.Parse(Encoding.UTF8.GetString(original));
        }
        catch (JsonException ex)
        {
            throw new ToolException($"解析失败：{relPath}：{ex.Message}");
        }
        if (rootNode is not JsonObject root || root["Actions"] is not JsonArray actions) return;

        var ctx = new FileContext
        {
            Total = report,
            Mapping = mapping,
            DryRun = dryRun,
            RelFile = relPath,
            Entry = new FileReport { File = relPath },
        };
        bool changed = false;
        for (int i = 0; i < actions.Count; i++)
        {
            if (actions[i] is not JsonObject actionNode) continue;
            ActionDto? dto;
            try
            {
                dto = JsonSerializer.Deserialize<ActionDto>(actionNode.ToJsonString(), ConfigBundle.Options);
            }
            catch (JsonException ex)
            {
                throw new ToolException($"解析失败：{relPath} Actions[{i}]：{ex.Message}");
            }
            if (dto?.Program == null) continue;
            int manualBefore = report.Manual.Count;
            int issueBefore = report.Issues.Count;
            bool actionChanged = ConvertProgram(dto.Program, ctx, $"Actions[{i}]/steps");
            if (actionChanged)
            {
                changed = true;
                if (report.Manual.Count == manualBefore && report.Issues.Count == issueBefore)
                    ValidateProgram(dto.Program, ctx);
                actions[i] = JsonNode.Parse(JsonSerializer.Serialize(dto, ConfigBundle.Options));
            }
        }
        if (changed)
        {
            byte[] newBytes = Encoding.UTF8.GetBytes(root.ToJsonString(NodeWriteJson));
            AddPending(pending, relPath, fullPath, original, newBytes);
            ctx.Entry.Status = dryRun ? "would-convert" : "converted";
        }
        report.Files.Add(ctx.Entry);
    }

    private static void ConvertPackage(string fullPath, string relPath, MappingFile mapping, bool dryRun,
        ConversionReport report, Dictionary<string, PendingWrite> pending)
    {
        byte[] original = File.ReadAllBytes(fullPath);
        var entries = new List<(string Name, byte[] Data, bool IsDir)>();
        try
        {
            using var stream = new MemoryStream(original, writable: false);
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
            foreach (ZipArchiveEntry entry in zip.Entries)
            {
                using var entryStream = entry.Open();
                using var memory = new MemoryStream();
                entryStream.CopyTo(memory);
                entries.Add((entry.FullName.Replace('\\', '/'), memory.ToArray(),
                    entry.FullName.EndsWith('/') || entry.Name.Length == 0));
            }
        }
        catch (InvalidDataException ex)
        {
            throw new ToolException($"动作包解析失败：{relPath}：{ex.Message}");
        }

        var ctx = new FileContext
        {
            Total = report,
            Mapping = mapping,
            DryRun = dryRun,
            RelFile = relPath,
            Entry = new FileReport { File = relPath },
        };
        bool changed = false;

        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (entry.IsDir) continue;

            string name = entry.Name;
            bool isAction = name.Equals("action.json", StringComparison.OrdinalIgnoreCase) ||
                            name.EndsWith("/action.json", StringComparison.OrdinalIgnoreCase);
            bool isSubAction = name.EndsWith("/subaction.json", StringComparison.OrdinalIgnoreCase);
            if (!isAction && !isSubAction) continue;

            byte[] data = entry.Data;
            try
            {
                if (isAction)
                {
                    ActionDto? dto = JsonSerializer.Deserialize<ActionDto>(
                        Encoding.UTF8.GetString(data), ConfigBundle.Options);
                    if (dto?.Program == null) continue;
                    string prefix = EntryPrefix(name);
                    int manualBefore = report.Manual.Count;
                    int issueBefore = report.Issues.Count;
                    bool actionChanged = ConvertProgram(dto.Program, ctx, prefix);
                    if (actionChanged)
                    {
                        changed = true;
                        if (report.Manual.Count == manualBefore && report.Issues.Count == issueBefore)
                            ValidateProgram(dto.Program, ctx);
                        data = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(dto, ConfigBundle.Options));
                    }
                }
                else
                {
                    SubActionDef? def = JsonSerializer.Deserialize<SubActionDef>(
                        Encoding.UTF8.GetString(data), SubActionStore.JsonOptions);
                    if (def == null) continue;
                    string prefix = EntryPrefix(name);
                    int manualBefore = report.Manual.Count;
                    int issueBefore = report.Issues.Count;
                    bool subChanged = ConvertSteps(def.Steps, prefix, ctx);
                    if (subChanged)
                    {
                        changed = true;
                        if (report.Manual.Count == manualBefore && report.Issues.Count == issueBefore)
                            ValidateSubAction(def, ctx);
                        data = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(def, SubActionStore.JsonOptions));
                    }
                }
            }
            catch (JsonException ex)
            {
                throw new ToolException($"解析失败：{relPath}!{name}：{ex.Message}");
            }
            entries[i] = (name, data, false);
        }

        if (changed)
        {
            byte[] newBytes = BuildZip(entries);
            AddPending(pending, relPath, fullPath, original, newBytes);
            ctx.Entry.Status = dryRun ? "would-convert" : "converted";
        }
        report.Files.Add(ctx.Entry);
    }

    private static string EntryPrefix(string entryName)
    {
        string name = entryName.Replace('\\', '/');
        if (name.EndsWith("/action.json", StringComparison.OrdinalIgnoreCase))
            return name[..^"/action.json".Length] + "/steps";
        if (name.Equals("action.json", StringComparison.OrdinalIgnoreCase))
            return "steps";
        if (name.EndsWith("/subaction.json", StringComparison.OrdinalIgnoreCase))
            return name[..^"/subaction.json".Length] + "/steps";
        return "steps";
    }

    private static byte[] BuildZip(List<(string Name, byte[] Data, bool IsDir)> entries)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in entries)
            {
                if (entry.IsDir)
                {
                    string dirName = entry.Name.EndsWith('/') ? entry.Name : entry.Name + "/";
                    zip.CreateEntry(dirName);
                    continue;
                }
                ZipArchiveEntry archiveEntry = zip.CreateEntry(entry.Name, CompressionLevel.Optimal);
                using Stream stream = archiveEntry.Open();
                stream.Write(entry.Data, 0, entry.Data.Length);
            }
        }
        return memory.ToArray();
    }

    private static void AddPending(Dictionary<string, PendingWrite> pending, string relPath, string fullPath,
        byte[] original, byte[] newBytes)
    {
        pending[relPath] = new PendingWrite
        {
            RelPath = relPath,
            FullPath = fullPath,
            OriginalBytes = original,
            NewBytes = newBytes,
        };
    }

    // ============ 程序 / 子动作 / 步骤转换 ============

    private static bool ConvertProgram(ActionProgram program, FileContext ctx, string prefix)
    {
        bool changed = ConvertSteps(program.Steps, prefix, ctx);
        foreach (SubActionDef sub in program.SubActions)
        {
            string subPrefix = $"subActions/{sub.Id}/steps";
            if (ConvertSteps(sub.Steps, subPrefix, ctx)) changed = true;
        }
        return changed;
    }

    private static bool ConvertSteps(List<Step> steps, string prefix, FileContext ctx)
    {
        bool any = false;
        for (int i = 0; i < steps.Count; i++)
        {
            Step step = steps[i];
            string path = $"{prefix}/{i}";
            if (ConvertStep(step, path, ctx)) any = true;
            if (ConvertSteps(step.Then, $"{path}/then", ctx)) any = true;
            for (int j = 0; j < step.Elif.Count; j++)
                if (ConvertSteps(step.Elif[j].Steps, $"{path}/elif/{j}/steps", ctx)) any = true;
            if (ConvertSteps(step.Else, $"{path}/else", ctx)) any = true;
            if (ConvertSteps(step.Body, $"{path}/body", ctx)) any = true;
            for (int j = 0; j < step.Branches.Count; j++)
                if (ConvertSteps(step.Branches[j].Steps, $"{path}/branches/{j}/steps", ctx)) any = true;
        }
        return any;
    }

    private static bool ConvertStep(Step step, string path, FileContext ctx)
    {
        ctx.Scanned++;
        ctx.Total.Scanned++;
        string oldUnit = step.Unit;

        if (!ctx.Mapping.Units.TryGetValue(oldUnit, out MappingEntry? entry) || entry.IsIdentity)
        {
            if (!StepRegistry.Default.TryGet(oldUnit, out _))
            {
                ctx.AddSkipped(path, oldUnit);
                ctx.Total.Unchanged++;
                ctx.Entry.Steps.Add(new StepChange
                {
                    Path = path,
                    From = oldUnit,
                    To = "",
                });
                ctx.Entry.Steps.RemoveAt(ctx.Entry.Steps.Count - 1);
            }
            else
            {
                ctx.Total.Unchanged++;
            }
            return false;
        }

        if (entry.NeedsManual)
        {
            string issue = !string.IsNullOrWhiteSpace(entry.Unconvertible) ? entry.Unconvertible : entry.Manual;
            string suggestion = !string.IsNullOrWhiteSpace(entry.Manual) ? entry.Manual : entry.Notes;
            ctx.AddManual(path, oldUnit, issue, string.IsNullOrWhiteSpace(suggestion) ? "按映射表说明手动改写" : suggestion);
            ctx.Total.Unchanged++;
            return false;
        }

        if (!StepRegistry.Default.TryGet(entry.To.Unit, out IStepUnit? targetUnit))
        {
            ctx.AddManual(path, oldUnit, $"目标单元不存在：{entry.To.Unit}", "升级映射表或手动改写");
            ctx.Total.Unchanged++;
            return false;
        }
        UnitSpec targetSpec = targetUnit.Spec;

        string targetOperation = entry.To.Operation;
        bool consumeOldOperation = false;
        if (entry.HasOldOperation)
        {
            consumeOldOperation = true;
            if (step.In.TryGetValue(entry.OldOperationParam, out StepArg? oldOpArg))
            {
                bool literal = TryLiteralText(oldOpArg, out string oldOp);
                oldOp = oldOp.Trim();
                if (!literal || oldOp.Contains("${", StringComparison.Ordinal))
                {
                    ctx.AddManual(path, oldUnit,
                        "operation 由变量给出，静态转换无法决定目标操作",
                        $"手工改为 {entry.To.Unit} 的固定 operation");
                    ctx.Total.Unchanged++;
                    return false;
                }
                string effectiveOldOp = oldOp.Length > 0
                    ? oldOp
                    : (entry.OldDefaultOperation ?? "");
                if (effectiveOldOp.Length == 0)
                {
                    targetOperation = entry.To.Operation;
                }
                else if (!entry.OperationMap.TryGetValue(effectiveOldOp, out string? mappedOp))
                {
                    ctx.AddManual(path, oldUnit,
                        $"无法识别的旧 operation：{effectiveOldOp}",
                        $"改为 {entry.To.Unit} 的 operation={string.Join("/", entry.OperationMap.Values.Distinct())}");
                    ctx.Total.Unchanged++;
                    return false;
                }
                else
                {
                    targetOperation = mappedOp;
                }
            }
            else
            {
                string effectiveOldOp = entry.OldDefaultOperation ?? "";
                if (effectiveOldOp.Length == 0)
                {
                    targetOperation = entry.To.Operation;
                }
                else if (!entry.OperationMap.TryGetValue(effectiveOldOp, out string? mappedDefault))
                {
                    ctx.AddManual(path, oldUnit,
                        $"旧参数 {entry.OldOperationParam} 的默认值「{effectiveOldOp}」无法静态映射，需要手工改成显式操作",
                        $"改为 {entry.To.Unit} 的 operation={string.Join("/", entry.OperationMap.Values.Distinct())}");
                    ctx.Total.Unchanged++;
                    return false;
                }
                else
                {
                    targetOperation = mappedDefault;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(targetOperation))
            targetOperation = targetSpec.DefaultOperation ?? "";

        OperationSpec? targetOp = targetSpec.DeclaresOperations ? targetSpec.Operation(targetOperation) : null;
        if (targetSpec.DeclaresOperations && targetOp == null)
        {
            ctx.AddManual(path, oldUnit, $"目标操作不存在：{entry.To.Unit}#{targetOperation}", "检查映射表操作键");
            ctx.Total.Unchanged++;
            return false;
        }
        string targetLabel = targetSpec.DeclaresOperations
            ? $"{entry.To.Unit}#{targetOperation}"
            : entry.To.Unit;

        var targetInputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var targetOutputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (targetSpec.DeclaresOperations)
        {
            foreach (string input in targetOp!.Inputs) targetInputs.Add(input);
            foreach (string output in targetOp.Outputs) targetOutputs.Add(output);
        }
        else
        {
            foreach (InputSpec input in targetSpec.Inputs) targetInputs.Add(input.Key);
            foreach (OutputSpec output in targetSpec.Outputs) targetOutputs.Add(output.Key);
        }

        var oldIn = step.In.ToList();
        var oldOut = step.Out.ToList();
        var newIn = new Dictionary<string, StepArg>(StringComparer.OrdinalIgnoreCase);
        var newOut = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        bool hasIssue = false;

        if (targetSpec.DeclaresOperations)
            newIn["operation"] = StepArg.FromText(targetOperation);

        foreach (var pair in oldIn)
        {
            string key = pair.Key;
            if (consumeOldOperation && key.Equals(entry.OldOperationParam, StringComparison.OrdinalIgnoreCase))
                continue;
            if (targetSpec.DeclaresOperations && key.Equals("operation", StringComparison.OrdinalIgnoreCase))
            {
                ctx.AddIssue($"{path}/in/{key}", "unknown_param",
                    $"旧单元「{oldUnit}」不支持 operation 驱动参数；已按映射写入 operation={targetOperation}");
                hasIssue = true;
                continue;
            }

            string mappedKey = entry.ParamMap.TryGetValue(key, out RenameSpec? rename) ? rename.Key : key;
            if (!targetInputs.Contains(mappedKey))
            {
                ctx.AddIssue($"{path}/in/{key}", "unknown_param",
                    $"目标操作 {targetLabel} 没有参数 {mappedKey}");
                newIn[key] = pair.Value.Clone();
                hasIssue = true;
                continue;
            }

            if (newIn.ContainsKey(mappedKey))
            {
                ctx.AddIssue($"{path}/in/{key}", "duplicate_param",
                    $"多个旧参数都映射到 {mappedKey}");
                hasIssue = true;
                continue;
            }

            StepArg value = pair.Value.Clone();
            if (rename?.Coerce != null)
            {
                if (value.Kind != StepArgKind.literal)
                {
                    ctx.AddIssue($"{path}/in/{key}", "coerce_failed",
                        $"变量参数无法按 coerce={rename.Coerce} 转换");
                    hasIssue = true;
                }
                else
                {
                    try
                    {
                        value = StepArg.FromValue(CoerceValue(value.Literal, rename.Coerce));
                    }
                    catch (Exception ex) when (ex is ActionException or JsonException or FormatException)
                    {
                        ctx.AddIssue($"{path}/in/{key}", "coerce_failed",
                            $"参数「{key}」无法转换为 {rename.Coerce}：{ex.Message}");
                        hasIssue = true;
                    }
                }
            }
            newIn[mappedKey] = value;
        }

        foreach (var pair in entry.Defaults)
        {
            if (newIn.ContainsKey(pair.Key)) continue;
            if (!targetInputs.Contains(pair.Key))
            {
                ctx.AddIssue($"{path}/in/{pair.Key}", "unknown_param",
                    $"默认参数 {pair.Key} 不在目标操作 {targetLabel} 的输入里");
                hasIssue = true;
                continue;
            }
            try
            {
                StepArg arg = JsonSerializer.Deserialize<StepArg>(pair.Value?.ToJsonString() ?? "null")
                    ?? StepArg.FromText("");
                newIn[pair.Key] = arg;
            }
            catch (JsonException ex)
            {
                ctx.AddIssue($"{path}/in/{pair.Key}", "invalid_default",
                    $"默认参数 {pair.Key} 无法解析：{ex.Message}");
                hasIssue = true;
            }
        }

        foreach (var pair in oldOut)
        {
            string key = pair.Key;
            string mappedKey = entry.OutputMap.TryGetValue(key, out RenameSpec? rename) ? rename.Key : key;
            if (!targetOutputs.Contains(mappedKey))
            {
                ctx.AddIssue($"{path}/out/{key}", "unknown_output",
                    $"目标操作 {targetLabel} 没有输出 {mappedKey}");
                newOut[key] = pair.Value;
                hasIssue = true;
                continue;
            }
            if (newOut.ContainsKey(mappedKey))
            {
                ctx.AddIssue($"{path}/out/{key}", "duplicate_output",
                    $"多个旧输出都映射到 {mappedKey}");
                hasIssue = true;
                continue;
            }
            newOut[mappedKey] = pair.Value;
        }

        step.Unit = entry.To.Unit;
        step.In.Clear();
        foreach (var pair in newIn) step.In[pair.Key] = pair.Value;
        step.Out.Clear();
        foreach (var pair in newOut) step.Out[pair.Key] = pair.Value;

        ctx.Converted++;
        ctx.Total.Converted++;
        ctx.Changed = true;
        ctx.Entry.Steps.Add(new StepChange
        {
            Path = path,
            From = oldUnit,
            To = targetLabel,
        });
        _ = hasIssue;
        return true;
    }

    private static bool TryLiteralText(StepArg arg, out string text)
    {
        if (arg.Kind == StepArgKind.literal && arg.Literal.Kind == ValueKind.text)
        {
            text = arg.Literal.AsText();
            return true;
        }
        text = "";
        return false;
    }

    private static Value CoerceValue(Value value, string mode) => mode switch
    {
        "text" => Value.FromText(value.AsText()),
        "number" => Value.FromNumber(value.AsNumber()),
        "boolean" => Value.FromBool(value.AsBool()),
        "list" => value.Kind == ValueKind.list ? value : throw new ActionException("值不是列表"),
        "json" => JsonSerializer.Deserialize<Value>(value.AsText())
                  ?? throw new ActionException("JSON 解析为空"),
        _ => throw new ActionException($"未知 coerce：{mode}"),
    };

    // ============ 校验 / ProgramText ============

    private static void ValidateIfClean(ActionProgram? program, FileContext ctx, string? originalTextStart,
        SubActionDef? subAction)
    {
        // 调用方已按「本文件没有 manual / issue」筛选；这里只做结构与校验器检查。
        if (program != null)
            ValidateProgram(program, ctx);
        else if (subAction != null)
            ValidateSubAction(subAction, ctx);
    }

    private static void ValidateProgram(ActionProgram program, FileContext ctx)
    {
        if (ctx.Total.Manual.Count > 0 || ctx.Total.Issues.Count > 0)
        {
            // 只有本文件新增的问题才跳过，避免其它文件的问题挡住本文件的校验。
        }
        try
        {
            string text = ProgramText.Write(program);
            if (!ProgramText.TryParse(text, out ActionProgram roundtrip, out string? parseError))
            {
                ctx.AddIssue("", "program_text_error", $"ProgramText 无法读回：{parseError}");
                return;
            }
            string again = ProgramText.Write(roundtrip);
            if (!string.Equals(text, again, StringComparison.Ordinal))
                ctx.AddIssue("", "program_text_roundtrip", "ProgramText 往返不一致");
        }
        catch (Exception ex)
        {
            ctx.AddIssue("", "program_text_error", $"重算 ProgramText 失败：{ex.Message}");
        }

        ActionValidationResult result = ActionValidator.Validate(program, null, null, draftCheck: false);
        foreach (ActionIssue issue in result.Issues)
        {
            if (issue.Severity != IssueSeverity.error) continue;
            if (ctx.SkippedUnits.Contains(issue.Unit)) continue;
            ctx.AddIssue(issue.Path.TrimStart('/'), "validation_error",
                string.IsNullOrWhiteSpace(issue.Label) ? issue.Message : $"{issue.Label}：{issue.Message}");
        }
    }

    private static void ValidateSubAction(SubActionDef def, FileContext ctx)
    {
        try
        {
            string text = StepText.Write(def.Steps);
            if (!StepText.TryParse(text, out List<Step> back, out string? parseError))
            {
                ctx.AddIssue("", "program_text_error", $"StepText 无法读回：{parseError}");
                return;
            }
            if (!string.Equals(text, StepText.Write(back), StringComparison.Ordinal))
                ctx.AddIssue("", "program_text_roundtrip", "StepText 往返不一致");
        }
        catch (Exception ex)
        {
            ctx.AddIssue("", "program_text_error", $"重算 StepText 失败：{ex.Message}");
        }

        ActionValidationResult result = ActionValidator.ValidateSubAction(def, null, null, draftCheck: false);
        foreach (ActionIssue issue in result.Issues)
        {
            if (issue.Severity != IssueSeverity.error) continue;
            if (ctx.SkippedUnits.Contains(issue.Unit)) continue;
            ctx.AddIssue(issue.Path.TrimStart('/'), "validation_error",
                string.IsNullOrWhiteSpace(issue.Label) ? issue.Message : $"{issue.Label}：{issue.Message}");
        }
    }

    // ============ 备份 / 回滚 ============

    private static string CreateBackup(string root, List<PendingWrite> pending, string mappingHash)
    {
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        string baseRel = Path.Combine("backups", "unit-conversion", stamp);
        string backupDir = Path.Combine(root, baseRel);
        int suffix = 2;
        while (Directory.Exists(backupDir))
        {
            baseRel = Path.Combine("backups", "unit-conversion", stamp + "-" + suffix);
            backupDir = Path.Combine(root, baseRel);
            suffix++;
        }
        Directory.CreateDirectory(backupDir);

        var manifest = new BackupManifest
        {
            ToolVersion = ToolInfo.Version,
            MappingHash = mappingHash,
            CreatedAt = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
            Root = root,
        };

        foreach (PendingWrite write in pending.OrderBy(p => p.RelPath, StringComparer.Ordinal))
        {
            string target = Path.Combine(backupDir, write.RelPath.Replace('/', Path.DirectorySeparatorChar));
            string? dir = Path.GetDirectoryName(target);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            WriteAtomic(target, write.OriginalBytes);
            manifest.Files.Add(new BackupEntry
            {
                Path = write.RelPath,
                Sha256 = Sha256(write.OriginalBytes),
                Size = write.OriginalBytes.LongLength,
            });
        }

        string manifestPath = Path.Combine(backupDir, "manifest.json");
        WriteAtomic(manifestPath, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(manifest, ToolInfo.BackupJson)));
        return baseRel.Replace('\\', '/');
    }

    public static ToolResult Rollback(string backupDirInput)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(backupDirInput))
                return new ToolResult { ExitCode = 1, Error = "缺少 --rollback <备份目录>" };
            string backupDir = Path.GetFullPath(backupDirInput);
            if (!Directory.Exists(backupDir))
                return new ToolResult { ExitCode = 1, Error = $"备份目录不存在：{backupDir}" };
            string manifestPath = Path.Combine(backupDir, "manifest.json");
            if (!File.Exists(manifestPath))
                return new ToolResult { ExitCode = 1, Error = $"备份目录缺少 manifest.json：{backupDir}" };

            BackupManifest? manifest = JsonSerializer.Deserialize<BackupManifest>(
                File.ReadAllText(manifestPath, Encoding.UTF8), ToolInfo.BackupJson);
            if (manifest == null || manifest.Files.Count == 0)
                return new ToolResult { ExitCode = 1, Error = "manifest.json 为空或没有文件清单" };

            string root = !string.IsNullOrWhiteSpace(manifest.Root)
                ? manifest.Root
                : Path.GetFullPath(Path.Combine(backupDir, "..", "..", ".."));
            if (!Directory.Exists(root))
                return new ToolResult { ExitCode = 1, Error = $"备份记录的根目录不存在：{root}" };

            var restores = new List<(string Target, byte[] Bytes)>();
            foreach (BackupEntry entry in manifest.Files)
            {
                string source = Path.Combine(backupDir, entry.Path.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(source))
                    return new ToolResult { ExitCode = 1, Error = $"备份文件缺失：{entry.Path}" };
                byte[] bytes = File.ReadAllBytes(source);
                string hash = Sha256(bytes);
                if (!hash.Equals(entry.Sha256, StringComparison.OrdinalIgnoreCase))
                    return new ToolResult { ExitCode = 1, Error = $"备份文件哈希不一致：{entry.Path}" };
                if (bytes.LongLength != entry.Size)
                    return new ToolResult { ExitCode = 1, Error = $"备份文件大小不一致：{entry.Path}" };
                string target = Path.Combine(root, entry.Path.Replace('/', Path.DirectorySeparatorChar));
                restores.Add((target, bytes));
            }

            foreach (var (target, bytes) in restores)
            {
                string? dir = Path.GetDirectoryName(target);
                if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
                WriteAtomic(target, bytes);
            }

            return new ToolResult
            {
                ExitCode = 0,
                Report = new ConversionReport
                {
                    Mode = "rollback",
                    Status = "complete",
                    BackupDir = backupDir,
                    Converted = restores.Count,
                    Files = manifest.Files.Select(entry => new FileReport
                    {
                        File = entry.Path,
                        Status = "restored",
                    }).ToList(),
                },
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new ToolResult { ExitCode = 1, Error = ex.Message };
        }
    }

    private static string Sha256(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static void WriteAtomic(string path, byte[] bytes)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        string temp = path + ".tmp";
        File.WriteAllBytes(temp, bytes);
        File.Move(temp, path, overwrite: true);
    }
}
