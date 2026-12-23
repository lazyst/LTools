using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using LTools.Core.Apps;
using LTools.Features.Panel;

namespace LTools.Features;

/// <summary>
/// 动作图标解析计划：同步部分只算回退内置键 +（目标类简单动作）待后台提取的 shell 图标查询。
/// <c>TargetRequested</c> 为目标键且种类合法；<c>Query == null</c> 表示目标为空 / 不存在，直接显示回退并在编辑表单提示。
/// </summary>
internal readonly record struct ActionIconTargetPlan(string FallbackKey, bool TargetRequested, ShellIconQuery? Query);

/// <summary>
/// 动作图标解析：图标键 → 内置 Phosphor Bold 矢量（<c>Themes/ActionIcons.xaml</c>）或目标类简单动作的 shell 图标计划。
/// 空值 / 未知键一律回退 <see cref="IconCatalog.Default"/>（"app"）。
/// </summary>
/// <remarks>
/// <para>
/// 解析顺序：<c>target</c>（仅目标类简单动作有效）→ shell 图标 + 回退链；内置键 → Phosphor 矢量；
/// 未知键 → app。目标图标异步提取与缓存由 <c>Views/AppIcons</c> 负责，本类只做不碰 shell 的计划 / 回退。
/// </para>
/// <para>
/// 资源是编译进程序集的 WPF ResourceDictionary，每个键是 256×256 viewBox 的 <see cref="Geometry"/>；
/// 加载时复制一份并设置 <see cref="FillRule.Nonzero"/>（SVG 默认填充规则）后冻结，运行期只做绘制。
/// </para>
/// <para>
/// P2 的自定义位图（<c>custom:&lt;sha16&gt;</c> → <c>icons/</c>）在 <see cref="FallbackKey"/> 与
/// <see cref="Plan"/> 的未知键分支之前接入：先尝试位图引用与存在性检查，缺失同样回退内置 app。
/// 本阶段不写任何 <c>custom:</c> 分支。
/// </para>
/// </remarks>
internal static class ActionIconResolver
{
    private const string ResourceUri = "pack://application:,,,/LTools;component/Themes/ActionIcons.xaml";

    private static readonly Lazy<IReadOnlyDictionary<string, Geometry>> Geometries =
        new(Load, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>解析图标键（内置键）；未知 / 空值返回默认（app）几何。目标键没有上下文也回退 app。</summary>
    public static Geometry Resolve(string? key)
    {
        IReadOnlyDictionary<string, Geometry> map = Geometries.Value;
        return !string.IsNullOrEmpty(key) && map.TryGetValue(key, out Geometry? geometry)
            ? geometry
            : map[IconCatalog.Default];
    }

    /// <summary>按完整图标引用解析要绘制的回退 / 内置几何（目标类先走目标回退链，shell 图标就绪后由控件替换）。</summary>
    public static Geometry Resolve(ActionIconRef icon) => Resolve(FallbackKey(icon));

    /// <summary>只解析已收录的内置键；未知 / 空值返回 false（geometry 为 null）。</summary>
    public static bool TryResolve(string? key, out Geometry? geometry)
    {
        if (!string.IsNullOrEmpty(key) && Geometries.Value.TryGetValue(key, out Geometry? found))
        {
            geometry = found;
            return true;
        }

        geometry = null;
        return false;
    }

    /// <summary>图标引用同步部分使用的内置图标键：目标键按目标种类 / 值走回退链，不合法或未知一律 app。</summary>
    public static string FallbackKey(ActionIconRef icon)
    {
        string? key = icon.Key;
        if (string.IsNullOrWhiteSpace(key)) return IconCatalog.Default;

        if (string.Equals(key.Trim(), SimpleActions.TargetIcon, StringComparison.Ordinal))
        {
            SimpleActions.Kind? kind = SimpleActions.Find(icon.TargetKind);
            if (kind != null && SimpleActions.IsTargetKind(kind))
                return SimpleActions.FallbackIcon(kind, icon.Target);
            return IconCatalog.Default;
        }

        // P2 自定义图标接入点：custom:<sha16> → icons/<file>.png，缺失回退 app。
        return IconCatalog.Contains(key) ? key : IconCatalog.Default;
    }

    /// <summary>目标类简单动作的 shell 图标计划；非目标键 / 非目标种类返回空计划（直接画内置矢量）。</summary>
    internal static ActionIconTargetPlan Plan(ActionIconRef icon)
    {
        string fallback = FallbackKey(icon);
        string key = (icon.Key ?? "").Trim();
        if (!string.Equals(key, SimpleActions.TargetIcon, StringComparison.Ordinal))
            return new ActionIconTargetPlan(fallback, TargetRequested: false, Query: null);

        SimpleActions.Kind? kind = SimpleActions.Find(icon.TargetKind);
        if (kind == null || !SimpleActions.IsTargetKind(kind))
            return new ActionIconTargetPlan(fallback, TargetRequested: false, Query: null);

        string target = (icon.Target ?? "").Trim().Trim('"');
        ShellIconQuery? query = BuildTargetQuery(kind, target);
        return new ActionIconTargetPlan(fallback, TargetRequested: true, Query: query);
    }

    private static ShellIconQuery? BuildTargetQuery(SimpleActions.Kind kind, string target)
    {
        if (target.Length == 0) return null;

        switch (kind.Key)
        {
            case SimpleActions.OpenFile:
                return ShellIconCache.ForExistingFile(target, ShellIconCache.ActionSize);

            case SimpleActions.OpenFolder:
                return ShellIconCache.ForFolder(target, ShellIconCache.ActionSize);

            case SimpleActions.LaunchApp:
                if (target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
                    return ShellIconCache.ForShellItem(target, ShellIconCache.ActionSize);
                return ShellIconCache.ForExistingFile(target, ShellIconCache.ActionSize);

            default:
                return null;
        }
    }

    private static IReadOnlyDictionary<string, Geometry> Load()
    {
        var resources = new ResourceDictionary
        {
            Source = new Uri(ResourceUri, UriKind.Absolute),
        };
        var map = new Dictionary<string, Geometry>(IconCatalog.Names.Count, StringComparer.Ordinal);
        foreach (string key in IconCatalog.Names)
        {
            if (resources[key] is not StreamGeometry stream || stream.Bounds.IsEmpty ||
                stream.Bounds.Width <= 0 || stream.Bounds.Height <= 0)
            {
                continue;
            }

            // Geometry 资源由字符串转换得到时默认 EvenOdd 且已冻结；复制一份改成 SVG 的 Nonzero 再冻结。
            var geometry = (StreamGeometry)stream.Clone();
            geometry.FillRule = FillRule.Nonzero;
            geometry.Freeze();
            map[key] = geometry;
        }

        if (!map.ContainsKey(IconCatalog.Default))
            throw new InvalidOperationException($"动作图标资源缺少默认图标「{IconCatalog.Default}」：{ResourceUri}");
        return map;
    }
}
