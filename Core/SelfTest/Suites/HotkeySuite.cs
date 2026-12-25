using System;
using System.Collections.Generic;
using LTools.Config;
using LTools.Core;
using LTools.Features;
using LTools.Hooks;
using LTools.Native;

namespace LTools.Core.SelfTest;

/// <summary>
/// 快捷键的纯逻辑：生效范围的优先级（绑定 &gt; 组 &gt; 全局默认）、归一口径、显示文案，
/// 以及带 <c>capslock</c> 前缀的组合键解析（录入框修复的地基）。
/// 钩子怎么放行 CapsLock 属于真机行为，靠手按验证；这里只测能直接断言的纯函数。
/// </summary>
internal static class HotkeySuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("hotkeys", "生效范围优先级：绑定 > 组 > 全局默认", Priority));
        cases.Add(new("hotkeys", "组默认值：跟随全局默认 / 所有窗口 / 白 / 黑名单", GroupDefaults));
        cases.Add(new("hotkeys", "组的归一口径（名单只在白 / 黑名单时保留）", GroupNormalize));
        cases.Add(new("hotkeys", "生效范围的显示文案", Describe));
        cases.Add(new("hotkeys", "capslock 前缀的组合键解析", CapsLockChord));
        cases.Add(new("hotkeys", "按住 CapsLock 时未绑定的键要吞掉", CapsLockSwallow));
        cases.Add(new("hotkeys", "长按自动重复策略：只认 CapsLock + 非修饰主键", HoldRepeatPolicy));
        cases.Add(new("hotkeys", "长按 CapsLock+键：首次一次 / repeat 连续触发 / 松开停止", HoldRepeatDispatch));
        cases.Add(new("hotkeys", "按键所有权：热键命中走重复、注入过滤、开跑保留 CapsLock 修饰态", HookOwnershipAndState));
        cases.Add(new("hotkeys", "内置预设组不可删除（BuiltIn 标记 / 默认名兜底 / 克隆保留）", BuiltInGroups));
    }

    private static readonly ForegroundApp Chrome = new(
        IntPtr.Zero, @"C:\Program Files\Google\Chrome\Application\chrome.exe",
        "chrome.exe", "某页面 - Google Chrome", "Chrome_WidgetWin_1");

    private static readonly ForegroundApp Notepad = new(
        IntPtr.Zero, @"C:\Windows\System32\notepad.exe", "notepad.exe", "无标题 - 记事本", "Notepad");

    private static HotkeyGroup Group(HotkeyScope scope, params string[] processes) => new()
    {
        Id = "g1",
        Name = "组",
        Scope = scope,
        Filter = new AppFilter { Processes = new List<string>(processes) },
    };

    private static HotkeyBinding Binding(HotkeyScope scope, params string[] processes) => new()
    {
        Id = "b1",
        Chord = "f9",
        ActionId = "act1",
        Scope = scope,
        Filter = scope is HotkeyScope.whitelist or HotkeyScope.blacklist
            ? new AppFilter { Processes = new List<string>(processes) }
            : null,
    };

    /// <summary>用户报的那个预期：单个快捷键的生效范围优先级高于组（组只是默认值）。</summary>
    private static void Priority()
    {
        var file = new HotkeyFile();   // 全局默认 = 所有窗口

        // 绑定显式设了范围 → 组完全不参与
        var groupChrome = Group(HotkeyScope.whitelist, "chrome.exe");
        var bindingAll = Binding(HotkeyScope.all);
        Check.True(AppFilterMatch.Allows(groupChrome, bindingAll, file, Notepad),
            "绑定写「全部窗口」时不受组限制（绑定优先）");
        Check.True(AppFilterMatch.Allows(groupChrome, bindingAll, file, Chrome), "绑定优先：Chrome 也放行");

        var groupInherit = Group(HotkeyScope.inherit);
        var bindingNotepad = Binding(HotkeyScope.whitelist, "notepad.exe");
        Check.True(AppFilterMatch.Allows(groupChrome, bindingNotepad, file, Notepad),
            "组限 Chrome + 绑定限记事本：记事本里按绑定放行");
        Check.False(AppFilterMatch.Allows(groupChrome, bindingNotepad, file, Chrome),
            "组限 Chrome + 绑定限记事本：Chrome 里被绑定挡掉");
        Check.True(AppFilterMatch.Allows(groupInherit, bindingNotepad, file, Notepad), "组不设时按绑定");

        // 绑定「跟随组」→ 看组；组也跟随 → 全局默认
        var bindingInherit = Binding(HotkeyScope.inherit);
        Check.True(AppFilterMatch.Allows(groupChrome, bindingInherit, file, Chrome), "跟随组：Chrome 放行");
        Check.False(AppFilterMatch.Allows(groupChrome, bindingInherit, file, Notepad), "跟随组：记事本挡掉");
        Check.True(AppFilterMatch.Allows(groupChrome, bindingInherit, file, null),
            "取不到前台程序时放行（与绑定同一条口径）");

        // 全局默认是白名单记事本：组能盖住它，绑定也能盖住它
        file.DefaultScope = HotkeyScope.whitelist;
        file.DefaultFilter = new AppFilter { Processes = new List<string> { "notepad.exe" } };
        Check.True(AppFilterMatch.Allows(groupInherit, bindingInherit, file, Notepad), "都跟随：全局默认放行记事本");
        Check.False(AppFilterMatch.Allows(groupInherit, bindingInherit, file, Chrome), "都跟随：全局默认挡掉 Chrome");
        Check.True(AppFilterMatch.Allows(groupChrome, bindingInherit, file, Chrome),
            "组设了 Chrome → 盖住「全局默认只放行记事本」");
        Check.True(AppFilterMatch.Allows(Group(HotkeyScope.all), bindingInherit, file, Chrome),
            "组写「所有窗口」→ 不再看全局默认名单");
        Check.True(AppFilterMatch.Allows(groupInherit, Binding(HotkeyScope.all), file, Chrome),
            "绑定写「全部窗口」→ 盖住全局默认名单");

        // 黑名单同样按优先级
        var groupBlack = Group(HotkeyScope.blacklist, "chrome.exe");
        Check.False(AppFilterMatch.Allows(groupBlack, bindingInherit, file, Chrome), "组黑名单：Chrome 挡掉");
        Check.True(AppFilterMatch.Allows(groupBlack, bindingInherit, file, Notepad), "组黑名单：记事本放行");
        Check.True(AppFilterMatch.Allows(groupBlack, bindingAll, file, Chrome), "绑定「全部窗口」盖住组黑名单");

        // 老入口（不传组）行为不变：只看绑定自己
        file.DefaultScope = HotkeyScope.all;
        Check.True(AppFilterMatch.Allows(bindingInherit, file, Chrome), "不传组：跟随全局默认 = 全部窗口");
    }

    private static void GroupDefaults()
    {
        var file = new HotkeyFile();
        var bindingInherit = Binding(HotkeyScope.inherit);

        Check.Equal(HotkeyScope.inherit, new HotkeyGroup().Scope, "组的默认档是「跟随全局默认」");

        var white = Group(HotkeyScope.whitelist, "chrome.exe");
        Check.True(AppFilterMatch.Allows(white, bindingInherit, file, Chrome), "组白名单：Chrome 放行");
        Check.False(AppFilterMatch.Allows(white, bindingInherit, file, Notepad), "组白名单：记事本挡掉");
        Check.False(AppFilterMatch.Allows(Group(HotkeyScope.whitelist), bindingInherit, file, Chrome),
            "组白名单为空 = 整组不生效");

        var black = Group(HotkeyScope.blacklist, "chrome.exe");
        Check.False(AppFilterMatch.Allows(black, bindingInherit, file, Chrome), "组黑名单：Chrome 挡掉");
        Check.True(AppFilterMatch.Allows(black, bindingInherit, file, Notepad), "组黑名单：记事本放行");
        Check.True(AppFilterMatch.Allows(Group(HotkeyScope.blacklist), bindingInherit, file, Chrome),
            "组黑名单为空 = 等于所有窗口");

        Check.True(AppFilterMatch.Allows(Group(HotkeyScope.all), bindingInherit, file, Chrome), "组「所有窗口」放行");
        Check.True(AppFilterMatch.Allows(Group(HotkeyScope.inherit), bindingInherit, file, Chrome),
            "组「跟随全局默认」+ 全局默认所有窗口 = 放行");

        // 组白名单 + 绑定黑名单这种组合：绑定赢
        var mixed = Binding(HotkeyScope.blacklist, "notepad.exe");
        Check.True(AppFilterMatch.Allows(white, mixed, file, Chrome), "绑定黑名单记事本：Chrome 放行（组不参与）");
        Check.False(AppFilterMatch.Allows(white, mixed, file, Notepad), "绑定黑名单记事本：记事本挡掉");
    }

    private static void GroupNormalize()
    {
        var file = new HotkeyFile
        {
            Groups = new List<HotkeyGroup>
            {
                new() { Id = "g1", Name = "默认", Scope = HotkeyScope.inherit,
                        Filter = new AppFilter { Processes = new List<string> { "chrome.exe" } } },
                new() { Id = "g2", Name = "白名单", Scope = HotkeyScope.whitelist },
                new() { Id = "g3", Name = "所有窗口", Scope = HotkeyScope.all,
                        Filter = new AppFilter { Processes = new List<string> { "x.exe" } } },
                new() { Id = "g4", Name = "去空白", Scope = HotkeyScope.blacklist,
                        Filter = new AppFilter { Processes = new List<string> { " chrome.exe ", "", "  " } } },
            },
        };

        file.Normalize();

        Check.Equal(HotkeyScope.inherit, file.Groups[0].Scope, "组的「跟随全局默认」原样保留");
        Check.True(file.Groups[0].Filter == null, "跟随默认不保留名单（改了范围不留旧规则）");
        Check.True(file.Groups[1].Filter != null, "白名单缺名单时补空表");
        Check.True(file.Groups[2].Filter == null, "「所有窗口」的名单被丢掉");
        Check.Equal(1, file.Groups[3].Filter!.Processes.Count, "空白 / 纯空格条目被去掉");
        Check.Equal("chrome.exe", file.Groups[3].Filter!.Processes[0], "首尾空白被去掉");

        // 幂等：重复归一不换 Id、不改生效范围
        string before = file.Groups[3].Id;
        file.Normalize();
        Check.Equal(before, file.Groups[3].Id, "重复归一不换 Id");
        Check.Equal(HotkeyScope.blacklist, file.Groups[3].Scope, "重复归一不改生效范围");

        // Clone 带上组生效范围（保存 / 编辑副本都靠它）
        var clone = file.Groups[3].Clone();
        Check.Equal(HotkeyScope.blacklist, clone.Scope, "Clone 带生效范围");
        Check.Equal("chrome.exe", clone.Filter?.Processes[0], "Clone 带名单");
    }

    private static void Describe()
    {
        Check.Equal("跟随全局默认", AppFilterMatch.DescribeGroupScope(Group(HotkeyScope.inherit)), "组：跟随默认");
        Check.Equal("所有窗口", AppFilterMatch.DescribeGroupScope(Group(HotkeyScope.all)), "组：所有窗口");
        Check.Equal("仅 chrome.exe", AppFilterMatch.DescribeGroupScope(Group(HotkeyScope.whitelist, "chrome.exe")),
            "组：白名单短标签");
        Check.Equal("排除 chrome.exe", AppFilterMatch.DescribeGroupScope(Group(HotkeyScope.blacklist, "chrome.exe")),
            "组：黑名单短标签");

        Check.Contains(AppFilterMatch.DescribeGroupScopeLong(Group(HotkeyScope.whitelist, "chrome.exe")),
            "绑定 > 组", "组的长文案写明优先级");
        Check.Contains(AppFilterMatch.DescribeGroupScopeLong(Group(HotkeyScope.whitelist)),
            "整组都不生效", "白名单为空时提示整组不生效");

        var file = new HotkeyFile();
        var binding = Binding(HotkeyScope.inherit);
        Check.Equal("跟随组",
            AppFilterMatch.DescribeScope(binding, Group(HotkeyScope.whitelist, "chrome.exe"), file),
            "绑定跟随组：短标签");
        Check.Contains(AppFilterMatch.DescribeScopeLong(binding, Group(HotkeyScope.whitelist, "chrome.exe"), file),
            "仅在组匹配的窗口生效", "绑定跟随组：长文案带出组的名单");
        Check.Contains(AppFilterMatch.DescribeScopeLong(binding, Group(HotkeyScope.all), file),
            "组不限制窗口", "绑定跟随组：组写所有窗口");
        Check.Contains(AppFilterMatch.DescribeScopeLong(Binding(HotkeyScope.all), Group(HotkeyScope.whitelist, "chrome.exe"), file),
            "不受组和全局默认名单限制", "绑定写全部窗口：明说组也挡不住");
    }

    private static void CapsLockChord()
    {
        Check.True(HotkeyChord.TryParse("capslock+h", out var caps, out _), "capslock+h 能解析");
        Check.True(caps.CapsLock, "带 CapsLock 前缀");
        Check.Equal((ushort)'H', caps.Vk, "主键 H");
        Check.False(caps.IsBare, "带 CapsLock 前缀不算单键（不会吞掉一个字符）");
        Check.Equal("capslock+h", caps.ToText(), "canonical 写法");
        Check.Equal("CapsLock+H", HotkeyChord.Format("capslock+h"), "显示写法");

        Check.True(HotkeyChord.TryParse("capslock+ctrl+shift+f4", out var mixed, out _), "多修饰键也能解析");
        Check.Equal("capslock+ctrl+shift+f4", mixed.ToText(), "多修饰键保持固定顺序");

        // 只写 capslock 时它是「主键 CapsLock」（和 f9 一样是单键），不是「CapsLock 前缀」：
        // 录入框不会产出这种写法（按 CapsLock 只当前缀），手写配置才可能遇到。
        Check.True(HotkeyChord.TryParse("capslock", out var bareCaps, out _), "只有 capslock 时解析成单键");
        Check.True(bareCaps.IsBare && bareCaps.Vk == Win32.VkCapital, "它是主键 CapsLock，不是前缀");

        // 精确匹配：F4 与 CapsLock+F4 / Ctrl+F4 不能互相顶替（用户报过 CapsLock+F4 触发 F4）。
        Check.True(HotkeyChord.TryParse("f4", out var f4, out _), "f4 能解析");
        Check.True(HotkeyChord.TryParse("ctrl+f4", out var ctrlF4, out _), "ctrl+f4 能解析");
        Check.True(f4.ModifiersMatch(KeyMods.None, capsHeld: false), "裸 F4：没修饰键、没按 CapsLock");
        Check.False(f4.ModifiersMatch(KeyMods.None, capsHeld: true), "按住 CapsLock 时裸 F4 不命中");
        Check.False(f4.ModifiersMatch(KeyMods.Ctrl, capsHeld: false), "多按 Ctrl 时裸 F4 不命中");
        Check.True(caps.ModifiersMatch(KeyMods.None, capsHeld: true), "CapsLock+H：按住 CapsLock 命中");
        Check.False(caps.ModifiersMatch(KeyMods.None, capsHeld: false), "CapsLock+H：没按 CapsLock 不命中");
        Check.True(ctrlF4.ModifiersMatch(KeyMods.Ctrl, capsHeld: false), "Ctrl+F4：Ctrl 命中");
        Check.False(ctrlF4.ModifiersMatch(KeyMods.Ctrl | KeyMods.Shift, capsHeld: false),
            "Ctrl+Shift+F4 不命中 Ctrl+F4（修饰键必须完全一致）");
    }

    /// <summary>内置预设组：播种的两个组不可删除，用户自建的组可以删。</summary>
    /// <summary>
    /// 用户报的预期：CapsLock 当修饰键时，按下的组合没绑定也要吞掉，
    /// 不能退化成单独那个键（CapsLock+C 不该输入 c）。
    /// </summary>
    private static void CapsLockSwallow()
    {
        bool modifier = AppState.CapsLockModifier;
        bool down = AppState.CapsLockIsDown;
        try
        {
            AppState.CapsLockModifier = true;
            AppState.CapsLockIsDown = true;
            Check.True(CapsLockStateMachine.ShouldSwallowWhileHeld(0x43, isDown: true),
                "按住 CapsLock 时未绑定的 C 要吞");
            Check.False(CapsLockStateMachine.ShouldSwallowWhileHeld(0x43, isDown: false),
                "keyup 交给键盘钩子的统一按键所有权表配对吞，不在这里判");
            Check.False(CapsLockStateMachine.ShouldSwallowWhileHeld(Win32.VkCapital, isDown: true),
                "CapsLock 自己由状态机处理");

            AppState.CapsLockIsDown = false;
            Check.False(CapsLockStateMachine.ShouldSwallowWhileHeld(0x43, isDown: true),
                "没按住 CapsLock，普通按键照常下传");

            AppState.CapsLockIsDown = true;
            AppState.CapsLockModifier = false;
            Check.False(CapsLockStateMachine.ShouldSwallowWhileHeld(0x43, isDown: true),
                "CapsLock 不是修饰键时不吞");
        }
        finally
        {
            AppState.CapsLockModifier = modifier;
            AppState.CapsLockIsDown = down;
        }
    }

    private static void HoldRepeatPolicy()
    {
        Check.True(HotkeyChord.TryParse("capslock+s", out var capsS, out _), "capslock+s 能解析");
        Check.True(capsS.RepeatsWhileHeld, "CapsLock+字母长按跟随系统重复");

        Check.True(HotkeyChord.TryParse("capslock+left", out var capsLeft, out _), "capslock+left 能解析");
        Check.True(capsLeft.RepeatsWhileHeld, "CapsLock+方向键长按跟随系统重复（移动光标）");

        Check.True(HotkeyChord.TryParse("capslock+ctrl+shift+s", out var capsCombo, out _),
            "capslock+多修饰键能解析");
        Check.True(capsCombo.RepeatsWhileHeld, "带 CapsLock 前缀且主键非修饰键：长按照常重复");

        Check.True(HotkeyChord.TryParse("f8", out var f8, out _), "f8 能解析");
        Check.False(f8.RepeatsWhileHeld, "裸单键仍一次按下只触发一次");
        Check.True(HotkeyChord.TryParse("a", out var bareA, out _), "a 能解析");
        Check.False(bareA.RepeatsWhileHeld, "裸字母不连发");
        Check.True(HotkeyChord.TryParse("ctrl+s", out var ctrlS, out _), "ctrl+s 能解析");
        Check.False(ctrlS.RepeatsWhileHeld, "不带 CapsLock 前缀的组合仍一次按下只触发一次");

        Check.True(HotkeyChord.TryParse("capslock", out var capOnly, out _), "只有 capslock 时是单键");
        Check.False(capOnly.RepeatsWhileHeld, "CapsLock 单键不连发");

        Check.True(HotkeyChord.IsModifierKey(0xA0), "LSHIFT 是修饰键");
        Check.True(HotkeyChord.IsModifierKey(0xA3), "RCONTROL 是修饰键");
        Check.True(HotkeyChord.IsModifierKey(0x12), "通用 ALT 是修饰键");
        Check.True(HotkeyChord.IsModifierKey(0x5B), "LWIN 是修饰键");
        Check.False(HotkeyChord.IsModifierKey('S'), "S 不是修饰键");
        Check.False(new HotkeyChord(0xA0, Array.Empty<ushort>(), capsLock: true).RepeatsWhileHeld,
            "主键是修饰键（Shift）的组合不跟随重复");
    }

    /// <summary>
    /// 长按 CapsLock+非修饰键：同一按下的 repeat keydown 每次都要返回同一绑定动作；
    /// 裸单键 / 修饰键 / 松开后的 repeat 不误触。模拟键盘钩子「所有权表 + 热键分发」的完整事件序列，
    /// 用触发次数断言首次一次、repeat 连续触发、松开停止。
    /// </summary>
    private static void HoldRepeatDispatch()
    {
        HotkeyFile beforeFile = HotkeyRegistry.File.Clone();
        bool beforeEnabled = HotkeyRegistry.GlobalEnabled;
        bool beforeSuspended = HotkeyRegistry.Suspended;
        bool oldDown = AppState.CapsLockIsDown;
        bool oldMod = AppState.CapsLockModifier;
        bool oldPhys = AppState.CapsLockPhysicallyDown;
        try
        {
            var file = new HotkeyFile();
            file.Groups.Add(new HotkeyGroup
            {
                Id = "g1",
                Name = "长按测试",
                Bindings =
                {
                    new HotkeyBinding { Id = "b1", Chord = "capslock+s", ActionId = "test.caps.s" },
                    new HotkeyBinding { Id = "b2", Chord = "capslock+left", ActionId = "test.caps.left" },
                    new HotkeyBinding { Id = "b3", Chord = "f8", ActionId = "test.f8" },
                    new HotkeyBinding { Id = "b4", Chord = "ctrl+s", ActionId = "test.ctrl.s" },
                },
            });
            file.Normalize();

            HotkeyRegistry.GlobalEnabled = true;
            HotkeyRegistry.Suspended = false;
            HotkeyRegistry.Load(file);
            AppState.CapsLockModifier = true;
            AppState.CapsLockIsDown = true;
            AppState.CapsLockPhysicallyDown = true;

            Check.Equal("test.caps.s", HotkeyRegistry.TryFire((ushort)'S'),
                "首次 keydown 正常触发绑定");
            Check.Equal("test.caps.s", HotkeyRegistry.TryFireRepeat((ushort)'S'),
                "系统 repeat keydown 继续触发同一绑定");
            Check.Equal("test.caps.s", HotkeyRegistry.TryFireRepeat((ushort)'S'),
                "后续 repeat keydown 仍继续触发同一绑定");
            HotkeyRegistry.KeyUp((ushort)'S');
            Check.True(HotkeyRegistry.TryFireRepeat((ushort)'S') is null,
                "松开后的 repeat 不再触发");
            Check.Equal("test.caps.s", HotkeyRegistry.TryFire((ushort)'S'),
                "再次按下重新触发一次");
            HotkeyRegistry.KeyUp((ushort)'S');

            Check.Equal("test.caps.left", HotkeyRegistry.TryFire((ushort)0x25),
                "CapsLock+左方向键首次触发");
            Check.Equal("test.caps.left", HotkeyRegistry.TryFireRepeat((ushort)0x25),
                "CapsLock+左方向键长按连续触发");
            HotkeyRegistry.KeyUp((ushort)0x25);

            AppState.CapsLockIsDown = false;
            Check.Equal("test.f8", HotkeyRegistry.TryFire((ushort)0x77),
                "裸 F8 首次触发");
            Check.True(HotkeyRegistry.TryFireRepeat((ushort)0x77) is null,
                "裸 F8 自动重复不连发");
            HotkeyRegistry.KeyUp((ushort)0x77);

            Check.True(HotkeyRegistry.TryFireRepeat(0xA0) is null,
                "Shift 自动重复不触发任何绑定");
            Check.True(HotkeyRegistry.TryFireRepeat(0x11) is null,
                "Ctrl 自动重复不触发任何绑定");
            Check.True(HotkeyRegistry.TryFireRepeat(Win32.VkCapital) is null,
                "CapsLock 自身自动重复不触发绑定");

            // 完整所有权 + 分发流程：触发次数口径（长按派发 repeat keydown 时动作应被重复触发）。
            AppState.CapsLockIsDown = true;
            var ownership = new HookKeyOwnership();
            int triggered = 0;
            void Down(ushort vk, bool repeat)
            {
                if (repeat)
                {
                    if (!ownership.IsHotkeyOwned(vk)) return;
                    if (HotkeyRegistry.TryFireRepeat(vk) != null) triggered++;
                    return;
                }
                if (HotkeyRegistry.TryFire(vk) != null)
                {
                    triggered++;
                    ownership.OwnHotkey(vk);
                }
            }
            void Up(ushort vk)
            {
                HotkeyRegistry.KeyUp(vk);
                ownership.ConsumeSwallowedUp(vk);
            }

            Down((ushort)'S', repeat: false);
            Check.Equal(1, triggered, "首次按下只触发一次");
            Down((ushort)'S', repeat: true);
            Down((ushort)'S', repeat: true);
            Check.Equal(3, triggered, "长按 repeat keydown 按系统节奏持续触发（首次 + 2 次重复）");
            Up((ushort)'S');
            Down((ushort)'S', repeat: true);
            Check.Equal(3, triggered, "松开后的迟到 repeat 不触发（停止）");
            Check.True(ownership.IsHotkeyOwned((ushort)'S') == false, "松开后热键所有权清账");

            int beforeModifier = triggered;
            Down(0xA0, repeat: true);
            Down(0x11, repeat: true);
            Check.Equal(beforeModifier, triggered, "修饰键自动重复不误触动作");
            Down((ushort)'S', repeat: false);
            Check.Equal(beforeModifier + 1, triggered, "下一次新的 CapsLock+S 按下重新触发");
            Up((ushort)'S');

            // 注入事件在钩子入口就被过滤，不会进入热键分发。
            Check.True(KeyboardHook.IsInjected(Win32.LlkhfInjected), "LLKHF_INJECTED 判为注入事件");
            Check.False(KeyboardHook.IsInjected(0), "物理 keydown 不当作注入事件");
            Check.False(KeyboardHook.IsInjected(Win32.LlkhfExtended), "其它 flags 不影响注入判定");
        }
        finally
        {
            HotkeyRegistry.Load(beforeFile);
            HotkeyRegistry.GlobalEnabled = beforeEnabled;
            HotkeyRegistry.Suspended = beforeSuspended;
            AppState.CapsLockIsDown = oldDown;
            AppState.CapsLockModifier = oldMod;
            AppState.CapsLockPhysicallyDown = oldPhys;
            KeyboardHook.ClearKeyState();
        }
    }

    /// <summary>
    /// 统一按键所有权：热键命中的键不放进「重复也吞」的账；配对 keyup 必吞并清账；
    /// 开跑前准备（PrepareToRun）在 CapsLock 仍物理按住时不清逻辑按下态（否则长按重复匹配不到 CapsLock 前缀）。
    /// </summary>
    private static void HookOwnershipAndState()
    {
        var own = new HookKeyOwnership();
        own.OwnHotkey(0x53);
        Check.True(own.IsHotkeyOwned(0x53), "热键命中记「归热键」");
        Check.False(own.IsSwallowed(0x53), "归热键的键不放进「重复也吞」的账");
        Check.Equal(1, own.PendingSwallowedCount, "待配对 keyup 计数含归热键");
        own.OwnHotkey(0x53);
        Check.Equal(1, own.PendingSwallowedCount, "重复标记不重复计数");
        Check.True(own.ConsumeSwallowedUp(0x53), "归热键的配对 keyup 仍必吞");
        Check.False(own.IsHotkeyOwned(0x53), "keyup 后清账");
        Check.False(own.ConsumeSwallowedUp(0x53), "抬起只吞一次");

        own.OwnHotkey(0x53);
        own.SwallowDown(0x53);
        Check.True(own.IsSwallowed(0x53), "改判整段吞的键自动重复继续吞");
        Check.False(own.IsHotkeyOwned(0x53), "改判整段吞后不再归热键重复");
        Check.True(own.ConsumeSwallowedUp(0x53), "整段吞的配对 keyup 被吞");
        own.SwallowDown(0x41);
        own.Clear();
        Check.Equal(0, own.PendingSwallowedCount, "Clear 清掉两类未配对账");

        bool oldDown = AppState.CapsLockIsDown;
        bool oldPhys = AppState.CapsLockPhysicallyDown;
        bool oldOther = AppState.OtherKeyPressed;
        int oldPress = AppState.CapsLockPressTime;
        try
        {
            AppState.CapsLockIsDown = true;
            AppState.CapsLockPhysicallyDown = true;
            AppState.CapsLockPressTime = 12345;
            AppState.OtherKeyPressed = true;
            AutomationRunner.PrepareToRun();
            Check.True(AppState.CapsLockIsDown, "CapsLock 物理按住时开跑准备不清逻辑按下态");
            Check.Equal(12345, AppState.CapsLockPressTime, "开跑准备不清按下时间（长按判定不变）");
            Check.True(AppState.OtherKeyPressed, "开跑准备不清「已按其它键」标记");

            AppState.CapsLockPhysicallyDown = false;
            AutomationRunner.PrepareToRun();
            Check.False(AppState.CapsLockIsDown, "CapsLock 已松开时残留逻辑态照旧清掉");
            Check.Equal(0, AppState.CapsLockPressTime, "残留按下时间清掉");
            Check.False(AppState.OtherKeyPressed, "残留标记清掉");
        }
        finally
        {
            AppState.CapsLockIsDown = oldDown;
            AppState.CapsLockPhysicallyDown = oldPhys;
            AppState.CapsLockPressTime = oldPress;
            AppState.OtherKeyPressed = oldOther;
        }

        // CapsLock 单键状态机语义不变：按住超过阈值松开不补 Esc、清掉逻辑态，其它键标记归零。
        bool wasModifier = AppState.CapsLockModifier;
        bool wasDown2 = AppState.CapsLockIsDown;
        bool wasOther2 = AppState.OtherKeyPressed;
        int wasPress2 = AppState.CapsLockPressTime;
        bool wasManual = AppState.CapsLockManuallyEnabled;
        try
        {
            AppState.CapsLockModifier = true;
            AppState.CapsLockIsDown = false;
            AppState.OtherKeyPressed = false;
            AppState.CapsLockManuallyEnabled = true;

            Check.True(CapsLockStateMachine.TryHandle(Win32.VkCapital, true, false, true, out bool swallowDown),
                "CapsLock 按下由状态机处理");
            Check.True(swallowDown, "修饰键模式吞 CapsLock 按下");
            Check.True(AppState.CapsLockIsDown, "状态机记下逻辑按下态");

            AppState.CapsLockPressTime = Environment.TickCount - 500;
            Check.True(CapsLockStateMachine.TryHandle(Win32.VkCapital, false, true, true, out bool swallowUp),
                "CapsLock 长按后抬起由状态机处理");
            Check.True(swallowUp, "修饰键模式吞 CapsLock 抬起");
            Check.False(AppState.CapsLockIsDown, "长按松开清逻辑按下态");
            Check.False(AppState.OtherKeyPressed, "长按松开重置其它键标记");
        }
        finally
        {
            AppState.CapsLockModifier = wasModifier;
            AppState.CapsLockIsDown = wasDown2;
            AppState.OtherKeyPressed = wasOther2;
            AppState.CapsLockPressTime = wasPress2;
            AppState.CapsLockManuallyEnabled = wasManual;
        }
    }

    private static void BuiltInGroups()
    {
        Check.True(LTools.Features.HotkeySeeding.IsBuiltInGroup(new HotkeyGroup { Name = "CapsLock 经典" }),
            "种子的「CapsLock 经典」是内置组");
        Check.True(LTools.Features.HotkeySeeding.IsBuiltInGroup(new HotkeyGroup { Name = "截图 Pro" }),
            "「截图 Pro」组是内置组");
        Check.False(LTools.Features.HotkeySeeding.IsBuiltInGroup(new HotkeyGroup { Name = "我的热键" }),
            "用户自建的组不是内置组");

        // 改过名的内置组靠 BuiltIn 标记仍然认得出（不能因为改名就变回可删）
        Check.True(LTools.Features.HotkeySeeding.IsBuiltInGroup(new HotkeyGroup { Name = "我的经典键", BuiltIn = true }),
            "改过名的内置组靠 BuiltIn 标记认得出");

        // 编辑副本（设置页保存走 Clone）不能把这个标记丢掉
        var file = new HotkeyFile
        {
            Groups = new List<HotkeyGroup> { new() { Name = "CapsLock 经典", BuiltIn = true } },
        };
        Check.True(file.Clone().Groups[0].BuiltIn, "克隆保留 BuiltIn（编辑副本保存后仍不可删）");
    }
}
