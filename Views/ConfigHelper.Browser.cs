using System;
using System.Linq;
using System.Windows;
using LTools.Core;
using LTools.Features.Browser;

namespace LTools.Views;

/// <summary>ConfigHelperWindow 的「浏览器自动化」页：开关、安装 / 修复、打开扩展目录、检测连接。</summary>
public partial class ConfigHelperWindow
{
    private void PopulateBrowser()
    {
        _initializing = true;
        try
        {
            BrowserEnabledBox.IsChecked = AppState.Browser.Enabled;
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

    private void BrowserDetect_Click(object sender, RoutedEventArgs e) => RefreshBrowserStatus();

    private void RefreshBrowserStatus()
    {
        BrowserInstallStatus status = new BrowserInstaller().Status();
        string extension = status.ExtensionInstalled
            ? "扩展已复制"
            : "扩展还没安装 / 复制";
        string registered = status.Registered.Count == 0
            ? "没有注册 Native Host"
            : "已注册 " + string.Join(" / ", status.Registered);

        string hosts = status.Hosts.Count == 0
            ? "浏览器还没连上"
            : "已连接 " + string.Join(" / ", status.Hosts
                .Select(host => host.Browser + (host.Profile.Length > 0 ? "（" + host.Profile + "）" : ""))
                .Distinct(StringComparer.OrdinalIgnoreCase));

        BrowserStatusText.Text = extension + " · " + registered + " · " + hosts +
                                 (AppState.Browser.Enabled ? "" : " · 当前禁止动作控制浏览器");
    }
}
