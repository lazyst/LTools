using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LTools.UiKit;

namespace UiGallery;

/// <summary>
/// UiKit 视觉画廊：真实组件 + Modern 主题，离屏渲染一张 PNG。
/// </summary>
/// <remarks>
/// <para>
/// 不进 CI：组件漂不漂亮、有没有被挤变形只能肉眼看。改 <c>LTools.Ui</c> 的模板或
/// <c>Modern.xaml</c> 的 token 后跑一次，对着图片检查。
/// </para>
/// <para>
/// 顺带回归两件容易回退的事：<see cref="Segmented"/> 的段落要等分整条宽度（不能在右边留空底），
/// 以及不带 <c>Style</c> 的 <see cref="Button"/> 必须走主题（透明底，不是 WPF 默认灰）。
/// </para>
/// </remarks>
internal static class Program
{
    private const string OutDir = "ui-gallery";

    private static int _pass;
    private static int _fail;
    private static Segmented? _segmented;
    private static Button? _plainButton;
    private static TabControl? _tabs;
    private static RadioButton? _radio;
    private static ProgressBar? _progress;
    private static Switch? _switch;
    private static Callout? _callout;

    [STAThread]
    private static int Main()
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/LTools;component/Themes/Modern.xaml", UriKind.Absolute),
        });
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/LTools.Ui;component/Themes/Ui.xaml", UriKind.Absolute),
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
        var root = new Border
        {
            Background = Brush("BgBrush"),
            Padding = new Thickness(26),
            Width = 960,
            Child = Build(),
        };

        // 不建真窗口：量出整张画廊再渲染，避免窗口高度把最后一节裁掉。
        root.Measure(new Size(960, double.PositiveInfinity));
        root.Arrange(new Rect(new Point(0, 0), root.DesiredSize));
        root.UpdateLayout();

        CheckSegmented();
        CheckPlainButton();
        CheckDefaultStyles();
        CheckNewComponents();

        string path = Path.Combine(Path.GetTempPath(), "opencode", OutDir, "ui-kit.png");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Save(root, path);

        Console.WriteLine($"图片：{path}");
        Console.WriteLine($"通过 {_pass} / 失败 {_fail}");
        return _fail == 0 ? 0 : 1;
    }

    // ============ 画廊内容 ============

    private static StackPanel Build()
    {
        var panel = new StackPanel();
        panel.Children.Add(Heading("LTools UiKit", "用户动作界面可用的组件；颜色、字体、圆角都跟随 LTools 主题。"));

        panel.Children.Add(Row(
            Section("按钮", "主操作 / 次操作 / 幽灵 / 危险。",
                Line(
                    Btn("主按钮", "BtnPrimary"),
                    _plainButton = Btn("次按钮", null),
                    Btn("幽灵", "BtnGhost"),
                    Btn("删除", "BtnDanger"))),
            Section("工具条", "<ui:Toolbar> 统一高度 / 间距，子项按内容宽度。",
                Toolbar(
                    TbBtn("添加图片"), TbBtn("上移"), TbBtn("下移"), TbBtn("旋转"), TbBtn("裁剪")))));

        panel.Children.Add(Row(
            Section("输入", "文本框 / 下拉 / 复选 / 滑块都走 Modern.xaml。",
                Line(
                    new TextBox { Text = "标题", Width = 150 },
                    new ComboBox
                    {
                        Width = 130, SelectedIndex = 0,
                        ItemsSource = new[] { "全部", "仅键盘", "仅鼠标" },
                    })),
            Section("选择与滑块", "",
                new StackPanel
                {
                    Children =
                    {
                        new CheckBox { Content = "记住这次选择", IsChecked = true, Margin = new Thickness(0, 6, 0, 10) },
                        new Slider { Minimum = 0, Maximum = 100, Value = 45, Width = 240, TickFrequency = 5 },
                    },
                })));

        var normalPage = new StackPanel { Margin = new Thickness(8) };
        _radio = new RadioButton { Content = "覆盖原文件", IsChecked = true };
        normalPage.Children.Add(_radio);
        normalPage.Children.Add(new RadioButton { Content = "另存为副本", Margin = new Thickness(0, 6, 0, 8) });

        _tabs = new TabControl { Width = 340, Height = 112, SelectedIndex = 0 };
        _tabs.Items.Add(new TabItem { Header = "常规", Content = normalPage });
        _tabs.Items.Add(new TabItem
        {
            Header = "高级",
            Content = new TextBlock { Text = "高级设置", Margin = new Thickness(8) },
        });

        _progress = new ProgressBar
        {
            Width = 340,
            Height = 8,
            Minimum = 0,
            Maximum = 100,
            Value = 42,
            Margin = new Thickness(0, 12, 0, 0),
        };
        var defaultStyles = new StackPanel();
        defaultStyles.Children.Add(_tabs);
        defaultStyles.Children.Add(_progress);

        panel.Children.Add(Row(
            Section("页签 / 单选 / 进度", "用户窗口默认样式：TabControl / TabItem / RadioButton / ProgressBar 跟随主题。",
                defaultStyles),
            Section("徽标", "<ui:Badge> 的 5 种语气。",
                Line(
                    new Badge { Content = "neutral" },
                    new Badge { Content = "info", Tone = BadgeTone.info },
                    new Badge { Content = "success", Tone = BadgeTone.success },
                    new Badge { Content = "warning", Tone = BadgeTone.warning },
                    new Badge { Content = "error", Tone = BadgeTone.error })),
            Section("分段控件", "<ui:Segmented> 等分整条宽度。",
                _segmented = new Segmented
                {
                    Width = 300,
                    SelectedIndex = 0,
                    ItemsSource = new[] { "动作单元", "子动作", "公共子动作" },
                })));

        var callouts = new StackPanel { Width = 382 };
        _callout = CalloutBox("需要注意", BadgeTone.warning, "修改后需要重新校验并应用。");
        callouts.Children.Add(_callout);
        callouts.Children.Add(CalloutBox("", BadgeTone.info, "提示条不抢焦点，也不会自动消失。"));
        callouts.Children.Add(CalloutBox("保存失败", BadgeTone.error, "请检查路径后重试。"));
        callouts.Children.Add(CalloutBox("", BadgeTone.success, "已保存。"));
        callouts.Children.Add(CalloutBox("", BadgeTone.neutral, "中性提示。"));

        panel.Children.Add(Row(
            Section("开关", "<ui:Switch> 继承 ToggleButton，圆角轨道 + 滑块，支持禁用态。",
                Line(
                    _switch = new Switch
                    {
                        Content = "自动保存",
                        IsChecked = true,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 4, 20, 0),
                    },
                    new Switch
                    {
                        Content = "关闭",
                        IsChecked = false,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 4, 20, 0),
                    },
                    new Switch
                    {
                        Content = "禁用",
                        IsChecked = true,
                        IsEnabled = false,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 4, 0, 0),
                    })),
            Section("提示条", "<ui:Callout> 标题 + 内容，Tone 复用 BadgeTone 的 5 种语气。",
                callouts)));

        panel.Children.Add(Row(
            Section("表单字段", "<ui:Field> 标题 + 内容 + 提示。",
                new Field
                {
                    Header = "标题",
                    Hint = "窗口左上角显示的名字",
                    Content = new TextBox { Text = "图片打印助手" },
                    Width = 260,
                }),
            Section("卡片", "<ui:Card> 带标题的内容块。",
                new Card
                {
                    Header = "打印设置",
                    Width = 300,
                    Content = new StackPanel
                    {
                        Children =
                        {
                            new TextBlock { Text = "纸张、边距、方向都在动作里控制。", TextWrapping = TextWrapping.Wrap },
                            new TextBlock
                            {
                                Text = "详细说明",
                                Style = (Style)Application.Current.FindResource("LtMuted"),
                                Margin = new Thickness(0, 6, 0, 0),
                            },
                        },
                    },
                })));

        panel.Children.Add(Row(
            Section("空状态", "<ui:EmptyState> 没内容时的占位。",
                new EmptyState
                {
                    Width = 300,
                    Height = 150,
                    Title = "还没有图片",
                    Description = "把图片拖进来，或按 Ctrl+V 粘贴。",
                }),
            Section("图标", "<ui:Icon> 几何图形或字体图标。",
                Line(
                    new Icon
                    {
                        Size = 30,
                        Foreground = Brush("TextBrush"),
                        Data = Geometry.Parse("M8,0 L10,5 L16,5 L11,8 L13,14 L8,10 L3,14 L5,8 L0,5 L6,5 Z"),
                    },
                    new Icon { Size = 30, Glyph = "\uE8B7", Foreground = Brush("PrimaryBrush") }))));

        string image = FindWallpaper("img0.jpg");
        string image2 = FindWallpaper("img19.jpg");
        panel.Children.Add(Section("图片", "预览 / 列表 / 裁剪：Crop 用归一化坐标（0–1），窗口缩放不影响结果。",
            Line(
                new ImagePreview { Source = Load(image), Width = 270, Height = 160 },
                new ImageList
                {
                    Width = 290,
                    Height = 180,
                    SelectedIndex = 0,
                    ItemsSource = new[]
                    {
                        new { path = image, name = "img0.jpg" },
                        new { path = image2, name = "img19.jpg" },
                    },
                },
                new CropBox
                {
                    Source = Load(image),
                    Crop = new Rect(0.55, 0.15, 0.4, 0.7),
                    Width = 290,
                    Height = 180,
                }),
            width: 892));

        return panel;
    }

    private static Border Heading(string title, string desc) => new()
    {
        Margin = new Thickness(0, 0, 0, 16),
        Child = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = title, Style = (Style)Application.Current.FindResource("LtHeading") },
                new TextBlock
                {
                    Text = desc,
                    Style = (Style)Application.Current.FindResource("LtMuted"),
                    Margin = new Thickness(0, 4, 0, 0),
                },
            },
        },
    };

    private static Border Section(string title, string desc, UIElement content, double width = 434)
    {
        var stack = new StackPanel();
        if (title.Length > 0)
            stack.Children.Add(new TextBlock
            {
                Text = title,
                FontWeight = FontWeights.SemiBold,
                FontSize = 14,
                Margin = new Thickness(0, 0, 0, 2),
            });

        if (desc.Length > 0)
            stack.Children.Add(new TextBlock
            {
                Text = desc,
                Style = (Style)Application.Current.FindResource("LtMuted"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10),
            });

        stack.Children.Add(content);

        return new Border
        {
            Background = Brush("SurfaceBrush"),
            BorderBrush = Brush("BorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(16),
            Margin = new Thickness(0, 0, 12, 12),
            Width = width,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Child = stack,
        };
    }

    private static WrapPanel Row(params UIElement[] items)
    {
        var panel = new WrapPanel();
        foreach (UIElement item in items) panel.Children.Add(item);
        return panel;
    }

    private static WrapPanel Line(params UIElement[] items)
    {
        var panel = new WrapPanel();
        foreach (UIElement item in items) panel.Children.Add(item);
        return panel;
    }

    private static StackPanel Toolbar(params UIElement[] items)
    {
        var toolbar = new Toolbar { Margin = new Thickness(0, 2, 0, 0) };
        foreach (UIElement item in items) toolbar.Items.Add(item);
        return new StackPanel { Children = { toolbar } };
    }

    private static Callout CalloutBox(string title, BadgeTone tone, string text) => new()
    {
        Title = title,
        Tone = tone,
        Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
        Margin = new Thickness(0, 0, 0, 8),
    };

    private static Button Btn(string text, string? style)
    {
        var button = new Button { Content = text, Margin = new Thickness(0, 0, 8, 0) };
        if (style != null) button.Style = (Style)Application.Current.FindResource(style);
        return button;
    }

    private static Button TbBtn(string text) => new()
    {
        Content = text,
        Style = (Style)Application.Current.FindResource("LtToolbarButton"),
    };

    private static Brush Brush(string key) => (Brush)Application.Current.FindResource(key);

    // ============ 断言 ============

    /// <summary>分段控件的每一段都要等宽，并且合起来铺满整条（右边不留空底）。</summary>
    private static void CheckSegmented()
    {
        if (_segmented == null)
        {
            Check(false, "画廊里有分段控件");
            return;
        }

        _segmented.UpdateLayout();

        var widths = new List<double>();
        for (int i = 0; i < _segmented.Items.Count; i++)
        {
            if (_segmented.ItemContainerGenerator.ContainerFromIndex(i) is ListBoxItem item)
                widths.Add(item.ActualWidth);
        }

        Check(widths.Count == _segmented.Items.Count, "每一段都生成了容器",
            $"{widths.Count}/{_segmented.Items.Count}");
        if (widths.Count == 0) return;

        Check(widths.Max() - widths.Min() <= 1, "每一段等宽",
            string.Join(", ", widths.Select(w => w.ToString("F1"))));
        Check(widths.Sum() >= _segmented.ActualWidth - 8, "三段铺满整条，右边不留空底",
            $"段宽合计 {widths.Sum():F1} / 控件 {_segmented.ActualWidth:F1}");
    }

    /// <summary>不带 Style 的按钮不能被 WPF 默认模板接走（默认是灰底立体边）。</summary>
    private static void CheckPlainButton()
    {
        if (_plainButton == null)
        {
            Check(false, "画廊里有不带 Style 的按钮");
            return;
        }

        Check(_plainButton.Background is SolidColorBrush { Color.A: 0 },
            "不带 Style 的按钮走主题（透明底）", _plainButton.Background?.ToString() ?? "null");
    }

    /// <summary>用户窗口默认样式真的套上了（TabControl / RadioButton / ProgressBar）。</summary>
    private static void CheckDefaultStyles()
    {
        if (_tabs == null || _radio == null || _progress == null)
        {
            Check(false, "画廊里有页签 / 单选 / 进度");
            return;
        }

        _tabs.ApplyTemplate();
        _radio.ApplyTemplate();
        _progress.ApplyTemplate();

        Check(_tabs.Template?.FindName("PART_SelectedContentHost", _tabs) != null,
            "TabControl 套上主题模板（无 Tag 也能用）");
        Check(_tabs.Template?.FindName("HeaderPanel", _tabs) is System.Windows.Controls.Primitives.TabPanel,
            "TabControl 页签头是 TabPanel");
        Check(_radio.Template?.FindName("ring", _radio) != null,
            "RadioButton 套上主题圆点模板");
        Check(_progress.Template?.FindName("PART_Track", _progress) != null
              && _progress.Template?.FindName("PART_Indicator", _progress) != null,
            "ProgressBar 套上主题进度模板");
    }

    /// <summary>Switch / Callout 默认样式套上，Callout 语气色条用主题色。</summary>
    private static void CheckNewComponents()
    {
        if (_switch == null || _callout == null)
        {
            Check(false, "画廊里有开关 / 提示条");
            return;
        }

        _switch.ApplyTemplate();
        _callout.ApplyTemplate();
        _callout.UpdateLayout();

        Check(_switch.Template?.FindName("Track", _switch) != null
              && _switch.Template?.FindName("Thumb", _switch) != null,
            "Switch 套上圆角轨道 / 滑块模板");
        Check(_callout.Template?.FindName("Accent", _callout) != null
              && _callout.Template?.FindName("Glyph", _callout) != null,
            "Callout 套上色条 / 图标模板");

        var accent = _callout.Template?.FindName("Accent", _callout) as Border;
        var warning = Brush("WarningBrush") as SolidColorBrush;
        Check(accent?.Background is SolidColorBrush accentBrush && warning != null
              && accentBrush.Color == warning.Color,
            "Callout warning 色条使用 WarningBrush",
            accent?.Background?.ToString() ?? "null");
        Check(Icon.GlyphFont.Source.Contains("Segoe MDL2 Assets", StringComparison.Ordinal),
            "Icon 字形字体带 Segoe MDL2 Assets 回退");
    }

    private static void Check(bool ok, string what, string? detail = null)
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

    // ============ 渲染 / 资源 ============

    private static string FindWallpaper(string name)
    {
        string path = Path.Combine(@"C:\Windows\Web\Wallpaper\Windows", name);
        return File.Exists(path) ? path : "";
    }

    private static ImageSource Load(string path)
    {
        if (path.Length == 0) return Placeholder();

        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.UriSource = new Uri(path);
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>没有系统壁纸时给一张纯色图，画廊照样能出图。</summary>
    private static ImageSource Placeholder()
    {
        var visual = new DrawingVisual();
        using (DrawingContext dc = visual.RenderOpen())
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6)), null, new Rect(0, 0, 640, 360));

        var bitmap = new RenderTargetBitmap(640, 360, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    private static void Save(FrameworkElement element, string path)
    {
        int width = (int)Math.Ceiling(element.ActualWidth);
        int height = (int)Math.Ceiling(element.ActualHeight);
        if (width <= 0 || height <= 0) throw new InvalidOperationException("画廊没有量出尺寸");

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using FileStream stream = File.Create(path);
        encoder.Save(stream);
    }
}
