using System;
using System.Collections.Generic;
using System.Linq;
using LTools.Config;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Features.Builtin;

namespace LTools.Features.Panel;

/// <summary>
/// 动作面板配置的加载 / 迁移 / 保存与结构操作（设计见 <c>docs/panel.md</c>）。
/// </summary>
/// <remarks>
/// <para>
/// 面板窗口与设置「面板管理」页共用同一个 <see cref="Current"/> 实例：编辑它之后调用
/// <see cref="Save"/>，整份 <c>Panel</c> 经 <see cref="PanelStore"/> 落盘（只写 <c>configs/panel.json</c>）。动作本体不在
/// 这里，仍由 <see cref="ConfigStore"/> / <see cref="ActionRegistry"/> 管理。
/// </para>
/// <para>
/// <see cref="PanelStore"/> 的读改写用 <see cref="AppConfig.LoadStrict"/> 读盘，用户配置不可解析时
/// 会抛错并放弃写入，因此迁移 / 保存都不会覆盖坏掉的配置文件。
/// </para>
/// </remarks>
internal static class PanelLibrary
{
    private const string LogSource = "Panel";
    private static string _path = "";

    /// <summary>当前内存配置（永远非 null）。</summary>
    public static PanelConfig Current { get; private set; } = new();

    /// <summary>
    /// 面板结构的版本号：加载 / 保存时 +1。
    /// 面板窗口拿它判断「<see cref="Current"/> 引用没变、内容却被原地改了」——新建动作后只
    /// <see cref="Save"/> 不动引用，只比较引用会让待命窗口一直用旧磁贴（2026-12 用户报）。
    /// </summary>
    public static int Revision { get; private set; }

    /// <summary>绑定配置路径并加载（启动时由 <see cref="ConfigStore.Initialize"/> 调用）。</summary>
    public static void Initialize(string path)
    {
        _path = path;
        Reload();
    }

    /// <summary>重新从磁盘加载面板配置。</summary>
    public static void Reload() => Load(persist: true);

    /// <summary>从指定锚点重新加载（MCP 配置补丁按当前配置锚点写后刷新用）。</summary>
    internal static void Reload(string path)
    {
        _path = path;
        Load(persist: true);
    }

    /// <summary>
    /// 只读加载（普通权限宿主用）：没有面板配置时用默认值，**不落盘**（写入归主程序）。
    /// </summary>
    public static void LoadReadOnly(string path)
    {
        _path = path;
        Load(persist: false);
    }

    private static void Load(bool persist)
    {
        TryLoad(out AppConfig cfg);

        // 读取失败已回退默认值：保留当前内存态，别把默认面板写回磁盘
        if (cfg.LoadFailed)
        {
            AppLog.Warn(LogSource, "配置读取失败，面板保留当前内存状态");
            return;
        }

        bool created = cfg.Panel == null;
        Current = cfg.Panel ?? CreateDefault();
        Normalize(Current);
        Revision++;
        PublishBlocked();
        if (created && persist) Persist();
    }

    /// <summary>把内存配置整份写回磁盘。失败只记日志，不阻塞 UI。</summary>
    /// <remarks>
    /// <c>configs/</c> 的物理写者是宿主，所以两个进程都直接走 <see cref="PanelStore"/>：宿主本地写，
    /// 执行器那次由 <c>ConfigBundle.RemoteWriter</c> 转给宿主（M2-a 之后落盘已经不需要「交回提权进程」，
    /// 以前为了这一步加的 <c>panel.replace</c> 已删——那条路一断连，宿主连带面板都拖不动）。
    /// </remarks>
    public static bool Save() => Persist();

    /// <summary>按 Id 在全局 / 上下文的所有场景（含 <see cref="PanelAreaDto.Common"/>）里找分组。</summary>
    internal static PanelGroupDto? FindGroup(string? groupId) => FindGroupPlacement(groupId)?.Group;

    /// <summary>落位回执：动作引用插在哪个分组 / 场景的哪个下标。</summary>
    internal sealed record TilePlacement(string GroupId, string GroupName, string Area,
        string? SceneId, string SceneName, int Index, bool Added);

