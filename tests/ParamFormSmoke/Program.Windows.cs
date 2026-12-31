using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Views;
using LTools.Views.CapturePro;
using LTools.Views.Controls;
using LTools.Views.Guide;

namespace ParamFormSmoke;

/// <summary>
/// 窗口加载 / 交互的守门：设置各页、面板、共享、指南、截图历史、贴图管理、暂存区、文本窗…
/// 只读开发数据根（真实动作 / 指南 / 贴图数量），不写盘。
/// </summary>
/// <remarks>
/// 两段式加载是这里的重点：窗口 / 页面先出来（打开耗时），行在下一帧补上（内容就绪耗时）。
/// 所以每个窗口都量两个数——「打开」是用户按键后看到界面要等的，必须短；
/// 「内容就绪」允许再等一段（那段时间不挡打开，也不能再涨回几百毫秒）。
/// </remarks>
internal static partial class Program
{
    private static readonly Assembly Lt = typeof(ActionEditorWindow).Assembly;

    private static string DataRoot() =>
        (string)Lt.GetType("LTools.Core.AppPaths", true)!
            .GetProperty("DataRoot", BindingFlags.Public | BindingFlags.Static)!
            .GetValue(null)!;

    /// <summary>只读地载入开发数据根（真实动作 / 指南 / 贴图 / 截图数量），不写盘、不修引用。</summary>
    private static void LoadReadOnlyData()
    {
        Type store = typeof(ConfigStore);
        if (ConfigStore.ReadOnly) return;

        ConfigStore.InitializeReadOnly(Path.Combine(DataRoot(), "LTools.json"));
    }

    private static void WindowsPerfSection()
    {
        LoadReadOnlyData();

        var sw = new Stopwatch();

        // ---- 设置窗（冷启动：BAML + 首帧 + 通用页）----
        string cfgPath = Path.Combine(DataRoot(), "LTools.json");
        sw.Restart();
        var settings = new ConfigHelperWindow(cfgPath);
        double ctor = sw.Elapsed.TotalMilliseconds;
        sw.Restart();
        settings.Show();
        double show = sw.Elapsed.TotalMilliseconds;
        sw.Restart();
        settings.UpdateLayout();
        sw.Stop();
        double total = ctor + show + sw.Elapsed.TotalMilliseconds;
        Console.WriteLine($"    [win] 设置窗第一次打开：{total:F0} ms（构造 {ctor:F0} / 显示 {show:F0}）");
        Check(total < 900, $"设置窗冷开 < 900ms（{total:F0}）");
        PumpFor(settings, 120);
        var settingsSearchBox = settings.FindName("SettingsSearchBox") as TextBox;
        Check(settingsSearchBox != null && Math.Abs(settingsSearchBox.Padding.Right - 8) < 0.01,
            $"设置搜索框不再额外预留 26px 右内边距（实际 {settingsSearchBox?.Padding.Right}）");

        // ---- 设置页：切页这一帧（惰性建页 + 同步回填），以及切回来的再入 ----
        foreach (string tag in new[]
                 {
                     "general", "actions", "hotkeys", "macros", "superpanel-scenes", "triggers",
                     "logs-recent", "subactions", "terminals", "backup", "capture", "share",
                 })
        {
            sw.Restart();
            settings.NavigateTo(tag);
            settings.UpdateLayout();
            sw.Stop();
            double first = sw.Elapsed.TotalMilliseconds;
            PumpFor(settings, 60);   // 让延迟填充（下一帧的行）落完，再量下一段

            settings.NavigateTo("general");
            settings.UpdateLayout();
            PumpFor(settings, 60);
            sw.Restart();
            settings.NavigateTo(tag);
            settings.UpdateLayout();
            sw.Stop();
            double again = sw.Elapsed.TotalMilliseconds;

            Console.WriteLine($"    [win] 设置切页 {tag}：{first:F0} ms（再入 {again:F0}）");
            Check(first < 400, $"设置页 {tag} 首次切到 < 400ms（{first:F0}）");
            Check(again < 200, $"设置页 {tag} 再入 < 200ms（{again:F0}）");
            PumpFor(settings, 60);
        }

        // 设置页搜索：热键页带 DataGrid + 行内按钮，最费。直接量一次真正的过滤（防抖落定后那段）。
        var hotkeysPage = (UserControl?)Field(settings, "_pageHotkeys");
        if (hotkeysPage != null)
        {
            sw.Restart();
            for (int i = 1; i <= 6; i++)
            {
                var box = (TextBox?)Field(hotkeysPage, "SearchBox");
                if (box == null) break;
                box.Text = "cap"[..Math.Min(i, 3)];
                settings.UpdateLayout();
            }

            PumpFor(settings, 200);   // 150ms 防抖
            sw.Stop();
            Console.WriteLine($"    [win] 热键页连敲 6 下搜索（含防抖）：{sw.Elapsed.TotalMilliseconds:F0} ms");

            sw.Restart();
            Call(hotkeysPage, "ApplySearch");
            settings.UpdateLayout();
            sw.Stop();
            Console.WriteLine($"    [win] 热键页过滤一次：{sw.Elapsed.TotalMilliseconds:F0} ms");
            // 一页表格（约 20 行 × 6 列，行内有勾选框 + 4 个按钮）整页重建的下限。
            // 防抖已经把它压到「停手后一次」；再降要换掉 DataGrid（见 docs/wpf.md「列表」）。
            Check(sw.Elapsed.TotalMilliseconds < 250,
                $"热键页过滤一次 < 250ms（{sw.Elapsed.TotalMilliseconds:F0}）");
        }
        settings.Close();
        PumpFor(settings, 60);

        // ---- 设置窗预热：真实打开路径从「构造 + 首帧」变成「显示待命窗口」----
        ConfigHelper.Prewarm();
        PumpIdle(settings, 4);

        sw.Restart();
        Window? warmSettings = ConfigHelper_PreviewWindow();
        warmSettings?.UpdateLayout();
        sw.Stop();
        Console.WriteLine($"    [win] 设置窗预热后第一次打开：{sw.Elapsed.TotalMilliseconds:F0} ms");
        Check(sw.Elapsed.TotalMilliseconds < 200,
            $"预热后打开设置 < 200ms（{sw.Elapsed.TotalMilliseconds:F0}）");
        if (warmSettings != null)
        {
            warmSettings.Close();
            PumpFor(warmSettings, 40);
        }

        // ---- 其它窗口（含设置之外最常开的那几扇）----
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < 4000; i++) sb.Append("第 ").Append(i + 1).Append(" 行：日志内容 / markdown 段落文本\n");
        string longText = sb.ToString();

