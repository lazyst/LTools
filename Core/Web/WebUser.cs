namespace LTools.Core.Web;

/// <summary>Web 应用的一个账号（多用户模式）。</summary>
/// <remarks>
/// <para>
/// 只有名字、角色、密码哈希和状态；没有邮箱 / 头像 / 找回密码——这不是账号体系，是本机应用的访问名单。
/// 密码只存 <see cref="WebPassword"/> 的编码串，不存明文。
/// </para>
/// <para>
/// 禁用立即失效：登录检查看 <see cref="Disabled"/>，会话由 <c>WebSessionStore</c> 按用户清掉。
/// </para>
/// </remarks>
internal sealed class WebUser
{
    /// <summary>用户名（显示 + 审计用）。</summary>
    public string Name { get; set; } = "";

    public WebRole Role { get; set; } = WebRole.Operator;

    /// <summary>密码哈希编码；空 = 还没设密码，登录一律失败。</summary>
    public string Password { get; set; } = "";

    public bool Disabled { get; set; }

    public long CreatedAt { get; set; }

    public long LastLoginAt { get; set; }

    /// <summary>能不能用这个密码登录：没设密码、已禁用都算不能。</summary>
    public bool Verify(string? password) =>
        !Disabled && WebPassword.Verify(password, Password);

    /// <summary>设 / 重置密码（只写哈希）。</summary>
    public void SetPassword(string password) => Password = WebPassword.Encode(password);

    /// <summary>
    /// 用户名归一：去掉首尾空白，拒绝空、过长、控制字符、空白和路径分隔符。
    /// </summary>
    /// <returns>合法时返回归一后的名字，否则 null。</returns>
    public static string? NormalizeName(string? name)
    {
        string trimmed = (name ?? "").Trim();
        if (trimmed.Length is 0 or > 32) return null;

        foreach (char c in trimmed)
        {
            if (char.IsControl(c) || char.IsWhiteSpace(c)) return null;
            if (c is '/' or '\\' or ':' or '$') return null;
        }

        return trimmed;
    }
}
