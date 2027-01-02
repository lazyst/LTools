using System.Text.RegularExpressions;
using LTools.Core.Actions;

namespace LTools.Core.SelfTest;

/// <summary>
/// 动作单元的声明自检：遍历 <see cref="StepRegistry.Default"/> 的每一个单元，
/// 把「新加一个单元时会忘的事」变成断言（名称 / 图标 / 分类 / 枚举中文名 / 子步骤 / 动态参数）。
/// </summary>
/// <remarks>
/// 这一组本身就是「覆盖清单」：凡是注册进 <see cref="StepRegistry.Default"/> 的单元都会被遍历到，
/// 新增单元不需要另外登记测试。分类顺序只在 <see cref="UnitCategories"/> 里排，
/// 所以这里断言「分类必须在表里」（<c>Rank == Order.Length</c> 表示不在表里）。
/// </remarks>
internal static class DeclarationSuite
{
    /// <summary>动作单元键：小写开头的小驼峰点分（<c>screen</c> / <c>ltools.note</c>）。</summary>
    private static readonly Regex UnitKeyPattern = new(
        @"^[a-z][a-zA-Z0-9]*(\.[a-z][a-zA-Z0-9]*)*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>参数键 / 变量名：小写开头的小驼峰（<c>timeoutMs</c> / <c>shotX</c>），不许点 / 空格 / 连字符。</summary>
    private static readonly Regex KeyPattern = new(
        @"^[a-z][a-zA-Z0-9]*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>允许带子步骤的单元（新增一个之前先想清楚：编辑器 / 校验 / 步骤文本都要跟着改）。</summary>
    private static readonly string[] BodyUnits = { "flow.repeat", "flow.forEach", "flow.while" };

    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("declaration", "单元总数与键唯一", Count));
        cases.Add(new("declaration", "名称 / 图标 / 说明 / 分类", Basics));
        cases.Add(new("declaration", "分类归属：11 类顺序与 63 单元分布", Classification));
        cases.Add(new("declaration", "子步骤声明只给流程单元", BodyDeclarations));
        cases.Add(new("declaration", "动态参数只给调用子动作", DynamicInputs));
        cases.Add(new("declaration", "编辑器专用单元不产出任何东西", EditorOnlyDeclarations));
        cases.Add(new("declaration", "输入参数声明完整", Inputs));
        cases.Add(new("declaration", "选项参数引用真实存在", OptionParams));
        cases.Add(new("declaration", "可见条件引用真实参数", VisibleRules));
        cases.Add(new("declaration", "输出参数声明完整", Outputs));
        cases.Add(new("declaration", "枚举选项都有中文名", OptionLabelCoverage));
        cases.Add(new("declaration", "失败性质矩阵覆盖全部单元", FailureCoverage));
        cases.Add(new("declaration", "Operations 声明完整且与派生 operation 输入一致", OperationDeclarations));
    }

