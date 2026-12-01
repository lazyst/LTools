using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace LTools.Features;

/// <summary>录制中的事件类型。</summary>
public enum MacroEventKind : byte
{
    KeyDown,
    KeyUp,
    MouseMove,
    MouseDown,
    MouseUp,
    Wheel,
    HWheel,
}

/// <summary>回放内容：整段照放、只放键盘、或只放鼠标。</summary>
/// <remarks>
/// 过滤在回放侧（<see cref="MacroPlayer.PlayCore"/>）做，录制永远整段录：
/// 同一份数据随时能换一种放法，也不用为了「只放键盘」重录一遍。
/// </remarks>
public enum MacroPlaybackContent : byte
{
    All,
    Keyboard,
    Mouse,
}

/// <summary>
/// 「回放内容」的英文键 / 中文名 / 事件归类——唯一实现。
/// </summary>
/// <remarks>
/// 设置里存英文键（<c>configs/macros.json</c> 的 <c>PlaybackContent</c>、每个步骤的 <c>content</c>），
/// 界面与提示才用中文名。新增事件类型时只改 <see cref="Accepts"/> 一处，
/// 别在回放器里另写一套「哪些算鼠标」。
/// </remarks>
internal static class MacroPlaybackContents
{
    public const string AllId = "all";
    public const string KeyboardId = "keyboard";
    public const string MouseId = "mouse";

    /// <summary>「回放内容」下拉的全部取值（顺序即下拉顺序）。</summary>
    public static readonly string[] Keys = { AllId, KeyboardId, MouseId };

    /// <summary>下拉里每个键的中文名。</summary>
    public static readonly IReadOnlyDictionary<string, string> Labels =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [AllId] = "键盘 + 鼠标",
            [KeyboardId] = "仅键盘",
            [MouseId] = "仅鼠标",
        };

    /// <summary>解析配置值；认不出 / 空 = <see cref="MacroPlaybackContent.All"/>。</summary>
    public static MacroPlaybackContent Parse(string? id) => id?.Trim().ToLowerInvariant() switch
    {
        KeyboardId => MacroPlaybackContent.Keyboard,
        MouseId => MacroPlaybackContent.Mouse,
        _ => MacroPlaybackContent.All,
    };

    /// <summary>写回配置用的英文键。</summary>
    public static string Id(MacroPlaybackContent content) => content switch
    {
        MacroPlaybackContent.Keyboard => KeyboardId,
        MacroPlaybackContent.Mouse => MouseId,
        _ => AllId,
    };

    /// <summary>界面 / 提示里的中文名。</summary>
    public static string Label(MacroPlaybackContent content) => content switch
    {
        MacroPlaybackContent.Keyboard => "仅键盘",
        MacroPlaybackContent.Mouse => "仅鼠标",
        _ => "全部",
    };

    /// <summary>这一类事件在过滤后还要不要注入。</summary>
    public static bool Accepts(MacroPlaybackContent content, MacroEventKind kind) => content switch
    {
        MacroPlaybackContent.Keyboard => kind is MacroEventKind.KeyDown or MacroEventKind.KeyUp,
        // 鼠标一侧写成「不是按键」：以后加新的鼠标事件类型不会漏。
        MacroPlaybackContent.Mouse => kind is not (MacroEventKind.KeyDown or MacroEventKind.KeyUp),
        _ => true,
    };

    /// <summary>过滤后还剩多少条事件；0 = 这段数据里没有这一类内容。</summary>
    public static int CountAccepted(IReadOnlyList<MacroEvent>? events, MacroPlaybackContent content)
    {
        if (events == null || events.Count == 0) return 0;
        if (content == MacroPlaybackContent.All) return events.Count;

        int count = 0;
        for (int i = 0; i < events.Count; i++)
            if (Accepts(content, events[i].Kind)) count++;
        return count;
    }
}

/// <summary>
/// 录制中的单个事件。内联成紧凑文本（见 <see cref="MacroData"/>），不再单独落文件。
/// </summary>
/// <remarks>
/// 用 struct 而不是 class：录制钩子回调里每个鼠标移动都会追加一个事件，
/// 值类型 + 预分配 List 避免高频分配造成 GC 抖动。
/// </remarks>
public struct MacroEvent
{
    /// <summary>相对录制开始的时间（ms）。</summary>
    public int TimeMs { get; set; }

    /// <summary>事件类型。</summary>
    public MacroEventKind Kind { get; set; }

    /// <summary>键盘虚拟键码（仅 KeyDown / KeyUp）。</summary>
    public ushort Vk { get; set; }

    /// <summary>鼠标屏幕物理坐标 X（仅鼠标事件）。</summary>
    public int X { get; set; }

    /// <summary>鼠标屏幕物理坐标 Y（仅鼠标事件）。</summary>
    public int Y { get; set; }

    /// <summary>滚轮 delta 或鼠标键号（1=左 2=右 3=中 4=X1 5=X2）。</summary>
    public int Data { get; set; }

