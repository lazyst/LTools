using System;
using System.Collections.Generic;
using System.Linq;
using LTools.Core.Actions;
using LTools.Features;

namespace LTools.Views;

internal enum DiffKind
{
    added,
    removed,
    changed,
}

/// <summary>差异的一行：<c>Depth</c> 决定缩进，<c>Kind</c> 决定符号与颜色。</summary>
internal sealed record DiffLine(DiffKind Kind, int Depth, string Text);

/// <summary>
/// 两份 <see cref="ActionProgram"/> 的「给人看」差异：变量 + 步骤（参数 / 输出 / 失败策略 / 子步骤）。
/// </summary>
/// <remarks>
/// <para>
/// 两个用途同一套实现：草稿采纳前（草稿 ↔ 来源动作）与历史版本恢复前（历史 ↔ 当前）。
/// 文本复用 <see cref="StepSummary"/>，所以「单击」「拖动」这类枚举翻的还是同一份中文名。
/// </para>
/// <para>
/// 步骤的<b>对齐规则是「动作单元相同即视为同一步」</b>（LCS）：只改参数不会被报成「删一步再加一步」，
/// 中间插入一步也不会让后面全部「变红」。两个同动作单元的步骤前后调换，可能被报成参数变化——
/// 这是可接受的代价，别为此引入更复杂的匹配。
/// </para>
/// </remarks>
internal static class ProgramDiff
{
    public static List<DiffLine> Compare(ActionProgram? before, ActionProgram? after)
    {
        var lines = new List<DiffLine>();
        CompareStepDefaults(before?.StepDefaults, after?.StepDefaults, lines);
        CompareVariables(before?.Variables, after?.Variables, lines);
        CompareSteps(before?.Steps ?? new List<Step>(), after?.Steps ?? new List<Step>(), 0, lines);
        return lines;
    }

    private static void CompareStepDefaults(ActionStepDefaults? before, ActionStepDefaults? after,
        List<DiffLine> lines)
    {
        if (before == null || after == null) return;

        if (before.OnFail != after.OnFail)
        {
            lines.Add(new DiffLine(DiffKind.changed, 0,
                $"步骤默认选项：失败策略 {FailName(before.OnFail)} → {FailName(after.OnFail)}"));
        }

        if (before.DelayMs != after.DelayMs)
        {
            lines.Add(new DiffLine(DiffKind.changed, 0,
                $"步骤默认选项：执行后等待 {before.DelayMs} → {after.DelayMs} 毫秒"));
        }

        if (before.Retry != after.Retry)
        {
            lines.Add(new DiffLine(DiffKind.changed, 0,
                $"步骤默认选项：失败时重试 {before.Retry} → {after.Retry} 次"));
        }

        if (before.RetryDelayMs != after.RetryDelayMs)
        {
            lines.Add(new DiffLine(DiffKind.changed, 0,
                $"步骤默认选项：重试间隔 {before.RetryDelayMs} → {after.RetryDelayMs} 毫秒"));
        }
    }

    /// <summary>按「行」统计（不是按步骤）：新增 / 删除 / 修改各多少处。</summary>
    public static (int Added, int Removed, int Changed) Count(IEnumerable<DiffLine> lines)
    {
        int added = 0, removed = 0, changed = 0;
        foreach (DiffLine line in lines)
        {
            switch (line.Kind)
            {
                case DiffKind.added: added++; break;
                case DiffKind.removed: removed++; break;
                default: changed++; break;
            }
        }

        return (added, removed, changed);
    }

    // ============ 变量 ============

