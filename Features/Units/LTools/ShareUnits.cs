using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LTools.Core.Actions;
using LTools.Core.Link;

namespace LTools.Features.Units.Tools;

/// <summary>共享状态与访问地址（只读）。</summary>
public sealed class ShareStatusUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "ltools.shareStatus",
        Name = "共享状态",
        Category = "LTools 功能",
        Icon = "globe",
        Description = "局域网共享的运行状态、端口、带令牌的访问地址、接收目录与清单数量",
        Kind = UnitKind.pure,
        Inputs = Array.Empty<InputSpec>(),
        Outputs = new[]
        {
            new OutputSpec("running", "共享中", ValueKind.@bool),
            new OutputSpec("port", "端口", ValueKind.number),
            new OutputSpec("urls", "访问地址", ValueKind.list, Description: "所有网卡的地址（带令牌时含 /s/<令牌>）"),
            new OutputSpec("url", "主地址", ValueKind.text),
            new OutputSpec("inboxDir", "接收目录", ValueKind.text),
            new OutputSpec("inbound", "接收方式", ValueKind.text, Description: "allow / confirm / block"),
            new OutputSpec("maxUploadBytes", "单文件上限（字节）", ValueKind.number, Description: "0 = 不限；默认 4294967296（4 GiB）"),
            new OutputSpec("requireToken", "需要令牌", ValueKind.@bool),
            new OutputSpec("token", "令牌", ValueKind.text),
            new OutputSpec("items", "发送", ValueKind.number),
            new OutputSpec("inbox", "接收", ValueKind.number),
            new OutputSpec("lastError", "上次错误", ValueKind.text),
            new OutputSpec("value", "完整结果", ValueKind.@object),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        ShareStatusReply s = ShareBridge.Status(ctx.Token);
        IReadOnlyList<string> urls = s.Urls ?? Array.Empty<string>();
        Value urlsValue = Value.FromList(urls.Select(Value.FromText));

        ctx.SetOutput("running", Value.FromBool(s.Running));
        ctx.SetOutput("port", Value.FromNumber(s.Port));
        ctx.SetOutput("urls", urlsValue);
        ctx.SetOutput("url", Value.FromText(urls.FirstOrDefault() ?? ""));
        ctx.SetOutput("inboxDir", Value.FromText(s.InboxDir));
        ctx.SetOutput("inbound", Value.FromText(s.Inbound));
        ctx.SetOutput("maxUploadBytes", Value.FromNumber(s.MaxUploadBytes));
        ctx.SetOutput("requireToken", Value.FromBool(s.RequireToken));
        ctx.SetOutput("token", Value.FromText(s.Token ?? ""));
        ctx.SetOutput("items", Value.FromNumber(s.Items));
        ctx.SetOutput("inbox", Value.FromNumber(s.Inbox));
        ctx.SetOutput("lastError", Value.FromText(s.LastError ?? ""));
        ctx.SetOutput("value", Value.Object(
            ("running", Value.FromBool(s.Running)),
            ("port", Value.FromNumber(s.Port)),
            ("urls", urlsValue),
            ("url", Value.FromText(urls.FirstOrDefault() ?? "")),
            ("inboxDir", Value.FromText(s.InboxDir)),
            ("inbound", Value.FromText(s.Inbound)),
            ("maxUploadBytes", Value.FromNumber(s.MaxUploadBytes)),
            ("requireToken", Value.FromBool(s.RequireToken)),
            ("token", Value.FromText(s.Token ?? "")),
            ("items", Value.FromNumber(s.Items)),
            ("inbox", Value.FromNumber(s.Inbox)),
            ("lastError", Value.FromText(s.LastError ?? ""))));
    }
}

