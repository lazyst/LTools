using LTools.Core.Actions;

namespace LTools.Core.Ai;

/// <summary>
/// 公共子动作草稿的载体：暂存区里仍是 <see cref="ActionProgram"/>，但只允许子动作的形状。
/// </summary>
/// <remarks>
/// 子动作与动作同构（变量表带方向 + 步骤），草稿复用整套编辑器 / revision / history；
/// 只有写盘前归一化、试跑时构造测试程序两件事是本类独有的。
/// </remarks>
internal static class SubActionDraft
{
    /// <summary>把草稿内容转成子动作定义（id 由调用方给，通常是预留 id 或覆盖来源 id）。</summary>
    public static SubActionDef ToDef(ActionProgram program, string id)
    {
        ArgumentNullException.ThrowIfNull(program);

        var def = new SubActionDef
        {
            Id = (id ?? "").Trim(),
            Name = program.Name ?? "",
            Icon = program.Icon ?? "",
            Description = program.Description ?? "",
        };

        foreach (VariableDef variable in program.Variables) def.Variables.Add(variable.Clone());
        foreach (Step step in program.Steps) def.Steps.Add(step.Clone());
        return def;
    }

    /// <summary>把子动作定义转成草稿载体；只搬定义，素材由调用方复制。</summary>
    public static ActionProgram ToProgram(SubActionDef def, string id)
    {
        ArgumentNullException.ThrowIfNull(def);

        var program = new ActionProgram
        {
            Id = (id ?? def.Id ?? "").Trim(),
            Name = def.Name ?? "",
            Icon = def.Icon ?? "",
            Description = def.Description ?? "",
        };

        foreach (VariableDef variable in def.Variables) program.Variables.Add(variable.Clone());
        foreach (Step step in def.Steps) program.Steps.Add(step.Clone());
        return program;
    }

    /// <summary>写盘前归一化：固定 id、常驻标记、值守 / 再次运行策略、动作内子动作，避免 agent 写错形状。</summary>
    public static void Normalize(ActionProgram program, string id)
    {
        ArgumentNullException.ThrowIfNull(program);
        program.Id = (id ?? "").Trim();
        program.Resident = false;
        program.AllowMultipleInstances = false;
        program.Restart = RestartMode.off;
        program.RestartBackoffMs = ActionProgram.DefaultRestartBackoffMs;
        program.OnRepeat = ResidentRepeat.notify;
        program.OnRepeatAction = "";
        program.SubActions.Clear();
    }

    public static IReadOnlyList<string> InputKeys(SubActionDef def) =>
        Keys(def, VariableDirection.input);

    public static IReadOnlyList<string> OutputKeys(SubActionDef def) =>
        Keys(def, VariableDirection.output);

    private static IReadOnlyList<string> Keys(SubActionDef def, VariableDirection direction) =>
        def.Variables
            .Where(v => v.Direction == direction)
            .Select(v => (v.Key ?? "").Trim())
            .Where(k => k.Length > 0)
            .ToList();

    /// <summary>
    /// 构造一次试跑用的程序：直接跑子动作的步骤，输入写成变量默认值，
    /// 自己放进 <c>SubActions</c> 让自调用命中草稿；顶层执行时配合
    /// <see cref="ActionRunOptions.AllowReturn"/> 让 <c>flow.return</c> 正常结束。
    /// </summary>
    public static ActionProgram BuildTestProgram(SubActionDef def,
        IReadOnlyDictionary<string, Value>? inputs = null, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(def);

        var program = new ActionProgram
        {
            Id = def.Id ?? "",
            Name = string.IsNullOrWhiteSpace(name) ? def.Name : name,
            Icon = def.Icon ?? "",
            Description = def.Description ?? "",
        };

        foreach (VariableDef declared in def.Variables)
        {
            VariableDef copy = declared.Clone();
            if (inputs != null && copy.Direction == VariableDirection.input &&
                inputs.TryGetValue(copy.Key, out Value? value))
                copy.Default = value;
            program.Variables.Add(copy);
        }

        foreach (Step step in def.Steps) program.Steps.Add(step.Clone());

        // 自调用优先命中这份草稿；空 id 不会出现在合法定义里，防御一下。
        string id = (def.Id ?? "").Trim();
        if (id.Length > 0) program.SubActions.Add(def.Clone());
        return program;
    }

    /// <summary>子动作草稿校验：结构 + 变量方向 + 输出赋值 + 成环，图片按草稿 files/ 检查。</summary>
    public static ActionValidationResult Validate(ActionProgram program, string id, string? revision,
        string? resourceRoot)
    {
        SubActionDef def = ToDef(program, id);
        return ActionValidator.ValidateSubAction(def, revision, resourceRoot, draftCheck: true);
    }
}
