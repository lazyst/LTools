using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Features.Running;
using LTools.Views;

namespace IndicatorSmoke;

/// <summary>
/// 运行指示器（屏幕顶上那条）的窗口行为：
/// 没有运行时「收起 / 恢复」必须是空操作——截图 Pro 的识别在收尾时恢复了一次，
/// 结果在屏幕顶部留下一条空指示条（用户报过）。有运行时才显示，运行都结束就收起。
/// </summary>
internal static class Program
{
    private static int _pass;
    private static int _fail;

    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/LTools;component/Themes/Modern.xaml", UriKind.Absolute),
        });

        int code = 0;
        app.Startup += (_, _) =>
        {
            try { code = Run(); }
            catch (Exception ex) { Console.Error.WriteLine(ex); code = 1; }
            app.Shutdown(code);
        };
        app.Run();
        return code;
    }

    private static int Run()
    {
        // ---- 1. 没有运行时：收起返回 false、恢复是空操作（本 bug 的回归点） ----
        Check("没有运行时：本来就不显示", !RecordingIndicatorWindow.IsAutomationShowing);
        Check("没有运行时：HideAutomationForCapture 返回 false",
            !RecordingIndicatorWindow.HideAutomationForCapture());

        using (RecordingIndicatorWindow.SuppressForCapture())
        {
        }
        Pump(120);
        Check("没有运行时：收起再恢复不会留一条空指示条", !RecordingIndicatorWindow.IsAutomationShowing);

        RecordingIndicatorWindow.RestoreAutomation(false);
        Pump(120);
        Check("没有运行时：RestoreAutomation(false) 什么都不做", !RecordingIndicatorWindow.IsAutomationShowing);

        // 「正在停止」这类说明没有运行可挂：直接收起，不留窗口。
        RecordingIndicatorWindow.ShowAutomation("正在停止 · 等待当前步骤返回");
        Pump(120);
        Check("没有运行时的说明不会开出空窗口", !RecordingIndicatorWindow.IsAutomationShowing);

        // ---- 2. 有运行：显示、收起、恢复 ----
        ActionRunSession run = FakeRun("冒烟动作");
        RunningActions.TryAdd(run);
        try
        {
            RecordingIndicatorWindow.ShowAutomation();
            Pump(200);
            Check("有运行时显示指示器", RecordingIndicatorWindow.IsAutomationShowing);
            Check("指示器在屏幕顶部", TopOfWindow() <= 60, $"Top = {TopOfWindow()}");

            bool wasShowing = RecordingIndicatorWindow.HideAutomationForCapture();
            Pump(120);
            Check("截图前收起：返回 true", wasShowing);
            Check("截图期间不显示", !RecordingIndicatorWindow.IsAutomationShowing);

            RecordingIndicatorWindow.RestoreAutomation(wasShowing);
            Pump(200);
            Check("截图后恢复显示（运行还在）", RecordingIndicatorWindow.IsAutomationShowing);

            using (RecordingIndicatorWindow.SuppressForCapture())
            {
                Pump(80);
                Check("作用域内保持收起", !RecordingIndicatorWindow.IsAutomationShowing);
            }
            Pump(200);
            Check("作用域结束后恢复", RecordingIndicatorWindow.IsAutomationShowing);

            // 窗口动作 / 参数框在等用户：屏幕上的窗口就是反馈，别再挂「自动化中」。
            run.WaitingForUser = true;
            RecordingIndicatorWindow.ShowAutomation();
            Pump(200);
            Check("全部在等用户操作时收起运行指示器", !RecordingIndicatorWindow.IsAutomationShowing);

            run.WaitingForUser = false;
            RecordingIndicatorWindow.ShowAutomation();
            Pump(200);
            Check("恢复执行后指示器回来", RecordingIndicatorWindow.IsAutomationShowing);

            // 「正在停止」这类说明仍要显示（用户按了停止得看见反馈）。
            run.WaitingForUser = true;
            RecordingIndicatorWindow.ShowAutomation("正在停止 · 等待当前步骤返回");
            Pump(200);
            Check("等用户时仍显示停止提示", RecordingIndicatorWindow.IsAutomationShowing);
            run.WaitingForUser = false;
            RecordingIndicatorWindow.ShowAutomation();
            Pump(100);

            // 运行结束：指示器必须自己收起（不靠调用方记得）。
            RunningActions.Remove(run);
            RecordingIndicatorWindow.HideAutomation();
            Pump(200);
            Check("运行结束后收起", !RecordingIndicatorWindow.IsAutomationShowing);
        }
        finally
        {
            if (RunningActions.CountOf(run.ActionId) > 0) RunningActions.Remove(run);
            RecordingIndicatorWindow.HideAutomation();
        }

        // ---- 3. 最后再确认一次：计时器不会把空窗口又画回来 ----
        Pump(700);
        Check("空跑 0.7 秒后仍然没有指示器", !RecordingIndicatorWindow.IsAutomationShowing);

        // ---- 3.5 常驻不进顶部指示器 ----
        ActionRunSession residentOnly = FakeRun("常驻不显示", resident: true);
        ResidentActions.TryAdd(residentOnly);
        try
        {
            RecordingIndicatorWindow.ShowAutomation();
            Pump(200);
            Check("常驻不显示顶部指示器", !RecordingIndicatorWindow.IsAutomationShowing);
        }
        finally
        {
            ResidentActions.Remove(residentOnly);
            RecordingIndicatorWindow.HideAutomation();
        }

        // ---- 3.6 设置关掉顶部指示器：不显示，运行中关也会收起 ----
        ActionRunSession hiddenRun = FakeRun("关掉顶部指示器");
        RunningActions.TryAdd(hiddenRun);
        try
        {
            AppState.ShowRunIndicator = true;
            RecordingIndicatorWindow.ShowAutomation();
            Pump(200);
            Check("默认开着：指示器显示", RecordingIndicatorWindow.IsAutomationShowing);

            AppState.ShowRunIndicator = false;
            Pump(700);
            Check("运行中关掉：指示器自己收起", !RecordingIndicatorWindow.IsAutomationShowing);

            RecordingIndicatorWindow.ShowAutomation();
            Pump(200);
            Check("关掉后不再显示", !RecordingIndicatorWindow.IsAutomationShowing);
        }
        finally
        {
            AppState.ShowRunIndicator = true;
            RunningActions.Remove(hiddenRun);
            RecordingIndicatorWindow.HideAutomation();
        }

        // ---- 4. 运行中动作窗口：列渲染 + 每行停止 ----
        ActionRunSession panelA = FakeRun("面板冒烟 A");
        ActionRunSession panelB = FakeRun("面板冒烟 B", resident: true);
        Check("常驻标记落在会话上", panelB.Resident && !panelA.Resident);
        RunningActions.TryAdd(panelA);
        ResidentActions.TryAdd(panelB);
        try
        {
            var window = new RunningActionsWindow();
            window.Show();
            Pump(300);

            Check("运行窗口列出全部运行", window.RunList.Items.Count == 2,
                window.RunList.Items.Count.ToString());

            string[] texts = Descendants<TextBlock>(window.RunList).Select(t => t.Text).ToArray();
            Check("运行窗口显示动作名",
                texts.Contains("面板冒烟 A") && texts.Contains("面板冒烟 B"),
                string.Join(" | ", texts));
            Check("运行窗口显示类型列", texts.Contains("普通") && texts.Contains("常驻"),
                string.Join(" | ", texts));
            Check("运行窗口显示已运行与步骤",
                texts.Any(t => t.StartsWith("00:")) && texts.Any(t => t == "准备中"),
                string.Join(" | ", texts));

            var stops = Descendants<Button>(window.RunList)
                .Where(b => Equals(b.Content, "停止")).ToList();
            Check("每行都有停止按钮", stops.Count == 2, stops.Count.ToString());

            var danger = window.TryFindResource("DangerBrush") as SolidColorBrush;
            Check("停止按钮是红色",
                danger != null && stops.All(b => b.Foreground is SolidColorBrush s && s.Color == danger.Color),
                string.Join(" | ", stops.Select(b => (b.Foreground as SolidColorBrush)?.Color.ToString() ?? "?")));
            Check("全部停止也是红色",
                danger != null && window.StopAllBtn.Foreground is SolidColorBrush all && all.Color == danger.Color,
                (window.StopAllBtn.Foreground as SolidColorBrush)?.Color.ToString() ?? "?");

            if (stops.Count > 0)
            {
                stops[0].RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, stops[0]));
                Pump(150);
            }

            Check("只停对应的一行",
                panelA.Cts.IsCancellationRequested != panelB.Cts.IsCancellationRequested,
                $"A={panelA.Cts.IsCancellationRequested} B={panelB.Cts.IsCancellationRequested}");

            window.Close();
            Pump(120);
        }
        finally
        {
            RunningActions.Remove(panelA);
            ResidentActions.Remove(panelB);
        }

        Console.WriteLine();
        Console.WriteLine($"通过 {_pass} / 失败 {_fail}");
        return _fail == 0 ? 0 : 1;
    }

    private static ActionRunSession FakeRun(string name, bool resident = false)
    {
        string actionId = "indicator-smoke-" + Guid.NewGuid().ToString("N")[..6];
        var job = new RunJob
        {
            Program = new ActionProgram { Name = name },
            Name = name,
            ActionId = actionId,
            Resident = resident,
        };
        return new ActionRunSession(job, "run-" + Guid.NewGuid().ToString("N")[..8], 1, false, resident);
    }

    /// <summary>指示器窗口现在在屏幕上的 Top（没窗口时返回 -1）。</summary>
    private static double TopOfWindow()
    {
        foreach (Window window in Application.Current.Windows)
        {
            if (window is RecordingIndicatorWindow && window.IsVisible) return window.Top;
        }
        return -1;
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (T nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static void Pump(int ms)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(ms), DispatcherPriority.Background,
            (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
    }

    private static void Check(string what, bool ok, string? detail = null)
    {
        if (ok)
        {
            _pass++;
            Console.WriteLine($"ok   {what}");
            return;
        }

        _fail++;
        Console.WriteLine($"FAIL {what}{(detail == null ? "" : " · " + detail)}");
    }
}
