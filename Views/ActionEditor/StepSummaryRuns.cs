using System;
using System.Collections.Generic;
using System.Linq;
using LTools.Core.Actions;
using LTools.Features;

namespace LTools.Views;

/// <summary>
/// 步骤行的「带语气的摘要」：把一行内容拆成名称 / 参数名 / 字符串 / 数字 / 变量等片段。
/// </summary>
/// <remarks>
/// <para>
/// 纯文本摘要（<see cref="Describe"/>）继续服务搜索、差异与悬停说明；这里是编辑器列表专用的
/// 富文本版本。两套文案共用同一批判定函数（可见参数、默认值、枚举中文名），
/// 新动作单元不需要改这里就能得到正确的分段。
/// </para>
/// <para>
/// 文本字面量在这里**加引号**（<c>包含 "Excel"</c>），数字 / 变量 / 文件路径保持原样；
/// 只改显示，不改步骤数据，也不改搜索 / 差异里的纯文本。
/// </para>
/// </remarks>
internal static partial class StepSummary
{
    private static StepSegment Gap(StepTone tone = StepTone.Muted) => new(" · ", tone);

    /// <summary>真实步骤的内容分段（不含行号 / 输出 / chip）。</summary>
    public static List<StepSegment> Segments(Step step, ActionProgram? program = null)
    {
        var parts = new List<StepSegment>();
        if (!StepRegistry.Default.TryGet(step.Unit, out var unit))
        {
            parts.Add(new(step.Unit, StepTone.Name));
            return parts;
        }

        UnitSpec spec = unit.Spec;

        // 注释：只显示正文，不带「注释」这个名字（行首另有 //）。
        if (spec.EditorOnly)
        {
            string text = FirstArgText(step, spec);
            parts.Add(text.Length == 0
                ? new("（空注释）", StepTone.Muted)
                : new(text, StepTone.Comment));
            return parts;
        }

        bool flow = string.Equals(spec.Category, "流程", StringComparison.Ordinal);
        parts.Add(new(spec.Name, flow ? StepTone.Keyword : StepTone.Name));

        bool asyncGroup = IsLiteralAsyncGroup(step);
        if (asyncGroup)
        {
            parts.Add(new(" ", StepTone.Label));
            parts.Add(new("异步", StepTone.Label));
        }

        if (spec.Conditioned)
        {
            List<StepSegment> condition = ConditionSegments(step.When);
            if (condition.Count == 0)
            {
                parts.Add(new(" ", StepTone.Label));
                parts.Add(new("（未设置条件）", StepTone.Muted));
            }
            else
            {
                parts.Add(new(" ", StepTone.Label));
                parts.AddRange(condition);
            }
            return parts;
        }

        // 子动作 / 宏 / 按键有自己的一句话摘要，富文本里保持整句（仍比纯动作单元名有用）。
        if (step.Unit == "sub.run" || step.Unit == MacroAction.UnitKey || StepSummary.IsInputKeyStep(step))
        {
            string text = Describe(step, program);
            if (text.Length > 0)
            {
                parts.Add(new(" ", StepTone.Label));
                parts.Add(new(text, StepTone.Label));
            }
            return parts;
        }

        int shown = 0;
        foreach (var input in spec.Inputs)
        {
            if (asyncGroup && input.Key == "async") continue;
            if (!IsVisible(input, step, spec)) continue;
            if (!step.In.TryGetValue(input.Key, out var arg)) continue;
            if (IsEmpty(arg)) continue;
            if (input.Default != null && arg.Kind == StepArgKind.literal
                && string.Equals(arg.Literal.AsText(), input.Default.AsText(), StringComparison.Ordinal))
                continue;

            if (shown > 0) parts.Add(Gap());
            else parts.Add(new(" ", StepTone.Label));
            shown++;

            if (input.Editor == InputEditor.enumList)
            {
                AppendArg(parts, arg, input);
            }
            else if (step.Unit == "flow.set" && input.Key == "name"
                     && arg.Kind == StepArgKind.literal)
            {
                // 「设置变量」的目标变量名是标识符，不是字符串：半粗、不加引号。
                parts.Add(new(input.Label, StepTone.Label));
                parts.Add(new(" ", StepTone.Label));
                parts.Add(new(arg.Literal.AsText(), StepTone.Identifier));
            }
            else
            {
                parts.Add(new(input.Label, StepTone.Label));
                parts.Add(new(" ", StepTone.Label));
                AppendArg(parts, arg, input);
            }

            if (shown >= 3) break;
        }

        return parts;
    }

    /// <summary>条件组的分段：多行按组合方式用「且 / 或」连起来；空组返回空列表。</summary>
    public static List<StepSegment> ConditionSegments(ConditionSet set)
    {
        var parts = new List<StepSegment>();
        string join = set.Match == ConditionMatch.any ? " 或 " : " 且 ";

        foreach (ConditionRow row in set.Rows)
        {
            int before = parts.Count;
            AppendConditionRow(parts, row);
            if (parts.Count == before) continue;
            if (before > 0) parts.Insert(before, new(join, StepTone.Label));
        }

        return parts;
    }

