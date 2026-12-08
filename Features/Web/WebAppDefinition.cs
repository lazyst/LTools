using System.Text.RegularExpressions;
using HtmlAgilityPack;
using LTools.Core.Actions;
using LTools.Core.Web;

namespace LTools.Features.Web;

/// <summary>Web 应用页面里一个事件要做的事。</summary>
internal enum WebEventKind
{
    /// <summary>调当前动作里的子动作。</summary>
    Sub,

    /// <summary>启动另一个动作（独立运行）。</summary>
    Action,

    /// <summary>直接改数据，不调动作。</summary>
    Set,

    /// <summary>关闭应用。</summary>
    Close,
}

/// <summary>一条事件声明。</summary>
/// <param name="Kind">做什么。</param>
/// <param name="Target">子动作 id / 动作 id / 数据键 / 要关的应用 key（空 = 自己）。</param>
/// <param name="Value"><c>set:</c> 的值；其他为空。</param>
/// <param name="Source">作者写下的原文，报错和 manifest 用。</param>
internal sealed record WebEventHandler(WebEventKind Kind, string Target, string? Value, string Source);

/// <summary>
/// 一份 Web 应用页面：HTML 片段解析出来的事件表、绑定表、列表模板。
/// </summary>
/// <remarks>
/// <para>
/// 解析在「注册应用」时做一次，运行期只查 <see cref="Events"/>：请求里带的只有事件名，
/// 客户端永远没法塞一个 handler 字符串或动作 id 进来。这是整个远程执行面唯一的安全边界，不能省。
/// </para>
/// <para>
/// 用仓库已有的 HtmlAgilityPack（<c>web.html</c> 也是它），不手写正则解析 HTML；只有
/// 「重写 <c>data-lt-action</c> 属性」和「扫描 <c>sub:</c> 引用」两处用定点正则——那两处要能处理
/// 还没通过校验的片段（用户正在编辑器里改到一半）。
/// </para>
/// </remarks>
internal sealed class WebAppDefinition
{
    /// <summary>HTML 片段上限；再大就不该塞进动作文件了。</summary>
    public const int MaxHtmlChars = 2 * 1024 * 1024;

    /// <summary>事件名 / 绑定名允许的写法。</summary>
    public const int MaxNameLength = 64;

