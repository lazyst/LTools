using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LTools.Features;

namespace LTools.Views.Controls;

/// <summary>
/// 动作图标在列表 / 行内 / 磁贴里的统一口径（与 <c>docs/wpf.md</c> 的图标槽表一致）。
/// </summary>
/// <remarks>
/// 列表 / 磁贴 / 卡片里的图标一律 <see cref="ActionIconWeight.Regular"/>（只有紧凑磁贴 15 Bold），
/// 槽本身无填充、无边框；悬停 / 选中 / 禁用只由外层整块背景、边框、Opacity 表达。
/// 预览 chip（编辑器「基本」、简单动作、图标选择器默认目标 / 上传预览）保留浅灰底与边框，不走这里。
/// </remarks>
internal static class IconMetrics
{
    public const double PanelTileIcon = 24;
    public const double PanelTileSlot = 36;
    public const double CompactTileIcon = 15;
    public const double CompactTileSlot = 26;
    public const double SceneRowIcon = 12;
    public const double SceneRowSlot = 18;
    public const double StashCardIcon = 18;
    public const double StashCardSlot = 24;
    public const double TrayRowIcon = 16;
    public const double TrayRowSlot = 20;
    public const double ActionPoolRowIcon = 14;
    public const double ActionPoolRowSlot = 18;
    public const double PreviewChipIcon = 22;
    public const double PreviewChipSlot = 36;
    public const double PickerCellIcon = 20;
    public const double PickerCellSlot = 34;

    public const ActionIconWeight InlineWeight = ActionIconWeight.Regular;
}

/// <summary>
/// 透明图标槽工厂：收口「Border + SurfaceAlt + BorderBrush + ActionIconView」的重复。
/// </summary>
internal static class IconSlot
{
    /// <summary>建一个无填充、无边框、固定槽位的图标容器（子图标居中）。</summary>
    public static Border Create(ActionIconRef iconRef, double iconSize, double slotSize, Brush foreground,
        ActionIconWeight weight = ActionIconWeight.Regular)
    {
        return new Border
        {
            Width = slotSize,
            Height = slotSize,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new ActionIconView
            {
                IconRef = iconRef,
                Width = iconSize,
                Height = iconSize,
                Weight = weight,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = foreground,
            },
        };
    }
}
