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
}
