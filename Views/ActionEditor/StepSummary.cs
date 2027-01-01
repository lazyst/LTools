using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using LTools.Core.Actions;
using LTools.Features;

namespace LTools.Views;

/// <summary>
/// 步骤的一行摘要（编辑器列表 / 工具箱提示共用）。
/// 只依赖 <see cref="UnitSpec"/> 与步骤数据，新动作单元不需要改这里就能显示出像样的摘要。
/// </summary>
internal static partial class StepSummary
{
    private static readonly HashSet<string> UnaryOps = new(StringComparer.OrdinalIgnoreCase)
    {
        "isEmpty", "isNotEmpty", "isTrue", "isFalse",
    };

    public static string Title(Step step) => Title(step.Unit);

    public static string Title(string unitKey) =>
        StepRegistry.Default.TryGet(unitKey, out var unit) ? unit.Spec.Name : unitKey;

    /// <summary>参数摘要（不含动作单元名）。</summary>
    /// <param name="program">
    /// 当前动作；传了才能把「调用子动作」解析到动作内子动作并显示它的名字（不传只查全局库）。
    /// </param>
    public static string Describe(Step step, ActionProgram? program = null)
    {
        if (!StepRegistry.Default.TryGet(step.Unit, out var unit)) return "";

        if (unit.Spec.Conditioned) return ConditionText(step.When);
        if (unit.Spec.EditorOnly) return FirstArgText(step, unit.Spec);
        if (step.Unit == "sub.run") return SubActionText(step, program);
        if (step.Unit == MacroAction.UnitKey) return MacroText(step);
        if (IsInputKeyStep(step)) return KeyText(step);

        bool asyncGroup = IsLiteralAsyncGroup(step);
        var parts = new List<string>();
        if (asyncGroup) parts.Add("异步");
        foreach (var input in unit.Spec.Inputs)
        {
            if (asyncGroup && input.Key == "async") continue;
            if (!IsVisible(input, step, unit.Spec)) continue;

            // operation 是模块步骤的主语义：即使等于默认值也显示其中文标签（「计算 · 加法」）。
            bool operationInput = string.Equals(input.Key, "operation", StringComparison.OrdinalIgnoreCase)
                                  && input.Editor == InputEditor.enumList
                                  && input.Options is { Count: > 0 };
            StepArg? arg;
            if (!step.In.TryGetValue(input.Key, out arg))
            {
                if (!operationInput || input.Default == null) continue;
                arg = StepArg.FromValue(input.Default);
            }
            if (IsEmpty(arg)) continue;
            if (!operationInput && input.Default != null && arg.Kind == StepArgKind.literal
                && string.Equals(arg.Literal.AsText(), input.Default.AsText(), StringComparison.Ordinal))
                continue;

            string value = input.Editor == InputEditor.enumList
                ? OptionText(input, arg)
                : ArgText(arg);
            parts.Add(input.Editor == InputEditor.enumList ? value : $"{input.Label} {value}");

            // 状态类信息（跳过 / 重试 / 延迟 / 备注）不占摘要：它们是行尾的 chip（StepRowChips），
            // 摘要只回答「这一步在做什么」，所以这里能放 3 个参数而不是 2 个。
            if (parts.Count >= 3) break;
        }

        return string.Join(" · ", parts);
    }

    /// <summary>步骤组是否显式开启了异步运行（字面量 true）；开关是变量时按普通参数显示。</summary>
    internal static bool IsLiteralAsyncGroup(Step step) =>
        string.Equals(step.Unit, "flow.group", StringComparison.OrdinalIgnoreCase)
        && ProgramWalker.LiteralBool(step, "async") == true;

    /// <summary>编辑器专用步骤（注释）的摘要：正文压成一行直接显示，不套「内容 …」。</summary>
    private static string FirstArgText(Step step, UnitSpec spec)
    {
        foreach (var input in spec.Inputs)
        {
            if (!step.In.TryGetValue(input.Key, out var arg) || IsEmpty(arg)) continue;
            string text = ArgText(arg).Replace('\r', ' ').Replace('\n', ' ').Trim();
            return text;
        }
        return "";
    }

    /// <summary>输出变量 chip（没有输出变量时为空）。</summary>
    public static string OutputText(Step step)
    {
        if (step.Out.Count == 0) return "";
        return step.Out.Count == 1
            ? step.Out.Values.First()
            : string.Join("，", step.Out.Values);
    }

