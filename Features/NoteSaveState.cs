namespace LTools.Features;

/// <summary>速记右下角那个角标的状态（决定写什么字、什么颜色）。</summary>
internal enum NoteSaveBadge
{
    /// <summary>没有在编辑任何一篇（新建但还没输入）：角标留空。</summary>
    None,

    /// <summary>编辑器与磁盘一致。</summary>
    Clean,

    /// <summary>编辑器里攒着未保存改动。</summary>
    Dirty,

    /// <summary>编辑器有改动、磁盘上这一篇又被外部写过：保存前要确认。</summary>
    StaleOnDisk,
}

/// <summary>
/// 速记的脏标记状态机：保存按钮可用性与角标文案都从这里出，窗口只负责把结果刷到控件。
/// </summary>
/// <remarks>
/// 纯逻辑、不碰 WPF，<c>--selftest --filter note</c> 直接断言；
/// 「保存后清脏」在真机冒烟里点一次按钮再看磁盘内容。
/// </remarks>
internal static class NoteSaveState
{
    /// <summary>保存按钮是否可用：只有攒着未保存改动时可用，别做成点了没反应的死按钮。</summary>
    public static bool CanSave(bool dirty) => dirty;

    /// <summary>角标状态。外部写入优先于脏标记：两者同时发生时先提示「磁盘已更新」。</summary>
    public static NoteSaveBadge Badge(bool dirty, bool externalChanged, bool hasNote) =>
        externalChanged ? NoteSaveBadge.StaleOnDisk
        : dirty ? NoteSaveBadge.Dirty
        : hasNote ? NoteSaveBadge.Clean
        : NoteSaveBadge.None;

    public static string BadgeText(NoteSaveBadge badge) => badge switch
    {
        NoteSaveBadge.StaleOnDisk => "磁盘已更新",
        NoteSaveBadge.Dirty => "未保存",
        NoteSaveBadge.Clean => "已保存",
        _ => "",
    };
}
