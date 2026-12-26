using System;
using System.Collections.Generic;
using System.Windows;

namespace LTools.Core;

/// <summary>
/// 与窗口无关的屏幕落点纯函数：面板居中夹取、提示卡片六方向锚点与堆叠。
/// </summary>
/// <remarks>
/// <para>
/// 输入一律是**实时查询出来的**显示器物理工作区或该显示器 DIP 工作区（<see cref="Native.Screens"/> /
/// <c>ScreenGeometry</c>），不读 <c>SystemParameters.WorkArea</c>，也不缓存任何屏幕矩形 / 比例。
/// </para>
/// <para>
/// 只保留一份算法：调用方负责把单位换对，<c>--selftest</c> 直接按 96/120/144/192、副屏负坐标、
/// 任务栏换边断言。
/// </para>
/// </remarks>
internal static class ScreenPlacement
{
    /// <summary>提示卡片离工作区边的间距（DIP）。</summary>
    public const double ToastMargin = 12;

    /// <summary>同方向多张提示卡片之间的间距（DIP）。</summary>
    public const double ToastGap = 8;

    /// <summary>
    /// 面板以光标为中心展开，越界时整体平移进目标显示器工作区（物理像素）。
    /// 与旧 <c>PlaceAtCursor</c> 的夹取口径一致：先居中，右 / 下越界往左 / 上贴，最后夹回左上。
    /// </summary>
    public static Int32Rect PlacePanelCentered(Int32Rect work, int cursorX, int cursorY, int width, int height)
    {
        int w = Math.Max(1, width);
        int h = Math.Max(1, height);
        int left = cursorX - w / 2;
        int top = cursorY - h / 2;

        int minLeft = work.X;
        int minTop = work.Y;
        int maxLeft = Math.Max(minLeft, work.X + work.Width - w);
        int maxTop = Math.Max(minTop, work.Y + work.Height - h);

        if (left > maxLeft) left = maxLeft;
        if (left < minLeft) left = minLeft;
        if (top > maxTop) top = maxTop;
        if (top < minTop) top = minTop;

        return new Int32Rect(left, top, w, h);
    }

    /// <summary>
    /// 同方向一组提示卡片的左上角坐标（DIP，最新的一张排在最前）。
    /// 保持原 <c>ToastService.Reflow</c> 的语义：底部方向最新贴底往上堆，顶部方向最新贴顶往下堆。
    /// </summary>
    /// <param name="sizesNewestFirst">卡片尺寸（DIP，最新 → 最旧）。</param>
    /// <param name="position">六种贴边方向之一。</param>
    /// <param name="workDip">目标显示器工作区（DIP）。</param>
    /// <param name="margin">离工作区边距（DIP）。</param>
    /// <param name="gap">卡片间距（DIP）。</param>
    public static List<Point> ToastStack(
        IReadOnlyList<Size> sizesNewestFirst, ToastPosition position, Rect workDip,
        double margin = ToastMargin, double gap = ToastGap)
    {
        var result = new List<Point>(sizesNewestFirst.Count);
        bool top = position is ToastPosition.topLeft or ToastPosition.topCenter or ToastPosition.topRight;
        double edge = top ? workDip.Top + margin : workDip.Bottom - margin;

        for (int i = 0; i < sizesNewestFirst.Count; i++)
        {
            Size size = sizesNewestFirst[i];
            double width = Math.Max(0, size.Width);
            double height = Math.Max(0, size.Height);

            double left = Math.Round(position switch
            {
                ToastPosition.bottomLeft or ToastPosition.topLeft => workDip.Left + margin,
                ToastPosition.bottomCenter or ToastPosition.topCenter => workDip.Left + (workDip.Width - width) / 2,
                _ => workDip.Right - margin - width,
            });

            double topValue;
            if (top)
            {
                topValue = Math.Round(edge);
                edge += height + gap;
            }
            else
            {
                edge -= height;
                topValue = Math.Round(edge);
                edge -= gap;
            }

            result.Add(new Point(left, topValue));
        }

        return result;
    }
}
