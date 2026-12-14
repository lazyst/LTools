using System.Collections.Generic;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Native;

namespace LTools.Features.Units.Windows;

/// <summary>窗口样式：置顶 / 透明度 / 鼠标穿透，三项各自可「不动」，输出读回的真实状态。</summary>
/// <remarks>
/// 目标窗口先认句柄（<c>window.find</c> / <c>window.list</c> 的输出），没有句柄再按标题 / 进程名 /
/// 类名包含匹配——与既有窗口单元同一套。别的进程的窗口被系统拒绝时（UIPI / 分层窗口约束 / UWP）
/// 报 <c>precondition</c> 并写清原因，不静默成功。
/// </remarks>
public sealed class StyleWindowUnit : IStepUnit
{
    private static readonly string[] Switches = { "keep", "on", "off" };

    private static readonly Dictionary<string, string> PinLabels = new(StringComparer.Ordinal)
    {
        ["keep"] = "不动",
        ["on"] = "置顶",
        ["off"] = "取消置顶",
    };

    private static readonly Dictionary<string, string> ThroughLabels = new(StringComparer.Ordinal)
    {
        ["keep"] = "不动",
        ["on"] = "开（鼠标透到下层）",
        ["off"] = "关",
    };

    public UnitSpec Spec { get; } = new()
    {
        Key = "window.style",
        Name = "窗口样式",
        Category = "窗口与程序",
        Icon = "pin",
        Description = "置顶 / 透明度 / 鼠标穿透：各项留空即不动，输出读回的真实状态；系统拒绝时这一步失败",
        Kind = UnitKind.action,
        Inputs = new[]
        {
            new InputSpec("handle", "句柄", ValueKind.number, InputEditor.number,
                Description: "来自「查找窗口」「窗口列表」；填了就不按标题 / 进程名 / 类名找"),
            new InputSpec("title", "标题包含", ValueKind.text,
                Pickers: PickerKind.variable | PickerKind.window | PickerKind.clear,
                Description: "没填句柄时用；三个条件都留空会失败"),
            new InputSpec("exe", "进程名", ValueKind.text,
                Pickers: PickerKind.variable | PickerKind.process | PickerKind.clear,
                Description: "如 notepad 或 notepad.exe；与标题 / 类名同时填时都要满足"),
            new InputSpec("class", "类名", ValueKind.text,
                Pickers: PickerKind.variable | PickerKind.windowClass | PickerKind.clear,
                Description: "没填句柄时用；类名按相等比较"),
            new InputSpec("topmost", "置顶", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("keep"), Options: Switches, Labels: PinLabels,
                Description: "不动 / 置顶 / 取消置顶"),
            new InputSpec("opacity", "透明度", ValueKind.number, InputEditor.number,
                Description: "0–100，100 = 不透明；留空 = 不动。别的进程的窗口可能被系统拒绝（报 precondition）"),
            new InputSpec("clickThrough", "鼠标穿透", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("keep"), Options: Switches, Labels: ThroughLabels,
                Description: "开 = 鼠标点到这个窗口会落到下层窗口；留空 = 不动"),
        },
        Outputs = new[]
        {
            new OutputSpec("topmost", "置顶状态", ValueKind.@bool, "topmost",
                Description: "操作后从窗口扩展样式读回的 WS_EX_TOPMOST"),
            new OutputSpec("opacity", "透明度", ValueKind.number, "opacity",
                Description: "读回的实际透明度 0–100（不是分层 alpha 窗口时是 100）"),
            new OutputSpec("clickThrough", "鼠标穿透", ValueKind.@bool, "clickThrough",
                Description: "操作后读回的 WS_EX_TRANSPARENT"),
            new OutputSpec("handle", "句柄", ValueKind.number, Description: "实际操作的窗口句柄"),
            new OutputSpec("title", "标题", ValueKind.text, Description: "实际操作窗口的标题"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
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
}
