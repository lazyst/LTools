using System;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Threading;

namespace LTools.Views.Controls;

/// <summary>
/// 把「铺列表 / 建行」挪到这一帧画完之后：窗口或页面先出现在屏幕上，行再落进去。
/// </summary>
/// <remarks>
/// <para>
/// 首次进入一页时，耗时几乎全在行模板上（每行几个按钮 + 文本，本机实测 5–15ms/行；
/// 一页二三十行就是两三百毫秒）。这几百毫秒如果发生在 <c>Show</c> / 切页的那一帧，
/// 用户看到的就是「打开卡了一下」。拆到 <see cref="DispatcherPriority.Background"/> 之后，
/// 打开本身是立即的（空壳），行在下一帧补上。
/// </para>
/// <para>
/// 同一个控件重复触发（构造期、Loaded、IsVisibleChanged、切页都会调）只保留最后一次：
/// 连切页 / 反复进出也只铺一遍。真正的重活仍要落在 UI 线程（WPF 数据绑定不跨线程），
/// 这里只改「什么时候做」，不改「做多少」。
/// </para>
/// </remarks>
internal static class DeferredFill
{
    private sealed class Pending
    {
        public Action? Fill;
        public bool Scheduled;
    }

    private static readonly ConditionalWeakTable<DispatcherObject, Pending> Table = new();

    /// <summary>
    /// 把 <paramref name="fill"/> 排到当前这一帧绘制完之后；排队期间再次调用只替换回调。
    /// </summary>
    public static void AfterPaint(DispatcherObject owner, Action fill)
    {
        Pending pending = Table.GetValue(owner, _ => new Pending());
        pending.Fill = fill;
        if (pending.Scheduled) return;

        pending.Scheduled = true;
        owner.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            pending.Scheduled = false;
            Action? run = pending.Fill;
            pending.Fill = null;
            run?.Invoke();
        }));
    }
}
