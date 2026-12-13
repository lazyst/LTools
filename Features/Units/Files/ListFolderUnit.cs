using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Windows;
using LTools.Core;
using LTools.Core.Actions;
using Microsoft.Win32;

namespace LTools.Features.Units.Files;

/// <summary>列出文件夹内容——「从磁盘造出一个列表」的唯一入口。</summary>
public sealed class ListFolderUnit : IStepUnit
{
    private static readonly string[] Includes = { "files", "folders", "both" };
    private static readonly string[] Sorts = { "name", "size", "time" };

    private static readonly Dictionary<string, string> SortLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["name"] = "按名称",
        ["size"] = "按大小",
        ["time"] = "按修改时间",
    };

    public UnitSpec Spec { get; } = new()
    {
        Key = "file.list",
        Name = "列出文件夹",
        Category = "文件",
        Icon = "folder",
        Description = "按通配符列出目录里的文件 / 子文件夹（可递归），带大小与修改时间，可按名称 / 大小 / 时间排序",
        Kind = UnitKind.pure,
        Inputs = new[]
        {
            new InputSpec("path", "目录", ValueKind.text, InputEditor.folder, Required: true,
                Description: "要列出的文件夹；可写 ${变量}"),
            new InputSpec("pattern", "通配符", ValueKind.text, Default: Value.FromText("*"),
                Description: "多个用分号分隔，例如 *.txt;*.log；留空 = 全部",
                SpecialValues: SpecialValueList.Of(("全部文件", "", null))),
            new InputSpec("include", "包含", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("files"), Options: Includes,
                Description: "只要文件 / 只要子文件夹 / 都要"),
            new InputSpec("recursive", "包含子文件夹", ValueKind.@bool, InputEditor.boolean,
                Description: "连子文件夹里的内容一起列（大目录会慢）"),
            new InputSpec("limit", "最多项数", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(1000),
                Description: "超出就停下并置 truncated；填 0 = 不限",
                SpecialValues: SpecialValueList.Of(("不限", "0", null))),
            new InputSpec("workdir", "工作目录", ValueKind.text, InputEditor.folder,
                Description: "「目录」填相对路径时的基准目录"),
            new InputSpec("sort", "排序", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("name"), Options: Sorts, Labels: SortLabels,
                Description: "按名称（默认，与以前一致）/ 大小 / 修改时间排"),
            new InputSpec("descending", "降序", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(false),
                Description: "关 = 升序（现在的行为）；开 = 从大到小 / 从新到旧"),
        },
        Outputs = new[]
        {
            new OutputSpec("list", "列表", ValueKind.list, "files",
                Description: "匹配到的完整路径，直接给「遍历列表」用"),
            new OutputSpec("count", "数量", ValueKind.number, Description: "实际取到的项数"),
            new OutputSpec("text", "文本", ValueKind.text, Description: "每行一个路径，方便拼进文本 / 命令"),
            new OutputSpec("truncated", "被截断", ValueKind.@bool,
                Description: "超出「最多项数」而没有全部返回时为真"),
            new OutputSpec("folder", "实际目录", ValueKind.text, Description: "解析后的目录绝对路径"),
            new OutputSpec("sizes", "大小列表", ValueKind.list,
                Description: "与「列表」同序的字节数；文件夹记 0"),
            new OutputSpec("times", "修改时间列表", ValueKind.list,
                Description: "与「列表」同序的修改时间（yyyy-MM-dd HH:mm:ss）"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string root = FileText.Resolve(args.Text("path"), args.Text("workdir"));
        if (!Directory.Exists(root))
            throw ActionErrors.NotFound($"目录不存在：{root}");

        string include = args.Text("include").Trim().ToLowerInvariant();
        if (Array.IndexOf(Includes, include) < 0)
            throw new ActionException($"「包含」只能是 files / folders / both（当前 {include}）");

        string sort = args.Text("sort").Trim().ToLowerInvariant();
        if (sort.Length == 0) sort = "name";
        if (Array.IndexOf(Sorts, sort) < 0)
            throw new ActionException($"「排序」只能是 name / size / time（当前 {sort}）");
        bool descending = args.Bool("descending");

        int limit = (int)Math.Round(args.Number("limit"));
        if (limit < 0) throw new ActionException($"「最多项数」不能是负数（当前 {limit}）");

        string patterns = args.Text("pattern").Trim();
        string[] globs = (patterns.Length == 0 ? "*" : patterns)
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (globs.Length == 0) globs = new[] { "*" };

        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = args.Bool("recursive"),
            AttributesToSkip = 0,
            MatchCasing = MatchCasing.CaseInsensitive,
        };

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var found = new List<Entry>();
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

                    found.Add(Read(entry, isFolder));
                }

                if (truncated) break;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            throw new ActionException($"列目录失败：{ex.Message}", ex);
        }

        found.Sort((a, b) => Compare(a, b, sort, descending));

        ctx.SetOutput("list", Value.FromList(found.Select(item => Value.FromText(item.Path))));
        ctx.SetOutput("count", Value.FromNumber(found.Count));
        ctx.SetOutput("text", Value.FromText(string.Join("\n", found.Select(item => item.Path))));
        ctx.SetOutput("truncated", Value.FromBool(truncated));
        ctx.SetOutput("folder", Value.FromText(root));
        ctx.SetOutput("sizes", Value.FromList(found.Select(item => Value.FromNumber(item.Size))));
        ctx.SetOutput("times", Value.FromList(found.Select(item => Value.FromText(
            item.Modified.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)))));
    }

    /// <summary>一项的路径 / 字节数 / 修改时间；文件夹的大小记 0（不递归求和）。</summary>
    private readonly record struct Entry(string Path, long Size, DateTime Modified);

    private static Entry Read(string path, bool isFolder)
    {
        try
        {
            if (isFolder)
            {
                var folder = new DirectoryInfo(path);
                return new Entry(path, 0, folder.LastWriteTime);
            }

            var file = new FileInfo(path);
            return new Entry(path, file.Length, file.LastWriteTime);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 权限 / 文件在列举与读取之间消失：仍留在列表里，大小与时间记 0。
            return new Entry(path, 0, DateTime.MinValue);
        }
    }

    /// <summary>主键排序；主键相同按名称升序，保证结果稳定。</summary>
    private static int Compare(Entry a, Entry b, string sort, bool descending)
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
}

/// <summary>文件文本读写的编码选择与路径解析。</summary>
