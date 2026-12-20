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
}
