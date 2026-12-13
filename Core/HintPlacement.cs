using System.Windows;

namespace LTools.Core;

/// <summary>
/// 跟随鼠标的轻提示落在哪：光标右下方，贴屏幕边时自动翻到另一侧。
/// </summary>
/// <remarks>
/// <para>
/// 纯几何、不含 DPI 换算与窗口对象：调用方把光标与工作区都换成 DIP 再传进来，
/// 所以 <c>--selftest</c> 能直接按「中部 / 右侧贴边 / 底部贴边」断言，不必开窗口。
/// </para>
/// <para>
/// **只有这一份落点算法**：跟随鼠标的提示都走这里，别在窗口里再写一套 if。
/// 偏移量是两个常量：正常时离光标 <see cref="Gap"/>，贴边时也留同样的间距，并至少离屏幕边
/// <see cref="EdgePad"/>（工作区外不含任务栏，所以抬起后不会压到任务栏上）。
/// </para>
/// </remarks>
internal static class HintPlacement
{
    /// <summary>与光标的间距（DIP）：四个方向都同值，翻边后不会忽远忽近。</summary>
    public const double Gap = 16;

    /// <summary>贴屏幕边时至少留的空（DIP）。</summary>
    public const double EdgePad = 8;

    /// <summary>算出提示矩形（DIP）。锚点是光标，<paramref name="workArea"/> 是光标所在显示器的可用工作区。</summary>
    public static Rect Place(Point anchor, Size size, Rect workArea)
    {
        double w = Math.Max(0, size.Width);
        double h = Math.Max(0, size.Height);

        double x = anchor.X + Gap;
        if (x + w > workArea.Right - EdgePad) x = anchor.X - w - Gap;   // 右边放不下 → 翻到光标左侧
        x = Math.Clamp(x, workArea.Left + EdgePad,
            Math.Max(workArea.Left + EdgePad, workArea.Right - EdgePad - w));

        double y = anchor.Y + Gap;
        if (y + h > workArea.Bottom - EdgePad) y = anchor.Y - h - Gap;  // 下边放不下 → 翻到光标上方
        y = Math.Clamp(y, workArea.Top + EdgePad,
            Math.Max(workArea.Top + EdgePad, workArea.Bottom - EdgePad - h));

        return new Rect(x, y, w, h);
    }
}
