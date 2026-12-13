using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using LTools.Core;
using LTools.Features.Browser;

namespace LTools.Views;

/// <summary>ConfigHelperWindow 的「连接 · 浏览器连接」页：开关、默认值、安装 / 修复 / 卸载、打开扩展目录、检测连接。</summary>
public partial class ConfigHelperWindow
{
    private static readonly (string Value, string Label)[] BrowserChoices =
    {
        ("auto", "自动（最近连接）"),
        ("chrome", "Chrome"),
        ("edge", "Edge"),
        ("brave", "Brave"),
        ("vivaldi", "Vivaldi"),
        ("chromium", "Chromium"),
        ("firefox", "Firefox"),
    };

    private static readonly (string Value, string Label)[] BrowserInputModes =
    {
        ("auto", "自动（优先真实输入）"),
        ("synthetic", "合成事件（不弹调试提示）"),
        ("cdp", "调试协议（仅真实输入）"),
    };

    private void PopulateBrowser()
    {
        _initializing = true;
        try
        {
            BrowserEnabledBox.IsChecked = AppState.Browser.Enabled;

            if (BrowserDefaultBox.Items.Count == 0)
            {
                foreach ((string value, string label) in BrowserChoices)
                    BrowserDefaultBox.Items.Add(new ComboBoxItem { Content = label, Tag = value });
            }

            string current = AppState.Browser.DefaultBrowser;
            BrowserDefaultBox.SelectedItem = BrowserDefaultBox.Items
                .OfType<ComboBoxItem>()
                .FirstOrDefault(item => string.Equals(item.Tag as string, current,
                    StringComparison.OrdinalIgnoreCase))
                ?? BrowserDefaultBox.Items[0];

            if (BrowserInputModeBox.Items.Count == 0)
            {
                foreach ((string value, string label) in BrowserInputModes)
                    BrowserInputModeBox.Items.Add(new ComboBoxItem { Content = label, Tag = value });
            }

            string inputMode = AppState.Browser.InputMode;
            BrowserInputModeBox.SelectedItem = BrowserInputModeBox.Items
                .OfType<ComboBoxItem>()
                .FirstOrDefault(item => string.Equals(item.Tag as string, inputMode,
                    StringComparison.OrdinalIgnoreCase))
                ?? BrowserInputModeBox.Items[0];

            BrowserTimeoutBox.Text = AppState.Browser.DefaultTimeoutMs.ToString();
            BrowserAllowedHostsBox.Text = AppState.Browser.AllowedHosts;
            BrowserOpenBackgroundBox.IsChecked = AppState.Browser.OpenInBackground;
        }
        finally
        {
            _initializing = false;
        }

        RefreshBrowserStatus();
    }

