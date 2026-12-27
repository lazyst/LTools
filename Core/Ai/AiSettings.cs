using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using LTools.Core;

namespace LTools.Core.Ai;

/// <summary>
/// AI 接入配置（<c>ai/mcp.json</c>）：总开关、端口、令牌。
/// </summary>
/// <remarks>
/// <para>
/// 这些字段**不进** 应用配置 <c>configs/</c>：它们是一个带令牌的本机服务配置，和用户动作清单是两回事。
/// 配置域 <c>ai</c> 经 <c>config_get / config_patch</c> 只能改 <see cref="Enabled"/> / <see cref="Port"/>；
/// <see cref="AllowRealRun"/> 与 <see cref="Token"/> 只读（真跑闸门与重置令牌仍由用户在设置页操作）。
/// </para>
/// <para>
/// **两个开关**：服务开关（<see cref="Enabled"/>）= agent 能连上；真跑开关（<see cref="AllowRealRun"/>）
/// = 允许在真实环境执行（动键鼠 / 浏览器 / 命令 / 脚本）。关掉真跑时只能读正式库、写草稿、静态校验。
/// 边界是「没有直接改正式动作内容的文本 / JSON 写工具」：草稿经 <c>ltools_staging_adopt</c>（先 save；
/// replace 需来源未被改）或用户点采纳落正式库。
/// </para>
/// <para>
/// 令牌只存本机、设置页可复制 / 重置、日志与 <c>health</c> 回执里永远打码。
/// </para>
/// <para>
/// 完整备份只在包内 <c>ai/mcp.json</c> 导出偏好字段（<see cref="Enabled"/> / <see cref="Port"/> / <see cref="AllowRealRun"/>）：
/// 令牌、<see cref="LastError"/>、知识包、审计与调试日志都不进备份；导入时保留本机令牌（缺失或读坏时生成新令牌）。
/// </para>
/// </remarks>
internal sealed class AiSettings
{
    /// <summary>默认端口。避开 Quicker 的 18765，两个程序可以同时开。</summary>
    public const int DefaultPort = 18766;

    /// <summary>总开关（默认关）：用户主动启用后 AI 客户端才能连上这个本机服务。</summary>
    public bool Enabled { get; set; } = false;

    public int Port { get; set; } = DefaultPort;

    /// <summary><c>lt_</c> + 32 字节十六进制；首次读取时自动生成。</summary>
    public string Token { get; set; } = "";

    /// <summary>
    /// 允许 MCP 在真实环境里执行（默认关）：<c>ltools_staging_run</c>、<c>ltools_actions_run</c>、浏览器只读工具
    /// （<c>ltools_browser_inspect</c> / <c>open</c> / <c>tabs</c>）、只读执行 <c>ltools_probe</c>
    /// 与 HTTP 试探 <c>ltools_http</c> 都受它管，关着时直接返回 <c>real_run_disabled</c>。
    /// 真跑会以 LTools 的权限动键鼠、操作浏览器、执行草稿 / 正式动作里的命令 / 脚本，所以必须由用户在设置页显式打开。
    /// </summary>
    public bool AllowRealRun { get; set; } = false;

    /// <summary>最近一次启动 / 工具调用的错误（只给设置页和 health 看，不含敏感内容）。</summary>
    public string? LastError { get; set; }

    [JsonIgnore]
    public string MaskedToken => Mask(Token);

    public static string PathOnDisk => System.IO.Path.Combine(AppPaths.AiDir, "mcp.json");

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

