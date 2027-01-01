using System.Collections.Generic;
using LTools.Core.Actions;

namespace LTools.Features.Units.Windows;

/// <summary>窗口模块（<c>window</c>）的共享参数；每个操作只在自己列出的参数下可见。</summary>
internal static class WindowInputs
{
    private static readonly string[] Conditions = { "appear", "gone", "foreground", "minimized", "restored" };

    private static readonly Dictionary<string, string> ConditionLabels = new(System.StringComparer.OrdinalIgnoreCase)
    {
        ["appear"] = "出现",
        ["gone"] = "消失",
        ["foreground"] = "成为前台窗口",
        ["minimized"] = "最小化",
        ["restored"] = "恢复（不是最小化）",
    };

    private static readonly string[] Switches = { "keep", "on", "off" };

    private static readonly Dictionary<string, string> PinLabels = new(System.StringComparer.Ordinal)
    {
        ["keep"] = "不动",
        ["on"] = "置顶",
        ["off"] = "取消置顶",
    };

    private static readonly Dictionary<string, string> ThroughLabels = new(System.StringComparer.Ordinal)
    {
        ["keep"] = "不动",
        ["on"] = "开（鼠标透到下层）",
        ["off"] = "关",
    };

    private static readonly string[] Actions =
        { "click", "doubleClick", "rightClick", "getText", "setValue", "focus" };

    private static readonly Dictionary<string, string> ActionLabels = new(System.StringComparer.OrdinalIgnoreCase)
    {
        ["click"] = "单击",
        ["doubleClick"] = "双击",
        ["rightClick"] = "右键",
        ["getText"] = "读文本",
        ["setValue"] = "设值",
        ["focus"] = "设焦点",
    };

