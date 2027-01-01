using System;
using System.Threading.Tasks;
using LTools.Core.Actions;
using LTools.Features;

namespace LTools.Core.Link;

/// <summary>局域网共享的**宿主侧**：复用 <see cref="ShareActions"/>，把失败原因原样回给执行器。</summary>
internal static class ShareHost
{
    public static Task<LinkMessage>? TryHandleAsync(LinkMessage request)
    {
        return request.Method switch
        {
            ShareMethods.Status => Task.FromResult(HandleStatus(request)),
            ShareMethods.Toggle => Task.FromResult(HandleToggle(request)),
            ShareMethods.Configure => Task.FromResult(HandleConfigure(request)),
            ShareMethods.SendFiles => Task.FromResult(HandleSendFiles(request)),
            ShareMethods.SendText => Task.FromResult(HandleSendText(request)),
            ShareMethods.List => Task.FromResult(HandleList(request)),
            ShareMethods.Remove => Task.FromResult(HandleRemove(request)),
            ShareMethods.CancelTransfer => Task.FromResult(HandleCancelTransfer(request)),
            _ => null,
        };
    }

    private static LinkMessage HandleStatus(LinkMessage request)
    {
        try { return LinkMessage.Response(request, ShareActions.Status()); }
        catch (Exception ex) { return LinkMessage.Response(request, Fail(ex)); }
    }

    private static LinkMessage HandleToggle(LinkMessage request)
    {
        ShareToggleRequest? req = request.Read<ShareToggleRequest>();
        if (req == null) return LinkMessage.Response(request, error: "缺少参数");
        try { return LinkMessage.Response(request, ShareActions.SetRunning(req.Running)); }
        catch (Exception ex) { return LinkMessage.Response(request, Fail(ex)); }
    }

    private static LinkMessage HandleConfigure(LinkMessage request)
    {
        ShareConfigureRequest? req = request.Read<ShareConfigureRequest>();
        if (req == null) return LinkMessage.Response(request, error: "缺少参数");
        try { return LinkMessage.Response(request, ShareActions.Configure(req)); }
        catch (Exception ex) { return LinkMessage.Response(request, Fail(ex)); }
    }

    private static LinkMessage HandleSendFiles(LinkMessage request)
    {
        ShareSendFilesRequest? req = request.Read<ShareSendFilesRequest>();
        if (req == null) return LinkMessage.Response(request, error: "缺少参数");
        try { return LinkMessage.Response(request, ShareActions.SendFiles(req.Paths, req.Copy)); }
        catch (Exception ex) { return LinkMessage.Response(request, new ShareSendReply(false, ex.Message, null, 0)); }
    }

    private static LinkMessage HandleSendText(LinkMessage request)
    {
        ShareSendTextRequest? req = request.Read<ShareSendTextRequest>();
        if (req == null) return LinkMessage.Response(request, error: "缺少参数");
        try { return LinkMessage.Response(request, ShareActions.SendText(req.Text, req.Name)); }
        catch (Exception ex) { return LinkMessage.Response(request, new ShareSendReply(false, ex.Message, null, 0)); }
    }

    private static LinkMessage HandleList(LinkMessage request)
    {
        ShareListRequest? req = request.Read<ShareListRequest>();
        if (req == null) return LinkMessage.Response(request, error: "缺少参数");
        try { return LinkMessage.Response(request, ShareActions.List(req.Side)); }
        catch (Exception ex) { return LinkMessage.Response(request, new ShareListReply(false, ex.Message, null, null, null)); }
    }

    private static LinkMessage HandleRemove(LinkMessage request)
    {
        ShareRemoveRequest? req = request.Read<ShareRemoveRequest>();
        if (req == null) return LinkMessage.Response(request, error: "缺少参数");
        try { return LinkMessage.Response(request, ShareActions.Remove(req.Side, req.Id, req.Name)); }
        catch (Exception ex) { return LinkMessage.Response(request, new ShareRemoveReply(false, ex.Message, false)); }
    }

    private static LinkMessage HandleCancelTransfer(LinkMessage request)
    {
        ShareCancelTransferRequest? req = request.Read<ShareCancelTransferRequest>();
        if (req == null) return LinkMessage.Response(request, error: "缺少参数");
        try
        {
            return LinkMessage.Response(request, ShareActions.CancelTransfer(req.Id, req.Name));
        }
        catch (ActionException ex) when (ex.Kind == ActionErrorKind.notFound)
        {
            return LinkMessage.Response(request,
                new ShareCancelTransferReply(false, ex.Message, NotFound: true, false, null, null, null));
        }
        catch (Exception ex)
        {
            return LinkMessage.Response(request,
                new ShareCancelTransferReply(false, ex.Message, NotFound: false, false, null, null, null));
        }
    }

    private static ShareStatusReply Fail(Exception ex) =>
        new(false, ex.Message, false, 0, "", "", 0, false, null, null, 0, 0, null);
}
