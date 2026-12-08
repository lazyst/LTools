using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace LTools.Core.Web;

/// <summary>一条 Web 应用审计记录。</summary>
/// <param name="At">Unix 毫秒；写盘时转成 ISO 8601。</param>
/// <param name="App">应用 key。</param>
/// <param name="User">用户名；匿名会话写 <c>anonymous</c>。</param>
/// <param name="Event">事件名（<c>login</c> / <c>state</c> / 页面声明的事件）。</param>
/// <param name="Result">结果：<c>ok</c> / <c>denied</c> / <c>failed</c> / <c>busy</c> / <c>closed</c>。</param>
/// <param name="Ms">耗时毫秒；不是事件就写 0。</param>
/// <param name="Remote">来源地址；本机是 <c>127.0.0.1</c>。</param>
/// <param name="Detail">补充说明：错误 kind、被拒原因。**不放密码、令牌、页面正文。**</param>
internal sealed record WebAuditEntry(
    long At,
    string App,
    string? User,
    string Event,
    string Result,
    int Ms,
    string? Remote,
    string? Detail);

/// <summary>
/// Web 应用的审计流水（<c>api/web-audit.jsonl</c>）：一行一条 JSON，1 MB 轮转一份。
/// </summary>
/// <remarks>
/// <para>
/// 审计是「远程执行了本机动作」唯一的追责线索，所以登录、事件、拒绝、关闭都记；但**只记事件名与结果**，
/// 不记密码、令牌、请求体、页面内容——审计文件本身在 <c>api/</c> 下受 ACL 保护，也不能当凭据泄露的第二个出口。
/// </para>
/// <para>
/// 写失败只警告、不抛：审计挂掉不该让用户的按钮点不动。
/// </para>
/// </remarks>
internal sealed class WebAudit
{
    /// <summary>单个文件上限；超过就把它挪成 <c>web-audit.1.jsonl</c> 再重新写。</summary>
    public const long MaxBytes = 1024 * 1024;

    public static string PathOnDisk => Path.Combine(AppPaths.ApiDir, "web-audit.jsonl");

    /// <summary>进程级默认实例（真实现场用这个）。</summary>
    public static WebAudit Default { get; } = new(PathOnDisk);

    private static readonly UTF8Encoding Utf8NoBom = new(false);

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly object _gate = new();
    private readonly string _path;
    private readonly long _maxBytes;
    private bool _warned;

    public WebAudit(string path, long maxBytes = MaxBytes)
    {
        _path = path;
        _maxBytes = Math.Max(1024, maxBytes);
    }

    /// <summary>这个实例写的文件（自测 / 诊断用）。</summary>
    public string FilePath => _path;

    /// <summary>追加一条；任何异常都吞掉并只警告一次（下次成功后再允许警告）。</summary>
    public void Append(WebAuditEntry entry)
    {
        string line = Line(entry);
        lock (_gate)
        {
            try
            {
                string dir = Path.GetDirectoryName(_path) ?? "";
                if (dir.Length > 0) Directory.CreateDirectory(dir);

                var info = new FileInfo(_path);
                if (info.Exists && info.Length + line.Length + 1 > _maxBytes) Rotate();

                File.AppendAllText(_path, line + "\n", Utf8NoBom);
                _warned = false;
            }
            catch (Exception ex)
            {
                if (_warned) return;
                _warned = true;
                AppLog.Warn("Web", $"写 Web 审计失败（{Path.GetFileName(_path)}）：{ex.Message}");
            }
        }
    }

    /// <summary>把一条记录序列化成单行 JSON（自测直接比对这一行）。</summary>
    public static string Line(WebAuditEntry entry) => JsonSerializer.Serialize(new
    {
        at = DateTimeOffset.FromUnixTimeMilliseconds(entry.At).UtcDateTime
            .ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture),
        app = entry.App,
        user = string.IsNullOrWhiteSpace(entry.User) ? "anonymous" : entry.User,
        @event = entry.Event,
        result = entry.Result,
        ms = entry.Ms,
        remote = entry.Remote,
        detail = entry.Detail,
    }, Json);

    private void Rotate()
    {
        string rotated = Path.ChangeExtension(_path, ".1.jsonl");
        File.Move(_path, rotated, overwrite: true);
    }
}
