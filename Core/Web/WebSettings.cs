using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using LTools.Core.Api;

namespace LTools.Core.Web;

/// <summary>
/// Web 应用服务配置（<c>api/web.json</c>）：总开关、端口、局域网、HTTPS、各应用凭据。
/// </summary>
/// <remarks>
/// <para>
/// 与本地接口（<c>api/api.json</c>）同一个目录、同一套约定：带凭据，所以只能由用户在设置页改，
/// 不进 <c>configs/</c>、不进备份、日志与链路回执一律打码。
/// </para>
/// <para>
/// 一个进程一个服务、一个端口，多个应用挂在 <c>/app/&lt;key&gt;/</c> 下；<see cref="Apps"/> 里存的
/// 是「这个 key 用哪种登录、令牌是什么」，不含页面 HTML（HTML 在动作里）。
/// </para>
/// </remarks>
internal sealed class WebSettings
{
    /// <summary>默认端口，避开本地接口 18767、MCP 18766、Quicker 18765。</summary>
    public const int DefaultPort = 18768;

    /// <summary>Web 应用总开关；默认关，ui.web 在关着时直接 precondition。</summary>
    public bool Enabled { get; set; }

    public int Port { get; set; } = DefaultPort;

    /// <summary>允许绑到局域网地址；默认只绑环回。</summary>
    public bool AllowLan { get; set; }

    /// <summary>传输方式；局域网默认建议开 HTTPS，但要不要开由用户定。</summary>
    public WebTlsMode Tls { get; set; } = WebTlsMode.Off;

    /// <summary>用户自己的 PFX；空 = 用自签名证书（<c>api/web-cert.pfx</c>）。</summary>
    public string? CertificatePath { get; set; }

    /// <summary>PFX 密码；只在 <see cref="CertificatePath"/> 非空时用。文件本身在 <c>api/</c> 下受 ACL 保护。</summary>
    public string? CertificatePassword { get; set; }

    /// <summary>
    /// 应用 key → 凭据。key 默认取动作 Id，也可以由 ui.web 自己指定。
    /// <see cref="Load"/> 每次读出的都是**新对象**：改完要同步给运行中的实例（<see cref="WebAppAccess.CopyFrom"/>）。
    /// </summary>
    public Dictionary<string, WebAppAccess> Apps { get; set; } = new(StringComparer.Ordinal);

    public string? LastError { get; set; }

    public static string PathOnDisk => Path.Combine(AppPaths.ApiDir, "web.json");

    private static readonly object Gate = new();

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static WebSettings Load()
    {
        lock (Gate)
        {
            string path = PathOnDisk;
            if (!File.Exists(path))
            {
                var fresh = new WebSettings();
                try { fresh.Save(); }
                catch (Exception ex) { AppLog.Warn("Web", $"创建 api/web.json 失败：{ex.Message}"); }
                return fresh;
            }

            try
            {
                WebSettings? settings = JsonSerializer.Deserialize<WebSettings>(
                    File.ReadAllText(path, Encoding.UTF8), Json);
                if (settings == null) throw new InvalidDataException("解析结果为空");

                if (settings.Normalize()) settings.Save();
                else ApiAcl.Protect(path); // 老文件（或从别处拷来的）也收紧一次
                return settings;
            }
            catch (Exception ex)
            {
                AppLog.Warn("Web", $"api/web.json 读取失败（不改写原文件）：{ex.Message}");
                return new WebSettings { LastError = $"api/web.json 读取失败：{ex.Message}" };
            }
        }
    }

    public void Save()
    {
        lock (Gate)
        {
            string path = PathOnDisk;
            AtomicFile.WriteJson(path, this, Json);
            // 原子写换成的是 .tmp 继承来的目录 ACL，每次写完都得重设一次。
            ApiAcl.Protect(path);
        }
    }

    public static int NormalizePort(int port) =>
        port is >= 1024 and <= 65535 ? port : DefaultPort;

    /// <summary>应用 key 只允许 <c>[A-Za-z0-9_-]{1,64}</c>：它同时是 URL 段与磁盘上的目录名。</summary>
    public static bool IsAppKey(string? key)
    {
        if (string.IsNullOrEmpty(key) || key.Length > 64) return false;

        foreach (char c in key)
        {
            bool ok = c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '-';
            if (!ok) return false;
        }

        return true;
    }

    /// <summary>取这个 key 的凭据；没有就建一份（令牌 / 密码由 <see cref="WebAppAccess.Prepare"/> 补）。</summary>
    public WebAppAccess FindOrCreateApp(string key, long nowMs)
    {
        if (!Apps.TryGetValue(key, out WebAppAccess? access))
        {
            access = new WebAppAccess { CreatedAt = nowMs };
            Apps[key] = access;
        }

        return access;
    }

    public bool RemoveApp(string key) => Apps.Remove(key);

    /// <summary>
    /// 结构归一：端口归位、丢掉非法 key、每个应用的用户表 / 密码串收拾干净。
    /// </summary>
    /// <returns>true = 有改动，调用方要写回磁盘。</returns>
    public bool Normalize()
    {
        bool changed = false;

        int port = NormalizePort(Port);
        if (port != Port)
        {
            Port = port;
            changed = true;
        }

        if (!ReferenceEquals(Apps.Comparer, StringComparer.Ordinal)) changed = true;

        var apps = new Dictionary<string, WebAppAccess>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, WebAppAccess> pair in Apps)
        {
            if (pair.Value is null || !IsAppKey(pair.Key))
            {
                changed = true;
                continue;
            }

            if (pair.Value.Normalize()) changed = true;
            apps[pair.Key] = pair.Value;
        }

        Apps = apps;
        return changed;
    }
}
