using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using LTools.Core;
using LTools.Features;
using LTools.Native;

namespace LTools.Views;

/// <summary>速记 GUI（双列：左列表 + 右编辑区）。数据层见 <see cref="NoteRepository"/>。
/// 保留手动 Ctrl+S 保存；切换笔记 / 关闭窗口时若有未保存改动则提示。</summary>
public partial class QuickNoteWindow : Window
{
    private readonly NoteRepository _repo;
    private NoteEntry? _current;
    private bool _loading;
    private bool _dirty;
    private string _filter = "";

    /// <summary>右键落在哪一行（右键菜单按它决定动一条还是动整组）；菜单打开一次就清空。</summary>
    private NoteRow? _menuRow;

    /// <summary>这一次右键点在空白处：不弹一个只能作用于旧选择的菜单。</summary>
    private bool _contextOnBlank;

    /// <summary>
    /// 编辑器里攒着未保存改动、磁盘上这篇又被外部写过：保存前要确认一次（见 <see cref="SaveCurrent"/>）。
    /// 值是那篇速记的路径；载入 / 新建 / 保存成功后清空。
    /// </summary>
    private string? _externalPath;

    /// <summary>打开窗口时仍有几条旧 <c>.txt</c> 没能改名成 <c>.md</c>（被占用），状态栏提示一次。</summary>
    private readonly int _pendingMigration;

    // 搜索防抖：按键间隙不重扫目录，停顿 300ms 后统一刷新一次
    private readonly DispatcherTimer _searchDebounce;

    // 列表行（供绑定；NoteEntry 的 Mtime 是 DateTime 不便直接显示）
    private record NoteRow(string Title, string Snippet, string MtimeText, string Path, string Category, DateTime Mtime,
        string Body, Visibility CategoryTagVis, Visibility SnippetVis);

    internal QuickNoteWindow(NoteRepository repo)
    {
        InitializeComponent();
        WindowChromeHelper.FixMaximize(this);
        _repo = repo;
        _pendingMigration = repo.MigrateTxtToMd();
        ApplyEditorTheme();
        BuildMarkdownToolbar();
        _searchDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _searchDebounce.Tick += (_, _) => { _searchDebounce.Stop(); ReloadList(); };
        Loaded += OnLoaded;
        // 系统给窗口画的那圈阴影在小窗上显得重：关掉 DWM 的非客户区渲染（圆角仍在，见 Win32 里的说明）
        Loaded += (_, _) => Win32.TryDisableWindowShadow(new WindowInteropHelper(this).Handle);
        PopulateCategoryBox(NoteRepository.AllCategories);   // 第一次进来先看全部
        ReloadList();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        NewNote();
        TitleBox.Focus();
        if (_pendingMigration > 0)
            StatusBar.Text = "有 " + _pendingMigration + " 条旧速记被占用，未能改名成 .md（关掉占用它的程序后重开速记）";
    }

    /// <summary>外部（QuickNote.Refresh：设置里改过分类等）通知仓库可能变化，重刷分类+列表。</summary>
    public void ReloadFromRepository()
    {
        string? sel = CategoryBox.SelectedItem as string;
        PopulateCategoryBox(sel ?? NoteRepository.AllCategories);
        ReloadList();
    }

    /// <summary>
    /// 宿主刚在磁盘上写过一篇速记（<c>ltools.noteWrite</c> / <c>noteReplace</c> / <c>noteMove</c> /
    /// <c>noteDelete</c>）：刷新列表；正在编辑的那篇没有未保存改动就同步磁盘版本。
    /// </summary>
    /// <remarks>
    /// 只在宿主自己写完时由 <c>QuickNote.NotesChanged</c> 调进来，不监视文件（别人在资源管理器里改文件不通知）。
    /// 有未保存改动时**绝不覆盖编辑器**：正文是用户的，脚本追加的行也还在磁盘上；
    /// 只标出「磁盘已更新」，等保存时再确认一次（见 <see cref="ConfirmExternalOverwrite"/>）。
    /// </remarks>
    public void ApplyExternalChange(string? path)
    {
        bool onCurrent = _current != null && SamePath(path, _current.Path);

        string? category = CategoryBox.SelectedItem as string;
        PopulateCategoryBox(category ?? NoteRepository.AllCategories);
        ReloadList();

        if (!onCurrent) return;
        if (!_dirty)
        {
            SyncCurrentFromDisk();
            return;
        }

        _externalPath = _current!.Path;
        StatusBar.Text = File.Exists(_current.Path)
            ? "磁盘已更新（外部写入）· 保存前会确认"
            : "这条速记已在外部删除 · 保存会重新建一份";
        UpdateSaveBadge();
    }

