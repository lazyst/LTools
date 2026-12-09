using System;

namespace LTools.Core.Link;

/// <summary>
/// 回收站操作的**宿主侧**：设置里的「回收站」页把恢复 / 彻底删除 / 清空转给执行器。
/// </summary>
/// <remarks>
/// <para>
/// 列表由设置页直接读 <c>trash/</c>（只读，和动作库 / 指南的读法一样）；写动作的只有执行器。
/// 没连上就明确报「主程序没连上」，不假装删除成功。
/// </para>
/// <para>
/// 删除大目录可能要几秒，超时给宽一点；但仍在 UI 线程上同步等，别让用户再点第二次（页面自己防重入）。
/// </para>
/// </remarks>
internal static class TrashBridge
{
    /// <summary>删一个几 GB 的批次也不至于超过这个时间；超时按失败报。</summary>
    private const int TimeoutMs = 15_000;

    private static LinkServer? _link;

    /// <summary>宿主启动链路服务端后挂上（与其它 Bridge 同一处）。</summary>
    public static void Attach(LinkServer server) => _link = server;

    /// <summary>断开（宿主退出 / 冒烟收尾）。</summary>
    public static void Detach() => _link = null;

    /// <summary>主程序在不在：不在时页面只让看和打开目录。</summary>
    public static bool CanOperate => _link is { IsConnected: true };

    /// <summary>把一项移回去；失败返回原因。</summary>
    public static bool Restore(string batch, string relativePath, out string? error) =>
        Call(TrashMethods.Restore, new TrashEntryRequest(batch, relativePath), out error) != null;

    /// <summary>把一项彻底删除；失败返回原因。</summary>
    public static bool Delete(string batch, string relativePath, out string? error) =>
        Call(TrashMethods.Delete, new TrashEntryRequest(batch, relativePath), out error) != null;

    /// <summary>清空回收站；<paramref name="batches"/> = 删掉的批次数量。</summary>
    public static bool Empty(out int batches, out string? error)
    {
        TrashReply? reply = Call(TrashMethods.Empty, new { }, out error);
        batches = reply?.Count ?? 0;
        return reply != null;
    }

    private static TrashReply? Call(string method, object payload, out string? error)
    {
        error = null;

        LinkServer? link = _link;
        if (link == null || !link.IsConnected)
        {
            error = "主程序没连上，回收站操作只能在主程序运行时进行";
            return null;
        }

        try
        {
            LinkMessage reply = link.RequestAsync(method, payload, timeoutMs: TimeoutMs)
                .GetAwaiter().GetResult();

            TrashReply? result = reply.Read<TrashReply>();
            if (!reply.Ok || result == null)
            {
                error = reply.Error ?? "主程序没有答复";
                return null;
            }
            if (!result.Ok)
            {
                error = result.Error ?? "回收站操作失败";
                return null;
            }
            return result;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return null;
        }
    }
}
