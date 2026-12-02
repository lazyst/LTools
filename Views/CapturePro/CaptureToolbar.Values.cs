using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using LTools.Features.CapturePro;
using LTools.Features.CapturePro.AutoFilter;
using LTools.Features.CapturePro.ImageEdit;
using LTools.Views.Controls;
using ShapePath = System.Windows.Shapes.Path;

namespace LTools.Views.CapturePro;

/// <summary>CaptureToolbar 的「取值控件（多选胶囊 / 填充区域 / 步骤条 / 刷新）」部分。</summary>
public partial class CaptureToolbar
{
    /// <summary>
    /// 枚举型参数：一排文字胶囊，点了就换（单选）。
    /// 与颜色胶囊同一套「_syncing 防回环」写法，别让刷新把用户刚点的值又切回去。
    /// <paramref name="visible"/> 非空时按它显隐单个胶囊（思考气泡只在气泡工具里出现）。
    /// </summary>
    private FrameworkElement Chips<T>(string label, T[] values, Func<T> get, Action<T> set,
        Func<T, string> text, Func<T, string> tip, string? group = null, Func<T, bool>? visible = null)
    {
        var host = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        host.Children.Add(Label(label));

        var chips = new List<(RadioButton Button, T Value)>();
        foreach (var value in values)
        {
            var chip = new RadioButton
            {
                Style = (Style)FindResource("ChoiceChip"),
                GroupName = "captureChoice" + (group ?? label),
                Content = text(value),
                ToolTip = tip(value),
                Tag = value,
            };
            chip.Checked += (_, _) =>
            {
                if (_syncing) return;
                set(value);
                StyleChanged?.Invoke();
            };
            chips.Add((chip, value));
            host.Children.Add(chip);
        }

        _refreshers.Add(() =>
        {
            var current = get();
            _syncing = true;
            foreach (var (button, value) in chips)
            {
                bool shown = visible?.Invoke(value) ?? true;
                button.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
                button.IsChecked = shown && EqualityComparer<T>.Default.Equals(value, current);
            }
            _syncing = false;
        });

        return host;
    }

    /// <summary>
    /// 图标型枚举（照 Snow Shot 的样式行）：一排 26 的方格、图标 18，点了就换（单选）。
    /// 与 <see cref="Chips{T}"/> 同一套「_syncing 防回环」；<paramref name="icon"/> 给每个值造图标。
    /// <paramref name="visible"/> 非空时按它显隐单个格子（思考气泡只在气泡工具里出现）。
    /// </summary>
    private FrameworkElement IconChips<T>(T[] values, Func<T> get, Action<T> set,
        Func<T, UIElement> icon, Func<T, string> tip, string group, Func<T, bool>? visible = null)
    {
        var host = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        var chips = new List<(RadioButton Button, T Value)>();
        foreach (var value in values)
        {
            var chip = new RadioButton
            {
                Style = (Style)FindResource("ChoiceIcon"),
                GroupName = "captureChoice" + group,
                Content = icon(value),
                ToolTip = tip(value),
                Tag = value,
            };
            chip.Checked += (_, _) =>
            {
                if (_syncing) return;
                set(value);
                StyleChanged?.Invoke();
            };
            chips.Add((chip, value));
            host.Children.Add(chip);
        }

        _refreshers.Add(() =>
        {
            var current = get();
            _syncing = true;
            foreach (var (button, value) in chips)
            {
                bool shown = visible?.Invoke(value) ?? true;
                button.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
                button.IsChecked = shown && EqualityComparer<T>.Default.Equals(value, current);
            }
            _syncing = false;
        });

        return host;
    }

    /// <summary>图标资源 → 18 的图标（颜色跟随所在按钮的前景）。</summary>
    private UIElement Icon(string key) => new ShapePath
    {
        Data = (Geometry)FindResource(key),
        Style = (Style)FindResource("IconPathSm"),
    };

    /// <summary>线型样本（实线 / 虚线 / 点线）：描边而不是填充，虚线用 <see cref="Shape.StrokeDashArray"/>。</summary>
    private UIElement StrokeSample(string key, double thickness, double[]? dashes = null)
    {
        var path = new ShapePath
        {
            Data = (Geometry)FindResource(key),
            Style = (Style)FindResource("IconStrokePath"),
            StrokeThickness = thickness,
            StrokeDashCap = PenLineCap.Round,
        };
        if (dashes != null) path.StrokeDashArray = new DoubleCollection(dashes);
        return path;
    }

