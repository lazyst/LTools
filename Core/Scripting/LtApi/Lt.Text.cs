namespace LTools.Features.Script;

/// <summary>文本模块（<c>text</c>）处理与 Markdown 表格片段。</summary>
public sealed class LtText
{
    private readonly LtInvoke _lt;

    internal LtText(LtInvoke lt) => _lt = lt;

    /// <summary>
    /// 转义成 Markdown 表格单元格：去首尾空白、<c>|</c> 转义、换行转 <c>&lt;br&gt;</c>。
    /// </summary>
    [LtUnit(null, Summary = "转义成 Markdown 表格单元格（去空白 / 转义 | / 换行转 <br>）", Returns = "string")]
    public string MarkdownCell(string text) =>
        (text ?? "").Trim()
            .Replace("|", "\\|", StringComparison.Ordinal)
            .Replace("\r\n", "<br>", StringComparison.Ordinal)
            .Replace("\n", "<br>", StringComparison.Ordinal)
            .Replace("\r", "<br>", StringComparison.Ordinal);

    /// <summary>拼一行 Markdown 表格：<c>| a | b |</c>（单元格原样拼，不重复转义）。</summary>
    [LtUnit(null, Summary = "拼一行 Markdown 表格：| a | b |", Returns = "string")]
    public string MarkdownRow(params string[] cells) =>
        "| " + string.Join(" | ", cells ?? Array.Empty<string>()) + " |";

    /// <summary>去首尾空白。</summary>
    [LtUnit("text", Operation = "trim", Summary = "去首尾空白", Returns = "string")]
    public string Trim(string text) =>
        _lt.Text(_lt.Run("text", ("operation", "trim"), ("text", text)), "text");

    /// <summary>取拼音首字母（汉字按拼音，ASCII 字母与数字原样保留）。</summary>
    [LtUnit("text", Operation = "initials", Summary = "取汉字拼音首字母；ASCII 字母与数字原样保留", Returns = "string")]
    public string Initials(string text) =>
        _lt.Text(_lt.Run("text", ("operation", "initials"), ("text", text)), "initials");

    /// <summary>正则提取全部命中（或指定分组）。</summary>
    [LtUnit("text", Operation = "regex", Summary = "正则提取全部命中（或指定分组）", Returns = "IReadOnlyList<string>")]
    public IReadOnlyList<string> Regex(string text, string pattern, int group = 0, bool ignoreCase = false) =>
        _lt.Items(_lt.Run("text",
            ("operation", "regex"), ("text", text), ("pattern", pattern),
            ("group", group), ("ignoreCase", ignoreCase)), "list");

    /// <summary>替换文本（区分大小写，与文本模块 replace 操作一致）。</summary>
    [LtUnit("text", Operation = "replace", Summary = "替换文本", Returns = "string")]
    public string Replace(string text, string find, string replace) =>
        _lt.Text(_lt.Run("text",
            ("operation", "replace"), ("text", text), ("find", find), ("replace", replace)), "text");

    /// <summary>按分隔符拆成列表。</summary>
    [LtUnit("text", Operation = "split", Summary = "按分隔符拆成列表", Returns = "IReadOnlyList<string>")]
    public IReadOnlyList<string> Split(string text, string? separator = null) =>
        _lt.Items(_lt.Run("text",
            ("operation", "split"), ("text", text), ("separator", separator)), "list");

    /// <summary>把列表拼成一段文本。</summary>
    [LtUnit("text", Operation = "join", Summary = "把列表拼成一段文本", Returns = "string")]
    public string Join(IEnumerable<string> items, string? separator = null) =>
        _lt.Text(_lt.Run("text",
            ("operation", "join"), ("list", items), ("separator", separator)), "text");

    /// <summary>算文本摘要（md5 / sha1 / sha256 / sha512）。</summary>
    [LtUnit("text", Operation = "hash", Summary = "算文本摘要（md5 / sha1 / sha256 / sha512）", Returns = "string")]
    public string Hash(string text, string algorithm = "sha256") =>
        _lt.Text(_lt.Run("text", ("operation", "hash"), ("text", text), ("algorithm", algorithm)), "hash");

    /// <summary>
    /// 编解码：<c>base64 / unbase64 / url / unurl / html / unhtml</c>；返回结果文本。
    /// </summary>
    /// <remarks>
    /// 填 <paramref name="file"/> 时 Base64 读整个文件编码，解码则把字节写进这个文件并返回空串；
    /// 不需要落盘时留空，只处理 <paramref name="text"/>。
    /// </remarks>
    [LtUnit("text", Summary = "按 operation 做 Base64 / URL / HTML 编解码，返回结果文本；解码写入 file 时为空串", Returns = "string")]
    public string Encode(string operation, string? text = null, string? file = null, string? charset = null) =>
        _lt.Text(_lt.Run("text",
            ("operation", operation), ("text", text), ("file", file), ("charset", charset)), "text");
}
