using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LTools.Config;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Link;
using LTools.Core.Share;

namespace LTools.Features;

/// <summary>
/// 局域网共享的宿主侧操作（动作单元经 <c>share.*</c> 转过来）：服务与窗口都在宿主，
/// 这里复用窗口同一份 <see cref="ShareServer"/> / <see cref="ShareStore"/> 与设置落盘。
/// </summary>
internal static class ShareActions
{
    private const string TimeFormat = "yyyy-MM-dd HH:mm:ss";

    public static ShareStatusReply Status()
    {
        ShareOptions options = ShareServer.Options;
        IReadOnlyList<string> urls = Urls(options);
        return new ShareStatusReply(true, null, ShareServer.IsRunning, options.Port,
            ShareStore.Default.InboxDir, options.Inbound.ToString(), options.MaxUploadBytes,
            options.RequireToken, options.Token, urls,
            ShareStore.Default.Items().Count, ShareStore.Default.Inbox().Count,
            ShareServer.LastError);
    }

    public static ShareStatusReply SetRunning(bool running)
    {
        ShareOptions next = ShareServer.Options.Normalized();
        next.Running = running;
        if (running && next.RequireToken && string.IsNullOrEmpty(next.Token))
            next.Token = ShareOptions.NewToken();   // 和设置页一样：第一次打开令牌开关时补一个
        Apply(next);
        return Status();
    }

    public static ShareStatusReply Configure(ShareConfigureRequest req)
    {
        ShareOptions next = ShareServer.Options.Normalized();
        bool changed = false;

        string inbound = (req.Inbound ?? "").Trim().ToLowerInvariant();
        if (inbound is not ("" or "keep"))
        {
            if (!Enum.TryParse(inbound, true, out ShareInbound parsed) || !Enum.IsDefined(parsed))
                throw ActionErrors.Precondition("接收方式仅支持 allow / confirm / block（留空表示不更改）");
            next.Inbound = parsed;
            changed = true;
        }

        if (req.Port is < 0)
            throw ActionErrors.Precondition("端口不能为负数（0 表示不更改）");
        if (req.Port is > 0)
        {
            if (req.Port is < 1024 or > 65535)
                throw ActionErrors.Precondition("端口需为 1024–65535 之间的整数");
            next.Port = req.Port.Value;
            changed = true;
        }

        // 语义：null / -1 = 不更改；0 = 不限；正数 = 字节上限（long，不再有 4096 MB 硬顶）。
        if (req.MaxUploadBytes is < -1)
            throw ActionErrors.Precondition("单文件上限不能小于 -1（-1 表示不更改，0 表示不限，正数表示字节数）");
        if (req.MaxUploadBytes is not (null or -1))
        {
            if (req.MaxUploadBytes < 0)
                throw ActionErrors.Precondition("单文件上限需为 -1（不更改）、0（不限）或正数字节数");
            next.MaxUploadBytes = req.MaxUploadBytes.Value;
            changed = true;
        }

        string tokenMode = (req.RequireToken ?? "").Trim().ToLowerInvariant();
        if (tokenMode is not ("" or "keep"))
        {
            next.RequireToken = tokenMode switch
            {
                "on" or "true" or "1" or "yes" => true,
                "off" or "false" or "0" or "no" => false,
                _ => throw ActionErrors.Precondition("访问令牌只能为 on / off（留空表示不更改）"),
            };
            changed = true;
        }
        if (req.ResetToken || (next.RequireToken && string.IsNullOrEmpty(next.Token)))
        {
            next.Token = ShareOptions.NewToken();
            changed = true;
        }

        string inboxDir = (req.InboxDir ?? "").Trim();
        if (inboxDir.Length > 0)
        {
            if (inboxDir is "默认" or "default" or "-")
            {
                next.InboxDir = "";
            }
            else
            {
                if (!Path.IsPathFullyQualified(inboxDir))
                    throw ActionErrors.Precondition("接收目录需为绝对路径（或填写「默认」返回 share/inbox）");
                string? error = ShareStore.CheckInboxDir(inboxDir);
                if (error != null) throw ActionErrors.Precondition("接收目录不可写：" + error);
                next.InboxDir = inboxDir;
            }
            changed = true;
        }

        if (changed) Apply(next);   // 全是「不改」时别重启服务、别重写设置
        return Status();
    }

    public static ShareSendReply SendFiles(IReadOnlyList<string>? paths, bool copy)
    {
        var list = (paths ?? Array.Empty<string>())
            .Select(p => (p ?? "").Trim())
            .Where(p => p.Length > 0)
            .ToList();
        if (list.Count == 0) throw ActionErrors.Precondition("没有需要发送的文件");

        var missing = list.Where(p => !File.Exists(p)).ToList();
        if (missing.Count > 0)
            throw ActionErrors.Precondition("文件不存在：" + string.Join("、", missing));

        var items = new List<ShareItemInfo>();
        ShareStore store = ShareStore.Default;
        foreach (string path in list)
        {
            if (!copy)
            {
                items.Add(ToInfo(store.AddPath(path)));
                continue;
            }

            // 发送副本：先复制进 share/files/，再按「自有文件」记进清单
            // （Copied = true，清条目时连副本一起删）。原地共享则只记原路径。
            store.EnsureLayout();
            string target = ShareStore.UniquePath(store.FilesDir, Path.GetFileName(path));
            File.Copy(path, target, overwrite: false);
            items.Add(ToInfo(store.AddPath(target, copied: true)));
        }

        return new ShareSendReply(true, null, items, items.Count);
    }

