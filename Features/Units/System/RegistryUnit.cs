using System;
using System.Globalization;
using System.Security;
using LTools.Core.Actions;
using Microsoft.Win32;

namespace LTools.Features.Units.SystemUnits;

/// <summary>
/// 读注册表里的一个值（<c>system.registry</c>）：只读，不写、不建键。
/// </summary>
/// <remarks>
/// <para>
/// 根键由「根」参数给出（HKCU / HKLM / HKCR），「路径」只写根键下面那一段（如
/// <c>SOFTWARE\Microsoft\Windows NT\CurrentVersion</c>）；正斜杠与反斜杠都认。
/// </para>
/// <para>
/// 输出统一成文本：字符串原文、可扩展字符串**展开环境变量后**的文本、DWORD / QWORD 写十进制、
/// 二进制写连续大写十六进制（每字节两位、无分隔）、多字符串按行用 <c>\n</c> 连接。
/// 值不存在与键不存在都是 <c>notFound</c>，不是空串成功。
/// </para>
/// <para>
/// 「位数」默认跟随进程位宽（本程序是 64 位，也就是 64 位视图）；只在需要读 WOW64 那一份时才选 32 位。
/// 没有写权限相关的参数：写注册表不在这个单元的语义里。
/// </para>
/// </remarks>
public sealed class RegistryUnit : IStepUnit
{
    /// <summary>可选根键：英文键与中文名。</summary>
    private static readonly string[] Hives = { "HKCU", "HKLM", "HKCR" };

