using System;
using System.Collections.Generic;
using System.Linq;
using LTools.Config;
using LTools.Features.Builtin;

namespace LTools.Features.Tray;

/// <summary>
/// 托盘菜单的条目目录：默认菜单、托盘专用命令、标签解析与归一化都只在这里写一份。
/// </summary>
/// <remarks>
/// <para>
/// 普通条目直接引用 <see cref="FeatureCatalog"/>（内置功能）或 <see cref="ActionRegistry"/>（动作）；
/// 只有「截图子菜单 / 运行中的动作 / 关闭悬浮 / 暂停触发 / 超级面板开关」这些托盘固有入口
/// 才登记为 <see cref="TrayCommand"/>。截图子菜单里面仍由
/// <see cref="FeatureCatalog.CaptureMenuOrder"/> 生成，和面板「内置功能」同源。
/// </para>
/// <para>
/// **「退出 LTools」不在这份列表里**：它固定在菜单最后、不可删除，防止把菜单删空的用户
/// 找不到退出入口。空列表是合法的，菜单就只剩这一项。
/// </para>
/// </remarks>
internal static class TrayMenuCatalog
{
    /// <summary>菜单最多留几项（编辑器与读盘归一化共用；病态配置不会撑爆菜单）。</summary>
    public const int MaxItems = 80;

    // ============ 托盘专用命令 ============

    public const string Screenshot = "screenshot";
    public const string Running = "running";
    public const string CloseFloating = "closeFloating";
    public const string PauseTriggers = "pauseTriggers";
    public const string ToggleSuperPanel = "toggleSuperPanel";

    /// <summary>一条托盘命令的静态说明（标题 / 说明 / 图标）。</summary>
    public sealed record TrayCommand(string Key, string Name, string Description, string Icon);

    private static readonly TrayCommand[] CommandList =
    {
        new(Screenshot, "截图", "截图相关的二级菜单（与面板「内置功能」同一份目录）", "camera"),
        new(Running, "运行中的动作", "打开运行中的动作列表；有运行时标题带数量", "record"),
        new(CloseFloating, "关闭所有悬浮项", "把桌面上的悬浮按钮全部收起来", "pin"),
        new(PauseTriggers, "暂停自动触发（紧急禁用）", "切换紧急禁用：暂停 / 恢复所有自动触发规则", "stop"),
        new(ToggleSuperPanel, "启用鼠标弹出", "开关超级面板的鼠标弹出方式；CapsLock+T 与托盘「打开超级面板」不受影响", "window"),
    };

    private static readonly Dictionary<string, TrayCommand> CommandByKey =
        CommandList.ToDictionary(c => c.Key, StringComparer.Ordinal);

    public static IReadOnlyList<TrayCommand> Commands => CommandList;

    public static TrayCommand? FindCommand(string? key) =>
        !string.IsNullOrWhiteSpace(key) && CommandByKey.TryGetValue(key, out var command) ? command : null;

    // ============ 默认菜单 ============

    /// <summary>全新安装 / <c>TrayMenu</c> 为 null 时的默认条目。</summary>
    /// <remarks>
    /// 顺序照旧：窗口入口 → 截图 → 录制 → 开关 → 运行中 → 悬浮 → 退出。新增的
    /// 「录制操作指南」放在「键鼠回放」之前，和「录制键鼠回放」挨着。
    /// </remarks>
    private static readonly TrayMenuItemFile[] DefaultItemsValue =
    {
        Feature("ltools.note"),
        Feature("ltools.panel"),
        Feature("ltools.settings"),
        Feature("ltools.infoHelper"),
        Feature("ltools.share"),
        Command(Screenshot),
        Separator(),
        Feature("ltools.record"),
        Feature("ltools.guide"),
        Feature("ltools.macros"),
        Separator(),
        Feature("ltools.capslock"),
        Command(ToggleSuperPanel),
        Command(PauseTriggers),
        Separator(),
        Command(Running),
        Separator(),
        Command(CloseFloating),
    };

    /// <summary>每次都生成一份新对象：配置模型是可变的，不能把默认列表直接交出去。</summary>
    public static List<TrayMenuItemFile> Defaults() => DefaultItemsValue.Select(Clone).ToList();

    private static TrayMenuItemFile Feature(string reference) =>
        new() { Kind = TrayMenuKinds.Feature, Ref = reference };

    private static TrayMenuItemFile Command(string key) =>
        new() { Kind = TrayMenuKinds.Command, Ref = key };

    private static TrayMenuItemFile Separator() =>
        new() { Kind = TrayMenuKinds.Separator };

    private static TrayMenuItemFile Clone(TrayMenuItemFile item) =>
        new() { Kind = item.Kind, Ref = item.Ref };

    // ============ 归一化 / 标签 ============

    /// <summary>
    /// 把配置里的条目修成能安全渲染的列表：丢掉失效引用、合并连续分隔线、去掉首尾分隔线、
    /// 限制总条数。<paramref name="items"/> 为 <c>null</c> 时返回默认菜单；空列表返回空列表。
    /// </summary>
    public static List<TrayMenuItemFile> Normalize(IReadOnlyList<TrayMenuItemFile>? items)
    {
        if (items == null) return Defaults();

        var result = new List<TrayMenuItemFile>(Math.Min(items.Count, MaxItems));
        foreach (var raw in items)
        {
            if (raw == null) continue;

            string? kind = ResolveKind(raw);
            if (kind == null) continue;

            if (kind == TrayMenuKinds.Separator)
            {
                if (result.Count == 0 || IsSeparator(result[^1])) continue;
                result.Add(Separator());
                continue;
            }

            result.Add(new TrayMenuItemFile { Kind = kind, Ref = (raw.Ref ?? "").Trim() });
            if (result.Count >= MaxItems) break;
        }

        while (result.Count > 0 && IsSeparator(result[^1])) result.RemoveAt(result.Count - 1);
        return result;
    }