    /// <summary>两个速记路径是不是同一个文件（大小写不敏感；空路径 = 还没落盘的新笔记，永不相等）。</summary>
    private static bool SamePath(string? a, string? b)
        => !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b)
           && string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>把当前笔记换成磁盘上的版本（只在编辑器没有未保存改动时走）：光标位置尽量保住。</summary>
    private void SyncCurrentFromDisk()
    {
        NoteEntry? fresh = _repo.Load(_current!.Path);
        if (fresh == null)
        {
            // 外部删掉了这篇：编辑区清空，别留一份指向已删文件的「正在编辑」
            NewNote();
            StatusBar.Text = "这条速记已在外部删除";
            return;
        }

        int caret = Math.Min(BodyBox.CaretOffset, fresh.Body.Length);
        _loading = true;
        _current = fresh;
        _externalPath = null;
        TitleBox.Text = fresh.Title;
        BodyBox.Text = fresh.Body;
        _loading = false;
        UpdateBodyPlaceholder();
        BodyBox.CaretOffset = Math.Max(0, caret);
        if (_previewMode) EnterPreview();   // 预览里也换成磁盘版本（沿用预览自己的滚动位置）
        StatusBar.Text = "磁盘已更新 · 已载入最新版本";
        UpdateSaveBadge();
    }

    // —— 顶栏：分类 ——

    private void CategoryBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        ReloadList();
    }

    private void NewCategory_Click(object sender, RoutedEventArgs e)
    {
        var (ok, name) = InputDialog.Show(this, "新建分类", "输入分类名:");
        if (!ok || string.IsNullOrWhiteSpace(name)) return;
        CreateCategory(name.Trim());
    }

    /// <summary>新建分类并切到该分类视图：左栏刷新为新分类的（空）列表、右侧清为新建态。</summary>
    /// <remarks>
    /// 必须显式 <see cref="ReloadList"/> + <see cref="NewNote"/>：<see cref="PopulateCategoryBox"/>
    /// 以 <c>_loading=true</c> 抑制了 <c>CategoryBox_SelectionChanged</c>（该 handler 才是常规的
    /// ReloadList 触发点），故新建分类不会自动刷新——旧分类的列表与已打开的旧笔记会残留。
    /// 切视图前先经 <see cref="EnsureSavedOrDiscarded"/> 防止未保存改动被静默丢弃。
    /// </remarks>
    private void CreateCategory(string cat)
    {
        if (string.IsNullOrWhiteSpace(cat)) return;
        _repo.EnsureCategory(cat);
        if (!EnsureSavedOrDiscarded()) return;   // 用户取消：保留当前视图与编辑内容
        PopulateCategoryBox(cat);
        NewNote();                                // 清空右侧：新分类尚无笔记，不显示旧分类的笔记
        ReloadList();                             // 左栏切到新分类（空列表）
        TrayService.Notify("已新建分类「" + cat + "」");
    }

    private void RenameCategory_Click(object sender, RoutedEventArgs e)
    {
        string? cat = SelectedRealCategory();
        if (cat == null)
        {
            ConfirmDialog.Info(this, "重命名分类", "请先在下拉框选择一个具体分类（不能是“全部”）");
            return;
        }
        var (ok, name) = InputDialog.Show(this, "重命名分类", "输入新分类名:", cat);
        if (!ok || string.IsNullOrWhiteSpace(name)) return;
        try { _repo.RenameCategory(cat, name.Trim()); }
        catch (Exception ex) { ConfirmDialog.Info(this, "重命名分类", ex.Message); return; }
        PopulateCategoryBox(name.Trim());
        // 当前编辑中的笔记若在被改名的分类，更新其分类归属
        if (_current != null && _current.Category == cat) _current = _repo.Load(_current.Path);
        ReloadList();
        TrayService.Notify("已重命名「" + cat + "」→「" + name.Trim() + "」");
    }

    private void DeleteCategory_Click(object sender, RoutedEventArgs e)
    {
        string? cat = SelectedRealCategory();
        if (cat == null)
        {
            ConfirmDialog.Info(this, "删除分类", "请先在下拉框选择一个具体分类（不能是“全部”）");
            return;
        }
        int count = _repo.CountNotes(cat);
        string msg = count == 0
            ? "确认删除空分类「" + cat + "」？"
            : "确认删除分类「" + cat + "」及其下 " + count + " 条速记？此操作不可撤销。";
        if (!ConfirmDialog.Confirm(this, "删除分类", msg, danger: true)) return;
        int removed = _repo.DeleteCategory(cat);
        if (_current != null && _current.Category == cat) { _current = null; NewNote(); }
        PopulateCategoryBox(NoteRepository.AllCategories);
        ReloadList();
        TrayService.Notify("已删除分类「" + cat + "」（" + removed + " 条速记）");
    }

    private string? SelectedRealCategory()
        => CategoryBox.SelectedItem is string s && s != NoteRepository.AllCategories ? s : null;

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _filter = SearchBox.Text ?? "";
        // 防抖：停顿 300ms 后重扫一次，避免每键都全量扫目录+读文件
        _searchDebounce.Stop();
        _searchDebounce.Start();
    }

    private void NewNote_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureSavedOrDiscarded()) return;
        NewNote();
    }

    /// <summary>删除列表中选中的速记（右键菜单 / Ctrl+Del）：单条与批量走同一条删除口径。</summary>
    private void DeleteNote_Click(object sender, RoutedEventArgs e) => DeleteSelectedNotes();

    private void DeleteSelectedNotes()
    {
        var rows = NoteList.SelectedItems.OfType<NoteRow>().ToList();
        if (rows.Count == 0)
        {
            ConfirmDialog.Info(this, "删除速记", "请先在列表中选中要删除的速记");
            return;
        }
        DeleteNotes(rows);
    }

    private void DeleteNotes(IReadOnlyList<NoteRow> rows)
    {
        string? currentBefore = _current?.Path;
        bool touchesCurrent = currentBefore != null
            && rows.Any(r => SamePath(r.Path, currentBefore));
        if (touchesCurrent)
        {
            // 新建未保存：磁盘上没有对应文件
            if (_current!.IsNew)
            {
                ConfirmDialog.Info(this, "删除速记", "当前是新建未保存内容，没有可删除的速记");
                return;
            }
            // 已保存但有未落盘改动：先保存/丢弃/取消，避免静默丢失修改
            if (_dirty && !EnsureSavedOrDiscarded()) return;
        }

        // 保存后路径可能变更（新建、改名或改分类），按最终路径删除
        var paths = new List<string>(rows.Count);
        foreach (NoteRow row in rows)
        {
            string path = touchesCurrent && SamePath(row.Path, currentBefore)
                ? _current!.Path : row.Path;
            if (!string.IsNullOrEmpty(path) && !paths.Contains(path, StringComparer.OrdinalIgnoreCase))
                paths.Add(path);
        }
        if (paths.Count == 0) return;

        string message = paths.Count == 1
            ? "确认删除「" + Path.GetFileName(paths[0]) + "」？正文与附件一起删除，此操作不可撤销。"
            : "确认删除 " + paths.Count + " 篇速记？正文与附件一起删除，此操作不可撤销。";
        if (!ConfirmDialog.Confirm(this, "删除速记", message, danger: true)) return;

        var failures = new List<string>();
        int deleted = 0;
        foreach (string path in paths)
        {
            try { NoteActions.Delete(path, _repo.Root); deleted++; }
            catch (Exception ex) { failures.Add(Path.GetFileName(path) + "：" + ex.Message); }
        }

        bool currentDeleted = touchesCurrent && paths.Any(p => SamePath(p, _current?.Path));
        if (currentDeleted)
        {
            _current = null;
            _dirty = false;
            NewNote();
        }
        ReloadList();

        if (failures.Count > 0)
            ConfirmDialog.Info(this, "删除速记",
                "有 " + failures.Count + " 篇没能删除：" + string.Join("\n", failures));
        else
            TrayService.Notify("已删除 " + deleted + " 篇速记");
        StatusBar.Text = failures.Count > 0
            ? "已删除 " + deleted + " 篇，" + failures.Count + " 篇失败"
            : "已删除 " + deleted + " 篇速记";
    }

    /// <summary>
    /// 把这几条速记搬到目标分类：明细走 <see cref="NoteActions.Move"/>（附件夹与正文里的相对链接一起搬）。
    /// 正在编辑的那篇若在选中的几条里，先保存 / 丢弃 / 取消，再跟着新路径继续编辑。
    /// </summary>
    private void MoveNotesToCategory(IReadOnlyList<NoteRow> rows, string category)
    {
        if (rows.Count == 0 || string.IsNullOrWhiteSpace(category)) return;

        string? currentBefore = _current?.Path;
        bool touchesCurrent = currentBefore != null && rows.Any(r => SamePath(r.Path, currentBefore));
        if (touchesCurrent && !EnsureSavedOrDiscarded()) return;

        int moved = 0;
        string? currentMovedTo = null;
        var failures = new List<string>();
        foreach (NoteRow row in rows)
        {
            bool isCurrent = currentBefore != null && SamePath(row.Path, currentBefore);
            string path = isCurrent ? _current?.Path ?? row.Path : row.Path;

            NoteEntry? entry = _repo.Load(path);
            if (entry == null)
            {
                failures.Add(Path.GetFileName(path) + "：文件已不存在");
                continue;
            }
            if (string.Equals(entry.Category, category, StringComparison.OrdinalIgnoreCase)) continue;

            try
            {
                var result = NoteActions.Move(path, "", category, _repo.Root);
                moved++;
                if (isCurrent) currentMovedTo = result.File;
            }
            catch (Exception ex)
            {
                failures.Add(Path.GetFileName(path) + "：" + ex.Message);
            }
        }

        if (currentMovedTo != null)
        {
            NoteEntry? fresh = _repo.Load(currentMovedTo);
            if (fresh != null)
            {
                _current = fresh;                 // 正文没动，只换了目录
                _attachmentDir = AttachmentFolderOf(fresh.Path);
                _externalPath = null;
                if (!_dirty && !string.Equals(BodyBox.Text, fresh.Body, StringComparison.Ordinal))
                {
                    // 用户在「未保存改动」里选了丢弃：编辑区跟着磁盘版本走
                    _loading = true;
                    TitleBox.Text = fresh.Title;
                    BodyBox.Text = fresh.Body;
                    _loading = false;
                    UpdateBodyPlaceholder();
                }
                UpdateSaveBadge();
                if (_previewMode) EnterPreview(); // 附件相对路径按新目录解析
            }
        }

        PopulateCategoryBox(CategoryBox.SelectedItem as string ?? NoteRepository.AllCategories);
        ReloadList();
        UpdateSaveBadge();   // 丢弃改动（或搬运失败）时按钮 / 角标要跟着当前脏标记走

        if (failures.Count > 0)
            ConfirmDialog.Info(this, "移动分类",
                "有 " + failures.Count + " 篇没能移动：" + string.Join("\n", failures));
        if (moved > 0)
        {
            StatusBar.Text = "已把 " + moved + " 篇速记移到「" + category + "」";
            TrayService.Notify(StatusBar.Text);
        }
        else if (failures.Count == 0)
        {
            StatusBar.Text = "所选速记已在「" + category + "」";
        }
    }

    // —— 列表 ——

    private void NoteList_Click(object sender, MouseButtonEventArgs e)
    {
        _contextOnBlank = false;
        // 从命中点沿可视化树向上找 ListBoxItem，取其 DataContext(NoteRow)
        var item = VisualTree.FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        if (item?.DataContext is not NoteRow row) return;
        // Ctrl / Shift 只调整多选，不切换编辑器内容（否则批量选择会一路改当前笔记）
        if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0) return;
        // 点击的就是当前正在编辑的笔记 → 无需切换
        if (_current != null && string.Equals(_current.Path, row.Path, StringComparison.OrdinalIgnoreCase)) return;
        if (!EnsureSavedOrDiscarded()) return;
        var entry = _repo.Load(row.Path);
        if (entry == null) { ReloadList(); return; }
        LoadEntry(entry);
    }

    /// <summary>右键列表项：先确定性选中命中项，再弹出右键菜单。
    /// WPF 的 ListBox 默认只在左键下选中，右键不保证更新 SelectedItem；
    /// 若不处理，菜单可能作用于陈旧选中项而误删。点在已选中的行上时保留整组多选。</summary>
    private void NoteList_RightClick(object sender, MouseButtonEventArgs e)
    {
        var item = VisualTree.FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        if (item?.DataContext is not NoteRow row)
        {
            _menuRow = null;
            _contextOnBlank = true;
            return;
        }

        _contextOnBlank = false;
        _menuRow = row;
        if (NoteList.SelectedItems.OfType<NoteRow>().Any(r => ReferenceEquals(r, row))) return;
        NoteList.SelectedItems.Clear();
        NoteList.SelectedItem = row;
    }

    /// <summary>右键菜单打开前，按当前选择（或右键那一条）重建「移动分类」子菜单，并写明批量删除的条数。</summary>
    private void NoteList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        bool onBlank = _contextOnBlank;
        _contextOnBlank = false;
        NoteRow? clicked = _menuRow;
        _menuRow = null;

        if (onBlank)
        {
            e.Handled = true;   // 点在空白处：不拿旧选择弹菜单
            return;
        }

        var selected = NoteList.SelectedItems.OfType<NoteRow>().ToList();
        var targets = ResolveActionRows(selected, clicked);
        if (targets.Count == 0)
        {
            e.Handled = true;   // 空白处 / 没有选择：不弹一个什么也动不了的菜单
            return;
        }

        MoveCategoryItem.Items.Clear();
        foreach (string category in _repo.Categories())
        {
            string target = category;
            var item = new MenuItem
            {
                Header = "移到「" + category + "」",
                IsCheckable = true,
                IsChecked = targets.All(r =>
                    string.Equals(r.Category, target, StringComparison.OrdinalIgnoreCase)),
            };
            item.Click += (_, _) => MoveNotesToCategory(targets, target);
            MoveCategoryItem.Items.Add(item);
        }
        MoveCategoryItem.IsEnabled = MoveCategoryItem.Items.Count > 0;

        DeleteNoteItem.Header = targets.Count > 1 ? "删除 " + targets.Count + " 篇…" : "删除…";
    }

    /// <summary>菜单作用对象：右键那条没选中就只动它，已选中就动整组（判定见 <see cref="NoteBatch"/>）。</summary>
    private static IReadOnlyList<NoteRow> ResolveActionRows(IReadOnlyList<NoteRow> selected, NoteRow? clicked)
    {
        var paths = NoteBatch.ResolveTargets(selected.Select(r => r.Path).ToList(), clicked?.Path);

        var byPath = new Dictionary<string, NoteRow>(StringComparer.OrdinalIgnoreCase);
        foreach (NoteRow row in selected) byPath[row.Path] = row;
        if (clicked != null) byPath[clicked.Path] = clicked;

        var rows = new List<NoteRow>(paths.Count);
        foreach (string path in paths)
            if (byPath.TryGetValue(path, out NoteRow? row)) rows.Add(row);
        return rows;
    }

    /// <summary>双击是否命中一条速记（抽成纯函数便于无头冒烟直接断言）。</summary>
    internal static bool NoteDoubleClickFocusBody(ListBoxItem? item) => item?.DataContext is NoteRow;

    /// <summary>
    /// 双击速记列表项 = 把焦点拉回正文接着写。单击（<see cref="NoteList_Click"/>）已经负责
    /// 切换 / 载入，点在当前条目上会直接 return；双击补一个「回到编辑」的常用入口，
    /// 不重复载入、不动未保存的改动。
    /// </summary>
    private void NoteList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        var item = VisualTree.FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        if (!NoteDoubleClickFocusBody(item)) return;
        var row = (NoteRow)item!.DataContext;

        if (_current == null || !string.Equals(_current.Path, row.Path, StringComparison.OrdinalIgnoreCase))
        {
            if (!EnsureSavedOrDiscarded()) return;
            var entry = _repo.Load(row.Path);
            if (entry == null) { ReloadList(); return; }
            LoadEntry(entry);
        }
        NoteList.SelectedItem = row;
        BodyBox.Focus();
        BodyBox.CaretOffset = BodyBox.Text.Length;
        e.Handled = true;
    }

    private void LoadEntry(NoteEntry entry)
    {
        // 在预览里点另一条 → 继续看预览（读几条笔记不用来回按 Ctrl+P）
        bool keepPreview = _previewMode;
        if (keepPreview) ExitPreview();
        _loading = true;
        _current = entry;
        _attachmentDir = AttachmentFolderOf(entry.Path);
        _dirty = false;
        _externalPath = null;
        TitleBox.Text = entry.Title;
        BodyBox.Text = entry.Body;
        _loading = false;
        UpdateBodyPlaceholder();
        BodyBox.ScrollToHome();
        StatusBar.Text = "正在编辑「" + entry.Title + "」";
        UpdateSaveBadge();
        BodyBox.Focus();
        BodyBox.CaretOffset = BodyBox.Text.Length;
        if (keepPreview) EnterPreview();
    }

    private void ReloadList()
    {
        string? cat = CategoryBox.SelectedItem as string;
        if (string.IsNullOrEmpty(cat) || cat == NoteRepository.AllCategories) cat = null;
        // 「全部」视图跨分类：每行显示分类标签；单分类视图里每行分类相同，隐藏避免冗余
        bool showCat = cat == null;
        var entries = _repo.List(cat, _filter);
        var rows = entries.Select(e =>
        {
            string snippet = _repo.Snippet(e.Path);
            return new NoteRow(
                string.IsNullOrEmpty(e.Title) ? Path.GetFileNameWithoutExtension(e.Path) : e.Title,
                snippet,
                e.Mtime.ToString("M/d HH:mm"),
                e.Path, e.Category, e.Mtime, e.Body,
                showCat ? Visibility.Visible : Visibility.Collapsed,
                snippet.Length > 0 ? Visibility.Visible : Visibility.Collapsed);
        }).ToList();
        string? keep = _current?.Path;
        NoteList.ItemsSource = rows;
        EmptyHint.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (keep != null)
        {
            var sel = rows.FirstOrDefault(r => string.Equals(r.Path, keep, StringComparison.OrdinalIgnoreCase));
            if (sel != null) NoteList.SelectedItem = sel;
        }
    }

    private void PopulateCategoryBox(string selectName)
    {
        _loading = true;
        var cats = _repo.Categories();
        var items = new List<string> { NoteRepository.AllCategories };
        items.AddRange(cats);
        CategoryBox.ItemsSource = items;
        CategoryBox.SelectedItem = items.Contains(selectName) ? selectName : NoteRepository.AllCategories;
        _loading = false;
    }

    /// <summary>当前选中的分类（「全部」也是合法值）。关闭窗口时由协调器写回 ui.json。</summary>
    internal string CurrentCategory => CategoryBox.SelectedItem as string ?? NoteRepository.AllCategories;

    /// <summary>
    /// 由 <c>Features.QuickNote</c> 在打开时灌入上次查看的分类；空 / 已删除 / 已改名都回落到「全部」，
    /// 所以第一次打开就是「全部」。不写盘——退出时才记。
    /// </summary>
    internal void ApplyCategory(string? category)
    {
        PopulateCategoryBox(string.IsNullOrWhiteSpace(category) ? NoteRepository.AllCategories : category!);
        ReloadList();
    }

    /// <summary>切到这一篇（<c>ltools.noteOpen</c>）：先切到它所在分类，再选中并载入正文。</summary>
    internal bool ShowNote(NoteEntry entry)
    {
        if (!EnsureSavedOrDiscarded()) return false;

        ApplyCategory(entry.Category);
        NoteEntry fresh = _repo.Load(entry.Path) ?? entry;
        NoteRow? row = NoteList.Items.OfType<NoteRow>()
            .FirstOrDefault(r => string.Equals(r.Path, fresh.Path, StringComparison.OrdinalIgnoreCase));
        if (row != null)
        {
            NoteList.SelectedItem = row;
            NoteList.ScrollIntoView(row);
        }
        LoadEntry(fresh);
        Activate();
        return true;
    }

    // —— 编辑区 ——

    private void NewNote()
    {
        ExitPreview();
        _loading = true;
        _current = null;
        _attachmentDir = null;
        _dirty = false;
        _externalPath = null;
        TitleBox.Text = "";
        BodyBox.Text = "";
        _loading = false;
        UpdateBodyPlaceholder();
        BodyBox.ScrollToHome();
        StatusBar.Text = "输入标题与正文后点「保存」或按 Ctrl+S";
        UpdateSaveBadge();
        TitleBox.Focus();
    }

    private void TitleBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        MarkDirty();
    }

    private void BodyBox_TextChanged(object? sender, EventArgs e)
    {
        UpdateBodyPlaceholder();
        if (_loading) return;
        MarkDirty();
    }

    /// <summary>
    /// 正文编辑器的主题与高亮：AvalonEdit 不读全局 TextBox 样式，选区 / 光标 / 高亮色都要自己灌。
    /// 高亮定义由 <see cref="MarkdownHighlighting"/> 按当前主题现造。
    /// </summary>
    private void ApplyEditorTheme()
    {
        BodyBox.TextArea.Background = Brushes.Transparent;
        BodyBox.TextArea.Foreground = (Brush)FindResource("TextBrush");
        BodyBox.TextArea.SelectionBrush = (Brush)FindResource("EditorSelectionBrush");
        BodyBox.TextArea.SelectionForeground = (Brush)FindResource("TextBrush");
        BodyBox.TextArea.SelectionBorder = null;
        BodyBox.TextArea.Caret.CaretBrush = (Brush)FindResource("TextBrush");
        BodyBox.LineNumbersForeground = (Brush)FindResource("HintTextBrush");
        BodyBox.SyntaxHighlighting = MarkdownHighlighting.Create(this);
    }

    /// <summary>
    /// AvalonEdit 没有占位文字：空正文时露出叠层灰字。
    /// </summary>
    /// <remarks>
    /// 位置要跟**正文起点**对齐（行号栏右边），不能按编辑器左边缘摆：行号栏占着左边一条，
    /// 占位字压在行号上就「错位」了（用户看到的第一行和后面输入的文字不在一条竖线上）。
    /// </remarks>
    private void UpdateBodyPlaceholder()
    {
        bool empty = BodyBox.Text.Length == 0;
        BodyPlaceholder.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        if (!empty) return;

        AlignBodyPlaceholder();
        // 行号栏宽度随文档行数变（清空后要缩回去）：等这一轮布局做完再对齐一次。
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(AlignBodyPlaceholder));
    }

    /// <summary>把占位文字的左边距对到正文文字起点（<see cref="ICSharpCode.AvalonEdit.Rendering.TextView"/> 的原点）。</summary>
    private void AlignBodyPlaceholder()
    {
        if (BodyPlaceholder.Visibility != Visibility.Visible) return;

        Point textOrigin = BodyBox.TextArea.TextView.TranslatePoint(new Point(0, 0), BodyBox);
        if (double.IsNaN(textOrigin.X)) return;   // 还没布局：等下一次 Loaded / TextChanged

        Thickness margin = BodyPlaceholder.Margin;
        BodyPlaceholder.Margin = new Thickness(textOrigin.X, margin.Top, margin.Right, margin.Bottom);
    }

    private void MarkDirty()
    {
        _dirty = true;
        StatusBar.Text = "未保存改动 · 点「保存」或按 Ctrl+S";
        UpdateSaveBadge();
    }

    /// <summary>刷新右下角角标与「保存」按钮的可用性（脏标记状态机见 <see cref="NoteSaveState"/>）。</summary>
    private void UpdateSaveBadge()
    {
        NoteSaveBadge badge = NoteSaveState.Badge(_dirty, _externalPath != null, _current != null);
        SaveBadge.Text = NoteSaveState.BadgeText(badge);
        switch (badge)
        {
            case NoteSaveBadge.StaleOnDisk:
                SaveBadge.Foreground = (Brush)FindResource("WarningBrush");
                break;
            case NoteSaveBadge.Clean:
                SaveBadge.Foreground = (Brush)FindResource("SuccessBrush");
                break;
            case NoteSaveBadge.Dirty:
                SaveBadge.Foreground = (Brush)FindResource("HintTextBrush");
                break;
            default:
                break;
        }
        SaveButton.IsEnabled = NoteSaveState.CanSave(_dirty);
    }

    /// <summary>工具栏「保存」：与 Ctrl+S 走同一个 <see cref="SaveCurrent"/>。</summary>
    private void Save_Click(object sender, RoutedEventArgs e) => SaveCurrent();


    private void SaveCurrent()
    {
        string title = TitleBox.Text.Trim();
        string body = BodyBox.Text;
        if (string.IsNullOrWhiteSpace(body) && string.IsNullOrWhiteSpace(title))
        {
            ConfirmDialog.Info(this, "速记", "标题和正文都为空，未保存");
            return;
        }
        if (!ConfirmExternalOverwrite()) return;

        string category = ResolveSaveCategory();
        string? oldPath = _current?.Path;
        var entry = new NoteEntry
        {
            Path = oldPath ?? "",
            Title = title,
            Category = category,
            Body = body,
            Mtime = DateTime.Now,
        };

        string savedPath;
        try { savedPath = _repo.Save(entry, oldPath); }
        catch (Exception ex) { ConfirmDialog.Info(this, "速记", "保存失败: " + ex.Message); return; }

        // 改名 / 换分类后附件夹跟着搬家；正文里的相对路径变了就再写一次（清单式笔记不心疼这一下）
        if (ReconcileAttachments(savedPath, out string updatedBody))
        {
            var again = new NoteEntry
            {
                Path = savedPath,
                Title = title,
                Category = category,
                Body = updatedBody,
                Mtime = DateTime.Now,
            };
            try { savedPath = _repo.Save(again, savedPath); }
            catch (Exception ex) { ConfirmDialog.Info(this, "速记", "附件路径更新后保存失败: " + ex.Message); return; }

            _loading = true;
            BodyBox.Text = updatedBody;
            _loading = false;
            UpdateBodyPlaceholder();
        }

        TrayService.Notify("已保存「" + (string.IsNullOrEmpty(title) ? Path.GetFileNameWithoutExtension(savedPath) : title) + "」");
        _current = _repo.Load(savedPath);
        _dirty = false;
        _externalPath = null;
        // 在「全部」视图里保存就留在「全部」；在具体分类里保存当然还留在那个分类。
        PopulateCategoryBox(CategoryBox.SelectedItem as string ?? category);
        ReloadList();
        StatusBar.Text = "已保存";
        UpdateSaveBadge();
        BodyBox.Focus();
    }

    private string ResolveSaveCategory()
    {
        if (CategoryBox.SelectedItem is string s && !string.IsNullOrEmpty(s) && s != NoteRepository.AllCategories)
            return s;
        return _current?.Category ?? NoteRepository.DefaultCategory;
    }

    /// <summary>
    /// 磁盘上这篇被外部写过、编辑器里又攒着改动：保存前确认一次，讲清「继续保存会覆盖磁盘版本」。
    /// 返回 false = 这次不保存（盘上内容原样留着，用户可以先把编辑器里的正文另存）。
    /// </summary>
    private bool ConfirmExternalOverwrite()
    {
        if (_externalPath == null) return true;
        return ConfirmDialog.Confirm(this, "速记",
            "这条速记在磁盘上的内容已被外部写入改动（或整篇删除）。继续保存会用编辑器里的正文写回磁盘，外部写入的内容将丢失。",
            okText: "覆盖保存");
    }

    // —— 未保存保护 ——

    /// <summary>若有未保存改动，提示保存/丢弃/取消。返回是否可继续（已保存或已丢弃）。</summary>
    private bool EnsureSavedOrDiscarded()
    {
        if (!_dirty) return true;
        var r = ConfirmDialog.ConfirmDiscard(this, "速记", "当前速记有未保存的改动，是否保存？");
        switch (r)
        {
            case SaveConfirmResult.Save:
                SaveCurrent();
                return true;
            case SaveConfirmResult.Discard:
                _dirty = false;
                UpdateSaveBadge();
                return true;
            default:
                return false;
        }
    }

    private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_dirty) return;
        var r = ConfirmDialog.ConfirmDiscard(this, "速记", "当前速记有未保存的改动，是否保存？");
        switch (r)
        {
            case SaveConfirmResult.Save:
                SaveCurrent();
                break;
            case SaveConfirmResult.Cancel:
                e.Cancel = true;
                break;
            case SaveConfirmResult.Discard:
                _dirty = false;
                UpdateSaveBadge();
                break;
        }
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            if (e.Key == Key.S)
            {
                SaveCurrent();
                e.Handled = true;
            }
            else if (e.Key == Key.P)
            {
                TogglePreview();
                e.Handled = true;
            }
            else if (e.Key == Key.F && _previewMode)
            {
                ShowFinder();
                e.Handled = true;
            }
            else if (e.Key == Key.V && Keyboard.FocusedElement is not TextBox
                     && !BodyBox.TextArea.IsKeyboardFocusWithin)
            {
                // 焦点在列表 / 预览这类地方时粘图也要落到正文：预览是只读的，粘完重渲染并留在原处；
                // 文本框（标题 / 查找）里的 Ctrl+V 仍是普通文本粘贴，不抢。
                bool pasted = _previewMode ? PasteInPreview() : PasteImageFromClipboard();
                if (pasted) e.Handled = true;
            }
            else if (e.Key == Key.Delete && !IsTextCaretFocused())
            {
                // 焦点在标题/正文时 Ctrl+Del 留给编辑（删到文末），不触发删除速记
                DeleteSelectedNotes();
                e.Handled = true;
            }
        }
        else if (e.Key == Key.Escape)
        {
            if (FindBar.Visibility == Visibility.Visible) { CloseFinder(); e.Handled = true; }
            else if (_previewMode) { ExitPreview(); e.Handled = true; }
        }
    }

    /// <summary>焦点是否落在标题 / 正文 / 预览里（有光标可输入的文本控件）。预览里也不行——Ctrl+Del 不能删掉整条速记。</summary>
    private bool IsTextCaretFocused()
        => Keyboard.FocusedElement is TextBox
           || BodyBox.TextArea.IsKeyboardFocusWithin
           || PreviewBox.IsKeyboardFocusWithin;

    // ============ 置顶（标题栏图钉） ============

    /// <summary>图钉翻了状态（只由 <see cref="ApplyTopmost"/> 与点击两处改 <c>Topmost</c>）。</summary>
    internal event EventHandler<bool>? TopmostChanged;

    /// <summary>由 <c>Features.QuickNote</c> 在打开时灌入记住的状态（不触发事件，打开时不写盘）。</summary>
    internal void ApplyTopmost(bool value)
    {
        Topmost = value;
        NoteTitleBar.IsPinned = value;
    }

    private void TitleBar_PinClicked(object? sender, EventArgs e)
    {
        // 不常驻置顶：默认压不住别的窗口，想让它浮起来点一下图钉，状态记在 configs/ui.json
        bool value = !Topmost;
        Topmost = value;
        NoteTitleBar.IsPinned = value;
        TopmostChanged?.Invoke(this, value);
    }

}