    /// <summary>键盘标志位（<c>LLKHF_EXTENDED</c> = 0x01）。</summary>
    public uint Flags { get; set; }
}

/// <summary>
/// 一段录制的键鼠事件：**就存在「键鼠回放」步骤的 <c>data</c> 参数里**，没有单独的文件与清单。
/// </summary>
/// <remarks>
/// <para>
/// 编码是一段紧凑文本（一行约 20 字符，约为等价 JSON 对象的一半）：
/// 第一行 <c>v1 时长 左,上,宽,高</c>，之后每行 <c>时间 类型 虚键 x y 数据 标志</c>。
/// 换成文本而不是对象数组，是为了让 <c>action.json</c> 与动作历史只多一点字符串、
/// 不必把一个几百 KB 的对象图塞进内存。
/// </para>
/// <para>
/// 复制动作 / 复制步骤就是复制这段文本，删动作就是删掉它——不再有引用的 Id、孤儿文件与回收。
/// </para>
/// </remarks>
public sealed class MacroData
{
    /// <summary>当前编码版本（第一行以 <c>v1 </c> 打头）。</summary>
    public const int CurrentVersion = 1;

    /// <summary>超过这么多字符（约 10 万事件）就提醒：动作文件与历史版本都会很大。</summary>
    public const int TooLargeChars = 2_000_000;

    /// <summary>录制时长（ms）。</summary>
    public int DurationMs { get; init; }

    /// <summary>录制时虚拟桌面的左 / 上 / 宽 / 高（换分辨率回放时按比例缩放松鼠标坐标）。</summary>
    public int DesktopLeft { get; init; }
    public int DesktopTop { get; init; }
    public int DesktopWidth { get; init; }
    public int DesktopHeight { get; init; }

    /// <summary>事件序列（按时间升序）。</summary>
    public List<MacroEvent> Events { get; init; } = new();

    /// <summary>没有事件。</summary>
    public bool IsEmpty => Events.Count == 0;

    /// <summary>「12.3 秒」。</summary>
    public string DurationText => DurationMs < 1000
        ? DurationMs.ToString(CultureInfo.InvariantCulture) + " ms"
        : (DurationMs / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + " 秒";

    /// <summary>「12.3 秒 · 428 事件」。</summary>
    public string Summary => $"{DurationText} · {Events.Count} 事件";

    /// <summary>编码成步骤参数里那段文本。</summary>
    public string Serialize()
    {
        var sb = new StringBuilder(Events.Count * 20 + 48);
        sb.Append("v1 ").Append(DurationMs).Append(' ')
            .Append(DesktopLeft).Append(',').Append(DesktopTop).Append(',')
            .Append(DesktopWidth).Append(',').Append(DesktopHeight).Append('\n');

        for (int i = 0; i < Events.Count; i++)
        {
            MacroEvent e = Events[i];
            sb.Append(e.TimeMs).Append(' ')
                .Append((int)e.Kind).Append(' ')
                .Append(e.Vk).Append(' ')
                .Append(e.X).Append(' ')
                .Append(e.Y).Append(' ')
                .Append(e.Data).Append(' ')
                .Append(e.Flags).Append('\n');
        }

        return sb.ToString();
    }

    /// <summary>解码；空 / 格式认不出返回 null（残缺的行跳过，能放多少放多少）。</summary>
    public static MacroData? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        ReadOnlySpan<char> span = text.AsSpan();
        var events = new List<MacroEvent>(Math.Clamp(span.Length / 16, 16, 4096));
        int duration = 0, left = 0, top = 0, width = 0, height = 0;
        bool header = false;
        int start = 0;

        while (start < span.Length)
        {
            int newline = span[start..].IndexOf('\n');
            ReadOnlySpan<char> line = newline < 0 ? span[start..] : span.Slice(start, newline);
            start = newline < 0 ? span.Length : start + newline + 1;

            if (line.Length > 0 && line[^1] == '\r') line = line[..^1];
            if (line.IsEmpty) continue;

            if (!header)
            {
                if (!line.StartsWith("v1 ")) return null;
                ReadOnlySpan<char> rest = line[3..];
                if (!ReadInt(ref rest, ' ', out duration)) return null;
                if (!ReadInt(ref rest, ',', out left)) return null;
                if (!ReadInt(ref rest, ',', out top)) return null;
                if (!ReadInt(ref rest, ',', out width)) return null;
                if (!ReadInt(ref rest, '\0', out height)) return null;
                header = true;
                continue;
            }

            ReadOnlySpan<char> fields = line;
            if (!ReadInt(ref fields, ' ', out int time)) continue;
            if (!ReadInt(ref fields, ' ', out int kind)) continue;
            if (!ReadInt(ref fields, ' ', out int vk)) continue;
            if (!ReadInt(ref fields, ' ', out int x)) continue;
            if (!ReadInt(ref fields, ' ', out int y)) continue;
            if (!ReadInt(ref fields, ' ', out int data)) continue;
            if (!ReadInt(ref fields, '\0', out int flags)) continue;

            events.Add(new MacroEvent
            {
                TimeMs = time,
                Kind = (MacroEventKind)Math.Clamp(kind, 0, (int)MacroEventKind.HWheel),
                Vk = (ushort)Math.Clamp(vk, 0, ushort.MaxValue),
                X = x,
                Y = y,
                Data = data,
                Flags = (uint)Math.Max(0, flags),
            });
        }

        if (!header) return null;
        if (duration <= 0 && events.Count > 0) duration = events[^1].TimeMs;

        return new MacroData
        {
            DurationMs = duration,
            DesktopLeft = left,
            DesktopTop = top,
            DesktopWidth = width,
            DesktopHeight = height,
            Events = events,
        };
    }

