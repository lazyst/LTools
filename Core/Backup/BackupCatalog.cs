using System;
using System.Collections.Generic;
using System.Linq;

namespace LTools.Core;

/// <summary>备份导出页的展示分组（顺序固定）。</summary>
internal sealed class BackupItemGroup
{
    public string Key { get; init; } = "";
    public string Title { get; init; } = "";
}

/// <summary>
/// 一个可勾选的备份项：映射到数据根下互不重叠的配置域文件 / 目录 / 偏好文件。
/// <para>
/// 边界是自包含的「结构性引用闭环」：核心项包含配置与动作之间所有按 Id 相互引用的内容
/// （界面配置 / 热键 / 面板 / 触发 / 动作组 / 动作 / 全局子动作 / 自定义图标 / 资源目录 / 草稿）；
/// 其它项各自独占一个目录或一个脱敏偏好文件。项与项之间没有跨项结构依赖。
/// </para>
/// </summary>
internal sealed class BackupItemDef
{
    public string Id { get; init; } = "";
    public string Label { get; init; } = "";
    public string Detail { get; init; } = "";
    public string GroupKey { get; init; } = "";
    public bool DefaultChecked { get; init; }
    public int Version { get; init; } = 1;

    /// <summary>configs/ 下属于本项的域文件名（相对文件名）。</summary>
    public string[] ConfigFiles { get; init; } = Array.Empty<string>();

    /// <summary>数据根下属于本项的顶层目录名（相对目录名）。</summary>
    public string[] Dirs { get; init; } = Array.Empty<string>();

    /// <summary>数据根下属于本项的单文件（相对路径，斜杠分隔；仅 ai/api 偏好）。</summary>
    public string? PreferencePath { get; init; }

    public string DisplayName => Detail.Length == 0 ? Label : $"{Label}（{Detail}）";
}

/// <summary>备份项目录（唯一真源）：9 项固定顺序、默认勾选、文件/目录映射。</summary>
internal static class BackupCatalog
{
    public const string Core = "core";
    public const string Settings = "settings";
    public const string Guides = "guides";
    public const string State = "state";
    public const string Notes = "notes";
    public const string Ai = "ai";
    public const string Api = "api";
    public const string Captures = "captures";
    public const string Pins = "pins";

    public static readonly IReadOnlyList<BackupItemGroup> Groups = new[]
    {
        new BackupItemGroup { Key = "config", Title = "配置与动作" },
        new BackupItemGroup { Key = "content", Title = "内容与状态" },
        new BackupItemGroup { Key = "history", Title = "历史记录（体积较大，默认不选）" },
    };

    public static readonly IReadOnlyList<BackupItemDef> Items = new[]
    {
        new BackupItemDef
        {
            Id = Core,
            Label = "配置与动作",
            Detail = "配置 / 动作 / 子动作 / 图标 / 资源 / 草稿",
            GroupKey = "config",
            DefaultChecked = true,
            ConfigFiles = new[] { "ui.json", "hotkeys.json", "panel.json", "triggers.json", "actiongroups.json" },
            Dirs = new[] { "actions", "subactions", "icons", "resources", "staging" },
        },
        new BackupItemDef
        {
            Id = Settings,
            Label = "全局设置",
            Detail = "常规 / 悬浮偏好 / 键鼠回放",
            GroupKey = "config",
            DefaultChecked = true,
            ConfigFiles = new[] { "settings.json", "floating.json", "macros.json" },
        },
        new BackupItemDef
        {
            Id = Guides,
            Label = "操作指南",
            Detail = "guides/",
            GroupKey = "content",
            DefaultChecked = false,
            Dirs = new[] { "guides" },
        },
        new BackupItemDef
        {
            Id = State,
            Label = "跨动作状态",
            Detail = "state/（不含 worker.token）",
            GroupKey = "content",
            DefaultChecked = true,
            Dirs = new[] { "state" },
        },
        new BackupItemDef
        {
            Id = Notes,
            Label = "速记",
            Detail = "速记/",
            GroupKey = "content",
            DefaultChecked = true,
            Dirs = new[] { "速记" },
        },
        new BackupItemDef
        {
            Id = Ai,
            Label = "AI 接入偏好",
            Detail = "ai/mcp.json（脱敏）",
            GroupKey = "content",
            DefaultChecked = true,
            PreferencePath = "ai/mcp.json",
        },
        new BackupItemDef
        {
            Id = Api,
            Label = "本地接口偏好",
            Detail = "api/api.json（脱敏）",
            GroupKey = "content",
            DefaultChecked = true,
            PreferencePath = "api/api.json",
        },
        new BackupItemDef
        {
            Id = Captures,
            Label = "采集历史",
            Detail = "captures/",
            GroupKey = "history",
            DefaultChecked = false,
            Dirs = new[] { "captures" },
        },
        new BackupItemDef
        {
            Id = Pins,
            Label = "贴图历史",
            Detail = "pins/",
            GroupKey = "history",
            DefaultChecked = false,
            Dirs = new[] { "pins" },
        },
    };

