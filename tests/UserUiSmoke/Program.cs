using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using LTools.Core.Actions;
using LTools.Core.Link;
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
            host.Show(owner: null);
            Pump(250);

            var box = Find<TextBox>(window, "标题框")!;
            var button = Find<Button>(window, "保存")!;
            var list = Find<ListBox>(window, "列表")!;

            Check("初始值绑定到输入框", box.Text == "旧标题", box.Text);
            Check("列表条数", list.Items.Count == 2, list.Items.Count.ToString());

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

        Console.WriteLine($"通过 {_pass}，失败 {_fail}");
        return _fail == 0 ? 0 : 1;
    }

    private static T? Find<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        if (root is T match && match.Name == name) return match;

        foreach (object? child in LogicalTreeHelper.GetChildren(root))
            if (child is DependencyObject dependencyObject && Find<T>(dependencyObject, name) is { } found)
                return found;

        return null;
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
