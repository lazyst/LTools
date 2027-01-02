using System.Text.RegularExpressions;
using LTools.Features.Units;

namespace LTools.Core.Actions;

/// <summary>
/// 内置流程动作单元。控制流不是节点图：<c>if</c> / 循环本身就是普通步骤，
/// 分支体放在步骤的 <c>then</c> / <c>else</c> / <c>body</c> 里。
/// </summary>
internal static class FlowUnits
{
    public static void RegisterAll(StepRegistry registry)
    {
        registry.Register(new SetUnit());
        registry.Register(new IfUnit());
        registry.Register(new RepeatUnit());
        registry.Register(new ForEachUnit());
        registry.Register(new WhileUnit());
        registry.Register(new BreakUnit());
        registry.Register(new ContinueUnit());
        registry.Register(new StopUnit());
        registry.Register(new ReturnUnit());
        registry.Register(new GroupUnit());
        registry.Register(new DelayUnit());
        registry.Register(new SubRunUnit());
        registry.Register(new CommentUnit());
    }

    /// <summary>条件比较（<c>flow.if</c> / <c>flow.while</c> 共用）。</summary>
    internal static class Compare
    {
        /// <summary>需要「右值」的比较方式（其余一元判断，右值不显示）。</summary>
        public static readonly string[] BinaryOps =
        {
            "equals", "notEquals", "contains", "notContains", "startsWith", "endsWith",
            "regex", "greater", "less", "greaterOrEqual", "lessOrEqual",
        };

        /// <summary>
        /// 全部比较方式（唯一清单）：显式否定（不等于 / 不包含 / 不为空 / 为假）保留为独立方式，
        /// 条件行上的「取反」仍可用；命中 / 激活类（found / notFound / active / notActive）不再单设，
        /// 改用 isTrue / isFalse 的真值与成员路径判断。
        /// </summary>
        public static readonly string[] Ops =
        {
            "equals", "notEquals", "contains", "notContains", "startsWith", "endsWith",
            "regex", "isEmpty", "isNotEmpty", "greater", "less", "greaterOrEqual",
            "lessOrEqual", "isTrue", "isFalse",
        };

