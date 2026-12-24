using System;
using System.Collections.Generic;
using System.Windows.Media;

namespace LTools.Features;

/// <summary>
/// 内置动作图标目录：60 个语义键（顺序固定）+ 中文显示名，默认键 <see cref="Default"/> = "app"。
/// 动作 / 组合动作 / 简单动作的内置图标由 Phosphor Bold / Regular 矢量渲染（<c>Themes/ActionIcons.xaml</c> Bold、
/// <c>Themes/ActionIconsRegular.xaml</c> Regular，按 <c>ActionIconView.Weight</c> 选择，<see cref="ActionIconResolver"/> +
/// <c>ActionIconView</c>）；自定义图标 <c>custom:&lt;sha16&gt;</c> 与
/// 目标类简单动作的 <c>target</c> 由解析器另行处理。本类管动作图标键、旧字形映射（含动作单元专用键）与字形字体。
/// </summary>
/// <remarks>
/// <see cref="GetGlyph"/> / <see cref="TryGet"/> 保留给未替换的渲染点：动作单元工具箱与 12px
/// 菜单字形用 <see cref="GlyphFont"/>（Win11 优先 Segoe Fluent Icons，缺失回退 Segoe MDL2 Assets）。
/// 动作单元图标键另走 <see cref="_unitGlyphs"/>，不进 60 个动作图标键与选择器。
/// 画动作图标不要再用 <see cref="GetGlyph"/>。
/// </remarks>
internal static class IconCatalog
{
    /// <summary>
    /// 旧字形字体：Win11 优先 Segoe Fluent Icons，Win10 / 缺字体时回退 Segoe MDL2 Assets。
    /// 不能只写 MDL2：Win11 26H2 的 MDL2 中 E8B7 是空白页而非文件夹，分类菜单会显示成空方框。
    /// </summary>
    public static FontFamily GlyphFont { get; } = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private sealed record Entry(string Key, string Label, string Glyph);

    private static readonly Entry[] _entries =
    {
        // —— 动作类型常用 ——
        new("app",        "应用 / 窗口",   "\uE737"),
        new("file",       "文档",          "\uE8A5"),
        new("folder",     "文件夹",        "\uE8B7"),
        new("link",       "链接",          "\uE71B"),
        new("terminal",   "终端",          "\uE756"),
        new("script",     "代码",          "\uE943"),
        new("note",       "速记 / 编辑",   "\uE70B"),
        new("search",     "搜索",          "\uE721"),
        new("magnifier",  "放大镜",        "\uE714"),
        new("pin",        "固定",          "\uE740"),
        new("help",       "帮助",          "\uE897"),
        new("settings",   "设置",          "\uE713"),
        new("composite",  "流程 / 刷新",   "\uE72C"),
        new("sub",        "子动作 / 库",   "\uE8F1"),
        new("send",       "发送",          "\uE724"),
        new("keyboard",   "键盘",          "\uE765"),
        new("mouse",      "鼠标",          "\uE962"),
        new("window",     "新窗口",        "\uE8A7"),
        new("record",     "录制",          "\uE7C8"),
        new("play",       "播放",          "\uE768"),
        new("pause",      "暂停",          "\uE769"),
        new("stop",       "停止",          "\uE71A"),
        new("return",     "返回 / 回车",   "\uE72B"),

        // —— 通用导航 ——
        new("home",       "主页",          "\uE80F"),
        new("back",       "后退",          "\uE72B"),
        new("forward",    "前进",          "\uE72A"),
        new("up",         "向上",          "\uE74A"),
        new("refresh",    "刷新",          "\uE72C"),
        new("globe",      "网络 / 地球",   "\uE774"),

        // —— 工具 / 应用 ——
        new("star",       "星标",          "\uE734"),
        new("calculator", "计算器",        "\uE1D0"),
        new("calendar",   "日历",          "\uE787"),
        new("clock",      "时钟",          "\uE823"),
        new("camera",     "相机",          "\uE722"),
        new("mail",       "邮件",          "\uE715"),
        new("contact",    "联系人",        "\uE77B"),
        new("phone",      "电话",          "\uE717"),
        new("message",    "消息",          "\uE8BD"),
        new("music",      "音乐",          "\uE8D6"),
        new("video",      "视频",          "\uE8B2"),
        new("image",      "图片",          "\uE8B9"),
        new("print",      "打印",          "\uE749"),

        // —— 文件操作 ——
        new("download",   "下载",          "\uE896"),
        new("upload",     "上传",          "\uE898"),
        new("save",       "保存",          "\uE105"),
        new("delete",     "删除",          "\uE74D"),
        new("add",        "添加",          "\uE710"),
        new("edit",       "编辑",          "\uE70F"),
        new("copy",       "复制",          "\uE8C8"),
        new("paste",      "粘贴",          "\uE77F"),

        // —— 其他 ——
        new("filter",     "筛选",          "\uE71C"),
        new("text",       "文本",          "\uE8D2"),
        new("clickText",  "点选",          "\uE7C9"),
        new("confirm",    "确认",          "\uE73E"),
        new("power",      "电源",          "\uE7E8"),

        // —— LTools 功能（速记 / 共享 / 面板 / 暂存区 / 备份） ——
        new("noteRead",   "读速记",        "\uE70B"),
        new("list",       "清单",          "\uE8FD"),
        new("panel",      "面板",          "\uE8A9"),
        new("stash",      "暂存区",        "\uE8F1"),
        new("backup",     "备份",          "\uE78C"),
    };

