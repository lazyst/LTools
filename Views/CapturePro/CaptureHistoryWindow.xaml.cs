using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LTools.Config;
using LTools.Core;
using LTools.Features;
using LTools.Features.CapturePro;
using LTools.Native;
using LTools.Views.Controls;

namespace LTools.Views.CapturePro;

/// <summary>
/// 采集历史（照 Snow Shot 的 <c>screenshothistorypagewidget</c>）：页头（标题 + 计数 + 清空 / 刷新 /
/// 打开目录）→ 筛选（日期快捷档 + 搜索）→ 选择栏（有选中才出现）→ 左栏分类 + 卡片列表 → 分页。
/// </summary>
/// <remarks>
/// <para>
/// 左栏一级是类型（全部 / 截图 / 识别 / 录屏，互斥、能相加），二级只挂在截图下面（六种完成方式）；
/// 行尾数字 = 当前日期 + 关键词下的条数，点哪行就拿到那么多条（计数与筛选走同一个 <c>Matches</c>）。
/// </para>
/// <para>
/// 卡片是「左详情 + 右 200 × 120 预览」的宽布局（上游 <c>kPreviewWidth</c> / <c>kPreviewHeight</c> 缩了一档，
/// 给左栏腾地方）；勾选框是批量操作的入口，不是行选中。双击卡片 = 编辑，中键 = 复制，点预览 = 看大图。
/// </para>
/// <para>
/// 筛选 / 分页全是 <see cref="CaptureHistoryQuery"/> / <see cref="CaptureHistoryPaging"/> 的纯函数，
/// 窗口只负责搬控件状态；数据源是 <see cref="CaptureCatalog"/>（<c>captures/catalog.json</c> + 图片），
/// 这个窗口只读它，写动作都走目录自己的方法。
/// </para>
/// </remarks>
public partial class CaptureHistoryWindow : Window
{
    private static CaptureHistoryWindow? _current;

    private readonly ObservableCollection<CaptureHistoryRow> _rows = new();
    private readonly List<CaptureHistoryRow> _pageRows = new();
    private readonly Dictionary<string, BitmapSource> _thumbs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _bytes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<HistorySlide>> _slides = new(StringComparer.Ordinal);

    /// <summary>勾选中的记录 id（跨页保留，照上游 <c>m_selectedRecordIds</c>）。</summary>
    private readonly HashSet<string> _selected = new(StringComparer.Ordinal);

    /// <summary>左栏当前选中哪一行（「全部」/ 类型 / 来源）；只筛来源，日期与关键词另算。</summary>
    private CaptureHistoryNavItem _nav = CaptureHistorySource.Find(CaptureHistorySource.Any);

    /// <summary>日期快捷档（默认「全部时间」；自定义那一档用两个日期框）。</summary>
    private CaptureDatePreset _datePreset = CaptureDatePreset.All;

    /// <summary>日期档的按钮与它对应的档位（点亮 / 重建时按这一份走）。</summary>
    private readonly List<(Button Chip, CaptureDatePreset Preset)> _dateChips = new();

    /// <summary>左栏当前摆出来的行（选中态与冒烟定位都靠它）。</summary>
    private readonly List<(Button Row, CaptureHistoryNavItem Item)> _navRows = new();

    private readonly SearchDebounce _debounce;

    private List<CaptureEntry> _all = new();
    private List<CaptureEntry> _filtered = new();
    private int _page = 1;
    private int _pageSize = CaptureHistoryPaging.DefaultPageSize;
    private bool _loaded;

    /// <summary>程序化改控件（回填日期 / 勾选 / 页码）时别再触发一轮筛选。</summary>
    private bool _suppress;

    public CaptureHistoryWindow()
    {
        InitializeComponent();

        CardList.ItemsSource = _rows;
        _debounce = new SearchDebounce(150, () => ApplyFilter(resetPage: true));

        BuildDateChips();
        BuildNav();

        Loaded += OnLoaded;
        Closed += OnClosed;
        PreviewKeyDown += OnPreviewKeyDown;
    }

    /// <summary>托盘入口：没开就开一个，开着就激活 / 还原。</summary>
    public static void Toggle()
    {
        if (_current == null)
        {
            var window = new CaptureHistoryWindow();
            _current = window;
            window.Closed += (_, _) =>
            {
                if (ReferenceEquals(_current, window)) _current = null;
            };
            WindowFront.Show(window);
            return;
        }

        WindowFront.Bring(_current);
    }

