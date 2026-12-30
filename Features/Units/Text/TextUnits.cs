using System.Text.RegularExpressions;
using LTools.Core.Actions;
using LTools.Native;

namespace LTools.Features.Units.Text;

/// <summary>读取前台应用里选中的文本（模拟一次复制，读完还原用户的剪贴板；本产品自己的窗口同样适用）。</summary>
public sealed class SelectionUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "text.selection",
        Name = "读取选中文本",
        Category = "键鼠与输入",
        Icon = "selection",
        Description = "读取前台应用里当前选中的文本；没有选中时返回空文本",
        Kind = UnitKind.pure,
        Inputs = new[]
        {
            new InputSpec("timeoutMs", "超时毫秒", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(SelectionCapture.DefaultTimeoutMs), Advanced: true,
                Description: "整段预算（注入 + 停顿 + 轮询）；夹到 0–5000 毫秒"),
        },
        Outputs = new[]
        {
            new OutputSpec("text", "文本", ValueKind.text, "selection", Description: "选中的文本；没选中时为空"),
            new OutputSpec("found", "有内容", ValueKind.@bool, Description: "是否取到选中文本"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        int timeout = (int)Math.Clamp(args.Number("timeoutMs"), 0, 5_000);
        string text = SelectionCapture.Capture(timeout).Text;
        ctx.SetOutput("text", Value.FromText(text));
        ctx.SetOutput("found", Value.FromBool(text.Length > 0));
    }
}

/// <summary>发送文本：自动（Unicode 注入）/ 键入 / 粘贴。</summary>
public sealed class SendTextUnit : IStepUnit
{
    private static readonly string[] Modes = { "auto", "type", "paste" };

    public UnitSpec Spec { get; } = new()
    {
        Key = "text.send",
        Name = "发送文本",
        Category = "键鼠与输入",
        Icon = "keyboard",
        Description = "把文本发送到当前焦点窗口；自动模式单行用注入、多行用粘贴，都不受输入法影响",
        Inputs = new[]
        {
            new InputSpec("text", "文本", ValueKind.text, InputEditor.multiline, Required: true),
            new InputSpec("mode", "方式", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("auto"), Options: Modes,
                Description: "自动：单行注入、含换行走粘贴；逐字输入：模拟真实按键（受输入法影响）；粘贴：总是走剪贴板"),
            new InputSpec("appendEnter", "末尾回车", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(false)),
            new InputSpec("focusDelayMs", "焦点延时毫秒", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(50), Advanced: true),
            new InputSpec("target", "目标窗口", ValueKind.text, InputEditor.text,
                Pickers: PickerKind.variable | PickerKind.window | PickerKind.clear,
                Description: "可选：窗口标题（包含匹配）。填了就先把它切到前台再发文本；留空 = 当前前台",
                SpecialValues: SpecialValueList.Of(("当前前台窗口", "", null))),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        // 一次「发送文本」整体占住注入闸（含剪贴板粘贴 + 等焦点），并发时不会把两段文本搅在一起。
        using var gate = LTools.Core.InputGate.Enter(LTools.Core.InputKind.Text);

        string text = args.Text("text");
        if (text.Length == 0) throw new ActionException("发送文本的内容为空");

        // 可选「目标窗口」：先切到前台再发（留空 = 当前前台）。
        RunTarget.Activate(args.Text("target"), null, "发送文本");

        int delay = (int)Math.Clamp(args.Number("focusDelayMs"), 0, 10_000);
        if (delay > 0 && !ctx.Wait(delay))
            throw new ActionAbortedException("已停止", userCancelled: true);

        string mode = args.Text("mode").Trim().ToLowerInvariant();
        TextSender.Dispatch(text, mode switch
        {
            "type" => SendTextMode.type,
            "paste" => SendTextMode.paste,
            "auto" or "" => SendTextMode.auto,
            _ => throw new ActionException($"发送方式只能是 auto / type / paste（当前 {mode}）"),
        }, "发送文本");

        if (args.Bool("appendEnter"))
            InputHelper.Tap((ushort)Win32.VkReturn);
    }
}

/// <summary>文本处理：去空白 / 大小写 / 替换 / 截取 / 拆分 / 查找 / 统计。</summary>
public sealed class ProcessTextUnit : IStepUnit
{
    private static readonly string[] Operations =
    {
        "trim", "upper", "lower", "length", "stats", "substring", "replace",
        "split", "join", "contains", "indexOf", "startsWith", "endsWith",
    };