    /// <summary>条目是否还活着（功能 / 动作 / 命令存在；分隔线恒活）。</summary>
    public static bool IsLive(TrayMenuItemFile? item) => item != null && ResolveKind(item) != null;

    /// <summary>按 <see cref="TrayMenuItemFile.Kind"/> 校验引用；未知种类按引用本身兜底。</summary>
    private static string? ResolveKind(TrayMenuItemFile item)
    {
        string reference = (item.Ref ?? "").Trim();
        if (string.Equals(item.Kind, TrayMenuKinds.Separator, StringComparison.Ordinal))
            return TrayMenuKinds.Separator;

        if (string.Equals(item.Kind, TrayMenuKinds.Command, StringComparison.Ordinal))
            return FindCommand(reference) != null ? TrayMenuKinds.Command : null;

        if (string.Equals(item.Kind, TrayMenuKinds.Feature, StringComparison.Ordinal))
            return FeatureCatalog.IsFeatureRef(reference) ? TrayMenuKinds.Feature : null;

        if (string.Equals(item.Kind, TrayMenuKinds.Action, StringComparison.Ordinal))
            return ActionRegistry.FindById(reference) != null ? TrayMenuKinds.Action : null;

        // 外部手改过 / 旧条目没写 Kind：按引用推断，仍然只认活的。
        if (FeatureCatalog.IsFeatureRef(reference)) return TrayMenuKinds.Feature;
        if (ActionRegistry.FindById(reference) != null) return TrayMenuKinds.Action;
        if (FindCommand(reference) != null) return TrayMenuKinds.Command;
        return null;
    }

    private static bool IsSeparator(TrayMenuItemFile item) =>
        string.Equals(item.Kind, TrayMenuKinds.Separator, StringComparison.Ordinal);

    /// <summary>显示标题：功能名带参数摘要，动作名来自动作库，命令用命令名；失效引用给出占位。</summary>
    public static string TitleOf(TrayMenuItemFile item)
    {
        string reference = (item.Ref ?? "").Trim();
        switch (item.Kind)
        {
            case TrayMenuKinds.Separator:
                return "——";
            case TrayMenuKinds.Command:
                return FindCommand(reference)?.Name ?? "（未知命令）" + reference;
            case TrayMenuKinds.Action:
                return ActionRegistry.FindById(reference) != null
                    ? ActionRegistry.DisplayName(reference)
                    : "（已失效的动作）" + reference;
            case TrayMenuKinds.Feature:
                return FeatureTitle(reference);
            default:
                return IsLive(item) ? TitleOf(new TrayMenuItemFile { Kind = ResolveKind(item)!, Ref = reference })
                    : "（已失效）" + reference;
        }
    }

    /// <summary>功能标题：名字 + 参数摘要（例如「音量 + · 3 格」）。</summary>
    public static string FeatureTitle(string reference)
    {
        string name = FeatureCatalog.Name(reference);
        string summary = FeatureCatalog.ParamSummary(reference);
        return summary.Length > 0 ? name + " · " + summary : name;
    }

    /// <summary>编辑器里的一行类型说明。</summary>
    public static string KindLabelOf(TrayMenuItemFile item)
    {
        switch (item.Kind)
        {
            case TrayMenuKinds.Separator:
                return "分隔线";
            case TrayMenuKinds.Command:
                return item.Ref == Screenshot ? "子菜单" : "托盘命令";
            case TrayMenuKinds.Action:
                return "动作";
            case TrayMenuKinds.Feature:
                var def = FeatureCatalog.Find(FeatureRef.IdOf(item.Ref));
                return def == null || def.Category.Length == 0 ? "内置功能" : "内置功能 · " + def.Category;
            default:
                return "条目";
        }
    }

    /// <summary>编辑器里的图标引用：动作带目标信息（目标类简单动作），功能 / 命令用纯键，分隔线空引用。</summary>
    public static ActionIconRef IconRefOf(TrayMenuItemFile item)
    {
        switch (item.Kind)
        {
            case TrayMenuKinds.Separator:
                return ActionIconRef.FromKey("");
            case TrayMenuKinds.Command:
                return ActionIconRef.FromKey(FindCommand(item.Ref)?.Icon ?? IconCatalog.Default);
            case TrayMenuKinds.Action:
            {
                ActionDto? action = ActionRegistry.FindById(item.Ref);
                return action != null ? ActionIconRef.ForAction(action) : ActionIconRef.FromKey(IconCatalog.Default);
            }
            case TrayMenuKinds.Feature:
                return ActionIconRef.FromKey(
                    FeatureCatalog.Find(FeatureRef.IdOf(item.Ref))?.Icon ?? IconCatalog.Default);
            default:
                return ActionIconRef.FromKey(IconCatalog.Default);
        }
    }

    /// <summary>编辑器里的图标键（分隔线为空串）；渲染走 <see cref="IconRefOf"/>。</summary>
    public static string IconOf(TrayMenuItemFile item) => IconRefOf(item).Key ?? "";
}