    private static void CompareVariables(List<VariableDef>? before, List<VariableDef>? after,
        List<DiffLine> lines)
    {
        var old = before ?? new List<VariableDef>();
        var now = after ?? new List<VariableDef>();

        foreach (VariableDef variable in old)
        {
            if (now.Any(v => SameKey(v.Key, variable.Key))) continue;
            lines.Add(new DiffLine(DiffKind.removed, 0, $"变量「{variable.Key}」"));
        }

        foreach (VariableDef variable in now)
        {
            VariableDef? previous = old.FirstOrDefault(v => SameKey(v.Key, variable.Key));
            if (previous == null)
            {
                lines.Add(new DiffLine(DiffKind.added, 0, $"变量「{variable.Key}」（{ValueKindText.Of(variable.Type)}）"));
                continue;
            }

            if (previous.Type != variable.Type)
                lines.Add(new DiffLine(DiffKind.changed, 0,
                    $"变量「{variable.Key}」：类型 {ValueKindText.Of(previous.Type)} → {ValueKindText.Of(variable.Type)}"));

            string was = previous.Default?.AsText() ?? "";
            string isNow = variable.Default?.AsText() ?? "";
            if (!string.Equals(was, isNow, StringComparison.Ordinal))
                lines.Add(new DiffLine(DiffKind.changed, 0,
                    $"变量「{variable.Key}」：默认值「{StepSummary.Quote(was)}」→「{StepSummary.Quote(isNow)}」"));

            if (previous.Direction != variable.Direction)
                lines.Add(new DiffLine(DiffKind.changed, 0,
                    $"变量「{variable.Key}」：方向 {DirectionName(previous.Direction)} → {DirectionName(variable.Direction)}"));
        }
    }

    // ============ 步骤 ============

    private static void CompareSteps(List<Step> before, List<Step> after, int depth, List<DiffLine> lines)
    {
        List<(int Before, int After)> pairs = Align(before, after);

        int x = 0, y = 0;
        foreach (var (bx, ay) in pairs)
        {
            for (; x < bx; x++) AddStepLine(before[x], depth, DiffKind.removed, lines);
            for (; y < ay; y++) AddStepLine(after[y], depth, DiffKind.added, lines);

            CompareStep(before[bx], after[ay], depth, lines);
            x = bx + 1;
            y = ay + 1;
        }

        for (; x < before.Count; x++) AddStepLine(before[x], depth, DiffKind.removed, lines);
        for (; y < after.Count; y++) AddStepLine(after[y], depth, DiffKind.added, lines);
    }