    private static readonly IReadOnlyDictionary<string, string> HiveLabels =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["HKCU"] = "HKCU（当前用户）",
            ["HKLM"] = "HKLM（本地机器）",
            ["HKCR"] = "HKCR（类注册）",
        };

    /// <summary>视图：跟随进程，或显式 64 / 32 位。</summary>
    private static readonly string[] Views = { "auto", "64", "32" };

    private static readonly IReadOnlyDictionary<string, string> ViewLabels =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["auto"] = "跟随进程",
            ["64"] = "64 位",
            ["32"] = "32 位",
        };

    public UnitSpec Spec { get; } = new()
    {
        Key = "system.registry",
        Name = "读注册表",
        Category = "窗口与程序",
        Icon = "list",
        Description = "只读读取注册表里的一个值；值或键不存在给 notFound，不写注册表",
        Kind = UnitKind.pure,
        Inputs = new[]
        {
            new InputSpec("hive", "根键", ValueKind.text, InputEditor.enumList, Required: true,
                Options: Hives, Labels: HiveLabels,
                Description: "HKCU 当前用户 / HKLM 本地机器 / HKCR 类注册"),
            new InputSpec("path", "键路径", ValueKind.text, InputEditor.text, Required: true,
                Description: @"根键下面那一段，如 SOFTWARE\Microsoft\Windows NT\CurrentVersion；不含根键本身"),
            new InputSpec("name", "值名", ValueKind.text, InputEditor.text,
                Description: "要读的值名；留空 = 读该键的默认值（(默认)）"),
            new InputSpec("view", "位数", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("auto"), Options: Views, Labels: ViewLabels, Advanced: true,
                Description: "跟随进程 = 按本程序的位宽（64 位）；只在要读 WOW64 那一份时才选 32 位"),
        },
        Outputs = new[]
        {
            new OutputSpec("value", "值", ValueKind.text,
                Description: "统一成文本的值：字符串原文、expand 展开环境变量后、DWORD / QWORD 十进制、" +
                             "二进制连续大写十六进制（每字节两位）、多字符串按行用 \\n 连接"),
            new OutputSpec("kind", "类型", ValueKind.text,
                Description: "string / expand / dword / qword / binary / multi 之一"),
            new OutputSpec("exists", "存在", ValueKind.@bool, Description: "读到值时恒为 true；不存在时这一步以 notFound 失败"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        RegistryHive hive = ParseHive(args.Text("hive"));
        string path = NormalizePath(args.Text("path"));
        if (path.Length == 0) throw ActionErrors.Precondition("没有填注册表键路径");

        string name = (args.TryGet("name")?.AsText() ?? "").Trim();
        RegistryView view = ParseView(args.Text("view"));

        try
        {
            using RegistryKey root = RegistryKey.OpenBaseKey(hive, view);
            using RegistryKey? key = root.OpenSubKey(path, writable: false);
            if (key == null)
                throw ActionErrors.NotFound($"注册表键不存在：{args.Text("hive").Trim()}\\{path}");

            // 先按「不展开」拿到原始值：可扩展字符串要在这里自己展开，其它类型按原样转文本。
            object? raw = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (raw == null)
            {
                string shown = name.Length == 0 ? "(默认)" : name;
                throw ActionErrors.NotFound($"注册表值不存在：{args.Text("hive").Trim()}\\{path} → {shown}");
            }

            RegistryValueKind kind = key.GetValueKind(name);
            (string text, string kindName) = ToText(raw, kind);

            ctx.SetOutput("value", Value.FromText(text));
            ctx.SetOutput("kind", Value.FromText(kindName));
            ctx.SetOutput("exists", Value.FromBool(true));
        }
        catch (UnauthorizedAccessException ex)
        {
            throw ActionErrors.Precondition("没有权限读取这个注册表项：" + ex.Message, ex);
        }
        catch (SecurityException ex)
        {
            throw ActionErrors.Precondition("没有权限读取这个注册表项：" + ex.Message, ex);
        }
    }

    private static RegistryHive ParseHive(string text) => text.Trim().ToUpperInvariant() switch
    {
        "HKCU" => RegistryHive.CurrentUser,
        "HKLM" => RegistryHive.LocalMachine,
        "HKCR" => RegistryHive.ClassesRoot,
        _ => throw ActionErrors.Precondition($"根键只能是 HKCU / HKLM / HKCR（当前「{text.Trim()}」）"),
    };

    private static RegistryView ParseView(string text) => text.Trim().ToLowerInvariant() switch
    {
        "" or "auto" => RegistryView.Default,
        "64" => RegistryView.Registry64,
        "32" => RegistryView.Registry32,
        _ => throw ActionErrors.Precondition($"位数只能是 64 / 32（当前「{text.Trim()}」）"),
    };

    /// <summary>去掉开头多余的分隔符、统一成反斜杠（键路径不含根键，所以去掉前导分隔符）。</summary>
    private static string NormalizePath(string text) =>
        text.Trim().Replace('/', '\\').TrimStart('\\');

    /// <summary>把注册表值统一成文本；返回（文本，类型名）。</summary>
    private static (string Text, string Kind) ToText(object raw, RegistryValueKind kind) => kind switch
    {
        RegistryValueKind.String => (raw as string ?? raw.ToString() ?? "", "string"),
        RegistryValueKind.ExpandString =>
            (Environment.ExpandEnvironmentVariables(raw as string ?? raw.ToString() ?? ""), "expand"),
        RegistryValueKind.DWord => ((unchecked((uint)(int)raw)).ToString(CultureInfo.InvariantCulture), "dword"),
        RegistryValueKind.QWord => ((unchecked((ulong)(long)raw)).ToString(CultureInfo.InvariantCulture), "qword"),
        RegistryValueKind.Binary => (Convert.ToHexString(raw as byte[] ?? Array.Empty<byte>()), "binary"),
        RegistryValueKind.MultiString =>
            (string.Join("\n", raw as string[] ?? Array.Empty<string>()), "multi"),
        // 未知 / 未设类型的值：能当字节读就读字节，否则按文本给；类型名仍落在 binary 上。
        _ => (raw is byte[] bytes ? Convert.ToHexString(bytes) : raw.ToString() ?? "", "binary"),
    };
}
