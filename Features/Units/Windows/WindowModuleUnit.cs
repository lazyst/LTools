using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Linq;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Conditions;
using FlaUI.Core.Definitions;
using FlaUI.Core.Patterns;
using FlaUI.UIA3;
using LTools.Core.Actions;
using LTools.Core.Ai;
using LTools.Features;
using LTools.Native;

namespace LTools.Features.Units.Windows;

/// <summary>
/// 窗口与控件模块（<c>window</c>）：查找 / 列表 / 等待 / 前台、窗口操作、样式、消息、UIA 控件操作。
/// </summary>
public sealed partial class WindowModuleUnit : IStepUnit
{
    private const int MaxDepth = 12;
    private const int MaxElements = 1000;
    private const int MaxChildren = 200;
    private const int MaxWindows = 4;
    private const int MaxMatches = 64;

    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(4);

    private static readonly ActionErrorKind[] FindFailures =
    {
        ActionErrorKind.unknown, ActionErrorKind.notFound, ActionErrorKind.precondition,
    };

    private static readonly ActionErrorKind[] ListFailures =
    {
        ActionErrorKind.unknown, ActionErrorKind.precondition,
    };

    private static readonly ActionErrorKind[] WaitFailures =
    {
        ActionErrorKind.unknown, ActionErrorKind.notFound, ActionErrorKind.timeout, ActionErrorKind.precondition,
    };

    private static readonly ActionErrorKind[] MessageFailures =
    {
        ActionErrorKind.unknown, ActionErrorKind.notFound, ActionErrorKind.precondition,
    };

    private static readonly ActionErrorKind[] MessageSendFailures =
    {
        ActionErrorKind.unknown, ActionErrorKind.notFound, ActionErrorKind.timeout, ActionErrorKind.precondition,
    };

    private static readonly ActionErrorKind[] UiaFailures =
    {
        ActionErrorKind.unknown, ActionErrorKind.notFound, ActionErrorKind.timeout, ActionErrorKind.precondition,
    };

    private static OperationSpec Op(string key, string label, string[] inputs, string[] outputs,
        UnitKind kind, bool probeable, ActionErrorKind[] failures, string description, string example,
        params string[] keywords) => new(
        key, label, inputs, outputs, kind, RequiresHuman: false, failures, probeable,
        keywords.Length > 0 ? keywords : new[] { label, key }, description, example);