    public static BackupItemDef? Find(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        return Items.FirstOrDefault(i => string.Equals(i.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    public static IReadOnlyList<BackupItemDef> Ordered(IEnumerable<string> ids)
    {
        var set = new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase);
        return Items.Where(i => set.Contains(i.Id)).ToList();
    }

    public static string GroupTitle(string key) =>
        Groups.FirstOrDefault(g => string.Equals(g.Key, key, StringComparison.OrdinalIgnoreCase))?.Title ?? key;
}

/// <summary>一次导入 / 导出的勾选项集合（固定按 catalog 顺序输出）。</summary>
internal sealed class BackupSelection
{
    private readonly HashSet<string> _ids;

    private BackupSelection(HashSet<string> ids) => _ids = ids;

    public static BackupSelection Default { get; } =
        FromKnown(BackupCatalog.Items.Where(i => i.DefaultChecked).Select(i => i.Id));

    public static BackupSelection All { get; } = FromKnown(BackupCatalog.Items.Select(i => i.Id));

    public static BackupSelection Empty { get; } = new(new HashSet<string>(StringComparer.OrdinalIgnoreCase));

    public static BackupSelection Of(params string[] ids) => Of((IEnumerable<string>)ids);

    public static BackupSelection Of(IEnumerable<string> ids)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string id in ids ?? Array.Empty<string>())
        {
            string trimmed = (id ?? "").Trim();
            if (trimmed.Length == 0) continue;
            if (BackupCatalog.Find(trimmed) == null)
                throw new ArgumentException("未知的备份项：" + trimmed);
            set.Add(BackupCatalog.Find(trimmed)!.Id);
        }
        return new BackupSelection(set);
    }

    public static bool TryParseCsv(string? text, out BackupSelection selection, out string? error)
    {
        error = null;
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in (text ?? "").Split(new[] { ',', '，' },
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            BackupItemDef? def = BackupCatalog.Find(raw);
            if (def == null)
            {
                error = "未知的备份项：" + raw;
                selection = Empty;
                return false;
            }
            set.Add(def.Id);
        }
        selection = new BackupSelection(set);
        return true;
    }

    public static BackupSelection ParseCsv(string? text)
    {
        if (!TryParseCsv(text, out BackupSelection selection, out string? error))
            throw new ArgumentException(error);
        return selection;
    }

    private static BackupSelection FromKnown(IEnumerable<string> ids) =>
        new(new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase));

    public bool IsEmpty => _ids.Count == 0;

    public int Count => _ids.Count;

    /// <summary>按 catalog 固定顺序返回选中的项 Id。</summary>
    public IReadOnlyList<string> Ids => BackupCatalog.Items
        .Where(i => _ids.Contains(i.Id))
        .Select(i => i.Id)
        .ToList();

    public IReadOnlyList<BackupItemDef> Items => BackupCatalog.Items
        .Where(i => _ids.Contains(i.Id))
        .ToList();

    public bool Contains(string? id) =>
        !string.IsNullOrWhiteSpace(id) && _ids.Contains(id.Trim());

    public override string ToString() => string.Join(",", Ids);
}
