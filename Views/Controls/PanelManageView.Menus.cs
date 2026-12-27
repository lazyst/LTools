using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LTools.Config;
using LTools.Core;
using LTools.Core.Link;
using LTools.Features;
using LTools.Features.ActionGroups;
using LTools.Features.Builtin;
using LTools.Features.Floating;
using LTools.Features.Panel;

namespace LTools.Views.Controls;

/// <summary>PanelManageView 的「右键菜单」部分。</summary>
public partial class PanelManageView : UserControl
{
    // ============ 右键菜单 ============

    private static MenuItem Item(ContextMenu menu, string header, Action? invoke, string? icon = null,
        bool danger = false, string? gesture = null)
    {
        MenuItem mi = MenuBuild.Item(header,
            invoke == null ? null : () => Application.Current.Dispatcher.InvokeAsync(invoke),
            icon, danger, enabled: invoke != null, gesture: gesture);
        menu.Items.Add(mi);
        return mi;
    }

    private ContextMenu BuildSceneListBlankMenu()
    {
        var menu = new ContextMenu();
        Item(menu, "新建全局场景", () => CreateScene(global: true), "add");
        Item(menu, "新建上下文场景", () => CreateScene(global: false), "add");
        Item(menu, "新建窗口子场景", NewChildSceneForSelection, "add");
        return menu;
    }

    private ContextMenu BuildDetailBlankMenu()
    {
        var menu = new ContextMenu();
        var groups = GroupsOfSelectedScene();
        // 详情页空白处：默认落到本场景的第一个分组（与「新建组合动作」同一个落点）
        if (groups.Count > 0)
        {
            AddSimpleMenu(menu, groups[0]);
            Item(menu, "导入动作…", () => ImportActionToGroup(groups[0]), "import");
        }

        Item(menu, "新建组合动作", NewActionForSelectedScene, "combo");
        Item(menu, "新建脚本动作", NewScriptForSelectedScene, "script");
        Item(menu, "新建分组", AddGroupToSelectedScene, "add");
        PanelPasteMenu.Append(menu, groups.Count > 0 ? groups[0] : null, PasteIntoGroup);
        return menu;
    }

    /// <summary>「新建简单动作 ▸」：按预设建一个一步动作，放进这个分组。</summary>
    private void AddSimpleMenu(ItemsControl menu, PanelGroupDto group)
    {
        var simple = MenuBuild.Submenu(menu, "新建简单动作", "add");
        foreach (var kind in SimpleActions.Catalog)
        {
            SimpleActions.Kind captured = kind;
            var item = MenuBuild.Item(kind.Name, () => Dispatcher.InvokeAsync(() =>
            {
                if (PanelActionOps.AddSimple(Window.GetWindow(this), group, captured) != null) RefreshAll();
            }), icon: kind.Icon, tooltip: kind.Description);
            simple.Items.Add(item);
        }
    }

    private ContextMenu BuildSceneRowMenu(PanelSceneDto scene, bool isGlobal)
    {
        var menu = new ContextMenu();
        Item(menu, "重命名场景", () => RenameScene(scene), "edit");
        Item(menu, "新建组合动作", () => NewActionForScene(scene), "combo");
        Item(menu, "新建脚本动作", () => NewScriptForScene(scene), "script");
        Item(menu, "新建分组", () => AddGroupToScene(scene), "add");
        if (!isGlobal)
        {
            menu.Items.Add(new Separator());
            Item(menu, "新建窗口子场景", () => CreateChildScene(scene), "add");
        }
        menu.Items.Add(new Separator());
        Item(menu, "删除场景", () => DeleteScene(scene), "delete", danger: true);
        return menu;
    }

    private ContextMenu BuildGroupMenu(PanelGroupDto group, List<PanelGroupDto> groups)
    {
        var menu = new ContextMenu();
        Item(menu, "重命名分组", () => RenameGroup(group), "edit");
        AddSimpleMenu(menu, group);
        Item(menu, "新建组合动作", () => AddActionToGroup(group), "combo");
        Item(menu, "新建脚本动作", () => AddScriptToGroup(group), "script");
        Item(menu, "从动作池选择", () => AddExistingToGroup(group), "list");
        Item(menu, "导入动作…", () => ImportActionToGroup(group), "import");
        PanelPasteMenu.Append(menu, group, PasteIntoGroup);
        AddPickActionGroupMenu(menu, group);
        menu.Items.Add(new Separator());
        AddGroupTransferMenus(menu, group, groups);
        Item(menu, "删除分组", () => DeleteGroup(groups, group), "delete", danger: true);
        return menu;
    }

    /// <summary>分组右键「从动作组添加 ▸」：点动作组即把引用并入本分组末尾（动作组保持不变）。</summary>
    private void AddPickActionGroupMenu(ContextMenu menu, PanelGroupDto group)
    {
        ActionGroupTargetMenu.AppendPickForThisGroup(menu, groupId =>
            Dispatcher.InvokeAsync(() => AddActionGroupToGroup(group, groupId)));
    }

