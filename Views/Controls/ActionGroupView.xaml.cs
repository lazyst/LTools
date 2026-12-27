using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LTools.Config;
using LTools.Core;
using LTools.Features;
using LTools.Features.ActionGroups;
using LTools.Features.Builtin;
using LTools.Features.Panel;
using LTools.Views;

namespace LTools.Views.Controls;

/// <summary>
/// 设置「动作 · 动作组」页：左侧动作组列表（搜索 / 拖动排序），右侧详情（改名 / 说明 / 成员多选 / 拖动排序 /
/// 添加到场景 / 合并到场景分组 / 复制 / 解散 / 删除影响清单）。
/// </summary>
public partial class ActionGroupView : UserControl
{
    private readonly SearchDebounce _searchDebounce;
    private ActionGroupFile _file = new();
    private string? _selectedId;
    private string? _descriptionGroupId;
    private bool _loaded;
    private bool _groupDragReady;

    private readonly HashSet<string> _selectedMemberIds = new(StringComparer.Ordinal);
    private int _memberAnchor = -1;
    private List<string> _visibleMemberIds = new();
    private readonly Dictionary<string, int> _memberIndex = new(StringComparer.Ordinal);

    private ActionGroupDragSort? _groupDrag;
    private ActionGroupDragSort? _memberDrag;

    public ActionGroupView()
    {
        InitializeComponent();
        _searchDebounce = new SearchDebounce(150, ApplySearch);
        Loaded += (_, _) =>
        {
            EnsureDragSort();
            if (!_loaded) Reload();
        };
        Unloaded += (_, _) => _searchDebounce.Cancel();
    }

    private Window? WindowOwner => Window.GetWindow(this);

    private Brush Res(string key) => (Brush)FindResource(key);

    private double HintFontSize() => FindResource("FontSizeHint") is double size ? size : 11.5;

    // ============ 刷新与列表 ============

    /// <summary>重新读取动作组域并重建界面（动作管理 / 面板变化后由设置窗口调用）。</summary>
    public void Reload()
    {
        _loaded = true;
        LoadCore(preserveSelection: true);
    }

    /// <summary>首次切到本页时载入；已载入过则不重复读盘。</summary>
    public void RefreshIfNeeded()
    {
        if (!_loaded) Reload();
    }

    private void LoadCore(bool preserveSelection)
    {
        try
        {
            _file = ActionGroupOps.Load();
        }
        catch (Exception ex)
        {
            _file = new ActionGroupFile();
            SetStatus("读取动作组失败：" + ex.Message, ok: false);
        }

        string? keep = preserveSelection ? _selectedId : null;
        if (keep == null || ActionGroupRules.FindById(_file, keep) == null)
            _selectedId = _file.Groups.FirstOrDefault()?.Id;
        else
            _selectedId = keep;
        PruneSelection();
        BuildGroupList();
        RenderDetail();
    }

    private void ApplySearch()
    {
        BuildGroupList();
        RenderDetail();
    }

    private void SelectGroup(string id)
    {
        if (string.Equals(_selectedId, id, StringComparison.Ordinal)) return;
        SaveDescription();
        _selectedId = id;
        _selectedMemberIds.Clear();
        _memberAnchor = -1;
        ApplyGroupRowStyles();
        RenderDetail();
    }

    private List<ActionGroupDto> FilteredGroups()
    {
        string filter = (SearchBox.Text ?? "").Trim();
        if (filter.Length == 0) return _file.Groups.ToList();
        return _file.Groups.Where(g => MatchesFilter(g, filter)).ToList();
    }

