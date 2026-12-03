using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;
using LTools.Core.Actions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace LTools.Features.Script;

/// <summary>
/// 长文本框的「格式化」：只改空白、缩进与换行，不改语义。
/// </summary>
/// <remarks>
/// <para>
/// 只给有可靠内置格式化器的语言做：C#（Roslyn 的 <c>NormalizeWhitespace</c>）、JSON
/// （<see cref="JsonNode"/> 重新序列化）、XAML / XML（<see cref="XDocument"/> 重新保存）。
/// Python / PowerShell / AHK / HTML 没有随程序可用的权威格式化器，界面上直接不显示按钮。
/// </para>
/// <para>
/// **语法错误时拒绝格式化**：不能一边报错一边把半截代码重排，用户很难看出哪里被改过。
/// 失败只返回说明，原文本由调用方保持不变。
/// </para>
/// </remarks>
internal static class CodeFormatting
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>格式化；失败时 <paramref name="formatted"/> 为空、<paramref name="error"/> 有说明。</summary>
    public static bool TryFormat(CodeLanguage language, string? code, out string formatted, out string error)
    {
        formatted = "";
        error = "";
        string text = code ?? "";
        if (text.Trim().Length == 0)
        {
            formatted = text;
            return true;
        }

        try
        {
            switch (language)
            {
                case CodeLanguage.csharp:
                    return FormatCSharp(text, fileApp: false, out formatted, out error);
                case CodeLanguage.csharpFile:
                    return FormatCSharp(text, fileApp: true, out formatted, out error);
                case CodeLanguage.json:
                    return FormatJson(text, out formatted, out error);
                case CodeLanguage.xaml:
                    return FormatXml(text, out formatted, out error);
                default:
                    error = $"「{CodeLanguages.NameOf(language)}」没有内置格式化器";
                    return false;
            }
        }
        catch (Exception ex)
        {
            error = "格式化失败：" + ex.Message;
            formatted = "";
            return false;
        }
    }

    private static bool FormatCSharp(string code, bool fileApp, out string formatted, out string error)
    {
        formatted = "";
        error = "";

        string directives = "";
        string body = code;
        if (fileApp)
        {
            var head = new List<string>();
            var rest = new List<string>();
            foreach (string line in code.Split('\n'))
            {
                string trimmed = line.TrimEnd('\r');
                if (trimmed.TrimStart().StartsWith("#:", StringComparison.Ordinal))
                    head.Add(trimmed.TrimEnd());
                else
                    rest.Add(trimmed);
            }

            directives = string.Join("\n", head);
            body = string.Join("\n", rest);
        }

        var options = CSharpParseOptions.Default
            .WithKind(SourceCodeKind.Script)
            .WithLanguageVersion(LanguageVersion.Preview);
        SyntaxTree tree = CSharpSyntaxTree.ParseText(body, options);
        Diagnostic? first = tree.GetDiagnostics()
            .FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error);
        if (first != null)
        {
            error = $"先修好语法错误再格式化：第 {first.Location.GetLineSpan().StartLinePosition.Line + 1} 行"
                    + " · " + first.GetMessage();
            return false;
        }

        string normalized = tree.GetRoot()
            .NormalizeWhitespace(indentation: "    ", eol: "\n")
            .ToFullString()
            .TrimEnd();

        formatted = directives.Length == 0
            ? normalized
            : directives + (normalized.Length == 0 ? "" : "\n\n" + normalized);
        return true;
    }

    private static bool FormatJson(string code, out string formatted, out string error)
    {
        formatted = "";
        error = "";

        try
        {
            JsonNode? node = JsonNode.Parse(code, documentOptions: new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });

            formatted = node == null ? "null" : node.ToJsonString(JsonOptions);
            return true;
        }
        catch (JsonException ex)
        {
            long line = (ex.LineNumber ?? 0) + 1;
            error = $"先修好 JSON 再格式化：第 {line} 行 · {ex.Message}";
            return false;
        }
    }

    private static bool FormatXml(string code, out string formatted, out string error)
    {
        formatted = "";
        error = "";

        XDocument document;
        try
        {
            document = XDocument.Parse(code, LoadOptions.None);
        }
        catch (XmlException ex)
        {
            error = $"先修好 XML 再格式化：第 {ex.LineNumber} 行 · {ex.Message}";
            return false;
        }

        var settings = new XmlWriterSettings
        {
            Indent = true,
            IndentChars = "    ",
            NewLineChars = "\n",
            NewLineHandling = NewLineHandling.Replace,
            OmitXmlDeclaration = document.Declaration == null,
            Encoding = new UTF8Encoding(false),
        };

        var writer = new Utf8StringWriter();
        using (XmlWriter xml = XmlWriter.Create(writer, settings))
            document.Save(xml);

        formatted = writer.ToString().TrimEnd();
        return true;
    }

    /// <summary><see cref="XmlWriter"/> 会按 <see cref="Encoding"/> 写声明；用 UTF-8 的字符串载体。</summary>
    private sealed class Utf8StringWriter : StringWriter
    {
        public override Encoding Encoding => new UTF8Encoding(false);
    }
}
