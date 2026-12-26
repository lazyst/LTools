using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using System.Text;
using System.Threading.Tasks;
using LTools.Config;
using LTools.Core;
using LTools.Core.Ai;
using LTools.Core.Storage;
using LTools.Features;
using LTools.Features.Panel;
using LTools.Views.Controls;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;

namespace LTools.Views;

/// <summary>ConfigHelperWindow 的「备份 / 恢复」部分。</summary>
public partial class ConfigHelperWindow
{
    // ============ 备份 / 恢复 ============
    private async void BackupExport_Click(object sender, RoutedEventArgs e)
    {
        if (_backupBusy) return;
        bool res = BackupIncludeResourcesBox.IsChecked == true;
        bool notes = BackupIncludeNotesBox.IsChecked == true;

        var dlg = new SaveFileDialog
        {
            Filter = "LTools 备份 (*.ltbak)|*.ltbak",
            FileName = $"LTools-backup-{DateTime.Now:yyyyMMdd-HHmmss}",
            Title = "导出备份",
        };
        if (dlg.ShowDialog(this) != true) return;

        long size;
        try { size = await Task.Run(() => BackupService.EstimateSize(res, notes)); }
        catch (Exception ex)
        {
            ShowStatus("导出失败", ok: false);
            ConfirmDialog.Info(this, "备份", "导出失败: " + ex.Message);
            return;
        }
        if (size > BackupService.ExportWarnBytes
            && !ConfirmDialog.Confirm(this, "导出", $"备份约 {size / 1024.0 / 1024.0:F1} MB，确定导出吗？", okText: "确认导出"))
            return;

        _backupBusy = true;
        BackupStatusText.Text = "正在导出…";
        try
        {
            await Task.Run(() => BackupService.Export(dlg.FileName, res, notes));
            ShowStatus($"已导出到 {dlg.FileName}", ok: true);
            BackupStatusText.Text = "已导出：" + dlg.FileName;
        }
        catch (Exception ex)
        {
            ShowStatus("导出失败", ok: false);
            BackupStatusText.Text = "导出失败";
            ConfirmDialog.Info(this, "备份", "导出失败: " + ex.Message);
        }
        finally { _backupBusy = false; }
    }

    private async void BackupImport_Click(object sender, RoutedEventArgs e)
    {
        if (_backupBusy) return;
        var ofd = new OpenFileDialog
        {
            Filter = "LTools 备份 (*.ltbak)|*.ltbak",
            Title = "导入备份",
        };
        if (ofd.ShowDialog(this) != true) return;

        _backupBusy = true;
        BackupStatusText.Text = "正在读取备份…";
        BackupService.ImportPreview? preview = null;
        try
        {
            preview = await Task.Run(() => BackupService.Inspect(ofd.FileName));

            var msg = new StringBuilder();
            msg.AppendLine($"备份包含：{ScopeText(preview)}。");
            msg.AppendLine("导入会整体替换备份里包含的目录；备份未包含的目录保持不动。");
            msg.AppendLine();
            msg.AppendLine($"备份包含 {preview.ExecutableCount} 个可执行文件，并将替换当前配置。");
            if (preview.ExecutableCount > 0)
            {
                msg.AppendLine("导入后以下动作可能以管理员权限执行其中脚本：");
                if (preview.ResourceActionRefs.Count == 0)
                    msg.AppendLine("  （未发现引用 resources 的动作）");
                else
                    foreach (var r in preview.ResourceActionRefs) msg.AppendLine("  • " + r);
            }
            msg.Append("仅导入来源可信的备份。继续？");
            if (!ConfirmDialog.Confirm(this, "导入备份", msg.ToString(), okText: "确认导入"))
                return;

            BackupStatusText.Text = "正在导入…";
            BackupService.ImportResult result;
            try
            {
                result = await ApplyBackupImportAsync(preview);
            }
            catch (Exception ex)
            {
                ShowStatus("导入失败", ok: false);
                BackupStatusText.Text = "导入失败";
                ConfirmDialog.Info(this, "备份", "导入失败: " + ex.Message);
                return;
            }

            // 运行期状态（动作 / 快捷键 / AppState / 宏 / 触发 / 面板）整份重读，别在这里逐项再抄一遍
            try
            {
                await RefreshAfterBackupImportAsync();
            }
            catch (Exception ex)
            {
                ShowStatus("导入完成（界面刷新失败）", ok: false);
                BackupStatusText.Text = "数据已导入，但刷新界面失败，请重新加载或重启 LTools";
                ConfirmDialog.Info(this, "备份",
                    "备份数据已写入磁盘，但刷新界面失败：" + ex.Message + "\n请关闭并重新打开 LTools。");
                return;
            }

            ShowStatus("导入完成", ok: true);
            BackupStatusText.Text =
                $"导入完成：{result.ActionCount} 个动作、{result.SceneCount} 个全局场景（旧数据已备份为 .bak-{result.Timestamp}）";
        }
        catch (Exception ex)
        {
            ShowStatus("导入失败", ok: false);
            BackupStatusText.Text = "导入失败";
            ConfirmDialog.Info(this, "备份", "导入失败: " + ex.Message);
        }
        finally
        {
            BackupService.Cleanup(preview);
            _backupBusy = false;
        }
    }

