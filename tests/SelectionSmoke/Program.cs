using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit;
using LTools.Config;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Features.Panel;
using LTools.Native;
using LTools.Views.Controls;

namespace SelectionSmoke;

/// <summary>
/// 「读取选中文本」的真机端到端冒烟：真窗口、真选区、真注入、真剪贴板。
/// </summary>
/// <remarks>
/// <para>
/// 外部应用目标开在**别的进程**里（真实跨进程注入）；<c>own</c> / <c>own-avalon</c> 故意在测试进程内开窗口，
/// 验证同进程的「本产品自有窗口」也照常走模拟复制，并验证 AvalonEdit 无选区不会复制整行。
/// </para>
/// <para>
/// 每个用例：把剪贴板写成标记 → 选好一段文字（或无选区）→ 把目标窗口置前台 → 在后台线程调
/// <see cref="SelectionCapture.Capture"/> → 断言取回的选区文本 / 空串 → 再读剪贴板确认还是那个标记。
/// </para>
/// </remarks>
internal static class Program
{
    private const string EditTitle = "LTools Selection Smoke Edit";
    private const string EditReady = EditTitle + " READY";
    private const string RichTitle = "LTools Selection Smoke Rich";
    private const string RichReady = RichTitle + " READY";
    private const string ChromiumReady = "LTools Selection Smoke READY";
    private const string EditSelected = "一二三四五六七八九十";
    private const string EditText = "前缀文字 " + EditSelected + " 后缀文字";
    private const string RichSelected = "富文本选区冒烟 ABCDEFG";
    private const string RichText = "富文本前段 " + RichSelected + " 富文本后段";
    private const string ChromiumSelected = "Chromium 选区取词冒烟 ABCDEFG";
    private const string TerminalMarker = "LTools_terminal_selection_smoke_ZZZ";
    private const string ComposerTitle = "LTools Selection Smoke Composer";
    private const string ComposerReady = ComposerTitle + " READY";

    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        if (args.Length >= 2 && args[0] == "--target")
            return RunTarget(args[1]);

        string[] names = args.Length > 0
            ? args
            : new[] { "edit", "rich", "own", "own-avalon", "chromium", "terminal", "panel", "keyboard", "history" };
        var results = new List<Result>();
        foreach (string name in names)
        {
            Console.WriteLine();
            Console.WriteLine("== " + name);
            Result result;
            try
            {
                result = name switch
                {
                    "edit" => RunEdit(),
                    "rich" => RunRich(),
                    "own" => RunOwn(avalon: false),
                    "own-avalon" => RunOwn(avalon: true),
                    "chromium" => RunChromium(),
                    "terminal" => RunTerminal(),
                    "panel" => RunPanel(keyboard: false),
                    "keyboard" => RunPanel(keyboard: true),
                    "history" => RunHistory(),
                    _ => Result.Failed(name, "未知用例（可用 edit / rich / own / own-avalon / chromium / terminal / panel / keyboard / history）"),
                };
            }
            catch (Exception ex)
            {
                result = Result.Failed(name, ex.GetType().Name + ": " + ex.Message);
            }

            results.Add(result);
            Print(result);
        }

