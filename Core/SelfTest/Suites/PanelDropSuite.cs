using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LTools.Config;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Features.Panel;

namespace LTools.Core.SelfTest;

/// <summary>
/// 面板「从文件 / 文件夹创建动作」的纯逻辑：名称、图标、步骤参数、去重、跳过、排序。
/// 落位与落盘在 <see cref="PanelDrop.Insert"/> 里，靠手点与面板冒烟；这里只断言「一个路径变成什么动作」。
/// </summary>
internal static class PanelDropSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("panelDrop", "文件 → 1 步「打开文件」（路径 / 工作目录 / 名称 / 图标）", FileAction));
        cases.Add(new("panelDrop", "文件夹 → 1 步「打开文件夹」", FolderAction));
        cases.Add(new("panelDrop", "文件夹排在文件前面，其余按输入顺序", Order));
        cases.Add(new("panelDrop", "同一批里重复的路径只留一个（大小写不敏感）", BatchDuplicates));
        cases.Add(new("panelDrop", "已经有动作的路径 → 跳过并计数", Known));
        cases.Add(new("panelDrop", "不存在的路径 → 跳过并计数", Missing));
        cases.Add(new("panelDrop", "真路径：文件夹不会被当成找不到（默认探测）", RealProbe));
        cases.Add(new("panelDrop", "路径带引号 / 末尾分隔符也能认", Quoted));
        cases.Add(new("panelDrop", "拖入文件 / 文件夹默认 target 图标（回退链仍可按扩展名映射）", Icons));
        cases.Add(new("panelDrop", "名称去扩展名（.gitignore / 无扩展名 / 文件夹名）", Names));
        cases.Add(new("panelDrop", "规范化：去末尾分隔符、盘符根保留", Normalize));
        cases.Add(new("panelDrop", "空输入 → 什么都不建", EmptyInput));
        cases.Add(new("panelDrop", "单动作包 .ltact → 归导入，不建成「打开文件」", LtactImports));
        cases.Add(new("panelDrop", "动作组包 .ltag → 归导入动作组，不挂场景也不建成「打开文件」", LtagImports));
    }

    private static void FileAction()
    {
        PanelDrop.Result result = BuildOne(@"C:\Work\季度报表.xlsx", isDirectory: false);

        Check.Equal(1, result.Actions.Count, "建了 1 个动作");
        ActionDto action = result.Actions[0];
        Check.Equal("季度报表", action.Name, "名称去扩展名");
        Check.Equal("target", action.Icon, "新简单动作默认跟随目标图标");
        Check.Equal("target", action.Program?.Icon, "动作体图标与外层同步为 target");
        Check.Equal(1, action.Program?.Steps.Count ?? 0, "只有 1 步");

        Step step = action.Program!.Steps[0];
        Check.Equal("file", step.Unit, "用「打开文件」");
        Check.Equal("open", step.In["operation"].Literal.AsText(), "operation=open");
        Check.Equal(@"C:\Work\季度报表.xlsx", step.In["path"].Literal.AsText(), "path = 绝对路径");
        Check.Equal(@"C:\Work", step.In["workdir"].Literal.AsText(), "workdir = 所在目录");
        Check.Equal(3, step.In.Count, "只有 operation / path / workdir 三个参数");
        Check.Equal(@"C:\Work\季度报表.xlsx", action.Program.Description, "说明里放全路径");
        Check.Equal(action.Name, action.Program.Name, "动作体名称与外层一致");
        Check.Equal(SimpleActions.OpenFile, action.SimpleKind, "是简单动作（打开文件）");
    }

    private static void FolderAction()
    {
        PanelDrop.Result result = BuildOne(@"C:\Work\项目A", isDirectory: true);

        Check.Equal(1, result.Actions.Count, "建了 1 个动作");
        ActionDto action = result.Actions[0];
        Check.Equal("项目A", action.Name, "名称 = 文件夹名");
        Check.Equal("target", action.Icon, "新文件夹简单动作默认跟随目标图标");
        Check.Equal("target", action.Program?.Icon, "动作体图标与外层同步为 target");

        Step step = action.Program!.Steps[0];
        Check.Equal("file", step.Unit, "用「打开文件夹」");
        Check.Equal("explorerOpen", step.In["operation"].Literal.AsText(), "operation=explorerOpen");
        Check.Equal(@"C:\Work\项目A", step.In["path"].Literal.AsText(), "path = 目录");
        Check.Equal(2, step.In.Count, "只有 operation / path");
        Check.Equal(SimpleActions.OpenFolder, action.SimpleKind, "是简单动作（打开文件夹）");
    }

    private static void Order()
    {
        var fs = new FakeFs
        {
            [@"C:\a\one.txt"] = false,
            [@"C:\a\folder"] = true,
            [@"C:\a\two.txt"] = false,
            [@"C:\a\another"] = true,
        };

        PanelDrop.Result result = PanelDrop.Build(
            new[] { @"C:\a\one.txt", @"C:\a\folder", @"C:\a\two.txt", @"C:\a\another" },
            probe: fs.Probe);

        Check.Equal(4, result.Actions.Count, "4 个都建了");
        Check.Equal("folder", result.Actions[0].Name, "文件夹在前（1）");
        Check.Equal("another", result.Actions[1].Name, "文件夹在前（2）");
        Check.Equal("one", result.Actions[2].Name, "文件按输入顺序（1）");
        Check.Equal("two", result.Actions[3].Name, "文件按输入顺序（2）");
    }

    private static void BatchDuplicates()
    {
        var fs = new FakeFs { [@"C:\a\one.txt"] = false };

        PanelDrop.Result result = PanelDrop.Build(
            new[] { @"C:\a\one.txt", @"C:\a\one.txt", @"c:\A\ONE.TXT" },
            probe: fs.Probe);

        Check.Equal(1, result.Actions.Count, "同一路径只建一个");
        Check.Equal(0, result.Duplicates.Count, "批内重复不算「已有动作」");
    }

    private static void Known()
    {
        var fs = new FakeFs { [@"C:\a\one.txt"] = false, [@"C:\a\two.txt"] = false };
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"c:\a\one.txt" };

        PanelDrop.Result result = PanelDrop.Build(
            new[] { @"C:\a\one.txt", @"C:\a\two.txt" },
            known.Contains, fs.Probe);

        Check.Equal(1, result.Actions.Count, "只建没有的那个");
        Check.Equal("two", result.Actions[0].Name, "留下的是 two");
        Check.Equal(1, result.Duplicates.Count, "已有的记一条");
    }

    private static void Missing()
    {
        var fs = new FakeFs { [@"C:\a\one.txt"] = false };

        PanelDrop.Result result = PanelDrop.Build(
            new[] { @"C:\a\one.txt", @"C:\a\gone.txt" }, probe: fs.Probe);

        Check.Equal(1, result.Actions.Count, "只建存在的");
        Check.Equal(1, result.Missing.Count, "找不到的记一条");
        Check.True(result.Missing[0].EndsWith("gone.txt", StringComparison.OrdinalIgnoreCase), "记的是找不到的那条");
    }

    private static void RealProbe()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-panel-drop-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        try
        {
            string folder = Path.Combine(root, "目录");
            Directory.CreateDirectory(folder);
            string file = Path.Combine(root, "a.txt");
            File.WriteAllText(file, "x");

            PanelDrop.Result result = PanelDrop.Build(new[] { folder, file });
            Check.Equal(2, result.Actions.Count, "目录 + 文件都认");
            Check.Equal(0, result.Missing.Count, "没有找不到的");
            Check.Equal(0, result.Duplicates.Count, "也没有重复");
            Check.Equal("folder", SimpleActions.FallbackIcon(
                    SimpleActions.Find(SimpleActions.OpenFolder)!, folder), "目录排在前面、回退仍是 folder");
            Check.Equal("target", result.Actions[0].Icon, "目录简单动作默认 target");
            Check.Equal("target", result.Actions[1].Icon, "文件简单动作默认 target");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* 临时目录 */ }
        }
    }

    private static void Quoted()
    {
        var fs = new FakeFs { [@"C:\a\one.txt"] = false };

        PanelDrop.Result result = PanelDrop.Build(
            new[] { "  \"C:\\a\\one.txt\"  ", @"C:\a\" }, probe: fs.Probe);

        // 第二项是目录 C:\a，FakeFs 只登记了文件 → 找不到；这里只验第一项被正确剥引号。
        Check.Equal(1, result.Actions.Count, "带引号的路径能认");
        Check.Equal(@"C:\a\one.txt", result.Actions[0].Program!.Steps[0].In["path"].Literal.AsText(), "路径已规范化");
    }

    private static void Icons()
    {
        var fs = new FakeFs
        {
            [@"C:\x\app.exe"] = false,
            [@"C:\x\shot.PNG"] = false,
            [@"C:\x\readme.md"] = false,
            [@"C:\x\run.ps1"] = false,
            [@"C:\x\link.lnk"] = false,
            [@"C:\x\page.html"] = false,
            [@"C:\x\data.bin"] = false,
        };

        PanelDrop.Result result = PanelDrop.Build(
            new[] { @"C:\x\app.exe", @"C:\x\shot.PNG", @"C:\x\readme.md", @"C:\x\run.ps1", @"C:\x\link.lnk", @"C:\x\page.html", @"C:\x\data.bin" },
            probe: fs.Probe);

        var icons = result.Actions.Select(a => a.Icon).ToArray();
        Check.True(icons.All(i => i == "target"), "拖入建的简单动作统一存 target（不再按扩展名写死图标）");

        // PanelDrop.IconFor 迁到 SimpleActions.FallbackIcon 后映射结果不变（目标缺失时的回退链）。
        var kind = SimpleActions.Find(SimpleActions.OpenFile)!;
        var fallback = result.Actions.Select(a => ActionIconResolver.FallbackKey(ActionIconRef.ForAction(a))).ToArray();
        Check.Equal("app", fallback[0], "exe → app");
        Check.Equal("image", fallback[1], "png → image（大小写不敏感）");
        Check.Equal("note", fallback[2], "md → note");
        Check.Equal("script", fallback[3], "ps1 → script");
        Check.Equal("link", fallback[4], "lnk → link");
        Check.Equal("globe", fallback[5], "html → globe");
        Check.Equal("file", fallback[6], "未知扩展名 → file");
        Check.Equal("file", SimpleActions.FallbackIcon(kind, @"C:\x\季度报表.xlsx"), "xlsx → 通用文件");
        Check.Equal("file", SimpleActions.FallbackIcon(kind, ""), "空目标 → 文件");
    }

    private static void Names()
    {
        var fs = new FakeFs
        {
            [@"C:\x\.gitignore"] = false,
            [@"C:\x\LICENSE"] = false,
            [@"C:\x\dir.v2"] = true,
        };

        PanelDrop.Result result = PanelDrop.Build(
            new[] { @"C:\x\.gitignore", @"C:\x\LICENSE", @"C:\x\dir.v2" }, probe: fs.Probe);

        Check.Equal(".gitignore", result.Actions.Single(a => a.Name.Contains("gitignore")).Name, ".gitignore 原样保留");
        Check.Equal("LICENSE", result.Actions.Single(a => a.Name == "LICENSE").Name, "无扩展名原样");
        Check.Equal("dir.v2", result.Actions.Single(a => a.Name == "dir.v2").Name, "文件夹名不剥扩展名");
        Check.Equal(SimpleActions.OpenFolder, result.Actions.Single(a => a.Name == "dir.v2").SimpleKind, "目录标记正确");
    }

    private static void Normalize()
    {
        Check.Equal(@"C:\a\b", PanelDrop.Normalize(@" C:\a\b\ "), "末尾分隔符去掉");
        Check.Equal(@"C:\", PanelDrop.Normalize(@"C:\"), "盘符根保留");
        Check.Equal(@"C:\a\upper", PanelDrop.Normalize(@"c:\A\..\a\upper"), "相对段被规范化");
    }

    private static void EmptyInput()
    {
        PanelDrop.Result result = PanelDrop.Build(Array.Empty<string>());
        Check.True(result.Empty, "空输入什么都不建");
        Check.Equal(0, result.Missing.Count + result.Duplicates.Count, "也没有跳过项");
    }

    /// <summary><c>.ltact</c> 是「导入动作」，不是「用默认程序打开这个文件」。</summary>
    private static void LtactImports()
    {
        string ltact = @"C:\a\季度报告.ltact";
        string text = @"C:\a\readme.txt";
        var fs = new FakeFs { [ltact] = false, [text] = false };

        PanelDrop.Result mixed = PanelDrop.Build(new[] { ltact, text }, probe: fs.Probe);
        Check.Equal(1, mixed.Imports.Count, "老 .ltact 归导入");
        Check.Equal(1, mixed.Actions.Count, "同批普通文件仍建「打开文件」");
        Check.Equal("file", mixed.Actions[0].Program!.Steps[0].Unit, "普通文件没被包成导入");
        Check.Equal("open", mixed.Actions[0].Program!.Steps[0].In["operation"].Literal.AsText(),
            "普通文件是 file 的 open 操作");
        Check.True(mixed.Imports[0].EndsWith(BackupService.ActionExtension, StringComparison.OrdinalIgnoreCase),
            "记的是动作包路径");

        // 大小写不同 = 同一个包，同一批里只导入一次。
        PanelDrop.Result dup = PanelDrop.Build(new[] { ltact, @"C:\a\季度报告.LTACT" }, probe: fs.Probe);
        Check.Equal(1, dup.Imports.Count, "同一批里重复的包只留一个");

        // 不参与「已有动作」去重：同一个包再拖一次就是要再导入一份。
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ltact };
        PanelDrop.Result again = PanelDrop.Build(new[] { ltact }, known.Contains, fs.Probe);
        Check.Equal(1, again.Imports.Count, "已知路径也照样当导入");
        Check.Equal(0, again.Duplicates.Count, "不记成已有动作");
    }

    private static PanelDrop.Result BuildOne(string path, bool isDirectory) =>
        PanelDrop.Build(new[] { path }, probe: new FakeFs { [path] = isDirectory }.Probe);

    /// <summary><c>.ltag</c> 是「导入动作组」，不挂进场景，也不是「用默认程序打开这个文件」。</summary>
    private static void LtagImports()
    {
        string ltag = @"C:\a\季度报告.ltag";
        string ltact = @"C:\a\单个动作.ltact";
        string text = @"C:\a\readme.txt";
        var fs = new FakeFs { [ltag] = false, [ltact] = false, [text] = false };

        PanelDrop.Result mixed = PanelDrop.Build(new[] { ltag, ltact, text }, probe: fs.Probe);
        Check.Equal(1, mixed.ActionGroupImports.Count, "动作组包归动作组导入");
        Check.Equal(1, mixed.Imports.Count, "同批 .ltact 仍归单动作导入");
        Check.Equal(1, mixed.Actions.Count, "同批普通文件仍建「打开文件」");
        Check.Equal("file", mixed.Actions[0].Program!.Steps[0].Unit, "普通文件没被包成导入");
        Check.Equal("open", mixed.Actions[0].Program!.Steps[0].In["operation"].Literal.AsText(),
            "普通文件是 file 的 open 操作");
        Check.True(mixed.ActionGroupImports[0].EndsWith(BackupService.ActionGroupExtension,
            StringComparison.OrdinalIgnoreCase), "记的是动作组包路径");
        Check.Equal(0, mixed.Actions.Count(a => a.Program?.Steps.Any(s =>
                s.Unit == "file" && s.In.TryGetValue("operation", out StepArg? op) &&
                op.Literal.AsText() == "open") == true
            && a.Name.Contains("季度报告", StringComparison.Ordinal)),
            "动作组包不建成打开文件动作");

        PanelDrop.Result dup = PanelDrop.Build(new[] { ltag, @"C:\a\季度报告.LTAG" }, probe: fs.Probe);
        Check.Equal(1, dup.ActionGroupImports.Count, "同一批里重复的动作组包只留一个");

        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ltag };
        PanelDrop.Result again = PanelDrop.Build(new[] { ltag }, known.Contains, fs.Probe);
        Check.Equal(1, again.ActionGroupImports.Count, "已知路径也照样当动作组导入");
        Check.Equal(0, again.Duplicates.Count, "不记成已有动作");
        Check.True(again.Empty == false, "只有动作组包也不算空");

        PanelDrop.Result onlyGroup = PanelDrop.Build(new[] { ltag }, probe: fs.Probe);
        Check.Equal(0, PanelDrop.InsertWithImports(onlyGroup, new PanelGroupDto { Id = "g", Name = "组" }, 0).Added,
            "只有动作组包时面板分组不新增磁贴");
    }

    /// <summary>假文件系统：只认登记过的路径（自测不碰真实磁盘）。</summary>
    private sealed class FakeFs : Dictionary<string, bool>
    {
        public (bool Exists, bool IsDirectory) Probe(string path) =>
            TryGetValue(path, out bool dir) ? (true, dir) : (false, false);
    }
}
