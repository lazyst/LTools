using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LTools.Core;
using LTools.Core.Ai;
using LTools.Features;
using LTools.Features.Floating;
using LTools.Features.Panel;
using LTools.Features.Running;

namespace LTools.Core.Link;

/// <summary>
/// 面板相关命令在**提权侧**的处理：要钩子 / 键鼠注入 / 悬浮窗 / 暂存区写入的那些。
/// </summary>
/// <remarks>
/// <para>
/// 面板**结构**不在这里：<c>configs/panel.json</c> 从 M2-a 起就是宿主在写，结构改动（拖磁贴 / 改名 /
/// 增删分组场景）直接由 <see cref="PanelLibrary"/> 落盘，不再把整份配置交回来（<c>panel.replace</c> 已删）。
/// 这里只剩「点了磁贴要执行」「悬浮 / 宏 / 暂存区」这些必须留在提权进程的动作。
/// </para>
/// <para>
/// 全部动作都在实现里做「参数校验 → 改数据 → 落盘」，**任何异常都翻成失败答复**，不把异常抛回读循环。
/// </para>
/// </remarks>
internal static class PanelHost
{
    /// <summary>给 <see cref="LinkServer"/> 用的处理函数（同步实现 + 包一层 Task，避免占用读循环）。</summary>
    public static Task<LinkMessage> HandleAsync(LinkChannel channel, LinkMessage request)
    {
        // 动作级操作会开模态编辑器 / 确认框：必须排到 UI 线程，而且完成后要通知宿主重拉快照。
        if (string.Equals(request.Method, LinkMethods.ActionOp, StringComparison.Ordinal))
            return Task.FromResult(HandleActionOp(channel, request));

        // 试运行（编辑器在宿主里）：在提权进程里真跑一次，轨迹按事件推回去。
        if (RunHost.TryHandleAsync(request) is { } run) return run;

        // 宏录制（编辑器在宿主里，录制要钩子）：结束 / 存好按 token 推回去。
        if (MacroHost.TryHandleAsync(channel, request) is { } macro) return macro;

        // 网页元素拾取（编辑器在宿主里，浏览器会话在这里）：开始 / 取消，结果按 token 推回去。
        if (BrowserPickHost.TryHandleAsync(channel, request) is { } pick) return pick;

        // 动作级写入（宿主里的面板 / 编辑器）：内容属主还是这里，改完照旧由宿主落盘。
        if (ActionEditHost.TryHandleAsync(channel, request) is { } edit) return edit;

        // AI 接入（宿主里的设置页）：MCP 服务、ai/mcp.json 与知识包都只有这里一个写者。
        if (McpHost.TryHandleAsync(request) is { } mcp) return mcp;
        if (ApiLinkHost.TryHandleAsync(request) is { } api) return api;

        // 应用级操作（开机自启）：任务计划要提权、注册的是本进程的 exe。
        if (AppHost.TryHandleAsync(request) is { } app) return app;

        // 回收站（设置里的页面）：恢复动作要重读内存清单，删除 / 清空只动 trash/。
        if (TrashHost.TryHandleAsync(channel, request) is { } trash) return trash;

        return Task.FromResult(Handle(request));
    }

    private static LinkMessage HandleActionOp(LinkChannel channel, LinkMessage request)
    {
        ActionOpRequest? op = request.Read<ActionOpRequest>();
        if (op == null || string.IsNullOrWhiteSpace(op.Op))
            return LinkMessage.Response(request, error: "缺少操作名");

        // 停止运行不是「改动作」：别触发宿主重拉快照 / 重建面板（角标由 run.state 自己更新）。
        if (string.Equals(op.Op, PanelOps.StopAction, StringComparison.Ordinal))
        {
            Ui.Post(() =>
            {
                try
                {
                    int stopped = RunCoordinator.CancelAction(op.Id ?? "");
                    AppLog.Info("Link", $"停止动作运行：{op.Id}（{stopped} 份）");
                }
                catch (Exception ex)
                {
                    AppLog.Warn("Link", $"停止动作运行失败（{op.Id}）：{ex.Message}");
                }
            });
            return LinkMessage.Response(request);
        }

        Ui.Post(() =>
        {
            try
            {
                ApplyActionOp(op);
            }
            catch (Exception ex)
            {
                AppLog.Warn("Link", $"面板操作失败（{op.Op}）：{ex.Message}");
            }
            finally
            {
                // 动作可能刚建 / 刚删 / 刚改：让宿主重读一次（面板与动作清单都跟着刷新）。
                _ = channel.NotifyAsync(LinkMethods.EventActionsChanged);
            }
        });

        return LinkMessage.Response(request);
    }

