using System;
using System.Collections.Generic;
using System.Linq;
using LTools.Config;
using LTools.Features;
using LTools.Native;

namespace LTools.Core;

/// <summary>一条可命中的绑定：预设组 + 绑定 + 解析后的组合键。</summary>
internal sealed record HotkeyEntry(HotkeyGroup Group, HotkeyBinding Binding, HotkeyChord Chord);

/// <summary>
/// 运行期热键表：启动 / 保存后从 <see cref="HotkeyFile"/> 重建，钩子回调只做数组遍历与字符串比较。
/// </summary>
/// <remarks>
/// <para>
/// 顺序 = 「组顺序 → 组内顺序」，同一条快捷键出现在多个启用组里时取第一条（保存时界面会标红）。
/// </para>
/// <para>
/// 修饰键是**精确匹配**：<c>ctrl+f2</c> 不会被 <c>ctrl+shift+f2</c> 命中，反之亦然。
/// 带 <c>capslock</c> 前缀的绑定要求「CapsLock 键功能」开着（否则它是原生大小写键）。
/// </para>
/// </remarks>
internal static class HotkeyRegistry
{
    // 阶段 2：Load / Rebuild 由主 UI 线程写，TryFire / KeyUp 由钩子线程读。
    // 两份引用都用 Volatile 保证「换表」对钩子线程立即可见；引用赋值本身是原子的，
    // 钩子里的 foreach 拿的是循环开始时的快照，换表不会打断当前这次匹配。
    private static HotkeyFile _file = new();
    private static HotkeyEntry[] _entries = Array.Empty<HotkeyEntry>();
    private static int _revision;
    private static volatile bool _suspended;

    /// <summary>
    /// 「暂停全局快捷键」总开关（照上游 <c>setGlobalShortcutsEnabled</c>）：暂停后除
    /// <see cref="GateReference"/> 自己以外都不触发。进程内状态，不落盘。
    /// </summary>
    private static volatile bool _enabled = true;

    /// <summary>这个引用就是「暂停 / 恢复全局快捷键」，暂停时它仍要能按。</summary>
    private const string GateReference = "ltools.hotkeysToggle";

    /// <summary>
    /// 本次按下已经触发过的键：配对 keyup 清（<see cref="KeyUp"/>）；
    /// 自动重复只允许 <see cref="HotkeyChord.RepeatsWhileHeld"/> 的和弦继续触发，其余仍只响一次。
    /// </summary>
    /// <remarks>UI 线程的 Rebuild / ClearLatches 会碰它，钩子线程也会碰，全部走 <see cref="FiredGate"/>。</remarks>
    private static readonly HashSet<ushort> Fired = new();
    private static readonly object FiredGate = new();

    /// <summary>
    /// 每次 <see cref="Load(LTools.Config.HotkeyFile)"/> 自增。界面（<c>HotkeysView</c>）用它做
    /// 「运行期热键表换没换」的廉价判定，避免每次切到「快捷键」页都整表重建拖住 UI 线程。
    /// 读的是纯 int，钩子路径不增加任何开销。
    /// </summary>
    public static int Revision => System.Threading.Volatile.Read(ref _revision);

    /// <summary>当前生效的配置（界面直接改它再 <see cref="Rebuild"/>）。</summary>
    public static HotkeyFile File => System.Threading.Volatile.Read(ref _file);

    /// <summary>热键录入期间为 true：钩子跳过匹配，否则刚录的组合键会立刻触发动作。</summary>
    public static bool Suspended { get => _suspended; set => _suspended = value; }

    /// <summary>
    /// 全局快捷键总开关（「暂停全局快捷键」功能翻它）。关掉时只有那条暂停 / 恢复自己的绑定还能按。
    /// </summary>
    public static bool GlobalEnabled { get => _enabled; set => _enabled = value; }

    /// <summary>可命中的绑定（按优先级排序）。</summary>
    public static IReadOnlyList<HotkeyEntry> Entries => System.Threading.Volatile.Read(ref _entries);

    public static void Load(AppConfig cfg) => Load(cfg.Hotkeys ?? new HotkeyFile());

    public static void Load(HotkeyFile file)
    {
        System.Threading.Interlocked.Increment(ref _revision);
        var f = file ?? new HotkeyFile();
        f.Normalize();
        System.Threading.Volatile.Write(ref _file, f);
        Rebuild();
    }

    /// <summary>按当前 <see cref="File"/> 重建匹配表（保存配置后调用）。</summary>
    public static void Rebuild()
    {
        var current = File;
        var list = new List<HotkeyEntry>();
        foreach (var group in current.Groups)
        {
            if (!group.Enabled) continue;
            foreach (var binding in group.Bindings)
            {
                if (!binding.Enabled) continue;
                if (binding.ActionId.Length == 0) continue;
                if (!HotkeyChord.TryParse(binding.Chord, out var chord, out _)) continue;
                list.Add(new HotkeyEntry(group, binding, chord));
            }
        }
        System.Threading.Volatile.Write(ref _entries, list.ToArray());
        lock (FiredGate) Fired.Clear();
    }

    /// <summary>
    /// 键盘钩子入口（keydown）：命中且名单放行时返回对应动作 Id；否则 null。
    /// **不吞键**由调用方决定——名单挡掉时要把按键正常交给下游程序。
    /// </summary>
    public static string? TryFire(ushort vk) => TryFireCore(vk, repeat: false);

