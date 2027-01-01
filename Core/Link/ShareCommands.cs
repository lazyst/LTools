using System.Collections.Generic;

namespace LTools.Core.Link;

/// <summary>局域网共享相关的方法名（**执行器 → 宿主**）：服务与窗口都在普通权限宿主里。</summary>
internal static class ShareMethods
{
    public const string Status = "share.status";
    public const string Toggle = "share.toggle";
    public const string SendFiles = "share.sendFiles";
    public const string SendText = "share.sendText";
    public const string List = "share.list";
    public const string Remove = "share.remove";
    public const string Configure = "share.configure";
    public const string CancelTransfer = "share.cancelTransfer";
}

/// <summary>共享命令的回执都带 Ok / Error（宿主把失败原因原样带回来）。</summary>
internal interface IShareReply
{
    bool Ok { get; }
    string? Error { get; }
}

internal sealed record ShareStatusReply(
    bool Ok,
    string? Error,
    bool Running,
    int Port,
    string InboxDir,
    string Inbound,
    long MaxUploadBytes,
    bool RequireToken,
    string? Token,
    IReadOnlyList<string>? Urls,
    int Items,
    int Inbox,
    string? LastError) : IShareReply;

internal sealed record ShareItemInfo(
    string Id,
    string Name,
    long Size,
    string Time,
    bool Copied,
    bool Exists);

internal sealed record ShareInboxInfo(string Name, long Size, string Time,
    string FromName = "", string FromClientId = "");

internal sealed record ShareListReply(
    bool Ok,
    string? Error,
    IReadOnlyList<ShareItemInfo>? Items,
    IReadOnlyList<ShareInboxInfo>? Inbox,
    string? InboxDir) : IShareReply;

internal sealed record ShareSendReply(
    bool Ok,
    string? Error,
    IReadOnlyList<ShareItemInfo>? Items,
    int Count) : IShareReply;

internal sealed record ShareRemoveReply(bool Ok, string? Error, bool Removed) : IShareReply;

internal sealed record ShareCancelTransferReply(
    bool Ok,
    string? Error,
    bool NotFound,
    bool Accepted,
    string? Id,
    string? Name,
    string? State) : IShareReply;

internal sealed record ShareToggleRequest(bool Running);

internal sealed record ShareSendFilesRequest(IReadOnlyList<string>? Paths, bool Copy);

internal sealed record ShareSendTextRequest(string? Text, string? Name);

internal sealed record ShareListRequest(string? Side);

internal sealed record ShareRemoveRequest(string? Side, string? Id, string? Name);

internal sealed record ShareCancelTransferRequest(string? Id, string? Name);

internal sealed record ShareConfigureRequest(
    string? Inbound,
    int? Port,
    long? MaxUploadBytes,
    string? RequireToken,
    string? InboxDir,
    bool ResetToken);
