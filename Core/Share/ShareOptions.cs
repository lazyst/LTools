using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace LTools.Core.Share;

/// <summary>对方发来内容时本机的态度（<see cref="ShareOptions.Inbound"/>）。</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ShareInbound
{
    /// <summary>直接收下：文字进剪贴板 + 「接收目录」，文件落「接收目录」。</summary>
    allow,

    /// <summary>一次一确认：每次接收先由主机弹框询问，允许后才接收；文件在允许之后才开始接收。</summary>
    confirm,

    /// <summary>一律不收：浏览器发送区变灰，强行发送 403。</summary>
    block,
}

/// <summary>
/// 局域网共享的配置（<c>configs/settings.json</c> 的 <c>Share</c> 段，见 <c>docs/share.md</c>）。
/// </summary>
/// <remarks>
/// 不单开配置文件：它不是带令牌的本机服务，和 <see cref="Ai.AiSettings"/> 不同。
/// 令牌可选、默认关；关掉不清空，再打开还是同一个地址。
/// </remarks>
public sealed class ShareOptions
{
    /// <summary>默认端口，避开 MCP 的 18766 与 Quicker 的 18765。</summary>
    public const int DefaultPort = 18767;

    /// <summary>令牌长度（16 进制位数），实际存成小写十六进制。</summary>
    public const int TokenHexLength = 16;

    /// <summary>单文件上限默认 4 GiB（字节）。</summary>
    public const long DefaultMaxUploadBytes = 4L * 1024 * 1024 * 1024;

    /// <summary>临时昵称最长 40 个字符（本机与浏览器端一致）。</summary>
    public const int DeviceNameMaxLength = 40;

    /// <summary>连接端临时昵称的兜底文案。</summary>
    public const string FallbackPeerName = "未知连接端";

    public int Port { get; set; } = DefaultPort;

    /// <summary>上次是否在共享；启动时按它恢复。</summary>
    public bool Running { get; set; }

    /// <summary>对方发来内容时怎么办：直接收 / 一次一确认 / 不收。</summary>
    public ShareInbound Inbound { get; set; } = ShareInbound.allow;

    /// <summary>接收的内容存到哪；空 = 默认 <c>&lt;数据根&gt;/share/inbox</c>。必须是绝对路径。</summary>
    public string InboxDir { get; set; } = "";

    /// <summary>
    /// 单文件上限（字节）。0 = 不限；正数 = 上限字节数。默认 4 GiB。
    /// 不再有 MB 档位或 4096 硬顶。
    /// </summary>
    public long MaxUploadBytes { get; set; } = DefaultMaxUploadBytes;

    /// <summary>是否要求访问令牌（地址变成 <c>/s/&lt;令牌&gt;</c>）。</summary>
    public bool RequireToken { get; set; }

    /// <summary>16 位小写十六进制；空 = 还没生成过。关掉开关不清空。</summary>
    public string Token { get; set; } = "";

    /// <summary>主机端临时昵称（显示给连接端、作为接收内容的来源）。空 = 使用机器名。
    /// 只是显示用昵称，**不是安全认证依据**。
    /// </summary>
    public string DeviceName { get; set; } = "";

    /// <summary>三档「接收」的界面文案（窗口下拉、右栏说明与日志共用这一份）。</summary>
    public static IReadOnlyList<KeyValuePair<ShareInbound, string>> InboundChoices { get; } =
    [
        new(ShareInbound.allow, "自动接收"),
        new(ShareInbound.confirm, "需要确认"),
        new(ShareInbound.block, "不接受"),
    ];

    /// <summary>单文件上限的预设档位（字节；0 = 不限）。</summary>
    public static IReadOnlyList<KeyValuePair<long, string>> UploadPresets { get; } =
    [
        new(200L * 1024 * 1024, "200 MB"),
        new(1L * 1024 * 1024 * 1024, "1 GB"),
        new(4L * 1024 * 1024 * 1024, "4 GB"),
        new(16L * 1024 * 1024 * 1024, "16 GB"),
        new(64L * 1024 * 1024 * 1024, "64 GB"),
        new(0, "不限"),
    ];