    /// <summary>标记行收尾：<c>否则</c> 用正文半粗，<c>结束如果</c> 用次要色。</summary>
    public static List<StepSegment> ClosingSegments(string label, bool strong = false) =>
        new() { new(label, strong ? StepTone.MarkerStrong : StepTone.Marker) };

    /// <summary>「否则如果 条件」标记行：关键字 + 这一支自己的条件。</summary>
    public static List<StepSegment> ElseSegments(string keyword, ConditionSet? when)
    {
        var parts = new List<StepSegment> { new(keyword, StepTone.MarkerStrong) };

        if (when == null) return parts;

        List<StepSegment> condition = ConditionSegments(when);
        if (condition.Count == 0)
        {
            parts.Add(new("（未设置条件）", StepTone.Muted));
        }
        else
        {
            parts.Add(new(" ", StepTone.Label));
            parts.AddRange(condition);
        }

        return parts;
    }

    /// <summary>并行分支标记：<c>分支「抓取」· 输出 savedToken = token、savedCount = count</c>（连接符由行模板画）。</summary>
    public static List<StepSegment> BranchSegments(string? name, int number,
        IEnumerable<string> outputs)
    {
        var parts = new List<StepSegment>
        {
            new("分支", StepTone.MarkerStrong),
            new(string.IsNullOrWhiteSpace(name) ? $" {number}（未命名）" : $"「{name.Trim()}」",
                StepTone.Name),
        };

        var outNames = outputs.Where(v => !string.IsNullOrWhiteSpace(v)).ToList();
        if (outNames.Count > 0)
        {
            parts.Add(new(" · 输出 ", StepTone.Muted));
            parts.Add(new(string.Join("、", outNames), StepTone.Variable));
        }

        return parts;
    }

    /// <summary>空分支 / 没有分支的占位：提示文字，不装成可执行步骤。</summary>
    public static List<StepSegment> PlaceholderSegments(string text) => new() { new(text, StepTone.Muted) };

    // ============ 参数 → 片段 ============

    private static void AppendConditionRow(List<StepSegment> parts, ConditionRow row)
    {
        string op = (row.Op ?? "").Trim();
        if (op.Length == 0) op = "equals";

        int start = parts.Count;
        AppendArg(parts, row.Left, input: null);

        bool emptyLeft = parts.Count == start;
        bool emptyRight = row.Right == null || IsEmpty(row.Right);
        if (emptyLeft && emptyRight) return;

        string label = OptionLabels.Of(op);
        if (label.Length > 0)
        {
            if (!emptyLeft) parts.Add(new(" ", StepTone.Label));
            parts.Add(new(label, StepTone.Label));
        }

        if (!UnaryOps.Contains(op) && !emptyRight)
        {
            parts.Add(new(" ", StepTone.Label));
            AppendArg(parts, row.Right, input: null);
        }

        if (row.Negate)
        {
            parts.Insert(start, new("非（", StepTone.Label));
            parts.Add(new("）", StepTone.Label));
        }
    }

    /// <summary>一个值 → 带语气的片段（文本加引号、变量/数字半粗、文件路径去引号）。</summary>
    private static void AppendArg(List<StepSegment> parts, StepArg? arg, InputSpec? input)
    {
        if (arg == null) return;

        if (arg.Kind == StepArgKind.variable)
        {
            parts.Add(new("${" + arg.VariablePath + "}", StepTone.Variable));
            return;
        }

        string text = arg.Literal.AsText();
        if (text.Length == 0) return;

        if (input?.Editor == InputEditor.enumList)
        {
            parts.Add(new(OptionLabels.For(input, text), StepTone.Option));
            return;
        }

        // 屏幕区域 "x,y,w,h" 是一组数字，用数字语气（不加引号）。
        if (input?.Editor == InputEditor.region)
        {
            parts.Add(new(Quote(text), StepTone.Number));
            return;
        }

        switch (arg.Literal.Kind)
        {
            case ValueKind.number:
                parts.Add(new(Quote(text), StepTone.Number));
                return;
            case ValueKind.@bool:
                parts.Add(new(arg.Literal.BoolValue ? "是" : "否", StepTone.Option));
                return;
            case ValueKind.list:
            case ValueKind.@object:
                parts.Add(new(Quote(text), StepTone.Text));
                return;
        }

        if (input?.Editor is InputEditor.file or InputEditor.folder or InputEditor.image)
        {
            parts.Add(new(Quote(text), StepTone.File));
            return;
        }

        parts.Add(new("\"" + Quote(text) + "\"", StepTone.Text));
    }
}
