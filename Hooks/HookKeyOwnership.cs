using System.Collections.Generic;

namespace LTools.Hooks;

/// <summary>CapsLock 当前这次按下归谁管：抬起时必须回到同一个所有者，不能跨模式丢配对。</summary>
internal enum CapsLockKeyOwner
{
    /// <summary>没有登记（按下发生在钩子之外，或透传给系统）。</summary>
    None,

    /// <summary>归 <c>CapsLockStateMachine</c>，且按下被吞了：抬起也要喂给状态机收尾，并且必定吞掉。</summary>
    StateMachineSwallowed,

    /// <summary>归 <c>CapsLockStateMachine</c>，且按下已透传给系统（原生大小写模式）：抬起照常由状态机放行。</summary>
    StateMachinePassed,

    /// <summary>归透明宏录制：按下被吞且不录入宏，抬起同样吞掉（录制停止后才松开也一样）。</summary>
    Recorder,

    /// <summary>钩子直接屏蔽（如独占动作运行）：按下 / 抬起成对吞掉，不碰状态机。</summary>
    Suppressed,
}

/// <summary>
/// 键盘钩子的统一按键所有权表（只在 HookDispatcher 线程读写）。
/// </summary>
/// <remarks>
/// <para>
/// 低级钩子必须在模式切换（开始 / 停止录制、停止热键触发、快捷键触发、独占运行）时不丢配对：
/// 任何被吞掉的 keydown 都要有配对的 keyup 被吞掉，且自动重复的 keydown 也要继续吞。
/// 这里统一记账，各功能模块只报告「这次 keydown 我吞了」，不再各自维护 <c>_recordHotkeyDown</c>
/// / <c>_swallowedXxx</c> 之类的锁存状态。
/// </para>
/// <para>
/// 例外是**热键命中的键**：配对 keyup 同样必吞，但系统自动重复的 keydown 要交回热键分发
/// （由 <see cref="HotkeyChord.RepeatsWhileHeld"/> 决定 CapsLock + 非修饰主键可连续触发，其余仍只响一次），
/// 所以单独记在 <c>_hotkeyOwned</c>，不放进「重复也吞」的 <c>_swallowed</c>。
/// </para>
/// <para>
/// CapsLock 特殊：它还有逻辑状态（<c>CapsLockIsDown</c>），所以 keydown 要登记所有者，keyup 按
/// 所有者回送；其余键只需要记住「按下曾被吞 / 归热键」直到抬起。
/// </para>
/// </remarks>
internal sealed class HookKeyOwnership
{
    private readonly HashSet<int> _swallowed = new();
    private readonly HashSet<int> _hotkeyOwned = new();
    private CapsLockKeyOwner _capsOwner = CapsLockKeyOwner.None;

    /// <summary>CapsLock 这次按下的所有者（只用于诊断 / 自测）。</summary>
    public CapsLockKeyOwner CapsOwner => _capsOwner;

    /// <summary>这个键按下时已被吞掉、抬起还没到：自动重复的 keydown 继续吞。</summary>
    public bool IsSwallowed(ushort vk) => _swallowed.Contains((int)vk);

    /// <summary>这个键按下时命中了热键、抬起还没到：自动重复的 keydown 交回热键分发，不在这里吞。</summary>
    public bool IsHotkeyOwned(ushort vk) => _hotkeyOwned.Contains((int)vk);

    /// <summary>记一笔「这个键的 keydown 被吞了」：自动重复继续吞，姿态保持到配对 keyup。</summary>
    public void SwallowDown(ushort vk)
    {
        int key = vk;
        _hotkeyOwned.Remove(key);   // 同一颗键改归「整段吞掉」，后续重复也不再触发
        _swallowed.Add(key);
    }

    /// <summary>记一笔「这个键命中热键」：配对 keyup 必吞，自动重复放回热键分发。</summary>
    public void OwnHotkey(ushort vk)
    {
        int key = vk;
        if (_swallowed.Contains(key)) return;   // 已经整段吞掉的键不改账
        _hotkeyOwned.Add(key);
    }

    /// <summary>若这个键的 keydown 曾被吞 / 归热键，吞掉这次 keyup 并清账。</summary>
    public bool ConsumeSwallowedUp(ushort vk)
    {
        int key = vk;
        bool owned = _swallowed.Remove(key);
        owned |= _hotkeyOwned.Remove(key);
        return owned;
    }

    /// <summary>登记 CapsLock 这次按下的所有者。</summary>
    public void ClaimCapsLock(CapsLockKeyOwner owner) => _capsOwner = owner;

    /// <summary>取出并清掉 CapsLock 抬起应回送的所有者。</summary>
    public CapsLockKeyOwner TakeCapsLockUpOwner()
    {
        CapsLockKeyOwner owner = _capsOwner;
        _capsOwner = CapsLockKeyOwner.None;
        return owner;
    }

    /// <summary>清空所有未配对的记账（钩子安装 / 卸载、自测隔离）。</summary>
    public void Clear()
    {
        _swallowed.Clear();
        _hotkeyOwned.Clear();
        _capsOwner = CapsLockKeyOwner.None;
    }

    /// <summary>当前还没等到抬起的被吞 / 归热键键数（只用于自测）。</summary>
    public int PendingSwallowedCount => _swallowed.Count + _hotkeyOwned.Count;
}