    public static ShareSendReply SendText(string? text, string? name)
    {
        if (string.IsNullOrEmpty(text)) throw ActionErrors.Precondition("待发送的文本为空");
        ShareItem item = ShareStore.Default.AddText(text, name);
        ShareItemInfo info = ToInfo(item);
        return new ShareSendReply(true, null, new[] { info }, 1);
    }

    public static ShareListReply List(string? side)
    {
        bool inbox = ParseInboxSide(side, defaultValue: false);

        if (inbox)
        {
            List<ShareInboxInfo> received = ShareStore.Default.Inbox()
                .Select(f => new ShareInboxInfo(f.Name, f.Size, f.Modified.ToString(TimeFormat), f.FromName, f.FromClientId))
                .ToList();
            return new ShareListReply(true, null, null, received, ShareStore.Default.InboxDir);
        }

        List<ShareItemInfo> items = ShareStore.Default.Items()
            .Select(ToInfo)
            .ToList();
        return new ShareListReply(true, null, items, null, ShareStore.Default.InboxDir);
    }

    public static ShareRemoveReply Remove(string? side, string? id, string? name)
    {
        bool inbox = ParseInboxSide(side, defaultValue: false);
        bool removed;
        if (inbox)
        {
            string file = (name ?? "").Trim();
            if (file.Length == 0) throw ActionErrors.Precondition("删除接收文件需填写文件名");
            removed = ShareStore.Default.RemoveInbox(file);
        }
        else
        {
            string key = (id ?? "").Trim();
            if (key.Length == 0) throw ActionErrors.Precondition("删除发送条目需填写 id");
            removed = ShareStore.Default.Remove(key);
        }
        return new ShareRemoveReply(true, null, removed);
    }

    /// <summary>
    /// 取消 / 清理一项传输：id 优先、名称次之；Active 取消、Interrupted 清理已传分片、
    /// Residual 重试删除残留文件；空参数为 precondition，找不到任务为 notFound。
    /// </summary>
    public static ShareCancelTransferReply CancelTransfer(string? id, string? name) =>
        CancelTransfer(id, name, ShareTransfers.Default);

    internal static ShareCancelTransferReply CancelTransfer(string? id, string? name, ShareTransferBoard board)
    {
        string idText = (id ?? "").Trim();
        string nameText = (name ?? "").Trim();
        if (idText.Length == 0 && nameText.Length == 0)
            throw ActionErrors.Precondition("取消传输需要填写任务 id 或名称");

        IReadOnlyList<ShareTransferSnapshot> tasks = board.Snapshot();
        ShareTransferSnapshot? task = null;
        if (idText.Length > 0)
        {
            task = tasks.FirstOrDefault(t => string.Equals(t.Id, idText, StringComparison.OrdinalIgnoreCase));
        }
        if (task == null && nameText.Length > 0)
        {
            List<ShareTransferSnapshot> named = tasks
                .Where(t => string.Equals(t.Name, nameText, StringComparison.OrdinalIgnoreCase))
                .ToList();
            task = named.FirstOrDefault(IsActionable) ?? named.FirstOrDefault();
        }
        if (task == null)
            throw ActionErrors.NotFound("没有找到传输任务：" + (idText.Length > 0 ? idText : nameText));

        bool accepted;
        string state;
        switch (task.State)
        {
            case ShareTransferState.Active:
                accepted = board.Cancel(task.Id);
                state = "cancelling";
                break;
            case ShareTransferState.Interrupted:
                accepted = board.CleanupInterruptedReceive(task.Id);
                state = "cleaning";
                break;
            case ShareTransferState.Residual:
                accepted = board.RetryResidualCleanup(task.Id);
                state = "cleaning";
                break;
            case ShareTransferState.Cancelling:
                accepted = false;
                state = "cancelling";
                break;
            case ShareTransferState.Cleaning:
                accepted = false;
                state = "cleaning";
                break;
            default:
                accepted = false;
                state = task.State.ToString().ToLowerInvariant();
                break;
        }

        return new ShareCancelTransferReply(true, null, false, accepted, task.Id, task.Name, state);
    }

    private static bool IsActionable(ShareTransferSnapshot task) =>
        task.State is ShareTransferState.Active or ShareTransferState.Interrupted or ShareTransferState.Residual;

    /// <summary>「分组」：空 = 默认那一组；仅接受 items（发送）/ inbox（接收）。</summary>
    private static bool ParseInboxSide(string? side, bool defaultValue)
    {
        string value = (side ?? "").Trim().ToLowerInvariant();
        if (value.Length == 0) return defaultValue;
        if (value == "inbox") return true;
        if (value == "items") return false;
        throw ActionErrors.Precondition("分组仅支持 items（发送）或 inbox（接收）");
    }

    private static ShareItemInfo ToInfo(ShareItem item) => new(
        item.Id, item.Name, item.Size,
        item.AddedAt.ToString(TimeFormat), item.Copied, item.Exists);

    private static IReadOnlyList<string> Urls(ShareOptions options)
    {
        IReadOnlyList<LanEndpoint> endpoints = ShareServer.Endpoints.Count > 0
            ? ShareServer.Endpoints
            : LanAddress.Candidates();
        string tokenPath = options.RequireToken ? "s/" + options.Token : "";
        return endpoints.Select(e => e.Url(options.Port) + tokenPath).ToList();
    }

    private static void Apply(ShareOptions next)
    {
        if (!ShareServer.Apply(next))
            throw ActionErrors.Precondition("共享服务启动失败：" + (ShareServer.LastError ?? "未知原因"));
        SettingsStore.Modify(file => file.Share = next);
    }
}
