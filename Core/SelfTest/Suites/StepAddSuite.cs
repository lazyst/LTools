using System;
using System.Collections.Generic;
using System.Linq;
using LTools.Core.Actions;

namespace LTools.Core.SelfTest;

/// <summary>
/// 「先落位、后补参数」：动作单元按默认值建出来的骨架。
/// </summary>
/// <remarks>
/// 只断言纯数据（步骤与参数），不开窗口。编辑器点一下工具箱就用这一份逻辑。
/// </remarks>
internal static class StepAddSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("stepadd", "建骨架：套默认值，缺必填 / 空条件也照建", Build));
        cases.Add(new("stepadd", "默认值只写可见参数", HiddenDefaults));
        cases.Add(new("stepadd", "显式空串也算缺必填", EmptyRequiredStillInvalid));
    }

    private static void Build()
    {
        // 有默认值的：照声明填进去（与表单同一份 InputSpec）。
        Step delay = StepDefaults.Build("flow.delay");
        Check.Equal("flow.delay", delay.Unit, "单元键保留");
        Check.Equal("500", delay.In["ms"].Literal.AsText(), "毫秒默认 500");

        UnitSpec delaySpec = StepRegistry.Default.Get("flow.delay").Spec;
        Check.True(VisibleWhen.IsVisible(delaySpec.Inputs[0], delay.In, delaySpec),
            "毫秒默认值是可见参数");

        // 必填但没有默认值：照样建出来，留给校验标「缺少必填参数」。
        Step toast = StepDefaults.Build("ui.toast");
        Check.Equal("ui.toast", toast.Unit, "消息提示建出来了");
        Check.False(toast.In.ContainsKey("text"), "必填内容先不填");

        // 条件块：空条件，行上显示「未设置条件」。
        Step branch = StepDefaults.Build("flow.if");
        Check.Equal("flow.if", branch.Unit, "如果建出来了");
        Check.Equal(0, branch.When.Rows.Count, "条件是空的");

        // 调用子动作：先不选目标，箭头等选好才亮。
        Step call = StepDefaults.Build("sub.run");
        Check.False(call.In.ContainsKey("subAction"), "子动作先不选");

        // 未知单元也建：校验器会报「未知的动作单元」，而不是悄悄丢一步。
        Step unknown = StepDefaults.Build("no.such.unit");
        Check.Equal("no.such.unit", unknown.Unit, "未知单元原样建出来");
    }

    private static void HiddenDefaults()
    {
        // 找图：limit / order 只在「找全部」勾上时才可见，默认不写进去。
        Step find = StepDefaults.Build("screen", "findImage");
        Check.Equal("foreground", find.In["region"].Literal.AsText(), "可见的默认值写进去了");
        Check.False(find.In.ContainsKey("limit"), "收起的参数不写默认值");
        Check.False(find.In.ContainsKey("order"), "收起的枚举也不写");
        Check.False(find.In.ContainsKey("image"), "必填的模板图先空着");
    }

    /// <summary>
    /// 编辑器允许空参数先保存，但校验器不能把「写成空串」当成填过：
    /// 必填项缺键与空串都要报 error，行首 ✕ 才会一直留着。
    /// </summary>
    private static void EmptyRequiredStillInvalid()
    {
        var program = new ActionProgram { Name = "空参数" };
        program.Steps.Add(new Step { Unit = "ui.toast", In = { ["text"] = StepArg.FromText("") } });

        ActionValidationResult empty = ActionValidator.Validate(program);
        Check.True(empty.Issues.Any(i => i.Unit == "ui.toast" && i.Key == "text"
                && i.Severity == IssueSeverity.error
                && i.Message.Contains("还是空的", StringComparison.Ordinal)),
            "空串的必填参数报「还是空的」");

        program.Steps[0].In.Clear();
        ActionValidationResult missing = ActionValidator.Validate(program);
        Check.True(missing.Issues.Any(i => i.Unit == "ui.toast" && i.Key == "text"
                && i.Severity == IssueSeverity.error
                && i.Message.Contains("缺少必填参数", StringComparison.Ordinal)),
            "没写这一项报「缺少必填参数」");
    }
}
