using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LTools.Config;
using LTools.Core.Actions;
using LTools.Core.Share;
using LTools.Features;
using LTools.Views;

namespace BackupSmoke;

/// <summary>
/// 完整备份导入的真窗口 / 真进程冒烟：
/// 父进程（宿主）打开真设置窗与真超级面板，导入后走生产刷新路径；子进程（主执行器）先持旧配置，
/// 收到 reload 后重读并再保存一次面板，验证内存与磁盘都不会被旧默认覆盖。
/// </summary>
internal static class Program
{
    private const BindingFlags Any =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    private static readonly Assembly Lt = typeof(PanelConfig).Assembly;
    private static readonly JsonSerializerOptions JsonOpt = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
    private static readonly JsonSerializerOptions JsonReadOpt = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private const string OldToken = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    private const string OldAiToken = "lt_cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc";
    private const string OldApiToken = "la_dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd";
    private const string SourceAiToken = "lt_aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string SourceApiToken = "la_bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    private const string OldActionId = "01b3k7m9p2q4r6s8t0v2w4x6y8";
    private const string OldSceneId = "01c5m7p9q2r4s6t8v0w2x4y6z9";
    private const string OldGroupId = "01d7p9q2r4s6t8v0w2x4y6z8b4";

    private static int _pass, _fail;
    private static string _outDir = "";

    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args.Length >= 5 && args[0] == "child-main")
            return RunChildMain(args[1], args[2], args[3], args[4]);

        string? externalBackup = null;
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i] == "--backup") externalBackup = args[i + 1];

        string runRoot = Path.Combine(Path.GetTempPath(), "opencode", "backup-smoke",
            "run-" + Guid.NewGuid().ToString("N")[..8]);
        _outDir = Path.Combine(Path.GetTempPath(), "opencode", "backup-smoke", "out");
        Directory.CreateDirectory(_outDir);

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/LTools;component/Themes/Modern.xaml", UriKind.Absolute),
        });

        try
        {
            if (externalBackup != null)
                RunScenario(externalBackup, runRoot, external: true);
            else
                RunSynthetic(runRoot);
        }
        catch (Exception ex)
        {
            Check("冒烟未抛异常", false, ex.ToString());
        }
        finally
        {
            try { CallStatic(Lt.GetType("LTools.Features.SuperPanel", true)!, "Close"); } catch { }
            foreach (Window w in Application.Current.Windows.Cast<Window>().ToList())
            {
                try { w.Close(); } catch { }
            }
            try { if (Directory.Exists(runRoot)) Directory.Delete(runRoot, true); } catch { }
        }

        Console.WriteLine();
        Console.WriteLine($"通过 {_pass} 条，失败 {_fail} 条");
        Console.WriteLine("输出目录：" + _outDir);
        return _fail == 0 ? 0 : 1;
    }

    // ============ 合成多场景备份 + 导入 ============

    private static void RunSynthetic(string runRoot)
    {
        string sourceRoot = Path.Combine(runRoot, "source");
        string targetRoot = Path.Combine(runRoot, "target");
        string archive = Path.Combine(runRoot, "synthetic.ltbak");
        Directory.CreateDirectory(sourceRoot);
        BuildSourceFixture(sourceRoot);
        SetDataRoot(sourceRoot);
        Type backup = Lt.GetType("LTools.Core.BackupService", true)!;
        CallStatic(backup, "Export", archive, SelectionAll());
        Check("合成备份导出成功", File.Exists(archive), archive);
        using (ZipArchive z = ZipFile.OpenRead(archive))
            Check("合成备份包含 configs/actiongroups.json",
                z.GetEntry("configs/actiongroups.json") != null,
                string.Join(",", z.Entries.Select(e => e.FullName).Where(n => n.StartsWith("configs/", StringComparison.Ordinal))));
        RunScenario(archive, targetRoot, external: false, expectedScenes: 4, expectedActions: 5);

        // 坏包：v2 声明 core 却缺 configs/actiongroups.json → 拒绝并列出文件名。
        string missingActionGroups = Path.Combine(runRoot, "missing-actiongroups.ltbak");
        CopyArchiveSkipping(archive, missingActionGroups, "configs/actiongroups.json");
        string missingError = InspectErrorMessage(backup, missingActionGroups);
        Check("v2 备份缺 actiongroups.json 被拒绝并列出文件名",
            missingError.Contains("actiongroups.json", StringComparison.Ordinal)
            && missingError.Contains("配置与动作", StringComparison.Ordinal), missingError);

        // v1 旧备份（无 items）明确拒绝并提示用新版重新导出。
        string v1Archive = Path.Combine(runRoot, "v1.ltbak");
        CopyArchiveWithManifest(archive, v1Archive,
            "{\"format\":\"ltools-backup\",\"formatVersion\":1,\"appVersion\":\"2.6.91\"," +
            "\"createdAt\":\"2026-01-01T00:00:00\",\"includes\":[\"config\",\"actions\"]}");
        string v1Error = InspectErrorMessage(backup, v1Archive);
        Check("v1 旧备份被拒绝并提示用新版重新导出",
            v1Error.Contains("过旧", StringComparison.Ordinal)
            && v1Error.Contains("重新导出", StringComparison.Ordinal), v1Error);

        RunActionPackageChecks(backup, Path.Combine(runRoot, "packages"));
        RunDefaultAndSettingsPackages(backup, sourceRoot, runRoot);
        RunBackupUiChecks(sourceRoot);
    }

    /// <summary>.ltact 字段往返；旧 .ltact 缺 allowMultipleInstances 字段导入后默认 false。</summary>
    private static void RunActionPackageChecks(Type backup, string packagesRoot)
    {
        const string sourceId = "01pkgfieldaction00000000001";
        Directory.CreateDirectory(packagesRoot);
        SetDataRoot(packagesRoot);
        string anchor = Path.Combine(packagesRoot, "LTools.json");
        WriteAction(packagesRoot, new ActionDto
        {
            Id = sourceId,
            Name = "包字段动作",
            Icon = "app",
            Program = new ActionProgram
            {
                Id = sourceId, Name = "包字段动作", Icon = "app", AllowMultipleInstances = true,
            },
        });

        string roundTripPath = Path.Combine(packagesRoot, "allow.ltact");
        CallStatic(backup, "ExportActionAt", anchor, sourceId, roundTripPath);
        Check(".ltact 导出成功", File.Exists(roundTripPath), roundTripPath);
        object preview = CallStatic(backup, "InspectAction", roundTripPath)!;
        ActionDto imported = (ActionDto)CallStatic(backup, "ImportActionAt", anchor, preview,
            "01pkgimported0000000000001", "导入字段动作")!;
        Check(".ltact 字段往返保留 allowMultipleInstances=true", imported.Program?.AllowMultipleInstances == true);

        // 构造旧 .ltact：action.json 去掉 allowMultipleInstances 字段。
        string oldPath = Path.Combine(packagesRoot, "old-field.ltact");
        using (ZipArchive srcZip = ZipFile.OpenRead(roundTripPath))
        using (ZipArchive dstZip = ZipFile.Open(oldPath, ZipArchiveMode.Create))
        {
            foreach (ZipArchiveEntry entry in srcZip.Entries)
            {
                if (entry.FullName.EndsWith("/", StringComparison.Ordinal)) continue;
                ZipArchiveEntry copy = dstZip.CreateEntry(entry.FullName, CompressionLevel.Optimal);
                using Stream input = entry.Open();
                using Stream output = copy.Open();
                if (entry.FullName.EndsWith("action.json", StringComparison.OrdinalIgnoreCase))
                {
                    using var reader = new StreamReader(input, Encoding.UTF8);
                    JsonNode? node = JsonNode.Parse(reader.ReadToEnd());
                    if (node is JsonObject obj)
                    {
                        string? programKey = obj.Select(p => p.Key)
                            .FirstOrDefault(k => k.Equals("program", StringComparison.OrdinalIgnoreCase));
                        if (programKey != null && obj[programKey] is JsonObject programObj)
                        {
                            string? key = programObj.Select(p => p.Key)
                                .FirstOrDefault(k => k.Equals("allowMultipleInstances", StringComparison.OrdinalIgnoreCase));
                            if (key != null) programObj.Remove(key);
                        }
                    }
                    byte[] bytes = Encoding.UTF8.GetBytes(node?.ToJsonString() ?? "{}");
                    output.Write(bytes, 0, bytes.Length);
                }
                else
                {
                    input.CopyTo(output);
                }
            }
        }

        object oldPreview = CallStatic(backup, "InspectAction", oldPath)!;
        ActionDto oldImported = (ActionDto)CallStatic(backup, "ImportActionAt", anchor, oldPreview,
            "01pkgimportedold0000000001", "导入旧字段动作")!;
        Check("旧 .ltact 缺 allowMultipleInstances 字段导入后默认 false",
            oldImported.Program?.AllowMultipleInstances == false);
    }

    private static string InspectErrorMessage(Type backup, string archivePath)
    {
        try
        {
            CallStatic(backup, "Inspect", archivePath);
            return "(没有抛异常)";
        }
        catch (TargetInvocationException ex)
        {
            return ex.InnerException?.Message ?? ex.Message;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    private static void CopyArchiveSkipping(string source, string dest, string skipEntry)
    {
        using ZipArchive src = ZipFile.OpenRead(source);
        using ZipArchive dst = ZipFile.Open(dest, ZipArchiveMode.Create);
        foreach (ZipArchiveEntry entry in src.Entries)
        {
            if (string.Equals(entry.FullName, skipEntry, StringComparison.OrdinalIgnoreCase)) continue;
            CopyEntry(entry, dst);
        }
    }

    private static void CopyArchiveWithManifest(string source, string dest, string manifestText)
    {
        using ZipArchive src = ZipFile.OpenRead(source);
        using ZipArchive dst = ZipFile.Open(dest, ZipArchiveMode.Create);
        foreach (ZipArchiveEntry entry in src.Entries)
        {
            if (string.Equals(entry.FullName, "manifest.json", StringComparison.OrdinalIgnoreCase)) continue;
            CopyEntry(entry, dst);
        }
        ZipArchiveEntry manifest = dst.CreateEntry("manifest.json", CompressionLevel.Optimal);
        using var writer = new StreamWriter(manifest.Open(), new UTF8Encoding(false));
        writer.Write(manifestText);
    }

    private static void CopyEntry(ZipArchiveEntry entry, ZipArchive dest)
    {
        ZipArchiveEntry copy = dest.CreateEntry(entry.FullName, CompressionLevel.Optimal);
        using Stream input = entry.Open();
        using Stream output = copy.Open();
        input.CopyTo(output);
    }

    private static void RunDefaultAndSettingsPackages(Type backup, string sourceRoot, string runRoot)
    {
        SetDataRoot(sourceRoot);

        // 默认 6 项包：不含 guides / captures / pins；导入带旧数据的目标时保留旧 guides / captures / pins。
        string defaultArchive = Path.Combine(runRoot, "default.ltbak");
        CallStatic(backup, "Export", defaultArchive, SelectionDefault());
        HashSet<string> defaultItems = ReadArchiveItems(defaultArchive);
        Check("默认包 manifest items 为默认 6 项",
            defaultItems.SetEquals(new[] { "core", "settings", "state", "notes", "ai", "api" }),
            string.Join(",", defaultItems));
        using (ZipArchive z = ZipFile.OpenRead(defaultArchive))
        {
            Check("默认包不含 guides / captures / pins 条目",
                z.Entries.All(e => !e.FullName.StartsWith("guides/", StringComparison.OrdinalIgnoreCase)
                                   && !e.FullName.StartsWith("captures/", StringComparison.OrdinalIgnoreCase)
                                   && !e.FullName.StartsWith("pins/", StringComparison.OrdinalIgnoreCase)),
                string.Join(",", z.Entries.Select(e => e.FullName)));
        }

        string defaultTarget = Path.Combine(runRoot, "default-target");
        Directory.CreateDirectory(defaultTarget);
        BuildOldTarget(defaultTarget);
        SetDataRoot(defaultTarget);
        object defaultPreview = CallStatic(backup, "Inspect", defaultArchive)
            ?? throw new InvalidOperationException("默认包 Inspect 无返回");
        try
        {
            object defaultResult = CallStatic(backup, "Import", defaultPreview)
                ?? throw new InvalidOperationException("默认包 Import 无返回");
            Check("默认包导入结果 Items 为默认 6 项",
                ResultItems(defaultResult).SetEquals(new[] { "core", "settings", "state", "notes", "ai", "api" }),
                string.Join(",", ResultItems(defaultResult)));
            Check("默认包导入保留旧 guides 目录",
                Directory.Exists(Path.Combine(defaultTarget, "guides", "old-guide"))
                && !Directory.Exists(Path.Combine(defaultTarget, "guides", "guide1")));
            Check("默认包导入保留旧 captures 目录",
                Directory.Exists(Path.Combine(defaultTarget, "captures", "old"))
                && !Directory.Exists(Path.Combine(defaultTarget, "captures", "assets")));
            Check("默认包导入保留旧 pins 目录",
                Directory.Exists(Path.Combine(defaultTarget, "pins", "old"))
                && !File.Exists(Path.Combine(defaultTarget, "pins", "pins.json")));
            Check("默认包导入恢复 core 动作",
                File.Exists(Path.Combine(defaultTarget, "actions", "01ma2r9he4p3dwrcsnva9fvtax", "action.json"))
                && !Directory.Exists(Path.Combine(defaultTarget, "actions", OldActionId)));
            Check("默认包导入恢复 settings",
                !ReadJson<SettingsFile>(Path.Combine(defaultTarget, "configs", "settings.json")).ShowRunIndicator);
            Check("默认包导入保留本机 AI / 接口令牌",
                AiPrefGetText(defaultTarget, "token") == OldAiToken
                && ApiPrefGetText(defaultTarget, "token") == OldApiToken
                && File.Exists(Path.Combine(defaultTarget, "ai", "knowledge", "local.md"))
                && File.Exists(Path.Combine(defaultTarget, "api", "audit.jsonl")));
            Check("默认包导入保留本机 worker.token",
                File.ReadAllText(Path.Combine(defaultTarget, "state", "worker.token")).Trim() == OldToken);
        }
        finally
        {
            CallStatic(backup, "Cleanup", defaultPreview);
        }

        // 单项 settings 包：只替换 configs 的 3 个 settings 域，其它配置域与数据保持原样；设置窗控件刷新；确认范围显示「全局设置」。
        SetDataRoot(sourceRoot);
        string settingsArchive = Path.Combine(runRoot, "settings-only.ltbak");
        CallStatic(backup, "Export", settingsArchive, SelectionOf("settings"));
        Check("settings 包 manifest items 只有 settings",
            ReadArchiveItems(settingsArchive).SetEquals(new[] { "settings" }));

        string settingsTarget = Path.Combine(runRoot, "settings-target");
        Directory.CreateDirectory(settingsTarget);
        BuildOldTarget(settingsTarget);
        var oldCoreConfigs = new[] { "ui.json", "hotkeys.json", "panel.json", "triggers.json", "actiongroups.json" }
            .ToDictionary(f => f, f => File.ReadAllBytes(Path.Combine(settingsTarget, "configs", f)));
        SetDataRoot(settingsTarget);
        Type configStore = Lt.GetType("LTools.Features.ConfigStore", true)!;
        string settingsAnchor = Path.Combine(settingsTarget, "LTools.json");
        CallStatic(configStore, "InitializeReadOnly", settingsAnchor);
        Type appRole = Lt.GetType("LTools.Core.AppRole", true)!;
        CallStatic(appRole, "MarkUiHost");

        object settingsPreview = CallStatic(backup, "Inspect", settingsArchive)
            ?? throw new InvalidOperationException("settings 包 Inspect 无返回");
        try
        {
            var settingsWindow = new ConfigHelperWindow(settingsAnchor)
            {
                ShowInTaskbar = false, ShowActivated = false, Left = -20000, Top = -20000,
            };
            settingsWindow.Show();
            Pump(180);
            settingsWindow.UpdateLayout();
            Check("settings 单项导入前设置窗显示旧配置",
                ((CheckBox)settingsWindow.FindName("ShowRunIndicatorBox")!).IsChecked == true);

            var scopeMethod = typeof(ConfigHelperWindow).GetMethod("ScopeText", Any)!;
            string scope = (string?)scopeMethod.Invoke(null, new[] { settingsPreview }) ?? "";
            Check("settings 单项包确认范围显示「全局设置」",
                scope.Contains("全局设置", StringComparison.Ordinal)
                && !scope.Contains("配置与动作", StringComparison.Ordinal), scope);

            try
            {
                object result = AwaitTask(CallInstance(settingsWindow, "ApplyBackupImportAsync", settingsPreview), 30000);
                AwaitTask(CallInstance(settingsWindow, "RefreshAfterBackupImportAsync"), 15000);
                Pump(200);
                Check("settings 单项导入结果只含 settings",
                    ResultItems(result).SetEquals(new[] { "settings" }));
                foreach (var pair in oldCoreConfigs)
                {
                    Check($"settings 单项导入保留旧 configs/{pair.Key}",
                        File.ReadAllBytes(Path.Combine(settingsTarget, "configs", pair.Key))
                            .AsSpan().SequenceEqual(pair.Value));
                }
                Check("settings 单项导入后设置窗开关刷新",
                    ((CheckBox)settingsWindow.FindName("ShowRunIndicatorBox")!).IsChecked == false);
                Check("settings 单项导入后旧 panel / 动作保持原样",
                    ReadJson<PanelFile>(Path.Combine(settingsTarget, "configs", "panel.json"))
                        .Panel?.Global.Scenes[0].Name == "旧场景"
                    && Directory.Exists(Path.Combine(settingsTarget, "actions", OldActionId))
                    && Directory.Exists(Path.Combine(settingsTarget, "guides", "old-guide")));
            }
            finally
            {
                try { settingsWindow.Close(); } catch { }
                Pump(120);
            }
        }
        finally
        {
            CallStatic(backup, "Cleanup", settingsPreview);
        }
    }

    private static HashSet<string> ResultItems(object result)
    {
        if (Prop(result, "Items") is IEnumerable<string> items) return new HashSet<string>(items, StringComparer.Ordinal);
        return new HashSet<string>();
    }

    private static void RunBackupUiChecks(string sourceRoot)
    {
        SetDataRoot(sourceRoot);
        Type configStore = Lt.GetType("LTools.Features.ConfigStore", true)!;
        Type appRole = Lt.GetType("LTools.Core.AppRole", true)!;
        string anchor = Path.Combine(sourceRoot, "LTools.json");
        CallStatic(appRole, "MarkUiHost");
        CallStatic(configStore, "InitializeReadOnly", anchor);
        var window = new ConfigHelperWindow(anchor)
        {
            ShowInTaskbar = false, ShowActivated = false, Left = -20000, Top = -20000,
        };
        try
        {
            window.Show();
            Pump(200);
            window.NavigateTo("backup");
            Pump(600);
            window.UpdateLayout();

            var expectedDefault = new Dictionary<string, bool>
            {
                ["core"] = true, ["settings"] = true, ["guides"] = false, ["state"] = true,
                ["notes"] = true, ["ai"] = true, ["api"] = true, ["captures"] = false, ["pins"] = false,
            };
            foreach (var pair in expectedDefault)
            {
                var box = window.FindName("BackupItem_" + pair.Key) as CheckBox;
                Check($"备份页存在复选框 BackupItem_{pair.Key}", box != null);
                if (box != null)
                    Check($"复选框 {pair.Key} 默认勾选 = {pair.Value}", box.IsChecked == pair.Value,
                        $"actual={box.IsChecked}");
            }
            foreach (string id in expectedDefault.Keys)
            {
                var size = window.FindName("BackupItemSize_" + id) as TextBlock;
                Check($"备份项 {id} 显示大小文案", size != null && size.Text.Contains("个文件", StringComparison.Ordinal),
                    size?.Text ?? "(missing)");
            }
            var totalText = (TextBlock)window.FindName("BackupTotalText")!;
            Check("备份页显示预计合计", totalText.Text.Contains("预计共", StringComparison.Ordinal)
                                        && totalText.Text.Contains("个文件", StringComparison.Ordinal), totalText.Text);
            CaptureWindow(window, "settings-backup.png");

            var selectAll = (Button)window.FindName("BackupSelectAllButton")!;
            var selectNone = (Button)window.FindName("BackupSelectNoneButton")!;
            var resetDefault = (Button)window.FindName("BackupResetDefaultButton")!;
            var exportButton = (Button)window.FindName("BackupExportButton")!;
            selectAll.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(60);
            Check("点「全选」9 项全勾",
                expectedDefault.Keys.All(id => ((CheckBox)window.FindName("BackupItem_" + id)!).IsChecked == true));
            selectNone.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(60);
            Check("点「全不选」9 项全不勾且导出按钮禁用",
                expectedDefault.Keys.All(id => ((CheckBox)window.FindName("BackupItem_" + id)!).IsChecked == false)
                && !exportButton.IsEnabled);
            Check("全不选后合计提示未选择任何项",
                totalText.Text.Contains("未选择", StringComparison.Ordinal), totalText.Text);
            resetDefault.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(60);
            Check("点「恢复默认」回到默认 6 项",
                expectedDefault.All(p => ((CheckBox)window.FindName("BackupItem_" + p.Key)!).IsChecked == p.Value)
                && exportButton.IsEnabled);

            // 改勾选后切页再回来：恢复默认（不持久化）。
            ((CheckBox)window.FindName("BackupItem_core")!).IsChecked = false;
            ((CheckBox)window.FindName("BackupItem_captures")!).IsChecked = true;
            Pump(40);
            window.NavigateTo("general");
            Pump(150);
            window.NavigateTo("backup");
            Pump(150);
            window.UpdateLayout();
            Check("切页再进备份页恢复默认勾选（不持久化）",
                ((CheckBox)window.FindName("BackupItem_core")!).IsChecked == true
                && ((CheckBox)window.FindName("BackupItem_captures")!).IsChecked == false);
        }
        finally
        {
            try { window.Close(); } catch { }
            Pump(120);
        }
    }

    private static object SelectionAll() => SelectionType.GetProperty("All", Any)!.GetValue(null)!;

    private static object SelectionDefault() => SelectionType.GetProperty("Default", Any)!.GetValue(null)!;

    private static object SelectionOf(params string[] ids) =>
        SelectionType.GetMethod("Of", Any, new[] { typeof(string[]) })!.Invoke(null, new object[] { ids })!;

    private static readonly Type SelectionType = Lt.GetType("LTools.Core.BackupSelection", true)!;

    private static void BuildSourceFixture(string root)
    {
        string[] actionIds =
        {
            "01ma2r9he4p3dwrcsnva9fvtax",
            "01ma2r9ztef756hfjgmfxek3e1",
            "01ma2ra997k5zj8qfkdvb4zh0m",
            "01ma2rae7eyexj56tzbftv5fcs",
            "01ma2vpz57gx76nryzqdgm2mem",
        };

        WriteConfig(root, "settings.json", new SettingsFile
        {
            ShowRunIndicator = false,
            Logging = new LogConfig { Enabled = false },
            Screenshot = new ScreenshotFile { DelaySeconds = 9 },
            Share = new ShareOptions
            {
                Running = false,
                Port = 45867,
                Inbound = ShareInbound.confirm,
                MaxUploadBytes = 123456789,
                RequireToken = true,
                Token = "0123456789abcdef",
                DeviceName = "导入共享名",
            },
        });
        WriteConfig(root, "ui.json", new UiStateFile
        {
            LastNavPage = "backup",
            QuickNoteTopmost = true,
            QuickNoteCategory = "导入分类",
            TrayMenu = new TrayMenuFile
            {
                Items = { new TrayMenuItemFile { Kind = TrayMenuKinds.Action, Ref = actionIds[0] } },
            },
        });
        var hotkeys = new HotkeyFile { SeedVersion = 77 };
        var importGroup = new HotkeyGroup { Id = "hk-import", Name = "导入预设组" };
        importGroup.Bindings.Add(new HotkeyBinding { Id = "hk-import-1", Chord = "ctrl+alt+k", ActionId = actionIds[0] });
        hotkeys.Groups.Add(importGroup);
        WriteConfig(root, "hotkeys.json", hotkeys);
        WriteConfig(root, "floating.json", new FloatingFile
        {
            Floating = new FloatingConfig
            {
                Preferences = new FloatingPreferencesDto { MaxItems = 12, MiddleClickClose = false },
            },
        });
        WriteConfig(root, "macros.json", new MacroFile
        {
            Macros = new MacroConfig { DefaultSpeed = 2.5, Loops = 3 },
        });
        WriteConfig(root, "triggers.json", new TriggersFile
        {
            Enabled = true,
            Rules =
            {
                new TriggerRule
                {
                    Id = "tr-import", Note = "导入触发", ActionRef = actionIds[0], EventType = "test.event",
                },
            },
        });

        var panel = new PanelConfig
        {
            Preferences = new PanelPreferencesDto { Width = 640.5, Height = 700, GlobalRatio = 0.6 },
        };
        var sceneA = new PanelSceneDto
        {
            Id = "01c5m7p9q2r4s6t8v0w2x4y6z8",
            Name = "场景甲",
            Groups =
            {
                new PanelGroupDto { Id = "01d7p9q2r4s6t8v0w2x4y6z8b3", Name = "开始", Actions = { actionIds[0], actionIds[1] } },
                new PanelGroupDto { Id = "01ma836vx30acyh4ajrmzcyx19", Name = "工具", Actions = { actionIds[2] } },
            },
        };
        var sceneB = new PanelSceneDto
        {
            Id = "01ma2qx9kw4y5jnamqcqwxybe2",
            Name = "场景乙",
            Groups =
            {
                new PanelGroupDto { Id = "01ma2qx9kypx2rybhn4q9kq4yj", Name = "场景乙-分组", Actions = { actionIds[3] } },
            },
        };
        var sceneC = new PanelSceneDto
        {
            Id = "01ma2r4tf5ygpn22ag0m5mppea",
            Name = "场景丙",
            Groups =
            {
                new PanelGroupDto { Id = "01ma2r4tf51nv8x6bqzw5qzym9", Name = "开始", Actions = { actionIds[4] } },
            },
        };
        var sceneD = new PanelSceneDto
        {
            Id = "01mam3wkn897rsjacyg1t37fe8",
            Name = "场景丁",
            Groups =
            {
                new PanelGroupDto { Id = "01mam3wkn8bcanrqw98kpew8ad", Name = "开始", Actions = { actionIds[0], actionIds[3] } },
            },
        };
        panel.Global.Scenes.AddRange(new[] { sceneA, sceneB, sceneC, sceneD });
        panel.Global.ActiveSceneId = sceneA.Id;
        panel.Context.Common.Add(new PanelGroupDto { Id = "01e9q2r4s6t8v0w2x4y6z8b3d5", Name = "通用", Actions = { actionIds[0] } });
        WriteConfig(root, "panel.json", new PanelFile
        {
            SuperPanel = new SuperPanelConfig
            {
                LongPressThresholdMs = 180,
                LongPressEnabled = false,
                RightDragEnabled = true,
                RightDragThresholdPx = 18,
                MiddleClickEnabled = true,
            },
            Panel = panel,
        });
        WriteConfig(root, "actiongroups.json", new ActionGroupFile
        {
            Groups =
            {
                new ActionGroupDto
                {
                    Id = "01magroupsynthetic000000001",
                    Name = "备份动作组",
                    Description = "备份说明",
                    ActionIds = { actionIds[2], actionIds[0] },
                },
            },
        });

        for (int i = 0; i < actionIds.Length; i++)
        {
            string id = actionIds[i];
            string icon = i == 0 ? "custom:0123456789abcdef" : "app";
            var dto = new ActionDto
            {
                Id = id,
                Name = $"备份动作{i}",
                Icon = icon,
                Program = new ActionProgram
                {
                    Id = id, Name = $"备份动作{i}", Icon = icon, AllowMultipleInstances = i == 1,
                },
            };
            WriteAction(root, dto);
            WriteBytes(Path.Combine(root, "actions", id, "files", "tpl.png"), new byte[] { 137, 80, 78, 71 });
        }
        WriteText(Path.Combine(root, "actions", actionIds[0], "history", "20260101-000000-000-abcdef12.json"), "{}");
        WriteText(Path.Combine(root, "resources", "run.ps1"), "Write-Output backup");
        WriteText(Path.Combine(root, "速记", "分类甲", "笔记.md"), "# 备份笔记\n正文");
        WriteBytes(Path.Combine(root, "速记", "分类甲", "笔记.files", "图.png"), new byte[] { 1, 2, 3 });
        WriteText(Path.Combine(root, "guides", "guide1", "guide.json"),
            "{\"version\":1,\"id\":\"guide1\",\"title\":\"指南\",\"createdAt\":\"2026-01-01T00:00:00\",\"durationMs\":0," +
            "\"steps\":[{\"index\":1,\"atMs\":0,\"kind\":\"click\",\"image\":\"images/001.png\",\"text\":\"\"}]}");
        WriteBytes(Path.Combine(root, "guides", "guide1", "images", "001.png"), new byte[] { 9, 8, 7 });
        WriteText(Path.Combine(root, "staging", "draft1", "program.json"), "{\"name\":\"草稿\"}");
        WriteText(Path.Combine(root, "state", "values.json"), "{\"k\":\"v\"}");
        WriteText(Path.Combine(root, "state", "worker.token"), new string('a', 32));
        WriteText(Path.Combine(root, "subactions", "sub1.json"),
            "{\"id\":\"sub1\",\"name\":\"子动作\",\"icon\":\"\",\"description\":\"\",\"variables\":[],\"steps\":[]}");
        WriteText(Path.Combine(root, "subactions", "sub1", "files", "x.txt"), "sub");
        WriteText(Path.Combine(root, "captures", "catalog.json"),
            "{\"Items\":[{\"Id\":\"cap1\",\"Kind\":\"shot\",\"Source\":\"test\",\"CreatedAt\":\"2026-01-01T00:00:00\"," +
            "\"Width\":10,\"Height\":10,\"State\":\"done\",\"Text\":\"\",\"File\":\"\",\"Display\":\"\",\"Cursor\":\"\"}]}");
        WriteBytes(Path.Combine(root, "captures", "assets", "cap1.png"), new byte[] { 1, 2, 3, 4 });
        WriteText(Path.Combine(root, "pins", "pins.json"),
            "{\"Version\":2,\"Items\":[{\"Id\":\"pin1\",\"Group\":\"默认\",\"Source\":\"screenshot\"," +
            "\"CreatedAt\":\"2026-01-01T00:00:00\",\"Kind\":\"image\"}],\"Stacking\":{}}");
        WriteBytes(Path.Combine(root, "pins", "assets", "pin1.png"), new byte[] { 4, 5, 6 });
        WriteBytes(Path.Combine(root, "pins", "thumbnails", "pin1.png"), new byte[] { 4, 5, 7 });
        WriteBytes(Path.Combine(root, "icons", "rocket-0123456789abcdef.png"), new byte[] { 137, 80, 78, 71 });
        WriteText(Path.Combine(root, "ai", "mcp.json"),
            "{\"enabled\":true,\"port\":48766,\"token\":\"" + SourceAiToken +
            "\",\"allowRealRun\":true,\"lastError\":\"source\"}");
        WriteText(Path.Combine(root, "ai", "knowledge", "source.md"), "source knowledge");
        WriteText(Path.Combine(root, "ai", "audit.log"), "source audit");
        WriteText(Path.Combine(root, "api", "api.json"),
            "{\"enabled\":true,\"allowExec\":true,\"port\":48767,\"token\":\"" + SourceApiToken +
            "\",\"lastError\":\"source\"}");
        WriteText(Path.Combine(root, "api", "audit.jsonl"), "source audit");
    }

    // ============ 核心场景：真窗口 + 真子进程 ============

    private static void RunScenario(string archivePath, string targetRoot, bool external,
        int? expectedScenes = null, int? expectedActions = null)
    {
        if (!File.Exists(archivePath))
            throw new FileNotFoundException("备份文件不存在", archivePath);
        HashSet<string> items = ReadArchiveItems(archivePath);
        AssertArchivePreferenceSanitized(archivePath);
        Directory.CreateDirectory(targetRoot);
        BuildOldTarget(targetRoot);
        // 旧数据 / 旧备份里的动作没有 allowMultipleInstances 字段：反序列化默认单实例。
        ActionDto oldTargetAction = ReadJson<ActionDto>(
            Path.Combine(targetRoot, "actions", OldActionId, "action.json"));
        Check("旧动作缺 allowMultipleInstances 字段默认 false",
            oldTargetAction.Program?.AllowMultipleInstances == false);

        string controlDir = Path.Combine(Path.GetTempPath(), "opencode", "backup-smoke",
            "control-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(controlDir);
        string childReady = Path.Combine(controlDir, "ready.txt");
        string childGo = Path.Combine(controlDir, "go.txt");
        string childDone = Path.Combine(controlDir, "done.txt");
        Process child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            ArgumentList = { "child-main", targetRoot, childReady, childGo, childDone },
        }) ?? throw new InvalidOperationException("起不了子进程");
        try
        {
            Dictionary<string, string> oldMain = WaitChildFile(child, childReady, "主进程旧状态", 15000);
            Check("主进程先持有旧配置（1 场景 / 1 动作）",
                oldMain.GetValueOrDefault("scenes") == "1" && oldMain.GetValueOrDefault("actions") == "1",
                string.Join("; ", oldMain.Select(p => p.Key + "=" + p.Value)));

            SetDataRoot(targetRoot);
            Type appRole = Lt.GetType("LTools.Core.AppRole", true)!;
            CallStatic(appRole, "MarkUiHost");
            Type configStore = Lt.GetType("LTools.Features.ConfigStore", true)!;
            Type panelLibrary = Lt.GetType("LTools.Features.Panel.PanelLibrary", true)!;
            Type backup = Lt.GetType("LTools.Core.BackupService", true)!;

            string anchor = Path.Combine(targetRoot, "LTools.json");
            CallStatic(configStore, "InitializeReadOnly", anchor);

            // 真设置窗（宿主）先打开，停在旧值
            UiStateFile expectedUi = ReadArchiveConfig<UiStateFile>(archivePath, "ui.json");
            SettingsFile expectedSettings = ReadArchiveConfig<SettingsFile>(archivePath, "settings.json");
            var settings = new ConfigHelperWindow(anchor)
            {
                ShowInTaskbar = false, ShowActivated = false, Left = -20000, Top = -20000,
            };
            settings.Show();
            Pump(180);
            settings.UpdateLayout();
            Check("导入前设置窗显示旧配置", ((CheckBox)settings.FindName("ShowRunIndicatorBox")!).IsChecked == true);

            // 真超级面板窗口
            Type superPanel = Lt.GetType("LTools.Features.SuperPanel", true)!;
            CallStatic(superPanel, "Show");
            Pump(250);
            Window? panelWindow = Application.Current.Windows.Cast<Window>()
                .FirstOrDefault(w => w.GetType().Name == "SuperPanelWindow" && w.IsVisible);
            Check("导入前超级面板真窗口已打开", panelWindow != null);
            if (panelWindow != null)
            {
                Check("导入前面板只显示旧默认单场景",
                    TextBlocks(panelWindow.FindName("GlobalSceneTabs") as DependencyObject).Count == 1,
                    string.Join(",", TextBlocks(panelWindow.FindName("GlobalSceneTabs") as DependencyObject)));
            }
            Check("导入前 ui.json 是旧导航页",
                UiStoreRead(anchor).LastNavPage == "actions", UiStoreRead(anchor).LastNavPage);

            // 预检 + 制造「导航写入还在 300ms 防抖里」的现场 + 生产前半段（停写队列 + 原子替换）+ 生产刷新
            object preview = CallStatic(backup, "Inspect", archivePath)
                ?? throw new InvalidOperationException("Inspect 没返回预检结果");
            try
            {
                string pendingNav = expectedUi.LastNavPage == "general" ? "terminals" : "general";
                settings.NavigateTo(pendingNav);
                settings.UpdateLayout();
                Pump(20);   // < 300ms：旧导航写入还在防抖里，导入应把它停掉
                object result = AwaitTask(CallInstance(settings, "ApplyBackupImportAsync", preview), 60000);
                int scenes = IntProp(result, "SceneCount");
                int actions = IntProp(result, "ActionCount");
                Check("导入结果报告场景数", expectedScenes == null || scenes == expectedScenes.Value,
                    $"实际 {scenes}");
                Check("导入结果报告动作数", expectedActions == null || actions == expectedActions.Value,
                    $"实际 {actions}");
                ActionGroupFile? expectedGroups = ArchiveHasEntry(archivePath, "configs/actiongroups.json")
                    ? ReadArchiveConfig<ActionGroupFile>(archivePath, "actiongroups.json")
                    : null;
                if (expectedGroups != null)
                {
                    Check("导入结果报告动作组数", IntProp(result, "ActionGroupCount") == expectedGroups.Groups.Count,
                        $"实际 {IntProp(result, "ActionGroupCount")}");
                }
                AwaitTask(CallInstance(settings, "RefreshAfterBackupImportAsync"), 15000);
                Pump(450);   // 等过旧的 300ms 导航防抖，确认它没有把旧 ui.json 写回来

                AssertArchiveRestored(archivePath, targetRoot, items);
                if (expectedGroups != null)
                {
                    ActionGroupFile groupsOnDisk = ReadJson<ActionGroupFile>(
                        Path.Combine(targetRoot, "configs", "actiongroups.json"));
                    Check("导入后动作组名称 / 说明 / 成员顺序恢复",
                        groupsOnDisk.Groups.Count == expectedGroups.Groups.Count
                        && groupsOnDisk.Groups[0].Name == "备份动作组"
                        && groupsOnDisk.Groups[0].Description == "备份说明"
                        && groupsOnDisk.Groups[0].ActionIds.SequenceEqual(expectedGroups.Groups[0].ActionIds),
                        ActionGroupSummary(groupsOnDisk));
                }
                ActionDto restoredFieldTrue = ReadJson<ActionDto>(
                    Path.Combine(targetRoot, "actions", "01ma2r9ztef756hfjgmfxek3e1", "action.json"));
                ActionDto restoredFieldFalse = ReadJson<ActionDto>(
                    Path.Combine(targetRoot, "actions", "01ma2r9he4p3dwrcsnva9fvtax", "action.json"));
                Check(".ltbak 往返保留 allowMultipleInstances=true / 默认 false",
                    restoredFieldTrue.Program?.AllowMultipleInstances == true
                    && restoredFieldFalse.Program?.AllowMultipleInstances == false,
                    $"{restoredFieldTrue.Program?.AllowMultipleInstances}/{restoredFieldFalse.Program?.AllowMultipleInstances}");
                PanelFile panelOnDisk = ReadJson<PanelFile>(Path.Combine(targetRoot, "configs", "panel.json"));
                SettingsFile settingsOnDisk = ReadJson<SettingsFile>(Path.Combine(targetRoot, "configs", "settings.json"));
                Check("导入后 panel.json 全局场景数", panelOnDisk.Panel?.Global.Scenes.Count == scenes,
                    $"{panelOnDisk.Panel?.Global.Scenes.Count} vs {scenes}");
                Check("导入后 panel.json 不再含旧默认场景",
                    panelOnDisk.Panel?.Global.Scenes.All(s => s.Id != OldSceneId) == true);
                Check("导入后 ui.json 未被旧导航防抖覆盖", UiStoreRead(anchor).LastNavPage == expectedUi.LastNavPage,
                    $"实际 {UiStoreRead(anchor).LastNavPage}，期望 {expectedUi.LastNavPage}");
                Check("导入后 settings.json 为备份值",
                    settingsOnDisk.ShowRunIndicator == expectedSettings.ShowRunIndicator
                    && settingsOnDisk.Screenshot.DelaySeconds == expectedSettings.Screenshot.DelaySeconds,
                    $"{settingsOnDisk.ShowRunIndicator}/{settingsOnDisk.Screenshot.DelaySeconds}");

                // Share / AI 接入 / 本地接口：配置来自备份，令牌保留本机，本地资产不丢
                Check("导入后 settings.json 的 Share 偏好来自备份",
                    settingsOnDisk.Share?.Port == 45867
                    && settingsOnDisk.Share.Inbound == ShareInbound.confirm
                    && settingsOnDisk.Share.DeviceName == "导入共享名"
                    && settingsOnDisk.Share.MaxUploadBytes == 123456789
                    && settingsOnDisk.Share.RequireToken
                    && settingsOnDisk.Share.Token == "0123456789abcdef",
                    $"port={settingsOnDisk.Share?.Port} inbound={settingsOnDisk.Share?.Inbound} name={settingsOnDisk.Share?.DeviceName}");
                object? shareOptions = GetStatic(Lt.GetType("LTools.Core.Share.ShareServer", true)!, "Options");
                Check("导入后 ShareServer.Options 跟随新配置（重读时应用）",
                    shareOptions != null
                    && Convert.ToInt32(Prop(shareOptions, "Port")) == 45867
                    && Prop(shareOptions, "Inbound")?.ToString() == "confirm"
                    && Prop(shareOptions, "DeviceName")?.ToString() == "导入共享名"
                    && Convert.ToInt64(Prop(shareOptions, "MaxUploadBytes")) == 123456789,
                    $"port={Prop(shareOptions, "Port")} inbound={Prop(shareOptions, "Inbound")} name={Prop(shareOptions, "DeviceName")}");

                Check("导入后 ai/mcp.json 偏好来自备份",
                    AiPrefGet(targetRoot, "enabled") is true
                    && AiPrefGet(targetRoot, "allowRealRun") is true
                    && AiPrefGetInt(targetRoot, "port") == 48766,
                    $"enabled={AiPrefGet(targetRoot, "enabled")} realRun={AiPrefGet(targetRoot, "allowRealRun")} port={AiPrefGetInt(targetRoot, "port")}");
                Check("导入后 ai/mcp.json 保留本机令牌、不导出来源令牌",
                    AiPrefGetText(targetRoot, "token") == OldAiToken
                    && AiPrefGetText(targetRoot, "token") != SourceAiToken,
                    AiPrefGetText(targetRoot, "token"));
                Check("导入后保留本机 AI 知识包与审计（未导入备份源里的）",
                    File.Exists(Path.Combine(targetRoot, "ai", "knowledge", "local.md"))
                    && File.Exists(Path.Combine(targetRoot, "ai", "audit.log"))
                    && !File.Exists(Path.Combine(targetRoot, "ai", "knowledge", "source.md")),
                    "ai local/excluded files");
                Check("导入后 api/api.json 偏好来自备份并保留本机令牌",
                    ApiPrefGet(targetRoot, "enabled") is true
                    && ApiPrefGet(targetRoot, "allowExec") is true
                    && ApiPrefGetInt(targetRoot, "port") == 48767
                    && ApiPrefGetText(targetRoot, "token") == OldApiToken
                    && ApiPrefGetText(targetRoot, "token") != SourceApiToken
                    && File.Exists(Path.Combine(targetRoot, "api", "audit.jsonl")),
                    $"enabled={ApiPrefGet(targetRoot, "enabled")} allowExec={ApiPrefGet(targetRoot, "allowExec")} port={ApiPrefGetInt(targetRoot, "port")}");

                // 真设置窗控件已刷新
                var showIndicator = (CheckBox)settings.FindName("ShowRunIndicatorBox")!;
                Check("导入后设置窗开关立即反映新配置", showIndicator.IsChecked == settingsOnDisk.ShowRunIndicator,
                    $"box={showIndicator.IsChecked}");
                var delayCombo = (ComboBox)settings.FindName("ScreenshotDelayCombo")!;
                int expectedDelay = NormalizeDelay(expectedSettings.Screenshot.DelaySeconds);
                Check("导入后设置窗截图延时立即反映新配置", delayCombo.SelectedIndex == expectedDelay - 1,
                    $"index={delayCombo.SelectedIndex} expected={expectedDelay - 1}");

                // 真面板窗口内容已重建
                if (panelWindow != null)
                {
                    panelWindow.UpdateLayout();
                    List<string> tabTexts = TextBlocks(panelWindow.FindName("GlobalSceneTabs") as DependencyObject);
                    List<string> expectedNames = panelOnDisk.Panel!.Global.Scenes.Select(s => s.Name).ToList();
                    Check("导入后面板场景标签立即重建为备份场景",
                        tabTexts.SequenceEqual(expectedNames),
                        $"tabs=[{string.Join(",", tabTexts)}] expected=[{string.Join(",", expectedNames)}]");
                    List<string> groupTexts = TextBlocks(panelWindow.FindName("GlobalGroups") as DependencyObject);
                    PanelSceneDto? activeScene = panelOnDisk.Panel.Global.Scenes
                        .FirstOrDefault(s => s.Id == panelOnDisk.Panel.Global.ActiveSceneId)
                        ?? panelOnDisk.Panel.Global.Scenes.FirstOrDefault();
                    if (panelOnDisk.Panel.Preferences.ShowGroupTitles)
                    {
                        foreach (string groupName in activeScene?.Groups.Select(g => g.Name).Distinct() ?? Enumerable.Empty<string>())
                            Check($"导入后面板可见分组「{groupName}」", groupTexts.Contains(groupName),
                                string.Join(",", groupTexts));
                    }
                    int expectedTiles = activeScene?.Groups.Sum(g => g.Actions.Count) ?? 0;
                    Check("导入后面板可见磁贴数与备份一致",
                        TileButtons(panelWindow.FindName("GlobalGroups") as DependencyObject) == expectedTiles,
                        $"actual={TileButtons(panelWindow.FindName("GlobalGroups") as DependencyObject)} expected={expectedTiles}");
                    CaptureWindow(panelWindow, external ? "panel-after-external.png" : "panel-after.png");
                }

                // 宿主内存也换成备份面板（让宿主保存不会把旧默认写回去）
                string firstSceneName = panelOnDisk.Panel!.Global.Scenes.FirstOrDefault()?.Name ?? "";
                var currentPanel = (PanelConfig)GetStatic(panelLibrary, "Current")!;
                Check("宿主 PanelLibrary 内存已换为导入后的面板",
                    currentPanel.Global.Scenes.Count == scenes && currentPanel.Global.Scenes.Any(s => s.Name == firstSceneName),
                    $"count={currentPanel.Global.Scenes.Count}");

                // 关闭设置窗（旧 _navDirty 不能覆盖 ui.json）
                settings.Close();
                Pump(200);
                Check("关闭设置窗后 ui.json 仍是导入内容", UiStoreRead(anchor).LastNavPage == expectedUi.LastNavPage,
                    UiStoreRead(anchor).LastNavPage);
                // 关闭面板会保存偏好；旧内存若没换会把默认面板写回去
                CallStatic(superPanel, "Close");
                Pump(150);
                PanelFile afterPanelClose = ReadJson<PanelFile>(Path.Combine(targetRoot, "configs", "panel.json"));
                Check("关闭面板保存偏好后 panel.json 仍是备份场景",
                    afterPanelClose.Panel?.Global.Scenes.Count == scenes
                    && afterPanelClose.Panel.Global.Scenes.All(s => s.Id != OldSceneId),
                    $"{afterPanelClose.Panel?.Global.Scenes.Count}");

                // 放行主进程：它收到 reload 重读并保存面板
                File.WriteAllText(childGo, "go", new UTF8Encoding(false));
                Dictionary<string, string> newMain = WaitChildFile(child, childDone, "主进程重读结果", 20000);
                Check("主进程 ReloadRuntime(reload) 后面板场景数已更新",
                    newMain.GetValueOrDefault("scenes") == scenes.ToString(),
                    newMain.GetValueOrDefault("scenes") ?? "(missing)");
                Check("主进程 ReloadRuntime(reload) 后动作数已更新",
                    newMain.GetValueOrDefault("actions") == actions.ToString(),
                    newMain.GetValueOrDefault("actions") ?? "(missing)");
                if (expectedGroups != null)
                {
                    Check("主进程 ReloadRuntime(reload) 后动作组已重读并保留",
                        newMain.GetValueOrDefault("actionGroups") == ActionGroupSummary(expectedGroups),
                        newMain.GetValueOrDefault("actionGroups") ?? "(missing)");
                }
                Check("主进程 ReloadRuntime(reload) 后 AI 接入配置已重读",
                    newMain.GetValueOrDefault("aiEnabled") == "true"
                    && newMain.GetValueOrDefault("aiAllowRealRun") == "true"
                    && newMain.GetValueOrDefault("aiPort") == "48766",
                    $"enabled={newMain.GetValueOrDefault("aiEnabled")} realRun={newMain.GetValueOrDefault("aiAllowRealRun")} port={newMain.GetValueOrDefault("aiPort")}");
                Check("主进程 ReloadRuntime(reload) 后本地接口配置已重读",
                    newMain.GetValueOrDefault("apiEnabled") == "true"
                    && newMain.GetValueOrDefault("apiAllowExec") == "true"
                    && newMain.GetValueOrDefault("apiPort") == "48767",
                    $"enabled={newMain.GetValueOrDefault("apiEnabled")} exec={newMain.GetValueOrDefault("apiAllowExec")} port={newMain.GetValueOrDefault("apiPort")}");
                Check("主进程 ReloadRuntime(reload) 后 MCP 服务按新端口重启",
                    newMain.GetValueOrDefault("mcpRunning") == "true"
                    && newMain.GetValueOrDefault("mcpRunningPort") == "48766",
                    $"running={newMain.GetValueOrDefault("mcpRunning")} port={newMain.GetValueOrDefault("mcpRunningPort")}");
                Check("主进程 ReloadRuntime(reload) 后本地接口服务按新端口重启",
                    newMain.GetValueOrDefault("apiRunning") == "true"
                    && newMain.GetValueOrDefault("apiRunningPort") == "48767",
                    $"running={newMain.GetValueOrDefault("apiRunning")} port={newMain.GetValueOrDefault("apiRunningPort")}");
                Check("主进程内存不再含旧场景",
                    !newMain.GetValueOrDefault("sceneNames", "").Contains("旧场景", StringComparison.Ordinal),
                    newMain.GetValueOrDefault("sceneNames"));
                Check("主进程保存面板成功", newMain.GetValueOrDefault("saved") == "true",
                    newMain.GetValueOrDefault("saved"));
                PanelFile afterMainSave = ReadJson<PanelFile>(Path.Combine(targetRoot, "configs", "panel.json"));
                Check("主进程保存后面板仍是备份场景（旧内存没覆盖回去）",
                    afterMainSave.Panel?.Global.Scenes.Count == scenes
                    && afterMainSave.Panel.Global.Scenes.All(s => s.Id != OldSceneId),
                    $"{afterMainSave.Panel?.Global.Scenes.Count}");
                if (expectedGroups != null)
                {
                    ActionGroupFile afterMainGroups = ReadJson<ActionGroupFile>(
                        Path.Combine(targetRoot, "configs", "actiongroups.json"));
                    Check("导入并重新加载后动作组落盘仍保留",
                        afterMainGroups.Groups.Count == expectedGroups.Groups.Count
                        && afterMainGroups.Groups[0].Name == "备份动作组"
                        && afterMainGroups.Groups[0].Description == "备份说明"
                        && afterMainGroups.Groups[0].ActionIds.SequenceEqual(expectedGroups.Groups[0].ActionIds),
                        ActionGroupSummary(afterMainGroups));
                }

                // 本机链路令牌不被备份里的旧令牌顶掉
                Check("导入后本机 worker.token 保持原值",
                    File.ReadAllText(Path.Combine(targetRoot, "state", "worker.token")).Trim() == OldToken);

                // 旧数据统一归组到 backups/import/<组>/，数据根不再散落 .bak-*
                string backupGroup = StrProp(result, "BackupGroup");
                string importRoot = Path.Combine(targetRoot, "backups", "import");
                string groupDir = Path.Combine(importRoot, backupGroup);
                Check("导入结果带导入备份组名", backupGroup.Length > 0, backupGroup);
                Check("旧数据统一备份到 backups/import/<组>/",
                    Directory.Exists(groupDir), groupDir);
                var expectedFolders = new List<string>();
                if (items.Contains("core") || items.Contains("settings")) expectedFolders.Add("configs");
                if (items.Contains("ai")) expectedFolders.Add("ai");
                if (items.Contains("api")) expectedFolders.Add("api");
                if (items.Contains("core"))
                {
                    expectedFolders.Add("actions");
                    expectedFolders.Add("resources");
                    expectedFolders.Add("staging");
                    expectedFolders.Add("subactions");
                    expectedFolders.Add("icons");
                }
                if (items.Contains("notes")) expectedFolders.Add("速记");
                if (items.Contains("guides")) expectedFolders.Add("guides");
                if (items.Contains("state")) expectedFolders.Add("state");
                if (items.Contains("captures")) expectedFolders.Add("captures");
                if (items.Contains("pins")) expectedFolders.Add("pins");
                Check("备份组内包含清单声明的全部旧域目录",
                    expectedFolders.All(f => Directory.Exists(Path.Combine(groupDir, f))),
                    string.Join(",", expectedFolders.Where(f => !Directory.Exists(Path.Combine(groupDir, f)))));
                foreach (string folder in new[] { "guides", "captures", "pins" })
                {
                    if (expectedFolders.Contains(folder))
                        Check($"旧 {folder} 整体替换并归入同一备份组", Directory.Exists(Path.Combine(groupDir, folder)));
                }
                Check("数据根不再散落 .bak-* 目录", Directory.GetDirectories(targetRoot, "*.bak-*").Length == 0);
                Check("没有残留 .import-* 临时目录", Directory.GetDirectories(targetRoot, "*.import-*").Length == 0);

                // 重新打开设置窗停在「备份与恢复」页：验证导入备份持久化与本页管理列表 / 打开 / 删除确认 / 刷新
                var backupSettings = new ConfigHelperWindow(Path.Combine(targetRoot, "LTools.json"))
                {
                    ShowInTaskbar = false, ShowActivated = false, Left = -20000, Top = -20000,
                };
                backupSettings.Show();
                Pump(200);
                var windowType = typeof(ConfigHelperWindow);
                PropertyInfo launcherProp = windowType.GetProperty("BackupFolderLauncher", Any)!;
                var openedPaths = new List<string>();
                try
                {
                    backupSettings.NavigateTo("backup");
                    Pump(250);
                    backupSettings.UpdateLayout();
                    var importList = (ListBox)backupSettings.FindName("BackupImportList")!;
                    var importSummary = (TextBlock)backupSettings.FindName("BackupImportSummaryText")!;
                    var importEmpty = (TextBlock)backupSettings.FindName("BackupImportEmptyText")!;
                    var openFolderButton = (Button)backupSettings.FindName("BackupOpenFolderButton")!;
                    var refreshImpButton = (Button)backupSettings.FindName("BackupImportRefreshButton")!;
                    var emptyImpButton = (Button)backupSettings.FindName("BackupImportEmptyButton")!;
                    Check("设置页导入备份列表显示刚生成的一组", importList.Items.Count == 1,
                        $"rows={importList.Items.Count}");
                    Check("导入备份摘要显示组数与大小",
                        importSummary.Text.Contains("共 1 组") && importSummary.Text.Contains("B"),
                        importSummary.Text);
                    Check("有导入备份时空状态提示隐藏", importEmpty.Visibility == Visibility.Collapsed);
                    Check("有导入备份时「清空全部导入备份」可用", emptyImpButton.IsEnabled);
                    if (importList.Items.Count > 0)
                    {
                        object row = importList.Items[0]!;
                        string rowName = StrProp(row, "Name");
                        string rowMeta = StrProp(row, "Meta");
                        string rowTitle = StrProp(row, "Title");
                        string rowFull = StrProp(row, "FullPath");
                        string expectedSource = Path.GetFileName(archivePath);
                        Check("列表行对应本次导入备份组", rowName == backupGroup, rowName);
                        Check("列表行显示时间与组名", rowTitle.Contains(backupGroup) && rowTitle.Contains("-"),
                            rowTitle);
                        Check("列表行显示来源与包含域",
                            rowMeta.Contains(expectedSource) && rowMeta.Contains("配置") && rowMeta.Contains("动作"),
                            rowMeta);
                        Check("列表行路径指向统一备份组", SamePath(rowFull, groupDir), rowFull);
                    }

                    launcherProp.SetValue(null, (Action<string>)(p => openedPaths.Add(p)));
                    openFolderButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Pump(60);
                    Check("「打开备份位置」打开 backups/import 统一目录",
                        openedPaths.Count == 1 && SamePath(openedPaths[0], importRoot),
                        openedPaths.Count == 0 ? "(未调用)" : openedPaths[0]);

                    backupSettings.UpdateLayout();
                    object firstRow = importList.Items[0]!;
                    Button? rowOpen = FindRowButton(importList, firstRow, "打开");
                    Check("导入备份行内有「打开」按钮", rowOpen != null);
                    if (rowOpen != null)
                    {
                        rowOpen.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Pump(60);
                        Check("行内「打开」定位到该组备份目录",
                            openedPaths.Count >= 2 && SamePath(openedPaths[^1], groupDir),
                            openedPaths.Count == 0 ? "(未调用)" : openedPaths[^1]);
                    }

                    // 外部新增一组后点「刷新」：列表出现两组且最新在前
                    string extraName = "20990101-000000-smoke";
                    string extraDir = Path.Combine(importRoot, extraName);
                    WriteText(Path.Combine(extraDir, "configs", "x.json"), "x");
                    refreshImpButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Pump(120);
                    backupSettings.UpdateLayout();
                    Check("点「刷新」后列表显示新增的导入备份组",
                        importList.Items.Count == 2, $"rows={importList.Items.Count}");
                    if (importList.Items.Count == 2)
                    {
                        object extraRow = importList.Items[0]!;
                        Check("新增组按时间排在最前", StrProp(extraRow, "Name") == extraName,
                            StrProp(extraRow, "Name"));

                        // 删除：取消确认不删；确认后删除并刷新列表
                        backupSettings.UpdateLayout();
                        Button? delExtra = FindRowButton(importList, extraRow, "删除");
                        Check("导入备份行内有「删除」按钮", delExtra != null);
                        if (delExtra != null)
                        {
                            bool cancelSeen = false, dangerOk = false, messageOk = false;
                            ClickWithConfirm(delExtra, "CancelBtn", dlg =>
                            {
                                cancelSeen = true;
                                var okBtn = (Button)dlg.FindName("OkBtn")!;
                                dangerOk = okBtn.Content?.ToString() == "删除"
                                           && Equals(okBtn.Style, dlg.TryFindResource("BtnDanger"));
                                string msg = ((TextBlock)dlg.FindName("MessageText")!).Text;
                                messageOk = msg.Contains(extraName) && msg.Contains("无法恢复");
                            });
                            Check("删除导入备份先弹危险确认框",
                                cancelSeen && dangerOk && messageOk,
                                $"seen={cancelSeen} danger={dangerOk} msg={messageOk}");
                            Check("取消删除后列表与目录都保留",
                                importList.Items.Count == 2 && Directory.Exists(extraDir),
                                $"rows={importList.Items.Count} exists={Directory.Exists(extraDir)}");

                            backupSettings.UpdateLayout();
                            Button? delExtra2 = FindRowButton(importList, extraRow, "删除");
                            ClickWithConfirm(delExtra2, "OkBtn");
                            Check("确认删除后目录删除、列表刷新为 1 组",
                                !Directory.Exists(extraDir) && importList.Items.Count == 1,
                                $"exists={Directory.Exists(extraDir)} rows={importList.Items.Count}");
                            Check("删除后摘要更新为 1 组",
                                importSummary.Text.Contains("共 1 组"), importSummary.Text);
                        }
                    }

                    // 路径不存在时打开返回失败并给出可读提示
                    var tryOpen = windowType.GetMethod("TryOpenBackupFolder", Any)!;
                    object?[] missingArgs = { Path.Combine(importRoot, "not-exist"), null };
                    bool missingOpened = (bool)tryOpen.Invoke(null, missingArgs)!;
                    string missingError = (string?)missingArgs[1] ?? "";
                    Check("备份目录不存在时打开返回失败并提示",
                        !missingOpened && missingError.Contains("不存在"), missingError);
                    CaptureWindow(backupSettings, external ? "settings-backup-external.png" : "settings-backup.png");
                }
                finally
                {
                    launcherProp.SetValue(null, null);
                    try { backupSettings.Close(); } catch { }
                    Pump(120);
                }

                // 设置窗快照留存
                if (settings.IsVisible) CaptureWindow(settings, external ? "settings-after-external.png" : "settings-after.png");
            }
            finally
            {
                CallStatic(backup, "Cleanup", preview);
            }
        }
        finally
        {
            try { if (!child.HasExited) child.Kill(entireProcessTree: true); } catch { }
            try { child.WaitForExit(2000); } catch { }
            child.Dispose();
            try { if (Directory.Exists(controlDir)) Directory.Delete(controlDir, true); } catch { }
        }
    }

    private static int RunChildMain(string targetRoot, string readyFile, string goFile, string doneFile)
    {
        SetDataRoot(targetRoot);
        Type configStore = Lt.GetType("LTools.Features.ConfigStore", true)!;
        Type panelLibrary = Lt.GetType("LTools.Features.Panel.PanelLibrary", true)!;
        Type registry = Lt.GetType("LTools.Features.ActionRegistry", true)!;
        string configPath = Path.Combine(targetRoot, "LTools.json");
        CallStatic(configStore, "Initialize", configPath);

        string oldFacts = Facts(panelLibrary, registry, targetRoot, saved: null);
        File.WriteAllText(readyFile, oldFacts, new UTF8Encoding(false));

        var sw = Stopwatch.StartNew();
        while (!File.Exists(goFile))
        {
            if (sw.ElapsedMilliseconds > 30000) return 2;
            Thread.Sleep(30);
        }

        CallStatic(configStore, "ReloadRuntime", "reload");
        WaitForRestart(Lt.GetType("LTools.Core.Link.McpHost", true)!, "LastRestart", 20000);
        WaitForRestart(Lt.GetType("LTools.Core.Link.ApiLinkHost", true)!, "LastRestart", 20000);
        bool saved = (bool)CallStatic(panelLibrary, "Save")!;
        File.WriteAllText(doneFile, Facts(panelLibrary, registry, targetRoot, saved), new UTF8Encoding(false));
        return 0;
    }

    private static void WaitForRestart(Type hostType, string property, int timeoutMs)
    {
        object? value = GetStatic(hostType, property);
        if (value is not Task task) throw new InvalidOperationException(hostType.Name + "." + property + " 不是 Task");
        if (!task.Wait(timeoutMs)) throw new TimeoutException("等待服务重启超时：" + hostType.Name);
        if (task.IsFaulted) throw new InvalidOperationException("服务重启失败：" + hostType.Name, task.Exception);
    }

    private static string Facts(Type panelLibrary, Type registry, string root, bool? saved)
    {
        var panel = (PanelConfig)GetStatic(panelLibrary, "Current")!;
        var actions = ((IEnumerable<ActionDto>)GetStatic(registry, "All")!).ToList();
        Type mcpServer = Lt.GetType("LTools.Core.Ai.McpServer", true)!;
        Type apiHost = Lt.GetType("LTools.Features.Api.ApiHost", true)!;
        var sb = new StringBuilder();
        sb.AppendLine("scenes=" + panel.Global.Scenes.Count);
        sb.AppendLine("actions=" + actions.Count);
        sb.AppendLine("sceneNames=" + string.Join(",", panel.Global.Scenes.Select(s => s.Name)));
        sb.AppendLine("actionNames=" + string.Join(",", actions.Select(a => a.Name)));
        string groupsPath = Path.Combine(root, "configs", "actiongroups.json");
        sb.AppendLine("actionGroups=" + (File.Exists(groupsPath)
            ? ActionGroupSummary(ReadJson<ActionGroupFile>(groupsPath))
            : ""));
        sb.AppendLine("aiEnabled=" + (AiPrefGet(root, "enabled") == true ? "true" : "false"));
        sb.AppendLine("aiAllowRealRun=" + (AiPrefGet(root, "allowRealRun") == true ? "true" : "false"));
        sb.AppendLine("aiPort=" + AiPrefGetInt(root, "port"));
        sb.AppendLine("apiEnabled=" + (ApiPrefGet(root, "enabled") == true ? "true" : "false"));
        sb.AppendLine("apiAllowExec=" + (ApiPrefGet(root, "allowExec") == true ? "true" : "false"));
        sb.AppendLine("apiPort=" + ApiPrefGetInt(root, "port"));
        sb.AppendLine("mcpRunning=" + (Convert.ToBoolean(GetStatic(mcpServer, "IsRunning")) ? "true" : "false"));
        sb.AppendLine("mcpRunningPort=" + Convert.ToInt32(GetStatic(mcpServer, "RunningPort")));
        sb.AppendLine("apiRunning=" + (Convert.ToBoolean(GetStatic(apiHost, "IsRunning")) ? "true" : "false"));
        sb.AppendLine("apiRunningPort=" + Convert.ToInt32(GetStatic(apiHost, "RunningPort")));
        if (saved != null) sb.AppendLine("saved=" + (saved.Value ? "true" : "false"));
        return sb.ToString();
    }

    // ============ 断言：备份内每个文件都已逐字节还到数据根 ============

    private static void AssertArchiveRestored(string archivePath, string targetRoot, HashSet<string> items)
    {
        using ZipArchive zip = ZipFile.OpenRead(archivePath);
        int files = 0, mismatches = 0, missing = 0;
        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            if (entry.FullName == "manifest.json") continue;
            if (entry.FullName.EndsWith("/", StringComparison.Ordinal)) continue;
            if (entry.FullName.Replace('\\', '/').EndsWith("worker.token", StringComparison.OrdinalIgnoreCase))
                continue;
            // AI / 本地接口偏好文件导入时合并本机令牌，按字段单独断言（见上方）
            if (entry.FullName is "ai/mcp.json" or "api/api.json") continue;
            string path = Path.Combine(targetRoot, entry.FullName.Replace('/', Path.DirectorySeparatorChar));
            files++;
            if (!File.Exists(path)) { missing++; continue; }
            using Stream input = entry.Open();
            using var ms = new MemoryStream();
            input.CopyTo(ms);
            if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(ms.GetBuffer().AsSpan(0, (int)ms.Length)))
                mismatches++;
        }
        Check("备份内全部文件逐字节还到临时数据根", missing == 0 && mismatches == 0,
            $"files={files} missing={missing} mismatch={mismatches}");
        if (items.Contains("core"))
            Check("旧默认动作内容已移除",
                !File.Exists(Path.Combine(targetRoot, "actions", OldActionId, "files", "old.txt")));
        else
            Check("备份未包含 core，旧动作保持不动",
                File.Exists(Path.Combine(targetRoot, "actions", OldActionId, "files", "old.txt")));
        if (items.Contains("guides"))
            Check("旧指南标记已移除", !Directory.Exists(Path.Combine(targetRoot, "guides", "old-guide")));
        else
            Check("备份未包含 guides，旧指南保持不动",
                Directory.Exists(Path.Combine(targetRoot, "guides", "old-guide")));
        if (items.Contains("captures"))
            Check("旧采集标记已移除", !Directory.Exists(Path.Combine(targetRoot, "captures", "old")));
        else
            Check("备份未包含 captures，旧采集保持不动",
                Directory.Exists(Path.Combine(targetRoot, "captures", "old")));
        if (items.Contains("pins"))
            Check("旧贴图标记已移除", !Directory.Exists(Path.Combine(targetRoot, "pins", "old")));
        else
            Check("备份未包含 pins，旧贴图保持不动",
                Directory.Exists(Path.Combine(targetRoot, "pins", "old")));
        if (items.Contains("notes"))
            Check("旧速记标记已移除", !File.Exists(Path.Combine(targetRoot, "速记", "OLD.md")));
        else
            Check("备份未包含 notes，旧速记保持不动",
                File.Exists(Path.Combine(targetRoot, "速记", "OLD.md")));
    }

    private static void AssertArchivePreferenceSanitized(string archivePath)
    {
        using ZipArchive zip = ZipFile.OpenRead(archivePath);
        ZipArchiveEntry? ai = zip.GetEntry("ai/mcp.json");
        ZipArchiveEntry? api = zip.GetEntry("api/api.json");
        Check("备份包含 ai/mcp.json 偏好", ai != null);
        Check("备份包含 api/api.json 偏好", api != null);
        string aiText = ReadEntryText(ai);
        string apiText = ReadEntryText(api);
        Check("备份里的 AI 偏好不带令牌 / 最近错误",
            !aiText.Contains("lt_", StringComparison.Ordinal)
            && !aiText.Contains("token", StringComparison.OrdinalIgnoreCase)
            && !aiText.Contains("lastError", StringComparison.OrdinalIgnoreCase)
            && aiText.Contains("allowRealRun", StringComparison.OrdinalIgnoreCase),
            aiText);
        Check("备份里的本地接口偏好不带令牌 / 最近错误",
            !apiText.Contains("la_", StringComparison.Ordinal)
            && !apiText.Contains("token", StringComparison.OrdinalIgnoreCase)
            && !apiText.Contains("lastError", StringComparison.OrdinalIgnoreCase)
            && apiText.Contains("allowExec", StringComparison.OrdinalIgnoreCase),
            apiText);
        Check("知识包 / 审计 / 调试日志不进备份",
            zip.Entries.All(e => !e.FullName.StartsWith("ai/knowledge", StringComparison.OrdinalIgnoreCase)
                                 && !e.FullName.Equals("ai/audit.log", StringComparison.OrdinalIgnoreCase)
                                 && !e.FullName.Equals("api/audit.jsonl", StringComparison.OrdinalIgnoreCase)),
            string.Join(",", zip.Entries.Select(e => e.FullName).Where(n => n.StartsWith("ai/") || n.StartsWith("api/"))));
    }

    private static string ReadEntryText(ZipArchiveEntry? entry)
    {
        if (entry == null) return "";
        using Stream stream = entry.Open();
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static bool? AiPrefGet(string root, string name) => PrefBool(root, "ai", "mcp.json", name);
    private static bool? ApiPrefGet(string root, string name) => PrefBool(root, "api", "api.json", name);
    private static int AiPrefGetInt(string root, string name) => PrefInt(root, "ai", "mcp.json", name);
    private static int ApiPrefGetInt(string root, string name) => PrefInt(root, "api", "api.json", name);
    private static string AiPrefGetText(string root, string name) => PrefText(root, "ai", "mcp.json", name);
    private static string ApiPrefGetText(string root, string name) => PrefText(root, "api", "api.json", name);

    private static JsonElement PrefElement(string root, string dir, string file)
    {
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, dir, file), Encoding.UTF8));
        return doc.RootElement.Clone();
    }

    private static bool? PrefBool(string root, string dir, string file, string name)
    {
        JsonElement rootEl = PrefElement(root, dir, file);
        return rootEl.TryGetProperty(name, out JsonElement value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : null;
    }

    private static int PrefInt(string root, string dir, string file, string name)
    {
        JsonElement rootEl = PrefElement(root, dir, file);
        return rootEl.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number
            ? value.GetInt32()
            : -1;
    }

    private static string PrefText(string root, string dir, string file, string name)
    {
        JsonElement rootEl = PrefElement(root, dir, file);
        return rootEl.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";
    }

    private static object? Prop(object? target, string name) =>
        target?.GetType().GetProperty(name, Any)?.GetValue(target);

    private static HashSet<string> ReadArchiveItems(string archivePath)
    {
        using ZipArchive zip = ZipFile.OpenRead(archivePath);
        ZipArchiveEntry entry = zip.GetEntry("manifest.json")
            ?? throw new InvalidDataException("备份缺少 manifest.json");
        using Stream stream = entry.Open();
        using JsonDocument doc = JsonDocument.Parse(stream);
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (doc.RootElement.TryGetProperty("items", out JsonElement arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in arr.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object
                    && item.TryGetProperty("id", out JsonElement id)
                    && id.ValueKind == JsonValueKind.String)
                    set.Add(id.GetString() ?? "");
            }
        }
        return set;
    }

    // ============ 旧目标数据根 ============

    private static void BuildOldTarget(string root)
    {
        WriteConfig(root, "settings.json", new SettingsFile
        {
            ShowRunIndicator = true,
            Logging = new LogConfig { Enabled = true },
            Screenshot = new ScreenshotFile { DelaySeconds = 3 },
            Share = new ShareOptions
            {
                Running = false,
                Port = 45868,
                Inbound = ShareInbound.allow,
                DeviceName = "旧共享名",
            },
        });
        WriteConfig(root, "ui.json", new UiStateFile { LastNavPage = "actions" });
        WriteConfig(root, "hotkeys.json", new HotkeyFile { SeedVersion = 1 });
        WriteConfig(root, "floating.json", new FloatingFile
        {
            Floating = new FloatingConfig { Preferences = new FloatingPreferencesDto { MaxItems = 5 } },
        });
        WriteConfig(root, "macros.json", new MacroFile { Macros = new MacroConfig { DefaultSpeed = 0.5 } });
        WriteConfig(root, "triggers.json", new TriggersFile { Enabled = false });
        WriteConfig(root, "panel.json", new PanelFile
        {
            Panel = new PanelConfig
            {
                Global = new PanelAreaDto
                {
                    Scenes =
                    {
                        new PanelSceneDto
                        {
                            Id = OldSceneId, Name = "旧场景", Groups =
                            {
                                new PanelGroupDto { Id = OldGroupId, Name = "旧分组", Actions = { OldActionId } },
                            },
                        },
                    },
                    ActiveSceneId = OldSceneId,
                },
            },
        });
        WriteConfig(root, "actiongroups.json", new ActionGroupFile
        {
            Groups =
            {
                new ActionGroupDto
                {
                    Id = "01magroupold00000000000001",
                    Name = "旧动作组",
                    Description = "旧说明",
                    ActionIds = { OldActionId },
                },
            },
        });
        WriteAction(root, new ActionDto
        {
            Id = OldActionId, Name = "旧动作", Icon = "app",
            Program = new ActionProgram { Id = OldActionId, Name = "旧动作", Icon = "app" },
        });
        WriteText(Path.Combine(root, "actions", OldActionId, "files", "old.txt"), "old");
        WriteText(Path.Combine(root, "resources", "OLD.txt"), "old");
        WriteText(Path.Combine(root, "速记", "OLD.md"), "old");
        WriteText(Path.Combine(root, "guides", "old-guide", "old.txt"), "old");
        WriteText(Path.Combine(root, "staging", "old-draft", "program.json"), "{}");
        WriteText(Path.Combine(root, "state", "old.txt"), "old");
        WriteText(Path.Combine(root, "state", "worker.token"), OldToken);
        WriteText(Path.Combine(root, "ai", "mcp.json"),
            "{\"enabled\":false,\"port\":48776,\"token\":\"" + OldAiToken +
            "\",\"allowRealRun\":false}");
        WriteText(Path.Combine(root, "ai", "knowledge", "local.md"), "local knowledge");
        WriteText(Path.Combine(root, "ai", "audit.log"), "local audit");
        WriteText(Path.Combine(root, "api", "api.json"),
            "{\"enabled\":false,\"allowExec\":false,\"port\":48777,\"token\":\"" + OldApiToken + "\"}");
        WriteText(Path.Combine(root, "api", "audit.jsonl"), "local audit");
        WriteText(Path.Combine(root, "subactions", "old.json"), "{}");
        WriteText(Path.Combine(root, "captures", "old", "old.txt"), "old");
        WriteText(Path.Combine(root, "pins", "old", "old.txt"), "old");
        WriteText(Path.Combine(root, "icons", "old.png"), "old");
    }

    // ============ 小工具 ============

    private static void WriteConfig<T>(string root, string name, T value)
    {
        string dir = Path.Combine(root, "configs");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, name), JsonSerializer.Serialize(value, JsonOpt), new UTF8Encoding(false));
    }

    private static void WriteAction(string root, ActionDto action)
    {
        string dir = Path.Combine(root, "actions", action.Id);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "action.json"), JsonSerializer.Serialize(action, JsonOpt),
            new UTF8Encoding(false));
    }

    private static T ReadJson<T>(string path) =>
        JsonSerializer.Deserialize<T>(File.ReadAllText(path, Encoding.UTF8), JsonReadOpt)
        ?? throw new InvalidDataException("读不出来：" + path);

    private static string ActionGroupSummary(ActionGroupFile file) =>
        string.Join(";", file.Groups.Select(g =>
            $"{g.Name}|{g.Description}|{string.Join(",", g.ActionIds)}"));

    private static bool ArchiveHasEntry(string archivePath, string name)
    {
        using ZipArchive zip = ZipFile.OpenRead(archivePath);
        return zip.GetEntry(name) != null;
    }

    private static T ReadArchiveConfig<T>(string archivePath, string fileName)
    {
        using ZipArchive zip = ZipFile.OpenRead(archivePath);
        ZipArchiveEntry entry = zip.GetEntry("configs/" + fileName)
            ?? throw new InvalidDataException("备份缺少 configs/" + fileName);
        using Stream stream = entry.Open();
        return JsonSerializer.Deserialize<T>(stream, JsonReadOpt)
            ?? throw new InvalidDataException("备份里的 " + fileName + " 解析失败");
    }

    private static UiStateFile UiStoreRead(string anchor) => ReadJson<UiStateFile>(Path.Combine(Path.GetDirectoryName(anchor)!, "configs", "ui.json"));

    private static int NormalizeDelay(int? seconds)
    {
        int v = seconds ?? 3;
        if (v <= 0) v = 3;
        return Math.Clamp(v, 1, 10);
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

    private static void SetDataRoot(string root)
    {
        Type appPaths = Lt.GetType("LTools.Core.AppPaths", true)!;
        appPaths.GetMethod("IsolateDataRoot", Any)!.Invoke(null, new object[] { root });
    }

    private static object? CallStatic(Type type, string name, params object?[] args) =>
        Find(type, name, args.Length).Invoke(null, args);

    private static object? CallInstance(object target, string name, params object?[] args) =>
        Find(target.GetType(), name, args.Length).Invoke(target, args);

    private static MethodInfo Find(Type type, string name, int count) =>
        type.GetMethods(Any).FirstOrDefault(m => m.Name == name && m.GetParameters().Length == count)
        ?? throw new MissingMethodException(type.Name + "." + name + "/" + count);

    private static object? GetStatic(Type type, string name) =>
        type.GetProperty(name, Any)!.GetValue(null);

    private static object AwaitTask(object? taskObject, int timeoutMs)
    {
        if (taskObject is not Task task) throw new InvalidOperationException("不是 Task");
        var sw = Stopwatch.StartNew();
        while (!task.IsCompleted && sw.ElapsedMilliseconds < timeoutMs) Pump(20);
        if (!task.IsCompleted) throw new TimeoutException("任务超时");
        task.GetAwaiter().GetResult();
        return task.GetType().GetProperty("Result")?.GetValue(task) ?? "";
    }

    private static int IntProp(object target, string name) =>
        (int)(target.GetType().GetProperty(name, Any)?.GetValue(target) ?? -1);

    private static string StrProp(object target, string name) =>
        target.GetType().GetProperty(name, Any)?.GetValue(target)?.ToString() ?? "";

    private static bool SamePath(string? a, string? b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
        static string Norm(string p) => Path.GetFullPath(p).TrimEnd('\\', '/');
        return string.Equals(Norm(a), Norm(b), StringComparison.OrdinalIgnoreCase);
    }

    private static Button? FindRowButton(ListBox list, object item, string content)
    {
        list.ApplyTemplate();
        list.ScrollIntoView(item);
        list.UpdateLayout();
        Pump(60);
        list.UpdateLayout();
        int index = list.Items.IndexOf(item);
        DependencyObject? container = list.ItemContainerGenerator.ContainerFromItem(item) as DependencyObject
            ?? (index >= 0 ? list.ItemContainerGenerator.ContainerFromIndex(index) as DependencyObject : null);
        if (container == null) return null;
        if (container is FrameworkElement fe) fe.ApplyTemplate();
        return FindButton(container, content) ?? FindButton(list, content);
    }

    private static Button? FindButton(DependencyObject root, string content)
    {
        if (root is Button b && Equals(b.Content, content)) return b;
        if (root is FrameworkElement fe) fe.ApplyTemplate();
        foreach (object child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is not DependencyObject dep) continue;
            Button? found = FindButton(dep, content);
            if (found != null) return found;
        }
        if (root is not Visual && root is not System.Windows.Media.Media3D.Visual3D) return null;
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            Button? found = FindButton(VisualTreeHelper.GetChild(root, i), content);
            if (found != null) return found;
        }
        return null;
    }

    /// <summary>点按钮触发模态 ConfirmDialog 时自动点指定按钮；inspect 在关闭前检查确认框。</summary>
    private static void ClickWithConfirm(Button? button, string confirmButton, Action<Window>? inspect = null)
    {
        if (button == null) return;
        DispatcherTimer? timer = null;
        timer = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Send, (_, _) =>
        {
            Window? dlg = Application.Current.Windows.OfType<Window>()
                .FirstOrDefault(w => w.GetType().Name == "ConfirmDialog" && w.IsVisible);
            if (dlg == null) return;
            timer!.Stop();
            try { inspect?.Invoke(dlg); }
            catch (Exception ex) { Check("驱动确认框未抛异常", false, ex.ToString()); }
            finally
            {
                (dlg.FindName(confirmButton) as Button)?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
        }, Dispatcher.CurrentDispatcher);
        timer.Start();
        try { button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
        finally { timer.Stop(); }
        Pump(100);
    }

    private static Dictionary<string, string> WaitChildFile(Process child, string path, string what, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (!File.Exists(path))
        {
            if (child.HasExited)
                throw new InvalidOperationException($"子进程提前退出（{what}，退出码 {child.ExitCode}）");
            if (sw.ElapsedMilliseconds > timeoutMs)
                throw new TimeoutException($"等待子进程超时（{what}）");
            Thread.Sleep(30);
        }

        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
        {
            int eq = line.IndexOf('=');
            if (eq > 0) map[line[..eq]] = line[(eq + 1)..];
        }
        return map;
    }

    private static void Pump(int ms)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Math.Max(1, ms)) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static List<string> TextBlocks(DependencyObject? root)
    {
        var result = new List<string>();
        if (root == null) return result;
        void Walk(DependencyObject node)
        {
            if (node is TextBlock tb && !string.IsNullOrEmpty(tb.Text)) result.Add(tb.Text);
            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++) Walk(VisualTreeHelper.GetChild(node, i));
        }
        Walk(root);
        return result;
    }

    private static int TileButtons(DependencyObject? root)
    {
        if (root == null) return 0;
        int count = 0;
        void Walk(DependencyObject node)
        {
            if (node is Button btn && btn.Tag is { } tag
                && tag.GetType().Name == "PanelTileRef") count++;
            int n = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < n; i++) Walk(VisualTreeHelper.GetChild(node, i));
        }
        Walk(root);
        return count;
    }

    private static void CaptureWindow(Window window, string name)
    {
        try
        {
            window.UpdateLayout();
            int w = Math.Max(1, (int)Math.Ceiling(window.ActualWidth));
            int h = Math.Max(1, (int)Math.Ceiling(window.ActualHeight));
            if (w <= 1 || h <= 1) return;
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(window);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(rtb));
            using FileStream fs = File.Create(Path.Combine(_outDir, name));
            encoder.Save(fs);
        }
        catch (Exception ex)
        {
            Check("界面快照失败（不挡结果）", false, ex.Message);
        }
    }

    private static void Check(string name, bool ok, string? detail = null)
    {
        if (ok) _pass++;
        else _fail++;
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}{(string.IsNullOrEmpty(detail) ? "" : $"  [{detail}]")}");
    }
}
