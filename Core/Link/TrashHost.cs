using System;
using System.Threading.Tasks;
using LTools.Core.Storage;
using LTools.Features;

namespace LTools.Core.Link;

/// <summary>
/// 回收站操作的**执行器侧**：文件在 <c>trash/</c> 里，但动作目录的属主在这里。
/// </summary>
/// <remarks>
/// <para>
/// 恢复动作要回到 UI 线程做：搬完目录要立刻 <see cref="ConfigStore.ReloadRuntime"/> 重读动作清单
/// （否则下一次 <c>action.saveAll</c> 会把恢复的目录又搬回 trash），再推 <c>actions.changed</c>
/// 让宿主那份只读副本跟上。
/// </para>
/// <para>
/// 删除 / 清空只动文件，不碰内存，直接在链路处理器线程上做（大目录删起来慢，不去堵 UI）。
/// </para>
/// </remarks>
internal static class TrashHost
{
    /// <summary>这三条方法名归这里处理（同步入口与异步链路共用）。</summary>
    public static bool IsCommand(string method) =>
        method is TrashMethods.Restore or TrashMethods.Delete or TrashMethods.Empty;

    /// <summary>处理一条回收站命令；不是这三种时返回 null（调用方回「未知命令」）。</summary>
    public static Task<LinkMessage>? TryHandleAsync(LinkChannel channel, LinkMessage request)
    {
        if (!IsCommand(request.Method)) return null;

        // 恢复要碰动作内存，必须排到 UI 线程；删除 / 清空就地做。
        if (request.Method != TrashMethods.Restore) return Task.FromResult(Handle(channel, request));

        var completion = new TaskCompletionSource<LinkMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        Ui.Enqueue(() =>
        {
            try { completion.TrySetResult(Handle(channel, request)); }
            catch (Exception ex)
            {
                AppLog.Warn("Trash", $"回收站恢复失败：{ex.Message}");
                completion.TrySetResult(LinkMessage.Response(request, new TrashReply(false, ex.Message)));
            }
        });
        return completion.Task;
    }

    /// <summary>同步执行（冒烟 / 自测直接调它，不必起管道）。</summary>
    public static LinkMessage Handle(LinkMessage request) => Handle(null, request);

    private static LinkMessage Handle(LinkChannel? channel, LinkMessage request)
    {
        if (request.Method == TrashMethods.Empty)
        {
            (int batches, string? error) = TrashStore.Empty(ConfigStore.Anchor);
            return LinkMessage.Response(request, new TrashReply(error == null, error, batches));
        }

        TrashEntryRequest? req = request.Read<TrashEntryRequest>();
        if (req == null || string.IsNullOrWhiteSpace(req.Batch) || string.IsNullOrWhiteSpace(req.RelativePath))
            return LinkMessage.Response(request, new TrashReply(false, "缺少要操作的项目"));

        if (request.Method == TrashMethods.Restore)
        {
            bool restored = TrashStore.Restore(ConfigStore.Anchor, req.Batch, req.RelativePath,
                out TrashRestoreKind kind, out string? error);

            if (restored && kind == TrashRestoreKind.Action)
            {
                // 先让清单跟上，再通知宿主：宿主收到 actions.changed 会整份只读重读。
                ConfigStore.ReloadRuntime();
                if (channel != null) _ = channel.NotifyAsync(LinkMethods.EventActionsChanged);
            }

            return LinkMessage.Response(request, new TrashReply(restored, error));
        }

        bool deleted = TrashStore.Delete(ConfigStore.Anchor, req.Batch, req.RelativePath, out string? deleteError);
        return LinkMessage.Response(request, new TrashReply(deleted, deleteError));
    }
}