    private void AddActionGroupToGroup(PanelGroupDto group, string groupId)
    {
        PanelGroupDto? live = PanelLibrary.ResolveGroup(group);
        if (live == null)
        {
            SetStatus("目标分组已经不在了，刷新后再试", ok: false);
            return;
        }
        ActionGroupMergeIntoGroupOutcome outcome = ActionGroupOps.MergeIntoPanelGroup(groupId, live.Id);
        if (!outcome.Ok)
        {
            SetStatus(outcome.Error ?? "合并到场景分组失败", ok: false);
            return;
        }
        if (outcome.Counts.Added > 0)
        {
            RefreshAll();
            Features.SuperPanel.Refresh();
        }
        SetStatus(ActionGroupText.DescribeAppendIntoThisGroup(outcome.GroupName, outcome.SourceEmpty, outcome.Counts), ok: true);
    }

    /// <summary>「移动到场景 / 合并到分组 / 合并到场景」：跨区域目标由共用 helper 枚举，点击等菜单收起后再执行。</summary>
    private void AddGroupTransferMenus(ContextMenu menu, PanelGroupDto group, List<PanelGroupDto> groups)
    {
        bool added = PanelGroupMoveMenu.Append(menu, group, groups,
            target => Dispatcher.InvokeAsync(() => MoveGroupAcross(group, groups, target)),
            target => Dispatcher.InvokeAsync(() => MergeGroupIntoAcross(group, groups, target.Group)),
            target => Dispatcher.InvokeAsync(() => MergeGroupIntoSceneAcross(group, groups, target)));
        if (added) menu.Items.Add(new Separator());
    }

    private void MoveGroupAcross(PanelGroupDto source, List<PanelGroupDto> groups, PanelSceneTarget target)
    {
        PanelLibrary.GroupMoveResult? result = PanelGroupOps.Move(source, groups, target);
        if (result == null) return;
        RefreshAll();
        Features.SuperPanel.Refresh();
        SetStatus(PanelGroupOps.DescribeMove(result), ok: true);
    }

    private void MergeGroupIntoAcross(PanelGroupDto source, List<PanelGroupDto> groups, PanelGroupDto target)
    {
        PanelLibrary.GroupMergeResult? result =
            PanelGroupOps.ConfirmAndMergeIntoGroup(Window.GetWindow(this), source, groups, target);
        if (result is not { Merged: true }) return;
        RefreshAll();
        Features.SuperPanel.Refresh();
        SetStatus(PanelGroupOps.DescribeMerge(result), ok: true);
    }

    private void MergeGroupIntoSceneAcross(PanelGroupDto source, List<PanelGroupDto> groups, PanelSceneTarget target)
    {
        PanelLibrary.GroupMergeResult? result =
            PanelGroupOps.ConfirmAndMergeIntoScene(Window.GetWindow(this), source, groups, target);
        if (result is not { Merged: true }) return;
        RefreshAll();
        Features.SuperPanel.Refresh();
        SetStatus(PanelGroupOps.DescribeMerge(result), ok: true);
    }

    /// <summary>粘贴进某个分组（索引 -1 = 末尾）；粘完就地刷新场景页。</summary>
    private void PasteIntoGroup(PanelGroupDto group, int index)
    {
        if (PanelActionOps.Paste(group, index)) RefreshAll();
    }

    private void RenameScene(PanelSceneDto scene)
    {
        _selectedKey = scene.Id;
        _rulesExpanded = false;
        BuildSceneList();
        RenderDetail();
        Dispatcher.InvokeAsync(() =>
        {
            _sceneNameBox?.Focus();
            _sceneNameBox?.SelectAll();
        }, DispatcherPriority.Input);
    }

    private void RenameGroup(PanelGroupDto group)
    {
        if (!PanelGroupOps.Rename(Window.GetWindow(this), group)) return;
        RefreshAll();
        Features.SuperPanel.Refresh();
        SetStatus("分组名已保存", ok: true);
    }

    private void NewChildSceneForSelection()
    {
        var selected = PanelLibrary.FindScene(_selectedKey);
        if (selected != null && !PanelLibrary.Current.Global.Scenes.Contains(selected))
            CreateChildScene(selected);
        else
            SetStatus("请先在左侧选中一个上下文场景", ok: false);
    }

    private void CreateScene(bool global)
    {
        if (global)
        {
            var scene = PanelLibrary.NewScene("新场景");
            PanelLibrary.Current.Global.Scenes.Add(scene);
            PanelLibrary.Current.Global.ActiveSceneId = scene.Id;
            PanelLibrary.Save();
            _selectedKey = scene.Id;
            _rulesExpanded = false;
            SetStatus("已新建全局场景，可在右侧改名", ok: true);
        }
        else
        {
            var scene = PanelLibrary.NewScene("新程序");
            PanelLibrary.Current.Context.Scenes.Add(scene);
            PanelLibrary.Save();
            _selectedKey = scene.Id;
            _rulesExpanded = true;
            SetStatus("已新建上下文场景，请在右侧填写匹配条件", ok: true);
        }
        BuildSceneList();
        RenderDetail();
    }

