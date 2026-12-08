using LTools.Core.Actions;
using LTools.Native;

namespace LTools.Features.Units.Input;

/// <summary>回放这一步里录制的键鼠事件（数据内联在 <c>data</c> 参数里，见 <see cref="MacroData"/>）。</summary>
/// <remarks>
/// 一个宏动作就是一个「1 步 · 键鼠回放」的动作（见 <see cref="MacroAction"/>）；
/// 组合动作里的这一步自带一份数据拷贝，要复用就从别的键鼠回放「复制数据」。
/// </remarks>
public sealed class MacroUnit : IStepUnit, IValidatingUnit
{
    /// <summary>数据参数键（动作编辑器、校验器、摘要都按它取）。</summary>
    public const string DataKey = "data";

    public UnitSpec Spec { get; } = new()
    {
        Key = MacroAction.UnitKey,
        Name = "键鼠回放",
        Category = "键鼠与输入",
        Icon = "macro",
        Description = "回放录制的键鼠操作（录制数据就在这一步里，可直接录，也可从别的键鼠回放复制一份）",
        Inputs = new[]
        {
            new InputSpec(DataKey, "录制数据", ValueKind.text, InputEditor.macroData, Required: true,
                Pickers: PickerKind.none,
                Description: "点「录制」现录一段，或「从键鼠回放复制」拿别的动作里那份（复制，不是引用）"),
            new InputSpec("speed", "速度", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(1),
                Description: "0.1–5 倍；1 = 按录制时的节奏"),
            new InputSpec("loops", "循环", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(1),
                Description: "1–99 次；-1 = 无限循环（按停止热键结束）",
                SpecialValues: SpecialValueList.Of(("无限循环", "-1", "按停止热键结束"))),
            new InputSpec("gapMs", "循环间隔", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(0), Advanced: true,
                Description: "两轮之间额外等多少毫秒（0–60000；按真实时间算，不受速度影响）"),
            new InputSpec("countdownMs", "倒计时", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(0), Advanced: true,
                Description: "回放前等多少毫秒（0 = 立刻开始）",
                SpecialValues: SpecialValueList.Of(("立刻开始", "0", null))),
            new InputSpec("content", "回放内容", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText(MacroPlaybackContents.AllId),
                Options: MacroPlaybackContents.Keys, Labels: MacroPlaybackContents.Labels,
                Description: "同一段数据只放键盘 / 只放鼠标；过滤在回放时做，不用重录"),
        },
    };

    /// <summary>录制数据内联在这一步里：没有数据就跑不了（组合动作里新加的那一步最容易漏录）。</summary>
    void IValidatingUnit.ValidateStep(StepValidationContext ctx)
    {
        string? data = ProgramWalker.LiteralText(ctx.Step, DataKey);
        if (string.IsNullOrEmpty(data))
        {
            if (ctx.Step.In.ContainsKey(DataKey))
                ctx.Warning(DataKey, "录制数据不是字面量，静态校验不了");
            else
                ctx.Error(DataKey, "还没有录制数据：在编辑器里点「录制」，或从别的键鼠回放复制一份");
            return;
        }

        if (data.Length > MacroData.TooLargeChars)
            ctx.Warning(DataKey,
                $"这段录制约 {data.Length / 1024} KB，动作文件与历史都会很大；建议分两段录");
    }

    public void Execute(StepContext ctx, StepArgs args)
    {
        MacroData? data = MacroData.Parse(args.Text(DataKey));
        if (data == null || data.IsEmpty)
            throw ActionErrors.Precondition(
                "这一步还没有录制键鼠数据：在动作编辑器里点「录制」，或从别的键鼠回放复制一份");

        MacroPlayback playback = new MacroPlayback(
            args.Number("speed"),
            (int)args.Number("loops"),
            (int)args.Number("countdownMs"),
            MacroPlaybackContents.Parse(args.Text("content")),
            (int)args.Number("gapMs")).Normalized();

        MacroPlayer.PlaySync(data, playback, ctx.Resident);
    }
}
