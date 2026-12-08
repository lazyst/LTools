using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using LTools.Core.Api;

namespace LTools.Core.Web;

/// <summary>
/// Web 应用的 HTTPS 证书：优先用用户 PFX，没有就生成一张覆盖本机 / 局域网地址的自签名证书。
/// </summary>
/// <remarks>
/// <para>
/// 证书存 <c>api/web-cert.pfx</c>（受 <see cref="ApiAcl"/> 保护、永不进备份）。自签名证书浏览器会警告，
/// 管理器里要提示「装信任或用正式证书 / VPN」；HTTPS 不是公网安全的替代品。
/// </para>
/// <para>
/// 生成一次、能覆盖当前地址就一直用；剩下不到 7 天或 SAN 不含当前地址时重生成。
/// </para>
/// </remarks>
internal static class WebTls
{
    public static string PathOnDisk => Path.Combine(AppPaths.ApiDir, "web-cert.pfx");

    private static readonly object Gate = new();

    /// <summary>取证书：用户 PFX 优先；否则自签名（必要时重生成并写盘）。</summary>
    public static X509Certificate2 LoadOrCreate(WebSettings settings, IReadOnlyList<string> addresses)
    {
        lock (Gate)
        {
            if (!string.IsNullOrWhiteSpace(settings.CertificatePath))
            {
                string path = settings.CertificatePath!.Trim();
                if (File.Exists(path))
                    return X509CertificateLoader.LoadPkcs12FromFile(path, settings.CertificatePassword);

                AppLog.Warn("Web", $"配置的证书不存在：{path}，改用自签名");
            }

            string pfx = PathOnDisk;
            string password = string.IsNullOrEmpty(settings.CertificatePassword)
                ? "ltools-web"
                : settings.CertificatePassword!;

            if (File.Exists(pfx))
            {
                try
                {
                    X509Certificate2 existing = X509CertificateLoader.LoadPkcs12FromFile(pfx, password);
                    if (IsUsable(existing, addresses)) return existing;
                }
                catch (Exception ex)
                {
                    AppLog.Warn("Web", $"旧证书读不出来，重新生成：{ex.Message}");
                }
            }

            X509Certificate2 created = Create(addresses);
            try
            {
                Directory.CreateDirectory(AppPaths.ApiDir);
                AtomicFile.WriteAllBytes(pfx, created.Export(X509ContentType.Pfx, password));
                ApiAcl.Protect(pfx);
            }
            catch (Exception ex)
            {
                // 写不下去也让本次服务跑起来：证书只在内存里，下次重启再试。
                AppLog.Warn("Web", $"保存 Web 证书失败：{ex.Message}");
            }

            return created;
        }
    }

    private static bool IsUsable(X509Certificate2 certificate, IReadOnlyList<string> addresses)
    {
        if (certificate.NotAfter.ToUniversalTime() - DateTime.UtcNow < TimeSpan.FromDays(7)) return false;

        var san = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (X509Extension extension in certificate.Extensions)
        {
            if (extension is X509SubjectAlternativeNameExtension names)
            {
                foreach (string name in names.EnumerateDnsNames()) san.Add(name);
                foreach (IPAddress ip in names.EnumerateIPAddresses()) san.Add(ip.ToString());
            }
        }

        return addresses.All(address => san.Count == 0 || san.Contains(address));
    }

    private static X509Certificate2 Create(IReadOnlyList<string> addresses)
    {
        using RSA rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=LTools Web", rsa, HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);

        request.CertificateExtensions.Add(
            new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(
            new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        request.CertificateExtensions.Add(
            new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, false));

        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        san.AddIpAddress(IPAddress.Loopback);
        san.AddIpAddress(IPAddress.IPv6Loopback);

        foreach (string address in addresses)
        {
            if (IPAddress.TryParse(address, out IPAddress? ip)) san.AddIpAddress(ip);
            else if (address.Length > 0) san.AddDnsName(address);
        }

        request.CertificateExtensions.Add(san.Build());

        X509Certificate2 certificate = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(2));

        // 从 PFX 重新导入：CreateSelfSigned 出来的对象在某些平台没有私钥句柄，Kestrel 用不了。
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), null,
            X509KeyStorageFlags.Exportable | X509KeyStorageFlags.EphemeralKeySet);
    }
}
