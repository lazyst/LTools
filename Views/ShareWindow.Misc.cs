using System.Collections.Generic;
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

/// <summary>ShareWindow 的「其它：地址 / 打开接收目录」部分。</summary>
public partial class ShareWindow : Window
{
    // ============ 地址与目录 ============

    /// <summary>测试可注入的浏览器启动器；null 时用系统默认程序打开地址。</summary>
    internal static Action<string>? UrlLauncher { get; set; }

    /// <summary>
    /// 打开右栏地址：只接受绝对 http / https 地址（地址由 <see cref="Urls"/> 生成）。
    /// <paramref name="launcher"/> 可注入以便断言，不真的打开浏览器。
    /// </summary>
    internal static bool TryOpenShareUrl(string? url, Action<string>? launcher, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(url))
        {
            error = "地址为空";
            return false;
        }
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri? uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            error = "仅支持打开 http / https 地址";
            return false;
        }

        string target = uri.AbsoluteUri;
        try
        {
            Action<string> open = launcher ?? UrlLauncher ?? (u =>
                Process.Start(new ProcessStartInfo(u) { UseShellExecute = true }));
            open(target);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private void OpenUrlFromUi(string? url)
    {
        if (TryOpenShareUrl(url, null, out string? error)) return;
        ToastService.Show("无法打开地址：" + error, "共享", ToastService.LongMs, ToastKind.error);
    }

    private void OpenUrlRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { CommandParameter: string url } && url.Length > 0)
        {
            OpenUrlFromUi(url);
        }
    }

    private void UrlBackupToggle_Click(object sender, RoutedEventArgs e)
    {
        _urlBackupOpen = !_urlBackupOpen;
        Refresh();
    }

    private void CopyUrlRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { CommandParameter: string url } && url.Length > 0)
        {
            Copy(url, "地址");
        }
    }

    /// <summary>点二维码 = 换下一条地址（多网卡时）。</summary>
    private void Qr_Click(object sender, MouseButtonEventArgs e) => CycleQr();

    private void CycleQr()
    {
        if (UrlList.ItemsSource is not IEnumerable<ShareUrlRow> rows) return;

        int count = rows.Count();
        if (count < 2) return;

        _qrIndex = (_qrIndex + 1) % count;
        Refresh();
    }

    private void QrZoom_Click(object sender, RoutedEventArgs e)
    {
        if (_qrZoomOpen) return;
        Refresh();
        _qrZoomOpen = true;
        QrZoomOverlay.Visibility = Visibility.Visible;
        FocusQrZoomClose();
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (_qrZoomOpen) FocusQrZoomClose();
        }));
    }

    private void FocusQrZoomClose()
    {
        QrZoomCloseBtn.Focus();
        Keyboard.Focus(QrZoomCloseBtn);
    }

    private void CloseQrZoom()
    {
        if (!_qrZoomOpen && QrZoomOverlay.Visibility != Visibility.Visible) return;
        _qrZoomOpen = false;
        QrZoomOverlay.Visibility = Visibility.Collapsed;
        QrZoomBtn.Focus();
        Keyboard.Focus(QrZoomBtn);
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (!_qrZoomOpen)
            {
                QrZoomBtn.Focus();
                Keyboard.Focus(QrZoomBtn);
            }
        }));
    }

    private void QrZoomClose_Click(object sender, RoutedEventArgs e) => CloseQrZoom();

    private void QrZoomBackdrop_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        CloseQrZoom();
    }

    private void QrZoomSwitch_Click(object sender, RoutedEventArgs e) => CycleQr();

    /// <summary>点某条地址行 / 地址文字 = 用它画二维码（不打开浏览器）。</summary>
    private void UrlRow_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: int index }) return;
        if (IsButtonSource(e.OriginalSource)) return;
        e.Handled = true;
        if (index == _qrIndex) return;

        _qrIndex = index;
        Refresh();
    }

    private static bool IsButtonSource(object? source)
    {
        DependencyObject? node = source as DependencyObject;
        while (node != null)
        {
            if (node is System.Windows.Controls.Primitives.ButtonBase) return true;
            node = node is Visual visual && VisualTreeHelper.GetParent(visual) is { } parent
                ? parent
                : LogicalTreeHelper.GetParent(node);
        }
        return false;
    }

    /// <summary>打开共享区根目录。</summary>
    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string path = _store.Root;
            if (!Directory.Exists(path))
            {
                ToastService.Show("共享区目录不存在：" + path, "共享目录", ToastService.LongMs, ToastKind.error);
                return;
            }

            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ToastService.Show("无法打开共享目录：" + ex.Message, "共享目录", ToastService.LongMs, ToastKind.error);
        }
    }

    private void OpenInboxDir_Click(object sender, RoutedEventArgs e) => OpenInboxDir();

    /// <summary>打开「接收目录」：不存在先重建，失败给出明确原因。</summary>
    private void OpenInboxDir()
    {
        if (!EnsureInboxDirectory(out string path, out string error))
        {
            ToastService.Show("无法打开接收目录：" + error, "接收目录", ToastService.LongMs, ToastKind.error);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ToastService.Show("无法打开接收目录：" + ex.Message, "接收目录", ToastService.LongMs, ToastKind.error);
        }
    }

    /// <summary>确保当前 InboxDir 存在可打开（不存在就重建）；纯检查，便于冒烟验证重建。</summary>
    private bool EnsureInboxDirectory(out string path, out string error)
    {
        path = _store.InboxDir;
        error = "";
        try
        {
            Directory.CreateDirectory(path);
            Directory.CreateDirectory(_store.PartialDir);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}