    /// <summary>
    /// 把动作引用追加到分组末尾（已有不重复加），保存并通知面板结构变了。
    /// 暂存区「采纳到场景」与 MCP <c>ltools_staging_adopt(groupId)</c> 共用这一份。
    /// </summary>
    internal static TilePlacement AddTile(string groupId, string actionId)
    {
        (PanelGroupDto group, string area, string? sceneId, string sceneName) =
            FindGroupPlacement(groupId)
            ?? throw new ActionException("目标分组已经不在了（面板刚被改过？），刷新后再试");
        if (string.IsNullOrWhiteSpace(actionId))
            throw new ActionException("动作 Id 为空，不能落位到分组");

        bool added = false;
        if (!group.Actions.Contains(actionId))
        {
            group.Actions.Add(actionId);
            added = true;
            if (!Save())
                throw new ActionException("保存面板配置失败（分组已改，但没写进 panel.json）");
            ConfigStore.NotifyChanged();   // 面板结构变了，已打开的设置页要跟着刷
        }

        int index = group.Actions.IndexOf(actionId);
        return new TilePlacement(group.Id, group.Name, area, sceneId, sceneName, index, added);
    }

    private static (PanelGroupDto Group, string Area, string? SceneId, string SceneName)? FindGroupPlacement(
        string? groupId)
    {
        if (string.IsNullOrEmpty(groupId)) return null;

        foreach (PanelSceneDto scene in Current.Global.Scenes)
            foreach (PanelGroupDto group in scene.Groups)
                if (string.Equals(group.Id, groupId, StringComparison.Ordinal))
                    return (group, "global", scene.Id, scene.Name);

        foreach (PanelSceneDto scene in Current.Context.Scenes)
            foreach (PanelGroupDto group in scene.Groups)
                if (string.Equals(group.Id, groupId, StringComparison.Ordinal))
                    return (group, "context", scene.Id, scene.Name);

        foreach (PanelGroupDto group in Current.Context.Common)
            if (string.Equals(group.Id, groupId, StringComparison.Ordinal))
                return (group, "common", null, "通用");

        return null;
    }

