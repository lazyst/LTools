using System;
using System.Collections.Generic;
using System.Windows.Media;
using LTools.Features;

namespace LTools.Core.SelfTest;

/// <summary>
/// 动作内置图标：60 个键的顺序 / 标签、Phosphor Bold Geometry 资源（Themes/ActionIcons.xaml）、
/// 未知键回退 app。只读资源与纯数据，不开窗口。
/// </summary>
internal static class ActionIconSuite
{
    private static readonly string[] ExpectedOrder =
    {
        "app", "file", "folder", "link", "terminal", "script", "note", "search", "magnifier", "pin",
        "help", "settings", "composite", "sub", "send", "keyboard", "mouse", "window", "record", "play",
        "pause", "stop", "return", "home", "back", "forward", "up", "refresh", "globe", "star",
        "calculator", "calendar", "clock", "camera", "mail", "contact", "phone", "message", "music", "video",
        "image", "print", "download", "upload", "save", "delete", "add", "edit", "copy", "paste",
        "filter", "text", "clickText", "confirm", "power", "noteRead", "list", "panel", "stash", "backup",
    };

    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("actionIcon", "图标目录：60 键顺序 / 标签 / 默认键 / 旧字形兼容", Catalog));
        cases.Add(new("actionIcon", "Phosphor 资源：60 键都有冻结的非空 StreamGeometry", Geometry));
        cases.Add(new("actionIcon", "图标解析：空值 / 未知键回退 app", Fallback));
    }

    private static void Catalog()
    {
        Check.Equal(60, IconCatalog.Names.Count, "60 个图标键");
        Check.Equal(ExpectedOrder.Length, IconCatalog.Names.Count, "目录与断言键数一致");
        for (int i = 0; i < ExpectedOrder.Length; i++)
            Check.Equal(ExpectedOrder[i], IconCatalog.Names[i], $"第 {i + 1} 个键的顺序与名称不变");
        Check.Equal("app", IconCatalog.Default, "默认键 app");
        Check.Equal("app", IconCatalog.Names[0], "app 是第一个键");

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string key in IconCatalog.Names)
        {
            Check.True(seen.Add(key), $"键 {key} 不重复");
            Check.False(string.IsNullOrWhiteSpace(IconCatalog.LabelOf(key)), $"{key} 有中文标签");
            Check.True(IconCatalog.Contains(key), $"{key} 被 Contains 收录");
        }

        Check.True(IconCatalog.Contains(IconCatalog.Missing), "缺失引用兜底键在目录里");
        Check.False(IconCatalog.Contains(null), "null 不是图标键");
        Check.False(IconCatalog.Contains(""), "空串不是图标键");
        Check.False(IconCatalog.Contains("no-such-icon"), "未知键不是图标键");
        Check.Equal("代码", IconCatalog.LabelOf("script"), "script 显示名");
        Check.Equal("应用 / 窗口", IconCatalog.LabelOf("app"), "app 显示名");
        Check.Equal("", IconCatalog.LabelOf("no-such-icon"), "未知键标签为空");

        // 未迁移的 12px 菜单 / 动作单元工具箱还走旧 MDL2 字形，回退口径保持 app。
        Check.True(IconCatalog.TryGet("app", out string? glyph), "旧字形仍能取到 app");
        Check.False(string.IsNullOrEmpty(glyph), "旧 app 字形非空");
        Check.False(IconCatalog.TryGet("no-such-icon", out string? missing), "旧字形不认未知键");
        Check.Equal(null, missing, "未知键旧字形为 null");
        Check.Equal(IconCatalog.GetGlyph("app"), IconCatalog.GetGlyph("no-such-icon"), "旧字形未知键回退 app");
    }

    private static void Geometry()
    {
        int resolved = 0;
        foreach (string key in IconCatalog.Names)
        {
            Check.True(ActionIconResolver.TryResolve(key, out Geometry? geometry), $"{key} 能解析到几何");
            if (geometry == null) continue;

            Check.True(geometry is StreamGeometry, $"{key} 是 StreamGeometry");
            Check.True(geometry.IsFrozen, $"{key} 几何已冻结");
            Check.False(geometry.Bounds.IsEmpty, $"{key} 几何边界非空");
            Check.True(geometry.Bounds.Width > 0 && geometry.Bounds.Height > 0,
                $"{key} 几何宽高大于 0（{geometry.Bounds.Width}×{geometry.Bounds.Height}）");
            if (geometry is StreamGeometry stream)
                Check.Equal(FillRule.Nonzero, stream.FillRule, $"{key} 使用 Nonzero 填充规则");
            Check.True(geometry.Bounds.Left >= -0.5 && geometry.Bounds.Top >= -0.5 &&
                       geometry.Bounds.Right <= 256.5 && geometry.Bounds.Bottom <= 256.5,
                $"{key} 几何落在 256×256 viewBox 内");
            resolved++;
        }

        Check.Equal(60, resolved, "60 个键全部解析到几何");
    }

    private static void Fallback()
    {
        Geometry app = ActionIconResolver.Resolve("app");
        Check.True(ActionIconResolver.TryResolve("app", out Geometry? direct), "app 可直接解析");
        Check.True(ReferenceEquals(app, direct), "app 解析返回同一份冻结几何");

        Check.True(ReferenceEquals(app, ActionIconResolver.Resolve(null)), "null 回退 app");
        Check.True(ReferenceEquals(app, ActionIconResolver.Resolve("")), "空串回退 app");
        Check.True(ReferenceEquals(app, ActionIconResolver.Resolve("no-such-icon")), "未知键回退 app");
        Check.False(ActionIconResolver.TryResolve("no-such-icon", out Geometry? unknown), "未知键 TryResolve 为 false");
        Check.Equal(null, unknown, "未知键 TryResolve 不返回几何");
        Check.False(ActionIconResolver.TryResolve(null, out _), "null TryResolve 为 false");
    }
}
