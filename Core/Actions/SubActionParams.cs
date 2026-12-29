using System;
using System.Collections.Generic;
using System.Linq;

namespace LTools.Core.Actions;

/// <summary>
/// 子动作输入参数的共用口径：调用右栏生成参数行、编辑器标记必填、静态校验与运行期必填检查都走这里，
/// 避免同一个「必填 / 空值」概念各写一套。
/// </summary>
internal static class SubActionParams
{
    /// <summary>子动作声明的输入变量（只取 <see cref="VariableDirection.input"/>，跳过空名字）。</summary>
    public static IReadOnlyList<VariableDef> InputsOf(SubActionDef? def)
    {
        if (def == null) return Array.Empty<VariableDef>();
        return def.Variables
            .Where(v => v.Direction == VariableDirection.input && !string.IsNullOrWhiteSpace(v.Key))
            .ToList();
    }

    /// <summary>
    /// 把一个输入变量声明转成调用步骤右栏的参数规格：类型写进标签，
    /// 必填与说明原样带过去（说明为空时不加提示，沿用类型默认说明）。
    /// </summary>
    public static InputSpec SpecFor(VariableDef variable)
    {
        string key = (variable.Key ?? "").Trim();
        string? description = string.IsNullOrWhiteSpace(variable.Description)
            ? null : variable.Description.Trim();
        return new InputSpec(
            key,
            $"{key}（{ValueKindText.Of(variable.Type)}）",
            variable.Type,
            Required: variable.Required,
            Description: description);
    }

    /// <summary>运行时判空：空文本 / 空列表 / 空对象算空，数字 0 与 false 不算空。</summary>
    public static bool IsEmptyValue(Value? value)
    {
        if (value == null) return true;
        return value.Kind switch
        {
            ValueKind.text => value.AsText().Length == 0,
            ValueKind.list => value.Items.Count == 0,
            ValueKind.@object => value.Members.Count == 0,
            _ => false,
        };
    }

    /// <summary>步骤参数判空：变量引用视为已填写，字面量按值判空。</summary>
    public static bool IsEmptyArg(StepArg? arg)
    {
        if (arg == null) return true;
        return arg.Kind == StepArgKind.literal && IsEmptyValue(arg.Literal);
    }

    /// <summary>
    /// 编辑器判缺：必填、当前没填，且没有可兜底的非空默认值。
    /// 调用方留空保存时会省略这个键，运行时才会用默认值。
    /// </summary>
    public static bool IsMissingInEditor(VariableDef variable, StepArg? arg)
    {
        if (!variable.Required || variable.Direction != VariableDirection.input) return false;
        if (!IsEmptyArg(arg)) return false;
        return variable.Default == null || IsEmptyValue(variable.Seed());
    }

    /// <summary>
    /// 运行期判缺：必填且最终生效值为空。
    /// 没传值时看声明的默认值（没有默认值就是缺失，不用类型的空值兜底）；传了值（含空字符串）按传入值判。
    /// </summary>
    public static bool IsMissingAtRuntime(VariableDef variable, bool provided, Value? value)
    {
        if (!variable.Required || variable.Direction != VariableDirection.input) return false;
        if (provided) return IsEmptyValue(value);
        if (variable.Default == null) return true;
        return IsEmptyValue(variable.Seed());
    }
}
