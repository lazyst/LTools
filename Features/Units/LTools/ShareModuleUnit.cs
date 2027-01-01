using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Link;

namespace LTools.Features.Units.Tools;

/// <summary>
/// 局域网共享模块（<c>ltools.share</c>）：状态 / 启停 / 发送 / 清单 / 删除 / 等待 / 设置 / 取消传输；
/// 服务与窗口都在宿主，动作经 <c>share.*</c> 链路转发。
/// </summary>
public sealed class ShareModuleUnit : IStepUnit
{
    private static readonly ActionErrorKind[] BasicFailures =
    {
        ActionErrorKind.unknown, ActionErrorKind.precondition,
    };

    private static readonly ActionErrorKind[] TimeoutFailures =
    {
        ActionErrorKind.unknown, ActionErrorKind.precondition, ActionErrorKind.timeout,
    };

    private static readonly ActionErrorKind[] NotFoundFailures =
    {
        ActionErrorKind.unknown, ActionErrorKind.precondition, ActionErrorKind.notFound,
    };

    private static OperationSpec Op(string key, string label, string[] inputs, string[] outputs,
        UnitKind kind, ActionErrorKind[] failures, bool probeable, string[] keywords, string description,
        string example) => new(
        key, label, inputs, outputs, kind, false, failures, probeable, keywords, description, example);

    private static readonly string[] StatusOutputs =
    {
        "running", "port", "urls", "url", "inboxDir", "inbound", "maxUploadBytes", "requireToken",
        "token", "items", "inbox", "lastError", "value",
    };
    private static readonly string[] RunningOutputs = { "running", "port", "urls", "url" };
    private static readonly string[] SendOutputs = { "list", "count", "text" };
    private static readonly string[] ListOutputs = { "list", "count", "text", "inboxDir", "value" };
    private static readonly string[] ConfigureOutputs =
    {
        "running", "port", "urls", "inbound", "maxUploadBytes", "requireToken", "token", "inboxDir",
    };

