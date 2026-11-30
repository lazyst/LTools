using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace LTools.Views;

/// <summary>
/// ScreenPickerWindow 的「拖动取值」部分：按住左键从起点拖到终点，
/// 一次拿到两个点（调用方据此填起点 + 位移，或者起点 + 目标坐标）。
/// </summary>
/// <remarks>
/// 起点在按下时就固定，光标只是一直画到终点；松手才确认。
/// 只点一下（位移 0）不算拖动，遮罩留着让用户接着拖——位移 0 的拖动没有意义。
/// </remarks>
public partial class ScreenPickerWindow : Window
{
    private bool _dragging;
    private Point _dragFromDip;
    private int _dragFromImageX, _dragFromImageY;
    private int _dragToImageX, _dragToImageY;

    /// <summary>拖动起点 / 终点的屏幕物理坐标（<see cref="Confirmed"/> 为 true 时有效）。</summary>
    public int DragFromX { get; private set; }
    public int DragFromY { get; private set; }
    public int DragToX { get; private set; }
    public int DragToY { get; private set; }

    private void StartDrag(Point dip)
    {
        _dragging = true;
        _dragFromDip = dip;
        (_dragFromImageX, _dragFromImageY) = ToImage(dip);

        DragFrom.Visibility = Visibility.Visible;
        Canvas.SetLeft(DragFrom, dip.X - DragFrom.Width / 2);
        Canvas.SetTop(DragFrom, dip.Y - DragFrom.Height / 2);

        UpdateDrag(dip);
    }

    private void UpdateDrag(Point dip)
    {
        (_dragToImageX, _dragToImageY) = ToImage(dip);

        DragLine.Visibility = Visibility.Visible;
        DragLine.X1 = _dragFromDip.X;
        DragLine.Y1 = _dragFromDip.Y;
        DragLine.X2 = dip.X;
        DragLine.Y2 = dip.Y;

        DragTo.Visibility = Visibility.Visible;
        Canvas.SetLeft(DragTo, dip.X - DragTo.Width / 2);
        Canvas.SetTop(DragTo, dip.Y - DragTo.Height / 2);

        UpdateCrosshair(dip);

        int fromX = _monitor.X + _dragFromImageX, fromY = _monitor.Y + _dragFromImageY;
        int toX = _monitor.X + _dragToImageX, toY = _monitor.Y + _dragToImageY;
        InfoText.Text = $"{fromX}, {fromY} → {toX}, {toY}   Δ {toX - fromX}, {toY - fromY}";
        PlaceInfo(dip);
    }

    private void ConfirmDrag()
    {
        if (_dragToImageX == _dragFromImageX && _dragToImageY == _dragFromImageY)
        {
            // 只是点了一下：不算拖动，保持遮罩让用户接着拖。
            _dragging = false;
            InfoText.Text = "请按住左键拖动（单击不会取值）";
            return;
        }

        DragFromX = _monitor.X + _dragFromImageX;
        DragFromY = _monitor.Y + _dragFromImageY;
        DragToX = _monitor.X + _dragToImageX;
        DragToY = _monitor.Y + _dragToImageY;
        Confirmed = true;
        Close();
    }
}
