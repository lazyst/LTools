using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using LTools.Core.Actions;
using LTools.Views;
using LTools.Views.Controls;

namespace TextWindowSmoke;

/// <summary>
/// 文本编辑器的窗口行为（真窗口，不注入键鼠）：
/// 默认不置顶、任务栏有按钮、图钉能翻转置顶、**最小化后屏幕上不留一条小标题栏**。
/// </summary>
internal static partial class Program
{
    private static int _pass;
    private static int _fail;
    private static string _configRoot = "";

    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;

        // 子进程：摆一个「用户正在用的别的程序」的窗口并顶到前台，父进程据此验「新窗口有没有被它盖住」。
        if (args.Length > 0 && string.Equals(args[0], "host", StringComparison.OrdinalIgnoreCase))
        {
            Host();
            return 0;
        }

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
        // 产品在 App.OnStartup 里注册一次（窗口尺寸 / 位置约束 + CenterOwner 无 Owner 的兜底居中）。
        WindowSizing.Attach();

        // 产品在 App.OnStartup 里调一次：下拉框的全局行为修正（包括悬停不自动 BringIntoView）。
        var comboAssist = typeof(TextViewWindow).Assembly.GetType("LTools.Views.Controls.ComboBoxAssist")!;
        comboAssist.GetMethod("Register", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null);