        // 辅助工具：卡片入口要能看见「选择控件」（卡片文案本身在 selftest 里断言）。
        var helper = new InfoHelperWindow();
        helper.Show();
        helper.UpdateLayout();
        // 大方块里的字是 TextBlock，chip 是 Button.Content，两种都收。
        var helperLabels = FindAll<Button>(helper).Select(b => b.Content as string)
            .Concat(FindAll<TextBlock>(helper).Select(t => t.Text))
            .ToList();
        Check(helperLabels.Contains("选择控件"), "辅助工具里有「选择控件」入口");
        Check(helperLabels.Contains("窗口信息") && helperLabels.Contains("屏幕区域"),
            "辅助工具原有取值入口还在");
        helper.Close();
        PumpFor(helper, 30);

        TimeWindow("局域网共享", () => new ShareWindow());
        TimeWindow("指南窗", () => new GuideWindow());
        TimeWindow("面板管理页", () => Host(new PanelManageView()));
        TimeWindow("指南库页", () => Host(new GuideLibraryView()));
        TimeWindow("热键页", () => Host(new HotkeysView()));
        TimeWindow("宏页", () => Host(new MacroView()));
        TimeWindow("触发器页", () => Host(new TriggersView()));
        TimeWindow("公共子动作页", () => Host(new SubActionLibraryView()));
        TimeWindow("暂存区", () => Host(new StashPane()));
        TimeWindow("托盘菜单页", () => Host(new TrayMenuView()));
        TimeWindow("截图历史", () => new CaptureHistoryWindow());
        TimeWindow("贴图管理", () => new PinManagerWindow());
        TimeWindow("运行中的动作", () => new RunningActionsWindow());
        TimeWindow("截图快捷键", () => new CaptureShortcutsWindow());
        TimeWindow("信息辅助", () => new InfoHelperWindow());
        TimeWindow("文本窗 4000 行", () => new TextViewWindow("冒烟 · 长文本", longText, false, false, true, true));

