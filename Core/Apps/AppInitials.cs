using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text;

namespace LTools.Core.Apps;

/// <summary>
/// 应用名 → 搜索用的「首字母 / 紧凑串」。
/// </summary>
/// <remarks>
/// <para>
/// 中文按拼音首字母（<c>计算器 → jsq</c>），英文按词首字母（<c>Visual Studio Code → vsc</c>）。
/// 拼音不查表，用 <c>zh-CN</c> 排序里「每个字母的第一个汉字」当边界二分：
/// 汉字在拼音排序里连续按读音聚集，比边界字大就是后面那个字母。
/// 只对没见过的字算一次，之后进 <see cref="CharCache"/>。
/// </para>
/// <para>
/// 这是给**系统里的应用名**用的，不能像 <see cref="Pinyin"/> 那样只收项目里出现过的字——
/// 用户装什么软件我们事先不知道。个别多音字（哩 / 咯）会按排序口径取一个读音，够搜索用。
/// </para>
/// </remarks>
internal static class AppInitials
{
    /// <summary>拼音排序里每个声母的第一个字（a b c d e f g h j k l m n o p q r s t w x y z）。</summary>
    private const string Bounds = "阿八嚓咑妸发旮哈讥咔垃嘸拏噢妑七呥仨他哇夕丫帀";

    private const string Letters = "abcdefghjklmnopqrstwxyz";

    private static readonly CompareInfo Zh = CultureInfo.GetCultureInfo("zh-CN").CompareInfo;

    private static readonly ConcurrentDictionary<char, char> CharCache = new();

    /// <summary>一个汉字的首字母；不是汉字 / 算不出来给 <c>?</c>。</summary>
    public static char Initial(char c)
    {
        if (!IsChinese(c)) return '?';
        if (CharCache.TryGetValue(c, out char hit)) return hit;

        char result = '?';
        string text = c.ToString();
        for (int i = 0; i < Bounds.Length; i++)
        {
            if (Zh.Compare(text, Bounds[i].ToString(), CompareOptions.None) < 0) break;
            result = Letters[i];
        }

        CharCache[c] = result;
        return result;
    }

    /// <summary>
    /// 首字母串：汉字取拼音首字母，英文 / 数字只在**每个词的开头**取一个字符。
    /// 空格、标点、符号只当分隔符。
    /// </summary>
    public static string Of(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";

        var sb = new StringBuilder(text.Length);
        bool atWordStart = true;
        foreach (char c in text)
        {
            if (IsChinese(c))
            {
                char initial = Initial(c);
                if (initial != '?') sb.Append(initial);
                atWordStart = true;
                continue;
            }

            if (char.IsLetterOrDigit(c))
            {
                if (atWordStart) sb.Append(char.ToLowerInvariant(c));
                atWordStart = false;
                continue;
            }

            atWordStart = true;
        }

        return sb.ToString();
    }

    /// <summary>紧凑串：小写、去掉空格与标点，汉字原样保留（用来做名称子串匹配）。</summary>
    public static string Compact(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";

        var sb = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (IsChinese(c) || char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        }

        return sb.ToString();
    }

    /// <summary>搜索词归一化：和 <see cref="Compact"/> 同一口径，别让用户输的空格 / 标点影响命中。</summary>
    public static string Normalize(string? query) => Compact(query);

    private static bool IsChinese(char c) => c is >= '\u4E00' and <= '\u9FFF';
}
