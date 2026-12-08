namespace LTools.Core.Link;

/// <summary>Web 应用的设置页 / 管理器链路命令（宿主 → 执行器）。</summary>
internal static class WebMethods
{
    public const string Status = "web.status";
    public const string Apply = "web.apply";
    public const string Stop = "web.stop";
    public const string StopAll = "web.stopAll";
    public const string RevealToken = "web.revealToken";
    public const string ResetToken = "web.resetToken";
    public const string SetPassword = "web.setPassword";
    public const string Users = "web.users";
    public const string AddUser = "web.addUser";
    public const string UpdateUser = "web.updateUser";
    public const string DeleteUser = "web.deleteUser";
    public const string ResetUserPassword = "web.resetUserPassword";
}

/// <summary>保存 Web 应用总开关 / 端口 / 局域网 / HTTPS。</summary>
internal sealed record WebApplyRequest(bool Enabled, int Port, bool AllowLan, string Tls);

/// <summary>管理器列表里的一个应用：运行中的，或配置过但当前没跑的。</summary>
internal sealed record WebAppSummary(
    string Key,
    string Name,
    string Url,
    string? LanUrl,
    int Sessions,
    int Runs,
    bool Shared,
    string Auth,
    long StartedAt,
    string? LastError,
    bool Running = true);

/// <summary>设置与服务状态 + 运行中的应用。</summary>
internal sealed record WebState(
    bool Enabled,
    int Port,
    bool AllowLan,
    string Tls,
    bool Running,
    int RunningPort,
    string? LastError,
    IReadOnlyList<WebAppSummary> Apps);

/// <summary>按 key 操作一个应用。</summary>
internal sealed record WebKeyRequest(string Key);

/// <summary>设置单密码；<see cref="Password"/> 为空 = 生成一个随机密码并返回。</summary>
internal sealed record WebSetPasswordRequest(string Key, string? Password);

/// <summary>新增 / 更新用户；密码为空 = 生成一个随机密码并返回。</summary>
internal sealed record WebUserUpsertRequest(string Key, string Name, string? Password, string? Role, bool? Disabled);

/// <summary>一次性返回令牌明文（用户点了「显示 / 复制」）。</summary>
internal sealed record WebRevealReply(string Key, string Token);

/// <summary>一次性返回新密码明文（生成后只显示这一次，落盘只存哈希）。</summary>
internal sealed record WebPasswordReply(string Key, string Password);

/// <summary>某个应用的用户列表；<see cref="Password"/> 只在刚生成时带回。</summary>
/// <remarks>
/// <see cref="AutoPassword"/> 是首次 serve 自动生成、还没被改掉的那份单密码（只在内存里，
/// 进程重启后为空）；管理器据此让用户第一次能登录，而不是只能重置。
/// </remarks>
internal sealed record WebUsersReply(
    string Key,
    string Auth,
    string? MaskedToken,
    IReadOnlyList<WebUserInfo> Users,
    string? Password,
    string? AutoPassword);

/// <summary>一个用户（管理器显示）。</summary>
internal sealed record WebUserInfo(string Name, string Role, bool Disabled, long LastLoginAt);
