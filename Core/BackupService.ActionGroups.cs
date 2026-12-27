using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using LTools.Config;
using LTools.Core.Actions;
using LTools.Core.Storage;
using LTools.Features;
using LTools.Features.ActionGroups;

namespace LTools.Core;

/// <summary>
/// 动作组包（<c>.ltag</c>）：自包含 zip，含 <c>manifest.json</c> + <c>group.json</c> +
/// 成员与 <c>run.start</c> 依赖动作的 <c>action.json</c> / <c>files/</c> + 公共子动作依赖闭包 +
/// 自定义图标。不导出热键 / 自动触发 / 悬浮 / 托盘 / 面板 / 宏 / AI / 本地接口 / 令牌 / 审计 /
/// <c>state/</c> / 回收站；<c>resources/</c> 归用户，不随包带走。
/// </summary>
internal static partial class BackupService
{
    /// <summary>动作组包格式版本（只接受当前版本，不做向后兼容）。</summary>
    public const int ActionGroupFormatVersion = 1;

    private const string ActionGroupManifestFile = "manifest.json";
    private const string ActionGroupFile = "group.json";
    private const string RoleMember = "member";
    private const string RoleDependency = "dependency";

    /// <summary>动作组包里的 <c>group.json</c>。</summary>
    private sealed class ActionGroupPackageGroup
    {
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        public List<string> Actions { get; set; } = new();
    }

    /// <summary>一次导出预检的结果（不含任何写入；调用方据此给资源 / 体积 / 信任确认）。</summary>
    public sealed class ActionGroupExportPlan
    {
        public string GroupId { get; init; } = "";
        public string GroupName { get; init; } = "";
        public string Description { get; init; } = "";
        public int MemberCount { get; init; }
        public int DependencyActionCount { get; init; }
        public int SubActionCount { get; init; }
        public int IconCount { get; init; }
        public int FileCount { get; init; }
        public long SizeBytes { get; init; }
        public IReadOnlyList<string> MemberActionNames { get; init; } = Array.Empty<string>();
        public IReadOnlyList<string> DependencyActionNames { get; init; } = Array.Empty<string>();

        /// <summary>引用了用户资源目录 / <c>${__resources}</c> / 绝对路径的动作名（这些文件不随包带走）。</summary>
        public IReadOnlyList<string> ResourceActionNames { get; init; } = Array.Empty<string>();
    }

