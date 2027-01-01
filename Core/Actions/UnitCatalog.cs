using System;
using System.Collections.Generic;
using System.Linq;
using LTools.Core;

namespace LTools.Core.Actions;

/// <summary>工具箱 / 插入菜单的一项：旧式单元是（单元, null），模块单元拆成每个 operation 一项。</summary>
internal sealed record UnitCatalogEntry(UnitSpec Spec, OperationSpec? Operation)
{
    /// <summary>收藏 / 最近使用记录的稳定键：旧单元 = 单元键，模块操作 = <c>单元键#操作键</c>。</summary>
    public string Token => UnitCatalog.Token(Spec.Key, Operation?.Key);

    /// <summary>左栏显示名（模块单元带操作中文名）。</summary>
    public string Label => Operation == null ? Spec.Name : $"{Spec.Name} · {Operation.Label}";
}

/// <summary>
/// 动作单元的「可插入项」目录与纯逻辑查询：把模块单元按 operation 展开成可搜索 / 可插入的项，
/// 并统一收藏、最近使用、pure 内联选择的 token 规则（<c>unit#operation</c>）。
/// </summary>
internal static class UnitCatalog
{
    /// <summary>一个单元对应的可插入项：模块单元按操作展开（默认操作排第一），旧式单元只有一项。</summary>
    public static IEnumerable<UnitCatalogEntry> EntriesFor(UnitSpec spec)
    {
        if (!spec.DeclaresOperations)
        {
            yield return new UnitCatalogEntry(spec, null);
            yield break;
        }

        OperationSpec? defaultOperation = spec.DefaultOperationSpec;
        if (defaultOperation != null) yield return new UnitCatalogEntry(spec, defaultOperation);
        foreach (OperationSpec operation in spec.Operations)
        {
            if (ReferenceEquals(operation, defaultOperation)) continue;
            yield return new UnitCatalogEntry(spec, operation);
        }
    }

    /// <summary>全部可插入步骤项（排除形态载体，与工具箱搜索 / 收藏 / 步骤右键菜单叶子一致）。</summary>
    public static IReadOnlyList<UnitCatalogEntry> StepEntries() =>
        StepRegistry.Default.StepUnits.SelectMany(unit => EntriesFor(unit.Spec)).ToList();

    /// <summary>一个动作单元对应的默认项：模块单元取显式默认操作，旧式单元 operation = null。</summary>
    public static UnitCatalogEntry DefaultEntry(UnitSpec spec) =>
        new(spec, spec.DeclaresOperations ? spec.DefaultOperationSpec : null);

    /// <summary>模块默认操作的中文标签；旧式单元返回单元名。</summary>
    public static string DefaultOperationLabel(UnitSpec spec) =>
        spec.DeclaresOperations
            ? spec.DefaultOperationSpec?.Label ?? spec.DefaultOperation ?? spec.Name
            : spec.Name;

    /// <summary>模块可选的 operation 数；旧式单元按单项计。</summary>
    public static int OperationCount(UnitSpec spec) =>
        spec.DeclaresOperations ? spec.Operations.Count : 1;

    /// <summary>
    /// 模块行 tooltip 共用提示：单击插入默认操作并打开抽屉，以及操作总数。
    /// 插入菜单的模块父项与左栏工具箱模块行共用，避免两处措辞/默认操作解析分叉。
    /// </summary>
    public static string ModuleHint(UnitSpec spec) =>
        $"单击插入默认操作「{DefaultOperationLabel(spec)}」并打开参数抽屉；共 {OperationCount(spec)} 个操作";

    /// <summary>
    /// 插入菜单里模块父项的标题：分类名与模块名相同（如图片 / 屏幕 / 浏览器 / 剪贴板 / 网络）时
    /// 显示「{模块名}操作」（如图片 → 「图片操作」），避免「分类 › 模块」两级同名；其它模块保持单元名。
    /// </summary>
    public static string ModuleMenuTitle(UnitSpec spec, string category) =>
        spec.DeclaresOperations && string.Equals(spec.Name, category, StringComparison.Ordinal)
            ? spec.Name + "操作"
            : spec.Name;

    /// <summary>可作为取值内联的项：模块单元只看 operation 的 Kind，旧式单元看单元 Kind。</summary>
    public static IReadOnlyList<UnitCatalogEntry> PureEntries() =>
        StepEntries().Where(entry => entry.Operation != null
            ? entry.Operation.Kind == UnitKind.pure
            : entry.Spec.Kind == UnitKind.pure).ToList();

