using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace LTools.Core.Scripting;

/// <summary>一条 <c>lt</c> 静态诊断（行 / 列都是 1 基）。</summary>
internal sealed record LtIssue(int Line, int Column, string Message, bool Blocking = true);

/// <summary>
/// <c>lt.&lt;域&gt;.&lt;成员&gt;</c> 的语法树静态校验：未知域 / 成员 / 参数在编译前报 error。
/// </summary>
/// <remarks>
/// 只做语法树 + 成员表（够快、不建语义模型）；变量拼出来的成员名仍靠运行期。
/// 成员表来自 <see cref="LTools.Features.Script.LtApiSurface"/>，文档与校验不会各写一份。
/// </remarks>
internal static class LtUsage
{
    /// <summary>扫描源码里的 <c>lt</c> 调用；没有问题时返回空。</summary>
    public static IReadOnlyList<LtIssue> Check(string? source)
    {
        if (string.IsNullOrWhiteSpace(source)) return Array.Empty<LtIssue>();

        var issues = new List<LtIssue>();
        SyntaxNode root = CSharpSyntaxTree.ParseText(source,
            new CSharpParseOptions(LanguageVersion.Latest, kind: SourceCodeKind.Script)).GetRoot();

        foreach (InvocationExpressionSyntax invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (!TryMember(invocation, out string domain, out string member)) continue;

            var spec = LTools.Features.Script.LtApiSurface.Find(domain, member);
            if (spec == null)
            {
                var domains = LTools.Features.Script.LtApiSurface.Domains
                    .Contains(domain, StringComparer.Ordinal);
                if (!domains)
                {
                    issues.Add(Issue(invocation, domain, $"lt 没有「{domain}」域；可用 "
                        + string.Join(" / ", LTools.Features.Script.LtApiSurface.Domains)));
                    continue;
                }

                var candidates = LTools.Features.Script.LtApiSurface.Suggest(domain, member);
                issues.Add(Issue(invocation, member,
                    $"lt.{domain} 没有成员「{member}」" +
                    (candidates.Count > 0 ? "；最近的是 " + string.Join(" / ", candidates) : "")));
                continue;
            }

            ValidateArguments(invocation, spec, issues);
        }

        return issues;
    }

    /// <summary>源码里用到的域 → 该补的契约页（<c>api/selection</c> …），按首次出现顺序。</summary>
    public static IReadOnlyList<string> ContractsOf(string? source)
    {
        if (string.IsNullOrWhiteSpace(source)) return Array.Empty<string>();

        SyntaxNode root = CSharpSyntaxTree.ParseText(source,
            new CSharpParseOptions(LanguageVersion.Latest, kind: SourceCodeKind.Script)).GetRoot();
        var result = new List<string>();
        foreach (InvocationExpressionSyntax invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (!TryMember(invocation, out string domain, out _)) continue;
            string contract = "api/" + domain.ToLowerInvariant();
            if (!result.Contains(contract, StringComparer.OrdinalIgnoreCase)) result.Add(contract);
        }

        return result;
    }

    private static void ValidateArguments(
        InvocationExpressionSyntax invocation, LTools.Features.Script.LtMemberSpec spec, List<LtIssue> issues)
    {
        var parameters = spec.Parameters;
        var byName = parameters.ToDictionary(parameter => parameter.Name, StringComparer.Ordinal);
        int positional = 0;
        bool variadic = parameters.Any(parameter => parameter.Variadic);
        var satisfied = new HashSet<string>(StringComparer.Ordinal);

        foreach (ArgumentSyntax argument in invocation.ArgumentList.Arguments)
        {
            string? named = argument.NameColon?.Name.Identifier.Text;
            if (named == null)
            {
                if (positional < parameters.Count) satisfied.Add(parameters[positional].Name);
                positional++;
                continue;
            }

            if (!byName.ContainsKey(named))
            {
                issues.Add(Issue(argument, named,
                    $"lt.{spec.Domain}.{spec.Member} 没有参数「{named}」；可用 "
                    + (parameters.Count == 0
                        ? "（无参数）"
                        : string.Join(" / ", parameters.Select(parameter => parameter.Name)))));
                continue;
            }

            satisfied.Add(named);
        }

        if (positional > parameters.Count && !variadic)
        {
            issues.Add(Issue(invocation, spec.Member,
                $"lt.{spec.Domain}.{spec.Member} 最多 {parameters.Count} 个位置参数（给了 {positional} 个）"));
        }

        List<LTools.Features.Script.LtParamSpec> required = parameters
            .Where(parameter => !parameter.Optional && !parameter.Variadic).ToList();
        int satisfiedRequired = required.Count(parameter => satisfied.Contains(parameter.Name));
        if (satisfiedRequired < required.Count && !variadic)
        {
            issues.Add(Issue(invocation, spec.Member,
                $"lt.{spec.Domain}.{spec.Member} 至少要 {required.Count} 个参数（给了 {satisfiedRequired} 个）：{spec.Signature}"));
        }
    }

    /// <summary>识别 <c>lt.&lt;域&gt;.&lt;成员&gt;(…)</c> 这种三层调用。</summary>
    private static bool TryMember(InvocationExpressionSyntax invocation, out string domain, out string member)
    {
        domain = "";
        member = "";

        if (invocation.Expression is not MemberAccessExpressionSyntax outer) return false;
        member = outer.Name.Identifier.Text;

        if (outer.Expression is not MemberAccessExpressionSyntax middle) return false;
        domain = middle.Name.Identifier.Text;

        return middle.Expression is IdentifierNameSyntax identifier &&
               string.Equals(identifier.Identifier.Text, "lt", StringComparison.Ordinal);
    }

    private static LtIssue Issue(SyntaxNode node, string _, string message)
    {
        FileLinePositionSpan span = node.GetLocation().GetLineSpan();
        return new LtIssue(span.StartLinePosition.Line + 1, span.StartLinePosition.Character + 1, message);
    }
}
