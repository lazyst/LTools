using System.Reflection;

namespace LTools.Features.Script;

/// <summary>一个 <c>lt</c> 成员的声明（参数 / 单元键 / 文档）。</summary>
/// <param name="Default">可选参数的渲染默认值：值为 <c>null</c> 时写 null，否则是能编译的字面量。</param>
/// <param name="CanBeNull">类型可空（引用类型或 <see cref="Nullable{T}"/>）。</param>
/// <param name="ValueDefault">源码里的默认值（引用类型也保留，如 <c>string mode = "screen"</c>）；签名渲染仍按 <paramref name="Default"/>。</param>
public sealed record LtParamSpec(
    string Name,
    string Type,
    bool Optional,
    bool Variadic,
    string? Default = null,
    bool CanBeNull = false,
    object? ValueDefault = null);

/// <summary>一个 <c>lt</c> 成员的只读描述；知识包与静态校验都从这里取，避免两份表。</summary>
public sealed record LtMemberSpec(
    string Domain,
    string Member,
    string Signature,
    string? Unit,
    string Summary,
    string Returns,
    IReadOnlyList<LtParamSpec> Parameters)
{
    /// <summary>映射到模块单元的操作键；旧式单元或纯函数成员为空。</summary>
    public string? Operation { get; init; }

    /// <summary>文档里的一行：<c>ReadText(string path, string? encoding = null) → string</c>。</summary>
    public string Line => $"{Signature} → {Returns}";

    /// <summary>该读哪份契约：<c>api/&lt;域&gt;</c>。</summary>
    public string Doc => "api/" + Domain.ToLowerInvariant();
}

/// <summary>
/// <c>lt</c> 的成员表：反射 <see cref="LtRoot"/> 的域属性、根方法与 <see cref="LtUnitAttribute"/>。
/// </summary>
/// <remarks>
/// 这是文档与静态校验的唯一数据源；<c>LtApiSuite</c> 断言「表 ↔ 注册表」「表 ↔ 方法」「表 ↔ 文档」三边一致。
/// </remarks>
public static class LtApiSurface
{
    /// <summary>根方法（直接挂在 <c>lt</c> 上，如 <c>lt.Fail</c>）的虚拟域名。</summary>
    public const string RootDomain = "Root";

    /// <summary>域在文档与索引里的固定顺序（与 <see cref="LtRoot"/> 的属性顺序一致，根方法在最后）。</summary>
    public static readonly IReadOnlyList<string> Domains = new[]
    {
        "Vars", "Log", "Stop", "Cache",
        "Selection", "Clipboard", "Files", "Ui", "Window", "Apps", "Screen", "Text", "Notes", "State", "Data", "Actions",
        RootDomain,
    };