    /// <summary>某一档的一句话说明（下拉下方那行灰字）。</summary>
    public static string DescribeInbound(ShareInbound inbound) => inbound switch
    {
        ShareInbound.confirm => "每次接收前主机弹出确认框；未允许则不接收。",
        ShareInbound.block => "拒绝所有发送请求，并返回明确原因。",
        _ => "文本写入剪贴板并存入「接收目录」；文件存入「接收目录」，无需确认。",
    };

    /// <summary>日志里那一档的短名。</summary>
    public static string LabelInbound(ShareInbound inbound) => inbound switch
    {
        ShareInbound.confirm => "需确认",
        ShareInbound.block => "不接受",
        _ => "自动",
    };

    /// <summary>单文件上限编辑器支持的单位（B / KB / MB / GB / TB，均按 1024 进制）。</summary>
    public static IReadOnlyList<string> UploadUnits { get; } = ["B", "KB", "MB", "GB", "TB"];

    /// <summary>
    /// 把字节上限转成编辑器里的「数字 + 单位」：优先选能用整数或最多两位小数精确表示的
    /// 最大单位（TB → GB → MB → KB → B），保证回填后再解析仍是同一个字节数。
    /// </summary>
    public static (string Number, string Unit) FormatUploadEditor(long bytes)
    {
        if (bytes <= 0) return ("0", "MB");
        (string Unit, decimal Factor)[] units =
        [
            ("TB", 1024m * 1024 * 1024 * 1024),
            ("GB", 1024m * 1024 * 1024),
            ("MB", 1024m * 1024),
            ("KB", 1024m),
            ("B", 1m),
        ];
        foreach (var (unit, factor) in units)
        {
            decimal scaled = bytes * 100m / factor;
            if (bytes >= factor && scaled == decimal.Truncate(scaled))
                return ((bytes / factor).ToString("0.##", CultureInfo.InvariantCulture), unit);
        }
        return (bytes.ToString(CultureInfo.InvariantCulture), "B");
    }

    /// <summary>把字节上限转成显示文本：0 = 不限；整数或最多两位小数的最大单位，其余显示字节数。</summary>
    public static string DescribeUploadLimit(long bytes)
    {
        if (bytes <= 0) return "不限";
        var (number, unit) = FormatUploadEditor(bytes);
        return $"{number} {unit}";
    }

    private static bool TryUploadUnit(string? text, out string unit, out decimal multiplier)
    {
        string u = (text ?? "").Trim().ToUpperInvariant();
        if (u.Length == 0) u = "MB";
        multiplier = u switch
        {
            "B" => 1m,
            "KB" => 1024m,
            "MB" => 1024m * 1024,
            "GB" => 1024m * 1024 * 1024,
            "TB" => 1024m * 1024 * 1024 * 1024,
            _ => -1m,
        };
        unit = u;
        return multiplier > 0;
    }

    /// <summary>
    /// 解析自定义单文件上限：支持自由写法（<c>4mb</c> / <c>4 MB</c> / <c>1.5GB</c> / <c>512KB</c> /
    /// <c>2tb</c> / <c>3B</c>）和纯数字（按旁侧单位，默认 MB）；单位 B / KB / MB / GB / TB 大小写不敏感。
    /// 0 = 不限；小数按字节四舍五入；范围 1 字节..<see cref="long.MaxValue"/>，没有隐藏上限。
    /// </summary>
    public static bool TryParseUploadLimit(string? text, string? unit, out long bytes, out string? error)
    {
        bytes = 0;
        error = null;

        string raw = (text ?? "").Trim();
        if (raw.Length == 0)
        {
            error = "请输入数字（0 表示不限）";
            return false;
        }
        if (raw.StartsWith('-'))
        {
            error = "单文件上限不能为负数（0 表示不限）";
            return false;
        }

        int digitEnd = 0;
        while (digitEnd < raw.Length && (char.IsAsciiDigit(raw[digitEnd]) || raw[digitEnd] == '.'))
            digitEnd++;
        string number = raw[..digitEnd];
        string suffix = raw[digitEnd..].Trim();
        if (number.Length == 0
            || !decimal.TryParse(number, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal value))
        {
            error = "请输入有效的单文件上限（数字，单位 B / KB / MB / GB / TB，0 表示不限）";
            return false;
        }

        string effectiveUnit = suffix.Length > 0 ? suffix : unit ?? "MB";
        if (!TryUploadUnit(effectiveUnit, out _, out decimal multiplier))
        {
            error = "单位仅支持 B / KB / MB / GB / TB";
            return false;
        }

        decimal maxValue = long.MaxValue / multiplier;
        if (value > maxValue)
        {
            error = "单文件上限过大（最大支持到整数上限，请减小数字或改用较小单位）";
            return false;
        }
        decimal total = value * multiplier;
        decimal rounded = decimal.Round(total, 0, MidpointRounding.AwayFromZero);
        if (rounded == 0)
        {
            if (value == 0)
            {
                bytes = 0;
                return true;
            }
            error = "单文件上限过小（至少 1 字节，或输入 0 表示不限）";
            return false;
        }
        if (rounded > long.MaxValue)
        {
            error = "单文件上限过大（最大支持到整数上限，请减小数字或改用较小单位）";
            return false;
        }

        bytes = decimal.ToInt64(rounded);
        return true;
    }