    public static string ArgText(StepArg? arg)
    {
        if (arg == null) return "";

        return arg.Kind switch
        {
            StepArgKind.variable => "${" + arg.VariablePath + "}",
            _ => Quote(arg.Literal.AsText()),
        };
    }

    /// <summary>把字面量文本压成一行短句（换行变 ⏎，过长截断）。</summary>
    public static string Quote(string? text)
    {
        string s = (text ?? "").Replace("\r", "").Replace("\n", "⏎").Trim();
        if (s.Length > 42) s = s[..41] + "…";
        return s;
    }

    /// <summary>
    /// 枚举参数的摘要文本：字面量翻成中文名，变量原样显示
    /// （运行期才知道值，翻不了也不该翻）。
    /// </summary>
    private static string OptionText(InputSpec input, StepArg arg) =>
        arg.Kind == StepArgKind.literal
            ? OptionLabels.For(input, arg.Literal.AsText())
            : ArgText(arg);

    internal static bool IsInputKeyStep(Step step) =>
        string.Equals(step.Unit, "keyboard", StringComparison.OrdinalIgnoreCase) &&
        LiteralOperation(step) is "tap" or "keydown" or "keyup";

    private static string LiteralOperation(Step step) =>
        step.In.TryGetValue("operation", out StepArg? arg) && arg.Kind == StepArgKind.literal
            ? arg.Literal.AsText().Trim().ToLowerInvariant()
            : "";

    /// <summary>
    /// 「短按」类操作的摘要：<c>短按 Ctrl+S</c> / <c>按下 Shift</c> / <c>抬起 Shift</c>。
    /// 三个参数（按键 / 操作 / 修饰键）拼成一句话，比「按键 S · 操作 短按」好读。
    /// </summary>
    private static string KeyText(Step step)
    {
        if (!step.In.TryGetValue("key", out var keyArg)) return "";
        if (keyArg.Kind != StepArgKind.literal) return ArgText(keyArg);

        string key = keyArg.Literal.AsText().Trim();
        if (key.Length == 0) return "（未选择按键）";

        string operation = LiteralOperation(step);
        string verb = operation switch
        {
            "keydown" => "按下",
            "keyup" => "抬起",
            _ => "短按",
        };

        var parts = new List<string>();
        if (step.In.TryGetValue("mods", out var modsArg) && modsArg.Kind == StepArgKind.literal)
        {
            foreach (string mod in modsArg.Literal.AsText()
                         .Split('+', StringSplitOptions.RemoveEmptyEntries))
            {
                string label = KeyCatalog.LabelOf(mod.Trim());
                if (label.Length > 0) parts.Add(label);
            }
        }
        parts.Add(KeyCatalog.LabelOf(key));

        return $"{verb} {string.Join("+", parts)}";
    }

    /// <summary>
    /// 「键鼠回放」步骤的摘要：时长 + 事件数 + 非默认的回放参数（比裸数据有用）。
    /// 还没有数据就说清楚。
    /// </summary>
    private static string MacroText(Step step)
    {
        if (!step.In.TryGetValue("data", out var arg)) return "（还没有录制数据）";
        if (arg.Kind != StepArgKind.literal) return ArgText(arg);

        MacroData? data = MacroData.Parse(arg.Literal.AsText());
        if (data == null || data.IsEmpty) return "（还没有录制数据）";

        var parts = new List<string> { data.Summary };

        MacroPlayback playback = MacroPlaybackOf(step);
        if (Math.Abs(playback.Speed - 1) > 0.001) parts.Add($"{playback.Speed:0.##}×");
        if (playback.Loops < 0) parts.Add("无限循环");
        else if (playback.Loops > 1) parts.Add($"{playback.Loops} 次");
        if (playback.CountdownMs > 0) parts.Add($"倒计时 {playback.CountdownMs / 1000.0:0.#} 秒");
        if (playback.GapMs > 0) parts.Add($"间隔 {playback.GapMs / 1000.0:0.#} 秒");
        if (playback.Content != MacroPlaybackContent.All)
            parts.Add(MacroPlaybackContents.Label(playback.Content));

        return string.Join(" · ", parts);
    }

