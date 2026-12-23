using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using LTools.Core.Apps;
using LTools.Core.Storage;
using LTools.Features.Panel;

namespace LTools.Features;

/// <summary>
/// 动作图标解析计划：同步部分只算回退内置键 +（目标类简单动作）待后台提取的 shell 图标查询 +
/// <c>custom:&lt;sha16&gt;</c> 对应的规范化 PNG 路径。目标键 / 自定义键的 <c>Query == null</c>
/// 表示目标不存在或直接显示回退。
/// </summary>
internal readonly record struct ActionIconTargetPlan(string FallbackKey, bool TargetRequested,
    ShellIconQuery? Query, string? CustomPath = null, string? CustomSha16 = null);

/// <summary>动作内置矢量字重：Bold 用于紧凑磁贴与 ≤18px 的密集位置，Regular 用于面板常规磁贴、选择器和预览。</summary>
public enum ActionIconWeight
{
    Bold,
    Regular,
}

/// <summary>
/// 动作图标解析：图标键 → 内置 Phosphor Bold / Regular 矢量（<c>Themes/ActionIcons.xaml</c> /
/// <c>Themes/ActionIconsRegular.xaml</c>）、自定义图标（<c>icons/</c> 里的规范化 PNG）或目标类简单动作的
/// shell 图标计划。空值 / 未知键一律回退 <see cref="IconCatalog.Default"/>（"app"）。
/// </summary>
/// <remarks>
/// <para>
/// 解析顺序：<c>target</c>（仅目标类简单动作有效）→ shell 图标 + 回退链；<c>custom:&lt;sha16&gt;</c> →
/// <c>icons/</c> 里的规范化 PNG 位图（缺失 / 坏图回退内置：简单动作回退其种类内置键，其余回退 app）；
/// 内置键 → Phosphor 矢量（按字重取几何，缺 Regular 资源回退 Bold，再回退 app）；未知键 → app。
/// 目标图标异步提取与缓存由 <c>Views/AppIcons</c> 负责，自定义位图由 <c>Views/CustomIconCache</c>
/// 加载冻结，本类只做不碰界面资源的计划 / 回退。
/// </para>
/// <para>
/// 两个字重各是一份编译进程序集的 WPF ResourceDictionary，每个键是 256×256 viewBox 的
/// <see cref="Geometry"/>；加载时复制一份并设置 <see cref="FillRule.Nonzero"/>（SVG 默认填充规则）后冻结，
/// 运行期只做绘制。
/// </para>
/// </remarks>
internal static class ActionIconResolver
{
    private const string BoldResourceUri = "pack://application:,,,/LTools;component/Themes/ActionIcons.xaml";
    private const string RegularResourceUri = "pack://application:,,,/LTools;component/Themes/ActionIconsRegular.xaml";

