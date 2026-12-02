using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using LTools.Core.Actions;
using LTools.Core.Link;
using LTools.Features.UserUi;

namespace LTools.Core.SelfTest;

/// <summary>
/// 用户 XAML（<c>ui.xaml</c>）：净化规则、绑定对象、状态转换。
/// </summary>
/// <remarks>
/// 自测跑在 WPF 主线程（STA）上，所以可以真的让 <see cref="UiXamlLoader"/> 解析窗口；
/// 只解析不显示，事件与宿主桥由 <c>tests/</c> 的冒烟覆盖。
/// </remarks>
internal static class UserUiSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new SelfTestCase("ui", "XAML 净化：拒绝 x:Class", RejectsClass));
        cases.Add(new SelfTestCase("ui", "XAML 净化：拒绝 x:Static", RejectsStatic));
        cases.Add(new SelfTestCase("ui", "XAML 净化：拒绝未知 clr-namespace", RejectsNamespace));
        cases.Add(new SelfTestCase("ui", "XAML 引用键扫描", FindsReferencedKeys));
        cases.Add(new SelfTestCase("ui", "XAML 加载：窗口 + 附加事件 + 主题资源", LoadsSimpleWindow));
        cases.Add(new SelfTestCase("ui", "绑定对象：属性与通知", UiObjectProperties));
        cases.Add(new SelfTestCase("ui", "状态转换：Value ⇄ 绑定对象", ValueRoundTrip));
        cases.Add(new SelfTestCase("ui", "窗口事件：按钮点击 / 文本回写", WindowPublishesEvent));
        cases.Add(new SelfTestCase("ui", "事件子动作：输入注入 / 输出收成字典", SubActionInputsAndOutputs));
    }

    private static void RejectsClass()
    {
        string? cleaned = UiXamlLoader.Sanitize(Window("x:Class=\"X\""), out string? error);
        Check.True(cleaned == null, "x:Class 不该通过");
        Check.Contains(error, "x:Class");
    }

    private static void RejectsStatic()
    {
        string? cleaned = UiXamlLoader.Sanitize(
            Window("", content: "<TextBlock Text=\"{x:Static System:DateTime.Now}\"/>"),
            out string? error);
        Check.True(cleaned == null, "x:Static 不该通过");
        Check.Contains(error, "x:Static");
    }

    private static void RejectsNamespace()
    {
        string xaml = """
            <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:sys="clr-namespace:System;assembly=System.Runtime">
                <sys:DateTime/>
            </Window>
            """;
        string? cleaned = UiXamlLoader.Sanitize(xaml, out string? error);
        Check.True(cleaned == null, "未知 clr-namespace 不该通过");
        Check.Contains(error, "clr-namespace:System");
    }

    private static void FindsReferencedKeys()
    {
        string xaml = """
            <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
                <StackPanel>
                    <TextBlock Text="{Binding 标题}"/>
                    <Button Content="{Binding Path=按钮文字}" Click="x"/>
                    <TextBlock Text="{Binding 标题}"/>
                </StackPanel>
            </Window>
            """;
        var keys = UiXamlLoader.ReferencedKeys(xaml);
        Check.True(keys.Contains("标题"), "应找到 标题");
        Check.True(keys.Contains("按钮文字"), "应找到 Path= 的键");
    }

    private static void LoadsSimpleWindow()
    {
        string xaml = """
            <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:lt="clr-namespace:LTools.Features.UserUi;assembly=LTools"
                    Title="测试" Width="320" Height="200"
                    Background="{StaticResource BgBrush}">
                <StackPanel>
                    <TextBlock Text="{Binding 标题}"/>
                    <Button x:Name="打印按钮" Content="打印" lt:Att.Action="sub:print"/>
                </StackPanel>
            </Window>
            """;

        Window? window = UiXamlLoader.Load(xaml, out string? error);
        Check.True(window != null, "应该能加载简单窗口：" + error);
        if (window == null) return;

        try
        {
            var button = FindNamed<Button>(window, "打印按钮");
            Check.True(button != null, "应该找到按钮");
            Check.Equal("sub:print", Att.GetAction(button!), "事件 DSL 应保留在附加属性上");
            Check.True(window.Background != null, "主题资源应能解析");
        }
        finally
        {
            window.Close();
        }
    }

    private static void UiObjectProperties()
    {
        var state = new Dictionary<string, Value>
        {
            ["标题"] = Value.FromText("打印助手"),
            ["数量"] = Value.FromNumber(3),
            ["图片"] = Value.FromList(new[]
            {
                Value.Object(("name", Value.FromText("a.png"))),
                Value.Object(("name", Value.FromText("b.png"))),
            }),
        };

        var root = new UiObject(state);
        PropertyDescriptorCollection properties = TypeDescriptor.GetProperties(root);
        Check.Equal("打印助手", properties["标题"]?.GetValue(root), "文本属性");
        Check.Equal(3d, properties["数量"]?.GetValue(root), "数字属性");

        var list = properties["图片"]?.GetValue(root) as UiList;
        Check.True(list != null, "列表应转成 UiList");
        Check.Equal(2, list!.Count, "列表元素数");
        var first = list[0] as UiObject;
        Check.Equal("a.png", TypeDescriptor.GetProperties(first!)["name"]?.GetValue(first!), "列表元素的属性");

        bool notified = false;
        root.PropertyChanged += (_, args) => notified |= args.PropertyName == "标题";
        root.Set("标题", "改过");
        Check.True(notified, "改值应发 PropertyChanged");
        Check.Equal("改过", properties["标题"]?.GetValue(root), "属性读到新值");
    }

    private static void ValueRoundTrip()
    {
        Value original = Value.Object(
            ("标题", Value.FromText("a")),
            ("数量", Value.FromNumber(2)),
            ("开关", Value.FromBool(true)),
            ("列表", Value.FromList(new[] { Value.FromText("x"), Value.FromNumber(9) })));

        object? clr = UiValueMap.ToClr(original);
        Value back = UiValueMap.ToValue(clr);
        Check.Equal(ValueKind.@object, back.Kind, "对象往返仍是对象");
        Check.Equal("a", back.Members["标题"].AsText(), "文本往返");
        Check.Equal(2d, back.Members["数量"].AsNumber(), "数字往返");
        Check.True(back.Members["开关"].AsBool(), "布尔往返");
        Check.Equal(2, back.Members["列表"].AsList().Count, "列表往返");
    }

    private static void SubActionInputsAndOutputs()
    {
        var program = new ActionProgram();
        var sub = new SubActionDef { Id = "echo", Name = "回声" };
        sub.Variables.Add(new VariableDef
        {
            Key = "title", Type = ValueKind.text, Direction = VariableDirection.input,
        });
        sub.Variables.Add(new VariableDef
        {
            Key = "echo", Type = ValueKind.text, Direction = VariableDirection.output,
        });
        sub.Steps.Add(Step.Of("flow.set").WithText("name", "echo").WithVar("value", "title"));
        program.SubActions.Add(sub);

        var state = new ActionRunState(new ActionRunOptions(), program);
        var engine = new ActionEngine();

        Dictionary<string, Value> outputs = engine.RunSubActionWithInputs(state, "echo",
            new Dictionary<string, Value> { ["title"] = Value.FromText("点了一下") });

        Check.Equal("点了一下", outputs["echo"].AsText(), "输出变量应带回结果");
    }

    private static void WindowPublishesEvent()
    {
        string xaml = """
            <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:lt="clr-namespace:LTools.Features.UserUi;assembly=LTools"
                    Title="事件测试" Width="320" Height="200">
                <StackPanel>
                    <TextBox x:Name="标题框" Text="{Binding 标题, UpdateSourceTrigger=PropertyChanged}"/>
                    <Button x:Name="打印按钮" Content="打印" lt:Att.Action="sub:print"/>
                </StackPanel>
            </Window>
            """;

        Window? window = UiXamlLoader.Load(xaml, out string? error);
        Check.True(window != null, "窗口应能加载：" + error);
        if (window == null) return;

        var request = new UiWindowOpenRequest("s1", "k", xaml,
            new Dictionary<string, Value> { ["标题"] = Value.FromText("旧") });

        var host = new UiXamlHostWindow(window, request);
        UiWindowEvent? captured = null;
        void OnPublished(UiWindowEvent windowEvent) => captured = windowEvent;

        UiXamlHost.Published += OnPublished;
        try
        {
            var button = FindNamed<Button>(window, "打印按钮");
            Check.True(button != null, "应找到按钮");
            button!.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, button));

            Check.True(captured != null, "点击应发出窗口事件");
            Check.Equal("sub:print", captured!.Action, "事件 DSL");
            Check.Equal("打印按钮", captured.Control, "控件名");
            Check.Equal("click", captured.Kind, "事件类型");
            Check.Equal("旧", captured.State!["标题"].AsText(), "事件应带上整份状态");
        }
        finally
        {
            UiXamlHost.Published -= OnPublished;
            host.Close("test");
        }
    }

    // ============ 小工具 ============

    private static string Window(string extra, string content = "", string? extraNs = null) => $"""
        <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                {extraNs ?? ""} {extra}>
            {content}
        </Window>
        """;

    private static T? FindNamed<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        if (root is T match && match.Name == name) return match;

        foreach (object? child in LogicalTreeHelper.GetChildren(root))
            if (child is DependencyObject dependencyObject && FindNamed<T>(dependencyObject, name) is { } found)
                return found;

        return null;
    }
}
