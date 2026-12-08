using System.Diagnostics;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Web;
using LTools.Features.UserUi;
using LTools.Features.Web;

namespace LTools.Features.Units.Ui;

/// <summary>
/// 用一段 HTML 开一个浏览器应用：页面事件交给动作内子动作，本机浏览器访问。
/// </summary>
/// <remarks>
/// <para>
/// 这是 <c>ui.xaml</c> 的 Web 版：一个单元定义一个应用，服务（<see cref="WebAppHost"/>）是运行时宿主，
/// 不跟步骤一一对应。页面在浏览器里渲染，事件回到执行器里的动作状态，和步骤线程共用同一套
/// <see cref="UiEventSession"/> 串行队列。
/// </para>
/// <para>
/// <c>serve</c> 默认阻塞（像 <c>ui.xaml</c> 的 <c>wait</c>）：动作保持运行，直到应用被关闭 / 停止热键 /
/// 同 key 的新应用替换。等待期间走 <c>WaitForUser</c>，不计运行时长，用户放着不管也不会被当「卡住」。
/// </para>
/// <para>
/// 凭据不进动作：登录方式跟着 <c>api/web.json</c>（首次 serve 自动生成密码），不写进动作 JSON、
/// 不进运行历史、不输出到变量。
/// </para>
/// </remarks>
public sealed class WebAppUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "ui.web",
        Name = "用户界面（Web 应用）",
        Category = "界面",
        Icon = "globe",
        Description = "用一段 HTML 开一个浏览器应用；按钮 / 表单事件交给动作内子动作，本机浏览器访问",
        Kind = UnitKind.action,
        Inputs = new[]
        {
            new InputSpec("ui", "页面 HTML", ValueKind.text, InputEditor.code, Required: true, Raw: true,
                Language: CodeLanguage.html,
                Description: "只写 body 里的片段（不要 html / head / body）。"
                    + "事件写 data-lt-event=\"名字\" data-lt-action=\"sub:子动作\"，"
                    + "支持 close / close:应用key / sub:子动作 / set:键=值；绑定写 data-lt-bind。"),

            new InputSpec("data", "数据", null, InputEditor.multiline, Raw: true,
                Description: "界面键=变量名，一行一个；也可以写 JSON 对象 {\"标题\":\"title\"}。"
                    + "留空 = 动作里的变量按同名带进去。"),

            new InputSpec("dataScope", "数据作用域", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("session"),
                Options: new[] { "session", "shared" },
                Labels: new Dictionary<string, string>
                {
                    ["session"] = "每个浏览器一份（默认）",
                    ["shared"] = "所有浏览器共用一份",
                },
                Description: "session = 每个会话独立数据；shared = 应用级共享，状态变化推给所有已登录页面。"),

            new InputSpec("auth", "登录方式", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("password"),
                Options: new[] { "password", "none", "users" },
                Labels: new Dictionary<string, string>
                {
                    ["password"] = "访问密码",
                    ["none"] = "无密码（只建议本机）",
                    ["users"] = "多用户（用户名 + 密码）",
                },
                Description: "密码首次 serve 自动生成，在设置页的 Web 应用管理器里查看 / 重置。"),

            new InputSpec("access", "对外范围", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("local"),
                Options: new[] { "local", "lan" },
                Labels: new Dictionary<string, string>
                {
                    ["local"] = "仅本机",
                    ["lan"] = "局域网（手机 / 别的电脑）",
                },
                Description: "lan 要求全局打开「允许局域网」；无密码时还要在管理器里显式允许匿名局域网。"),
            new InputSpec("mode", "模式", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("serve"),
                Options: new[] { "serve", "close" },
                Labels: new Dictionary<string, string>
                {
                    ["serve"] = "启动并等待关闭",
                    ["close"] = "关闭同 key 的应用",
                },
                Description: "serve = 启动应用并保持动作运行；close = 只关掉 key 对应的应用。"),

            new InputSpec("key", "应用 key", ValueKind.text,
                Description: "同一 key 的应用只留一个；留空 = 当前动作 Id。close 模式按它找应用。",
                SpecialValues: SpecialValueList.Of(("当前动作 Id", "", null))),

            new InputSpec("open", "启动后打开浏览器", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(false),
                Description: "serve 成功后用默认浏览器打开本机地址（只在执行器所在机器上开）。"),
        },
        Outputs = new[]
        {
            new OutputSpec("url", "访问地址", ValueKind.text,
                Description: "本机访问地址：http://127.0.0.1:<端口>/app/<key>/"),
            new OutputSpec("appId", "应用 key", ValueKind.text, "webAppId",
                Description: "实际使用的应用 key（留空时就是当前动作 Id）。"),
            new OutputSpec("lanUrls", "局域网地址", ValueKind.list,
                Description: "局域网访问地址；只绑本机时为空。"),
            new OutputSpec("closed", "已关闭", ValueKind.@bool,
                Description: "应用关闭后为 true；close 模式表示当时是否关掉了应用。"),
            new OutputSpec("result", "数据快照", ValueKind.@object, "webResult",
                Description: "关闭时的数据快照；session 作用域下每个会话各有一份，这里只给 shared 作用域。"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string mode = (args.TryGet("mode")?.AsText() ?? "").Trim().ToLowerInvariant();
        if (mode is not ("serve" or "close")) mode = "serve";

        string key = (args.TryGet("key")?.AsText() ?? "").Trim();
        if (key.Length == 0) key = ctx.State.Program.Id;

        if (!WebSettings.IsAppKey(key))
            throw ActionErrors.Precondition(
                $"应用 key「{key}」不合法：只能用字母、数字、下划线和连字符（最长 64）");

        if (mode == "close")
        {
            bool closed = WebAppHost.Close(key, "动作关闭");
            ctx.SetOutput("url", Value.Empty);
            ctx.SetOutput("appId", Value.FromText(key));
            ctx.SetOutput("lanUrls", Value.FromList());
            ctx.SetOutput("closed", Value.FromBool(closed));
            ctx.SetOutput("result", Value.FromObject());
            return;
        }

        WebSettings settings = WebSettings.Load();
        if (!string.IsNullOrWhiteSpace(settings.LastError))
            throw ActionErrors.Precondition(settings.LastError!);

        if (!settings.Enabled)
            throw ActionErrors.Precondition(
                "Web 应用总开关没开：到「设置 → AI 接入 → Web 应用」打开后再运行这一步");

        WebAppDefinition definition = WebAppDefinition.Parse(args.TryGet("ui")?.AsText());

        WebAuthMode auth = WebAuthModes.Parse(args.TryGet("auth")?.AsText());
        bool shared = string.Equals((args.TryGet("dataScope")?.AsText() ?? "").Trim(), "shared",
            StringComparison.OrdinalIgnoreCase);

        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        WebAppAccess access = settings.FindOrCreateApp(key, now);

        bool lan = string.Equals((args.TryGet("access")?.AsText() ?? "").Trim(), "lan",
            StringComparison.OrdinalIgnoreCase);

        bool dirty = access.Prepare(now);
        if (access.AllowLan != lan)
        {
            access.AllowLan = lan;
            dirty = true;
        }
        if (access.Auth != auth)
        {
            access.Auth = auth;
            dirty = true;
        }

        if (dirty) settings.Save();

        string? notReady = access.CheckReady(settings.AllowLan);
        if (notReady != null) throw ActionErrors.Precondition(notReady);

        Dictionary<string, Value> initial = UiDataMap.Build(ctx, args.TryGet("data"));
        string name = string.IsNullOrWhiteSpace(ctx.State.Program.Name) ? key : ctx.State.Program.Name;

        WebAppInstance instance;
        try
        {
            instance = WebAppHost.Register(
                new WebAppRegistration(key, name, definition, access, shared, initial, ctx.Engine, ctx.State),
                settings);
        }
        catch (InvalidOperationException ex)
        {
            throw ActionErrors.Precondition(ex.Message);
        }

        ctx.SetOutput("url", Value.FromText(instance.Url));
        ctx.SetOutput("appId", Value.FromText(key));
        ctx.SetOutput("lanUrls", Value.FromList(instance.LanUrls.Select(Value.FromText)));

        if (args.TryGet("open")?.AsBool() ?? false) OpenBrowser(instance.Url);

        try
        {
            // 应用开着等用户：不计运行时长、不计慢步骤（用户放着不管也不该报「卡住」）。
            using (ctx.State.WaitForUser())
                instance.WaitClosed(ctx.Token);
        }
        catch (OperationCanceledException)
        {
            WebAppHost.CloseIf(key, instance, "停止");
            throw;
        }
        catch
        {
            WebAppHost.CloseIf(key, instance, "失败");
            throw;
        }

        ctx.SetOutput("closed", Value.FromBool(true));
        ctx.SetOutput("result", shared
            ? Value.FromObject(instance.SharedSnapshot()
                .Select(pair => new KeyValuePair<string, Value>(pair.Key, pair.Value)))
            : Value.FromObject());
    }

    private static void OpenBrowser(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            // 打不开浏览器不影响应用本身：用户自己复制地址也能进。
            AppLog.Warn("Web", $"打开浏览器失败：{ex.Message}");
        }
    }
}
