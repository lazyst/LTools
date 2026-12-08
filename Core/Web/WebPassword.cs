using System.Security.Cryptography;
using System.Text;

namespace LTools.Core.Web;

/// <summary>
/// Web 应用的访问密码：PBKDF2-SHA256 编码 / 校验，以及给人念的随机密码。
/// </summary>
/// <remarks>
/// <para>
/// 编码成一条自描述的字符串：<c>pbkdf2-sha256$迭代次数$盐(base64)$哈希(base64)</c>。
/// 迭代次数跟着密码一起存，以后调高默认值不会把老密码全废掉；没有版本前缀的串一律当作不合法。
/// </para>
/// <para>
/// 密码只存这一条编码，不存明文；日志、审计、链路回执都不出现明文。
/// 令牌（应用 API 凭据）另走 <see cref="TokenUtil"/>：那条是明文 + 文件 ACL，因为要复制给第三方程序。
/// </para>
/// </remarks>
internal static class WebPassword
{
    private const string Prefix = "pbkdf2-sha256";

    /// <summary>当前默认迭代次数；只影响新设置的密码。</summary>
    public const int Iterations = 100_000;

    private const int SaltBytes = 16;
    private const int HashBytes = 32;

    /// <summary>给人念的密码用的字母表：去掉了 0/o/O、1/l/I 这类易混字符。</summary>
    private const string Alphabet = "abcdefghijkmnpqrstuvwxyz23456789";

    /// <summary>把明文编成可落盘的哈希串。</summary>
    public static string Encode(string password, int iterations = Iterations)
    {
        if (string.IsNullOrEmpty(password)) throw new ArgumentException("密码不能为空", nameof(password));

        byte[] salt = RandomNumberGenerator.GetBytes(SaltBytes);
        byte[] hash = Derive(password, salt, iterations);
        return $"{Prefix}${iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    /// <summary>校验明文；编码缺失 / 形状不对 / 迭代次数越界一律 false，不抛异常。</summary>
    public static bool Verify(string? password, string? encoded)
    {
        if (string.IsNullOrEmpty(password) || string.IsNullOrEmpty(encoded)) return false;

        string[] parts = encoded.Split('$');
        if (parts.Length != 4 || parts[0] != Prefix) return false;
        if (!int.TryParse(parts[1], out int iterations) || iterations is < 1_000 or > 10_000_000) return false;

        byte[] salt;
        byte[] expected;
        try
        {
            salt = Convert.FromBase64String(parts[2]);
            expected = Convert.FromBase64String(parts[3]);
        }
        catch (FormatException)
        {
            return false;
        }

        if (salt.Length == 0 || expected.Length == 0) return false;

        byte[] actual = Derive(password, salt, iterations, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    /// <summary>这条编码是不是本模块写出来的（判断「有没有设过密码」时别把垃圾当密码）。</summary>
    public static bool IsEncoded(string? encoded) =>
        !string.IsNullOrEmpty(encoded) && encoded.StartsWith(Prefix + "$", StringComparison.Ordinal);

    /// <summary>生成随机密码（默认 12 位）；用于首次 serve 时给单密码模式自动设一个。</summary>
    public static string New(int length = 12)
    {
        int count = Math.Clamp(length, 6, 64);
        var chars = new char[count];
        for (int i = 0; i < count; i++) chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        return new string(chars);
    }

    private static byte[] Derive(string password, byte[] salt, int iterations, int length = HashBytes) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations,
            HashAlgorithmName.SHA256, length);
}