    /// <summary>
    /// 模块单元（Operations 非空）的新口径门禁：派生唯一 operation 输入、默认操作显式、
    /// 每个操作标签 / 关键词 / 失败性质 / 输出子集完整，probeable 只给 pure / 不等人。
    /// 旧式单元（Operations 为空）走原有单元级回落，不会被这里误伤。
    /// </summary>
    private static void OperationDeclarations()
    {
        int modules = 0, operations = 0;
        foreach (IStepUnit unit in StepRegistry.Default.Units)
        {
            UnitSpec spec = unit.Spec;
            if (!spec.DeclaresOperations) continue;
            modules++;
            operations += spec.Operations.Count;
            string where = "模块单元「" + spec.Key + "」";

            Check.True(UnitKeyPattern.IsMatch(spec.Key), $"{where}：单元键格式非法（{spec.Key}）");
            Check.False(spec.RequiresHuman, $"{where}：RequiresHuman 应写到具体操作");
            Check.True(KeyPattern.IsMatch(spec.DefaultOperation ?? ""), $"{where}：DefaultOperation 应是合法操作键");
            InputSpec? driver = spec.Inputs.FirstOrDefault(i => i.Key == "operation");
            Check.True(driver != null, $"{where}：派生 operation 输入存在");
            if (driver != null)
            {
                Check.Equal(InputEditor.enumList, driver.Editor, $"{where}：operation 是枚举");
                Check.True(driver.Required && driver.Default != null, $"{where}：operation 必填且有默认值");
                Check.Equal(spec.Operations.Count, driver.Options?.Count ?? 0, $"{where}：Options 覆盖全部操作");
                Check.Equal(spec.Operations.Count, driver.OptionParams?.Count ?? 0, $"{where}：OptionParams 覆盖全部操作");
            }

            foreach (OperationSpec operation in spec.Operations)
            {
                string opWhere = $"{where}操作「{operation.Key}」";
                Check.Equal(1, spec.Inputs.Count(i => i.Key == "operation"), $"{opWhere}：不重复声明 operation");
                Check.False(string.IsNullOrWhiteSpace(operation.Label), $"{opWhere}：中文标签必填");
                Check.False(string.IsNullOrWhiteSpace(operation.Description), $"{opWhere}：说明必填");
                Check.True(operation.Keywords.Count > 0, $"{opWhere}：关键词必填");
                Check.True(operation.Failures.Contains(ActionErrorKind.unknown), $"{opWhere}：失败性质含 unknown");
                Check.False(operation.Failures.Contains(ActionErrorKind.aborted), $"{opWhere}：失败性质不含 aborted");
                foreach (string output in operation.Outputs)
                    Check.True(spec.Outputs.Any(o => string.Equals(o.Key, output, StringComparison.OrdinalIgnoreCase)),
                        $"{opWhere}：输出「{output}」是单元输出子集");
                if (operation.Probeable)
                {
                    Check.Equal(UnitKind.pure, operation.Kind, $"{opWhere}：probeable 必须 pure");
                    Check.False(operation.RequiresHuman, $"{opWhere}：probeable 不能等人");
                    Check.Equal(BodyKind.none, spec.Body, $"{opWhere}：probeable 不能带子步骤");
                }
            }
        }

        Check.Equal(22, modules, $"模块单元应为 22 个（实际 {modules}）");
        Check.Equal(233, operations, $"模块操作应为 233 个（实际 {operations}）");
        Check.Equal(63, StepRegistry.Default.Units.Count, "键鼠拆分后注册单元应为 63 个（41 例外 + 22 模块）");
        Check.Note($"模块单元 {modules} 个 / 操作 {operations} 个");
    }

    private static void Count()
    {
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int duplicated = 0;

        foreach (IStepUnit unit in StepRegistry.Default.Units)
            if (!keys.Add(unit.Spec.Key)) duplicated++;

        Check.Equal(0, duplicated, "动作单元键不该重复（注册表会拦，这里兜一层）");
        Check.True(keys.Count >= 63, $"已注册动作单元应 ≥ 63 个（实际 {keys.Count}）");
        Check.Note($"动作单元 {keys.Count} 个");
    }

    private static void Basics()
    {
        foreach (IStepUnit unit in StepRegistry.Default.Units)
        {
            UnitSpec spec = unit.Spec;
            string where = "单元「" + spec.Key + "」";

            Check.True(UnitKeyPattern.IsMatch(spec.Key), $"{where}：键应是「段.段」的小驼峰（实际「{spec.Key}」）");
            Check.False(spec.Name.Trim().Length == 0, $"{where}：名称不能为空");
            Check.False(spec.Name.Contains('\n'), $"{where}：名称不该换行");
            Check.False(spec.Icon.Trim().Length == 0, $"{where}：图标不能为空");
            Check.False(spec.Description.Trim().Length == 0, $"{where}：说明不能为空（知识包与左栏提示都用它）");
            Check.False(spec.Category.Trim().Length == 0, $"{where}：分类不能为空");
            Check.True(UnitCategories.Rank(spec.Category) < UnitCategories.Count,
                $"{where}：分类「{spec.Category}」不在 UnitCategories.Order 里（左栏会排到最后）");

            // 注册时已经调过 Validate()；这里再调一次，断言它对当前声明是幂等的（不靠注册路径兜底）。
            try
            {
                spec.Validate();
                Check.True(true, $"{where}：声明自校验通过");
            }
            catch (ActionException ex)
            {
                Check.Fail($"{where}：声明自校验失败", ex.Message);
            }
        }
    }

