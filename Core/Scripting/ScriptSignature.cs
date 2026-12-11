using System.Globalization;
using LTools.Core.Actions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace LTools.Core.Scripting;

/// <summary>脚本动作 <c>Main</c> 的一个参数（源码是唯一真相，变量表由它同步）。</summary>
internal sealed record ScriptParam(
    string Name,
    string TypeName,
    ValueKind Kind,
    bool Nullable,
    bool Optional,
    Value? Default,
    string Label,
    string Description,
    bool MultiLine,
    IReadOnlyList<(string Label, string Value)> Options,
    string OptionsText);

/// <summary>脚本动作的菜单方法（<c>[ActionMenu("工具/重置")]</c>）。</summary>
internal sealed record ScriptMenu(string Title, string Description, string Icon, string Method);

/// <summary>源码里的一个方法（入口或菜单方法）。</summary>
internal sealed record ScriptMethod(
    string Name,
    string ReturnType,
    IReadOnlyList<ScriptParam> Params,
    IReadOnlyList<ScriptMenu> Menus)
{
    /// <summary>返回 <c>void</c> 的入口没有输出。</summary>
    public bool IsVoid => ReturnType is "void";
}

/// <summary>
/// 解析脚本动作源码的签名：入口方法、参数（含 <c>[ActionParameter]</c>）、菜单方法（<c>[ActionMenu]</c>）。
/// </summary>
/// <remarks>
/// <para>
/// 只做**语法**解析（<see cref="CSharpSyntaxTree"/>），不编译：编辑器同步参数、校验器给提示、菜单构建
/// 都不该等一次编译。真正的编译仍走 <see cref="LTools.Features.Script.ScriptCompiler"/>。
/// </para>
/// <para>
/// 参数类型只接受 <c>string / string? / bool / int / long / double / decimal / DateTime / DateTimeOffset /
/// TimeSpan / string[] / int[] / object / Value</c>：其它类型在生成调用时无法从五种值稳定转换，
/// 直接报错而不是运行时才炸。
/// </para>
/// </remarks>
internal sealed class ScriptSignature
{
    public const string DefaultEntry = "Main";

    /// <summary>参数个数上限（与 <c>ParamInputDialog</c> 的可读性对齐）。</summary>
    public const int MaxParams = 64;

    private readonly Dictionary<string, ScriptMethod> _byName;

    private ScriptSignature(IReadOnlyList<ScriptMethod> methods, IReadOnlyList<string> errors)
    {
        Methods = methods;
        Errors = errors;
        _byName = new Dictionary<string, ScriptMethod>(StringComparer.Ordinal);
        foreach (ScriptMethod method in methods) _byName.TryAdd(method.Name, method);

        Menus = methods.SelectMany(m => m.Menus).ToList();
    }

    /// <summary>源码里声明的全部方法。</summary>
    public IReadOnlyList<ScriptMethod> Methods { get; }

    /// <summary>全部菜单项（按源码出现顺序）。</summary>
    public IReadOnlyList<ScriptMenu> Menus { get; }

    /// <summary>签名问题；空 = 可以运行。</summary>
    public IReadOnlyList<string> Errors { get; }

    public bool Ok => Errors.Count == 0;

    /// <summary>默认入口 <c>Main</c>（没有时返回 null，错误里已经写明）。</summary>
    public ScriptMethod? Entry => Find(DefaultEntry);

    public ScriptMethod? Find(string name) =>
        _byName.TryGetValue((name ?? "").Trim(), out ScriptMethod? method) ? method : null;

