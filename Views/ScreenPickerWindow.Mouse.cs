using System.Windows;
using System.Windows.Input;

namespace LTools.Views;

/// <summary>
/// ScreenPickerWindow 的「鼠标」部分：移动画十字准线，单击即确认；
/// 「屏幕拖动」模式下按住拖一次才确认（起点高亮、画一条到光标的虚线）。
/// </summary>
public partial class ScreenPickerWindow : Window
{
    // 全部用窗口级 Preview 事件：窗口自己处理，不依赖 Canvas 的命中（取点没有可选中的子元素）。

    private void Window_MouseMove(object sender, MouseEventArgs e)
    {
        Point dip = Clamp(e.GetPosition(Layer));
        if (_dragMode && _dragging) { UpdateDrag(dip); return; }
        UpdateCrosshair(dip);
    }

    private void Window_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;

        Point dip = Clamp(e.GetPosition(Layer));

        // 拖动模式：按下只是「选起点」，松手才确认（与单击取点区分开）。
        if (_dragMode)
        {
            StartDrag(dip);
            e.Handled = true;
            return;
        }

        UpdateCrosshair(dip);
        ConfirmPoint();
        e.Handled = true;
    }

    private void Window_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragMode || e.ChangedButton != MouseButton.Left || !_dragging) return;

        UpdateDrag(Clamp(e.GetPosition(Layer)));
        ConfirmDrag();
        e.Handled = true;
    }
}
