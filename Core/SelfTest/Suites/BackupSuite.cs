using System.IO.Compression;
using System.Text;
using System.Text.Json;
using LTools.Config;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Ai;
using LTools.Core.Api;
using LTools.Core.Storage;
using LTools.Features;
using LTools.Features.ActionGroups;
using LTools.Features.Units.Data;

namespace LTools.Core.SelfTest;

/// <summary>完整备份（.ltbak）的导出 / 预检 / 导入往返、全目录覆盖与失败回滚。</summary>
internal static partial class BackupSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("backup", "完整备份：全选 9 项导出 v2 → 预检 → 导入还原配置/面板/动作/资产并保留当前链路令牌", FullRoundTrip));
        cases.Add(new("backup", "完整备份：导入失败按反序回滚，不留临时目录、导入备份组与半成品", ImportRollback));
        cases.Add(new("backup", "完整备份：v2 声明项缺文件 / v1 旧格式坏包在预检被拒绝", InspectRejectsIncomplete));
        cases.Add(new("backup", "AI 接入 / 本地接口偏好备份：脱敏导出、保留本机令牌、新环境生成令牌与坏包拒绝", AiApiPreferencesBackup));
        cases.Add(new("backup", "导入备份：state 缓存（参数记忆 / 跨动作状态 / 历史 / 贴图前后序）随导入作废", ImportInvalidatesDataCaches));
        cases.Add(new("backup", "导入备份：统一目录归组、列表摘要与只保留最近 3 组（旧 .bak 不迁移）", ImportBackupLayoutAndPrune));
        cases.Add(new("backup", "导入备份：单个/全部删除、占用失败提示与路径越界校验", ImportBackupDeleteAndValidation));
        cases.Add(new("backup", "配置重读：reload 视为整份重读（含面板）", ReloadReasonFull));
        cases.Add(new("backup", "备份目录（catalog）：9 项顺序 / 默认勾选 / 映射两两不相交 / configs 八域恰好覆盖", CatalogInvariants));
        cases.Add(new("backup", "备份项自包含：9 项逐项单独导出 → 空数据根单独导入的业务断言", SingleItemRoundTrips));
        cases.Add(new("backup", "备份项自包含：9 项逐项单独导入既有数据根，只替换该项、其它 8 项保持原样", SingleItemPreservesOthers));
        cases.Add(new("backup", "备份组合：默认 6 项、全选、guides+notes、captures+pins、ai+api、core+settings、core+captures", SelectedCombinations));
        cases.Add(new("backup", "导出估算：每项 Exists/SizeBytes/FileCount 与实际 zip 内容一致，默认合计与勾选联动", EstimateMatchesArchive));
        cases.Add(new("backup", "导出校验与警告：空选择报错、core 断链拒绝、缺失资产记警告并跳过", ExportValidationAndWarnings));
        cases.Add(new("backup", "引用校验：面板 / 热键 / 触发 / 托盘内置功能引用放行，动作组与托盘 kind=action 严格拒绝", BuiltinReferenceValidation));
        cases.Add(new("backup", "坏包拒绝矩阵：v1 / 未知项 / 重复 / 空 items / item 版本 / 未声明条目 / 缺声明文件 / 坏索引 / 越界", BadArchiveMatrix));
        cases.Add(new("backup", "配置按域部分合并：只导入 settings 或 core 时本机其它域文件字节保持原样", ConfigPartialMerge));
        cases.Add(new("backup", "索引引用资产缺失：导出跳过并警告、导入允许并警告，采集/贴图/指南加载器不崩", MissingAssetWarningsTolerated));
        cases.Add(new("backup", "回滚保留未声明项：core+captures+pins 遇 pins 阻挡回滚后，未声明项与部分合并的 configs 一起复原", ImportRollbackPreservesUndeclared));
    }

    private static void FullRoundTrip()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-backup-selftest", Guid.NewGuid().ToString("N")[..8]);
        string src = Path.Combine(root, "src");
        string dst = Path.Combine(root, "dst");
        string archive = Path.Combine(root, "full.ltbak");
        try
        {
            SourceFixture source;
            using (AppPaths.UseDataRootForTests(src))
            {
                source = BuildSource(src);
                BackupService.Export(archive, BackupSelection.All);
            }

            Dictionary<string, byte[]> sourceConfigs = ConfigBundle.DomainFiles
                .ToDictionary(f => f, f => File.ReadAllBytes(Path.Combine(src, "configs", f)));

            Check.True(File.Exists(archive), "导出文件已生成");
            string[] expectedItems = BackupCatalog.Items.Select(i => i.Id).ToArray();
            using (ZipArchive zip = ZipFile.OpenRead(archive))
            {
                Check.True(zip.GetEntry("manifest.json") != null, "manifest.json 在包内");
                Check.True(zip.GetEntry("configs/panel.json") != null, "包内有 configs/panel.json");
                using (JsonDocument manifestDoc = JsonDocument.Parse(ReadZipText(zip, "manifest.json")))
                {
                    JsonElement manifestRoot = manifestDoc.RootElement;
                    Check.Equal(2, manifestRoot.GetProperty("formatVersion").GetInt32(), "manifest formatVersion=2");
                    Check.False(manifestRoot.TryGetProperty("includes", out _), "manifest 不再含旧 includes 字段");
                    string[] actualItems = manifestRoot.GetProperty("items").EnumerateArray()
                        .Select(e => e.GetProperty("id").GetString() ?? "").ToArray();
                    Check.True(expectedItems.SequenceEqual(actualItems, StringComparer.OrdinalIgnoreCase),
                        "manifest items 按 catalog 顺序列出全部 9 项：" + string.Join(",", actualItems));
                    Check.True(manifestRoot.GetProperty("items").EnumerateArray().All(e =>
                            e.GetProperty("version").GetInt32() == 1),
                        "manifest 每项 version=1");
                }
                Check.True(zip.GetEntry($"actions/{source.ActionIds[0]}/action.json") != null, "包内有动作目录");
                Check.True(zip.GetEntry($"actions/{source.ActionIds[0]}/history/20260101-000000-000-abcdef12.json") != null,
                    "包内有动作历史");
                foreach (string entry in new[]
                         {
                             "configs/ui.json", "configs/settings.json", "configs/macros.json",
                             "resources/run.ps1", "速记/分类甲/笔记.md", "guides/guide1/guide.json",
                             "staging/draft1/program.json", "state/values.json", "subactions/sub1.json",
                             "captures/assets/cap1.png", "captures/records/cap2.mp4",
                             "captures/displays/cap1.png", "captures/cursor/cap1.png",
                             "pins/assets/pin1.png", "pins/pins.json",
                             "icons/rocket-0123456789abcdef.png",
                         })
                {
                    Check.True(zip.GetEntry(entry) != null, "包内包含 " + entry);
                }

                Check.True(zip.GetEntry("ai/mcp.json") != null, "包内有 ai/mcp.json 偏好");
                Check.True(zip.GetEntry("api/api.json") != null, "包内有 api/api.json 偏好");
                string aiBackupJson = ReadZipText(zip, "ai/mcp.json");
                string apiBackupJson = ReadZipText(zip, "api/api.json");
                Check.True(!aiBackupJson.Contains("lt_", StringComparison.Ordinal)
                           && !aiBackupJson.Contains("token", StringComparison.OrdinalIgnoreCase)
                           && !aiBackupJson.Contains("lastError", StringComparison.OrdinalIgnoreCase),
                    "AI 备份只含偏好字段，不带令牌 / 最近错误");
                Check.True(!apiBackupJson.Contains("la_", StringComparison.Ordinal)
                           && !apiBackupJson.Contains("token", StringComparison.OrdinalIgnoreCase)
                           && !apiBackupJson.Contains("lastError", StringComparison.OrdinalIgnoreCase),
                    "本地接口备份只含偏好字段，不带令牌 / 最近错误");
                AssertPreferenceKeys(aiBackupJson, "AI 接入", "enabled", "port", "allowRealRun");
                AssertPreferenceKeys(apiBackupJson, "本地接口", "enabled", "port", "allowExec");
                Check.True(zip.Entries.All(e => !e.FullName.StartsWith("ai/knowledge", StringComparison.OrdinalIgnoreCase)
                                                && !e.FullName.Equals("ai/audit.log", StringComparison.OrdinalIgnoreCase)
                                                && !e.FullName.Equals("ai/mcp-debug.log", StringComparison.OrdinalIgnoreCase)
                                                && !e.FullName.Equals("api/audit.jsonl", StringComparison.OrdinalIgnoreCase)),
                    "知识包 / 审计 / 调试日志不进备份");

                Check.True(zip.Entries.All(e => !e.FullName.Contains("worker.token", StringComparison.OrdinalIgnoreCase)),
                    "本机链路令牌不进备份");
                Check.True(zip.Entries.All(e => !e.FullName.Contains(".bak-", StringComparison.OrdinalIgnoreCase)),
                    "现场 .bak- 文件不进备份");
            }

            using (AppPaths.UseDataRootForTests(dst))
            {
                BuildOldTarget(dst, blockPins: false);
                string anchor = Path.Combine(dst, "LTools.json");
                BackupService.ImportPreview preview = BackupService.Inspect(archive);
                try
                {
                    Check.Equal(4, preview.SceneCount, "预检读到 4 个全局场景");
                    Check.Equal(5, preview.ActionCount, "预检读到 5 个动作");
                    Check.Equal(1, preview.ActionGroupCount, "预检读到 1 个动作组");
                    Check.True(expectedItems.SequenceEqual(preview.Items.Select(i => i.Id), StringComparer.OrdinalIgnoreCase)
                               && expectedItems.SequenceEqual(preview.Manifest.Items.Select(i => i.Id), StringComparer.OrdinalIgnoreCase),
                        "预检 Items / Manifest.Items 列出全部 9 项");
                    Check.True(BackupCatalog.Items.All(d => preview.HasItem(d.Id)),
                        "预检 HasItem 对 9 项都为真");
                    Check.Equal(0, preview.Warnings.Count, "完整夹具预检无警告");

                    BackupService.ImportResult result = BackupService.Import(preview);
                    Check.Equal(4, result.SceneCount, "导入结果报告 4 个全局场景");
                    Check.Equal(5, result.ActionCount, "导入结果报告 5 个动作");
                    Check.Equal(1, result.ActionGroupCount, "导入结果报告 1 个动作组");
                    Check.True(result.Items.Count == 9 && BackupCatalog.Items.All(d => result.Items.Contains(d.Id)),
                        "导入结果 Items 列出全部 9 项");
                    Check.Equal(0, result.Warnings.Count, "完整导入无警告");
                    Check.True(result.Timestamp.Length > 0, "导入结果带备份时间戳");
                    foreach (string key in new[]
                             {
                                 "configs", "ai", "api", "actions", "resources", "速记", "guides", "staging",
                                 "state", "subactions", "captures", "pins", "icons",
                             })
                    {
                        Check.True(result.Domains.Contains(key), "导入结果列出替换目录：" + key);
                    }

                    // 配置：八个域全部来自备份，未被 %TEMP%\configs 或旧默认顶替
                    Check.True(ConfigBundle.IsFullySplit(anchor), "导入后八个配置域齐全");
                    foreach (string file in ConfigBundle.DomainFiles)
                    {
                        string restoredPath = Path.Combine(dst, "configs", file);
                        Check.True(File.Exists(restoredPath), "导入后配置域存在：" + file);
                        Check.True(sourceConfigs[file].AsSpan().SequenceEqual(File.ReadAllBytes(restoredPath)),
                            "配置域字节级还原：" + file);
                    }
                    AppConfig cfg = AppConfig.Load(anchor);
                    Check.False(cfg.LoadFailed, "导入后的配置可解析");
                    Check.Equal(5, cfg.Actions.Count, "导入后动作清单 5 个（配置聚合视图）");
                    Check.Equal(4, cfg.Panel?.Global.Scenes.Count ?? -1, "导入后全局场景 4 个");
                    Check.Equal("场景乙", cfg.Panel?.Global.Scenes[1].Name ?? "", "第二个场景名字来自备份");
                    Check.Equal("场景乙-分组", cfg.Panel?.Global.Scenes[1].Groups[0].Name ?? "", "第二个场景分组来自备份");
                    Check.True(cfg.Panel!.Global.Scenes[0].Groups[0].Actions.Contains(source.ActionIds[0]),
                        "面板槽位引用备份里的动作");
                    Check.False(cfg.ShowRunIndicator, "settings.ShowRunIndicator 来自备份");
                    Check.Equal(9, cfg.Screenshot.DelaySeconds, "settings.Screenshot.DelaySeconds 来自备份");
                    Check.Equal("导入分类", cfg.QuickNoteCategory, "ui.QuickNoteCategory 来自备份");
                    Check.Equal(180, cfg.SuperPanel.LongPressThresholdMs, "panel.SuperPanel 长按阈值来自备份");
                    Check.False(cfg.SuperPanel.LongPressEnabled, "panel.SuperPanel 长按右键开关来自备份");
                    Check.True(cfg.SuperPanel.RightDragEnabled, "panel.SuperPanel 按住右键移动开关来自备份");
                    Check.Equal(18, cfg.SuperPanel.RightDragThresholdPx, "panel.SuperPanel 移动阈值来自备份");
                    Check.True(cfg.SuperPanel.MiddleClickEnabled, "panel.SuperPanel 鼠标中键开关来自备份");
                    Check.Equal(77, ConfigBundle.ReadHotkeysStrict(anchor).SeedVersion, "hotkeys.SeedVersion 来自备份");
                    Check.True(ConfigBundle.ReadHotkeysStrict(anchor).Groups.Any(g => g.Name == "导入预设组"),
                        "hotkeys 预设组来自备份");
                    Check.Equal(2.5, MacroFileStore.Read(anchor).Macros.DefaultSpeed, "macros.DefaultSpeed 来自备份");
                    Check.True(ConfigBundle.ReadTriggersStrict(anchor).Enabled, "triggers.Enabled 来自备份");
                    Check.Equal("导入触发", ConfigBundle.ReadTriggersStrict(anchor).Rules.FirstOrDefault()?.Note ?? "",
                        "触发规则来自备份");
                    Check.Equal(12, ConfigBundle.ReadFloatingStrict(anchor).Floating?.Preferences.MaxItems ?? -1,
                        "floating 偏好来自备份");
                    ActionGroupFile restoredGroups = ConfigBundle.ReadActionGroupsStrict(anchor);
                    Check.Equal(1, restoredGroups.Groups.Count, "动作组随备份恢复");
                    Check.Equal("截图工具", restoredGroups.Groups[0].Name, "动作组名称来自备份");
                    Check.Equal(2, restoredGroups.Groups[0].ActionIds.Count, "动作组成员顺序来自备份");

                    // 动作目录整份替换
                    string[] actionDirs = Directory.GetDirectories(Path.Combine(dst, "actions"));
                    Check.Equal(5, actionDirs.Length, "动作目录整份替换为备份里的 5 个");
                    Check.False(Directory.Exists(Path.Combine(dst, "actions", "old-action")), "旧动作已移走");
                    foreach (string id in source.ActionIds)
                    {
                        Check.True(File.Exists(Path.Combine(dst, "actions", id, "action.json")),
                            "动作存在：" + id);
                    }
                    Check.True(File.Exists(Path.Combine(dst, "actions", source.ActionIds[0], "files", "tpl.png")),
                        "动作模板图随动作恢复");
                    Check.True(File.Exists(Path.Combine(dst, "actions", source.ActionIds[0], "history",
                            "20260101-000000-000-abcdef12.json")), "动作历史随动作恢复");

                    // 其余域（含此前导入漏掉的 guides / captures / pins）
                    AssertRestoredDomain(dst, "resources", "run.ps1");
                    AssertRestoredDomain(dst, "速记", Path.Combine("分类甲", "笔记.md"));
                    AssertRestoredDomain(dst, "guides", Path.Combine("guide1", "guide.json"));
                    AssertRestoredDomain(dst, "staging", Path.Combine("draft1", "program.json"));
                    AssertRestoredDomain(dst, "state", "values.json");
                    AssertRestoredDomain(dst, "subactions", "sub1.json");
                    AssertRestoredDomain(dst, "captures", Path.Combine("assets", "cap1.png"));
                    AssertRestoredDomain(dst, "pins", Path.Combine("assets", "pin1.png"));
                    AssertRestoredDomain(dst, "icons", "rocket-0123456789abcdef.png");

                    // AI 接入 / 本地接口：偏好恢复，本机令牌保留（备份令牌不覆盖），本地知识包 / 审计保留
                    AiSettings aiRestored = AiSettings.LoadStrict();
                    Check.True(aiRestored.Enabled && aiRestored.AllowRealRun && aiRestored.Port == 18999,
                        "AI 接入偏好（Enabled / AllowRealRun / Port）来自备份");
                    Check.Equal("lt_" + new string('c', 64), aiRestored.Token, "导入保留本机 AI 令牌");
                    Check.True(aiRestored.LastError == null, "导入不恢复 AI 最近错误");
                    Check.Equal("local knowledge", File.ReadAllText(Path.Combine(dst, "ai", "knowledge", "local.md")),
                        "导入保留本机 AI 知识包");
                    Check.Equal("local audit", File.ReadAllText(Path.Combine(dst, "ai", "audit.log")),
                        "导入保留本机 AI 审计");
                    Check.False(File.Exists(Path.Combine(dst, "ai", "knowledge", "rules.md")),
                        "备份里的 AI 知识包不导入");
                    ApiSettings apiRestored = ApiSettings.LoadStrict();
                    Check.True(apiRestored.Enabled && apiRestored.AllowExec && apiRestored.Port == 18998,
                        "本地接口偏好（Enabled / AllowExec / Port）来自备份");
                    Check.Equal("la_" + new string('d', 64), apiRestored.Token, "导入保留本机本地接口令牌");
                    Check.True(apiRestored.LastError == null, "导入不恢复本地接口最近错误");
                    Check.Equal("local audit", File.ReadAllText(Path.Combine(dst, "api", "audit.jsonl")),
                        "导入保留本机本地接口审计");

                    Check.False(File.Exists(Path.Combine(dst, "resources", "OLD.txt")),
                        "旧资源目录内容被整体替换");
                    Check.False(Directory.Exists(Path.Combine(dst, "guides", "old-guide")),
                        "旧指南目录内容被整体替换");
                    Check.False(Directory.Exists(Path.Combine(dst, "captures", "old")),
                        "旧采集历史内容被整体替换");
                    Check.False(Directory.Exists(Path.Combine(dst, "pins", "old")),
                        "旧贴图历史内容被整体替换");

                    // 本机当前链路令牌不被备份里的旧令牌顶掉
                    Check.Equal(new string('b', 32), File.ReadAllText(Path.Combine(dst, "state", "worker.token")).Trim(),
                        "导入保留本机当前 worker.token");

                    // 旧数据统一归组到 backups/import/<时间戳-短id>/<域文件夹>，数据根不再散落 .bak-*
                    string[] bakDomains =
                    {
                        "configs", "ai", "api", "actions", "resources", "速记", "guides", "staging", "state",
                        "subactions", "captures", "pins", "icons",
                    };
                    Check.True(result.BackupGroup.Length > 0, "导入结果带导入备份组名");
                    string groupDir = Path.Combine(AppPaths.ImportBackupsDir, result.BackupGroup);
                    Check.True(Directory.Exists(groupDir), "旧数据统一归组到 backups/import/<组>/");
                    Check.Equal(0, Directory.GetDirectories(dst, "*.bak-*").Length, "数据根不再散落旧 .bak-* 目录");
                    foreach (string bakPrefix in bakDomains)
                    {
                        Check.True(Directory.Exists(Path.Combine(groupDir, bakPrefix)),
                            $"{bakPrefix} 旧目录已归进同一导入备份组");
                    }
                    Check.True(File.Exists(Path.Combine(groupDir, "configs", "panel.json")),
                        "配置备份组里有旧 panel.json");
                    Check.True(File.Exists(Path.Combine(groupDir, "actions", "old-action", "action.json")),
                        "动作备份组里有旧动作");
                    Check.True(File.Exists(Path.Combine(groupDir, "resources", "OLD.txt")),
                        "资源备份组里有旧资源");

                    // 管理列表摘要：时间 / 来源 / 包含域 / 大小 / 文件数
                    List<BackupService.ImportBackupInfo> listed = BackupService.ListImportBackups();
                    Check.Equal(1, listed.Count, "导入后管理列表列出 1 组");
                    Check.Equal(result.BackupGroup, listed[0].Name, "列表组名与导入结果一致");
                    Check.Equal("full.ltbak", listed[0].SourceName, "列表记录来源备份文件名");
                    Check.True(listed[0].CreatedAt > DateTime.Now.AddMinutes(-10), "列表解析出导入时间");
                    Check.True(listed[0].SizeBytes > 0 && listed[0].FileCount > 0, "列表统计大小与文件数");
                    foreach (string domain in bakDomains)
                        Check.True(listed[0].Domains.Contains(domain), $"列表摘要包含域：{domain}");
                    Check.Contains(listed[0].DomainsText, "配置", "域摘要显示中文名称");
                    Check.Contains(listed[0].DomainsText, "AI 接入配置", "域摘要显示 AI 接入中文名");
                    Check.Contains(listed[0].DomainsText, "本地接口配置", "域摘要显示本地接口中文名");

                    // 导入备份位于 backups/ 下，再次导出不得把它们打回 .ltbak
                    string afterArchive = Path.Combine(root, "after-import.ltbak");
                    BackupService.Export(afterArchive, BackupSelection.All);
                    using (ZipArchive afterZip = ZipFile.OpenRead(afterArchive))
                    {
                        Check.True(afterZip.Entries.All(e =>
                                !e.FullName.StartsWith("backups/", StringComparison.OrdinalIgnoreCase)
                                && !e.FullName.Contains(result.BackupGroup, StringComparison.OrdinalIgnoreCase)),
                            "再次导出不包含 backups/import 导入备份");
                    }
                }
                finally
                {
                    BackupService.Cleanup(preview);
                }
                Check.False(Directory.Exists(preview.StagingDir), "导入后临时预检目录已清理");
                Check.Equal(0, Directory.GetDirectories(dst, "*.bak-*").Length, "没有遗留 .bak-* 目录");
                Check.Equal(0, Directory.GetDirectories(dst, "*.import-*").Length, "没有遗留 .import-* 临时目录");
            }
        }
        finally
        {
            Cleanup(root);
        }
    }

    private static void ImportRollback()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-backup-selftest", Guid.NewGuid().ToString("N")[..8]);
        string src = Path.Combine(root, "src");
        string dst = Path.Combine(root, "dst");
        string archive = Path.Combine(root, "full.ltbak");
        try
        {
            using (AppPaths.UseDataRootForTests(src))
            {
                BuildSource(src);
                BackupService.Export(archive, BackupSelection.All);
            }

            using (AppPaths.UseDataRootForTests(dst))
            {
                // 用同名文件挡住 pins 目录的换入，让前面几个域已经换入后在这里失败
                BuildOldTarget(dst, blockPins: true);
                string anchor = Path.Combine(dst, "LTools.json");
                string oldPanel = File.ReadAllText(ConfigBundle.PanelPath(anchor));
                string oldSettings = File.ReadAllText(ConfigBundle.SettingsPath(anchor));
                string oldAction = File.ReadAllText(Path.Combine(dst, "actions", "old-action", "action.json"));
                string oldResource = File.ReadAllText(Path.Combine(dst, "resources", "OLD.txt"));
                string oldNote = File.ReadAllText(Path.Combine(dst, "速记", "OLD.md"));
                string oldGuide = File.ReadAllText(Path.Combine(dst, "guides", "old-guide", "old.txt"));
                string oldCapture = File.ReadAllText(Path.Combine(dst, "captures", "old", "old.txt"));
                string oldSub = File.ReadAllText(Path.Combine(dst, "state", "old.txt"));
                string oldAi = File.ReadAllText(Path.Combine(dst, "ai", "mcp.json"));
                string oldApi = File.ReadAllText(Path.Combine(dst, "api", "api.json"));
                string oldAiKnowledge = File.ReadAllText(Path.Combine(dst, "ai", "knowledge", "local.md"));
                string oldApiAudit = File.ReadAllText(Path.Combine(dst, "api", "audit.jsonl"));

                BackupService.ImportPreview preview = BackupService.Inspect(archive);
                try
                {
                    InvalidOperationException ex = Check.Throws<InvalidOperationException>(
                        () => BackupService.Import(preview), "目标被同名文件挡住时导入失败");
                    Check.Contains(ex.Message, "已回滚", "失败提示说明已回滚");
                    Check.Contains(ex.Message, "pins", "失败提示带出出错域");
                }
                finally
                {
                    BackupService.Cleanup(preview);
                }

                Check.Equal(oldPanel, File.ReadAllText(ConfigBundle.PanelPath(anchor)), "configs 已回滚");
                Check.Equal(oldSettings, File.ReadAllText(ConfigBundle.SettingsPath(anchor)), "settings 已回滚");
                Check.Equal(oldAction, File.ReadAllText(Path.Combine(dst, "actions", "old-action", "action.json")),
                    "actions 已回滚");
                Check.Equal(oldResource, File.ReadAllText(Path.Combine(dst, "resources", "OLD.txt")),
                    "resources 已回滚");
                Check.Equal(oldNote, File.ReadAllText(Path.Combine(dst, "速记", "OLD.md")), "速记已回滚");
                Check.Equal(oldGuide, File.ReadAllText(Path.Combine(dst, "guides", "old-guide", "old.txt")),
                    "guides 已回滚");
                Check.Equal(oldCapture, File.ReadAllText(Path.Combine(dst, "captures", "old", "old.txt")),
                    "captures 已回滚");
                Check.Equal(oldSub, File.ReadAllText(Path.Combine(dst, "state", "old.txt")), "state 已回滚");
                Check.Equal(oldAi, File.ReadAllText(Path.Combine(dst, "ai", "mcp.json")), "ai 偏好已回滚");
                Check.Equal(oldApi, File.ReadAllText(Path.Combine(dst, "api", "api.json")), "api 偏好已回滚");
                Check.Equal(oldAiKnowledge, File.ReadAllText(Path.Combine(dst, "ai", "knowledge", "local.md")),
                    "ai 本地知识包已回滚");
                Check.Equal(oldApiAudit, File.ReadAllText(Path.Combine(dst, "api", "audit.jsonl")),
                    "api 本地审计已回滚");
                Check.Equal(0, Directory.GetDirectories(dst, "*.import-*").Length, "失败后没有遗留 .import-* 目录");
                Check.Equal(0, Directory.GetDirectories(dst, "*.bak-*").Length, "回滚后没有残留 .bak-* 目录");
                string importRoot = AppPaths.ImportBackupsDir;
                Check.True(!Directory.Exists(importRoot) || Directory.GetDirectories(importRoot).Length == 0,
                    "回滚后没有残留导入备份组");
                Check.True(File.Exists(Path.Combine(dst, "pins")), "挡住导入的 pins 文件保持原样");
            }
        }
        finally
        {
            Cleanup(root);
        }
    }

    private static void InspectRejectsIncomplete()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-backup-selftest", Guid.NewGuid().ToString("N")[..8]);
        string src = Path.Combine(root, "src");
        string archive = Path.Combine(root, "full.ltbak");
        string broken = Path.Combine(root, "missing-panel.ltbak");
        try
        {
            using (AppPaths.UseDataRootForTests(src))
            {
                BuildSource(src);
                BackupService.Export(archive, BackupSelection.All);
            }

            using (ZipArchive from = ZipFile.OpenRead(archive))
            using (ZipArchive to = ZipFile.Open(broken, ZipArchiveMode.Create))
            {
                foreach (ZipArchiveEntry entry in from.Entries)
                {
                    if (string.Equals(entry.FullName, "configs/panel.json", StringComparison.OrdinalIgnoreCase))
                        continue;
                    ZipArchiveEntry copy = to.CreateEntry(entry.FullName);
                    using Stream input = entry.Open();
                    using Stream output = copy.Open();
                    input.CopyTo(output);
                }
            }

            InvalidDataException ex = Check.Throws<InvalidDataException>(
                () => BackupService.Inspect(broken), "缺少 configs/panel.json 的 v2 备份被拒绝");
            Check.Contains(ex.Message, "配置与动作", "拒绝原因写明配置与动作项");
            Check.Contains(ex.Message, "panel.json", "拒绝原因列出缺少的域文件名");

            // v2 备份缺 actiongroups.json 同样按「声明项缺文件」拒绝并列出文件名。
            string legacy = Path.Combine(root, "missing-actiongroups.ltbak");
            using (ZipArchive from = ZipFile.OpenRead(archive))
            using (ZipArchive to = ZipFile.Open(legacy, ZipArchiveMode.Create))
            {
                foreach (ZipArchiveEntry entry in from.Entries)
                {
                    if (string.Equals(entry.FullName, "configs/actiongroups.json", StringComparison.OrdinalIgnoreCase))
                        continue;
                    ZipArchiveEntry copy = to.CreateEntry(entry.FullName);
                    using Stream input = entry.Open();
                    using Stream output = copy.Open();
                    input.CopyTo(output);
                }
            }
            InvalidDataException legacyEx = Check.Throws<InvalidDataException>(
                () => BackupService.Inspect(legacy), "缺少 configs/actiongroups.json 的备份被拒绝");
            Check.Contains(legacyEx.Message, "actiongroups.json", "拒绝提示列出 actiongroups.json");

            // v1 旧备份（无 items、只有 includes）明确拒绝，提示用新版重新导出。
            string v1 = Path.Combine(root, "v1.ltbak");
            using (ZipArchive from = ZipFile.OpenRead(archive))
            using (ZipArchive to = ZipFile.Open(v1, ZipArchiveMode.Create))
            {
                foreach (ZipArchiveEntry entry in from.Entries)
                {
                    if (string.Equals(entry.FullName, "manifest.json", StringComparison.OrdinalIgnoreCase)) continue;
                    ZipArchiveEntry copy = to.CreateEntry(entry.FullName);
                    using Stream input = entry.Open();
                    using Stream output = copy.Open();
                    input.CopyTo(output);
                }
                WriteZipText(to, "manifest.json",
                    "{\"format\":\"ltools-backup\",\"formatVersion\":1,\"appVersion\":\"2.6.91\"," +
                    "\"createdAt\":\"2026-01-01T00:00:00\",\"includes\":[\"config\",\"actions\"]}");
            }
            InvalidDataException v1Ex = Check.Throws<InvalidDataException>(
                () => BackupService.Inspect(v1), "v1 旧备份被明确拒绝");
            Check.Contains(v1Ex.Message, "过旧", "v1 拒绝提示说明格式过旧");
            Check.Contains(v1Ex.Message, "重新导出", "v1 拒绝提示要求用新版重新导出");
        }
        finally
        {
            Cleanup(root);
        }
    }

    private static void ImportBackupLayoutAndPrune()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-backup-selftest", Guid.NewGuid().ToString("N")[..8]);
        try
        {
            using (AppPaths.UseDataRootForTests(root))
            {
                // 旧版散落目录保留原样：不迁移、不进列表、不自动清理
                string legacyConfig = Path.Combine(root, "configs.bak-20250101-000000");
                string legacyActions = Path.Combine(root, "actions.bak-20250101-000000");
                WriteText(Path.Combine(legacyConfig, "panel.json"), "legacy");
                WriteText(Path.Combine(legacyActions, "old-action.json"), "legacy");

                string[] names =
                {
                    "20260101-000000-aaaa", "20260102-000000-bbbb",
                    "20260103-000000-cccc", "20260104-000000-dddd",
                };
                foreach (string name in names)
                {
                    WriteText(Path.Combine(root, "backups", "import", name, "configs", "settings.json"), name);
                    WriteText(Path.Combine(root, "backups", "import", name, "速记", "note.md"), "note");
                }
                WriteText(Path.Combine(root, "backups", "import", "readme.txt"), "stray file");
                WriteText(Path.Combine(root, "backups", "import", names[3], "info.json"),
                    "{\"createdAt\":\"2026-01-04T12:00:00\",\"source\":\"manual.ltbak\"}");

                List<BackupService.ImportBackupInfo> listed = BackupService.ListImportBackups();
                Check.Equal(4, listed.Count, "列表只列 backups/import 下的组目录");
                Check.Equal(names[3], listed[0].Name, "最新导入备份排在最前");
                Check.Equal("manual.ltbak", listed[0].SourceName, "读到导入备份来源说明");
                Check.True(listed[0].Domains.Contains("configs") && listed[0].Domains.Contains("速记"),
                    "摘要列出组内包含的域目录");
                Check.Equal("配置、速记", listed[0].DomainsText, "域摘要转换成中文名称");
                Check.Equal(2, listed[0].FileCount, "文件数统计不包含 info.json");
                Check.True(listed[0].SizeBytes > 0, "大小统计大于 0");
                Check.Equal(new DateTime(2026, 1, 4, 0, 0, 0), listed[0].CreatedAt, "时间从组目录名解析");

                int removed = BackupService.PruneOldBackups(3);
                Check.Equal(1, removed, "裁剪只删除超出保留数的旧组");
                Check.False(Directory.Exists(Path.Combine(root, "backups", "import", names[0])), "最旧一组被清理");
                Check.True(Directory.Exists(Path.Combine(root, "backups", "import", names[1]))
                           && Directory.Exists(Path.Combine(root, "backups", "import", names[2]))
                           && Directory.Exists(Path.Combine(root, "backups", "import", names[3])),
                    "最近 3 组保留");
                Check.True(Directory.Exists(legacyConfig) && Directory.Exists(legacyActions),
                    "旧散落 .bak-* 不迁移也不自动删除");
                Check.Equal(3, BackupService.ListImportBackups().Count, "裁剪后列表剩 3 组");
            }
        }
        finally
        {
            Cleanup(root);
        }
    }

    private static void ImportBackupDeleteAndValidation()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-backup-selftest", Guid.NewGuid().ToString("N")[..8]);
        try
        {
            using (AppPaths.UseDataRootForTests(root))
            {
                string importRoot = AppPaths.ImportBackupsDir;
                string sentinelDir = Path.Combine(root, "configs");
                WriteText(Path.Combine(sentinelDir, "keep.json"), "sentinel");
                string groupA = Path.Combine(importRoot, "20260101-000000-aaaa");
                string groupB = Path.Combine(importRoot, "20260102-000000-bbbb");
                WriteText(Path.Combine(groupA, "configs", "a.json"), "a");
                WriteText(Path.Combine(groupB, "actions", "b.json"), "b");

                foreach (string bad in new[]
                         {
                             "", " ", ".", "..", "../configs", "..\\configs", "sub/../../configs",
                             "configs/x", "C:\\Windows", "a:b", "group.", " group", "group ",
                         })
                {
                    Check.False(BackupService.TryResolveImportBackupPath(bad, out _), $"非法备份名被拒绝：{bad}");
                    bool deleted = BackupService.DeleteImportBackup(bad, out string? badError);
                    Check.False(deleted, $"非法备份名不能删除：{bad}");
                    Check.True(!string.IsNullOrEmpty(badError), $"非法备份名返回失败说明：{bad}");
                }

                Check.True(BackupService.TryResolveImportBackupPath("20260101-000000-aaaa", out string resolved),
                    "合法组名可解析");
                Check.Equal(Path.GetFullPath(groupA), resolved, "解析到统一根内对应组路径");
                Check.True(File.Exists(Path.Combine(sentinelDir, "keep.json")), "越界尝试未动根外目录");

                // 被占用时删除失败但不抛异常，给出原因且组保留
                string lockedFile = Path.Combine(groupA, "configs", "a.json");
                using (var lockStream = new FileStream(lockedFile, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    bool deleted = BackupService.DeleteImportBackup("20260101-000000-aaaa", out string? error);
                    Check.False(deleted, "被占用时删除返回失败而不抛异常");
                    Check.True(!string.IsNullOrEmpty(error), "被占用时给出失败原因");
                    Check.True(Directory.Exists(groupA), "删除失败后备份组保留");
                }

                Check.True(BackupService.DeleteImportBackup("20260101-000000-aaaa", out string? error2),
                    "解除占用后可删除：" + error2);
                Check.False(Directory.Exists(groupA), "单个导入备份已删除");
                Check.Equal(1, BackupService.ListImportBackups().Count, "删除后列表只剩 1 组");
                Check.False(BackupService.DeleteImportBackup("20260101-000000-aaaa", out string? missingError),
                    "重复删除不存在的组返回失败");
                Check.True(!string.IsNullOrEmpty(missingError), "删除不存在的组给出提示");

                WriteText(Path.Combine(importRoot, "20260103-000000-cccc", "state", "c.json"), "c");
                int deletedCount = BackupService.DeleteAllImportBackups(out List<string> failures);
                Check.Equal(2, deletedCount, "清空全部导入备份删除剩余 2 组");
                Check.Equal(0, failures.Count, "清空无失败项");
                Check.Equal(0, BackupService.ListImportBackups().Count, "清空后列表为空");
                Check.True(File.Exists(Path.Combine(sentinelDir, "keep.json")), "清空只删备份组，不动数据根其它目录");
                Check.False(Directory.Exists(importRoot), "清空后空的 backups/import 一并清理");
            }
        }
        finally
        {
            Cleanup(root);
        }
    }

    private static void ReloadReasonFull()
    {
        Check.True(ConfigStore.IsFullReload(null), "null 视为整份重读");
        Check.True(ConfigStore.IsFullReload(ConfigStore.ReloadReason), "reload 视为整份重读");
        Check.False(ConfigStore.IsFullReload("ui.json"), "单域文件名不当作整份重读");
    }

    private static void AiApiPreferencesBackup()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-backup-selftest", Guid.NewGuid().ToString("N")[..8]);
        string src = Path.Combine(root, "src");
        string dst = Path.Combine(root, "dst");
        string archive = Path.Combine(root, "full.ltbak");
        try
        {
            using (AppPaths.UseDataRootForTests(src))
            {
                BuildSource(src);
                BackupService.Export(archive, BackupSelection.Of(BackupCatalog.Ai, BackupCatalog.Api));
            }

            // 坏包：清单声明了 ai 但缺 ai/mcp.json，或偏好 JSON 损坏，都在预检拒绝
            string missingAi = Path.Combine(root, "missing-ai.ltbak");
            RewriteArchive(archive, missingAi, skipEntry: "ai/mcp.json");
            InvalidDataException missingEx = Check.Throws<InvalidDataException>(
                () => BackupService.Inspect(missingAi), "缺少 ai/mcp.json 的备份在预检被拒绝");
            Check.Contains(missingEx.Message, "ai", "缺文件提示指出域");

            string brokenAi = Path.Combine(root, "broken-ai.ltbak");
            RewriteArchive(archive, brokenAi, replaceEntry: "ai/mcp.json", replacement: "{not-json");
            InvalidDataException brokenEx = Check.Throws<InvalidDataException>(
                () => BackupService.Inspect(brokenAi), "ai/mcp.json 损坏的备份在预检被拒绝");
            Check.Contains(brokenEx.Message, "无法解析", "坏文件拒绝原因写明无法解析");

            // 全新数据根：没有旧 ai/api 文件时生成新令牌，且不把本机状态文件（知识包 / 审计）带过来
            Directory.CreateDirectory(dst);
            using (AppPaths.UseDataRootForTests(dst))
            {
                BackupService.ImportPreview preview = BackupService.Inspect(archive);
                try
                {
                    BackupService.ImportResult result = BackupService.Import(preview);
                    Check.True(result.Domains.Contains("ai") && result.Domains.Contains("api"),
                        "导入结果列出 ai / api 域");
                }
                finally
                {
                    BackupService.Cleanup(preview);
                }

                AiSettings ai = AiSettings.LoadStrict();
                Check.True(ai.Enabled && ai.AllowRealRun && ai.Port == 18999,
                    "全新数据根恢复 AI 接入偏好");
                Check.True(ai.Token.StartsWith("lt_", StringComparison.Ordinal) && ai.Token.Length > 10,
                    "全新数据根生成 AI 令牌");
                Check.False(ai.Token.Contains(new string('a', 64), StringComparison.Ordinal),
                    "不把备份里的 AI 令牌拷到新数据根");
                ApiSettings api = ApiSettings.LoadStrict();
                Check.True(api.Enabled && api.AllowExec && api.Port == 18998,
                    "全新数据根恢复本地接口偏好");
                Check.True(api.Token.StartsWith("la_", StringComparison.Ordinal) && api.Token.Length > 10,
                    "全新数据根生成本地接口令牌");
                Check.False(api.Token.Contains(new string('b', 64), StringComparison.Ordinal),
                    "不把备份里的本地接口令牌拷到新数据根");
                Check.False(File.Exists(Path.Combine(dst, "ai", "knowledge", "rules.md")),
                    "AI 知识包不进备份也不导入");
                Check.False(File.Exists(Path.Combine(dst, "ai", "audit.log")),
                    "AI 审计不进备份也不导入");
                Check.False(File.Exists(Path.Combine(dst, "api", "audit.jsonl")),
                    "本地接口审计不进备份也不导入");
            }
        }
        finally
        {
            Cleanup(root);
        }
    }

    private static void ImportInvalidatesDataCaches()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-backup-selftest", Guid.NewGuid().ToString("N")[..8]);
        string src = Path.Combine(root, "src");
        string dst = Path.Combine(root, "dst");
        string archive = Path.Combine(root, "full.ltbak");
        try
        {
            using (AppPaths.UseDataRootForTests(src))
            {
                BuildSource(src);
                WriteText(Path.Combine(src, "state", "values.json"), "{\"k\":\"imported\"}");
                WriteText(Path.Combine(src, "state", "action-params.json"),
                    "{\"act-cache\":{\"x\":\"imported\"}}");
                BackupService.Export(archive, BackupSelection.All);
            }

            // JsonlHistory 直接换文件后 Invalidate 应重新读盘
            string histPath = Path.Combine(root, "history.jsonl");
            File.WriteAllLines(histPath, new[] { "\"old-record\"" }, new UTF8Encoding(false));
            var history = new JsonlHistory<string>(histPath, 10, "Test", "测试历史");
            Check.Equal("old-record", history.Load().FirstOrDefault(), "JsonlHistory 首次读盘");
            File.WriteAllLines(histPath, new[] { "\"imported-record\"" }, new UTF8Encoding(false));
            history.Invalidate();
            Check.Equal("imported-record", history.Load().FirstOrDefault(), "JsonlHistory.Invalidate 后重读新文件");

            ActionStateStore.Invalidate();
            ActionParamMemory.Invalidate();
            using (AppPaths.UseDataRootForTests(dst))
            {
                BuildOldTarget(dst, blockPins: false);
                WriteText(Path.Combine(dst, "state", "values.json"), "{\"k\":\"old\"}");
                WriteText(Path.Combine(dst, "state", "action-params.json"),
                    "{\"act-cache\":{\"x\":\"old\"}}");

                Check.True(ActionStateStore.TryGet("k", out Value oldState),
                    "导入前读取旧跨动作状态");
                Check.Equal("old", oldState.AsText(), "导入前缓存是旧跨动作状态");
                Check.Equal("old", ActionParamMemory.For("act-cache")["x"].AsText(),
                    "导入前缓存是旧参数记忆");

                BackupService.ImportPreview preview = BackupService.Inspect(archive);
                try
                {
                    BackupService.Import(preview);
                }
                finally
                {
                    BackupService.Cleanup(preview);
                }

                Check.True(ActionStateStore.TryGet("k", out Value newState),
                    "导入后读取跨动作状态");
                Check.Equal("imported", newState.AsText(), "导入后缓存作废，读到备份里的跨动作状态");
                Check.Equal("imported", ActionParamMemory.For("act-cache")["x"].AsText(),
                    "导入后缓存作废，读到备份里的参数记忆");
            }
        }
        finally
        {
            Cleanup(root);
        }
    }

    // ============ 夹具 ============

    private sealed record SourceFixture(List<string> ActionIds);

    private static SourceFixture BuildSource(string root)
    {
        string anchor = Path.Combine(root, "LTools.json");
        Directory.CreateDirectory(Path.Combine(root, "configs"));

        SettingsStore.Modify(anchor, s =>
        {
            s.ShowRunIndicator = false;
            s.Logging.Enabled = false;
            s.Screenshot.DelaySeconds = 9;
        });
        UiStore.Modify(anchor, u =>
        {
            u.LastNavPage = "general";
            u.QuickNoteTopmost = true;
            u.QuickNoteCategory = "导入分类";
        });
        HotkeyStore.Modify(anchor, h =>
        {
            h.SeedVersion = 77;
            h.Groups.Add(new HotkeyGroup { Id = "hk-import", Name = "导入预设组" });
        });
        FloatingStore.Modify(anchor, f =>
        {
            f.Floating ??= new FloatingConfig();
            f.Floating.Preferences.MaxItems = 12;
            f.Floating.Preferences.MiddleClickClose = false;
        });
        MacroFileStore.Modify(anchor, m =>
        {
            m.Macros.DefaultSpeed = 2.5;
            m.Macros.Loops = 3;
        });
        TriggerStore.Modify(anchor, t =>
        {
            t.Enabled = true;
            t.Rules.Add(new TriggerRule
            {
                Id = "tr-import", Note = "导入触发", ActionRef = "placeholder", EventType = "test.event",
            });
        });
        ActionGroupStore.Modify(anchor, g =>
        {
            g.Groups.Add(new ActionGroupDto
            {
                Id = IdFactory.NewId(),
                Name = "截图工具",
                Description = "备份动作组",
                ActionIds = new List<string>(),
                CreatedAt = "2026-01-01T00:00:00",
                UpdatedAt = "2026-01-01T00:00:00",
            });
        });

        var actions = new List<ActionDto>();
        var actionIds = new List<string>();
        for (int i = 0; i < 5; i++)
        {
            string id = IdFactory.NewId();
            actionIds.Add(id);
            string icon = i == 0 ? "custom:0123456789abcdef" : "app";
            var program = new ActionProgram { Id = id, Name = $"备份动作{i}", Icon = icon };
            program.Steps.Add(Step.Of("flow.set").WithText("name", "x").WithText("value", i.ToString()));
            if (i == 0)
            {
                program.Steps.Add(Step.Of("sub.run").WithText("subAction", "sub1"));
                program.Steps.Add(Step.Of("app").WithText("operation", "runCommand")
                    .WithText("command", "${__resources}\\run.ps1"));
            }
            actions.Add(new ActionDto { Id = id, Name = $"备份动作{i}", Icon = icon, Program = program });
        }
        ActionStore.SaveAll(anchor, actions);
        HotkeyStore.Modify(anchor, h =>
        {
            HotkeyGroup group = h.Groups.First(x => x.Name == "导入预设组");
            group.Bindings.Add(new HotkeyBinding
            {
                Id = "hk-import-1", Chord = "ctrl+alt+k", ActionId = actionIds[0],
            });
        });
        UiStore.Modify(anchor, u =>
        {
            u.TrayMenu = new TrayMenuFile
            {
                Items = { new TrayMenuItemFile { Kind = TrayMenuKinds.Action, Ref = actionIds[0] } },
            };
        });
        string firstId = actionIds[0];
        WriteBytes(Path.Combine(root, "actions", firstId, "files", "tpl.png"), new byte[] { 137, 80, 78, 71 });
        WriteText(Path.Combine(root, "actions", firstId, "history", "20260101-000000-000-abcdef12.json"), "{}");
        WriteText(Path.Combine(root, "actions", firstId, "files", "old.bak-1.txt"), "skip");

        var panel = new PanelConfig { Preferences = new PanelPreferencesDto { Width = 640.5, Height = 700, GlobalRatio = 0.6 } };
        var sceneA = new PanelSceneDto
        {
            Id = "scene-a", Name = "场景甲", Icon = "app", Groups =
            {
                new PanelGroupDto { Id = "group-a1", Name = "开始", Actions = { actionIds[0], actionIds[1] } },
                new PanelGroupDto { Id = "group-a2", Name = "工具", Actions = { actionIds[2] } },
            },
        };
        var sceneB = new PanelSceneDto
        {
            Id = "scene-b", Name = "场景乙", Icon = "app", Groups =
            {
                new PanelGroupDto { Id = "group-b1", Name = "场景乙-分组", Actions = { actionIds[3] } },
            },
        };
        var sceneC = new PanelSceneDto
        {
            Id = "scene-c", Name = "场景丙", Icon = "app", Groups =
            {
                new PanelGroupDto { Id = "group-c1", Name = "开始", Actions = { actionIds[4] } },
            },
        };
        var sceneD = new PanelSceneDto
        {
            Id = "scene-d", Name = "场景丁", Icon = "app", Groups =
            {
                new PanelGroupDto { Id = "group-d1", Name = "开始", Actions = { actionIds[0] } },
            },
        };
        panel.Global.Scenes.AddRange(new[] { sceneA, sceneB, sceneC, sceneD });
        panel.Global.ActiveSceneId = sceneA.Id;
        panel.Context.Common.Add(new PanelGroupDto { Id = "common-1", Name = "通用", Actions = { actionIds[0] } });
        PanelStore.Modify(anchor, p =>
        {
            p.SuperPanel.LongPressThresholdMs = 180;
            p.SuperPanel.LongPressEnabled = false;
            p.SuperPanel.RightDragEnabled = true;
            p.SuperPanel.RightDragThresholdPx = 18;
            p.SuperPanel.MiddleClickEnabled = true;
            p.Panel = panel;
        });
        TriggerStore.Modify(anchor, t => t.Rules[0].ActionRef = actionIds[0]);
        ActionGroupStore.Modify(anchor, g =>
        {
            var first = g.Groups.First(x => x.Name == "截图工具");
            first.ActionIds.Clear();
            first.ActionIds.Add(actionIds[1]);
            first.ActionIds.Add(actionIds[0]);
        });

        WriteText(Path.Combine(root, "resources", "run.ps1"), "Write-Output backup");
        WriteText(Path.Combine(root, "resources", "skip.bak-1.txt"), "skip");
        WriteText(Path.Combine(root, "速记", "分类甲", "笔记.md"), "# 备份笔记\n正文");
        WriteBytes(Path.Combine(root, "速记", "分类甲", "笔记.files", "图.png"), new byte[] { 1, 2, 3 });
        WriteText(Path.Combine(root, "guides", "guide1", "guide.json"),
            "{\"version\":1,\"id\":\"guide1\",\"title\":\"指南\",\"createdAt\":\"2026-01-01T00:00:00\",\"durationMs\":0," +
            "\"steps\":[{\"index\":1,\"atMs\":0,\"kind\":\"click\",\"image\":\"images/001.png\",\"text\":\"\"}]}");
        WriteBytes(Path.Combine(root, "guides", "guide1", "images", "001.png"), new byte[] { 9, 8, 7 });

        var draftProgram = new ActionProgram { Id = "draft1", Name = "草稿", Icon = "custom:0123456789abcdef" };
        draftProgram.Steps.Add(Step.Of("sub.run").WithText("subAction", "sub1"));
        WriteText(Path.Combine(root, "staging", "draft1", "program.json"),
            JsonSerializer.Serialize(draftProgram, DraftStore.Json));

        WriteText(Path.Combine(root, "state", "values.json"), "{\"k\":\"v\"}");
        WriteText(Path.Combine(root, "state", "action-params.json"), "{\"act-cache\":{\"x\":\"v\"}}");
        WriteText(Path.Combine(root, "state", "worker.token"), new string('a', 32));
        WriteText(Path.Combine(root, "subactions", "sub1.json"),
            "{\"id\":\"sub1\",\"name\":\"子动作\",\"icon\":\"custom:0123456789abcdef\",\"description\":\"\",\"variables\":[],\"steps\":[]}");
        WriteText(Path.Combine(root, "subactions", "sub1", "files", "x.txt"), "sub");

        WriteText(Path.Combine(root, "captures", "catalog.json"),
            "{\"Items\":[{\"Id\":\"cap1\",\"Kind\":\"shot\",\"Source\":\"test\",\"CreatedAt\":\"2026-01-01T00:00:00\"," +
            "\"Width\":10,\"Height\":10,\"State\":\"done\",\"Text\":\"\",\"Display\":\"displays/cap1.png\"," +
            "\"Cursor\":\"cursor/cap1.png\",\"File\":\"\"},{\"Id\":\"cap2\",\"Kind\":\"record\",\"Source\":\"test\"," +
            "\"CreatedAt\":\"2026-01-02T00:00:00\",\"Width\":10,\"Height\":10,\"State\":\"done\",\"File\":\"records/cap2.mp4\"}]}");
        WriteBytes(Path.Combine(root, "captures", "assets", "cap1.png"), new byte[] { 1, 2, 3, 4 });
        WriteBytes(Path.Combine(root, "captures", "displays", "cap1.png"), new byte[] { 1, 2, 3, 5 });
        WriteBytes(Path.Combine(root, "captures", "cursor", "cap1.png"), new byte[] { 1, 2, 3, 6 });
        WriteBytes(Path.Combine(root, "captures", "records", "cap2.mp4"), new byte[] { 1, 2, 3, 7 });

        WriteText(Path.Combine(root, "pins", "pins.json"),
            "{\"Version\":2,\"Items\":[{\"Id\":\"pin1\",\"Group\":\"默认\",\"Source\":\"screenshot\"," +
            "\"CreatedAt\":\"2026-01-01T00:00:00\",\"Kind\":\"image\"}],\"Stacking\":{}}");
        WriteBytes(Path.Combine(root, "pins", "assets", "pin1.png"), new byte[] { 4, 5, 6 });
        WriteBytes(Path.Combine(root, "pins", "thumbnails", "pin1.png"), new byte[] { 4, 5, 7 });
        WriteBytes(Path.Combine(root, "icons", "rocket-0123456789abcdef.png"), new byte[] { 137, 80, 78, 71 });

        WriteText(Path.Combine(root, "ai", "mcp.json"),
            "{\"enabled\":true,\"port\":18999,\"token\":\"lt_" + new string('a', 64) +
            "\",\"allowRealRun\":true,\"lastError\":\"旧错误\"}");
        WriteText(Path.Combine(root, "ai", "knowledge", "rules.md"), "source knowledge");
        WriteText(Path.Combine(root, "ai", "audit.log"), "source audit");
        WriteText(Path.Combine(root, "ai", "mcp-debug.log"), "source debug");
        WriteText(Path.Combine(root, "api", "api.json"),
            "{\"enabled\":true,\"allowExec\":true,\"port\":18998,\"token\":\"la_" + new string('b', 64) +
            "\",\"lastError\":\"旧错误\"}");
        WriteText(Path.Combine(root, "api", "audit.jsonl"), "source audit");

        return new SourceFixture(actionIds);
    }

    private static void BuildOldTarget(string root, bool blockPins)
    {
        string anchor = Path.Combine(root, "LTools.json");
        Directory.CreateDirectory(Path.Combine(root, "configs"));
        SettingsStore.Modify(anchor, s =>
        {
            s.ShowRunIndicator = true;
            s.Screenshot.DelaySeconds = 3;
        });
        UiStore.Modify(anchor, u => u.LastNavPage = "actions");
        HotkeyStore.Modify(anchor, h => h.SeedVersion = 1);
        FloatingStore.Modify(anchor, f =>
        {
            f.Floating ??= new FloatingConfig();
            f.Floating.Preferences.MaxItems = 5;
        });
        MacroFileStore.Modify(anchor, m => m.Macros.DefaultSpeed = 0.5);
        TriggerStore.Modify(anchor, t => t.Enabled = false);
        ActionGroupStore.Modify(anchor, g => g.Groups.Add(new ActionGroupDto
        {
            Id = "old-group", Name = "旧动作组", ActionIds = { "old-action" },
        }));
        PanelStore.Modify(anchor, p =>
        {
            p.Panel = new PanelConfig
            {
                Global = new PanelAreaDto
                {
                    Scenes =
                    {
                        new PanelSceneDto
                        {
                            Id = "old-scene", Name = "旧场景", Groups =
                            {
                                new PanelGroupDto { Id = "old-group", Name = "旧分组", Actions = { "old-action" } },
                            },
                        },
                    },
                    ActiveSceneId = "old-scene",
                },
            };
        });

        ActionStore.SaveAll(anchor, new List<ActionDto>
        {
            new() { Id = "old-action", Name = "旧动作", Icon = "app",
                Program = new ActionProgram { Id = "old-action", Name = "旧动作", Icon = "app" } },
        });
        WriteText(Path.Combine(root, "actions", "old-action", "files", "old.txt"), "old");

        foreach (string dir in new[]
                 {
                     "resources", "速记", "guides", "staging", "state", "subactions", "captures", "icons",
                 })
        {
            WriteText(Path.Combine(root, dir, "OLD.txt"), "old-" + dir);
        }
        WriteText(Path.Combine(root, "速记", "OLD.md"), "old-note");
        WriteText(Path.Combine(root, "guides", "old-guide", "old.txt"), "old-guide");
        WriteText(Path.Combine(root, "captures", "old", "old.txt"), "old-capture");
        WriteText(Path.Combine(root, "state", "old.txt"), "old-state");
        WriteText(Path.Combine(root, "state", "worker.token"), new string('b', 32));
        WriteText(Path.Combine(root, "ai", "mcp.json"),
            "{\"enabled\":false,\"port\":18766,\"token\":\"lt_" + new string('c', 64) +
            "\",\"allowRealRun\":false}");
        WriteText(Path.Combine(root, "ai", "knowledge", "local.md"), "local knowledge");
        WriteText(Path.Combine(root, "ai", "audit.log"), "local audit");
        WriteText(Path.Combine(root, "api", "api.json"),
            "{\"enabled\":false,\"allowExec\":false,\"port\":18767,\"token\":\"la_" + new string('d', 64) + "\"}");
        WriteText(Path.Combine(root, "api", "audit.jsonl"), "local audit");
        if (blockPins)
            WriteText(Path.Combine(root, "pins"), "blocker");
        else
            WriteText(Path.Combine(root, "pins", "OLD.txt"), "old-pins");
    }

    private static void AssertRestoredDomain(string root, string domain, string relativeFile)
    {
        string path = Path.Combine(root, domain, relativeFile);
        Check.True(File.Exists(path), $"{domain} 已还原（{relativeFile}）");
        Check.True(File.Exists(Path.Combine(root, domain, "OLD.txt")) == false, $"{domain} 旧标记已移除");
    }

    private static void AssertPreferenceKeys(string json, string label, params string[] expectedKeys)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        string[] actual = doc.RootElement.EnumerateObject().Select(p => p.Name).ToArray();
        Check.True(actual.Length == expectedKeys.Length
                   && expectedKeys.All(k => actual.Contains(k, StringComparer.Ordinal)),
            $"{label} 备份 JSON 只含偏好字段：" + string.Join(",", actual));
    }

    private static string ReadZipText(ZipArchive zip, string entryName)
    {
        ZipArchiveEntry entry = zip.GetEntry(entryName)
            ?? throw new InvalidDataException("备份缺少 " + entryName);
        using Stream stream = entry.Open();
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static void RewriteArchive(string source, string dest,
        string? skipEntry = null, string? replaceEntry = null, string? replacement = null)
    {
        using ZipArchive from = ZipFile.OpenRead(source);
        using ZipArchive to = ZipFile.Open(dest, ZipArchiveMode.Create);
        foreach (ZipArchiveEntry entry in from.Entries)
        {
            if (skipEntry != null && string.Equals(entry.FullName, skipEntry, StringComparison.OrdinalIgnoreCase))
                continue;
            ZipArchiveEntry copy = to.CreateEntry(entry.FullName);
            using Stream output = copy.Open();
            if (replaceEntry != null
                && string.Equals(entry.FullName, replaceEntry, StringComparison.OrdinalIgnoreCase))
            {
                byte[] bytes = Encoding.UTF8.GetBytes(replacement ?? "");
                output.Write(bytes, 0, bytes.Length);
                continue;
            }
            using Stream input = entry.Open();
            input.CopyTo(output);
        }
    }

    private static void WriteText(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, new UTF8Encoding(false));
    }

    private static void WriteZipText(ZipArchive zip, string entryName, string text)
    {
        ZipArchiveEntry entry = zip.CreateEntry(entryName);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(text);
    }

    private static void WriteBytes(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }

    private static void Cleanup(string root)
    {
        try { if (Directory.Exists(root)) Directory.Delete(root, true); }
        catch { /* 临时目录清理失败不影响用例 */ }
    }
}