    /// <summary>
    /// 填充方式的小样（照上游 <c>drawFillStyleIcon</c>）：1.25 的圆角方框 + 单向 / 交叉斜线，
    /// 「实心」直接把方框填满；颜色都跟随按钮前景，选中时变主色。
    /// </summary>
    private UIElement FillStyleIcon(FillKind kind)
    {
        var grid = new Grid { Width = 18, Height = 18 };
        var frame = new Rectangle
        {
            Width = 15,
            Height = 15,
            RadiusX = 3.2,
            RadiusY = 3.2,
            StrokeThickness = 1.3,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        frame.SetBinding(Shape.StrokeProperty, ForegroundBinding());
        grid.Children.Add(frame);

        if (kind == FillKind.None) return grid;

        if (kind == FillKind.Solid)
        {
            frame.SetBinding(Shape.FillProperty, ForegroundBinding());
            return grid;
        }

        var hatch = new ShapePath
        {
            Data = HatchGeometry(kind),
            StrokeThickness = 1,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Clip = new RectangleGeometry(new Rect(1.5, 1.5, 15, 15), 3.2, 3.2),
        };
        hatch.SetBinding(Shape.StrokeProperty, ForegroundBinding());
        grid.Children.Add(hatch);
        return grid;
    }

    /// <summary>方框里的斜线（<see cref="FillKind.Line"/> 单向、<see cref="FillKind.CrossLine"/> 交叉）。</summary>
    private static Geometry HatchGeometry(FillKind kind)
    {
        var group = new GeometryGroup();
        for (int i = -3; i <= 4; i++)
        {
            double x = i * 4.0;
            group.Children.Add(new LineGeometry(new Point(x, 16.5), new Point(x + 15, 1.5)));
            if (kind == FillKind.CrossLine)
                group.Children.Add(new LineGeometry(new Point(x, 1.5), new Point(x + 15, 16.5)));
        }
        return group;
    }

    private static Binding ForegroundBinding() => new("Foreground")
    {
        RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(ButtonBase), 1),
    };

    /// <summary>
    /// 自动打码的「填充区域」下拉：按识别到的类型一次填满
    /// （上游 <c>available()</c> 不成立时置灰；菜单选完即关，它是一次性命令，不是持久开关）。
    /// </summary>
    private FrameworkElement FillRegions()
    {
        var host = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        host.Children.Add(Label("填充"));

        var content = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var caption = new TextBlock
        {
            Text = "填充区域",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
            Foreground = new SolidColorBrush(Color.FromRgb(0x27, 0x27, 0x2A)),
        };
        var chevron = new ShapePath
        {
            Data = (Geometry)FindResource("IconChevronDown"),
            Stroke = new SolidColorBrush(Color.FromRgb(0x59, 0x59, 0x59)),
            StrokeThickness = 1.4,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Stretch = Stretch.None,
            VerticalAlignment = VerticalAlignment.Center,
        };
        content.Children.Add(caption);
        content.Children.Add(chevron);

        var button = new Button
        {
            Style = (Style)FindResource("BarPill"),
            Content = content,
            // 首帧就是「还没有识别结果」（上游 available() = false）：别等第一次 UpdateChrome
            IsEnabled = false,
            Opacity = 0.45,
            ToolTip = "还没有识别结果：先在选区里等一下（识别中会扫过一道光带）",
        };
        button.IsEnabledChanged += (_, _) => button.Opacity = button.IsEnabled ? 1 : 0.45;
        button.Click += (_, e) =>
        {
            if (!button.IsEnabled) return;

            var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Top };
            foreach (var category in RegionCategories.All)
            {
                string picked = category;
                var item = new MenuItem { Header = RegionCategories.Label(category) };
                item.Click += (_, _) => AutoFilterFillRequested?.Invoke(picked);
                menu.Items.Add(item);
            }

            menu.IsOpen = true;
            e.Handled = true;
        };

