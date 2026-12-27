using System;
using System.Windows;
using LTools.Core;
using LTools.Features.ActionGroups;

namespace LTools.Views;

/// <summary>
/// 导入动作组前的预览确认框：展示最终组名 / 同名副本、动作 / 依赖 / 子动作 / 图标 / 文件统计、
/// 可执行文件与缺失图标 / 资源引用警告与信任提示；确认后才由调用方执行导入。
/// </summary>
public partial class ActionGroupImportDialog : Window
{
    internal ActionGroupImportDialog(BackupService.ActionGroupImportPreview preview)
    {
        ArgumentNullException.ThrowIfNull(preview);
        InitializeComponent();
        Title = ActionGroupText.DialogTitleImport;
        PreviewText.Text = ActionGroupText.DescribeImportPreview(preview);
    }

    /// <summary>供冒烟 / 自测读取的预览正文。</summary>
    internal string PreviewTextValue => PreviewText.Text;

    private void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
