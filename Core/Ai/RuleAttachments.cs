namespace LTools.Core.Ai;

/// <summary>
/// 规则随结果挂载：把「页 + 小节」的正文按需附在写作面回执上。
/// </summary>
/// <remarks>
/// 单一来源：正文只存在于知识页，这里只放「工具 → 页 + 小节」与切片上限。
/// 挂哪条由回执最容易犯的错决定，不看工具名：
/// <list type="bullet">
/// <item><c>staging_create</c> → <c>rules#shape</c>：第一个决定是形态，规则只在 rules#shape 一处。</item>
/// <item><c>staging_write</c> → <c>skills/author#params</c>：整份写最常错在参数（省略即删、隐藏参数别省）。</item>
/// <item><c>staging_edit</c> → <c>skills/edit#minimal</c>：增量改只说这一件事（行原文匹配、批内全成或全不落盘）。</item>
/// <item><c>staging_check</c> → <c>skills/author#fix</c>：回执带着诊断，规则是「按 fix 改那一处」。</item>
/// <item><c>staging_run</c> → <c>skills/author#run</c>：真跑与传参（键是 <c>Main</c> 参数名）。</item>
/// <item><c>staging_save</c> → <c>rules#boundary</c>：冻结后最容易把「保存」当成「采纳」。</item>
/// <item><c>config_patch</c> → <c>skills/config#patch</c>：补丁路径与零落盘。</item>
/// <item><c>staging_adopt</c> → <c>skills/config#adopt</c>：保存前置、new / replace / 复用与落位。</item>
/// </list>
/// <c>staging_run</c> 的错误回执带 <c>stateUnknown</c> 时改挂 <c>rules#boundary</c> 第 3 句，二选一。
/// 只挂一条：两条加起来最容易顶破干净 check ≤700 / 错误 check ≤1,500 的预算。
/// </remarks>
internal static class RuleAttachments
{
    /// <summary>单条规则正文上限（字符，不含 <c>##</c> 标题行）。</summary>
    internal const int RuleChars = 400;

    /// <summary>常驻指令上限（字符）。</summary>
    internal const int ServerInstructionChars = 300;

    /// <summary>一条挂载：正文所在页、小节锚点、回执里的 id；<see cref="Sentence"/> &gt; 0 时只取第 N 句。</summary>
    internal readonly record struct Mount(string Page, string Section, string Id, int Sentence = 0);

    /// <summary>工具 → 常规挂载。</summary>
    private static readonly Dictionary<string, Mount> Mounted = new(StringComparer.Ordinal)
    {
        ["ltools_staging_create"] = new("rules", "shape", "shape"),
        ["ltools_staging_write"] = new("skills/author", "params", "params"),
        ["ltools_staging_edit"] = new("skills/edit", "minimal", "minimal"),
        ["ltools_staging_check"] = new("skills/author", "fix", "fix"),
        ["ltools_staging_run"] = new("skills/author", "run", "run"),
        ["ltools_staging_save"] = new("rules", "boundary", "boundary"),
        ["ltools_config_patch"] = new("skills/config", "patch", "patch"),
        ["ltools_staging_adopt"] = new("skills/config", "adopt", "adopt"),
    };

    /// <summary>条件分支：同一工具在回执带 <c>stateUnknown</c> 时改挂哪一条（二选一）。</summary>
    private static readonly Dictionary<string, Mount> Branched = new(StringComparer.Ordinal)
    {
        ["ltools_staging_run"] = new("rules", "boundary", "stateUnknown", Sentence: 3),
    };

    /// <summary>全部挂载关系（自测据此核对每个页与小节都真实存在）。</summary>
    internal static IEnumerable<(string Tool, Mount Mount, bool StateUnknown)> Entries =>
        Mounted.Select(pair => (pair.Key, pair.Value, false))
            .Concat(Branched.Select(pair => (pair.Key, pair.Value, true)));

    /// <summary>全部挂载的小节（自测按页 + 小节核对）。</summary>
    internal static IEnumerable<Mount> All => Entries.Select(entry => entry.Mount);

    /// <summary>这个工具现在挂哪条；不挂返回 null。</summary>
    internal static Mount? Of(string tool, bool stateUnknown = false)
    {
        if (stateUnknown && Branched.TryGetValue(tool, out Mount branch)) return branch;
        return Mounted.TryGetValue(tool, out Mount mount) ? mount : null;
    }

    /// <summary>这个工具有没有 <c>stateUnknown</c> 分支。</summary>
    internal static bool HasBranch(string tool) => Branched.ContainsKey(tool);

    /// <summary>
    /// 给回执挂规则。写在各工具 handler 里（不是 MCP 入口），所以内部调用与自测看到的回执同一形状；
    /// <c>create(check=true)</c> 的嵌套 check 也各挂各的。
    /// </summary>
    internal static void Attach(Dictionary<string, object?> payload, string tool, bool stateUnknown = false)
    {
        List<Dictionary<string, object?>> rules = Slice(tool, stateUnknown);
        if (rules.Count > 0) payload["rules"] = rules;
    }

    /// <summary>规则切片：<c>{id, text}</c>。正文取自对应页的同一小节，按行截到上限以内。</summary>
    internal static List<Dictionary<string, object?>> Slice(string tool, bool stateUnknown = false)
    {
        Mount? mount = Of(tool, stateUnknown);
        if (mount == null) return new List<Dictionary<string, object?>>();

        return new List<Dictionary<string, object?>> { new() { ["id"] = mount.Value.Id, ["text"] = Text(mount.Value) } };
    }

    /// <summary>
    /// <c>ServerInstructions</c>：一句入口 + <c>rules#boundary</c> 的切片。不手写第二份正文。
    /// </summary>
    internal static string ServerInstructions()
    {
        const string entry = "先调 `ltools_guide`；`read` 为空不读知识页。";
        string text = entry
                      + Text(new Mount("rules", "shape", "shape", Sentence: 1))
                      + Text(new Mount("rules", "boundary", "boundary"));
        if (text.Length > ServerInstructionChars)
            throw new InvalidOperationException(
                $"ServerInstructions 超过 {ServerInstructionChars} 字符（{text.Length}）：rules#shape 第 1 句或 rules#boundary 写长了");
        return text;
    }

    /// <summary>取一条挂载的正文；小节不存在就是知识源与挂载表不一致。</summary>
    private static string Text(Mount mount)
    {
        KnowledgePack.KnowledgeSection? section = KnowledgePack.SectionsOf(KnowledgePack.Read(mount.Page))
            .FirstOrDefault(item => string.Equals(item.Id, mount.Section, StringComparison.Ordinal));
        if (section == null)
            throw new InvalidOperationException(
                $"{mount.Page} 没有「{mount.Section}」小节：规则挂载表与知识源不一致");

        string body = mount.Sentence > 0 ? SentenceOf(section, mount.Sentence) : Body(section);
        if (body.Length > RuleChars)
            throw new InvalidOperationException(
                $"{mount.Page}#{mount.Section} 的切片超过 {RuleChars} 字符（{body.Length}）");
        return body;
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

    /// <summary>正文按 <c>。</c> 分句，取第 N 句（1 起）。</summary>
    private static string SentenceOf(KnowledgePack.KnowledgeSection section, int index)
    {
        string[] sentences = Body(section).Split('。', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (index < 1 || index > sentences.Length)
            throw new InvalidOperationException(
                $"{section.Id} 只有 {sentences.Length} 句，取不到第 {index} 句：规则挂载表与知识源不一致");
        return sentences[index - 1] + "。";
    }
}
