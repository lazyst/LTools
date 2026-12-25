using System;
using System.Collections.Generic;
using System.IO;
using LTools.Config;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Features.Units.Input;
using LTools.Hooks;
using LTools.Native;

namespace LTools.Core.SelfTest;

/// <summary>
/// 键鼠回放「回放内容」（全部 / 仅键盘 / 仅鼠标）：只测纯逻辑（解析 / 中文名 / 事件归类 / 计数），
/// 真回放由回放器负责、冒烟碰不到输入注入。过滤语义写死在 <see cref="MacroPlaybackContents"/>，
/// 回放器只调它——这里断言的就是回放器唯一依赖的那几件事。
/// </summary>
internal static class MacroSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("macro", "回放内容：英文键解析与回写", ParseAndId));
        cases.Add(new("macro", "回放内容：中文名", Labels));
        cases.Add(new("macro", "回放内容：事件归类（按键 / 鼠标）", Acception));
        cases.Add(new("macro", "回放内容：过滤后的事件计数", Counting));
        cases.Add(new("macro", "录制数据：编码 / 解码往返", DataRoundTrip));
        cases.Add(new("macro", "录制数据：坏数据与残行", DataParse));
        cases.Add(new("macro", "回放参数：夹回合法区间", PlaybackNormalized));
        cases.Add(new("macro", "回放步骤：参数表与默认值", UnitSpecs));
        cases.Add(new("macro", "回放步骤：没数据 = 校验错误", ValidateWithoutData));
        cases.Add(new("macro", "热键：默认值与 CapsLock 前缀解析", HotkeyDefaults));
        cases.Add(new("macro", "热键：旧默认一次性迁移，自定义值不动", LegacyHotkeyMigration));
        cases.Add(new("macro", "录制：默认不保留 LTools 快捷键（透明录制）", RecordingKeepHotkeysDefault));
        cases.Add(new("macro", "停止热键：F4 与 CapsLock+F4 不互相顶替", StopHotkeysAreDistinct));
        cases.Add(new("macro", "按键所有权：吞下的 keydown 配对 keyup 与自动重复", KeyOwnershipPairs));
        cases.Add(new("macro", "录制：CapsLock+F2 结束后 CapsLock 状态恢复、其他键不被卡住", CapsLockRecordingOwnership));
    }

    private static void ParseAndId()
    {
        Check.Equal(MacroPlaybackContent.All, MacroPlaybackContents.Parse(null), "null = 全部");
        Check.Equal(MacroPlaybackContent.All, MacroPlaybackContents.Parse(""), "空串 = 全部");
        Check.Equal(MacroPlaybackContent.All, MacroPlaybackContents.Parse("  "), "只有空白 = 全部");
        Check.Equal(MacroPlaybackContent.All, MacroPlaybackContents.Parse("全部"), "认不出的写法退回全部（别静默变成仅键盘）");

        Check.Equal(MacroPlaybackContent.Keyboard, MacroPlaybackContents.Parse("keyboard"), "keyboard");
        Check.Equal(MacroPlaybackContent.Mouse, MacroPlaybackContents.Parse("mouse"), "mouse");
        Check.Equal(MacroPlaybackContent.Mouse, MacroPlaybackContents.Parse(" MOUSE "), "大小写与空白都容错");

        Check.Equal("all", MacroPlaybackContents.Id(MacroPlaybackContent.All), "写回 all");
        Check.Equal("keyboard", MacroPlaybackContents.Id(MacroPlaybackContent.Keyboard), "写回 keyboard");
        Check.Equal("mouse", MacroPlaybackContents.Id(MacroPlaybackContent.Mouse), "写回 mouse");

        // 往返：配置里写什么都能原样读回来
        foreach (var content in new[]
                 {
                     MacroPlaybackContent.All, MacroPlaybackContent.Keyboard, MacroPlaybackContent.Mouse,
                 })
        {
            Check.Equal(content, MacroPlaybackContents.Parse(MacroPlaybackContents.Id(content)),
                $"往返保持：{MacroPlaybackContents.Label(content)}");
        }
    }

    private static void Labels()
    {
        Check.Equal("全部", MacroPlaybackContents.Label(MacroPlaybackContent.All), "全部");
        Check.Equal("仅键盘", MacroPlaybackContents.Label(MacroPlaybackContent.Keyboard), "仅键盘");
        Check.Equal("仅鼠标", MacroPlaybackContents.Label(MacroPlaybackContent.Mouse), "仅鼠标");
    }

    private static void Acception()
    {
        // 全部：什么都放
        foreach (MacroEventKind kind in Range(MacroEventKind.KeyDown, MacroEventKind.HWheel))
            Check.True(MacroPlaybackContents.Accepts(MacroPlaybackContent.All, kind), $"全部要放 {kind}");

        // 仅键盘：只放按下 / 抬起
        Check.True(MacroPlaybackContents.Accepts(MacroPlaybackContent.Keyboard, MacroEventKind.KeyDown), "仅键盘放 KeyDown");
        Check.True(MacroPlaybackContents.Accepts(MacroPlaybackContent.Keyboard, MacroEventKind.KeyUp), "仅键盘放 KeyUp");
        Check.False(MacroPlaybackContents.Accepts(MacroPlaybackContent.Keyboard, MacroEventKind.MouseMove), "仅键盘跳过鼠标移动");
        Check.False(MacroPlaybackContents.Accepts(MacroPlaybackContent.Keyboard, MacroEventKind.MouseDown), "仅键盘跳过按下鼠标");
        Check.False(MacroPlaybackContents.Accepts(MacroPlaybackContent.Keyboard, MacroEventKind.MouseUp), "仅键盘跳过抬起鼠标");
        Check.False(MacroPlaybackContents.Accepts(MacroPlaybackContent.Keyboard, MacroEventKind.Wheel), "仅键盘跳过滚轮");
        Check.False(MacroPlaybackContents.Accepts(MacroPlaybackContent.Keyboard, MacroEventKind.HWheel), "仅键盘跳过横向滚轮");

        // 仅鼠标：鼠标一侧全放，按键全跳过（写成「不是按键」，以后加鼠标事件类型不会漏）
        Check.False(MacroPlaybackContents.Accepts(MacroPlaybackContent.Mouse, MacroEventKind.KeyDown), "仅鼠标跳过 KeyDown");
        Check.False(MacroPlaybackContents.Accepts(MacroPlaybackContent.Mouse, MacroEventKind.KeyUp), "仅鼠标跳过 KeyUp");
        foreach (MacroEventKind kind in Range(MacroEventKind.MouseMove, MacroEventKind.HWheel))
        {
            if (kind is MacroEventKind.KeyDown or MacroEventKind.KeyUp) continue;
            Check.True(MacroPlaybackContents.Accepts(MacroPlaybackContent.Mouse, kind), $"仅鼠标放 {kind}");
        }
    }

    private static void Counting()
    {
        var events = new List<MacroEvent>
        {
            new() { Kind = MacroEventKind.KeyDown, Vk = 0x41 },
            new() { Kind = MacroEventKind.MouseMove, X = 10, Y = 20 },
            new() { Kind = MacroEventKind.KeyUp, Vk = 0x41 },
            new() { Kind = MacroEventKind.MouseDown, Data = 1 },
            new() { Kind = MacroEventKind.MouseUp, Data = 1 },
        };

        Check.Equal(5, MacroPlaybackContents.CountAccepted(events, MacroPlaybackContent.All), "全部 = 5 条");
        Check.Equal(2, MacroPlaybackContents.CountAccepted(events, MacroPlaybackContent.Keyboard), "仅键盘 = 2 条");
        Check.Equal(3, MacroPlaybackContents.CountAccepted(events, MacroPlaybackContent.Mouse), "仅鼠标 = 3 条");

        Check.Equal(0, MacroPlaybackContents.CountAccepted(null, MacroPlaybackContent.All), "null 列表 = 0");
        Check.Equal(0, MacroPlaybackContents.CountAccepted(new List<MacroEvent>(), MacroPlaybackContent.Keyboard),
            "空列表 = 0");

        // 只有键盘的录制勾「仅鼠标」：0 ⇒ 回放器要明确报错，而不是假装放完了
        var keysOnly = new List<MacroEvent> { new() { Kind = MacroEventKind.KeyDown, Vk = 0x41 } };
        Check.Equal(0, MacroPlaybackContents.CountAccepted(keysOnly, MacroPlaybackContent.Mouse),
            "只有键盘的录制在「仅鼠标」下没有内容");
    }

    private static void DataRoundTrip()
    {
        var data = new MacroData
        {
            DurationMs = 1234,
            DesktopLeft = -1920,
            DesktopTop = 0,
            DesktopWidth = 3840,
            DesktopHeight = 1080,
            Events =
            {
                new MacroEvent { TimeMs = 0, Kind = MacroEventKind.KeyDown, Vk = 0x41, Flags = 1 },
                new MacroEvent { TimeMs = 12, Kind = MacroEventKind.MouseMove, X = -5, Y = 900 },
                new MacroEvent { TimeMs = 30, Kind = MacroEventKind.MouseDown, X = 100, Y = 200, Data = 1 },
                new MacroEvent { TimeMs = 60, Kind = MacroEventKind.Wheel, X = 100, Y = 200, Data = -120 },
                new MacroEvent { TimeMs = 90, Kind = MacroEventKind.HWheel, X = 100, Y = 200, Data = 120 },
                new MacroEvent { TimeMs = 120, Kind = MacroEventKind.KeyUp, Vk = 0x41, Flags = 1 },
            },
        };

        MacroData? back = MacroData.Parse(data.Serialize());
        Check.True(back != null, "编码后解得回来");
        if (back == null) return;

        Check.Equal(1234, back.DurationMs, "时长原样");
        Check.Equal(-1920, back.DesktopLeft, "桌面左偏移原样（多屏可以是负数）");
        Check.Equal(3840, back.DesktopWidth, "桌面宽原样");
        Check.Equal(data.Events.Count, back.Events.Count, "事件条数原样");

        for (int i = 0; i < data.Events.Count && i < back.Events.Count; i++)
        {
            MacroEvent a = data.Events[i], b = back.Events[i];
            Check.Equal(a.TimeMs, b.TimeMs, $"第 {i} 条：时间");
            Check.Equal(a.Kind, b.Kind, $"第 {i} 条：类型");
            Check.Equal(a.Vk, b.Vk, $"第 {i} 条：虚键");
            Check.Equal(a.X, b.X, $"第 {i} 条：X");
            Check.Equal(a.Y, b.Y, $"第 {i} 条：Y");
            Check.Equal(a.Data, b.Data, $"第 {i} 条：数据");
            Check.Equal(a.Flags, b.Flags, $"第 {i} 条：标志");
        }

        Check.Equal("1.2 秒 · 6 事件", data.Summary, "摘要文案");
        Check.Equal("120 ms", new MacroData { DurationMs = 120 }.DurationText, "不足 1 秒按毫秒说");
    }

    private static void DataParse()
    {
        Check.True(MacroData.Parse(null) == null, "null = 没有数据");
        Check.True(MacroData.Parse("   ") == null, "空白 = 没有数据");
        Check.True(MacroData.Parse("hello") == null, "没有 v1 头 = 认不出");

        MacroData? headerOnly = MacroData.Parse("v1 100 0,0,1920,1080");
        Check.True(headerOnly is { IsEmpty: true } && headerOnly.DurationMs == 100,
            "只有头：0 条事件，时长照读");

        // 残行（字段不够）跳过，能放多少放多少
        MacroData? truncated = MacroData.Parse("v1 500 0,0,1920,1080\n5 1 65 0 0 0\n7 2 0 10 20 0 0\n");
        Check.Equal(1, truncated?.Events.Count ?? -1, "残行跳过，好的那条还在");

        // 头里没写时长（0）就别显示 0：退到最后一个事件的时间
        MacroData? noDuration = MacroData.Parse("v1 0 0,0,1920,1080\n50 0 65 0 0 0 0\n");
        Check.Equal(50, noDuration?.DurationMs ?? -1, "时长缺省 = 最后一个事件的时间");

        Check.False(new MacroData().IsEmpty == false, "空数据 IsEmpty");
    }

    private static void PlaybackNormalized()
    {
        MacroPlayback d = MacroPlayback.Default;
        Check.Equal(1.0, d.Speed, "默认速度 1×");
        Check.Equal(1, d.Loops, "默认 1 次");
        Check.Equal(0, d.CountdownMs, "默认不倒计时");
        Check.Equal(0, d.GapMs, "默认无循环间隔");
        Check.Equal(MacroPlaybackContent.All, d.Content, "默认全部");

        MacroPlayback bad = new MacroPlayback(0, 0, -1, MacroPlaybackContent.Keyboard).Normalized();
        Check.Equal(1.0, bad.Speed, "速度 0 → 1×（不除零）");
        Check.Equal(1, bad.Loops, "循环 0 → 1 次");
        Check.Equal(0, bad.CountdownMs, "倒计时负数 → 0");
        Check.Equal(0, new MacroPlayback(1, 1, 0, MacroPlaybackContent.All, -5).Normalized().GapMs,
            "循环间隔负数 → 0");
        Check.Equal(MacroPlaybackContent.Keyboard, bad.Content, "内容原样");

        MacroPlayback high = new MacroPlayback(9, 120, 99_999, MacroPlaybackContent.Mouse).Normalized();
        Check.Equal(5.0, high.Speed, "速度上限 5×");
        Check.Equal(99, high.Loops, "循环上限 99");
        Check.Equal(10_000, high.CountdownMs, "倒计时上限 10 秒");
        Check.Equal(60_000, new MacroPlayback(1, 1, 0, MacroPlaybackContent.All, 99_999).Normalized().GapMs,
            "循环间隔上限 60 秒");

        Check.Equal(-1, new MacroPlayback(1, -1, 0, MacroPlaybackContent.All).Normalized().Loops,
            "-1 = 无限循环，原样保留");
    }

    private static void UnitSpecs()
    {
        var unit = new MacroUnit();
        Check.Equal("input.macro", unit.Spec.Key, "单元键不变（老动作照跑）");
        Check.Equal("键鼠回放", unit.Spec.Name, "名字");

        InputSpec? data = InputOf(unit.Spec, MacroUnit.DataKey);
        Check.True(data is { Required: true }, "录制数据必填");
        Check.Equal(InputEditor.macroData, data?.Editor, "用自定义编辑器（摘要 + 录制 / 来源）");

        InputSpec? content = InputOf(unit.Spec, "content");
        Check.Equal(MacroPlaybackContents.AllId, content?.Default?.AsText(), "回放内容默认 all");
        Check.True(content?.Options != null && content.Options.Count == MacroPlaybackContents.Keys.Length,
            "回放内容选项 = 全部 / 仅键盘 / 仅鼠标");
        Check.True(content?.Labels?.ContainsKey(MacroPlaybackContents.MouseId) == true, "选项带中文名");

        Check.Equal(1.0, InputOf(unit.Spec, "speed")?.Default?.AsNumber() ?? -1, "速度默认 1×");
        Check.Equal(1.0, InputOf(unit.Spec, "loops")?.Default?.AsNumber() ?? -1, "循环默认 1 次");
        Check.Equal(0.0, InputOf(unit.Spec, "countdownMs")?.Default?.AsNumber() ?? -1, "倒计时默认 0");
        Check.Equal(0.0, InputOf(unit.Spec, "gapMs")?.Default?.AsNumber() ?? -1, "循环间隔默认 0");
    }

    private static void ValidateWithoutData()
    {
        var program = new ActionProgram { Name = "试试" };
        Step step = Step.Of(MacroAction.UnitKey);
        program.Steps.Add(step);

        ActionValidationResult result = ActionValidator.Validate(program);
        Check.True(HasIssue(result, "data", IssueSeverity.error), "没有数据 = 校验报错");
        Check.False(HasIssue(result, "data", IssueSeverity.warning), "缺数据不该只是警告");

        step.In[MacroAction.DataKey] = StepArg.FromText(
            new MacroData { Events = { new MacroEvent { Kind = MacroEventKind.KeyDown, Vk = 0x41 } } }
                .Serialize());

        ActionValidationResult ok = ActionValidator.Validate(program);
        Check.False(HasIssue(ok, "data", IssueSeverity.error), "有数据就不再报 data 的错");
    }

    /// <summary>
    /// 三个热键的默认值都是 CapsLock 组合；解析走 <see cref="HotkeyChord"/>，
    /// <see cref="MacroSettings.Load"/> 预解析出的 VK / caps 标记要和录入框、钩子一致。
    /// </summary>
    private static void HotkeyDefaults()
    {
        var config = new MacroConfig();
        Check.Equal("capslock+f2", config.RecordHotkey, "录制默认 CapsLock+F2");
        Check.Equal("capslock+f3", config.PlaybackStopHotkey, "普通停止默认 CapsLock+F3");
        Check.Equal("capslock+f4", config.ResidentStopHotkey, "常驻停止默认 CapsLock+F4");

        Check.True(MacroSettings.TryParseHotkey("capslock+f2", out ushort rv, out ushort[] rm,
            out bool rc, out string rerr), $"录制热键能解析：{rerr}");
        Check.Equal((ushort)0x71, rv, "F2 的 VK");
        Check.Equal(0, rm.Length, "没有其它修饰键");
        Check.True(rc, "带 CapsLock 前缀");

        Check.True(MacroSettings.TryParseHotkey("capslock+f3", out ushort pv, out _, out bool pc, out _),
            "普通停止能解析");
        Check.Equal((ushort)0x72, pv, "F3 的 VK");
        Check.True(pc, "带 CapsLock 前缀");

        Check.True(MacroSettings.TryParseHotkey("capslock+f4", out ushort sv, out _, out bool sc, out _),
            "常驻停止能解析");
        Check.Equal((ushort)0x73, sv, "F4 的 VK");
        Check.True(sc, "带 CapsLock 前缀");

        // 非 CapsLock 的写法仍然支持（老配置 / 用户自定义），且不会被当成 caps 前缀
        Check.True(MacroSettings.TryParseHotkey("ctrl+f2", out ushort cv, out ushort[] cm,
            out bool cc, out _), "ctrl+f2 仍能解析");
        Check.Equal((ushort)0x71, cv, "主键 F2");
        Check.Equal(1, cm.Length, "一个 Ctrl");
        Check.False(cc, "没有 CapsLock 前缀");
        Check.Equal("CapsLock+F3", MacroSettings.FormatHotkey("capslock+f3"), "显示写成 CapsLock+F3");

        // 物理按下态由钩子写（录制 / 独占运行吞掉 CapsLock 时也写）：不看状态机也要认得出。
        bool wasDown = AppState.CapsLockPhysicallyDown;
        try
        {
            AppState.CapsLockPhysicallyDown = true;
            Check.True(MacroSettings.IsCapsLockHeld(), "钩子记下的物理按下态能命中");
            Check.False(MacroSettings.ChordModifiersDown(Array.Empty<ushort>(), capsLock: false),
                "按住 CapsLock 时裸 F4 不命中（不能顶替 CapsLock+F4）");
            Check.True(MacroSettings.ChordModifiersDown(Array.Empty<ushort>(), capsLock: true),
                "CapsLock 前缀命中");
        }
        finally
        {
            AppState.CapsLockPhysicallyDown = wasDown;
        }
    }

    /// <summary>
    /// 录制默认走透明模式：不保留 LTools 快捷键，录到的就是目标程序实际收到的输入。
    /// 用户可在「键鼠回放 → 设置」打开；这里只钉住默认值，避免以后改配置时悄悄变默认。
    /// </summary>
    private static void RecordingKeepHotkeysDefault()
    {
        Check.False(new MacroConfig().KeepHotkeysWhileRecording,
            "默认 KeepHotkeysWhileRecording = false（透明录制）");
    }

    /// <summary>
    /// 用户报过：同时绑定 <c>F4</c> 与 <c>CapsLock+F4</c> 时，按 CapsLock+F4 触发的是 F4。
    /// 停止热键必须和快捷键一样做「修饰键 + CapsLock 完全一致」匹配。
    /// </summary>
    private static void StopHotkeysAreDistinct()
    {
        bool wasCaps = AppState.CapsLockPhysicallyDown;
        try
        {
            var cfg = new AppConfig();
            cfg.Macros ??= new MacroConfig();
            cfg.Macros.PlaybackStopHotkey = "f4";
            cfg.Macros.ResidentStopHotkey = "capslock+f4";
            MacroSettings.Load(cfg);

            AppState.CapsLockPhysicallyDown = true;
            Check.False(MacroSettings.IsPlaybackStopChordDown(0x73),
                "按住 CapsLock 时不命中裸 F4");
            Check.True(MacroSettings.IsResidentStopChordDown(0x73),
                "按住 CapsLock 时命中 CapsLock+F4");

            AppState.CapsLockPhysicallyDown = false;
            Check.True(MacroSettings.IsPlaybackStopChordDown(0x73),
                "没按 CapsLock 时命中裸 F4");
            Check.False(MacroSettings.IsResidentStopChordDown(0x73),
                "没按 CapsLock 时不命中 CapsLock+F4");
        }
        finally
        {
            AppState.CapsLockPhysicallyDown = wasCaps;
            MacroSettings.Load(new AppConfig());
        }
    }

    /// <summary>
    /// 统一按键所有权表：被吞的 keydown 记账到配对 keyup（只吞一次），自动重复可查；
    /// CapsLock 的所有者记录在抬起时取出并清空。纯数据结构，自测直接断言。
    /// </summary>
    private static void KeyOwnershipPairs()
    {
        var own = new HookKeyOwnership();
        Check.False(own.IsSwallowed(0x41), "没吞过 = 不在账上");
        own.SwallowDown(0x41);
        Check.True(own.IsSwallowed(0x41), "吞下 keydown 后账上有它（自动重复继续吞）");
        Check.Equal(1, own.PendingSwallowedCount, "待配对抬起数 = 1");
        Check.True(own.ConsumeSwallowedUp(0x41), "配对 keyup 被吞掉");
        Check.False(own.ConsumeSwallowedUp(0x41), "抬起只吞一次");
        Check.Equal(0, own.PendingSwallowedCount, "配对后清账");

        own.ClaimCapsLock(CapsLockKeyOwner.Recorder);
        Check.Equal(CapsLockKeyOwner.Recorder, own.CapsOwner, "CapsLock 所有者已登记");
        Check.Equal(CapsLockKeyOwner.Recorder, own.TakeCapsLockUpOwner(), "抬起取回同一个所有者");
        Check.Equal(CapsLockKeyOwner.None, own.CapsOwner, "抬起后所有者清空");

        own.SwallowDown(0x42);
        own.ClaimCapsLock(CapsLockKeyOwner.StateMachineSwallowed);
        own.Clear();
        Check.Equal(0, own.PendingSwallowedCount, "Clear 清掉吞键账");
        Check.Equal(CapsLockKeyOwner.None, own.CapsOwner, "Clear 清掉 CapsLock 所有者");
    }

    /// <summary>
    /// 用户报过：CapsLock+F2 开始 / 结束键鼠录制后键盘无响应。
    /// 根因是录制开始前按下的 CapsLock 归状态机（CapsLockIsDown=true），录制中松开时
    /// keyup 绕过了状态机；停止后 ShouldSwallowWhileHeld 把后续所有键全吞掉。
    /// 这里用真实 KeyboardHook.HandleKeyEvent 驱动完整录制路径（不装系统钩子）。
    /// </summary>
    private static void CapsLockRecordingOwnership()
    {
        MacroSettings.Load(new AppConfig { Macros = new MacroConfig() });
        bool oldModifier = AppState.CapsLockModifier;
        bool oldDown = AppState.CapsLockIsDown;
        bool oldPhys = AppState.CapsLockPhysicallyDown;
        int oldPress = AppState.CapsLockPressTime;
        bool oldOther = AppState.OtherKeyPressed;
        bool oldManual = AppState.CapsLockManuallyEnabled;
        try
        {
            if (MacroRecorder.IsRecording) MacroRecorder.Stop(force: true);
            KeyboardHook.ClearKeyState();
            AppState.CapsLockModifier = true;
            AppState.CapsLockIsDown = false;
            AppState.CapsLockPhysicallyDown = false;
            AppState.CapsLockPressTime = 0;
            AppState.OtherKeyPressed = false;
            // 避免状态机在自测里为了对齐指示灯去注入 CapsLock。
            AppState.CapsLockManuallyEnabled = true;

            uint t = 10_000;
            Check.True(KeyboardHook.HandleKeyEvent((ushort)Win32.VkCapital, true, false, t, 0),
                "CapsLock 按下由状态机吞掉（修饰键模式）");
            Check.True(AppState.CapsLockIsDown, "状态机记下 CapsLock 逻辑按下");

            Check.True(KeyboardHook.HandleKeyEvent(0x71, true, false, t + 10, 0),
                "CapsLock+F2 按下：录制热键吞掉");
            Check.True(MacroRecorder.IsRecording, "开始录制");
            Check.True(KeyboardHook.HandleKeyEvent(0x71, true, false, t + 20, 0),
                "录制热键自动重复继续吞");
            Check.True(MacroRecorder.IsRecording, "自动重复没有把录制又停掉");
            Check.True(KeyboardHook.HandleKeyEvent(0x71, false, true, t + 30, 0),
                "录制热键抬起配对吞掉");

            Check.False(KeyboardHook.HandleKeyEvent(0x4B, true, false, t + 40, 0),
                "录制中普通键放行");
            Check.False(KeyboardHook.HandleKeyEvent(0x4B, false, true, t + 50, 0),
                "录制中普通键抬起放行");

            // 根因路径：录制开始前按住的 CapsLock（归状态机）在录制中松开。
            Check.True(KeyboardHook.HandleKeyEvent((ushort)Win32.VkCapital, false, true, t + 60, 0),
                "录制中松开开始前按住的 CapsLock：抬起由状态机收尾并吞掉");
            Check.False(AppState.CapsLockIsDown, "CapsLock 逻辑按下态已清（停止后不会吞光其他键）");

            // 第二次 CapsLock+F2 停止：录制中按下的 CapsLock 归录制吞，停止后才抬起也要配对吞。
            // Stop 有 600ms 开录防抖（真实时间），自测里等过防抖窗口再按停止键。
            System.Threading.Thread.Sleep(650);
            Check.True(KeyboardHook.HandleKeyEvent((ushort)Win32.VkCapital, true, false, t + 70, 0),
                "录制中按下 CapsLock 被录制吞掉（不录进宏）");
            Check.True(KeyboardHook.HandleKeyEvent(0x71, true, false, t + 80, 0),
                "再按 CapsLock+F2 停止录制");
            Check.False(MacroRecorder.IsRecording, "录制已停止");
            Check.True(KeyboardHook.HandleKeyEvent(0x71, false, true, t + 90, 0),
                "停止键抬起仍被配对吞掉");
            Check.True(KeyboardHook.HandleKeyEvent((ushort)Win32.VkCapital, false, true, t + 100, 0),
                "停止后才松开的 CapsLock 抬起仍被录制配对吞掉");
            Check.False(AppState.CapsLockIsDown, "停止后 CapsLock 逻辑态仍是松开的");

            // 修复前：CapsLockIsDown 残留为 true，ShouldSwallowWhileHeld 把这里之后所有按键吞光。
            Check.False(KeyboardHook.HandleKeyEvent(0x4B, true, false, t + 110, 0),
                "录制结束后普通键按下不再被吞（键盘有响应）");
            Check.False(KeyboardHook.HandleKeyEvent(0x4B, false, true, t + 120, 0),
                "录制结束后普通键抬起正常放行");
            Check.False(AppState.CapsLockIsDown, "普通键走完后 CapsLock 逻辑态仍一致");

            // 另一种常见路径：录制全程按住 CapsLock，开始后不松直接再按 F2 停止，最后才松开 CapsLock。
            uint t2 = t + 1000;
            Check.True(KeyboardHook.HandleKeyEvent((ushort)Win32.VkCapital, true, false, t2, 0),
                "按住 CapsLock 按下归状态机");
            Check.True(KeyboardHook.HandleKeyEvent(0x71, true, false, t2 + 10, 0),
                "按住 CapsLock 按 F2 开始录制");
            Check.True(MacroRecorder.IsRecording, "开始录制（全程按住 CapsLock）");
            Check.True(KeyboardHook.HandleKeyEvent(0x71, false, true, t2 + 20, 0),
                "F2 抬起配对吞掉（按住 CapsLock）");
            Check.False(KeyboardHook.HandleKeyEvent(0x4B, true, false, t2 + 30, 0),
                "录制中普通键照常放行（按住 CapsLock）");
            Check.False(KeyboardHook.HandleKeyEvent(0x4B, false, true, t2 + 40, 0),
                "录制中普通键抬起照常放行（按住 CapsLock）");
            System.Threading.Thread.Sleep(650);
            Check.True(KeyboardHook.HandleKeyEvent(0x71, true, false, t2 + 50, 0),
                "按住 CapsLock 再按 F2 停止录制");
            Check.False(MacroRecorder.IsRecording, "录制已停止（全程按住 CapsLock）");
            Check.True(KeyboardHook.HandleKeyEvent(0x71, false, true, t2 + 60, 0),
                "停止后 F2 抬起仍被配对吞掉");
            Check.True(KeyboardHook.HandleKeyEvent((ushort)Win32.VkCapital, false, true, t2 + 70, 0),
                "最后松开 CapsLock 仍由状态机收尾并吞掉");
            Check.False(AppState.CapsLockIsDown, "全程按住 CapsLock 停止后逻辑态恢复");
            Check.False(KeyboardHook.HandleKeyEvent(0x4B, true, false, t2 + 80, 0),
                "全程按住 CapsLock 场景结束后普通键放行");
            Check.False(KeyboardHook.HandleKeyEvent(0x4B, false, true, t2 + 90, 0),
                "全程按住 CapsLock 场景结束后普通键抬起放行");
        }
        finally
        {
            if (MacroRecorder.IsRecording) MacroRecorder.Stop(force: true);
            KeyboardHook.ClearKeyState();
            AppState.CapsLockModifier = oldModifier;
            AppState.CapsLockIsDown = oldDown;
            AppState.CapsLockPhysicallyDown = oldPhys;
            AppState.CapsLockPressTime = oldPress;
            AppState.OtherKeyPressed = oldOther;
            AppState.CapsLockManuallyEnabled = oldManual;
            MacroSettings.Load(new AppConfig());
        }
    }

    /// <summary>
    /// 升级路径：只有仍等于旧默认（<c>ctrl+f2</c> / <c>ctrl+f3</c>）或为空的值迁到新默认；
    /// 用户改过的保持不动，迁移只跑一次（<see cref="MacroConfig.HotkeyDefaultsVersion"/>）。
    /// </summary>
    private static void LegacyHotkeyMigration()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-selftest",
            "macro-migrate-" + Guid.NewGuid().ToString("N"));
        string anchor = Path.Combine(root, "LTools.json");
        try
        {
            // 旧版配置：两个值还是旧默认，常驻键不存在。
            MacroFileStore.Modify(anchor, file => file.Macros = new MacroConfig
            {
                RecordHotkey = "ctrl+f2",
                PlaybackStopHotkey = "ctrl+f3",
                ResidentStopHotkey = "",
                HotkeyDefaultsVersion = 0,
            });

            Check.True(MacroSettings.NeedsLegacyDefaultMigration(MacroFileStore.Read(anchor).Macros),
                "旧默认配置需要迁移");
            Check.True(MacroSettings.MigrateLegacyDefaults(anchor), "第一次迁移有写盘");

            MacroConfig m = MacroFileStore.Read(anchor).Macros;
            Check.Equal("capslock+f2", m.RecordHotkey, "旧录制默认迁到 CapsLock+F2");
            Check.Equal("capslock+f3", m.PlaybackStopHotkey, "旧停止默认迁到 CapsLock+F3");
            Check.Equal("capslock+f4", m.ResidentStopHotkey, "常驻键补默认");
            Check.Equal(1, m.HotkeyDefaultsVersion, "迁移版本写进去");

            Check.False(MacroSettings.NeedsLegacyDefaultMigration(m), "迁移过的配置不再需要迁");
            Check.False(MacroSettings.MigrateLegacyDefaults(anchor), "第二次不该再写盘");

            // 用户自定义过的值（即使 version 被重置）保持原样。
            MacroFileStore.Modify(anchor, file =>
            {
                file.Macros.RecordHotkey = "alt+f9";
                file.Macros.PlaybackStopHotkey = "ctrl+shift+f8";
                file.Macros.HotkeyDefaultsVersion = 0;
            });
            MacroSettings.MigrateLegacyDefaults(anchor);

            MacroConfig custom = MacroFileStore.Read(anchor).Macros;
            Check.Equal("alt+f9", custom.RecordHotkey, "自定义录制键不动");
            Check.Equal("ctrl+shift+f8", custom.PlaybackStopHotkey, "自定义停止键不动");
            Check.Equal(1, custom.HotkeyDefaultsVersion, "迁移标记照常写下");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* 临时目录清不掉不影响断言 */ }
        }
    }

    private static InputSpec? InputOf(UnitSpec spec, string key)
    {
        foreach (InputSpec input in spec.Inputs)
            if (string.Equals(input.Key, key, System.StringComparison.OrdinalIgnoreCase)) return input;
        return null;
    }

    private static bool HasIssue(ActionValidationResult result, string key, IssueSeverity severity)
    {
        foreach (ActionIssue issue in result.Issues)
            if (string.Equals(issue.Key, key, System.StringComparison.OrdinalIgnoreCase) &&
                issue.Severity == severity)
                return true;
        return false;
    }

    /// <summary>按枚举顺序取一段（含首尾），用来遍历所有事件类型。</summary>
    private static List<MacroEventKind> Range(MacroEventKind from, MacroEventKind to)
    {
        var list = new List<MacroEventKind>();
        for (int i = (int)from; i <= (int)to; i++) list.Add((MacroEventKind)i);
        return list;
    }
}
