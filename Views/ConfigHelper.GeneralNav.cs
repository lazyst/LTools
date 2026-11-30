using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LTools.Features;

namespace LTools.Views;

/// <summary>
/// 「通用」页顶部的页内锚点条：这一页有 6 个模块、约三屏高，chip 只把对应的那一段滚到顶部。
/// </summary>
/// <remarks>
/// <para>
/// **只定位、不切页**（与动作编辑器左栏的分类导航同一个口径）：所有卡片一直平铺，滚动时高亮跟着走。
/// 条目不在 XAML 里另列一份——按 <c>GeneralStack</c> 直接子级里的 <c>SectionLabel</c> 标题生成，
/// 以后加一段设置（照原样加标题 + 卡片）不用改这里。
/// </para>
/// <para>
/// 末尾留白由 <see cref="ScrollAnchors.PadHeight"/> 算：没有它最后一个锚点永远滚不到顶部，
/// 用户点「脚本」只会滚一半。判定与留白两个纯函数和编辑器分类导航共用一份。
/// </para>
/// </remarks>
public partial class ConfigHelperWindow
{
    private const string AnchorActiveTag = "Active";
    private const double GeneralAnchorTolerance = 8;

    private readonly List<(string Label, FrameworkElement Anchor)> _generalSections = new();
    private readonly List<Button> _generalNavButtons = new();
    private int _generalNavActive = -1;
    private DispatcherTimer? _generalScrollRetry;

    /// <summary>按小节标题建 chip（构造期调一次；标题没变就永远不用重建）。</summary>
    private void BuildGeneralNav()
    {
        if (_generalSections.Count > 0) return;

        var sectionStyle = TryFindResource("SectionLabel") as Style;
        if (sectionStyle == null) return;

        // 只看直接子级：行标签（「左键双击」+ 下拉那种）在卡片内部，不是小节标题。
        foreach (object child in GeneralStack.Children)
        {
            if (child is not TextBlock block || !ReferenceEquals(block.Style, sectionStyle)) continue;
            string label = block.Text?.Trim() ?? "";
            if (label.Length > 0) _generalSections.Add((label, block));
        }
        if (_generalSections.Count == 0) return;

        var chipStyle = TryFindResource("AnchorChipBtn") as Style;
        for (int i = 0; i < _generalSections.Count; i++)
        {
            int index = i;   // 闭包别捕获循环变量
            string label = _generalSections[i].Label;
            var chip = new Button
            {
                Content = label,
                Style = chipStyle,
                ToolTip = "把「" + label + "」滚到顶部",
            };
            chip.Click += (_, _) => ScrollToGeneralSection(index);
            _generalNavButtons.Add(chip);
            GeneralNavHost.Children.Add(chip);
        }

        SetGeneralNavActive(0);
    }

    // ============ 点击 / 定位 ============

    /// <summary>搜索跳转用：把同名的那一节滚到顶部（找不到就算了，高亮 / BringIntoView 照旧）。</summary>
    private void RevealGeneralSection(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return;
        string want = title.Trim();
        for (int i = 0; i < _generalSections.Count; i++)
        {
            if (!string.Equals(_generalSections[i].Label, want, StringComparison.Ordinal)) continue;
            ScrollToGeneralSection(i);
            return;
        }
    }

    /// <summary>把第 <paramref name="index"/> 节的标题滚到视图顶部。</summary>
    private void ScrollToGeneralSection(int index, bool allowRetry = true)
    {
        if (index < 0 || index >= _generalSections.Count) return;

        // 先把末尾留白算好再读可滚距离：否则最后一段永远滚不到顶部。
        UpdateGeneralPad();
        GeneralScroll.UpdateLayout();

        double target = StackY(_generalSections[index].Anchor);
        if (double.IsNaN(target)) return;
        double max = Math.Max(0, GeneralScroll.ScrollableHeight);

        // 刚显示 / 刚切页，高度还没量好：只重试一次，别无限排队把 UI 线程堵死。
        if (target > 0.5 && max <= 0.5)
        {
            if (!allowRetry || _generalScrollRetry != null)
            {
                // 内容本来就装得下（没有可滚距离）：不用滚，但高亮仍要跟上这次点击。
                SetGeneralNavActive(index);
                return;
            }

            var retry = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            _generalScrollRetry = retry;
            retry.Tick += (_, _) =>
            {
                retry.Stop();
                if (ReferenceEquals(_generalScrollRetry, retry)) _generalScrollRetry = null;
                ScrollToGeneralSection(index, allowRetry: false);
            };
            retry.Start();
            return;
        }

        GeneralScroll.ScrollToVerticalOffset(Math.Clamp(target, 0, max));
        SetGeneralNavActive(index);
    }

    /// <summary>
    /// 元素在滚动内容里的 Y（相对 <c>GeneralStack</c> 顶部，与 <c>VerticalOffset</c> 同一口径：
    /// **不含** ScrollViewer 的内边距——带上它就会多滚十几像素，标题被切掉一半）。
    /// </summary>
    private double StackY(FrameworkElement element)
    {
        try { return element.TranslatePoint(new Point(0, 0), GeneralStack).Y; }
        catch (InvalidOperationException) { return double.NaN; }
    }

    // ============ 滚动同步 / 末尾留白 ============

    private void GeneralScroll_ScrollChanged(object sender, ScrollChangedEventArgs e) => SyncGeneralNav();

    private void GeneralScroll_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateGeneralPad();
        SyncGeneralNav();
    }

    /// <summary>高亮「视口顶部所在的那一节」；只是「你在哪一段」，不改内容、不写盘。</summary>
    private void SyncGeneralNav()
    {
        if (_generalNavButtons.Count == 0 || _generalNavButtons.Count != _generalSections.Count) return;

        // 页面还没显示 / 还没量好：别把过渡态当成用户滚到的那一节。
        if (GeneralScroll.ViewportHeight <= 0)
        {
            SetGeneralNavActive(0);
            return;
        }

        var tops = new List<double>(_generalSections.Count);
        foreach (var (_, anchor) in _generalSections)
        {
            double top = StackY(anchor);
            if (double.IsNaN(top)) return;
            tops.Add(top);
        }

        SetGeneralNavActive(ScrollAnchors.ActiveIndex(tops, GeneralScroll.VerticalOffset,
            GeneralScroll.ScrollableHeight, GeneralAnchorTolerance));
    }

    private void SetGeneralNavActive(int index)
    {
        if (index < 0 || index >= _generalNavButtons.Count || _generalNavActive == index) return;
        _generalNavActive = index;
        for (int i = 0; i < _generalNavButtons.Count; i++)
            _generalNavButtons[i].Tag = i == index ? AnchorActiveTag : null;
    }

    /// <summary>
    /// 末尾留白：高度 = 视口高 − 最后一节的高，让最后一个锚点也能把标题滚到视图顶部。
    /// 按「去掉留白后的内容高」一次算到位，不做增量反馈（不会来回抖）。
    /// </summary>
    private void UpdateGeneralPad()
    {
        if (_generalSections.Count < 2) { GeneralPad.Height = 0; return; }

        GeneralScroll.UpdateLayout();
        if (GeneralScroll.ViewportHeight <= 0) return;

        double contentWithoutPad = GeneralStack.ActualHeight - GeneralPad.Height;
        double lastTop = StackY(_generalSections[^1].Anchor);
        if (double.IsNaN(lastTop)) return;

        double want = ScrollAnchors.PadHeight(GeneralScroll.ViewportHeight, contentWithoutPad, lastTop);
        if (Math.Abs(want - GeneralPad.Height) > 0.5) GeneralPad.Height = want;
    }
}
