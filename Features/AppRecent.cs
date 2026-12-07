using System;
using System.Collections.Generic;
using LTools.Config;
using LTools.Core;

namespace LTools.Features;

/// <summary>
/// 「选择应用 / 程序」的最近使用记录：<c>configs/ui.json</c> 的 <c>RecentApps</c>。
/// </summary>
/// <remarks>
/// 只用于选择器排序与「最近」标签，丢了不影响功能；写入走 <see cref="UiStore"/>，宿主是物理写者。
/// </remarks>
internal static class AppRecent
{
    /// <summary>最多记这么多条；再多也不占多少地方，但选择器首屏放不下。</summary>
    public const int Max = 12;

    public static IReadOnlyList<string> Read()
    {
        try
        {
            string path = string.IsNullOrWhiteSpace(ConfigStore.ConfigPath)
                ? ConfigLocator.FindPath()
                : ConfigStore.ConfigPath;
            return UiStore.Read(path).RecentApps ?? (IReadOnlyList<string>)Array.Empty<string>();
        }
        catch (Exception ex)
        {
            AppLog.Warn("App", $"读最近应用失败：{ex.Message}");
            return Array.Empty<string>();
        }
    }

    /// <summary>记一次使用：置顶、去重、只留 <see cref="Max"/> 条。</summary>
    public static void Touch(string target)
    {
        if (string.IsNullOrWhiteSpace(target)) return;

        try
        {
            UiStore.Modify(ui =>
            {
                List<string> list = ui.RecentApps ??= new List<string>();
                list.RemoveAll(x => string.Equals(x, target, StringComparison.OrdinalIgnoreCase));
                list.Insert(0, target);
                if (list.Count > Max) list.RemoveRange(Max, list.Count - Max);
            });
        }
        catch (Exception ex)
        {
            AppLog.Warn("App", $"记最近应用失败：{ex.Message}");
        }
    }
}
