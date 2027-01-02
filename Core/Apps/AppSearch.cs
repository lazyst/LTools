using System;
using System.Collections.Generic;
using System.Linq;

namespace LTools.Core.Apps;

/// <summary>
/// 应用列表的搜索与排序。
/// </summary>
/// <remarks>
/// <para>
/// 命中的几种写法（分数从高到低）：名称全等 → 名称前缀 → 首字母前缀（<c>wx</c> / <c>jsq</c> / <c>vsc</c>）
/// → 名称包含 → 首字母包含 → exe 名 → 路径 → 子序列（<c>vscode</c> 对 <c>Visual Studio Code</c>）。
/// </para>
/// <para>
/// 同分按「最近用过」加权：选择器把用过的目标排前面，一次输入就能回车，不用每次按名字找。
/// </para>
/// </remarks>
internal static class AppSearch
{
    /// <summary>按搜索词过滤 + 排序；空词 = 最近使用在前，其余按名字。</summary>
    public static IReadOnlyList<AppEntry> Filter(
        IReadOnlyList<AppEntry> all, string? query, IReadOnlyList<string>? recent)
    {
        string q = AppInitials.Normalize(query);
        if (q.Length == 0) return RecentFirst(all, recent);

        var scored = new List<(AppEntry Entry, int Score)>(all.Count);
        foreach (AppEntry entry in all)
        {
            int score = Score(entry, q);
            if (score == 0) continue;
            scored.Add((entry, score + RecentBoost(entry.LaunchTarget, recent)));
        }

        scored.Sort((a, b) => a.Score != b.Score
            ? b.Score.CompareTo(a.Score)
            : string.Compare(a.Entry.Name, b.Entry.Name, StringComparison.CurrentCultureIgnoreCase));

        return scored.Select(x => x.Entry).ToList();
    }

    /// <summary>这一条对搜索词打多少分；0 = 不命中。</summary>
    internal static int Score(AppEntry entry, string query)
    {
        if (query.Length == 0) return 1;

        string name = entry.Compact;
        string initials = entry.Initials;
        string exe = entry.ExeName;

        if (name.Length == 0 && initials.Length == 0) return 0;

        if (string.Equals(name, query, StringComparison.Ordinal)) return 1000;
        if (name.StartsWith(query, StringComparison.Ordinal)) return 900 - Math.Min(40, name.Length - query.Length);
        if (initials.StartsWith(query, StringComparison.Ordinal)) return 860;
        if (name.Contains(query, StringComparison.Ordinal)) return 800;
        if (initials.Contains(query, StringComparison.Ordinal)) return 740;
        if (exe.Length > 0 && exe.StartsWith(query, StringComparison.Ordinal)) return 700;
        if (exe.Length > 0 && exe.Contains(query, StringComparison.Ordinal)) return 650;
        if (entry.Target.Contains(query, StringComparison.OrdinalIgnoreCase)) return 500;

        // 子序列：vscode → Visual Studio Code，免得用户非要按顺序打全名。
        if (IsSubsequence(query, name) || (exe.Length > 0 && IsSubsequence(query, exe))) return 300;
        return 0;
    }

    /// <summary>最近用过的目标加权；越靠前加得越多（最多 60）。</summary>
    private static int RecentBoost(string target, IReadOnlyList<string>? recent)
    {
        if (recent == null) return 0;
        for (int i = 0; i < recent.Count; i++)
        {
            if (string.Equals(recent[i], target, StringComparison.OrdinalIgnoreCase))
                return Math.Max(20, 60 - i * 5);
        }

        return 0;
    }

    /// <summary>空搜索词时的顺序：最近使用的按记录顺序在前，其余保持名称顺序。</summary>
    private static IReadOnlyList<AppEntry> RecentFirst(IReadOnlyList<AppEntry> all, IReadOnlyList<string>? recent)
    {
        if (recent == null || recent.Count == 0) return all;

        var byTarget = new Dictionary<string, AppEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (AppEntry entry in all) byTarget[entry.LaunchTarget] = entry;

        var result = new List<AppEntry>(all.Count);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string target in recent)
        {
            if (byTarget.TryGetValue(target, out AppEntry? entry) && used.Add(entry.LaunchTarget))
                result.Add(entry);
        }

        foreach (AppEntry entry in all)
            if (!used.Contains(entry.LaunchTarget)) result.Add(entry);

        return result;
    }

    /// <summary>query 的字符是否按顺序出现在 text 里（不要求连续）。</summary>
    internal static bool IsSubsequence(string query, string text)
    {
        if (query.Length == 0) return true;
        if (text.Length < query.Length) return false;

        int i = 0;
        foreach (char c in text)
        {
            if (c != query[i]) continue;
            if (++i == query.Length) return true;
        }

        return false;
    }
}
