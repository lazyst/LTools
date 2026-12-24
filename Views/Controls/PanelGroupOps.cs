using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using LTools.Config;
using LTools.Features;
using LTools.Features.Panel;
using LTools.Views;

namespace LTools.Views.Controls;

/// <summary>
/// 分组改名的纯规则与弹窗口径：trim 非空且与原名不同才写回；空 / 纯空白 / 同名都不改。
/// 超级面板与设置·面板管理共用这一份文案、校验和输入弹窗。
/// </summary>
internal static class GroupRenameRules
{
    public const string DialogTitle = "修改分组名称";
    public const string DialogPrompt = "输入新的分组名称：";
    public const string EmptyError = "分组名称不能为空。";

    /// <summary>输入框校验：与 <see cref="TryResolve"/> 同一口径（纯空白即空）。</summary>
    public static string? Validate(string? input) => string.IsNullOrWhiteSpace(input) ? EmptyError : null;

    public static bool TryResolve(string? input, string currentName, out string resolved)
    {
        resolved = currentName;
        string value = (input ?? "").Trim();
        if (value.Length == 0 || string.Equals(value, currentName, StringComparison.Ordinal))
            return false;
        resolved = value;
        return true;
    }
}

/// <summary>
/// 分组移动 / 合并 / 改名的确认框、数据调用与结果文案：超级面板与设置·面板管理共用。
/// 合并是破坏性结构操作，必须先 <see cref="ConfirmDialog"/> 确认才写盘；移动与改名非破坏性直接执行。
/// </summary>
internal static class PanelGroupOps
{
    /// <summary>
    /// 分组改名为统一模态输入框（标题 / 提示 / 校验 / trim 写回口径只有这一份）。
    /// 确认且名称确实变化时写回并保存、通知已打开页面；取消、空名（弹窗内拦截）或同名返回 false。
    /// </summary>
    public static bool Rename(Window? owner, PanelGroupDto group)
    {
        if (group == null) return false;
        var (ok, value) = InputDialog.Show(owner, GroupRenameRules.DialogTitle,
            GroupRenameRules.DialogPrompt, group.Name, validate: GroupRenameRules.Validate);
        if (!ok || !GroupRenameRules.TryResolve(value, group.Name, out string name)) return false;
        group.Name = name;
        PanelLibrary.Save();
        ConfigStore.NotifyChanged();
        return true;
    }

    /// <summary>执行跨场景 / 跨区域移动（无确认框，非破坏性）；失败返回 null。</summary>
    public static PanelLibrary.GroupMoveResult? Move(PanelGroupDto source, List<PanelGroupDto> sourceGroups,
        PanelSceneTarget target)
    {
        if (source == null || sourceGroups == null || target == null) return null;
        PanelLibrary.GroupMoveResult result =
            PanelLibrary.MoveGroupToWithInfo(source, sourceGroups, target.Groups, target.PathName);
        return result.Moved ? result : null;
    }

    /// <summary>合并到分组：先弹确认框（显示源 / 目标 / 并入与跳过计数 / 源移除与自动补组），取消返回 null。</summary>
    public static PanelLibrary.GroupMergeResult? ConfirmAndMergeIntoGroup(Window? owner, PanelGroupDto source,
        List<PanelGroupDto> sourceGroups, PanelGroupDto target)
    {
        if (source == null || sourceGroups == null || target == null) return null;
        if (ReferenceEquals(source, target) || !sourceGroups.Contains(source)) return null;

        string sourceName = PanelLibrary.DisplayGroupName(source);
        string targetGroupName = PanelLibrary.DisplayGroupName(target);
        PanelSceneTarget? located = PanelGroupTargets.LocateGroup(target);
        string targetSceneName = located?.PathName ?? PanelGroupTargets.CommonTitle;
        PanelLibrary.MergeCounts counts = PanelLibrary.PreviewMergeActions(source.Actions, target.Actions);
        bool willRefill = sourceGroups.Count == 1;
        string defaultName = PanelLibrary.DefaultGroupNameFor(sourceGroups);
        bool sourceIsCommon = ReferenceEquals(sourceGroups, PanelLibrary.Current.Context.Common);

        string message = MergeIntoGroupMessage(sourceName, source.Actions?.Count ?? 0, counts.Added,
            counts.Skipped, targetSceneName, targetGroupName, willRefill, defaultName, sourceIsCommon);
        if (!ConfirmDialog.Confirm(owner, "合并到分组", message, danger: true, okText: "确认合并"))
            return null;

        return PanelLibrary.MergeGroupIntoGroup(source, sourceGroups, target);
    }

