using System;
using LTools.Features;

namespace LTools.Features.Panel;

/// <summary>右键按下时是否接管整组右键（吞 down / up）还是原样放行。</summary>
internal enum RightDownDecision
{
    /// <summary>不接管：down / up 都原样交给系统。</summary>
    PassThrough,
    /// <summary>吞掉 down，进入弹出候选（等移动过阈值或长按到点，短按还原原生右键）。</summary>
    Track,
}

/// <summary>右键抬起时怎么处理。</summary>
internal enum RightUpDecision
{
    /// <summary>不是候选：原样放行。</summary>
    PassThrough,
    /// <summary>已由移动或长按触发：吞掉配对 up（不注入）。</summary>
    Swallow,
    /// <summary>候选未触发就抬起（短按）：吞掉并注入一次原生右键。</summary>
    RestoreNative,
}

/// <summary>
/// 面板鼠标弹出方式的纯逻辑：右键移动阈值判定、右键候选状态机、中键弹出条件。
/// 钩子回调只做一次标量/整数判定，不碰 WPF、不分配；全部可在 selftest 直接断言。
/// </summary>
internal static class PanelPopupGesture
{
    /// <summary>按住右键移动阈值下限（物理像素）。</summary>
    public const int MinDragThresholdPx = 4;

    /// <summary>按住右键移动阈值上限（物理像素）。</summary>
    public const int MaxDragThresholdPx = 24;

    /// <summary>默认移动阈值（物理像素）。</summary>
    public const int DefaultDragThresholdPx = 10;

    /// <summary>长按阈值下限（ms，长按右键与右键移动的有效时间窗共用）。</summary>
    public const int MinLongPressThresholdMs = 100;

    /// <summary>长按阈值上限（ms）。</summary>
    public const int MaxLongPressThresholdMs = 800;

    /// <summary>长按阈值默认值（ms）。</summary>
    public const int DefaultLongPressThresholdMs = 150;

    /// <summary>配置值夹到合法区间（4–24 物理像素），防止手改配置导致异常判定。</summary>
    public static int ClampDragThresholdPx(int px) =>
        px < MinDragThresholdPx ? MinDragThresholdPx
        : px > MaxDragThresholdPx ? MaxDragThresholdPx
        : px;

    /// <summary>长按阈值夹到合法区间（100–800ms）；右键移动只在这段时间窗内生效。</summary>
    public static int ClampLongPressThresholdMs(int ms) =>
        ms < MinLongPressThresholdMs ? MinLongPressThresholdMs
        : ms > MaxLongPressThresholdMs ? MaxLongPressThresholdMs
        : ms;

    /// <summary>右键手势（长按 / 移动）是否接管：总开关开且至少开一种右键方式。</summary>
    public static bool RightGestureEnabled(bool globalEnabled, bool longPressEnabled, bool rightDragEnabled) =>
        globalEnabled && (longPressEnabled || rightDragEnabled);

    /// <summary>右键移动距离是否达到阈值（物理像素，平方比较，按欧氏距离）。</summary>
    public static bool DragThresholdReached(int dx, int dy, int thresholdPx)
    {
        int threshold = ClampDragThresholdPx(thresholdPx);
        long x = dx;
        long y = dy;
        long t = threshold;
        return x * x + y * y >= t * t;
    }

    /// <summary>坐标是否落在任一物理像素矩形内（闭区间，悬浮项 / 贴图让路用）。</summary>
    public static bool AnyRectContains(HookMirror.Rect[]? rects, int x, int y)
    {
        if (rects == null) return false;
        for (int i = 0; i < rects.Length; i++)
            if (rects[i].Contains(x, y)) return true;
        return false;
    }

    /// <summary>
    /// 中键基础让路判定：总开关与中键方式都开、面板未打开、光标不在自有浮层 / 菜单上。
    /// 禁止弹出名单是另一层（要查窗口 / 进程），由调用方补上后走 <see cref="ShouldPopupOnMiddle"/>。
    /// </summary>
    public static bool MiddleBaseAllowed(bool globalEnabled, bool middleClickEnabled, bool panelOpen,
        bool overOwnOverlay, bool overMenu) =>
        globalEnabled && middleClickEnabled && !panelOpen && !overOwnOverlay && !overMenu;

    /// <summary>中键按下是否弹出面板（含禁止弹出名单判定）。</summary>
    public static bool ShouldPopupOnMiddle(bool globalEnabled, bool middleClickEnabled, bool panelOpen,
        bool overOwnOverlay, bool overMenu, bool blocked) =>
        MiddleBaseAllowed(globalEnabled, middleClickEnabled, panelOpen, overOwnOverlay, overMenu) && !blocked;
}