    public UnitSpec Spec { get; } = new()
    {
        Key = "window",
        Name = "窗口",
        Category = "窗口与程序",
        Icon = "window",
        Description = "查找 / 列表 / 等待 / 前台窗口，切换前台 / 最大化 / 最小化 / 还原 / 调整大小 / 居中，" +
                      "设置置顶 / 透明度 / 鼠标穿透，发送窗口消息，按名称 / AutomationId 操作 UIA 控件",
        Kind = UnitKind.action,
        DefaultOperation = "find",
        Operations = new[]
        {
            Op("find", "查找窗口", new[] { "title", "exe", "class" },
                new[] { "title", "exe", "found", "active", "handle", "x", "y", "width", "height", "value" },
                UnitKind.pure, true, FindFailures,
                "按标题包含 + 进程名 + 类名（AND）命中一个可见窗口，返回标题 / 进程名 / 句柄 / 是否前台 / 可见边界；找不到时 found = false，不失败",
                "{\"name\":\"查找记事本\",\"steps\":[{\"unit\":\"window\",\"in\":{\"operation\":\"find\",\"title\":\"记事本\"}}]}",
                "查找窗口", "find", "找窗口", "window find"),
            Op("list", "窗口列表", new[] { "title", "exe", "class", "includeHidden", "limit" },
                new[] { "count", "found", "handles", "titles", "exes", "list" },
                UnitKind.pure, true, ListFailures,
                "列顶层窗口（z 序，最上面在前）：句柄 / 标题 / 进程名 / 类名 / 矩形；可按标题 / 进程名 / 类名过滤并限量，一条都没有 = found false，不失败",
                "{\"name\":\"列记事本窗口\",\"steps\":[{\"unit\":\"window\",\"in\":{\"operation\":\"list\",\"exe\":\"notepad\",\"limit\":10}}]}",
                "窗口列表", "list", "列窗口", "list windows"),
            Op("wait", "等待窗口", new[] { "condition", "title", "exe", "class", "includeHidden", "timeoutMs", "intervalMs" },
                new[] { "found", "done", "title", "exe", "handle", "foreground", "minimized", "count", "elapsed", "value" },
                UnitKind.pure, false, WaitFailures,
                "等窗口出现 / 消失 / 成为前台 / 最小化 / 恢复（标题 / 进程名 / 类名）；超时返回 done = false，不是失败",
                "{\"name\":\"等记事本出现\",\"steps\":[{\"unit\":\"window\",\"in\":{\"operation\":\"wait\",\"condition\":\"appear\",\"title\":\"记事本\",\"timeoutMs\":5000}}]}",
                "等待窗口", "wait", "等窗口", "wait window"),
            Op("foreground", "前台窗口", Array.Empty<string>(),
                new[] { "title", "exe", "handle", "found", "value" },
                UnitKind.pure, true, FindFailures,
                "读取当前前台窗口的标题、进程名与句柄",
                "{\"name\":\"读前台窗口\",\"steps\":[{\"unit\":\"window\",\"in\":{\"operation\":\"foreground\"}}]}",
                "前台窗口", "foreground", "当前窗口"),
            Op("activate", "切换到前台", new[] { "title", "exe", "class" },
                new[] { "x", "y", "w", "h", "value" },
                UnitKind.action, false, FindFailures,
                "把匹配的窗口切到前台（最小化的先还原）；系统前台锁拒绝时失败，返回操作后真实矩形",
                "{\"name\":\"激活记事本\",\"steps\":[{\"unit\":\"window\",\"in\":{\"operation\":\"activate\",\"title\":\"记事本\"}}]}",
                "切到前台", "activate", "激活窗口"),
            Op("maximize", "最大化", new[] { "title", "exe", "class" },
                new[] { "x", "y", "w", "h", "value" },
                UnitKind.action, false, FindFailures,
                "把匹配的窗口最大化；读回确认已最大化，没达到就失败",
                "{\"name\":\"最大化记事本\",\"steps\":[{\"unit\":\"window\",\"in\":{\"operation\":\"maximize\",\"title\":\"记事本\"}}]}",
                "最大化窗口", "maximize"),
            Op("minimize", "最小化", new[] { "title", "exe", "class" },
                new[] { "x", "y", "w", "h", "value" },
                UnitKind.action, false, FindFailures,
                "把匹配的窗口最小化；读回确认已最小化，没达到就失败",
                "{\"name\":\"最小化记事本\",\"steps\":[{\"unit\":\"window\",\"in\":{\"operation\":\"minimize\",\"title\":\"记事本\"}}]}",
                "最小化窗口", "minimize"),
            Op("restore", "还原", new[] { "title", "exe", "class" },
                new[] { "x", "y", "w", "h", "value" },
                UnitKind.action, false, FindFailures,
                "把最大化或最小化的窗口还原；读回确认已还原，没达到就失败",
                "{\"name\":\"还原记事本\",\"steps\":[{\"unit\":\"window\",\"in\":{\"operation\":\"restore\",\"title\":\"记事本\"}}]}",
                "还原窗口", "restore"),
            Op("resize", "调整大小", new[] { "title", "exe", "class", "x", "y", "w", "h" },
                new[] { "x", "y", "w", "h", "value" },
                UnitKind.action, false, FindFailures,
                "把窗口调整到指定位置与大小（物理像素）；只填一部分时没填的保持当前值，四项全空是 precondition，返回实际矩形",
                "{\"name\":\"调整记事本大小\",\"steps\":[{\"unit\":\"window\",\"in\":{\"operation\":\"resize\",\"title\":\"记事本\",\"x\":100,\"y\":100,\"w\":800,\"h\":600}}]}",
                "调整窗口大小", "resize", "改尺寸"),
            Op("center", "居中到工作区", new[] { "title", "exe", "class" },
                new[] { "x", "y", "w", "h", "value" },
                UnitKind.action, false, FindFailures,
                "把窗口居中到它所在显示器的工作区（任务栏不算，支持负坐标显示器），返回实际矩形",
                "{\"name\":\"居中记事本\",\"steps\":[{\"unit\":\"window\",\"in\":{\"operation\":\"center\",\"title\":\"记事本\"}}]}",
                "居中窗口", "center"),
            Op("style", "窗口样式", new[] { "handle", "title", "exe", "class", "topmost", "opacity", "clickThrough" },
                new[] { "topmost", "opacity", "clickThrough", "handle", "title" },
                UnitKind.action, false, FindFailures,
                "置顶 / 透明度 / 鼠标穿透：各项留空即不动，输出读回的真实状态；系统拒绝时这一步失败",
                "{\"name\":\"把记事本置顶并半透明\",\"steps\":[{\"unit\":\"window\",\"in\":{\"operation\":\"style\",\"title\":\"记事本\",\"topmost\":\"on\",\"opacity\":60}}]}",
                "窗口样式", "style", "置顶", "透明度", "鼠标穿透", "topmost", "clickThrough"),
            Op("messageSend", "发消息并等返回", new[] { "title", "exe", "class", "message", "wParam", "lParam", "timeoutMs" },
                new[] { "sent", "result", "title", "hwnd" },
                UnitKind.action, false, MessageSendFailures,
                "用 SendMessageTimeout 向窗口发 Windows 消息并等待返回值；目标无响应时按 timeout 失败，不卡死",
                "{\"name\":\"向记事本发消息\",\"steps\":[{\"unit\":\"window\",\"in\":{\"operation\":\"messageSend\",\"title\":\"记事本\",\"message\":\"0x0010\"}}]}",
                "窗口消息", "messageSend", "send", "发消息"),
            Op("messagePost", "投递消息（不等）", new[] { "title", "exe", "class", "message", "wParam", "lParam" },
                new[] { "sent", "result", "title", "hwnd" },
                UnitKind.action, false, MessageFailures,
                "用 PostMessage 向窗口投递 Windows 消息，发完就返回，目标卡死也不影响流程",
                "{\"name\":\"向记事本投递消息\",\"steps\":[{\"unit\":\"window\",\"in\":{\"operation\":\"messagePost\",\"title\":\"记事本\",\"message\":\"0x000F\"}}]}",
                "窗口消息", "messagePost", "post", "投递消息"),
            Op("messageClose", "关闭窗口（WM_CLOSE）", new[] { "title", "exe", "class" },
                new[] { "sent", "result", "title", "hwnd" },
                UnitKind.action, false, MessageFailures,
                "用 PostMessage 向窗口发 WM_CLOSE，让程序走正常关闭流程",
                "{\"name\":\"关闭记事本\",\"steps\":[{\"unit\":\"window\",\"in\":{\"operation\":\"messageClose\",\"title\":\"记事本\"}}]}",
                "关闭窗口", "messageClose", "close", "WM_CLOSE"),
            Op("uia", "控件操作",
                new[] { "title", "exe", "class", "name", "automationId", "controlType", "action", "value",
                    "timeoutMs", "intervalMs", "depth", "maxElements" },
                new[] { "found", "text", "name", "automationId", "controlType", "x", "y", "bounds", "count" },
                UnitKind.action, false, UiaFailures,
                "按名称 / AutomationId 找 UIA 控件并点击 / 读文本 / 设值 / 设焦点；找不到按「未找到」失败，定位条件可用「▾ 来源 → 选控件…」点选",
                "{\"name\":\"点击确定\",\"steps\":[{\"unit\":\"window\",\"in\":{\"operation\":\"uia\",\"name\":\"确定\",\"action\":\"click\",\"timeoutMs\":8000}}]}",
                "控件操作", "uia", "UIA", "控件", "点击控件", "读文本", "设值"),
        },
        Inputs = WindowInputs.All(),
        Outputs = new[]
        {
            new OutputSpec("title", "标题", ValueKind.text, "windowTitle", Description: "实际命中的窗口标题"),
            new OutputSpec("exe", "进程名", ValueKind.text, "windowExe", Description: "实际命中的窗口进程名"),
            new OutputSpec("found", "找到", ValueKind.@bool, "windowFound", Description: "是否找到 / 存在；超时或没有匹配时为 false"),
            new OutputSpec("active", "在前台", ValueKind.@bool, Description: "找到的窗口是否在前台"),
            new OutputSpec("handle", "句柄", ValueKind.number, Description: "窗口句柄"),
            new OutputSpec("x", "X", ValueKind.number, "windowX", Description: "窗口可见边界左上角 / 控件中心 / 操作后左上角 X（物理像素）"),
            new OutputSpec("y", "Y", ValueKind.number, "windowY", Description: "窗口可见边界左上角 / 控件中心 / 操作后左上角 Y（物理像素）"),
            new OutputSpec("width", "宽", ValueKind.number, "windowW", Description: "窗口可见边界宽度"),
            new OutputSpec("height", "高", ValueKind.number, "windowH", Description: "窗口可见边界高度"),
            new OutputSpec("w", "宽", ValueKind.number, "windowRectW", Description: "操作后的窗口宽度"),
            new OutputSpec("h", "高", ValueKind.number, "windowRectH", Description: "操作后的窗口高度"),
            new OutputSpec("value", "完整结果", ValueKind.@object,
                Description: "整步结果（含以上各项），一般不需要，除非要整体传给子动作或打印调试"),
            new OutputSpec("count", "数量", ValueKind.number, Description: "列出的窗口数 / 这次检查匹配的窗口数 / 遍历过的控件数"),
            new OutputSpec("handles", "句柄列表", ValueKind.list, "windowHandles", Description: "与 titles / exes 一一对应"),
            new OutputSpec("titles", "标题列表", ValueKind.list, "windowTitles", Description: "与 handles 一一对应"),
            new OutputSpec("exes", "进程名列表", ValueKind.list, "windowExes", Description: "与 handles 一一对应"),
            new OutputSpec("list", "窗口列表", ValueKind.@object, "windowList",
                Description: "对象：{ text, count, items: [{ handle, title, exe, class, pid, foreground, minimized, x, y, w, h }] }；items 按 z 序"),
            new OutputSpec("done", "等到了", ValueKind.@bool, "windowDone", Description: "等待类操作是否达成目标状态；超时那一轮是 false"),
            new OutputSpec("foreground", "在前台", ValueKind.@bool, Description: "当前前台窗口本身是不是匹配的窗口"),
            new OutputSpec("minimized", "有最小化", ValueKind.@bool, Description: "匹配窗口里有没有最小化的"),
            new OutputSpec("elapsed", "等了多久", ValueKind.number, "waitElapsed", Description: "从开始等到条件成立（或超时）的毫秒数"),
            new OutputSpec("topmost", "置顶状态", ValueKind.@bool, "topmost", Description: "操作后从窗口扩展样式读回的 WS_EX_TOPMOST"),
            new OutputSpec("opacity", "透明度", ValueKind.number, "opacity", Description: "读回的实际透明度 0–100"),
            new OutputSpec("clickThrough", "鼠标穿透", ValueKind.@bool, "clickThrough", Description: "操作后读回的 WS_EX_TRANSPARENT"),
            new OutputSpec("sent", "已发出", ValueKind.@bool, Description: "消息是否成功交给目标窗口"),
            new OutputSpec("result", "返回值", ValueKind.number, Description: "SendMessage 的返回值；投递 / 关闭为 0"),
            new OutputSpec("hwnd", "窗口句柄", ValueKind.number, Description: "命中的窗口句柄（排查时有用）"),
            new OutputSpec("text", "控件文本", ValueKind.text, "uiaText", Description: "控件名称；「读文本」时优先给 ValuePattern 的值"),
            new OutputSpec("name", "控件名称", ValueKind.text, Description: "UIA Name"),
            new OutputSpec("automationId", "AutomationId", ValueKind.text, Description: "UIA AutomationId"),
            new OutputSpec("controlType", "控件类型", ValueKind.text, Description: "如 Button / Edit / Text"),
            new OutputSpec("bounds", "矩形", ValueKind.@object, Description: "left / top / width / height（对象）"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string raw = args.Text("operation").Trim();
        string op = Spec.Operation(raw)?.Key ?? raw;
        switch (op)
        {
            case "find": ExecuteFind(ctx, args); break;
            case "list": ExecuteList(ctx, args); break;
            case "wait": ExecuteWait(ctx, args); break;
            case "foreground": ExecuteForeground(ctx, args); break;
            case "activate": ExecuteOperate(ctx, args, WindowActionKind.activate); break;
            case "maximize": ExecuteOperate(ctx, args, WindowActionKind.maximize); break;
            case "minimize": ExecuteOperate(ctx, args, WindowActionKind.minimize); break;
            case "restore": ExecuteOperate(ctx, args, WindowActionKind.restore); break;
            case "resize": ExecuteOperate(ctx, args, WindowActionKind.resize); break;
            case "center": ExecuteOperate(ctx, args, WindowActionKind.center); break;
            case "style": ExecuteStyle(ctx, args); break;
            case "messageSend": ExecuteMessage(ctx, args, MessageMode.Send); break;
            case "messagePost": ExecuteMessage(ctx, args, MessageMode.Post); break;
            case "messageClose": ExecuteMessage(ctx, args, MessageMode.Close); break;
            case "uia": ExecuteUia(ctx, args); break;
            default: throw new ActionException($"未知窗口操作：{raw}");
        }
    }

    // ============ 查找 / 列表 / 前台 ============

    private static void ExecuteFind(StepContext ctx, StepArgs args)
    {
        string title = args.Text("title").Trim();
        string exe = args.Text("exe").Trim();
        string cls = args.Text("class").Trim();
        if (title.Length == 0 && exe.Length == 0 && cls.Length == 0)
            throw new ActionException("查找窗口至少要填「标题包含」「进程名」「类名」之一");

        var query = new WindowQuery(title, cls, exe);
        IntPtr hwnd = WindowFinder.Find(query, out string matched);
        bool found = hwnd != IntPtr.Zero;
        bool active = found && hwnd == Win32.GetForegroundWindow();

        int x = 0, y = 0, w = 0, h = 0;
        if (found) (x, y, w, h) = WindowFinder.GetVisibleBounds(hwnd);

        ctx.SetOutput("title", Value.FromText(matched));
        ctx.SetOutput("exe", Value.FromText(found ? WindowFinder.GetProcessName(hwnd) : ""));
        ctx.SetOutput("found", Value.FromBool(found));
        ctx.SetOutput("active", Value.FromBool(active));
        ctx.SetOutput("handle", Value.FromNumber(hwnd.ToInt64()));
        ctx.SetOutput("x", Value.FromNumber(x));
        ctx.SetOutput("y", Value.FromNumber(y));
        ctx.SetOutput("width", Value.FromNumber(w));
        ctx.SetOutput("height", Value.FromNumber(h));
        ctx.SetOutput("value", UnitValues.Window(matched, found, active, hwnd.ToInt64()));
    }

    private static void ExecuteList(StepContext ctx, StepArgs args)
    {
        var filter = new WindowListFilter(
            Title: args.Text("title"),
            Exe: args.Text("exe"),
            Class: args.Text("class"),
            IncludeHidden: args.Bool("includeHidden"));

        int limit = WindowLister.ClampLimit((int)Math.Round(args.Number("limit")), WindowLister.DefaultLimit);
        var rows = WindowLister.List(filter, limit);

        ctx.SetOutput("count", Value.FromNumber(rows.Count));
        ctx.SetOutput("found", Value.FromBool(rows.Count > 0));
        ctx.SetOutput("handles", Value.FromList(rows.Select(row => Value.FromNumber(row.Handle))));
        ctx.SetOutput("titles", Value.FromList(rows.Select(row => Value.FromText(row.Title))));
        ctx.SetOutput("exes", Value.FromList(rows.Select(row => Value.FromText(row.Exe))));
        ctx.SetOutput("list", Value.Object(
            ("text", Value.FromText("")),
            ("count", Value.FromNumber(rows.Count)),
            ("items", Value.FromList(rows.Select(Row)))));
    }

    private static Value Row(WindowEntry entry) => Value.Object(
        ("text", Value.FromText(entry.Title)),
        ("handle", Value.FromNumber(entry.Handle)),
        ("title", Value.FromText(entry.Title)),
        ("exe", Value.FromText(entry.Exe)),
        ("class", Value.FromText(entry.Class)),
        ("pid", Value.FromNumber(entry.Pid)),
        ("foreground", Value.FromBool(entry.Foreground)),
        ("minimized", Value.FromBool(entry.Minimized)),
        ("x", Value.FromNumber(entry.X)),
        ("y", Value.FromNumber(entry.Y)),
        ("w", Value.FromNumber(entry.W)),
        ("h", Value.FromNumber(entry.H)));

    private static void ExecuteForeground(StepContext ctx, StepArgs args)
    {
        IntPtr hwnd = Win32.GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
        {
            ctx.SetOutput("title", Value.FromText(""));
            ctx.SetOutput("exe", Value.FromText(""));
            ctx.SetOutput("handle", Value.FromNumber(0));
            ctx.SetOutput("found", Value.FromBool(false));
            ctx.SetOutput("value", UnitValues.Window("", false, false));
            return;
        }

        string title = WindowFinder.GetText(hwnd);
        string exe = "";
        try
        {
            Win32.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid != 0)
            {
                using var process = Process.GetProcessById((int)pid);
                exe = process.ProcessName + ".exe";
            }
        }
        catch
        {
            // 进程可能刚退出 / 权限不足：标题仍然有用。
        }

        ctx.SetOutput("title", Value.FromText(title));
        ctx.SetOutput("exe", Value.FromText(exe));
        ctx.SetOutput("handle", Value.FromNumber(hwnd.ToInt64()));
        ctx.SetOutput("found", Value.FromBool(true));
        ctx.SetOutput("value", UnitValues.Window(title, true, true, hwnd.ToInt64()));
    }

    // ============ 等待 ============

    internal enum WindowWaitCondition
    {
        appear,
        gone,
        foreground,
        minimized,
        restored,
    }

    private static void ExecuteWait(StepContext ctx, StepArgs args)
    {
        string title = args.Text("title").Trim();
        string exe = args.Text("exe").Trim();
        string cls = args.Text("class").Trim();
        if (title.Length == 0 && exe.Length == 0 && cls.Length == 0)
            throw ActionErrors.Precondition("等待窗口至少要填「标题包含」「进程名」「类名」之一");

        WindowWaitCondition condition = ParseCondition(args.Text("condition"));
        var query = new WindowQuery(title, cls, exe,
            args.Has("includeHidden") && args.Bool("includeHidden"));

        long started = Environment.TickCount64;
        int timeout = Timeouts.Normalize(HasText(args, "timeoutMs") ? NumberValue(args, "timeoutMs") : 10_000);
        long limit = Timeouts.Loop(timeout);
        int interval = (int)Math.Clamp(args.Number("intervalMs"), 20, 60_000);

        while (true)
        {
            ctx.EnterIteration();

            List<IntPtr> matches = WindowFinder.FindAll(query, MaxMatches);
            bool found = matches.Count > 0;
            IntPtr first = found ? matches[0] : IntPtr.Zero;

            bool anyMinimized = false;
            bool anyRestored = false;
            foreach (IntPtr hwnd in matches)
            {
                if (Win32.IsIconic(hwnd)) anyMinimized = true;
                else anyRestored = true;
            }

            IntPtr foregroundWindow = Win32.GetForegroundWindow();
            bool foreground = foregroundWindow != IntPtr.Zero
                && WindowFinder.Matches(foregroundWindow, query, out string _);
            bool firstActive = found && first == foregroundWindow;
            bool done = Satisfied(condition, matches.Count, foreground, anyMinimized, anyRestored);

            long elapsed = Environment.TickCount64 - started;
            long handle = found ? first.ToInt64() : 0;
            string matchedTitle = found ? WindowFinder.GetText(first) : "";
            string matchedExe = found ? WindowFinder.GetProcessName(first) : "";

            // 每轮都写输出：超时那一轮写的是「还没等到」，配「失败继续」和「如果」都能直接看。
            ctx.SetOutput("found", Value.FromBool(found));
            ctx.SetOutput("done", Value.FromBool(done));
            ctx.SetOutput("title", Value.FromText(matchedTitle));
            ctx.SetOutput("exe", Value.FromText(matchedExe));
            ctx.SetOutput("handle", Value.FromNumber(handle));
            ctx.SetOutput("foreground", Value.FromBool(foreground));
            ctx.SetOutput("minimized", Value.FromBool(anyMinimized));
            ctx.SetOutput("count", Value.FromNumber(matches.Count));
            ctx.SetOutput("elapsed", Value.FromNumber(elapsed));
            ctx.SetOutput("value", UnitValues.Window(matchedTitle, found, firstActive, handle));

            if (done) return;

            // 超时只是 done = false，不抛错：要不要当失败由调用方用「如果」决定。
            if (elapsed >= limit) return;

            int slice = (int)Math.Min(interval, Math.Max(1, limit - elapsed));
            if (!ctx.Wait(slice))
                throw new ActionAbortedException("已停止", userCancelled: true);
        }
    }

    internal static WindowWaitCondition ParseCondition(string? text) => (text ?? "").Trim().ToLowerInvariant() switch
    {
        "" or "appear" => WindowWaitCondition.appear,
        "gone" => WindowWaitCondition.gone,
        "foreground" => WindowWaitCondition.foreground,
        "minimized" => WindowWaitCondition.minimized,
        "restored" => WindowWaitCondition.restored,
        _ => throw ActionErrors.Precondition($"未知等待条件：{text}"),
    };

    internal static bool Satisfied(WindowWaitCondition condition, int matches, bool foreground,
        bool anyMinimized, bool anyRestored) => condition switch
    {
        WindowWaitCondition.appear => matches > 0,
        WindowWaitCondition.gone => matches == 0,
        WindowWaitCondition.foreground => foreground,
        WindowWaitCondition.minimized => anyMinimized,
        WindowWaitCondition.restored => anyRestored,
        _ => false,
    };

    // ============ 窗口操作 ============

    private static void ExecuteOperate(StepContext ctx, StepArgs args, WindowActionKind kind)
    {
        string title = args.Text("title").Trim();
        string exe = args.Text("exe").Trim();
        string cls = args.Text("class").Trim();
        if (title.Length == 0 && exe.Length == 0 && cls.Length == 0)
            throw new ActionException("窗口操作至少要填「标题包含」「进程名」「类名」之一");

        int?[]? rect = null;
        if (kind == WindowActionKind.resize)
        {
            // 四个都可选：没填的保持当前值（WindowAction 先读当前矩形再算）。
            rect = new[]
            {
                OptionalNumber.Of(args, "x"),
                OptionalNumber.Of(args, "y"),
                OptionalNumber.Of(args, "w"),
                OptionalNumber.Of(args, "h"),
            };
        }

        var result = WindowAction.Run(new WindowActionRequest
        {
            Name = "窗口操作",
            Title = title,
            Class = cls,
            Exe = exe,
            Op = kind,
            Rect = rect,
        });
        ctx.SetOutput("x", Value.FromNumber(result.X ?? 0));
        ctx.SetOutput("y", Value.FromNumber(result.Y ?? 0));
        ctx.SetOutput("w", Value.FromNumber(result.W ?? 0));
        ctx.SetOutput("h", Value.FromNumber(result.H ?? 0));
        ctx.SetOutput("value", UnitValues.Region(
            result.X ?? 0, result.Y ?? 0, result.W ?? 0, result.H ?? 0));
    }

    // ============ 样式 ============

    private static void ExecuteStyle(StepContext ctx, StepArgs args)
    {
        WindowStylePlan plan = WindowStyle.Plan(
            args.Text("topmost"),
            OptionalNumber.Of(args, "opacity"),
            args.Text("clickThrough"));

        WindowStyleTarget target = WindowStyleTargets.Resolve(
            OptionalNumber.Of(args, "handle") ?? 0,
            args.Text("title"), args.Text("exe"), args.Text("class"));

        IntPtr hwnd;
        if (target.HasHandle)
        {
            hwnd = new IntPtr(target.Handle);
            if (!Win32.IsWindow(hwnd))
                throw ActionErrors.NotFound($"句柄不是窗口：{target.Handle}（窗口可能已经关闭）");
        }
        else
        {
            hwnd = WindowFinder.Find(target.Query, out _);
            if (hwnd == IntPtr.Zero)
                throw ActionErrors.NotFound($"找不到窗口：{WindowFinder.Describe(target.Query)}");
        }

        WindowStyleResult result = WindowStyle.Apply(hwnd, plan, WindowStyle.System);
        if (!result.Ok) throw ActionErrors.Precondition(result.Error!);

        ctx.SetOutput("topmost", Value.FromBool(result.State.Topmost));
        ctx.SetOutput("opacity", Value.FromNumber(result.State.Opacity));
        ctx.SetOutput("clickThrough", Value.FromBool(result.State.ClickThrough));
        ctx.SetOutput("handle", Value.FromNumber(hwnd.ToInt64()));
        ctx.SetOutput("title", Value.FromText(WindowFinder.GetText(hwnd)));
    }

    // ============ 消息 ============

    private enum MessageMode
    {
        Send,
        Post,
        Close,
    }

    private static void ExecuteMessage(StepContext ctx, StepArgs args, MessageMode mode)
    {
        string title = args.Text("title").Trim();
        string className = args.Text("class").Trim();
        string exe = args.Text("exe").Trim();
        if (title.Length == 0 && className.Length == 0 && exe.Length == 0)
            throw new ActionException("窗口标题和类名至少要填一个");

        IntPtr hwnd = WindowFinder.Find(new WindowQuery(title, className, exe), out string matched);
        if (hwnd == IntPtr.Zero)
            throw ActionErrors.NotFound($"没找到窗口：{WindowFinder.Describe(title, className)}");

        bool sent;
        long result = 0;

        switch (mode)
        {
            case MessageMode.Close:
                sent = Win32.PostMessage(hwnd, Win32.WmClose, IntPtr.Zero, IntPtr.Zero);
                break;

            case MessageMode.Post:
                sent = Win32.PostMessage(hwnd, Message(args, "message"),
                    new IntPtr(Number(args, "wParam")), new IntPtr(Number(args, "lParam")));
                break;

            case MessageMode.Send:
            {
                double rawTimeout = HasText(args, "timeoutMs") ? NumberValue(args, "timeoutMs") : 1000;
                uint timeout = (uint)Math.Clamp(rawTimeout, 100, 60_000);
                IntPtr ok = Win32.SendMessageTimeout(hwnd, Message(args, "message"),
                    new IntPtr(Number(args, "wParam")), new IntPtr(Number(args, "lParam")),
                    Win32.SmtoAbortIfHung, timeout, out IntPtr returned);

                if (ok == IntPtr.Zero)
                    throw ActionErrors.Timeout($"窗口「{matched}」{timeout} ms 内没有响应");

                sent = true;
                result = returned.ToInt64();
                break;
            }

            default:
                throw new ActionException($"未知方式：{mode}");
        }

        if (!sent) throw new ActionException($"消息没能发给窗口「{matched}」");

        ctx.SetOutput("sent", Value.FromBool(true));
        ctx.SetOutput("result", Value.FromNumber(result));
        ctx.SetOutput("title", Value.FromText(matched));
        ctx.SetOutput("hwnd", Value.FromNumber(hwnd.ToInt64()));
    }

    private static uint Message(StepArgs args, string key) => (uint)Number(args, key);

    /// <summary>解析消息号 / 参数：允许 <c>0x</c> 十六进制与十进制，负数按无符号回绕（-1 → 0xFFFFFFFF）。</summary>
    private static long Number(StepArgs args, string key)
    {
        string text = args.Text(key).Trim();
        if (text.Length == 0) return 0;

        bool negative = text.StartsWith('-');
        if (negative) text = text[1..];

        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            if (!long.TryParse(text[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out long hex))
                throw new ActionException($"{key} 不是合法的十六进制：{text}");
            return negative ? -hex : hex;
        }

        if (!long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long value))
            throw new ActionException($"{key} 不是数字：{text}");
        return value;
    }

