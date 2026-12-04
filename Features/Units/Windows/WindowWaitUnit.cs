using System;
using System.Collections.Generic;
using LTools.Core.Actions;
using LTools.Native;

namespace LTools.Features.Units.Windows;

/// <summary>等待窗口要等的状态。</summary>
internal enum WindowWaitCondition
{
    /// <summary>至少有一个符合条件的窗口（默认）。</summary>
    appear,

    /// <summary>没有任何符合条件的窗口。</summary>
    gone,

    /// <summary>符合条件的窗口成为前台窗口。</summary>
    foreground,

    /// <summary>至少有一个符合条件的窗口处于最小化。</summary>
    minimized,

    /// <summary>至少有一个符合条件的窗口存在，并且不是最小化。</summary>
    restored,
}

/// <summary>
/// 等窗口进入某个状态（<c>window.wait</c>）：标题包含 / 类名 / 进程名，最多等 <c>timeoutMs</c>。
/// </summary>
/// <remarks>
/// <para>
/// 桌面自动化最常见的失败是「程序还没起来 / 对话框还没弹出来」：以前得写「查找窗口 → 如果没找到 →
/// 延迟 → 回到开头」这一套循环，还得自己计数防死循环。这一步把等待收进动作单元内部，
/// 匹配语义与「查找窗口」「窗口操作」完全一致（都走 <see cref="WindowFinder"/>）。
/// </para>
/// <para>
/// 条件覆盖 出现 / 消失 / 成为前台 / 最小化 / 恢复：出现、最小化、恢复只要**任意一个**
/// 匹配窗口满足就算到；消失要**全部**匹配窗口都没了。最小化 / 恢复按 Win32 的
/// <see cref="Win32.IsIconic"/> 判定，恢复只表示「不是最小化」，不表示在前台。
/// </para>
/// <para>
/// **超时不是失败**：到了上限还没进入目标状态就返回 <c>done = false</c>（与「查找窗口」「等待按键」同口径），
/// 后面用「如果」判断要不要报错 / 换条路走。等待走 <see cref="StepContext.Wait"/>，按停止热键立刻返回。
/// </para>
/// </remarks>
public sealed class WindowWaitUnit : IStepUnit
{
    /// <summary>
    /// 一次检查最多数几个窗口：只影响「匹配数」输出与最小化 / 恢复判定，
    /// 超出的窗口不再计入（出现 / 消失只看有没有，不受影响）。
    /// </summary>
    private const int MaxMatches = 64;

    private static readonly string[] Conditions =
    {
        "appear", "gone", "foreground", "minimized", "restored",
    };

    private static readonly Dictionary<string, string> ConditionLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["appear"] = "出现",
        ["gone"] = "消失",
        ["foreground"] = "成为前台窗口",
        ["minimized"] = "最小化",
        ["restored"] = "恢复（不是最小化）",
    };

    public UnitSpec Spec { get; } = new()
    {
        Key = "window.wait",
        Name = "等待窗口",
        Category = "窗口与程序",
        Icon = "window",
        Kind = UnitKind.pure,
        Description = "等窗口出现 / 消失 / 成为前台 / 最小化 / 恢复（标题 / 进程名 / 类名）；超时返回 done = false，不是失败",
        Inputs = new[]
        {
            new InputSpec("condition", "等待条件", ValueKind.text, InputEditor.enumList,
                Required: true, Default: Value.FromText("appear"),
                Options: Conditions, Labels: ConditionLabels,
                Description: "出现 / 最小化 / 恢复：任意一个匹配窗口满足就算到；消失：匹配窗口全部消失；成为前台：前台窗口本身要匹配"),
            new InputSpec("title", "标题包含", ValueKind.text,
                Pickers: PickerKind.variable | PickerKind.window | PickerKind.clear),
            new InputSpec("exe", "进程名", ValueKind.text,
                Pickers: PickerKind.variable | PickerKind.process | PickerKind.clear,
                Description: "如 notepad 或 notepad.exe；与标题 / 类名同时填时都要满足"),
            new InputSpec("class", "类名", ValueKind.text,
                Pickers: PickerKind.variable | PickerKind.windowClass | PickerKind.clear),
            new InputSpec("includeHidden", "包含隐藏窗口", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(false), Advanced: true,
                Description: "默认只找可见窗口；要找隐藏的后台 / 托盘窗口时勾上（标题 / 进程名 / 类名至少填一个）"),
            new InputSpec("timeoutMs", "最多等", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(10_000),
                Description: "最多等多久（毫秒）：0 = 只查一次；-1 = 一直等到条件成立（按停止热键结束）；最多 10 分钟",
                SpecialValues: SpecialValueList.Of(
                    ("只查一次", "0", null),
                    ("一直等", "-1", "按停止热键结束"))),
            new InputSpec("intervalMs", "检查间隔", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(250), Advanced: true,
                Description: "多久查一次（毫秒），最短 20"),
        },
        Outputs = new[]
        {
            new OutputSpec("found", "有窗口", ValueKind.@bool, "windowFound",
                Description: "此刻有没有匹配的窗口"),
            new OutputSpec("done", "等到了", ValueKind.@bool, "windowDone",
                Description: "有没有等到你要的状态：超时那一轮写的是「还没等到」"),
            new OutputSpec("title", "标题", ValueKind.text, "windowTitle",
                Description: "最上面那个匹配窗口的标题；没有窗口时为空"),
            new OutputSpec("exe", "进程名", ValueKind.text, "windowExe",
                Description: "最上面那个匹配窗口的进程名（如 chrome.exe）；没有窗口时为空"),
            new OutputSpec("handle", "句柄", ValueKind.number, Description: "最上面那个匹配窗口的句柄；没有窗口时为 0"),
            new OutputSpec("foreground", "在前台", ValueKind.@bool,
                Description: "当前前台窗口本身是不是匹配的窗口"),
            new OutputSpec("minimized", "有最小化", ValueKind.@bool,
                Description: "匹配窗口里有没有最小化的"),
            new OutputSpec("count", "匹配数", ValueKind.number,
                Description: $"这次检查匹配到几个窗口（最多数到 {MaxMatches} 个）"),
            new OutputSpec("elapsed", "等了多久", ValueKind.number, "waitElapsed",
                Description: "从开始等到条件成立（或超时）的毫秒数"),
            new OutputSpec("value", "完整结果", ValueKind.@object, Description: "整步结果（含以上各项），一般不需要，除非要整体传给子动作或打印调试"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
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
        int timeout = Timeouts.Normalize(args.Number("timeoutMs"));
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

    /// <summary>把界面上的英文键翻成条件；空值按「出现」处理（手写 JSON 没填时）。</summary>
    internal static WindowWaitCondition ParseCondition(string? text) => (text ?? "").Trim().ToLowerInvariant() switch
    {
        "" or "appear" => WindowWaitCondition.appear,
        "gone" => WindowWaitCondition.gone,
        "foreground" => WindowWaitCondition.foreground,
        "minimized" => WindowWaitCondition.minimized,
        "restored" => WindowWaitCondition.restored,
        _ => throw ActionErrors.Precondition($"未知等待条件：{text}"),
    };

    /// <summary>这一次检查算不算「等到了」（纯函数，自检直接断言）。</summary>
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
}
