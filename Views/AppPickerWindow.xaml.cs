using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using LTools.Core;
using LTools.Core.Apps;
using LTools.Features;
using Microsoft.Win32;

namespace LTools.Views;

/// <summary>
/// 「选择应用 / 程序」取值器：从开始菜单（含商店 / 打包应用）、桌面快捷方式与注册表里挑一个程序。
/// </summary>
/// <remarks>
/// <para>
/// 列表来自 <see cref="AppCatalog"/> 的缓存（毫秒级打开），过期 / 为空时在后台重扫，
/// 扫完直接换掉列表，不用关了重开。搜索支持名称、拼音首字母（<c>jsq</c>）、
/// 英文词首字母（<c>vsc</c>）与子序列，最近用过的排在前面。
/// </para>
/// <para>
/// 选中后写回的值：exe 是绝对路径；商店 / 打包应用是 <c>shell:AppsFolder\AUMID</c>，
/// 「启动程序」认识这种目标，会交给 explorer 打开。
/// </para>
/// </remarks>
public partial class AppPickerWindow : Window
{
    private readonly List<AppEntry> _all;
    private readonly List<string> _recent;
    private readonly HashSet<string> _recentSet;
    private readonly string? _current;
    private List<AppPickerRow> _rows = new();
    private bool _refreshing;

    /// <summary>用户选中的值（取消 / 关闭为 null）。</summary>
    public string? SelectedTarget { get; private set; }

    internal AppPickerWindow(IReadOnlyList<AppEntry> entries, IReadOnlyList<string> recent,
        Window? owner, string? current = null)
    {
        InitializeComponent();
        WindowChromeHelper.FixMaximize(this);
        // 没宿主（以后可能有别的入口）时别让 CenterOwner 摆到屏幕左上角。
        WindowSizing.CenterWhenNoOwner(this, owner);
        if (owner != null)
        {
            Owner = owner;
            Topmost = owner.Topmost;
        }

        _all = new List<AppEntry>(entries);
        _recent = new List<string>(recent);
        _recentSet = new HashSet<string>(recent, StringComparer.OrdinalIgnoreCase);
        _current = current;

        ShowCountHint();
        ApplyFilter("");
        ScrollSelectionIntoView();
        Loaded += (_, _) => SearchBox.Focus();
    }

    /// <summary>打开选择器；取消返回 null。<paramref name="current"/> 是参数里现在的值（已选中的话直接选中它）。</summary>
    public static string? Pick(Window? owner, string? current = null)
    {
        IReadOnlyList<AppEntry> entries = AppCatalog.Load();
        IReadOnlyList<string> recent = AppRecent.Read();
        var dialog = new AppPickerWindow(entries, recent, owner, current);
        if (AppCatalog.NeedsRefresh) dialog.StartRefresh();
        return dialog.ShowDialog() == true ? dialog.SelectedTarget : null;
    }

