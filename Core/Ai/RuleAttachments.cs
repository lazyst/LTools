namespace LTools.Core.Ai;

/// <summary>
/// 规则随结果挂载：把 <c>rules.md</c> 的一个 <c>##</c> 小节按需附在写作面回执上。
/// </summary>
/// <remarks>
/// 单一来源：正文只存在于 <c>Core/Ai/Knowledge/rules.md</c>，这里只放「工具 → 小节 id」与切片上限。
/// 挂哪条由回执最容易犯的错决定，不看工具名：
/// <list type="bullet">
/// <item><c>staging_write</c> → <c>params</c>：整份重写最常出错的是参数写法（省略即删、隐藏参数别省、别发明键）。</item>
/// <item><c>staging_edit</c> → <c>edit</c>：增量改只说这一件事（行原文匹配、批内全成或全不落盘）。</item>
/// <item><c>staging_check</c> → <c>stop</c>：校验回执带着诊断，规则是「修到能跑即交付，不真跑、不整篇重写」。</item>
/// <item><c>staging_run</c> → <c>run</c>：真跑的规则（跑通即停、不再补 check、不可逆步骤放最后）。</item>
/// <item><c>staging_save</c> → <c>boundary</c>：冻结后最容易把「保存」当成「采纳」，这里只讲边界。</item>
/// </list>
/// <c>staging_create</c> 不挂：它是默认路径上最大的回执（可带嵌套 check），同一条 boundary 在 save 挂更省。
/// 只挂一条：两条加起来最容易顶破干净 check ≤700 / 错误 check ≤1,500 的预算。
/// 挂载后 guide / index 里不再复述这些段落，正文只读 rules.md。
/// </remarks>
internal static class RuleAttachments
{
    /// <summary>单条规则正文上限（字符，不含 <c>##</c> 标题行）。</summary>
    internal const int RuleChars = 400;

    /// <summary>工具 → 挂哪条规则的 id（<c>rules.md</c> 的小节锚点）。</summary>
    private static readonly Dictionary<string, string> Mounted = new(StringComparer.Ordinal)
    {
        ["ltools_staging_write"] = "params",
        ["ltools_staging_edit"] = "edit",
        ["ltools_staging_check"] = "stop",
        ["ltools_staging_run"] = "run",
        ["ltools_staging_save"] = "boundary",
    };

    /// <summary>这个工具挂哪条规则；不挂返回 null。</summary>
    internal static string? IdOf(string tool) => Mounted.TryGetValue(tool, out string? id) ? id : null;

    /// <summary>全部挂载关系（自测据此核对每个 id 都真实存在）。</summary>
    internal static IReadOnlyDictionary<string, string> All => Mounted;

    /// <summary>
    /// 给回执挂规则。写在各工具 handler 里（不是 MCP 入口），所以内部调用与自测看到的回执同一形状；
    /// <c>create(check=true)</c> 的嵌套 check 也各挂各的。
    /// </summary>
    internal static void Attach(Dictionary<string, object?> payload, string tool)
    {
        List<Dictionary<string, object?>> rules = Slice(tool);
        if (rules.Count > 0) payload["rules"] = rules;
    }

    /// <summary>
    /// 规则切片：<c>{id, text}</c>。正文取自 <c>rules.md</c> 的同名小节，去掉标题行，
    /// 超过 <see cref="RuleChars"/> 时按行截断（保留完整的行，不切半句）。
    /// </summary>
    internal static List<Dictionary<string, object?>> Slice(string tool)
    {
        string? id = IdOf(tool);
        if (id == null) return new List<Dictionary<string, object?>>();

        KnowledgePack.KnowledgeSection? section = KnowledgePack.SectionsOf(KnowledgePack.Read("rules"))
            .FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.Ordinal));
        if (section == null)
            throw new InvalidOperationException($"rules.md 没有「{id}」小节：规则挂载表与知识源不一致");

        return new List<Dictionary<string, object?>> { new() { ["id"] = id, ["text"] = Body(section) } };
    }

    /// <summary>小节正文去掉 <c>## 标题</c> 那一行，按行截到上限以内。</summary>
    private static string Body(KnowledgePack.KnowledgeSection section)
    {
        string[] lines = section.Content.Replace("\r\n", "\n").Split('\n');
        var body = new System.Text.StringBuilder();
        foreach (string line in lines.Skip(1))
        {
            string candidate = body.Length == 0 ? line : body + "\n" + line;
            if (candidate.TrimEnd().Length > RuleChars) break;
            body.Clear().Append(candidate);
        }

        return body.ToString().TrimEnd();
    }
}
