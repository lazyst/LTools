using System;
using System.Windows;
using System.Windows.Media.Animation;

namespace LTools.Views.Controls;

/// <summary>
/// 把 <see cref="GridLength"/> 从 <see cref="From"/> 动到 <see cref="To"/>：
/// 动作编辑器左右栏收起 / 展开要动 <see cref="ColumnDefinition.Width"/>，WPF 没有内置类型。
/// </summary>
/// <remarks>
/// 只处理像素宽度（Star / Auto 不参与动画）。缓动固定 ease-out cubic：栏位收起要「快起慢停」，
/// 开头跟手、末尾不撞墙。时长由调用方的 <c>Duration</c> 决定（当前 180ms）。
/// </remarks>
internal sealed class GridLengthAnimation : AnimationTimeline
{
    public static readonly DependencyProperty FromProperty = DependencyProperty.Register(
        nameof(From), typeof(GridLength), typeof(GridLengthAnimation),
        new PropertyMetadata(new GridLength(0)));

    public static readonly DependencyProperty ToProperty = DependencyProperty.Register(
        nameof(To), typeof(GridLength), typeof(GridLengthAnimation),
        new PropertyMetadata(new GridLength(0)));

    public GridLength From
    {
        get => (GridLength)GetValue(FromProperty);
        set => SetValue(FromProperty, value);
    }

    public GridLength To
    {
        get => (GridLength)GetValue(ToProperty);
        set => SetValue(ToProperty, value);
    }

    public override Type TargetPropertyType => typeof(GridLength);

    protected override Freezable CreateInstanceCore() => new GridLengthAnimation();

    public override object GetCurrentValue(object defaultOriginValue, object defaultDestinationValue,
        AnimationClock clock)
    {
        double progress = clock.CurrentProgress ?? 0;
        progress = 1 - Math.Pow(1 - progress, 3);

        double from = From.Value;
        double to = To.Value;
        return new GridLength(from + (to - from) * progress);
    }
}
