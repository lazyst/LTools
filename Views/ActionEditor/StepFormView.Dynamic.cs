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

        if (_step.Unit == "run.start")
        {
            foreach (var variable in DynamicInputVars()) allowed.Add(variable.Key);
        }
        else
        {
            SubActionMatch match = CurrentSubActionMatch();
            // 目标是变量 / 模板：编辑期不知道会调哪个子动作，保留步骤里已有的参数。
            if (match.Scope == SubActionScope.dynamic) return;
            if (match.Def != null)
                foreach (var variable in SubActionParams.InputsOf(match.Def)) allowed.Add(variable.Key);
        }

        foreach (string key in _step.In.Keys.ToList())
            if (!allowed.Contains(key)) _step.In.Remove(key);
    }

    private void RebuildDynamic()
    {
        _dynamicPanel.Children.Clear();
        _dynamicInputs.Clear();

        if (!_spec.DynamicInputs) return;
        if (_step.Unit is not ("sub.run" or "run.start")) return;

        _dynamicSubAction = DynamicKey();
        if (_step.Unit == "run.start")
        {
            RebuildRunStartDynamic();
            return;
        }

        SubActionMatch match = CurrentSubActionMatch();
        if (match.Scope == SubActionScope.none)
        {
            AddDynamicHeader(DynamicKey().Length == 0
                ? "（选一个子动作后，这里会出现它的输入参数）"
                : "子动作参数", hint: true);
            return;
        }

        AddDynamicHeader("子动作参数", hint: false);
        if (match.Scope == SubActionScope.dynamic)
        {
            AddDynamicHint("子动作由变量或模板指定，编辑时无法列出参数；运行时按被调子动作的输入变量传入。");
            return;
        }

        if (match.Scope == SubActionScope.missing)
        {
            string id = match.Id.Length > 0 ? match.Id : DynamicKey();
            AddDynamicHint($"找不到子动作「{id}」：可能已删除或改了 Id。重新选择子动作后再填写参数。", danger: true);
            return;
        }

        IReadOnlyList<VariableDef> inputs = SubActionParams.InputsOf(match.Def);
        foreach (var variable in inputs)
        {
            var spec = SubActionParams.SpecFor(variable);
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

            AddRow(_dynamicPanel, spec, editor);
            _dynamicInputs.Add((variable, editor));
        }

        if (_dynamicInputs.Count == 0)
            AddDynamicHint("这个子动作没有输入参数。");

        RefreshDynamicMissing();
    }

    private void RebuildRunStartDynamic()
    {
        string id = DynamicTargetId();
        AddDynamicHeader(id.Length == 0
            ? "（选一个动作后，这里会出现它的输入参数）"
            : "动作参数", hint: id.Length == 0);
        if (id.Length == 0) return;

        foreach (var variable in DynamicInputVars())
        {
            var spec = SubActionParams.SpecFor(variable);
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

            AddRow(_dynamicPanel, spec, editor);
            _dynamicInputs.Add((variable, editor));
        }

        if (_dynamicInputs.Count == 0)
            AddDynamicHint("这个动作没有输入参数。");
    }

    private void AddDynamicHeader(string text, bool hint)
    {
        _dynamicPanel.Children.Add(new TextBlock
        {
            Text = text,
            Style = (Style)FindResource(hint ? "HintLabel" : "SectionLabel"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 6),
        });
    }

    private void AddDynamicHint(string text, bool danger = false)
    {
        var block = new TextBlock
        {
            Text = text,
            Style = (Style)FindResource("HintLabel"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 4),
        };
        if (danger)
            block.Foreground = (System.Windows.Media.Brush)FindResource("DangerBrush");
        _dynamicPanel.Children.Add(block);
    }

    /// <summary>子动作必填参数空着时，在右栏直接标出「必填：这一项还没填」。</summary>
    private void RefreshDynamicMissing()
    {
        bool enforce = _step.Unit == "sub.run";
        foreach (var (variable, editor) in _dynamicInputs)
            editor.MarkMissing(enforce && SubActionParams.IsMissingInEditor(variable, editor.Value));
    }

    /// <summary>动态输入的目标 Id：子动作读 subAction，启动动作读 action（只取字面量）。</summary>
    private string DynamicTargetId()
    {
        string key = _step.Unit == "run.start" ? "action" : "subAction";
        if (!_step.In.TryGetValue(key, out var arg) || arg.Kind != StepArgKind.literal) return "";
        return (arg.Literal.AsText() ?? "").Trim();
    }

    /// <summary>目标的原始写法（含变量 / 模板）：换目标时用来判断要不要重建动态参数。</summary>
    private string DynamicKey()
    {
        string key = _step.Unit == "run.start" ? "action" : "subAction";
        if (!_step.In.TryGetValue(key, out var arg)) return "";
        return arg.Kind == StepArgKind.variable
            ? "${" + arg.VariablePath + "}"
            : (arg.Literal.AsText() ?? "").Trim();
    }

    /// <summary>当前调用目标（动作内 → 草稿 → 公共库，与运行顺序一致）。</summary>
    private SubActionMatch CurrentSubActionMatch() =>
        SubActionLookup.Resolve(_step, Program, SubActionStore.Load,
            DraftSubActions.IsDraftRoot(ResourceRoot));

    /// <summary>当前目标声明的输入变量；目标没选 / 找不到 / 是动态引用时为空。</summary>
    private IReadOnlyList<VariableDef> DynamicInputVars()
    {
        if (_step.Unit == "run.start")
        {
            string id = DynamicTargetId();
            if (id.Length == 0) return Array.Empty<VariableDef>();
            ActionDto? action = ActionRegistry.FindById(id);
            return action?.Program == null
                ? Array.Empty<VariableDef>()
                : ActionParams.InputsOf(action.Program);
        }

        SubActionMatch match = CurrentSubActionMatch();
        return match.Def == null ? Array.Empty<VariableDef>() : SubActionParams.InputsOf(match.Def);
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
            list.Add(new SubChoice(id, Label(def)));
        }

        // 编辑草稿时草稿子动作可用（与运行顺序一致：动作内 → 草稿 → 正式库）。
        if (DraftSubActions.IsDraftRoot(ResourceRoot))
        {
            foreach (var pair in DraftSubActionIndex.Snapshot())
            {
                if (!seen.Add(pair.Key)) continue;
                string name = DraftStore.Find(pair.Value)?.Title ?? pair.Key;
                list.Add(new SubChoice(pair.Key, name));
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
