using System;
using LTools.Core.Actions;
using LTools.Features;

namespace LTools.Core.Link;

/// <summary>
/// 写速记的**执行器侧**：<c>速记/</c> 的写者是普通权限宿主，动作单元把这条写请求转过去。
/// </summary>
/// <remarks>
/// <para>
/// 返回 <c>null</c> = **没转交**（宿主没起 / 没连上），调用方照旧本地写——与配置写入同一个降级口径。
/// </para>
/// <para>
/// 转出去了但宿主报错时**直接抛错、不回退**：宿主可能已经写了一半（新建了文件、复制了图片），
/// 再本地写一遍会多出一条速记 / 重复的图片。
/// </para>
/// </remarks>
internal static class NoteBridge
{
    /// <summary>写图片附件时可能拷几 MB，给足时间。</summary>
    private const int WriteTimeoutMs = 60_000;

    /// <summary>打开速记窗口（宿主）。没连上返回 null，调用方报 precondition。</summary>
    public static NoteOpenReply? TryOpen(NoteOpenRequest request, System.Threading.CancellationToken token)
    {
        if (AppRole.IsUiHost) return null;      // 宿主自己就是窗口的那一边
        if (!LinkWorker.IsConnected) return null;
        LinkMessage reply = Request(NoteMethods.Open, request, 35_000, token);
        return reply.Read<NoteOpenReply>() ?? throw new ActionException("宿主没有回打开速记的结果");
    }

    /// <summary>改一条速记（宿主）。没连上返回 null，调用方本地做。</summary>
    public static NoteEditReply? TryEdit(NoteEditRequest request, System.Threading.CancellationToken token)
    {
        if (AppRole.IsUiHost) return null;      // 宿主自己就是 速记/ 的写者
        if (!LinkWorker.IsConnected) return null;
        LinkMessage reply = Request(NoteMethods.Edit, request, WriteTimeoutMs, token);
        NoteEditReply result = reply.Read<NoteEditReply>()
            ?? throw new ActionException("宿主没有回改速记的结果");
        if (!result.Ok)
        {
            if (result.NotFound) throw ActionErrors.NotFound(result.Error ?? "找不到速记");
            throw new ActionException($"改速记失败：{result.Error}");
        }
        return result;
    }

    private static LinkMessage Request(string method, object payload, int timeoutMs,
                                       System.Threading.CancellationToken token)
    {
        try
        {
            LinkMessage reply = LinkWorker.RequestAsync(method, payload, timeoutMs, token)
                .GetAwaiter().GetResult();
            if (!reply.Ok) throw new ActionException($"宿主没能处理速记请求：{reply.Error}");
            return reply;
        }
        catch (OperationCanceledException)
        {
            throw new ActionAbortedException("已停止", userCancelled: true);
        }
        catch (ActionException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new ActionException($"速记请求失败：{ex.Message}");
        }
    }

    /// <summary>把「写一条速记」交给宿主；<c>null</c> = 没转交。</summary>
    public static NoteWriteReply? TryWrite(NoteWriteRequest request, System.Threading.CancellationToken token)
    {
        if (ConfigStore.ReadOnly) return null;              // 宿主自己就是写者
        if (!LinkWorker.IsConnected) return null;

        try
        {
            LinkMessage reply = LinkWorker.RequestAsync(NoteMethods.Write, request, WriteTimeoutMs, token)
                .GetAwaiter().GetResult();

            if (!reply.Ok)
                throw new ActionException($"宿主没能写速记：{reply.Error}");

            NoteWriteReply? result = reply.Read<NoteWriteReply>()
                ?? throw new ActionException("宿主没有回速记的写入结果");

            if (!result.Ok)
                throw new ActionException($"写速记失败：{result.Error}");

            return result;
        }
        catch (OperationCanceledException)
        {
            throw new ActionAbortedException("已停止", userCancelled: true);
        }
        catch (ActionException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new ActionException($"写速记的请求失败：{ex.Message}");
        }
    }
}
