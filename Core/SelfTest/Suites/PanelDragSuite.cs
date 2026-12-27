using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using LTools.Config;
using LTools.Features;
using LTools.Features.Panel;
using LTools.Views;
using LTools.Views.Controls;

namespace LTools.Core.SelfTest;

/// <summary>
/// 面板管理拖动增强的纯逻辑：分组落位几何、边缘自动滚动状态机、拖拽悬停切场景、移动 / 分组排序落盘。
/// 真窗口里的鼠标轨迹、滚轮和场景切换由面板冒烟覆盖。
/// </summary>
internal static class PanelDragSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("panelDrag", "分组重排：下移 / 上移 / 首尾 / 原地 / 越界", GroupDrop));
        cases.Add(new("panelDrag", "滚轮与边缘自动滚动：增量 / 限幅 / 逐帧步长", ScrollMath));
        cases.Add(new("panelDrag", "边缘自动滚动：上下区触发 / 横向范围 / 滞回 / 到顶到底停止", EdgeScroll));
        cases.Add(new("panelDrag", "轨道锚点防误触：hover-intent / 拖拽阈值 / 加号去抖 / 重建宽限顺延 / leave grace", RailIntent));
        cases.Add(new("panelDrag", "分组锚点长度：常态 / 当前 / 悬停尺寸与平滑过渡时长", RailMetrics));
        cases.Add(new("panelDrag", "悬停切场景：0.65s 阈值 / 换行重计 / 离开重置 / 切后清空", SceneHover));
        cases.Add(new("panelDrag", "移动语义：同组 / 跨组 / 跨场景 / 目标已有不重复 / 顺序落盘重读", MovesPersist));
        cases.Add(new("panelDrag", "分组跨区域移动：保留 Id/名称/动作顺序，源清空补默认组", CrossAreaMove));
        cases.Add(new("panelDrag", "分组移动 no-op：同场景 / 同通用 / 来源不存在 / 目标已含", MoveNoOps));
        cases.Add(new("panelDrag", "合并到分组：顺序追加去重计数、删除源组、空源补默认组", MergeIntoGroup));
        cases.Add(new("panelDrag", "合并到分组 no-op：自身 / 不存在 / 越界目标", MergeIntoGroupNoOps));
        cases.Add(new("panelDrag", "合并到场景：并入首组、空场景建同名组、同名不另建、源空补默认组", MergeIntoScene));
        cases.Add(new("panelDrag", "合并到场景 no-op：源所在场景本身 / 来源不存在", MergeIntoSceneNoOps));
        cases.Add(new("panelDrag", "跨区域隔离与落盘重读：全局 / 上下文 / 通用移动与合并一致", CrossAreaPersist));
        cases.Add(new("panelDrag", "目标枚举：区域标题与顺序、源排除、窗口子场景层级", TargetEnumeration));
        cases.Add(new("panelDrag", "合并确认文案：源与动作数、目标、并入跳过、移除与补默认组", ConfirmText));
        cases.Add(new("panelDrag", "跨区标签落点：源场景 no-op / 同区其它标签 / 另一区激活标签与通用", CrossAreaLabelDropSource));
        cases.Add(new("panelDrag", "跨区标签落点：全局↔上下文↔通用第一组 / 停用或空场景无目标", CrossAreaLabelDropTargets));
        cases.Add(new("panelDrag", "跨区自动滚动容器：指针所在容器优先 / 上下 32px 边缘 / 横向范围外", CrossAreaScrollPick));
        cases.Add(new("panelDrag", "跨区自动滚动边界：两容器之间与滞回距离 / 不可见容器跳过", CrossAreaScrollEdges));
        cases.Add(new("panelDrag", "分组落点命中：网格 / 空分组标题 / 视口空白就近 / 视口外不命中", DropGroupPick));
        cases.Add(new("panelDrag", "跨区磁贴移动：全局↔上下文↔通用、去重、源空组保留、落盘重读", CrossAreaTileMove));
        cases.Add(new("panelDrag", "窗口空白右键菜单范围：两区空白弹菜单 / 标题栏左栏空白不弹空菜单", WindowMenuPolicy));
        cases.Add(new("panelDrag", "场景排序落点几何：标签横向 / 场景行纵向 / 原位 no-op", SceneOrderGeometry));
        cases.Add(new("panelDrag", "场景排序：全局 / 上下文根 / 同父兄弟 / 跨类 no-op / 禁用保留落盘", SceneOrderPersist));
        cases.Add(new("panelDrag", "分组改名规则：trim 非空且变化才写回 / 空名同名不写 / 弹窗文案校验统一", GroupRenameRuleTest));
        cases.Add(new("panelDrag", "分组引用解析：活对象原样返回 / 重载后按 Id 找回 / 已删或空返回 null", ResolveGroupLookup));
    }

    private static void GroupDrop()
    {
        var cards = new[]
        {
            new Rect(0, 0, 300, 100),
            new Rect(0, 108, 300, 100),
            new Rect(0, 216, 300, 100),
        };

        GroupDropResult down = PanelDragLayout.GroupDrop(cards, 0, new Point(100, 160));
        Check.Equal(2, down.Boundary, "首组拖过第二组中线 → 边界 2");
        Check.Equal(1, down.FinalIndex, "首组下移一位 → 最终下标 1");
        Check.True(down.Changed, "下移有变化");

        GroupDropResult stay = PanelDragLayout.GroupDrop(cards, 0, new Point(100, 120));
        Check.Equal(1, stay.Boundary, "还没过下一组中线 → 边界 1");
        Check.Equal(0, stay.FinalIndex, "仍在原位");
        Check.False(stay.Changed, "原位不算变化");

        GroupDropResult up = PanelDragLayout.GroupDrop(cards, 2, new Point(100, 40));
        Check.Equal(0, up.Boundary, "末组拖到首组上半 → 边界 0");
        Check.Equal(0, up.FinalIndex, "末组前移到首位");
        Check.True(up.Changed, "上移有变化");

        GroupDropResult middleUp = PanelDragLayout.GroupDrop(cards, 2, new Point(100, 150));
        Check.Equal(1, middleUp.FinalIndex, "末组拖到第二组前面 → 最终 1");
        Check.True(middleUp.Changed, "末组上移一位");

        GroupDropResult end = PanelDragLayout.GroupDrop(cards, 0, new Point(100, 500));
        Check.Equal(3, end.Boundary, "拖到最下方 → 边界 Count");
        Check.Equal(2, end.FinalIndex, "拖到最下方 → 最终末位");
        Check.True(end.Changed, "首组移到最后");

        GroupDropResult top = PanelDragLayout.GroupDrop(cards, 2, new Point(100, -50));
        Check.Equal(0, top.Boundary, "拖到最上方 → 边界 0");
        Check.Equal(0, top.FinalIndex, "末组移到首位");
        Check.True(top.Changed, "末组移到首位有变化");

        GroupDropResult invalid = PanelDragLayout.GroupDrop(cards, 3, new Point(100, 50));
        Check.Equal(3, invalid.FinalIndex, "越界源下标原样返回");
        Check.False(invalid.Changed, "越界源不算变化");
        GroupDropResult empty = PanelDragLayout.GroupDrop(Array.Empty<Rect>(), 0, new Point(0, 0));
        Check.False(empty.Changed, "空列表不算变化");
    }

    private static void ScrollMath()
    {
        Check.Equal(-64.0, DragScrollMath.WheelDeltaToPixels(120), "滚轮上滚一格 = -64 DIP");
        Check.Equal(64.0, DragScrollMath.WheelDeltaToPixels(-120), "滚轮下滚一格 = +64 DIP");
        Check.Equal(0.0, DragScrollMath.WheelDeltaToPixels(0), "零滚轮 = 0");

        Check.Equal(80.0, DragScrollMath.ClampOffset(50, 30, 100), "偏移增加");
        Check.Equal(100.0, DragScrollMath.ClampOffset(90, 30, 100), "偏移不超过可滚动高度");
        Check.Equal(0.0, DragScrollMath.ClampOffset(10, -30, 100), "偏移不低于 0");
        Check.Equal(0.0, DragScrollMath.ClampOffset(10, 5, 0), "不可滚动时固定在 0");

        Check.Equal(6.0, DragScrollMath.StepForElapsed(6, DragScrollMath.FrameMs), "标准帧速度不变");
        Check.Equal(12.0, DragScrollMath.StepForElapsed(6, 32), "两帧时间 → 两倍步长");
        Check.Equal(18.0, DragScrollMath.StepForElapsed(6, 200), "卡顿时间封顶 3 帧");
        Check.Equal(0.0, DragScrollMath.StepForElapsed(6, 0), "零耗时不起步");
        Check.Equal(0.0, DragScrollMath.StepForElapsed(6, -16), "负耗时按 0 封底");

        Check.Equal(32.0, DragScrollMath.EdgeZone, "边缘触发区 32px");
        Check.Equal(10.0, DragScrollMath.Hysteresis, "滞回 10px");
        Check.Equal(220, DragScrollMath.ActivateDelayMs, "停留确认 220ms");
        Check.Equal(120, DragScrollMath.RampMs, "渐加速 120ms");
        Check.Equal(10.0, DragScrollMath.MaxStepPerFrame, "每帧上限 10px");
        Check.Equal(16.0, DragScrollMath.FrameMs, "按 16ms 一帧归一化");
        Near(0.07, DragScrollMath.MinSpeedFactor, 1e-12, "最小速度比例 0.07");

        // 二次缓起曲线：贴边满分、内侧最小、滞回带按 ratio=0、中点低于线性。
        Near(1.0, DragScrollMath.DepthRatio(0), 1e-12, "贴边深度比例 1");
        Near(0.5, DragScrollMath.DepthRatio(16), 1e-12, "边缘区中点深度比例 0.5");
        Near(0.0, DragScrollMath.DepthRatio(32), 1e-12, "边缘区内侧深度比例 0");
        Near(0.0, DragScrollMath.DepthRatio(42), 1e-12, "滞回带深度按 0（不把滞回算进 ratio）");
        Near(1.0, DragScrollMath.DepthRatio(-8), 1e-12, "容器外侧贴边按 1 封顶");

        Near(10.0, DragScrollMath.TargetSpeedPerFrame(0), 1e-9, "贴边一帧 10px");
        Near(0.7, DragScrollMath.TargetSpeedPerFrame(32), 1e-9, "边缘区内侧一帧约 0.7px（≈42px/s）");
        Near(0.7, DragScrollMath.TargetSpeedPerFrame(42), 1e-9, "滞回带内一帧保持最小 0.7px（不跳速）");
        Near(0.3025, DragScrollMath.SpeedFactor(16), 1e-9, "中点二次缓起 factor 0.3025");
        Near(3.025, DragScrollMath.TargetSpeedPerFrame(16), 1e-9, "中点一帧 3.025px");
        Near(1.28125, DragScrollMath.TargetSpeedPerFrame(24), 1e-9, "距边 24px 一帧 1.28125px");

        double linearMid = DragScrollMath.MinSpeedFactor + (1 - DragScrollMath.MinSpeedFactor) * 0.5;
        Check.True(DragScrollMath.SpeedFactor(16) < linearMid, "二次曲线中点低于线性速度");
        Check.True(DragScrollMath.TargetSpeedPerFrame(24) < DragScrollMath.TargetSpeedPerFrame(16)
                   && DragScrollMath.TargetSpeedPerFrame(16) < DragScrollMath.TargetSpeedPerFrame(0),
            "越靠近边缘速度单调增大");

        // 渐加速 ramp：0 → 1、120ms 到目标、封顶不超调。
        Near(0.0, DragScrollMath.RampFactor(0), 1e-12, "ramp 0ms = 0");
        Near(0.5, DragScrollMath.RampFactor(60), 1e-12, "ramp 60ms = 0.5");
        Near(0.75, DragScrollMath.RampFactor(90), 1e-12, "ramp 90ms = 0.75");
        Near(1.0, DragScrollMath.RampFactor(120), 1e-12, "ramp 120ms = 1");
        Near(1.0, DragScrollMath.RampFactor(400), 1e-12, "ramp 超时封顶 1");
        Near(0.0, DragScrollMath.RampFactor(-30), 1e-12, "ramp 负耗时封底 0");
    }

    private static void EdgeScroll()
    {
        var bounds = new Rect(0, 100, 300, 200);   // 容器纵向 100..300，高 200
        var state = new EdgeScrollState();

        // 停留确认：进入上边缘后 219ms 不滚、220ms 激活；激活后 120ms 渐加速到深度目标、之后不超调。
        state.Update(bounds, new Point(150, 120), 500, 100, nowMs: 1000);   // 距上边 20
        Check.True(state.IsWaiting && state.IsEngaged, "进入上边缘先进入停留等待");
        Check.False(state.IsActive, "刚进入边缘不立即激活");
        Check.Equal(-1, state.Direction, "等待中已锁定上边缘方向但速度仍为 0");
        Check.Equal(0.0, state.SpeedPerFrame, "等待中速度 0");

        state.Update(bounds, new Point(150, 120), 500, 100, nowMs: 1219);
        Check.True(state.IsWaiting, "219ms 仍在停留等待");
        Check.False(state.IsActive, "219ms 未激活不滚");
        Check.Equal(0.0, state.SpeedPerFrame, "219ms 速度为 0");

        state.Update(bounds, new Point(150, 120), 500, 100, nowMs: 1220);
        Check.True(state.IsActive && !state.IsWaiting, "220ms 激活开始自动滚动");
        Check.Equal(-1, state.Direction, "上边缘向上滚");
        Check.Equal(0.0, state.SpeedPerFrame, "激活瞬间 ramp elapsed=0 速度从 0 起步");

        state.Update(bounds, new Point(150, 120), 500, 100, nowMs: 1235);
        Check.True(state.SpeedPerFrame < 0, "激活后速度带向上方向");
        double target20 = DragScrollMath.TargetSpeedPerFrame(20);
        Near(-target20 / 8, state.SpeedPerFrame, 1e-9, "激活 15ms → ramp 1/8 目标速度");

        state.Update(bounds, new Point(150, 120), 500, 100, nowMs: 1280);
        Near(-target20 * 0.5, state.SpeedPerFrame, 1e-9, "激活 60ms → ramp 一半目标速度");
        state.Update(bounds, new Point(150, 120), 500, 100, nowMs: 1340);
        Near(-target20, state.SpeedPerFrame, 1e-9, "激活 120ms → 到达当前深度目标速度");
        state.Update(bounds, new Point(150, 120), 500, 100, nowMs: 1700);
        Near(-target20, state.SpeedPerFrame, 1e-9, "120ms 之后保持目标不超调");

        // 深度实时变化：仍在同一方向边缘区时目标随深度变化。
        state.Update(bounds, new Point(150, 104), 500, 100, nowMs: 1720);
        Near(-DragScrollMath.TargetSpeedPerFrame(4), state.SpeedPerFrame, 1e-9, "激活后指针更深 → 目标速度更快");

        // 停留不足离开边缘区：立即取消、不滚；再次进入需重新停留 220ms。
        state.Reset();
        state.Update(bounds, new Point(150, 290), 500, 100, nowMs: 2000);   // 距下边 10
        Check.True(state.IsWaiting, "进入下边缘开始等待");
        state.Update(bounds, new Point(150, 230), 500, 100, nowMs: 2100);
        Check.False(state.IsEngaged || state.IsWaiting || state.IsActive, "停留不足离开边缘区立即取消");
        Check.Equal(0.0, state.SpeedPerFrame, "取消后速度为 0");
        state.Update(bounds, new Point(150, 290), 500, 100, nowMs: 2300);
        Check.True(state.IsWaiting && !state.IsActive, "重新进入边缘重新计时，不沿用上次等待");
        state.Update(bounds, new Point(150, 290), 500, 100, nowMs: 2519);
        Check.False(state.IsActive, "重新进入 219ms 不激活");
        state.Update(bounds, new Point(150, 290), 500, 100, nowMs: 2520);
        Check.True(state.IsActive && state.Direction == 1, "重新进入满 220ms 才向下滚");

        // 快速划过：进入后很快离开，不滚任何像素。
        state.Reset();
        state.Update(bounds, new Point(150, 90), 500, 100, nowMs: 3000);
        Check.True(state.IsWaiting, "快速划入边缘先等待");
        state.Update(bounds, new Point(150, 200), 500, 100, nowMs: 3050);
        Check.False(state.IsEngaged, "快速划出边缘立即取消");
        state.Update(bounds, new Point(150, 200), 500, 100, nowMs: 3300);
        Check.False(state.IsActive, "快速划过之后也不补激活");
        Check.Equal(0.0, state.SpeedPerFrame, "快速划过无速度");

        // 等待中横向移出容器 / 方向切换重置延迟。
        state.Reset();
        state.Update(bounds, new Point(150, 120), 500, 100, nowMs: 4000);
        state.Update(bounds, new Point(-1, 120), 500, 100, nowMs: 4100);
        Check.False(state.IsEngaged, "等待中横向移出容器立即取消");
        state.Update(bounds, new Point(150, 120), 500, 100, nowMs: 4200);
        state.Update(bounds, new Point(150, 290), 500, 100, nowMs: 4300);
        Check.True(state.IsWaiting && state.Direction == 1, "等上边时切到下边 → 新方向重新等待");
        Check.False(state.IsActive, "切方向不沿用旧方向等待");
        state.Update(bounds, new Point(150, 290), 500, 100, nowMs: 4519);
        Check.False(state.IsActive, "切方向后 219ms 未激活");
        state.Update(bounds, new Point(150, 290), 500, 100, nowMs: 4520);
        Check.True(state.IsActive && state.Direction == 1, "切方向满 220ms 才向下滚");

        // 激活后滞回 +10px 仍滚，超过即停；再次进入需重新等 220ms。
        state.Reset();
        state.Update(bounds, new Point(150, 290), 500, 100, nowMs: 5000);   // 距下边 10
        state.Update(bounds, new Point(150, 290), 500, 100, nowMs: 5220);
        state.Update(bounds, new Point(150, 290), 500, 100, nowMs: 5340);
        double target10 = DragScrollMath.TargetSpeedPerFrame(10);
        Near(target10, state.SpeedPerFrame, 1e-9, "下边缘距 10 达目标速度");
        state.Update(bounds, new Point(150, 258), 500, 100, nowMs: 5360);   // 距下边 42 = 32 + 10
        Check.True(state.IsActive && state.Direction == 1, "激活后滞回 +10px 仍保持滚动");
        Near(0.7, state.SpeedPerFrame, 1e-9, "滞回带内 ratio 按 0 → 最小速度 0.7px 不跳速");
        state.Update(bounds, new Point(150, 257), 500, 100, nowMs: 5380);   // 距下边 43 > 32 + 10
        Check.False(state.IsEngaged || state.IsActive, "离开滞回带（>+10px）立即停止并清状态");
        Check.Equal(0.0, state.SpeedPerFrame, "离开滞回带速度归零");
        state.Update(bounds, new Point(150, 258), 500, 100, nowMs: 5400);
        Check.False(state.IsEngaged, "原有滞回带内未重新进入边缘区不复活");
        state.Update(bounds, new Point(150, 280), 500, 100, nowMs: 5500);   // 距下边 20 重新进入
        Check.True(state.IsWaiting && !state.IsActive, "重新进入需重新停留 220ms");
        state.Update(bounds, new Point(150, 280), 500, 100, nowMs: 5719);
        Check.False(state.IsActive, "重新进入 219ms 不激活");
        state.Update(bounds, new Point(150, 280), 500, 100, nowMs: 5720);
        Check.True(state.IsActive, "重新进入满 220ms 才恢复滚动");

        // 到顶 / 到底立即停；不可滚动不等待。
        state.Update(bounds, new Point(150, 290), 500, 500, nowMs: 5740);
        Check.False(state.IsEngaged || state.IsActive, "到底立即停并清状态");
        state.Reset();
        state.Update(bounds, new Point(150, 120), 500, 0, nowMs: 6000);
        Check.False(state.IsEngaged, "到顶不进入等待 / 滚动");
        state.Update(bounds, new Point(150, 120), 0, 100, nowMs: 6100);
        Check.False(state.IsEngaged, "没有可滚动高度不触发");
        state.Update(new Rect(0, 0, 0, 0), new Point(0, 0), 500, 100, nowMs: 6200);
        Check.False(state.IsEngaged, "空容器不触发");
        state.Update(bounds, new Point(150, bounds.Top - DragScrollMath.EdgeZone - 1), 500, 100, nowMs: 6300);
        Check.False(state.IsEngaged, "超出 32px 边缘区（容器上方）不触发");

        // 激活中到界：向下滚动抵达底部后立即停。
        state.Reset();
        state.Update(bounds, new Point(150, 290), 500, 100, nowMs: 7000);
        state.Update(bounds, new Point(150, 290), 500, 100, nowMs: 7220);
        Check.True(state.IsActive, "底部激活前置");
        state.Update(bounds, new Point(150, 290), 500, 499.8, nowMs: 7240);
        Check.False(state.IsEngaged, "激活后滚动到底立即停");
    }

    private static void Near(double expected, double actual, double tolerance, string what)
    {
        Check.True(Math.Abs(expected - actual) <= tolerance,
            $"{what}（期望 {expected:0.######}，实际 {actual:0.######}，容差 {tolerance:0.#########}）");
    }

    private static void RailMetrics()
    {
        Check.Equal(12.0, RailBarMetrics.IdleWidth, "常态锚点 12");
        Check.Equal(16.0, RailBarMetrics.ActiveWidth, "当前分组锚点 16");
        Check.Equal(20.0, RailBarMetrics.HoverWidth, "悬停锚点 20");
        Check.True(RailBarMetrics.IdleWidth < RailBarMetrics.ActiveWidth
                   && RailBarMetrics.ActiveWidth < RailBarMetrics.HoverWidth,
            "常态 < 当前 < 悬停（长度递增）");
        Check.Equal(3.0, RailBarMetrics.IdleHeight, "常态高度 3");
        Check.Equal(4.0, RailBarMetrics.EmphasisHeight, "当前 / 悬停高度 4");
        Check.True(RailBarMetrics.TransitionMs >= 120 && RailBarMetrics.TransitionMs <= 250,
            "过渡时长在 120–250ms 内");
        Check.Equal(180, RailBarMetrics.TransitionMs, "过渡 180ms");
    }

    private static void RailIntent()
    {
        Check.True(RailHoverState.HoverIntentMs >= 150 && RailHoverState.HoverIntentMs <= 300,
            "HoverIntentMs 在 150–300ms 内");
        Check.True(RailHoverState.DragStartPx >= 4 && RailHoverState.DragStartPx <= 6,
            "DragStartPx 在 4–6px 内");
        Check.Equal(200, RailHoverState.HoverIntentMs, "hover-intent 200ms");
        Check.Equal(5, RailHoverState.DragStartPx, "起拖阈值 5px");
        Check.Equal(120, RailHoverState.LeaveGraceMs, "leave grace 120ms");
        Check.Equal(250, RailHoverState.PlusDebounceMs, "加号去抖 250ms");
        Check.Equal(250, RailHoverState.RailRebuildGuardMs, "重建宽限 250ms");

        var state = new RailHoverState();
        var scrolls = new List<int>();
        state.ScrollRequested = index => scrolls.Add(index);

        state.PointerEnter(0, 1000);
        Check.False(state.DragReady, "刚进入未进入拖拽就绪");
        state.Tick(1100);
        Check.Equal(0, scrolls.Count, "停留 100ms 不滚");
        state.PointerLeave(0, 1150);
        state.Tick(3000);
        Check.Equal(0, scrolls.Count, "快速划过不触发滚动");
        Check.False(state.IntentActive || state.DragReady, "快速划过不进入拖拽就绪且停表");
        Check.False(state.NeedsTick, "取消后不需要继续计时");

        state = new RailHoverState();
        scrolls.Clear();
        state.ScrollRequested = index => scrolls.Add(index);
        state.PointerEnter(1, 1000);
        state.Tick(1199);
        Check.Equal(0, scrolls.Count, "199ms 不发滚动");
        state.Tick(1200);
        Check.Equal(1, scrolls.Count, "200ms 恰好发一次");
        Check.Equal(1, scrolls[0], "滚到悬停的锚点");
        Check.True(state.IntentActive && state.DragReady && state.DragReadyIndex == 1, "到点进入该锚点拖拽就绪");
        state.Tick(2000);
        state.Tick(3000);
        Check.Equal(1, scrolls.Count, "继续停留不重复滚");

        state = new RailHoverState();
        scrolls.Clear();
        state.ScrollRequested = index => scrolls.Add(index);
        state.PointerEnter(0, 1000);
        state.Tick(1200);
        state.PointerLeave(0, 1250);
        Check.True(state.DragReady, "离开后 120ms 宽限内仍保持拖拽就绪");
        state.Tick(1369);
        Check.True(state.DragReady, "宽限未到期保持拖拽就绪");
        state.Tick(1370);
        Check.False(state.DragReady || state.IntentActive, "宽限到期收回拖拽就绪");
        Check.Equal(1, scrolls.Count, "收回拖拽就绪不再触发滚动 / 不改 active");

        state = new RailHoverState();
        scrolls.Clear();
        state.ScrollRequested = index => scrolls.Add(index);
        state.PointerEnter(0, 1000);
        state.Tick(1100);
        state.PointerLeave(0, 1100);
        state.PointerEnter(1, 1100);
        state.Tick(1299);
        Check.Equal(0, scrolls.Count, "换锚点从 0 重新计时");
        state.Tick(1300);
        Check.Equal(1, scrolls.Count, "新锚点 200ms 才触发");
        Check.Equal(1, scrolls[0], "触发新锚点");

        state = new RailHoverState();
        scrolls.Clear();
        state.ScrollRequested = index => scrolls.Add(index);
        state.Reset(1000);
        Check.True(state.PointerEnter(0, 1100), "重建宽限内进入不丢弃、转为待生效");
        Check.True(state.NeedsTick, "延后悬停仍需计时");
        state.Tick(1449);
        Check.Equal(0, scrolls.Count, "宽限结束 + 199ms 不滚");
        state.Tick(1450);
        Check.Equal(1, scrolls.Count, "宽限结束 + 200ms 触发滚动（持续悬浮不丢失）");
        Check.Equal(0, scrolls[0], "滚到进入的锚点");

        state = new RailHoverState();
        scrolls.Clear();
        state.ScrollRequested = index => scrolls.Add(index);
        state.Reset(1000);
        state.PointerEnter(0, 1100);
        state.PointerLeave(0, 1140);
        state.Tick(2000);
        Check.Equal(0, scrolls.Count, "宽限内进入又离开：取消待生效悬停");

        state = new RailHoverState();
        scrolls.Clear();
        state.ScrollRequested = index => scrolls.Add(index);
        state.Reset(1000);
        Check.True(state.PointerEnter(0, 1300), "250ms 后正常进入");
        state.Tick(1499);
        Check.Equal(0, scrolls.Count, "正常进入未到 200ms 不滚");
        state.Tick(1500);
        Check.Equal(1, scrolls.Count, "正常进入 200ms 到点触发");

        state = new RailHoverState();
        scrolls.Clear();
        int drags = 0;
        state.ScrollRequested = index => scrolls.Add(index);
        state.DragStarted = index => drags++;
        state.PointerEnter(0, 1000);
        state.Tick(1200);
        state.PointerDown(0, new Point(10, 10), dragReady: true, nowMs: 1300);
        Check.False(state.PointerDragMove(new Point(14, 10)), "位移 4px 不成拖");
        Check.Equal(0, drags, "4px 未发 DragStarted");
        Check.True(state.PointerUp(new Point(14, 10), inside: true, nowMs: 1320), "未到阈值松开按点击");
        Check.Equal(2, scrolls.Count, "点击立即再滚一次");
        Check.Equal(0, drags, "仍无拖动");

        state = new RailHoverState();
        drags = 0;
        state.DragStarted = index => drags++;
        state.PointerEnter(1, 1000);
        state.Tick(1200);
        state.PointerDown(1, new Point(10, 10), dragReady: true, nowMs: 1300);
        Check.False(state.PointerDragMove(new Point(14, 10)), "4px 不够");
        Check.True(state.PointerDragMove(new Point(15, 10)), "5px 起拖");
        Check.Equal(1, drags, "DragStarted 恰好一次");
        Check.True(state.IsDragging && state.DragIndex == 1, "记录拖动源锚点");
        Check.False(state.PointerDragMove(new Point(30, 10)), "已拖动时不重复发");
        Check.Equal(1, drags, "仍只有一次 DragStarted");
        state.EndDrag();
        Check.False(state.IsDragging, "EndDrag 清拖动状态");

        state = new RailHoverState();
        drags = 0;
        scrolls.Clear();
        state.ScrollRequested = index => scrolls.Add(index);
        state.DragStarted = index => drags++;
        state.PointerDown(0, new Point(0, 0), dragReady: false, nowMs: 1000);
        Check.False(state.PointerDragMove(new Point(10, 0)), "未过 intent 移动 10px 也不起拖");
        Check.Equal(0, drags, "未过 intent 无 DragStarted");
        Check.False(state.PointerUp(new Point(10, 0), inside: false, nowMs: 1100), "移出锚点松开取消");
        Check.Equal(0, scrolls.Count, "移出松开不滚动");

        state = new RailHoverState();
        drags = 0;
        scrolls.Clear();
        state.ScrollRequested = index => scrolls.Add(index);
        state.DragStarted = index => drags++;
        state.PointerDown(0, new Point(0, 0), dragReady: false, nowMs: 1000);
        state.PointerDragMove(new Point(20, 0));
        Check.True(state.PointerUp(new Point(2, 0), inside: true, nowMs: 1100), "手抖/未起拖仍在锚点内算点击");
        Check.Equal(1, scrolls.Count, "点击立即滚动不等 intent");
        Check.Equal(0, drags, "仍无拖动");

        state = new RailHoverState();
        drags = 0;
        state.DragStarted = index => drags++;
        state.PointerEnter(0, 1000);
        state.Tick(1200);
        state.PointerDown(0, new Point(0, 0), dragReady: false, nowMs: 1300);
        Check.False(state.PointerDragMove(new Point(20, 0)), "未进入拖拽就绪时不允许起拖");
        Check.Equal(0, drags, "未就绪不强起拖");

        state = new RailHoverState();
        state.Reset(1000);
        Check.True(state.PlusEnter(1100), "加号在重建宽限内进入不丢弃");
        state.Tick(1449);
        Check.False(state.PlusHot, "加号宽限结束前不亮底");
        state.Tick(1450);
        Check.True(state.PlusHot, "加号宽限结束后 200ms 亮底");

        state = new RailHoverState();
        int creates = 0;
        state.CreateGroupRequested = () => creates++;
        state.PlusEnter(1000);
        state.Tick(1199);
        Check.False(state.PlusHot, "加号悬停 199ms 不亮底");
        state.Tick(1200);
        Check.True(state.PlusHot, "加号悬停 200ms 亮底");
        Check.Equal(0, creates, "加号悬停不建组");
        state.Tick(2000);
        Check.Equal(0, creates, "加号停留 1000ms 仍不建组");
        state.PlusLeave(3100);
        Check.False(state.PlusHot, "离开加号收起 hover 底");
        state.PlusDown(new Point(1, 1), 3200);
        Check.True(state.PlusUp(new Point(1, 1), inside: true, nowMs: 3200), "加号内松手建组");
        Check.Equal(1, creates, "建了一次");
        state.PlusDown(new Point(1, 1), 3201);
        Check.False(state.PlusUp(new Point(1, 1), inside: true, nowMs: 3201), "同帧第二击被去抖");
        Check.Equal(1, creates, "去抖内只建一个");
        state.PlusDown(new Point(1, 1), 3450);
        Check.True(state.PlusUp(new Point(1, 1), inside: true, nowMs: 3450), "250ms 后可再次建组");
        Check.Equal(2, creates, "去抖后允许第二次");
        state.PlusDown(new Point(1, 1), 3800);
        Check.False(state.PlusUp(new Point(1, 1), inside: false, nowMs: 3800), "加号外松开不建组");
        Check.Equal(2, creates, "移出加号松开不建组");

        state = new RailHoverState();
        scrolls.Clear();
        creates = 0;
        state.ScrollRequested = index => scrolls.Add(index);
        state.CreateGroupRequested = () => creates++;
        state.Activate(2, 1000);
        state.TouchTap(3, 1001);
        Check.Equal(2, scrolls.Count, "键盘 / 触摸直达，不等 200ms");
        Check.False(state.DragReady, "键盘 / 触摸直达不进入拖拽就绪");
        state.ActivatePlus(5000);
        state.ActivatePlus(5001);
        state.ActivatePlus(5250);
        Check.Equal(2, creates, "加号键盘 / 触摸直达仍受 250ms 去抖");
    }

    private static void SceneHover()
    {
        Check.True(SceneHoverState.SwitchDelayMs >= 500 && SceneHoverState.SwitchDelayMs <= 800,
            "切场景阈值在 0.5–0.8s 内");

        var hover = new SceneHoverState();
        Check.False(hover.Observe("a", 1000, out _), "首次进入只开始计时");
        Check.Equal("a", hover.Target, "记下悬停目标");
        Check.False(hover.Observe("a", 1649, out _), "未到 650ms 不切");
        Check.Equal(1, hover.RemainingMs(1649), "剩 1ms");
        Check.True(hover.Observe("a", 1650, out string? target), "到点请求切换");
        Check.Equal("a", target, "切到悬停的场景");
        Check.True(hover.Target == null && !hover.IsWaiting, "切完清空，避免连切");

        Check.False(hover.Observe("a", 2000, out _), "重新开始计时");
        Check.False(hover.Observe("b", 2500, out _), "换目标重新计");
        Check.Equal("b", hover.Target, "目标换成 b");
        Check.False(hover.Observe("b", 3149, out _), "50ms 后仍未到阈值");
        Check.True(hover.Observe("b", 3150, out target), "从换目标起 650ms 触发");
        Check.Equal("b", target, "切到 b");

        hover.Observe("c", 4000, out _);
        hover.Observe("c", 4300, out _);
        hover.Observe(null, 4310, out _);
        Check.False(hover.IsWaiting, "离开场景栏立即清目标");
        Check.False(hover.Observe("c", 4600, out _), "重新进入重新计时（不能用旧起点）");
        Check.False(hover.Observe("c", 5249, out _), "距新起点 649ms 不切");
        Check.True(hover.Observe("c", 5250, out target), "距新起点 650ms 才切");
        Check.Equal("c", target, "切到 c");
    }

    private static void MovesPersist()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-selftest",
            "panel-drag-" + Guid.NewGuid().ToString("N")[..8]);
        string anchor = Path.Combine(root, "LTools.json");

        Type panelType = typeof(PanelLibrary);
        PanelConfig savedPanel = PanelLibrary.Current;
        int savedRevision = PanelLibrary.Revision;
        object? savedPanelPath = Field(panelType, "_path").GetValue(null);

        try
        {
            Seed(anchor);
            PanelLibrary.Initialize(anchor);

            var scene1 = PanelLibrary.FindScene("s1")!;
            var scene2 = PanelLibrary.FindScene("s2")!;

            // 分组顺序：0→1 下移，0→2 末位，2→0 首位。
            Check.True(PanelLibrary.MoveGroup(scene1.Groups, 0, 1), "分组下移一位有变化");
            Check.Equal("gB,gA,gC", GroupIds(scene1), "下移后顺序 B / A / C");
            Check.True(PanelLibrary.MoveGroup(scene1.Groups, 0, 2), "分组从首位移到末位");
            Check.Equal("gA,gC,gB", GroupIds(scene1), "移到末位后顺序 A / C / B");
            Check.True(PanelLibrary.MoveGroup(scene1.Groups, 2, 0), "分组从末位移到首位");
            Check.Equal("gB,gA,gC", GroupIds(scene1), "移回首位后顺序 B / A / C");
            Check.False(PanelLibrary.MoveGroup(scene1.Groups, 1, 1), "原地落位不算变化");
            Check.False(PanelLibrary.MoveGroup(scene1.Groups, -1, 0), "非法源下标不写");
            Check.Equal("gB,gA,gC", GroupIds(scene1), "无变化后顺序不变");

            // 落盘重读：不能靠内存临时排序。
            PanelLibrary.Initialize(anchor);
            Check.Equal("gB,gA,gC", GroupIds(PanelLibrary.FindScene("s1")!), "分组顺序从 panel.json 重读一致");

            scene1 = PanelLibrary.FindScene("s1")!;
            scene2 = PanelLibrary.FindScene("s2")!;
            var gA = Group(scene1, "gA");
            var gB = Group(scene1, "gB");
            var gD = Group(scene2, "gD");

            // 同组重排：a1 从 0 插到末尾（TileDrag 的插入语义 to=3）。
            Check.True(PanelLibrary.MoveAction(gA, 0, gA, 3), "同组把首颗移到末尾");
            Check.Equal("a2,a3,a1", string.Join(",", gA.Actions), "同组重排结果");
            Check.False(PanelLibrary.MoveAction(gA, 0, gA, 1), "同组原地不写");
            Check.Equal("a2,a3,a1", string.Join(",", gA.Actions), "同组原地结果不变");

            // 跨组移动：a2 移到 gB 开头。
            Check.True(PanelLibrary.MoveAction(gA, 0, gB, 0), "跨组移动 a2 到 gB 开头");
            Check.Equal("a3,a1", string.Join(",", gA.Actions), "源组移除了 a2");
            Check.Equal("a2,c1", string.Join(",", gB.Actions), "目标组插入了 a2");

            // 目标已有同一动作：只移除源引用，不重复添加。
            gA.Actions.Insert(0, "a2");
            Check.True(PanelLibrary.MoveAction(gA, 0, gB, 1), "目标已有同一引用仍移除源");
            Check.Equal("a3,a1", string.Join(",", gA.Actions), "源组不再有 a2");
            Check.Equal("a2,c1", string.Join(",", gB.Actions), "目标不重复添加 a2");

            // 跨场景移动：a3 从场景一移到场景二 gD 开头。
            Check.True(PanelLibrary.MoveAction(gA, 0, gD, 0), "跨场景移动 a3 到 gD");
            Check.Equal("a1", string.Join(",", gA.Actions), "源场景分组移除 a3");
            Check.Equal("a3,x1", string.Join(",", gD.Actions), "目标场景分组插入 a3");

            PanelLibrary.Initialize(anchor);
            scene1 = PanelLibrary.FindScene("s1")!;
            scene2 = PanelLibrary.FindScene("s2")!;
            Check.Equal("gB,gA,gC", GroupIds(scene1), "再次重读分组顺序仍一致");
            Check.Equal("a1", string.Join(",", Group(scene1, "gA").Actions), "源组改动已落盘");
            Check.Equal("a2,c1", string.Join(",", Group(scene1, "gB").Actions), "目标组无重复引用已落盘");
            Check.Equal("a3,x1", string.Join(",", Group(scene2, "gD").Actions), "跨场景移动已落盘");
        }
        finally
        {
            Field(panelType, "<Current>k__BackingField").SetValue(null, savedPanel);
            Field(panelType, "<Revision>k__BackingField").SetValue(null, savedRevision);
            Field(panelType, "_path").SetValue(null, savedPanelPath);
            try { Directory.Delete(root, recursive: true); } catch { /* 清理失败不影响断言 */ }
        }
    }

    private static void CrossAreaMove()
    {
        WithTempPanel((_, panel) =>
        {
            var s1 = PanelLibrary.FindScene("gs1")!;
            var s2 = PanelLibrary.FindScene("gs2")!;
            var c1 = PanelLibrary.FindScene("cs1")!;
            var c2 = PanelLibrary.FindScene("cs2")!;
            var common = panel.Context.Common;
            var gA = s1.Groups.First(g => g.Id == "gA");
            var gB = s1.Groups.First(g => g.Id == "gB");
            var cP = c1.Groups.First(g => g.Id == "cP");
            int rev = PanelLibrary.Revision;

            Check.True(PanelLibrary.MoveGroupTo(gA, s1.Groups, s2.Groups), "全局甲 gA 移到全局乙末尾");
            Check.True(PanelLibrary.Revision > rev, "移动保存后 Revision 递增");
            Check.Equal("gA", gA.Id, "移动保留分组 Id");
            Check.Equal("甲", gA.Name, "移动保留分组名");
            Check.Equal("a1,a2,a3", string.Join(",", gA.Actions), "移动保留动作顺序与引用");
            Check.Equal("gSolo,gA", string.Join(",", s2.Groups.Select(g => g.Id)), "目标场景末尾追加");
            Check.Equal("gB", string.Join(",", s1.Groups.Select(g => g.Id)), "源场景移除源分组");

            Check.True(PanelLibrary.MoveGroupTo(gB, s1.Groups, c1.Groups), "全局 gB 跨区域移到上下文场景");
            Check.Equal("cP,cSibling,gB", string.Join(",", c1.Groups.Select(g => g.Id)), "上下文场景末尾追加 gB");
            Check.Equal(1, s1.Groups.Count, "源场景移空后补一个默认组");
            Check.Equal("开始", s1.Groups[0].Name, "源场景补的默认组名为「开始」");
            Check.Equal(0, s1.Groups[0].Actions.Count, "补的默认组为空");
            Check.True(!s1.Groups.Contains(gB), "源场景不再包含已移动分组");

            Check.True(PanelLibrary.MoveGroupTo(cP, c1.Groups, common), "上下文分组移到通用末尾");
            Check.Equal("u1,u2,cP", string.Join(",", common.Select(g => g.Id)), "通用列表末尾追加 cP");
            Check.True(PanelLibrary.MoveGroupTo(cP, common, c2.Groups), "通用分组再移到窗口子场景");
            Check.Equal("cC,cP", string.Join(",", c2.Groups.Select(g => g.Id)), "子场景末尾追加 cP");
            Check.True(PanelLibrary.MoveGroupTo(common.First(g => g.Id == "u1"), common, s2.Groups), "通用 u1 移到全局乙");
            Check.True(PanelLibrary.MoveGroupTo(common.First(g => g.Id == "u2"), common, s2.Groups), "通用 u2 移到全局乙");
            Check.Equal(1, common.Count, "通用列表移空后补默认组");
            Check.Equal("常用", common[0].Name, "通用区补的默认组名为「常用」");
            Check.Equal(0, common[0].Actions.Count, "通用默认组为空");
            Check.Equal("gSolo,gA,u1,u2", string.Join(",", s2.Groups.Select(g => g.Id)), "多次移动后目标顺序保持追加");
            Check.Equal("p1,p2", string.Join(",", cP.Actions), "跨区域移动不改动作引用");
        });
    }

    private static void MoveNoOps()
    {
        WithTempPanel((_, panel) =>
        {
            var s1 = PanelLibrary.FindScene("gs1")!;
            var s2 = PanelLibrary.FindScene("gs2")!;
            var common = panel.Context.Common;
            var gA = s1.Groups.First(g => g.Id == "gA");
            var u1 = common.First(g => g.Id == "u1");
            int rev = PanelLibrary.Revision;

            Check.False(PanelLibrary.MoveGroupTo(gA, s1.Groups, s1.Groups), "目标为源所在场景本身 no-op");
            Check.False(PanelLibrary.MoveGroupTo(u1, common, common), "目标为源所在通用本身 no-op");
            Check.False(PanelLibrary.MoveGroupTo(gA, s2.Groups, common), "源分组不在来源列表 no-op");
            Check.False(PanelLibrary.MoveGroupTo(null!, s1.Groups, s2.Groups), "空分组 no-op");
            Check.False(PanelLibrary.MoveGroupTo(gA, null!, s2.Groups), "空来源列表 no-op");
            Check.False(PanelLibrary.MoveGroupTo(gA, s1.Groups, null!), "空目标列表 no-op");
            Check.Equal(rev, PanelLibrary.Revision, "no-op 不写盘 / 不推进 Revision");
            Check.Equal("gA,gB", string.Join(",", s1.Groups.Select(g => g.Id)), "no-op 后源场景顺序不变");
            Check.Equal("gSolo", string.Join(",", s2.Groups.Select(g => g.Id)), "no-op 后目标场景顺序不变");
        });
    }

    private static void MergeIntoGroup()
    {
        WithTempPanel((_, panel) =>
        {
            var s1 = PanelLibrary.FindScene("gs1")!;
            var s2 = PanelLibrary.FindScene("gs2")!;
            var common = panel.Context.Common;
            var gA = s1.Groups.First(g => g.Id == "gA");
            var gB = s1.Groups.First(g => g.Id == "gB");
            var u1 = common.First(g => g.Id == "u1");
            var u2 = common.First(g => g.Id == "u2");

            PanelLibrary.GroupMergeResult first = PanelLibrary.MergeGroupIntoGroup(gA, s1.Groups, gB);
            Check.True(first.Merged, "合并到同场景另一分组成功");
            Check.Equal("甲", first.SourceGroupName, "结果含源分组名");
            Check.Equal("全局甲", first.TargetSceneName, "结果含目标场景名");
            Check.Equal("乙", first.TargetGroupName, "结果含目标分组名");
            Check.Equal(2, first.Added, "并入数 = 2（a1 / a3）");
            Check.Equal(1, first.Skipped, "跳过重复数 = 1（a2）");
            Check.False(first.TargetGroupCreated, "已有目标分组不新建");
            Check.True(first.AutoGroupName == null, "源场景还有分组不补默认组");
            Check.Equal("a2,b1,a1,a3", string.Join(",", gB.Actions), "目标原顺序 + 源顺序新增（去重）");
            Check.Equal("gB", string.Join(",", s1.Groups.Select(g => g.Id)), "源分组已删除，目标保留");

            PanelLibrary.GroupMergeResult second = PanelLibrary.MergeGroupIntoGroup(gB, s1.Groups, u1);
            Check.True(second.Merged, "合并到通用分组（跨区域）成功");
            Check.Equal("乙", second.SourceGroupName, "跨区域源分组名");
            Check.Equal("通用", second.TargetSceneName, "跨区域目标场景名为通用");
            Check.Equal("通用组", second.TargetGroupName, "跨区域目标分组名");
            Check.Equal(3, second.Added, "并入数 = 3（a2 / b1 / a3）");
            Check.Equal(1, second.Skipped, "跳过重复数 = 1（a1）");
            Check.Equal("开始", second.AutoGroupName, "源场景移空自动补默认组「开始」");
            Check.Equal("u1,a1,a2,b1,a3", string.Join(",", u1.Actions), "通用目标分组追加并去重");
            Check.Equal(1, s1.Groups.Count, "源场景保留一个默认组");
            Check.Equal("开始", s1.Groups[0].Name, "默认组名称沿用「开始」");
            Check.Equal(0, s1.Groups[0].Actions.Count, "默认组无动作");

            var empty = new PanelGroupDto { Id = "gEmpty", Name = "空组", Actions = new List<string>() };
            s2.Groups.Add(empty);
            PanelLibrary.GroupMergeResult third = PanelLibrary.MergeGroupIntoGroup(empty, s2.Groups, u2);
            Check.True(third.Merged, "0 动作源分组也可合并（等于移除空组）");
            Check.Equal(0, third.Added, "空组并入 0");
            Check.Equal(0, third.Skipped, "空组跳过 0");
            Check.Equal("gSolo", string.Join(",", s2.Groups.Select(g => g.Id)), "空源分组已删除");
            Check.Equal("u2", string.Join(",", u2.Actions), "目标分组不变");
        });
    }

    private static void MergeIntoGroupNoOps()
    {
        WithTempPanel((_, panel) =>
        {
            var s1 = PanelLibrary.FindScene("gs1")!;
            var s2 = PanelLibrary.FindScene("gs2")!;
            var gA = s1.Groups.First(g => g.Id == "gA");
            int rev = PanelLibrary.Revision;

            PanelLibrary.GroupMergeResult self = PanelLibrary.MergeGroupIntoGroup(gA, s1.Groups, gA);
            Check.False(self.Merged, "合并到源分组自身 no-op");
            PanelLibrary.GroupMergeResult wrongList = PanelLibrary.MergeGroupIntoGroup(gA, s2.Groups, s1.Groups[1]);
            Check.False(wrongList.Merged, "源分组不在来源列表 no-op");
            var orphan = new PanelGroupDto { Id = "orphan", Name = "孤儿", Actions = new List<string> { "z" } };
            PanelLibrary.GroupMergeResult orphanResult = PanelLibrary.MergeGroupIntoGroup(gA, s1.Groups, orphan);
            Check.False(orphanResult.Merged, "目标分组不在任何列表 no-op");
            PanelLibrary.GroupMergeResult nullSource = PanelLibrary.MergeGroupIntoGroup(null!, s1.Groups, s1.Groups[1]);
            Check.False(nullSource.Merged, "空源 no-op");
            Check.Equal(rev, PanelLibrary.Revision, "no-op 不写盘 / 不推进 Revision");
            Check.Equal("gA,gB", string.Join(",", s1.Groups.Select(g => g.Id)), "no-op 后源场景顺序不变");
            Check.Equal("a1,a2,a3", string.Join(",", gA.Actions), "no-op 后源分组动作不变");
            Check.Equal("a2,b1", string.Join(",", s1.Groups[1].Actions), "no-op 后目标动作不变");
        });
    }

    private static void MergeIntoScene()
    {
        WithTempPanel((_, panel) =>
        {
            var s1 = PanelLibrary.FindScene("gs1")!;
            var s2 = PanelLibrary.FindScene("gs2")!;
            var c1 = PanelLibrary.FindScene("cs1")!;
            var emptyScene = new PanelSceneDto
            {
                Id = "gs3",
                Name = "空场景",
                Icon = "app",
                Groups = new List<PanelGroupDto>(),
            };
            panel.Global.Scenes.Add(emptyScene);
            s1.Groups.RemoveAll(g => g.Id == "gB");   // 源场景只剩 gA，验证移空补默认组
            var gA = s1.Groups.First(g => g.Id == "gA");
            var gF = s2.Groups.First(g => g.Id == "gSolo");
            // 让场景二拥有两个分组：首组 gF、第二组 gSecond。
            gF.Id = "gF";
            gF.Name = "首组";
            gF.Actions = new List<string> { "a2", "x1" };
            var gSecond = new PanelGroupDto { Id = "gSecond", Name = "第二组", Actions = new List<string> { "y1" } };
            s2.Groups.Add(gSecond);

            PanelLibrary.GroupMergeResult first = PanelLibrary.MergeGroupIntoScene(gA, s1.Groups, s2.Groups, "全局乙");
            Check.True(first.Merged, "合并到场景成功");
            Check.Equal("全局乙", first.TargetSceneName, "目标场景名");
            Check.Equal("首组", first.TargetGroupName, "并入目标场景第一个分组");
            Check.Equal(2, first.Added, "并入 2 个（a1 / a3）");
            Check.Equal(1, first.Skipped, "跳过 1 个（a2）");
            Check.False(first.TargetGroupCreated, "目标场景已有分组不新建");
            Check.Equal("开始", first.AutoGroupName, "源场景只剩该组时自动补「开始」");
            Check.Equal("a2,x1,a1,a3", string.Join(",", s2.Groups[0].Actions), "首组顺序追加且去重");
            Check.Equal("gF,gSecond", string.Join(",", s2.Groups.Select(g => g.Id)), "不合并到第二个分组");
            Check.Equal("开始", s1.Groups[0].Name, "源场景已补默认组");

            PanelLibrary.GroupMergeResult toEmpty = PanelLibrary.MergeGroupIntoScene(gSecond, s2.Groups, emptyScene.Groups, "空场景");
            Check.True(toEmpty.Merged, "合并到无分组场景成功");
            Check.True(toEmpty.TargetGroupCreated, "目标场景无分组时新建分组");
            Check.Equal("第二组", toEmpty.TargetGroupName, "新建分组与源同名");
            Check.Equal(1, toEmpty.Added, "空场景并入 1 个");
            Check.Equal(0, toEmpty.Skipped, "空场景跳过 0 个");
            Check.True(toEmpty.AutoGroupName == null, "源场景还有首组不补默认组");
            Check.Equal(1, emptyScene.Groups.Count, "空场景新建一个分组");
            Check.Equal("第二组", emptyScene.Groups[0].Name, "新建分组名称");
            Check.Equal("y1", string.Join(",", emptyScene.Groups[0].Actions), "动作放进新建分组");

            // 目标场景已含同名分组：仍并入第一个分组，不另建重名组。
            var sameName = new PanelGroupDto { Id = "gSame", Name = "第二组", Actions = new List<string> { "y2", "a1" } };
            s2.Groups.Add(sameName);
            PanelLibrary.GroupMergeResult intoSameName = PanelLibrary.MergeGroupIntoScene(sameName, s2.Groups, emptyScene.Groups, "空场景");
            Check.True(intoSameName.Merged, "合并到已有同名分组的场景成功");
            Check.False(intoSameName.TargetGroupCreated, "已含同名分组不另建重名组");
            Check.Equal("第二组", intoSameName.TargetGroupName, "目标分组仍是第一个同名组");
            Check.Equal(2, intoSameName.Added, "同名组合并并入 2 个");
            Check.Equal(1, emptyScene.Groups.Count, "同名场景分组数量不增加");
            Check.Equal("y1,y2,a1", string.Join(",", emptyScene.Groups[0].Actions), "同名组顺序追加");

            PanelLibrary.GroupMergeResult fromContext = PanelLibrary.MergeGroupIntoScene(gF, s2.Groups, c1.Groups, "上下文甲");
            Check.True(fromContext.Merged, "跨区域合并到上下文场景成功");
            Check.Equal("上下文甲", fromContext.TargetSceneName, "上下文目标场景名");
            Check.Equal("父组", fromContext.TargetGroupName, "并入上下文场景首组");
            Check.Equal(4, fromContext.Added, "上下文首组并入 4 个");
            Check.Equal(0, fromContext.Skipped, "上下文首组无重复");
            Check.Equal("开始", fromContext.AutoGroupName, "源场景二移空补默认组");
            Check.Equal("p1,p2,a2,x1,a1,a3", string.Join(",", c1.Groups[0].Actions), "上下文首组追加顺序");
        });
    }

    private static void MergeIntoSceneNoOps()
    {
        WithTempPanel((_, panel) =>
        {
            var s1 = PanelLibrary.FindScene("gs1")!;
            var s2 = PanelLibrary.FindScene("gs2")!;
            var common = panel.Context.Common;
            var gA = s1.Groups.First(g => g.Id == "gA");
            var u1 = common.First(g => g.Id == "u1");
            int rev = PanelLibrary.Revision;

            PanelLibrary.GroupMergeResult same = PanelLibrary.MergeGroupIntoScene(gA, s1.Groups, s1.Groups, "全局甲");
            Check.False(same.Merged, "目标为源所在场景本身 no-op");
            PanelLibrary.GroupMergeResult wrongSource = PanelLibrary.MergeGroupIntoScene(gA, s2.Groups, s1.Groups, "全局甲");
            Check.False(wrongSource.Merged, "源分组不在来源列表 no-op");
            PanelLibrary.GroupMergeResult nullTarget = PanelLibrary.MergeGroupIntoScene(gA, s1.Groups, null!, "空场景");
            Check.False(nullTarget.Merged, "空目标场景 no-op");
            PanelLibrary.GroupMergeResult nullSource = PanelLibrary.MergeGroupIntoScene(null!, s1.Groups, s2.Groups, "全局乙");
            Check.False(nullSource.Merged, "空源 no-op");
            PanelLibrary.GroupMergeResult sameCommon = PanelLibrary.MergeGroupIntoScene(u1, common, common, "通用");
            Check.False(sameCommon.Merged, "通用源合并到通用本身 no-op");
            Check.Equal(rev, PanelLibrary.Revision, "no-op 不写盘 / 不推进 Revision");
            Check.Equal("gA,gB", string.Join(",", s1.Groups.Select(g => g.Id)), "no-op 后源场景顺序不变");
        });
    }

    private static void CrossAreaPersist()
    {
        WithTempPanel((anchor, panel) =>
        {
            int notified = 0;
            Action handler = () => notified++;
            ConfigStore.Changed += handler;
            try
            {
                var s1 = PanelLibrary.FindScene("gs1")!;
                var c1 = PanelLibrary.FindScene("cs1")!;
                var common = panel.Context.Common;
                int rev = PanelLibrary.Revision;
                var gA = s1.Groups.First(g => g.Id == "gA");
                var gB = s1.Groups.First(g => g.Id == "gB");
                var cP = c1.Groups.First(g => g.Id == "cP");
                var u1 = common.First(g => g.Id == "u1");

                Check.True(PanelLibrary.MoveGroupTo(gA, s1.Groups, common), "全局 gA 移到通用");
                Check.True(notified >= 1, "移动后触发 NotifyChanged");
                Check.Equal("u1,u2,gA", string.Join(",", common.Select(g => g.Id)), "通用内存顺序正确");

                PanelLibrary.GroupMergeResult merged = PanelLibrary.MergeGroupIntoGroup(cP, c1.Groups, gB);
                Check.True(merged.Merged && merged.Added == 2 && merged.Skipped == 0, "上下文分组合并进全局分组");
                Check.True(notified >= 2, "合并后触发 NotifyChanged");
                Check.Equal("cSibling", string.Join(",", c1.Groups.Select(g => g.Id)), "上下文源场景移除源分组且未串区");

                PanelLibrary.GroupMergeResult intoCommon = PanelLibrary.MergeGroupIntoScene(gB, s1.Groups, common, "通用");
                Check.True(intoCommon.Merged, "全局分组合并到通用场景首组");
                Check.Equal("开始", intoCommon.AutoGroupName, "全局源场景移空补默认组");
                Check.Equal("a2,b1,p1,p2", string.Join(",", u1.Actions.Skip(2)), "通用首组追加全局动作（去重）");
                Check.True(notified >= 3, "合并到场景后触发 NotifyChanged");
                Check.True(PanelLibrary.Revision > rev, "Revision 多轮推进");

                PanelLibrary.Initialize(anchor);
                var diskGlobal = PanelLibrary.FindScene("gs1")!;
                var diskContext = PanelLibrary.FindScene("cs1")!;
                var diskCommon = PanelLibrary.Current.Context.Common;
                Check.Equal("gs1", PanelLibrary.Current.Global.ActiveSceneId, "重读后活动全局场景保持");
                Check.Equal("开始", diskGlobal.Groups[0].Name, "重读后全局源场景默认组仍在");
                Check.Equal(0, diskGlobal.Groups[0].Actions.Count, "重读后默认组为空");
                Check.Equal("u1,u2,gA", string.Join(",", diskCommon.Select(g => g.Id)), "重读后通用分组顺序与移动一致");
                var diskGA = diskCommon.First(g => g.Id == "gA");
                Check.Equal("a1,a2,a3", string.Join(",", diskGA.Actions), "重读后移动的 gA 动作顺序保留");
                Check.Equal("u1,a1,a2,b1,p1,p2", string.Join(",", diskCommon[0].Actions), "重读后通用首组去重追加一致");
                Check.Equal("cSibling", string.Join(",", diskContext.Groups.Select(g => g.Id)), "重读后上下文场景源组已删除");
                Check.Equal("a1,c2", string.Join(",", diskContext.Groups[0].Actions), "重读后上下文其它分组不受影响");
                var untouched = PanelLibrary.FindScene("cs2")!;
                Check.Equal("cC", string.Join(",", untouched.Groups.Select(g => g.Id)), "重读后未涉及的子场景隔离不变");
            }
            finally
            {
                ConfigStore.Changed -= handler;
            }
        });
    }

    private static void TargetEnumeration()
    {
        WithTempPanel((_, panel) =>
        {
            var s1 = PanelLibrary.FindScene("gs1")!;
            var gA = s1.Groups.First(g => g.Id == "gA");
            var gB = s1.Groups.First(g => g.Id == "gB");
            var cC = PanelLibrary.FindScene("cs2")!.Groups.First(g => g.Id == "cC");

            IReadOnlyList<PanelAreaTargets> areas = PanelGroupTargets.Areas();
            Check.Equal(3, areas.Count, "目标按三个区域分组");
            Check.Equal("全局场景,上下文场景,通用", string.Join(",", areas.Select(a => a.Title)), "区域标题顺序");
            Check.Equal("全局甲,全局乙", string.Join(",", areas[0].Scenes.Select(s => s.PathName)), "全局场景顺序");
            Check.Equal("上下文甲,上下文甲 › 子窗口,上下文丙",
                string.Join(",", areas[1].Scenes.Select(s => s.PathName)), "上下文场景含子场景层级顺序");
            Check.Equal("0,1,0", string.Join(",", areas[1].Scenes.Select(s => s.Depth)), "子场景 Depth=1");
            PanelSceneTarget commonTarget = areas[2].Scenes[0];
            Check.True(commonTarget.IsCommon, "通用目标标记 IsCommon");
            Check.Equal("common", commonTarget.SceneKey, "通用目标 SceneKey=common");
            Check.True(ReferenceEquals(commonTarget.Groups, panel.Context.Common), "通用目标直接引用 Common 列表");
            Check.Equal("上下文甲 › 子窗口", PanelGroupTargets.LocateGroup(cC)!.PathName, "按分组定位子场景展示名");
            Check.Equal("通用", PanelGroupTargets.SceneNameOf(panel.Context.Common[0]), "通用分组定位到通用");
            PanelSceneTarget? locatedCommon = PanelGroupTargets.LocateScene(panel.Context.Common);
            Check.True(locatedCommon != null && locatedCommon.IsCommon
                       && ReferenceEquals(locatedCommon.Groups, panel.Context.Common),
                "按列表引用定位通用目标");

            var menu = new ContextMenu();
            bool added = PanelGroupMoveMenu.Append(menu, gA, s1.Groups, _ => { }, _ => { }, _ => { });
            Check.True(added, "三个转移入口已追加");
            List<MenuItem> roots = menu.Items.OfType<MenuItem>().ToList();
            Check.Equal("移动到场景,合并到分组,合并到场景",
                string.Join(",", roots.Select(r => r.Header?.ToString())), "三个菜单标题");
            List<MenuItem> moveItems = roots[0].Items.OfType<MenuItem>().ToList();
            Check.Equal("全局场景,上下文场景,通用",
                string.Join(",", moveItems.Where(i => (string?)i.Tag == "TargetSection").Select(i => i.Header?.ToString())),
                "移动到场景子菜单按区域标题分组");
            Check.True(moveItems.Where(i => (string?)i.Tag == "TargetSection").All(i => !i.IsEnabled),
                "区域标题项不可点");
            string[] moveTargets = moveItems.Where(i => (string?)i.Tag != "TargetSection")
                .Select(i => i.Header?.ToString() ?? "").ToArray();
            Check.Equal("全局乙,上下文甲,上下文甲 › 子窗口,上下文丙,通用",
                string.Join(",", moveTargets), "移动到场景列出跨区域目标并排除源场景");
            var groupItems = roots[1].Items.OfType<MenuItem>().ToList();
            Check.Equal("全局场景,上下文场景,通用",
                string.Join(",", groupItems.Where(i => (string?)i.Tag == "TargetSection").Select(i => i.Header?.ToString())),
                "合并到分组子菜单按区域标题分组");
            string[] groupTargets = groupItems.Where(i => (string?)i.Tag != "TargetSection")
                .Select(i => i.Header?.ToString() ?? "").ToArray();
            Check.True(groupTargets.Contains("全局甲 · 乙"), "合并到分组含同场景兄弟分组");
            Check.True(groupTargets.Contains("通用 · 通用组"), "合并到分组含通用区目标分组");
            Check.True(!groupTargets.Contains("全局甲 · 甲"), "合并到分组排除源分组自身");
            string[] sceneMergeTargets = roots[2].Items.OfType<MenuItem>()
                .Where(i => (string?)i.Tag != "TargetSection")
                .Select(i => i.Header?.ToString() ?? "").ToArray();
            Check.Equal(string.Join(",", moveTargets), string.Join(",", sceneMergeTargets),
                "合并到场景与移动到场景目标集合一致");
            Check.True(!sceneMergeTargets.Contains("全局甲"), "合并到场景排除源所在场景");
            Check.True(groupTargets.Length >= 4 && moveTargets.Length == 5,
                $"跨区域目标数量正确 (move={moveTargets.Length}, group={groupTargets.Length})");
        });
    }

    private static void ConfirmText()
    {
        var source = new List<string> { "a", "b", "a", "c" };
        var target = new List<string> { "b" };
        PanelLibrary.MergeCounts counts = PanelLibrary.PreviewMergeActions(source, target);
        Check.Equal(2, counts.Added, "预览并入 2 个（a / c）");
        Check.Equal(2, counts.Skipped, "预览跳过 2 个（b / 重复 a）");
        Check.Equal("a,b,a,c", string.Join(",", source), "预览不修改源列表");
        Check.Equal("b", string.Join(",", target), "预览不修改目标列表");

        string groupText = PanelGroupOps.MergeIntoGroupMessage("甲", 3, 2, 1, "全局乙", "首组",
            willRefillSource: true, defaultGroupName: "开始", sourceIsCommon: false);
        Check.True(groupText.Contains("分组「甲」的 3 个动作"), "确认文案含源分组名与动作数");
        Check.True(groupText.Contains("全局乙 › 首组"), "确认文案含目标场景与目标分组");
        Check.True(groupText.Contains("预计并入 2 个动作"), "确认文案含将并入数");
        Check.True(groupText.Contains("跳过重复引用 1 个"), "确认文案含跳过重复数");
        Check.True(groupText.Contains("源分组「甲」会被移除"), "确认文案写明源分组将被移除");
        Check.True(groupText.Contains("自动补默认空分组「开始」"), "确认文案写明源场景只剩该组会补默认组");
        Check.True(groupText.Contains("动作本体不会删除"), "确认文案写明动作本体保留");

        string sceneText = PanelGroupOps.MergeIntoSceneMessage("甲", 3, 1, 2, "全局乙", "首组",
            targetGroupCreated: false, willRefillSource: false, defaultGroupName: "开始", sourceIsCommon: false);
        Check.True(sceneText.Contains("并入场景「全局乙」的分组「首组」"), "合并到场景文案含场景与首组名");
        Check.True(sceneText.Contains("预计并入 1 个动作"), "合并到场景文案含并入数");
        Check.True(sceneText.Contains("跳过重复引用 2 个"), "合并到场景文案含跳过数");
        Check.True(sceneText.Contains("源分组「甲」会被移除"), "合并到场景文案含源移除");
        Check.True(!sceneText.Contains("自动补默认空分组"), "源场景还有分组时不写自动补组");

        string newGroupText = PanelGroupOps.MergeIntoSceneMessage("乙", 0, 0, 0, "空场景", "乙",
            targetGroupCreated: true, willRefillSource: true, defaultGroupName: "常用", sourceIsCommon: true);
        Check.True(newGroupText.Contains("暂无分组"), "空目标场景文案写明暂无分组");
        Check.True(newGroupText.Contains("新建与源分组同名的分组「乙」"), "空目标场景写明新建同名分组");
        Check.True(newGroupText.Contains("通用区只剩这一个分组"), "通用源文案说明通用区");
        Check.True(newGroupText.Contains("自动补默认空分组「常用」"), "通用源文案默认组名为常用");

        var moveResult = new PanelLibrary.GroupMoveResult(true, "甲", "通用", "开始");
        Check.True(PanelGroupOps.DescribeMove(moveResult).Contains("已移动分组「甲」到「通用」"), "移动结果文案");
        Check.True(PanelGroupOps.DescribeMove(moveResult).Contains("自动补默认分组「开始」"), "移动结果含补默认组");
        var mergeResult = new PanelLibrary.GroupMergeResult(true, "甲", "全局乙", "首组", 2, 1, true, "开始");
        string mergeText = PanelGroupOps.DescribeMerge(mergeResult);
        Check.True(mergeText.Contains("并入 2 个") && mergeText.Contains("跳过重复 1 个"), "合并结果文案含计数");
        Check.True(mergeText.Contains("目标场景新建同名分组"), "合并结果文案含新建同名组");
        Check.True(mergeText.Contains("自动补默认分组「开始」"), "合并结果文案含源处默认组");
    }

    private static void CrossAreaLabelDropSource()
    {
        PanelConfig panel = GroupFixturePanel();
        var global = panel.Global.Scenes;
        var context = panel.Context.Scenes;
        var common = panel.Context.Common;

        var source = PanelDragTargets.ResolveSceneLabelDrop(
            sourceGlobal: true, sourceSceneKey: "gs1", tabGlobal: true, tabKey: "gs1",
            global, context, common);
        Check.True(source.IsSourceScene, "同区源场景标签判为源场景 no-op");
        Check.True(source.TargetGroup == null, "源场景标签不落到任何分组");

        var sameZoneOther = PanelDragTargets.ResolveSceneLabelDrop(
            sourceGlobal: true, sourceSceneKey: "gs1", tabGlobal: true, tabKey: "gs2",
            global, context, common);
        Check.False(sameZoneOther.IsSourceScene, "同区非源场景标签不是源场景");
        Check.True(ReferenceEquals(sameZoneOther.TargetGroup, global[1].Groups[0]), "同区非源标签落到该场景第一组");

        var otherActive = PanelDragTargets.ResolveSceneLabelDrop(
            sourceGlobal: false, sourceSceneKey: "cs1", tabGlobal: true, tabKey: "gs1",
            global, context, common);
        Check.False(otherActive.IsSourceScene, "另一区激活标签不是源场景");
        Check.True(ReferenceEquals(otherActive.TargetGroup, global[0].Groups[0]), "上下文拖到另一区激活全局标签落到第一组");

        var globalToCommon = PanelDragTargets.ResolveSceneLabelDrop(
            sourceGlobal: true, sourceSceneKey: "gs1", tabGlobal: false, tabKey: PanelDragTargets.CommonKey,
            global, context, common);
        Check.False(globalToCommon.IsSourceScene, "全局拖到通用标签不是源场景");
        Check.True(ReferenceEquals(globalToCommon.TargetGroup, common[0]), "全局拖到通用标签落到通用第一组");

        var contextSourceCommon = PanelDragTargets.ResolveSceneLabelDrop(
            sourceGlobal: false, sourceSceneKey: PanelDragTargets.CommonKey, tabGlobal: false,
            tabKey: PanelDragTargets.CommonKey, global, context, common);
        Check.True(contextSourceCommon.IsSourceScene, "上下文源为通用时拖回通用标签 no-op");
        Check.True(contextSourceCommon.TargetGroup == null, "通用源标签 no-op 无落点");

        var contextToGlobal = PanelDragTargets.ResolveSceneLabelDrop(
            sourceGlobal: false, sourceSceneKey: "cs1", tabGlobal: true, tabKey: "gs2",
            global, context, common);
        Check.True(ReferenceEquals(contextToGlobal.TargetGroup, global[1].Groups[0]),
            "上下文拖到另一区非激活全局标签落到第一组");
    }

    private static void CrossAreaLabelDropTargets()
    {
        PanelConfig panel = GroupFixturePanel();
        var global = panel.Global.Scenes;
        var context = panel.Context.Scenes;
        var common = panel.Context.Common;

        var globalToContext = PanelDragTargets.ResolveSceneLabelDrop(
            sourceGlobal: true, sourceSceneKey: "gs1", tabGlobal: false, tabKey: "cs1",
            global, context, common);
        Check.True(ReferenceEquals(globalToContext.TargetGroup, context[0].Groups[0]),
            "全局拖到另一区上下文标签落到该场景第一组");

        var toChild = PanelDragTargets.ResolveSceneLabelDrop(
            sourceGlobal: true, sourceSceneKey: "gs1", tabGlobal: false, tabKey: "cs2",
            global, context, common);
        Check.True(ReferenceEquals(toChild.TargetGroup, context[1].Groups[0]),
            "全局拖到上下文窗口子场景标签落到子场景第一组");

        var contextToCommon = PanelDragTargets.ResolveSceneLabelDrop(
            sourceGlobal: false, sourceSceneKey: "cs1", tabGlobal: false, tabKey: PanelDragTargets.CommonKey,
            global, context, common);
        Check.True(ReferenceEquals(contextToCommon.TargetGroup, common[0]),
            "上下文拖到同区通用标签落到通用第一组");

        var contextToOther = PanelDragTargets.ResolveSceneLabelDrop(
            sourceGlobal: false, sourceSceneKey: "cs1", tabGlobal: false, tabKey: "cs3",
            global, context, common);
        Check.True(ReferenceEquals(contextToOther.TargetGroup, context[2].Groups[0]),
            "上下文拖到同区另一场景标签落到第一组");

        context[0].Enabled = false;
        var disabled = PanelDragTargets.ResolveSceneLabelDrop(
            sourceGlobal: true, sourceSceneKey: "gs1", tabGlobal: false, tabKey: "cs1",
            global, context, common);
        Check.False(disabled.HasTarget, "已停用的上下文场景标签不给落点");
        context[0].Enabled = true;

        var emptyScene = new PanelSceneDto { Id = "gsEmpty", Name = "空场景", Groups = new List<PanelGroupDto>() };
        global.Add(emptyScene);
        var empty = PanelDragTargets.ResolveSceneLabelDrop(
            sourceGlobal: false, sourceSceneKey: "cs1", tabGlobal: true, tabKey: "gsEmpty",
            global, context, common);
        Check.False(empty.IsSourceScene && empty.HasTarget, "空场景标签无目标、不算源场景 no-op");
        Check.True(empty.TargetGroup == null, "空场景第一组不存在时返回 null");
        global.Remove(emptyScene);

        var unknown = PanelDragTargets.ResolveSceneLabelDrop(
            sourceGlobal: true, sourceSceneKey: "gs1", tabGlobal: false, tabKey: "not-exist",
            global, context, common);
        Check.False(unknown.HasTarget, "未知标签键无落点");

        var unknownGlobal = PanelDragTargets.ResolveSceneLabelDrop(
            sourceGlobal: false, sourceSceneKey: "cs1", tabGlobal: true, tabKey: "not-exist",
            global, context, common);
        Check.False(unknownGlobal.HasTarget, "未知全局标签键无落点");

        var emptyKey = PanelDragTargets.ResolveSceneLabelDrop(
            sourceGlobal: false, sourceSceneKey: "cs1", tabGlobal: false, tabKey: "",
            global, context, common);
        Check.False(emptyKey.IsSourceScene || emptyKey.HasTarget, "空标签键忽略");

        var failedSource = PanelDragTargets.ResolveSceneLabelDrop(
            sourceGlobal: false, sourceSceneKey: null, tabGlobal: false, tabKey: PanelDragTargets.CommonKey,
            global, context, common);
        Check.True(failedSource.IsSourceScene, "上下文源键缺省按通用处理，拖回通用 no-op");
    }

    private static void CrossAreaScrollPick()
    {
        var global = new Rect(10, 80, 400, 180);
        var context = new Rect(10, 320, 400, 180);
        var hosts = new[] { global, context };

        Check.Equal(0, PanelDragTargets.PickAutoScrollHost(new Point(200, 150), hosts), "指针在全局滚动区选全局容器");
        Check.Equal(1, PanelDragTargets.PickAutoScrollHost(new Point(200, 400), hosts),
            "全局拖到上下文滚动区选上下文容器（避免滚错源区）");
        Check.Equal(1, PanelDragTargets.PickAutoScrollHost(new Point(200, 490), hosts),
            "靠近上下文下边缘选上下文容器");
        Check.Equal(0, PanelDragTargets.PickAutoScrollHost(new Point(200, 90), hosts),
            "靠近全局上边缘选全局容器");
        Check.Equal(0, PanelDragTargets.PickAutoScrollHost(new Point(10, 150), hosts),
            "容器左边界内仍命中");
        Check.Equal(1, PanelDragTargets.PickAutoScrollHost(new Point(410, 400), hosts),
            "容器右边界内仍命中");
        Check.Equal(-1, PanelDragTargets.PickAutoScrollHost(new Point(5, 150), hosts),
            "横向在容器范围外不选（左侧栏不触发）");
        Check.Equal(-1, PanelDragTargets.PickAutoScrollHost(new Point(200, 560), hosts),
            "距上下文下边缘超过 32px 不选");
        Check.Equal(-1, PanelDragTargets.PickAutoScrollHost(new Point(200, 20), hosts),
            "距全局上边缘超过 32px 不选");
        Check.Equal(1, PanelDragTargets.PickAutoScrollHost(new Point(200, 532), hosts),
            "恰好距上下文下边缘 32px 仍选上下文容器");
        Check.Equal(-1, PanelDragTargets.PickAutoScrollHost(new Point(200, 533), hosts),
            "距上下文下边缘 33px 不选");
        Check.Equal(0, PanelDragTargets.PickAutoScrollHost(new Point(200, 48), hosts),
            "恰好距全局上边缘 32px 仍选全局容器");
        Check.Equal(-1, PanelDragTargets.PickAutoScrollHost(new Point(200, 47), hosts),
            "距全局上边缘 33px 不选");
        Check.Equal(-1, PanelDragTargets.PickAutoScrollHost(new Point(200, 300), Array.Empty<Rect>()),
            "没有容器返回 -1");

        // 容器内部优先于另一容器的边缘区。
        var overlapping = new[] { new Rect(10, 80, 400, 180), new Rect(10, 280, 400, 180) };
        Check.Equal(0, PanelDragTargets.PickAutoScrollHost(new Point(200, 250), overlapping),
            "指针在全局容器内部时优先全局而不是更近的上下文边缘区");
    }

    private static void DropGroupPick()
    {
        var zone = new Rect(10, 100, 400, 200);
        var candidates = new[]
        {
            new PanelDropCandidate(
                new Rect(10, 120, 380, 70),
                new Rect(10, 100, 380, 90),
                zone),
            new PanelDropCandidate(
                Rect.Empty,
                new Rect(10, 200, 380, 20),
                zone),
            new PanelDropCandidate(
                Rect.Empty,
                new Rect(10, 270, 380, 20),
                zone),
        };

        Check.Equal(0, PanelDragTargets.PickDropGroup(new Point(200, 150), candidates),
            "指针在磁贴网格内命中该组");
        Check.Equal(0, PanelDragTargets.PickDropGroup(new Point(200, 108), candidates),
            "指针在分组标题（网格上方）命中该组");
        Check.Equal(1, PanelDragTargets.PickDropGroup(new Point(200, 210), candidates),
            "空分组（网格高度 0）点标题命中，插入位置由空网格给 0");
        Check.Equal(2, PanelDragTargets.PickDropGroup(new Point(200, 250), candidates),
            "空分组下方视口空白按纵向最近分组归属最后一个空组");
        Check.Equal(1, PanelDragTargets.PickDropGroup(new Point(200, 235), candidates),
            "两组之间空白按距离更近的分组归属");
        Check.Equal(0, PanelDragTargets.PickDropGroup(new Point(200, 192), candidates),
            "紧邻上一组底边仍归上一组");
        Check.Equal(-1, PanelDragTargets.PickDropGroup(new Point(200, 60), candidates),
            "标签条等视口外区域不命中分组");
        Check.Equal(-1, PanelDragTargets.PickDropGroup(new Point(200, 420), candidates),
            "滚动视口下方不命中分组");
        Check.Equal(-1, PanelDragTargets.PickDropGroup(new Point(200, 210), Array.Empty<PanelDropCandidate>()),
            "没有候选分组返回 -1");

        var clipped = new[] { new PanelDropCandidate(Rect.Empty, Rect.Empty, zone) };
        Check.Equal(-1, PanelDragTargets.PickDropGroup(new Point(200, 210), clipped),
            "只剩视口、分组块已被裁掉的候选不命中");

        var scrolledAway = new[]
        {
            new PanelDropCandidate(Rect.Empty, new Rect(10, -80, 380, 60), new Rect(10, 0, 400, 100)),
            new PanelDropCandidate(Rect.Empty, new Rect(10, 10, 380, 20), new Rect(10, 0, 400, 100)),
        };
        Check.Equal(1, PanelDragTargets.PickDropGroup(new Point(200, 20), scrolledAway),
            "已滚出视口上方的分组块不抢落点");
    }

    private static void CrossAreaScrollEdges()
    {
        var global = new Rect(10, 80, 400, 180);
        var context = new Rect(10, 320, 400, 180);
        var hosts = new[] { global, context };

        Check.Equal(0, PanelDragTargets.PickAutoScrollHost(new Point(200, 250), hosts),
            "两容器间靠全局下缘（距 10）选全局");
        Check.Equal(1, PanelDragTargets.PickAutoScrollHost(new Point(200, 300), hosts),
            "两容器间靠上下文上缘（距 20）选上下文");
        Check.Equal(0, PanelDragTargets.PickAutoScrollHost(new Point(200, 260), hosts),
            "恰好贴全局底边仍算容器内部");

        var tiny = new[] { new Rect(10, 80, 0, 0), new Rect(10, 320, 400, 180) };
        Check.Equal(1, PanelDragTargets.PickAutoScrollHost(new Point(200, 400), tiny),
            "零尺寸容器跳过，返回实际容器下标");

        Check.Equal(-1, PanelDragTargets.PickAutoScrollHost(new Point(200, 512), hosts, edgeZone: 10),
            "自定义边缘区 10px 时 12px 外不触发");
        Check.Equal(1, PanelDragTargets.PickAutoScrollHost(new Point(200, 508), hosts, edgeZone: 10),
            "自定义边缘区 10px 时 8px 内触发");

        Check.Equal(-1, PanelDragTargets.PickAutoScrollHost(new Point(-20, 150), hosts),
            "横向负坐标在容器外不触发");
        Check.Equal(-1, PanelDragTargets.PickAutoScrollHost(new Point(500, 150), hosts),
            "横向超出右侧不触发");
    }

    private static void CrossAreaTileMove()
    {
        WithTempPanel((anchor, panel) =>
        {
            int notified = 0;
            Action handler = () => notified++;
            ConfigStore.Changed += handler;
            try
            {
                var gs1 = PanelLibrary.FindScene("gs1")!;
                var gs2 = PanelLibrary.FindScene("gs2")!;
                var cs1 = PanelLibrary.FindScene("cs1")!;
                var cs2 = PanelLibrary.FindScene("cs2")!;
                var common = panel.Context.Common;
                var gA = gs1.Groups.First(g => g.Id == "gA");
                var gB = gs1.Groups.First(g => g.Id == "gB");
                var gSolo = gs2.Groups.First(g => g.Id == "gSolo");
                var cP = cs1.Groups.First(g => g.Id == "cP");
                var u1 = common.First(g => g.Id == "u1");
                var u2 = common.First(g => g.Id == "u2");
                int revision = PanelLibrary.Revision;

                Check.True(PanelLibrary.MoveAction(gA, 0, u1, u1.Actions.Count),
                    "全局 gA 的 a1 移到通用 u1 末尾（目标已有 a1 仍移除源）");
                Check.True(notified >= 1, "跨区移动触发 NotifyChanged");
                Check.Equal("a2,a3", string.Join(",", gA.Actions), "源分组移除 a1");
                Check.Equal("u1,a1", string.Join(",", u1.Actions), "目标已有引用不重复追加");

                Check.True(PanelLibrary.MoveAction(gA, 0, u2, u2.Actions.Count), "全局 a2 移到通用 u2 末尾");
                Check.Equal("a3", string.Join(",", gA.Actions), "源分组剩 a3");
                Check.Equal("u2,a2", string.Join(",", u2.Actions), "通用 u2 末尾追加 a2");

                Check.True(PanelLibrary.MoveAction(cP, 0, gSolo, gSolo.Actions.Count), "上下文 p1 移到全局场景二末尾");
                Check.Equal("p2", string.Join(",", cP.Actions), "上下文源分组剩 p2");
                Check.Equal("s1,s2,p1", string.Join(",", gSolo.Actions), "全局目标末尾追加 p1");

                Check.True(PanelLibrary.MoveAction(cP, 0, u2, u2.Actions.Count), "上下文 p2 再移到通用 u2 末尾");
                Check.Equal(0, cP.Actions.Count, "上下文源分组移空后仍保留空分组");
                Check.Equal("cP,cSibling", string.Join(",", cs1.Groups.Select(g => g.Id)), "源分组空组保留、顺序不变");
                Check.Equal("u2,a2,p2", string.Join(",", u2.Actions), "通用 u2 顺序追加 p2");

                Check.True(PanelLibrary.MoveAction(u1, 0, gB, gB.Actions.Count), "通用 u1 的 u1 移到全局 gB 末尾");
                Check.Equal("a1", string.Join(",", u1.Actions), "通用 u1 移到全局后剩 a1");
                Check.Equal("a2,b1,u1", string.Join(",", gB.Actions), "全局 gB 末尾追加 u1");

                Check.Equal("a3", string.Join(",", gA.Actions), "再次移动后全局 gA 仅剩 a3");
                Check.Equal("cC", string.Join(",", cs2.Groups[0].Id), "未涉及子场景分组不变");
                Check.Equal("c1", string.Join(",", cs2.Groups[0].Actions), "未涉及子场景动作隔离");
                Check.True(PanelLibrary.Revision > revision, "多轮跨区移动推进 Revision");

                PanelLibrary.Initialize(anchor);
                var diskS1 = PanelLibrary.FindScene("gs1")!;
                var diskS2 = PanelLibrary.FindScene("gs2")!;
                var diskC1 = PanelLibrary.FindScene("cs1")!;
                var diskCommon = PanelLibrary.Current.Context.Common;
                Check.Equal("gs1", PanelLibrary.Current.Global.ActiveSceneId, "重读后活动全局场景保持");
                Check.Equal("a3", string.Join(",", diskS1.Groups.First(g => g.Id == "gA").Actions),
                    "重读后全局源分组动作一致");
                Check.Equal("a2,b1,u1", string.Join(",", diskS1.Groups.First(g => g.Id == "gB").Actions),
                    "重读后通用→全局落盘一致");
                Check.Equal("s1,s2,p1", string.Join(",", diskS2.Groups.First(g => g.Id == "gSolo").Actions),
                    "重读后上下文→全局落盘一致");
                Check.Equal(0, diskC1.Groups.First(g => g.Id == "cP").Actions.Count,
                    "重读后上下文源分组移空仍保留空分组");
                Check.Equal("a1", string.Join(",", diskCommon.First(g => g.Id == "u1").Actions),
                    "重读后通用 u1 被移走 u1 后剩 a1");
                Check.Equal("u2,a2,p2", string.Join(",", diskCommon.First(g => g.Id == "u2").Actions),
                    "重读后全局/上下文→通用落盘一致");
                Check.Equal("c1", string.Join(",", PanelLibrary.FindScene("cs2")!.Groups[0].Actions),
                    "重读后其它子场景不受影响");
            }
            finally
            {
                ConfigStore.Changed -= handler;
            }
        });
    }

    private static void SceneOrderGeometry()
    {
        var tabs = new[]
        {
            new Rect(0, 0, 40, 24),
            new Rect(42, 0, 40, 24),
            new Rect(84, 0, 40, 24),
        };
        SceneOrderDrop insideSource = PanelDragLayout.SceneOrderDrop(tabs, 0, new Point(30, 10), horizontal: true);
        Check.False(insideSource.Changed, "横向：留在源标签中线内 no-op");
        Check.Equal(0, insideSource.FinalIndex, "横向：源下标不变");
        SceneOrderDrop afterNext = PanelDragLayout.SceneOrderDrop(tabs, 0, new Point(70, 10), horizontal: true);
        Check.True(afterNext.Changed && afterNext.FinalIndex == 1 && afterNext.Boundary == 2,
            "横向：越过下一标签中线移到其后");
        SceneOrderDrop toFirst = PanelDragLayout.SceneOrderDrop(tabs, 2, new Point(5, 10), horizontal: true);
        Check.True(toFirst.Changed && toFirst.FinalIndex == 0 && toFirst.Boundary == 0,
            "横向：拖到最左前插到 0");
        SceneOrderDrop afterEnd = PanelDragLayout.SceneOrderDrop(tabs, 1, new Point(120, 10), horizontal: true);
        Check.True(afterEnd.Changed && afterEnd.FinalIndex == 2 && afterEnd.Boundary == 3,
            "横向：拖过最右后落到末尾");
        SceneOrderDrop sameTail = PanelDragLayout.SceneOrderDrop(tabs, 2, new Point(110, 10), horizontal: true);
        Check.False(sameTail.Changed, "横向：末项留在末尾 no-op");

        var rows = new[]
        {
            new Rect(0, 0, 200, 28),
            new Rect(0, 30, 200, 28),
            new Rect(0, 60, 200, 28),
        };
        SceneOrderDrop downOne = PanelDragLayout.SceneOrderDrop(rows, 0, new Point(20, 50), horizontal: false);
        Check.True(downOne.Changed && downOne.FinalIndex == 1 && downOne.Boundary == 2,
            "纵向：行下半区落到下一行之后");
        SceneOrderDrop upTop = PanelDragLayout.SceneOrderDrop(rows, 1, new Point(20, 5), horizontal: false);
        Check.True(upTop.Changed && upTop.FinalIndex == 0 && upTop.Boundary == 0,
            "纵向：拖到首行上半区插到 0");
        SceneOrderDrop sameLast = PanelDragLayout.SceneOrderDrop(rows, 2, new Point(20, 80), horizontal: false);
        Check.False(sameLast.Changed, "纵向：末行原位 no-op");
        Check.False(PanelDragLayout.SceneOrderDrop(Array.Empty<Rect>(), 0, new Point(0, 0), true).Changed,
            "空列表 no-op");
        Check.False(PanelDragLayout.SceneOrderDrop(rows, 3, new Point(0, 0), false).Changed,
            "越界源下标 no-op");
    }

    private static void SceneOrderPersist()
    {
        WithTempPanel((anchor, panel) =>
        {
            static PanelSceneDto MakeScene(string id, string name, string? parent = null, bool enabled = true) => new()
            {
                Id = id,
                Name = name,
                Icon = "app",
                Enabled = enabled,
                ParentId = parent,
                Groups = new List<PanelGroupDto>
                {
                    new() { Id = id + "g", Name = "开始" },
                },
            };

            panel.Global.Scenes.Clear();
            panel.Context.Scenes.Clear();
            panel.Context.Common.Clear();
            panel.Context.Common.Add(new PanelGroupDto { Id = "u1", Name = "通用" });

            var ga = MakeScene("ga", "全局甲");
            var gh1 = MakeScene("gh1", "停用一", enabled: false);
            var gb = MakeScene("gb", "全局乙");
            var gh2 = MakeScene("gh2", "停用二", enabled: false);
            var gc = MakeScene("gc", "全局丙");
            panel.Global.Scenes.AddRange(new[] { ga, gh1, gb, gh2, gc });
            panel.Global.ActiveSceneId = "gb";

            var cr1 = MakeScene("cr1", "上下文一");
            var cc1a = MakeScene("cc1a", "子一一", parent: "cr1");
            var cr2 = MakeScene("cr2", "上下文二");
            var crOff = MakeScene("crOff", "停用根", enabled: false);
            var cc1b = MakeScene("cc1b", "子一二", parent: "cr1");
            var cc2 = MakeScene("cc2", "子二一", parent: "cr2");
            panel.Context.Scenes.AddRange(new[] { cr1, cc1a, cr2, crOff, cc1b, cc2 });
            panel.Context.ActiveSceneId = "cr1";
            PanelLibrary.Save();

            string GlobalIds() => string.Join(",", panel.Global.Scenes.Select(s => s.Id));
            string ContextIds() => string.Join(",", panel.Context.Scenes.Select(s => s.Id));

            int notified = 0;
            Action handler = () => notified++;
            ConfigStore.Changed += handler;
            try
            {
                // 全局：可见 [ga,gb,gc]，把 gc 拖到 ga 后（跳过中间两个停用场景，停用原样保留）。
                int rev = PanelLibrary.Revision;
                var visibleGlobal = panel.Global.Scenes.Where(s => s.Enabled).ToList();
                Check.True(PanelLibrary.MoveSceneToBoundary(gc, visibleGlobal, 1), "全局：gc 移到 ga 后");
                Check.Equal("ga,gc,gh1,gb,gh2", GlobalIds(), "全局顺序：可见顺序与模型一致，停用仍在原位");
                Check.True(notified == 1 && PanelLibrary.Revision > rev, "全局排序触发 NotifyChanged 并推进 Revision");
                Check.Equal("gb", panel.Global.ActiveSceneId, "排序不改 ActiveSceneId");
                Check.True(ReferenceEquals(ga, panel.Global.Scenes[0]) && ReferenceEquals(gc, panel.Global.Scenes[1]),
                    "排序搬动原场景对象");
                Check.True(ga.Name == "全局甲" && gc.Name == "全局丙" && gc.Groups.Count == 1 && gc.Groups[0].Id == "gcg",
                    "排序不改名称 / 分组");
                Check.True(!gh1.Enabled && !gh2.Enabled && gh1.ParentId == null && gh2.ParentId == null,
                    "停用全局场景原样保留");

                // 原位 no-op：不写模型、不写盘、不通知。
                int revNoop = PanelLibrary.Revision;
                int notifyNoop = notified;
                var visibleAfter = panel.Global.Scenes.Where(s => s.Enabled).ToList();
                Check.False(PanelLibrary.MoveSceneToBoundary(gc, visibleAfter, 2), "原位边界 no-op");
                Check.False(PanelLibrary.MoveScene(gc, gc, after: true), "目标是自己 no-op");
                Check.False(PanelLibrary.MoveScene(gc, cr1, after: true), "全局 → 上下文跨区 no-op");
                Check.False(PanelLibrary.MoveScene(cc1a, gc, after: true), "上下文 → 全局跨区 no-op");
                Check.False(PanelLibrary.MoveSceneToBoundary(gc, visibleAfter, 99), "越界边界 no-op");
                Check.Equal(revNoop, PanelLibrary.Revision, "no-op 不推进 Revision");
                Check.Equal(notifyNoop, notified, "no-op 不触发 NotifyChanged");
                Check.Equal("ga,gc,gh1,gb,gh2", GlobalIds(), "no-op 后全局顺序不变");

                // 上下文根：可见启用根 [cr1,cr2]，把 cr1 拖到末尾（crOff 停用根随根槽位一起换序但保留归属）。
                var visibleRoots = panel.Context.Scenes
                    .Where(s => s.Enabled && string.IsNullOrEmpty(s.ParentId)).ToList();
                Check.True(PanelLibrary.MoveSceneToBoundary(cr1, visibleRoots, 2), "根场景 cr1 移到 cr2 后");
                Check.Equal("cr2,cc1a,cr1,crOff,cc1b,cc2", ContextIds(), "根排序只换根槽位，子场景位置与归属不动");
                Check.True(cc1a.ParentId == "cr1" && cc1b.ParentId == "cr1"
                           && cc2.ParentId == "cr2", "根排序不改子场景 ParentId");
                Check.True(!crOff.Enabled && crOff.ParentId == null, "停用根场景保留且仍为根");

                // 根 ↔ 子跨类型 no-op。
                int revType = PanelLibrary.Revision;
                int notifyType = notified;
                Check.False(PanelLibrary.MoveScene(cr1, cc1a, after: true), "根拖到子场景 no-op");
                Check.False(PanelLibrary.MoveScene(cc1a, cr2, after: true), "子场景拖到根 no-op");
                Check.Equal(revType, PanelLibrary.Revision, "跨类型 no-op 不推进 Revision");
                Check.Equal(notifyType, notified, "跨类型 no-op 不触发 NotifyChanged");

                // 同一父场景的兄弟：cc1a 移到 cc1b 后；不同父的子场景 no-op。
                Check.True(PanelLibrary.MoveScene(cc1a, cc1b, after: true), "同父兄弟 cc1a 移到 cc1b 后");
                Check.Equal("cr2,cc1b,cr1,crOff,cc1a,cc2", ContextIds(), "兄弟换序只换同父子槽位");
                Check.True(cc1a.ParentId == "cr1" && cc1b.ParentId == "cr1" && cc2.ParentId == "cr2",
                    "兄弟换序不改 ParentId");
                int revSibling = PanelLibrary.Revision;
                int notifySibling = notified;
                Check.False(PanelLibrary.MoveScene(cc1b, cc2, after: true), "不同父的子场景 no-op");
                Check.Equal(revSibling, PanelLibrary.Revision, "不同父 no-op 不推进 Revision");
                Check.Equal(notifySibling, notified, "不同父 no-op 不触发 NotifyChanged");
                Check.Equal("cr2,cc1b,cr1,crOff,cc1a,cc2", ContextIds(), "不同父 no-op 后顺序不变");

                // 落盘重读：顺序与全部字段一致。
                PanelLibrary.Initialize(anchor);
                var disk = PanelLibrary.Current;
                Check.Equal("ga,gc,gh1,gb,gh2", string.Join(",", disk.Global.Scenes.Select(s => s.Id)),
                    "重读后全局场景顺序一致");
                Check.Equal("cr2,cc1b,cr1,crOff,cc1a,cc2", string.Join(",", disk.Context.Scenes.Select(s => s.Id)),
                    "重读后上下文场景顺序一致");
                Check.Equal("gb", disk.Global.ActiveSceneId, "重读后活动全局场景保持");
                Check.Equal("cr1", disk.Context.ActiveSceneId, "重读后活动上下文记忆保持");
                Check.Equal("u1", disk.Context.Common[0].Id, "排序不影响通用分组");
                PanelSceneDto diskGc = PanelLibrary.FindScene("gc")!;
                Check.True(diskGc.Name == "全局丙" && diskGc.Enabled && diskGc.Groups.Count == 1
                           && diskGc.Groups[0].Id == "gcg", "重读后全局场景字段不变");
                PanelSceneDto diskGh1 = PanelLibrary.FindScene("gh1")!;
                PanelSceneDto diskGh2 = PanelLibrary.FindScene("gh2")!;
                Check.True(!diskGh1.Enabled && !diskGh2.Enabled && diskGh1.Name == "停用一" && diskGh2.Name == "停用二",
                    "重读后停用全局场景保留");
                PanelSceneDto diskCrOff = PanelLibrary.FindScene("crOff")!;
                Check.True(!diskCrOff.Enabled && diskCrOff.ParentId == null && diskCrOff.Name == "停用根",
                    "重读后停用根场景保留");
                PanelSceneDto diskCc1b = PanelLibrary.FindScene("cc1b")!;
                PanelSceneDto diskCc1a = PanelLibrary.FindScene("cc1a")!;
                PanelSceneDto diskCc2 = PanelLibrary.FindScene("cc2")!;
                Check.True(diskCc1b.ParentId == "cr1" && diskCc1a.ParentId == "cr1" && diskCc2.ParentId == "cr2",
                    "重读后父子归属不变");
            }
            finally
            {
                ConfigStore.Changed -= handler;
            }
        });
    }

    private static void GroupRenameRuleTest()
    {
        Check.True(GroupRenameRules.TryResolve("  新名字  ", "旧名字", out string trimmed) && trimmed == "新名字",
            "trim 后非空且与原名不同才改");
        Check.False(GroupRenameRules.TryResolve("   ", "旧名字", out string stay1) && stay1 == "旧名字",
            "纯空白不改名且保留原名");
        Check.False(GroupRenameRules.TryResolve("", "旧名字", out string stay2) && stay2 == "旧名字",
            "空串不改名");
        Check.False(GroupRenameRules.TryResolve("旧名字", "旧名字", out _), "同名不写");
        Check.False(GroupRenameRules.TryResolve(" 旧名字 ", "旧名字", out _), "仅首尾空白视同同名不写");
        Check.False(GroupRenameRules.TryResolve(null, "旧名字", out _), "null 不改名");

        Check.Equal("修改分组名称", GroupRenameRules.DialogTitle, "分组改名弹窗标题与场景改名统一");
        Check.Equal("输入新的分组名称：", GroupRenameRules.DialogPrompt, "分组改名弹窗提示");
        Check.Equal("分组名称不能为空。", GroupRenameRules.Validate("   "), "纯空白校验收口与 TryResolve 一致");
        Check.Equal("分组名称不能为空。", GroupRenameRules.Validate(""), "空串校验提示");
        Check.Equal("分组名称不能为空。", GroupRenameRules.Validate(null), "null 校验提示");
        Check.True(GroupRenameRules.Validate(" 新名字 ") == null, "非空输入通过校验（保存时再 trim）");
        Check.True(GroupRenameRules.Validate("旧名字") == null, "同名也通过校验（由 TryResolve 决定不写盘）");
    }

    private static void WindowMenuPolicy()
    {
        Check.Equal(PanelWindowMenuKind.None,
            PanelWindowMenuPolicy.Resolve(hasOwnMenu: false, interactive: false, inGlobalZone: false, inContextZone: false),
            "标题栏 / 左栏空白不弹空菜单");
        Check.Equal(PanelWindowMenuKind.GlobalZone,
            PanelWindowMenuPolicy.Resolve(false, false, inGlobalZone: true, inContextZone: false),
            "全局区空白弹区菜单");
        Check.Equal(PanelWindowMenuKind.ContextZone,
            PanelWindowMenuPolicy.Resolve(false, false, inGlobalZone: false, inContextZone: true),
            "上下文区空白弹区菜单");
        Check.Equal(PanelWindowMenuKind.GlobalZone,
            PanelWindowMenuPolicy.Resolve(false, false, true, true),
            "两区条件同时成立按全局区优先");
        Check.Equal(PanelWindowMenuKind.None,
            PanelWindowMenuPolicy.Resolve(hasOwnMenu: true, interactive: false, inGlobalZone: true, inContextZone: false),
            "控件自带菜单不抢");
        Check.Equal(PanelWindowMenuKind.None,
            PanelWindowMenuPolicy.Resolve(hasOwnMenu: false, interactive: true, inGlobalZone: false, inContextZone: true),
            "交互控件不抢原生右键");
    }

    private static void ResolveGroupLookup()
    {
        WithTempPanel((anchor, panel) =>
        {
            PanelGroupDto live = panel.Global.Scenes.First(s => s.Id == "gs1").Groups.First(g => g.Id == "gA");
            Check.True(ReferenceEquals(PanelLibrary.ResolveGroup(live), live), "活对象原样返回");

            var stale = new PanelGroupDto { Id = "gA", Name = "旧引用" };
            PanelGroupDto? resolved = PanelLibrary.ResolveGroup(stale);
            Check.True(ReferenceEquals(resolved, live), "旧引用按 Id 解析到当前内存里的活分组");
            Check.False(ReferenceEquals(resolved, stale), "不会返回菜单上捕获的旧对象");

            Check.True(PanelLibrary.ResolveGroup(new PanelGroupDto { Id = "gone" }) == null, "已删分组返回 null");
            Check.True(PanelLibrary.ResolveGroup(null) == null, "空引用返回 null");

            // 面板重读后 Current 换成新对象：重读前捕获的引用要按 Id 找回新对象。
            PanelLibrary.Initialize(anchor);
            PanelGroupDto fresh = PanelLibrary.Current.Global.Scenes.First(s => s.Id == "gs1").Groups.First(g => g.Id == "gA");
            Check.False(ReferenceEquals(live, fresh), "重读后内存分组对象已替换");
            Check.True(ReferenceEquals(PanelLibrary.ResolveGroup(live), fresh), "重载后旧引用仍能解析到新活对象");
        });
    }

    private static void WithTempPanel(Action<string, PanelConfig> test)
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-selftest",
            "panel-groups-" + Guid.NewGuid().ToString("N")[..8]);
        string anchor = Path.Combine(root, "LTools.json");
        Type panelType = typeof(PanelLibrary);
        PanelConfig savedPanel = PanelLibrary.Current;
        int savedRevision = PanelLibrary.Revision;
        object? savedPanelPath = Field(panelType, "_path").GetValue(null);

        try
        {
            Directory.CreateDirectory(ConfigBundle.ConfigDir(anchor));
            Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(anchor)!, "actions"));
            ConfigBundle.WriteSettings(anchor, new SettingsFile());
            ConfigBundle.WriteUi(anchor, new UiStateFile());
            ConfigBundle.WriteHotkeys(anchor, new HotkeyFile());
            ConfigBundle.WriteFloating(anchor, new FloatingFile());
            ConfigBundle.WriteMacros(anchor, new MacroFile());
            ConfigBundle.WriteTriggers(anchor, new TriggersFile());
            ConfigBundle.WritePanel(anchor, new PanelFile { Panel = GroupFixturePanel() });

            PanelLibrary.Initialize(anchor);
            test(anchor, PanelLibrary.Current);
        }
        finally
        {
            Field(panelType, "<Current>k__BackingField").SetValue(null, savedPanel);
            Field(panelType, "<Revision>k__BackingField").SetValue(null, savedRevision);
            Field(panelType, "_path").SetValue(null, savedPanelPath);
            try { Directory.Delete(root, recursive: true); } catch { /* 清理失败不影响断言 */ }
        }
    }

    private static PanelConfig GroupFixturePanel()
    {
        var panel = new PanelConfig();
        panel.Global.Scenes.Add(new PanelSceneDto
        {
            Id = "gs1",
            Name = "全局甲",
            Icon = "app",
            Groups = new List<PanelGroupDto>
            {
                new() { Id = "gA", Name = "甲", Actions = new List<string> { "a1", "a2", "a3" } },
                new() { Id = "gB", Name = "乙", Actions = new List<string> { "a2", "b1" } },
            },
        });
        panel.Global.Scenes.Add(new PanelSceneDto
        {
            Id = "gs2",
            Name = "全局乙",
            Icon = "app",
            Groups = new List<PanelGroupDto>
            {
                new() { Id = "gSolo", Name = "独", Actions = new List<string> { "s1", "s2" } },
            },
        });
        panel.Global.ActiveSceneId = "gs1";
        panel.Context.Scenes.Add(new PanelSceneDto
        {
            Id = "cs1",
            Name = "上下文甲",
            Icon = "app",
            Groups = new List<PanelGroupDto>
            {
                new() { Id = "cP", Name = "父组", Actions = new List<string> { "p1", "p2" } },
                new() { Id = "cSibling", Name = "旁组", Actions = new List<string> { "a1", "c2" } },
            },
        });
        panel.Context.Scenes.Add(new PanelSceneDto
        {
            Id = "cs2",
            Name = "子窗口",
            Icon = "app",
            ParentId = "cs1",
            Groups = new List<PanelGroupDto>
            {
                new() { Id = "cC", Name = "子组", Actions = new List<string> { "c1" } },
            },
        });
        panel.Context.Scenes.Add(new PanelSceneDto
        {
            Id = "cs3",
            Name = "上下文丙",
            Icon = "app",
            Groups = new List<PanelGroupDto>
            {
                new() { Id = "cT", Name = "单组", Actions = new List<string> { "t1" } },
            },
        });
        panel.Context.Common.Add(new PanelGroupDto { Id = "u1", Name = "通用组", Actions = new List<string> { "u1", "a1" } });
        panel.Context.Common.Add(new PanelGroupDto { Id = "u2", Name = "通用二", Actions = new List<string> { "u2" } });
        return panel;
    }

    private static string GroupIds(PanelSceneDto scene) =>
        string.Join(",", scene.Groups.Select(g => g.Id));

    private static PanelGroupDto Group(PanelSceneDto scene, string id) =>
        scene.Groups.First(g => g.Id == id);

    private static FieldInfo Field(Type type, string name) =>
        type.GetField(name, BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new InvalidOperationException($"{type.Name}.{name} 不存在");

    private static void Seed(string anchor)
    {
        Directory.CreateDirectory(ConfigBundle.ConfigDir(anchor));
        Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(anchor)!, "actions"));
        ConfigBundle.WriteSettings(anchor, new SettingsFile());
        ConfigBundle.WriteUi(anchor, new UiStateFile());
        ConfigBundle.WriteHotkeys(anchor, new HotkeyFile());
        ConfigBundle.WriteFloating(anchor, new FloatingFile());
        ConfigBundle.WriteMacros(anchor, new MacroFile());
        ConfigBundle.WriteTriggers(anchor, new TriggersFile());

        var panel = new PanelConfig();
        panel.Global.Scenes.Add(new PanelSceneDto
        {
            Id = "s1",
            Name = "场景一",
            Icon = "app",
            Groups = new List<PanelGroupDto>
            {
                new() { Id = "gA", Name = "甲", Actions = new List<string> { "a1", "a2", "a3" } },
                new() { Id = "gB", Name = "乙", Actions = new List<string> { "c1" } },
                new() { Id = "gC", Name = "丙", Actions = new List<string>() },
            },
        });
        panel.Global.ActiveSceneId = "s1";
        panel.Context.Scenes.Add(new PanelSceneDto
        {
            Id = "s2",
            Name = "场景二",
            Icon = "app",
            Groups = new List<PanelGroupDto>
            {
                new() { Id = "gD", Name = "丁", Actions = new List<string> { "x1" } },
            },
        });
        panel.Context.Common.Add(new PanelGroupDto { Id = "common1", Name = "常用" });
        ConfigBundle.WritePanel(anchor, new PanelFile { Panel = panel });
    }
}
