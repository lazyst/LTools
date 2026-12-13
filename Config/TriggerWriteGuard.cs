using System;
using System.Collections.Generic;
using System.Linq;

namespace LTools.Config;

/// <summary>
/// 设置页把整份 <see cref="TriggersFile"/> 写回磁盘前的守卫：页面读到的来源快照
/// （<c>origin</c>）与磁盘对不上时**拒写**，别让一份空 / 过期的列表把用户的规则抹掉。
/// </summary>
/// <remarks>
/// <para>
/// 为什么不只写「空列表不许覆盖非空」：那条规则连「用户亲手删掉最后一条」也会挡掉。
/// 判定改成**写入前比对来源**——磁盘上的每条规则都必须出现在页面读到的快照里；
/// 只要有一条页面没见过，这份整份写回就会把它删掉（页面拿到的是空 / 过期列表），必须拒。
/// 用户确实逐条删空时，被删的那些本来就在来源快照里，所以照样写得下去。
/// </para>
/// <para>
/// 只防「丢别人的规则」：整份写回把别处刚删掉的规则又写回来（复活）不在这里管，
/// 那属于「页面整份覆盖」的并发问题，等设置页改成按条改（见 <c>docs/triggers.md</c>）。
/// </para>
/// </remarks>
internal static class TriggerWriteGuard
{
    /// <summary>返回拒绝原因；<c>null</c> = 允许整份写回。</summary>
    /// <param name="origin">页面读到的那份快照（保存前最后一次载入 / 上一次写下去的结果）。</param>
    /// <param name="disk">刚要写的那份磁盘内容。</param>
    public static string? Check(TriggersFile origin, TriggersFile disk)
    {
        var known = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rule in origin.Rules ?? new List<TriggerRule>())
            if (!string.IsNullOrWhiteSpace(rule.Id)) known.Add(rule.Id);

        var unknown = (disk.Rules ?? new List<TriggerRule>())
            .Where(r => string.IsNullOrWhiteSpace(r.Id) || !known.Contains(r.Id))
            .ToList();
        if (unknown.Count == 0) return null;

        string names = string.Join("、", unknown
            .Take(3)
            .Select(r => string.IsNullOrWhiteSpace(r.Note) ? "（未命名）" : r.Note.Trim()));
        return $"磁盘上有 {unknown.Count} 条规则不在本页读到的列表里（{names}"
            + (unknown.Count > 3 ? " 等" : "")
            + "），整份写回会把它们删掉，本次保存已取消。";
    }
}
