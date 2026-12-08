using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LTools.Core.Actions;
using LTools.Core.Api;
using LTools.Core.Web;
using LTools.Features.UserUi;
using LTools.Features.Web;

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
        cases.Add(new("web", "Web 登录模式 / 角色 / 设置默认值", Modes));
        cases.Add(new("web", "Web 页面解析：事件 / 绑定 / 列表 / 指令白名单", ParsesHtml));
        cases.Add(new("web", "Web 事件 DSL：sub / action / set / close", Handlers));
        cases.Add(new("web", "Web 页面校验：子动作引用 / 非法写法", Validates));
        cases.Add(new("web", "Web 取消的「对外范围」参数：只提醒，不挡运行", LegacyAccessArg));
        cases.Add(new("web", "Web 子动作引用：提取 / 改名改写", References));
        cases.Add(new("web", "共享事件会话：set / close / 表单合并", SharedSession));
    }

    private static void Modes()
    {
        Check.Equal(WebAuthMode.Password, WebAuthModes.Parse(null), "不写就按单密码");
        Check.Equal(WebAuthMode.None, WebAuthModes.Parse("none"), "none");
        Check.Equal(WebAuthMode.Users, WebAuthModes.Parse(" USERS "), "users 大小写 / 空白不敏感");
        Check.Equal(WebAuthMode.Password, WebAuthModes.Parse("hack"), "认不出回落单密码");
        Check.Equal("users", WebAuthModes.Name(WebAuthMode.Users), "写回英文键");
        Check.Equal(WebRole.Viewer, WebAuthModes.ParseRole("viewer"), "viewer");
        Check.Equal(WebRole.Operator, WebAuthModes.ParseRole("hack"), "认不出按可执行");
        Check.Equal("operator", WebAuthModes.Name(WebRole.Operator), "角色英文键");
        Check.Equal("viewer", WebAuthModes.Name(WebRole.Viewer), "只读角色英文键");

        var settings = new WebSettings();
        Check.False(settings.Enabled, "Web 应用总开关默认关");
        Check.False(settings.AllowLan, "默认不开局域网");
        Check.Equal(WebTlsMode.Off, settings.Tls, "默认 HTTP");
        Check.Equal(0, settings.Apps.Count, "默认没有应用凭据");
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

        string? generated = access.TakeGeneratedPassword();
        Check.True(generated is { Length: >= 6 }, "自动生成的密码能取出来给管理器显示");
        Check.True(access.VerifyPassword(generated), "取出来的就是刚设的那个密码");
        Check.True(access.TakeGeneratedPassword() is null, "取过一次就清空");
        access.SetPassword("mine-123");
        Check.True(access.VerifyPassword("mine-123"), "自己定的密码能登录");
        Check.True(access.TakeGeneratedPassword() is null, "自己设密码后不再展示自动生成的那份");

        var anon = new WebAppAccess { Auth = WebAuthMode.None };
        anon.Prepare(3_000);
        Check.True(anon.TakeGeneratedPassword() is null, "无密码模式不会生成密码");

        // 管理器改的是盘上那份；运行中的实例握着 serve 时那份，必须同步过去，否则新密码登不上。
        var live = new WebAppAccess();
        live.Prepare(4_000);
        string? liveInitial = live.TakeGeneratedPassword();
        var edited = new WebAppAccess();
        edited.Prepare(5_000);
        edited.SetPassword("123456");
        edited.ResetToken();
        live.CopyFrom(edited);
        Check.True(live.VerifyPassword("123456"), "改过的密码立刻对运行中的实例生效");
        Check.False(live.VerifyPassword(liveInitial), "旧密码不再通过");
        Check.Equal(edited.Token, live.Token, "重置的令牌同步到运行中的实例");

        Check.False(access.Prepare(1_000), "再准备一次没有改动");
        Check.True(access.CheckReady() is null, "单密码就绪");
        Check.NotEqual(access.Token, access.MaskedToken, "回执里打码");
        Check.False(access.VerifyPassword(""), "空密码登录失败");
        Check.False(access.VerifyPassword(null), "没密码登录失败");

        // 局域网只认全局那一个开关：应用不再自己要求「对外」，也不要求「匿名许可」。
        access.Auth = WebAuthMode.None;
        Check.True(access.CheckReady() is null, "无密码也放行（对外与否由全局开关决定）");

        var users = new WebAppAccess { Auth = WebAuthMode.Users };
        users.Prepare(2_000);
        Check.Contains(users.CheckReady(), "用户", "多用户没有 operator 不放行");
        Check.True(users.AddUser("a b", WebRole.Operator, "pw", 2_000) is null, "非法用户名加不进去");
        WebUser? alice = users.AddUser("Alice", WebRole.Operator, "pw-1", 2_000);
        Check.True(alice is not null, "加一个 operator");
        Check.True(users.AddUser("alice", WebRole.Viewer, "pw-2", 2_000) is null, "重名（大小写不敏感）加不进去");
        Check.Equal(1, users.OperatorCount, "operator 计数");
        Check.True(users.CheckReady() is null, "有 operator 就绪");
        Check.True(users.FindUser("ALICE") is not null, "登录查找不区分大小写");
        Check.True(users.FindUser(" alice ") is not null, "查找时去掉首尾空白");
        Check.True(alice!.Verify("pw-1"), "用户密码能校验");
        Check.False(alice.Verify("pw-2"), "错密码不通过");
        Check.False(users.FindUser("nobody") is not null, "没这个人查不到");

        Check.True(users.SetUserDisabled("alice", true), "禁用用户");
        Check.True(users.FindUser("alice") is null, "禁用后登录查不到");
        Check.Equal(0, users.OperatorCount, "禁用后没有可执行用户");
        Check.Contains(users.CheckReady(), "用户", "禁用 operator 后又不能对外");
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

    /// <summary>一份合法片段：覆盖 sub: / action: / set: / close、绑定、列表、禁用。</summary>
    private const string GoodHtml = """
        <div class="app">
          <h1>文件搜索</h1>
          <input name="keyword" data-lt-bind="keyword" placeholder="关键字">
          <button data-lt-event="search" data-lt-action="sub:搜索">搜索</button>
          <button data-lt-event="clear" data-lt-action="set:summary=">清空</button>
          <button data-lt-event="run" data-lt-action="action:a1">跑</button>
          <button data-lt-event="bye" data-lt-action="close">关闭</button>
          <button data-lt-event="skip" data-lt-action="sub:搜索" data-lt-disabled>禁用</button>
          <ul><li data-lt-repeat="results" data-lt-bind="."></li></ul>
        </div>
        """;

    private static void ParsesHtml()
    {
        Check.True(WebAppDefinition.TryParse(GoodHtml, out WebAppDefinition? definition,
            out IReadOnlyList<string> issues), "合法片段能解析：" + string.Join(" / ", issues));

        Check.Equal(4, definition!.EventCount, "四个启用事件（data-lt-disabled 的不算）");
        Check.True(definition.Events.ContainsKey("search"), "事件名原样保存");
        Check.False(definition.Events.ContainsKey("Search"), "大小写不同就是另一个事件");
        Check.True(definition.Bindings.Contains("keyword"), "收集 data-lt-bind");
        Check.True(definition.Bindings.Contains("."), "点也能当绑定名（列表项自身）");
        Check.True(definition.Repeats.Contains("results"), "收集 data-lt-repeat");
        Check.True(definition.HasSubEvents, "有 sub: 事件");

        ExpectBad("", "HTML", "空片段");
        ExpectBad("<html><body>hi</body></html>", "片段", "整页 HTML（外壳负责 html/body）");
        ExpectBad("<script>alert(1)</script>", "script", "内联脚本");
        ExpectBad("<button onclick=\"go()\">x</button>", "onclick", "内联事件属性");
        ExpectBad("<a href=\"javascript:alert(1)\">x</a>", "脚本地址", "javascript: 链接");
        ExpectBad("<button data-lt-action=\"sub:a\">x</button>", "data-lt-event", "只有 action 没有事件名");
        ExpectBad("<button data-lt-event=\"a\">x</button>", "data-lt-action", "只有事件名没有动作");
        ExpectBad("<button data-lt-event=\"a\" data-lt-action=\"close\">x</button><button data-lt-event=\"a\" data-lt-action=\"close\">y</button>",
            "重复", "事件名重复");
        ExpectBad("<button data-lt-event=\"a b\" data-lt-action=\"close\">x</button>", "不合法", "事件名带空格");
        ExpectBad("<button data-lt-event=\"a\" data-lt-action=\"hack:x\">x</button>", "看不懂", "未知动作写法");
        ExpectBad("<button data-lt-event=\"a\" data-lt-action=\"set:key\">x</button>", "set:", "set 缺等号");
        ExpectBad("<button data-lt-event=\"a\" data-lt-action=\"close:bad/key\">x</button>", "应用 key", "close 目标不是合法 key");
        ExpectBad("<button data-lt-event=\"a\" data-lt-action=\"close\" data-lt-bind=\"a b\">x</button>",
            "data-lt-bind", "绑定名非法");
        ExpectBad("<button data-lt-event=\"a\" data-lt-action=\"close\" data-lt-foo=\"1\">x</button>",
            "data-lt-foo", "不认识的指令");
        ExpectBad(new string('x', WebAppDefinition.MaxHtmlChars + 1), "太长", "超长片段");
    }

    private static void Handlers()
    {
        Check.True(WebAppDefinition.TryParseHandler("close", out WebEventHandler? close, out _), "close");
        Check.Equal(WebEventKind.Close, close!.Kind, "close 是关闭");
        Check.Equal("", close.Target, "close 默认关自己");

        Check.True(WebAppDefinition.TryParseHandler("close:demo", out WebEventHandler? other, out _), "close:key");
        Check.Equal("demo", other!.Target, "close:key 记住目标");

        Check.True(WebAppDefinition.TryParseHandler("sub:搜索", out WebEventHandler? sub, out _), "sub:子动作");
        Check.Equal(WebEventKind.Sub, sub!.Kind, "sub: 是子动作");
        Check.Equal("搜索", sub.Target, "子动作 id 原样");

        Check.True(WebAppDefinition.TryParseHandler("action:a1", out WebEventHandler? action, out _), "action:动作");
        Check.Equal(WebEventKind.Action, action!.Kind, "action: 是独立动作");

        Check.True(WebAppDefinition.TryParseHandler("set:summary=共 3 条", out WebEventHandler? set, out _), "set:键=值");
        Check.Equal("summary", set!.Target, "set 记住键");
        Check.Equal("共 3 条", set.Value, "set 记住值（可以带空格）");

        Check.True(WebAppDefinition.TryParseHandler("set:summary=a=b", out WebEventHandler? equals, out _), "值里还有等号");
        Check.Equal("a=b", equals!.Value, "只按第一个等号切");

        Check.True(WebAppDefinition.TryParseHandler("  SUB:x  ", out WebEventHandler? upper, out _), "前后空白 / 大写前缀");
        Check.Equal("x", upper!.Target, "前缀大小写不敏感");

        Check.False(WebAppDefinition.TryParseHandler("", out _, out _), "空写法不行");
        Check.False(WebAppDefinition.TryParseHandler("close:", out _, out _), "只写冒号当笔误拒绝");
        Check.False(WebAppDefinition.TryParseHandler("sub:", out _, out _), "sub: 后面要 id");
        Check.False(WebAppDefinition.TryParseHandler("hack:x", out _, out _), "不认识的写法");
        Check.False(WebAppDefinition.TryParseHandler("set:=值", out _, out _), "set 缺键");

        Check.True(WebAppDefinition.IsEventName("search-1", out _), "事件名允许字母数字下划线连字符");
        Check.False(WebAppDefinition.IsEventName("搜索", out _), "事件名不做中文（它是 URL 段）");
        Check.False(WebAppDefinition.IsEventName("", out _), "事件名不能为空");
        Check.False(WebAppDefinition.IsEventName(new string('a', 65), out _), "事件名最长 64");
        Check.True(WebAppDefinition.IsName("结果.total-1", out _), "绑定名允许中文 / 点 / 连字符");
        Check.False(WebAppDefinition.IsName("a b", out _), "绑定名不能有空格");
    }

    private static void Validates()
    {
        var step = Step.Of("ui.web").WithText("ui", GoodHtml);

        var missing = new List<ActionIssue>();
        WebAppValidator.Validate(step, "/steps/0", "#1", _ => null, missing);
        Check.True(missing.Any(i => i.Key == "ui" && i.Severity == IssueSeverity.error), "找不到子动作要报错");
        Check.True(missing.Any(i => i.Message.Contains("搜索", StringComparison.Ordinal)), "提示里点名缺的子动作");

        var ok = new List<ActionIssue>();
        WebAppValidator.Validate(step, "/steps/0", "#1",
            id => id == "搜索" ? new SubActionDef { Id = id, Name = id } : null, ok);
        Check.False(ok.Any(i => i.Severity == IssueSeverity.error),
            "能解析到子动作就没有错误：" + string.Join(" / ", ok.Select(i => i.Message)));

        var badKey = Step.Of("ui.web").WithText("ui", GoodHtml).WithText("key", "bad/key");
        var badKeyIssues = new List<ActionIssue>();
        WebAppValidator.Validate(badKey, "/steps/0", "#1", _ => new SubActionDef { Id = "搜索" }, badKeyIssues);
        Check.True(badKeyIssues.Any(i => i.Key == "key" && i.Severity == IssueSeverity.error), "非法应用 key 报错");

        var closeIssues = new List<ActionIssue>();
        WebAppValidator.Validate(Step.Of("ui.web").WithText("mode", "close").WithText("key", "demo"),
            "/steps/0", "#1", null, closeIssues);
        Check.Equal(0, closeIssues.Count, "close 模式不需要 HTML");

        var noEvent = new List<ActionIssue>();
        WebAppValidator.Validate(Step.Of("ui.web").WithText("ui", "<div>只有文字</div>"),
            "/steps/0", "#1", null, noEvent);
        Check.True(noEvent.Any(i => i.Severity == IssueSeverity.warning), "没有事件只给提醒（不算错误）");
        Check.False(noEvent.Any(i => i.Severity == IssueSeverity.error), "没有事件不是错误");
    }

    /// <summary>
    /// 旧动作里可能还留着已取消的 <c>access</c>：只给提醒（编辑器打开这一步就会清掉），
    /// 不能因为一个已取消的参数挡住运行。
    /// </summary>
    private static void LegacyAccessArg()
    {
        var program = new ActionProgram { Id = "web-legacy", Name = "旧参数" };
        program.Steps.Add(Step.Of("ui.web")
            .WithText("ui", "<button data-lt-event='x' data-lt-action='set:a=1'>x</button>")
            .WithText("access", "lan"));

        ActionValidationResult result = ActionValidator.Validate(program);
        Check.Equal(0, result.Errors, "旧 access 参数不挡运行");
        Check.True(result.Issues.Any(i => i.Key == "access"
                                          && i.Message.Contains("允许局域网", StringComparison.Ordinal)),
            "提示里说清局域网只剩全局开关");
    }

    private static void References()
    {
        Check.Equal("搜索,搜索", string.Join(",", WebAppDefinition.SubReferences(GoodHtml)),
            "提取 sub: 引用（禁用的那个也扫，重新启用时依赖还在）");
        Check.Equal("a1", string.Join(",", WebAppDefinition.ActionReferences(GoodHtml)), "提取 action: 引用");
        Check.Equal("", string.Join(",", WebAppDefinition.SubReferences("<div>没有事件</div>")), "没有事件就没有引用");
        Check.Equal("搜索", string.Join(",",
            WebAppDefinition.SubReferences("<button data-lt-event='x' data-lt-action='sub:搜索'>")), "单引号属性也能扫到");

        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["搜索"] = "search2",
            ["a1"] = "a2",
        };

        string rewritten = WebAppDefinition.RewriteSubReferences(GoodHtml, map, null, out int changed);
        Check.Equal(2, changed, "两个 sub: 事件被改写（禁用的那个也算）");
        Check.Contains(rewritten, "sub:search2", "改成了新 id");
        Check.NotContains(rewritten, "sub:搜索", "旧 id 不在了");
        Check.Contains(rewritten, "action:a1", "action: 不参与子动作映射");

        string kept = WebAppDefinition.RewriteSubReferences(GoodHtml, map, new HashSet<string> { "搜索" },
            out int skipped);
        Check.Equal(0, skipped, "skipIds 里的本地子动作不改");
        Check.Contains(kept, "sub:搜索", "本地子动作原样保留");

        Step step = Step.Of("ui.web").WithText("ui", GoodHtml);
        var refs = SubActionRefs.OfStep(step, "#1").ToList();
        Check.True(refs.Any(r => r.Id == "搜索"), "SubActionRefs 认 ui.web 的 sub:");
        Check.True(refs.Any(r => r.Where.Contains("Web 应用事件", StringComparison.Ordinal)),
            "引用来源写清是 Web 应用事件");

        var program = new ActionProgram();
        program.Steps.Add(Step.Of("ui.web").WithText("ui", GoodHtml));
        int count = SubActionRefRewriter.Apply(program,
            new Dictionary<string, string> { ["搜索"] = "new1" });
        Check.Equal(2, count, "改写计数");
        Check.Contains(program.Steps[0].In["ui"].Literal.AsText(), "sub:new1", "动作体里的 HTML 被改写");
    }

    private static void ExpectBad(string html, string keyword, string what)
    {
        bool ok = WebAppDefinition.TryParse(html, out _, out IReadOnlyList<string> issues);
        Check.False(ok, what + " 应被拒绝");
        Check.Contains(string.Join(" / ", issues), keyword, what + " 的原因");
    }

    /// <summary>记录会话回调的假宿主（Web 没有窗口，靠这些回调接 SSE / HTTP 响应）。</summary>
    private sealed class FakeHost : IUiEventHost
    {
        public List<string> Patches { get; } = new();
        public List<string> Errors { get; } = new();
        public List<string> Closed { get; } = new();
        public List<string> ClosedKeys { get; } = new();

        public void Patch(IReadOnlyDictionary<string, Value> state) =>
            Patches.Add(string.Join(",", state.OrderBy(p => p.Key, StringComparer.Ordinal)
                .Select(p => p.Key + "=" + p.Value.AsText())));

        public void ReportError(string message) => Errors.Add(message);

        public void CloseSelf(string reason) => Closed.Add(reason);

        public void CloseKey(string key, string reason) => ClosedKeys.Add(key + ":" + reason);
    }

    private static void SharedSession()
    {
        var program = new ActionProgram { Id = "web-session", Name = "会话" };
        var engine = new ActionEngine();
        var state = new ActionRunState(new ActionRunOptions(), program);
        var context = new StepContext(engine, state, new VariableScope(), new Step { Unit = "selftest" });
        var host = new FakeHost();

        var session = new UiEventSession(engine, state, "web-test",
            new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase), "", waitForFinish: false, host);

        try
        {
            session.Enqueue(new UiEvent("click", "btn", "set:summary=共 3 条"));
            Check.True(session.Drain(), "set: 事件能跑空");
            Check.Equal(1, host.Patches.Count, "set: 回写状态");
            Check.Equal("共 3 条", session.Snapshot()["summary"].AsText(), "set: 改了状态");
            Check.Equal("click", session.LastKind, "记录最后事件种类");

            session.Enqueue(new UiEvent("click", "btn", "close"));
            Check.True(session.Drain(), "close 事件能跑空");
            Check.Equal("action", host.Closed.LastOrDefault(), "close 关自己");

            session.Enqueue(new UiEvent("click", "btn", "close:other"));
            Check.True(session.Drain(), "close:key 事件能跑空");
            Check.Equal("other:action", host.ClosedKeys.LastOrDefault(), "close:key 关指定的应用");

            // 输入 / 表单变化是「状态型」事件：同一个控件同一个动作只留最新一条，连发也不排队。
            // worker 随时可能抢走一条去跑，槽里因此是 0 或 1 条——断言上界，别断言恰好一条，
            // 否则这条用例就成了「线程刚好没抢到」的运气测试（曾经偶发失败）。
            for (int i = 1; i <= 50; i++)
                session.Enqueue(new UiEvent("change", "kw", "set:kw=2", Value.FromNumber(i)));

            Check.True(session.Pending <= 1, $"表单变化只留一条（槽里 {session.Pending} 条）");
            Check.True(session.Drain(), "合并后能跑空");
            Check.Equal("2", session.Snapshot()["kw"].AsText(), "合并后留下最新的那条");

            Check.Equal(0, session.Dropped, "没溢出就不丢事件");
            Check.Equal(0, host.Errors.Count, "正常事件不报错");
        }
        finally
        {
            session.Stop();
        }
    }
}
