using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;

namespace LTools.Views.Controls;

/// <summary>分组轨道锚点的目标尺寸与过渡时长（纯数值，供控件与自测共用）。</summary>
internal static class RailBarMetrics
{
    public const double IdleWidth = 12;
    public const double ActiveWidth = 16;
    public const double HoverWidth = 20;
    public const double IdleHeight = 3;
    public const double EmphasisHeight = 4;
    public const int TransitionMs = 180;
}

/// <summary>
/// 超级面板左缘的分组锚点按钮：常态短横线、当前分组主色长线、鼠标悬停最长（主色 / 深灰由模板触发器着色）；
/// 当前状态或悬停变化时按 <see cref="RailBarMetrics.TransitionMs"/> 缓出平滑伸缩，避免长度跳变。
/// 点击滚动、右键菜单与防误触拖拽仍由 <see cref="GroupRailController"/> 负责。
/// </summary>
public sealed class GroupAnchorBar : Button
{
    private Border? _bar;
    private bool _active;

    public GroupAnchorBar()
    {
        MouseEnter += (_, _) => ApplyBar(animate: true);
        MouseLeave += (_, _) => ApplyBar(animate: true);
    }

    /// <summary>是否为当前视口所在分组；切换时只在同一段过渡里伸缩。</summary>
    public bool IsActive
    {
        get => _active;
        set
        {
            if (_active == value) return;
            _active = value;
            Tag = value ? "Active" : null;
            ApplyBar(animate: _bar != null);
        }
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _bar = GetTemplateChild("bar") as Border;
        ApplyBar(animate: false);
    }

    private void ApplyBar(bool animate)
    {
        if (_bar == null) return;

        bool hover = IsMouseOver;
        double width = hover ? RailBarMetrics.HoverWidth
            : _active ? RailBarMetrics.ActiveWidth
            : RailBarMetrics.IdleWidth;
        double height = hover || _active ? RailBarMetrics.EmphasisHeight : RailBarMetrics.IdleHeight;

        if (!animate)
        {
            _bar.BeginAnimation(FrameworkElement.WidthProperty, null);
            _bar.BeginAnimation(FrameworkElement.HeightProperty, null);
            _bar.Width = width;
            _bar.Height = height;
            return;
        }

        double currentWidth = _bar.GetValue(FrameworkElement.WidthProperty) is double w && !double.IsNaN(w)
            ? w
            : RailBarMetrics.IdleWidth;
        double currentHeight = _bar.GetValue(FrameworkElement.HeightProperty) is double h && !double.IsNaN(h)
            ? h
            : RailBarMetrics.IdleHeight;
        if (Math.Abs(currentWidth - width) < 0.05 && Math.Abs(currentHeight - height) < 0.05) return;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(RailBarMetrics.TransitionMs);
        _bar.BeginAnimation(FrameworkElement.WidthProperty,
            new DoubleAnimation(currentWidth, width, duration) { EasingFunction = ease, FillBehavior = FillBehavior.HoldEnd });
        _bar.BeginAnimation(FrameworkElement.HeightProperty,
            new DoubleAnimation(currentHeight, height, duration) { EasingFunction = ease, FillBehavior = FillBehavior.HoldEnd });
    }
}
