using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LTools.Core.Storage;
using LTools.Features;
using LTools.Features.Panel;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;

namespace LTools.Views.Controls;

/// <summary>
/// 图标选择器：60 个 Phosphor Regular 内置图标（20px，34×34 格子；360 右栏 9×7，窄容器自动换行）；
/// 简单动作目标类可额外打开「默认（目标图标）」页签；「自定义」页签列出 icons/ 里的自定义图标，
/// 支持选择、上传（SVG / PNG / ICO 规范化预览）与删除（引用保护）。
/// </summary>
/// <remarks>
/// 动作编辑器与简单动作的「更换图标…」共用这一份控件与样式，不复制两套自定义页。
/// </remarks>
public partial class IconPicker : UserControl
{
    /// <summary>当前选中的图标值；null = 无图标（渲染时回退默认图标，简单动作确定时回退种类默认）。</summary>
    public static readonly DependencyProperty SelectedIconProperty =
        DependencyProperty.Register(
            nameof(SelectedIcon), typeof(string), typeof(IconPicker),
            new FrameworkPropertyMetadata(default, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnSelectedIconChanged));

    public string? SelectedIcon
    {
        get => (string?)GetValue(SelectedIconProperty);
        set => SetValue(SelectedIconProperty, value);
    }

    /// <summary>选中值变化（含清空 / 切到目标默认 / 选自定义）时触发；动作编辑器与简单动作编辑器的预览行监听它。</summary>
    public event EventHandler? SelectedIconChanged;

    private readonly List<RadioButton> _cells = new();
    private readonly List<string> _names = new();
    private readonly List<CustomCell> _customCells = new();
    private bool _loading;
    private bool _built;

    private bool _showDefaultTab;
    private ActionIconRef _defaultIconRef;

    private bool _uploadOpen;
    private bool _busy;
    private IconImportResult? _pending;
    private string? _customNotice;
    private bool _customNoticeDanger;

    public IconPicker()
    {
        InitializeComponent();
        DefaultPreviewView.TargetStateChanged += (_, _) => UpdateDefaultPanelText();
        BuildCells();
        AllowDrop = true;
        PreviewDragOver += Picker_PreviewDragOver;
        PreviewDrop += Picker_PreviewDrop;
        _built = true;
        ApplyTabs();
        RefreshCustom();
        SyncCheck();
        Loaded += (_, _) => { if (!_uploadOpen && !_busy) RefreshCustom(); };
    }

    /// <summary>目标类简单动作才显示「默认（目标图标）」页签；动作编辑器 / 非目标简单动作保持不含默认页。</summary>
    public bool ShowDefaultTab
    {
        get => _showDefaultTab;
        set
        {
            if (_showDefaultTab == value) return;
            _showDefaultTab = value;
            ApplyTabs();
        }
    }

    /// <summary>默认页的图标引用（目标键 + 当前表单目标值）：用于 64px 预览与目标文件名。</summary>
    public ActionIconRef DefaultIconRef
    {
        get => _defaultIconRef;
        set
        {
            _defaultIconRef = value;
            RefreshDefaultPanel();
        }
    }

    private sealed class CustomCell
    {
        public string Sha16 { get; init; } = "";
        public bool Missing { get; init; }
        public required RadioButton Radio { get; init; }
        public required Button Delete { get; init; }
        public required Grid Host { get; init; }
        public string Reference => IconStore.ReferenceOf(Sha16);
    }

    // ============ 内置页 ============

    private void BuildCells()
    {
        foreach (string name in IconCatalog.Names)
        {
            _names.Add(name);
            var rb = new RadioButton
            {
                Style = (Style)Resources["IconCell"],
                Tag = ActionIconRef.FromKey(name),
                ToolTip = string.IsNullOrEmpty(IconCatalog.LabelOf(name))
                    ? $"图标：{name}"
                    : $"图标：{name} · {IconCatalog.LabelOf(name)}",
                Margin = new Thickness(1),
                Width = 34,
                Height = 34,
            };
            string captured = name;
            rb.Checked += (_, _) =>
            {
                if (_loading) return;
                _loading = true;
                try
                {
                    foreach (var other in _cells)
                        if (other != rb) other.IsChecked = false;
                }
                finally { _loading = false; }
                SelectedIcon = captured;
            };
            _cells.Add(rb);
        }

        foreach (var c in _cells) CellPanel.Children.Add(c);
    }

