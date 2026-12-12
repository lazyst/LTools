namespace LTools.Core.Actions;

/// <summary>
/// 并行分支输出映射的一行写法：<c>分支变量 → 父变量</c>。
/// 对话框回显 / 步骤行头 / 解析共用同一套名字，方向不会读反。
/// </summary>
internal static class ParallelBranchOut
{
    /// <summary>界面与步骤行头用的箭头。</summary>
    public const string Arrow = "→";

    /// <summary>一行要写成的样子（提示 / 报错文案用）。</summary>
    public const string Shape = "分支变量 → 父变量";

    /// <summary>一行里认的分隔符：<c>=</c>（旧写法）、<c>-&gt;</c>、<c>→</c>。</summary>
    private static readonly string[] Separators = { "->", Arrow, "=" };

    /// <summary>把一处映射写成一行：<c>a1 → a</c>。</summary>
    public static string Line(string? key, string? target) =>
        $"{(key ?? "").Trim()} {Arrow} {(target ?? "").Trim()}";

    /// <summary>
    /// 解析一行映射。一行里只许出现一个分隔符，两侧都不能空。
    /// </summary>
    public static bool TryParseLine(string? line, out string key, out string target)
    {
        key = "";
        target = "";
        string text = (line ?? "").Trim();
        if (text.Length == 0) return false;

        int at = -1;
        int length = 0;
        foreach (string separator in Separators)
        {
            int index = text.IndexOf(separator, StringComparison.Ordinal);
            if (index < 0) continue;
            if (at < 0 || index < at || (index == at && separator.Length > length))
            {
                at = index;
                length = separator.Length;
            }
        }
        if (at <= 0) return false;

        string rest = text[(at + length)..];
        foreach (string separator in Separators)
        {
            if (rest.Contains(separator, StringComparison.Ordinal)) return false;
        }

        key = text[..at].Trim();
        target = rest.Trim();
        return key.Length > 0 && target.Length > 0;
    }
}
