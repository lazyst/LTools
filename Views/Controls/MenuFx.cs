using System;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace LTools.Views.Controls;

/// <summary>
/// 菜单里的「父项 → 子菜单」：点一下就展开，悬停短暂停留后展开（和主流菜单一致，不等系统的 400ms）。
/// </summary>
/// <remarks>
/// <para>
/// 悬浮项右键菜单与「模拟按键」的分类下拉共用这一份实现——两处的坑完全一样，别再各写一套。
/// </para>
/// <para>
/// 悬停延迟 <see cref="HoverOpenMs"/> = 260ms：WPF 默认要等系统的 <c>MenuShowDelay</c>
/// （默认 400ms），点父项本身又毫无反应（「菜单点不动」最容易被当成 bug 的地方）。
/// 现在点了立即展开；悬停走 260ms——比系统快，又不会像「立即展开」那样，鼠标只是路过
/// 就把一路上的子菜单全弹出来。
/// </para>
/// <para>
/// 斜穿相邻项时由 <see cref="MenuCone"/>（预测锥 / safe triangle）罩着：通道里不展开邻项、
/// 不换子菜单，停多久都不换；明确走出通道后才交给指针下那一项。
/// </para>
/// </remarks>
internal static class MenuFx
{
    /// <summary>
    /// 悬停多久展开子菜单（毫秒，默认 260；点了立即展开）。
    /// </summary>
    /// <remarks>
    /// 别改回 0：立即展开会让鼠标竖着扫过菜单时一路弹出子菜单，用户根本没想选。
    /// 主流菜单也会留这一小段停留时间。用可写字段而不是 <c>const</c>：冒烟要临时调。
    /// </remarks>
    internal static int HoverOpenMs = 260;

    /// <summary>
    /// 指针离开「父项 + 子菜单」多久才收起（毫秒，默认 260）。
    /// </summary>
    /// <remarks>
    /// 必须有这段宽限：父项与子菜单是两个窗口，指针斜着往子菜单里挪的那一瞬间两边都不在，
    /// 立刻收的话子菜单会在光标下「一过去就消失」（用户实测报过）。宽限期间指针回到任一边就取消，
    /// 所以它对手感几乎无感——移开之后不会黏着不走，只是不再「一碰就散」。
    /// </remarks>
    internal static int HoverCloseMs = 260;

    /// <summary>建一个「点一下就展开、悬停也展开」的父项，并挂进 <paramref name="menu"/>。</summary>
    internal static MenuItem Submenu(ItemsControl menu, string header) => Submenu(menu, (object)header);

    /// <summary>
    /// 同上，但父项标题用现成的元素：托盘菜单的每一项标题左侧都留了状态点列（保证文字对齐），
    /// 子菜单父项也要照那个样子排，否则它比别的项左出一截。
    /// </summary>
    internal static MenuItem Submenu(ItemsControl menu, object header)
    {
        var mi = Create(header);
        menu.Items.Add(mi);
        return mi;
    }

    /// <summary>
    /// 建一个带子菜单的父项，但不挂进容器（调用方自己 <c>Items.Add</c>）。
    /// 给「先建好、后面按条件再挂」的菜单用（动作编辑器插步骤的分类菜单）。
    /// </summary>
    internal static MenuItem Create(object header) => CreateCore(header, activate: null);

    /// <summary>
    /// 建一个「可点击的子菜单父项」：悬停 / 点右侧箭头仍只展开子菜单，左键点击模块头部
    /// （或聚焦时按 Enter/Space）触发一次 <paramref name="activate"/>，不依赖 WPF 带子菜单项默认点击。
    /// </summary>
    internal static MenuItem CreateActionable(object header, Action activate)
    {
        ArgumentNullException.ThrowIfNull(activate);
        return CreateCore(header, activate);
    }