    /// <summary>
    /// 读配置；文件不存在时给默认值并生成令牌。**已存在但读不出来时绝不覆盖原文件**：
    /// 一次短暂读锁 / 手改坏了 JSON，不应该把用户的令牌和开关一起清掉。
    /// </summary>
    public static AiSettings Load()
    {
        lock (Gate)
        {
            string path = PathOnDisk;
            if (!File.Exists(path))
            {
                var fresh = new AiSettings { Token = NewToken() };
                try { fresh.Save(); }
                catch (Exception ex) { AppLog.Warn("Ai", $"创建 ai/mcp.json 失败：{ex.Message}"); }
                return fresh;
            }

            AiSettings settings;
            try
            {
                settings = JsonSerializer.Deserialize<AiSettings>(File.ReadAllText(path, Encoding.UTF8), Json)
                           ?? throw new InvalidDataException("解析结果为空");
            }
            catch (Exception ex)
            {
                // 不 Save：保留原文件，用户修好 / 解除占用后还能恢复；令牌也不会被换掉。
                AppLog.Warn("Ai", $"ai/mcp.json 读取失败，使用内存默认值（不改写原文件）：{ex.Message}");
                return new AiSettings { LastError = $"ai/mcp.json 读取失败：{ex.Message}" };
            }

            settings.Port = NormalizePort(settings.Port);
            if (string.IsNullOrWhiteSpace(settings.Token))
            {
                settings.Token = NewToken();
                try { settings.Save(); }
                catch (Exception ex) { AppLog.Warn("Ai", $"写入 ai/mcp.json 失败：{ex.Message}"); }
            }

            return settings;
        }
    }

    /// <summary>
    /// 只读加载（stdio 桥用）：不生成令牌、不写文件。读不到 / 没有令牌时返回 null 并给原因。
    /// </summary>
    public static AiSettings? TryLoad(out string? error)
    {
        error = null;
        lock (Gate)
        {
            string path = PathOnDisk;
            if (!File.Exists(path))
            {
                error = "ai/mcp.json 不存在：先启动 LTools 并在 设置 → 连接 → AI 助手 里启用服务";
                return null;
            }

            try
            {
                AiSettings? settings = JsonSerializer.Deserialize<AiSettings>(
                    File.ReadAllText(path, Encoding.UTF8), Json);
                if (settings == null || string.IsNullOrWhiteSpace(settings.Token))
                {
                    error = "ai/mcp.json 里没有访问令牌：先在 设置 → 连接 → AI 助手 里启用服务";
                    return null;
                }

                if (!settings.Enabled)
                {
                    error = "MCP 服务未启用：先在 设置 → 连接 → AI 助手 打开「启用本机 MCP 服务」";
                    return null;
                }

                settings.Port = NormalizePort(settings.Port);
                return settings;
            }
            catch (Exception ex)
            {
                error = "ai/mcp.json 读取失败：" + ex.Message;
                return null;
            }
        }
    }

    /// <summary>
    /// 严格只读 <c>ai/mcp.json</c>（MCP 配置读写用）：文件不存在返回默认实例（不生成令牌、不写盘）；
    /// 存在但无法解析时抛 <see cref="InvalidOperationException"/>（消息以「配置文件无法解析」开头，供工具映射 config_invalid）。
    /// </summary>
    internal static AiSettings LoadStrict()
    {
        lock (Gate)
        {
            string path = PathOnDisk;
            if (!File.Exists(path)) return new AiSettings { Token = "" };
            try
            {
                return JsonSerializer.Deserialize<AiSettings>(File.ReadAllText(path, Encoding.UTF8), Json)
                       ?? throw new InvalidDataException("解析结果为空");
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("配置文件无法解析：" + path, ex);
            }
        }
    }

    /// <summary>锁内严格读 → 改 → 原子写；回调抛错时不写盘。</summary>
    internal static T Modify<T>(Func<AiSettings, (AiSettings Next, T Value)> change)
    {
        lock (Gate)
        {
            AiSettings current = LoadStrict();
            (AiSettings next, T value) = change(current);
            next.Save();
            return value;
        }
    }

    /// <summary>写回配置（原子替换）。</summary>
    public void Save() => SaveTo(PathOnDisk);

    /// <summary>写到指定路径（原子替换；导入备份合并阶段写进临时目录用）。</summary>
    internal void SaveTo(string path)
    {
        lock (Gate)
        {
            AtomicFile.WriteJson(path, this, Json);
        }
    }

    /// <summary>按磁盘 JSON 形状解析（不生成令牌、不写盘；端口归一）。</summary>
    internal static AiSettings ParseJson(string json)
    {
        AiSettings parsed = JsonSerializer.Deserialize<AiSettings>(json, Json)
                            ?? throw new InvalidDataException("解析结果为空");
        parsed.Port = NormalizePort(parsed.Port);
        return parsed;
    }

