namespace LTools.Core.Actions;

/// <summary>动作内子动作的引用解析结果（ui.xaml 的 <c>sub:</c> / <c>tickAction</c> 用）。</summary>
/// <param name="Def">命中的定义；歧义或没命中时为 null。</param>
/// <param name="Ambiguous">动作内有多个子动作同名，不能猜。</param>
/// <param name="ByName">是按名字命中的（true）还是 id（false）。</param>
/// <param name="Candidates">歧义时同名子动作的 id 清单。</param>
internal readonly record struct LocalSubActionMatch(
    SubActionDef? Def, bool Ambiguous, bool ByName, IReadOnlyList<string> Candidates)
{
    public static readonly LocalSubActionMatch None =
        new(null, false, false, Array.Empty<string>());
}

/// <summary>
/// 界面事件里的子动作引用：**动作内 id 与名字都认，id 优先**。
/// </summary>
/// <remarks>
/// <para>
/// <c>ui.xaml</c> 的 <c>lt:Att.Action="sub:打印"</c> 与 <c>tickAction="打印"</c> 是写给用户看的，
/// 名字比 slug 直观；但 id 仍必须可用（老动作、脚本生成的引用都按 id 写）。
/// </para>
/// <para>
/// 名字只在**动作内子动作**里查：公共子动作库按 ULID，重名不受控，不能靠名字猜。
/// 同一个动作里两个子动作同名 = 歧义，报错让人改，不按先后顺序挑一个。
/// </para>
/// </remarks>
internal static class SubActionRefResolver
{
    /// <summary>去掉可选的 <c>sub:</c> 前缀与首尾空白。</summary>
    public static string Normalize(string? reference)
    {
        string key = (reference ?? "").Trim();
        if (key.StartsWith("sub:", StringComparison.OrdinalIgnoreCase)) key = key[4..].Trim();
        return key;
    }

    /// <summary>只在动作内子动作里查：先 id，再名字；名字重名按歧义返回。</summary>
    public static LocalSubActionMatch ResolveLocal(ActionProgram? program, string? reference)
    {
        string key = Normalize(reference);
        if (key.Length == 0 || program == null) return LocalSubActionMatch.None;

        var byId = program.SubActions
            .Where(local => string.Equals((local.Id ?? "").Trim(), key, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var byName = program.SubActions
            .Where(local => string.Equals((local.Name ?? "").Trim(), key, StringComparison.OrdinalIgnoreCase))
            .ToList();

        // 一个子动作的 id 撞上另一个子动作的名字：也是歧义（不能因为 id 优先就悄悄换一个）。
        if (byId.Count == 1 && byName.Count == 1 && !ReferenceEquals(byId[0], byName[0]))
            return new LocalSubActionMatch(null, true, false,
                new[] { byId[0], byName[0] }
                    .Select(local => (local.Id ?? "").Trim())
                    .Where(id => id.Length > 0)
                    .ToList());

        if (byId.Count == 1) return new LocalSubActionMatch(byId[0], false, false, Array.Empty<string>());
        if (byName.Count > 1)
            return new LocalSubActionMatch(null, true, true,
                byName.Select(local => (local.Id ?? "").Trim()).Where(id => id.Length > 0).ToList());
        if (byName.Count == 1) return new LocalSubActionMatch(byName[0], false, true, Array.Empty<string>());

        return LocalSubActionMatch.None;
    }

    /// <summary>歧义时的统一文案（校验器与运行期同一句）。</summary>
    public static string AmbiguousMessage(string reference, IReadOnlyList<string> candidates) =>
        $"子动作引用「{Normalize(reference)}」有歧义：动作内有 {candidates.Count} 个子动作同名" +
        $"或 id 与名字相撞（{string.Join("、", candidates)}）；请改用它们的 id";
}
