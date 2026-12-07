using System;
using System.Collections.Generic;
using System.Windows.Media;

namespace LTools.Views;

/// <summary>
/// 步骤行里一段文字的语气（颜色 / 字重 / 是否斜体）。与 WPF 资源分离：
/// 判定是纯数据，<c>--selftest</c> 能直接断言，颜色由 <c>StepLineText</c> 按主题取。
/// </summary>
public enum StepTone
{
    /// <summary>动作单元名：正文色 + 半粗。</summary>
    Name,

    /// <summary>流程关键字（如果 / 重复 / 并行 / 跳出循环）：颜色由行的 <see cref="FlowKind"/> 决定。</summary>
    Keyword,

    /// <summary>参数名（次数 / 区域…）：次要文字色。</summary>
    Label,

    /// <summary>文本字面量：正文色，保留引号。</summary>
    Text,

    /// <summary>数字：正文色 + 半粗。</summary>
    Number,

    /// <summary>变量引用 <c>${名}</c>：正文色 + 半粗。</summary>
    Variable,

    /// <summary>枚举选项（短按 / POST 提交…）：正文色。</summary>
    Option,

    /// <summary>文件 / 文件夹 / 图片路径：次要文字色。</summary>
    File,

    /// <summary>标识符（设置变量里的目标变量名）：正文色 + 半粗。</summary>
    Identifier,

    /// <summary>标点、分隔符、空状态：提示色。</summary>
    Muted,

    /// <summary>注释正文：次要文字色 + 斜体。</summary>
    Comment,

    /// <summary>标记行文字（结束如果 / 未命名分支…）：次要文字色。</summary>
    Marker,

    /// <summary>标记行的主语（否则 / 否则如果 / 分支）：正文色 + 半粗。</summary>
    MarkerStrong,
}

/// <summary>步骤行上的一小段文字。</summary>
/// <remarks>
/// 行内容不再是一条拼好的彩色摘要，而是带语气的片段：名称、参数名、字符串、数字、变量
/// 各有各的字重 / 灰阶。判定的唯一来源是 <see cref="StepSummary"/>，这里只传数据。
/// 颜色只留给流程块和选中 / 警告，正文保持单色。
/// </remarks>
public sealed record StepSegment(string Text, StepTone Tone);

/// <summary>流程块的语义分组：同色同结构，扫视时不用记每个单元的名字。</summary>
public enum FlowKind
{
    /// <summary>普通步骤 / 注释 / 等待 / 设置变量：没有流程色。</summary>
    none,

    /// <summary>条件：如果、条件循环。</summary>
    condition,

    /// <summary>循环：重复、遍历列表。</summary>
    loop,

    /// <summary>并行。</summary>
    parallel,

    /// <summary>流程控制：跳出循环、继续下一次、停止、结束子动作。</summary>
    control,
}

/// <summary>
/// 流程色：4 组语义色，只出现在块头关键字 / 折叠箭头 / 2px 竖条 / ├ └ 连接符。
/// </summary>
/// <remarks>
/// <para>
/// 颜色不是装饰：关键字本身就是主线索（如果 / 重复 / 并行），颜色让扫视更快，色盲也能读。
/// 同屏最多 3 种块色；不按每个单元拆色，避免又变成彩虹。
/// </para>
/// <para>
/// 色值按白底校过对比度：关键字色深、竖条是它的浅一档（不抢正文）、块头底色是 3% 左右。
/// 普通步骤 / 注释 / 等待 / 设置变量走 <see cref="FlowKind.none"/>，只有中性导轨。
/// </para>
/// </remarks>
internal static class FlowPalette
{
    public readonly record struct FlowStyle(Color Keyword, Color Rail, Color Tint);

    private static readonly Dictionary<FlowKind, FlowStyle> Styles = new()
    {
        [FlowKind.none] = new(Color.FromRgb(0x1B, 0x1F, 0x27),
            Color.FromRgb(0xD8, 0xDC, 0xE4), Colors.Transparent),
        [FlowKind.condition] = new(Color.FromRgb(0xB4, 0x53, 0x09),
            Color.FromRgb(0xE7, 0xB9, 0x8B), Color.FromRgb(0xFF, 0xFB, 0xF5)),
        [FlowKind.loop] = new(Color.FromRgb(0x0F, 0x76, 0x6E),
            Color.FromRgb(0x8F, 0xCF, 0xC4), Color.FromRgb(0xF4, 0xFC, 0xFA)),
        [FlowKind.parallel] = new(Color.FromRgb(0x6D, 0x28, 0xD9),
            Color.FromRgb(0xC4, 0xB5, 0xFD), Color.FromRgb(0xFA, 0xF8, 0xFF)),
        [FlowKind.control] = new(Color.FromRgb(0x47, 0x55, 0x69),
            Color.FromRgb(0xB8, 0xC0, 0xCC), Colors.Transparent),
    };

    private static readonly Dictionary<FlowKind, Brush> KeywordBrushes = Build(b => b.Keyword);
    private static readonly Dictionary<FlowKind, Brush> RailBrushes = Build(b => b.Rail);
    private static readonly Dictionary<FlowKind, Brush> TintBrushes = Build(b => b.Tint);

    /// <summary>动作单元键 → 流程分组；未知 / 普通单元一律 none。</summary>
    public static FlowKind KindOf(string? unitKey) => unitKey?.Trim().ToLowerInvariant() switch
    {
        "flow.if" or "flow.while" => FlowKind.condition,
        "flow.repeat" or "flow.foreach" => FlowKind.loop,
        "flow.parallel" => FlowKind.parallel,
        "flow.break" or "flow.continue" or "flow.stop" or "flow.return" => FlowKind.control,
        _ => FlowKind.none,
    };

    public static FlowStyle StyleOf(FlowKind kind) => Styles[kind];

    public static Brush KeywordBrush(FlowKind kind) => KeywordBrushes[kind];

    public static Brush RailBrush(FlowKind kind) => RailBrushes[kind];

    public static Brush TintBrush(FlowKind kind) => TintBrushes[kind];

    private static Dictionary<FlowKind, Brush> Build(Func<FlowStyle, Color> pick)
    {
        var map = new Dictionary<FlowKind, Brush>();
        foreach (var pair in Styles) map[pair.Key] = Frozen(pick(pair.Value));
        return map;
    }

    private static Brush Frozen(Color color)
    {
        if (color == Colors.Transparent) return Brushes.Transparent;
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
