using LTools.Core.Actions;

namespace LTools.Core.Ai;

/// <summary>
/// 暂存区里「子动作草稿」的只读索引：子动作 id（采纳后会占用的那个）→ 草稿目录 id。
/// </summary>
/// <remarks>
/// <para>
/// 草稿目录 id 就是预留的子动作 id（<see cref="DraftStore.CreateSubAction"/>），覆盖式草稿则是
/// 「来源 id」（<see cref="DraftStore.SubActionIdOf"/>），所以按 id 直查即可，不用扫目录。
/// 索引在进程内缓存，草稿写入 / 删除 / 采纳后由 <see cref="Invalidate"/> 作废。
/// </para>
/// <para>
/// 只给「暂存区环境」用：正式运行里 <see cref="DraftSubActions.Resolver"/> 没被接上，
/// 解析结果与以前完全一样。
/// </para>
/// </remarks>
internal static class DraftSubActionIndex
{
    private static readonly object Gate = new();
    private static Dictionary<string, string>? _map;

    /// <summary>把本索引接到 <see cref="DraftSubActions.Resolver"/>（重复调用无副作用）。</summary>
    public static void Attach()
    {
        DraftSubActions.Resolver = Resolve;
        DraftSubActions.StagingRoot = DraftStore.Root;
    }

    /// <summary>草稿有增删改时调用：下次解析重新扫一遍 <c>staging/</c>。</summary>
    public static void Invalidate()
    {
        lock (Gate) _map = null;
    }

    /// <summary>当前索引（只读快照，测试与诊断用）。</summary>
    public static IReadOnlyDictionary<string, string> Snapshot()
    {
        lock (Gate)
        {
            return new Dictionary<string, string>(MapUnlocked(), StringComparer.OrdinalIgnoreCase);
        }
    }

    private static DraftSubAction? Resolve(string id)
    {
        string key = (id ?? "").Trim();
        if (key.Length == 0) return null;

        string? draftId;
        lock (Gate)
        {
            MapUnlocked().TryGetValue(key, out draftId);
        }
        if (draftId == null) return null;

        try
        {
            DraftSnapshot snapshot = DraftStore.Read(draftId);
            if (snapshot.Program == null) return null;

            // 定义按「引用它的那个 id」构造：覆盖式草稿的草稿 id 与来源 id 不同，
            // 但自调用 / 成环检查都认引用 key，这样自调用才会命中草稿本身。
            SubActionDef def = SubActionDraft.ToDef(snapshot.Program, key);
            return new DraftSubAction(def, DraftStore.FilesDir(draftId), draftId);
        }
        catch (Exception ex)
        {
            // 坏草稿不阻断解析：当作没有，运行到那一步会报「找不到子动作」。
            AppLog.Warn("Ai", $"读取子动作草稿 {draftId} 失败：{ex.Message}");
            return null;
        }
    }

    private static Dictionary<string, string> MapUnlocked()
    {
        if (_map != null) return _map;

        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (DraftMeta meta in DraftStore.List())
            {
                if (meta.Kind != DraftKind.subaction) continue;

                string key = DraftStore.SubActionIdOf(meta);
                if (key.Length == 0) continue;

                // 同名（理论上不会：新 id 是新 ULID，覆盖式只有一个）时取最近更新的那份。
                if (map.TryGetValue(key, out string? existing))
                {
                    string left = DraftStore.Find(existing)?.UpdatedAt ?? "";
                    string right = meta.UpdatedAt ?? "";
                    if (string.CompareOrdinal(right, left) <= 0) continue;
                }
                map[key] = meta.Id;
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("Ai", $"扫描子动作草稿失败：{ex.Message}");
        }

        _map = map;
        return map;
    }
}
