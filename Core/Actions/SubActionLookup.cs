using System;

namespace LTools.Core.Actions;

/// <summary>「调用子动作」这一步指向谁。</summary>
internal enum SubActionScope
{
    /// <summary>不是调用子动作，或还没填 id。</summary>
    none,

    /// <summary>当前动作里的子动作（随动作保存）。</summary>
    local,

    /// <summary>暂存区里的子动作草稿（未采纳；只有草稿环境才会命中）。</summary>
    draft,

    /// <summary>公共子动作库（<c>subactions/</c>）。</summary>
    global,

    /// <summary>写了 id，但动作内和公共库里都找不到。</summary>
    missing,

    /// <summary>id 是变量 / 模板：运行前才知道调哪一个。</summary>
    dynamic,
}

/// <summary>解析结果：作用域 + 原始 id + 找到的定义（只有 local / global 才有）。</summary>
internal readonly record struct SubActionMatch(SubActionScope Scope, string Id, SubActionDef? Def)
{
    /// <summary>能打开编辑页（动作内或公共库都行；草稿要到暂存区里打开）。</summary>
    public bool CanJump => Scope is SubActionScope.local or SubActionScope.global or SubActionScope.draft;
}

/// <summary>
/// 「调用子动作」的目标解析：动作内优先、公共库兜底，与引擎 / 校验器同一顺序。
/// </summary>
internal static class SubActionLookup
{
    /// <summary>
    /// 解析一步 <c>sub.run</c>。纯逻辑：公共库查询可注入，自测不碰磁盘。
    /// </summary>
    /// <param name="includeDrafts">编辑器里编的是草稿：草稿子动作也算候选（与运行顺序一致）。</param>
    public static SubActionMatch Resolve(Step? step, ActionProgram? program,
        Func<string, SubActionDef?>? global = null, bool includeDrafts = false)
    {
        if (step == null || !string.Equals(step.Unit, "sub.run", StringComparison.OrdinalIgnoreCase))
            return new(SubActionScope.none, "", null);

        if (!step.In.TryGetValue("subAction", out StepArg? arg))
            return new(SubActionScope.none, "", null);

        if (arg.Kind != StepArgKind.literal)
            return new(SubActionScope.dynamic, "", null);

        string id = (arg.Literal.AsText() ?? "").Trim();
        if (id.Length == 0) return new(SubActionScope.none, "", null);

        // 字面量里带模板：运行前才知道 id，编辑期按「动态」处理，不要假装找得到。
        if (id.Contains("${", StringComparison.Ordinal))
            return new(SubActionScope.dynamic, id, null);

        return Find(id, program, global, includeDrafts);
    }

    /// <summary>按 id 找：动作内 → 草稿（草稿环境）→ 公共库兜底。</summary>
    public static SubActionMatch Find(string? id, ActionProgram? program,
        Func<string, SubActionDef?>? global = null, bool includeDrafts = false)
    {
        string key = (id ?? "").Trim();
        if (key.Length == 0) return new(SubActionScope.none, "", null);

        if (program != null)
        {
            foreach (SubActionDef local in program.SubActions)
            {
                if (string.Equals((local.Id ?? "").Trim(), key, StringComparison.OrdinalIgnoreCase))
                    return new(SubActionScope.local, key, local);
            }
        }

        if (includeDrafts && DraftSubActions.TryLoad(key) is { } draft)
            return new(SubActionScope.draft, key, draft.Def);

        SubActionDef? def = (global ?? SubActionStore.Load)(key);
        return def == null
            ? new(SubActionScope.missing, key, null)
            : new(SubActionScope.global, key, def);
    }
}