    /// <summary>同一步（动作单元相同）的字段级差异 + 子步骤递归。</summary>
    private static void CompareStep(Step before, Step after, int depth, List<DiffLine> lines)
    {
        string title = StepSummary.Title(after);
        var spec = StepRegistry.Default.TryGet(after.Unit, out var unit) ? unit.Spec : null;

        foreach (string key in ArgKeys(before, after))
        {
            string was = before.In.TryGetValue(key, out StepArg? a) ? StepSummary.ArgText(a) : "（未填）";
            string isNow = after.In.TryGetValue(key, out StepArg? b) ? StepSummary.ArgText(b) : "（未填）";
            if (string.Equals(was, isNow, StringComparison.Ordinal)) continue;

            string label = spec?.Inputs.FirstOrDefault(i => SameKey(i.Key, key))?.Label ?? key;
            lines.Add(new DiffLine(DiffKind.changed, depth, $"{title}：{label} {was} → {isNow}"));
        }

        foreach (string key in before.Out.Keys.Union(after.Out.Keys, StringComparer.OrdinalIgnoreCase))
        {
            bool hasOld = before.Out.TryGetValue(key, out string? was);
            bool hasNew = after.Out.TryGetValue(key, out string? isNow);
            if (hasOld == hasNew && string.Equals(was, isNow, StringComparison.Ordinal)) continue;

            lines.Add(new DiffLine(DiffKind.changed, depth,
                $"{title}：输出 {key} → {(hasNew ? isNow : "（不写）")}" +
                (hasOld ? $"（原为 {was}）" : "")));
        }

        if (before.OnFail != after.OnFail)
        {
            lines.Add(new DiffLine(DiffKind.changed, depth,
                $"{title}：失败策略 {FailName(before.OnFail)} → {FailName(after.OnFail)}"));
        }

        if (before.DelayMs != after.DelayMs)
        {
            lines.Add(new DiffLine(DiffKind.changed, depth,
                $"{title}：延迟 {Number(before.DelayMs, " 毫秒")} → {Number(after.DelayMs, " 毫秒")}"));
        }

        if (before.Retry != after.Retry)
        {
            lines.Add(new DiffLine(DiffKind.changed, depth,
                $"{title}：失败重试 {Number(before.Retry, " 次")} → {Number(after.Retry, " 次")}"));
        }

        if (before.RetryDelayMs != after.RetryDelayMs)
        {
            lines.Add(new DiffLine(DiffKind.changed, depth,
                $"{title}：重试间隔 {Number(before.RetryDelayMs, " 毫秒")} → " +
                Number(after.RetryDelayMs, " 毫秒")));
        }

        if (before.Disabled != after.Disabled)
            lines.Add(new DiffLine(DiffKind.changed, depth,
                $"{title}：{(after.Disabled ? "改成跳过" : "恢复执行")}"));

        if (!string.Equals(before.Note ?? "", after.Note ?? "", StringComparison.Ordinal))
            lines.Add(new DiffLine(DiffKind.changed, depth,
                $"{title}：备注「{StepSummary.Quote(before.Note)}」→「{StepSummary.Quote(after.Note)}」"));

        // 条件组（如果 / 条件循环）：整组写成一行摘要来比，多行与组合方式都在里面
        if (spec?.Conditioned == true)
        {
            string was = StepSummary.ConditionText(before.When);
            string now = StepSummary.ConditionText(after.When);
            if (!string.Equals(was, now, StringComparison.Ordinal))
            {
                lines.Add(new DiffLine(DiffKind.changed, depth,
                    $"{title}：条件 {Show(was)} → {Show(now)}"));
            }
        }

        CompareSteps(before.Then, after.Then, depth + 1, lines);
        int elifs = Math.Max(before.Elif.Count, after.Elif.Count);
        for (int i = 0; i < elifs; i++)
        {
            List<Step> left = i < before.Elif.Count ? before.Elif[i].Steps : new List<Step>();
            List<Step> right = i < after.Elif.Count ? after.Elif[i].Steps : new List<Step>();

            if (i >= before.Elif.Count)
                lines.Add(new DiffLine(DiffKind.added, depth + 1, $"否则如果 {i + 1}：新增这一支"));
            else if (i >= after.Elif.Count)
                lines.Add(new DiffLine(DiffKind.removed, depth + 1, $"否则如果 {i + 1}：删掉这一支"));
            else if (!string.Equals(
                         StepSummary.ConditionText(before.Elif[i].When),
                         StepSummary.ConditionText(after.Elif[i].When), StringComparison.Ordinal))
            {
                lines.Add(new DiffLine(DiffKind.changed, depth + 1,
                    $"否则如果 {i + 1}：{StepSummary.ConditionText(before.Elif[i].When)} → " +
                    StepSummary.ConditionText(after.Elif[i].When)));
            }

            CompareSteps(left, right, depth + 2, lines);
        }
        CompareSteps(before.Else, after.Else, depth + 1, lines);
        CompareSteps(before.Body, after.Body, depth + 1, lines);

        // 分支按名称（再按输出）对齐：中间插入 / 删除一支时，后面每支都不该被当成「改名」错位比较。
        var beforeBranches = before.Branches.ToList();
        var usedBefore = new bool[beforeBranches.Count];
        var branchPairs = new List<(ParallelBranch? Left, ParallelBranch? Right)>();

        foreach (ParallelBranch right in after.Branches)
        {
            int match = -1;
            for (int i = 0; i < beforeBranches.Count; i++)
            {
                if (usedBefore[i]) continue;
                if (!string.Equals(BranchName(beforeBranches[i]), BranchName(right), StringComparison.Ordinal)) continue;
                match = i;
                break;
            }
            if (match < 0)
            {
                for (int i = 0; i < beforeBranches.Count; i++)
                {
                    if (usedBefore[i]) continue;
                    if (!string.Equals(BranchOut(beforeBranches[i]), BranchOut(right), StringComparison.Ordinal)) continue;
                    match = i;
                    break;
                }
            }

            if (match >= 0)
            {
                usedBefore[match] = true;
                branchPairs.Add((beforeBranches[match], right));
            }
            else
            {
                branchPairs.Add((null, right));
            }
        }
        for (int i = 0; i < beforeBranches.Count; i++)
            if (!usedBefore[i]) branchPairs.Add((beforeBranches[i], null));

        foreach (var (left, right) in branchPairs)
        {
            if (left == null)
                lines.Add(new DiffLine(DiffKind.added, depth + 1,
                    $"并行分支「{BranchName(right!)}」：新增这一支"));
            else if (right == null)
                lines.Add(new DiffLine(DiffKind.removed, depth + 1,
                    $"并行分支「{BranchName(left)}」：删掉这一支"));
            else if (!string.Equals(BranchName(left), BranchName(right), StringComparison.Ordinal))
                lines.Add(new DiffLine(DiffKind.changed, depth + 1,
                    $"并行分支「{BranchName(left)}」→「{BranchName(right)}」"));
            else if (!string.Equals(BranchOut(left), BranchOut(right), StringComparison.Ordinal))
                lines.Add(new DiffLine(DiffKind.changed, depth + 1,
                    $"并行分支「{BranchName(left)}」：输出 {Show(BranchOut(left))} → {Show(BranchOut(right))}"));

            CompareSteps(left?.Steps ?? new List<Step>(), right?.Steps ?? new List<Step>(),
                depth + 2, lines);
        }
    }