    public UnitSpec Spec { get; } = new()
    {
        Key = "text.process",
        Name = "文本处理",
        Category = "文本与数据",
        Icon = "text",
        Description = "去空白、改大小写、替换（可忽略大小写 / 整词）、截取、拆分、拼接、查找、统计行列词",
        Kind = UnitKind.pure,
        Inputs = new[]
        {
            new InputSpec("operation", "操作", ValueKind.text, InputEditor.enumList,
                Required: true, Default: Value.FromText("trim"), Options: Operations,
                OptionParams: OptionMap.Of(
                    ("trim", ["text"]),
                    ("upper", ["text"]),
                    ("lower", ["text"]),
                    ("length", ["text"]),
                    ("stats", ["text"]),
                    ("substring", ["text", "start", "count"]),
                    ("replace", ["text", "find", "replace", "ignoreCase", "wholeWord"]),
                    ("split", ["text", "separator"]),
                    ("join", ["list", "separator", "text"]),
                    ("contains", ["text", "find"]),
                    ("indexOf", ["text", "find"]),
                    ("startsWith", ["text", "find"]),
                    ("endsWith", ["text", "find"]))),
            new InputSpec("text", "文本", ValueKind.text, InputEditor.multiline,
                Description: "要处理的文本；拼接时可留空，改用下面的列表"),
            new InputSpec("list", "列表", ValueKind.list,
                Description: "拼接时用：列表变量，或每行一项"),
            new InputSpec("find", "查找", ValueKind.text,
                Description: "查找 / 替换 / 比较时要比对的内容"),
            new InputSpec("replace", "替换为", ValueKind.text,
                Description: "替换成什么；留空 = 删掉",
                SpecialValues: SpecialValueList.Of(("删掉（替换为空）", "", null))),
            new InputSpec("ignoreCase", "忽略大小写", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(false),
                Description: "只对「替换」有效；关 = 现在的区分大小写"),
            new InputSpec("wholeWord", "整词匹配", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(false),
                Description: "只对「替换」有效；开 = 只替换前后都不是字母数字 / 汉字的完整词，关 = 现在的子串替换"),
            new InputSpec("separator", "分隔符", ValueKind.text,
                Pickers: PickerKind.variable | PickerKind.separator | PickerKind.clear,
                Default: Value.FromText(","),
                Description: "拆分 / 拼接用的分隔符；换行写 \\n、制表符写 \\t，首尾空格原样保留（例如只填一个空格）"),
            new InputSpec("start", "起始位置", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(0),
                Description: "从 0 开始数；超过文本长度会报错"),
            new InputSpec("count", "长度", ValueKind.number, InputEditor.number,
                Description: "取多少个字符；留空或 0 = 一直取到末尾",
                SpecialValues: SpecialValueList.Of(("一直取到末尾", "0", null))),
        },
        Outputs = new[]
        {
            new OutputSpec("text", "结果文本", ValueKind.text, "text",
                Description: "处理后的文本（每个操作都会写）"),
            new OutputSpec("list", "结果列表", ValueKind.list,
                Description: "split 拆出的列表，可直接给「遍历列表」；其余操作不写"),
            new OutputSpec("number", "数值", ValueKind.number,
                Description: "length / stats 的字符数、split 的项数、indexOf 的位置（-1 = 没找到）；其余操作不写"),
            new OutputSpec("lines", "行数", ValueKind.number,
                Description: "stats 的总行数（按换行切分，末尾换行不多算一行）；其余操作不写"),
            new OutputSpec("nonEmptyLines", "非空行数", ValueKind.number,
                Description: "stats 里去掉全空白行之后的行数；其余操作不写"),
            new OutputSpec("words", "词数", ValueKind.number,
                Description: "stats 里按空白切分的词数（中文整段算一个词）；其余操作不写"),
            new OutputSpec("found", "成立", ValueKind.@bool,
                Description: "contains / startsWith / endsWith / indexOf 是否命中；其余操作一律写 false"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string op = args.Text("operation").Trim().ToLowerInvariant();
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
                // 一律先去首尾空白再算：从剪贴板 / 文件读来的文本常带整段缩进和空行。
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

                // 两个开关都关 = 与以前完全一致的字面替换（Ordinal）。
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

                // 用 MatchEvaluator：替换文本按字面写入，不会被当成 $1。
                result = Regex.Replace(text, pattern, _ => replacement, options,
                    TimeSpan.FromSeconds(2));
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

            default:
                throw new ActionException($"未知文本操作：{op}");
        }

        ctx.SetOutput("text", Value.FromText(result));
        if (list != null) ctx.SetOutput("list", Value.FromList(list));
        if (number != null) ctx.SetOutput("number", Value.FromNumber(number.Value));

        // found 只对查找类操作有意义；其余操作写 false。
        // 引擎会把 out 映射到的变量清零（建议 8），这里再显式写一次，
        // 让轨迹的 Outputs 与嵌套取值也拿到确定的值。
        ctx.SetOutput("found", Value.FromBool(found ?? false));
    }
}

/// <summary>正则：提取全部命中（或某一组）；填了「替换为」就改成整段替换。</summary>
public sealed class RegexUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "text.regex",
        Name = "正则提取",
        Category = "文本与数据",
        Icon = "filter",
        Description = "找出全部命中（或其中某一组）放进列表；填了「替换为」就把命中换成那段文本（可引用 $1 分组）",
        Kind = UnitKind.pure,
        Inputs = new[]
        {
            new InputSpec("text", "文本", ValueKind.text, InputEditor.multiline, Required: true,
                Description: "要匹配的文本；可写 ${变量}"),
            new InputSpec("pattern", "正则", ValueKind.text, Required: true,
                Description: "正则表达式（.NET 写法）；写错会直接失败"),
            new InputSpec("replace", "替换为", ValueKind.text, InputEditor.multiline,
                Description: "填了 = 把全部命中换成这段文本，$1 引用第一个捕获组；留空 = 只提取",
                SpecialValues: SpecialValueList.Of(("只提取（不替换）", "", null))),
            new InputSpec("group", "分组", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(0),
                Description: "只提取时取第几个括号分组；0 = 整个匹配",
                SpecialValues: SpecialValueList.Of(("整个匹配", "0", null))),
            new InputSpec("ignoreCase", "忽略大小写", ValueKind.@bool, InputEditor.boolean),
        },
        Outputs = new[]
        {
            new OutputSpec("list", "列表", ValueKind.list, "matches",
                Description: "全部命中（取分组时是那个分组的文本），可直接给「遍历列表」"),
            new OutputSpec("count", "数量", ValueKind.number, Description: "命中个数"),
            new OutputSpec("text", "第一个", ValueKind.text, Description: "第一个命中的文本"),
            new OutputSpec("found", "找到", ValueKind.@bool, Description: "是否至少命中一次"),
            new OutputSpec("result", "替换结果", ValueKind.text, "replaced",
                Description: "整段替换后的文本；「替换为」留空（只提取）时为空"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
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
                // 只提取时要校验分组；替换时分组由 $1 自己引用，这个参数不起作用。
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
}
