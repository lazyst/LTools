namespace LTools.Core.Actions;

/// <summary>
/// 并行分支输出映射的一行写法：<c>父变量 = 分支变量</c>。
/// 对话框回显 / 步骤行头 / 解析共用同一套名字，只认一种分隔符 <c>=</c>，方向不会读反。
/// </summary>
internal static class ParallelBranchOut
{
    /// <summary>一行要写成的样子（提示 / 报错文案用）。</summary>
    public const string Shape = "父变量 = 分支变量";

    /// <summary>把一处映射写成一行：<c>savedToken = token</c>。</summary>
    public static string Line(string? parent, string? source) =>
        $"{(parent ?? "").Trim()} = {(source ?? "").Trim()}";

    /// <summary>
    /// 解析一行映射：只认一个 <c>=</c>，两侧都不能空；旧箭头写法 <c>-&gt;</c> / <c>→</c> 不再接受。
    /// </summary>
    public static bool TryParseLine(string? line, out string parent, out string source)
    {
        parent = "";
        source = "";
        string text = (line ?? "").Trim();
        if (text.Length == 0) return false;
        if (text.Contains("->", StringComparison.Ordinal)
            || text.Contains("→", StringComparison.Ordinal)) return false;

        int eq = text.IndexOf('=');
        if (eq <= 0 || eq == text.Length - 1) return false;
        if (text.IndexOf('=', eq + 1) >= 0) return false;

        parent = text[..eq].Trim();
        source = text[(eq + 1)..].Trim();
        return parent.Length > 0 && source.Length > 0;
    }
}
