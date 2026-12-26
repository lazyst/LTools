using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Link;
using LTools.Views;

namespace ProgressSmoke;

/// <summary>
/// 宿主交互窗的真机冒烟：进程内同时扮演宿主（<see cref="LinkServer"/> + <see cref="UiDialogHost"/>）
/// 与执行器（<see cref="LinkWorker"/> + 动作引擎），真跑脚本里的
/// <c>lt.Ui.Progress</c> / <c>lt.Ui.Form</c> / <c>lt.Ui.SelectMany</c>。
/// </summary>
internal static class Program
{
    private static int _pass, _fail;
    private static LinkServer? _server;

    [STAThread]
    private static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        SetProcessDpiAwarenessContext(new IntPtr(-4));

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/LTools;component/Themes/Modern.xaml"),
        });
        int code = 1;
        app.Startup += async (_, _) =>
        {
            try { code = await RunAsync(app); }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                code = 1;
            }

            LinkWorker.Stop();
            if (_server != null) await _server.DisposeAsync();
            app.Shutdown(code);
        };
        app.Run();
        return code;
    }

    private static async Task<int> RunAsync(Application app)
    {
        string root = Path.Combine(Path.GetTempPath(), "opencode", "progress-smoke");
        Directory.CreateDirectory(root);

        Ui.Initialize(app.Dispatcher);
        string secret = LinkToken.Ensure();
        _server = new LinkServer(LinkToken.PipeName, secret, Handle);
        _server.Start();
        LinkWorker.Start();

        await WaitUntil(() => LinkWorker.IsConnected, 8000);
        Check(LinkWorker.IsConnected, "执行器连上宿主（链路环回）");
        if (!LinkWorker.IsConnected) return _fail == 0 ? 0 : 1;

        await ProgressScenarioAsync(root);
        await FormScenarioAsync(confirm: true);
        await FormScenarioAsync(confirm: false);
        await SelectManyScenarioAsync();

        Console.WriteLine($"通过 {_pass} / 失败 {_fail}");
        return _fail == 0 ? 0 : 1;
    }

    private static Task<LinkMessage> Handle(LinkChannel channel, LinkMessage request) =>
        UiDialogHost.TryHandleAsync(request)
        ?? Task.FromResult(LinkMessage.Response(request, error: "未知请求"));

    // ============ 进度窗 ============

    private static async Task ProgressScenarioAsync(string root)
    {
        const string source = """
            string Main()
            {
                for (int i = 10; i <= 90; i += 10)
                {
                    lt.Ui.Progress(mode: "update", value: i, text: "第 " + i + " 步", key: "demo");
                    System.Threading.Thread.Sleep(120);
                }
                lt.Ui.Progress(mode: "close", key: "demo");
                return "done";
            }
            """;

        var watch = Stopwatch.StartNew();
        Task<ActionRunResult> run = Task.Run(() => RunScript(source));
        double? at10 = null, at50 = null, at90 = null;
        string shot10 = Path.Combine(root, "progress-10.png");
        string shot50 = Path.Combine(root, "progress-50.png");
        string shot90 = Path.Combine(root, "progress-90.png");

        int? windowHash = null;
        int maxWindows = 0;
        while (!run.IsCompleted)
        {
            List<ProgressWindow> open = app()?.Windows.OfType<ProgressWindow>().Where(w => !w.IsClosed).ToList()
                ?? new List<ProgressWindow>();
            maxWindows = Math.Max(maxWindows, open.Count);
            ProgressWindow? window = open.FirstOrDefault();
            if (window != null)
            {
                windowHash ??= window.GetHashCode();
                if (at10 == null && window.Percent <= 12)
                {
                    at10 = window.Percent;
                    Capture(window, shot10);
                }
                if (at50 == null && window.Percent >= 50)
                {
                    at50 = window.Percent;
                    Capture(window, shot50);
                }
                if (at90 == null && window.Percent >= 90)
                {
                    at90 = window.Percent;
                    Capture(window, shot90);
                }
            }

            await Task.Delay(15);
        }

        watch.Stop();
        ActionRunResult result = await run;
        Check(result.Ok, "进度脚本真跑成功：" + result.Error);
        Check(result.Ok && result.Variables.TryGetValue("value", out Value? value) && value!.AsText() == "done",
            "进度脚本返回值 done");
        Check(at10 is >= 10 and <= 12, $"看见 10% 附近的状态（{at10?.ToString() ?? "没抓到"}）");
        Check(at50 is >= 50 and <= 60, $"看见 50% 附近的状态（{at50?.ToString() ?? "没抓到"}）");
        Check(at90 is >= 90 and <= 100, $"看见 90% 附近的状态（{at90?.ToString() ?? "没抓到"}）");
        Check(!app()!.Windows.OfType<ProgressWindow>().Any(w => !w.IsClosed), "脚本关窗后窗口已消失");
        Check(maxWindows == 1, $"同一复用键最多一扇窗口（实际同时 {maxWindows} 扇）");
        Check(windowHash != null, "看见过同一扇进度窗的多次更新");
        Check(watch.ElapsedMilliseconds < 6000,
            $"进度更新不阻塞脚本（9 次更新 + 关窗共 {watch.ElapsedMilliseconds} ms）");

        foreach (string shot in new[] { shot10, shot50, shot90 })
            Check(File.Exists(shot) && new FileInfo(shot).Length > 1000, "截图写出了：" + shot);

        Console.WriteLine($"进度截图：{shot10} / {shot50} / {shot90}");
    }

    // ============ 声明式表单 ============

    private static async Task FormScenarioAsync(bool confirm)
    {
        const string source = """
            string Main()
            {
                var form = lt.Ui.Form(
                    "[{\"key\":\"name\",\"label\":\"姓名\",\"type\":\"text\",\"required\":true}," +
                    "{\"key\":\"age\",\"label\":\"年龄\",\"type\":\"integer\"}]",
                    title: "表单冒烟", timeoutMs: 8000);
                if (!form.Found) return "cancel:" + form.Values.AsObject().Count;
                return form.Values.GetMember("name").AsText() + "|" +
                    form.Values.GetMember("age").AsNumber().ToString(
                        System.Globalization.CultureInfo.InvariantCulture);
            }
            """;

        Task<ActionRunResult> run = Task.Run(() => RunScript(source));
        bool filled = await FillFormAsync(confirm, 5000);
        Check(filled, confirm ? "找到表单并点了确定" : "找到表单并点了取消");

        ActionRunResult result = await run;
        Check(result.Ok, "表单脚本真跑成功：" + result.Error);
        string value = result.Ok && result.Variables.TryGetValue("value", out Value? output)
            ? output!.AsText()
            : "<失败：" + result.Error + ">";
        if (confirm)
            Check(value == "张三|42", $"字段 JSON 两种类型读回 name|age（实际 {value}）");
        else
            Check(value == "cancel:0", $"取消时 found=false 且 values 为空对象（实际 {value}）");
    }

    private static async Task<bool> FillFormAsync(bool confirm, int timeoutMs)
    {
        string buttonText = confirm ? "确定" : "取消";
        long started = Environment.TickCount64;
        while (Environment.TickCount64 - started < timeoutMs)
        {
            FormDialog? dialog = app()?.Windows.OfType<FormDialog>().FirstOrDefault();
            if (dialog != null)
            {
                List<TextBox> boxes = Descendants<TextBox>(dialog).ToList();
                Button? button = Descendants<Button>(dialog)
                    .FirstOrDefault(b => string.Equals(b.Content as string, buttonText, StringComparison.Ordinal));
                if (boxes.Count >= 2 && button != null)
                {
                    boxes[0].Text = "张三";
                    boxes[1].Text = "42";
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await Task.Delay(100);
                    return true;
                }
            }

            await Task.Delay(30);
        }

        return false;
    }

    // ============ 多选 ============

    /// <summary>
    /// 多选窗：预勾选回填、全选 / 清空、真点两行再点确定，脚本读回 values 与候选同序；
    /// 结果由脚本用 <c>lt.Ui.ShowText</c> 显示，留一张截图再关掉。
    /// </summary>
    private static async Task SelectManyScenarioAsync()
    {
        const string source = """
            string Main()
            {
                var picked = lt.Ui.SelectMany("多选冒烟", new[] { "甲", "乙", "丙", "丁" },
                    preselect: new[] { "乙" }, timeoutMs: 10000);
                if (picked == null) return "cancel";

                string joined = "";
                int count = 0;
                foreach (var item in picked)
                {
                    joined += (count++ == 0 ? "" : "|") + item;
                }

                lt.Ui.ShowText("已选 " + count + " 项：" + joined.Replace("|", "、"), "多选结果");
                return joined;
            }
            """;

        Task<ActionRunResult> run = Task.Run(() => RunScript(source));
        MultiSelectWindow? dialog = await WaitForWindow<MultiSelectWindow>(8000);
        Check(dialog != null, "多选窗在宿主进程里真开了");
        if (dialog == null)
        {
            await run;
            return;
        }

        await Task.Delay(300);   // 首帧 + 数据绑定

        List<CheckBox> boxes = Descendants<CheckBox>(dialog).ToList();
        Check(boxes.Count == 4, $"候选每行一个复选框（实际 {boxes.Count} 个）");
        Check(boxes.Count == 4 && boxes[1].IsChecked == true && boxes[0].IsChecked != true &&
              boxes[2].IsChecked != true && boxes[3].IsChecked != true,
            "checked 预勾选回填：只勾了「乙」");

        string shotWindow = Screenshot(dialog, "ui-select-many-window.png");
        Check(File.Exists(shotWindow) && new FileInfo(shotWindow).Length > 1000,
            "多选窗截图写出了：" + shotWindow);

        await ClickButtonAsync(dialog, "全选");
        boxes = Descendants<CheckBox>(dialog).ToList();
        Check(boxes.Count == 4 && boxes.All(box => box.IsChecked == true), "点「全选」四项都勾上");

        await ClickButtonAsync(dialog, "清空");
        boxes = Descendants<CheckBox>(dialog).ToList();
        Check(boxes.Count == 4 && boxes.All(box => box.IsChecked != true), "点「清空」四项都不勾");

        // 真点两行（整行点一下就是勾 / 取消）：第 1 行「甲」、第 3 行「丙」。
        await ClickRowAsync(dialog, 0);
        await ClickRowAsync(dialog, 2);
        boxes = Descendants<CheckBox>(dialog).ToList();
        Check(boxes.Count == 4 && boxes[0].IsChecked == true && boxes[2].IsChecked == true &&
              boxes[1].IsChecked != true && boxes[3].IsChecked != true,
            "点两行后只勾「甲」「丙」");

        // 空格切换当前行（点过第 3 行，当前行就是「丙」）：取消再勾回来。
        PressKey(VirtualKeySpace);
        await Task.Delay(150);
        boxes = Descendants<CheckBox>(dialog).ToList();
        Check(boxes.Count == 4 && boxes[2].IsChecked != true && boxes[0].IsChecked == true,
            "空格取消当前行（丙）");
        PressKey(VirtualKeySpace);
        await Task.Delay(150);
        boxes = Descendants<CheckBox>(dialog).ToList();
        Check(boxes.Count == 4 && boxes[2].IsChecked == true, "再按空格把丙勾回来");

        await ClickButtonAsync(dialog, "确定");
        Check(dialog.Accepted, "点「确定」后多选窗标记为作答");
        Check(string.Join(",", dialog.Indexes) == "0,2" && string.Join(",", dialog.Values) == "甲,丙",
            $"勾中的下标与文字同序（indexes={string.Join(",", dialog.Indexes)}、values={string.Join(",", dialog.Values)}）");

        ActionRunResult result = await run;
        Check(result.Ok, "多选脚本真跑成功：" + result.Error);
        string value = result.Ok && result.Variables.TryGetValue("value", out Value? output)
            ? output!.AsText()
            : "<失败：" + result.Error + ">";
        Check(value == "甲|丙", $"values 按候选顺序读回（实际 {value}）");

        TextViewWindow? notice = await WaitForWindow<TextViewWindow>(5000, "多选结果");
        Check(notice != null, "结果提示窗打开了");
        if (notice != null)
        {
            await Task.Delay(200);
            string shotResult = Screenshot(notice, "ui-select-many-result.png");
            Check(File.Exists(shotResult) && new FileInfo(shotResult).Length > 1000,
                "结果提示截图写出了：" + shotResult);
            notice.Close();
        }
    }

    /// <summary>等一扇窗口出现（可限定标题），等不到返回 null。</summary>
    private static async Task<T?> WaitForWindow<T>(int timeoutMs, string? title = null) where T : Window
    {
        long started = Environment.TickCount64;
        while (Environment.TickCount64 - started < timeoutMs)
        {
            T? found = app()?.Windows.OfType<T>().FirstOrDefault(window =>
                window.IsVisible && (title == null || string.Equals(window.Title, title, StringComparison.Ordinal)));
            if (found != null) return found;
            await Task.Delay(30);
        }

        return null;
    }

    /// <summary>真点一下窗口里的按钮（按文字找）。</summary>
    private static async Task ClickButtonAsync(Window window, string text)
    {
        Button? button = Descendants<Button>(window)
            .FirstOrDefault(item => string.Equals(item.Content as string, text, StringComparison.Ordinal));
        Check(button != null, $"多选窗里有「{text}」按钮");
        if (button != null) await ClickAtAsync(CenterOf(button));
    }

    /// <summary>真点一下多选窗的一行（整行 = 复选框）。</summary>
    private static async Task ClickRowAsync(MultiSelectWindow window, int index)
    {
        if (window.OptionList.ItemContainerGenerator.ContainerFromIndex(index) is not ListBoxItem row)
        {
            Check(false, $"第 {index + 1} 行已生成");
            return;
        }

        await ClickAtAsync(CenterOf(row));
    }

    private static System.Windows.Point CenterOf(FrameworkElement element) =>
        element.PointToScreen(new System.Windows.Point(element.ActualWidth / 2, element.ActualHeight / 2));

    private static async Task ClickAtAsync(System.Windows.Point point)
    {
        SetCursorPos((int)Math.Round(point.X), (int)Math.Round(point.Y));
        await Task.Delay(60);                 // 让鼠标消息先走完，避免按下时还没命中
        mouse_event(MouseLeftDown, 0, 0, 0, (UIntPtr)0x1234ABCD);
        await Task.Delay(30);
        mouse_event(MouseLeftUp, 0, 0, 0, (UIntPtr)0x1234ABCD);
        await Task.Delay(150);
    }

    /// <summary>窗口截图，落在 <c>%TEMP%/opencode/ui-select-many/</c>。</summary>
    private static string Screenshot(Window window, string name)
    {
        string dir = Path.Combine(Path.GetTempPath(), "opencode", "ui-select-many");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, name);
        Capture(window, path);
        return path;
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (T nested in Descendants<T>(child)) yield return nested;
        }
    }

    // ============ 基础设施 ============

    private static Application? app() => Application.Current;

    private static ActionRunResult RunScript(string source)
    {
        var program = new ActionProgram { Name = "进度 / 表单冒烟" };
        var step = new Step { Unit = "script.action" };
        step.In["source"] = StepArg.FromText(source);
        step.Out["value"] = "value";
        program.Steps.Add(step);
        return new ActionEngine().Run(program, new ActionRunOptions());
    }

    private static async Task WaitUntil(Func<bool> condition, int timeoutMs)
    {
        long started = Environment.TickCount64;
        while (!condition() && Environment.TickCount64 - started < timeoutMs)
            await Task.Delay(50);
    }

    private static void Capture(Window window, string path)
    {
        IntPtr handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero || !GetWindowRect(handle, out RECT rect)) return;
        int width = Math.Max(1, rect.Right - rect.Left);
        int height = Math.Max(1, rect.Bottom - rect.Top);
        using var bitmap = new Bitmap(width, height);
        using (Graphics graphics = Graphics.FromImage(bitmap))
            graphics.CopyFromScreen(rect.Left, rect.Top, 0, 0, new System.Drawing.Size(width, height));
        bitmap.Save(path, ImageFormat.Png);
    }

    private static void Check(bool condition, string what)
    {
        if (condition) { _pass++; return; }
        _fail++;
        Console.WriteLine("FAIL " + what);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    private const uint MouseLeftDown = 0x0002;
    private const uint MouseLeftUp = 0x0004;
    private const byte VirtualKeySpace = 0x20;

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint flags, int dx, int dy, uint data, UIntPtr extra);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);

    /// <summary>真按一下键（按下 + 抬起）。</summary>
    private static void PressKey(byte key)
    {
        keybd_event(key, 0, 0, UIntPtr.Zero);
        keybd_event(key, 0, 0x0002, UIntPtr.Zero);   // KEYEVENTF_KEYUP
    }

    [DllImport("user32.dll")]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr context);
}