    public UnitSpec Spec { get; } = new()
    {
        Key = "ltools.share",
        Name = "局域网共享",
        Category = "LTools 功能",
        Icon = "globe",
        Description = "局域网共享：状态 / 启停 / 发文件 / 发文字 / 清单 / 删除 / 等待接收 / 设置 / 取消传输；" +
                      "服务与窗口都在宿主，未连接宿主为 precondition；" +
                      "configure：maxUploadBytes：-1 = 不改、0 = 不限、正数 = 字节；端口 0 / keep 不改",
        Kind = UnitKind.action,
        DefaultOperation = "status",
        Operations = new[]
        {
            Op("status", "共享状态", Array.Empty<string>(), StatusOutputs,
                UnitKind.pure, BasicFailures, false,
                new[] { "共享状态", "share status", "status" },
                "查看局域网共享的运行状态、端口、访问地址、接收目录、接收方式、清单数量与单文件上限；" +
                "令牌脱敏（token 与地址里的令牌只保留首尾，不能用来还原完整令牌）；只读，不参与只读 probe",
                "{\"name\":\"查看共享状态\",\"steps\":[{\"unit\":\"ltools.share\",\"in\":{\"operation\":\"status\"}}]}"),
            Op("start", "启动共享", Array.Empty<string>(), RunningOutputs,
                UnitKind.action, BasicFailures, false,
                new[] { "启动共享", "开共享", "share start" },
                "启动局域网共享服务；运行状态写入设置，重启后按此恢复；启动失败为 precondition 并保留旧配置",
                "{\"name\":\"启动共享\",\"steps\":[{\"unit\":\"ltools.share\",\"in\":{\"operation\":\"start\"}}]}"),
            Op("stop", "停止共享", Array.Empty<string>(), RunningOutputs,
                UnitKind.action, BasicFailures, false,
                new[] { "停止共享", "关共享", "share stop" },
                "停止局域网共享服务；运行状态写入设置，重启后按此保持关闭",
                "{\"name\":\"停止共享\",\"steps\":[{\"unit\":\"ltools.share\",\"in\":{\"operation\":\"stop\"}}]}"),
            Op("sendFiles", "共享发文件", new[] { "paths", "copy" }, SendOutputs,
                UnitKind.action, BasicFailures, false,
                new[] { "共享发文件", "share sendFiles", "发送文件" },
                "将一个或多个文件加入「发送」清单（连接端可通过浏览器下载）；文件不存在为 precondition",
                "{\"name\":\"把文件加入共享\",\"steps\":[{\"unit\":\"ltools.share\",\"in\":{\"operation\":\"sendFiles\",\"paths\":[\"files/report.pdf\"]}}]}"),
            Op("sendText", "共享发文字", new[] { "text", "name" }, SendOutputs,
                UnitKind.action, BasicFailures, false,
                new[] { "共享发文字", "share sendText", "发送文字" },
                "将一段文本加入「发送」清单（连接端可通过浏览器查看 / 复制）；发送链接也用它",
                "{\"name\":\"把文本加入共享\",\"steps\":[{\"unit\":\"ltools.share\",\"in\":{\"operation\":\"sendText\",\"text\":\"处理完成\"}}]}"),
            Op("list", "共享清单", new[] { "side" }, ListOutputs,
                UnitKind.pure, BasicFailures, false,
                new[] { "共享清单", "share list", "列出共享" },
                "列出「发送」或「接收」的共享内容（名称、大小、时间、id）；只读，不参与只读 probe",
                "{\"name\":\"列出共享清单\",\"steps\":[{\"unit\":\"ltools.share\",\"in\":{\"operation\":\"list\",\"side\":\"items\"}}]}"),
            Op("remove", "删除共享条目", new[] { "side", "id", "name" }, new[] { "removed" },
                UnitKind.action, BasicFailures, false,
                new[] { "删除共享条目", "share remove", "移出共享" },
                "从共享清单删除条目：发送的按 id 移出清单；接收的按文件名删除文件；没找到时 removed = false，不是失败",
                "{\"name\":\"移除一条共享\",\"steps\":[{\"unit\":\"ltools.share\",\"in\":{\"operation\":\"remove\",\"side\":\"items\",\"id\":\"abcd1234\"}}]}"),
            Op("waitIncoming", "等共享文件", new[] { "keyword", "timeoutMs", "intervalMs" },
                new[] { "done", "name", "path", "size", "time" },
                UnitKind.action, TimeoutFailures, false,
                new[] { "等共享文件", "share waitIncoming", "等待接收" },
                "等待连接端通过共享发来新文件（只检查本步骤开始后新出现的接收条目）；" +
                "超时返回 done = false，不中断动作；轮询走 ctx.Wait，停止热键可停止",
                "{\"name\":\"等对方发来文件\",\"steps\":[{\"unit\":\"ltools.share\",\"in\":{\"operation\":\"waitIncoming\",\"timeoutMs\":60000}}]}"),
            Op("configure", "共享设置", new[] { "inbound", "port", "maxUploadBytes", "requireToken", "inboxDir", "resetToken" },
                ConfigureOutputs, UnitKind.action, BasicFailures, false,
                new[] { "共享设置", "share configure", "修改共享配置" },
                "修改接收方式 / 端口 / 单文件上限 / 访问令牌 / 接收目录；" +
                "maxUploadBytes：-1 = 不改、0 = 不限、正数 = 字节；端口 0 / keep 不改；非法值在落盘前拒绝",
                "{\"name\":\"让共享接收前确认\",\"steps\":[{\"unit\":\"ltools.share\",\"in\":{\"operation\":\"configure\",\"inbound\":\"confirm\"}}]}"),
            Op("cancelTransfer", "取消传输", new[] { "id", "name" }, new[] { "accepted", "id", "name", "state" },
                UnitKind.action, NotFoundFailures, false,
                new[] { "取消传输", "share cancelTransfer", "清理残留", "清理已传分片" },
                "取消或清理一项共享传输：id 优先、名称次之；活跃任务请求取消、待续传（Interrupted）清理已传分片、" +
                "残留（Residual）重试删除残留文件；id 与名称都空为 precondition，找不到任务为 notFound",
                "{\"name\":\"取消一项共享传输\",\"steps\":[{\"unit\":\"ltools.share\",\"in\":{\"operation\":\"cancelTransfer\",\"id\":\"rx:demo\"}}]}"),
        },
        Inputs = new[]
        {
            new InputSpec("side", "分组", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("items"), Options: new[] { "items", "inbox" },
                Labels: new Dictionary<string, string> { ["items"] = "发送", ["inbox"] = "接收" }),
            new InputSpec("paths", "文件", ValueKind.list, Required: true,
                Pickers: PickerKind.variable | PickerKind.file | PickerKind.clear,
                Description: "一个或多个文件路径；也可以是一个列表变量"),
            new InputSpec("copy", "发送副本", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(false),
                Description: "选中 = 将文件复制进 share/files/ 后共享；未选中 = 原地共享（原文件删除后失效）"),
            new InputSpec("text", "文本", ValueKind.text, InputEditor.multiline, Required: true),
            new InputSpec("name", "文件名 / 名称", ValueKind.text,
                Description: "sendText：留空 = 「文字 时间.txt」；remove：接收文件名；cancelTransfer：任务名称",
                SpecialValues: SpecialValueList.Of(("自动命名 / 无需填写", "", null))),
            new InputSpec("id", "任务 id", ValueKind.text,
                Description: "remove：发送条目 id（shareList / shareSendFiles 的输出）；cancelTransfer：任务 id（优先于名称）",
                SpecialValues: SpecialValueList.Of(("接收 / 按名称匹配时无需填写", "", null))),
            new InputSpec("keyword", "文件名包含", ValueKind.text,
                Description: "留空时匹配任何新文件",
                SpecialValues: SpecialValueList.Of(("任何新文件", "", null))),
            new InputSpec("timeoutMs", "最长等待毫秒", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(60_000),
                Description: "0 = 使用默认 60 秒；-1 = 持续等待（按停止热键结束）"),
            new InputSpec("intervalMs", "轮询间隔毫秒", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(500), Advanced: true),
            new InputSpec("inbound", "接收方式", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("keep"), Options: new[] { "keep", "allow", "confirm", "block" },
                Labels: new Dictionary<string, string>
                {
                    ["keep"] = "不更改",
                    ["allow"] = "自动接收",
                    ["confirm"] = "需要确认",
                    ["block"] = "不接受",
                }),
            new InputSpec("port", "端口", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(0), Description: "0 表示不更改；有效范围 1024–65535"),
            new InputSpec("maxUploadBytes", "单文件上限（字节）", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(-1), Description: "-1 = 不改；0 = 不限；正数 = 字节上限（默认 4 GiB）"),
            new InputSpec("requireToken", "访问令牌", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("keep"), Options: new[] { "keep", "on", "off" },
                Labels: new Dictionary<string, string> { ["keep"] = "不更改", ["on"] = "需要", ["off"] = "不需要" }),
            new InputSpec("inboxDir", "接收目录", ValueKind.text,
                Description: "绝对路径；留空表示不更改；填写「默认」返回 share/inbox",
                Pickers: PickerKind.variable | PickerKind.folder | PickerKind.clear,
                SpecialValues: SpecialValueList.Of(("不更改", "", null), ("默认目录", "默认", null))),
            new InputSpec("resetToken", "重置令牌", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(false)),
        },
        Outputs = new[]
        {
            new OutputSpec("running", "共享中", ValueKind.@bool),
            new OutputSpec("port", "端口", ValueKind.number),
            new OutputSpec("urls", "访问地址", ValueKind.list, Description: "所有网卡的地址（status 里令牌已打码）"),
            new OutputSpec("url", "主地址", ValueKind.text),
            new OutputSpec("inboxDir", "接收目录", ValueKind.text),
            new OutputSpec("inbound", "接收方式", ValueKind.text, Description: "allow / confirm / block"),
            new OutputSpec("maxUploadBytes", "单文件上限（字节）", ValueKind.number, Description: "0 = 不限；默认 4294967296（4 GiB）"),
            new OutputSpec("requireToken", "需要令牌", ValueKind.@bool),
            new OutputSpec("token", "令牌", ValueKind.text, Description: "status 只返回打码后的令牌；完整令牌仅在 configure 等写操作返回"),
            new OutputSpec("items", "发送", ValueKind.number),
            new OutputSpec("inbox", "接收", ValueKind.number),
            new OutputSpec("lastError", "上次错误", ValueKind.text),
            new OutputSpec("list", "清单 / 条目", ValueKind.list,
                Description: "发送每项 { id, name, size, time, copied, exists }；接收每项 { name, size, time, from, fromClientId }"),
            new OutputSpec("count", "数量", ValueKind.number),
            new OutputSpec("text", "名单 / 清单文本", ValueKind.text, Description: "每行一个名称，方便提示"),
            new OutputSpec("value", "完整结果", ValueKind.@object),
            new OutputSpec("removed", "已删除", ValueKind.@bool),
            new OutputSpec("done", "已完成", ValueKind.@bool, Description: "等共享文件：超时为 false，不中断动作"),
            new OutputSpec("name", "文件名 / 名称", ValueKind.text),
            new OutputSpec("path", "文件", ValueKind.text),
            new OutputSpec("size", "大小", ValueKind.number),
            new OutputSpec("time", "时间", ValueKind.text),
            new OutputSpec("accepted", "已受理", ValueKind.@bool, Description: "取消传输：任务是否进入取消 / 清理流程"),
            new OutputSpec("id", "任务 id", ValueKind.text),
            new OutputSpec("state", "任务状态", ValueKind.text,
                Description: "取消传输后的状态：cancelling（取消中）/ cleaning（清理分片 / 删除残留中）"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string raw = args.Text("operation").Trim();
        string op = raw.Length == 0 ? Spec.DefaultOperation ?? "" : Spec.Operation(raw)?.Key ?? raw;
        switch (op)
        {
            case "status": ExecuteStatus(ctx); break;
            case "start": ExecuteSetRunning(ctx, true); break;
            case "stop": ExecuteSetRunning(ctx, false); break;
            case "sendFiles": ExecuteSendFiles(ctx, args); break;
            case "sendText": ExecuteSendText(ctx, args); break;
            case "list": ExecuteList(ctx, args); break;
            case "remove": ExecuteRemove(ctx, args); break;
            case "waitIncoming": ExecuteWaitIncoming(ctx, args); break;
            case "configure": ExecuteConfigure(ctx, args); break;
            case "cancelTransfer": ExecuteCancelTransfer(ctx, args); break;
            default: throw new ActionException($"未知共享操作：{raw}");
        }
    }

    /// <summary>status 输出前脱敏：令牌与访问地址里的令牌都只保留首尾（知识卡 / probe / 回执不暴露完整令牌）。</summary>
    internal static ShareStatusReply RedactStatus(ShareStatusReply status)
    {
        string token = (status.Token ?? "").Trim();
        string masked = TokenUtil.Mask(token);
        IReadOnlyList<string> source = status.Urls ?? Array.Empty<string>();
        var urls = new List<string>(source.Count);
        foreach (string url in source)
            urls.Add(token.Length == 0 || string.IsNullOrEmpty(url)
                ? url
                : url.Replace(token, masked, StringComparison.OrdinalIgnoreCase));
        return status with { Token = masked, Urls = urls };
    }

    private static void ExecuteStatus(StepContext ctx)
    {
        ShareStatusReply s = RedactStatus(ShareBridge.Status(ctx.Token));
        IReadOnlyList<string> urls = s.Urls ?? Array.Empty<string>();
        Value urlsValue = Value.FromList(urls.Select(Value.FromText));
        Value urlValue = Value.FromText(urls.FirstOrDefault() ?? "");
        Value tokenValue = Value.FromText(s.Token ?? "");

        ctx.SetOutput("running", Value.FromBool(s.Running));
        ctx.SetOutput("port", Value.FromNumber(s.Port));
        ctx.SetOutput("urls", urlsValue);
        ctx.SetOutput("url", urlValue);
        ctx.SetOutput("inboxDir", Value.FromText(s.InboxDir));
        ctx.SetOutput("inbound", Value.FromText(s.Inbound));
        ctx.SetOutput("maxUploadBytes", Value.FromNumber(s.MaxUploadBytes));
        ctx.SetOutput("requireToken", Value.FromBool(s.RequireToken));
        ctx.SetOutput("token", tokenValue);
        ctx.SetOutput("items", Value.FromNumber(s.Items));
        ctx.SetOutput("inbox", Value.FromNumber(s.Inbox));
        ctx.SetOutput("lastError", Value.FromText(s.LastError ?? ""));
        ctx.SetOutput("value", Value.Object(
            ("running", Value.FromBool(s.Running)),
            ("port", Value.FromNumber(s.Port)),
            ("urls", urlsValue),
            ("url", urlValue),
            ("inboxDir", Value.FromText(s.InboxDir)),
            ("inbound", Value.FromText(s.Inbound)),
            ("maxUploadBytes", Value.FromNumber(s.MaxUploadBytes)),
            ("requireToken", Value.FromBool(s.RequireToken)),
            ("token", tokenValue),
            ("items", Value.FromNumber(s.Items)),
            ("inbox", Value.FromNumber(s.Inbox)),
            ("lastError", Value.FromText(s.LastError ?? ""))));
    }

    private static void WriteRunning(StepContext ctx, ShareStatusReply s)
    {
        IReadOnlyList<string> urls = s.Urls ?? Array.Empty<string>();
        ctx.SetOutput("running", Value.FromBool(s.Running));
        ctx.SetOutput("port", Value.FromNumber(s.Port));
        ctx.SetOutput("urls", Value.FromList(urls.Select(Value.FromText)));
        ctx.SetOutput("url", Value.FromText(urls.FirstOrDefault() ?? ""));
    }

    private static void ExecuteSetRunning(StepContext ctx, bool running)
    {
        ShareStatusReply s = ShareBridge.SetRunning(running, ctx.Token);
        WriteRunning(ctx, s);
    }

    private static void ExecuteSendFiles(StepContext ctx, StepArgs args)
    {
        string[] paths = args.List("paths").Select(v => v.AsText()).Where(p => p.Trim().Length > 0).ToArray();
        ShareSendReply reply = ShareBridge.SendFiles(
            new ShareSendFilesRequest(paths, args.Bool("copy")), ctx.Token);
        ShareUnitOutput.WriteItems(ctx, reply.Items ?? Array.Empty<ShareItemInfo>(), reply.Count);
    }

    private static void ExecuteSendText(StepContext ctx, StepArgs args)
    {
        ShareSendReply reply = ShareBridge.SendText(
            new ShareSendTextRequest(args.Text("text"), args.Text("name")), ctx.Token);
        IReadOnlyList<ShareItemInfo> items = reply.Items ?? Array.Empty<ShareItemInfo>();
        ShareUnitOutput.WriteItems(ctx, items, reply.Count);
    }

    private static void ExecuteList(StepContext ctx, StepArgs args)
    {
        bool inbox = string.Equals(args.Text("side").Trim(), "inbox", StringComparison.OrdinalIgnoreCase);
        ShareListReply reply = ShareBridge.List(inbox, ctx.Token);

        if (inbox)
        {
            IReadOnlyList<ShareInboxInfo> rows = reply.Inbox ?? Array.Empty<ShareInboxInfo>();
            Value list = Value.FromList(rows.Select(row => Value.Object(
                ("name", Value.FromText(row.Name)),
                ("size", Value.FromNumber(row.Size)),
                ("time", Value.FromText(row.Time)),
                ("from", Value.FromText(row.FromName)),
                ("fromClientId", Value.FromText(row.FromClientId)))));
            Value text = Value.FromText(string.Join("\n", rows.Select(r => r.Name)));
            Value dir = Value.FromText(reply.InboxDir ?? "");
            ctx.SetOutput("list", list);
            ctx.SetOutput("count", Value.FromNumber(rows.Count));
            ctx.SetOutput("text", text);
            ctx.SetOutput("inboxDir", dir);
            ctx.SetOutput("value", Value.Object(
                ("list", list), ("count", Value.FromNumber(rows.Count)), ("text", text), ("inboxDir", dir)));
            return;
        }

        IReadOnlyList<ShareItemInfo> items = reply.Items ?? Array.Empty<ShareItemInfo>();
        ShareUnitOutput.WriteList(ctx, items, reply.InboxDir ?? "");
    }

    private static void ExecuteRemove(StepContext ctx, StepArgs args)
    {
        ShareRemoveReply reply = ShareBridge.Remove(
            new ShareRemoveRequest(args.Text("side"), args.Text("id"), args.Text("name")), ctx.Token);
        ctx.SetOutput("removed", Value.FromBool(reply.Removed));
    }

    private static void ExecuteWaitIncoming(StepContext ctx, StepArgs args)
    {
        string keyword = args.Text("keyword").Trim();
        int timeout = (int)Math.Clamp(args.Number("timeoutMs"), -1, 24 * 3600 * 1000);
        if (timeout == 0) timeout = 60_000;
        int interval = (int)Math.Clamp(args.Number("intervalMs"), 100, 5_000);

        ShareListReply start = ShareBridge.List(true, ctx.Token);
        var known = new HashSet<string>(
            (start.Inbox ?? Array.Empty<ShareInboxInfo>()).Select(f => f.Name), StringComparer.OrdinalIgnoreCase);
        string inboxDir = start.InboxDir ?? "";

        long deadline = timeout < 0 ? long.MaxValue : Environment.TickCount64 + timeout;
        while (true)
        {
            ShareListReply reply = ShareBridge.List(true, ctx.Token);
            inboxDir = reply.InboxDir ?? inboxDir;
            ShareInboxInfo? hit = (reply.Inbox ?? Array.Empty<ShareInboxInfo>())
                .FirstOrDefault(f => !known.Contains(f.Name) &&
                    (keyword.Length == 0 || f.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase)));
            if (hit != null)
            {
                ctx.SetOutput("done", Value.FromBool(true));
                ctx.SetOutput("name", Value.FromText(hit.Name));
                ctx.SetOutput("path", Value.FromText(Path.Combine(inboxDir, hit.Name)));
                ctx.SetOutput("size", Value.FromNumber(hit.Size));
                ctx.SetOutput("time", Value.FromText(hit.Time));
                return;
            }

            if (Environment.TickCount64 >= deadline)
            {
                WriteNoIncoming(ctx);
                return;
            }

            long remaining = timeout < 0 ? int.MaxValue : deadline - Environment.TickCount64;
            if (remaining <= 0)
            {
                WriteNoIncoming(ctx);
                return;
            }

            if (!ctx.Wait((int)Math.Min(interval, remaining)))
                throw new ActionAbortedException("已停止", userCancelled: true);
        }
    }

    private static void WriteNoIncoming(StepContext ctx)
    {
        ctx.SetOutput("done", Value.FromBool(false));
        ctx.SetOutput("name", Value.FromText(""));
        ctx.SetOutput("path", Value.FromText(""));
        ctx.SetOutput("size", Value.FromNumber(0));
        ctx.SetOutput("time", Value.FromText(""));
    }

    private static void ExecuteConfigure(StepContext ctx, StepArgs args)
    {
        double rawBytes = args.Number("maxUploadBytes");
        long maxUploadBytes;
        if (double.IsNaN(rawBytes) || rawBytes < -1 || rawBytes > long.MaxValue)
            throw ActionErrors.Precondition("单文件上限需为 -1（不更改）、0（不限）或正数字节数");
        maxUploadBytes = rawBytes < 0 ? -1L : (long)Math.Round(rawBytes);

        var request = new ShareConfigureRequest(
            args.Text("inbound"),
            (int)Math.Round(args.Number("port")),
            maxUploadBytes,
            args.Text("requireToken"),
            args.Text("inboxDir"),
            args.Bool("resetToken"));

        ShareStatusReply s = ShareBridge.Configure(request, ctx.Token);
        WriteRunning(ctx, s);
        ctx.SetOutput("inbound", Value.FromText(s.Inbound));
        ctx.SetOutput("maxUploadBytes", Value.FromNumber(s.MaxUploadBytes));
        ctx.SetOutput("requireToken", Value.FromBool(s.RequireToken));
        ctx.SetOutput("token", Value.FromText(s.Token ?? ""));
        ctx.SetOutput("inboxDir", Value.FromText(s.InboxDir));
    }

    private static void ExecuteCancelTransfer(StepContext ctx, StepArgs args)
    {
        string id = args.Text("id").Trim();
        string name = args.Text("name").Trim();
        if (id.Length == 0 && name.Length == 0)
            throw ActionErrors.Precondition("取消传输需要填写任务 id 或名称");

        ShareCancelTransferReply reply = ShareBridge.CancelTransfer(
            new ShareCancelTransferRequest(id, name), ctx.Token);
        if (reply.NotFound)
            throw ActionErrors.NotFound(reply.Error ?? "没有找到传输任务");
        if (!reply.Ok)
            throw new ActionException(reply.Error ?? "共享操作失败");

        ctx.SetOutput("accepted", Value.FromBool(reply.Accepted));
        ctx.SetOutput("id", Value.FromText(reply.Id ?? ""));
        ctx.SetOutput("name", Value.FromText(reply.Name ?? ""));
        ctx.SetOutput("state", Value.FromText(reply.State ?? ""));
    }
}

/// <summary>共享条目输出的小工具（发送 / 清单共用一份）。</summary>
internal static class ShareUnitOutput
{
    public static Value ItemsValue(IReadOnlyList<ShareItemInfo> items) =>
        Value.FromList(items.Select(item => Value.Object(
            ("id", Value.FromText(item.Id)),
            ("name", Value.FromText(item.Name)),
            ("size", Value.FromNumber(item.Size)),
            ("time", Value.FromText(item.Time)),
            ("copied", Value.FromBool(item.Copied)),
            ("exists", Value.FromBool(item.Exists)))));

    public static void WriteItems(StepContext ctx, IReadOnlyList<ShareItemInfo> items, int count)
    {
        ctx.SetOutput("list", ItemsValue(items));
        ctx.SetOutput("count", Value.FromNumber(count));
        ctx.SetOutput("text", Value.FromText(string.Join("\n", items.Select(i => i.Name))));
    }

    public static void WriteList(StepContext ctx, IReadOnlyList<ShareItemInfo> items, string inboxDir)
    {
        Value list = ItemsValue(items);
        Value count = Value.FromNumber(items.Count);
        Value text = Value.FromText(string.Join("\n", items.Select(i => i.Name)));
        Value dir = Value.FromText(inboxDir);
        ctx.SetOutput("list", list);
        ctx.SetOutput("count", count);
        ctx.SetOutput("text", text);
        ctx.SetOutput("inboxDir", dir);
        ctx.SetOutput("value", Value.Object(("list", list), ("count", count), ("text", text), ("inboxDir", dir)));
    }
}
