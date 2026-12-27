using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using LTools.Core;
using LTools.Features.CapturePro;

namespace LTools.Features.ActionGroups;

/// <summary>动作组相关菜单标签、确认文案与结果提示（纯拼接，界面与自测共用同一份）。</summary>
internal static class ActionGroupText
{
    public const string DialogTitleDissolve = "解散动作组";
    public const string DialogTitleDelete = "删除动作组";
    public const string MenuDissolve = "解散动作组（保留动作）";
    public const string MenuDelete = "删除动作组（连同组内动作）";
    public const string MenuAddToScene = "添加到场景…";
    public const string MenuMergeIntoGroup = "合并到场景分组";
    public const string DialogTitleAddToScene = "添加到场景";
    public const string DialogTitleNewGroup = "新建动作组";
    public const string DialogTitleRename = "重命名动作组";
    public const string DialogTitleDeleteAction = "删除动作";
    public const string DialogTitleExport = "导出动作组";
    public const string DialogTitleImport = "导入动作组";
    public const string MenuExport = "导出动作组…";
    public const string ButtonImport = "导入动作组…";
    public const string ButtonExport = "导出动作组…";

    public const string EmptyGroupAddHint = "动作组为空，没有可添加的动作。";
    public const string EmptyGroupExportHint = "动作组为空，没有可导出的动作。";
    public const string ExportTrustHint = "导出包包含动作定义与素材，请确认里面没有不便分享的口令或路径。";

    public static string DeleteOkText(int liveActionCount) =>
        liveActionCount > 0 ? $"删除动作组及 {liveActionCount} 个动作" : "删除动作组";

    public static string DissolveMessage(string groupName, int actionCount)
    {
        if (actionCount <= 0)
        {
            return $"将解散动作组「{groupName}」。\n" +
                   "该动作组当前没有动作。\n" +
                   "解散后无法恢复。";
        }
        return $"将解散动作组「{groupName}」并移除它对 {actionCount} 个动作的引用。\n" +
               "组内动作保留在动作库；面板、热键、自动触发、悬浮项与其它动作组里的引用不受影响。\n" +
               "解散后无法恢复这个动作组的成员与顺序。";
    }

    public static string DeleteConfirmMessage(ActionGroupDeletePlan plan, int maxList = 8)
    {
        var sb = new StringBuilder();
        if (plan.Actions.Count == 0)
        {
            sb.Append($"将删除动作组「{plan.GroupName}」。");
            sb.Append(plan.MissingCount > 0
                ? $"\n该动作组当前没有可删除的动作（另有 {plan.MissingCount} 个引用的动作已不存在，将跳过）。"
                : "\n该动作组当前没有动作。");
            sb.Append("\n删除后无法恢复。");
            return sb.ToString();
        }

        sb.Append($"将删除动作组「{plan.GroupName}」及其组内 {plan.Actions.Count} 个动作。\n\n");
        sb.Append("以下为全部动作及其它引用位置：\n");
        foreach (ActionGroupDeleteImpact impact in plan.Actions.Take(maxList))
            sb.Append($"· {impact.Name} —— {impact.DescribeOtherReferences()}\n");
        if (plan.Actions.Count > maxList)
            sb.Append($"…还有 {plan.Actions.Count - maxList} 个动作\n");
        if (plan.MissingCount > 0)
            sb.Append($"另有 {plan.MissingCount} 个引用的动作已不存在，将跳过。\n");
        sb.Append("\n删除会一并清掉这些动作在面板分组、快捷键、自动触发、托盘菜单、悬浮项与其它动作组里的引用。\n");
        sb.Append("动作将移入回收站（保留 30 天，可在「回收站」恢复）；引用不会恢复，需要重新设置。\n");
        sb.Append("只想移除这个分组、保留动作时，请改用「解散动作组（保留动作）」。");
        return sb.ToString();
    }

    public static string DescribeAddToScene(string groupName, string sceneLabel, ActionGroupSceneAddResult result)
    {
        if (result.IsEmpty) return $"动作组「{groupName}」为空，没有可添加的动作。";
        string where = string.IsNullOrEmpty(sceneLabel) ? result.TargetGroupName : $"{sceneLabel} · {result.TargetGroupName}";
        if (result.CreatedGroup)
            return $"已将动作组「{groupName}」添加到「{sceneLabel}」：新建分组「{result.TargetGroupName}」，添加 {result.Added} 个动作";
        if (result.Added > 0)
            return $"已并入「{where}」：新增 {result.Added} 个，跳过重复 {result.Skipped} 个";
        return $"分组「{where}」已包含全部 {result.Skipped} 个引用，未重复添加";
    }