/// <summary>开 / 关共享服务（记进设置，重启后按它恢复）。</summary>
public sealed class ShareToggleUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "ltools.shareToggle",
        Name = "开 / 关共享",
        Category = "LTools 功能",
        Icon = "power",
        Description = "启动或停止局域网共享；运行状态写入设置，重启后按此恢复",
        Inputs = new[]
        {
            new InputSpec("mode", "操作", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("toggle"), Options: new[] { "toggle", "on", "off" },
                Labels: new Dictionary<string, string> { ["toggle"] = "切换", ["on"] = "启动", ["off"] = "停止" }),
        },
        Outputs = new[]
        {
            new OutputSpec("running", "共享中", ValueKind.@bool),
            new OutputSpec("port", "端口", ValueKind.number),
            new OutputSpec("urls", "访问地址", ValueKind.list),
            new OutputSpec("url", "主地址", ValueKind.text),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        ShareStatusReply before = ShareBridge.Status(ctx.Token);
        string mode = args.Text("mode").Trim().ToLowerInvariant();
        bool on = mode switch
        {
            "on" => true,
            "off" => false,
            "" or "toggle" => !before.Running,
            _ => throw ActionErrors.Precondition("操作仅支持 toggle / on / off"),
        };
        ShareStatusReply s = ShareBridge.SetRunning(on, ctx.Token);
        IReadOnlyList<string> urls = s.Urls ?? Array.Empty<string>();
        ctx.SetOutput("running", Value.FromBool(s.Running));
        ctx.SetOutput("port", Value.FromNumber(s.Port));
        ctx.SetOutput("urls", Value.FromList(urls.Select(Value.FromText)));
        ctx.SetOutput("url", Value.FromText(urls.FirstOrDefault() ?? ""));
    }
}

/// <summary>把一个或多个文件加入「已发出」清单。</summary>
public sealed class ShareSendFilesUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "ltools.shareSendFiles",
        Name = "共享发文件",
        Category = "LTools 功能",
        Icon = "upload",
        Description = "将一个或多个文件加入「发送」清单（连接端可通过浏览器下载）；文件不存在时该步骤失败",
        Inputs = new[]
        {
            new InputSpec("paths", "文件", ValueKind.list, Required: true,
                Pickers: PickerKind.variable | PickerKind.file | PickerKind.clear,
                Description: "一个或多个文件路径；也可以是一个列表变量"),
            new InputSpec("copy", "发送副本", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(false),
                Description: "选中 = 将文件复制进 share/files/ 后共享；未选中 = 原地共享（原文件删除后失效）"),
        },
        Outputs = new[]
        {
            new OutputSpec("list", "条目", ValueKind.list, Description: "每项 { id, name, size, time, exists }"),
            new OutputSpec("count", "数量", ValueKind.number),
            new OutputSpec("text", "清单文本", ValueKind.text, Description: "每行一个名称，方便提示"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string[] paths = args.List("paths").Select(v => v.AsText()).Where(p => p.Trim().Length > 0).ToArray();
        ShareSendReply reply = ShareBridge.SendFiles(
            new ShareSendFilesRequest(paths, args.Bool("copy")), ctx.Token);
        ShareUnitOutput.WriteItems(ctx, reply.Items ?? Array.Empty<ShareItemInfo>(), reply.Count);
    }
}

/// <summary>把一段文字加入「已发出」清单。</summary>
public sealed class ShareSendTextUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "ltools.shareSendText",
        Name = "共享发文字",
        Category = "LTools 功能",
        Icon = "send",
        Description = "将一段文本加入「发送」清单（连接端可通过浏览器查看 / 复制）",
        Inputs = new[]
        {
            new InputSpec("text", "文本", ValueKind.text, InputEditor.multiline, Required: true),
            new InputSpec("name", "文件名", ValueKind.text,
                Description: "留空 = 「文字 时间.txt」",
                SpecialValues: SpecialValueList.Of(("自动命名", "", null))),
        },
        Outputs = new[]
        {
            new OutputSpec("list", "条目", ValueKind.list),
            new OutputSpec("count", "数量", ValueKind.number),
            new OutputSpec("text", "名称", ValueKind.text),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        ShareSendReply reply = ShareBridge.SendText(
            new ShareSendTextRequest(args.Text("text"), args.Text("name")), ctx.Token);
        IReadOnlyList<ShareItemInfo> items = reply.Items ?? Array.Empty<ShareItemInfo>();
        ShareUnitOutput.WriteItems(ctx, items, reply.Count);
    }
}

