using LTools.Core.Web;
using LTools.Features.Web;

namespace LTools.Core.Link;

/// <summary>
/// Web 应用的**执行器侧**：配置属主、运行中的应用、凭据与用户管理。
/// </summary>
/// <remarks>
/// 与 <see cref="WebBridge"/> 配对。配置只走 <see cref="WebSettings"/>（物理写者就是这里），
/// 起停服务排后台（Kestrel 启动 / 关闭可能要几百毫秒，链路不能等）。
/// 明文密码 / 令牌只在用户点「显示 / 复制」的单次请求里出现，从不主动推送。
/// </remarks>
internal static class WebLinkHost
{
    public static bool IsCommand(string method) => method is
        WebMethods.Status or WebMethods.Apply or WebMethods.Stop or WebMethods.StopAll
        or WebMethods.RevealToken or WebMethods.ResetToken or WebMethods.SetPassword
        or WebMethods.Users or WebMethods.AddUser
        or WebMethods.UpdateUser or WebMethods.DeleteUser or WebMethods.ResetUserPassword;

    public static Task<LinkMessage>? TryHandleAsync(LinkMessage request) =>
        IsCommand(request.Method) ? Task.FromResult(Handle(request)) : null;

    public static LinkMessage Handle(LinkMessage request)
    {
        try
        {
            return request.Method switch
            {
                WebMethods.Status => LinkMessage.Response(request, Status()),
                WebMethods.Apply => Apply(request),
                WebMethods.Stop => Keyed(request, key =>
                {
                    WebAppHost.Close(key, "管理器停止");
                    return Status();
                }),
                WebMethods.StopAll => StopAll(request),
                WebMethods.RevealToken => RevealToken(request),
                WebMethods.ResetToken => ResetToken(request),
                WebMethods.SetPassword => SetPassword(request),
                WebMethods.Users => Users(request),
                WebMethods.AddUser => AddUser(request),
                WebMethods.UpdateUser => UpdateUser(request),
                WebMethods.DeleteUser => DeleteUser(request),
                WebMethods.ResetUserPassword => ResetUserPassword(request),
                _ => LinkMessage.Response(request, error: "未知的 Web 应用命令：" + request.Method),
            };
        }
        catch (Exception ex)
        {
            return LinkMessage.Response(request, error: ex.Message);
        }
    }

    public static WebState Status()
    {
        WebSettings settings = WebSettings.Load();
        var apps = WebAppHost.Snapshot()
            .Select(app => new WebAppSummary(app.Key, app.Name, app.Url, app.LanUrl, app.Sessions, app.Runs,
                app.Shared, app.Auth, app.StartedAt, app.LastError))
            .ToList();

        // 配置过但没在跑的（首次 serve 校验没过 / 已经停了）也要列出来：多用户模式的 serve 会
        // 因为「没有 operator」失败，而加 operator 又只能在管理器里——不列就成了死锁。
        int port = WebSettings.NormalizePort(settings.Port);
        string scheme = settings.Tls == WebTlsMode.Auto ? "https" : "http";
        foreach ((string key, WebAppAccess access) in settings.Apps.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (apps.Any(app => string.Equals(app.Key, key, StringComparison.OrdinalIgnoreCase))) continue;

            // key 默认就是动作 Id：能查到就用动作名，查不到（自定义 key / 动作已删）才退回 key。
            string name = LTools.Features.ActionLibrary.Find(key)?.Name is { Length: > 0 } actionName
                ? actionName
                : key;
            apps.Add(new WebAppSummary(key, name, $"{scheme}://127.0.0.1:{port}/app/{key}/", null,
                0, 0, false, WebAuthModes.Name(access.Auth), 0, null, Running: false));
        }

        return new WebState(
            settings.Enabled,
            WebSettings.NormalizePort(settings.Port),
            settings.AllowLan,
            settings.Tls == WebTlsMode.Auto ? "auto" : "off",
            WebAppHost.IsRunning,
            WebAppHost.RunningPort,
            WebAppHost.LastError ?? settings.LastError,
            apps);
    }

    public static WebState Save(WebApplyRequest request)
    {
        WebSettings settings = WebSettings.Load();
        settings.Enabled = request.Enabled;
        settings.Port = WebSettings.NormalizePort(request.Port);
        settings.AllowLan = request.AllowLan;
        settings.Tls = string.Equals((request.Tls ?? "").Trim(), "auto", StringComparison.OrdinalIgnoreCase)
            ? WebTlsMode.Auto
            : WebTlsMode.Off;
        settings.LastError = null;
        settings.Save();

        WebSettings snapshot = settings;
        _ = Task.Run(() => WebAppHost.ApplySettings(snapshot));
        return Status();
    }

