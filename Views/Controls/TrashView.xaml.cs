using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using LTools.Core;
using LTools.Core.Link;
using LTools.Core.Storage;
using LTools.Features;

namespace LTools.Views.Controls;

/// <summary>
/// 设置里的「回收站」页：列出 <c>trash/</c> 里的动作、操作指南、空壳、孤儿图、速记附件与其它杂项，
/// 让用户看得见、搜得到、分得清、该救的能救。
/// </summary>
/// <remarks>
/// <para>
/// 列表由本页直接读盘（<see cref="TrashStore.List"/>，只读）；恢复 / 彻底删除 / 清空经
/// <see cref="TrashBridge"/> 交给执行器——动作目录的属主在那边，恢复完它要立刻重读内存清单。
/// 主程序没连上时只让看和打开目录，按钮禁用并给一行说明，不假装删除成功。
/// </para>
/// <para>
/// 搜索 / 分类都在内存里的这一份 <see cref="TrashStore.List"/> 结果上做（不重复读盘）：
/// 顶部胶囊按种类收窄（计数跟着列表走），搜索框按名字 / Id / 批次 / 种类分词匹配。
/// </para>
/// <para>
/// 恢复只给动作和操作指南：空壳本来就没有 <c>action.json</c>；孤儿图放回去还是没人引用；
/// 速记单张图没有归属信息。这三类只显示 + 彻底删除。
/// </para>
/// </remarks>
public partial class TrashView : UserControl
{
    /// <summary>分类胶囊：key 对应 <see cref="FilterKey"/>；「速记」同时覆盖附件夹与多余图片。</summary>
    private static readonly (string Key, string Label)[] KindFilters =
    {
        ("all", "全部"),
        ("action", "动作"),
        ("guide", "操作指南"),
        ("shell", "空壳"),
        ("orphan", "孤儿图"),
        ("note", "速记"),
        ("other", "其它"),
    };

    private readonly ObservableCollection<TrashRow> _rows = new();
    private readonly Dictionary<string, Button> _chips = new();
    private readonly SearchDebounce _searchDebounce;
    private string? _signature;

    private List<TrashEntry> _entries = new();
    private string _anchor = "";
    private bool _online;
    private string _filter = "all";
    private bool _busy;

    public TrashView()
    {
        InitializeComponent();
        TrashList.ItemsSource = _rows;
        _searchDebounce = new SearchDebounce(150, ApplyFilter);

        // 分类胶囊只建一次：计数每次 Reload 更新，点哪一颗就只看哪一类。
        foreach ((string key, string label) in KindFilters)
        {
            var chip = new Button
            {
                Style = (Style)FindResource("DateChip"),
                Content = label,
                CommandParameter = key,
                ToolTip = key == "all" ? "显示全部" : $"只看「{label}」",
            };
            chip.Click += KindChip_Click;
            KindChips.Items.Add(chip);
            _chips[key] = chip;
        }

        // 切到这一页才读盘（其余设置页不该为它付代价）；切回来重新读一遍，别处刚删的动作 / 指南
        // 可能已经进了 trash。行在下一帧补上（页面先出来）。
        Loaded += (_, _) => { if (IsVisible) DeferredFill.AfterPaint(this, Reload); };
        IsVisibleChanged += (_, e) => { if (e.NewValue is true) DeferredFill.AfterPaint(this, Reload); };
    }

    /// <summary>重新读一遍 <c>trash/</c>（切到这一页 / 点刷新 / 操作完都调）。</summary>
    public void Reload()
    {
        _searchDebounce.Cancel();
        string anchor = ConfigStore.Anchor;
        var entries = TrashStore.List(anchor, id => ActionRegistry.FindById(id)?.Name);
        bool online = TrashBridge.CanOperate;

        string signature = anchor + "|" + online + "\n" + string.Join("\n", entries.Select(e =>
            $"{e.Batch}:{e.Kind}:{e.RelativePath}:{e.Title}:{e.SizeBytes}:{e.FileCount}:{e.DeletedAt.Ticks}:{e.RemainingDays}"));
        if (signature == _signature) return;
        _signature = signature;

        _anchor = anchor;
        _entries = entries;
        _online = online;

        UpdateKindChips();
        ApplyFilter();
    }

