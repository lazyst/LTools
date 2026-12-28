using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LTools.Config;
using LTools.Core.Actions;
using LTools.Core.Ai;
using LTools.Core.Api;
using LTools.Core.Storage;
using LTools.Features;
using LTools.Features.CapturePro;
using LTools.Features.Guide;
using LTools.Features.Units.Data;

namespace LTools.Core.SelfTest;

internal static partial class BackupSuite
{
    private static readonly string[] AllItemIds = BackupCatalog.Items.Select(i => i.Id).ToArray();

    // ============ Catalog 不变量 ============

    private static void CatalogInvariants()
    {
        string[] expectedOrder =
        {
            "core", "settings", "guides", "state", "notes", "ai", "api", "captures", "pins",
        };
        Check.True(expectedOrder.SequenceEqual(AllItemIds), "9 项顺序固定：" + string.Join(",", AllItemIds));
        Check.Equal(9, BackupCatalog.Items.Select(i => i.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
            "备份项 id 唯一且共 9 项");
        Check.True(BackupCatalog.Items.All(i => i.Label.Length > 0 && i.Detail.Length > 0 && i.Version == 1),
            "每项有标签 / 说明且 version=1");
        Check.True(BackupCatalog.Groups.Select(g => g.Key).SequenceEqual(new[] { "config", "content", "history" }),
            "分三组且顺序固定");
        Check.Equal("配置与动作", BackupCatalog.Groups[0].Title, "第一组标题");
        Check.Equal("内容与状态", BackupCatalog.Groups[1].Title, "第二组标题");
        Check.Contains(BackupCatalog.Groups[2].Title, "历史记录", "第三组标题说明历史记录");

        string[] expectedDefault = { "core", "settings", "state", "notes", "ai", "api" };
        Check.True(expectedDefault.SequenceEqual(BackupSelection.Default.Ids),
            "默认勾选 6 项：core/settings/state/notes/ai/api（guides 也默认不勾）");
        Check.Equal(6, BackupSelection.Default.Count, "默认勾选数量 6");
        Check.True(BackupCatalog.Items.Where(i => i.DefaultChecked).Select(i => i.Id).SequenceEqual(expectedDefault),
            "catalog DefaultChecked 与默认选择一致");
        Check.False(BackupCatalog.Find("guides")!.DefaultChecked, "guides 默认不勾");
        Check.False(BackupCatalog.Find("captures")!.DefaultChecked, "captures 默认不勾");
        Check.False(BackupCatalog.Find("pins")!.DefaultChecked, "pins 默认不勾");
        Check.True(AllItemIds.SequenceEqual(BackupSelection.All.Ids), "全选是全部 9 项");
        Check.True(BackupSelection.Empty.IsEmpty, "空选择是空集");

        Check.Throws<ArgumentException>(() => BackupSelection.Of("no-such-item"), "未知 id 的 Of 拒绝");
        Check.True(BackupSelection.TryParseCsv("core, settings，guides", out BackupSelection csv, out string? csvError)
                   && csvError == null && csv.Ids.SequenceEqual(new[] { "core", "settings", "guides" }),
            "ParseCsv 支持英文 / 中文逗号并按 catalog 排序");
        Check.False(BackupSelection.TryParseCsv("core, bogus", out _, out string? badCsvError)
                    && badCsvError == null, "ParseCsv 遇到未知 id 失败");
        Check.Contains(badCsvError ?? "", "未知的备份项", "ParseCsv 错误提示含未知项");

        string[] coreCfg = BackupCatalog.Find("core")!.ConfigFiles;
        string[] settingsCfg = BackupCatalog.Find("settings")!.ConfigFiles;
        Check.True(new[] { "ui.json", "hotkeys.json", "panel.json", "triggers.json", "actiongroups.json" }
            .SequenceEqual(coreCfg), "core 覆盖 5 个配置域文件");
        Check.True(new[] { "settings.json", "floating.json", "macros.json" }
            .SequenceEqual(settingsCfg), "settings 覆盖 3 个配置域文件");
        string[] unionCfg = BackupCatalog.Items.SelectMany(i => i.ConfigFiles).ToArray();
        Check.Equal(8, unionCfg.Length, "configs 八域合计 8 个文件");
        Check.True(unionCfg.Distinct(StringComparer.OrdinalIgnoreCase).Count() == unionCfg.Length,
            "配置域文件在各备份项间无重复");
        Check.True(ConfigBundle.DomainFiles.All(unionCfg.Contains) &&
                   unionCfg.All(ConfigBundle.DomainFiles.Contains),
            "configs 八域恰好被 core(5) + settings(3) 覆盖");

        string[] allDirs = BackupCatalog.Items.SelectMany(i => i.Dirs).ToArray();
        string[] expectedDirs =
        {
            "actions", "subactions", "icons", "resources", "staging",
            "guides", "state", "速记", "captures", "pins",
        };
        Check.True(allDirs.Length == allDirs.Distinct(StringComparer.OrdinalIgnoreCase).Count(),
            "目录映射两两不相交");
        Check.True(expectedDirs.SequenceEqual(allDirs), "目录映射覆盖全部 10 个目录：" + string.Join(",", allDirs));
        Check.True(allDirs.All(d => d is not ("configs" or "logs" or "cache" or "trash" or "backups" or "share")),
            "不映射不进备份的目录");
        string[] prefs = BackupCatalog.Items.Where(i => i.PreferencePath != null)
            .Select(i => i.PreferencePath!).ToArray();
        Check.True(prefs.SequenceEqual(new[] { "ai/mcp.json", "api/api.json" }), "偏好文件仅 ai/mcp.json 与 api/api.json");
        Check.True(BackupCatalog.Items.All(i => i.ConfigFiles.Length + i.Dirs.Length + (i.PreferencePath == null ? 0 : 1) > 0),
            "每个备份项都有实际映射内容");
    }

    // ============ 9 项逐项单独导出 → 空根单独导入 ============

    private static void SingleItemRoundTrips()
    {
        string root = TempRoot("single-roundtrip");
        string src = Path.Combine(root, "src");
        try
        {
            SourceFixture source;
            var archives = new Dictionary<string, string>(StringComparer.Ordinal);
            using (AppPaths.UseDataRootForTests(src))
            {
                source = BuildSource(src);
                foreach (BackupItemDef def in BackupCatalog.Items)
                {
                    string archive = Path.Combine(root, $"single-{def.Id}.ltbak");
                    IReadOnlyList<string> warnings = BackupService.Export(archive, BackupSelection.Of(def.Id));
                    Check.Equal(0, warnings.Count, $"{def.Id} 单独导出无警告");
                    archives[def.Id] = archive;
                    AssertArchiveItems(archive, new[] { def.Id });
                    AssertArchiveContainsOnlyItem(def.Id, archive);
                    using ZipArchive zip = ZipFile.OpenRead(archive);
                    Check.True(zip.Entries.All(e => !e.FullName.Contains("worker.token", StringComparison.OrdinalIgnoreCase)),
                        $"{def.Id} 单独导出不含 worker.token");
                    Check.True(zip.Entries.All(e => !e.FullName.Contains(".bak-", StringComparison.OrdinalIgnoreCase)
                                                   && !e.FullName.Contains(".tmp", StringComparison.OrdinalIgnoreCase)),
                        $"{def.Id} 单独导出跳过 .bak / .tmp");
                }
            }

            foreach (BackupItemDef def in BackupCatalog.Items)
            {
                string dst = Path.Combine(root, "dst-" + def.Id);
                Directory.CreateDirectory(dst);
                using (AppPaths.UseDataRootForTests(dst))
                {
                    BackupService.ImportPreview preview = BackupService.Inspect(archives[def.Id]);
                    try
                    {
                        Check.Equal(1, preview.Items.Count, $"{def.Id} 预检只有 1 项");
                        Check.Equal(def.Id, preview.Items[0].Id, $"{def.Id} 预检项 id 正确");
                        Check.Equal(1, preview.Items[0].Version, $"{def.Id} 预检项 version=1");
                        Check.Equal(0, preview.Warnings.Count, $"{def.Id} 预检无警告");
                        BackupService.ImportResult result = BackupService.Import(preview);
                        Check.Equal(1, result.Items.Count, $"{def.Id} 导入结果只有 1 项");
                        Check.Equal(def.Id, result.Items[0], $"{def.Id} 导入结果项 id 正确");
                        AssertImportedItem(def.Id, dst, source);
                    }
                    finally
                    {
                        BackupService.Cleanup(preview);
                    }
                }
            }
        }
        finally
        {
            Cleanup(root);
        }
    }

    private static void AssertImportedItem(string itemId, string dst, SourceFixture source)
    {
        string anchor = Path.Combine(dst, "LTools.json");
        switch (itemId)
        {
            case "core":
                Check.True(File.Exists(Path.Combine(dst, "configs", "ui.json")), "core 导入带来 configs/ui.json");
                Check.False(File.Exists(Path.Combine(dst, "configs", "settings.json")),
                    "core 单独导入不产生 settings 域文件");
                AppConfig coreCfg = AppConfig.Load(anchor);
                Check.False(coreCfg.LoadFailed, "core 导入后 AppConfig 无 LoadFailed");
                Check.Equal(5, coreCfg.Actions.Count, "core 恢复 5 个动作");
                Check.Equal(4, coreCfg.Panel?.Global.Scenes.Count ?? -1, "core 恢复 4 个全局场景");
                Check.Equal(1, coreCfg.ActionGroups.Groups.Count, "core 恢复 1 个动作组");
                Check.Equal("导入分类", coreCfg.QuickNoteCategory, "core 恢复 ui 偏好");
                Check.Equal(77, ConfigBundle.ReadHotkeysStrict(anchor).SeedVersion, "core 恢复 hotkeys");
                HotkeyGroup hkGroup = ConfigBundle.ReadHotkeysStrict(anchor).Groups.First(g => g.Name == "导入预设组");
                Check.True(hkGroup.Bindings.Any(b => b.ActionId == source.ActionIds[0]),
                    "core 恢复热键绑定引用的动作 Id");
                Check.True(ConfigBundle.ReadTriggersStrict(anchor).Rules.Any(r => r.ActionRef == source.ActionIds[0]),
                    "core 恢复自动触发规则");
                Check.True(coreCfg.TrayMenu?.Items.Any(i => i.Kind == TrayMenuKinds.Action && i.Ref == source.ActionIds[0]) == true,
                    "core 恢复托盘菜单动作引用");
                Check.False(ActionRemoval.RepairReferences(anchor), "core 导入后无悬空引用可修（启动修复不改写）");
                Check.True(File.Exists(Path.Combine(dst, "actions", source.ActionIds[0], "action.json")),
                    "core 恢复动作目录");
                Check.True(File.Exists(Path.Combine(dst, "actions", source.ActionIds[0], "files", "tpl.png")),
                    "core 恢复动作 files/");
                Check.True(File.Exists(Path.Combine(dst, "actions", source.ActionIds[0], "history",
                        "20260101-000000-000-abcdef12.json")), "core 恢复动作 history/");
                Check.True(File.Exists(Path.Combine(dst, "resources", "run.ps1")), "core 恢复 resources/");
                Check.True(File.Exists(Path.Combine(dst, "staging", "draft1", "program.json")), "core 恢复 staging/ 草稿");
                Check.True(File.Exists(Path.Combine(dst, "icons", "rocket-0123456789abcdef.png")), "core 恢复 icons/");
                SubActionStore.Invalidate();
                SubActionDef? sub = SubActionStore.Load("sub1");
                Check.True(sub != null && sub.Icon == "custom:0123456789abcdef", "core 恢复全局子动作及图标引用");
                Check.True(File.Exists(Path.Combine(dst, "subactions", "sub1", "files", "x.txt")),
                    "core 恢复子动作 files/");
                break;

            case "settings":
                Check.True(File.Exists(Path.Combine(dst, "configs", "settings.json")), "settings 导入 settings.json");
                Check.True(File.Exists(Path.Combine(dst, "configs", "floating.json")), "settings 导入 floating.json");
                Check.True(File.Exists(Path.Combine(dst, "configs", "macros.json")), "settings 导入 macros.json");
                Check.False(File.Exists(Path.Combine(dst, "configs", "ui.json")), "settings 单独导入不产生 ui.json");
                Check.False(File.Exists(Path.Combine(dst, "configs", "panel.json")), "settings 单独导入不产生 panel.json");
                AppConfig setCfg = AppConfig.Load(anchor);
                Check.False(setCfg.LoadFailed, "settings 导入后 AppConfig 无 LoadFailed（其它域回落 seed）");
                Check.False(setCfg.ShowRunIndicator, "settings 恢复 ShowRunIndicator");
                Check.Equal(9, setCfg.Screenshot.DelaySeconds, "settings 恢复 Screenshot.DelaySeconds");
                Check.Equal(12, ConfigBundle.ReadFloatingStrict(anchor).Floating?.Preferences.MaxItems ?? -1,
                    "settings 恢复 floating 偏好");
                Check.Equal(2.5, MacroFileStore.Read(anchor).Macros.DefaultSpeed, "settings 恢复 macros 偏好");
                break;

            case "guides":
                List<GuideDto> guides = GuideStore.List();
                Check.Equal(1, guides.Count, "guides 导入恢复 1 份指南");
                Check.Equal("guide1", guides[0].Id, "guides 恢复指南 Id");
                Check.True(guides[0].Steps.Count == 1 &&
                           File.Exists(GuideStore.ImagePath("guide1", guides[0].Steps[0].Image)),
                    "guides 步骤图片文件可定位且存在");
                break;

            case "state":
                ActionStateStore.Invalidate();
                Check.True(ActionStateStore.TryGet("k", out Value stateValue) && stateValue.AsText() == "v",
                    "state 恢复跨动作状态");
                ActionParamMemory.Invalidate();
                Check.Equal("v", ActionParamMemory.For("act-cache")["x"].AsText(), "state 恢复参数记忆");
                Check.False(File.Exists(Path.Combine(dst, "state", "worker.token")),
                    "state 导入空根不产生 worker.token");
                break;

            case "notes":
                Check.True(File.Exists(Path.Combine(dst, "速记", "分类甲", "笔记.md")), "notes 恢复速记正文");
                Check.True(File.Exists(Path.Combine(dst, "速记", "分类甲", "笔记.files", "图.png")), "notes 恢复速记附件");
                break;

            case "ai":
            {
                AiSettings ai = AiSettings.LoadStrict();
                Check.True(ai.Enabled && ai.AllowRealRun && ai.Port == 18999, "ai 单独导入恢复偏好");
                string sourceToken = "lt_" + new string('a', 64);
                Check.True(ai.Token.StartsWith("lt_", StringComparison.Ordinal) && ai.Token != sourceToken,
                    "ai 导入空根生成新令牌，不用备份来源令牌");
                Check.False(File.Exists(Path.Combine(dst, "ai", "knowledge", "rules.md")), "ai 不导入知识包");
                Check.False(File.Exists(Path.Combine(dst, "ai", "audit.log")), "ai 不导入审计");
                break;
            }

            case "api":
            {
                ApiSettings api = ApiSettings.LoadStrict();
                Check.True(api.Enabled && api.AllowExec && api.Port == 18998, "api 单独导入恢复偏好");
                string sourceToken = "la_" + new string('b', 64);
                Check.True(api.Token.StartsWith("la_", StringComparison.Ordinal) && api.Token != sourceToken,
                    "api 导入空根生成新令牌，不用备份来源令牌");
                Check.False(File.Exists(Path.Combine(dst, "api", "audit.jsonl")), "api 不导入审计");
                Check.True(File.Exists(Path.Combine(dst, "api", "api.json")), "api 配置文件存在");
                break;
            }

            case "captures":
            {
                List<CaptureEntry> captures = CaptureCatalog.Load();
                Check.Equal(2, captures.Count, "captures 恢复 2 条采集记录");
                Check.True(captures.Any(c => c.Id == "cap1") && captures.Any(c => c.Id == "cap2"),
                    "captures 恢复 cap1 / cap2");
                Check.True(File.Exists(Path.Combine(dst, "captures", "assets", "cap1.png")), "captures 恢复 assets/");
                Check.True(File.Exists(Path.Combine(dst, "captures", "records", "cap2.mp4")), "captures 恢复 records/");
                Check.True(File.Exists(Path.Combine(dst, "captures", "displays", "cap1.png")), "captures 恢复 displays/");
                Check.True(File.Exists(Path.Combine(dst, "captures", "cursor", "cap1.png")), "captures 恢复 cursor/");
                Check.False(Directory.Exists(Path.Combine(dst, "pins")), "captures 单独导入不改 pins");
                break;
            }

            case "pins":
            {
                List<PinRecord> pins = PinStore.Load();
                Check.Equal(1, pins.Count, "pins 恢复 1 条贴图记录");
                Check.Equal("pin1", pins[0].Id, "pins 恢复 pin1");
                Check.True(File.Exists(Path.Combine(dst, "pins", "assets", "pin1.png")), "pins 恢复 assets/");
                Check.True(File.Exists(Path.Combine(dst, "pins", "thumbnails", "pin1.png")), "pins 恢复 thumbnails/");
                PinStore.InvalidateOrder();
                Check.Equal(1, PinStore.Load().Count, "pins InvalidateOrder 后重读正常");
                Check.False(Directory.Exists(Path.Combine(dst, "captures")), "pins 单独导入不改 captures");
                break;
            }
        }
    }

    // ============ 已有其它项时，单项导入只替换自己 ============

    private static void SingleItemPreservesOthers()
    {
        string root = TempRoot("single-preserve");
        string src = Path.Combine(root, "src");
        try
        {
            SourceFixture source;
            var archives = new Dictionary<string, string>(StringComparer.Ordinal);
            using (AppPaths.UseDataRootForTests(src))
            {
                source = BuildSource(src);
                foreach (BackupItemDef def in BackupCatalog.Items)
                {
                    string archive = Path.Combine(root, $"single-{def.Id}.ltbak");
                    BackupService.Export(archive, BackupSelection.Of(def.Id));
                    archives[def.Id] = archive;
                }
            }

            foreach (BackupItemDef def in BackupCatalog.Items)
            {
                string dst = Path.Combine(root, "dst-" + def.Id);
                Directory.CreateDirectory(dst);
                using (AppPaths.UseDataRootForTests(dst))
                {
                    BuildOldTarget(dst, blockPins: false);
                    Dictionary<string, byte[]> before = SnapshotFiles(dst);
                    BackupService.ImportPreview preview = BackupService.Inspect(archives[def.Id]);
                    try
                    {
                        BackupService.ImportResult result = BackupService.Import(preview);
                        Check.True(result.Items.Count == 1 && result.Items[0] == def.Id,
                            $"{def.Id} 单项导入结果只含该项");

                        int preserved = 0;
                        foreach (var pair in before)
                        {
                            string? owner = OwnerItemOfRelativePath(pair.Key);
                            if (string.Equals(owner, def.Id, StringComparison.OrdinalIgnoreCase)) continue;
                            string path = Path.Combine(dst, pair.Key.Replace('/', Path.DirectorySeparatorChar));
                            Check.True(File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(pair.Value),
                                $"{def.Id} 单独导入不改动其它项/本机文件：{pair.Key}");
                            preserved++;
                        }
                        Check.True(preserved > 0, $"{def.Id} 单独导入前存在需保留的其它项文件");

                        AssertSelectedItemReplaced(def.Id, dst, source);
                    }
                    finally
                    {
                        BackupService.Cleanup(preview);
                    }
                }
            }
        }
        finally
        {
            Cleanup(root);
        }
    }

    private static void AssertSelectedItemReplaced(string itemId, string dst, SourceFixture source)
    {
        string anchor = Path.Combine(dst, "LTools.json");
        switch (itemId)
        {
            case "core":
                Check.False(Directory.Exists(Path.Combine(dst, "actions", "old-action")), "core 导入替换旧 actions");
                Check.False(File.Exists(Path.Combine(dst, "resources", "OLD.txt")), "core 导入替换旧 resources");
                Check.False(File.Exists(Path.Combine(dst, "staging", "OLD.txt")), "core 导入替换旧 staging");
                Check.False(File.Exists(Path.Combine(dst, "subactions", "OLD.txt")), "core 导入替换旧 subactions");
                Check.False(File.Exists(Path.Combine(dst, "icons", "OLD.txt")), "core 导入替换旧 icons");
                Check.True(File.Exists(Path.Combine(dst, "actions", source.ActionIds[0], "action.json")),
                    "core 导入带来源动作");
                Check.Equal("导入分类", ConfigBundle.ReadUiStrict(anchor).QuickNoteCategory, "core 导入替换 ui.json");
                Check.Equal(77, ConfigBundle.ReadHotkeysStrict(anchor).SeedVersion, "core 导入替换 hotkeys.json");
                Check.Equal("场景甲", ConfigBundle.ReadPanelStrict(anchor).Panel?.Global.Scenes[0].Name,
                    "core 导入替换 panel.json");
                break;
            case "settings":
                Check.False(ConfigBundle.ReadUiStrict(anchor).QuickNoteCategory == "导入分类",
                    "settings 导入不动本机 ui.json");
                Check.Equal(1, ConfigBundle.ReadHotkeysStrict(anchor).SeedVersion, "settings 导入不动本机 hotkeys.json");
                Check.Equal("旧场景", ConfigBundle.ReadPanelStrict(anchor).Panel?.Global.Scenes[0].Name,
                    "settings 导入不动本机 panel.json");
                Check.False(ConfigBundle.ReadSettingsStrict(anchor).ShowRunIndicator, "settings 导入替换 settings.json");
                Check.Equal(9, ConfigBundle.ReadSettingsStrict(anchor).Screenshot.DelaySeconds,
                    "settings 导入替换截图延时");
                Check.Equal(12, ConfigBundle.ReadFloatingStrict(anchor).Floating?.Preferences.MaxItems ?? -1,
                    "settings 导入替换 floating.json");
                Check.Equal(2.5, MacroFileStore.Read(anchor).Macros.DefaultSpeed, "settings 导入替换 macros.json");
                break;
            case "guides":
                Check.True(File.Exists(Path.Combine(dst, "guides", "guide1", "guide.json")), "guides 导入带来 source 指南");
                Check.False(Directory.Exists(Path.Combine(dst, "guides", "old-guide")), "guides 导入移除旧指南");
                break;
            case "state":
                Check.True(File.Exists(Path.Combine(dst, "state", "values.json")), "state 导入带来 values.json");
                Check.False(File.Exists(Path.Combine(dst, "state", "old.txt")), "state 导入移除旧 state 文件");
                Check.Equal(new string('b', 32), File.ReadAllText(Path.Combine(dst, "state", "worker.token")).Trim(),
                    "state 导入保留本机 worker.token");
                break;
            case "notes":
                Check.True(File.Exists(Path.Combine(dst, "速记", "分类甲", "笔记.md")), "notes 导入带来新笔记");
                Check.False(File.Exists(Path.Combine(dst, "速记", "OLD.md")), "notes 导入移除旧笔记");
                break;
            case "ai":
            {
                AiSettings ai = AiSettings.LoadStrict();
                Check.True(ai.Enabled && ai.AllowRealRun && ai.Port == 18999, "ai 导入替换偏好");
                string oldToken = "lt_" + new string('c', 64);
                Check.Equal(oldToken, ai.Token, "ai 导入保留本机令牌");
                Check.True(File.Exists(Path.Combine(dst, "ai", "knowledge", "local.md")), "ai 导入保留本机知识包");
                Check.True(File.Exists(Path.Combine(dst, "ai", "audit.log")), "ai 导入保留本机审计");
                break;
            }
            case "api":
            {
                ApiSettings api = ApiSettings.LoadStrict();
                Check.True(api.Enabled && api.AllowExec && api.Port == 18998, "api 导入替换偏好");
                string oldToken = "la_" + new string('d', 64);
                Check.Equal(oldToken, api.Token, "api 导入保留本机令牌");
                Check.True(File.Exists(Path.Combine(dst, "api", "audit.jsonl")), "api 导入保留本机审计");
                break;
            }
            case "captures":
                Check.True(File.Exists(Path.Combine(dst, "captures", "assets", "cap1.png")), "captures 导入带来资产");
                Check.False(Directory.Exists(Path.Combine(dst, "captures", "old")), "captures 导入移除旧记录");
                break;
            case "pins":
                Check.True(File.Exists(Path.Combine(dst, "pins", "pins.json")), "pins 导入带来 pins.json");
                Check.False(File.Exists(Path.Combine(dst, "pins", "OLD.txt")), "pins 导入移除旧目录内容");
                break;
        }
    }

    private static string? OwnerItemOfRelativePath(string relative)
    {
        string rel = relative.Replace('\\', '/');
        if (rel.StartsWith("configs/", StringComparison.OrdinalIgnoreCase))
        {
            string file = rel["configs/".Length..];
            if (file.Contains('/')) return null;
            foreach (BackupItemDef def in BackupCatalog.Items)
                if (def.ConfigFiles.Any(f => string.Equals(f, file, StringComparison.OrdinalIgnoreCase)))
                    return def.Id;
            return null;
        }
        if (string.Equals(rel, "state/worker.token", StringComparison.OrdinalIgnoreCase)) return null;
        if (rel.StartsWith("ai/", StringComparison.OrdinalIgnoreCase))
            return string.Equals(rel, "ai/mcp.json", StringComparison.OrdinalIgnoreCase) ? "ai" : null;
        if (rel.StartsWith("api/", StringComparison.OrdinalIgnoreCase))
            return string.Equals(rel, "api/api.json", StringComparison.OrdinalIgnoreCase) ? "api" : null;
        foreach (BackupItemDef def in BackupCatalog.Items)
        {
            foreach (string dir in def.Dirs)
                if (rel.StartsWith(dir + "/", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(rel, dir, StringComparison.OrdinalIgnoreCase))
                    return def.Id;
        }
        return null;
    }

    // ============ 组合抽样 ============

    private static void SelectedCombinations()
    {
        string root = TempRoot("combos");
        string src = Path.Combine(root, "src");
        try
        {
            SourceFixture source;
            using (AppPaths.UseDataRootForTests(src))
            {
                source = BuildSource(src);

                // 默认 6 项：不含 guides / captures / pins；导入既有数据根时它们保持原样。
                string defaultArchive = Path.Combine(root, "default.ltbak");
                BackupService.Export(defaultArchive, BackupSelection.Default);
                AssertArchiveItems(defaultArchive, BackupSelection.Default.Ids);
                using (ZipArchive zip = ZipFile.OpenRead(defaultArchive))
                {
                    Check.True(zip.Entries.All(e =>
                            !e.FullName.StartsWith("guides/", StringComparison.OrdinalIgnoreCase) &&
                            !e.FullName.StartsWith("captures/", StringComparison.OrdinalIgnoreCase) &&
                            !e.FullName.StartsWith("pins/", StringComparison.OrdinalIgnoreCase)),
                        "默认包内没有 guides / captures / pins 条目");
                }
                Check.True(File.Exists(Path.Combine(src, "guides", "guide1", "guide.json")), "源有指南数据");
            }

            string defaultDst = Path.Combine(root, "default-dst");
            Directory.CreateDirectory(defaultDst);
            using (AppPaths.UseDataRootForTests(defaultDst))
            {
                BuildOldTarget(defaultDst, blockPins: false);
                BackupService.ImportPreview preview = BackupService.Inspect(Path.Combine(root, "default.ltbak"));
                try
                {
                    Check.True(preview.Items.Select(i => i.Id).SequenceEqual(BackupSelection.Default.Ids),
                        "默认包预览 Items 为默认 6 项");
                    BackupService.ImportResult result = BackupService.Import(preview);
                    Check.True(result.Items.SequenceEqual(BackupSelection.Default.Ids), "默认包导入结果 Items 为默认 6 项");
                    Check.True(Directory.Exists(Path.Combine(defaultDst, "guides", "old-guide")),
                        "默认包导入保留本机旧 guides");
                    Check.True(File.Exists(Path.Combine(defaultDst, "guides", "old-guide", "old.txt")),
                        "默认包导入保留旧 guides 内容");
                    Check.True(Directory.Exists(Path.Combine(defaultDst, "captures", "old")),
                        "默认包导入保留本机旧 captures");
                    Check.True(File.Exists(Path.Combine(defaultDst, "pins", "OLD.txt")),
                        "默认包导入保留本机旧 pins");
                    Check.False(Directory.Exists(Path.Combine(defaultDst, "guides", "guide1")),
                        "默认包不导入源 guides");
                    Check.True(File.Exists(Path.Combine(defaultDst, "actions", source.ActionIds[0], "action.json")),
                        "默认包导入 core 动作");
                    Check.False(ConfigBundle.ReadSettingsStrict(Path.Combine(defaultDst, "LTools.json")).ShowRunIndicator,
                        "默认包导入 settings");
                    Check.True(File.Exists(Path.Combine(defaultDst, "速记", "分类甲", "笔记.md")),
                        "默认包导入 notes");
                    Check.True(File.Exists(Path.Combine(defaultDst, "state", "values.json")),
                        "默认包导入 state");
                    AiSettings ai = AiSettings.LoadStrict();
                    Check.True(ai.Enabled && ai.Port == 18999, "默认包导入 ai 偏好");
                    Check.Equal("lt_" + new string('c', 64), ai.Token, "默认包 ai 保留本机令牌");
                    ApiSettings api = ApiSettings.LoadStrict();
                    Check.True(api.Enabled && api.Port == 18998, "默认包导入 api 偏好");
                    string groupDir = Path.Combine(AppPaths.ImportBackupsDir, result.BackupGroup);
                    Check.False(Directory.Exists(Path.Combine(groupDir, "guides")), "默认包旧数据组不含 guides");
                    Check.False(Directory.Exists(Path.Combine(groupDir, "captures")), "默认包旧数据组不含 captures");
                    Check.False(Directory.Exists(Path.Combine(groupDir, "pins")), "默认包旧数据组不含 pins");
                }
                finally
                {
                    BackupService.Cleanup(preview);
                }
            }

            var combos = new[]
            {
                new[] { "guides", "notes" },
                new[] { "captures", "pins" },
                new[] { "ai", "api" },
                new[] { "core", "settings" },
                new[] { "core", "captures" },
                new[] { "settings", "guides", "pins" },
            };
            foreach (string[] combo in combos)
            {
                string name = string.Join("+", combo);
                string archive = Path.Combine(root, $"combo-{name.Replace('+', '-')}.ltbak");
                string dst = Path.Combine(root, "dst-" + name.Replace('+', '-'));
                Directory.CreateDirectory(dst);
                using (AppPaths.UseDataRootForTests(src))
                {
                    BackupService.Export(archive, BackupSelection.Of(combo));
                    AssertArchiveItems(archive, combo);
                    using ZipArchive zip = ZipFile.OpenRead(archive);
                    foreach (string unselected in AllItemIds.Where(id => !combo.Contains(id)))
                    {
                        Check.True(zip.Entries.All(e => !EntryBelongsToItem(e.FullName, unselected)),
                            $"{name} 包不含未选项 {unselected} 的条目");
                    }
                }
                using (AppPaths.UseDataRootForTests(dst))
                {
                    BackupService.ImportPreview preview = BackupService.Inspect(archive);
                    try
                    {
                        Check.True(preview.Items.Select(i => i.Id).SequenceEqual(combo),
                            $"{name} 预检项为组合本身");
                        BackupService.ImportResult result = BackupService.Import(preview);
                        Check.True(result.Items.SequenceEqual(combo), $"{name} 导入结果项为组合本身");
                        foreach (string id in AllItemIds)
                        {
                            if (combo.Contains(id)) Check.True(File.Exists(RepresentativeFile(id, dst, source)),
                                $"{name} 导入选中项 {id} 有数据");
                            else Check.False(Directory.Exists(ItemRepresentativeDir(id, dst)) ||
                                              File.Exists(ItemRepresentativeFile(id, dst)),
                                $"{name} 未选项目 {id} 在空根不落地");
                        }
                    }
                    finally
                    {
                        BackupService.Cleanup(preview);
                    }
                }
            }
        }
        finally
        {
            Cleanup(root);
        }
    }

    private static string RepresentativeFile(string id, string dst, SourceFixture source) => id switch
    {
        "core" => Path.Combine(dst, "actions", source.ActionIds[0], "action.json"),
        "settings" => Path.Combine(dst, "configs", "settings.json"),
        "guides" => Path.Combine(dst, "guides", "guide1", "guide.json"),
        "state" => Path.Combine(dst, "state", "values.json"),
        "notes" => Path.Combine(dst, "速记", "分类甲", "笔记.md"),
        "ai" => Path.Combine(dst, "ai", "mcp.json"),
        "api" => Path.Combine(dst, "api", "api.json"),
        "captures" => Path.Combine(dst, "captures", "catalog.json"),
        "pins" => Path.Combine(dst, "pins", "pins.json"),
        _ => "",
    };

    private static string ItemRepresentativeDir(string id, string dst) => id switch
    {
        "core" => Path.Combine(dst, "actions"),
        "guides" => Path.Combine(dst, "guides"),
        "state" => Path.Combine(dst, "state"),
        "notes" => Path.Combine(dst, "速记"),
        "captures" => Path.Combine(dst, "captures"),
        "pins" => Path.Combine(dst, "pins"),
        "ai" => Path.Combine(dst, "ai"),
        "api" => Path.Combine(dst, "api"),
        _ => Path.Combine(dst, "__none__"),
    };

    private static string ItemRepresentativeFile(string id, string dst) => id switch
    {
        "core" => Path.Combine(dst, "configs", "ui.json"),
        "settings" => Path.Combine(dst, "configs", "settings.json"),
        "ai" => Path.Combine(dst, "ai", "mcp.json"),
        "api" => Path.Combine(dst, "api", "api.json"),
        _ => Path.Combine(dst, "__none__"),
    };

    // ============ 估算 ============

    private static void EstimateMatchesArchive()
    {
        string root = TempRoot("estimate");
        string src = Path.Combine(root, "src");
        try
        {
            using (AppPaths.UseDataRootForTests(src))
            {
                SourceFixture source = BuildSource(src);
                BackupService.ExportEstimate all = BackupService.Estimate(BackupSelection.All);
                Check.Equal(9, all.Items.Count, "Estimate(All) 返回 9 项");
                Check.True(all.Items.All(i => i.Exists), "源数据根 9 项都存在");
                Check.Equal(0, BackupService.Estimate(BackupSelection.Empty).Items.Count, "Estimate(空) 无项");
                Check.Equal(0L, BackupService.Estimate(BackupSelection.Empty).TotalBytes, "Estimate(空) 总字节 0");

                foreach (BackupService.BackupItemEstimate estimate in all.Items)
                {
                    string archive = Path.Combine(root, $"est-{estimate.Id}.ltbak");
                    BackupService.Export(archive, BackupSelection.Of(estimate.Id));
                    using ZipArchive zip = ZipFile.OpenRead(archive);
                    long zipBytes = 0;
                    int zipFiles = 0;
                    foreach (ZipArchiveEntry entry in zip.Entries)
                    {
                        if (string.Equals(entry.FullName, "manifest.json", StringComparison.OrdinalIgnoreCase)) continue;
                        zipBytes += entry.Length;
                        zipFiles++;
                    }
                    Check.Equal(zipBytes, estimate.SizeBytes, $"{estimate.Id} 估算字节数与实际 zip 条目一致");
                    Check.Equal(zipFiles, estimate.FileCount, $"{estimate.Id} 估算文件数与实际 zip 条目一致");
                    Check.Equal(0, estimate.Warnings.Count, $"{estimate.Id} 源数据估算无警告");
                }

                BackupService.ExportEstimate def = BackupService.Estimate(BackupSelection.Default);
                Check.Equal(6, def.Items.Count, "Estimate(Default) 6 项");
                Check.True(def.Items.Select(i => i.Id).SequenceEqual(BackupSelection.Default.Ids),
                    "Estimate(Default) 项顺序为默认 6 项");
                long sumDefault = def.Items.Sum(i => i.SizeBytes);
                int filesDefault = def.Items.Sum(i => i.FileCount);
                Check.Equal(sumDefault, def.TotalBytes, "默认合计 = 默认 6 项字节之和");
                Check.Equal(filesDefault, def.TotalFiles, "默认合计 = 默认 6 项文件数之和");
                Check.True(def.TotalBytes < all.TotalBytes && def.TotalFiles < all.TotalFiles,
                    "默认合计小于全选（guides/captures/pins 体积计入全选）");
                BackupService.ExportEstimate gn = BackupService.Estimate(BackupSelection.Of("guides", "notes"));
                Check.Equal(all.Items.First(i => i.Id == "guides").SizeBytes +
                           all.Items.First(i => i.Id == "notes").SizeBytes,
                    gn.TotalBytes, "guides+notes 估算只累加勾选项");
                Check.True(gn.Items.All(i => i.Id is "guides" or "notes"), "勾选只改变包含项");

                // 删掉 guides 目录：该项 Exists=false，单独导出报没有可导出的内容。
                Directory.Delete(Path.Combine(src, "guides"), true);
                BackupService.ExportEstimate gone = BackupService.Estimate(BackupSelection.Of("guides"));
                Check.False(gone.Items.Single().Exists, "目录删除后 Estimate Exists=false");
                Check.Equal(0L, gone.Items.Single().SizeBytes, "不存在项 SizeBytes=0");
                Check.Equal(0, gone.Items.Single().FileCount, "不存在项 FileCount=0");
                InvalidOperationException ex = Check.Throws<InvalidOperationException>(
                    () => BackupService.Export(Path.Combine(root, "gone.ltbak"), BackupSelection.Of("guides")),
                    "只选不存在项导出报错");
                Check.Contains(ex.Message, "没有可导出的内容", "空有效项错误文案可读");
            }
        }
        finally
        {
            Cleanup(root);
        }
    }

    // ============ 导出校验与警告 ============

    private static void ExportValidationAndWarnings()
    {
        string root = TempRoot("export-check");
        try
        {
            InvalidOperationException empty = Check.Throws<InvalidOperationException>(
                () => BackupService.Export(Path.Combine(root, "empty.ltbak"), BackupSelection.Empty),
                "空选择导出被拒绝");
            Check.Contains(empty.Message, "没有可导出的内容", "空选择错误文案可读");

            // 逐类断链：core 导出校验拒绝并指出对象 / 引用。
            AssertCoreExportRejects(root, "missing-icon", src =>
                File.Delete(Path.Combine(src, "icons", "rocket-0123456789abcdef.png")),
                "缺失的自定义图标", "0123456789abcdef");

            AssertCoreExportRejects(root, "missing-sub", src =>
                File.Delete(Path.Combine(src, "subactions", "sub1.json")),
                "不存在的全局子动作", "sub1");

            AssertCoreExportRejects(root, "bad-hotkey", src =>
                HotkeyStore.Modify(Path.Combine(src, "LTools.json"), h =>
                    h.Groups.First(g => g.Name == "导入预设组").Bindings[0].ActionId = "ghost-hotkey"),
                "hotkeys.json 的绑定引用了不存在的动作 Id", "ghost-hotkey");

            AssertCoreExportRejects(root, "bad-panel", src =>
                PanelStore.Modify(Path.Combine(src, "LTools.json"), p =>
                    p.Panel!.Global.Scenes[0].Groups[0].Actions.Add("ghost-panel")),
                "panel.json 的分组引用了不存在的动作 Id", "ghost-panel");

            AssertCoreExportRejects(root, "bad-trigger", src =>
                TriggerStore.Modify(Path.Combine(src, "LTools.json"), t =>
                    t.Rules[0].ActionRef = "ghost-trigger"),
                "triggers.json 的规则引用了不存在的动作 Id", "ghost-trigger");

            AssertCoreExportRejects(root, "bad-group", src =>
                ActionGroupStore.Modify(Path.Combine(src, "LTools.json"), g =>
                    g.Groups[0].ActionIds.Add("ghost-group")),
                "actiongroups.json 的动作组", "ghost-group");

            AssertCoreExportRejects(root, "bad-tray", src =>
                UiStore.Modify(Path.Combine(src, "LTools.json"), u =>
                    u.TrayMenu = new TrayMenuFile
                    {
                        Items = { new TrayMenuItemFile { Kind = TrayMenuKinds.Action, Ref = "ghost-tray" } },
                    }),
                "ui.json 的托盘菜单引用了不存在的动作 Id", "ghost-tray");

            // 缺失资产只记警告不阻断导出，且导出跳过缺失文件。
            string warnRoot = Path.Combine(root, "warn-src");
            Directory.CreateDirectory(warnRoot);
            using (AppPaths.UseDataRootForTests(warnRoot))
            {
                BuildSource(warnRoot);
                File.Delete(Path.Combine(warnRoot, "captures", "assets", "cap1.png"));
                BackupService.ExportEstimate est = BackupService.Estimate(BackupSelection.Of("captures"));
                Check.True(est.Items.Single().Warnings.Any(w => w.Contains("cap1")),
                    "Estimate 对缺失采集图片给出警告");
                string archive = Path.Combine(root, "warn-captures.ltbak");
                IReadOnlyList<string> warnings = BackupService.Export(archive, BackupSelection.Of("captures"));
                Check.True(warnings.Any(w => w.Contains("cap1") && w.Contains("缺少")),
                    "导出 captures 缺失资产记 Warning");
                using ZipArchive zip = ZipFile.OpenRead(archive);
                Check.True(zip.GetEntry("captures/assets/cap1.png") == null, "缺失的采集图被跳过不写入包");
                Check.True(zip.GetEntry("captures/catalog.json") != null, "采集索引仍写入包");
            }
        }
        finally
        {
            Cleanup(root);
        }
    }

    // ============ 内置功能引用的导出 / 导入校验 ============

    private static void BuiltinReferenceValidation()
    {
        string root = TempRoot("builtin-refs");
        string src = Path.Combine(root, "src");
        string dst = Path.Combine(root, "dst");
        string archive = Path.Combine(root, "builtin-core.ltbak");
        Directory.CreateDirectory(dst);
        try
        {
            SourceFixture source;
            using (AppPaths.UseDataRootForTests(src))
            {
                source = BuildSource(src);
                string anchor = Path.Combine(src, "LTools.json");
                PanelStore.Modify(anchor, p =>
                {
                    p.Panel!.Global.Scenes[0].Groups[0].Actions.Add("common.windowPin");
                    p.Panel.Context.Scenes.Add(new PanelSceneDto
                    {
                        Id = "ctx-scene",
                        Name = "上下文场景",
                        Groups =
                        {
                            new PanelGroupDto { Id = "ctx-group", Name = "常用", Actions = { "common.quickSearch" } },
                        },
                    });
                    p.Panel.Context.Common.Add(new PanelGroupDto
                    {
                        Id = "ctx-common",
                        Name = "兜底",
                        Actions = { "common.windowPin" },
                    });
                });
                HotkeyStore.Modify(anchor, h =>
                {
                    HotkeyGroup group = h.Groups.First(x => x.Name == "导入预设组");
                    group.Bindings.Add(new HotkeyBinding
                    {
                        Id = "hk-feature", Chord = "ctrl+alt+p", ActionId = "common.windowPin",
                    });
                });
                TriggerStore.Modify(anchor, t =>
                {
                    t.Rules.Add(new TriggerRule
                    {
                        Id = "tr-feature", Note = "内置触发", ActionRef = "common.quickSearch", EventType = "test.builtin",
                    });
                });
                UiStore.Modify(anchor, u =>
                {
                    u.TrayMenu ??= new TrayMenuFile();
                    u.TrayMenu.Items.Add(new TrayMenuItemFile { Kind = TrayMenuKinds.Feature, Ref = "common.windowPin" });
                });

                IReadOnlyList<string> warnings = BackupService.Export(archive, BackupSelection.Of("core"));
                Check.Equal(0, warnings.Count, "内置功能引用导出 core 无警告");
            }

            using (AppPaths.UseDataRootForTests(dst))
            {
                BackupService.ImportPreview preview = BackupService.Inspect(archive);
                try
                {
                    BackupService.Import(preview);
                }
                finally
                {
                    BackupService.Cleanup(preview);
                }

                string anchor = Path.Combine(dst, "LTools.json");
                AppConfig cfg = AppConfig.Load(anchor);
                Check.True(cfg.Panel!.Global.Scenes[0].Groups[0].Actions.Contains("common.windowPin"),
                    "面板全局场景分组保留内置功能引用");
                Check.True(cfg.Panel.Context.Scenes.Any(s =>
                        s.Id == "ctx-scene" && s.Groups[0].Actions.Contains("common.quickSearch")),
                    "面板上下文场景分组保留内置功能引用");
                Check.True(cfg.Panel.Context.Common.Any(g => g.Id == "ctx-common" && g.Actions.Contains("common.windowPin")),
                    "面板上下文通用分组保留内置功能引用");
                Check.True(ConfigBundle.ReadHotkeysStrict(anchor).Groups
                        .SelectMany(g => g.Bindings)
                        .Any(b => b.Id == "hk-feature" && b.ActionId == "common.windowPin"),
                    "快捷键绑定保留内置功能引用");
                Check.True(ConfigBundle.ReadTriggersStrict(anchor).Rules
                        .Any(r => r.Id == "tr-feature" && r.ActionRef == "common.quickSearch"),
                    "自动触发规则保留内置功能引用");
                Check.True(cfg.TrayMenu?.Items.Any(i =>
                        i.Kind == TrayMenuKinds.Feature && i.Ref == "common.windowPin") == true,
                    "托盘菜单保留 kind=feature 的内置功能引用");
            }

            // 面板上下文分组引用不存在的用户动作 Id：导出拒绝。
            AssertCoreExportRejects(root, "bad-panel-context",
                s => PanelStore.Modify(Path.Combine(s, "LTools.json"), p =>
                    p.Panel!.Context.Common[0].Actions.Add("ghost-panel-context")),
                "panel.json 的分组引用了不存在的动作 Id", "ghost-panel-context");

            // 动作组只认动作库里的动作 Id：内置功能引用严格拒绝（导出 + 导入）。
            AssertCoreExportRejects(root, "builtin-group",
                s => ActionGroupStore.Modify(Path.Combine(s, "LTools.json"), g =>
                    g.Groups[0].ActionIds.Add("common.windowPin")),
                "actiongroups.json 的动作组", "common.windowPin");

            // 托盘 kind=action 只认动作库里的动作 Id：内置功能引用严格拒绝（导出 + 导入）。
            AssertCoreExportRejects(root, "builtin-tray-action",
                s => UiStore.Modify(Path.Combine(s, "LTools.json"), u =>
                    u.TrayMenu = new TrayMenuFile
                    {
                        Items = { new TrayMenuItemFile { Kind = TrayMenuKinds.Action, Ref = "common.windowPin" } },
                    }),
                "ui.json 的托盘菜单引用了不存在的动作 Id", "common.windowPin");

            string badPanelText = ReadArchiveEntryText(archive, "configs/panel.json");
            PanelFile badPanel = JsonSerializer.Deserialize<PanelFile>(badPanelText, ConfigBundle.Options)!;
            badPanel.Panel!.Context.Common[0].Actions.Add("ghost-panel-import");
            ExpectBadArchive(root, archive, "core-panel-context-missing",
                new[] { "配置与动作", "panel.json 的分组引用了不存在的动作 Id", "ghost-panel-import" },
                replaceEntry: "configs/panel.json",
                replacementText: JsonSerializer.Serialize(badPanel, ConfigBundle.Options));

            string badGroupText = ReadArchiveEntryText(archive, "configs/actiongroups.json");
            ActionGroupFile badGroup = JsonSerializer.Deserialize<ActionGroupFile>(badGroupText, ConfigBundle.Options)!;
            badGroup.Groups[0].ActionIds.Add("common.windowPin");
            ExpectBadArchive(root, archive, "core-group-builtin",
                new[] { "配置与动作", "actiongroups.json 的动作组", "common.windowPin" },
                replaceEntry: "configs/actiongroups.json",
                replacementText: JsonSerializer.Serialize(badGroup, ConfigBundle.Options));

            string badUiText = ReadArchiveEntryText(archive, "configs/ui.json");
            UiStateFile badUi = JsonSerializer.Deserialize<UiStateFile>(badUiText, ConfigBundle.Options)!;
            badUi.TrayMenu = new TrayMenuFile
            {
                Items = { new TrayMenuItemFile { Kind = TrayMenuKinds.Action, Ref = "common.windowPin" } },
            };
            ExpectBadArchive(root, archive, "core-tray-builtin",
                new[] { "配置与动作", "ui.json 的托盘菜单引用了不存在的动作 Id", "common.windowPin" },
                replaceEntry: "configs/ui.json",
                replacementText: JsonSerializer.Serialize(badUi, ConfigBundle.Options));

            _ = source;
        }
        finally
        {
            Cleanup(root);
        }
    }

    private static void AssertCoreExportRejects(string root, string tag, Action<string> mutate,
        params string[] expectedParts)
    {
        string src = Path.Combine(root, "src-" + tag);
        Directory.CreateDirectory(src);
        using (AppPaths.UseDataRootForTests(src))
        {
            BuildSource(src);
            mutate(src);
            InvalidDataException ex = Check.Throws<InvalidDataException>(
                () => BackupService.Export(Path.Combine(root, tag + ".ltbak"), BackupSelection.Of("core")),
                $"core 导出拒绝：{tag}");
            foreach (string part in expectedParts)
                Check.Contains(ex.Message, part, $"{tag} 错误信息包含「{part}」");
            Check.Contains(ex.Message, "配置与动作", $"{tag} 错误信息指出配置与动作项");
        }
    }

    // ============ 坏包拒绝矩阵 ============

    private static void BadArchiveMatrix()
    {
        string root = TempRoot("bad-matrix");
        string src = Path.Combine(root, "src");
        try
        {
            SourceFixture source;
            string allArchive = Path.Combine(root, "all.ltbak");
            string settingsArchive = Path.Combine(root, "settings.ltbak");
            string coreArchive = Path.Combine(root, "core.ltbak");
            string aiArchive = Path.Combine(root, "ai.ltbak");
            string apiArchive = Path.Combine(root, "api.ltbak");
            string guidesArchive = Path.Combine(root, "guides.ltbak");
            string capturesArchive = Path.Combine(root, "captures.ltbak");
            string pinsArchive = Path.Combine(root, "pins.ltbak");
            using (AppPaths.UseDataRootForTests(src))
            {
                source = BuildSource(src);
                BackupService.Export(allArchive, BackupSelection.All);
                BackupService.Export(settingsArchive, BackupSelection.Of("settings"));
                BackupService.Export(coreArchive, BackupSelection.Of("core"));
                BackupService.Export(aiArchive, BackupSelection.Of("ai"));
                BackupService.Export(apiArchive, BackupSelection.Of("api"));
                BackupService.Export(guidesArchive, BackupSelection.Of("guides"));
                BackupService.Export(capturesArchive, BackupSelection.Of("captures"));
                BackupService.Export(pinsArchive, BackupSelection.Of("pins"));
            }

            // 只声明 settings 的包合法（不要求另外 5 个配置域文件）。
            BackupService.ImportPreview onlySettings = BackupService.Inspect(settingsArchive);
            try
            {
                Check.True(onlySettings.Items.Count == 1 && onlySettings.Items[0].Id == "settings",
                    "只声明 settings 的包合法，不要求其它配置域文件");
            }
            finally { BackupService.Cleanup(onlySettings); }

            ExpectBadArchive(root, allArchive, "v1", new[] { "过旧", "重新导出" },
                manifestText: "{\"format\":\"ltools-backup\",\"formatVersion\":1,\"appVersion\":\"2.6.91\"," +
                              "\"createdAt\":\"2026-01-01T00:00:00\",\"includes\":[\"config\",\"actions\"]}");

            ExpectBadArchive(root, allArchive, "unknown-item", new[] { "不识别的项", "bogus", "升级" },
                manifestText: MutateManifest(allArchive,
                    m => m["items"]!.AsArray().Add(new JsonObject { ["id"] = "bogus", ["version"] = 1 })));

            ExpectBadArchive(root, allArchive, "dup-item", new[] { "重复", "core" },
                manifestText: MutateManifest(allArchive,
                    m => m["items"]!.AsArray().Add(new JsonObject { ["id"] = "core", ["version"] = 1 })));

            ExpectBadArchive(root, allArchive, "empty-items", new[] { "没有声明任何项" },
                manifestText: MutateManifest(allArchive, m => m["items"] = new JsonArray()));

            ExpectBadArchive(root, allArchive, "missing-items", new[] { "items", "缺失" },
                manifestText: MutateManifest(allArchive, m => m.Remove("items")));

            ExpectBadArchive(root, allArchive, "items-not-array", new[] { "items", "格式" },
                manifestText: MutateManifest(allArchive, m => m["items"] = "core"));

            ExpectBadArchive(root, allArchive, "item-version", new[] { "版本", "core" },
                manifestText: MutateManifest(allArchive, m => m["items"]![0]!["version"] = 2));

            ExpectBadArchive(root, allArchive, "future-version", new[] { "更新版本", "升级" },
                manifestText: MutateManifest(allArchive, m => m["formatVersion"] = 3));

            ExpectBadArchive(root, settingsArchive, "undeclared-entry",
                new[] { "未声明的数据", "actions/evil/action.json" },
                extraText: ("actions/evil/action.json", "{}"));

            ExpectBadArchive(root, allArchive, "core-missing-panel", new[] { "配置与动作", "panel.json" },
                skip: n => n == "configs/panel.json");

            ExpectBadArchive(root, settingsArchive, "settings-missing-macros", new[] { "全局设置", "macros.json" },
                skip: n => n == "configs/macros.json");

            ExpectBadArchive(root, aiArchive, "ai-missing", new[] { "AI 接入偏好", "ai/mcp.json" },
                skip: n => n == "ai/mcp.json");
            ExpectBadArchive(root, aiArchive, "ai-bad", new[] { "AI 接入偏好", "无法解析" },
                replaceEntry: "ai/mcp.json", replacementText: "{bad");
            ExpectBadArchive(root, apiArchive, "api-missing", new[] { "本地接口偏好", "api/api.json" },
                skip: n => n == "api/api.json");
            ExpectBadArchive(root, apiArchive, "api-bad", new[] { "本地接口偏好", "无法解析" },
                replaceEntry: "api/api.json", replacementText: "{bad");

            ExpectBadArchive(root, guidesArchive, "guides-bad-json", new[] { "操作指南", "guide.json", "无法解析" },
                replaceEntry: "guides/guide1/guide.json", replacementText: "{bad");
            ExpectBadArchive(root, guidesArchive, "guides-escape", new[] { "操作指南", "越界" },
                replaceEntry: "guides/guide1/guide.json",
                replacementText: "{\"version\":1,\"id\":\"guide1\",\"title\":\"越界\",\"steps\":[{\"index\":1,\"image\":\"../escape.png\"}]}");

            ExpectBadArchive(root, capturesArchive, "captures-bad-json", new[] { "采集历史", "catalog.json", "无法解析" },
                replaceEntry: "captures/catalog.json", replacementText: "{bad");
            ExpectBadArchive(root, capturesArchive, "captures-escape", new[] { "采集历史", "越界" },
                replaceEntry: "captures/catalog.json",
                replacementText: "{\"Items\":[{\"Id\":\"cap1\",\"Kind\":\"shot\",\"CreatedAt\":\"2026-01-01T00:00:00\",\"Display\":\"../evil.png\"}]}");

            ExpectBadArchive(root, pinsArchive, "pins-bad-json", new[] { "贴图历史", "pins.json", "无法解析" },
                replaceEntry: "pins/pins.json", replacementText: "{bad");
            ExpectBadArchive(root, pinsArchive, "pins-bad-id", new[] { "贴图历史", "Id" },
                replaceEntry: "pins/pins.json",
                replacementText: "{\"Version\":2,\"Items\":[{\"Id\":\"../evil\",\"Kind\":\"image\"}]}");

            ExpectBadArchive(root, coreArchive, "core-missing-icon",
                new[] { "配置与动作", "缺失的自定义图标", "custom:0123456789abcdef" },
                skip: n => n == "icons/rocket-0123456789abcdef.png");
            ExpectBadArchive(root, coreArchive, "core-missing-sub",
                new[] { "配置与动作", "不存在的全局子动作", "sub1" },
                skip: n => n == "subactions/sub1.json");

            string badHotkeys = ReadArchiveEntryText(coreArchive, "configs/hotkeys.json");
            HotkeyFile hotkeys = JsonSerializer.Deserialize<HotkeyFile>(badHotkeys, ConfigBundle.Options)!;
            hotkeys.Groups.First(g => g.Name == "导入预设组").Bindings[0].ActionId = "ghost-hk";
            ExpectBadArchive(root, coreArchive, "core-bad-hotkey",
                new[] { "配置与动作", "hotkeys.json", "ghost-hk" },
                replaceEntry: "configs/hotkeys.json",
                replacementText: JsonSerializer.Serialize(hotkeys, ConfigBundle.Options));

            string badGroups = ReadArchiveEntryText(coreArchive, "configs/actiongroups.json");
            ActionGroupFile groups = JsonSerializer.Deserialize<ActionGroupFile>(badGroups, ConfigBundle.Options)!;
            groups.Groups[0].ActionIds.Add("ghost-ag");
            ExpectBadArchive(root, coreArchive, "core-bad-group",
                new[] { "配置与动作", "actiongroups.json", "ghost-ag" },
                replaceEntry: "configs/actiongroups.json",
                replacementText: JsonSerializer.Serialize(groups, ConfigBundle.Options));

            ExpectBadArchive(root, coreArchive, "core-bad-action",
                new[] { "配置与动作", "配置无法解析" },
                replaceEntry: $"actions/{source.ActionIds[0]}/action.json", replacementText: "{bad");
        }
        finally
        {
            Cleanup(root);
        }
    }

    private static void ExpectBadArchive(string root, string sourceArchive, string tag, string[] expectedParts,
        string? manifestText = null, Func<string, bool>? skip = null,
        string? replaceEntry = null, string? replacementText = null,
        (string Name, string Text)? extraText = null)
    {
        string path = Path.Combine(root, "bad-" + tag + ".ltbak");
        RewriteBackup(sourceArchive, path, manifestText, skip, replaceEntry, replacementText, extraText);
        ExpectInspectError(path, $"{tag} 坏包被拒绝", expectedParts);
    }

    private static void ExpectInspectError(string path, string what, params string[] expectedParts)
    {
        InvalidDataException ex = Check.Throws<InvalidDataException>(
            () => BackupService.Inspect(path), what);
        foreach (string part in expectedParts)
            Check.Contains(ex.Message, part, $"{what} 错误信息包含「{part}」");
    }

    // ============ 配置按域部分合并 ============

    private static void ConfigPartialMerge()
    {
        string root = TempRoot("config-partial");
        string src = Path.Combine(root, "src");
        try
        {
            SourceFixture source;
            string settingsArchive = Path.Combine(root, "settings.ltbak");
            string coreArchive = Path.Combine(root, "core.ltbak");
            using (AppPaths.UseDataRootForTests(src))
            {
                source = BuildSource(src);
                BackupService.Export(settingsArchive, BackupSelection.Of("settings"));
                BackupService.Export(coreArchive, BackupSelection.Of("core"));
            }

            // settings 单项导入到已有旧数据根：只替换 3 个 settings 域文件，其它 5 个域字节不变。
            string dst1 = Path.Combine(root, "dst-settings");
            Directory.CreateDirectory(dst1);
            using (AppPaths.UseDataRootForTests(dst1))
            {
                BuildOldTarget(dst1, blockPins: false);
                string anchor = Path.Combine(dst1, "LTools.json");
                var oldOther = new[] { "ui.json", "hotkeys.json", "panel.json", "triggers.json", "actiongroups.json" }
                    .ToDictionary(f => f, f => File.ReadAllBytes(Path.Combine(dst1, "configs", f)));
                BackupService.ImportPreview preview = BackupService.Inspect(settingsArchive);
                try
                {
                    BackupService.ImportResult result = BackupService.Import(preview);
                    Check.True(result.Items.SequenceEqual(new[] { "settings" }), "settings 单项导入结果只含 settings");
                    Check.True(result.Domains.SequenceEqual(new[] { "configs" }), "settings 单项只替换 configs 目录");
                    foreach (var pair in oldOther)
                    {
                        byte[] now = File.ReadAllBytes(Path.Combine(dst1, "configs", pair.Key));
                        Check.True(now.AsSpan().SequenceEqual(pair.Value),
                            "settings 单项导入保留本机其它配置域字节：" + pair.Key);
                    }
                    byte[] srcSettings = File.ReadAllBytes(Path.Combine(src, "configs", "settings.json"));
                    Check.True(File.ReadAllBytes(Path.Combine(dst1, "configs", "settings.json")).AsSpan().SequenceEqual(srcSettings),
                        "settings 单项导入替换 settings.json 字节");
                    Check.Equal("旧场景", ConfigBundle.ReadPanelStrict(anchor).Panel?.Global.Scenes[0].Name,
                        "settings 单项导入后旧 panel 仍生效");
                    Check.True(Directory.Exists(Path.Combine(dst1, "guides", "old-guide")) &&
                               File.Exists(Path.Combine(dst1, "pins", "OLD.txt")) &&
                               File.Exists(Path.Combine(dst1, "actions", "old-action", "action.json")),
                        "settings 单项导入不动其它项目录");
                    string groupDir = Path.Combine(AppPaths.ImportBackupsDir, result.BackupGroup);
                    Check.True(Directory.Exists(Path.Combine(groupDir, "configs")), "旧 configs 归入导入备份组");
                    Check.False(Directory.Exists(Path.Combine(groupDir, "actions")), "未导入 actions 不进备份组");
                }
                finally { BackupService.Cleanup(preview); }
            }

            // core 单项导入到已有旧数据根：只替换 5 个 core 域文件，本机 settings/floating/macros 字节不变。
            string dst2 = Path.Combine(root, "dst-core");
            Directory.CreateDirectory(dst2);
            using (AppPaths.UseDataRootForTests(dst2))
            {
                BuildOldTarget(dst2, blockPins: false);
                string anchor = Path.Combine(dst2, "LTools.json");
                var oldOther = new[] { "settings.json", "floating.json", "macros.json" }
                    .ToDictionary(f => f, f => File.ReadAllBytes(Path.Combine(dst2, "configs", f)));
                BackupService.ImportPreview preview = BackupService.Inspect(coreArchive);
                try
                {
                    BackupService.ImportResult result = BackupService.Import(preview);
                    Check.True(result.Items.SequenceEqual(new[] { "core" }), "core 单项导入结果只含 core");
                    foreach (var pair in oldOther)
                    {
                        byte[] now = File.ReadAllBytes(Path.Combine(dst2, "configs", pair.Key));
                        Check.True(now.AsSpan().SequenceEqual(pair.Value),
                            "core 单项导入保留本机 settings 域字节：" + pair.Key);
                    }
                    Check.True(File.ReadAllBytes(Path.Combine(dst2, "configs", "ui.json"))
                        .AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(src, "configs", "ui.json"))),
                        "core 单项导入替换 ui.json 字节");
                    Check.True(ConfigBundle.ReadSettingsStrict(anchor).ShowRunIndicator,
                        "core 单项导入后本机旧 settings 生效（未被源替换）");
                    Check.True(Directory.Exists(Path.Combine(dst2, "guides", "old-guide")) &&
                               Directory.Exists(Path.Combine(dst2, "captures", "old")) &&
                               File.Exists(Path.Combine(dst2, "速记", "OLD.md")) &&
                               File.Exists(Path.Combine(dst2, "state", "old.txt")),
                        "core 单项导入不动非 core 目录");
                }
                finally { BackupService.Cleanup(preview); }
            }

            // 空根单独导入 settings / core 后再次保存：缺省域自动补齐，已导入值不丢。
            string dst3 = Path.Combine(root, "dst-empty-settings");
            Directory.CreateDirectory(dst3);
            using (AppPaths.UseDataRootForTests(dst3))
            {
                BackupService.ImportPreview preview = BackupService.Inspect(settingsArchive);
                try
                {
                    BackupService.Import(preview);
                    string anchor = Path.Combine(dst3, "LTools.json");
                    Check.Equal(3, Directory.GetFiles(Path.Combine(dst3, "configs")).Length,
                        "空根单独导入 settings 只有 3 个域文件");
                    AppConfig loaded = AppConfig.Load(anchor);
                    Check.False(loaded.LoadFailed, "空根部分配置可读（缺域走 seed）");
                    ConfigBundle.SaveDomains(anchor, loaded, ConfigDomain.settings);
                    Check.True(ConfigBundle.IsFullySplit(anchor), "部分配置再次保存后自动补齐八域");
                    Check.False(ConfigBundle.ReadSettingsStrict(anchor).ShowRunIndicator,
                        "补齐八域后已导入的 settings 值未丢");
                    Check.Equal(9, ConfigBundle.ReadSettingsStrict(anchor).Screenshot.DelaySeconds,
                        "补齐八域后已导入的截图延时未丢");
                    Check.Equal(2.5, MacroFileStore.Read(anchor).Macros.DefaultSpeed,
                        "补齐八域后已导入的 macros 值未丢");
                }
                finally { BackupService.Cleanup(preview); }
            }

            string dst4 = Path.Combine(root, "dst-empty-core");
            Directory.CreateDirectory(dst4);
            using (AppPaths.UseDataRootForTests(dst4))
            {
                BackupService.ImportPreview preview = BackupService.Inspect(coreArchive);
                try
                {
                    BackupService.Import(preview);
                    string anchor = Path.Combine(dst4, "LTools.json");
                    Check.Equal(5, Directory.GetFiles(Path.Combine(dst4, "configs")).Length,
                        "空根单独导入 core 只有 5 个域文件");
                    AppConfig loaded = AppConfig.Load(anchor);
                    Check.False(loaded.LoadFailed, "空根部分配置（core）可读");
                    Check.Equal(5, loaded.Actions.Count, "空根部分配置读回 5 个动作");
                    ConfigBundle.SaveDomains(anchor, loaded, ConfigDomain.ui);
                    Check.True(ConfigBundle.IsFullySplit(anchor), "core 部分配置再次保存后自动补齐八域");
                    Check.Equal(77, ConfigBundle.ReadHotkeysStrict(anchor).SeedVersion, "补齐后已导入 hotkeys 未丢");
                    Check.Equal(4, ConfigBundle.ReadPanelStrict(anchor).Panel?.Global.Scenes.Count ?? -1,
                        "补齐后已导入 panel 场景未丢");
                    Check.Equal(1, ConfigBundle.ReadActionGroupsStrict(anchor).Groups.Count,
                        "补齐后已导入 actiongroups 未丢");
                }
                finally { BackupService.Cleanup(preview); }
            }

            _ = source;
        }
        finally
        {
            Cleanup(root);
        }
    }

