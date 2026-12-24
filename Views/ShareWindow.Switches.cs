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

/// <summary>ShareWindow 的「开关与页签」部分。</summary>
public partial class ShareWindow : Window
{
    // ============ 开关 ============

    private void ResetToken_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmDialog.Confirm(this, "重置令牌？",
                "旧地址将立即失效，已发出的链接需要重新扫码。", danger: true, okText: "重置")) return;

        ShareOptions current = ShareServer.Options;
        ApplyOptions(Clone(current, token: ShareOptions.NewToken(), inbound: InboundOf()));
    }

    /// <summary>界面上选中的「接收」档位（分段还没回填时以配置为准）。</summary>
    private ShareInbound InboundOf()
    {
        if (InboundBlockTab is { IsChecked: true }) return ShareInbound.block;
        if (InboundConfirmTab is { IsChecked: true }) return ShareInbound.confirm;
        if (InboundAllowTab is { IsChecked: true }) return ShareInbound.allow;
        return ShareServer.Options.Inbound;
    }

    private void InboundSegment_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingInbound) return;
        if (sender is not RadioButton { IsChecked: true } picked) return;
        ShareInbound inbound = picked == InboundBlockTab ? ShareInbound.block
            : picked == InboundConfirmTab ? ShareInbound.confirm
            : ShareInbound.allow;
        if (inbound == ShareServer.Options.Inbound) return;

        ApplyOptions(Clone(ShareServer.Options, inbound: inbound));
    }

    private void Toggle_Click(object sender, RoutedEventArgs e) =>
        ApplyOptions(Clone(ShareServer.Options, running: !ShareServer.IsRunning, inbound: InboundOf()));

    private void Token_Click(object sender, RoutedEventArgs e)
    {
        ShareOptions current = ShareServer.Options;
        bool required = TokenCheck.IsChecked == true;

        ShareOptions next = Clone(current, inbound: InboundOf());
        next.RequireToken = required;
        if (required && string.IsNullOrEmpty(next.Token)) next.Token = ShareOptions.NewToken();

        ApplyOptions(next);
    }

    // ============ 页签 ============

    /// <summary>页签：发送 / 接收（默认接收）。</summary>
    private void ViewTab_Changed(object sender, RoutedEventArgs e)
    {
        if (OutView == null || InView == null) return;
        bool showOut = OutTab.IsChecked == true;
        OutView.Visibility = showOut ? Visibility.Visible : Visibility.Collapsed;
        InView.Visibility = showOut ? Visibility.Collapsed : Visibility.Visible;
    }

    private void GoInbound_Click(object sender, RoutedEventArgs e)
    {
        MainTabs.SelectedIndex = 0;
        RadioButton current = InboundOf() switch
        {
            ShareInbound.confirm => InboundConfirmTab,
            ShareInbound.block => InboundBlockTab,
            _ => InboundAllowTab,
        };
        current.Focus();
    }

    // ============ 主机昵称 ============

    private void LocalNameBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        SaveLocalName();
    }

    private void SaveLocalName_Click(object sender, RoutedEventArgs e) => SaveLocalName();

    private void SaveLocalName()
    {
        string raw = LocalNameBox.Text.Trim();
        if (raw.Length > ShareOptions.DeviceNameMaxLength)
        {
            string message = $"昵称最多 {ShareOptions.DeviceNameMaxLength} 个字符";
            LocalNameHint.Text = message;
            ToastService.Show(message, "主机昵称", 3000, ToastKind.error);
            return;
        }
        if (raw.Any(char.IsControl))
        {
            string message = "昵称不得包含控制字符";
            LocalNameHint.Text = message;
            ToastService.Show(message, "主机昵称", 3000, ToastKind.error);
            return;
        }

        string cleaned = ShareOptions.CleanDeviceName(raw, "");
        ShareServer.SetDeviceName(cleaned);
        SettingsStore.Modify(file => file.Share = ShareServer.Options.Normalized());
        string resolved = ShareOptions.ResolveDeviceName(cleaned);
        LocalNameHint.Text = cleaned.Length == 0
            ? $"已恢复默认机器名：{resolved}"
            : $"已保存主机昵称：{resolved}";
        ToastService.Show($"主机昵称已设为「{resolved}」", "共享设置", 2600, ToastKind.success);
        _listSignature = "";
        Refresh();
    }

    private static ShareOptions Clone(ShareOptions source, string? token = null,
        bool? running = null, ShareInbound? inbound = null, string? inboxDir = null) => new()
    {
        Port = source.Port,
        Running = running ?? source.Running,
        Inbound = inbound ?? source.Inbound,
        InboxDir = inboxDir ?? source.InboxDir,
        MaxUploadBytes = source.MaxUploadBytes,
        RequireToken = source.RequireToken,
        Token = token ?? source.Token,
        DeviceName = source.DeviceName,
    };
}
