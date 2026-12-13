namespace LTools.Features;

/// <summary>速记保存控件当前表达的状态（决定按钮样式、可点性与旁边那句短文案）。</summary>
internal enum NoteSaveStatus
{
    /// <summary>没有在编辑任何一篇（新建但还没输入）：按钮旁不写字。</summary>
    None,

    /// <summary>编辑器与磁盘一致。</summary>
    Clean,

    /// <summary>编辑器里攒着未保存改动。</summary>
    Dirty,

    /// <summary>编辑器有改动、磁盘上这一篇又被外部写过：保存前要确认。</summary>
    StaleOnDisk,
}

/// <summary>
/// 速记保存控件的状态机：状态只算一次，按钮样式、可点性与旁边那句短文案都从这里派生。
/// </summary>
/// <remarks>
/// 纯逻辑、不碰 WPF，<c>--selftest --filter note</c> 直接断言三种状态的呈现；
/// 「保存后清脏」在真机冒烟里点一次按钮再看磁盘内容。
/// </remarks>
internal static class NoteSaveState
{
    /// <summary>状态。外部写入优先于脏标记：两者同时发生时先提示「磁盘已更新」。</summary>
    public static NoteSaveStatus Status(bool dirty, bool externalChanged, bool hasNote) =>
        externalChanged ? NoteSaveStatus.StaleOnDisk
        : dirty ? NoteSaveStatus.Dirty
        : hasNote ? NoteSaveStatus.Clean
        : NoteSaveStatus.None;

    /// <summary>保存按钮是否可用：只有攒着未保存改动时可用，别做成点了没反应的死按钮。</summary>
    public static bool CanSave(NoteSaveStatus status) =>
        status is NoteSaveStatus.Dirty or NoteSaveStatus.StaleOnDisk;

    /// <summary>
    /// 按钮样式资源键：能保存时是主操作（<c>BtnPrimary</c>），其余是次要按钮（<c>Btn</c>）。
    /// 两个样式都由窗口给出同一份宽度，换样式不换尺寸。
    /// </summary>
    public static string StyleKey(NoteSaveStatus status) => CanSave(status) ? "BtnPrimary" : "Btn";

    /// <summary>按钮左边那句短文案；无状态时留空，按钮不跟着左右挪。</summary>
    public static string Text(NoteSaveStatus status) => status switch
    {
        NoteSaveStatus.StaleOnDisk => "磁盘已更新",
        NoteSaveStatus.Dirty => "未保存",
        NoteSaveStatus.Clean => "已保存",
        _ => "",
    };
}
