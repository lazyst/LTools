using LTools.Core.Actions;
using LTools.Native;

namespace LTools.Features.Units.Windows;

/// <summary>把指定窗口置顶 / 取消置顶，并读回 <c>WS_EX_TOPMOST</c> 的真实状态。</summary>
/// <remarks>
/// 与内置功能「窗口置顶」同一套语义：<c>SetWindowPos(HWND_TOPMOST / HWND_NOTOPMOST)</c>，
/// 不动位置与大小、不抢焦点。区别只是目标窗口按标题 / 进程名 / 类名选，供动作步骤使用。
/// 输出是**读回的状态**，不是传进来的开关。
/// </remarks>
public sealed class TopmostWindowUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "window.topmost",
        Name = "窗口置顶",
        Category = "窗口与程序",
        Icon = "pin",
        Description = "把窗口置顶或取消置顶；输出读回的置顶状态",
        Kind = UnitKind.action,
        Inputs = new[]
        {
            new InputSpec("topmost", "置顶", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(true),
                Description: "勾上 = 置顶；不勾 = 取消置顶"),
            new InputSpec("title", "标题包含", ValueKind.text,
                Pickers: PickerKind.variable | PickerKind.window | PickerKind.clear,
                Description: "按包含匹配；留空 = 不按标题过滤，三个条件都留空会失败"),
            new InputSpec("exe", "进程名", ValueKind.text,
                Pickers: PickerKind.variable | PickerKind.process | PickerKind.clear,
                Description: "如 notepad 或 notepad.exe；留空 = 不按进程名过滤"),
            new InputSpec("class", "类名", ValueKind.text,
                Pickers: PickerKind.variable | PickerKind.windowClass | PickerKind.clear,
                Description: "留空 = 不按类名过滤"),
        },
        Outputs = new[]
        {
            new OutputSpec("topmost", "置顶状态", ValueKind.@bool, "topmost",
                Description: "操作后从窗口扩展样式读回的 WS_EX_TOPMOST"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string title = args.Text("title").Trim();
        string exe = args.Text("exe").Trim();
        string cls = args.Text("class").Trim();
        if (title.Length == 0 && exe.Length == 0 && cls.Length == 0)
            throw new ActionException("窗口置顶至少要填「标题包含」「进程名」「类名」之一");

        var query = new WindowQuery(title, cls, exe);
        IntPtr hwnd = WindowFinder.Find(query, out string matched);
        if (hwnd == IntPtr.Zero)
            throw ActionErrors.NotFound($"找不到窗口：{WindowFinder.Describe(query)}");

        bool want = args.Bool("topmost");
        bool moved = Win32.SetWindowPos(hwnd,
            want ? Win32.HwndTopmost : Win32.HwndNoTopmost,
            0, 0, 0, 0,
            Win32.SwpNomove | Win32.SwpNosize | Win32.SwpNoactivate);
        if (!moved)
            throw new ActionException($"设置置顶失败（SetWindowPos 返回 false）：{matched}");

        long exStyle = Win32.GetWindowLongPtr(hwnd, Win32.GwlExstyle).ToInt64();
        ctx.SetOutput("topmost", Value.FromBool((exStyle & Win32.WsExTopmost) != 0));
    }
}
