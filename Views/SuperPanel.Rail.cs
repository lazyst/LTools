using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using LTools.Config;
using LTools.Features.Panel;
using LTools.Views.Controls;

namespace LTools.Views;

/// <summary>
/// 超级面板左缘分组轨道：每区一个 <see cref="GroupRailController"/>，
/// 轨道整列在区块高度内垂直居中，分组太多溢出时改为贴顶并允许自身滚动。
/// </summary>
public partial class SuperPanelWindow
{
    private GroupRailController _globalRail = null!;
    private GroupRailController _contextRail = null!;

    private void ConfigureRailHost(FrameworkElement host, ScrollViewer scroll)
    {
        void Fit()
        {
            double height = host.ActualHeight;
            if (height <= 0) return;
            double max = Math.Max(0, height - 12);
            if (Math.Abs(scroll.MaxHeight - max) > 0.5) scroll.MaxHeight = max;
        }

        host.SizeChanged += (_, _) => Fit();
        Fit();
    }

    private bool MoveRailGroup(bool global, int from, int to)
    {
        List<PanelGroupDto> groups = ZoneGroups(global);
        if (!PanelLibrary.MoveGroup(groups, from, to)) return false;

        ScrollViewer scroll = global ? GlobalScroll : ContextScroll;
        double offset = scroll.VerticalOffset;
        if (global) BuildGlobal();
        else BuildContext();

        scroll.UpdateLayout();
        scroll.ScrollToVerticalOffset(Math.Clamp(offset, 0, Math.Max(0, scroll.ScrollableHeight)));
        scroll.UpdateLayout();
        if (global)
            SyncRail(scroll, GlobalGroups, _globalRailBars, _globalAnchors);
        else
            SyncRail(scroll, ContextGroups, _contextRailBars, _contextAnchors);
        UpdateRailViewport(global);
        return true;
    }

    private void UpdateRailViewport(bool global)
    {
        FrameworkElement host = global ? GlobalRailHost : ContextRailHost;
        ScrollViewer scroll = global ? GlobalRailScroll : ContextRailScroll;
        double height = host.ActualHeight;
        if (height <= 0) return;
        double max = Math.Max(0, height - 12);
        if (Math.Abs(scroll.MaxHeight - max) > 0.5) scroll.MaxHeight = max;
    }
}
