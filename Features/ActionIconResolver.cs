using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Media;

namespace LTools.Features;

/// <summary>
/// 动作图标解析：图标键 → 内置 Phosphor Bold 矢量（<c>Themes/ActionIcons.xaml</c>）。
/// 空值 / 未知键一律回退 <see cref="IconCatalog.Default"/>（"app"），与 <see cref="IconCatalog.GetGlyph"/>
/// 的旧回退口径一致。
/// </summary>
/// <remarks>
/// <para>
/// 资源是编译进程序集的 WPF ResourceDictionary，每个键是 256×256 viewBox 的 <see cref="Geometry"/>；
/// 加载时复制一份并设置 <see cref="FillRule.Nonzero"/>（SVG 默认填充规则）后冻结，运行期只做绘制。
/// </para>
/// <para>
/// P2 的自定义位图（<c>custom:&lt;sha16&gt;</c>）与 P3 的目标默认 shell 图标（<c>"target"</c>）
/// 后续在这一层接入；本阶段只解析内置键。
/// </para>
/// </remarks>
internal static class ActionIconResolver
{
    private const string ResourceUri = "pack://application:,,,/LTools;component/Themes/ActionIcons.xaml";

    private static readonly Lazy<IReadOnlyDictionary<string, Geometry>> Geometries =
        new(Load, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>解析图标键；未知或空值返回默认（app）几何。</summary>
    public static Geometry Resolve(string? key)
    {
        IReadOnlyDictionary<string, Geometry> map = Geometries.Value;
        return !string.IsNullOrEmpty(key) && map.TryGetValue(key, out Geometry? geometry)
            ? geometry
            : map[IconCatalog.Default];
    }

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
