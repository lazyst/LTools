using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using LTools.Core.Actions;
using LTools.Core.Ai;
using LTools.Features;
using LTools.Features.Script;
using LTools.Views.Controls;

namespace LTools.Views;

/// <summary>
/// 「调用子动作」的按名参数：子动作换了就重建，没声明的键顺手清掉。
/// </summary>
public partial class StepFormView
{
    // ============ 子动作动态参数 ============

    private void DropUnknownDynamicArgs()
    {
        var allowed = new HashSet<string>(
            _spec.Inputs.Select(i => i.Key), StringComparer.OrdinalIgnoreCase);
        string id = DynamicTargetId();
        foreach (var variable in DynamicInputVars()) allowed.Add(variable.Key);

        foreach (string key in _step.In.Keys.ToList())
            if (!allowed.Contains(key)) _step.In.Remove(key);
    }

    private void RebuildDynamic()
    {
        _dynamicPanel.Children.Clear();
        _dynamicInputs.Clear();

        if (!_spec.DynamicInputs) return;
        if (_step.Unit is not ("sub.run" or "run.start")) return;

        string id = DynamicTargetId();
        _dynamicSubAction = id;
        IReadOnlyList<VariableDef> inputs = DynamicInputVars();

        _dynamicPanel.Children.Add(new TextBlock
        {
            Text = id.Length == 0
                ? (_step.Unit == "run.start"
                    ? "（选一个动作后，这里会出现它的输入参数）"
                    : "（选一个子动作后，这里会出现它的输入参数）")
                : (_step.Unit == "run.start" ? "动作参数" : "子动作参数"),
            Style = (Style)FindResource(id.Length == 0 ? "HintLabel" : "SectionLabel"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 6),
        });

        if (id.Length == 0) return;

        foreach (var variable in inputs)
        {
            var spec = new InputSpec(variable.Key,
                $"{variable.Key}（{ValueKindText.Of(variable.Type)}）", variable.Type);
            var editor = new ValueField
            {
                Spec = spec,
                Type = variable.Type,
                VariableNameSource = VariableNameSource,
                VariableInfoSource = VariableInfoSource,
                Program = Program,
                ResourceRoot = ResourceRoot,
                Value = _step.In.TryGetValue(variable.Key, out var existing)
                    ? existing : StepArg.FromText(""),
            };
            editor.Changed += OnEdited;
            _fieldSetters[variable.Key] = text => editor.LiteralText = text;

            _dynamicPanel.Children.Add(BuildRowFor(spec, editor));
            _dynamicInputs.Add((variable, editor));
        }

        if (_dynamicInputs.Count == 0)
        {
            _dynamicPanel.Children.Add(new TextBlock
            {
                Text = _step.Unit == "run.start" ? "这个动作没有输入参数。" : "这个子动作没有输入参数。",
                Style = (Style)FindResource("HintLabel"),
                Margin = new Thickness(0, 0, 0, 4),
            });
        }
    }

    /// <summary>动态输入的目标 Id：子动作读 subAction，启动动作读 action。</summary>
    private string DynamicTargetId()
    {
        string key = _step.Unit == "run.start" ? "action" : "subAction";
        return _step.In.TryGetValue(key, out var arg) ? arg.Literal.AsText().Trim() : "";
    }

    /// <summary>当前目标声明的输入变量；目标没选 / 找不到时为空。</summary>
    private IReadOnlyList<VariableDef> DynamicInputVars()
    {
        string id = DynamicTargetId();
        if (id.Length == 0) return Array.Empty<VariableDef>();

        if (_step.Unit == "run.start")
        {
            ActionDto? action = ActionRegistry.FindById(id);
            return action?.Program == null
                ? Array.Empty<VariableDef>()
                : ActionParams.InputsOf(action.Program);
        }

        SubActionDef? def = ResolveSubAction(id);
        return def == null
            ? Array.Empty<VariableDef>()
            : def.Variables.Where(v => v.Direction == VariableDirection.input).ToArray();
    }

    private FrameworkElement BuildRowFor(InputSpec spec, FrameworkElement editor)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(118) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        grid.Children.Add(new TextBlock
        {
            Text = spec.Label,
            Foreground = (System.Windows.Media.Brush)FindResource("SecondaryTextBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        });
        Grid.SetColumn(editor, 1);
        grid.Children.Add(editor);
        return grid;
    }

    private List<SubChoice> SubActionChoices()
    {
        var list = new List<SubChoice>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 动作内子动作排前面，并标明归属；同 id 的全局项不再重复出现。
        foreach (var def in Program?.SubActions ?? Enumerable.Empty<SubActionDef>())
        {
            string id = (def.Id ?? "").Trim();
            if (id.Length == 0 || !seen.Add(id)) continue;
            list.Add(new SubChoice(id, Label(def) + "（动作内）"));
        }

        // 编辑草稿时草稿子动作可用（与运行顺序一致：动作内 → 草稿 → 正式库）。
        if (DraftSubActions.IsDraftRoot(ResourceRoot))
        {
            foreach (var pair in DraftSubActionIndex.Snapshot())
            {
                if (!seen.Add(pair.Key)) continue;
                string name = DraftStore.Find(pair.Value)?.Title ?? pair.Key;
                list.Add(new SubChoice(pair.Key, name + "（草稿 · 未采纳）"));
            }
        }

        foreach (var def in SubActionStore.LoadAll())
        {
            string id = (def.Id ?? "").Trim();
            if (id.Length == 0 || !seen.Add(id)) continue;
            list.Add(new SubChoice(id, Label(def)));
        }

        return list;
    }

    private SubActionDef? ResolveSubAction(string id)
    {
        string key = (id ?? "").Trim();
        if (key.Length == 0) return null;

        foreach (var local in Program?.SubActions ?? Enumerable.Empty<SubActionDef>())
        {
            if (string.Equals((local.Id ?? "").Trim(), key, StringComparison.OrdinalIgnoreCase))
                return local;
        }

        if (DraftSubActions.IsDraftRoot(ResourceRoot) && DraftSubActions.TryLoad(key) is { } draft)
            return draft.Def;

        return SubActionStore.Load(key);
    }

    private static string Label(SubActionDef def) =>
        string.IsNullOrWhiteSpace(def.Name) ? def.Id : def.Name;

}
