using System;
using System.Collections.Generic;
using System.Linq;

namespace LTools.Core.Actions;

/// <summary>
/// 长文本框里的语法。只决定编辑器的高亮与格式化，不影响动作单元怎么读取参数。
/// </summary>
/// <remarks>
/// 值会出现在 <see cref="InputSpec.Language"/> 上；动作单元声明参数时按内容填，
/// 代码类参数由编辑器按动作单元键推导（见 <c>Features/Script/ScriptCheck</c> 的 <c>LanguageOf</c>）。
/// </remarks>
public enum CodeLanguage
{
    /// <summary>纯文本：不着色，也没有格式化。</summary>
    text,

    /// <summary>Markdown：源码高亮，预览走 <c>MarkdownRender</c>（与速记预览同一套）。</summary>
    markdown,

    /// <summary>C# 脚本（<c>script.csharp</c>）。</summary>
    csharp,

    /// <summary>C# 文件应用（<c>script.dotnet</c>），允许 <c>#:package</c> / <c>#:property</c>。</summary>
    csharpFile,

    /// <summary>AutoHotkey v2（<c>script.ahk</c>）。</summary>
    ahk,

    /// <summary>Python（<c>script.python</c>）。</summary>
    python,

    /// <summary>PowerShell（<c>script.powershell</c>）。</summary>
    powershell,

    /// <summary>XAML / XML。</summary>
    xaml,

    /// <summary>JSON。</summary>
    json,

    /// <summary>HTML。</summary>
    html,
}

/// <summary>编辑器用的语言信息：显示名、是否算代码、有没有可靠的格式化器。</summary>
public static class CodeLanguages
{
    /// <summary>状态行 / 窗口标题里的语言名。</summary>
    public static string NameOf(CodeLanguage language) => language switch
    {
        CodeLanguage.markdown => "Markdown",
        CodeLanguage.csharp => "C#",
        CodeLanguage.csharpFile => "C# 文件应用",
        CodeLanguage.ahk => "AutoHotkey v2",
        CodeLanguage.python => "Python",
        CodeLanguage.powershell => "PowerShell",
        CodeLanguage.xaml => "XAML / XML",
        CodeLanguage.json => "JSON",
        CodeLanguage.html => "HTML",
        _ => "纯文本",
    };

    /// <summary>文本编辑器格式下拉与单元参数共用的顺序（只放用户认得的写法）。</summary>
    public static IReadOnlyList<CodeLanguage> DisplayOptions { get; } = new[]
    {
        CodeLanguage.text, CodeLanguage.markdown, CodeLanguage.json, CodeLanguage.xaml,
        CodeLanguage.html, CodeLanguage.csharp, CodeLanguage.csharpFile, CodeLanguage.python,
        CodeLanguage.powershell, CodeLanguage.ahk,
    };

    /// <summary>下拉 / 枚举参数的选项值（与 <see cref="CodeLanguage"/> 成员名一致）。</summary>
    public static IReadOnlyList<string> OptionKeys { get; } =
        DisplayOptions.Select(language => language.ToString()).ToArray();

    /// <summary>下拉 / 枚举参数的显示文案。</summary>
    public static IReadOnlyList<string> OptionLabels { get; } =
        DisplayOptions.Select(NameOf).ToArray();

    /// <summary>枚举参数用的「值 → 显示文案」表。</summary>
    public static IReadOnlyDictionary<string, string> OptionLabelMap { get; } =
        DisplayOptions.ToDictionary(language => language.ToString(), NameOf,
            StringComparer.OrdinalIgnoreCase);

    /// <summary>解析动作里写的内容格式；不认识的按纯文本处理（静态校验会先拦未知值）。</summary>
    public static CodeLanguage ParseOption(string? value) =>
        Enum.TryParse(value, ignoreCase: true, out CodeLanguage language) &&
        DisplayOptions.Contains(language)
            ? language
            : CodeLanguage.text;

    /// <summary>
    /// 代码语言用等宽字体；纯文本用界面字体。
    /// 行号不在这里决定：SyntaxEditor 的 ShowLineNumbers 一律开，
    /// 纯文本多行也带行号（长文本框统一）。Markdown 源码算代码，便于对齐。
    /// </summary>
    public static bool IsCode(CodeLanguage language) => language != CodeLanguage.text;

    /// <summary>
    /// 有可靠内置格式化器的语言。Python / PowerShell / AHK / HTML 没有随程序可用的
    /// 权威格式化器，界面上不显示格式化按钮，避免把代码改坏。
    /// </summary>
    public static bool CanFormat(CodeLanguage language) => language
        is CodeLanguage.csharp or CodeLanguage.csharpFile or CodeLanguage.xaml or CodeLanguage.json;
}