    /// <summary>钳掉非法值；空的令牌不会被补一个（只有真正打开开关时才生成）。</summary>
    public ShareOptions Normalized() => new()
    {
        Port = Port is >= 1024 and <= 65535 ? Port : DefaultPort,
        Running = Running,
        Inbound = Enum.IsDefined(Inbound) ? Inbound : ShareInbound.allow,
        InboxDir = NormalizeDir(InboxDir),
        MaxUploadBytes = MaxUploadBytes < 0 ? DefaultMaxUploadBytes : MaxUploadBytes,
        RequireToken = RequireToken,
        Token = NormalizeToken(Token),
        DeviceName = CleanDeviceName(DeviceName, ""),
    };

    /// <summary>两项配置归一后是否等价（重读 / 写盘后用来决定要不要重新 <c>ShareServer.Apply</c>）。</summary>
    public bool SameAs(ShareOptions? other)
    {
        if (other == null) return false;
        return Port == other.Port
               && Running == other.Running
               && Inbound == other.Inbound
               && string.Equals(InboxDir, other.InboxDir, StringComparison.OrdinalIgnoreCase)
               && MaxUploadBytes == other.MaxUploadBytes
               && RequireToken == other.RequireToken
               && string.Equals(Token, other.Token, StringComparison.Ordinal)
               && string.Equals(DeviceName, other.DeviceName, StringComparison.Ordinal);
    }

    /// <summary>目录参数归一：空串保持空（= 跟着数据根），不是绝对路径的丢掉（回到默认）。</summary>
    public static string NormalizeDir(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return "";
        string path = dir.Trim();
        return Path.IsPathFullyQualified(path) ? path : "";
    }

    /// <summary>清理临时昵称：去控制字符 / 折叠空白 / 限 40 字符；空则用 <paramref name="fallback"/>。</summary>
    public static string CleanDeviceName(string? raw, string fallback = FallbackPeerName)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;

        var sb = new StringBuilder(raw.Length);
        bool pendingSpace = false;
        foreach (char c in raw.Trim())
        {
            if (char.IsControl(c) || char.IsWhiteSpace(c))
            {
                pendingSpace = sb.Length > 0;
                continue;
            }
            if (pendingSpace)
            {
                sb.Append(' ');
                pendingSpace = false;
            }
            sb.Append(c);
        }

        string text = sb.ToString().Trim();
        if (text.Length > DeviceNameMaxLength) text = text[..DeviceNameMaxLength].TrimEnd();
        return text.Length == 0 ? fallback : text;
    }

    /// <summary>主机端的显示昵称：配置里填了就用它，否则用机器名。</summary>
    public static string ResolveDeviceName(string? configured) =>
        CleanDeviceName(configured, CleanDeviceName(Environment.MachineName, "主机"));

    /// <summary>生成一个新令牌（16 位十六进制 = 64 bit）。</summary>
    public static string NewToken() =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(TokenHexLength / 2)).ToLowerInvariant();

    /// <summary>空串保持空；形状不对的旧值换成新的（不兼容旧格式）。</summary>
    public static string NormalizeToken(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return "";
        string t = token.Trim().ToLowerInvariant();
        return t.Length == TokenHexLength && t.All(Uri.IsHexDigit) ? t : NewToken();
    }
}