    private void CreateChildScene(PanelSceneDto parent)
    {
        if (!string.IsNullOrEmpty(parent.ParentId))
            parent = PanelLibrary.FindScene(parent.ParentId!) ?? parent;

        var child = PanelLibrary.NewScene("新窗口");
        child.ParentId = parent.Id;
        child.Groups[0].Name = "常用";
        PanelLibrary.Current.Context.Scenes.Add(child);
        PanelLibrary.Save();
        _selectedKey = child.Id;
        _rulesExpanded = true;
        BuildSceneList();
        RenderDetail();
        SetStatus($"已在「{parent.Name}」下新建窗口子场景", ok: true);
    }

    private void NewActionForSelectedScene()
    {
        var groups = GroupsOfSelectedScene();
        if (groups.Count == 0) return;
        AddActionToGroup(groups[0]);
    }

    private void NewActionForScene(PanelSceneDto scene)
    {
        if (scene.Groups.Count == 0) return;
        AddActionToGroup(scene.Groups[0]);
    }

    private void NewScriptForSelectedScene()
    {
        var groups = GroupsOfSelectedScene();
        if (groups.Count == 0) return;
        AddScriptToGroup(groups[0]);
    }

    private void NewScriptForScene(PanelSceneDto scene)
    {
        if (scene.Groups.Count == 0) return;
        AddScriptToGroup(scene.Groups[0]);
    }

    private void AddGroupToSelectedScene()
    {
        var groups = GroupsOfSelectedScene();
        if (groups.Count == 0) return;
        AddGroupToScene(groups);
    }

    private void AddGroupToScene(PanelSceneDto scene) => AddGroupToScene(scene.Groups);

    private void AddGroupToScene(List<PanelGroupDto> groups)
    {
        groups.Add(PanelLibrary.NewGroup("新分组"));
        PanelLibrary.Save();
        RenderDetail();
    }

    private List<PanelGroupDto> GroupsOfSelectedScene()
    {
        if (_selectedKey == CommonKey) return PanelLibrary.Current.Context.Common;
        return PanelLibrary.FindScene(_selectedKey)?.Groups ?? PanelLibrary.Current.Context.Common;
    }

    private void AddActionToGroup(PanelGroupDto group)
    {
        PanelActionOps.AddNew(Window.GetWindow(this), group, _ => RefreshAll());
    }

    private void AddScriptToGroup(PanelGroupDto group)
    {
        PanelActionOps.AddNewScript(Window.GetWindow(this), group, _ => RefreshAll());
    }

    private void AddExistingToGroup(PanelGroupDto group)
    {
        if (PanelActionOps.AddExisting(Window.GetWindow(this), group)) RefreshAll();
    }

    private void ImportActionToGroup(PanelGroupDto group)
    {
        if (PanelActionOps.Import(Window.GetWindow(this), group).Count > 0) RefreshAll();
    }

    // ============ 拖入单动作包 ============

    /// <summary>认 <c>.ltact</c>（导入动作）与 <c>.ltag</c>（导入动作组）；别的文件不抢拖放（面板管理页本来就不接普通文件）。</summary>
    private void Root_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = PanelActionOps.IsActionDrop(e.Data) || PanelActionOps.IsActionGroupDrop(e.Data)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    /// <summary>
    /// 拖进来的动作包落到当前场景的第一个分组；没有分组就只进动作库。
    /// 拖进来的动作组包只导入动作组库（不自动挂进任何场景分组）。
    /// </summary>
    private void Root_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        bool importedGroup = false;
        if (PanelActionOps.TryGetDroppedActionGroups(e.Data, out string[] groupFiles))
        {
            List<BackupService.ActionGroupImportResult> results =
                ActionGroupImportService.ImportMany(groupFiles, out List<ActionGroupImportFailure> failures);
            if (results.Count > 0)
            {
                ConfigStore.NotifyChanged();
                importedGroup = true;
            }
            ToastService.Show(ActionGroupText.DescribeDraggedImport(results, failures), "导入动作组", 3200,
                results.Count > 0 ? ToastKind.success : ToastKind.warning, key: "panel:dropgroup");
        }

        if (!PanelActionOps.TryGetDroppedActions(e.Data, out string[] files)) return;

        PanelGroupDto? target = GroupsOfSelectedScene().FirstOrDefault();
        if (PanelActionOps.ImportFiles(Window.GetWindow(this), target, files).Count > 0 || importedGroup) RefreshAll();
    }

}