    private void BrowserEnabled_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        Settings.SetBrowserEnabled(BrowserEnabledBox.IsChecked == true);
        RefreshBrowserStatus();
    }

    private void BrowserOpenBackground_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        Settings.SetBrowserOpenInBackground(BrowserOpenBackgroundBox.IsChecked == true);
    }

    private void BrowserDefault_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        if (BrowserDefaultBox.SelectedItem is not ComboBoxItem item) return;
        Settings.SetBrowserDefault(item.Tag as string ?? "auto");
    }

    private void BrowserInputMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        if (BrowserInputModeBox.SelectedItem is not ComboBoxItem item) return;
        Settings.SetBrowserInputMode(item.Tag as string ?? "auto");
    }

    private void BrowserTimeout_LostFocus(object sender, RoutedEventArgs e) => ApplyBrowserTimeout();

    private void BrowserTimeout_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Enter) return;
        ApplyBrowserTimeout();
        e.Handled = true;
    }

    private void ApplyBrowserTimeout()
    {
        if (_initializing) return;
        if (!int.TryParse(BrowserTimeoutBox.Text.Trim(), out int milliseconds))
        {
            BrowserTimeoutBox.Text = AppState.Browser.DefaultTimeoutMs.ToString();
            return;
        }

        Settings.SetBrowserTimeout(milliseconds);
        BrowserTimeoutBox.Text = AppState.Browser.DefaultTimeoutMs.ToString();
    }

    private void BrowserAllowedHosts_LostFocus(object sender, RoutedEventArgs e) => ApplyBrowserAllowedHosts();

    private void ApplyBrowserAllowedHosts()
    {
        if (_initializing) return;
        Settings.SetBrowserAllowedHosts(BrowserAllowedHostsBox.Text);
        BrowserAllowedHostsBox.Text = AppState.Browser.AllowedHosts;
    }

    private void BrowserInstall_Click(object sender, RoutedEventArgs e)
    {
        // 安装只写数据根 + HKCU，不碰浏览器自己的扩展数据库；在界面宿主里也能跑。
        BrowserInstallButton.IsEnabled = false;
        try
        {
            var installer = new BrowserInstaller();
            BrowserInstallResult result = installer.Install();
            string registered = result.Registered.Count == 0
                ? ""
                : "（" + string.Join(" / ", result.Registered) + "）";
            string warnings = result.Warnings.Count == 0
                ? ""
                : "；注意：" + string.Join(" / ", result.Warnings);
            ShowStatus("已复制扩展并注册 Native Host" + registered + warnings, ok: true);
            RefreshBrowserStatus();
        }
        catch (Exception ex)
        {
            ShowStatus("安装失败：" + ex.Message, ok: false);
        }
        finally
        {
            BrowserInstallButton.IsEnabled = true;
        }
    }

    private void BrowserOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        var installer = new BrowserInstaller();
        if (installer.OpenExtensionFolder())
            ShowStatus("已在资源管理器打开扩展目录：" + installer.ExtensionDir, ok: true);
        else
            ShowStatus("打不开扩展目录，请先点「安装 / 修复扩展」", ok: false);
    }

    private void BrowserOpenExtensions_Click(object sender, RoutedEventArgs e)
    {
        string browser = AppState.Browser.DefaultBrowser;
        bool opened = BrowserInstaller.OpenExtensionsPage(
            browser is "auto" or "" ? "chrome" : browser);

        if (!opened && browser is "auto" or "")
            opened = BrowserInstaller.OpenExtensionsPage("edge");

        if (opened)
        {
            ShowStatus("已打开扩展页；没看到扩展就点「加载已解压的扩展程序」", ok: true);
            return;
        }

        // 兜底文案跟着默认浏览器走：Firefox 的扩展页不是 chrome://extensions。
        string target = browser == "firefox"
            ? "about:debugging#/runtime/this-firefox"
            : "chrome://extensions";
        try { Clipboard.SetText(target); } catch { /* 剪贴板被占用 */ }
        ShowStatus("打不开扩展页，地址已复制到剪贴板：" + target, ok: false);
    }

    private void BrowserDetect_Click(object sender, RoutedEventArgs e) => RefreshBrowserStatus();

    private void BrowserUninstall_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(
            "卸载会删除 HKCU 里的 Native Host 注册和数据根里的扩展副本。\n" +
            "浏览器里已经加载的扩展还要到扩展页自己移除。继续？",
            "浏览器连接", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.OK) return;

        try
        {
            new BrowserInstaller().Uninstall(deleteExtension: true);
            ShowStatus("已卸载浏览器桥（浏览器里的扩展需自行移除）", ok: true);
            RefreshBrowserStatus();
        }
        catch (Exception ex)
        {
            ShowStatus("卸载失败：" + ex.Message, ok: false);
        }
    }

    private void RefreshBrowserStatus()
    {
        BrowserInstallStatus status = new BrowserInstaller().Status();
        string version = status.ExtensionVersion.Length == 0 ? "" : " v" + status.ExtensionVersion;
        string extension = status.ExtensionInstalled
            ? "扩展已复制" + version
            : "扩展还没安装 / 复制";
        // 数据根里的副本比随包版本旧：只提示「重新加载」不够——用户得先点「安装 / 修复扩展」换掉文件，
        // 浏览器里加载的才会变成新版本。
        string outdated = status.ExtensionInstalled &&
                          status.ExtensionVersion.Length > 0 &&
                          !string.Equals(status.ExtensionVersion, BrowserProtocol.ExtensionVersion,
                              StringComparison.OrdinalIgnoreCase)
            ? "（有新版本 v" + BrowserProtocol.ExtensionVersion + "，点「安装 / 修复扩展」）"
            : "";
        string registered = status.Registered.Count == 0
            ? "没有注册 Native Host"
            : "已注册 " + string.Join(" / ", status.Registered);

        string hosts = status.Hosts.Count == 0
            ? "浏览器还没连上"
            : "已连接 " + string.Join(" / ", status.Hosts
                .Select(host => host.Browser + (host.Profile.Length > 0 ? "（" + host.Profile + "）" : ""))
                .Distinct(StringComparer.OrdinalIgnoreCase));

        string stale = status.Hosts
            .Where(host => host.ExtensionVersion.Length > 0 &&
                           host.ExtensionVersion != BrowserProtocol.ExtensionVersion)
            .Select(host => host.ExtensionVersion)
            .Distinct(StringComparer.Ordinal)
            .ToArray() is { Length: > 0 } versions
            ? " · 扩展 v" + string.Join(" / ", versions) + " 需要到扩展页点「重新加载」"
            : "";

        BrowserStatusText.Text = extension + outdated + " · " + registered + " · " + hosts + stale +
                                 (AppState.Browser.Enabled ? "" : " · 当前禁止动作控制浏览器");
    }
}
