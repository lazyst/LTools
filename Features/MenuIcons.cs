using System;
using System.Collections.Generic;
using System.Windows.Controls;

namespace LTools.Features;

/// <summary>
/// 给右键菜单项套上内置图标（<see cref="IconCatalog.GlyphFont"/> 的 12px 字形）。
/// </summary>
/// <remarks>
/// <para>
/// 两类键共用一份入口：先是菜单命令词表（新建 / 编辑 / 复制 / 删除 / 设置 / 移动…），
/// 查不到再回退 <see cref="IconCatalog"/> 的动作图标键与动作单元图标键（脚本动作的
/// <c>[ActionMenu(Icon = "delete")]</c>、内置功能项、插入动作单元子菜单走这一条）。
/// 都不认识就保持纯文字（槽位仍留空，文字不跳动）。
/// </para>
/// <para>
/// 只设 <see cref="MenuItem.Icon"/>；渲染由主题里的 <c>MenuItem</c> 模板负责
/// （14px 居中、继承 MenuItem.Foreground → 危险项自动红、禁用自动灰）。
/// </para>
/// </remarks>
internal static class MenuIcons
{
    /// <summary>菜单命令语义键 → 12px 字形。只收确定的字形，避免出现方框。</summary>
    private static readonly Dictionary<string, string> CommandGlyphs = new(StringComparer.Ordinal)
    {
        ["new"] = "\uE710",
        ["add"] = "\uE710",
        ["edit"] = "\uE70F",
        ["rename"] = "\uE70F",
        ["delete"] = "\uE74D",
        ["remove"] = "\uE738",
        ["copy"] = "\uE8C8",
        ["paste"] = "\uE77F",
        ["cut"] = "\uE8C6",
        ["folder"] = "\uE8B7",
        ["open"] = "\uE8B7",
        ["save"] = "\uE74E",
        ["refresh"] = "\uE72C",
        ["settings"] = "\uE713",
        ["search"] = "\uE721",
        ["play"] = "\uE768",
        ["run"] = "\uE768",
        ["stop"] = "\uE71A",
        ["pause"] = "\uE769",
        ["record"] = "\uE7C8",
        ["pin"] = "\uE740",
        ["close"] = "\uE711",
        ["check"] = "\uE73E",
        ["confirm"] = "\uE73E",
        ["window"] = "\uE8A7",
        ["float"] = "\uE8A7",
        ["image"] = "\uE8B9",
        ["globe"] = "\uE774",
        ["script"] = "\uE943",
        ["combo"] = "\uE72C",
        ["sub"] = "\uE8F1",
        ["stash"] = "\uE8F1",
        ["merge"] = "\uE8F1",
        ["list"] = "\uE8FD",
        ["panel"] = "\uE8A9",
        ["import"] = "\uE896",
        ["export"] = "\uE898",
        ["download"] = "\uE896",
        ["upload"] = "\uE898",
        ["undo"] = "\uE7A7",
        ["redo"] = "\uE7A6",
        ["selectAll"] = "\uE8B3",
        ["info"] = "\uE946",
        ["move"] = "\uE8DE",
        ["up"] = "\uE74A",
        ["down"] = "\uE74B",
        ["keyboard"] = "\uE765",
        ["trigger"] = "\uE823",
        ["clock"] = "\uE823",
        ["app"] = "\uE737",
        ["power"] = "\uE7E8",
        ["help"] = "\uE897",
        ["star"] = "\uE734",
    };

    /// <summary>按语义键 / 动作图标键取 12px MDL2 字形；不认识返回 false。</summary>
    internal static bool TryGetGlyph(string? icon, out string? glyph)
    {
        if (string.IsNullOrWhiteSpace(icon))
        {
            glyph = null;
            return false;
        }

        string key = icon.Trim();
        if (CommandGlyphs.TryGetValue(key, out string? command))
        {
            glyph = command;
            return true;
        }

        return IconCatalog.TryGet(key, out glyph);
    }

    /// <summary>按动作单元图标键取字形；认不出回退默认动作图标字形（动作单元工具箱共用）。</summary>
    public static string GetGlyph(string? icon) =>
        TryGetGlyph(icon, out string? glyph) ? glyph! : IconCatalog.GetGlyph(IconCatalog.Default);

    /// <summary>图标名认识就加字形；空 / 不认识保持纯文字。</summary>
    public static void Apply(MenuItem item, string? icon)
    {
        if (!TryGetGlyph(icon, out string? glyph)) return;

        item.Icon = new TextBlock
        {
            Text = glyph ?? "",
            FontFamily = IconCatalog.GlyphFont,
            FontSize = 12,
            VerticalAlignment = System.Windows.VerticalAlignment.Center,
        };
    }
}
