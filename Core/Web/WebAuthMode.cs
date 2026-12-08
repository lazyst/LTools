namespace LTools.Core.Web;

/// <summary>Web 应用的登录方式。</summary>
/// <remarks>
/// <para>
/// 三种都要：<see cref="None"/> 匿名直接进（只适合本机，局域网还得额外许可）；
/// <see cref="Password"/> 应用级单密码；<see cref="Users"/> 多用户账号。
/// </para>
/// <para>
/// 默认 <see cref="Password"/>：远程执行提权动作风险最高，不能默认无密码。
/// </para>
/// </remarks>
internal enum WebAuthMode
{
    /// <summary>无密码：打开就进。</summary>
    None,

    /// <summary>应用级单密码。</summary>
    Password,

    /// <summary>多用户（用户名 + 密码）。</summary>
    Users,
}

/// <summary>Web 应用里的用户角色。</summary>
/// <remarks>
/// 只做两档：<see cref="Viewer"/> 能看不能动，<see cref="Operator"/> 能调应用声明的事件。
/// 管理面只在宿主本地的管理器里，Web 端没有 admin。
/// </remarks>
internal enum WebRole
{
    /// <summary>只读：页面、state、SSE。</summary>
    Viewer,

    /// <summary>可执行：调用应用声明的事件。</summary>
    Operator,
}

/// <summary>Web 服务的传输方式。</summary>
internal enum WebTlsMode
{
    /// <summary>HTTP；只绑本机时的默认值。</summary>
    Off,

    /// <summary>HTTPS：有用户 PFX 就用它，没有就自签名。</summary>
    Auto,
}

internal static class WebAuthModes
{
    /// <summary>按名字解析；认不出就回默认的 <see cref="WebAuthMode.Password"/>。</summary>
    public static WebAuthMode Parse(string? text) => (text ?? "").Trim().ToLowerInvariant() switch
    {
        "none" => WebAuthMode.None,
        "users" => WebAuthMode.Users,
        _ => WebAuthMode.Password,
    };

    public static WebRole ParseRole(string? text) => (text ?? "").Trim().ToLowerInvariant() switch
    {
        "viewer" => WebRole.Viewer,
        _ => WebRole.Operator,
    };

    /// <summary>单元输入 / 设置页下拉用的写法。</summary>
    public static string Name(WebAuthMode mode) => mode switch
    {
        WebAuthMode.None => "none",
        WebAuthMode.Users => "users",
        _ => "password",
    };

    public static string Name(WebRole role) => role == WebRole.Viewer ? "viewer" : "operator";
}