    private static MenuItem CreateCore(object header, Action? activate)
    {
        var mi = new MenuItem { Header = header };
        bool activated = false;
        bool pressedHeader = false;
        bool pressedArrow = false;

        void ActivateOnce()
        {
            if (activate == null || activated || !mi.IsEnabled) return;
            activated = true;
            activate();
        }

        if (activate == null)
        {
            mi.Click += (_, e) =>
            {
                // 只认这一项自己：子菜单里叶子项的 Click 会沿逻辑树冒泡到父项，
                // 不拦住会把父菜单重新展开一遍（同步布局几十毫秒，正好卡住菜单关闭）。
                if (!ReferenceEquals(e.OriginalSource, mi)) return;

                // 点击优先于预测锥：用户在通道里明确点了一项，就让它展开，别被 Tick / Arm 收回去
                MenuCone.Override(mi);
                mi.IsSubmenuOpen = true;
            };
        }
        else
        {
            mi.PreviewMouseLeftButtonDown += (_, e) =>
            {
                if (e.ChangedButton != MouseButton.Left || !mi.IsEnabled) return;
                if (IsInArrow(mi, e.OriginalSource))
                {
                    pressedArrow = true;
                    pressedHeader = false;
                }
                else if (IsHeaderSource(mi, e.OriginalSource))
                {
                    pressedHeader = true;
                    pressedArrow = false;
                }
                else
                {
                    pressedHeader = false;
                    pressedArrow = false;
                }
            };

            mi.PreviewMouseLeftButtonUp += (_, e) =>
            {
                if (e.ChangedButton != MouseButton.Left) return;

                bool header = pressedHeader;
                bool arrow = pressedArrow;
                pressedHeader = false;
                pressedArrow = false;
                if (!mi.IsEnabled) return;

                if (arrow && IsInArrow(mi, e.OriginalSource))
                {
                    e.Handled = true;
                    MenuCone.Override(mi);
                    mi.IsSubmenuOpen = true;
                    return;
                }

                if (header && IsHeaderSource(mi, e.OriginalSource))
                {
                    e.Handled = true;
                    ActivateOnce();
                }
            };

            mi.Click += (_, e) =>
            {
                if (!IsHeaderSource(mi, e.OriginalSource)) return;

                if (IsInArrow(mi, e.OriginalSource))
                {
                    MenuCone.Override(mi);
                    mi.IsSubmenuOpen = true;
                    return;
                }

                ActivateOnce();
            };

            mi.PreviewKeyDown += (_, e) =>
            {
                if (e.Key is not (Key.Enter or Key.Space)) return;
                if (!IsHeaderSource(mi, e.OriginalSource)) return;
                e.Handled = true;
                ActivateOnce();
            };
        }

        DispatcherTimer? openTimer = null;
        DispatcherTimer? closeTimer = null;
        UIElement? popupChild = null;

        bool Anywhere() => PointerInside(mi) || (popupChild != null && PointerInside(popupChild));

        void OpenNow()
        {
            if (!mi.IsSubmenuOpen) mi.IsSubmenuOpen = true;
        }

        // 悬停展开：停一小会儿（默认 260ms），点了立即展开
        mi.MouseEnter += (_, _) =>
        {
            closeTimer?.Stop();

            // 预测锥：指针正在往**另一个**子菜单走的通道里，只是路过这一项 → 不展开、也不点亮它
            if (MenuCone.BlocksOpen(mi)) return;

            if (mi.IsSubmenuOpen) return;
            if (HoverOpenMs <= 0)
            {
                OpenNow();
                return;
            }

            openTimer ??= NewTimer(() =>
            {
                openTimer!.Stop();
                if (mi.IsMouseOver && !MenuCone.BlocksOpen(mi)) OpenNow();
            }, HoverOpenMs);
            openTimer.Stop();
            openTimer.Start();
        };

        // 离开父项：先记着「可能要收」，给指针挪进子菜单的时间；指针回到任一边就取消。
        mi.MouseLeave += (_, _) =>
        {
            pressedHeader = false;
            pressedArrow = false;
            openTimer?.Stop();
            ScheduleClose();
        };

        mi.SubmenuOpened += (_, _) =>
        {
            // 预测锥布在这里：子菜单一开，指针往它走的通道就开始生效
            MenuCone.Arm(mi);

            if (popupChild != null) return;
            popupChild = MenuCone.PopupChild(mi);
            if (popupChild == null) return;
            popupChild.MouseEnter += (_, _) => closeTimer?.Stop();
            popupChild.MouseLeave += (_, _) => ScheduleClose();
        };

        mi.Unloaded += (_, _) =>
        {
            openTimer?.Stop();
            closeTimer?.Stop();
            MenuCone.Forget(mi);
        };

        return mi;

        // 收起也要自己管：子菜单一开，WPF 就把「离开父项 → 撤高亮 + 收子菜单」挂到
        // MenuShowDelay（默认 400ms）的计时器上；指针直接离开**整个菜单**时它连计时器都不起，
        // 高亮和子菜单会一直挂在那儿（实测：移出菜单 400ms 后 IsHighlighted 仍是 true）。
        void ScheduleClose()
        {
            if (!mi.IsSubmenuOpen) return;

            // 预测锥正压着这一项（指针在往子菜单走的通道里）：宽限计时器让路，别把子菜单收掉
            if (MenuCone.HoldsOwner(mi)) return;

            if (HoverCloseMs <= 0)
            {
                CollapseIfPointerOutside(mi, popupChild);
                return;
            }

            closeTimer ??= NewTimer(() =>
            {
                closeTimer!.Stop();
                // 宽限到点时指针已经在「父项 + 子菜单」里 = 用户是在往子菜单里挪，不收
                if (Anywhere()) return;
                if (MenuCone.HoldsOwner(mi)) return;
                CollapseIfPointerOutside(mi, popupChild);
            }, HoverCloseMs);
            closeTimer.Stop();
            closeTimer.Start();
        }
    }