    // ============ 页签 ============

    private void ApplyTabs()
    {
        if (!_built) return;
        DefaultTab.Visibility = _showDefaultTab ? Visibility.Visible : Visibility.Collapsed;
        if (!_showDefaultTab)
        {
            DefaultTab.IsChecked = false;
            if (CustomTab.IsChecked != true) BuiltInTab.IsChecked = true;
        }
        else if (string.Equals(SelectedIcon, SimpleActions.TargetIcon, StringComparison.Ordinal))
        {
            DefaultTab.IsChecked = true;
        }

        SyncView();
    }

    private void DefaultTab_Checked(object sender, RoutedEventArgs e)
    {
        if (!_built) return;
        _uploadOpen = false;
        _pending = null;
        SyncView();
    }

    private void BuiltInTab_Checked(object sender, RoutedEventArgs e)
    {
        if (!_built) return;
        _uploadOpen = false;
        _pending = null;
        SyncView();
    }

    private void CustomTab_Checked(object sender, RoutedEventArgs e)
    {
        if (!_built) return;
        RefreshCustom();
        SyncView();
    }

    private void SyncView()
    {
        if (!_built) return;
        bool defaultPage = _showDefaultTab && DefaultTab.IsChecked == true;
        bool customPage = !defaultPage && CustomTab.IsChecked == true;
        DefaultPanel.Visibility = defaultPage ? Visibility.Visible : Visibility.Collapsed;
        CellPanel.Visibility = !defaultPage && !customPage ? Visibility.Visible : Visibility.Collapsed;
        CustomPageRoot.Visibility = customPage && !_uploadOpen ? Visibility.Visible : Visibility.Collapsed;
        UploadPanel.Visibility = customPage && _uploadOpen ? Visibility.Visible : Visibility.Collapsed;
        BuiltInBadge.Visibility = !defaultPage && !customPage ? Visibility.Visible : Visibility.Collapsed;
        CustomBadge.Visibility = customPage ? Visibility.Visible : Visibility.Collapsed;
        UploadFileButton.Visibility = customPage && !_uploadOpen ? Visibility.Visible : Visibility.Collapsed;
        ClearButton.Margin = customPage && !_uploadOpen ? new Thickness(6, 0, 0, 0) : new Thickness(0);
    }

    private void RefreshDefaultPanel()
    {
        if (!_built) return;
        DefaultPreviewView.IconRef = _defaultIconRef;
        UpdateDefaultPanelText();
    }

    private void UpdateDefaultPanelText()
    {
        string name = SimpleActions.TargetDisplayName(_defaultIconRef.Target);
        string text = DefaultPreviewView.TargetMissing || name.Length == 0
            ? "未找到目标，使用默认图标"
            : $"{name} · 跟随目标文件";
        DefaultNameText.Text = text;
        DefaultNameText.ToolTip = text;
    }

