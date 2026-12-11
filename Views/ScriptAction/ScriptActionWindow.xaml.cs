using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LTools.Config;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Scripting;
using LTools.Features;
using LTools.Features.Script;

namespace LTools.Views;

/// <summary>
/// 脚本动作窗口：一个动作只有 <c>script.action</c> 一步时，直接在这里写源码。
/// </summary>
/// <remarks>
/// <para>
/// 与主编辑器的内嵌源码视图是同一份数据（<see cref="ActionProgram"/>），也共用
/// <see cref="ScriptActionDocument"/> 的读写 / 签名同步：保存仍然是把源码写回步骤、按 <c>Main</c>
/// 重建参数，没有第二种动作模型。
/// </para>
/// <para>
/// 测试面板三个页：输出（轨迹 / 返回值）、变量变化（脚本写回的变量）、问题（行列 + 双击跳行）。
/// 窗口本身不落盘：保存只把 <see cref="Result"/> 交回调用方，由它走既有的
/// <c>ActionWrites.Add / Update</c>。
/// </para>
/// </remarks>
public partial class ScriptActionWindow : Window
{
    private readonly ActionProgram _program;
    private readonly string? _resourceRoot;
    private readonly ObservableCollection<VariableChangeRow> _changes = new();
    private readonly ObservableCollection<CSharpDiagnostic> _problems = new();

    private const string ResultVariable = "__lt_result";
    private bool _running;
    private bool _closingAfterSave;
    private bool _variablesRan;
    private double _editorFontSize = ScriptEditorFont.Default;
    private Value _lastValue = Value.Empty;
    private ICSharpCode.AvalonEdit.Search.SearchPanel? _search;

    internal ScriptActionWindow(ActionDto action, ActionProgram program, string? resourceRoot)
    {
        InitializeComponent();

        Action = action;
        _program = program;
        _resourceRoot = resourceRoot;

        Action.Program = program;
        Title = string.IsNullOrWhiteSpace(action.Name) ? "脚本动作" : action.Name + " — 脚本动作";
        TitleBox.Text = action.Name;
        DescriptionBox.Text = program.Description;
        VariablesList.ItemsSource = _changes;
        ProblemsList.ItemsSource = _problems;
        UpdateVariablesEmpty();
        UpdateProblemsEmpty();
        AutoScrollCheck.IsEnabled = TestTabs.SelectedIndex == 0;
        ApplyEditorFontSize(StoredEditorFontSize(), persist: false);

        Editor.Text = ScriptActionDocument.SourceOf(program, resourceRoot);
        Editor.TextChanged += (_, _) => UpdateHeaderInfo();
        Editor.IsReadOnly = ScriptActionDocument.IsFromFile(program);
        if (Editor.IsReadOnly)
            SetStatus("源码在「源码文件」里：这里只读，改代码请打开那个文件", hint: true);

        bool unlimited = ScriptActionDocument.TimeoutOf(program) <= 0;
        TimeoutBox.Text = unlimited ? "0" : (ScriptActionDocument.TimeoutOf(program) / 1000.0)
            .ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        UnlimitedCheck.IsChecked = unlimited;
        TimeoutBox.IsEnabled = !unlimited;

        UpdateHeaderInfo();
        Loaded += (_, _) => Editor.FocusEditor();
    }

    /// <summary>保存成功时由窗口带回（调用方据此写库）；取消为 null。</summary>
    internal ActionDto? Result { get; private set; }

    private ActionDto Action { get; }

    private void UpdateHeaderInfo()
    {
        if (Editor.IsReadOnly) return;

        ScriptSignature signature = ScriptSignature.Parse(Editor.Text ?? "");
        if (!signature.Ok)
        {
            SetStatus("源码有问题：" + string.Join("；", signature.Errors.Take(3)), hint: false);
            return;
        }

        var parameters = signature.EntryParams().Select(parameter =>
        {
            string type = parameter.Nullable ? parameter.TypeName + "?" : parameter.TypeName;
            return $"{parameter.Name}: {type}";
        }).ToList();

        string hint = parameters.Count == 0
            ? "Main 没有参数"
            : "参数：" + string.Join("，", parameters);
        if (signature.Menus.Count > 0)
            hint += "；菜单：" + string.Join("、", signature.Menus.Select(menu => menu.Title));
        SetStatus(hint, hint: true);
    }

    private void SetStatus(string text, bool hint)
    {
        StatusText.Text = text ?? "";
        StatusText.Foreground = hint
            ? (System.Windows.Media.Brush)FindResource("HintTextBrush")
            : (System.Windows.Media.Brush)FindResource("DangerBrush");
    }