        // ---- 面板（真开窗，含首次构建）----
        Type panelType = Lt.GetType("LTools.Views.SuperPanelWindow", true)!;
        SuperPanel.Prewarm();
        PumpIdle(settings, 3);

        sw.Restart();
        var panel = (Window)Activator.CreateInstance(panelType,
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null,
            new object?[] { null, 0, 0 }, null)!;
        panel.Show();
        panel.UpdateLayout();
        sw.Stop();
        double panelOpen = sw.Elapsed.TotalMilliseconds;
        Console.WriteLine($"    [win] 面板第一次显示：{panelOpen:F0} ms");
        Check(panelOpen < 600, $"面板第一次显示 < 600ms（{panelOpen:F0}）");

        sw.Restart();
        Call(panel, "RebuildAll");
        panel.UpdateLayout();
        sw.Stop();
        double rebuild = sw.Elapsed.TotalMilliseconds;
        Console.WriteLine($"    [win] 面板整表重建：{rebuild:F1} ms");
        Check(rebuild < 300, $"面板整表重建 < 300ms（{rebuild:F1}）");

        // 搜索过滤：每敲一个字都要重排磁贴。
        var search = (TextBox?)Field(panel, "SearchBox");
        if (search != null)
        {
            sw.Restart();
            for (int i = 1; i <= 5; i++)
            {
                search.Text = "abcde"[..i];
                panel.UpdateLayout();
                PumpFor(panel, 10);
            }

            sw.Stop();
            Console.WriteLine($"    [win] 面板连敲 5 下搜索：{sw.Elapsed.TotalMilliseconds:F0} ms");
        }

        panel.GetType().GetField("_saved", BindingFlags.Instance | BindingFlags.NonPublic)
            ?.SetValue(panel, true);
        panel.Close();

        void TimeWindow(string name, Func<Window> create)
        {
            sw.Restart();
            Window window = create();
            double created = sw.Elapsed.TotalMilliseconds;
            sw.Restart();
            window.Show();
            double shown = sw.Elapsed.TotalMilliseconds;
            sw.Restart();
            window.UpdateLayout();
            sw.Stop();
            double opened = created + shown + sw.Elapsed.TotalMilliseconds;

            // 补内容：把 Background 队列（延迟填充）跑完再布局一次——
            // 这段不挡打开，但不能涨回几百毫秒（否则又变成「先看到空壳、半天没内容」）。
            sw.Restart();
            for (int i = 0; i < 3; i++)
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            window.UpdateLayout();
            sw.Stop();
            double fill = sw.Elapsed.TotalMilliseconds;

            Console.WriteLine($"    [win] {name} 第一次打开：{opened:F0} ms（构造 {created:F0} / 显示 {shown:F0}；" +
                              $"补内容 {fill:F0} ms；按钮 {CountVisual<Button>(window)}）");
            Check(opened < 400, $"{name} 首次打开 < 400ms（{opened:F0}）");
            Check(fill < 600, $"{name} 补内容 < 600ms（{fill:F0}）");
            window.Close();
            PumpFor(window, 30);
        }

        static Window Host(FrameworkElement content) => new()
        {
            Content = content,
            Width = 980,
            Height = 720,
            WindowStyle = System.Windows.WindowStyle.None,
            ShowInTaskbar = false,
        };
    }

    /// <summary>
    /// 走产品真实的开窗入口（ConfigHelper.EnsureWindow），拿回来的就是待命窗口。
    /// 反射是为了不把内部方法改成 public。
    /// </summary>
    private static Window? ConfigHelper_PreviewWindow() =>
        (Window?)typeof(ConfigHelper)
            .GetMethod("EnsureWindow", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, null);

    /// <summary>把 ApplicationIdle 及以下优先级的活都跑完（预热窗口排在那里）。</summary>
    private static void PumpIdle(Window window, int rounds)
    {
        for (int i = 0; i < rounds; i++)
        {
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.SystemIdle);
            Thread.Sleep(20);
        }
    }

    private static int CountVisual<T>(DependencyObject root) where T : DependencyObject
    {
        int count = root is T ? 1 : 0;
        int children = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < children; i++)
            count += CountVisual<T>(System.Windows.Media.VisualTreeHelper.GetChild(root, i));
        return count;
    }
}