    // ============ 缺失资产：警告而不是阻断；加载器不崩 ============

    private static void MissingAssetWarningsTolerated()
    {
        string root = TempRoot("missing-assets");
        string src = Path.Combine(root, "src");
        string dst = Path.Combine(root, "dst");
        Directory.CreateDirectory(dst);
        try
        {
            string archive = Path.Combine(root, "missing-assets.ltbak");
            using (AppPaths.UseDataRootForTests(src))
            {
                BuildSource(src);
                File.Delete(Path.Combine(src, "guides", "guide1", "images", "001.png"));
                File.Delete(Path.Combine(src, "captures", "assets", "cap1.png"));
                File.Delete(Path.Combine(src, "pins", "assets", "pin1.png"));

                // 本机缺资产时加载器本身不崩。
                Check.Equal(1, GuideStore.List().Count, "缺图片时 GuideStore.List 不崩");
                Check.Equal(2, CaptureCatalog.Load().Count, "缺资产时 CaptureCatalog.Load 不崩");
                Check.True(CaptureCatalog.LoadImage(CaptureCatalog.AssetPath("cap1")) == null,
                    "缺资产时 CaptureCatalog.LoadImage 返回 null");
                Check.Equal(1, PinStore.Load().Count, "缺资产时 PinStore.Load 不崩");
                Check.True(PinStore.LoadAsset("pin1") == null, "缺资产时 PinStore.LoadAsset 返回 null");

                IReadOnlyList<string> warnings = BackupService.Export(archive, BackupSelection.All);
                Check.True(warnings.Any(w => w.Contains("001.png")), "导出警告包含缺失指南图片");
                Check.True(warnings.Any(w => w.Contains("cap1")), "导出警告包含缺失采集成品图");
                Check.True(warnings.Any(w => w.Contains("pin1")), "导出警告包含缺失贴图图片");
                using ZipArchive zip = ZipFile.OpenRead(archive);
                Check.True(zip.GetEntry("guides/guide1/images/001.png") == null &&
                           zip.GetEntry("captures/assets/cap1.png") == null &&
                           zip.GetEntry("pins/assets/pin1.png") == null,
                    "导出跳过缺失资产文件，仍打包索引");
                Check.True(zip.GetEntry("guides/guide1/guide.json") != null &&
                           zip.GetEntry("captures/catalog.json") != null &&
                           zip.GetEntry("pins/pins.json") != null,
                    "缺失资产不阻止索引打包");
            }

            using (AppPaths.UseDataRootForTests(dst))
            {
                Directory.CreateDirectory(dst);
                BackupService.ImportPreview preview = BackupService.Inspect(archive);
                try
                {
                    Check.True(preview.Warnings.Any(w => w.Contains("001.png")), "导入预检警告包含缺失指南图片");
                    Check.True(preview.Warnings.Any(w => w.Contains("cap1")), "导入预检警告包含缺失采集资产");
                    Check.True(preview.Warnings.Any(w => w.Contains("pin1")), "导入预检警告包含缺失贴图资产");
                    BackupService.ImportResult result = BackupService.Import(preview);
                    Check.True(result.Warnings.Count == preview.Warnings.Count, "导入结果保留警告列表");

                    Check.Equal(1, GuideStore.List().Count, "导入缺图指南后 GuideStore.List 不崩");
                    Check.Equal(2, CaptureCatalog.Load().Count, "导入缺资产采集后 CaptureCatalog.Load 不崩");
                    Check.True(CaptureCatalog.LoadImage(CaptureCatalog.AssetPath("cap1")) == null,
                        "导入缺资产后 LoadImage 安全返回 null");
                    Check.Equal(1, PinStore.Load().Count, "导入缺资产贴图后 PinStore.Load 不崩");
                    Check.True(PinStore.LoadAsset("pin1") == null && PinStore.LoadThumb("pin1") == null,
                        "导入缺资产贴图后 LoadAsset / LoadThumb 安全返回 null");
                }
                finally
                {
                    BackupService.Cleanup(preview);
                }
            }
        }
        finally
        {
            Cleanup(root);
        }
    }

