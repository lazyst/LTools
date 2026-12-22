using System;
using System.Collections.Generic;
using System.Windows;

namespace LTools.Views.Controls;

/// <summary>分组拖动落点：<see cref="Boundary"/> 是原列表的插入边界，<see cref="FinalIndex"/> 是拔掉源后的最终下标。</summary>
internal readonly record struct GroupDropResult(int Boundary, int FinalIndex, bool Changed);

/// <summary>
/// 面板管理的拖动几何 / 悬停状态纯计算（不碰 WPF 可视树，<c>--selftest</c> 直接断言）。
/// </summary>
internal static class PanelDragLayout
{
    /// <summary>
    /// 分组卡片纵向排列：按各卡片中线找插入边界（0..<paramref name="cards"/>.Count），
    /// 再换算成拔掉 <paramref name="fromIndex"/> 后的最终下标（0..Count-1）。
    /// </summary>
    public static GroupDropResult GroupDrop(IReadOnlyList<Rect> cards, int fromIndex, Point pointer)
    {
        if (cards.Count == 0 || fromIndex < 0 || fromIndex >= cards.Count)
            return new GroupDropResult(0, Math.Max(0, fromIndex), false);

        int boundary = cards.Count;
        for (int i = 0; i < cards.Count; i++)
        {
            if (pointer.Y < cards[i].Top + cards[i].Height / 2)
            {
                boundary = i;
                break;
            }
        }

        int final = boundary <= fromIndex ? boundary : boundary - 1;
        final = Math.Clamp(final, 0, cards.Count - 1);
        return new GroupDropResult(boundary, final, final != fromIndex);
    }
}

/// <summary>
/// 「拖动磁贴悬停左侧场景项 → 自动切换」的滞回状态：
/// 同一目标连续停留 <see cref="SwitchDelayMs"/> 才切；换目标 / 离开立即重计；切完清空避免连切。
/// </summary>
internal sealed class SceneHoverState
{
    /// <summary>悬停切换阈值（0.5–0.8 秒区间唯一取值；改这里即可）。</summary>
    public const int SwitchDelayMs = 650;

    private string? _target;
    private long _sinceMs;

    public string? Target => _target;
    public bool IsWaiting => _target != null;

    public void Reset()
    {
        _target = null;
        _sinceMs = 0;
    }

    /// <summary>还差多少毫秒到切换阈值（未等待 / 已到点返回 0）。</summary>
    public int RemainingMs(long nowMs)
    {
        if (_target == null) return 0;
        long elapsed = Math.Max(0, nowMs - _sinceMs);
        return (int)Math.Clamp(SwitchDelayMs - elapsed, 0, SwitchDelayMs);
    }

    /// <summary>返回 true 时 <paramref name="switchTo"/> 是应该切换到的场景键（调用后状态清空）。</summary>
    public bool Observe(string? targetKey, long nowMs, out string? switchTo)
    {
        switchTo = null;
        if (string.IsNullOrEmpty(targetKey))
        {
            Reset();
            return false;
        }

        if (!string.Equals(_target, targetKey, StringComparison.Ordinal))
        {
            _target = targetKey;
            _sinceMs = nowMs;
            return false;
        }

        if (nowMs - _sinceMs < SwitchDelayMs) return false;

        switchTo = targetKey;
        Reset();
        return true;
    }
}
