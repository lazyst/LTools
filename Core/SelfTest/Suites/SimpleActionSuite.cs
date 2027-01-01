using System;
using System.Collections.Generic;
using System.Linq;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Features.Panel;
using LTools.Views;

namespace LTools.Core.SelfTest;

/// <summary>
/// 简单动作的纯逻辑：目录、一步动作的构造 / 读回、默认名称、标记与「一步即用」。
/// 对话框与右键菜单靠手点与面板冒烟；这里只断言「给一组参数，建出来的是什么」。
/// </summary>
internal static class SimpleActionSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("simpleAction", "目录：七种预设，键唯一、单元都在", Catalog));
        cases.Add(new("simpleAction", "打开文件：一步 file（operation=open）+ 路径", OpenFile));
        cases.Add(new("simpleAction", "打开文件夹：一步 file（operation=explorerOpen）", OpenFolder));
        cases.Add(new("simpleAction", "启动程序：一步 app#launch + 参数", LaunchApp));
        cases.Add(new("simpleAction", "打开网址：一步 web（open 操作）", OpenUrl));
        cases.Add(new("simpleAction", "运行命令：窗口 / 后台两种方式", RunCommand));
        cases.Add(new("simpleAction", "键鼠回放：一步 input.macro（数据 + 回放参数）", ReplayMacro));
        cases.Add(new("simpleAction", "模拟按键：一步 keyboard 的 tap 操作（短按 + 修饰键）", SendKeys));
        cases.Add(new("simpleAction", "每种预设建出来的步骤都通过校验", AllKindsValidate));
        cases.Add(new("simpleAction", "读回：Build → ValuesOf 往返一致", RoundTrip));
        cases.Add(new("simpleAction", "默认名称：文件名 / 文件夹 / 网址主机 / 命令首行 / 组合键", DefaultNames));
        cases.Add(new("simpleAction", "编辑：表单没提供的参数保留、清空才删", PreserveUntouched));
        cases.Add(new("simpleAction", "标记：Clone 带着走，未知标记 = 组合动作", Marker));
        cases.Add(new("simpleAction", "目标默认图标：目标类 / 编辑归一化 / 转换与另存映射", TargetIcons));
        cases.Add(new("simpleAction", "键鼠回放动作：结构判定与数据往返", MacroCoexists));
    }

    private static void Catalog()
    {
        Check.Equal(7, SimpleActions.Catalog.Count, "七种预设");
        Check.Equal(7, SimpleActions.Catalog.Select(k => k.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
            "键不重复");
        foreach (var kind in SimpleActions.Catalog)
        {
            Check.False(string.IsNullOrWhiteSpace(kind.Name), $"{kind.Key} 有名称");
            Check.False(string.IsNullOrWhiteSpace(kind.Icon), $"{kind.Key} 有图标");
            Check.False(string.IsNullOrWhiteSpace(kind.Unit), $"{kind.Key} 有动作单元");
            Check.False(string.IsNullOrWhiteSpace(kind.Description), $"{kind.Key} 有说明");
        }

        Check.Equal(SimpleActions.OpenFile, SimpleActions.Find("openfile")?.Key, "Find 大小写不敏感");
        Check.True(SimpleActions.Find("nope") == null, "未知键返回 null");
    }

    private static void OpenFile()
    {
        Step step = BuildOne(SimpleActions.OpenFile, Values(("path", @"C:\Work\季度报表.xlsx")));

        Check.Equal("file", step.Unit, "用「打开文件」");
        Check.Equal("open", step.In["operation"].Literal.AsText(), "operation=open");
        Check.Equal(@"C:\Work\季度报表.xlsx", step.In["path"].Literal.AsText(), "path = 文件");
        Check.Equal(2, step.In.Count, "没填工作目录时只有 operation / path");

        Step withDir = BuildOne(SimpleActions.OpenFile,
            Values(("path", @"C:\Work\季度报表.xlsx"), ("workdir", @"C:\Work")));
        Check.Equal(@"C:\Work", withDir.In["workdir"].Literal.AsText(), "工作目录写进 workdir");
        Check.Equal(3, withDir.In.Count, "operation / path / workdir");
    }

    private static void OpenFolder()
    {
        Step step = BuildOne(SimpleActions.OpenFolder, Values(("path", @"C:\Work\项目A")));

        Check.Equal("file", step.Unit, "用「打开文件夹」");
        Check.Equal("explorerOpen", step.In["operation"].Literal.AsText(), "operation=explorerOpen");
        Check.Equal(@"C:\Work\项目A", step.In["path"].Literal.AsText(), "path = 文件夹");
    }

    private static void LaunchApp()
    {
        Step step = BuildOne(SimpleActions.LaunchApp,
            Values(("target", @"C:\Tools\app.exe"), ("args", "--fast"), ("workdir", @"C:\Tools")));

        Check.Equal("app", step.Unit, "用「启动程序」");
        Check.Equal("launch", step.In["operation"].Literal.AsText(), "operation=launch");
        Check.Equal(@"C:\Tools\app.exe", step.In["target"].Literal.AsText(), "target = 程序");
        Check.Equal("--fast", step.In["args"].Literal.AsText(), "args = 参数");
        Check.Equal(@"C:\Tools", step.In["workdir"].Literal.AsText(), "workdir = 工作目录");

        Step bare = BuildOne(SimpleActions.LaunchApp, Values(("target", @"C:\Tools\app.exe")));
        Check.False(bare.In.ContainsKey("workdir"), "没填工作目录就不落盘（空 = LTools 目录）");
    }

    private static void OpenUrl()
    {
        Step step = BuildOne(SimpleActions.OpenUrl, Values(("url", "https://example.com/page")));

        Check.Equal("web", step.Unit, "用「打开网址」");
        Check.Equal("open", step.In.TryGetValue("operation", out StepArg? op) ? op.Literal.AsText() : "",
            "打开网址映射 web#open");
        Check.Equal("https://example.com/page", step.In["url"].Literal.AsText(), "url 原样");
    }

    private static void RunCommand()
    {
        Step window = BuildOne(SimpleActions.RunCommand,
            Values(("command", "echo hi"), ("terminal", "cmd"), ("capture", "false")));

        Check.Equal("app", window.Unit, "用「运行命令」");
        Check.Equal("runCommand", window.In["operation"].Literal.AsText(), "operation=runCommand");
        Check.Equal("echo hi", window.In["command"].Literal.AsText(), "command 原样");
        Check.Equal("cmd", window.In["terminal"].Literal.AsText(), "终端可选");
        Check.False(window.In["capture"].Literal.AsBool(), "窗口方式 = 不捕获");
        Check.True(window.In["keepWindow"].Literal.AsBool(), "窗口方式 = 保留窗口");

        Step capture = BuildOne(SimpleActions.RunCommand,
            Values(("command", "dir"), ("terminal", "direct"), ("capture", "true")));
        Check.True(capture.In["capture"].Literal.AsBool(), "后台方式 = 捕获");
        Check.False(capture.In["keepWindow"].Literal.AsBool(), "后台方式没有窗口");

        Step withDir = BuildOne(SimpleActions.RunCommand,
            Values(("command", "python run.py"), ("terminal", "pwsh7"), ("capture", "true"),
                ("workdir", @"C:\Work")));
        Check.Equal(@"C:\Work", withDir.In["workdir"].Literal.AsText(), "workdir = 工作目录");
    }

    private static void ReplayMacro()
    {
        var kind = SimpleActions.Find(SimpleActions.ReplayMacro);
        Check.True(kind != null, "目录里有键鼠回放");
        if (kind == null) return;

        Step step = BuildOne(kind.Key, Sample(kind));

        Check.Equal("input.macro", step.Unit, "用「键鼠回放」单元");
        Check.Equal(1, MacroData.Parse(step.In[MacroAction.DataKey].Literal.AsText())?.Events.Count ?? -1,
            "录制数据原样写进 data");
        Check.Equal(1.5, step.In["speed"].Literal.AsNumber(), "速度");
        Check.Equal(2.0, step.In["loops"].Literal.AsNumber(), "循环");
        Check.Equal(300.0, step.In["countdownMs"].Literal.AsNumber(), "倒计时");
        Check.Equal(200.0, step.In["gapMs"].Literal.AsNumber(), "循环间隔");
        Check.Equal("mouse", step.In["content"].Literal.AsText(), "回放内容");
    }

    /// <summary>一段能通过校验的最小录制数据（一个按键事件）。</summary>
    private static string MacroText() => new MacroData
    {
        DurationMs = 100,
        DesktopWidth = 1920,
        DesktopHeight = 1080,
        Events = { new MacroEvent { TimeMs = 0, Kind = MacroEventKind.KeyDown, Vk = 0x41 } },
    }.Serialize();

    private static void SendKeys()
    {
        Step step = BuildOne(SimpleActions.SendKeys, Values(("key", "s"), ("mods", "ctrl+shift")));

        Check.Equal("keyboard", step.Unit, "用「模拟按键」（keyboard 模块）");
        Check.Equal("tap", step.In["operation"].Literal.AsText(), "默认短按");
        Check.Equal("s", step.In["key"].Literal.AsText(), "主键");
        Check.Equal("ctrl+shift", step.In["mods"].Literal.AsText(), "修饰键");
        Check.False(step.In.ContainsKey("action"), "不再写旧 action 参数");
    }

    private static void AllKindsValidate()
    {
        foreach (var kind in SimpleActions.Catalog)
        {
            ActionProgram program = SimpleActions.Build(kind, Sample(kind));
            program.Name = kind.Name;
            ActionValidationResult result = ActionValidator.Validate(program);

            var errors = result.Issues
                .Where(i => i.Severity == IssueSeverity.error)
                .ToList();

            Check.Equal(0, errors.Count, $"{kind.Name}：没有校验错误");
            if (errors.Count > 0)
            {
                foreach (var issue in errors.Take(3))
                    Check.Notes.Add($"{kind.Name}：{issue.Message}");
            }
        }
    }

    private static void RoundTrip()
    {
        foreach (var kind in SimpleActions.Catalog)
        {
            Dictionary<string, string> values = Sample(kind);
            ActionDto action = new()
            {
                Name = kind.Name,
                Icon = kind.Icon,
                SimpleKind = kind.Key,
                Program = SimpleActions.Build(kind, values),
            };

            Dictionary<string, string> read = SimpleActions.ValuesOf(kind, action);
            foreach (var pair in values)
            {
                string expected = pair.Value;
                // capture 在表单里是 true/false 文本，读回也是
                Check.Equal(expected, read.TryGetValue(pair.Key, out string? got) ? got : "",
                    $"{kind.Name}：{pair.Key} 往返一致");
            }
        }
    }

    private static void DefaultNames()
    {
        Check.Equal("季度报表", Name(SimpleActions.OpenFile, ("path", @"C:\Work\季度报表.xlsx")), "文件去扩展名");
        Check.Equal("项目A", Name(SimpleActions.OpenFolder, ("path", @"C:\Work\项目A")), "文件夹名");
        Check.Equal("app", Name(SimpleActions.LaunchApp, ("target", @"C:\Tools\app.exe")), "程序去扩展名");
        Check.Equal("example.com", Name(SimpleActions.OpenUrl, ("url", "https://example.com/page")), "网址主机");
        Check.Equal("echo hi", Name(SimpleActions.RunCommand, ("command", "echo hi")), "命令首行");
        Check.Equal("Ctrl+Shift+S",
            Name(SimpleActions.SendKeys, ("key", "s"), ("mods", "ctrl+shift")), "组合键");
        Check.Equal("键鼠回放", Name(SimpleActions.ReplayMacro), "键鼠回放没有别的名字可用种类名");
    }

    private static void PreserveUntouched()
    {
        var first = new ActionProgram();
        first.Steps.Add(Step.Of("file")
            .WithText("operation", "open")
            .WithText("path", @"C:\a\one.txt")
            .WithText("workdir", @"C:\a"));

        ActionProgram rebuilt = SimpleActions.Build(
            SimpleActions.Find(SimpleActions.OpenFile)!,
            Values(("path", @"C:\b\two.txt")),
            first);

        Step step = rebuilt.Steps.Single();
        Check.Equal(@"C:\b\two.txt", step.In["path"].Literal.AsText(), "路径换成新的");
        Check.Equal(@"C:\a", step.In["workdir"].Literal.AsText(), "表单没提供工作目录时保留原值");

        // 表单提供空串 = 用户清空了这一行 → 删掉，回到「留空 = LTools 目录」。
        ActionProgram cleared = SimpleActions.Build(
            SimpleActions.Find(SimpleActions.OpenFile)!,
            Values(("path", @"C:\b\two.txt"), ("workdir", "")),
            first);
        Check.False(cleared.Steps.Single().In.ContainsKey("workdir"), "表单清空工作目录就删掉这一项");
    }

    private static void Marker()
    {
        var action = new ActionDto
        {
            Id = "a1",
            Name = "打开报表",
            SimpleKind = SimpleActions.OpenFile,
            Program = SimpleActions.Build(SimpleActions.Find(SimpleActions.OpenFile)!,
                Values(("path", @"C:\a.xlsx"))),
        };

        ActionDto copy = action.Clone();
        Check.Equal(SimpleActions.OpenFile, copy.SimpleKind, "Clone 带着标记");
        Check.Equal(SimpleActions.OpenFile, SimpleActions.KindOf(copy)?.Key, "KindOf 认得出");

        copy.SimpleKind = null;
        Check.True(SimpleActions.KindOf(copy) == null, "清掉标记 = 组合动作");

        copy.SimpleKind = "unknown";
        Check.True(SimpleActions.KindOf(copy) == null, "未知标记不算简单动作");
    }

    private static void TargetIcons()
    {
        var openFile = SimpleActions.Find(SimpleActions.OpenFile)!;
        var openFolder = SimpleActions.Find(SimpleActions.OpenFolder)!;
        var launchApp = SimpleActions.Find(SimpleActions.LaunchApp)!;
        var openUrl = SimpleActions.Find(SimpleActions.OpenUrl)!;
        var replay = SimpleActions.Find(SimpleActions.ReplayMacro)!;
        var run = SimpleActions.Find(SimpleActions.RunCommand)!;
        var sendKeys = SimpleActions.Find(SimpleActions.SendKeys)!;

        Check.True(SimpleActions.IsTargetKind(openFile), "打开文件有目标默认图标");
        Check.True(SimpleActions.IsTargetKind(openFolder), "打开文件夹有目标默认图标");
        Check.True(SimpleActions.IsTargetKind(launchApp), "启动程序有目标默认图标");
        Check.False(SimpleActions.IsTargetKind(openUrl), "打开网址没有目标默认图标");
        Check.False(SimpleActions.IsTargetKind(replay), "键鼠回放没有目标默认图标");
        Check.False(SimpleActions.IsTargetKind(run), "运行命令没有目标默认图标");
        Check.False(SimpleActions.IsTargetKind(sendKeys), "模拟按键没有目标默认图标");

        Check.Equal("target", SimpleActions.DefaultIcon(openFile), "打开文件默认 target");
        Check.Equal("target", SimpleActions.DefaultIcon(openFolder), "打开文件夹默认 target");
        Check.Equal("target", SimpleActions.DefaultIcon(launchApp), "启动程序默认 target");
        Check.Equal("globe", SimpleActions.DefaultIcon(openUrl), "打开网址默认仍是 globe");
        Check.Equal("record", SimpleActions.DefaultIcon(replay), "键鼠回放默认仍是 record");
        Check.Equal("terminal", SimpleActions.DefaultIcon(run), "运行命令默认仍是 terminal");
        Check.Equal("keyboard", SimpleActions.DefaultIcon(sendKeys), "模拟按键默认仍是 keyboard");

        Check.Equal(@"C:\Work\季度报表.xlsx",
            SimpleActions.TargetOf(openFile, Values(("path", @"C:\Work\季度报表.xlsx"))), "打开文件目标取 path");
        Check.Equal(@"C:\Work\项目A",
            SimpleActions.TargetOf(openFolder, Values(("path", @"C:\Work\项目A"))), "打开文件夹目标取 path");
        Check.Equal(@"C:\Tools\app.exe",
            SimpleActions.TargetOf(launchApp, Values(("target", @"C:\Tools\app.exe"))), "启动程序目标取 target");
        Check.Equal("", SimpleActions.TargetOf(openUrl, Values(("url", "https://example.com"))), "非目标类没有目标值");
        Check.Equal("季度报表.xlsx", SimpleActions.TargetDisplayName(@"C:\Work\季度报表.xlsx"), "目标显示文件名");
        Check.Equal("项目A", SimpleActions.TargetDisplayName(@"C:\Work\项目A\"), "目标显示目录名");

        // 编辑归一化：空回退默认；非目标类不接受 target；旧简单动作的内置键保持原样。
        Check.Equal("target", SimpleActions.IconForEdit(openFile, null), "空图标：打开文件回退 target");
        Check.Equal("target", SimpleActions.IconForEdit(openFile, "target"), "打开文件保留 target");
        Check.Equal("file", SimpleActions.IconForEdit(openFile, "file"), "旧简单动作的显式内置键不自动迁移");
        Check.Equal("star", SimpleActions.IconForEdit(openFile, "star"), "显式选择的内置图标保留");
        Check.Equal("globe", SimpleActions.IconForEdit(openUrl, null), "空图标：打开网址回退种类默认");
        Check.Equal("globe", SimpleActions.IconForEdit(openUrl, "target"), "非目标类不容忍 target 语义");
        Check.Equal("star", SimpleActions.IconForEdit(openUrl, "star"), "非目标类仍可改内置图标");

        // 目标缺失回退链。
        Check.Equal("app", SimpleActions.FallbackIcon(openFile, @"C:\x\app.exe"), "exe 回退 app");
        Check.Equal("image", SimpleActions.FallbackIcon(openFile, @"C:\x\shot.PNG"), "png 回退 image");
        Check.Equal("note", SimpleActions.FallbackIcon(openFile, @"C:\x\readme.md"), "md 回退 note");
        Check.Equal("script", SimpleActions.FallbackIcon(openFile, @"C:\x\run.ps1"), "ps1 回退 script");
        Check.Equal("link", SimpleActions.FallbackIcon(openFile, @"C:\x\link.lnk"), "lnk 回退 link");
        Check.Equal("globe", SimpleActions.FallbackIcon(openFile, @"C:\x\page.html"), "html 回退 globe");
        Check.Equal("music", SimpleActions.FallbackIcon(openFile, @"C:\x\song.mp3"), "mp3 回退 music");
        Check.Equal("file", SimpleActions.FallbackIcon(openFile, @"C:\x\data.bin"), "未知扩展名回退 file");
        Check.Equal("file", SimpleActions.FallbackIcon(openFile, ""), "空目标回退 file");
        Check.Equal("folder", SimpleActions.FallbackIcon(openFolder, @"C:\Work\项目A"), "文件夹回退 folder");
        Check.Equal("app", SimpleActions.FallbackIcon(launchApp, @"C:\Tools\app.exe"), "程序回退 app");
        Check.Equal("globe", SimpleActions.FallbackIcon(openUrl, ""), "非目标类回退自己的内置键");

        // 离开简单动作语义（转换 / 另存子动作 / 复制）时把 target 映射回 kind.Icon。
        Check.Equal("file", SimpleActions.IconForNonSimple(openFile, "target"), "打开文件转换 → file");
        Check.Equal("folder", SimpleActions.IconForNonSimple(openFolder, "target"), "打开文件夹转换 → folder");
        Check.Equal("app", SimpleActions.IconForNonSimple(launchApp, "target"), "启动程序转换 → app");
        Check.Equal("globe", SimpleActions.IconForNonSimple(openUrl, "target"), "非目标类 target → 种类内置键");
        Check.Equal("app", SimpleActions.IconForNonSimple(null, "target"), "无种类上下文 target → app");
        Check.Equal("star", SimpleActions.IconForNonSimple(openFile, "star"), "显式内置键保持");

        var targetAction = new ActionDto
        {
            Id = "a-target",
            Name = "季度报表",
            Icon = "target",
            SimpleKind = SimpleActions.OpenFile,
            Program = SimpleActions.Build(openFile,
                Values(("path", @"C:\Work\季度报表.xlsx"))),
        };
        targetAction.Program.Icon = targetAction.Icon;

        SubActionDef def = SubActionTransfer.FromAction(targetAction, SubActionStore.NewId());
        Check.Equal("file", def.Icon, "简单动作另存为子动作：target → file");
        Check.Equal("target", targetAction.Icon, "源动作的 target 不变");

        var folderAction = targetAction.Clone();
        folderAction.SimpleKind = SimpleActions.OpenFolder;
        Check.Equal("folder",
            SubActionTransfer.FromAction(folderAction, SubActionStore.NewId()).Icon, "文件夹另存为子动作：→ folder");
        var launchAction = targetAction.Clone();
        launchAction.SimpleKind = SimpleActions.LaunchApp;
        Check.Equal("app",
            SubActionTransfer.FromAction(launchAction, SubActionStore.NewId()).Icon, "程序另存为子动作：→ app");

        var handEditedSub = new SubActionDef
        {
            Id = SubActionStore.NewId(),
            Name = "残留 target 的子动作",
            Icon = "target",
        };
        ActionDto fromSub = SubActionTransfer.ToAction(handEditedSub);
        Check.Equal("app", fromSub.Icon, "子动作 → 动作：残留 target 归一为 app");
        Check.Equal("app", fromSub.Program?.Icon, "子动作 → 动作：动作体图标同步为 app");

        // AddSimple / EditSimple 的纯构造部分（不落盘）。
        var newEdit = new SimpleActionEdit("季度报表", Values(("path", @"C:\Work\季度报表.xlsx")), false, "");
        ActionDto built = PanelActionOps.BuildSimpleDto(openFile, newEdit);
        Check.Equal("target", built.Icon, "AddSimple：新建打开文件图标 target");
        Check.Equal("target", built.Program?.Icon, "AddSimple：动作体图标同步 target");
        Check.Equal(SimpleActions.OpenFile, built.SimpleKind, "AddSimple：保留简单动作标记");

        ActionDto builtUrl = PanelActionOps.BuildSimpleDto(openUrl, new SimpleActionEdit("example", Values(("url", "https://example.com")), false, ""));
        Check.Equal("globe", builtUrl.Icon, "AddSimple：非目标类默认 kind.Icon");
        Check.Equal("globe", builtUrl.Program?.Icon, "AddSimple：非目标类动作体同步");

        var oldOpenFile = new ActionDto
        {
            Id = "a-old",
            Name = "季度报表",
            Icon = "file",
            SimpleKind = SimpleActions.OpenFile,
            Program = SimpleActions.Build(openFile, Values(("path", @"C:\Work\季度报表.xlsx"))),
        };
        oldOpenFile.Program.Icon = "file";

        ActionDto unchanged = PanelActionOps.BuildEditedSimple(oldOpenFile, openFile,
            new SimpleActionEdit("季度报表", Values(("path", @"C:\Work\季度报表.xlsx")), false, "file"));
        Check.Equal("file", unchanged.Icon, "EditSimple：旧简单动作保存不自动迁移");
        Check.Equal("file", unchanged.Program?.Icon, "EditSimple：旧动作体图标保持");

        ActionDto restored = PanelActionOps.BuildEditedSimple(oldOpenFile, openFile,
            new SimpleActionEdit("季度报表", Values(("path", @"C:\Work\季度报表.xlsx")), false, "target"));
        Check.Equal("target", restored.Icon, "EditSimple：恢复默认写回 target（不当作空串覆盖）");
        Check.Equal("target", restored.Program?.Icon, "EditSimple：恢复默认同步动作体");
        Check.Equal(@"C:\Work\季度报表.xlsx", restored.Program?.Steps[0].In["path"].Literal.AsText(), "EditSimple：路径同步写回");

        ActionDto urlTarget = PanelActionOps.BuildEditedSimple(
            new ActionDto { Id = "a-url", Name = "网址", Icon = "globe", SimpleKind = SimpleActions.OpenUrl,
                Program = SimpleActions.Build(openUrl, Values(("url", "https://example.com"))) },
            openUrl,
            new SimpleActionEdit("网址", Values(("url", "https://example.com")), false, "target"));
        Check.Equal("globe", urlTarget.Icon, "EditSimple：非目标类 target 归一为种类内置键");
    }

    private static void MacroCoexists()
    {
        var data = new MacroData
        {
            DurationMs = 1200,
            DesktopWidth = 1920,
            DesktopHeight = 1080,
            Events = { new MacroEvent { TimeMs = 10, Kind = MacroEventKind.MouseMove, X = 5, Y = 6 } },
        };
        var action = new ActionDto
        {
            Name = "键鼠回放",
            // 与 MacroAction.Attach 同一条约定：录出来的动作带简单动作标记。
            SimpleKind = SimpleActions.ReplayMacro,
            Program = MacroAction.ProgramFor(data, MacroPlayback.Default),
        };

        Check.True(MacroAction.IsMacro(action), "结构判定认得出键鼠回放");
        Check.Equal(SimpleActions.ReplayMacro, SimpleActions.KindOf(action)?.Key, "它同时是简单动作");
        Check.Equal(data.Events.Count, MacroAction.DataOf(action)?.Events.Count ?? -1, "数据读得回来");
    }

    // ============ 样例 ============

    private static Step BuildOne(string key, Dictionary<string, string> values)
    {
        var kind = SimpleActions.Find(key);
        Check.True(kind != null, $"找到预设「{key}」");
        ActionProgram program = SimpleActions.Build(kind!, values);
        Check.Equal(1, program.Steps.Count, $"{kind!.Name}：只有一步");
        return program.Steps[0];
    }

    private static Dictionary<string, string> Sample(SimpleActions.Kind kind) => kind.Key switch
    {
        SimpleActions.OpenFile => Values(("path", @"C:\Work\季度报表.xlsx"), ("workdir", @"C:\Work")),
        SimpleActions.OpenFolder => Values(("path", @"C:\Work\项目A")),
        SimpleActions.LaunchApp => Values(("target", @"C:\Tools\app.exe"), ("args", "--fast"),
            ("workdir", @"C:\Tools")),
        SimpleActions.OpenUrl => Values(("url", "https://example.com/page")),
        SimpleActions.RunCommand => Values(("command", "echo hi"), ("terminal", "cmd"), ("capture", "false"),
            ("workdir", @"C:\Work")),
        SimpleActions.ReplayMacro => Values(
            (MacroAction.DataKey, MacroText()), ("speed", "1.5"), ("loops", "2"),
            ("countdownMs", "300"), ("gapMs", "200"), ("content", "mouse")),
        SimpleActions.SendKeys => Values(("key", "s"), ("mods", "ctrl+shift")),
        _ => Values(),
    };

    private static Dictionary<string, string> Values(params (string Key, string Value)[] pairs)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in pairs) values[key] = value;
        return values;
    }

    private static string Name(string key, params (string Key, string Value)[] pairs) =>
        SimpleActions.DefaultName(SimpleActions.Find(key)!, Values(pairs));
}
