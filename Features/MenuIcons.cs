using System.Windows.Controls;
using System.Windows.Media;

namespace LTools.Features;

/// <summary>
/// 给右键菜单项套上内置图标（<see cref="IconCatalog"/> 的 Segoe MDL2 字形）。
/// </summary>
/// <remarks>
/// 只有脚本动作的 <c>[ActionMenu(Icon = "delete")]</c> 用到：面板与悬浮菜单的其它条目
/// 一直是纯文字，这里不改变它们的样式。
/// </remarks>
internal static class MenuIcons
{
    private static readonly FontFamily GlyphFont = new("Segoe MDL2 Assets");

    /// <summary>图标名认识就加字形；空 / 不认识保持纯文字。</summary>
    public static void Apply(MenuItem item, string? icon)
    {
        if (string.IsNullOrWhiteSpace(icon) || !IconCatalog.TryGet(icon.Trim(), out string? glyph))
            return;

        item.Icon = new TextBlock
        {
            Text = glyph ?? "",
            FontFamily = GlyphFont,
            FontSize = 12,
            VerticalAlignment = System.Windows.VerticalAlignment.Center,
        };
    }
}