    /// <summary>
    /// 配置锚点：正常运行是 <see cref="ConfigLocator.FindPath"/>；导入备份 / 冒烟会把
    /// <see cref="ConfigStore.ConfigPath"/> 指到临时目录（与 <see cref="PinManagerWindow"/> 同一个写法）。
    /// </summary>
    private static string ConfigAnchor =>
        string.IsNullOrEmpty(ConfigStore.ConfigPath) ? ConfigLocator.FindPath() : ConfigStore.ConfigPath;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_loaded) return;
        _loaded = true;

        // 每页条数照上游存在 ui.json（0 / 认不出 = 默认 20）
        try
        {
            _pageSize = CaptureHistoryPaging.NormalizePageSize(
                UiStore.Read(ConfigAnchor).CaptureHistoryPageSize);
        }
        catch (Exception ex)
        {
            _pageSize = CaptureHistoryPaging.DefaultPageSize;
            AppLog.Warn("CaptureHistory.LoadPageSize", "读取每页条数失败：" + ex.Message);
        }
        SelectPageSize(_pageSize);

        CaptureCatalog.Changed += Catalog_Changed;
        Reload();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        CaptureCatalog.Changed -= Catalog_Changed;
        _debounce.Cancel();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // 在输入框里按键是打字 / 删字符 / 全选文本，不能当成列表快捷键
        if (Keyboard.FocusedElement is TextBoxBase || Keyboard.FocusedElement is DatePicker) return;

        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
        else if (e.Key == Key.Delete && _selected.Count > 0)
        {
            DeleteSelected();
            e.Handled = true;
        }
        else if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control)
        {
            SelectCurrentPage();
            e.Handled = true;
        }
    }

    private void Catalog_Changed()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(Reload));
            return;
        }
        Reload();
    }

    // ============ 列表 ============

    /// <summary>重新读磁盘（保留筛选、页码与勾选；失效的勾选自动丢掉）。</summary>
    internal void Reload()
    {
        _all = CaptureCatalog.Load();
        ApplyFilter(resetPage: false);
    }

    /// <summary>按当前筛选条件重建本页（<paramref name="resetPage"/> = 换筛选时回第 1 页并清空勾选）。</summary>
    private void ApplyFilter(bool resetPage)
    {
        if (!_loaded) return;

        if (resetPage)
        {
            _page = 1;
            ClearSelection(repaint: false);
        }

        var query = new CaptureHistoryQuery
        {
            // 左栏一行就是一组来源（「全部」是空集合 = 不按来源筛）
            Sources = _nav.Sources,
            Range = CurrentRange(),
            Text = SearchBox.Text ?? "",
        };

        _filtered = query.Apply(_all);

        // 记录被删掉（别处清空 / 超过保留期）后，勾选里可能挂着不存在的 id
        var live = new HashSet<string>(_all.Select(entry => entry.Id), StringComparer.Ordinal);
        _selected.RemoveWhere(id => !live.Contains(id));

        BuildPage();
        UpdateHeader();
        UpdateEmpty();
        UpdatePager();
        UpdateSelectionBar();
        UpdateDateState();

        // 左栏的数字只吃日期 + 关键词：换类型 / 来源时数字不该跟着变（点了「截图 20」就该看到 20 条）
        UpdateNav(CaptureHistoryQuery.CountBySource(_all, CurrentRange(), SearchBox.Text));
    }

    private CaptureDateRange CurrentRange()
    {
        if (!_loaded) return CaptureDateRange.Empty;

        if (_datePreset == CaptureDatePreset.Custom)
            return new CaptureDateRange(DateStart.SelectedDate, DateEnd.SelectedDate).Ordered();

        return CaptureDatePresets.RangeOf(_datePreset, DateTime.Today) ?? CaptureDateRange.Empty;
    }

    private void BuildPage()
    {
        _page = CaptureHistoryPaging.ClampPage(_page, _filtered.Count, _pageSize);
        var (first, last) = CaptureHistoryPaging.Range(_page, _filtered.Count, _pageSize);

        _pageRows.Clear();
        _rows.Clear();

        for (int index = first; index < last; index++)
        {
            var entry = _filtered[index];
            var thumb = ThumbFor(entry);
            var row = new CaptureHistoryRow(entry, thumb, BytesOf(entry), SlidesFor(entry, thumb))
            {
                IsSelected = _selected.Contains(entry.Id),
            };

            _pageRows.Add(row);
            _rows.Add(row);
        }
    }

    /// <summary>
    /// 这一条预览的轮播（成品图 + 每块屏幕）：卡片翻页与查看器共用，按条目缓存。
    /// 缩略图解码宽度给 400（预览 200 的 2 倍，125% 屏上也清楚）。
    /// </summary>
    private List<HistorySlide> SlidesFor(CaptureEntry entry, BitmapSource? thumb)
    {
        if (_slides.TryGetValue(entry.Id, out var cached)) return cached;

        var slides = HistorySlides.Load(entry, 400, thumb);

        // 封面还没写出来的那份预览别缓存：录屏 / 裁剪成品登记时列表先收到一次通知，
        // 图可能晚几毫秒才落盘——缓存住空预览，卡片就一直是「没有封面帧」，
        // 直到手动刷新或重开窗口（2026-12-02 报的「存进采集历史后没有封面帧」）。
        if (slides.Exists(slide => slide.Image != null)) _slides[entry.Id] = slides;

        return slides;
    }

    private BitmapSource? ThumbFor(CaptureEntry entry)
    {
        if (_thumbs.TryGetValue(entry.Id, out var cached)) return cached;

        var thumb = CaptureCatalog.LoadImage(CaptureCatalog.ThumbPath(entry.Id), CaptureCatalog.ThumbSide);
        if (thumb != null) _thumbs[entry.Id] = thumb;
        return thumb;
    }

    /// <summary>成品文件的字节数（录屏算视频、其余算成品图）；读不到按 0（卡片只写位置）。</summary>
    private long BytesOf(CaptureEntry entry)
    {
        if (_bytes.TryGetValue(entry.Id, out long cached)) return cached;

        long bytes = 0;
        try
        {
            string path = entry.IsRecord
                ? CaptureCatalog.FilePath(entry)
                : CaptureCatalog.AssetPath(entry.Id);

            if (path.Length > 0 && File.Exists(path)) bytes = new FileInfo(path).Length;
        }
        catch (Exception ex)
        {
            AppLog.Warn("CaptureHistory.Bytes", "读文件大小失败：" + ex.Message);
        }

        _bytes[entry.Id] = bytes;
        return bytes;
    }

    private void UpdateHeader()
    {
        CountText.Text = _filtered.Count == _all.Count
            ? $"共 {_all.Count} 条 · 最多保留 {CaptureCatalog.MaxEntries} 条 / {CaptureCatalog.MaxAgeDays} 天"
            : $"共 {_all.Count} 条 · 筛选出 {_filtered.Count} 条";

        ClearAllBtn.IsEnabled = _all.Count > 0;
    }

    private void UpdateEmpty()
    {
        if (_filtered.Count > 0)
        {
            EmptyPanel.Visibility = Visibility.Collapsed;
            return;
        }

        EmptyPanel.Visibility = Visibility.Visible;
        bool empty = _all.Count == 0;
        EmptyTitle.Text = empty ? "还没有截图历史" : "没有符合条件的截图";
        EmptyText.Text = empty
            ? "复制或贴到屏幕的截图会出现在这里"
            : "换一个分类或日期看看";
    }

    // ============ 分页 ============

    private void UpdatePager()
    {
        PageRangeText.Text = CaptureHistoryPaging.RangeText(_page, _filtered.Count, _pageSize);

        int pages = CaptureHistoryPaging.PageCount(_filtered.Count, _pageSize);
        PrevBtn.IsEnabled = _page > 1;
        NextBtn.IsEnabled = _page < pages;

        PageHost.Children.Clear();
        foreach (int page in CaptureHistoryPaging.PageNumbers(_page, pages))
        {
            var button = new Button
            {
                Content = page.ToString(CultureInfo.InvariantCulture),
                Tag = page,
                Width = 28,
                Height = 28,
                Margin = new Thickness(2, 0, 2, 0),
                Padding = new Thickness(0),
                MinWidth = 0,
                MinHeight = 0,
                FontSize = 12,
                Style = (Style)FindResource(page == _page ? "BtnPrimary" : "BtnGhost"),
            };

            button.Click += (_, _) => GoToPage(page);
            PageHost.Children.Add(button);
        }
    }

    private void GoToPage(int page)
    {
        int target = CaptureHistoryPaging.ClampPage(page, _filtered.Count, _pageSize);
        if (target == _page) return;

        _page = target;
        BuildPage();
        UpdatePager();
        UpdateSelectionBar();
        HistoryScroll.ScrollToTop();
    }

    private void PrevPage_Click(object sender, RoutedEventArgs e) => GoToPage(_page - 1);

    private void NextPage_Click(object sender, RoutedEventArgs e) => GoToPage(_page + 1);

    private void SelectPageSize(int size)
    {
        int normalized = CaptureHistoryPaging.NormalizePageSize(size);
        _suppress = true;

        foreach (var item in PageSizeBox.Items.OfType<ComboBoxItem>())
        {
            if (int.TryParse(item.Tag?.ToString(), out int value) && value == normalized)
            {
                PageSizeBox.SelectedItem = item;
                break;
            }
        }

        _suppress = false;
    }

    private void PageSize_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_loaded || _suppress) return;
        if (PageSizeBox.SelectedItem is not ComboBoxItem item) return;
        if (!int.TryParse(item.Tag?.ToString(), out int size)) return;

        _pageSize = CaptureHistoryPaging.NormalizePageSize(size);
        _page = 1;
        BuildPage();
        UpdatePager();
        UpdateSelectionBar();

        try { UiStore.Modify(ConfigAnchor, ui => ui.CaptureHistoryPageSize = _pageSize); }
        catch (Exception ex) { AppLog.Warn("CaptureHistory.SavePageSize", "保存每页条数失败：" + ex.Message); }
    }

    // ============ 筛选 ============

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_loaded) return;
        _debounce.Signal();
    }

    private void Date_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (!_loaded || _suppress) return;
        ApplyFilter(resetPage: true);
    }

    private void ClearDate_Click(object sender, RoutedEventArgs e)
    {
        _suppress = true;
        DateStart.SelectedDate = null;
        DateEnd.SelectedDate = null;
        _suppress = false;

        // 清掉日期 = 回到「全部时间」，别把人留在空的「自定义」档里
        _datePreset = CaptureDatePreset.All;
        ApplyFilter(resetPage: true);
    }

    /// <summary>日期快捷档：「全部时间 / 今天 / 最近 7 天 / 最近 30 天 / 自定义…」。</summary>
    private void BuildDateChips()
    {
        DatePresetHost.Children.Clear();
        _dateChips.Clear();

        foreach (var (preset, label) in CaptureDatePresets.All)
        {
            var chip = new Button
            {
                Content = label,
                Style = (Style)FindResource("DateChip"),
                ToolTip = preset == CaptureDatePreset.Custom
                    ? "自己挑起止日期（含两端）"
                    : "按采集日期筛选：" + label,
            };

            AutomationProperties.SetName(chip, "日期：" + label);
            chip.Click += (_, _) => ChooseDatePreset(preset);

            _dateChips.Add((chip, preset));
            DatePresetHost.Children.Add(chip);
        }
    }

    private void ChooseDatePreset(CaptureDatePreset preset)
    {
        if (!_loaded) return;
        if (preset == CaptureDatePreset.Custom && _datePreset == CaptureDatePreset.Custom)
        {
            // 已经在自定义档：再点一下只是把日期框重新露出来（不重置用户挑的日期）
            UpdateDateState();
            return;
        }

        _datePreset = preset;

        // 第一次切到「自定义」：给个能直接用的范围（最近 7 天），别让人面对两个空框
        if (preset == CaptureDatePreset.Custom && DateStart.SelectedDate == null && DateEnd.SelectedDate == null)
        {
            _suppress = true;
            DateStart.SelectedDate = DateTime.Today.AddDays(-6);
            DateEnd.SelectedDate = DateTime.Today;
            _suppress = false;
        }

        ApplyFilter(resetPage: true);
    }

    /// <summary>日期档位点亮 + 「自定义」那行日期框的收放。</summary>
    private void UpdateDateState()
    {
        foreach (var (chip, preset) in _dateChips)
            chip.Tag = preset == _datePreset ? "Selected" : null;

        CustomDateRow.Visibility =
            _datePreset == CaptureDatePreset.Custom ? Visibility.Visible : Visibility.Collapsed;
    }

    // ============ 左栏（类型 / 来源） ============

    /// <summary>左栏骨架：按固定顺序摆一遍（数字要等 Reload 才有）。</summary>
    private void BuildNav() =>
        UpdateNav(new Dictionary<string, int>(StringComparer.Ordinal));

    /// <summary>
    /// 重建左栏：行尾数字 = 当前<b>日期 + 关键词</b>下的条数（换类型 / 来源时数字不跟着变）；
    /// 一条都没有的档不占位，但当前选中的那一行永远留着（删空了也看得见自己停在哪）。
    /// </summary>
    private void UpdateNav(IReadOnlyDictionary<string, int> counts)
    {
        NavHost.Children.Clear();
        _navRows.Clear();

        foreach (var item in CaptureHistorySource.Nav)
        {
            int count = CaptureHistorySource.CountOf(item, counts);
            bool selected = string.Equals(item.Key, _nav.Key, StringComparison.Ordinal);
            if (count == 0 && !selected) continue;

            var row = NavRow(item, count, selected);
            _navRows.Add((row, item));
            NavHost.Children.Add(row);
        }
    }

    private Button NavRow(CaptureHistoryNavItem item, int count, bool selected)
    {
        var label = new TextBlock
        {
            Text = item.Label,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        var number = new TextBlock
        {
            Text = count.ToString(CultureInfo.InvariantCulture),
            FontSize = (double)FindResource("FontSizeHint"),
            Foreground = (Brush)FindResource("HintTextBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0),
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(number, 1);
        grid.Children.Add(label);
        grid.Children.Add(number);

        var row = new Button
        {
            Style = (Style)FindResource("NavRow"),
            Content = grid,
            // 来源行缩进一级；样式只管外观，层级只改内边距
            Padding = new Thickness(item.Level == 0 ? 8 : 20, 0, 8, 0),
            Tag = selected ? "Selected" : null,
            ToolTip = item.Level == 1 ? $"{item.Label}（{count} 条）" : item.Label,
        };

        AutomationProperties.SetName(row, item.Label);
        row.Click += (_, _) => ChooseNav(item);
        return row;
    }

    private void ChooseNav(CaptureHistoryNavItem item)
    {
        if (!_loaded) return;
        if (string.Equals(item.Key, _nav.Key, StringComparison.Ordinal)) return;

        _nav = item;
        ApplyFilter(resetPage: true);
        HistoryScroll.ScrollToTop();
    }
    // ============ 勾选 ============

    private void RowCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox box || box.DataContext is not CaptureHistoryRow row) return;

        if (box.IsChecked == true) _selected.Add(row.Entry.Id);
        else _selected.Remove(row.Entry.Id);

        UpdateSelectionBar();
    }

    private void SelectCurrentPage()
    {
        foreach (var row in _pageRows)
        {
            _selected.Add(row.Entry.Id);
            row.IsSelected = true;
        }
        UpdateSelectionBar();
    }

    private void Deselect_Click(object sender, RoutedEventArgs e) => ClearSelection(repaint: true);

    private void ClearSelection(bool repaint)
    {
        _selected.Clear();
        if (repaint)
        {
            foreach (var row in _pageRows) row.IsSelected = false;
        }
        UpdateSelectionBar();
    }

    private void UpdateSelectionBar()
    {
        int count = _selected.Count;

        SelectionBar.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SelectionText.Text = $"已选 {count} 项";
        DeleteSelectedBtn.IsEnabled = count > 0;
        BatchBtn.IsEnabled = count > 0;
        DeselectBtn.IsEnabled = count > 0;

        SelectPageBtn.IsEnabled = !CaptureHistoryPaging.AllSelected(
            _pageRows.Select(row => row.Entry.Id), _selected);
    }

    /// <summary>当前页的 id（批量动作按本页勾选顺序取记录）。</summary>
    private List<string> PageIds() => _pageRows.Select(row => row.Entry.Id).ToList();
}
