namespace LTools.Core.Actions;

/// <summary>执行一个步骤时的上下文。</summary>
public sealed class StepContext
{
    private readonly IReadOnlyDictionary<string, string> _outputMap;
    private readonly Action<string, Value> _emit;

    internal StepContext(
        ActionEngine engine,
        ActionRunState state,
        VariableScope scope,
        Step step,
        IReadOnlyDictionary<string, string>? outputMap = null,
        Action<string, Value>? emit = null)
    {
        Engine = engine;
        State = state;
        Scope = scope;
        Step = step;
        ResourceRoot = state.Options.ResourceRoot;
        _outputMap = outputMap ?? new Dictionary<string, string>();
        _emit = emit ?? ((_, _) => { });
    }

    public ActionEngine Engine { get; }

    public VariableScope Scope { get; }

    public Step Step { get; }

    /// <summary>
    /// 内联跑草稿程序时的那份程序：动作内子动作按这份解析，而不是按本次运行的正式动作。
    /// 只有 <see cref="ActionEngine.RunProgramInline"/> 会设，其它时候为 <c>null</c>。
    /// </summary>
    internal ActionProgram? ProgramOverride { get; init; }

    /// <summary>
    /// 当前执行单元沿用的动作级默认步骤选项：根动作 / 内联草稿取各自动作的 StepDefaults，
    /// 子动作使用内置默认（<see cref="ActionStepDefaults"/> 的默认值）。
    /// </summary>
    public ActionStepDefaults StepDefaults { get; init; } = new();

    /// <summary>步骤路径（<c>/steps/2/then/0</c>）：运行轨迹与编辑器定位用，与运行时步数无关。</summary>
    public string Path { get; internal set; } = "";

    /// <summary>给人看的步骤位置（<c>#3 · 否则 › 第 1 个</c>；子动作里是 <c>#— · …</c>）。</summary>
    public string Label { get; internal set; } = "";

    /// <summary>步骤嵌套深度（顶层为 1）。</summary>
    public int Depth { get; internal set; }

    public IReadOnlyDictionary<string, string> OutputMap => _outputMap;

    public CancellationToken Token => State.Token;

    public int CursorX => State.CursorX;

    public int CursorY => State.CursorY;

    public int MaxLoopIterations => State.MaxLoopIterations;

    /// <summary>
    /// 当前作用域的资源根：动作 / 草稿的 <c>files/</c>；进入公共子动作后切到它自己的
    /// <c>subactions/&lt;id&gt;/files</c>，返回时恢复调用方。为空 = 按常规资源顺序解析。
    /// </summary>
    public string? ResourceRoot { get; internal set; }

    /// <summary>
    /// 本次是常驻运行（<see cref="ActionRunOptions.Unlimited"/> 只给常驻正式运行）。
    /// 宏回放据此记住「这一段属于常驻」，常驻停止键只停自己那一份回放。
    /// </summary>
    public bool Resident => State.Options.Unlimited;

    /// <summary>截图前收不收 LTools 自己的窗口（只有编辑器试运行才收）。</summary>
    public bool HideOwnWindows => State.Options.HideOwnWindows;

    /// <summary>本次运行最近一次被「失败继续」吞掉的错误文本。</summary>
    public string LastError => State.LastError;

    /// <summary>最近一次被吞掉的错误发生在哪一步（<c>#3 · 否则 › 第 1 个</c>）；没有错误时为空。</summary>
    public string LastErrorStep => State.LastErrorLabel;

    /// <summary>最近一次被吞掉的错误是哪个动作单元（名字）。</summary>
    public string LastErrorStepUnit => State.LastErrorUnit;

    /// <summary>最近一次被吞掉的错误属于哪一类。</summary>
    public ActionErrorKind LastErrorKind => State.LastErrorKind;

    internal ActionRunState State { get; }

    /// <summary>写出一个输出；如果步骤没有把它映射到变量，则什么也不做。</summary>
    public void SetOutput(string key, Value value) => _emit(key, value ?? Value.Empty);

    /// <summary>该输出是否映射到了变量（循环动作单元可用它避免无意义的赋值）。</summary>
    public bool HasOutput(string key) => _outputMap.ContainsKey(key);

