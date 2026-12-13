using System;
using System.Linq;
using LTools.Config;
using LTools.Core;
using LTools.Native;

namespace LTools.Features;

/// <summary>
/// 宏录制的运行时设置（从 <see cref="AppConfig.Macros"/> 载入，供钩子回调只读访问）。
/// 钩子路径上不做文件 IO：热键 VK / 采样参数都在启动或保存设置时预解析到静态字段。
/// </summary>
internal static class MacroSettings
{
    /// <summary>恢复默认时使用的录制热键（CapsLock 前缀只在键盘钩子里匹配）。</summary>
    public const string DefaultRecordHotkey = "capslock+f2";

    /// <summary>恢复默认时使用的「停止普通动作 / 宏回放」热键。</summary>
    public const string DefaultPlaybackStopHotkey = "capslock+f3";

    /// <summary>恢复默认时使用的「停止常驻动作」热键。</summary>
    public const string DefaultResidentStopHotkey = "capslock+f4";

    // —— 阶段 2：钩子专用线程热路径会读的字段一律 volatile ——
    // Load() 由 UI / 后台线程整体写一次，钩子回调（HandleHotkey / ObserveMouse / Add /
    // HandleStopHotkey）每次输入都读；引用类型的数组整体替换、内容不再改，volatile 即可保证可见性。
    // 只在「设置页改设置 → 下次操作」才变的 string / double / 倒计时 / 循环数保持自动属性
    //（double 不能标 volatile，且这些都不在钩子热路径上）。
    private static volatile bool _enabled = true;
    public static bool Enabled => _enabled;

    private static volatile bool _keepHotkeysWhileRecording;
    /// <summary>录制时是否保留 LTools 键盘快捷键（默认 false = 透明录制）。</summary>
    public static bool KeepHotkeysWhileRecording => _keepHotkeysWhileRecording;

    private static volatile int _mouseSampleMs = 8;
    /// <summary>鼠标移动最小采样间隔（ms）。0 = 不按时间抽稀。</summary>
    public static int MouseSampleMs => _mouseSampleMs;

    private static volatile int _mouseSamplePx = 1;
    /// <summary>鼠标移动最小位移（px）。0 = 不按距离抽稀。</summary>
    public static int MouseSamplePx => _mouseSamplePx;

    private static volatile int _maxEvents = 200_000;
    /// <summary>单个宏最大事件数，达到后自动停止录制。</summary>
    public static int MaxEvents => _maxEvents;

    private static volatile ushort _recordHotkeyVk;
    public static ushort RecordHotkeyVk => _recordHotkeyVk;
    private static volatile ushort[] _recordHotkeyModifiers = Array.Empty<ushort>();
    public static ushort[] RecordHotkeyModifiers => _recordHotkeyModifiers;
    private static volatile bool _recordHotkeyCapsLock;
    public static bool RecordHotkeyCapsLock => _recordHotkeyCapsLock;

    private static volatile ushort _playbackStopVk;
    public static ushort PlaybackStopVk => _playbackStopVk;
    private static volatile ushort[] _playbackStopModifiers = Array.Empty<ushort>();
    public static ushort[] PlaybackStopModifiers => _playbackStopModifiers;
    private static volatile bool _playbackStopCapsLock;
    public static bool PlaybackStopCapsLock => _playbackStopCapsLock;

    private static volatile ushort _residentStopVk;
    public static ushort ResidentStopVk => _residentStopVk;
    private static volatile ushort[] _residentStopModifiers = Array.Empty<ushort>();
    public static ushort[] ResidentStopModifiers => _residentStopModifiers;
    private static volatile bool _residentStopCapsLock;
    public static bool ResidentStopCapsLock => _residentStopCapsLock;

    /// <summary>停止录制热键（录制期间临时注册，开始录制用面板按钮 / 托盘）。</summary>
    public static string RecordHotkey { get; private set; } = DefaultRecordHotkey;

