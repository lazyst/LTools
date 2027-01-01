using System;

namespace LTools.Core.Actions;

/// <summary>
/// 按动作单元声明建一步「骨架」：只套默认值，缺必填、条件为空都照建。
/// </summary>
/// <remarks>
/// <para>
/// 编辑器「先搭框架再补细节」：点一下动作单元就先落进步骤栏，不因为必填参数没有值被拦在表单里。
/// 缺什么由校验器标出来（<c>缺少必填参数「内容」</c>），补齐之前试运行仍然拒绝。
/// </para>
/// <para>
/// 默认值只在 <see cref="VisibleWhen"/> 判定为可见时写进去，与参数表单同一套规则；
/// 这里不校验、不填空值，保持「这一步只是有了个壳」。
/// </para>
/// </remarks>
internal static class StepDefaults
{
    /// <summary>
    /// 建一步：套上声明的默认参数；未知单元也建出来，交给校验报错。
    /// <paramref name="operation"/> 非空时先写入选中的操作，再按该操作的可见参数套默认值。
    /// </summary>
    public static Step Build(string unitKey, string? operation = null)
    {
        Step step = Step.Of(unitKey);
        if (!StepRegistry.Default.TryGet(unitKey, out var unit)) return step;
        if (!string.IsNullOrWhiteSpace(operation))
            step.In["operation"] = StepArg.FromText(operation.Trim());

        foreach (InputSpec input in unit.Spec.Inputs)
        {
            if (step.In.ContainsKey(input.Key)) continue;
            if (input.Default == null) continue;
            if (!VisibleWhen.IsVisible(input, step.In, unit.Spec)) continue;
            step.In[input.Key] = StepArg.FromValue(input.Default);
        }

        return step;
    }
}
