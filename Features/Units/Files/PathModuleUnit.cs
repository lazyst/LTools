using System.Globalization;
using System.IO;
using LTools.Core;
using LTools.Core.Actions;

namespace LTools.Features.Units.Files;

/// <summary>路径模块（单段模块名 <c>path</c>）：拆解 / 拼接路径、系统文件夹、临时文件路径。</summary>
public sealed class PathModuleUnit : IStepUnit
{
    private static readonly string[] Folders =
    {
        "desktop", "downloads", "documents", "pictures", "music", "videos",
        "temp", "appdata", "localAppData", "programFiles", "programFilesX86",
        "windows", "startup", "userProfile", "dataRoot",
    };

    private static readonly Dictionary<string, string> FolderLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["windows"] = "Windows 目录",
    };

    private static readonly ActionErrorKind[] PathFailures =
    {
        ActionErrorKind.notFound, ActionErrorKind.precondition, ActionErrorKind.unknown,
    };

    private static OperationSpec Op(string key, string label, string[] inputs, string[] outputs,
        string description) => new(
        key, label, inputs, outputs, UnitKind.pure, false, PathFailures, Probeable: true,
        new[] { label }, description);

    public UnitSpec Spec { get; } = new()
    {
        Key = "path",
        Name = "路径",
        Category = "文件与路径",
        Icon = "link",
        Description = "把路径拆成目录 / 文件名 / 主名 / 扩展名 / 根，或拼起来；取系统常用文件夹与临时文件路径",
        Kind = UnitKind.pure,
        DefaultOperation = "parse",
        Operations = new[]
        {
            Op("parse", "拆解路径", new[] { "path" }, new[] { "text", "dir", "name", "stem", "ext", "root", "found" },
                "把路径拆成目录 / 文件名 / 主名 / 扩展名 / 根（不碰磁盘）"),
            Op("combine", "拼接路径", new[] { "dir", "name" }, new[] { "text", "dir", "name", "stem", "ext", "root", "found" },
                "把目录和文件名拼起来（不碰磁盘）"),
            Op("folder", "系统文件夹", new[] { "folder" }, new[] { "path", "found" },
                "取桌面 / 下载 / 文档 / 临时目录 / AppData 等常用文件夹路径"),
            Op("tempPath", "临时文件路径", new[] { "ext" }, new[] { "path", "folder" },
                "生成一个临时文件路径（只给路径，不创建文件）"),
        },
        Inputs = new[]
        {
            new InputSpec("path", "路径", ValueKind.text, InputEditor.text,
                Description: "要拆的路径；相对路径原样拆，不会解析成绝对路径"),
            new InputSpec("dir", "目录", ValueKind.text, InputEditor.folder,
                Description: "拼在前面的一段；留空 = 只用文件名",
                SpecialValues: SpecialValueList.Of(("只用文件名", "", null))),
            new InputSpec("name", "文件名", ValueKind.text,
                Description: "文件名（可以带子目录，如 sub\\a.txt）"),
            new InputSpec("folder", "文件夹", ValueKind.text, InputEditor.enumList,
                Required: true, Default: Value.FromText("desktop"), Options: Folders,
                Labels: FolderLabels,
                Description: "要取哪个系统文件夹的路径；「LTools 数据目录」是配置与资源所在处"),
            new InputSpec("ext", "扩展名", ValueKind.text,
                Default: Value.FromText(".tmp"),
                Description: "例如 .txt / .png；不填就是 .tmp（只生成路径，不创建文件）"),
        },
        Outputs = new[]
        {
            new OutputSpec("text", "完整路径", ValueKind.text, "path"),
            new OutputSpec("dir", "目录", ValueKind.text),
            new OutputSpec("name", "文件名", ValueKind.text),
            new OutputSpec("stem", "主名", ValueKind.text),
            new OutputSpec("ext", "扩展名", ValueKind.text),
            new OutputSpec("root", "根", ValueKind.text),
            new OutputSpec("found", "解析成功", ValueKind.@bool),
            new OutputSpec("path", "路径", ValueKind.text, "folderPath"),
            new OutputSpec("folder", "临时目录", ValueKind.text),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string op = args.Text("operation").Trim().ToLowerInvariant();
        switch (op)
        {
            case "parse": Parse(ctx, args); break;
            case "combine": Combine(ctx, args); break;
            case "folder": Folder(ctx, args); break;
            case "temppath": TempPath(ctx, args); break;
            default: throw new ActionException($"未知路径操作：{op}");
        }
    }

    private static void Parse(StepContext ctx, StepArgs args) => Split(ctx, args.Text("path").Trim());

    private static void Combine(StepContext ctx, StepArgs args)
    {
        string dir = args.Text("dir").Trim();
        string name = args.Text("name").Trim();
        if (name.Length == 0) throw new ActionException("文件名不能为空");

        string path;
        try
        {
            path = dir.Length == 0 ? name : Path.Combine(dir, name);
        }
        catch (ArgumentException ex)
        {
            throw new ActionException($"拼不出合法路径：{ex.Message}", ex);
        }

        Split(ctx, path);
    }

    private static void Split(StepContext ctx, string path)
    {
        ctx.SetOutput("text", Value.FromText(path));

        if (path.Length == 0)
        {
            SetParts(ctx, "", "", "", "", "", false);
            return;
        }

        try
        {
            string dir = Path.GetDirectoryName(path) ?? "";
            string name = Path.GetFileName(path);
            string stem = Path.GetFileNameWithoutExtension(path);
            string ext = Path.GetExtension(path).TrimStart('.');
            string root = Path.GetPathRoot(path) ?? "";
            bool ok = name.Length > 0 || dir.Length > 0;
            SetParts(ctx, dir, name, stem, ext, root, ok);
        }
        catch (ArgumentException)
        {
            SetParts(ctx, "", "", "", "", "", false);
        }
    }

    private static void SetParts(StepContext ctx, string dir, string name, string stem,
        string ext, string root, bool found)
    {
        ctx.SetOutput("dir", Value.FromText(dir));
        ctx.SetOutput("name", Value.FromText(name));
        ctx.SetOutput("stem", Value.FromText(stem));
        ctx.SetOutput("ext", Value.FromText(ext));
        ctx.SetOutput("root", Value.FromText(root));
        ctx.SetOutput("found", Value.FromBool(found));
    }

    private static void Folder(StepContext ctx, StepArgs args)
    {
        string folder = args.Text("folder").Trim();
        string path = ResolveFolder(folder);
        ctx.SetOutput("path", Value.FromText(path));
        ctx.SetOutput("found", Value.FromBool(path.Length > 0 && Directory.Exists(path)));
    }

    private static string ResolveFolder(string folder) => folder.ToLowerInvariant() switch
    {
        "desktop" => Special(Environment.SpecialFolder.DesktopDirectory),
        "downloads" => Downloads(),
        "documents" => Special(Environment.SpecialFolder.MyDocuments),
        "pictures" => Special(Environment.SpecialFolder.MyPictures),
        "music" => Special(Environment.SpecialFolder.MyMusic),
        "videos" => Special(Environment.SpecialFolder.MyVideos),
        "temp" => Path.TrimEndingDirectorySeparator(Path.GetTempPath()),
        "appdata" => Special(Environment.SpecialFolder.ApplicationData),
        "localappdata" => Special(Environment.SpecialFolder.LocalApplicationData),
        "programfiles" => Special(Environment.SpecialFolder.ProgramFiles),
        "programfilesx86" => Special(Environment.SpecialFolder.ProgramFilesX86),
        "windows" => Special(Environment.SpecialFolder.Windows),
        "startup" => Special(Environment.SpecialFolder.Startup),
        "userprofile" => Special(Environment.SpecialFolder.UserProfile),
        "dataroot" => AppPaths.DataRoot,
        _ => throw new ActionException(
            $"文件夹只能是 desktop / downloads / documents / pictures / music / videos / " +
            $"temp / appdata / localAppData / programFiles / programFilesX86 / windows / startup / " +
            $"userProfile / dataRoot（当前 {folder}）"),
    };

    private static string Special(Environment.SpecialFolder folder) => Environment.GetFolderPath(folder);

    private static string Downloads()
    {
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string path = profile.Length > 0 ? Path.Combine(profile, "Downloads") : "";
        return Directory.Exists(path) ? path : Special(Environment.SpecialFolder.UserProfile);
    }

    private static void TempPath(StepContext ctx, StepArgs args)
    {
        string folder = Path.GetTempPath();
        string ext = NormalizeExtension(args.Text("ext"));

        string path;
        do
        {
            ctx.EnterIteration();
            path = Path.Combine(folder, $"ltools-{DateTime.Now:yyyyMMdd-HHmmss}-{IdFactory.ShortId(4)}" + ext);
        }
        while (File.Exists(path) || Directory.Exists(path));

        ctx.SetOutput("path", Value.FromText(path));
        ctx.SetOutput("folder", Value.FromText(Path.TrimEndingDirectorySeparator(folder)));
    }

    private static string NormalizeExtension(string raw)
    {
        string ext = (raw ?? "").Trim();
        if (ext.Length == 0) return ".tmp";
        if (ext.Contains('\\') || ext.Contains('/') || ext.Contains(':'))
            throw new ActionException($"扩展名里不能带路径分隔符（当前 {ext}）");
        return ext.StartsWith('.') ? ext : "." + ext;
    }
}