    /// <summary>事件源是否在本 <see cref="MenuItem"/> 的头部（模板 <c>bd</c> 区域），且不在子菜单 Popup 里。</summary>
    private static bool IsHeaderSource(MenuItem mi, object? source)
    {
        if (source is not DependencyObject start) return false;
        if (IsInsidePopup(mi, start)) return false;

        DependencyObject? node = start;
        for (int guard = 0; node != null && guard < 256; guard++)
        {
            if (ReferenceEquals(node, mi)) return true;
            if (node is MenuItem || node is Popup) return false;
            node = ParentOf(node);
        }
        return false;
    }

    /// <summary>事件源是否在主题模板右侧的箭头部件 <c>Arrow</c> 上（只展开子菜单，不触发默认插入）。</summary>
    private static bool IsInArrow(MenuItem mi, object? source)
    {
        if (source is not DependencyObject start) return false;
        if (mi.Template?.FindName("Arrow", mi) is not DependencyObject arrow) return false;

        DependencyObject? node = start;
        for (int guard = 0; node != null && guard < 256; guard++)
        {
            if (ReferenceEquals(node, arrow)) return true;
            if (ReferenceEquals(node, mi)) return false;
            node = ParentOf(node);
        }
        return false;
    }

    /// <summary>事件源是否落在本项的 <c>PART_Popup</c> 子菜单视觉树里。</summary>
    private static bool IsInsidePopup(MenuItem mi, DependencyObject source)
    {
        if (mi.Template?.FindName("PART_Popup", mi) is not Popup { Child: DependencyObject popupChild })
            return false;

        DependencyObject? node = source;
        for (int guard = 0; node != null && guard < 256; guard++)
        {
            if (ReferenceEquals(node, popupChild)) return true;
            node = ParentOf(node);
        }
        return false;
    }

    private static DependencyObject? ParentOf(DependencyObject node)
    {
        if (node is Visual || node is System.Windows.Media.Media3D.Visual3D)
        {
            try
            {
                DependencyObject? visual = VisualTreeHelper.GetParent(node);
                if (visual != null) return visual;
            }
            catch
            {
                // 元素脱离 PresentationSource：退回逻辑父链
            }
        }
        return LogicalTreeHelper.GetParent(node);
    }

    private static DispatcherTimer NewTimer(Action tick, int ms)
    {
        var timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += (_, _) => tick();
        return timer;
    }

    /// <summary>指针是否落在这个元素的实际矩形里（跨 popup 窗口也算，按屏幕坐标换算）。</summary>
    private static bool PointerInside(UIElement element)
    {
        if (!element.IsVisible || element.RenderSize.Width <= 0 || element.RenderSize.Height <= 0)
            return false;

        try
        {
            var p = Mouse.GetPosition(element);
            return p.X >= 0 && p.Y >= 0
                   && p.X <= element.RenderSize.Width && p.Y <= element.RenderSize.Height;
        }
        catch
        {
            // 元素已经脱离 PresentationSource（子菜单刚拆掉）：当作不在里面
            return false;
        }
    }

    /// <summary>
    /// 「指针在预测锥里划过这一项」：只用于**压掉它的高亮**——WPF 在 MouseEnter 时已经把
    /// <c>IsHighlighted</c> 点亮了，而用户其实是在往另一个子菜单走，邻项闪一下会像「菜单换项」。
    /// 主题里按这个附加属性把底色刷回透明（触发器排在 <c>IsHighlighted</c> 之后，覆盖它）。
    /// </summary>
    public static readonly DependencyProperty ConePassOverProperty = DependencyProperty.RegisterAttached(
        "ConePassOver", typeof(bool), typeof(MenuFx), new PropertyMetadata(false));

    public static bool GetConePassOver(DependencyObject element) =>
        (bool)element.GetValue(ConePassOverProperty);

    public static void SetConePassOver(DependencyObject element, bool value) =>
        element.SetValue(ConePassOverProperty, value);