/// <summary>
/// 一次右键按下的弹出候选状态机（只由钩子线程读写，不加锁）。
/// 按住右键移动只在长按阈值（<c>DeadlineTick</c>）之前生效；到阈值后移动方式立即失效，
/// 之后按原长按开关规则：长按开着 -> 到点触发一次；长按关着 -> 不触发，抬起还原原生右键。
/// 移动与阈值计时由钩子线程串行推进，因此状态用传入的单调 tick 判断边界，不依赖计时器准时到达。
/// </summary>
internal struct RightPopupState
{
    /// <summary>down 已吞、尚未触发 / 尚未抬起：处于候选状态。</summary>
    public bool Candidate;

    /// <summary>本次候选跟踪右键移动（右键移动方式开着）。</summary>
    public bool DragArmed;

    /// <summary>本次候选长按到点要弹面板（长按右键方式开着）。</summary>
    public bool LongPressArmed;

    /// <summary>已经由长按或移动触发：随后的右键 up 必须吞掉。</summary>
    public bool Triggered;

    /// <summary>
    /// 长按阈值已到：拖拽窗口已关闭。
    /// 长按开着时 <see cref="Triggered"/> 同时为真；长按关着时 <see cref="Candidate"/> 仍为真，
    /// 只等 up 还原一次原生右键。
    /// </summary>
    public bool ThresholdReached;

    public int DownX;
    public int DownY;
    public int DragThresholdPx;

    /// <summary>右键按下时刻与阈值截止时刻（同一个单调 tick 源）。</summary>
    public long DownTick;
    public long DeadlineTick;

    /// <summary>右键按下：总开关关或两种右键方式都关时不接管。</summary>
    public static RightDownDecision Begin(bool globalEnabled, bool longPressEnabled, bool rightDragEnabled,
        int dragThresholdPx, int longPressThresholdMs, long downTick, int x, int y, out RightPopupState state)
    {
        state = default;
        if (!PanelPopupGesture.RightGestureEnabled(globalEnabled, longPressEnabled, rightDragEnabled))
            return RightDownDecision.PassThrough;

        state.Candidate = true;
        state.DragArmed = rightDragEnabled;
        state.LongPressArmed = longPressEnabled;
        state.DownX = x;
        state.DownY = y;
        state.DragThresholdPx = PanelPopupGesture.ClampDragThresholdPx(dragThresholdPx);
        state.DownTick = downTick;
        state.DeadlineTick = downTick + PanelPopupGesture.ClampLongPressThresholdMs(longPressThresholdMs);
        return RightDownDecision.Track;
    }

    /// <summary>
    /// 鼠标移动：只在候选、移动方式开着且还在长按阈值之前时比较距离，达到阈值就提交并返回 true。
    /// 即使在阈值后计时器命令还没到，这里也按 tick 拒绝拖拽，不会在长按后又弹一次。
    /// </summary>
    public bool Move(long nowTick, int x, int y)
    {
        if (!Candidate || Triggered || !DragArmed || ThresholdReached) return false;
        if (nowTick >= DeadlineTick) return false;
        if (!PanelPopupGesture.DragThresholdReached(x - DownX, y - DownY, DragThresholdPx)) return false;
        Candidate = false;
        Triggered = true;
        return true;
    }

    /// <summary>
    /// 长按阈值到点（计时器到点后回到钩子线程串行调用）：关闭拖拽窗口。
    /// 长按方式开着时提交一次弹出并返回 true；长按方式关着时只关闭拖拽窗口并返回 false，
    /// <see cref="Candidate"/> 保留给随后的 up 还原原生右键。早于截止 tick 不生效（调用方补时）。
    /// </summary>
    public bool ThresholdElapsed(long nowTick)
    {
        if (!Candidate || Triggered || ThresholdReached) return false;
        if (nowTick < DeadlineTick) return false;
        ThresholdReached = true;
        if (!LongPressArmed) return false;
        Candidate = false;
        Triggered = true;
        return true;
    }

    /// <summary>右键抬起：已触发就吞掉；候选未触发（含长按关着过了阈值）就还原；其余原样放行。</summary>
    public RightUpDecision Up()
    {
        if (Triggered)
        {
            this = default;
            return RightUpDecision.Swallow;
        }

        if (Candidate)
        {
            this = default;
            return RightUpDecision.RestoreNative;
        }

        return RightUpDecision.PassThrough;
    }

    /// <summary>清理残留状态（进入让路 / 遮罩 / 新一次右键按下前兜底）。</summary>
    public void Clear() => this = default;
}
