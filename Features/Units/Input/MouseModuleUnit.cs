using System;
using System.Collections.Generic;
using System.Text;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Native;
using static LTools.Features.Units.Input.InputArgs;

namespace LTools.Features.Units.Input;

/// <summary>鼠标模块（单段模块名 <c>mouse</c>）：移动 / 点击 / 拖动 / 滚轮与光标位置。</summary>
public sealed class MouseModuleUnit : IStepUnit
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

    private static readonly ActionErrorKind[] BasicFailures =
    {
        ActionErrorKind.unknown, ActionErrorKind.precondition,
    };

    private static string Ex(string op, params (string Key, string Json)[] args)
    {
        var sb = new StringBuilder();
        sb.Append("{\"name\":\"").Append(op)
            .Append("\",\"steps\":[{\"unit\":\"mouse\",\"in\":{\"operation\":\"").Append(op).Append('"');
        foreach ((string key, string json) in args)
            sb.Append(",\"").Append(key).Append("\":").Append(json);
        sb.Append("}}]}");
        return sb.ToString();
    }

    private static OperationSpec Op(string key, string label, string[] inputs, string[] outputs, UnitKind kind,
        string description, bool probe = false, string[]? keywords = null, string? example = null) => new(
        key, label, inputs, outputs, kind, RequiresHuman: false,
        BasicFailures, probe, keywords ?? new[] { label }, description, example);

    public UnitSpec Spec { get; } = new()
    {
        Key = "mouse",
        Name = "鼠标",
        Category = "键鼠与输入",
        Icon = "mouse",
        Description = "鼠标移动 / 点击 / 拖动 / 滚轮与光标位置查询",
        Kind = UnitKind.action,
        DefaultOperation = "click",
        Operations = new[]
        {
            Op("click", "单击", new[] { "x", "y", "target" }, new[] { "x", "y", "value" },
                UnitKind.action, "左键单击一次",
                example: Ex("click", ("x", "100"), ("y", "100"))),
            Op("cursor", "光标位置", Array.Empty<string>(), new[] { "x", "y", "value" },
                UnitKind.pure, "读取当前光标在虚拟桌面上的坐标，不移动光标",
                probe: true, keywords: new[] { "光标位置", "cursor" },
                example: Ex("cursor")),
            Op("move", "移动到", new[] { "x", "y", "gradual", "steps", "stepMs", "target" },
                new[] { "x", "y", "value" }, UnitKind.action, "把光标移到绝对坐标 X / Y",
                example: Ex("move", ("x", "120"), ("y", "80"))),
            Op("relativeMove", "相对移动",
                new[] { "x", "y", "dx", "dy", "gradual", "steps", "stepMs", "target" },
                new[] { "x", "y", "value" }, UnitKind.action, "按当前光标 + 位移移动",
                example: Ex("relativeMove", ("dx", "10"), ("dy", "-5"))),
            Op("doubleClick", "双击", new[] { "x", "y", "target" }, new[] { "x", "y", "value" },
                UnitKind.action, "左键双击",
                example: Ex("doubleClick", ("x", "100"), ("y", "100"))),
            Op("rightClick", "右键", new[] { "x", "y", "target" }, new[] { "x", "y", "value" },
                UnitKind.action, "右键单击",
                example: Ex("rightClick", ("x", "100"), ("y", "100"))),
            Op("middleClick", "中键单击", new[] { "x", "y", "target" }, new[] { "x", "y", "value" },
                UnitKind.action, "中键单击",
                example: Ex("middleClick", ("x", "100"), ("y", "100"))),
            Op("wheelUp", "向上滚", new[] { "x", "y", "wheel", "wheelInterval", "target" },
                new[] { "x", "y", "value" }, UnitKind.action, "向上滚动若干格",
                example: Ex("wheelUp", ("wheel", "3"))),
            Op("wheelDown", "向下滚", new[] { "x", "y", "wheel", "wheelInterval", "target" },
                new[] { "x", "y", "value" }, UnitKind.action, "向下滚动若干格",
                example: Ex("wheelDown", ("wheel", "3"))),
            Op("mouseDown", "按下鼠标", new[] { "button", "target" }, new[] { "x", "y", "value" },
                UnitKind.action, "按下鼠标按键并保持",
                example: Ex("mouseDown", ("button", "\"left\""))),
            Op("mouseUp", "抬起鼠标", new[] { "button", "target" }, new[] { "x", "y", "value" },
                UnitKind.action, "抬起鼠标按键",
                example: Ex("mouseUp", ("button", "\"left\""))),
            Op("drag", "拖动", new[] { "x", "y", "dx", "dy", "button", "steps", "stepMs", "target" },
                new[] { "x", "y", "value" }, UnitKind.action, "按下、按位移移动、再抬起",
                example: Ex("drag", ("x", "100"), ("y", "100"), ("dx", "30"), ("dy", "20"))),
            Op("dragTo", "拖动到",
                new[] { "x", "y", "toX", "toY", "button", "steps", "stepMs", "target" },
                new[] { "x", "y", "value" }, UnitKind.action, "按下、拖到指定目标坐标、再抬起",
                example: Ex("dragTo", ("x", "100"), ("y", "100"), ("toX", "200"), ("toY", "180"))),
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
        },
        Outputs = new[]
        {
            new OutputSpec("x", "X", ValueKind.number, "mouseX",
                Description: "鼠标操作后的光标 X，或光标位置 X（屏幕坐标）"),
            new OutputSpec("y", "Y", ValueKind.number, "mouseY",
                Description: "鼠标操作后的光标 Y，或光标位置 Y（屏幕坐标）"),
            new OutputSpec("value", "完整结果", ValueKind.@object,
                Description: "整步结果（坐标点），一般不需要，除非要整体传给子动作或打印调试"),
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
            case "cursor":
                ExecuteCursor(ctx);
                return;
            default:
                throw new ActionException($"未知鼠标操作：{op}");
        }
    }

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

    private static void ExecuteCursor(StepContext ctx)
    {
        if (!Win32.GetCursorPos(out var point))
            throw new ActionException("读取光标位置失败");

        ctx.SetOutput("x", Value.FromNumber(point.X));
        ctx.SetOutput("y", Value.FromNumber(point.Y));
        ctx.SetOutput("value", UnitValues.Point(point.X, point.Y));
    }
}
