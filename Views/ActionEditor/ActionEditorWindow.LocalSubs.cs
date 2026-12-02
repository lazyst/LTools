using System.Windows;

namespace LTools.Views;

/// <summary>
/// 动作内子动作的管理入口：列表里新建 / 编辑 / 删除，改动直接进当前动作的
/// <see cref="Core.Actions.ActionProgram.SubActions"/>，由编辑器的保存 / 撤销统一收尾。
/// </summary>
public partial class ActionEditorWindow
{
    private void LocalSubActions_Click(object sender, RoutedEventArgs e)
    {
        if (_isSubAction) return;

        PushUndo("动作内子动作");
        var dlg = new LocalSubActionsDialog(_program) { Owner = this };
        dlg.ShowDialog();

        // 步骤摘要、「调用子动作」的可选列表都按名字读当前程序，重建一次行即可。
        ReloadRows();

        // 子动作页开着：列表跟着刷新；正在编辑的那条被删了就回动作。
        if (SubListPane.Visibility == Visibility.Visible && _actionProgram != null)
        {
            if (_subDef != null && _isLocalSub && !_actionProgram.SubActions.Contains(_subDef))
            {
                if (SwitchToAction())
                {
                    _switching = true;
                    try { TargetNav.SelectedIndex = 0; }
                    finally { _switching = false; }
                    SetPageChrome(toolbox: true);
                }
            }
            else if (TargetNav.SelectedIndex == 1)
            {
                ShowSubPage(local: true);
            }
        }

        SetStatus($"动作内子动作：{_program.SubActions.Count} 个", hint: true);
    }
}