    /// <summary>默认选中的取值项：按偏好 token（兼容旧单元键）挑，否则按 key 排序第一项。</summary>
    public static UnitCatalogEntry? FirstPureEntry(IEnumerable<string>? preferred = null)
    {
        IReadOnlyList<UnitCatalogEntry> pure = PureEntries();
        if (preferred != null)
        {
            foreach (string token in preferred)
            {
                UnitCatalogEntry? found = pure.FirstOrDefault(entry =>
                    string.Equals(entry.Token, token, StringComparison.OrdinalIgnoreCase) ||
                    (entry.Operation == null &&
                     string.Equals(entry.Spec.Key, token, StringComparison.OrdinalIgnoreCase)));
                if (found != null) return found;
            }
        }

        return pure.OrderBy(entry => entry.Spec.Key, StringComparer.OrdinalIgnoreCase)
            .ThenBy(entry => entry.Operation?.Key, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    /// <summary>工具箱搜索：命中单元名 / 键 / 分类 / 说明 / 拼音；模块操作另看操作键 / 中文名 / 说明 / 关键词。</summary>
    public static bool Matches(UnitCatalogEntry entry, string query)
    {
        if (query.Length == 0) return true;
        UnitSpec spec = entry.Spec;
        if (Pinyin.Matches(spec.Name, query)
            || Pinyin.Matches(spec.Key, query)
            || Pinyin.Matches(spec.Category ?? "", query)
            || Pinyin.Matches(spec.Description ?? "", query))
            return true;

        if (entry.Operation is not { } operation) return false;
        return Pinyin.Matches(operation.Key, query)
               || Pinyin.Matches(operation.Label, query)
               || Pinyin.Matches(operation.Description, query)
               || operation.Keywords.Any(keyword => Pinyin.Matches(keyword, query));
    }

    /// <summary>收藏 / 最近使用的 token：旧单元 = 单元键，模块操作 = <c>单元键#操作键</c>。</summary>
    public static string Token(string unitKey, string? operationKey) =>
        string.IsNullOrWhiteSpace(operationKey)
            ? unitKey
            : $"{unitKey}#{operationKey.Trim()}";

    /// <summary>拆 token（无 <c>#</c> = 旧式单元 / 未指定操作）。</summary>
    public static (string UnitKey, string? OperationKey) ParseToken(string token)
    {
        string text = (token ?? "").Trim();
        int at = text.IndexOf('#');
        if (at < 0) return (text, null);
        string operation = text[(at + 1)..].Trim();
        return (text[..at].Trim(), operation.Length == 0 ? null : operation);
    }

    /// <summary>步骤的实际操作键：模块单元取字面量或默认值；旧式单元返回 null。</summary>
    public static string? StepOperationKey(Step step)
    {
        if (!StepRegistry.Default.TryGet(step.Unit, out IStepUnit unit) || !unit.Spec.DeclaresOperations)
            return null;
        unit.Spec.ResolveOperation(step.In, out string? key, out OperationSpec? operation, out _);
        return operation?.Key ?? key ?? unit.Spec.DefaultOperation;
    }

    /// <summary>步骤对应的收藏 / 最近使用 token（模块步骤按当前 / 默认 operation）。</summary>
    public static string StepToken(Step step) =>
        StepOperationKey(step) is { } operation ? Token(step.Unit, operation) : step.Unit;

    /// <summary>按 token 解析可插入项；只写单元键的旧记录回落到默认操作项。</summary>
    public static UnitCatalogEntry? ResolveToken(string token)
    {
        (string unitKey, string? operationKey) = ParseToken(token);
        if (unitKey.Length == 0 || !StepRegistry.Default.TryGet(unitKey, out IStepUnit unit)) return null;

        if (operationKey != null)
        {
            OperationSpec? operation = unit.Spec.Operation(operationKey);
            return operation == null ? null : new UnitCatalogEntry(unit.Spec, operation);
        }

        if (!unit.Spec.DeclaresOperations) return new UnitCatalogEntry(unit.Spec, null);
        OperationSpec? defaultOperation = unit.Spec.DefaultOperationSpec;
        return defaultOperation == null ? null : new UnitCatalogEntry(unit.Spec, defaultOperation);
    }

    /// <summary>按目录项建一步（默认参数 + 选中的 operation）。</summary>
    public static Step BuildStep(UnitCatalogEntry entry) =>
        BuildStep(entry.Spec.Key, entry.Operation?.Key);

    /// <summary>按单元键 + 操作建一步；operation 为空时用单元默认。</summary>
    public static Step BuildStep(string unitKey, string? operationKey) =>
        StepDefaults.Build(unitKey, operationKey);
}
