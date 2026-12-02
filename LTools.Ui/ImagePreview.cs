using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace LTools.UiKit;

/// <summary>
/// 图片预览：等比缩放显示一张图，没图时显示占位文字。
/// </summary>
public class ImagePreview : Control
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(ImageSource), typeof(ImagePreview),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PlaceholderProperty = DependencyProperty.Register(
        nameof(Placeholder), typeof(string), typeof(ImagePreview),
        new FrameworkPropertyMetadata("（没有图片）", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StretchProperty = DependencyProperty.Register(
        nameof(Stretch), typeof(Stretch), typeof(ImagePreview),
        new FrameworkPropertyMetadata(Stretch.Uniform, FrameworkPropertyMetadataOptions.AffectsRender));

    public ImageSource? Source
    {
        get => (ImageSource?)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public string Placeholder
    {
        get => (string)GetValue(PlaceholderProperty);
        set => SetValue(PlaceholderProperty, value);
    }

    public Stretch Stretch
    {
        get => (Stretch)GetValue(StretchProperty);
        set => SetValue(StretchProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var rect = new Rect(RenderSize);
        if (rect.Width <= 0 || rect.Height <= 0) return;

        if (Background != null) dc.DrawRectangle(Background, null, rect);

        if (Source == null)
        {
            var text = new FormattedText(Placeholder, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 13, Foreground ?? Brushes.Gray,
                VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(text, new Point((rect.Width - text.Width) / 2, (rect.Height - text.Height) / 2));
            return;
        }

        Rect target = ImageRect(Source, rect, Stretch);
        dc.DrawImage(Source, target);
    }

    internal static Rect ImageRect(ImageSource source, Rect bounds, Stretch stretch)
    {
        if (source.Width <= 0 || source.Height <= 0) return bounds;

        switch (stretch)
        {
            case Stretch.Fill:
                return bounds;
            case Stretch.UniformToFill:
            {
                double scale = Math.Max(bounds.Width / source.Width, bounds.Height / source.Height);
                double w = source.Width * scale, h = source.Height * scale;
                return new Rect(bounds.Left + (bounds.Width - w) / 2, bounds.Top + (bounds.Height - h) / 2, w, h);
            }
            case Stretch.None:
                return new Rect(bounds.Left, bounds.Top, source.Width, source.Height);
            default:
            {
                double scale = Math.Min(bounds.Width / source.Width, bounds.Height / source.Height);
                double w = source.Width * scale, h = source.Height * scale;
                return new Rect(bounds.Left + (bounds.Width - w) / 2, bounds.Top + (bounds.Height - h) / 2, w, h);
            }
        }
    }
}
