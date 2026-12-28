using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace LTools.UiKit;

/// <summary>一张带标题的卡片：内容 + 可选标题。</summary>
public class Card : HeaderedContentControl
{
    static Card() =>
        DefaultStyleKeyProperty.OverrideMetadata(typeof(Card),
            new FrameworkPropertyMetadata(typeof(Card)));
}

/// <summary>横向工具栏：子项等间距排开。</summary>
public class Toolbar : ItemsControl
{
    static Toolbar() =>
        DefaultStyleKeyProperty.OverrideMetadata(typeof(Toolbar),
            new FrameworkPropertyMetadata(typeof(Toolbar)));
}

/// <summary>胶囊徽标（状态 / 计数）。</summary>
public class Badge : ContentControl
{
    public static readonly DependencyProperty ToneProperty = DependencyProperty.Register(
        nameof(Tone), typeof(BadgeTone), typeof(Badge),
        new PropertyMetadata(BadgeTone.neutral));

    static Badge() =>
        DefaultStyleKeyProperty.OverrideMetadata(typeof(Badge),
            new FrameworkPropertyMetadata(typeof(Badge)));

    public BadgeTone Tone
    {
        get => (BadgeTone)GetValue(ToneProperty);
        set => SetValue(ToneProperty, value);
    }
}

public enum BadgeTone
{
    neutral,
    info,
    success,
    warning,
    error,
}

/// <summary>开关：圆角轨道 + 滑块，沿用 <see cref="ToggleButton"/> 的勾选与事件模型。</summary>
public class Switch : ToggleButton
{
    static Switch() =>
        DefaultStyleKeyProperty.OverrideMetadata(typeof(Switch),
            new FrameworkPropertyMetadata(typeof(Switch)));
}

/// <summary>提示条：可选标题 + 内容，按 <see cref="Tone"/> 显示左侧色条与图标。</summary>
public class Callout : ContentControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(Callout), new PropertyMetadata(""));

    public static readonly DependencyProperty ToneProperty = DependencyProperty.Register(
        nameof(Tone), typeof(BadgeTone), typeof(Callout), new PropertyMetadata(BadgeTone.neutral));

    static Callout() =>
        DefaultStyleKeyProperty.OverrideMetadata(typeof(Callout),
            new FrameworkPropertyMetadata(typeof(Callout)));

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public BadgeTone Tone
    {
        get => (BadgeTone)GetValue(ToneProperty);
        set => SetValue(ToneProperty, value);
    }
}

/// <summary>空状态：图标 + 标题 + 说明，居中显示。</summary>
public class EmptyState : ContentControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(EmptyState), new PropertyMetadata(""));

    public static readonly DependencyProperty DescriptionProperty = DependencyProperty.Register(
        nameof(Description), typeof(string), typeof(EmptyState), new PropertyMetadata(""));

    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(
        nameof(Glyph), typeof(string), typeof(EmptyState), new PropertyMetadata("\uE7C3"));

    static EmptyState() =>
        DefaultStyleKeyProperty.OverrideMetadata(typeof(EmptyState),
            new FrameworkPropertyMetadata(typeof(EmptyState)));

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Description
    {
        get => (string)GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }

    public string Glyph
    {
        get => (string)GetValue(GlyphProperty);
        set => SetValue(GlyphProperty, value);
    }
}

/// <summary>分段控件（选中一项，横向排列）。</summary>
public class Segmented : ListBox
{
    static Segmented()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(Segmented),
            new FrameworkPropertyMetadata(typeof(Segmented)));
        SelectionModeProperty.OverrideMetadata(typeof(Segmented),
            new FrameworkPropertyMetadata(SelectionMode.Single));
    }
}

/// <summary>图片列表：缩略图 + 名称，支持选中。</summary>
public class ImageList : ListBox
{
    static ImageList() =>
        DefaultStyleKeyProperty.OverrideMetadata(typeof(ImageList),
            new FrameworkPropertyMetadata(typeof(ImageList)));
}

/// <summary>表单字段：标签 + 内容 + 提示。</summary>
public class Field : HeaderedContentControl
{
    public static readonly DependencyProperty HintProperty = DependencyProperty.Register(
        nameof(Hint), typeof(string), typeof(Field), new PropertyMetadata(""));

    static Field() =>
        DefaultStyleKeyProperty.OverrideMetadata(typeof(Field),
            new FrameworkPropertyMetadata(typeof(Field)));

    public string Hint
    {
        get => (string)GetValue(HintProperty);
        set => SetValue(HintProperty, value);
    }
}
