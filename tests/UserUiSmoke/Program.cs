using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using System.IO;
using System.Text.Json;
using LTools.Config;
using LTools.Core.Actions;
using LTools.Core.Link;
using LTools.Features;
using LTools.Features.UserUi;

namespace UserUiSmoke;

/// <summary>
/// 用户 XAML 的宿主侧冒烟：真窗口、真绑定、真事件。
/// </summary>
/// <remarks>
/// 窗口放到屏幕外，只验证行为，不打扰当前桌面。事件用 <see cref="UiXamlHost.Published"/> 截获，
/// 不启动链路，也不需要 UiHost。
/// </remarks>
internal static class Program
{
    private static int _pass;
    private static int _fail;

    private const string Xaml = """
        <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                xmlns:lt="clr-namespace:LTools.Features.UserUi;assembly=LTools"
                Title="用户界面冒烟" Width="360" Height="280"
                WindowStartupLocation="Manual" Left="-12000" Top="-12000"
                ShowInTaskbar="False" WindowStyle="None">
            <StackPanel Margin="16">
                <TextBlock Text="{Binding 标题}"/>
                <TextBox x:Name="标题框" Text="{Binding 标题, UpdateSourceTrigger=PropertyChanged}"/>
                <Button x:Name="保存" Content="保存" lt:Att.Action="sub:save" Margin="0,8"/>
                <ListBox x:Name="列表" Height="90" ItemsSource="{Binding 图片}"
                         SelectedIndex="{Binding 当前下标}"
                         DisplayMemberPath="name" lt:Att.Action="sub:pick"/>
            </StackPanel>
        </Window>
        """;