    /// <summary>
    /// 浏览器确认之后的真实导入前半段：停下旧导航写入并等后台队列落完，再执行原子替换。
    /// 冒烟测试也走这一条，保证测的是点击「导入」的同一路径。
    /// </summary>
    internal async Task<BackupService.ImportResult> ApplyBackupImportAsync(BackupService.ImportPreview preview)
    {
        await QuiesceNavWritesForImportAsync();
        return await Task.Run(() => BackupService.Import(preview));
    }

    /// <summary>导入前停掉并排空会写 <c>ui.json</c> 的旧导航写入，防止旧内存态覆盖刚导入的配置。</summary>
    private async Task QuiesceNavWritesForImportAsync()
    {
        _navPersistTimer.Stop();
        _navDirty = false;
        Task pending = _navWrite;
        if (!pending.IsCompleted)
        {
            try { await pending; } catch { /* 旧写入失败不挡导入 */ }
        }
    }

    /// <summary>导入完成后：宿主重读配置并刷新已打开的界面、超级面板、速记与贴图；主执行器由 <c>config.changed(reload)</c> 同步刷新。</summary>
    internal async Task RefreshAfterBackupImportAsync()
    {
        ConfigStore.Reload();
        _navPersistTimer.Stop();
        _navDirty = false;
        _refreshDebounce.Stop();

        // 日志是进程级状态：Reload 里的 ApplyLogging 只在执行器跑，宿主这份自己配
        // （AppLog.Configure 不传 fileTag = 沿用当前的 host 标签，别写回共用的那份日志文件）
        var logCfg = SettingsStore.Read(ConfigPath).Logging ?? new LogConfig();
        AppLog.Configure(logCfg.Enabled, logCfg.Level, logCfg.RetentionDays);

        _initializing = true;
        try
        {
            PopulateToggles();
            PopulateRunNotice();
            PopulateActionRun();
            PopulateTrayDoubleClick();
            PopulateLogging();
        }
        finally { _initializing = false; }

        RefreshCreatedPages();
        // 当前可见页按新配置再回填一次（不写 ui.json；隐藏页下次切到会自然按新配置填充）
        if (_pagesReady && !string.IsNullOrEmpty(_currentNav))
        {
            bool restoring = _restoringNav;
            _restoringNav = true;
            try { ApplyNavPage(_currentNav); }
            finally { _restoringNav = restoring; }
        }

        // 面板 / 速记 / 贴图窗口立刻跟着新数据刷新；不等用户重开
        Features.SuperPanel.Refresh();
        Features.QuickNote.Refresh();
        Features.CapturePro.CapturePinManager.RefreshRecognition();
        await Task.CompletedTask;
    }

    private static string ScopeText(BackupService.ImportPreview preview)
    {
        var parts = new List<string> { "配置" };
        if (preview.IncludeActions) parts.Add($"动作 {preview.ActionCount} 个");
        if (preview.SceneCount > 0) parts.Add($"全局场景 {preview.SceneCount} 个");
        if (preview.IncludeSubActions) parts.Add("全局子动作");
        if (preview.IncludeResources) parts.Add("resources");
        if (preview.IncludeNotes) parts.Add("速记");
        if (preview.IncludeGuides) parts.Add("操作指南");
        if (preview.IncludeStaging) parts.Add("草稿暂存区");
        if (preview.IncludeState) parts.Add("跨动作状态");
        if (preview.IncludeCaptures) parts.Add("采集历史");
        if (preview.IncludePins) parts.Add("贴图历史");
        if (preview.IncludeIcons) parts.Add("自定义图标");
        return string.Join("、", parts);
    }

}
