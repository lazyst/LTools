using System;
using System.Collections.Generic;
using System.Linq;
using LTools.Core;

namespace LTools.Features;

/// <summary>
/// 批量管理页共用的选择集：按 Id 记住勾选，列表重建 / 筛选后按当前可见行收敛。
/// </summary>
internal sealed class BatchSelection
{
    private readonly HashSet<string> _picked = new(StringComparer.Ordinal);

    public int Count => _picked.Count;

    public bool Contains(string id) => _picked.Contains(id);

    public void Clear() => _picked.Clear();

    public void Set(string id, bool on)
    {
        if (on) _picked.Add(id);
        else _picked.Remove(id);
    }

    public void Toggle(string id)
    {
        if (!_picked.Remove(id)) _picked.Add(id);
    }

    /// <summary>只保留仍在当前列表里的勾选（筛选 / 刷新后调）。</summary>
    public void Prune(IEnumerable<string> visibleIds)
    {
        var live = new HashSet<string>(visibleIds, StringComparer.Ordinal);
        _picked.RemoveWhere(id => !live.Contains(id));
    }

    public bool AllSelected(IReadOnlyCollection<string> visibleIds) =>
        visibleIds.Count > 0 && visibleIds.All(_picked.Contains);

    /// <summary>全选当前可见列表 / 取消全选；返回操作后是否全选。</summary>
    public bool ToggleAll(IReadOnlyCollection<string> visibleIds)
    {
        if (AllSelected(visibleIds))
        {
            _picked.Clear();
            return false;
        }

        _picked.Clear();
        foreach (string id in visibleIds) _picked.Add(id);
        return true;
    }
}

/// <summary>批量删除里单条失败：显示名 + 失败原因。</summary>
internal sealed record BatchDeleteFailure(string Name, string Reason);

/// <summary>
/// 批量删除的结果汇总：成功数 + 失败清单；文案统一由 <see cref="Format"/> 生成。
/// </summary>
internal sealed class BatchDeleteOutcome
{
    public int Succeeded { get; private set; }

    public List<BatchDeleteFailure> Failures { get; } = new();

    public bool HasFailures => Failures.Count > 0;

    public void RecordSuccess() => Succeeded++;

    public void RecordSuccess(int count) => Succeeded += Math.Max(0, count);

    public void RecordFailure(string name, string reason) =>
        Failures.Add(new BatchDeleteFailure(string.IsNullOrWhiteSpace(name) ? "未命名项" : name,
            string.IsNullOrWhiteSpace(reason) ? "未知原因" : reason));

    /// <summary>成功只说删了多少；有失败时明确写「成功 N 项，失败 M 项」并带原因。</summary>
    public string Format(string unit)
    {
        if (Failures.Count == 0) return $"已删除 {Succeeded} {unit}";

        var lines = new List<string> { $"成功 {Succeeded} 项，失败 {Failures.Count} 项" };
        foreach (BatchDeleteFailure failure in Failures.Take(3))
            lines.Add($"· {failure.Name}：{failure.Reason}");
        if (Failures.Count > 3) lines.Add($"…还有 {Failures.Count - 3} 项");
        return string.Join("\n", lines);
    }

    public ToastKind Kind => Failures.Count == 0
        ? ToastKind.success
        : Succeeded == 0 ? ToastKind.error : ToastKind.warning;

    public int DurationMs => Failures.Count == 0 ? 3000 : ToastService.LongMs;
}

/// <summary>暂存区批量删除的执行计划：按依赖顺序可删的 Id + 被守卫拦下的 Id 与原因。</summary>
internal sealed class BatchDeletePlan
{
    public List<string> Ordered { get; } = new();

    public List<(string Id, string Reason)> Blocked { get; } = new();
}

/// <summary>批量删除的结果提示（三页同一套标题 / 语气 / 去重键）。</summary>
internal static class BatchDeleteFeedback
{
    public static void Show(BatchDeleteOutcome outcome, string unit, string title = "批量删除") =>
        ToastService.Show(outcome.Format(unit), title, outcome.DurationMs, outcome.Kind,
            key: "batch-delete:" + title);
}
