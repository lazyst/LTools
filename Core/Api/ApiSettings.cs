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
/// 日志 / 状态回执一律打码；完整备份只导出偏好字段（<see cref="Enabled"/> / <see cref="AllowExec"/> / <see cref="Port"/>），
/// 令牌、<see cref="LastError"/> 与 <c>audit.jsonl</c> 永不进备份；导入保留本机令牌（缺失或读坏时生成新令牌）。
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
            AtomicFile.WriteJson(PathOnDisk, this, Json);
            // 原子写会换成 .tmp 继承来的新文件，收紧后的 ACL 不会跟过来，每次写完都得重设。
            ApiAcl.Protect(PathOnDisk);
        }
    }

    /// <summary>写到指定路径（原子替换；导入备份合并阶段写进临时目录用）。</summary>
    internal void SaveTo(string path)
    {
        lock (Gate)
        {
            AtomicFile.WriteJson(path, this, Json);
        }
    }

    /// <summary>
    /// 严格只读 <c>api/api.json</c>：文件不存在返回默认实例（不生成令牌、不写盘）；
    /// 存在但无法解析时抛 <see cref="InvalidOperationException"/>。
    /// </summary>
    internal static ApiSettings LoadStrict()
    {
        lock (Gate)
        {
            string path = PathOnDisk;
            if (!File.Exists(path)) return new ApiSettings { Token = "" };
            try
            {
                return ParseJson(File.ReadAllText(path, Encoding.UTF8));
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("配置文件无法解析：" + path, ex);
            }
        }
    }

    /// <summary>按磁盘 JSON 形状解析（不生成令牌、不写盘；端口归一）。</summary>
    internal static ApiSettings ParseJson(string json)
    {
        ApiSettings parsed = JsonSerializer.Deserialize<ApiSettings>(json, Json)
                             ?? throw new InvalidDataException("解析结果为空");
        parsed.Port = NormalizePort(parsed.Port);
        return parsed;
    }

    /// <summary>备份里的本地接口偏好（只保留开关 / 允许执行 / 端口，令牌与错误字段清空）。</summary>
    internal static ApiSettings ParseBackupJson(string json)
    {
        ApiSettings parsed = ParseJson(json);
        parsed.Token = "";
        parsed.LastError = null;
        return parsed;
    }

    /// <summary>导出到备份时只写偏好字段，不带令牌与最近错误。</summary>
    internal string ToBackupJson()
    {
        var view = new Dictionary<string, object?>
        {
            ["enabled"] = Enabled,
            ["port"] = NormalizePort(Port),
            ["allowExec"] = AllowExec,
        };
        return JsonSerializer.Serialize(view, Json);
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