    /// <summary>停止普通动作 / 宏回放的热键。</summary>
    public static string PlaybackStopHotkey { get; private set; } = DefaultPlaybackStopHotkey;

    /// <summary>停止常驻动作的热键。</summary>
    public static string ResidentStopHotkey { get; private set; } = DefaultResidentStopHotkey;

    /// <summary>回放前倒计时的全局默认值（ms，0 = 立即回放；录制时写进新步骤）。</summary>
    public static int PlaybackCountdownMs { get; private set; }

    /// <summary>默认回放速度倍率（录制时写进新步骤）。double 不能标 volatile，且只在回放后台线程读。</summary>
    public static double DefaultSpeed { get; private set; } = 1.0;

    /// <summary>默认回放循环次数（录制时写进新步骤，1–99）。</summary>
    public static int PlayLoops { get; private set; } = 1;

    private static volatile int _playbackContent;   // MacroPlaybackContent（volatile 字段不能是枚举，按 int 存）
    /// <summary>回放内容的全局默认值（录制时写进新步骤）。</summary>
    public static MacroPlaybackContent PlaybackContent => (MacroPlaybackContent)_playbackContent;

    public static string RecordHotkeyDisplay => FormatHotkey(RecordHotkey);

    public static string PlaybackStopHotkeyDisplay => FormatHotkey(PlaybackStopHotkey);

    public static string ResidentStopHotkeyDisplay => FormatHotkey(ResidentStopHotkey);

    /// <summary>从配置载入并预解析热键。配置非法时回退默认值并写崩溃日志。</summary>
    public static void Load(AppConfig cfg)
    {
        var m = cfg.Macros ?? new MacroConfig();
        _enabled = m.Enabled;
        _keepHotkeysWhileRecording = m.KeepHotkeysWhileRecording;
        RecordHotkey = NormalizeHotkey(string.IsNullOrWhiteSpace(m.RecordHotkey) ? DefaultRecordHotkey : m.RecordHotkey);
        PlaybackStopHotkey = NormalizeHotkey(string.IsNullOrWhiteSpace(m.PlaybackStopHotkey) ? DefaultPlaybackStopHotkey : m.PlaybackStopHotkey);
        ResidentStopHotkey = NormalizeHotkey(string.IsNullOrWhiteSpace(m.ResidentStopHotkey) ? DefaultResidentStopHotkey : m.ResidentStopHotkey);

        PlaybackCountdownMs = Math.Clamp(m.CountdownMs, 0, 10_000);
        _mouseSampleMs = Math.Clamp(m.MouseSampleMs, 0, 100);
        _mouseSamplePx = Math.Clamp(m.MouseSamplePx, 0, 20);
        _maxEvents = Math.Clamp(m.MaxEvents, 1_000, 2_000_000);
        DefaultSpeed = Math.Clamp(m.DefaultSpeed, 0.1, 5.0);
        PlayLoops = Math.Clamp(m.Loops, 1, 99);
        _playbackContent = (int)MacroPlaybackContents.Parse(m.PlaybackContent);

        HotkeyChord record = ParseOrFallback(RecordHotkey, DefaultRecordHotkey, "MacroSettings.RecordHotkey");
        RecordHotkey = record.ToText();
        _recordHotkeyVk = record.Vk;
        _recordHotkeyModifiers = record.Modifiers;
        _recordHotkeyCapsLock = record.CapsLock;

        HotkeyChord stop = ParseOrFallback(PlaybackStopHotkey, DefaultPlaybackStopHotkey, "MacroSettings.PlaybackStopHotkey");
        PlaybackStopHotkey = stop.ToText();
        _playbackStopVk = stop.Vk;
        _playbackStopModifiers = stop.Modifiers;
        _playbackStopCapsLock = stop.CapsLock;

        HotkeyChord resident = ParseOrFallback(ResidentStopHotkey, DefaultResidentStopHotkey, "MacroSettings.ResidentStopHotkey");
        ResidentStopHotkey = resident.ToText();
        _residentStopVk = resident.Vk;
        _residentStopModifiers = resident.Modifiers;
        _residentStopCapsLock = resident.CapsLock;
    }