    /// <summary>那一步的回放参数（读不到按默认）。</summary>
    private static MacroPlayback MacroPlaybackOf(Step step)
    {
        double Number(string key, double fallback) =>
            step.In.TryGetValue(key, out var arg) && arg.Kind == StepArgKind.literal
            && arg.Literal.Kind == ValueKind.number
                ? arg.Literal.AsNumber()
                : fallback;

        return new MacroPlayback(
            Number("speed", 1),
            (int)Number("loops", 1),
            (int)Number("countdownMs", 0),
            MacroPlaybackContents.Parse(step.In.TryGetValue("content", out var content) &&
                                        content.Kind == StepArgKind.literal
                ? content.Literal.AsText()
                : ""),
            (int)Number("gapMs", 0)).Normalized();
    }

    /// <summary>
    /// 「调用子动作」步骤的摘要：子动作名字 + 前两个输入（比裸 id 有用）。
    /// 子动作被删了就直说，而不是显示一个看不懂的 id。
    /// </summary>
    private static string SubActionText(Step step, ActionProgram? program = null)
    {
        if (!step.In.TryGetValue("subAction", out var arg)) return "";
        if (arg.Kind != StepArgKind.literal) return ArgText(arg);

        string id = arg.Literal.AsText().Trim();
        if (id.Length == 0) return "（未选择子动作）";

        SubActionDef? def = SubActionLookup.Find(id, program).Def;
        if (def == null) return $"⚠ 找不到：{id}";

        string name = string.IsNullOrWhiteSpace(def.Name) ? id : def.Name;
        var parts = new List<string>();
        foreach (var variable in def.Variables)
        {
            if (variable.Direction != VariableDirection.input) continue;
            string key = (variable.Key ?? "").Trim();
            if (key.Length == 0 || !step.In.TryGetValue(key, out var value)) continue;
            if (IsEmpty(value)) continue;

            parts.Add($"{key} {ArgText(value)}");
            if (parts.Count >= 2) break;
        }

        return parts.Count == 0 ? name : $"{name}（{string.Join("，", parts)}）";
    }

    private static bool IsEmpty(StepArg arg) =>
        arg.Kind == StepArgKind.literal
        && arg.Literal.Kind == ValueKind.text
        && arg.Literal.AsText().Length == 0;

    /// <summary>
    /// 一组条件的一行摘要：多行之间按组合方式用「且 / 或」连起来。
    /// 空组（没填 / 刚加的一行）返回空串，别摘出「 等于」这种半截话。
    /// </summary>
    public static string ConditionText(ConditionSet set)
    {
        var parts = new List<string>();
        foreach (ConditionRow row in set.Rows)
        {
            string one = ConditionText(row);
            if (one.Length > 0) parts.Add(one);
        }

        if (parts.Count == 0) return "";
        string join = set.Match == ConditionMatch.any ? " 或 " : " 且 ";
        return string.Join(join, parts);
    }

    /// <summary>一行比较的摘要（与「如果」第一支同一套写法）。</summary>
    public static string ConditionText(ConditionRow row)
    {
        string left = ArgText(row.Left);
        string op = (row.Op ?? "").Trim();
        if (op.Length == 0) op = "equals";
        string right = ArgText(row.Right);
        string label = OptionLabels.Of(op);

        string text = UnaryOps.Contains(op) || right.Length == 0
            ? $"{left} {label}"
            : $"{left} {label} {right}";

        if (left.Length == 0 && right.Length == 0) return "";
        return row.Negate ? "非（" + text + "）" : text;
    }

    // —— VisibleWhen ——

    /// <summary>
    /// 按 <see cref="InputSpec.VisibleWhen"/> 判断参数行是否显示（规则见 <see cref="VisibleWhen"/>）。
    /// </summary>
    public static bool IsVisible(InputSpec input, Step step, UnitSpec spec) =>
        VisibleWhen.IsVisible(input, step.In, spec);

    /// <summary>
    /// 解析 <see cref="InputSpec.VisibleWhen"/> 的第一条 <c>key == 'value'</c>。
    /// 参数对话框用它把「配套枚举」切到让这一行出现的值（框选完自动切到「固定区域」）。
    /// </summary>
    public static bool TryGetVisibleRule(InputSpec input, out string key, out string value) =>
        VisibleWhen.TryGetRule(input, out key, out value);

    /// <summary>
    /// 找到「哪个枚举选项会显示这个参数」：参数走 <see cref="InputSpec.OptionParams"/> 时没有
    /// <see cref="InputSpec.VisibleWhen"/>，框选后要靠它把配套枚举切到该选项（如 <c>rect</c>）。
    /// </summary>
    public static bool TryGetOptionFor(InputSpec input, UnitSpec spec, out string key, out string value) =>
        VisibleWhen.TryGetOptionFor(input, spec, out key, out value);
}
