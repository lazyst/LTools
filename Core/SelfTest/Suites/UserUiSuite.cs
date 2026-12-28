using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LTools.Core.Actions;
using LTools.Views.Controls;
using LTools.Core.Ai;
using LTools.Core.Link;
using LTools.Features.UserUi;
using LTools.Features.Units.Ui;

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
        cases.Add(new SelfTestCase("ui", "XAML 资源：Window.Resources 隐式 Style / DataTemplate / 转换器", LoadsImplicitWindowResources));
        cases.Add(new SelfTestCase("ui", "XAML 资源：显式 ResourceDictionary 合并主题且保留用户资源", LoadsExplicitResourceDictionary));
        cases.Add(new SelfTestCase("ui", "XAML 资源：已手动合并主题不重复注入", KeepsManualThemeMerge));
        cases.Add(new SelfTestCase("ui", "XAML 安全：拒绝 WebBrowser / Frame / MediaElement / Hyperlink", RejectsDangerousElements));
        cases.Add(new SelfTestCase("ui", "XAML 安全：拒绝远程 / 文件 URI", RejectsRemoteUris));
        cases.Add(new SelfTestCase("ui", "XAML 安全：拒绝超过 512 KB 的 XAML", RejectsOversizedXaml));
        cases.Add(new SelfTestCase("ui", "XAML 安全：合法绑定 / ui 控件 / 主题样式仍通过", AllowsNormalMarkup));
        cases.Add(new SelfTestCase("ui", "用户窗口样式：TabControl / TabItem / RadioButton / ProgressBar 默认样式", DefaultStylesApply));
        cases.Add(new SelfTestCase("ui", "组件库：Switch / Callout 样式与属性", SwitchCalloutStyles));
        cases.Add(new SelfTestCase("ui", "组件库：Icon 字形字体回退（Fluent → MDL2）", IconFontFallback));
        cases.Add(new SelfTestCase("ui", "附加属性：Placeholder 传递 / DragMove 挂接与交互控件判断", AttachedProperties));
        cases.Add(new SelfTestCase("ui", "XAML 模板：每份可净化 / 加载 / 校验（占位 sub 可解析）", TemplatesLoadAndValidate));
        cases.Add(new SelfTestCase("ui", "XAML 模板：每份都能离屏渲染出图", TemplatesPreviewRender));
        cases.Add(new SelfTestCase("ui", "XAML 引用键扫描", FindsReferencedKeys));
        cases.Add(new SelfTestCase("ui", "XAML 加载：窗口 + 附加事件 + 主题资源", LoadsSimpleWindow));
        cases.Add(new SelfTestCase("ui", "绑定对象：属性与通知", UiObjectProperties));
        cases.Add(new SelfTestCase("ui", "状态转换：Value ⇄ 绑定对象", ValueRoundTrip));
        cases.Add(new SelfTestCase("ui", "状态补丁：列表原地同步，不换实例", MergeKeepsList));
        cases.Add(new SelfTestCase("ui", "CropBox：拖框写回绑定的字符串", CropBoxWritesBack));
        cases.Add(new SelfTestCase("ui", "CropBox：整图时拖动是重新框选", CropBoxHitTest));
        cases.Add(new SelfTestCase("ui", "窗口事件：按钮点击 / 文本回写", WindowPublishesEvent));
        cases.Add(new SelfTestCase("ui", "事件子动作：输入注入 / 输出收成字典", SubActionInputsAndOutputs));
        cases.Add(new SelfTestCase("ui", "组件库：Card / Badge / ImageList 能加载", LoadsUiKit));
        cases.Add(new SelfTestCase("ui", "MCP：ltools_ui_preview 离屏出图", PreviewToolRenders));
        cases.Add(new SelfTestCase("ui", "知识包：skills/ui 写了组件与预览工具", UiKnowledgeExists));
        cases.Add(new SelfTestCase("ui", "ui.form：字段声明 / 类型 / 取消语义", FormFields));
        cases.Add(new SelfTestCase("ui", "样张：图片打印助手能通过校验", SampleActionIsValid));
        cases.Add(new SelfTestCase("ui", "校验：XAML 里的 sub: 引用必须存在", XamlReferencesAreChecked));
        cases.Add(new SelfTestCase("ui", "校验：XAML 写坏会报出来", BrokenXamlIsReported));
        cases.Add(new SelfTestCase("ui", "键盘事件：Ctrl+V 写成可比较的文本", DescribesKeys));
        cases.Add(new SelfTestCase("ui", "窗口事件：uiFiles / uiKey 注入", InjectsEventPayload));
        cases.Add(new SelfTestCase("ui", "样张：拖入与 Ctrl+V 都有子动作", SampleHasDropAndPaste));
        cases.Add(new SelfTestCase("ui", "样张：旋转子动作能跑通", SampleRotateRuns));
        cases.Add(new SelfTestCase("ui", "样张：裁剪子动作与空选区提示", SampleCropRuns));
        cases.Add(new SelfTestCase("ui", "窗口事件：宿主的改值先进子动作", EventStateFeedsSubAction));
        cases.Add(new SelfTestCase("ui", "事件队列：合并、tick 让路、上限、show 等待", EventQueueRules));
        cases.Add(new SelfTestCase("ui", "动作结束后事件仍能跑（令牌不跟着动作释放）", EventsAfterActionFinished));
        cases.Add(new SelfTestCase("ui", "动作内子动作：改 id 同步引用", RenamesLocalReferences));
        cases.Add(new SelfTestCase("ui", "ui.xaml：sub: 与 tickAction 接受动作内名字", XamlAcceptsLocalNames));
        cases.Add(new SelfTestCase("ui", "ui.xaml：动作内同名子动作报歧义而不是猜", XamlAmbiguousName));
        cases.Add(new SelfTestCase("ui", "ui.xaml：改名字同步按名字写的引用", RenamesNameReferences));
        cases.Add(new SelfTestCase("ui", "ui.xaml：xamlFile 相对资源根 / 文件优先 / 两者都空", XamlFile));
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

    private static void LoadsImplicitWindowResources()
    {
        string xaml = """
            <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:ui="clr-namespace:LTools.UiKit;assembly=LTools.Ui"
                    Title="隐式资源" Width="400" Height="280"
                    Background="{DynamicResource BgBrush}">
                <Window.Resources>
                    <BooleanToVisibilityConverter x:Key="B2V"/>
                    <Style x:Key="TitleStyle" TargetType="TextBlock">
                        <Setter Property="Foreground" Value="{StaticResource TextBrush}"/>
                        <Setter Property="FontSize" Value="18"/>
                    </Style>
                    <DataTemplate x:Key="RowTemplate">
                        <TextBlock Text="{Binding name}"
                                   Foreground="{StaticResource SecondaryTextBrush}"/>
                    </DataTemplate>
                </Window.Resources>
                <StackPanel>
                    <TextBlock x:Name="标题" Style="{StaticResource TitleStyle}" Text="你好"/>
                    <ListBox x:Name="列表" ItemTemplate="{StaticResource RowTemplate}"
                             Visibility="{Binding 显示, Converter={StaticResource B2V}}">
                        <ListBoxItem Content="a"/>
                    </ListBox>
                    <ui:Card x:Name="卡片" Header="卡片">
                        <TextBlock Text="{Binding 标题}"/>
                    </ui:Card>
                </StackPanel>
            </Window>
            """;

        Window? window = UiXamlLoader.Load(xaml, out string? error);
        Check.True(window != null, "隐式 Window.Resources 应能加载：" + error);
        if (window == null) return;

        try
        {
            var title = FindNamed<TextBlock>(window, "标题");
            Check.True(title != null && Math.Abs(title.FontSize - 18) < 0.01,
                "本地 Style 应生效（FontSize=18）");
            Check.True(title?.Foreground != null, "本地 Style 里的主题 StaticResource 应解析");
            var list = FindNamed<ListBox>(window, "列表");
            Check.True(list?.ItemTemplate != null, "本地 DataTemplate 应可用");
            Check.True(list?.GetBindingExpression(UIElement.VisibilityProperty) != null,
                "本地转换器应可被 Binding 引用");
            var card = FindNamed<LTools.UiKit.Card>(window, "卡片");
            card?.Measure(new Size(400, 280));
            Check.True(card?.Template != null, "主题 UiKit 模板仍应生效");
            Check.Equal(2, window.Resources.MergedDictionaries.Count, "注入后应合并 Modern + Ui 两份主题");
        }
        finally
        {
            window.Close();
        }
    }

    private static void LoadsExplicitResourceDictionary()
    {
        string xaml = """
            <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Title="显式字典" Width="320" Height="200">
                <Window.Resources>
                    <ResourceDictionary>
                        <ResourceDictionary.MergedDictionaries>
                            <ResourceDictionary Source="pack://application:,,,/LTools.Ui;component/Themes/Ui.xaml"/>
                        </ResourceDictionary.MergedDictionaries>
                        <Style x:Key="TitleStyle" TargetType="TextBlock">
                            <Setter Property="Foreground" Value="{StaticResource TextBrush}"/>
                        </Style>
                    </ResourceDictionary>
                </Window.Resources>
                <TextBlock x:Name="标题" Style="{StaticResource TitleStyle}" Text="显式"/>
            </Window>
            """;

        Window? window = UiXamlLoader.Load(xaml, out string? error);
        Check.True(window != null, "显式 ResourceDictionary 应能加载：" + error);
        if (window == null) return;

        try
        {
            Check.True(FindNamed<TextBlock>(window, "标题")?.Foreground != null,
                "显式字典里的本地 Style 与主题资源应生效");
            Check.Equal(2, window.Resources.MergedDictionaries.Count,
                "已手动合并 Ui 时只补 Modern，不重复");
            Check.True(window.Resources.Contains("TitleStyle"), "用户资源键应保留");
            var sources = window.Resources.MergedDictionaries
                .Select(dict => dict.Source?.ToString() ?? "").ToList();
            Check.Equal(1, sources.Count(source => source.EndsWith("Modern.xaml", StringComparison.OrdinalIgnoreCase)),
                "Modern 合并一次");
            Check.Equal(1, sources.Count(source => source.EndsWith("Ui.xaml", StringComparison.OrdinalIgnoreCase)),
                "Ui 合并一次");
        }
        finally
        {
            window.Close();
        }
    }

    private static void KeepsManualThemeMerge()
    {
        string xaml = """
            <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Title="手动合并" Width="320" Height="200">
                <Window.Resources>
                    <ResourceDictionary>
                        <ResourceDictionary.MergedDictionaries>
                            <ResourceDictionary Source="pack://application:,,,/LTools;component/Themes/Modern.xaml"/>
                            <ResourceDictionary Source="pack://application:,,,/LTools.Ui;component/Themes/Ui.xaml"/>
                        </ResourceDictionary.MergedDictionaries>
                        <Style x:Key="TitleStyle" TargetType="TextBlock">
                            <Setter Property="Foreground" Value="{StaticResource TextBrush}"/>
                        </Style>
                    </ResourceDictionary>
                </Window.Resources>
                <TextBlock x:Name="标题" Style="{StaticResource TitleStyle}" Text="手动"/>
            </Window>
            """;

        Window? window = UiXamlLoader.Load(xaml, out string? error);
        Check.True(window != null, "手动合并主题的窗口应能加载：" + error);
        if (window == null) return;

        try
        {
            Check.Equal(2, window.Resources.MergedDictionaries.Count,
                "已手动合并两份主题时不再追加");
            Check.True(window.Resources.Contains("TitleStyle"), "用户本地资源应保留");
            Check.True(FindNamed<TextBlock>(window, "标题")?.Foreground != null,
                "用户本地 Style 仍能引用主题 StaticResource");
        }
        finally
        {
            window.Close();
        }
    }

    private static void RejectsDangerousElements()
    {
        foreach (string element in new[] { "WebBrowser", "Frame", "MediaElement", "Hyperlink" })
        {
            string xaml = $"""
                <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
                    <{element}/>
                </Window>
                """;
            string? cleaned = UiXamlLoader.Sanitize(xaml, out string? error);
            Check.True(cleaned == null, $"<{element}> 不该通过");
            Check.Contains(error, element);
        }
    }

    private static void RejectsRemoteUris()
    {
        foreach (string source in new[]
                 {
                     "https://example.com/a.png",
                     "http://example.com/a.png",
                     "file:///C:/secret.png",
                     "\\\\server\\share\\a.png",
                     "//server/share/a.png",
                 })
        {
            string xaml = $"""
                <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
                    <Image Source="{source}"/>
                </Window>
                """;
            string? cleaned = UiXamlLoader.Sanitize(xaml, out string? error);
            Check.True(cleaned == null, $"远程 / 文件 URI 不该通过：{source}");
            Check.Contains(error, "URI");
        }
    }

    private static void RejectsOversizedXaml()
    {
        string huge = "<Window xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\">"
            + "<StackPanel>" + new string(' ', 512 * 1024 + 1) + "</StackPanel></Window>";
        string? cleaned = UiXamlLoader.Sanitize(huge, out string? error);
        Check.True(cleaned == null, "超过 512 KB 的 XAML 不该通过");
        Check.Contains(error, "512 KB");
        Check.Contains(error, "来源");
    }

    private static void AllowsNormalMarkup()
    {
        string xaml = """
            <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:lt="clr-namespace:LTools.Features.UserUi;assembly=LTools"
                    xmlns:ui="clr-namespace:LTools.UiKit;assembly=LTools.Ui"
                    Title="合法标记" Width="420" Height="320">
                <StackPanel Margin="12">
                    <TextBlock Text="{Binding 标题}"/>
                    <Button Content="确认" lt:Att.Action="sub:确认"/>
                    <ui:Card Header="卡片">
                        <RadioButton Content="选项" IsChecked="{Binding 选项}"/>
                    </ui:Card>
                    <TabControl>
                        <TabItem Header="页">
                            <ProgressBar Minimum="0" Maximum="100" Value="{Binding 进度}"/>
                        </TabItem>
                    </TabControl>
                </StackPanel>
            </Window>
            """;
        string? cleaned = UiXamlLoader.Sanitize(xaml, out string? error);
        Check.True(cleaned != null, "合法 XAML 应通过：" + error);
        if (cleaned == null) return;
        Window? window = UiXamlLoader.Load(xaml, out error);
        Check.True(window != null, "合法 XAML 应能加载：" + error);
        window?.Close();
    }

    private static void DefaultStylesApply()
    {
        string xaml = """
            <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:lt="clr-namespace:LTools.Features.UserUi;assembly=LTools"
                    Title="默认样式" Width="460" Height="320">
                <StackPanel Margin="12">
                    <TabControl x:Name="页签" SelectedIndex="0" lt:Att.Action="sub:切换">
                        <TabItem x:Name="第一页" Header="常规">
                            <StackPanel Margin="8">
                                <RadioButton x:Name="单选" Content="选项 A" IsChecked="True"/>
                                <ProgressBar x:Name="进度" Minimum="0" Maximum="100" Value="42" Margin="0,8,0,0"/>
                            </StackPanel>
                        </TabItem>
                        <TabItem Header="高级">
                            <TextBlock Text="高级设置"/>
                        </TabItem>
                    </TabControl>
                </StackPanel>
            </Window>
            """;

        Window? window = UiXamlLoader.Load(xaml, out string? error);
        Check.True(window != null, "默认样式窗口应能加载：" + error);
        if (window == null) return;

        try
        {
            window.Measure(new Size(460, 320));
            window.Arrange(new Rect(0, 0, 460, 320));
            window.UpdateLayout();

            var tab = FindNamed<TabControl>(window, "页签");
            var item = FindNamed<TabItem>(window, "第一页");
            var radio = FindNamed<RadioButton>(window, "单选");
            var progress = FindNamed<ProgressBar>(window, "进度");

            Check.True(tab != null, "应找到 TabControl");
            Check.True(item != null, "应找到 TabItem");
            Check.True(radio != null, "应找到 RadioButton");
            Check.True(progress != null, "应找到 ProgressBar");
            if (tab == null || item == null || radio == null || progress == null) return;

            tab.ApplyTemplate();
            item.ApplyTemplate();
            radio.ApplyTemplate();
            progress.ApplyTemplate();

            Check.True(tab.Template?.FindName("PART_SelectedContentHost", tab) != null,
                "TabControl 应套上带内容宿主的主题模板（无 Tag 也能用）");
            Check.True(tab.Template?.FindName("HeaderPanel", tab) is System.Windows.Controls.Primitives.TabPanel,
                "TabControl 页签头应是 TabPanel");
            Check.Equal(0, tab.SelectedIndex, "TabControl 选中页可用");
            Check.True(item.Template?.FindName("Root", item) != null
                       && item.Template?.FindName("Underline", item) != null,
                "TabItem 应套上下划线页签模板");
            Check.True(radio.Template?.FindName("ring", radio) != null
                       && radio.Template?.FindName("dot", radio) != null,
                "RadioButton 应套上主题圆点模板");
            Check.True(progress.Template?.FindName("PART_Track", progress) != null
                       && progress.Template?.FindName("PART_Indicator", progress) != null,
                "ProgressBar 应套上主题进度模板");
        }
        finally
        {
            window.Close();
        }
    }

    private static void SwitchCalloutStyles()
    {
        string xaml = """
            <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:ui="clr-namespace:LTools.UiKit;assembly=LTools.Ui"
                    Title="开关与提示条" Width="420" Height="320">
                <StackPanel Margin="12">
                    <ui:Switch x:Name="开关" Content="自动保存" IsChecked="True"
                               AutomationProperties.Name="自动保存开关"/>
                    <ui:Switch x:Name="禁用开关" Content="禁用" IsEnabled="False" Margin="0,8,0,0"/>
                    <ui:Callout x:Name="提示" Tone="error" Title="保存失败" Margin="0,12,0,0">
                        <TextBlock Text="请检查路径" TextWrapping="Wrap"/>
                    </ui:Callout>
                    <ui:Callout x:Name="无标题" Tone="success" Content="已完成" Margin="0,8,0,0"/>
                </StackPanel>
            </Window>
            """;

        Window? window = UiXamlLoader.Load(xaml, out string? error);
        Check.True(window != null, "Switch / Callout 窗口应能加载：" + error);
        if (window == null) return;

        try
        {
            window.Measure(new Size(420, 320));
            window.Arrange(new Rect(0, 0, 420, 320));
            window.UpdateLayout();

            var sw = FindNamed<LTools.UiKit.Switch>(window, "开关");
            var disabled = FindNamed<LTools.UiKit.Switch>(window, "禁用开关");
            var callout = FindNamed<LTools.UiKit.Callout>(window, "提示");
            var untitled = FindNamed<LTools.UiKit.Callout>(window, "无标题");
            Check.True(sw != null, "应找到 Switch");
            Check.True(disabled != null, "应找到禁用的 Switch");
            Check.True(callout != null, "应找到 Callout");
            Check.True(untitled != null, "应找到无标题 Callout");
            if (sw == null || disabled == null || callout == null || untitled == null) return;

            sw.ApplyTemplate();
            disabled.ApplyTemplate();
            callout.ApplyTemplate();
            untitled.ApplyTemplate();

            Check.True(sw is ToggleButton, "Switch 应继承 ToggleButton（沿用勾选与事件模型）");
            Check.True(sw.Template?.FindName("Track", sw) != null
                       && sw.Template?.FindName("Thumb", sw) != null,
                "Switch 应套上圆角轨道 / 滑块模板");
            Check.True(sw.IsChecked == true, "Switch IsChecked 初值");
            Check.True(sw.Focusable && sw.IsTabStop, "Switch 应可键盘聚焦 / Tab");
            Check.Equal("自动保存开关", AutomationProperties.GetName(sw), "Switch AutomationProperties.Name");
            Check.True(!disabled.IsEnabled, "禁用态应传给 Switch");
            Check.True(disabled.Template?.FindName("Track", disabled) != null,
                "禁用的 Switch 仍应套上模板");

            Check.True(callout.Template?.FindName("Accent", callout) != null
                       && callout.Template?.FindName("Glyph", callout) != null,
                "Callout 应套上色条 / 图标模板");
            Check.Equal("保存失败", callout.Title, "Callout Title");
            Check.Equal(LTools.UiKit.BadgeTone.error, callout.Tone, "Callout Tone 复用 BadgeTone");
            Check.True(callout.Content is TextBlock, "Callout Content 应保留子元素");
            Check.True(((TextBlock?)callout.Template?.FindName("TitleText", callout))?.Visibility == Visibility.Visible,
                "有标题时 Callout 标题可见");
            Check.Equal(LTools.UiKit.BadgeTone.success, untitled.Tone, "Callout Tone=success");
            Check.Equal("", untitled.Title, "无标题 Callout");
            Check.True(((TextBlock?)untitled.Template?.FindName("TitleText", untitled))?.Visibility == Visibility.Collapsed,
                "无标题时 Callout 标题收起");
            Check.True(!callout.Focusable && !callout.IsTabStop, "Callout 是展示型控件，不进 Tab");
        }
        finally
        {
            window.Close();
        }
    }

    private static void IconFontFallback()
    {
        Check.True(LTools.UiKit.Icon.GlyphFont.Source.Contains("Segoe Fluent Icons", StringComparison.Ordinal),
            "Icon 字形字体应优先 Segoe Fluent Icons");
        Check.True(LTools.UiKit.Icon.GlyphFont.Source.Contains("Segoe MDL2 Assets", StringComparison.Ordinal),
            "Icon 字形字体应回退 Segoe MDL2 Assets");

        string xaml = """
            <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:ui="clr-namespace:LTools.UiKit;assembly=LTools.Ui"
                    Title="图标" Width="200" Height="120">
                <StackPanel>
                    <ui:Icon x:Name="图标" Glyph="&#xE8B7;" Size="32"/>
                    <ui:EmptyState x:Name="空状态" Title="空" Description="没有内容"/>
                </StackPanel>
            </Window>
            """;

        Window? window = UiXamlLoader.Load(xaml, out string? error);
        Check.True(window != null, "Icon / EmptyState 窗口应能加载：" + error);
        if (window == null) return;

        try
        {
            window.Measure(new Size(200, 120));
            window.Arrange(new Rect(0, 0, 200, 120));
            window.UpdateLayout();

            var icon = FindNamed<LTools.UiKit.Icon>(window, "图标");
            var empty = FindNamed<LTools.UiKit.EmptyState>(window, "空状态");
            Check.True(icon != null && empty != null, "应找到 Icon 与 EmptyState");
            if (icon == null || empty == null) return;

            icon.ApplyTemplate();
            empty.ApplyTemplate();
            Check.True(empty.Template?.FindName("GlyphIcon", empty) is LTools.UiKit.Icon,
                "EmptyState.Glyph 复用 ui:Icon（共享字体回退）");

            bool rendered = true;
            try
            {
                var bitmap = new RenderTargetBitmap(32, 32, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(icon);
            }
            catch
            {
                rendered = false;
            }
            Check.True(rendered, "离屏渲染 Icon 字形不抛异常");

            var typeface = new Typeface(LTools.UiKit.Icon.GlyphFont, FontStyles.Normal,
                FontWeights.Normal, FontStretches.Normal);
            var formatted = new FormattedText("\uE8B7", System.Globalization.CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight, typeface, 16, Brushes.Black, 1.0);
            Check.True(formatted.Width > 0 && formatted.Height > 0, "回退字体族能排版字形");
        }
        finally
        {
            window.Close();
        }
    }

    private static void AttachedProperties()
    {
        string xaml = """
            <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:lt="clr-namespace:LTools.Features.UserUi;assembly=LTools"
                    Title="附加属性" Width="360" Height="220">
                <StackPanel>
                    <TextBox x:Name="搜索框" lt:Att.Placeholder="搜索名称" Text="{Binding 关键字}"/>
                    <Border x:Name="非输入框" lt:Att.Placeholder="忽略"/>
                    <Border x:Name="标题栏" Height="32" Background="Transparent" lt:Att.DragMove="True">
                        <Button x:Name="标题按钮" Content="标题按钮"/>
                    </Border>
                </StackPanel>
            </Window>
            """;

        Window? window = UiXamlLoader.Load(xaml, out string? error);
        Check.True(window != null, "附加属性窗口应能加载：" + error);
        if (window == null) return;

        try
        {
            var box = FindNamed<TextBox>(window, "搜索框");
            var border = FindNamed<Border>(window, "标题栏");
            var button = FindNamed<Button>(window, "标题按钮");
            Check.True(box != null && border != null && button != null, "应找到搜索框 / 标题栏 / 按钮");
            if (box == null || border == null || button == null) return;

            Check.Equal("搜索名称", Att.GetPlaceholder(box), "lt:Att.Placeholder 应保留在附加属性上");
            Check.Equal("", TextBoxPlaceholder.GetText(box), "宿主挂接前还不应设置占位");
            Check.True(Att.GetDragMove(border), "lt:Att.DragMove 应保留在附加属性上");

            var host = new UiXamlHostWindow(window,
                new UiWindowOpenRequest("attach", "attach", xaml, new Dictionary<string, Value>()));
            try
            {
                Check.Equal("搜索名称", TextBoxPlaceholder.GetText(box),
                    "宿主 Attach 应把 Placeholder 传给 TextBoxPlaceholder.Text");
            }
            finally
            {
                host.Close("attach");
            }

            Check.True(UiXamlHostWindow.IsInteractiveSource(button, border),
                "按钮上的按下不应启动窗口拖动");
            Check.False(UiXamlHostWindow.IsInteractiveSource(border, border),
                "标题栏空白处按下应允许启动窗口拖动");

            var program = new ActionProgram { Id = "placeholder", Name = "占位提示" };
            program.Steps.Add(Step.Of("ui.xaml").WithText("xaml", xaml));
            ActionValidationResult validation = ActionValidator.Validate(program);
            Check.True(validation.Issues.Any(issue => issue.Severity == IssueSeverity.warning
                                                      && issue.Message.Contains("Placeholder", StringComparison.Ordinal)
                                                      && issue.Message.Contains("Border", StringComparison.Ordinal)),
                "非 TextBox 的 Placeholder 校验应给出 warning");
        }
        finally
        {
            window.Close();
        }
    }

    private static void TemplatesLoadAndValidate()
    {
        Check.True(XamlTemplates.All.Count is >= 8 and <= 10,
            $"模板库应有 8–10 套（实际 {XamlTemplates.All.Count}）");
        Check.Equal(XamlTemplates.All.Count,
            XamlTemplates.All.Select(template => template.Id).Distinct().Count(), "模板 id 唯一");
        Check.Equal(XamlTemplates.All.Count,
            XamlTemplates.All.Select(template => template.Name).Distinct().Count(), "模板名唯一");

        foreach (XamlTemplate template in XamlTemplates.All)
        {
            Check.True(template.Name.Trim().Length > 0 && template.Description.Trim().Length > 0,
                $"模板 {template.Id} 应有名称与说明");
            string xaml = template.Xaml;
            Check.Contains(xaml, "xmlns:lt=", $"模板 {template.Id} 应带 xmlns:lt");
            Check.Contains(xaml, "DynamicResource", $"模板 {template.Id} 应用 DynamicResource 主题键");
            foreach (string banned in new[] { "x:Class", "x:Static", "mc:Ignorable", "controls:", "<Hyperlink" })
                Check.NotContains(xaml, banned, $"模板 {template.Id} 不应使用 {banned}");

            string? cleaned = UiXamlLoader.Sanitize(xaml, out string? error);
            Check.True(cleaned != null, $"模板 {template.Id} 应通过净化：" + error);
            if (cleaned == null) continue;

            Window? window = UiXamlLoader.Load(xaml, out error);
            Check.True(window != null, $"模板 {template.Id} 应能加载：" + error);
            window?.Close();

            IReadOnlyList<string> references = UiXamlLoader.ActionReferences(xaml);
            Check.True(references.Count > 0, $"模板 {template.Id} 应有占位事件");
            foreach (string action in references)
            {
                string text = action.Trim();
                Check.True(text.StartsWith("sub:", StringComparison.OrdinalIgnoreCase)
                           || text.StartsWith("close", StringComparison.OrdinalIgnoreCase)
                           || text.StartsWith("set:", StringComparison.OrdinalIgnoreCase),
                    $"模板 {template.Id} 的事件引用语法应合法：{text}");
            }

            var program = new ActionProgram { Id = "tpl-" + template.Id, Name = template.Name };
            foreach (string id in references
                         .Where(action => action.Trim().StartsWith("sub:", StringComparison.OrdinalIgnoreCase))
                         .Select(action => action.Trim()[4..].Trim())
                         .Where(id => id.Length > 0)
                         .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                program.SubActions.Add(new SubActionDef { Id = id, Name = id });
            }

            program.Steps.Add(Step.Of("ui.xaml").WithText("xaml", xaml));
            ActionValidationResult validation = ActionValidator.Validate(program);
            string issues = string.Join("；", validation.Issues
                .Where(issue => issue.Severity == IssueSeverity.error)
                .Select(issue => issue.Message));
            Check.True(validation.Ok, $"模板 {template.Id} 配齐占位子动作后应通过校验：{issues}");
        }
    }

    private static void TemplatesPreviewRender()
    {
        foreach (XamlTemplate template in XamlTemplates.All)
        {
            ModelContextProtocol.Protocol.CallToolResult result =
                LTools.Core.Ai.AiToolHandlers.UiPreview(template.Xaml, null);
            Check.False(result.IsError == true, $"模板 {template.Id} 预览应成功");
            Check.True(result.Content.Count >= 2, $"模板 {template.Id} 预览应回传文本 + 图片");
        }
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

    private static void CropBoxWritesBack()
    {
        var state = new UiObject(new Dictionary<string, Value>
        {
            ["裁剪"] = Value.FromText("0,0,1,1"),
        });

        var box = new LTools.UiKit.CropBox { DataContext = state };
        System.Windows.Data.BindingOperations.SetBinding(box, LTools.UiKit.CropBox.CropProperty,
            new System.Windows.Data.Binding("裁剪") { Mode = System.Windows.Data.BindingMode.TwoWay });

        // 拖框时控件给 Crop 赋新值：必须走 SetCurrentValue，SetValue 会把绑定顶掉。
        box.Crop = new Rect(0.1, 0.2, 0.5, 0.4);

        string text = state.Get("裁剪") as string ?? "";
        Check.True(text != "0,0,1,1", "拖框后绑定的字符串应更新（当前：" + text + "）");
        Check.True(System.Windows.Data.BindingOperations.IsDataBound(box,
            LTools.UiKit.CropBox.CropProperty), "Crop 的绑定不该被清掉");
    }

    private static void CropBoxHitTest()
    {
        var image = new Rect(0, 0, 200, 100);
        Check.Equal(LTools.UiKit.CropBox.DragMode.Create,
            LTools.UiKit.CropBox.HitTestCrop(new Point(100, 50), image, image),
            "整图裁剪点中间应重新框选（否则第一次拖拽永远没反应）");

        var half = new Rect(40, 20, 60, 40);
        Check.Equal(LTools.UiKit.CropBox.DragMode.Move,
            LTools.UiKit.CropBox.HitTestCrop(new Point(70, 40), half, image), "已有选区里拖动应移动");
        Check.Equal(LTools.UiKit.CropBox.DragMode.TopLeft,
            LTools.UiKit.CropBox.HitTestCrop(new Point(41, 21), half, image), "角上应缩放");
    }

    private static void MergeKeepsList()
    {
        var root = new UiObject(new Dictionary<string, Value>
        {
            ["图片"] = Value.FromList(new[] { Value.FromText("a.png"), Value.FromText("b.png") }),
            ["当前下标"] = Value.FromNumber(0),
        });

        var list = root.Get("图片") as UiList;
        Check.True(list != null, "列表应转成 UiList");

        root.Merge(new Dictionary<string, Value>
        {
            ["图片"] = Value.FromList(new[] { Value.FromText("a2.png"), Value.FromText("b.png") }),
            ["当前下标"] = Value.FromNumber(0),
        });

        Check.True(ReferenceEquals(list, root.Get("图片")), "补丁不该换掉列表实例（否则 ItemsSource 重建）");
        Check.Equal("a2.png", list![0] as string, "变化项原地替换");
        Check.Equal("b.png", list[1] as string, "没变的项保持原值");
        Check.Equal(2, list.Count, "长度不变");

        root.Merge(new Dictionary<string, Value>
        {
            ["图片"] = Value.FromList(new[] { Value.FromText("a2.png") }),
        });

        Check.True(ReferenceEquals(list, root.Get("图片")), "变短也不换实例");
        Check.Equal(1, list.Count, "多余项删掉");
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

    private static void DescribesKeys()
    {
        Check.Equal("Ctrl+V", UiKeyText.Describe(Key.V, ModifierKeys.Control), "Ctrl+V");
        Check.Equal("Ctrl+Shift+S",
            UiKeyText.Describe(Key.S, ModifierKeys.Control | ModifierKeys.Shift), "修饰键顺序固定");
        Check.Equal("F5", UiKeyText.Describe(Key.F5, ModifierKeys.None), "无修饰键只有键名");
    }

    private static void InjectsEventPayload()
    {
        var windowEvent = new UiWindowEvent("s", "drop", null, "sub:addFiles", null, -1,
            new List<string> { @"C:\a.png" }, null, "Ctrl+V");
        Dictionary<string, Value> injected = UiXamlSession.Injected(windowEvent);

        Check.Equal(1, injected["uiFiles"].AsList().Count, "uiFiles 原样");
        Check.Equal(@"C:\a.png", injected["uiFiles"].AsList()[0].AsText(), "uiFiles 路径");
        Check.Equal("Ctrl+V", injected["uiKey"].AsText(), "uiKey 原样");
        Check.Equal("drop", injected["uiKind"].AsText(), "uiKind 原样");
    }

    private static void SampleHasDropAndPaste()
    {
        string? file = FindSample();
        if (file == null)
        {
            Check.Note("没有找到样张，跳过拖入 / 粘贴检查");
            return;
        }

        var dto = System.Text.Json.JsonSerializer.Deserialize<LTools.Features.ActionDto>(
            System.IO.File.ReadAllText(file), LTools.Config.ConfigBundle.Options);
        ActionProgram? program = dto?.Program;
        Check.True(program != null, "样张应有动作体");
        if (program == null) return;

        var ids = program.SubActions.Select(sub => (sub.Id ?? "").Trim()).ToList();
        Check.True(ids.Contains("addFiles"), "拖入要有 addFiles 子动作");
        Check.True(ids.Contains("paste"), "Ctrl+V 要有 paste 子动作");

        Step? uiStep = program.Steps.FirstOrDefault(s => s.Unit == "ui.xaml");
        string xaml = uiStep != null && uiStep.In.TryGetValue("xaml", out StepArg? arg)
            ? arg.Literal.AsText()
            : "";
        Check.Contains(xaml, "lt:Att.Event=\"drop\"");
        Check.Contains(xaml, "lt:Att.Event=\"keydown\"");
        Check.Contains(xaml, "sub:addFiles");
        Check.Contains(xaml, "sub:paste");
    }

    private static void SampleRotateRuns()
    {
        string? file = FindSample();
        if (file == null)
        {
            Check.Note("没有找到样张，跳过旋转检查");
            return;
        }

        var dto = System.Text.Json.JsonSerializer.Deserialize<LTools.Features.ActionDto>(
            System.IO.File.ReadAllText(file), LTools.Config.ConfigBundle.Options);
        ActionProgram? program = dto?.Program;
        Check.True(program != null, "样张应有动作体");
        if (program == null) return;

        string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
            "ltools-rotate-" + Guid.NewGuid().ToString("N")[..8]);
        System.IO.Directory.CreateDirectory(dir);

        try
        {
            string source = System.IO.Path.Combine(dir, "a.png");
            using (var mat = new OpenCvSharp.Mat(40, 20, OpenCvSharp.MatType.CV_8UC3,
                       new OpenCvSharp.Scalar(0, 0, 255)))
            {
                OpenCvSharp.Cv2.ImWrite(source, mat);
            }

            var state = new ActionRunState(new ActionRunOptions(), program);
            Dictionary<string, Value> outputs = new ActionEngine().RunSubActionWithInputs(state, "rotate",
                new Dictionary<string, Value>
                {
                    ["当前图片"] = Value.FromText(source),
                    ["图片"] = Value.FromList(new[] { Value.FromText(source) }),
                    ["当前下标"] = Value.FromNumber(0),
                });

            string rotated = outputs["图片"].AsList()[0].AsText();
            Check.True(rotated.Length > 0 && rotated != source, "列表项应换成旋转后的文件");
            Check.Equal(rotated, outputs["当前图片"].AsText(), "当前图片跟着换");
            Check.Contains(outputs["状态"].AsText(), "已旋转");
        }
        finally
        {
            try { System.IO.Directory.Delete(dir, recursive: true); } catch { /* 测试临时目录 */ }
        }
    }

    private static void SampleCropRuns()
    {
        string? file = FindSample();
        if (file == null)
        {
            Check.Note("没有找到样张，跳过裁剪检查");
            return;
        }

        var dto = System.Text.Json.JsonSerializer.Deserialize<LTools.Features.ActionDto>(
            System.IO.File.ReadAllText(file), LTools.Config.ConfigBundle.Options);
        ActionProgram? program = dto?.Program;
        Check.True(program != null, "样张应有动作体");
        if (program == null) return;

        string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
            "ltools-crop-" + Guid.NewGuid().ToString("N")[..8]);
        System.IO.Directory.CreateDirectory(dir);

        try
        {
            string source = System.IO.Path.Combine(dir, "a.png");
            using (var mat = new OpenCvSharp.Mat(20, 40, OpenCvSharp.MatType.CV_8UC3,
                       new OpenCvSharp.Scalar(0, 0, 255)))
            {
                OpenCvSharp.Cv2.ImWrite(source, mat);
            }

            var engine = new ActionEngine();
            var state = new ActionRunState(new ActionRunOptions(), program);

            Dictionary<string, Value> outputs = engine.RunSubActionWithInputs(state, "crop",
                new Dictionary<string, Value>
                {
                    ["当前图片"] = Value.FromText(source),
                    ["图片"] = Value.FromList(new[] { Value.FromText(source) }),
                    ["当前下标"] = Value.FromNumber(0),
                    ["裁剪"] = Value.FromText("0.5,0,0.5,1"),
                });

            Check.True(outputs["裁剪后"].AsText().Length > 0
                && System.IO.File.Exists(outputs["裁剪后"].AsText()), "裁剪应产出新文件");
            Check.Equal(outputs["裁剪后"].AsText(), outputs["图片"].AsList()[0].AsText(), "列表项换成裁剪后的文件");
            Check.Equal("0,0,1,1", outputs["裁剪"].AsText(), "裁剪后选区复位");

            // 没拖选区：给提示、直接返回，不能把整张图当成裁剪结果。
            var guardedState = new ActionRunState(new ActionRunOptions(), program);
            Dictionary<string, Value> guarded = engine.RunSubActionWithInputs(guardedState, "crop",
                new Dictionary<string, Value>
                {
                    ["当前图片"] = Value.FromText(source),
                    ["图片"] = Value.FromList(new[] { Value.FromText(source) }),
                    ["当前下标"] = Value.FromNumber(0),
                    ["裁剪"] = Value.FromText("0,0,1,1"),
                });

            Check.True(!guarded.TryGetValue("裁剪后", out Value? cropped) || cropped.AsText().Length == 0,
                "空选区不该产出裁剪文件");
            Check.Contains(guarded["状态"].AsText(), "拖出裁剪区域");
        }
        finally
        {
            try { System.IO.Directory.Delete(dir, recursive: true); } catch { /* 测试临时目录 */ }
        }
    }

    private static void EventStateFeedsSubAction()
    {
        string? file = FindSample();
        if (file == null)
        {
            Check.Note("没有找到样张，跳过事件状态检查");
            return;
        }

        var dto = System.Text.Json.JsonSerializer.Deserialize<LTools.Features.ActionDto>(
            System.IO.File.ReadAllText(file), LTools.Config.ConfigBundle.Options);
        ActionProgram? program = dto?.Program;
        Check.True(program != null, "样张应有动作体");
        if (program == null) return;

        string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
            "ltools-event-" + Guid.NewGuid().ToString("N")[..8]);
        System.IO.Directory.CreateDirectory(dir);

        try
        {
            string source = System.IO.Path.Combine(dir, "a.png");
            using (var mat = new OpenCvSharp.Mat(20, 40, OpenCvSharp.MatType.CV_8UC3,
                       new OpenCvSharp.Scalar(0, 0, 255)))
            {
                OpenCvSharp.Cv2.ImWrite(source, mat);
            }

            var engine = new ActionEngine();
            var runState = new ActionRunState(new ActionRunOptions(), program);
            var context = new StepContext(engine, runState, new VariableScope(),
                new Step { Unit = "selftest" });

            var initial = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase)
            {
                ["裁剪"] = Value.FromText("0,0,1,1"),
                ["当前图片"] = Value.FromText(source),
                ["图片"] = Value.FromList(new[] { Value.FromText(source) }),
                ["当前下标"] = Value.FromNumber(0),
                ["状态"] = Value.FromText("初始"),
            };

            var session = new UiXamlSession(context, "selftest-event", "k", initial, "");
            try
            {
                // 宿主里用户拖出选区：事件带整份状态，子动作必须读到这里的 0.5,0,0.5,1，
                // 而不是会话里开窗时的 0,0,1,1。
                var eventState = new Dictionary<string, Value>(initial, StringComparer.OrdinalIgnoreCase)
                {
                    ["裁剪"] = Value.FromText("0.5,0,0.5,1"),
                };

                session.Enqueue(new UiWindowEvent("selftest-event", "click", null, "sub:crop",
                    null, -1, null, eventState));
                Check.True(session.Drain(), "事件队列能跑空");

                Dictionary<string, Value> after = session.Snapshot();
                Check.Contains(after["状态"].AsText(), "已按选区",
                    "子动作应读到事件里的新选区（实际：" + after["状态"].AsText() + "）");
                Check.Equal("0,0,1,1", after["裁剪"].AsText(), "裁剪后选区复位");
            }
            finally
            {
                session.Stop();
            }
        }
        finally
        {
            try { System.IO.Directory.Delete(dir, recursive: true); } catch { /* 测试临时目录 */ }
        }
    }

    /// <summary>
    /// 事件队列：状态型事件合并、tick 让路、优先队列封顶、show 模式等动作结束再执行。
    /// </summary>
    private static void EventQueueRules()
    {
        var program = new ActionProgram { Id = "queue-test", Name = "队列" };
        program.SubActions.Add(new SubActionDef { Id = "noop", Name = "空" });

        var engine = new ActionEngine();

        // 用 waitForFinish 把 worker 挡在第一条点击上：后面的入队就确定地停在队列里，
        // 合并 / 优先级 / 上限都能按「队列此刻的样子」断言，不受 worker 跑得快慢影响。
        var live = new ActionRunState(new ActionRunOptions(), program);
        var context = new StepContext(engine, live, new VariableScope(), new Step { Unit = "selftest" });
        var initial = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase);
        var session = new UiXamlSession(context, "selftest-queue", "k", initial, "", waitForFinish: true);
        try
        {
            session.Enqueue(new UiWindowEvent("selftest-queue", "click", "btn", "sub:noop", null));
            Thread.Sleep(60);
            Check.Equal(0, session.Executed, "动作没结束前事件不执行");
            Check.Equal(0, session.Pending, "第一条点击已经从队列取走");

            for (int i = 0; i < 3; i++)
                session.Enqueue(new UiWindowEvent("selftest-queue", "textChanged", "box", "sub:noop",
                    Value.FromText("v" + i)));
            Check.Equal(1, session.Pending, "同一控件三次输入在队列里只剩一条");

            session.Enqueue(new UiWindowEvent("selftest-queue", "tick", null, "sub:noop", null));
            Check.Equal(2, session.Pending, "tick 单独占一个槽");

            for (int i = 0; i < UiXamlSession.MaxUrgent + 200; i++)
                session.Enqueue(new UiWindowEvent("selftest-queue", "click", "btn2", "sub:noop", null));
            Check.Equal(UiXamlSession.MaxUrgent, session.Pending - 2, "优先队列封顶在 256");
            Check.Equal(200, session.Dropped, "溢出丢掉最旧的 200 条");

            live.MarkFinished();
            Check.True(session.Drain(), "动作结束后队列能跑空");
            Check.Equal("tick", session.LastKind, "tick 让路：排在点击和输入后面最后跑");
        }
        finally
        {
            session.Stop();
        }
    }

    /// <summary>
    /// <c>show</c> 模式的窗口在动作结束之后还开着：事件子动作要能照常跑。
    /// 动作那次运行的令牌在收尾时已经 Dispose，事件必须用会话自己的令牌——否则报的是
    /// 「CancellationTokenSource has been disposed」，用户只看到红色错误框、刷新不动。
    /// </summary>
    private static void EventsAfterActionFinished()
    {
        var program = new ActionProgram { Id = "after-finish", Name = "结束后的事件" };
        var sub = new SubActionDef { Id = "bump", Name = "写一个值" };
        sub.Variables.Add(new VariableDef
        {
            Key = "n", Type = ValueKind.text, Direction = VariableDirection.output,
        });
        sub.Steps.Add(Step.Of("flow.delay").WithText("ms", "1"));
        sub.Steps.Add(Step.Of("flow.set").WithText("name", "n").WithText("value", "1"));
        program.SubActions.Add(sub);

        var engine = new ActionEngine();
        var cts = new CancellationTokenSource();
        var state = new ActionRunState(new ActionRunOptions { Token = cts.Token }, program);
        var context = new StepContext(engine, state, new VariableScope(), new Step { Unit = "selftest" });

        state.MarkFinished();   // 动作跑完了
        cts.Dispose();          // 运行收尾：动作那次运行的令牌已经释放

        var initial = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase)
        {
            ["n"] = Value.FromText("0"),
        };

        var session = new UiXamlSession(context, "selftest-after-finish", "k", initial, "",
            waitForFinish: true);
        try
        {
            session.Enqueue(new UiWindowEvent("selftest-after-finish", "click", "btn", "sub:bump",
                null));
            Check.True(session.Drain(), "动作结束后事件仍能跑空");
            Check.Equal("1", session.Snapshot()["n"].AsText(), "事件子动作的输出写回界面状态");
        }
        finally
        {
            session.Stop();
        }
    }

    private const string ActionXamlNs =
        "xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
        "xmlns:lt=\"clr-namespace:LTools.Features.UserUi;assembly=LTools\"";

    private static void XamlAcceptsLocalNames()
    {
        var program = new ActionProgram { Id = "xaml-name", Name = "按名字调用" };
        var sub = new SubActionDef { Id = "print", Name = "打印" };
        sub.Variables.Add(new VariableDef
        {
            Key = "n", Type = ValueKind.text, Direction = VariableDirection.output,
        });
        sub.Steps.Add(Step.Of("flow.set").WithText("name", "n").WithText("value", "1"));
        program.SubActions.Add(sub);
        program.Steps.Add(Step.Of("ui.xaml")
            .WithText("tickAction", "打印")
            .WithText("xaml",
                $"<Window {ActionXamlNs}><Button lt:Att.Action=\"sub:打印\"/></Window>"));

        // 子动作里的 ui.xaml 也能按名字找到同一动作的兄弟子动作（校验要带 owner 的本地清单）。
        var caller = new SubActionDef { Id = "caller", Name = "调用方" };
        caller.Steps.Add(Step.Of("ui.xaml").WithText("xaml",
            $"<Window {ActionXamlNs}><Button lt:Att.Action=\"sub:打印\"/></Window>"));
        program.SubActions.Add(caller);

        ActionValidationResult validation = ActionValidator.Validate(program);
        Check.True(validation.Ok, "动作内名字应能解析：" + string.Join("；",
            validation.Issues.Select(issue => issue.Message)));

        var engine = new ActionEngine();
        var state = new ActionRunState(new ActionRunOptions(), program);
        var context = new StepContext(engine, state, new VariableScope(), new Step { Unit = "selftest" });
        var initial = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase)
        {
            ["n"] = Value.FromText("0"),
        };
        var session = new UiXamlSession(context, "selftest-name", "k", initial, "", waitForFinish: true);
        try
        {
            state.MarkFinished();   // wait 模式：动作收尾后事件才开始跑
            session.Enqueue(new UiWindowEvent("selftest-name", "click", "btn", "sub:打印", null));
            Check.True(session.Drain(), "按名字的事件应能跑");
            Check.Equal("1", session.Snapshot()["n"].AsText(), "事件跑到了 id=print 的子动作");
        }
        finally
        {
            session.Stop();
        }
    }

    private static void XamlAmbiguousName()
    {
        var program = new ActionProgram { Id = "xaml-ambiguous", Name = "重名" };
        program.SubActions.Add(new SubActionDef { Id = "a", Name = "同名" });
        program.SubActions.Add(new SubActionDef { Id = "b", Name = "同名" });
        program.Steps.Add(Step.Of("ui.xaml").WithText("xaml",
            $"<Window {ActionXamlNs}><Button lt:Att.Action=\"sub:同名\"/></Window>"));

        ActionValidationResult validation = ActionValidator.Validate(program);
        string messages = string.Join("；", validation.Issues.Select(issue => issue.Message));
        Check.False(validation.Ok, "重名引用不能猜");
        Check.Contains(messages, "歧义", "报的是歧义");
        Check.Contains(messages, "a", "给出候选 id a");
        Check.Contains(messages, "b", "给出候选 id b");
    }

    private static void RenamesNameReferences()
    {
        var program = new ActionProgram { Id = "rename-name", Name = "改名字" };
        var def = new SubActionDef { Id = "print", Name = "打印" };
        program.SubActions.Add(def);
        program.Steps.Add(Step.Of("ui.xaml")
            .WithText("tickAction", "打印")
            .WithText("xaml",
                $"<Window {ActionXamlNs}><Button lt:Att.Action=\"sub:打印\"/>" +
                "<Button lt:Att.Action=\"sub:print\"/></Window>"));

        int changed = LocalSubActionRename.ApplyName(program, def, "打印", "导出");
        Check.Equal(2, changed, "tickAction 与 XAML 名字引用各改一处");
        Check.Equal("导出", program.Steps[0].In["tickAction"].Literal.AsText(), "tickAction 改到新名字");
        string xaml = program.Steps[0].In["xaml"].Literal.AsText();
        Check.Contains(xaml, "sub:导出", "XAML 按名字的引用改到新名字");
        Check.Contains(xaml, "sub:print", "按 id 的引用不动");
        Check.NotContains(xaml, "sub:打印", "旧名字不再出现");
    }

    private static void XamlFile()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-xamlfile-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        try
        {
            string fileXaml = $"<Window {ActionXamlNs}><TextBlock Text=\"文件\"/></Window>";
            File.WriteAllText(Path.Combine(root, "ui.xaml"), fileXaml);

            var program = new ActionProgram { Id = "xaml-file", Name = "XAML 文件" };
            program.Steps.Add(Step.Of("ui.xaml")
                .WithText("xaml", $"<Window {ActionXamlNs}><TextBlock Text=\"内联\"/></Window>")
                .WithText("xamlFile", "ui.xaml"));

            ActionValidationResult both = ActionValidator.Validate(program, null, root, draftCheck: true);
            Check.True(both.Ok, "两者都给仍可运行：" + string.Join("；",
                both.Issues.Select(issue => issue.Message)));
            Check.True(both.Issues.Any(issue => issue.Severity == IssueSeverity.warning
                                                && issue.Key == "xamlFile"
                                                && issue.Message.Contains("文件为准", StringComparison.Ordinal)),
                "校验应提示文件优先");

            var engine = new ActionEngine();
            var state = new ActionRunState(new ActionRunOptions { ResourceRoot = root },
                new ActionProgram { Id = "selftest" });
            var context = new StepContext(engine, state, new VariableScope(), new Step { Unit = "selftest" });
            var values = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase)
            {
                ["xaml"] = Value.FromText("<Window><TextBlock Text=\"内联\"/></Window>"),
                ["xamlFile"] = Value.FromText("ui.xaml"),
            };
            (string xaml, bool fromFile) = UserXamlUnit.ResolveXaml(context,
                new StepArgs(values, values.Keys));
            Check.True(fromFile, "运行时按文件");
            Check.Contains(xaml, "文件", "读到的是文件内容");

            var empty = new ActionProgram { Id = "xaml-empty", Name = "两个都空" };
            empty.Steps.Add(Step.Of("ui.xaml"));
            ActionValidationResult emptyCheck = ActionValidator.Validate(empty, null, root, draftCheck: true);
            Check.True(emptyCheck.Issues.Any(issue => issue.Severity == IssueSeverity.error
                                                      && issue.Message.Contains("XAML 文件", StringComparison.Ordinal)),
                "内联与文件都空时校验报错");

            var missing = new ActionProgram { Id = "xaml-missing", Name = "文件缺失" };
            missing.Steps.Add(Step.Of("ui.xaml").WithText("xamlFile", "missing.xaml"));
            ActionValidationResult missingCheck = ActionValidator.Validate(missing, null, root, draftCheck: true);
            Check.True(missingCheck.Issues.Any(issue => issue.Severity == IssueSeverity.error
                                                        && issue.Message.Contains("不存在", StringComparison.Ordinal)),
                "XAML 文件缺失时校验报错");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* 文件还被占就留给系统 */ }
        }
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

    private static void FormFields()
    {
        IReadOnlyList<UiFormField> fields = FormUnit.ParseFields("""
            [
              { "key": "name", "label": "姓名", "type": "text", "required": true },
              { "key": "age", "label": "年龄", "type": "integer", "min": 0, "max": 120 },
              { "key": "plan", "label": "套餐", "type": "select", "options": ["基础", "专业"] },
              { "key": "agree", "label": "同意", "type": "boolean", "default": "true" }
            ]
            """);

        Check.Equal(4, fields.Count, "字段数量");
        Check.True(fields[0].Required, "必填标记");
        Check.Equal("integer", fields[1].Type, "类型");
        Check.Equal(120d, fields[1].Max, "最大值");
        Check.Equal(2, fields[2].Options.Count, "select 候选");
        Check.Equal(42d, FormUnit.ToValue(fields[1], "42").AsNumber(), "integer → 数字");
        Check.True(FormUnit.ToValue(fields[3], "true").AsBool(), "boolean → 布尔");
        Check.Equal("专业", FormUnit.ToValue(fields[2], "专业").AsText(), "select → 文本");

        foreach (string bad in new[]
                 {
                     "not json",
                     "[{\"key\":\"x\",\"type\":\"select\"}]",
                     "[{\"key\":\"x\",\"type\":\"nosuch\"}]",
                     "[{\"key\":\"x\"},{\"key\":\"x\"}]",
                 })
        {
            bool threw = false;
            try { FormUnit.ParseFields(bad); }
            catch (ActionException ex) { threw = ex.Kind == ActionErrorKind.precondition; }
            Check.True(threw, $"坏字段「{bad}」应报 precondition");
        }

        UnitSpec spec = StepRegistry.Default.Get("ui.form").Spec;
        Check.True(spec.RequiresHuman, "表单要等用户");
        Check.True(spec.Failures.Contains(ActionErrorKind.precondition), "字段写错是 precondition");
        Check.True(KnowledgePack.Cards.TryGetValue("ui.form", out var card)
                   && card.KnowledgeRefs.Contains("skills/forms"), "ui.form 卡片应引用表单手册");
    }

    private static void UiKnowledgeExists()
    {
        string text = LTools.Core.Ai.KnowledgePack.Read("skills/ui");
        Check.Contains(text, "ltools_ui_preview");
        Check.Contains(text, "ui:Card");
        Check.Contains(text, "sub:");
        Check.Contains(text, "ProgressBar");
        Check.Contains(text, "TabControl");
        Check.Contains(text, "RadioButton");
        Check.Contains(text, "模板");
        Check.Contains(text, "DataTemplate");
        Check.Contains(text, "docs/ui-kit.md");
        Check.Contains(text, "ui:Switch");
        Check.Contains(text, "ui:Callout");
        Check.Contains(text, "lt:Att.Placeholder");
        Check.Contains(text, "lt:Att.DragMove");

        string? doc = FindRepoFile("docs/ui-kit.md");
        Check.True(doc != null, "docs/ui-kit.md 应存在");
        if (doc == null) return;

        string uiKit = File.ReadAllText(doc);
        foreach (string expected in new[]
                 {
                     "ui:Card", "ui:Toolbar", "ui:Badge", "ui:EmptyState", "ui:Segmented",
                     "ui:ImageList", "ui:ImagePreview", "ui:CropBox", "ui:Icon", "ui:Field",
                     "ui:Switch", "ui:Callout", "lt:Att.Placeholder", "lt:Att.DragMove",
                     "Segoe Fluent Icons", "Segoe MDL2 Assets", "{path,name}",
                     "BtnPrimary", "LtToolbarButton", "PanelTabControl", "PanelTabItem",
                     "TabControl", "RadioButton", "ProgressBar", "512 KB",
                     "info-card", "list-toolbar", "form-card", "settings-tabs", "master-detail",
                     "image-crop", "progress-status", "drop-shortcuts", "collapsible-settings", "empty-start",
                 })
            Check.Contains(uiKit, expected, $"docs/ui-kit.md 应覆盖 {expected}");
    }

    private static string? FindRepoFile(string relative)
    {
        string? dir = AppContext.BaseDirectory;
        for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
        {
            string candidate = Path.Combine(dir, relative.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(candidate)) return candidate;
            dir = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar));
        }

        return null;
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
