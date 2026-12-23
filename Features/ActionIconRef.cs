using System;
using System.Collections.Generic;
using LTools.Core.Actions;
using LTools.Core.Storage;
using LTools.Features.Panel;

namespace LTools.Features;

/// <summary>
/// 动作图标引用：图标键 +（目标类简单动作才有的）目标种类与目标值。
/// 内置键 / 未知键直接用 <see cref="FromKey"/>；能从动作或简单动作表单拿到上下文时用对应工厂。
/// </summary>
/// <remarks>
/// 数据里的图标仍是一个字符串（<c>"target"</c> / 内置键 / <c>custom:&lt;sha16&gt;</c>）；
/// 这个结构只在界面解析时把「目标类简单动作」的目标一起带下去，避免渲染点只剩一个无法跟随目标的字符串；
/// <c>custom:</c> 也带出简单动作种类上下文，文件缺失时回退该种类的内置图标。
/// </remarks>
public readonly record struct ActionIconRef(string? Key, string? TargetKind = null, string? Target = null)
{
    /// <summary>纯图标键（内置图标、未知键；目标键没有上下文会回退 app）。</summary>
    public static ActionIconRef FromKey(string? key) => new(key);

    /// <summary>动作的图标引用：目标类简单动作带出目标种类与目标值，显式图标不受影响。</summary>
    internal static ActionIconRef ForAction(ActionDto? action)
    {
        if (action == null) return FromKey(IconCatalog.Default);
        string icon = string.IsNullOrWhiteSpace(action.Icon) ? IconCatalog.Default : action.Icon!;
        if (SimpleActions.KindOf(action) is { } simpleKind)
        {
            var values = SimpleActions.ValuesOf(simpleKind, action);
            if (string.Equals(icon.Trim(), SimpleActions.TargetIcon, StringComparison.Ordinal)
                && SimpleActions.IsTargetKind(simpleKind))
                return new ActionIconRef(icon, simpleKind.Key, SimpleActions.TargetOf(simpleKind, values));

            // custom: 带上种类上下文，缺失时回退该类别的内置键；显式内置键保持纯键（未知仍回退 app）。
            if (IconStore.IsCustomLike(icon))
                return new ActionIconRef(icon, simpleKind.Key, SimpleActions.TargetOf(simpleKind, values));
        }

        return new ActionIconRef(icon);
    }

    /// <summary>简单动作表单当下的图标引用（目标类带出表单里的目标值，修改目标后可立即重新解析预览）。</summary>
    internal static ActionIconRef ForSimple(SimpleActions.Kind kind, string? icon,
        IReadOnlyDictionary<string, string> values)
    {
        string key = string.IsNullOrWhiteSpace(icon) ? SimpleActions.DefaultIcon(kind) : icon!;
        if (string.Equals(key.Trim(), SimpleActions.TargetIcon, StringComparison.Ordinal)
            && SimpleActions.IsTargetKind(kind))
            return new ActionIconRef(key, kind.Key, SimpleActions.TargetOf(kind, values));
        if (IconStore.IsCustomLike(key))
            return new ActionIconRef(key, kind.Key, SimpleActions.TargetOf(kind, values));
        return new ActionIconRef(key);
    }

    /// <summary>
    /// 暂存区草稿只有 <see cref="ActionProgram"/>（没有 SimpleKind）：目标键 + 单步目标单元时按目标类解析，
    /// 其它一律视为纯键（未知 / 非目标场景回退 app）。
    /// </summary>
    internal static ActionIconRef ForProgram(ActionProgram? program, string? icon = null)
    {
        string? key = icon ?? program?.Icon;
        if (string.IsNullOrWhiteSpace(key)) key = IconCatalog.Default;
        if (IconStore.IsCustomLike(key) && program != null
            && SimpleActions.TargetKindOfProgram(program) is { } customKind)
            return new ActionIconRef(key, customKind.Key, SimpleActions.TargetOf(customKind, program.Steps[0]));
        if (!string.Equals(key!.Trim(), SimpleActions.TargetIcon, StringComparison.Ordinal) || program == null)
            return new ActionIconRef(key);

        SimpleActions.Kind? kind = SimpleActions.TargetKindOfProgram(program);
        if (kind == null || !SimpleActions.IsTargetKind(kind)) return new ActionIconRef(key);
        return new ActionIconRef(key, kind.Key, SimpleActions.TargetOf(kind, program.Steps[0]));
    }
}