        Console.WriteLine();
        int passed = results.Count(r => r.Passed);
        int skipped = results.Count(r => r.Skipped);
        Console.WriteLine($"通过 {passed} / {results.Count - skipped}"
                          + (skipped > 0 ? $"，未测 {skipped} 个" : ""));
        return results.All(r => r.Passed || r.Skipped) ? 0 : 1;
    }

    // ============ 目标窗口（子进程） ============

    /// <summary>子进程模式：只负责显示一个带选区的窗口，标题在选区就绪后带上 READY。</summary>
    private static int RunTarget(string kind)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var window = new Window
        {
            Width = 760,
            Height = 300,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ShowInTaskbar = true,
        };

        switch (kind)
        {
            case "edit":
            {
                window.Title = EditTitle;
                var box = new TextBox
                {
                    Text = EditText,
                    FontSize = 20,
                    Padding = new Thickness(14),
                    TextWrapping = TextWrapping.Wrap,
                    IsReadOnly = true,
                    IsInactiveSelectionHighlightEnabled = true,
                };
                window.Content = box;
                window.Show();
                window.Activate();
                box.Focus();
                SelectBox(box);
                window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                {
                    box.Focus();
                    SelectBox(box);
                    window.Title = EditReady;
                }));
                break;
            }

            case "rich":
            {
                window.Title = RichTitle;
                var run = new Run(RichText) { FontSize = 20 };
                var doc = new FlowDocument(new Paragraph(run) { Margin = new Thickness(14) });
                var rich = new RichTextBox
                {
                    Document = doc,
                    IsReadOnly = true,
                    IsInactiveSelectionHighlightEnabled = true,
                };
                window.Content = rich;
                window.Show();
                window.Activate();
                rich.Focus();
                SelectRich(rich, run);
                window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                {
                    rich.Focus();
                    SelectRich(rich, run);
                    window.Title = RichReady;
                }));
                break;
            }

            case "composer":
            {
                window.Title = ComposerTitle;

                var grid = new Grid();
                grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                var box = new TextBox
                {
                    Text = EditText,
                    FontSize = 20,
                    Padding = new Thickness(14),
                    TextWrapping = TextWrapping.Wrap,
                    IsReadOnly = true,
                    IsInactiveSelectionHighlightEnabled = true,
                };
                var composer = new TextBox { MinHeight = 44, Margin = new Thickness(14, 4, 14, 14) };

                Grid.SetRow(box, 0);
                Grid.SetRow(composer, 1);
                grid.Children.Add(box);
                grid.Children.Add(composer);
                window.Content = grid;

                // 照 QQ：窗口被重新激活时键盘焦点落在输入框（消息列表里的选区还画着），
                // 这时模拟 Ctrl+C 复制的是输入框（空），不是那段选区。
                bool first = true;
                window.Activated += (_, _) =>
                {
                    if (first)
                    {
                        first = false;
                        box.Focus();
                        SelectBox(box);
                        window.Title = ComposerReady;
                        return;
                    }
                    composer.Focus();
                };

                window.Show();
                window.Activate();
                box.Focus();
                SelectBox(box);
                window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                {
                    if (!first) return;
                    box.Focus();
                    SelectBox(box);
                    window.Title = ComposerReady;
                }));
                break;
            }

            default:
                return 2;
        }

        app.Run(window);
        return 0;
    }

    private static void SelectBox(TextBox box)
    {
        int at = box.Text.IndexOf(EditSelected, StringComparison.Ordinal);
        if (at >= 0) box.Select(at, EditSelected.Length);
    }

    private static void SelectRich(RichTextBox rich, Run run)
    {
        int at = run.Text.IndexOf(RichSelected, StringComparison.Ordinal);
        if (at < 0) return;

        TextPointer? start = run.ContentStart.GetPositionAtOffset(at);
        TextPointer? end = run.ContentStart.GetPositionAtOffset(at + RichSelected.Length);
        if (start != null && end != null) rich.Selection.Select(start, end);
    }

    private static Process StartTarget(string kind)
    {
        string exe = Environment.ProcessPath ?? throw new InvalidOperationException("取不到自己的路径");
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
        psi.ArgumentList.Add("--target");
        psi.ArgumentList.Add(kind);
        return Process.Start(psi) ?? throw new InvalidOperationException("起不了子进程");
    }

    // ============ 用例 ============

    private static Result RunEdit()
    {
        using var child = StartTarget("edit");
        try
        {
            IntPtr hwnd = WaitWindow(EditReady, 15_000);
            if (hwnd == IntPtr.Zero) return Result.Failed("edit（TextBox）", "子进程窗口没出现");
            return Measure("edit（WPF TextBox · 独立进程 " + child.Id + "）", hwnd, EditSelected,
                contains: false);
        }
        finally
        {
            Kill(child);
        }
    }

    private static Result RunRich()
    {
        using var child = StartTarget("rich");
        try
        {
            IntPtr hwnd = WaitWindow(RichReady, 15_000);
            if (hwnd == IntPtr.Zero) return Result.Failed("rich（RichTextBox）", "子进程窗口没出现");
            return Measure("rich（WPF RichTextBox · 独立进程 " + child.Id + "）", hwnd, RichSelected,
                contains: false);
        }
        finally
        {
            Kill(child);
        }
    }

    /// <summary>
    /// 同进程自有窗口：测试进程自己开的 WPF 窗口（旧规则会判定为本产品自有进程并直接返回空，现在也要照常取词）。
    /// 有选区取回选区；无选区返回空（AvalonEdit 关闭 CutCopyWholeLine，不把整行带出来）；两次都还原剪贴板。
    /// </summary>
    private static Result RunOwn(bool avalon)
    {
        string label = avalon
            ? "own-avalon（同进程 AvalonEdit：有选区取回 / 无选区不复制整行）"
            : "own（同进程 WPF TextBox：有选区取回 / 无选区返回空）";
        const string selected = "同进程自有窗口选区 ABC";
        const string full = "前缀文字 " + selected + " 后缀文字";

        EnsureApp();
        var window = new Window
        {
            Title = "LTools Selection Smoke Own",
            Width = 720,
            Height = 240,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ShowInTaskbar = true,
        };

        TextBox? box = null;
        TextEditor? editor = null;
        if (avalon)
        {
            editor = new TextEditor { Text = full, FontSize = 20 };
            // 与产品内两个 AvalonEdit 创建处（QuickNote BodyBox / SyntaxEditor）一致。
            editor.Options.CutCopyWholeLine = false;
            window.Content = editor;
        }
        else
        {
            box = new TextBox
            {
                Text = full,
                FontSize = 20,
                Padding = new Thickness(14),
                TextWrapping = TextWrapping.Wrap,
                IsReadOnly = true,
                IsInactiveSelectionHighlightEnabled = true,
            };
            window.Content = box;
        }

        int start = full.IndexOf(selected, StringComparison.Ordinal);

        void FocusSelection(int at, int length)
        {
            if (box != null)
            {
                box.Focus();
                Keyboard.Focus(box);
                box.Select(at, length);
            }
            else if (editor != null)
            {
                editor.Focus();
                Keyboard.Focus(editor.TextArea);
                editor.Select(at, length);
            }
            Pump(120);
        }

        try
        {
            window.Show();
            Pump(200);
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return Result.Failed(label, "同进程窗口没拿到 HWND");
            if (!ForceForeground(hwnd))
                return Result.Failed(label,
                    "没能把同进程窗口切到前台（前台是 " + DescribeWindow(GetForegroundWindow()) + "）");
            Pump(150);

            // 1) 有选区：真实前台同进程窗口里选中一段，取词应返回这段
            string marker1 = "ltools-selection-own-" + Guid.NewGuid().ToString("N")[..10];
            if (!WriteClipboard(marker1)) return Result.Failed(label, "写不进剪贴板标记（剪贴板被占用）");
            string before1 = ReadClipboard();
            FocusSelection(start, selected.Length);
            ForceForeground(hwnd);
            FocusSelection(start, selected.Length);
            var read1 = CaptureWithPump(SelectionCapture.DefaultTimeoutMs, out long ms1, out Exception? ex1);
            string after1 = ReadClipboard();

            // 2) 无选区：焦点控件不放选区，取词应返回空（AvalonEdit 不能把整行带出来）
            string marker2 = "ltools-selection-own-" + Guid.NewGuid().ToString("N")[..10];
            if (!WriteClipboard(marker2)) return Result.Failed(label, "写不进剪贴板标记（剪贴板被占用）");
            string before2 = ReadClipboard();
            FocusSelection(full.Length, 0);
            ForceForeground(hwnd);
            FocusSelection(full.Length, 0);
            var read2 = CaptureWithPump(SelectionCapture.DefaultTimeoutMs, out long ms2, out Exception? ex2);
            string after2 = ReadClipboard();

            var failures = new List<string>();
            if (ex1 != null) failures.Add("有选区取词异常：" + ex1.Message);
            else if (read1.State != SelectionCapture.SelectionReadState.Captured)
                failures.Add("有选区 State=" + read1.State);
            else if (!string.Equals(read1.Text ?? "", selected, StringComparison.Ordinal))
                failures.Add("有选区取回「" + Show(read1.Text ?? "") + "」，应为「" + selected + "」");
            if (!string.Equals(after1, before1, StringComparison.Ordinal))
                failures.Add("有选区后剪贴板没还原（前 " + Show(before1) + " / 后 " + Show(after1) + "）");

            if (ex2 != null) failures.Add("无选区取词异常：" + ex2.Message);
            else if (read2.State != SelectionCapture.SelectionReadState.Captured)
                failures.Add("无选区 State=" + read2.State);
            else if ((read2.Text ?? "").Length != 0)
                failures.Add(avalon
                    ? "AvalonEdit 无选区却取回「" + Show(read2.Text ?? "") + "」（不能复制整行）"
                    : "无选区却取回「" + Show(read2.Text ?? "") + "」（应为空）");
            if (!string.Equals(after2, before2, StringComparison.Ordinal))
                failures.Add("无选区后剪贴板没还原（前 " + Show(before2) + " / 后 " + Show(after2) + "）");

            bool passed = failures.Count == 0;
            string captured = Show(read1.Text ?? "") + " / 无选区="
                              + ((read2.Text ?? "").Length == 0 ? "(空)" : Show(read2.Text ?? ""));
            return new Result(label, selected, captured, ms1 + ms2,
                string.Equals(after1, before1, StringComparison.Ordinal)
                && string.Equals(after2, before2, StringComparison.Ordinal),
                passed, false,
                passed ? $"有选区 {ms1}ms / 无选区 {ms2}ms" : string.Join("；", failures));
        }
        finally
        {
            window.Close();
            Pump(100);
        }
    }

    /// <summary>
    /// 同进程窗口的取词必须让 UI 线程继续泵消息（否则 WPF 处理不了注入的 Ctrl+C）；
    /// 后台线程跑 <see cref="SelectionCapture.Capture"/>，主线程泵到它返回。
    /// </summary>
    private static SelectionCapture.SelectionReadResult CaptureWithPump(int timeoutMs, out long elapsedMs,
        out Exception? error)
    {
        var sw = Stopwatch.StartNew();
        var read = default(SelectionCapture.SelectionReadResult);
        Exception? capturedError = null;
        var worker = new Thread(() =>
        {
            try { read = SelectionCapture.Capture(timeoutMs); }
            catch (Exception ex) { capturedError = ex; }
        }) { IsBackground = true };
        worker.Start();
        while (!worker.Join(0)) Pump(15);
        sw.Stop();
        elapsedMs = sw.ElapsedMilliseconds;
        error = capturedError;
        return read;
    }

    /// <summary>
    /// 面板路径：目标窗口里选好文字 → 用真面板按「鼠标 / 键盘唤起」显示 → 点磁贴（收起面板）→ 取词。
    /// </summary>
    /// <remarks>
    /// 目标是「照 QQ 做」的窗口：重新激活时键盘焦点落进空的输入框，消息列表里的选区仍然画着。
    /// 面板只要抢了一次前台，目标就会在收起后被重新激活，焦点跟着离开选区，模拟复制只剩空内容；
    /// 面板不抢前台（两种入口都一样），目标一直拿着焦点，取词才拿得到。见 <c>SelectionCapture</c> 的说明。
    /// </remarks>
    private static Result RunPanel(bool keyboard)
    {
        string label = keyboard
            ? "keyboard（键盘唤起：面板不抢前台，仍取到目标选区）"
            : "panel（鼠标唤起：面板不抢前台，仍取到目标选区）";

        // 先预热（真宿主在启动空闲时就做完了），再开目标、选文字：面板唤醒时接的是待命窗口。
        if (!EnsurePanel()) return Result.Failed(label, "面板起不来（主题 / 配置初始化失败）");

        using var child = StartTarget("composer");
        try
        {
            IntPtr hwnd = WaitWindow(ComposerReady, 15_000);
            if (hwnd == IntPtr.Zero) return Result.Failed(label, "子进程窗口没出现");

            string marker = "ltools-selection-smoke-" + Guid.NewGuid().ToString("N")[..10];
            if (!WriteClipboard(marker)) return Result.Failed(label, "写不进剪贴板标记（剪贴板被占用）");
            string before = ReadClipboard();

            if (!ForceForeground(hwnd))
                return Result.Failed(label,
                    "没能把目标窗口切到前台（前台是 " + DescribeWindow(GetForegroundWindow()) + "）");
            Thread.Sleep(300);

            // 真面板、真唤起路径：鼠标长按传「光标下的那个窗口」，键盘 / 托盘传 0（按前台算）。
            ShowPanelForTest(hwnd, keyboard);
            for (int i = 0; i < 10; i++) Pump(100);   // 给显示 / 延迟激活留一秒：面板要是抢了前台，这里能抓出来

            IntPtr foreground = GetForegroundWindow();
            bool foregroundKept = foreground == hwnd;
            string titleAtCapture = TitleOf(hwnd);

            // CapsLock+T 再按一次 = 同一个 Toggle：面板不拿前台也要关得掉（全局钩子不依赖前台）。
            bool toggleClosed = true;
            if (keyboard)
            {
                LTools.Features.SuperPanel.Toggle();
                Pump(300);
                toggleClosed = !LTools.Features.SuperPanel.IsOpen;
                ShowPanelForTest(hwnd, keyboard);
                for (int i = 0; i < 5; i++) Pump(100);
            }

            // 点磁贴执行的那一步：ExecuteAction → CloseAfterUse（未钉住时收起面板）→ ActionExecutor.RunRef。
            // 真鼠标点击，才能验出「点磁贴」本身会不会把面板激活。
            bool clicked = ClickPanelTile(_panelActionId);
            Pump(600);
            bool clickKept = GetForegroundWindow() == hwnd;

            var sw = Stopwatch.StartNew();
            var read = default(SelectionCapture.SelectionReadResult);
            Exception? error = null;
            var worker = new Thread(() =>
            {
                try { read = SelectionCapture.Capture(SelectionCapture.DefaultTimeoutMs); }
                catch (Exception ex) { error = ex; }
            }) { IsBackground = true };
            worker.Start();
            worker.Join();
            sw.Stop();

            // 钉住（工具盘）：面板不收，取词照样要在面板开着的时候成功
            // （面板不拿前台，点磁贴也不动目标程序的焦点）。
            ShowPanelForTest(hwnd, keyboard);
            Pump(600);
            PinPanel(true);
            Pump(300);
            bool pinnedOpen = LTools.Features.SuperPanel.IsOpen;
            var pinnedRead = SelectionCapture.Capture(SelectionCapture.DefaultTimeoutMs);
            PinPanel(false);

            if (LTools.Features.SuperPanel.IsOpen) LTools.Features.SuperPanel.Close();
            Pump(300);

            string captured = read.Text ?? "";
            string after = ReadClipboard();
            bool clipboardSame = string.Equals(after, before, StringComparison.Ordinal);
            bool textOk = string.Equals(captured, EditSelected, StringComparison.Ordinal);
            bool stateOk = read.State == SelectionCapture.SelectionReadState.Captured;
            bool pinnedOk = pinnedOpen
                            && pinnedRead.State == SelectionCapture.SelectionReadState.Captured
                            && string.Equals(pinnedRead.Text, EditSelected, StringComparison.Ordinal);

            string? note = null;
            if (error != null)
                note = "取词抛异常：" + error.Message;
            else if (!clicked)
                note = "没找到面板上的磁贴（临时数据根里的动作没进面板）";
            else if (!foregroundKept)
                note = "面板抢了前台（唤起后前台是 " + DescribeWindow(foreground)
                       + "）；目标窗口重新激活后焦点被应用挪走，模拟复制不再作用在那段选区上";
            else if (!clickKept)
                note = "点磁贴时面板抢了前台（前台是 " + DescribeWindow(GetForegroundWindow()) + "）";
            else if (!stateOk)
                note = "这一轮没跑：State = " + read.State;
            else if (!textOk)
                note = "取回的文本与选区不一致（读取时窗口标题「" + titleAtCapture + "」，"
                       + (foregroundKept ? "前台仍是目标" : "前台在面板上") + "）";
            if (!clipboardSame)
                note = (note == null ? "" : note + "；") + "剪贴板没还原";
            if (!pinnedOk)
                note = (note == null ? "" : note + "；")
                       + "钉住状态下没取到选区（面板还开着=" + pinnedOpen + "，State = " + pinnedRead.State + "）";
            if (!toggleClosed)
                note = (note == null ? "" : note + "；") + "再按一次 CapsLock+T（Toggle）没关掉面板";

            return new Result(label, EditSelected, captured, sw.ElapsedMilliseconds, clipboardSame,
                foregroundKept && clickKept && clicked && stateOk && textOk && clipboardSame && pinnedOk
                && toggleClosed, false, note);
        }
        finally
        {
            Kill(child);
        }
    }

    // ============ 真面板（测试进程里就相当于宿主） ============

    private static Application? _panelApp;
    private static string? _panelRoot;
    private static string _panelActionId = "";

    /// <summary>测试进程共用一个 WPF Application（同进程自有窗口与后面的面板用例都要）。</summary>
    private static Application EnsureApp()
    {
        if (_panelApp != null) return _panelApp;

        _panelApp = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        _panelApp.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/LTools;component/Themes/Modern.xaml", UriKind.Absolute),
        });
        return _panelApp;
    }

    /// <summary>给面板准备一个临时数据根（不碰用户配置）、一个磁贴与主题资源，只做一次。</summary>
    private static bool EnsurePanel()
    {
        try
        {
            if (_panelRoot != null) return true;
            EnsureApp();

            _panelRoot = Path.Combine(Path.GetTempPath(),
                "ltools-selection-panel-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(_panelRoot);
            ConfigStore.Initialize(Path.Combine(_panelRoot, "LTools.json"));

            var action = new ActionDto { Name = "面板取词冒烟", Icon = "app" };
            if (!ConfigStore.AddAction(action)) return false;
            _panelActionId = action.Id;

            var panel = PanelLibrary.Current;
            if (panel.Global.Scenes.Count == 0)
                panel.Global.Scenes.Add(new PanelSceneDto { Id = "s1", Name = "全局" });
            if (panel.Global.Scenes[0].Groups.Count == 0)
                panel.Global.Scenes[0].Groups.Add(new PanelGroupDto { Id = "g1", Name = "常用" });
            panel.Global.Scenes[0].Groups[0].Actions.Clear();
            panel.Global.Scenes[0].Groups[0].Actions.Add(_panelActionId);
            PanelLibrary.Save();

            // 和真宿主一样先预热一份待命窗口：第一次唤起接的是「已经 Show/Hide 过一次」的窗口。
            LTools.Features.SuperPanel.Prewarm();
            Pump(1600);
            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine("面板初始化失败：" + ex);
            return false;
        }
    }

    /// <summary>按入口显示面板：鼠标长按传「光标下的窗口」，键盘 / 托盘 / 动作单元传 0（按前台窗口算）。</summary>
    private static void ShowPanelForTest(IntPtr target, bool keyboard) =>
        LTools.Features.SuperPanel.Show(keyboard ? IntPtr.Zero : target, 200, 200);

    /// <summary>钉住 / 取消钉住面板（真窗口的私有 SetPinned）。钉住 = 跑动作后面板不收。</summary>
    private static void PinPanel(bool pinned)
    {
        try
        {
            Window? panel = Application.Current?.Windows
                .OfType<Window>()
                .FirstOrDefault(w => w is LTools.Views.SuperPanelWindow);
            panel?.GetType()
                .GetMethod("SetPinned", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.Invoke(panel, new object[] { pinned });
            Pump(200);
        }
        catch
        {
            // 钉不住就不测钉住的路径（上面的断言会红）。
        }
    }

    /// <summary>在真面板上点一下磁贴（真鼠标点击，走 ExecuteAction → CloseAfterUse → 转给执行器）。</summary>
    private static bool ClickPanelTile(string actionId)
    {
        Window? panel = Application.Current?.Windows
            .OfType<Window>()
            .FirstOrDefault(w => w.IsVisible && w is LTools.Views.SuperPanelWindow);
        if (panel == null) return false;

        Button? tile = Descendants(panel)
            .OfType<Button>()
            .FirstOrDefault(b => b.Tag is PanelTileRef tref
                                 && string.Equals(tref.ActionId, actionId, StringComparison.Ordinal));
        if (tile == null || tile.ActualWidth <= 0 || tile.ActualHeight <= 0) return false;

        Point center = tile.PointToScreen(new Point(tile.ActualWidth / 2, tile.ActualHeight / 2));
        SetCursorPos((int)Math.Round(center.X), (int)Math.Round(center.Y));
        Thread.Sleep(120);
        mouse_event(MouseeventfLeftdown, 0, 0, 0, (IntPtr)0x1234ABCD);
        Thread.Sleep(60);
        mouse_event(MouseeventfLeftup, 0, 0, 0, (IntPtr)0x1234ABCD);
        return true;
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (DependencyObject inner in Descendants(child)) yield return inner;
        }
    }

    private const uint MouseeventfLeftdown = 0x0002;
    private const uint MouseeventfLeftup = 0x0004;

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint flags, int dx, int dy, uint data, IntPtr extraInfo);

    /// <summary>跑一小段消息泵：面板显示 / 收起都是 WPF 操作，测试进程没有 Application.Run。</summary>
    private static void Pump(int ms)
    {
        var frame = new DispatcherFrame();
        var stop = new DispatcherTimer(TimeSpan.FromMilliseconds(ms), DispatcherPriority.Background,
            (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
        stop.Start();
        Dispatcher.PushFrame(frame);
        stop.Stop();
    }

    private static Result RunChromium()
    {
        string? browser = FindBrowser();
        if (browser == null) return Result.Skip("chromium", "没找到 Edge / Chrome，本机不可用");

        string dir = Path.Combine(Path.GetTempPath(), "ltools-selection-smoke");
        Directory.CreateDirectory(dir);

        string page = Path.Combine(dir, "page-" + Guid.NewGuid().ToString("N")[..8] + ".html");
        string profile = Path.Combine(dir, "profile-" + Guid.NewGuid().ToString("N")[..8]);
        File.WriteAllText(page, ChromiumPage(), new UTF8Encoding(false));

        var psi = new ProcessStartInfo(browser) { UseShellExecute = false };
        psi.ArgumentList.Add("--app=file:///" + page.Replace('\\', '/'));
        psi.ArgumentList.Add("--user-data-dir=" + profile);
        psi.ArgumentList.Add("--no-first-run");
        psi.ArgumentList.Add("--no-default-browser-check");
        psi.ArgumentList.Add("--disable-sync");
        psi.ArgumentList.Add("--disable-extensions");
        psi.ArgumentList.Add("--disable-background-mode");

        Process? proc = null;
        IntPtr hwnd = IntPtr.Zero;
        try
        {
            proc = Process.Start(psi);
            if (proc == null) return Result.Failed("chromium", "启动浏览器失败");

            hwnd = WaitWindowPrefix(ChromiumReady, 40_000);
            if (hwnd == IntPtr.Zero)
                return Result.Failed("chromium（" + Path.GetFileName(browser) + "）",
                    "窗口没出现，或页面脚本没跑完（没等到 READY 标题）");

            return Measure("chromium（" + Path.GetFileName(browser) + " · 静态页 · 进程 " + proc.Id + "）",
                hwnd, ChromiumSelected, contains: false,
                afterForeground: h =>
                {
                    // 新开的 Chromium 窗口：窗口被激活与文档拿到焦点不是同一时刻，
                    // 页面焦点没到位就注入 Ctrl+C 会复制空内容；等页面报出 F 后再留一小段稳定时间。
                    var wait = Stopwatch.StartNew();
                    while (wait.ElapsedMilliseconds < 3000 &&
                           !TitleOf(h).Contains(" F ", StringComparison.Ordinal))
                        Thread.Sleep(100);
                    Thread.Sleep(400);
                });
        }
        finally
        {
            // 模板里的 msedge.exe 只是启动器：真浏览器往往不是它的子进程，
            // 直接杀启动器会留下整套后台进程（还会占着剪贴板）。先关窗口让它自己退，退不掉再按窗口进程树杀。
            CloseBrowser(hwnd, proc);
            TryDelete(profile);
            TryDelete(page);
        }
    }

    private static Result RunTerminal()
    {
        string alias = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "WindowsApps", "wt.exe");
        if (!File.Exists(alias))
            return Result.Skip("terminal（Windows Terminal）", "找不到 wt.exe，本机不可用");

        // Windows Terminal 是单实例转发：新窗口会落在正在运行的那个进程里。
        // 那个进程要是管理员身份，普通权限的冒烟向它注入会被 UIPI 挡掉，测出来只会是空结果。
        foreach (Process terminal in Process.GetProcessesByName("WindowsTerminal"))
        {
            using (terminal)
            {
                int rid = IntegrityRid((uint)terminal.Id);
                if (rid >= HighIntegrityRid)
                    return Result.Skip("terminal（Windows Terminal）",
                        "正在运行的 Terminal 是管理员进程（pid " + terminal.Id
                        + "），普通权限的冒烟无法向它注入（UIPI）");
            }
        }

        var before = TerminalWindows();
        var psi = new ProcessStartInfo(alias) { UseShellExecute = false, CreateNoWindow = true };
        foreach (string arg in new[] { "-w", "new", "cmd.exe", "/k", "echo " + TerminalMarker })
            psi.ArgumentList.Add(arg);

        Process? launcher = null;
        try
        {
            try { launcher = Process.Start(psi); } catch { /* 转发到已有进程时可能直接失败 */ }

            IntPtr hwnd = WaitNewTerminalWindow(before, 20_000);
            if (hwnd == IntPtr.Zero)
                return Result.Skip("terminal（Windows Terminal）", "没能开出新窗口（wt -w new 不可用）");

            Thread.Sleep(2000);   // 等 cmd 启动并打出标记行

            return Measure("terminal（Windows Terminal）", hwnd, TerminalMarker, contains: true,
                afterForeground: _ =>
                {
                    // 终端没有可编程的选区接口：Ctrl+Shift+A 全选缓冲区，再由取词那一步复制。
                    using (InputGate.Enter(InputKind.Keyboard))
                        InputHelper.Combo((ushort)Win32.VkControl, (ushort)Win32.VkShift, (ushort)'A');
                    Thread.Sleep(300);
                });
        }
        finally
        {
            launcher?.Dispose();
            // 只关我们刚开出来的那个窗口（终端转发到已有窗口时不会命中）。
            CloseWindow(before);
        }
    }

    /// <summary>
    /// 剪贴板历史还原：先往剪贴板写两条不同文本（系统会把它们记进 Win+V 历史），
    /// 再按序号把较早那条还原回剪贴板，断言剪贴板里读到的就是它。
    /// 历史没开 / 被组策略禁用 / 剪贴板被占用都按「未测」跳过。
    /// </summary>
    private static Result RunHistory()
    {
        const string label = "history（剪贴板历史还原）";
        if (!ClipboardHistory.IsEnabled())
            return Result.Skip(label, "系统没开剪贴板历史（设置 → 系统 → 剪贴板）");

        string older = "LTools 历史还原较早 A " + Guid.NewGuid().ToString("N")[..6];
        string newer = "LTools 历史还原较晚 B " + Guid.NewGuid().ToString("N")[..6];

        NativeClipboard.TryGetText(out string keep);
        try
        {
            if (!NativeClipboard.SetText(older)) return Result.Skip(label, "剪贴板被占用，写不进标记");
            Thread.Sleep(600);
            if (!NativeClipboard.SetText(newer)) return Result.Skip(label, "剪贴板被占用，写不进标记");

            // 历史服务收条目有延迟：等到两条都出现，并记下较早那条的序号。
            int olderIndex = -1;
            int newerIndex = -1;
            DateTime deadline = DateTime.UtcNow.AddSeconds(8);
            while (DateTime.UtcNow < deadline && (olderIndex < 0 || newerIndex < 0))
            {
                var entries = ClipboardHistory.List(0, out string? error);
                if (error != null) return Result.Skip(label, "读不到剪贴板历史：" + error);

                for (int i = 0; i < entries.Count; i++)
                {
                    if (entries[i].Text == older) olderIndex = i;
                    else if (entries[i].Text == newer) newerIndex = i;
                }

                if (olderIndex < 0 || newerIndex < 0) Thread.Sleep(250);
            }

            if (olderIndex < 0 || newerIndex < 0)
                return Result.Skip(label, "等不到刚写的两条进历史（系统可能没记录本程序的复制）");

            var unit = StepRegistry.Default.Get("clipboard.history");
            var step = Step.Of("clipboard.history")
                .WithText("operation", "restore")
                .With("index", StepArg.FromNumber(olderIndex));
            foreach (OutputSpec output in unit.Spec.Outputs) step.Out[output.Key] = output.Key;
            var program = new ActionProgram { Name = "clipboard.history" };
            program.Steps.Add(step);

            var result = new ActionEngine().Run(program);
            if (!result.Ok)
                return Result.Failed(label, "还原失败：" + result.Error);

            string restored = "";
            for (int attempt = 0; attempt < 20 && restored.Length == 0; attempt++)
            {
                if (NativeClipboard.TryGetText(out string text)) restored = text;
                else Thread.Sleep(100);
            }

            bool same = restored == older;
            return new Result(label, older, restored, 0, same, same, false,
                same ? "第 " + olderIndex + " 条还原成功" : "剪贴板里不是那条（被别的程序抢走了？）");
        }
        finally
        {
            if (keep.Length > 0) NativeClipboard.SetText(keep);
        }
    }

    /// <summary>判据：先写剪贴板标记、置前台，再从后台线程取词，最后比对文本与剪贴板。</summary>
    private static Result Measure(string label, IntPtr hwnd, string selected, bool contains,
        Action<IntPtr>? afterForeground = null)
    {
        string marker = "ltools-selection-smoke-" + Guid.NewGuid().ToString("N")[..10];
        if (!WriteClipboard(marker))
            return Result.Failed(label, "写不进剪贴板标记（剪贴板被占用）");
        string before = ReadClipboard();

        if (!ForceForeground(hwnd))
            return Result.Failed(label,
                "没能把目标窗口切到前台（前台是 " + DescribeWindow(GetForegroundWindow()) + "）");

        afterForeground?.Invoke(hwnd);
        string titleAtCapture = TitleOf(hwnd);

        var sw = Stopwatch.StartNew();
        var read = default(SelectionCapture.SelectionReadResult);
        Exception? error = null;
        var worker = new Thread(() =>
        {
            try { read = SelectionCapture.Capture(SelectionCapture.DefaultTimeoutMs); }
            catch (Exception ex) { error = ex; }
        }) { IsBackground = true };
        worker.Start();
        worker.Join();
        sw.Stop();

        string captured = read.Text ?? "";
        string after = ReadClipboard();
        bool clipboardSame = string.Equals(after, before, StringComparison.Ordinal);
        bool textOk = contains
            ? captured.Contains(selected, StringComparison.Ordinal)
            : string.Equals(captured, selected, StringComparison.Ordinal);
        bool stateOk = read.State == SelectionCapture.SelectionReadState.Captured;

        string? note = null;
        if (error != null) note = "取词抛异常：" + error.Message;
        else if (!stateOk) note = "这一轮没跑：State = " + read.State;
        else if (!textOk) note = "取回的文本与选区不一致（读取时窗口标题「" + titleAtCapture + "」）";
        if (!clipboardSame)
            note = (note == null ? "" : note + "；") + "剪贴板没还原（前 " + Show(before) + " / 后 " + Show(after) + "）";

        return new Result(label, selected, captured, sw.ElapsedMilliseconds, clipboardSame,
            stateOk && textOk && clipboardSame, false, note);
    }

    // ============ 剪贴板 ============

    private static bool WriteClipboard(string text)
    {
        // 剪贴板可能正被上一个用例杀掉的浏览器 / 剪贴板管理器占着，多等一会儿再写。
        for (int attempt = 0; attempt < 30; attempt++)
        {
            try
            {
                Clipboard.SetDataObject(text, copy: true);
                if (NativeClipboard.TryGetText(out string back)) return back == text;
            }
            catch
            {
                // 剪贴板被占用：等一会儿再写
            }
            Thread.Sleep(100);
        }
        return false;
    }

    /// <summary>按 Win32 层读剪贴板文本：还原写的也是这一层，OLE 层在本进程里可能还停在旧状态。</summary>
    private static string ReadClipboard()
    {
        for (int attempt = 0; attempt < 20; attempt++)
        {
            if (NativeClipboard.TryGetText(out string text)) return text;
            Thread.Sleep(100);
        }
        return "(读不出)";
    }

    // ============ 窗口 ============

    private const int SwRestore = 9;
    private const uint WmClose = 0x0010;

    /// <summary>令牌完整性级别：普通用户 0x1000、管理员 0x2000、系统 0x3000。</summary>
    private const int HighIntegrityRid = 0x2000;
    private const int TokenIntegrityLevel = 25;
    private const uint TokenQuery = 0x0008;
    private const uint ProcessQueryLimitedInformation = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr token, int infoClass, IntPtr info, int length,
        out int needed);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    /// <summary>
    /// 进程令牌的完整性级别 RID；查不到（权限不足 / 进程已退出）返回 -1。
    /// 只用来判断「能不能向这个进程的窗口注入」：目标级别更高就只能跳过。
    /// </summary>
    private static int IntegrityRid(uint pid)
    {
        IntPtr process = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (process == IntPtr.Zero) return -1;

        try
        {
            if (!OpenProcessToken(process, TokenQuery, out IntPtr token)) return -1;

            try
            {
                GetTokenInformation(token, TokenIntegrityLevel, IntPtr.Zero, 0, out int size);
                if (size <= 0) return -1;

                IntPtr buffer = Marshal.AllocHGlobal(size);
                try
                {
                    if (!GetTokenInformation(token, TokenIntegrityLevel, buffer, size, out _)) return -1;

                    IntPtr sid = Marshal.ReadIntPtr(buffer);
                    int subAuthorities = Marshal.ReadByte(sid, 1);
                    if (subAuthorities <= 0) return -1;
                    return Marshal.ReadInt32(sid, 8 + (subAuthorities - 1) * 4);
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            finally
            {
                CloseHandle(token);
            }
        }
        finally
        {
            CloseHandle(process);
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowW(string? className, string windowName);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumProc callback, IntPtr param);

    private delegate bool EnumProc(IntPtr hwnd, IntPtr param);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr hwnd, StringBuilder name, int count);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hwnd, StringBuilder text, int count);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int command);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint attach, uint attachTo, bool on);

    private static IntPtr WaitWindow(string title, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            IntPtr hwnd = FindWindowW(null, title);
            if (hwnd != IntPtr.Zero && IsWindowVisible(hwnd)) return hwnd;
            Thread.Sleep(100);
        }
        return IntPtr.Zero;
    }

    private static IntPtr WaitWindowPrefix(string prefix, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows((hwnd, _) =>
            {
                if (!IsWindowVisible(hwnd) || !TitleOf(hwnd).StartsWith(prefix, StringComparison.Ordinal))
                    return true;
                found = hwnd;
                return false;
            }, IntPtr.Zero);

            if (found != IntPtr.Zero) return found;
            Thread.Sleep(100);
        }
        return IntPtr.Zero;
    }

    private static string TitleOf(IntPtr hwnd)
    {
        var text = new StringBuilder(256);
        GetWindowTextW(hwnd, text, text.Capacity);
        return text.ToString();
    }

    private static HashSet<IntPtr> TerminalWindows()
    {
        var set = new HashSet<IntPtr>();
        EnumWindows((hwnd, _) =>
        {
            if (IsWindowVisible(hwnd) && ClassOf(hwnd) == "CASCADIA_HOSTING_WINDOW_CLASS")
                set.Add(hwnd);
            return true;
        }, IntPtr.Zero);
        return set;
    }

    private static IntPtr WaitNewTerminalWindow(HashSet<IntPtr> before, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            foreach (IntPtr hwnd in TerminalWindows())
                if (!before.Contains(hwnd)) return hwnd;
            Thread.Sleep(150);
        }
        return IntPtr.Zero;
    }

    private static void CloseWindow(HashSet<IntPtr> before)
    {
        foreach (IntPtr hwnd in TerminalWindows())
            if (!before.Contains(hwnd)) PostMessage(hwnd, WmClose, IntPtr.Zero, IntPtr.Zero);
    }

    /// <summary>把目标窗口切到前台；Windows 的前台锁会让单独一次调用常常失败，所以带线程输入挂接重试。</summary>
    private static bool ForceForeground(IntPtr hwnd)
    {
        for (int attempt = 0; attempt < 4; attempt++)
        {
            if (GetForegroundWindow() == hwnd) return true;

            ShowWindow(hwnd, SwRestore);
            uint foregroundThread = GetWindowThreadProcessId(GetForegroundWindow(), out _);
            uint thisThread = GetCurrentThreadId();
            bool attached = foregroundThread != 0 && foregroundThread != thisThread
                            && AttachThreadInput(thisThread, foregroundThread, true);
            try
            {
                BringWindowToTop(hwnd);
                SetForegroundWindow(hwnd);
            }
            finally
            {
                if (attached) AttachThreadInput(thisThread, foregroundThread, false);
            }

            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 700)
            {
                if (GetForegroundWindow() == hwnd) return true;
                Thread.Sleep(50);
            }
        }
        return GetForegroundWindow() == hwnd;
    }

    private static string ClassOf(IntPtr hwnd)
    {
        var text = new StringBuilder(256);
        return GetClassNameW(hwnd, text, text.Capacity) > 0 ? text.ToString() : "";
    }

    private static string DescribeWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return "空";
        var text = new StringBuilder(256);
        GetWindowTextW(hwnd, text, text.Capacity);
        return "0x" + hwnd.ToString("X") + " 「" + text + "」";
    }

    // ============ 浏览器页面 ============

    private static string ChromiumPage() => $$"""
        <!doctype html>
        <html lang="zh">
        <head>
        <meta charset="utf-8">
        <title>LTools Selection Smoke</title>
        <style>
          body { font: 20px "Microsoft YaHei UI", "Segoe UI", sans-serif; margin: 40px; }
          p { margin: 0 0 18px; }
        </style>
        </head>
        <body>
        <p>这是 Chromium 内核窗口的取词冒烟页面。</p>
        <p id="target">{{ChromiumSelected}}</p>
        <p>选区落在中间那一段，上下两段用来确认不是整页选中。</p>
        <script>
          const target = document.getElementById('target');
          const reselect = () => {
            const node = target.firstChild;
            const range = document.createRange();
            range.setStart(node, 0);
            range.setEnd(node, node.textContent.length);
            const selection = window.getSelection();
            selection.removeAllRanges();
            selection.addRange(range);
            document.title = '{{ChromiumReady}} ' + (document.hasFocus() ? 'F' : 'N')
                             + ' L' + getSelection().toString().length;
          };
          window.addEventListener('load', reselect);
          window.addEventListener('focus', reselect);
          window.addEventListener('blur', reselect);
          setInterval(reselect, 150);
        </script>
        </body>
        </html>
        """;

    private static string? FindBrowser()
    {
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string[] candidates =
        {
            Path.Combine(pf86, @"Microsoft\Edge\Application\msedge.exe"),
            Path.Combine(pf, @"Microsoft\Edge\Application\msedge.exe"),
            Path.Combine(pf, @"Google\Chrome\Application\chrome.exe"),
            Path.Combine(pf86, @"Google\Chrome\Application\chrome.exe"),
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    // ============ 杂项 ============

    /// <summary>关掉浏览器窗口；退不掉的进程按窗口所属进程整棵树杀，别留下后台实例。</summary>
    private static void CloseBrowser(IntPtr hwnd, Process? launcher)
    {
        if (hwnd != IntPtr.Zero)
        {
            PostMessage(hwnd, WmClose, IntPtr.Zero, IntPtr.Zero);

            uint pid = GetWindowThreadProcessId(hwnd, out _);
            var wait = Stopwatch.StartNew();
            while (wait.ElapsedMilliseconds < 5000 && StillRunning(pid))
                Thread.Sleep(100);

            if (pid != 0 && StillRunning(pid))
            {
                try { Process.GetProcessById((int)pid).Kill(entireProcessTree: true); } catch { }
            }
        }

        if (launcher != null) Kill(launcher);
    }

    private static bool StillRunning(uint pid)
    {
        if (pid == 0) return false;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return !process.HasExited;
        }
        catch
        {
            return false;
        }
    }

    private static void Kill(Process process)
    {
        try { process.Kill(entireProcessTree: true); } catch { }
        try { process.WaitForExit(3000); } catch { }
    }

    /// <summary>删临时文件 / 目录：浏览器退场后句柄还要过一会儿才放，重试几次。</summary>
    private static void TryDelete(string path)
    {
        for (int attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
                else if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
                return;
            }
            catch
            {
                Thread.Sleep(200);
            }
        }
    }

    private static string Show(string text) =>
        "\"" + text.Replace("\r", "\\r").Replace("\n", "\\n") + "\"";

    private static void Print(Result result)
    {
        Console.WriteLine("   用例    : " + result.Label);
        Console.WriteLine("   选中文本: " + Show(result.Selected));
        Console.WriteLine("   取回文本: " + (result.Captured == null ? "(没取)" : Show(result.Captured)));
        Console.WriteLine("   剪贴板  : " + (result.Captured == null
            ? "-"
            : result.ClipboardSame ? "前后一致" : "前后不一致"));
        Console.WriteLine("   耗时    : " + result.ElapsedMs + "ms");
        Console.WriteLine("   结论    : " + (result.Passed ? "通过" : result.Skipped ? "未测" : "失败")
                          + (result.Note == null ? "" : " — " + result.Note));
    }

    private sealed record Result(
        string Label, string Selected, string? Captured, long ElapsedMs,
        bool ClipboardSame, bool Passed, bool Skipped, string? Note)
    {
        public static Result Failed(string label, string note) =>
            new(label, "-", null, 0, false, false, false, note);

        public static Result Skip(string label, string note) =>
            new(label, "-", null, 0, false, false, true, note);
    }
}
