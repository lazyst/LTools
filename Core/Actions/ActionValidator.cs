using System.Text.RegularExpressions;
using LTools.Core.Running;
using LTools.Core.Storage;
using LTools.Features;
using LTools.Features.Panel;
using LTools.Features.UserUi;

namespace LTools.Core.Actions;

/// <summary>问题级别：<see cref="error"/> 会让动作跑不起来，<see cref="warning"/> 只是提醒。</summary>
internal enum IssueSeverity
{
    error,
    warning,
}

/// <summary>
/// 一个静态校验问题。位置用引擎现成的步骤路径与人话标签（<c>#3 · 满足时 › 第 1 个</c>），
/// 与试运行轨迹 / 失败提示同一套规则，不再另造「第几步」。
/// <paramref name="Line"/> 是脚本源码里的行号（1 起）：只有脚本问题给，步骤问题按步骤路径定位。
/// </summary>
internal sealed record ActionIssue(
    string Path,
    string Label,
    string Unit,
    string Key,
    string Message,
    IssueSeverity Severity,
    int? Line = null);

/// <summary>一次静态校验的结果（照 Quicker 的 check 回执：可运行性 + 精确定位 + revision）。</summary>
internal sealed class ActionValidationResult
{
    public string? Revision { get; init; }

    public IReadOnlyList<ActionIssue> Issues { get; init; } = Array.Empty<ActionIssue>();

    /// <summary>没有 error 级问题就认为可以运行（warning 不拦）。</summary>
    public bool Ok => Issues.All(i => i.Severity != IssueSeverity.error);

    public int Errors => Issues.Count(i => i.Severity == IssueSeverity.error);

    public int Warnings => Issues.Count(i => i.Severity == IssueSeverity.warning);
}

/// <summary>
/// 动作静态校验器：AI 写出来的草稿「敢不敢用」的答案，也是编辑器里「校验」按钮的唯一实现。
/// </summary>
/// <remarks>
/// <para>
/// 规则来自 <see cref="UnitSpec"/> 的机器可读元数据（不是另写一份 YAML）：未知动作单元 / 未知参数、
/// 必填缺失（只对 <see cref="VisibleWhen"/> 判定为可见的参数，与引擎 / 参数对话框同一条规则）、
/// 字面量类型、枚举值、变量引用、条件运算符 / 正则、子动作引用、键鼠回放数据、预算。
/// </para>
/// <para>
/// 校验器<b>不执行</b>动作，也不做会阻塞的事（子动作只读文件）。
/// </para>
/// </remarks>
internal static class ActionValidator
{
    /// <summary>步骤数超过这个值就提醒（运行时上限是 10 万，这里只是「这个动作太大了」）。</summary>
    private const int LargeStepCount = 500;

    /// <summary>嵌套深度提醒阈值（子动作递归上限见 <see cref="ActionEngine.MaxSubActionDepth"/>）。</summary>
    private const int DeepNesting = 8;

    /// <summary>未知参数的报错文案：步骤校验与脚本里的 <c>lt.Actions.RunStep</c> 共用一份。</summary>
    internal static string UnknownInputMessage(UnitSpec spec, string key) =>
        $"「{spec.Name}」没有参数「{key}」（检查拼写）";

    /// <summary>
    /// 校验一个动作体。
    /// </summary>
    /// <param name="revision">内容修订号（草稿 check 用；编辑器传 null）。</param>
    /// <param name="resourceRoot">
    /// 图片资源根：草稿是 <c>staging/&lt;id&gt;/files</c>，正式动作是 <c>actions/&lt;id&gt;/files</c>；
    /// null = 按数据根解析。动作里的 <c>files/x.png</c> 与裸文件名都先在这里找。
    /// </param>
    /// <param name="draftCheck">
    /// 草稿验收（check / promote）：图片**必须**在资源根里（否则采纳后会指向不存在的文件）；
    /// 编辑器校验传 false，找不到只报 warning（可能引用共享模板或用户素材）。
    /// </param>
    public static ActionValidationResult Validate(ActionProgram? program, string? revision = null,
        string? resourceRoot = null, bool draftCheck = false)
    {
        if (program == null)
            return ValidateCore(null, revision, resourceRoot, draftCheck, allowReturn: false,
                allowTargetIcon: true, resolveSubAction: null);

        Func<string, SubActionDef?> resolve = LocalResolver(program, DraftSubActions.IsDraftRoot(resourceRoot));
        var issues = new List<ActionIssue>();
        issues.AddRange(ValidateCore(program, revision, resourceRoot, draftCheck, allowReturn: false,
            allowTargetIcon: true, resolveSubAction: resolve).Issues);
        issues.AddRange(ValidateLocalSubActions(program, revision, resourceRoot, draftCheck, resolve));

        return new ActionValidationResult { Revision = revision, Issues = issues };
    }

    /// <summary>动作内子动作优先、再查暂存区的子动作草稿、最后查全局的解析器；校验与运行共用同一套顺序。</summary>
    /// <param name="allowDrafts">
    /// 这次校验的是暂存区里的草稿：草稿子动作（未采纳）也算数，且优先于同 id 的正式版。
    /// 正式动作传 false，永远只看正式库。
    /// </param>
    internal static Func<string, SubActionDef?> LocalResolver(ActionProgram program, bool allowDrafts = false)
    {
        ArgumentNullException.ThrowIfNull(program);

        return id =>
        {
            string key = (id ?? "").Trim();
            if (key.Length == 0) return null;

            foreach (var local in program.SubActions)
            {
                if (string.Equals((local.Id ?? "").Trim(), key, StringComparison.OrdinalIgnoreCase))
                    return local;
            }

            if (allowDrafts && DraftSubActions.TryLoad(key) is { } draft) return draft.Def;
            return SubActionStore.Load(key);
        };
    }

    /// <summary>按动作内子动作逐个校验；id 必须非空且在同一动作内唯一。</summary>
    private static List<ActionIssue> ValidateLocalSubActions(ActionProgram program, string? revision,
        string? resourceRoot, bool draftCheck, Func<string, SubActionDef?> resolve)
    {
        var issues = new List<ActionIssue>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var sub in program.SubActions)
        {
            string id = (sub.Id ?? "").Trim();
            if (id.Length == 0)
            {
                issues.Add(new ActionIssue("/subActions", "动作内子动作", "", "id",
                    "动作内子动作缺少 id（本地用 slug，如 print）", IssueSeverity.error));
                continue;
            }

            if (!seen.Add(id))
            {
                issues.Add(new ActionIssue("/subActions", "动作内子动作", "", id,
                    $"动作内子动作「{id}」重复（同一动作内 id 必须唯一）", IssueSeverity.error));
                continue;
            }

            string name = (sub.Name ?? "").Trim();
            if (name.Length > 0)
            {
                if (names.TryGetValue(name, out string? other))
                {
                    issues.Add(new ActionIssue("/subActions", "动作内子动作", "", name,
                        $"动作内子动作「{other}」与「{id}」同名（{name}）：ui.xaml 按名字引用时会报歧义，" +
                        "请改名或改用 id", IssueSeverity.warning));
                }
                else
                {
                    names[name] = id;
                }
            }

            issues.AddRange(ValidateSubActionCore(sub, revision, resourceRoot, draftCheck, resolve, program).Issues);
        }

