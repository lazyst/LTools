using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LTools.Core.Actions;
using LTools.Core.Apps;
using LTools.Core.Running;
using LTools.Features;
using LTools.Views;
using LTools.Views.Controls;
using LTools.Views.Guide;

namespace ParamFormSmoke;

/// <summary>
/// 参数表单冒烟：「内联取值」移除之后，值只剩两态（字面量 / 变量），
/// 「▾ 来源」弹层里不能再出现与它相关的行。
/// </summary>
internal static partial class Program
{
    private static int _pass, _fail;

    [STAThread]
    private static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/LTools;component/Themes/Modern.xaml", UriKind.Absolute),
        });

        try
        {
            Run();
        }
        catch (Exception ex)
        {
            Fail("冒烟本身抛异常：" + ex);
        }

        app.Shutdown();
        Console.WriteLine();
        Console.WriteLine($"通过 {_pass} · 失败 {_fail}");
        return _fail == 0 ? 0 : 1;
    }

    private static void Run()
    {
        Step step = new() { Unit = "file" };
        step.In["operation"] = StepArg.FromText("open");
        step.In["path"] = StepArg.FromText("C:\\a.txt");

        var dialog = new StepEditorDialog(step);
        dialog.Show();
        dialog.UpdateLayout();

        var field = FindFirst<ValueField>(dialog);
        Check(field != null, "表单里应有参数字段");
        if (field == null) return;

        // ——— 值两态：变量 / 字面量 ———
        field.Value = StepArg.FromVar("who");
        Check(field.Value.Kind == StepArgKind.variable && field.Value.VariablePath == "who",
            "变量引用读回原样");
        Check(field.LiteralText == "${who}", "变量在输入框里显示成 ${who}");

        field.Value = StepArg.FromText("hello");
        Check(field.Value.Kind == StepArgKind.literal && field.Value.Literal.AsText() == "hello",
            "字面量读回原样");

        // ——— ▾ 来源弹层：不该再有「取值动作单元」那一页 ———
        var source = (Button?)typeof(ValueField)
            .GetField("SourceButton", Any)?.GetValue(field);
        var menu = (System.Windows.Controls.Primitives.Popup?)typeof(ValueField)
            .GetField("Menu", Any)?.GetValue(field);
        var list = (Panel?)typeof(ValueField)
            .GetField("MenuList", Any)?.GetValue(field);
        Check(source != null && menu != null && list != null, "弹层与入口齐全");
        if (source == null || menu == null || list == null) return;

        source.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        dialog.UpdateLayout();

        Check(menu.IsOpen, "点 ▾ 应打开弹层");
        var labels = LabelsOf(list);
        Check(labels.Count >= 2, $"弹层里应有条目（实际 {labels.Count} 条：{string.Join(" / ", labels)}）");
        Check(labels.Contains("文件…"), "文件参数给「文件…」入口");
        Check(labels.Contains("清空"), "给「清空」入口");
        Check(!labels.Contains("取值动作单元…"), "不再有「取值动作单元…」入口");
        Check(!labels.Contains("改参数…"), "不再有「改参数…」");
        Check(!labels.Contains("切回文本"), "不再有「切回文本」");

        menu.IsOpen = false;
        dialog.Close();

        // ——— 条件组编辑器：多行 / 组合方式 / 一元判断收起右值 ———
        ConditionFormSection();

        MacroDataSection();

        SimpleMacroFormSection();
        SimpleCommandFormSection();

        RecordingStepAsideSection();

        DrawerSection();
        SyntaxEditorSection();
        LongTextHeightSection();
        DrawerNavSection();
        TargetNavSection();
        VariableCleanupSection();
        VariableHelpSection();
        SeparatorWhitespaceSection();
        SwitchPerfSection();
        DrawerWidthSection();
        RunPanelSection();
        ActionTabsHelpSection();
        ActionRunInstanceSection();
        RuntimeDefaultsSection();
        AppPickerSection();
        DrawerAddSection();
        BlockDropWhileDrawerSection();
        DrawerConditionSection();
        DirtySection();
        ElifSection();
        StepRowVisualSection();
        StepGroupSection();
        StepGroupAsyncSwitchSection();
        ParallelOutSection();
        StepMenuSection();
        ModuleMenuSection();
        ToolboxModuleSection();
        NestedInsertMenuSection();
        AutoSaveBlockEditInsertSection();
        SubActionJumpSection();
        SubActionParamsSection();
        MouseDragSection();
        TextBoxCaretSection();
        SpecialValuesSection();
        ScriptThreadSection();
        PaneCollapseSection();
        SmoothScrollSection();
        EditorStepScrollSection();
        DropdownScrollSection();
        ScrollPerfSection();
        EditorPerfSection();
        AutoSaveOnLeaveSection();
        WindowsPerfSection();
    }

    /// <summary>
    /// 万级步骤的性能守门：打开 / 连点添加 / 保存 / 滚动 / 跳转的耗时都打印出来；
    /// 连点添加必须是「只建这一步的行」的量级，不是整表重建。
    /// </summary>
    private static void EditorPerfSection()
    {
        const int count = 10_000;
        var program = new ActionProgram { Name = "万步性能" };
        for (int i = 0; i < count; i++)
            program.Steps.Add(new Step
            {
                Unit = "flow.delay",
                In = { ["ms"] = StepArg.FromNumber(100 + (i % 5)) },
            });

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var editor = new ActionEditorWindow("冒烟", new ActionDto { Name = "万步性能", Program = program });
        editor.Show();
        editor.UpdateLayout();
        sw.Stop();
        Console.WriteLine($"    [perf] 打开 {count} 步：{sw.Elapsed.TotalMilliseconds:F0} ms " +
                          $"(渲染 Tier {RenderCapability.Tier >> 16})");

        var live = (ActionProgram?)Field(editor, "_program");
        if (live == null) { editor.Close(); return; }

        var list = (ListBox?)Field(editor, "StepList");
        var scroller = list == null ? null : FindAll<ScrollViewer>(list).FirstOrDefault();

        // 连点添加：先把视口挪到末尾（真实使用里用户就停在刚加的那一步附近）。
        List<StepRow> rowsBefore = RowsOf(editor);
        if (list != null && rowsBefore.Count > 0) list.ScrollIntoView(rowsBefore[^1]);
        editor.UpdateLayout();
        PumpFor(editor, 120);

        var adds = new List<double>();
        for (int i = 0; i < 10; i++)
        {
            sw.Restart();
            Call(editor, "AddStepAt", "ui.toast", live.Steps, live.Steps.Count, true);
            editor.UpdateLayout();
            sw.Stop();
            adds.Add(sw.Elapsed.TotalMilliseconds);
        }

        double addAvg = adds.Average();
        Console.WriteLine($"    [perf] 连点添加 10 步：平均 {addAvg:F1} ms，最大 {adds.Max():F0} ms");
        Check(addAvg < 120, $"万步下连续添加不重建整表（平均 {addAvg:F1} ms，旧实现 ~400）");
        Check(live.Steps.Count == count + 10, "10 次添加都落位了");

        // 连点停下后抽屉补开最后一次表单。
        sw.Restart();
        Call(editor, "FlushPendingDrawer");
        editor.UpdateLayout();
        sw.Stop();
        Console.WriteLine($"    [perf] 连点后补开表单：{sw.Elapsed.TotalMilliseconds:F0} ms");

        var host = (ContentControl?)Field(editor, "DrawerHost");
        var form = host?.Content as StepFormView;
        sw.Restart();
        if (form != null) Call(form, "Ok_Click", form, new RoutedEventArgs());
        editor.UpdateLayout();
        sw.Stop();
        Console.WriteLine($"    [perf] 保存抽屉：{sw.Elapsed.TotalMilliseconds:F0} ms");

        if (scroller != null)
        {
            scroller.ScrollToTop();
            editor.UpdateLayout();
            PumpFor(editor, 100);

            var frames = new List<double>();
            for (int i = 0; i < 60; i++)
            {
                sw.Restart();
                scroller.ScrollToVerticalOffset(scroller.VerticalOffset + 56);
                editor.UpdateLayout();
                sw.Stop();
                frames.Add(sw.Elapsed.TotalMilliseconds);
            }

            frames.Sort();
            Console.WriteLine($"    [perf] 万步滚动 56px/帧：平均 {frames.Average():F2} ms，" +
                              $"p95 {frames[(int)(frames.Count * 0.95)]:F2}，最慢 {frames[^1]:F2}");

            // 跳到最后一行（诊断 / 搜索定位走的也是这条路）。
            List<StepRow> rows = RowsOf(editor);
            scroller.ScrollToTop();
            editor.UpdateLayout();
            PumpFor(editor, 80);
            sw.Restart();
            if (rows.Count > 0) list!.ScrollIntoView(rows[^1]);
            double into = sw.Elapsed.TotalMilliseconds;
            sw.Restart();
            editor.UpdateLayout();
            sw.Stop();
            Console.WriteLine($"    [perf] 跳到最后一行：ScrollIntoView {into:F1} ms + 布局 " +
                              $"{sw.Elapsed.TotalMilliseconds:F1} ms，实化 {FindAll<ListBoxItem>(list!).Count} 行");
        }

        sw.Restart();
        Call(editor, "ReloadRows", (Step?)null, false);
        editor.UpdateLayout();
        sw.Stop();
        Console.WriteLine($"    [perf] 整表重建（不校验）：{sw.Elapsed.TotalMilliseconds:F0} ms");

        editor.GetType().GetField("_saved", Any)?.SetValue(editor, true);
        editor.Close();
    }

    /// <summary>
    /// 动作编辑器的中间步骤栏也必须走全局平滑滚动：滚轮落下时不能整格瞬移，最终落到一格。
    /// （这一栏是编辑器里唯一没有外包 ScrollViewer 的长列表，最容易漏配像素滚动。）
    /// </summary>
    private static void EditorStepScrollSection()
    {
        Type? smooth = typeof(ActionEditorWindow).Assembly.GetType("LTools.Views.Controls.SmoothScroll");
        Check(smooth != null, "找到全局平滑滚动入口");
        if (smooth == null) return;

        CallStatic(smooth, "Register");
        if (!SystemParameters.ClientAreaAnimation)
        {
            Check(true, "系统关闭了界面动画：跳过步骤栏平滑滚动断言");
            return;
        }

        var program = new ActionProgram { Name = "步骤栏滚动" };
        for (int i = 0; i < 160; i++)
            program.Steps.Add(new Step
            {
                Unit = "flow.delay",
                In = { ["ms"] = StepArg.FromNumber(100) },
            });

        var editor = new ActionEditorWindow("冒烟", new ActionDto { Name = "步骤栏滚动", Program = program });
        editor.Show();
        editor.UpdateLayout();
        PumpFor(editor, 200);

        var list = (ListBox?)Field(editor, "StepList");
        var scroller = list == null ? null : FindAll<ScrollViewer>(list).FirstOrDefault();
        Check(scroller != null, "步骤栏有自己的 ScrollViewer（像素滚动）");
        if (scroller != null && list != null)
        {
            Check(scroller.ScrollableHeight > 0, "步骤栏真的能滚");

            // ScrollUnit 是挂在列表（ItemsControl）上的附加属性，滚动条本身读不到；
            // 真正决定逻辑/像素滚动的是列表的 VirtualizingPanel。
            // ScrollUnit 挂在列表（ItemsControl）上，面板 / 滚动条读不到；
            // 真正决定逻辑/像素滚动的是列表的附加属性，这里两样都验（属性 + 实际落点）。
            var panel = FindAll<VirtualizingStackPanel>(list).FirstOrDefault();
            Console.WriteLine($"    步骤栏 ScrollUnit（列表）={VirtualizingPanel.GetScrollUnit(list)}" +
                              $"（面板 {panel?.GetType().Name ?? "无"}；CanContentScroll={scroller.CanContentScroll}）");
            Check(VirtualizingPanel.GetScrollUnit(list) == ScrollUnit.Pixel,
                $"步骤栏是像素滚动（ScrollUnit={VirtualizingPanel.GetScrollUnit(list)}）");

            scroller.ScrollToVerticalOffset(10.5);
            scroller.UpdateLayout();
            scroller.ScrollToVerticalOffset(10.5);
            scroller.UpdateLayout();
            Check(Math.Abs(scroller.VerticalOffset - 10.5) < 0.01,
                $"步骤栏能停在半像素位置（{scroller.VerticalOffset:F2}）");

            // 编辑器会在刚打开时补校验 / 变量（会 ScrollIntoView 第一行）：先等这些排完。
            scroller.ScrollToTop();
            PumpFor(editor, 500);

            // 在已实化的行上发滚轮（和真滚轮一样从行隧道到 ScrollViewer）。
            ListBoxItem? row = FindAll<ListBoxItem>(list).FirstOrDefault();
            UIElement target = row ?? (UIElement)scroller;
            target.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount,
                -Mouse.MouseWheelDeltaForOneLine) { RoutedEvent = UIElement.PreviewMouseWheelEvent });

            Check(scroller.VerticalOffset < 55,
                $"步骤栏滚轮落下时没有整格瞬移（{scroller.VerticalOffset:F1}）");
            PumpFor(editor, 400);
            Check(Math.Abs(scroller.VerticalOffset - 56) < 2,
                $"步骤栏平滑滚到一格 56（{scroller.VerticalOffset:F1}）");
        }

        editor.GetType().GetField("_saved", Any)?.SetValue(editor, true);
        editor.Close();
    }

    /// <summary>
    /// 滚动性能守门：步骤列表必须「回收容器 + 按屏预取 + 像素滚动」，长列表和非虚拟化长页面
    /// 每帧重排都应当很轻（打印耗时；阈值放宽，只拦灾难性回退）。
    /// </summary>
    private static void ScrollPerfSection()
    {
        var program = new ActionProgram { Name = "滚动性能" };
        for (int i = 0; i < 400; i++)
            program.Steps.Add(new Step
            {
                Unit = "flow.delay",
                In = { ["ms"] = StepArg.FromNumber(100) },
            });

        var editor = new ActionEditorWindow("冒烟", new ActionDto { Name = "滚动性能", Program = program });
        editor.Width = 1280;
        editor.Height = 780;
        editor.Show();
        editor.UpdateLayout();
        PumpFor(editor, 400);

        var list = (ListBox?)Field(editor, "StepList");
        var scroller = list == null ? null : FindAll<ScrollViewer>(list).FirstOrDefault();
        if (scroller == null)
        {
            Check(false, "滚动性能：找不到步骤列表的 ScrollViewer");
            editor.Close();
            return;
        }

        Console.WriteLine($"    mode={VirtualizingPanel.GetVirtualizationMode(list!)} " +
                          $"cache={VirtualizingPanel.GetCacheLength(list!)} " +
                          $"unit={VirtualizingPanel.GetCacheLengthUnit(list!)} " +
                          $"pixel={VirtualizingPanel.GetScrollUnit(list!)}");

        // 长列表每帧重排要稳：容器回收 + 一屏预取，别让新行在滚动中现造。
        Check(VirtualizingPanel.GetVirtualizationMode(list!) == VirtualizationMode.Recycling,
            "步骤列表回收容器（Recycling）");
        Check(VirtualizingPanel.GetCacheLengthUnit(list!) == VirtualizationCacheLengthUnit.Page,
            "步骤列表预取按屏（Page）");
        Check(VirtualizingPanel.GetScrollUnit(list!) == ScrollUnit.Pixel,
            "步骤列表按像素滚动");

        double PerFrame(int count, double step)
        {
            var sw = new System.Diagnostics.Stopwatch();
            var times = new List<double>(count);
            double max = 0, sum = 0;
            int maxAt = -1;
            for (int i = 0; i < count; i++)
            {
                sw.Restart();
                scroller.ScrollToVerticalOffset(scroller.VerticalOffset + step);
                editor.UpdateLayout();
                sw.Stop();
                double ms = sw.Elapsed.TotalMilliseconds;
                times.Add(ms);
                sum += ms;
                if (ms > max) { max = ms; maxAt = i; }
            }

            times.Sort();
            Console.WriteLine($"    scroll {step:F1}px × {count}: 平均 {sum / count:F2} ms，" +
                              $"p50 {times[count / 2]:F2}，p95 {times[(int)(count * 0.95)]:F2}，" +
                              $"最慢 {max:F2}（第 {maxAt} 帧）");
            return sum / count;
        }

        for (int i = 0; i < 30; i++)
        {
            scroller.ScrollToVerticalOffset(scroller.VerticalOffset + 8);
            editor.UpdateLayout();
        }

        scroller.ScrollToTop();
        editor.UpdateLayout();
        PumpFor(editor, 120);

        int realized = FindAll<ListBoxItem>(list!).Count;
        Console.WriteLine($"    已实例化行 = {realized}，可滚 {scroller.ScrollableHeight:F0}px");

        PerFrame(30, 4.3);

        scroller.ScrollToTop();
        editor.UpdateLayout();
        PumpFor(editor, 150);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        PerFrame(120, 4.3);
        PerFrame(60, 26);

        scroller.ScrollToTop();
        editor.UpdateLayout();
        PumpFor(editor, 120);

        // 一次跳一大段（新行大量进入视口）的耗时：容器实例化是不是瓶颈。
        var jump = new System.Diagnostics.Stopwatch();
        jump.Restart();
        scroller.ScrollToVerticalOffset(scroller.VerticalOffset + 400);
        editor.UpdateLayout();
        jump.Stop();
        Console.WriteLine($"    跳 400px 一次布局 = {jump.Elapsed.TotalMilliseconds:F2} ms");
        Console.WriteLine($"    跳后已实例化行 = {FindAll<ListBoxItem>(list!).Count}");

        editor.GetType().GetField("_saved", Any)?.SetValue(editor, true);
        editor.Close();

        // 非虚拟化的普通长页面（大多数窗口的滚动页）：每帧只是重排一个 StackPanel。
        var panel = new StackPanel();
        for (int i = 0; i < 300; i++)
        {
            panel.Children.Add(new Border
            {
                Height = 26,
                BorderBrush = Brushes.Gainsboro,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Child = new TextBlock { Text = $"第 {i} 行", Margin = new Thickness(12, 4, 0, 0) },
            });
        }

        var page = new ScrollViewer { Width = 400, Height = 400, Content = panel };
        var probe = new Window
        {
            Content = page,
            Width = 420,
            Height = 420,
            WindowStyle = System.Windows.WindowStyle.None,
            ShowInTaskbar = false,
            ShowActivated = false,
        };
        probe.Show();
        probe.UpdateLayout();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        var plain = new System.Diagnostics.Stopwatch();
        double plainSum = 0, plainMax = 0;
        for (int i = 0; i < 60; i++)
        {
            plain.Restart();
            page.ScrollToVerticalOffset(page.VerticalOffset + 4.3);
            probe.UpdateLayout();
            plain.Stop();
            plainSum += plain.Elapsed.TotalMilliseconds;
            plainMax = Math.Max(plainMax, plain.Elapsed.TotalMilliseconds);
        }

        double plainAvg = plainSum / 60;
        Console.WriteLine($"    300 行普通页面：平均 {plainAvg:F2} ms，最慢 {plainMax:F2} ms");
        Check(plainAvg < 4.5, $"普通长页面每帧重排很轻（平均 {plainAvg:F2} ms）");
        probe.Close();
    }

    /// <summary>
    /// 键鼠回放的数据参数：自定义编辑器（摘要 + ● 录制 + ▾ 来源），
    /// 不把整段文本摊进输入框，读回时原样吐出来（表单确认不会丢数据）。
    /// </summary>
    private static void MacroDataSection()
    {
        var data = new MacroData
        {
            DurationMs = 1234,
            DesktopWidth = 1920,
            DesktopHeight = 1080,
            Events =
            {
                new MacroEvent { TimeMs = 0, Kind = MacroEventKind.KeyDown, Vk = 0x41 },
                new MacroEvent { TimeMs = 40, Kind = MacroEventKind.KeyUp, Vk = 0x41 },
            },
        };
        string text = data.Serialize();

        Step step = new() { Unit = "input.macro" };
        step.In["data"] = StepArg.FromText(text);

        var dialog = new StepEditorDialog(step);
        dialog.Show();
        dialog.UpdateLayout();

        var buttons = FindAll<Button>(dialog).Select(b => b.Content as string).ToList();
        Check(buttons.Contains("● 录制"), "键鼠回放这一步有「● 录制」");
        Check(buttons.Contains("▾ 来源"), "键鼠回放这一步有「▾ 来源」");

        var texts = FindAll<TextBlock>(dialog).Select(t => t.Text).ToList();
        Check(texts.Any(t => t.Contains("事件") && t.Contains("秒")), "摘要写出时长与事件数");
        Check(texts.All(t => !t.Contains("v1 ")), "不把整段数据摊进输入框");

        object? form = Field(dialog, "_form");
        object? rows = form == null ? null : Field(form, "_rows");
        object? dataRow = null;
        if (rows is System.Collections.IEnumerable enumerable)
        {
            foreach (object row in enumerable)
            {
                object? spec = row.GetType().GetProperty("Spec", Any)?.GetValue(row);
                if (spec?.GetType().GetProperty("Key")?.GetValue(spec) as string != "data") continue;
                dataRow = row;
                break;
            }
        }

        Check(dataRow != null, "表单里有 data 那一行");
        if (dataRow != null)
        {
            object? editor = dataRow.GetType().GetProperty("Editor", Any)?.GetValue(dataRow);
            object? arg = editor?.GetType().GetMethod("Read", Any)?.Invoke(editor, null);
            object? back = arg?.GetType().GetProperty("Literal", Any)?.GetValue(arg);
            string? backText = back?.GetType().GetMethod("AsText")?.Invoke(back, null) as string;
            Check(backText == text, "读回的就是那段数据（原样，不截断）");
        }

        dialog.Close();

        // 没录过的步骤：表单照样建得出来，摘要说「还没有录制数据」。
        var empty = new StepEditorDialog(new Step { Unit = "input.macro" });
        empty.Show();
        empty.UpdateLayout();
        Check(FindAll<TextBlock>(empty).Any(t => t.Text.Contains("还没有录制数据")),
            "空数据也有明确的提示");
        empty.Close();
    }

    /// <summary>
    /// 运行命令的简单动作表单：必须带「工作目录」（与动作单元同一个参数），
    /// 打开文件 / 启动程序也有；打开文件夹 / 网址没有。数据层保留规则在 selftest 里。
    /// </summary>
    private static void SimpleCommandFormSection()
    {
        Type actions = typeof(SimpleActionDialog).Assembly
            .GetType("LTools.Features.Panel.SimpleActions", true)!;
        var catalog = ((System.Collections.IEnumerable)actions
                .GetField("Catalog", Any | System.Reflection.BindingFlags.Static)!.GetValue(null)!)
            .Cast<object>().ToList();

        object KindOf(string name) =>
            catalog.Single(k => (string)k.GetType().GetProperty("Name")!.GetValue(k)! == name);

        object NewDialog(object kind, ActionDto? existing) =>
            typeof(SimpleActionDialog).GetConstructors(Any).Single()
                .Invoke(new object?[] { kind, existing });

        static Dictionary<string, string> ValuesOfDialog(Window window)
        {
            object? edit = window.GetType().GetMethod("TryBuild", Any)!
                .Invoke(window, new object?[] { true, false });
            return (Dictionary<string, string>)edit!.GetType().GetProperty("Values")!.GetValue(edit)!;
        }

        // ---- 运行命令：已有工作目录 → 表单读得出来、读得回去 ----
        var commandProgram = new ActionProgram { Name = "跑脚本" };
        commandProgram.Steps.Add(Step.Of("app").WithText("operation", "runCommand")
            .WithText("command", "python run.py")
            .WithText("terminal", "pwsh7")
            .With("capture", StepArg.FromBool(true))
            .WithText("workdir", @"C:\Work"));
        var command = new ActionDto
        {
            Id = "a-run",
            Name = "跑脚本",
            SimpleKind = "runCommand",
            Program = commandProgram,
        };

        var commandWindow = (Window)NewDialog(KindOf("运行命令"), command);
        commandWindow.Show();
        commandWindow.UpdateLayout();

        var workdirBox = (TextBox?)commandWindow.GetType().GetField("_workdir", Any)?.GetValue(commandWindow);
        Check(workdirBox != null, "运行命令表单有「工作目录」输入框");
        Check(workdirBox?.Text == @"C:\Work", $"工作目录回填原值（实际「{workdirBox?.Text}」）");
        Dictionary<string, string> values = ValuesOfDialog(commandWindow);
        Check(values.TryGetValue("workdir", out string? workdir) && workdir == @"C:\Work",
            "表单读值带上 workdir");

        workdirBox!.Text = @"D:\脚本";
        commandWindow.UpdateLayout();
        Check(ValuesOfDialog(commandWindow)["workdir"] == @"D:\脚本", "改工作目录读得回来");
        SavePng(commandWindow, "simple-run-command.png");
        commandWindow.Close();

        // ---- 打开文件 / 启动程序也有；打开文件夹 / 网址没有 ----
        foreach (var (name, expectWorkdir) in new[]
                 {
                     ("打开文件", true), ("启动程序", true), ("运行命令", true),
                     ("打开文件夹", false), ("打开网址", false),
                 })
        {
            var window = (Window)NewDialog(KindOf(name), null);
            window.Show();
            window.UpdateLayout();
            bool hasWorkdir = window.GetType().GetField("_workdir", Any)?.GetValue(window) != null;
            bool hasLabel = FindAll<TextBlock>(window).Any(t => t.Text == "工作目录");
            Check(hasWorkdir == expectWorkdir, $"「{name}」{(expectWorkdir ? "有" : "没有")}工作目录输入框");
            Check(hasLabel == expectWorkdir, $"「{name}」{(expectWorkdir ? "有" : "没有")}「工作目录」标题");
            window.Close();
        }
    }

    /// <summary>
    /// 键鼠回放的**简单动作表单**（`SimpleActionDialog`）：数据行 + 回放参数，不再进三栏编辑器。
    /// </summary>
    private static void SimpleMacroFormSection()
    {
        var data = new MacroData
        {
            DurationMs = 12_300,
            DesktopWidth = 1920,
            DesktopHeight = 1080,
            Events =
            {
                new MacroEvent { TimeMs = 0, Kind = MacroEventKind.KeyDown, Vk = 0x41 },
                new MacroEvent { TimeMs = 40, Kind = MacroEventKind.MouseMove, X = 400, Y = 300 },
                new MacroEvent { TimeMs = 80, Kind = MacroEventKind.KeyUp, Vk = 0x41 },
            },
        };
        var program = new ActionProgram { Name = "录制 12-02 10:30" };
        program.Steps.Add(Step.Of("input.macro")
            .WithText("data", data.Serialize())
            .With("speed", StepArg.FromNumber(2))
            .With("loops", StepArg.FromNumber(3))
            .With("countdownMs", StepArg.FromNumber(500))
            .WithText("content", "keyboard"));
        var action = new ActionDto
        {
            Id = "a-macro",
            Name = "录制 12-02 10:30",
            SimpleKind = "replayMacro",
            Program = program,
        };

        Type actions = typeof(SimpleActionDialog).Assembly
            .GetType("LTools.Features.Panel.SimpleActions", true)!;
        var catalog = ((System.Collections.IEnumerable)actions
                .GetField("Catalog", Any | System.Reflection.BindingFlags.Static)!.GetValue(null)!)
            .Cast<object>().ToList();
        object kind = catalog.Single(k =>
            (string)k.GetType().GetProperty("Name")!.GetValue(k)! == "键鼠回放");

        object dialog = typeof(SimpleActionDialog).GetConstructors(Any).Single()
            .Invoke(new object?[] { kind, action });
        var window = (Window)dialog;
        window.Show();
        window.UpdateLayout();

        var form = window.FindName("FormHost") as StackPanel;
        Check(form is { Children.Count: >= 7 }, $"简单动作表单行数够（实际 {form?.Children.Count ?? -1}）");
        Check(FindAll<TextBlock>(window).Any(t => t.Text.Contains("事件")), "数据行写出时长与事件数");

        SavePng(window, "simple-macro.png");
        window.Close();
    }

    /// <summary>
    /// 录制宏时窗口「让开」：必须是最小化，**不能 <c>Hide()</c>**。
    /// 模态窗口一 <c>Hide()</c>，<c>ShowDialog</c> 当场结束；之后 <c>Show()</c> 出来的是非模态窗口，
    /// 「取消 / 确定」里设 <c>DialogResult</c> 抛 <see cref="InvalidOperationException"/>，
    /// 被界面宿主吞掉 → 用户看到的就是「点了取消关不掉，只有 ✕ 能关」（2026-12-07 的偶发）。
    /// 这里用真 <c>ShowDialog</c>：让开 → 还原 → 取消，验证模态还在、窗口能关。
    /// </summary>
    private static void RecordingStepAsideSection()
    {
        var program = new ActionProgram { Name = "录制让开冒烟" };
        program.Steps.Add(new Step { Unit = "flow.delay", In = { ["ms"] = StepArg.FromNumber(100) } });

        var editor = new ActionEditorWindow("冒烟", new ActionDto { Name = "录制让开", Program = program });

        bool stepped = false, restored = false, stillModal = false;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            stepped = editor.WindowState == WindowState.Minimized;
            editor.RestoreAfterMacroRecording();
            restored = editor.WindowState == WindowState.Normal;

            // 让开之后模态没被结束：这里设 DialogResult 不该抛（抛了就是「取消点不动」回来了）
            editor.GetType().GetField("_saved", Any)?.SetValue(editor, true);   // 不弹「保存吗」
            try
            {
                editor.DialogResult = false;
                stillModal = true;
            }
            catch (InvalidOperationException)
            {
                stillModal = false;
                editor.Close();
            }
        };

        editor.Loaded += (_, _) =>
        {
            editor.StepAsideForRecording();
            timer.Start();
        };
        editor.ShowDialog();

        Check(stepped, "录制让开 = 最小化（Hide() 会结束模态循环）");
        Check(restored, "录制结束还原成正常窗口");
        Check(stillModal, "让开 / 还原之后仍是模态窗口：取消能设 DialogResult");
        Check(!editor.IsVisible, "取消把窗口关掉了");
    }

    /// <summary>
    /// 上一步 / 下一步：保存当前步骤后打开相邻步骤，列表高亮也必须跟着走
    /// （以前高亮停在上一步，看起来像「打开的是第 1 步、选中的却是第 2 步」）。
    /// </summary>
    private static void DrawerNavSection()
    {
        var program = new ActionProgram { Name = "导航冒烟" };
        program.Steps.Add(new Step { Unit = "flow.delay", In = { ["ms"] = StepArg.FromNumber(100) } });
        program.Steps.Add(new Step { Unit = "flow.delay", In = { ["ms"] = StepArg.FromNumber(200) } });

        var editor = new ActionEditorWindow("冒烟", new ActionDto { Name = "导航", Program = program });
        editor.Show();
        editor.UpdateLayout();

        var live = (ActionProgram?)Field(editor, "_program");
        Check(live?.Steps.Count == 2, "编辑器里是两步");
        if (live == null) { editor.Close(); return; }

        Call(editor, "OpenRootEdit", live.Steps[0], live.Steps, 0, false);
        editor.UpdateLayout();

        var host = (ContentControl?)Field(editor, "DrawerHost");
        var list = (ListBox?)Field(editor, "StepList");
        var form = host?.Content as StepFormView;
        Check(form != null && list != null, "抽屉与步骤列表都在");
        if (form == null || list == null) { editor.Close(); return; }

        // 下一步：打开第 2 步，高亮也到第 2 步
        Call(form, "Next_Click", form, new RoutedEventArgs());
        editor.UpdateLayout();

        object? frame = Field(editor, "_frame");
        var opened = host?.Content as StepFormView;
        var selected = list.SelectedItem as StepRow;
        Check(frame != null && Prop(frame, "Index") is 1, "下一步：抽屉打开的是第 2 步");
        Check(opened != null && !ReferenceEquals(opened, form), "下一步：换了一张表单");
        Check(selected != null && ReferenceEquals(selected.Step, live.Steps[1]),
            "下一步：列表高亮跟着到第 2 步");
        Check(opened != null && ReferenceEquals(Prop(frame!, "Original"), live.Steps[1]),
            "下一步：抽屉的原始步骤是第 2 步");

        // 上一步：回第 1 步，高亮也回第 1 步
        if (opened != null) Call(opened, "Prev_Click", opened, new RoutedEventArgs());
        editor.UpdateLayout();

        frame = Field(editor, "_frame");
        selected = list.SelectedItem as StepRow;
        Check(frame != null && Prop(frame, "Index") is 0, "上一步：抽屉打开的是第 1 步");
        Check(selected != null && ReferenceEquals(selected.Step, live.Steps[0]),
            "上一步：列表高亮跟着回第 1 步");

        editor.GetType().GetField("_saved", Any)?.SetValue(editor, true);
        editor.Close();
    }

    /// <summary>
    /// 大动作切换目标的耗时守卫：变量引用统计、步骤行重建、变量行重建都不能是 O(变量² × 步骤)，
    /// 否则切到子动作 / 切回动作会有一两秒的卡顿。阈值放得很宽，只拦明显回退。
    /// </summary>
    private static void SwitchPerfSection()
    {
        var program = new ActionProgram { Name = "切换性能" };
        for (int i = 0; i < 30; i++)
            program.Variables.Add(new VariableDef
            {
                Key = "v" + i, Type = ValueKind.text, Direction = VariableDirection.local,
            });

        for (int i = 0; i < 120; i++)
        {
            var step = new Step { Unit = "ui.toast" };
            step.In["text"] = StepArg.FromText($"第 {i} 步 ${{v{i % 30}}}");
            program.Steps.Add(step);
        }

        var block = new Step { Unit = "flow.if" };
        block.When.Rows.Add(ConditionRow.Of(StepArg.FromVar("v0"), "equals", StepArg.FromText("x")));
        for (int i = 0; i < 10; i++)
        {
            var child = new Step { Unit = "ui.toast" };
            child.In["text"] = StepArg.FromText("then");
            block.Then.Add(child);
        }
        program.Steps.Add(block);

        var local = new SubActionDef { Id = "sub-perf01", Name = "性能子动作" };
        for (int i = 0; i < 20; i++)
        {
            var step = new Step { Unit = "ui.toast" };
            step.In["text"] = StepArg.FromText($"子动作第 {i} 步 ${{v{i % 30}}}");
            local.Steps.Add(step);
        }
        program.SubActions.Add(local);

        var editor = new ActionEditorWindow("冒烟", new ActionDto { Name = "切换性能", Program = program });
        editor.Show();
        editor.UpdateLayout();

        var nav = (ListBox?)Field(editor, "TargetNav");
        var subs = (ListBox?)Field(editor, "SubActionList");
        var list = (ListBox?)Field(editor, "StepList");
        var header = (TextBlock?)Field(editor, "StepsHeader");
        var nameBox = (TextBox?)Field(editor, "NameBox");
        if (nav == null || subs == null || list == null || header == null || nameBox == null)
        {
            Check(false, "性能页导航控件不在");
            editor.Close();
            return;
        }

        var watch = Stopwatch.StartNew();
        nav.SelectedIndex = 1;
        Pump(editor);
        editor.UpdateLayout();
        subs.SelectedIndex = 0;

        // 先反馈、后重建：点下子动作的同一拍，标题与名称就该换成子动作的，两栏才开始建。
        Check(nameBox.Text == local.Name, $"点击当下名称框已切到子动作（实际「{nameBox.Text}」）");
        Check(header.Text.Contains("正在打开"), $"重建排到下一帧、先给提示（实际「{header.Text}」）");

        Pump(editor);
        editor.UpdateLayout();
        Check(!header.Text.Contains("正在打开"), "重建完成后提示消失");
        Check(list.Items.Count == local.Steps.Count, $"子动作步骤已建好（{list.Items.Count} 行）");
        long openSub = watch.ElapsedMilliseconds;

        watch.Restart();
        nav.SelectedIndex = 0;
        Pump(editor);
        editor.UpdateLayout();
        long backToAction = watch.ElapsedMilliseconds;

        Console.WriteLine($"  · 切换耗时：动作→子动作 {openSub} ms，子动作→动作 {backToAction} ms");
        Check(openSub < 2000, $"切到子动作不应卡顿（实际 {openSub} ms）");
        Check(backToAction < 2000, $"切回动作不应卡顿（实际 {backToAction} ms）");

        editor.GetType().GetField("_saved", Any)?.SetValue(editor, true);
        editor.Close();
    }

    /// <summary>
    /// 右栏最大宽度：窗口只有 1046 宽时，记着的 720 必须收回去，
    /// 不能让「左栏 242 + 中栏 360 + 右栏 720」超出窗口、把右侧裁掉。
    /// </summary>
    private static void DrawerWidthSection()
    {
        var program = new ActionProgram { Name = "右栏宽度冒烟" };
        program.Steps.Add(new Step { Unit = "flow.delay", In = { ["ms"] = StepArg.FromNumber(100) } });

        var editor = new ActionEditorWindow("冒烟", new ActionDto { Name = "右栏宽度", Program = program });
        editor.Show();
        editor.Width = 1046;
        editor.UpdateLayout();

        var live = (ActionProgram?)Field(editor, "_program");
        Check(live != null, "编辑器里有这一步");
        if (live == null) { editor.Close(); return; }

        Call(editor, "OpenRootEdit", live.Steps[0], live.Steps, 0, false);
        editor.UpdateLayout();

        // 用户上次在大窗口里把抽屉拖到 720；这次窗口只有 1046 宽。
        editor.GetType().GetField("_drawerWidth", Any)?.SetValue(editor, 720.0);
        Call(editor, "ApplyDrawerWidth");
        editor.UpdateLayout();

        var columns = (Grid?)Field(editor, "EditorColumns");
        var left = (ColumnDefinition?)Field(editor, "LeftColumn");
        var steps = (ColumnDefinition?)Field(editor, "StepsColumn");
        var right = (ColumnDefinition?)Field(editor, "RightColumn");
        Check(columns != null && left != null && steps != null && right != null, "三栏都在");
        if (columns == null || left == null || steps == null || right == null)
        {
            editor.Close();
            return;
        }

        double total = left.ActualWidth + steps.ActualWidth + right.ActualWidth;
        Check(total <= columns.ActualWidth + 1.0,
            $"三栏不超出窗口（{total:F0} <= {columns.ActualWidth:F0}）");
        Check(right.ActualWidth <= columns.ActualWidth - 242 - 360 + 1.0,
            $"右栏收到放得下的宽度（{right.ActualWidth:F0}）");
        Check(steps.ActualWidth >= 359.0,
            $"中栏没被压到 MinWidth 以下（{steps.ActualWidth:F0}）");
        SavePng(editor, "drawer-width-clamped.png");

        // 窗口拉大后按记着的 720 恢复（不是一直停在被夹小的值上）。
        editor.Width = 1400;
        editor.UpdateLayout();
        Check(Math.Abs(right.ActualWidth - 720) < 1.0,
            $"窗口拉大后按偏好恢复 720（实际 {right.ActualWidth:F0}）");

        editor.GetType().GetField("_saved", Any)?.SetValue(editor, true);
        editor.Close();
    }

    /// <summary>
    /// 试运行面板：默认高度就够看变量值（两行卡片），拖动夹在 140–460，
    /// 空值有占位、失败摘要写在变量区标题下。
    /// </summary>
    private static void RunPanelSection()
    {
        var program = new ActionProgram { Name = "试运行面板冒烟" };
        program.Steps.Add(new Step { Unit = "flow.delay", In = { ["ms"] = StepArg.FromNumber(10) } });

        var editor = new ActionEditorWindow("冒烟", new ActionDto { Name = "试运行面板", Program = program });
        editor.Show();
        editor.UpdateLayout();

        var body = (FrameworkElement?)Field(editor, "RunBody");
        var grip = (FrameworkElement?)Field(editor, "RunResizeGrip");
        var toggle = (Button?)Field(editor, "RunToggleButton");
        Check(body != null && grip != null && toggle != null, "试运行面板的控件都在");
        if (body == null || grip == null || toggle == null)
        {
            editor.Close();
            return;
        }

        Check(body.Visibility == Visibility.Collapsed, "默认收起");
        Check(body.Height >= 140 && body.Height <= 460,
            $"打开时的高度落在 140–460（实际 {body.Height:F0}）");

        // 别受上次拖过的记忆影响：这一段固定从 220 开始测。
        editor.GetType().GetField("_runPanelHeight", Any)?.SetValue(editor, 220.0);
        body.Height = 220;

        Call(editor, "RunToggle_Click", editor, new RoutedEventArgs());
        editor.UpdateLayout();
        Check(body.Visibility == Visibility.Visible, "点「展开」显示面板");
        Check(grip.Visibility == Visibility.Visible, "展开时出现可以拖的细线");
        Check((string?)toggle.Content == "收起", "按钮变成「收起」");

        Call(editor, "RunResizeGrip_DragDelta", grip, new DragDeltaEventArgs(0, -80));
        editor.UpdateLayout();
        Check(Math.Abs(body.Height - 300) < 0.5, $"往上拖 80 → 高 300（实际 {body.Height:F0}）");

        // 记的是比例：窗口变高，面板跟着按比例长，而不是钉死在 300 像素。
        var columns = (Grid?)Field(editor, "EditorColumns");
        double baseBefore = columns?.ActualHeight ?? 0;
        double ratio = (double?)Field(editor, "_runPanelRatio") ?? 0;
        Check(baseBefore > 300, $"量得到中栏高度（实际 {baseBefore:F0}）");
        Check(ratio > 0 && ratio <= 1, $"拖完算出比例（实际 {ratio:F3}）");
        Check(Math.Abs(ratio * baseBefore - 300) < 1.0, "比例 × 中栏高度 = 拖出来的高度");

        editor.Height = 900;
        editor.UpdateLayout();
        double baseAfter = columns?.ActualHeight ?? 0;
        Check(baseAfter > baseBefore + 50, $"窗口变高中栏也变高（{baseBefore:F0} → {baseAfter:F0}）");
        Check(body.Height > 300, $"面板跟着变高（实际 {body.Height:F0}）");
        Check(Math.Abs(body.Height - ratio * baseAfter) < 1.0, "新高度还是同一个比例");

        Call(editor, "RunResizeGrip_DragDelta", grip, new DragDeltaEventArgs(0, -9999));
        editor.UpdateLayout();
        Check(Math.Abs(body.Height - 460) < 0.5, $"拖过头夹在上限（实际 {body.Height:F0}）");

        // 双击把手回默认（只动内存，不写配置）。
        Call(editor, "ResetRunPanelHeight");
        editor.UpdateLayout();
        Check(Math.Abs(body.Height - 220) < 0.5, $"双击把手回到默认 220（实际 {body.Height:F0}）");
        Check((double?)Field(editor, "_runPanelRatio") == 0, "重置后比例也清成 0");

        // 变量快照 + 失败摘要（成功 / 失败结果都由引擎给，这里直接造一个失败结果）。
        var variables = new Dictionary<string, Value>
        {
            ["browserSession"] = Value.Empty,
            ["browserText"] = Value.FromText("你好"),
        };
        object? failed = CallStatic(typeof(ActionRunResult), "Failure",
            variables, 3, TimeSpan.FromMilliseconds(12), "找不到图片", null, false,
            "#2 · 点击图片", ActionErrorKind.notFound, RunStopReason.none);
        Check(failed != null, "造得出失败结果");
        if (failed == null)
        {
            editor.Close();
            return;
        }

        Call(editor, "FillSnapshot", failed);
        Call(editor, "ShowSnapshotFailure", failed);
        editor.UpdateLayout();

        var list = (ListView?)Field(editor, "SnapshotList");
        var rows = list?.Items.OfType<SnapshotRow>().ToList() ?? new List<SnapshotRow>();
        Check(rows.Count == 2, $"两个变量各一行（实际 {rows.Count}）");
        SnapshotRow? session = rows.FirstOrDefault(r => r.Name == "browserSession");
        SnapshotRow? text = rows.FirstOrDefault(r => r.Name == "browserText");
        Check(session?.Value == "（空）", $"空变量显示「（空）」（实际「{session?.Value}」）");
        Check(session?.IsPlaceholder == true, "空变量按占位样式（灰斜体）画");
        Check(text?.Value == "你好", $"非空变量原样显示（实际「{text?.Value}」）");

        var failure = (TextBlock?)Field(editor, "SnapshotFailure");
        Check(failure?.Visibility == Visibility.Visible, "失败时变量区标题下出现摘要");
        Check(failure?.Text.Contains("找不到图片", StringComparison.Ordinal) == true,
            $"摘要带失败原因（实际「{failure?.Text}」）");
        Check(failure?.Text.Contains("未写入", StringComparison.Ordinal) == true,
            "摘要写明「空 = 失败前未写入」");
        SavePng(editor, "run-panel.png");

        Call(editor, "HideSnapshotFailure");
        editor.UpdateLayout();
        Check(failure?.Visibility == Visibility.Collapsed, "下次运行前摘要清掉");

        editor.GetType().GetField("_saved", Any)?.SetValue(editor, true);
        editor.Close();
    }

    /// <summary>
    /// 应用选择器：拼音 / 首字母 / 子序列能搜到，最近用过的排前面，图标取得到，空结果有提示。
    /// </summary>
    private static void AppPickerSection()
    {
        string notepad = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System), "notepad.exe");
        Check(File.Exists(notepad), "找得到 notepad.exe 用来测图标");

        var entries = new List<AppEntry>
        {
            new() { Name = "微信", Target = @"C:\apps\wechat.exe", Kind = AppKind.executable, Source = "appsFolder" },
            new() { Name = "计算器", Target = "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", Kind = AppKind.package, Source = "appsFolder" },
            new() { Name = "Visual Studio Code", Target = @"C:\apps\code.exe", Kind = AppKind.executable, Source = "desktop" },
            new() { Name = "记事本", Target = notepad, Kind = AppKind.executable, Source = "appsFolder" },
        };
        foreach (AppEntry entry in entries) AppCatalog.Prepare(entry);

        var window = new AppPickerWindow(entries, new[] { @"C:\apps\wechat.exe" });
        window.Show();
        window.UpdateLayout();

        var list = (ListBox?)Field(window, "ItemList");
        var emptyHint = (TextBlock?)Field(window, "EmptyHint");
        var countText = (TextBlock?)Field(window, "CountText");
        Check(list != null && emptyHint != null && countText != null, "选择器的控件都在");
        if (list == null || emptyHint == null || countText == null)
        {
            window.Close();
            return;
        }

        List<AppPickerRow> Rows() => list.Items.OfType<AppPickerRow>().ToList();

        // 点选回归：ListBox / ListBoxItem 一旦 Focusable=False，WPF 就把点选吞了，永远只选中第一行。
        var firstItem = (ListBoxItem?)list.ItemContainerGenerator.ContainerFromIndex(0);
        Check(list.Focusable, "列表本身可获得焦点（否则点选不生效）");
        Check(firstItem == null || firstItem.Focusable, "列表项可获得焦点（否则只能选第一行）");

        window.ApplyFilter("wx");
        window.UpdateLayout();
        Check(Rows().Count == 1 && Rows()[0].Name == "微信", "wx 命中微信");
        Check((list.SelectedItem as AppPickerRow)?.Name == "微信", "第一条被选中（回车就能用）");

        window.ApplyFilter("jsq");
        window.UpdateLayout();
        Check(Rows().Count == 1 && Rows()[0].Name == "计算器", "jsq 命中计算器");

        window.ApplyFilter("vscode");
        window.UpdateLayout();
        Check(Rows().Count == 1 && Rows()[0].Name == "Visual Studio Code", "vscode 用子序列命中");

        window.ApplyFilter("");
        window.UpdateLayout();
        Check(Rows().Count == 4 && Rows()[0].Name == "微信", "空搜索时最近用过的排第一");
        Check(Rows()[0].RecentTag == "最近", "第一行带「最近」标记");
        Check(Rows().Count(r => r.RecentTag.Length > 0) == 1, "只有最近用过的那条带标记");
        Check(countText.Text == "4 / 4", $"右上角显示数量（实际「{countText.Text}」）");
        SavePng(window, "app-picker.png");

        // 选中第二行后重新过滤（后台刷新走同一条路）：选中不能被打回第一行。
        list.SelectedIndex = 2;
        Check((list.SelectedItem as AppPickerRow)?.Name == "Visual Studio Code", "能选中第三行");
        window.ApplyFilter("");
        window.UpdateLayout();
        Check((list.SelectedItem as AppPickerRow)?.Name == "Visual Studio Code",
            "重新过滤不会把选中的行打回第一行");

        AppEntry notepadEntry = entries.First(e => e.Name == "记事本");
        Check(AppIcons.ExtractNow(notepadEntry) != null, "真实 exe 能解出图标");
        Check(AppIcons.Cached(notepadEntry) != null, "解出来的图标进了缓存");
        AppPickerRow calculator = Rows().First(r => r.Name == "计算器");
        Check(calculator.Detail == "商店 / 打包应用", "商店应用副标题写明种类");
        Check(calculator.Target == @"shell:AppsFolder\Microsoft.WindowsCalculator_8wekyb3d8bbwe!App",
            "选择器写回的是规范启动目标（shell:AppsFolder\\AUMID）");

        window.ApplyFilter("zzzz");
        window.UpdateLayout();
        Check(Rows().Count == 0, "搜不到时列表为空");
        Check(emptyHint.Visibility == Visibility.Visible, "空结果显示提示");
        Check(countText.Text == "0 / 4", $"空结果的数量正确（实际「{countText.Text}」）");
        SavePng(window, "app-picker-empty.png");

        window.ApplyFilter("wx");
        window.UpdateLayout();
        Call(window, "MoveSelection", 1);   // 只有一行：不动
        Check((list.SelectedItem as AppPickerRow)?.Name == "微信", "只有一行时上下键不乱跳");

        window.Close();

        // 参数里已经有这个程序：打开选择器时直接选中它，回车不会换掉。
        var reopened = new AppPickerWindow(entries, Array.Empty<string>(), @"C:\apps\code.exe");
        reopened.Show();
        reopened.UpdateLayout();
        var reopenedList = (ListBox?)Field(reopened, "ItemList");
        Check((reopenedList?.SelectedItem as AppPickerRow)?.Name == "Visual Studio Code",
            "参数里已有的程序打开时直接选中");
        reopened.Close();

        // 包的规范启动目标同时用于最近排序、当前值匹配与写回。
        const string calculatorTarget = @"shell:AppsFolder\Microsoft.WindowsCalculator_8wekyb3d8bbwe!App";
        var pkgReopened = new AppPickerWindow(entries, new[] { calculatorTarget }, calculatorTarget);
        pkgReopened.Show();
        pkgReopened.UpdateLayout();
        var pkgList = (ListBox?)Field(pkgReopened, "ItemList");
        var pkgRows = pkgList?.Items.OfType<AppPickerRow>().ToList() ?? new List<AppPickerRow>();
        Check(pkgRows.Count == 4 && pkgRows[0].Name == "计算器" && pkgRows[0].RecentTag == "最近",
            "包应用按规范启动目标参与最近排序与标记");
        Check((pkgList?.SelectedItem as AppPickerRow)?.Name == "计算器",
            "参数里已有规范包目标打开时直接选中");
        pkgReopened.Close();

        // 「启动程序」的「程序」参数上真的挂了这条来源
        var launch = Step.Of("app").WithText("operation", "launch");
        var dialog = new StepEditorDialog(launch);
        dialog.Show();
        dialog.UpdateLayout();

        ValueField? target = FindFirst<ValueField>(dialog);
        Check(target != null, "启动程序表单建出来了");
        if (target != null)
        {
            List<string> labels = MenuLabels(target);
            Check(labels.Contains("选择应用/程序…"), "「程序」的来源里有「选择应用/程序…」");
            Check(labels.Contains("文件…"), "「文件…」还在（绿色软件自己挑 exe）");
        }

        dialog.Close();
    }

    /// <summary>
    /// 先落位、后补参数：点一下动作单元就进步骤栏，抽屉只是顺手填；关掉抽屉步骤还在。
    /// </summary>
    private static void DrawerAddSection()
    {
        var program = new ActionProgram { Name = "先落位冒烟" };
        var editor = new ActionEditorWindow("冒烟", new ActionDto { Name = "先落位", Program = program });
        editor.Show();
        editor.UpdateLayout();

        var live = (ActionProgram?)Field(editor, "_program");
        Check(live != null, "编辑器建得出来");
        if (live == null) { editor.Close(); return; }

        // 点「如果」：空条件块直接进主栏，抽屉里编辑的就是这一步（不再另存一份草稿）。
        Call(editor, "AddStep", "flow.if");
        editor.UpdateLayout();
        PumpFor(editor, 160);

        Check(live.Steps.Count == 1 && live.Steps[0].Unit == "flow.if", "「如果」已经进了步骤栏");
        Step step = live.Steps[0];
        Check(step.When.Rows.Count == 0, "条件是空的，等之后补");
        Check(CallResult(editor, "IsDirty") is true, "落位就是改动，关窗会问要不要保存");

        object? frame = Field(editor, "_frame");
        Check(frame != null && ReferenceEquals(Prop(frame, "Original"), step),
            "抽屉编辑的就是刚插进去的那一步");
        Check(frame != null && (string?)Prop(frame, "UnitKey") == "flow.if", "抽屉里是「如果」");

        var host = (ContentControl?)Field(editor, "DrawerHost");
        Check(host?.Content is StepFormView, "右栏打开了参数表单");
        var ifForm = host?.Content as StepFormView;

        // 行上的 ✕ 是即时的：空条件 / 缺必填不用先点「校验」就能看到。
        StepRow? ifRow = RowsOf(editor).FirstOrDefault(r => ReferenceEquals(r.Step, step));
        Check(ifRow?.IssueMark == "✕", "空条件块行首标着错误");
        Check(ifRow?.IssueTip.Contains("条件", StringComparison.Ordinal) == true,
            "悬停说明指出差什么");

        // 空条件也允许保存：抽屉不关，行首继续标 ✕（校验器仍然拦运行）。
        if (ifForm != null) Call(ifForm, "Ok_Click", ifForm, new RoutedEventArgs());
        editor.UpdateLayout();
        Check(live.Steps.Count == 1 && live.Steps[0].When.Rows.Count == 0 && Field(editor, "_frame") != null,
            "空条件也允许保存（步骤留着、抽屉不关）");
        Check(RowsOf(editor).FirstOrDefault(r => ReferenceEquals(r.Step, live.Steps[0]))?.IssueMark == "✕",
            "保存后空条件仍标 ✕");

        // 收掉抽屉（相当于取消表单编辑），已经落位的步骤不受影响。
        Call(editor, "CloseDrawer");
        Call(editor, "AddStep", "ui.toast");
        editor.UpdateLayout();
        PumpFor(editor, 160);

        Check(live.Steps.Count == 2 && live.Steps[1].Unit == "ui.toast", "第二步也直接落位");
        Check(!live.Steps[1].In.ContainsKey("text"), "必填内容先空着");

        StepRow? toastRow = RowsOf(editor).FirstOrDefault(r => ReferenceEquals(r.Step, live.Steps[1]));
        Check(toastRow?.IssueMark == "✕", "缺必填参数的行首有 ✕");
        Check(toastRow?.IssueTip.Contains("内容", StringComparison.Ordinal) == true,
            "悬停说明点名缺少的参数");

        // 必填星号是红字，标签本体仍是正文色。
        var toastForm = host?.Content as StepFormView;
        var toastLabel = toastForm == null ? null : FindAll<TextBlock>(toastForm).FirstOrDefault(t =>
            t.Inlines.OfType<Run>().FirstOrDefault()?.Text == "内容");
        var star = toastLabel?.Inlines.OfType<Run>().LastOrDefault();
        var dangerBrush = Application.Current.TryFindResource("DangerBrush");
        Check(star?.Text == " *" && ReferenceEquals(star.Foreground, dangerBrush),
            "必填项的 * 用危险色（红）");

        // 空参数也能保存：缺内容不拦，抽屉不关，行首的 ✕ 继续留着。
        if (toastForm != null) Call(toastForm, "Ok_Click", toastForm, new RoutedEventArgs());
        editor.UpdateLayout();
        Check(Field(editor, "_frame") != null && host?.Content is StepFormView,
            "空参数也能保存（抽屉不关）");
        Check(toastForm != null && Prop(toastForm, "HasEdits") is false, "保存后不再算未保存改动");
        Check(RowsOf(editor).FirstOrDefault(r => r.Step?.Unit == "ui.toast")?.IssueMark == "✕",
            "保存后行首仍标着缺必填");

        SavePng(editor, "step-add-first.png");

        Call(editor, "CloseDrawer");
        editor.UpdateLayout();
        Check(live.Steps.Count == 2, "关掉抽屉两步都还在");

        // 「保存并继续添加」：这一步先落位，保存后在后面再放一个同单元的空步骤。
        Call(editor, "AddStep", "flow.delay");
        editor.UpdateLayout();
        PumpFor(editor, 160);
        Check(live.Steps.Count == 3 && live.Steps[2].Unit == "flow.delay", "等待直接落位（默认 500 毫秒）");

        var delayHost = (ContentControl?)Field(editor, "DrawerHost");
        var delayForm = delayHost?.Content as StepFormView;
        var continueButton = delayForm == null ? null : (Button?)Field(delayForm, "ContinueButton");
        Check(continueButton?.Visibility == Visibility.Visible, "新步骤有「保存并继续添加」");
        if (delayForm != null)
            CallResult(delayForm, "Continue_Click", delayForm, new RoutedEventArgs());
        editor.UpdateLayout();

        Check(live.Steps.Count == 4 && live.Steps[3].Unit == "flow.delay",
            $"保存并继续添加：后面又落了一步（实际 {live.Steps.Count} 步）");
        if (live.Steps.Count < 4) { editor.GetType().GetField("_saved", Any)?.SetValue(editor, true); editor.Close(); return; }

        object? nextFrame = Field(editor, "_frame");
        Check(nextFrame != null && ReferenceEquals(Prop(nextFrame, "Original"), live.Steps[3]),
            "抽屉接着编辑新落位的那一步");

        // 拖入 / Ctrl+点击 / 右键「只插入」：先落位，但不打开抽屉。
        Call(editor, "CloseDrawer");
        Call(editor, "AddStepAt", "flow.delay", live.Steps, live.Steps.Count, false);
        editor.UpdateLayout();
        Check(live.Steps.Count == 5, "只插入也先落位");
        Check(Field(editor, "_frame") == null, "只插入不打开抽屉");

        editor.GetType().GetField("_saved", Any)?.SetValue(editor, true);
        editor.Close();
    }

    /// <summary>
    /// 抽屉开着时把步骤拖进块体，再保存块步骤的参数：块体内容以列表里的实时结构为准，不能被表单里那份旧快照覆盖。
    /// 复现：加一步 → 加「重复」（抽屉自动打开）→ 把第一步拖进「重复」→ 改参数保存 → 子步骤消失。
    /// 另一个顺序（重复在前、下标没变）以前会静默丢子步骤，也一起守着。
    /// </summary>
    private static void BlockDropWhileDrawerSection()
    {
        // ① 用户报的顺序：先有一步，再加「重复」，抽屉停在「重复」上时把前一步拖进去。
        var program = new ActionProgram { Name = "块体拖动" };
        var editor = new ActionEditorWindow("冒烟", new ActionDto { Name = "块体拖动", Program = program });
        editor.Show();
        editor.UpdateLayout();

        var live = (ActionProgram?)Field(editor, "_program");
        Check(live != null, "块体拖动：动作建出来了");
        if (live == null) { editor.Close(); return; }

        Call(editor, "AddStep", "flow.delay");
        editor.UpdateLayout();
        Call(editor, "CloseDrawer");

        Call(editor, "AddStep", "flow.repeat");
        editor.UpdateLayout();
        PumpFor(editor, 160);
        Check(live.Steps.Count == 2 && live.Steps[1].Unit == "flow.repeat", "重复步骤先落位");
        Check(Field(editor, "_frame") != null, "加完重复步骤抽屉自动打开");

        Step repeat = live.Steps[1];
        StepRow? delayRow = RowsOf(editor).FirstOrDefault(r => r.Step?.Unit == "flow.delay");
        Check(delayRow != null, "找到要拖的等待步骤");
        Call(editor, "MoveStepsTo", new List<StepRow> { delayRow! }, repeat.Body, 0);
        editor.UpdateLayout();
        Check(repeat.Body.Count == 1 && repeat.Body[0].Unit == "flow.delay", "等待步骤拖进重复的块体");

        var host = (ContentControl?)Field(editor, "DrawerHost");
        var form = host?.Content as StepFormView;
        Check(form != null, "抽屉里还是重复步骤的表单");
        if (form != null) Call(form, "Ok_Click", form, new RoutedEventArgs());
        editor.UpdateLayout();

        Step? savedRepeat = live.Steps.FirstOrDefault(s => s.Unit == "flow.repeat");
        Check(savedRepeat != null && savedRepeat.Body.Count == 1 && savedRepeat.Body[0].Unit == "flow.delay",
            $"保存重复参数后块体里的步骤还在（实际 {savedRepeat?.Body.Count} 步）");
        Check(RowsOf(editor).Any(r => r.Step?.Unit == "flow.delay"), "列表里还能看到块体里的那一步");
        editor.GetType().GetField("_saved", Any)?.SetValue(editor, true);
        editor.Close();

        // ② 重复在前、拖来的步骤在后：保存时下标看着还是对的，旧实现会把表单里那份空块体写回去。
        var program2 = new ActionProgram { Name = "块体拖动2" };
        var editor2 = new ActionEditorWindow("冒烟", new ActionDto { Name = "块体拖动2", Program = program2 });
        editor2.Show();
        editor2.UpdateLayout();
        var live2 = (ActionProgram?)Field(editor2, "_program");

        Call(editor2, "AddStep", "flow.repeat");
        editor2.UpdateLayout();
        PumpFor(editor2, 160);
        Step repeat2 = live2!.Steps[0];
        Call(editor2, "AddStepAt", "flow.delay", live2.Steps, live2.Steps.Count, false);
        editor2.UpdateLayout();
        Check(live2.Steps.Count == 2 && Field(editor2, "_frame") != null,
            "重复在前：另加的步骤不换抽屉");

        StepRow? delayRow2 = RowsOf(editor2).FirstOrDefault(r => r.Step?.Unit == "flow.delay");
        Call(editor2, "MoveStepsTo", new List<StepRow> { delayRow2! }, repeat2.Body, 0);
        editor2.UpdateLayout();

        var host2 = (ContentControl?)Field(editor2, "DrawerHost");
        var form2 = host2?.Content as StepFormView;
        Check(form2 != null, "重复在前：抽屉还停在重复上");
        if (form2 != null) Call(form2, "Ok_Click", form2, new RoutedEventArgs());
        editor2.UpdateLayout();

        Step? savedRepeat2 = live2.Steps.FirstOrDefault(s => s.Unit == "flow.repeat");
        Check(savedRepeat2 != null && savedRepeat2.Body.Count == 1 && savedRepeat2.Body[0].Unit == "flow.delay",
            $"重复在前：保存后块体里的步骤也还在（实际 {savedRepeat2?.Body.Count} 步）");
        editor2.GetType().GetField("_saved", Any)?.SetValue(editor2, true);
        editor2.Close();
    }

    /// <summary>参数抽屉里的条件组：改完保存要写回步骤（不是只改表单里的副本）。</summary>
    private static void DrawerConditionSection()
    {
        var program = new ActionProgram { Name = "条件抽屉" };
        var chain = new Step { Unit = "flow.if" };
        chain.When.Rows.Add(ConditionRow.Of(StepArg.FromVar("x"), "equals", StepArg.FromText("a")));
        chain.Then.Add(new Step { Unit = "flow.delay", In = { ["ms"] = StepArg.FromNumber(10) } });
        program.Steps.Add(chain);

        var editor = new ActionEditorWindow("冒烟", new ActionDto { Name = "条件抽屉", Program = program });
        editor.Show();
        editor.UpdateLayout();

        // 编辑器自己复制了一份动作（_program），抽屉里的步骤是那一份
        var live = (ActionProgram?)Field(editor, "_program");
        Check(live?.Steps.Count == 1, "编辑器里有这一步");
        if (live == null) { editor.Close(); return; }

        Call(editor, "OpenRootEdit", live.Steps[0], live.Steps, 0, false);
        editor.UpdateLayout();

        var host = (ContentControl?)Field(editor, "DrawerHost");
        var form = host?.Content as StepFormView;
        Check(form != null, "抽屉里放的是参数表单");
        Check(Prop(form!, "HasEdits") is false, "打开条件表单不算改动");
        SavePng(editor, "condition-drawer.png");

        var leftField = form == null ? null : FindAll<ValueField>(form).FirstOrDefault(f => f.Spec?.Key == "left");
        var rightField = form == null ? null : FindAll<ValueField>(form).FirstOrDefault(f => f.Spec?.Key == "right");
        Check(leftField?.ActualWidth >= 190, $"左值不再被挤成几个字符宽（实际 {leftField?.ActualWidth:F0}）");
        Check(rightField?.ActualWidth >= 380, $"右值独占一行（实际 {rightField?.ActualWidth:F0}）");
        if (rightField != null)
        {
            Check(Grid.GetRow(rightField) == 1 && Grid.GetColumnSpan(rightField) == 3,
                "右值在条件行的第二行、横跨整行");
        }
        var view = form == null ? null : FindFirst<ConditionSetView>(form);
        Check(view != null, "「如果」的参数抽屉里有条件编辑器");

        if (view != null)
        {
            var matchBox = (ComboBox?)view.FindName("MatchBox");
            if (matchBox != null) matchBox.SelectedIndex = 1;

            var add = (Button?)view.FindName("AddButton");
            add?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            var rowsHost = (Panel?)view.FindName("RowsHost");
            if (rowsHost?.Children.Count == 2 && rowsHost.Children[1] is Grid added)
            {
                if (added.Children[0] is ValueField left) left.Value = StepArg.FromVar("y");
            }
        }

        editor.UpdateLayout();
        if (form != null) Call(form, "Ok_Click", form, new RoutedEventArgs());
        editor.UpdateLayout();

        Check(live.Steps[0].When.Rows.Count == 2,
            $"保存后两行条件写回步骤（实际 {live.Steps[0].When.Rows.Count}）");
        Check(live.Steps[0].When.Match == ConditionMatch.any, "组合方式写回步骤");
        Check(host?.Content is StepFormView, "保存后抽屉不关（条件也照样能接着改）");
        Check(Prop(form!, "HasEdits") is false, "条件保存后不再算未保存改动");

        editor.GetType().GetField("_saved", Any)?.SetValue(editor, true);
        editor.Close();
    }

    /// <summary>
    /// 条件组（<see cref="ConditionSetView"/>）：一支「如果」可以是多行条件 + 全部/任一满足，
    /// 一元判断不显示右值，空白行保存时丢掉。
    /// </summary>
    private static void ConditionFormSection()
    {
        var set = new ConditionSet();
        set.Rows.Add(ConditionRow.Of(StepArg.FromVar("x"), "greaterOrEqual", StepArg.FromNumber(1)));
        set.Rows.Add(ConditionRow.Of(StepArg.FromVar("x"), "lessOrEqual", StepArg.FromNumber(10)));

        var step = new Step { Unit = "flow.if" };
        step.When.CopyFrom(set);

        var dialog = new StepEditorDialog(step);
        dialog.Show();
        dialog.UpdateLayout();

        var view = FindFirst<ConditionSetView>(dialog);
        Check(view != null, "条件组编辑器建得出来");
        if (view == null)
        {
            dialog.Close();
            return;
        }

        SavePng(dialog, "condition-editor.png");

        var rowsHost = (Panel?)view.FindName("RowsHost");
        var matchHost = (FrameworkElement?)view.FindName("MatchHost");
        var matchBox = (ComboBox?)view.FindName("MatchBox");
        Check(rowsHost?.Children.Count == 2, $"两行条件（实际 {rowsHost?.Children.Count}）");
        Check(matchHost?.Visibility == Visibility.Visible, "两行以上才显示组合方式");
        Check(matchBox?.SelectedIndex == 0, "默认「全部满足」");

        // 每行 = 左值 / 比较方式 / 右值 / 取反 / 删除
        var fields = FindAll<ValueField>(dialog);
        Check(fields.Count == 4, $"两行共四个值字段（实际 {fields.Count}）");
        Check(fields.All(f => f.Value.Kind != StepArgKind.variable
                             || f.Value.VariablePath == "x"), "左值 / 右值读回不串值");

        // 第一行改成「为真」：右值收起
        var firstRow = (Grid?)rowsHost!.Children[0];
        var opBox = (ComboBox?)firstRow?.Children[1];
        Check(opBox != null, "每行有比较方式下拉");
        if (opBox != null)
        {
            string options = string.Join(",", opBox.Items.OfType<ComboBoxItem>().Select(item => item.Tag as string));
            Check(options == "equals,notEquals,contains,notContains,startsWith,endsWith,regex,isEmpty,isNotEmpty,greater,less,greaterOrEqual,lessOrEqual,isTrue,isFalse",
                $"比较方式下拉共 15 项（实际 {options}）");
            Check(!opBox.Items.OfType<ComboBoxItem>().Any(item =>
                    item.Tag is "found" or "notFound" or "active" or "notActive"),
                "比较方式下拉不出现已取消单设的 found / active 键");
            foreach (object item in opBox.Items)
            {
                if (item is ComboBoxItem { Tag: "isTrue" }) opBox.SelectedItem = item;
            }
        }

        dialog.UpdateLayout();
        var firstRight = (ValueField?)firstRow?.Children[2];
        Check(firstRight?.Visibility == Visibility.Collapsed, "一元判断不显示右值");

        // 组合方式切到「任一满足」+ 再加一行
        if (matchBox != null) matchBox.SelectedIndex = 1;
        var addButton = (Button?)view.FindName("AddButton");
        addButton?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        dialog.UpdateLayout();
        Check(rowsHost.Children.Count == 3, "「＋ 再加一个条件」真的加了一行");

        // 新加的一行填上左值（不填就是空行，保存时会被丢掉）
        var thirdRow = (Grid?)rowsHost.Children[2];
        var thirdLeft = (ValueField?)thirdRow?.Children[0];
        if (thirdLeft != null) thirdLeft.Value = StepArg.FromVar("y");

        var output = new ConditionSet();
        view.Sync(output);
        Check(output.Match == ConditionMatch.any, "组合方式写回条件组");
        Check(output.Rows.Count == 3, "三行都写回");
        Check(output.Rows[0].Right == null, "一元判断不写右值");
        Check(output.Rows[1].Right is { } r && Math.Abs(r.Literal.AsNumber() - 10) < 0.001,
            "第二行的右值保留");

        // 空行（没填左值 / 右值）保存时丢掉
        if (thirdLeft != null) thirdLeft.Value = StepArg.FromText("");
        output.Rows.Clear();
        view.Sync(output);
        Check(output.Rows.Count == 2, "完全没填的行保存时丢掉");

        dialog.Close();
    }

    /// <summary>
    /// 「只是双击看一眼」不算改动：抽屉开着、表单一个字没动，关闭编辑器不该问「要不要保存」。
    /// 反过来，改了步骤选项（这里用「备注」）要算改动。
    /// </summary>
    private static void DirtySection()
    {
        var program = new ActionProgram { Name = "脏检查冒烟" };
        program.Steps.Add(new Step { Unit = "flow.delay", In = { ["ms"] = StepArg.FromNumber(100) } });

        var editor = new ActionEditorWindow("冒烟", new ActionDto { Name = "脏检查", Program = program });
        editor.Show();
        editor.UpdateLayout();

        var live = (ActionProgram?)Field(editor, "_program");
        Check(live?.Steps.Count == 1, "编辑器里就这一步");
        if (live == null)
        {
            editor.Close();
            return;
        }

        Call(editor, "OpenRootEdit", live.Steps[0], live.Steps, 0, false);
        editor.UpdateLayout();

        var host = (ContentControl?)Field(editor, "DrawerHost");
        var form = host?.Content as StepFormView;
        Check(form != null, "抽屉里有表单");
        Check(Prop(form!, "HasEdits") is false, "刚打开表单不算改动");
        Check(CallResult(editor, "IsDirty") is false, "抽屉开着看一眼不算未保存改动");

        var note = (TextBox?)Field(form!, "NoteBox");
        Check(note != null, "表单里有备注框");
        Check(note != null && note.AcceptsReturn && note.TextWrapping == TextWrapping.Wrap,
            "备注框是多行文本（Enter 换行，Ctrl+Enter 保存）");
        if (note != null) note.Text = "看一眼顺便改一个字";
        editor.UpdateLayout();

        Check(Prop(form!, "HasEdits") is true, "改备注算改动");
        Check(CallResult(editor, "IsDirty") is true, "有改动时 IsDirty 为真");

        editor.GetType().GetField("_saved", Any)?.SetValue(editor, true);
        editor.Close();
    }

    /// <summary>
    /// 「否则如果」：编辑器里每一支是**一行标记**（双击改条件）+ 缩进在它下面的子步骤；
    /// 只改条件的那扇框（<c>conditionOnly</c>）不该出现输出与失败策略 / 延迟这些步骤选项。
    /// </summary>
    private static void ElifSection()
    {
        var program = new ActionProgram { Name = "否则如果冒烟" };

        Step chain = new() { Unit = "flow.if" };
        chain.When.Rows.Add(ConditionRow.Of(StepArg.FromVar("x"), "equals", StepArg.FromText("a")));
        chain.Then.Add(Step.Of("flow.set").WithText("name", "flag").WithText("value", "A"));

        var elif = new Branch();
        elif.When.Rows.Add(ConditionRow.Of(StepArg.FromVar("x"), "equals", StepArg.FromText("b")));
        elif.Steps.Add(Step.Of("flow.set").WithText("name", "flag").WithText("value", "B"));
        chain.Elif.Add(elif);

        chain.Else.Add(Step.Of("flow.set").WithText("name", "flag").WithText("value", "C"));
        program.Steps.Add(chain);

        var editor = new ActionEditorWindow("冒烟", new ActionDto { Name = "否则如果冒烟", Program = program });
        editor.Show();
        editor.UpdateLayout();
        Call(editor, "ReloadRows", (object?)null, true);
        editor.UpdateLayout();

        var list = (ListBox?)Field(editor, "StepList");
        Check(list != null, "编辑器有步骤列表");
        List<StepRow> rows = list?.Items.Cast<StepRow>().ToList() ?? new();
        Check(rows.Count == 7,
            $"如果 + 3 步 + 3 行标记（实际 {rows.Count} 行：{string.Join(" | ", rows.Select(r => r.MarkerText.Length > 0 ? r.MarkerText : r.Title))}）");

        StepRow? marker = rows.FirstOrDefault(r => r.IsMarker && r.Branch != null);
        Check(marker != null, "「否则如果」是一行标记（不是普通步骤）");
        Check(marker?.MarkerText.Contains("否则如果", StringComparison.Ordinal) == true,
            $"标记行写着「否则如果」（实际「{marker?.MarkerText}」）");
        Check(marker?.MarkerText.Contains("b", StringComparison.Ordinal) == true,
            "标记行带着这一支自己的条件");
        Check(ReferenceEquals(marker?.BranchOwner, (Field(editor, "_program") as ActionProgram)?.Steps[0]),
            "标记行认得出自己属于哪个「如果」");

        StepRow? child = rows.FirstOrDefault(r =>
            r.Step != null && r.Step.In.TryGetValue("value", out StepArg? v) && v.Literal.AsText() == "B");
        Check(child != null, "这一支的子步骤也列出来了");
        Check(child?.Depth == 1, $"子步骤缩进在标记下面（实际深度 {child?.Depth}）");
        Check(rows.Any(r => r.IsMarker && r.MarkerText == "结束如果"), "链尾还有「结束如果」");

        // 左侧步号 = 全动作扁平号（标记行不占号）：如果 1 / 满足时 2 / 否则如果 3 / 否则 4。
        Check(rows[0].Number == "1", $"「如果」是第 1 步（实际 {rows[0].Number}）");
        Check(rows[1].Number == "2", $"满足时里的步骤是第 2 步（实际 {rows[1].Number}）");
        Check(child?.Number == "3", $"否则如果里的步骤是第 3 步（实际 {child?.Number}）");
        StepRow? elseChild = rows.FirstOrDefault(r =>
            r.Step != null && r.Step.In.TryGetValue("value", out StepArg? v) && v.Literal.AsText() == "C");
        Check(elseChild?.Number == "4", $"否则里的步骤是第 4 步（实际 {elseChild?.Number}）");

        Check(rows[0].CanAddElif && rows[0].AddElifVisibility == Visibility.Visible,
            "「如果」行有行内「＋」入口（不用记右键菜单）");
        Check(!rows[1].CanAddElif && rows[1].AddElifVisibility == Visibility.Collapsed,
            "普通步骤没有「＋」入口");
        Check(list != null && FindAll<Button>(list).Any(b =>
                (b.ToolTip as string)?.Contains("否则如果", StringComparison.Ordinal) == true),
            "「＋」按钮真的在列表里，悬停写明是「否则如果」");

        Call(editor, "CollapseAll");
        editor.UpdateLayout();
        List<StepRow> folded = list?.Items.Cast<StepRow>().ToList() ?? new();
        Check(folded.Count == 1 && folded[0].IsCollapsed, "折叠后只剩一行（子步骤与整条分支链都收起来）");
        Check(folded[0].Segments.Any(s => s.Text.Contains("已折叠", StringComparison.Ordinal)),
            "折叠后行内仍看得见「已折叠 N 步」");
        Check((Field(editor, "StepCountText") as TextBlock)?.Text == "4 步",
            "折叠不影响步数统计（如果 + 3 支各 1 步）");

        // 只改条件：没有输入 / 输出 / 失败策略 / 延迟 / 重试这些步骤选项
        var draft = new Step { Unit = "flow.if" };
        draft.When.Rows.Add(ConditionRow.Of(StepArg.FromVar("x"), "equals", StepArg.FromText("b")));

        var dialog = new StepEditorDialog(draft, conditionOnly: true);
        dialog.Show();
        dialog.UpdateLayout();

        var form = FindFirst<StepFormView>(dialog);
        Check(form != null, "条件框里放的是参数表单");
        Check((Field(form!, "OutputSection") as FrameworkElement)?.Visibility == Visibility.Collapsed,
            "条件框不显示输出");
        Check((Field(form!, "OptionSection") as FrameworkElement)?.Visibility == Visibility.Collapsed,
            "条件框不显示失败策略 / 延迟 / 重试");
        Check(FindAll<ValueField>(dialog).Count >= 2 && FindAll<ComboBox>(dialog).Any(),
            "条件的左值 / 比较方式 / 右值都在");

        dialog.Close();

        editor.GetType()
            .GetField("_saved", Any)?.SetValue(editor, true);   // 关窗不再问「要不要保存」
        editor.Close();
    }

    /// <summary>
    /// 步骤行的视觉语义：注释 / 块头 / 普通步骤 / 标记行分别是什么行模型，
    /// 富文本片段有没有真的进模板（不是只算出来没绑上）。
    /// </summary>
    private static void StepRowVisualSection()
    {
        var program = new ActionProgram { Name = "步骤外观" };

        var comment = Step.Of("flow.comment").WithText("text", "整理今天的报表截图，发到群里");

        var branch = Step.Of("flow.if");
        branch.When.Rows.Add(ConditionRow.Of(
            StepArg.FromText("前台窗口"), "contains", StepArg.FromText("Excel")));
        var shot = Step.Of("screen").WithText("operation", "capture").WithText("mode", "screen").Output("file", "shot");
        shot.Note = "这一张要给客户看";
        branch.Then.Add(shot);
        branch.Else.Add(Step.Of("ui.toast").WithText("text", "Excel 没开"));

        var repeat = Step.Of("flow.repeat").With("count", StepArg.FromNumber(3));
        repeat.Body.Add(Step.Of("ui.toast").WithText("text", "完成"));

        var inner = Step.Of("flow.if");
        inner.When.Rows.Add(ConditionRow.Of(StepArg.FromVar("ok"), "isTrue", StepArg.FromText("")));
        inner.Then.Add(Step.Of("ui.toast").WithText("text", "截图已发送"));
        repeat.Body.Add(inner);
        repeat.Body.Add(Step.Of("flow.break"));

        var parallel = Step.Of("flow.parallel");
        var parallelBranch = new ParallelBranch { Name = "抓取" };
        parallelBranch.Steps.Add(Step.Of("ui.toast").WithText("text", "并行完成"));
        parallel.Branches.Add(parallelBranch);

        var longText = Step.Of("ui.toast")
            .WithText("text", "这是一段很长的提示，用来验证内容超过一行时会自然换行，而不是被截断");
        longText.Note = "第一行备注：先给客户看\n第二行补充：多行会压成一行用 · 连接，超出行宽再省略";

        // 控制行（行首 ↳）：和普通步骤的行首槽同宽，文字起点一致。
        var stop = Step.Of("flow.stop");

        program.Steps.Add(comment);
        program.Steps.Add(branch);
        program.Steps.Add(repeat);
        program.Steps.Add(parallel);
        program.Steps.Add(longText);
        program.Steps.Add(stop);

        var editor = new ActionEditorWindow("冒烟", new ActionDto { Name = "步骤外观", Program = program });
        editor.Show();
        editor.UpdateLayout();
        Call(editor, "ReloadRows", (object?)null, true);
        editor.UpdateLayout();

        var list = (ListBox?)Field(editor, "StepList");
        List<StepRow> rows = list?.Items.Cast<StepRow>().ToList() ?? new();
        Check(rows.Count == 21,
            $"注释 + 如果块 + 循环（含嵌套如果 / 跳出）+ 并行块 + 长文本 + 停止（实际 {rows.Count} 行）");
        if (rows.Count != 21) { editor.Close(); return; }

        // 注释：单色斜体正文，行首 // 由模板画；行首槽不画装饰。
        Check(rows[0].IsComment, "第一条是注释行");
        Check(rows[0].Segments.Count == 1 && rows[0].Segments[0].Tone == StepTone.Comment,
            "注释行只有正文、用注释语气");
        Check(rows[0].Segments[0].Text.Contains("报表截图", StringComparison.Ordinal),
            "注释正文进到行内容里");
        Check(list != null && FindAll<TextBlock>(list).Any(t => t.Text == "//" && t.IsVisible),
            "注释的 // 画在行首槽里");

        // 如果块：条件色 + 淡底；顶层不缩进，子步骤一层 20px。
        StepRow outerIf = rows[1];
        Check(outerIf.IsBlock && outerIf.FlowKind == FlowKind.condition, "「如果」是条件块");
        Check(outerIf.Segments[0].Tone == StepTone.Keyword && outerIf.Segments[0].Text == "如果",
            "「如果」用流程关键字语气");
        Check(outerIf.Rails.Count == 0 && outerIf.IndentWidth == 0, "顶层块头不缩进");
        Check(outerIf.RowTintBrush != Brushes.Transparent, "条件块头有淡色底");
        Check(RailColor(outerIf.FlowBrush) == Color.FromRgb(0xB4, 0x53, 0x09), "条件关键字是琥珀色");

        StepRow? shotRow = rows.FirstOrDefault(r => r.Step?.Unit == "screen");
        Check(shotRow != null, "截图步骤在列表里");
        Check(shotRow?.Rails.Count == 1 && shotRow.IndentWidth == 20,
            $"子步骤缩进一层 20px（实际 {shotRow?.IndentWidth}）");
        Check(shotRow?.Output == "shot", "输出变量保留在行尾");
        Check(shotRow?.NoteText == "这一张要给客户看", $"备注展开成一行文本（实际「{shotRow?.NoteText}」）");
        Check(shotRow?.NoteVisibility == Visibility.Visible, "有备注时备注行可见");
        Check(shotRow?.NoteTip == "这一张要给客户看", "备注悬停给原文");
        Check(shotRow?.Chips.Any(c => c.Text == "备注") != true, "备注不再占 chip（改成行内一行）");
        Check(shotRow?.Chips.Any(c => c.Text == "跳过") != true, "没勾跳过就不出跳过 chip");

        // 多行备注压成一行；截图留给肉眼确认排版（「备注：」在正文下一行）。
        StepRow? noteRow = rows.LastOrDefault(r => r.Step?.Unit == "ui.toast" && r.Depth == 0);
        Check(noteRow?.NoteText == "第一行备注：先给客户看 · 第二行补充：多行会压成一行用 · 连接，超出行宽再省略",
            $"多行备注压成一行（实际「{noteRow?.NoteText}」）");
        SavePng(editor, "step-note.png");

        // 循环块：青绿；嵌套如果的第二层 40px。
        StepRow loop = rows.First(r => r.IsBlock && r.FlowKind == FlowKind.loop);
        Check(loop.Rails.Count == 0 && loop.IndentWidth == 0, "循环块在顶层");
        Check(RailColor(loop.FlowBrush) == Color.FromRgb(0x0F, 0x76, 0x6E), "循环关键字是青绿色");

        StepRow innerIf = rows.First(r => r.IsBlock && r.Depth == 1 && r.FlowKind == FlowKind.condition);
        Check(innerIf.Rails.Count == 1 && innerIf.IndentWidth == 20,
            $"嵌套如果缩进一层（实际 {innerIf.IndentWidth}）");
        Check(RailColor(innerIf.Rails[0]) == Color.FromRgb(0x8F, 0xCF, 0xC4),
            "嵌套块的外层导轨是循环的青绿");

        StepRow? innerToast = rows.FirstOrDefault(r => r.Depth == 2 && r.Step?.Unit == "ui.toast");
        Check(innerToast != null && innerToast.IndentWidth == 40,
            $"第二层嵌套缩进 40（实际 {innerToast?.IndentWidth}）");
        Check(innerToast?.Rails.Count == 2
              && RailColor(innerToast.Rails[0]) == Color.FromRgb(0x8F, 0xCF, 0xC4)
              && RailColor(innerToast.Rails[1]) == Color.FromRgb(0xE7, 0xB9, 0x8B),
            "两层导轨颜色从外到内叠起来");

        // 流程控制的一行：↳ + 蓝灰关键字，没有块。
        StepRow breakRow = rows.First(r => r.Step?.Unit == "flow.break");
        Check(breakRow.IsFlowControl, "跳出循环是流程控制行");
        Check(!breakRow.IsBlock, "控制行没有块");
        Check(breakRow.LeadGlyphVisibility == Visibility.Visible, "控制行首是 ↳");
        Check(RailColor(breakRow.FlowBrush) == Color.FromRgb(0x47, 0x55, 0x69), "控制关键字是蓝灰色");

        // 并行块：紫色；分支标记的竖条/连接符用同色。
        StepRow parallelRow = rows.First(r => r.IsBlock && r.FlowKind == FlowKind.parallel);
        Check(RailColor(parallelRow.FlowBrush) == Color.FromRgb(0x6D, 0x28, 0xD9), "并行关键字是紫色");
        Check(parallelRow.RowTintBrush != Brushes.Transparent, "并行块头有淡色底");

        StepRow branchMarker = rows.First(r => r.IsMarker && r.MarkerText.StartsWith("分支", StringComparison.Ordinal));
        Check(branchMarker.MarkerConnected && !branchMarker.MarkerClosing, "分支标记：竖线往下接这一支");
        Check(RailColor(branchMarker.MarkerConnectorBrush) == Color.FromRgb(0xC4, 0xB5, 0xFD),
            "分支连接符用并行的浅紫");
        Check(branchMarker.MarkerSegments[0].Tone == StepTone.MarkerStrong,
            "分支标记的主语用正文半粗");

        // 标记行：否则用 ├，结束用 └；连接符颜色是这一块的颜色，文字是次要色。
        StepRow otherwise = rows.First(r => r.IsMarker && r.MarkerText == "否则");
        Check(otherwise.MarkerConnected && !otherwise.MarkerClosing, "「否则」：竖线往下接假分支");
        Check(otherwise.MarkerSegments[0].Tone == StepTone.MarkerStrong, "「否则」用正文半粗");

        StepRow endIf = rows.First(r => r.IsMarker && r.MarkerText == "结束如果");
        Check(endIf.MarkerConnected && endIf.MarkerClosing, "「结束如果」：竖线到这一行收尾");
        Check(endIf.MarkerSegments[0].Tone == StepTone.Marker, "结束标记用次要色");
        Check(RailColor(endIf.MarkerConnectorBrush) == Color.FromRgb(0xE7, 0xB9, 0x8B),
            "结束标记的连接符用条件的浅琥珀");

        // 空分支占位只是提示：不画连接符，横向也不占连接符那一列。
        StepRow emptyBranch = rows.First(r => r.IsMarker && r.MarkerText.StartsWith("假分支为空", StringComparison.Ordinal));
        Check(emptyBranch.IsPlaceholder && !emptyBranch.MarkerConnected,
            "空分支占位不画连接符");
        Check(emptyBranch.MarkerConnectorVisibility == Visibility.Collapsed,
            "占位行的连接符列收起");

        // 模板真的画了：富文本有 Inlines、嵌套行有导轨。
        List<StepLineText> lines = FindAll<StepLineText>(editor);
        Check(lines.Count >= 20, $"每个可见行都有富文本控件（实际 {lines.Count} 个）");
        Check(lines.Any(t => t.Inlines.Count > 1),
            "行内容按语气拆成了多个 Run（不是一条纯文本）");
        List<StepRails> rails = FindAll<StepRails>(editor);
        Check(rails.Count >= 5, $"嵌套行画了树形导轨（实际 {rails.Count} 个）");
        Check(rails.Any(r => r.Rails?.Count >= 2), "第二层嵌套有两根祖先导轨");

        SavePng(editor, "step-rows.png");

        // 行首对齐（结构断言）：普通步骤 / 块头 / 控制行 / 否则 / 结束 / 空分支占位 / 块后的顶层步骤，
        // 文字起点必须是同一条竖线；层级只由导轨的 20px 缩进表达。步号两格定宽 + 右对齐，
        // 有没有折叠箭头、几位数都不该动右缘。
        if (list != null)
        {
            // 21 行比默认视口高：拉高窗口让每一行都实化，才量得到全部起点。
            editor.Height = 980;
            Pump(editor);
            editor.UpdateLayout();

            var textStarts = new List<(string Label, int Depth, double X)>();
            var numberRights = new List<(string Number, double Right, double Size)>();
            for (int i = 0; i < list.Items.Count; i++)
            {
                if (list.ItemContainerGenerator.ContainerFromIndex(i) is not ListBoxItem item) continue;
                if (item.Content is not StepRow row) continue;

                StepLineText? body = FindAll<StepLineText>(item).FirstOrDefault(t => t.IsVisible);
                if (body != null)
                    textStarts.Add((row.IsMarker ? row.MarkerText : row.Title, row.Depth,
                        body.TransformToAncestor(list).Transform(new Point(0, 0)).X));

                TextBlock? number = row.Number.Length == 0
                    ? null
                    : FindAll<TextBlock>(item).FirstOrDefault(t =>
                        t.Text == row.Number
                        && t.FontFamily.Source.Contains("Consolas", StringComparison.OrdinalIgnoreCase));
                if (number != null)
                    numberRights.Add((row.Number,
                        number.TransformToAncestor(list).Transform(new Point(0, 0)).X + number.ActualWidth,
                        number.FontSize));
            }

            Check(textStarts.Count >= 21, $"所有行都量到了文字起点（实际 {textStarts.Count}）");
            double top = textStarts.First(s => s.Depth == 0).X;
            var off = textStarts.Where(s => s.Depth == 0 && Math.Abs(s.X - top) > 0.01).ToList();
            Check(off.Count == 0,
                $"顶层文字起点一致（{top:F0}；偏的：{string.Join(" / ", off.Select(o => $"{o.Label} {o.X:F1}"))}）");
            Check(textStarts.Where(s => s.Depth == 1).All(s => Math.Abs(s.X - top - 20) < 0.01),
                "子步骤只比顶层多一层 20px");
            var misaligned = textStarts
                .Where(s => Math.Abs(s.X - (top + s.Depth * 20)) > 0.01)
                .ToList();
            Check(misaligned.Count == 0,
                $"每行文字起点 = 顶层 + 20×深度（偏的：{string.Join(" / ", misaligned.Select(o => $"{o.Label} d{o.Depth} {o.X:F1}"))}）");
            Check(numberRights.Select(n => Math.Round(n.Right, 1)).Distinct().Count() == 1,
                $"步号右缘一致（{string.Join(" / ", numberRights.Select(n => $"{n.Number}:{n.Right:F1}"))}）");
            Check(numberRights.All(n => n.Size == 13), "步号字号 13（原来 10）");
            Check(!FindAll<Border>(list).Any(b => b.Width == 4 && b.Height == 4 && b.IsVisible),
                "行首不再画装饰圆点");

            SavePng2x(list, "smoke-step-list.png");
        }

        // 选中态人工看一眼：浅主色底 + 最左侧 2px 主色条 + 行内按钮显形。
        if (list != null)
        {
            list.SelectedIndex = 2;
            editor.UpdateLayout();
            SavePng(editor, "step-rows-selected.png");
        }

        editor.GetType().GetField("_saved", Any)?.SetValue(editor, true);
        editor.Close();
    }

    /// <summary>取一个画刷的 ARGB 颜色（自测里比对流程色用）。</summary>
    private static Color RailColor(Brush brush) =>
        brush is SolidColorBrush solid ? solid.Color : Colors.Transparent;

    /// <summary>
    /// 「调用子动作」的跳转：行内 ↗ / 右键打开；跳到动作内子动作，能一键回到调用处。
    /// </summary>
    private static void SubActionJumpSection()
    {
        var program = new ActionProgram { Name = "跳转子动作" };
        var sub = new SubActionDef { Id = "demo", Name = "演示子动作" };
        sub.Steps.Add(Step.Of("ui.toast").WithText("text", "子动作里"));
        program.SubActions.Add(sub);

        var caller = Step.Of("sub.run").WithText("subAction", "demo");
        program.Steps.Add(caller);
        program.Steps.Add(Step.Of("ui.toast").WithText("text", "调用之后"));

        var editor = new ActionEditorWindow("冒烟", new ActionDto { Name = "跳转", Program = program });
        editor.Show();
        editor.UpdateLayout();

        // 编辑器拿的是动作的副本：断言跟着副本走，别拿外面那份的引用比。
        var live = (ActionProgram?)Field(editor, "_program");
        Check(live is { SubActions.Count: 1 }, "编辑器里有这个动作内子动作");
        if (live == null) { editor.Close(); return; }
        SubActionDef liveSub = live.SubActions[0];

        StepRow? callRow = RowsOf(editor).FirstOrDefault(r => r.Step?.Unit == "sub.run");
        Check(callRow?.CanJumpSubAction == true, "调用子动作行有跳转入口");
        Check(callRow?.SubActionJumpTip.Contains("演示子动作", StringComparison.Ordinal) == true,
            "提示带上子动作名");
        Check(FindAll<Button>(editor).Any(b => (b.Content as string) == "↗"),
            "行内 ↗ 按钮画出来了");
        if (callRow?.Step == null) { editor.Close(); return; }
        Step call = callRow.Step;

        var menu = (ContextMenu?)CallResult(editor, "BuildStepMenu", callRow);
        Check(menu?.Items.OfType<MenuItem>().Any(i => (i.Header as string) == "打开子动作") == true,
            "右键菜单有「打开子动作」");

        SavePng(editor, "subaction-jump-caller.png");

        Call(editor, "JumpToSubAction", call);
        Pump(editor);   // 换目标的两栏重建排在下一帧
        editor.UpdateLayout();

        Check(ReferenceEquals(Field(editor, "_subDef"), liveSub), "跳到了动作内子动作");
        Check(((ListBox?)Field(editor, "TargetNav"))?.SelectedIndex == 1, "左栏切到「子动作」页");
        Check(((Button?)Field(editor, "JumpBackButton"))?.Visibility == Visibility.Visible,
            "出现「返回调用处」");
        Check(((TextBlock?)Field(editor, "StepsHeader"))?.Text.Contains("子动作", StringComparison.Ordinal) == true,
            "中间栏标题是子动作");
        Check(((TextBlock?)Field(editor, "StepsHeader"))?.Text.Contains("正在打开", StringComparison.Ordinal) == false,
            "子动作的两栏已经建好");
        Check(RowsOf(editor).Any(r => r.Step?.Unit == "ui.toast"), "中间栏换成子动作自己的步骤");

        SavePng(editor, "subaction-jump.png");

        Call(editor, "JumpBack");
        editor.UpdateLayout();

        Check(Field(editor, "_subDef") == null, "回到动作");
        Check(((ListBox?)Field(editor, "TargetNav"))?.SelectedIndex == 0, "左栏切回「动作单元」");
        Check(((Button?)Field(editor, "JumpBackButton"))?.Visibility == Visibility.Collapsed,
            "返回按钮收起");
        StepRow? back = ((ListBox?)Field(editor, "StepList"))?.SelectedItem as StepRow;
        Check(back != null && ReferenceEquals(back.Step, call),
            "回到调用处时选中发起跳转的那一步");

        editor.GetType().GetField("_saved", Any)?.SetValue(editor, true);
        editor.Close();
    }


    /// <summary>
    /// 左栏导航：动作单元 / 子动作 / 公共子动作。切到子动作时中间栏要换成那条子动作的步骤，
    /// 改完切回动作要写回 SubActions（不能把动作的步骤顶掉）。
    /// </summary>
    private static void TargetNavSection()
    {
        var program = new ActionProgram { Name = "导航动作" };
        program.Steps.Add(new Step { Unit = "flow.delay", In = { ["ms"] = StepArg.FromNumber(100) } });

        var local = new SubActionDef { Id = "sub-nav001", Name = "本地子动作" };
        local.Variables.Add(new VariableDef
        {
            Key = "x", Type = ValueKind.text, Direction = VariableDirection.local,
        });
        local.Steps.Add(new Step { Unit = "ui.toast", In = { ["text"] = StepArg.FromText("hi") } });
        program.SubActions.Add(local);

        var editor = new ActionEditorWindow("冒烟", new ActionDto { Name = "导航动作", Program = program });
        editor.Show();
        editor.UpdateLayout();

        var nav = (ListBox?)Field(editor, "TargetNav");
        var subs = (ListBox?)Field(editor, "SubActionList");
        var steps = (ListBox?)Field(editor, "StepList");
        var header = (TextBlock?)Field(editor, "StepsHeader");
        var nameBox = (TextBox?)Field(editor, "NameBox");

        Check(nav != null && subs != null && steps != null && header != null && nameBox != null,
            "导航控件都在");
        if (nav == null || subs == null || steps == null || header == null || nameBox == null)
        {
            editor.Close();
            return;
        }

        // 三个导航与工具箱行都不是链接：指针保持箭头；工具箱行必须用专用悬停样式（浅块不靠 Tag）
        Pump(editor);
        editor.UpdateLayout();
        var navItem = (ListBoxItem?)nav.ItemContainerGenerator.ContainerFromIndex(0);
        Check(navItem != null && navItem.Cursor == System.Windows.Input.Cursors.Arrow,
            "三个导航悬停时指针保持箭头");
        var toolbox = (StackPanel?)Field(editor, "Toolbox");
        object rowStyle = editor.FindResource("ToolboxRowButton");
        List<Button> toolboxRows = toolbox == null ? new List<Button>() : ToolboxRowButtons(toolbox, rowStyle);
        Check(toolboxRows.Count > 0 && toolboxRows.All(b => b.Cursor == System.Windows.Input.Cursors.Arrow),
            "工具箱模块/例外行用 ToolboxRowButton、指针保持箭头");
        object arrowStyle = editor.FindResource("ToolboxExpandButton");
        Button? toolboxArrow = toolboxRows.Select(b => ToolboxArrowOf(b, arrowStyle)).FirstOrDefault(a => a != null);
        Check(toolboxArrow != null && toolboxArrow.Cursor == System.Windows.Input.Cursors.Arrow,
            "工具箱模块行展开箭头用 ToolboxExpandButton、指针保持箭头");

        nav.SelectedIndex = 1;
        editor.UpdateLayout();

        Check(subs.Items.Count == 1, $"子动作页列出 1 条（实际 {subs.Items.Count}）");
        Check(nameBox.Text == "导航动作", $"只切列表不换编辑目标（实际「{nameBox.Text}」）");

        subs.SelectedIndex = 0;
        Pump(editor);
        editor.UpdateLayout();
        Check(header.Text.Contains("子动作"), $"中间栏标题带子动作（实际「{header.Text}」）");
        Check(nameBox.Text == "本地子动作", $"点击后名称框切到子动作（实际「{nameBox.Text}」）");
        Check(subs.SelectedIndex == 0, "点击子动作后该行保持选中");
        Check(steps.Items.Count == local.Steps.Count, "中间栏是子动作的步骤");

        // 调用名（= id）要能看、能选中、能一键复制；调用子动作时 subAction 填的就是它。
        var codeHint = (TextBox?)Field(editor, "CodeHint");
        Check(codeHint != null && codeHint.IsReadOnly, "调用名是可选中的只读文本");
        Check((codeHint?.Tag as string) == local.Id, $"调用名 Tag 是子动作 id（实际「{codeHint?.Tag}」）");
        var copyHint = (Button?)Field(editor, "CopyCodeHintButton");
        Check(copyHint != null, "调用名旁边有复制按钮");
        if (copyHint != null)
        {
            copyHint.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(editor);
            Check(Clipboard.GetText() == local.Id, "复制按钮把调用名放进剪贴板");
        }

        SavePng(editor, "target-nav.png");

        nameBox.Text = "本地子动作（改）";
        editor.UpdateLayout();
        Check(subs.SelectedIndex == 0, "编辑名称时子动作仍保持选中");

        // 左栏那一行要跟手改，不能等切目标 / 保存后重建。
        object? subRow = subs.Items.Count > 0 ? subs.Items[0] : null;
        string? subRowName = subRow?.GetType().GetProperty("Name")?.GetValue(subRow) as string;
        Check(subRowName == "本地子动作（改）",
            $"左栏子动作名称实时更新（实际「{subRowName}」）");
        nav.SelectedIndex = 0;
        Pump(editor);
        editor.UpdateLayout();

        Check(header.Text == "步骤", $"切回动作标题复原（实际「{header.Text}」）");
        Check(nameBox.Text == "导航动作", $"名称框切回动作（实际「{nameBox.Text}」）");

        var live = (ActionProgram?)Field(editor, "_program");
        Check(live != null && live.Steps.Count == 1 && live.Steps[0].Unit == "flow.delay",
            "动作的步骤没有被子动作顶掉");
        Check(live != null && live.SubActions.Count == 1 && live.SubActions[0].Name == "本地子动作（改）",
            $"子动作的改动写回了 SubActions（实际「{live?.SubActions.FirstOrDefault()?.Name}」）");

        // 在本页新建动作内子动作：列表 + 模型 + 自动生成的 id 都要对。
        nav.SelectedIndex = 1;
        editor.UpdateLayout();
        var newSub = (Button?)Field(editor, "SubNewButton");
        Check(newSub != null, "新建按钮在左栏");
        var action = (ActionProgram?)Field(editor, "_actionProgram");
        int beforeLocal = action?.SubActions.Count ?? 0;
        Call(editor, "NewSub_Click", newSub, new RoutedEventArgs());
        editor.UpdateLayout();
        Check(action != null && action.SubActions.Count == beforeLocal + 1,
            $"新建动作内子动作进模型（实际 {action?.SubActions.Count}）");
        Check(subs.Items.Count == beforeLocal + 1, "新建动作内子动作进列表");
        Check(action != null && action.SubActions[^1].Id.StartsWith("sub-", StringComparison.Ordinal),
            $"自动生成动作内 id（实际「{action?.SubActions[^1].Id}」）");
        Check(nameBox.Text == "新子动作", $"新建后直接编辑（实际「{nameBox.Text}」）");

        // 切回动作后，新建动作内子动作仍在动作的撤销栈里。
        nav.SelectedIndex = 0;
        editor.UpdateLayout();
        Call(editor, "Undo");
        editor.UpdateLayout();
        Check(action != null && action.SubActions.Count == beforeLocal,
            $"撤销新建动作内子动作（实际 {action?.SubActions.Count}）");

        nav.SelectedIndex = 2;
        editor.UpdateLayout();
        Check(PumpUntil(editor, () => Field(editor, "_globalLoaded") is true),
            "公共子动作库读完了（后台线程）");
        int global = SubActionStore.LoadAll().Count;
        Check(subs.Items.Count == global, $"公共子动作页列出 {global} 条（实际 {subs.Items.Count}）");

        // 新建公共子动作只在内存里排队，不落盘；关窗时 _saved 跳过保存。
        var newGlobal = (Button?)Field(editor, "SubNewButton");
        int beforeGlobal = subs.Items.Count;
        newGlobal?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        editor.UpdateLayout();
        Check(subs.Items.Count == beforeGlobal + 1, "新建公共子动作进列表");
        Check(SubActionStore.LoadAll().Count == global, "新建公共子动作尚未落盘");

        var globalDef = (SubActionDef?)Field(editor, "_subDef");
        string? globalId = globalDef?.Id;
        string globalFile = Path.Combine(SubActionStore.DirectoryPath, (globalId ?? "") + ".json");
        Check(globalId != null && !File.Exists(globalFile), "公共子动作文件确实还没写");
        try
        {
            Check(CallResult(editor, "SaveGlobalSubs") is true, "按确定写回公共子动作");
            Check(File.Exists(globalFile), "公共子动作文件已落盘");
        }
        finally
        {
            if (globalId != null) SubActionStore.Delete(globalId);
            SubActionStore.Invalidate();
        }

        editor.GetType()
            .GetField("_saved", Any)?.SetValue(editor, true);   // 关窗不再问「要不要保存」
        editor.Close();
    }

    /// <summary>
    /// 变量表「清理无引用」：只删没有步骤读写的声明，空行与有引用的变量留下；整批进一次撤销。
    /// </summary>
    private static void VariableCleanupSection()
    {
        var program = new ActionProgram { Name = "清理变量" };
        program.Variables.Add(new VariableDef { Key = "used", Type = ValueKind.text });
        program.Variables.Add(new VariableDef { Key = "junk", Type = ValueKind.text });
        program.Steps.Add(new Step
        {
            Unit = "ui.toast",
            In = { ["text"] = StepArg.FromText("${used}") },
        });

        var editor = new ActionEditorWindow("冒烟", new ActionDto { Name = "清理变量", Program = program });
        editor.Show();
        editor.UpdateLayout();

        var rows = (StackPanel?)Field(editor, "VariableRows");
        var clean = (Button?)Field(editor, "CleanVariablesButton");
        Check(rows?.Children.Count == 2, $"变量表初始两行（实际 {rows?.Children.Count}）");
        Check(clean?.Content?.ToString()?.Contains("（1）") == true,
            $"按钮标出 1 个无引用（实际「{clean?.Content}」）");

        object? unused = editor.GetType().GetMethod("FindUnusedVariables", Any)?.Invoke(editor, null);
        editor.GetType().GetMethod("RemoveUnusedVariables", Any)?.Invoke(editor, new[] { unused });
        Call(editor, "SyncCurrentTarget");
        editor.UpdateLayout();

        Check(rows?.Children.Count == 1, $"清理后只剩 used（实际 {rows?.Children.Count}）");
        Check(clean?.IsEnabled == false, "没有无引用时清理按钮置灰");

        var live = (ActionProgram?)Field(editor, "_program");
        Check(live != null && live.Variables.Count == 1 && live.Variables[0].Key == "used",
            $"模型里的 junk 也删掉了（实际 {string.Join(",", live?.Variables.Select(v => v.Key) ?? [])}）");

        editor.GetType().GetField("_saved", Any)?.SetValue(editor, true);
        editor.Close();
    }

    /// <summary>
    /// 变量页写法说明：默认收起的可展开区（不是悬停 ToolTip，也不默认占右栏高度）。
    /// 展开后写清列表下标 / 对象成员 / 嵌套 / .count / .length / 整串引用保留类型，
    /// 以及列表 / 对象默认值格式（JSON 示例）；键盘 Enter / 空格也能展开与收起。
    /// </summary>
    private static void VariableHelpSection()
    {
        var program = new ActionProgram { Name = "变量写法提示" };
        program.Variables.Add(new VariableDef { Key = "items", Type = ValueKind.list });
        program.Variables.Add(new VariableDef { Key = "obj", Type = ValueKind.@object });

        var editor = new ActionEditorWindow("冒烟", new ActionDto { Name = "变量写法提示", Program = program });
        editor.Width = 1100;
        editor.Height = 720;
        editor.Show();
        editor.UpdateLayout();
        PumpFor(editor, 80);

        var page = (ScrollViewer?)Field(editor, "VariablesPage");
        var card = (FrameworkElement?)Field(editor, "VariableHelpCard");
        var expander = card as Expander;
        var hint = (TextBlock?)Field(editor, "VariableHelpToggleHint");
        var syntax = (TextBlock?)Field(editor, "VariableSyntaxHint");
        var defaults = (TextBlock?)Field(editor, "VariableDefaultHint");
        Check(page != null && expander != null && hint != null && syntax != null && defaults != null,
            "变量页有可折叠的写法说明区");
        if (expander == null || hint == null || syntax == null || defaults == null) return;

        Check(expander.IsExpanded == false, "写法说明默认收起");
        Check(card!.Visibility == Visibility.Visible && card.IsVisible, "写法说明标题可见（不是只藏在悬停提示里）");
        Check(System.Windows.Automation.AutomationProperties.GetName(expander) == "变量用法与默认值格式",
            "折叠标题写明是变量用法与默认值格式");
        Check(hint.Text == "展开", $"默认收起时提示「展开」（实际「{hint.Text}」）");
        Check(!syntax.IsVisible && !defaults.IsVisible, "默认收起时说明内容不可见");
        Check(syntax.ActualHeight <= 0.5 && defaults.ActualHeight <= 0.5,
            $"默认收起时说明内容不占高度（引用 {syntax.ActualHeight:F1} / 默认值 {defaults.ActualHeight:F1}）");
        double collapsedHeight = card.ActualHeight;
        Check(collapsedHeight > 0 && collapsedHeight < 56,
            $"默认收起时只占一行标题高度（实际 {collapsedHeight:F1}）");
        double collapsedScrollHeight = page!.ScrollableHeight;

        // 展开：完整文案可见、自动换行、关键字齐全、不撑破 360 右栏。
        expander.IsExpanded = true;
        editor.UpdateLayout();
        PumpFor(editor, 80);
        Check(hint.Text == "收起", $"展开后提示「收起」（实际「{hint.Text}」）");
        Check(syntax.IsVisible && syntax.TextWrapping == TextWrapping.Wrap,
            "展开后引用写法可见且自动换行");
        foreach (string key in new[]
                 {
                     "${list[0]}", "从 0 开始", "${obj.name}", "${list[0].name}", "${obj.items[1]}",
                     ".count", ".length", "整串", "保留列表 / 对象类型", "拼成字符串",
                 })
            Check(syntax.Text.Contains(key, StringComparison.Ordinal), $"引用写法包含「{key}」");
        Check(defaults.IsVisible && defaults.TextWrapping == TextWrapping.Wrap,
            "展开后默认值格式说明可见且自动换行");
        foreach (string key in new[]
                 {
                     "每行一项或逗号分隔", "JSON 数组", "[\"a,b\", 1]",
                     "JSON 对象", "{\"name\": \"张三\", \"age\": 18}", "设置变量",
                 })
            Check(defaults.Text.Contains(key, StringComparison.Ordinal), $"默认值格式说明包含「{key}」");
        Check(card.ActualWidth <= page.ActualWidth + 1 && page.ScrollableWidth <= 1,
            $"写法说明不撑破右栏 360 宽度（卡片 {card.ActualWidth:F0} / 变量页 {page.ActualWidth:F0}，" +
            $"横向可滚 {page.ScrollableWidth:F0}）");
        Check(syntax.ActualHeight > 0 && defaults.ActualHeight > 0,
            "展开后说明内容实际占据高度");
        SavePng(editor, "variables-help.png");

        // 再收起：内容重新不占高度，提示回到「展开」。
        expander.IsExpanded = false;
        editor.UpdateLayout();
        PumpFor(editor, 60);
        Check(hint.Text == "展开", "再次收起后提示回到「展开」");
        Check(!syntax.IsVisible && !defaults.IsVisible, "再次收起后说明内容不可见");
        Check(Math.Abs(card.ActualHeight - collapsedHeight) <= 1.5,
            $"再次收起后恢复标题行高度（{card.ActualHeight:F1} / {collapsedHeight:F1}）");
        Check(page.ScrollableHeight <= collapsedScrollHeight + 1,
            $"收起后不留下空白占位（可滚高度 {page.ScrollableHeight:F0} / {collapsedScrollHeight:F0}）");

        // 键盘操作：聚焦折叠头后按空格 / Enter 也能切换。
        var source = PresentationSource.FromVisual(expander);
        Check(source != null, "折叠头已接入呈现源");
        if (source != null)
        {
            expander.Focus();
            expander.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Space)
            {
                RoutedEvent = Keyboard.PreviewKeyDownEvent,
            });
            editor.UpdateLayout();
            Check(expander.IsExpanded, "按空格展开写法说明");
            expander.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Enter)
            {
                RoutedEvent = Keyboard.PreviewKeyDownEvent,
            });
            editor.UpdateLayout();
            Check(!expander.IsExpanded, "按 Enter 收起写法说明");
        }

        editor.GetType().GetField("_saved", Any)?.SetValue(editor, true);
        editor.Close();

        var subEditor = ActionEditorWindow.ForSubAction("冒烟", new SubActionDef { Name = "子动作写法" });
        subEditor.Width = 1000;
        subEditor.Height = 640;
        subEditor.Show();
        subEditor.UpdateLayout();
        var subExpander = (Expander?)Field(subEditor, "VariableHelpCard");
        var subSyntax = (TextBlock?)Field(subEditor, "VariableSyntaxHint");
        var subDefaults = (TextBlock?)Field(subEditor, "VariableDefaultHint");
        Check(subExpander?.IsExpanded == false, "子动作编辑器的写法说明同样默认收起");
        if (subExpander != null)
        {
            subExpander.IsExpanded = true;
            subEditor.UpdateLayout();
            PumpFor(subEditor, 60);
        }
        Check(subSyntax?.IsVisible == true && subSyntax.Text.Contains("${list[0]}", StringComparison.Ordinal)
              && subDefaults?.IsVisible == true && subDefaults.Text.Contains("JSON 对象", StringComparison.Ordinal),
            "子动作编辑器展开后同样显示写法说明");
        subEditor.GetType().GetField("_saved", Any)?.SetValue(subEditor, true);
        subEditor.Close();
    }

    /// <summary>
    /// 空格分隔符全链路：▾ 菜单选「空格」→ 抽屉保存写回步骤 → 编辑器提交 → JSON 往返 → 重开编辑器
    /// 仍是 " " → 校验通过 → 编辑器试运行与引擎正式运行都按空格拆分 / 拼接；查找 / 替换的首尾空格也不被裁掉。
    /// 文本处理与列表操作两条拆分 / 拼接都覆盖。
    /// </summary>
    private static void SeparatorWhitespaceSection()
    {
        var program = new ActionProgram { Name = "空格分隔符冒烟" };
        foreach (string key in new[] { "parts", "listParts" })
            program.Variables.Add(new VariableDef { Key = key, Type = ValueKind.list });
        foreach (string key in new[] { "joined", "listJoined", "replaced" })
            program.Variables.Add(new VariableDef { Key = key, Type = ValueKind.text });

        program.Steps.Add(Step.Of("text")
            .WithText("operation", "split").WithText("text", "a b c")
            .WithText("separator", ",").Output("list", "parts"));
        program.Steps.Add(Step.Of("text")
            .WithText("operation", "join").WithVar("list", "parts")
            .WithText("separator", ",").Output("text", "joined"));
        program.Steps.Add(Step.Of("data")
            .WithText("operation", "split").WithText("value", "x y z")
            .WithText("separator", ",").Output("list", "listParts"));
        program.Steps.Add(Step.Of("data")
            .WithText("operation", "join").WithVar("list", "listParts")
            .WithText("separator", ",").Output("text", "listJoined"));
        var replaceStep = Step.Of("text")
            .WithText("operation", "replace").WithText("text", "x a y")
            .WithText("find", "a").WithText("replace", "-").Output("text", "replaced");
        program.Steps.Add(replaceStep);

        var dto = new ActionDto { Name = "空格分隔符冒烟", Program = program };
        var editor = new ActionEditorWindow("冒烟", dto);
        editor.Width = 1180;
        editor.Height = 760;
        editor.Show();
        editor.UpdateLayout();
        PumpFor(editor, 80);

        var live = (ActionProgram?)Field(editor, "_program");
        Check(live != null && live.Steps.Count == 5, "编辑器载入 5 步");
        if (live == null)
        {
            editor.Close();
            return;
        }

        for (int i = 0; i < 4; i++)
        {
            Call(editor, "OpenRootEdit", live.Steps[i], live.Steps, i, false);
            editor.UpdateLayout();
            var form = (Field(editor, "DrawerHost") as ContentControl)?.Content as StepFormView;
            var field = form == null ? null : FindAll<ValueField>(form).FirstOrDefault(f => f.Spec?.Key == "separator");
            Check(form != null && field != null, $"第 {i + 1} 步抽屉里有分隔符字段");
            if (form == null || field == null) continue;

            bool picked = InvokeMenuLabel(field, "空格");
            Check(picked, $"第 {i + 1} 步分隔符 ▾ 菜单里点「空格」");
            editor.UpdateLayout();
            Check(field.LiteralText == " ", $"第 {i + 1} 步选「空格」后输入框是一个空格（实际「{field.LiteralText}」）");

            Call(form, "Ok_Click", form, new RoutedEventArgs());
            editor.UpdateLayout();
            Check(live.Steps[i].In.TryGetValue("separator", out StepArg? saved)
                  && saved.Kind == StepArgKind.literal
                  && saved.Literal.AsText() == " ",
                $"第 {i + 1} 步抽屉保存后分隔符原样是一个空格（实际「{saved?.Literal.AsText()}」）");
            Call(editor, "CloseDrawer");
            editor.UpdateLayout();
        }

        // 查找 / 替换里的首尾空格同样不裁掉：直接像用户打字一样写进输入框。
        Call(editor, "OpenRootEdit", live.Steps[4], live.Steps, 4, false);
        editor.UpdateLayout();
        var replaceForm = (Field(editor, "DrawerHost") as ContentControl)?.Content as StepFormView;
        var findField = replaceForm == null ? null : FindAll<ValueField>(replaceForm).FirstOrDefault(f => f.Spec?.Key == "find");
        var replaceField = replaceForm == null ? null : FindAll<ValueField>(replaceForm).FirstOrDefault(f => f.Spec?.Key == "replace");
        var findBox = findField == null ? null : Field(findField, "Box") as TextBox;
        var replaceBox = replaceField == null ? null : Field(replaceField, "Box") as TextBox;
        Check(findBox != null && replaceBox != null, "替换步骤有查找 / 替换为输入框");
        if (findBox != null && replaceBox != null)
        {
            findBox.Text = " a ";
            replaceBox.Text = " + ";
            editor.UpdateLayout();
            if (replaceForm != null) Call(replaceForm, "Ok_Click", replaceForm, new RoutedEventArgs());
            editor.UpdateLayout();
            Check(live.Steps[4].In.TryGetValue("find", out StepArg? savedFind)
                  && savedFind.Literal.AsText() == " a ",
                $"查找值首尾空格原样保存（实际「{savedFind?.Literal.AsText()}」）");
            Check(live.Steps[4].In.TryGetValue("replace", out StepArg? savedReplace)
                  && savedReplace.Literal.AsText() == " + ",
                $"替换值首尾空格原样保存（实际「{savedReplace?.Literal.AsText()}」）");
            Call(editor, "CloseDrawer");
            editor.UpdateLayout();
        }

        bool committed = (bool?)CallResult(editor, "Commit") == true;
        ActionDto? result = editor.Result;
        Check(committed && result?.Program != null, "编辑器提交保存成功");
        if (result?.Program == null)
        {
            editor.Close();
            return;
        }

        // 落盘 / 恢复走同一份 JSON：空格不能被序列化 / 反序列化裁掉。
        string json = System.Text.Json.JsonSerializer.Serialize(result);
        ActionDto? reloaded = System.Text.Json.JsonSerializer.Deserialize<ActionDto>(json);
        Check(reloaded?.Program != null && reloaded.Program.Steps.Count == 5, "JSON 往返后 5 步都在");
        if (reloaded?.Program == null)
        {
            editor.Close();
            return;
        }
        for (int i = 0; i < 4; i++)
        {
            Check(reloaded.Program.Steps[i].In.TryGetValue("separator", out StepArg? arg)
                  && arg.Literal.AsText() == " ",
                $"JSON 往返后第 {i + 1} 步分隔符仍是一个空格（实际「{arg?.Literal.AsText()}」）");
        }

        // 重开编辑器：五个空间的字段都回显原样。
        var reopened = new ActionEditorWindow("冒烟", reloaded);
        reopened.Width = 1180;
        reopened.Height = 760;
        reopened.Show();
        reopened.UpdateLayout();
        PumpFor(reopened, 80);
        var live2 = (ActionProgram?)Field(reopened, "_program");
        Check(live2 != null && live2.Steps.Count == 5, "重开编辑器载入步骤");
        for (int i = 0; i < 4; i++)
        {
            Call(reopened, "OpenRootEdit", live2!.Steps[i], live2.Steps, i, false);
            reopened.UpdateLayout();
            var form = (Field(reopened, "DrawerHost") as ContentControl)?.Content as StepFormView;
            var field = form == null ? null : FindAll<ValueField>(form).FirstOrDefault(f => f.Spec?.Key == "separator");
            Check(field?.LiteralText == " ", $"重开后第 {i + 1} 步分隔符输入框回显一个空格（实际「{field?.LiteralText}」）");
            Call(reopened, "CloseDrawer");
            reopened.UpdateLayout();
        }
        Call(reopened, "OpenRootEdit", live2!.Steps[4], live2.Steps, 4, false);
        reopened.UpdateLayout();
        var reopenedReplaceForm = (Field(reopened, "DrawerHost") as ContentControl)?.Content as StepFormView;
        var reopenedFind = reopenedReplaceForm == null ? null
            : FindAll<ValueField>(reopenedReplaceForm).FirstOrDefault(f => f.Spec?.Key == "find");
        var reopenedReplace = reopenedReplaceForm == null ? null
            : FindAll<ValueField>(reopenedReplaceForm).FirstOrDefault(f => f.Spec?.Key == "replace");
        Check(reopenedFind?.LiteralText == " a " && reopenedReplace?.LiteralText == " + ",
            "重开后查找 / 替换的首尾空格原样回显");
        Call(reopened, "CloseDrawer");
        reopened.UpdateLayout();

        // 校验：没有 error。
        object? validation = CallResult(reopened, "ValidateCurrent");
        bool validationOk = validation != null && Prop(validation, "Ok") is true;
        int validationErrors = validation == null ? -1 : Convert.ToInt32(Prop(validation, "Errors") ?? -1);
        Check(validationOk && validationErrors == 0,
            $"重开后静态校验通过（errors={validationErrors}）");

        // 编辑器试运行（与正式运行共用引擎）：按空格拆分 / 拼接，替换保留首尾空格。
        Call(reopened, "Run_Click", reopened, new RoutedEventArgs());
        bool ran = PumpUntil(reopened, () =>
        {
            if (Field(reopened, "_running") is not false) return false;
            var prev = Field(reopened, "_previousValues") as Dictionary<string, string>;
            return prev != null
                   && prev.TryGetValue("joined", out string? joined) && joined == "a b c"
                   && prev.TryGetValue("listJoined", out string? listJoined) && listJoined == "x y z"
                   && prev.TryGetValue("replaced", out string? replaced) && replaced == "x + y";
        }, 8000);
        var snapshot = Field(reopened, "_previousValues") as Dictionary<string, string>;
        Check(ran, "编辑器试运行完成并得到空格拆分 / 拼接结果（" +
                   $"joined={snapshot?.GetValueOrDefault("joined")} / listJoined={snapshot?.GetValueOrDefault("listJoined")} / " +
                   $"replaced={snapshot?.GetValueOrDefault("replaced")}）");
        string partsText = snapshot != null && snapshot.TryGetValue("parts", out string? p) ? p : "";
        Check(snapshot != null && partsText == "[a, b, c]",
            $"试运行拆分结果按空格拆成 3 项（实际「{partsText}」）");

        // 正式运行（ActionEngine 与宿主正式运行同一条执行路径）。
        var formal = new ActionProgram { Name = "空格分隔符正式运行" };
        foreach (var variable in reloaded.Program.Variables) formal.Variables.Add(variable.Clone());
        foreach (var step in reloaded.Program.Steps) formal.Steps.Add(step.Clone());
        ActionRunResult formalRun = new ActionEngine().Run(formal);
        Check(formalRun.Ok, "正式运行应成功：" + formalRun.Error);
        if (formalRun.Ok)
        {
            Check(formalRun.Variables["joined"].AsText() == "a b c", "正式运行：文本处理空格拼接");
            Check(formalRun.Variables["listJoined"].AsText() == "x y z", "正式运行：列表操作空格拼接");
            Check(formalRun.Variables["replaced"].AsText() == "x + y", "正式运行：查找 / 替换保留首尾空格");
            Check(formalRun.Variables["parts"].Items.Count == 3, "正式运行：文本处理按空格拆出 3 项");
            Check(formalRun.Variables["listParts"].Items.Count == 3, "正式运行：列表操作按空格拆出 3 项");
        }

        reopened.GetType().GetField("_saved", Any)?.SetValue(reopened, true);
        reopened.Close();
        editor.GetType().GetField("_saved", Any)?.SetValue(editor, true);
        editor.Close();
    }

    /// <summary>点 ▾「来源」弹层里标题为 <paramref name="label"/> 的条目（按真实菜单行找，不直接写字段）。</summary>
    private static bool InvokeMenuLabel(ValueField field, string label)
    {
        var source = (Button?)typeof(ValueField).GetField("SourceButton", Any)?.GetValue(field);
        var menu = (System.Windows.Controls.Primitives.Popup?)typeof(ValueField)
            .GetField("Menu", Any)?.GetValue(field);
        if (source == null || menu == null) return false;

        source.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Window.GetWindow(field)?.UpdateLayout();

        bool invoked = false;
        if (Field(field, "_rows") is System.Collections.IEnumerable rows)
        {
            foreach (object row in rows)
            {
                if (Prop(row, "Invoke") is not Action run) continue;
                string text = "";
                if (Prop(row, "Host") is Border { Child: Panel panel })
                {
                    var texts = panel.Children.OfType<TextBlock>().ToList();
                    if (texts.Count >= 2) text = texts[1].Text;
                }
                if (!string.Equals(text, label, StringComparison.Ordinal)) continue;
                menu.IsOpen = false;
                run();
                invoked = true;
                break;
            }
        }
        if (!invoked) menu.IsOpen = false;
        return invoked;
    }

    /// <summary>
    /// 长文本框：代码参数与普通多行参数都换成 SyntaxEditor；格式化只改空白，不改语义。
    /// </summary>
    private static void SyntaxEditorSection()
    {
        var program = new ActionProgram { Name = "长文本框冒烟" };
        var code = new Step { Unit = "script.csharp" };
        code.In["code"] = StepArg.FromText("if(true){return 1;}");
        program.Steps.Add(code);

        var text = new Step { Unit = "ui.toast" };
        text.In["text"] = StepArg.FromText("第一行\n第二行");
        program.Steps.Add(text);

        var json = new Step { Unit = "data" };
        json.In["operation"] = StepArg.FromText("json");
        json.In["text"] = StepArg.FromText("{\"a\":1,\"b\":[2,3]}");
        program.Steps.Add(json);

        var extract = new Step { Unit = "browser" };
        extract.In["operation"] = StepArg.FromText("extractList");
        extract.In["itemLocator"] = StepArg.FromText("css=.row");
        extract.In["fields"] = StepArg.FromText("{\"标题\":\".title\"}");
        program.Steps.Add(extract);

        var editor = new ActionEditorWindow("冒烟", new ActionDto { Name = "长文本框冒烟", Program = program });
        editor.Show();
        editor.UpdateLayout();

        Call(editor, "OpenRootEdit", code, program.Steps, 0, false);
        editor.UpdateLayout();
        SyntaxEditor? syntax = DrawerSyntax(editor);
        Check(syntax != null, "代码参数用 SyntaxEditor");
        Check(syntax?.SyntaxLanguage == CodeLanguage.csharp, "C# 参数按语言高亮");
        Check(syntax?.ShowLineNumbers == true, "代码参数显示行号");
        Check(syntax?.Format() == true, "框内格式化成功");
        Check(syntax?.Text.Contains("if (true)", StringComparison.Ordinal) == true,
            $"格式化补了空格（实际「{syntax?.Text}」）");
        SavePng(editor, "syntax-editor.png");

        Call(editor, "OpenRootEdit", text, program.Steps, 1, false);
        editor.UpdateLayout();
        SyntaxEditor? multiline = DrawerSyntax(editor);
        Check(multiline != null, "多行文本参数用 SyntaxEditor");
        Check(multiline?.SyntaxLanguage == CodeLanguage.text, "普通多行不着色");
        Check(multiline?.ShowLineNumbers == true, "纯文本多行也显示行号");
        Check(multiline?.Text == "第一行\n第二行", "多行文本原样载入");
        SavePng(editor, "multiline-value.png");

        Call(editor, "OpenRootEdit", json, program.Steps, 2, false);
        editor.UpdateLayout();
        SyntaxEditor? jsonEditor = DrawerSyntax(editor);
        Check(jsonEditor?.SyntaxLanguage == CodeLanguage.json, "JSON 参数按声明高亮");
        Check(jsonEditor?.Format() == true, "JSON 框内格式化成功");
        Check(jsonEditor?.Text.Contains("\"a\": 1", StringComparison.Ordinal) == true,
            $"JSON 格式化补空格（实际「{jsonEditor?.Text}」）");

        Call(editor, "OpenRootEdit", extract, program.Steps, 3, false);
        editor.UpdateLayout();
        SyntaxEditor? extractFields = DrawerSyntax(editor);
        Check(extractFields?.SyntaxLanguage == CodeLanguage.json,
            "browser#extractList 的 fields 按 JSON 高亮");

        editor.GetType()
            .GetField("_saved", Any)?.SetValue(editor, true);
        editor.Close();
    }

    private static SyntaxEditor? DrawerSyntax(ActionEditorWindow editor)
    {
        if (Field(editor, "DrawerHost") is not ContentControl { Content: DependencyObject root }) return null;
        var editors = FindAll<SyntaxEditor>(root);
        return editors.FirstOrDefault(item => item.IsVisible) ?? editors.FirstOrDefault();
    }

    /// <summary>
    /// 嵌入式长文本框统一最大高度（<see cref="LongTextInput.MaxHeight"/>）：长内容到上限后框内滚动，
    /// 短内容仍按内容紧凑显示；步骤备注 / 动作说明 / 变量默认值同口径。
    /// </summary>
    private static void LongTextHeightSection()
    {
        string longText = string.Join("\n", Enumerable.Range(1, 120)
            .Select(i => $"第 {i} 行：这是一段很长的多行文本"));
        string longCode = string.Join("\n", Enumerable.Range(1, 120)
            .Select(i => $"Console.WriteLine(\"line {i}\");"));
        string longXaml = "<Window xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\">\n"
            + string.Join("\n", Enumerable.Range(1, 120).Select(i => $"  <!-- {i} -->"))
            + "\n</Window>";

        var program = new ActionProgram { Name = "长文本框高度" };
        var multiline = new Step { Unit = "ui.toast", In = { ["text"] = StepArg.FromText(longText) } };
        var code = new Step { Unit = "script.csharp", In = { ["code"] = StepArg.FromText(longCode) } };
        var xaml = new Step { Unit = "ui.xaml", In = { ["xaml"] = StepArg.FromText(longXaml) } };
        var shortStep = new Step { Unit = "ui.toast", In = { ["text"] = StepArg.FromText("一行") } };
        program.Steps.Add(multiline);
        program.Steps.Add(code);
        program.Steps.Add(xaml);
        program.Steps.Add(shortStep);
        program.Variables.Add(new VariableDef
        {
            Key = "items",
            Type = ValueKind.list,
            Default = Value.FromList(new[] { Value.FromText("a"), Value.FromText("b") }),
        });
        program.Variables.Add(new VariableDef { Key = "plain", Type = ValueKind.text, Default = Value.FromText("x") });

        var editor = new ActionEditorWindow("冒烟", new ActionDto { Name = "长文本框高度", Program = program });
        editor.Show();
        editor.UpdateLayout();

        Call(editor, "OpenRootEdit", multiline, program.Steps, 0, false);
        editor.UpdateLayout();
        SyntaxEditor? longEditor = DrawerSyntax(editor);
        Check(longEditor != null, "长多行参数找到 SyntaxEditor");
        if (longEditor != null)
        {
            Check(Math.Abs(longEditor.MaxHeight - LongTextInput.MaxHeight) < 0.01,
                $"多行 SyntaxEditor 上限统一为 {LongTextInput.MaxHeight}（实际 {longEditor.MaxHeight:F0}）");
            Check(longEditor.ActualHeight <= LongTextInput.MaxHeight + 1,
                $"多行参数再长也不超过上限（实际 {longEditor.ActualHeight:F0}）");
            Check(longEditor.ActualHeight >= LongTextInput.MaxHeight - 2,
                $"长内容撑到上限而不是被压扁（实际 {longEditor.ActualHeight:F0}）");

            object? inner = Prop(longEditor, "Editor");
            var scroll = inner == null ? null : Prop(inner, "ScrollViewer") as ScrollViewer;
            Check(scroll != null && scroll.ScrollableHeight > 0,
                $"长内容在框内可滚（ScrollableHeight={scroll?.ScrollableHeight:F0}）");
            longEditor.ScrollToEnd();
            editor.UpdateLayout();
            double offset = inner == null ? 0 : Convert.ToDouble(Prop(inner, "VerticalOffset") ?? 0.0);
            Check(offset > 0, $"滚到末尾后内部滚动偏移 > 0（实际 {offset:F0}）");
        }

        var form = (Field(editor, "DrawerHost") as ContentControl)?.Content as StepFormView;
        var noteBox = form == null ? null : Field(form, "NoteBox") as TextBox;
        Check(noteBox != null && Math.Abs(noteBox.MaxHeight - LongTextInput.MaxHeight) < 0.01,
            $"步骤备注上限统一（实际 {noteBox?.MaxHeight:F0}）");
        var descBox = Field(editor, "DescriptionBox") as TextBox;
        Check(descBox != null && Math.Abs(descBox.MaxHeight - LongTextInput.MaxHeight) < 0.01,
            $"动作说明上限统一（实际 {descBox?.MaxHeight:F0}）");

        var varRows = Field(editor, "VariableRows") as Panel;
        var boxes = varRows == null ? new List<TextBox>() : FindAll<TextBox>(varRows);
        TextBox? listDefault = boxes.FirstOrDefault(box => box.AcceptsReturn);
        TextBox? plainDefault = boxes.FirstOrDefault(box =>
            !box.AcceptsReturn && box.ToolTip?.ToString()?.StartsWith("留空 = 空文本", StringComparison.Ordinal) == true);
        Check(listDefault != null && Math.Abs(listDefault.MaxHeight - LongTextInput.MaxHeight) < 0.01,
            $"列表变量默认值上限统一（实际 {listDefault?.MaxHeight:F0}）");
        Check(plainDefault != null && double.IsPositiveInfinity(plainDefault.MaxHeight),
            "单行变量默认值不设高度上限");

        Call(editor, "OpenRootEdit", shortStep, program.Steps, 3, false);
        editor.UpdateLayout();
        SyntaxEditor? shortEditor = DrawerSyntax(editor);
        object? shortInner = shortEditor == null ? null : Prop(shortEditor, "Editor");
        int shortLines = shortInner == null ? 0 : Convert.ToInt32(Prop(shortInner, "LineCount") ?? 0);
        Check(shortEditor != null && shortEditor.ActualHeight < LongTextInput.MaxHeight - 1,
            $"短内容仍按内容紧凑显示（实际 {shortEditor?.ActualHeight:F0} < {LongTextInput.MaxHeight:F0}；{shortLines} 行）");

        Call(editor, "OpenRootEdit", code, program.Steps, 1, false);
        editor.UpdateLayout();
        SyntaxEditor? codeEditor = DrawerSyntax(editor);
        Check(codeEditor != null && Math.Abs(codeEditor.MaxHeight - LongTextInput.MaxHeight) < 0.01,
            "代码参数 SyntaxEditor 同样套统一上限");
        Check(codeEditor != null && codeEditor.ActualHeight <= LongTextInput.MaxHeight + 1,
            $"长代码超过上限后在框内滚动（实际 {codeEditor?.ActualHeight:F0}）");

        Call(editor, "OpenRootEdit", xaml, program.Steps, 2, false);
        editor.UpdateLayout();
        SyntaxEditor? xamlEditor = DrawerSyntax(editor);
        Check(xamlEditor != null && Math.Abs(xamlEditor.MaxHeight - LongTextInput.MaxHeight) < 0.01,
            "XAML 参数 SyntaxEditor 同样套统一上限");
        Check(xamlEditor != null && xamlEditor.ActualHeight <= LongTextInput.MaxHeight + 1,
            $"长 XAML 不超过上限（实际 {xamlEditor?.ActualHeight:F0}）");

        SavePng(editor, "long-text-capped.png");
        editor.GetType().GetField("_saved", Any)?.SetValue(editor, true);
        editor.Close();
    }

    /// <summary>
    /// 参数抽屉：开一步、改完「保存」→ 写回原位但**右栏不关**（三栏面板不是弹窗），
    /// 主按钮短暂回执「✓ 已保存」，标题右侧常驻保存状态；收起抽屉才回变量页。
    /// </summary>
    private static void DrawerSection()
    {
        var program = new ActionProgram { Name = "抽屉冒烟" };
        program.Steps.Add(new Step { Unit = "flow.delay", In = { ["ms"] = StepArg.FromNumber(100) } });
        program.Steps.Add(new Step { Unit = "flow.delay", In = { ["ms"] = StepArg.FromNumber(200) } });

        var dto = new ActionDto { Name = "抽屉冒烟", Program = program };
        var editor = new ActionEditorWindow("冒烟", dto);
        editor.Show();
        editor.UpdateLayout();

        var live = (ActionProgram?)Field(editor, "_program");
        Check(live?.Steps.Count == 2, "编辑器里是两步");
        if (live == null) { editor.Close(); return; }

        Call(editor, "OpenRootEdit", live.Steps[0], live.Steps, 0, false);
        editor.UpdateLayout();

        var host = (ContentControl?)Field(editor, "DrawerHost");
        var right = (ColumnDefinition?)Field(editor, "RightColumn");
        var page = (FrameworkElement?)Field(editor, "ParamsPage");
        var form = host?.Content as StepFormView;
        Check(form != null, "抽屉里放的是 StepFormView");
        Check(right != null && Math.Abs(right.Width.Value - 440) < 0.5,
            $"抽屉打开时右栏 440（实际 {right?.Width.Value}）");
        Check(page?.Visibility == Visibility.Visible, "右栏切到「参数」页");

        var okButton = form == null ? null : (Button?)Field(form, "OkButton");
        var stateText = form == null ? null : (TextBlock?)Field(form, "SaveStateText");
        var stateBadge = form == null ? null : (FrameworkElement?)Field(form, "SaveStateBadge");
        Check((string?)okButton?.Content == "保存", "抽屉主按钮是「保存」（弹窗壳仍是「确定」）");
        Check(stateBadge?.Visibility == Visibility.Collapsed, "刚打开还没改：不挂状态徽标");

        // 像用户一样在输入框里打字（改 Value 不算，程序回填不标脏）。
        var msField = form == null ? null : FindAll<ValueField>(form).FirstOrDefault(f => f.Spec?.Key == "ms");
        var msBox = msField == null ? null : (TextBox?)Field(msField, "Box");
        if (msBox != null) msBox.Text = "150";
        editor.UpdateLayout();
        Check(Prop(form!, "HasEdits") is true, "改过参数：表单标脏");
        Check(stateBadge?.Visibility == Visibility.Visible && stateText?.Text == "● 未保存",
            "改过参数：标题右侧显示「● 未保存」");
        SavePng(editor, "drawer-unsaved.png");

        object? frame = Field(editor, "_frame");
        Check(frame != null, "抽屉里有正在编辑的那一步");
        if (form != null) Call(form, "Ok_Click", form, new RoutedEventArgs());
        editor.UpdateLayout();

        Check(live.Steps[0].In.TryGetValue("ms", out StepArg? savedMs) && savedMs.Literal.AsNumber() == 150,
            "保存写回步骤（150 毫秒）");
        Check(host?.Content is StepFormView && Field(editor, "_frame") != null, "保存后抽屉不关");
        Check(right != null && Math.Abs(right.Width.Value - 440) < 0.5,
            $"保存后右栏仍是 440（实际 {right?.Width.Value}）");
        Check(stateText?.Text == "✓ 已保存", "标题右侧变成「✓ 已保存」");
        Check((string?)okButton?.Content == "✓ 已保存", "按钮先给一次「✓ 已保存」回执");
        Check(Prop(form!, "HasEdits") is false, "保存后不再算未保存改动");
        SavePng(editor, "drawer-saved.png");

        // 回执 1.2 秒后回到「保存」，状态徽标留着。
        Check(PumpUntil(editor, () => (string?)okButton?.Content == "保存", 4000),
            "回执到点后按钮回到「保存」");
        Check(stateText?.Text == "✓ 已保存", "按钮回位后状态仍是「✓ 已保存」");

        // 再改一下：按钮立刻回「保存」，状态回「未保存」，不用等回执计时。
        if (msBox != null) msBox.Text = "160";
        editor.UpdateLayout();
        Check((string?)okButton?.Content == "保存" && stateText?.Text == "● 未保存",
            "再次改动：按钮与状态立刻回到未保存");

        Call(editor, "CloseDrawer");
        editor.UpdateLayout();
        Check(host?.Content == null, "收起抽屉才关");
        Check(right != null && Math.Abs(right.Width.Value - 360) < 0.5,
            $"收起后右栏回 360（实际 {right?.Width.Value}）");

        editor.GetType()
            .GetField("_saved", Any)?.SetValue(editor, true);   // 关窗不再问「要不要保存」
        editor.Close();
    }

    /// <summary>
    /// 鼠标拖动：新增「拖动到」之后两套参数不混着显示——目标坐标只在「拖动到」下出现，
    /// 位移只在「拖动 / 相对移动」下出现；「X 偏移」与目标坐标都挂着「屏幕拖动…」
    /// （按住拖一次就填好起点 + 位移 / 起点 + 目标，用户不用自己减坐标）。
    /// </summary>
    private static void MouseDragSection()
    {
        // ——— 拖动（按位移）：起点 + dx / dy ———
        Step drag = new() { Unit = "mouse" };
        drag.In["operation"] = StepArg.FromText("drag");

        var dialog = new StepEditorDialog(drag);
        dialog.Show();
        dialog.UpdateLayout();

        var form = FindFirst<StepFormView>(dialog);
        Check(form != null, "「拖动」的表单建出来了");
        if (form != null)
        {
            Check(RowVisible(form, "x") && RowVisible(form, "dx"), "「拖动」显示起点与位移");
            Check(!RowVisible(form, "toX"), "「拖动」不显示目标坐标");

            var dx = RowField(form, "dx");
            Check(dx != null, "X 偏移是值字段");
            if (dx != null)
                Check(MenuLabels(dx).Contains("屏幕拖动…"), "X 偏移的 ▾ 里能「屏幕拖动…」一次填好起点与位移");

            // 屏幕上拖一次 (100,100) → (250,180)：拖动填起点 + 位移
            Call(form, "ApplyPickedDrag", RowSpec(form, "dx"), 100, 100, 250, 180);
            Check(RowText(form, "x") == "100" && RowText(form, "y") == "100", "拖动：起点写进 X / Y");
            Check(RowText(form, "dx") == "150" && RowText(form, "dy") == "80", "拖动：位移由两个点算出来");
        }

        dialog.Close();

        // ——— 拖动到（目标坐标）：起点 + toX / toY ———
        Step dragTo = new() { Unit = "mouse" };
        dragTo.In["operation"] = StepArg.FromText("dragTo");

        var second = new StepEditorDialog(dragTo);
        second.Show();
        second.UpdateLayout();

        var form2 = FindFirst<StepFormView>(second);
        Check(form2 != null, "「拖动到」的表单建出来了");
        if (form2 != null)
        {
            Check(RowVisible(form2, "toX") && RowVisible(form2, "toY"), "「拖动到」显示目标坐标");
            Check(!RowVisible(form2, "dx"), "「拖动到」不显示位移");

            var toX = RowField(form2, "toX");
            Check(toX != null, "目标 X 是值字段");
            if (toX != null)
                Check(MenuLabels(toX).Contains("屏幕拖动…"), "目标坐标也能「屏幕拖动…」");

            // 同一个手势：拖动到填起点 + 目标，位移一格（默认 0）不被顺手改掉
            Call(form2, "ApplyPickedDrag", RowSpec(form2, "toX"), 60, 70, 400, 300);
            Check(RowText(form2, "x") == "60" && RowText(form2, "toX") == "400",
                "拖动到：起点与目标各就各位");
            Check(RowText(form2, "dx") == "0", "拖动到：不去碰位移那一格");
        }

        second.Close();
    }

    /// <summary>表单里某个参数行（按英文键找）；找不到返回 null。</summary>
    private static FrameworkElement? RowHost(StepFormView form, string key)
    {
        if (Field(form, "_rows") is not System.Collections.IEnumerable rows) return null;
        foreach (object row in rows)
        {
            if (Prop(row, "Spec") is not InputSpec spec) continue;
            if (!string.Equals(spec.Key, key, StringComparison.OrdinalIgnoreCase)) continue;
            return Prop(row, "Host") as FrameworkElement;
        }

        return null;
    }

    private static bool RowVisible(StepFormView form, string key)
        => RowHost(form, key)?.Visibility == Visibility.Visible;

    private static ValueField? RowField(StepFormView form, string key)
    {
        FrameworkElement? host = RowHost(form, key);
        return host as ValueField ?? (host == null ? null : FindFirst<ValueField>(host));
    }

    /// <summary>某个参数行现在填的文本（没有这一行 / 没有值字段时是空串）。</summary>
    private static string RowText(StepFormView form, string key)
        => RowField(form, key)?.LiteralText ?? "";

    /// <summary>某个参数行的声明（模拟「从这一格的 ▾ 里拖动取值」要用）。</summary>
    private static InputSpec? RowSpec(StepFormView form, string key)
    {
        if (Field(form, "_rows") is not System.Collections.IEnumerable rows) return null;
        foreach (object row in rows)
        {
            if (Prop(row, "Spec") is InputSpec spec &&
                string.Equals(spec.Key, key, StringComparison.OrdinalIgnoreCase))
                return spec;
        }

        return null;
    }

    /// <summary>参数的特殊值：▾ 里成组列出、当前值正好等于它时在状态行标出含义。</summary>
    private static void SpecialValuesSection()
    {
        var field = new ValueField
        {
            Spec = new InputSpec("timeoutMs", "最多等待毫秒", ValueKind.number, InputEditor.number,
                SpecialValues: new[]
                {
                    new SpecialValue("默认值", "0", "用单元默认值"),
                    new SpecialValue("一直等", "-1", "按停止热键结束"),
                }),
        };
        var window = new Window { Content = field, Width = 420, Height = 160 };
        window.Show();
        window.UpdateLayout();

        field.LiteralText = "0";
        var chip = (FrameworkElement?)field.FindName("SpecialChip");
        var chipText = (TextBlock?)field.FindName("SpecialChipText");
        Check(chip?.Visibility == Visibility.Visible && chipText?.Text == "默认值",
            "特殊值 0 标出「默认值」（实际 " + chipText?.Text + "）");

        field.LiteralText = "5000";
        Check(chip?.Visibility == Visibility.Collapsed, "普通值不显示特殊值标签");

        field.LiteralText = "-1";
        Check(chip?.Visibility == Visibility.Visible && chipText?.Text == "一直等",
            "特殊值 -1 标出「一直等」");

        var labels = MenuLabels(field);
        Check(labels.Contains("默认值") && labels.Contains("一直等"),
            "▾ 里有「特殊值」一组（实际 " + string.Join(" / ", labels) + "）");

        field.Value = StepArg.FromVar("t");
        Check(chip?.Visibility == Visibility.Collapsed, "绑定变量时不显示特殊值标签");

        window.Close();
    }

    /// <summary>script.csharp 的「线程」下拉：四个选项、中文标签、默认值都在。</summary>
    private static void ScriptThreadSection()
    {
        var dialog = new StepEditorDialog(new Step { Unit = "script.csharp" });
        dialog.Show();
        dialog.UpdateLayout();

        var combo = FindAll<ComboBox>(dialog).FirstOrDefault(c =>
            c.Items.OfType<ComboBoxItem>().Any(item => (item.Tag as string) == "mta"));
        Check(combo != null, "script.csharp 的「线程」下拉里有 mta");

        if (combo != null)
        {
            var tags = combo.Items.OfType<ComboBoxItem>().Select(item => item.Tag as string).ToList();
            Check(tags.SequenceEqual(new[] { "background", "mta", "sta", "ui" }),
                "thread 选项完整（实际 " + string.Join(" / ", tags) + "）");

            var labels = combo.Items.OfType<ComboBoxItem>().Select(item => item.Content as string).ToList();
            Check(labels.Any(label => label?.Contains("MTA", StringComparison.Ordinal) == true)
                  && labels.Any(label => label?.Contains("STA", StringComparison.Ordinal) == true)
                  && labels.Any(label => label?.Contains("UI", StringComparison.Ordinal) == true),
                "thread 中文标签齐全（实际 " + string.Join(" / ", labels) + "）");

            Check((combo.SelectedItem as ComboBoxItem)?.Tag as string == "background",
                "thread 默认选中 background（实际 " + ((combo.SelectedItem as ComboBoxItem)?.Tag as string) + "）");
        }

        dialog.Close();
    }

    /// <summary>打开值字段的「▾ 来源」、取回条目标题、再关掉（只读，不点任何条目）。</summary>
    private static List<string> MenuLabels(ValueField field)
    {
        var labels = new List<string>();
        var source = (Button?)typeof(ValueField).GetField("SourceButton", Any)?.GetValue(field);
        var menu = (System.Windows.Controls.Primitives.Popup?)typeof(ValueField)
            .GetField("Menu", Any)?.GetValue(field);
        var list = (Panel?)typeof(ValueField).GetField("MenuList", Any)?.GetValue(field);
        if (source == null || menu == null || list == null) return labels;

        source.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Window.GetWindow(field)?.UpdateLayout();
        labels = LabelsOf(list);
        menu.IsOpen = false;
        return labels;
    }

    private static object? Field(object target, string name) =>
        target.GetType().GetField(name, Any)?.GetValue(target);

    private static object? Prop(object target, string name) =>
        target.GetType().GetProperty(name, Any)?.GetValue(target);

    private static void Call(object target, string name, params object?[] args) =>
        target.GetType()
            .GetMethod(name, Any)?
            .Invoke(target, args);

    private static object? CallResult(object target, string name, params object?[] args) =>
        target.GetType()
            .GetMethod(name, Any)?
            .Invoke(target, args);

    /// <summary>当前步骤列表的行（反射拿 <c>StepList</c>）。</summary>
    private static List<StepRow> RowsOf(ActionEditorWindow editor) =>
        (Field(editor, "StepList") as ListBox)?.Items.Cast<StepRow>().ToList() ?? new();

    /// <summary>调静态方法（例如给测试造一份 <c>ActionRunResult</c>）。</summary>
    private static object? CallStatic(Type type, string name, params object?[] args) =>
        type.GetMethod(name, Any | System.Reflection.BindingFlags.Static)?
            .Invoke(null, args);

    /// <summary>把编辑器排到下一帧的活干完（切换目标的两栏重建）。</summary>
    private static void Pump(Window window) =>
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);

    /// <summary>等到条件成立：泵 Dispatcher，并给后台线程一点时间（首次读公共子动作库）。</summary>
    private static bool PumpUntil(Window window, Func<bool> condition, int timeoutMs = 5000)
    {
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < timeoutMs)
        {
            if (condition()) return true;
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Thread.Sleep(5);
        }

        return condition();
    }

    /// <summary>泵一段时间的 Dispatcher（动画 / 计时器要靠它推进）。</summary>
    private static void PumpFor(Window window, int ms)
    {
        var watch = Stopwatch.StartNew();
        do
        {
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Thread.Sleep(4);
        }
        while (watch.ElapsedMilliseconds < ms);
    }

    /// <summary>
    /// 左右栏收起 / 展开：16px 窄轨、把手箭头、抽屉宽度恢复、收起状态下打开抽屉自动展开。
    /// </summary>
    private static void PaneCollapseSection()
    {
        var program = new ActionProgram { Name = "栏位冒烟" };
        for (int i = 0; i < 4; i++)
            program.Steps.Add(new Step
            {
                Unit = "flow.delay",
                In = { ["ms"] = StepArg.FromNumber(100 + i) },
            });

        var editor = new ActionEditorWindow("冒烟", new ActionDto { Name = "栏位", Program = program });
        editor.Show();
        editor.UpdateLayout();

        var live = (ActionProgram?)Field(editor, "_program");
        var left = (ColumnDefinition?)Field(editor, "LeftColumn");
        var right = (ColumnDefinition?)Field(editor, "RightColumn");
        var leftHandle = (Button?)Field(editor, "LeftPaneHandle");
        var rightHandle = (Button?)Field(editor, "RightPaneHandle");
        var splitter = (FrameworkElement?)Field(editor, "RightSplitter");
        var leftBody = (FrameworkElement?)Field(editor, "LeftPaneBody");
        var rightBody = (FrameworkElement?)Field(editor, "RightPaneBody");
        Check(left != null && right != null && leftHandle != null && rightHandle != null,
            "左右栏把手都在");

        var stepList = (ListBox?)Field(editor, "StepList");
        var stepScroll = stepList == null ? null : FindAll<ScrollViewer>(stepList).FirstOrDefault();
        Check(stepScroll != null && stepScroll.ExtentHeight > 20,
            $"步骤列表按像素滚动（extent={stepScroll?.ExtentHeight:F0}）");

        // 冒烟不读真实配置：先把两侧强制成展开，再开始。
        Call(editor, "ApplyPane", true, false, false);
        Call(editor, "ApplyPane", false, false, false);
        editor.UpdateLayout();
        Check(left?.Width.Value == 242 && right?.Width.Value == 360, "初始左右栏展开（242 / 360）");
        Check((string?)leftHandle?.Content == "‹" && (string?)rightHandle?.Content == "›",
            "展开时把手箭头朝外");

        // 左栏：点把手收起 → 16px 窄轨；内容不再接鼠标；箭头反向。
        leftHandle?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(PumpUntil(editor, () => left != null && Math.Abs(left.Width.Value - 16) < 0.5, 2000),
            "左栏收到 16px");
        Check(Field(editor, "_leftCollapsed") is true, "记住左栏已收起");
        Check((string?)leftHandle?.Content == "›", "收起后左把手箭头指向中栏");
        Check(leftBody?.IsHitTestVisible == false, "收起后左栏内容不接鼠标");
        SavePng(editor, "pane-left-collapsed.png");

        leftHandle?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(PumpUntil(editor, () => left != null && Math.Abs(left.Width.Value - 242) < 0.5, 2000),
            "左栏展开回 242");

        // 右栏：抽屉开着时收起 / 展开要回到抽屉宽度（不是变量页 360）。
        if (live != null)
        {
            Call(editor, "OpenRootEdit", live.Steps[0], live.Steps, 0, false);
            editor.UpdateLayout();
        }
        double drawerWidth = (double)(Field(editor, "_drawerWidth") ?? 0d);
        Check(drawerWidth >= 300 && right?.Width.Value == drawerWidth,
            $"抽屉宽度用记住的值（{drawerWidth:F0}）");

        rightHandle?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(PumpUntil(editor, () => right != null && Math.Abs(right.Width.Value - 16) < 0.5, 2000),
            "右栏收到 16px");
        Check(splitter?.Visibility == Visibility.Collapsed, "收起右栏时分隔条也隐藏");
        Check(Field(editor, "_frame") != null, "收起右栏不丢正在编辑的抽屉");
        Check(rightBody?.IsHitTestVisible == false, "收起后右栏内容不接鼠标");
        if (editor.Content is FrameworkElement root && rightHandle?.Template.FindName("Cap", rightHandle) is FrameworkElement cap)
        {
            Point capPos = cap.TransformToAncestor(root).Transform(new Point(0, 0));
            Check(capPos.X + cap.ActualWidth <= root.ActualWidth - 0.5,
                $"右把手完整在窗口内（cap {capPos.X:F1}+{cap.ActualWidth:F1} / 窗口 {root.ActualWidth:F1}）");
        }
        SavePng(editor, "pane-right-collapsed.png");

        rightHandle?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(PumpUntil(editor, () => right != null && Math.Abs(right.Width.Value - drawerWidth) < 0.5, 2000),
            "展开回抽屉宽度");
        Check(splitter?.Visibility == Visibility.Visible, "展开后分隔条回来");

        Call(editor, "CloseDrawer");
        editor.UpdateLayout();
        Check(right?.Width.Value == 360,
            $"关抽屉回变量页 360（实际 {right?.Width.Value}，collapsed={Field(editor, "_rightCollapsed")}）");

        // 收起右栏时打开抽屉：ShowDrawer 要自动把右栏展开，否则表单看不见。
        rightHandle?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        PumpFor(editor, 250);
        if (live != null)
        {
            Call(editor, "OpenRootEdit", live.Steps[0], live.Steps, 0, false);
            editor.UpdateLayout();
        }
        Check(PumpUntil(editor, () => right != null && right.Width.Value > 300, 2000),
            "收起状态下打开抽屉会自动展开右栏");
        Check(Field(editor, "_frame") != null, "抽屉正常打开");

        editor.GetType().GetField("_saved", Any)?.SetValue(editor, true);
        editor.Close();
    }

    /// <summary>
    /// 全局平滑滚动：滚轮先按原生滚，再回到起点用 220ms 动画过去；
    /// 关闭附加属性后恢复原生（不接管）。
    /// </summary>
    private static void SmoothScrollSection()
    {
        Type? smooth = typeof(ActionEditorWindow).Assembly.GetType("LTools.Views.Controls.SmoothScroll");
        Check(smooth != null, "找到全局平滑滚动入口");
        if (smooth == null) return;

        CallStatic(smooth, "Register");
        if (!SystemParameters.ClientAreaAnimation)
        {
            Check(true, "系统关闭了界面动画：跳过平滑滚动断言");
            return;
        }

        var content = new StackPanel();
        for (int i = 0; i < 80; i++)
            content.Children.Add(new Border
            {
                Height = 24,
                Background = Brushes.White,
                BorderBrush = Brushes.Gainsboro,
                BorderThickness = new Thickness(0, 0, 0, 1),
            });

        var viewer = new ScrollViewer
        {
            Width = 220,
            Height = 160,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = content,
        };
        var window = new Window
        {
            Content = viewer,
            Width = 250,
            Height = 200,
            WindowStyle = System.Windows.WindowStyle.None,
            ShowInTaskbar = false,
            ShowActivated = false,
        };
        window.Show();
        window.UpdateLayout();
        Check(viewer.ScrollableHeight > 0, "平滑滚动测试页真的能滚");

        // 真滚轮在隧道阶段就被接管；这里只发 Preview，等于滚轮刚进 ScrollViewer。
        int delta = -Mouse.MouseWheelDeltaForOneLine;
        viewer.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta)
            { RoutedEvent = UIElement.PreviewMouseWheelEvent });

        // 不是瞬间跳到终点（原生会直接落 48；平滑动画从 0 开始）。
        Check(viewer.VerticalOffset < 55, $"滚轮落下时没有瞬间跳到终点（{viewer.VerticalOffset:F1}）");
        PumpFor(window, 350);
        Check(Math.Abs(viewer.VerticalOffset - 56) < 2,
            $"最终平滑滚到一格 56（{viewer.VerticalOffset:F1}）");

        // 连发滚轮：只累加目标，帧与帧之间是小步推进，不能一格一格地跳。
        viewer.ScrollToTop();
        PumpFor(window, 300);
        var frames = new List<double>();
        EventHandler sample = (_, _) => frames.Add(viewer.VerticalOffset);
        CompositionTarget.Rendering += sample;
        for (int i = 0; i < 6; i++)
        {
            viewer.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta)
                { RoutedEvent = UIElement.PreviewMouseWheelEvent });
            PumpFor(window, 50);
        }

        PumpFor(window, 700);
        CompositionTarget.Rendering -= sample;

        double maxStep = 0;
        for (int i = 1; i < frames.Count; i++) maxStep = Math.Max(maxStep, frames[i] - frames[i - 1]);
        Check(frames.Count > 8, $"连发滚轮时确实按帧推进（{frames.Count} 帧）");
        Check(maxStep < 40, $"连续滚动没有整格瞬移（单帧最大 {maxStep:F1}px）");
        Check(Math.Abs(viewer.VerticalOffset - 336) < 3,
            $"6 格累加到 336（{viewer.VerticalOffset:F1}）");

        // 关掉附加属性：回到原生滚动（立即走，不在过渡中）。
        viewer.ScrollToTop();
        PumpFor(window, 300);
        CallStatic(smooth, "SetEnabled", viewer, false);
        viewer.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta)
            { RoutedEvent = UIElement.PreviewMouseWheelEvent });
        viewer.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta)
            { RoutedEvent = UIElement.MouseWheelEvent });
        PumpFor(window, 100);
        Check(viewer.VerticalOffset > 0, "关闭平滑滚动后仍能原生滚动");
        CallStatic(smooth, "SetEnabled", viewer, true);

        // 内层滚到底：同一格滚轮要平滑地交给外层页面，而不是让外层原生「一格跳」。
        var innerRows = new StackPanel();
        for (int i = 0; i < 20; i++) innerRows.Children.Add(new Border { Height = 24, Background = Brushes.White });
        var inner = new ScrollViewer
        {
            Height = 100,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = innerRows,
        };
        var outerRows = new StackPanel();
        outerRows.Children.Add(inner);
        for (int i = 0; i < 80; i++) outerRows.Children.Add(new Border { Height = 24, Background = Brushes.White });
        var outer = new ScrollViewer { Width = 220, Height = 160, Content = outerRows };
        var host = new Window
        {
            Content = outer,
            Width = 250,
            Height = 200,
            WindowStyle = System.Windows.WindowStyle.None,
            ShowInTaskbar = false,
            ShowActivated = false,
        };
        host.Show();
        host.UpdateLayout();

        inner.ScrollToBottom();
        PumpFor(host, 150);
        Check(inner.ScrollableHeight > 0 && inner.VerticalOffset >= inner.ScrollableHeight - 0.5,
            $"内层滚到底（{inner.VerticalOffset:F0}/{inner.ScrollableHeight:F0}）");

        inner.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta)
            { RoutedEvent = UIElement.PreviewMouseWheelEvent });
        Check(outer.VerticalOffset < 1, $"轮到外层时也没瞬移（{outer.VerticalOffset:F1}）");
        PumpFor(host, 400);
        Check(outer.VerticalOffset > 1, $"内层到底后外层接着平滑滚（{outer.VerticalOffset:F1}）");
        host.Close();

        window.Close();
    }

    /// <summary>把窗内容渲染成 png（人工看一眼布局用；不参与断言）。</summary>
    private static void SavePng(Window window, string name)
    {
        if (window.Content is not FrameworkElement content) return;
        int w = (int)Math.Ceiling(content.ActualWidth);
        int h = (int)Math.Ceiling(content.ActualHeight);
        if (w <= 0 || h <= 0) return;

        var bitmap = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(content);

        string dir = Path.Combine(Path.GetTempPath(), "opencode", "param-form-smoke");
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, name);
        using FileStream stream = File.Create(file);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        encoder.Save(stream);
        Console.WriteLine("    png: " + file);
    }

    /// <summary>把任意元素按 2× 渲染成 png（量像素 / 看行首对齐用；不参与断言）。</summary>
    private static void SavePng2x(FrameworkElement element, string name)
    {
        element.UpdateLayout();
        int w = (int)Math.Ceiling(element.ActualWidth);
        int h = (int)Math.Ceiling(element.ActualHeight);
        if (w <= 0 || h <= 0) return;

        var bitmap = new RenderTargetBitmap(w * 2, h * 2, 192, 192, PixelFormats.Pbgra32);
        bitmap.Render(element);

        string dir = Path.Combine(Path.GetTempPath(), "opencode", "param-form-smoke");
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, name);
        using FileStream stream = File.Create(file);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        encoder.Save(stream);
        Console.WriteLine($"    png: {file} ({w * 2}×{h * 2}px)");
    }

    private const System.Reflection.BindingFlags Any =
        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
        | System.Reflection.BindingFlags.Instance;

    /// <summary>弹层里的行标题（每个条目是一行 Grid：图标 + 标题 [+ 副标题]）。</summary>
    private static List<string> LabelsOf(Panel list)
    {
        var labels = new List<string>();
        foreach (UIElement child in list.Children)
        {
            if (child is not Border { Child: Panel row }) continue;
            var texts = row.Children.OfType<TextBlock>().ToList();
            if (texts.Count >= 2) labels.Add(texts[1].Text);
        }

        return labels;
    }

    private static T? FindFirst<T>(DependencyObject root) where T : DependencyObject =>
        FindAll<T>(root).FirstOrDefault();

    /// <summary>
    /// 下拉框展开后的列表也走平滑滚动：一格滚轮不能整格瞬移，最终落到一格。
    /// （弹出层是独立的 Popup 视觉树，ComboBox 不在事件路由上，所以要单独验。）
    /// </summary>
    private static void DropdownScrollSection()
    {
        Type? smooth = typeof(ActionEditorWindow).Assembly.GetType("LTools.Views.Controls.SmoothScroll");
        Check(smooth != null, "找到全局平滑滚动入口（下拉框）");
        if (smooth == null) return;

        CallStatic(smooth, "Register");
        if (!SystemParameters.ClientAreaAnimation)
        {
            Check(true, "系统关闭了界面动画：跳过下拉框平滑滚动断言");
            return;
        }

        var combo = new ComboBox { Width = 220, MaxDropDownHeight = 240 };
        for (int i = 0; i < 60; i++) combo.Items.Add("第 " + (i + 1) + " 项");
        var window = new Window
        {
            Content = combo,
            Width = 320,
            Height = 200,
            WindowStyle = System.Windows.WindowStyle.None,
            ShowInTaskbar = false,
            ShowActivated = false,
        };
        window.Show();
        window.UpdateLayout();

        combo.IsDropDownOpen = true;
        PumpFor(window, 250);

        var popup = combo.Template.FindName("PART_Popup", combo) as Popup;
        var scroller = popup?.Child == null ? null : FindAll<ScrollViewer>(popup.Child).FirstOrDefault();
        Check(scroller != null, "下拉框弹出层有 ScrollViewer");
        if (scroller != null && popup?.Child != null)
        {
            Check(scroller.ScrollableHeight > 0, "下拉框列表真的能滚");
            Check(!scroller.CanContentScroll,
                $"下拉框按像素滚动（CanContentScroll={scroller.CanContentScroll}）");

            // 先滚到中间：上下都有余量，一格滚轮两端都不会被夹住。
            scroller.ScrollToVerticalOffset(60);
            scroller.UpdateLayout();

            ComboBoxItem? item = FindAll<ComboBoxItem>(popup.Child).FirstOrDefault();
            UIElement target = item ?? (UIElement)scroller;
            var frames = new List<double>();
            EventHandler sample = (_, _) => frames.Add(scroller.VerticalOffset);
            CompositionTarget.Rendering += sample;
            target.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount,
                -Mouse.MouseWheelDeltaForOneLine) { RoutedEvent = UIElement.PreviewMouseWheelEvent });

            Check(Math.Abs(scroller.VerticalOffset - 60) < 55,
                $"下拉框滚轮落下时没有整格瞬移（{scroller.VerticalOffset:F1}）");
            PumpFor(window, 400);
            CompositionTarget.Rendering -= sample;

            Console.WriteLine($"    下拉框：可滚 {scroller.ScrollableHeight:F0}，" +
                              $"按帧推进 {frames.Count} 帧（{frames.FirstOrDefault():F0} → {frames.LastOrDefault():F0}）");
            Check(frames.Count > 5, $"下拉框是按帧推进的（{frames.Count} 帧）");
            Check(Math.Abs(scroller.VerticalOffset - 116) < 2,
                $"下拉框平滑滚到一格（{scroller.VerticalOffset:F1}）");
        }

        combo.IsDropDownOpen = false;
        PumpFor(window, 80);
        window.Close();
    }

    private static List<T> FindAll<T>(DependencyObject root) where T : DependencyObject
    {
        var found = new List<T>();
        Walk(root, found);
        return found;

        static void Walk(DependencyObject node, List<T> found)
        {
            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(node, i);
                if (child is T hit) found.Add(hit);
                Walk(child, found);
            }
        }
    }

    private static void Check(bool ok, string what)
    {
        if (ok)
        {
            _pass++;
            Console.WriteLine("  ok   " + what);
            return;
        }

        Fail(what);
    }

    private static void Fail(string what)
    {
        _fail++;
        Console.WriteLine("  FAIL " + what);
    }
}
