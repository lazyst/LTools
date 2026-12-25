using System;
using System.Collections.Generic;
using System.Linq;
using LTools.Config;

namespace LTools.Features.Panel;

/// <summary>分组移动 / 合并目标所在的区域。</summary>
internal enum PanelGroupAreaKind
{
    Global,
    Context,
    Common,
}

/// <summary>一个可当「移动 / 合并到场景」目标的分组列表（场景或上下文通用区）。</summary>
/// <param name="AreaKind">所属区域（全局 / 上下文 / 通用）。</param>
/// <param name="AreaTitle">菜单里的区域分组标题。</param>
/// <param name="Scene">场景本体；通用区为 null。</param>
/// <param name="SceneKey">场景 Id；通用区用 <see cref="PanelGroupTargets.CommonKey"/>。</param>
/// <param name="SceneName">场景自身名称（子场景不带父前缀）。</param>
/// <param name="PathName">带父场景前缀的展示名（如「父场景 › 子场景」；普通场景等于 SceneName）。</param>
/// <param name="Groups">目标分组列表（直接引用面板配置里的列表）。</param>
/// <param name="Depth">上下文窗口子场景为 1，其它为 0。</param>
internal sealed record PanelSceneTarget(
    PanelGroupAreaKind AreaKind,
    string AreaTitle,
    PanelSceneDto? Scene,
    string SceneKey,
    string SceneName,
    string PathName,
    List<PanelGroupDto> Groups,
    int Depth)
{
    public bool IsCommon => AreaKind == PanelGroupAreaKind.Common;
    public string Key => AreaKind switch
    {
        PanelGroupAreaKind.Global => "global",
        PanelGroupAreaKind.Context => "context",
        _ => "common",
    };
}

/// <summary>一个区域下的全部目标场景，顺序固定为 全局场景 → 上下文场景（含窗口子场景）→ 通用。</summary>
internal sealed record PanelAreaTargets(string Key, string Title, IReadOnlyList<PanelSceneTarget> Scenes);

/// <summary>「合并到分组」的一个目标分组及其所属场景。</summary>
internal sealed record PanelGroupTarget(PanelSceneTarget Scene, PanelGroupDto Group);

/// <summary>
/// 面板分组移动 / 合并 / 复制到的目标枚举：按「全局场景 / 上下文场景 / 通用」统一遍历，
/// 「复制引用到 / 复制副本到」菜单与分组移动 / 合并菜单共用这一份顺序，避免几处树遍历漂移。
/// </summary>
internal static class PanelGroupTargets
{
    public const string CommonKey = "common";
    public const string GlobalTitle = "全局场景";
    public const string ContextTitle = "上下文场景";
    public const string CommonTitle = "通用";

    /// <summary>按固定顺序返回三个区域及区域下的场景 / 通用列表（每次都读最新 <see cref="PanelLibrary.Current"/>）。</summary>
    public static IReadOnlyList<PanelAreaTargets> Areas()
    {
        PanelConfig panel = PanelLibrary.Current;
        var global = new List<PanelSceneTarget>();
        foreach (PanelSceneDto scene in panel.Global.Scenes)
            global.Add(SceneTarget(PanelGroupAreaKind.Global, GlobalTitle, scene, scene.Name, 0));

        var context = new List<PanelSceneTarget>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (PanelSceneDto scene in panel.Context.Scenes.Where(s => string.IsNullOrEmpty(s.ParentId)))
        {
            seen.Add(scene.Id);
            context.Add(SceneTarget(PanelGroupAreaKind.Context, ContextTitle, scene, scene.Name, 0));
            foreach (PanelSceneDto child in panel.Context.Scenes.Where(s => s.ParentId == scene.Id))
            {
                seen.Add(child.Id);
                context.Add(SceneTarget(PanelGroupAreaKind.Context, ContextTitle, child,
                    scene.Name + " › " + child.Name, 1));
            }
        }
        // 悬空 ParentId 的兜底（正常 Normalize 会清掉）：仍列出来，别让场景在目标菜单里消失。
        foreach (PanelSceneDto orphan in panel.Context.Scenes.Where(s => !seen.Contains(s.Id)))
            context.Add(SceneTarget(PanelGroupAreaKind.Context, ContextTitle, orphan, orphan.Name, 0));

        var common = new List<PanelSceneTarget>
        {
            new(PanelGroupAreaKind.Common, CommonTitle, null, CommonKey, CommonTitle, CommonTitle,
                panel.Context.Common, 0),
        };

        return new List<PanelAreaTargets>
        {
            new("global", GlobalTitle, global),
            new("context", ContextTitle, context),
            new("common", CommonTitle, common),
        };
    }

    /// <summary>所有目标场景（按区域顺序展平）。</summary>
    public static IReadOnlyList<PanelSceneTarget> Scenes() =>
        Areas().SelectMany(area => area.Scenes).ToList();

    /// <summary>按列表引用找目标场景；找不到返回 null。</summary>
    public static PanelSceneTarget? LocateScene(List<PanelGroupDto>? groups)
    {
        if (groups == null) return null;
        return Scenes().FirstOrDefault(scene => ReferenceEquals(scene.Groups, groups));
    }

    /// <summary>按分组所在列表找目标场景（分组本体匹配）。</summary>
    public static PanelSceneTarget? LocateGroup(PanelGroupDto? group)
    {
        if (group == null) return null;
        return Scenes().FirstOrDefault(scene => scene.Groups.Contains(group));
    }

    /// <summary>分组所在区域的展示名（场景 / 通用）。</summary>
    public static string SceneNameOf(PanelGroupDto? group) => LocateGroup(group)?.PathName ?? CommonTitle;

    private static PanelSceneTarget SceneTarget(PanelGroupAreaKind kind, string areaTitle, PanelSceneDto scene,
        string pathName, int depth) =>
        new(kind, areaTitle, scene, scene.Id, scene.Name, pathName,
            scene.Groups ?? new List<PanelGroupDto>(), depth);
}