    /// <summary>备份里的 AI 接入偏好（只保留开关 / 端口 / 真跑，令牌与错误字段清空）。</summary>
    internal static AiSettings ParseBackupJson(string json)
    {
        AiSettings parsed = ParseJson(json);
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
            ["allowRealRun"] = AllowRealRun,
        };
        return JsonSerializer.Serialize(view, Json);
    }

    /// <summary>设置页「重置令牌」。</summary>
    public string ResetToken()
    {
        Token = NewToken();
        Save();
        return Token;
    }

    /// <summary>端口规范到 1024–65535；非法值回默认。</summary>
    public static int NormalizePort(int port) =>
        port is >= 1024 and <= 65535 ? port : DefaultPort;

    /// <summary>生成令牌：<c>lt_</c> + 32 字节随机（64 位十六进制）。</summary>
    public static string NewToken() => TokenUtil.New("lt_");

    /// <summary>定长时间的令牌比较（长度不同直接 false，仍不泄露前缀）。</summary>
    public static bool TokenEquals(string? provided, string? expected) =>
        TokenUtil.Equals(provided, expected);

    /// <summary>打码显示（日志 / health / 截图里都只出现这一种形态）。</summary>
    public static string Mask(string? token) => TokenUtil.Mask(token);

    /// <summary>
    /// <c>LTools.exe</c> 的完整路径（提权主程序；仅用于说明 / 兼容已提权客户端）。
    /// </summary>
    /// <remarks>
    /// **别用 <c>Environment.ProcessPath</c>**：AI 页在宿主里时那是 <c>UiHost.exe</c>，
    /// 给出去的 stdio 命令会拉起一个没有 <c>--mcp-stdio</c> 模式的进程。两个 exe 永远同目录
    /// （见 <c>UiHost</c> 的部署约定），按数据根 / 程序目录找就行。
    /// </remarks>
    public static string ToolsExePath
    {
        get
        {
            string candidate = System.IO.Path.Combine(AppPaths.AppDirectory, "LTools.exe");
            return System.IO.File.Exists(candidate) ? candidate : Environment.ProcessPath ?? "LTools.exe";
        }
    }

    /// <summary>
    /// stdio 桥的启动程序：**必须用 asInvoker 的 <c>UiHost.exe</c>**。
    /// </summary>
    /// <remarks>
    /// <c>LTools.exe</c> 的清单是 <c>requireAdministrator</c>；普通权限的 MCP 客户端用
    /// <c>CreateProcess</c> 拉起它只会得到 <c>ERROR_ELEVATION_REQUIRED (740)</c>，不会自动弹 UAC。
    /// 桥只做 stdin → localhost HTTP 的字节转发，不需要管理员权限。
    /// </remarks>
    public static string StdioExePath
    {
        get
        {
            string candidate = System.IO.Path.Combine(AppPaths.AppDirectory, "UiHost.exe");
            return System.IO.File.Exists(candidate) ? candidate : ToolsExePath;
        }
    }

    /// <summary>MCP 客户端配置片段（设置页「复制配置」）。</summary>
    public string ClientConfigJson(string kind)
    {
        string url = $"http://127.0.0.1:{Port}/mcp";
        string token = Token;

        return kind.ToLowerInvariant() switch
        {
            "opencode" => $$"""
{
  "mcp": {
    "ltools": {
      "type": "remote",
      "url": "{{url}}",
      "headers": { "Authorization": "Bearer {{token}}" },
      "enabled": true
    }
  }
}
""",
            "claude" => $$"""
{
  "mcpServers": {
    "ltools": {
      "type": "http",
      "url": "{{url}}",
      "headers": { "Authorization": "Bearer {{token}}" }
    }
  }
}
""",
            "codex" => $$"""
[mcp_servers.ltools]
url = "{{url}}"
http_headers = { Authorization = "Bearer {{token}}" }
""",
            // stdio：客户端拉起 asInvoker 的桥进程，桥自己读本机令牌，所以只要命令 + 参数
            "stdio" => $"\"{StdioExePath}\" --mcp-stdio",
            _ => $$"""
{
  "mcpServers": {
    "ltools": {
      "url": "{{url}}",
      "headers": { "Authorization": "Bearer {{token}}" }
    }
  }
}
""",
        };
    }
}
