using System;
using System.Linq;
using System.Windows;
using LTools.Core.Actions;

namespace LTools.Views;

/// <summary>
/// 动作内子动作的列表：新建 / 编辑 / 删除。只改传入的 <see cref="ActionProgram.SubActions"/>，
/// 不落盘；保存与撤销由动作编辑器统一负责。
/// </summary>
public partial class LocalSubActionsDialog : Window
{
    private readonly ActionProgram _owner;

    public LocalSubActionsDialog(ActionProgram owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        InitializeComponent();
        _owner = owner;
        Refresh();
    }

    private SubActionDef? Selected => List.SelectedItem as SubActionDef;

    private void Refresh()
    {
        object? keep = Selected;
        List.ItemsSource = null;
        List.ItemsSource = _owner.SubActions;

        EmptyHint.Visibility = _owner.SubActions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (keep != null && _owner.SubActions.Contains((SubActionDef)keep))
            List.SelectedItem = keep;
        else if (_owner.SubActions.Count > 0)
            List.SelectedIndex = 0;
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        var dlg = ActionEditorWindow.ForLocalSubAction("新建动作内子动作", null, _owner);
        dlg.Owner = this;
        if (dlg.ShowDialog() != true || dlg.SubResult == null) return;

        _owner.SubActions.Add(dlg.SubResult);
        Refresh();
        List.SelectedItem = dlg.SubResult;
    }

    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        SubActionDef? selected = Selected;
        if (selected == null) return;

        int index = _owner.SubActions.IndexOf(selected);
        var dlg = ActionEditorWindow.ForLocalSubAction("编辑动作内子动作", selected, _owner);
        dlg.Owner = this;
        if (dlg.ShowDialog() != true || dlg.SubResult == null) return;

        _owner.SubActions[index] = dlg.SubResult;
        Refresh();
        List.SelectedItem = dlg.SubResult;
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        SubActionDef? selected = Selected;
        if (selected == null) return;

        int refs = ProgramWalker.AllSteps(_owner).Count(step =>
            step.Unit.Equals("sub.run", StringComparison.OrdinalIgnoreCase)
            && ProgramWalker.LiteralText(step, "subAction") is string id
            && string.Equals(id.Trim(), selected.Id, StringComparison.OrdinalIgnoreCase));

        string name = string.IsNullOrWhiteSpace(selected.Name) ? selected.Id : selected.Name;
        string body = refs == 0
            ? $"删除动作内子动作「{name}」？"
            : $"「{name}」还被 {refs} 步调用；删除后这些步骤会报「找不到子动作」。仍然删除？";

        if (!ConfirmDialog.Confirm(this, "删除动作内子动作", body, danger: true, okText: "删除")) return;

        _owner.SubActions.Remove(selected);
        Refresh();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
