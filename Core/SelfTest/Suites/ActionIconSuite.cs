using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LTools.Core.Apps;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Features.Panel;
using LTools.Views;
using LTools.Views.Controls;

namespace LTools.Core.SelfTest;

/// <summary>
/// 动作内置图标：60 个键的顺序 / 标签、Phosphor Bold / Regular Geometry 资源
/// （Themes/ActionIcons.xaml、Themes/ActionIconsRegular.xaml）、按字重解析与回退、未知键回退 app。
/// 只读资源与纯数据，不开窗口。
/// </summary>
internal static class ActionIconSuite
{
    private static readonly string[] ExpectedOrder =
    {
        "app", "file", "folder", "link", "terminal", "script", "note", "search", "magnifier", "pin",
        "help", "settings", "composite", "sub", "send", "keyboard", "mouse", "window", "record", "play",
        "pause", "stop", "return", "home", "back", "forward", "up", "refresh", "globe", "star",
        "calculator", "calendar", "clock", "camera", "mail", "contact", "phone", "message", "music", "video",
        "image", "print", "download", "upload", "save", "delete", "add", "edit", "copy", "paste",
        "filter", "text", "clickText", "confirm", "power", "noteRead", "list", "panel", "stash", "backup",
    };

    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("actionIcon", "图标目录：60 键顺序 / 标签 / 默认键 / 旧字形兼容", Catalog));
        cases.Add(new("actionIcon", "Phosphor 资源：Bold / Regular 各 60 键冻结非空 StreamGeometry", Geometry));
        cases.Add(new("actionIcon", "字重解析：空值 / 未知键回退 app，缺 Regular 回退 Bold", Fallback));
        cases.Add(new("actionIcon", "控件字重：ActionIconView 默认 Bold，Weight 变更触发重绘", ViewWeight));
        cases.Add(new("actionIcon", "磁贴尺寸：常规槽 36 / 24 Regular，紧凑槽 26 / 15 Bold，角标留在槽内", TileRules));
        cases.Add(new("actionIcon", "目标图标：ActionIconRef 提取 / target 仅目标类有效 / 回退链", TargetResolution));
        cases.Add(new("actionIcon", "shell 缓存键：规范化 / mtime+size 变化 / 目录与包会话键", CacheKeys));
    }

    private static void Catalog()
    {
        Check.Equal(60, IconCatalog.Names.Count, "60 个图标键");
        Check.Equal(ExpectedOrder.Length, IconCatalog.Names.Count, "目录与断言键数一致");
        for (int i = 0; i < ExpectedOrder.Length; i++)
            Check.Equal(ExpectedOrder[i], IconCatalog.Names[i], $"第 {i + 1} 个键的顺序与名称不变");
        Check.Equal("app", IconCatalog.Default, "默认键 app");
        Check.Equal("app", IconCatalog.Names[0], "app 是第一个键");

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string key in IconCatalog.Names)
        {
            Check.True(seen.Add(key), $"键 {key} 不重复");
            Check.False(string.IsNullOrWhiteSpace(IconCatalog.LabelOf(key)), $"{key} 有中文标签");
            Check.True(IconCatalog.Contains(key), $"{key} 被 Contains 收录");
        }

        Check.True(IconCatalog.Contains(IconCatalog.Missing), "缺失引用兜底键在目录里");
        Check.False(IconCatalog.Contains(null), "null 不是图标键");
        Check.False(IconCatalog.Contains(""), "空串不是图标键");
        Check.False(IconCatalog.Contains("no-such-icon"), "未知键不是图标键");
        Check.Equal("代码", IconCatalog.LabelOf("script"), "script 显示名");
        Check.Equal("应用 / 窗口", IconCatalog.LabelOf("app"), "app 显示名");
        Check.Equal("", IconCatalog.LabelOf("no-such-icon"), "未知键标签为空");

        // 未迁移的 12px 菜单 / 动作单元工具箱还走旧 MDL2 字形，回退口径保持 app。
        Check.True(IconCatalog.TryGet("app", out string? glyph), "旧字形仍能取到 app");
        Check.False(string.IsNullOrEmpty(glyph), "旧 app 字形非空");
        Check.False(IconCatalog.TryGet("no-such-icon", out string? missing), "旧字形不认未知键");
        Check.Equal(null, missing, "未知键旧字形为 null");
        Check.Equal(IconCatalog.GetGlyph("app"), IconCatalog.GetGlyph("no-such-icon"), "旧字形未知键回退 app");
    }

    private static void Geometry()
    {
        foreach (ActionIconWeight weight in new[] { ActionIconWeight.Bold, ActionIconWeight.Regular })
        {
            int resolved = 0;
            foreach (string key in IconCatalog.Names)
            {
                string label = weight + "/" + key;
                Check.True(ActionIconResolver.TryResolve(key, weight, out Geometry? geometry), label + " resolved");
                if (geometry == null) continue;

                Check.True(geometry is StreamGeometry, label + " StreamGeometry");
                Check.True(geometry.IsFrozen, label + " frozen");
                Check.False(geometry.Bounds.IsEmpty, label + " non-empty");
                Check.True(geometry.Bounds.Width > 0 && geometry.Bounds.Height > 0, label + " positive bounds");
                if (geometry is StreamGeometry stream)
                    Check.Equal(FillRule.Nonzero, stream.FillRule, label + " Nonzero");
                Check.True(geometry.Bounds.Left >= -0.5 && geometry.Bounds.Top >= -0.5 &&
                           geometry.Bounds.Right <= 256.5 && geometry.Bounds.Bottom <= 256.5,
                    label + " inside 256 viewBox");
                resolved++;
            }

            Check.Equal(60, resolved, weight + " 60 keys resolved");
        }

        Check.False(ReferenceEquals(ActionIconResolver.Resolve("app", ActionIconWeight.Bold),
            ActionIconResolver.Resolve("app", ActionIconWeight.Regular)), "Bold/Regular separated");
    }

    private static void Fallback()
    {
        Geometry boldApp = ActionIconResolver.Resolve("app", ActionIconWeight.Bold);
        Geometry regularApp = ActionIconResolver.Resolve("app", ActionIconWeight.Regular);

        Check.True(ActionIconResolver.TryResolve("app", ActionIconWeight.Bold, out Geometry? boldDirect), "bold app direct");
        Check.True(ReferenceEquals(boldApp, boldDirect), "bold app cached");
        Check.True(ActionIconResolver.TryResolve("app", ActionIconWeight.Regular, out Geometry? regularDirect), "regular app direct");
        Check.True(ReferenceEquals(regularApp, regularDirect), "regular app cached");
        Check.False(ReferenceEquals(boldApp, regularApp), "bold and regular differ");

        foreach (ActionIconWeight weight in new[] { ActionIconWeight.Bold, ActionIconWeight.Regular })
        {
            Geometry app = weight == ActionIconWeight.Bold ? boldApp : regularApp;
            Check.True(ReferenceEquals(app, ActionIconResolver.Resolve(null, weight)), weight + " null -> app");
            Check.True(ReferenceEquals(app, ActionIconResolver.Resolve("", weight)), weight + " empty -> app");
            Check.True(ReferenceEquals(app, ActionIconResolver.Resolve("no-such-icon", weight)), weight + " unknown -> app");
            Check.False(ActionIconResolver.TryResolve("no-such-icon", weight, out Geometry? unknown), weight + " unknown TryResolve false");
            Check.Equal(null, unknown, weight + " unknown TryResolve null");
            Check.False(ActionIconResolver.TryResolve(null, weight, out _), weight + " null TryResolve false");
        }

        // Missing Regular resource falls back to Bold per key, then to app.
        var bold = new Dictionary<string, Geometry>(StringComparer.Ordinal)
        {
            ["app"] = boldApp,
            ["star"] = ActionIconResolver.Resolve("star", ActionIconWeight.Bold),
        };
        var partialRegular = new Dictionary<string, Geometry>(StringComparer.Ordinal)
        {
            ["app"] = regularApp,
        };
        var emptyRegular = new Dictionary<string, Geometry>(StringComparer.Ordinal);

        Check.True(ReferenceEquals(ActionIconResolver.ResolveCore("star", ActionIconWeight.Regular, bold, partialRegular), bold["star"]),
            "missing key in Regular falls back Bold");
        Check.True(ReferenceEquals(ActionIconResolver.ResolveCore("star", ActionIconWeight.Regular, bold, emptyRegular), bold["star"]),
            "missing Regular dictionary falls back Bold");
        Check.True(ReferenceEquals(ActionIconResolver.ResolveCore("no-such", ActionIconWeight.Regular, bold, partialRegular), regularApp),
            "unknown key uses Regular app when available");
        Check.True(ReferenceEquals(ActionIconResolver.ResolveCore("no-such", ActionIconWeight.Regular, bold, emptyRegular), boldApp),
            "missing Regular app falls back Bold app");
        Check.True(ReferenceEquals(ActionIconResolver.ResolveCore("star", ActionIconWeight.Bold, bold, partialRegular), bold["star"]),
            "Bold ignores Regular");
        Check.True(ReferenceEquals(ActionIconResolver.ResolveCore(null, ActionIconWeight.Regular, bold, emptyRegular), boldApp),
            "null key with empty Regular falls back Bold app");
    }

    private static void ViewWeight()
    {
        var view = new ActionIconView();
        Check.Equal(ActionIconWeight.Bold, view.Weight, "default weight Bold");
        Check.Equal(ActionIconRef.FromKey("app"), view.IconRef, "default IconRef app");

        Check.True(ActionIconView.WeightProperty.GetMetadata(typeof(ActionIconView)) is FrameworkPropertyMetadata,
            "Weight metadata is FrameworkPropertyMetadata");
        if (ActionIconView.WeightProperty.GetMetadata(typeof(ActionIconView)) is FrameworkPropertyMetadata meta)
            Check.True(meta.AffectsRender, "Weight metadata affects render");

        view.Weight = ActionIconWeight.Regular;
        Check.Equal(ActionIconWeight.Regular, view.Weight, "weight switch to Regular");
        Check.False(ReferenceEquals(
            ActionIconResolver.Resolve(view.IconRef, view.Weight),
            ActionIconResolver.Resolve(view.IconRef, ActionIconWeight.Bold)), "Regular view resolves Regular geometry");
    }

    private static void TileRules()
    {
        MethodInfo tileContent = typeof(SuperPanelWindow).GetMethod("TileContent", BindingFlags.NonPublic | BindingFlags.Static)!;
        var badge = new Border { Width = 8, Height = 8 };
        StackPanel normal = (StackPanel)tileContent.Invoke(null, new object?[] { null, false, badge })!;
        Grid normalSlot = (Grid)normal.Children[0];
        Check.Equal(36.0, normalSlot.Width, "normal slot width 36");
        Check.Equal(36.0, normalSlot.Height, "normal slot height 36");
        Check.Equal(2, normalSlot.Children.Count, "normal slot has icon and run badge");
        Check.True(ReferenceEquals(normalSlot.Children[1], badge), "run badge sits in icon slot");
        var normalIcon = (ActionIconView)normalSlot.Children[0];
        Check.Equal(24.0, normalIcon.Width, "normal icon 24");
        Check.Equal(24.0, normalIcon.Height, "normal icon 24 height");
        Check.Equal(ActionIconWeight.Regular, normalIcon.Weight, "normal icon Regular");

        StackPanel compact = (StackPanel)tileContent.Invoke(null, new object?[] { null, true, null })!;
        Grid compactSlot = (Grid)compact.Children[0];
        Check.Equal(26.0, compactSlot.Width, "compact slot width 26");
        Check.Equal(26.0, compactSlot.Height, "compact slot height 26");
        var compactIcon = (ActionIconView)compactSlot.Children[0];
        Check.Equal(15.0, compactIcon.Width, "compact icon 15");
        Check.Equal(15.0, compactIcon.Height, "compact icon 15 height");
        Check.Equal(ActionIconWeight.Bold, compactIcon.Weight, "compact icon Bold");
        Check.Equal(2, compact.Children.Count, "compact tile has slot and label");
    }

    private static void TargetResolution()
    {
        var openFile = SimpleActions.Find(SimpleActions.OpenFile)!;
        var openFolder = SimpleActions.Find(SimpleActions.OpenFolder)!;
        var launchApp = SimpleActions.Find(SimpleActions.LaunchApp)!;
        var openUrl = SimpleActions.Find(SimpleActions.OpenUrl)!;

        var fileProgram = SimpleActions.Build(openFile,
            Dict(("path", @"C:\__ltools_no_such_dir__\季度报表.xlsx")));
        var fileAction = new ActionDto
        {
            Name = "季度报表",
            Icon = "target",
            SimpleKind = SimpleActions.OpenFile,
            Program = fileProgram,
        };
        fileProgram.Icon = "target";

        ActionIconRef fileRef = ActionIconRef.ForAction(fileAction);
        Check.Equal("target", fileRef.Key, "简单动作图标键保留 target");
        Check.Equal(SimpleActions.OpenFile, fileRef.TargetKind, "打开文件带出目标种类");
        Check.Equal(@"C:\__ltools_no_such_dir__\季度报表.xlsx", fileRef.Target, "打开文件目标取步骤 path");
        Check.Equal("file", ActionIconResolver.FallbackKey(fileRef), "xlsx 目标缺失回退 file");
        Check.Equal("app", ActionIconResolver.FallbackKey(ActionIconRef.FromKey("target")), "裸 target 没有目标类上下文 → app");
        Check.True(ReferenceEquals(ActionIconResolver.Resolve("app", ActionIconWeight.Bold),
            ActionIconResolver.Resolve("target", ActionIconWeight.Bold)), "target without context falls back app");
        Check.True(ReferenceEquals(ActionIconResolver.Resolve("file", ActionIconWeight.Bold),
            ActionIconResolver.Resolve(fileRef, ActionIconWeight.Bold)), "missing target geometry follows fallback key (Bold)");
        Check.True(ReferenceEquals(ActionIconResolver.Resolve("file", ActionIconWeight.Regular),
            ActionIconResolver.Resolve(fileRef, ActionIconWeight.Regular)), "missing target geometry follows fallback key (Regular)");

        var missingPlan = ActionIconResolver.Plan(fileRef);
        Check.True(missingPlan.TargetRequested, "目标类 target 标记为请求目标图标");
        Check.Equal(null, missingPlan.Query, "目标不存在 → 不请求 shell 提取，直接回退");
        Check.Equal("file", missingPlan.FallbackKey, "缺失计划里的回退键正确");

        // 非目标类 / 组合动作的 target：解析回退 app，不触发 shell 请求。
        ActionIconRef urlRef = ActionIconRef.ForAction(new ActionDto
        {
            Name = "网址",
            Icon = "target",
            SimpleKind = SimpleActions.OpenUrl,
            Program = SimpleActions.Build(openUrl, Dict(("url", "https://example.com"))),
        });
        Check.Equal("app", ActionIconResolver.FallbackKey(urlRef), "非目标类简单动作的 target 回退 app");
        Check.False(ActionIconResolver.Plan(urlRef).TargetRequested, "非目标类 target 不请求 shell 图标");
        Check.Equal("app", ActionIconResolver.FallbackKey(ActionIconRef.ForAction(new ActionDto { Icon = "target" })),
            "组合动作残留 target 回退 app");

        // 显式内置图标不受简单动作目标影响。
        ActionIconRef explicitRef = ActionIconRef.ForAction(new ActionDto
        {
            Icon = "star",
            SimpleKind = SimpleActions.OpenFile,
            Program = fileProgram,
        });
        Check.Equal("star", explicitRef.Key, "显式内置键保留");
        Check.Equal(null, explicitRef.TargetKind, "显式图标不带目标上下文");
        Check.Equal("star", ActionIconResolver.FallbackKey(explicitRef), "显式图标回退是自己");

        // 目标种类 → 回退链。
        Check.Equal("image", ActionIconResolver.FallbackKey(
            new ActionIconRef("target", SimpleActions.OpenFile, @"C:\x\shot.PNG")), "png → image");
        Check.Equal("script", ActionIconResolver.FallbackKey(
            new ActionIconRef("target", SimpleActions.OpenFile, @"C:\x\run.ps1")), "ps1 → script");
        Check.Equal("note", ActionIconResolver.FallbackKey(
            new ActionIconRef("target", SimpleActions.OpenFile, @"C:\x\readme.md")), "md → note");
        Check.Equal("link", ActionIconResolver.FallbackKey(
            new ActionIconRef("target", SimpleActions.OpenFile, @"C:\x\link.lnk")), "lnk → link");
        Check.Equal("globe", ActionIconResolver.FallbackKey(
            new ActionIconRef("target", SimpleActions.OpenFile, @"C:\x\page.html")), "html → globe");
        Check.Equal("file", ActionIconResolver.FallbackKey(
            new ActionIconRef("target", SimpleActions.OpenFile, @"C:\x\data.bin")), "未知扩展名 → file");
        Check.Equal("folder", ActionIconResolver.FallbackKey(
            new ActionIconRef("target", SimpleActions.OpenFolder, @"C:\Work\项目A")), "打开文件夹回退 folder");
        Check.Equal("app", ActionIconResolver.FallbackKey(
            new ActionIconRef("target", SimpleActions.LaunchApp, @"C:\Tools\app.exe")), "启动程序回退 app");
        Check.Equal("app", ActionIconResolver.FallbackKey(
            new ActionIconRef("target", "unknownKind", @"C:\x\a.txt")), "未知目标种类回退 app");

        // 草稿只有 ActionProgram：目标键 + 单步目标单元时可解析；非目标步骤不解析。
        ActionIconRef programRef = ActionIconRef.ForProgram(fileProgram);
        Check.Equal(SimpleActions.OpenFile, programRef.TargetKind, "Program 目标键识别打开文件步骤");
        Check.Equal(@"C:\__ltools_no_such_dir__\季度报表.xlsx", programRef.Target, "Program 取步骤 path");
        ActionProgram folderProgram = SimpleActions.Build(openFolder, Dict(("path", @"C:\Work\项目A")));
        folderProgram.Icon = "target";
        ActionIconRef folderProgramRef = ActionIconRef.ForProgram(folderProgram);
        Check.Equal(SimpleActions.OpenFolder, folderProgramRef.TargetKind, "Program 目标键识别文件夹步骤");
        ActionProgram launchProgram = SimpleActions.Build(launchApp, Dict(("target", @"C:\Tools\app.exe")));
        launchProgram.Icon = "target";
        ActionIconRef launchProgramRef = ActionIconRef.ForProgram(launchProgram);
        Check.Equal(SimpleActions.LaunchApp, launchProgramRef.TargetKind, "Program 目标键识别启动程序步骤");
        ActionIconRef nonTargetProgram = ActionIconRef.ForProgram(new ActionProgram
        {
            Icon = "target",
            Steps = { Step.Of("flow.delay") },
        });
        Check.Equal(null, nonTargetProgram.TargetKind, "非目标步骤的 target 草稿不带上下文");
        Check.Equal("app", ActionIconResolver.FallbackKey(nonTargetProgram), "非目标步骤 target 回退 app");

        // 真实临时文件 / 目录：存在 → 产生查询；缺失 → 不产生查询（直接走回退）。
        string root = Path.Combine(Path.GetTempPath(), "ltools-icon-plan-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        try
        {
            string file = Path.Combine(root, "preview.png");
            File.WriteAllBytes(file, new byte[] { 1, 2, 3 });
            string folder = Path.Combine(root, "folder");
            Directory.CreateDirectory(folder);

            ActionIconTargetPlan filePlan = ActionIconResolver.Plan(
                new ActionIconRef("target", SimpleActions.OpenFile, file));
            Check.True(filePlan.TargetRequested, "存在的文件请求目标图标");
            Check.True(filePlan.Query is { Kind: ShellIconKind.file, Size: ShellIconCache.ActionSize },
                "打开文件产生文件查询（256px）");
            Check.Equal("image", filePlan.FallbackKey, "文件目标即使存在，回退键仍按扩展名");

            ActionIconTargetPlan folderPlan = ActionIconResolver.Plan(
                new ActionIconRef("target", SimpleActions.OpenFolder, folder));
            Check.True(folderPlan.Query is { Kind: ShellIconKind.folder, Size: ShellIconCache.ActionSize },
                "打开文件夹产生目录查询（256px）");
            Check.Equal("folder", folderPlan.FallbackKey, "目录回退键 folder");

            ActionIconTargetPlan shellPlan = ActionIconResolver.Plan(
                new ActionIconRef("target", SimpleActions.LaunchApp, @"shell:AppsFolder\Microsoft.WindowsNotepad_8wekyb3d8bbwe!App"));
            Check.True(shellPlan.Query is { Kind: ShellIconKind.package, Size: ShellIconCache.ActionSize },
                "启动程序的 shell:AppsFolder 产生包查询");
            Check.Equal("app", shellPlan.FallbackKey, "程序回退键 app");

            ActionIconTargetPlan missingFile = ActionIconResolver.Plan(
                new ActionIconRef("target", SimpleActions.OpenFile, Path.Combine(root, "gone.xlsx")));
            Check.True(missingFile.TargetRequested, "缺失文件仍是目标请求");
            Check.Equal(null, missingFile.Query, "缺失文件不产生 shell 查询");
            Check.Equal("file", missingFile.FallbackKey, "缺失 xlsx 回退 file");

            ActionIconTargetPlan missingFolder = ActionIconResolver.Plan(
                new ActionIconRef("target", SimpleActions.OpenFolder, Path.Combine(root, "goneFolder")));
            Check.Equal(null, missingFolder.Query, "缺失目录不产生 shell 查询");
            Check.Equal("folder", missingFolder.FallbackKey, "缺失目录回退 folder");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* 临时目录 */ }
        }
    }

    private static void CacheKeys()
    {
        const string path = @"c:\work\季度报表.xlsx";
        string key = ShellIconCache.FileKey(path, 100, 200, ShellIconCache.ActionSize);
        Check.Equal(key, ShellIconCache.FileKey(@"C:\Work\季度报表.xlsx", 100, 200, ShellIconCache.ActionSize),
            "同一路径（大小写 / 盘符不同）mtime+size 相同 → 缓存键相同");
        Check.NotEqual(key, ShellIconCache.FileKey(path, 101, 200, ShellIconCache.ActionSize),
            "mtime 变化 → 缓存键变化");
        Check.NotEqual(key, ShellIconCache.FileKey(path, 100, 201, ShellIconCache.ActionSize),
            "size 变化 → 缓存键变化");
        Check.NotEqual(key, ShellIconCache.FileKey(path, 100, 200, ShellIconCache.ListSize),
            "请求尺寸不同 → 缓存键不同");
        Check.NotEqual(key, ShellIconCache.FileKey(@"C:\work\另一个.xlsx", 100, 200, ShellIconCache.ActionSize),
            "路径不同 → 缓存键不同");

        Check.Equal(@"C:\a\b", ShellIconCache.NormalizePath(@" c:\a\b\ "), "路径规范化：去空白 / 末尾分隔符 / 盘符大写");
        Check.Equal(@"C:\", ShellIconCache.NormalizePath(@"c:\"), "盘符根保留分隔符");

        string folderKey = ShellIconCache.FolderKey(@"C:\Work\项目A", ShellIconCache.ActionSize);
        Check.Equal(folderKey, ShellIconCache.FolderKey(@"c:\work\项目A\", ShellIconCache.ActionSize),
            "目录会话键按规范化路径稳定");
        Check.NotEqual(folderKey, ShellIconCache.FolderKey(@"C:\Work\项目A", ShellIconCache.ListSize),
            "目录键区分请求尺寸");

        ShellIconQuery package = ShellIconCache.ForShellItem(
            @" shell:AppsFolder\Microsoft.WindowsNotepad_8wekyb3d8bbwe!App ", ShellIconCache.ActionSize);
        Check.Equal(ShellIconKind.package, package.Kind, "AppsFolder 查询类型为 package");
        Check.Equal(ShellIconCache.PackageKey(@"shell:AppsFolder\Microsoft.WindowsNotepad_8wekyb3d8bbwe!App", ShellIconCache.ActionSize),
            package.CacheKey, "packages 会话键按 shell 路径 + 尺寸");

        // 真实文件 mtime / 长度变化后重新生成不同键。
        string root = Path.Combine(Path.GetTempPath(), "ltools-icon-key-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        try
        {
            string file = Path.Combine(root, "data.txt");
            File.WriteAllText(file, "a");
            ShellIconQuery? first = ShellIconCache.ForExistingFile(file, ShellIconCache.ActionSize);
            Check.True(first != null, "存在的文件能生成查询");
            DateTime stamp = File.GetLastWriteTimeUtc(file);
            File.WriteAllText(file, "abc");
            File.SetLastWriteTimeUtc(file, stamp.AddSeconds(5));
            ShellIconQuery? second = ShellIconCache.ForExistingFile(file, ShellIconCache.ActionSize);
            Check.True(second != null && first != null && first.Value.CacheKey != second.Value.CacheKey,
                "真实文件 size / mtime 变化后缓存键变化");

            ShellIconQuery? folder = ShellIconCache.ForFolder(root, ShellIconCache.ActionSize);
            Check.True(folder is { Kind: ShellIconKind.folder }, "存在的目录能生成目录查询");
            Check.Equal(null, ShellIconCache.ForExistingFile(Path.Combine(root, "missing.txt"), ShellIconCache.ActionSize),
                "不存在的文件不生成查询");
            Check.Equal(null, ShellIconCache.ForFolder(Path.Combine(root, "missing-folder"), ShellIconCache.ActionSize),
                "不存在的目录不生成查询");

            AppEntry packageEntry = new() { Name = "记事本", Target = "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App", Kind = AppKind.package };
            ShellIconQuery appQuery = ShellIconCache.ForAppEntry(packageEntry);
            Check.Equal(ShellIconKind.package, appQuery.Kind, "AppEntry 打包应用生成 package 查询");
            Check.True(appQuery.Target.StartsWith(@"shell:AppsFolder\", StringComparison.Ordinal),
                "AppEntry 打包应用目标拼成 shell:AppsFolder 路径");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* 临时目录 */ }
        }
    }

    private static Dictionary<string, string> Dict(params (string Key, string Value)[] pairs)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in pairs) values[key] = value;
        return values;
    }
}