    private void KindChip_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.CommandParameter is not string key || key == _filter) return;

        _filter = key;
        _searchDebounce.Cancel();
        UpdateKindChips();
        ApplyFilter();
    }

    private void Search_TextChanged(object sender, TextChangedEventArgs e) => _searchDebounce.Signal();

    /// <summary>把当前分类 + 搜索词套到内存里的那一份列表上，重建行与汇总。</summary>
    private void ApplyFilter()
    {
        string[] tokens = QueryTokens(SearchBox.Text);
        var filtered = _entries.Where(entry => MatchesKind(entry) && MatchesText(entry, tokens)).ToList();

        _rows.Clear();
        long total = 0;
        foreach (TrashEntry entry in filtered)
        {
            total += entry.SizeBytes;
            _rows.Add(new TrashRow(entry, _anchor, _online));
        }

        int all = _entries.Count;
        int shown = filtered.Count;
        string size = FormatSize(total);
        string keep = $"（保留 {TrashStore.KeepDays} 天）";
        CountText.Text = all == 0 ? ""
            : shown == all ? $"共 {all} 项 · {size}{keep}"
            : $"显示 {shown} / {all} 项 · {size}{keep}";

        bool empty = shown == 0;
        TrashList.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        EmptyHint.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        EmptyHint.Text = all == 0
            ? "回收站是空的。删除的动作 / 操作指南，以及清理出来的孤儿图和速记附件，都会先到这里。"
            : "没有匹配的项：换个分类，或把搜索框清空。";
        EmptyButton.IsEnabled = _online && all > 0;
        OfflineText.Visibility = !_online && all > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateKindChips()
    {
        foreach ((string key, string label) in KindFilters)
        {
            int count = key == "all" ? _entries.Count : _entries.Count(entry => FilterKey(entry.Kind) == key);
            Button chip = _chips[key];
            chip.Content = $"{label} {count}";
            // DateChip 用 Tag="Selected" 画选中态；分类 key 放在 CommandParameter 里，互不占用。
            chip.Tag = key == _filter ? "Selected" : null;
        }
    }

    private bool MatchesKind(TrashEntry entry) => _filter == "all" || FilterKey(entry.Kind) == _filter;

    private static bool MatchesText(TrashEntry entry, string[] tokens)
    {
        if (tokens.Length == 0) return true;

        string haystack = SettingsSearch.Normalize(
            $"{entry.Title} {entry.RelativePath} {entry.Batch} {KindLabel(entry.Kind)}");
        return tokens.All(token => haystack.Contains(token, StringComparison.Ordinal));
    }

    private static string[] QueryTokens(string? text)
    {
        string normalized = SettingsSearch.Normalize(text);
        return normalized.Length == 0
            ? Array.Empty<string>()
            : normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    private static string FilterKey(TrashEntryKind kind) => kind switch
    {
        TrashEntryKind.Action => "action",
        TrashEntryKind.Guide => "guide",
        TrashEntryKind.EmptyShell => "shell",
        TrashEntryKind.OrphanFiles => "orphan",
        TrashEntryKind.NoteFiles or TrashEntryKind.NoteImages => "note",
        _ => "other",
    };

    private static string KindLabel(TrashEntryKind kind) => kind switch
    {
        TrashEntryKind.Action => "动作",
        TrashEntryKind.Guide => "操作指南",
        TrashEntryKind.EmptyShell => "空壳",
        TrashEntryKind.OrphanFiles => "孤儿图",
        TrashEntryKind.NoteFiles => "速记",
        TrashEntryKind.NoteImages => "速记 图片",
        _ => "其它",
    };

    private void Refresh_Click(object sender, RoutedEventArgs e) => Reload();

    private void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || (sender as Button)?.Tag is not TrashRow row) return;

        bool restored;
        _busy = true;
        try
        {
            restored = TrashBridge.Restore(row.Entry.Batch, row.Entry.RelativePath, out string? error);
            if (restored)
            {
                string hint = row.Entry.Kind == TrashEntryKind.Action
                    ? "；快捷键 / 面板 / 触发绑定要重新设置"
                    : "";
                ToastService.Show($"已恢复「{row.Entry.Title}」{hint}", "回收站", 3600);
            }
            else
            {
                ConfirmDialog.Info(Window.GetWindow(this), "恢复失败", error ?? "未知原因");
            }
        }
        finally { _busy = false; }

        if (restored) Reload();
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || (sender as Button)?.Tag is not TrashRow row) return;

        if (!ConfirmDialog.Confirm(Window.GetWindow(this), "彻底删除",
                $"「{row.Entry.Title}」会从回收站永久删除，不能恢复。", danger: true, okText: "彻底删除"))
            return;

        bool deleted;
        _busy = true;
        try
        {
            deleted = TrashBridge.Delete(row.Entry.Batch, row.Entry.RelativePath, out string? error);
            if (deleted) ToastService.Show($"已彻底删除「{row.Entry.Title}」", "回收站", 2600);
            else ConfirmDialog.Info(Window.GetWindow(this), "彻底删除失败", error ?? "未知原因");
        }
        finally { _busy = false; }

        if (deleted) Reload();
    }

    private void Empty_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _rows.Count == 0) return;

        if (!ConfirmDialog.Confirm(Window.GetWindow(this), "清空回收站",
                $"回收站里的 {_rows.Count} 项会永久删除，不能恢复。", danger: true, okText: "清空"))
            return;

        bool emptied;
        _busy = true;
        try
        {
            emptied = TrashBridge.Empty(out int batches, out string? error);
            if (emptied) ToastService.Show($"已清空回收站（{batches} 个批次）", "回收站", 3200);
            else ConfirmDialog.Info(Window.GetWindow(this), "清空失败", error ?? "未知原因");
        }
        finally { _busy = false; }

        if (emptied) Reload();
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string root = TrashStore.Root(ConfigStore.Anchor);
            Directory.CreateDirectory(root);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{root}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ConfirmDialog.Info(Window.GetWindow(this), "打开回收站目录失败", ex.Message);
        }
    }

    private void Reveal_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not TrashRow row || row.FullPath.Length == 0) return;

        try
        {
            string args = Directory.Exists(row.FullPath)
                ? $"\"{row.FullPath}\""
                : $"/select,\"{row.FullPath}\"";
            Process.Start(new ProcessStartInfo("explorer.exe", args) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ConfirmDialog.Info(Window.GetWindow(this), "打开位置失败", ex.Message);
        }
    }

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024) return bytes + " B";
        double kb = bytes / 1024.0;
        if (kb < 1024) return $"{kb:0.#} KB";
        double mb = kb / 1024.0;
        return mb < 1024 ? $"{mb:0.#} MB" : $"{mb / 1024.0:0.##} GB";
    }

    /// <summary>列表一行：把 <see cref="TrashEntry"/> 翻译成界面上看得懂的字段。</summary>
    private sealed class TrashRow
    {
        public TrashRow(TrashEntry entry, string anchor, bool canOperate)
        {
            Entry = entry;
            CanOperate = canOperate;
            KindText = entry.Kind switch
            {
                TrashEntryKind.Action => "动作",
                TrashEntryKind.Guide => "操作指南",
                TrashEntryKind.EmptyShell => "空壳",
                TrashEntryKind.OrphanFiles => "孤儿图",
                TrashEntryKind.NoteFiles => "速记附件",
                TrashEntryKind.NoteImages => "速记图片",
                _ => "其它",
            };
            KindKey = entry.Kind switch
            {
                TrashEntryKind.Action => "action",
                TrashEntryKind.Guide => "guide",
                TrashEntryKind.EmptyShell => "shell",
                TrashEntryKind.OrphanFiles => "orphan",
                TrashEntryKind.NoteFiles or TrashEntryKind.NoteImages => "note",
                _ => "other",
            };

            Title = entry.Title.Length > 0 ? entry.Title : entry.RelativePath;
            string expiry = entry.RemainingDays <= 0 ? "即将清理" : $"剩 {entry.RemainingDays} 天";
            Meta = $"删除于 {entry.DeletedAt:yyyy-MM-dd HH:mm} · {expiry}";
            SizeText = entry.FileCount > 1
                ? $"{FormatSize(entry.SizeBytes)} · {entry.FileCount} 个文件"
                : FormatSize(entry.SizeBytes);
            RestoreVisibility = entry.CanRestore ? Visibility.Visible : Visibility.Collapsed;
            FullPath = TrashStore.PathOf(anchor, entry);
        }

        public TrashEntry Entry { get; }
        public bool CanOperate { get; }
        public string KindText { get; }
        public string KindKey { get; }
        public string Title { get; }
        public string Meta { get; }
        public string SizeText { get; }
        public Visibility RestoreVisibility { get; }
        public string FullPath { get; }
    }
}
