using System.Text.RegularExpressions;
using LTools.Core.Actions;

namespace LTools.Features.Browser;

/// <summary>
/// 一个网页元素定位器：<c>css=</c> / <c>xpath=</c> / <c>text=</c> / <c>text~=</c> /
/// <c>role=</c> / <c>testid=</c> / <c>label=</c> / <c>placeholder=</c>，末尾可带 <c>&gt;&gt; nth=N</c>。
/// </summary>
/// <remarks>
/// 扩展侧有一份等价解析（content.js）。两边规则必须一致，改这里时同步改那边，
/// 并在 <c>BrowserSuite</c> 里补断言。<see cref="ExplicitIndex"/> 区分「没写索引」与显式
/// <c>&gt;&gt; nth=1</c> / <c>index=1</c>：前者多匹配时优先可见可操作候选，后者精确取第 N 个。
/// </remarks>
internal sealed record BrowserLocator(string By, string Value, int Index, bool ExplicitIndex = false)
{
    private static readonly Regex NthPattern = new(
        @"\s*>>\s*nth\s*=\s*(\d+)\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex PrefixPattern = new(
        @"^(css|xpath|text~?|role|testid|label|placeholder)\s*=\s*([\s\S]*)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static BrowserLocator Parse(string? raw)
    {
        string text = (raw ?? "").Trim();
        if (text.Length == 0) throw ActionErrors.Precondition("网页元素选择器为空");
        if (text.Length > 4096) throw ActionErrors.Precondition("网页元素选择器太长（最多 4096 个字符）");

        int index = 1;
        bool explicitIndex = false;
        Match nth = NthPattern.Match(text);
        if (nth.Success)
        {
            if (!int.TryParse(nth.Groups[1].Value, out index) || index < 1)
                throw ActionErrors.Precondition("nth 必须从 1 开始");
            explicitIndex = true;
            text = text[..nth.Index].Trim();
            if (NthPattern.IsMatch(text))
                throw ActionErrors.Precondition("一个定位器只能有一个 >> nth=N");
        }

        Match prefix = PrefixPattern.Match(text);
        string by = prefix.Success ? prefix.Groups[1].Value.ToLowerInvariant() : "css";
        string value = prefix.Success ? prefix.Groups[2].Value : text;
        if (value.Trim().Length == 0) throw ActionErrors.Precondition("网页元素选择器为空");

        return new BrowserLocator(by, value, index, explicitIndex);
    }

    /// <summary>参数里的 index 覆盖 locator 末尾的 nth。</summary>
    public BrowserLocator WithIndex(int? index) =>
        index is > 0 ? this with { Index = index.Value, ExplicitIndex = true } : this;

    public override string ToString() =>
        By + "=" + Value + (ExplicitIndex || Index > 1 ? " >> nth=" + Index : "");
}
