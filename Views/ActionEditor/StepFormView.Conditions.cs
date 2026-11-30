using System;
using System.Windows;
using LTools.Core.Actions;

namespace LTools.Views;

/// <summary>
/// 条件组（<see cref="UnitSpec.Conditioned"/> 的单元）：挂 <see cref="ConditionSetView"/>，
/// 改动立刻写回 <c>step.When</c>，保存时再同步一次。
/// </summary>
public partial class StepFormView
{
    private ConditionSetView? _conditions;

    private void BuildConditions()
    {
        _conditions = new ConditionSetView(Program, VariableNameSource, VariableInfoSource, ResourceRoot)
        {
            Margin = new Thickness(0, 2, 0, 0),
        };
        _conditions.Bind(_step.When);
        _conditions.Changed += OnConditionsEdited;
        ConditionHost.Children.Add(_conditions);
    }

    /// <summary>条件改了：标脏并立刻写回步骤（摘要 / 校验用的都是同一份）。</summary>
    private void OnConditionsEdited()
    {
        if (_syncing) return;
        HasEdits = true;
        SyncConditions();
    }

    private void SyncConditions() => _conditions?.Sync(_step.When);
}
