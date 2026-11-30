using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace LTools.Features.Guide;

/// <summary>操作指南里一步属于哪一类操作。</summary>
/// <remarks>
/// 归类规则只在 <see cref="GuideCluster"/> 一处；这里只定义「有哪些种类」与它们的中文名
/// （正文、AI 附录、结果窗共用 <see cref="GuideStepKinds"/>）。
/// </remarks>
internal enum GuideStepKind
{
    Click,
    DoubleClick,
    RightClick,
    Drag,
    Wheel,
    Typing,
    Shortcut,
}

/// <summary>一步发生时的窗口（正文 / AI 附录里写「在 Chrome 中」用）。</summary>
internal sealed class GuideWindowInfo
{
    /// <summary>进程名（<c>chrome.exe</c>）；解析失败时为空。</summary>
    [JsonPropertyName("exe")] public string Exe { get; set; } = "";

    /// <summary>窗口标题。</summary>
    [JsonPropertyName("title")] public string Title { get; set; } = "";

    /// <summary>窗口类名。</summary>
    [JsonPropertyName("class")] public string Class { get; set; } = "";
}

/// <summary>指南里的一步：一张图 + 一句（可编辑的）说明。</summary>
/// <remarks>
/// 坐标一律屏幕物理像素（与截图 / 找图 / 鼠标注入同一套）。<see cref="AtMs"/> 是相对录制开始的毫秒数。
/// </remarks>
internal sealed class GuideStep
{
    /// <summary>第几步（1 起）。删步骤后会整体重排，正文永远 1..N。</summary>
    [JsonPropertyName("index")] public int Index { get; set; }

    /// <summary>相对录制开始的时刻（ms）。</summary>
    [JsonPropertyName("atMs")] public int AtMs { get; set; }

    [JsonPropertyName("kind")] public GuideStepKind Kind { get; set; }

    [JsonPropertyName("window")] public GuideWindowInfo? Window { get; set; }

    /// <summary>点击 / 拖动的起点，滚轮 / 键盘为光标所在位置（屏幕物理像素）。</summary>
    [JsonPropertyName("x")] public int X { get; set; }
    [JsonPropertyName("y")] public int Y { get; set; }

    /// <summary>拖动的终点；其它种类为 0。</summary>
    [JsonPropertyName("toX")] public int ToX { get; set; }
    [JsonPropertyName("toY")] public int ToY { get; set; }

    /// <summary>滚轮累计格数（正 = 上 / 左）。</summary>
    [JsonPropertyName("delta")] public int Delta { get; set; }

    /// <summary>键盘输入累计字符数（只记个数，不记内容）。</summary>
    [JsonPropertyName("chars")] public int Chars { get; set; }

    /// <summary>快捷键文本（如 <c>Ctrl+S</c>）；非快捷键为空。</summary>
    [JsonPropertyName("keys")] public string Keys { get; set; } = "";

    /// <summary>用户补的说明（默认空，正文里显示在图下面）。</summary>
    [JsonPropertyName("text")] public string Text { get; set; } = "";

    /// <summary>图片相对指南目录的路径（如 <c>images/001.png</c>）；抓图失败为空。</summary>
    [JsonPropertyName("image")] public string Image { get; set; } = "";
}

/// <summary>一份操作指南。<c>guides/&lt;id&gt;/guide.json</c> 就是它的唯一真源。</summary>
/// <remarks>
/// <c>guide.md</c> / <c>guide.html</c> 是**派生物**：每次保存都按这份数据整体重写，不手工编辑。
/// </remarks>
internal sealed class GuideDto
{
    [JsonPropertyName("version")] public int Version { get; set; } = 1;

    [JsonPropertyName("id")] public string Id { get; set; } = "";

    [JsonPropertyName("title")] public string Title { get; set; } = "";

    /// <summary>创建时间（ISO 8601）。</summary>
    [JsonPropertyName("createdAt")] public string CreatedAt { get; set; } = "";

    /// <summary>录制时长（ms）。</summary>
    [JsonPropertyName("durationMs")] public int DurationMs { get; set; }

    [JsonPropertyName("steps")] public List<GuideStep> Steps { get; set; } = new();
}

/// <summary>步骤种类的中文名 / 明细文本——唯一实现。</summary>
internal static class GuideStepKinds
{
    public static string Label(GuideStepKind kind) => kind switch
    {
        GuideStepKind.DoubleClick => "双击",
        GuideStepKind.RightClick => "右键",
        GuideStepKind.Drag => "拖动",
        GuideStepKind.Wheel => "滚动",
        GuideStepKind.Typing => "输入",
        GuideStepKind.Shortcut => "快捷键",
        _ => "点击",
    };

    /// <summary>一条「这一步做了什么」的明细（AI 附录用；带坐标，正文不显示）。</summary>
    public static string Describe(GuideStep step) => step.Kind switch
    {
        GuideStepKind.Click => $"点击 ({step.X}, {step.Y})",
        GuideStepKind.DoubleClick => $"双击 ({step.X}, {step.Y})",
        GuideStepKind.RightClick => $"右键 ({step.X}, {step.Y})",
        GuideStepKind.Drag => $"从 ({step.X}, {step.Y}) 拖到 ({step.ToX}, {step.ToY})",
        GuideStepKind.Wheel => step.Delta switch
        {
            > 0 => $"向上滚动 {step.Delta} 格",
            < 0 => $"向下滚动 {-step.Delta} 格",
            _ => "滚动",
        },
        GuideStepKind.Typing => $"输入 {step.Chars} 个字符（未记录内容）",
        GuideStepKind.Shortcut => step.Keys.Length > 0 ? $"按键 {step.Keys}" : "按键",
        _ => "操作",
    };

    /// <summary>
    /// 结果窗每步标题旁边那行短说明：**不带坐标**，但把方向 / 数量写清楚
    /// （「向上滚动 3 格」「输入 12 个字符」「快捷键 Ctrl+S」）。
    /// </summary>
    public static string Summary(GuideStep step) => step.Kind switch
    {
        GuideStepKind.Wheel => step.Delta switch
        {
            > 0 => $"向上滚动 {step.Delta} 格",
            < 0 => $"向下滚动 {-step.Delta} 格",
            _ => "滚动",
        },
        GuideStepKind.Typing => step.Chars > 0 ? $"输入 {step.Chars} 个字符" : "输入",
        GuideStepKind.Shortcut => step.Keys.Length > 0 ? $"快捷键 {step.Keys}" : "快捷键",
        GuideStepKind.Drag => "拖动",
        _ => Label(step.Kind),
    };
}
