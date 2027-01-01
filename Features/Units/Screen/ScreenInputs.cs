using System.Collections.Generic;
using LTools.Core.Actions;

namespace LTools.Features.Units.Screen;

/// <summary>屏幕模块（<c>screen</c>）的共享参数；每个操作只在自己列出的参数下可见。</summary>
internal static class ScreenInputs
{
    private static readonly string[] Modes = { "interactive", "foreground", "screen", "rect" };

    private static readonly string[] Sources = { "image", "foreground", "screen", "rect" };

    private static readonly string[] MatchModes = { "contains", "exact" };

    private static readonly string[] Orders = { "natural", "score" };

    private static readonly string[] Detects = { "auto", "lines", "cluster" };

    private static readonly string[] Formats = { "tsv", "markdown", "html", "csv", "json" };

    public static IReadOnlyList<InputSpec> All() => new[]
    {
        new InputSpec("mode", "取图方式", ValueKind.text, InputEditor.enumList,
            Required: true, Default: Value.FromText("interactive"), Options: Modes,
            Description: "交互框选（默认）/ 前台窗口 / 整个屏幕 / 固定区域"),
        new InputSpec("rect", "固定区域", ValueKind.text, InputEditor.region,
            VisibleWhen: "mode == 'rect' || source == 'rect' || region == 'rect'",
            Description: "x,y,w,h（物理像素）；选「固定区域」时框选一下"),
        new InputSpec("title", "标题包含", ValueKind.text,
            Pickers: PickerKind.variable | PickerKind.window | PickerKind.clear,
            Description: "按包含匹配；留空 = 不按标题过滤，三个条件都留空会失败"),
        new InputSpec("exe", "进程名", ValueKind.text,
            Pickers: PickerKind.variable | PickerKind.process | PickerKind.clear,
            Description: "如 notepad 或 notepad.exe；留空 = 不按进程名过滤"),
        new InputSpec("class", "类名", ValueKind.text,
            Pickers: PickerKind.variable | PickerKind.windowClass | PickerKind.clear,
            Description: "留空 = 不按类名过滤"),
        new InputSpec("target", "保存到", ValueKind.text, InputEditor.file,
            Description: "留空 = cache/screenshots（下次运行开始清空）；一律存成 png，没写 .png 时自动补上"),
        new InputSpec("delayMs", "截图前等待毫秒", ValueKind.number, InputEditor.number,
            Default: Value.FromNumber(0), Advanced: true,
            Description: "刚显示 / 刚切换内容的窗口给 100–300；留空 = 不等"),
        new InputSpec("color", "颜色", ValueKind.text, Required: true,
            Pickers: PickerKind.variable | PickerKind.color | PickerKind.clear,
            Description: "支持 #RRGGBB 与 RRGGBB；8 位十六进制也可以，透明通道不参与比较"),
        new InputSpec("tolerance", "容差", ValueKind.number, InputEditor.number,
            Default: Value.FromNumber(0), Advanced: true,
            Description: "找颜色默认 0（完全一致）；等区域变化默认 24。0–255，三个通道差值都不超过它才算"),
        new InputSpec("x", "X", ValueKind.number, InputEditor.number,
            Pickers: PickerKind.variable | PickerKind.point | PickerKind.clear,
            Description: "找颜色：区域左上角 X；取像素颜色：要读的像素 X（物理像素）"),
        new InputSpec("y", "Y", ValueKind.number, InputEditor.number,
            Pickers: PickerKind.variable | PickerKind.point | PickerKind.clear,
            Description: "找颜色：区域左上角 Y；取像素颜色：要读的像素 Y（物理像素）"),
        new InputSpec("width", "区域宽", ValueKind.number, InputEditor.number,
            Description: "找颜色的区域宽（物理像素）；超出屏幕的部分按裁剪处理"),
        new InputSpec("height", "区域高", ValueKind.number, InputEditor.number,
            Description: "找颜色的区域高（物理像素）；超出屏幕的部分按裁剪处理"),
        new InputSpec("step", "采样步长", ValueKind.number, InputEditor.number,
            Default: Value.FromNumber(1), Advanced: true,
            Description: "每隔几个像素采一次（1–64）；越大越快，count 也按采样点计"),
        new InputSpec("image", "图片 / 模板图", Editor: InputEditor.image, Required: true,
            VisibleWhen: "source == 'image'",
            Description: "找图的模板图，或识字 / 表格要识别的图片；可传截图步骤的输出或文件路径"),
        new InputSpec("source", "图片来源", ValueKind.text, InputEditor.enumList,
            Default: Value.FromText("image"), Options: Sources,
            Description: "识字 / 表格：图片（默认）/ 前台窗口 / 整个屏幕 / 固定区域"),
        new InputSpec("region", "区域", ValueKind.text, InputEditor.enumList,
            Default: Value.FromText("foreground"), Options: ScreenArgs.Regions,
            Description: "在哪儿找 / 盯哪块；框选模板图只取图、不改这里（要收窄范围点右侧 ▾ →「屏幕区域…」）"),
        new InputSpec("all", "找全部", ValueKind.@bool, InputEditor.boolean,
            Default: Value.FromBool(false),
            Description: "勾上就把所有命中都列进 list（默认只返回最上面 / 相似度最高的那个）"),
        new InputSpec("limit", "最多几个", ValueKind.number, InputEditor.number,
            Default: Value.FromNumber(50), Advanced: true, VisibleWhen: "all == true",
            Description: "找全部时最多收集几个（1–200）；纯色区域也不会刷出成百上千个"),
        new InputSpec("order", "命中顺序", ValueKind.text, InputEditor.enumList,
            Default: Value.FromText("natural"), VisibleWhen: "all == true",
            Options: Orders,
            Description: "找图找全部时：natural = 从上到下、从左到右；score = 相似度从高到低"),
        new InputSpec("minScore", "最低相似度", ValueKind.number, InputEditor.number,
            Default: Value.FromNumber(0.85), Advanced: true,
            Description: "找图：0–1，越高越严格；找不到时可降到 0.7 左右再试"),
        new InputSpec("text", "要找的文字", ValueKind.text, Required: true,
            Description: "找文字要匹配的内容"),
        new InputSpec("match", "匹配方式", ValueKind.text, InputEditor.enumList,
            Default: Value.FromText("contains"), Options: MatchModes,
            Description: "包含 = 「保存」也命中「保存并关闭」；完全一致 = 只认完整的一个词（「保存 (Ctrl+S)」仍算）"),
        new InputSpec("engine", "识别引擎", ValueKind.text, InputEditor.enumList,
            Default: Value.FromText(OcrEngines.Default),
            Options: OcrEngines.Keys, Labels: OcrEngines.Labels,
            Description: "跟随全局设置 = 用「设置 → 通用 → 截图 Pro · 文字识别」里选的模型档；也可以在这一步固定一档"),
        new InputSpec("gone", "等它消失", ValueKind.@bool, InputEditor.boolean,
            Default: Value.FromBool(false),
            Description: "勾上就等目标从屏幕上消失（比如等加载图标不见）；不勾就等它出现。勾了它「找全部」不生效"),
        new InputSpec("untilFound", "一直等", ValueKind.@bool, InputEditor.boolean,
            Default: Value.FromBool(false),
            Description: "勾上就一直等，直到条件成立才继续（按停止热键结束）；不勾按下面的等待时间"),
        new InputSpec("timeoutMs", "最多等待毫秒", ValueKind.number, InputEditor.number,
            VisibleWhen: "untilFound == false",
            Description: "找图 / 找字默认 0（只查一次）；等区域变化默认 10000。-1 = 一直等到条件成立（按停止热键结束）；最多 10 分钟",
            SpecialValues: SpecialValueList.Of(
                ("只查一次", "0", null),
                ("一直等", "-1", "按停止热键结束"))),
        new InputSpec("intervalMs", "轮询间隔毫秒", ValueKind.number, InputEditor.number,
            Advanced: true,
            Description: "等待期间每隔多久再试一次：找图默认 200，找字 / 等区域变化默认 300（50–5000）"),
        new InputSpec("hint", "提示文字", ValueKind.text, InputEditor.text,
            Description: "取点遮罩上给人看的一句话（如「点一下要定位的按钮」）；留空用默认提示"),
        new InputSpec("index", "第几块", ValueKind.number, InputEditor.number,
            Description: "从 1 起；留空 = 全部显示器，填了只回那一块（越界会失败）"),
        new InputSpec("detect", "识别方式", ValueKind.text, InputEditor.enumList,
            Default: Value.FromText("auto"), Options: Detects,
            Description: "自动 = 有表格线就按线、没有就按文字位置聚类；只认线框 = 找不到线就算没表格；只按文字位置 = 不看线"),
        new InputSpec("format", "文本格式", ValueKind.text, InputEditor.enumList,
            Default: Value.FromText("tsv"), Options: Formats,
            Description: "决定「表格文本」输出：TSV 贴进 Excel 直接分列，CSV 会做转义"),
        new InputSpec("threshold", "变化超过百分之几", ValueKind.number, InputEditor.number,
            Default: Value.FromNumber(1),
            Description: "区域里超过这个比例的像素变了才算「变化」（0 = 任何一点变化就算，噪声也会触发；整块内容换掉大约是 100）",
            SpecialValues: SpecialValueList.Of(("任何一点变化", "0", "噪声也会触发"))),
    };
}
