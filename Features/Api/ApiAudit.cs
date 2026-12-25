using System.Text;
using System.Text.Json;
using LTools.Core;
using LTools.Core.Api;

namespace LTools.Features.Api;

/// <summary>本地接口审计：只记元数据，绝不写令牌。超过 1 MB 直接重开一份（有界）。</summary>
internal static class ApiAudit
{
    private const long MaxBytes = 1024 * 1024;
    private static readonly object Gate = new();
    private static bool _protected;

    public static void Write(string op, string target, string result, long elapsedMs,
        Microsoft.AspNetCore.Http.HttpContext ctx)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.ApiDir);
            string path = Path.Combine(AppPaths.ApiDir, "audit.jsonl");

            lock (Gate)
            {
                if (File.Exists(path) && new FileInfo(path).Length > MaxBytes) File.Delete(path);

                string line = JsonSerializer.Serialize(new
                {
                    time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                    op,
                    target,
                    result,
                    elapsedMs,
                    remote = ctx.Connection.RemoteIpAddress?.ToString() ?? "",
                });

                File.AppendAllText(path, line + "\n", Encoding.UTF8);
                // 每次启动后至少收紧一次（文件可能是上次留下的、或 ACL 被外部改回）；
                // ApiAcl 自己按「路径 + 时间戳」去重，正常写入不会每次都重设。
                if (!_protected)
                {
                    ApiAcl.Protect(path);
                    _protected = true;
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("Api", $"审计写入失败：{ex.Message}");
        }
    }

    /// <summary>最近 <paramref name="count"/> 条结构化审计（<c>ltools_audit_query</c> 用；坏行跳过）。</summary>
    public static IReadOnlyList<ApiAuditEntry> TailEntries(int count)
    {
        count = Math.Clamp(count, 1, 500);
        try
        {
            string path = Path.Combine(AppPaths.ApiDir, "audit.jsonl");
            if (!File.Exists(path)) return Array.Empty<ApiAuditEntry>();

            var lines = new Queue<string>();
            foreach (string line in File.ReadLines(path, Encoding.UTF8))
            {
                lines.Enqueue(line);
                if (lines.Count > count) lines.Dequeue();
            }

            var entries = new List<ApiAuditEntry>();
            foreach (string line in lines)
            {
                try
                {
                    ApiAuditEntry? entry = JsonSerializer.Deserialize<ApiAuditEntry>(line, ReadOptions);
                    if (entry != null) entries.Add(entry);
                }
                catch
                {
                    // 单行损坏不影响其余审计记录。
                }
            }
            return entries;
        }
        catch
        {
            return Array.Empty<ApiAuditEntry>();
        }
    }

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };
}

/// <summary>一行本地接口审计（<c>api/audit.jsonl</c>）。</summary>
internal sealed class ApiAuditEntry
{
    public string Time { get; set; } = "";
    public string Op { get; set; } = "";
    public string Target { get; set; } = "";
    public string Result { get; set; } = "";
    public long ElapsedMs { get; set; }
    public string Remote { get; set; } = "";
}
