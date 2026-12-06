using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LTools.Core.Api;

/// <summary>
/// 本地接口配置（<c>api/api.json</c>）：开关、端口、令牌。
/// </summary>
/// <remarks>
/// <para>
/// 与 MCP 一样不进 <c>configs/</c>：这是一个带令牌的本机服务配置，只能由用户在设置页改。
/// <see cref="Enabled"/> = 服务监听（只读状态 / 事件）；<see cref="AllowExec"/> = 允许启动 / 停止动作。
/// </para>
/// <para>
/// 令牌明文 + 文件 ACL：这个双进程模型里提权可能换管理员账户，DPAPI(CurrentUser) 会让宿主解不开。
/// 日志 / 状态回执一律打码；<c>api/</c> 永不进备份。
/// </para>
/// </remarks>
internal sealed class ApiSettings
{
    /// <summary>默认端口，避开 MCP 18766 与 Quicker 18765。</summary>
    public const int DefaultPort = 18767;

    public bool Enabled { get; set; }

    /// <summary>允许 POST /api/exec 与 /api/runs/{id}/stop；默认关。</summary>
    public bool AllowExec { get; set; }

    public int Port { get; set; } = DefaultPort;

    /// <summary><c>la_</c> + 32 字节十六进制；首次读取时自动生成。</summary>
    public string Token { get; set; } = "";

    public string? LastError { get; set; }

    [JsonIgnore]
    public string MaskedToken => TokenUtil.Mask(Token);

    public static string PathOnDisk => Path.Combine(AppPaths.ApiDir, "api.json");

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

    public static ApiSettings Load()
    {
        lock (Gate)
        {
            string path = PathOnDisk;
            if (!File.Exists(path))
            {
                var fresh = new ApiSettings { Token = NewToken() };
                try { fresh.Save(); }
                catch (Exception ex) { AppLog.Warn("Api", $"创建 api/api.json 失败：{ex.Message}"); }
                return fresh;
            }

            try
            {
                ApiSettings? settings = JsonSerializer.Deserialize<ApiSettings>(
                    File.ReadAllText(path, Encoding.UTF8), Json);
                if (settings == null) throw new InvalidDataException("解析结果为空");

                settings.Port = NormalizePort(settings.Port);
                if (string.IsNullOrWhiteSpace(settings.Token))
                {
                    settings.Token = NewToken();
                    settings.Save();
                }
                else
                {
                    // 老文件（或从别处拷来的）也收紧一次：令牌是明文，权限只能是「当前用户 + 管理员」。
                    ApiAcl.Protect(path);
                }
                return settings;
            }
            catch (Exception ex)
            {
                AppLog.Warn("Api", $"api/api.json 读取失败（不改写原文件）：{ex.Message}");
                return new ApiSettings { LastError = $"api/api.json 读取失败：{ex.Message}" };
            }
        }
    }

    public void Save()
    {
        lock (Gate)
        {
            string path = PathOnDisk;
            AtomicFile.WriteJson(path, this, Json);
            // 原子写会换成 .tmp 继承来的新文件，收紧后的 ACL 不会跟过来，每次写完都得重设。
            ApiAcl.Protect(path);
        }
    }

    public string ResetToken()
    {
        Token = NewToken();
        Save();
        return Token;
    }

    public static int NormalizePort(int port) =>
        port is >= 1024 and <= 65535 ? port : DefaultPort;

    public static string NewToken() => TokenUtil.New("la_");

    public static bool TokenEquals(string? provided, string? expected) =>
        TokenUtil.Equals(provided, expected);
}

/// <summary>设置页 / 链路用的状态。</summary>
internal sealed record ApiState(
    bool Enabled,
    bool AllowExec,
    int Port,
    string Token,
    bool Running,
    int RunningPort,
    string? LastError,
    int RunningCount,
    int QueuedCount)
{
    public string MaskedToken => TokenUtil.Mask(Token);
}