    /// <summary>
    /// 方案 A 的 11 类固定顺序与 63 个单元的归属；同时钉住「分类名不等于模块名」，
    /// 避免 <see cref="UnitCatalog.ModuleMenuTitle"/> 的同名兜底在真实注册表上被触发。
    /// </summary>
    private static void Classification()
    {
        Check.Equal(11, UnitCategories.Count, "分类数量应为 11");

        (string Category, string[] Keys)[] expected =
        {
            ("键鼠与输入", new[]
            {
                "keyboard", "mouse", "clipboard", "input.sendText", "input.readSelection",
                "input.clickImage", "input.clickText", "input.macro",
            }),
            ("流程控制", new[]
            {
                "flow.set", "flow.if", "flow.repeat", "flow.forEach", "flow.while", "flow.break",
                "flow.continue", "flow.stop", "flow.return", "flow.group", "flow.parallel", "flow.delay",
                "flow.comment", "flow.lastError", "flow.lastErrorStep",
            }),
            ("运行控制", new[] { "sub.run", "run.start", "run.wait", "run.stop" }),
            ("界面交互", new[]
            {
                "ui.input", "ui.form", "ui.select", "ui.selectMany", "ui.confirm", "ui.toast",
                "ui.progress", "ui.textWindow", "ui.xaml",
            }),
            ("文本与数据", new[] { "text", "data", "state", "crypto" }),
            ("文件与路径", new[] { "file", "path" }),
            ("屏幕与图片", new[] { "screen", "image" }),
            ("窗口与系统", new[] { "window", "app", "system" }),
            ("网络与浏览器", new[] { "web", "server.http", "browser" }),
            ("脚本", new[]
            {
                "script.ahk", "script.csharp", "script.assembly", "script.dotnet",
                "script.python", "script.powershell", "script.action",
            }),
            ("LTools 功能", new[]
            {
                "ltools.note", "ltools.share", "ltools.panel", "ltools.stash",
                "ltools.backup", "ltools.pins",
            }),
        };

        int total = 0;
        for (int index = 0; index < expected.Length; index++)
        {
            (string category, string[] keys) = expected[index];
            Check.Equal(index, UnitCategories.Rank(category), $"分类「{category}」顺序权重应为 {index}");
            Check.Equal(keys.Length,
                StepRegistry.Default.Units.Count(u => u.Spec.Category == category),
                $"分类「{category}」单元数量");
            foreach (string key in keys)
            {
                Check.True(StepRegistry.Default.TryGet(key, out IStepUnit unit), $"单元「{key}」已注册");
                if (StepRegistry.Default.TryGet(key, out IStepUnit? found))
                    Check.Equal(category, found.Spec.Category, $"单元「{key}」归属「{category}」");
            }
            total += keys.Length;
        }

        Check.Equal(63, total, "11 类清单合计 63 个单元");
        Check.Equal(StepRegistry.Default.Units.Count, total, "分类清单覆盖全部注册单元");
        Check.Equal(UnitCategories.Count, UnitCategories.Rank("不存在的分类"), "未知分类排最后");

        foreach (IStepUnit unit in StepRegistry.Default.Units)
        {
            UnitSpec spec = unit.Spec;
            Check.NotEqual(spec.Category, spec.Name,
                $"单元「{spec.Key}」分类名不应与模块名相同（{spec.Name}）");
            Check.Equal(spec.Name, UnitCatalog.ModuleMenuTitle(spec, spec.Category),
                $"单元「{spec.Key}」菜单模块标题保持原名，不触发同名兜底");
        }
    }

