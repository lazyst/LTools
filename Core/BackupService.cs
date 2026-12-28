using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LTools.Config;
using LTools.Core.Actions;
using LTools.Core.Ai;
using LTools.Core.Api;
using LTools.Core.Storage;
using LTools.Features;
using LTools.Features.CapturePro;
using LTools.Features.UserUi;

namespace LTools.Core;

/// <summary>
/// 完整备份（导出 / 导入 .ltbak）：按 <see cref="BackupCatalog"/> 的 9 个自包含项目打包，
/// 每项单独导出、单独导入都能工作（配置与动作包含动作 / 子动作 / 自定义图标 / 资源目录 / 草稿与
/// 界面状态、热键、面板、触发、动作组的引用闭环；其它项各自独立）。
/// manifest v2 只声明实际打包的项目（<c>items: [{ id, version }]</c>），zip 里出现任何未声明条目、
/// v1 旧包、未知 / 重复 / 空项目都明确拒绝。
/// <para>
/// 单动作 / 动作组包（<c>.ltact</c> / <c>.ltag</c>）仍用独立的 <see cref="Manifest"/>（带 <c>includes</c>）。
/// </para>
/// 导入只替换包内声明的项：目录项整目录原子换入；<c>configs/</c> 按域文件部分合并（包内声明文件替换，
/// 本机未声明的域文件原样保留）；<c>state/</c> 保留本机 <c>worker.token</c>；<c>ai</c> / <c>api</c> 合并本机令牌并保留
/// 知识包 / 审计。被替换的旧数据按组移入 <c>backups/import/时间戳-短id/</c>，任一步失败反序回滚；
/// 成功后每组只保留最近 3 组。
/// 所有方法同步执行且阻塞，调用方应放在后台线程。
/// </summary>
internal static partial class BackupService
{
    /// <summary>备份文件扩展名（本质 zip）。</summary>
    public const string Extension = ".ltbak";

    /// <summary>单个动作导出的扩展名（本质 zip：manifest + action.json + files/）。</summary>
    public const string ActionExtension = ".ltact";

    /// <summary>动作组导出的扩展名（本质 zip：manifest + group.json + actions/ + subactions/ + icons/）。</summary>
    public const string ActionGroupExtension = ".ltag";

    /// <summary>导出体积超过该值时调用方应先确认。</summary>
    public const long ExportWarnBytes = 50 * 1024 * 1024;

    private const string FormatId = "ltools-backup";
    private const string ActionFormatId = "ltools-action";
    internal const string ActionGroupFormatId = "ltools-action-group";
    private const int FormatVersion = 2;
    private const string ImportBackupMetaFile = "info.json";
    private const int ImportBackupsToKeep = 3;

    /// <summary>只备份偏好字段的本机服务配置域（导出脱敏、导入保留本机令牌与本地知识包/审计）。</summary>
    private const string AiDomain = "ai";
    private const string ApiDomain = "api";
    private const string AiPrefsFile = "mcp.json";
    private const string ApiPrefsFile = "api.json";