    /// <summary>
    /// 一次性把旧默认（<c>ctrl+f2</c> / <c>ctrl+f3</c>）迁移到 CapsLock 组合。
    /// 只动仍等于旧默认（或为空）的值；用户自定义过的热键保持不动。写 <c>configs/macros.json</c>。
    /// </summary>
    /// <returns>是否真的写过配置（调用方据此决定要不要重读）。</returns>
    public static bool MigrateLegacyDefaults(string configPath)
    {
        bool changed = false;
        try
        {
            MacroFileStore.Modify(configPath, file =>
            {
                if (file.Macros == null) file.Macros = new MacroConfig();
                MacroConfig m = file.Macros;
                if (m.HotkeyDefaultsVersion >= 1) return;

                if (IsLegacyDefault(m.RecordHotkey, "ctrl+f2")) m.RecordHotkey = DefaultRecordHotkey;
                if (IsLegacyDefault(m.PlaybackStopHotkey, "ctrl+f3")) m.PlaybackStopHotkey = DefaultPlaybackStopHotkey;
                if (string.IsNullOrWhiteSpace(m.ResidentStopHotkey)) m.ResidentStopHotkey = DefaultResidentStopHotkey;
                m.HotkeyDefaultsVersion = 1;
                changed = true;
            });
        }
        catch (Exception ex)
        {
            // 迁移失败不影响启动：运行期仍按旧值加载。
            CrashLog.Write("MacroSettings.MigrateLegacyDefaults", ex);
            return false;
        }
        return changed;
    }

    /// <summary>这份配置是否需要跑一次旧默认迁移（配置读坏时不要写盘）。</summary>
    public static bool NeedsLegacyDefaultMigration(MacroConfig? macros)
        => (macros ?? new MacroConfig()).HotkeyDefaultsVersion < 1;

