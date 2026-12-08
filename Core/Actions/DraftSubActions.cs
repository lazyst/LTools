using LTools.Core.Storage;

namespace LTools.Core.Actions;

/// <summary>
/// 解析子动作时的第三层：暂存区里**未采纳**的子动作草稿。
/// </summary>
/// <remarks>
/// <para>
/// 顺序固定为「动作内子动作 → 子动作草稿 → 正式库」（<see cref="ActionEngine.ResolveSubAction"/>、
/// <see cref="ActionValidator.LocalResolver"/>、<see cref="SubActionLookup"/> 共用同一套）。
/// 草稿优先于同 id 的正式版，代价是试运行与正式运行可能跑出两套行为，所以校验会对这类步骤
/// 报一条 warning（见 <c>ActionValidator.ValidateSubRunStep</c>）。
/// </para>
/// <para>
/// 索引本体在 <see cref="LTools.Core.Ai.DraftSubActionIndex"/>（草稿目录的读写在 Core.Ai）；
/// 这里只留一个可接的钩子，免得 Core.Actions 反向依赖 Core.Ai。默认没有钩子：
/// 正式运行、自测、没有暂存区时行为不变。
/// </para>
/// </remarks>
internal static class DraftSubActions
{
    /// <summary>按子动作 id 取草稿；没有就 null。由 <c>DraftSubActionIndex.Attach()</c> 接上。</summary>
    public static Func<string, DraftSubAction?>? Resolver { get; set; }

    /// <summary>暂存区目录；<c>Core.Ai</c> 接钩子时会同步（自测可能把它换到临时目录）。</summary>
    public static string StagingRoot { get; set; } = AppPaths.StagingDir;

    /// <summary>按 id 找草稿子动作（trim 过；空 id 直接视为没有）。</summary>
    public static DraftSubAction? TryLoad(string? id)
    {
        string key = (id ?? "").Trim();
        return key.Length == 0 ? null : Resolver?.Invoke(key);
    }

    /// <summary>
    /// 这个资源根是不是暂存区的草稿（<c>staging/&lt;id&gt;/files</c>）。
    /// 只有草稿环境（试运行 / 编辑器里的草稿 / 内联跑草稿）才把草稿子动作算进来；
    /// 正式动作永远按正式库解析。
    /// </summary>
    public static bool IsDraftRoot(string? resourceRoot)
    {
        if (string.IsNullOrWhiteSpace(resourceRoot)) return false;

        string staging = Path.TrimEndingDirectorySeparator(StagingRoot);
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(resourceRoot));
        return root.StartsWith(staging + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// 暂存区里的一个子动作草稿：定义 + 它自己的素材根 + 草稿目录 id。
/// </summary>
/// <param name="Def">按「采纳后会占用的 id」构造的定义，可直接当正式子动作用。</param>
/// <param name="FilesRoot">草稿自己的 <c>staging/&lt;id&gt;/files</c>，运行时当资源根。</param>
/// <param name="DraftId">草稿目录 id（可能是覆盖式草稿，与 <see cref="SubActionDef.Id"/> 不同）。</param>
internal readonly record struct DraftSubAction(SubActionDef Def, string FilesRoot, string DraftId);
