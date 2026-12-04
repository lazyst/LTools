using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using LTools.Core;
using LTools.Native;

namespace LTools.Views;

/// <summary>
/// 设置里的「关于」页，以及底部操作栏左侧的版本号入口（导航 <c>Tag="about"</c>）。
/// </summary>
/// <remarks>
/// 版本 / 运行时 / 数据目录在窗口生命周期内不会变，构造期填一次；诊断信息只在点「复制」时现拼。
/// 链接与目录都走 <see cref="ProcessStartInfo.UseShellExecute"/>，失败只记日志、不弹窗打断。
/// </remarks>
public partial class ConfigHelperWindow
{
    private const string RepoUrl = "https://github.com/lazyst/LTools";
    private const string ChangelogUrl = RepoUrl + "/blob/master/CHANGELOG.md";
    private const string ReleasesUrl = RepoUrl + "/releases/latest";

    private DispatcherTimer? _aboutCopyTimer;

    /// <summary>当前程序集版本（三段，如 2.6.29）；四段版本号在界面上没意义。</summary>
    private static string AboutVersion =>
        typeof(ConfigHelperWindow).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    private static string BuildKind =>
#if DEBUG
        "Debug";
#else
        "Release";
#endif

    private void PopulateAbout()
    {
        AboutVersionButton.Content = "LTools " + AboutVersion;
        AboutVersionText.Text = "v" + AboutVersion;
        AboutBuildText.Text = $"{BuildKind} · {RuntimeInformation.FrameworkDescription} · " +
                              RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
        AboutDataDirText.Text = AppPaths.DataRoot;
    }

    /// <summary>底部操作栏左侧的版本号：选中并切到「关于」页（不依赖 Popup / 搜索的状态）。</summary>
    private void AboutVersion_Click(object sender, RoutedEventArgs e) => NavigateTo("about");

    private void AboutCopy_Click(object sender, RoutedEventArgs e)
    {
        string text = string.Join(Environment.NewLine,
            $"LTools v{AboutVersion}（{BuildKind}）",
            $"系统: {RuntimeInformation.OSDescription} · {(Environment.Is64BitProcess ? "64 位" : "32 位")}",
            $"运行时: {RuntimeInformation.FrameworkDescription}",
            $"权限: {(Elevation.IsElevated ? "管理员" : "普通")}",
            $"数据目录: {AppPaths.DataRoot}");

        bool ok = NativeClipboard.SetText(text);
        AboutCopyHint.Text = ok ? "已复制到剪贴板，粘贴给维护者即可" : "复制失败，稍后再试";
        AboutCopyHint.Visibility = Visibility.Visible;

        // 3 秒后收起提示；连点只保留最后一条计时，别叠出多个。
        _aboutCopyTimer?.Stop();
        _aboutCopyTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _aboutCopyTimer.Tick += (_, _) =>
        {
            _aboutCopyTimer?.Stop();
            AboutCopyHint.Visibility = Visibility.Collapsed;
        };
        _aboutCopyTimer.Start();
    }

    private void AboutOpenDataDir_Click(object sender, RoutedEventArgs e) => OpenShellTarget(AppPaths.DataRoot);

    private void AboutOpenRepo_Click(object sender, RoutedEventArgs e) => OpenShellTarget(RepoUrl);

    private void AboutOpenChangelog_Click(object sender, RoutedEventArgs e) => OpenShellTarget(ChangelogUrl);

    private void AboutOpenReleases_Click(object sender, RoutedEventArgs e) => OpenShellTarget(ReleasesUrl);

    /// <summary>目录 / 网址都交给系统默认程序；打不开只记日志，不在设置页弹窗。</summary>
    private static void OpenShellTarget(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLog.Warn("Settings.About", "打开失败：" + ex.Message);
        }
    }
}
