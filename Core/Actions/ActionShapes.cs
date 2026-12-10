namespace LTools.Core.Actions;

/// <summary>
/// 动作形态：由程序自身派生，不落盘。
/// </summary>
/// <remarks>
/// 脚本动作不是第二种动作模型：整个动作只有一个 <c>script.action</c> 步骤时，源码就是动作。
/// 这个判断只在这里写一次，编辑器 / 校验 / MCP / 知识包都消费它；动作文件里没有 shape 字段。
/// </remarks>
public enum ActionShape
{
    /// <summary>普通步骤（含简单动作、键鼠回放）。</summary>
    steps,

    /// <summary>脚本动作：唯一一步是 <c>script.action</c>。</summary>
    script,
}

/// <summary>动作形态的派生规则（唯一一处）。</summary>
public static class ActionShapes
{
    /// <summary>脚本动作的动作单元键。</summary>
    public const string ScriptUnitKey = "script.action";

    /// <summary>新建脚本动作时的起始源码：取选区 → 判空提示 → 写一行到动作数据目录。</summary>
    public const string ScriptTemplate = """
        string Main()
        {
            var text = lt.Selection.GetText();
            if (string.IsNullOrWhiteSpace(text))
            {
                lt.Ui.Notify("没有选中文本");
                return "";
            }

            var file = System.IO.Path.Combine(lt.Files.ActionDataDir(), "records.md");
            lt.Files.AppendLines(file, new[] { lt.Text.MarkdownRow(DateTime.Now.ToString("yyyy-MM-dd HH:mm"), text) });
            return text;
        }
        """;

    /// <summary>派生形态；<c>null</c> 程序按普通步骤处理。</summary>
    public static ActionShape Of(ActionProgram? program) =>
        program is { Steps.Count: 1 } &&
        string.Equals(program.Steps[0].Unit, ScriptUnitKey, StringComparison.OrdinalIgnoreCase)
            ? ActionShape.script
            : ActionShape.steps;

    /// <summary>是否脚本动作。</summary>
    public static bool IsScript(ActionProgram? program) => Of(program) == ActionShape.script;

    /// <summary>脚本步骤；不是脚本动作时返回 <c>null</c>。</summary>
    public static Step? ScriptStep(ActionProgram? program) =>
        IsScript(program) ? program!.Steps[0] : null;
}
