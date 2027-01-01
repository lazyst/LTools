using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Native;
using static LTools.Features.Units.Input.InputArgs;

namespace LTools.Features.Units.Input;

/// <summary>键盘模块（单段模块名 <c>keyboard</c>）：短按 / 按键状态 / 按下 / 抬起 / 等待按键。</summary>
public sealed class KeyboardModuleUnit : IStepUnit
{
    private static readonly string[] ModifierOptions = { "ctrl", "shift", "alt", "win" };

    private static readonly IReadOnlyDictionary<string, string> ModifierLabels =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ctrl"] = "Ctrl",
            ["shift"] = "Shift",
            ["alt"] = "Alt",
            ["win"] = "Win",
        };

    private static readonly ActionErrorKind[] BasicFailures =
    {
        ActionErrorKind.unknown, ActionErrorKind.precondition,
    };

    private static readonly ActionErrorKind[] TimeoutFailures =
    {
        ActionErrorKind.unknown, ActionErrorKind.precondition, ActionErrorKind.timeout,
    };

    private static string Ex(string op, params (string Key, string Json)[] args)
    {
        var sb = new StringBuilder();
        sb.Append("{\"name\":\"").Append(op)
            .Append("\",\"steps\":[{\"unit\":\"keyboard\",\"in\":{\"operation\":\"").Append(op).Append('"');
        foreach ((string key, string json) in args)
            sb.Append(",\"").Append(key).Append("\":").Append(json);
        sb.Append("}}]}");
        return sb.ToString();
    }

    private static OperationSpec Op(string key, string label, string[] inputs, string[] outputs, UnitKind kind,
        string description, ActionErrorKind[]? failures = null, bool probe = false, bool human = false,
        string[]? keywords = null, string? example = null) => new(
        key, label, inputs, outputs, kind, RequiresHuman: human,
        failures ?? BasicFailures, probe, keywords ?? new[] { label }, description, example);

    public UnitSpec Spec { get; } = new()
    {
        Key = "keyboard",
        Name = "键盘",
        Category = "键鼠与输入",
        Icon = "keyboard",
        Description = "键盘短按、按下 / 抬起、按键状态与等待按键",
        Kind = UnitKind.action,
        DefaultOperation = "tap",
        Operations = new[]
        {
            Op("tap", "短按", new[] { "key", "mods", "holdMs", "repeat", "gapMs", "focusDelayMs", "target" },
                Array.Empty<string>(), UnitKind.action, "短按一个键或组合键，可带修饰键",
                example: Ex("tap", ("key", "\"enter\""))),
            Op("keyState", "按键状态", new[] { "key" }, new[] { "down" },
                UnitKind.pure, "读某个键当前是不是按着的；只读状态，不发送、不吞键",
                probe: true, keywords: new[] { "按键状态", "是否按下", "key state" },
                example: Ex("keyState", ("key", "\"a\""))),
            Op("keyDown", "按下键", new[] { "key", "mods", "focusDelayMs", "target" },
                Array.Empty<string>(), UnitKind.action, "按下键盘按键并保持（可带修饰键）",
                example: Ex("keyDown", ("key", "\"ctrl\""))),
            Op("keyUp", "抬起键", new[] { "key", "mods", "focusDelayMs", "target" },
                Array.Empty<string>(), UnitKind.action, "抬起键盘按键（可带修饰键）",
                example: Ex("keyUp", ("key", "\"ctrl\""))),
            Op("waitKey", "等待按键", new[] { "keys", "swallow", "timeoutMs" }, new[] { "key", "found" },
                UnitKind.action, "等用户按一个键或组合键；留空 = 任意键，超时返回 found = false（不是失败）",
                failures: TimeoutFailures, human: true,
                keywords: new[] { "等待按键", "wait key", "等快捷键" },
                example: Ex("waitKey", ("keys", "\"esc\""), ("timeoutMs", "5000"))),
        },
        Inputs = new[]
        {
            new InputSpec("target", "目标窗口", ValueKind.text, InputEditor.text,
                Pickers: PickerKind.variable | PickerKind.window | PickerKind.clear,
                Description: "可选：窗口标题（包含匹配）。填了就先把它切到前台再输入；留空 = 当前前台",
                SpecialValues: SpecialValueList.Of(("当前前台窗口", "", null))),

            new InputSpec("key", "按键", ValueKind.text, InputEditor.key, Required: true,
                Description: "点开下拉，按分类选一个键：字母 / 数字 / 符号 / 功能键 / 编辑与导航 / 小键盘 / 修饰键 / 系统键"),
            new InputSpec("keys", "按键", ValueKind.text, InputEditor.text,
                Pickers: PickerKind.variable | PickerKind.keys | PickerKind.clear,
                Description: "等待按键：留空 = 任意键；写法同「短按」：f2 / ctrl+s / esc / enter",
                SpecialValues: SpecialValueList.Of(("任意键", "", null))),
            new InputSpec("mods", "修饰键", ValueKind.text, InputEditor.flags,
                Options: ModifierOptions, Labels: ModifierLabels,
                Description: "可多选；短按时整组包住主键，按下 / 抬起时与主键一起按下 / 抬起"),
            new InputSpec("holdMs", "按住时长毫秒", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(0), Advanced: true,
                Description: "短按时按下与抬起之间的间隔；0 = 单批发送（最快最稳）",
                SpecialValues: SpecialValueList.Of(("单批发送", "0", "最快最稳"))),
            new InputSpec("repeat", "重复次数", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(1), Advanced: true,
                Description: "只对短按有效；连按方向键这类场景用（更复杂的需求用「重复」步骤）"),
            new InputSpec("gapMs", "重复间隔毫秒", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(30), Advanced: true,
                Description: "重复短按之间的间隔；太短有些程序会漏键"),
            new InputSpec("focusDelayMs", "焦点延时毫秒", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(50), Advanced: true,
                Description: "发送前等多久，给目标窗口切到前台的时间"),
            new InputSpec("swallow", "吞掉这个键", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(true), Advanced: true,
                Description: "等待按键：勾上时目标程序收不到这个键；不勾则照常传给它"),
            new InputSpec("timeoutMs", "超时 / 等待毫秒", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(0),
                Description: "等待按键 0 = 一直等；其余毫秒按上限算，超时返回 found = false（不是失败）"),
        },
        Outputs = new[]
        {
            new OutputSpec("key", "按下的键", ValueKind.text, "key",
                Description: "等待按键：canonical 写法（ctrl+s）；超时为空"),
            new OutputSpec("found", "成立", ValueKind.@bool,
                Description: "等待按键是否等到"),
            new OutputSpec("down", "按着", ValueKind.@bool,
                Description: "按键状态：读的这一刻这个键是不是按着的"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string op = args.Text("operation").Trim();
        switch (op)
        {
            case "tap":
            case "keyDown":
            case "keyUp":
                ExecuteKey(ctx, args, op);
                return;
            case "keyState":
                ExecuteKeyState(ctx, args);
                return;
            case "waitKey":
                ExecuteWaitKey(ctx, args);
                return;
            default:
                throw new ActionException($"未知键盘操作：{op}");
        }
    }

    private static void ExecuteKey(StepContext ctx, StepArgs args, string op)
    {
        // 一次键盘操作整体占住注入闸（按住不放 / 重复几次都算一次），并发时不会和别的运行交错。
        using var gate = LTools.Core.InputGate.Enter(LTools.Core.InputKind.Keyboard);

        string keyName = TextArg(args, "key").Trim();
        if (keyName.Length == 0) throw new ActionException("模拟按键：没有选择按键");
        if (!KeyStroke.TryResolveKey(keyName, out ushort vk))
            throw new ActionException($"模拟按键：未知按键「{keyName}」");

        var mods = ResolveModifiers(TextArg(args, "mods"));

        // 可选「目标窗口」：先切到前台再按键（留空 = 当前前台）。
        RunTarget.Activate(TextArg(args, "target"), null, "模拟按键");

        int delay = (int)Math.Clamp(Num(args, "focusDelayMs", 50), 0, 10_000);
        if (delay > 0 && !ctx.Wait(delay))
            throw new ActionAbortedException("已停止", userCancelled: true);

        if (op == "keyDown")
        {
            foreach (ushort mod in mods) { InputHelper.Down(mod); InputHoldState.KeyDown(mod); }
            InputHelper.Down(vk);
            InputHoldState.KeyDown(vk);
            return;
        }

        if (op == "keyUp")
        {
            InputHelper.Up(vk);
            InputHoldState.KeyUp(vk);
            for (int i = mods.Count - 1; i >= 0; i--)
            {
                InputHelper.Up(mods[i]);
                InputHoldState.KeyUp(mods[i]);
            }
            return;
        }

        int repeat = Math.Clamp((int)Num(args, "repeat", 1), 1, 100);
        int hold = Math.Clamp((int)Num(args, "holdMs", 0), 0, 10_000);
        int gap = Math.Clamp((int)Num(args, "gapMs", 30), 0, 10_000);

        for (int n = 0; n < repeat; n++)
        {
            if (hold <= 0)
            {
                // 单批 SendInput：修饰键与主键一起按下、逆序抬起，最稳。
                InputHelper.Combo(mods.Append(vk).ToArray());
            }
            else
            {
                foreach (ushort mod in mods) InputHelper.Down(mod);
                InputHelper.Down(vk);
                if (!ctx.Wait(hold))
                    throw new ActionAbortedException("已停止", userCancelled: true);
                InputHelper.Up(vk);
                for (int i = mods.Count - 1; i >= 0; i--) InputHelper.Up(mods[i]);
            }

            if (n + 1 < repeat && gap > 0 && !ctx.Wait(gap))
                throw new ActionAbortedException("已停止", userCancelled: true);
        }
    }

    /// <summary>修饰键多选值（<c>ctrl+shift</c>）→ VK 列表，顺序固定为 ctrl / shift / alt / win。</summary>
    private static List<ushort> ResolveModifiers(string text)
    {
        var wanted = new HashSet<string>(
            (text ?? "").Split('+', StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim())
                .Where(s => s.Length > 0),
            StringComparer.OrdinalIgnoreCase);

        var mods = new List<ushort>();
        foreach (string name in ModifierOptions)
        {
            if (!wanted.Contains(name)) continue;
            if (!KeyStroke.TryResolveKey(name, out ushort modVk))
                throw new ActionException($"模拟按键：未知修饰键「{name}」");
            mods.Add(modVk);
        }

        if (mods.Count != wanted.Count)
        {
            string unknown = string.Join(" / ", wanted.Where(w =>
                !ModifierOptions.Contains(w, StringComparer.OrdinalIgnoreCase)));
            throw new ActionException($"模拟按键：未知修饰键「{unknown}」（可用：ctrl / shift / alt / win）");
        }

        return mods;
    }

    private static void ExecuteWaitKey(StepContext ctx, StepArgs args)
    {
        string keys = TextArg(args, "keys").Trim();
        bool swallow = BoolArg(args, "swallow", true);
        int timeoutMs = (int)Math.Clamp(Num(args, "timeoutMs", 0), 0, 3_600_000);

        var waiter = KeyWaiter.Arm(keys, swallow);
        try
        {
            DateTime? deadline = timeoutMs > 0 ? DateTime.UtcNow.AddMilliseconds(timeoutMs) : null;
            while (!waiter.Done)
            {
                if (deadline.HasValue && DateTime.UtcNow >= deadline.Value) break;
                if (!ctx.Wait(50)) throw new ActionAbortedException("已停止", userCancelled: true);
            }
        }
        finally
        {
            KeyWaiter.Disarm(waiter);
        }

        ctx.SetOutput("key", Value.FromText(waiter.Chord));
        ctx.SetOutput("found", Value.FromBool(waiter.Done));
    }

    private static void ExecuteKeyState(StepContext ctx, StepArgs args)
    {
        string keyName = TextArg(args, "key").Trim();
        if (keyName.Length == 0) throw ActionErrors.Precondition("没有选择要查的按键");
        if (!KeyStroke.TryResolveKey(keyName, out ushort vk))
            throw ActionErrors.Precondition($"未知按键「{keyName}」");

        bool down = (Win32.GetAsyncKeyState(vk) & 0x8000) != 0;
        ctx.SetOutput("down", Value.FromBool(down));
    }
}
