using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace LTools.Features.Script;

/// <summary>
/// 把 Quicker 风格的 <c>Marshal.GetActiveObject(...)</c> 重写到 LTools 的 COM 辅助。
/// </summary>
/// <remarks>
/// <para>
/// 只在 <c>script.csharp</c> 打开；<c>script.dotnet</c> 的检查与运行都不走这套，
/// 免得编辑器检查通过、<c>dotnet run --file</c> 运行时却找不到方法。
/// </para>
/// <para>
/// 用 Roslyn 语法树而不是正则：字符串和注释里的同名文本不会被误改。
/// 和 Quicker 一样，<c>using static Marshal</c>、别名和反射查找不在兼容范围内。
/// </para>
/// </remarks>
internal static class ComSourceRewriter
{
    /// <summary>重写规则版本；进编译缓存键，规则变化后旧缓存自动失效。</summary>
    public const int Version = 1;

    private const string Helper = "global::LTools.Features.Script.ComInterop.GetActiveObject";

    public static string Rewrite(string? code)
    {
        string text = code ?? "";
        if (text.IndexOf("GetActiveObject", StringComparison.Ordinal) < 0) return text;

        try
        {
            SyntaxNode root = CSharpSyntaxTree.ParseText(text).GetRoot();
            return new Rewriter().Visit(root)?.ToFullString() ?? text;
        }
        catch
        {
            // 语法树都建不起来时保持原文，交给 Roslyn 报真正的语法错误。
            return text;
        }
    }

    private sealed class Rewriter : CSharpSyntaxRewriter
    {
        public override SyntaxNode? VisitInvocationExpression(InvocationExpressionSyntax node)
        {
            if (node.Expression is MemberAccessExpressionSyntax access
                && string.Equals(access.Name.Identifier.ValueText, "GetActiveObject", StringComparison.Ordinal)
                && IsMarshal(access.Expression))
            {
                ExpressionSyntax helper = SyntaxFactory.ParseExpression(Helper);
                return node.WithExpression(helper).WithTriviaFrom(node);
            }

            return base.VisitInvocationExpression(node);
        }

        private static bool IsMarshal(ExpressionSyntax expression)
        {
            string text = expression.ToString()
                .Replace("global::", "", StringComparison.Ordinal)
                .Trim();
            return text == "Marshal"
                   || text == "System.Runtime.InteropServices.Marshal";
        }
    }
}
