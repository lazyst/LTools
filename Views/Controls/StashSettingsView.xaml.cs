using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LTools.Config;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Ai;
using LTools.Core.Link;
using LTools.Features;
using LTools.Features.Panel;

namespace LTools.Views.Controls;

/// <summary>
/// 设置「动作 · 暂存区」页：一行一份草稿，覆盖超级面板暂存区的全部操作。
/// </summary>
/// <remarks>
/// <para>
/// 草稿都在 <c>staging/</c>，写操作、编辑器、试运行与自动化仍归执行器：宿主里（<c>AppRole.IsUiHost</c>）
/// 经 <c>panel.op stash.*</c> 转发，本页只做列表与展示；转发时带上窗口置顶态，执行器开的确认框 / 编辑器
/// 不会被置顶面板或置顶设置窗挡住。
/// </para>
/// <para>
/// 草稿删改后由宿主收到 <c>actions.changed</c> 调 <see cref="Reload"/>；页面可见时另有 1 秒轮询，
/// AI 直接改文件也能看到变化。
/// </para>
/// </remarks>
public partial class StashSettingsView : UserControl
{
    private const int MaxRows = 200;

    private readonly ObservableCollection<StashRow> _rows = new();
    private readonly List<StashRow> _allRows = new();
    private readonly BatchSelection _pick = new();
    private bool _batchMode;
    private readonly SearchDebounce _searchDebounce;
    private readonly DispatcherTimer _timer;
    private string? _signature;
    private bool _loaded;
    private bool _loadingFilter;
    private StashRow? _menuRow;
    private bool _menuOnPage;

    public StashSettingsView()
    {
        InitializeComponent();
        DraftList.ItemsSource = _rows;
        _searchDebounce = new SearchDebounce(150, ApplyFilter);

        _timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(1),
        };
        _timer.Tick += (_, _) => Reload(force: false);

