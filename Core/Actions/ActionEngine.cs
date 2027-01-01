using System.Diagnostics;
using LTools.Core;
using LTools.Core.Ai;
using LTools.Core.Running;
using LTools.Features.Units;

namespace LTools.Core.Actions;

/// <summary>
/// 动作执行引擎：按步骤顺序执行动作单元，处理作用域、子步骤递归、停止信号与失败策略。
/// </summary>
/// <remarks>
/// 引擎不碰 WPF，只在后台线程上跑；需要 UI 的动作单元（提示 / 输入框）自己投递到 UI 线程。
/// 变量只在本次运行内有效，不落盘。
/// </remarks>
public sealed class ActionEngine
{
    private readonly StepRegistry _registry;

    public ActionEngine(StepRegistry? registry = null) =>
        _registry = registry ?? StepRegistry.Default;

    public StepRegistry Registry => _registry;

    /// <summary>执行一个动作。失败返回 <see cref="ActionRunResult.Error"/>，不抛异常。</summary>
    public ActionRunResult Run(ActionProgram program, ActionRunOptions? options = null)
    {
        if (program == null) throw new ArgumentNullException(nameof(program));

        var opt = options ?? new ActionRunOptions();
        var started = Stopwatch.StartNew();
        var root = new VariableScope();
        var state = new ActionRunState(opt, program);
        // 慢步骤看门狗：跑完（成功 / 失败 / 停止）都会 Dispose，不留下后台计时器。
        using IDisposable? slowWatch = state.StartSlowWatch();
        var ctx = new StepContext(this, state, root, new Step { Unit = "<root>" })
        {
            Path = state.Options.PathPrefix ?? "",
            StepDefaults = program.StepDefaults,
        };

        // 正常收尾（含 flow.stop / 子动作试跑返回）先汇合异步步骤组；所有异常都收成结果，
        // 不把异常从 catch 块里再抛出去。调用本身也可能被停止 / 预算打断。
        ActionRunResult FinishNormal(bool stopped, RunStopReason stopReason)
        {
            try
            {
                AsyncGroupFailure? failure = AsyncGroupRuns.Join(ctx);
                if (failure != null)
                {
                    state.FailedStepLabel = failure.StepLabel;
                    return ActionRunResult.Failure(root.Snapshot(), state.StepCount, started.Elapsed,
                        failure.Message, failure.Exception, stopped: false,
                        state.FailedStepLabel, failure.Kind, stopReason: RunStopReason.failed);
                }

                return ActionRunResult.Success(root.Snapshot(), state.StepCount, started.Elapsed,
                    stopped: stopped, stopReason: stopReason);
            }
            catch (ActionAbortedException ex)
            {
                return ActionRunResult.Failure(root.Snapshot(), state.StepCount, started.Elapsed,
                    ex.Message, ex, stopped: true, kind: ActionErrorKind.aborted,
                    stopReason: ex.Reason == RunStopReason.none ? RunStopReason.user : ex.Reason);
            }
            catch (Exception ex)
            {
                return ActionRunResult.Failure(root.Snapshot(), state.StepCount, started.Elapsed,
                    $"等待异步步骤组失败：{ex.Message}", ex, stopped: false, state.FailedStepLabel,
                    ActionErrors.KindOf(ex));
            }
        }

        try
        {
            ValidateProgram(program);
            SeedVariables(program.Variables, root);
            root.Set(ActionVariables.FilesDir,
                Value.FromText(opt.ResourceRoot ?? AppPaths.DataRoot));
            root.Set(ActionVariables.Resources, Value.FromText(AppPaths.ResourceDir));
            ApplyInitialVariables(opt.InitialVariables, program, root, opt.Log);
            RunSteps(program.Steps, ctx);

            // 「从选中行开始」给了个对不上的路径：说清楚，别悄悄跑了个空动作。
            if (!string.IsNullOrEmpty(opt.StartPath) && !state.Started)
                throw new ActionException($"找不到起点步骤：{opt.StartPath}");

            // 分步真跑的停止点同理：路径写错 / 在起点之前都别当成「已经跑完」。
            if (!string.IsNullOrEmpty(opt.StopBeforePath) && !state.StopBeforeHit)
                throw new ActionException($"找不到停止点步骤：{opt.StopBeforePath}（或它在起点之前）");

            return FinishNormal(stopped: false, RunStopReason.none);
        }
        catch (StopSignal)
        {
            // 分步真跑的停止点属于正常收尾（不是用户按了停止）：结果照常算成功。
            return FinishNormal(stopped: !state.StopBeforeHit, RunStopReason.flowStop);
        }
        catch (ActionAbortedException ex)
        {
            return ActionRunResult.Failure(root.Snapshot(), state.StepCount, started.Elapsed,
                ex.Message, ex, stopped: true, kind: ActionErrorKind.aborted,
                stopReason: ex.Reason == RunStopReason.none ? RunStopReason.user : ex.Reason);
        }
        catch (BreakSignal)
        {
            return ActionRunResult.Failure(root.Snapshot(), state.StepCount, started.Elapsed,
                "「跳出循环」只能出现在循环体里", null, stopped: false);
        }
        catch (ContinueSignal)
        {
            return ActionRunResult.Failure(root.Snapshot(), state.StepCount, started.Elapsed,
                "「继续下一次」只能出现在循环体里", null, stopped: false);
        }
        catch (ReturnSignal)
        {
            if (opt.AllowReturn)
                return FinishNormal(stopped: false, RunStopReason.none);

            return ActionRunResult.Failure(root.Snapshot(), state.StepCount, started.Elapsed,
                "「返回」只能出现在子动作里", null, stopped: false);
        }
        catch (StepFailureException ex)
        {
            return ActionRunResult.Failure(root.Snapshot(), state.StepCount, started.Elapsed,
                ex.Message, ex.InnerException ?? ex, stopped: false, state.FailedStepLabel, ex.Kind);
        }
        catch (ActionException ex)
        {
            return ActionRunResult.Failure(root.Snapshot(), state.StepCount, started.Elapsed,
                ex.Message, ex, stopped: false, state.FailedStepLabel, ex.Kind);
        }
        catch (Exception ex)
        {
            return ActionRunResult.Failure(root.Snapshot(), state.StepCount, started.Elapsed,
                ex.Message, ex, stopped: false, state.FailedStepLabel, ActionErrors.KindOf(ex));
        }
        finally
        {
            // 失败 / 停止 / 预算 / 异常退出都不留下待汇合的异步组；正常汇合完成后这里是空操作。
            state.CancelAsyncGroups(RunStopReason.parent);
            // show 模式的 ui.xaml 窗口在这之后才能执行事件子动作（见 ActionRunState.Finished）。
            state.MarkFinished();
        }
    }