    private static readonly Lazy<IReadOnlyList<LtMemberSpec>> LazyMembers = new(Build, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>全部成员（按域顺序、域内按源码声明顺序）。</summary>
    public static IReadOnlyList<LtMemberSpec> Members => LazyMembers.Value;

    /// <summary>某个域的成员；未知域返回空。</summary>
    public static IReadOnlyList<LtMemberSpec> Of(string? domain) =>
        Members.Where(member => string.Equals(member.Domain, (domain ?? "").Trim(), StringComparison.OrdinalIgnoreCase))
            .ToList();

    /// <summary>按域 + 成员找一个；找不到返回 null。</summary>
    public static LtMemberSpec? Find(string? domain, string? member) =>
        Members.FirstOrDefault(spec =>
            string.Equals(spec.Domain, (domain ?? "").Trim(), StringComparison.OrdinalIgnoreCase) &&
            string.Equals(spec.Member, (member ?? "").Trim(), StringComparison.Ordinal));

    /// <summary>未知成员时给最近 3 个候选（先按前缀，再按编辑距离）。</summary>
    public static IReadOnlyList<string> Suggest(string? domain, string? member)
    {
        string text = (member ?? "").Trim();
        var names = Of(domain).Select(spec => spec.Member).ToList();
        if (names.Count == 0) return Array.Empty<string>();

        return names
            .Select(name => (Name: name, Score: Distance(text, name)))
            .OrderBy(pair => pair.Score)
            .ThenBy(pair => pair.Name, StringComparer.Ordinal)
            .Take(3)
            .Select(pair => pair.Name)
            .ToList();
    }

    private static IReadOnlyList<LtMemberSpec> Build()
    {
        var result = new List<LtMemberSpec>();
        var byName = typeof(LtRoot).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .ToDictionary(property => property.Name, StringComparer.Ordinal);

        foreach (string domain in Domains)
        {
            Type? type = domain == RootDomain
                ? typeof(LtRoot)
                : byName.TryGetValue(domain, out PropertyInfo? domainProperty) ? domainProperty.PropertyType : null;
            if (type == null) continue;

            foreach (MethodInfo method in type
                         .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                         .OrderBy(method => method.MetadataToken))
            {
                LtUnitAttribute? attribute = method.GetCustomAttribute<LtUnitAttribute>();
                if (attribute == null) continue;

                IReadOnlyList<LtParamSpec> parameters = method.GetParameters()
                    .Select(parameter => new LtParamSpec(
                        parameter.Name ?? "",
                        Pretty(parameter.ParameterType),
                        parameter.HasDefaultValue || parameter.IsOptional,
                        parameter.GetCustomAttribute<ParamArrayAttribute>() != null,
                        parameter.HasDefaultValue || parameter.IsOptional
                            ? DefaultOf(parameter.ParameterType, parameter.DefaultValue)
                            : null,
                        CanBeNull(parameter.ParameterType),
                        parameter.HasDefaultValue ? parameter.DefaultValue : null))
                    .ToList();

                string signature = method.Name + "(" + string.Join(", ", parameters.Select(Format)) + ")";
                result.Add(new LtMemberSpec(
                    domain,
                    method.Name,
                    signature,
                    string.IsNullOrWhiteSpace(attribute.Unit) ? null : attribute.Unit,
                    attribute.Summary,
                    string.IsNullOrWhiteSpace(attribute.Returns) ? Pretty(method.ReturnType) : attribute.Returns,
                    parameters)
                {
                    Operation = string.IsNullOrWhiteSpace(attribute.Operation) ? null : attribute.Operation,
                });
            }

            // 无参属性（lt.Files.TempDir / lt.Stop.Token）：签名为属性名，参数为空。
            foreach (PropertyInfo memberProperty in type
                         .GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                         .OrderBy(property => property.MetadataToken))
            {
                LtUnitAttribute? attribute = memberProperty.GetCustomAttribute<LtUnitAttribute>();
                if (attribute == null) continue;

                result.Add(new LtMemberSpec(
                    domain,
                    memberProperty.Name,
                    memberProperty.Name,
                    string.IsNullOrWhiteSpace(attribute.Unit) ? null : attribute.Unit,
                    attribute.Summary,
                    string.IsNullOrWhiteSpace(attribute.Returns) ? Pretty(memberProperty.PropertyType) : attribute.Returns,
                    Array.Empty<LtParamSpec>())
                {
                    Operation = string.IsNullOrWhiteSpace(attribute.Operation) ? null : attribute.Operation,
                });
            }
        }

        return result;
    }

    private static string Format(LtParamSpec parameter)
    {
        string prefix = parameter.Variadic ? "params " : "";
        string suffix = parameter.Optional && !parameter.Variadic
            ? " = " + (parameter.Default ?? "null")
            : "";
        return prefix + parameter.Type + " " + parameter.Name + suffix;
    }

    /// <summary>引用类型与 <c>Nullable&lt;T&gt;</c> 才能写 <c>= null</c>。</summary>
    internal static bool CanBeNull(Type type)
    {
        if (type.IsByRef) type = type.GetElementType() ?? type;
        return !type.IsValueType || Nullable.GetUnderlyingType(type) != null;
    }

    /// <summary>
    /// 可选参数的渲染默认值：可空类型一律 <c>null</c>（门面把 null 当「用单元默认值」）；
    /// 值类型写真实字面量，没有默认值时写 <c>default</c>。
    /// </summary>
    private static string? DefaultOf(Type type, object? value)
    {
        if (CanBeNull(type)) return null;
        if (value == null || value == DBNull.Value || value == System.Reflection.Missing.Value) return "default";

        return value switch
        {
            bool flag => flag ? "true" : "false",
            string text => "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"",
            char character => "'" + character.ToString().Replace("\\", "\\\\").Replace("'", "\\'") + "'",
            double number => number.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
            float number => number.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "f",
            decimal number => number.ToString(System.Globalization.CultureInfo.InvariantCulture) + "m",
            IFormattable formattable => formattable.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
            _ => value.ToString() ?? "default",
        };
    }

    private static string Pretty(Type type)
    {
        if (type.IsByRef) type = type.GetElementType() ?? type;
        if (type.IsArray) return Pretty(type.GetElementType() ?? typeof(object)) + "[]";

        Type? nullable = Nullable.GetUnderlyingType(type);
        if (nullable != null) return Pretty(nullable) + "?";

        if (type.IsGenericType)
        {
            string name = type.Name[..type.Name.IndexOf('`')];
            string args = string.Join(", ", type.GetGenericArguments().Select(Pretty));
            return name switch
            {
                "IEnumerable" or "IReadOnlyList" or "List" => "IReadOnlyList<" + args + ">",
                _ => name + "<" + args + ">",
            };
        }

        return type.Name switch
        {
            "String" => "string",
            "Boolean" => "bool",
            "Int32" => "int",
            "Int64" => "long",
            "Double" => "double",
            "Object" => "object",
            "Void" => "void",
            _ => type.Name,
        };
    }

    private static int Distance(string left, string right)
    {
        if (left.Length == 0) return right.Length;
        if (right.Length == 0) return left.Length;

        var previous = new int[right.Length + 1];
        var current = new int[right.Length + 1];
        for (int j = 0; j <= right.Length; j++) previous[j] = j;

        for (int i = 1; i <= left.Length; i++)
        {
            current[0] = i;
            for (int j = 1; j <= right.Length; j++)
            {
                int cost = char.ToLowerInvariant(left[i - 1]) == char.ToLowerInvariant(right[j - 1]) ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
            }

            (previous, current) = (current, previous);
        }

        return previous[right.Length];
    }
}
