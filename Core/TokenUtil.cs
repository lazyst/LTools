using System.Security.Cryptography;
using System.Text;

namespace LTools.Core;

/// <summary>本机服务的访问令牌：生成 / 定长比较 / 打码。MCP 与本地接口共用一份规则。</summary>
internal static class TokenUtil
{
    /// <summary>生成令牌：前缀 + 32 字节随机（64 位小写十六进制）。</summary>
    public static string New(string prefix) =>
        prefix + Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    /// <summary>定长比较（长度不同直接 false，不泄露前缀）。</summary>
    public static bool Equals(string? provided, string? expected)
    {
        string a = provided ?? "";
        string b = expected ?? "";
        if (a.Length == 0 || b.Length == 0) return false;

        byte[] left = Encoding.UTF8.GetBytes(a);
        byte[] right = Encoding.UTF8.GetBytes(b);
        return left.Length == right.Length && CryptographicOperations.FixedTimeEquals(left, right);
    }

    /// <summary>打码显示（日志 / 回执里只出现这一种形态）。</summary>
    public static string Mask(string? token)
    {
        string value = (token ?? "").Trim();
        if (value.Length == 0) return "";
        if (value.Length <= 10) return value[..2] + "…";
        return value[..6] + "…" + value[^4..];
    }
}
