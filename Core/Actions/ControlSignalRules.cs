namespace LTools.Core.Actions;

/// <summary>
/// 独立子运行里不允许出现的外层控制信号：子运行作用不到外层，静态校验与运行期共用这一份清单。
/// </summary>
internal static class ControlSignalRules
{
    /// <summary>控制信号单元键（唯一清单）。</summary>
    public static readonly string[] Units =
    {
        "flow.break", "flow.continue", "flow.return", "flow.stop",
    };

    public static bool IsControlSignal(string? unit) =>
        !string.IsNullOrEmpty(unit) && Units.Contains(unit, StringComparer.OrdinalIgnoreCase);

    public static string LabelOf(string? unit)
    {
        string key = (unit ?? "").Trim();
        if (key.Length > 0 && StepRegistry.Default.TryGet(key, out IStepUnit? found))
            return found.Spec.Name;
        return key;
    }

    /// <summary>枚举这些步骤及其后代，返回第一个控制信号步骤；没有返回 null。</summary>
    public static Step? Find(IEnumerable<Step> roots)
    {
        foreach (Step step in roots.SelectMany(root => root.SelfAndDescendants()))
            if (IsControlSignal(step.Unit)) return step;
        return null;
    }

    public static string Report(string where, string unitKey, string reason) =>
        $"{where}里不能用「{LabelOf(unitKey)}」：{reason}";
}
