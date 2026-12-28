using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.IO;
using System.Text.Json;
using LTools.Config;
using LTools.Core.Actions;
using LTools.Core.Link;
using LTools.Features;
using LTools.Features.UserUi;
using LTools.UiKit;
using LTools.Views.Controls;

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
        StylesSection();
        ComponentsSection();
        TemplatesSection();
        AttachLimitsSection();
        RunSample();
        Console.WriteLine($"通过 {_pass}，失败 {_fail}");
        return _fail == 0 ? 0 : 1;
    }

    /// <summary>用户窗口隐式样式（TabControl / TabItem / RadioButton / ProgressBar）+ 真选中 / 勾选 / 进度绑定。</summary>
    private static void StylesSection()
    {
        const string xaml = """
            <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:lt="clr-namespace:LTools.Features.UserUi;assembly=LTools"
                    Title="样式与绑定" Width="420" Height="320"
                    WindowStartupLocation="Manual" Left="-12000" Top="-12000"
                    ShowInTaskbar="False" WindowStyle="None">
                <StackPanel Margin="12">
                    <TabControl x:Name="页签" SelectedIndex="{Binding 页签下标, Mode=TwoWay}"
                                lt:Att.Action="sub:切页">
                        <TabItem Header="常规">
                            <StackPanel Margin="8">
                                <RadioButton x:Name="单选" GroupName="方式" Content="覆盖"
                                             IsChecked="{Binding 覆盖, Mode=TwoWay}"
                                             lt:Att.Action="sub:选方式"/>
                                <ProgressBar x:Name="进度条" Minimum="0" Maximum="100"
                                             Value="{Binding 进度, Mode=OneWay}" Margin="0,10,0,0"/>
                            </StackPanel>
                        </TabItem>
                        <TabItem Header="高级">
                            <TextBlock Text="高级" Margin="8"/>
                        </TabItem>
                    </TabControl>
                </StackPanel>
            </Window>
            """;

        Window? window = UiXamlLoader.Load(xaml, out string? error);
        Check("样式窗口能加载", window != null, error);
        if (window == null) return;

        var state = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase)
        {
            ["页签下标"] = Value.FromNumber(0),
            ["覆盖"] = Value.FromBool(false),
            ["进度"] = Value.FromNumber(35),
        };
        var host = new UiXamlHostWindow(window,
            new UiWindowOpenRequest("styles", "styles", xaml, state));
        UiWindowEvent? last = null;
        void OnPublished(UiWindowEvent e) => last = e;

        UiXamlHost.Published += OnPublished;
        try
        {
            host.Show();
            Pump(150);

            var tab = Find<TabControl>(window, "页签")!;
            var radio = Find<RadioButton>(window, "单选")!;
            var progress = Find<ProgressBar>(window, "进度条")!;
            tab.ApplyTemplate();
            radio.ApplyTemplate();
            progress.ApplyTemplate();

            Check("TabControl 走隐式主题模板", tab.Template?.FindName("PART_SelectedContentHost", tab) != null);
            Check("RadioButton 走隐式主题模板", radio.Template?.FindName("ring", radio) != null);
            Check("ProgressBar 走隐式主题模板", progress.Template?.FindName("PART_Track", progress) != null);
            Check("ProgressBar 绑定初值", Math.Abs(progress.Value - 35) < 0.01, progress.Value.ToString());
            Check("RadioButton 绑定初值", radio.IsChecked == false, radio.IsChecked?.ToString());

            tab.SelectedIndex = 1;
            Pump(80);
            Check("TabControl 选中变化发 selectionChanged", last?.Kind == "selectionChanged", last?.Kind);
            Check("TabControl 事件 DSL", last?.Action == "sub:切页", last?.Action);
            Check("TabControl 选中写回状态", last?.State?["页签下标"].AsNumber() == 1,
                last?.State?["页签下标"].ToString());

            last = null;
            radio.IsChecked = true;
            radio.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, radio));
            Pump(80);
            Check("RadioButton 点击发事件", last?.Action == "sub:选方式", last?.Action);
            Check("RadioButton 勾选写回状态", last?.State?["覆盖"].AsBool() == true,
                last?.State?["覆盖"].ToString());

            host.Apply(new Dictionary<string, Value> { ["进度"] = Value.FromNumber(70) });
            Pump(60);
            Check("ProgressBar 补丁更新", Math.Abs(progress.Value - 70) < 0.01, progress.Value.ToString());
        }
        finally
        {
            UiXamlHost.Published -= OnPublished;
            host.Close("styles");
        }
    }

    /// <summary>P1 组件与附加属性：Switch 勾选回写、Callout Tone/标题与内容按钮、Placeholder、DragMove。</summary>
    private static void ComponentsSection()
    {
        const string xaml = """
            <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:lt="clr-namespace:LTools.Features.UserUi;assembly=LTools"
                    xmlns:ui="clr-namespace:LTools.UiKit;assembly=LTools.Ui"
                    Title="新组件" Width="420" Height="460"
                    WindowStartupLocation="Manual" Left="-12000" Top="-12000"
                    ShowInTaskbar="False" WindowStyle="None">
                <StackPanel Margin="12">
                    <ui:Switch x:Name="自动保存开关" Content="自动保存"
                               IsChecked="{Binding 自动保存, Mode=TwoWay}"
                               lt:Att.Action="sub:切换"/>
                    <ui:Switch x:Name="禁用开关" Content="禁用" IsEnabled="False" Margin="0,8,0,0"/>
                    <ui:Callout x:Name="提示条" Tone="warning" Title="注意" Margin="0,10,0,0"
                                Content="{Binding 提示}"/>
                    <ui:Callout x:Name="操作提示" Tone="error" Title="失败" Margin="0,8,0,0">
                        <StackPanel>
                            <TextBlock Text="保存失败" TextWrapping="Wrap"/>
                            <Button x:Name="重试" Content="重试" lt:Att.Action="sub:重试" Margin="0,8,0,0"/>
                        </StackPanel>
                    </ui:Callout>
                    <TextBox x:Name="搜索框" lt:Att.Placeholder="搜索名称"
                             Text="{Binding 关键字, UpdateSourceTrigger=PropertyChanged}"
                             Margin="0,10,0,0"/>
                    <Border x:Name="标题栏" Height="36" Background="Transparent" Margin="0,10,0,0"
                            lt:Att.DragMove="True">
                        <Button x:Name="标题栏按钮" Content="标题按钮" lt:Att.Action="sub:标题"/>
                    </Border>
                </StackPanel>
            </Window>
            """;

        Window? window = UiXamlLoader.Load(xaml, out string? error);
        Check("组件窗口能加载", window != null, error);
        if (window == null) return;

        var state = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase)
        {
            ["自动保存"] = Value.FromBool(false),
            ["提示"] = Value.FromText("请确认内容"),
            ["关键字"] = Value.FromText(""),
        };
        var host = new UiXamlHostWindow(window,
            new UiWindowOpenRequest("components", "components", xaml, state));
        UiWindowEvent? last = null;
        void OnPublished(UiWindowEvent e) => last = e;

        UiXamlHost.Published += OnPublished;
        try
        {
            var box = Find<TextBox>(window, "搜索框")!;
            var titleBar = Find<Border>(window, "标题栏")!;
            var titleButton = Find<Button>(window, "标题栏按钮")!;
            Check("Placeholder 传给 TextBoxPlaceholder",
                TextBoxPlaceholder.GetText(box) == "搜索名称", TextBoxPlaceholder.GetText(box));
            Check("DragMove 附加属性保留", Att.GetDragMove(titleBar));

            host.Show();
            Pump(150);

            // Switch：自动化 Toggle 走真正的 OnClick，勾选写回绑定状态。
            var sw = Find<Switch>(window, "自动保存开关")!;
            sw.ApplyTemplate();
            Check("Switch 套上主题轨道/滑块模板",
                sw.Template?.FindName("Track", sw) != null && sw.Template?.FindName("Thumb", sw) != null);
            Check("Switch 初值绑定", sw.IsChecked == false, sw.IsChecked?.ToString());
            Check("Switch 可聚焦并进 Tab", sw.Focusable && sw.IsTabStop);
            var disabled = Find<Switch>(window, "禁用开关")!;
            disabled.ApplyTemplate();
            Check("Switch 禁用态", !disabled.IsEnabled && disabled.Template?.FindName("Track", disabled) != null);

            last = null;
            var toggle = new ToggleButtonAutomationPeer(sw).GetPattern(PatternInterface.Toggle) as IToggleProvider;
            Check("Switch 提供 Toggle 自动化模式", toggle != null);
            toggle?.Toggle();
            sw.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, sw));
            Pump(80);
            Check("Switch 勾选写回状态",
                sw.IsChecked == true && last?.Action == "sub:切换" && last?.State?["自动保存"].AsBool() == true,
                $"IsChecked={sw.IsChecked} action={last?.Action} state={last?.State?["自动保存"]}");

            host.Apply(new Dictionary<string, Value> { ["自动保存"] = Value.FromBool(false) });
            Pump(60);
            Check("Switch 状态补丁写回控件", sw.IsChecked == false, sw.IsChecked?.ToString());

            // Callout：Tone / 标题 / 色条；内容里的按钮是逻辑子树，事件正常挂接。
            var callout = Find<Callout>(window, "提示条")!;
            callout.ApplyTemplate();
            callout.UpdateLayout();
            Check("Callout 标题", callout.Title == "注意", callout.Title);
            Check("Callout Tone", callout.Tone == BadgeTone.warning, callout.Tone.ToString());
            var accent = callout.Template?.FindName("Accent", callout) as Border;
            var warning = Application.Current.FindResource("WarningBrush") as SolidColorBrush;
            Check("Callout 色条使用警告主题色",
                accent?.Background is SolidColorBrush accentBrush && warning != null
                && accentBrush.Color == warning.Color,
                accent?.Background?.ToString() ?? "null");

            var retry = Find<Button>(window, "重试")!;
            last = null;
            retry.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, retry));
            Pump(60);
            Check("Callout 内按钮事件挂接", last?.Action == "sub:重试", last?.Action);

            // Placeholder：真窗口显示占位，输入后收起并写回状态。
            box.ApplyTemplate();
            box.UpdateLayout();
            var placeholder = box.Template?.FindName("PART_Placeholder", box) as TextBlock;
            Check("TextBox 模板占位部件文案", placeholder?.Text == "搜索名称", placeholder?.Text);
            Check("空输入框显示占位", placeholder?.Visibility == Visibility.Visible,
                placeholder?.Visibility.ToString());
            box.Text = "新关键词";
            Pump(60);
            Check("输入后占位收起", placeholder?.Visibility == Visibility.Collapsed,
                placeholder?.Visibility.ToString());
            string typed = TypeDescriptor.GetProperties(box.DataContext)["关键字"]?.GetValue(box.DataContext) as string ?? "";
            Check("输入内容写回状态", typed == "新关键词", typed);

            // DragMove：按钮 / 空白判断与挂接不抛异常，按钮点击照常。
            Check("DragMove 按钮不误触", UiXamlHostWindow.IsInteractiveSource(titleButton, titleBar));
            Check("DragMove 标题栏空白可拖", !UiXamlHostWindow.IsInteractiveSource(titleBar, titleBar));
            bool threw = false;
            try
            {
                titleBar.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                {
                    RoutedEvent = UIElement.MouseLeftButtonDownEvent,
                    Source = titleBar,
                });
            }
            catch
            {
                threw = true;
            }
            Pump(40);
            Check("DragMove 挂接按下不抛异常", !threw);

            last = null;
            titleButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, titleButton));
            Pump(60);
            Check("标题栏按钮点击正常发事件", last?.Action == "sub:标题", last?.Action);
        }
        finally
        {
            UiXamlHost.Published -= OnPublished;
            host.Close("components");
        }
    }

    /// <summary>官方模板逐份加载、真实渲染出图、点一下按钮验证事件真的挂上。</summary>
    private static void TemplatesSection()
    {
        Check("模板库 8–10 套", XamlTemplates.All.Count is >= 8 and <= 10,
            XamlTemplates.All.Count.ToString());

        string image = File.Exists(@"C:\Windows\Web\Wallpaper\Windows\img0.jpg")
            ? @"C:\Windows\Web\Wallpaper\Windows\img0.jpg"
            : "";
        var state = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase)
        {
            ["标题"] = Value.FromText("示例标题"),
            ["说明"] = Value.FromText("这里是一段示例说明，用来检查换行、留白与主题。"),
            ["状态"] = Value.FromText("就绪：等待操作"),
            ["项目"] = Value.FromList(new[]
            {
                Value.Object(("name", Value.FromText("示例 A")), ("path", Value.FromText(""))),
                Value.Object(("name", Value.FromText("示例 B")), ("path", Value.FromText(""))),
            }),
            ["选中下标"] = Value.FromNumber(0),
            ["名称"] = Value.FromText("示例名称"),
            ["类型下标"] = Value.FromNumber(0),
            ["数量"] = Value.FromNumber(4),
            ["自动保存"] = Value.FromBool(true),
            ["通知"] = Value.FromBool(false),
            ["错误提示"] = Value.FromText("示例错误提示"),
            ["当前页"] = Value.FromNumber(0),
            ["自动启动"] = Value.FromBool(true),
            ["手动启动"] = Value.FromBool(false),
            ["位置下标"] = Value.FromNumber(0),
            ["日志"] = Value.FromBool(true),
            ["超时"] = Value.FromNumber(10),
            ["当前名称"] = Value.FromText("示例项"),
            ["当前说明"] = Value.FromText("示例说明"),
            ["详情页"] = Value.FromNumber(0),
            ["图片"] = Value.FromList(new[] { Value.FromText(image) }),
            ["当前图片"] = Value.FromText(image),
            ["裁剪"] = Value.FromText("0,0,1,1"),
            ["当前下标"] = Value.FromNumber(0),
            ["进度"] = Value.FromNumber(65),
            ["文件"] = Value.FromList(new[] { Value.FromText(@"C:\示例\a.png") }),
            ["检查更新"] = Value.FromBool(true),
            ["语言下标"] = Value.FromNumber(0),
            ["缓存天数"] = Value.FromNumber(7),
            ["标准模式"] = Value.FromBool(true),
            ["紧凑模式"] = Value.FromBool(false),
        };

        string templateDir = Path.Combine(Path.GetTempPath(), "opencode", "ui-templates");
        Directory.CreateDirectory(templateDir);

        foreach (XamlTemplate template in XamlTemplates.All)
        {
            Window? window = UiXamlLoader.Load(template.Xaml, out string? error);
            Check($"模板「{template.Name}」加载", window != null, error);
            if (window == null) continue;

            var host = new UiXamlHostWindow(window,
                new UiWindowOpenRequest("tpl-" + template.Id, "tpl-" + template.Id, template.Xaml, state));
            UiWindowEvent? clicked = null;
            void OnPublished(UiWindowEvent e) => clicked = e;

            UiXamlHost.Published += OnPublished;
            try
            {
                host.Show();
                Pump(90);

                Button? button = FindActionButton(window);
                Check($"模板「{template.Name}」有可点的 lt:Att.Action 按钮", button != null);
                if (button != null)
                {
                    string expected = Att.GetAction(button);
                    button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
                    Pump(50);
                    Check($"模板「{template.Name}」按钮事件挂接", clicked?.Action == expected,
                        clicked?.Action ?? "没收到事件");
                }

                string png = Path.Combine(templateDir, template.Id + ".png");
                SavePng(window, png);
                Check($"模板「{template.Name}」渲染出图",
                    File.Exists(png) && new FileInfo(png).Length > 1000,
                    File.Exists(png) ? new FileInfo(png).Length.ToString() : "没生成");
            }
            finally
            {
                UiXamlHost.Published -= OnPublished;
                host.Close("tpl");
            }
        }
    }

    /// <summary>
    /// 确认事件挂接盲区：构造期只遍历逻辑树一次，DataTemplate / ContextMenu / Popup 里的元素不在其中。
    /// 当前策略是模板避开逐项事件 + 文档写清限制；这里用真实窗口记录现状（不要求触发）。
    /// </summary>
    private static void AttachLimitsSection()
    {
        const string xaml = """
            <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:lt="clr-namespace:LTools.Features.UserUi;assembly=LTools"
                    Title="挂接边界" Width="360" Height="240"
                    WindowStartupLocation="Manual" Left="-12000" Top="-12000"
                    ShowInTaskbar="False" WindowStyle="None">
                <StackPanel Margin="12">
                    <ListBox x:Name="列表" ItemsSource="{Binding 项目}" Height="80">
                        <ListBox.ItemTemplate>
                            <DataTemplate>
                                <Button Content="行内按钮" lt:Att.Action="sub:行内"/>
                            </DataTemplate>
                        </ListBox.ItemTemplate>
                    </ListBox>
                    <Button Content="普通按钮" lt:Att.Action="sub:普通"/>
                    <Popup x:Name="浮层" StaysOpen="True">
                        <Button Content="弹层按钮" lt:Att.Action="sub:弹层"/>
                    </Popup>
                    <Border x:Name="菜单宿主">
                        <Border.ContextMenu>
                            <ContextMenu>
                                <Button Content="菜单按钮" lt:Att.Action="sub:菜单"/>
                            </ContextMenu>
                        </Border.ContextMenu>
                    </Border>
                </StackPanel>
            </Window>
            """;

        Window? window = UiXamlLoader.Load(xaml, out string? error);
        Check("挂接边界窗口能加载", window != null, error);
        if (window == null) return;

        var state = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase)
        {
            ["项目"] = Value.FromList(new[] { Value.Object(("name", Value.FromText("A"))) }),
        };
        var host = new UiXamlHostWindow(window,
            new UiWindowOpenRequest("limits", "limits", xaml, state));
        var fired = new List<string>();
        void OnPublished(UiWindowEvent e) => fired.Add(e.Action ?? "");

        UiXamlHost.Published += OnPublished;
        try
        {
            host.Show();
            Pump(120);

            var list = Find<ListBox>(window, "列表")!;
            list.ApplyTemplate();
            list.UpdateLayout();
            Button? inline = FindByContentVisual<Button>(window, "行内按钮");
            Check("DataTemplate 里生成了行内按钮", inline != null);
            if (inline != null)
            {
                inline.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, inline));
                Pump(40);
            }
            Check("DataTemplate 逐项事件当前不挂接（已知限制，模板避开）",
                !fired.Contains("sub:行内"), string.Join(",", fired));

            var normal = FindByContent<Button>(window, "普通按钮")!;
            normal.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, normal));
            Pump(40);
            Check("普通逻辑树按钮正常挂接", fired.Contains("sub:普通"), string.Join(",", fired));

            var popup = Find<Popup>(window, "浮层");
            if (popup != null)
            {
                fired.Clear();
                popup.IsOpen = true;
                Pump(80);
                Button? inside = popup.Child == null ? null : FindByContent<Button>(popup.Child, "弹层按钮");
                if (inside != null)
                {
                    inside.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, inside));
                    Pump(40);
                }
                Check("直接声明在逻辑树里的 Popup 内容能挂接",
                    fired.Contains("sub:弹层"), string.Join(",", fired));
                popup.IsOpen = false;
            }

            var menuHost = Find<Border>(window, "菜单宿主");
            var menu = menuHost?.ContextMenu;
            Button? menuButton = menu == null ? null : FindByContent<Button>(menu, "菜单按钮");
            Check("ContextMenu 里声明了带动作的按钮", menuButton != null);
            if (menuButton != null)
            {
                fired.Clear();
                menuButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, menuButton));
                Pump(40);
                Check("ContextMenu 内事件当前不挂接（已知限制）",
                    !fired.Contains("sub:菜单"), string.Join(",", fired));
            }
        }
        finally
        {
            UiXamlHost.Published -= OnPublished;
            host.Close("limits");
        }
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
            SaveSmokePng(sampleWindow, "sample-window.png");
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

    /// <summary>按逻辑树找第一个带 <c>lt:Att.Action</c> 的按钮。</summary>
    private static Button? FindActionButton(DependencyObject root)
    {
        if (root is Button button && Att.GetAction(button).Trim().Length > 0) return button;

        foreach (object? child in LogicalTreeHelper.GetChildren(root))
            if (child is DependencyObject dependencyObject && FindActionButton(dependencyObject) is { } found)
                return found;

        return null;
    }

    private static T? FindByContent<T>(DependencyObject root, string content) where T : ContentControl
    {
        if (root is T match && string.Equals(match.Content as string, content, StringComparison.Ordinal))
            return match;

        foreach (object? child in LogicalTreeHelper.GetChildren(root))
            if (child is DependencyObject dependencyObject && FindByContent<T>(dependencyObject, content) is { } found)
                return found;

        return null;
    }

    private static T? FindByContentVisual<T>(DependencyObject root, string content) where T : ContentControl
    {
        if (root is T match && string.Equals(match.Content as string, content, StringComparison.Ordinal))
            return match;

        int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            if (FindByContentVisual<T>(System.Windows.Media.VisualTreeHelper.GetChild(root, i), content) is { } found)
                return found;
        }

        return null;
    }

    private static void SavePng(Window window, string path)
    {
        int w = (int)Math.Ceiling(window.ActualWidth);
        int h = (int)Math.Ceiling(window.ActualHeight);
        if (w <= 0 || h <= 0) return;

        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
            w, h, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(window);

        string dir = Path.GetDirectoryName(path) ?? Path.Combine(Path.GetTempPath(), "opencode", "user-ui-smoke");
        Directory.CreateDirectory(dir);
        using FileStream stream = File.Create(path);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        encoder.Save(stream);
    }

    private static void SaveSmokePng(Window window, string name) =>
        SavePng(window, Path.Combine(Path.GetTempPath(), "opencode", "user-ui-smoke", name));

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
