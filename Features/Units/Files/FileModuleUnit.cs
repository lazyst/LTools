using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Link;
using LTools.Features.Selection;

namespace LTools.Features.Units.Files;

/// <summary>
/// 文件模块（单段模块名 <c>file</c>）：打开 / 定位 / 读写 / 列目录 / 搜内容 / 哈希 / 选择 /
/// 选中项 / 路径信息 / 复制移动删除建目录重命名 / 压缩解压。
/// </summary>
public sealed class FileModuleUnit : IStepUnit
{
    private static readonly string[] Includes = { "files", "folders", "both" };
    private static readonly string[] ListSorts = { "name", "size", "time" };
    private static readonly string[] SelectionSorts = { "none", "name", "size", "modified" };
    private static readonly string[] Algorithms = { "md5", "sha1", "sha256", "crc32" };
    private static readonly string[] SelectKinds = { "openFile", "saveFile", "folder" };

    private static readonly Dictionary<string, string> ListSortLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["name"] = "按名称",
        ["size"] = "按大小",
        ["time"] = "按修改时间",
    };

    private static readonly Dictionary<string, string> SelectionSortLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["none"] = "不排序",
        ["name"] = "按名称",
        ["size"] = "按大小",
        ["modified"] = "按修改时间",
    };

    private static readonly Dictionary<string, string> AlgorithmLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["md5"] = "MD5",
        ["sha1"] = "SHA-1",
        ["sha256"] = "SHA-256",
        ["crc32"] = "CRC32",
    };

    private static readonly ActionErrorKind[] FileFailures =
    {
        ActionErrorKind.notFound, ActionErrorKind.precondition, ActionErrorKind.unknown,
    };

    private static OperationSpec Op(string key, string label, string[] inputs, string[] outputs,
        string description, UnitKind kind = UnitKind.action, bool human = false, bool probe = false,
        string[]? keywords = null) => new(
        key, label, inputs, outputs, kind, human, FileFailures, probe,
        keywords ?? new[] { label }, description);

    public UnitSpec Spec { get; } = new()
    {
        Key = "file",
        Name = "文件",
        Category = "文件与路径",
        Icon = "files",
        Description = "打开 / 定位 / 读写 / 列目录 / 搜内容 / 哈希 / 选择 / 路径信息 / 复制移动删除建目录重命名 / 压缩解压",
        Kind = UnitKind.action,
        DefaultOperation = "read",
        Operations = new[]
        {
            Op("open", "用默认程序打开文件", new[] { "path", "workdir" }, new[] { "target" },
                "按文件关联的默认程序打开文件（.xlsx 交给 Excel、.png 交给看图工具）；只处理文件，文件夹用 explorerShow / explorerOpen"),
            Op("explorerShow", "定位文件", new[] { "path" }, new[] { "path", "ok" },
                "在资源管理器中选中并定位一个文件或文件夹"),
            Op("explorerOpen", "打开文件夹", new[] { "path" }, new[] { "path", "ok" },
                "在资源管理器中打开文件夹（传文件时打开它所在目录）"),
            Op("explorerPath", "资源管理器路径", Array.Empty<string>(),
                new[] { "path", "all", "count", "found" },
                "读取前台资源管理器窗口的当前文件夹（另有全部已打开窗口的路径）", UnitKind.pure, probe: true),
            Op("read", "读取文件", new[] { "path", "encoding", "workdir" }, new[] { "text", "found" },
                "读取文本文件；相对路径按「工作目录」解析（默认 LTools 目录）", UnitKind.pure, probe: true),
            Op("write", "写入文件", new[] { "path", "text", "append", "encoding", "workdir" },
                new[] { "path", "ok" }, "把文本写入文件；目录不存在时自动创建"),
            Op("list", "列出文件夹", new[] { "path", "glob", "include", "subfolders", "limit", "workdir", "sort", "descending" },
                new[] { "list", "count", "text", "truncated", "folder", "sizes", "times" },
                "按通配符列出目录里的文件 / 子文件夹（可递归），带大小与修改时间，可按名称 / 大小 / 时间排序",
                UnitKind.pure, probe: true),
            Op("search", "按内容搜文件", new[] { "path", "pattern", "glob", "ignoreCase", "maxResults", "recursive", "workdir" },
                new[] { "list", "count", "truncated", "skipped" },
                "在目录的文本文件里按字面内容搜索，返回文件 / 行号 / 该行内容；二进制与读不了的文件跳过",
                UnitKind.pure),
            Op("hash", "文件哈希", new[] { "path", "algorithm", "workdir" },
                new[] { "hash", "algorithm", "size", "found" },
                "算文件的 MD5 / SHA-1 / SHA-256 / CRC32（流式读取，大文件也行）", UnitKind.pure, probe: true),
            Op("select", "选择文件", new[] { "kind", "title", "filter", "initialDir" }, new[] { "path", "found" },
                "弹出文件 / 文件夹选择框；取消时 found = false。起始位置可填文件夹，也可填完整目标文件",
                UnitKind.pure, human: true),
            Op("selection", "选中的文件", new[] { "useClipboardFallback", "waitMs", "sortBy", "descending" },
                new[] { "list", "count", "first", "names", "folder", "text", "found" },
                "读取资源管理器 / 桌面里选中的文件或文件夹路径；拿不到只是 found = false", UnitKind.pure),
            Op("info", "路径信息", new[] { "path", "workdir" },
                new[]
                {
                    "exists", "isFile", "isFolder", "size", "created", "modified", "accessed",
                    "readOnly", "hidden", "isSystem", "fileCount", "totalSize", "lnkTarget",
                },
                "取单个文件或目录的事实：是否存在、类型、大小、时间、只读 / 隐藏 / 系统属性；路径不存在时 exists=false，不报错",
                UnitKind.pure, probe: true),
            Op("copy", "复制", new[] { "path", "target", "overwrite", "workdir" }, new[] { "path", "ok" },
                "复制文件或目录"),
            Op("move", "移动", new[] { "path", "target", "overwrite", "workdir" }, new[] { "path", "ok" },
                "移动文件或目录"),
            Op("delete", "删除", new[] { "path", "workdir" }, new[] { "path", "ok" },
                "删除文件或目录（目录递归删除）"),
            Op("mkdir", "新建目录", new[] { "path", "workdir" }, new[] { "path", "ok" },
                "新建目录（已存在不报错）"),
            Op("rename", "重命名", new[] { "path", "target", "overwrite", "workdir" }, new[] { "path", "ok" },
                "重命名文件或目录"),
            Op("zip", "压缩成 zip", new[] { "path", "target", "overwrite" }, new[] { "path", "count", "size" },
                "把文件夹或文件压成 zip；目标留空 = 源旁边同名 .zip"),
            Op("unzip", "解压 zip", new[] { "path", "target", "overwrite" }, new[] { "path", "count", "size" },
                "把 zip 解压到目标目录；目标已存在时按「覆盖」决定"),
        },
        Inputs = new[]
        {
            new InputSpec("path", "路径 / 源", ValueKind.text, InputEditor.file, Required: true,
                Pickers: PickerKind.variable | PickerKind.file | PickerKind.folder | PickerKind.clear,
                Description: "文件或文件夹路径；压缩 / 解压时分别为源与 .zip，可写相对路径（按工作目录解析）"),
            new InputSpec("workdir", "工作目录", ValueKind.text, InputEditor.folder,
                Description: "相对路径的解析起点，留空 = LTools 目录"),
            new InputSpec("text", "内容", ValueKind.text, InputEditor.multiline, Required: true,
                Description: "要写入的文本"),
            new InputSpec("append", "追加", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(false)),
            new InputSpec("encoding", "编码", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("utf8"), Options: FileText.Encodings),
            new InputSpec("glob", "通配符", ValueKind.text, Default: Value.FromText("*"),
                Description: "文件名通配，多个用分号分隔（如 *.txt;*.log）；留空 / * = 全部文件",
                SpecialValues: SpecialValueList.Of(("全部文件", "", null))),
            new InputSpec("include", "包含", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("files"), Options: Includes,
                Description: "只要文件 / 只要子文件夹 / 都要"),
            new InputSpec("subfolders", "包含子文件夹", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(false),
                Description: "连子文件夹里的内容一起列（大目录会慢）"),
            new InputSpec("limit", "最多项数", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(1000),
                Description: "超出就停下并置 truncated；填 0 = 不限",
                SpecialValues: SpecialValueList.Of(("不限", "0", null))),
            new InputSpec("sort", "排序", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("name"), Options: ListSorts, Labels: ListSortLabels,
                Description: "按名称（默认，与以前一致）/ 大小 / 修改时间排"),
            new InputSpec("descending", "降序", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(false),
                Description: "关 = 升序；开 = 从大到小 / 从新到旧"),
            new InputSpec("pattern", "要找的内容", ValueKind.text, Required: true,
                Description: "字面包含，不走正则；区分大小写由「忽略大小写」决定"),
            new InputSpec("ignoreCase", "忽略大小写", ValueKind.@bool, InputEditor.boolean,
                Description: "留空或假 = 区分大小写"),
            new InputSpec("maxResults", "最多几条", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(200),
                Description: "命中条数上限；0 = 不限，超过时 truncated = true",
                SpecialValues: SpecialValueList.Of(("不限", "0", null))),
            new InputSpec("recursive", "搜子目录", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(true),
                Description: "默认真：连子目录一起搜；要只搜当前目录就给假"),
            new InputSpec("algorithm", "算法", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("sha256"), Options: Algorithms, Labels: AlgorithmLabels,
                Description: "MD5 / SHA-1 / SHA-256 / CRC32（CRC32 与 ZIP 一致）"),
            new InputSpec("kind", "选择", ValueKind.text, InputEditor.enumList,
                Required: true, Default: Value.FromText("openFile"), Options: SelectKinds),
            new InputSpec("title", "标题", ValueKind.text),
            new InputSpec("filter", "文件类型", ValueKind.text,
                Pickers: PickerKind.variable | PickerKind.fileFilter | PickerKind.clear,
                Default: Value.FromText("所有文件|*.*"),
                Description: "如 文本|*.txt|所有文件|*.*；正斜杠 / 反斜杠都行"),
            new InputSpec("initialDir", "起始位置", ValueKind.text, InputEditor.folder,
                Description: "文件夹，或完整目标文件（如 C:\\Users\\me\\Desktop\\报表.xlsx）；" +
                             "正斜杠 / 反斜杠都行。填文件时对话框会打开它所在目录并预填文件名"),
            new InputSpec("useClipboardFallback", "Ctrl+C 兜底", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(false), Advanced: true,
                Description: "给前台发一次 Ctrl+C 读剪贴板；只服务第三方文件管理器，会临时占用剪贴板"),
            new InputSpec("waitMs", "等待剪贴板毫秒", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(200), VisibleWhen: "useClipboardFallback == true", Advanced: true,
                Description: "等剪贴板出现文件的时长（50–3000）；太短会读不到大文件"),
            new InputSpec("sortBy", "排序", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("none"), Options: SelectionSorts, Labels: SelectionSortLabels,
                Description: "拿到的路径按什么排；不排序 = 保持资源管理器里的选中顺序"),
            new InputSpec("target", "目标路径", ValueKind.text, InputEditor.file,
                Pickers: PickerKind.variable | PickerKind.file | PickerKind.folder | PickerKind.clear,
                Description: "复制 / 移动 / 重命名：目标路径；压缩：输出的 .zip（留空 = 源旁边同名 .zip）；解压：目标目录（必填）"),
            new InputSpec("overwrite", "覆盖已有", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(false),
                Description: "不勾时目标已存在就失败；解压时目标目录非空也算已存在"),
        },
        Outputs = new[]
        {
            new OutputSpec("list", "列表", ValueKind.list, "files"),
            new OutputSpec("count", "数量", ValueKind.number),
            new OutputSpec("text", "文本", ValueKind.text),
            new OutputSpec("truncated", "被截断", ValueKind.@bool),
            new OutputSpec("folder", "实际目录", ValueKind.text),
            new OutputSpec("sizes", "大小列表", ValueKind.list),
            new OutputSpec("times", "修改时间列表", ValueKind.list),
            new OutputSpec("skipped", "跳过文件数", ValueKind.number),
            new OutputSpec("path", "路径", ValueKind.text, "path"),
            new OutputSpec("all", "全部打开的目录", ValueKind.list),
            new OutputSpec("found", "找到", ValueKind.@bool),
            new OutputSpec("target", "实际文件", ValueKind.text, "file"),
            new OutputSpec("ok", "成功", ValueKind.@bool),
            new OutputSpec("hash", "哈希", ValueKind.text, "hash"),
            new OutputSpec("algorithm", "算法", ValueKind.text),
            new OutputSpec("size", "字节数", ValueKind.number),
            new OutputSpec("first", "第一个", ValueKind.text),
            new OutputSpec("names", "文件名列表", ValueKind.list),
            new OutputSpec("exists", "存在", ValueKind.@bool, "pathExists"),
            new OutputSpec("isFile", "是文件", ValueKind.@bool),
            new OutputSpec("isFolder", "是目录", ValueKind.@bool),
            new OutputSpec("created", "创建时间", ValueKind.text, "createdTime"),
            new OutputSpec("modified", "修改时间", ValueKind.text, "modifiedTime"),
            new OutputSpec("accessed", "访问时间", ValueKind.text, "accessedTime"),
            new OutputSpec("readOnly", "只读", ValueKind.@bool),
            new OutputSpec("hidden", "隐藏", ValueKind.@bool),
            new OutputSpec("isSystem", "系统", ValueKind.@bool),
            new OutputSpec("fileCount", "文件数", ValueKind.number),
            new OutputSpec("totalSize", "总字节数", ValueKind.number),
            new OutputSpec("lnkTarget", "快捷方式目标", ValueKind.text),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string op = args.Text("operation").Trim().ToLowerInvariant();
        switch (op)
        {
            case "open": Open(ctx, args); break;
            case "explorershow": ExplorerShow(ctx, args); break;
            case "exploreropen": ExplorerOpen(ctx, args); break;
            case "explorerpath": ExplorerPath(ctx); break;
            case "read": Read(ctx, args); break;
            case "write": Write(ctx, args); break;
            case "list": List(ctx, args); break;
            case "search": Search(ctx, args); break;
            case "hash": Hash(ctx, args); break;
            case "select": Select(ctx, args); break;
            case "selection": Selection(ctx, args); break;
            case "info": Info(ctx, args); break;
            case "copy": FileOp(ctx, args, "copy"); break;
            case "move": FileOp(ctx, args, "move"); break;
            case "delete": FileOp(ctx, args, "delete"); break;
            case "mkdir": FileOp(ctx, args, "mkdir"); break;
            case "rename": FileOp(ctx, args, "rename"); break;
            case "zip": Zip(ctx, args, unzip: false); break;
            case "unzip": Zip(ctx, args, unzip: true); break;
            default: throw new ActionException($"未知文件操作：{op}");
        }
    }

    // ============ open / explorer ============

    private static void Open(StepContext ctx, StepArgs args)
    {
        string workdir = AppPaths.ResolveWorkdir(args.Text("workdir"));
        string raw = args.Text("path").Trim();
        if (raw.Length == 0) throw new ActionException("要打开的文件为空");

        string target = AppPaths.ResolvePath(raw, workdir, allowDirectory: false);
        var psi = new ProcessStartInfo(target) { UseShellExecute = true };
        if (Directory.Exists(workdir)) psi.WorkingDirectory = workdir;

        Process.Start(psi);
        ctx.SetOutput("target", Value.FromText(target));
    }

    private static string RequireExisting(string raw)
    {
        string path = FileText.Resolve(raw, "");
        if (!File.Exists(path) && !Directory.Exists(path))
            throw ActionErrors.NotFound($"路径不存在：{path}");
        return path;
    }

    private static void ExplorerShow(StepContext ctx, StepArgs args)
    {
        string path = RequireExisting(args.Text("path"));
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        ctx.SetOutput("path", Value.FromText(path));
        ctx.SetOutput("ok", Value.FromBool(true));
    }

    private static void ExplorerOpen(StepContext ctx, StepArgs args)
    {
        string path = RequireExisting(args.Text("path"));
        string folder = Directory.Exists(path) ? path : (Path.GetDirectoryName(path) ?? path);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
        ctx.SetOutput("path", Value.FromText(path));
        ctx.SetOutput("ok", Value.FromBool(true));
    }

    private static void ExplorerPath(StepContext ctx)
    {
        var selection = ShellBridge.Foreground();
        var all = ShellBridge.AllFolders();
        string path = selection?.Folder ?? "";
        ctx.SetOutput("path", Value.FromText(path));
        ctx.SetOutput("all", Value.FromList(all.Select(item => Value.FromText(item))));
        ctx.SetOutput("count", Value.FromNumber(all.Count));
        ctx.SetOutput("found", Value.FromBool(path.Length > 0));
    }

    // ============ read / write ============

    private static void Read(StepContext ctx, StepArgs args)
    {
        string path = FileText.Resolve(args.Text("path"), args.Text("workdir"));
        if (!File.Exists(path))
        {
            ctx.SetOutput("text", Value.FromText(""));
            ctx.SetOutput("found", Value.FromBool(false));
            return;
        }

        string text = FileText.Read(path, args.Text("encoding"));
        ctx.SetOutput("text", Value.FromText(text));
        ctx.SetOutput("found", Value.FromBool(true));
    }

    private static void Write(StepContext ctx, StepArgs args)
    {
        string path = FileText.Resolve(args.Text("path"), args.Text("workdir"));
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        FileText.Write(path, args.Text("text"), args.Text("encoding"), args.Bool("append"));
        ctx.SetOutput("path", Value.FromText(path));
        ctx.SetOutput("ok", Value.FromBool(true));
    }

    // ============ list ============

    private readonly record struct ListEntry(string Path, long Size, DateTime Modified);

    private static void List(StepContext ctx, StepArgs args)
    {
        string root = FileText.Resolve(args.Text("path"), args.Text("workdir"));
        if (!Directory.Exists(root))
            throw ActionErrors.NotFound($"目录不存在：{root}");

        string include = args.Text("include").Trim().ToLowerInvariant();
        if (Array.IndexOf(Includes, include) < 0)
            throw new ActionException($"「包含」只能是 files / folders / both（当前 {include}）");

        string sort = args.Text("sort").Trim().ToLowerInvariant();
        if (sort.Length == 0) sort = "name";
        if (Array.IndexOf(ListSorts, sort) < 0)
            throw new ActionException($"「排序」只能是 name / size / time（当前 {sort}）");
        bool descending = args.Bool("descending");

        int limit = (int)Math.Round(args.Number("limit"));
        if (limit < 0) throw new ActionException($"「最多项数」不能是负数（当前 {limit}）");

        string globsText = args.Text("glob").Trim();
        string[] globs = (globsText.Length == 0 ? "*" : globsText)
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (globs.Length == 0) globs = new[] { "*" };

        bool recursive = args.Bool("subfolders");
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = recursive,
            AttributesToSkip = 0,
            MatchCasing = MatchCasing.CaseInsensitive,
        };

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var found = new List<ListEntry>();
        bool truncated = false;

        try
        {
            foreach (string glob in globs)
            {
                foreach (string entry in Directory.EnumerateFileSystemEntries(root, glob, options))
                {
                    if (!seen.Add(entry)) continue;

                    bool isFolder;
                    try { isFolder = (File.GetAttributes(entry) & FileAttributes.Directory) != 0; }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }

                    bool keep = include switch
                    {
                        "files" => !isFolder,
                        "folders" => isFolder,
                        _ => true,
                    };
                    if (!keep) continue;

                    if (limit > 0 && found.Count >= limit)
                    {
                        truncated = true;
                        break;
                    }

                    found.Add(ReadListEntry(entry, isFolder));
                }

                if (truncated) break;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            throw new ActionException($"列目录失败：{ex.Message}", ex);
        }

        found.Sort((a, b) => CompareList(a, b, sort, descending));

        ctx.SetOutput("list", Value.FromList(found.Select(item => Value.FromText(item.Path))));
        ctx.SetOutput("count", Value.FromNumber(found.Count));
        ctx.SetOutput("text", Value.FromText(string.Join("\n", found.Select(item => item.Path))));
        ctx.SetOutput("truncated", Value.FromBool(truncated));
        ctx.SetOutput("folder", Value.FromText(root));
        ctx.SetOutput("sizes", Value.FromList(found.Select(item => Value.FromNumber(item.Size))));
        ctx.SetOutput("times", Value.FromList(found.Select(item => Value.FromText(
            item.Modified.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)))));
    }

    private static ListEntry ReadListEntry(string path, bool isFolder)
    {
        try
        {
            if (isFolder)
            {
                var folder = new DirectoryInfo(path);
                return new ListEntry(path, 0, folder.LastWriteTime);
            }

            var file = new FileInfo(path);
            return new ListEntry(path, file.Length, file.LastWriteTime);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ListEntry(path, 0, DateTime.MinValue);
        }
    }

    private static int CompareList(ListEntry a, ListEntry b, string sort, bool descending)
    {
        int primary = sort switch
        {
            "size" => a.Size.CompareTo(b.Size),
            "time" => a.Modified.CompareTo(b.Modified),
            _ => string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase),
        };

        if (primary != 0) return descending ? -primary : primary;
        return string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase);
    }

    // ============ search ============

    private const int BinaryProbeBytes = 4096;

    private static readonly Encoding StrictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    private static void Search(StepContext ctx, StepArgs args)
    {
        string root = FileText.Resolve(args.Text("path"), args.Text("workdir"));
        if (!Directory.Exists(root)) throw ActionErrors.NotFound($"目录不存在：{root}");

        string pattern = args.Text("pattern");
        if (pattern.Length == 0) throw ActionErrors.Precondition("没有给要找的内容");

        int maxResults = (int)Math.Round(args.Number("maxResults"));
        if (maxResults < 0) throw ActionErrors.Precondition($"最多几条不能是负数（当前 {maxResults}）");

        bool ignoreCase = args.Bool("ignoreCase");
        bool recursive = args.Bool("recursive");
        StringComparison comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        string globs = args.Text("glob").Trim();
        string[] patterns = (globs.Length == 0 ? "*" : globs)
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (patterns.Length == 0) patterns = new[] { "*" };

        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = recursive,
            AttributesToSkip = 0,
            MatchCasing = MatchCasing.CaseInsensitive,
        };

        var files = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (string glob in patterns)
            foreach (string file in Directory.EnumerateFiles(root, glob, options))
                if (seen.Add(file)) files.Add(file);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            throw new ActionException($"搜目录失败：{ex.Message}", ex);
        }

        files.Sort(StringComparer.OrdinalIgnoreCase);

        var hits = new List<Value>();
        int skipped = 0;
        bool truncated = false;

        foreach (string file in files)
        {
            if (ctx.Token.IsCancellationRequested)
                throw new ActionAbortedException("已停止", userCancelled: true);

            if (LooksBinary(file))
            {
                skipped++;
                continue;
            }

            try
            {
                using var reader = new StreamReader(file, StrictUtf8, detectEncodingFromByteOrderMarks: true);
                int line = 0;
                while (reader.ReadLine() is { } text)
                {
                    line++;
                    if (!text.Contains(pattern, comparison)) continue;

                    if (maxResults > 0 && hits.Count >= maxResults)
                    {
                        truncated = true;
                        break;
                    }

                    hits.Add(Value.Object(
                        ("file", Value.FromText(file)),
                        ("line", Value.FromNumber(line)),
                        ("text", Value.FromText(text))));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException)
            {
                skipped++;
            }

            if (truncated) break;
        }

        ctx.SetOutput("list", Value.FromList(hits));
        ctx.SetOutput("count", Value.FromNumber(hits.Count));
        ctx.SetOutput("truncated", Value.FromBool(truncated));
        ctx.SetOutput("skipped", Value.FromNumber(skipped));
    }

    private static bool LooksBinary(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            byte[] buffer = new byte[Math.Min(BinaryProbeBytes, (int)Math.Min(stream.Length, BinaryProbeBytes))];
            int read = 0;
            while (read < buffer.Length)
            {
                int got = stream.Read(buffer, read, buffer.Length - read);
                if (got <= 0) break;
                read += got;
            }

            for (int i = 0; i < read; i++)
                if (buffer[i] == 0) return true;

            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    // ============ hash ============

    private static void Hash(StepContext ctx, StepArgs args)
    {
        string path = FileText.Resolve(args.Text("path"), args.Text("workdir"));
        string algorithm = args.Text("algorithm").Trim().ToLowerInvariant();
        if (Array.IndexOf(Algorithms, algorithm) < 0)
            throw new ActionException($"算法只能是 md5 / sha1 / sha256 / crc32（当前 {algorithm}）");

        if (!File.Exists(path))
        {
            ctx.SetOutput("hash", Value.FromText(""));
            ctx.SetOutput("algorithm", Value.FromText(algorithm));
            ctx.SetOutput("size", Value.FromNumber(0));
            ctx.SetOutput("found", Value.FromBool(false));
            return;
        }

        long size;
        string hash;
        try
        {
            using var stream = File.OpenRead(path);
            size = stream.Length;
            hash = algorithm == "crc32" ? Crc32.Compute(stream, ctx.EnterIteration) : Hashed(stream, algorithm, ctx);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ActionException($"读不了文件（{Path.GetFileName(path)}）：{ex.Message}", ex);
        }

        ctx.SetOutput("hash", Value.FromText(hash));
        ctx.SetOutput("algorithm", Value.FromText(algorithm));
        ctx.SetOutput("size", Value.FromNumber(size));
        ctx.SetOutput("found", Value.FromBool(true));
    }

    private static string Hashed(Stream stream, string algorithm, StepContext ctx)
    {
        using IncrementalHash hasher = algorithm switch
        {
            "md5" => IncrementalHash.CreateHash(HashAlgorithmName.MD5),
            "sha1" => IncrementalHash.CreateHash(HashAlgorithmName.SHA1),
            _ => IncrementalHash.CreateHash(HashAlgorithmName.SHA256),
        };

        var buffer = new byte[64 * 1024];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            ctx.EnterIteration();
            hasher.AppendData(buffer, 0, read);
        }

        return Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
    }

    // ============ select ============

    private static void Select(StepContext ctx, StepArgs args)
    {
        string kind = args.Text("kind").Trim();
        string title = args.Text("title").Trim();
        string filter = args.Text("filter").Trim();
        string initial = args.Text("initialDir").Trim();

        UiSelectFileReply? remote = UiBridge.TrySelectFile(kind, title, filter, initial, ctx.Token);

        bool ok;
        string path;
        if (remote != null)
        {
            ok = remote.Ok;
            path = remote.Path ?? "";
        }
        else
        {
            (ok, path) = OnUiThread(() => FilePicker.TryPick(kind, title, filter, initial));
        }

        ctx.SetOutput("path", Value.FromText(path));
        ctx.SetOutput("found", Value.FromBool(ok));
    }

    private static T OnUiThread<T>(Func<T> work)
    {
        var app = Application.Current;
        if (app == null) return work();
        return app.Dispatcher.Invoke(work);
    }

    // ============ selection ============

    private static void Selection(StepContext ctx, StepArgs args)
    {
        var selection = ShellBridge.Foreground();
        var paths = selection?.Paths.ToList() ?? new List<string>();
        string folder = selection?.Folder ?? "";

        if (paths.Count == 0 && args.Bool("useClipboardFallback"))
        {
            int waitMs = (int)Math.Round(args.Number("waitMs"));
            paths = SelectionFallback.Capture(waitMs).ToList();
        }

        if (paths.Count > 0)
        {
            paths = SortSelection(paths, args.Text("sortBy").Trim().ToLowerInvariant(), args.Bool("descending"));
            if (folder.Length == 0)
                folder = Path.GetDirectoryName(paths[0]) ?? "";
        }

        PathListOutput.Write(ctx, paths);
        ctx.SetOutput("folder", Value.FromText(folder));
    }

    private static List<string> SortSelection(List<string> paths, string sort, bool descending)
    {
        IEnumerable<string> ordered = sort switch
        {
            "name" => paths.OrderBy(PathListOutput.NameOf, StringComparer.OrdinalIgnoreCase),
            "size" => paths.OrderBy(SafeSize),
            "modified" => paths.OrderBy(SafeModified),
            _ => paths,
        };

        if (descending && sort != "none") ordered = ordered.Reverse();
        return ordered.ToList();
    }

    private static long SafeSize(string path)
    {
        try { return File.Exists(path) ? new FileInfo(path).Length : 0; }
        catch { return 0; }
    }

    private static DateTime SafeModified(string path)
    {
        try
        {
            if (File.Exists(path)) return File.GetLastWriteTime(path);
            if (Directory.Exists(path)) return Directory.GetLastWriteTime(path);
        }
        catch { /* 无权限按最早处理 */ }
        return DateTime.MinValue;
    }

    // ============ info ============

    private static void Info(StepContext ctx, StepArgs args)
    {
        string raw = args.Text("path");
        if (raw.Trim().Length == 0) throw ActionErrors.Precondition("没有给路径");

        string path = FileText.Resolve(raw, args.Text("workdir"));
        bool isFile = File.Exists(path);
        bool isFolder = Directory.Exists(path);
        bool exists = isFile || isFolder;

        ctx.SetOutput("exists", Value.FromBool(exists));
        ctx.SetOutput("isFile", Value.FromBool(isFile));
        ctx.SetOutput("isFolder", Value.FromBool(isFolder));

        if (!exists)
        {
            ctx.SetOutput("size", Value.FromNumber(0));
            ctx.SetOutput("created", Value.FromText(""));
            ctx.SetOutput("modified", Value.FromText(""));
            ctx.SetOutput("accessed", Value.FromText(""));
            ctx.SetOutput("readOnly", Value.FromBool(false));
            ctx.SetOutput("hidden", Value.FromBool(false));
            ctx.SetOutput("isSystem", Value.FromBool(false));
            ctx.SetOutput("fileCount", Value.FromNumber(0));
            ctx.SetOutput("totalSize", Value.FromNumber(0));
            ctx.SetOutput("lnkTarget", Value.FromText(""));
            return;
        }

        FileAttributes attributes;
        DateTime created, modified, accessed;
        long size = 0;
        int fileCount = 0;
        long totalSize = 0;

        try
        {
            if (isFile)
            {
                var info = new FileInfo(path);
                attributes = info.Attributes;
                created = info.CreationTime;
                modified = info.LastWriteTime;
                accessed = info.LastAccessTime;
                size = info.Length;
            }
            else
            {
                var info = new DirectoryInfo(path);
                attributes = info.Attributes;
                created = info.CreationTime;
                modified = info.LastWriteTime;
                accessed = info.LastAccessTime;

                try
                {
                    foreach (var file in info.EnumerateFiles())
                    {
                        fileCount++;
                        totalSize += file.Length;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // 无权限的子目录按空处理
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw ActionErrors.Precondition($"读不到路径信息：{path}（{ex.Message}）", ex);
        }

        ctx.SetOutput("size", Value.FromNumber(size));
        ctx.SetOutput("created", Value.FromText(FormatTime(created)));
        ctx.SetOutput("modified", Value.FromText(FormatTime(modified)));
        ctx.SetOutput("accessed", Value.FromText(FormatTime(accessed)));
        ctx.SetOutput("readOnly", Value.FromBool((attributes & FileAttributes.ReadOnly) != 0));
        ctx.SetOutput("hidden", Value.FromBool((attributes & FileAttributes.Hidden) != 0));
        ctx.SetOutput("isSystem", Value.FromBool((attributes & FileAttributes.System) != 0));
        ctx.SetOutput("fileCount", Value.FromNumber(fileCount));
        ctx.SetOutput("totalSize", Value.FromNumber(totalSize));
        ctx.SetOutput("lnkTarget", Value.FromText(isFile ? LTools.Core.Apps.Shortcuts.ResolveTarget(path) : ""));
    }

    private static string FormatTime(DateTime time) =>
        time == DateTime.MinValue ? "" : time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    // ============ file operations ============

    private static void FileOp(StepContext ctx, StepArgs args, string op)
    {
        string path = FileText.Resolve(args.Text("path"), args.Text("workdir"));
        string target = args.Has("target") && args.Text("target").Trim().Length > 0
            ? FileText.Resolve(args.Text("target"), args.Text("workdir"))
            : "";
        bool overwrite = args.Bool("overwrite");
        string result = path;

        switch (op)
        {
            case "copy":
                RequireTarget(target);
                Copy(path, target, overwrite);
                result = target;
                break;

            case "move":
            case "rename":
                RequireTarget(target);
                Move(path, target, overwrite);
                result = target;
                break;

            case "delete":
                if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
                else if (File.Exists(path)) File.Delete(path);
                else throw ActionErrors.NotFound($"要删除的路径不存在：{path}");
                break;

            case "mkdir":
                Directory.CreateDirectory(path);
                break;

            default:
                throw new ActionException($"未知文件操作：{op}");
        }

        ctx.SetOutput("path", Value.FromText(result));
        ctx.SetOutput("ok", Value.FromBool(true));
    }

    private static void RequireTarget(string target)
    {
        if (target.Length == 0) throw new ActionException("这个文件操作需要「目标路径」");
    }

    private static void Copy(string source, string target, bool overwrite)
    {
        if (Directory.Exists(source))
        {
            CopyDirectory(source, target, overwrite);
            return;
        }

        if (!File.Exists(source)) throw ActionErrors.NotFound($"源文件不存在：{source}");
        EnsureParent(target);
        File.Copy(source, target, overwrite);
    }

    private static void Move(string source, string target, bool overwrite)
    {
        if (overwrite)
        {
            if (File.Exists(target)) File.Delete(target);
            if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
        }

        EnsureParent(target);
        if (Directory.Exists(source)) Directory.Move(source, target);
        else if (File.Exists(source)) File.Move(source, target, overwrite);
        else throw ActionErrors.NotFound($"源路径不存在：{source}");
    }

    private static void EnsureParent(string target)
    {
        string? parent = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
    }

    private static void CopyDirectory(string source, string target, bool overwrite)
    {
        Directory.CreateDirectory(target);
        foreach (string file in Directory.GetFiles(source))
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite);
        foreach (string dir in Directory.GetDirectories(source))
            CopyDirectory(dir, Path.Combine(target, Path.GetFileName(dir)), overwrite);
    }

    // ============ zip / unzip ============

    private static void Zip(StepContext ctx, StepArgs args, bool unzip)
    {
        string source = FileText.Resolve(args.Text("path"), "");
        string target = args.Text("target").Trim();
        bool overwrite = args.Bool("overwrite");

        if (unzip)
        {
            Unzip(ctx, source, target, overwrite);
            return;
        }

        ZipPack(ctx, source, target, overwrite);
    }

    private static void ZipPack(StepContext ctx, string source, string target, bool overwrite)
    {
        bool isDir = Directory.Exists(source);
        if (!isDir && !File.Exists(source))
            throw ActionErrors.NotFound($"源不存在：{source}");

        string zipPath = target.Length > 0
            ? FileText.Resolve(target, "")
            : Path.ChangeExtension(source.TrimEnd(Path.DirectorySeparatorChar), ".zip");

        if (File.Exists(zipPath))
        {
            if (!overwrite) throw new ActionException($"目标已存在：{zipPath}（要覆盖请勾上「覆盖」）");
            File.Delete(zipPath);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(zipPath) ?? ".");

        int count;
        if (isDir)
        {
            ZipFile.CreateFromDirectory(source, zipPath, CompressionLevel.Optimal, false);
            count = Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).Count();
        }
        else
        {
            using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create);
            archive.CreateEntryFromFile(source, Path.GetFileName(source), CompressionLevel.Optimal);
            count = 1;
        }

        ctx.SetOutput("path", Value.FromText(zipPath));
        ctx.SetOutput("count", Value.FromNumber(count));
        ctx.SetOutput("size", Value.FromNumber(new FileInfo(zipPath).Length));
    }

    private static void Unzip(StepContext ctx, string zipPath, string target, bool overwrite)
    {
        if (!File.Exists(zipPath)) throw ActionErrors.NotFound($"文件不存在：{zipPath}");
        if (target.Length == 0) throw new ActionException("解压要填目标目录");

        string dir = FileText.Resolve(target, "");
        bool nonEmpty = Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any();
        if (nonEmpty && !overwrite)
            throw new ActionException($"目标目录不为空：{dir}（要合并进去请勾上「覆盖」）");

        int count;
        using (var archive = ZipFile.OpenRead(zipPath))
        {
            count = archive.Entries.Count(e => e.Name.Length > 0);
            archive.ExtractToDirectory(dir, overwrite);
        }

        long size = 0;
        foreach (string file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            try { size += new FileInfo(file).Length; } catch { /* 单个文件取不到大小不影响结果 */ }
        }

        ctx.SetOutput("path", Value.FromText(dir));
        ctx.SetOutput("count", Value.FromNumber(count));
        ctx.SetOutput("size", Value.FromNumber(size));
    }
}
