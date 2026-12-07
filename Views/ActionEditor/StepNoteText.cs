using System.Collections.Generic;

namespace LTools.Views;

/// <summary>步骤行内展开的备注文案：压成一行、超长截断（行里只显示这一种形态）。</summary>
/// <remarks>
/// <para>
/// 备注可以多行（表单里的备注框是 <c>Enter</c> 换行），但步骤行只为「这一步做了什么」留一行位置，
/// 所以换行压成 <c>·</c> 连接、空行丢掉；悬停看完整原文（含换行）。
/// </para>
/// <para>
/// 显示宽度由行宽决定（<c>TextTrimming</c> 自动加 <c>…</c>），这里再给一个硬上限：
/// 备注是给人扫一眼的，超过 200 字截断能省掉长文本的测量开销，也不至于把行撑得没法看。
/// </para>
/// </remarks>
internal static class StepNoteText
{
    /// <summary>行内最多显示多少字（超过就截断加省略号；完整原文在悬停说明里）。</summary>
    public const int MaxChars = 200;

    /// <summary>备注 → 单行显示文本；没有备注返回空串。</summary>
    public static string Flatten(string? note)
    {
        if (string.IsNullOrWhiteSpace(note)) return "";

        var lines = new List<string>();
        foreach (string raw in note.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length > 0) lines.Add(line);
        }

        string text = string.Join(" · ", lines);
        if (text.Length > MaxChars) text = text[..MaxChars].TrimEnd() + "…";
        return text;
    }
}
