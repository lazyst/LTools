using System.IO.Compression;
using System.Text;
using LTools.Config;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Storage;
using LTools.Features;

namespace LTools.Core.SelfTest;

/// <summary>完整备份（.ltbak）的导出 / 预检 / 导入往返、全目录覆盖与失败回滚。</summary>
internal static class BackupSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("backup", "完整备份：导出全部域 → 预检 → 导入还原配置/面板/动作/资产并保留当前链路令牌", FullRoundTrip));
        cases.Add(new("backup", "完整备份：导入失败按反序回滚，不留临时目录与半成品", ImportRollback));
        cases.Add(new("backup", "完整备份：配置不完整 / 旧格式坏包在预检被拒绝", InspectRejectsIncomplete));
        cases.Add(new("backup", "配置重读：reload 视为整份重读（含面板）", ReloadReasonFull));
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
                BackupService.Export(archive, includeResources: true, includeNotes: true);
            }

            Check.True(File.Exists(archive), "导出文件已生成");
            using (ZipArchive zip = ZipFile.OpenRead(archive))
            {
                Check.True(zip.GetEntry("manifest.json") != null, "manifest.json 在包内");
                Check.True(zip.GetEntry("configs/panel.json") != null, "包内有 configs/panel.json");
                Check.True(zip.GetEntry($"actions/{source.ActionIds[0]}/action.json") != null, "包内有动作目录");
                Check.True(zip.GetEntry($"actions/{source.ActionIds[0]}/history/20260101-000000-000-abcdef12.json") != null,
                    "包内有动作历史");
                foreach (string entry in new[]
                         {
                             "resources/run.ps1", "速记/分类甲/笔记.md", "guides/guide1/guide.json",
                             "staging/draft1/program.json", "state/values.json", "subactions/sub1.json",
                             "captures/assets/cap1.png", "pins/assets/pin1.png",
                             "icons/rocket-0123456789abcdef.png",
                         })
                {
                    Check.True(zip.GetEntry(entry) != null, "包内包含 " + entry);
                }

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
                    Check.True(preview.IncludeConfig && preview.IncludeActions && preview.IncludeGuides
                               && preview.IncludeCaptures && preview.IncludePins && preview.IncludeIcons,
                        "预检声明全部应还原域");

                    BackupService.ImportResult result = BackupService.Import(preview);
                    Check.Equal(4, result.SceneCount, "导入结果报告 4 个全局场景");
                    Check.Equal(5, result.ActionCount, "导入结果报告 5 个动作");
                    Check.True(result.Timestamp.Length > 0, "导入结果带备份时间戳");

                    // 配置：七个域全部来自备份，未被 %TEMP%\configs 或旧默认顶替
                    Check.True(ConfigBundle.IsFullySplit(anchor), "导入后七个配置域齐全");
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
                    Check.Equal(77, ConfigBundle.ReadHotkeysStrict(anchor).SeedVersion, "hotkeys.SeedVersion 来自备份");
                    Check.True(ConfigBundle.ReadHotkeysStrict(anchor).Groups.Any(g => g.Name == "导入预设组"),
                        "hotkeys 预设组来自备份");
                    Check.Equal(2.5, MacroFileStore.Read(anchor).Macros.DefaultSpeed, "macros.DefaultSpeed 来自备份");
                    Check.True(ConfigBundle.ReadTriggersStrict(anchor).Enabled, "triggers.Enabled 来自备份");
                    Check.Equal("导入触发", ConfigBundle.ReadTriggersStrict(anchor).Rules.FirstOrDefault()?.Note ?? "",
                        "触发规则来自备份");
                    Check.Equal(12, ConfigBundle.ReadFloatingStrict(anchor).Floating?.Preferences.MaxItems ?? -1,
                        "floating 偏好来自备份");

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

                    // 旧数据按域留 .bak-
                    foreach (string bakPrefix in new[]
                             {
                                 "configs", "actions", "resources", "速记", "guides", "staging", "state",
                                 "subactions", "captures", "pins", "icons",
                             })
                    {
                        string[] baks = Directory.GetDirectories(dst, bakPrefix + ".bak-*");
                        Check.Equal(1, baks.Length, $"{bakPrefix} 旧目录已备份为 .bak-*");
                    }
                    Check.True(File.Exists(Path.Combine(dst, "configs.bak-" + result.Timestamp, "panel.json")),
                        "配置备份里有旧 panel.json");
                }
                finally
                {
                    BackupService.Cleanup(preview);
                }
                Check.False(Directory.Exists(preview.StagingDir), "导入后临时预检目录已清理");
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
                BackupService.Export(archive, true, true);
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
                Check.Equal(0, Directory.GetDirectories(dst, "*.import-*").Length, "失败后没有遗留 .import-* 目录");
                Check.Equal(0, Directory.GetDirectories(dst, "*.bak-*").Length, "回滚后没有残留 .bak-* 目录");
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
                BackupService.Export(archive, true, true);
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
                () => BackupService.Inspect(broken), "缺少 configs/panel.json 的备份被拒绝");
            Check.Contains(ex.Message, "配置不完整", "拒绝原因写明配置不完整");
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

        var actions = new List<ActionDto>();
        var actionIds = new List<string>();
        for (int i = 0; i < 5; i++)
        {
            string id = IdFactory.NewId();
            actionIds.Add(id);
            var program = new ActionProgram { Id = id, Name = $"备份动作{i}", Icon = "app" };
            program.Steps.Add(Step.Of("flow.set").WithText("name", "x").WithText("value", i.ToString()));
            actions.Add(new ActionDto { Id = id, Name = $"备份动作{i}", Icon = "app", Program = program });
        }
        ActionStore.SaveAll(anchor, actions);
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
            p.Panel = panel;
        });
        TriggerStore.Modify(anchor, t => t.Rules[0].ActionRef = actionIds[0]);

        WriteText(Path.Combine(root, "resources", "run.ps1"), "Write-Output backup");
        WriteText(Path.Combine(root, "resources", "skip.bak-1.txt"), "skip");
        WriteText(Path.Combine(root, "速记", "分类甲", "笔记.md"), "# 备份笔记\n正文");
        WriteBytes(Path.Combine(root, "速记", "分类甲", "笔记.files", "图.png"), new byte[] { 1, 2, 3 });
        WriteText(Path.Combine(root, "guides", "guide1", "guide.json"), "{\"id\":\"guide1\",\"title\":\"指南\"}");
        WriteBytes(Path.Combine(root, "guides", "guide1", "images", "001.png"), new byte[] { 9, 8, 7 });
        WriteText(Path.Combine(root, "staging", "draft1", "program.json"), "{\"name\":\"草稿\"}");
        WriteText(Path.Combine(root, "state", "values.json"), "{\"k\":\"v\"}");
        WriteText(Path.Combine(root, "state", "worker.token"), new string('a', 32));
        WriteText(Path.Combine(root, "subactions", "sub1.json"), "{\"Id\":\"sub1\",\"Name\":\"子动作\"}");
        WriteText(Path.Combine(root, "subactions", "sub1", "files", "x.txt"), "sub");
        WriteText(Path.Combine(root, "captures", "catalog.json"), "[]");
        WriteBytes(Path.Combine(root, "captures", "assets", "cap1.png"), new byte[] { 1, 2, 3, 4 });
        WriteText(Path.Combine(root, "pins", "pins.json"), "{\"Records\":[]}");
        WriteBytes(Path.Combine(root, "pins", "assets", "pin1.png"), new byte[] { 4, 5, 6 });
        WriteBytes(Path.Combine(root, "icons", "rocket-0123456789abcdef.png"), new byte[] { 137, 80, 78, 71 });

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

    private static void WriteText(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, new UTF8Encoding(false));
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
