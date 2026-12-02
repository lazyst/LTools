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
        cases.Add(new SelfTestCase("ui", "XAML 净化：拒绝外部资源字典", RejectsExternalDictionary));
        cases.Add(new SelfTestCase("ui", "XAML 引用键扫描", FindsReferencedKeys));
        cases.Add(new SelfTestCase("ui", "XAML 加载：窗口 + 附加事件 + 主题资源", LoadsSimpleWindow));
        cases.Add(new SelfTestCase("ui", "绑定对象：属性与通知", UiObjectProperties));
        cases.Add(new SelfTestCase("ui", "状态转换：Value ⇄ 绑定对象", ValueRoundTrip));
        cases.Add(new SelfTestCase("ui", "窗口事件：按钮点击 / 文本回写", WindowPublishesEvent));
        cases.Add(new SelfTestCase("ui", "事件子动作：输入注入 / 输出收成字典", SubActionInputsAndOutputs));
        cases.Add(new SelfTestCase("ui", "组件库：Card / Badge / ImageList 能加载", LoadsUiKit));
        cases.Add(new SelfTestCase("ui", "MCP：ltools_ui_preview 离屏出图", PreviewToolRenders));
        cases.Add(new SelfTestCase("ui", "知识包：ui.md 写了组件与预览工具", UiKnowledgeExists));
        cases.Add(new SelfTestCase("ui", "样张：图片打印助手能通过校验", SampleActionIsValid));
        cases.Add(new SelfTestCase("ui", "校验：XAML 里的 sub: 引用必须存在", XamlReferencesAreChecked));
        cases.Add(new SelfTestCase("ui", "校验：XAML 写坏会报出来", BrokenXamlIsReported));
        cases.Add(new SelfTestCase("ui", "动作内子动作：改 id 同步引用", RenamesLocalReferences));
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

    private static void RejectsExternalDictionary()
    {
        string xaml = """
            <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
                <Window.Resources>
                    <ResourceDictionary Source="pack://application:,,,/Evil;component/Themes/Evil.xaml"/>
                </Window.Resources>
            </Window>
            """;
        string? cleaned = UiXamlLoader.Sanitize(xaml, out string? error);
        Check.True(cleaned == null, "外部资源字典不该通过");
        Check.Contains(error, "资源字典");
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

    private static void XamlReferencesAreChecked()
    {
        var program = new ActionProgram { Id = "xaml-check", Name = "XAML 校验" };
        program.Steps.Add(Step.Of("ui.xaml").WithText("xaml",
            "<Window xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
            "xmlns:lt=\"clr-namespace:LTools.Features.UserUi;assembly=LTools\">" +
            "<Button lt:Att.Action=\"sub:print\"/></Window>"));

        var result = LTools.Core.Actions.ActionValidator.Validate(program);
        string messages = string.Join("；", result.Issues.Select(i => i.Message));
        Check.True(!result.Ok, "缺失的 sub: 引用应报错");
        Check.Contains(messages, "sub:print");

        // 附加属性在 XML 里的名字是整体「Att.Action」，扫描器不能只认「Action」。
        var references = UiXamlLoader.ActionReferences(program.Steps[0].In["xaml"].Literal.AsText());
        Check.Equal(1, references.Count, "扫描器应找到一条事件 DSL");
        Check.Equal("sub:print", references.FirstOrDefault(), "扫描器应拿到事件值");
    }

    private static void BrokenXamlIsReported()
    {
        var program = new ActionProgram { Id = "xaml-bad", Name = "XAML 写坏" };
        program.Steps.Add(Step.Of("ui.xaml").WithText("xaml", "<Window><Grid></Window>"));

        var result = LTools.Core.Actions.ActionValidator.Validate(program);
        string messages = string.Join("；", result.Issues.Select(i => i.Message));
        Check.True(!result.Ok, "坏 XAML 应报错");
        Check.Contains(messages, "XAML");
    }

    private static void RenamesLocalReferences()
    {
        var program = new ActionProgram { Id = "rename-test", Name = "改名" };
        program.SubActions.Add(new SubActionDef { Id = "print", Name = "打印" });
        program.Steps.Add(Step.Of("sub.run").WithText("subAction", "print"));
        program.Steps.Add(Step.Of("ui.xaml")
            .WithText("tickAction", "sub:print")
            .WithText("xaml",
                "<Window xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
                "xmlns:lt=\"clr-namespace:LTools.Features.UserUi;assembly=LTools\">" +
                "<Button lt:Att.Action=\"sub:print\"/></Window>"));

        int refs = LocalSubActionRename.Apply(program, "print", "print2");
        Check.Equal(3, refs, "三处引用都要改");
        Check.Equal("print2", program.Steps[0].In["subAction"].Literal.AsText(), "sub.run 改到新 id");
        Check.Equal("print2", program.Steps[1].In["tickAction"].Literal.AsText(), "tickAction 去掉 sub: 前缀改新 id");
        Check.Contains(program.Steps[1].In["xaml"].Literal.AsText(), "sub:print2");
        Check.NotContains(program.Steps[1].In["xaml"].Literal.AsText(), "sub:print\"");
    }

    private static void SampleActionIsValid()
    {
        string? file = FindSample();
        if (file == null)
        {
            Check.Note("没有找到 docs/samples/图片打印助手/action.json，跳过样张校验");
            return;
        }

        var dto = System.Text.Json.JsonSerializer.Deserialize<LTools.Features.ActionDto>(
            System.IO.File.ReadAllText(file), LTools.Config.ConfigBundle.Options);
        Check.True(dto != null, "样张 JSON 应能读取");
        if (dto == null) return;

        Check.Equal("图片打印助手", dto.Name, "样张名称");
        Check.True(dto.Program != null, "样张应有动作体");
        if (dto.Program == null) return;

        Check.True(dto.Program.SubActions.Count >= 9, "样张应有动作内子动作");
        Check.True(dto.Program.Steps.Any(s => s.Unit == "ui.xaml"), "样张应包含 ui.xaml 步骤");

        var validation = LTools.Core.Actions.ActionValidator.Validate(dto.Program);
        string errors = string.Join("；", validation.Issues
            .Where(i => i.Severity == LTools.Core.Actions.IssueSeverity.error)
            .Select(i => $"{i.Label}: {i.Message}"));
        Check.True(validation.Ok, "样张应通过校验：" + errors);
    }

    private static string? FindSample()
    {
        string? dir = AppContext.BaseDirectory;
        for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
        {
            string candidate = System.IO.Path.Combine(dir, "docs", "samples", "图片打印助手", "action.json");
            if (System.IO.File.Exists(candidate)) return candidate;
            dir = System.IO.Path.GetDirectoryName(dir.TrimEnd(System.IO.Path.DirectorySeparatorChar));
        }

        return null;
    }

    private static void UiKnowledgeExists()
    {
        string text = LTools.Core.Ai.KnowledgePack.Read("ui");
        Check.Contains(text, "ltools_ui_preview");
        Check.Contains(text, "ui:Card");
        Check.Contains(text, "sub:");
    }

    private static void PreviewToolRenders()
    {
        const string xaml = """
            <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:ui="clr-namespace:LTools.UiKit;assembly=LTools.Ui"
                    Title="预览工具" Width="420" Height="260">
                <ui:Card Header="示例">
                    <StackPanel>
                        <TextBlock Text="{Binding 标题}"/>
                        <ui:Badge Tone="success">已完成</ui:Badge>
                    </StackPanel>
                </ui:Card>
            </Window>
            """;

        ModelContextProtocol.Protocol.CallToolResult result =
            LTools.Core.Ai.AiToolHandlers.UiPreview(xaml, null);

        Check.False(result.IsError == true, "预览工具应成功");
        Check.True(result.Content.Count >= 2, "回执应带文本 + 图片");
    }

    private static void LoadsUiKit()
    {
        string xaml = """
            <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:ui="clr-namespace:LTools.UiKit;assembly=LTools.Ui"
                    Title="组件库" Width="480" Height="360">
                <ui:Card Header="图片">
                    <StackPanel>
                        <ui:Badge Tone="success">已完成</ui:Badge>
                        <ui:Toolbar>
                            <Button Content="打印"/>
                            <Button Content="取消"/>
                        </ui:Toolbar>
                        <ui:ImageList ItemsSource="{Binding 图片}" Height="120"/>
                    </StackPanel>
                </ui:Card>
            </Window>
            """;

        Window? window = UiXamlLoader.Load(xaml, out string? error);
        Check.True(window != null, "组件库 XAML 应能加载：" + error);
        if (window == null) return;

        try
        {
            var card = FindType<LTools.UiKit.Card>(window);
            Check.True(card != null, "应能找到 Card");
            card!.Measure(new Size(480, 360));
            Check.True(card.Template != null, "Card 应套上默认样式");
            Check.True(FindType<LTools.UiKit.Badge>(window) != null, "应能找到 Badge");
            Check.True(FindType<LTools.UiKit.ImageList>(window) != null, "应能找到 ImageList");
        }
        finally
        {
            window.Close();
        }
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

    private static T? FindType<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match) return match;

        foreach (object? child in LogicalTreeHelper.GetChildren(root))
            if (child is DependencyObject dependencyObject && FindType<T>(dependencyObject) is { } found)
                return found;

        return null;
    }
}