    private static void ApplyActionOp(ActionOpRequest op)
    {
        AppLog.Info("Link", $"面板操作：{op.Op}（id={op.Id} 分组={op.GroupId}）");
        // 宿主里的面板 / 设置窗是置顶的（钉住面板）：它发来的编辑器 / 确认框也要置顶，别被挡住。
        bool topmost = op.Topmost;

        switch (op.Op)
        {
            case PanelOps.Float:
                if (!string.IsNullOrEmpty(op.Id)) FloatingManager.ToggleAction(op.Id);
                break;

            case PanelOps.FloatGroup:
                if (PanelLibrary.FindGroup(op.GroupId) is { } floatGroup) FloatingManager.FloatGroup(floatGroup);
                break;

            case PanelOps.FloatCloseAll:
                FloatingManager.CloseAll();
                break;

            case PanelOps.ReplayMacro:
                if (!string.IsNullOrEmpty(op.Id)) ReplayMacro(op.Id);
                break;

            case PanelOps.RecordMacro:
                MacroRecorder.Start();
                break;

            case PanelOps.EditInStash:
                if (!string.IsNullOrEmpty(op.Id)) EditInStash(op.Id);
                break;

            case PanelOps.StashOpen:
                if (!string.IsNullOrEmpty(op.Id)) StashCall(id => StashOps.Open(id, topmost), op.Id);
                break;

            case PanelOps.StashRun:
                if (!string.IsNullOrEmpty(op.Id)) StashCall(id => StashOps.Run(id, topmost), op.Id);
                break;

            case PanelOps.StashPromote:
                if (!string.IsNullOrEmpty(op.Id))
                    StashCall(id => StashOps.Promote(id, op.Kind ?? "new", op.GroupId, topmost), op.Id);
                break;

            case PanelOps.StashDelete:
                if (!string.IsNullOrEmpty(op.Id)) StashCall(id => StashOps.Delete(id, topmost), op.Id);
                break;

            case PanelOps.StashClear:
                StashCall(_ => StashOps.ClearAll(topmost), "");
                break;

            default:
                AppLog.Warn("Link", "未知的面板操作：" + op.Op);
                break;
        }
    }

    /// <summary>试放一个键鼠回放动作（面板先收起、后台回放、失败只提示）。</summary>
    private static void ReplayMacro(string actionId)
    {
        if (MacroPlaybackRunner.PlayAction(actionId, out string? error)) return;
        ToastService.Show(error ?? "没能开始试放", "键鼠回放", ToastService.LongMs, ToastKind.error,
            key: "macro:play:hint");
    }

    /// <summary>暂存区的一个写操作：面板在宿主里（未钉住宿主已经收起，钉住时保留），提权侧直接执行。</summary>
    private static void StashCall(Action<string> action, string id) => action(id);

    /// <summary>把动作复制进暂存区并让宿主切到暂存区页（草稿要写 <c>staging/</c>，只能在提权进程做）。</summary>
    private static void EditInStash(string actionId)
    {
        ActionDto? action = ActionRegistry.FindById(actionId);
        if (action == null) return;

        try
        {
            DraftStore.Create(action.Name, action.Program?.Description, actionId, "user");
            PanelLauncher.ShowStash();
        }
        catch (Exception ex)
        {
            ToastService.Show(ex.Message, "复制到暂存区失败", 4000, ToastKind.error);
        }
    }

    /// <summary>直接处理一条面板命令（自测 / 冒烟直接调它，不必起管道）。</summary>
    internal static LinkMessage Handle(LinkMessage request)
    {
        try
        {
            return request.Method switch
            {
                LinkMethods.PanelSnapshot => LinkMessage.Response(request, Snapshot()),
                LinkMethods.RunAction => ForwardRun(request),
                _ when ActionEditHost.IsWrite(request.Method) => ActionEditHost.Handle(request),
                _ when MacroHost.IsCommand(request.Method) => MacroHost.Handle(request),
                _ when BrowserPickHost.IsCommand(request.Method) => BrowserPickHost.Handle(request),
                _ when McpHost.IsCommand(request.Method) => McpHost.Handle(request),
                _ when ApiLinkHost.IsCommand(request.Method) => ApiLinkHost.Handle(request),
                _ when AppHost.IsCommand(request.Method) => AppHost.Handle(request),
                _ => LinkMessage.Response(request, error: "未知命令：" + request.Method),
            };
        }
        catch (Exception ex)
        {
            AppLog.Warn("Link", $"面板命令失败（{request.Method}）：{ex.Message}");
            return LinkMessage.Response(request, error: ex.Message);
        }
    }

    // ============ 读 ============

    private static PanelSnapshot Snapshot() => new(
        PanelLibrary.Current,
        ActionRegistry.All
            .Select(a => new ActionSummary(a.Id, a.Name, a.Icon ?? "", a.Program?.Steps.Count ?? 0))
            .ToList(),
        FloatingLibrary.Items
            .SelectMany(item => item.Members)
            .Select(member => member.ActionId)
            .Where(id => !string.IsNullOrEmpty(id))
            .Distinct(StringComparer.Ordinal)
            .ToList(),
        RunStatePublisher.BuildSnapshot().ToList());

    // ============ 写 ============

    /// <summary>宿主点了磁贴：真正执行留在这里（提权进程），宿主不跑动作。</summary>
    private static LinkMessage ForwardRun(LinkMessage request)
    {
        RunActionRequest? run = request.Read<RunActionRequest>();
        if (run == null || string.IsNullOrWhiteSpace(run.Reference))
            return LinkMessage.Response(request, error: "缺少动作引用");

        RunSource source = Enum.TryParse(run.Source, ignoreCase: true, out RunSource parsed)
            ? parsed
            : RunSource.Panel;

        // 与面板本地点击完全同一条路：ActionExecutor.RunRef 会 spawn 后台线程 / 走 AutomationRunner。
        Ui.Post(() => ActionExecutor.RunRef(run.Reference, run.X, run.Y, source, run.ScriptEntry));
        return LinkMessage.Response(request);
    }
}
