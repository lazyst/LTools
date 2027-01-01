using System;
using LTools.Core.Actions;

namespace LTools.Core.Link;

/// <summary>
/// 局域网共享的**执行器侧**桥：服务 / 窗口 / 清单写者都在普通权限宿主，
/// 动作单元把命令转过去；没连上直接报 precondition（不像速记写可以本地降级）。
/// </summary>
internal static class ShareBridge
{
    public static ShareStatusReply Status(System.Threading.CancellationToken token) =>
        Call<ShareStatusReply>(ShareMethods.Status, new { }, 10_000, token);

    public static ShareStatusReply SetRunning(bool running, System.Threading.CancellationToken token) =>
        Call<ShareStatusReply>(ShareMethods.Toggle, new ShareToggleRequest(running), 20_000, token);

    public static ShareStatusReply Configure(ShareConfigureRequest request,
                                             System.Threading.CancellationToken token) =>
        Call<ShareStatusReply>(ShareMethods.Configure, request, 20_000, token);

    public static ShareSendReply SendFiles(ShareSendFilesRequest request,
                                           System.Threading.CancellationToken token) =>
        Call<ShareSendReply>(ShareMethods.SendFiles, request, 120_000, token);

    public static ShareSendReply SendText(ShareSendTextRequest request,
                                          System.Threading.CancellationToken token) =>
        Call<ShareSendReply>(ShareMethods.SendText, request, 15_000, token);

    public static ShareListReply List(bool inbox, System.Threading.CancellationToken token) =>
        Call<ShareListReply>(ShareMethods.List, new ShareListRequest(inbox ? "inbox" : "items"), 10_000, token);

    public static ShareRemoveReply Remove(ShareRemoveRequest request,
                                          System.Threading.CancellationToken token) =>
        Call<ShareRemoveReply>(ShareMethods.Remove, request, 15_000, token);

    public static ShareCancelTransferReply CancelTransfer(ShareCancelTransferRequest request,
                                                          System.Threading.CancellationToken token)
    {
        if (!LinkWorker.IsConnected)
            throw ActionErrors.Precondition("局域网共享操作需要界面宿主在运行（托盘 / 设置里可检查宿主状态）");

        LinkMessage reply;
        try
        {
            reply = LinkWorker.RequestAsync(ShareMethods.CancelTransfer, request, 15_000, token)
                .GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            throw new ActionAbortedException("已停止", userCancelled: true);
        }
        catch (Exception ex)
        {
            throw new ActionException($"局域网共享请求失败：{ex.Message}");
        }

        if (!reply.Ok) throw new ActionException($"宿主没能处理共享请求：{reply.Error}");
        ShareCancelTransferReply result = reply.Read<ShareCancelTransferReply>()
            ?? throw new ActionException("宿主没有回共享结果");
        if (!result.Ok && !result.NotFound) throw new ActionException(result.Error ?? "共享操作失败");
        return result;
    }

    private static T Call<T>(string method, object payload, int timeoutMs,
                             System.Threading.CancellationToken token) where T : class, IShareReply
    {
        if (!LinkWorker.IsConnected)
            throw ActionErrors.Precondition("局域网共享操作需要界面宿主在运行（托盘 / 设置里可检查宿主状态）");

        LinkMessage reply;
        try
        {
            reply = LinkWorker.RequestAsync(method, payload, timeoutMs, token)
                .GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            throw new ActionAbortedException("已停止", userCancelled: true);
        }
        catch (Exception ex)
        {
            throw new ActionException($"局域网共享请求失败：{ex.Message}");
        }

        if (!reply.Ok) throw new ActionException($"宿主没能处理共享请求：{reply.Error}");
        T result = reply.Read<T>() ?? throw new ActionException("宿主没有回共享结果");
        if (!result.Ok) throw new ActionException(result.Error ?? "共享操作失败");
        return result;
    }
}
