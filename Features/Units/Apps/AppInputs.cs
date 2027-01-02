using System.Collections.Generic;
using LTools.Core.Actions;

namespace LTools.Features.Units.Apps;

/// <summary>程序模块（<c>app</c>）的共享参数；每个操作只在自己列出的参数下可见。</summary>
internal static class AppInputs
{
    private static readonly string[] Terminals =
        { "direct", "pwsh7", "pwsh5", "cmd", "gitbash", "wslbash", "wt" };

    private static readonly string[] Levels = { "info", "warn", "error", "debug" };

    private static readonly Dictionary<string, string> LevelLabels = new(System.StringComparer.OrdinalIgnoreCase)
    {
        ["info"] = "信息",
        ["warn"] = "警告",
        ["error"] = "错误",
        ["debug"] = "调试",
    };

    private static readonly string[] Sorts = { "name", "mem", "pid", "started", "title" };

    private static readonly Dictionary<string, string> SortLabels = new(System.StringComparer.Ordinal)
    {
        ["name"] = "名称",
        ["mem"] = "内存（大到小）",
        ["pid"] = "进程号",
        ["started"] = "启动时间（早到晚）",
        ["title"] = "窗口标题",
    };

    public static IReadOnlyList<InputSpec> All() => new[]
    {
        new InputSpec("target", "程序", ValueKind.text, InputEditor.file, Required: true,
            Description: "exe 绝对路径，或 shell: 目标（商店 / 打包应用用 shell:AppsFolder\\包名!应用，回收站用 shell:RecycleBinFolder；交给 explorer，选择器会自动填）",
            Pickers: PickerKind.variable | PickerKind.file | PickerKind.app),
        new InputSpec("args", "参数", ValueKind.text, InputEditor.multiline),
        new InputSpec("workdir", "工作目录", ValueKind.text, InputEditor.folder,
            Description: "启动程序 / 运行命令的工作目录；留空 = LTools 目录",
            SpecialValues: SpecialValueList.Of(("LTools 目录", "", null))),
        new InputSpec("workdirBase", "解析基准", ValueKind.text, InputEditor.enumList,
            Default: Value.FromText("auto"), Options: WorkdirBases.Options, Labels: WorkdirBases.Labels,
            Description: WorkdirBases.Description),
        new InputSpec("command", "命令", ValueKind.text, InputEditor.multiline, Required: true,
            Description: "一行或多行命令，按所选终端执行；可写 ${变量}"),
        new InputSpec("terminal", "终端", ValueKind.text, InputEditor.enumList,
            Default: Value.FromText("direct"), Options: Terminals,
            Description: "用哪个 shell 执行（CMD / PowerShell / Git Bash / WSL）"),
        new InputSpec("capture", "捕获输出", ValueKind.@bool, InputEditor.boolean,
            Default: Value.FromBool(true),
            Description: "勾上 = 后台执行并收下 stdout / stderr / 退出码；不勾 = 打开窗口直接跑"),
        new InputSpec("keepWindow", "保持窗口", ValueKind.@bool, InputEditor.boolean,
            Default: Value.FromBool(false), VisibleWhen: "capture == false",
            Description: "跑完不关窗口；捕获模式下没有窗口，这个选项不生效"),
        new InputSpec("level", "级别", ValueKind.text, InputEditor.enumList,
            Default: Value.FromText("info"), Options: Levels, Labels: LevelLabels,
            Description: "只影响行首标签与运行日志的过滤，动作日志文件里都会写"),
        new InputSpec("text", "内容", null, InputEditor.multiline, Required: true,
            Description: "要记的内容；多行会按续行缩进写入"),
        new InputSpec("source", "来源", ValueKind.text,
            Description: "行首方括号里的名字；留空用当前动作名",
            SpecialValues: SpecialValueList.Of(("当前动作名", "", null))),
        new InputSpec("name", "进程名", ValueKind.text,
            Pickers: PickerKind.variable | PickerKind.process | PickerKind.clear,
            Description: "不含 .exe；给了「进程号」时忽略它。列表操作按 name 精确匹配，留空时按 filter 枚举全部进程"),
        new InputSpec("pid", "进程号", ValueKind.number, InputEditor.number,
            Default: Value.FromNumber(0),
            Description: "大于 0 = 只操作 / 精确匹配这一个进程，忽略进程名；0 = 按进程名 / 过滤词",
            SpecialValues: SpecialValueList.Of(("按进程名", "0", null))),
        new InputSpec("filter", "过滤", ValueKind.text,
            Description: "列表操作的宽松过滤：名称 / 路径 / 标题 / PID 里包含这段文字（不区分大小写）；留空 = 全部"),
        new InputSpec("sort", "排序", ValueKind.text, InputEditor.enumList,
            Default: Value.FromText("name"), Options: Sorts, Labels: SortLabels),
        new InputSpec("limit", "最多条数", ValueKind.number, InputEditor.number,
            Default: Value.FromNumber(200),
            Description: "列表 1–2000；默认 200"),
    };
}