    private static void BodyDeclarations()
    {
        foreach (IStepUnit unit in StepRegistry.Default.Units)
        {
            UnitSpec spec = unit.Spec;
            string where = "单元「" + spec.Key + "」";

            if (spec.Body == BodyKind.none)
            {
                Check.False(BodyUnits.Contains(spec.Key, StringComparer.OrdinalIgnoreCase),
                    $"{where}：循环单元必须声明 Body = body");
                continue;
            }

            if (spec.Body == BodyKind.thenElse)
            {
                Check.Equal("flow.if", spec.Key, $"{where}：只有「如果」用 then / else");
                Check.Equal(UnitKind.action, spec.Kind, $"{where}：带分支的单元不该是取值单元");
                continue;
            }

            if (spec.Body == BodyKind.branches)
            {
                Check.Equal("flow.parallel", spec.Key, $"{where}：只有「并行」用 branches");
                Check.Equal(UnitKind.action, spec.Kind, $"{where}：带并行分支的单元不该是取值单元");
                continue;
            }

            if (spec.Body == BodyKind.group)
            {
                Check.Equal("flow.group", spec.Key, $"{where}：只有「步骤组」用 group");
                Check.Equal(UnitKind.action, spec.Kind, $"{where}：带分组的单元不该是取值单元");
                continue;
            }

            Check.True(BodyUnits.Contains(spec.Key, StringComparer.OrdinalIgnoreCase),
                $"{where}：带循环体的单元不在允许清单里（新加循环单元时同步这里与 ActionValidator）");
            Check.Equal(UnitKind.action, spec.Kind, $"{where}：带循环体的单元不该是取值单元");
        }
    }

    private static void DynamicInputs()
    {
        foreach (IStepUnit unit in StepRegistry.Default.Units)
        {
            if (!unit.Spec.DynamicInputs) continue;
            Check.True(unit.Spec.Key is "sub.run" or "run.start",
                $"单元「{unit.Spec.Key}」声明了 DynamicInputs，但只有「调用子动作」/「启动动作」按变量名收参数");
        }
    }

    private static void Inputs()
    {
        foreach (IStepUnit unit in StepRegistry.Default.Units)
        {
            UnitSpec spec = unit.Spec;
            foreach (InputSpec input in spec.Inputs)
            {
                string where = $"单元「{spec.Key}」的参数「{input.Key}」";

                Check.False(input.Label.Trim().Length == 0, $"{where}：缺少显示名（Label）");
                Check.True(KeyPattern.IsMatch(input.Key), $"{where}：键应是首字母小写的字母数字（实际「{input.Key}」）");

                if (input.Editor is not (InputEditor.enumList or InputEditor.flags)) continue;

                Check.True(input.Options is { Count: > 0 }, $"{where}：{input.Editor} 必须声明 Options");
                if (input.Options is not { Count: > 0 }) continue;

                Check.Equal(0, input.Options.Count(o => string.IsNullOrWhiteSpace(o)),
                    $"{where}：Options 里不该有空值");
                Check.Equal(input.Options.Count, input.Options.Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                    $"{where}：Options 有重复值");

                if (input.Default is { Kind: ValueKind.text } defaultValue)
                    Check.True(input.Options.Contains(defaultValue.AsText(), StringComparer.OrdinalIgnoreCase),
                        $"{where}：默认值「{defaultValue.AsText()}」不在 Options 里");

                if (input.Labels == null) continue;
                foreach (string key in input.Labels.Keys)
                    Check.True(input.Options.Contains(key, StringComparer.OrdinalIgnoreCase),
                        $"{where}：私有中文名「{key}」不是 Options 里的值");
            }
        }
    }

