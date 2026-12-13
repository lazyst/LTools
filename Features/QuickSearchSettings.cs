using System;
using System.Collections.Generic;
using System.IO;
using LTools.Config;

namespace LTools.Features;

/// <summary>
/// 快速搜索/打开的运行期设置：搜索引擎键、自定义地址模板、浏览器路径。
/// </summary>
/// <remarks>
/// 不可变记录，设置页改完换一个新实例放进 <see cref="Core.AppState.QuickSearch"/>，
/// 钩子线程读到的永远是完整的一组值。读盘形状是 <see cref="QuickSearchFile"/>。
/// </remarks>
internal sealed record QuickSearchSettings(string Engine, string UrlTemplate, string Browser)
{
    /// <summary>默认：Bing + 系统默认浏览器（与加设置之前的行为一致）。</summary>
    public static QuickSearchSettings Default { get; } = new(QuickSearchRules.Bing, "", "");

    /// <summary>从磁盘形状读入并归一化（未知引擎按 bing）。</summary>
    public static QuickSearchSettings From(QuickSearchFile? file) => new(
        QuickSearchRules.NormalizeEngine(file?.Engine),
        (file?.UrlTemplate ?? "").Trim(),
        (file?.Browser ?? "").Trim());

    /// <summary>按当前设置构造搜索地址；自定义模板不合法时回退 Bing。</summary>
    public string BuildUrl(string query) =>
        QuickSearchRules.BuildUrl(Engine, UrlTemplate, query);

    /// <summary>这一条搜索用什么名字给提示：Bing / Google / 百度 / 自定义。</summary>
    public string EngineLabel => QuickSearchRules.EngineLabel(Engine);

    /// <summary>实际要交给启动器的浏览器；空 = 系统默认（配置的路径不存在时也回空）。</summary>
    public string BrowserForLaunch => QuickSearchRules.ResolveBrowser(Browser) ?? "";

    /// <summary>自定义模板输入框能否编辑（只有 custom 能）。</summary>
    public bool TemplateEditable => QuickSearchRules.IsTemplateEditable(Engine);
}

/// <summary>
/// 快速搜索/打开的纯规则：引擎映射、地址模板校验、关键词转义、路径判断、浏览器回退。
/// </summary>
/// <remarks>
/// 不碰窗口、不注入、不启动进程，所以 <c>--selftest</c> 可以直接断言整条分派前的判断。
/// </remarks>
internal static class QuickSearchRules
{
    public const string Bing = "bing";
    public const string Google = "google";
    public const string Baidu = "baidu";
    public const string Custom = "custom";

