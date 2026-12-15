using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LTools.Core;
using LTools.Features;
using LTools.Features.Guide;

namespace LTools.Views.Controls;

/// <summary>
/// 设置里的「操作指南」页：录制过的指南都在这里，随时打开、看目录、删掉。
/// </summary>
/// <remarks>
/// <para>
/// 结果窗（<see cref="Guide.GuideWindow"/>）是录完那一下弹出来的，**关掉以后就靠这一页找回来**——
/// 之前只能重新录一遍。列表直接读 <c>guides/</c>（每份一个目录，<c>guide.json</c> 是真源），
/// 所以提权进程里刚录完、宿主这边点「刷新」就能看到。
/// </para>
/// <para>
/// 页面在宿主里，删除 = <see cref="GuideStore.Delete"/> 把目录移进 <c>trash/&lt;时间戳&gt;/guides/</c>；
/// 打开指南走 <see cref="GuideWindows.Open"/>（宿主里直接开，提权进程经 <c>guide.open</c> 转过去）。
/// </para>
/// </remarks>
public partial class GuideLibraryView : UserControl
{
    private readonly ObservableCollection<GuideRow> _rows = new();
    private string? _signature;

    public GuideLibraryView()
    {
        InitializeComponent();
        GuideList.ItemsSource = _rows;

        // 切到这一页才读盘（设置里其它页不该为它付代价）；切回来重新读一遍，
        // 录制是另一个进程写的，页开着时列表可能已经过期。
        // 行在下一帧补上（页面先出来），重复触发只铺一遍。
        Loaded += (_, _) => { if (IsVisible) DeferredFill.AfterPaint(this, Reload); };
        IsVisibleChanged += (_, e) => { if (e.NewValue is true) DeferredFill.AfterPaint(this, Reload); };
    }

    /// <summary>重新读一遍 <c>guides/</c>（切到这一页 / 点「刷新」时调）。</summary>
    public void Reload()
    {
        var guides = GuideStore.List();
        string signature = string.Join("\n", guides.Select(g =>
        {
            long dirTicks = 0, jsonTicks = 0;
            try { dirTicks = Directory.GetLastWriteTimeUtc(GuideStore.DirOf(g.Id)).Ticks; } catch { }
            try { jsonTicks = File.GetLastWriteTimeUtc(GuideStore.JsonPath(g.Id)).Ticks; } catch { }
            return $"{g.Id}:{g.Title}:{g.DurationMs}:{g.Steps.Count}:{dirTicks}:{jsonTicks}";
        }));
        if (signature == _signature) return;
        _signature = signature;

        _rows.Clear();
        foreach (var dto in guides) _rows.Add(new GuideRow(dto));

        CountText.Text = guides.Count == 0 ? "" : $"共 {guides.Count} 份";
        EmptyHint.Visibility = guides.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => Reload();

    private void Record_Click(object sender, RoutedEventArgs e)
    {
        // 录制器在提权进程（钩子在那儿）：宿主里这一下会被转过去，别在本进程里起一份。
        ActionExecutor.RunRef("ltools.guide", 0, 0);
        ToastService.Show("开始录制：照常操作，点屏幕顶部的「结束」或按 Ctrl+Shift+F2 收尾",
            "操作指南", 3200);
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is GuideRow row) GuideWindows.Open(row.Id);
    }

    private void Reveal_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is GuideRow row) OpenInExplorer(GuideStore.DirOf(row.Id));
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not GuideRow row) return;

        bool ok = ConfirmDialog.Confirm(Window.GetWindow(this), "删除这份指南",
            $"「{row.Title}」的步骤、截图、导出的 md / html 都会移进回收站。",
            danger: true, okText: "删除");
        if (!ok) return;

        GuideStore.Delete(row.Id);
        Reload();
    }

    private void GuideList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // 双击行 = 打开；点在行内按钮上不算（那一下有它自己的事）。
        if (VisualTree.FindAncestor<Button>(e.OriginalSource as DependencyObject) != null) return;
        if (VisualTree.FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject) is not { } item) return;
        if (item.DataContext is GuideRow row) GuideWindows.Open(row.Id);
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(GuideStore.Root);
        OpenInExplorer(GuideStore.Root);
    }

    private static void OpenInExplorer(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch { /* 打不开就算了 */ }
    }
}

/// <summary>「操作指南」页里的一行：一份指南的名字 / 摘要 / 封面。</summary>
internal sealed class GuideRow
{
    private readonly GuideDto _dto;

    public GuideRow(GuideDto dto)
    {
        _dto = dto;
        Thumb = LoadThumb(Cover(dto));
    }

    public string Id => _dto.Id;

    public string Title => GuideDocument.Title(_dto);

    public string Meta
    {
        get
        {
            var parts = new List<string> { $"共 {_dto.Steps.Count} 步" };
            if (GuideDocument.When(_dto) is { Length: > 0 } when) parts.Add("录制于 " + when);
            if (GuideDocument.Duration(_dto.DurationMs) is { Length: > 0 } span) parts.Add("用时 " + span);
            if (_dto.Steps.All(s => s.Text.Trim().Length == 0) && _dto.Steps.Count > 0)
                parts.Add("还没写说明");
            return string.Join(" · ", parts);
        }
    }

    public ImageSource? Thumb { get; }

    public bool HasThumb => Thumb != null;

    /// <summary>第一张有图的步骤当封面。</summary>
    private static string? Cover(GuideDto dto)
    {
        var step = dto.Steps.FirstOrDefault(s => s.Image.Length > 0);
        return step == null ? null : GuideStore.ImagePath(dto.Id, step.Image);
    }

    /// <summary>按缩略图尺寸解码（几张 1080p 的整屏图按原分辨率读进来会白占内存）。</summary>
    private static ImageSource? LoadThumb(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;   // 读完就放开文件
            bitmap.DecodePixelWidth = 320;
            bitmap.UriSource = new Uri(path, UriKind.Absolute);
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;
        }
    }
}