    /// <summary>执行当前步骤的子步骤（循环体 / 分组 / 分支体）。子步骤的路径挂在当前步骤下面。</summary>
    public void RunBody(IReadOnlyList<Step> steps)
    {
        string branch = ReferenceEquals(steps, Step.Body) ? "body"
            : ReferenceEquals(steps, Step.Then) ? "then"
            : ReferenceEquals(steps, Step.Else) ? "else"
            : throw new ActionException("RunBody 只接受循环体 / 分组 / 满足时 / 否则；并行分支由子运行执行");

        bool group = Engine.Registry.TryGet(Step.Unit, out var unit) && unit.Spec.Body == BodyKind.group;
        string branchLabel = branch switch
        {
            "then" => "满足时",
            "else" => "否则",
            _ => group ? "分组" : "循环体",
        };

        Engine.RunSteps(steps, this,
            $"{Path}/{branch}",
            Label.Length == 0 ? branchLabel : $"{Label} › {branchLabel}");
    }

    /// <summary>执行一条「否则如果」分支（条件已判过）；路径与标签带上是第几支。</summary>
    public void RunElif(IReadOnlyList<Step> steps, int number)
    {
        string label = $"否则如果 {number}";
        Engine.RunSteps(steps, this,
            $"{Path}/elif{number}",
            Label.Length == 0 ? label : $"{Label} › {label}");
    }

    /// <summary>
    /// 跑一轮循环体：「继续下一次」/「跳出循环」在这里收掉（不再往上冒）。
    /// </summary>
    /// <remarks>
    /// 只管「跑一轮」，不管间隔：两轮之间要歇多久是循环类动作单元自己的
    /// 「每轮间隔」参数（<c>intervalMs</c>），由调用方在下一轮开始前调
    /// <see cref="WaitLoopInterval"/>。步骤选项里的「执行后等待」始终只属于这一步本身，
    /// 循环步骤上填的仍然是整段循环跑完后等一次。
    /// </remarks>
    /// <returns>false = 这一轮遇到「跳出循环」，调用方应结束循环。</returns>
    public bool RunLoopIteration()
    {
        bool stop = false;
        try { RunBody(Step.Body); }
        catch (ContinueSignal) { }
        catch (BreakSignal) { stop = true; }
        return !stop;
    }

    /// <summary>
    /// 循环的「每轮间隔」：两轮之间等一会儿（0 = 不等）。
    /// 只在确定还有下一轮时才调，所以最后一轮跑完（以及本轮「跳出循环」之后）不会多等一次。
    /// </summary>
    public void WaitLoopInterval(int milliseconds)
    {
        if (milliseconds <= 0) return;
        if (!Wait(milliseconds))
            throw new ActionAbortedException("已停止", userCancelled: true);
    }

    /// <summary>调用一个子动作（输入按变量名从 <paramref name="args"/> 取，输出按步骤 out 映射写回）。</summary>
    public void RunSubAction(string id, StepArgs args) => Engine.RunSubAction(this, id, args);

    /// <summary>重新求值当前步骤的参数（条件循环每轮都要重新取值）。</summary>
    internal StepArgs ResolveArgs() =>
        Engine.ResolveArgs(Step, Engine.Registry.Get(Step.Unit).Spec, this);

    /// <summary>可取消等待；返回 false 表示被用户停止。</summary>
    public bool Wait(int milliseconds) => State.Wait(milliseconds);

    /// <summary>进入循环一轮（取消 / 时间检查）。</summary>
    public void EnterIteration() => State.EnterIteration();

    internal StepContext ForStep(
        Step step,
        IReadOnlyDictionary<string, string>? outputMap = null,
        Action<string, Value>? emit = null)
    {
        var map = outputMap ?? step.Out;
        return new StepContext(
            Engine,
            State,
            Scope,
            step,
            map,
            emit ?? ((key, value) =>
            {
                if (map.TryGetValue(key, out string? variable) && !string.IsNullOrWhiteSpace(variable))
                    Scope.Set(variable, value);
            }))
        {
            ResourceRoot = ResourceRoot,
            ProgramOverride = ProgramOverride,
            StepDefaults = StepDefaults,
        };
    }
}