    /// <summary>动作组包预览里的一个动作（含它私有 <c>files/</c> 的可执行文件统计）。</summary>
    public sealed class ActionGroupActionInfo
    {
        public string Name { get; init; } = "";
        public string Role { get; init; } = RoleMember;
        public int FileCount { get; init; }
        public int ExecutableCount { get; init; }
        public string ExecutableSummary { get; init; } = "";
        public bool IsDependency => string.Equals(Role, RoleDependency, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>动作组包预检结果（<see cref="InspectActionGroup"/>）；确认后由导入服务执行写入。</summary>
    public sealed class ActionGroupImportPreview
    {
        public string StagingDir { get; init; } = "";
        public string SourceName { get; init; } = "";
        public string AppVersion { get; init; } = "";
        public string GroupName { get; init; } = "";
        public string Description { get; init; } = "";

        /// <summary>本机已有同名动作组时为避重名后的名称（<see cref="CopyNaming.Unique"/> 口径）。</summary>
        public string TargetName { get; init; } = "";

        public bool SameNameExists { get; init; }
        public int MemberActionCount { get; init; }
        public int DependencyActionCount { get; init; }
        public IReadOnlyList<ActionGroupActionInfo> Actions { get; init; } = Array.Empty<ActionGroupActionInfo>();
        public IReadOnlyList<string> MemberActionNames { get; init; } = Array.Empty<string>();
        public IReadOnlyList<string> DependencyActionNames { get; init; } = Array.Empty<string>();
        public IReadOnlyList<ActionDependencyInfo> Dependencies { get; init; } = Array.Empty<ActionDependencyInfo>();
        public int IconCount { get; init; }
        public IReadOnlyList<string> MissingCustomIcons { get; init; } = Array.Empty<string>();
        public IReadOnlyList<string> ResourceActionNames { get; init; } = Array.Empty<string>();
        public int FileCount { get; init; }
        public int ExecutableCount { get; init; }
        public long SizeBytes { get; init; }
    }

    /// <summary>导入动作组成功后的结果（宿主据此选中新组、登记新动作并刷新）。</summary>
    public sealed class ActionGroupImportResult
    {
        public string GroupId { get; init; } = "";
        public string GroupName { get; init; } = "";
        public string OriginalName { get; init; } = "";
        public string Description { get; init; } = "";
        public bool RenamedDueToConflict { get; init; }
        public int ActionCount { get; init; }
        public int DependencyActionCount { get; init; }
        public int SubActionCount { get; init; }

        /// <summary>组内成员动作的新 Id（按组内顺序）。</summary>
        public IReadOnlyList<string> MemberActionIds { get; init; } = Array.Empty<string>();

        /// <summary>随包导入的 <c>run.start</c> 依赖动作的新 Id（不进组）。</summary>
        public IReadOnlyList<string> DependencyActionIds { get; init; } = Array.Empty<string>();

        /// <summary>本次新建的全部动作 Id（成员 + 依赖动作；宿主登记内存清单用）。</summary>
        public IReadOnlyList<string> ActionIds { get; init; } = Array.Empty<string>();

        /// <summary>本次新建的公共子动作 Id（复用的不在其中）。</summary>
        public IReadOnlyList<string> CreatedSubActionIds { get; init; } = Array.Empty<string>();
    }

    private sealed class ActionGroupBuiltAction
    {
        public string Key { get; init; } = "";
        public string Role { get; init; } = RoleMember;
        public string OldId { get; init; } = "";
        public string Name { get; init; } = "";
        public ActionDto Dto { get; init; } = new();
        public string SourceFilesDir { get; init; } = "";
    }

    private sealed class ActionGroupBuild
    {
        public ActionGroupDto Group { get; init; } = new();
        public List<ActionGroupBuiltAction> Actions { get; init; } = new();
        public List<(string Id, SubActionDef Def)> Dependencies { get; init; } = new();
        public List<string> IconShas { get; init; } = new();
        public List<string> ResourceActionNames { get; init; } = new();
        public int FileCount { get; init; }
        public long SizeBytes { get; init; }
    }

    private sealed record PackagedActionEntry(
        ActionGroupPackageActionEntry Declared, string Role, string OldId, ActionDto Dto, string FilesDir);

    private sealed class ActionGroupPackage
    {
        public Manifest Manifest { get; init; } = new();
        public string GroupName { get; init; } = "";
        public string Description { get; init; } = "";
        public List<string> MemberKeys { get; init; } = new();
        public List<PackagedActionEntry> Actions { get; init; } = new();
        public List<PackagedDependency> Dependencies { get; init; } = new();
        public Dictionary<string, string> PackagedIcons { get; init; } = new();
    }

    private readonly record struct PayloadStats(int FileCount, int ExecutableCount, long SizeBytes,
        string ExecutableSummary);

    // ============ 导出 ============

    /// <summary>导出前预检（不写任何文件）：校验非空 / 动态引用 / 缺失依赖，并统计包内容与资源引用。</summary>
    public static ActionGroupExportPlan InspectActionGroupExport(string groupId) =>
        InspectActionGroupExportAt(ConfigStore.Anchor, groupId);

    /// <summary>同 <see cref="InspectActionGroupExport"/>，锚点由调用方给（自测用临时目录）。</summary>
    internal static ActionGroupExportPlan InspectActionGroupExportAt(string anchorPath, string groupId)
    {
        ActionGroupBuild build = BuildActionGroupExport(anchorPath, groupId);
        var icons = ExistingIconFiles(build.IconShas);
        return new ActionGroupExportPlan
        {
            GroupId = build.Group.Id,
            GroupName = ActionGroupRules.NormalizeName(build.Group.Name),
            Description = ActionGroupRules.NormalizeDescription(build.Group.Description),
            MemberCount = build.Actions.Count(a => a.Role == RoleMember),
            DependencyActionCount = build.Actions.Count(a => a.Role == RoleDependency),
            SubActionCount = build.Dependencies.Count,
            IconCount = icons.Count,
            FileCount = build.FileCount,
            SizeBytes = build.SizeBytes,
            MemberActionNames = build.Actions.Where(a => a.Role == RoleMember).Select(a => a.Name).ToList(),
            DependencyActionNames = build.Actions.Where(a => a.Role == RoleDependency).Select(a => a.Name).ToList(),
            ResourceActionNames = build.ResourceActionNames,
        };
    }

    /// <summary>导出一个动作组为 <c>.ltag</c> 包（先写 <c>.part-*</c> 再原子替换）。</summary>
    public static void ExportActionGroup(string groupId, string destPath) =>
        ExportActionGroupAt(ConfigStore.Anchor, groupId, destPath);

    /// <summary>同 <see cref="ExportActionGroup"/>，锚点由调用方给（自测用临时目录）。</summary>
    internal static void ExportActionGroupAt(string anchorPath, string groupId, string destPath)
    {
        if (string.IsNullOrWhiteSpace(destPath)) throw new ArgumentException("导出路径不能为空", nameof(destPath));
        ActionGroupBuild build = BuildActionGroupExport(anchorPath, groupId);
        WriteZip(destPath, zip => WriteActionGroupZip(zip, build));
    }

    private static ActionGroupBuild BuildActionGroupExport(string anchorPath, string groupId)
    {
        ActionGroupFile file = ActionGroupStore.ReadStrict(anchorPath);
        ActionGroupDto? group = ActionGroupRules.FindById(file, groupId)
            ?? throw new InvalidOperationException("动作组已经不在了，刷新后再试");
        List<string> memberIds = ActionGroupRules.DedupeIds(group.ActionIds);
        if (memberIds.Count == 0)
            throw new InvalidOperationException("动作组为空，没有可导出的动作。");

        string groupName = ActionGroupRules.NormalizeName(group.Name);
        var actions = new List<ActionGroupBuiltAction>();
        var byOldId = new Dictionary<string, ActionGroupBuiltAction>(StringComparer.OrdinalIgnoreCase);

        foreach (string id in memberIds)
        {
            ActionDto dto = LoadActionFile(anchorPath, id,
                $"动作组「{groupName}」引用的动作");
            var item = new ActionGroupBuiltAction
            {
                Key = "a" + actions.Count,
                Role = RoleMember,
                OldId = id,
                Name = string.IsNullOrWhiteSpace(dto.Name) ? id : dto.Name.Trim(),
                Dto = dto,
                SourceFilesDir = ActionStore.FilesDir(anchorPath, id),
            };
            actions.Add(item);
            byOldId[id] = item;
        }

        // 扫成员与依赖动作的 run.start：递归收集组外目标动作（不进组），动态 / 缺失目标直接拒绝。
        for (int i = 0; i < actions.Count; i++)
        {
            ActionGroupBuiltAction item = actions[i];
            if (item.Dto.Program == null) continue;
            foreach (var (step, label) in EnumerateActionSteps(item.Dto))
            {
                if (!step.Unit.Equals("run.start", StringComparison.OrdinalIgnoreCase)) continue;
                if (!step.In.TryGetValue("action", out StepArg? arg)) continue;

                if (arg.Kind != StepArgKind.literal)
                    throw new InvalidDataException(
                        $"「{label}」的「启动动作」目标是变量，导出时无法确认依赖；请改成字面量后再导出");
                string text = (arg.Literal.AsText() ?? "").Trim();
                if (text.Length == 0)
                    throw new InvalidDataException($"「{label}」的「启动动作」没有选择动作，无法导出");
                if (text.Contains("${", StringComparison.Ordinal))
                    throw new InvalidDataException(
                        $"「{label}」的「启动动作」目标是变量，导出时无法确认依赖；请改成字面量后再导出");

                ActionDto? target;
                try { target = ActionTitles.Resolve(text); }
                catch (ActionException ex)
                {
                    throw new InvalidDataException($"「{label}」的「启动动作」无法解析：{ex.Message}", ex);
                }
                if (target == null)
                    throw new InvalidDataException(
                        $"「{label}」的「启动动作」引用了不存在的动作：{text}；请重新选择目标或把目标加入动作组后再导出");

                string targetId = target.Id;
                if (!byOldId.TryGetValue(targetId, out ActionGroupBuiltAction? targetItem))
                {
                    ActionDto depDto = LoadActionFile(anchorPath, targetId,
                        $"「{label}」的「启动动作」引用的动作");
                    targetItem = new ActionGroupBuiltAction
                    {
                        Key = "a" + actions.Count,
                        Role = RoleDependency,
                        OldId = targetId,
                        Name = string.IsNullOrWhiteSpace(depDto.Name) ? targetId : depDto.Name.Trim(),
                        Dto = depDto,
                        SourceFilesDir = ActionStore.FilesDir(anchorPath, targetId),
                    };
                    actions.Add(targetItem);
                    byOldId[targetId] = targetItem;
                }

                // 标题寻址统一改写成旧 Id：导入时才能稳定按包内旧 Id 映射到新 Id。
                step.In["action"] = StepArg.FromText(targetId);
            }
        }

        var dependencies = new List<(string Id, SubActionDef Def)>();
        var depSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var resourceNames = new List<string>();
        var resourceSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ActionGroupBuiltAction item in actions)
        {
            foreach (var pair in CollectDependencies(item.Dto.Program, item.SourceFilesDir))
            {
                if (depSeen.Add(pair.Id)) dependencies.Add(pair);
            }
            if (!ActionUsesExternalResource(item.Dto) || !resourceSeen.Add(item.Name)) continue;
            resourceNames.Add(item.Name);
        }

        List<string> iconShas = CollectCustomIcons(actions.Select(a => (ActionDto?)a.Dto), dependencies);

        int fileCount = 0;
        long sizeBytes = 0;
        foreach (ActionGroupBuiltAction item in actions)
        {
            fileCount += 1;
            sizeBytes += Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(item.Dto, ConfigBundle.Options));
            PayloadStats stats = MeasureFiles(item.SourceFilesDir);
            fileCount += stats.FileCount;
            sizeBytes += stats.SizeBytes;
        }
        foreach (var (_, def) in dependencies)
        {
            fileCount += 1;
            sizeBytes += Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(def, SubActionStore.JsonOptions));
            PayloadStats stats = MeasureFiles(SubActionStore.FilesDir(def.Id));
            fileCount += stats.FileCount;
            sizeBytes += stats.SizeBytes;
        }
        var existingIcons = ExistingIconFiles(iconShas);
        fileCount += existingIcons.Count;
        foreach (var (_, icon) in existingIcons) sizeBytes += icon.Bytes;

