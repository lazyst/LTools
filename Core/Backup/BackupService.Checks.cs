using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using LTools.Config;
using LTools.Core.Actions;
using LTools.Core.Ai;
using LTools.Core.Api;
using LTools.Core.Storage;
using LTools.Features;
using LTools.Features.Builtin;
using LTools.Features.CapturePro;
using LTools.Features.Guide;

namespace LTools.Core;

internal static partial class BackupService
{
    private static readonly Regex IconFileShaPattern = new(@"-([0-9a-f]{16})\.png$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly JsonSerializerOptions GuideBackupJson = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private static readonly JsonSerializerOptions HistoryCheckJson = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private sealed class ItemCheck
    {
        public readonly List<string> Errors = new();
        public readonly List<string> Warnings = new();
        private readonly HashSet<string> _errorSet = new(StringComparer.Ordinal);
        private readonly HashSet<string> _warningSet = new(StringComparer.Ordinal);
        public AppConfig? Config { get; set; }

        public void Error(string message)
        {
            if (_errorSet.Add(message)) Errors.Add(message);
        }

        public void Warn(string message)
        {
            if (_warningSet.Add(message)) Warnings.Add(message);
        }
    }

    /// <summary>数据根下属于某备份项的相对路径（目录 / 偏好文件）是否存在。</summary>
    private static bool BackupItemExists(BackupItemDef def, string root, string anchor)
    {
        if (def.ConfigFiles.Length > 0)
        {
            string configDir = ConfigBundle.ConfigDir(anchor);
            if (def.ConfigFiles.Any(f => File.Exists(Path.Combine(configDir, f)))) return true;
        }
        if (def.Dirs.Length > 0 && def.Dirs.Any(d => Directory.Exists(Path.Combine(root, d)))) return true;
        if (!string.IsNullOrEmpty(def.PreferencePath) &&
            File.Exists(Path.Combine(root, def.PreferencePath.Replace('/', Path.DirectorySeparatorChar))))
            return true;
        return false;
    }

    private static ItemCheck CheckBackupItem(BackupItemDef def, string root, string anchor, bool forImport)
    {
        var check = new ItemCheck();
        switch (def.Id)
        {
            case BackupCatalog.Core:
                CheckCoreItem(root, anchor, check);
                break;
            case BackupCatalog.Settings:
                CheckSettingsItem(root, anchor, check);
                break;
            case BackupCatalog.Ai:
                CheckPreferenceItem(def, root, check);
                break;
            case BackupCatalog.Api:
                CheckPreferenceItem(def, root, check);
                break;
            case BackupCatalog.Guides:
                CheckGuidesItem(Path.Combine(root, "guides"), check);
                break;
            case BackupCatalog.Captures:
                CheckCapturesItem(Path.Combine(root, "captures"), check);
                break;
            case BackupCatalog.Pins:
                CheckPinsItem(Path.Combine(root, "pins"), check);
                break;
            default:
                // state / notes 无索引与跨文件引用，只做整目录读写。
                break;
        }
        return check;
    }

    private static void CheckSettingsItem(string root, string anchor, ItemCheck check)
    {
        string configDir = ConfigBundle.ConfigDir(anchor);
        foreach (string file in BackupCatalog.Find(BackupCatalog.Settings)!.ConfigFiles)
        {
            string path = Path.Combine(configDir, file);
            if (!File.Exists(path))
            {
                check.Error($"缺少 configs/{file}");
                continue;
            }
            try
            {
                string json = File.ReadAllText(path, Encoding.UTF8);
                if (string.Equals(file, "settings.json", StringComparison.OrdinalIgnoreCase))
                    JsonSerializer.Deserialize<SettingsFile>(json, ConfigBundle.Options);
                else if (string.Equals(file, "floating.json", StringComparison.OrdinalIgnoreCase))
                    JsonSerializer.Deserialize<FloatingFile>(json, ConfigBundle.Options);
                else if (string.Equals(file, "macros.json", StringComparison.OrdinalIgnoreCase))
                    JsonSerializer.Deserialize<MacroFile>(json, ConfigBundle.Options);
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                check.Error($"configs/{file} 无法解析：{ex.Message}");
            }
        }
    }

    private static void CheckPreferenceItem(BackupItemDef def, string root, ItemCheck check)
    {
        string rel = def.PreferencePath ?? "";
        string path = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path))
        {
            check.Error($"缺少 {rel}");
            return;
        }
        try
        {
            string json = File.ReadAllText(path, Encoding.UTF8);
            if (def.Id == BackupCatalog.Ai) AiSettings.ParseBackupJson(json);
            else ApiSettings.ParseBackupJson(json);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            check.Error($"{rel} 无法解析：{ex.Message}");
        }
    }

    private static void CheckCoreItem(string root, string anchor, ItemCheck check)
    {
        string configDir = ConfigBundle.ConfigDir(anchor);
        string[] coreConfigFiles = BackupCatalog.Find(BackupCatalog.Core)!.ConfigFiles;
        bool missing = false;
        foreach (string file in coreConfigFiles)
        {
            if (!File.Exists(Path.Combine(configDir, file)))
            {
                check.Error($"缺少 configs/{file}");
                missing = true;
            }
        }
        if (missing) return;

        // actions/ 目录存在（含空）才是权威：空动作目录是合法状态，不能回落到种子动作。
        string actionsDir = Path.Combine(root, "actions");
        if (!Directory.Exists(actionsDir)) Directory.CreateDirectory(actionsDir);

        AppConfig cfg;
        try
        {
            cfg = AppConfig.LoadStrict(anchor);
        }
        catch (Exception ex)
        {
            check.Error("配置无法解析：" + ex.Message);
            return;
        }
        check.Config = cfg;

        var liveActions = new HashSet<string>(StringComparer.Ordinal);
        foreach (ActionDto action in cfg.Actions ?? new List<ActionDto>())
        {
            if (!string.IsNullOrWhiteSpace(action.Id)) liveActions.Add(action.Id);
        }

        HashSet<string> iconShas = CollectIconShas(Path.Combine(root, "icons"));
        var globalSubs = new Dictionary<string, SubActionDef>(StringComparer.OrdinalIgnoreCase);
        string subDir = Path.Combine(root, "subactions");
        if (Directory.Exists(subDir))
        {
            foreach (string file in Directory.EnumerateFiles(subDir, "*.json", SearchOption.TopDirectoryOnly)
                         .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                string subId = Path.GetFileNameWithoutExtension(file);
                try
                {
                    SubActionDef def = SubActionStore.Deserialize(File.ReadAllText(file, Encoding.UTF8));
                    def.Id = subId;
                    globalSubs[subId] = def;
                }
                catch (Exception ex)
                {
                    check.Error($"全局子动作 subactions/{Path.GetFileName(file)} 无法解析：{ex.Message}");
                }
            }
        }

        foreach (ActionDto action in cfg.Actions ?? new List<ActionDto>())
        {
            string label = $"动作「{ActionName(action)}」";
            CheckCustomIcon(action.Icon, label, iconShas, check);
            string filesRoot = Path.Combine(actionsDir, action.Id ?? "", "files");
            CheckProgramReferences(action.Program, label, filesRoot, globalSubs, iconShas, check);
        }

        foreach (var pair in globalSubs.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
        {
            SubActionDef def = pair.Value;
            string label = $"全局子动作「{SubActionName(def)}」";
            CheckCustomIcon(def.Icon, label, iconShas, check);
            string filesRoot = Path.Combine(subDir, pair.Key, "files");
            foreach (var reference in SubActionRefs.Of(def, filesRoot))
            {
                string target = (reference.Id ?? "").Trim();
                if (target.Length == 0) continue;
                if (!globalSubs.ContainsKey(target))
                    check.Error($"{label}引用了不存在的全局子动作「{target}」");
            }
        }

        string stagingDir = Path.Combine(root, "staging");
        if (Directory.Exists(stagingDir))
        {
            foreach (string dir in Directory.EnumerateDirectories(stagingDir)
                         .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                string programPath = Path.Combine(dir, "program.json");
                if (!File.Exists(programPath)) continue;
                string dirName = Path.GetFileName(dir);
                ActionProgram? program;
                try
                {
                    program = JsonSerializer.Deserialize<ActionProgram>(
                        File.ReadAllText(programPath, Encoding.UTF8), DraftStore.Json);
                    if (program == null) throw new JsonException("解析结果为空");
                }
                catch (Exception ex)
                {
                    check.Error($"草稿 {dirName} 的 program.json 无法解析：{ex.Message}");
                    continue;
                }
                string label = $"草稿「{(string.IsNullOrWhiteSpace(program.Name) ? dirName : program.Name)}」";
                CheckProgramReferences(program, label, Path.Combine(dir, "files"),
                    globalSubs, iconShas, check);
            }
        }

        // 配置里的动作 Id 引用必须都能在 actions/ 里找到（内置功能引用放行）。
        foreach (HotkeyGroup group in cfg.Hotkeys?.Groups ?? new List<HotkeyGroup>())
            foreach (HotkeyBinding binding in group.Bindings ?? new List<HotkeyBinding>())
                CheckActionRef(binding.ActionId, "hotkeys.json 的绑定引用了不存在的动作 Id：", liveActions, check);

        if (cfg.Panel != null)
        {
            CheckPanelArea(cfg.Panel.Global, liveActions, check);
            CheckPanelArea(cfg.Panel.Context, liveActions, check);
        }

        foreach (TriggerRule rule in cfg.Triggers?.Rules ?? new List<TriggerRule>())
            CheckActionRef(rule.ActionRef, "triggers.json 的规则引用了不存在的动作 Id：", liveActions, check);

        // 动作组只收录动作库里的动作 Id，内置功能不进动作组（与 ActionGroupRules.RemoveMissingActionReferences 同口径）。
        foreach (ActionGroupDto group in cfg.ActionGroups?.Groups ?? new List<ActionGroupDto>())
        {
            foreach (string actionId in group.ActionIds ?? new List<string>())
            {
                if (string.IsNullOrWhiteSpace(actionId) || liveActions.Contains(actionId)) continue;
                check.Error($"actiongroups.json 的动作组「{group.Name}」引用了不存在的动作 Id：{actionId}");
            }
        }

        // 托盘菜单的内置功能用 Kind=feature；Kind=action 只认动作库里的动作 Id（与 TrayMenuCatalog.ResolveKind 同口径）。
        foreach (TrayMenuItemFile item in cfg.TrayMenu?.Items ?? new List<TrayMenuItemFile>())
        {
            if (!string.Equals(item.Kind, TrayMenuKinds.Action, StringComparison.Ordinal)) continue;
            if (string.IsNullOrWhiteSpace(item.Ref) || liveActions.Contains(item.Ref)) continue;
            check.Error($"ui.json 的托盘菜单引用了不存在的动作 Id：{item.Ref}");
        }
    }

    private static void CheckPanelArea(PanelAreaDto? area, HashSet<string> liveActions, ItemCheck check)
    {
        if (area == null) return;
        foreach (PanelSceneDto scene in area.Scenes ?? new List<PanelSceneDto>())
        {
            foreach (PanelGroupDto group in scene.Groups ?? new List<PanelGroupDto>())
                foreach (string actionId in group.Actions ?? new List<string>())
                    CheckPanelAction(actionId, liveActions, check);
        }
        foreach (PanelGroupDto group in area.Common ?? new List<PanelGroupDto>())
            foreach (string actionId in group.Actions ?? new List<string>())
                CheckPanelAction(actionId, liveActions, check);
    }

    private static void CheckPanelAction(string actionId, HashSet<string> liveActions, ItemCheck check)
    {
        if (string.IsNullOrWhiteSpace(actionId)) return;
        if (BindingRef.IsLive(actionId, liveActions)) return;
        check.Error($"panel.json 的分组引用了不存在的动作 Id：{actionId}");
    }

    private static void CheckActionRef(string? actionId, string prefix, HashSet<string> liveActions, ItemCheck check)
    {
        if (string.IsNullOrWhiteSpace(actionId)) return;
        if (BindingRef.IsLive(actionId, liveActions)) return;
        check.Error(prefix + actionId);
    }

    private static void CheckProgramReferences(ActionProgram? program, string ownerLabel, string filesRoot,
        Dictionary<string, SubActionDef> globalSubs, HashSet<string> iconShas, ItemCheck check)
    {
        if (program == null) return;

        var localIds = new HashSet<string>(
            program.SubActions.Select(s => (s.Id ?? "").Trim()).Where(s => s.Length > 0),
            StringComparer.OrdinalIgnoreCase);

        CheckCustomIcon(program.Icon, ownerLabel, iconShas, check);
        foreach (SubActionDef local in program.SubActions)
            CheckCustomIcon(local.Icon, ownerLabel, iconShas, check);

        foreach (var reference in SubActionRefs.Of(program, filesRoot))
        {
            string target = (reference.Id ?? "").Trim();
            if (target.Length == 0) continue;
            if (localIds.Contains(target)) continue;
            if (!globalSubs.ContainsKey(target))
                check.Error($"{ownerLabel}引用了不存在的全局子动作「{target}」");
        }
    }

    private static void CheckCustomIcon(string? icon, string ownerLabel, HashSet<string> iconShas, ItemCheck check)
    {
        string value = (icon ?? "").Trim();
        if (value.Length == 0 || !IconStore.IsCustomLike(value)) return;
        if (!IconStore.TryParse(value, out string sha16))
        {
            check.Error($"{ownerLabel}的自定义图标引用格式不合法：{value}");
            return;
        }
        if (!iconShas.Contains(sha16))
            check.Error($"{ownerLabel}引用了缺失的自定义图标 {value}");
    }

    private static HashSet<string> CollectIconShas(string iconsDir)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (!Directory.Exists(iconsDir)) return set;
        foreach (string path in Directory.EnumerateFiles(iconsDir, "*.png", SearchOption.TopDirectoryOnly))
        {
            string name = Path.GetFileName(path);
            if (name.StartsWith(".tmp-", StringComparison.OrdinalIgnoreCase)) continue;
            Match match = IconFileShaPattern.Match(name);
            if (match.Success) set.Add(match.Groups[1].Value.ToLowerInvariant());
        }
        return set;
    }

    private static string ActionName(ActionDto action) =>
        string.IsNullOrWhiteSpace(action.Name) ? action.Id : action.Name;

    private static string SubActionName(SubActionDef def) =>
        string.IsNullOrWhiteSpace(def.Name) ? def.Id : def.Name;

    // ============ 指南 / 采集 / 贴图 索引校验 ============

    private static void CheckGuidesItem(string guidesDir, ItemCheck check)
    {
        if (!Directory.Exists(guidesDir)) return;
        foreach (string guideDir in Directory.EnumerateDirectories(guidesDir)
                     .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            string id = Path.GetFileName(guideDir);
            string jsonPath = Path.Combine(guideDir, "guide.json");
            if (!File.Exists(jsonPath))
            {
                check.Error($"指南 {id} 缺少 guide.json");
                continue;
            }
            GuideDto? dto;
            try
            {
                dto = JsonSerializer.Deserialize<GuideDto>(File.ReadAllText(jsonPath, Encoding.UTF8), GuideBackupJson);
                if (dto == null) throw new JsonException("解析结果为空");
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                check.Error($"指南 {id} 的 guide.json 无法解析：{ex.Message}");
                continue;
            }
            string label = string.IsNullOrWhiteSpace(dto.Title) ? id : dto.Title;
            foreach (GuideStep step in dto.Steps ?? new List<GuideStep>())
            {
                string image = (step?.Image ?? "").Trim();
                if (image.Length == 0) continue;
                string? full = ResolveWithin(guideDir, image);
                if (full == null)
                {
                    check.Error($"指南 {id} 的步骤图片路径越界：{image}");
                    continue;
                }
                if (!File.Exists(full))
                    check.Warn($"操作指南「{label}」缺少步骤图片：{image}");
            }
        }
    }

    private static void CheckCapturesItem(string capturesDir, ItemCheck check)
    {
        if (!Directory.Exists(capturesDir)) return;
        string catalogPath = Path.Combine(capturesDir, "catalog.json");
        if (!File.Exists(catalogPath)) return;

        CaptureCatalogFile? file;
        try
        {
            file = JsonSerializer.Deserialize<CaptureCatalogFile>(
                File.ReadAllText(catalogPath, Encoding.UTF8), HistoryCheckJson);
            if (file == null) throw new JsonException("解析结果为空");
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            check.Error($"catalog.json 无法解析：{ex.Message}");
            return;
        }

        foreach (CaptureEntry? entry in file.Items ?? new List<CaptureEntry>())
        {
            if (entry == null || string.IsNullOrWhiteSpace(entry.Id))
            {
                check.Error("catalog.json 的条目缺少 Id");
                continue;
            }
            if (!IsSafeFileStem(entry.Id))
            {
                check.Error($"catalog.json 的条目 Id 非法：{entry.Id}");
                continue;
            }

            if (string.Equals(entry.Kind, CaptureCatalog.KindRecord, StringComparison.OrdinalIgnoreCase))
            {
                bool hasFile = false;
                foreach (string field in new[] { entry.File, entry.Display, entry.Cursor })
                {
                    if (string.IsNullOrWhiteSpace(field)) continue;
                    if (!string.IsNullOrWhiteSpace(entry.File) &&
                        string.Equals(field, entry.File, StringComparison.Ordinal))
                        hasFile = true;
                    CheckHistoryFile(capturesDir, field, $"采集历史「{entry.Id}」", check);
                }
                if (!hasFile)
                    check.Warn($"采集历史「{entry.Id}」缺少录屏文件");
            }
            else
            {
                string assetRel = "assets/" + entry.Id + ".png";
                if (!File.Exists(Path.Combine(capturesDir, "assets", entry.Id + ".png")))
                    check.Warn($"采集历史「{entry.Id}」缺少成品图：{assetRel}");
                CheckHistoryFile(capturesDir, entry.Display, $"采集历史「{entry.Id}」", check);
                CheckHistoryFile(capturesDir, entry.Cursor, $"采集历史「{entry.Id}」", check);
            }
        }
    }

    private static void CheckPinsItem(string pinsDir, ItemCheck check)
    {
        if (!Directory.Exists(pinsDir)) return;
        string indexPath = Path.Combine(pinsDir, "pins.json");
        if (!File.Exists(indexPath)) return;

        PinStoreFile? file;
        try
        {
            file = JsonSerializer.Deserialize<PinStoreFile>(
                File.ReadAllText(indexPath, Encoding.UTF8), HistoryCheckJson);
            if (file == null) throw new JsonException("解析结果为空");
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            check.Error($"pins.json 无法解析：{ex.Message}");
            return;
        }

        if (file.Version > PinStore.FormatVersion)
        {
            check.Warn($"贴图历史索引版本为 {file.Version}，高于当前支持的 {PinStore.FormatVersion}，会按空表处理");
            return;
        }

        foreach (PinRecord? record in file.Items ?? new List<PinRecord>())
        {
            if (record == null || string.IsNullOrWhiteSpace(record.Id))
            {
                check.Error("pins.json 的条目缺少 Id");
                continue;
            }
            if (!IsSafeFileStem(record.Id))
            {
                check.Error($"pins.json 的条目 Id 非法：{record.Id}");
                continue;
            }
            if (PinStore.NormalizeKind(record.Kind) != PinStore.KindImage) continue;
            string rel = "assets/" + record.Id + ".png";
            if (!File.Exists(Path.Combine(pinsDir, "assets", record.Id + ".png")))
                check.Warn($"贴图历史「{record.Id}」缺少图片：{rel}");
        }
    }

    private static void CheckHistoryFile(string root, string? relative, string label, ItemCheck check)
    {
        if (string.IsNullOrWhiteSpace(relative)) return;
        string? full = ResolveWithin(root, relative);
        if (full == null)
        {
            check.Error($"{label}的索引路径越界：{relative}");
            return;
        }
        if (!File.Exists(full))
            check.Warn($"{label}缺少文件：{relative}");
    }

    private static string? ResolveWithin(string root, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative)) return null;
        string rel = relative.Replace('\\', '/');
        if (rel.StartsWith('/') || Path.IsPathRooted(rel)) return null;
        string rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string candidate;
        try
        {
            candidate = Path.GetFullPath(Path.Combine(rootFull, rel.Replace('/', Path.DirectorySeparatorChar)));
        }
        catch
        {
            return null;
        }
        string prefix = rootFull + Path.DirectorySeparatorChar;
        if (!candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        return candidate;
    }

    private static bool IsSafeFileStem(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        if (id is "." or "..") return false;
        if (id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
        return id.IndexOf('\\') < 0 && id.IndexOf('/') < 0;
    }

    // ============ 错误格式化 ============

    private static string FormatItemProblems(string prefix, IReadOnlyList<string> problems, int max = 4)
    {
        if (problems.Count == 0) return prefix;
        string detail = string.Join("；", problems.Take(max));
        if (problems.Count > max) detail += $"；另有 {problems.Count - max} 处";
        return prefix + detail;
    }

    private static void ThrowIfImportProblems(BackupItemDef def, ItemCheck check)
    {
        if (check.Errors.Count == 0) return;
        throw new InvalidDataException(
            FormatItemProblems($"备份的「{def.Label}」项不完整：", check.Errors));
    }

    private static void ThrowIfExportProblems(BackupItemDef def, ItemCheck check)
    {
        if (check.Errors.Count == 0) return;
        throw new InvalidDataException(
            FormatItemProblems($"无法导出「{def.Label}」：", check.Errors));
    }
}
