using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Features.Panel;

namespace LTools.Views.Controls;

/// <summary>
/// 设置「子动作库」：全局子动作（<see cref="SubActionStore"/>，数据根 <c>subactions/</c>）的列表与增删改。
/// </summary>
/// <remarks>
/// 编辑复用 <see cref="ActionEditorWindow.ForSubAction"/>——子动作与动作同构，
/// 只多一列「方向」（输入 / 本地 / 输出），所以没必要再写一个编辑器。
/// 试运行走 <see cref="SubActionRunner"/>，输入值由 <see cref="ParamInputDialog"/> 收集。
/// </remarks>
public partial class SubActionLibraryView : UserControl
{
    private IReadOnlyList<SubActionRow> _rows = Array.Empty<SubActionRow>();
    private readonly BatchSelection _pick = new();
    private bool _batchMode;

    private bool _loaded;

    public SubActionLibraryView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            // 行在下一帧补上（设置页先出来）：公共子动作库要读盘 + 反查引用。
            if (!_loaded) DeferredFill.AfterPaint(this, Reload);
        };
    }

    /// <summary>重新读取 <c>subactions/</c> 并刷新列表。</summary>
    public void Reload()
    {
        _loaded = true;
        string? keep = SelectedRow()?.Id;

        // 设置页是「刷新」入口：用户在资源管理器里改过文件也能看到。
        SubActionStore.Invalidate();

        var references = SubActionStore.ReferenceIndex();
        _rows = SubActionStore.LoadAll()
            .Select(d => new SubActionRow(d,
                references.TryGetValue(d.Id, out var list) ? list : Array.Empty<SubActionReference>()))
            .ToList();

        ApplyFilter(keep);
        ShowBrokenFiles();
    }

    /// <summary>
    /// 切到本页时调用：已建页且数据没变就不重建（首次建页时 Loaded 与 ApplyNavPage 只让
    /// 第一次真正 Reload）；数据真变时（导入 / 编辑 / 删除）调用方仍直接调 <see cref="Reload"/>。
    /// </summary>
    public void RefreshIfNeeded()
    {
        if (!_loaded) Reload();
    }

    private SubActionRow? SelectedRow() => List.SelectedItem as SubActionRow;

    // ============ 筛选 ============

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) =>
        ApplyFilter(SelectedRow()?.Id);

    private void ApplyFilter(string? keep)
    {
        string filter = (SearchBox.Text ?? "").Trim();

        var visible = filter.Length == 0
            ? _rows.ToList()
            : _rows.Where(r => r.Matches(filter)).ToList();

        List.ItemsSource = visible;

        EmptyHint.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        NoMatchHint.Visibility = _rows.Count > 0 && visible.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (keep == null)
        {
            if (_batchMode) _pick.Prune(visible.Select(r => r.Id));
            SyncBatchUi();
            return;
        }
        var target = visible.FirstOrDefault(r =>
            string.Equals(r.Id, keep, StringComparison.OrdinalIgnoreCase));
        if (target != null) List.SelectedItem = target;

        if (_batchMode) _pick.Prune(visible.Select(r => r.Id));
        SyncBatchUi();
    }

    private void ShowBrokenFiles()
    {
        var broken = SubActionStore.BrokenFiles();
        if (broken.Count == 0)
        {
            BrokenHint.Visibility = Visibility.Collapsed;
            return;
        }

        BrokenHint.Visibility = Visibility.Visible;
        BrokenHint.Text = $"有 {broken.Count} 个子动作文件读不出来（已改名成 .bad-* 留在 subactions/ 里，最多保留 3 份）："
                          + string.Join("、", broken.Take(3).Select(Path.GetFileName))
                          + "。修好内容后把文件名改回 <id>.json 即可。";
    }

    // ============ 增删改 ============

    private void New_Click(object sender, RoutedEventArgs e) =>
        Edit(null);

    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedRow() is not { } row)
        {
            ConfirmDialog.Info(Window.GetWindow(this), "子动作库", "先选一个子动作。");
            return;
        }
        Edit(row.Def);
    }

    private void Duplicate_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedRow() is not { } row) return;

        var copy = row.Def.Clone();
        copy.Id = "";
        copy.Name = row.Def.Name + " 副本";
        Edit(copy, row.Def.Id);
    }

    /// <summary>子动作 → 新动作（转过去后变量一律是「本地」，由用户在动作编辑器里再调）。</summary>
    private void ToAction_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedRow() is not { } row) return;
        PanelActionOps.ToAction(Window.GetWindow(this), row.Def);
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedRow() is not { } row) return;

        // 引用清单：删除前让用户看到「哪些动作的哪一步会坏」，而不是一句通用警告。
        var refs = SubActionStore.FindReferences(row.Id);
        string detail = refs.Count == 0
            ? $"「{row.Name}」会被删除。目前没有动作或子动作在调用它。"
            : $"「{row.Name}」会被删除，下面 {refs.Count} 处调用之后会报「找不到子动作」：\n\n"
              + string.Join("\n", refs.Take(8).Select(DescribeReference))
              + (refs.Count > 8 ? $"\n…还有 {refs.Count - 8} 处" : "");

        if (!ConfirmDialog.Confirm(Window.GetWindow(this), "删除子动作", detail,
                danger: true, okText: "删除"))
            return;

        SubActionStore.Delete(row.Id);
        Reload();
    }

    private void Row_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not SubActionRow row) return;
        if (_batchMode)
        {
            _pick.Toggle(row.Id);
            SyncBatchUi();
            return;
        }
        List.SelectedItem = row;
    }

    // ============ 批量管理 ============

    private void BatchToggle_Click(object sender, RoutedEventArgs e)
    {
        _batchMode = !_batchMode;
        _pick.Clear();
        if (_batchMode) List.SelectedItem = null;
        SyncBatchUi();
    }

    private void BatchAll_Click(object sender, RoutedEventArgs e)
    {
        if (!_batchMode) return;
        _pick.ToggleAll(VisibleRows().Select(r => r.Id).ToList());
        SyncBatchUi();
    }

    private void BatchDelete_Click(object sender, RoutedEventArgs e) => DeleteSelectedSubActions();

    private void View_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete || !_batchMode) return;
        if (Keyboard.FocusedElement is TextBoxBase) return;
        if (DeleteSelectedSubActions()) e.Handled = true;
    }

    /// <summary>批量删除子动作：确认一次（列出会坏的调用处），再逐条走 <see cref="SubActionStore.Delete"/>。</summary>
    private bool DeleteSelectedSubActions()
    {
        if (!_batchMode) return false;
        List<SubActionRow> rows = VisibleRows().Where(r => _pick.Contains(r.Id)).ToList();
        if (rows.Count == 0) return false;

        if (!ConfirmDialog.Confirm(Window.GetWindow(this), "批量删除子动作", BatchDeleteMessage(rows),
                danger: true, okText: "删除"))
            return false;

        var outcome = new BatchDeleteOutcome();
        foreach (SubActionRow row in rows)
        {
            try
            {
                SubActionStore.Delete(row.Id);
                outcome.RecordSuccess();
            }
            catch (Exception ex)
            {
                outcome.RecordFailure(row.Name, ex.Message);
            }
        }

        _pick.Clear();
        _batchMode = false;
        Reload();
        BatchDeleteFeedback.Show(outcome, "个子动作");
        return true;
    }

    private static string BatchDeleteMessage(IReadOnlyList<SubActionRow> rows)
    {
        var lines = new List<string>
        {
            $"将删除选中的 {rows.Count} 个子动作：",
            "",
        };
        foreach (SubActionRow row in rows.Take(8)) lines.Add($"· {row.Name}");
        if (rows.Count > 8) lines.Add($"…还有 {rows.Count - 8} 个");
        lines.Add("");

        var referenceLines = new List<string>();
        foreach (SubActionRow row in rows)
        {
            foreach (SubActionReference reference in SubActionStore.FindReferences(row.Id))
                referenceLines.Add($"· {row.Name}：{DescribeReference(reference)}");
        }

        if (referenceLines.Count == 0)
        {
            lines.Add("目前没有动作或子动作在调用它们。");
        }
        else
        {
            lines.Add($"下面 {referenceLines.Count} 处调用之后会报「找不到子动作」：");
            lines.Add("");
            foreach (string line in referenceLines.Take(8)) lines.Add(line);
            if (referenceLines.Count > 8) lines.Add($"…还有 {referenceLines.Count - 8} 处");
        }

        lines.Add("");
        lines.Add("子动作定义与素材目录会一起删除，不可恢复。");
        return string.Join("\n", lines);
    }

    private List<SubActionRow> VisibleRows() =>
        List.Items.Cast<SubActionRow>().ToList();

    private void SyncBatchUi()
    {
        if (BatchBar == null) return;

        BatchBar.Visibility = _batchMode ? Visibility.Visible : Visibility.Collapsed;
        BatchToggleButton.Content = _batchMode ? "完成" : "批量管理";
        BatchToggleButton.ToolTip = _batchMode
            ? "退出批量管理并清空选择"
            : "进入批量管理：勾选多条后一起删除";

        List<SubActionRow> visible = VisibleRows();
        var visibleIds = visible.Select(r => r.Id).ToList();
        int picked = visibleIds.Count(_pick.Contains);
        BatchCountText.Text = $"已选 {picked} 项";
        BatchAllButton.Content = _pick.AllSelected(visibleIds) ? "取消全选" : "全选当前列表";
        BatchAllButton.IsEnabled = visibleIds.Count > 0;
        BatchDeleteButton.IsEnabled = picked > 0;

        foreach (SubActionRow row in _rows)
        {
            row.PickVisibility = _batchMode ? Visibility.Visible : Visibility.Collapsed;
            row.Selected = _batchMode && _pick.Contains(row.Id);
        }
    }

    /// <summary>
    /// 双击是否落在行右侧的小图标上。整行卡片本身也是一个 Button（<c>SubActionRowBtn</c>），
    /// 但它的 <c>CommandParameter</c> 是 null；行内图标（run / edit / copy / delete / more）都带
    /// 非 null 的 CommandParameter。只按「有没有 Button 祖先」判断会连整行卡片一起挡掉——
    /// 于是双击整行永远没反应（旧的坏实现）。
    /// </summary>
    internal static bool IsRowIconDoubleClick(Button? ancestor) => ancestor is { CommandParameter: not null };

    private void List_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_batchMode) return;
        // 双击整行 / 文字 = 编辑；只有点行内图标才不弹编辑器（那些图标自己有单击语义）。
        if (IsRowIconDoubleClick(VisualTree.FindAncestor<Button>(e.OriginalSource as DependencyObject))) return;
        if (SelectedRow() is { } row) Edit(row.Def);
    }

    /// <summary>
    /// 行右侧 5 个图标的分发器：按 <c>DataContext</c> 认行（点按钮不会自动选中这一行），
    /// 设为选中项后复用既有的试运行 / 编辑 / 复制 / 删除；第 5 个 ⋯ 弹低频 3 项。
    /// </summary>
    private void SubActionRowAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement el || el.DataContext is not SubActionRow row) return;
        // 行内图标也是整行卡片按钮的后代：不标 Handled 会继续冒泡触发 Row_Click，
        // 批量管理下点一下图标就顺手切换了勾选。
        e.Handled = true;
        if (!_batchMode) List.SelectedItem = row;
        switch ((el as Button)?.CommandParameter as string)
        {
            case "run": Run_Click(sender, e); break;
            case "edit": Edit_Click(sender, e); break;
            case "copy": Duplicate_Click(sender, e); break;
            case "delete": Delete_Click(sender, e); break;
            case "more": ShowRowMore(el, row); break;
        }
    }

    /// <summary>每行 ⋯ 的低频菜单：另存为动作 / 复制 id / 在文件夹中显示。</summary>
    private void ShowRowMore(FrameworkElement anchor, SubActionRow row)
    {
        var menu = new ContextMenu
        {
            PlacementTarget = anchor,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
        };
        AddRowMenuItem(menu, "另存为动作…", row, ToAction_Click, "export");
        AddRowMenuItem(menu, "打开素材目录", row, Files_Click, "folder");
        AddRowMenuItem(menu, "复制 id", row, CopyId_Click, "copy");
        AddRowMenuItem(menu, "在文件夹中显示", row, Reveal_Click, "folder");
        menu.IsOpen = true;
    }

    private void AddRowMenuItem(ContextMenu menu, string header, SubActionRow row,
        RoutedEventHandler handler, string? icon = null)
    {
        var item = MenuBuild.Item(header, () =>
        {
            List.SelectedItem = row;
            handler(this, new RoutedEventArgs());
        }, icon);
        menu.Items.Add(item);
    }

    private void Edit(SubActionDef? def, string? copyFilesFrom = null)
    {
        string title = def == null || string.IsNullOrWhiteSpace(def.Id) ? "新建子动作" : "编辑子动作";
        string? resourceRoot = string.IsNullOrWhiteSpace(copyFilesFrom)
            ? null
            : SubActionStore.ResourceRootFor(copyFilesFrom);

        // 非模态：子动作库页照样能操作；保存后（回调里）再落盘 + 刷新。
        bool created = false;
        string? Persist(SubActionDef result)
        {
            try
            {
                SubActionStore.Save(result,
                    createNew: !created && (def == null || string.IsNullOrWhiteSpace(def.Id)),
                    sourceFilesDir: resourceRoot);
                created = true;
            }
            catch (ActionException ex)
            {
                return ex.Message;
            }

            Reload();

            var saved = _rows.FirstOrDefault(r => r.Id == result.Id);
            if (saved != null) List.SelectedItem = saved;
            return null;
        }

        ActionEditor.OpenSubAction(Window.GetWindow(this), title, def, result =>
        {
            if (Persist(result) is string error)
                ConfirmDialog.Info(Window.GetWindow(this), "子动作库", error);
        }, resourceRoot, autoSave: Persist);
    }

    // ============ 右键菜单 ============

    private void Run_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedRow() is not { } row) return;

        var inputs = ParamInputDialog.Ask(Window.GetWindow(this), row.Name + " · 输入", row.Def.Variables);
        if (inputs == null) return;

        if (!SubActionRunner.TryRun(row.Def, inputs, result => OnRunCompleted(row, result), out string? error))
        {
            ConfirmDialog.Info(Window.GetWindow(this), "试运行",
                string.IsNullOrEmpty(error) ? "没跑起来，先等当前动作结束或按停止。" : error);
        }
    }

    /// <summary>试运行结束（后台线程）：回到 UI 线程把输出变量的值列出来。</summary>
    private void OnRunCompleted(SubActionRow row, ActionRunResult result)
    {
        if (Dispatcher.HasShutdownStarted) return;

        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!IsLoaded) return;
            ConfirmDialog.Info(Window.GetWindow(this), "试运行结果", DescribeResult(row, result));
        }));
    }

    private static string DescribeResult(SubActionRow row, ActionRunResult result)
    {
        if (result.Stopped) return $"已停止 · 执行 {result.Steps} 步（含循环）";

        if (!result.Completed)
        {
            string where = string.IsNullOrEmpty(result.FailedStepLabel)
                ? ""
                : StepLabel.Prose(result.FailedStepLabel) + "\n";
            return where + (result.Error ?? "执行失败");
        }

        var lines = new List<string>
        {
            $"完成 · 执行 {result.Steps} 步（含循环）· {result.Elapsed.TotalMilliseconds:0} ms",
        };
        var outputs = row.Def.Variables.Where(v => v.Direction == VariableDirection.output).ToList();

        if (outputs.Count == 0)
        {
            lines.Add("");
            lines.Add("（这个子动作没有输出变量）");
            return string.Join("\n", lines);
        }

        lines.Add("");
        foreach (var variable in outputs)
        {
            string key = (variable.Key ?? "").Trim();
            string text = result.Variables.TryGetValue(key, out var value) ? SafeText(value) : "（未赋值）";
            lines.Add($"{key} = {text}");
        }
        return string.Join("\n", lines);
    }

    private static string SafeText(Value value)
    {
        try
        {
            string text = value.AsText();
            return text.Length > 300 ? text[..300] + "…" : text;
        }
        catch
        {
            return "(无法显示)";
        }
    }

    private void CopyId_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedRow() is not { } row) return;
        try { Clipboard.SetText(row.Id); }
        catch (Exception ex) { CrashLog.Write("SubActionLibrary.CopyId", ex); }
    }

    private void Files_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedRow() is not { } row) return;

        string dir = SubActionStore.FilesDir(row.Id);
        try
        {
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            CrashLog.Write("SubActionLibrary.Files", ex);
        }
    }

    private void Reveal_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedRow() is not { } row) return;

        string file = Path.Combine(SubActionStore.DirectoryPath, row.Id + ".json");
        try
        {
            if (File.Exists(file))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{file}\"") { UseShellExecute = true });
            else
                OpenFolder();
        }
        catch (Exception ex)
        {
            CrashLog.Write("SubActionLibrary.Reveal", ex);
        }
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e) => OpenFolder();

    private void OpenFolder()
    {
        Directory.CreateDirectory(SubActionStore.DirectoryPath);
        Process.Start(new ProcessStartInfo("explorer.exe", SubActionStore.DirectoryPath)
        {
            UseShellExecute = true,
        });
    }

    private static string DescribeReference(SubActionReference reference) =>
        $"· {(reference.Kind == SubActionOwnerKind.subaction ? "子动作" : "动作")}「{reference.OwnerName}」 · {reference.Where}";

    /// <summary>列表行；<see cref="Def"/> 保留完整定义供编辑 / 复制 / 试运行。</summary>
    public sealed class SubActionRow : INotifyPropertyChanged
    {
        private readonly string _search;
        private bool _selected;
        private Visibility _pickVisibility = Visibility.Collapsed;

        public SubActionRow(SubActionDef def, IReadOnlyList<SubActionReference> references)
        {
            Def = def;
            Id = def.Id;
            Name = string.IsNullOrWhiteSpace(def.Name) ? def.Id : def.Name;
            string icon = def.Icon ?? "";
            IconRef = ActionIconRef.FromKey(string.IsNullOrWhiteSpace(icon) ? IconCatalog.Default : icon);
            Summary = Summarize(def);

            RefText = references.Count == 0 ? "" : $"被 {references.Count} 处引用";
            RefTip = references.Count == 0
                ? "还没有动作或子动作调用它"
                : string.Join("\n", references.Select(DescribeReference));

            _search = (Id + " " + Name + " " + string.Join(" ", def.Variables.Select(v => v.Key)))
                .ToLowerInvariant();
        }

        public SubActionDef Def { get; }
        public string Id { get; }
        public string Name { get; }
        public ActionIconRef IconRef { get; }
        public string Summary { get; }
        public string RefText { get; }
        public string RefTip { get; }

        /// <summary>批量管理里这一行是否被勾选（整行卡片高亮 + 勾选框）。</summary>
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

        public Visibility PickVisibility
        {
            get => _pickVisibility;
            set
            {
                if (_pickVisibility == value) return;
                _pickVisibility = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PickVisibility)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        /// <summary>名称 / id / 输入变量名，任一处包含筛选词就算命中（大小写不敏感）。</summary>
        public bool Matches(string filter) =>
            _search.Contains(filter.ToLowerInvariant(), StringComparison.Ordinal);

        private static string Summarize(SubActionDef def)
        {
            var inputs = def.Variables
                .Where(v => v.Direction == VariableDirection.input)
                .Select(v => v.Key).ToList();
            var outputs = def.Variables
                .Where(v => v.Direction == VariableDirection.output)
                .Select(v => v.Key).ToList();
            int steps = def.Steps.Sum(s => s.SelfAndDescendants().Count());

            var parts = new List<string>
            {
                inputs.Count == 0 ? "无输入" : "输入 " + string.Join("、", inputs),
                steps == 0 ? "空子动作" : $"{steps} 步",
            };
            if (outputs.Count > 0) parts.Add("输出 " + string.Join("、", outputs));

            return string.Join(" · ", parts);
        }
    }
}