    // ============ 回滚也保留未声明项 ============

    private static void ImportRollbackPreservesUndeclared()
    {
        string root = TempRoot("rollback-subset");
        string src = Path.Combine(root, "src");
        string dst = Path.Combine(root, "dst");
        Directory.CreateDirectory(dst);
        try
        {
            string archive = Path.Combine(root, "core-captures-pins.ltbak");
            using (AppPaths.UseDataRootForTests(src))
            {
                BuildSource(src);
                BackupService.Export(archive, BackupSelection.Of("core", "captures", "pins"));
            }

            using (AppPaths.UseDataRootForTests(dst))
            {
                BuildOldTarget(dst, blockPins: true);
                Dictionary<string, byte[]> before = SnapshotFiles(dst);
                string blockerPath = Path.Combine(dst, "pins");
                BackupService.ImportPreview preview = BackupService.Inspect(archive);
                try
                {
                    Check.Equal(3, preview.Items.Count, "core+captures+pins 预检 3 项");
                    InvalidOperationException ex = Check.Throws<InvalidOperationException>(
                        () => BackupService.Import(preview), "pins 被文件挡住时导入失败");
                    Check.Contains(ex.Message, "已回滚", "子集导入失败提示已回滚");
                    Check.Contains(ex.Message, "pins", "子集导入失败指出 pins");
                }
                finally { BackupService.Cleanup(preview); }

                foreach (var pair in before)
                {
                    string path = Path.Combine(dst, pair.Key.Replace('/', Path.DirectorySeparatorChar));
                    Check.True(File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(pair.Value),
                        "子集导入回滚后所有旧文件（含未声明项）字节还原：" + pair.Key);
                }
                Check.True(File.Exists(blockerPath), "挡住导入的 pins 文件仍存在");
                Check.Equal(0, Directory.GetDirectories(dst, "*.import-*").Length, "子集回滚无 .import-* 残留");
                string importRoot = AppPaths.ImportBackupsDir;
                Check.True(!Directory.Exists(importRoot) || Directory.GetDirectories(importRoot).Length == 0,
                    "子集回滚无导入备份组残留");
            }
        }
        finally
        {
            Cleanup(root);
        }
    }