        _fillRegionsButton = button;
        host.Children.Add(button);
        return host;
    }

    /// <summary>
    /// 「填充区域」能不能点：识别到区域且选区没变过（上游 <c>available()</c>）。
    /// 工具栏不认识识别结果，由覆盖层在检测完成 / 选区变化时告诉它。
    /// </summary>
    internal void SetAutoFilterState(bool available)
    {
        if (_fillRegionsButton == null) return;
        _fillRegionsButton.IsEnabled = available;
        _fillRegionsButton.ToolTip = available
            ? "按类型一次填满所有识别到的区域（用当前打码方式与强度）"
            : "还没有识别结果：先在选区里等一下（识别中会扫过一道光带）";
    }

    private void AddHost(ToolParam param, FrameworkElement host)
    {
        host.Tag = param;            // 冒烟 / 调试按参数名找格子（图标型参数没有文字标签）
        _paramHosts[param] = host;
        ParamRow.Children.Add(host);
    }

    /// <summary>
    /// 参数组之间的竖线（照 Snow Shot 的样式行分组）。左右都露出参数时才显示，
    /// 换了工具之后由 <see cref="RefreshParamSeparators"/> 重算——只露一半的组之间不该有根悬空的线。
    /// </summary>
    private void AddParamSeparator()
    {
        var line = new Border { Style = (Style)FindResource("ParamSeparator"), Tag = "param-sep" };
        _paramSeps.Add(line);
        ParamRow.Children.Add(line);
    }

    private readonly List<Border> _paramSeps = new();

    /// <summary>两侧都有可见参数才露这条竖线。</summary>
    private void RefreshParamSeparators()
    {
        foreach (var sep in _paramSeps)
        {
            int at = ParamRow.Children.IndexOf(sep);
            if (at < 0) continue;

            bool HasVisible(int from, int step)
            {
                for (int i = from; i >= 0 && i < ParamRow.Children.Count; i += step)
                {
                    // 别的竖线不算「有参数」：否则末尾会串出一排悬空的线
                    if (ParamRow.Children[i] is not FrameworkElement element) continue;
                    if (element.Tag as string == "param-sep") continue;
                    if (element.Visibility == Visibility.Visible) return true;
                }
                return false;
            }

            sep.Visibility = HasVisible(at - 1, -1) && HasVisible(at + 1, 1)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
    }

    private static TextBlock Label(string text) => new()
    {
        Text = text,
        Foreground = new SolidColorBrush(Color.FromRgb(0x71, 0x71, 0x7A)),
        FontSize = 12,
        Margin = new Thickness(5, 0, 3, 0),
        VerticalAlignment = VerticalAlignment.Center,
    };

    private FrameworkElement Step(string label, double min, double max, double step,
        Func<double> get, Action<double> set, Func<double, string> format, double reset,
        string? icon = null)
    {
        // 透明底色：整格（不只是字形）都能滚轮 / 点击，不然「点在数字旁边空白处」没反应
        var host = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent,
        };
        if (icon != null)
        {
            var glyph = (ShapePath)Icon(icon);
            glyph.Margin = new Thickness(0, 0, 2, 0);
            // 这一格不是按钮，图标颜色得自己给（IconPathSm 默认绑祖先按钮的前景）
            glyph.Fill = (Brush)FindResource("ChromeInk");
            host.Children.Add(glyph);
        }
        else
        {
            host.Children.Add(Label(label));
        }

        var value = new TextBlock
        {
            Foreground = new SolidColorBrush(Color.FromRgb(0x27, 0x27, 0x2A)),
            FontSize = 13,
            MinWidth = 32,
            TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent,
            Cursor = Cursors.SizeWE,
            ToolTip = $"滚轮微调（{step:0.##}）· 点一下复位到 {format(reset)}",
        };

        Button Minus() => new()
        {
            Style = (Style)FindResource("StepBtn"),
            Content = "−",
        };

        var minus = Minus();
        var plus = Minus();
        plus.Content = "+";

        minus.Click += (_, _) =>
        {
            set(Math.Clamp(RoundTo(get() - step, step), min, max));
            RefreshValues();
            StyleChanged?.Invoke();
        };
        plus.Click += (_, _) =>
        {
            set(Math.Clamp(RoundTo(get() + step, step), min, max));
            RefreshValues();
            StyleChanged?.Invoke();
        };

        // 滚轮在数值上直接微调（照 Snow Shot：光标停在参数上滚就是调它）；
        // 点一下数值复位——「调过头了」比「找不到恢复按钮」常见得多。
        host.MouseWheel += (_, e) =>
        {
            double next = Math.Clamp(RoundTo(get() + (e.Delta > 0 ? step : -step), step), min, max);
            if (Math.Abs(next - get()) < 1e-9) return;
            set(next);
            RefreshValues();
            StyleChanged?.Invoke();
            e.Handled = true;
        };
        value.MouseLeftButtonUp += (_, e) =>
        {
            set(reset);
            RefreshValues();
            StyleChanged?.Invoke();
            e.Handled = true;
        };

        host.Children.Add(minus);
        host.Children.Add(value);
        host.Children.Add(plus);

        _refreshers.Add(() => value.Text = format(get()));
        return host;
    }

    /// <summary>按当前样式刷新所有参数格（覆盖层改了样式——如序号自增——也要能把界面拉回来）。</summary>
    public void RefreshValues()
    {
        if (_style == null) return;
        ClearMixedMarks();
        foreach (var refresh in _refreshers) refresh();
        MarkMixedValues();
    }

}
