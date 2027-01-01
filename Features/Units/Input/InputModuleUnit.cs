using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Features.Units.Screen;
using LTools.Native;

namespace LTools.Features.Units.Input;

/// <summary>
/// 输入模块（单段模块名 <c>input</c>）：鼠标、键盘按键、文本发送、等待按键、按键状态、
/// 光标位置、读取选区，以及找图 / 找字点击。
/// </summary>
public sealed class InputModuleUnit : IStepUnit
{
    private static readonly string[] Buttons = { "left", "right", "middle", "x1", "x2" };

    private static readonly IReadOnlyDictionary<string, string> ButtonLabels =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["left"] = "左键",
            ["right"] = "右键",
            ["middle"] = "中键",
            ["x1"] = "X1（后退）",
            ["x2"] = "X2（前进）",
        };

    private static readonly string[] ModifierOptions = { "ctrl", "shift", "alt", "win" };

    private static readonly IReadOnlyDictionary<string, string> ModifierLabels =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ctrl"] = "Ctrl",
            ["shift"] = "Shift",
            ["alt"] = "Alt",
            ["win"] = "Win",
        };

    private static readonly string[] SendModes = { "auto", "type", "paste" };
    private static readonly string[] MatchModes = { "contains", "exact" };
    private static readonly string[] MouseActions = { "click", "doubleClick", "rightClick", "middleClick" };

    private static readonly ActionErrorKind[] BasicFailures =
    {
        ActionErrorKind.unknown, ActionErrorKind.precondition,
    };

    private static readonly ActionErrorKind[] TimeoutFailures =
    {
        ActionErrorKind.unknown, ActionErrorKind.precondition, ActionErrorKind.timeout,
    };

    private static readonly ActionErrorKind[] ClickFailures =
    {
        ActionErrorKind.unknown, ActionErrorKind.precondition, ActionErrorKind.notFound, ActionErrorKind.timeout,
    };

    private static string Ex(string op, params (string Key, string Json)[] args)
    {
        var sb = new StringBuilder();
        sb.Append("{\"name\":\"").Append(op)
            .Append("\",\"steps\":[{\"unit\":\"input\",\"in\":{\"operation\":\"").Append(op).Append('"');
        foreach ((string key, string json) in args)
            sb.Append(",\"").Append(key).Append("\":").Append(json);
        sb.Append("}}]}");
        return sb.ToString();
    }

    private static OperationSpec Op(string key, string label, string[] inputs, string[] outputs, UnitKind kind,
        string description, ActionErrorKind[]? failures = null, bool probe = false, bool human = false,
        string[]? keywords = null, string? example = null) => new(
        key, label, inputs, outputs, kind, RequiresHuman: human,
        failures ?? BasicFailures, probe, keywords ?? new[] { label }, description, example);

    public UnitSpec Spec { get; } = new()
    {
        Key = "input",
        Name = "输入",
        Category = "键鼠与输入",
        Icon = "keyboard",
        Description = "鼠标移动 / 点击 / 拖动 / 滚轮、键盘按键、发送文本、等待按键、按键状态、光标位置、读取选区与找图 / 找字点击",
        Kind = UnitKind.action,
        DefaultOperation = "cursor",
        Operations = new[]
        {
            Op("move", "移动到", new[] { "x", "y", "gradual", "steps", "stepMs" }, new[] { "x", "y", "value" },
                UnitKind.action, "把光标移到绝对坐标 X / Y",
                example: Ex("move", ("x", "120"), ("y", "80"))),
            Op("relativeMove", "相对移动",
                new[] { "x", "y", "dx", "dy", "gradual", "steps", "stepMs" }, new[] { "x", "y", "value" },
                UnitKind.action, "按当前光标 + 位移移动",
                example: Ex("relativeMove", ("dx", "10"), ("dy", "-5"))),
            Op("click", "单击", new[] { "x", "y" }, new[] { "x", "y", "value" },
                UnitKind.action, "左键单击一次",
                example: Ex("click", ("x", "100"), ("y", "100"))),
            Op("doubleClick", "双击", new[] { "x", "y" }, new[] { "x", "y", "value" },
                UnitKind.action, "左键双击",
                example: Ex("doubleClick", ("x", "100"), ("y", "100"))),
            Op("rightClick", "右键", new[] { "x", "y" }, new[] { "x", "y", "value" },
                UnitKind.action, "右键单击",
                example: Ex("rightClick", ("x", "100"), ("y", "100"))),
            Op("middleClick", "中键单击", new[] { "x", "y" }, new[] { "x", "y", "value" },
                UnitKind.action, "中键单击",
                example: Ex("middleClick", ("x", "100"), ("y", "100"))),
            Op("wheelUp", "向上滚", new[] { "x", "y", "wheel", "wheelInterval" }, new[] { "x", "y", "value" },
                UnitKind.action, "向上滚动若干格",
                example: Ex("wheelUp", ("wheel", "3"))),
            Op("wheelDown", "向下滚", new[] { "x", "y", "wheel", "wheelInterval" }, new[] { "x", "y", "value" },
                UnitKind.action, "向下滚动若干格",
                example: Ex("wheelDown", ("wheel", "3"))),
            Op("mouseDown", "按下鼠标", new[] { "button" }, new[] { "x", "y", "value" },
                UnitKind.action, "按下鼠标按键并保持",
                example: Ex("mouseDown", ("button", "\"left\""))),
            Op("mouseUp", "抬起鼠标", new[] { "button" }, new[] { "x", "y", "value" },
                UnitKind.action, "抬起鼠标按键",
                example: Ex("mouseUp", ("button", "\"left\""))),
            Op("drag", "拖动", new[] { "x", "y", "dx", "dy", "button", "steps", "stepMs" },
                new[] { "x", "y", "value" },
                UnitKind.action, "按下、按位移移动、再抬起",
                example: Ex("drag", ("x", "100"), ("y", "100"), ("dx", "30"), ("dy", "20"))),
            Op("dragTo", "拖动到", new[] { "x", "y", "toX", "toY", "button", "steps", "stepMs" },
                new[] { "x", "y", "value" },
                UnitKind.action, "按下、拖到指定目标坐标、再抬起",
                example: Ex("dragTo", ("x", "100"), ("y", "100"), ("toX", "200"), ("toY", "180"))),

            Op("tap", "短按", new[] { "key", "mods", "holdMs", "repeat", "gapMs", "focusDelayMs", "target" },
                Array.Empty<string>(), UnitKind.action, "短按一个键或组合键，可带修饰键",
                example: Ex("tap", ("key", "\"enter\""))),
            Op("keyDown", "按下键", new[] { "key", "mods", "focusDelayMs", "target" },
                Array.Empty<string>(), UnitKind.action, "按下键盘按键并保持（可带修饰键）",
                example: Ex("keyDown", ("key", "\"ctrl\""))),
            Op("keyUp", "抬起键", new[] { "key", "mods", "focusDelayMs", "target" },
                Array.Empty<string>(), UnitKind.action, "抬起键盘按键（可带修饰键）",
                example: Ex("keyUp", ("key", "\"ctrl\""))),

            Op("waitKey", "等待按键", new[] { "keys", "swallow", "timeoutMs" }, new[] { "key", "found" },
                UnitKind.action, "等用户按一个键或组合键；留空 = 任意键，超时返回 found = false（不是失败）",
                failures: TimeoutFailures, human: true,
                keywords: new[] { "等待按键", "wait key", "等快捷键" },
                example: Ex("waitKey", ("keys", "\"esc\""), ("timeoutMs", "5000"))),
            Op("keyState", "按键状态", new[] { "key" }, new[] { "down" },
                UnitKind.pure, "读某个键当前是不是按着的；只读状态，不发送、不吞键",
                probe: true, keywords: new[] { "按键状态", "是否按下", "key state" },
                example: Ex("keyState", ("key", "\"a\""))),
            Op("cursor", "光标位置", Array.Empty<string>(), new[] { "x", "y", "value" },
                UnitKind.pure, "读取当前光标在虚拟桌面上的坐标，不移动光标",
                probe: true, keywords: new[] { "光标位置", "cursor" },
                example: Ex("cursor")),
            Op("selection", "读取选中文本", new[] { "timeoutMs" }, new[] { "text", "found" },
                UnitKind.pure,
                "读取前台应用里当前选中的文本（模拟一次复制并还原剪贴板）；没有选中时返回空文本",
                failures: TimeoutFailures, probe: false,
                keywords: new[] { "读取选中文本", "选区", "selection" },
                example: Ex("selection", ("timeoutMs", "380"))),
            Op("sendText", "发送文本", new[] { "text", "mode", "appendEnter", "focusDelayMs", "target" },
                Array.Empty<string>(), UnitKind.action,
                "把文本发送到当前焦点窗口；自动模式单行用注入、多行用粘贴，都不受输入法影响",
                example: Ex("sendText", ("text", "\"Hello from LTools\""))),
            Op("clickImage", "图片点击",
                new[]
                {
                    "image", "region", "rect", "index", "minScore", "untilFound", "timeoutMs", "intervalMs",
                    "mouseAction",
                },
                new[] { "x", "y", "score", "value" }, UnitKind.action,
                "在区域里找模板图并点击命中位置；找不到就是这一步失败",
                failures: ClickFailures,
                keywords: new[] { "图片点击", "click image", "点图" },
                example: Ex("clickImage", ("image", "\"files/button.png\""), ("region", "\"screen\""))),
            Op("clickText", "文字点击",
                new[]
                {
                    "text", "region", "rect", "index", "match", "ocrEngine", "untilFound", "timeoutMs",
                    "intervalMs", "mouseAction",
                },
                new[] { "x", "y", "value" }, UnitKind.action,
                "在区域里识别文字，点击命中的文字；找不到就是这一步失败",
                failures: ClickFailures,
                keywords: new[] { "文字点击", "click text", "点文字" },
                example: Ex("clickText", ("text", "\"确定\""), ("region", "\"foreground\""), ("match", "\"exact\""))),
        },
        Inputs = new[]
        {
            // x/y 刻意不给 Default：默认 0 会把「留空 = 当前位置」变成「移到 (0,0)」。
            new InputSpec("x", "X", ValueKind.number, InputEditor.number,
                Pickers: PickerKind.variable | PickerKind.point | PickerKind.clear,
                Description: "屏幕绝对坐标 X；相对移动 / 拖动时表示先定位到这个起点；按下 / 抬起不读坐标"),
            new InputSpec("y", "Y", ValueKind.number, InputEditor.number,
                Pickers: PickerKind.variable | PickerKind.point | PickerKind.clear,
                Description: "屏幕绝对坐标 Y；与 X 要同时填或同时留空"),
            new InputSpec("dx", "X 偏移", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(0),
                Pickers: PickerKind.variable | PickerKind.drag | PickerKind.clear,
                Description: "相对当前光标的水平位移，可为负；拖动时它是拖动的位移"),
            new InputSpec("dy", "Y 偏移", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(0),
                Pickers: PickerKind.variable | PickerKind.drag | PickerKind.clear,
                Description: "相对当前光标的垂直位移，可为负；拖动时它是拖动的位移"),
            new InputSpec("toX", "目标 X", ValueKind.number, InputEditor.number,
                Pickers: PickerKind.variable | PickerKind.point | PickerKind.drag | PickerKind.clear,
                Description: "屏幕绝对坐标 X：拖到哪儿（「拖动到」必填，与目标 Y 一起填）"),
            new InputSpec("toY", "目标 Y", ValueKind.number, InputEditor.number,
                Pickers: PickerKind.variable | PickerKind.point | PickerKind.drag | PickerKind.clear,
                Description: "屏幕绝对坐标 Y：拖到哪儿"),
            new InputSpec("button", "按键", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("left"), Options: Buttons, Labels: ButtonLabels,
                Description: "鼠标按键：左键 / 右键 / 中键 / X1 / X2"),
            new InputSpec("gradual", "逐渐移动到目标", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(false),
                Description: "把一次瞬移拆成多步小移动，让目标程序收到中间的鼠标移动（拖动 / 悬停需要）"),
            // steps / stepMs 的「gradual == true」是布尔附加条件，不能进 OptionParams，
            // 否则「移动 + 逐渐」时会被 operation 门槛判成不可见。
            new InputSpec("steps", "插值步数", ValueKind.number, InputEditor.number,
                VisibleWhen: "gradual == true || operation == 'drag' || operation == 'dragTo'",
                Default: Value.FromNumber(20), Advanced: true,
                Description: "拆成多少步；太少仍会被程序当成瞬移，太多会慢"),
            new InputSpec("stepMs", "每步间隔毫秒", ValueKind.number, InputEditor.number,
                VisibleWhen: "gradual == true || operation == 'drag' || operation == 'dragTo'",
                Default: Value.FromNumber(15), Advanced: true,
                Description: "每步之间等多久，可被停止热键中断；0 = 尽快发完",
                SpecialValues: SpecialValueList.Of(("尽快发完", "0", null))),
            new InputSpec("wheel", "滚轮格数", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(3),
                Description: "滚动多少格（= 真实滚轮拨几下）；向上 / 向前用「向上滚」、向下 / 向后用「向下滚」"),
            new InputSpec("wheelInterval", "每格间隔毫秒", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(20), Advanced: true,
                Description: "两格之间等多久（0 = 尽快发完）。滚轮按「一格一条消息」发，间隔给目标程序留出处理时间；" +
                             "某些窗口只滚一格 / 滚动被吃掉 / 走平滑滚动时，调大这个值（一般 20–60）",
                SpecialValues: SpecialValueList.Of(("尽快发完", "0", null))),
            new InputSpec("target", "目标窗口", ValueKind.text, InputEditor.text,
                Pickers: PickerKind.variable | PickerKind.window | PickerKind.clear,
                Description: "可选：窗口标题（包含匹配）。填了就先把它切到前台再输入；留空 = 当前前台",
                SpecialValues: SpecialValueList.Of(("当前前台窗口", "", null))),

            new InputSpec("key", "按键", ValueKind.text, InputEditor.key, Required: true,
                Description: "点开下拉，按分类选一个键：字母 / 数字 / 符号 / 功能键 / 编辑与导航 / 小键盘 / 修饰键 / 系统键"),
            new InputSpec("keys", "按键", ValueKind.text, InputEditor.text,
                Pickers: PickerKind.variable | PickerKind.keys | PickerKind.clear,
                Description: "等待按键：留空 = 任意键；写法同「短按」：f2 / ctrl+s / esc / enter",
                SpecialValues: SpecialValueList.Of(("任意键", "", null))),
            new InputSpec("mods", "修饰键", ValueKind.text, InputEditor.flags,
                Options: ModifierOptions, Labels: ModifierLabels,
                Description: "可多选；短按时整组包住主键，按下 / 抬起时与主键一起按下 / 抬起"),
            new InputSpec("holdMs", "按住时长毫秒", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(0), Advanced: true,
                Description: "短按时按下与抬起之间的间隔；0 = 单批发送（最快最稳）",
                SpecialValues: SpecialValueList.Of(("单批发送", "0", "最快最稳"))),
            new InputSpec("repeat", "重复次数", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(1), Advanced: true,
                Description: "只对短按有效；连按方向键这类场景用（更复杂的需求用「重复」步骤）"),
            new InputSpec("gapMs", "重复间隔毫秒", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(30), Advanced: true,
                Description: "重复短按之间的间隔；太短有些程序会漏键"),
            new InputSpec("focusDelayMs", "焦点延时毫秒", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(50), Advanced: true,
                Description: "发送前等多久，给目标窗口切到前台的时间"),
            new InputSpec("swallow", "吞掉这个键", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(true), Advanced: true,
                Description: "等待按键：勾上时目标程序收不到这个键；不勾则照常传给它"),

            new InputSpec("timeoutMs", "超时 / 等待毫秒", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(0), VisibleWhen: "untilFound == false",
                Description: "按操作解释：等待按键 0 = 一直等；点击 0 = 只找一次、-1 = 一直等到找到（最多 10 分钟）；选区是整段预算"),
            new InputSpec("intervalMs", "轮询间隔毫秒", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(300), Advanced: true,
                Description: "点击识别时两次匹配 / 识别之间隔多久（50–5000）；文字点击默认 300、图片点击默认 200"),
            new InputSpec("text", "文本", ValueKind.text, InputEditor.multiline, Required: true,
                Description: "发送文本的内容，或文字点击要识别的文字（按当前操作解释）"),
            new InputSpec("mode", "方式", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("auto"), Options: SendModes,
                Description: "发送文本：自动单行注入 / 含换行走粘贴；逐字输入受输入法影响；粘贴总走剪贴板"),
            new InputSpec("appendEnter", "末尾回车", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(false), Description: "发送文本后补一个回车"),
            new InputSpec("image", "模板图", ValueKind.text, InputEditor.image, Required: true,
                Description: "图片点击的模板图；按素材根解析相对路径"),
            new InputSpec("region", "区域", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("foreground"), Options: ScreenArgs.Regions,
                Description: "点击范围：前台窗口 / 整个屏幕 / 固定区域"),
            new InputSpec("rect", "固定区域", ValueKind.text, InputEditor.region,
                VisibleWhen: "region == 'rect'",
                Description: "region = rect 时的固定矩形"),
            new InputSpec("index", "点第几个", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(1),
                Description: "1 = 第一个（从上到下、从左到右）；同一目标出现多次时用它点第 N 个，超出命中数就是这一步失败"),
            new InputSpec("match", "匹配方式", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("contains"), Options: MatchModes,
                Description: "文字点击：包含 = 「保存」也命中「保存并关闭」；完全一致 = 只认完整的一个词"),
            new InputSpec("ocrEngine", "识别引擎", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText(OcrEngines.Default),
                Options: OcrEngines.Keys, Labels: OcrEngines.Labels,
                Description: "文字点击：跟随全局设置或固定一档 OCR 模型"),
            new InputSpec("minScore", "最低相似度", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(0.85), Advanced: true,
                Description: "图片点击：模板匹配最低相似度（0.30–0.99）"),
            new InputSpec("untilFound", "直到找到", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(false),
                Description: "勾上就一直找，直到出现并点中才继续（按停止热键结束）；不勾按等待时间"),
            new InputSpec("mouseAction", "点击方式", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("click"), Options: MouseActions,
                Description: "命中后使用哪种点击方式"),
        },
        Outputs = new[]
        {
            new OutputSpec("x", "X", ValueKind.number, "mouseX",
                Description: "鼠标操作后的光标 X，或光标 / 点击位置 X（屏幕坐标）"),
            new OutputSpec("y", "Y", ValueKind.number, "mouseY",
                Description: "鼠标操作后的光标 Y，或光标 / 点击位置 Y（屏幕坐标）"),
            new OutputSpec("value", "完整结果", ValueKind.@object,
                Description: "整步结果（点 / 命中对象），一般不需要，除非要整体传给子动作或打印调试"),
            new OutputSpec("score", "相似度", ValueKind.number, "clickScore",
                Description: "图片点击的模板匹配相似度（0–1）"),
            new OutputSpec("text", "文本", ValueKind.text, "selection",
                Description: "读取选中文本的结果；没选中时为空"),
            new OutputSpec("found", "成立", ValueKind.@bool,
                Description: "等待按键是否等到 / 选区是否有内容"),
            new OutputSpec("key", "按下的键", ValueKind.text, "key",
                Description: "等待按键：canonical 写法（ctrl+s）；超时为空"),
            new OutputSpec("down", "按着", ValueKind.@bool,
                Description: "按键状态：读的这一刻这个键是不是按着的"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string op = args.Text("operation").Trim();
        switch (op)
        {
            case "move":
            case "relativeMove":
            case "click":
            case "doubleClick":
            case "rightClick":
            case "middleClick":
            case "wheelUp":
            case "wheelDown":
            case "mouseDown":
            case "mouseUp":
            case "drag":
            case "dragTo":
                ExecuteMouse(ctx, args, op);
                return;
            case "tap":
            case "keyDown":
            case "keyUp":
                ExecuteKey(ctx, args, op);
                return;
            case "waitKey":
                ExecuteWaitKey(ctx, args);
                return;
            case "keyState":
                ExecuteKeyState(ctx, args);
                return;
            case "cursor":
                ExecuteCursor(ctx);
                return;
            case "selection":
                ExecuteSelection(ctx, args);
                return;
            case "sendText":
                ExecuteSendText(ctx, args);
                return;
            case "clickImage":
                ExecuteClickImage(ctx, args);
                return;
            case "clickText":
                ExecuteClickText(ctx, args);
                return;
            default:
                throw new ActionException($"未知输入操作：{op}");
        }
    }

    // ============ 鼠标 ============

    private static void ExecuteMouse(StepContext ctx, StepArgs args, string op)
    {
        // 一次鼠标操作整体占住注入闸：拖动的 down → 插值移动 → up 必须成段，
        // 逐渐移动的每一步也不该被别的运行插进来。
        using var gate = LTools.Core.InputGate.Enter(LTools.Core.InputKind.Mouse);

        // 可选「目标窗口」：先切到前台再动鼠标（留空 = 当前前台）。
        RunTarget.Activate(TextArg(args, "target"), null, "鼠标操作");

        // 按下 / 抬起只改按键状态，完全不碰坐标（要定位先加一步「移动」）。
        bool readsCoords = op is not ("mouseDown" or "mouseUp");
        bool hasX = readsCoords && args.Has("x") && TextArg(args, "x").Trim().Length > 0;
        bool hasY = readsCoords && args.Has("y") && TextArg(args, "y").Trim().Length > 0;

        if (hasX != hasY)
            throw new ActionException("鼠标坐标 X / Y 要同时填写或同时留空");

        int x = hasX ? (int)Math.Round(Num(args, "x")) : 0;
        int y = hasY ? (int)Math.Round(Num(args, "y")) : 0;
        int dx = (int)Math.Round(Num(args, "dx"));
        int dy = (int)Math.Round(Num(args, "dy"));
        bool hasToX = readsCoords && args.Has("toX") && TextArg(args, "toX").Trim().Length > 0;
        bool hasToY = readsCoords && args.Has("toY") && TextArg(args, "toY").Trim().Length > 0;
        int toX = hasToX ? (int)Math.Round(Num(args, "toX")) : 0;
        int toY = hasToY ? (int)Math.Round(Num(args, "toY")) : 0;
        int button = ButtonNumber(TextArg(args, "button"));
        int steps = (int)Math.Clamp(Num(args, "steps", 20), 1, 600);
        int stepMs = (int)Math.Clamp(Num(args, "stepMs", 15), 0, 1000);
        bool gradual = op is "drag" or "dragTo"
            || (op is "move" or "relativeMove" && BoolArg(args, "gradual", false));

        switch (op)
        {
            case "move":
                if (hasX) MoveTo(ctx, x, y, gradual, steps, stepMs);
                break;

            case "relativeMove":
                // x/y 是起点（瞬移定位），dx/dy 才是这一步的主位移。
                if (hasX) { MouseOps.Move(x, y); Wait(ctx, 10); }
                MoveBy(ctx, dx, dy, gradual, steps, stepMs);
                break;

            case "click":
                PreMove(ctx, hasX, x, y);
                MouseOps.Perform(MouseActionKind.click);
                break;

            case "doubleClick":
                PreMove(ctx, hasX, x, y);
                MouseOps.Perform(MouseActionKind.doubleClick);
                break;

            case "rightClick":
                PreMove(ctx, hasX, x, y);
                MouseOps.Perform(MouseActionKind.rightClick);
                break;

            case "middleClick":
                PreMove(ctx, hasX, x, y);
                MouseOps.Perform(MouseActionKind.middleClick);
                break;

            case "wheelUp":
                PreMove(ctx, hasX, x, y);
                Wheel(ctx, up: true, args);
                break;

            case "wheelDown":
                PreMove(ctx, hasX, x, y);
                Wheel(ctx, up: false, args);
                break;

            case "mouseDown":
                MouseOps.Down(button);
                break;

            case "mouseUp":
                MouseOps.Up(button);
                break;

            case "drag":
                PreMove(ctx, hasX, x, y);
                if (dx == 0 && dy == 0)
                    throw new ActionException("拖动位移 dx / dy 不能都为 0（只按住请用「按下 / 抬起」）");
                MouseOps.Down(button);
                try
                {
                    Wait(ctx, 10);
                    MoveBy(ctx, dx, dy, gradual: true, steps, stepMs);
                    Wait(ctx, 10);
                }
                finally
                {
                    MouseOps.Up(button);   // 失败 / 停止也必须抬起
                }
                break;

            case "dragTo":
                // 拖到指定坐标：起点是 x/y（留空 = 当前位置），终点是 toX/toY。
                if (!hasToX || !hasToY)
                    throw ActionErrors.Precondition("「拖动到」要填目标坐标 X / Y（两者一起填）");
                PreMove(ctx, hasX, x, y);
                if (!Win32.GetCursorPos(out var from))
                    throw new ActionException("取不到当前光标位置，无法拖动");
                if (from.X == toX && from.Y == toY)
                    throw new ActionException("目标位置与起点相同（只按住不放请用「按下 / 抬起」）");
                MouseOps.Down(button);
                try
                {
                    Wait(ctx, 10);
                    MoveTo(ctx, toX, toY, gradual: true, steps, stepMs);
                    Wait(ctx, 10);
                }
                finally
                {
                    MouseOps.Up(button);   // 失败 / 停止也必须抬起
                }
                break;
        }

        if (Win32.GetCursorPos(out var point))
        {
            ctx.SetOutput("x", Value.FromNumber(point.X));
            ctx.SetOutput("y", Value.FromNumber(point.Y));
            ctx.SetOutput("value", UnitValues.Point(point.X, point.Y));
        }
    }

    /// <summary>点击 / 滚轮 / 拖动前：先瞬移到 x/y 并让光标落定（原有语义）。</summary>
    private static void PreMove(StepContext ctx, bool hasX, int x, int y)
    {
        if (!hasX) return;
        MouseOps.Move(x, y);
        Wait(ctx, 10);
    }

    /// <summary>绝对移动：gradual 时从当前光标插值到 (x,y)，否则一次瞬移。</summary>
    private static void MoveTo(StepContext ctx, int x, int y, bool gradual, int steps, int stepMs)
    {
        if (!gradual)
        {
            MouseOps.Move(x, y);
            Wait(ctx, 10);
            return;
        }
        if (!Win32.GetCursorPos(out var from))
        {
            MouseOps.Move(x, y);
            return;
        }
        for (int i = 1; i <= steps; i++)
        {
            int px = from.X + (int)Math.Round((x - from.X) * (double)i / steps);
            int py = from.Y + (int)Math.Round((y - from.Y) * (double)i / steps);
            MouseOps.Move(px, py);
            Wait(ctx, stepMs);
        }
    }

    /// <summary>相对移动：按「当前光标 + 位移」算出目标点，走绝对定位（避开指针加速曲线）。</summary>
    private static void MoveBy(StepContext ctx, int dx, int dy, bool gradual, int steps, int stepMs)
    {
        if (dx == 0 && dy == 0) return;
        if (!Win32.GetCursorPos(out var from))
        {
            MouseOps.MoveRelative(dx, dy);
            Wait(ctx, 10);
            return;
        }

        MoveTo(ctx, from.X + dx, from.Y + dy, gradual, steps, stepMs);
    }

    private static void Wait(StepContext ctx, int ms)
    {
        if (!ctx.Wait(ms)) throw new ActionAbortedException("已停止", userCancelled: true);
    }

    /// <summary>按键英文键 → 宏回放同款的 1..5 编号（1 左 / 2 右 / 3 中 / 4 X1 / 5 X2）。</summary>
    private static int ButtonNumber(string text) => (text ?? "").Trim().ToLowerInvariant() switch
    {
        "right" => 2,
        "middle" => 3,
        "x1" => 4,
        "x2" => 5,
        _ => 1,
    };

    /// <summary>滚轮：一格一条 <c>WM_MOUSEWHEEL</c>（delta = 120），按「每格间隔」发。</summary>
    private static void Wheel(StepContext ctx, bool up, StepArgs args)
    {
        int notches = (int)Math.Clamp(Num(args, "wheel", 3), 1, 100);
        int interval = (int)Math.Clamp(Num(args, "wheelInterval", 20), 0, 1000);

        for (int i = 0; i < notches; i++)
        {
            if (i > 0 && interval > 0) Wait(ctx, interval);
            MouseOps.Perform(up ? MouseActionKind.wheelUp : MouseActionKind.wheelDown, 120);
        }
    }

    // ============ 键盘按键 ============

    private static void ExecuteKey(StepContext ctx, StepArgs args, string op)
    {
        // 一次键盘操作整体占住注入闸（按住不放 / 重复几次都算一次），并发时不会和别的运行交错。
        using var gate = LTools.Core.InputGate.Enter(LTools.Core.InputKind.Keyboard);

        string keyName = TextArg(args, "key").Trim();
        if (keyName.Length == 0) throw new ActionException("模拟按键：没有选择按键");
        if (!KeyStroke.TryResolveKey(keyName, out ushort vk))
            throw new ActionException($"模拟按键：未知按键「{keyName}」");

        var mods = ResolveModifiers(TextArg(args, "mods"));

        // 可选「目标窗口」：先切到前台再按键（留空 = 当前前台）。
        RunTarget.Activate(TextArg(args, "target"), null, "模拟按键");

        int delay = (int)Math.Clamp(Num(args, "focusDelayMs", 50), 0, 10_000);
        if (delay > 0 && !ctx.Wait(delay))
            throw new ActionAbortedException("已停止", userCancelled: true);

        if (op == "keyDown")
        {
            foreach (ushort mod in mods) { InputHelper.Down(mod); InputHoldState.KeyDown(mod); }
            InputHelper.Down(vk);
            InputHoldState.KeyDown(vk);
            return;
        }

        if (op == "keyUp")
        {
            InputHelper.Up(vk);
            InputHoldState.KeyUp(vk);
            for (int i = mods.Count - 1; i >= 0; i--)
            {
                InputHelper.Up(mods[i]);
                InputHoldState.KeyUp(mods[i]);
            }
            return;
        }

        int repeat = Math.Clamp((int)Num(args, "repeat", 1), 1, 100);
        int hold = Math.Clamp((int)Num(args, "holdMs", 0), 0, 10_000);
        int gap = Math.Clamp((int)Num(args, "gapMs", 30), 0, 10_000);

        for (int n = 0; n < repeat; n++)
        {
            if (hold <= 0)
            {
                // 单批 SendInput：修饰键与主键一起按下、逆序抬起，最稳。
                InputHelper.Combo(mods.Append(vk).ToArray());
            }
            else
            {
                foreach (ushort mod in mods) InputHelper.Down(mod);
                InputHelper.Down(vk);
                if (!ctx.Wait(hold))
                    throw new ActionAbortedException("已停止", userCancelled: true);
                InputHelper.Up(vk);
                for (int i = mods.Count - 1; i >= 0; i--) InputHelper.Up(mods[i]);
            }

            if (n + 1 < repeat && gap > 0 && !ctx.Wait(gap))
                throw new ActionAbortedException("已停止", userCancelled: true);
        }
    }

    /// <summary>修饰键多选值（<c>ctrl+shift</c>）→ VK 列表，顺序固定为 ctrl / shift / alt / win。</summary>
    private static List<ushort> ResolveModifiers(string text)
    {
        var wanted = new HashSet<string>(
            (text ?? "").Split('+', StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim())
                .Where(s => s.Length > 0),
            StringComparer.OrdinalIgnoreCase);

        var mods = new List<ushort>();
        foreach (string name in ModifierOptions)
        {
            if (!wanted.Contains(name)) continue;
            if (!KeyStroke.TryResolveKey(name, out ushort modVk))
                throw new ActionException($"模拟按键：未知修饰键「{name}」");
            mods.Add(modVk);
        }

        if (mods.Count != wanted.Count)
        {
            string unknown = string.Join(" / ", wanted.Where(w =>
                !ModifierOptions.Contains(w, StringComparer.OrdinalIgnoreCase)));
            throw new ActionException($"模拟按键：未知修饰键「{unknown}」（可用：ctrl / shift / alt / win）");
        }

        return mods;
    }

    // ============ 等待按键 / 按键状态 / 光标 / 选区 / 发送文本 ============

    private static void ExecuteWaitKey(StepContext ctx, StepArgs args)
    {
        string keys = TextArg(args, "keys").Trim();
        bool swallow = BoolArg(args, "swallow", true);
        int timeoutMs = (int)Math.Clamp(Num(args, "timeoutMs", 0), 0, 3_600_000);

        var waiter = KeyWaiter.Arm(keys, swallow);
        try
        {
            DateTime? deadline = timeoutMs > 0 ? DateTime.UtcNow.AddMilliseconds(timeoutMs) : null;
            while (!waiter.Done)
            {
                if (deadline.HasValue && DateTime.UtcNow >= deadline.Value) break;
                if (!ctx.Wait(50)) throw new ActionAbortedException("已停止", userCancelled: true);
            }
        }
        finally
        {
            KeyWaiter.Disarm(waiter);
        }

        ctx.SetOutput("key", Value.FromText(waiter.Chord));
        ctx.SetOutput("found", Value.FromBool(waiter.Done));
    }

    private static void ExecuteKeyState(StepContext ctx, StepArgs args)
    {
        string keyName = TextArg(args, "key").Trim();
        if (keyName.Length == 0) throw ActionErrors.Precondition("没有选择要查的按键");
        if (!KeyStroke.TryResolveKey(keyName, out ushort vk))
            throw ActionErrors.Precondition($"未知按键「{keyName}」");

        bool down = (Win32.GetAsyncKeyState(vk) & 0x8000) != 0;
        ctx.SetOutput("down", Value.FromBool(down));
    }

    private static void ExecuteCursor(StepContext ctx)
    {
        if (!Win32.GetCursorPos(out var point))
            throw new ActionException("读取光标位置失败");

        ctx.SetOutput("x", Value.FromNumber(point.X));
        ctx.SetOutput("y", Value.FromNumber(point.Y));
        ctx.SetOutput("value", UnitValues.Point(point.X, point.Y));
    }

    private static void ExecuteSelection(StepContext ctx, StepArgs args)
    {
        double raw = args.Written("timeoutMs")
            ? Num(args, "timeoutMs", SelectionCapture.DefaultTimeoutMs)
            : SelectionCapture.DefaultTimeoutMs;
        int timeout = (int)Math.Clamp(raw, 0, 5_000);
        string text = SelectionCapture.Capture(timeout).Text;
        ctx.SetOutput("text", Value.FromText(text));
        ctx.SetOutput("found", Value.FromBool(text.Length > 0));
    }

    private static void ExecuteSendText(StepContext ctx, StepArgs args)
    {
        // 一次「发送文本」整体占住注入闸（含剪贴板粘贴 + 等焦点），并发时不会把两段文本搅在一起。
        using var gate = LTools.Core.InputGate.Enter(LTools.Core.InputKind.Text);

        string text = TextArg(args, "text");
        if (text.Length == 0) throw new ActionException("发送文本的内容为空");

        RunTarget.Activate(TextArg(args, "target"), null, "发送文本");

        int delay = (int)Math.Clamp(Num(args, "focusDelayMs", 50), 0, 10_000);
        if (delay > 0 && !ctx.Wait(delay))
            throw new ActionAbortedException("已停止", userCancelled: true);

        string mode = TextArg(args, "mode").Trim().ToLowerInvariant();
        TextSender.Dispatch(text, mode switch
        {
            "type" => SendTextMode.type,
            "paste" => SendTextMode.paste,
            "auto" or "" => SendTextMode.auto,
            _ => throw new ActionException($"发送方式只能是 auto / type / paste（当前 {mode}）"),
        }, "发送文本");

        if (BoolArg(args, "appendEnter", false))
            InputHelper.Tap((ushort)Win32.VkReturn);
    }

    // ============ 点击图片 / 点击文字 ============

    private static void ExecuteClickImage(StepContext ctx, StepArgs args)
    {
        var result = ImageClickAction.Run(new ImageClickRequest
        {
            Name = "图片点击",
            Image = TextArg(args, "image"),
            Region = ScreenArgs.ParseRegion(TextArg(args, "region")),
            Rect = ScreenArgs.ParseRect(args),
            MinScore = Math.Clamp(Num(args, "minScore", 0.85), 0.30, 0.99),
            TimeoutMs = Timeouts.FromArgs(args),
            IntervalMs = (int)Math.Clamp(PerOpDefault(args, "intervalMs", 200), 50, 5_000),
            MouseAction = ParseMouse(TextArg(args, "mouseAction")),
            Index = (int)Math.Max(1, Math.Round(Num(args, "index", 1))),
        }, ProbeContext.Of(ctx));

        ctx.SetOutput("x", Value.FromNumber(result.X ?? 0));
        ctx.SetOutput("y", Value.FromNumber(result.Y ?? 0));
        ctx.SetOutput("score", Value.FromNumber(result.Score ?? 0));
        ctx.SetOutput("value", UnitValues.Match(
            result.X ?? 0, result.Y ?? 0, result.Score ?? 0));
    }

    private static void ExecuteClickText(StepContext ctx, StepArgs args)
    {
        string needle = TextArg(args, "text").Trim();
        if (needle.Length == 0) throw new ActionException("文字点击还没有指定要点的文字");

        string ocr = TextArg(args, "ocrEngine").Trim();
        if (ocr.Length == 0) ocr = OcrEngines.Default;

        var result = TextClickAction.Run(new TextClickRequest
        {
            Name = "文字点击",
            Text = needle,
            Region = ScreenArgs.ParseRegion(TextArg(args, "region")),
            Rect = ScreenArgs.ParseRect(args),
            OcrEngine = ocr,
            TimeoutMs = Timeouts.FromArgs(args),
            IntervalMs = (int)Math.Clamp(PerOpDefault(args, "intervalMs", 300), 50, 5_000),
            MouseAction = ParseMouse(TextArg(args, "mouseAction")),
            Index = (int)Math.Max(1, Math.Round(Num(args, "index", 1))),
            Exact = string.Equals(TextArg(args, "match").Trim(), "exact", StringComparison.OrdinalIgnoreCase),
        }, ProbeContext.Of(ctx));

        ctx.SetOutput("x", Value.FromNumber(result.X ?? 0));
        ctx.SetOutput("y", Value.FromNumber(result.Y ?? 0));
        ctx.SetOutput("value", UnitValues.Point(result.X ?? 0, result.Y ?? 0));
    }

    internal static MouseActionKind ParseMouse(string text) => (text ?? "").Trim().ToLowerInvariant() switch
    {
        "doubleClick" or "doubleclick" => MouseActionKind.doubleClick,
        "rightClick" or "rightclick" => MouseActionKind.rightClick,
        "middleClick" or "middleclick" => MouseActionKind.middleClick,
        _ => MouseActionKind.click,
    };

    // ============ 参数小工具 ============

    private static string TextArg(StepArgs args, string key)
    {
        Value? value = args.TryGet(key);
        return value == null ? "" : value.AsText();
    }

    private static bool BoolArg(StepArgs args, string key, bool fallback)
    {
        Value? value = args.TryGet(key);
        if (value == null) return fallback;
        if (value.Kind == ValueKind.text && value.AsText().Trim().Length == 0) return fallback;
        return value.AsBool();
    }

    private static double Num(StepArgs args, string key, double fallback = 0)
    {
        Value? value = args.TryGet(key);
        if (value == null || (value.Kind == ValueKind.text && value.AsText().Trim().Length == 0))
            return fallback;
        return value.AsNumber();
    }

    private static double PerOpDefault(StepArgs args, string key, double fallback) =>
        args.Written(key) ? Num(args, key, fallback) : fallback;
}