    /// <summary>
    /// <c>MenuItem.IsHighlighted</c> 的只读 key：公开的 <c>IsHighlightedProperty</c> 不能 <c>SetValue</c>，
    /// 只有配套的 key 能写（WPF 没有别的公开入口）。字段拿不到就退回「不补高亮」，不抛。
    /// </summary>
    private static readonly DependencyPropertyKey? HighlightedKey =
        typeof(MenuItem)
            .GetField("IsHighlightedPropertyKey", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            ?.GetValue(null) as DependencyPropertyKey;

    /// <summary>
    /// WPF 自己的「悬停展开」计时器（<c>MenuItem</c> 私有字段）：指针在预测锥里路过邻项时，
    /// 它会按 <c>MenuShowDelay</c>（默认 400ms）把邻项的子菜单弹出来。这里只停计时器，
    /// 不改 WPF 状态——比重开 / 重关 <c>IsSubmenuOpen</c> 稳，不会闪。
    /// </summary>
    private static readonly FieldInfo? OpenTimerField =
        typeof(MenuItem).GetField("_openHierarchyTimer", BindingFlags.NonPublic | BindingFlags.Instance);

    internal static void CancelDelayedOpen(MenuItem item)
    {
        try
        {
            if (OpenTimerField?.GetValue(item) is DispatcherTimer { IsEnabled: true } timer) timer.Stop();
        }
        catch
        {
            // 反射被裁剪 / 字段改名：退回调用方的 IsSubmenuOpen 兜底
        }
    }

    /// <summary>
    /// 把指针下这一项点亮（指针确实在它上面时）。
    /// </summary>
    /// <remarks>
    /// 锥让位、父项子菜单被程序化收起之后，WPF 已经把这一项的 <c>IsHighlighted</c> 清掉了，
    /// 而它**不会再发一次 <c>MouseEnter</c>**（指针一直没离开过它）——不补这一下，用户把鼠标
    /// 停到「新建组合动作」上时那一项永远不亮（2026-11-26 用户报）。只补高亮，不碰选中态；
    /// 之后鼠标真离开时，WPF 自己的 <c>MouseLeave</c> 会把它清掉，不用另记状态。
    /// </remarks>
    internal static void RestoreHover(MenuItem item)
    {
        if (HighlightedKey == null || !item.IsMouseOver || !item.IsEnabled) return;

        try { item.SetValue(HighlightedKey, true); }
        catch { /* 菜单正在关 / 模板已拆 */ }
    }

    /// <summary>
    /// 撤掉这一项的高亮（指针已经不在它上面时）。
    /// </summary>
    /// <remarks>
    /// 锥让位时会把父项的子菜单程序化关掉，但 WPF 那条「离开 → 撤高亮」挂在
    /// <c>MenuShowDelay</c> 的延时路径上，子菜单一关它就不走了——不移除的话，用户已经移到
    /// 「新建组合动作」上，上面的「新建简单动作」还一直亮着（2026-11-26 用户报）。
    /// </remarks>
    internal static void ClearHover(MenuItem item)
    {
        if (HighlightedKey == null || item.IsMouseOver) return;

        try { item.SetValue(HighlightedKey, false); }
        catch { /* 菜单正在关 / 模板已拆 */ }
    }

    /// <summary>
    /// 指针离开了父项（或离开了子菜单）：只要不在「父项 + 子菜单」里，就立刻收起子菜单并撤掉高亮，
    /// 不等系统的 <c>MenuShowDelay</c>。指针斜着进子菜单时，离开父项那一刻已经在子菜单矩形里，
    /// 所以不会被误收。
    /// </summary>
    private static void CollapseIfPointerOutside(MenuItem mi, UIElement? popupChild)
    {
        if (!mi.IsSubmenuOpen) return;
        if (MenuCone.HoldsOwner(mi)) return;
        if (PointerInside(mi)) return;
        if (popupChild != null && PointerInside(popupChild)) return;

        mi.IsSubmenuOpen = false;

        // 高亮（IsHighlighted）由 WPF 的 IsSelected 推出来，而「离开就取消选中」只在它自己的
        // OnMouseLeave 里做——刚才那次离开时子菜单还开着，走的是「延时」分支，所以补发一次
        // MouseLeave，让它按「子菜单已收起」那条路径立刻取消选中（否则高亮会一直留在最后一项上）。
        if (mi.IsHighlighted)
        {
            mi.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount)
            {
                RoutedEvent = Mouse.MouseLeaveEvent,
            });
        }
    }
}