    private static readonly Lazy<IReadOnlyDictionary<string, Geometry>> BoldGeometries =
        new(() => Load(BoldResourceUri, required: true), LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Lazy<IReadOnlyDictionary<string, Geometry>> RegularGeometries =
        new(() => Load(RegularResourceUri, required: false), LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>按字重解析内置键；未知 / 空值回退默认（app）几何，Regular 缺失时回退 Bold。目标键没有上下文也回退 app。</summary>
    public static Geometry Resolve(string? key, ActionIconWeight weight) =>
        ResolveCore(key, weight, BoldGeometries.Value, RegularGeometries.Value);

    /// <summary>按完整图标引用与字重解析要绘制的回退 / 内置几何（目标类先走目标回退链，shell 图标就绪后由控件替换）。</summary>
    public static Geometry Resolve(ActionIconRef icon, ActionIconWeight weight) =>
        Resolve(FallbackKey(icon), weight);

    /// <summary>只解析已收录的内置键（Regular 缺失时回退 Bold）；未知 / 空值返回 false（geometry 为 null）。</summary>
    public static bool TryResolve(string? key, ActionIconWeight weight, out Geometry? geometry)
    {
        geometry = null;
        if (string.IsNullOrEmpty(key)) return false;

        if (weight == ActionIconWeight.Regular && RegularGeometries.Value.TryGetValue(key, out Geometry? regular))
        {
            geometry = regular;
            return true;
        }

        if (BoldGeometries.Value.TryGetValue(key, out Geometry? bold))
        {
            geometry = bold;
            return true;
        }

        return false;
    }

    /// <summary>按字重选择几何：请求字重缺该键时回退 Bold，最终回退 app；供自测验证缺资源场景。</summary>
    internal static Geometry ResolveCore(string? key, ActionIconWeight weight,
        IReadOnlyDictionary<string, Geometry> bold, IReadOnlyDictionary<string, Geometry>? regular)
    {
        bool useRegular = weight == ActionIconWeight.Regular && regular != null;
        IReadOnlyDictionary<string, Geometry> preferred = useRegular ? regular! : bold;

        if (!string.IsNullOrEmpty(key) && preferred.TryGetValue(key, out Geometry? found))
            return found;

        if (!string.IsNullOrEmpty(key) && useRegular && bold.TryGetValue(key, out found))
            return found;

        if (preferred.TryGetValue(IconCatalog.Default, out Geometry? app))
            return app;

        if (useRegular && bold.TryGetValue(IconCatalog.Default, out app))
            return app;

        throw new InvalidOperationException("动作图标资源缺少默认图标「" + IconCatalog.Default + "」。");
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

        if (IconStore.IsCustomLike(key))
            return KindFallback(icon);

        return IconCatalog.Contains(key) ? key : IconCatalog.Default;
    }

    /// <summary>简单动作上下文的内置回退键；没有种类上下文回退 app。</summary>
    private static string KindFallback(ActionIconRef icon)
    {
        SimpleActions.Kind? kind = SimpleActions.Find(icon.TargetKind);
        return kind != null ? kind.Icon : IconCatalog.Default;
    }

    /// <summary>目标类简单动作的 shell 图标 / 自定义图标计划；普通内置键返回空计划（直接画内置矢量）。</summary>
    internal static ActionIconTargetPlan Plan(ActionIconRef icon)
    {
        string key = (icon.Key ?? "").Trim();
        string fallback = FallbackKey(icon);

        if (IconStore.IsCustomLike(key))
        {
            if (IconStore.TryParse(key, out string sha16))
                return new ActionIconTargetPlan(fallback, TargetRequested: false, Query: null,
                    IconStore.FindPath(sha16), sha16);
            return new ActionIconTargetPlan(fallback, TargetRequested: false, Query: null);
        }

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

    private static IReadOnlyDictionary<string, Geometry> Load(string resourceUri, bool required)
    {
        ResourceDictionary resources;
        try
        {
            resources = new ResourceDictionary
            {
                Source = new Uri(resourceUri, UriKind.Absolute),
            };
        }
        catch (Exception) when (!required)
        {
            // Regular 资源缺失不阻塞启动：解析时逐键回退 Bold，最后回退 app。
            return new Dictionary<string, Geometry>(0, StringComparer.Ordinal);
        }

        var map = new Dictionary<string, Geometry>(IconCatalog.Names.Count, StringComparer.Ordinal);
        foreach (string key in IconCatalog.Names)
        {
            if (!resources.Contains(key))
            {
                // Bold 必须完整；Regular 缺某个键时不阻塞，解析时按该键回退 Bold。
                if (required)
                    throw new InvalidOperationException($"动作图标资源缺少内置图标「{key}」：{resourceUri}");
                continue;
            }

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

        if (required && !map.ContainsKey(IconCatalog.Default))
            throw new InvalidOperationException($"动作图标资源缺少默认图标「{IconCatalog.Default}」：{resourceUri}");
        return map;
    }
}
