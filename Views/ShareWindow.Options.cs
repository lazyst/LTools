using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LTools.Config;
using LTools.Core;
using LTools.Core.Share;
using LTools.Features;
using LTools.Features.Units.Screen;

namespace LTools.Views;

/// <summary>ShareWindow 的「设置：就地改」部分。</summary>
public partial class ShareWindow : Window
{
    // ============ 设置：就地改 ============

    private void PortBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            CommitPort(notify: true);
            ComposeBox.Focus();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            PortBox.Text = ShareServer.Options.Port.ToString();
            SettingsHint.Visibility = Visibility.Collapsed;
            ComposeBox.Focus();
        }
    }

    private void ApplyPort_Click(object sender, RoutedEventArgs e) => CommitPort(notify: true);

    private void UploadBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncingLimit) return;
        _uploadDirty = true;
    }

    private void UploadBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            if (CommitUploadLimit(notify: true)) ComposeBox.Focus();
            else UploadBox.Focus();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            UploadErrorText.Visibility = Visibility.Collapsed;
            _uploadDirty = false;
            SyncUploadInputs(ShareServer.Options.MaxUploadBytes, force: true);
            ComposeBox.Focus();
        }
    }

    private void UploadUnit_Changed(object sender, SelectionChangedEventArgs e)
    {
        // 单位切换本身不落盘；但属于未应用编辑，定时刷新不能把它重置回去。
        if (_syncingLimit) return;
        _uploadDirty = true;
    }

    private void ApplyUpload_Click(object sender, RoutedEventArgs e) => CommitUploadLimit(notify: true);

    private void CommitPort(bool notify)
    {
        ShareOptions current = ShareServer.Options;
        string text = PortBox.Text.Trim();
        if (text == current.Port.ToString()) return;

        if (!int.TryParse(text, out int port) || port is < 1024 or > 65535)
        {
            PortBox.Text = current.Port.ToString();
            ShowSettingsHint("端口需为 1024–65535 之间的整数");
            if (notify) ToastService.Show("端口需为 1024–65535 之间的整数", "共享设置", 3000, ToastKind.error);
            return;
        }

        ShareOptions next = Clone(current);
        next.Port = port;
        ApplyOptions(next);
    }

    private bool CommitUploadLimit(bool notify)
    {
        ShareOptions current = ShareServer.Options;
        int unitIndex = UploadUnitCombo.SelectedIndex;
        string unit = unitIndex >= 0 && unitIndex < ShareOptions.UploadUnits.Count
            ? ShareOptions.UploadUnits[unitIndex]
            : "MB";
        if (!ShareOptions.TryParseUploadLimit(UploadBox.Text, unit, out long bytes, out string? error))
        {
            string reason = error ?? "上限不合法";
            UploadErrorText.Text = reason;
            UploadErrorText.Visibility = Visibility.Visible;
            if (notify) ToastService.Show(reason, "单文件上限", 3200, ToastKind.error);
            return false;
        }

        UploadErrorText.Visibility = Visibility.Collapsed;
        if (bytes == current.MaxUploadBytes)
        {
            _uploadDirty = false;
            SyncUploadInputs(bytes, force: true);
            if (notify)
                ToastService.Show($"单文件上限当前已为 {ShareOptions.DescribeUploadLimit(bytes)}", "共享设置", 2200, ToastKind.info);
            return true;
        }

        ShareOptions next = Clone(current);
        next.MaxUploadBytes = bytes;
        if (!ApplyOptions(next)) return false;
        _uploadDirty = false;
        SyncUploadInputs(bytes, force: true);
        return true;
    }

    private void UploadPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string raw } || !long.TryParse(raw, out long bytes))
        {
            ToastService.Show("无法读取预设值", "共享设置", 2800, ToastKind.error);
            return;
        }

        ShareOptions current = ShareServer.Options;
        UploadErrorText.Visibility = Visibility.Collapsed;
        if (bytes == current.MaxUploadBytes)
        {
            _uploadDirty = false;
            SyncUploadInputs(bytes, force: true);
            ToastService.Show($"单文件上限当前已为 {ShareOptions.DescribeUploadLimit(bytes)}", "共享设置", 2200, ToastKind.info);
            return;
        }

        ShareOptions next = Clone(current);
        next.MaxUploadBytes = bytes;
        if (ApplyOptions(next))
        {
            _uploadDirty = false;
            SyncUploadInputs(bytes, force: true);
        }
    }

    /// <summary>
    /// 保存并应用共享设置。启动 / 改端口失败时 <see cref="ShareServer.Apply"/> 已把旧配置与旧服务恢复，
    /// 这里不写盘并提示明确原因；成功才写设置并给成功反馈。
    /// </summary>
    private bool ApplyOptions(ShareOptions next)
    {
        if (_closed) return false;

        ShareOptions previous = ShareServer.Options.Normalized();
        bool inboxChanged = !string.Equals(previous.InboxDir, next.InboxDir, StringComparison.OrdinalIgnoreCase);
        if (inboxChanged)
        {
            // 换目录时把「接收」那组多选清掉：勾的是文件名，换目录后同名的是另一批文件。
            _batchIn = false;
            _pickedIn.Clear();
        }

        bool ok = ShareServer.Apply(next);
        if (!ok && next.Running)
        {
            string reason = ShareServer.LastError ?? "未知原因";
            string message = previous.Running
                ? $"启动失败：{reason}；已恢复原配置与原服务"
                : $"启动失败：{reason}";
            ShowSettingsHint(message);
            ToastService.Show(message, "共享服务", ToastService.LongMs, ToastKind.error, key: "share:apply");
            Refresh();
            return false;
        }

        ShareOptions saved = ShareServer.Options.Normalized();
        SettingsStore.Modify(file => file.Share = saved);
        SettingsHint.Visibility = Visibility.Collapsed;

        string success;
        if (!previous.Running && saved.Running)
        {
            string primary = Urls(previous).FirstOrDefault() ?? "";
            if (saved.Port != previous.Port) primary = ReplacePort(primary, saved.Port);
            success = primary.Length > 0 ? $"共享服务已启动：{primary}" : $"共享服务已启动（端口 {saved.Port}）";
        }
        else if (previous.Running && !saved.Running)
        {
            success = "共享服务已停止";
        }
        else if (saved.Port != previous.Port)
        {
            success = saved.Running
                ? $"端口已更改为 {saved.Port}，共享服务已重启"
                : $"端口已更改为 {saved.Port}";
        }
        else if (saved.MaxUploadBytes != previous.MaxUploadBytes)
        {
            success = $"单文件上限已设为 {ShareOptions.DescribeUploadLimit(saved.MaxUploadBytes)}";
        }
        else if (inboxChanged)
        {
            success = saved.InboxDir.Length == 0
                ? "接收目录已恢复为共享区默认 inbox"
                : "接收目录已更新";
        }
        else if (saved.Inbound != previous.Inbound)
        {
            success = $"接收方式已更改为「{ShareOptions.LabelInbound(saved.Inbound)}」";
        }
        else if (saved.RequireToken != previous.RequireToken)
        {
            success = saved.RequireToken ? "访问令牌已开启" : "访问令牌已关闭";
        }
        else
        {
            success = "设置已保存";
        }

        ToastService.Show(success, "共享设置", 2600, ToastKind.success, key: "share:apply");
        _listSignature = "";
        Refresh();
        return true;
    }

    private static string ReplacePort(string url, int port)
    {
        if (url.Length == 0) return url;
        try
        {
            var uri = new Uri(url);
            var builder = new UriBuilder(uri) { Port = port };
            return builder.Uri.ToString().TrimEnd('/');
        }
        catch
        {
            return url;
        }
    }

    private static IReadOnlyList<string> Urls(ShareOptions options)
    {
        IReadOnlyList<LanEndpoint> endpoints = ShareServer.Endpoints.Count > 0
            ? ShareServer.Endpoints
            : LanAddress.Candidates();
        string tokenPath = options.RequireToken ? "s/" + options.Token : "";
        return endpoints.Select(e => e.Url(options.Port) + tokenPath).ToList();
    }

    /// <summary>换「接收内容」存放目录（只暴露清单里登记的文件，不会把目录里的其它文件给浏览器）。</summary>
    private void ChooseInboxDir_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择接收目录",
            InitialDirectory = _store.InboxDir,
            Multiselect = false,
        };

        if (dialog.ShowDialog(this) != true) return;

        string folder = dialog.FolderName;
        string? problem = ShareStore.CheckInboxDir(folder);
        if (problem != null)
        {
            string message = $"无法写入该目录：{problem}";
            InboxSettingsHint.Text = message;
            InboxDirHint.Text = message;
            ToastService.Show(message, "接收目录", ToastService.LongMs, ToastKind.error);
            return;
        }

        ApplyOptions(Clone(ShareServer.Options, inboxDir: folder));
    }

    /// <summary>恢复默认：回共享区的 <c>inbox/</c>。</summary>
    private void ResetInboxDir_Click(object sender, RoutedEventArgs e)
    {
        if (ShareServer.Options.InboxDir.Length == 0)
        {
            ToastService.Show("接收目录已为共享区默认 inbox", "接收目录", 2200, ToastKind.info);
            return;
        }

        ApplyOptions(Clone(ShareServer.Options, inboxDir: ""));
    }

    private void ShowSettingsHint(string message)
    {
        SettingsHint.Text = message;
        SettingsHint.Visibility = Visibility.Visible;

        _hintTimer?.Stop();
        _hintTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _hintTimer.Tick += (_, _) =>
        {
            _hintTimer?.Stop();
            SettingsHint.Visibility = Visibility.Collapsed;
        };
        _hintTimer.Start();
    }

    private sealed class ShareItemRow : INotifyPropertyChanged
    {
        private bool _selected;

        public string Key { get; init; } = "";
        public string Path { get; init; } = "";
        public string Name { get; init; } = "";
        public string Glyph { get; init; } = "件";
        public string Meta { get; init; } = "";
        public string Body { get; init; } = "";
        public string Tip { get; init; } = "";
        public string Action1 { get; init; } = "";
        public string Action1Tip { get; init; } = "";
        public string Action2 { get; init; } = "";
        public string Action2Tip { get; init; } = "";
        public Visibility Action2Visibility { get; init; } = Visibility.Visible;
        public Visibility SaveVisibility { get; init; } = Visibility.Collapsed;
        public bool IsText { get; init; }
        public bool Stale { get; init; }
        public bool IsInbox { get; init; }

        /// <summary>批量管理时才露出勾选框（进 / 出模式会重建列表）。</summary>
        public Visibility PickVisibility { get; init; } = Visibility.Collapsed;

        /// <summary>是否被勾上（全选 / 单点都走它，勾选框按 INPC 跟上）。</summary>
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
    }

    private sealed class ShareUrlRow
    {
        public int Index { get; init; }
        public string Url { get; init; } = "";
        public string Token { get; init; } = "";
        public string Full { get; init; } = "";
        public bool Selected { get; init; }
        public string Mark { get; init; } = "";
    }

    /// <summary>文字条目铺正文（方案 B），其它还是单行。</summary>
    private sealed class ShareRowSelector : DataTemplateSelector
    {
        public DataTemplate Plain { get; init; } = null!;
        public DataTemplate Text { get; init; } = null!;

        public override DataTemplate SelectTemplate(object item, DependencyObject container) =>
            item is ShareItemRow { IsText: true } ? Text : Plain;
    }
}