    // ============ UIA 控件 ============

    private static void ExecuteUia(StepContext ctx, StepArgs args)
    {
        string title = args.Text("title").Trim();
        string exe = args.Text("exe").Trim();
        string className = args.Text("class").Trim();
        string name = args.Text("name").Trim();
        string id = args.Text("automationId").Trim();
        string controlType = args.Text("controlType").Trim();
        if (name.Length == 0 && id.Length == 0)
            throw ActionErrors.Precondition("「控件名称」和「AutomationId」至少填一个");

        string action = args.Text("action").Trim().ToLowerInvariant();
        int timeout = Timeouts.Normalize(HasText(args, "timeoutMs") ? NumberValue(args, "timeoutMs") : 0);
        long limit = Timeouts.Loop(timeout);
        int interval = (int)Math.Clamp(args.Number("intervalMs"), 50, 5_000);
        int depth = (int)Math.Clamp(args.Number("depth"), 1, MaxDepth);
        int maxElements = (int)Math.Clamp(args.Number("maxElements"), 1, MaxElements);

        long started = Environment.TickCount64;
        AutomationElement? element = null;
        int visited = 0;

        while (true)
        {
            ctx.EnterIteration();

            // 同一个程序可能开了多个同类窗口：按 z 序挨个试，别只认最上面那个
            var scanned = 0;
            foreach (IntPtr hwnd in ResolveWindows(title, exe, className))
            {
                element = Find(AiUia.Uia, hwnd, name, id, controlType, depth, maxElements, out int count);
                scanned += count;
                if (element != null) break;
            }

            visited = scanned;
            if (element != null) break;

            long elapsed = Environment.TickCount64 - started;
            if (elapsed >= limit)
                throw ActionErrors.NotFound(
                    $"没找到控件（名称「{name}」/ AutomationId「{id}」）" +
                    $"{(className.Length > 0 ? $"，窗口类名「{className}」" : "")}：" +
                    $"看过 {visited} 个控件" +
                    $"（退回逐层遍历时受「最大深度 {depth} / 最多元素 {maxElements}」限制，不够就调大）" +
                    Timeouts.DescribeWait(timeout));

            int slice = (int)Math.Min(interval, Math.Max(1, limit - elapsed));
            if (!ctx.Wait(slice)) throw new ActionAbortedException("已停止", userCancelled: true);
        }

        Rectangle bounds = Safe(() => element.Properties.BoundingRectangle.ValueOrDefault, Rectangle.Empty);
        string foundName = Safe(() => element.Properties.Name.ValueOrDefault ?? "", "");
        string foundId = Safe(() => element.Properties.AutomationId.ValueOrDefault ?? "", "");
        string foundType = Safe(() => element.Properties.ControlType.ValueOrDefault.ToString(), "");
        int cx = bounds.X + bounds.Width / 2;
        int cy = bounds.Y + bounds.Height / 2;
        string text = foundName;

        switch (action)
        {
            case "click":
            case "doubleclick":
            case "rightclick":
                MouseOps.Move(cx, cy);
                MouseOps.Perform(action switch
                {
                    "doubleclick" => MouseActionKind.doubleClick,
                    "rightclick" => MouseActionKind.rightClick,
                    _ => MouseActionKind.click,
                });
                break;

            case "focus":
                element.Focus();
                break;

            case "gettext":
            {
                IValuePattern? pattern = Safe(
                    () => element.Patterns.Value.PatternOrDefault, (IValuePattern?)null);
                if (pattern != null)
                    text = Safe(() => pattern.Value.ValueOrDefault ?? foundName, foundName);
                break;
            }

            case "setvalue":
            {
                IValuePattern? pattern = Safe(
                    () => element.Patterns.Value.PatternOrDefault, (IValuePattern?)null);
                if (pattern == null)
                    throw ActionErrors.Precondition(
                        "这个控件不支持「设值」（没有 ValuePattern）；改用「单击」+「发送文本」");
                if (Safe(() => pattern.IsReadOnly.ValueOrDefault, false))
                    throw ActionErrors.Precondition("这个控件是只读的，设不了值");
                pattern.SetValue(args.Text("value"));
                break;
            }

            default:
                throw ActionErrors.Precondition($"未知操作：{action}");
        }

        ctx.SetOutput("found", Value.FromBool(true));
        ctx.SetOutput("text", Value.FromText(text));
        ctx.SetOutput("name", Value.FromText(foundName));
        ctx.SetOutput("automationId", Value.FromText(foundId));
        ctx.SetOutput("controlType", Value.FromText(foundType));
        ctx.SetOutput("x", Value.FromNumber(cx));
        ctx.SetOutput("y", Value.FromNumber(cy));
        ctx.SetOutput("bounds", Value.Object(
            ("left", Value.FromNumber(bounds.X)),
            ("top", Value.FromNumber(bounds.Y)),
            ("width", Value.FromNumber(bounds.Width)),
            ("height", Value.FromNumber(bounds.Height))));
        ctx.SetOutput("count", Value.FromNumber(visited));
    }

