using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LTools.Features;
using LTools.Features.Panel;

namespace LTools.Core.SelfTest;

/// <summary>
/// 「禁止弹出」点选窗口：把窗口信息解析成与前台 <c>ExeName</c> 同形的条目、去重、忽略本产品窗口。
/// </summary>
/// <remarks>
/// 真点选遮罩 / 列表与真实写入落盘由设置页和冒烟验证；这里守纯逻辑与 <see cref="PanelLibrary.IsBlocked"/> 的匹配口径。
/// </remarks>
internal static class PanelBlockedSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("panelBlocked", "点选窗口：解析 exe 文件名、去重、忽略本产品窗口、无进程信息不写", PickRules));
        cases.Add(new("panelBlocked", "名单匹配：trim / 空项 / exe 名或完整路径 / 大小写 / 不可变快照", MatchRules));
        cases.Add(new("panelBlocked", "鼠标弹出判定：名单内放行、名单外起手势、own overlay 与解析失败回退前台、空名单零解析", RightClickRules));
    }

    private static void PickRules()
    {
        // 完整路径 → 取文件名（带 .exe），与 ForegroundApp.ExeName 同形
        Check.Equal("notepad.exe", BlockedWindowPicker.ResolveEntry(@"C:\Windows\System32\notepad.exe", "notepad"),
            "完整路径解析成带 .exe 的文件名");
        Check.Equal("notepad.exe", BlockedWindowPicker.ResolveEntry("", "notepad"),
            "没有路径时退回进程名并补 .exe");
        Check.Equal("notepad.exe", BlockedWindowPicker.ResolveEntry("", "notepad.exe"),
            "进程名已带 .exe 不重复补");
        Check.Equal("notepad.exe", BlockedWindowPicker.ResolveEntry("", @"C:\Windows\notepad.exe"),
            "兜底给的是完整路径时也只取文件名");
        Check.True(BlockedWindowPicker.ResolveEntry("", "") == null, "没有路径也没有进程名 → 不产出条目");
        Check.True(BlockedWindowPicker.ResolveEntry("", "?") == null, "读进程名失败（?）→ 不产出条目");

        // 加入 + 去重（忽略大小写 / 已有项首尾空白）
        var blocked = new List<string> { "  Existing.EXE " };
        BlockedPickOutcome added = BlockedWindowPicker.Add(blocked, @"C:\Windows\System32\notepad.exe", "notepad");
        Check.Equal(BlockedPickResult.Added, added.Result, "新程序加入列表");
        Check.Equal("notepad.exe", added.Entry, "写入带 .exe 的进程名");
        Check.Equal(2, blocked.Count, "列表新增一条");

        BlockedPickOutcome dup = BlockedWindowPicker.Add(blocked, "", "NOTEPAD.EXE");
        Check.Equal(BlockedPickResult.Duplicate, dup.Result, "同名程序（忽略大小写）判重");
        Check.Equal("NOTEPAD.EXE", dup.Entry, "判重时带回解析后的条目");
        Check.Equal(2, blocked.Count, "判重不新增");

        BlockedPickOutcome dupExisting = BlockedWindowPicker.Add(blocked, "", "existing");
        Check.Equal(BlockedPickResult.Duplicate, dupExisting.Result, "已有项带首尾空白也判重");

        // 本产品窗口不加入
        BlockedPickOutcome ownByName = BlockedWindowPicker.Add(blocked, @"C:\Apps\LTools\UiHost.exe", "UiHost");
        Check.Equal(BlockedPickResult.OwnProduct, ownByName.Result, "本产品 exe 名判为本产品窗口");
        Check.Equal(2, blocked.Count, "本产品窗口不写进列表");
        BlockedPickOutcome ownFlag = BlockedWindowPicker.Add(blocked, @"C:\Apps\Other\anything.exe", "anything", isOwnProduct: true);
        Check.Equal(BlockedPickResult.OwnProduct, ownFlag.Result, "按 PID 判为本产品窗口时不加入");
        Check.Equal(2, blocked.Count, "按 PID 判本产品时也不写进列表");

        // 无可用进程信息：不写脏数据
        BlockedPickOutcome none = BlockedWindowPicker.Add(blocked, "", "");
        Check.Equal(BlockedPickResult.Unavailable, none.Result, "没有进程信息时不加入");
        Check.Equal("", none.Entry, "不可用时不带条目");
        Check.Equal(2, blocked.Count, "不可用时不改列表");

        // 匹配口径：写进去的条目确实命中 PanelLibrary.IsBlocked（前台 ExeName 带 .exe / 完整路径）
        List<string> saved = PanelLibrary.Current.Blocked.ToList();
        try
        {
            PanelLibrary.Current.Blocked.Clear();
            PanelLibrary.Current.Blocked.AddRange(blocked);
            Check.True(PanelLibrary.IsBlocked("notepad.exe", @"C:\Windows\System32\notepad.exe"),
                "IsBlocked 按前台 ExeName（带 .exe）命中点选写入的条目");
            Check.True(PanelLibrary.IsBlocked("NOTEPAD.EXE", ""),
                "大小写不敏感命中");
            Check.False(PanelLibrary.IsBlocked("other.exe", @"C:\Windows\System32\notepad.exe"),
                "别的程序不误命中");
        }
        finally
        {
            PanelLibrary.Current.Blocked.Clear();
            PanelLibrary.Current.Blocked.AddRange(saved);
        }

        // 自身进程路径规则里的名称集合与新 helper 同口径（UiHost / ScriptHost / BrowserHost）
        string selfDir = Path.GetDirectoryName(Environment.ProcessPath ?? "") ?? "";
        Check.True(SelectionCapture.IsOwnExeName("UiHost.exe"), "IsOwnExeName 认 UiHost.exe");
        Check.True(SelectionCapture.IsOwnProcess(424242, _ => Path.Combine(selfDir, "LTools.BrowserHost.exe")),
            "同目录 BrowserHost 仍是本产品进程");
        Check.False(SelectionCapture.IsOwnExeName("notepad.exe"), "普通程序不是本产品");
    }

    private static void MatchRules()
    {
        var list = new List<string> { "", "   ", "  Game.EXE  ", @" C:\Apps\Tool\Run.exe " };
        Check.True(PanelLibrary.MatchesBlocked(list, "game.exe", ""), "按 exe 名命中（忽略大小写 + 名单项首尾空白）");
        Check.True(PanelLibrary.MatchesBlocked(list, "GAME.EXE", @"C:\Other\foo.exe"), "exe 名命中不要求路径相同");
        Check.True(PanelLibrary.MatchesBlocked(list, "", @"c:\apps\tool\run.exe"), "按完整路径命中（忽略大小写 + 空白）");
        Check.True(PanelLibrary.MatchesBlocked(list, "x.exe", @"C:\Apps\Tool\Run.exe"), "完整路径命中不要求 exe 名相同");
        Check.False(PanelLibrary.MatchesBlocked(list, "other.exe", @"C:\Apps\Tool\Other.exe"), "名字与路径都不同不误命中");
        Check.False(PanelLibrary.MatchesBlocked(new List<string> { "", "   " }, "game.exe", @"C:\game.exe"), "空项与空白项跳过，空名单不拦");

        var source = new List<string> { " game.exe " };
        var snapshot = new HookMirror.BlockedSnapshot(source);
        source.Clear();
        Check.False(snapshot.IsEmpty, "快照拷贝源列表，源改动不影响");
        Check.True(PanelLibrary.MatchesBlocked(snapshot.Entries, "GAME.EXE", ""), "快照条目走同一匹配口径");
        Check.True(HookMirror.BlockedSnapshot.Empty.IsEmpty, "空快照标记 IsEmpty");
        Check.False(PanelLibrary.MatchesBlocked(HookMirror.BlockedSnapshot.Empty.Entries, "game.exe", @"C:\game.exe"),
            "空快照不拦任何程序");
    }

    private static void RightClickRules()
    {
        var cursor = new IntPtr(0x101);
        var fg = new IntPtr(0x202);
        var game = new BlockedTarget(@"C:\Games\game.exe", "game.exe");
        var other = new BlockedTarget(@"C:\Apps\other.exe", "other.exe");
        var byName = new HookMirror.BlockedSnapshot(new[] { "  game.exe " });
        var byPath = new HookMirror.BlockedSnapshot(new[] { @"C:\Games\Game.exe" });

        int resolves = 0;
        bool pass = BlockedGesture.ShouldPassMouseGesture(byName, cursor, fg, _ => false, h =>
        {
            resolves++;
            return h == cursor ? game : other;
        });
        Check.True(pass, "名单内窗口：右键返回放行");
        Check.Equal(1, resolves, "直接命中光标下窗口，只解析一次");

        BlockedTarget? ResolveOther(IntPtr h) => h == cursor ? other : other;
        Check.False(BlockedGesture.ShouldPassMouseGesture(byName, cursor, fg, _ => false, ResolveOther),
            "名单外窗口：返回起手势");
        Check.False(BlockedGesture.ShouldPassMouseGesture(byPath, cursor, fg, _ => false, ResolveOther),
            "完整路径条目对不上别的程序：返回起手势");
        Check.True(BlockedGesture.ShouldPassMouseGesture(byPath, cursor, fg, _ => false, h => game),
            "完整路径条目命中同一路径：返回放行");

        var seen = new List<IntPtr>();
        pass = BlockedGesture.ShouldPassMouseGesture(byName, cursor, fg, h => h == cursor, h =>
        {
            seen.Add(h);
            return h == fg ? game : other;
        });
        Check.True(pass, "光标下是本产品浮层（own overlay）：回退前台并命中 → 放行");
        Check.True(seen.Count == 1 && seen[0] == fg, "own overlay 时只解析前台窗口");

        seen.Clear();
        pass = BlockedGesture.ShouldPassMouseGesture(byName, cursor, fg, _ => false, h =>
        {
            seen.Add(h);
            return h == cursor ? null : game;
        });
        Check.True(pass, "目标窗口解析失败且不是前台：回退前台并命中 → 放行");
        Check.True(seen.Count == 2 && seen[0] == cursor && seen[1] == fg, "解析失败后按 光标目标 → 前台 顺序回退");

        seen.Clear();
        pass = BlockedGesture.ShouldPassMouseGesture(byName, IntPtr.Zero, fg, _ => false, h =>
        {
            seen.Add(h);
            return h == fg ? game : other;
        });
        Check.True(pass, "光标下没有顶层窗口：直接用前台判断 → 放行");
        Check.True(seen.Count == 1 && seen[0] == fg, "句柄为空时不解析空句柄");

        resolves = 0;
        pass = BlockedGesture.ShouldPassMouseGesture(HookMirror.BlockedSnapshot.Empty, cursor, fg,
            _ => { resolves++; return true; }, _ => { resolves++; return game; });
        Check.False(pass, "名单为空：不拦（起手势）");
        Check.Equal(0, resolves, "名单为空：不调用任何 overlay / 目标解析（零开销）");

        // 目标身份解析：路径优先；无路径退回进程名 + .exe；都取不到 → null
        BlockedTarget? withPath = BlockedGesture.ResolveTarget(cursor, _ => 77, _ => @"C:\Games\game.exe", _ => "game");
        Check.Equal(@"C:\Games\game.exe", withPath?.ExePath, "有路径时带完整路径");
        Check.Equal("game.exe", withPath?.ExeName, "有路径时取文件名");

        BlockedTarget? nameOnly = BlockedGesture.ResolveTarget(cursor, _ => 77, _ => "", _ => "game");
        Check.Equal("", nameOnly?.ExePath, "取不到路径时路径为空");
        Check.Equal("game.exe", nameOnly?.ExeName, "取不到路径时退回进程名 + .exe");
        Check.True(BlockedGesture.ShouldPassMouseGesture(byName, cursor, fg, _ => false,
            h => h == cursor ? nameOnly : null), "进程名兜底解析结果也能命中名单");

        BlockedTarget? alreadyExe = BlockedGesture.ResolveTarget(cursor, _ => 77, _ => throw new InvalidOperationException("boom"), _ => "game.exe");
        Check.Equal("game.exe", alreadyExe?.ExeName, "路径查询抛异常退回进程名且已带 .exe 不重复补");

        Check.True(BlockedGesture.ResolveTarget(cursor, _ => 77, _ => null, _ => throw new InvalidOperationException("boom")) == null,
            "路径与进程名都取不到 → 解析为空");
        Check.True(BlockedGesture.ResolveTarget(cursor, _ => 0, _ => @"C:\Games\game.exe", _ => "game") == null,
            "PID 为 0 → 解析为空");
        Check.True(BlockedGesture.ResolveTarget(IntPtr.Zero, _ => 77, _ => @"C:\Games\game.exe", _ => "game") == null,
            "句柄为空 → 解析为空");
    }
}