/// <summary>列出「发送」或「接收」的共享清单（只读）。</summary>
public sealed class ShareListUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "ltools.shareList",
        Name = "共享清单",
        Category = "LTools 功能",
        Icon = "list",
        Description = "列出「发送」或「接收」的共享内容（名称、大小、时间、id）",
        Kind = UnitKind.pure,
        Inputs = new[]
        {
            new InputSpec("side", "分组", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("items"), Options: new[] { "items", "inbox" },
                Labels: new Dictionary<string, string> { ["items"] = "发送", ["inbox"] = "接收" }),
        },
        Outputs = new[]
        {
            new OutputSpec("list", "清单", ValueKind.list,
                Description: "发送的每项 { id, name, size, time, copied, exists }；接收的每项 { name, size, time }"),
            new OutputSpec("count", "数量", ValueKind.number),
            new OutputSpec("text", "名单", ValueKind.text, Description: "每行一个名称"),
            new OutputSpec("inboxDir", "接收目录", ValueKind.text),
            new OutputSpec("value", "完整结果", ValueKind.@object),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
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
            ctx.SetOutput("list", list);
            ctx.SetOutput("count", Value.FromNumber(rows.Count));
            ctx.SetOutput("text", Value.FromText(string.Join("\n", rows.Select(r => r.Name))));
            ctx.SetOutput("inboxDir", Value.FromText(reply.InboxDir ?? ""));
            ctx.SetOutput("value", Value.Object(
                ("list", list), ("count", Value.FromNumber(rows.Count)),
                ("text", Value.FromText(string.Join("\n", rows.Select(r => r.Name)))),
                ("inboxDir", Value.FromText(reply.InboxDir ?? ""))));
            return;
        }

        IReadOnlyList<ShareItemInfo> items = reply.Items ?? Array.Empty<ShareItemInfo>();
        Value itemsValue = ShareUnitOutput.ItemsValue(items);
        ctx.SetOutput("list", itemsValue);
        ctx.SetOutput("count", Value.FromNumber(items.Count));
        ctx.SetOutput("text", Value.FromText(string.Join("\n", items.Select(i => i.Name))));
        ctx.SetOutput("inboxDir", Value.FromText(reply.InboxDir ?? ""));
        ctx.SetOutput("value", Value.Object(
            ("list", itemsValue), ("count", Value.FromNumber(items.Count)),
            ("text", Value.FromText(string.Join("\n", items.Select(i => i.Name)))),
            ("inboxDir", Value.FromText(reply.InboxDir ?? ""))));
    }
}

/// <summary>从共享清单里删一条（发送的按 id，接收的按文件名）。</summary>
public sealed class ShareRemoveUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "ltools.shareRemove",
        Name = "删除共享条目",
        Category = "LTools 功能",
        Icon = "delete",
        Description = "从共享清单删除条目（发送的按 id 移出清单；接收的按文件名删除文件）",
        Inputs = new[]
        {
            new InputSpec("side", "分组", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("items"), Options: new[] { "items", "inbox" },
                Labels: new Dictionary<string, string> { ["items"] = "发送", ["inbox"] = "接收" }),
            new InputSpec("id", "条目 id", ValueKind.text,
                Description: "「发送」使用（shareList / shareSendFiles 的输出）",
                SpecialValues: SpecialValueList.Of(("接收无需填写", "", null))),
            new InputSpec("name", "文件名", ValueKind.text,
                Description: "「接收」使用；填写 shareList 里的名称",
                SpecialValues: SpecialValueList.Of(("发送无需填写", "", null))),
        },
        Outputs = new[]
        {
            new OutputSpec("removed", "已删除", ValueKind.@bool),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        ShareRemoveReply reply = ShareBridge.Remove(
            new ShareRemoveRequest(args.Text("side"), args.Text("id"), args.Text("name")), ctx.Token);
        ctx.SetOutput("removed", Value.FromBool(reply.Removed));
    }
}