    public static ScriptSignature Parse(string? source)
    {
        var errors = new List<string>();
        var methods = new List<ScriptMethod>();
        if (string.IsNullOrWhiteSpace(source))
            return new ScriptSignature(methods, new[] { "源码为空：脚本动作需要一段声明 Main 的 C# 源码" });

        SyntaxTree tree = CSharpSyntaxTree.ParseText(source,
            new CSharpParseOptions(LanguageVersion.Latest, kind: SourceCodeKind.Script));

        foreach (SyntaxNode node in tree.GetRoot().DescendantNodes())
        {
            (string Name, TypeSyntax? Return, ParameterListSyntax? Params, SyntaxList<AttributeListSyntax> Attrs)? method
                = node switch
                {
                    MethodDeclarationSyntax m => (m.Identifier.Text, m.ReturnType, m.ParameterList,
                        m.AttributeLists),
                    LocalFunctionStatementSyntax f => (f.Identifier.Text, f.ReturnType, f.ParameterList,
                        f.AttributeLists),
                    _ => null,
                };
            if (method is not { } m2 || m2.Params == null || m2.Return == null) continue;

            ScriptMethod parsed = ParseMethod(m2.Name, m2.Return, m2.Params, m2.Attrs, errors);
            if (methods.Any(existing => string.Equals(existing.Name, parsed.Name, StringComparison.Ordinal)))
            {
                errors.Add($"方法「{parsed.Name}」定义了不止一次；入口与菜单方法都不能重载");
                continue;
            }

            methods.Add(parsed);
        }

        if (!methods.Any(m => string.Equals(m.Name, DefaultEntry, StringComparison.Ordinal)))
            errors.Add("源码里没有 Main 方法：脚本动作的入口固定叫 Main");

        // 菜单标题必须唯一、且不能「既是菜单项又是父菜单」：右键菜单是给人点的，歧义比少一项更糟。
        var titles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (ScriptMethod method in methods)
        {
            if (method.Name == DefaultEntry && method.Menus.Count > 0)
                errors.Add("Main 不能标 [ActionMenu]：菜单项必须是 Main 以外的无参 void 方法");

            foreach (ScriptMenu menu in method.Menus)
            {
                string path = NormalizePath(menu.Title);
                if (path.Length == 0)
                {
                    errors.Add($"菜单方法「{method.Name}」的标题为空");
                    continue;
                }

                if (titles.TryGetValue(path, out string? owner))
                    errors.Add($"菜单标题「{menu.Title}」重复（已由「{owner}」使用）");
                else
                    titles[path] = method.Name;

                // 「工具/重置」存在时，「工具」不能再是一条菜单项。
                int slash = path.LastIndexOf('/');
                if (slash > 0 && titles.ContainsKey(path[..slash]))
                    errors.Add($"「{menu.Title}」既是菜单项又是子菜单：路径「{path[..slash]}」已经有菜单项");
            }
        }

        return new ScriptSignature(methods, errors);
    }

    /// <summary>菜单路径归一化：<c>/</c> 两边去空白、忽略大小写；空段丢掉。</summary>
    private static string NormalizePath(string title) =>
        string.Join("/", (title ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.Trim())
            .Where(part => part.Length > 0));

    /// <summary>
    /// 生成真正交给 Roslyn 的代码：用户源码原样保留（行号不变），末尾追加一行调用。
    /// </summary>
    /// <param name="entry">入口方法名；空 = <see cref="DefaultEntry"/>。</param>
    public string Build(string source, string? entry = null)
    {
        string name = (entry ?? "").Trim();
        if (name.Length == 0) name = DefaultEntry;

        ScriptMethod method = Find(name)
            ?? throw ActionErrors.Precondition(
                $"源码里没有入口方法「{name}」；可用：{string.Join(" / ", Methods.Select(m => m.Name))}");

        string call = $"{BuildCall(method)};";
        string body = method.IsVoid ? call : "return " + call;
        return source.TrimEnd() + "\n\n// ---- 脚本动作：调用入口（这一行由 LTools 追加，不算进你的源码）----\n"
               + body + "\n";
    }

    private static string BuildCall(ScriptMethod method)
    {
        if (method.Params.Count == 0) return method.Name + "()";

        var args = method.Params.Select(Bind);
        return method.Name + "(" + string.Join(", ", args) + ")";
    }