    private static readonly Regex WrapperTag = new(
        @"<\s*(html|head|body)\b|<\s*/\s*(html|head|body)\s*>",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex HandlerAttr = new(
        "(data-lt-action\\s*=\\s*)([\"'])(.*?)\\2",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);

    private static readonly Regex ScriptUrl = new(
        @"^\s*(javascript|vbscript|data:text/html)\s*:",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly HashSet<string> KnownAttributes = new(StringComparer.OrdinalIgnoreCase)
    {
        "data-lt-event", "data-lt-action", "data-lt-bind", "data-lt-repeat", "data-lt-disabled",
    };

    private static readonly HashSet<string> UrlAttributes = new(StringComparer.OrdinalIgnoreCase)
    {
        "href", "src", "action", "formaction", "poster",
    };

    private WebAppDefinition(string html, Dictionary<string, WebEventHandler> events,
        HashSet<string> bindings, HashSet<string> repeats)
    {
        Html = html;
        Events = events;
        Bindings = bindings;
        Repeats = repeats;
    }

    /// <summary>原样保存的 HTML 片段（套壳时插进 body）。</summary>
    public string Html { get; }

    /// <summary>事件名 → 处理方式；键区分大小写（它就是 URL 里那一段）。</summary>
    public IReadOnlyDictionary<string, WebEventHandler> Events { get; }

    /// <summary><c>data-lt-bind</c> 引用到的数据键（大小写不敏感，与数据表一致）。</summary>
    public IReadOnlyCollection<string> Bindings { get; }

    /// <summary><c>data-lt-repeat</c> 引用到的列表键。</summary>
    public IReadOnlyCollection<string> Repeats { get; }

    public int EventCount => Events.Count;

    /// <summary>有没有事件会调子动作（决定要不要接执行会话）。</summary>
    public bool HasSubEvents => Events.Values.Any(e => e.Kind == WebEventKind.Sub);

    /// <summary>解析；失败时给出给人看的原因（校验器与运行期共用）。</summary>
    public static bool TryParse(string? html, out WebAppDefinition? definition, out IReadOnlyList<string> issues)
    {
        var problems = new List<string>();
        definition = null;

        string text = (html ?? "").Trim();
        if (text.Length == 0)
        {
            issues = new[] { "ui.web 需要一段 HTML 片段" };
            return false;
        }

        if (text.Length > MaxHtmlChars)
        {
            issues = new[] { $"HTML 片段太长（{text.Length / 1024} KB，上限 {MaxHtmlChars / 1024} KB）：把图片 / 大段样式放到资源里" };
            return false;
        }

        if (WrapperTag.IsMatch(text))
        {
            issues = new[] { "HTML 只写 body 里的片段：<html> / <head> / <body> 由内置外壳负责" };
            return false;
        }

        var doc = new HtmlDocument();
        doc.LoadHtml(text);

        var events = new Dictionary<string, WebEventHandler>(StringComparer.Ordinal);
        var bindings = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var repeats = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (HtmlNode node in doc.DocumentNode.Descendants())
        {
            if (node.NodeType != HtmlNodeType.Element) continue;

            string element = node.Name.ToLowerInvariant();
            if (element == "script")
            {
                problems.Add("不允许内联 <script>：页面交互走 data-lt-* 指令，脚本能力后续版本再开");
                continue;
            }

            bool disabled = false;
            string? eventName = null;
            string? action = null;

            foreach (HtmlAttribute attribute in node.Attributes)
            {
                string name = attribute.Name.ToLowerInvariant();
                string value = attribute.Value ?? "";

                if (name.StartsWith("on", StringComparison.Ordinal) && name.Length > 2)
                {
                    problems.Add($"不允许内联事件属性 {name}（<{element}>）：改用 data-lt-event / data-lt-action");
                    continue;
                }

                if (UrlAttributes.Contains(name) && ScriptUrl.IsMatch(value))
                    problems.Add($"<{element}> 的 {name} 用了脚本地址：只允许普通链接 / 同源资源");

                if (!name.StartsWith("data-lt-", StringComparison.Ordinal)) continue;
                if (!KnownAttributes.Contains(name))
                {
                    problems.Add($"不认识的指令 {name}（<{element}>）：可用 data-lt-event / data-lt-action / data-lt-bind / data-lt-repeat / data-lt-disabled");
                    continue;
                }

                switch (name)
                {
                    case "data-lt-disabled":
                        disabled = true;
                        break;
                    case "data-lt-event":
                        eventName = value.Trim();
                        break;
                    case "data-lt-action":
                        action = value.Trim();
                        break;
                    case "data-lt-bind":
                        if (!IsName(value, out string? bindError))
                            problems.Add($"data-lt-bind=\"{value}\" 不合法：{bindError}");
                        else bindings.Add(value.Trim());
                        break;
                    case "data-lt-repeat":
                        if (!IsName(value, out string? repeatError))
                            problems.Add($"data-lt-repeat=\"{value}\" 不合法：{repeatError}");
                        else repeats.Add(value.Trim());
                        break;
                }
            }

            if (disabled) continue;

            if (eventName == null && action == null) continue;
            if (eventName == null)
            {
                problems.Add($"<{element}> 写了 data-lt-action 却没有 data-lt-event：事件要有名字才能生成 API");
                continue;
            }

            if (action == null)
            {
                problems.Add($"事件「{eventName}」没有 data-lt-action：说明点下去要做什么（sub: / action: / set: / close）");
                continue;
            }

            if (!IsEventName(eventName, out string? nameError))
            {
                problems.Add($"事件名「{eventName}」不合法：{nameError}");
                continue;
            }

            if (events.ContainsKey(eventName))
            {
                problems.Add($"事件名「{eventName}」重复：同一应用里事件名必须唯一（它就是 API 路径）");
                continue;
            }

            if (!TryParseHandler(action, out WebEventHandler? handler, out string? handlerError))
            {
                problems.Add($"事件「{eventName}」的 data-lt-action=\"{action}\" 看不懂：{handlerError}");
                continue;
            }

            events[eventName] = handler!;
        }

        if (problems.Count > 0)
        {
            issues = problems;
            return false;
        }

        definition = new WebAppDefinition(text, events, bindings, repeats);
        issues = Array.Empty<string>();
        return true;
    }

    /// <summary>解析，失败抛 <see cref="ActionException"/>（运行期注册应用时用）。</summary>
    public static WebAppDefinition Parse(string? html)
    {
        if (TryParse(html, out WebAppDefinition? definition, out IReadOnlyList<string> issues)) return definition!;

        string message = issues.Count == 1 ? issues[0] : string.Join("；", issues.Take(4));
        if (issues.Count > 4) message += $"（还有 {issues.Count - 4} 处）";
        throw new ActionException("ui.web 的页面不合法：" + message);
    }

    /// <summary>把 <c>data-lt-action</c> 里的 <c>sub:</c> 目标按 id 映射改写（重命名 / 导入时用）。</summary>
    public static string RewriteSubReferences(string html, IReadOnlyDictionary<string, string> map,
        ISet<string>? skipIds, out int changed)
    {
        changed = 0;
        if (string.IsNullOrEmpty(html) || map.Count == 0) return html;

        int hits = 0;
        string result = HandlerAttr.Replace(html, match =>
        {
            string prefix = match.Groups[1].Value;
            string quote = match.Groups[2].Value;
            string handler = match.Groups[3].Value;

            if (!TryParseHandler(handler, out WebEventHandler? parsed, out _) || parsed!.Kind != WebEventKind.Sub)
                return match.Value;

            string id = parsed.Target;
            if (skipIds != null && skipIds.Contains(id)) return match.Value;
            if (!map.TryGetValue(id, out string? target)) return match.Value;
            if (string.Equals(id, target, StringComparison.OrdinalIgnoreCase)) return match.Value;

            hits++;
            return prefix + quote + "sub:" + target + quote;
        });

        changed = hits;
        return result;
    }

    /// <summary>
    /// 扫描 HTML 里所有 <c>sub:</c> 引用（不要求整段 HTML 合法：编辑器里改到一半也要能算依赖）。
    /// </summary>
    public static IEnumerable<string> SubReferences(string? html)
    {
        if (string.IsNullOrEmpty(html)) yield break;

        foreach (Match match in HandlerAttr.Matches(html))
        {
            string handler = match.Groups[3].Value;
            if (!TryParseHandler(handler, out WebEventHandler? parsed, out _)) continue;
            if (parsed!.Kind != WebEventKind.Sub) continue;
            yield return parsed.Target;
        }
    }

    /// <summary>扫描 <c>action:</c> 引用（manifest / 校验用）。</summary>
    public static IEnumerable<string> ActionReferences(string? html)
    {
        if (string.IsNullOrEmpty(html)) yield break;

        foreach (Match match in HandlerAttr.Matches(html))
        {
            string handler = match.Groups[3].Value;
            if (!TryParseHandler(handler, out WebEventHandler? parsed, out _)) continue;
            if (parsed!.Kind != WebEventKind.Action) continue;
            yield return parsed.Target;
        }
    }

    /// <summary>事件名：<c>[A-Za-z0-9_-]{1,64}</c>，它就是 URL 的一段。</summary>
    public static bool IsEventName(string? name, out string? error)
    {
        string text = (name ?? "").Trim();
        if (text.Length == 0)
        {
            error = "不能为空";
            return false;
        }

        if (text.Length > MaxNameLength)
        {
            error = $"最长 {MaxNameLength} 个字符";
            return false;
        }

        foreach (char c in text)
        {
            if (c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '-') continue;
            error = "只能用字母、数字、下划线和连字符";
            return false;
        }

        error = null;
        return true;
    }

    /// <summary>绑定 / 列表键：字母（含中文）、数字、<c>_ . -</c>。</summary>
    public static bool IsName(string? name, out string? error)
    {
        string text = (name ?? "").Trim();
        if (text.Length == 0)
        {
            error = "不能为空";
            return false;
        }

        if (text.Length > MaxNameLength)
        {
            error = $"最长 {MaxNameLength} 个字符";
            return false;
        }

        foreach (char c in text)
        {
            if (char.IsLetterOrDigit(c) || c is '_' or '.' or '-') continue;
            error = "只能用字母、数字、下划线、点和连字符";
            return false;
        }

        error = null;
        return true;
    }

    /// <summary>解析 <c>data-lt-action</c> 的写法。</summary>
    public static bool TryParseHandler(string? action, out WebEventHandler? handler, out string? error)
    {
        handler = null;
        string text = (action ?? "").Trim();
        if (text.Length == 0)
        {
            error = "不能为空";
            return false;
        }

        int colon = text.IndexOf(':');
        string head = (colon < 0 ? text : text[..colon]).Trim().ToLowerInvariant();
        string tail = colon < 0 ? "" : text[(colon + 1)..].Trim();

        // "close:" / "sub:" 这种只写了冒号的，当笔误拒绝，不要猜成「关自己」。
        if (colon >= 0 && tail.Length == 0)
        {
            error = "冒号后面还差内容（close 要单独写；sub: / action: 要写 id；set: 要写 键=值）";
            return false;
        }

        switch (head)
        {
            case "close":
                if (tail.Length == 0)
                {
                    handler = new WebEventHandler(WebEventKind.Close, "", null, text);
                    error = null;
                    return true;
                }

                if (!WebSettings.IsAppKey(tail))
                {
                    error = "close: 后面要写应用 key（字母、数字、下划线、连字符）";
                    return false;
                }

                handler = new WebEventHandler(WebEventKind.Close, tail, null, text);
                error = null;
                return true;

            case "sub":
            case "action":
            {
                if (tail.Length == 0)
                {
                    error = $"{head}: 后面要写{(head == "sub" ? "子动作" : "动作")} id";
                    return false;
                }

                if (tail.Length > 128)
                {
                    error = "id 太长";
                    return false;
                }

                handler = new WebEventHandler(
                    head == "sub" ? WebEventKind.Sub : WebEventKind.Action, tail, null, text);
                error = null;
                return true;
            }

            case "set":
            {
                int equals = tail.IndexOf('=');
                if (equals <= 0)
                {
                    error = "要写成 set:键=值";
                    return false;
                }

                string key = tail[..equals].Trim();
                if (!IsName(key, out string? keyError))
                {
                    error = "数据键不合法：" + keyError;
                    return false;
                }

                handler = new WebEventHandler(WebEventKind.Set, key, tail[(equals + 1)..], text);
                error = null;
                return true;
            }

            default:
                error = "只支持 close / close:应用key / sub:子动作 / action:动作 / set:键=值";
                return false;
        }
    }
}