    public static string DescribeMergeIntoPanelGroup(
        string groupName, string sceneLabel, string targetGroupName,
        bool sourceEmpty, ActionGroupAppendCounts counts)
    {
        if (sourceEmpty) return $"动作组「{groupName}」为空，没有可添加的动作。";
        string where = string.IsNullOrEmpty(sceneLabel) ? targetGroupName : $"{sceneLabel} · {targetGroupName}";
        if (counts.Added > 0)
            return $"已并入「{where}」：新增 {counts.Added} 个动作，跳过重复 {counts.Skipped} 个。";
        return $"目标分组「{where}」已包含动作组「{groupName}」的全部引用，未新增。";
    }

    public static string DescribeAddToScenePreview(
        string groupName, string sceneLabel, ActionGroupSceneAddPreview preview)
    {
        if (preview.IsEmpty) return $"动作组「{groupName}」为空，没有可添加的动作。";
        if (preview.WillCreateGroup)
            return $"将在场景「{sceneLabel}」末尾新建分组「{preview.TargetGroupName}」，按顺序添加 {preview.Added} 个动作。";
        if (preview.Added > 0)
            return $"场景「{sceneLabel}」已有同名分组「{preview.TargetGroupName}」，将并入该分组末尾：\n" +
                   $"新增 {preview.Added} 个动作，跳过 {preview.Skipped} 个重复引用。";
        return $"分组「{preview.TargetGroupName}」已包含全部 {preview.Skipped} 个动作，不会新增引用。";
    }

    /// <summary>管理页「添加到场景」确认后的状态行文案。</summary>
    public static string DescribeAddToSceneStatus(string groupName, string sceneLabel, ActionGroupSceneAddResult result)
    {
        if (result.IsEmpty) return $"动作组「{groupName}」为空，没有可添加的动作。";
        string where = $"{sceneLabel} · {result.TargetGroupName}";
        if (result.CreatedGroup)
            return $"已添加到「{where}」：新增 {result.Added} 个动作。";
        if (result.Added > 0)
            return $"已并入「{where}」：新增 {result.Added} 个，跳过重复 {result.Skipped} 个。";
        return $"「{where}」已包含全部引用，未重复添加。";
    }

    /// <summary>面板分组菜单「从动作组添加」的结果文案（Toast / 状态行）。</summary>
    public static string DescribeAppendIntoThisGroup(string groupName, bool sourceEmpty, ActionGroupAppendCounts counts)
    {
        if (sourceEmpty) return $"动作组「{groupName}」为空，没有可添加的动作";
        if (counts.Added > 0)
            return $"已从动作组「{groupName}」并入 {counts.Added} 个动作，跳过重复 {counts.Skipped} 个";
        return $"本分组已包含动作组「{groupName}」的全部引用，未重复添加";
    }

    // ============ 导出 / 导入动作组 ============

    /// <summary>管理页导出前的确认文案：包内容摘要 + 信任提醒 + 资源引用 / 大包提示。</summary>
    public static string DescribeExportConfirm(BackupService.ActionGroupExportPlan plan)
    {
        var sb = new StringBuilder();
        sb.Append($"将导出动作组「{plan.GroupName}」：{plan.MemberCount} 个动作");
        if (plan.DependencyActionCount > 0) sb.Append($"，另含 {plan.DependencyActionCount} 个「启动动作」依赖动作");
        if (plan.SubActionCount > 0) sb.Append($"，{plan.SubActionCount} 个公共子动作");
        if (plan.IconCount > 0) sb.Append($"，{plan.IconCount} 个自定义图标");
        sb.Append($"，共 {plan.FileCount} 个文件，约 {CaptureCatalog.FormatBytes(plan.SizeBytes)}。\n");
        sb.Append("导出包不包含热键、自动触发、悬浮项、托盘菜单、面板、宏、AI / 本地接口配置或令牌。\n");
        sb.Append(ExportTrustHint);

        if (plan.ResourceActionNames.Count > 0)
        {
            string names = string.Join("、", plan.ResourceActionNames.Take(8).Select(n => $"「{n}」"));
            if (plan.ResourceActionNames.Count > 8) names += " 等";
            sb.Append($"\n有 {plan.ResourceActionNames.Count} 个动作引用了用户资源目录或绝对路径，" +
                      $"这些文件不会随包带走，导入端需要自行提供：{names}");
        }
        if (plan.SizeBytes > BackupService.ExportWarnBytes)
        {
            sb.Append($"\n导出包预计约 {CaptureCatalog.FormatBytes(plan.SizeBytes)}，超过 50 MB，" +
                      "导出与导入可能需要一些时间。");
        }
        return sb.ToString();
    }