        return new ActionGroupBuild
        {
            Group = group,
            Actions = actions,
            Dependencies = dependencies,
            IconShas = iconShas,
            ResourceActionNames = resourceNames,
            FileCount = fileCount,
            SizeBytes = sizeBytes,
        };
    }

    private static List<(string Sha16, IconFile File)> ExistingIconFiles(IEnumerable<string> shas)
    {
        var result = new List<(string Sha16, IconFile File)>();
        foreach (string sha in shas)
        {
            IconFile? file = IconStore.Find(sha);
            if (file != null && File.Exists(file.Path)) result.Add((sha, file));
        }
        return result;
    }

    private static void WriteActionGroupZip(ZipArchive zip, ActionGroupBuild build)
    {
        var icons = ExistingIconFiles(build.IconShas);
        var dependencies = build.Dependencies;
        string groupName = ActionGroupRules.NormalizeName(build.Group.Name);

        var manifest = new Manifest
        {
            Format = ActionGroupFormatId,
            FormatVersion = ActionGroupFormatVersion,
            AppVersion = AppVersion,
            CreatedAt = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss"),
            Includes = BuildActionGroupIncludes(dependencies.Count > 0, icons.Count > 0),
            GroupName = groupName,
            Actions = build.Actions.Select(a => new ActionGroupPackageActionEntry
            {
                Key = a.Key,
                Role = a.Role,
                Name = a.Name,
            }).ToList(),
            Dependencies = dependencies.Count == 0 ? null : BuildActionDependencies(dependencies),
        };

        var group = new ActionGroupPackageGroup
        {
            Name = groupName,
            Description = ActionGroupRules.NormalizeDescription(build.Group.Description),
            Actions = build.Actions.Where(a => a.Role == RoleMember).Select(a => a.Key).ToList(),
        };
        AddText(zip, ActionGroupFile, JsonSerializer.Serialize(group, ManifestOpt));

        foreach (ActionGroupBuiltAction item in build.Actions)
        {
            string prefix = $"actions/{item.Key}";
            AddText(zip, prefix + "/action.json", JsonSerializer.Serialize(item.Dto, ConfigBundle.Options));
            AddDir(zip, item.SourceFilesDir, prefix + "/files");
        }

        foreach (var (sha, file) in icons)
            AddFile(zip, file.Path, "icons/" + file.FileName);

        for (int i = 0; i < dependencies.Count; i++)
        {
            string key = "d" + i;
            AddText(zip, $"subactions/{key}/subaction.json",
                JsonSerializer.Serialize(dependencies[i].Def, SubActionStore.JsonOptions));
            AddDir(zip, SubActionStore.FilesDir(dependencies[i].Id), $"subactions/{key}/files");
        }

        AddText(zip, ActionGroupManifestFile, JsonSerializer.Serialize(manifest, ManifestOpt));
    }

    private static List<string> BuildActionGroupIncludes(bool hasSubActions, bool hasIcons)
    {
        var includes = new List<string> { "group", "actions" };
        if (hasSubActions) includes.Add("subactions");
        if (hasIcons) includes.Add("icons");
        return includes;
    }

    private static ActionDto LoadActionFile(string anchorPath, string actionId, string? context = null)
    {
        if (!ActionStore.IsSafeId(actionId))
            throw new InvalidDataException($"动作 Id 不合法，不能作为目录名：{actionId}");
        string path = ActionStore.ActionPath(anchorPath, actionId);
        if (!File.Exists(path))
            throw new InvalidDataException($"{context ?? "动作"}已不存在：{actionId}");
        try
        {
            ActionDto dto = JsonSerializer.Deserialize<ActionDto>(
                                File.ReadAllText(path, Encoding.UTF8), ConfigBundle.Options)
                            ?? throw new InvalidDataException("action.json 是空的");
            dto.Id = actionId;
            if (string.IsNullOrWhiteSpace(dto.Name))
                throw new InvalidDataException($"{context ?? "动作"}没有名字：{actionId}");
            return dto;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"动作文件解析失败：{actionId}：{ex.Message}", ex);
        }
    }

    // ============ 预检（.ltag 导入）============

    /// <summary>解压并校验一个动作组包；不改动动作库 / 动作组。失败抛 <see cref="InvalidDataException"/>。</summary>
    public static ActionGroupImportPreview InspectActionGroup(string srcPath) =>
        InspectActionGroupAt(ConfigStore.Anchor, srcPath);

    /// <summary>同 <see cref="InspectActionGroup"/>，锚点由调用方给（自测用临时目录）。</summary>
    internal static ActionGroupImportPreview InspectActionGroupAt(string anchorPath, string srcPath)
    {
        if (!File.Exists(srcPath)) throw new FileNotFoundException("动作组文件不存在", srcPath);

        string parent = Path.Combine(AppPaths.CacheDir, "transfers");
        Directory.CreateDirectory(parent);
        string staging = Path.Combine(parent, "group-" + IdFactory.ShortId(4));
        try
        {
            try
            {
                // .NET 的 ExtractToDirectory 内置 zip-slip（路径越界）校验。
                ZipFile.ExtractToDirectory(srcPath, staging);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                throw new InvalidDataException("动作组文件无法解压（不是有效的 .ltag 压缩包）：" + ex.Message, ex);
            }

            ActionGroupPackage package = ReadActionGroupPackage(staging);
            var actions = package.Actions;

            Dictionary<string, SubActionDef> stored = StoredImportHashes();
            var resolver = PackageResolver(package.Dependencies);
            var dependencyInfos = new List<ActionDependencyInfo>();
            foreach (PackagedDependency dependency in package.Dependencies)
            {
                PayloadStats stats = MeasureFiles(dependency.FilesDir);
                string hash = SubActionStore.ImportHash(dependency.Def, dependency.FilesDir, resolver);
                dependencyInfos.Add(new ActionDependencyInfo
                {
                    Name = string.IsNullOrWhiteSpace(dependency.Def.Name)
                        ? dependency.Declared.Id
                        : dependency.Def.Name,
                    InputCount = dependency.Def.Variables.Count(v => v.Direction == VariableDirection.input),
                    OutputCount = dependency.Def.Variables.Count(v => v.Direction == VariableDirection.output),
                    FileCount = stats.FileCount,
                    Reused = stored.ContainsKey(hash),
                });
            }

            List<string> missingIcons = FindMissingCustomIcons(
                actions.Select(a => a.Dto), package.Dependencies, package.PackagedIcons);

            var actionInfos = new List<ActionGroupActionInfo>();
            var resourceNames = new List<string>();
            var resourceSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (PackagedActionEntry action in actions)
            {
                PayloadStats stats = MeasureFiles(action.FilesDir);
                string name = string.IsNullOrWhiteSpace(action.Dto.Name)
                    ? action.Declared.Key
                    : action.Dto.Name.Trim();
                actionInfos.Add(new ActionGroupActionInfo
                {
                    Name = name,
                    Role = action.Role,
                    FileCount = stats.FileCount,
                    ExecutableCount = stats.ExecutableCount,
                    ExecutableSummary = stats.ExecutableSummary,
                });
                if (ActionUsesExternalResource(action.Dto) && resourceSeen.Add(name))
                    resourceNames.Add(name);
            }

            PayloadStats allStats = MeasureFiles(staging, skipWorkFiles: false);
            ActionGroupFile existing = ActionGroupStore.Read(anchorPath);
            string targetName = ActionGroupRules.UniqueName(package.GroupName,
                existing.Groups.Select(g => ActionGroupRules.NormalizeName(g.Name)));
            bool sameName = ActionGroupRules.FindByName(existing, package.GroupName) != null;

            return new ActionGroupImportPreview
            {
                StagingDir = staging,
                SourceName = Path.GetFileName(srcPath),
                AppVersion = package.Manifest.AppVersion,
                GroupName = package.GroupName,
                Description = package.Description,
                TargetName = targetName,
                SameNameExists = sameName,
                MemberActionCount = package.MemberKeys.Count,
                DependencyActionCount = actions.Count(a => a.Role == RoleDependency),
                Actions = actionInfos,
                MemberActionNames = actions.Where(a => a.Role == RoleMember)
                    .Select(a => string.IsNullOrWhiteSpace(a.Dto.Name) ? a.Declared.Key : a.Dto.Name.Trim()).ToList(),
                DependencyActionNames = actions.Where(a => a.Role == RoleDependency)
                    .Select(a => string.IsNullOrWhiteSpace(a.Dto.Name) ? a.Declared.Key : a.Dto.Name.Trim()).ToList(),
                Dependencies = dependencyInfos,
                IconCount = package.PackagedIcons.Count,
                MissingCustomIcons = missingIcons,
                ResourceActionNames = resourceNames,
                FileCount = allStats.FileCount,
                ExecutableCount = allStats.ExecutableCount,
                SizeBytes = allStats.SizeBytes,
            };
        }
        catch
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch { /* 清理失败忽略 */ }
            throw;
        }
    }

    /// <summary>清理预检留下的临时目录（导入成功 / 失败 / 用户取消都应调用）。</summary>
    public static void CleanupActionGroup(ActionGroupImportPreview? preview)
    {
        if (preview == null) return;
        try { if (Directory.Exists(preview.StagingDir)) Directory.Delete(preview.StagingDir, true); }
        catch { /* 文件可能仍被占用：留给系统临时目录清理 */ }
    }

    private static ActionGroupPackage ReadActionGroupPackage(string staging)
    {
        string manifestPath = Path.Combine(staging, ActionGroupManifestFile);
        if (!File.Exists(manifestPath))
            throw new InvalidDataException("不是有效的 LTools 动作组：缺少 manifest.json");

        Manifest manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<Manifest>(
                           File.ReadAllText(manifestPath, Encoding.UTF8), ManifestOpt)
                       ?? throw new InvalidDataException("动作组清单解析失败");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("manifest.json 解析失败：" + ex.Message, ex);
        }

        if (string.Equals(manifest.Format, ActionFormatId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("这是单个动作包（.ltact），不是动作组文件；请在「动作管理」里用「导入动作」导入");
        if (string.Equals(manifest.Format, FormatId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("这是完整备份文件（.ltbak），不是动作组文件；请在「设置 → 备份」里导入");
        if (!string.Equals(manifest.Format, ActionGroupFormatId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("不是有效的 LTools 动作组：格式标识不符");
        if (manifest.FormatVersion != ActionGroupFormatVersion)
        {
            throw new InvalidDataException(manifest.FormatVersion > ActionGroupFormatVersion
                ? "动作组文件来自更新版本，请升级 LTools 后再导入"
                : "动作组文件格式版本过旧，请用新版本重新导出");
        }

        string groupPath = Path.Combine(staging, ActionGroupFile);
        if (!File.Exists(groupPath))
            throw new InvalidDataException("不是有效的 LTools 动作组：缺少 group.json");

        ActionGroupPackageGroup group;
        try
        {
            group = JsonSerializer.Deserialize<ActionGroupPackageGroup>(
                        File.ReadAllText(groupPath, Encoding.UTF8), ManifestOpt)
                    ?? throw new InvalidDataException("group.json 是空的");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("group.json 解析失败：" + ex.Message, ex);
        }

        string groupName = ActionGroupRules.NormalizeName(group.Name);
        if (groupName.Length == 0)
            throw new InvalidDataException("动作组没有名字，无法导入");
        if (groupName.Length > ActionGroupRules.MaxNameLength)
            throw new InvalidDataException($"动作组名称不能超过 {ActionGroupRules.MaxNameLength} 个字，无法导入");
        string description = ActionGroupRules.NormalizeDescription(group.Description);
        if (description.Length > ActionGroupRules.MaxDescriptionLength)
            throw new InvalidDataException($"动作组说明不能超过 {ActionGroupRules.MaxDescriptionLength} 个字，无法导入");
        if (group.Actions == null || group.Actions.Count == 0)
            throw new InvalidDataException("动作组文件里没有动作，无法导入");

        List<ActionGroupPackageActionEntry> declared = manifest.Actions ?? new List<ActionGroupPackageActionEntry>();
        if (declared.Count == 0)
            throw new InvalidDataException("动作组清单里没有动作，无法导入");

        var entriesByKey = new Dictionary<string, PackagedActionEntry>(StringComparer.OrdinalIgnoreCase);
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var byOldId = new Dictionary<string, PackagedActionEntry>(StringComparer.OrdinalIgnoreCase);
        var byName = new Dictionary<string, List<PackagedActionEntry>>(StringComparer.OrdinalIgnoreCase);
        var actions = new List<PackagedActionEntry>();

        foreach (ActionGroupPackageActionEntry item in declared)
        {
            string key = (item.Key ?? "").Trim();
            if (!IsSafePackageKey(key) || !seenKeys.Add(key))
                throw new InvalidDataException("动作组包里的动作 key 不合法或重复：" + item.Key);
            string role = (item.Role ?? "").Trim().ToLowerInvariant();
            if (role is not (RoleMember or RoleDependency))
                throw new InvalidDataException("动作组包里的动作角色不合法：" + item.Role);

            string dir = Path.Combine(staging, "actions", key);
            string jsonPath = Path.Combine(dir, "action.json");
            if (!File.Exists(jsonPath))
                throw new InvalidDataException($"动作组包缺少动作文件：actions/{key}/action.json");

            ActionDto dto;
            try
            {
                dto = JsonSerializer.Deserialize<ActionDto>(
                          File.ReadAllText(jsonPath, Encoding.UTF8), ConfigBundle.Options)
                      ?? throw new InvalidDataException("action.json 是空的");
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException($"动作 {key} 的定义解析失败：{ex.Message}", ex);
            }

            if (string.IsNullOrWhiteSpace(dto.Name))
                throw new InvalidDataException($"动作组包里的动作 {key} 没有名字，无法导入");
            string oldId = (dto.Id ?? "").Trim();
            if (oldId.Length == 0 || !ActionStore.IsSafeId(oldId))
                throw new InvalidDataException($"动作组包里的动作 {key} 的 Id 不合法，无法导入");
            dto.Id = oldId;
            if (byOldId.ContainsKey(oldId))
                throw new InvalidDataException($"动作组包里的动作 Id 重复：{oldId}");

            item.Key = key;
            item.Role = role;
            var entry = new PackagedActionEntry(item, role, oldId, dto,
                Path.Combine(dir, "files"));
            entriesByKey[key] = entry;
            byOldId[oldId] = entry;
            actions.Add(entry);
            string name = dto.Name.Trim();
            if (!byName.TryGetValue(name, out List<PackagedActionEntry>? sameName))
                byName[name] = sameName = new List<PackagedActionEntry>();
            sameName.Add(entry);
        }

        var memberKeys = new List<string>();
        var seenMemberKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string? raw in group.Actions)
        {
            string key = (raw ?? "").Trim();
            if (key.Length == 0 || !seenMemberKeys.Add(key))
                throw new InvalidDataException("动作组包的成员列表有重复或空的动作 key");
            if (!entriesByKey.TryGetValue(key, out PackagedActionEntry? entry))
                throw new InvalidDataException($"动作组包的成员引用了不存在的动作：{key}");
            if (entry.Role != RoleMember)
                throw new InvalidDataException($"动作组包的成员引用了非成员动作：{key}");
            memberKeys.Add(key);
        }

        List<PackagedDependency> packages = LoadPackages(staging);
        var dependencyIds = new HashSet<string>(packages.Select(p => p.Declared.Id), StringComparer.OrdinalIgnoreCase);

        foreach (PackagedActionEntry action in actions)
        {
            var localIds = new HashSet<string>(
                action.Dto.Program?.SubActions.Select(s => (s.Id ?? "").Trim())
                    .Where(s => s.Length > 0) ?? Enumerable.Empty<string>(),
                StringComparer.OrdinalIgnoreCase);
            foreach (var (id, where) in SubActionRefs.Of(action.Dto.Program, action.FilesDir))
            {
                if (localIds.Contains(id) || dependencyIds.Contains(id)) continue;
                if (SubActionStore.Load(id) != null) continue;
                throw new InvalidDataException($"动作组包缺少公共子动作依赖：{id}（{where}）");
            }

            ValidatePackagedRunStarts(action.Dto, byOldId, byName);
        }

        foreach (PackagedDependency dependency in packages)
        {
            foreach (var (id, where) in SubActionRefs.Of(dependency.Def, dependency.FilesDir))
            {
                if (dependencyIds.Contains(id)) continue;
                if (SubActionStore.Load(id) != null) continue;
                throw new InvalidDataException($"动作组包缺少公共子动作依赖：{id}（{where}）");
            }
        }

        return new ActionGroupPackage
        {
            Manifest = manifest,
            GroupName = groupName,
            Description = description,
            MemberKeys = memberKeys,
            Actions = actions,
            Dependencies = packages,
            PackagedIcons = LoadPackagedIcons(staging),
        };
    }

    private static void ValidatePackagedRunStarts(ActionDto action,
        Dictionary<string, PackagedActionEntry> byOldId,
        Dictionary<string, List<PackagedActionEntry>> byName)
    {
        foreach (var (step, label) in EnumerateActionSteps(action))
        {
            if (!step.Unit.Equals("run.start", StringComparison.OrdinalIgnoreCase)) continue;
            if (!step.In.TryGetValue("action", out StepArg? arg)) continue;
            if (arg.Kind != StepArgKind.literal)
                throw new InvalidDataException(
                    $"「{label}」的「启动动作」目标是变量，动作组包无法导入；请重新导出");
            string text = (arg.Literal.AsText() ?? "").Trim();
            if (text.Length == 0)
                throw new InvalidDataException($"「{label}」的「启动动作」没有选择动作，动作组包无法导入");
            if (text.Contains("${", StringComparison.Ordinal))
                throw new InvalidDataException(
                    $"「{label}」的「启动动作」目标是变量，动作组包无法导入；请重新导出");
            if (!TryResolvePackagedAction(text, byOldId, byName, out _, out string? error))
                throw new InvalidDataException($"「{label}」的{error}，无法导入");
        }
    }

    private static bool TryResolvePackagedAction(string text,
        Dictionary<string, PackagedActionEntry> byOldId,
        Dictionary<string, List<PackagedActionEntry>> byName,
        out PackagedActionEntry? resolved, out string? error)
    {
        resolved = null;
        error = null;
        if (byOldId.TryGetValue(text, out PackagedActionEntry? exact))
        {
            resolved = exact;
            return true;
        }
        if (byName.TryGetValue(text, out List<PackagedActionEntry>? list))
        {
            if (list.Count == 1)
            {
                resolved = list[0];
                return true;
            }
            if (list.Count > 1)
            {
                error = $"「启动动作」引用的动作名称「{text}」不唯一";
                return false;
            }
        }
        error = $"「启动动作」引用了包内不存在的动作：{text}";
        return false;
    }

    // ============ 导入执行 ============

    /// <summary>导入一个动作组包（完整事务：成功落盘并选中新组，失败回滚本次新建内容）。</summary>
    public static ActionGroupImportResult ImportActionGroup(string srcPath) =>
        ImportActionGroupAt(ConfigStore.Anchor, srcPath);

    /// <summary>同 <see cref="ImportActionGroup"/>，锚点由调用方给（自测用临时目录）。</summary>
    internal static ActionGroupImportResult ImportActionGroupAt(string anchorPath, string srcPath)
    {
        ActionGroupImportPreview preview = InspectActionGroupAt(anchorPath, srcPath);
        try
        {
            return ImportActionGroupFromPreviewAt(anchorPath, preview);
        }
        finally
        {
            CleanupActionGroup(preview);
        }
    }

    /// <summary>执行一个已预检的动作组导入（自测模拟失败注入用；调用方负责清理预览目录）。</summary>
    internal static ActionGroupImportResult ImportActionGroupFromPreviewAt(string anchorPath,
        ActionGroupImportPreview preview)
    {
        if (preview == null) throw new ArgumentNullException(nameof(preview));
        if (string.IsNullOrWhiteSpace(preview.StagingDir) || !Directory.Exists(preview.StagingDir))
            throw new InvalidDataException("导入暂存目录已不存在，请重新选择动作组文件");

        ActionGroupPackage package = ReadActionGroupPackage(preview.StagingDir);
        string originalName = package.GroupName;

        var usedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var takenNames = new HashSet<string>(
            ActionRegistry.All.Select(a => (a.Name ?? "").Trim()).Where(n => n.Length > 0),
            StringComparer.OrdinalIgnoreCase);
        var oldIdToNewId = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var keyToNewId = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var oldIdToNewName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (PackagedActionEntry entry in package.Actions)
        {
            string newId = NextActionId(usedIds);
            string newName = CopyNaming.Unique(entry.Dto.Name.Trim(), takenNames);
            takenNames.Add(newName);
            oldIdToNewId[entry.OldId] = newId;
            keyToNewId[entry.Declared.Key] = newId;
            oldIdToNewName[entry.OldId] = newName;
        }

        var createdSubActions = new List<string>();
        var installedIcons = new List<string>();
        var prepared = new List<(PackagedActionEntry Entry, ActionDto Dto)>();
        bool registered = false;
        bool saved = false;
        bool committingGroup = false;
        bool committed = false;

        try
        {
            var subMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            ImportDependencies(preview.StagingDir, subMap, createdSubActions);

            // 先改导入的子动作之间的引用，再改动作；复用的子动作已经是目标机现状，不动。
            foreach (string id in createdSubActions)
            {
                SubActionDef def = SubActionStore.Load(id)
                    ?? throw new InvalidDataException($"刚导入的子动作读不出来：{id}");
                string root = SubActionStore.FilesDir(id);
                if (SubActionRefRewriter.Apply(def, subMap, resourceRoot: root) > 0) SubActionStore.Save(def);
                VerifyRefs(def, root);
            }

            Dictionary<string, string> packagedIcons = LoadPackagedIcons(preview.StagingDir);
            foreach (var (sha16, path) in packagedIcons)
            {
                if (IconStore.Exists(sha16)) continue;
                if (IconStore.InstallPackaged(path, sha16, out _)) installedIcons.Add(sha16);
            }

            var byOldId = package.Actions.ToDictionary(a => a.OldId, a => a, StringComparer.OrdinalIgnoreCase);
            var byName = new Dictionary<string, List<PackagedActionEntry>>(StringComparer.OrdinalIgnoreCase);
            foreach (PackagedActionEntry entry in package.Actions)
            {
                string name = entry.Dto.Name.Trim();
                if (!byName.TryGetValue(name, out List<PackagedActionEntry>? list))
                    byName[name] = list = new List<PackagedActionEntry>();
                list.Add(entry);
            }

            foreach (PackagedActionEntry entry in package.Actions)
            {
                ActionDto dto = entry.Dto;
                var localIds = new HashSet<string>(
                    dto.Program?.SubActions.Select(s => (s.Id ?? "").Trim())
                        .Where(s => s.Length > 0) ?? Enumerable.Empty<string>(),
                    StringComparer.OrdinalIgnoreCase);

                if (dto.Program != null)
                {
                    string actionFiles = Path.Combine(preview.StagingDir, "actions", entry.Declared.Key, "files");
                    SubActionRefRewriter.Apply(dto.Program, subMap, localIds, actionFiles);
                    VerifyRefs(dto.Program, localIds, actionFiles);
                }

                RewriteRunStartsForImport(dto, byOldId, byName, oldIdToNewId);

                string newId = keyToNewId[entry.Declared.Key];
                string newName = oldIdToNewName[entry.OldId];
                dto.Id = newId;
                dto.Name = newName;
                dto.Icon = string.IsNullOrWhiteSpace(dto.Icon) ? IconCatalog.Default : dto.Icon;
                if (IconStore.IsCustomLike(dto.Icon)
                    && (!IconStore.TryParse(dto.Icon, out string importedSha) || !IconStore.Exists(importedSha)))
                {
                    AppLog.Warn("Import", $"动作组包缺少自定义图标 {dto.Icon}，导入后回退默认图标");
                    dto.Icon = IconCatalog.Default;
                }
                if (dto.Program != null)
                {
                    dto.Program.Id = newId;
                    dto.Program.Name = newName;
                    dto.Program.Icon = dto.Icon;
                }
                prepared.Add((entry, dto));
            }

            foreach (var (entry, dto) in prepared)
            {
                string sourceFiles = Path.Combine(preview.StagingDir, "actions", entry.Declared.Key, "files");
                if (Directory.Exists(sourceFiles))
                    ActionStore.CopyFilesFrom(anchorPath, dto.Id, sourceFiles);
            }

            foreach (var (_, dto) in prepared) ActionLibrary.Add(dto);
            registered = true;
            ConfigStore.Save();
            saved = true;

            ActionGroupDto? createdGroup = null;
            committingGroup = true;
            ActionGroupStore.Modify(anchorPath, file =>
            {
                string uniqueName = ActionGroupRules.UniqueName(originalName,
                    file.Groups.Select(g => ActionGroupRules.NormalizeName(g.Name)));
                ActionGroupDto group = ActionGroupRules.NewGroup(uniqueName, file.Groups);
                group.Description = package.Description;
                group.ActionIds = package.MemberKeys.Select(k => keyToNewId[k]).ToList();
                file.Groups.Add(group);
                createdGroup = group;
            });
            committingGroup = false;
            committed = true;

            string finalName = createdGroup?.Name ?? originalName;
            var result = new ActionGroupImportResult
            {
                GroupId = createdGroup?.Id ?? "",
                GroupName = finalName,
                OriginalName = originalName,
                Description = package.Description,
                RenamedDueToConflict = !string.Equals(finalName, originalName, StringComparison.Ordinal),
                ActionCount = package.MemberKeys.Count,
                DependencyActionCount = package.Actions.Count(a => a.Role == RoleDependency),
                SubActionCount = package.Dependencies.Count,
                MemberActionIds = package.MemberKeys.Select(k => keyToNewId[k]).ToList(),
                DependencyActionIds = package.Actions.Where(a => a.Role == RoleDependency)
                    .Select(a => keyToNewId[a.Declared.Key]).ToList(),
                ActionIds = prepared.Select(p => p.Dto.Id).ToList(),
                CreatedSubActionIds = createdSubActions.ToList(),
            };
            ConfigStore.NotifyChanged();
            return result;
        }
        catch (Exception ex)
        {
            if (committed) throw;

            bool rollbackFailed = false;
            if (registered)
            {
                foreach (var (_, dto) in prepared) ActionRegistry.Remove(dto.Id);
                registered = false;
            }
            if (saved)
            {
                // 已写进正式清单：按正常删除顺序再存一次，让动作目录进 trash（可恢复）。
                try { ConfigStore.Save(); }
                catch (Exception rollbackEx)
                {
                    rollbackFailed = true;
                    AppLog.Warn("Import", $"回滚动作组导入时保存动作库失败：{rollbackEx.Message}");
                    TryDeleteActionDirs(anchorPath, prepared.Select(p => p.Dto.Id));
                }
            }
            else
            {
                TryDeleteActionDirs(anchorPath, prepared.Select(p => p.Dto.Id));
            }

            RollbackImportedSubActions(createdSubActions);
            RollbackInstalledIcons(installedIcons);
            SubActionStore.Invalidate();

            if (committingGroup)
            {
                throw new InvalidOperationException(
                    "导入失败，已回滚本次新建的动作。" + (rollbackFailed ? "（部分回滚未完成）" : "")
                    + ex.Message, ex);
            }
            throw;
        }
    }

    private static string NextActionId(HashSet<string> used)
    {
        for (int i = 0; i < 200; i++)
        {
            string id = ActionRegistry.NextId();
            if (used.Add(id)) return id;
        }
        string fallback = IdFactory.NewId(used.Contains);
        used.Add(fallback);
        return fallback;
    }

    private static void RewriteRunStartsForImport(ActionDto action,
        Dictionary<string, PackagedActionEntry> byOldId,
        Dictionary<string, List<PackagedActionEntry>> byName,
        Dictionary<string, string> oldIdToNewId)
    {
        foreach (var (step, label) in EnumerateActionSteps(action))
        {
            if (!step.Unit.Equals("run.start", StringComparison.OrdinalIgnoreCase)) continue;
            if (!step.In.TryGetValue("action", out StepArg? arg)) continue;
            string text = arg.Kind == StepArgKind.literal ? (arg.Literal.AsText() ?? "").Trim() : "";
            if (!TryResolvePackagedAction(text, byOldId, byName, out PackagedActionEntry? target, out string? error)
                || target == null)
            {
                throw new InvalidDataException($"「{label}」的{error ?? "启动动作无法解析"}，无法导入");
            }
            if (!oldIdToNewId.TryGetValue(target.OldId, out string? newId))
                throw new InvalidDataException($"「{label}」的启动动作目标未能重映射：{target.Dto.Name}");
            step.In["action"] = StepArg.FromText(newId);
        }
    }

    private static void TryDeleteActionDirs(string anchorPath, IEnumerable<string> actionIds)
    {
        foreach (string id in actionIds)
        {
            try
            {
                string dir = ActionStore.ActionDir(anchorPath, id);
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
            catch (Exception ex)
            {
                AppLog.Warn("Import", $"回滚删除动作目录失败（{id}）：{ex.Message}");
            }
        }
    }

    private static void RollbackInstalledIcons(IEnumerable<string> shas)
    {
        foreach (string sha16 in shas)
        {
            try
            {
                if (!IconStore.Exists(sha16)) continue;
                if (IconStore.CountReferences(sha16) > 0) continue;
                IconStore.Delete(sha16);
            }
            catch (Exception ex)
            {
                AppLog.Warn("Import", $"回滚自定义图标失败（{sha16}）：{ex.Message}");
            }
        }
    }

    // ============ 共用小工具 ============

    /// <summary>枚举动作（含动作内子动作）里的全部步骤，并给出带动作名 / 步号的标签。</summary>
    private static IEnumerable<(Step Step, string Label)> EnumerateActionSteps(ActionDto action)
    {
        if (action.Program == null) yield break;
        string head = string.IsNullOrWhiteSpace(action.Name) ? action.Id : action.Name.Trim();
        var steps = new List<(Step Step, string Path, string Label, int Depth)>();
        ProgramWalker.CollectSteps(action.Program.Steps, "/steps", $"动作「{head}」", 1, steps);
        foreach (var item in steps) yield return (item.Step, item.Label);

        foreach (SubActionDef local in action.Program.SubActions)
        {
            steps.Clear();
            string subName = string.IsNullOrWhiteSpace(local.Name) ? local.Id : local.Name;
            ProgramWalker.CollectSteps(local.Steps, "/steps",
                $"动作「{head}」 › 子动作「{subName}」", 1, steps);
            foreach (var item in steps) yield return (item.Step, item.Label);
        }
    }

    /// <summary>动作是否引用了用户资源目录 / <c>${__resources}</c> / 绝对路径（这些文件不随包带走）。</summary>
    private static bool ActionUsesExternalResource(ActionDto action)
    {
        foreach (string path in ActionReferences.ResourcePaths(action))
            if (IsExternalResourceText(path)) return true;

        foreach (Step step in ProgramWalker.AllSteps(action.Program))
        {
            foreach (StepArg arg in step.In.Values)
            {
                if (arg.Kind != StepArgKind.literal) continue;
                if (IsExternalResourceText(arg.Literal.AsText())) return true;
            }
        }
        return false;
    }

    private static bool IsExternalResourceText(string? text)
    {
        string value = (text ?? "").Trim();
        if (value.Length == 0) return false;
        if (value.Contains("${__resources}", StringComparison.OrdinalIgnoreCase)) return true;

        string normalized = value.Replace('\\', '/');
        if (normalized.Contains("/resources/", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("resources/", StringComparison.OrdinalIgnoreCase))
            return true;

        try { if (Path.IsPathRooted(value)) return true; } catch { /* 非法路径不当作外部资源 */ }
        if (value.Length >= 3 && char.IsLetter(value[0]) && value[1] == ':'
            && value[2] is '\\' or '/') return true;
        return value.StartsWith(@"\\", StringComparison.Ordinal);
    }

    private static PayloadStats MeasureFiles(string? dir, bool skipWorkFiles = true)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            return new PayloadStats(0, 0, 0, "");

        int files = 0, executables = 0;
        long size = 0;
        var extCounts = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (string file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            string name = Path.GetFileName(file);
            if (skipWorkFiles && ShouldSkip(name)) continue;
            files++;
            try { size += new FileInfo(file).Length; } catch { /* 单个文件读不到不影响统计 */ }
            string ext = Path.GetExtension(file).ToLowerInvariant();
            if (!ExecExtensions.Contains(ext)) continue;
            executables++;
            extCounts[ext] = extCounts.TryGetValue(ext, out int count) ? count + 1 : 1;
        }

        string summary = string.Join("、", extCounts.Select(pair => $"{pair.Value} 个 {pair.Key}"));
        return new PayloadStats(files, executables, size, summary);
    }
}
