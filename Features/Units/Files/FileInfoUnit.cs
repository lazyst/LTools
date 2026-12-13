using System.Globalization;
using LTools.Core.Actions;

namespace LTools.Features.Units.Files;

/// <summary>一条路径的事实：是否存在、是不是目录、大小、三个时间与只读 / 隐藏属性。</summary>
/// <remarks>
/// 与 <c>file.exists</c> 的分工：那个是「路径信息」的旧口径（含快捷方式目标、目录顶层统计），
/// 这里只回答单个路径的静态事实，不跟随 <c>.lnk</c>、不统计目录内容。路径不存在**不算失败**：
/// <c>exists = false</c>，其余字段给 0 或空串。
/// </remarks>
public sealed class FileInfoUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "file.info",
        Name = "路径详情",
        Category = "文件",
        Icon = "info",
        Description = "取单个文件或目录的事实：大小、创建 / 修改 / 访问时间、只读与隐藏；路径不存在时 exists=false，不报错",
        Kind = UnitKind.pure,
        Inputs = new[]
        {
            new InputSpec("path", "路径", ValueKind.text, InputEditor.file, Required: true,
                Description: "文件或目录；相对路径按「工作目录」解析，可以写 ${变量}"),
            new InputSpec("workdir", "工作目录", ValueKind.text, InputEditor.folder,
                Description: "相对路径的基准目录；绝对路径不受影响"),
        },
        Outputs = new[]
        {
            new OutputSpec("exists", "存在", ValueKind.@bool, "pathExists",
                Description: "路径是否存在；不存在不是失败"),
            new OutputSpec("isDirectory", "是目录", ValueKind.@bool, "isDirectory",
                Description: "是目录；文件或不存在都是假"),
            new OutputSpec("size", "字节数", ValueKind.number, "pathSize",
                Description: "文件大小（字节）；目录与不存在的路径都是 0"),
            new OutputSpec("created", "创建时间", ValueKind.text, "createdTime",
                Description: "本地时间 yyyy-MM-dd HH:mm:ss；不存在时为空串"),
            new OutputSpec("modified", "修改时间", ValueKind.text, "modifiedTime",
                Description: "本地时间 yyyy-MM-dd HH:mm:ss；不存在时为空串"),
            new OutputSpec("accessed", "访问时间", ValueKind.text, "accessedTime",
                Description: "本地时间 yyyy-MM-dd HH:mm:ss；系统关闭访问时间记录时可能不更新"),
            new OutputSpec("readOnly", "只读", ValueKind.@bool, "readOnly",
                Description: "带只读属性；不存在时是假"),
            new OutputSpec("hidden", "隐藏", ValueKind.@bool, "hidden",
                Description: "带隐藏属性；不存在时是假"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string raw = args.Text("path");
        if (raw.Trim().Length == 0) throw ActionErrors.Precondition("没有给路径");

        string path = FileText.Resolve(raw, args.Text("workdir"));
        bool isDirectory = Directory.Exists(path);
        bool isFile = File.Exists(path);
        bool exists = isDirectory || isFile;

        ctx.SetOutput("exists", Value.FromBool(exists));
        ctx.SetOutput("isDirectory", Value.FromBool(isDirectory));

        if (!exists)
        {
            ctx.SetOutput("size", Value.FromNumber(0));
            ctx.SetOutput("created", Value.FromText(""));
            ctx.SetOutput("modified", Value.FromText(""));
            ctx.SetOutput("accessed", Value.FromText(""));
            ctx.SetOutput("readOnly", Value.FromBool(false));
            ctx.SetOutput("hidden", Value.FromBool(false));
            return;
        }

        FileAttributes attributes;
        DateTime created, modified, accessed;
        long size = 0;

        try
        {
            attributes = File.GetAttributes(path);
            if (isDirectory)
            {
                var info = new DirectoryInfo(path);
                created = info.CreationTime;
                modified = info.LastWriteTime;
                accessed = info.LastAccessTime;
            }
            else
            {
                var info = new FileInfo(path);
                created = info.CreationTime;
                modified = info.LastWriteTime;
                accessed = info.LastAccessTime;
                size = info.Length;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw ActionErrors.Precondition($"读不到路径信息：{path}（{ex.Message}）", ex);
        }

        ctx.SetOutput("size", Value.FromNumber(size));
        ctx.SetOutput("created", Value.FromText(Format(created)));
        ctx.SetOutput("modified", Value.FromText(Format(modified)));
        ctx.SetOutput("accessed", Value.FromText(Format(accessed)));
        ctx.SetOutput("readOnly", Value.FromBool((attributes & FileAttributes.ReadOnly) != 0));
        ctx.SetOutput("hidden", Value.FromBool((attributes & FileAttributes.Hidden) != 0));
    }

    private static string Format(DateTime time) =>
        time == DateTime.MinValue ? "" : time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
}