    private static string BranchName(ParallelBranch branch)
    {
        string name = (branch.Name ?? "").Trim();
        return name.Length == 0 ? "未命名" : name;
    }

    private static string BranchOut(ParallelBranch branch) =>
        string.Join(", ", branch.Out.OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => ParallelBranchOut.Line(p.Key, p.Value)));

    private static void AddStepLine(Step step, int depth, DiffKind kind, List<DiffLine> lines)
    {
        int children = step.SelfAndDescendants().Count() - 1;
        string summary = StepSummary.Describe(step);
        string text = StepSummary.Title(step)
                      + (summary.Length > 0 ? $"（{summary}）" : "")
                      + (children > 0 ? $" · 含 {children} 步" : "");
        lines.Add(new DiffLine(kind, depth, text));
    }

    /// <summary>按「动作单元相同」做 LCS 对齐，返回配成对的 (旧下标, 新下标)。</summary>
    private static List<(int Before, int After)> Align(List<Step> before, List<Step> after)
    {
        int n = before.Count, m = after.Count;
        var pairs = new List<(int, int)>();
        if (n == 0 || m == 0) return pairs;

        var dp = new int[n + 1, m + 1];
        for (int i = n - 1; i >= 0; i--)
            for (int j = m - 1; j >= 0; j--)
                dp[i, j] = SameUnit(before[i], after[j])
                    ? dp[i + 1, j + 1] + 1
                    : Math.Max(dp[i + 1, j], dp[i, j + 1]);

        int x = 0, y = 0;
        while (x < n && y < m)
        {
            if (SameUnit(before[x], after[y]))
            {
                pairs.Add((x, y));
                x++;
                y++;
            }
            else if (dp[x + 1, y] >= dp[x, y + 1])
            {
                x++;
            }
            else
            {
                y++;
            }
        }

        return pairs;
    }

    private static IEnumerable<string> ArgKeys(Step before, Step after)
    {
        foreach (string key in before.In.Keys)
            yield return key;

        foreach (string key in after.In.Keys)
            if (!before.In.ContainsKey(key)) yield return key;
    }

    private static bool SameUnit(Step a, Step b) =>
        string.Equals(a.Unit, b.Unit, StringComparison.OrdinalIgnoreCase);

    private static bool SameKey(string? a, string? b) =>
        string.Equals(a ?? "", b ?? "", StringComparison.OrdinalIgnoreCase);

    /// <summary>空条件在差异里写成「还没有条件」，别留一段空白。</summary>
    private static string Show(string text) => text.Length == 0 ? "（还没有条件）" : text;

    private static string DirectionName(VariableDirection direction) => direction switch
    {
        VariableDirection.input => "输入",
        VariableDirection.output => "输出",
        _ => "本地",
    };

    private static string FailName(FailMode? mode) => mode switch
    {
        null => "跟随动作",
        FailMode.@continue => "继续",
        _ => "停止",
    };

    private static string Number(int? value, string unit) =>
        value is int number ? number.ToString(System.Globalization.CultureInfo.InvariantCulture) + unit
            : "跟随动作";
}