    /// <summary>导入预览对话框正文（与 <see cref="BackupService.ActionGroupImportPreview"/> 对应）。</summary>
    public static string DescribeImportPreview(BackupService.ActionGroupImportPreview preview)
    {
        var sb = new StringBuilder();
        sb.Append($"文件：{preview.SourceName}\n");
        sb.Append($"动作组：{preview.GroupName}\n");
        if (preview.SameNameExists)
            sb.Append($"本机已有同名动作组，导入后将命名为「{preview.TargetName}」。\n");
        if (!string.IsNullOrWhiteSpace(preview.Description))
            sb.Append($"说明：{preview.Description}\n");

        sb.Append($"\n包含：{preview.MemberActionCount} 个动作（新建为独立动作；同名时自动加「副本」）\n");
        if (preview.DependencyActionCount > 0)
            sb.Append($"      {preview.DependencyActionCount} 个依赖动作（由「启动动作」步骤引用）\n");
        if (preview.Dependencies.Count > 0)
        {
            int reused = preview.Dependencies.Count(d => d.Reused);
            string reuse = reused > 0 ? $"，{reused} 个本机已有，将复用" : "";
            sb.Append($"      {preview.Dependencies.Count} 个公共子动作{reuse}\n");
        }
        if (preview.IconCount > 0)
            sb.Append($"      {preview.IconCount} 个自定义图标\n");
        sb.Append($"      共 {preview.FileCount} 个文件，约 {CaptureCatalog.FormatBytes(preview.SizeBytes)}\n");

        var executables = preview.Actions.Where(a => a.ExecutableCount > 0).ToList();
        if (executables.Count > 0)
        {
            sb.Append("\n以下动作含可执行文件，导入后可被运行：\n");
            foreach (BackupService.ActionGroupActionInfo action in executables)
                sb.Append($"  · {action.Name} —— {action.ExecutableSummary}\n");
        }

        if (preview.MissingCustomIcons.Count > 0)
            sb.Append($"\n缺少自定义图标 {preview.MissingCustomIcons.Count} 个，导入后相关动作回退默认图标。\n");
        if (preview.ResourceActionNames.Count > 0)
        {
            string names = string.Join("、", preview.ResourceActionNames.Select(n => $"「{n}」"));
            sb.Append($"\n{names}引用了 resources/ 目录或绝对路径，相关文件不会随包导入。\n");
        }

        sb.Append("\n[!] 仅导入来源可信的动作组包。动作将按原有步骤运行。");
        return sb.ToString();
    }

    /// <summary>单个动作组导入成功后的状态行文案。</summary>
    public static string DescribeImportResult(BackupService.ActionGroupImportResult result)
    {
        if (result.RenamedDueToConflict)
            return $"已导入动作组「{result.GroupName}」（本机已有同名动作组「{result.OriginalName}」，已自动改名）";
        return $"已导入动作组「{result.GroupName}」";
    }

    /// <summary>面板页拖入 <c>.ltag</c> 的 Toast 文案（不自动挂进场景）。</summary>
    public static string DescribeDraggedImport(
        IReadOnlyList<BackupService.ActionGroupImportResult> results,
        IReadOnlyList<ActionGroupImportFailure> failures)
    {
        var parts = new List<string>();
        if (results.Count == 1)
            parts.Add($"已导入动作组「{results[0].GroupName}」；可在 设置 → 动作 → 动作组 里添加到场景");
        else if (results.Count > 1)
            parts.Add($"已导入 {results.Count} 个动作组；可在 设置 → 动作 → 动作组 里添加到场景");
        if (failures.Count > 0)
        {
            string detail = string.Join("；", failures.Take(3).Select(f => $"{f.FileName}：{f.Error}"));
            if (failures.Count > 3) detail += $" 等 {failures.Count} 个";
            parts.Add($"{(results.Count > 0 ? "另有 " : "")}{failures.Count} 个文件导入失败（{detail}）");
        }
        return parts.Count > 0 ? string.Join("；", parts) : "没有可导入的动作组文件";
    }
}
