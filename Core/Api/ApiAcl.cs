using System.Security.AccessControl;
using System.Security.Principal;

namespace LTools.Core.Api;

/// <summary>
/// 把 <c>api/</c> 下的令牌 / 审计文件收紧到「当前用户 + Administrators」。
/// </summary>
/// <remarks>
/// <para>
/// 令牌是明文（提权可能换管理员账户，DPAPI(CurrentUser) 会让宿主解不开），所以只能靠文件 ACL
/// 挡住其他用户。这条 ACL **不宣称强隔离**：同一用户的本地进程本来就能读。
/// </para>
/// <para>
/// 每次写盘都要重设：<see cref="AtomicFile"/> 用「写 .tmp 再替换」落盘，替换后是临时文件继承来的
/// 目录 ACL，旧文件上收紧过的规则不会跟过来。
/// </para>
/// <para>
/// 失败只记一条警告：不是 NTFS（或没有改 ACL 的权限）时，服务该跑还得跑，别把设置页一起弄挂。
/// </para>
/// </remarks>
internal static class ApiAcl
{
    private const FileSystemRights Rights = FileSystemRights.FullControl;

    private static readonly object Gate = new();
    private static string? _lastPath;
    private static DateTime _lastStamp;

    public static void Protect(string path)
    {
        try
        {
            // 状态页每秒查一次状态，每次都会读到 api.json；按「路径 + 改时间」记住收紧过得那次，
            // 别每秒重写一遍安全描述符。
            DateTime stamp = File.GetLastWriteTimeUtc(path);
            lock (Gate)
            {
                if (string.Equals(_lastPath, path, StringComparison.OrdinalIgnoreCase) && _lastStamp == stamp) return;
            }

            var security = new FileSecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);

            using var identity = WindowsIdentity.GetCurrent();
            if (identity.User is { } user)
                security.AddAccessRule(new FileSystemAccessRule(user, Rights, AccessControlType.Allow));

            security.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                Rights, AccessControlType.Allow));

            new FileInfo(path).SetAccessControl(security);

            lock (Gate)
            {
                _lastPath = path;
                _lastStamp = stamp;
            }
        }
        catch (Exception ex)
        {
            // 非 NTFS / 没权限：同一路径 + 同一时间戳只警告一次，别让状态页轮询把日志刷爆；
            // 文件下次写入（时间戳变化）时还会再试。
            lock (Gate)
            {
                _lastPath = path;
                _lastStamp = SafeStamp(path);
            }
            AppLog.Warn("Api", $"收紧 api 文件权限失败（{Path.GetFileName(path)}）：{ex.Message}");
        }
    }

    private static DateTime SafeStamp(string path)
    {
        try { return File.GetLastWriteTimeUtc(path); }
        catch { return DateTime.MinValue; }
    }
}