    /// <summary>
    /// 脚本里调用一个动作单元（<c>lt.Actions.RunStep</c>）：合成一步、走完整的步骤管线
    ///（参数默认值 / 类型转换、清输出、轨迹、步数预算、停止），输出以字典返回。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 用一个**子作用域**接输出，调用方的变量不会被污染；输入里的 <c>${变量}</c> 仍按调用方作用域解析。
    /// </para>
    /// <para>
    /// 只允许「单步、无 body」的单元：流程控制（<c>flow.*</c>）用 C# 控制流，子动作用 <c>lt.Actions.CallSub</c>，
    /// 脚本单元用脚本自己写，避免脚本里再套脚本；`ui.xaml` 走宿主窗口，同样不开放（见
    /// <see cref="RunStepRejection"/>）。
    /// </para>
    /// </remarks>
    internal Dictionary<string, Value> RunUnit(
        StepContext caller, string key, IReadOnlyDictionary<string, Value> inputs)
    {
        string unitKey = (key ?? "").Trim();
        if (unitKey.Length == 0) throw new ActionException("lt.Actions.RunStep 的单元键为空");

        IStepUnit unit = _registry.Get(unitKey);
        if (unit.Spec.Body != BodyKind.none)
        {
            throw new ActionException(
                $"「{unit.Spec.Name}」带子步骤，不能在脚本里按单个单元调用");
        }

        if (RunStepRejection(unitKey, unit.Spec.Name) is { } rejected)
            throw ActionErrors.Precondition(rejected);

        var step = new Step { Unit = unitKey };
        foreach (KeyValuePair<string, Value> pair in inputs)
            step.In[pair.Key] = StepArg.FromValue(pair.Value);

        // 输出写进子作用域：变量名直接用输出键，调用方看不到这些临时变量。
        // 模块单元按当前 operation 声明的输出返回（只读 / 操作级输出，不把其它操作的输出混进结果）。
        IReadOnlyList<OutputSpec> outputs = unit.Spec.Outputs;
        if (unit.Spec.DeclaresOperations)
        {
            unit.Spec.ResolveOperation(step.In, out _, out OperationSpec? operation, out bool known);
            if (known && operation != null)
            {
                outputs = unit.Spec.Outputs
                    .Where(output => operation.Outputs.Contains(output.Key, StringComparer.OrdinalIgnoreCase))
                    .ToList();
            }
        }
        foreach (OutputSpec output in outputs)
            step.Out[output.Key] = output.Key;

        var scope = new VariableScope(caller.Scope);
        var proxy = new StepContext(this, caller.State, scope, step)
        {
            Depth = caller.Depth,
            ResourceRoot = caller.ResourceRoot,
            StepDefaults = caller.StepDefaults,
        };
        RunSteps(new[] { step }, proxy, $"{caller.Path}/unit",
            caller.State.TryGetPosition(caller.Path, out _)
                ? "脚本单元"
                : $"{caller.Label} › 脚本单元");

        var result = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase);
        foreach (OutputSpec output in outputs)
        {
            result[output.Key] = scope.TryGetLocal(output.Key, out Value? value) && value != null
                ? value
                : Value.Empty;
        }