    /// <summary>内置模板只此一份；自定义模板不合法时也回到这里的第一条。</summary>
    private static readonly IReadOnlyDictionary<string, string> Templates = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Bing] = "https://www.bing.com/search?q={q}",
        [Google] = "https://www.google.com/search?q={q}",
        [Baidu] = "https://www.baidu.com/s?wd={q}",
    };

    /// <summary>未知值（含空）一律按 Bing。</summary>
    public static string NormalizeEngine(string? engine) =>
        (engine ?? "").Trim().ToLowerInvariant() switch
        {
            Google => Google,
            Baidu => Baidu,
            Custom => Custom,
            _ => Bing,
        };

    /// <summary>只有「自定义」时模板可编辑。</summary>
    public static bool IsTemplateEditable(string? engine) => NormalizeEngine(engine) == Custom;

    /// <summary>自定义模板的校验：返回 null = 可以保存；否则是一条给人看的红字。</summary>
    /// <remarks>
    /// 模板为空只在非 <c>custom</c> 时允许（那就是「还没用过自定义」）。其余情况一律要求
    /// 含 <c>{q}</c> 且是 http(s) 绝对地址——不使用的引擎也不留非法值，避免切到自定义时才炸。
    /// </remarks>
    public static string? TemplateError(string? engine, string? template)
    {
        string value = (template ?? "").Trim();
        bool custom = NormalizeEngine(engine) == Custom;
        if (!custom && value.Length == 0) return null;
        if (value.Length == 0) return "自定义搜索地址不能为空。";
        if (!value.Contains("{q}", StringComparison.Ordinal))
            return "搜索地址里要有 {q}，它会被替换成关键词。";

        // {q} 先换成一个普通词再验 URI：花括号本身不是合法的 URI 字符，直接验会误判。
        string probe = value.Replace("{q}", "q", StringComparison.Ordinal);
        if (!Uri.TryCreate(probe, UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return "搜索地址必须是 http:// 或 https:// 开头的完整地址。";
        }

        return null;
    }

    /// <summary>
    /// 按引擎构造搜索地址。关键词用 <see cref="Uri.EscapeDataString"/> 转义（与旧实现一致）；
    /// 自定义模板缺 <c>{q}</c> 或不是 http(s) 时回退 Bing。
    /// </summary>
    public static string BuildUrl(string? engine, string? template, string? query)
    {
        string escaped = Uri.EscapeDataString(query ?? "");
        string key = NormalizeEngine(engine);
        if (key == Custom && TemplateError(key, template) == null)
            return ((template ?? "").Trim()).Replace("{q}", escaped, StringComparison.Ordinal);

        // 自定义模板不合法：回退 Bing（Templates 里没有 custom 这一项）。
        string fallback = key == Custom ? Bing : key;
        return Templates[fallback].Replace("{q}", escaped, StringComparison.Ordinal);
    }

    /// <summary>提示里用的引擎名；自定义只写「自定义」。</summary>
    public static string EngineLabel(string? engine) => NormalizeEngine(engine) switch
    {
        Google => "Google",
        Baidu => "百度",
        Custom => "自定义",
        _ => "Bing",
    };

    /// <summary>实际会用的引擎：自定义模板不合法时按 Bing。</summary>
    public static string EffectiveEngine(string? engine, string? template)
    {
        string key = NormalizeEngine(engine);
        return key == Custom && TemplateError(key, template) != null ? Bing : key;
    }

    /// <summary>成功提示：Bing 搜索 / Google 搜索 / 百度搜索 / 搜索（自定义）。</summary>
    public static string SearchNotice(string? engine, string? template, string text)
    {
        string effective = EffectiveEngine(engine, template);
        string prefix = effective == Custom ? "搜索"
            : effective == Baidu ? "百度搜索"
            : EngineLabel(effective) + " 搜索";
        return prefix + ": " + text;
    }

    /// <summary>浏览器路径：空或文件不存在都返回 null（调用方回退系统默认）。</summary>
    public static string? ResolveBrowser(string? browser)
    {
        string path = (browser ?? "").Trim();
        return path.Length > 0 && File.Exists(path) ? path : null;
    }

    /// <summary>
    /// 去掉成对的首尾引号：<c>"C:\a b\c.txt"</c> → <c>C:\a b\c.txt</c>。
    /// 只认双引号与单引号，且首尾必须是同一字符。
    /// </summary>
    public static string Unquote(string? text)
    {
        string value = (text ?? "").Trim();
        if (value.Length >= 2 && (value[0] == '"' || value[0] == '\'') && value[^1] == value[0])
            return value[1..^1].Trim();
        return value;
    }

    /// <summary>
    /// 是不是绝对路径：盘符（<c>C:\</c> / <c>C:/</c>）或 UNC（<c>\\server\share</c>）。
    /// 只判断形状，不碰磁盘；文件 / 目录是否存在由 <see cref="TryGetOpenablePath"/> 再判断。
    /// </summary>
    public static bool IsAbsolutePath(string? text)
    {
        string value = Unquote(text);
        if (value.Length >= 3 && value[1] == ':' && (value[2] == '\\' || value[2] == '/'))
            return true;
        return value.Length >= 3 &&
               (value.StartsWith(@"\\", StringComparison.Ordinal) || value.StartsWith("//", StringComparison.Ordinal));
    }

    /// <summary>
    /// 去引号后是绝对路径且文件 / 目录真的存在时，给出要打开的路径。
    /// </summary>
    public static bool TryGetOpenablePath(string? text, out string path)
    {
        string value = Unquote(text);
        path = value;
        return IsAbsolutePath(value) && (File.Exists(value) || Directory.Exists(value));
    }
}
