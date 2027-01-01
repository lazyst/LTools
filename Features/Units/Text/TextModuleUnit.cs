using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using LTools.Core.Actions;
using LTools.Features.CapturePro;
using LTools.Features.Units.Files;

namespace LTools.Features.Units.Text;

/// <summary>
/// 文本模块（单段模块名 <c>text</c>）：文本处理、正则、拼音首字母、翻译、文本哈希与
/// Base64 / URL / HTML 编解码。
/// </summary>
public sealed class TextModuleUnit : IStepUnit, IValidatingUnit
{
    /// <summary>单次最多翻这么多字符（按 UTF-16 长度算）：超了就让人分段，不静默截断。</summary>
    internal const int MaxChars = 4000;

    private static readonly string[] ProcessOperations =
    {
        "trim", "upper", "lower", "length", "stats", "substring", "replace",
        "split", "join", "contains", "indexOf", "startsWith", "endsWith",
    };

    private static readonly string[] Algorithms = { "md5", "sha1", "sha256", "sha512" };
    private static readonly string[] Encodings = { "hex", "base64" };
    private static readonly string[] Charsets = { "utf8", "unicode", "gbk" };

    private static readonly Dictionary<string, string> AlgorithmLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["md5"] = "MD5",
        ["sha1"] = "SHA-1",
        ["sha256"] = "SHA-256",
        ["sha512"] = "SHA-512",
    };

    private static readonly Dictionary<string, string> EncodingLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["hex"] = "十六进制（小写）",
        ["base64"] = "Base64",
    };

    private static readonly string[] TargetKeys = new[] { "auto" }
        .Concat(TranslationLanguages.All.Select(language => language.Key)).ToArray();

    private static readonly Dictionary<string, string> TargetLabels = BuildTargetLabels();

    private static Dictionary<string, string> BuildTargetLabels()
    {
        var labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["auto"] = "跟随设置",
        };
        foreach (TranslationLanguage language in TranslationLanguages.All)
            labels[language.Key] = language.Label;
        return labels;
    }

    private static readonly ActionErrorKind[] PureFailures =
    {
        ActionErrorKind.unknown, ActionErrorKind.precondition,
    };

    private static readonly ActionErrorKind[] TranslateFailures =
    {
        ActionErrorKind.unknown, ActionErrorKind.precondition, ActionErrorKind.timeout,
    };

    private static string Ex(string op, params (string Key, string Json)[] args)
    {
        var sb = new StringBuilder();
        sb.Append("{\"name\":\"").Append(op)
            .Append("\",\"steps\":[{\"unit\":\"text\",\"in\":{\"operation\":\"").Append(op).Append('"');
        foreach ((string key, string json) in args)
            sb.Append(",\"").Append(key).Append("\":").Append(json);
        sb.Append("}}]}");
        return sb.ToString();
    }

    private static OperationSpec Op(string key, string label, string[] inputs, string[] outputs,
        string description, UnitKind kind = UnitKind.pure, bool probe = true,
        ActionErrorKind[]? failures = null, string[]? keywords = null, string? example = null) => new(
        key, label, inputs, outputs, kind, RequiresHuman: false,
        failures ?? PureFailures, probe, keywords ?? new[] { label }, description, example);

    public UnitSpec Spec { get; } = new()
    {
        Key = "text",
        Name = "文本",
        Category = "文本与数据",
        Icon = "text",
        Description = "文本处理 / 正则 / 拼音首字母 / 翻译 / 文本哈希 / Base64·URL·HTML 编解码",
        Kind = UnitKind.action,
        DefaultOperation = "trim",
        Operations = new[]
        {
            Op("trim", "去空白", new[] { "text" }, new[] { "text", "found" },
                "去掉文本首尾空白", example: Ex("trim", ("text", "\"  hi  \""))),
            Op("upper", "转大写", new[] { "text" }, new[] { "text", "found" },
                "把文本转成大写（不变文化）", example: Ex("upper", ("text", "\"abc\""))),
            Op("lower", "转小写", new[] { "text" }, new[] { "text", "found" },
                "把文本转成小写（不变文化）", example: Ex("lower", ("text", "\"ABC\""))),
            Op("length", "取长度", new[] { "text" }, new[] { "number", "text", "found" },
                "返回文本的字符数（UTF-16 长度）", example: Ex("length", ("text", "\"abc\""))),
            Op("stats", "统计", new[] { "text" },
                new[] { "text", "number", "lines", "nonEmptyLines", "words", "found" },
                "去首尾空白后统计字符数、行数、非空行数与词数",
                example: Ex("stats", ("text", "\"a\\nb\""))),
            Op("substring", "截取", new[] { "text", "start", "count" }, new[] { "text", "found" },
                "从 0 起按起始位置与长度截取；长度留空或 0 = 到末尾",
                example: Ex("substring", ("text", "\"abcdef\""), ("start", "1"), ("count", "3"))),
            Op("replace", "替换", new[] { "text", "find", "replace", "ignoreCase", "wholeWord" },
                new[] { "text", "found" },
                "字面替换文本；可忽略大小写或整词匹配", keywords: new[] { "替换", "replace" },
                example: Ex("replace", ("text", "\"cat\""), ("find", "\"a\""), ("replace", "\"o\""))),
            Op("split", "拆分", new[] { "text", "separator" }, new[] { "list", "number", "text", "found" },
                "按分隔符把文本拆成列表", example: Ex("split", ("text", "\"a,b\""), ("separator", "\",\""))),
            Op("join", "拼接", new[] { "list", "separator", "text" }, new[] { "text", "found" },
                "把列表（或一段文本）按分隔符拼成文本",
                example: Ex("join", ("list", "[\"a\",\"b\"]"), ("separator", "\",\""))),
            Op("contains", "包含", new[] { "text", "find" }, new[] { "text", "found" },
                "判断文本是否包含查找内容（忽略大小写）",
                example: Ex("contains", ("text", "\"hello\""), ("find", "\"ell\""))),
            Op("indexOf", "查找位置", new[] { "text", "find" }, new[] { "number", "text", "found" },
                "忽略大小写查找子串位置；没找到是 -1 且 found=false",
                example: Ex("indexOf", ("text", "\"hello\""), ("find", "\"l\""))),
            Op("startsWith", "开头是", new[] { "text", "find" }, new[] { "text", "found" },
                "判断文本是否以查找内容开头（忽略大小写）",
                example: Ex("startsWith", ("text", "\"hello\""), ("find", "\"he\""))),
            Op("endsWith", "结尾是", new[] { "text", "find" }, new[] { "text", "found" },
                "判断文本是否以查找内容结尾（忽略大小写）",
                example: Ex("endsWith", ("text", "\"hello\""), ("find", "\"lo\""))),
            Op("regex", "正则提取 / 替换", new[] { "text", "pattern", "replace", "group", "ignoreCase" },
                new[] { "list", "count", "text", "found", "result" },
                "正则提取全部命中（或某一组）；填了替换为就整段替换（$1 引用分组）",
                keywords: new[] { "正则", "regex", "提取数字" },
                example: Ex("regex", ("text", "\"a1b22\""), ("pattern", "\"\\\\d+\""), ("group", "0"))),
            Op("initials", "拼音首字母", new[] { "text" }, new[] { "initials" },
                "汉字取拼音首字母，ASCII 字母与数字原样保留，其余字符丢弃",
                keywords: new[] { "拼音首字母", "首字母", "initials" },
                example: Ex("initials", ("text", "\"计算器\""))),
            Op("translate", "翻译文本", new[] { "text", "target" }, new[] { "text" },
                "把文本译成目标语言；服务在设置 → 连接 → 翻译配置里配，多行按行对齐",
                UnitKind.action, probe: false, failures: TranslateFailures,
                keywords: new[] { "翻译", "translate", "译成英文" },
                example: Ex("translate", ("text", "\"hello\""))),
            Op("hash", "文本哈希", new[] { "text", "algorithm", "hmacKey", "encoding" },
                new[] { "hash", "text", "algorithm" },
                "算文本的 MD5 / SHA-1 / SHA-256 / SHA-512；填 HMAC 密钥即算 HMAC",
                keywords: new[] { "文本哈希", "摘要", "hmac" },
                example: Ex("hash", ("text", "\"abc\""), ("algorithm", "\"sha256\""))),
            Op("base64", "Base64 编码", new[] { "text", "file", "charset" }, new[] { "text", "size" },
                "把文本（或填了 file 时的整个文件字节）编成 Base64",
                keywords: new[] { "base64", "编码" },
                example: Ex("base64", ("text", "\"abc\""))),
            Op("unbase64", "Base64 解码", new[] { "text", "file", "charset" }, new[] { "text", "file", "size" },
                "解码 Base64 文本；填了 file 时把字节写到该文件",
                probe: false, keywords: new[] { "base64", "解码" },
                example: Ex("unbase64", ("text", "\"YWJj\""))),
            Op("url", "URL 编码", new[] { "text" }, new[] { "text", "size" },
                "把文本做 URL 转义", keywords: new[] { "url", "编码" },
                example: Ex("url", ("text", "\"a b\""))),
            Op("unurl", "URL 解码", new[] { "text" }, new[] { "text", "size" },
                "把 URL 转义文本还原", keywords: new[] { "url", "解码" },
                example: Ex("unurl", ("text", "\"a%20b\""))),
            Op("html", "HTML 转义", new[] { "text" }, new[] { "text", "size" },
                "把文本里的 HTML 特殊字符转义", keywords: new[] { "html", "转义" },
                example: Ex("html", ("text", "\"<b>\""))),
            Op("unhtml", "HTML 反转义", new[] { "text" }, new[] { "text", "size" },
                "把 HTML 实体还原成文本", keywords: new[] { "html", "反转义" },
                example: Ex("unhtml", ("text", "\"&lt;b&gt;\""))),
        },
        Inputs = new[]
        {
            new InputSpec("text", "文本", ValueKind.text, InputEditor.multiline,
                Description: "要处理的文本；可写 ${变量}"),
            new InputSpec("list", "列表", ValueKind.list,
                Description: "拼接时用：列表变量，或每行一项"),
            new InputSpec("find", "查找", ValueKind.text,
                Description: "查找 / 替换 / 比较时要比对的内容"),
            new InputSpec("replace", "替换为", ValueKind.text,
                Description: "替换成什么；留空 = 删掉",
                SpecialValues: SpecialValueList.Of(("删掉（替换为空）", "", null))),
            new InputSpec("ignoreCase", "忽略大小写", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(false),
                Description: "替换 / 正则的有效开关"),
            new InputSpec("wholeWord", "整词匹配", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(false),
                Description: "只对「替换」有效；开 = 只替换前后都不是字母数字 / 汉字的完整词"),
            new InputSpec("separator", "分隔符", ValueKind.text,
                Pickers: PickerKind.variable | PickerKind.separator | PickerKind.clear,
                Default: Value.FromText(","),
                Description: "拆分 / 拼接用的分隔符；换行写 \\n、制表符写 \\t，首尾空格原样保留"),
            new InputSpec("start", "起始位置", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(0),
                Description: "从 0 开始数；超过文本长度会报错"),
            new InputSpec("count", "长度", ValueKind.number, InputEditor.number,
                Description: "取多少个字符；留空或 0 = 一直取到末尾",
                SpecialValues: SpecialValueList.Of(("一直取到末尾", "0", null))),
            new InputSpec("pattern", "正则", ValueKind.text, Required: true,
                Description: "正则表达式（.NET 写法）；写错会直接失败"),
            new InputSpec("group", "分组", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(0),
                Description: "只提取时取第几个括号分组；0 = 整个匹配",
                SpecialValues: SpecialValueList.Of(("整个匹配", "0", null))),
            new InputSpec("target", "目标语言", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("auto"), Options: TargetKeys, Labels: TargetLabels,
                Advanced: true,
                Description: "「跟随设置」= 用设置里的目标语言；选一门语言只影响这一步"),
            new InputSpec("algorithm", "算法", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("sha256"), Options: Algorithms, Labels: AlgorithmLabels,
                Description: "MD5 / SHA-1 / SHA-256 / SHA-512"),
            new InputSpec("hmacKey", "HMAC 密钥", ValueKind.text,
                Description: "留空 = 纯摘要；填了就用这个密钥算 HMAC",
                SpecialValues: SpecialValueList.Of(("纯摘要（不算 HMAC）", "", null))),
            new InputSpec("encoding", "输出格式", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("hex"), Options: Encodings, Labels: EncodingLabels,
                Description: "十六进制（小写）或 Base64"),
            new InputSpec("file", "文件", ValueKind.text, InputEditor.file,
                Description: "编码：读这个文件的字节；解码：把还原出的字节写到这个文件。留空 = 只处理上面的文本",
                SpecialValues: SpecialValueList.Of(("只处理上面的文本", "", null))),
            new InputSpec("charset", "字符集", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("utf8"), Options: Charsets,
                Description: "文本 ↔ 字节按哪个字符集换算；处理文件字节时无关"),
        },
        Outputs = new[]
        {
            new OutputSpec("text", "结果文本", ValueKind.text, "text",
                Description: "处理后的文本（每个操作都会写）"),
            new OutputSpec("list", "结果列表", ValueKind.list,
                Description: "split 拆出的列表或 regex 的全部命中"),
            new OutputSpec("number", "数值", ValueKind.number,
                Description: "length / stats 的字符数、split 的项数、indexOf 的位置（-1 = 没找到）"),
            new OutputSpec("lines", "行数", ValueKind.number, Description: "stats 的总行数"),
            new OutputSpec("nonEmptyLines", "非空行数", ValueKind.number, Description: "stats 的非空行数"),
            new OutputSpec("words", "词数", ValueKind.number, Description: "stats 按空白切分的词数"),
            new OutputSpec("found", "成立", ValueKind.@bool,
                Description: "contains / startsWith / endsWith / indexOf 是否命中；其余操作一律写 false"),
            new OutputSpec("count", "命中数量", ValueKind.number, Description: "regex 命中个数"),
            new OutputSpec("result", "替换结果", ValueKind.text, "replaced",
                Description: "regex 整段替换后的文本；只提取时为空"),
            new OutputSpec("initials", "首字母", ValueKind.text, "initials",
                Description: "拼音首字母串"),
            new OutputSpec("hash", "摘要", ValueKind.text, "hash", Description: "摘要文本"),
            new OutputSpec("algorithm", "算法", ValueKind.text, Description: "实际使用的哈希算法"),
            new OutputSpec("file", "写出的文件", ValueKind.text,
                Description: "Base64 解码并写入文件时的路径；没写文件为空"),
            new OutputSpec("size", "字节数", ValueKind.number,
                Description: "参与编码 / 解码的字节数"),
        },
    };

    private static readonly HashSet<string> TextRequired = new(StringComparer.OrdinalIgnoreCase)
    {
        "regex", "initials", "translate", "hash",
    };

    void IValidatingUnit.ValidateStep(StepValidationContext ctx)
    {
        string? literal = ProgramWalker.LiteralText(ctx.Step, "operation");
        if (literal == null) return;
        string op = (literal.Length == 0 ? ctx.Spec.DefaultOperation ?? "" : literal).Trim();
        if (!TextRequired.Contains(op)) return;
        if (!ctx.Step.In.TryGetValue("text", out StepArg? arg))
            ctx.Error("text", "缺少必填参数「文本」");
        else if (arg.IsEmpty)
            ctx.Error("text", "必填参数「文本」还是空的");
    }

    public void Execute(StepContext ctx, StepArgs args)
    {
        string op = args.Text("operation").Trim().ToLowerInvariant();
        switch (op)
        {
            case "trim":
            case "upper":
            case "lower":
            case "length":
            case "stats":
            case "substring":
            case "replace":
            case "split":
            case "join":
            case "contains":
            case "indexof":
            case "startswith":
            case "endswith":
                ExecuteProcess(ctx, args, op);
                break;
            case "regex": ExecuteRegex(ctx, args); break;
            case "initials": ctx.SetOutput("initials", Value.FromText(ToInitials(args.Text("text")))); break;
            case "translate": ExecuteTranslate(ctx, args); break;
            case "hash": ExecuteHash(ctx, args); break;
            case "base64":
            case "unbase64":
            case "url":
            case "unurl":
            case "html":
            case "unhtml":
                ExecuteEncode(ctx, args, op);
                break;
            default:
                throw new ActionException($"未知文本操作：{op}");
        }
    }

    // ============ process ============

    private static void ExecuteProcess(StepContext ctx, StepArgs args, string op)
    {
        string text = args.Text("text");
        string find = args.Text("find");
        string separator = TextEscapes.Unescape(args.Text("separator"));

        string result = text;
        IReadOnlyList<Value>? list = null;
        double? number = null;
        bool? found = null;

        switch (op)
        {
            case "trim":
                result = text.Trim();
                break;
            case "upper":
                result = text.ToUpperInvariant();
                break;
            case "lower":
                result = text.ToLowerInvariant();
                break;
            case "length":
                number = text.Length;
                result = text.Length.ToString();
                break;
            case "stats":
            {
                string body = text.Trim();
                int rows = 0;
                int filled = 0;
                int words = 0;
                if (body.Length > 0)
                {
                    string[] lines = body.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
                    rows = lines.Length;
                    filled = lines.Count(line => line.Trim().Length > 0);
                    words = lines.Sum(line =>
                        line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length);
                }

                result = body;
                number = body.Length;
                ctx.SetOutput("lines", Value.FromNumber(rows));
                ctx.SetOutput("nonEmptyLines", Value.FromNumber(filled));
                ctx.SetOutput("words", Value.FromNumber(words));
                break;
            }
            case "substring":
            {
                int start = (int)Math.Round(args.Number("start"));
                if (start < 0 || start > text.Length)
                    throw new ActionException($"截取起始位置越界：{start}（文本共 {text.Length} 字符）");

                double rawCount = args.Has("count") ? args.Number("count") : 0;
                int length = rawCount > 0 ? (int)Math.Round(rawCount) : text.Length - start;
                if (start + length > text.Length) length = text.Length - start;
                result = text.Substring(start, length);
                break;
            }
            case "replace":
            {
                string replacement = args.Text("replace");
                bool ignoreCase = args.Bool("ignoreCase");
                bool wholeWord = args.Bool("wholeWord");
                if (!ignoreCase && !wholeWord)
                {
                    result = text.Replace(find, replacement, StringComparison.Ordinal);
                    break;
                }

                if (find.Length == 0) throw new ActionException("「替换」的查找内容不能为空");
                string pattern = Regex.Escape(find);
                if (wholeWord) pattern = $@"(?<!\w){pattern}(?!\w)";
                var options = RegexOptions.CultureInvariant;
                if (ignoreCase) options |= RegexOptions.IgnoreCase;
                result = Regex.Replace(text, pattern, _ => replacement, options, TimeSpan.FromSeconds(2));
                break;
            }
            case "split":
                if (separator.Length == 0) separator = ",";
                list = text.Split(separator, StringSplitOptions.None)
                    .Select(part => Value.FromText(part)).ToList();
                number = list.Count;
                break;
            case "join":
            {
                var items = args.Has("list") ? args.List("list") : text.Length == 0
                    ? Array.Empty<Value>()
                    : new[] { Value.FromText(text) };
                result = string.Join(separator, items.Select(v => v.AsText()));
                break;
            }
            case "contains":
                found = text.Contains(find, StringComparison.OrdinalIgnoreCase);
                result = found.Value ? "true" : "false";
                break;
            case "indexof":
                number = text.IndexOf(find, StringComparison.OrdinalIgnoreCase);
                found = number.Value >= 0;
                result = number.Value.ToString("0");
                break;
            case "startswith":
                found = text.StartsWith(find, StringComparison.OrdinalIgnoreCase);
                result = found.Value ? "true" : "false";
                break;
            case "endswith":
                found = text.EndsWith(find, StringComparison.OrdinalIgnoreCase);
                result = found.Value ? "true" : "false";
                break;
        }

        ctx.SetOutput("text", Value.FromText(result));
        if (list != null) ctx.SetOutput("list", Value.FromList(list));
        if (number != null) ctx.SetOutput("number", Value.FromNumber(number.Value));
        ctx.SetOutput("found", Value.FromBool(found ?? false));
    }

    // ============ regex ============

    private static void ExecuteRegex(StepContext ctx, StepArgs args)
    {
        string text = args.Text("text");
        string pattern = args.Text("pattern");
        if (pattern.Length == 0) throw new ActionException("正则为空");

        string replacement = args.Text("replace");
        bool replacing = replacement.Length > 0;
        int group = (int)Math.Round(args.Number("group"));
        if (group < 0) throw new ActionException($"分组不能是负数（当前 {group}）");

        var options = RegexOptions.CultureInvariant;
        if (args.Bool("ignoreCase")) options |= RegexOptions.IgnoreCase;

        var matches = new List<Value>();
        string replaced = "";
        try
        {
            var regex = new Regex(pattern, options, TimeSpan.FromSeconds(2));
            int picked = replacing ? 0 : group;
            foreach (Match match in regex.Matches(text))
            {
                if (!replacing && group >= match.Groups.Count)
                    throw new ActionException(
                        $"正则只有 {match.Groups.Count - 1} 个分组（当前要第 {group} 组）");
                matches.Add(Value.FromText(match.Groups[picked].Value));
            }

            if (replacing)
            {
                try { replaced = regex.Replace(text, replacement); }
                catch (ArgumentException ex)
                {
                    throw new ActionException($"「替换为」里的分组引用不对：{ex.Message}", ex);
                }
            }
        }
        catch (RegexMatchTimeoutException ex)
        {
            throw new ActionException("正则匹配超过 2 秒仍未结束，检查是否写成了灾难性回溯", ex);
        }
        catch (ArgumentException ex)
        {
            throw new ActionException($"正则写法不对：{ex.Message}", ex);
        }

        ctx.SetOutput("list", Value.FromList(matches));
        ctx.SetOutput("count", Value.FromNumber(matches.Count));
        ctx.SetOutput("text", Value.FromText(matches.Count > 0 ? matches[0].AsText() : ""));
        ctx.SetOutput("found", Value.FromBool(matches.Count > 0));
        ctx.SetOutput("result", Value.FromText(replaced));
    }

    // ============ initials ============

    internal static string ToInitials(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (c is >= '\u4E00' and <= '\u9FFF')
            {
                char initial = LTools.Core.Apps.AppInitials.Initial(c);
                if (initial != '?') sb.Append(initial);
                continue;
            }
            if (c <= '\u007F' && char.IsLetterOrDigit(c)) sb.Append(c);
        }
        return sb.ToString();
    }

    // ============ translate ============

    private static void ExecuteTranslate(StepContext ctx, StepArgs args)
    {
        string text = args.Text("text");
        if (text.Trim().Length == 0) throw ActionErrors.Precondition("没有要翻译的内容");
        if (text.Length > MaxChars)
            throw ActionErrors.Precondition(
                $"文本有 {text.Length} 字，超过单次上限 {MaxChars} 字；请分段翻译");

        TranslationConfig config = TranslationStore.Config;
        if (!config.IsReady)
            throw ActionErrors.Precondition(
                "还没配置翻译服务：在设置 → 连接 → 翻译配置里填端点与模型，或切换到「微软翻译（免费）」");

        string target = args.Text("target").Trim();
        if (target.Length > 0 && !target.Equals("auto", StringComparison.OrdinalIgnoreCase))
            config = config with { Target = TranslationLanguages.Normalize(target) };

        IReadOnlyList<string> lines = SplitLines(text);
        TranslationResult result = TranslationClient
            .TranslateAsync(config, lines, TranslationLanguages.Detect(text), ctx.Token)
            .GetAwaiter().GetResult();

        switch (result.Failure)
        {
            case TranslationFailure.cancelled:
                throw new ActionAbortedException("已停止", userCancelled: true);
            case TranslationFailure.timeout:
                throw ActionErrors.Timeout(result.Error);
            case TranslationFailure.precondition:
                throw ActionErrors.Precondition(result.Error);
            case TranslationFailure.none:
                break;
            default:
                throw new ActionException(result.Error);
        }

        if (!result.Ok) throw new ActionException(result.Error);
        ctx.SetOutput("text", Value.FromText(string.Join("\n", result.Lines)));
    }

    internal static IReadOnlyList<string> SplitLines(string text) =>
        text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

    // ============ hash ============

    private static void ExecuteHash(StepContext ctx, StepArgs args)
    {
        string algorithm = args.Text("algorithm").Trim().ToLowerInvariant();
        string encoding = args.Text("encoding").Trim().ToLowerInvariant();
        string hash = ComputeHash(args.Text("text"), algorithm, args.Text("hmacKey"), encoding);

        ctx.SetOutput("hash", Value.FromText(hash));
        ctx.SetOutput("text", Value.FromText(hash));
        ctx.SetOutput("algorithm", Value.FromText(algorithm));
    }

    internal static string ComputeHash(string text, string algorithm, string hmacKey, string encoding)
    {
        if (Array.IndexOf(Algorithms, algorithm) < 0)
            throw ActionErrors.Precondition(
                $"哈希算法只能是 md5 / sha1 / sha256 / sha512（当前 {algorithm}）");
        if (Array.IndexOf(Encodings, encoding) < 0)
            throw ActionErrors.Precondition($"输出格式只能是 hex / base64（当前 {encoding}）");

        byte[] data = Encoding.UTF8.GetBytes(text ?? "");
        byte[] digest;
        if (!string.IsNullOrEmpty(hmacKey))
        {
            byte[] key = Encoding.UTF8.GetBytes(hmacKey);
            using HMAC hmac = algorithm switch
            {
                "md5" => new HMACMD5(key),
                "sha1" => new HMACSHA1(key),
                "sha512" => new HMACSHA512(key),
                _ => new HMACSHA256(key),
            };
            digest = hmac.ComputeHash(data);
        }
        else
        {
            using HashAlgorithm hasher = algorithm switch
            {
                "md5" => MD5.Create(),
                "sha1" => SHA1.Create(),
                "sha512" => SHA512.Create(),
                _ => SHA256.Create(),
            };
            digest = hasher.ComputeHash(data);
        }

        return encoding == "base64"
            ? Convert.ToBase64String(digest)
            : Convert.ToHexString(digest).ToLowerInvariant();
    }

    // ============ encode ============

    private static void ExecuteEncode(StepContext ctx, StepArgs args, string op)
    {
        string text = args.Text("text");
        string file = args.Text("file").Trim();
        Encoding encoding = FileText.GetEncoding(args.Text("charset"));

        switch (op)
        {
            case "base64":
            {
                byte[] bytes = file.Length > 0
                    ? File.ReadAllBytes(FileText.Resolve(file, ""))
                    : encoding.GetBytes(text);
                ctx.SetOutput("text", Value.FromText(Convert.ToBase64String(bytes)));
                ctx.SetOutput("size", Value.FromNumber(bytes.Length));
                break;
            }
            case "unbase64":
            {
                byte[] bytes = DecodeBase64(text);
                ctx.SetOutput("size", Value.FromNumber(bytes.Length));
                if (file.Length > 0)
                {
                    string path = FileText.Resolve(file, "");
                    Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
                    File.WriteAllBytes(path, bytes);
                    ctx.SetOutput("text", Value.FromText(""));
                    ctx.SetOutput("file", Value.FromText(path));
                }
                else
                {
                    ctx.SetOutput("text", Value.FromText(encoding.GetString(bytes)));
                }
                break;
            }
            case "url":
                ctx.SetOutput("text", Value.FromText(Uri.EscapeDataString(text)));
                ctx.SetOutput("size", Value.FromNumber(encoding.GetByteCount(text)));
                break;
            case "unurl":
                ctx.SetOutput("text", Value.FromText(Uri.UnescapeDataString(text)));
                ctx.SetOutput("size", Value.FromNumber(encoding.GetByteCount(text)));
                break;
            case "html":
                ctx.SetOutput("text", Value.FromText(WebUtility.HtmlEncode(text)));
                ctx.SetOutput("size", Value.FromNumber(encoding.GetByteCount(text)));
                break;
            case "unhtml":
                ctx.SetOutput("text", Value.FromText(WebUtility.HtmlDecode(text)));
                ctx.SetOutput("size", Value.FromNumber(encoding.GetByteCount(text)));
                break;
        }
    }

    private static byte[] DecodeBase64(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (char.IsWhiteSpace(c)) continue;
            sb.Append(c switch { '-' => '+', '_' => '/', _ => c });
        }

        string clean = sb.ToString().TrimEnd('=');
        if (clean.Length == 0) throw new ActionException("Base64 文本为空");

        int remainder = clean.Length % 4;
        if (remainder == 1) throw new ActionException("不是合法的 Base64：长度不对");
        if (remainder > 0) clean += new string('=', 4 - remainder);

        try
        {
            return Convert.FromBase64String(clean);
        }
        catch (FormatException)
        {
            throw new ActionException("不是合法的 Base64 文本");
        }
    }
}
