using LTools.Core.Actions;
using LTools.Core.Scripting;

namespace LTools.Features.Script;

/// <summary>
/// 脚本动作源码的读写与参数同步：编辑器内嵌视图与独立脚本窗口共用这一份，避免两套「代码是唯一真相」。
/// </summary>
/// <remarks>
/// 只操作一个普通 <c>script.action</c> 步骤，不新增动作模型；文件优先（<c>sourceFile</c> 有值时源码视图只读）。
/// </remarks>
internal static class ScriptActionDocument
{
    /// <summary>新建一份脚本动作程序（唯一一步，起始源码可跑）。</summary>
    /// <remarks>
    /// 不写 <c>permission</c> / <c>thread</c>：没填时运行期与校验期都按源码推断
    ///（界面代码 → `normal + ui`，其余 → `inherit + background`）。写死 `inherit` 会把
    ///「用户把模板换成自绘窗口」的脚本拦在 check 上。
    /// </remarks>
    public static ActionProgram NewProgram(string title, string? id = null)
    {
        var step = new Step { Unit = ActionShapes.ScriptUnitKey };
        step.In["source"] = StepArg.FromText(ActionShapes.ScriptTemplate);
        step.In["timeoutMs"] = StepArg.FromNumber(60_000);

        return new ActionProgram
        {
            Id = id ?? "",
            Name = title,
            Icon = "script",
            Steps = { step },
        };
    }

    /// <summary>当前源码：有 <c>sourceFile</c> 时读文件（变量路径读不了就退回内联源码）。</summary>
    public static string SourceOf(ActionProgram? program, string? resourceRoot)
    {
        Step? step = ActionShapes.ScriptStep(program);
        if (step == null) return "";

        string source = ProgramWalker.LiteralText(step, "source") ?? "";
        string? file = ProgramWalker.LiteralText(step, "sourceFile")?.Trim();
        if (!string.IsNullOrEmpty(file) && !file.Contains("${", StringComparison.Ordinal))
            source = UnitFile.TryRead(file, resourceRoot) ?? source;
        return source;
    }

    /// <summary>源码是否来自 <c>sourceFile</c>（来自文件时窗口只读，改代码请改文件）。</summary>
    public static bool IsFromFile(ActionProgram? program) =>
        ActionShapes.ScriptStep(program)?.In.TryGetValue("sourceFile", out StepArg? file) == true &&
        !file.IsEmpty;

    /// <summary>把编辑器里的源码写回步骤；来自文件或不是脚本动作时不动。</summary>
    public static bool WriteSource(ActionProgram? program, string? source)
    {
        Step? step = ActionShapes.ScriptStep(program);
        if (step == null || IsFromFile(program)) return false;

        string text = source ?? "";
        if (string.Equals(ProgramWalker.LiteralText(step, "source") ?? "", text, StringComparison.Ordinal))
            return false;

        step.In["source"] = StepArg.FromText(text);
        return true;
    }

    /// <summary>保存前调用：写回源码 + 按 Main 签名重建输入变量。返回签名（有错时窗口负责提示）。</summary>
    public static ScriptSignature Commit(ActionProgram? program, string? source, string? resourceRoot)
    {
        if (program == null) return ScriptSignature.Parse("");

        WriteSource(program, source);
        string text = SourceOf(program, resourceRoot);
        ScriptSignature signature = ScriptSignature.Parse(text);
        if (signature.Ok) ScriptParamsSync.Apply(program, signature);
        return signature;
    }

    /// <summary>检查 / 运行时使用的入口代码（在用户源码后追加一行调用）。</summary>
    public static string BuildCode(ActionProgram program, string? entry, string? resourceRoot)
    {
        string source = SourceOf(program, resourceRoot);
        ScriptSignature signature = ScriptSignature.Parse(source);
        return signature.Build(source, entry);
    }

    /// <summary>步骤上的文本参数（权限 / 线程 / 超时等）。</summary>
    public static string Arg(ActionProgram? program, string key) =>
        ActionShapes.ScriptStep(program) is { } step ? ProgramWalker.LiteralText(step, key) ?? "" : "";

    /// <summary>写步骤上的文本参数。</summary>
    public static void SetArg(ActionProgram? program, string key, string? value)
    {
        if (ActionShapes.ScriptStep(program) is { } step)
            step.In[key] = StepArg.FromText(value ?? "");
    }

    /// <summary>写步骤上的数字参数。</summary>
    public static void SetNumber(ActionProgram? program, string key, double value)
    {
        if (ActionShapes.ScriptStep(program) is { } step)
            step.In[key] = StepArg.FromNumber(value);
    }

    /// <summary>超时毫秒（0 / -1 = 不限制）。</summary>
    public static int TimeoutOf(ActionProgram? program, int fallback = 60_000)
    {
        string text = Arg(program, "timeoutMs").Trim();
        return double.TryParse(text, out double value) ? (int)Math.Round(value) : fallback;
    }
}
