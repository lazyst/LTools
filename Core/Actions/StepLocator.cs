namespace LTools.Core.Actions;

/// <summary>一步在动作里的位置：扁平步号 + 层级链。</summary>
/// <remarks>
/// <see cref="Number"/> 是整个动作先序扁平计数（从 1 开始，禁用 / 折叠的步骤照样占号），
/// 就是编辑器步骤列表左侧那个号。<see cref="Chain"/> 只描述「从哪条分支进来、在那一支里排第几个」，
/// 顶层为空（<c>#5</c>），嵌套时是 <c>满足时 › 第 1 个</c> / <c>否则 › 第 2 个</c>。
/// </remarks>
public sealed record StepPosition(int Number, string Chain)
{
    /// <summary>轨迹 / 日志里的写法：<c>#5</c> 或 <c>#5 · 满足时 › 第 1 个</c>。</summary>
    public string Display => Chain.Length == 0 ? $"#{Number}" : $"#{Number} · {Chain}";
}

/// <summary>一步 + 它的位置（静态遍历用；运行时只需要 <see cref="StepPosition"/>）。</summary>
internal sealed record StepLocation(Step Step, string Path, StepPosition Position, int Depth);

/// <summary>
/// 步骤位置的唯一遍历：编辑器行号、静态校验、运行轨迹、失败报告都吃这一份。
/// </summary>
/// <remarks>
/// <para>
/// 顺序固定为：本步 → <c>Then</c> → <c>Elif…</c> → <c>Else</c> → <c>Body</c>，与编辑器列表一致。
/// 以前编辑器、<see cref="ProgramWalker"/>、<see cref="Step.SelfAndDescendants"/> 各有一套顺序，
/// 「否则如果」和「否则」同时出现时扁平号会错位——别再各写一套。
/// </para>
/// <para>
/// 编号只看位置，不看执行：折叠、<c>Disabled</c>、条件真假都不影响 <see cref="StepPosition.Number"/>。
/// 执行了多少步是另一件事（<see cref="ActionRunState.StepCount"/>），别混用。
/// </para>
/// </remarks>
internal static class StepLocator
{
    /// <summary>按编辑器行顺序列出全部步骤（含折叠块 / 禁用步骤）。</summary>
    public static List<StepLocation> Locate(IReadOnlyList<Step> steps, string pathPrefix = "/steps", int depth = 1)
    {
        var output = new List<StepLocation>();
        int number = 0;
        Walk(steps, pathPrefix, depth, "", output, ref number);
        return output;
    }

    /// <summary>路径 → 位置（引擎按运行路径生成标签用）。</summary>
    public static IReadOnlyDictionary<string, StepPosition> Positions(IReadOnlyList<Step> steps)
    {
        var map = new Dictionary<string, StepPosition>(StringComparer.Ordinal);
        foreach (StepLocation location in Locate(steps)) map[location.Path] = location.Position;
        return map;
    }

    /// <summary>步骤对象 → 扁平步号（编辑器重建列表时用）。</summary>
    public static IReadOnlyDictionary<Step, int> Numbers(IReadOnlyList<Step> steps)
    {
        var map = new Dictionary<Step, int>();
        foreach (StepLocation location in Locate(steps)) map[location.Step] = location.Position.Number;
        return map;
    }

    private static void Walk(IReadOnlyList<Step> steps, string pathPrefix, int depth, string chainPrefix,
        List<StepLocation> output, ref int number)
    {
        for (int i = 0; i < steps.Count; i++)
        {
            Step step = steps[i];
            string path = $"{pathPrefix}/{i}";
            string chain = chainPrefix.Length == 0
                ? ""
                : $"{chainPrefix} › 第 {i + 1} 个";

            output.Add(new StepLocation(step, path, new StepPosition(++number, chain), depth));

            Walk(step.Then, path + "/then", depth + 1, Append(chain, "满足时"), output, ref number);

            for (int b = 0; b < step.Elif.Count; b++)
                Walk(step.Elif[b].Steps, path + $"/elif{b + 1}", depth + 1,
                    Append(chain, $"否则如果 {b + 1}"), output, ref number);

            Walk(step.Else, path + "/else", depth + 1, Append(chain, "否则"), output, ref number);

            string bodyLabel = StepRegistry.Default.TryGet(step.Unit, out var unit)
                               && unit.Spec.Body == BodyKind.group
                ? "分组"
                : "循环体";
            Walk(step.Body, path + "/body", depth + 1, Append(chain, bodyLabel), output, ref number);

            for (int b = 0; b < step.Branches.Count; b++)
            {
                ParallelBranch branch = step.Branches[b];
                string name = (branch.Name ?? "").Trim();
                string branchLabel = name.Length == 0 ? $"分支 {b + 1}" : $"分支「{name}」";
                Walk(branch.Steps, path + $"/branches/{b + 1}", depth + 1,
                    Append(chain, branchLabel), output, ref number);
            }
        }
    }

    private static string Append(string chain, string branch) =>
        chain.Length == 0 ? branch : $"{chain} › {branch}";
}

/// <summary>把运行时的位置标签改写成人话（失败提示 / 报告正文用）。</summary>
internal static class StepLabel
{
    /// <summary><c>#5 · 满足时 › 第 1 个</c> → <c>第 5 步（满足时 › 第 1 个）</c>；<c>#5</c> → <c>第 5 步</c>。</summary>
    public static string Prose(string? label)
    {
        if (string.IsNullOrWhiteSpace(label)) return "";
        if (!label.StartsWith("#", StringComparison.Ordinal)) return label;

        int dot = label.IndexOf(" · ", StringComparison.Ordinal);
        string head = dot < 0 ? label : label[..dot];
        string chain = dot < 0 ? "" : label[(dot + 3)..];

        // 子动作 / 脚本单元没有编辑器行，不假造步号：直接说它在哪。
        if (head == "#—") return chain.Length == 0 ? "子动作里的一步" : chain;

        string word = head.Length > 1 && char.IsDigit(head[1]) ? $"第 {head[1..]} 步" : head;
        return chain.Length == 0 ? word : $"{word}（{chain}）";
    }
}
