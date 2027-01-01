using LTools.Core.Actions;
using LTools.Core.Scripting;
using LTools.Features.Script;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace LTools.Core.Ai;

/// <summary>
/// 脚本源码里会停下等人的调用：把 <c>lt</c> 调用翻成一步伪步骤，再交给 <see cref="HumanSteps"/> 判。
/// </summary>
/// <remarks>
/// <para>
/// 认三类写法：门面调用（<c>lt.Ui.Ask</c> / <c>lt.Ui.Form</c> …，成员表来自 <see cref="LtApiSurface"/>）、
/// <c>lt.Actions.RunStep("单元键", …)</c> 的字面量键，以及两者的字面量参数。
/// 单元键 / <c>mode</c> / <c>wait</c> 由变量拼出来时按「可能等人」处理。
/// </para>
/// <para>
/// 扫不到（按漏报处理，不猜）：包一层辅助方法再调、<c>lt.Actions.CallSub</c> / <c>lt.Actions.Call</c>
/// 这类跨动作的调用、非字面量的 <c>RunStep</c> 键。
/// </para>
/// <para>
/// 解析与成员识别沿用 <see cref="LtUsage"/>：同一棵 Roslyn 语法树、同一张 <c>lt</c> 成员表，不另起一套。
/// </para>
/// </remarks>
internal static class ScriptHumanSteps
{
    /// <summary>这个步骤的脚本里有没有会等人的调用；不是脚本步骤 / 源码读不到时返回 false（不判定）。</summary>
    public static bool IsHuman(Step step, string? resourceRoot)
    {
        string? source = Source(step, resourceRoot);
        if (string.IsNullOrWhiteSpace(source)) return false;

        foreach (InvocationExpressionSyntax call in LtUsage.Tree(source)
                     .DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (!LtUsage.TryMember(call, out string domain, out string member)) continue;
            LtMemberSpec? spec = LtApiSurface.Find(domain, member);
            if (spec == null) continue;   // 拼错的成员由 LtUsage 在 check 阶段报，这里不重复

            Step? pseudo = Pseudo(spec, call);
            if (pseudo != null && HumanSteps.IsHuman(pseudo)) return true;
        }

        return false;
    }

    /// <summary>
    /// 脚本步骤的源码：文件优先（读法同 <see cref="ScriptActionDocument.SourceOf"/>）；
    /// 文件缺失 / 路径是变量时返回 null，由「不判定」兜住，不抛错。
    /// </summary>
    private static string? Source(Step step, string? resourceRoot)
    {
        (string Text, string File) keys = step.Unit switch
        {
            "script.action" => ("source", "sourceFile"),
            "script.csharp" => ("code", "codeFile"),
            _ => ("", ""),
        };
        if (keys.Text.Length == 0) return null;

        if (step.In.TryGetValue(keys.File, out StepArg? file) && !file.IsEmpty)
        {
            string? path = ProgramWalker.LiteralText(step, keys.File)?.Trim();
            return string.IsNullOrEmpty(path) || path.Contains("${", StringComparison.Ordinal)
                ? null
                : UnitFile.TryRead(path, resourceRoot);
        }

        return ProgramWalker.LiteralText(step, keys.Text);
    }

    /// <summary>一个 <c>lt</c> 调用 → 伪步骤；看不出来是哪一步时返回 null。</summary>
    private static Step? Pseudo(LtMemberSpec spec, InvocationExpressionSyntax call)
    {
        // lt.Actions.RunStep 没有单元映射：键在参数里。
        if (spec.Unit == null) return RunStep(spec, call);

        if (!StepRegistry.Default.TryGet(spec.Unit, out IStepUnit unit))
            return new Step { Unit = spec.Unit };

        Step step = Defaults(unit);
        if (!string.IsNullOrWhiteSpace(spec.Operation) && unit.Spec.DeclaresOperations)
            step.In["operation"] = StepArg.FromText(spec.Operation);
        foreach (InputSpec input in unit.Spec.Inputs)
        {
            LtParamSpec? parameter = spec.Parameters.FirstOrDefault(item =>
                string.Equals(item.Name, input.Key, StringComparison.Ordinal));
            if (parameter == null) continue;

            // 门面参数与单元输入同名：给了实参用实参，没给用门面的默认值（如 lt.Screen.Capture 的 "screen"）。
            StepArg? arg = ArgumentOf(call, spec, parameter.Name) ?? DefaultOf(parameter);
            if (arg != null) step.In[input.Key] = arg;
        }

        return step;
    }

    /// <summary>
    /// <c>lt.Actions.RunStep("单元键", 参数)</c>：只认字面量键。参数对象能看懂就套进去，
    /// 看不懂（变量 / 其它构造）就把该单元的输入全标成「判不了」（可能等人）。
    /// <c>CallSub</c> / <c>Call</c> 跨动作，不递归。
    /// </summary>
    private static Step? RunStep(LtMemberSpec spec, InvocationExpressionSyntax call)
    {
        if (!string.Equals(spec.Domain, "Actions", StringComparison.Ordinal) ||
            !string.Equals(spec.Member, "RunStep", StringComparison.Ordinal)) return null;

        IReadOnlyList<ArgumentSyntax> arguments = call.ArgumentList.Arguments;
        if (arguments.Count == 0 || !IsTextLiteral(arguments[0].Expression, out string key)) return null;

        key = key.Trim();
        if (key.Length == 0) return null;
        if (!StepRegistry.Default.TryGet(key, out IStepUnit unit)) return new Step { Unit = key };

        Step step = Defaults(unit);
        ExpressionSyntax? inputs = arguments.Count > 1 ? arguments[1].Expression : null;
        if (inputs == null || inputs.IsKind(SyntaxKind.NullLiteralExpression)) return step;
        if (!Apply(step, inputs)) Dynamic(step, unit);
        return step;
    }

