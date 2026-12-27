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
    private readonly ObservableCollection<BackupImportRow> _backupImportRows = new();

    /// <summary>窗口构造时只绑列表数据源；真正读盘在切到备份页 / 导入后 / 点刷新。</summary>
    private void InitBackupPage()
    {
        BackupImportList.ItemsSource = _backupImportRows;
        RefreshImportBackupList();
    }

    /// <summary>测试可注入的「打开备份目录」启动器（参数为要打开的绝对目录路径）。</summary>
    internal static Action<string>? BackupFolderLauncher { get; set; }

    /// <summary>用资源管理器打开一个存在的备份目录；路径缺失 / 启动失败返回 false 和可读原因。</summary>
    internal static bool TryOpenBackupFolder(string? path, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(path))
        {
            error = "没有可打开的备份目录";
            return false;
        }

        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception ex)
        {
            error = "路径无效：" + ex.Message;
            return false;
        }

        if (!Directory.Exists(full))
        {
            error = "备份目录不存在（还没有导入备份，或目录已被手动删除）";
            return false;
        }

        try
        {
            Action<string> open = BackupFolderLauncher ?? (p =>
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{p}\"") { UseShellExecute = true }));
            open(full);
            return true;
        }
        catch (Exception ex)
        {
            error = "打开备份位置失败：" + ex.Message;
            return false;
        }
    }

    /// <summary>重新读取 <c>backups/import/</c> 下的导入备份列表并刷新计数 / 空状态。</summary>
    private void RefreshImportBackupList()
    {
        List<BackupService.ImportBackupInfo> items;
        try
        {
            items = BackupService.ListImportBackups();
        }
        catch (Exception ex)
        {
            items = new List<BackupService.ImportBackupInfo>();
            AppLog.Warn("Backup", "读取导入备份列表失败：" + ex.Message);
        }

        _backupImportRows.Clear();
        foreach (BackupService.ImportBackupInfo info in items)
            _backupImportRows.Add(new BackupImportRow(info));

        long total = 0;
        foreach (BackupService.ImportBackupInfo info in items) total += info.SizeBytes;
        BackupImportSummaryText.Text = items.Count == 0
            ? ""
            : $"共 {items.Count} 组 · {FormatBackupSize(total)}";
        BackupImportList.Visibility = items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        BackupImportEmptyText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        BackupImportEmptyButton.IsEnabled = items.Count > 0;
    }

    private void BackupOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (!TryOpenBackupFolder(AppPaths.ImportBackupsDir, out string? error))
        {
            ConfirmDialog.Info(this, "打开备份位置", error ?? "无法打开备份目录");
            return;
        }
        ShowStatus("已打开备份位置", ok: true);
    }

    private void BackupImportRefresh_Click(object sender, RoutedEventArgs e)
    {
        RefreshImportBackupList();
        ShowStatus("导入备份列表已刷新", ok: true);
    }

    private void BackupImportOpenRow_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not BackupImportRow row) return;
        if (!TryOpenBackupFolder(row.FullPath, out string? error))
        {
            ConfirmDialog.Info(this, "打开备份位置", error ?? "无法打开备份目录");
            RefreshImportBackupList();
            return;
        }
        ShowStatus("已打开备份位置", ok: true);
    }

    private void BackupImportDeleteRow_Click(object sender, RoutedEventArgs e)
    {
        if (_backupBusy || (sender as Button)?.Tag is not BackupImportRow row) return;
        if (!ConfirmDialog.Confirm(this, "删除导入备份",
                $"确定删除导入备份「{row.Name}」吗？\n\n导入时间：{row.TimeText}\n包含：{row.DomainsText}\n占用：{row.SizeText}\n\n删除后无法恢复，当前配置与数据不受影响。",
                danger: true, okText: "删除"))
            return;

        if (!BackupService.DeleteImportBackup(row.Name, out string? error))
        {
            ConfirmDialog.Info(this, "删除导入备份失败", error ?? "未知原因");
            RefreshImportBackupList();
            return;
        }

        ShowStatus("已删除导入备份", ok: true);
        RefreshImportBackupList();
    }

    private void BackupImportEmpty_Click(object sender, RoutedEventArgs e)
    {
        if (_backupBusy || _backupImportRows.Count == 0) return;
        if (!ConfirmDialog.Confirm(this, "清空导入备份",
                $"backups/import/ 下的 {_backupImportRows.Count} 组导入备份会全部永久删除，不能恢复（当前配置与数据不受影响）。",
                danger: true, okText: "清空"))
            return;

        int deleted = BackupService.DeleteAllImportBackups(out List<string> failures);
        RefreshImportBackupList();
        if (failures.Count > 0)
        {
            string detail = string.Join("\n", failures.Take(8));
            if (failures.Count > 8) detail += $"\n…另有 {failures.Count - 8} 组";
            ConfirmDialog.Info(this, "清空导入备份",
                $"已删除 {deleted} 组，以下 {failures.Count} 组未能删除：\n" + detail);
            return;
        }
        ShowStatus($"已清空导入备份（{deleted} 组）", ok: true);
    }

    private static string FormatBackupSize(long bytes)
    {
        if (bytes < 1024) return bytes + " B";
        double kb = bytes / 1024.0;
        if (kb < 1024) return $"{kb:0.#} KB";
        double mb = kb / 1024.0;
        return mb < 1024 ? $"{mb:0.#} MB" : $"{mb / 1024.0:0.##} GB";
    }

    /// <summary>设置页「导入备份」列表的一行：把 <see cref="BackupService.ImportBackupInfo"/> 翻成界面字段。</summary>
    private sealed class BackupImportRow
    {
        public BackupImportRow(BackupService.ImportBackupInfo info)
        {
            Name = info.Name;
            FullPath = info.FullPath;
            TimeText = info.CreatedAt == DateTime.MinValue
                ? "时间未知"
                : info.CreatedAt.ToString("yyyy-MM-dd HH:mm:ss");
            DomainsText = info.DomainsText;
            SizeText = info.FileCount > 1
                ? $"{FormatBackupSize(info.SizeBytes)} · {info.FileCount} 个文件"
                : FormatBackupSize(info.SizeBytes);
            Title = $"{TimeText} · {info.Name}";
            string source = string.IsNullOrWhiteSpace(info.SourceName) ? "来源未知" : "来源 " + info.SourceName;
            Meta = $"{source} · {DomainsText}";
        }

        public string Name { get; }
        public string FullPath { get; }
        public string TimeText { get; }
        public string Title { get; }
        public string Meta { get; }
        public string DomainsText { get; }
        public string SizeText { get; }
    }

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
            string backupNote = string.IsNullOrEmpty(result.BackupGroup)
                ? "（没有旧数据需要备份）"
                : $"（旧数据已备份到 backups/import/{result.BackupGroup}）";
            BackupStatusText.Text =
                $"导入完成：{result.ActionCount} 个动作、{result.ActionGroupCount} 个动作组、{result.SceneCount} 个全局场景{backupNote}";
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
        Features.QuickNote.RefreshAfterImport();
        Features.CapturePro.CapturePinManager.RefreshRecognition();
        Features.CapturePro.PinStore.NotifyChanged();
        Features.CapturePro.CaptureCatalog.NotifyChanged();
        RefreshImportBackupList();
        await Task.CompletedTask;
    }

    private static string ScopeText(BackupService.ImportPreview preview)
    {
        var parts = new List<string> { "配置" };
        if (preview.IncludeActions) parts.Add($"动作 {preview.ActionCount} 个");
        if (preview.ActionGroupCount > 0) parts.Add($"动作组 {preview.ActionGroupCount} 个");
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
        if (preview.IncludeAi) parts.Add("AI 接入配置");
        if (preview.IncludeApi) parts.Add("本地接口配置");
        return string.Join("、", parts);
    }

}
