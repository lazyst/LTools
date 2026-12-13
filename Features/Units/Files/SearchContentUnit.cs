using System.Text;
using LTools.Core.Actions;

namespace LTools.Features.Units.Files;

/// <summary>按内容搜索文本文件：字面包含，不做正则。</summary>
/// <remarks>
/// <para>
/// 只认字面包含（要正则用 <c>text.regex</c>）。文本按 UTF-8 读；前 4096 字节里出现 NUL 的文件
/// 按二进制跳过。二进制与读不了（含不是合法 UTF-8）的文件都计入 <c>skipped</c>，不中断搜索。
/// </para>
/// <para>
/// 命中按文件路径（不区分大小写）与行号升序给出；<c>maxResults = 0</c> 表示不限，触顶时
/// <c>truncated = true</c>。目录不存在按 <c>notFound</c> 失败；搜不到内容不是失败，给空列表。
/// </para>
/// </remarks>
public sealed class SearchContentUnit : IStepUnit
{
    /// <summary>判断二进制时看文件开头多少字节。</summary>
    private const int BinaryProbeBytes = 4096;

    private static readonly Encoding StrictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    public UnitSpec Spec { get; } = new()
    {
        Key = "file.search",
        Name = "按内容搜文件",
        Category = "文件",
        Icon = "search",
        Description = "在目录的文本文件里按字面内容搜索，返回文件 / 行号 / 该行内容；二进制与读不了的文件跳过",
        Kind = UnitKind.pure,
        Inputs = new[]
        {
            new InputSpec("path", "目录", ValueKind.text, InputEditor.folder, Required: true,
                Description: "从哪个目录开始搜；相对路径按「工作目录」解析"),
            new InputSpec("pattern", "要找的内容", ValueKind.text, Required: true,
                Description: "字面包含，不走正则；区分大小写由「忽略大小写」决定"),
            new InputSpec("glob", "文件名通配", ValueKind.text,
                Description: "只看这些文件，如 *.cs，多个用分号分隔；留空 = 全部文件"),
            new InputSpec("ignoreCase", "忽略大小写", ValueKind.@bool, InputEditor.boolean,
                Description: "留空或假 = 区分大小写"),
            new InputSpec("maxResults", "最多几条", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(200),
                Description: "命中条数上限；0 = 不限，超过时 truncated = true",
                SpecialValues: SpecialValueList.Of(("不限", "0", null))),
            new InputSpec("recursive", "搜子目录", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(true),
                Description: "默认真：连子目录一起搜；要只搜当前目录就给假"),
            new InputSpec("workdir", "工作目录", ValueKind.text, InputEditor.folder,
                Description: "相对路径的基准目录；绝对路径不受影响"),
        },
        Outputs = new[]
        {
            new OutputSpec("list", "命中列表", ValueKind.list, "matches",
                Description: "每项含 file（完整路径）/ line（行号，从 1 起）/ text（该行内容）"),
            new OutputSpec("count", "命中条数", ValueKind.number, "matchCount",
                Description: "实际返回的命中条数；搜不到是 0，不是失败"),
            new OutputSpec("truncated", "截断了", ValueKind.@bool, "truncated",
                Description: "还有命中但被 maxResults 截断；不是失败"),
            new OutputSpec("skipped", "跳过文件数", ValueKind.number, "skipped",
                Description: "按二进制或读不了跳过的文件数（含非法 UTF-8）"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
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

    /// <summary>前 <see cref="BinaryProbeBytes"/> 字节里有 NUL 就当二进制；读不了也按跳过处理。</summary>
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
}