    /// <summary>黑名单匹配（纯函数）：逐项 trim、跳过空项，与前台 <paramref name="exeName"/> 或 <paramref name="exePath"/> 忽略大小写相等。</summary>
    /// <remarks>宿主 <see cref="IsBlocked"/> 与钩子线程快照共用这一份口径，别各写一套。</remarks>
    internal static bool MatchesBlocked(IReadOnlyList<string> blocked, string? exeName, string? exePath)
    {
        for (int i = 0; i < blocked.Count; i++)
        {
            string? raw = blocked[i];
            if (raw == null) continue;
            string v = raw.Trim();
            if (v.Length == 0) continue;
            if (!string.IsNullOrEmpty(exeName) && v.Equals(exeName, StringComparison.OrdinalIgnoreCase)) return true;
            if (!string.IsNullOrEmpty(exePath) && v.Equals(exePath, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>前台进程是否在「禁止弹出」列表里。</summary>
    public static bool IsBlocked(string? exeName, string? exePath) =>
        MatchesBlocked(Current.Blocked, exeName, exePath);

    // —— 场景 / 分组查找 ——

    /// <summary>全局场景列表。</summary>
    public static IReadOnlyList<PanelSceneDto> GlobalScenes => Current.Global.Scenes;

    /// <summary>上下文场景列表。</summary>
    public static IReadOnlyList<PanelSceneDto> ContextScenes => Current.Context.Scenes;

    /// <summary>按 Id 在全局 / 上下文里找场景。</summary>
    public static PanelSceneDto? FindScene(string? id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        return Current.Global.Scenes.FirstOrDefault(s => s.Id == id)
               ?? Current.Context.Scenes.FirstOrDefault(s => s.Id == id);
    }

    /// <summary>某场景的直接子场景。</summary>
    public static IEnumerable<PanelSceneDto> ChildrenOf(string sceneId) =>
        Current.Context.Scenes.Where(s => s.ParentId == sceneId);

    /// <summary>当前选中的全局场景（失效则退回第一个）。</summary>
    public static PanelSceneDto? ActiveGlobalScene()
    {
        var scenes = Current.Global.Scenes;
        var s = scenes.FirstOrDefault(x => x.Id == Current.Global.ActiveSceneId);
        if (s == null && scenes.Count > 0) s = scenes[0];
        return s;
    }

    /// <summary>新建一个空场景 Id（ULID）。</summary>
    public static string NewSceneId() => IdFactory.NewId();

    /// <summary>新建一个空分组 Id（ULID）。</summary>
    public static string NewGroupId() => IdFactory.NewId();

    /// <summary>创建一个空分组。</summary>
    public static PanelGroupDto NewGroup(string name = "开始") =>
        new() { Id = NewGroupId(), Name = name, Actions = new List<string>() };

    /// <summary>创建一个空场景。</summary>
    public static PanelSceneDto NewScene(string name, string icon = "app") => new()
    {
        Id = NewSceneId(),
        Name = string.IsNullOrWhiteSpace(name) ? "未命名场景" : name.Trim(),
        Icon = string.IsNullOrEmpty(icon) ? "app" : icon,
        Groups = new List<PanelGroupDto> { NewGroup() },
    };

    /// <summary>为前台程序创建一个上下文场景（含 exe / 完整路径匹配与一个空分组）。</summary>
    public static PanelSceneDto CreateContextScene(string name, string? exeName, string? exePath)
    {
        var scene = NewScene(name);
        scene.Match.Exe = string.IsNullOrWhiteSpace(exeName) ? null : exeName.Trim();
        scene.Match.Path = string.IsNullOrWhiteSpace(exePath) ? null : exePath.Trim();
        Current.Context.Scenes.Add(scene);
        Current.Context.ActiveSceneId = scene.Id;
        Save();
        return scene;
    }

    /// <summary>删除场景；父场景会连带删除子场景。同时修掉失效的选中项。</summary>
    public static void DeleteScene(PanelSceneDto scene)
    {
        Current.Context.Scenes.RemoveAll(s => s.Id == scene.Id || s.ParentId == scene.Id);
        Current.Global.Scenes.RemoveAll(s => s.Id == scene.Id);
        if (Current.Global.ActiveSceneId == scene.Id) Current.Global.ActiveSceneId = null;
        if (Current.Context.ActiveSceneId == scene.Id) Current.Context.ActiveSceneId = null;
        Normalize(Current);
        Save();
    }

    /// <summary>把动作从所有面板分组里移除（删除动作时调用）。</summary>
    public static void RemoveActionReferences(string actionId)
    {
        bool changed = false;
        foreach (var group in AllGroups())
        {
            while (group.Actions.Remove(actionId)) changed = true;
        }
        if (changed) Save();
    }

    /// <summary>
    /// 启动时清理指向不存在动作的槽位（外部编辑 / 备份导入 / 中途崩溃留下的悬空引用）。
    /// 没有变化就不写盘；返回是否改动过。
    /// </summary>
    public static bool RemoveMissingActions(ISet<string> liveIds)
    {
        if (!PruneMissing(Current, liveIds)) return false;
        Save();
        AppLog.Info(LogSource, "已清掉超级面板里指向不存在动作的槽位");
        return true;
    }

    /// <summary>就地删掉某个面板配置里指向不存在动作的槽位；返回是否有改动（不写盘）。</summary>
    public static bool PruneMissing(PanelConfig panel, ISet<string> liveIds)
    {
        bool changed = false;
        foreach (var group in GroupsOf(panel))
        {
            if (group.Actions.RemoveAll(id => !BindingRef.IsLive(id, liveIds)) > 0) changed = true;
        }
        return changed;
    }

    /// <summary>所有分组（全局 + 上下文场景 + 上下文兜底）。</summary>
    public static IEnumerable<PanelGroupDto> AllGroups() => GroupsOf(Current);

    /// <summary>某个面板配置里的所有分组（全局 + 上下文场景 + 上下文兜底）。</summary>
    public static IEnumerable<PanelGroupDto> GroupsOf(PanelConfig panel)
    {
        foreach (var s in panel.Global.Scenes)
            foreach (var g in s.Groups) yield return g;
        foreach (var s in panel.Context.Scenes)
            foreach (var g in s.Groups) yield return g;
        foreach (var g in panel.Context.Common) yield return g;
    }

    /// <summary>某个动作被哪些面板位置引用。</summary>
    public sealed record PanelReference(string Area, string? SceneId, string SceneName, string GroupId, string GroupName);

    /// <summary>查出动作 / 内置功能的所有引用位置（功能按 Id 匹配，参数不同也算同一个）。</summary>
    public static List<PanelReference> FindReferences(string actionId)
    {
        var list = new List<PanelReference>();
        bool Has(PanelGroupDto g) => g.Actions.Any(a =>
            string.Equals(FeatureRef.IdOf(a), actionId, StringComparison.Ordinal));

        foreach (var s in Current.Global.Scenes)
            foreach (var g in s.Groups)
                if (Has(g))
                    list.Add(new PanelReference("全局", s.Id, s.Name, g.Id, g.Name));
        foreach (var s in Current.Context.Scenes)
            foreach (var g in s.Groups)
                if (Has(g))
                    list.Add(new PanelReference("上下文", s.Id, s.Name, g.Id, g.Name));
        foreach (var g in Current.Context.Common)
            if (Has(g))
                list.Add(new PanelReference("上下文", null, "通用", g.Id, g.Name));
        return list;
    }

    /// <summary>把引用位置拼成一行（用于动作表格 / 删除确认框）。</summary>
    public static string DescribeReferences(string actionId)
    {
        var refs = FindReferences(actionId);
        if (refs.Count == 0) return "未使用";
        return string.Join("；", refs.Select(r => r.SceneId == null
            ? $"{r.Area} · {r.SceneName} · {r.GroupName}"
            : $"{r.Area} · {r.SceneName} · {r.GroupName}"));
    }

    /// <summary>
    /// 移动磁贴（同一分组内重排 / 跨分组 / 跨场景移动）。
    /// 目标分组已有同一个动作引用时不重复添加（只移除源引用，保持目标里那一处的位置）。
    /// </summary>
    /// <returns>模型是否发生改动（无变化 / 越界返回 false）。</returns>
    public static bool MoveAction(PanelGroupDto from, int fromIndex, PanelGroupDto to, int toIndex)
    {
        if (from == null || to == null) return false;
        if (fromIndex < 0 || fromIndex >= from.Actions.Count) return false;
        string id = from.Actions[fromIndex];
        int insert = Math.Clamp(toIndex, 0, to.Actions.Count);

        if (ReferenceEquals(from, to))
        {
            if (fromIndex == insert || fromIndex + 1 == insert) return false;
            from.Actions.RemoveAt(fromIndex);
            if (insert > fromIndex) insert--;
            from.Actions.Insert(Math.Clamp(insert, 0, from.Actions.Count), id);
        }
        else
        {
            bool alreadyThere = to.Actions.Exists(a => string.Equals(a, id, StringComparison.Ordinal));
            from.Actions.RemoveAt(fromIndex);
            if (!alreadyThere)
                to.Actions.Insert(Math.Clamp(insert, 0, to.Actions.Count), id);
        }
        Save();
        ConfigStore.NotifyChanged();   // 面板结构变了：已打开的面板 / 设置页跟着刷新
        return true;
    }

    /// <summary>
    /// 调整同一场景内的分组顺序（<paramref name="toIndex"/> 是移除源分组后的最终下标）。
    /// 原地改列表并立即保存；超级面板按 <see cref="Revision"/> 重建后顺序一致。
    /// </summary>
    /// <returns>顺序是否发生改动。</returns>
    public static bool MoveGroup(List<PanelGroupDto> groups, int fromIndex, int toIndex)
    {
        if (groups == null || fromIndex < 0 || fromIndex >= groups.Count) return false;
        int insert = Math.Clamp(toIndex, 0, groups.Count - 1);
        if (insert == fromIndex) return false;

        var group = groups[fromIndex];
        groups.RemoveAt(fromIndex);
        groups.Insert(Math.Clamp(insert, 0, groups.Count), group);
        Save();
        ConfigStore.NotifyChanged();   // 分组顺序变了：超级面板 / 其它设置页跟着刷新
        return true;
    }

    // —— 内部 ——

    private static void TryLoad(out AppConfig cfg)
    {
        try
        {
            cfg = AppConfig.Load(_path);
        }
        catch (Exception ex)
        {
            AppLog.Warn(LogSource, "读取配置失败，面板使用内存默认值：" + ex.Message);
            cfg = new AppConfig();
        }
    }

    private static bool Persist()
    {
        // 内存里的结构已经改过了，先推进版本号并刷新钩子镜像（写盘失败也要让界面 / 钩子看到真实内存态）。
        Revision++;
        PublishBlocked();
        try
        {
            PanelStore.Modify(_path, p => p.Panel = Current);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Warn(LogSource, "保存面板配置失败：" + ex.Message);
            return false;
        }
    }

    /// <summary>把当前禁止列表发布成钩子线程可读的不可变快照（加载 / 保存后都走这里）。</summary>
    private static void PublishBlocked() =>
        HookMirror.PublishBlocked(new HookMirror.BlockedSnapshot(Current.Blocked));

    /// <summary>全新安装（配置里没有面板）时的默认结构：一个全局场景 + 一个上下文常用分组。</summary>
    private static PanelConfig CreateDefault()
    {
        var panel = new PanelConfig();
        var scene = new PanelSceneDto
        {
            Id = NewSceneId(),
            Name = "默认",
            Icon = "app",
            Groups = new List<PanelGroupDto> { new() { Id = NewGroupId(), Name = "开始" } },
        };
        panel.Global.Scenes.Add(scene);
        panel.Global.ActiveSceneId = scene.Id;
        panel.Context.Common.Add(new PanelGroupDto { Id = NewGroupId(), Name = "常用" });
        return panel;
    }

    /// <summary>补齐 Id / 名称 / 分组，去掉悬空的 ParentId 与重复动作。幂等。</summary>
    /// <param name="fillMissingGroups">场景 / 兜底区为空时是否补默认分组；MCP 补丁校验拒绝“删到零个”后传 false。</param>
    internal static void Normalize(PanelConfig panel, bool fillMissingGroups = true)
    {
        panel.Preferences ??= new PanelPreferencesDto();
        panel.Global ??= new PanelAreaDto();
        panel.Context ??= new PanelAreaDto();
        panel.Blocked ??= new List<string>();
        panel.Blocked = panel.Blocked
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .Select(item => item.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        PanelPreferencesDto prefs = panel.Preferences;
        if (prefs.Width < 360) prefs.Width = 560;
        if (prefs.Height < 340) prefs.Height = 620;
        if (prefs.Width > 2400) prefs.Width = 2400;
        if (prefs.Height > 2000) prefs.Height = 2000;
        prefs.GlobalRatio = Math.Clamp(prefs.GlobalRatio, 0.15, 0.85);
        prefs.LastPage = string.Equals(prefs.LastPage, "stash", StringComparison.OrdinalIgnoreCase)
            ? "stash"
            : "actions";

        NormalizeScenes(panel.Global, fillMissingGroups);
        NormalizeScenes(panel.Context, fillMissingGroups);

        // 上下文兜底区在正常加载 / 新建时至少保留一个分组；MCP 补丁禁止把最后一个删掉（不隐式补组）。
        if (fillMissingGroups && panel.Context.Common.Count == 0)
            panel.Context.Common.Add(NewGroup("常用"));
        NormalizeGroups(panel.Context.Common);

        // 修掉悬空的父场景引用
        var ids = panel.Context.Scenes.Select(s => s.Id).ToHashSet();
        foreach (var s in panel.Context.Scenes)
            if (!string.IsNullOrEmpty(s.ParentId) && !ids.Contains(s.ParentId))
                s.ParentId = null;
        if (!string.IsNullOrEmpty(panel.Context.ActiveSceneId)
            && panel.Context.Scenes.All(s => s.Id != panel.Context.ActiveSceneId))
            panel.Context.ActiveSceneId = null;

        if (panel.Global.Scenes.Count > 0
            && panel.Global.Scenes.All(s => s.Id != panel.Global.ActiveSceneId))
            panel.Global.ActiveSceneId = panel.Global.Scenes[0].Id;
        else if (panel.Global.Scenes.Count == 0)
            panel.Global.ActiveSceneId = null;
    }

    private static void NormalizeScenes(PanelAreaDto area, bool fillMissingGroups)
    {
        area.Scenes ??= new List<PanelSceneDto>();
        area.Common ??= new List<PanelGroupDto>();

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in area.Scenes)
        {
            if (string.IsNullOrWhiteSpace(s.Id) || !seen.Add(s.Id)) s.Id = NewSceneId();
            if (string.IsNullOrWhiteSpace(s.Name)) s.Name = "未命名场景";
            if (string.IsNullOrWhiteSpace(s.Icon)) s.Icon = "app";
            s.Match ??= new PanelMatchDto();
            s.Groups ??= new List<PanelGroupDto>();
            if (fillMissingGroups && s.Groups.Count == 0) s.Groups.Add(NewGroup());
            NormalizeGroups(s.Groups);
        }
    }

    private static void NormalizeGroups(List<PanelGroupDto> groups)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var g in groups)
        {
            if (string.IsNullOrWhiteSpace(g.Id) || !seen.Add(g.Id)) g.Id = NewGroupId();
            if (string.IsNullOrWhiteSpace(g.Name)) g.Name = "开始";
            g.Actions ??= new List<string>();

            var unique = new List<string>(g.Actions.Count);
            var actionSeen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string id in g.Actions)
            {
                string trimmed = (id ?? "").Trim();
                if (trimmed.Length > 0 && actionSeen.Add(trimmed)) unique.Add(trimmed);
            }
            g.Actions = unique;
        }
    }
}
