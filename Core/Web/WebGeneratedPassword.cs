using System.Collections.Concurrent;

namespace LTools.Core.Web;

/// <summary>
/// 首次 serve 自动生成的单密码明文：只活在本进程内存里，给管理器显示，
/// 设置新密码或进程重启就没了（磁盘上永远只有 PBKDF2 哈希）。
/// </summary>
/// <remarks>
/// 不做「取一次就删」：用户可能过一阵子才去管理器看。管理器只在选中应用时读，
/// 真正会泄漏的路径只有「同用户的进程读本进程内存」，和能读 <c>api/web.json</c> 的人是同一批。
/// </remarks>
internal static class WebGeneratedPassword
{
    private static readonly ConcurrentDictionary<string, string> Map =
        new(StringComparer.OrdinalIgnoreCase);

    public static void Remember(string key, string password) => Map[key] = password;

    public static string? Peek(string key) => Map.TryGetValue(key, out string? password) ? password : null;

    public static void Clear(string key) => Map.TryRemove(key, out _);
}
