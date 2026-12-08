using System;
using System.Collections.Generic;
using System.IO;
using LTools.Core.Actions;
using LTools.Core.Api;
using LTools.Core.Web;

namespace LTools.Core.SelfTest;

/// <summary>
/// Web 应用的纯逻辑：密码编码 / 校验、用户名归一、应用凭据与对外规则、配置归一、会话表、审计行。
/// 真 Kestrel 收发、登录 Cookie、SSE 靠 <c>tests/WebAppSmoke</c>。
/// </summary>
internal static class WebSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("web", "Web 密码：编码 / 校验 / 随机密码", Passwords));
        cases.Add(new("web", "Web 用户名归一：空白 / 分隔符 / 超长", UserNames));
        cases.Add(new("web", "Web 应用凭据：首次准备 / 登录校验 / 局域网规则", Access));
        cases.Add(new("web", "Web 设置：端口 / 应用 key / 结构归一", Settings));
        cases.Add(new("web", "Web 会话表：过期 / 上限 / 按用户清 / 数据隔离", Sessions));
        cases.Add(new("web", "Web 审计：单行 JSON / 轮转 / 不写凭据", Audit));
    }

    private static void Passwords()
    {
        string encoded = WebPassword.Encode("正确的马 电池 staple", iterations: 2_000);

        Check.True(WebPassword.IsEncoded(encoded), "编码带 pbkdf2-sha256 前缀");
        Check.Equal(4, encoded.Split('$').Length, "编码是 前缀$迭代$盐$哈希 四段");
        Check.True(WebPassword.Verify("正确的马 电池 staple", encoded), "同一个密码校验通过");
        Check.False(WebPassword.Verify("错的", encoded), "错密码不通过");
        Check.False(WebPassword.Verify("", encoded), "空密码不通过");
        Check.False(WebPassword.Verify("x", null), "没有编码不通过");
        Check.False(WebPassword.Verify("x", "plain-text"), "明文当编码不通过");
        Check.False(WebPassword.Verify("x", "pbkdf2-sha256$2000$!!!$!!!"), "坏 base64 不通过");
        Check.False(WebPassword.Verify("x", "pbkdf2-sha256$999999999999$c2FsdA==$aGFzaA=="), "迭代次数越界不通过");
        Check.NotEqual(encoded, WebPassword.Encode("正确的马 电池 staple", iterations: 2_000), "同一密码两次编码不同（盐不同）");
        Check.Throws<ArgumentException>(() => WebPassword.Encode(""), "空密码编不出来");

        Check.False(WebPassword.IsEncoded(""), "空串不算编码");
        Check.False(WebPassword.IsEncoded(null), "null 不算编码");

        string generated = WebPassword.New();
        Check.Equal(12, generated.Length, "默认随机密码 12 位");
        Check.Equal(20, WebPassword.New(20).Length, "可以指定长度");
        Check.NotEqual(WebPassword.New(), WebPassword.New(), "每次生成的密码不同");
        Check.False(generated.Contains('0') || generated.Contains('1') || generated.Contains('l') || generated.Contains('o'),
            "随机密码不含易混字符");
        Check.True(WebPassword.Verify(generated, WebPassword.Encode(generated, iterations: 2_000)), "随机密码能原样校验");
    }

    private static void UserNames()
    {
        Check.Equal("alice", WebUser.NormalizeName("  alice  "), "去掉首尾空白");
        Check.Equal("小明", WebUser.NormalizeName("小明"), "中文名可以用");
        Check.Equal(new string('a', 32), WebUser.NormalizeName(new string('a', 32)), "32 位是上限");
        Check.True(WebUser.NormalizeName("") is null, "空名字不行");
        Check.True(WebUser.NormalizeName(null) is null, "null 不行");
        Check.True(WebUser.NormalizeName(new string('a', 33)) is null, "超长不行");
        Check.True(WebUser.NormalizeName("a b") is null, "名字里不能有空白");
        Check.True(WebUser.NormalizeName("a/b") is null, "不能有路径分隔符");
        Check.True(WebUser.NormalizeName("a\\b") is null, "不能有反斜杠");
        Check.True(WebUser.NormalizeName("a:b") is null, "不能有冒号");
        Check.True(WebUser.NormalizeName("a$b") is null, "不能有 $（会撞密码编码的分隔符）");
        Check.True(WebUser.NormalizeName("a\tb") is null, "不能有控制字符");
    }

    private static void Access()
    {
        var access = new WebAppAccess();
        Check.Equal(WebAuthMode.Password, access.Auth, "默认单密码");
        Check.False(access.HasPassword, "还没设过密码");

        Check.True(access.Prepare(1_000), "首次准备有改动");
        Check.True(access.Token.StartsWith("wa_", StringComparison.Ordinal), "应用令牌带 wa_ 前缀");
        Check.Equal(3 + 64, access.Token.Length, "令牌 = 前缀 + 32 字节十六进制");
        Check.True(access.HasPassword, "单密码模式自动生成了密码（不会静默无密码）");
        Check.Equal(1_000, access.CreatedAt, "记下创建时间");
        Check.False(access.Prepare(1_000), "再准备一次没有改动");
        Check.True(access.CheckReady(allowLanGlobally: false) is null, "本机 + 单密码就绪");
        Check.NotEqual(access.Token, access.MaskedToken, "回执里打码");
        Check.False(access.VerifyPassword(""), "空密码登录失败");
        Check.False(access.VerifyPassword(null), "没密码登录失败");

        access.AllowLan = true;
        Check.Contains(access.CheckReady(allowLanGlobally: false), "局域网", "全局没开时拒绝对外");
        Check.True(access.CheckReady(allowLanGlobally: true) is null, "全局开了 + 单密码可以对外");

        access.Auth = WebAuthMode.None;
        Check.Contains(access.CheckReady(allowLanGlobally: true), "匿名", "局域网匿名要额外许可");
        access.AllowAnonymousLan = true;
        Check.True(access.CheckReady(allowLanGlobally: true) is null, "显式许可匿名后放行");
        access.AllowLan = false;
        Check.True(access.CheckReady(allowLanGlobally: false) is null, "只绑本机时无密码也放行");

        var users = new WebAppAccess { Auth = WebAuthMode.Users };
        users.Prepare(2_000);
        Check.Contains(users.CheckReady(allowLanGlobally: false), "用户", "多用户没有 operator 不放行");
        Check.True(users.AddUser("a b", WebRole.Operator, "pw", 2_000) is null, "非法用户名加不进去");
        WebUser? alice = users.AddUser("Alice", WebRole.Operator, "pw-1", 2_000);
        Check.True(alice is not null, "加一个 operator");
        Check.True(users.AddUser("alice", WebRole.Viewer, "pw-2", 2_000) is null, "重名（大小写不敏感）加不进去");
        Check.Equal(1, users.OperatorCount, "operator 计数");
        Check.True(users.CheckReady(allowLanGlobally: false) is null, "有 operator 就绪");
        Check.True(users.FindUser("ALICE") is not null, "登录查找不区分大小写");
        Check.True(users.FindUser(" alice ") is not null, "查找时去掉首尾空白");
        Check.True(alice!.Verify("pw-1"), "用户密码能校验");
        Check.False(alice.Verify("pw-2"), "错密码不通过");
        Check.False(users.FindUser("nobody") is not null, "没这个人查不到");

        Check.True(users.SetUserDisabled("alice", true), "禁用用户");
        Check.True(users.FindUser("alice") is null, "禁用后登录查不到");
        Check.Equal(0, users.OperatorCount, "禁用后没有可执行用户");
        Check.Contains(users.CheckReady(allowLanGlobally: false), "用户", "禁用 operator 后又不能对外");
        Check.True(users.SetUserDisabled("ALICE", false), "重新启用");
        Check.True(users.SetUserPassword("alice", "new-pw"), "重置用户密码");
        Check.True(users.FindUser("alice")!.Verify("new-pw"), "新密码生效");
        Check.False(users.FindUser("alice")!.Verify("pw-1"), "旧密码失效");
        Check.True(users.SetUserRole("alice", WebRole.Viewer), "改角色");
        Check.Equal(0, users.OperatorCount, "viewer 不算可执行用户");
        Check.False(users.SetUserRole("nobody", WebRole.Viewer), "改不存在的用户返回 false");
        Check.True(users.RemoveUser("ALICE"), "删用户（大小写不敏感）");
        Check.False(users.RemoveUser("nobody"), "删不存在的用户返回 false");

        var messy = new WebAppAccess { Password = "not-a-hash" };
        messy.Users["Bob"] = new WebUser { Name = "bob", Password = "plain" };
        messy.Users[""] = new WebUser { Name = "" };
        Check.True(messy.Normalize(), "有垃圾要改");
        Check.Equal("", messy.Password, "不是本模块写的密码串清掉");
        Check.Equal("", messy.Users["bob"].Password, "用户密码串也清掉");
        Check.Equal("Bob", messy.Users["bob"].Name, "用户名按 key 归位");
        Check.True(messy.Users.ContainsKey("BOB"), "用户表大小写不敏感");
        Check.Equal(1, messy.Users.Count, "空用户名丢掉");
        Check.False(messy.Normalize(), "收拾过就不再改");
    }

    private static void Settings()
    {
        Check.Equal(18768, WebSettings.DefaultPort, "默认端口 18768");
        Check.True(WebSettings.DefaultPort != ApiSettings.DefaultPort, "与本地接口端口分开，两个服务能同时开");
        Check.Equal(WebSettings.DefaultPort, WebSettings.NormalizePort(80), "80 太低，归到默认");
        Check.Equal(1024, WebSettings.NormalizePort(1024), "1024 是下限");
        Check.Equal(65535, WebSettings.NormalizePort(65535), "65535 是上限");
        Check.Equal(WebSettings.DefaultPort, WebSettings.NormalizePort(65536), "越界归到默认");
        Check.True(WebSettings.PathOnDisk.EndsWith(Path.Combine("api", "web.json"), StringComparison.OrdinalIgnoreCase),
            "配置落在 api/ 下（不进备份）");

        Check.True(WebSettings.IsAppKey("demo"), "小写字母 key");
        Check.True(WebSettings.IsAppKey("A_b-9"), "大小写 / 下划线 / 连字符都行");
        Check.True(WebSettings.IsAppKey(new string('a', 64)), "64 位是上限");
        Check.False(WebSettings.IsAppKey(new string('a', 65)), "超长 key 不行");
        Check.False(WebSettings.IsAppKey(""), "空 key 不行");
        Check.False(WebSettings.IsAppKey(null), "null key 不行");
        Check.False(WebSettings.IsAppKey("a/b"), "不能有斜杠（要当 URL 段和目录名）");
        Check.False(WebSettings.IsAppKey("a b"), "不能有空格");
        Check.False(WebSettings.IsAppKey("应用"), "不做中文 key（URL 段要稳定）");

        var settings = new WebSettings { Port = 80 };
        settings.Apps["ok"] = new WebAppAccess();
        settings.Apps["bad/key"] = new WebAppAccess();
        Check.True(settings.Normalize(), "结构归一有改动");
        Check.Equal(WebSettings.DefaultPort, settings.Port, "端口归位");
        Check.True(settings.Apps.ContainsKey("ok"), "合法 key 保留");
        Check.False(settings.Apps.ContainsKey("bad/key"), "非法 key 丢掉");
        Check.False(settings.Normalize(), "再归一没有改动");

        WebAppAccess created = settings.FindOrCreateApp("ok", 5);
        Check.True(ReferenceEquals(created, settings.Apps["ok"]), "同一个 key 拿同一份凭据");
        Check.Equal(5, settings.FindOrCreateApp("new", 5).CreatedAt, "新应用带创建时间");
        Check.True(settings.RemoveApp("new"), "删应用凭据");
        Check.False(settings.RemoveApp("new"), "再删返回 false");
        Check.False(settings.Enabled, "总开关默认关");
        Check.False(settings.AllowLan, "默认只绑本机");
        Check.Equal(WebTlsMode.Off, settings.Tls, "默认 HTTP");
    }

    private static void Sessions()
    {
        var store = new WebSessionStore(maxPerApp: 2, idleMs: 1_000);
        WebSession a = store.Create("app", "alice", WebRole.Operator, 0);

        Check.Equal(64, a.Id.Length, "会话 Id 是 32 字节十六进制");
        Check.Equal(32, a.Csrf.Length, "CSRF 是 16 字节十六进制");
        Check.True(a.CanRun, "operator 能调事件");
        Check.True(store.Get(a.Id, 500) is not null, "没过期能取到");
        Check.True(store.Get(a.Id, 1_600) is null, "空闲超时取不到");
        Check.Equal(0, store.CountFor("app"), "过期会话被清掉");

        WebSession b = store.Create("app", null, WebRole.Viewer, 2_000);
        Check.False(b.CanRun, "viewer 不能调事件");
        Check.True(b.User is null, "匿名会话没有用户名（审计写 anonymous）");

        WebSession c = store.Create("app", "bob", WebRole.Operator, 2_100);
        WebSession d = store.Create("app", "carol", WebRole.Operator, 2_200);
        Check.Equal(2, store.CountFor("app"), "每应用会话数有上限");
        Check.True(store.Get(b.Id, 2_200) is null, "最久没动的被挤掉");
        Check.True(store.Get(d.Id, 2_200) is not null, "新会话在");
        Check.True(store.Get(c.Id, 2_200) is not null, "另一个还在");

        Check.Equal(1, store.RemoveForUser("app", "BOB"), "按用户清（大小写不敏感）");
        Check.Equal(1, store.CountFor("app"), "清掉一个");
        Check.Equal(1, store.Clear("app"), "按应用全清");
        Check.Equal(0, store.Count, "一个不剩");

        var initial = new Dictionary<string, Value> { ["kw"] = Value.FromText("初始") };
        WebSession x = store.Create("app", null, WebRole.Operator, 3_000, initial);
        WebSession y = store.Create("app", null, WebRole.Operator, 3_000, initial);
        Check.Equal("初始", x.Data["kw"].AsText(), "初始数据带进会话");
        x.Data["kw"] = Value.FromText("x 改的");
        Check.Equal("初始", y.Data["kw"].AsText(), "每个会话各有一份数据");
        Check.True(x.Data.ContainsKey("KW"), "数据键大小写不敏感（与 ui.xaml 一致）");

        Check.True(store.Remove(x.Id), "删会话");
        Check.False(store.Remove(x.Id), "重复删返回 false");
        Check.False(store.Remove(""), "空 Id 删不掉");
        Check.Equal(1, store.List("app").Count, "按应用列会话");
        Check.Equal(1, store.Purge(10_000), "批量清过期");
    }

    private static void Audit()
    {
        var entry = new WebAuditEntry(0, "demo", null, "search", "ok", 12, "127.0.0.1", null);
        string line = WebAudit.Line(entry);

        Check.Contains(line, "\"app\":\"demo\"", "审计行带应用 key");
        Check.Contains(line, "\"event\":\"search\"", "审计行带事件名");
        Check.Contains(line, "\"user\":\"anonymous\"", "匿名审计写 anonymous");
        Check.Contains(line, "\"at\":\"1970-01-01T00:00:00.000Z\"", "时间写 ISO 8601 UTC");
        Check.NotContains(line, "password", "审计行不写密码字段");
        Check.NotContains(line, "token", "审计行不写令牌字段");
        Check.False(line.Contains('\n'), "一条记录只有一行");

        string dir = Path.Combine(Path.GetTempPath(), "ltools-web-audit-" + Guid.NewGuid().ToString("N"));
        try
        {
            string path = Path.Combine(dir, "web-audit.jsonl");
            string rotated = Path.ChangeExtension(path, ".1.jsonl");
            var audit = new WebAudit(path, maxBytes: 1_024);

            audit.Append(entry);
            audit.Append(entry with { User = "alice", Event = "login" });
            string[] lines = File.ReadAllLines(path);
            Check.Equal(2, lines.Length, "追加两行");
            Check.True(lines[0].StartsWith('{') && lines[0].EndsWith('}'), "一行一条 JSON");
            Check.Contains(lines[1], "\"user\":\"alice\"", "第二条带用户名");

            for (int i = 0; i < 40 && !File.Exists(rotated); i++) audit.Append(entry);
            Check.True(File.Exists(rotated), "超过上限轮转到 web-audit.1.jsonl");
            Check.True(new FileInfo(path).Length <= 1_024, "轮转后新文件不超过上限");
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { /* 临时目录删不掉不影响结论 */ }
        }
    }
}
