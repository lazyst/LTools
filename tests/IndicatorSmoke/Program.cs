using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using LTools.Config;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Features.Running;
using LTools.Native;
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

        // ---- 2.1 自动化运行态鼠标穿透：默认穿透；指针在按钮上可点；宏回放强制穿透 ----
        ActionRunSession hitRun = FakeRun("穿透冒烟");
        RunningActions.TryAdd(hitRun);
        Win32.GetCursorPos(out Win32.Point savedCursor);
        bool cursorMoved = false;
        bool forcedPlaying = false;
        try
        {
            RecordingIndicatorWindow.ShowAutomation();
            Pump(220);
            RecordingIndicatorWindow? indicator = Application.Current.Windows
                .OfType<RecordingIndicatorWindow>().FirstOrDefault(w => w.IsVisible);
            IntPtr hwnd = indicator == null ? IntPtr.Zero : new WindowInteropHelper(indicator).Handle;
            long ExStyle() => hwnd == IntPtr.Zero ? 0 : Win32.GetWindowLongPtr(hwnd, Win32.GwlExstyle).ToInt64();

            Check("自动化态指示器窗口在场", indicator != null && hwnd != IntPtr.Zero);
            Check("自动化态默认带 WS_EX_TRANSPARENT（点击穿透）",
                (ExStyle() & Win32.WsExTransparent) != 0);
            Check("自动化态同时带 WS_EX_LAYERED（穿透对分层窗口才生效）",
                (ExStyle() & Win32.WsExLayered) != 0);

            Button? stopButton = indicator == null ? null : Descendants<Button>(indicator)
                .FirstOrDefault(b => b.IsVisible && Equals(b.Content, "✕"));
            Check("自动化指示器有停止按钮", stopButton != null);
            if (stopButton != null)
            {
                Point center = stopButton.PointToScreen(
                    new Point(stopButton.ActualWidth / 2, stopButton.ActualHeight / 2));
                Win32.SetCursorPos((int)center.X, (int)center.Y);
                cursorMoved = true;
                Pump(160);
                Check("指针停在停止按钮上：临时摘掉穿透（按钮可点）",
                    (ExStyle() & Win32.WsExTransparent) == 0);

                var playingField = typeof(MacroPlayer).GetField("_playing",
                    BindingFlags.NonPublic | BindingFlags.Static)!;
                playingField.SetValue(null, 1);
                forcedPlaying = true;
                Pump(160);
                Check("宏回放期间指针压在按钮上也强制穿透",
                    (ExStyle() & Win32.WsExTransparent) != 0);
                playingField.SetValue(null, 0);
                forcedPlaying = false;
                Pump(160);
                Check("宏回放结束后指针在按钮上恢复可点",
                    (ExStyle() & Win32.WsExTransparent) == 0);

                Win32.SetCursorPos(5, 5);
                Pump(160);
                Check("指针移出指示器后恢复默认穿透",
                    (ExStyle() & Win32.WsExTransparent) != 0);
            }
        }
        finally
        {
            if (forcedPlaying)
                typeof(MacroPlayer).GetField("_playing", BindingFlags.NonPublic | BindingFlags.Static)!
                    .SetValue(null, 0);
            if (cursorMoved) Win32.SetCursorPos(savedCursor.X, savedCursor.Y);
            RunningActions.Remove(hitRun);
            RecordingIndicatorWindow.HideAutomation();
            Pump(120);
        }

        // ---- 2.2 悬停 ✕：跨 500ms 刷新与重复 ShowAutomation 按钮不重建、位置稳定、穿透保持关闭，点击能停 ----
        ActionRunSession hoverRun = FakeRun("悬停关闭按钮冒烟");
        RunningActions.TryAdd(hoverRun);
        Win32.GetCursorPos(out Win32.Point savedHoverCursor);
        bool hoverCursorMoved = false;
        try
        {
            RecordingIndicatorWindow.ShowAutomation();
            Pump(220);
            RecordingIndicatorWindow? indicator = Application.Current.Windows
                .OfType<RecordingIndicatorWindow>().FirstOrDefault(w => w.IsVisible);
            IntPtr hwnd = indicator == null ? IntPtr.Zero : new WindowInteropHelper(indicator).Handle;
            long ExStyle() => hwnd == IntPtr.Zero ? 0 : Win32.GetWindowLongPtr(hwnd, Win32.GwlExstyle).ToInt64();
            Win32.Rect WindowRect()
            {
                Win32.GetWindowRect(hwnd, out Win32.Rect r);
                return r;
            }

            Button? stopButton = indicator == null ? null : Descendants<Button>(indicator)
                .FirstOrDefault(b => b.IsVisible && Equals(b.Content, "✕"));
            Check("2.2 自动化指示器有可点的停止按钮", stopButton != null && hwnd != IntPtr.Zero);
            if (stopButton != null && indicator != null)
            {
                Point center = stopButton.PointToScreen(
                    new Point(stopButton.ActualWidth / 2, stopButton.ActualHeight / 2));
                Win32.SetCursorPos((int)center.X, (int)center.Y);
                hoverCursorMoved = true;
                Pump(160);
                Check("2.2 悬停停止按钮：摘掉穿透", (ExStyle() & Win32.WsExTransparent) == 0);

                Win32.Rect baseRect = WindowRect();
                Point baseCenter = stopButton.PointToScreen(
                    new Point(stopButton.ActualWidth / 2, stopButton.ActualHeight / 2));
                bool sameButton = true;
                bool sameGeometry = true;
                bool stayedClickable = true;
                bool stayedVisible = true;
                for (int i = 0; i < 30; i++)
                {
                    Pump(50);
                    if (i == 5 || i == 15)
                        RecordingIndicatorWindow.ShowAutomation(); // 步骤进度 / 运行态刷新会反复调它
                    RecordingIndicatorWindow? live = Application.Current.Windows
                        .OfType<RecordingIndicatorWindow>().FirstOrDefault(w => w.IsVisible);
                    Button? liveButton = live == null ? null : Descendants<Button>(live)
                        .FirstOrDefault(b => b.IsVisible && Equals(b.Content, "✕"));
                    sameButton &= ReferenceEquals(live, indicator) && ReferenceEquals(liveButton, stopButton);
                    stayedVisible &= live != null && live.IsVisible && liveButton != null && liveButton.IsVisible;
                    stayedClickable &= (ExStyle() & Win32.WsExTransparent) == 0;
                    if (liveButton != null)
                    {
                        Point now = liveButton.PointToScreen(
                            new Point(liveButton.ActualWidth / 2, liveButton.ActualHeight / 2));
                        sameGeometry &= Math.Abs(now.X - baseCenter.X) <= 1 && Math.Abs(now.Y - baseCenter.Y) <= 1;
                    }
                    Win32.Rect nowRect = WindowRect();
                    sameGeometry &= nowRect.Left == baseRect.Left && nowRect.Top == baseRect.Top &&
                                    nowRect.Right == baseRect.Right && nowRect.Bottom == baseRect.Bottom;
                }
                Check("2.2 悬停 1.5 秒（跨多次 500ms 刷新与 ShowAutomation）：按钮实例不重建", sameButton);
                Check("2.2 悬停期间窗口与按钮位置不移动", sameGeometry);
                Check("2.2 悬停期间窗口保持可见", stayedVisible);
                Check("2.2 悬停期间持续可点（穿透位没有来回闪）", stayedClickable);

                // 真鼠标左键点击 ✕：应停掉对应运行。
                Win32.mouse_event(0x0002, 0, 0, 0, IntPtr.Zero); // MOUSEEVENTF_LEFTDOWN
                Pump(40);
                Win32.mouse_event(0x0004, 0, 0, 0, IntPtr.Zero); // MOUSEEVENTF_LEFTUP
                Pump(220);
                Check("2.2 悬停后真鼠标点击 ✕：对应运行收到停止", hoverRun.Cts.IsCancellationRequested);
            }
        }
        finally
        {
            if (hoverCursorMoved) Win32.SetCursorPos(savedHoverCursor.X, savedHoverCursor.Y);
            RunningActions.Remove(hoverRun);
            RecordingIndicatorWindow.HideAutomation();
            Pump(120);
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

        // ---- 3.7 顶部运行提示总开关：临时配置读盘 + 配置热更新 + 自动化 / 录制 / 倒计时即时切换 ----
        bool savedShow = AppState.ShowRunIndicator;
        string oldConfigPath = ConfigStore.ConfigPath;
        string settingRoot = Path.Combine(Path.GetTempPath(),
            "ltools-indicator-smoke-" + Guid.NewGuid().ToString("N")[..8]);
        string settingAnchor = Path.Combine(settingRoot, "LTools.json");
        void ApplyTempSetting(bool visible)
        {
            SettingsStore.Modify(settingAnchor, s => s.ShowRunIndicator = visible);
            ConfigStore.ReloadRuntime("settings.json");
        }
        try
        {
            using var dataRootScope = AppPaths.UseDataRootForTests(settingRoot);
            // 先确保临时配置存在（settings.json 落盘）；之后每次切开关都走执行器配置热更新路径。
            SettingsStore.Modify(settingAnchor, s => s.ShowRunIndicator = false);
            Check("3.7 临时配置关闭开关写盘并读回", !SettingsStore.Read(settingAnchor).ShowRunIndicator);
            ConfigStore.UsePathOnly(settingAnchor);
            ApplyTempSetting(false);
            Pump(60);
            Check("3.7 配置热更新关闭：AppState 同步 false", !AppState.ShowRunIndicator);
            Check("3.7 关闭后没有残留提示窗", VisibleIndicator() == null);

            ApplyTempSetting(true);
            Pump(60);
            Check("3.7 配置热更新打开：AppState 同步 true", AppState.ShowRunIndicator);
            Check("3.7 打开但没有运行 / 录制 / 倒计时：不开空窗", VisibleIndicator() == null);

            ActionRunSession toggleRun = FakeRun("开关即时切换");
            RunningActions.TryAdd(toggleRun);
            try
            {
                RecordingIndicatorWindow.ShowAutomation();
                Pump(140);
                Check("3.7 自动化运行中显示提示", RecordingIndicatorWindow.IsAutomationShowing);

                ApplyTempSetting(false);
                Pump(40);
                Check("3.7 运行中关闭：立即隐藏（不等 500ms 刷新）",
                    !RecordingIndicatorWindow.IsAutomationShowing && VisibleIndicator() == null);
                Check("3.7 运行中关闭：定时器全部停掉", IndicatorTimersStopped());
                Pump(560);
                Check("3.7 关闭后定时器没有把提示窗画回来", VisibleIndicator() == null);

                RecordingIndicatorWindow.ShowAutomation();
                Pump(80);
                Check("3.7 关闭态新调用显示：不显示", !RecordingIndicatorWindow.IsAutomationShowing);

                ApplyTempSetting(true);
                Pump(140);
                Check("3.7 运行中打开：立即恢复自动化提示", RecordingIndicatorWindow.IsAutomationShowing);
            }
            finally
            {
                RunningActions.Remove(toggleRun);
                RecordingIndicatorWindow.HideAutomation();
                Pump(80);
            }

            bool fakeRecording = false;
            try
            {
                typeof(MacroRecorder).GetField("_recording", BindingFlags.NonPublic | BindingFlags.Static)!
                    .SetValue(null, true);
                fakeRecording = true;
                RecordingIndicatorWindow.ShowIndicator();
                Pump(100);
                Check("3.7 录制中显示录制提示", VisibleIndicatorIndicatorText()?.Contains("录制中") == true,
                    VisibleIndicatorIndicatorText());

                ApplyTempSetting(false);
                Pump(40);
                Check("3.7 录制中关闭：立即隐藏且无残留窗", VisibleIndicator() == null);
                Check("3.7 录制中关闭：定时器全部停掉", IndicatorTimersStopped());
                RecordingIndicatorWindow.ShowIndicator();
                Pump(60);
                Check("3.7 关闭态 ShowIndicator 不显示", VisibleIndicator() == null);

                ApplyTempSetting(true);
                Pump(100);
                Check("3.7 录制中打开：恢复录制提示", VisibleIndicatorIndicatorText()?.Contains("录制中") == true,
                    VisibleIndicatorIndicatorText());
            }
            finally
            {
                if (fakeRecording)
                {
                    typeof(MacroRecorder).GetField("_recording", BindingFlags.NonPublic | BindingFlags.Static)!
                        .SetValue(null, false);
                }
                RecordingIndicatorWindow.HideIndicator();
                Pump(80);
            }

            try
            {
                RecordingIndicatorWindow.ShowCountdown("3");
                Pump(80);
                Check("3.7 倒计时显示回放倒计时", VisibleIndicatorIndicatorText()?.Contains("3 秒后回放") == true,
                    VisibleIndicatorIndicatorText());

                ApplyTempSetting(false);
                Pump(40);
                Check("3.7 倒计时中关闭：立即隐藏", VisibleIndicator() == null);
                Check("3.7 倒计时中关闭：定时器全部停掉", IndicatorTimersStopped());

                ApplyTempSetting(true);
                Pump(100);
                Check("3.7 倒计时中打开：恢复倒计时提示",
                    VisibleIndicatorIndicatorText()?.Contains("3 秒后回放") == true,
                    VisibleIndicatorIndicatorText());
            }
            finally
            {
                RecordingIndicatorWindow.HideIndicator();
                Pump(80);
            }
        }
        finally
        {
            AppState.ShowRunIndicator = savedShow;
            ConfigStore.UsePathOnly(oldConfigPath);
            RecordingIndicatorWindow.HideIndicator();
            try { Directory.Delete(settingRoot, recursive: true); } catch { /* 清理失败不影响断言 */ }
            Pump(60);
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

    private static RecordingIndicatorWindow? VisibleIndicator() =>
        Application.Current.Windows.OfType<RecordingIndicatorWindow>().FirstOrDefault(w => w.IsVisible);

    private static string? VisibleIndicatorIndicatorText() =>
        (VisibleIndicator()?.FindName("IndicatorText") as TextBlock)?.Text;

    /// <summary>三个运行提示定时器（录制文字 / 自动化刷新 / 穿透轮询）是不是都停了。</summary>
    private static bool IndicatorTimersStopped()
    {
        foreach (string name in new[] { "_timer", "_automationTimer", "_clickPollTimer" })
        {
            var timer = typeof(RecordingIndicatorWindow)
                .GetField(name, BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null) as DispatcherTimer;
            if (timer?.IsEnabled == true) return false;
        }
        return true;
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