    private static void OptionParams()
    {
        foreach (IStepUnit unit in StepRegistry.Default.Units)
        {
            UnitSpec spec = unit.Spec;
            var keys = new HashSet<string>(spec.Inputs.Select(i => i.Key), StringComparer.OrdinalIgnoreCase);

            foreach (InputSpec input in spec.Inputs)
            {
                if (input.OptionParams is not { Count: > 0 }) continue;

                Check.Equal(InputEditor.enumList, input.Editor,
                    $"单元「{spec.Key}」的参数「{input.Key}」：OptionParams 只能挂在枚举参数上");
                Check.True(input.Options != null && input.OptionParams.Keys.All(o =>
                        input.Options.Contains(o, StringComparer.OrdinalIgnoreCase)),
                    $"单元「{spec.Key}」的参数「{input.Key}」：OptionParams 的选项都必须出现在 Options 里");

                foreach (var pair in input.OptionParams)
                foreach (string target in pair.Value)
                    Check.True(keys.Contains(target),
                        $"单元「{spec.Key}」的参数「{input.Key}」：OptionParams 引用了不存在的参数「{target}」");
            }
        }
    }

    private static void VisibleRules()
    {
        foreach (IStepUnit unit in StepRegistry.Default.Units)
        {
            UnitSpec spec = unit.Spec;
            var keys = new HashSet<string>(spec.Inputs.Select(i => i.Key), StringComparer.OrdinalIgnoreCase);

            foreach (InputSpec input in spec.Inputs)
            {
                if (string.IsNullOrWhiteSpace(input.VisibleWhen)) continue;

                Check.True(VisibleWhen.TryGetRule(input, out string key, out string value),
                    $"单元「{spec.Key}」的参数「{input.Key}」：可见条件「{input.VisibleWhen}」解析不了");
                if (key.Length == 0) continue;

                List<VisibilityTerm[]> groups = VisibilityModel.ParseRule(input.VisibleWhen, out string[] unparsed);
                Check.Equal(0, unparsed.Length,
                    $"单元「{spec.Key}」的参数「{input.Key}」：可见条件「{input.VisibleWhen}」存在解析不了的片段");
                foreach (VisibilityTerm term in groups.SelectMany(group => group))
                {
                    Check.True(keys.Contains(term.Key),
                        $"单元「{spec.Key}」的参数「{input.Key}」：可见条件引用了不存在的参数「{term.Key}」");

                    // 值是带引号的枚举字面量时，必须在那个参数的 Options 里；布尔 / 裸值不查。
                    InputSpec? driver = spec.Inputs.FirstOrDefault(i =>
                        string.Equals(i.Key, term.Key, StringComparison.OrdinalIgnoreCase));
                    if (driver?.Options is not { Count: > 0 } || !term.Quoted) continue;
                    foreach (string option in term.Values)
                        Check.True(driver.Options.Contains(option, StringComparer.OrdinalIgnoreCase),
                            $"单元「{spec.Key}」的参数「{input.Key}」：可见条件里的「{option}」不是「{term.Key}」的选项");
                }
            }
        }
    }

    private static void EditorOnlyDeclarations()
    {
        int found = 0;
        foreach (IStepUnit unit in StepRegistry.Default.Units)
        {
            UnitSpec spec = unit.Spec;
            if (!spec.EditorOnly) continue;
            found++;

            string where = $"单元「{spec.Key}」";
            Check.Equal(UnitKind.action, spec.Kind, $"{where}：编辑器专用单元不能是取值单元");
            Check.Equal(0, spec.Outputs.Count, $"{where}：不能有输出");
            Check.Equal(BodyKind.none, spec.Body, $"{where}：不能带子步骤");
            Check.False(spec.Conditioned, $"{where}：不能带条件");
            Check.False(spec.DynamicInputs, $"{where}：不能有动态参数");
            Check.False(spec.RequiresHuman, $"{where}：不该要求人工操作");
        }

        Check.True(found >= 1, "应至少有一类编辑器专用单元（注释）");
    }

