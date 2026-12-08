using System.Text.Json.Serialization;

namespace LTools.Core.Web;

/// <summary>
/// 一个 Web 应用的访问凭据：登录方式、密码 / 用户、应用令牌、对外范围。
/// </summary>
/// <remarks>
/// <para>
/// 跟着 <c>api/web.json</c> 落盘（明文令牌 + 文件 ACL）：令牌要复制给第三方程序，DPAPI 在这个双进程模型里
/// 会让另一侧解不开。密码只存 PBKDF2 编码；用户密码同样只存编码。
/// </para>
/// <para>
/// 凭据**不进动作 JSON**：动作导出、运行历史、AI 上下文里都不能出现密码或令牌。
/// </para>
/// </remarks>
internal sealed class WebAppAccess
{
    public WebAuthMode Auth { get; set; } = WebAuthMode.Password;

    /// <summary>单密码模式的密码编码；空 = 还没设过（首次 serve 自动生成）。</summary>
    public string Password { get; set; } = "";

    /// <summary>多用户模式：用户名 → 账号。</summary>
    public Dictionary<string, WebUser> Users { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>应用级 API 令牌：<c>wa_</c> + 64 位十六进制。</summary>
    public string Token { get; set; } = "";

    /// <summary>应用自己要求对外（还要全局 AllowLan 一起满足）。</summary>
    public bool AllowLan { get; set; }

    /// <summary>局域网 + 无密码时额外要的显式许可；默认关。</summary>
    public bool AllowAnonymousLan { get; set; }

    public long CreatedAt { get; set; }

    public long LastSeenAt { get; set; }

    [JsonIgnore]
    public bool HasPassword => WebPassword.IsEncoded(Password);

    [JsonIgnore]
    public int UserCount => Users.Count;

    /// <summary>可执行的启用用户数；多用户模式靠这个判断能不能对外。</summary>
    [JsonIgnore]
    public int OperatorCount => Users.Values.Count(u => u is { Disabled: false, Role: WebRole.Operator });

    /// <summary>回执 / 日志里只出现打码形态。</summary>
    [JsonIgnore]
    public string MaskedToken => TokenUtil.Mask(Token);

    public static string NewToken() => TokenUtil.New("wa_");

    /// <summary>单密码校验；模式不对、没设密码都是 false。</summary>
    public bool VerifyPassword(string? password) =>
        Auth == WebAuthMode.Password && WebPassword.Verify(password, Password);

    /// <summary>按用户名找账号（大小写不敏感）；找不到 / 禁用返回 null。</summary>
    public WebUser? FindUser(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        return Users.TryGetValue(name.Trim(), out WebUser? user) && !user.Disabled ? user : null;
    }

    public void SetPassword(string password) => Password = WebPassword.Encode(password);

    public void ResetToken() => Token = NewToken();

    /// <summary>
    /// 首次 serve 的准备工作：补令牌、补单密码、补创建时间。
    /// </summary>
    /// <returns>true = 有改动，调用方要把设置写回磁盘。</returns>
    public bool Prepare(long nowMs)
    {
        bool changed = Normalize();

        if (string.IsNullOrWhiteSpace(Token))
        {
            Token = NewToken();
            changed = true;
        }

        if (Auth == WebAuthMode.Password && !HasPassword)
        {
            // 自动生成而不是「无密码放行」：默认必须是需要密码的。
            SetPassword(WebPassword.New());
            changed = true;
        }

        if (CreatedAt <= 0)
        {
            CreatedAt = nowMs;
            changed = true;
        }

        return changed;
    }

    /// <summary>
    /// 结构归一：用户表换回大小写不敏感的字典、丢掉非法 / 空用户名、修掉不是本模块写的密码串。
    /// </summary>
    /// <returns>true = 有改动。</returns>
    public bool Normalize()
    {
        bool changed = false;

        if (!ReferenceEquals(Users.Comparer, StringComparer.OrdinalIgnoreCase)) changed = true;

        var users = new Dictionary<string, WebUser>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, WebUser> pair in Users)
        {
            if (pair.Value is null)
            {
                changed = true;
                continue;
            }

            string? name = WebUser.NormalizeName(pair.Key);
            if (name == null)
            {
                changed = true;
                continue;
            }

            if (!string.Equals(name, pair.Key, StringComparison.Ordinal)) changed = true;

            pair.Value.Name = name;
            if (!string.IsNullOrEmpty(pair.Value.Password) && !WebPassword.IsEncoded(pair.Value.Password))
            {
                pair.Value.Password = "";
                changed = true;
            }

            users[name] = pair.Value;
        }

        Users = users;

        if (!string.IsNullOrEmpty(Password) && !WebPassword.IsEncoded(Password))
        {
            Password = "";
            changed = true;
        }

        return changed;
    }

    /// <summary>
    /// 这个应用现在能不能对外服务。
    /// </summary>
    /// <param name="allowLanGlobally">全局「允许局域网」开关。</param>
    /// <returns>null = 可以；否则是给用户看的中文原因（ui.web 按 precondition 报）。</returns>
    public string? CheckReady(bool allowLanGlobally)
    {
        if (AllowLan && !allowLanGlobally)
            return "应用要局域网访问，但全局「允许局域网」没开：先到设置里打开";

        if (AllowLan && Auth == WebAuthMode.None && !AllowAnonymousLan)
            return "局域网 + 无密码是最高风险组合：先在管理器里显式允许匿名局域网";

        if (Auth == WebAuthMode.Users && OperatorCount == 0)
            return "多用户模式没有可执行的用户：到管理器里添加一个 operator（或改成单密码）";

        if (Auth == WebAuthMode.Password && !HasPassword)
            return "单密码模式还没设置密码：到管理器里重置一次密码";

        return null;
    }

    /// <summary>加一个用户；名字非法或重名返回 null。</summary>
    public WebUser? AddUser(string? name, WebRole role, string password, long nowMs)
    {
        string? normalized = WebUser.NormalizeName(name);
        if (normalized == null || Users.ContainsKey(normalized)) return null;

        var user = new WebUser { Name = normalized, Role = role, CreatedAt = nowMs };
        user.SetPassword(password);
        Users[normalized] = user;
        return user;
    }

    public bool RemoveUser(string? name) =>
        !string.IsNullOrWhiteSpace(name) && Users.Remove(name.Trim());

    /// <summary>改角色；返回 false = 没这个人。</summary>
    public bool SetUserRole(string? name, WebRole role)
    {
        WebUser? user = FindAny(name);
        if (user == null) return false;
        user.Role = role;
        return true;
    }

    /// <summary>启用 / 禁用；返回 false = 没这个人。</summary>
    public bool SetUserDisabled(string? name, bool disabled)
    {
        WebUser? user = FindAny(name);
        if (user == null) return false;
        user.Disabled = disabled;
        return true;
    }

    /// <summary>重置某个用户的密码；返回 false = 没这个人。</summary>
    public bool SetUserPassword(string? name, string password)
    {
        WebUser? user = FindAny(name);
        if (user == null) return false;
        user.SetPassword(password);
        return true;
    }

    /// <summary>按名字找账号，禁用也算（管理操作用，不走 <see cref="FindUser"/> 的登录过滤）。</summary>
    private WebUser? FindAny(string? name) =>
        string.IsNullOrWhiteSpace(name) ? null : Users.GetValueOrDefault(name.Trim());
}
