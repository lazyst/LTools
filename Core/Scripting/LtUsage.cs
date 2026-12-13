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
    /// <summary>脚本源码的解析选项：脚本形态 + 最新语言版本（下面所有扫描共用）。</summary>
    private static readonly CSharpParseOptions ParseOptions =
        new(LanguageVersion.Latest, kind: SourceCodeKind.Script);

    /// <summary>按脚本口径解析源码，返回语法树根（<see cref="Check"/> / <see cref="CheckApi"/> 同一套选项）。</summary>
    internal static SyntaxNode Tree(string source) => CSharpSyntaxTree.ParseText(source, ParseOptions).GetRoot();

    /// <summary>扫描源码里的 <c>lt</c> 调用与已退役的 <c>ctx.</c> / <c>vars.</c>；没有问题时返回空。</summary>
    public static IReadOnlyList<LtIssue> Check(string? source)
    {
        if (string.IsNullOrWhiteSpace(source)) return Array.Empty<LtIssue>();

        var issues = new List<LtIssue>(Retired(source));
        issues.AddRange(CheckApi(source));
        return issues;
    }

    /// <summary>
    /// 已退役的脚本全局：<c>ctx.</c> / <c>vars.</c> 在 check 阶段直接报 error，并给精确替换。
    /// 退役报错文案本身是唯一允许出现这两个词的地方。
    /// </summary>
    public static IReadOnlyList<LtIssue> Retired(string? source)
    {
        if (string.IsNullOrWhiteSpace(source)) return Array.Empty<LtIssue>();

        SyntaxNode root = Tree(source);

        var issues = new List<LtIssue>();
        foreach (MemberAccessExpressionSyntax access in root.DescendantNodes().OfType<MemberAccessExpressionSyntax>())
        {
            if (access.Expression is not IdentifierNameSyntax identifier) continue;
            string name = identifier.Identifier.Text;
            if (name is not ("ctx" or "vars")) continue;
            issues.Add(Issue(identifier, "", Message(name, access.Name.Identifier.Text)));
        }

        // ctx?.Foo / vars?.Foo：条件访问没有 MemberAccess 节点，单独认一次。
        foreach (ConditionalAccessExpressionSyntax access in root.DescendantNodes().OfType<ConditionalAccessExpressionSyntax>())
        {
            if (access.Expression is not IdentifierNameSyntax identifier) continue;
            string name = identifier.Identifier.Text;
            if (name is not ("ctx" or "vars")) continue;
            string member = access.WhenNotNull is MemberBindingExpressionSyntax binding
                ? binding.Name.Identifier.Text
                : "";
            issues.Add(Issue(identifier, "", Message(name, member)));
        }

        return issues;
    }

    /// <summary>脚本里 <c>lt.&lt;域&gt;.&lt;成员&gt;</c> 的静态校验（不含退役全局）。</summary>
    public static IReadOnlyList<LtIssue> CheckApi(string? source)
    {
        if (string.IsNullOrWhiteSpace(source)) return Array.Empty<LtIssue>();

        var issues = new List<LtIssue>();
        SyntaxNode root = Tree(source);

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

        SyntaxNode root = Tree(source);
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

    /// <summary>识别 <c>lt.&lt;域&gt;.&lt;成员&gt;(…)</c> 这种三层调用（<c>lt.Fail</c> 算根域）。</summary>
    internal static bool TryMember(InvocationExpressionSyntax invocation, out string domain, out string member)
    {
        domain = "";
        member = "";

        if (invocation.Expression is not MemberAccessExpressionSyntax outer) return false;
        member = outer.Name.Identifier.Text;

        // lt.Fail(...)：根方法直接挂在 lt 上。
        if (outer.Expression is IdentifierNameSyntax root &&
            string.Equals(root.Identifier.Text, "lt", StringComparison.Ordinal))
        {
            domain = LTools.Features.Script.LtApiSurface.RootDomain;
            return true;
        }

        if (outer.Expression is not MemberAccessExpressionSyntax middle) return false;
        domain = middle.Name.Identifier.Text;

        return middle.Expression is IdentifierNameSyntax identifier &&
               string.Equals(identifier.Identifier.Text, "lt", StringComparison.Ordinal);
    }

    /// <summary>退役全局 → 精确替换（<c>ctx.RunUnit</c> → <c>lt.Actions.RunStep</c> 这种）。</summary>
    private static string Message(string retired, string member) =>
        $"{retired}.{member} 已退役：改用 {Replacement(retired, member)}；脚本只剩 lt";

    private static string Replacement(string retired, string member)
    {
        if (retired == "vars")
            return LTools.Features.Script.LtApiSurface.Find("Vars", member) != null
                ? $"lt.Vars.{member}"
                : "lt.Vars（没有这个成员；看 knowledge(name=\"api/vars\")）";

        return member switch
        {
            "RunUnit" => "lt.Actions.RunStep",
            "Call" or "CallSub" => "lt.Actions.CallSub",
            "CallAsync" => "lt.Actions.CallSub（异步写法已去掉，仍在脚本主线程调用）",
            "RunSpAsync" => "lt.Actions.RunStep（异步写法已去掉，仍在脚本主线程调用）",
            "ValueOf" => "lt.Vars.Get / Text / Number / Flag / Items（ValueOf 已去掉）",
            "Vars" => "lt.Vars",
            "StateGet" or "StateTryGet" => "lt.State.Get",
            "StateSet" or "StateSetText" => "lt.State.Set",
            "StateRemove" => "lt.State.Remove",
            "Log" => "lt.Log.Info",
            "Warn" => "lt.Log.Warn",
            "Error" => "lt.Log.Error",
            "Fail" => "lt.Fail",
            "CheckStop" => "lt.Stop.Check",
            "Token" => "lt.Stop.Token",
            "Cache" => "lt.Cache",
            "TempDir" => "lt.Files.TempDir",
            "FilesDir" => "lt.Files.ActionDir",
            "DataRoot" => "lt.Files.DataRoot",
            _ => "lt（看 knowledge(name=\"api\") 找对应成员）",
        };
    }

    private static LtIssue Issue(SyntaxNode node, string _, string message)
    {
        FileLinePositionSpan span = node.GetLocation().GetLineSpan();
        return new LtIssue(span.StartLinePosition.Line + 1, span.StartLinePosition.Character + 1, message);
    }
}
