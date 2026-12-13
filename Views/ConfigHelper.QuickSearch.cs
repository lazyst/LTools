using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LTools.Core;
using LTools.Features;

namespace LTools.Views;

/// <summary>
/// 设置 → 通用 → 「快速搜索/打开」：搜索引擎、自定义地址模板、浏览器。
/// </summary>
/// <remarks>
/// <para>
/// 下拉与文本框失焦 / 回车即保存，没有「保存」按钮。引擎与模板一起经
/// <see cref="Settings.TrySetQuickSearch"/> 校验：自定义模板缺 <c>{q}</c> 或不是 http(s) 时
/// 在卡片里给红字且**不写盘**；运行时另有兜底（回退 Bing）。
/// </para>
/// <para>
/// 浏览器只存一个 exe 路径，空 = 系统默认。路径不存在也允许保存（可能稍后才装），
/// 运行时回退系统默认，卡片里给警告。
/// </para>
/// </remarks>
public partial class ConfigHelperWindow
{
    private bool _loadingQuickSearch;

    /// <summary>把运行期缓存刷进三个控件（不读磁盘）。</summary>
    private void PopulateQuickSearch()
    {
        QuickSearchSettings current = AppState.QuickSearch;

        _loadingQuickSearch = true;
        try
        {
            QuickSearchEngineCombo.SelectedIndex = EngineIndexOf(current.Engine);
            QuickSearchTemplateBox.Text = current.UrlTemplate;
            QuickSearchBrowserBox.Text = current.Browser;
        }
        finally
        {
            _loadingQuickSearch = false;
        }

        RefreshQuickSearchTemplateState();
        string? invalid = QuickSearchRules.TemplateError(current.Engine, current.UrlTemplate);
        ShowQuickSearchError(invalid == null ? null : "当前配置不合法，运行时会回退 Bing：" + invalid);
        RefreshQuickSearchBrowserHint();
    }

    private static int EngineIndexOf(string? engine) => QuickSearchRules.NormalizeEngine(engine) switch
    {
        QuickSearchRules.Google => 1,
        QuickSearchRules.Baidu => 2,
        QuickSearchRules.Custom => 3,
        _ => 0,
    };

    private string SelectedQuickSearchEngine() =>
        (QuickSearchEngineCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? QuickSearchRules.Bing;

    /// <summary>自定义才可编辑；其余引擎给一句「用内置地址」。</summary>
    private void RefreshQuickSearchTemplateState()
    {
        bool editable = QuickSearchRules.IsTemplateEditable(SelectedQuickSearchEngine());
        QuickSearchTemplateBox.IsEnabled = editable;
        QuickSearchTemplateHint.Text = editable
            ? "用 {q} 表示关键词，例如 https://www.google.com/search?q={q}。"
            : "仅「自定义」时可编辑；Bing / Google / 百度使用内置地址。";
    }

    private void QuickSearchEngine_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingQuickSearch || _initializing) return;
        RefreshQuickSearchTemplateState();
        SaveQuickSearch();
    }

    private void QuickSearchTemplate_LostFocus(object sender, RoutedEventArgs e)
    {
        if (!_loadingQuickSearch && !_initializing) SaveQuickSearch();
    }

    private void QuickSearchTemplate_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        SaveQuickSearch();
        e.Handled = true;
    }

    /// <summary>引擎 + 模板一起保存；非法自定义模板只给红字，不写盘。</summary>
    private bool SaveQuickSearch()
    {
        if (Settings.TrySetQuickSearch(SelectedQuickSearchEngine(), QuickSearchTemplateBox.Text, out string? error))
        {
            ShowQuickSearchError(null);
            return true;
        }

        ShowQuickSearchError("未保存：" + error
            + (QuickSearchRules.IsTemplateEditable(SelectedQuickSearchEngine())
                ? ""
                : "（切回「自定义」可修改搜索地址）"));
        return false;
    }

    private void ShowQuickSearchError(string? error)
    {
        QuickSearchErrorText.Text = error ?? "";
        QuickSearchErrorText.Visibility = string.IsNullOrEmpty(error) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void QuickSearchBrowser_LostFocus(object sender, RoutedEventArgs e)
    {
        if (!_loadingQuickSearch && !_initializing) SaveQuickSearchBrowser();
    }

    private void QuickSearchBrowser_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        SaveQuickSearchBrowser();
        e.Handled = true;
    }

    private void SaveQuickSearchBrowser()
    {
        Settings.SetQuickSearchBrowser(QuickSearchBrowserBox.Text);
        RefreshQuickSearchBrowserHint();
    }

    private void RefreshQuickSearchBrowserHint()
    {
        string path = QuickSearchBrowserBox.Text.Trim();
        if (path.Length == 0)
        {
            QuickSearchBrowserHint.Foreground = (Brush)FindResource("HintTextBrush");
            QuickSearchBrowserHint.Text = "不填浏览器就用系统默认。";
            return;
        }

        if (File.Exists(path))
        {
            QuickSearchBrowserHint.Foreground = (Brush)FindResource("HintTextBrush");
            QuickSearchBrowserHint.Text = "当前使用这个浏览器打开网址。";
            return;
        }

        QuickSearchBrowserHint.Foreground = (Brush)FindResource("WarningBrush");
        QuickSearchBrowserHint.Text = "这个文件不存在：可以保存，但运行时会回退到系统默认浏览器。";
    }

    private void QuickSearchBrowse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择浏览器",
            Filter = "浏览器|*.exe|可执行文件|*.exe|所有文件|*.*",
            CheckFileExists = true,
        };

        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;

        QuickSearchBrowserBox.Text = dialog.FileName;
        SaveQuickSearchBrowser();
    }
}
