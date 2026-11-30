namespace LTools.Core.Actions;

/// <summary>
/// 「等它出现 / 等它消失」这件小事的唯一判定，命中类与等待类动作单元共用。
/// </summary>
/// <remarks>
/// <para>
/// 两类单元的输出都保留「此刻在不在」的原义（<c>found</c>），另加一个 <c>done</c> 回答
/// 「等没等到你要的状态」：等出现时两者相同，等消失时正好相反——超时那一刻它还老大一个在屏幕上，
/// <c>found = true</c> 但 <c>done = false</c>，看日志一眼就能分清是「等到了」还是「没等到」。
/// </para>
/// <para>
/// 别在单元里写 <c>gone ? !found : found</c>：这句话出现的次数会越来越多，各处一旦分叉，
/// 「等消失」在某个单元上就会变成反的。
/// </para>
/// </remarks>
public static class WaitMode
{
    /// <summary>这一步此刻的结果算不算「等到了」。</summary>
    public static bool Satisfied(bool present, bool gone) => gone ? !present : present;

    /// <summary>
    /// 「找全部 / 找多处」那一类循环的达成条件：等出现要凑够 <paramref name="minCount"/> 个，
    /// 等消失要一个都没有。
    /// </summary>
    public static bool Reached(int count, bool gone, int minCount) =>
        gone ? count == 0 : count >= minCount;

    /// <summary>文案里的那一半：「等它出现」/「等它消失」。</summary>
    public static string Describe(bool gone) => gone ? "消失" : "出现";
}