    private static bool MatchesFilter(ActionGroupDto group, string filter)
    {
        if (group.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase)) return true;
        if ((group.Description ?? "").Contains(filter, StringComparison.CurrentCultureIgnoreCase)) return true;
        foreach (string id in group.ActionIds)
        {
            ActionDto? action = ActionRegistry.FindById(id);
            string name = action == null ? id : (action.Name ?? "");
            if (name.Contains(filter, StringComparison.CurrentCultureIgnoreCase)) return true;
        }
        return false;
    }

    private void BuildGroupList()
    {
        GroupList.Children.Clear();
        List<ActionGroupDto> visible = FilteredGroups();
        string filter = (SearchBox.Text ?? "").Trim();

        if (visible.Count == 0 && filter.Length > 0)
            _selectedId = null;
        else if (visible.Count > 0 && (string.IsNullOrEmpty(_selectedId) || visible.All(g => g.Id != _selectedId)))
            _selectedId = visible[0].Id;

        if (filter.Length == 0)
            GroupCountText.Text = $"动作组（{_file.Groups.Count}）";
        else
            GroupCountText.Text = $"显示 {visible.Count} / 共 {_file.Groups.Count} 个动作组";

        foreach (ActionGroupDto group in visible)
            GroupList.Children.Add(BuildGroupRow(group));

        NoMatchHint.Visibility = filter.Length > 0 && visible.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private Border BuildGroupRow(ActionGroupDto group)
    {
        bool selected = string.Equals(group.Id, _selectedId, StringComparison.Ordinal);
        int count = ActionGroupRules.DedupeIds(group.ActionIds).Count;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var grip = new Border
        {
            Tag = "DragGrip",
            Width = 16,
            Cursor = Cursors.SizeAll,
            Background = Brushes.Transparent,
            ToolTip = "拖动调整动作组顺序",
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = "≡",
                Foreground = Res("HintTextBrush"),
                HorizontalAlignment = HorizontalAlignment.Left,
            },
        };
        grid.Children.Add(grip);

        var name = new TextBlock
        {
            Text = ActionGroupRules.NormalizeName(group.Name),
            Margin = new Thickness(4, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = ActionGroupRules.NormalizeName(group.Name),
        };
        Grid.SetColumn(name, 1);
        grid.Children.Add(name);

        var countText = new TextBlock
        {
            Text = count.ToString(),
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = HintFontSize(),
            Foreground = count == 0 ? Res("HintTextBrush") : Res("SecondaryTextBrush"),
        };
        Grid.SetColumn(countText, 2);
        grid.Children.Add(countText);

        var row = new Border
        {
            Tag = group.Id,
            Background = selected ? Res("SelectedBgBrush") : Res("SurfaceBrush"),
            BorderBrush = selected ? Res("PrimaryBrush") : Res("BorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 7, 10, 7),
            Margin = new Thickness(0, 0, 0, 4),
            Cursor = Cursors.Hand,
            Child = grid,
        };
        row.ContextMenu = BuildGroupMenu(group.Id);
        row.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left || IsInsideButton(e.OriginalSource as DependencyObject)) return;
            SelectGroup(group.Id);
            e.Handled = true;
        };
        row.PreviewMouseRightButtonDown += (_, _) =>
        {
            SelectGroup(group.Id);
            row.ContextMenu = BuildGroupMenu(group.Id);
        };
        return row;
    }

    private void ApplyGroupRowStyles()
    {
        foreach (UIElement child in GroupList.Children)
        {
            if (child is not Border row || row.Tag is not string id) continue;
            bool selected = string.Equals(id, _selectedId, StringComparison.Ordinal);
            row.Background = selected ? Res("SelectedBgBrush") : Res("SurfaceBrush");
            row.BorderBrush = selected ? Res("PrimaryBrush") : Res("BorderBrush");
        }
    }

    // ============ 右侧详情 ============

    private ActionGroupDto? SelectedGroup =>
        _selectedId == null ? null : ActionGroupRules.FindById(_file, _selectedId);

    private void RenderDetail()
    {
        ActionGroupDto? group = SelectedGroup;
        if (group == null)
        {
            DetailPanel.Visibility = Visibility.Collapsed;
            EmptyState.Visibility = Visibility.Visible;
            bool hasGroups = _file.Groups.Count > 0;
            EmptyStateText.Text = hasGroups
                ? "没有匹配的动作组。"
                : "还没有动作组。动作组把常用动作收成一组，可以把引用加到面板场景和分组。";
            EmptyNewButton.Visibility = hasGroups ? Visibility.Collapsed : Visibility.Visible;
            _descriptionGroupId = null;
            return;
        }

        EmptyState.Visibility = Visibility.Collapsed;
        DetailPanel.Visibility = Visibility.Visible;
        GroupNameText.Text = ActionGroupRules.NormalizeName(group.Name);
        GroupNameText.ToolTip = $"{ActionGroupRules.NormalizeName(group.Name)}（双击重命名）";
        bool descriptionSameGroup = string.Equals(_descriptionGroupId, group.Id, StringComparison.Ordinal);
        _descriptionGroupId = group.Id;
        if (!descriptionSameGroup || !DescriptionBox.IsKeyboardFocusWithin)
            DescriptionBox.Text = group.Description ?? "";

        List<string> ids = ActionGroupRules.DedupeIds(group.ActionIds);
        MemberCountText.Text = $"动作（{ids.Count}）";
        _visibleMemberIds = ids;
        _memberIndex.Clear();
        for (int i = 0; i < ids.Count; i++) _memberIndex[ids[i]] = i;
        foreach (string selected in _selectedMemberIds.ToList())
            if (!_memberIndex.ContainsKey(selected)) _selectedMemberIds.Remove(selected);
        if (_memberAnchor >= ids.Count) _memberAnchor = -1;

        MemberList.Children.Clear();
        foreach (string id in ids)
            MemberList.Children.Add(BuildMemberRow(id));
        EmptyGroupHint.Visibility = ids.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ApplyMemberSelectionVisuals();
    }

    private Border BuildMemberRow(string actionId)
    {
        ActionDto? action = ActionRegistry.FindById(actionId);
        bool missing = action == null;
        bool selected = _selectedMemberIds.Contains(actionId);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var grip = new Border
        {
            Tag = "DragGrip",
            Width = 16,
            Cursor = Cursors.SizeAll,
            Background = Brushes.Transparent,
            ToolTip = "拖动调整动作顺序",
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = "≡",
                Foreground = Res("HintTextBrush"),
                HorizontalAlignment = HorizontalAlignment.Left,
            },
        };
        grid.Children.Add(grip);

        var icon = new ActionIconView
        {
            IconRef = action != null
                ? ActionIconRef.ForAction(action)
                : ActionIconRef.FromKey(IconCatalog.Default),
            Width = 18,
            Height = 18,
            Weight = ActionIconWeight.Regular,
            Foreground = Res("TextBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 0, 0),
        };
        Grid.SetColumn(icon, 1);
        grid.Children.Add(icon);

        var text = new StackPanel { Margin = new Thickness(10, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock
        {
            Text = action?.Name ?? "（动作已不存在）",
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = missing ? Res("SecondaryTextBrush") : Res("TextBrush"),
            ToolTip = action?.Name ?? actionId,
        });
        if (missing)
        {
            text.Children.Add(new TextBlock
            {
                Text = actionId,
                FontSize = HintFontSize(),
                Foreground = Res("DangerBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
        }
        Grid.SetColumn(text, 2);
        grid.Children.Add(text);

        var edit = new Button
        {
            Content = "✎",
            Style = (Style)FindResource("IconMiniBtn"),
            ToolTip = "编辑动作",
            IsEnabled = !missing,
            VerticalAlignment = VerticalAlignment.Center,
        };
        edit.Click += (_, _) => EditMember(actionId);
        Grid.SetColumn(edit, 3);
        grid.Children.Add(edit);

        var remove = new Button
        {
            Content = "×",
            Style = (Style)FindResource("IconMiniBtn"),
            ToolTip = "从动作组移除",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0, 0, 0),
        };
        remove.Click += (_, _) => RemoveMember(actionId);
        Grid.SetColumn(remove, 4);
        grid.Children.Add(remove);

        var row = new Border
        {
            Tag = actionId,
            Background = selected ? Res("SelectedBgBrush") : Brushes.Transparent,
            BorderBrush = selected ? Res("PrimaryBrush") : Brushes.Transparent,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(6, 5, 6, 5),
            Margin = new Thickness(0, 0, 0, 3),
            Child = grid,
        };
        row.ContextMenu = BuildMemberMenu(actionId);
        row.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left || IsInsideButton(e.OriginalSource as DependencyObject)) return;
            OnMemberClicked(actionId, e);
            e.Handled = true;
        };
        row.PreviewMouseRightButtonDown += (_, _) => row.ContextMenu = BuildMemberMenu(actionId);
        return row;
    }

    private void OnMemberClicked(string actionId, MouseButtonEventArgs e)
    {
        if (!_memberIndex.TryGetValue(actionId, out int index)) return;
        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;

        if (shift && _memberAnchor >= 0 && _memberAnchor < _visibleMemberIds.Count)
        {
            _selectedMemberIds.Clear();
            int from = Math.Min(_memberAnchor, index);
            int to = Math.Max(_memberAnchor, index);
            for (int i = from; i <= to; i++) _selectedMemberIds.Add(_visibleMemberIds[i]);
        }
        else if (ctrl)
        {
            if (!_selectedMemberIds.Remove(actionId)) _selectedMemberIds.Add(actionId);
            _memberAnchor = index;
        }
        else
        {
            _selectedMemberIds.Clear();
            _selectedMemberIds.Add(actionId);
            _memberAnchor = index;
        }
        ApplyMemberSelectionVisuals();
    }

    private void ApplyMemberSelectionVisuals()
    {
        foreach (UIElement child in MemberList.Children)
        {
            if (child is not Border row || row.Tag is not string id) continue;
            bool selected = _selectedMemberIds.Contains(id);
            row.Background = selected ? Res("SelectedBgBrush") : Brushes.Transparent;
            row.BorderBrush = selected ? Res("PrimaryBrush") : Brushes.Transparent;
        }
        int count = _selectedMemberIds.Count;
        RemoveSelectedButton.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RemoveSelectedButton.Content = $"移除所选（{count}）";
    }

    private void PruneSelection()
    {
        ActionGroupDto? group = SelectedGroup;
        if (group == null)
        {
            _selectedMemberIds.Clear();
            return;
        }
        var ids = new HashSet<string>(ActionGroupRules.DedupeIds(group.ActionIds), StringComparer.Ordinal);
        _selectedMemberIds.RemoveWhere(id => !ids.Contains(id));
    }

    private static bool IsInsideButton(DependencyObject? source)
    {
        for (DependencyObject? node = source; node != null;
             node = node is Visual or System.Windows.Media.Media3D.Visual3D
                 ? VisualTreeHelper.GetParent(node)
                 : LogicalTreeHelper.GetParent(node))
        {
            if (node is Button) return true;
        }
        return false;
    }

    // ============ 拖动排序 ============

    private void EnsureDragSort()
    {
        if (_groupDragReady) return;
        Window? window = Window.GetWindow(this);
        if (window == null) return;
        _groupDragReady = true;

        _groupDrag = new ActionGroupDragSort(window, DragLayer, GroupList, (from, to) =>
            ActionGroupOps.MoveGroup(from, to));
        _groupDrag.AllowDrag = () => string.IsNullOrWhiteSpace((SearchBox.Text ?? "").Trim());
        _groupDrag.Finished = () =>
        {
            if (_groupDrag.LastCommitChanged)
            {
                LoadCore(preserveSelection: true);
                SetStatus("动作组顺序已保存", ok: true);
            }
        };

        _memberDrag = new ActionGroupDragSort(window, DragLayer, MemberList, (from, to) =>
            _selectedId != null && ActionGroupOps.MoveMember(_selectedId, from, to));
        _memberDrag.AllowDrag = () => _selectedId != null;
        _memberDrag.Finished = () =>
        {
            if (_memberDrag.LastCommitChanged)
            {
                LoadCore(preserveSelection: true);
                SetStatus("成员顺序已保存", ok: true);
            }
        };
    }

    // ============ 顶部与左侧操作 ============

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => _searchDebounce.Signal();

    private void SetStatus(string text, bool ok)
    {
        StatusText.Text = text;
        StatusText.Foreground = ok ? Res("SecondaryTextBrush") : Res("DangerBrush");
    }

    private void NewGroup_Click(object sender, RoutedEventArgs e)
    {
        List<ActionGroupDto> groups;
        try { groups = ActionGroupOps.Load().Groups; }
        catch (Exception ex) { SetStatus("读取动作组失败：" + ex.Message, false); return; }

        string suggested = ActionGroupRules.SuggestNewName(groups);
        var (ok, value) = InputDialog.Show(WindowOwner, ActionGroupText.DialogTitleNewGroup,
            "输入动作组名称：", suggested, validate: text => ActionGroupRules.ValidateName(text, groups));
        if (!ok) return;
        string? error = ActionGroupOps.Create(value, out ActionGroupDto? created);
        if (error != null)
        {
            ConfirmDialog.Info(WindowOwner, ActionGroupText.DialogTitleNewGroup, error);
            return;
        }
        _selectedId = created?.Id;
        _selectedMemberIds.Clear();
        LoadCore(preserveSelection: true);
        SetStatus($"已新建动作组「{ActionGroupRules.NormalizeName(created?.Name)}」", ok: true);
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => DescriptionBox.Focus());
    }

    private void RenameGroup_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedId != null) RenameGroup(_selectedId);
    }

    private void GroupNameText_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && _selectedId != null)
        {
            RenameGroup(_selectedId);
            e.Handled = true;
        }
    }

    private void RenameGroup(string id)
    {
        ActionGroupFile file;
        try { file = ActionGroupOps.Load(); }
        catch (Exception ex) { SetStatus("读取动作组失败：" + ex.Message, false); return; }
        ActionGroupDto? group = ActionGroupRules.FindById(file, id);
        if (group == null)
        {
            LoadCore(preserveSelection: false);
            SetStatus("动作组已经不在了，刷新后再试", ok: false);
            return;
        }
        var (ok, value) = InputDialog.Show(WindowOwner, ActionGroupText.DialogTitleRename,
            "输入新的动作组名称：", group.Name,
            validate: text => ActionGroupRules.ValidateName(text, file.Groups, id));
        if (!ok) return;
        string name = ActionGroupRules.NormalizeName(value);
        if (string.Equals(name, ActionGroupRules.NormalizeName(group.Name), StringComparison.Ordinal)) return;
        string? error = ActionGroupOps.Rename(id, name);
        if (error != null)
        {
            SetStatus(error, ok: false);
            return;
        }
        LoadCore(preserveSelection: true);
        SetStatus($"已重命名为「{name}」", ok: true);
    }

    private void DescriptionBox_LostFocus(object sender, RoutedEventArgs e) => SaveDescription();

    private void DescriptionBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            SaveDescription();
            e.Handled = true;
        }
    }

    private void SaveDescription()
    {
        string? id = _descriptionGroupId;
        if (string.IsNullOrEmpty(id)) return;
        string? error = ActionGroupOps.SetDescription(id, DescriptionBox.Text, out bool changed);
        if (error != null)
        {
            SetStatus(error, ok: false);
            LoadCore(preserveSelection: true);
            return;
        }
        if (!changed) return;
        LoadCore(preserveSelection: true);
        SetStatus("说明已保存", ok: true);
    }

    private void AddAction_Click(object sender, RoutedEventArgs e)
    {
        ActionGroupDto? group = SelectedGroup;
        if (group == null) return;
        if (ActionRegistry.All.Count == 0)
        {
            ConfirmDialog.Info(WindowOwner, "添加动作", "动作库还是空的，先到「动作管理」新建动作。");
            return;
        }
        List<string> picked = ActionPoolPicker.ShowMany(WindowOwner, "添加动作到动作组",
            ActionGroupRules.DedupeIds(group.ActionIds));
        if (picked.Count == 0) return;
        ActionGroupAppendCounts counts = ActionGroupOps.AddActions(group.Id, picked);
        LoadCore(preserveSelection: true);
        if (counts.Added <= 0)
        {
            SetStatus("选中的动作都已在本组，没有新增。", ok: true);
            return;
        }
        SetStatus(counts.Skipped > 0
            ? $"已添加 {counts.Added} 个动作（跳过 {counts.Skipped} 个已在本组的动作）"
            : $"已添加 {counts.Added} 个动作", ok: true);
    }

    private void RemoveSelected_Click(object sender, RoutedEventArgs e) => RemoveSelectedMembers();

    private void View_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete) return;
        if (Keyboard.FocusedElement is TextBox or ComboBox) return;
        if (_selectedMemberIds.Count == 0) return;
        RemoveSelectedMembers();
        e.Handled = true;
    }

    private void RemoveSelectedMembers()
    {
        ActionGroupDto? group = SelectedGroup;
        if (group == null) return;
        List<string> ids = _selectedMemberIds.ToList();
        if (ids.Count == 0) return;
        int removed = ActionGroupOps.RemoveActions(group.Id, ids);
        _selectedMemberIds.Clear();
        _memberAnchor = -1;
        LoadCore(preserveSelection: true);
        if (removed > 0) SetStatus($"已移除 {removed} 个引用（动作仍保留在动作库）", ok: true);
    }

    private void RemoveMember(string actionId)
    {
        ActionGroupDto? group = SelectedGroup;
        if (group == null) return;
        int removed = ActionGroupOps.RemoveActions(group.Id, new[] { actionId });
        _selectedMemberIds.Remove(actionId);
        LoadCore(preserveSelection: true);
        if (removed > 0) SetStatus("已从动作组移除（动作仍保留在动作库）", ok: true);
    }

    private void EditMember(string actionId)
    {
        if (ActionRegistry.FindById(actionId) == null) return;
        PanelActionOps.Edit(WindowOwner, actionId, () => Dispatcher.InvokeAsync(() => LoadCore(preserveSelection: true)));
    }

    // ============ 复制 / 解散 / 删除 ============

    private void MoreMenu_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedId == null) return;
        ContextMenu menu = BuildGroupMenu(_selectedId);
        MoreMenuButton.ContextMenu = menu;
        menu.PlacementTarget = MoreMenuButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private ContextMenu BuildGroupMenu(string id)
    {
        var menu = new ContextMenu();
        menu.Items.Add(MenuBuild.Item(ActionGroupText.MenuAddToScene, () => AddToScene(id), icon: "folder"));
        ActionGroupTargetMenu.AppendMergeIntoPanelGroups(menu, targetId =>
            Dispatcher.InvokeAsync(() => MergeIntoPanelGroup(id, targetId)));
        menu.Items.Add(MenuBuild.Item(ActionGroupText.MenuExport, () => ExportGroup(id), icon: "download"));
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuBuild.Item("重命名动作组…", () => RenameGroup(id), icon: "edit"));
        menu.Items.Add(MenuBuild.Item("复制动作组", () => CopyGroup(id), icon: "copy"));
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuBuild.Item(ActionGroupText.MenuDissolve, () => DissolveGroup(id), danger: true));
        menu.Items.Add(MenuBuild.Item(ActionGroupText.MenuDelete, () => DeleteGroup(id), danger: true, icon: "delete"));
        return menu;
    }

    private ContextMenu BuildMemberMenu(string actionId)
    {
        var menu = new ContextMenu();
        MenuItem edit = MenuBuild.Item("编辑动作", () => EditMember(actionId), icon: "edit",
            enabled: ActionRegistry.FindById(actionId) != null);
        menu.Items.Add(edit);
        menu.Items.Add(MenuBuild.Item("从动作组移除", () => RemoveMember(actionId)));
        return menu;
    }

    private void CopyGroup(string id)
    {
        ActionGroupDto? copy = ActionGroupOps.Copy(id, out string? error);
        if (copy == null)
        {
            SetStatus(error ?? "复制动作组失败", ok: false);
            return;
        }
        _selectedId = copy.Id;
        _selectedMemberIds.Clear();
        LoadCore(preserveSelection: true);
        SetStatus($"已复制为「{copy.Name}」", ok: true);
    }

    private void DissolveGroup(string id)
    {
        ActionGroupDto? group = ActionGroupRules.FindById(ActionGroupOps.Load(), id);
        if (group == null)
        {
            LoadCore(preserveSelection: false);
            SetStatus("动作组已经不在了，刷新后再试", ok: false);
            return;
        }
        string name = ActionGroupRules.NormalizeName(group.Name);
        int count = ActionGroupRules.DedupeIds(group.ActionIds).Count;
        if (!ConfirmDialog.Confirm(WindowOwner, ActionGroupText.DialogTitleDissolve,
                ActionGroupText.DissolveMessage(name, count), danger: true, okText: "解散"))
            return;
        SelectNeighborAfterRemoving(id);
        if (!ActionGroupOps.Dissolve(id, out name, out count, out string? error))
        {
            SetStatus(error ?? "解散动作组失败", ok: false);
            LoadCore(preserveSelection: true);
            return;
        }
        LoadCore(preserveSelection: true);
        SetStatus($"已解散动作组「{name}」", ok: true);
    }

    private void DeleteGroup(string id)
    {
        ActionGroupDeletePlan? plan = ActionGroupOps.BuildDeletePlan(id, out string? error);
        if (plan == null)
        {
            SetStatus(error ?? "动作组已经不在了，刷新后再试", ok: false);
            LoadCore(preserveSelection: false);
            return;
        }
        if (!ConfirmDialog.Confirm(WindowOwner, ActionGroupText.DialogTitleDelete,
                ActionGroupText.DeleteConfirmMessage(plan), danger: true,
                okText: ActionGroupText.DeleteOkText(plan.TotalToDelete)))
            return;
        SelectNeighborAfterRemoving(id);
        ActionGroupDeleteOutcome outcome = ActionGroupOps.DeleteGroupAndActions(id);
        LoadCore(preserveSelection: true);
        if (!outcome.GroupRemoved)
        {
            SetStatus(outcome.Error ?? "删除动作组失败", ok: false);
            return;
        }
        if (outcome.Failures.Count > 0)
        {
            var first = outcome.Failures[0];
            SetStatus($"已删除动作组「{outcome.GroupName}」；删除动作：成功 {outcome.Deleted} 个，失败 {outcome.Failures.Count} 个" +
                      $"（{first.Name}：{first.Error}）", ok: false);
            return;
        }
        SetStatus($"已删除动作组「{outcome.GroupName}」及 {outcome.Deleted} 个动作", ok: true);
    }

    private void SelectNeighborAfterRemoving(string id)
    {
        int index = _file.Groups.FindIndex(g => string.Equals(g.Id, id, StringComparison.Ordinal));
        if (index < 0) return;
        string? next = null;
        if (index + 1 < _file.Groups.Count) next = _file.Groups[index + 1].Id;
        else if (index - 1 >= 0) next = _file.Groups[index - 1].Id;
        _selectedId = next;
    }

    // ============ 场景联动 ============

    private void AddToScene_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedId != null) AddToScene(_selectedId);
    }

    private void AddToScene(string id)
    {
        ActionGroupDto? group = ActionGroupRules.FindById(ActionGroupOps.Load(), id);
        if (group == null)
        {
            SetStatus("动作组已经不在了，刷新后再试", ok: false);
            return;
        }
        if (ActionGroupRules.DedupeIds(group.ActionIds).Count == 0)
        {
            ConfirmDialog.Info(WindowOwner, ActionGroupText.DialogTitleAddToScene, ActionGroupText.EmptyGroupAddHint);
            return;
        }
        var dialog = new ActionGroupAddToSceneDialog(group.Id, ActionGroupRules.NormalizeName(group.Name), group.ActionIds);
        if (WindowDialogs.ShowDialog(dialog, WindowOwner) != true) return;
        string targetKey = dialog.SelectedTargetKey;
        PanelSceneTarget? target = ActionGroupOps.FindSceneTarget(targetKey);
        ActionGroupAddToSceneOutcome outcome = ActionGroupOps.AddToScene(id, targetKey);
        if (!outcome.Ok)
        {
            SetStatus(outcome.Error ?? "添加到场景失败", ok: false);
            return;
        }
        if (outcome.Result.Applied)
        {
            Features.SuperPanel.Refresh();
            ConfigStore.NotifyChanged();
        }
        string sceneLabel = target?.PathName ?? outcome.SceneLabel;
        SetStatus(ActionGroupText.DescribeAddToSceneStatus(outcome.GroupName, sceneLabel, outcome.Result), ok: true);
    }

    private void MergeGroup_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedId == null) return;
        string groupId = _selectedId;
        var menu = new ContextMenu();
        if (!ActionGroupTargetMenu.AppendMergeIntoPanelGroups(menu, targetId =>
                Dispatcher.InvokeAsync(() => MergeIntoPanelGroup(groupId, targetId))))
        {
            SetStatus("没有可合并的面板分组目标。", ok: false);
            return;
        }
        MergeGroupButton.ContextMenu = menu;
        menu.PlacementTarget = MergeGroupButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void MergeIntoPanelGroup(string groupId, string targetGroupId)
    {
        ActionGroupMergeIntoGroupOutcome outcome = ActionGroupOps.MergeIntoPanelGroup(groupId, targetGroupId);
        if (!outcome.Ok)
        {
            SetStatus(outcome.Error ?? "合并到场景分组失败", ok: false);
            return;
        }
        if (outcome.Counts.Added > 0)
        {
            Features.SuperPanel.Refresh();
            ConfigStore.NotifyChanged();
        }
        string text = ActionGroupText.DescribeMergeIntoPanelGroup(outcome.GroupName, outcome.SceneLabel,
            outcome.TargetGroupName, outcome.SourceEmpty, outcome.Counts);
        SetStatus(text, ok: true);
    }

    // ============ 导出 / 导入动作组（.ltag） ============

    private void ImportGroup_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "LTools 动作组 (*.ltag)|*.ltag",
            DefaultExt = BackupService.ActionGroupExtension,
            CheckFileExists = true,
            Multiselect = true,
            Title = ActionGroupText.DialogTitleImport,
        };
        if (dlg.ShowDialog(WindowOwner) == true) ImportGroupFiles(dlg.FileNames);
    }

    private void View_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = PanelActionOps.IsActionGroupDrop(e.Data) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void View_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (!PanelActionOps.TryGetDroppedActionGroups(e.Data, out string[] files)) return;
        int total = files.Length;
        if (e.Data.GetDataPresent(DataFormats.FileDrop)
            && e.Data.GetData(DataFormats.FileDrop) is string[] all) total = all.Length;
        ImportGroupFiles(files, Math.Max(0, total - files.Length));
    }

    /// <summary>逐个预检 + 预览确认 + 导入；一个坏包不拦其余文件，结束时汇总成功与失败。</summary>
    private void ImportGroupFiles(IReadOnlyList<string> paths, int ignoredCount = 0)
    {
        var imported = new List<BackupService.ActionGroupImportResult>();
        var errors = new List<string>();
        bool cancelled = false;

        foreach (string path in paths)
        {
            if (cancelled) break;
            if (!string.Equals(Path.GetExtension(path), BackupService.ActionGroupExtension,
                    StringComparison.OrdinalIgnoreCase))
                continue;

            BackupService.ActionGroupImportPreview preview;
            try
            {
                preview = ActionGroupImportService.Inspect(path);
            }
            catch (Exception ex)
            {
                errors.Add($"{Path.GetFileName(path)}：{ex.Message}");
                continue;
            }

            try
            {
                var dialog = new ActionGroupImportDialog(preview);
                if (WindowDialogs.ShowDialog(dialog, WindowOwner) != true)
                {
                    cancelled = true;
                    continue;
                }
            }
            finally
            {
                BackupService.CleanupActionGroup(preview);
            }

            BackupService.ActionGroupImportResult? result =
                ActionGroupImportService.Import(path, out string? importError);
            if (result == null)
            {
                errors.Add($"{Path.GetFileName(path)}：{importError ?? "导入失败"}");
                continue;
            }
            imported.Add(result);
            _selectedId = result.GroupId;
        }

        if (imported.Count > 0)
        {
            _selectedMemberIds.Clear();
            _memberAnchor = -1;
            if (!string.IsNullOrWhiteSpace(SearchBox.Text))
            {
                _searchDebounce.Cancel();
                SearchBox.Text = "";
            }
            LoadCore(preserveSelection: true);
        }

        string status;
        if (imported.Count == 1 && errors.Count == 0)
            status = ActionGroupText.DescribeImportResult(imported[0]);
        else if (imported.Count > 0 && errors.Count == 0)
            status = $"已导入 {imported.Count} 个动作组";
        else if (imported.Count > 0)
            status = $"已导入 {imported.Count} 个动作组，失败 {errors.Count} 个";
        else if (errors.Count > 0)
            status = $"导入失败：{errors[0]}";
        else
            status = "已取消导入";
        if (ignoredCount > 0) status += $"（已忽略 {ignoredCount} 个非 .ltag 文件）";
        SetStatus(status, ok: imported.Count > 0 || errors.Count == 0);

        if (imported.Count > 0 && errors.Count == 0)
            ToastService.Show(status, ActionGroupText.DialogTitleImport, 3200, ToastKind.success);

        if (errors.Count > 0)
        {
            string message = imported.Count > 0
                ? $"已导入 {imported.Count} 个动作组，失败 {errors.Count} 个：\n" + string.Join("\n", errors)
                : "以下文件未能导入：\n" + string.Join("\n", errors);
            ConfirmDialog.Info(WindowOwner, ActionGroupText.DialogTitleImport, message);
        }
    }

    private void ExportGroup_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedId != null) ExportGroup(_selectedId);
    }

    private void ExportGroup(string id)
    {
        BackupService.ActionGroupExportPlan plan;
        try
        {
            plan = BackupService.InspectActionGroupExport(id);
        }
        catch (Exception ex)
        {
            SetStatus(ex.Message, ok: false);
            ConfirmDialog.Info(WindowOwner, ActionGroupText.DialogTitleExport, ex.Message);
            return;
        }

        string confirmText = ActionGroupText.DescribeExportConfirm(plan);
        if (!ConfirmDialog.Confirm(WindowOwner, ActionGroupText.DialogTitleExport, confirmText, okText: "导出"))
            return;

        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "LTools 动作组 (*.ltag)|*.ltag",
            FileName = SafeExportFileName(plan.GroupName) + BackupService.ActionGroupExtension,
            DefaultExt = BackupService.ActionGroupExtension,
            AddExtension = true,
            Title = ActionGroupText.DialogTitleExport,
        };
        if (dlg.ShowDialog(WindowOwner) != true) return;
        StartExport(id, dlg.FileName);
    }

    private static string SafeExportFileName(string name)
    {
        string cleaned = ActionGroupRules.NormalizeName(name);
        foreach (char c in Path.GetInvalidFileNameChars()) cleaned = cleaned.Replace(c, '_');
        return cleaned.Length == 0 ? "动作组" : cleaned;
    }

    /// <summary>后台写 <c>.part-*</c> 再替换目标；成功 / 失败更新状态行与 Toast。</summary>
    internal void StartExport(string groupId, string destPath)
    {
        SetStatus("正在导出动作组…", ok: true);
        Task.Run(() => BackupService.ExportActionGroup(groupId, destPath)).ContinueWith(t =>
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (t.IsCanceled) return;
                if (t.IsFaulted)
                {
                    string msg = t.Exception?.GetBaseException().Message ?? "未知错误";
                    SetStatus("导出失败：" + msg, ok: false);
                    ToastService.Show($"导出失败：{msg}", ActionGroupText.DialogTitleExport,
                        ToastService.LongMs, ToastKind.error,
                        onClick: () =>
                        {
                            try
                            {
                                System.Diagnostics.Process.Start("explorer.exe", AppPaths.DataRoot);
                            }
                            catch { /* 打开失败只影响提示按钮 */ }
                        },
                        actionText: "打开数据目录");
                    return;
                }

                SetStatus($"已导出动作组：{Path.GetFileName(destPath)}", ok: true);
                ToastService.Show($"已导出到 {destPath}", ActionGroupText.DialogTitleExport, 3500, ToastKind.success);
            }));
        });
    }
}
