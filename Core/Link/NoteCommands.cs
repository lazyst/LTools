namespace LTools.Core.Link;

/// <summary>
/// 速记相关的方法名（**执行器 → 宿主**）：<c>速记/</c> 的写者、改 / 删与速记窗口都在普通权限宿主里
/// （<c>docs/architecture.md</c> 第 1 节）。
/// </summary>
internal static class NoteMethods
{
    /// <summary>事件：开关速记窗口（执行器的托盘 / 快捷键只表达意图）。</summary>
    public const string Toggle = "note.toggle";

    /// <summary>请求：写一条速记（<c>ltools.note</c> 的 write 操作在提权进程里跑）。</summary>
    public const string Write = "note.write";

    /// <summary>请求：打开速记并定位到某一篇（<c>ltools.note</c> 的 open 操作）；目标留空只开窗口。</summary>
    public const string Open = "note.open";

    /// <summary>请求：改标题 / 换分类 / 替换正文 / 删除（<c>ltools.note</c> 的 move / replace / delete 操作）。</summary>
    public const string Edit = "note.edit";
}

/// <summary>
/// 写速记的结果。<see cref="Ok"/> = 写成了；<see cref="Error"/> 非空时是宿主那边的失败原因
/// （动作单元据此报错，**不要**再退回本地写一遍：可能已经写了一半）。
/// </summary>
internal sealed record NoteWriteReply(bool Ok, string? Title, string? Time, string? File, string? Error);

/// <summary>打开速记的请求：<c>Target</c> 可以是路径或标题，留空只开窗口。</summary>
internal sealed record NoteOpenRequest(string? Target, string? Category);

internal sealed record NoteOpenReply(bool Ok, string? Error, string? Title, string? Path, bool NotFound = false);

/// <summary>改速记的请求；<c>Op</c> = move / replace / delete。</summary>
internal sealed record NoteEditRequest(string Op, string? Target, string? Title, string? Category, string? Body);

internal sealed record NoteEditReply(
    bool Ok,
    string? Error,
    string? Title,
    string? Path,
    string? Category,
    string? Time,
    bool Removed,
    bool NotFound = false);