    /// <summary>参数 → 从 <c>lt.Vars</c> 取值并转换成声明类型的表达式。</summary>
    /// <remarks>
    /// <para>
    /// 变量表里没有这个名字（源码没同步 / AI 草稿）时退回签名里的默认值：
    /// 直接把类型的空值塞进去会让 <c>string mode = "upper"</c> 这种默认值失效。
    /// </para>
    /// <para>
    /// 文本类参数的变量值是空串时也退回默认值：MCP / AI 写的同名空变量不该让签名默认值失效。
    /// 要显式传空串就不要给参数默认值——没有默认值时不回落，传进来的空串原样使用。
    /// </para>
    /// </remarks>
    private static string Bind(ScriptParam p)
    {
        string key = Literal(p.Name);
        string text = $"lt.Vars.Text({key})";
        string number = $"lt.Vars.Number({key})";
        string items = $"lt.Vars.Items({key})";

        string value = p.TypeName switch
        {
            "string" => p.Nullable
                ? $"global::System.String.IsNullOrEmpty({text}) ? null : {text}"
                : text,
            "bool" => $"lt.Vars.Flag({key})",
            "int" => $"(int)global::System.Math.Round({number})",
            "long" => $"(long)global::System.Math.Round({number})",
            "short" => $"(short)global::System.Math.Round({number})",
            "byte" => $"(byte)global::System.Math.Round({number})",
            "double" => number,
            "float" => $"(float){number}",
            "decimal" => $"(decimal){number}",
            "DateTime" => DateTimeBind("global::System.DateTime", text),
            "DateTimeOffset" => DateTimeBind("global::System.DateTimeOffset", text),
            "TimeSpan" => $"global::System.String.IsNullOrEmpty({text}) ? default(global::System.TimeSpan) "
                          + $": global::System.TimeSpan.Parse({text}, global::System.Globalization.CultureInfo.CurrentCulture)",
            "string[]" => $"{items}.Select(v => v.AsText()).ToArray()",
            "int[]" => $"{items}.Select(v => (int)global::System.Math.Round(v.AsNumber())).ToArray()",
            "object" or "Value" => $"lt.Vars.Get({key})",
            _ => throw ActionErrors.Precondition($"参数「{p.Name}」的类型 {p.TypeName} 不支持"),
        };

        string? fallback = FallbackOf(p);
        if (fallback == null) return value;

        // 文本类参数的变量值为空串时同样回落，但只在签名给了默认值时生效（要显式传空串就别给默认值）。
        string present = p.Kind == ValueKind.text && p.Default != null
            ? $"lt.Vars.Has({key}) && !global::System.String.IsNullOrEmpty({text})"
            : $"lt.Vars.Has({key})";
        return $"{present} ? ({value}) : ({fallback})";
    }

    /// <summary>
    /// 变量缺失时的表达式：可选参数回到签名默认值，必填参数没有默认值可回（按类型空值传）。
    /// </summary>
    private static string? FallbackOf(ScriptParam p)
    {
        if (!p.Optional) return null;
        if (p.Default == null)
            return p.Nullable ? "null" : DefaultOf(p.TypeName);

        return p.TypeName switch
        {
            "string" => LiteralString(p.Default.AsText()),
            "bool" => p.Default.AsBool() ? "true" : "false",
            "int" or "short" or "byte" or "long" => ((long)p.Default.AsNumber()).ToString(CultureInfo.InvariantCulture),
            "double" or "float" or "decimal" => p.Default.AsNumber().ToString("R", CultureInfo.InvariantCulture),
            "object" or "Value" => ValueLiteral(p.Default),
            _ => DefaultOf(p.TypeName),
        };
    }

    /// <summary>对象 / <c>Value</c> 参数的默认值（字面量只可能是文本 / 数字 / 布尔）。</summary>
    private static string ValueLiteral(Value value) => value.Kind switch
    {
        ValueKind.text => $"global::LTools.Core.Actions.Value.FromText({LiteralString(value.AsText())})",
        ValueKind.number => $"global::LTools.Core.Actions.Value.FromNumber("
                            + value.AsNumber().ToString("R", CultureInfo.InvariantCulture) + ")",
        ValueKind.@bool => $"global::LTools.Core.Actions.Value.FromBool("
                           + (value.AsBool() ? "true" : "false") + ")",
        _ => "global::LTools.Core.Actions.Value.Empty",
    };

    private static string DefaultOf(string typeName) => typeName switch
    {
        "string" or "object" => "null",
        "bool" => "false",
        "int" or "long" or "short" or "byte" or "double" or "float" or "decimal" => "0",
        "DateTime" => "default(global::System.DateTime)",
        "DateTimeOffset" => "default(global::System.DateTimeOffset)",
        "TimeSpan" => "default(global::System.TimeSpan)",
        "string[]" => "global::System.Array.Empty<string>()",
        "int[]" => "global::System.Array.Empty<int>()",
        "Value" => "global::LTools.Core.Actions.Value.Empty",
        _ => "null",
    };

