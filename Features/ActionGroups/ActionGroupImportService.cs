using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using LTools.Config;
using LTools.Core;
using LTools.Core.Link;
using LTools.Core.Storage;

namespace LTools.Features.ActionGroups;

/// <summary>一个批量导入里失败的文件与原因。</summary>
internal sealed record ActionGroupImportFailure(string FileName, string Error);

/// <summary>
/// 动作组导入的 UI / 面板入口：预检在本地做；真正导入在宿主里经 <see cref="ActionEditBridge"/>
/// 交给执行器（动作 / 子动作 / 动作组配置的属主），本进程（执行器 / 冒烟 / 自测）直接走
/// <see cref="BackupService.ImportActionGroup"/>。一个文件失败不拦其它文件。
/// </summary>
internal static class ActionGroupImportService
{
    public static BackupService.ActionGroupImportPreview Inspect(string srcPath) =>
        BackupService.InspectActionGroup(srcPath);

    public static BackupService.ActionGroupImportResult? Import(string srcPath, out string? error)
    {
        error = null;
        if (!AppRole.IsUiHost)
        {
            try
            {
                return BackupService.ImportActionGroup(srcPath);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return null;
            }
        }

        BackupService.ActionGroupImportResult? result = ActionEditBridge.ImportGroup(srcPath, out error);
        if (result == null) return null;

        RegisterHostActions(result.ActionIds);
        ConfigStore.NotifyChanged();
        return result;
    }

    /// <summary>批量逐文件导入；返回成功的结果，失败按文件记入 <paramref name="failures"/>。</summary>
    public static List<BackupService.ActionGroupImportResult> ImportMany(IReadOnlyList<string> paths,
        out List<ActionGroupImportFailure> failures)
    {
        failures = new List<ActionGroupImportFailure>();
        var results = new List<BackupService.ActionGroupImportResult>();
        foreach (string path in paths)
        {
            if (!string.Equals(Path.GetExtension(path), BackupService.ActionGroupExtension,
                    StringComparison.OrdinalIgnoreCase))
                continue;
            BackupService.ActionGroupImportResult? result = Import(path, out string? error);
            if (result == null)
                failures.Add(new ActionGroupImportFailure(Path.GetFileName(path), error ?? "导入失败"));
            else
                results.Add(result);
        }
        return results;
    }

    /// <summary>宿主侧把执行器新建的动作镜像进自己的只读清单（执行器随后还会推 <c>actions.changed</c> 整份重读）。</summary>
    private static void RegisterHostActions(IReadOnlyList<string> actionIds)
    {
        string anchor = ConfigStore.Anchor;
        foreach (string id in actionIds)
        {
            try
            {
                string path = ActionStore.ActionPath(anchor, id);
                if (!File.Exists(path)) continue;
                ActionDto? dto = JsonSerializer.Deserialize<ActionDto>(
                    File.ReadAllText(path, Encoding.UTF8), ConfigBundle.Options);
                if (dto == null) continue;
                dto.Id = id;
                ActionRegistry.Register(dto);
            }
            catch (Exception ex)
            {
                AppLog.Warn("ActionGroups", $"导入动作组后登记动作 {id} 失败：{ex.Message}");
            }
        }
    }
}
