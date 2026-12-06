using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using ICSharpCode.AvalonEdit.Highlighting;
using LTools.Core.Actions;
using LTools.Views;

namespace LTools.Views.Controls;

/// <summary>
/// 按当前主题现造的语法高亮定义（C# / AHK / Python / PowerShell / XAML / JSON / HTML）。
/// </summary>
/// <remarks>
/// <para>
/// 与速记的 <see cref="MarkdownHighlighting"/> 同一理由：AvalonEdit 自带的定义把颜色写死，
/// 深色主题下会和正文糊成一片；这里从主题画刷取色，主题一换，重新建编辑器就跟着变。
/// </para>
/// <para>
/// 只做「token 可辨认」：关键字、字符串、注释、数字、类型、XML / JSON 结构。
/// 不做语义分析，也不追求 CodeMirror 那种 overlay 精度；着色永远不会改变正文。
/// </para>
/// </remarks>
internal static class CodeHighlighting
{
    /// <summary>给某个语言造一份高亮；纯文本返回 null（AvalonEdit 不装高亮器）。</summary>
    public static IHighlightingDefinition? Create(FrameworkElement host, CodeLanguage language)
    {
        if (language == CodeLanguage.text) return null;
        if (language == CodeLanguage.markdown) return MarkdownHighlighting.Create(host);

        var palette = new Palette(host);
        var set = new HighlightingRuleSet { Name = CodeLanguages.NameOf(language) };

        switch (language)
        {
            case CodeLanguage.csharp:
            case CodeLanguage.csharpFile:
                CSharp(set, palette);
                break;
            case CodeLanguage.ahk:
                Ahk(set, palette);
                break;
            case CodeLanguage.python:
                Python(set, palette);
                break;
            case CodeLanguage.powershell:
                PowerShell(set, palette);
                break;
            case CodeLanguage.xaml:
                Xml(set, palette);
                break;
            case CodeLanguage.json:
                Json(set, palette);
                break;
            case CodeLanguage.html:
                Html(set, palette);
                break;
        }

        return new Definition(CodeLanguages.NameOf(language), set, palette.All().ToList());
    }

    // ============ 各语言 ============

    private static void CSharp(HighlightingRuleSet set, Palette p)
    {
        Span(set, @"/\*", @"\*/", p.Comment);
        Rule(set, @"\$?@""(?:[^""]|"""")*""", p.String);
        Rule(set, @"//.*$", p.Comment);
        Rule(set, @"\$?""(?:\\.|[^""\\])*""", p.String);
        Rule(set, @"'(?:\\.|[^'\\])'", p.String);
        Rule(set, @"^\s*#.*$", p.Preprocessor);
        Rule(set, Numbers, p.Number);
        Rule(set, @"\b(?:string|object|bool|byte|sbyte|short|ushort|int|uint|long|ulong|float|double|decimal|char|void|var|dynamic)\b", p.Type);
        Rule(set, @"\b(?:List|Dictionary|IEnumerable|IReadOnlyList|IReadOnlyDictionary|Task|Value|StringBuilder|Console|Math|DateTime|TimeSpan|Regex|Exception|File|Path|Environment|Process|Uri|Json\w*)\b", p.Type);
        Rule(set, Keywords(
            "abstract", "as", "async", "await", "base", "break", "case", "catch", "checked", "class",
            "const", "continue", "default", "delegate", "do", "else", "enum", "event", "explicit",
            "extern", "false", "finally", "fixed", "for", "foreach", "goto", "if", "implicit", "in",
            "interface", "internal", "is", "lock", "namespace", "new", "null", "operator", "out",
            "override", "params", "private", "protected", "public", "readonly", "ref", "return",
            "sealed", "sizeof", "stackalloc", "static", "struct", "switch", "this", "throw", "true",
            "try", "typeof", "unchecked", "unsafe", "using", "virtual", "volatile", "while", "yield",
            "record", "init", "required", "with", "when", "and", "or", "not", "nameof", "file",
            "global", "scoped"), p.Keyword, RegexOptions.None);
    }

