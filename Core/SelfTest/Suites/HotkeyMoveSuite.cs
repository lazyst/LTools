using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LTools.Config;
using LTools.Core;
using LTools.Features;

namespace LTools.Core.SelfTest;

/// <summary>
/// 热键页「移到其他预设组」：只改归属、候选组的口径、同键只确认不替换、内置组不接收。
/// </summary>
/// <remarks>
/// 只在临时目录里造配置（用户数据根一个字都不碰）；读改写走 <see cref="HotkeyOps"/> 这个唯一写入口。
/// 界面那一层（右键菜单、多选后选中跟随）由 <c>tests/HotkeyScopeSmoke</c> 真开一页断言。
/// </remarks>
internal static class HotkeyMoveSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("hotkeys", "移动到别的组：目标组出现 / 原组消失 / 组合键与动作范围备注 Id 不变",
            MoveKeepsBinding));
        cases.Add(new("hotkeys", "移动候选组：当前组不在内、内置组不在内、组增删后跟着变", MoveTargetsFromLiveFile));
        cases.Add(new("hotkeys", "移进内置组：拒收，原组一条不少", BuiltInTargetRefused));
        cases.Add(new("hotkeys", "移进已有同键的组：确认后两条并存，取消不动", MoveConflictOnlyAdds));
        cases.Add(new("hotkeys", "多选一次移动：全部落到目标组，顺序与停用状态保留", MoveMultiple));
    }

    /// <summary>移动只改归属：Chord / 动作 / 范围 / 备注 / 启用 / Id 全不变，条目总数也不变。</summary>
    private static void MoveKeepsBinding()
    {
        string anchor = TempAnchor("hotkey-move-keep");
        try
        {
            WriteFixture(anchor);
            HotkeyFile before = Load(anchor);
            HotkeyBinding original = before.Groups.First(g => g.Id == "g1").Bindings.First(b => b.Id == "b1");
            int totalBefore = before.Groups.Sum(g => g.Bindings.Count);

            HotkeyMoveResult result = HotkeyOps.Move(anchor, "g1", "g2", new[] { "b1" });

            Check.True(result.Error == null, "写盘成功：" + (result.Error ?? ""));
            Check.Equal(1, result.Count, "挪了一条");

            HotkeyFile after = Load(anchor);
            var from = after.Groups.First(g => g.Id == "g1");
            var to = after.Groups.First(g => g.Id == "g2");
            Check.Equal(2, from.Bindings.Count, "原组少了一条");
            Check.False(from.Bindings.Any(b => b.Id == "b1"), "原组里已经没有这条");

            HotkeyBinding? moved = to.Bindings.FirstOrDefault(b => b.Id == "b1");
            Check.True(moved != null, "目标组里出现了这一条");
            if (moved != null)
            {
                Check.Equal(original.Id, moved.Id, "Id 不变");
                Check.Equal(original.Chord, moved.Chord, "组合键不变");
                Check.Equal(original.ActionId, moved.ActionId, "动作不变");
                Check.Equal(original.Note, moved.Note, "备注不变");
                Check.Equal(original.Scope, moved.Scope, "生效范围不变");
                Check.Equal("chrome.exe", moved.Filter?.Processes.FirstOrDefault() ?? "", "范围名单不变");
                Check.True(moved.Enabled, "启用状态不变");
            }

            Check.Equal(totalBefore, after.Groups.Sum(g => g.Bindings.Count), "条目总数不变");

            // 运行期匹配表按「组顺序 → 组内顺序」取第一条：移动后这条的组也跟着换。
            HotkeyEntry? entry = HotkeyRegistry.Entries.FirstOrDefault(e => e.Binding.Id == "b1");
            Check.True(entry != null, "运行期表里还有这条");
            Check.Equal("g2", entry?.Group.Id ?? "", "运行期表里已经归到目标组");
        }
        finally { Cleanup(anchor); }
    }

    /// <summary>候选组 = 同一份配置里现算：当前组不列、内置组不列，组增删后菜单跟着变。</summary>
    private static void MoveTargetsFromLiveFile()
    {
        HotkeyFile file = Fixture();

        var targets = HotkeyOps.MoveTargets(file, "g1");
        Check.Equal(1, targets.Count, "只有「工作」可以移入");
        Check.Equal("g2", targets.FirstOrDefault()?.Id ?? "", "候选是目标组");
        Check.False(targets.Any(g => g.Id == "g1"), "当前组不在候选里");
        Check.False(targets.Any(g => g.Id == "g3"), "内置组不在候选里");

        // 换一个当前组：原来的组变成候选。
        Check.True(HotkeyOps.MoveTargets(file, "g2").Any(g => g.Id == "g1"), "从别的组看，「组一」是候选");

        // 组删掉 / 加回来后候选跟着变（不另存一份组名）。
        file.Groups.Remove(file.Groups.First(g => g.Id == "g2"));
        Check.Equal(0, HotkeyOps.MoveTargets(file, "g1").Count, "删掉组后没有候选");
        file.Groups.Add(new HotkeyGroup { Id = "g4", Name = "新组" });
        Check.Equal(1, HotkeyOps.MoveTargets(file, "g1").Count, "新加组立刻出现在候选里");
        Check.Equal("新组", HotkeyOps.MoveTargets(file, "g1")[0].Name, "候选显示组名");
    }

    /// <summary>内置组不接收用户条目：候选里没有，直接硬移也一条不动。</summary>
    private static void BuiltInTargetRefused()
    {
        string anchor = TempAnchor("hotkey-move-builtin");
        try
        {
            WriteFixture(anchor);

            HotkeyMoveResult result = HotkeyOps.Move(anchor, "g1", "g3", new[] { "b1" });

            Check.Equal(0, result.Count, "内置组拒收");
            Check.Equal(0, Load(anchor).Groups.First(g => g.Id == "g3").Bindings.Count, "内置组里没有多出条目");
            Check.Equal(3, Load(anchor).Groups.First(g => g.Id == "g1").Bindings.Count, "原组一条不少");
        }
        finally { Cleanup(anchor); }
    }

    /// <summary>目标组里已有同一个组合键：先确认；选继续两条并存、不替换；选取消一个字节都不动。</summary>
    private static void MoveConflictOnlyAdds()
    {
        string anchor = TempAnchor("hotkey-move-conflict");
        try
        {
            WriteFixture(anchor, file =>
            {
                file.Groups.First(g => g.Id == "g2").Bindings.Add(new HotkeyBinding
                {
                    Id = "b9", Chord = "capslock+h", ActionId = "common.capture",
                });
            });

            HotkeyFile file = Load(anchor);
            var target = file.Groups.First(g => g.Id == "g2");
            var moving = file.Groups.First(g => g.Id == "g1").Bindings.Where(b => b.Id == "b1").ToList();

            string? warning = HotkeyOps.MoveConflictText(target, moving);
            Check.True(warning != null, "目标组里有同键条目时要先确认");
            Check.True(warning!.Contains("CapsLock+H", StringComparison.Ordinal), "文案写明是哪个组合键：" + warning);
            Check.True(warning.Contains("（组：工作）", StringComparison.Ordinal), "文案写明目标组：" + warning);
            Check.True(warning.Contains("仍然保存", StringComparison.Ordinal), "文案问「仍然保存」");
            Check.Contains(warning, "两条并存", "文案说明只新增不替换");

            // 取消：不写盘（页面据此提前返回）。
            Check.False(HotkeyOps.AllowSave(warning, _ => false), "选「取消」→ 不动");
            Check.Equal(1, Load(anchor).Groups.First(g => g.Id == "g2").Bindings.Count, "取消后目标组没变");
            Check.Equal(3, Load(anchor).Groups.First(g => g.Id == "g1").Bindings.Count, "取消后原组没变");

            // 继续：两条并存，目标组里原来那条不许被替换掉。
            Check.True(HotkeyOps.AllowSave(warning, _ => true), "选「仍然保存」→ 继续");
            Check.Equal(1, HotkeyOps.Move(anchor, "g1", "g2", new[] { "b1" }).Count, "真挪过去了");

            var after = Load(anchor).Groups.First(g => g.Id == "g2");
            Check.Equal(2, after.Bindings.Count, "目标组里两条并存");
            Check.True(after.Bindings.Any(b => b.Id == "b1"), "移进去的那条在");
            Check.True(after.Bindings.Any(b => b.Id == "b9"), "原来占用这个键的那条没被删");
        }
        finally { Cleanup(anchor); }
    }

    /// <summary>多选一次移：全部落到目标组，组内顺序、停用状态都照旧。</summary>
    private static void MoveMultiple()
    {
        string anchor = TempAnchor("hotkey-move-multi");
        try
        {
            WriteFixture(anchor);

            HotkeyMoveResult result = HotkeyOps.Move(anchor, "g1", "g2", new[] { "b2", "b3" });

            Check.Equal(2, result.Count, "一次挪两条");

            HotkeyFile after = Load(anchor);
            var from = after.Groups.First(g => g.Id == "g1");
            var to = after.Groups.First(g => g.Id == "g2");
            Check.Equal(1, from.Bindings.Count, "原组只剩没选的那条");
            Check.Equal("b1", from.Bindings[0].Id, "留下的是没选中的那条");
            Check.True(to.Bindings.Select(b => b.Id).SequenceEqual(new[] { "b2", "b3" }),
                "两条按原顺序落到目标组：" + string.Join(",", to.Bindings.Select(b => b.Id)));
            Check.False(to.Bindings.First(b => b.Id == "b2").Enabled, "停用状态原样保留");
        }
        finally { Cleanup(anchor); }
    }

    // ============ 造数据 ============

    /// <summary>组一（3 条绑定）/ 工作（空）/ CapsLock 经典（内置）。</summary>
    private static HotkeyFile Fixture()
    {
        var file = new HotkeyFile();
        file.Groups.Add(new HotkeyGroup
        {
            Id = "g1",
            Name = "组一",
            Bindings =
            {
                new HotkeyBinding
                {
                    Id = "b1",
                    Chord = "capslock+h",
                    ActionId = "common.capture",
                    Note = "截图备注",
                    Scope = HotkeyScope.whitelist,
                    Filter = new AppFilter { Processes = { "chrome.exe" } },
                },
                new HotkeyBinding { Id = "b2", Chord = "f9", ActionId = "ltools.panel", Enabled = false },
                new HotkeyBinding { Id = "b3", Chord = "f8", ActionId = "ltools.note" },
            },
        });
        file.Groups.Add(new HotkeyGroup { Id = "g2", Name = "工作" });
        file.Groups.Add(new HotkeyGroup { Id = "g3", Name = "CapsLock 经典", BuiltIn = true });
        file.Normalize();
        return file;
    }

    /// <summary>把一份热键配置灌进临时数据根（走同一个 store，不手写 JSON）。</summary>
    private static void WriteFixture(string anchor, Action<HotkeyFile>? tweak = null)
    {
        HotkeyFile fixture = Fixture();
        tweak?.Invoke(fixture);
        HotkeyStore.Modify(anchor, file => file.Groups = fixture.Groups);
    }

    private static HotkeyFile Load(string anchor) => AppConfig.Load(anchor).Hotkeys ?? new HotkeyFile();

    /// <summary>临时配置锚点（与其它用例同做法：只在临时目录里造配置）。</summary>
    private static string TempAnchor(string name) =>
        Path.Combine(Path.GetTempPath(), "ltools-selftest", name + "-" + Guid.NewGuid().ToString("N")[..8],
            "LTools.json");

    private static void Cleanup(string anchor)
    {
        try { Directory.Delete(Path.GetDirectoryName(anchor)!, recursive: true); } catch { /* 删不掉不影响断言 */ }
    }
}
