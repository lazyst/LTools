using System;
using System.Collections.Generic;
using LTools.Config;
using LTools.Features;
using LTools.Features.Panel;

namespace LTools.Core.SelfTest;

/// <summary>
/// 面板鼠标弹出方式（长按右键 / 按住右键移动 / 鼠标中键）的纯逻辑：
/// 移动阈值、右键候选状态机、中键弹出与让路条件、默认配置值。
/// </summary>
internal static class PanelPopupSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("panelPopup", "弹出方式：移动 / 长按阈值夹取与距离判定（横竖斜 / 边界）", DragThreshold));
        cases.Add(new("panelPopup",
            "弹出方式：右键状态机（阈值前移动触发 / 阈值边界 / 超阈值后移动失效 / 长按开关两路 / 短按还原 / 迟到计时 / 都关放行）",
            RightStateMachine));
        cases.Add(new("panelPopup", "弹出方式：中键弹出与让路条件（总开关 / 方式 / 面板已开 / 浮层 / 菜单 / 禁止名单）",
            MiddleConditions));
        cases.Add(new("panelPopup", "弹出方式：自有浮层矩形命中（闭区间 / 空数组 / 多矩形）", OverlayRects));
        cases.Add(new("panelPopup", "弹出方式：默认值（总开关开 / 长按开 / 移动与中键关 / 阈值 150ms 与 10px）", Defaults));
    }

    private static void DragThreshold()
    {
        Check.Equal(4, PanelPopupGesture.ClampDragThresholdPx(-10), "负值夹到下限 4");
        Check.Equal(4, PanelPopupGesture.ClampDragThresholdPx(0), "0 夹到下限 4");
        Check.Equal(4, PanelPopupGesture.ClampDragThresholdPx(3), "3 夹到下限 4");
        Check.Equal(4, PanelPopupGesture.ClampDragThresholdPx(4), "4 保持");
        Check.Equal(10, PanelPopupGesture.ClampDragThresholdPx(10), "10 保持");
        Check.Equal(24, PanelPopupGesture.ClampDragThresholdPx(24), "24 保持");
        Check.Equal(24, PanelPopupGesture.ClampDragThresholdPx(25), "25 夹到上限 24");
        Check.Equal(24, PanelPopupGesture.ClampDragThresholdPx(999), "大值夹到上限 24");

        Check.False(PanelPopupGesture.DragThresholdReached(9, 0, 10), "横向 9px 未达 10px 阈值");
        Check.True(PanelPopupGesture.DragThresholdReached(10, 0, 10), "横向等于阈值触发");
        Check.True(PanelPopupGesture.DragThresholdReached(-10, 0, 10), "反方向横向也触发");
        Check.False(PanelPopupGesture.DragThresholdReached(0, 9, 10), "纵向 9px 未达阈值");
        Check.True(PanelPopupGesture.DragThresholdReached(0, -10, 10), "纵向反方向达到阈值触发");
        Check.False(PanelPopupGesture.DragThresholdReached(6, 7, 10), "斜向 sqrt(85) < 10 不触发");
        Check.True(PanelPopupGesture.DragThresholdReached(6, 8, 10), "斜向 3-4-5 比例 = 10 触发");
        Check.True(PanelPopupGesture.DragThresholdReached(8, 6, 10), "斜向交换分量也触发");
        Check.False(PanelPopupGesture.DragThresholdReached(3, 0, 1), "异常小阈值夹到 4：3px 不触发");

        Check.Equal(100, PanelPopupGesture.ClampLongPressThresholdMs(-5), "长按阈值负值夹到下限 100ms");
        Check.Equal(100, PanelPopupGesture.ClampLongPressThresholdMs(99), "长按阈值 99 夹到 100ms");
        Check.Equal(100, PanelPopupGesture.ClampLongPressThresholdMs(100), "长按阈值 100 保持");
        Check.Equal(150, PanelPopupGesture.ClampLongPressThresholdMs(150), "长按阈值 150 保持");
        Check.Equal(800, PanelPopupGesture.ClampLongPressThresholdMs(800), "长按阈值 800 保持");
        Check.Equal(800, PanelPopupGesture.ClampLongPressThresholdMs(801), "长按阈值 801 夹到 800ms");
    }

    private static void RightStateMachine()
    {
        // 两种右键方式都关 / 总开关关：不接管（down / up 原样放行）
        Check.Equal(RightDownDecision.PassThrough,
            RightPopupState.Begin(true, false, false, 10, 150, 1000, 0, 0, out RightPopupState off),
            "两种右键方式都关：down 放行");
        Check.False(off.Candidate, "未接管时不进入候选");
        Check.Equal(RightUpDecision.PassThrough, off.Up(), "未接管时 up 放行");
        Check.Equal(RightDownDecision.PassThrough,
            RightPopupState.Begin(false, true, true, 10, 150, 1000, 0, 0, out _),
            "总开关关：即使两种方式开也不接管");

        // 仅长按：移动不触发；阈值前长按不触发；到点触发一次；之后移动 / 再次到点都不触发
        Check.Equal(RightDownDecision.Track,
            RightPopupState.Begin(true, true, false, 10, 100, 1000, 100, 100, out RightPopupState longOnly),
            "仅长按：进入候选");
        Check.True(longOnly.LongPressArmed && !longOnly.DragArmed, "仅长按：只跟踪长按、不跟踪移动");
        Check.Equal(1000L, longOnly.DownTick, "记录按下 tick");
        Check.Equal(1100L, longOnly.DeadlineTick, "截止 tick = 按下 + 长按阈值");
        Check.False(longOnly.Move(1050, 300, 300), "仅长按：阈值前移动不触发");
        Check.False(longOnly.ThresholdElapsed(1099), "仅长按：阈值前一毫秒不到点");
        Check.True(longOnly.ThresholdElapsed(1100), "仅长按：阈值到点触发");
        Check.False(longOnly.ThresholdElapsed(1200), "已触发后长按不再触发第二次");
        Check.True(longOnly.Triggered, "长按触发后标记吞配对 up");
        Check.False(longOnly.Move(1201, 500, 500), "长按触发后移动不再触发");
        Check.Equal(RightUpDecision.Swallow, longOnly.Up(), "长按触发：抬起吞掉");
        Check.Equal(RightUpDecision.PassThrough, longOnly.Up(), "吞掉一次后状态已清");

        // 仅长按短按：未到阈值抬起还原；之后迟到计时不再弹
        RightPopupState.Begin(true, true, false, 10, 100, 1000, 0, 0, out RightPopupState longShort);
        longShort.Move(1050, 50, 50);
        Check.False(longShort.ThresholdElapsed(1099), "短按：阈值前计时不触发");
        Check.Equal(RightUpDecision.RestoreNative, longShort.Up(), "短按抬起：还原原生右键");
        Check.Equal(RightUpDecision.PassThrough, longShort.Up(), "短按还原只一次");
        Check.False(longShort.ThresholdElapsed(1300), "短按已还原后迟到计时不再弹面板");

        // 仅移动：阈值前移动达阈值立即触发；阈值后移动不触发；up 吞掉
        Check.Equal(RightDownDecision.Track,
            RightPopupState.Begin(true, false, true, 10, 100, 0, 50, 50, out RightPopupState dragOnly),
            "仅移动：进入候选");
        Check.True(dragOnly.DragArmed && !dragOnly.LongPressArmed, "仅移动：跟踪移动、不启长按");
        Check.Equal(100L, dragOnly.DeadlineTick, "仅移动也用长按阈值做时间窗");
        Check.False(dragOnly.Move(99, 59, 50), "未达阈值（9px）不触发");
        Check.True(dragOnly.Move(99, 60, 50), "阈值前达到阈值（10px）立即触发");
        Check.False(dragOnly.Move(100, 500, 500), "已触发后移动不再触发第二次");
        Check.False(dragOnly.ThresholdElapsed(100), "移动已触发后到点不再触发");
        Check.Equal(RightUpDecision.Swallow, dragOnly.Up(), "移动触发：抬起吞掉");

        // 仅移动短按：阈值前未过阈值 / 未移动抬起还原
        RightPopupState.Begin(true, false, true, 10, 100, 0, 0, 0, out RightPopupState dragShort);
        dragShort.Move(50, 3, 4);
        Check.Equal(RightUpDecision.RestoreNative, dragShort.Up(), "仅移动短按（5px 未过阈值）：还原原生右键");

        RightPopupState.Begin(true, false, true, 10, 100, 0, 0, 0, out RightPopupState dragNoMove);
        Check.Equal(RightUpDecision.RestoreNative, dragNoMove.Up(), "仅移动短按（没移动）：还原原生右键");
        Check.False(dragNoMove.ThresholdElapsed(200), "短按还原后迟到计时不再触发");

        // 仅移动：超过长按阈值后移动失效，不弹；up 仍还原一次原生右键
        RightPopupState.Begin(true, false, true, 10, 100, 0, 0, 0, out RightPopupState dragExpired);
        Check.False(dragExpired.ThresholdElapsed(100), "仅移动：阈值到点不弹面板（只关闭移动时间窗）");
        Check.True(dragExpired.ThresholdReached && dragExpired.Candidate && !dragExpired.Triggered,
            "仅移动超时：移动窗已关、候选仍在、未触发");
        Check.False(dragExpired.Move(101, 500, 500), "仅移动超阈值后移动不触发");
        Check.False(dragExpired.Move(150, 500, 500), "仅移动超阈值后继续移动仍不触发");
        Check.Equal(RightUpDecision.RestoreNative, dragExpired.Up(), "仅移动超阈值后抬起仍还原原生右键");
        Check.False(dragExpired.ThresholdElapsed(200), "还原后迟到计时不再动作");

        // 仅移动：计时器还没来但 tick 已过截止，移动同样按边界失效；up 还原
        RightPopupState.Begin(true, false, true, 10, 100, 0, 0, 0, out RightPopupState dragLateTimer);
        Check.False(dragLateTimer.Move(100, 500, 500), "超阈值（计时迟到）移动不触发");
        Check.False(dragLateTimer.Move(120, 500, 500), "超阈值后持续移动仍不触发");
        Check.Equal(RightUpDecision.RestoreNative, dragLateTimer.Up(), "计时迟到时超阈值抬起仍还原原生右键");
        Check.False(dragLateTimer.ThresholdElapsed(140), "还原后迟到计时不再动作");

        // 两者同时开：先移动触发 -> 之后长按到点不再触发
        RightPopupState.Begin(true, true, true, 10, 100, 0, 0, 0, out RightPopupState bothMoveFirst);
        Check.True(bothMoveFirst.Move(50, 0, 10), "都开：阈值前先移动过阈值触发");
        Check.False(bothMoveFirst.ThresholdElapsed(100), "都开：移动已触发后长按不再触发");
        Check.False(bothMoveFirst.Move(101, 200, 200), "都开：移动触发后继续移动不再触发");
        Check.Equal(RightUpDecision.Swallow, bothMoveFirst.Up(), "都开（先移动）：抬起吞掉");

        // 两者同时开：先长按到点 -> 之后移动不触发（不会再弹一次）
        RightPopupState.Begin(true, true, true, 10, 100, 0, 0, 0, out RightPopupState bothLongFirst);
        Check.True(bothLongFirst.ThresholdElapsed(100), "都开：先长按到点触发");
        Check.False(bothLongFirst.Move(100, 200, 200), "都开：阈值时刻移动不再触发");
        Check.False(bothLongFirst.Move(150, 200, 200), "都开：长按触发后移动不再触发");
        Check.Equal(RightUpDecision.Swallow, bothLongFirst.Up(), "都开（先长按）：抬起吞掉");

        // 边界：阈值前一毫秒有效，阈值当刻起移动失效（长按开由长按触发）
        RightPopupState.Begin(true, true, true, 10, 150, 500, 50, 50, out RightPopupState beforeDeadline);
        Check.True(beforeDeadline.Move(649, 60, 50), "阈值边界：前 1ms 达阈值仍由移动触发");

        RightPopupState.Begin(true, true, true, 10, 150, 500, 50, 50, out RightPopupState atDeadline);
        Check.False(atDeadline.Move(650, 60, 50), "阈值边界：正好到截止 tick 移动不触发");
        Check.False(atDeadline.ThresholdElapsed(649), "阈值边界：提前 1ms 计时不触发");
        Check.True(atDeadline.ThresholdElapsed(650), "阈值边界：到截止 tick 长按触发一次");
        Check.False(atDeadline.Move(650, 60, 50), "阈值边界：长按触发后同刻移动不触发");
        Check.Equal(RightUpDecision.Swallow, atDeadline.Up(), "阈值边界：长按触发后抬起吞掉");

        // 候选阈值夹取作用于两套阈值
        RightPopupState.Begin(true, false, true, 999, 1, 1000, 0, 0, out RightPopupState clamped);
        Check.Equal(1100L, clamped.DeadlineTick, "候选长按阈值夹到下限 100ms");
        Check.False(clamped.Move(1099, 23, 0), "候选移动阈值夹到 24：23px 不触发");
        Check.True(clamped.Move(1099, 24, 0), "候选移动阈值夹到 24：24px 触发");
        clamped.Clear();
        Check.False(clamped.Candidate || clamped.Triggered || clamped.ThresholdReached,
            "Clear 清掉候选 / 触发 / 阈值标记");
        Check.False(clamped.Move(1099, 24, 0), "Clear 后移动不再触发");
        Check.False(clamped.ThresholdElapsed(1100), "Clear 后到点不再触发");
        Check.Equal(RightUpDecision.PassThrough, clamped.Up(), "Clear 后抬起原样放行");

        RightPopupState.Begin(true, true, true, 10, 9999, 0, 0, 0, out RightPopupState longClamped);
        Check.Equal(800L, longClamped.DeadlineTick, "候选长按阈值夹到上限 800ms");
    }

    private static void MiddleConditions()
    {
        Check.True(PanelPopupGesture.ShouldPopupOnMiddle(true, true, false, false, false, false), "都开且在普通窗口：中键弹出");
        Check.False(PanelPopupGesture.ShouldPopupOnMiddle(false, true, false, false, false, false), "总开关关：不弹");
        Check.False(PanelPopupGesture.ShouldPopupOnMiddle(true, false, false, false, false, false), "中键方式关：不弹");
        Check.False(PanelPopupGesture.ShouldPopupOnMiddle(true, true, true, false, false, false), "面板已开：不抢中键");
        Check.False(PanelPopupGesture.ShouldPopupOnMiddle(true, true, false, true, false, false), "光标在悬浮项 / 贴图上：让路");
        Check.False(PanelPopupGesture.ShouldPopupOnMiddle(true, true, false, false, true, false), "光标在自有菜单上：让路");
        Check.False(PanelPopupGesture.ShouldPopupOnMiddle(true, true, false, false, false, true), "禁止弹出名单命中：让路");

        Check.True(PanelPopupGesture.MiddleBaseAllowed(true, true, false, false, false), "基础判定：开关开、面板关、不压浮层");
        Check.False(PanelPopupGesture.MiddleBaseAllowed(true, true, false, true, false), "基础判定：压浮层 False");
        Check.False(PanelPopupGesture.MiddleBaseAllowed(true, true, false, false, true), "基础判定：压菜单 False");
        Check.False(PanelPopupGesture.MiddleBaseAllowed(true, false, false, false, false), "基础判定：中键方式关 False");
    }

    private static void OverlayRects()
    {
        var rects = new[]
        {
            new HookMirror.Rect(0, 0, 10, 20),
            new HookMirror.Rect(100, 200, 150, 260),
        };
        Check.True(PanelPopupGesture.AnyRectContains(rects, 0, 0), "左上角（含边界）命中");
        Check.True(PanelPopupGesture.AnyRectContains(rects, 10, 20), "右下角（闭区间）命中");
        Check.True(PanelPopupGesture.AnyRectContains(rects, 125, 230), "第二个矩形内命中");
        Check.False(PanelPopupGesture.AnyRectContains(rects, -1, 0), "左外 1px 不命中");
        Check.False(PanelPopupGesture.AnyRectContains(rects, 11, 20), "右外 1px 不命中");
        Check.False(PanelPopupGesture.AnyRectContains(rects, 50, 50), "两矩形之间不命中");
        Check.False(PanelPopupGesture.AnyRectContains(Array.Empty<HookMirror.Rect>(), 0, 0), "空数组不命中");
        Check.False(PanelPopupGesture.AnyRectContains(null, 0, 0), "null 不命中");
    }

    private static void Defaults()
    {
        var config = new SuperPanelConfig();
        Check.True(config.Enabled, "总开关默认开");
        Check.True(config.LongPressEnabled, "长按右键默认开");
        Check.Equal(150, config.LongPressThresholdMs, "长按阈值默认 150ms");
        Check.False(config.RightDragEnabled, "按住右键移动默认关");
        Check.Equal(10, config.RightDragThresholdPx, "移动阈值默认 10px");
        Check.False(config.MiddleClickEnabled, "鼠标中键默认关");
    }
}