    /// <summary>
    /// 同一次按下的系统自动重复 keydown（由键盘钩子按按键所有权表判定）：只有按下锁存还在、
    /// 且和弦支持 <see cref="HotkeyChord.RepeatsWhileHeld"/> 时继续返回同一绑定动作。
    /// </summary>
    public static string? TryFireRepeat(ushort vk) => TryFireCore(vk, repeat: true);

    private static string? TryFireCore(ushort vk, bool repeat)
    {
        lock (FiredGate)
        {
            if (repeat)
            {
                // 自动重复必须建立在「这次按下已经触发过且还没松开」上：松开（KeyUp 已清锁存）后不再触发。
                if (!Fired.Contains(vk)) return null;
            }
            else if (Fired.Contains(vk))
            {
                // 物理键已经抬起 = 上一次按下的锁存没被清（keyup 被别的分支提前吞掉 / 没送到钩子）。
                // 就地自愈，否则这条单键会一直「隔一次才触发」；还按着又不标重复 = 同一次按下不再分发。
                if (!KeyState.IsDown(vk)) Fired.Remove(vk);
                else return null;
            }
        }

        var entries = Entries;
        if (entries.Count == 0) return null;
        var current = File;
        bool enabled = _enabled;
        var app = ForegroundAppCache.Current;

        foreach (var entry in entries)
        {
            if (entry.Chord.Vk != vk) continue;
            if (!enabled && entry.Binding.ActionId != GateReference) continue;
            if (!ModifiersMatch(entry.Chord)) continue;

            // 生效范围：绑定自己设了就按绑定，否则按组（优先级 绑定 > 组 > 全局默认）。
            // 见 AppFilterMatch.Allows 的重载。
            if (!AppFilterMatch.Allows(entry.Group, entry.Binding, current, app)) return null;

            // 自动重复只让 CapsLock + 非修饰主键继续触发同一绑定；裸单键 / 其它组合仍只响一次。
            if (repeat && !entry.Chord.RepeatsWhileHeld) return null;

            lock (FiredGate) Fired.Add(vk);
            return entry.Binding.ActionId;
        }
        return null;
    }

    /// <summary>
    /// 只匹配「绑到某个引用」的快捷键（全屏画布开着时用：整体挂起，但「打开 / 切换全屏画布」
    /// 这一条仍要能按，再按一次 = 切点击穿透）。命中时同样记锁存，按住不放不会连发。
    /// </summary>
    public static bool TryFireOnly(ushort vk, string actionId)
    {
        if (!_enabled) return false;

        lock (FiredGate)
        {
            if (Fired.Contains(vk))
            {
                if (!KeyState.IsDown(vk)) Fired.Remove(vk);
                else return false;
            }
        }

        var entries = Entries;
        if (entries.Count == 0) return false;
        var current = File;
        var app = ForegroundAppCache.Current;

        foreach (var entry in entries)
        {
            if (entry.Chord.Vk != vk) continue;
            if (!string.Equals(entry.Binding.ActionId, actionId, StringComparison.Ordinal)) continue;
            if (!ModifiersMatch(entry.Chord)) continue;
            if (!AppFilterMatch.Allows(entry.Group, entry.Binding, current, app)) return false;

            lock (FiredGate) Fired.Add(vk);
            return true;
        }
        return false;
    }

    /// <summary>按键抬起：清掉本次按下的锁存；下一次按下才能再触发，其后的自动重复也不再触发。</summary>
    public static void KeyUp(ushort vk)
    {
        lock (FiredGate) { if (Fired.Count > 0) Fired.Remove(vk); }
    }

    /// <summary>窗口切换 / 停止动作时清空锁存（防止 keyup 被别的窗口吃掉后卡住）。</summary>
    public static void ClearLatches() { lock (FiredGate) Fired.Clear(); }

    /// <summary>修饰键是否与这条组合键**完全一致**（多按一个 Ctrl 就不算命中）。</summary>
    private static bool ModifiersMatch(HotkeyChord chord)
        => chord.ModifiersMatch(KeyState.Modifiers(), AppState.CapsLockIsDown && AppState.CapsLockModifier);



    /// <summary>
    /// 同一条快捷键在「已启用的组」里出现多次 → 返回这些绑定 Id。
    /// 界面用来标红并提示「生效范围重叠时只会触发排在前面的那条」。
    /// 这里不判两份范围到底会不会重叠（通配符没法精确算），宁可保守多报一条。
    /// </summary>
    public static HashSet<string> FindConflicts() => FindConflicts(File);

    /// <summary>同一条快捷键在「已启用的组」里出现多次 → 返回这些绑定 Id（界面标红用）。</summary>
    public static HashSet<string> FindConflicts(HotkeyFile file)
    {
        var conflicts = new HashSet<string>(StringComparer.Ordinal);
        var seen = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var group in file.Groups)
        {
            if (!group.Enabled) continue;
            foreach (var binding in group.Bindings)
            {
                if (!binding.Enabled || binding.Chord.Length == 0) continue;
                if (seen.TryGetValue(binding.Chord, out string? first))
                {
                    conflicts.Add(binding.Id);
                    conflicts.Add(first);
                }
                else seen[binding.Chord] = binding.Id;
            }
        }
        return conflicts;
    }
}