    // ============ 工具 ============

    private static string TempRoot(string tag) =>
        Path.Combine(Path.GetTempPath(), "ltools-backup-selftest",
            tag + "-" + Guid.NewGuid().ToString("N")[..8]);

    private static Dictionary<string, byte[]> SnapshotFiles(string root)
    {
        var map = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            map[rel] = File.ReadAllBytes(file);
        }
        return map;
    }

    private static void AssertArchiveItems(string archivePath, IEnumerable<string> expectedIds)
    {
        string[] expected = BackupCatalog.Ordered(expectedIds).Select(i => i.Id).ToArray();
        using ZipArchive zip = ZipFile.OpenRead(archivePath);
        using JsonDocument doc = JsonDocument.Parse(ReadZipText(zip, "manifest.json"));
        JsonElement root = doc.RootElement;
        Check.Equal("ltools-backup", root.GetProperty("format").GetString() ?? "", "manifest format=ltools-backup");
        Check.Equal(2, root.GetProperty("formatVersion").GetInt32(), "manifest formatVersion=2");
        Check.False(root.TryGetProperty("includes", out _), "manifest 无旧 includes 字段");
        string[] actual = root.GetProperty("items").EnumerateArray()
            .Select(e => e.GetProperty("id").GetString() ?? "").ToArray();
        Check.True(expected.SequenceEqual(actual, StringComparer.OrdinalIgnoreCase),
            $"manifest items 精确等于声明项：[{string.Join(",", actual)}] 期望 [{string.Join(",", expected)}]");
        Check.True(root.GetProperty("items").EnumerateArray().All(e => e.GetProperty("version").GetInt32() == 1),
            "manifest 每项 version=1");
    }

    private static void AssertArchiveContainsOnlyItem(string itemId, string archivePath)
    {
        using ZipArchive zip = ZipFile.OpenRead(archivePath);
        int count = 0;
        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            if (string.Equals(entry.FullName, "manifest.json", StringComparison.OrdinalIgnoreCase)) continue;
            count++;
            Check.True(EntryBelongsToItem(entry.FullName, itemId),
                $"{itemId} 单独包条目属于该项：{entry.FullName}");
        }
        Check.True(count > 0, $"{itemId} 单独导出包含数据条目");
    }

    private static bool EntryBelongsToItem(string entryName, string itemId)
    {
        BackupItemDef? def = BackupCatalog.Find(itemId);
        if (def == null) return false;
        string name = entryName.Replace('\\', '/').TrimEnd('/');
        if (name.StartsWith("configs/", StringComparison.OrdinalIgnoreCase))
        {
            string file = name["configs/".Length..];
            return !file.Contains('/') && def.ConfigFiles.Any(f =>
                string.Equals(f, file, StringComparison.OrdinalIgnoreCase));
        }
        foreach (string dir in def.Dirs)
            if (name.StartsWith(dir + "/", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, dir, StringComparison.OrdinalIgnoreCase))
                return true;
        return !string.IsNullOrEmpty(def.PreferencePath) &&
               string.Equals(name, def.PreferencePath, StringComparison.OrdinalIgnoreCase);
    }

    private static string ReadArchiveEntryText(string archivePath, string entryName)
    {
        using ZipArchive zip = ZipFile.OpenRead(archivePath);
        return ReadZipText(zip, entryName);
    }

    private static string MutateManifest(string archivePath, Action<JsonObject> mutate)
    {
        JsonObject obj = JsonNode.Parse(ReadArchiveEntryText(archivePath, "manifest.json"))!.AsObject();
        mutate(obj);
        return obj.ToJsonString();
    }

    private static void RewriteBackup(string source, string dest, string? manifestText = null,
        Func<string, bool>? skip = null, string? replaceEntry = null, string? replacementText = null,
        (string Name, string Text)? extraText = null)
    {
        using ZipArchive from = ZipFile.OpenRead(source);
        using ZipArchive to = ZipFile.Open(dest, ZipArchiveMode.Create);
        foreach (ZipArchiveEntry entry in from.Entries)
        {
            string name = entry.FullName;
            if (skip != null && skip(name)) continue;
            if (string.Equals(name, "manifest.json", StringComparison.OrdinalIgnoreCase) && manifestText != null)
                continue;
            if (replaceEntry != null && string.Equals(name, replaceEntry, StringComparison.OrdinalIgnoreCase))
            {
                ZipArchiveEntry copy = to.CreateEntry(name);
                using Stream output = copy.Open();
                byte[] bytes = Encoding.UTF8.GetBytes(replacementText ?? "");
                output.Write(bytes, 0, bytes.Length);
                continue;
            }
            ZipArchiveEntry normal = to.CreateEntry(name);
            using Stream input = entry.Open();
            using Stream normalOut = normal.Open();
            input.CopyTo(normalOut);
        }
        if (manifestText != null)
        {
            ZipArchiveEntry m = to.CreateEntry("manifest.json");
            using var writer = new StreamWriter(m.Open(), new UTF8Encoding(false));
            writer.Write(manifestText);
        }
        if (extraText != null)
        {
            ZipArchiveEntry extra = to.CreateEntry(extraText.Value.Name);
            using var writer = new StreamWriter(extra.Open(), new UTF8Encoding(false));
            writer.Write(extraText.Value.Text);
        }
    }
}
