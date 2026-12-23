using System;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using LTools.Features;

namespace LTools.Views.Controls;

/// <summary>
/// 动作图标控件：按 <see cref="Icon"/> 键绘制内置 Phosphor Bold 矢量（256 网格，等比居中于控件方形尺寸），
/// 填充跟随 <see cref="Foreground"/>；空值 / 未知键回退默认 "app"。
/// </summary>
/// <remarks>
/// 尺寸由调用方给整数 <c>Width</c> / <c>Height</c>（动作场景常用：选择器 18、面板磁贴 19 / 紧凑 15、
/// 悬浮 17、暂存 18、列表 16–18）。悬停 / 选中 / 禁用状态仍由外层容器背景、边框、Opacity 表达；
/// 位图类图标在 P2 / P3 接入同一控件，本阶段只画矢量。
/// </remarks>
public sealed class ActionIconView : FrameworkElement
{
    private const double GridSize = 256.0;

    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
        nameof(Icon), typeof(string), typeof(ActionIconView),
        new FrameworkPropertyMetadata(IconCatalog.Default, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(
        typeof(ActionIconView),
        new FrameworkPropertyMetadata(Brushes.Black,
            FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

    public ActionIconView()
    {
        Focusable = false;
        IsHitTestVisible = false;
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
    }

    /// <summary>图标键（<see cref="IconCatalog.Names"/> 之一；未知 / 空值回退 app）。</summary>
    public string? Icon
    {
        get => (string?)GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    /// <summary>填充色（继承父级 Foreground，可在 XAML 用 TemplateBinding / Binding 覆盖）。</summary>
    public Brush Foreground
    {
        get => (Brush)GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        double width = ActualWidth;
        double height = ActualHeight;
        if (width <= 0 || height <= 0) return;

        double side = Math.Min(width, height);
        double scale = side / GridSize;
        double offsetX = (width - side) / 2.0;
        double offsetY = (height - side) / 2.0;

        drawingContext.PushTransform(new MatrixTransform(scale, 0, 0, scale, offsetX, offsetY));
        drawingContext.DrawGeometry(Foreground ?? Brushes.Black, null, ActionIconResolver.Resolve(Icon));
        drawingContext.Pop();
    }
}