    private static void Ahk(HighlightingRuleSet set, Palette p)
    {
        Span(set, @"/\*", @"\*/", p.Comment);
        Rule(set, @";.*$", p.Comment);
        Rule(set, @"""(?:[^""]|"""")*""", p.String);
        Rule(set, @"^\s*#\w+.*$", p.Preprocessor);
        Rule(set, @"\bA_\w+\b", p.Type);
        Rule(set, Numbers, p.Number);
        Rule(set, Keywords(
            "if", "else", "loop", "while", "for", "in", "return", "break", "continue", "global",
            "local", "static", "class", "extends", "try", "catch", "finally", "throw", "switch",
            "case", "default", "until", "and", "or", "not", "is", "contains", "super", "this",
            "new", "delete", "get", "set", "true", "false", "unset"), p.Keyword, RegexOptions.IgnoreCase);
    }

    private static void Python(HighlightingRuleSet set, Palette p)
    {
        Span(set, @"""""""", @"""""""", p.String);
        Span(set, @"''''''", @"''''''", p.String);
        Rule(set, @"#.*$", p.Comment);
        Rule(set, @"""(?:\\.|[^""\\])*""|'(?:\\.|[^'\\])*'", p.String);
        Rule(set, @"^\s*@[\w.]+", p.Preprocessor);
        Rule(set, Numbers, p.Number);
        Rule(set, @"\b(?:self|cls)\b", p.Type);
        Rule(set, Keywords(
            "and", "as", "assert", "async", "await", "break", "class", "continue", "def", "del",
            "elif", "else", "except", "finally", "for", "from", "global", "if", "import", "in",
            "is", "lambda", "nonlocal", "not", "or", "pass", "raise", "return", "try", "while",
            "with", "yield", "True", "False", "None"), p.Keyword, RegexOptions.None);
    }

    private static void PowerShell(HighlightingRuleSet set, Palette p)
    {
        Span(set, @"<#", @"#>", p.Comment);
        Span(set, @"@""", @"""@", p.String);
        Span(set, @"@'", @"'@", p.String);
        Rule(set, @"#.*$", p.Comment);
        Rule(set, @"""(?:`.|[^""`])*""|'(?:''|[^'])*'", p.String);
        Rule(set, @"\$\{[^}]+\}|\$\w+(?:::\w+)?", p.Type);
        Rule(set, @"\b[A-Z][a-z]+-[A-Z]\w+\b", p.Type);
        Rule(set, @"(?<=\s)-\w+", p.Preprocessor);
        Rule(set, Numbers, p.Number);
        Rule(set, Keywords(
            "begin", "break", "catch", "class", "continue", "data", "define", "do", "dynamicparam",
            "else", "elseif", "end", "enum", "exit", "filter", "finally", "for", "foreach", "from",
            "function", "hidden", "if", "in", "param", "process", "return", "static", "switch",
            "throw", "trap", "try", "until", "using", "var", "while", "workflow", "true", "false",
            "null"), p.Keyword, RegexOptions.IgnoreCase);
    }

    private static void Xml(HighlightingRuleSet set, Palette p)
    {
        Span(set, @"<!--", @"-->", p.Comment);
        Span(set, @"<!\[CDATA\[", @"\]\]>", p.String);
        Span(set, @"<\?", @"\?>", p.Preprocessor);
        Rule(set, @"<!DOCTYPE[^>]*>", p.Preprocessor, RegexOptions.IgnoreCase);
        Rule(set, @"</?[\w:.-]+", p.Tag);
        Rule(set, @"[\w:.-]+(?=\s*=)", p.Attribute);
        Rule(set, @"""[^""]*""|'[^']*'", p.String);
        Rule(set, @"&(?:#\d+|#x[0-9a-fA-F]+|\w+);", p.Number);
        Rule(set, @"/?>", p.Punctuation);
    }

    private static void Html(HighlightingRuleSet set, Palette p)
    {
        Xml(set, p);
        Rule(set, @"<!DOCTYPE[^>]*>", p.Preprocessor, RegexOptions.IgnoreCase);
    }

    private static void Json(HighlightingRuleSet set, Palette p)
    {
        Rule(set, @"""(?:\\.|[^""\\])*""(?=\s*:)", p.Attribute);
        Rule(set, @"""(?:\\.|[^""\\])*""", p.String);
        Rule(set, Numbers, p.Number);
        Rule(set, @"\b(?:true|false|null)\b", p.Keyword);
        Rule(set, @"[{}[\],:]", p.Punctuation);
    }

    // ============ 规则工具 ============

    private const string Numbers =
        @"\b(?:0[xX][0-9a-fA-F]+|0[bB][01]+|\d+(?:\.\d+)?(?:[eE][+-]?\d+)?)\b";

    private static string Keywords(params string[] words) =>
        @"\b(?:" + string.Join("|", words.Select(Regex.Escape)) + @")\b";

    private static void Rule(HighlightingRuleSet set, string pattern, HighlightingColor color,
        RegexOptions options = RegexOptions.Compiled)
    {
        set.Rules.Add(new HighlightingRule
        {
            Regex = new Regex(pattern, options | RegexOptions.Compiled),
            Color = color,
        });
    }

    private static void Span(HighlightingRuleSet set, string start, string end, HighlightingColor color)
    {
        set.Spans.Add(new HighlightingSpan
        {
            StartExpression = new Regex(start, RegexOptions.Compiled),
            EndExpression = new Regex(end, RegexOptions.Compiled),
            SpanColor = color,
            StartColor = color,
            EndColor = color,
            SpanColorIncludesStart = true,
            SpanColorIncludesEnd = true,
            RuleSet = new HighlightingRuleSet(),
        });
    }

    /// <summary>主题里的一组 token 颜色（同一个颜色对象给多个规则复用）。</summary>
    private sealed class Palette
    {
        public HighlightingColor Keyword { get; }
        public HighlightingColor String { get; }
        public HighlightingColor Comment { get; }
        public HighlightingColor Number { get; }
        public HighlightingColor Type { get; }
        public HighlightingColor Preprocessor { get; }
        public HighlightingColor Tag { get; }
        public HighlightingColor Attribute { get; }
        public HighlightingColor Punctuation { get; }

        public Palette(FrameworkElement host)
        {
            // 关键字用“正文墨色”，不要用 PrimaryBrush：主色是交互靛蓝，代码全蓝会糊成一片。
            Keyword = Color(host, "TextBrush", "#1B1F27", bold: true);
            String = Color(host, "SuccessBrush", "#166534");
            Comment = Color(host, "HintTextBrush", "#9AA3AF", italic: true);
            Number = Color(host, "WarningBrush", "#B45309");
            Type = Color(host, "LinkBrush", "#3A55E5");
            Preprocessor = Color(host, "SecondaryTextBrush", "#6B7280");
            Tag = Color(host, "TextBrush", "#1B1F27", bold: true);
            Attribute = Color(host, "LinkBrush", "#3A55E5");
            Punctuation = Color(host, "HintTextBrush", "#9AA3AF");
        }

        public IEnumerable<HighlightingColor> All() => new[]
        {
            Keyword, String, Comment, Number, Type, Preprocessor, Tag, Attribute, Punctuation,
        };

        private static HighlightingColor Color(FrameworkElement host, string key, string fallback,
            bool bold = false, bool italic = false)
        {
            Color color = host.TryFindResource(key) switch
            {
                SolidColorBrush brush => brush.Color,
                Color value => value,
                _ => (Color)ColorConverter.ConvertFromString(fallback),
            };

            return new HighlightingColor
            {
                Name = key,
                Foreground = new SimpleHighlightingBrush(color),
                FontWeight = bold ? FontWeights.SemiBold : null,
                FontStyle = italic ? FontStyles.Italic : null,
            };
        }
    }

    /// <summary>AvalonEdit 的高亮定义接口：只有一个 RuleSet + 一组命名颜色。</summary>
    private sealed class Definition : IHighlightingDefinition
    {
        private readonly IReadOnlyList<HighlightingColor> _colors;

        public Definition(string name, HighlightingRuleSet main, IReadOnlyList<HighlightingColor> colors)
        {
            Name = name;
            MainRuleSet = main;
            _colors = colors;
        }

        public string Name { get; }

        public HighlightingRuleSet MainRuleSet { get; }

        public IEnumerable<HighlightingColor> NamedHighlightingColors => _colors;

        public IDictionary<string, string> Properties { get; } = new Dictionary<string, string>();

        public HighlightingColor? GetNamedColor(string name) =>
            _colors.FirstOrDefault(color => string.Equals(color.Name, name, StringComparison.Ordinal));

        public HighlightingRuleSet? GetNamedRuleSet(string name) => null;
    }
}
