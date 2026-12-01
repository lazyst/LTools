using System.Collections.Generic;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Features.Units.Input;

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
