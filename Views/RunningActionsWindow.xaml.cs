using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using LTools.Core;
using LTools.Core.Link;
using LTools.Features.Running;

namespace LTools.Views;

/// <summary>
/// 「运行中的动作」窗口：逐项看 / 逐项停 / 全部停止。见 <c>docs/runtime.md</c>。
/// </summary>
/// <remarks>
/// <para>
/// 数据来自**注册表**（<see cref="RunCoordinator.SnapshotAll"/>），1 秒刷一次；窗口与注册表在同一个进程
/// （托盘与运行指示器都在提权进程），所以这里不需要链路命令。
/// </para>
/// <para>
/// 行按 <see cref="Row.RunId"/> 增量更新，不整表换 <c>ItemsSource</c>：一秒重排一次会让选中项和滚动位置
/// 一直丢，点击「停止」也会和刷新打架。列全部用显式 <c>CellTemplate</c>，不靠 <c>DisplayMemberBinding</c>，
/// 绑定或模板坏掉时测试能直接看见。
/// </para>
/// </remarks>
public partial class RunningActionsWindow : Window
{
    private static RunningActionsWindow? _window;

    private readonly ObservableCollection<Row> _rows = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

    /// <summary>一行（绑定用，属性必须 public）。</summary>
    public sealed class Row : INotifyPropertyChanged
    {
        public required string RunId { get; init; }

        private string _label = "";
        private string _source = "";
        private string _elapsed = "";
        private string _step = "";
        private bool _resident;
        private bool _stopRequested;

        public string Label => _label;
        public string Source => _source;
        public string Elapsed => _elapsed;
        public string Step => _step;
        public bool IsResident => _resident;
        public string TypeLabel => _resident ? "常驻" : "普通";
        public bool StopRequested => _stopRequested;
        public string StopText => _stopRequested ? "正在停止…" : "停止";
        public bool CanStop => !_stopRequested;

        public event PropertyChangedEventHandler? PropertyChanged;

        public void Update(string label, string source, string elapsed, string step,
            bool resident, bool stopRequested)
        {
            // 只有真的变了才通知：1 秒一次的全量刷新不该让单元格重绘。
            if (_label != label) { _label = label; Raise(nameof(Label)); }
            if (_source != source) { _source = source; Raise(nameof(Source)); }
            if (_elapsed != elapsed) { _elapsed = elapsed; Raise(nameof(Elapsed)); }
            if (_step != step) { _step = step; Raise(nameof(Step)); }
            if (_resident != resident)
            {
                _resident = resident;
                Raise(nameof(IsResident));
                Raise(nameof(TypeLabel));
            }
            if (_stopRequested != stopRequested)
            {
                _stopRequested = stopRequested;
                Raise(nameof(StopRequested));
                Raise(nameof(StopText));
                Raise(nameof(CanStop));
            }
        }

        private void Raise(string name) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public RunningActionsWindow()
    {
        InitializeComponent();
        RunList.ItemsSource = _rows;

        _timer.Tick += (_, _) => Refresh();
        Loaded += (_, _) =>
        {
            Refresh();
            _timer.Start();
        };
        Closed += (_, _) =>
        {
            _timer.Stop();
            _window = null;
        };
    }

    /// <summary>打开（已开着就提到前面）。</summary>
    public static void Toggle()
    {
        if (_window != null)
        {
            WindowFront.Bring(_window);
            return;
        }

        var window = new RunningActionsWindow();
        _window = window;
        WindowFront.Show(window);
    }

    private void Refresh()
    {
        IReadOnlyList<ActionRunSession> runs = RunCoordinator.SnapshotAll();
        long now = Environment.TickCount64;

        string? selectedId = (RunList.SelectedItem as Row)?.RunId;
        var existing = _rows.ToDictionary(row => row.RunId, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int residents = 0;

        foreach (ActionRunSession run in runs.OrderBy(r => r.StartedTick))
        {
            seen.Add(run.RunId);

            bool resident = run.Resident;
            if (resident) residents++;

            string source = RunHistory.SourceLabel(RunHistory.SourceKey(run.Source));
            // 并行分支复用父动作的 ActionId：只有顶层运行才显示值守次数，别给每一支都加。
            if (run.Job.ParentRunId == null && JobSupervisor.IsSupervised(run.ActionId))
                source = $"值守中 · 第 {JobSupervisor.Attempts(run.ActionId) + 1} 次";
            string elapsed = Elapsed(now - run.StartedTick);
            bool stopping = run.StopRequested || run.Cts.IsCancellationRequested;
            string step = stopping
                ? "正在停止"
                : run.Step > 0 ? $"已执行 {run.Step} 步" : "准备中";
            string label = run.Job.ParentRunId != null ? "└ " + run.Label : run.Label;

            if (existing.TryGetValue(run.RunId, out Row? row))
            {
                row.Update(label, source, elapsed, step, resident, stopping);
            }
            else
            {
                var added = new Row { RunId = run.RunId };
                added.Update(label, source, elapsed, step, resident, stopping);
                _rows.Add(added);
            }
        }

        for (int i = _rows.Count - 1; i >= 0; i--)
        {
            if (!seen.Contains(_rows[i].RunId)) _rows.RemoveAt(i);
        }

        if (selectedId != null)
            RunList.SelectedItem = _rows.FirstOrDefault(row => row.RunId == selectedId);

        HeaderText.Text = runs.Count == 0
            ? "现在没有正在运行的动作"
            : residents > 0
                ? $"正在运行 {runs.Count} 个动作（{residents} 个常驻；同一动作的多份会显示 #2、#3）"
                : $"正在运行 {runs.Count} 个动作（同一动作的多份会显示 #2、#3）";

        bool any = runs.Count > 0;
        bool waitingRestart = JobSupervisor.HasPending;
        EmptyText.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        EmptyText.Text = waitingRestart
            ? "没有正在运行的动作（值守正在等待重启，点「全部停止」可取消）"
            : "现在没有正在运行的动作";
        RunList.Visibility = any ? Visibility.Visible : Visibility.Hidden;
        StopAllBtn.IsEnabled = any || waitingRestart;
    }

    private static string Elapsed(long ms)
    {
        long seconds = Math.Max(0, ms / 1000);
        return $"{seconds / 60:00}:{seconds % 60:00}";
    }

    private void StopOne_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: Row row } && !string.IsNullOrEmpty(row.RunId))
            RunCoordinator.CancelRun(row.RunId);
        Refresh();
    }

    private void StopAll_Click(object sender, RoutedEventArgs e)
    {
        RunCoordinator.CancelAll();
        Refresh();
    }

    private void History_Click(object sender, RoutedEventArgs e)
    {
        // 设置窗口在宿主（普通权限）里：这里只发一条「打开运行历史页」的意图。
        LinkWorker.RequestSettings(new SettingsOpenRequest(SettingsActions.Open, "logs-history"));
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