    [STAThread]
    private static int Main()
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
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                code = 1;
            }

            app.Shutdown(code);
        };
        app.Run();
        return code;
    }

    private static int Run()
    {
        var state = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase)
        {
            ["当前下标"] = Value.FromNumber(0),
            ["标题"] = Value.FromText("旧标题"),
            ["图片"] = Value.FromList(new[]
            {
                Value.Object(("name", Value.FromText("a.png"))),
                Value.Object(("name", Value.FromText("b.png"))),
            }),
        };

        Window? window = UiXamlLoader.Load(Xaml, out string? error);
        if (window == null)
        {
            Check("XAML 能加载", false, error);
            return 1;
        }

        var request = new UiWindowOpenRequest("smoke", "k", Xaml, state);
        var host = new UiXamlHostWindow(window, request);
        UiWindowEvent? last = null;
        void OnPublished(UiWindowEvent e) => last = e;

        UiXamlHost.Published += OnPublished;
        try
        {
            host.Show();
            Pump(250);

            Check("显式 ShowInTaskbar=False 被尊重", !window.ShowInTaskbar, "ShowInTaskbar = true");
            window.WindowState = WindowState.Minimized;
            Pump(200);
            Check("没有任务栏的窗口最小化会被还原", window.WindowState == WindowState.Normal,
                "WindowState = " + window.WindowState);

            var box = Find<TextBox>(window, "标题框")!;
            var button = Find<Button>(window, "保存")!;
            var list = Find<ListBox>(window, "列表")!;

            Check("初始值绑定到输入框", box.Text == "旧标题", box.Text);
            Check("列表条数", list.Items.Count == 2, list.Items.Count.ToString());
            Check("用户按钮套上主题样式（透明底）",
                button.Background is System.Windows.Media.SolidColorBrush { Color.A: 0 },
                button.Background?.ToString() ?? "null");

            box.Text = "新标题";
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
            Pump(80);

            Check("点击发事件", last != null, "没收到事件");
            Check("事件 DSL", last?.Action == "sub:save", last?.Action);
            Check("点击前回写输入框", last?.State?["标题"].AsText() == "新标题",
                last?.State?["标题"].AsText());

            list.SelectedIndex = 1;
            Pump(80);

            Check("选择事件", last?.Kind == "selectionChanged", last?.Kind);
            Check("选择下标", last?.Index == 1, last?.Index.ToString());
            Check("选择值", last?.Value is { Kind: ValueKind.@object } value
                && value.Members["name"].AsText() == "b.png",
                last?.Value?.AsText());

            host.Apply(new Dictionary<string, Value> { ["标题"] = Value.FromText("补丁") });
            Pump(80);
            Check("状态补丁写回控件", box.Text == "补丁", box.Text);

            // 回归：「旋转」这种子动作会回发整份状态。列表被换实例 → ItemsSource 重建、
            // 选中项丢失再恢复 → SelectionChanged 又发回执行器，形成「补丁 → 事件 → 补丁」。
            object? itemsSource = list.ItemsSource;
            int appliedEvents = 0;
            void CountEvent(UiWindowEvent _) => appliedEvents++;

            UiXamlHost.Published += CountEvent;
            try
            {
                host.Apply(new Dictionary<string, Value>
                {
                    ["图片"] = Value.FromList(new[]
                    {
                        Value.Object(("name", Value.FromText("a2.png"))),
                        Value.Object(("name", Value.FromText("b.png"))),
                    }),
                });
                Pump(80);
            }
            finally
            {
                UiXamlHost.Published -= CountEvent;
            }

            Check("补丁不换列表实例", ReferenceEquals(list.ItemsSource, itemsSource), "ItemsSource 被换掉了");
            Check("补丁不回发事件", appliedEvents == 0, "补丁期间发了 " + appliedEvents + " 个事件");
            Check("补丁后选中项还在", list.SelectedIndex == 1, list.SelectedIndex.ToString());

            host.Close("用户关闭");
            Pump(80);
            Check("窗口已关", host.IsClosed, "IsClosed = false");
            Check("关窗带回最终状态",
                host.ClosedSignal.IsCompleted && host.ClosedSignal.Result.State["标题"].AsText() == "补丁",
                host.ClosedSignal.IsCompleted ? host.ClosedSignal.Result.State["标题"].AsText() : "未完成");
        }
        finally
        {
            UiXamlHost.Published -= OnPublished;
        }

        // 默认（XAML 没写 ShowInTaskbar）：用户窗口要能在任务栏里找到，且不挂 Owner。
        const string defaultXaml = """
            <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    Title="默认任务栏" Width="240" Height="140"
                    WindowStartupLocation="Manual" Left="-12000" Top="-12000">
                <StackPanel/>
            </Window>
            """;
        Window? defaultWindow = UiXamlLoader.Load(defaultXaml, out string? defaultError);
        Check("默认 XAML 能加载", defaultWindow != null, defaultError);
        if (defaultWindow != null)
        {
            var defaultHost = new UiXamlHostWindow(defaultWindow,
                new UiWindowOpenRequest("default", "default", defaultXaml,
                    new Dictionary<string, Value>()));
            defaultHost.Show();
            Pump(150);
            Check("默认窗口有任务栏按钮", defaultWindow.ShowInTaskbar, "ShowInTaskbar = false");
            Check("用户窗口没有 Owner", defaultWindow.Owner == null, "Owner 被挂上了");
            defaultHost.Close("冒烟结束");
            Pump(80);
        }

        DebounceSection();
        RunSample();
        Console.WriteLine($"通过 {_pass}，失败 {_fail}");
        return _fail == 0 ? 0 : 1;
    }

    /// <summary>验收样张「图片打印助手」：真窗口能摆出来，列表 / 按钮 / 关闭 DSL 都在。</summary>
    /// <summary>
    /// lt:Att.Debounce：同一个按钮在窗口内连点，只发出第一条事件；Debounce=0 仍然每条都发。
    /// </summary>
    private static void DebounceSection()
    {
        const string xaml = """
            <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:lt="clr-namespace:LTools.Features.UserUi;assembly=LTools"
                    Title="debounce" Width="240" Height="140"
                    WindowStartupLocation="Manual" Left="-12000" Top="-12000"
                    ShowInTaskbar="False">
                <StackPanel>
                    <Button x:Name="OnceBtn" Content="once" lt:Att.Action="sub:save" lt:Att.Debounce="300"/>
                    <Button x:Name="EveryBtn" Content="every" lt:Att.Action="sub:save"/>
                </StackPanel>
            </Window>
            """;

        Window? window = UiXamlLoader.Load(xaml, out string? error);
        Check("debounce 窗口能加载", window != null, error);
        if (window == null) return;

        var host = new UiXamlHostWindow(window,
            new UiWindowOpenRequest("debounce", "debounce", xaml, new Dictionary<string, Value>()));
        int once = 0;
        int every = 0;
        void Count(UiWindowEvent e)
        {
            if (e.Control == "OnceBtn") once++;
            if (e.Control == "EveryBtn") every++;
        }

        UiXamlHost.Published += Count;
        try
        {
            host.Show();
            Pump(150);

            var onceBtn = Find<Button>(window, "OnceBtn")!;
            var everyBtn = Find<Button>(window, "EveryBtn")!;
            for (int i = 0; i < 3; i++)
                onceBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, onceBtn));
            Pump(40);
            Check("Debounce 窗内三次点击只发一次", once == 1, once.ToString());

            for (int i = 0; i < 3; i++)
                everyBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, everyBtn));
            Pump(40);
            Check("没写 Debounce 的按钮每次点击都发", every == 3, every.ToString());
        }
        finally
        {
            UiXamlHost.Published -= Count;
            host.Close("smoke");
        }
    }

    private static void RunSample()
    {
        string? sample = FindSample();
        if (sample == null)
        {
            Check("找到样张 action.json", false, "docs/samples/图片打印助手/action.json");
            return;
        }

        var dto = JsonSerializer.Deserialize<ActionDto>(File.ReadAllText(sample), ConfigBundle.Options);
        Step? uiStep = dto?.Program?.Steps.FirstOrDefault(s => s.Unit == "ui.xaml");
        string xaml = uiStep?.In.TryGetValue("xaml", out StepArg? arg) == true
            ? arg.Literal.AsText()
            : "";
        Check("样张有 ui.xaml", xaml.Length > 0, "xaml 为空");
        if (xaml.Length == 0) return;

        var state = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase)
        {
            ["标题"] = Value.FromText("图片打印助手"),
            ["图片"] = Value.FromList(new[]
            {
                Value.FromText(@"C:\Windows\Web\Wallpaper\Windows\img0.jpg"),
                Value.FromText(@"C:\Windows\Web\Wallpaper\Windows\img1.jpg"),
            }),
            ["当前下标"] = Value.FromNumber(0),
            ["当前图片"] = Value.FromText(@"C:\Windows\Web\Wallpaper\Windows\img0.jpg"),
            ["裁剪"] = Value.FromText("0,0,1,1"),
            ["状态"] = Value.FromText("样张冒烟"),
        };

        Window? sampleWindow = UiXamlLoader.Load(xaml, out string? error);
        Check("样张窗口能加载", sampleWindow != null, error);
        if (sampleWindow == null) return;

        var request = new UiWindowOpenRequest("sample", "sample", xaml, state);
        var host = new UiXamlHostWindow(sampleWindow, request);
        UiWindowEvent? clicked = null;
        void OnPublished(UiWindowEvent e) => clicked = e;

        UiXamlHost.Published += OnPublished;
        try
        {
            host.Show();
            Pump(250);
            SavePng(sampleWindow, "sample-window.png");
            var list = Find<ListBox>(sampleWindow, "图片列表");
            Check("样张图片列表", list?.Items.Count == 2, list?.Items.Count.ToString());
            Check("样张有打印按钮", FindButton(sampleWindow, "打印") != null, "没找到");
            var crop = FindType<LTools.UiKit.CropBox>(sampleWindow);
            Check("样张有裁剪框", crop != null, "没找到");
            if (crop != null)
            {
                crop.UpdateLayout();
                var center = crop.TranslatePoint(
                    new Point(crop.ActualWidth / 2, crop.ActualHeight / 2), sampleWindow);
                object? hit = sampleWindow.InputHitTest(center);
                Check("裁剪框能被鼠标命中",
                    hit is DependencyObject element
                    && (ReferenceEquals(element, crop) || crop.IsAncestorOf(element)),
                    hit?.GetType().Name ?? "没有命中");

                // 拖框 → 状态 → 样张的 crop 子动作 → 补丁回窗口：预览必须换成裁剪文件。
                crop.Crop = new Rect(0.5, 0, 0.5, 1);
                Pump(30);

                object context = sampleWindow.DataContext;
                string cropText = TypeDescriptor.GetProperties(context)["裁剪"]?.GetValue(context) as string ?? "";
                Check("拖框把选区写回状态", cropText != "0,0,1,1", cropText);

                ActionProgram? program = dto?.Program;
                Check("样张有动作体", program != null, "没有");
                if (program != null)
                {
                    var engine = new LTools.Core.Actions.ActionEngine();
                    var runState = new LTools.Core.Actions.ActionRunState(
                        new LTools.Core.Actions.ActionRunOptions(), program);
                    Dictionary<string, Value> outputs = engine.RunSubActionWithInputs(runState, "crop",
                        new Dictionary<string, Value>
                        {
                            ["当前图片"] = Value.FromText(@"C:\Windows\Web\Wallpaper\Windows\img0.jpg"),
                            ["图片"] = Value.FromList(new[]
                            {
                                Value.FromText(@"C:\Windows\Web\Wallpaper\Windows\img0.jpg"),
                            }),
                            ["当前下标"] = Value.FromNumber(0),
                            ["裁剪"] = Value.FromText(cropText),
                        });

                    string cropped = outputs["裁剪后"].AsText();
                    Check("裁剪产出新文件", cropped.Length > 0 && File.Exists(cropped), cropped);

                    host.Apply(outputs);
                    Pump(60);
                    string shown = TypeDescriptor.GetProperties(sampleWindow.DataContext)["当前图片"]
                        ?.GetValue(sampleWindow.DataContext) as string ?? "";
                    Check("裁剪后预览换成新文件", shown == cropped, shown);
                }
            }

            var close = FindButton(sampleWindow, "关闭");
            Check("样张有关闭按钮", close != null, "没找到");

            FrameworkElement? drop = FindByEvent(sampleWindow, "drop");
            Check("样张有拖入区域", drop != null, "没找到");
            Check("拖入区域接受文件", drop?.AllowDrop == true, "AllowDrop 没打开");
            Check("拖入走 sub:addFiles", drop != null && Att.GetAction(drop) == "sub:addFiles",
                drop == null ? "" : Att.GetAction(drop));

            FrameworkElement? keys = FindByEvent(sampleWindow, "keydown");
            Check("样张有按键区域", keys != null, "没找到");            PresentationSource? source = PresentationSource.FromVisual(sampleWindow);
            if (keys != null && source != null)
            {
                var keyArgs = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.V)
                {
                    RoutedEvent = Keyboard.KeyDownEvent,
                };
                keys.RaiseEvent(keyArgs);
                Pump(60);
                Check("按键走 sub:paste", clicked?.Action == "sub:paste", clicked?.Action);
                Check("按键带来键名", clicked?.Key?.EndsWith("V") == true, clicked?.Key);
            }

            if (close != null)
            {
                close.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, close));
                Check("关闭按钮走 close DSL", clicked?.Action == "close", clicked?.Action);
            }
        }
        finally
        {
            UiXamlHost.Published -= OnPublished;
            host.Close("smoke");
        }
    }

    private static string? FindSample()
    {
        string? dir = AppContext.BaseDirectory;
        for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
        {
            string candidate = Path.Combine(dir, "docs", "samples", "图片打印助手", "action.json");
            if (File.Exists(candidate)) return candidate;
            dir = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar));
        }

        return null;
    }

    private static Button? FindButton(DependencyObject root, string content)
    {
        if (root is Button button && string.Equals(button.Content as string, content, StringComparison.Ordinal))
            return button;

        foreach (object? child in LogicalTreeHelper.GetChildren(root))
            if (child is DependencyObject dependencyObject && FindButton(dependencyObject, content) is { } found)
                return found;

        return null;
    }

    /// <summary>找声明了某个事件的元素（<c>lt:Att.Event</c>）。</summary>
    private static FrameworkElement? FindByEvent(DependencyObject root, string kind)
    {
        if (root is FrameworkElement element
            && string.Equals(Att.GetEvent(element).Trim(), kind, StringComparison.OrdinalIgnoreCase))
        {
            return element;
        }

        foreach (object? child in LogicalTreeHelper.GetChildren(root))
            if (child is DependencyObject dependencyObject && FindByEvent(dependencyObject, kind) is { } found)
                return found;

        return null;
    }

    private static T? Find<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        if (root is T match && match.Name == name) return match;

        foreach (object? child in LogicalTreeHelper.GetChildren(root))
            if (child is DependencyObject dependencyObject && Find<T>(dependencyObject, name) is { } found)
                return found;

        return null;
    }

    private static T? FindType<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match) return match;

        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindType<T>(System.Windows.Media.VisualTreeHelper.GetChild(root, i)) is { } found)
                return found;

        return null;
    }

    private static void SavePng(Window window, string name)
    {
        if (window.Content is not FrameworkElement content) return;
        int w = (int)Math.Ceiling(content.ActualWidth);
        int h = (int)Math.Ceiling(content.ActualHeight);
        if (w <= 0 || h <= 0) return;

        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
            w, h, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(content);

        string dir = Path.Combine(Path.GetTempPath(), "opencode", "user-ui-smoke");
        Directory.CreateDirectory(dir);
        using FileStream stream = File.Create(Path.Combine(dir, name));
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        encoder.Save(stream);
    }

    private static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static void Check(string what, bool ok, string? detail = null)
    {
        if (ok)
        {
            _pass++;
            Console.WriteLine($"PASS {what}");
            return;
        }

        _fail++;
        Console.WriteLine($"FAIL {what}  {detail}");
    }
}