    private static List<IntPtr> ResolveWindows(string title, string exe, string className)
    {
        if (title.Length > 0 || exe.Length > 0 || className.Length > 0)
        {
            List<IntPtr> found = WindowFinder.FindAll(new WindowQuery(title, className, exe), MaxWindows);
            if (found.Count > 0) return found;

            // 按进程找不到就是找不到：退回前台会点到另一个窗口里去。
            if (exe.Length > 0)
                throw ActionErrors.NotFound($"按进程「{exe}」没找到窗口");
        }

        return new List<IntPtr>(1) { Win32.GetForegroundWindow() };
    }

    private static AutomationElement? Find(UIA3Automation uia, IntPtr hwnd, string name, string id,
        string controlType, int depth, int limit, out int visited)
    {
        visited = 0;
        AutomationElement? root = Safe(() => uia.FromHandle(hwnd), (AutomationElement?)null);
        if (root == null) return null;

        AutomationElement? hit = FindByCondition(uia, root, name, id, controlType, out int scanned);
        visited += scanned;
        if (hit != null) return hit;

        var queue = new Queue<(AutomationElement Element, int Level)>();
        queue.Enqueue((root, 0));
        var watch = Stopwatch.StartNew();

        while (queue.Count > 0 && visited < limit && watch.Elapsed < Budget)
        {
            var (element, level) = queue.Dequeue();
            visited++;
            if (Matches(element, name, id, controlType)) return element;
            if (level >= depth) continue;

            int seen = 0;
            foreach (AutomationElement child in Children(element))
            {
                if (++seen > MaxChildren) break;
                queue.Enqueue((child, level + 1));
            }
        }

        return null;
    }

