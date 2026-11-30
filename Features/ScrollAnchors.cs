using System;
using System.Collections.Generic;

namespace LTools.Features;

/// <summary>
/// 「滚动锚点条」的判定：视口顶部落在哪一段、末尾要留多高才能让最后一段滚到顶部。
/// </summary>
/// <remarks>
/// <para>
/// 两个用户：动作编辑器左栏的分类导航（<see cref="CategoryNav"/>，多一项「全部分类」）与
/// 设置「通用」页顶部的页内锚点条（<c>ConfigHelper.GeneralNav</c>，与各节 1:1）。
/// 数学完全一样，所以判定只放在这一处——两处各写一份的话，「滚到底算最后一段」「留白高度」
/// 这类边界会在其中一边先被改坏。
/// </para>
/// <para>
/// 纯函数，<c>--selftest</c> 直接断言（不用开窗口）。
/// </para>
/// </remarks>
internal static class ScrollAnchors
{
    /// <summary>
    /// 滚动到 <paramref name="offset"/> 时高亮第几个锚点（与 <paramref name="anchorTops"/> 同序，1:1）。
    /// </summary>
    /// <param name="anchorTops">每个锚点标题相对内容顶部的 Y。</param>
    /// <param name="offset">滚动偏移。</param>
    /// <param name="scrollableHeight">可滚距离；滚到底算最后一个锚点。</param>
    /// <param name="tolerance">「已经到这一段的顶上」的容差（抵消留白 / 内边距带来的几像素差）。</param>
    public static int ActiveIndex(IReadOnlyList<double> anchorTops, double offset,
                                  double scrollableHeight, double tolerance = 8) =>
        Math.Max(0, ActiveIndexOrNone(anchorTops, offset, scrollableHeight, tolerance));

    /// <summary>
    /// 与 <see cref="ActiveIndex"/> 相同，但「一段都还没到」返回 <c>-1</c>。
    /// 给前面还有一项「全部分类」这种合成锚点的调用方用（它要区分「还没进第一段」与「在第一段里」）。
    /// </summary>
    public static int ActiveIndexOrNone(IReadOnlyList<double> anchorTops, double offset,
                                        double scrollableHeight, double tolerance = 8)
    {
        if (anchorTops.Count == 0) return -1;

        int active = -1;
        for (int i = 0; i < anchorTops.Count; i++)
        {
            if (anchorTops[i] - offset <= tolerance) active = i;
            else break;
        }

        // 最后一个锚点本来滚不到顶部（末尾留白还没算好 / 视口差几像素）：滚到底就算它。
        if (scrollableHeight > 0 && offset >= scrollableHeight - 1)
            active = anchorTops.Count - 1;

        return active;
    }

    /// <summary>
    /// 末尾留白高度：让最后一个锚点的标题也能滚到视图顶部。纯函数。
    /// 目标 = 「最后一个锚点顶部 + 一屏 = 总内容高」，所以留白 = 视口高 − 最后一块的高。
    /// </summary>
    /// <param name="viewportHeight">视口高。</param>
    /// <param name="contentWithoutPad">去掉留白后的内容总高。</param>
    /// <param name="lastTop">最后一个锚点标题相对内容顶部的 Y。</param>
    public static double PadHeight(double viewportHeight, double contentWithoutPad, double lastTop)
    {
        if (viewportHeight <= 0) return 0;
        double lastBlock = Math.Max(0, contentWithoutPad - lastTop);
        return Math.Max(0, viewportHeight - lastBlock);
    }
}
