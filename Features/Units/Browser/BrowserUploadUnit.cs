using System.IO;
using System.Text.Json.Nodes;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Features.Browser;

namespace LTools.Features.Units.Browser;

/// <summary>把本机文件填进网页的文件输入框。</summary>
/// <remarks>
/// Native Messaging 的 host→扩展方向单帧只有 1 MB，文件不能整段塞进一个命令：
/// 先 <c>element.uploadBegin</c> 建会话，再按 512 KB 分片 <c>element.uploadChunk</c>，
/// 最后 <c>element.uploadEnd</c> 在页面里拼成 File 并派发 change。
/// </remarks>
public sealed class BrowserUploadUnit : IStepUnit
{
    private const long MaxTotalBytes = 48L * 1024 * 1024;
    private const int ChunkBytes = 512 * 1024;

    public UnitSpec Spec { get; } = new()
    {
        Key = "browser.upload",
        Name = "上传网页文件",
        Category = "浏览器",
        Icon = "upload",
        Description = "把本机文件写进 <input type=file> 并派发 change（不弹系统选择框）；单次总量最多 48 MB",
        Inputs = new[]
        {
            BrowserInputs.Session(),
            BrowserInputs.Tab(),
            BrowserInputs.Locator(),
            new InputSpec("paths", "文件路径", ValueKind.text, InputEditor.multiline, Required: true,
                Description: "一行一个；可以写绝对路径或相对当前工作目录的路径"),
            BrowserInputs.Timeout(10000),
            BrowserInputs.Interval(),
        },
        Outputs = new[]
        {
            new OutputSpec("count", "文件数", ValueKind.number, "uploadCount"),
            new OutputSpec("names", "文件名", ValueKind.list),
            new OutputSpec("totalBytes", "总字节", ValueKind.number),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        BrowserLocator locator = BrowserLocator.Parse(args.Text("locator"));
        string[] paths = args.Text("paths")
            .Split(new[] { '\r', '\n', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (paths.Length == 0) throw ActionErrors.Precondition("没有要上传的文件");

        var files = new JsonArray();
        var infos = new List<(string Full, string Name, string Mime, long Length)>();
        long total = 0;
        foreach (string path in paths)
        {
            ctx.EnterIteration();
            string full = Path.GetFullPath(path);
            if (!File.Exists(full))
                throw ActionErrors.NotFound("要上传的文件不存在：" + full);

            long length = new FileInfo(full).Length;
            total += length;
            if (total > MaxTotalBytes)
                throw ActionErrors.Precondition($"上传文件总量超过 {MaxTotalBytes / 1024 / 1024} MB");

            string name = Path.GetFileName(full);
            string mime = MimeOf(full);
            infos.Add((full, name, mime, length));
            files.Add(new JsonObject
            {
                ["name"] = name,
                ["type"] = mime,
                ["size"] = length,
            });
        }

        int timeout = BrowserUnitHelpers.Timeout(args, 10000);
        int interval = Math.Clamp((int)Math.Round(args.Number("intervalMs")), 50, 5_000);
        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);

        // 把标签页钉住：分片之间用户切标签时，不能让后面的片发到另一个页面。
        int tab = CurrentTabId(bridge, ctx);
        string uploadId = IdFactory.ShortId();

        var begin = new JsonObject
        {
            ["uploadId"] = uploadId,
            ["tab"] = tab,
            ["locator"] = locator.ToString(),
            ["files"] = files,
        };

        JsonNode? result = null;
        try
        {
            BrowserUnitHelpers.CallWithWait(bridge, "element.uploadBegin", begin, timeout, interval, ctx, locator);

            for (int index = 0; index < infos.Count; index++)
            {
                (string full, _, _, long length) = infos[index];
                using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read,
                    64 * 1024, FileOptions.SequentialScan);
                var buffer = new byte[ChunkBytes];
                long sent = 0;
                while (sent < length)
                {
                    ctx.EnterIteration();
                    int read = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, length - sent));
                    if (read <= 0) throw new IOException("读取上传文件时提前结束：" + full);

                    var chunk = new JsonObject
                    {
                        ["uploadId"] = uploadId,
                        ["tab"] = tab,
                        ["index"] = index,
                        ["data"] = Convert.ToBase64String(buffer, 0, read),
                    };
                    BrowserUnitHelpers.Call(bridge, "element.uploadChunk", chunk, 15_000, ctx.Token);
                    sent += read;
                }
            }

            result = BrowserUnitHelpers.CallWithWait(bridge, "element.uploadEnd", new JsonObject
            {
                ["uploadId"] = uploadId,
                ["tab"] = tab,
            }, timeout, interval, ctx, locator, gate: InputKind.Text);
        }
        catch
        {
            // 失败也要清掉页面里攒了一半的分片，避免占内存到 5 分钟过期。
            try
            {
                BrowserUnitHelpers.Call(bridge, "element.uploadAbort", new JsonObject
                {
                    ["uploadId"] = uploadId,
                    ["tab"] = tab,
                }, 3_000, CancellationToken.None);
            }
            catch { /* 桥已断 / 页面已关：过期清理会兜底 */ }
            throw;
        }

        ctx.SetOutput("count", Value.FromNumber(BrowserUnitHelpers.Number(result, "count")));
        ctx.SetOutput("names", BrowserUnitHelpers.JsonValue(result?["names"], Value.FromList()));
        ctx.SetOutput("totalBytes", Value.FromNumber(BrowserUnitHelpers.Number(result, "totalBytes")));
    }

    private static int CurrentTabId(BrowserBridge bridge, StepContext ctx)
    {
        JsonNode? info = BrowserUnitHelpers.Call(bridge, "tabs.info", new JsonObject(), 15_000, ctx.Token);
        int id = (int)BrowserUnitHelpers.Number(info?["tab"], "id");
        if (id <= 0) throw ActionErrors.Precondition("拿不到当前标签页，无法上传");
        return id;
    }

    private static string MimeOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".txt" or ".log" or ".md" or ".csv" => "text/plain",
        ".json" => "application/json",
        ".xml" => "application/xml",
        ".html" or ".htm" => "text/html",
        ".css" => "text/css",
        ".js" => "text/javascript",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".svg" => "image/svg+xml",
        ".pdf" => "application/pdf",
        ".zip" => "application/zip",
        ".doc" => "application/msword",
        ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ".xls" => "application/vnd.ms-excel",
        ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        ".mp4" => "video/mp4",
        ".mp3" => "audio/mpeg",
        _ => "application/octet-stream",
    };
}
