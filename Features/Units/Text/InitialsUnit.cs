using System.Text;
using LTools.Core.Actions;
using LTools.Core.Apps;

namespace LTools.Features.Units.Text;

/// <summary>取文本的拼音首字母串：汉字按拼音首字母，ASCII 字母与数字保留。</summary>
/// <remarks>
/// <para>
/// 用途是「按首字母找菜单 / 文件」：<c>计算器 → jsq</c>、<c>中华人民共和国 → zhrmghg</c>。
/// 汉字的首字母复用 <see cref="AppInitials.Initial"/>（zh-CN 排序二分，不查表、不带第三方词库），
/// 与「选择应用」的搜索口径一致。
/// </para>
/// <para>
/// ASCII 字母与数字**原样保留**（不取词首字母、不改大小写）：<c>Chrome 1</c> → <c>Chrome1</c>。
/// 其余字符（空白、标点、全角字母、生僻到算不出首字母的汉字）一律丢弃。
/// </para>
/// </remarks>
public sealed class InitialsUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "text.initials",
        Name = "拼音首字母",
        Category = "文本与数据",
        Icon = "text",
        Description = "汉字取拼音首字母，ASCII 字母与数字原样保留，其余字符丢弃",
        Kind = UnitKind.pure,
        Inputs = new[]
        {
            new InputSpec("text", "文本", ValueKind.text, InputEditor.multiline, Required: true,
                Description: "要取首字母的文本；可写 ${变量}，多行按整段处理"),
        },
        Outputs = new[]
        {
            new OutputSpec("initials", "首字母", ValueKind.text, "initials",
                Description: "取到的首字母串（小写拼音；ASCII 字母与数字按原样）"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args) =>
        ctx.SetOutput("initials", Value.FromText(ToInitials(args.Text("text"))));

    /// <summary>纯函数：汉字 → 拼音首字母，ASCII 字母 / 数字原样，其它丢弃。</summary>
    internal static string ToInitials(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";

        var sb = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (c is >= '\u4E00' and <= '\u9FFF')
            {
                char initial = AppInitials.Initial(c);
                if (initial != '?') sb.Append(initial);
                continue;
            }

            // 只认 ASCII：全角字母、带重音的拉丁字母没有稳定的「首字母」口径，宁可不给。
            if (c <= '\u007F' && char.IsLetterOrDigit(c)) sb.Append(c);
        }

        return sb.ToString();
    }
}