    /// <summary>旧备份目录名（被替换域在数据根下的文件夹名）→ 界面上显示的中文域名称。</summary>
    private static readonly Dictionary<string, string> ImportDomainLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["configs"] = "配置",
        ["ai"] = "AI 接入配置",
        ["api"] = "本地接口配置",
        ["actions"] = "动作",
        ["resources"] = "资源目录",
        ["速记"] = "速记",
        ["guides"] = "操作指南",
        ["staging"] = "草稿暂存区",
        ["state"] = "跨动作状态",
        ["subactions"] = "全局子动作",
        ["captures"] = "采集历史",
        ["pins"] = "贴图历史",
        ["icons"] = "自定义图标",
    };

    /// <summary>导入备份摘要里域的展示顺序（配置 / 动作在前，未知目录排最后）。</summary>
    private static readonly string[] ImportDomainOrder =
    {
        "configs", "ai", "api", "actions", "resources", "速记", "guides", "staging", "state",
        "subactions", "captures", "pins", "icons",
    };

    /// <summary>单动作包格式版本：v2 起带 <c>dependencies</c> 与 <c>subactions/</c>；v3 起带自定义图标 <c>icons/</c>。</summary>
    private const int ActionFormatVersion = 3;

    /// <summary>视为可执行 / 可被动作以管理员权限运行的扩展名。</summary>
    private static readonly HashSet<string> ExecExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".bat", ".cmd", ".ps1", ".vbs", ".js", ".msi", ".com", ".scr", ".lnk", ".wsf", ".jar", ".dll",
    };

    // —— manifest ——
    private static readonly JsonSerializerOptions ManifestOpt = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private sealed class Manifest
    {
        public string Format { get; set; } = "";
        public int FormatVersion { get; set; }
        public string AppVersion { get; set; } = "";
        public string CreatedAt { get; set; } = "";
        public List<string> Includes { get; set; } = new();

        /// <summary>单个动作导出（<see cref="ActionFormatId"/>）时的来源动作。</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? ActionId { get; set; }

        /// <summary>同上的动作名（导出时就近取，导入端不必再解析 action.json）。</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? ActionName { get; set; }

        /// <summary>单动作包里的公共子动作依赖（v2）；完整备份没有这一项。</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<ActionDependency>? Dependencies { get; set; }

        /// <summary>动作组包（<see cref="ActionGroupFormatId"/>）的来源动作组名（展示用，组名以 group.json 为准）。</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? GroupName { get; set; }

        /// <summary>动作组包里的动作条目（成员 + 依赖动作）；完整备份 / 单动作包没有这一项。</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<ActionGroupPackageActionEntry>? Actions { get; set; }
    }

    /// <summary>完整备份 v2 的 manifest（独立于单动作 / 动作组的 <see cref="Manifest"/>）。</summary>
    private sealed class FullBackupManifest
    {
        public string Format { get; set; } = "";
        public int FormatVersion { get; set; }
        public string AppVersion { get; set; } = "";
        public string CreatedAt { get; set; } = "";
        public List<BackupItemEntry> Items { get; set; } = new();
    }

    /// <summary>动作组 manifest 里的一条动作条目：包内目录 key、角色与显示名。</summary>
    private sealed class ActionGroupPackageActionEntry
    {
        public string Key { get; set; } = "";
        public string Role { get; set; } = "";
        public string Name { get; set; } = "";
    }

    private sealed class ActionDependency
    {
        public string Key { get; set; } = "";
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Revision { get; set; } = "";
        public int InputCount { get; set; }
        public int OutputCount { get; set; }
        public int FileCount { get; set; }
    }

    /// <summary>解压后包里的一个公共子动作依赖：清单声明 + 定义 + 它的素材目录。</summary>
    private sealed record PackagedDependency(ActionDependency Declared, SubActionDef Def, string FilesDir);

    /// <summary>备份 manifest 里声明的一项（id + 该项载荷版本）。</summary>
    public sealed class BackupItemEntry
    {
        public string Id { get; init; } = "";
        public int Version { get; init; }
    }

    /// <summary>导出估算里的一项：本机是否存在数据、大小、文件数与警告。</summary>
    public sealed class BackupItemEstimate
    {
        public string Id { get; init; } = "";
        public bool Exists { get; init; }
        public long SizeBytes { get; init; }
        public int FileCount { get; init; }
        public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
    }

    /// <summary>一次导出选择的估算汇总（设置页每项显示大小 / 合计 / 警告）。</summary>
    public sealed class ExportEstimate
    {
        public IReadOnlyList<BackupItemEstimate> Items { get; init; } = Array.Empty<BackupItemEstimate>();
        public long TotalBytes { get; init; }
        public int TotalFiles { get; init; }
        public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
    }

    /// <summary>备份清单信息（导入预检结果的一部分，供 UI 展示）。</summary>
    public sealed class BackupManifestInfo
    {
        public string AppVersion { get; init; } = "";
        public string CreatedAt { get; init; } = "";
        public IReadOnlyList<BackupItemEntry> Items { get; init; } = Array.Empty<BackupItemEntry>();
    }

    /// <summary>导入预检结果：解压到临时目录后的扫描信息；调用方确认后由 <see cref="Import"/> 执行替换。</summary>
    public sealed class ImportPreview
    {
        public string StagingDir { get; init; } = "";

        /// <summary>备份来源文件名（仅用于导入备份说明展示，不参与读写）。</summary>
        public string SourceName { get; init; } = "";
        public BackupManifestInfo Manifest { get; init; } = new();

        /// <summary>包内声明的项（按 catalog 顺序）。</summary>
        public IReadOnlyList<BackupItemEntry> Items { get; init; } = Array.Empty<BackupItemEntry>();

        /// <summary>不影响导入的提示（例如索引引用的资产缺失，加载器按缺失处理）。</summary>
        public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();

        public int ExecutableCount { get; init; }
        public List<string> ResourceActionRefs { get; init; } = new(); // "名称 — 片段"
        public long SizeBytes { get; init; }

        /// <summary>备份里的动作条目数（预检展示用；未带 core 时为 0）。</summary>
        public int ActionCount { get; init; }

        /// <summary>备份里的动作组数量（预检展示用）。</summary>
        public int ActionGroupCount { get; init; }

        /// <summary>备份 panel.json 里的全局场景数（预检展示用）。</summary>
        public int SceneCount { get; init; }

        public bool HasItem(string id) =>
            Items.Any(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>导入完成后回给界面的摘要。</summary>
    public sealed class ImportResult
    {
        public string Timestamp { get; init; } = "";

        /// <summary><c>backups/import/</c> 下的本次组名；没有旧数据需要备份时为空。</summary>
        public string BackupGroup { get; init; } = "";

        /// <summary>本次导入包内声明的项 Id（catalog 顺序）。</summary>
        public List<string> Items { get; init; } = new();

        /// <summary>本次实际替换的数据目录名（configs / actions / 速记 …，与导入备份组内文件夹名一致）。</summary>
        public List<string> Domains { get; init; } = new();
        public List<string> Warnings { get; init; } = new();
        public int ActionCount { get; init; }
        public int ActionGroupCount { get; init; }
        public int SceneCount { get; init; }
    }

    /// <summary>一次导入产生的旧数据备份组（<c>backups/import/&lt;组名&gt;/</c>）的摘要，供设置页列表展示。</summary>
    public sealed class ImportBackupInfo
    {
        public string Name { get; init; } = "";
        public string FullPath { get; init; } = "";
        public DateTime CreatedAt { get; init; }
        public string SourceName { get; init; } = "";

        /// <summary>组内实际包含的旧数据文件夹名（如 <c>configs</c>、<c>actions</c>、<c>速记</c>）。</summary>
        public List<string> Domains { get; init; } = new();

        /// <summary>域名称的中文摘要（如「配置、动作、速记」）。</summary>
        public string DomainsText { get; init; } = "";

        public long SizeBytes { get; init; }
        public int FileCount { get; init; }
    }

    private sealed class ImportBackupMeta
    {
        public string CreatedAt { get; set; } = "";
        public string Source { get; set; } = "";
    }

    // ============ 导出 ============

    /// <summary>
    /// 估算所选项目打包后的字节数 / 文件数 / 警告，同时供设置页每个复选框显示大小与合计。
    /// 不改动磁盘；目录缺失或本机暂无数据的项 <see cref="BackupItemEstimate.Exists"/> = false。
    /// </summary>
    public static ExportEstimate Estimate(BackupSelection selection)
    {
        if (selection == null) throw new ArgumentNullException(nameof(selection));
        string root = AppPaths.DataRoot;
        string anchor = ConfigLocator.FindPath();
        var items = new List<BackupItemEstimate>();
        var allWarnings = new List<string>();
        long totalBytes = 0;
        int totalFiles = 0;

        foreach (BackupItemDef def in selection.Items)
        {
            bool exists = BackupItemExists(def, root, anchor);
            long size = 0;
            int files = 0;
            var itemWarnings = new List<string>();
            if (exists)
            {
                (size, files) = MeasureItem(def, root, anchor);
                if (def.Id is BackupCatalog.Guides or BackupCatalog.Captures or BackupCatalog.Pins)
                {
                    ItemCheck check = CheckBackupItem(def, root, anchor, forImport: false);
                    itemWarnings.AddRange(check.Warnings);
                    if (check.Errors.Count > 0)
                        itemWarnings.Add(FormatItemProblems("索引校验未通过（导出时会被拒绝）：", check.Errors, 2));
                }
            }
            items.Add(new BackupItemEstimate
            {
                Id = def.Id,
                Exists = exists,
                SizeBytes = size,
                FileCount = files,
                Warnings = itemWarnings,
            });
            totalBytes += size;
            totalFiles += files;
            foreach (string warning in itemWarnings)
                if (!allWarnings.Contains(warning)) allWarnings.Add(warning);
        }

        return new ExportEstimate
        {
            Items = items,
            TotalBytes = totalBytes,
            TotalFiles = totalFiles,
            Warnings = allWarnings,
        };
    }

    private static (long Size, int Files) MeasureItem(BackupItemDef def, string root, string anchor)
    {
        long size = 0;
        int files = 0;
        if (def.ConfigFiles.Length > 0)
        {
            string configDir = ConfigBundle.ConfigDir(anchor);
            foreach (string file in def.ConfigFiles)
            {
                string path = Path.Combine(configDir, file);
                if (!File.Exists(path)) continue;
                size += SafeFileLength(path);
                files++;
            }
        }
        foreach (string dirName in def.Dirs)
        {
            string dir = Path.Combine(root, dirName);
            if (!Directory.Exists(dir)) continue;
            foreach (string file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                if (ShouldSkip(Path.GetFileName(file))) continue;
                size += SafeFileLength(file);
                files++;
            }
        }
        if (!string.IsNullOrEmpty(def.PreferencePath))
        {
            string path = Path.Combine(root, def.PreferencePath.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(path))
            {
                size += MeasurePreferenceSize(def.Id, path);
                files++;
            }
        }
        return (size, files);
    }

    private static long MeasurePreferenceSize(string itemId, string path)
    {
        try
        {
            string json = File.ReadAllText(path, Encoding.UTF8);
            string backup = itemId == BackupCatalog.Ai
                ? AiSettings.ParseJson(json).ToBackupJson()
                : ApiSettings.ParseJson(json).ToBackupJson();
            return Encoding.UTF8.GetByteCount(backup);
        }
        catch
        {
            return SafeFileLength(path);
        }
    }

    private static long SafeFileLength(string path)
    {
        try { return File.Exists(path) ? new FileInfo(path).Length : 0; }
        catch { return 0; }
    }

    /// <summary>
    /// 导出所选项目到 destPath；空有效项时抛可读错误。返回导出警告（如索引引用的缺失资产已跳过），
    /// 空列表 = 无警告。
    /// </summary>
    public static IReadOnlyList<string> Export(string destPath, BackupSelection selection)
    {
        if (selection == null) throw new ArgumentNullException(nameof(selection));
        string cfgPath = ConfigLocator.FindPath();
        string root = AppPaths.DataRoot;

        // 选了配置相关项：缺域时先按当前内存态补齐（只影响本机；包内只写所选项声明的域文件）。
        if (selection.Contains(BackupCatalog.Core) || selection.Contains(BackupCatalog.Settings))
        {
            if (!ConfigBundle.IsFullySplit(cfgPath))
                ConfigBundle.SaveDomains(cfgPath, AppConfig.Load(cfgPath), ConfigDomain.all);
        }

        var effective = new List<(BackupItemDef Def, ItemCheck Check)>();
        var warnings = new List<string>();
        foreach (BackupItemDef def in selection.Items)
        {
            if (!BackupItemExists(def, root, cfgPath)) continue;
            ItemCheck check = CheckBackupItem(def, root, cfgPath, forImport: false);
            ThrowIfExportProblems(def, check);
            effective.Add((def, check));
            foreach (string warning in check.Warnings)
                if (!warnings.Contains(warning)) warnings.Add(warning);
        }
        if (effective.Count == 0)
            throw new InvalidOperationException("没有可导出的内容：所选项目在本机都没有数据或未选择任何项");

        string? aiJson = null, apiJson = null;
        if (effective.Any(e => e.Def.Id == BackupCatalog.Ai))
        {
            try { aiJson = AiSettings.LoadStrict().ToBackupJson(); }
            catch (Exception ex) { throw new InvalidDataException("无法导出「AI 接入偏好」：" + ex.Message, ex); }
        }
        if (effective.Any(e => e.Def.Id == BackupCatalog.Api))
        {
            try { apiJson = ApiSettings.LoadStrict().ToBackupJson(); }
            catch (Exception ex) { throw new InvalidDataException("无法导出「本地接口偏好」：" + ex.Message, ex); }
        }

        string createdAt = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss");
        string configDir = ConfigBundle.ConfigDir(cfgPath);
        WriteZip(destPath, zip =>
        {
            foreach (var (def, _) in effective)
            {
                if (def.ConfigFiles.Length > 0)
                {
                    foreach (string file in def.ConfigFiles)
                        AddFile(zip, Path.Combine(configDir, file), "configs/" + file);
                }
                if (def.Id == BackupCatalog.Ai)
                    AddText(zip, "ai/" + AiPrefsFile, aiJson ?? "");
                else if (def.Id == BackupCatalog.Api)
                    AddText(zip, "api/" + ApiPrefsFile, apiJson ?? "");
                else
                    foreach (string dirName in def.Dirs)
                        AddDir(zip, Path.Combine(root, dirName), dirName);
            }

            AddText(zip, "manifest.json",
                BuildBackupManifestText(effective.Select(e => e.Def).ToList(), createdAt));
        });
        return warnings;
    }

    private static string BuildBackupManifestText(IReadOnlyList<BackupItemDef> items, string createdAt)
    {
        var manifest = new FullBackupManifest
        {
            Format = FormatId,
            FormatVersion = FormatVersion,
            AppVersion = AppVersion,
            CreatedAt = createdAt,
            Items = items.Select(i => new BackupItemEntry { Id = i.Id, Version = i.Version }).ToList(),
        };
        return JsonSerializer.Serialize(manifest, ManifestOpt);
    }

    /// <summary>
    /// 导出单个动作：<c>manifest.json</c> + <c>action.json</c> + <c>files/…</c>，
    /// 内容就是 <c>actions/&lt;id&gt;/</c> 这一份目录（动作体与它自己的模板图 / 脚本）。
    /// </summary>
    public static void ExportAction(string actionId, string destPath) =>
        ExportActionAt(ConfigLocator.FindPath(), actionId, destPath);

    /// <summary>同 <see cref="ExportAction"/>，但锚点由调用方给（自测 / 工具用临时目录）。</summary>
    internal static void ExportActionAt(string anchorPath, string actionId, string destPath)
    {
        if (string.IsNullOrWhiteSpace(actionId)) throw new ArgumentException("动作 Id 不能为空", nameof(actionId));
        string cfgPath = anchorPath;
        string json = ActionStore.ActionPath(cfgPath, actionId);
        if (!File.Exists(json)) throw new FileNotFoundException("动作不存在", json);

        ActionDto? action = null;
        try
        {
            action = JsonSerializer.Deserialize<ActionDto>(
                File.ReadAllText(json, Encoding.UTF8), ConfigBundle.Options);
        }
        catch { /* 名字只用于 manifest 展示，读不出来不影响导出 */ }

        string name = action?.Name ?? "";
        var dependencies = CollectDependencies(action?.Program, ActionStore.FilesDir(cfgPath, actionId));
        var customIcons = CollectCustomIcons(action, dependencies);

        var manifest = new Manifest
        {
            Format = ActionFormatId,
            FormatVersion = ActionFormatVersion,
            AppVersion = AppVersion,
            CreatedAt = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss"),
            Includes = BuildActionIncludes(dependencies.Count > 0, customIcons.Count > 0),
            ActionId = actionId,
            ActionName = name,
            Dependencies = dependencies.Count == 0 ? null : BuildActionDependencies(dependencies),
        };

        WriteZip(destPath, zip =>
        {
            AddFile(zip, json, "action.json");
            AddDir(zip, ActionStore.FilesDir(cfgPath, actionId), "files");

            foreach (string sha16 in customIcons)
            {
                IconFile? file = IconStore.Find(sha16);
                if (file != null && File.Exists(file.Path))
                    AddFile(zip, file.Path, "icons/" + file.FileName);
            }

            for (int i = 0; i < dependencies.Count; i++)
            {
                string key = "d" + i;
                AddText(zip, $"subactions/{key}/subaction.json",
                    JsonSerializer.Serialize(dependencies[i].Def, SubActionStore.JsonOptions));
                AddDir(zip, SubActionStore.FilesDir(dependencies[i].Id), $"subactions/{key}/files");
            }

            AddText(zip, "manifest.json", JsonSerializer.Serialize(manifest, ManifestOpt));
        });
    }

    private static List<string> BuildActionIncludes(bool hasDependencies, bool hasIcons)
    {
        var includes = new List<string> { "action" };
        if (hasDependencies) includes.Add("subactions");
        if (hasIcons) includes.Add("icons");
        return includes;
    }

    /// <summary>收集单动作包里要携带的自定义图标 sha16（动作 / 动作体 / 本地子动作 / 公共子动作依赖）。</summary>
    private static List<string> CollectCustomIcons(ActionDto? action,
        IReadOnlyList<(string Id, SubActionDef Def)> dependencies) =>
        CollectCustomIcons(action == null ? Array.Empty<ActionDto?>() : new ActionDto?[] { action }, dependencies);

    /// <summary>收集一组动作（动作组包）要携带的自定义图标 sha16；规则与单动作一致。</summary>
    private static List<string> CollectCustomIcons(IEnumerable<ActionDto?> actions,
        IReadOnlyList<(string Id, SubActionDef Def)> dependencies)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Add(string? icon)
        {
            if (IconStore.TryParse(icon, out string sha16) && seen.Add(sha16))
                result.Add(sha16);
        }

        foreach (ActionDto? action in actions)
        {
            if (action == null) continue;
            Add(action.Icon);
            Add(action.Program?.Icon);
            if (action.Program != null)
                foreach (SubActionDef local in action.Program.SubActions)
                    Add(local.Icon);
        }
        foreach (var (_, def) in dependencies)
            Add(def.Icon);
        return result;
    }

    /// <summary>把收集到的公共子动作依赖转成 manifest 声明（单动作包与动作组包共用）。</summary>
    private static List<ActionDependency> BuildActionDependencies(
        IReadOnlyList<(string Id, SubActionDef Def)> dependencies) =>
        dependencies.Select((pair, index) => new ActionDependency
        {
            Key = "d" + index,
            Id = pair.Id,
            Name = pair.Def.Name ?? pair.Id,
            Revision = SubActionStore.Revision(pair.Id) ?? "",
            InputCount = pair.Def.Variables.Count(v => v.Direction == VariableDirection.input),
            OutputCount = pair.Def.Variables.Count(v => v.Direction == VariableDirection.output),
            FileCount = SubActionStore.ListFiles(pair.Id).Count,
        }).ToList();

    /// <summary>
    /// 收集动作依赖的公共子动作闭包（动作内子动作不算依赖）。动态引用无法重映射，直接拒绝导出。
    /// </summary>
    internal static List<(string Id, SubActionDef Def)> CollectDependencies(ActionProgram? program, string? resourceRoot = null)
    {
        var found = new List<(string Id, SubActionDef Def)>();
        if (program == null) return found;

        var localIds = new HashSet<string>(
            program.SubActions.Select(s => (s.Id ?? "").Trim()).Where(s => s.Length > 0),
            StringComparer.OrdinalIgnoreCase);

        EnsureStaticReferences(program, resourceRoot);

        var queued = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new List<string>();
        void Enqueue(IEnumerable<(string Id, string Where)> references)
        {
            foreach (var (id, _) in references)
                if (!localIds.Contains(id) && queued.Add(id))
                    pending.Add(id);
        }

        Enqueue(SubActionRefs.Of(program, resourceRoot));

        for (int i = 0; i < pending.Count; i++)
        {
            string id = pending[i];
            SubActionDef def = SubActionStore.Load(id)
                ?? throw new InvalidDataException(
                    $"动作依赖的公共子动作不存在：{id}（先安装它，或把那段拆成动作内子动作）");

            found.Add((id, def));
            string root = SubActionStore.FilesDir(id);
            EnsureStaticReferences(def, root);
            Enqueue(SubActionRefs.Of(def, root));
        }

        return found;
    }

    /// <summary>导出前确认所有子动作引用都是字面量：变量拼出来的无法确认依赖，也无法在导入时改 id。</summary>
    private static void EnsureStaticReferences(ActionProgram program, string? resourceRoot)
    {
        var steps = new List<(Step Step, string Path, string Label, int Depth)>();
        ProgramWalker.CollectSteps(program.Steps, "/steps", "", 1, steps);
        foreach (var (step, _, label, _) in steps) EnsureStaticStep(step, label, resourceRoot);

        foreach (SubActionDef local in program.SubActions)
        {
            steps.Clear();
            ProgramWalker.CollectSteps(local.Steps, "/steps", $"子动作「{local.Name}」", 1, steps);
            foreach (var (step, _, label, _) in steps) EnsureStaticStep(step, label, resourceRoot);
        }
    }

    private static void EnsureStaticReferences(SubActionDef def, string? resourceRoot)
    {
        var steps = new List<(Step Step, string Path, string Label, int Depth)>();
        ProgramWalker.CollectSteps(def.Steps, "/steps", "", 1, steps);
        foreach (var (step, _, label, _) in steps) EnsureStaticStep(step, label, resourceRoot);
    }

    private static void EnsureStaticStep(Step step, string label, string? resourceRoot)
    {
        if (step.Unit.Equals("sub.run", StringComparison.OrdinalIgnoreCase))
        {
            if (step.In.ContainsKey("subAction") && ProgramWalker.LiteralText(step, "subAction") == null)
                throw new InvalidDataException(
                    $"「{label}」的 sub.run 子动作是变量，导出时无法确认依赖；请改成字面量 id 后再导出");
        }

        if (step.In.ContainsKey("tickAction") && ProgramWalker.LiteralText(step, "tickAction") == null)
            throw new InvalidDataException(
                $"「{label}」的定时子动作是变量，导出时无法确认依赖；请改成字面量后再导出");

        if (!step.Unit.Equals("ui.xaml", StringComparison.OrdinalIgnoreCase)) return;
        if (step.In.TryGetValue("xaml", out StepArg? arg) && arg.Kind != StepArgKind.literal)
            throw new InvalidDataException(
                $"「{label}」的 XAML 是变量，导出时无法确认里面的子动作引用；请改成字面量后再导出");

        // 界面在文件里：文件里的引用同样要在导出时能改 id，所以文件必须能读、且内容是字面量。
        string? file = ProgramWalker.LiteralText(step, "xamlFile");
        string fileXaml = "";
        if (step.In.ContainsKey("xamlFile") && file == null)
            throw new InvalidDataException(
                $"「{label}」的 XAML 文件路径是变量，导出时无法确认里面的子动作引用；请改成字面量后再导出");

        if (!string.IsNullOrWhiteSpace(file))
        {
            fileXaml = UnitFile.TryRead(file, resourceRoot)
                ?? throw new InvalidDataException(
                    $"「{label}」的 XAML 文件读不出来（{file}），导出时无法确认里面的子动作引用");
        }

        string xaml = (arg?.Kind == StepArgKind.literal ? arg.Literal.AsText() : "") + "\n" + fileXaml;
        foreach (string action in UiXamlLoader.ActionReferences(xaml))
        {
            if (action.Contains("${", StringComparison.Ordinal))
                throw new InvalidDataException(
                    $"「{label}」的 XAML 事件里有变量引用，导出时无法确认依赖；请改成字面量后再导出");
        }
    }

    // ============ 单动作导入（.ltact）============

    /// <summary>单动作导入的预检信息（<c>.ltact</c>）；确认后由 <see cref="ImportActionAt"/> 搬进动作库。</summary>
    public sealed class ActionImportPreview
    {
        public string StagingDir { get; init; } = "";
        public string Name { get; init; } = "";
        public string AppVersion { get; init; } = "";
        public int FileCount { get; init; }
        public int ExecutableCount { get; init; }
        public long SizeBytes { get; init; }

        /// <summary>包里的公共子动作依赖（v2）。</summary>
        public IReadOnlyList<ActionDependencyInfo> Dependencies { get; init; } = Array.Empty<ActionDependencyInfo>();

        /// <summary>动作引用了但包内 / 本机图标库都找不到的自定义图标引用（导入后会回退默认图标）。</summary>
        public IReadOnlyList<string> MissingCustomIcons { get; init; } = Array.Empty<string>();

        public int DependencyFileCount { get; init; }
        public int DependencyExecutableCount { get; init; }
    }

    /// <summary>预检里的一个公共子动作依赖。</summary>
    public sealed class ActionDependencyInfo
    {
        public string Name { get; init; } = "";
        public int InputCount { get; init; }
        public int OutputCount { get; init; }
        public int FileCount { get; init; }

        /// <summary>目标机已有同内容子动作，导入时直接复用，不会新建。</summary>
        public bool Reused { get; init; }
    }

    /// <summary>解压并校验一个单动作包；不改动动作库。失败抛 <see cref="InvalidDataException"/>。</summary>
    public static ActionImportPreview InspectAction(string srcPath)
    {
        if (!File.Exists(srcPath)) throw new FileNotFoundException("动作文件不存在", srcPath);

        string parent = Path.Combine(AppPaths.CacheDir, "transfers");
        Directory.CreateDirectory(parent);
        string staging = Path.Combine(parent, "action-" + IdFactory.ShortId(4));
        try
        {
            // .NET 的 ExtractToDirectory 内置 zip-slip（路径越界）校验。
            ZipFile.ExtractToDirectory(srcPath, staging);

            string manifestPath = Path.Combine(staging, "manifest.json");
            if (!File.Exists(manifestPath))
                throw new InvalidDataException("不是有效的 LTools 动作：缺少 manifest.json");
            var manifest = JsonSerializer.Deserialize<Manifest>(
                File.ReadAllText(manifestPath, Encoding.UTF8), ManifestOpt)
                ?? throw new InvalidDataException("动作清单解析失败");
            if (string.Equals(manifest.Format, ActionGroupFormatId, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("这是动作组文件（.ltag），不是单个动作文件；请在「设置 → 动作 → 动作组」里导入");
            if (string.Equals(manifest.Format, FormatId, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("这是完整备份文件（.ltbak），不是单个动作文件；请在「设置 → 备份」里导入");
            if (!string.Equals(manifest.Format, ActionFormatId, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("不是有效的 LTools 动作：格式标识不符");
            if (manifest.FormatVersion != ActionFormatVersion)
            {
                throw new InvalidDataException(manifest.FormatVersion > ActionFormatVersion
                    ? "动作文件来自更新版本，请升级 LTools 后再导入"
                    : "动作文件格式版本过旧（当前需要 v3，包含自定义图标文件），请用新版本重新导出");
            }

            string actionJson = Path.Combine(staging, "action.json");
            if (!File.Exists(actionJson))
                throw new InvalidDataException("不是有效的 LTools 动作：缺少 action.json");
            ActionDto dto;
            try
            {
                dto = JsonSerializer.Deserialize<ActionDto>(
                          File.ReadAllText(actionJson, Encoding.UTF8), ConfigBundle.Options)
                      ?? throw new InvalidDataException("action.json 是空的");
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException("action.json 解析失败：" + ex.Message, ex);
            }
            if (string.IsNullOrWhiteSpace(dto.Name))
                throw new InvalidDataException("动作没有名字，无法导入");

            int files = 0, executables = 0;
            string filesDir = Path.Combine(staging, "files");
            if (Directory.Exists(filesDir))
            {
                foreach (string file in Directory.EnumerateFiles(filesDir, "*", SearchOption.AllDirectories))
                {
                    files++;
                    if (ExecExtensions.Contains(Path.GetExtension(file))) executables++;
                }
            }

            List<PackagedDependency> packages = LoadPackages(staging);
            var resolver = PackageResolver(packages);
            Dictionary<string, SubActionDef> stored = StoredImportHashes();
            Dictionary<string, string> packagedIcons = LoadPackagedIcons(staging);
            List<string> missingIcons = FindMissingCustomIcons(dto, packages, packagedIcons);

            var dependencies = new List<ActionDependencyInfo>();
            int dependencyFiles = 0, dependencyExecutables = 0;

            foreach (PackagedDependency package in packages)
            {
                int depFileCount = 0, depExecutables = 0;
                if (Directory.Exists(package.FilesDir))
                {
                    foreach (string file in Directory.EnumerateFiles(
                                 package.FilesDir, "*", SearchOption.AllDirectories))
                    {
                        depFileCount++;
                        if (ExecExtensions.Contains(Path.GetExtension(file))) depExecutables++;
                    }
                }

                string hash = SubActionStore.ImportHash(package.Def, package.FilesDir, resolver);
                dependencies.Add(new ActionDependencyInfo
                {
                    Name = string.IsNullOrWhiteSpace(package.Def.Name)
                        ? package.Declared.Id
                        : package.Def.Name,
                    InputCount = package.Def.Variables.Count(v => v.Direction == VariableDirection.input),
                    OutputCount = package.Def.Variables.Count(v => v.Direction == VariableDirection.output),
                    FileCount = depFileCount,
                    Reused = stored.ContainsKey(hash),
                });
                dependencyFiles += depFileCount;
                dependencyExecutables += depExecutables;
            }

            return new ActionImportPreview
            {
                StagingDir = staging,
                Name = dto.Name.Trim(),
                AppVersion = manifest.AppVersion,
                FileCount = files,
                ExecutableCount = executables,
                SizeBytes = DirSize(staging),
                Dependencies = dependencies,
                MissingCustomIcons = missingIcons,
                DependencyFileCount = dependencyFiles,
                DependencyExecutableCount = dependencyExecutables,
            };
        }
        catch
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch { /* 清理失败忽略 */ }
            throw;
        }
    }

    private static bool IsSafePackageKey(string? key)
    {
        key = (key ?? "").Trim();
        if (key.Length == 0 || key.Length > 40) return false;
        return key.All(c => char.IsLetterOrDigit(c) || c is '_' or '-');
    }

    /// <summary>
    /// 把预检解压出来的动作搬进动作库：换新 Id / 名字，<c>files/</c> 一起复制。
    /// </summary>
    /// <remarks>只写文件，不登记、不落盘；调用方随后走 <see cref="ConfigStore.AddAction"/> + <c>Save</c>。</remarks>
    public static ActionDto ImportActionAt(string anchorPath, ActionImportPreview preview,
        string actionId, string name) =>
        ImportActionAt(anchorPath, preview, actionId, name, out _);

    /// <summary>
    /// 同 <see cref="ImportActionAt(string, ActionImportPreview, string, string)"/>，
    /// 额外返回本次新建的公共子动作 Id（调用方 AddAction 失败时据此回滚）。
    /// </summary>
    public static ActionDto ImportActionAt(string anchorPath, ActionImportPreview preview,
        string actionId, string name, out IReadOnlyList<string> createdSubActionIds)
    {
        if (preview == null) throw new ArgumentNullException(nameof(preview));
        if (!ActionStore.IsSafeId(actionId))
            throw new ActionException("动作 Id 不能当目录名：" + actionId);
        if (string.IsNullOrWhiteSpace(name))
            throw new ActionException("动作名不能为空");

        string actionJson = Path.Combine(preview.StagingDir, "action.json");
        ActionDto dto = JsonSerializer.Deserialize<ActionDto>(
                            File.ReadAllText(actionJson, Encoding.UTF8), ConfigBundle.Options)
                        ?? throw new InvalidDataException("action.json 是空的");

        var created = new List<string>();
        try
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            ImportDependencies(preview.StagingDir, map, created);

            // 先改导入的子动作之间的引用，再改动作；复用的子动作已经是目标机现状，不动。
            foreach (string id in created)
            {
                SubActionDef def = SubActionStore.Load(id)
                    ?? throw new InvalidDataException($"刚导入的子动作读不出来：{id}");
                string root = SubActionStore.FilesDir(id);
                if (SubActionRefRewriter.Apply(def, map, resourceRoot: root) > 0) SubActionStore.Save(def);
                VerifyRefs(def, root);
            }

            var localIds = new HashSet<string>(
                dto.Program?.SubActions.Select(s => (s.Id ?? "").Trim()).Where(s => s.Length > 0)
                ?? Enumerable.Empty<string>(),
                StringComparer.OrdinalIgnoreCase);

            if (dto.Program != null)
            {
                string actionFiles = Path.Combine(preview.StagingDir, "files");
                SubActionRefRewriter.Apply(dto.Program, map, localIds, actionFiles);
                VerifyRefs(dto.Program, localIds, actionFiles);
            }

            // 自定义图标：包内 icons/<file>.png 若本机没有同 hash 文件则复制进全局 icons/；缺文件则动作图标回退 app。
            Dictionary<string, string> packagedIcons = LoadPackagedIcons(preview.StagingDir);
            foreach (var (sha16, path) in packagedIcons)
                if (!IconStore.Exists(sha16))
                    IconStore.InstallPackaged(path, sha16, out _);

            dto.Id = actionId;
            dto.Name = name.Trim();
            dto.Icon = string.IsNullOrWhiteSpace(dto.Icon) ? IconCatalog.Default : dto.Icon;
            if (IconStore.IsCustomLike(dto.Icon)
                && (!IconStore.TryParse(dto.Icon, out string importedSha) || !IconStore.Exists(importedSha)))
            {
                AppLog.Warn("Import", $"动作包缺少自定义图标 {dto.Icon}，导入后回退默认图标");
                dto.Icon = IconCatalog.Default;
            }
            if (dto.Program != null)
            {
                dto.Program.Id = actionId;
                dto.Program.Name = dto.Name;
                dto.Program.Icon = dto.Icon;
            }

            // files/ 可能不存在（纯动作没有素材）；CopyFilesFrom 自带跨动作硬链接去重。
            string filesDir = Path.Combine(preview.StagingDir, "files");
            if (Directory.Exists(filesDir))
                ActionStore.CopyFilesFrom(anchorPath, actionId, filesDir);

            createdSubActionIds = created;
            return dto;
        }
        catch
        {
            RollbackImportedSubActions(created);
            throw;
        }
    }

    /// <summary>包内 <c>icons/</c> 里的规范化 PNG：按内容哈希建 <c>sha16 → 路径</c> 映射。</summary>
    private static Dictionary<string, string> LoadPackagedIcons(string staging)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        string dir = Path.Combine(staging, "icons");
        if (!Directory.Exists(dir)) return map;
        foreach (string file in Directory.EnumerateFiles(dir, "*.png", SearchOption.TopDirectoryOnly))
        {
            try
            {
                if (new FileInfo(file).Length > IconStore.MaxFileBytes * 2) continue;
                string sha16 = IconStore.Sha16OfContent(File.ReadAllBytes(file));
                map.TryAdd(sha16, file);
            }
            catch (Exception ex)
            {
                AppLog.Warn("Import", $"读取动作包里的图标失败（{Path.GetFileName(file)}）：{ex.Message}");
            }
        }

        return map;
    }

    /// <summary>动作 / 动作内子动作 / 本地子动作 / 依赖引用的 custom: 中，本机和包内都找不到的那些。</summary>
    private static List<string> FindMissingCustomIcons(ActionDto dto, List<PackagedDependency> packages,
        Dictionary<string, string> packagedIcons) =>
        FindMissingCustomIcons(new[] { dto }, packages, packagedIcons);

    /// <summary>一组动作（动作组包）/ 公共子动作依赖引用的 custom: 中，本机和包内都找不到的那些。</summary>
    private static List<string> FindMissingCustomIcons(IEnumerable<ActionDto> actions,
        List<PackagedDependency> packages, Dictionary<string, string> packagedIcons)
    {
        var refs = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Add(string? icon)
        {
            string value = (icon ?? "").Trim();
            if (!IconStore.IsCustomLike(value)) return;
            if (seen.Add(value)) refs.Add(value);
        }

        foreach (ActionDto dto in actions)
        {
            Add(dto.Icon);
            Add(dto.Program?.Icon);
            if (dto.Program != null)
                foreach (SubActionDef local in dto.Program.SubActions) Add(local.Icon);
        }
        foreach (PackagedDependency package in packages) Add(package.Def.Icon);

        var missing = new List<string>();
        foreach (string reference in refs)
        {
            if (IconStore.TryParse(reference, out string sha16)
                && (packagedIcons.ContainsKey(sha16) || IconStore.Exists(sha16)))
                continue;
            missing.Add(reference);
        }

        return missing;
    }

    /// <summary>解析包里的公共子动作依赖：校验 key / id / 定义，读素材目录路径。</summary>
    private static List<PackagedDependency> LoadPackages(string staging)
    {
        string manifestPath = Path.Combine(staging, "manifest.json");
        var manifest = JsonSerializer.Deserialize<Manifest>(
            File.ReadAllText(manifestPath, Encoding.UTF8), ManifestOpt)
            ?? throw new InvalidDataException("动作清单解析失败");

        var packages = new List<PackagedDependency>();
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (ActionDependency declared in manifest.Dependencies ?? new List<ActionDependency>())
        {
            if (!IsSafePackageKey(declared.Key) || !seenKeys.Add(declared.Key))
                throw new InvalidDataException("动作包里的依赖 key 不合法或重复：" + declared.Key);
            if (string.IsNullOrWhiteSpace(declared.Id) || !seenIds.Add(declared.Id))
                throw new InvalidDataException("动作包里的依赖 id 不合法或重复：" + declared.Id);

            string dir = Path.Combine(staging, "subactions", declared.Key);
            string json = Path.Combine(dir, "subaction.json");
            if (!File.Exists(json))
                throw new InvalidDataException($"动作包缺少依赖文件：subactions/{declared.Key}/subaction.json");

            SubActionDef def;
            try
            {
                def = JsonSerializer.Deserialize<SubActionDef>(
                          File.ReadAllText(json, Encoding.UTF8), SubActionStore.JsonOptions)
                      ?? throw new InvalidDataException("subaction.json 是空的");
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException(
                    $"依赖 {declared.Key} 的定义解析失败：{ex.Message}", ex);
            }

            packages.Add(new PackagedDependency(declared, def, Path.Combine(dir, "files")));
        }

        return packages;
    }

    /// <summary>包内 id 先在包里找，包外的落回本机子动作库；给导入哈希解析依赖用。</summary>
    private static Func<string, (SubActionDef Def, string? FilesDir)?> PackageResolver(
        List<PackagedDependency> packages)
    {
        var byOldId = new Dictionary<string, PackagedDependency>(StringComparer.OrdinalIgnoreCase);
        foreach (PackagedDependency package in packages) byOldId[package.Declared.Id] = package;

        return id =>
        {
            if (byOldId.TryGetValue(id, out PackagedDependency? local))
                return (local.Def, local.FilesDir);

            SubActionDef? stored = SubActionStore.Load(id);
            return stored == null ? null : (stored, SubActionStore.FilesDir(id));
        };
    }

    /// <summary>本机现有子动作按导入哈希建索引（一次算完，整包判断复用）。</summary>
    private static Dictionary<string, SubActionDef> StoredImportHashes()
    {
        var index = new Dictionary<string, SubActionDef>(StringComparer.OrdinalIgnoreCase);
        var resolve = StoreResolver();
        foreach (SubActionDef stored in SubActionStore.LoadAll())
        {
            try
            {
                index.TryAdd(
                    SubActionStore.ImportHash(stored, SubActionStore.FilesDir(stored.Id), resolve),
                    stored);
            }
            catch (Exception ex)
            {
                AppLog.Warn("Import", $"计算子动作 {stored.Id} 的导入哈希失败：{ex.Message}");
            }
        }

        return index;
    }

    private static Func<string, (SubActionDef Def, string? FilesDir)?> StoreResolver() => id =>
    {
        SubActionDef? stored = SubActionStore.Load(id);
        return stored == null ? null : (stored, SubActionStore.FilesDir(id));
    };

    private static void ImportDependencies(string staging, Dictionary<string, string> map,
        List<string> created)
    {
        List<PackagedDependency> packages = LoadPackages(staging);
        if (packages.Count == 0) return;

        var resolver = PackageResolver(packages);
        Dictionary<string, SubActionDef> stored = StoredImportHashes();

        // 导入哈希与 id 无关：整包一次判断复用，环里的成员也能对上，不依赖拓扑顺序。
        foreach (PackagedDependency package in packages)
        {
            string hash = SubActionStore.ImportHash(package.Def, package.FilesDir, resolver);
            if (stored.TryGetValue(hash, out SubActionDef? existing))
                map[package.Declared.Id] = existing.Id;
        }

        // 剩下的是要新建的：先分配新 id，引用才能一次改到位。
        var pending = packages.Where(p => !map.ContainsKey(p.Declared.Id)).ToList();
        foreach (PackagedDependency package in pending)
        {
            string newId = SubActionStore.NewId();
            map[package.Declared.Id] = newId;
            created.Add(newId);
        }

        // 被调用方先落盘、调用方后落盘；环里的成员互指也能各自拿到最终 id。
        var names = new HashSet<string>(
            SubActionStore.LoadAll().Select(d => d.Name), StringComparer.OrdinalIgnoreCase);
        foreach (int index in DependencyOrder(pending))
        {
            PackagedDependency package = pending[index];
            SubActionDef def = package.Def.Clone();
            def.Id = map[package.Declared.Id];
            def.Name = CopyNaming.Unique(
                string.IsNullOrWhiteSpace(def.Name) ? package.Declared.Id : def.Name, names);
            names.Add(def.Name);

            SubActionRefRewriter.Apply(def, map, resourceRoot: package.FilesDir);
            SubActionStore.Save(def, createNew: true, sourceFilesDir: package.FilesDir);
        }
    }

    private static List<int> DependencyOrder(List<PackagedDependency> packages)
    {
        var byOldId = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < packages.Count; i++) byOldId[packages[i].Declared.Id] = i;

        var order = new List<int>();
        var state = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        void Visit(int index)
        {
            string oldId = packages[index].Declared.Id;
            if (state.TryGetValue(oldId, out int mark) && mark != 0) return;

            state[oldId] = 1;
            foreach (var (target, _) in SubActionRefs.Of(packages[index].Def, packages[index].FilesDir))
            {
                if (string.Equals(target, oldId, StringComparison.OrdinalIgnoreCase)) continue;
                if (byOldId.TryGetValue(target, out int child)) Visit(child);
            }
            state[oldId] = 2;
            order.Add(index);
        }

        for (int i = 0; i < packages.Count; i++) Visit(i);
        return order;
    }

    private static void VerifyRefs(ActionProgram program, ISet<string>? localIds, string? resourceRoot)
    {
        foreach (var (id, where) in SubActionRefs.Of(program, resourceRoot))
        {
            if (localIds != null && localIds.Contains(id)) continue;
            if (SubActionStore.Load(id) == null)
                throw new InvalidDataException($"动作包导入后仍找不到子动作：{id}（{where}）");
        }
    }

    private static void VerifyRefs(SubActionDef def, string? resourceRoot)
    {
        foreach (var (id, where) in SubActionRefs.Of(def, resourceRoot))
            if (SubActionStore.Load(id) == null)
                throw new InvalidDataException($"动作包导入后仍找不到子动作：{id}（{where}）");
    }

    /// <summary>回滚本次导入新建的公共子动作（复用的不动）。</summary>
    public static void RollbackImportedSubActions(IEnumerable<string> ids)
    {
        foreach (string id in ids)
        {
            try { SubActionStore.Delete(id); }
            catch (Exception ex) { AppLog.Warn("Import", $"回滚子动作 {id} 失败：{ex.Message}"); }
        }
        SubActionStore.Invalidate();
    }

    /// <summary>导入一个单动作包：新 Id + 可避重名的名字，文件写进当前动作库（执行器侧）。</summary>
    public static ActionDto ImportAction(string srcPath) => ImportAction(srcPath, out _);

    public static ActionDto ImportAction(string srcPath, out IReadOnlyList<string> createdSubActionIds)
    {
        ActionImportPreview preview = InspectAction(srcPath);
        try
        {
            string actionId = ActionRegistry.NextId();
            string name = CopyNaming.Unique(preview.Name,
                ActionRegistry.All.Select(a => a.Name));
            return ImportActionAt(ConfigStore.Anchor, preview, actionId, name, out createdSubActionIds);
        }
        finally
        {
            CleanupAction(preview);
        }
    }

    /// <summary>清掉单动作预检留下的临时目录（<see cref="InspectAction"/> 的 staging）。</summary>
    public static void CleanupAction(ActionImportPreview? preview)
    {
        if (preview == null) return;
        try
        {
            if (Directory.Exists(preview.StagingDir)) Directory.Delete(preview.StagingDir, true);
        }
        catch
        {
            // 文件可能仍被占用：留给系统临时目录清理。
        }
    }

    // ============ 导入：预检 ============
    /// <summary>解压并校验备份，返回安全扫描信息；不改动任何现有数据。失败抛 <see cref="InvalidDataException"/>。</summary>
    public static ImportPreview Inspect(string srcPath)
    {
        if (!File.Exists(srcPath)) throw new FileNotFoundException("备份文件不存在", srcPath);
        string staging = Path.Combine(Path.GetTempPath(), "ltools-import-" + IdFactory.ShortId(4));
        try
        {
            // .NET 的 ExtractToDirectory 内置 zip-slip（路径越界）校验，越界条目会抛异常
            ZipFile.ExtractToDirectory(srcPath, staging);

            string manifestPath = Path.Combine(staging, "manifest.json");
            if (!File.Exists(manifestPath)) throw new InvalidDataException("不是有效的 LTools 备份：缺少 manifest.json");
            FullBackupManifest manifest = ParseFullBackupManifest(File.ReadAllText(manifestPath, Encoding.UTF8));

            // zip 里的条目必须都属于清单声明的项（阻止隐藏携带未选数据）。
            VerifyDeclaredEntries(srcPath, manifest);

            string anchor = StagedAnchor(staging);
            if (manifest.Items.Any(i => i.Id == BackupCatalog.Core))
                Directory.CreateDirectory(Path.Combine(staging, "actions"));

            var declaredDefs = BackupCatalog.Ordered(manifest.Items.Select(i => i.Id));
            var warnings = new List<string>();
            AppConfig? coreCfg = null;
            foreach (BackupItemDef def in declaredDefs)
            {
                ItemCheck check = CheckBackupItem(def, staging, anchor, forImport: true);
                ThrowIfImportProblems(def, check);
                if (def.Id == BackupCatalog.Core) coreCfg = check.Config;
                foreach (string warning in check.Warnings)
                    if (!warnings.Contains(warning)) warnings.Add(warning);
            }

            var refs = new List<string>();
            foreach (var a in coreCfg?.Actions ?? new List<ActionDto>())
            {
                foreach (string s in ActionReferences.ResourcePaths(a))
                {
                    if (string.IsNullOrWhiteSpace(s)) continue;
                    if (s.Replace('\\', '/').Contains("resources", StringComparison.OrdinalIgnoreCase))
                        refs.Add($"{a.Name} — {Truncate(s, 60)}");
                }
            }

            // 可执行文件扫描：整个解压目录（动作 / 资源 / 子动作 / 指南 / 暂存区都可能放脚本）。
            int execCount = 0;
            foreach (var f in Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories))
                if (ExecExtensions.Contains(Path.GetExtension(f))) execCount++;

            return new ImportPreview
            {
                StagingDir = staging,
                SourceName = Path.GetFileName(srcPath),
                Manifest = new BackupManifestInfo
                {
                    AppVersion = manifest.AppVersion,
                    CreatedAt = manifest.CreatedAt,
                    Items = manifest.Items,
                },
                Items = manifest.Items,
                Warnings = warnings,
                ExecutableCount = execCount,
                ResourceActionRefs = refs,
                SizeBytes = DirSize(staging),
                ActionCount = coreCfg?.Actions?.Count ?? 0,
                ActionGroupCount = coreCfg?.ActionGroups?.Groups?.Count ?? 0,
                SceneCount = coreCfg?.Panel?.Global?.Scenes.Count ?? 0,
            };
        }
        catch
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch { /* 清理失败忽略 */ }
            throw;
        }
    }

    private static FullBackupManifest ParseFullBackupManifest(string text)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(text); }
        catch (JsonException ex) { throw new InvalidDataException("manifest.json 解析失败：" + ex.Message, ex); }
        using (doc)
        {
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("manifest.json 解析失败：不是对象");

            string format = GetStringProperty(root, "format") ?? "";
            if (string.Equals(format, ActionGroupFormatId, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("这是动作组文件（.ltag），不是完整备份；请在「设置 → 动作 → 动作组」里导入");
            if (string.Equals(format, ActionFormatId, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("这是单个动作包（.ltact），不是完整备份；请在「动作管理」里用「导入动作」导入");
            if (!string.Equals(format, FormatId, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("不是有效的 LTools 备份：格式标识不符");

            if (!TryGetProperty(root, "formatVersion", out JsonElement versionEl)
                || versionEl.ValueKind != JsonValueKind.Number || !versionEl.TryGetInt32(out int version))
                throw new InvalidDataException("manifest.json 的格式版本无效");
            if (version == 1)
                throw new InvalidDataException("备份格式版本过旧（v1 无选择清单，当前仅支持 v2），请用新版 LTools 重新导出备份");
            if (version < 1)
                throw new InvalidDataException("备份格式版本过旧（当前仅支持 v2），请用新版 LTools 重新导出备份");
            if (version > FormatVersion)
                throw new InvalidDataException("备份来自更新版本，请升级 LTools 后再导入");

            if (!TryGetProperty(root, "items", out JsonElement itemsEl) || itemsEl.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("备份清单 items 缺失或格式不正确");

            var manifest = new FullBackupManifest
            {
                Format = format,
                FormatVersion = version,
                AppVersion = GetStringProperty(root, "appVersion") ?? "",
                CreatedAt = GetStringProperty(root, "createdAt") ?? "",
            };
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (JsonElement itemEl in itemsEl.EnumerateArray())
            {
                if (itemEl.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException("备份清单 items 含非法条目");
                string id = (GetStringProperty(itemEl, "id") ?? "").Trim();
                if (id.Length == 0)
                    throw new InvalidDataException("备份清单 items 含缺少 id 的条目");
                if (!TryGetProperty(itemEl, "version", out JsonElement itemVersionEl)
                    || itemVersionEl.ValueKind != JsonValueKind.Number
                    || !itemVersionEl.TryGetInt32(out int itemVersion))
                    throw new InvalidDataException($"备份项「{id}」缺少版本号");

                BackupItemDef? def = BackupCatalog.Find(id);
                if (def == null)
                    throw new InvalidDataException($"备份包含当前版本不识别的项「{id}」，请升级 LTools 后再导入");
                if (!seen.Add(def.Id))
                    throw new InvalidDataException($"备份清单包含重复的项「{def.Id}」，无法导入");
                if (itemVersion < 1 || itemVersion > def.Version)
                    throw new InvalidDataException($"备份项「{def.Id}」的版本 {itemVersion} 不受支持，请升级 LTools 后再导入");

                manifest.Items.Add(new BackupItemEntry { Id = def.Id, Version = itemVersion });
            }
            if (manifest.Items.Count == 0)
                throw new InvalidDataException("备份清单没有声明任何项，无法导入");
            return manifest;
        }
    }

    private static bool TryGetProperty(JsonElement obj, string name, out JsonElement value)
    {
        foreach (JsonProperty property in obj.EnumerateObject())
        {
            if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
            value = property.Value;
            return true;
        }
        value = default;
        return false;
    }

    private static string? GetStringProperty(JsonElement obj, string name) =>
        TryGetProperty(obj, name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static void VerifyDeclaredEntries(string srcPath, FullBackupManifest manifest)
    {
        var declared = new HashSet<string>(manifest.Items.Select(i => i.Id), StringComparer.OrdinalIgnoreCase);
        var allowedConfigs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (declared.Contains(BackupCatalog.Core))
            foreach (string f in BackupCatalog.Find(BackupCatalog.Core)!.ConfigFiles) allowedConfigs.Add(f);
        if (declared.Contains(BackupCatalog.Settings))
            foreach (string f in BackupCatalog.Find(BackupCatalog.Settings)!.ConfigFiles) allowedConfigs.Add(f);

        using ZipArchive zip = ZipFile.OpenRead(srcPath);
        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            string normalized = entry.FullName.Replace('\\', '/').TrimEnd('/');
            if (normalized.Length == 0) continue;
            if (normalized.Split('/').Any(seg => seg == ".." || seg == "."))
                throw new InvalidDataException("备份包含非法路径条目：" + entry.FullName);
            if (string.Equals(normalized, "manifest.json", StringComparison.OrdinalIgnoreCase)) continue;

            bool allowed = false;
            if (normalized.StartsWith("configs/", StringComparison.OrdinalIgnoreCase))
            {
                string file = normalized["configs/".Length..];
                allowed = !file.Contains('/') && allowedConfigs.Contains(file);
            }
            else
            {
                foreach (string itemId in declared)
                {
                    BackupItemDef? def = BackupCatalog.Find(itemId);
                    if (def == null) continue;
                    if (def.Dirs.Any(d =>
                            string.Equals(normalized, d, StringComparison.OrdinalIgnoreCase)
                            || normalized.StartsWith(d + "/", StringComparison.OrdinalIgnoreCase)))
                    {
                        allowed = true;
                        break;
                    }
                    if (!string.IsNullOrEmpty(def.PreferencePath)
                        && string.Equals(normalized, def.PreferencePath, StringComparison.OrdinalIgnoreCase))
                    {
                        allowed = true;
                        break;
                    }
                }
            }
            if (!allowed)
                throw new InvalidDataException($"备份包含清单未声明的数据：{entry.FullName}");
        }
    }

    // ============ 导入：执行替换 ============

    private sealed class ImportDomain
    {
        public string Key { get; init; } = "";
        public string StagedDir { get; init; } = "";
        public string TargetDir { get; init; } = "";

        /// <summary>configs/ 按域文件部分合并：只替换包内声明的域文件，本机未声明的域文件原样保留。</summary>
        public bool IsConfig { get; init; }
        public IReadOnlyList<string> DeclaredConfigFiles { get; init; } = Array.Empty<string>();
        public Dictionary<string, byte[]> PreservedConfigFiles { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 按包内声明项逐项替换：只替换声明的项目，未声明项目保持本机原样。
    /// 先全部复制到目标同卷的 <c>.import-*</c> 并校验，再逐个原子换入；被替换的旧目录按次归组移进
    /// <c>backups/import/&lt;时间戳-短id&gt;/&lt;域文件夹&gt;</c>，失败按反序回滚并清掉空组。
    /// </summary>
    public static ImportResult Import(ImportPreview preview)
    {
        if (preview == null) throw new ArgumentNullException(nameof(preview));
        string ts = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        string token = ts + "-" + IdFactory.ShortId(4);
        string cfgPath = ConfigLocator.FindPath();

        List<ImportDomain> domains = BuildImportDomains(preview, cfgPath);
        if (domains.Count == 0)
            throw new InvalidDataException("备份预览里没有可导入的项目，无法导入");
        ImportDomain? configDomain = domains.FirstOrDefault(d => d.IsConfig);
        if (configDomain != null && !Directory.Exists(configDomain.StagedDir))
            throw new InvalidDataException("导入暂存目录里的配置已不存在，请重新选择备份文件");

        var staged = new List<(ImportDomain Domain, string Path)>();
        try
        {
            foreach (ImportDomain domain in domains)
            {
                string stage = domain.TargetDir + ".import-" + token;
                if (File.Exists(stage) || Directory.Exists(stage))
                    throw new IOException("临时目录已存在：" + stage);
                Directory.CreateDirectory(stage);
                staged.Add((domain, stage));
                if (domain.IsConfig)
                {
                    PrepareConfigStage(domain, stage);
                    VerifyConfigStage(domain, stage);
                }
                else if (IsPreferenceDomain(domain.Key))
                {
                    PreparePreferenceStage(domain, stage);
                    VerifyPreferenceStage(domain.Key, domain.StagedDir, stage);
                }
                else
                {
                    if (Directory.Exists(domain.StagedDir)) CopyDir(domain.StagedDir, stage);
                    if (domain.Key == "state") PreserveCurrentWorkerToken(domain.TargetDir, stage);
                    // 复制完整后才允许换入；state 的 worker.token 保留本机当前值，不校验它
                    VerifyTree(domain.StagedDir, stage, domain.Key == "state" ? "worker.token" : null);
                }
            }
        }
        catch (Exception ex)
        {
            foreach (var item in staged) TryDeleteDirectory(item.Path);
            throw new InvalidOperationException("导入准备失败（现有数据未改动）：" + ex.Message, ex);
        }

        // (target, backup)：换入过程中一旦有失败，按反序删除新目录并把导入备份组里的旧目录移回
        var swaps = new List<(string Target, string? Backup)>();
        string? groupDir = null;
        try
        {
            foreach (var item in staged)
            {
                string target = item.Domain.TargetDir;
                string? backup = null;
                if (Directory.Exists(target))
                {
                    groupDir ??= CreateImportBackupGroup(ts, token);
                    backup = ImportBackupPath(groupDir, target);
                    Directory.Move(target, backup); // 同卷改名，原子
                }
                else if (File.Exists(target))
                {
                    throw new IOException("目标位置是文件，无法替换为目录：" + target);
                }

                swaps.Add((target, backup));
                Directory.Move(item.Path, target); // 同卷改名，原子换入
            }

            // 换入后再按暂存源校验一遍目标树，并确认新配置可解析
            foreach (var item in staged)
            {
                if (item.Domain.IsConfig)
                {
                    VerifyConfigStage(item.Domain, item.Domain.TargetDir);
                }
                else if (IsPreferenceDomain(item.Domain.Key))
                {
                    VerifyPreferenceStage(item.Domain.Key, item.Domain.StagedDir, item.Domain.TargetDir);
                    if (item.Domain.Key == ApiDomain)
                        ApiAcl.Protect(Path.Combine(item.Domain.TargetDir, ApiPrefsFile));
                }
                else
                {
                    VerifyTree(item.Domain.StagedDir, item.Domain.TargetDir,
                        item.Domain.Key == "state" ? "worker.token" : null);
                }
            }

            try
            {
                AppConfig.LoadStrict(cfgPath);
            }
            catch (Exception ex)
            {
                throw new InvalidDataException("导入后的配置无法读取：" + ex.Message, ex);
            }

            SubActionStore.Invalidate();
            DraftSubActionIndex.Invalidate();
            RuntimeRefresh.InvalidateDataCaches();
        }
        catch (Exception ex)
        {
            List<string> failures = RollbackImport(swaps);
            foreach (var item in staged) TryDeleteDirectory(item.Path);
            if (groupDir != null) TryDeleteEmptyImportBackupGroup(groupDir);
            if (failures.Count > 0)
            {
                throw new InvalidOperationException(
                    "导入失败，且回滚未完全成功：" + ex.Message + "；" + string.Join("；", failures), ex);
            }
            throw new InvalidOperationException("导入失败，已回滚到导入前状态：" + ex.Message, ex);
        }

        foreach (var item in staged) TryDeleteDirectory(item.Path);
        string groupName = "";
        if (groupDir != null)
        {
            groupName = Path.GetFileName(groupDir);
            WriteImportBackupMeta(groupDir, preview.SourceName);
        }
        // 导入成功后再清理更早的导入备份：回滚还需要本组旧目录，所以放在 try 之后。
        PruneOldBackups(ImportBackupsToKeep, groupName.Length > 0 ? groupName : null);

        return new ImportResult
        {
            Timestamp = ts,
            BackupGroup = groupName,
            Items = preview.Items.Select(i => i.Id).ToList(),
            Domains = domains
                .Select(d => Path.GetFileName(Path.TrimEndingDirectorySeparator(d.TargetDir)))
                .ToList(),
            Warnings = preview.Warnings.ToList(),
            ActionCount = preview.ActionCount,
            ActionGroupCount = preview.ActionGroupCount,
            SceneCount = preview.SceneCount,
        };
    }

    /// <summary>备份文件里的配置锚点：<c>&lt;staging&gt;/LTools.json</c>（其同级 <c>configs/</c> 才是备份的配置）。</summary>
    private static string StagedAnchor(string staging) => Path.Combine(staging, "LTools.json");

    private static List<ImportDomain> BuildImportDomains(ImportPreview preview, string cfgPath)
    {
        bool core = preview.HasItem(BackupCatalog.Core);
        bool settings = preview.HasItem(BackupCatalog.Settings);
        string stagedRoot = preview.StagingDir;
        string stagedConfigDir = ConfigBundle.ConfigDir(StagedAnchor(stagedRoot));
        var list = new List<ImportDomain>();

        if (core || settings)
        {
            var declared = new List<string>();
            if (core) declared.AddRange(BackupCatalog.Find(BackupCatalog.Core)!.ConfigFiles);
            if (settings) declared.AddRange(BackupCatalog.Find(BackupCatalog.Settings)!.ConfigFiles);
            list.Add(new ImportDomain
            {
                Key = "config",
                StagedDir = stagedConfigDir,
                TargetDir = ConfigBundle.ConfigDir(cfgPath),
                IsConfig = true,
                DeclaredConfigFiles = declared,
            });
        }
        if (preview.HasItem(BackupCatalog.Ai))
            list.Add(new ImportDomain
            {
                Key = AiDomain, StagedDir = Path.Combine(stagedRoot, AiDomain), TargetDir = AppPaths.AiDir,
            });
        if (preview.HasItem(BackupCatalog.Api))
            list.Add(new ImportDomain
            {
                Key = ApiDomain, StagedDir = Path.Combine(stagedRoot, ApiDomain), TargetDir = AppPaths.ApiDir,
            });
        if (core)
        {
            list.Add(new ImportDomain
            {
                Key = "actions", StagedDir = Path.Combine(stagedRoot, "actions"),
                TargetDir = ActionStore.Root(cfgPath),
            });
            list.Add(new ImportDomain
            {
                Key = "resources", StagedDir = Path.Combine(stagedRoot, "resources"),
                TargetDir = AppPaths.ResourceDir,
            });
        }
        if (preview.HasItem(BackupCatalog.Notes))
            list.Add(new ImportDomain
            {
                Key = "notes", StagedDir = Path.Combine(stagedRoot, "速记"), TargetDir = AppPaths.NotesDir,
            });
        if (preview.HasItem(BackupCatalog.Guides))
            list.Add(new ImportDomain
            {
                Key = "guides", StagedDir = Path.Combine(stagedRoot, "guides"), TargetDir = AppPaths.GuidesDir,
            });
        if (core)
            list.Add(new ImportDomain
            {
                Key = "staging", StagedDir = Path.Combine(stagedRoot, "staging"), TargetDir = DraftStore.Root,
            });
        if (preview.HasItem(BackupCatalog.State))
            list.Add(new ImportDomain
            {
                Key = "state", StagedDir = Path.Combine(stagedRoot, "state"), TargetDir = AppPaths.StateDir,
            });
        if (core)
            list.Add(new ImportDomain
            {
                Key = "subactions", StagedDir = Path.Combine(stagedRoot, "subactions"),
                TargetDir = SubActionStore.DirectoryPath,
            });
        if (preview.HasItem(BackupCatalog.Captures))
            list.Add(new ImportDomain
            {
                Key = "captures", StagedDir = Path.Combine(stagedRoot, "captures"), TargetDir = CaptureCatalog.Root,
            });
        if (preview.HasItem(BackupCatalog.Pins))
            list.Add(new ImportDomain
            {
                Key = "pins", StagedDir = Path.Combine(stagedRoot, "pins"), TargetDir = PinStore.Root,
            });
        if (core)
            list.Add(new ImportDomain
            {
                Key = "icons", StagedDir = Path.Combine(stagedRoot, "icons"), TargetDir = AppPaths.IconsDir,
            });
        return list;
    }

    /// <summary>configs/ 部分合并：包内声明的域文件复制进来，本机未声明的域文件原样保留。</summary>
    private static void PrepareConfigStage(ImportDomain domain, string stage)
    {
        foreach (string file in domain.DeclaredConfigFiles)
        {
            string src = Path.Combine(domain.StagedDir, file);
            if (!File.Exists(src))
                throw new InvalidDataException($"备份缺少 configs/{file}");
            File.Copy(src, Path.Combine(stage, file), overwrite: true);
        }

        var declared = new HashSet<string>(domain.DeclaredConfigFiles, StringComparer.OrdinalIgnoreCase);
        foreach (string file in ConfigBundle.DomainFiles)
        {
            if (declared.Contains(file)) continue;
            string local = Path.Combine(domain.TargetDir, file);
            if (!File.Exists(local)) continue;
            byte[] bytes = File.ReadAllBytes(local);
            domain.PreservedConfigFiles[file] = bytes;
            File.WriteAllBytes(Path.Combine(stage, file), bytes);
        }
    }

    /// <summary>校验配置暂存 / 换入后的结果：声明文件与包内一致，保留的本机域文件字节未被改写。</summary>
    private static void VerifyConfigStage(ImportDomain domain, string checkDir)
    {
        foreach (string file in domain.DeclaredConfigFiles)
        {
            string src = Path.Combine(domain.StagedDir, file);
            string dst = Path.Combine(checkDir, file);
            if (!File.Exists(src) || !File.Exists(dst))
                throw new InvalidDataException($"配置域文件复制后不齐：configs/{file}");
            if (!FilesByteEqual(src, dst))
                throw new InvalidDataException($"配置域文件复制后内容不一致：configs/{file}");
        }

        foreach (var pair in domain.PreservedConfigFiles)
        {
            string dst = Path.Combine(checkDir, pair.Key);
            if (!File.Exists(dst))
                throw new InvalidDataException($"本机保留的配置域文件丢失：configs/{pair.Key}");
            if (!File.ReadAllBytes(dst).AsSpan().SequenceEqual(pair.Value))
                throw new InvalidDataException($"本机保留的配置域文件被改写：configs/{pair.Key}");
        }
    }

    private static bool FilesByteEqual(string a, string b)
    {
        var ia = new FileInfo(a);
        var ib = new FileInfo(b);
        if (ia.Length != ib.Length) return false;
        return File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b));
    }

    private static bool IsPreferenceDomain(string key) => key is AiDomain or ApiDomain;

    private static string PreferenceFileName(string key) => key == AiDomain ? AiPrefsFile : ApiPrefsFile;

    /// <summary>
    /// 准备 AI 接入 / 本地接口偏好域：备份里只有偏好 JSON（无令牌），这里合并本机现有令牌
    /// （没有 / 读不出来就生成新的），并把目标目录里不属于备份的本地文件（知识包 / 审计 / 调试日志）
    /// 原样带进新目录，避免整体换入时把它们删掉。
    /// </summary>
    private static void PreparePreferenceStage(ImportDomain domain, string stage)
    {
        string fileName = PreferenceFileName(domain.Key);
        string sourceFile = Path.Combine(domain.StagedDir, fileName);
        if (!File.Exists(sourceFile))
            throw new InvalidDataException($"备份缺少 {domain.Key}/{fileName}");

        string targetFile = Path.Combine(domain.TargetDir, fileName);
        string? localToken = null;
        if (File.Exists(targetFile))
        {
            try
            {
                string json = File.ReadAllText(targetFile, Encoding.UTF8);
                localToken = domain.Key == AiDomain
                    ? AiSettings.ParseJson(json).Token?.Trim()
                    : ApiSettings.ParseJson(json).Token?.Trim();
            }
            catch
            {
                // 本机旧文件读坏了：不挡导入，合并时生成新令牌（旧文件会进导入备份组）。
            }
        }

        if (Directory.Exists(domain.TargetDir))
            CopyLocalEntriesExcept(domain.TargetDir, stage, fileName);

        string sourceJson = File.ReadAllText(sourceFile, Encoding.UTF8);
        if (domain.Key == AiDomain)
        {
            AiSettings prefs = AiSettings.ParseBackupJson(sourceJson);
            var merged = new AiSettings
            {
                Enabled = prefs.Enabled,
                AllowRealRun = prefs.AllowRealRun,
                Port = prefs.Port,
                Token = string.IsNullOrWhiteSpace(localToken) ? AiSettings.NewToken() : localToken!,
            };
            merged.SaveTo(Path.Combine(stage, fileName));
        }
        else
        {
            ApiSettings prefs = ApiSettings.ParseBackupJson(sourceJson);
            var merged = new ApiSettings
            {
                Enabled = prefs.Enabled,
                AllowExec = prefs.AllowExec,
                Port = prefs.Port,
                Token = string.IsNullOrWhiteSpace(localToken) ? ApiSettings.NewToken() : localToken!,
            };
            merged.SaveTo(Path.Combine(stage, fileName));
        }
    }

    private static void CopyLocalEntriesExcept(string srcDir, string dstDir, string excludeFile)
    {
        Directory.CreateDirectory(dstDir);
        foreach (string file in Directory.EnumerateFiles(srcDir))
        {
            string name = Path.GetFileName(file);
            if (string.Equals(name, excludeFile, StringComparison.OrdinalIgnoreCase)) continue;
            File.Copy(file, Path.Combine(dstDir, name), overwrite: true);
        }

        foreach (string dir in Directory.EnumerateDirectories(srcDir))
        {
            string name = Path.GetFileName(dir);
            CopyDir(dir, Path.Combine(dstDir, name));
        }
    }

    /// <summary>校验偏好域：源备份（无令牌）与目标（合并后）偏好字段一致，目标令牌非空。</summary>
    private static void VerifyPreferenceStage(string key, string sourceDir, string targetDir)
    {
        string fileName = PreferenceFileName(key);
        string sourceFile = Path.Combine(sourceDir, fileName);
        string targetFile = Path.Combine(targetDir, fileName);
        if (!File.Exists(sourceFile) || !File.Exists(targetFile))
            throw new InvalidDataException($"偏好配置复制后文件不齐：{key}/{fileName}");

        try
        {
            if (key == AiDomain)
            {
                AiSettings expected = AiSettings.ParseBackupJson(File.ReadAllText(sourceFile, Encoding.UTF8));
                AiSettings actual = AiSettings.ParseJson(File.ReadAllText(targetFile, Encoding.UTF8));
                if (actual.Enabled != expected.Enabled || actual.AllowRealRun != expected.AllowRealRun
                    || actual.Port != expected.Port)
                    throw new InvalidDataException("AI 接入偏好与备份不一致：" + targetDir);
                if (string.IsNullOrWhiteSpace(actual.Token))
                    throw new InvalidDataException("AI 接入配置缺少本机令牌：" + targetDir);
            }
            else
            {
                ApiSettings expected = ApiSettings.ParseBackupJson(File.ReadAllText(sourceFile, Encoding.UTF8));
                ApiSettings actual = ApiSettings.ParseJson(File.ReadAllText(targetFile, Encoding.UTF8));
                if (actual.Enabled != expected.Enabled || actual.AllowExec != expected.AllowExec
                    || actual.Port != expected.Port)
                    throw new InvalidDataException("本地接口偏好与备份不一致：" + targetDir);
                if (string.IsNullOrWhiteSpace(actual.Token))
                    throw new InvalidDataException("本地接口配置缺少本机令牌：" + targetDir);
            }
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            throw new InvalidDataException($"偏好配置校验失败（{key}）：{ex.Message}", ex);
        }
    }

    /// <summary>跨进程导入时保留本机当前链路令牌，别让备份里的旧 worker.token 顶掉正在用的那个。</summary>
    private static void PreserveCurrentWorkerToken(string targetDir, string stageDir)
    {
        string live = Path.Combine(targetDir, "worker.token");
        string staged = Path.Combine(stageDir, "worker.token");
        if (File.Exists(live)) File.Copy(live, staged, overwrite: true);
        else if (File.Exists(staged)) File.Delete(staged);
    }

    private static List<string> RollbackImport(List<(string Target, string? Backup)> swaps)
    {
        var failures = new List<string>();
        for (int i = swaps.Count - 1; i >= 0; i--)
        {
            var (target, backup) = swaps[i];
            try
            {
                if (Directory.Exists(target)) Directory.Delete(target, true);
                else if (File.Exists(target)) File.Delete(target);
                if (backup != null && Directory.Exists(backup)) Directory.Move(backup, target);
            }
            catch (Exception ex)
            {
                failures.Add($"回滚 {target} 失败：{ex.Message}");
            }
        }
        return failures;
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, true); }
        catch { /* 清理失败不影响导入结果 */ }
    }

    /// <summary>校验复制后的目录树：相对目录 / 文件清单与文件长度一致（忽略指定顶层文件）。</summary>
    private static void VerifyTree(string src, string dst, string? ignoreTopFile = null)
    {
        static bool Ignored(string rel, string? ignore) =>
            ignore != null && string.Equals(rel, ignore, StringComparison.OrdinalIgnoreCase);

        List<string> Dirs(string root) => !Directory.Exists(root)
            ? new List<string>()
            : Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories)
                .Select(p => Path.GetRelativePath(root, p).Replace('\\', '/'))
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
        List<string> Files(string root, string? ignore) => !Directory.Exists(root)
            ? new List<string>()
            : Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                .Select(p => Path.GetRelativePath(root, p).Replace('\\', '/'))
                .Where(p => !Ignored(p, ignore))
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();

        List<string> srcDirs = Dirs(src), dstDirs = Dirs(dst);
        if (!srcDirs.SequenceEqual(dstDirs, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("复制后的目录结构与备份不一致：" + dst);

        List<string> srcFiles = Files(src, ignoreTopFile), dstFiles = Files(dst, ignoreTopFile);
        if (!srcFiles.SequenceEqual(dstFiles, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("复制后的文件清单与备份不一致：" + dst);

        foreach (string rel in srcFiles)
        {
            var a = new FileInfo(Path.Combine(src, rel));
            var b = new FileInfo(Path.Combine(dst, rel));
            if (b.Length != a.Length)
                throw new InvalidDataException($"复制后文件大小不一致：{rel}（{b.Length} ≠ {a.Length}）");
        }
    }

    /// <summary>清理预检产生的临时目录（导入成功 / 失败 / 用户取消都应调用）。</summary>
    public static void Cleanup(ImportPreview? preview)
    {
        if (preview == null) return;
        try { if (Directory.Exists(preview.StagingDir)) Directory.Delete(preview.StagingDir, true); }
        catch { /* 清理失败忽略 */ }
    }

    // ============ 内部 ============

    private static string AppVersion =>
        System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "0.0.0";

    /// <summary>
    /// 先写 <c>.part-*</c> 临时文件，成功后再替换目标：导出到一半失败不会留下半个 zip。
    /// </summary>
    private static void WriteZip(string destPath, Action<ZipArchive> write)
    {
        string tmp = destPath + ".part-" + IdFactory.ShortId(4);
        try
        {
            using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create)) write(zip);
            if (File.Exists(destPath)) File.Delete(destPath);
            File.Move(tmp, destPath);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* 清理失败忽略 */ }
            throw;
        }
    }

    private static void AddFile(ZipArchive zip, string path, string entryName)
    {
        if (!File.Exists(path)) return;
        zip.CreateEntryFromFile(path, entryName);
    }

    private static void AddText(ZipArchive zip, string entryName, string content)
    {
        var entry = zip.CreateEntry(entryName);
        using var w = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        w.Write(content);
    }

    private static void AddDir(ZipArchive zip, string root, string entryRoot)
    {
        if (!Directory.Exists(root)) return;
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            if (ShouldSkip(Path.GetFileName(file))) continue;
            string rel = Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/');
            zip.CreateEntryFromFile(file, entryRoot + "/" + rel);
        }
    }

    /// <summary>
    /// 跳过现场备份（.bak- / .bad- / .import-）、写了一半的 .tmp 与本机链路令牌，避免把旧副本嵌进新备份。
    /// 导入备份统一在 <c>backups/import/</c> 下，<c>backups/</c> 不在备份白名单里，不会进包。
    /// </summary>
    private static bool ShouldSkip(string name)
        => name.Contains(".bak-", StringComparison.OrdinalIgnoreCase)
           || name.Contains(".bad-", StringComparison.OrdinalIgnoreCase)
           || name.Contains(".import-", StringComparison.OrdinalIgnoreCase)
           || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)
           || string.Equals(name, "worker.token", StringComparison.OrdinalIgnoreCase);

    private static long DirSize(string root)
    {
        if (!Directory.Exists(root)) return 0;
        long total = 0;
        foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            try { total += new FileInfo(f).Length; } catch { /* 忽略单个文件读取失败 */ }
        return total;
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    /// <summary>
    /// 导入成功后的清理：每次导入在 <c>backups/import/</c> 下生成一组旧数据（resources 可能有几十 MB），
    /// 只留最近 <paramref name="keep"/> 组（当前组用 <paramref name="keepName"/> 保护），其余删除。
    /// 旧版散落在数据根的 <c>&lt;域&gt;.bak-*</c> 不迁移、不自动删除。
    /// </summary>
    internal static int PruneOldBackups(int keep = ImportBackupsToKeep, string? keepName = null)
    {
        int removed = 0;
        try
        {
            string root = AppPaths.ImportBackupsDir;
            if (!Directory.Exists(root)) return 0;
            if (keep < 1) keep = 1;
            var dirs = new DirectoryInfo(root).EnumerateDirectories()
                .Where(d => (d.Attributes & FileAttributes.ReparsePoint) == 0)
                .OrderByDescending(d => d.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            for (int i = 0; i < dirs.Count; i++)
            {
                DirectoryInfo dir = dirs[i];
                if (i < keep) continue;
                if (!string.IsNullOrEmpty(keepName)
                    && string.Equals(dir.Name, keepName, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    dir.Delete(recursive: true);
                    removed++;
                }
                catch { /* 被占用等：跳过 */ }
            }
        }
        catch { /* 清理失败不影响导入结果 */ }
        return removed;
    }

    /// <summary>创建本次导入的旧数据备份组目录（<c>backups/import/&lt;时间戳-短id&gt;</c>，重名加序号）。</summary>
    private static string CreateImportBackupGroup(string ts, string token)
    {
        string root = AppPaths.ImportBackupsDir;
        Directory.CreateDirectory(root);
        string candidate = Path.Combine(root, token);
        int n = 0;
        while (Directory.Exists(candidate) || File.Exists(candidate))
            candidate = Path.Combine(root, token + "-" + (++n));
        Directory.CreateDirectory(candidate);
        return candidate;
    }

    /// <summary>组内按被替换域的文件夹名（<c>configs</c> / <c>actions</c> / <c>速记</c>…）放旧目录。</summary>
    private static string ImportBackupPath(string groupDir, string targetDir)
    {
        string folder = Path.GetFileName(Path.TrimEndingDirectorySeparator(targetDir));
        string candidate = Path.Combine(groupDir, folder);
        int n = 0;
        while (Directory.Exists(candidate) || File.Exists(candidate))
            candidate = Path.Combine(groupDir, folder + "-" + (++n));
        return candidate;
    }

    private static void WriteImportBackupMeta(string groupDir, string sourceName)
    {
        try
        {
            var meta = new ImportBackupMeta
            {
                CreatedAt = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss"),
                Source = sourceName ?? "",
            };
            File.WriteAllText(Path.Combine(groupDir, ImportBackupMetaFile),
                JsonSerializer.Serialize(meta, ManifestOpt), new UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            AppLog.Warn("Backup", $"写导入备份说明失败：{ex.Message}");
        }
    }

    private static ImportBackupMeta? ReadImportBackupMeta(string groupDir)
    {
        try
        {
            string path = Path.Combine(groupDir, ImportBackupMetaFile);
            if (!File.Exists(path)) return null;
            return JsonSerializer.Deserialize<ImportBackupMeta>(File.ReadAllText(path, Encoding.UTF8), ManifestOpt);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>回滚后清掉空备份组 / 空 <c>backups/import/</c>；组里还有移不回去的旧目录时保留不动。</summary>
    private static void TryDeleteEmptyImportBackupGroup(string groupDir)
    {
        try
        {
            if (Directory.Exists(groupDir) && !Directory.EnumerateFileSystemEntries(groupDir).Any())
                Directory.Delete(groupDir);
        }
        catch { /* 清理失败忽略 */ }
        TryCleanupEmptyImportRoot();
    }

    private static void TryCleanupEmptyImportRoot()
    {
        try
        {
            string root = AppPaths.ImportBackupsDir;
            if (Directory.Exists(root) && !Directory.EnumerateFileSystemEntries(root).Any())
                Directory.Delete(root);
        }
        catch { /* 清理失败忽略 */ }
    }

    private static DateTime? ParseImportTokenTime(string name)
    {
        if (name.Length < 15) return null;
        return DateTime.TryParseExact(name[..15], "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out DateTime parsed) ? parsed : null;
    }

    private static DateTime? ParseImportMetaTime(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime parsed)
            ? parsed : null;
    }

    private static string ImportDomainLabel(string folder) =>
        ImportDomainLabels.TryGetValue(folder, out string? label) ? label : folder;

    private static int ImportDomainRank(string folder)
    {
        int index = Array.FindIndex(ImportDomainOrder,
            name => string.Equals(name, folder, StringComparison.OrdinalIgnoreCase));
        return index >= 0 ? index : int.MaxValue;
    }

    // ============ 导入备份管理（设置页列表 / 打开 / 删除） ============

    /// <summary>列出 <c>backups/import/</c> 下的导入备份组（最新在前）；目录不存在返回空表。</summary>
    public static List<ImportBackupInfo> ListImportBackups()
    {
        var result = new List<ImportBackupInfo>();
        string root = AppPaths.ImportBackupsDir;
        if (!Directory.Exists(root)) return result;

        List<DirectoryInfo> dirs;
        try { dirs = new DirectoryInfo(root).EnumerateDirectories().ToList(); }
        catch { return result; }

        foreach (DirectoryInfo dir in dirs)
        {
            try
            {
                if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                ImportBackupMeta? meta = ReadImportBackupMeta(dir.FullName);
                DateTime created = ParseImportTokenTime(dir.Name)
                    ?? ParseImportMetaTime(meta?.CreatedAt)
                    ?? SafeDirectoryCreationTime(dir);
                List<string> domains = dir.EnumerateDirectories()
                    .Where(d => (d.Attributes & FileAttributes.ReparsePoint) == 0)
                    .Select(d => d.Name)
                    .OrderBy(ImportDomainRank)
                    .ThenBy(n => n, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                long size = 0;
                int files = 0;
                string metaPath = Path.Combine(dir.FullName, ImportBackupMetaFile);
                foreach (FileInfo file in dir.EnumerateFiles("*", SearchOption.AllDirectories))
                {
                    if (string.Equals(file.FullName, metaPath, StringComparison.OrdinalIgnoreCase)) continue;
                    try
                    {
                        size += file.Length;
                        files++;
                    }
                    catch { /* 单个文件读取失败不影响列表 */ }
                }

                result.Add(new ImportBackupInfo
                {
                    Name = dir.Name,
                    FullPath = dir.FullName,
                    CreatedAt = created,
                    SourceName = meta?.Source ?? "",
                    Domains = domains,
                    DomainsText = domains.Count == 0
                        ? "（无域目录）"
                        : string.Join("、", domains.Select(ImportDomainLabel)),
                    SizeBytes = size,
                    FileCount = files,
                });
            }
            catch { /* 单个目录读失败跳过，不影响其余列表 */ }
        }

        return result
            .OrderByDescending(i => i.CreatedAt)
            .ThenByDescending(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static DateTime SafeDirectoryCreationTime(DirectoryInfo dir)
    {
        try { return dir.CreationTime; }
        catch { return DateTime.MinValue; }
    }

    /// <summary>
    /// 把导入备份名解析成 <c>backups/import/</c> 下的直接子目录路径；空名、<c>.</c> / <c>..</c>、
    /// 含分隔符 / 非法字符 / 首尾异常或解析后不在该根下的路径一律拒绝（删除前必须过这一关）。
    /// </summary>
    public static bool TryResolveImportBackupPath(string? name, out string fullPath)
    {
        fullPath = "";
        if (string.IsNullOrWhiteSpace(name)) return false;
        if (!string.Equals(name, name.Trim(), StringComparison.Ordinal)) return false;
        if (name is "." or "..") return false;
        if (name.EndsWith('.') || name.EndsWith(' ')) return false;
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
        if (name.Contains(Path.DirectorySeparatorChar) || name.Contains(Path.AltDirectorySeparatorChar))
            return false;

        string root;
        try { root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppPaths.ImportBackupsDir)); }
        catch { return false; }

        string candidate;
        try { candidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(root, name))); }
        catch { return false; }

        if (string.Equals(candidate, root, StringComparison.OrdinalIgnoreCase)) return false;
        string? parent = Path.GetDirectoryName(candidate);
        if (string.IsNullOrEmpty(parent)
            || !string.Equals(Path.TrimEndingDirectorySeparator(parent), root, StringComparison.OrdinalIgnoreCase))
            return false;

        fullPath = candidate;
        return true;
    }

    /// <summary>
    /// 删除一个导入备份组；只允许删除 <c>backups/import/</c> 下的直接普通子目录。
    /// 被占用 / 权限失败返回 false 并带可读原因，不抛异常。
    /// </summary>
    public static bool DeleteImportBackup(string? name, out string? error)
    {
        error = null;
        if (!TryResolveImportBackupPath(name, out string path))
        {
            error = "导入备份名称不合法或路径超出导入备份目录，已拒绝删除";
            return false;
        }

        var dir = new DirectoryInfo(path);
        if (!dir.Exists)
        {
            error = "导入备份不存在（可能已被手动删除），请刷新列表";
            return false;
        }

        try
        {
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                error = "该目录是链接，不能在设置里删除";
                return false;
            }
            dir.Delete(recursive: true);
        }
        catch (UnauthorizedAccessException ex)
        {
            error = "没有权限删除该导入备份：" + ex.Message;
            return false;
        }
        catch (IOException ex)
        {
            error = "删除导入备份失败（可能被其他程序占用）：" + ex.Message;
            return false;
        }
        catch (Exception ex)
        {
            error = "删除导入备份失败：" + ex.Message;
            return false;
        }

        TryCleanupEmptyImportRoot();
        return true;
    }

    /// <summary>删除 <c>backups/import/</c> 下的全部导入备份组，返回成功删除的组数；失败的组写进 <paramref name="failures"/>。</summary>
    public static int DeleteAllImportBackups(out List<string> failures)
    {
        failures = new List<string>();
        int deleted = 0;
        foreach (ImportBackupInfo info in ListImportBackups())
        {
            if (DeleteImportBackup(info.Name, out string? error)) deleted++;
            else failures.Add($"{info.Name}：{error ?? "删除失败"}");
        }
        TryCleanupEmptyImportRoot();
        return deleted;
    }

    private static void CopyDir(string src, string dest)
    {
        Directory.CreateDirectory(dest);
        foreach (var f in Directory.EnumerateFiles(src))
            File.Copy(f, Path.Combine(dest, Path.GetFileName(f)), overwrite: true);
        foreach (var d in Directory.EnumerateDirectories(src))
            CopyDir(d, Path.Combine(dest, Path.GetFileName(d)));
    }
}
