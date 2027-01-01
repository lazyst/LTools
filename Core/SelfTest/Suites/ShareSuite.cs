using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.Json;
using LTools.Config;
using LTools.Core.Actions;
using LTools.Core.Link;
using LTools.Core.Share;
using LTools.Features;
using LTools.Features.Units.Tools;

namespace LTools.Core.SelfTest;

/// <summary>
/// 局域网共享的纯逻辑：文件名清洗、MIME、清单、目录重名、配置归一、地址列表。
/// 不碰 Kestrel / WPF——真服务与页面靠 <c>tests/ShareSmoke</c> 与手点。
/// </summary>
internal static class ShareSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("share", "安全文件名：非法字符 / 保留名 / 空 / 限长", SafeNames));
        cases.Add(new("share", "URL 名字只认纯文件名", PlainNames));
        cases.Add(new("share", "MIME 推断", Mimes));
        cases.Add(new("share", "目录重名加 (2)", UniquePaths));
        cases.Add(new("share", "清单：原地添加 / 持久化 / 移除不动原文件", Items));
        cases.Add(new("share", "文字落盘进 files/ 并加清单", Texts));
        cases.Add(new("share", "对方发来的文字只进 inbox/，不进清单", InboxTexts));
        cases.Add(new("share", "配置归一：端口 / 单文件字节上限 / 令牌形状 / 昵称", Options));
        cases.Add(new("share", "单文件上限解析与显示（0 = 不限，默认 4 GiB）", UploadLimits));
        cases.Add(new("share", "接收清单：只认通过共享接收的文件，记来源与重名 (2)", ReceivedManifest));
        cases.Add(new("share", "连接端临时昵称注册表：内存保存、重启清空、不是认证", PeerRegistry));
        cases.Add(new("share", "「接收」三档：选项文案 / 落盘用英文键", InboundModes));
        cases.Add(new("share", "接收目录：默认 / 自定义 / 归一", InboxDirs));
        cases.Add(new("share", "地址列表与优先级", Addresses));
        cases.Add(new("share", "配置规则：上限非负 / 主机昵称长度", ConfigRules));
        cases.Add(new("share", "传输任务：百分比 / 速度 / 剩余时间 / 状态流转与取消", Transfers));
        cases.Add(new("share", "传输任务：主机取消清理残留 / 显式取消 / 空闲回收 / 空目录", TransferCleanup));
        cases.Add(new("share", "传输任务：中断保留行 / 磁盘残留分片扫描清理 / 重试 / 空目录", TransferDiskResiduals));
        cases.Add(new("share", "共享动作：设置先校验后落盘", ActionConfigureValidation));
        cases.Add(new("share", "共享动作：取消传输（Active / Interrupted / Residual / 校验）", ActionCancelTransfer));
    }

    private static void SafeNames()
    {
        Check.Equal("abc.png", ShareStore.SafeName("abc.png"), "普通名不变");
        Check.Equal("b.png", ShareStore.SafeName("a\\b.png"), "路径被剥成文件名");
        Check.Equal("ab.png", ShareStore.SafeName("a<b>.png"), "非法字符去掉");
        Check.Equal("_CON", ShareStore.SafeName("CON"), "保留名加前缀");
        Check.Equal("file", ShareStore.SafeName("   "), "空名兜底");
        Check.Equal("file", ShareStore.SafeName("..."), "全是点也兜底");
        Check.Equal(120, ShareStore.SafeName(new string('a', 200)).Length, "限长 120");
    }

    private static void PlainNames()
    {
        Check.True(ShareStore.IsPlainName("a.png"), "普通名");
        Check.False(ShareStore.IsPlainName("../a.png"), "带 .. 拒绝");
        Check.False(ShareStore.IsPlainName("a/b.png"), "带斜杠拒绝");
        Check.False(ShareStore.IsPlainName("C:a.png"), "带冒号拒绝");
        Check.False(ShareStore.IsPlainName(""), "空拒绝");
        Check.False(ShareStore.IsPlainName("."), "单点拒绝");
        Check.False(ShareStore.IsPlainName(null), "null 拒绝");
    }

    private static void Mimes()
    {
        Check.Equal("image/png", ShareStore.MimeFor("a.PNG"), "大小写不敏感");
        Check.Equal("video/mp4", ShareStore.MimeFor("a.mp4"), "视频");
        Check.Equal("application/octet-stream", ShareStore.MimeFor("a.xyz"), "未知兜底");
        Check.Equal("application/octet-stream", ShareStore.MimeFor("noext"), "无扩展名兜底");
    }

    private static void UniquePaths()
    {
        string dir = TempDir();
        try
        {
            string first = ShareStore.UniquePath(dir, "a.txt");
            File.WriteAllText(first, "1");
            string second = ShareStore.UniquePath(dir, "a.txt");
            Check.Equal("a (2).txt", Path.GetFileName(second), "第二个加序号");
            File.WriteAllText(second, "2");
            Check.Equal("a (3).txt", Path.GetFileName(ShareStore.UniquePath(dir, "a.txt")), "第三个继续加");
        }
        finally
        {
            Cleanup(dir);
        }
    }

    private static void Items()
    {
        string root = TempDir();
        try
        {
            var store = new ShareStore(root);
            store.EnsureLayout();
            string src = Path.Combine(root, "src.txt");
            File.WriteAllText(src, "hello");

            ShareItem item = store.AddPath(src);
            Check.False(item.Copied, "默认原地引用，不复制");
            Check.Equal(5L, item.Size, "大小");
            Check.Equal("text/plain; charset=utf-8", item.Mime, "MIME");
            Check.True(item.Exists, "原文件还在");
            Check.Equal(8, item.Id.Length, "Id 是 8 位短 id");

            var reopened = new ShareStore(root);
            Check.Equal(1, reopened.Items().Count, "清单落盘后可读回");
            Check.Equal(item.Id, reopened.Items()[0].Id, "Id 不变");

            // 原文件没了 → Exists 变假，但清单还在（界面据此标「已失效」）
            File.Delete(src);
            Check.False(reopened.Find(item.Id)!.Exists, "原文件删掉后标记失效");

            Check.True(store.Remove(item.Id), "移除成功");
            Check.Equal(0, store.Items().Count, "清单空了");
        }
        finally
        {
            Cleanup(root);
        }
    }

    private static void Texts()
    {
        string root = TempDir();
        try
        {
            var store = new ShareStore(root);
            ShareItem item = store.AddText("多行\n文字");

            Check.True(item.Copied, "文字是副本");
            Check.True(item.Path.StartsWith(store.FilesDir, StringComparison.OrdinalIgnoreCase), "落在 files/");
            Check.Equal("多行\n文字", File.ReadAllText(item.Path), "内容一致");
            Check.True(item.Name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase), "扩展名是 .txt");

            Check.True(store.Remove(item.Id), "移除成功");
            Check.False(File.Exists(item.Path), "副本文件跟着删掉");
        }
        finally
        {
            Cleanup(root);
        }
    }

    private static void InboxTexts()
    {
        string root = TempDir();
        try
        {
            var store = new ShareStore(root);
            store.EnsureLayout();

            string path = store.AddInboxText("手机发来的");
            Check.True(path.StartsWith(store.InboxDir, StringComparison.OrdinalIgnoreCase), "落在 inbox/");
            Check.True(File.Exists(path), "文件写出来了");
            Check.Equal("手机发来的", File.ReadAllText(path), "内容一致");
            Check.Equal(0, store.Items().Count, "不进本机发送清单");
            Check.Equal(1, store.Inbox().Count, "「接收」里能看到");
        }
        finally
        {
            Cleanup(root);
        }
    }

    private static void Options()
    {
        Check.Equal(ShareOptions.DefaultPort,
            new ShareOptions { Port = 80 }.Normalized().Port, "端口越界回落默认");
        Check.Equal(4L * 1024 * 1024 * 1024, new ShareOptions().MaxUploadBytes, "默认单文件上限 4 GiB");
        Check.Equal(0, new ShareOptions { MaxUploadBytes = 0 }.Normalized().MaxUploadBytes, "0 = 不限保留");
        long sixtyFour = 64L * 1024 * 1024 * 1024;
        Check.Equal(sixtyFour, new ShareOptions { MaxUploadBytes = sixtyFour }.Normalized().MaxUploadBytes,
            "64 GiB 原样保留（没有 4096 MB 硬顶）");
        Check.Equal(ShareOptions.DefaultMaxUploadBytes,
            new ShareOptions { MaxUploadBytes = -1 }.Normalized().MaxUploadBytes, "负值归一回落默认");

        Check.Equal("abcdef0123456789",
            new ShareOptions { Token = "ABCDEF0123456789" }.Normalized().Token, "令牌转小写");

        string fixedToken = new ShareOptions { Token = "xx" }.Normalized().Token;
        Check.Equal(ShareOptions.TokenHexLength, fixedToken.Length, "形状不对换新的");
        Check.True(fixedToken.All(Uri.IsHexDigit), "新令牌是十六进制");

        Check.Equal("", new ShareOptions { Token = "" }.Normalized().Token, "空令牌保持空（不偷偷生成）");

        string fresh = ShareOptions.NewToken();
        Check.Equal(16, fresh.Length, "新令牌 16 位");
        Check.True(fresh.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'), "小写十六进制");

        Check.Equal("小李 的主机", ShareOptions.CleanDeviceName("  小李\t 的主机  "), "临时昵称折叠空白");
        Check.Equal(40, ShareOptions.CleanDeviceName(new string('名', 80)).Length, "临时昵称限 40 字符");
        Check.Equal("未知连接端", ShareOptions.CleanDeviceName("   "), "空昵称回落未知连接端");
        Check.Equal(ShareOptions.CleanDeviceName(Environment.MachineName, "主机"),
            ShareOptions.ResolveDeviceName(""), "主机昵称留空用机器名");
        Check.Equal("我的主机", ShareOptions.ResolveDeviceName(" 我的主机 "), "主机昵称可改");
    }

    private static void UploadLimits()
    {
        Check.Equal("不限", ShareOptions.DescribeUploadLimit(0), "0 显示不限");
        Check.Equal("200 MB", ShareOptions.DescribeUploadLimit(200L * 1024 * 1024), "200 MB");
        Check.Equal("4 GB", ShareOptions.DescribeUploadLimit(4L * 1024 * 1024 * 1024), "4 GB");
        Check.Equal("16 GB", ShareOptions.DescribeUploadLimit(16L * 1024 * 1024 * 1024), "16 GB");
        Check.Equal("64 GB", ShareOptions.DescribeUploadLimit(64L * 1024 * 1024 * 1024), "64 GB");
        Check.Equal("1 KB", ShareOptions.DescribeUploadLimit(1024L), "1 KB 小值");
        Check.Equal("512 KB", ShareOptions.DescribeUploadLimit(512L * 1024), "整数 KB 不折算成 0.5 MB");
        Check.Equal("1.5 GB", ShareOptions.DescribeUploadLimit(1610612736L), "小数 GB 保留实际值");
        Check.Equal("3 B", ShareOptions.DescribeUploadLimit(3L), "3 B 按字节显示");
        Check.Equal(("0", "MB"), ShareOptions.FormatUploadEditor(0), "0 回填为 0 + 默认 MB");
        Check.Equal(("512", "KB"), ShareOptions.FormatUploadEditor(512L * 1024), "512 KB 回填整数 KB");
        Check.Equal(("4", "MB"), ShareOptions.FormatUploadEditor(4L * 1024 * 1024), "4 MB 回填整数 MB");
        Check.Equal(("1.5", "GB"), ShareOptions.FormatUploadEditor(1610612736L), "1.5 GB 回填小数 GB");
        Check.Equal(("3", "B"), ShareOptions.FormatUploadEditor(3L), "3 B 回填字节");
        Check.True(ShareOptions.UploadUnits.SequenceEqual(new[] { "B", "KB", "MB", "GB", "TB" }),
            "自定义单位五档：B / KB / MB / GB / TB");

        // 纯数字按旁侧单位（默认 MB），显式单位优先且大小写不敏感。
        Check.True(ShareOptions.TryParseUploadLimit("4", "GB", out long b1, out _) && b1 == 4L * 1024 * 1024 * 1024,
            "自定义 4 GB");
        Check.True(ShareOptions.TryParseUploadLimit("200", "MB", out long b2, out _) && b2 == 200L * 1024 * 1024,
            "自定义 200 MB");
        Check.True(ShareOptions.TryParseUploadLimit("1024", "KB", out long b1024kb, out _) && b1024kb == 1024L * 1024,
            "纯数字 1024 + KB");
        Check.True(ShareOptions.TryParseUploadLimit("1024", null, out long bDefault, out _) && bDefault == 1024L * 1024 * 1024,
            "纯数字默认按 MB");
        Check.True(ShareOptions.TryParseUploadLimit("0", "GB", out long b0, out _) && b0 == 0, "0 = 不限");
        Check.True(ShareOptions.TryParseUploadLimit("0", "TB", out long b0tb, out _) && b0tb == 0, "0 带任意合法单位 = 不限");
        Check.True(ShareOptions.TryParseUploadLimit("1024", "gb", out long b3, out _)
                   && b3 == 1024L * 1024 * 1024 * 1024,
            "GB 大小写不敏感，1024 GB 合法无隐藏上限");
        Check.True(ShareOptions.TryParseUploadLimit("1.5", "GB", out long b4, out _) && b4 == 1610612736L,
            "支持小数 GB");
        Check.True(ShareOptions.TryParseUploadLimit("1.5", "MB", out long b4m, out _) && b4m == 1572864L,
            "支持小数 MB");
        Check.True(ShareOptions.TryParseUploadLimit("4mb", "GB", out long b4mb, out _) && b4mb == 4L * 1024 * 1024,
            "带单位写法 4mb（显式单位优先于旁侧单位）");
        Check.True(ShareOptions.TryParseUploadLimit("4MB", null, out long b4MB, out _) && b4MB == 4L * 1024 * 1024,
            "带单位写法 4MB");
        Check.True(ShareOptions.TryParseUploadLimit("4 MB", null, out long b4Space, out _) && b4Space == 4L * 1024 * 1024,
            "数字与单位间可有空格 4 MB");
        Check.True(ShareOptions.TryParseUploadLimit("1.5GB", null, out long b15, out _) && b15 == 1610612736L,
            "带单位小数 1.5GB");
        Check.True(ShareOptions.TryParseUploadLimit("512KB", null, out long b512, out _) && b512 == 512L * 1024,
            "带单位写法 512KB");
        Check.True(ShareOptions.TryParseUploadLimit("2tb", null, out long b2t, out _) && b2t == 2L * 1024 * 1024 * 1024 * 1024,
            "带单位写法 2tb");
        Check.True(ShareOptions.TryParseUploadLimit("3B", null, out long b3b, out _) && b3b == 3L,
            "带单位写法 3B");
        Check.True(ShareOptions.TryParseUploadLimit("0.5B", null, out long bHalf, out _) && bHalf == 1L,
            "小数按字节四舍五入（0.5 B → 1 B）");
        Check.True(ShareOptions.TryParseUploadLimit(long.MaxValue.ToString(), "B", out long bMax, out _)
                   && bMax == long.MaxValue,
            "上界 long.MaxValue 字节可保存");
        Check.True(ShareOptions.TryParseUploadLimit("7", "TB", out long b7t, out _) && b7t == 7L * 1024 * 1024 * 1024 * 1024,
            "7 TB 合法（高于旧 4 GB 硬顶）");

        Check.False(ShareOptions.TryParseUploadLimit("-1", "GB", out _, out string? e1), "负数拒绝");
        Check.True(e1 != null && e1.Contains("负", StringComparison.Ordinal), "负数有原因");
        Check.False(ShareOptions.TryParseUploadLimit("abc", "MB", out _, out _), "非数字拒绝");
        Check.False(ShareOptions.TryParseUploadLimit("4XB", null, out _, out _), "未知单位拒绝");
        Check.False(ShareOptions.TryParseUploadLimit("10", "XB", out _, out _), "旁侧未知单位拒绝");
        Check.False(ShareOptions.TryParseUploadLimit("1.2.3MB", null, out _, out _), "多个小数点拒绝");
        Check.False(ShareOptions.TryParseUploadLimit("0.4B", null, out _, out string? e2), "不足 1 字节拒绝");
        Check.True(e2 != null && e2.Contains("过小", StringComparison.Ordinal), "过小有原因");
        Check.False(ShareOptions.TryParseUploadLimit("", "MB", out _, out _), "空值拒绝");
        Check.False(ShareOptions.TryParseUploadLimit("999999999999999", "GB", out _, out _), "溢出拒绝");
        Check.False(ShareOptions.TryParseUploadLimit("8388608", "TB", out _, out _), "超过 long.MaxValue 拒绝");
        Check.False(ShareOptions.TryParseUploadLimit("9223372036854775808", "B", out _, out _),
            "long.MaxValue + 1 字节拒绝");

        Check.Equal(6, ShareOptions.UploadPresets.Count, "预设六档");
        Check.Equal("不限", ShareOptions.UploadPresets[^1].Value, "最后一档是不限");
        Check.Equal(0L, ShareOptions.UploadPresets[^1].Key, "不限 = 0 字节");

        UnitSpec unit = StepRegistry.Default.Get("ltools.share").Spec;
        OperationSpec configure = unit.Operation("configure")!;
        Check.True(configure.Description.Contains("maxUploadBytes：-1 = 不改、0 = 不限", StringComparison.Ordinal),
            "ltools.share#configure 说明准确写清 -1 = 不改、0 = 不限");
        Check.False(configure.Description.Contains("0 = 不改", StringComparison.Ordinal),
            "ltools.share#configure 说明不再残留 0 = 不改 的旧口径");
        Check.True(configure.Inputs.Contains("maxUploadBytes"), "ltools.share#configure 参数含 maxUploadBytes");
        InputSpec? input = unit.Inputs.FirstOrDefault(i => i.Key == "maxUploadBytes");
        Check.True(input != null, "ltools.share 输入声明 maxUploadBytes");
        Check.Equal(-1d, input!.Default!.AsNumber(), "ltools.share maxUploadBytes 默认 -1 = 不改");
        Check.True(input.Description?.Contains("0 = 不限", StringComparison.Ordinal) == true, "说明写清 0 = 不限");
        Check.True(unit.Outputs.Any(o => o.Key == "maxUploadBytes"), "ltools.share 输出 maxUploadBytes");
        Check.True(unit.Inputs.All(i => i.Key != "maxUploadMb"), "不再有 maxUploadMb 旧输入");
    }

    private static void ReceivedManifest()
    {
        string root = TempDir();
        try
        {
            // 第一次建清单：默认 inbox 里已有的文件收成「未知连接端」，不丢升级前的接收文件。
            string defaultInbox = Path.Combine(root, "inbox");
            Directory.CreateDirectory(defaultInbox);
            File.WriteAllText(Path.Combine(defaultInbox, "旧文件.txt"), "old");

            var store = new ShareStore(root);
            IReadOnlyList<ShareInboxFile> seeded = store.Inbox();
            Check.Equal(1, seeded.Count, "升级首次建清单纳入默认 inbox 既有文件");
            Check.Equal("旧文件.txt", seeded[0].Name, "既有文件名保留");
            Check.Equal("未知连接端", seeded[0].FromName, "旧文件来源标未知连接端");
            Check.True(File.Exists(store.ReceivedPath), "清单落在共享区 received.json");
            Check.False(File.Exists(Path.Combine(defaultInbox, "received.json")), "清单不放进接收目录");

            // 目录里后来手工放进去的文件不在清单里 → 不列出、也不在下载边界里。
            File.WriteAllText(Path.Combine(defaultInbox, "不该暴露.txt"), "secret");
            Check.False(store.Inbox().Any(f => f.Name == "不该暴露.txt"), "目录里非共享接收的文件不列出");
            Check.False(store.HasInboxFile("不该暴露.txt"), "目录里非共享接收的文件不能下载");
            Check.True(store.HasInboxFile("旧文件.txt"), "清单里的旧文件可下载");
            Check.False(store.RemoveInbox("不该暴露.txt"), "非清单文件不能通过 RemoveInbox 删除");
            Check.True(File.Exists(Path.Combine(defaultInbox, "不该暴露.txt")), "非清单文件原样保留");

            // 通过共享接收文字：记来源 client + 临时昵称；重名自动加 (2)。
            string p1 = store.AddInboxText("你好", "你好.txt", "client-a", "小王");
            Check.Equal("你好.txt", Path.GetFileName(p1), "首个名字");
            Check.Equal("你好 (2).txt", Path.GetFileName(store.AddInboxText("再来", "你好.txt", "client-b", " 小李 ")),
                "重名加 (2)");
            IReadOnlyList<ShareInboxFile> listed = store.Inbox();
            ShareInboxFile? a = listed.FirstOrDefault(f => f.Name == "你好.txt");
            ShareInboxFile? b = listed.FirstOrDefault(f => f.Name == "你好 (2).txt");
            Check.True(a is { FromName: "小王", FromClientId: "client-a" }, "记录来源昵称与 clientId");
            Check.True(b is { FromName: "小李" }, "来源昵称会去空白");

            // 重启（新 store 实例）后清单与来源都还在。
            var reopened = new ShareStore(root);
            ShareInboxFile? again = reopened.Inbox().FirstOrDefault(f => f.Name == "你好.txt");
            Check.True(again is { FromName: "小王", FromClientId: "client-a" }, "重启后来源还在");
            Check.True(reopened.RemoveInbox("你好.txt"), "删除清单内文件成功");
            Check.False(File.Exists(p1), "文件真的删掉");
            Check.False(reopened.Inbox().Any(f => f.Name == "你好.txt"), "删后不再列出");
            Check.False(reopened.HasInboxFile("你好.txt"), "删后不能再下载");

            // 自定义目录：原有文件不暴露；仅清单里通过共享接收的文件可见。
            string custom = Path.Combine(root, "custom-inbox");
            Directory.CreateDirectory(custom);
            File.WriteAllText(Path.Combine(custom, "私人.txt"), "private");
            reopened.UseInbox(custom);
            Check.Equal(0, reopened.Inbox().Count, "自定义目录原有文件不列出");
            Check.False(reopened.HasInboxFile("私人.txt"), "自定义目录原有文件不能下载");

            string partDir = reopened.PartialDir;
            Directory.CreateDirectory(partDir);
            string partial = Path.Combine(partDir, "u1.part");
            File.WriteAllBytes(partial, new byte[] { 1, 2, 3 });
            string committed = reopened.CommitInboxFile(partial, "报告.pdf", "cid-9", "平板");
            Check.Equal("报告.pdf", Path.GetFileName(committed), "分片落进自定义目录");
            ShareInboxFile? got = reopened.Inbox().SingleOrDefault(f => f.Name == "报告.pdf");
            Check.True(got is { FromName: "平板", FromClientId: "cid-9", Size: 3 }, "Commit 记录来源大小");
            Check.False(reopened.Inbox().Any(f => f.Name == "私人.txt"), "仍不暴露目录原有文件");
            Check.False(reopened.HasInboxFile("私人.txt"), "原有文件仍不能下载");
            Check.True(reopened.HasInboxFile("报告.pdf"), "清单内文件可下载");
            Check.True(File.Exists(Path.Combine(root, "received.json")), "清单留在共享区数据根");
        }
        finally
        {
            Cleanup(root);
        }
    }

    private static void PeerRegistry()
    {
        Check.Equal("abc-123_x.y", SharePeerRegistry.CleanClientId(" abc-123_x.y "), "clientId 保留安全字符");
        Check.Equal("ab", SharePeerRegistry.CleanClientId("a b"), "clientId 去掉空白");
        Check.Equal("", SharePeerRegistry.CleanClientId(""), "空 clientId 为空");
        Check.Equal(64, SharePeerRegistry.CleanClientId(new string('a', 100)).Length, "clientId 限 64");
        Check.Equal("未知连接端", SharePeerRegistry.CleanName(""), "空昵称兜底");

        var registry = new SharePeerRegistry();
        SharePeer first = registry.Register("c1", "  手机  ");
        Check.Equal("c1", first.ClientId, "clientId");
        Check.Equal("手机", first.Name, "昵称归一");
        SharePeer updated = registry.Register("c1", "新手机");
        Check.Equal("新手机", updated.Name, "同 clientId 可改名");
        Check.Equal(1, registry.Snapshot().Count, "同 clientId 只占一条");
        registry.Register("c2", "");
        Check.Equal("未知连接端", registry.Find("c2")?.Name, "没带昵称回落未知连接端");
        Check.Equal(2, registry.Snapshot().Count, "两个连接端");

        registry.Clear();
        Check.Equal(0, registry.Snapshot().Count, "重启/停止清空临时昵称");
        Check.Equal("未知连接端", registry.Register("c1", "").Name, "清空后重新登记是新的临时昵称");
    }

    private static void Transfers()
    {
        Check.Equal(0, ShareTransferMath.Percent(0, 100), "0%");
        Check.Equal(50, ShareTransferMath.Percent(50, 100), "50%");
        Check.Equal(100, ShareTransferMath.Percent(150, 100), "超过总量封顶 100%");
        Check.Equal("64%", ShareTransferMath.FormatPercent(64, 100), "百分比格式化");
        Check.Equal("—", ShareTransferMath.FormatPercent(0, 0), "无总长不显示百分比");
        Check.Equal("512 B/s", ShareTransferMath.FormatSpeed(512), "速度 B/s");
        Check.Equal("1.5 KB/s", ShareTransferMath.FormatSpeed(1536), "速度 KB/s");
        Check.Equal("2.0 MB/s", ShareTransferMath.FormatSpeed(2 * 1024 * 1024), "速度 MB/s");
        Check.Equal("0 B/s", ShareTransferMath.FormatSpeed(0), "零速度");
        Check.Equal("计算中", ShareTransferMath.FormatEta(null), "未知 ETA 显示计算中");
        Check.Equal("即将完成", ShareTransferMath.FormatEta(0), "剩余 0 秒");
        Check.Equal("8 秒", ShareTransferMath.FormatEta(8), "秒");
        Check.Equal("1 分 5 秒", ShareTransferMath.FormatEta(65), "分秒");
        Check.Equal("1 小时 2 分", ShareTransferMath.FormatEta(3720), "小时分");
        Check.True(ShareTransferMath.EstimateRemainingSeconds(0, 100, 100) == null, "刚开始不估 ETA");
        Check.True(ShareTransferMath.EstimateRemainingSeconds(50, 0, 100) == null, "无总长不估 ETA");
        Check.True(ShareTransferMath.EstimateRemainingSeconds(50, 100, 0) == null, "无速度不估 ETA");
        Check.Equal(5L, ShareTransferMath.EstimateRemainingSeconds(50, 100, 10), "剩余时间 = 剩余字节 / 速度");
        Check.Equal(0L, ShareTransferMath.EstimateRemainingSeconds(100, 100, 10), "已完成剩余 0");

        var meter = new ShareSpeedMeter();
        meter.Reset(0, 0);
        Check.Equal(0d, meter.SpeedAt(0.1), "单样本速度为 0");
        meter.Record(100, 0.1);
        Check.Equal(0d, meter.SpeedAt(0.2), "跨度不足 0.25 秒不给速度");
        meter.Record(500, 0.5);
        Check.Equal(1000d, meter.SpeedAt(0.5), "0.5 秒 500 字节 = 1000 B/s");
        meter.Record(3500, 3.5);
        Check.Equal(1000d, meter.SpeedAt(3.5), "滑动窗口按最近 3 秒算（3000 / 3）");
        meter.Reset(500, 10);
        meter.Record(500, 10.5);
        Check.Equal(0d, meter.SpeedAt(10.5), "无进度不给速度");

        var board = new ShareTransferBoard();
        int finished = 0;
        board.Finished += _ => finished++;
        ShareTransferHandle rx = board.StartReceive("up-1", "a.bin", "手机", 1000, 0, "s-1", "client-1", null);
        Check.Equal(1, board.Snapshot().Count, "接收任务建立");
        Check.Equal(ShareTransferKind.Receive, board.Snapshot()[0].Kind, "类型 Receive");
        Check.True(board.IsReceiveActive("up-1"), "活跃接收任务 IsReceiveActive 为真");
        Check.False(board.IsReceiveActive("not-started"), "不存在的 uploadId IsReceiveActive 为假");
        rx.Report(250);
        Check.Equal(250L, board.Snapshot()[0].DoneBytes, "进度更新");
        Check.Equal(25, board.Snapshot()[0].Percent, "百分比 25%");
        Check.True(board.Cancel(rx.Id), "取消返回成功");
        Check.Equal(ShareTransferState.Cancelling, board.Snapshot()[0].State, "取消中状态");
        Check.True(board.IsReceiveActive("up-1"), "取消中仍视为活跃接收（不允许清除）");
        Check.True(rx.Token.IsCancellationRequested, "取消令牌触发");
        Check.True(board.IsReceiveCancelled("up-1"), "取消后标记 uploadId");
        Check.True(rx.Cancelled("已取消"), "操作侧收尾为已取消");
        Check.Equal(0, board.Snapshot().Count, "终态后从进行中移除");
        Check.False(board.IsReceiveActive("up-1"), "终态移除后不再活跃");
        Check.Equal(1, finished, "触发终态通知");

        ShareTransferHandle tx = board.StartSend("发送.bin", "平板", 200);
        tx.Report(100);
        Check.Equal(50, board.Snapshot().Single().Percent, "下载任务 50%");
        Check.True(tx.Complete("发送.bin"), "下载完成");
        Check.Equal(0, board.Snapshot().Count, "完成后移除");

        ShareTransferHandle? save1 = board.TryStartSaveAs("报告.pdf", @"C:\temp\a.pdf", 100);
        Check.True(save1 != null, "另存为任务建立");
        Check.True(board.TryStartSaveAs("报告.pdf", @"c:\TEMP\a.pdf", 100) == null, "同一目标拒绝重复另存为");
        ShareTransferHandle? save2 = board.TryStartSaveAs("报告.pdf", @"C:\temp\b.pdf", 100);
        Check.True(save2 != null, "不同目标允许同时另存为");
        Check.True(save1!.Fail("磁盘空间不足"), "另存为失败登记");
        Check.Equal(ShareTransferKind.SaveAs, board.Snapshot().Single().Kind, "另一保存任务仍在");
        Check.True(board.Snapshot().Single().Error == "", "失败任务不污染其他任务");
        Check.True(save2!.CompleteWith(() => { }, "报告.pdf"), "另存为完成提交在任务表锁内执行");
        Check.Equal(0, board.Snapshot().Count, "提交后移除");
        Check.Equal(4, finished, "终态通知：取消 / 完成 / 失败 / 提交完成各一次");

        // 同一 uploadId 重入：旧代句柄的任何调用都不能影响新任务，也不能触发终态提示。
        var genBoard = new ShareTransferBoard();
        int genFinished = 0;
        genBoard.Finished += _ => genFinished++;
        ShareTransferHandle oldRx = genBoard.StartReceive("up-dup", "a.bin", "旧手机", 1000, 0, "s-old", "旧端", null);
        ShareTransferHandle newRx = genBoard.StartReceive("up-dup", "a.bin", "新手机", 1000, 0, "s-new", "新端", null);
        oldRx.Report(900);
        Check.Equal(0L, genBoard.Snapshot().Single().DoneBytes, "旧代句柄进度上报不影响新任务");
        Check.False(oldRx.Fail("旧失败"), "旧代失败不影响新任务");
        Check.False(oldRx.Cancelled("旧取消"), "旧代取消不影响新任务");
        oldRx.AbortByPeer();
        ShareTransferSnapshot currentRx = genBoard.Snapshot().Single();
        Check.Equal(ShareTransferState.Active, currentRx.State, "旧代句柄调用后新任务仍 Active");
        Check.Equal("新手机", currentRx.PeerName, "新任务保留自己的对端昵称");
        Check.Equal(0, genFinished, "旧代调用不触发终态通知");
        newRx.Report(400);
        Check.Equal(400L, genBoard.Snapshot().Single().DoneBytes, "新任务仍可继续上报进度");
        Check.True(newRx.Complete(), "新任务可正常完成");
        Check.Equal(0, genBoard.Snapshot().Count, "新任务完成后移除");
        Check.Equal(1, genFinished, "只有新任务触发一次终态通知");

        // 旧代取消的 1.2 秒兜底定时器也只能收尾旧代，不得移除同 uploadId 的新任务。
        ShareTransferHandle timedOld = genBoard.StartReceive("up-timer", "t.bin", "旧手机", 100, 0, "s-told", "旧端", null);
        Check.True(genBoard.Cancel(timedOld.Id), "旧代接收任务进入取消中");
        ShareTransferHandle timedNew = genBoard.StartReceive("up-timer", "t.bin", "新手机", 100, 0, "s-tnew", "新端", null);
        Check.False(timedOld.Cancelled("已取消"), "被替换后旧代取消收尾为空操作");
        System.Threading.Thread.Sleep(1400);
        ShareTransferSnapshot afterGrace = genBoard.Snapshot().Single();
        Check.Equal(ShareTransferState.Active, afterGrace.State, "旧代取消的兜底定时器不移除新一代任务");
        Check.Equal(1, genFinished, "旧代兜底定时器不触发终态通知");
        Check.True(timedNew.Complete(), "新一代任务可正常完成");
        Check.Equal(2, genFinished, "新一代完成只通知一次");
    }

    private static void TransferCleanup()
    {
        string root = TempDir();
        try
        {
            string partialDir = Path.Combine(root, ".partial");
            Directory.CreateDirectory(partialDir);
            string part = Path.Combine(partialDir, "up-host.part");

            // 主机取消：删除半截文件成功，任务进入 Cancelled(Host) 并触发终态提示。
            var board = new ShareTransferBoard();
            var finished = new List<ShareTransferSnapshot>();
            board.Finished += s => finished.Add(s);
            File.WriteAllBytes(part, new byte[4]);
            ShareTransferHandle host = board.StartReceive("up-host", "a.bin", "手机", 100, 0,
                "s-host", "c-host", () =>
                {
                    try { if (File.Exists(part)) File.Delete(part); return ShareFileCleanupResult.Success; }
                    catch (Exception ex) { return ShareFileCleanupResult.Failed(ex.Message); }
                });
            ShareTransferRequestLease? lease = host.TryBeginRequest();
            Check.True(lease != null, "接收请求租约可进入");
            Check.True(board.Cancel(host.Id), "主机取消在途接收任务");
            System.Threading.Thread.Sleep(80);
            Check.True(board.Snapshot().Any(s => s.State == ShareTransferState.Cancelling && s.CancelReason == ShareTransferCancelReason.Host),
                "有在途请求时先进入正在取消，不提前移除");
            Check.True(File.Exists(part), "文件流未释放前不删除半截文件");
            lease!.Dispose();
            Check.True(System.Threading.SpinWait.SpinUntil(() => board.Snapshot().Count == 0, 2000),
                "关闭文件流后自动删除并移除任务");
            Check.False(File.Exists(part), "主机取消删除 .part");
            Check.True(finished.LastOrDefault() is { State: ShareTransferState.Cancelled, CancelReason: ShareTransferCancelReason.Host },
                "主机取消终态来源是 Host");
            Check.False(board.IsReceiveActive("up-host"), "主机取消后不再是活跃接收");

            // 删除失败：保留 Residual 记录；重试删除成功后移除。
            string part2 = Path.Combine(partialDir, "up-res.part");
            File.WriteAllBytes(part2, new byte[2]);
            bool allowDelete = false;
            int cleanupCalls = 0;
            ShareTransferHandle residual = board.StartReceive("up-res", "res.bin", "手机", 100, 0,
                "s-res", "c-res", () =>
                {
                    cleanupCalls++;
                    if (!allowDelete) return ShareFileCleanupResult.Failed("文件被占用");
                    try { if (File.Exists(part2)) File.Delete(part2); return ShareFileCleanupResult.Success; }
                    catch (Exception ex) { return ShareFileCleanupResult.Failed(ex.Message); }
                });
            Check.True(board.Cancel(residual.Id), "取消进入清理");
            Check.True(System.Threading.SpinWait.SpinUntil(
                () => board.Snapshot().Any(s => s.State == ShareTransferState.Residual), 2000),
                "删除失败进入残留记录");
            ShareTransferSnapshot resSnap = board.Snapshot().Single(s => s.Id == residual.Id);
            Check.True(resSnap.State == ShareTransferState.Residual && resSnap.Error == "文件被占用",
                "残留记录保留删除失败原因");
            Check.True(board.IsReceiveResidual("up-res") && !board.IsReceiveActive("up-res"),
                "残留状态 IsReceiveResidual=true / IsReceiveActive=false");
            Check.True(File.Exists(part2), "删除失败时半截文件仍在 .partial");
            Check.True(board.RetryResidualCleanup(residual.Id), "可重试删除残留文件");
            Check.True(System.Threading.SpinWait.SpinUntil(
                () => board.Snapshot().Any(s => s.State == ShareTransferState.Residual), 2000) && cleanupCalls == 2,
                "再次删除失败仍回到残留记录且原因更新");
            allowDelete = true;
            Check.True(board.RetryResidualCleanup(residual.Id), "占用解除后再次重试");
            Check.True(System.Threading.SpinWait.SpinUntil(() => board.Snapshot().Count == 0, 2000),
                "残留文件删除成功后记录移除");
            Check.False(File.Exists(part2), "残留文件最终被删除");
            Check.False(board.IsReceiveResidual("up-res"), "清除后不再标记残留");

            // 发送方显式取消：校验归属与会话；保留待续传行与最后进度；重新 init 恢复 Active。
            string peerPart = Path.Combine(partialDir, "up-peer.part");
            File.WriteAllBytes(peerPart, new byte[3]);
            ShareTransferHandle peer = board.StartReceive("up-peer", "peer.bin", "手机", 100, 0,
                "s-peer", "c-peer", () =>
                {
                    try { if (File.Exists(peerPart)) File.Delete(peerPart); return ShareFileCleanupResult.Success; }
                    catch (Exception ex) { return ShareFileCleanupResult.Failed(ex.Message); }
                });
            peer.Report(37);
            Check.True(board.CancelReceiveByPeer("up-peer", "s-peer", "other", ShareTransferCancelReason.Peer, out _)
                       == SharePeerCancelResult.NotFound, "其它连接端不能取消");
            Check.True(board.CancelReceiveByPeer("up-peer", "wrong", "c-peer", ShareTransferCancelReason.Peer, out _)
                       == SharePeerCancelResult.Stale, "过期 session 不能取消新会话");
            Check.True(board.CancelReceiveByPeer("up-peer", "s-peer", "c-peer", ShareTransferCancelReason.Peer, out Task peerSettled)
                       == SharePeerCancelResult.Accepted, "归属与会话匹配可取消");
            peerSettled.Wait(1000);
            ShareTransferSnapshot peerSnap = board.Snapshot().Single(s => s.Id == peer.Id);
            Check.True(peerSnap.State == ShareTransferState.Interrupted && peerSnap.CancelReason == ShareTransferCancelReason.Peer,
                "发送方取消后保留 Interrupted 行与取消来源");
            Check.True(peerSnap.DoneBytes == 37 && peerSnap.Percent == 37 && peerSnap.TotalBytes == 100,
                "中断行保留恰好已完成进度 / 百分比 / 原始总大小");
            Check.True(File.Exists(peerPart), "发送方取消保留 .part 供续传");
            Check.True(board.IsReceiveInterrupted("up-peer") && !board.IsReceiveActive("up-peer"),
                "中断行可续传但不是活跃接收");
            Check.True(board.IsReceiveCancelled("up-peer"), "取消后的 uploadId 标记拒绝旧继续");
            Check.False(board.CancelReceiveByPeer("up-peer", "s-peer", "c-peer", ShareTransferCancelReason.Peer, out _)
                        == SharePeerCancelResult.Accepted, "重复取消不重复生效");

            ShareTransferHandle peerAgain = board.StartReceive("up-peer", "peer.bin", "手机", 100, 37,
                "s-peer2", "c-peer", () =>
                {
                    try { if (File.Exists(peerPart)) File.Delete(peerPart); return ShareFileCleanupResult.Success; }
                    catch (Exception ex) { return ShareFileCleanupResult.Failed(ex.Message); }
                });
            ShareTransferSnapshot peerActive = board.Snapshot().Single(s => s.Id == peerAgain.Id);
            Check.True(peerActive.State == ShareTransferState.Active && peerActive.DoneBytes == 37
                       && peerActive.CancelReason == ShareTransferCancelReason.None,
                "同一 uploadId 重新开始（init）恢复为 Active 并保留断点进度");
            Check.False(board.IsReceiveInterrupted("up-peer") && board.IsReceiveCancelled("up-peer"),
                "恢复 Active 后清除中断/取消标记");
            peerAgain.Report(55);
            Check.True(board.CancelReceiveByPeer("up-peer", "s-peer2", "c-peer", ShareTransferCancelReason.Peer, out Task peerSettled2)
                       == SharePeerCancelResult.Accepted, "恢复后的会话仍可取消");
            peerSettled2.Wait(1000);
            Check.True(board.Snapshot().Single().State == ShareTransferState.Interrupted
                       && board.Snapshot().Single().DoneBytes == 55,
                "恢复后再次取消保留新的最后进度");
            Check.True(board.CleanupInterruptedReceive(peerAgain.Id), "主机可清理中断行已传分片");
            Check.True(System.Threading.SpinWait.SpinUntil(() => board.Snapshot().All(s => s.Id != peerAgain.Id), 2000),
                "清理已传分片成功后移除中断行");
            Check.False(File.Exists(peerPart), "清理已传分片删除 .part");
            Check.True(finished.LastOrDefault() is { State: ShareTransferState.Cancelled, Error: "split_cleaned" },
                "清理中断分片终态提示 split_cleaned");

            // 空闲回收：无在途请求超时保留待续传行与断点；有在途请求不回收。
            ShareTransferHandle idle = board.StartReceive("up-idle", "idle.bin", "手机", 100, 0,
                "s-idle", "c-idle", null);
            idle.Report(42);
            Check.Equal(0, board.SweepIdleReceives(DateTime.UtcNow, TimeSpan.FromSeconds(10)), "未超时不回收");
            ShareTransferRequestLease? idleLease = idle.TryBeginRequest();
            Check.Equal(0, board.SweepIdleReceives(DateTime.UtcNow.AddMinutes(5), TimeSpan.FromSeconds(10)),
                "有在途请求不回收");
            idleLease!.Dispose();
            Check.Equal(1, board.SweepIdleReceives(DateTime.UtcNow.AddMinutes(5), TimeSpan.FromSeconds(10)),
                "无请求超时标记中断一次");
            ShareTransferSnapshot idleSnap = board.Snapshot().Single(s => s.Id == idle.Id);
            Check.True(idleSnap.State == ShareTransferState.Interrupted && idleSnap.CancelReason == ShareTransferCancelReason.Timeout
                       && idleSnap.DoneBytes == 42,
                "空闲超时保留 Interrupted 行、Timeout 来源与最后进度");
            Check.False(board.IsReceiveActive("up-idle") && board.IsReceiveInterrupted("up-idle"),
                "空闲超时行不再是活跃接收但保留可清理行");
            Check.True(finished.Any(s => s.Id == idle.Id && s.State == ShareTransferState.Interrupted
                                         && s.CancelReason == ShareTransferCancelReason.Timeout),
                "空闲回收终态通知来源是 Timeout");
            Check.True(board.ForgetInterruptedReceive("up-idle"), "连接端清除未完成后可同步移除主机中断行");
            Check.True(board.Snapshot().All(s => s.Id != idle.Id), "同步移除后行消失");

            // 空目录清理：只删空目录，不删非空或父目录。
            string custom = Path.Combine(root, "inbox-custom");
            Directory.CreateDirectory(custom);
            var store = new ShareStore(root);
            store.UseInbox(custom);
            store.EnsurePartialDir();
            Check.True(Directory.Exists(store.PartialDir), "需要时才创建 .partial");
            File.WriteAllText(Path.Combine(store.PartialDir, "x.json"), "{}");
            Check.False(store.TryDeleteEmptyPartialDir(), "非空 .partial 不删除");
            File.Delete(Path.Combine(store.PartialDir, "x.json"));
            Check.True(store.TryDeleteEmptyPartialDir(), "空 .partial 删除");
            Check.False(Directory.Exists(store.PartialDir), "空临时分片目录不残留");
            Check.True(Directory.Exists(custom), "不删除接收目录本身");
            Check.False(store.TryDeleteEmptyPartialDir(), "重复清理幂等");
        }
        finally
        {
            Cleanup(root);
        }
    }

    private static void TransferDiskResiduals()
    {
        string root = TempDir();
        try
        {
            string partialDir = Path.Combine(root, ".partial");
            Directory.CreateDirectory(partialDir);
            string Meta(string id) => Path.Combine(partialDir, id + ".json");
            string Part(string id) => Path.Combine(partialDir, id + ".part");
            string MetaJson(string name, long size, string? clientId, string? fromName = "") =>
                JsonSerializer.Serialize(new { name, size, clientId, fromName });

            var board = new ShareTransferBoard();
            var finished = new List<ShareTransferSnapshot>();
            board.Finished += s => finished.Add(s);

            // 活跃接收即使暂时缺 meta 也不能被判成或清成磁盘残留（任务表已有活跃行）。
            File.WriteAllBytes(Part("active-disk"), new byte[5]);
            board.StartReceive("active-disk", "活跃.bin", "手机", 100, 5, "s-active", "c-active", null);

            // 中断保留行同样不属于磁盘残留；它在等网页续传或主机清理按钮。
            File.WriteAllBytes(Part("interrupted-disk"), new byte[11]);
            ShareTransferHandle interrupted = board.StartReceive("interrupted-disk", "中断.bin", "手机", 100, 11,
                "s-interrupted", "c-interrupted", null);
            Check.True(board.CancelReceiveByPeer("interrupted-disk", "s-interrupted", "c-interrupted",
                           ShareTransferCancelReason.Peer, out _) == SharePeerCancelResult.Accepted,
                "磁盘扫描用例：先产生 Interrupted 保留行");

            // 可续传未完成项（带 ClientId 的 .part + .json），重启后即使任务表没有记录也归网页未完成列表，不列磁盘残留。
            File.WriteAllBytes(Part("resume-pending"), new byte[20]);
            File.WriteAllText(Meta("resume-pending"), MetaJson("可续传.bin", 100, "c-resume", "手机"));

            File.WriteAllBytes(Part("orphan-part"), new byte[7]);
            File.WriteAllText(Meta("orphan-meta"), MetaJson("孤立元数据.bin", 30, "c-other", "其它手机"));
            File.WriteAllBytes(Part("corrupt"), new byte[4]);
            File.WriteAllText(Meta("corrupt"), "{bad-json");
            File.WriteAllBytes(Part("legacy"), new byte[10]);
            File.WriteAllText(Meta("legacy"), MetaJson("旧分片.bin", 50, "", "旧手机"));

            Check.Equal(4, board.SyncDiskResiduals(partialDir),
                "磁盘残留扫描：只列出无主/损坏/旧 meta 分片，排除活跃、中断与可续传项");
            List<ShareTransferSnapshot> snaps = board.Snapshot().ToList();
            Check.True(snaps.Any(s => s.Id == "rx:active-disk" && s.State == ShareTransferState.Active),
                "活跃接收保留 Active，不被扫描覆盖");
            Check.True(snaps.Any(s => s.Id == "rx:interrupted-disk" && s.State == ShareTransferState.Interrupted),
                "待续传行保留 Interrupted，不被扫描覆盖");
            Check.False(snaps.Any(s => s.DiskResidual && s.Id is "rx:active-disk" or "rx:interrupted-disk" or "rx:resume-pending"),
                "活跃 / 中断 / 可续传分片不显示为磁盘残留");
            Check.True(snaps.All(s => !s.DiskResidual || s.State == ShareTransferState.Residual), "磁盘残留行为 Residual 状态");
            ShareTransferSnapshot orphanRow = snaps.Single(s => s.Id == "rx:orphan-part");
            Check.True(orphanRow.Name == "orphan-part" && orphanRow.DoneBytes == 7 && orphanRow.TotalBytes == 0,
                "无 meta 孤儿分片显示 uploadId 与可取得的大小");
            ShareTransferSnapshot legacyRow = snaps.Single(s => s.Id == "rx:legacy");
            Check.True(legacyRow.Name == "旧分片.bin" && legacyRow.DoneBytes == 10 && legacyRow.TotalBytes == 50
                       && legacyRow.Percent == 20 && legacyRow.PeerName == "旧手机",
                "旧 meta（无 ClientId）残留显示名称 / 进度 / 来源");
            ShareTransferSnapshot metaRow = snaps.Single(s => s.Id == "rx:orphan-meta");
            Check.True(metaRow.Name == "孤立元数据.bin" && metaRow.DoneBytes == 0 && metaRow.TotalBytes == 30,
                "孤立 .json 残留显示名称与总量");
            Check.True(snaps.Single(s => s.Id == "rx:corrupt").Name == "corrupt", "损坏 meta 的残留回退显示 uploadId");
            Check.True(File.Exists(Part("active-disk")) && File.Exists(Part("interrupted-disk"))
                       && File.Exists(Part("resume-pending")), "扫描不触碰活跃 / 中断 / 可续传分片");

            // 清理失败：锁定 .part 时保留行与原因；解锁重试后删文件并移除行。
            using (var hold = new FileStream(Part("orphan-part"), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Check.True(board.RetryResidualCleanup(orphanRow.Id), "磁盘残留可点击清理");
                Check.True(System.Threading.SpinWait.SpinUntil(() =>
                        board.Snapshot().Any(s => s.Id == orphanRow.Id && s.State == ShareTransferState.Residual
                                                  && s.Error.Length > 0), 2000),
                    "删除失败保留残留行与失败原因");
                ShareTransferSnapshot failedRow = board.Snapshot().Single(s => s.Id == orphanRow.Id);
                Check.True(failedRow.DiskResidual && failedRow.Error.Contains("orphan-part.part", StringComparison.Ordinal)
                           && File.Exists(Part("orphan-part")), "失败原因可读且文件仍在可重试");
            }
            Check.True(board.RetryResidualCleanup(orphanRow.Id), "解锁后重试删除残留文件");
            Check.True(System.Threading.SpinWait.SpinUntil(() => board.Snapshot().All(s => s.Id != orphanRow.Id), 2000),
                "重试删除成功后残留行移除");
            Check.False(File.Exists(Part("orphan-part")), "重试删除后 .part 消失");

            foreach (string id in new[] { "orphan-meta", "corrupt", "legacy" })
            {
                ShareTransferSnapshot row = board.Snapshot().Single(s => s.Id == "rx:" + id);
                Check.True(board.RetryResidualCleanup(row.Id), "清理磁盘残留：" + id);
                Check.True(System.Threading.SpinWait.SpinUntil(() => board.Snapshot().All(s => s.Id != row.Id), 2000),
                    "清理成功后磁盘残留行移除：" + id);
            }
            Check.False(File.Exists(Meta("orphan-meta")) || File.Exists(Meta("corrupt"))
                        || File.Exists(Meta("legacy")), "清理删除对应 .json / .part");
            Check.True(Directory.Exists(partialDir), "仍有活跃 / 可续传分片时不删除 .partial 目录");
            Check.True(File.Exists(Part("active-disk")) && File.Exists(Part("interrupted-disk"))
                       && File.Exists(Part("resume-pending")), "清理磁盘残留不误删活跃 / 中断 / 可续传文件");

            // 中断行清理失败 -> Residual 可重试 -> 成功后空 .partial 删除。
            string retryDir = Path.Combine(root, "retry-clean", ".partial");
            Directory.CreateDirectory(retryDir);
            string retryPart = Path.Combine(retryDir, "ifail.part");
            string retryMeta = Path.Combine(retryDir, "ifail.json");
            File.WriteAllBytes(retryPart, new byte[3]);
            File.WriteAllText(retryMeta, MetaJson("中断失败.bin", 100, "c-ifail"));
            ShareTransferHandle ifail = board.StartReceive("ifail", "中断失败.bin", "手机", 100, 3, "s-ifail", "c-ifail",
                () => SharePartials.DeleteFiles(retryPart, retryMeta, retryDir));
            Check.True(board.CancelReceiveByPeer("ifail", "s-ifail", "c-ifail", ShareTransferCancelReason.Disconnected, out _)
                       == SharePeerCancelResult.Accepted, "中断清理失败用例：先进入 Interrupted");
            using (var hold = new FileStream(retryPart, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Check.True(board.CleanupInterruptedReceive(ifail.Id), "中断行可点击清理已传分片");
                Check.True(System.Threading.SpinWait.SpinUntil(() =>
                        board.Snapshot().Any(s => s.Id == ifail.Id && s.State == ShareTransferState.Residual
                                                  && s.Error.Length > 0), 2000),
                    "中断行清理失败转入 Residual 保留原因");
                Check.True(File.Exists(retryPart) && !File.Exists(retryMeta), "中断清理失败保留 .part 并尝试删除 .json");
            }
            Check.True(board.RetryResidualCleanup(ifail.Id), "中断清理失败后可重试");
            Check.True(System.Threading.SpinWait.SpinUntil(() => board.Snapshot().All(s => s.Id != ifail.Id), 2000),
                "中断清理重试成功后移除行");
            Check.False(File.Exists(retryPart) || File.Exists(retryMeta) || Directory.Exists(retryDir),
                "中断清理重试后删除 .part/.json 与空 .partial");

            // 独立空目录：只剩一个孤儿分片；外部删掉另一个分片会从任务表消失；清掉最后一个后删空目录。
            string emptyDir = Path.Combine(root, "empty-dir", ".partial");
            Directory.CreateDirectory(emptyDir);
            string onlyPart = Path.Combine(emptyDir, "only.part");
            string gonePart = Path.Combine(emptyDir, "gone.part");
            File.WriteAllBytes(onlyPart, new byte[6]);
            File.WriteAllBytes(gonePart, new byte[2]);
            Check.Equal(2, board.SyncDiskResiduals(emptyDir), "空目录用例：扫描出两个无主分片");
            ShareTransferSnapshot goneRow = board.Snapshot().Single(s => s.Id == "rx:gone");
            File.Delete(gonePart);
            Check.Equal(1, board.SyncDiskResiduals(emptyDir), "外部删掉分片后刷新只剩一项");
            Check.True(board.Snapshot().All(s => s.Id != goneRow.Id), "不存在的磁盘残留自动从任务表移除");
            ShareTransferSnapshot onlyRow = board.Snapshot().Single(s => s.Id == "rx:only");
            Check.True(board.RetryResidualCleanup(onlyRow.Id), "清理最后一个磁盘残留分片");
            Check.True(System.Threading.SpinWait.SpinUntil(() => board.Snapshot().All(s => s.Id != onlyRow.Id), 2000),
                "最后一个残留清理后行移除");
            Check.False(File.Exists(onlyPart) || Directory.Exists(emptyDir), "清理成功后删除空 .partial 目录");

            board.CancelAllNetwork();
            Check.True(board.Snapshot().Any(s => s.Id == interrupted.Id && s.State == ShareTransferState.Interrupted),
                "停止 / 重启共享服务保留中断待续传行");
            Check.True(File.Exists(Part("interrupted-disk")), "停止服务不删除待续传行对应的分片");
            Check.True(board.ForgetInterruptedReceive("interrupted-disk"), "清理完毕后中断行仍可由网页清除同步");
        }
        finally
        {
            Cleanup(root);
        }
    }

    private static void ConfigRules()
    {
        SettingsFile Ok(long bytes, string device = "") => new()
        {
            Share = new ShareOptions { MaxUploadBytes = bytes, DeviceName = device },
        };

        List<ConfigIssue> negative = ConfigFieldRules.ValidateSettings(Ok(-1));
        Check.True(negative.Any(i => i.Path == "/share/maxUploadBytes"), "负数上限报 /share/maxUploadBytes");
        Check.False(ConfigFieldRules.ValidateSettings(Ok(0)).Any(i => i.Path == "/share/maxUploadBytes"),
            "0 = 不限通过校验");
        Check.False(ConfigFieldRules.ValidateSettings(Ok(64L * 1024 * 1024 * 1024))
            .Any(i => i.Path == "/share/maxUploadBytes"), "64 GiB 通过校验（没有 4096 硬顶）");
        Check.True(ConfigFieldRules.ValidateSettings(Ok(1, new string('名', 41)))
            .Any(i => i.Path == "/share/deviceName"), "主机昵称超 40 报错");
        Check.True(ConfigFieldRules.ValidateSettings(Ok(1, "a\nb"))
            .Any(i => i.Path == "/share/deviceName"), "主机昵称控制字符报错");

        SettingsFile file = Ok(0, " 我的主机 ");
        ConfigFieldRules.NormalizeSettings(file);
        Check.Equal(0L, file.Share.MaxUploadBytes, "归一保留 0 = 不限");
        Check.Equal("我的主机", file.Share.DeviceName, "昵称归一去掉两头空白");

        SettingsFile neg = Ok(-5);
        ConfigFieldRules.NormalizeSettings(neg);
        Check.Equal(ShareOptions.DefaultMaxUploadBytes, neg.Share.MaxUploadBytes, "归一负值回落默认 4 GiB");
    }

    private static void InboundModes()
    {
        // 三档的键就是配置里存的字（英文），中文名只在界面上用。
        Check.Equal("allow", ShareInbound.allow.ToString(), "默认档的键");
        Check.Equal("confirm", ShareInbound.confirm.ToString(), "需确认的键");
        Check.Equal("block", ShareInbound.block.ToString(), "不接受的键");

        IReadOnlyList<KeyValuePair<ShareInbound, string>> choices = ShareOptions.InboundChoices;
        Check.Equal(3, choices.Count, "下拉三项");
        Check.Equal("自动接收", choices[0].Value, "第一项文案");
        Check.Equal("需要确认", choices[1].Value, "第二项文案");
        Check.Equal("不接受", choices[2].Value, "第三项文案");
        Check.True(choices.All(c => Enum.IsDefined(c.Key)), "选项键都是合法枚举值");

        foreach (ShareInbound mode in Enum.GetValues<ShareInbound>())
        {
            Check.True(ShareOptions.DescribeInbound(mode).Length > 0, mode + " 有一句说明");
            Check.True(ShareOptions.LabelInbound(mode).Length > 0, mode + " 有日志短名");
        }

        Check.Equal(ShareInbound.allow, new ShareOptions().Inbound, "默认直接收（升级后老配置不动也不拦）");
        Check.Equal(ShareInbound.confirm,
            new ShareOptions { Inbound = ShareInbound.confirm }.Normalized().Inbound, "归一保留档位");
        Check.Equal(ShareInbound.allow,
            new ShareOptions { Inbound = (ShareInbound)99 }.Normalized().Inbound, "越界的档位回落自动接收");

        // settings.json 里存的是英文键（不是 0/1/2），与 LTools.example.json 一致。
        Check.Equal("\"confirm\"", JsonSerializer.Serialize(ShareInbound.confirm), "落盘是英文键");
        Check.Equal(ShareInbound.block, JsonSerializer.Deserialize<ShareInbound>("\"block\""), "读回英文键");
    }

    private static void InboxDirs()
    {
        Check.Equal("", ShareOptions.NormalizeDir(""), "空串 = 跟着数据根");
        Check.Equal("", ShareOptions.NormalizeDir("   "), "空白也算空");

        string abs = Path.Combine(Path.GetTempPath(), "ltools-share-inbox");
        Check.Equal(abs, ShareOptions.NormalizeDir(" " + abs + " "), "绝对路径留下（去掉两头空白）");
        Check.Equal("", ShareOptions.NormalizeDir("relative\\inbox"), "相对路径丢掉");
        Check.Equal("", new ShareOptions { InboxDir = "x" }.Normalized().InboxDir, "归一也丢相对路径");
        Check.Equal(abs, new ShareOptions { InboxDir = abs }.Normalized().InboxDir, "归一保留绝对路径");

        string root = TempDir();
        string custom = Path.Combine(root, "custom-inbox");
        try
        {
            var store = new ShareStore(root);
            string defaultInbox = Path.Combine(root, "inbox");
            Check.Equal(defaultInbox, store.InboxDir, "默认是 <数据根>/inbox");
            Check.Equal(Path.Combine(defaultInbox, ".partial"), store.PartialDir, "未完成分片跟着 inbox");

            store.UseInbox(custom);
            Check.Equal(custom, store.InboxDir, "换成自定义目录");
            Check.True(store.PartialDir.StartsWith(custom, StringComparison.OrdinalIgnoreCase),
                "分片目录也跟着挪");

            store.EnsureLayout();
            string path = store.AddInboxText("接收的文字");
            Check.True(path.StartsWith(custom, StringComparison.OrdinalIgnoreCase), "接收的文字落自定义目录");
            Check.Equal(1, store.Inbox().Count, "「接收」列的是自定义目录");
            Check.False(File.Exists(Path.Combine(defaultInbox, Path.GetFileName(path))), "默认目录里没有它");

            store.UseInbox("");
            Check.Equal(defaultInbox, store.InboxDir, "空 = 回默认");
            Check.Equal(Path.Combine(defaultInbox, ".partial"), store.PartialDir, "分片目录也回默认");

            // 选目录时先探一次可写：能建、能写才算数（探针写完就删）。
            string fresh = Path.Combine(root, "fresh-inbox");
            Check.True(ShareStore.CheckInboxDir(fresh) == null, "能建出来的目录判为可写");
            Check.True(Directory.Exists(fresh), "探针顺手把目录建好");
            Check.False(Directory.EnumerateFiles(fresh).Any(), "探针文件删掉了");

            string blocker = Path.Combine(root, "not-a-dir");
            File.WriteAllText(blocker, "x");
            Check.True(ShareStore.CheckInboxDir(Path.Combine(blocker, "sub")) != null,
                "文件下面建不出目录 = 写不进去");
        }
        finally
        {
            Cleanup(root);
        }
    }

    private static void Addresses()
    {
        Check.Equal(3, LanAddress.Rank("192.168.1.7"), "192.168 最高");
        Check.Equal(2, LanAddress.Rank("10.1.2.3"), "10 次之");
        Check.Equal(1, LanAddress.Rank("172.16.0.1"), "企业网最后");

        // 列清单的口径照 LocalSend：除回环与链接本地外全列，虚拟网卡 / VPN 也算
        Check.True(LanAddress.IsListable(IPAddress.Parse("192.168.110.31")), "家里的 WLAN 地址");
        Check.True(LanAddress.IsListable(IPAddress.Parse("192.168.100.1")), "VMware 虚拟网卡也算一块");
        Check.True(LanAddress.IsListable(IPAddress.Parse("100.82.124.82")), "Tailscale 地址也算一块");
        Check.True(LanAddress.IsListable(IPAddress.Parse("198.18.0.1")), "代理 TUN 地址也算一块");
        Check.False(LanAddress.IsListable(IPAddress.Parse("127.0.0.1")), "回环不列");
        Check.False(LanAddress.IsListable(IPAddress.Parse("169.254.122.42")), "169.254 链接本地不列");
        Check.False(LanAddress.IsListable(IPAddress.Parse("::1")), "IPv6 回环不列");
        Check.False(LanAddress.IsListable(IPAddress.Parse("fe80::1")), "IPv6 链路本地不列");
    }

    /// <summary>
    /// 共享动作的设置入口：非法值在落盘 / 重启服务之前就要拒绝（否则会写坏 settings.json，
    /// 并把服务用错误配置拉起来）。这里只断言拒绝路径，不碰真实设置。
    /// </summary>
    private static void ActionConfigureValidation()
    {
        Check.Throws<ActionException>(() => ShareActions.Configure(
            new ShareConfigureRequest("keep", 80, null, null, null, false)), "端口超范围要拒绝");
        Check.Throws<ActionException>(() => ShareActions.Configure(
            new ShareConfigureRequest("bogus", null, null, null, null, false)), "接收方式不认识要拒绝");
        Check.Throws<ActionException>(() => ShareActions.Configure(
            new ShareConfigureRequest("keep", null, -2L, null, null, false)), "单文件上限小于 -1 要拒绝");
        Check.Throws<ActionException>(() => ShareActions.Configure(
            new ShareConfigureRequest("keep", null, null, "maybe", null, false)), "令牌开关不认识要拒绝");
        Check.Throws<ActionException>(() => ShareActions.Configure(
            new ShareConfigureRequest("keep", null, null, null, "not\\absolute", false)),
            "接收目录不是绝对路径要拒绝");
        Check.Throws<ActionException>(() => ShareActions.Configure(
            new ShareConfigureRequest("keep", -1, null, null, null, false)), "端口负数要拒绝");
        Check.Throws<ActionException>(() => ShareActions.Configure(
            new ShareConfigureRequest("keep", -1, null, null, null, false)), "端口负数要拒绝");
        Check.Throws<ActionException>(() => ShareActions.List("bogus"), "「哪一组」不认识要拒绝");
        Check.Throws<ActionException>(() => ShareActions.Remove("bogus", "x", null), "删除时「哪一组」不认识要拒绝");
    }

    /// <summary>
    /// 共享动作的取消传输：参数校验、id 优先 / 名称次之、Active 取消 / Interrupted 清理分片 /
    /// Residual 重试删除残留；与 ShareSmoke 的任务状态流转保持同一口径。
    /// </summary>
    private static void ActionCancelTransfer()
    {
        string root = TempDir();
        try
        {
            var board = new ShareTransferBoard();

            ActionException empty = Check.Throws<ActionException>(
                () => ShareActions.CancelTransfer("", "  ", board), "取消传输空参数要拒绝");
            Check.Equal(ActionErrorKind.precondition, empty.Kind, "空参数是 precondition");

            ActionException missing = Check.Throws<ActionException>(
                () => ShareActions.CancelTransfer("rx:missing", null, board), "找不到任务要拒绝");
            Check.Equal(ActionErrorKind.notFound, missing.Kind, "找不到任务是 notFound");
            ActionException missingName = Check.Throws<ActionException>(
                () => ShareActions.CancelTransfer(null, "不存在.bin", board), "找不到任务名要拒绝");
            Check.Equal(ActionErrorKind.notFound, missingName.Kind, "找不到任务名是 notFound");

            // Active：按 id 取消；id 优先于同名名称。
            ShareTransferHandle active = board.StartReceive("cancel-active", "active.bin", "手机", 100, 0,
                "s-active", "c-active", null);
            ShareCancelTransferReply byId = ShareActions.CancelTransfer(active.Id, "active.bin", board);
            Check.True(byId is { Ok: true, NotFound: false, Accepted: true, State: "cancelling" },
                "Active 任务按 id 取消（id 优先）");
            Check.True(byId.Id == "rx:cancel-active" && byId.Name == "active.bin", "回执带回任务 id 与名称");

            // Interrupted：按名称清理已传分片，清理成功后行移除、文件删除。
            string interruptedPart = Path.Combine(root, "interrupted.part");
            File.WriteAllBytes(interruptedPart, new byte[3]);
            ShareTransferHandle interrupted = board.StartReceive("cancel-interrupted", "report.bin", "手机", 100, 3,
                "s-int", "c-int", () =>
                {
                    try
                    {
                        if (File.Exists(interruptedPart)) File.Delete(interruptedPart);
                        return ShareFileCleanupResult.Success;
                    }
                    catch (Exception ex)
                    {
                        return ShareFileCleanupResult.Failed(ex.Message);
                    }
                });
            interrupted.MarkPeerStopped(ShareTransferCancelReason.Peer);
            Check.True(board.Snapshot().Single(s => s.Id == interrupted.Id).State == ShareTransferState.Interrupted,
                "取消传输用例：先产生 Interrupted 行");
            ShareCancelTransferReply byName = ShareActions.CancelTransfer(null, "report.bin", board);
            Check.True(byName is { Accepted: true, Id: "rx:cancel-interrupted", State: "cleaning" },
                "Interrupted 按名称接受清理已传分片");
            Check.True(SpinWait.SpinUntil(() => board.Snapshot().All(s => s.Id != interrupted.Id), 2000),
                "清理已传分片成功后移除行");
            Check.False(File.Exists(interruptedPart), "清理已传分片删除 .part");

            // Residual：磁盘残留分片重试删除残留文件。
            string partialDir = Path.Combine(root, "residual", ".partial");
            Directory.CreateDirectory(partialDir);
            string residualPart = Path.Combine(partialDir, "leftover.part");
            File.WriteAllBytes(residualPart, new byte[4]);
            Check.Equal(1, board.SyncDiskResiduals(partialDir), "扫描出磁盘残留分片");
            string residualId = board.Snapshot().Single(s => s.Name == "leftover").Id;
            Check.True(board.Snapshot().Single(s => s.Id == residualId).State == ShareTransferState.Residual,
                "磁盘残留行是 Residual");
            ShareCancelTransferReply residual = ShareActions.CancelTransfer(residualId, null, board);
            Check.True(residual is { Accepted: true, State: "cleaning" }, "Residual 接受重试删除残留文件");
            Check.True(SpinWait.SpinUntil(() => board.Snapshot().All(s => s.Id != residualId), 2000),
                "残留文件删除成功后移除行");
            Check.False(File.Exists(residualPart), "残留文件已删除");
        }
        finally
        {
            Cleanup(root);
        }
    }

    private static string TempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "ltools-share-selftest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void Cleanup(string dir)
    {
        try { Directory.Delete(dir, recursive: true); } catch { /* 测试目录，删不掉不影响结果 */ }
    }
}