        return issues;
    }

    /// <summary>
    /// 校验一个子动作定义（写盘前 / AI 写入前）：动作那一套规则，加上子动作自己的规则。
    /// </summary>
    /// <remarks>
    /// 差别只有三处：<c>flow.return</c> 合法；输出变量必须有人写；调用成环要把「正在写的这一份」算进去
    /// （它还没落盘，<see cref="SubActionStore"/> 里查不到，自调用会漏过去）。
    /// </remarks>
    public static ActionValidationResult ValidateSubAction(SubActionDef? def, string? revision = null,
        string? resourceRoot = null, bool draftCheck = false)
    {
        string id = (def?.Id ?? "").Trim();

        SubActionDef? Resolve(string target)
        {
            string key = (target ?? "").Trim();
            if (key.Length == 0) return null;
            if (def != null && string.Equals(key, id, StringComparison.OrdinalIgnoreCase)) return def;
            return SubActionStore.Load(key);
        }

        return ValidateSubActionCore(def, revision, resourceRoot, draftCheck, Resolve);
    }

    /// <summary>
    /// 校验一个动作内子动作（它属于 <paramref name="owner"/>）：解析顺序与动作一致，
    /// 图片按动作 / 草稿的资源根检查。
    /// </summary>
    public static ActionValidationResult ValidateLocalSubAction(SubActionDef? def, ActionProgram? owner,
        string? revision = null, string? resourceRoot = null, bool draftCheck = false)
    {
        Func<string, SubActionDef?> resolve = owner != null
            ? LocalResolver(owner, DraftSubActions.IsDraftRoot(resourceRoot))
            : target => (DraftSubActions.IsDraftRoot(resourceRoot) ? DraftSubActions.TryLoad(target)?.Def : null)
                        ?? SubActionStore.Load(target);

        return ValidateSubActionCore(def, revision, resourceRoot, draftCheck, resolve, owner);
    }

    private static ActionValidationResult ValidateSubActionCore(SubActionDef? def, string? revision,
        string? resourceRoot, bool draftCheck, Func<string, SubActionDef?> resolveSubAction,
        ActionProgram? owner = null)
    {
        var issues = new List<ActionIssue>();
        if (def == null)
        {
            issues.Add(new ActionIssue("", "", "", "", "子动作定义是空的", IssueSeverity.error));
            return new ActionValidationResult { Revision = revision, Issues = issues };
        }

        string id = (def.Id ?? "").Trim();
        if (id.Length == 0)
            issues.Add(new ActionIssue("", "", "", "id",
                "子动作缺少 id（全局是文件名，动作内是 slug）", IssueSeverity.error));

        // 子动作与动作同构：包成 ActionProgram 就能复用整套步骤 / 变量校验。
        var program = new ActionProgram
        {
            Id = id,
            Name = def.Name,
            Icon = def.Icon,
            Description = def.Description,
        };
        foreach (var variable in def.Variables) program.Variables.Add(variable.Clone());
        foreach (var step in def.Steps) program.Steps.Add(step.Clone());

        // ui.xaml 的 sub: 可以按名字引用「同一动作里」的其它子动作：校验这份子动作时
        // 也要带上 owner 的全部动作内子动作，否则会误报「找不到」。
        if (owner != null)
            foreach (var local in owner.SubActions)
                if (!ReferenceEquals(local, def)) program.SubActions.Add(local);

        var result = ValidateCore(program, revision, resourceRoot, draftCheck,
            allowReturn: true, allowTargetIcon: false, resolveSubAction: resolveSubAction);
        issues.AddRange(result.Issues);

        if (!def.Variables.Any(v => v.Direction == VariableDirection.input))
            issues.Add(new ActionIssue("/variables", "变量表", "", "input",
                "这个子动作没有输入变量，调用方只能按默认值跑；要复用能力建议至少声明一个输入",
                IssueSeverity.warning));

        if (!def.Variables.Any(v => v.Direction == VariableDirection.output))
            issues.Add(new ActionIssue("/variables", "变量表", "", "output",
                "这个子动作没有输出变量，调用方拿不到结果；只做副作用时可以忽略",
                IssueSeverity.warning));

        // 输出变量没人写：调用方拿到的永远是默认值（多半是忘了赋值，或把方向写成了「输出」却当本地用）。
        var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var steps = new List<(Step Step, string Path, string Label, int Depth)>();
        ProgramWalker.CollectSteps(def.Steps, "/steps", "", 1, steps);
        foreach (var (step, _, _, _) in steps)
            foreach (var write in VariableWrites.Of(step))
                written.Add(RootName(write.Name));

        // 脚本步骤能按名字写任意变量（lt.Vars.Set / LTOOLS_VARS_OUT），静态看不出来：
        // 有脚本就别报「输出没赋值」，否则带脚本的子动作全是假错。
        bool scriptWrites = steps.Any(s =>
            s.Step.Unit.StartsWith("script.", StringComparison.OrdinalIgnoreCase)
            && !s.Step.Unit.Equals("script.assembly", StringComparison.OrdinalIgnoreCase));

        foreach (var variable in def.Variables)
        {
            if (variable.Direction != VariableDirection.output) continue;
            string key = (variable.Key ?? "").Trim();
            if (key.Length == 0 || written.Contains(key) || scriptWrites) continue;

            issues.Add(new ActionIssue("/variables", "变量表", "", key,
                $"输出「{key}」在步骤里没有被赋值，调用方拿到的会是默认值", IssueSeverity.warning));
        }

        return new ActionValidationResult { Revision = revision, Issues = issues };
    }

    private static ActionValidationResult ValidateCore(ActionProgram? program, string? revision,
        string? resourceRoot, bool draftCheck, bool allowReturn, bool allowTargetIcon,
        Func<string, SubActionDef?>? resolveSubAction)
    {
        var issues = new List<ActionIssue>();
        if (program == null)
        {
            issues.Add(new ActionIssue("", "", "", "", "动作体是空的（program.json 没有解析出内容）", IssueSeverity.error));
            return new ActionValidationResult { Revision = revision, Issues = issues };
        }

        if (string.IsNullOrWhiteSpace(program.Name))
            issues.Add(new ActionIssue("", "", "", "name", "没有名称（列表里会显示 id，仍能运行）", IssueSeverity.warning));

        ValidateIcon(program.Icon, "/icon", "图标", issues,
            allowTargetIcon && IsTargetSimpleProgram(program));

        if (program.Resident && program.AllowMultipleInstances)
        {
            issues.Add(new ActionIssue("/allowMultipleInstances", "运行实例", "", "allowMultipleInstances",
                "常驻运行固定单实例，允许动作并发多实例无效", IssueSeverity.warning));
        }

        ValidateScope(program, resourceRoot, draftCheck, allowReturn, resolveSubAction, issues);

        if (program.Steps.Count == 0)
            issues.Add(new ActionIssue("/steps", "", "", "steps",
                "动作没有任何步骤，运行起来什么都不会做", IssueSeverity.warning));

        return new ActionValidationResult { Revision = revision, Issues = issues };
    }

    // ============ 作用域 ============

    private static bool IsTargetSimpleProgram(ActionProgram program)
    {
        SimpleActions.Kind? kind = SimpleActions.TargetKindOfProgram(program);
        return kind != null && SimpleActions.IsTargetKind(kind);
    }

    /// <summary>
    /// 图标校验：<c>target</c> 只允许单步的目标类简单动作（打开文件 / 打开文件夹 / 启动程序），
    /// 子动作与其它动作一律拦下；<c>custom:</c> 必须格式合法且能在 <c>icons/</c> 找到；
    /// 其它未知内置键照旧渲染回退 app，不在此报错。
    /// </summary>
    private static void ValidateIcon(string? icon, string path, string label, List<ActionIssue> issues,
        bool allowTarget)
    {
        string value = (icon ?? "").Trim();
        if (string.Equals(value, SimpleActions.TargetIcon, StringComparison.Ordinal))
        {
            if (!allowTarget)
                issues.Add(new ActionIssue(path, label, "", "icon",
                    "图标「target」只能用于单步的打开文件 / 打开文件夹 / 启动程序简单动作；请改用内置图标或 custom:<sha16>",
                    IssueSeverity.error));
            return;
        }
        ValidateCustomIcon(value, path, label, issues);
    }

    /// <summary>自定义图标引用必须格式合法且能在 <c>icons/</c> 找到。</summary>
    private static void ValidateCustomIcon(string? icon, string path, string label, List<ActionIssue> issues)
    {
        string value = (icon ?? "").Trim();
        if (!IconStore.IsCustomLike(value)) return;

        if (!IconStore.TryParse(value, out string sha16))
        {
            issues.Add(new ActionIssue(path, label, "", "icon",
                $"自定义图标引用格式不合法：{value}（应为 custom:<16 位小写十六进制>）", IssueSeverity.error));
            return;
        }

        if (!IconStore.Exists(sha16))
        {
            issues.Add(new ActionIssue(path, label, "", "icon",
                $"自定义图标不存在（icons/ 里找不到 {sha16}）：{value}", IssueSeverity.error));
        }
    }

    /// <summary>引擎注入的只读内置变量（不能声明、不能赋值）。</summary>
    private static bool IsBuiltIn(string name) =>
        string.Equals(name, ActionVariables.FilesDir, StringComparison.OrdinalIgnoreCase)
        || string.Equals(name, ActionVariables.Resources, StringComparison.OrdinalIgnoreCase);

    private static void ValidateScope(ActionProgram program, string? resourceRoot,
        bool draftCheck, bool allowReturn, Func<string, SubActionDef?>? resolveSubAction,
        List<ActionIssue> issues)
    {
        var declared = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        IEnumerable<VariableDef> variables = program.Variables;

        foreach (var variable in variables)
        {
            string key = (variable.Key ?? "").Trim();
            if (key.Length == 0)
            {
                issues.Add(new ActionIssue("/variables", "变量表", "", "", "有变量声明缺 key", IssueSeverity.error));
                continue;
            }

            if (IsBuiltIn(key))
            {
                issues.Add(new ActionIssue("/variables", "变量表", "", key,
                    $"「{key}」是引擎保留变量，不能再声明", IssueSeverity.error));
                continue;
            }

            if (!declared.Add(key))
                issues.Add(new ActionIssue("/variables", "变量表", "", key,
                    $"变量「{key}」重复声明", IssueSeverity.error));
        }

        // 引擎自己注入的内置变量；引用它们不算未定义。
        declared.Add(ActionVariables.FilesDir);
        declared.Add(ActionVariables.Resources);

        // 运行时会创建 out 写到的变量与 flow.set 写到的变量，引用它们不算未定义。
        var produced = new HashSet<string>(declared, StringComparer.OrdinalIgnoreCase);

        const string rootPath = "/steps";
        const string rootLabel = "";

        var allSteps = new List<(Step Step, string Path, string Label, int Depth)>();
        ProgramWalker.CollectSteps(program.Steps, rootPath, rootLabel, 1, allSteps);

        // 值守：只有常驻动作能自动重启；退避要在 500–60000 毫秒之间。
        if (program.Restart != RestartMode.off)
        {
            if (!program.Resident)
            {
                issues.Add(new ActionIssue("/restart", "值守", "", "",
                    "只有常驻动作才能设「自动重启」", IssueSeverity.error));
            }

            if (program.RestartBackoffMs < JobRestartPolicy.MinBackoffMs
                || program.RestartBackoffMs > JobRestartPolicy.MaxBackoffMs)
            {
                issues.Add(new ActionIssue("/restartBackoffMs", "值守", "", "",
                    $"重启退避要在 {JobRestartPolicy.MinBackoffMs}–{JobRestartPolicy.MaxBackoffMs} 毫秒之间" +
                    $"（现在 {program.RestartBackoffMs}）", IssueSeverity.error));
            }
        }

        // 常驻动作里的 C# 脚本超时规则在 CSharpScriptUnit 自己身上（IValidatingUnit）。

        // 再次运行策略：只有常驻动作能设非默认策略；action 模式必须有有效的普通非自身目标。
        string repeatTarget = (program.OnRepeatAction ?? "").Trim();
        if (program.OnRepeat != ResidentRepeat.notify && !program.Resident)
        {
            issues.Add(new ActionIssue("/onRepeat", "再次运行策略", "", "",
                "只有常驻动作才能设置「再次运行策略」", IssueSeverity.error));
        }

        if (program.OnRepeat != ResidentRepeat.action)
        {
            if (repeatTarget.Length > 0)
            {
                issues.Add(new ActionIssue("/onRepeatAction", "再次运行策略", "", "",
                    "只有再次运行策略选了「运行指定动作」才填目标动作", IssueSeverity.error));
            }
        }
        else if (repeatTarget.Length == 0)
        {
            issues.Add(new ActionIssue("/onRepeatAction", "再次运行策略", "", "",
                "再次运行策略选了「运行指定动作」，要指定一个目标动作", IssueSeverity.error));
        }
        else if (!string.IsNullOrWhiteSpace(program.Id)
                 && string.Equals(repeatTarget, program.Id.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            issues.Add(new ActionIssue("/onRepeatAction", "再次运行策略", "", "",
                "再次运行策略的目标不能是这个动作自己", IssueSeverity.error));
        }
        else
        {
            ActionDto? repeatAction = ActionRegistry.FindById(repeatTarget);
            if (repeatAction?.Program == null)
            {
                issues.Add(new ActionIssue("/onRepeatAction", "再次运行策略", "", "",
                    $"再次运行要打开的动作不存在：{repeatTarget}", IssueSeverity.error));
            }
            else if (repeatAction.Program.Resident)
            {
                issues.Add(new ActionIssue("/onRepeatAction", "再次运行策略", "", "",
                    $"再次运行的目标必须是普通动作，「{repeatAction.Name}」是常驻动作", IssueSeverity.error));
            }
        }

        ValidateStepDefaults(program.StepDefaults, issues);

        foreach (var (step, path, label, _) in allSteps)
        {
            // 输出映射 + 设置变量的目标名（判定见 VariableWrites）。
            foreach (var write in VariableWrites.Of(step))
            {
                string name = RootName(write.Name);
                if (name.Length == 0)
                {
                    if (write.IsOutput)
                        issues.Add(new ActionIssue($"{path}/out", label, step.Unit, "",
                            "有 out 映射写到了空变量名", IssueSeverity.error));
                    continue;
                }

                if (IsBuiltIn(name))
                {
                    issues.Add(new ActionIssue($"{path}/out", label, step.Unit, name,
                        $"「{name}」是引擎保留变量，不能赋值", IssueSeverity.error));
                    continue;
                }

                produced.Add(name);
                if (write.IsOutput && !declared.Contains(name))
                {
                    issues.Add(new ActionIssue($"{path}/out", label, step.Unit, name,
                        $"写出了变量「{name}」，但它不在变量表里（运行时能创建，只是变量表里看不到它）",
                        IssueSeverity.warning));
                }
            }
        }

        foreach (var (step, path, label, depth) in allSteps)
            ValidateStep(program, step, path, label, depth, produced, resourceRoot, draftCheck, allowReturn,
                resolveSubAction, issues);

        if (allSteps.Count > LargeStepCount)
            issues.Add(new ActionIssue(rootPath, rootLabel, "", "steps",
                $"步骤很多（{allSteps.Count} 步），静态校验和运行都会比较慢", IssueSeverity.warning));
    }

    // ============ 单步 ============

    /// <summary>动作级默认步骤选项的合法范围（与步骤级显式覆盖同一套上下界）。</summary>
    private static void ValidateStepDefaults(ActionStepDefaults? defaults, List<ActionIssue> issues)
    {
        if (defaults == null) return;

        const string label = "步骤默认选项";
        if (defaults.DelayMs < 0)
        {
            issues.Add(new ActionIssue("/stepDefaults/delayMs", label, "", "delayMs",
                $"执行后等待不能是负数（当前 {defaults.DelayMs} 毫秒）", IssueSeverity.error));
        }

        if (defaults.Retry < 0 || defaults.Retry > Step.MaxRetry)
        {
            issues.Add(new ActionIssue("/stepDefaults/retry", label, "", "retry",
                $"重试次数要在 0–{Step.MaxRetry} 之间（当前 {defaults.Retry}）", IssueSeverity.error));
        }

        if (defaults.RetryDelayMs < 0)
        {
            issues.Add(new ActionIssue("/stepDefaults/retryDelayMs", label, "", "retryDelayMs",
                $"重试间隔不能是负数（当前 {defaults.RetryDelayMs} 毫秒）", IssueSeverity.error));
        }
    }

    private static void ValidateStep(ActionProgram program, Step step, string path, string label, int depth,
        HashSet<string> produced, string? resourceRoot, bool draftCheck, bool allowReturn,
        Func<string, SubActionDef?>? resolveSubAction, List<ActionIssue> issues)
    {
        var registry = StepRegistry.Default;
        if (!registry.TryGet(step.Unit, out var unit))
        {
            string message = string.IsNullOrWhiteSpace(step.Unit)
                ? "步骤缺少动作单元键"
                : $"未知的动作单元：{step.Unit}";

            // 已退役的单元：说清替代，别让人对着「未知单元」猜是不是版本坏了。
            if (string.Equals(step.Unit, "ui.web", StringComparison.OrdinalIgnoreCase))
            {
                message = "「Web 应用」（ui.web）已移除：本机窗口界面用「用户界面」（ui.xaml）；" +
                          "要浏览器页面就用「C# 脚本」（script.csharp）自己起一个（见 docs/script.md）";
            }

            issues.Add(new ActionIssue(path, label, step.Unit, "", message, IssueSeverity.error));
            return;
        }

        var spec = unit.Spec;
        if (depth > DeepNesting)
            issues.Add(new ActionIssue(path, label, step.Unit, "",
                $"嵌套层数较深（第 {depth} 层），排查起来会很费劲", IssueSeverity.warning));

        // —— 子步骤归属 ——
        // 带了声明之外的子列表（手改 JSON / AI 写的动作会有）：引擎读都不读，
        // 表现就是「里面那几步没跑」，所以静态就按 error 拦下来。
        if (StepBody.Problem(step, spec) is string bodyProblem)
            issues.Add(new ActionIssue(path, label, step.Unit, "", bodyProblem, IssueSeverity.error));

        if (step.Disabled)
            return;

        // —— 条件组：带条件的单元必须填，其余单元不许有 ——
        if (spec.Conditioned)
            ValidateConditions(step.When, path, label, step.Unit, "条件", produced, issues);
        else if (!step.When.IsEmpty)
        {
            issues.Add(new ActionIssue($"{path}/when", label, step.Unit, "",
                $"「{spec.Name}」不带条件，这里写的条件不会生效（条件是「如果」「条件循环」的）",
                IssueSeverity.error));
        }

        // —— 否则如果：每一支的条件组单独校验 ——
        for (int i = 0; i < step.Elif.Count; i++)
        {
            Branch branch = step.Elif[i];
            string where = $"{label} › 否则如果 {i + 1}";
            ValidateConditions(branch.When, $"{path}/elif{i + 1}", where, step.Unit,
                "否则如果", produced, issues);
        }

        // 「返回」只能用在子动作里 —— 规则在 ReturnUnit 自己身上（IValidatingUnit）。

        // —— 未知参数 ——
        foreach (string key in step.In.Keys)
        {
            if (spec.Inputs.Any(i => string.Equals(i.Key, key, StringComparison.OrdinalIgnoreCase))) continue;
            if (spec.DynamicInputs) continue;

            // 旧写法（条件曾是 in 里的 left / op / right / negate）：说清怎么改，别只说「检查拼写」
            if (spec.Conditioned && key is "left" or "op" or "right" or "negate")
            {
                issues.Add(new ActionIssue($"{path}/in/{key}", label, step.Unit, key,
                    "「如果 / 条件循环」的条件现在写在 when 里（条件组），旧的 left / op / right 不再生效——" +
                    "在编辑器里重新设置一下这一支的条件",
                    IssueSeverity.error));
                continue;
            }

            issues.Add(new ActionIssue($"{path}/in/{key}", label, step.Unit, key,
                UnknownInputMessage(spec, key), IssueSeverity.error));
        }

        // —— 当前操作不支持的参数 ——
        // 编辑器保存时会按可见性丢掉这些行，但 AI 写的 / 手改的 / 导入的动作可能带着。
        // 引擎现在也不再读它们（ResolveArgs 只解析可见参数），所以这里只提醒，不算错误。
        // 未知 operation 已经单独报 error，受管参数按收起处理，不再逐条刷「不会生效」。
        spec.ResolveOperation(step.In, out _, out _, out bool operationKnown);
        string optionContext = OptionContext(spec, step.In);
        if (!spec.DeclaresOperations || operationKnown)
        {
            foreach (var input in spec.Inputs)
            {
                if (!step.In.ContainsKey(input.Key)) continue;
                if (VisibleWhen.IsVisible(input, step.In, spec)) continue;

                // 被选项收起 vs 被自己的 VisibleWhen 收起：前者能说清「操作 = 单击」，后者只能说「当前组合」。
                string where = IsGoverned(input, spec) && optionContext.Length > 0
                    ? optionContext
                    : "当前参数组合下";
                issues.Add(new ActionIssue($"{path}/in/{input.Key}", label, step.Unit, input.Key,
                    $"「{input.Label}」在{where}不会生效；这里写的值会被忽略（运行按默认值）",
                    IssueSeverity.warning));
            }
        }

        // —— 必填 / 类型 / 枚举 ——
        foreach (var input in spec.Inputs)
        {
            bool visible = VisibleWhen.IsVisible(input, step.In, spec);
            if (!visible) continue;

            if (!step.In.TryGetValue(input.Key, out var arg))
            {
                if (input.Required && input.Default == null)
                {
                    issues.Add(new ActionIssue($"{path}/in/{input.Key}", label, step.Unit, input.Key,
                        $"缺少必填参数「{input.Label}」", IssueSeverity.error));
                }
                continue;
            }

            // 显式写成空串 / 空变量不算填过：编辑器允许先保存空参数，但运行前必须有值。
            if (input.Required && input.Default == null && arg.IsEmpty)
            {
                issues.Add(new ActionIssue($"{path}/in/{input.Key}", label, step.Unit, input.Key,
                    $"必填参数「{input.Label}」还是空的", IssueSeverity.error));
                continue;
            }

            bool operationEnum = spec.DeclaresOperations &&
                                 string.Equals(input.Key, "operation", StringComparison.OrdinalIgnoreCase);
            ValidateArg(program, step, path, label, input, arg, produced, resourceRoot, draftCheck, allowReturn,
                resolveSubAction, issues, operationEnum);
        }

        // —— 输出映射 ——
        ValidateOutputs(program, step, spec, path, label, issues);

        // —— 并行分支：名称 / 输出目标 / 控制信号由 ParallelUnit 自己校验（IValidatingUnit） ——

        // —— 子动作 / 宏 ——
        ValidateReference(step, path, label, resolveSubAction, issues);

        // —— 单元专属规则：规则跟着单元走，没实现的单元完全不受影响 ——
        if (unit is IValidatingUnit validating)
        {
            validating.ValidateStep(new StepValidationContext
            {
                Program = program,
                Step = step,
                Spec = spec,
                Path = path,
                Label = label,
                AllowReturn = allowReturn,
                Issues = issues,
                ResolveSubAction = resolveSubAction,
                ResourceRoot = resourceRoot,
                AllowDraftSubActions = DraftSubActions.IsDraftRoot(resourceRoot),
            });
        }

        // —— 步骤重试 / 执行后等待（步骤级显式覆盖；默认值校验见 ValidateStepDefaults） ——
        if (step.Retry is int explicitRetry)
        {
            if (explicitRetry < 0)
            {
                issues.Add(new ActionIssue(path, label, step.Unit, "retry",
                    $"重试次数不能是负数（当前 {explicitRetry}）", IssueSeverity.error));
            }
            else if (explicitRetry > Step.MaxRetry)
            {
                issues.Add(new ActionIssue(path, label, step.Unit, "retry",
                    $"重试次数最多 {Step.MaxRetry} 次（当前 {explicitRetry}）", IssueSeverity.error));
            }
        }

        if (step.DelayMs is int explicitDelay && explicitDelay < 0)
        {
            issues.Add(new ActionIssue(path, label, step.Unit, "delayMs",
                $"执行后等待不能是负数（当前 {explicitDelay} 毫秒）", IssueSeverity.error));
        }

        if (step.RetryDelayMs is int explicitRetryDelay && explicitRetryDelay < 0)
        {
            issues.Add(new ActionIssue(path, label, step.Unit, "retryDelayMs",
                $"重试间隔不能是负数（当前 {explicitRetryDelay} 毫秒）", IssueSeverity.error));
        }

        ResolvedStepOptions effective = program.ResolveStepOptions(step);
        if (effective.Retry > 0 && spec.Body != BodyKind.none)
        {
            bool asyncGroup = string.Equals(step.Unit, "flow.group", StringComparison.OrdinalIgnoreCase)
                              && ProgramWalker.LiteralBool(step, "async") == true;
            issues.Add(new ActionIssue(path, label, step.Unit, "retry",
                asyncGroup
                    ? "异步步骤组的重试只重试启动，组内子步骤已经跑起来后失败不会重跑；子组失败会使外层动作失败"
                    : "在「如果 / 循环 / 步骤组」这一步上重试会把整个子步骤再跑一遍；要重试里面的某一步，把重试设在那一行上",
                IssueSeverity.warning));
        }

        // —— 重试条件（retryOn）：只认 ActionErrors.Keys ——
        if (!string.IsNullOrWhiteSpace(step.RetryOn))
        {
            if (!ActionErrors.TryParse(step.RetryOn, out var kinds))
            {
                issues.Add(new ActionIssue(path, label, step.Unit, "retryOn",
                    $"重试条件只认 {string.Join(" / ", ActionErrors.Keys)}（用逗号分隔，当前「{step.RetryOn}」）",
                    IssueSeverity.error));
            }
            else if (kinds.Count == 0)
            {
                issues.Add(new ActionIssue(path, label, step.Unit, "retryOn",
                    "重试条件写了但不含任何有效的失败类型，等于「任何失败都重试」",
                    IssueSeverity.warning));
            }
            else if (effective.Retry <= 0)
            {
                issues.Add(new ActionIssue(path, label, step.Unit, "retryOn",
                    "设了重试条件，但重试次数是 0（不会重试）；要生效请把「失败时重试」填上",
                    IssueSeverity.warning));
            }
        }

        // —— 预算：无界循环由 FlowUnits 的循环单元自己提示（IValidatingUnit） ——
    }

    /// <summary>
    /// 输出映射：<c>out</c> 的键必须真的存在于该动作单元的输出声明里。
    /// </summary>
    /// <remarks>
    /// 拼错一个字母（<c>out: {"txt": "v"}</c>）以前既不报错也不写变量：<see cref="StepContext.SetOutput"/>
    /// 只按动作单元自己调的键写入，映射里多出来的键永远匹配不上，变量停在默认值上。
    /// 这类「校验通过、运行却什么都没写」最难排查，所以按 error 拦。
    /// 输出映射是动态的动作单元（<c>sub.run</c>）由 <see cref="ValidateSubActionCall"/> 按子动作签名单独校验。
    /// </remarks>
    private static void ValidateOutputs(ActionProgram program, Step step, UnitSpec spec,
        string path, string label, List<ActionIssue> issues)
    {
        if (step.Out.Count == 0) return;
        if (spec.DynamicInputs && step.Unit.Equals("sub.run", StringComparison.OrdinalIgnoreCase)) return;

        // 模块单元：只允许当前操作声明的输出；未知 / 变量操作仍按全集校验（operation 本身已有 error）。
        IReadOnlyList<OutputSpec> allowed = spec.Outputs;
        OperationSpec? operation = null;
        if (spec.DeclaresOperations)
        {
            spec.ResolveOperation(step.In, out _, out operation, out bool known);
            if (operation != null && known)
                allowed = spec.Outputs
                    .Where(o => operation.Outputs.Contains(o.Key, StringComparer.OrdinalIgnoreCase))
                    .ToList();
        }

        string where = operation != null ? $"「{spec.Name}」的「{operation.Label}」" : $"「{spec.Name}」";
        foreach (string key in step.Out.Keys)
        {
            if (allowed.Any(o => string.Equals(o.Key, key, StringComparison.OrdinalIgnoreCase))) continue;

            issues.Add(new ActionIssue($"{path}/out/{key}", label, step.Unit, key,
                $"{where}没有输出「{key}」（检查拼写；拼错时这个变量会一直停在默认值）",
                IssueSeverity.error));
        }

        // 列表 / 对象写进数字 / 布尔变量：运行时不会帮你转，${变量} 取用时基本都会失败。
        // 反过来（对象写进文本变量）是常见且可用的写法，不报。
        var declared = DeclaredTypes(program);
        foreach (var output in allowed)
        {
            if (output.Type is not (ValueKind.list or ValueKind.@object)) continue;
            if (!step.Out.TryGetValue(output.Key, out string? target)) continue;

            string name = RootName(target);
            if (name.Length == 0) continue;
            if (!declared.TryGetValue(name, out ValueKind kind)) continue;
            if (kind is not (ValueKind.number or ValueKind.@bool)) continue;

            string shape = output.Type == ValueKind.list ? "列表" : "对象";
            issues.Add(new ActionIssue($"{path}/out/{output.Key}", label, step.Unit, output.Key,
                $"输出「{output.Label}」是{shape}，变量「{name}」声明成{ValueKindText.Of(kind)}——" +
                $"取用时多半会失败（把变量类型改成列表 / 对象，或改存到文本变量）",
                IssueSeverity.warning));
        }
    }

    /// <summary>
    /// 并行分支的静态规则：分支名唯一、输出目标唯一、分支内不许出现控制信号。
    /// </summary>
    internal static void ValidateParallelStep(Step step, string path, string label, List<ActionIssue> issues)
    {
        if (step.Branches.Count == 0)
        {
            issues.Add(new ActionIssue(path, label, step.Unit, "branches",
                "「并行」至少要有一支", IssueSeverity.error));
            return;
        }

        if (step.Branches.Count > RunLimits.MaxChildRunsPerParent)
        {
            issues.Add(new ActionIssue(path, label, step.Unit, "branches",
                $"「并行」最多 {RunLimits.MaxChildRunsPerParent} 支（现在 {step.Branches.Count} 支）",
                IssueSeverity.error));
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string? target in step.Out.Values)
        {
            string name = (target ?? "").Trim();
            if (name.Length > 0) targets.Add(name);
        }

        for (int i = 0; i < step.Branches.Count; i++)
        {
            ParallelBranch branch = step.Branches[i];
            string branchName = (branch.Name ?? "").Trim();
            string where = branchName.Length == 0
                ? $"{label} › 分支 {i + 1}"
                : $"{label} › 分支「{branchName}」";
            string branchPath = $"{path}/branches/{i + 1}";

            if (branchName.Length == 0)
            {
                issues.Add(new ActionIssue($"{branchPath}/name", where, step.Unit, "name",
                    "并行分支要起个名字（位置文案 / 诊断 / 步骤文本都用它）", IssueSeverity.error));
            }
            else if (!names.Add(branchName))
            {
                issues.Add(new ActionIssue($"{branchPath}/name", where, step.Unit, "name",
                    $"分支名「{branchName}」重复了；同名会让位置文案分不清是哪一支",
                    IssueSeverity.error));
            }

            bool staticWrites = TryWrittenVariables(branch, out HashSet<string> written);

            foreach (var pair in branch.Out)
            {
                string parent = (pair.Key ?? "").Trim();
                string source = (pair.Value ?? "").Trim();
                if (parent.Length == 0 || source.Length == 0)
                {
                    issues.Add(new ActionIssue($"{branchPath}/out/{parent}", where, step.Unit, parent,
                        "分支输出要写成「父变量 = 分支变量」，不能空着",
                        IssueSeverity.error));
                    continue;
                }

                if (!targets.Add(parent))
                {
                    issues.Add(new ActionIssue($"{branchPath}/out/{parent}", where, step.Unit, parent,
                        $"父变量「{parent}」被两个分支（或这一步自己的 out）同时写；并行时谁后完成谁覆盖，" +
                        "结果不确定，换一个父变量",
                        IssueSeverity.error));
                }

                // 右边必须是这一支真的写过的变量；拼错时映射永远匹配不上，运行起来静默不带回。
                if (staticWrites && !written.Contains(source))
                {
                    issues.Add(new ActionIssue($"{branchPath}/out/{parent}", where, step.Unit, parent,
                        $"分支输出要写成「父变量 = 分支变量」：分支变量「{source}」不是这一支写过的变量，这一支不会带回任何值",
                        IssueSeverity.warning));
                }
            }

            foreach (Step child in branch.Steps.SelectMany(child => child.SelfAndDescendants()))
            {
                if (!ControlSignalRules.IsControlSignal(child.Unit)) continue;

                issues.Add(new ActionIssue(branchPath, where, child.Unit, "",
                    $"并行分支里不能用「{ControlSignalRules.LabelOf(child.Unit)}」：分支是独立运行，不会作用到父运行",
                    IssueSeverity.error));
            }
        }

        string wait = (ProgramWalker.LiteralText(step, "wait") ?? "").Trim().ToLowerInvariant();
        if (wait.Length > 0 && wait is not ("all" or "any"))
        {
            issues.Add(new ActionIssue($"{path}/in/wait", label, step.Unit, "wait",
                $"等待方式只能是 all / any（现在「{wait}」）", IssueSeverity.error));
        }
    }

    /// <summary>
    /// 一支并行分支在静态上写过哪些变量（<see cref="VariableWrites"/> 的口径）。
    /// 返回 false = 这一支里存在「写哪个变量运行期才知道」的步骤，不能据此判断：
    /// 脚本（<c>script.*</c>，<c>script.assembly</c> 除外）能按名字写任意变量；
    /// 动态参数单元（<c>sub.run</c> / <c>run.start</c>）的输出来自别处；
    /// 「设置变量」的目标名写成变量 / 模板时也是算出来的。
    /// </summary>
    private static bool TryWrittenVariables(ParallelBranch branch, out HashSet<string> written)
    {
        written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Step child in branch.Steps.SelectMany(step => step.SelfAndDescendants()))
        {
            if (!StepRegistry.Default.TryGet(child.Unit, out var unit)) return false;
            if (unit.Spec.DynamicInputs) return false;

            if (child.Unit.StartsWith("script.", StringComparison.OrdinalIgnoreCase)
                && !child.Unit.Equals("script.assembly", StringComparison.OrdinalIgnoreCase))
                return false;

            if (child.Unit.Equals(VariableWrites.SetUnitKey, StringComparison.OrdinalIgnoreCase)
                && (ProgramWalker.LiteralText(child, "name") is not { } name
                    || name.Contains("${", StringComparison.Ordinal)))
                return false;

            foreach (var write in VariableWrites.Of(child))
            {
                string key = RootName(write.Name);
                if (key.Length > 0) written.Add(key);
            }
        }

        return true;
    }

    /// <summary>变量表里声明的名字 → 类型（名字按大小写不敏感，与运行时一致）。</summary>
    private static Dictionary<string, ValueKind> DeclaredTypes(ActionProgram program)
    {
        var map = new Dictionary<string, ValueKind>(StringComparer.OrdinalIgnoreCase);
        foreach (var variable in program.Variables)
        {
            string key = (variable.Key ?? "").Trim();
            if (key.Length > 0) map[key] = variable.Type;
        }
        return map;
    }

    /// <summary>
    /// 「当前是哪个选项」——校验消息里说人话，例如 <c>「操作 = 单击」</c>，别只写「不可见」。
    /// 驱动键不是字面量（变量 / 取值）时返回空串（那种写法另有一条 error）。
    /// </summary>
    private static string OptionContext(UnitSpec spec, IReadOnlyDictionary<string, StepArg> args)
    {
        var driver = spec.Inputs.FirstOrDefault(input => input.OptionParams is { Count: > 0 });
        if (driver == null) return "";

        string value = "";
        if (args.TryGetValue(driver.Key, out var arg))
        {
            if (arg.Kind != StepArgKind.literal) return "";
            value = arg.Literal.AsText().Trim();
        }

        if (value.Length == 0) value = driver.Default?.AsText().Trim() ?? "";
        if (value.Length == 0) return "";

        return $"「{driver.Label} = {OptionLabels.For(driver, value)}」";
    }

    /// <summary>这个参数是不是由某个选项的 <see cref="InputSpec.OptionParams"/> 管（决定提示怎么写）。</summary>
    private static bool IsGoverned(InputSpec input, UnitSpec spec) =>
        spec.Inputs.FirstOrDefault(i => i.OptionParams is { Count: > 0 })?.OptionParams
            ?.Values.Any(keys => keys.Any(k =>
                string.Equals(k, input.Key, StringComparison.OrdinalIgnoreCase))) == true;

    private static void ValidateArg(ActionProgram program, Step step, string path, string label, InputSpec input,
        StepArg arg, HashSet<string> produced, string? resourceRoot, bool draftCheck, bool allowReturn,
        Func<string, SubActionDef?>? resolveSubAction, List<ActionIssue> issues,
        bool operationEnum = false)
    {
        string issuePath = $"{path}/in/{input.Key}";

        // 变量引用（{"var": ...}）
        if (arg.Kind == StepArgKind.variable)
            CheckVariable(arg.VariablePath, issuePath, label, input, produced, issues, isOutput: false);

        // 选项 / 多选参数只能存确定的值：编辑器的下拉与勾选组只认字面量，
        // 用变量驱动时那一行只能整行置灰（要靠「改用固定值」才能改）。
        // 这条按 error 拦，和 docs/params.md 的决策 2 对齐。
        if (arg.Kind != StepArgKind.literal && input.Editor is InputEditor.enumList or InputEditor.flags)
        {
            string shape = input.Editor == InputEditor.enumList ? "选项" : "多选";
            issues.Add(new ActionIssue(issuePath, label, step.Unit, input.Key,
                $"「{input.Label}」是{shape}参数，只能是确定的值；" +
                "用变量会让这一步在编辑器里没法显示和修改（要按条件选不同值请用「如果」）",
                IssueSeverity.error));
        }

        if (arg.Kind != StepArgKind.literal) return;

        Value value = arg.Literal;
        string text = value.AsText();

        // 枚举值（保留旧值的只警告）。多值编辑器（flags 存 a+b）没法拿整串比，
        // 按键由 KeyStroke 在运行时给明确报错，两者都不在这里查。
        if (input.Editor == InputEditor.enumList
            && input.Options is { Count: > 0 } && text.Trim().Length > 0 && !text.Contains("${"))
        {
            if (!input.Options.Any(o => string.Equals(o, text.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                // 模块单元的 operation 是主驱动键：写错会让整步按错误操作执行，按 error 拦。
                issues.Add(new ActionIssue(issuePath, label, step.Unit, input.Key,
                    (operationEnum ? $"未知操作「{text.Trim()}」" : $"值「{text.Trim()}」不在可选范围里") +
                    $"（{string.Join(" / ", input.Options.Select(o => OptionLabels.For(input, o)))}）",
                    operationEnum ? IssueSeverity.error : IssueSeverity.warning));
            }
        }

        // 类型（文本里带 ${…} 时交给运行时，不做静态判断）
        if (input.Type is { } kind && !text.Contains("${"))
        {
            try
            {
                if (kind == ValueKind.list && value.Kind == ValueKind.text)
                {
                    if (!ListText.TryParseDefault(ValueKind.list, text, out _, out string error))
                        throw new ActionException(error);
                }
                else if (kind == ValueKind.number && value.Kind == ValueKind.text && text.Trim().Length == 0)
                {
                    // 空文本给数字参数：运行时会按空值处理，不在这里报错
                }
                else
                {
                    value.Coerce(kind);
                }
            }
            catch (ActionException ex)
            {
                issues.Add(new ActionIssue(issuePath, label, step.Unit, input.Key,
                    $"「{input.Label}」的值类型不对：{ex.Message}", IssueSeverity.error));
            }
        }

        // 文本里的 ${变量}
        if (!input.Raw)
            CheckTemplate(text, issuePath, label, input, produced, issues);

        // 图片（动作目录 files/、草稿 files/ 或既有共享资源）
        if (string.Equals(input.Key, "image", StringComparison.OrdinalIgnoreCase) && text.Trim().Length > 0 &&
            !text.Contains("${"))
            ValidateImage(text.Trim(), issuePath, label, step.Unit, resourceRoot, draftCheck, issues);

        // 文件夹参数写成了文件（AI 很常见：把「起始目录」写成完整保存路径）。
        // 运行时已经会拆成「父目录 + 文件名」，这里只提醒，避免 agent 以为参数完全没问题。
        if (input.Editor == InputEditor.folder && text.Trim().Length > 0 && !text.Contains("${"))
            ValidateFolderLiteral(input, text.Trim(), issuePath, label, step.Unit, issues);
    }

    private static void ValidateFolderLiteral(InputSpec input, string text, string issuePath, string label,
        string unit, List<ActionIssue> issues)
    {
        string path = AppPaths.NormalizePath(text);
        if (path.Length == 0 || Directory.Exists(path)) return;
        if (!File.Exists(path) && !Path.HasExtension(path)) return;

        issues.Add(new ActionIssue(issuePath, label, unit, input.Key,
            $"「{input.Label}」是文件夹参数，这里看起来是文件路径；" +
            "运行时会打开它所在的文件夹并把文件名预填到对话框，要固定目录请去掉文件名",
            IssueSeverity.warning));
    }

    private static void CheckVariable(string path, string issuePath, string label, InputSpec input,
        HashSet<string> produced, List<ActionIssue> issues, bool isOutput)
    {
        string name = RootName(path);
        if (name.Length == 0) return;
        if (produced.Contains(name)) return;

        issues.Add(new ActionIssue(issuePath, label, "", input.Key,
            isOutput
                ? $"写出到未声明的变量「{name}」"
                : $"引用了未声明的变量「{name}」（运行到这里会失败，先添加变量或让前面的步骤写出它）",
            IssueSeverity.warning));
    }

    private static void CheckTemplate(string text, string issuePath, string label, InputSpec input,
        HashSet<string> produced, List<ActionIssue> issues)
    {
        if (text.IndexOf('$') < 0) return;

        foreach (string name in TemplateVariables(text))
            if (!produced.Contains(name))
            {
                issues.Add(new ActionIssue(issuePath, label, "", input.Key,
                    $"模板里引用了未声明的变量「{name}」", IssueSeverity.warning));
            }

        // 少写右花括号的模板在运行时会直接抛错，静态就能看出来。
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '$' || i + 1 >= text.Length) continue;
            if (text[i + 1] == '$') { i++; continue; }
            if (text[i + 1] != '{') continue;
            int end = text.IndexOf('}', i + 2);
            if (end < 0)
            {
                issues.Add(new ActionIssue(issuePath, label, "", input.Key,
                    "模板缺少右花括号：${ 没有闭合", IssueSeverity.error));
                return;
            }

            string inner = text[(i + 2)..end].Trim();
            if (inner.Length == 0)
            {
                issues.Add(new ActionIssue(issuePath, label, "", input.Key,
                    "模板里的变量名为空：${}", IssueSeverity.error));
            }
            i = end;
        }
    }

    /// <summary>取出文本里所有 <c>${路径}</c> 的根变量名（忽略 <c>$$</c> 转义）。</summary>
    private static IEnumerable<string> TemplateVariables(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '$' || i + 1 >= text.Length) continue;
            if (text[i + 1] == '$') { i++; continue; }
            if (text[i + 1] != '{') continue;

            int end = text.IndexOf('}', i + 2);
            if (end < 0) yield break;

            string name = RootName(text[(i + 2)..end]);
            if (name.Length > 0) yield return name;
            i = end;
        }
    }

    private static void ValidateConditions(ConditionSet set, string path, string label, string unit,
        string what, HashSet<string> produced, List<ActionIssue> issues)
    {
        if (set.Rows.Count == 0)
        {
            issues.Add(new ActionIssue($"{path}/when", label, unit, "",
                $"「{what}」还没有条件（至少加一行）", IssueSeverity.error));
            return;
        }

        for (int i = 0; i < set.Rows.Count; i++)
        {
            ConditionRow row = set.Rows[i];
            string at = $"{path}/when/rows/{i}";
            string name = $"第 {i + 1} 个条件";

            if (row.IsBlank)
            {
                issues.Add(new ActionIssue(at, label, unit, "",
                    $"「{what}」{name}是空的（删掉它或者填上）", IssueSeverity.error));
                continue;
            }

            string op = (row.Op ?? "").Trim();
            if (op.Length == 0)
            {
                issues.Add(new ActionIssue($"{at}/op", label, unit, "op",
                    $"「{what}」{name}还没选比较方式", IssueSeverity.error));
            }
            else if (!FlowUnits.Compare.Ops.Contains(op, StringComparer.OrdinalIgnoreCase))
            {
                issues.Add(new ActionIssue($"{at}/op", label, unit, "op",
                    $"「{what}」{name}的比较方式「{op}」不认识（可用：{string.Join(" / ", FlowUnits.Compare.Ops)}）",
                    IssueSeverity.error));
            }
            else if (FlowUnits.Compare.NeedsRight(op) && (row.Right == null || row.Right.IsEmpty))
            {
                issues.Add(new ActionIssue($"{at}/right", label, unit, "right",
                    $"「{what}」{name}的「{OptionLabels.Of(op)}」需要右值", IssueSeverity.error));
            }
            else if (op.Equals("regex", StringComparison.OrdinalIgnoreCase)
                     && row.Right is { Kind: StepArgKind.literal })
            {
                string pattern = row.Right.Literal.AsText();
                if (pattern.Length > 0 && !pattern.Contains("${"))
                {
                    try { _ = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant); }
                    catch (ArgumentException ex)
                    {
                        issues.Add(new ActionIssue($"{at}/right", label, unit, "right",
                            $"「{what}」{name}的正则表达式无效：{ex.Message}", IssueSeverity.error));
                    }
                }
            }

            if (row.Left == null || row.Left.IsEmpty)
            {
                issues.Add(new ActionIssue($"{at}/left", label, unit, "left",
                    $"「{what}」{name}缺少左值", IssueSeverity.error));
                continue;
            }

            // 左值写成了变量名本身（"found" 而不是 ${found}）：运行时会把它当一段文本，
            // 条件于是恒定成立 / 恒定不成立——用户报过「怎么判断都进 then」。
            if (row.Left.Kind != StepArgKind.literal) continue;
            string left = row.Left.Literal.AsText().Trim();
            if (left.Length > 0 && !left.Contains("${") && produced.Contains(RootName(left))
                && string.Equals(left, RootName(left), StringComparison.OrdinalIgnoreCase))
            {
                issues.Add(new ActionIssue($"{at}/left", label, unit, "left",
                    $"左值写成了文本「{left}」，变量表里有同名变量——要判断这个变量请用「▾ 来源」选它（写成 ${{{left}}}），" +
                    "现在只会拿这段文本去比，结果不会随变量变化",
                    IssueSeverity.warning));
            }
        }
    }

    private static void ValidateReference(Step step, string path, string label,
        Func<string, SubActionDef?>? resolveSubAction, List<ActionIssue> issues)
    {
        // ui.xaml / sub.run / input.macro 的专属规则都在各自单元里（IValidatingUnit）。
    }

    /// <summary><c>sub.run</c> 的专属规则：子动作存在、参数 / 输出匹配、调用不成环。</summary>
    internal static void ValidateSubRunStep(Step step, string path, string label,
        Func<string, SubActionDef?>? resolveSubAction, List<ActionIssue> issues, bool allowDrafts = false)
    {
        string? id = ProgramWalker.LiteralText(step, "subAction")?.Trim();
        if (string.IsNullOrEmpty(id))
        {
            if (step.In.ContainsKey("subAction"))
                issues.Add(new ActionIssue($"{path}/in/subAction", label, step.Unit, "subAction",
                    "子动作 id 不是字面量，静态校验不了（运行时才能确定）", IssueSeverity.warning));
            return;
        }

        if (allowDrafts && DraftSubActions.TryLoad(id) is { } draft)
        {
            issues.Add(new ActionIssue($"{path}/in/subAction", label, step.Unit, "subAction",
                $"引用的是暂存区里的子动作草稿（{draft.DraftId}，未采纳）：试运行跑草稿版本，" +
                "采纳为正式子动作后正式动作才能调用", IssueSeverity.warning));
        }

        var def = ResolveSubAction(id, resolveSubAction);
        if (def == null)
        {
            issues.Add(new ActionIssue($"{path}/in/subAction", label, step.Unit, "subAction",
                $"找不到子动作：{id}", IssueSeverity.error));
            return;
        }

        ValidateSubActionCall(def, step, path, label, resolveSubAction, issues);
    }

    /// <summary>
    /// 调用一个存在的子动作：参数名、没传值的输入、输出名、调用成环。
    /// 这些在运行时会直接失败（或撞上递归上限），能静态看出来就别等跑起来。
    /// </summary>
    private static void ValidateSubActionCall(SubActionDef def, Step step, string path, string label,
        Func<string, SubActionDef?>? resolveSubAction, List<ActionIssue> issues)
    {
        string name = string.IsNullOrWhiteSpace(def.Name) ? def.Id : def.Name;
        var declared = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var variable in def.Variables)
        {
            string key = (variable.Key ?? "").Trim();
            if (key.Length > 0) declared.Add(key);
        }

        // 运行时 <see cref="ActionEngine.RunSubAction"/> 对未知参数直接抛错。
        foreach (string key in step.In.Keys)
        {
            if (string.Equals(key, "subAction", StringComparison.OrdinalIgnoreCase)) continue;
            if (declared.Contains(key)) continue;

            issues.Add(new ActionIssue($"{path}/in/{key}", label, step.Unit, key,
                $"子动作「{name}」没有输入「{key}」（检查拼写，或子动作改过变量名）", IssueSeverity.error));
        }

        foreach (var variable in def.Variables)
        {
            if (variable.Direction != VariableDirection.input) continue;
            string key = (variable.Key ?? "").Trim();
            if (key.Length == 0) continue;

            if (step.In.TryGetValue(key, out StepArg? arg))
            {
                if (variable.Required && SubActionParams.IsEmptyArg(arg))
                {
                    issues.Add(new ActionIssue($"{path}/in/{key}", label, step.Unit, key,
                        $"必填参数「{key}」还是空的（子动作「{name}」）", IssueSeverity.error));
                }
                continue;
            }

            bool emptySeed = SubActionParams.IsEmptyValue(variable.Seed());
            if (variable.Required && (variable.Default == null || emptySeed))
            {
                issues.Add(new ActionIssue($"{path}/in/{key}", label, step.Unit, key,
                    $"缺少必填参数「{key}」（子动作「{name}」）", IssueSeverity.error));
                continue;
            }

            if (!emptySeed) continue;
            issues.Add(new ActionIssue($"{path}/in/{key}", label, step.Unit, key,
                $"子动作「{name}」的输入「{key}」既没有传值，也没有默认值（运行时是空的）",
                IssueSeverity.warning));
        }

        var outputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var variable in def.Variables)
        {
            if (variable.Direction != VariableDirection.output) continue;
            string key = (variable.Key ?? "").Trim();
            if (key.Length > 0) outputs.Add(key);
        }

        foreach (string key in step.Out.Keys)
        {
            if (outputs.Contains(key)) continue;

            issues.Add(new ActionIssue($"{path}/out/{key}", label, step.Unit, key,
                $"子动作「{name}」没有输出「{key}」（检查拼写，或子动作改过变量名）", IssueSeverity.warning));
        }

        if (FindCallCycle(def.Id, resolveSubAction) is { Count: > 0 } chain)
        {
            issues.Add(new ActionIssue($"{path}/in/subAction", label, step.Unit, "subAction",
                $"子动作调用成环：{string.Join(" → ", chain)}（运行时会撞到层数上限）",
                IssueSeverity.error));
        }
    }

    /// <summary>从 <paramref name="start"/> 顺着 <c>sub.run</c> 找回到自己的路径；没成环返回 null。</summary>
    /// <param name="resolveSubAction">
    /// 按 id 取子动作定义；null = 只查 <see cref="SubActionStore"/>。写盘前的校验要传一个
    /// 「正在写的这一份优先」的解析器，否则还没落盘的自调用查不出来。
    /// </param>
    internal static List<string>? FindCallCycle(string start, Func<string, SubActionDef?>? resolveSubAction = null)
    {
        if (string.IsNullOrWhiteSpace(start)) return null;

        var chain = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        List<string>? Walk(string id)
        {
            if (chain.Count > 0 && string.Equals(id, start, StringComparison.OrdinalIgnoreCase))
            {
                var found = new List<string>(chain) { start };
                return found;
            }

            if (!seen.Add(id)) return null;
            var def = ResolveSubAction(id, resolveSubAction);
            if (def == null) return null;

            chain.Add(id);
            foreach (string next in CalledSubActions(def))
                if (Walk(next) is { } cycle) return cycle;

            chain.RemoveAt(chain.Count - 1);
            return null;
        }

        return Walk(start);
    }

    private static SubActionDef? ResolveSubAction(string id, Func<string, SubActionDef?>? resolveSubAction) =>
        resolveSubAction != null ? resolveSubAction(id) : SubActionStore.Load(id);

    /// <summary>
    /// <c>ui.xaml</c> 的静态检查：XAML 字面量要过净化（XML / 白名单 / 外部资源字典），
    /// <c>sub:</c> 与 <c>tickAction</c> 引用的子动作必须能解析。只查字面量——变量拼出来的到运行期才知道。
    /// </summary>
    internal static void ValidateUserXaml(ActionProgram program, Step step, string path, string label,
        string? resourceRoot, Func<string, SubActionDef?>? resolveSubAction, List<ActionIssue> issues)
    {
        bool inlineGiven = step.In.TryGetValue("xaml", out StepArg? arg) && !arg.IsEmpty;
        bool fileGiven = step.In.TryGetValue("xamlFile", out StepArg? fileArg) && !fileArg.IsEmpty;
        if (!inlineGiven && !fileGiven)
        {
            issues.Add(new ActionIssue($"{path}/in/xaml", label, step.Unit, "xaml",
                "ui.xaml 需要一段 XAML 或一个「XAML 文件」（根节点是 <Window>）", IssueSeverity.error));
            return;
        }

        if (inlineGiven && fileGiven)
            issues.Add(new ActionIssue($"{path}/in/xamlFile", label, step.Unit, "xamlFile",
                "同时填了「XAML」和「XAML 文件」，运行时以文件为准；建议删掉其中一个", IssueSeverity.warning));

        string xaml = "";
        if (fileGiven)
        {
            string? file = ProgramWalker.LiteralText(step, "xamlFile")?.Trim();
            if (!string.IsNullOrEmpty(file) && !file.Contains("${", StringComparison.Ordinal))
            {
                string pathOnDisk;
                try
                {
                    pathOnDisk = UnitFile.Resolve(file, resourceRoot);
                    if (!File.Exists(pathOnDisk))
                    {
                        issues.Add(new ActionIssue($"{path}/in/xamlFile", label, step.Unit, "xamlFile",
                            $"XAML 文件不存在：{pathOnDisk}（相对路径按当前作用域的资源根解析）",
                            IssueSeverity.error));
                        return;
                    }

                    xaml = File.ReadAllText(pathOnDisk);
                }
                catch (Exception ex) when (ex is ActionException or IOException
                                               or UnauthorizedAccessException or NotSupportedException)
                {
                    issues.Add(new ActionIssue($"{path}/in/xamlFile", label, step.Unit, "xamlFile",
                        ex.Message, IssueSeverity.error));
                    return;
                }
            }
            else
            {
                // 文件路径是变量 / 模板：静态读不到内容，后面的 XAML / 子动作检查只能跳过。
                return;
            }
        }
        else
        {
            if (arg == null || arg.Kind != StepArgKind.literal) return;
            xaml = arg.Literal.AsText().Trim();
        }

        if (xaml.Trim().Length == 0)
        {
            issues.Add(new ActionIssue($"{path}/in/xaml", label, step.Unit, "xaml",
                "ui.xaml 的 XAML 是空的（根节点是 <Window>）", IssueSeverity.error));
            return;
        }

        string xamlSource = fileGiven
            ? "XAML 文件 " + (ProgramWalker.LiteralText(step, "xamlFile")?.Trim() ?? "")
            : "内联 XAML";
        if (UiXamlLoader.Sanitize(xaml, out string? error, xamlSource) == null)
        {
            issues.Add(new ActionIssue($"{path}/in/xaml", label, step.Unit, "xaml",
                error ?? "XAML 不合法", IssueSeverity.error));
            return;
        }

        foreach (string misplaced in UiXamlLoader.MisplacedPlaceholders(xaml).Distinct(StringComparer.OrdinalIgnoreCase))
            issues.Add(new ActionIssue($"{path}/in/xaml", label, step.Unit, "xaml",
                $"lt:Att.Placeholder 只对 TextBox 生效，<{misplaced}> 上会被忽略", IssueSeverity.warning));

        var reported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string action in UiXamlLoader.ActionReferences(xaml))
        {
            string text = action.Trim();
            if (!text.StartsWith("sub:", StringComparison.OrdinalIgnoreCase)) continue;

            string id = text[4..].Trim();
            if (id.Length == 0 || !reported.Add(id)) continue;
            LocalSubActionMatch local = SubActionRefResolver.ResolveLocal(program, id);
            if (local.Ambiguous)
            {
                issues.Add(new ActionIssue($"{path}/in/xaml", label, step.Unit, "xaml",
                    SubActionRefResolver.AmbiguousMessage(id, local.Candidates) + "（XAML 里的 sub:）",
                    IssueSeverity.error));
                continue;
            }

            if (local.Def != null || ResolveSubAction(id, resolveSubAction) != null) continue;

            issues.Add(new ActionIssue($"{path}/in/xaml", label, step.Unit, "xaml",
                $"XAML 里引用了 sub:{id}，但动作里没有这个子动作", IssueSeverity.error));
        }

        string tick = (ProgramWalker.LiteralText(step, "tickAction") ?? "").Trim();
        if (tick.Length > 0)
        {
            string id = SubActionRefResolver.Normalize(tick);
            if (id.Length > 0 && !reported.Contains(id))
            {
                LocalSubActionMatch local = SubActionRefResolver.ResolveLocal(program, id);
                if (local.Ambiguous)
                    issues.Add(new ActionIssue($"{path}/in/tickAction", label, step.Unit, "tickAction",
                        SubActionRefResolver.AmbiguousMessage(id, local.Candidates) + "（tickAction）",
                        IssueSeverity.error));
                else if (local.Def == null && ResolveSubAction(id, resolveSubAction) == null)
                    issues.Add(new ActionIssue($"{path}/in/tickAction", label, step.Unit, "tickAction",
                        $"找不到子动作：{id}", IssueSeverity.error));
            }
        }
    }

    private static IEnumerable<string> CalledSubActions(SubActionDef def)
    {
        var steps = new List<(Step Step, string Path, string Label, int Depth)>();
        ProgramWalker.CollectSteps(def.Steps, "/steps", "", 1, steps);

        foreach (var (step, _, _, _) in steps)
        {
            if (!step.Unit.Equals("sub.run", StringComparison.OrdinalIgnoreCase)) continue;
            string? id = ProgramWalker.LiteralText(step, "subAction")?.Trim();
            if (!string.IsNullOrEmpty(id)) yield return id;
        }
    }

    private static bool IsEmptyValue(Value value) => value.Kind switch
    {
        ValueKind.text => value.AsText().Length == 0,
        ValueKind.list => value.Items.Count == 0,
        ValueKind.@object => value.Members.Count == 0,
        _ => false,
    };

    private static void ValidateImage(string image, string issuePath, string label, string unit,
        string? resourceRoot, bool draftCheck, List<ActionIssue> issues)
    {
        try
        {
            // 内置变量先展开：${__files}/x.png、${__resources}/logo.png。
            image = ActionVariables.Expand(image, resourceRoot);

            if (Path.IsPathRooted(image))
            {
                issues.Add(new ActionIssue(issuePath, label, unit, "image",
                    File.Exists(image)
                        ? "引用了绝对路径图片（换机后可能失效）"
                        : $"图片不存在：{image}",
                    IssueSeverity.warning));
                return;
            }

            // files/x.png（也接受直接写 x.png）
            string relative = image.Replace('\\', '/');
            if (relative.StartsWith("files/", StringComparison.OrdinalIgnoreCase))
                relative = relative[6..];

            if (!string.IsNullOrWhiteSpace(resourceRoot))
            {
                string full = Path.Combine(resourceRoot, relative.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(full)) return;

                // 动作里没有这张图时，仍可能引用用户资源目录（resources/）或数据根里的文件。
                // 运行时 Resolve 会继续找这些位置，采纳后也能用；draftCheck 只拦「到哪儿都找不到」。
                if (File.Exists(ImageLibrary.Resolve(image, resourceRoot))) return;

                if (draftCheck)
                {
                    issues.Add(new ActionIssue(issuePath, label, unit, "image",
                        $"草稿里找不到图片：{image}（应写在 files/ 下）", IssueSeverity.error));
                    return;
                }

                issues.Add(new ActionIssue(issuePath, label, unit, "image",
                    $"找不到图片：{image}", IssueSeverity.warning));
                return;
            }

            if (!File.Exists(ImageLibrary.Resolve(image)))
                issues.Add(new ActionIssue(issuePath, label, unit, "image",
                    $"找不到图片：{image}", IssueSeverity.warning));
        }
        catch (Exception ex)
        {
            issues.Add(new ActionIssue(issuePath, label, unit, "image",
                $"图片路径无法解析：{ex.Message}", IssueSeverity.warning));
        }
    }

    // ============ 工具 ============

    /// <summary>变量路径 / 模板路径的根名字（<c>a.b[0]</c> → <c>a</c>）。</summary>
    private static string RootName(string? path)
    {
        string value = (path ?? "").Trim();
        int cut = value.IndexOfAny(new[] { '.', '[' });
        return (cut < 0 ? value : value[..cut]).Trim();
    }
}