    /// <summary>读一个十进制整数，读到 <paramref name="sep"/> 或行尾为止（不分配字符串）。</summary>
    private static bool ReadInt(ref ReadOnlySpan<char> s, char sep, out int value)
    {
        value = 0;
        while (s.Length > 0 && s[0] == ' ') s = s[1..];

        bool negative = false;
        if (s.Length > 0 && (s[0] == '-' || s[0] == '+'))
        {
            negative = s[0] == '-';
            s = s[1..];
        }

        int digits = 0;
        long acc = 0;
        while (s.Length > 0 && s[0] >= '0' && s[0] <= '9')
        {
            acc = Math.Min(acc * 10 + (s[0] - '0'), int.MaxValue);
            digits++;
            s = s[1..];
        }

        if (digits == 0) return false;
        value = (int)(negative ? -acc : acc);

        if (sep == '\0') return true;                       // 行尾：多出来的字符忽略
        if (s.Length == 0 || s[0] != sep) return false;     // 少一个分隔符 = 这一行坏了
        s = s[1..];
        return true;
    }
}

/// <summary>这次录制交给谁。</summary>
public enum MacroRecordTarget
{
    /// <summary>新建一个键鼠回放动作（热键 / 托盘 / 面板发起）。</summary>
    Action,

    /// <summary>填进编辑器里正在编辑的那一步（「录制 / 重新录制」按钮）。</summary>
    Step,
}

/// <summary>一次录制的结果。</summary>
/// <param name="Data">录到的事件与录制时的桌面尺寸。</param>
/// <param name="Target">交给谁（见 <see cref="MacroRecordTarget"/>）。</param>
/// <param name="Ticket">发起录制时给的票号：编辑器据此认领，别的窗口忽略。</param>
public sealed record MacroRecordResult(MacroData Data, MacroRecordTarget Target, string? Ticket);

/// <summary>
/// 一次回放的参数：就是「键鼠回放」步骤上的 <c>speed</c> / <c>loops</c> /
/// <c>countdownMs</c> / <c>content</c> 四个参数。
/// </summary>
/// <remarks>
/// <see cref="Loops"/> = -1 表示无限循环；<see cref="Speed"/> 是倍率（0.1–5）；
/// <see cref="GapMs"/> 是两轮之间额外等多少毫秒（0 = 紧接下一轮，按真实时间算，不受速度影响）。
/// 录制新数据时用 <see cref="FromSettings"/> 把设置页的全局默认写进步骤当初值，
/// 之后改全局设置不影响已有步骤。
/// </remarks>
public readonly record struct MacroPlayback(double Speed, int Loops, int CountdownMs,
    MacroPlaybackContent Content, int GapMs = 0)
{
    /// <summary>1× / 1 次 / 不倒计时 / 无间隔 / 全部。</summary>
    public static MacroPlayback Default => new(1, 1, 0, MacroPlaybackContent.All);

    /// <summary>设置里那套全局默认（「键鼠回放 → 设置」，录制时写进新步骤）。</summary>
    public static MacroPlayback FromSettings() => new(
        Math.Clamp(MacroSettings.DefaultSpeed <= 0 ? 1 : MacroSettings.DefaultSpeed, 0.1, 5.0),
        Math.Clamp(MacroSettings.PlayLoops <= 0 ? 1 : MacroSettings.PlayLoops, 1, 99),
        Math.Clamp(MacroSettings.PlaybackCountdownMs, 0, 10_000),
        MacroSettings.PlaybackContent);

    /// <summary>把各字段夹到合法区间（循环 -1 = 无限，原样保留）。</summary>
    public MacroPlayback Normalized() => new(
        Math.Clamp(Speed <= 0 ? 1 : Speed, 0.1, 5.0),
        Loops == 0 ? 1 : Loops < 0 ? -1 : Math.Clamp(Loops, 1, 99),
        Math.Clamp(CountdownMs, 0, 10_000),
        Content,
        Math.Clamp(GapMs, 0, 60_000));
}
