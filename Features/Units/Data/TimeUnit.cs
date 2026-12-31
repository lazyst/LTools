using System.Globalization;
using System.Text.Json;
using LTools.Core.Actions;

namespace LTools.Features.Units.Data;

/// <summary>时间：当前时间 / 解析文本 / 求两个时间的间隔。</summary>
public sealed class TimeUnit : IStepUnit
{
    private static readonly string[] Operations = { "now", "parse", "diff" };
    private const string DefaultFormat = "yyyy-MM-dd HH:mm:ss";

    public UnitSpec Spec { get; } = new()
    {
        Key = "data.time",
        Name = "时间",
        Category = "文本与数据",
        Icon = "clock",
        Description = "取当前时间（可加偏移）、把时间文本按格式解析成时间戳、求两个时间的间隔",
        Kind = UnitKind.pure,
        Inputs = new[]
        {
            new InputSpec("operation", "操作", ValueKind.text, InputEditor.enumList,
                Required: true, Default: Value.FromText("now"), Options: Operations,
                OptionParams: OptionMap.Of(
                    ("now", ["format", "offsetMs"]),
                    ("parse", ["text", "format"]),
                    ("diff", ["from", "to", "format"])),
                Description: "现在（默认，与以前一致）：当前时间（可加偏移）；解析：时间文本 → 时间戳；求差：结束 − 开始"),
            new InputSpec("format", "格式", ValueKind.text,
                Pickers: PickerKind.variable | PickerKind.timeFormat | PickerKind.clear,
                Default: Value.FromText(DefaultFormat),
                Description: "输出与解析共用这个格式；也可以带 zzz 解析时区偏移，例如 yyyy-MM-dd HH:mm:ss zzz"),
            new InputSpec("offsetMs", "偏移毫秒", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(0), Advanced: true,
                Description: "只对「现在」有效；正数往后、负数往前"),
            new InputSpec("text", "时间文本", ValueKind.text,
                Description: "只对「解析」有效：按「格式」解析的文本"),
            new InputSpec("from", "开始时间", ValueKind.text,
                Description: "只对「求差」有效：按「格式」解析的开始时间"),
            new InputSpec("to", "结束时间", ValueKind.text,
                Description: "只对「求差」有效：按「格式」解析的结束时间；早于开始时间时差是负数"),
        },
        Outputs = new[]
        {
            new OutputSpec("text", "时间文本", ValueKind.text, "time", Description: "格式化后的时间文本（现在 / 解析）"),
            new OutputSpec("timestamp", "Unix 毫秒", ValueKind.number,
                Description: "Unix 时间戳（毫秒；现在 / 解析）"),
            new OutputSpec("date", "日期", ValueKind.text, Description: "日期部分（yyyy-MM-dd；现在 / 解析）"),
            new OutputSpec("clock", "时分秒", ValueKind.text, Description: "时间部分（HH:mm:ss；现在 / 解析）"),
            new OutputSpec("year", "年", ValueKind.number,
                Description: "年份，如 2026（现在 / 解析）"),
            new OutputSpec("month", "月", ValueKind.number,
                Description: "月份 1–12（现在 / 解析）"),
            new OutputSpec("day", "日", ValueKind.number,
                Description: "日 1–31（现在 / 解析）"),
            new OutputSpec("hour", "时", ValueKind.number,
                Description: "小时 0–23（24 小时制；现在 / 解析）"),
            new OutputSpec("minute", "分", ValueKind.number,
                Description: "分钟 0–59（现在 / 解析）"),
            new OutputSpec("second", "秒", ValueKind.number,
                Description: "秒 0–59（现在 / 解析）"),
            new OutputSpec("diffMs", "间隔毫秒", ValueKind.number, "diffMs",
                Description: "求差：结束 − 开始的毫秒数；负数表示结束早于开始"),
            new OutputSpec("diff", "间隔", ValueKind.text, "interval",
                Description: "求差：可读间隔，如「2 天 3 小时 4 分 5 秒」；不足 1 秒时写毫秒"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string operation = args.Text("operation").Trim().ToLowerInvariant();
        string format = args.Text("format");
        if (format.Length == 0) format = DefaultFormat;

        switch (operation)
        {
            case "":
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

            default:
                throw new ActionException($"时间操作只能是 now / parse / diff（当前 {operation}）");
        }
    }

    /// <summary>按格式解析时间文本；带 zzz / K 的格式会带出时区偏移。解析不了是 precondition。</summary>
    private static DateTimeOffset ParseTime(string text, string format, string label)
    {
        string value = (text ?? "").Trim();
        if (value.Length == 0)
            throw ActionErrors.Precondition($"{label}为空");

        if (DateTimeOffset.TryParseExact(value, format, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out DateTimeOffset parsed))
            return parsed;

        throw ActionErrors.Precondition(
            $"「{label}」按格式 {format} 解析不了：{value}（例如 {DefaultFormat}）");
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

    /// <summary>毫秒差 → 可读间隔：天 / 时 / 分 / 秒，零的段不写；不足一秒写毫秒。</summary>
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
}