    private static bool IsLegacyDefault(string? value, string legacy)
    {
        string normalized = NormalizeHotkey(value ?? "");
        return normalized.Length == 0 || string.Equals(normalized, legacy, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 只写 <c>configs/macros.json</c> 的全局设置，然后立刻重载运行期缓存（钩子下一次按键就是新值）。
    /// 「键鼠回放 → 设置」与「热键 → 录制与停止热键」共用这一份写入口，别再各写一遍。
    /// </summary>
    public static void SaveAndReload(Action<MacroConfig> change)
    {
        // 写与读用同一个锚点（ConfigStore.ConfigPath）：配置换了目录 / 冒烟临时改路径时
        // 不会出现「写进默认数据根、读的还是原来那份」。
        MacroFileStore.Modify(ConfigStore.ConfigPath, file => change(file.Macros));
        Load(ConfigStore.LoadConfig());
    }

    /// <summary>
    /// 解析热键字符串（形如 <c>capslock+f2</c> / <c>ctrl+f3</c> / <c>f2</c>）：
    /// 末段为主键，前面是 CapsLock 前缀与修饰键。复用快捷键页的 <see cref="HotkeyChord"/> 解析器。
    /// </summary>
    /// <remarks>
    /// 单键也允许（<c>f2</c>、<c>a</c> 都行）：宏的录制 / 停止热键与快捷键页同一套规则，
    /// 但单键命中会吞掉那个按键，界面上要提示一次风险（见 <c>HotkeyEditDialog</c>）。
    /// </remarks>
    public static bool TryParseHotkey(string text, out ushort vk, out ushort[] modifiers, out string error)
        => TryParseHotkey(text, out vk, out modifiers, out _, out error);

    /// <inheritdoc cref="TryParseHotkey(string, out ushort, out ushort[], out string)"/>
    public static bool TryParseHotkey(string text, out ushort vk, out ushort[] modifiers,
        out bool capsLock, out string error)
    {
        vk = 0;
        modifiers = Array.Empty<ushort>();
        capsLock = false;
        error = "";

        if (!HotkeyChord.TryParse(text, out HotkeyChord chord, out error)) return false;
        vk = chord.Vk;
        modifiers = chord.Modifiers;
        capsLock = chord.CapsLock;
        return true;
    }

    /// <summary>解析失败时回退默认值并写崩溃日志。</summary>
    private static HotkeyChord ParseOrFallback(string text, string fallback, string logName)
    {
        if (HotkeyChord.TryParse(text, out HotkeyChord chord, out string error))
            return chord;

        CrashLog.Write(logName, new ArgumentException(error));
        if (HotkeyChord.TryParse(fallback, out chord, out _))
            return chord;

        return new HotkeyChord(0x71, Array.Empty<ushort>(), true);   // CapsLock+F2
    }

    /// <summary>把配置里的热键字符串格式化为显示文本：<c>capslock+f2</c> → <c>CapsLock+F2</c>。</summary>
    public static string FormatHotkey(string text)
        => HotkeyChord.Format(text);

    /// <summary>
    /// 把热键收拢成配置用的 canonical 形式（小写、无空格）：<c>CapsLock+F2</c> → <c>capslock+f2</c>。
    /// 界面只负责显示大写，写盘一律经此转换，避免同一热键出现多种写法。
    /// </summary>
    public static string NormalizeHotkey(string text)
        => HotkeyChord.Normalize(text);

    /// <summary>
    /// 热键的 Ctrl / Shift / Alt / Win 是否与现场**完全一致**（多按一个也不算）。
    /// 无修饰键热键因此不会被 <c>Ctrl+F2</c> / <c>Shift+F2</c> 误触发，
    /// 也不会让 <c>CapsLock+F4</c> 顶替配置里的裸 <c>F4</c>。
    /// </summary>
    public static bool AreModifiersDown(ushort[] modifiers)
        => HotkeyChord.ModifiersMatch(modifiers, KeyState.Modifiers());

    /// <summary>
    /// CapsLock 前缀的匹配不能只看状态机：录制中 / 独占运行分支里的 CapsLock 可能被吞掉，
    /// 但物理键还按着。键盘钩子会写 <see cref="AppState.CapsLockPhysicallyDown"/>，
    /// 再兜一层 <c>GetAsyncKeyState</c>（程序启动前就按着、钩子还没见到 down 的情况）。
    /// </summary>
    public static bool IsCapsLockHeld()
        => AppState.CapsLockPhysicallyDown || KeyState.IsDown(Win32.VkCapital);

    /// <summary>
    /// 当前主键 + 修饰键 + CapsLock 前缀是否全部匹配（不含主键，主键由调用方先判）。
    /// CapsLock 也做**精确**匹配：<c>F4</c> 不带前缀，按住 CapsLock 时就不能命中。
    /// </summary>
    public static bool ChordModifiersDown(ushort[] modifiers, bool capsLock)
        => capsLock == IsCapsLockHeld() && AreModifiersDown(modifiers);

    /// <summary>录制热键是否命中（主键 + 修饰键 + CapsLock）。</summary>
    public static bool IsRecordChordDown(ushort vk)
        => vk == _recordHotkeyVk && ChordModifiersDown(_recordHotkeyModifiers, _recordHotkeyCapsLock);

    /// <summary>停止普通动作 / 宏回放热键是否命中。</summary>
    public static bool IsPlaybackStopChordDown(ushort vk)
        => vk == _playbackStopVk && ChordModifiersDown(_playbackStopModifiers, _playbackStopCapsLock);

    /// <summary>停止常驻动作热键是否命中。</summary>
    public static bool IsResidentStopChordDown(ushort vk)
        => vk == _residentStopVk && ChordModifiersDown(_residentStopModifiers, _residentStopCapsLock);
}
