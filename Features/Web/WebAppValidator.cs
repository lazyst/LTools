using LTools.Core.Actions;
using LTools.Core.Web;

namespace LTools.Features.Web;

/// <summary>
/// <c>ui.web</c> 的静态检查：HTML 片段要过指令白名单、事件表要能解析、<c>sub:</c> 要能在动作里找到。
/// </summary>
/// <remarks>
/// <para>
/// 只查字面量——变量拼出来的到运行期才知道（运行期注册应用时会再解析一次，失败就是这一步失败）。
/// 校验和运行期共用 <see cref="WebAppDefinition.TryParse"/>，不写第二套规则：两边规则一旦分叉，
/// 就会出现「编辑器说没问题、跑起来报错」。
/// </para>
/// <para>
/// <c>action:</c> 的目标只查写法，不查动作是否存在：动作库不是校验器的入参，运行期提交前会再查一次。
/// </para>
/// </remarks>
internal static class WebAppValidator
{
    public static void Validate(Step step, string path, string label,
        Func<string, SubActionDef?>? resolveSubAction, List<ActionIssue> issues)
    {
        // close 模式只按 key 关应用，不需要 HTML。
        string? mode = ProgramWalker.LiteralText(step, "mode")?.Trim().ToLowerInvariant();
        string? key = ProgramWalker.LiteralText(step, "key")?.Trim();
        if (!string.IsNullOrEmpty(key) && !WebSettings.IsAppKey(key))
        {
            issues.Add(new ActionIssue($"{path}/in/key", label, step.Unit, "key",
                $"应用 key「{key}」不合法：只能用字母、数字、下划线和连字符（最长 64）",
                IssueSeverity.error));
        }

        if (mode == "close") return;

        if (!step.In.TryGetValue("ui", out StepArg? arg) || arg.Kind != StepArgKind.literal)
        {
            if (step.In.ContainsKey("ui"))
            {
                issues.Add(new ActionIssue($"{path}/in/ui", label, step.Unit, "ui",
                    "HTML 不是字面量，静态校验不了（运行期会按实际内容解析）", IssueSeverity.warning));
            }
            else
            {
                issues.Add(new ActionIssue($"{path}/in/ui", label, step.Unit, "ui",
                    "ui.web 需要一段 HTML 片段（只写 body 里的部分）", IssueSeverity.error));
            }

            return;
        }

        string html = arg.Literal.AsText();
        if (!WebAppDefinition.TryParse(html, out WebAppDefinition? definition, out IReadOnlyList<string> parseIssues))
        {
            foreach (string problem in parseIssues)
                issues.Add(new ActionIssue($"{path}/in/ui", label, step.Unit, "ui", problem, IssueSeverity.error));
            return;
        }

        var reported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string id in WebAppDefinition.SubReferences(html))
        {
            if (!reported.Add(id)) continue;
            if (resolveSubAction == null)
            {
                if (SubActionStore.Load(id) != null) continue;
            }
            else if (resolveSubAction(id) != null)
            {
                continue;
            }

            issues.Add(new ActionIssue($"{path}/in/ui", label, step.Unit, "ui",
                $"页面里引用了 sub:{id}，但动作里没有这个子动作", IssueSeverity.error));
        }

        if (definition!.EventCount == 0)
        {
            issues.Add(new ActionIssue($"{path}/in/ui", label, step.Unit, "ui",
                "页面里没有任何 data-lt-event：这个应用打开后什么都做不了", IssueSeverity.warning));
        }
    }
}