        return result;
    }

    /// <summary>
    /// 脚本里 <c>lt.Actions.RunStep</c> 不能调的单元：返回拒绝文案，能调返回 <c>null</c>。
    /// </summary>
    /// <remarks>
    /// 运行期（<see cref="RunUnit"/>）与 check 期（<c>lt.Actions.RunStep</c> 的字面量键校验）共用这一句，
    /// 免得两边说法不一致。`ui.xaml` 与脚本互斥：`inherit` 有 <c>lt.Ui.Form</c>，
    /// 要自绘窗口只能 `normal+ui` 自己建窗，而那个模式下 `lt.Actions.RunStep` 本身不可用。
    /// </remarks>
    internal static string? RunStepRejection(string unitKey, string unitName)
    {
        if (string.Equals(unitKey, "ui.xaml", StringComparison.OrdinalIgnoreCase))
        {
            return $"脚本里不能调用「{unitName}」：宿主窗口请在 inherit 下用 lt.Ui.Form；"
                   + "要自绘窗口用 normal+ui 的脚本自己建窗口";
        }

        if (unitKey.StartsWith("flow.", StringComparison.OrdinalIgnoreCase)
            || unitKey.StartsWith("sub.", StringComparison.OrdinalIgnoreCase)
            || unitKey.StartsWith("script.", StringComparison.OrdinalIgnoreCase))
        {
            return $"脚本里不能调用「{unitName}」：控制流用 C#，子动作用 lt.Actions.CallSub，脚本用 C# 直接写。";
        }

        return null;
    }

    /// <summary>执行一组步骤（循环体 / 分支体复用）。异常向调用方传播，由顶层统一收口。</summary>
    internal void RunSteps(IReadOnlyList<Step> steps, StepContext parent) =>
        RunSteps(steps, parent, parent.Path, parent.Label);

    /// <param name="pathPrefix">父级步骤路径（<c>/steps/2/then</c>）；顶层为空串。</param>
    /// <param name="labelPrefix">
    /// 子动作 / 脚本单元的显示前缀（<c>子动作「X」 › 满足时</c>）；主程序里的分支步骤位置由路径查出来。
    /// </param>
    internal void RunSteps(IReadOnlyList<Step> steps, StepContext parent, string pathPrefix, string labelPrefix)
    {
        for (int i = 0; i < steps.Count; i++)
        {
            // 同一运行的异步步骤组已在后台失败：在下一个步骤边界就把父运行停掉。
            AsyncGroupRuns.ThrowIfFailed(parent);

            var step = steps[i];
            if (step.Disabled) continue;

            string path = pathPrefix.Length == 0 ? $"/steps/{i}" : $"{pathPrefix}/{i}";
            if (parent.State.ShouldStopBefore(path)) throw new StopSignal();
            if (parent.State.ShouldSkip(path)) continue;

            string label = parent.State.TryGetPosition(path, out StepPosition position)
                ? position.Display
                : UnnumberedLabel(labelPrefix, i);

            var unit = _registry.Get(step.Unit);
            // 注释：只在编辑器里显示。放在路径 / 停止点判断之后，
            // 所以「运行到这一步之前」仍能在注释处停下；但不占步数、不进轨迹。
            if (unit.Spec.EditorOnly) continue;

            parent.State.EnterStep();
            var ctx = parent.ForStep(step);
            ctx.Path = path;
            ctx.Label = label;
            ctx.Depth = parent.Depth + 1;

            long started = Environment.TickCount64;
            StepArgs? args = null;
            ResolvedStepOptions options = StepOptions.Resolve(step, parent.StepDefaults);
            int maxAttempts = Math.Clamp(options.Retry, 0, Step.MaxRetry) + 1;
            int attempt = 1;
            bool continued = false;
            parent.State.PushStep(path, label, unit);
            try
            {
                while (true)
                {
                    try
                    {
                        args = ResolveArgs(step, unit.Spec, ctx);
                        ClearOutputs(step, unit.Spec, ctx);
                        // 等人步骤统一在这里暂停预算 / 慢步骤：单元自己弹框、自己轮询，
                        // 30 分钟运行上限不该把「用户在填表」算成动作自己的耗时。
                        IDisposable? userWait = HumanSteps.IsHuman(step) ? ctx.State.WaitForUser() : null;
                        try
                        {
                            unit.Execute(ctx, args);
                        }
                        finally
                        {
                            userWait?.Dispose();
                        }
                        break;
                    }
                    catch (ActionAbortedException ex)
                    {
                        Trace(parent, step, unit.Spec, path, label, ctx, args, StepTraceStatus.aborted,
                            started, ex.Message, attempt, maxAttempts);
                        throw;
                    }
                    catch (StopSignal)
                    {
                        Trace(parent, step, unit.Spec, path, label, ctx, args, StepTraceStatus.aborted,
                            started, "已停止", attempt, maxAttempts);
                        throw;
                    }
                    catch (BreakSignal)
                    {
                        Trace(parent, step, unit.Spec, path, label, ctx, args, StepTraceStatus.ok,
                            started, null, attempt, maxAttempts);
                        throw;
                    }
                    catch (ContinueSignal)
                    {
                        Trace(parent, step, unit.Spec, path, label, ctx, args, StepTraceStatus.ok,
                            started, null, attempt, maxAttempts);
                        throw;
                    }
                    catch (ReturnSignal)
                    {
                        Trace(parent, step, unit.Spec, path, label, ctx, args, StepTraceStatus.ok,
                            started, null, attempt, maxAttempts);
                        throw;
                    }
                    catch (Exception ex)
                    {
                        // 走到这里只剩「这一步真的失败了」：还有次数就等一会儿再来一次。
                        // 停止 / 跳出 / 继续 / 返回都是控制信号，在上面的分支里已经直接抛出，绝不重试。
                        bool retryable = ActionErrors.ShouldRetry(step.RetryOn, ex);
                        if (attempt < maxAttempts && !retryable)
                        {
                            // 配了重试次数、但这一类失败不在重试范围：说清楚，别让人以为重试没生效。
                            parent.State.Options.Log?.Invoke(
                                $"{label}「{unit.Spec.Name}」失败（{ActionErrors.Label(ActionErrors.KindOf(ex))}）" +
                                $"不在重试范围（{ActionErrors.Describe(step.RetryOn)}），直接按失败处理");
                        }

                        if (attempt < maxAttempts && retryable)
                        {
                            int wait = Math.Max(0, options.RetryDelayMs);
                            parent.State.Options.Log?.Invoke(
                                $"{label}「{unit.Spec.Name}」第 {attempt} 次失败，{wait} 毫秒后重试" +
                                $"（最多 {maxAttempts} 次）：{ex.Message}");

                            // 重试间隔必须可取消：按停止热键不该再等完这几百毫秒。
                            if (!parent.State.Wait(wait))
                            {
                                Trace(parent, step, unit.Spec, path, label, ctx, args, StepTraceStatus.aborted,
                                    started, "已停止", attempt, maxAttempts);
                                throw new ActionAbortedException("已停止", userCancelled: true);
                            }

                            attempt++;
                            continue;
                        }

                        if (options.OnFail == FailMode.@continue)
                        {
                            parent.State.RecordError(unit, ex, label);
                            parent.State.FailedStepLabel ??= label;
                            Trace(parent, step, unit.Spec, path, label, ctx, args, StepTraceStatus.continued,
                                started, ex.Message, attempt, maxAttempts);
                            continued = true;
                            break;
                        }

                        parent.State.FailedStepLabel ??= label;
                        Trace(parent, step, unit.Spec, path, label, ctx, args, StepTraceStatus.failed,
                            started, ex.Message, attempt, maxAttempts);

                        // 内层步骤已经带好了步骤位置（例如循环体里那一步），外层别再套一层。
                        if (ex is StepFailureException) throw;

                        throw new StepFailureException(
                            $"{label}「{unit.Spec.Name}」失败：{ex.Message}", ex);
                    }
                }
            }
            finally
            {
                // 无论成功 / 失败 / 「失败继续」/ 被停止，都要退一层（否则看门狗会一直盯着旧的那一步）。
                parent.State.PopStep();
            }

            if (continued) continue;

            Trace(parent, step, unit.Spec, path, label, ctx, args,
                StepTraceStatus.ok, started, null, attempt, maxAttempts);

            if (options.DelayMs > 0 && !parent.State.Wait(options.DelayMs))
                throw new ActionAbortedException("已停止", userCancelled: true);
        }
    }

    /// <summary>
    /// 子动作 / 脚本单元里的步骤没有编辑器行：写 <c>#— · 子动作「X」 › 第 1 个</c>，不假造步号。
    /// 前缀里如果已经带了上一层的 <c>#N · </c> / <c>#— · </c>，只留它后面的链。
    /// </summary>
    private static string UnnumberedLabel(string labelPrefix, int index)
    {
        string chain = labelPrefix;
        if (chain.StartsWith("#", StringComparison.Ordinal))
        {
            int dot = chain.IndexOf(" · ", StringComparison.Ordinal);
            chain = dot < 0 ? "" : chain[(dot + 3)..];
        }

        string at = chain.Length == 0 ? $"第 {index + 1} 个" : $"{chain} › 第 {index + 1} 个";
        return $"#— · {at}";
    }

    /// <summary>
    /// 执行前把这一步 <c>out</c> 映射到的变量清成该输出类型的零值。
    /// </summary>
    /// <remarks>
    /// 「声明了但这个 operation 没写」的输出以前会读到**上一步的旧值**，而且不报错
    /// （<c>docs/action-units.md</c>）。参数在清空**之前**求值，所以把变量同时当输入、
    /// 或 <c>flow.set</c> 的自我赋值 / 追加都不受影响。
    /// </remarks>
    private static void ClearOutputs(Step step, UnitSpec spec, StepContext ctx)
    {
        foreach (var pair in step.Out)
        {
            string variable = pair.Value;
            if (string.IsNullOrWhiteSpace(variable)) continue;

            ValueKind? kind = spec.Outputs
                .FirstOrDefault(o => string.Equals(o.Key, pair.Key, StringComparison.OrdinalIgnoreCase))?.Type;

            ctx.Scope.Seed(variable, Zero(kind));
        }
    }

    /// <summary>某个输出类型的「空值」：布尔 false、数字 0、列表空、对象空、文本 / 任意为空文本。</summary>
    private static Value Zero(ValueKind? kind) => kind switch
    {
        ValueKind.@bool => Value.FromBool(false),
        ValueKind.number => Value.FromNumber(0),
        ValueKind.list => Value.FromList(),
        ValueKind.@object => Value.Object(),
        _ => Value.Empty,
    };

    /// <summary>发一条轨迹；<c>StepTrace</c> 回调抛异常时吞掉（调试信息不该毁掉动作）。</summary>
    private static void Trace(StepContext parent, Step step, UnitSpec spec, string path, string label,
        StepContext ctx, StepArgs? args, StepTraceStatus status, long started, string? error,
        int attempt = 1, int maxAttempts = 1)
    {
        var callback = parent.State.Options.StepTrace;
        if (callback == null) return;

        try
        {
            callback(new StepTrace(path, label, ctx.Depth, step.Unit, spec.Name, status,
                Environment.TickCount64 - started, error,
                CaptureOutputs(step, ctx), CaptureInputs(args), attempt, maxAttempts));
        }
        catch
        {
            // 面板已经关掉 / 回调自己出错：不影响执行
        }
    }

    /// <summary>
    /// 这一步实际拿到的参数（按参数声明顺序）。只收「有值」的：
    /// 没填又没默认值的参数运行时就是空值，列出来只会把有用的那几项挤掉。
    /// 参数求值本身失败时 <paramref name="args"/> 为 null，此时记空表——错误信息已经说明问题。
    /// </summary>
    private static IReadOnlyDictionary<string, Value> CaptureInputs(StepArgs? args)
    {
        if (args == null) return EmptyOutputs;

        var values = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in args.Values)
            if (args.Has(pair.Key)) values[pair.Key] = pair.Value;
        return values;
    }

    private static IReadOnlyDictionary<string, Value> CaptureOutputs(Step step, StepContext ctx)
    {
        if (step.Out.Count == 0) return EmptyOutputs;

        var values = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in step.Out)
        {
            if (string.IsNullOrWhiteSpace(pair.Value)) continue;
            if (ctx.Scope.TryGet(pair.Value, out var value)) values[pair.Key] = value;
        }
        return values;
    }

    private static readonly IReadOnlyDictionary<string, Value> EmptyOutputs =
        new Dictionary<string, Value>();

    /// <summary>子动作递归深度上限。</summary>
    public const int MaxSubActionDepth = 8;

    /// <summary>
    /// 按 id 找子动作：动作内 → 暂存区的子动作草稿（只在草稿环境）→ 全局库。
    /// </summary>
    /// <param name="program">
    /// 内联跑草稿时传草稿程序：动作内子动作从这份里找，而不是从本次运行的正式动作里找。
    /// 为空 = 用 <paramref name="state"/> 的正式动作。
    /// </param>
    /// <param name="resourceRoot">
    /// 当前作用域的资源根；只有它在 <c>staging/</c> 下（草稿环境）才会把草稿子动作算进来。
    /// 为空 = 用本次运行的资源根。
    /// </param>
    internal SubActionDef? ResolveSubAction(ActionRunState state, string id, ActionProgram? program = null,
        string? resourceRoot = null) =>
        ResolveSubActionFor(state, id, program, resourceRoot).Def;

    /// <summary>
    /// 界面事件（<c>ui.xaml</c> 的 <c>sub:</c> / <c>tickAction</c>）的引用解析：
    /// 动作内先按 id、再按名字；之后才查草稿 / 公共库（它们只认 id）。
    /// </summary>
    internal SubActionDef? ResolveSubActionRef(ActionRunState state, string reference,
        ActionProgram? program = null, string? resourceRoot = null)
    {
        LocalSubActionMatch local = SubActionRefResolver.ResolveLocal(program ?? state.Program, reference);
        if (local.Ambiguous)
            throw ActionErrors.Precondition(
                SubActionRefResolver.AmbiguousMessage(reference, local.Candidates));
        if (local.Def != null) return local.Def;

        return ResolveSubAction(state, SubActionRefResolver.Normalize(reference), program, resourceRoot);
    }

    /// <summary>同 <see cref="ResolveSubAction"/>，但把「命中的草稿」一起带回来（要切资源根）。</summary>
    internal (SubActionDef? Def, DraftSubAction? Draft) ResolveSubActionFor(ActionRunState state, string id,
        ActionProgram? program, string? resourceRoot)
    {
        id = (id ?? "").Trim();
        if (id.Length == 0) return (null, null);

        // 动作内子动作优先：它们只属于本次运行的动作，不经过全局库。
        // 本地 id 是 slug（如 print），全局是 ULID，两者实际不会撞；撞了也按本地算。
        var locals = (program ?? state.Program).SubActions;
        foreach (var local in locals)
        {
            if (string.Equals((local.Id ?? "").Trim(), id, StringComparison.OrdinalIgnoreCase))
                return (local, null);
        }

        // 「调用子动作」也认标题：先按动作内名称（唯一），再按公共库名称（唯一）。
        SubActionDef? localByName = FindSubActionByName(locals, id);
        if (localByName != null) return (localByName, null);

        // 草稿环境里草稿优先：试运行要能跑到还没采纳的改动。
        string? scope = resourceRoot ?? state.Options.ResourceRoot;
        if (DraftSubActions.IsDraftRoot(scope) && DraftSubActions.TryLoad(id) is { } draft)
            return (draft.Def, draft);

        var resolver = state.Options.SubActionResolver ?? SubActionStore.Load;
        SubActionDef? resolved = resolver(id);
        return (resolved ?? FindSubActionByName(SubActionStore.LoadAll(), id), null);
    }

    /// <summary>按标题找子动作；同名多个时直接报错，不替用户猜。</summary>
    private static SubActionDef? FindSubActionByName(IEnumerable<SubActionDef> defs, string name)
    {
        List<SubActionDef> matches = defs
            .Where(def => string.Equals((def.Name ?? "").Trim(), name, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (matches.Count == 1) return matches[0];
        if (matches.Count > 1)
            throw ActionErrors.Precondition(
                $"子动作标题「{name}」不唯一（{matches.Count} 个同名子动作）；请改用子动作 Id");
        return null;
    }

    /// <summary>
    /// 直接跑一个子动作并把它声明为 <c>output</c> 的变量收成字典（界面事件用）。
    /// </summary>
    /// <remarks>
    /// 复用 <see cref="RunSubAction"/> 的校验 / 深度限制 / 错误包装，不另写一套；
    /// 调用方的「输出映射」在这里就是「输出变量名 → 同名变量」，跑完从作用域读回来。
    /// </remarks>
    internal Dictionary<string, Value> RunSubActionWithInputs(
        ActionRunState state, string reference, IReadOnlyDictionary<string, Value> inputs)
    {
        SubActionDef def = ResolveSubActionRef(state, reference)
            ?? throw new ActionException($"找不到子动作：{SubActionRefResolver.Normalize(reference)}");

        var outputs = def.Variables
            .Where(v => v.Direction == VariableDirection.output)
            .Select(v => (v.Key ?? "").Trim())
            .Where(k => k.Length > 0)
            .ToList();

        var outMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string key in outputs) outMap[key] = key;

        var scope = new VariableScope();
        var caller = new StepContext(this, state, scope, new Step { Unit = "<ui-event>" }, outMap,
            (key, value) =>
            {
                if (outMap.TryGetValue(key, out string? name)) scope.Set(name, value);
            })
        {
            Path = "/ui",
            Label = "界面事件",
            Depth = 1,
            StepDefaults = state.Program.StepDefaults,
        };

        var values = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, Value> pair in inputs) values[pair.Key] = pair.Value;
        RunSubAction(caller, def.Id, new StepArgs(values, values.Keys));

        var result = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase);
        foreach (string key in outputs)
            if (scope.TryGetLocal(key, out Value? value) && value != null)
                result[key] = value;
        return result;
    }

    /// <summary>调用一个子动作：新作用域、按输入变量名传值、输出按步骤的 out 映射写回。</summary>
    internal void RunSubAction(StepContext caller, string id, StepArgs args)
    {
        (SubActionDef? resolved, DraftSubAction? draft) =
            ResolveSubActionFor(caller.State, id, caller.ProgramOverride, caller.ResourceRoot);
        var def = resolved ?? throw new ActionException($"找不到子动作：{id}");

        string label = string.IsNullOrWhiteSpace(def.Name) ? id : def.Name!;
        if (caller.State.SubActionDepth >= MaxSubActionDepth)
            throw new ActionException(
                $"子动作调用层数超过上限（{MaxSubActionDepth}）：{label}");

        var declared = new HashSet<string>(
            def.Variables.Select(v => v.Key?.Trim() ?? ""), StringComparer.OrdinalIgnoreCase);
        foreach (string key in args.Values.Keys)
        {
            if (string.Equals(key, "subAction", StringComparison.OrdinalIgnoreCase)) continue;
            if (!declared.Contains(key))
                throw new ActionException($"子动作「{label}」没有输入「{key}」");
        }

        // 必填声明：调用步骤与其它入口（界面事件 / 脚本 / HTTP 路由）都从这里过。
        var missing = new List<string>();
        foreach (VariableDef variable in def.Variables)
        {
            if (variable.Direction != VariableDirection.input) continue;
            string key = variable.Key?.Trim() ?? "";
            if (key.Length == 0) continue;

            bool provided = args.Has(key);
            Value? value = provided ? args.TryGet(key) : null;
            if (SubActionParams.IsMissingAtRuntime(variable, provided, value))
                missing.Add(key);
        }

        if (missing.Count > 0)
        {
            throw ActionErrors.Precondition(
                $"子动作「{label}」缺少必填参数：{string.Join("、", missing)}");
        }

        bool local = (caller.ProgramOverride ?? caller.State.Program).SubActions
            .Any(s => string.Equals((s.Id ?? "").Trim(), id, StringComparison.OrdinalIgnoreCase));
        string? resourceRoot = local
            ? caller.ResourceRoot
            : draft?.FilesRoot ?? SubActionStore.ResourceRootFor(id);
        // __files 没有根时退回数据根（老约定）；ctx.ResourceRoot 保持 null，
        // 免得「没有 files/」被当成一个真实目录（相对工作目录会解析到数据根的父目录）。
        string filesValue = resourceRoot ?? AppPaths.DataRoot;

        caller.State.SubActionDepth++;
        try
        {
            var scope = new VariableScope();
            scope.Set(ActionVariables.FilesDir, Value.FromText(filesValue));
            scope.Set(ActionVariables.Resources, Value.FromText(AppPaths.ResourceDir));
            foreach (var variable in def.Variables)
            {
                string key = variable.Key?.Trim() ?? "";
                if (key.Length == 0) continue;
                scope.Seed(key, args.Has(key) ? args.Get(key) : variable.Seed());
            }

            var ctx = new StepContext(this, caller.State, scope, new Step { Unit = "<subaction>" })
            {
                Path = $"{caller.Path}/sub/{id}",
                // 主程序里的调用不带调用方的 #N：子动作没有编辑器行，位置只写它自己的名字。
                Label = caller.State.TryGetPosition(caller.Path, out _)
                    ? $"子动作「{label}」"
                    : caller.Label.Length == 0
                        ? $"子动作「{label}」"
                        : $"{caller.Label} › 子动作「{label}」",
                Depth = caller.Depth + 1,
                ResourceRoot = resourceRoot,
                StepDefaults = new ActionStepDefaults(),
            };

            // 「返回」是子动作自己的正常出口：吞掉信号，输出照常写回。
            try { RunSteps(def.Steps, ctx); }
            catch (ReturnSignal) { }

            foreach (var variable in def.Variables)
            {
                if (variable.Direction != VariableDirection.output) continue;
                string key = variable.Key?.Trim() ?? "";
                if (key.Length == 0 || !scope.TryGetLocal(key, out var value) || value == null) continue;

                // 声明了 output 却一次都没写：调用方拿到的是默认值。不失败（老动作照常跑），
                // 但每个运行只提醒一次，别让循环里调 100 次刷 100 条。
                if (!scope.WasWritten(key))
                {
                    string subId = (def.Id ?? "").Trim();
                    caller.State.WarnOnce($"sub-output-not-assigned:{(subId.Length > 0 ? subId : label)}:{key}",
                        $"子动作「{label}」声明的输出「{key}」这次没有被赋值，调用方拿到的是默认值");
                }

                caller.SetOutput(key, value);
            }
        }
        catch (ActionAbortedException) { throw; }
        catch (StopSignal) { throw; }
        // 跳出循环 / 继续下一次只对子动作自己的循环有效：跑到调用方的循环上是语义错误，说清楚。
        catch (BreakSignal)
        {
            throw new ActionException(
                $"子动作「{label}」里用了「跳出循环」，但它不在子动作自己的循环里（不会作用到调用方）");
        }
        catch (ContinueSignal)
        {
            throw new ActionException(
                $"子动作「{label}」里用了「继续下一次」，但它不在子动作自己的循环里（不会作用到调用方）");
        }
        catch (StepFailureException) { throw; }   // 里面已经带好位置（含「子动作「x」」）
        catch (ActionException ex)
        {
            throw new ActionException($"子动作「{label}」失败：{ex.Message}", ex);
        }
        finally
        {
            caller.State.SubActionDepth--;
        }
    }

    /// <summary>
    /// 把一段草稿程序**内联**跑在本次运行里（暂存区「运行暂存」动作单元用）：新作用域、按草稿变量表播种默认值，
    /// 跑完返回那层作用域的变量快照。与试运行（<c>AiRuns</c>）不同，它不另起一次运行、不抢互斥，
    /// 所以能作为普通步骤出现在动作中间。
    /// </summary>
    /// <remarks>
    /// 草稿自己的动作内子动作按草稿程序解析（见 <see cref="StepContext.ProgramOverride"/>）；
    /// 「返回」是草稿的正常出口；「跳出循环 / 继续下一次」跑到本步骤上就是语义错误。
    /// </remarks>
    internal IReadOnlyDictionary<string, Value> RunProgramInline(
        StepContext caller, ActionProgram program, string label, string? resourceRoot)
    {
        if (caller.State.SubActionDepth >= MaxSubActionDepth)
            throw new ActionException(
                $"内联运行层数超过上限（{MaxSubActionDepth}）：{label}");

        caller.State.SubActionDepth++;
        try
        {
            var scope = new VariableScope();
            scope.Set(ActionVariables.FilesDir, Value.FromText(resourceRoot ?? AppPaths.DataRoot));
            scope.Set(ActionVariables.Resources, Value.FromText(AppPaths.ResourceDir));
            SeedVariables(program.Variables, scope);

            var ctx = new StepContext(this, caller.State, scope, new Step { Unit = "<draft>" })
            {
                Path = $"{caller.Path}/draft",
                Label = caller.Label.Length == 0
                    ? label
                    : $"{caller.Label} › {label}",
                Depth = caller.Depth + 1,
                ResourceRoot = resourceRoot,
                ProgramOverride = program,
                StepDefaults = program.StepDefaults,
            };

            try { RunSteps(program.Steps, ctx); }
            catch (ReturnSignal) { }
            return scope.Snapshot();
        }
        catch (ActionAbortedException) { throw; }
        catch (StopSignal) { throw; }
        catch (BreakSignal)
        {
            throw new ActionException(
                $"「{label}」里用了「跳出循环」，但它不在自己的循环里（不会作用到调用方）");
        }
        catch (ContinueSignal)
        {
            throw new ActionException(
                $"「{label}」里用了「继续下一次」，但它不在自己的循环里（不会作用到调用方）");
        }
        catch (StepFailureException) { throw; }   // 里面已经带好位置
        catch (ActionException ex)
        {
            throw new ActionException($"「{label}」失败：{ex.Message}", ex);
        }
        finally
        {
            caller.State.SubActionDepth--;
        }
    }

    internal StepArgs ResolveArgs(Step step, UnitSpec spec, StepContext ctx)
    {
        var values = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase);
        var provided = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var input in spec.Inputs)
        {
            // 不可见参数不解析用户写的值：它只对别的选项有意义（「单击」里的 dx/dy、
            // 「截图」之外的轮询间隔…），残留的 ${变量} / 取值不该把这一步拖失败。
            // 运行按 Default 处理，与编辑器保存时丢掉隐藏行同口径（校验器只提醒不报错）。
            bool visible = VisibleWhen.IsVisible(input, step.In, spec);

            Value value;
            if (visible && step.In.TryGetValue(input.Key, out var arg))
            {
                provided.Add(input.Key);
                written.Add(input.Key);
                try { value = arg.Resolve(ctx, renderLiteral: !input.Raw); }
                catch (ActionException ex)
                {
                    throw new ActionException($"参数「{input.Label}」求值失败：{ex.Message}", ex);
                }
            }
            else if (input.Default != null)
            {
                provided.Add(input.Key);
                value = input.Default;
            }
            else if (input.Required && visible)
            {
                throw new ActionException($"「{spec.Name}」缺少必填参数「{input.Label}」");
            }
            else
            {
                value = Value.Empty;
            }

            try { values[input.Key] = provided.Contains(input.Key) ? CoerceInput(input, value) : Value.Empty; }
            catch (ActionException ex)
            {
                throw new ActionException($"参数「{input.Label}」类型不对：{ex.Message}", ex);
            }
        }

        foreach (var extra in step.In)
        {
            if (spec.Inputs.Any(input => string.Equals(input.Key, extra.Key, StringComparison.OrdinalIgnoreCase)))
                continue;

            if (!spec.DynamicInputs)
                throw new ActionException($"「{spec.Name}」没有参数「{extra.Key}」（检查拼写）");

            // 动态参数（如子动作的输入变量）：保留原始类型，不做类型转换。
            provided.Add(extra.Key);
            written.Add(extra.Key);
            try { values[extra.Key] = extra.Value.Resolve(ctx); }
            catch (ActionException ex)
            {
                throw new ActionException($"参数「{extra.Key}」求值失败：{ex.Message}", ex);
            }
        }

        return new StepArgs(values, provided, written);
    }

    /// <summary>
    /// 绑定参数时的类型转换（唯一一处做隐式转换的地方）。
    /// </summary>
    /// <remarks>
    /// 列表参数允许直接写字面量（<c>a,b,c</c> / 每行一项）：参数框里本来就没法写列表，
    /// 以前只能先摆一个「拆分」步骤。拆法统一走 <see cref="ListText.Parse"/>，
    /// 变量引用（<c>${列表}</c>）仍然解析成列表本身，不会被再拆一次。
    /// </remarks>
    private static Value CoerceInput(InputSpec input, Value value)
    {
        // 空文本也算空列表（和 Value.AsList 一致）：声明的类型是「文本」的变量
        // 常被拿来当累加器，第一次往里追加时值是空文本，不该在这里报类型错。
        if (input.Type == ValueKind.list && value.Kind == ValueKind.text)
        {
            if (!ListText.TryParseDefault(ValueKind.list, value.AsText(),
                    out Value? list, out string error))
                throw new ActionException(error);

            return list ?? Value.FromList();
        }

        return value.Coerce(input.Type);
    }

    private void ValidateProgram(ActionProgram program)
    {
        var variables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var variable in program.Variables)
        {
            string key = variable.Key?.Trim() ?? "";
            if (key.Length == 0) throw new ActionException("变量声明缺少 key");
            if (IsBuiltIn(key))
                throw new ActionException($"「{key}」是引擎内置变量，不能再声明");
            if (!variables.Add(key))
                throw new ActionException($"变量「{key}」重复声明");
        }

        if (StepBody.FirstProblem(program.Steps) is string bodyProblem)
            throw new ActionException(bodyProblem);

        ValidateSteps(program.Steps);
    }

    /// <summary>引擎注入的只读内置变量（不能声明、不能作为输出写入）。</summary>
    private static bool IsBuiltIn(string? name) =>
        string.Equals(name, ActionVariables.FilesDir, StringComparison.OrdinalIgnoreCase)
        || string.Equals(name, ActionVariables.Resources, StringComparison.OrdinalIgnoreCase);

    private void ValidateSteps(IEnumerable<Step> steps)
    {
        foreach (var step in steps)
        {
            _ = _registry.Get(step.Unit);   // 未知动作单元在这里就报，别留到运行时

            // 输出写到内置变量会把资源根 / 资源目录改掉，后面所有步骤都跟着错。
            foreach (string variable in step.Out.Values)
            {
                if (IsBuiltIn(variable))
                    throw new ActionException($"「{variable}」是引擎内置变量，不能赋值");
            }

            ValidateSteps(step.Body);
            ValidateSteps(step.Then);
            ValidateSteps(step.Else);
            foreach (Branch branch in step.Elif) ValidateSteps(branch.Steps);
            foreach (ParallelBranch branch in step.Branches) ValidateSteps(branch.Steps);
        }
    }

    private static void SeedVariables(IEnumerable<VariableDef> variables, VariableScope scope)
    {
        foreach (var variable in variables)
            scope.Seed(variable.Key, variable.Seed());
    }

    /// <summary>
    /// 把外部给的初始变量盖到根作用域上：只认变量表里已声明的同名变量，按声明类型 Coerce；
    /// 未声明的忽略（老动作不因事件源加了变量而失败）。单个变量出错只记日志、不中断整次运行。
    /// </summary>
    private static void ApplyInitialVariables(
        IReadOnlyDictionary<string, Value>? initial, ActionProgram program,
        VariableScope scope, Action<string>? log)
    {
        if (initial == null || initial.Count == 0) return;

        var declared = new Dictionary<string, VariableDef>(StringComparer.OrdinalIgnoreCase);
        foreach (var v in program.Variables)
            if (!string.IsNullOrWhiteSpace(v.Key)) declared[v.Key.Trim()] = v;

        foreach (var (key, value) in initial)
        {
            if (!declared.TryGetValue(key, out var def))
            {
                log?.Invoke($"初始变量「{key}」在变量表里没有声明，已忽略");
                continue;
            }
            try { scope.Seed(def.Key, value.Coerce(def.Type)); }
            catch (Exception ex) { log?.Invoke($"初始变量「{key}」类型转换失败：{ex.Message}"); }
        }
    }
}
