using System.Collections.Generic;
using LTools.Core.Actions;

namespace LTools.Features.Units.SystemUnits;

/// <summary>系统模块（<c>system</c>）的共享参数；每个操作只在自己列出的参数下可见。</summary>
internal static class SystemInputs
{
    private static readonly string[] Hives = { "HKCU", "HKLM", "HKCR" };

    private static readonly IReadOnlyDictionary<string, string> HiveLabels =
        new Dictionary<string, string>(System.StringComparer.OrdinalIgnoreCase)
        {
            ["HKCU"] = "HKCU（当前用户）",
            ["HKLM"] = "HKLM（本地机器）",
            ["HKCR"] = "HKCR（类注册）",
        };

    private static readonly string[] Views = { "auto", "64", "32" };

    private static readonly IReadOnlyDictionary<string, string> ViewLabels =
        new Dictionary<string, string>(System.StringComparer.OrdinalIgnoreCase)
        {
            ["auto"] = "跟随进程",
            ["64"] = "64 位",
            ["32"] = "32 位",
        };

    public static IReadOnlyList<InputSpec> All() => new[]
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
        new InputSpec("sound", "声音", ValueKind.text,
            Pickers: PickerKind.variable | PickerKind.file | PickerKind.clear,
            Required: true,
            Description: "系统声音名 asterisk / beep / exclamation / hand / question，或 .wav 路径（相对路径按数据根解析）"),
    };
}
