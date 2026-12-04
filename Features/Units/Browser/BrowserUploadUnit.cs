using System.IO;
using System.Text.Json.Nodes;
using LTools.Core.Actions;
using LTools.Features.Browser;

namespace LTools.Features.Units.Browser;

/// <summary>把本机文件填进网页的文件输入框。</summary>
public sealed class BrowserUploadUnit : IStepUnit
{
    private const long MaxTotalBytes = 48L * 1024 * 1024;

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
        long total = 0;
        var names = new List<Value>();
        foreach (string path in paths)
        {
            string full = Path.GetFullPath(path);
            if (!File.Exists(full))
                throw ActionErrors.NotFound("要上传的文件不存在：" + full);

            long length = new FileInfo(full).Length;
            total += length;
            if (total > MaxTotalBytes)
                throw ActionErrors.Precondition($"上传文件总量超过 {MaxTotalBytes / 1024 / 1024} MB");

            files.Add(new JsonObject
            {
                ["name"] = Path.GetFileName(full),
                ["type"] = MimeOf(full),
                ["size"] = length,
                ["data"] = Convert.ToBase64String(File.ReadAllBytes(full)),
            });
            names.Add(Value.FromText(Path.GetFileName(full)));
        }

        int timeout = BrowserUnitHelpers.Timeout(args, 10000);
        int interval = Math.Clamp((int)Math.Round(args.Number("intervalMs")), 50, 5_000);
        var parameters = new JsonObject
        {
            ["locator"] = locator.ToString(),
            ["files"] = files,
        };

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(args, timeout);
        JsonNode? result = BrowserUnitHelpers.CallWithWait(
            bridge, "element.upload", parameters, timeout, interval, ctx, locator);

        ctx.SetOutput("count", Value.FromNumber(BrowserUnitHelpers.Number(result, "count")));
        ctx.SetOutput("names", Value.FromList(names));
        ctx.SetOutput("totalBytes", Value.FromNumber(total));
    }

    private static string MimeOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".pdf" => "application/pdf",
        ".txt" => "text/plain",
        ".csv" => "text/csv",
        ".json" => "application/json",
        ".zip" => "application/zip",
        ".mp4" => "video/mp4",
        _ => "application/octet-stream",
    };
}
