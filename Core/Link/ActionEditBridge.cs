using System;
using LTools.Features;

namespace LTools.Core.Link;

/// <summary>
/// 动作级写入的**宿主侧**：把「加 / 改 / 删 / 复制 / 导入」交给执行器（内容属主）做。
/// </summary>
/// <remarks>
/// 只有宿主里的面板 / 编辑器会调；执行器自己走 <see cref="ConfigStore"/> 的本地分支。
/// 失败一律给可显示的原因（超时 / 宿主没连上 / 执行器拒绝），调用方据此提示，别假装保存成功。
/// </remarks>
internal static class ActionEditBridge
{
    /// <summary>落盘要反过来请求本进程写目录，给宽一点；超时就算失败。</summary>
    private const int TimeoutMs = 5_000;

    /// <summary>动作组包要解压、复制素材与子动作、写动作组配置，给更宽的超时。</summary>
    private const int GroupImportTimeoutMs = 120_000;

    private static LinkServer? _link;

    /// <summary>宿主启动链路服务端后挂上（与 <c>PanelBridge</c> 同一处）。</summary>
    public static void Attach(LinkServer server) => _link = server;

    public static bool Add(ActionDto dto, out ActionDto? saved, out string? error) =>
        Send(LinkMethods.ActionAdd, new ActionEditRequest(dto), out saved, out error);

    public static bool Update(ActionDto dto, out string? error) =>
        Send(LinkMethods.ActionUpdate, new ActionEditRequest(dto), out _, out error);

    public static bool Delete(string id, out string? error) =>
        Send(LinkMethods.ActionDelete, new ActionEditRequest(Id: id), out _, out error);

    public static ActionDto? Duplicate(string id, out string? error) =>
        Send(LinkMethods.ActionDuplicate, new ActionEditRequest(Id: id), out ActionDto? saved, out error)
            ? saved
            : null;

    /// <summary>导入一个单动作包（<c>.ltact</c>）；动作文件在两边都能读到的磁盘路径上。</summary>
    public static ActionDto? Import(string srcPath, out string? error) =>
        Send(LinkMethods.ActionImport, new ActionEditRequest(Path: srcPath), out ActionDto? saved, out error)
            ? saved
            : null;

    /// <summary>导入一个动作组包（<c>.ltag</c>）：执行器完成事务写入，返回新组信息。</summary>
    public static BackupService.ActionGroupImportResult? ImportGroup(string srcPath, out string? error)
    {
        error = null;
        LinkServer? link = _link;
        if (link == null || !link.IsConnected)
        {
            error = "主程序没连上，动作组没能导入";
            return null;
        }

        try
        {
            LinkMessage reply = link.RequestAsync(LinkMethods.ActionImportGroup,
                    new ActionEditRequest(Path: srcPath), timeoutMs: GroupImportTimeoutMs)
                .GetAwaiter().GetResult();
            if (!reply.Ok)
            {
                error = reply.Error ?? "主程序拒绝了这次导入";
                return null;
            }

            ActionEditReply? result = reply.Read<ActionEditReply>();
            if (result is not { Ok: true } || result.Group == null)
            {
                error = result?.Error ?? "主程序没能导入动作组";
                return null;
            }
            return result.Group;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return null;
        }
    }

    private static bool Send(string method, ActionEditRequest payload,
        out ActionDto? saved, out string? error)
    {
        saved = null;
        error = null;

        LinkServer? link = _link;
        if (link == null || !link.IsConnected)
        {
            error = "主程序没连上，动作没能保存";
            return false;
        }

        try
        {
            LinkMessage reply = link.RequestAsync(method, payload, timeoutMs: TimeoutMs)
                .GetAwaiter().GetResult();

            if (!reply.Ok)
            {
                error = reply.Error ?? "主程序拒绝了这次改动";
                return false;
            }

            ActionEditReply? result = reply.Read<ActionEditReply>();
            if (result is not { Ok: true })
            {
                error = result?.Error ?? "主程序没能保存这次改动";
                return false;
            }

            saved = result.Action;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}
