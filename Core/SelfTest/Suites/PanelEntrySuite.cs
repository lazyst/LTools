using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LTools.Config;
using LTools.Core;
using LTools.Features;
using LTools.Features.Panel;
using LTools.Native;

namespace LTools.Core.SelfTest;

/// <summary>
/// 面板磁贴右键「绑定热键 / 自动触发」这一段的纯逻辑：菜单项与顺序、
/// 新绑定落哪个组、已有绑定改哪一条、同键冲突的确认与取消、触发规则的窗口条件门槛与前台进程预填。
/// </summary>
/// <remarks>
/// 只测纯数据 / 读改写的结果：不建菜单、不弹对话框、不开窗口（自测约定）。
/// 真机点一遍（右键 → 录入 → 按一次生效）走仓库外的冒烟与手测。
/// </remarks>
internal static class PanelEntrySuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("panelEntry", "磁贴菜单「唤起方式」段：两项与顺序，不含设置页管理", MenuSegment));
        cases.Add(new("hotkeys", "面板绑热键：组不存在时建「我的热键」，新绑定落在里面", DefaultGroupCreated));
        cases.Add(new("hotkeys", "面板绑热键：「我的热键」已存在时新绑定进同一个组", DefaultGroupReused));
        cases.Add(new("hotkeys", "面板绑热键：动作已有绑定就改那一条（条数不增）", EditExistingBinding));
        cases.Add(new("hotkeys", "面板绑热键：同键冲突只确认，确认后两条并存", ConflictKept));
        cases.Add(new("hotkeys", "面板绑热键：冲突里选「取消」不写盘", ConflictCancelled));
        cases.Add(new("triggers", "面板建触发：没有窗口条件不许保存", TriggerNeedsWindowCondition));
        cases.Add(new("triggers", "面板建触发：填一条窗口条件后可保存，目标动作 = 磁贴动作", TriggerSavedForAction));
        cases.Add(new("triggers", "面板建触发：同条件不重复建，一个动作允许多条", TriggerDuplicates));
        cases.Add(new("triggers", "面板建触发：预填前台窗口的进程名（事件固定窗口切换，其余留空）",
            TriggerPrefillFromForeground));
        cases.Add(new("triggers", "面板建触发：桌面 / 任务栏 / 自己的窗口不预填，门槛仍在", TriggerPrefillSkipped));
        cases.Add(new("triggers", "面板建触发：预填的条件命中该进程、不命中别的进程", TriggerPrefillMatches));
        cases.Add(new("triggers", "面板建触发：前台被自己抢走时退回面板唤起时记的那份", TriggerPrefillFallback));
        cases.Add(new("hotkeys", "删除动作全部热键绑定：跨组全删、组与其它动作保留、运行期与磁盘同步", DeleteHotkeysForAction));
        cases.Add(new("triggers", "删除动作全部触发规则：多条全删、其它动作规则保留、运行期与磁盘同步", DeleteTriggersForAction));
    }

    // ============ 菜单 ============

    /// <summary>段里有什么项、什么顺序；面板不做排序 / 启停 / 删除，动作菜单不再给「在设置中管理」。</summary>
    private static void MenuSegment()
    {
        var items = PanelEntryMenu.Items();
        Check.Equal(2, items.Count, "这一段两项");
        Check.Equal(PanelEntryMenu.BindHotkeyHeader, items[0].Header, "第一项：绑定热键");
        Check.Equal(PanelEntryAction.BindHotkey, items[0].Action, "第一项就地绑热键");
        Check.Equal(PanelEntryMenu.AutoTriggerHeader, items[1].Header, "第二项：自动触发");
        Check.Equal(PanelEntryAction.AutoTrigger, items[1].Action, "第二项就地建触发规则");

        // 面板只提供「为这个动作建 / 改一条」：排序、启停、删除都在两页上；不再放设置页管理入口。
        string[] forbidden = { "排序", "上移", "下移", "启用", "停用", "删除", "移除", "在设置中管理" };
        foreach (PanelEntryItem item in items)
            foreach (string word in forbidden)
                Check.False(item.Header.Contains(word, StringComparison.Ordinal), $"菜单里不该有「{word}」：{item.Header}");
    }

    // ============ 热键 ============

    /// <summary>组不存在时建「我的热键」，新绑定落在里面（并分到自己的 Id）。</summary>
    private static void DefaultGroupCreated()
    {
        string anchor = TempAnchor("entry-hotkeys-new");
        try
        {
            Check.True(LoadHotkeys(anchor).Groups.All(g => g.Name != HotkeyOps.DefaultGroupName),
                "临时配置里一开始没有「我的热键」");

            var saved = HotkeyOps.Save(anchor, Binding("act1", "capslock+h"), groupId: null);

            Check.True(saved.Error == null, "写盘成功：" + (saved.Error ?? ""));
            Check.Equal(HotkeyOps.DefaultGroupName, saved.GroupName, "新绑定落「我的热键」");

            var file = LoadHotkeys(anchor);
            var group = file.Groups.FirstOrDefault(g => g.Name == HotkeyOps.DefaultGroupName);
            Check.True(group != null, "「我的热键」组被创建");
            Check.Equal(1, group!.Bindings.Count, "组里只有这一条");
            Check.Equal("act1", group.Bindings[0].ActionId, "绑定指向这个动作");
            Check.Equal("capslock+h", group.Bindings[0].Chord, "组合键按 canonical 写法落盘");
            Check.True(group.Bindings[0].Id.Length > 0, "绑定分到了自己的 Id");
        }
        finally { Cleanup(anchor); }
    }

    /// <summary>「我的热键」已存在时，新绑定进同一个组，不再建第二个。</summary>
    private static void DefaultGroupReused()
    {
        string anchor = TempAnchor("entry-hotkeys-reuse");
        try
        {
            HotkeyOps.Save(anchor, Binding("act1", "capslock+h"), groupId: null);
            HotkeyOps.Save(anchor, Binding("act2", "capslock+j"), groupId: null);

            var file = LoadHotkeys(anchor);
            var groups = file.Groups.Where(g => g.Name == HotkeyOps.DefaultGroupName).ToList();
            Check.Equal(1, groups.Count, "「我的热键」只有一个");
            Check.Equal(2, groups[0].Bindings.Count, "两条绑定都在这个组里");
        }
        finally { Cleanup(anchor); }
    }

    /// <summary>动作已有绑定：再绑一次改的是原来那条，组内条数不增。</summary>
    private static void EditExistingBinding()
    {
        string anchor = TempAnchor("entry-hotkeys-edit");
        try
        {
            HotkeyOps.Save(anchor, Binding("act1", "capslock+h"), groupId: null);

            var found = HotkeyOps.Find("act1", LoadHotkeys(anchor));
            Check.True(found != null, "读得到这个动作已有的绑定");

            var draft = found!.Value.Binding.Clone();
            draft.Chord = "capslock+j";
            var saved = HotkeyOps.Save(anchor, draft, found.Value.Group.Id);

            Check.True(saved.Error == null, "改绑写盘成功：" + (saved.Error ?? ""));
            var file = LoadHotkeys(anchor);
            Check.Equal(1, file.Groups.Sum(g => g.Bindings.Count), "条数不增（改的是原来那条）");

            var after = HotkeyOps.Find("act1", file);
            Check.Equal("capslock+j", after!.Value.Binding.Chord, "组合键换成了新的");
            Check.Equal(found.Value.Binding.Id, after.Value.Binding.Id, "绑定 Id 不变（还是原来那条）");
        }
        finally { Cleanup(anchor); }
    }

    /// <summary>同键冲突：保存前给一句确认，确认后两条并存（不替换、不删旧绑定）。</summary>
    private static void ConflictKept()
    {
        string anchor = TempAnchor("entry-hotkeys-conflict");
        try
        {
            HotkeyOps.Save(anchor, Binding("act1", "capslock+h"), groupId: null);

            string? warning = HotkeyOps.ConflictConfirmText("capslock+h", null, LoadHotkeys(anchor));
            Check.True(warning != null, "同一个组合键被占用时要先确认");
            Check.True(warning!.Contains("仍然保存", StringComparison.Ordinal), "确认框问的是「仍然保存」");
            Check.True(HotkeyOps.AllowSave(warning, _ => true), "选「仍然保存」→ 继续写");

            var saved = HotkeyOps.Save(anchor, Binding("act2", "capslock+h"), groupId: null);
            Check.True(saved.Error == null, "第二条写盘成功");

            var file = LoadHotkeys(anchor);
            Check.Equal(2, file.Groups.SelectMany(g => g.Bindings).Count(b => b.Chord == "capslock+h"),
                "两条并存");
            Check.Equal(1, file.Groups.SelectMany(g => g.Bindings).Count(b => b.ActionId == "act1"),
                "原来那条没被删");
        }
        finally { Cleanup(anchor); }
    }

    /// <summary>冲突里选「取消」：不写盘（面板入口据此提前返回）。</summary>
    private static void ConflictCancelled()
    {
        string anchor = TempAnchor("entry-hotkeys-cancel");
        try
        {
            HotkeyOps.Save(anchor, Binding("act1", "capslock+h"), groupId: null);

            string? warning = HotkeyOps.ConflictConfirmText("capslock+h", null, LoadHotkeys(anchor));
            Check.True(warning != null, "有冲突");
            Check.False(HotkeyOps.AllowSave(warning, _ => false), "选「取消」→ 不保存");

            Check.Equal(1, LoadHotkeys(anchor).Groups.Sum(g => g.Bindings.Count), "磁盘上一条没多");
            Check.True(HotkeyOps.ConflictConfirmText("capslock+j", null, LoadHotkeys(anchor)) == null,
                "没占用过的组合键不需要确认（直接保存）");
        }
        finally { Cleanup(anchor); }
    }

    // ============ 自动触发 ============

    /// <summary>没有窗口条件（含「只有布尔开关」的情况）一律不许保存。</summary>
    private static void TriggerNeedsWindowCondition()
    {
        Check.True(TriggerOps.WindowConditionError(Draft(TriggerKind.timer)) != null,
            "定时规则在面板入口不许保存（没有窗口条件）");
        Check.True(TriggerOps.WindowConditionError(Draft(TriggerKind.@event, new() { ["excludeOwn"] = "true" })) != null,
            "只有「排除自己的窗口」这种开关不算窗口条件");
        Check.True(TriggerOps.WindowConditionError(Draft(TriggerKind.@event, new() { ["title"] = "  " })) != null,
            "空白值不算条件");
        Check.True(TriggerOps.WindowConditionError(Draft(TriggerKind.@event, new() { ["process"] = "chrome.exe" })) == null,
            "填一条窗口条件就可以保存");
    }

    /// <summary>填一条窗口条件后写得下去，目标动作就是这个磁贴的动作。</summary>
    private static void TriggerSavedForAction()
    {
        string anchor = TempAnchor("entry-trigger-save");
        try
        {
            var rule = Draft(TriggerKind.@event, new() { ["process"] = "chrome.exe" });
            Check.True(TriggerOps.WindowConditionError(rule) == null, "有条件，可以保存");

            var added = TriggerOps.Add(anchor, rule);
            Check.True(added.Error == null, "写盘成功：" + (added.Error ?? ""));
            Check.False(added.Duplicate, "第一次不是重复");
            Check.True(added.MasterEnabled == false, "临时配置的总开关默认关（提示要说清暂不生效）");

            var file = LoadTriggers(anchor);
            Check.Equal(1, file.Rules.Count, "磁盘上多了一条规则");
            Check.Equal("act1", file.Rules[0].ActionRef, "目标动作 = 磁贴的动作");
            Check.Equal("window.foreground", file.Rules[0].EventType, "事件类型是窗口切换");
            Check.Equal("chrome.exe", file.Rules[0].Params!["process"], "窗口条件原样落盘");
            Check.True(file.Rules[0].Id.Length > 0, "规则分到了自己的 Id");
        }
        finally { Cleanup(anchor); }
    }

    /// <summary>同一条件不重复建；条件不同 = 多条并存（一个动作允许多条触发）。</summary>
    private static void TriggerDuplicates()
    {
        string anchor = TempAnchor("entry-trigger-dup");
        try
        {
            TriggerOps.Add(anchor, Draft(TriggerKind.@event, new() { ["process"] = "chrome.exe" }));

            var again = TriggerOps.Add(anchor, Draft(TriggerKind.@event, new() { ["process"] = "chrome.exe" }));
            Check.True(again.Duplicate, "条件完全相同的再建一次 = 判重");
            Check.False(again.Written, "判重时不写盘");
            Check.Equal(1, LoadTriggers(anchor).Rules.Count, "还是只有一条");

            var other = TriggerOps.Add(anchor, Draft(TriggerKind.@event, new() { ["process"] = "notepad.exe" }));
            Check.True(other.Written, "条件不同 = 再建一条");

            Check.Equal(2, TriggerOps.RulesOf("act1").Count, "运行期表里这个动作有两条规则");
            Check.Equal(2, LoadTriggers(anchor).Rules.Count, "磁盘上也是两条");
        }
        finally { Cleanup(anchor); }
    }

    // ============ 预填（点击那一刻的前台窗口） ============

    /// <summary>前台是记事本：预填进程名，事件固定窗口切换，其余字段留空。</summary>
    private static void TriggerPrefillFromForeground()
    {
        TriggerRule rule = TriggerPrefill.Draft(Notepad, "act1");

        Check.Equal("act1", rule.ActionRef, "目标动作 = 磁贴动作");
        Check.Equal(TriggerKind.@event, rule.Kind, "触发方式固定「事件」");
        Check.Equal("window.foreground", rule.EventType, "事件类型固定「窗口切换」");
        Check.True(rule.Enabled, "新规则默认启用");
        Check.Equal(1, rule.Params?.Count ?? 0, "只预填一条条件");
        Check.Equal("notepad.exe", rule.Params?["process"], "进程名取自前台窗口");
        Check.False(rule.Params!.ContainsKey("title"), "不填窗口标题（标题会变）");
        Check.False(rule.Params.ContainsKey("class"), "不加窗口类名（进程条件已能命中该窗口）");
        Check.False(rule.Params.ContainsKey("prevProcess"), "不填「上一个进程」");
        Check.Equal("", rule.Note, "说明留空");
        Check.True(rule.Scope == null, "作用范围留空");
        Check.True(rule.IntervalMs == null && rule.Cron == null && rule.DailyAt == null, "定时字段留空");
        Check.True(TriggerOps.WindowConditionError(rule) == null, "预填后直接过「至少一条窗口条件」");
    }

    /// <summary>桌面 / 任务栏 / 我们自己的窗口：不预填，门槛照旧。</summary>
    private static void TriggerPrefillSkipped()
    {
        var skipped = new (string Name, ForegroundApp? App)[]
        {
            ("桌面", Desktop),
            ("任务栏", Taskbar),
            ("LTools.exe", OwnExecutor),
            ("UiHost.exe", OwnHost),
            ("取不到前台", null),
        };

        foreach (var (name, app) in skipped)
        {
            TriggerRule draft = TriggerPrefill.Draft(app, "act1");
            Check.True(draft.Params == null || draft.Params.Count == 0, $"{name}为前台：不预填条件");
            Check.Equal("act1", draft.ActionRef, $"{name}为前台：目标动作仍然填好");
            Check.True(TriggerOps.WindowConditionError(draft) != null, $"{name}为前台：没有条件就保存被拒");
        }
    }

    /// <summary>预填的进程条件命中该窗口、不命中别的进程（同一纯判断 = 运行时投递用的那一个）。</summary>
    private static void TriggerPrefillMatches()
    {
        TriggerRule rule = TriggerPrefill.Draft(Notepad, "act1");

        Check.True(EventMatcher.Matches(rule, WindowEvent("notepad.exe", "无标题 - 记事本", "Notepad")),
            "命中同一个进程的窗口");
        Check.True(EventMatcher.Matches(rule, WindowEvent("notepad.exe", "另一个标题", "Notepad")),
            "同一进程换了标题仍然命中");
        Check.True(EventMatcher.Matches(rule, WindowEvent("notepad.exe", "另存为", "#32770")),
            "同一进程的另一个窗口类也命中（只按进程就不误伤）");
        Check.False(EventMatcher.Matches(rule, WindowEvent("chrome.exe", "某页面 - Google Chrome", "Chrome_WidgetWin_1")),
            "不命中别的进程");
        Check.False(EventMatcher.Matches(rule, WindowEvent("explorer.exe", "下载", "CabinetWClass")),
            "不命中别的进程（explorer）");
    }

    /// <summary>实时前台的选取：可用就用实时的；被自己抢走时退回面板唤起时那份。</summary>
    private static void TriggerPrefillFallback()
    {
        Check.True(ReferenceEquals(Chrome, TriggerPrefill.Choose(Chrome, Notepad)),
            "实时前台可用：用它");
        Check.True(ReferenceEquals(Notepad, TriggerPrefill.Choose(OwnHost, Notepad)),
            "前台被面板 / 菜单 / 设置抢走：退回唤起面板时记的那份");
        Check.True(ReferenceEquals(Notepad, TriggerPrefill.Choose(null, Notepad)),
            "取不到前台：用唤起面板时那份");
        Check.True(TriggerPrefill.Choose(Desktop, Notepad) == null,
            "前台是桌面：不预填（不拿唤起时那份顶）");
        Check.True(TriggerPrefill.Choose(OwnHost, OwnExecutor) == null,
            "唤起时前台也是自己的窗口：不预填");
        Check.True(TriggerPrefill.IsTarget(Notepad), "记事本可以当目标");
        Check.False(TriggerPrefill.IsTarget(Taskbar), "任务栏不能当目标");
        Check.False(TriggerPrefill.IsTarget(OwnHost), "宿主窗口不能当目标");
    }

    // ============ 删除该动作的全部绑定 / 规则 ============

    /// <summary>
    /// 一个动作可能有多条绑定（甚至分布在多个预设组）：删除按钮删的是该动作的全部绑定，
    /// 其它动作和预设组本身保留；计数、磁盘、运行期热键表同步归零 / 更新。
    /// </summary>
    private static void DeleteHotkeysForAction()
    {
        string anchor = TempAnchor("entry-hotkeys-delete");
        try
        {
            HotkeyOps.Save(anchor, Binding("act1", "capslock+h"), groupId: null);
            HotkeyOps.Save(anchor, Binding("act1", "capslock+j"), groupId: null);
            HotkeyOps.Save(anchor, Binding("act2", "capslock+k"), groupId: null);

            // 再放一个只有 act1 绑定的独立预设组，验证删除跨组、且空组本身保留。
            var seeded = LoadHotkeys(anchor);
            seeded.Groups.Add(new HotkeyGroup
            {
                Id = "g-other",
                Name = "另一组",
                Enabled = true,
                Bindings = { new HotkeyBinding { Id = "b-other", Chord = "capslock+l", ActionId = "act1" } },
            });
            HotkeyStore.Modify(anchor, file => file.Groups.Add(seeded.Groups[^1]));
            HotkeyRegistry.Load(LoadHotkeys(anchor));

            Check.Equal(3, HotkeyOps.CountForAction("act1"), "act1 跨两个组共 3 条绑定（界面据此显示删除按钮）");
            Check.Equal(1, HotkeyOps.CountForAction("act2"), "act2 有 1 条绑定");

            HotkeyDeleteResult deleted = HotkeyOps.DeleteForAction(anchor, "act1");
            Check.True(deleted.Error == null, "删除成功：" + (deleted.Error ?? ""));
            Check.Equal(3, deleted.Removed, "删掉了 act1 的全部 3 条绑定");

            var file = LoadHotkeys(anchor);
            Check.Equal(0, file.Groups.Sum(g => g.Bindings.Count(b => b.ActionId == "act1")),
                "磁盘上不再有任何 act1 的绑定");
            Check.Equal(1, file.Groups.Sum(g => g.Bindings.Count(b => b.ActionId == "act2")),
                "其它动作的绑定原样保留");
            Check.True(file.Groups.Any(g => g.Id == "g-other" && g.Bindings.Count == 0),
                "只有目标动作绑定的预设组保留为空组，不留空绑定");
            Check.Equal(0, HotkeyOps.CountForAction("act1"), "删除后计数归零，按钮应立即隐藏");
            Check.True(HotkeyRegistry.Entries.All(e => e.Binding.ActionId != "act1"),
                "运行期热键表也同步移除 act1");
            Check.Equal(1, HotkeyOps.CountForAction("act2"), "act2 计数不变");

            HotkeyDeleteResult again = HotkeyOps.DeleteForAction(anchor, "act1");
            Check.Equal(0, again.Removed, "再删一次没有可删的；不重复写盘");
            Check.True(again.Error == null, "空删不报错");
        }
        finally { Cleanup(anchor); }
    }

    /// <summary>多条规则全删、其它动作规则保留；删除后触发计数与运行期规则表同步更新。</summary>
    private static void DeleteTriggersForAction()
    {
        string anchor = TempAnchor("entry-triggers-delete");
        try
        {
            TriggerOps.Add(anchor, Draft(TriggerKind.@event, new() { ["process"] = "chrome.exe" }));
            TriggerOps.Add(anchor, Draft(TriggerKind.@event, new() { ["process"] = "notepad.exe" }));
            TriggerRule other = Draft(TriggerKind.@event, new() { ["process"] = "code.exe" });
            other.ActionRef = "act2";
            TriggerOps.Add(anchor, other);

            Check.Equal(2, TriggerOps.CountForAction("act1"), "act1 有 2 条规则（界面据此显示删除按钮）");
            Check.Equal(1, TriggerOps.CountForAction("act2"), "act2 有 1 条规则");

            TriggerDeleteResult deleted = TriggerOps.DeleteForAction(anchor, "act1");
            Check.True(deleted.Error == null, "删除成功：" + (deleted.Error ?? ""));
            Check.Equal(2, deleted.Removed, "删掉了 act1 的全部 2 条规则");

            var file = LoadTriggers(anchor);
            Check.Equal(0, file.Rules.Count(r => r.ActionRef == "act1"), "磁盘上不再有 act1 的规则");
            Check.Equal(1, file.Rules.Count(r => r.ActionRef == "act2"), "其它动作的规则原样保留");
            Check.Equal(0, TriggerOps.CountForAction("act1"), "删除后计数归零，按钮应立即隐藏");
            Check.Equal(0, TriggerOps.RulesOf("act1").Count, "运行期规则表里 act1 的规则也清了");
            Check.Equal(1, TriggerOps.RulesOf("act2").Count, "运行期表里 act2 的规则还在");

            TriggerDeleteResult again = TriggerOps.DeleteForAction(anchor, "act1");
            Check.Equal(0, again.Removed, "再删一次没有可删的；不重复写盘");
            Check.True(again.Error == null, "空删不报错");
        }
        finally { Cleanup(anchor); }
    }

    // ============ 造数据 ============

    private static readonly ForegroundApp Notepad = new(
        IntPtr.Zero, @"C:\Windows\System32\notepad.exe", "notepad.exe", "无标题 - 记事本", "Notepad");

    private static readonly ForegroundApp Chrome = new(
        IntPtr.Zero, @"C:\Program Files\Google\Chrome\Application\chrome.exe",
        "chrome.exe", "某页面 - Google Chrome", "Chrome_WidgetWin_1");

    private static readonly ForegroundApp Desktop = new(
        IntPtr.Zero, @"C:\Windows\explorer.exe", "explorer.exe", "", "Progman");

    private static readonly ForegroundApp Taskbar = new(
        IntPtr.Zero, @"C:\Windows\explorer.exe", "explorer.exe", "", "Shell_TrayWnd");

    private static readonly ForegroundApp OwnHost = new(
        IntPtr.Zero, @"C:\Program Files\LTools\UiHost.exe", "UiHost.exe", "面板", "HwndWrapper");

    private static readonly ForegroundApp OwnExecutor = new(
        IntPtr.Zero, @"C:\Program Files\LTools\LTools.exe", "LTools.exe", "LTools", "#32770");

    /// <summary>一次窗口切换事件的字段（与 <see cref="WindowForegroundSource"/> 投递的一致）。</summary>
    private static TriggerEvent WindowEvent(string process, string title, string className) => new()
    {
        EventType = "window.foreground",
        Fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["process"] = process,
            ["title"] = title,
            ["class"] = className,
        },
    };


    private static HotkeyBinding Binding(string actionId, string chord) => new()
    {
        Chord = chord,
        ActionId = actionId,
        Enabled = true,
    };

    /// <summary>面板入口的最小草稿：只填目标动作，触发方式 / 事件 / 条件都由用户在对话框里选。</summary>
    private static TriggerRule Draft(TriggerKind kind, Dictionary<string, string>? parameters = null) => new()
    {
        ActionRef = "act1",
        Kind = kind,
        EventType = kind == TriggerKind.@event ? TriggerOps.WindowEventType : null,
        Params = parameters,
        Enabled = true,
    };

    private static HotkeyFile LoadHotkeys(string anchor) =>
        AppConfig.Load(anchor).Hotkeys ?? new HotkeyFile();

    private static TriggersFile LoadTriggers(string anchor) =>
        AppConfig.Load(anchor).Triggers ?? new TriggersFile();

    /// <summary>临时配置锚点（与 <c>TriggerSuite</c> 同做法：只在临时目录里造配置，用户数据根一个字都不碰）。</summary>
    private static string TempAnchor(string name) =>
        Path.Combine(Path.GetTempPath(), "ltools-selftest", name + "-" + Guid.NewGuid().ToString("N")[..8],
            "LTools.json");

    private static void Cleanup(string anchor)
    {
        try { Directory.Delete(Path.GetDirectoryName(anchor)!, recursive: true); } catch { /* 删不掉不影响断言 */ }
    }
}