/// <summary>等对方发来一个文件（接收清单里新出现的文件）。</summary>
public sealed class ShareWaitIncomingUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "ltools.shareWaitIncoming",
        Name = "等共享文件",
        Category = "LTools 功能",
        Icon = "clock",
        Description = "等待连接端通过局域网共享发送文件（仅检查本步骤开始后新出现的文件）；超时 done = false，不中断动作",
        Inputs = new[]
        {
            new InputSpec("keyword", "文件名包含", ValueKind.text,
                Description: "留空时匹配任何新文件",
                SpecialValues: SpecialValueList.Of(("任何新文件", "", null))),
            new InputSpec("timeoutMs", "最长等待毫秒", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(60_000),
                Description: "0 = 使用默认 60 秒；-1 = 持续等待（按停止热键结束）"),
            new InputSpec("intervalMs", "轮询间隔毫秒", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(500), Advanced: true),
        },
        Outputs = new[]
        {
            new OutputSpec("done", "已完成", ValueKind.@bool),
            new OutputSpec("name", "文件名", ValueKind.text),
            new OutputSpec("path", "文件", ValueKind.text),
            new OutputSpec("size", "大小", ValueKind.number),
            new OutputSpec("time", "时间", ValueKind.text),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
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
            inboxDir = reply.InboxDir ?? inboxDir;   // 等待期间换了接收目录也按最新的拼路径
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
                ctx.SetOutput("done", Value.FromBool(false));
                ctx.SetOutput("name", Value.FromText(""));
                ctx.SetOutput("path", Value.FromText(""));
                ctx.SetOutput("size", Value.FromNumber(0));
                ctx.SetOutput("time", Value.FromText(""));
                return;
            }

            long remaining = timeout < 0 ? int.MaxValue : deadline - Environment.TickCount64;
            if (remaining <= 0)
            {
                ctx.SetOutput("done", Value.FromBool(false));
                ctx.SetOutput("name", Value.FromText(""));
                ctx.SetOutput("path", Value.FromText(""));
                ctx.SetOutput("size", Value.FromNumber(0));
                ctx.SetOutput("time", Value.FromText(""));
                return;
            }

            if (!ctx.Wait((int)Math.Min(interval, remaining)))
                throw new ActionAbortedException("已停止", userCancelled: true);
        }
    }
}

/// <summary>改接收方式 / 端口 / 上限 / 令牌 / 接收目录。</summary>
public sealed class ShareConfigureUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "ltools.shareConfigure",
        Name = "共享设置",
        Category = "LTools 功能",
        Icon = "settings",
        Description = "修改局域网共享的接收方式、端口、单文件字节上限、访问令牌、接收目录；maxUploadBytes：-1 = 不改、0 = 不限、正数 = 字节；端口 0 / 留空 / keep 表示不更改",
        Inputs = new[]
        {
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
            new OutputSpec("urls", "访问地址", ValueKind.list),
            new OutputSpec("inbound", "接收方式", ValueKind.text),
            new OutputSpec("maxUploadBytes", "单文件上限（字节）", ValueKind.number),
            new OutputSpec("requireToken", "需要令牌", ValueKind.@bool),
            new OutputSpec("token", "令牌", ValueKind.text),
            new OutputSpec("inboxDir", "接收目录", ValueKind.text),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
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
        ctx.SetOutput("running", Value.FromBool(s.Running));
        ctx.SetOutput("port", Value.FromNumber(s.Port));
        ctx.SetOutput("urls", Value.FromList((s.Urls ?? Array.Empty<string>()).Select(Value.FromText)));
        ctx.SetOutput("inbound", Value.FromText(s.Inbound));
        ctx.SetOutput("maxUploadBytes", Value.FromNumber(s.MaxUploadBytes));
        ctx.SetOutput("requireToken", Value.FromBool(s.RequireToken));
        ctx.SetOutput("token", Value.FromText(s.Token ?? ""));
        ctx.SetOutput("inboxDir", Value.FromText(s.InboxDir));
    }
}

/// <summary>共享条目输出的小工具（几个单元共用一份）。</summary>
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
        ctx.SetOutput("text", Value.FromText(string.Join("\n",
            items.Select(i => i.Name))));
    }
}
