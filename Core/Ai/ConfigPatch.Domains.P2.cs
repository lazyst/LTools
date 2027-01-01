using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using LTools.Config;
using LTools.Core;
using LTools.Core.Link;
using LTools.Core.Share;
using LTools.Features;
using LTools.Features.Builtin;
using LTools.Features.Panel;

namespace LTools.Core.Ai;

internal static partial class ConfigPatch
{
    private const int MaxMatchFieldLength = 1024;

    private static FloatingFile EnsureFloating(FloatingFile file)
    {
        file.Floating ??= new FloatingConfig();
        file.Floating.Preferences ??= new FloatingPreferencesDto();
        return file;
    }

    private static MacroFile EnsureMacros(MacroFile file)
    {
        file.Macros ??= new MacroConfig();
        return file;
    }

    // ============ 视图（脱敏） ============

    private static JsonNode SettingsView(SettingsFile file)
    {
        JsonNode view = View(file);
        if (view is JsonObject root)
        {
            if (FindChild(root, "translation") is JsonObject tr) MaskSecret(tr, "apiKey");
            if (FindChild(root, "share") is JsonObject share) MaskSecret(share, "token");
        }
        return view;
    }

    private static JsonNode AiView(AiSettings settings)
    {
        return new JsonObject
        {
            ["enabled"] = settings.Enabled,
            ["port"] = settings.Port,
            ["allowRealRun"] = settings.AllowRealRun,
            ["token"] = string.IsNullOrEmpty(settings.Token) ? "" : "***",
        };
    }

    private static JsonObject? FindChild(JsonObject obj, string key)
    {
        string? name = ((JsonObject)obj).Select(pair => pair.Key)
            .FirstOrDefault(candidate => string.Equals(candidate, key, StringComparison.OrdinalIgnoreCase));
        return name != null && obj[name] is JsonObject child ? child : null;
    }

    private static void MaskSecret(JsonObject obj, string key)
    {
        string? name = obj.Select(pair => pair.Key)
            .FirstOrDefault(candidate => string.Equals(candidate, key, StringComparison.OrdinalIgnoreCase));
        if (name == null) return;
        if (obj[name] is JsonValue value && value.TryGetValue(out string? text) && !string.IsNullOrEmpty(text))
            obj[name] = "***";
    }

    private static void RestoreSettingsSecrets(JsonNode view, SettingsFile before, IReadOnlyList<ConfigPatchOp> ops)
    {
        if (view is not JsonObject root) return;
        if (FindChild(root, "translation") is JsonObject tr)
            RestoreSecret(tr, "apiKey", before.Translation?.ApiKey, ReplacesProperty(ops, "translation"));
        if (FindChild(root, "share") is JsonObject share)
            RestoreSecret(share, "token", before.Share?.Token, ReplacesProperty(ops, "share"));
    }

