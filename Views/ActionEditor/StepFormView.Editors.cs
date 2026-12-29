using System;
using LTools.Core.Actions;

namespace LTools.Views;

/// <summary>
/// 按 <see cref="InputSpec.Editor"/> 分发控件形态：每种形态在
/// <see cref="ArgEditor"/>.cs 旁边各有一个 <see cref="IArgEditor"/> 实现，
/// 这里只负责装配上下文（声明 / 当前值 / 反填路径）并挑一个实现。
/// </summary>
public partial class StepFormView
{
    private IArgEditor BuildEditor(InputSpec input)
    {
        var context = new ArgEditorContext
        {
            Spec = input,
            Current = CurrentArg(input),
            Owner = this,
            Edited = OnEdited,
            RegisterEnum = setter => { _enumSetters[input.Key] = setter; },
            RegisterField = setter => { _fieldSetters[input.Key] = setter; },
            RegisterRect = setter => { _rectSetters[input.Key] = setter; },
            Choices = ChoiceSourceFor(input),
            ChoiceLabel = _step.Unit == "sub.run"
                          && string.Equals(input.Key, "subAction", StringComparison.OrdinalIgnoreCase),
            ChoiceNoun = "子动作",
            Program = Program,
            VariableNames = VariableNameSource,
            VariableInfos = VariableInfoSource,
            ResourceRoot = ResourceRoot,
            StepArg = key => _step.In.TryGetValue(key, out StepArg? arg) ? arg : null,
            Captured = ApplyPickedRegion,
            PointPicked = (x, y) => ApplyPickedPoint(input, x, y),
            DragPicked = (fx, fy, tx, ty) => ApplyPickedDrag(input, fx, fy, tx, ty),
            ControlPicked = ApplyPickedControl,
            UnitKey = _spec.Key,
        };

        // ui.xaml 的 XAML 参数用专门的编辑器（校验 / 预览 / 模板 / 导入导出）。
        if (string.Equals(_spec.Key, "ui.xaml", StringComparison.OrdinalIgnoreCase)
            && string.Equals(input.Key, "xaml", StringComparison.OrdinalIgnoreCase))
        {
            return new XamlArgEditor(context);
        }

        // 不认识的形态一律落到值字段——它是唯一能表达三态、也唯一带「该填什么」状态行的控件。
        return input.Editor switch
        {
            InputEditor.boolean => new BooleanArgEditor(context),
            InputEditor.enumList => new EnumArgEditor(context),
            InputEditor.flags => new FlagsArgEditor(context),
            InputEditor.code => new CodeArgEditor(context),
            InputEditor.macroData => new MacroDataArgEditor(context),
            _ => new ValueArgEditor(context),
        };
    }
}