        Loaded += (_, _) =>
        {
            if (IsVisible) DeferredFill.AfterPaint(this, () => Reload(force: false));
        };
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true)
            {
                _timer.Start();
                DeferredFill.AfterPaint(this, () => Reload(force: false));
            }
            else
            {
                _timer.Stop();
            }
        };
        Unloaded += (_, _) => _timer.Stop();
    }

    /// <summary>重新读 <c>staging/</c> 并刷新列表；<paramref name="force"/> 为 false 时签名没变就跳过。</summary>
    public void Reload(bool force = true)
    {
        if (!force && !IsVisible) return;

        IReadOnlyList<DraftMeta> metas;
        try
        {
            metas = DraftStore.List();
        }
        catch (Exception ex)
        {
            AppLog.Warn("Stash", "读暂存目录失败：" + ex.Message);
            metas = Array.Empty<DraftMeta>();
        }

        var invalid = metas.Where(m => !DraftStore.IsValidId(m.Id)).ToList();
        if (invalid.Count > 0)
        {
            AppLog.Warn("Stash", $"跳过 {invalid.Count} 个 id 不合法的暂存目录：{string.Join(", ", invalid.Select(m => m.Id))}");
            metas = metas.Where(m => DraftStore.IsValidId(m.Id)).ToList();
        }

        string signature = string.Join("\n", metas.Select(Signature));
        if (!force && signature == _signature) return;
        _signature = signature;
        _loaded = true;

        string? keep = (DraftList.SelectedItem as StashRow)?.Id;
        _allRows.Clear();
        int shown = 0;
        foreach (DraftMeta meta in metas)
        {
            if (shown >= MaxRows) break;
            ActionProgram? program = null;
            try { program = DraftStore.Read(meta.Id).Program; }
            catch { /* 坏草稿也列出来，至少能删掉 */ }
            _allRows.Add(new StashRow(meta, program));
            shown++;
        }

        _loadingFilter = true;
        try { TypeFilter.SelectedIndex = Math.Clamp(TypeFilter.SelectedIndex, 0, 2); }
        finally { _loadingFilter = false; }

        ApplyFilter();
        if (keep != null)
        {
            StashRow? target = _rows.FirstOrDefault(r => r.Id == keep);
            if (target != null) DraftList.SelectedItem = target;
        }
    }

    /// <summary>切到本页时调用：首次进页把读盘与铺行推迟到下一帧。</summary>
    public void RefreshIfNeeded()
    {
        if (!_loaded) DeferredFill.AfterPaint(this, () => Reload(force: true));
    }

    private static string Signature(DraftMeta meta)
    {
        string programPath = DraftStore.ProgramPath(meta.Id);
        long programTicks = File.Exists(programPath) ? File.GetLastWriteTimeUtc(programPath).Ticks : 0;
        string filesDir = DraftStore.FilesDir(meta.Id);
        long filesTicks = Directory.Exists(filesDir) ? Directory.GetLastWriteTimeUtc(filesDir).Ticks : 0;

        return $"{meta.Id}:{meta.Title}:{meta.UpdatedAt}:{meta.SavedRevision}:{meta.PromotedActionId}:" +
               $"{meta.Kind}:{meta.BaseSubActionId}:{meta.PromotedSubActionId}:" +
               $"{meta.Summary}:{programTicks}:{filesTicks}";
    }

    // ============ 筛选 ============

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => _searchDebounce.Signal();

    private void TypeFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingFilter || !_loaded) return;
        _searchDebounce.Cancel();
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        string normalized = SettingsSearch.Normalize(SearchBox.Text);
        string[] tokens = normalized.Length == 0
            ? Array.Empty<string>()
            : normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string type = (TypeFilter.SelectedItem as ComboBoxItem)?.Tag as string ?? "all";

        var visible = _allRows
            .Where(r => (type == "all" || r.KindKey == type)
                        && (tokens.Length == 0 || tokens.All(t => r.SearchText.Contains(t, StringComparison.Ordinal))))
            .ToList();

        _rows.Clear();
        foreach (StashRow row in visible) _rows.Add(row);

        int total = _allRows.Count;
        CountText.Text = total == 0
            ? ""
            : visible.Count == total
                ? $"共 {total} 份草稿"
                : $"显示 {visible.Count} / {total} 份草稿";

        bool empty = visible.Count == 0;
        DraftList.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        EmptyHint.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        EmptyHint.Text = total == 0
            ? "暂存区是空的。让 AI 助手写一个动作，或在超级面板里「在暂存区编辑」，草稿会出现在这里。"
            : "没有匹配的草稿：换个类型，或把搜索框清空。";
        ClearButton.IsEnabled = total > 0;

        if (_batchMode) _pick.Prune(visible.Select(r => r.Id));
        SyncBatchUi();
    }

    // ============ 列表交互 ============

    private void List_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // DataGrid 第一次点行内按钮会先被单元格吞掉 MouseDown（同动作管理页）。
        var cell = VisualTree.FindAncestor<DataGridCell>(e.OriginalSource as DependencyObject);
        if (cell != null && !cell.IsKeyboardFocusWithin) cell.Focus();
    }

    private void List_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_batchMode) return;   // 批量管理里不弹编辑器
        if (VisualTree.FindAncestor<Button>(e.OriginalSource as DependencyObject) != null) return;
        if ((DraftList.SelectedItem as StashRow) is { } row) OpenDraft(row);
    }

    private static StashRow? RowAt(DependencyObject? source) =>
        VisualTree.FindAncestor<DataGridRow>(source)?.Item as StashRow;

    private void List_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        StashRow? row = RowAt(e.OriginalSource as DependencyObject);
        _menuRow = row;
        _menuOnPage = row == null;
        if (row != null)
        {
            DraftList.SelectedItem = row;
            DraftList.ContextMenu = BuildRowMenu(row);
        }
        else
        {
            DraftList.ContextMenu = BuildPageMenu();
        }
    }

    private void List_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        // 右键菜单必须在按下时 / Opening 时现装（WPF 的菜单服务在 Opening 后才取菜单）。
        // 键盘菜单（Shift+F10）没有 PreviewMouseRightButtonDown：按当前选中行 / 光标处那行兜底。
        StashRow? row = _menuOnPage
            ? null
            : _menuRow ?? RowAt(e.OriginalSource as DependencyObject) ?? (DraftList.SelectedItem as StashRow);
        DraftList.ContextMenu = row != null ? BuildRowMenu(row) : BuildPageMenu();
        _menuRow = null;
        _menuOnPage = false;
    }

    /// <summary>行右侧 5 个常驻图标的分发器（按 DataContext 认行，动作走 CommandParameter）。</summary>
    private void RowAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement el || el.DataContext is not StashRow row) return;
        DraftList.SelectedItem = row;
        switch ((el as Button)?.CommandParameter as string)
        {
            case "run": RunDraft(row); break;
            case "edit": OpenDraft(row); break;
            case "promote": Promote(row, "new"); break;
            case "delete": DeleteDraft(row); break;
            case "more": ShowRowMore(el, row); break;
        }
    }

    private void ShowRowMore(FrameworkElement anchor, StashRow row)
    {
        var menu = new ContextMenu
        {
            PlacementTarget = anchor,
            Placement = PlacementMode.Bottom,
        };
        Add(menu, "复制名称", () => CopyName(row), "copy");
        Add(menu, "复制 Id", () => CopyId(row), "copy");
        menu.Items.Add(new Separator());
        AddAdoptToScene(menu, row);
        if (RowOverwriteHeader(row) is { Length: > 0 } overwriteMenu)
            Add(menu, overwriteMenu, () => Promote(row, "replace"), "refresh", danger: true);
        menu.Items.Add(new Separator());
        Add(menu, "打开草稿目录", () => OpenDraftDirectory(row), "folder");
        menu.Items.Add(new Separator());
        Add(menu, "刷新", () => Reload(force: true), "refresh");
        menu.IsOpen = true;
    }

    // ============ 菜单 ============

    private ContextMenu BuildRowMenu(StashRow row)
    {
        var menu = new ContextMenu();
        if (row.IsSubAction)
        {
            Add(menu, "在编辑器中打开", () => OpenDraft(row), "edit");
            Add(menu, "试运行", () => RunDraft(row), "play");
            Add(menu, "复制名称", () => CopyName(row), "copy");
            Add(menu, "复制 Id", () => CopyId(row), "copy");
            menu.Items.Add(new Separator());

            Add(menu, row.Meta.PromotedSubActionId is { Length: > 0 } ? "另存为新子动作" : "采纳为公共子动作",
                () => Promote(row, "new"), "check");
            if (RowOverwriteHeader(row) is { Length: > 0 } overwriteSub)
                Add(menu, overwriteSub, () => Promote(row, "replace"), "refresh", danger: true);

            menu.Items.Add(new Separator());
            Add(menu, "打开草稿目录", () => OpenDraftDirectory(row), "folder");
            Add(menu, "删除草稿", () => DeleteDraft(row), "delete", danger: true);
            menu.Items.Add(new Separator());
            Add(menu, "刷新", () => Reload(force: true), "refresh");
            return menu;
        }

        Add(menu, "在编辑器中打开", () => OpenDraft(row), "edit");
        Add(menu, "试运行", () => RunDraft(row), "play");
        Add(menu, "复制名称", () => CopyName(row), "copy");
        Add(menu, "复制 Id", () => CopyId(row), "copy");
        menu.Items.Add(new Separator());

        Add(menu, row.Meta.Status == DraftStatus.promoted ? "另存为新动作" : "采纳",
            () => Promote(row, "new"), "check");
        AddAdoptToScene(menu, row);
        if (RowOverwriteHeader(row) is { Length: > 0 } overwriteMenu)
            Add(menu, overwriteMenu, () => Promote(row, "replace"), "refresh", danger: true);

        menu.Items.Add(new Separator());
        Add(menu, "打开草稿目录", () => OpenDraftDirectory(row), "folder");
        Add(menu, "删除草稿", () => DeleteDraft(row), "delete", danger: true);
        menu.Items.Add(new Separator());
        Add(menu, "刷新", () => Reload(force: true), "refresh");
        return menu;
    }

    private ContextMenu BuildPageMenu()
    {
        var menu = new ContextMenu();
        Add(menu, "刷新", () => Reload(force: true), "refresh");
        Add(menu, "打开暂存目录", OpenRootFolder, "folder");
        menu.Items.Add(new Separator());
        Add(menu, "清空暂存区", ClearAll, "delete", danger: true);
        Add(menu, "AI 接入设置", OpenAiSettings, "settings");
        return menu;
    }

    private static string? RowOverwriteHeader(StashRow row)
    {
        DraftMeta meta = row.Meta;
        if (row.IsSubAction)
        {
            if (string.IsNullOrWhiteSpace(meta.BaseSubActionId)) return null;
            string name = SubActionStore.Load(meta.BaseSubActionId)?.Name is { Length: > 0 } n ? n : meta.BaseSubActionId!;
            return $"覆盖「{name}」";
        }
        if (string.IsNullOrWhiteSpace(meta.BaseActionId)) return null;
        string actionName = ActionRegistry.FindById(meta.BaseActionId)?.Name ?? meta.BaseActionId;
        return $"覆盖「{actionName}」";
    }

    private void AddAdoptToScene(ContextMenu menu, StashRow row)
    {
        if (row.IsSubAction) return;
        var scenes = PanelLibrary.Current.Global.Scenes;
        if (scenes.Count == 0) return;

        var root = MenuBuild.Submenu(menu, "采纳到场景", "stash");
        int added = 0;
        foreach (var scene in scenes.Where(s => s.ParentId == null))
            added += AppendSceneGroups(root, scene, scenes, row);

        if (added == 0) menu.Items.Remove(root);
    }

    private int AppendSceneGroups(ItemsControl parent, PanelSceneDto scene,
        IReadOnlyList<PanelSceneDto> all, StashRow row)
    {
        var children = all.Where(s => s.ParentId == scene.Id).ToList();
        if (scene.Groups.Count == 0 && children.Count == 0) return 0;

        var node = MenuBuild.Submenu(parent, scene.Name, "folder");
        int added = 0;
        foreach (var group in scene.Groups)
        {
            string groupId = group.Id;
            var item = MenuBuild.Item(string.IsNullOrWhiteSpace(group.Name) ? "开始" : group.Name,
                () => Dispatcher.InvokeAsync(() => AdoptToScene(row, groupId)),
                icon: "folder", tooltip: $"全局 · {scene.Name}");
            node.Items.Add(item);
            added++;
        }

        foreach (var child in children) added += AppendSceneGroups(node, child, all, row);
        if (added == 0) parent.Items.Remove(node);
        return added;
    }

    private void Add(ContextMenu menu, string header, Action invoke, string? icon = null, bool danger = false)
    {
        var item = MenuBuild.Item(header, () => Dispatcher.InvokeAsync(invoke), icon, danger);
        menu.Items.Add(item);
    }

    // ============ 草稿操作（宿主转发 / 本地 StashOps） ============

    private bool HostForward => AppRole.IsUiHost;

    private bool Topmost => Window.GetWindow(this)?.Topmost == true;

    private void OpenDraft(StashRow row)
    {
        if (HostForward)
        {
            PanelHostBridge.TryActionOp(new ActionOpRequest(PanelOps.StashOpen, Id: row.Id, Topmost: Topmost));
            return;
        }
        StashOps.Open(row.Id, Topmost);
    }

    private void RunDraft(StashRow row)
    {
        if (HostForward)
        {
            PanelHostBridge.TryActionOp(new ActionOpRequest(PanelOps.StashRun, Id: row.Id, Topmost: Topmost));
            return;
        }
        StashOps.Run(row.Id, Topmost);
    }

    private void Promote(StashRow row, string mode)
    {
        if (HostForward)
        {
            PanelHostBridge.TryActionOp(new ActionOpRequest(PanelOps.StashPromote, Id: row.Id, Kind: mode,
                Topmost: Topmost));
            return;
        }
        StashOps.Promote(row.Id, mode, topmost: Topmost);
        Reload(force: true);
    }

    private void AdoptToScene(StashRow row, string groupId)
    {
        if (HostForward)
        {
            PanelHostBridge.TryActionOp(new ActionOpRequest(PanelOps.StashPromote, Id: row.Id, Kind: "new",
                GroupId: groupId, Topmost: Topmost));
            return;
        }
        StashOps.Promote(row.Id, "new", groupId, Topmost);
        Reload(force: true);
    }

    private void DeleteDraft(StashRow row)
    {
        if (!ConfirmDialog.Confirm(Window.GetWindow(this), "删除草稿", StashOps.DeleteConfirmMessage(row.Meta),
                danger: true, okText: "删除"))
            return;

        if (HostForward)
        {
            PanelHostBridge.TryActionOp(new ActionOpRequest(PanelOps.StashDelete, Id: row.Id, Topmost: Topmost));
            return;
        }
        StashOps.Delete(row.Id, Topmost);
        Reload(force: true);
    }

    // ============ 批量管理 ============

    private void BatchToggle_Click(object sender, RoutedEventArgs e)
    {
        _batchMode = !_batchMode;
        _pick.Clear();
        if (_batchMode) DraftList.SelectedItem = null;
        SyncBatchUi();
    }

    private void BatchAll_Click(object sender, RoutedEventArgs e)
    {
        if (!_batchMode) return;
        _pick.ToggleAll(_rows.Select(r => r.Id).ToList());
        SyncBatchUi();
    }

    private void StashPick_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { DataContext: StashRow row } box || !_batchMode) return;
        _pick.Set(row.Id, box.IsChecked == true);
        SyncBatchUi();
    }

    private void BatchDelete_Click(object sender, RoutedEventArgs e) => DeleteSelectedDrafts();

    private void View_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete || !_batchMode) return;
        if (Keyboard.FocusedElement is TextBoxBase) return;
        if (DeleteSelectedDrafts()) e.Handled = true;
    }

    /// <summary>批量删除草稿：确认一次；宿主转发时按 <see cref="DraftStore.PlanDelete"/> 排好顺序逐条发单条操作。</summary>
    private bool DeleteSelectedDrafts()
    {
        if (!_batchMode) return false;
        var rows = _rows.Where(r => _pick.Contains(r.Id)).ToList();
        if (rows.Count == 0) return false;

        var metas = rows.Select(r => r.Meta).ToList();
        if (!ConfirmDialog.Confirm(Window.GetWindow(this), "批量删除草稿",
                StashOps.BatchDeleteConfirmMessage(metas), danger: true, okText: "删除"))
            return false;

        BatchDeleteOutcome outcome;
        if (HostForward)
        {
            outcome = DeleteForwarded(rows);
        }
        else
        {
            outcome = StashOps.DeleteMany(rows.Select(r => r.Id).ToList());
            Reload(force: true);
        }

        _pick.Clear();
        _batchMode = false;
        SyncBatchUi();
        BatchDeleteFeedback.Show(outcome, "份草稿");
        return true;
    }

    /// <summary>宿主里：先只读预演（排好调用方 → 被调子动作的顺序），再把可删的逐条转发给执行器。</summary>
    private BatchDeleteOutcome DeleteForwarded(IReadOnlyList<StashRow> rows)
    {
        var outcome = new BatchDeleteOutcome();
        var names = rows.ToDictionary(r => r.Id, r => r.Name, StringComparer.Ordinal);
        BatchDeletePlan plan = DraftStore.PlanDelete(rows.Select(r => r.Id));

        if (plan.Ordered.Count > 0)
        {
            var ops = plan.Ordered
                .Select(id => new ActionOpRequest(PanelOps.StashDelete, Id: id, Topmost: Topmost))
                .ToList();
            IReadOnlyList<string?> errors = PanelHostBridge.SendActionOps(ops);
            for (int i = 0; i < plan.Ordered.Count; i++)
            {
                string id = plan.Ordered[i];
                string name = names.TryGetValue(id, out string? n) ? n : id;
                string? error = i < errors.Count ? errors[i] : "发送失败";
                if (error == null) outcome.RecordSuccess();
                else outcome.RecordFailure(name, error);
            }
        }

        foreach ((string id, string reason) in plan.Blocked)
            outcome.RecordFailure(names.TryGetValue(id, out string? n) ? n : id, reason);

        return outcome;
    }

    private void SyncBatchUi()
    {
        if (BatchBar == null) return;

        StashPickColumn.Visibility = _batchMode ? Visibility.Visible : Visibility.Collapsed;
        BatchBar.Visibility = _batchMode ? Visibility.Visible : Visibility.Collapsed;
        BatchToggleButton.Content = _batchMode ? "完成" : "批量管理";
        BatchToggleButton.ToolTip = _batchMode
            ? "退出批量管理并清空选择"
            : "进入批量管理：勾选多条后一起删除";

        var visibleIds = _rows.Select(r => r.Id).ToList();
        int picked = visibleIds.Count(_pick.Contains);
        BatchCountText.Text = $"已选 {picked} 项";
        BatchAllButton.Content = _pick.AllSelected(visibleIds) ? "取消全选" : "全选当前列表";
        BatchAllButton.IsEnabled = visibleIds.Count > 0;
        BatchDeleteButton.IsEnabled = picked > 0;

        foreach (StashRow row in _allRows)
            row.Selected = _batchMode && _pick.Contains(row.Id);
    }

    private void ClearAll()
    {
        if (HostForward)
        {
            PanelHostBridge.TryActionOp(new ActionOpRequest(PanelOps.StashClear, Topmost: Topmost));
            return;
        }
        StashOps.ClearAll(Topmost);
        Reload(force: true);
    }

    private void CopyName(StashRow row) => ClipboardCopy.Text(row.Name, "StashSettingsView.CopyName");

    private void CopyId(StashRow row) => ClipboardCopy.Text(row.Id, "StashSettingsView.CopyId");

    private void OpenDraftDirectory(StashRow row)
    {
        string path = DraftStore.DirectoryOf(row.Id);
        try
        {
            if (!Directory.Exists(path)) Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ToastService.Show("打开失败：" + ex.Message, "暂存区", 3000, ToastKind.error);
        }
    }

    private void OpenRootFolder()
    {
        string path = DraftStore.Root;
        try
        {
            DraftStore.EnsureRoot();
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ToastService.Show("打开失败：" + ex.Message, "暂存区", 3000, ToastKind.error);
        }
    }

    private void OpenAiSettings() => ConfigHelper.OpenAi();

    private void Refresh_Click(object sender, RoutedEventArgs e) => Reload(force: true);

    private void OpenFolder_Click(object sender, RoutedEventArgs e) => OpenRootFolder();

    private void OpenAiSettings_Click(object sender, RoutedEventArgs e) => OpenAiSettings();

    private void Clear_Click(object sender, RoutedEventArgs e) => ClearAll();

    // ============ 行模型 ============

    private sealed class StashRow : INotifyPropertyChanged
    {
        private bool _selected;

        public StashRow(DraftMeta meta, ActionProgram? program)
        {
            Meta = meta;
            Program = program;
            Id = meta.Id;
            Name = StashOps.DisplayName(meta, program);
            IconRef = ActionIconRef.ForProgram(program);
            Summary = meta.Summary ?? program?.Description ?? "";
            IsSubAction = meta.Kind == DraftKind.subaction;
            KindKey = IsSubAction ? "subaction" : "action";
            TypeLabel = IsSubAction ? "子动作" : "动作";
            TypeTip = IsSubAction ? "公共子动作草稿" : "动作草稿";

            int steps = program?.Steps.Count ?? 0;
            StatusKey = meta.Status switch
            {
                DraftStatus.promoted => "promoted",
                DraftStatus.saved => "saved",
                _ => "draft",
            };
            string status = meta.Status switch
            {
                DraftStatus.promoted => "已采纳",
                DraftStatus.saved => "已保存",
                _ => "草稿",
            };
            StatusText = steps > 0 ? $"{status} · {steps} 步" : status;
            StatusTip = BuildStatusTip(meta, program, steps);
            PromoteTip = IsSubAction
                ? (meta.PromotedSubActionId is { Length: > 0 } ? "另存为新子动作" : "采纳为公共子动作")
                : (meta.Status == DraftStatus.promoted ? "另存为新动作" : "采纳");

            OriginLabel = meta.Origin == "user" ? "手动创建" : "AI 编写";
            OriginTip = BuildOriginTip(meta);
            UpdatedText = FormatShortTime(meta.UpdatedAt);
            UpdatedTip = string.IsNullOrWhiteSpace(meta.UpdatedAt) ? "" : meta.UpdatedAt;
            RowTip = BuildRowTip(meta, program, steps);

            SearchText = SettingsSearch.Normalize(
                $"{Name} {Id} {Summary} {TypeLabel} {StatusText} {OriginLabel} {OriginTip}");
        }

        public DraftMeta Meta { get; }
        public ActionProgram? Program { get; }
        public string Id { get; }
        public string Name { get; }
        public ActionIconRef IconRef { get; }
        public string Summary { get; }
        public bool IsSubAction { get; }
        public string KindKey { get; }
        public string TypeLabel { get; }
        public string TypeTip { get; }
        public string StatusKey { get; }
        public string StatusText { get; }
        public string StatusTip { get; }
        public string PromoteTip { get; }
        public string OriginLabel { get; }
        public string OriginTip { get; }
        public string UpdatedText { get; }
        public string UpdatedTip { get; }
        public string RowTip { get; }
        public string SearchText { get; }

        /// <summary>批量管理里这一行是否被勾选（DataGrid 复选框绑定）。</summary>
        public bool Selected
        {
            get => _selected;
            set
            {
                if (_selected == value) return;
                _selected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private static string BuildStatusTip(DraftMeta meta, ActionProgram? program, int steps)
        {
            var parts = new List<string>();
            string status = meta.Status switch
            {
                DraftStatus.promoted => "已采纳",
                DraftStatus.saved => "已保存",
                _ => "草稿",
            };
            parts.Add(status);
            if (meta.Kind == DraftKind.subaction)
            {
                int inputs = program?.Variables.Count(v => v.Direction == VariableDirection.input) ?? 0;
                int outputs = program?.Variables.Count(v => v.Direction == VariableDirection.output) ?? 0;
                parts.Add($"公共子动作 · 输入 {inputs} / 输出 {outputs}");
            }
            if (steps > 0) parts.Add($"{steps} 步");
            if (meta.Status == DraftStatus.promoted && !string.IsNullOrWhiteSpace(meta.PromotedActionId))
                parts.Add("已采纳 → " + (ActionRegistry.FindById(meta.PromotedActionId)?.Name ?? meta.PromotedActionId));
            if (meta.Status == DraftStatus.promoted && !string.IsNullOrWhiteSpace(meta.PromotedSubActionId))
                parts.Add("已采纳 → " + (SubActionStore.Load(meta.PromotedSubActionId!)?.Name ?? meta.PromotedSubActionId));
            return string.Join(" · ", parts);
        }

        private static string BuildOriginTip(DraftMeta meta)
        {
            if (!string.IsNullOrWhiteSpace(meta.BaseActionId))
                return $"来源动作 {ActionRegistry.FindById(meta.BaseActionId)?.Name ?? meta.BaseActionId}";
            if (!string.IsNullOrWhiteSpace(meta.BaseSubActionId))
                return $"来源子动作 {SubActionStore.Load(meta.BaseSubActionId!)?.Name ?? meta.BaseSubActionId}";
            return meta.Origin == "user" ? "手动创建" : "AI 编写";
        }

        private static string BuildRowTip(DraftMeta meta, ActionProgram? program, int steps)
        {
            var lines = new List<string> { StashOps.DisplayName(meta, program) };
            var parts = new List<string> { meta.Origin == "user" ? "手动创建" : "AI 编写" };
            if (meta.Kind == DraftKind.subaction)
            {
                int inputs = program?.Variables.Count(v => v.Direction == VariableDirection.input) ?? 0;
                int outputs = program?.Variables.Count(v => v.Direction == VariableDirection.output) ?? 0;
                parts.Add($"公共子动作 · 输入 {inputs} / 输出 {outputs}");
            }
            if (steps > 0) parts.Add($"{steps} 步");
            if (!string.IsNullOrWhiteSpace(meta.BaseActionId)) parts.Add($"来源动作 {meta.BaseActionId}");
            if (!string.IsNullOrWhiteSpace(meta.BaseSubActionId))
                parts.Add($"来源子动作 {SubActionStore.Load(meta.BaseSubActionId!)?.Name ?? meta.BaseSubActionId}");
            parts.Add("更新 " + (string.IsNullOrWhiteSpace(meta.UpdatedAt) ? "—" : meta.UpdatedAt));
            lines.Add(string.Join(" · ", parts));

            if (meta.Status == DraftStatus.promoted && !string.IsNullOrWhiteSpace(meta.PromotedActionId))
                lines.Add($"已采纳 → {ActionRegistry.FindById(meta.PromotedActionId)?.Name ?? meta.PromotedActionId}");
            if (meta.Status == DraftStatus.promoted && !string.IsNullOrWhiteSpace(meta.PromotedSubActionId))
                lines.Add($"已采纳 → {SubActionStore.Load(meta.PromotedSubActionId!)?.Name ?? meta.PromotedSubActionId}");

            string summary = meta.Summary ?? program?.Description ?? "";
            if (!string.IsNullOrWhiteSpace(summary)) lines.Add(summary);
            lines.Add("双击编辑 · 右键更多");
            return string.Join("\n", lines);
        }

        private static string FormatShortTime(string value)
        {
            if (DateTime.TryParse(value, out DateTime time))
                return time.Date == DateTime.Today ? time.ToString("HH:mm") : time.ToString("MM-dd HH:mm");
            return value;
        }
    }
}
