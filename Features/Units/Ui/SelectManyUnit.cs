using LTools.Core.Actions;
using LTools.Core.Link;
using LTools.Features;

namespace LTools.Features.Units.Ui;

/// <summary>
/// 多选：给一串候选，让用户勾选任意多项（<c>ui.selectMany</c>）。
/// </summary>
/// <remarks>
/// <para>
/// 「用户选择」只挑一项；要一次勾几项用它。候选是列表值（每行一项，或直接填一个列表变量），
/// <c>checked</c> 里与候选逐字相同的项一开窗就勾上。
/// </para>
/// <para>
/// 取消 / 关窗 / 超时都是 <c>found = false</c>（不是失败），<c>count = 0</c>、列表为空。
/// 一项不勾就点确定是<b>明确的作答</b>：<c>found = true</c>、<c>count = 0</c>——脚本按 <c>count</c>
/// 判断「用户确认了空选」，不要把它当成取消。
/// </para>
/// </remarks>
public sealed class SelectManyUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "ui.selectMany",
        Name = "用户多选",
        Category = "界面交互",
        Icon = "filter",
        Description = "列出候选让用户勾选多项；取消 / 超时返回 found = false",
        RequiresHuman = true,
        Inputs = new[]
        {
            new InputSpec("title", "标题", ValueKind.text, Default: Value.FromText("请多选"),
                Description: "窗口标题"),
            new InputSpec("text", "提示", null, InputEditor.multiline,
                Description: "列表上方的一句话；留空只显示列表"),
            new InputSpec("options", "候选", ValueKind.list, InputEditor.multiline, Required: true,
                Description: "每行一项，或填一个列表变量；不能为空"),
            new InputSpec("checked", "预勾选", ValueKind.list, InputEditor.multiline,
                Description: "与「候选」逐字相同的项一开窗就勾上；留空 = 都不勾"),
            new InputSpec("timeoutMs", "超时毫秒", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(0), Advanced: true,
                Description: "0 = 一直等（停止热键可中断）；到点自动关窗并返回 found = false",
                SpecialValues: SpecialValueList.Of(("一直等", "0", "按停止热键可中断"))),
        },
        Outputs = new[]
        {
            new OutputSpec("values", "勾选项", ValueKind.list, "selected",
                Description: "用户勾中的项，按候选顺序；取消为空列表"),
            new OutputSpec("indexes", "下标", ValueKind.list,
                Description: "与「勾选项」同序的下标（0 起）；取消为空列表"),
            new OutputSpec("count", "勾了几项", ValueKind.number,
                Description: "勾中的项数；取消 / 超时为 0，勾了 0 项点确定也是 0"),
            new OutputSpec("found", "确认了", ValueKind.@bool,
                Description: "用户是否点了确定（取消 / 超时 / 停止为假）"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        var options = args.List("options").Select(v => v.AsText()).ToList();
        if (options.Count == 0) throw ActionErrors.Precondition("候选列表是空的，没法选");

        var prechecked = args.List("checked").Select(v => v.AsText()).ToList();
        int timeoutMs = (int)Math.Clamp(args.Number("timeoutMs"), 0, 86_400_000);
        string text = ListText.Display(args.TryGet("text"));

        var (accepted, indexes, values) = ChoiceWindowService.AskMany(ctx, args.Text("title"),
            text, options, prechecked, timeoutMs);

        ctx.SetOutput("found", Value.FromBool(accepted));
        ctx.SetOutput("values", Value.FromList(values.Select(Value.FromText)));
        ctx.SetOutput("indexes", Value.FromList(indexes.Select(index => Value.FromNumber(index))));
        ctx.SetOutput("count", Value.FromNumber(values.Count));
    }
}
