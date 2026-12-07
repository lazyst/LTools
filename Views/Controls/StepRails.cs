using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace LTools.Views.Controls;

/// <summary>
/// 步骤行的树形导轨：为每一层祖先块画一条 2px 的竖线，颜色来自流程分组。
/// </summary>
/// <remarks>
/// <para>
/// 行模板只按 <c>Rails.Count × 20</c> 给宽度，线由这里画：不用为每层建 Border，
/// 折叠 / 展开时也只是一次重绘。线画在每层内容左缘，子步骤的内容从下一条 20px 处开始。
/// </para>
/// <para>
/// 每条线的颜色由 <c>FlowPalette</c> 决定（条件琥珀 / 循环青绿 / 并行紫 / 控制蓝灰），
/// 嵌套时外层线和内层线同时存在，颜色不会互相覆盖。
/// </para>
/// </remarks>
public sealed class StepRails : FrameworkElement
{
    /// <summary>每一层祖先的导轨颜色，从外到内。</summary>
    public static readonly DependencyProperty RailsProperty = DependencyProperty.Register(
        nameof(Rails), typeof(IReadOnlyList<Brush>), typeof(StepRails),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>每层缩进的像素宽（与行模板的 <c>IndentWidth</c> 同一份 20）。</summary>
    public static readonly DependencyProperty StepWidthProperty = DependencyProperty.Register(
        nameof(StepWidth), typeof(double), typeof(StepRails),
        new FrameworkPropertyMetadata(20.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>导轨粗细。</summary>
    public static readonly DependencyProperty ThicknessProperty = DependencyProperty.Register(
        nameof(Thickness), typeof(double), typeof(StepRails),
        new FrameworkPropertyMetadata(2.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public StepRails()
    {
        // 导轨只是画线，不抢行的点击 / 双击 / 拖拽。
        IsHitTestVisible = false;
    }

    public IReadOnlyList<Brush>? Rails
    {
        get => (IReadOnlyList<Brush>?)GetValue(RailsProperty);
        set => SetValue(RailsProperty, value);
    }

    public double StepWidth
    {
        get => (double)GetValue(StepWidthProperty);
        set => SetValue(StepWidthProperty, value);
    }

    public double Thickness
    {
        get => (double)GetValue(ThicknessProperty);
        set => SetValue(ThicknessProperty, value);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        if (Rails is not { Count: > 0 } rails) return;

        double height = ActualHeight;
        if (height <= 0) return;

        double step = Math.Max(12, StepWidth);
        double thickness = Math.Max(1, Thickness);

        for (int i = 0; i < rails.Count; i++)
        {
            Brush? brush = rails[i];
            if (brush == null || brush == Brushes.Transparent) continue;
            drawingContext.DrawRectangle(brush, null,
                new Rect(i * step, 0, thickness, height));
        }
    }
}