    /// <summary>伪步骤先带上单元声明的默认值（mode / wait 的缺省由声明说了算）。</summary>
    private static Step Defaults(IStepUnit unit)
    {
        var step = new Step { Unit = unit.Spec.Key };
        foreach (InputSpec input in unit.Spec.Inputs)
            if (input.Default != null) step.In[input.Key] = StepArg.FromValue(input.Default);
        return step;
    }

    /// <summary>参数对象看不懂：单元的全部输入按变量处理，条件型自然落到「可能等人」。</summary>
    private static void Dynamic(Step step, IStepUnit unit)
    {
        foreach (InputSpec input in unit.Spec.Inputs)
            step.In[input.Key] = StepArg.FromVar("?");
    }

    /// <summary>参数对象 → 伪步骤输入：匿名对象或 <c>["键"] = 值</c> 的字典初始化器。</summary>
    private static bool Apply(Step step, ExpressionSyntax expression)
    {
        if (expression is AnonymousObjectCreationExpressionSyntax anonymous)
        {
            foreach (AnonymousObjectMemberDeclaratorSyntax member in anonymous.Initializers)
            {
                string name = member.NameEquals?.Name.Identifier.Text
                              ?? (member.Expression as IdentifierNameSyntax)?.Identifier.Text
                              ?? "";
                if (name.Length == 0) return false;

                StepArg? value = Arg(member.Expression);
                if (value == null) step.In.Remove(name);
                else step.In[name] = value;
            }

            return true;
        }

        if (expression is ObjectCreationExpressionSyntax { Initializer: { } initializer })
        {
            foreach (ExpressionSyntax item in initializer.Expressions)
            {
                if (item is not AssignmentExpressionSyntax assignment ||
                    assignment.Left is not ImplicitElementAccessSyntax access ||
                    access.ArgumentList.Arguments.Count != 1 ||
                    !IsTextLiteral(access.ArgumentList.Arguments[0].Expression, out string key)) return false;

                StepArg? value = Arg(assignment.Right);
                if (value == null) step.In.Remove(key);
                else step.In[key] = value;
            }

            return true;
        }

        return false;
    }

    /// <summary>门面成员里同名的实参；没给返回 null。</summary>
    private static StepArg? ArgumentOf(InvocationExpressionSyntax call, LtMemberSpec spec, string name)
    {
        int positional = 0;
        foreach (ArgumentSyntax argument in call.ArgumentList.Arguments)
        {
            if (argument.NameColon is { } colon)
            {
                if (string.Equals(colon.Name.Identifier.Text, name, StringComparison.Ordinal))
                    return Arg(argument.Expression);
                continue;
            }

            if (positional < spec.Parameters.Count &&
                string.Equals(spec.Parameters[positional].Name, name, StringComparison.Ordinal))
                return Arg(argument.Expression);
            positional++;
        }

        return null;
    }

    /// <summary>
    /// 实参 → 伪步骤参数：字面量原样；动态表达式标成变量（判不了按可能等人）；
    /// <c>null</c> 返回 null（与 <see cref="LtInvoke.Run"/> 一样视为没给，走单元默认值）。
    /// </summary>
    private static StepArg? Arg(ExpressionSyntax expression)
    {
        if (expression is not LiteralExpressionSyntax literal) return StepArg.FromVar("?");
        if (literal.IsKind(SyntaxKind.NullLiteralExpression)) return null;
        if (literal.Token.Value is bool flag) return StepArg.FromBool(flag);
        if (literal.Token.Value is string text) return StepArg.FromText(text);
        return literal.Token.Value is null ? StepArg.FromVar("?") : StepArg.FromText(literal.Token.ValueText);
    }

    /// <summary>门面参数的默认值（源码里的真实值）；没有默认值 / null = 用单元默认值。</summary>
    private static StepArg? DefaultOf(LtParamSpec parameter)
    {
        if (!parameter.Optional || parameter.Variadic) return null;
        return parameter.ValueDefault switch
        {
            null or DBNull or System.Reflection.Missing => null,
            bool flag => StepArg.FromBool(flag),
            string text => StepArg.FromText(text),
            IFormattable formattable => StepArg.FromText(
                formattable.ToString(null, System.Globalization.CultureInfo.InvariantCulture)),
            _ => null,
        };
    }

    /// <summary>字符串字面量的值（<c>RunStep</c> 的单元键）。</summary>
    private static bool IsTextLiteral(ExpressionSyntax expression, out string text)
    {
        if (expression is LiteralExpressionSyntax literal &&
            literal.IsKind(SyntaxKind.StringLiteralExpression))
        {
            text = literal.Token.ValueText;
            return true;
        }

        text = "";
        return false;
    }
}