    /// <summary>默认值里的字符串转成 C# 字面量：换行 / 制表符 / 引号都要转义。</summary>
    private static string LiteralString(string text) =>
        "\"" + (text ?? "")
            .Replace("\\", "\\\\")
            .Replace("\"", "\\\"")
            .Replace("\r", "\\r")
            .Replace("\n", "\\n")
            .Replace("\t", "\\t") + "\"";

    private static string DateTimeBind(string type, string text) =>
        $"global::System.String.IsNullOrEmpty({text}) ? default({type}) "
        + $": {type}.Parse({text}, global::System.Globalization.CultureInfo.CurrentCulture)";

    private static ScriptMethod ParseMethod(string name, TypeSyntax returnType,
        ParameterListSyntax parameterList, SyntaxList<AttributeListSyntax> attributes, List<string> errors)
    {
        var parameters = new List<ScriptParam>();
        var menus = new List<ScriptMenu>();
        foreach (AttributeListSyntax list in attributes)
        {
            foreach (AttributeSyntax attribute in list.Attributes)
            {
                if (AttributeNameOf(attribute) != "ActionMenu") continue;

                if (attribute.ArgumentList is { Arguments.Count: > 0 } && FirstString(attribute) == null)
                    errors.Add($"菜单方法「{name}」的标题必须是字符串常量");

                string title = FirstString(attribute) ?? name;
                string description = NamedString(attribute, "Description") ?? "";
                string icon = NamedString(attribute, "Icon") ?? "";
                menus.Add(new ScriptMenu(title, description, icon, name));
            }
        }

        string returnName = TypeOf(returnType) ?? returnType.ToString();
        if (menus.Count > 0)
        {
            if (parameterList.Parameters.Count > 0)
                errors.Add($"菜单方法「{name}」不能带参数：菜单项没有输入，参数只能走 Main");
            if (returnName != "void")
                errors.Add($"菜单方法「{name}」必须返回 void（实际 {returnName}）");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (ParameterSyntax parameter in parameterList.Parameters)
        {
            string paramName = parameter.Identifier.Text;
            if (!seen.Add(paramName))
            {
                errors.Add($"参数「{paramName}」重复");
                continue;
            }

            string typeName = TypeOf(parameter.Type) ?? "";
            ValueKind? kind = KindOf(typeName);
            if (parameter.Modifiers.Count > 0)
            {
                errors.Add($"参数「{paramName}」不能带 ref / out / in / params 修饰符："
                           + "参数是从变量表按值传进去的");
                continue;
            }

            if (kind == null)
            {
                errors.Add($"参数「{paramName}」的类型 {parameter.Type} 不支持："
                           + "可用 string / string? / bool / int / long / double / decimal / DateTime / "
                           + "DateTimeOffset / TimeSpan / string[] / int[] / object / Value");
                continue;
            }

            bool nullable = typeName.EndsWith('?');
            bool hasDefault = parameter.Default != null;
            AttributeSyntax? meta = FindAttribute(parameter.AttributeLists, "ActionParameter");
            string label = meta != null ? FirstString(meta) ?? "" : "";
            string description = meta != null ? NamedString(meta, "Description") ?? "" : "";
            bool multiLine = meta != null && NamedBool(meta, "MultiLine");
            string options = meta != null ? NamedString(meta, "Options") ?? "" : "";

            if (options.Length > 0 && typeName.TrimEnd('?') != "string")
                errors.Add($"参数「{paramName}」的 Options 只能用在 string 参数上");

            parameters.Add(new ScriptParam(
                paramName,
                typeName.TrimEnd('?'),
                kind.Value,
                nullable,
                nullable || hasDefault || parameter.Default != null,
                LiteralValue(parameter.Default),
                label,
                description,
                multiLine,
                ParamOptions.Parse(options),
                options));
        }

        if (parameters.Count > MaxParams)
            errors.Add($"参数最多 {MaxParams} 个（实际 {parameters.Count} 个）");

        return new ScriptMethod(name, returnName, parameters, menus);
    }

    private static ValueKind? KindOf(string typeName) => typeName.TrimEnd('?') switch
    {
        "string" or "DateTime" or "DateTimeOffset" or "TimeSpan" => ValueKind.text,
        "bool" => ValueKind.@bool,
        "int" or "long" or "short" or "byte" or "double" or "float" or "decimal" => ValueKind.number,
        "string[]" or "int[]" => ValueKind.list,
        "object" or "Value" => ValueKind.@object,
        _ => null,
    };

    private static string? TypeOf(TypeSyntax? type) => type switch
    {
        null => null,
        PredefinedTypeSyntax predefined => predefined.Keyword.Text,
        NullableTypeSyntax nullable => TypeOf(nullable.ElementType) + "?",
        ArrayTypeSyntax array => TypeOf(array.ElementType) + "[]",
        IdentifierNameSyntax identifier => identifier.Identifier.Text,
        QualifiedNameSyntax qualified => qualified.Right.Identifier.Text,
        _ => null,
    };

    private static Value? LiteralValue(EqualsValueClauseSyntax? initializer)
    {
        if (initializer?.Value is not LiteralExpressionSyntax literal) return null;

        return literal.Kind() switch
        {
            SyntaxKind.TrueLiteralExpression => Value.FromBool(true),
            SyntaxKind.FalseLiteralExpression => Value.FromBool(false),
            SyntaxKind.NullLiteralExpression => null,
            _ when literal.Token.Value is string text => Value.FromText(text),
            _ when literal.Token.Value is double number => Value.FromNumber(number),
            _ when literal.Token.Value is int intValue => Value.FromNumber(intValue),
            _ when literal.Token.Value is long longValue => Value.FromNumber(longValue),
            _ when literal.Token.Value is decimal decimalValue => Value.FromNumber((double)decimalValue),
            _ when literal.Token.Value is float floatValue => Value.FromNumber(floatValue),
            _ => null,
        };
    }

    private static AttributeSyntax? FindAttribute(SyntaxList<AttributeListSyntax> lists, string name) =>
        lists.SelectMany(list => list.Attributes)
            .FirstOrDefault(attribute => AttributeNameOf(attribute) == name);

    /// <summary>属性名只取最后一段：<c>ActionMenu</c> / <c>ActionMenuAttribute</c> /
    /// <c>LTools.Scripting.ActionMenu</c> 都认。</summary>
    private static string AttributeNameOf(AttributeSyntax attribute)
    {
        string full = attribute.Name.ToString();
        int dot = full.LastIndexOf('.');
        string last = dot < 0 ? full : full[(dot + 1)..];
        return last.EndsWith("Attribute", StringComparison.Ordinal)
            ? last[..^"Attribute".Length]
            : last;
    }

    private static string? FirstString(AttributeSyntax attribute)
    {
        foreach (AttributeArgumentSyntax argument in attribute.ArgumentList?.Arguments
                     ?? default(SeparatedSyntaxList<AttributeArgumentSyntax>))
        {
            if (argument.NameEquals != null) continue;
            if (argument.Expression is LiteralExpressionSyntax { Token.Value: string text }) return text;
        }

        return null;
    }

    private static string? NamedString(AttributeSyntax attribute, string name)
    {
        foreach (AttributeArgumentSyntax argument in attribute.ArgumentList?.Arguments
                     ?? default(SeparatedSyntaxList<AttributeArgumentSyntax>))
        {
            if (argument.NameEquals?.Name.Identifier.Text != name) continue;
            if (argument.Expression is LiteralExpressionSyntax { Token.Value: string text }) return text;
        }

        return null;
    }

    private static bool NamedBool(AttributeSyntax attribute, string name)
    {
        foreach (AttributeArgumentSyntax argument in attribute.ArgumentList?.Arguments
                     ?? default(SeparatedSyntaxList<AttributeArgumentSyntax>))
        {
            if (argument.NameEquals?.Name.Identifier.Text != name) continue;
            return argument.Expression.IsKind(SyntaxKind.TrueLiteralExpression);
        }

        return false;
    }

    /// <summary>C# 字符串字面量（参数名 / 键都要当字面量拼进生成代码）。</summary>
    private static string Literal(string text) =>
        "\"" + (text ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
}

/// <summary>一次解析结果里「入口要用的参数」这个视图（编辑器 / 校验器共用）。</summary>
internal static class ScriptSignatureExtensions
{
    /// <summary>入口参数；入口不存在时返回空。</summary>
    public static IReadOnlyList<ScriptParam> EntryParams(this ScriptSignature signature) =>
        signature.Entry?.Params ?? Array.Empty<ScriptParam>();
}
