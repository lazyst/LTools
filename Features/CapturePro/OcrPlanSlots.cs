using System;
using System.Collections.Generic;
using System.Windows;

namespace LTools.Features.CapturePro;

/// <summary>当前层某一行排版计划的签名：内容 / 译文标记 / 源图尺寸 / 译文目标框任一变化即失效。</summary>
internal readonly record struct LayoutKey(int Index, string Content, bool Translated, int Width, int Height,
    Rect TranslationRect);

/// <summary>
/// 当前层的排版计划槽（原文层 / 译文层各一份，按行索引常驻）。
/// </summary>
/// <remarks>
/// <para>
/// 容量恒等于当前层行数，<b>不参与 LRU 淘汰</b>：计划一旦算完就留在对应行，内容 / 几何变化时
/// 由每行自己的 <see cref="LayoutKey"/> 精准判失效，只重算变化行；换图 / 换层 / 关窗时整体丢弃。
/// </para>
/// <para>
/// 纯逻辑、不依赖 WPF 窗口，<c>--selftest</c> 直接断言。
/// </para>
/// </remarks>
internal sealed class OcrPlanSlots
{
    private OcrLayoutPlan?[] _plans;
    private LayoutKey[] _keys;
    private bool[] _occupied;

    public OcrPlanSlots(int count = 0)
    {
        count = Math.Max(0, count);
        _plans = new OcrLayoutPlan?[count];
        _keys = new LayoutKey[count];
        _occupied = new bool[count];
    }

    /// <summary>槽位数（= 当前层行数）。</summary>
    public int Count => _plans.Length;

    /// <summary>当前已落槽的计划数。</summary>
    public int PopulatedCount
    {
        get
        {
            int populated = 0;
            for (int i = 0; i < _occupied.Length; i++)
                if (_occupied[i] && _plans[i] != null) populated++;
            return populated;
        }
    }

    public long Hits { get; private set; }

    public long Misses { get; private set; }

    public bool TryGet(int index, in LayoutKey key, out OcrLayoutPlan? plan)
    {
        if (index >= 0 && index < _plans.Length && _occupied[index] && _plans[index] != null &&
            _keys[index].Equals(key))
        {
            Hits++;
            plan = _plans[index];
            return true;
        }

        Misses++;
        plan = null;
        return false;
    }

    /// <summary>只读预检：该行是否已存着另一把 key 的有效计划（旧后台任务结果不能覆盖新内容）。</summary>
    public bool HasConflictingKey(int index, in LayoutKey key) =>
        index >= 0 && index < _plans.Length && _occupied[index] && _plans[index] != null &&
        !_keys[index].Equals(key);

    /// <summary>把某行的计划放进槽位（只替换该行，不影响其它行）。</summary>
    public void Set(int index, in LayoutKey key, OcrLayoutPlan? plan)
    {
        if (index < 0 || index >= _plans.Length) return;
        if (plan == null)
        {
            _plans[index] = null;
            _keys[index] = default;
            _occupied[index] = false;
            return;
        }

        _plans[index] = plan;
        _keys[index] = key;
        _occupied[index] = true;
    }

    /// <summary>按 keys 找出当前层缺计划的非空行下标（按行序）。</summary>
    public IReadOnlyList<int> FindMissing(LayoutKey[] keys)
    {
        var missing = new List<int>();
        int count = Math.Min(keys.Length, _plans.Length);
        for (int i = 0; i < count; i++)
        {
            if (string.IsNullOrEmpty(keys[i].Content)) continue;
            if (TryGet(i, keys[i], out _)) continue;
            missing.Add(i);
        }

        return missing;
    }

    /// <summary>清空全部槽位与命中 / 未命中计数。</summary>
    public void Clear()
    {
        Array.Clear(_plans, 0, _plans.Length);
        Array.Clear(_keys, 0, _keys.Length);
        Array.Clear(_occupied, 0, _occupied.Length);
        Hits = 0;
        Misses = 0;
    }
}