    private static AutomationElement? FindByCondition(UIA3Automation uia, AutomationElement root,
        string name, string id, string controlType, out int scanned)
    {
        scanned = 0;

        AutomationElement[] found;
        try
        {
            found = root.FindAllDescendants(BuildCondition(uia, name, id, controlType));
        }
        catch
        {
            return null;   // provider 不支持按 Descendants 查：交给 BFS 兜底
        }

        scanned = found.Length;
        foreach (AutomationElement element in found)
            if (Matches(element, name, id, controlType)) return element;

        return null;
    }

    private static ConditionBase BuildCondition(UIA3Automation uia, string name, string id, string controlType)
    {
        ConditionFactory factory = uia.ConditionFactory;

        // provider 按原样比：先把参数的首尾空白去掉，否则「 确定 」在条件里永远匹配不到
        name = name.Trim();
        id = id.Trim();
        controlType = controlType.Trim();

        ConditionBase condition = name.Length > 0
            ? id.Length > 0
                ? factory.ByName(name).And(factory.ByAutomationId(id))
                : factory.ByName(name)
            : factory.ByAutomationId(id);

        // 类型是可选过滤：认不出的写法（含 Custom 兜底值）不进条件，交给 Matches 判
        if (controlType.Length > 0
            && Enum.TryParse(controlType, ignoreCase: true, out ControlType type)
            && type != ControlType.Custom)
            condition = condition.And(factory.ByControlType(type));

        return condition;
    }