    private void DefaultCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _customNotice = null;
        UpdateCustomNotice();
        SelectedIcon = SimpleActions.TargetIcon;
        e.Handled = true;
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        _customNotice = null;
        UpdateCustomNotice();
        SelectedIcon = null;
    }

    // ============ 自定义页 ============

    private void RefreshCustom()
    {
        if (!_built) return;
        IReadOnlyList<IconFile> files = IconStore.List();
        CustomTabCount.Text = files.Count.ToString();

        CustomCellPanel.Children.Clear();
        _customCells.Clear();

        if (IconStore.TryParse(SelectedIcon, out string selectedSha)
            && !files.Any(f => string.Equals(f.Sha16, selectedSha, StringComparison.Ordinal)))
        {
            CustomCellPanel.Children.Add(BuildCustomCell(selectedSha, "", missing: true));
        }

        foreach (IconFile file in files)
            CustomCellPanel.Children.Add(BuildCustomCell(file.Sha16, file.DisplayName, missing: false));

        var plus = new Button
        {
            Style = (Style)Resources["CustomPlusCell"],
            ToolTip = "上传图标文件",
            Tag = "plus",
        };
        plus.Click += (_, _) => OpenUploadDropZone();
        CustomCellPanel.Children.Add(plus);

        CustomEmptyText.Visibility = files.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        CustomEmptyText.Text = "还没有自定义图标，点 ＋ 或底部「上传图标文件…」添加。";
        UpdateCustomNotice();
        UpdateCustomChecks();
    }

    private FrameworkElement BuildCustomCell(string sha16, string title, bool missing)
    {
        string reference = IconStore.ReferenceOf(sha16);
        var host = new Grid
        {
            Width = 36,
            Height = 36,
            Margin = new Thickness(1),
            Tag = sha16,
            ToolTip = missing
                ? $"图标文件缺失：{reference}（点右上角 × 清除引用）"
                : $"{title} · {reference}",
        };

        var rb = new RadioButton
        {
            Style = (Style)Resources["IconCell"],
            Tag = ActionIconRef.FromKey(missing ? IconCatalog.Missing : reference),
            Width = 34,
            Height = 34,
            Margin = new Thickness(1),
            GroupName = "IconPickerCustom",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var del = new Button
        {
            Style = (Style)Resources["CellDeleteButton"],
            Content = "×",
            ToolTip = missing ? "清除缺失图标引用" : "删除自定义图标",
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, -4, -4, 0),
            Visibility = Visibility.Collapsed,
        };
        Panel.SetZIndex(del, 2);

        var cell = new CustomCell { Sha16 = sha16, Missing = missing, Radio = rb, Delete = del, Host = host };
        _customCells.Add(cell);

        void UpdateDelete()
        {
            del.Visibility = host.IsMouseOver || rb.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        }

        rb.Checked += (_, _) =>
        {
            UpdateDelete();
            if (_loading) return;
            _customNotice = null;
            UpdateCustomNotice();
            SelectedIcon = reference;
        };
        rb.Unchecked += (_, _) => UpdateDelete();
        host.MouseEnter += (_, _) => UpdateDelete();
        host.MouseLeave += (_, _) => UpdateDelete();
        del.Click += (_, e) =>
        {
            e.Handled = true;
            DeleteCustom(cell);
        };

        host.Children.Add(rb);
        host.Children.Add(del);
        return host;
    }

    private void UpdateCustomChecks()
    {
        bool previous = _loading;
        _loading = true;
        try
        {
            foreach (CustomCell cell in _customCells)
            {
                bool selected = string.Equals(SelectedIcon, cell.Reference, StringComparison.Ordinal);
                cell.Radio.IsChecked = selected;
                cell.Delete.Visibility = cell.Host.IsMouseOver || selected ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        finally { _loading = previous; }
    }

    private void UpdateCustomNotice()
    {
        if (_customNotice == null || _customNotice.Length == 0)
        {
            CustomNoticeText.Visibility = Visibility.Collapsed;
            CustomNoticeText.Text = "";
            return;
        }

        CustomNoticeText.Text = _customNotice;
        CustomNoticeText.Foreground = (Brush)FindResource(_customNoticeDanger ? "DangerBrush" : "SecondaryTextBrush");
        CustomNoticeText.Visibility = Visibility.Visible;
    }

    private void SetCustomNotice(string text, bool danger)
    {
        _customNotice = text;
        _customNoticeDanger = danger;
        UpdateCustomNotice();
    }

    private void DeleteCustom(CustomCell cell)
    {
        if (cell.Missing)
        {
            if (string.Equals(SelectedIcon, cell.Reference, StringComparison.Ordinal)) SelectedIcon = null;
            RefreshCustom();
            return;
        }

        try
        {
            IconStore.Delete(cell.Sha16);
            if (string.Equals(SelectedIcon, cell.Reference, StringComparison.Ordinal)) SelectedIcon = null;
            SetCustomNotice("已移入回收站（保留 30 天）", danger: false);
            RefreshCustom();
        }
        catch (InvalidOperationException ex)
        {
            SetCustomNotice(ex.Message, danger: true);
        }
        catch (Exception ex)
        {
            SetCustomNotice("删除失败：" + ex.Message, danger: true);
        }
    }

    // ============ 上传流程 ============

    private void Picker_PreviewDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private void Picker_PreviewDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return;
        e.Handled = true;
        _ = PrepareUploadAsync(files[0]);
    }

    private async void UploadFileButton_Click(object sender, RoutedEventArgs e)
    {
        string? path = PickFile();
        if (path != null) await PrepareUploadAsync(path);
    }

    private async void DropZone_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        string? path = PickFile();
        if (path != null) await PrepareUploadAsync(path);
    }

    private string? PickFile()
    {
        var dlg = new OpenFileDialog
        {
            Title = "上传图标文件",
            Filter = "图标文件 (*.svg;*.png;*.ico)|*.svg;*.png;*.ico|所有文件 (*.*)|*.*",
            Multiselect = false,
            CheckFileExists = true,
        };
        return dlg.ShowDialog(Window.GetWindow(this)) == true ? dlg.FileName : null;
    }

    private void OpenUploadDropZone()
    {
        _pending = null;
        _uploadOpen = true;
        _customNotice = null;
        UploadDropZone.Visibility = Visibility.Visible;
        UploadErrorBox.Visibility = Visibility.Collapsed;
        UploadResultPanel.Visibility = Visibility.Collapsed;
        UploadIdleActions.Visibility = Visibility.Visible;
        UploadFileButton.IsEnabled = true;
        UpdateCustomNotice();
        SyncView();
    }

    /// <summary>拖放 / 选择文件后进入上传流程：后台校验并规范化，失败显示红框错误且不写图标库。</summary>
    internal async Task PrepareUploadAsync(string path)
    {
        if (_busy) return;
        _busy = true;
        _pending = null;
        _uploadOpen = true;
        _customNotice = null;
        UpdateCustomNotice();
        UploadDropZone.Visibility = Visibility.Visible;
        UploadErrorBox.Visibility = Visibility.Collapsed;
        UploadResultPanel.Visibility = Visibility.Collapsed;
        UploadIdleActions.Visibility = Visibility.Visible;
        UploadFileButton.IsEnabled = false;
        if (CustomTab.IsChecked != true) CustomTab.IsChecked = true;
        SyncView();

        try
        {
            IconImportResult result = await Task.Run(() => IconStore.PrepareImport(path));
            ShowUploadResult(result);
        }
        catch (Exception ex)
        {
            ShowUploadError(ex.Message);
        }
        finally
        {
            _busy = false;
            UploadFileButton.IsEnabled = true;
        }
    }

    private void ShowUploadResult(IconImportResult result)
    {
        _pending = result;
        BitmapSource? bitmap = DecodePreview(result.Png);
        UploadThumb.Source = bitmap;
        UploadPreview15.Source = bitmap;
        UploadPreview20.Source = bitmap;
        UploadPreview24.Source = bitmap;
        UploadPreview36.Source = bitmap;
        UploadNameText.Text = $"{result.SourceName} → {result.FileName}";
        UploadMetaText.Text = $"已转为 {result.Width}×{result.Height} PNG · {IconStore.FormatBytes(result.Png.Length)}" +
                              $"（源 {result.SourceFormat} · {IconStore.FormatBytes(result.InputBytes)}）";
        UploadRefText.Text = $"引用：{result.Reference}";
        UploadNoteText.Text = result.Note
                              ?? "SVG 导入时栅格化；ICO 取最大尺寸帧（建议 ≥ 32px）；非方形图标居中适配，四周留透明边。";
        UploadDropZone.Visibility = Visibility.Collapsed;
        UploadErrorBox.Visibility = Visibility.Collapsed;
        UploadResultPanel.Visibility = Visibility.Visible;
        UploadIdleActions.Visibility = Visibility.Collapsed;
    }

    private void ShowUploadError(string message)
    {
        _pending = null;
        UploadThumb.Source = null;
        UploadPreview15.Source = null;
        UploadPreview20.Source = null;
        UploadPreview24.Source = null;
        UploadPreview36.Source = null;
        UploadDropZone.Visibility = Visibility.Visible;
        UploadErrorText.Text = message;
        UploadErrorBox.Visibility = Visibility.Visible;
        UploadResultPanel.Visibility = Visibility.Collapsed;
        UploadIdleActions.Visibility = Visibility.Visible;
    }

    private void ShowUploadIdle()
    {
        _pending = null;
        UploadThumb.Source = null;
        UploadPreview15.Source = null;
        UploadPreview20.Source = null;
        UploadPreview24.Source = null;
        UploadPreview36.Source = null;
        UploadDropZone.Visibility = Visibility.Visible;
        UploadErrorBox.Visibility = Visibility.Collapsed;
        UploadResultPanel.Visibility = Visibility.Collapsed;
        UploadIdleActions.Visibility = Visibility.Visible;
    }

    private static BitmapSource? DecodePreview(byte[] png)
    {
        try
        {
            using var stream = new MemoryStream(png, writable: false);
            BitmapFrame frame = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat,
                BitmapCacheOption.OnLoad);
            frame.Freeze();
            return frame;
        }
        catch
        {
            return null;
        }
    }

    private void UploadRemove_Click(object sender, RoutedEventArgs e) => ShowUploadIdle();

    private void UploadCancel_Click(object sender, RoutedEventArgs e)
    {
        _pending = null;
        _uploadOpen = false;
        UploadErrorBox.Visibility = Visibility.Collapsed;
        UploadResultPanel.Visibility = Visibility.Collapsed;
        SyncView();
    }

    private async void UploadConfirm_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _pending == null) return;
        IconImportResult pending = _pending;
        if (!IconStore.Exists(pending.Sha16) && IconStore.List().Count >= IconStore.MaxCustomIcons)
        {
            ShowUploadError($"自定义图标已达上限（{IconStore.MaxCustomIcons} 个），请先删除不用的图标。");
            return;
        }

        _busy = true;
        UploadConfirmButton.IsEnabled = false;
        try
        {
            IconFile saved = await Task.Run(() => IconStore.Save(pending));
            _pending = null;
            _uploadOpen = false;
            _customNotice = null;
            RefreshCustom();
            SyncView();
            SelectedIcon = IconStore.ReferenceOf(saved.Sha16);
            UpdateCustomChecks();
        }
        catch (Exception ex)
        {
            ShowUploadError("保存图标失败：" + ex.Message);
        }
        finally
        {
            _busy = false;
            UploadConfirmButton.IsEnabled = true;
        }
    }

    // ============ 选中同步 ============

    private void SyncCheck()
    {
        if (!_built) return;
        _loading = true;
        try
        {
            for (int i = 0; i < _cells.Count; i++)
                _cells[i].IsChecked = (_names[i] == SelectedIcon);

            bool defaultSelected = _showDefaultTab
                && string.Equals(SelectedIcon, SimpleActions.TargetIcon, StringComparison.Ordinal);
            DefaultCheck.Visibility = defaultSelected ? Visibility.Visible : Visibility.Collapsed;
            DefaultCard.BorderBrush = (Brush)FindResource(defaultSelected ? "PrimaryBrush" : "BorderBrush");
            DefaultCard.Background = (Brush)FindResource(defaultSelected ? "SelectedBgBrush" : "SurfaceBrush");

            if (defaultSelected && DefaultTab.IsChecked != true)
            {
                // 程序化把 SelectedIcon 设成 target（例如打开已有默认图标的表单）时自动切回默认页。
                DefaultTab.IsChecked = true;
            }
            else if (!defaultSelected && IconStore.IsCustomLike(SelectedIcon) && CustomTab.IsChecked != true)
            {
                CustomTab.IsChecked = true;
            }
            else if (!defaultSelected && !IconStore.IsCustomLike(SelectedIcon)
                     && !string.IsNullOrWhiteSpace(SelectedIcon) && IconCatalog.Contains(SelectedIcon)
                     && BuiltInTab.IsChecked != true)
            {
                BuiltInTab.IsChecked = true;
            }

            UpdateCustomChecks();
            HintText.Text = SelectedIcon == null
                ? (_showDefaultTab ? "未选图标（确定时使用默认图标）" : "未选图标（将使用默认「应用」图标）")
                : defaultSelected
                    ? "已选图标：默认（目标图标）"
                    : $"已选图标：{SelectedIcon}";
        }
        finally { _loading = false; }
    }

    private static void OnSelectedIconChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var picker = (IconPicker)d;
        picker.SyncCheck();
        picker.SelectedIconChanged?.Invoke(picker, EventArgs.Empty);
    }
}
