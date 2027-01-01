using System.Text;
using LTools.UnitConversion;

Console.OutputEncoding = new UTF8Encoding(false);

if (args.Length == 0 || args.Any(value => value is "-h" or "--help" or "/?"))
{
    PrintUsage();
    return 0;
}

try
{
    if (args[0].Equals("--rollback", StringComparison.OrdinalIgnoreCase))
    {
        ToolResult rollback = ToolCore.Rollback(args.Length > 1 ? args[1] : "");
        if (rollback.Error != null) Console.Error.WriteLine(rollback.Error);
        if (rollback.Report != null)
        {
            string json = ToolInfo.SerializeReport(rollback.Report);
            Console.Out.WriteLine(json);
            string? reportPath = ReadReportOption(args, 2);
            if (!string.IsNullOrWhiteSpace(reportPath))
            {
                string full = Path.GetFullPath(reportPath);
                string? dir = Path.GetDirectoryName(full);
                if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(full, json, new UTF8Encoding(false));
            }
        }
        return rollback.ExitCode;
    }

    ToolOptions? options = ParseOptions(args, out string? parseError);
    if (options == null)
    {
        Console.Error.WriteLine(parseError ?? "参数解析失败");
        PrintUsage();
        return 1;
    }

    ToolResult result = ToolCore.Run(options);
    if (result.Report != null)
    {
        string json = ToolInfo.SerializeReport(result.Report);
        Console.Out.WriteLine(json);
    }
    if (result.Error != null) Console.Error.WriteLine(result.Error);
    return result.ExitCode;
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

static ToolOptions? ParseOptions(string[] args, out string? error)
{
    error = null;
    var options = new ToolOptions();
    for (int i = 0; i < args.Length; i++)
    {
        string arg = args[i];
        switch (arg.ToLowerInvariant())
        {
            case "--root":
                if (!TryValue(args, ref i, out string root, out error)) return null;
                options.Root = root;
                break;
            case "--dry-run":
                options.DryRun = true;
                break;
            case "--report":
                if (!TryValue(args, ref i, out string report, out error)) return null;
                options.ReportPath = report;
                break;
            case "--mapping":
                if (!TryValue(args, ref i, out string mapping, out error)) return null;
                options.MappingPath = mapping;
                break;
            case "--include-samples":
                options.IncludeSamples = true;
                break;
            case "--yes":
                options.Yes = true;
                break;
            default:
                error = $"未知参数：{arg}";
                return null;
        }
    }
    if (string.IsNullOrWhiteSpace(options.Root))
    {
        error = "缺少 --root <目录>";
        return null;
    }
    return options;
}

static bool TryValue(string[] args, ref int index, out string value, out string? error)
{
    error = null;
    value = "";
    if (index + 1 >= args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
    {
        error = $"参数 {args[index]} 缺少值";
        return false;
    }
    index++;
    value = args[index];
    return true;
}

static string? ReadReportOption(string[] args, int start)
{
    for (int i = start; i < args.Length; i++)
    {
        if (args[i].Equals("--report", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            return args[i + 1];
    }
    return null;
}

static void PrintUsage()
{
    Console.Error.WriteLine(
        "用法：LTools.UnitConversion.exe --root <数据根目录> [--dry-run] [--report <path.json>] " +
        "[--mapping <mapping.json>] [--include-samples] [--yes]\n" +
        "      LTools.UnitConversion.exe --rollback <备份目录> [--report <path.json>]\n" +
        "退出码：0=成功，1=参数/IO/映射错误，2=有 manual/skipped/issue 需人工处理");
}