    private static bool Matches(AutomationElement element, string name, string id, string controlType)
    {
        bool keyed = false;
        if (name.Length > 0)
        {
            keyed = true;
            if (!SameText(Safe(() => element.Properties.Name.ValueOrDefault, ""), name)) return false;
        }
        if (id.Length > 0)
        {
            keyed = true;
            if (!SameText(Safe(() => element.Properties.AutomationId.ValueOrDefault, ""), id)) return false;
        }
        if (controlType.Length > 0 &&
            !SameText(Safe(() => element.Properties.ControlType.ValueOrDefault.ToString(), ""), controlType))
            return false;
        return keyed;
    }

    private static bool SameText(string? left, string? right) =>
        string.Equals(Normalize(left), Normalize(right), StringComparison.OrdinalIgnoreCase);

    private static string Normalize(string? text) =>
        (text ?? "").Trim().Replace("\r", " ").Replace("\n", " ");

    private static AutomationElement[] Children(AutomationElement element)
    {
        try { return element.FindAllChildren(); }
        catch { return Array.Empty<AutomationElement>(); }
    }

    private static T Safe<T>(Func<T> read, T fallback)
    {
        try { return read(); } catch { return fallback; }
    }

    // ============ 小工具 ============

    private static bool HasText(StepArgs args, string key)
    {
        if (!args.Written(key)) return false;
        Value? value = args.TryGet(key);
        return value != null && value.AsText().Trim().Length > 0;
    }

    private static double NumberValue(StepArgs args, string key)
    {
        Value? value = args.TryGet(key);
        if (value == null) return 0;
        string text = value.AsText().Trim();
        if (text.Length == 0) return 0;
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
            return parsed;
        return value.AsNumber();
    }
}

/// <summary>可选数字参数：没填 / 填空都算「不动」，与「填 0」区分开（0 是一个真实的目标值）。</summary>
internal static class OptionalNumber
{
    public static int? Of(StepArgs args, string key)
    {
        if (!args.Has(key)) return null;

        Value? value = args.TryGet(key);
        if (value == null || value.AsText().Trim().Length == 0) return null;

        return (int)Math.Round(value.AsNumber(), MidpointRounding.AwayFromZero);
    }
}
