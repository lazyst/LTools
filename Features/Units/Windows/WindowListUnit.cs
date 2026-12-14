using LTools.Core.Actions;
using LTools.Features;

namespace LTools.Features.Units.Windows;

/// <summary>列出顶层窗口（z 序）：句柄 / 标题 / 进程名，可过滤、可限量。</summary>
/// <remarks>
/// 与 MCP 的 <c>ltools_windows_list</c> 共用 <see cref="WindowLister"/> 这一份枚举实现。
/// 列表只负责「看一眼有什么、挑一个」，按条件找**一个**窗口仍然只有 <c>window.find</c>。
/// 一条都没枚举到不算失败：<c>found=false</c>、<c>count=0</c>，与 <c>window.find</c> 同口径。
/// </remarks>
public sealed class ListWindowsUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "window.list",
        Name = "窗口列表",
        Category = "窗口与程序",
        Icon = "list",
        Description = "列顶层窗口（z 序，最上面在前）：句柄 / 标题 / 进程名 / 类名 / 矩形；可按标题 / 进程名 / 类名过滤并限量",
        Kind = UnitKind.pure,
        Inputs = new[]
        {
            new InputSpec("title", "标题包含", ValueKind.text,
                Pickers: PickerKind.variable | PickerKind.window | PickerKind.clear,
                Description: "标题里包含这段文字（不区分大小写）；留空 = 不按标题过滤"),
            new InputSpec("exe", "进程名", ValueKind.text,
                Pickers: PickerKind.variable | PickerKind.process | PickerKind.clear,
                Description: "进程名里包含这段文字（notepad 也能命中 notepad.exe）；留空 = 不按进程过滤"),
            new InputSpec("class", "类名", ValueKind.text,
                Pickers: PickerKind.variable | PickerKind.windowClass | PickerKind.clear,
                Description: "类名里包含这段文字（不区分大小写）；留空 = 不按类名过滤"),
            new InputSpec("includeHidden", "含隐藏窗口", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(false),
                Description: "勾上 = 连隐藏窗口一起列；桌面 / 任务栏这类壳窗口与 DWM 隐身窗口始终不算"),
            new InputSpec("limit", "最多条数", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(WindowLister.DefaultLimit),
                Description: "1–500；默认 50，按 z 序从上往下取"),
        },
        Outputs = new[]
        {
            new OutputSpec("count", "条数", ValueKind.number, "windowCount", Description: "实际列出的窗口数"),
            new OutputSpec("found", "有窗口", ValueKind.@bool, "windowFound", Description: "是否列出至少一个窗口（一条都没有 = false，这一步不失败）"),
            new OutputSpec("handles", "句柄列表", ValueKind.list, "windowHandles", Description: "与 titles / exes 一一对应，可直接给「窗口样式」的句柄"),
            new OutputSpec("titles", "标题列表", ValueKind.list, "windowTitles", Description: "与 handles 一一对应"),
            new OutputSpec("exes", "进程名列表", ValueKind.list, "windowExes", Description: "与 handles 一一对应"),
            new OutputSpec("list", "窗口列表", ValueKind.@object, "windowList",
                Description: "对象：{ text, count, items: [{ handle, title, exe, class, pid, foreground, minimized, x, y, w, h }] }；" +
                             "items 按 z 序（最上面在前）"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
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
}