        /// <summary>比较方式是否需要右值。</summary>
        public static bool NeedsRight(string op) =>
            BinaryOps.Contains(op ?? "", StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// 一组条件是否成立：<see cref="ConditionMatch.all"/> 全中才算（且），
        /// <see cref="ConditionMatch.any"/> 任一命中就算（或）。按行短路，空组 = 不成立。
        /// </summary>
        /// <param name="set">条件组（步骤 / 否则如果那一支的）。</param>
        /// <param name="ctx">求值作用域（变量在这里读）。</param>
        /// <param name="label">出错时指路用的位置（「如果」/「否则如果 1」/「条件循环」）。</param>
        public static bool Satisfied(ConditionSet? set, StepContext ctx, string label)
        {
            if (set == null || set.Rows.Count == 0) return false;

            bool any = set.Match == ConditionMatch.any;
            for (int i = 0; i < set.Rows.Count; i++)
            {
                bool hit = Row(set.Rows[i], ctx, label, i + 1);
                if (any && hit) return true;
                if (!any && !hit) return false;
            }

            return !any;
        }

        private static bool Row(ConditionRow row, StepContext ctx, string label, int number)
        {
            string op = (row.Op ?? "").Trim();
            if (op.Length == 0)
                throw new ActionException($"「{label}」的第 {number} 个条件还没选比较方式");

            Value left = row.Left?.Resolve(ctx) ?? Value.Empty;
            Value right = row.Right?.Resolve(ctx) ?? Value.Empty;

            bool ok = Test(left, op, right);
            return row.Negate ? !ok : ok;
        }

        public static bool Test(Value left, string op, Value right)
        {
            op = (op ?? "").Trim();
            string text = left.AsText();
            string operand = right.AsText();

            return op switch
            {
                "equals" => left.LooseEquals(right),
                "notEquals" => !left.LooseEquals(right),
                "contains" => text.Contains(operand, StringComparison.OrdinalIgnoreCase),
                "notContains" => !text.Contains(operand, StringComparison.OrdinalIgnoreCase),
                "startsWith" => text.StartsWith(operand, StringComparison.OrdinalIgnoreCase),
                "endsWith" => text.EndsWith(operand, StringComparison.OrdinalIgnoreCase),
                "regex" => RegexMatch(text, operand),
                "isEmpty" => IsEmpty(left),
                "isNotEmpty" => !IsEmpty(left),
                "greater" => left.AsNumber() > right.AsNumber(),
                "less" => left.AsNumber() < right.AsNumber(),
                "greaterOrEqual" => left.AsNumber() >= right.AsNumber(),
                "lessOrEqual" => left.AsNumber() <= right.AsNumber(),
                "isTrue" => Truthy(left),
                "isFalse" => !Truthy(left),
                _ => throw new ActionException($"未知比较方式：{op}"),
            };
        }

        /// <summary>
        /// 布尔真值（<c>isTrue</c>）：布尔按自身、数字非 0、列表 / 对象非空；
        /// 对象成员按 <c>active</c> → <c>found</c> → <c>flag</c> 的优先级取真值（先后有就先用哪个），
        /// 都没有再看对象是否非空。
        /// </summary>
        /// <remarks>
        /// 文本只认 true/false/1/0/yes/no/on/off，别的文本一律报错。
        /// 以前这里退回「文本非空即真」，于是把变量名当文本写进左值（<c>"found"</c> 而不是
        /// <c>${found}</c>）就永远成立，看起来像「如果永远进 then」（用户报过）。
        /// 宁可报一句能照着改的错，也不要悄悄判成 true。
        /// 对象同时带 active / found 时，要判具体成员请写变量成员路径（<c>${obj.active}</c> / <c>${obj.found}</c>）。
        /// </remarks>
        private static bool Truthy(Value value)
        {
            switch (value.Kind)
            {
                case ValueKind.list:
                    return value.Items.Count > 0;

                case ValueKind.@object:
                    if (value.Members.TryGetValue("active", out var active)) return Truthy(active);
                    if (value.Members.TryGetValue("found", out var found)) return Truthy(found);
                    if (value.Members.TryGetValue("flag", out var flag)) return Truthy(flag);
                    return value.Members.Count > 0;

                case ValueKind.text:
                {
                    string text = value.AsText().Trim();
                    if (text.Length == 0) return false;
                    try
                    {
                        return value.AsBool();
                    }
                    catch (ActionException)
                    {
                        throw new ActionException(
                            $"左值是文本「{text}」，不是布尔值。要判断变量，请把左值切到「变量」或写成 ${{{text}}}；" +
                            "要判断文本非空，请把比较方式改成「不为空」。");
                    }
                }

                default:
                    return value.AsBool();
            }
        }

        private static bool IsEmpty(Value value) => value.Kind switch
        {
            ValueKind.text => value.AsText().Length == 0,
            ValueKind.list => value.Items.Count == 0,
            ValueKind.@object => value.Members.Count == 0,
            _ => value.AsText().Length == 0,
        };

        private static bool RegexMatch(string text, string pattern)
        {
            try
            {
                return Regex.IsMatch(text, pattern,
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            }
            catch (ArgumentException ex)
            {
                throw new ActionException($"正则表达式无效：{pattern}", ex);
            }
        }
    }

    /// <summary>循环类步骤的「每轮间隔」：两轮之间歇一下（0 = 不等）。</summary>
    /// <remarks>
    /// 不是步骤选项里的「执行后等待」（那个永远只管这一步本身，循环上是整段跑完后等一次）。
    /// 循环要节流就填这里，别再让「执行后等待」按轮生效。
    /// </remarks>
    private static InputSpec LoopInterval() =>
        new("intervalMs", "每轮间隔", ValueKind.number, InputEditor.number,
            Default: Value.FromNumber(0),
            Description: "两轮之间等多少毫秒（0 = 不等）；最后一轮跑完或本轮「跳出循环」之后不再等，停止热键能打断",
            SpecialValues: SpecialValueList.Of(("不等", "0", null)));

    /// <summary>「每轮间隔」的毫秒数：负数按 0，上限 10 分钟（与「等待」步骤同一口径）。</summary>
    private static int Interval(StepArgs args) =>
        (int)Math.Clamp(args.Number("intervalMs"), 0, 600_000);

    /// <summary>赋值 / 追加：<c>flow.set</c>。</summary>
    private sealed class SetUnit : IStepUnit
    {
        public UnitSpec Spec { get; } = new()
        {
            Key = "flow.set",
            Name = "设置变量",
            Category = "流程控制",
            Icon = "set",
            Description = "把值写入变量；可选择追加到旧值后面",
            Inputs = new[]
            {
                new InputSpec("name", "变量", ValueKind.text, InputEditor.variable, Required: true),
                new InputSpec("value", "值", Editor: InputEditor.condition),
                new InputSpec("append", "追加", ValueKind.@bool, InputEditor.boolean,
                    Default: Value.FromBool(false)),
            },
        };

        public void Execute(StepContext ctx, StepArgs args)
        {
            string name = args.Text("name").Trim();
            if (name.Length == 0) throw new ActionException("设置变量的目标变量名为空");

            Value value = args.Get("value");
            if (args.Bool("append"))
            {
                string previous = ctx.Scope.TryGet(name, out var old) ? old.AsText() : "";
                value = Value.FromText(previous + value.AsText());
            }

            ctx.Scope.Set(name, value);
        }
    }

    /// <summary>条件分支：<c>flow.if</c>。</summary>
    private sealed class IfUnit : IStepUnit
    {
        public UnitSpec Spec { get; } = new()
        {
            Key = "flow.if",
            Name = "如果",
            Category = "流程控制",
            Icon = "if",
            Description = "按顺序判：满足时 / 否则如果… / 否则，走第一个成立的那一支（条件是条件组，可多行、全部或任一满足）",
            Body = BodyKind.thenElse,
            Conditioned = true,
        };

        public void Execute(StepContext ctx, StepArgs args)
        {
            if (Compare.Satisfied(ctx.Step.When, ctx, "如果"))
            {
                ctx.RunBody(ctx.Step.Then);
                return;
            }

            int number = 0;
            foreach (Branch branch in ctx.Step.Elif)
            {
                number++;
                if (!Compare.Satisfied(branch.When, ctx, $"否则如果 {number}")) continue;
                ctx.RunElif(branch.Steps, number);
                return;
            }

            ctx.RunBody(ctx.Step.Else);
        }
    }

    /// <summary>固定次数循环：<c>flow.repeat</c>，下标从 0 开始。</summary>
    private sealed class RepeatUnit : IStepUnit
    {
        public UnitSpec Spec { get; } = new()
        {
            Key = "flow.repeat",
            Name = "重复",
            Category = "流程控制",
            Icon = "repeat",
            Description = "重复执行循环体指定次数（下标从 0 开始）",
            Body = BodyKind.body,
            Inputs = new[]
            {
                new InputSpec("count", "次数", ValueKind.number, InputEditor.number, Required: true),
                LoopInterval(),
            },
            Outputs = new[]
            {
                new OutputSpec("index", "下标", ValueKind.number, "i", Description: "当前循环下标，从 0 开始；循环结束后保留最后一轮的值"),
            },
        };

        public void Execute(StepContext ctx, StepArgs args)
        {
            double raw = args.Number("count");
            if (raw < 0 || raw > ctx.MaxLoopIterations)
                throw new ActionException(
                    $"循环次数必须在 0–{ctx.MaxLoopIterations} 之间（当前 {raw}）");

            int count = (int)Math.Round(raw);
            int interval = Interval(args);
            for (int i = 0; i < count; i++)
            {
                if (i > 0) ctx.WaitLoopInterval(interval);
                ctx.EnterIteration();
                ctx.SetOutput("index", Value.FromNumber(i));
                if (!ctx.RunLoopIteration()) break;
            }
        }
    }

    /// <summary>遍历列表：<c>flow.forEach</c>。</summary>
    private sealed class ForEachUnit : IStepUnit
    {
        public UnitSpec Spec { get; } = new()
        {
            Key = "flow.forEach",
            Name = "遍历列表",
            Category = "流程控制",
            Icon = "foreach",
            Description = "对列表每一项执行循环体",
            Body = BodyKind.body,
            Inputs = new[]
            {
                new InputSpec("items", "列表", ValueKind.list, InputEditor.variable, Required: true),
                LoopInterval(),
            },
            Outputs = new[]
            {
                new OutputSpec("item", "当前项", Description: "当前这一项"),
                new OutputSpec("index", "下标", ValueKind.number, "i", Description: "当前循环下标，从 0 开始"),
            },
        };

        public void Execute(StepContext ctx, StepArgs args)
        {
            var items = args.List("items");
            int interval = Interval(args);
            for (int i = 0; i < items.Count; i++)
            {
                if (i >= ctx.MaxLoopIterations)
                    throw new ActionException(
                        $"循环已执行 {ctx.MaxLoopIterations} 轮，已自动停止（列表共 {items.Count} 项）");

                if (i > 0) ctx.WaitLoopInterval(interval);
                ctx.EnterIteration();
                ctx.SetOutput("item", items[i]);
                ctx.SetOutput("index", Value.FromNumber(i));
                if (!ctx.RunLoopIteration()) break;
            }
        }
    }

    /// <summary>条件循环：<c>flow.while</c>。</summary>
    private sealed class WhileUnit : IStepUnit, IValidatingUnit
    {
        public UnitSpec Spec { get; } = new()
        {
            Key = "flow.while",
            Name = "条件循环",
            Category = "流程控制",
            Icon = "while",
            Description = "条件成立时重复执行循环体（条件是条件组，可多行、全部或任一满足）",
            Body = BodyKind.body,
            Conditioned = true,
            Inputs = new[] { LoopInterval() },
            Outputs = new[]
            {
                new OutputSpec("index", "下标", ValueKind.number, "i", Description: "当前循环下标，从 0 开始；循环结束后保留最后一轮的值"),
            },
        };

        void IValidatingUnit.ValidateStep(StepValidationContext ctx) =>
            ctx.Warning("", "条件循环没有次数上限（运行时最多 2 万轮，但可能长时间占用键鼠）");

        public void Execute(StepContext ctx, StepArgs args)
        {
            var current = args;
            for (int i = 0; ; i++)
            {
                if (i >= ctx.MaxLoopIterations)
                    throw new ActionException($"循环已执行 {ctx.MaxLoopIterations} 轮，已自动停止");

                ctx.EnterIteration();
                ctx.SetOutput("index", Value.FromNumber(i));

                // 条件在每轮重新取值（变量可能已被循环体改掉）。
                if (!Compare.Satisfied(ctx.Step.When, ctx, "条件循环")) break;

                // 「每轮间隔」只在确定这一轮要跑时等：条件已经不成立的那一轮不会多等一次。
                if (i > 0) ctx.WaitLoopInterval(Interval(current));

                if (!ctx.RunLoopIteration()) break;

                current = ctx.ResolveArgs();
            }
        }
    }

    private sealed class BreakUnit : IStepUnit
    {
        public UnitSpec Spec { get; } = new()
        {
            Key = "flow.break",
            Name = "跳出循环",
            Category = "流程控制",
            Icon = "break",
            Description = "结束当前循环",
        };

        public void Execute(StepContext ctx, StepArgs args) => throw new BreakSignal();
    }

    private sealed class ContinueUnit : IStepUnit
    {
        public UnitSpec Spec { get; } = new()
        {
            Key = "flow.continue",
            Name = "继续下一次",
            Category = "流程控制",
            Icon = "continue",
            Description = "跳过本轮剩余步骤，进入下一轮",
        };

        public void Execute(StepContext ctx, StepArgs args) => throw new ContinueSignal();
    }

    private sealed class StopUnit : IStepUnit
    {
        public UnitSpec Spec { get; } = new()
        {
            Key = "flow.stop",
            Name = "停止",
            Category = "流程控制",
            Icon = "stop",
            Description = "正常结束整个动作",
        };

        public void Execute(StepContext ctx, StepArgs args) => throw new StopSignal();
    }

    /// <summary>子动作里的提前返回：<c>flow.return</c>。</summary>
    private sealed class ReturnUnit : IStepUnit, IValidatingUnit
    {
        public UnitSpec Spec { get; } = new()
        {
            Key = "flow.return",
            Name = "结束子动作",
            Category = "流程控制",
            Icon = "return",
            Description = "结束当前子动作，已赋值的输出照常带回调用方；只能用在子动作里",
        };

        void IValidatingUnit.ValidateStep(StepValidationContext ctx)
        {
            if (!ctx.AllowReturn)
                ctx.Error("",
                    "「返回」只能用在子动作里（结束当前子动作）；动作要提前结束请用「停止」");
        }

        public void Execute(StepContext ctx, StepArgs args) => throw new ReturnSignal();
    }

    /// <summary>
    /// 步骤组：<c>flow.group</c>。子步骤放 <c>body</c>。
    /// 默认是纯可读分组：按顺序原样执行，不分作用域、不捕获控制信号、不改变流程；
    /// 开启 <c>async</c> 后把组体作为子运行异步启动、外层继续，动作收尾时汇合。
    /// </summary>
    private sealed class GroupUnit : IStepUnit, IValidatingUnit
    {
        public UnitSpec Spec { get; } = new()
        {
            Key = "flow.group",
            Name = "步骤组",
            Category = "流程控制",
            Icon = "folder",
            Description = "把一组步骤包在一起；关闭「异步运行」时按顺序原样执行、只用于阅读 / 折叠 / 整组移动，开启后放进子运行后台执行，外层继续、动作收尾时汇合",
            Body = BodyKind.group,
            Inputs = new[]
            {
                new InputSpec("title", "组名", ValueKind.text, InputEditor.text,
                    Raw: true,
                    Description: "可选的分组说明，只用于阅读；原样保存，不解析 ${变量}"),
                new InputSpec("async", "异步运行", ValueKind.@bool, InputEditor.boolean,
                    Default: Value.FromBool(false),
                    Description: "开启后组内步骤作为子运行立即启动，本步继续往下走；外层动作收尾时等待它完成。子运行拿变量快照、不回写，失败会让外层动作失败；只在并发档可用、不排队；试运行不可用。"),
            },
        };

        void IValidatingUnit.ValidateStep(StepValidationContext ctx)
        {
            if (ctx.Step.Body.Count == 0)
                ctx.Warning("", "步骤组是空的：空组只占位，运行时什么都不做");

            bool? literal = ProgramWalker.LiteralBool(ctx.Step, "async");
            if (literal == true)
            {
                Step? bad = ControlSignalRules.Find(ctx.Step.Body);
                if (bad != null)
                {
                    ctx.Error("", ControlSignalRules.Report(
                        "异步步骤组", bad.Unit, "子组是独立运行，不会作用到外层的跳出 / 继续 / 返回 / 停止"));
                }

                ResolvedStepOptions options = ctx.Step.ResolveOptions(ctx.Program.StepDefaults);
                if (options.OnFail == FailMode.@continue)
                {
                    ctx.Warning("",
                        "异步步骤组的「失败继续」只忽略启动失败；子组运行后失败仍会使外层动作失败");
                }
            }
            else if (literal == null
                     && ctx.Step.In.TryGetValue("async", out StepArg? arg)
                     && arg.Kind == StepArgKind.variable
                     && ControlSignalRules.Find(ctx.Step.Body) != null)
            {
                ctx.Warning("",
                    "「异步运行」写成了变量：是否异步要运行期才知道；组内控制信号在异步生效时会报 precondition");
            }
        }

        public void Execute(StepContext ctx, StepArgs args)
        {
            if (!args.Bool("async"))
            {
                ctx.RunBody(ctx.Step.Body);
                return;
            }

            string title = args.Text("title").Trim();
            AsyncGroupRuns.Launch(ctx, title.Length == 0 ? "步骤组" : title);
        }
    }

    /// <summary>调用一个全局子动作：按输入变量名传值，输出按 out 映射写回。</summary>
    private sealed class SubRunUnit : IStepUnit, IValidatingUnit
    {
        public UnitSpec Spec { get; } = new()
        {
            Key = "sub.run",
            Name = "调用子动作",
            Category = "运行控制",
            Icon = "sub",
            Description = "调用全局子动作（子动作库）；参数名 = 子动作的输入变量名，输出按 out 映射写回",
            DynamicInputs = true,
            Inputs = new[]
            {
                new InputSpec("subAction", "子动作", ValueKind.text, InputEditor.text, Required: true,
                    Pickers: PickerKind.variable | PickerKind.choices | PickerKind.clear),
            },
        };

        void IValidatingUnit.ValidateStep(StepValidationContext ctx) =>
            ActionValidator.ValidateSubRunStep(ctx.Step, ctx.Path, ctx.Label, ctx.ResolveSubAction, ctx.Issues,
                ctx.AllowDraftSubActions);

        public void Execute(StepContext ctx, StepArgs args)
        {
            string id = args.Text("subAction").Trim();
            if (id.Length == 0) throw new ActionException("调用子动作没有指定子动作 id");
            ctx.RunSubAction(id, args);
        }
    }

    private sealed class DelayUnit : IStepUnit
    {
        public UnitSpec Spec { get; } = new()
        {
            Key = "flow.delay",
            Name = "等待",
            Category = "流程控制",
            Icon = "clock",
            Description = "等待指定毫秒（可被停止热键打断）",
            Inputs = new[]
            {
                new InputSpec("ms", "毫秒", ValueKind.number, InputEditor.number, Required: true,
                    Default: Value.FromNumber(500)),
            },
        };

        public void Execute(StepContext ctx, StepArgs args)
        {
            int ms = (int)Math.Clamp(args.Number("ms"), 0, 600_000);
            if (!ctx.Wait(ms))
                throw new ActionAbortedException("已停止", userCancelled: true);
        }
    }

    /// <summary>
    /// 注释：只给编辑器看的说明，运行期由引擎直接跳过（不占步数、不进轨迹）。
    /// </summary>
    /// <remarks>
    /// 内容按原样保存，不做 <c>${变量}</c> 展开——注释里写 <c>${x}</c> 只是文档，不该被当成取值，
    /// 也不该让变量校验报「未定义」。引擎的跳过点在路径 / 停止点判断之后，
    /// 「运行到这一步之前」仍能用注释当分段标记。
    /// </remarks>
    private sealed class CommentUnit : IStepUnit
    {
        public UnitSpec Spec { get; } = new()
        {
            Key = "flow.comment",
            Name = "注释",
            Category = "流程控制",
            Icon = "note",
            Description = "只写给人看的说明；运行时会跳过，不执行任何操作、不占步骤",
            EditorOnly = true,
            Inputs = new[]
            {
                new InputSpec("text", "内容", ValueKind.text, InputEditor.multiline,
                    Raw: true,
                    Description: "备注 / 分段说明；原样保存，运行时不读取"),
            },
        };

        public void Execute(StepContext ctx, StepArgs args)
        {
            // 引擎在调用前就跳过了；保留空实现是为了直接调用动作单元的地方也不会出错。
        }
    }
}