    /// <summary>后台重扫应用目录（首次没有缓存 / 缓存过期 / 用户点「刷新」）。</summary>
    internal void StartRefresh()
    {
        if (_refreshing) return;
        _refreshing = true;
        RefreshButton.IsEnabled = false;
        HintText.Text = "正在刷新应用列表…";

        Task.Run(() => AppCatalog.Refresh()).ContinueWith(task =>
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _refreshing = false;
                RefreshButton.IsEnabled = true;

                if (task.IsCompletedSuccessfully)
                {
                    SetEntries(task.Result);
                    return;
                }

                AppLog.Warn("App", $"刷新应用列表失败：{task.Exception?.GetBaseException().Message}");
                HintText.Text = "刷新失败；可以先点「浏览 exe…」直接选程序。";
            }));
        }, TaskScheduler.Default);
    }

    /// <summary>换一份应用列表（后台扫完 / 冒烟直接塞假数据）。</summary>
    internal void SetEntries(IReadOnlyList<AppEntry> entries)
    {
        _all.Clear();
        _all.AddRange(entries);
        ApplyFilter(SearchBox.Text);
        ShowCountHint();
    }

    /// <summary>按搜索词过滤 + 排序（冒烟直接调这个方法断言列表）。</summary>
    internal void ApplyFilter(string? query)
    {
        // 打字 / 后台刷新时尽量不动用户已经选中的那条（还在结果里就继续选中）。
        string? keep = (ItemList.SelectedItem as AppPickerRow)?.Entry.Target;

        string text = query ?? "";
        IReadOnlyList<AppEntry> matched = AppSearch.Filter(_all, text, _recent);
        bool showRecentTag = AppInitials.Normalize(text).Length == 0;

        _rows = matched
            .Select(entry => new AppPickerRow(entry, showRecentTag && _recentSet.Contains(entry.Target)))
            .ToList();

        ItemList.ItemsSource = _rows;

        int index = -1;
        if (keep != null)
        {
            index = _rows.FindIndex(r =>
                string.Equals(r.Entry.Target, keep, StringComparison.OrdinalIgnoreCase));
        }

        // 空搜索词 + 参数里已经有值：默认选中它，回车不会换掉。
        if (index < 0 && text.Length == 0 && _current != null)
        {
            index = _rows.FindIndex(r =>
                string.Equals(r.Entry.Target, _current, StringComparison.OrdinalIgnoreCase));
        }

        if (index < 0) index = 0;
        ItemList.SelectedIndex = _rows.Count == 0 ? -1 : Math.Clamp(index, 0, _rows.Count - 1);
        EmptyHint.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        CountText.Text = _all.Count == 0 ? "" : $"{_rows.Count} / {_all.Count}";
    }

    private void ShowCountHint()
        => HintText.Text = _all.Count == 0
            ? "正在读取应用列表…"
            : $"共 {_all.Count} 个应用 · 来自开始菜单、桌面快捷方式与注册表";

    /// <summary>参数里现在的值正好是列表里的应用：打开时把它滚进视野（选中已由 <see cref="ApplyFilter"/> 做）。</summary>
    private void ScrollSelectionIntoView()
    {
        if (ItemList.SelectedItem != null) ItemList.ScrollIntoView(ItemList.SelectedItem);
    }

    private void Search_Changed(object sender, System.Windows.Controls.TextChangedEventArgs e)
        => ApplyFilter(SearchBox.Text);

    /// <summary>
    /// 点列表选一行之后把焦点还给搜索框：接着打字是继续过滤，不会被列表的「按字母定位」吃掉。
    /// 注意 <see cref="ItemList"/> 自己**不能**设 <c>Focusable=False</c>——WPF 的 ListBoxItem
    /// 是靠获得焦点那条路径完成点选的，设了就只能选中第一行（已经踩过一次）。
    /// </summary>
    private void ItemList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!SearchBox.IsKeyboardFocusWithin) SearchBox.Focus();
        }), System.Windows.Threading.DispatcherPriority.Input);
    }

    private void List_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemList.SelectedItem is AppPickerRow) Ok_Click(sender, e);
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (ItemList.SelectedItem is not AppPickerRow row)
        {
            HintText.Text = "先在列表里选一个应用（↑ ↓ 移动，回车使用）。";
            SearchBox.Focus();
            return;
        }

        Choose(row.Entry.Target);
    }

    /// <summary>「浏览 exe…」：目录里没收录的绿色程序也能选。</summary>
    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择要启动的程序",
            Filter = "程序|*.exe|所有文件|*.*",
            CheckFileExists = true,
            InitialDirectory = Directory.Exists(AppPaths.DefaultWorkdir()) ? AppPaths.DefaultWorkdir() : "",
        };

        if (dialog.ShowDialog(this) == true) Choose(dialog.FileName);
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => StartRefresh();

    private void Choose(string target)
    {
        if (string.IsNullOrWhiteSpace(target)) return;
        SelectedTarget = target;
        AppRecent.Touch(target);
        DialogResult = true;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down:
                MoveSelection(1);
                e.Handled = true;
                break;
            case Key.Up:
                MoveSelection(-1);
                e.Handled = true;
                break;
            case Key.PageDown:
                MoveSelection(8);
                e.Handled = true;
                break;
            case Key.PageUp:
                MoveSelection(-8);
                e.Handled = true;
                break;
        }
    }

    private void MoveSelection(int delta)
    {
        if (_rows.Count == 0) return;

        int index = Math.Clamp(ItemList.SelectedIndex + delta, 0, _rows.Count - 1);
        ItemList.SelectedIndex = index;
        ItemList.ScrollIntoView(_rows[index]);
    }
}

/// <summary>选择器列表的一行：应用 + 图标（后台解，先画占位）+「最近」标记。</summary>
public sealed class AppPickerRow : System.ComponentModel.INotifyPropertyChanged
{
    private ImageSource? _icon;
    private bool _iconRequested;

    public AppPickerRow(AppEntry entry, bool recent)
    {
        Entry = entry;
        IsRecent = recent;
    }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public AppEntry Entry { get; }

    public bool IsRecent { get; }

    public string Name => Entry.Name;

    public string Detail => Entry.Detail;

    public string RecentTag => IsRecent ? "最近" : "";

    /// <summary>
    /// 图标：缓存里有就立刻给，没有就用占位方块并在后台解，解完通知界面换掉。
    /// 界面线程上不做 shell 调用（打包应用解一个要 20–40ms）。
    /// </summary>
    public ImageSource? Icon
    {
        get
        {
            if (!_iconRequested)
            {
                _iconRequested = true;
                _icon = AppIcons.Cached(Entry);
                if (_icon == null) AppIcons.Request(Entry, ApplyIcon);
            }

            return _icon;
        }
    }

    public bool HasIcon => Icon != null;

    private void ApplyIcon(ImageSource? icon)
    {
        _icon = icon;
        Raise(nameof(Icon));
        Raise(nameof(HasIcon));
    }

    private void Raise(string name)
        => PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(name));
}
