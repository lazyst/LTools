using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace LTools.UiKit;

/// <summary>
/// 图标：给一段几何图形（<see cref="Data"/>）或一个字体图标字符（<see cref="Glyph"/>）。
/// </summary>
public class Icon : Control
{
    public static readonly DependencyProperty DataProperty = DependencyProperty.Register(
        nameof(Data), typeof(Geometry), typeof(Icon),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(
        nameof(Glyph), typeof(string), typeof(Icon),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SizeProperty = DependencyProperty.Register(
        nameof(Size), typeof(double), typeof(Icon),
        new FrameworkPropertyMetadata(16d,
            FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>字形字体：Win11 优先 Fluent Icons，Win10 回退 Segoe MDL2 Assets（同宿主 IconCatalog 约定）。</summary>
    public static FontFamily GlyphFont { get; } = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    public Geometry? Data
    {
        get => (Geometry?)GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    public string Glyph
    {
        get => (string)GetValue(GlyphProperty);
        set => SetValue(GlyphProperty, value);
    }

    public double Size
    {
        get => (double)GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }

    public Icon()
    {
        IsHitTestVisible = false;
        Focusable = false;
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? Size : Math.Min(Size, availableSize.Width),
            double.IsInfinity(availableSize.Height) ? Size : Math.Min(Size, availableSize.Height));

    protected override void OnRender(DrawingContext dc)
    {
        var rect = new Rect(RenderSize);
        Brush brush = Foreground ?? Brushes.Black;

        if (Data != null)
        {
            Rect bounds = Data.Bounds;
            if (bounds.Width <= 0 || bounds.Height <= 0) return;

            double scale = Math.Min(rect.Width / bounds.Width, rect.Height / bounds.Height);
            dc.PushTransform(new TranslateTransform(
                rect.Left + (rect.Width - bounds.Width * scale) / 2 - bounds.Left * scale,
                rect.Top + (rect.Height - bounds.Height * scale) / 2 - bounds.Top * scale));
            dc.PushTransform(new ScaleTransform(scale, scale));
            dc.DrawGeometry(brush, null, Data);
            dc.Pop();
            dc.Pop();
            return;
        }

        if (string.IsNullOrEmpty(Glyph)) return;

        var text = new FormattedText(Glyph, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(GlyphFont, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            Math.Max(8, Math.Min(rect.Width, rect.Height) * 0.78),
            brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(text, new Point((rect.Width - text.Width) / 2, (rect.Height - text.Height) / 2));
    }
}