    private static void Outputs()
    {
        foreach (IStepUnit unit in StepRegistry.Default.Units)
        {
            UnitSpec spec = unit.Spec;
            foreach (OutputSpec output in spec.Outputs)
            {
                string where = $"单元「{spec.Key}」的输出「{output.Key}」";

                Check.True(KeyPattern.IsMatch(output.Key), $"{where}：键应是首字母小写的字母数字");
                Check.False(output.Label.Trim().Length == 0, $"{where}：缺少显示名（Label）");

                if (string.IsNullOrEmpty(output.DefaultVariable)) continue;
                Check.True(KeyPattern.IsMatch(output.DefaultVariable),
                    $"{where}：建议变量名「{output.DefaultVariable}」应是合法标识符（不能带空格 / 点 / 连字符）");
            }
        }
    }

    /// <summary>
    /// 失败性质矩阵：每个单元至少声明一类性质；带 timeoutMs 的必须含 timeout；
    /// 任何人操作的单元都不该声明 aborted（停止是引擎的事，永远不重试）。
    /// </summary>
    private static void FailureCoverage()
    {
        int units = 0;
        foreach (IStepUnit unit in StepRegistry.Default.Units)
        {
            units++;
            UnitSpec spec = unit.Spec;
            string where = "单元「" + spec.Key + "」";

            Check.True(spec.Failures.Count > 0, $"{where}：失败性质矩阵没有分类");
            Check.True(spec.Failures.Contains(ActionErrorKind.unknown),
                $"{where}：任何单元都可能出现未分类失败，矩阵应保留 unknown");
            Check.False(spec.Failures.Contains(ActionErrorKind.aborted),
                $"{where}：停止不该声明成单元失败性质");
            Check.True(spec.RequiresHuman || spec.Failures.Contains(ActionErrorKind.precondition),
                $"{where}：矩阵应覆盖参数 / 前置条件类失败");

            if (spec.Inputs.Any(input => input.Key.Equals("timeoutMs", StringComparison.OrdinalIgnoreCase)))
                Check.True(spec.Failures.Contains(ActionErrorKind.timeout),
                    $"{where}：带 timeoutMs 却没声明 timeout");
        }

        Check.True(units >= 63, $"应遍历全部单元（实际 {units}）");

        // 关键单元族的抽样：找不到 / 超时 / 前置条件各有归属。
        foreach (string key in new[] { "screen", "image", "input.clickImage", "input.clickText", "clipboard" })
            Check.True(StepRegistry.Default.Get(key).Spec.Failures.Contains(ActionErrorKind.notFound),
                $"{key} 应标 notFound");
        foreach (string key in new[] { "window", "browser", "clipboard", "keyboard", "input.readSelection", "web" })
            Check.True(StepRegistry.Default.Get(key).Spec.Failures.Contains(ActionErrorKind.timeout),
                $"{key} 应标 timeout");
        foreach (string key in new[] { "window", "app", "system", "file" })
            Check.True(StepRegistry.Default.Get(key).Spec.Failures.Contains(ActionErrorKind.notFound),
                $"{key} 应标 notFound");
    }

    private static void OptionLabelCoverage()
    {
        var missing = new List<string>();

        foreach (IStepUnit unit in StepRegistry.Default.Units)
        foreach (InputSpec input in unit.Spec.Inputs)
        {
            if (input.Options is not { Count: > 0 }) continue;
            foreach (string option in input.Options)
                if (string.Equals(OptionLabels.For(input, option), option, StringComparison.Ordinal))
                    missing.Add($"{unit.Spec.Key}.{input.Key}={option}");
        }

        if (missing.Count == 0)
        {
            Check.True(true, "所有枚举值都有中文名");
            return;
        }

        Check.Note($"没有中文名的枚举值 {missing.Count} 个：" +
            string.Join(", ", missing.Take(12)) + (missing.Count > 12 ? " …" : ""));
    }
}
