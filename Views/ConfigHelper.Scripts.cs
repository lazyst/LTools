using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using LTools.Core;
using LTools.Features.Script;

namespace LTools.Views;

/// <summary>
/// 设置 → 通用 → 「脚本」卡：「Python 脚本」默认用哪个解释器（空 = 自动）。
/// </summary>
/// <remarks>
/// <para>
/// 打开设置时**不做检测**（那要起好几个进程、几百毫秒起，违背「打开设置别卡鼠标」）；
/// 只按配置填两项，点「检测」才在后台扫一遍。第一项永远是「自动」，
/// 这样用户永远能退回去，不需要记住任何路径。
/// </para>
/// <para>
/// 保存走 <see cref="Settings.SetPythonInterpreter"/>（同步 <see cref="AppState.PythonInterpreter"/> + 只写 settings 域），
/// 动作单元与「检查语法」都读这份缓存，所以改完立刻生效。
/// </para>
/// </remarks>
public partial class ConfigHelperWindow
{
    private bool _loadingPython;

    /// <summary>把当前配置刷进下拉（不探测解释器，只列「自动」+ 已配置那条）。</summary>
    private void PopulatePython()
    {
        string configured = (AppState.PythonInterpreter ?? "").Trim();

        _loadingPython = true;
        try
        {
            PythonInterpreterCombo.Items.Clear();
            PythonInterpreterCombo.Items.Add(new ComboBoxItem { Content = AutoLabel, Tag = "" });
            if (configured.Length > 0)
                PythonInterpreterCombo.Items.Add(new ComboBoxItem { Content = configured, Tag = configured });
            PythonInterpreterCombo.SelectedIndex = configured.Length > 0 ? 1 : 0;
        }
        finally
        {
            _loadingPython = false;
        }

        RefreshPythonHint(null);
    }

    /// <summary>
    /// 提示行：说清「现在实际会用哪个」。<paramref name="detected"/> 非空时用探测到的版本号，
    /// 否则只报路径（不跑进程）。
    /// </summary>
    private void RefreshPythonHint(IReadOnlyList<PythonCandidate>? detected)
    {
        string configured = (AppState.PythonInterpreter ?? "").Trim();
        string VersionOf(string path) =>
            detected?.FirstOrDefault(c => string.Equals(c.Path, path, StringComparison.OrdinalIgnoreCase))?.Version ?? "";

        if (configured.Length > 0)
        {
            bool exists = System.IO.File.Exists(configured);
            string version = VersionOf(configured);
            PythonInterpreterHint.Text = exists
                ? (version.Length > 0
                    ? $"当前：指定的解释器（Python {version}）。步骤里的「解释器」留空就跟随它。"
                    : "当前：指定的解释器。步骤里的「解释器」留空就跟随它。")
                : "这个解释器文件已经不存在了：运行时会先按自动找（并在日志里留一条警告）。";
            return;
        }

        (string Exe, string Args)? auto = ScriptHost.ResolvePython(null, "");
        if (auto == null)
        {
            PythonInterpreterHint.Text = "自动：没找到 Python。装一个（python.org / winget install Python.Python.3），"
                + "或用「浏览…」指向已有的 python.exe。";
            return;
        }

        string autoVersion = VersionOf(auto.Value.Exe);
        string where = auto.Value.Args.StartsWith("-3", StringComparison.Ordinal) ? "py -3" : "PATH";
        PythonInterpreterHint.Text = autoVersion.Length > 0
            ? $"自动 → {auto.Value.Exe}（Python {autoVersion}，来自 {where}）。"
            : $"自动 → {auto.Value.Exe}（来自 {where}）。";

        if (detected != null && detected.Count > 1)
        {
            PythonInterpreterHint.Text += Environment.NewLine
                + $"这台机器上共找到 {detected.Count} 个，换一个需要包都装在那边的就用下拉选。";
        }
    }

    private void PythonInterpreter_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingPython || _initializing) return;
        if (PythonInterpreterCombo.SelectedItem is not ComboBoxItem item) return;

        Settings.SetPythonInterpreter(item.Tag as string ?? "");
        RefreshPythonHint(null);
    }

    /// <summary>「检测」：后台扫一遍（三个来源 + 逐个试跑拿版本），回来重建下拉。</summary>
    private async void DetectPython_Click(object sender, RoutedEventArgs e)
    {
        PythonDetectBtn.IsEnabled = false;
        PythonInterpreterHint.Text = "检测中…（会挨个试跑一下拿版本）";
        try
        {
            List<PythonCandidate> detected = await Task.Run(ScriptHost.DetectPython);
            FillPythonCandidates(detected);
            RefreshPythonHint(detected);
        }
        catch (Exception ex)
        {
            PythonInterpreterHint.Text = "检测失败：" + ex.Message;
            RefreshPythonHint(null);
        }
        finally
        {
            PythonDetectBtn.IsEnabled = true;
        }
    }

    /// <summary>直接挑一个 exe（venv / conda 里的）：选完立刻生效。</summary>
    private void BrowsePython_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择 python.exe",
            Filter = "Python 解释器|python.exe;python3.exe|可执行文件|*.exe",
            CheckFileExists = true,
        };

        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;

        string path = dialog.FileName;
        _loadingPython = true;
        try
        {
            // 已经列过就别重复加（同一条路径大小写不同也算同一条）。
            ComboBoxItem? existing = PythonInterpreterCombo.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(i => string.Equals(i.Tag as string, path, StringComparison.OrdinalIgnoreCase));
            if (existing == null)
            {
                existing = new ComboBoxItem { Content = path, Tag = path };
                PythonInterpreterCombo.Items.Add(existing);
            }

            PythonInterpreterCombo.SelectedItem = existing;
        }
        finally
        {
            _loadingPython = false;
        }

        Settings.SetPythonInterpreter(path);
        RefreshPythonHint(null);
    }

    /// <summary>用检测结果重建下拉：第一项永远是「自动」，已配置那条即使没被检测到也留着。</summary>
    private void FillPythonCandidates(IReadOnlyList<PythonCandidate> detected)
    {
        string configured = (AppState.PythonInterpreter ?? "").Trim();

        _loadingPython = true;
        try
        {
            PythonInterpreterCombo.Items.Clear();
            PythonInterpreterCombo.Items.Add(new ComboBoxItem { Content = AutoLabel, Tag = "" });

            int select = 0;
            foreach (PythonCandidate candidate in detected)
            {
                string label = candidate.Path
                    + (candidate.Version.Length > 0 ? $"　·　Python {candidate.Version}" : "　·　无法运行")
                    + $"（{candidate.Source}）";
                PythonInterpreterCombo.Items.Add(new ComboBoxItem { Content = label, Tag = candidate.Path });
                if (configured.Length > 0
                    && string.Equals(candidate.Path, configured, StringComparison.OrdinalIgnoreCase))
                    select = PythonInterpreterCombo.Items.Count - 1;
            }

            if (configured.Length > 0 && select == 0)
            {
                PythonInterpreterCombo.Items.Add(new ComboBoxItem
                {
                    Content = configured + "（没检测到，可能已被删掉）",
                    Tag = configured,
                });
                select = PythonInterpreterCombo.Items.Count - 1;
            }

            PythonInterpreterCombo.SelectedIndex = select;
        }
        finally
        {
            _loadingPython = false;
        }
    }

    private static string AutoLabel => "自动（PATH 上的 python，其次 py -3）";
}
