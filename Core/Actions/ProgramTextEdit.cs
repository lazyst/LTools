namespace LTools.Core.Actions;

/// <summary>
/// 整份动作文本的按行替换：供 <c>staging_edit</c> 用，不碰 DSL 本身。
/// 只在行边界匹配：行尾空白忽略，缩进算内容；默认要求唯一命中。
/// </summary>
public static class ProgramTextEdit
{
    /// <summary>替换结果；失败时 <see cref="Text"/> 是原文、<see cref="LineStart"/> 为 0。</summary>
    public readonly record struct Result(bool Ok, string Text, int LineStart, string Code, string Message);

    /// <summary>
    /// 在 <paramref name="text"/> 里把 <paramref name="oldText"/> 那一块行替换成 <paramref name="newText"/>。
    /// <paramref name="lineStart"/> 是 1 起算的行号；<paramref name="replaceAll"/> 为真时替换全部命中。
    /// </summary>
    public static Result Apply(string text, string? oldText, string? newText, int? lineStart, bool replaceAll)
    {
        string source = Normalize(text);
        List<string> lines = source.Split('\n').ToList();
        List<string> oldLines = Block(oldText);
        if (oldLines.Count == 0)
            return new Result(false, source, 0, "invalid_inputs", "oldText 不能为空：给要替换的整行或连续几行");

        List<string> newLines = Block(newText);
        int from = lineStart is > 0 ? lineStart.Value : 1;
        if (from > lines.Count)
            return new Result(false, source, 0, "edit_not_found",
                $"lineStart={from} 超出文本行数（{lines.Count} 行）");

        var hits = new List<int>();
        for (int at = from - 1; at + oldLines.Count <= lines.Count; at++)
            if (Matches(lines, at, oldLines)) hits.Add(at);

        if (hits.Count == 0)
            return new Result(false, source, 0, "edit_not_found",
                $"从第 {from} 行起没有匹配的行块；先 staging_read 看当前文本再改");

        if (hits.Count > 1 && !replaceAll)
        {
            string where = string.Join(" / ", hits.Take(5).Select(at => (at + 1).ToString()));
            string more = hits.Count > 5 ? $" 等 {hits.Count} 处" : "";
            return new Result(false, source, 0, "ambiguous_edit",
                $"命中 {hits.Count} 处（行 {where}{more}）：给 lineStart 指定，或 replaceAll=true");
        }

        List<int> targets = replaceAll ? NonOverlapping(hits, oldLines.Count) : new List<int> { hits[0] };
        if (replaceAll && targets.Count == 0)
            targets.Add(hits[0]);

        foreach (int at in targets.OrderByDescending(at => at))
        {
            lines.RemoveRange(at, oldLines.Count);
            if (newLines.Count > 0) lines.InsertRange(at, newLines);
        }

        return new Result(true, string.Join("\n", lines), targets.Min() + 1, "", "");
    }

    /// <summary>把文本规范成 <c>\n</c> 换行；与 <c>ProgramText.Write</c> 的输出一致。</summary>
    public static string Normalize(string? text) =>
        (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n');

    /// <summary>按行切开并去掉每行尾空白；末尾空行不算内容。</summary>
    public static List<string> Block(string? text)
    {
        var lines = Normalize(text)
            .Split('\n')
            .Select(line => line.TrimEnd())
            .ToList();
        while (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        return lines;
    }

    private static bool Matches(IReadOnlyList<string> lines, int at, IReadOnlyList<string> pattern)
    {
        for (int k = 0; k < pattern.Count; k++)
            if (!string.Equals(lines[at + k].TrimEnd(), pattern[k], StringComparison.Ordinal))
                return false;
        return true;
    }

    /// <summary>替换全部时只留互不重叠的命中，按出现顺序。</summary>
    private static List<int> NonOverlapping(IEnumerable<int> hits, int length)
    {
        var kept = new List<int>();
        foreach (int at in hits.OrderBy(at => at))
        {
            if (kept.Count > 0 && at < kept[^1] + length) continue;
            kept.Add(at);
        }

        return kept;
    }
}
