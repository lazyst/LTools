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

    private void Rename_Click(object sender, RoutedEventArgs e)
    {
        SubActionDef? selected = Selected;
        if (selected == null) return;

        string oldId = (selected.Id ?? "").Trim();
        var (ok, value) = InputDialog.Show(this, "改动作内 id",
            $"「{oldId}」的新 id（字母 / 数字 / _ / -，动作内唯一）", oldId);
        if (!ok) return;

        string newId = (value ?? "").Trim();
        if (newId.Length == 0 || newId == oldId) return;
        if (!newId.All(ch => char.IsLetterOrDigit(ch) || ch == '_' || ch == '-'))
        {
            ConfirmDialog.Info(this, "改动作内 id", "id 只能用字母、数字、下划线和连字符。");
            return;
        }

        if (_owner.SubActions.Any(s => !ReferenceEquals(s, selected)
                && string.Equals((s.Id ?? "").Trim(), newId, StringComparison.OrdinalIgnoreCase)))
        {
            ConfirmDialog.Info(this, "改动作内 id", $"动作内已经有 id「{newId}」了。");
            return;
        }

        int refs = LocalSubActionRename.Apply(_owner, oldId, newId);
        selected.Id = newId;
        Refresh();
        List.SelectedItem = selected;

        if (refs > 0)
            ConfirmDialog.Info(this, "改动作内 id", $"已改名为「{newId}」，并同步了 {refs} 处引用。");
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
