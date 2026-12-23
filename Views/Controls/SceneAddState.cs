namespace LTools.Views.Controls;

/// <summary>
/// 场景标签条最右「＋」的纯逻辑：显示条件（hover / 键盘焦点 / 触摸暂留 / 拖动中隐藏）
/// 与点击去抖。抽出来便于 <c>--selftest</c> 直接断言，不碰窗口。
/// </summary>
internal sealed class SceneAddState
{
    /// <summary>新建场景点击去抖（毫秒）：连点 / 双击只建一个。</summary>
    public const int DebounceMs = 250;

    /// <summary>悬停 / 焦点淡入淡出时长（毫秒）。</summary>
    public const int FadeMs = 120;

    /// <summary>触摸没有 hover：点一下标签条后让「＋」保留可点的时长（毫秒）。</summary>
    public const int TouchLatchMs = 3000;

    private long _lastCreateMs = long.MinValue / 2;

    /// <summary>现在能不能响应一次新建；成功时记下时间，<see cref="DebounceMs"/> 内再点返回 false。</summary>
    public bool TryCreate(long nowMs)
    {
        if (nowMs - _lastCreateMs < DebounceMs) return false;
        _lastCreateMs = nowMs;
        return true;
    }

    /// <summary>重置去抖（重建 / 重新进入页面时用）。</summary>
    public void Reset() => _lastCreateMs = long.MinValue / 2;

    /// <summary>触摸暂留是否仍有效。</summary>
    public static bool IsTouchLatched(long touchShownAtMs, long nowMs) =>
        touchShownAtMs > 0 && nowMs - touchShownAtMs < TouchLatchMs;

    /// <summary>
    /// 「＋」此刻该不该显示：拖动磁贴中一律隐藏；否则 hover、键盘焦点、触摸暂留任一成立就显示。
    /// </summary>
    public static bool ShouldShow(bool hovered, bool focusWithin, bool touchLatched, bool dragging) =>
        !dragging && (hovered || focusWithin || touchLatched);
}