    public static IReadOnlyList<InputSpec> All() => new[]
    {
        new InputSpec("title", "窗口标题", ValueKind.text,
            Pickers: PickerKind.variable | PickerKind.window | PickerKind.clear,
            Description: "标题包含这段文字（不区分大小写）；查找 / 等待 / 操作 / 样式按它过滤，控件操作留空 = 前台窗口"),
        new InputSpec("exe", "进程名", ValueKind.text,
            Pickers: PickerKind.variable | PickerKind.process | PickerKind.clear,
            Description: "如 notepad 或 notepad.exe；与标题 / 类名同时填时都要满足。控件操作按进程名找不到直接按未找到失败，不退回前台"),
        new InputSpec("class", "类名", ValueKind.text,
            Pickers: PickerKind.variable | PickerKind.windowClass | PickerKind.clear,
            Description: "窗口类名，精确匹配（不区分大小写）；留空 = 不限。选控件时会自动填"),
        new InputSpec("includeHidden", "包含隐藏窗口", ValueKind.@bool, InputEditor.boolean,
            Default: Value.FromBool(false), Advanced: true,
            Description: "默认只找可见窗口；列表 / 等待时勾上 = 连隐藏窗口一起算"),
        new InputSpec("limit", "最多条数", ValueKind.number, InputEditor.number,
            Default: Value.FromNumber(50),
            Description: "列表 1–500；默认 50，按 z 序从上往下取"),
        new InputSpec("condition", "等待条件", ValueKind.text, InputEditor.enumList,
            Required: true, Default: Value.FromText("appear"),
            Options: Conditions, Labels: ConditionLabels,
            Description: "出现 / 最小化 / 恢复：任意一个匹配窗口满足就算到；消失：匹配窗口全部消失；成为前台：前台窗口本身要匹配"),
        new InputSpec("timeoutMs", "最多等待", ValueKind.number, InputEditor.number,
            Description: "留空 = 本操作默认（等待窗口 10 秒 / 发消息 1 秒）；0 = 只查一次（发消息按 100 毫秒）；-1 = 一直等到满足（按停止热键结束）；最多 10 分钟",
            SpecialValues: SpecialValueList.Of(
                ("本操作默认", "", null),
                ("只查一次", "0", null),
                ("一直等", "-1", "按停止热键结束"))),
        new InputSpec("intervalMs", "检查间隔", ValueKind.number, InputEditor.number,
            Default: Value.FromNumber(250), Advanced: true,
            Description: "等待 / 轮询多久查一次（毫秒）"),
        new InputSpec("handle", "句柄", ValueKind.number, InputEditor.number,
            Description: "来自窗口查找 / 窗口列表；填了就不按标题 / 进程名 / 类名找"),
        new InputSpec("topmost", "置顶", ValueKind.text, InputEditor.enumList,
            Default: Value.FromText("keep"), Options: Switches, Labels: PinLabels,
            Description: "不动 / 置顶 / 取消置顶"),
        new InputSpec("opacity", "透明度", ValueKind.number, InputEditor.number,
            Description: "0–100，100 = 不透明；留空 = 不动。别的进程的窗口可能被系统拒绝（报 precondition）"),
        new InputSpec("clickThrough", "鼠标穿透", ValueKind.text, InputEditor.enumList,
            Default: Value.FromText("keep"), Options: Switches, Labels: ThroughLabels,
            Description: "开 = 鼠标点到这个窗口会落到下层窗口；留空 = 不动"),
        new InputSpec("message", "消息号", ValueKind.text,
            Default: Value.FromText("0x0010"),
            Description: "十进制或 0x 开头的十六进制；0x0010 = WM_CLOSE，0x000F = WM_PAINT"),
        new InputSpec("wParam", "wParam", ValueKind.text,
            Default: Value.FromText("0"), Description: "同样支持十进制 / 0x 十六进制"),
        new InputSpec("lParam", "lParam", ValueKind.text,
            Default: Value.FromText("0"), Description: "同样支持十进制 / 0x 十六进制"),
        new InputSpec("name", "控件名称", ValueKind.text,
            Pickers: PickerKind.variable | PickerKind.clear | PickerKind.control,
            Description: "UIA Name，精确匹配（不区分大小写）；与 AutomationId 至少填一个"),
        new InputSpec("automationId", "AutomationId", ValueKind.text,
            Pickers: PickerKind.variable | PickerKind.clear | PickerKind.control,
            Description: "UIA AutomationId，精确匹配；也可以点「选控件…」在屏幕上选"),
        new InputSpec("controlType", "控件类型", ValueKind.text,
            Pickers: PickerKind.variable | PickerKind.clear | PickerKind.control,
            Description: "可选过滤，如 Button / Edit / Text；不区分大小写；选控件时会自动填"),
        new InputSpec("action", "控件操作", ValueKind.text, InputEditor.enumList,
            Required: true, Default: Value.FromText("click"),
            Options: Actions, Labels: ActionLabels,
            Description: "对同一个控件做的不同操作；找不到一律按「未找到」失败"),
        new InputSpec("value", "要设的值", ValueKind.text,
            VisibleWhen: "action == 'setValue'",
            Description: "只在「设值」下生效"),
        new InputSpec("depth", "最大深度", ValueKind.number, InputEditor.number,
            Default: Value.FromNumber(12), Advanced: true,
            Description: "只在「条件查找」不灵、退回逐层遍历时生效：往下几层（1–12）"),
        new InputSpec("maxElements", "最多元素", ValueKind.number, InputEditor.number,
            Default: Value.FromNumber(1000), Advanced: true,
            Description: "只在退回逐层遍历时生效：单次最多看多少个控件（1–1000）"),
        new InputSpec("x", "X", ValueKind.number, InputEditor.number,
            Description: "调整大小时目标左上角 X（物理像素）；留空 = 保持当前值"),
        new InputSpec("y", "Y", ValueKind.number, InputEditor.number,
            Description: "调整大小时目标左上角 Y（物理像素）；留空 = 保持当前值"),
        new InputSpec("w", "宽", ValueKind.number, InputEditor.number,
            Description: "调整大小时目标宽度；留空 = 保持当前宽度"),
        new InputSpec("h", "高", ValueKind.number, InputEditor.number,
            Description: "调整大小时目标高度；留空 = 保持当前高度"),
    };
}
