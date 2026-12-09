namespace LTools.Core.Link;

/// <summary>
/// 回收站操作的方法名（**宿主 → 执行器**）：设置里的「回收站」页只表达意图，搬目录由执行器做。
/// </summary>
/// <remarks>
/// 动作目录的属主是执行器：恢复一个动作后它必须立刻重读内存清单，否则下一次整份落盘会把刚恢复的
/// 目录又当成「清单外」搬回 trash（<c>action.saveAll</c> 的规则）。删除 / 清空只动
/// <c>trash/</c>，不碰任何内存清单。
/// </remarks>
internal static class TrashMethods
{
    /// <summary>把回收站里的一项移回去（动作 / 操作指南）。</summary>
    public const string Restore = "trash.restore";

    /// <summary>把回收站里的一项彻底删除。</summary>
    public const string Delete = "trash.delete";

    /// <summary>清空回收站（所有批次）。</summary>
    public const string Empty = "trash.empty";
}

/// <summary>要操作哪一项：批次目录名 + 批次内的相对路径（见 <see cref="LTools.Core.Storage.TrashEntry"/>）。</summary>
internal sealed record TrashEntryRequest(string Batch, string RelativePath);

/// <summary>
/// <see cref="Ok"/> = 做完了；<see cref="Count"/> 是清空回收站时删掉的批次数量。
/// </summary>
internal sealed record TrashReply(bool Ok, string? Error, int Count = 0);