    /// <summary>本次补丁是否整段 add / replace 了指定顶层段（整段省略密钥字段 = 保留原值）。</summary>
    private static bool ReplacesProperty(IReadOnlyList<ConfigPatchOp> ops, string property)
    {
        foreach (ConfigPatchOp op in ops)
        {
            if (op.Op is not ("add" or "replace") || op.Value is not JsonObject) continue;
            List<string> tokens = ParsePointer(op.Path);
            if (tokens.Count == 1 && string.Equals(tokens[0], property, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static void RestoreSecret(JsonObject obj, string key, string? original, bool parentReplaced)
    {
        string? name = obj.Select(pair => pair.Key)
            .FirstOrDefault(candidate => string.Equals(candidate, key, StringComparison.OrdinalIgnoreCase));
        if (name == null)
        {
            if (parentReplaced && !string.IsNullOrEmpty(original)) obj[key] = original;
            return;
        }
        if (string.IsNullOrEmpty(original)) return;
        if (obj[name] is JsonValue value && value.TryGetValue(out string? text) && text == "***")
            obj[name] = original;
    }

    private static bool LooksMasked(string? text)
    {
        string value = (text ?? "").Trim();
        if (value.Length == 0) return false;
        if (value == "***") return true;
        if (value.Contains('…') || value.Contains('•')) return true;
        return value.Length >= 3 && value.All(ch => ch == '*');
    }

    private static void RejectMaskedSecretWrite(string path, JsonNode? value, IEnumerable<string?> originals)
    {
        void Check(JsonNode? node, string at)
        {
            if (node is JsonObject obj)
            {
                foreach ((string key, JsonNode? child) in obj)
                {
                    string childAt = at + "/" + EscapePointer(key);
                    if (IsSecretName(key))
                    {
                        if (child is JsonValue scalar && scalar.TryGetValue(out string? text)
                            && (LooksMasked(text) || originals.Any(original => !string.IsNullOrEmpty(original)
                                && string.Equals(text, TokenUtil.Mask(original), StringComparison.Ordinal))))
                            throw new AiToolException("secret_masked",
                                "不要把掩码写回密钥字段：给真实新值，或省略该字段保留原值。", path: childAt);
                    }
                    Check(child, childAt);
                }
            }
            else if (node is JsonArray array)
            {
                for (int i = 0; i < array.Count; i++) Check(array[i], at + "/" + i);
            }
        }

        // 先按字段路径判断（op.Value 可能是标量），再扫对象里嵌套的密钥字段。
        if (value is JsonValue single && single.TryGetValue(out string? scalarText)
            && IsSecretName(path[(path.LastIndexOf('/') + 1)..]))
        {
            if (LooksMasked(scalarText) || originals.Any(original => !string.IsNullOrEmpty(original)
                    && string.Equals(scalarText, TokenUtil.Mask(original), StringComparison.Ordinal)))
                throw new AiToolException("secret_masked",
                    "不要把掩码写回密钥字段：给真实新值，或省略该字段保留原值。", path: path);
        }
        Check(value, path);
    }

    private static bool IsSecretName(string name) =>
        string.Equals(name, "apiKey", StringComparison.OrdinalIgnoreCase)
        || string.Equals(name, "token", StringComparison.OrdinalIgnoreCase);

    private static void RejectSettingsSecretWrites(IReadOnlyList<ConfigPatchOp> ops, SettingsFile before)
    {
        var originals = new[] { before.Translation?.ApiKey, before.Share?.Token };
        foreach (ConfigPatchOp op in ops)
        {
            if (op.Op is not ("add" or "replace") || !op.HasValue || op.Value == null) continue;
            RejectMaskedSecretWrite(op.Path, op.Value, originals);
        }
    }

    // ============ settings ============

    private static Dictionary<string, object?> PatchSettings(string domain, string anchor,
        IReadOnlyList<ConfigPatchOp> ops, string expectedRevision)
    {
        SettingsFile? written = null;
        string finalRevision = "";
        var applied = new List<Dictionary<string, object?>>();
        var assigned = new List<Dictionary<string, object?>>();

        try
        {
            SettingsStore.Modify(anchor, file =>
            {
                SettingsFile raw = ConfigBundle.ReadSettingsStrict(anchor);
                JsonNode view = SettingsView(raw);
                CheckExpected(expectedRevision, Revision(view));
                RejectReadOnlyWrites("settings", ops);
                RejectSettingsSecretWrites(ops, raw);

                PatchDocumentResult result = ApplyDocument(view, ops, _ => IdFactory.NewId());
                RestoreSettingsSecrets(view, raw, ops);
                SettingsFile next = Deserialize<SettingsFile>(view);

                List<ConfigIssue> issues = ConfigFieldRules.ValidateSettings(next);
                if (issues.Count > 0)
                    throw InvalidConfig("设置校验失败：" + issues[0].Message, issues);
                ConfigFieldRules.NormalizeSettings(next);

                JsonNode finalView = SettingsView(next);
                finalRevision = Revision(finalView);
                applied = result.Applied;
                assigned = result.Assigned;
                CopySettings(next, file);
                written = next;
            });
        }
        catch (InvalidOperationException ex) when (IsConfigParseError(ex))
        {
            throw new AiToolException("config_invalid", "配置文件无法解析，本次写入已取消（原文件保留）：" + ex.Message);
        }

        SettingsFile saved = written ?? throw new AiToolException("internal_error", "设置配置写入回调未执行");
        ConfigStore.ReloadRuntime("settings.json");
        try { ShareServer.Apply(saved.Share); }
        catch (Exception ex) { AppLog.Warn("Ai", $"同步共享运行状态失败：{ex.Message}"); }

        SettingsFile disk = ConfigBundle.ReadSettingsStrict(anchor);
        string diskRevision = Revision(SettingsView(disk));
        if (!string.Equals(diskRevision, finalRevision, StringComparison.Ordinal))
            throw new AiToolException("internal_error", "写后回读校验不一致，请先 config_get 读回确认。");

        return Payload(domain, finalRevision, applied, assigned, null, null);
    }

    // ============ ui ============

    private static Dictionary<string, object?> PatchUi(string domain, string anchor,
        IReadOnlyList<ConfigPatchOp> ops, string expectedRevision)
    {
        UiStateFile? written = null;
        string finalRevision = "";
        var applied = new List<Dictionary<string, object?>>();
        var assigned = new List<Dictionary<string, object?>>();

        try
        {
            UiStore.Modify(anchor, file =>
            {
                UiStateFile raw = ConfigBundle.ReadUiStrict(anchor);
                JsonNode view = View(raw);
                CheckExpected(expectedRevision, Revision(view));
                RejectReadOnlyWrites("ui", ops);

                PatchDocumentResult result = ApplyDocument(view, ops, _ => IdFactory.NewId());
                UiStateFile next = Deserialize<UiStateFile>(view);

                List<ConfigIssue> issues = ConfigFieldRules.ValidateUi(next);
                if (issues.Count > 0)
                    throw InvalidConfig("界面状态校验失败：" + issues[0].Message, issues);
                ConfigFieldRules.NormalizeUi(next);

                finalRevision = Revision(View(next));
                applied = result.Applied;
                assigned = result.Assigned;
                CopyUi(next, file);
                written = next;
            });
        }
        catch (InvalidOperationException ex) when (IsConfigParseError(ex))
        {
            throw new AiToolException("config_invalid", "配置文件无法解析，本次写入已取消（原文件保留）：" + ex.Message);
        }

        _ = written ?? throw new AiToolException("internal_error", "界面状态写入回调未执行");
        ConfigStore.ReloadRuntime("ui.json");

        UiStateFile disk = ConfigBundle.ReadUiStrict(anchor);
        string diskRevision = Revision(View(disk));
        if (!string.Equals(diskRevision, finalRevision, StringComparison.Ordinal))
            throw new AiToolException("internal_error", "写后回读校验不一致，请先 config_get 读回确认。");

        return Payload(domain, finalRevision, applied, assigned, null, null);
    }

    // ============ floating ============

    private static Dictionary<string, object?> PatchFloating(string domain, string anchor,
        IReadOnlyList<ConfigPatchOp> ops, string expectedRevision)
    {
        FloatingFile? written = null;
        string finalRevision = "";
        var applied = new List<Dictionary<string, object?>>();
        var assigned = new List<Dictionary<string, object?>>();

        try
        {
            FloatingStore.Modify(anchor, file =>
            {
                FloatingFile raw = EnsureFloating(ConfigBundle.ReadFloatingStrict(anchor));
                JsonNode view = View(raw);
                CheckExpected(expectedRevision, Revision(view));
                RejectReadOnlyWrites("floating", ops);

                PatchDocumentResult result = ApplyDocument(view, ops, _ => IdFactory.NewId());
                FloatingFile next = Deserialize<FloatingFile>(view);

                List<ConfigIssue> issues = ConfigFieldRules.ValidateFloating(next);
                if (issues.Count > 0)
                    throw InvalidConfig("悬浮偏好校验失败：" + issues[0].Message, issues);
                ConfigFieldRules.NormalizeFloating(next);

                finalRevision = Revision(View(next));
                applied = result.Applied;
                assigned = result.Assigned;
                CopyFloating(next, file);
                written = next;
            });
        }
        catch (InvalidOperationException ex) when (IsConfigParseError(ex))
        {
            throw new AiToolException("config_invalid", "配置文件无法解析，本次写入已取消（原文件保留）：" + ex.Message);
        }

        _ = written ?? throw new AiToolException("internal_error", "悬浮偏好写入回调未执行");
        ConfigStore.ReloadRuntime("floating.json");

        FloatingFile disk = ConfigBundle.ReadFloatingStrict(anchor);
        string diskRevision = Revision(View(EnsureFloating(disk)));
        if (!string.Equals(diskRevision, finalRevision, StringComparison.Ordinal))
            throw new AiToolException("internal_error", "写后回读校验不一致，请先 config_get 读回确认。");

        return Payload(domain, finalRevision, applied, assigned, null, null);
    }

    // ============ macros ============

    private static Dictionary<string, object?> PatchMacros(string domain, string anchor,
        IReadOnlyList<ConfigPatchOp> ops, string expectedRevision)
    {
        if (MacroRecorder.IsRecording || MacroPlayer.IsPlaying)
            throw new AiToolException("busy", "正在录制或回放键鼠宏，等结束再改 macros 配置。");

        MacroFile? written = null;
        string finalRevision = "";
        var applied = new List<Dictionary<string, object?>>();
        var assigned = new List<Dictionary<string, object?>>();
        var warnings = new List<Dictionary<string, object?>>();

        try
        {
            MacroFileStore.Modify(anchor, file =>
            {
                MacroFile raw = EnsureMacros(ConfigBundle.ReadMacrosStrict(anchor));
                JsonNode view = View(raw);
                CheckExpected(expectedRevision, Revision(view));
                RejectReadOnlyWrites("macros", ops);

                PatchDocumentResult result = ApplyDocument(view, ops, _ => IdFactory.NewId());
                MacroFile next = Deserialize<MacroFile>(view);
                MacroConfig macros = next.Macros ??= new MacroConfig();

                List<ConfigIssue> issues = ConfigFieldRules.ValidateMacros(macros);
                if (issues.Count > 0)
                    throw InvalidConfig("键鼠回放配置校验失败：" + issues[0].Message, issues);

                var localWarnings = new List<Dictionary<string, object?>>();
                void Defaulted(string field, string? value)
                {
                    if (!string.IsNullOrWhiteSpace(value)) return;
                    localWarnings.Add(new Dictionary<string, object?>
                    {
                        ["code"] = "hotkey_defaulted",
                        ["path"] = "/macros/" + field,
                        ["message"] = "热键留空，按 MacroSettings.Load 回落到默认热键。",
                    });
                }
                Defaulted("recordHotkey", macros.RecordHotkey);
                Defaulted("playbackStopHotkey", macros.PlaybackStopHotkey);
                Defaulted("residentStopHotkey", macros.ResidentStopHotkey);
                ConfigFieldRules.NormalizeMacros(macros);

                var duplicates = new (string Field, string Chord)[]
                {
                    ("recordHotkey", macros.RecordHotkey),
                    ("playbackStopHotkey", macros.PlaybackStopHotkey),
                    ("residentStopHotkey", macros.ResidentStopHotkey),
                };
                foreach ((string field, string chord) in duplicates)
                {
                    var with = duplicates.Where(item => item.Field != field && item.Chord == chord)
                        .Select(item => item.Field).ToList();
                    if (with.Count == 0) continue;
                    localWarnings.Add(new Dictionary<string, object?>
                    {
                        ["code"] = "duplicate_hotkey",
                        ["path"] = "/macros/" + field,
                        ["with"] = with,
                        ["message"] = "宏热键互相重复（允许，但运行时按固定优先级生效）。",
                    });
                }

                HotkeyFile hotkeys = ConfigBundle.ReadHotkeysStrict(anchor);
                hotkeys.Normalize();
                List<ConfigIssue> conflicts = HotkeyRules.ValidateMacroHotkeys(macros, hotkeys);
                if (conflicts.Count > 0)
                    throw Rejected("reserved_hotkey", "宏热键与已启用快捷键冲突：" + conflicts[0].Message, conflicts);

                finalRevision = Revision(View(next));
                applied = result.Applied;
                assigned = result.Assigned;
                warnings = localWarnings;
                CopyMacros(next, file);
                written = next;
            });
        }
        catch (InvalidOperationException ex) when (IsConfigParseError(ex))
        {
            throw new AiToolException("config_invalid", "配置文件无法解析，本次写入已取消（原文件保留）：" + ex.Message);
        }

        _ = written ?? throw new AiToolException("internal_error", "键鼠回放配置写入回调未执行");
        ConfigStore.ReloadRuntime("macros.json");

        MacroFile disk = EnsureMacros(ConfigBundle.ReadMacrosStrict(anchor));
        string diskRevision = Revision(View(disk));
        if (!string.Equals(diskRevision, finalRevision, StringComparison.Ordinal))
            throw new AiToolException("internal_error", "写后回读校验不一致，请先 config_get 读回确认。");

        return Payload(domain, finalRevision, applied, assigned, null, warnings);
    }

    // ============ panel ============

    private static Dictionary<string, object?> PatchPanel(string domain, string anchor,
        IReadOnlyList<ConfigPatchOp> ops, string expectedRevision)
    {
        PanelFile? written = null;
        string finalRevision = "";
        var applied = new List<Dictionary<string, object?>>();
        var assigned = new List<Dictionary<string, object?>>();
        (List<string> Scenes, List<string> Groups)? cascaded = null;

        try
        {
            PanelStore.Modify(anchor, file =>
            {
                PanelFile raw = ConfigBundle.ReadPanelStrict(anchor);
                raw.SuperPanel ??= new SuperPanelConfig();
                JsonNode view = View(raw);
                CheckExpected(expectedRevision, Revision(view));
                RejectReadOnlyWrites("panel", ops);

                PanelConfig? beforePanel = raw.Panel;
                PatchDocumentResult result = ApplyDocument(view, ops, kind => kind switch
                {
                    "scene" => PanelLibrary.NewSceneId(),
                    "group" => PanelLibrary.NewGroupId(),
                    _ => IdFactory.NewId(),
                });
                PanelFile next = Deserialize<PanelFile>(view);
                next.SuperPanel ??= new SuperPanelConfig();
                PanelConfig? panel = next.Panel;

                // 新建场景没给 groups：补默认分组「开始」并把生成的 Id 报进 assigned。
                var newSceneIds = result.Assigned
                    .Where(row => (string?)row["kind"] == "scene")
                    .Select(row => (string)row["id"]!)
                    .ToHashSet(StringComparer.Ordinal);
                if (panel != null)
                {
                    void FillNewScenes(PanelAreaDto? area, string areaKey)
                    {
                        if (area?.Scenes == null) return;
                        foreach (PanelSceneDto scene in area.Scenes)
                        {
                            if (scene == null || !newSceneIds.Contains(scene.Id)) continue;
                            if (scene.Groups == null) scene.Groups = new List<PanelGroupDto>();
                            if (scene.Groups.Count > 0) continue;
                            PanelGroupDto group = PanelLibrary.NewGroup("开始");
                            scene.Groups.Add(group);
                            result.Assigned.Add(new Dictionary<string, object?>
                            {
                                ["kind"] = "group",
                                ["id"] = group.Id,
                                ["parentId"] = scene.Id,
                                ["path"] = $"/panel/{areaKey}/scenes/@{scene.Id}/groups/-",
                            });
                        }
                    }
                    FillNewScenes(panel.Global, "global");
                    FillNewScenes(panel.Context, "context");

                    // 上下文父场景被删：级联删其子场景，删除的连带项进 cascaded。
                    (List<string> Scenes, List<string> Groups) cascade = CascadeContextScenes(beforePanel, panel);
                    if (cascade.Scenes.Count > 0 || cascade.Groups.Count > 0)
                        cascaded = cascade;
                }

                List<ConfigIssue> notAllowed = new();
                List<ConfigIssue> issues = ValidatePanel(next, notAllowed);
                if (notAllowed.Count > 0)
                    throw Rejected("not_allowed", "面板结构不允许：" + notAllowed[0].Message, notAllowed);
                if (issues.Count > 0)
                    throw InvalidConfig("面板配置校验失败：" + issues[0].Message, issues);

                PanelLibrary.Normalize(panel!, fillMissingGroups: false);
                finalRevision = Revision(View(next));
                applied = result.Applied;
                assigned = result.Assigned;
                CopyPanel(next, file);
                written = next;
            });
        }
        catch (InvalidOperationException ex) when (IsConfigParseError(ex))
        {
            throw new AiToolException("config_invalid", "配置文件无法解析，本次写入已取消（原文件保留）：" + ex.Message);
        }

        _ = written ?? throw new AiToolException("internal_error", "面板配置写入回调未执行");
        PanelLibrary.Reload(anchor);
        ConfigStore.NotifyChanged();

        PanelFile disk = ConfigBundle.ReadPanelStrict(anchor);
        string diskRevision = Revision(View(disk));
        if (!string.Equals(diskRevision, finalRevision, StringComparison.Ordinal))
            throw new AiToolException("internal_error", "写后回读校验不一致，请先 config_get 读回确认。");

        return Payload(domain, finalRevision, applied, assigned, cascaded, null);
    }

    private static (List<string> Scenes, List<string> Groups) CascadeContextScenes(
        PanelConfig? before, PanelConfig after)
    {
        var scenes = new List<string>();
        var groups = new List<string>();
        if (before?.Context?.Scenes == null || after.Context?.Scenes == null) return (scenes, groups);

        var afterIds = after.Context.Scenes.Where(scene => scene != null)
            .Select(scene => scene.Id).ToHashSet(StringComparer.Ordinal);
        var removedIds = before.Context.Scenes.Where(scene => scene != null)
            .Select(scene => scene.Id)
            .Where(id => !string.IsNullOrEmpty(id) && !afterIds.Contains(id))
            .ToHashSet(StringComparer.Ordinal);
        var cascadedIds = new HashSet<string>(StringComparer.Ordinal);

        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (PanelSceneDto scene in after.Context.Scenes.ToList())
            {
                if (scene == null) continue;
                string parentId = scene.ParentId ?? "";
                if (parentId.Length == 0) continue;
                // 只级联指向“被删父场景”的子场景；指向未知 Id 的留给校验报 parent_invalid。
                if (!removedIds.Contains(parentId) && !cascadedIds.Contains(parentId)) continue;

                after.Context.Scenes.Remove(scene);
                removedIds.Add(scene.Id);
                if (cascadedIds.Add(scene.Id))
                {
                    scenes.Add(scene.Id);
                    if (scene.Groups != null)
                        foreach (PanelGroupDto group in scene.Groups)
                            if (group != null && !string.IsNullOrEmpty(group.Id)) groups.Add(group.Id);
                }
                changed = true;
                break;
            }
        }
        return (scenes, groups);
    }

    private static List<ConfigIssue> ValidatePanel(PanelFile file, List<ConfigIssue> notAllowed)
    {
        var issues = new List<ConfigIssue>();
        SuperPanelConfig super = file.SuperPanel ?? new SuperPanelConfig();
        if (super.LongPressThresholdMs < 100 || super.LongPressThresholdMs > 800)
            issues.Add(new ConfigIssue("/superPanel/longPressThresholdMs", "invalid_value",
                "longPressThresholdMs 必须在 100–800 之间。"));
        if (super.RightDragThresholdPx < 4 || super.RightDragThresholdPx > 24)
            issues.Add(new ConfigIssue("/superPanel/rightDragThresholdPx", "invalid_value",
                "rightDragThresholdPx 必须在 4–24 之间。"));

        if (file.Panel == null)
        {
            issues.Add(new ConfigIssue("/panel", "invalid_value", "panel 必须是对象。"));
            return issues;
        }
        PanelConfig panel = file.Panel;
        if (panel.Preferences == null)
            panel.Preferences = new PanelPreferencesDto();
        if (panel.Global == null || panel.Context == null)
        {
            issues.Add(new ConfigIssue("/panel", "invalid_value", "panel.global / panel.context 必须是对象。"));
            return issues;
        }

        void CheckMatch(PanelMatchDto? match, string basePath)
        {
            if (match == null) return;
            foreach ((string field, string? value) in new[]
                     {
                         ("path", match.Path), ("exe", match.Exe),
                         ("titleContains", match.TitleContains), ("className", match.ClassName),
                     })
            {
                if (value != null && value.Length > MaxMatchFieldLength)
                    issues.Add(new ConfigIssue(basePath + "/" + field, "match_invalid",
                        $"match.{field} 不能超过 {MaxMatchFieldLength} 字符。"));
            }
        }

        void CheckGroups(List<PanelGroupDto>? groups, string basePath, bool requireAtLeastOne)
        {
            if (groups == null || groups.Count == 0)
            {
                if (requireAtLeastOne)
                    notAllowed.Add(new ConfigIssue(basePath, "last_group", "每个场景与 context.common 至少保留一个分组。"));
                return;
            }
            for (int gi = 0; gi < groups.Count; gi++)
            {
                PanelGroupDto group = groups[gi];
                if (group == null)
                {
                    issues.Add(new ConfigIssue(basePath + "/" + gi, "invalid_value", "分组不能为 null。"));
                    continue;
                }
                string groupPath = basePath + "/@" + group.Id + "/actions";
                if (group.Actions == null) continue;
                for (int ai = 0; ai < group.Actions.Count; ai++)
                {
                    string actionId = (group.Actions[ai] ?? "").Trim();
                    if (actionId.Length == 0 || !BindingRef.Exists(actionId))
                        issues.Add(new ConfigIssue(groupPath + "/" + ai, "action_missing",
                            "磁贴引用的动作或功能不存在：" + (group.Actions[ai] ?? "")));
                }
            }
        }

        List<PanelSceneDto> globalScenes = panel.Global.Scenes ?? new List<PanelSceneDto>();
        for (int i = 0; i < globalScenes.Count; i++)
        {
            PanelSceneDto scene = globalScenes[i];
            if (scene == null)
            {
                issues.Add(new ConfigIssue("/panel/global/scenes/" + i, "invalid_value", "场景不能为 null。"));
                continue;
            }
            string scenePath = "/panel/global/scenes/@" + scene.Id;
            if (!string.IsNullOrEmpty(scene.ParentId))
                issues.Add(new ConfigIssue(scenePath + "/parentId", "parent_invalid",
                    "全局场景不能设置 parentId。"));
            CheckMatch(scene.Match, scenePath + "/match");
            CheckGroups(scene.Groups, scenePath + "/groups", requireAtLeastOne: true);
        }

        List<PanelSceneDto> contextScenes = panel.Context.Scenes ?? new List<PanelSceneDto>();
        var contextById = contextScenes.Where(scene => scene != null && !string.IsNullOrEmpty(scene.Id))
            .GroupBy(scene => scene.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        for (int i = 0; i < contextScenes.Count; i++)
        {
            PanelSceneDto scene = contextScenes[i];
            if (scene == null)
            {
                issues.Add(new ConfigIssue("/panel/context/scenes/" + i, "invalid_value", "场景不能为 null。"));
                continue;
            }
            string scenePath = "/panel/context/scenes/@" + scene.Id;
            if (!string.IsNullOrEmpty(scene.ParentId))
            {
                if (string.Equals(scene.ParentId, scene.Id, StringComparison.Ordinal))
                    issues.Add(new ConfigIssue(scenePath + "/parentId", "parent_invalid", "场景不能以自己为父场景。"));
                else if (!contextById.TryGetValue(scene.ParentId, out PanelSceneDto? parent))
                    issues.Add(new ConfigIssue(scenePath + "/parentId", "parent_invalid",
                        "parentId 指向的上下文场景不存在：" + scene.ParentId));
                else if (!string.IsNullOrEmpty(parent.ParentId))
                    issues.Add(new ConfigIssue(scenePath + "/parentId", "parent_invalid",
                        "parentId 只能指向上下文根场景（父场景本身不能再有 parentId）。"));
            }
            CheckMatch(scene.Match, scenePath + "/match");
            CheckGroups(scene.Groups, scenePath + "/groups", requireAtLeastOne: true);
        }
        CheckGroups(panel.Context.Common, "/panel/context/common", requireAtLeastOne: true);
        return issues;
    }

    // ============ ai ============

    private static Dictionary<string, object?> PatchAi(string domain,
        IReadOnlyList<ConfigPatchOp> ops, string expectedRevision)
    {
        string finalRevision = "";
        var applied = new List<Dictionary<string, object?>>();
        var assigned = new List<Dictionary<string, object?>>();
        var warnings = new List<Dictionary<string, object?>>();

        AiPatchResult? outcome = null;
        try
        {
            outcome = AiSettings.Modify<AiPatchResult>(settings =>
            {
                JsonNode view = AiView(settings);
                CheckExpected(expectedRevision, Revision(view));

                // token 是只读密钥：先拦掩码回写（secret_masked），再拦其余只读写入。
                foreach (ConfigPatchOp op in ops)
                {
                    if (op.Op is not ("add" or "replace") || !op.HasValue || op.Value == null) continue;
                    string last = op.Path[(op.Path.LastIndexOf('/') + 1)..];
                    if (!string.Equals(last, "token", StringComparison.OrdinalIgnoreCase)
                        && !(op.Path.TrimEnd('/').EndsWith("/token", StringComparison.OrdinalIgnoreCase))) continue;
                    RejectMaskedSecretWrite(op.Path, op.Value, new[] { settings.Token });
                }
                RejectReadOnlyWrites("ai", ops);

                PatchDocumentResult patched = ApplyDocument(view, ops, _ => IdFactory.NewId());
                AiPatchDto dto = Deserialize<AiPatchDto>(view);
                if (dto.Port < 1024 || dto.Port > 65535)
                {
                    throw InvalidConfig("AI 配置校验失败：port 必须在 1024–65535 之间。",
                        new[] { new ConfigIssue("/port", "invalid_value", "port 必须在 1024–65535 之间。") });
                }

                var localWarnings = new List<Dictionary<string, object?>>();
                bool willDisable = settings.Enabled && !dto.Enabled;
                settings.Enabled = dto.Enabled;
                settings.Port = dto.Port;
                settings.LastError = null;
                if (string.IsNullOrEmpty(settings.Token)) settings.Token = AiSettings.NewToken();
                if (willDisable)
                {
                    localWarnings.Add(new Dictionary<string, object?>
                    {
                        ["code"] = "service_disabled",
                        ["path"] = "/enabled",
                        ["message"] = "MCP 服务已禁用：本次回执先返回，随后服务将停止，连接会断开；重新启用需用户在设置页操作。",
                    });
                }

                string revision = Revision(AiView(settings));
                return (settings, new AiPatchResult
                {
                    Revision = revision,
                    Applied = patched.Applied,
                    Assigned = patched.Assigned,
                    Warnings = localWarnings,
                });
            });
        }
        catch (InvalidOperationException ex) when (IsConfigParseError(ex))
        {
            throw new AiToolException("config_invalid", "配置文件无法解析，本次写入已取消（原文件保留）：" + ex.Message);
        }

        finalRevision = outcome.Revision;
        applied = outcome.Applied;
        assigned = outcome.Assigned;
        warnings = outcome.Warnings;

        AiSettings disk = AiSettings.LoadStrict();
        string diskRevision = Revision(AiView(disk));
        if (!string.Equals(diskRevision, finalRevision, StringComparison.Ordinal))
            throw new AiToolException("internal_error", "写后回读校验不一致，请先 config_get 读回确认。");

        // 保存已完成，后台重启服务（enabled=false 时回执先返回，随后服务停止属预期）。
        McpHost.RequestRestart();
        return Payload(domain, finalRevision, applied, assigned, null, warnings);
    }

    private sealed class AiPatchResult
    {
        public string Revision { get; init; } = "";
        public List<Dictionary<string, object?>> Applied { get; init; } = new();
        public List<Dictionary<string, object?>> Assigned { get; init; } = new();
        public List<Dictionary<string, object?>> Warnings { get; init; } = new();
    }

    private sealed class AiPatchDto
    {
        public bool Enabled { get; set; }
        public int Port { get; set; }
        public bool AllowRealRun { get; set; }
        public string? Token { get; set; }
    }

    // ============ 回执 / 拷贝 ============

    private static Dictionary<string, object?> Payload(string domain, string revision,
        List<Dictionary<string, object?>> applied, List<Dictionary<string, object?>> assigned,
        (List<string> Scenes, List<string> Groups)? cascaded,
        List<Dictionary<string, object?>>? warnings)
    {
        var payload = new Dictionary<string, object?>
        {
            ["domain"] = domain,
            ["revision"] = revision,
            ["applied"] = applied,
        };
        if (assigned.Count > 0) payload["assigned"] = assigned;
        if (cascaded is { } cascade)
        {
            payload["cascaded"] = new Dictionary<string, object?>
            {
                ["scenes"] = cascade.Scenes,
                ["groups"] = cascade.Groups,
            };
        }
        if (warnings is { Count: > 0 }) payload["warnings"] = warnings;
        return payload;
    }

    private static void CopySettings(SettingsFile src, SettingsFile dst)
    {
        dst.SchemaVersion = src.SchemaVersion;
        dst.CapsLockModifier = src.CapsLockModifier;
        dst.EdgeWheelVolume = src.EdgeWheelVolume;
        dst.EdgeWheelVolumeEdge = src.EdgeWheelVolumeEdge;
        dst.TerminalPaths = src.TerminalPaths;
        dst.RunNotice = src.RunNotice;
        dst.ShowRunIndicator = src.ShowRunIndicator;
        dst.Browser = src.Browser;
        dst.ActionRun = src.ActionRun;
        dst.ToastPosition = src.ToastPosition;
        dst.TrayDoubleClick = src.TrayDoubleClick;
        dst.PythonInterpreter = src.PythonInterpreter;
        dst.Logging = src.Logging;
        dst.Record = src.Record;
        dst.Share = src.Share;
        dst.Translation = src.Translation;
        dst.TextRecognition = src.TextRecognition;
        dst.CaptureHistory = src.CaptureHistory;
        dst.PinnedHistory = src.PinnedHistory;
        dst.FloatingToolbar = src.FloatingToolbar;
        dst.PinText = src.PinText;
        dst.PinToScreen = src.PinToScreen;
        dst.Collage = src.Collage;
        dst.QuickSearch = src.QuickSearch;
        dst.Screenshot = src.Screenshot;
        dst.CaptureShortcuts = src.CaptureShortcuts;
        dst.Drawing = src.Drawing;
        dst.Export = src.Export;
    }

    private static void CopyUi(UiStateFile src, UiStateFile dst)
    {
        dst.SchemaVersion = src.SchemaVersion;
        dst.LastNavPage = src.LastNavPage;
        dst.NavExpandedGroups = src.NavExpandedGroups;
        dst.ToolboxCollapsedGroups = src.ToolboxCollapsedGroups;
        dst.ToolboxExpandedUnits = src.ToolboxExpandedUnits;
        dst.RecentActionIds = src.RecentActionIds;
        dst.FavoriteUnits = src.FavoriteUnits;
        dst.RecentUnits = src.RecentUnits;
        dst.EditorDrawerWidth = src.EditorDrawerWidth;
        dst.EditorLeftCollapsed = src.EditorLeftCollapsed;
        dst.EditorRightCollapsed = src.EditorRightCollapsed;
        dst.EditorRunPanelRatio = src.EditorRunPanelRatio;
        dst.EditorAutoSaveOnLeave = src.EditorAutoSaveOnLeave;
        dst.RecentApps = src.RecentApps;
        dst.ScriptEditorFontSize = src.ScriptEditorFontSize;
        dst.PinPageSize = src.PinPageSize;
        dst.CaptureHistoryPageSize = src.CaptureHistoryPageSize;
        dst.QuickNoteTopmost = src.QuickNoteTopmost;
        dst.QuickNoteCategory = src.QuickNoteCategory;
        dst.TextWindowTopmost = src.TextWindowTopmost;
        dst.TextWindowFontSize = src.TextWindowFontSize;
        dst.CaptureToolGroups = src.CaptureToolGroups;
        dst.CaptureToolHidden = src.CaptureToolHidden;
        dst.CaptureActionGroups = src.CaptureActionGroups;
        dst.CaptureActionHidden = src.CaptureActionHidden;
        dst.CaptureLastTool = src.CaptureLastTool;
        dst.CaptureStyles = src.CaptureStyles;
        dst.CaptureSelection = src.CaptureSelection;
        dst.TrayMenu = src.TrayMenu;
    }

    private static void CopyFloating(FloatingFile src, FloatingFile dst)
    {
        dst.SchemaVersion = src.SchemaVersion;
        dst.Floating = src.Floating;
    }

    private static void CopyMacros(MacroFile src, MacroFile dst)
    {
        dst.SchemaVersion = src.SchemaVersion;
        dst.Macros = src.Macros;
    }

    private static void CopyPanel(PanelFile src, PanelFile dst)
    {
        dst.SchemaVersion = src.SchemaVersion;
        dst.SuperPanel = src.SuperPanel;
        dst.Panel = src.Panel;
    }
}
