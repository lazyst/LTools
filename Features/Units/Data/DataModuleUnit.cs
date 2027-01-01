using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using LTools.Core.Actions;

namespace LTools.Features.Units.Data;

/// <summary>
/// 数据模块（单段模块名 <c>data</c>）：计算、数字换算、随机、时间、颜色、JSON、
/// 对象构造与列表操作。全部操作都是纯计算，可内联取值与只读 probe。
/// </summary>
public sealed class DataModuleUnit : IStepUnit, IValidatingUnit
{
    private static readonly string[] Bases = { "2", "8", "10", "16" };
    private static readonly string[] Roundings = { "round45", "banker", "truncate" };
    private static readonly string[] Charsets = { "alnum", "letters", "digits", "hex", "lower", "upper" };
    private static readonly string[] TimeOperations = { "now", "parse", "diff" };
    private const string DefaultTimeFormat = "yyyy-MM-dd HH:mm:ss";

    private static readonly Dictionary<string, string> BaseLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["2"] = "二进制", ["8"] = "八进制", ["10"] = "十进制", ["16"] = "十六进制",
    };

    private static readonly Dictionary<string, string> RoundingLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["round45"] = "四舍五入（0.5 进位）",
        ["banker"] = "银行家舍入（0.5 取偶）",
        ["truncate"] = "直接截断",
    };

    private static readonly Dictionary<string, string> CharsetLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["alnum"] = "字母 + 数字",
        ["letters"] = "只字母",
        ["digits"] = "只数字",
        ["hex"] = "十六进制（0-9a-f）",
        ["lower"] = "小写字母",
        ["upper"] = "大写字母",
    };

    private static readonly ActionErrorKind[] PureFailures =
    {
        ActionErrorKind.unknown, ActionErrorKind.precondition,
    };

    private static string Ex(string op, params (string Key, string Json)[] args)
    {
        var sb = new StringBuilder();
        sb.Append("{\"name\":\"").Append(op)
            .Append("\",\"steps\":[{\"unit\":\"data\",\"in\":{\"operation\":\"").Append(op).Append('"');
        foreach ((string key, string json) in args)
            sb.Append(",\"").Append(key).Append("\":").Append(json);
        sb.Append("}}]}");
        return sb.ToString();
    }

    private static OperationSpec Op(string key, string label, string[] inputs, string[] outputs,
        string description, string? example = null, string[]? keywords = null) => new(
        key, label, inputs, outputs, UnitKind.pure, RequiresHuman: false, PureFailures,
        Probeable: true, keywords ?? new[] { label }, description, example);

    private static readonly string[] CalcOutputs = { "number", "text" };
    private static readonly string[] NumberOutputs = { "number", "text", "hex", "binary" };
    private static readonly string[] RandomOutputs = { "text", "number" };
    private static readonly string[] TimeOutputs =
    {
        "text", "timestamp", "date", "clock", "year", "month", "day", "hour", "minute", "second",
    };
    private static readonly string[] ColorOutputs = { "hex", "r", "g", "b", "h", "s", "l", "alpha" };
    private static readonly string[] JsonOutputs = { "value", "text", "list", "count", "type", "found" };
    private static readonly string[] ListAndCount = { "list", "number", "found" };

    public UnitSpec Spec { get; } = new()
    {
        Key = "data",
        Name = "数据",
        Category = "文本与数据",
        Icon = "calc",
        Description = "计算 / 数字换算 / 随机 / 时间 / 颜色 / JSON / 构造对象 / 列表操作",
        Kind = UnitKind.pure,
        DefaultOperation = "now",
        Operations = new[]
        {
            // —— 计算 ——
            Op("add", "加法", new[] { "a", "b" }, CalcOutputs, "A + B",
                Ex("add", ("a", "2"), ("b", "3")), new[] { "计算", "加法" }),
            Op("subtract", "减法", new[] { "a", "b" }, CalcOutputs, "A − B",
                Ex("subtract", ("a", "5"), ("b", "2")), new[] { "计算", "减法" }),
            Op("multiply", "乘法", new[] { "a", "b" }, CalcOutputs, "A × B",
                Ex("multiply", ("a", "2"), ("b", "3")), new[] { "计算", "乘法" }),
            Op("divide", "除法", new[] { "a", "b" }, CalcOutputs, "A ÷ B；除数为 0 报前置条件错误",
                Ex("divide", ("a", "6"), ("b", "2")), new[] { "计算", "除法" }),
            Op("modulo", "取余", new[] { "a", "b" }, CalcOutputs, "A 除以 B 的余数；除数为 0 报前置条件错误",
                Ex("modulo", ("a", "7"), ("b", "4")), new[] { "计算", "取余" }),
            Op("power", "乘方", new[] { "a", "b" }, CalcOutputs, "A 的 B 次方",
                Ex("power", ("a", "2"), ("b", "3")), new[] { "计算", "乘方" }),
            Op("min", "最小值", new[] { "a", "b" }, CalcOutputs, "取 A / B 的较小值",
                Ex("min", ("a", "2"), ("b", "3")), new[] { "计算", "最小值" }),
            Op("max", "最大值", new[] { "a", "b" }, CalcOutputs, "取 A / B 的较大值",
                Ex("max", ("a", "2"), ("b", "3")), new[] { "计算", "最大值" }),
            Op("abs", "绝对值", new[] { "a" }, CalcOutputs, "A 的绝对值",
                Ex("abs", ("a", "-2")), new[] { "计算", "绝对值" }),
            Op("round", "四舍五入（计算）", new[] { "a", "digits" }, CalcOutputs,
                "按小数位对 A 做银行家舍入", Ex("round", ("a", "2.567"), ("digits", "2")),
                new[] { "计算", "四舍五入" }),

            // —— 数字换算 ——
            Op("toBase", "转成 N 进制", new[] { "value", "base" }, NumberOutputs,
                "把数字文本转成 2 / 8 / 10 / 16 进制",
                Ex("toBase", ("value", "255"), ("base", "\"16\"")), new[] { "数字", "进制" }),
            Op("fromBase", "按 N 进制解析", new[] { "value", "base" }, NumberOutputs,
                "把 N 进制文本解析成数字",
                Ex("fromBase", ("value", "\"FF\""), ("base", "\"16\"")), new[] { "数字", "进制" }),
            Op("roundNumber", "四舍五入（数字）", new[] { "value", "digits", "rounding" }, NumberOutputs,
                "按小数位与舍入方式处理数字文本；与计算模块的 round 区分",
                Ex("roundNumber", ("value", "\"2.5\""), ("digits", "0"), ("rounding", "\"round45\"")),
                new[] { "数字", "四舍五入", "rounding" }),
            Op("ceil", "向上取整", new[] { "value", "digits" }, NumberOutputs,
                "按小数位向上取整", Ex("ceil", ("value", "\"1.2\""), ("digits", "0")),
                new[] { "数字", "取整" }),
            Op("floor", "向下取整", new[] { "value", "digits" }, NumberOutputs,
                "按小数位向下取整", Ex("floor", ("value", "\"1.8\""), ("digits", "0")),
                new[] { "数字", "取整" }),
            Op("thousands", "千分位", new[] { "value", "digits" }, NumberOutputs,
                "按小数位格式化成带千分位的文本",
                Ex("thousands", ("value", "\"1234567.5\""), ("digits", "2")),
                new[] { "数字", "格式化" }),
            Op("percent", "百分比", new[] { "value", "digits" }, NumberOutputs,
                "按小数位格式化成百分比文本",
                Ex("percent", ("value", "\"0.256\""), ("digits", "1")), new[] { "数字", "格式化" }),

            // —— 随机 ——
            Op("number", "随机整数", new[] { "min", "max" }, RandomOutputs,
                "闭区间随机整数；最小值大于最大值会自动对调",
                Ex("number", ("min", "1"), ("max", "6")), new[] { "随机", "整数" }),
            Op("text", "随机字符串", new[] { "length", "charset" }, RandomOutputs,
                "按长度与字符集生成随机字符串",
                Ex("text", ("length", "8"), ("charset", "\"alnum\"")), new[] { "随机", "字符串" }),
            Op("guid", "GUID", Array.Empty<string>(), RandomOutputs,
                "生成一个 GUID", Ex("guid"), new[] { "随机", "guid" }),
            Op("pick", "从列表抽一项", new[] { "list" }, RandomOutputs,
                "从列表里随机抽一项，number 输出下标",
                Ex("pick", ("list", "[\"a\",\"b\"]")), new[] { "随机", "抽取" }),

            // —— 时间 ——
            Op("now", "当前时间", new[] { "format", "offsetMs" }, TimeOutputs,
                "取当前时间（可加偏移）并按格式输出日期、时间与年月日",
                Ex("now", ("format", "\"yyyy-MM-dd HH:mm:ss\"")), new[] { "时间", "现在" }),
            Op("parse", "解析时间", new[] { "text", "format" }, TimeOutputs,
                "把时间文本按格式解析成时间戳与年月日",
                Ex("parse", ("text", "\"2026-12-13 10:20:30\"")), new[] { "时间", "解析" }),
            Op("diff", "求时间差", new[] { "from", "to", "format" }, new[] { "diffMs", "diff" },
                "求结束时间 − 开始时间的毫秒数与可读间隔",
                Ex("diff", ("from", "\"2026-12-13 10:00:00\""), ("to", "\"2026-12-13 11:00:00\"")),
                new[] { "时间", "间隔" }),

            // —— 颜色 / JSON / 对象 ——
            Op("colorConvert", "颜色换算", new[] { "color" }, ColorOutputs,
                "把一种颜色换算成 #RRGGBB / RGB / HSL / alpha；只换算不改颜色",
                Ex("colorConvert", ("color", "\"#FF8800\"")), new[] { "颜色", "换算", "color" }),
            Op("json", "读取 JSON", new[] { "text", "path" }, JsonOutputs,
                "把 JSON 文本解析成值，可按 a.b[0] 取值；路径不存在只是 found=false",
                Ex("json", ("text", "\"{\\\"user\\\":{\\\"name\\\":\\\"demo\\\"}}\""), ("path", "\"user.name\"")),
                new[] { "JSON", "解析", "json parse" }),
            Op("jsonEncode", "JSON 序列化", new[] { "value", "indented" }, new[] { "text" },
                "把列表 / 对象 / 数字 / 布尔转成 JSON 文本，缩进可选",
                Ex("jsonEncode", ("value", "{\"a\":1}"), ("indented", "true")),
                new[] { "JSON", "序列化", "json encode" }),
            Op("dict", "构造对象", new[] { "text" }, new[] { "value", "count" },
                "把多行 key=value 建成一个对象值；空行忽略，重复键后者覆盖",
                Ex("dict", ("text", "\"a=1\\nb=2\"")), new[] { "对象", "键值", "dict" }),

            // —— 列表 ——
            Op("count", "计数", new[] { "list" }, ListAndCount, "返回列表项数",
                Ex("count", ("list", "[\"a\",\"b\"]")), new[] { "列表", "计数" }),
            Op("sum", "求和", new[] { "list" }, new[] { "number", "text", "list", "found" },
                "对数字项求和；非数字项整步失败", Ex("sum", ("list", "[1,2,3]")), new[] { "列表", "求和" }),
            Op("avg", "平均值", new[] { "list" }, new[] { "number", "text", "list", "found" },
                "求数字项平均值；空列表是 0", Ex("avg", ("list", "[1,2,3]")), new[] { "列表", "平均" }),
            Op("get", "取项", new[] { "list", "index" }, new[] { "text", "list", "found" },
                "按下标取一项；越界报错", Ex("get", ("list", "[\"a\",\"b\"]"), ("index", "0")),
                new[] { "列表", "取项" }),
            Op("join", "拼接", new[] { "list", "separator" }, new[] { "text", "found" },
                "按分隔符拼接为文本", Ex("join", ("list", "[\"a\",\"b\"]"), ("separator", "\",\"")),
                new[] { "列表", "拼接" }),
            Op("split", "拆分", new[] { "value", "separator", "list" }, ListAndCount,
                "按分隔符拆成列表", Ex("split", ("value", "\"a,b\""), ("separator", "\",\"")),
                new[] { "列表", "拆分" }),
            Op("indexOf", "查找下标", new[] { "list", "value" }, new[] { "number", "found" },
                "找某项下标，-1 = 没找到",
                Ex("indexOf", ("list", "[\"a\",\"b\"]"), ("value", "\"b\"")),
                new[] { "列表", "查找" }),
            Op("contains", "包含", new[] { "list", "value" }, new[] { "found" },
                "判断列表是否含某项",
                Ex("contains", ("list", "[\"a\",\"b\"]"), ("value", "\"a\"")),
                new[] { "列表", "包含" }),
            Op("sort", "排序", new[] { "list" }, ListAndCount, "按文本排序",
                Ex("sort", ("list", "[\"b\",\"a\"]")), new[] { "列表", "排序" }),
            Op("unique", "去重", new[] { "list" }, ListAndCount, "去重并保留首次出现顺序",
                Ex("unique", ("list", "[\"a\",\"a\",\"b\"]")), new[] { "列表", "去重" }),
            Op("reverse", "反转", new[] { "list" }, ListAndCount, "反转列表顺序",
                Ex("reverse", ("list", "[\"a\",\"b\"]")), new[] { "列表", "反转" }),
            Op("append", "追加一项", new[] { "list", "value" }, ListAndCount,
                "在末尾追加一项；与计算的 add 区分",
                Ex("append", ("list", "[\"a\"]"), ("value", "\"b\"")),
                new[] { "列表", "追加", "append" }),
            Op("removeAt", "删除项", new[] { "list", "index" }, ListAndCount, "按下标删除一项",
                Ex("removeAt", ("list", "[\"a\",\"b\"]"), ("index", "0")), new[] { "列表", "删除" }),
            Op("group", "分组", new[] { "list", "key" }, new[] { "lists", "keys", "number", "found" },
                "按成员字段分组；留空按整项文本分组",
                Ex("group", ("list", "[\"a\",\"a\",\"b\"]")), new[] { "列表", "分组" }),
            Op("chunk", "分块", new[] { "list", "size" }, new[] { "lists", "number", "found" },
                "每 N 项分一组；最后一块可以不满",
                Ex("chunk", ("list", "[1,2,3]"), ("size", "2")), new[] { "列表", "分块" }),
        },
        Inputs = new[]
        {
            new InputSpec("a", "A", ValueKind.number, InputEditor.number, Required: true,
                Description: "数字；纯数字文本也能直接给，运行时按数字解析"),
            new InputSpec("b", "B", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(0), Description: "数字；纯数字文本会被解析成数字"),
            new InputSpec("digits", "小数位", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(0), Description: "0–15；计算四舍五入与数字格式化用"),
            new InputSpec("value", "数值 / 值", Editor: InputEditor.text,
                Description: "数字换算与 JSON 序列化必填；整串 ${列表} / ${对象} 保留原类型；列表拆分 / 追加 / 查找时是文本或那一项"),
            new InputSpec("base", "进制", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("16"), Options: Bases, Labels: BaseLabels,
                Description: "只在「转成 N 进制 / 按 N 进制解析」下生效"),
            new InputSpec("rounding", "舍入方式", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("round45"), Options: Roundings, Labels: RoundingLabels,
                Description: "只在「四舍五入（数字）」下生效"),
            new InputSpec("min", "最小值", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(1), Description: "闭区间下界，可以填负数"),
            new InputSpec("max", "最大值", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(100), Description: "闭区间上界；比最小值小会自动对调"),
            new InputSpec("length", "长度", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(8), Description: "随机字符串字符个数（1～4096）"),
            new InputSpec("charset", "字符集", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("alnum"), Options: Charsets, Labels: CharsetLabels),
            new InputSpec("list", "列表", ValueKind.list,
                Description: "要处理的列表；拆分时可留空、改用 value"),
            new InputSpec("format", "格式", ValueKind.text,
                Pickers: PickerKind.variable | PickerKind.timeFormat | PickerKind.clear,
                Default: Value.FromText(DefaultTimeFormat),
                Description: "输出与解析共用这个格式；也可以带 zzz 解析时区偏移"),
            new InputSpec("offsetMs", "偏移毫秒", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(0), Advanced: true,
                Description: "只对「当前时间」有效；正数往后、负数往前"),
            new InputSpec("text", "文本", ValueKind.text, InputEditor.multiline,
                Description: "JSON 文本、键值对或时间文本；按当前操作解释",
                Language: CodeLanguage.json),
            new InputSpec("from", "开始时间", ValueKind.text,
                Description: "只对「求时间差」有效：按格式解析的开始时间"),
            new InputSpec("to", "结束时间", ValueKind.text,
                Description: "只对「求时间差」有效：按格式解析的结束时间"),
            new InputSpec("color", "颜色", ValueKind.text, Required: true,
                Pickers: PickerKind.variable | PickerKind.color | PickerKind.clear,
                Description: "支持 #RRGGBB / RRGGBB / #RRGGBBAA / rgb(255,136,0) / rgba(255,136,0,128)"),
            new InputSpec("path", "取值路径", ValueKind.text,
                Description: "例如 a.b[0]；留空 = 取整个 JSON",
                SpecialValues: SpecialValueList.Of(("整个 JSON", "", null))),
            new InputSpec("indented", "缩进", ValueKind.@bool, InputEditor.boolean,
                Description: "勾上 = 带换行与缩进（给人看）；不勾 = 紧凑一行"),
            new InputSpec("index", "下标", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(0), Description: "从 0 开始数；取项 / 删除时用"),
            new InputSpec("separator", "分隔符", ValueKind.text,
                Pickers: PickerKind.variable | PickerKind.separator | PickerKind.clear,
                Default: Value.FromText(","),
                Description: "拆分 / 拼接用的分隔符；换行写 \\n、制表符写 \\t"),
            new InputSpec("key", "分组字段", ValueKind.text,
                Description: "分组时按项里的哪个成员分组；留空 = 按整项文本分组",
                SpecialValues: SpecialValueList.Of(("按整项文本", "", null))),
            new InputSpec("size", "每组项数", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(10), Description: "分块时每 N 项一组（默认 10）；必须大于 0"),
        },
        Outputs = new[]
        {
            new OutputSpec("number", "数值", ValueKind.number, "number",
                Description: "数值结果：count / split / sort / unique / reverse / append / removeAt / indexOf / sum / avg / group / chunk 与 calc / number / random 写"),
            new OutputSpec("text", "文本", ValueKind.text, "text",
                Description: "结果文本：join / sum / avg / get / calc / number / time / json / jsonEncode 等写；列表其余操作不写"),
            new OutputSpec("hex", "十六进制", ValueKind.text, "hex",
                Description: "十六进制形式（无前缀）；数字换算与颜色换算写"),
            new OutputSpec("binary", "二进制", ValueKind.text, "binary", Description: "二进制形式"),
            new OutputSpec("timestamp", "Unix 毫秒", ValueKind.number, Description: "Unix 时间戳（毫秒）"),
            new OutputSpec("date", "日期", ValueKind.text, Description: "日期部分（yyyy-MM-dd）"),
            new OutputSpec("clock", "时分秒", ValueKind.text, Description: "时间部分（HH:mm:ss）"),
            new OutputSpec("year", "年", ValueKind.number, Description: "年份，如 2026"),
            new OutputSpec("month", "月", ValueKind.number, Description: "月份 1–12"),
            new OutputSpec("day", "日", ValueKind.number, Description: "日 1–31"),
            new OutputSpec("hour", "时", ValueKind.number, Description: "小时 0–23（24 小时制）"),
            new OutputSpec("minute", "分", ValueKind.number, Description: "分钟 0–59"),
            new OutputSpec("second", "秒", ValueKind.number, Description: "秒 0–59"),
            new OutputSpec("diffMs", "间隔毫秒", ValueKind.number, "diffMs",
                Description: "结束 − 开始的毫秒数；负数表示结束早于开始"),
            new OutputSpec("diff", "间隔", ValueKind.text, "interval",
                Description: "可读间隔，如「2 天 3 小时 4 分 5 秒」"),
            new OutputSpec("r", "红", ValueKind.number, Description: "红色通道 0–255"),
            new OutputSpec("g", "绿", ValueKind.number, Description: "绿色通道 0–255"),
            new OutputSpec("b", "蓝", ValueKind.number, Description: "蓝色通道 0–255"),
            new OutputSpec("h", "色相", ValueKind.number, "colorH",
                Description: "HSL 色相 0–360 度，保留一位小数"),
            new OutputSpec("s", "饱和度", ValueKind.number, "colorS",
                Description: "HSL 饱和度 0–100（百分比），保留一位小数"),
            new OutputSpec("l", "亮度", ValueKind.number, "colorL",
                Description: "HSL 亮度 0–100（百分比），保留一位小数"),
            new OutputSpec("alpha", "不透明度", ValueKind.number, "colorAlpha",
                Description: "0–255；输入不带透明通道时是 255"),
            new OutputSpec("value", "值", null, "value",
                Description: "取到的值或建好的对象（保持原本类型）"),
            new OutputSpec("found", "找到 / 成立", ValueKind.@bool, "found",
                Description: "路径 / 查找是否命中；其余操作一律写 false"),
            new OutputSpec("list", "列表", ValueKind.list, "list",
                Description: "操作后的列表：count / sum / avg / get / split / sort / unique / reverse / append / removeAt 都写；json 在结果是数组时也写"),
            new OutputSpec("count", "数量", ValueKind.number, "count", Description: "数组 / 对象成员数或文本长度"),
            new OutputSpec("type", "类型", ValueKind.text, Description: "text / number / bool / list / object"),
            new OutputSpec("lists", "列表的列表", ValueKind.list, "groups",
                Description: "group / chunk 的结果：每一项是一个列表"),
            new OutputSpec("keys", "组名", ValueKind.list, Description: "group 的组名，与 lists 同序"),
        },
    };

    private static readonly HashSet<string> ValueRequired = new(StringComparer.OrdinalIgnoreCase)
    {
        "tobase", "frombase", "roundnumber", "ceil", "floor", "thousands", "percent", "jsonencode",
    };

    private static readonly HashSet<string> TextRequired = new(StringComparer.OrdinalIgnoreCase)
    {
        "json", "dict",
    };

    void IValidatingUnit.ValidateStep(StepValidationContext ctx)
    {
        string? literal = ProgramWalker.LiteralText(ctx.Step, "operation");
        if (literal == null) return;
        string op = (literal.Length == 0 ? ctx.Spec.DefaultOperation ?? "" : literal).Trim().ToLowerInvariant();
        if (ValueRequired.Contains(op))
        {
            if (!ctx.Step.In.TryGetValue("value", out StepArg? arg))
                ctx.Error("value", "缺少必填参数「数值 / 值」");
            else if (arg.IsEmpty)
                ctx.Error("value", "必填参数「数值 / 值」还是空的");
        }
        if (TextRequired.Contains(op))
        {
            if (!ctx.Step.In.TryGetValue("text", out StepArg? arg))
                ctx.Error("text", "缺少必填参数「文本」");
            else if (arg.IsEmpty)
                ctx.Error("text", "必填参数「文本」还是空的");
        }
    }

    public void Execute(StepContext ctx, StepArgs args)
    {
        string op = args.Text("operation").Trim().ToLowerInvariant();
        switch (op)
        {
            case "add":
            case "subtract":
            case "multiply":
            case "divide":
            case "modulo":
            case "power":
            case "min":
            case "max":
            case "abs":
            case "round":
                ExecuteCalc(ctx, args, op);
                break;
            case "tobase":
            case "frombase":
            case "roundnumber":
            case "ceil":
            case "floor":
            case "thousands":
            case "percent":
                ExecuteNumber(ctx, args, op);
                break;
            case "number":
            case "text":
            case "guid":
            case "pick":
                ExecuteRandom(ctx, args, op);
                break;
            case "now":
            case "parse":
            case "diff":
                ExecuteTime(ctx, args, op);
                break;
            case "colorconvert":
                ExecuteColor(ctx, args);
                break;
            case "json":
                ExecuteJson(ctx, args);
                break;
            case "jsonencode":
                ExecuteJsonEncode(ctx, args);
                break;
            case "dict":
                ExecuteDict(ctx, args);
                break;
            case "count":
            case "sum":
            case "avg":
            case "get":
            case "join":
            case "split":
            case "indexof":
            case "contains":
            case "sort":
            case "unique":
            case "reverse":
            case "append":
            case "removeat":
            case "group":
            case "chunk":
                ExecuteList(ctx, args, op);
                break;
            default:
                throw new ActionException($"未知数据操作：{op}");
        }
    }

    // ============ calc / number ============

    private static void ExecuteCalc(StepContext ctx, StepArgs args, string op)
    {
        double a = args.Number("a");
        double b = args.Number("b");

        double result = op switch
        {
            "add" => a + b,
            "subtract" => a - b,
            "multiply" => a * b,
            "divide" => Math.Abs(b) < double.Epsilon
                ? throw new ActionException("除数不能为 0")
                : a / b,
            "modulo" => Math.Abs(b) < double.Epsilon
                ? throw new ActionException("取余的除数不能为 0")
                : a % b,
            "power" => Math.Pow(a, b),
            "min" => Math.Min(a, b),
            "max" => Math.Max(a, b),
            "abs" => Math.Abs(a),
            "round" => RoundNumber(a, (int)Math.Clamp(args.Number("digits"), 0, 15), "banker"),
            _ => throw new ActionException($"未知运算：{op}"),
        };

        if (double.IsNaN(result) || double.IsInfinity(result))
            throw new ActionException($"计算结果无效（{op}）");

        ctx.SetOutput("number", Value.FromNumber(result));
        ctx.SetOutput("text", Value.FromText(
            result.ToString("0.############", CultureInfo.InvariantCulture)));
    }

    private static void ExecuteNumber(StepContext ctx, StepArgs args, string op)
    {
        string operation = op switch
        {
            "roundnumber" => "round",
            _ => op,
        };
        NumberResult result = Compute(
            args.Text("value"),
            operation,
            args.Text("base").Trim(),
            (int)args.Number("digits"),
            args.Text("rounding").Trim());

        ctx.SetOutput("number", Value.FromNumber(result.Number));
        ctx.SetOutput("text", Value.FromText(result.Text));
        ctx.SetOutput("hex", Value.FromText(result.Hex));
        ctx.SetOutput("binary", Value.FromText(result.Binary));
    }

    internal readonly record struct NumberResult(double Number, string Text, string Hex, string Binary);

    internal static NumberResult Compute(string value, string operation, string numberBase,
        int digits, string rounding)
    {
        string normalized = operation.Trim().ToLowerInvariant();
        if (normalized == "roundnumber") normalized = "round";
        if (normalized is not ("tobase" or "frombase" or "round" or "ceil" or "floor" or "thousands" or "percent"))
            throw ActionErrors.Precondition(
                $"数字处理方式只能是 toBase / fromBase / roundNumber / ceil / floor / thousands / percent（当前 {operation}）");
        if (Array.IndexOf(Bases, numberBase) < 0)
            throw ActionErrors.Precondition($"进制只能是 {string.Join(" / ", Bases)}（当前 {numberBase}）");

        int radix = numberBase switch { "2" => 2, "8" => 8, "16" => 16, _ => 10 };
        int places = (int)Math.Clamp(digits, 0, 15);
        double number;
        string text;

        switch (normalized)
        {
            case "frombase":
            {
                try { number = Convert.ToInt64((value ?? "").Trim(), radix); }
                catch (Exception ex) when (ex is FormatException or OverflowException)
                {
                    throw ActionErrors.Precondition($"「{value}」不是合法的 {radix} 进制整数", ex);
                }
                text = ((long)number).ToString(CultureInfo.InvariantCulture);
                break;
            }
            case "tobase":
            {
                number = ParseNumber(value);
                text = Convert.ToString((long)number, radix).ToUpperInvariant();
                break;
            }
            default:
            {
                number = ParseNumber(value);
                double factor = Math.Pow(10, places);
                double result = normalized switch
                {
                    "round" => RoundNumber(number, places, rounding),
                    "ceil" => Math.Ceiling(number * factor) / factor,
                    "floor" => Math.Floor(number * factor) / factor,
                    _ => number,
                };
                number = result;
                text = normalized switch
                {
                    "thousands" => result.ToString("N" + places, CultureInfo.InvariantCulture),
                    "percent" => result.ToString("P" + places, CultureInfo.InvariantCulture),
                    _ => result.ToString("0.############", CultureInfo.InvariantCulture),
                };
                break;
            }
        }

        long whole = (long)Math.Round(number, 0, MidpointRounding.AwayFromZero);
        return new NumberResult(
            number,
            text,
            Convert.ToString(whole, 16).ToUpperInvariant(),
            Convert.ToString(whole, 2));
    }

    private static double ParseNumber(string? value)
    {
        if (!double.TryParse((value ?? "").Trim(), NumberStyles.Float,
                CultureInfo.InvariantCulture, out double number))
            throw ActionErrors.Precondition($"「{value}」不是数字");
        return number;
    }

    internal static double RoundNumber(double value, int places, string rounding) => rounding switch
    {
        "banker" => Math.Round(value, places, MidpointRounding.ToEven),
        "truncate" => Math.Truncate(value * Math.Pow(10, places)) / Math.Pow(10, places),
        _ => Math.Round(value, places, MidpointRounding.AwayFromZero),
    };

    // ============ random ============

    private static void ExecuteRandom(StepContext ctx, StepArgs args, string op)
    {
        switch (op)
        {
            case "number":
            {
                long a = (long)Math.Round(args.Number("min"));
                long b = (long)Math.Round(args.Number("max"));
                if (a > b) (a, b) = (b, a);
                long value = a == b ? a : Random.Shared.NextInt64(a, b + 1);
                ctx.SetOutput("text", Value.FromText(value.ToString(CultureInfo.InvariantCulture)));
                ctx.SetOutput("number", Value.FromNumber(value));
                break;
            }
            case "text":
            {
                string pool = CharsetPool(args.Text("charset"));
                int length = (int)Math.Clamp(args.Number("length"), 1, 4096);
                var sb = new StringBuilder(length);
                for (int i = 0; i < length; i++)
                {
                    ctx.EnterIteration();
                    sb.Append(pool[Random.Shared.Next(pool.Length)]);
                }
                ctx.SetOutput("text", Value.FromText(sb.ToString()));
                ctx.SetOutput("number", Value.FromNumber(0));
                break;
            }
            case "guid":
                ctx.SetOutput("text", Value.FromText(Guid.NewGuid().ToString("D")));
                ctx.SetOutput("number", Value.FromNumber(0));
                break;
            case "pick":
            {
                var list = args.Has("list") ? args.List("list") : Array.Empty<Value>();
                if (list.Count == 0) throw new ActionException("列表是空的，抽不出东西");
                int index = Random.Shared.Next(list.Count);
                ctx.SetOutput("text", Value.FromText(list[index].AsText()));
                ctx.SetOutput("number", Value.FromNumber(index));
                break;
            }
        }
    }

    private static string CharsetPool(string charset) => (charset ?? "").Trim().ToLowerInvariant() switch
    {
        "letters" => "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz",
        "digits" => "0123456789",
        "hex" => "0123456789abcdef",
        "lower" => "abcdefghijklmnopqrstuvwxyz",
        "upper" => "ABCDEFGHIJKLMNOPQRSTUVWXYZ",
        "alnum" or "" => "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789",
        _ => throw new ActionException($"未知字符集：{charset}"),
    };

    // ============ time ============

    private static void ExecuteTime(StepContext ctx, StepArgs args, string operation)
    {
        string format = args.Text("format");
        if (format.Length == 0) format = DefaultTimeFormat;

        switch (operation)
        {
            case "now":
            {
                var now = new DateTimeOffset(DateTime.Now.AddMilliseconds(args.Number("offsetMs")));
                WriteTime(ctx, now, format);
                return;
            }
            case "parse":
            {
                DateTimeOffset parsed = ParseTime(args.Text("text"), format, "时间文本");
                WriteTime(ctx, parsed, format);
                return;
            }
            case "diff":
            {
                DateTimeOffset from = ParseTime(args.Text("from"), format, "开始时间");
                DateTimeOffset to = ParseTime(args.Text("to"), format, "结束时间");
                long ms = (long)(to - from).TotalMilliseconds;
                ctx.SetOutput("diffMs", Value.FromNumber(ms));
                ctx.SetOutput("diff", Value.FromText(Readable(ms)));
                return;
            }
        }
    }

    private static DateTimeOffset ParseTime(string text, string format, string label)
    {
        string value = (text ?? "").Trim();
        if (value.Length == 0) throw ActionErrors.Precondition($"{label}为空");
        if (DateTimeOffset.TryParseExact(value, format, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out DateTimeOffset parsed))
            return parsed;
        throw ActionErrors.Precondition(
            $"「{label}」按格式 {format} 解析不了：{value}（例如 {DefaultTimeFormat}）");
    }

    private static void WriteTime(StepContext ctx, DateTimeOffset value, string format)
    {
        ctx.SetOutput("text", Value.FromText(value.ToString(format, CultureInfo.InvariantCulture)));
        ctx.SetOutput("timestamp", Value.FromNumber(value.ToUnixTimeMilliseconds()));
        ctx.SetOutput("date", Value.FromText(value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        ctx.SetOutput("clock", Value.FromText(value.ToString("HH:mm:ss", CultureInfo.InvariantCulture)));
        ctx.SetOutput("year", Value.FromNumber(value.Year));
        ctx.SetOutput("month", Value.FromNumber(value.Month));
        ctx.SetOutput("day", Value.FromNumber(value.Day));
        ctx.SetOutput("hour", Value.FromNumber(value.Hour));
        ctx.SetOutput("minute", Value.FromNumber(value.Minute));
        ctx.SetOutput("second", Value.FromNumber(value.Second));
    }

    internal static string Readable(long milliseconds)
    {
        if (milliseconds == 0) return "0 秒";
        if (Math.Abs(milliseconds) < 1000) return $"{milliseconds} 毫秒";

        long rest = Math.Abs(milliseconds);
        long days = rest / 86_400_000;
        rest %= 86_400_000;
        long hours = rest / 3_600_000;
        rest %= 3_600_000;
        long minutes = rest / 60_000;
        rest %= 60_000;
        long seconds = rest / 1000;

        var parts = new List<string>();
        if (days > 0) parts.Add($"{days} 天");
        if (hours > 0) parts.Add($"{hours} 小时");
        if (minutes > 0) parts.Add($"{minutes} 分");
        if (seconds > 0) parts.Add($"{seconds} 秒");

        string text = string.Join(" ", parts);
        return milliseconds < 0 ? "-" + text : text;
    }

    // ============ color ============

    private static void ExecuteColor(StepContext ctx, StepArgs args)
    {
        RgbColor color = ColorText.Parse(args.Text("color"));
        var (h, s, l) = ColorText.ToHsl(color);
        ctx.SetOutput("hex", Value.FromText(color.Hex));
        ctx.SetOutput("r", Value.FromNumber(color.R));
        ctx.SetOutput("g", Value.FromNumber(color.G));
        ctx.SetOutput("b", Value.FromNumber(color.B));
        ctx.SetOutput("h", Value.FromNumber(h));
        ctx.SetOutput("s", Value.FromNumber(s));
        ctx.SetOutput("l", Value.FromNumber(l));
        ctx.SetOutput("alpha", Value.FromNumber(color.A));
    }

    // ============ json / jsonEncode / dict ============

    private static void ExecuteJson(StepContext ctx, StepArgs args)
    {
        ctx.EnterIteration();
        string json = args.Text("text");
        if (json.Trim().Length == 0) throw new ActionException("没有 JSON 文本");

        Value root;
        try
        {
            using var doc = JsonDocument.Parse(json);
            root = ValueJsonConverter.FromElement(doc.RootElement);
        }
        catch (JsonException ex)
        {
            long line = (ex.LineNumber ?? 0) + 1;
            throw new ActionException($"JSON 写法不对（第 {line} 行）：{ex.Message}", ex);
        }

        if (!TryResolveJson(root, args.Text("path"), out Value value))
        {
            ctx.SetOutput("found", Value.FromBool(false));
            ctx.SetOutput("value", Value.Empty);
            ctx.SetOutput("text", Value.FromText(""));
            ctx.SetOutput("count", Value.FromNumber(0));
            ctx.SetOutput("type", Value.FromText(""));
            return;
        }

        ctx.SetOutput("found", Value.FromBool(true));
        ctx.SetOutput("value", value);
        ctx.SetOutput("text", Value.FromText(value.AsText()));
        ctx.SetOutput("type", Value.FromText(value.Kind.ToString()));
        ctx.SetOutput("count", Value.FromNumber(value.Kind switch
        {
            ValueKind.list => value.Items.Count,
            ValueKind.@object => value.Members.Count,
            ValueKind.text => value.AsText().Length,
            _ => 0,
        }));
        if (value.Kind == ValueKind.list) ctx.SetOutput("list", value);
    }

    private static bool TryResolveJson(Value root, string path, out Value value)
    {
        value = root;
        string expr = (path ?? "").Trim();
        if (expr.StartsWith('$')) expr = expr[1..];
        expr = expr.TrimStart('.');

        int i = 0;
        while (i < expr.Length)
        {
            if (expr[i] == '.')
            {
                i++;
                continue;
            }

            if (expr[i] == '[')
            {
                int close = expr.IndexOf(']', i);
                if (close < 0) throw new ActionException($"取值路径缺少「]」：{path}");
                string indexText = expr[(i + 1)..close].Trim();
                if (!int.TryParse(indexText, NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out int index) || index < 0)
                    throw new ActionException($"取值路径里的下标不对：{indexText}");
                if (value.Kind != ValueKind.list)
                    throw new ActionException(
                        $"取值路径「{path}」用到下标，但当前值是 {value.Kind}（只有列表能按下标取）");
                if (index >= value.Items.Count) return false;
                value = value.Items[index];
                i = close + 1;
                continue;
            }

            int start = i;
            while (i < expr.Length && expr[i] != '.' && expr[i] != '[') i++;
            string name = expr[start..i].Trim();
            if (name.Length == 0) continue;

            if (value.Kind == ValueKind.list)
            {
                if (!int.TryParse(name, NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out int index))
                    throw new ActionException(
                        $"「{name}」要作用在对象上，但当前值是列表（列表用下标，如 items[0]）");
                if (index < 0 || index >= value.Items.Count) return false;
                value = value.Items[index];
                continue;
            }

            if (value.Kind != ValueKind.@object)
                throw new ActionException(
                    $"取值路径「{path}」在 {value.Kind} 类型的值上取成员「{name}」");
            if (!value.Members.TryGetValue(name, out Value? member)) return false;
            value = member;
        }

        return true;
    }

    private static readonly JsonSerializerOptions CompactJson = JsonOptions(indented: false);
    private static readonly JsonSerializerOptions IndentedJson = JsonOptions(indented: true);

    private static JsonSerializerOptions JsonOptions(bool indented) => new()
    {
        WriteIndented = indented,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new ValueJsonConverter() },
    };

    private static void ExecuteJsonEncode(StepContext ctx, StepArgs args)
    {
        Value value = args.Has("value") ? args.Get("value") : Value.Empty;
        ctx.SetOutput("text", Value.FromText(EncodeJson(value, args.Bool("indented"))));
    }

    internal static string EncodeJson(Value value, bool indented) =>
        JsonSerializer.Serialize(value, indented ? IndentedJson : CompactJson);

    private static void ExecuteDict(StepContext ctx, StepArgs args)
    {
        var map = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase);
        int lineNo = 0;
        foreach (string line in args.Text("text").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            lineNo++;
            if (line.Trim().Length == 0) continue;

            int eq = line.IndexOf('=');
            if (eq < 0)
                throw ActionErrors.Precondition($"第 {lineNo} 行没有等号，键值对要写成 key=value：{line}");
            string key = line[..eq].Trim();
            if (key.Length == 0)
                throw ActionErrors.Precondition($"第 {lineNo} 行的键为空：{line}");
            map[key] = Value.FromText(line[(eq + 1)..].Trim());
        }

        ctx.SetOutput("value", Value.FromObject(map));
        ctx.SetOutput("count", Value.FromNumber(map.Count));
    }

    // ============ list ============

    private static void ExecuteList(StepContext ctx, StepArgs args, string op)
    {
        ctx.EnterIteration();
        var items = args.Has("list") ? args.List("list").ToList() : new List<Value>();
        int index = (int)Math.Round(args.Number("index"));
        string separator = TextEscapes.Unescape(args.Text("separator"));
        if (separator.Length == 0) separator = ",";
        Value value = args.Has("value") ? args.Get("value") : Value.Empty;

        ctx.SetOutput("found", Value.FromBool(false));

        switch (op)
        {
            case "count":
                ctx.SetOutput("number", Value.FromNumber(items.Count));
                ctx.SetOutput("list", Value.FromList(items));
                return;
            case "sum":
            case "avg":
            {
                double result = Aggregate(items, op, ctx.EnterIteration);
                ctx.SetOutput("number", Value.FromNumber(result));
                ctx.SetOutput("text", Value.FromText(result.ToString("0.############", CultureInfo.InvariantCulture)));
                ctx.SetOutput("list", Value.FromList(items));
                return;
            }
            case "get":
                if (index < 0 || index >= items.Count)
                    throw new ActionException($"列表下标越界：{index}（共 {items.Count} 项）");
                ctx.SetOutput("text", Value.FromText(items[index].AsText()));
                ctx.SetOutput("list", Value.FromList(items));
                return;
            case "join":
                ctx.SetOutput("text", Value.FromText(
                    string.Join(separator, items.Select(v => v.AsText()))));
                return;
            case "split":
            {
                string text = args.Has("value") ? value.AsText() : args.Text("list");
                var split = text.Split(separator, StringSplitOptions.None)
                    .Select(part => Value.FromText(part)).ToList();
                ctx.SetOutput("list", Value.FromList(split));
                ctx.SetOutput("number", Value.FromNumber(split.Count));
                return;
            }
            case "indexof":
            {
                string needle = value.AsText();
                int found = items.FindIndex(v =>
                    string.Equals(v.AsText(), needle, StringComparison.OrdinalIgnoreCase));
                ctx.SetOutput("number", Value.FromNumber(found));
                ctx.SetOutput("found", Value.FromBool(found >= 0));
                return;
            }
            case "contains":
            {
                string needle = value.AsText();
                bool found = items.Any(v =>
                    string.Equals(v.AsText(), needle, StringComparison.OrdinalIgnoreCase));
                ctx.SetOutput("found", Value.FromBool(found));
                return;
            }
            case "sort":
                items.Sort((a, b) => string.Compare(a.AsText(), b.AsText(), StringComparison.OrdinalIgnoreCase));
                ctx.SetOutput("list", Value.FromList(items));
                ctx.SetOutput("number", Value.FromNumber(items.Count));
                return;
            case "unique":
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                items = items.Where(v => seen.Add(v.AsText())).ToList();
                ctx.SetOutput("list", Value.FromList(items));
                ctx.SetOutput("number", Value.FromNumber(items.Count));
                return;
            }
            case "reverse":
                items.Reverse();
                ctx.SetOutput("list", Value.FromList(items));
                ctx.SetOutput("number", Value.FromNumber(items.Count));
                return;
            case "append":
                items.Add(value);
                ctx.SetOutput("list", Value.FromList(items));
                ctx.SetOutput("number", Value.FromNumber(items.Count));
                return;
            case "removeat":
                if (index < 0 || index >= items.Count)
                    throw new ActionException($"列表下标越界：{index}（共 {items.Count} 项）");
                items.RemoveAt(index);
                ctx.SetOutput("list", Value.FromList(items));
                ctx.SetOutput("number", Value.FromNumber(items.Count));
                return;
            case "group":
            {
                string key = args.Text("key").Trim();
                var groups = Group(items, key);
                ctx.SetOutput("keys", Value.FromList(groups.Select(group => Value.FromText(group.Name))));
                ctx.SetOutput("lists", Value.FromList(
                    groups.Select(group => Value.FromList(group.Items))));
                ctx.SetOutput("number", Value.FromNumber(groups.Count));
                return;
            }
            case "chunk":
            {
                int size = (int)Math.Round(args.Number("size"));
                if (size <= 0) throw new ActionException($"「每组项数」必须大于 0（当前 {size}）");
                var chunks = Chunk(items, size);
                ctx.SetOutput("lists", Value.FromList(chunks.Select(chunk => Value.FromList(chunk))));
                ctx.SetOutput("number", Value.FromNumber(chunks.Count));
                return;
            }
        }
    }

    internal static double Aggregate(IReadOnlyList<Value> items, string op) => Aggregate(items, op, null);

    internal static double Aggregate(IReadOnlyList<Value> items, string op, Action? tick)
    {
        double total = 0;
        for (int i = 0; i < items.Count; i++)
        {
            tick?.Invoke();
            total += ItemNumber(items[i], i);
        }
        return op == "avg" && items.Count > 0 ? total / items.Count : total;
    }

    internal static IReadOnlyList<(string Name, List<Value> Items)> Group(
        IReadOnlyList<Value> items, string key)
    {
        var order = new List<string>();
        var groups = new Dictionary<string, List<Value>>(StringComparer.OrdinalIgnoreCase);
        foreach (Value item in items)
        {
            string name = key.Length == 0 ? item.AsText() : GroupKeyOf(item, key);
            if (!groups.TryGetValue(name, out List<Value>? bucket))
            {
                bucket = new List<Value>();
                groups[name] = bucket;
                order.Add(name);
            }
            bucket.Add(item);
        }
        return order.Select(name => (name, groups[name])).ToList();
    }

    internal static IReadOnlyList<List<Value>> Chunk(IReadOnlyList<Value> items, int size)
    {
        if (size <= 0) throw new ActionException($"「每组项数」必须大于 0（当前 {size}）");
        var chunks = new List<List<Value>>();
        for (int i = 0; i < items.Count; i += size)
            chunks.Add(items.Skip(i).Take(size).ToList());
        return chunks;
    }

    private static string GroupKeyOf(Value item, string key)
    {
        if (item.Kind != ValueKind.@object) return "";
        return item.Members.TryGetValue(key, out Value? member) && member != null ? member.AsText() : "";
    }

    private static double ItemNumber(Value item, int position)
    {
        try { return item.AsNumber(); }
        catch (ActionException ex)
        {
            throw new ActionException($"第 {position + 1} 项「{item.AsText()}」不是数字", ex);
        }
    }
}