    /// <summary>
    /// 动作单元自己的图标键（<see cref="Core.Actions.UnitSpec.Icon"/>）→ 旧字形；不进 <see cref="Names"/> 与动作图标选择器。
    /// 已收录在 60 个动作图标键里的单元图标不重复列在这里。
    /// </summary>
    private static readonly Dictionary<string, string> _unitGlyphs = new(StringComparer.Ordinal)
    {
        ["break"] = "\uE777",
        ["calc"] = "\uE1D0",
        ["clipboard"] = "\uE77F",
        ["color"] = "\uE790",
        ["continue"] = "\uE72A",
        ["crop"] = "\uE7A8",
        ["cursor"] = "\uE7C9",
        ["files"] = "\uE838",
        ["findText"] = "\uE721",
        ["foreach"] = "\uE8FD",
        ["foreground"] = "\uE8A7",
        ["hourglass"] = "\uE916",
        ["if"] = "\uE8AB",
        ["imageClick"] = "\uE8B9",
        ["input"] = "\uE961",
        ["macro"] = "\uE7C8",
        ["network"] = "\uE774",
        ["ocr"] = "\uE8FE",
        ["pickPoint"] = "\uE8B0",
        ["process"] = "\uE9F3",
        ["read"] = "\uE7C3",
        ["repeat"] = "\uE72C",
        ["selection"] = "\uE8B3",
        ["set"] = "\uE713",
        ["toast"] = "\uE8BD",
        ["warning"] = "\uE7BA",
        ["while"] = "\uE895",
        ["windowAction"] = "\uE8A7",
    };

    private static readonly Dictionary<string, Entry> _byKey;
    private static readonly Dictionary<string, string> _glyphs;
    private static readonly string[] _names;

    static IconCatalog()
    {
        _byKey = new Dictionary<string, Entry>(_entries.Length, StringComparer.Ordinal);
        _glyphs = new Dictionary<string, string>(_entries.Length, StringComparer.Ordinal);
        _names = new string[_entries.Length];
        for (int i = 0; i < _entries.Length; i++)
        {
            Entry entry = _entries[i];
            _byKey.Add(entry.Key, entry);
            _glyphs.Add(entry.Key, entry.Glyph);
            _names[i] = entry.Key;
        }
    }

    /// <summary>默认图标键（动作未指定图标、或未知键回退时使用）。</summary>
    public const string Default = "app";

    /// <summary>缺失引用（引用的动作已删除）时显示的内置图标键；调用方用 DangerBrush 着色。</summary>
    public const string Missing = "help";

    /// <summary>全部图标名称（顺序固定，供 IconPicker 与 ActionIcons.xaml 的键核对）。</summary>
    public static IReadOnlyList<string> Names => _names;

    /// <summary>是不是已收录的图标键。</summary>
    public static bool Contains(string? name) =>
        !string.IsNullOrEmpty(name) && _byKey.ContainsKey(name);

    /// <summary>图标的中文显示名；未知键返回空串。</summary>
    public static string LabelOf(string? name) =>
        !string.IsNullOrEmpty(name) && _byKey.TryGetValue(name, out Entry? entry) ? entry.Label : "";

    /// <summary>按名称取旧字形（动作单元工具箱 / 12px 菜单）；找不到返回默认键字形。</summary>
    public static string GetGlyph(string? name) =>
        TryGet(name ?? "", out string? glyph) ? glyph! : _glyphs[Default];

    /// <summary>尝试取旧字形（动作图标键与动作单元图标键；<c>MenuIcons</c> 与工具箱共用）；未知键返回 false。</summary>
    public static bool TryGet(string name, out string? glyph)
    {
        if (string.IsNullOrEmpty(name))
        {
            glyph = null;
            return false;
        }

        if (_glyphs.TryGetValue(name, out string? g) || _unitGlyphs.TryGetValue(name, out g))
        {
            glyph = g;
            return true;
        }

        glyph = null;
        return false;
    }
}