    private static LinkMessage Apply(LinkMessage request)
    {
        WebApplyRequest? req = request.Read<WebApplyRequest>();
        return req == null
            ? LinkMessage.Response(request, error: "缺少参数")
            : LinkMessage.Response(request, Save(req));
    }

    private static LinkMessage StopAll(LinkMessage request)
    {
        WebAppHost.CloseAll("管理器停止");
        return LinkMessage.Response(request, Status());
    }

    private static LinkMessage RevealToken(LinkMessage request)
    {
        WebKeyRequest? req = request.Read<WebKeyRequest>();
        WebSettings settings = WebSettings.Load();
        if (req == null || string.IsNullOrEmpty(req.Key)
            || !settings.Apps.TryGetValue(req.Key, out WebAppAccess? access))
            return LinkMessage.Response(request, error: "没有这个应用");

        return LinkMessage.Response(request, new WebRevealReply(req.Key, access.Token));
    }

    private static LinkMessage ResetToken(LinkMessage request)
    {
        WebKeyRequest? req = request.Read<WebKeyRequest>();
        WebSettings settings = WebSettings.Load();
        if (req == null || string.IsNullOrEmpty(req.Key)
            || !settings.Apps.TryGetValue(req.Key, out WebAppAccess? access))
            return LinkMessage.Response(request, error: "没有这个应用");

        access.ResetToken();
        settings.Save();

        SyncRunning(req.Key, access)?.DropSessions();
        return LinkMessage.Response(request, new WebRevealReply(req.Key, access.Token));
    }

    private static LinkMessage SetPassword(LinkMessage request)
    {
        WebSetPasswordRequest? req = request.Read<WebSetPasswordRequest>();
        if (req == null || string.IsNullOrEmpty(req.Key))
            return LinkMessage.Response(request, error: "缺少应用 key");

        WebSettings settings = WebSettings.Load();
        if (!settings.Apps.TryGetValue(req.Key, out WebAppAccess? access))
            return LinkMessage.Response(request, error: "没有这个应用");

        if (PasswordError(req.Password) is { } tooShort)
            return LinkMessage.Response(request, error: tooShort);

        string password = string.IsNullOrWhiteSpace(req.Password) ? WebPassword.New() : req.Password!.Trim();
        access.SetPassword(password);
        WebGeneratedPassword.Clear(req.Key);   // 用户自己定了密码，之前那份自动生成的不再展示
        settings.Save();

        SyncRunning(req.Key, access)?.DropSessions();
        return LinkMessage.Response(request, new WebPasswordReply(req.Key, password));
    }

    private static LinkMessage Users(LinkMessage request)
    {
        WebKeyRequest? req = request.Read<WebKeyRequest>();
        WebSettings settings = WebSettings.Load();
        if (req == null || !settings.Apps.TryGetValue(req.Key, out WebAppAccess? access))
            return LinkMessage.Response(request, error: "没有这个应用");

        return LinkMessage.Response(request, UsersReply(req.Key, access, null));
    }