    /// <summary>合并到场景：先弹确认框（目标场景 / 第一个分组名或新建同名组 / 计数 / 自动补组），取消返回 null。</summary>
    public static PanelLibrary.GroupMergeResult? ConfirmAndMergeIntoScene(Window? owner, PanelGroupDto source,
        List<PanelGroupDto> sourceGroups, PanelSceneTarget targetScene)
    {
        if (source == null || sourceGroups == null || targetScene == null) return null;
        if (ReferenceEquals(sourceGroups, targetScene.Groups) || !sourceGroups.Contains(source)) return null;

        string sourceName = PanelLibrary.DisplayGroupName(source);
        bool targetEmpty = targetScene.Groups.Count == 0;
        string targetGroupName = targetEmpty
            ? sourceName
            : PanelLibrary.DisplayGroupName(targetScene.Groups[0]);
        IReadOnlyList<string>? targetActions = targetEmpty ? null : targetScene.Groups[0].Actions;
        PanelLibrary.MergeCounts counts = PanelLibrary.PreviewMergeActions(source.Actions, targetActions);
        bool willRefill = sourceGroups.Count == 1;
        string defaultName = PanelLibrary.DefaultGroupNameFor(sourceGroups);
        bool sourceIsCommon = ReferenceEquals(sourceGroups, PanelLibrary.Current.Context.Common);

        string message = MergeIntoSceneMessage(sourceName, source.Actions?.Count ?? 0, counts.Added,
            counts.Skipped, targetScene.PathName, targetGroupName, targetEmpty, willRefill,
            defaultName, sourceIsCommon);
        if (!ConfirmDialog.Confirm(owner, "合并到场景", message, danger: true, okText: "确认合并"))
            return null;

        return PanelLibrary.MergeGroupIntoScene(source, sourceGroups, targetScene.Groups, targetScene.PathName);
    }

    /// <summary>合并到分组的确认文案（纯拼接，便于自测核对各项信息）。</summary>
    internal static string MergeIntoGroupMessage(string sourceName, int actionCount, int added, int skipped,
        string targetSceneName, string targetGroupName, bool willRefillSource, string defaultGroupName,
        bool sourceIsCommon)
    {
        var sb = new StringBuilder();
        sb.Append($"将把分组「{sourceName}」的 {actionCount} 个动作并入「{targetSceneName} › {targetGroupName}」。\n");
        AppendMergeCounts(sb, added, skipped);
        sb.Append($"合并后源分组「{sourceName}」会被移除。\n");
        AppendSourceRemovalNote(sb, willRefillSource, defaultGroupName, sourceIsCommon,
            $"源分组所在{(sourceIsCommon ? "通用区" : "场景")}只剩这一个分组");
        sb.Append("动作本体不会删除。");
        return sb.ToString();
    }

    /// <summary>合并到场景的确认文案（纯拼接）。</summary>
    internal static string MergeIntoSceneMessage(string sourceName, int actionCount, int added, int skipped,
        string targetSceneName, string targetGroupName, bool targetGroupCreated, bool willRefillSource,
        string defaultGroupName, bool sourceIsCommon)
    {
        var sb = new StringBuilder();
        sb.Append($"将把分组「{sourceName}」的 {actionCount} 个动作并入场景「{targetSceneName}」的");
        sb.Append(targetGroupCreated
            ? $"新建同名分组「{targetGroupName}」。\n"
            : $"分组「{targetGroupName}」。\n");
        if (targetGroupCreated)
            sb.Append($"目标场景「{targetSceneName}」暂无分组，将新建与源分组同名的分组「{targetGroupName}」接收动作。\n");
        AppendMergeCounts(sb, added, skipped);
        sb.Append($"合并后源分组「{sourceName}」会被移除。\n");
        AppendSourceRemovalNote(sb, willRefillSource, defaultGroupName, sourceIsCommon,
            $"源分组所在{(sourceIsCommon ? "通用区" : "场景")}只剩这一个分组");
        sb.Append("动作本体不会删除。");
        return sb.ToString();
    }

    /// <summary>移动结果文案（面板轻提示 / 设置页底部状态）。</summary>
    internal static string DescribeMove(PanelLibrary.GroupMoveResult result)
    {
        var sb = new StringBuilder($"已移动分组「{result.GroupName}」到「{result.TargetSceneName}」");
        if (!string.IsNullOrWhiteSpace(result.AutoGroupName))
            sb.Append($"；源处已自动补默认分组「{result.AutoGroupName}」");
        return sb.ToString();
    }

    /// <summary>合并结果文案。</summary>
    internal static string DescribeMerge(PanelLibrary.GroupMergeResult result)
    {
        var sb = new StringBuilder(
            $"已合并分组「{result.SourceGroupName}」到「{result.TargetSceneName} › {result.TargetGroupName}」：并入 {result.Added} 个，跳过重复 {result.Skipped} 个");
        if (result.TargetGroupCreated) sb.Append("（目标场景新建同名分组）");
        if (!string.IsNullOrWhiteSpace(result.AutoGroupName))
            sb.Append($"；源处已自动补默认分组「{result.AutoGroupName}」");
        return sb.ToString();
    }

    private static void AppendMergeCounts(StringBuilder sb, int added, int skipped) =>
        sb.Append($"预计并入 {added} 个动作，跳过重复引用 {skipped} 个。\n");

    private static void AppendSourceRemovalNote(StringBuilder sb, bool willRefill, string defaultGroupName,
        bool sourceIsCommon, string sceneLabel)
    {
        if (!willRefill) return;
        sb.Append($"{sceneLabel}，移除后将自动补默认空分组「{defaultGroupName}」。\n");
    }
}
