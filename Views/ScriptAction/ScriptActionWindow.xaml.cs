using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
    }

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
            OutputBox.AppendText($"{mark} #{trace.Label} {trace.UnitName} · {trace.ElapsedMs} ms" +
                                 (string.IsNullOrEmpty(trace.Error) ? "" : " · " + trace.Error) + Environment.NewLine);
        });
    }

    private void OnCompleted(ActionRunResult result, Dictionary<string, Value> before, bool capture)
    {
        Dispatcher.BeginInvoke(() =>
        {
            SetRunning(false);

            OutputBox.AppendText(Environment.NewLine);
            OutputBox.AppendText((result.Ok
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
                OutputBox.AppendText("返回值：" + output.AsText() + Environment.NewLine);

            if (capture) ShowVariableChanges(result, before);
            SetStatus(result.Ok ? "运行完成" : "运行失败：" + (result.Error ?? "已停止"), hint: result.Ok);
        });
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

        VariablesTab.Header = _changes.Count == 0 ? "变量变化" : $"变量变化（{_changes.Count}）";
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

    private sealed record VariableChangeRow(string Name, Value OldValue, Value NewValue)
    {
        public string OldText => OldValue.AsText();

        public string NewText => NewValue.AsText();
    }
}