    private int TimeoutMs()
    {
        if (UnlimitedCheck.IsChecked == true) return 0;
        return double.TryParse(TimeoutBox.Text, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out double seconds)
            ? (int)Math.Round(Math.Max(0, seconds) * 1000)
            : 60_000;
    }

    private void PushSource()
    {
        if (Editor.IsReadOnly) return;
        ScriptActionDocument.WriteSource(_program, Editor.Text);
        ScriptActionDocument.SetNumber(_program, "timeoutMs", TimeoutMs());
    }

    private void Timeout_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (UnlimitedCheck?.IsChecked != true) PushSource();
    }

    private void Unlimited_Click(object sender, RoutedEventArgs e)
    {
        bool unlimited = UnlimitedCheck.IsChecked == true;
        if (TimeoutBox != null) TimeoutBox.IsEnabled = !unlimited;
        if (unlimited && TimeoutBox != null) TimeoutBox.Text = "0";
        PushSource();
    }

    private void Problems_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ProblemsList.SelectedItem is not CSharpDiagnostic problem) return;
        if (Editor.IsReadOnly) return;

        int line = Math.Clamp(problem.Line, 1, Editor.Editor.Document.LineCount);
        int column = Math.Clamp(problem.Column, 1, Editor.Editor.Document.GetLineByNumber(line).Length + 1);
        int offset = Editor.Editor.Document.GetOffset(line, column);
        Editor.CaretIndex = offset;
        Editor.Editor.ScrollToLine(line);
        Editor.FocusEditor();
    }

    private void Search_Click(object sender, RoutedEventArgs e)
    {
        _search ??= ICSharpCode.AvalonEdit.Search.SearchPanel.Install(Editor.Editor);
        _search.Open();
    }

    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        if (Editor.Editor.CanUndo) Editor.Editor.Undo();
    }

    private void Redo_Click(object sender, RoutedEventArgs e)
    {
        if (Editor.Editor.CanRedo) Editor.Editor.Redo();
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = SettingsButton };
        menu.Items.Add(PermissionItem("继承 LTools（可调用动作 / 子动作）", "inherit"));
        menu.Items.Add(PermissionItem("普通权限（独立进程，仅文件与提示）", "normal"));
        menu.Items.Add(new Separator());
        var thread = new MenuItem { Header = "线程" };
        thread.Items.Add(ThreadItem("后台线程（推荐）", "background"));
        thread.Items.Add(ThreadItem("STA（COM / 剪贴板 / 对话框）", "sta"));
        thread.Items.Add(ThreadItem("MTA", "mta"));
        menu.Items.Add(thread);

        menu.Items.Add(new Separator());
        var font = new MenuItem { Header = "字号" };
        foreach (double size in ScriptEditorFont.Sizes)
            font.Items.Add(FontItem(size));
        menu.Items.Add(font);

        menu.Items.Add(new Separator());
        var folder = new MenuItem { Header = "打开动作数据目录" };
        folder.Click += (_, _) =>
        {
            try
            {
                System.IO.Directory.CreateDirectory(ActionDataDir());
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe",
                    $"\"{ActionDataDir()}\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                ConfirmDialog.Info(this, "打开动作数据目录", ex.Message);
            }
        };
        menu.Items.Add(folder);

        menu.IsOpen = true;
    }

    private string ActionDataDir()
    {
        string root = string.IsNullOrWhiteSpace(_resourceRoot) ? System.IO.Path.GetTempPath() : _resourceRoot!;
        return System.IO.Path.Combine(root, "data");
    }

    private void Permission_Click(string value)
    {
        ScriptActionDocument.SetArg(_program, "permission", value);
        SetStatus(value == "normal"
            ? "权限：普通权限（独立进程，仅文件与提示）"
            : "权限：继承 LTools（可调用动作 / 子动作）", hint: true);
    }

    private MenuItem PermissionItem(string header, string value)
    {
        string current = ScriptActionDocument.Arg(_program, "permission").Trim();
        if (current.Length == 0) current = "inherit";

        var item = new MenuItem
        {
            Header = header,
            IsCheckable = true,
            IsChecked = string.Equals(current, value, StringComparison.OrdinalIgnoreCase),
            StaysOpenOnClick = false,
            Tag = value,
        };
        item.Click += (_, _) => Permission_Click(value);
        return item;
    }

    private MenuItem ThreadItem(string header, string value)
    {
        string current = ScriptActionDocument.Arg(_program, "thread").Trim();
        if (current.Length == 0) current = "background";

        var item = new MenuItem
        {
            Header = header,
            IsCheckable = true,
            IsChecked = string.Equals(current, value, StringComparison.OrdinalIgnoreCase),
            Tag = value,
        };
        item.Click += (_, _) => ScriptActionDocument.SetArg(_program, "thread", value);
        return item;
    }

    private MenuItem FontItem(double size)
    {
        var item = new MenuItem
        {
            Header = size.ToString("0", System.Globalization.CultureInfo.InvariantCulture),
            IsCheckable = true,
            IsChecked = Math.Abs(size - _editorFontSize) < 0.01,
        };
        item.Click += (_, _) => SetEditorFontSize(size);
        return item;
    }

    /// <summary>记住的字号（<c>ui.json</c>；读不出来就用默认 16，不挡打开窗口）。</summary>
    internal static double StoredEditorFontSize()
    {
        try
        {
            return ScriptEditorFont.Normalize(UiStore.Read(ConfigStore.Anchor).ScriptEditorFontSize);
        }
        catch (Exception ex)
        {
            AppLog.Warn("ScriptAction", "读字号失败：" + ex.Message);
            return ScriptEditorFont.Default;
        }
    }

    /// <summary>代码区与输出同号；菜单 / 滚轮 / 快捷键都走这里，写的是同一个设置值。</summary>
    internal void SetEditorFontSize(double size) => ApplyEditorFontSize(size, persist: true);

    private void ApplyEditorFontSize(double size, bool persist)
    {
        _editorFontSize = ScriptEditorFont.Normalize(size);
        Editor.EditorFontSize = _editorFontSize;
        OutputBox.FontSize = _editorFontSize;
        if (!persist) return;

        try
        {
            UiStore.Modify(ConfigStore.Anchor, ui => ui.ScriptEditorFontSize = _editorFontSize);
        }
        catch (Exception ex)
        {
            // 记不住字号不是错误：这次照样用新字号，下次打开回到上一次记住的值。
            AppLog.Warn("ScriptAction", "记字号失败：" + ex.Message);
        }
    }

    /// <summary>Ctrl+加号 / 减号：整窗可用，按阶梯调字号。</summary>
    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;

        int step = e.Key switch
        {
            Key.OemPlus or Key.Add => 1,
            Key.OemMinus or Key.Subtract => -1,
            _ => 0,
        };
        if (step == 0) return;

        e.Handled = true;
        SetEditorFontSize(ScriptEditorFont.Step(_editorFontSize, step));
    }

    /// <summary>Ctrl+滚轮在代码区缩放；不用 Ctrl 时交给编辑器自己滚。</summary>
    private void Editor_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;

        e.Handled = true;
        SetEditorFontSize(ScriptEditorFont.Step(_editorFontSize, e.Delta > 0 ? 1 : -1));
    }

    private void Check_Click(object sender, RoutedEventArgs e)
    {
        PushSource();
        string source = ScriptActionDocument.SourceOf(_program, _resourceRoot);
        var problems = new List<CSharpDiagnostic>();

        ScriptSignature signature = ScriptSignature.Parse(source);
        problems.AddRange(signature.Errors.Select(error => new CSharpDiagnostic("LT1000", "error", 1, 1, error)));
        // 退役全局（ctx. / vars.）由下面的 CSharpRunner.Check 一起报，这里只查 lt 成员。
        problems.AddRange(LtUsage.CheckApi(source).Select(issue => new CSharpDiagnostic(
            "LT2000", issue.Blocking ? "error" : "warning", issue.Line, issue.Column, issue.Message)));

        if (signature.Ok)
        {
            string code = signature.Build(source, ProgramWalker.LiteralText(_program.Steps[0], "entry"));
            IReadOnlyList<string> references = ScriptCompiler.ParseReferences(
                ProgramWalker.LiteralText(_program.Steps[0], "references"));
            CSharpCheckResult result = CSharpRunner.Check(code, references, _resourceRoot);
            problems.AddRange(result.Diagnostics);
            ScriptCompiler.TrimAfterWork();
        }

        ShowProblems(problems);
        bool ok = problems.All(problem => !problem.Blocking);
        SetStatus(ok ? "检查通过（只编译，没有执行）" : "检查没通过：" + problems.Count, hint: !ok);
        TestTabs.SelectedIndex = 2;
    }

    private void ShowProblems(IEnumerable<CSharpDiagnostic> problems)
    {
        _problems.Clear();
        foreach (CSharpDiagnostic problem in problems.OrderBy(p => p.Line).ThenBy(p => p.Column))
            _problems.Add(problem);
        ProblemsTab.Header = _problems.Count == 0 ? "问题" : $"问题（{_problems.Count}）";
        UpdateProblemsEmpty();
    }

    /// <summary>问题页的空状态：空表时才显示「没有发现问题」。</summary>
    private void UpdateProblemsEmpty() =>
        ProblemsEmpty.Visibility = _problems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    private void RunMenu_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = RunMenuButton };
        var run = new MenuItem { Header = "运行" };
        run.Click += (_, _) => Run_Click(sender, e);
        menu.Items.Add(run);

        var quiet = new MenuItem { Header = "运行（不记录变量变化）" };
        quiet.Click += (_, _) =>
        {
            CaptureVariablesCheck.IsChecked = false;
            Run_Click(sender, e);
        };
        menu.Items.Add(quiet);

        menu.IsOpen = true;
    }

    private void Run_Click(object sender, RoutedEventArgs e)
    {
        if (_running) return;
        PushSource();

        string source = ScriptActionDocument.SourceOf(_program, _resourceRoot);
        ScriptSignature signature = ScriptSignature.Parse(source);
        if (!signature.Ok)
        {
            ShowProblems(signature.Errors.Select(error =>
                new CSharpDiagnostic("LT1000", "error", 1, 1, error)));
            TestTabs.SelectedIndex = 2;
            SetStatus("源码有问题，先改源码", hint: false);
            return;
        }

        // 试运行前按 Main 签名重建输入变量：不必先保存，参数表就跟源码一致。
        ScriptParamsSync.Apply(_program, signature);

        ActionProgram program = _program.Clone();
        program.Name = (TitleBox.Text ?? "").Trim();
        program.Description = DescriptionBox.Text ?? "";
        program.Id = Action.Id;
        program.Icon = Action.Icon ?? program.Icon;

        // 试运行只看返回值：临时把它映射到一个保留变量（不写回动作本体）。
        if (ActionShapes.ScriptStep(program) is { } runStep)
        {
            if (!program.Variables.Any(variable =>
                    string.Equals(variable.Key, ResultVariable, StringComparison.OrdinalIgnoreCase)))
                program.Variables.Add(new VariableDef
                {
                    Key = ResultVariable,
                    Type = ValueKind.text,
                });
            runStep.Out["value"] = ResultVariable;
        }

        Dictionary<string, Value> before = Baseline(program);

        _changes.Clear();
        _variablesRan = false;
        VariablesTab.Header = "变量变化";
        UpdateVariablesEmpty();
        OutputBox.Clear();
        _lastValue = Value.Empty;
        ShowProblems(Array.Empty<CSharpDiagnostic>());
        TestTabs.SelectedIndex = 0;
        SetRunning(true);
        SetStatus("运行中…", hint: true);

        bool capture = CaptureVariablesCheck.IsChecked == true;
        bool started = ProgramRunner.TryRunProgram(
            program.Name.Length == 0 ? "脚本动作" : program.Name,
            program, null, OnTrace, result => OnCompleted(result, before, capture),
            out string? error, _resourceRoot, source: RunSource.Editor);

        if (!started)
        {
            SetRunning(false);
            SetStatus(error ?? "已有动作正在运行，先等它结束或按停止", hint: false);
        }
    }

    private static Dictionary<string, Value> Baseline(ActionProgram program)
    {
        var values = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase);
        foreach (VariableDef variable in program.Variables)
            if (variable.Default != null) values[variable.Key] = variable.Default;
        return values;
    }

    private void OnTrace(StepTrace trace)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (trace.Outputs.TryGetValue("value", out Value? value) && value != null)
                _lastValue = value;

            string mark = trace.Status switch
            {
                StepTraceStatus.ok => "✓",
                StepTraceStatus.continued => "!",
                StepTraceStatus.aborted => "■",
                _ => "✗",
            };
            AppendOutput($"{mark} #{trace.Label} {trace.UnitName} · {trace.ElapsedMs} ms" +
                         (string.IsNullOrEmpty(trace.Error) ? "" : " · " + trace.Error) + Environment.NewLine);
        });
    }

    private void OnCompleted(ActionRunResult result, Dictionary<string, Value> before, bool capture)
    {
        Dispatcher.BeginInvoke(() =>
        {
            SetRunning(false);

            AppendOutput(Environment.NewLine);
            AppendOutput((result.Ok
                ? $"完成 · {result.Steps} 步 · {result.Elapsed.TotalMilliseconds:0} ms"
                : $"失败 · {result.Error ?? "已停止"}") + Environment.NewLine);

            Value output = _lastValue;
            if (ReferenceEquals(output, Value.Empty) &&
                result.Variables.TryGetValue(ResultVariable, out Value? resultValue) && resultValue != null)
                output = resultValue;
            if (ReferenceEquals(output, Value.Empty) &&
                result.Variables.TryGetValue("value", out Value? value) && value != null)
                output = value;
            if (!string.IsNullOrEmpty(output.AsText()))
                AppendOutput("返回值：" + output.AsText() + Environment.NewLine);

            if (capture) ShowVariableChanges(result, before);
            SetStatus(result.Ok ? "运行完成" : "运行失败：" + (result.Error ?? "已停止"), hint: result.Ok);
        });
    }

    /// <summary>
    /// 追加输出并按「自动滚动」跟随：只在用户原本已经在底部（或勾选后主动滚到底）时才
    /// <see cref="TextBox.ScrollToEnd"/>，手动上滚翻记录时不会被抢走位置。
    /// </summary>
    private void AppendOutput(string text)
    {
        if (text.Length == 0) return;
        bool follow = AutoScrollCheck.IsChecked == true && IsOutputAtBottom();
        OutputBox.AppendText(text);
        if (follow) OutputBox.ScrollToEnd();
    }

    private bool IsOutputAtBottom()
    {
        if (OutputBox.Template?.FindName("PART_ContentHost", OutputBox) is not ScrollViewer scroll)
            return true;   // 还没套上模板：当成在底部，追加后跟到底
        return scroll.VerticalOffset >= scroll.ScrollableHeight - 0.5;
    }

    private void AutoScroll_Click(object sender, RoutedEventArgs e)
    {
        if (AutoScrollCheck.IsChecked == true) OutputBox.ScrollToEnd();
    }

    private void TestTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // 内层 ListView 的选中变化也会冒到这里，只看页签自己的切换。
        if (!ReferenceEquals(e.OriginalSource, TestTabs)) return;
        if (AutoScrollCheck == null) return;   // InitializeComponent 期间的早事件
        AutoScrollCheck.IsEnabled = TestTabs.SelectedIndex == 0;
    }

    /// <summary>复制当前这一页：输出原文 / 变量变化表 / 问题表（制表符分隔，粘进表格正好分列）。</summary>
    private void CopyTab_Click(object sender, RoutedEventArgs e)
    {
        string text = TestTabs.SelectedIndex switch
        {
            0 => OutputBox.Text ?? "",
            1 => VariablesText(),
            2 => ProblemsText(),
            _ => "",
        };
        if (text.Length == 0)
        {
            SetStatus("这一页还没有内容", hint: true);
            return;
        }

        try
        {
            Clipboard.SetText(text);
            SetStatus("已复制这一页的内容", hint: true);
        }
        catch (Exception ex)
        {
            SetStatus("复制失败：" + ex.Message, hint: false);
        }
    }

    private string VariablesText()
    {
        if (_changes.Count == 0) return "";
        var text = new System.Text.StringBuilder("变量\t原值\t新值").AppendLine();
        foreach (VariableChangeRow row in _changes)
            text.Append(row.Name).Append('\t').Append(row.OldText).Append('\t')
                .Append(row.NewText).AppendLine();
        return text.ToString();
    }

    private string ProblemsText()
    {
        if (_problems.Count == 0) return "";
        var text = new System.Text.StringBuilder("级别\t位置\t说明").AppendLine();
        foreach (CSharpDiagnostic problem in _problems)
            text.Append(problem.Blocking ? "错误" : "警告").Append('\t')
                .Append(problem.Line).Append(':').Append(problem.Column).Append('\t')
                .Append(problem.Message).AppendLine();
        return text.ToString();
    }

    private void ClearTab_Click(object sender, RoutedEventArgs e)
    {
        switch (TestTabs.SelectedIndex)
        {
            case 0:
                OutputBox.Clear();
                SetStatus("已清空输出", hint: true);
                break;
            case 1:
                _changes.Clear();
                _variablesRan = false;
                VariablesTab.Header = "变量变化";
                UpdateVariablesEmpty();
                SetStatus("已清空变量变化", hint: true);
                break;
            case 2:
                _problems.Clear();
                ProblemsTab.Header = "问题";
                UpdateProblemsEmpty();
                SetStatus("已清空问题", hint: true);
                break;
        }
    }

    private void ShowVariableChanges(ActionRunResult result, Dictionary<string, Value> before)
    {
        _changes.Clear();
        foreach (KeyValuePair<string, Value> pair in result.Variables)
        {
            if (string.Equals(pair.Key, ResultVariable, StringComparison.OrdinalIgnoreCase)) continue;
            before.TryGetValue(pair.Key, out Value? old);
            if (old != null && ScriptValues.ValueEquals(old, pair.Value)) continue;
            _changes.Add(new VariableChangeRow(pair.Key, old ?? Value.Empty, pair.Value));
        }

        foreach (KeyValuePair<string, Value> pair in before)
        {
            if (string.Equals(pair.Key, ResultVariable, StringComparison.OrdinalIgnoreCase)) continue;
            if (result.Variables.ContainsKey(pair.Key)) continue;
            _changes.Add(new VariableChangeRow(pair.Key, pair.Value, Value.Empty));
        }

        _variablesRan = true;
        VariablesTab.Header = _changes.Count == 0 ? "变量变化" : $"变量变化（{_changes.Count}）";
        UpdateVariablesEmpty();
    }

    /// <summary>变量页的空状态：「还没运行」与「本次运行没有变量变化」分开。</summary>
    private void UpdateVariablesEmpty()
    {
        bool empty = _changes.Count == 0;
        VariablesEmpty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        if (empty) VariablesEmpty.Text = _variablesRan ? "本次运行没有变量变化" : "还没运行";
    }

    private void SetRunning(bool running)
    {
        _running = running;
        RunButton.IsEnabled = !running;
        CheckButton.IsEnabled = !running;
        RunButton.Content = running ? "运行中…" : "▶ 运行";
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        PushSource();

        string name = (TitleBox.Text ?? "").Trim();
        if (name.Length == 0)
        {
            ConfirmDialog.Info(this, "保存脚本动作", "给动作起个名字（磁贴和任务栏都显示它）。");
            TitleBox.Focus();
            return;
        }

        string source = ScriptActionDocument.SourceOf(_program, _resourceRoot);
        ScriptSignature signature = ScriptSignature.Parse(source);
        if (!signature.Ok)
        {
            ShowProblems(signature.Errors.Select(error =>
                new CSharpDiagnostic("LT1000", "error", 1, 1, error)));
            TestTabs.SelectedIndex = 2;
            ConfirmDialog.Info(this, "保存脚本动作",
                "源码有错，先改源码：" + Environment.NewLine +
                string.Join(Environment.NewLine, signature.Errors.Take(5)));
            return;
        }

        ScriptParamsSync.Apply(_program, signature);
        _program.Name = name;
        _program.Description = DescriptionBox.Text ?? "";
        _program.Id = Action.Id;

        Action.Name = name;
        Action.Icon = string.IsNullOrWhiteSpace(Action.Icon) ? "script" : Action.Icon;
        _program.Icon = Action.Icon!;
        Action.Program = _program;

        Result = Action;
        _closingAfterSave = true;
        Close();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_closingAfterSave && _running && !ConfirmDialog.Confirm(this, "关闭脚本动作",
                "脚本还在运行，关闭窗口不会停止它。确定关闭？", okText: "关闭"))
        {
            e.Cancel = true;
            return;
        }

        base.OnClosing(e);
    }

    /// <summary>
    /// 变量变化的一行。显示文本与 tooltip 文本分开：表格里多行值折成一行（换行 → <c>⏎</c>），
    /// 否则 28 高的行会被撑开；tooltip 里仍是原文（可换行）。
    /// </summary>
    private sealed record VariableChangeRow(string Name, Value OldValue, Value NewValue)
    {
        public string OldText => Fold(SnapshotRow.Display(OldValue));

        public string NewText => Fold(SnapshotRow.Display(NewValue));

        public string OldTip => SnapshotRow.Display(OldValue);

        public string NewTip => SnapshotRow.Display(NewValue);

        public bool OldEmpty => IsEmpty(OldValue);

        public bool NewEmpty => IsEmpty(NewValue);

        /// <summary>空值沿用 <see cref="SnapshotRow.Display"/> 的（空）/（空列表）/（空对象）。</summary>
        private static bool IsEmpty(Value value) =>
            SnapshotRow.Display(value) is "（空）" or "（空列表）" or "（空对象）";

        private static string Fold(string text) =>
            text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", " ⏎ ");
    }
}
