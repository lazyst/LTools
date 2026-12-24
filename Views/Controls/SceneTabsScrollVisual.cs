using System.Windows;

namespace LTools.Views.Controls;

/// <summary>
/// 场景标签条专属滚动条的视觉状态（XAML 触发器用）：鼠标进入整条场景导航栏区域或按住滑块拖动时
/// <see cref="IsHotProperty"/> 为 true，滑块显示 5px 圆角胶囊；平时显示 1px 细下划线。
/// 附加属性带继承，设在标签条宿主 Grid 上即可覆盖里面的 Thumb；只给两条场景标签条用，不动分组轨道与全局隐式滚动条。
/// </summary>
public static class SceneTabsScrollVisual
{
    public static readonly DependencyProperty IsHotProperty = DependencyProperty.RegisterAttached(
        "IsHot", typeof(bool), typeof(SceneTabsScrollVisual),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    public static bool GetIsHot(DependencyObject d) => (bool)d.GetValue(IsHotProperty);

    public static void SetIsHot(DependencyObject d, bool value) => d.SetValue(IsHotProperty, value);
}

/// <summary>
/// 场景标签条滚动条「细下划线 ↔ 胶囊」的悬停/拖动状态机（纯逻辑，<c>--selftest</c> 直接断言）：
/// 鼠标在标签条宿主区域内（含标签空白与加号）即加粗，离开收回；滑块拖动期间保持加粗，
/// 拖动结束按指针是否仍在宿主内决定是否收回。命中区保持 10px，只有胶囊高度/圆角变化，不引发布局跳动。
/// </summary>
internal sealed class SceneTabsHotState
{
    public const double HitHeight = 10;
    public const double IdleThickness = 1;
    public const double IdleCornerRadius = 0.5;
    public const double HotThickness = 5;
    public const double HotCornerRadius = 2.5;

    public bool HostHovered { get; private set; }
    public bool Dragging { get; private set; }
    public bool IsHot => HostHovered || Dragging;

    public double Thickness => IsHot ? HotThickness : IdleThickness;
    public double CornerRadius => IsHot ? HotCornerRadius : IdleCornerRadius;

    public void HostEnter() => HostHovered = true;

    public void HostLeave() => HostHovered = false;

    public void DragStarted() => Dragging = true;

    public void DragCompleted(bool pointerInHost)
    {
        Dragging = false;
        HostHovered = pointerInHost;
    }
}