        // 窗口偏好（置顶 / 正文字号）写 ui.json：本段指到自己的临时目录，绝不碰用户数据根。
        var configStoreType = typeof(TextViewWindow).Assembly.GetType("LTools.Features.ConfigStore")!;
        var configPathProp = configStoreType.GetProperty("ConfigPath")!;
        var setConfigPath = configPathProp.GetSetMethod(true)!;
        string oldConfigPath = (string)configPathProp.GetValue(null)!;
        _configRoot = Path.Combine(Path.GetTempPath(), "opencode", "textwindow-smoke", "config");
        if (Directory.Exists(_configRoot)) Directory.Delete(_configRoot, true);
        Directory.CreateDirectory(Path.Combine(_configRoot, "configs"));
        setConfigPath.Invoke(null, new object[] { Path.Combine(_configRoot, "LTools.json") });
        try
        {
            return RunSections();
        }
        finally
        {
            setConfigPath.Invoke(null, new object[] { oldConfigPath });
        }
    }

    private static int RunSections()
    {
        var window = new TextViewWindow("冒烟 · 文本编辑器", "第一行\n第二行", editable: false,
            monospace: false, wrap: true, activate: false);
        window.Show();
        Pump(250);

        var unnamedReadOnly = new TextViewWindow("", "内容", editable: false,
            monospace: false, wrap: true, activate: false);
        unnamedReadOnly.Show();
        Pump(80);
        Check("只读空标题默认叫「文本编辑器」", unnamedReadOnly.Title == "文本编辑器", unnamedReadOnly.Title);
        unnamedReadOnly.Close();
        Pump(80);

        var unnamedEditable = TextViewWindow.ForEditor(null, "", "内容", CodeLanguage.text);
        unnamedEditable.Show();
        Pump(80);
        Check("读写空标题默认仍叫「输入文本」", unnamedEditable.Title == "输入文本", unnamedEditable.Title);
        unnamedEditable.Close();
        Pump(80);

        var syntaxProbe = new SyntaxEditor();
        var openButton = (System.Windows.Controls.Button)typeof(SyntaxEditor)
            .GetField("_openButton", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(syntaxProbe)!;
        Check("长文本框按钮提示为「在文本编辑器中编辑」",
            (openButton.ToolTip as string) == "在文本编辑器中编辑", openButton.ToolTip as string);

        Check("默认不置顶", !window.Topmost);
        Check("在任务栏里有按钮（ShowInTaskbar = true）", window.ShowInTaskbar);

        // 图钉：走真按钮的处理函数（点标题栏那颗图钉时就是它）。
        bool? fired = null;
        window.TopmostChanged += (_, on) => fired = on;

        InvokePin(window);
        Check("点图钉 → 置顶", window.Topmost);
        Check("事件带回 true", fired == true);
        Check("标题栏图钉画成「已钉」", PinState(window));

        InvokePin(window);
        Check("再点图钉 → 取消置顶", !window.Topmost);
        Check("事件带回 false", fired == false);
        Check("标题栏图钉画成「未钉」", !PinState(window));

        // 最小化：旧实现（无任务栏按钮）会在这里留一条小标题栏在屏幕左下角。
        var hwnd = new WindowInteropHelper(window).Handle;
        window.WindowState = WindowState.Minimized;
        Pump(500);

        Check("确实最小化了", IsIconic(hwnd));
        GetWindowRect(hwnd, out Rect rect);
        string where = $"窗口矩形 {rect.Left},{rect.Top} {rect.Right - rect.Left}×{rect.Bottom - rect.Top}";
        Check("最小化后屏幕上没有一条小标题栏", !SmallStripOnScreen(rect), where);

        window.WindowState = WindowState.Normal;
        Pump(350);
        Check("还原后仍在（没被最小化卡死）", window.IsVisible && !IsIconic(hwnd));

        window.Close();
        Pump(120);

        FrontSection();
        ConfirmCenterSection();
        EditorSection();
        MarkdownSection();
        MarkdownEditorSection();
        EditorAssistSection();
        PreviewDoubleClickSection();
        PreviewCtrlPSection();
        ResetSection();
        FooterPopupSection();
        InputSection();

        Console.WriteLine();
        Console.WriteLine($"通过 {_pass} / 失败 {_fail}");
        return _fail == 0 ? 0 : 1;
    }

    /// <summary>
    /// Markdown 模式：显示方式勾「渲染 Markdown」时只读渲染，底部「源码」可切回编辑器；
    /// 换内容（复用窗口）后重新渲染。
    /// </summary>
    private static void MarkdownSection()
    {
        var window = new TextViewWindow("冒烟 · Markdown", "# 标题\n\n- 甲\n- 乙", editable: false,
            monospace: false, wrap: true, activate: false, language: CodeLanguage.markdown);
        window.Show();
        Pump(250);

        var view = (System.Windows.Controls.RichTextBox)Field(window, "MarkdownView");
        var body = (SyntaxEditor)Field(window, "Body");
        var preview = (System.Windows.Controls.CheckBox)Field(window, "PreviewCheck");
        var format = (System.Windows.Controls.ComboBox)Field(window, "FormatBox");

        Check("Markdown：内容格式是 Markdown", window.ContentLanguage == CodeLanguage.markdown);
        Check("Markdown：源码按 Markdown 高亮", body.SyntaxLanguage == CodeLanguage.markdown);
        Check("Markdown 模式：渲染视图可见", view.Visibility == Visibility.Visible);
        Check("Markdown 模式：源码编辑器收起", body.Visibility == Visibility.Collapsed);
        Check("Markdown 模式：底部有「预览」开关", preview.Visibility == Visibility.Visible);
        Check("Markdown 模式：渲染出了标题 / 列表",
            view.Document != null && view.Document.Blocks.Count >= 2,
            $"块 {view.Document?.Blocks.Count}");

        preview.IsChecked = false;
        Pump(80);
        Check("预览开关：取消预览时显示源码", body.Visibility == Visibility.Visible);
        Check("预览开关：取消预览时渲染收起", view.Visibility == Visibility.Collapsed);

        preview.IsChecked = true;
        Pump(80);
        Check("预览开关：勾回预览时重新渲染", view.Visibility == Visibility.Visible);

        window.SetContent("**粗体**");
        Pump(80);
        Check("复用窗口：换内容后重新渲染", view.Document != null);

        // 底栏格式下拉只影响显示：换成 Python 后源码高亮变了，预览开关收起。
        int python = format.Items.Cast<object>()
            .Select((item, index) => (item, index))
            .First(pair => (string)pair.item == "Python").index;
        format.SelectedIndex = python;
        Pump(80);
        Check("格式下拉：切到 Python", window.ContentLanguage == CodeLanguage.python);
        Check("格式下拉：源码按 Python 高亮", body.SyntaxLanguage == CodeLanguage.python);
        Check("格式下拉：非 Markdown 时预览开关收起", preview.Visibility == Visibility.Collapsed);
        Check("格式下拉：非 Markdown 时显示源码", body.Visibility == Visibility.Visible);

        // 底栏自适应：560 时收起「格式」标签与行数统计，把空间让给下拉和按钮。
        var stats = (System.Windows.Controls.TextBlock)Field(window, "StatsText");
        var formatLabel = (System.Windows.Controls.TextBlock)Field(window, "FormatLabel");
        window.Width = 560;
        Pump(180);
        Check("窄窗口：行数统计收起", stats.Visibility == Visibility.Collapsed);
        Check("窄窗口：格式标签收起", formatLabel.Visibility == Visibility.Collapsed);

        window.Close();
        Pump(120);
    }

    /// <summary>
    /// 读写模式的「重置」：只有读写窗口才有；没改动时不可用，改过才可用。
    /// Markdown 读写默认看源码（预览开关不勾）。
    /// </summary>
    private static void ResetSection()
    {
        var window = new TextViewWindow("冒烟 · 重置", "初始", editable: true, monospace: false,
            wrap: true, activate: false, language: CodeLanguage.markdown);
        window.Show();
        Pump(200);

        var reset = (System.Windows.Controls.Button)Field(window, "ResetBtn");
        var preview = (System.Windows.Controls.CheckBox)Field(window, "PreviewCheck");
        var body = (SyntaxEditor)Field(window, "Body");

        Check("读写：显示重置按钮", reset.Visibility == Visibility.Visible);
        Check("读写：未改动时重置不可用", !reset.IsEnabled);
        Check("读写 + Markdown：默认看源码",
            preview.IsChecked == false && body.Visibility == Visibility.Visible);

        body.Text = "改过";
        Pump(60);
        Check("读写：改过内容后重置可用", reset.IsEnabled);

        window.Close();
        Pump(120);
    }

    private static object Field(TextViewWindow window, string name) =>
        typeof(TextViewWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(window)!;

    /// <summary>
    /// 动作编辑器参数用的模态文本编辑器：确定回填、取消 / 关闭丢弃；语言与高亮按参数走。
    /// </summary>
    private static void EditorSection()
    {
        TextViewWindow editor = TextViewWindow.ForEditor(
            null, "冒烟 · 编辑 C#", "if(true){return 1;}", CodeLanguage.csharp);
        editor.Loaded += (_, _) => editor.CloseWithResult(true);
        string? confirmed = editor.ShowEditorDialog();
        Check("参数编辑器：确定回填文本", confirmed == "if(true){return 1;}",
            $"实际「{confirmed}」");

        TextViewWindow canceled = TextViewWindow.ForEditor(
            null, "冒烟 · 编辑 JSON", "{\"a\":1}", CodeLanguage.json);
        canceled.Loaded += (_, _) => canceled.CloseWithResult(false);
        Check("参数编辑器：取消丢弃文本", canceled.ShowEditorDialog() == null);

        bool plainLines = false;
        TextViewWindow plain = TextViewWindow.ForEditor(
            null, "冒烟 · 编辑纯文本", "第一行\n第二行", CodeLanguage.text);
        plain.Loaded += (_, _) =>
        {
            plainLines = ((SyntaxEditor)Field(plain, "Body")).ShowLineNumbers;
            plain.CloseWithResult(false);
        };
        plain.ShowEditorDialog();
        Check("纯文本编辑器也显示行号", plainLines);
    }

    /// <summary>
    /// 没有宿主的确认框（托盘 / 执行器消息等无 Owner 入口）要落在屏幕中间，
    /// 不能跑到左上角——`CenterOwner` 找不到 Owner 时 WPF 会当手动定位、摆到 (0,0)。
    /// </summary>
    private static void ConfirmCenterSection()
    {
        var confirmType = typeof(TextViewWindow).Assembly.GetType("LTools.Views.ConfirmDialog")!;
        var ctor = confirmType.GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, null,
            new[]
            {
                typeof(string), typeof(string), typeof(bool), typeof(bool), typeof(bool),
                typeof(string), typeof(string),
            },
            null)!;

        var dialog = (Window)ctor.Invoke(new object?[]
            { "冒烟 · 删除", "要删除这个动作吗？", true, false, false, null, null });
        dialog.Show();
        Pump(350);

        System.Windows.Rect work = SystemParameters.WorkArea;
        double centerX = dialog.Left + dialog.ActualWidth / 2;
        double centerY = dialog.Top + dialog.ActualHeight / 2;

        Check("确认框没有落在屏幕左上角",
            dialog.Left > work.Left + 40 && dialog.Top > work.Top + 40,
            $"窗口 {dialog.Left:F0},{dialog.Top:F0} · 工作区 {work.Left:F0},{work.Top:F0}");
        Check("无宿主的确认框居中在屏幕上",
            Math.Abs(centerX - (work.Left + work.Width / 2)) < 80 &&
            Math.Abs(centerY - (work.Top + work.Height / 2)) < 80,
            $"中心 {centerX:F0},{centerY:F0} · 工作区中心 {work.Left + work.Width / 2:F0},{work.Top + work.Height / 2:F0}");

        dialog.Close();
        Pump(150);

        // 全局兜底：以后新加窗口哪怕忘了写 CenterWhenNoOwner / ShowInTaskbar，
        // WindowSizing 也要把它摆到屏幕中间并给任务栏按钮（这就是「根治」的那一层）。
        var bare = new Window
        {
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            WindowStyle = WindowStyle.None,
            Width = 420,
            Height = 260,
            ShowInTaskbar = false,
            Content = new System.Windows.Controls.TextBlock { Text = "冒烟 · 漏写 CenterScreen 的对话框" },
        };
        bare.Show();
        Pump(300);

        double bareX = bare.Left + bare.ActualWidth / 2;
        double bareY = bare.Top + bare.ActualHeight / 2;
        Check("漏写 CenterScreen 的新窗口也被兜底居中",
            Math.Abs(bareX - (work.Left + work.Width / 2)) < 80 &&
            Math.Abs(bareY - (work.Top + work.Height / 2)) < 80,
            $"中心 {bareX:F0},{bareY:F0} · 工作区中心 {work.Left + work.Width / 2:F0},{work.Top + work.Height / 2:F0}");
        Check("没有宿主的对话框兜底给任务栏按钮", bare.ShowInTaskbar);

        bare.Close();
        Pump(150);
    }

    /// <summary>
    /// 第一次显示就要在最前（用户报过：启动 LTools 后第一次运行动作，弹出的文本编辑器被前面的程序盖住；
    /// 第二次 / 打开过设置之后再运行就正常——那就是前台锁把第一次 Show 压回了后面）。
    /// </summary>
    /// <remarks>
    /// 挡板必须是**另一个进程**的窗口：同一个进程里自己已经是「前台进程」，新窗口本来就能显示在最前，
    /// 复现不出来。这里拉一个子进程（<c>host</c> 参数）摆一扇盖住屏幕中央的窗口并抢到前台，
    /// 再从 <c>TextWindowService</c> 开文本编辑器——那正是宿主第一次开窗、自己不是前台进程的时刻。
    /// 断言用 <c>WindowFromPoint</c> 命中窗口中心点：被盖住时命中的是挡板。
    /// </remarks>
    private static void FrontSection()
    {
        using var blocker = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "host")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
        })!;

        IntPtr blockerHwnd = IntPtr.Zero;
        try
        {
            string? ready = blocker.StandardOutput.ReadLine();
            if (ready != null && ready.StartsWith("READY ", StringComparison.Ordinal))
            {
                string[] parts = ready.Split(' ');
                if (parts.Length >= 2) blockerHwnd = new IntPtr(long.Parse(parts[1]));
            }

            Pump(400);
            Check("子进程窗口成了前台（模拟用户正在用别的程序）",
                blockerHwnd != IntPtr.Zero && GetForegroundWindow() == blockerHwnd,
                $"挡板 {blockerHwnd}，现在的前台 {ForegroundTitle()}");

            var service = typeof(TextViewWindow).Assembly.GetType("LTools.Features.TextWindowService")!;
            var open = service.GetMethod("Open", BindingFlags.Static | BindingFlags.Public)!;

            // 显示模式：不抢焦点，但要看得见地浮在最前。
            var shown = open.Invoke(null, new object?[]
            {
                "smoke-front", "冒烟 · 最前", "第一次显示就要在最前", false, false, false, false,
                CodeLanguage.text, "",
            }) as TextViewWindow;
            Pump(400);

            Check("显示模式：服务开出了文本编辑器", shown != null && shown.IsVisible);
            if (shown != null)
            {
                IntPtr shownHwnd = new WindowInteropHelper(shown).Handle;
                IntPtr hit = WindowFromPoint(CenterOf(shownHwnd));
                Check("显示模式：第一次显示就在最前（前面的窗口盖不住它）", hit == shownHwnd,
                    $"中心点命中 {hit}，文本编辑器 {shownHwnd}");
                Check("显示模式：没有抢焦点（前台仍是挡板）", GetForegroundWindow() == blockerHwnd,
                    "前台 = " + ForegroundTitle());
                Check("显示模式：不强制置顶 + 任务栏有按钮", !shown.Topmost && shown.ShowInTaskbar);
                shown.Close();
                Pump(150);
            }

            // 读取模式：要能立刻打字，必须真抢到前台。
            var read = open.Invoke(null, new object?[]
            {
                "smoke-read", "冒烟 · 读取", "可以改", true, false, false, true,
                CodeLanguage.text, "",
            }) as TextViewWindow;
            Pump(400);

            Check("读取模式：服务开出了可编辑窗口", read != null && read.IsVisible && read.IsEditable);
            if (read != null)
            {
                IntPtr readHwnd = new WindowInteropHelper(read).Handle;
                Check("读取模式：抢到了前台（用户能立刻打字）", GetForegroundWindow() == readHwnd,
                    "前台 = " + ForegroundTitle());
                Check("读取模式：不强制置顶 + 任务栏有按钮", !read.Topmost && read.ShowInTaskbar);
                read.Close();
                Pump(150);
            }

            // 没 Owner 的确认框也不该强制置顶（用户可从任务栏切走 / 切回来）。
            var windowDialogsType = typeof(TextViewWindow).Assembly.GetType("LTools.Views.WindowDialogs")!;
            var resolve = windowDialogsType.GetMethod("ResolveChrome", BindingFlags.Static | BindingFlags.NonPublic)!;
            object chrome = resolve.Invoke(null, new object?[] { false, false, false })!;
            bool noOwnerTopmost = (bool)chrome.GetType().GetProperty("Topmost")!.GetValue(chrome)!;
            Check("无 Owner 的确认框不置顶", !noOwnerTopmost);

            // 输入框（ui.input，宿主替流程弹的那扇）与确认框（ui.confirm / ui.select）同理：
            // 第一次就要在最前，不然用户不知道流程在等他。
            var input = InputDialog.ShowNonModal("冒烟 · 输入", "提示", "abc");
            Pump(400);
            IntPtr inputHwnd = new WindowInteropHelper(input).Handle;
            Check("输入框：第一次显示就在最前", WindowFromPoint(CenterOf(inputHwnd)) == inputHwnd,
                $"中心点命中 {WindowFromPoint(CenterOf(inputHwnd))}，输入框 {inputHwnd}");
            Check("输入框：抢到了前台", GetForegroundWindow() == inputHwnd, "前台 = " + ForegroundTitle());
            Check("输入框：不强制置顶 + 任务栏有按钮", !input.Topmost && input.ShowInTaskbar);
            input.Close();
            Pump(150);

            var choiceService = typeof(TextViewWindow).Assembly.GetType("LTools.Features.ChoiceWindowService")!;
            var choiceOpen = choiceService.GetMethod("Open", BindingFlags.Static | BindingFlags.Public)!;
            var choiceClose = choiceService.GetMethod("Close", BindingFlags.Static | BindingFlags.Public)!;
            object? choice = choiceOpen.Invoke(null, new object?[]
            {
                "冒烟 · 确认", "要选吗", new List<string>(), new List<string> { "确定", "取消" }, false,
            });
            Pump(400);
            if (choice is Window choiceWindow)
            {
                IntPtr choiceHwnd = new WindowInteropHelper(choiceWindow).Handle;
                Check("确认框：第一次显示就在最前",
                    WindowFromPoint(CenterOf(choiceHwnd)) == choiceHwnd,
                    $"中心点命中 {WindowFromPoint(CenterOf(choiceHwnd))}，确认框 {choiceHwnd}");
                Check("确认框：抢到了前台", GetForegroundWindow() == choiceHwnd, "前台 = " + ForegroundTitle());
                Check("确认框：不强制置顶 + 任务栏有按钮",
                    !choiceWindow.Topmost && choiceWindow.ShowInTaskbar);
                choiceClose.Invoke(null, new[] { choice });
                Pump(150);
            }
            else
            {
                Check("确认框：服务开出了窗口", false);
            }
        }
        finally
        {
            try { blocker.Kill(entireProcessTree: true); } catch { /* 已经退出 */ }
        }
    }

    /// <summary>子进程：摆一扇盖住屏幕中央、抢到前台的窗口，告诉父进程它的 HWND，然后跑消息泵。</summary>
    private static void Host()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        var window = new Window
        {
            Title = "TextWindow Front Blocker",
            WindowStyle = WindowStyle.None,
            Background = System.Windows.Media.Brushes.MidnightBlue,
            Width = 1000,
            Height = 700,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ShowInTaskbar = false,
        };
        window.Show();

        // 子进程同样没有前台权限：用产品那把「真抢前台」(SetForegroundWindow + AttachThreadInput)。
        var front = typeof(TextViewWindow).Assembly.GetType("LTools.Views.WindowFront")!;
        front.GetMethod("Bring", BindingFlags.Static | BindingFlags.Public)!
            .Invoke(null, new object?[] { window });

        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        Console.WriteLine($"READY {hwnd.ToInt64()} {GetForegroundWindow().ToInt64()}");
        Console.Out.Flush();

        app.Run(window);
    }

    private static Point32 CenterOf(IntPtr hwnd)
    {
        GetWindowRect(hwnd, out Rect rect);
        return new Point32 { X = (rect.Left + rect.Right) / 2, Y = (rect.Top + rect.Bottom) / 2 };
    }

    private static string ForegroundTitle()
    {
        IntPtr hwnd = GetForegroundWindow();
        var sb = new System.Text.StringBuilder(256);
        GetWindowText(hwnd, sb, sb.Capacity);
        return $"{hwnd} 「{sb}」";
    }

    /// <summary>
    /// 「屏幕左下角露出的一小块」= 最小化后仍留在屏幕上的小矩形（标题栏大小）。
    /// 有任务栏按钮的窗口最小化后会被挪出屏幕（-32000 那种），这里只认「小 + 靠左 + 在屏幕内」。
    /// 用物理像素 + 屏幕坐标判定，不拿 <see cref="SystemParameters.WorkArea"/>（它是 DIP，125% 缩放会差一截）。
    /// </summary>
    private static bool SmallStripOnScreen(Rect r)
    {
        int w = r.Right - r.Left;
        int h = r.Bottom - r.Top;
        if (w <= 0 || h <= 0) return false;
        if (w >= 400 || h >= 200) return false;
        if (r.Left < -100 || r.Left > 300) return false;   // 已经挪到屏幕外 / 不在左缘
        return r.Top > 0;
    }

    private static void InvokePin(TextViewWindow window)
    {
        MethodInfo? pin = typeof(TextViewWindow).GetMethod("Bar_PinClicked",
            BindingFlags.Instance | BindingFlags.NonPublic);
        pin!.Invoke(window, new object?[] { null, EventArgs.Empty });
        Pump(60);
    }

    private static bool PinState(TextViewWindow window)
    {
        object bar = typeof(TextViewWindow)
            .GetField("Bar", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(window)!;
        PropertyInfo? pinned = bar.GetType().GetProperty("IsPinned");
        return pinned != null && (bool)pinned.GetValue(bar)!;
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

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point32
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out Rect rect);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(Point32 point);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, System.Text.StringBuilder text, int count);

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