    private static LinkMessage AddUser(LinkMessage request)
    {
        WebUserUpsertRequest? req = request.Read<WebUserUpsertRequest>();
        if (req == null || string.IsNullOrEmpty(req.Key))
            return LinkMessage.Response(request, error: "缺少应用 key");

        WebSettings settings = WebSettings.Load();
        if (!settings.Apps.TryGetValue(req.Key, out WebAppAccess? access))
            return LinkMessage.Response(request, error: "没有这个应用");

        if (PasswordError(req.Password) is { } tooShort)
            return LinkMessage.Response(request, error: tooShort);

        string password = string.IsNullOrWhiteSpace(req.Password) ? WebPassword.New() : req.Password!.Trim();
        WebUser? user = access.AddUser(req.Name, WebAuthModes.ParseRole(req.Role), password,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

        if (user == null)
            return LinkMessage.Response(request, error: "用户名不合法或已存在");

        settings.Save();
        SyncRunning(req.Key, access);
        return LinkMessage.Response(request, UsersReply(req.Key, access, password));
    }

    private static LinkMessage UpdateUser(LinkMessage request)
    {
        WebUserUpsertRequest? req = request.Read<WebUserUpsertRequest>();
        if (req == null || string.IsNullOrEmpty(req.Key))
            return LinkMessage.Response(request, error: "缺少应用 key");

        WebSettings settings = WebSettings.Load();
        if (!settings.Apps.TryGetValue(req.Key, out WebAppAccess? access))
            return LinkMessage.Response(request, error: "没有这个应用");

        if (!string.IsNullOrWhiteSpace(req.Role)) access.SetUserRole(req.Name, WebAuthModes.ParseRole(req.Role));
        if (req.Disabled is { } disabled) access.SetUserDisabled(req.Name, disabled);

        settings.Save();

        SyncRunning(req.Key, access);
        if (req.Disabled == true) WebAppHost.Find(req.Key)?.DropUser(req.Name ?? "");
        return LinkMessage.Response(request, UsersReply(req.Key, access, null));
    }

    private static LinkMessage DeleteUser(LinkMessage request)
    {
        WebUserUpsertRequest? req = request.Read<WebUserUpsertRequest>();
        if (req == null || string.IsNullOrEmpty(req.Key))
            return LinkMessage.Response(request, error: "缺少应用 key");

        WebSettings settings = WebSettings.Load();
        if (!settings.Apps.TryGetValue(req.Key, out WebAppAccess? access))
            return LinkMessage.Response(request, error: "没有这个应用");

        if (!access.RemoveUser(req.Name)) return LinkMessage.Response(request, error: "没有这个用户");

        settings.Save();
        SyncRunning(req.Key, access)?.DropUser(req.Name ?? "");
        return LinkMessage.Response(request, UsersReply(req.Key, access, null));
    }

    private static LinkMessage ResetUserPassword(LinkMessage request)
    {
        WebUserUpsertRequest? req = request.Read<WebUserUpsertRequest>();
        if (req == null || string.IsNullOrEmpty(req.Key))
            return LinkMessage.Response(request, error: "缺少应用 key");

        WebSettings settings = WebSettings.Load();
        if (!settings.Apps.TryGetValue(req.Key, out WebAppAccess? access))
            return LinkMessage.Response(request, error: "没有这个应用");

        if (PasswordError(req.Password) is { } tooShort)
            return LinkMessage.Response(request, error: tooShort);

        string password = string.IsNullOrWhiteSpace(req.Password) ? WebPassword.New() : req.Password!.Trim();
        if (!access.SetUserPassword(req.Name, password))
            return LinkMessage.Response(request, error: "没有这个用户");

        settings.Save();
        SyncRunning(req.Key, access)?.DropUser(req.Name ?? "");
        return LinkMessage.Response(request, UsersReply(req.Key, access, password));
    }

    private static LinkMessage Keyed<T>(LinkMessage request, Func<string, T> action)
    {
        WebKeyRequest? req = request.Read<WebKeyRequest>();
        if (req == null || string.IsNullOrWhiteSpace(req.Key))
            return LinkMessage.Response(request, error: "缺少应用 key");

        return LinkMessage.Response(request, action(req.Key));
    }


    private static string? PasswordError(string? typed) =>
        typed is { Length: > 0 } && typed.Trim().Length < 6 ? "密码至少 6 位" : null;

    /// <summary>
    /// 凭据改完立刻同步给正在运行的应用实例：它握着 serve 时那份 <see cref="WebAppAccess"/>，
    /// 只写盘不改它，页面登录仍按旧密码 / 旧用户表校验（管理器里改完却登不上）。
    /// </summary>
    private static WebAppInstance? SyncRunning(string key, WebAppAccess access)
    {
        WebAppInstance? instance = WebAppHost.Find(key);
        instance?.Access.CopyFrom(access);
        return instance;
    }

    private static WebUsersReply UsersReply(string key, WebAppAccess access, string? generatedPassword)
    {
        var users = access.Users.Values
            .OrderBy(user => user.Name, StringComparer.OrdinalIgnoreCase)
            .Select(user => new WebUserInfo(user.Name, WebAuthModes.Name(user.Role), user.Disabled, user.LastLoginAt))
            .ToList();

        return new WebUsersReply(key, WebAuthModes.Name(access.Auth), access.MaskedToken, users,
            generatedPassword, generatedPassword == null ? WebGeneratedPassword.Peek(key) : null);
    }
}
