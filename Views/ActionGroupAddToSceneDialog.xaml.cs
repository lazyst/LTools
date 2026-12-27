using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using LTools.Features.ActionGroups;
using LTools.Features.Panel;

namespace LTools.Views;

/// <summary>管理页「添加到场景…」：先选目标场景，按当前面板分组即时预览新建 / 并入与计数，确认才写盘。</summary>
public partial class ActionGroupAddToSceneDialog : Window
{
    private readonly string _groupName;
    private readonly List<string> _actionIds;
    private bool _loading;

    /// <summary>确认后的目标场景键（<see cref="ActionGroupOps.SceneTargetKey"/>）。</summary>
    public string SelectedTargetKey { get; private set; } = "";

    public ActionGroupAddToSceneDialog(string groupId, string groupName, IReadOnlyList<string> actionIds)
    {
        InitializeComponent();
        _groupName = groupName;
        _actionIds = ActionGroupRules.DedupeIds(actionIds);
        Title = ActionGroupText.DialogTitleAddToScene;
        HeaderText.Text = $"动作组：{groupName}（{_actionIds.Count} 个动作）";

        _loading = true;
        AreaCombo.ItemsSource = PanelGroupTargets.Areas();
        if (AreaCombo.Items.Count > 0) AreaCombo.SelectedIndex = 0;
        _loading = false;
        RefreshScenes();
    }

    private void Target_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (ReferenceEquals(sender, AreaCombo)) RefreshScenes();
        else UpdatePreview();
    }

    private void RefreshScenes()
    {
        _loading = true;
        try
        {
            PanelAreaTargets? area = AreaCombo.SelectedItem as PanelAreaTargets;
            SceneCombo.ItemsSource = area?.Scenes ?? Array.Empty<PanelSceneTarget>();
            if (SceneCombo.Items.Count > 0) SceneCombo.SelectedIndex = 0;
        }
        finally { _loading = false; }
        UpdatePreview();
    }

    private void UpdatePreview()
    {
        if (SceneCombo.SelectedItem is not PanelSceneTarget target)
        {
            PreviewText.Text = "没有可添加的目标场景。";
            OkButton.IsEnabled = false;
            return;
        }
        SelectedTargetKey = ActionGroupOps.SceneTargetKey(target);
        ActionGroupSceneAddPreview preview = ActionGroupRules.PreviewAddToScene(_groupName, _actionIds, target.Groups);
        PreviewText.Text = ActionGroupText.DescribeAddToScenePreview(_groupName, target.PathName, preview);
        OkButton.IsEnabled = !preview.IsEmpty && preview.Added > 0;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(SelectedTargetKey) || !OkButton.IsEnabled) return;
        DialogResult = true;
    }
}
