using System.ComponentModel;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LTools.Core.Actions;
using LTools.Core.Ai;
using LTools.Features;
using LTools.Features.Script;
using ModelContextProtocol.Server;

namespace LTools.Core.SelfTest;

/// <summary>
/// 动作单元索引（<c>ltools_units</c>）与知识包示例的自检：类型标签、按类型反查，以及示例里写的键 / 参数 / 选项是否真的存在。
/// </summary>
/// <remarks>
/// 索引是 agent 找动作单元的唯一入口（「谁产数字」「谁能吃文本」都靠它），
/// 所以断言一律拿 <see cref="StepRegistry.Default"/> 当基准现算，不给索引另留一份清单——
/// 新增单元时这里自动覆盖，写错则会红。
/// </remarks>
internal static class KnowledgeSuite
{
    /// <summary>给 agent 看的类型名（与 <c>units(key)</c> 的 <c>type</c> 字段同一套）。</summary>
    private static readonly string[] TypeNames = { "any", "bool", "list", "number", "object", "text" };

    /// <summary>12 个任务族的探针词；路线页由它们现算，不另留一份页名清单。</summary>
    private static readonly string[] RouteTasks =
        { "新建", "改动作", "脚本", "Python", "网页", "界面", "桌面", "流程", "数据", "表单", "服务", "配置" };

    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("knowledge", "索引：每个单元都有类型标签", TypeTags));
        cases.Add(new("knowledge", "索引：类型与声明一致", TypesMatchDeclarations));
        cases.Add(new("knowledge", "索引：按类型反查", FilterByType));
        cases.Add(new("knowledge", "索引：过滤词与反查是 AND", FilterCombines));
        cases.Add(new("knowledge", "索引：无命中返回空表", NoMatch));
        cases.Add(new("knowledge", "索引：多词检索按词切分（任一命中）", TokenSearch));
        cases.Add(new("knowledge", "知识包：脚本形态的权限推断写清", ScriptPermissionGuidance));
        cases.Add(new("knowledge", "工具面：草稿 + 设置域 + 采纳按入口开放，无直接改正式动作内容的写工具", ToolSurface));
        cases.Add(new("knowledge", "文档：顶层页都读得到（rules / api），tools 页已退役", DocsRead));
        cases.Add(new("knowledge", "文档：按小节取（默认清单 / 未知小节列可用）", DocsSections));
        cases.Add(new("knowledge", "索引：requiresHuman 与声明一致", RequiresHumanFlag));
        cases.Add(new("knowledge", "真实执行：需要人操作的步骤按模式拦住", HumanStepModes));
        cases.Add(new("knowledge", "真实执行：脚本里调会等人的单元也算", ScriptHumanCalls));
        cases.Add(new("knowledge", "工具面：create(check) 回执标出需要人步骤", StagingNeedsHuman));
        cases.Add(new("knowledge", "示例：单元 / 参数 / 输出 / 选项都真的存在", ExamplesUseRealKeys));
        cases.Add(new("knowledge", "知识包：卡片覆盖全部已注册单元", CardsCoverAllUnits));
        cases.Add(new("knowledge", "知识包：每张卡片都有 summary 与 pitfalls", CardsHaveSummaryAndPitfalls));
        cases.Add(new("knowledge", "知识包：app 启动目标的规范写法（卡片 / 参数 / 工具描述）", AppLaunchTargetGuidance));
        cases.Add(new("knowledge", "知识包：卡片示例经 ActionValidator", CardExamplesValidate));
        cases.Add(new("knowledge", "知识包：速记读写写明追加目标", NoteUnitsGuidance));
        cases.Add(new("knowledge", "知识包：别名与知识引用都存在", AliasesAndRefsExist));
        cases.Add(new("knowledge", "知识包：体积预算", SizeBudgets));
        cases.Add(new("knowledge", "知识包：分层文档与精简指针", LayeredDocs));
        cases.Add(new("knowledge", "知识包：形态首读与选择规则（默认脚本 / shapeWhy）", ShapeSelection));
        cases.Add(new("knowledge", "工具面：规格卡 / 批量 / guide / 知识体积", ToolTextBudgets));
        cases.Add(new("knowledge", "工具面：紧凑 JSON 回执 ≥30%", CompactReceipt));
        cases.Add(new("knowledge", "工具面：create / write / check / run 回执预算", DraftReceiptBudgets));
        cases.Add(new("knowledge", "草稿卫生：同名提示 / 默认范围 / 删除保护", DraftHygiene));
        cases.Add(new("knowledge", "草稿复用：改动作先查暂存区同源草稿", StagedDraftReuse));
        cases.Add(new("knowledge", "工具面：next 单一形状 / rules 挂载 / fix 修法", ReceiptNextAndFix));
        cases.Add(new("knowledge", "工具面：写作面单文本表示（text / 按行读）", SingleTextRepresentation));
        cases.Add(new("knowledge", "工具面：requestId 幂等", RequestIdempotent));
        cases.Add(new("knowledge", "check：usedSpecs 回填实际引用单元", CheckUsedSpecs));
        cases.Add(new("knowledge", "check：lt.Actions.RunStep 字面量静态校验", CheckRunUnitLiteral));
        cases.Add(new("knowledge", "知识包：规格卡与 knowledge 检索", UnitCardsAndSearch));
        cases.Add(new("knowledge", "知识包：manifest 哈希一致", ManifestMatches));
        cases.Add(new("knowledge", "知识包：guide / 技能 / 字段都读得到", GuideAndSkillsReadable));
        cases.Add(new("knowledge", "知识包：相对链接都指向存在的文件", KnowledgeLinksResolve));
        cases.Add(new("knowledge", "知识包：guide 路线的页都存在", GuideRoutesResolve));
        cases.Add(new("knowledge", "知识包：每页都有入口（无孤儿页）", NoOrphanPages));
        cases.Add(new("knowledge", "知识包：规则挂载都指向真实小节", MountsResolve));
        cases.Add(new("knowledge", "知识包：字段目录与文件一一对应", FieldCatalogMatches));
        cases.Add(new("knowledge", "参数级文档：别名 / 行数 / 被卡片引用", FieldDocsQuality));
        cases.Add(new("knowledge", "技能页：≤120 行且 ≤单页预算", SkillCardShape));
        cases.Add(new("knowledge", "知识包：页首读法行（技能 / 字段）", PageHeaders));
        cases.Add(new("knowledge", "知识页：超过 1,200 字符必须有 ## 小节", LongPagesHaveSections));
        cases.Add(new("knowledge", "知识包：未知页回最近的名字", UnknownDocCandidates));
        cases.Add(new("knowledge", "工具面：路由与写作闭环工具已暴露", ToolSurfaceHasWritingTools));
        cases.Add(new("knowledge", "知识包：常驻动作路由与定义", ResidentActionGuidance));
    }

    /// <summary>索引必须覆盖注册表里的每一个单元（新单元不需要手写卡片也有摘要）；规格卡给出真实必填参数。</summary>
    private static void CardsCoverAllUnits()
    {
        var rows = Rows(Units(null, null, null));
        var registered = StepRegistry.Default.Units.Select(unit => unit.Spec.Key).ToList();

        Check.Equal(registered.Count, rows.Count, "索引行数应与注册单元一致");
        foreach (string key in registered)
        {
            Dictionary<string, object?>? row = RowOf(Units(null, null, null), key);
            Check.True(row != null, $"单元「{key}」没有索引行");
            if (row == null) continue;
            Check.True(row.ContainsKey("summary") && row["summary"] is string text && text.Length > 0,
                $"单元「{key}」缺少 summary");
            Check.True(!row.ContainsKey("required"), $"单元「{key}」索引行不该带 required（用 units(key) 取卡）");

            if (!StepRegistry.Default.TryGet(key, out IStepUnit unit))
            {
                Check.True(false, $"单元「{key}」不在注册表里");
                continue;
            }

            var card = CardRow(key);
            if (unit.Spec.DeclaresOperations)
            {
                // 模块概览卡只保留 operation 驱动与按预算裁剪后的字段；各操作的必填 / 输出查操作卡。
                Check.True(InputsOf(card).Any(input => (string?)input["key"] == "operation"),
                    $"模块「{key}」概览卡应保留 operation 输入");
                foreach (OperationSpec operation in unit.Spec.Operations)
                    Check.True(KnowledgePack.OperationCards.ContainsKey($"{key}#{operation.Key}"),
                        $"模块「{key}」缺少操作卡 {operation.Key}");
                continue;
            }

            var expected = unit.Spec.Inputs.Where(input => input.Required).Select(input => input.Key).ToList();
            var actual = InputsOf(card).Where(input => input["required"] is true)
                .Select(input => (string)input["key"]!).ToList();
            Check.Equal(string.Join(",", expected), string.Join(",", actual),
                $"单元「{key}」的必填参数与声明不一致");
        }

        // 分页：limit 不改变 total，hasMore 能继续。
        Dictionary<string, object?> first = Units(null, null, null, 5);
        Check.Equal(5, Rows(first).Count, "limit=5 应只回 5 条");
        Check.Equal(registered.Count, (int)first["total"]!, "分页不应改变 total");
        Check.True((bool)first["hasMore"]!, "还有剩余时 hasMore 应为真");
    }

    /// <summary>每张卡片都要有一句摘要和至少一条坑；单元概览覆盖全部注册单元，模块操作卡覆盖全部 (unit, operation)。</summary>
    private static void CardsHaveSummaryAndPitfalls()
    {
        var registered = StepRegistry.Default.Units.Select(unit => unit.Spec.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        Check.Equal(registered.Count, KnowledgePack.Cards.Count, "卡片数应与注册单元数一致");

        int declaredOperations = 0;
        foreach (IStepUnit unit in StepRegistry.Default.Units)
        {
            if (!unit.Spec.DeclaresOperations) continue;
            Check.True(KnowledgePack.Cards.ContainsKey(unit.Spec.Key),
                $"模块「{unit.Spec.Key}」应有概览卡");
            foreach (OperationSpec operation in unit.Spec.Operations)
            {
                declaredOperations++;
                Check.True(KnowledgePack.OperationCards.ContainsKey($"{unit.Spec.Key}#{operation.Key}"),
                    $"模块「{unit.Spec.Key}」缺操作卡 {operation.Key}");
            }
        }
        Check.True(declaredOperations >= 233, $"模块操作卡应覆盖全部声明操作（实际 {declaredOperations}）");
        Check.Equal(declaredOperations, KnowledgePack.OperationCards.Count,
            "操作卡数量应等于全部模块声明操作数");

        foreach (var pair in KnowledgePack.Cards)
        {
            Check.True(registered.Contains(pair.Key), $"卡片「{pair.Key}」不是已注册单元");
            var value = pair.Value;
            Check.True(!string.IsNullOrWhiteSpace(value.Summary), $"卡片「{pair.Key}」缺少 summary");
            Check.True(value.Pitfalls.Count > 0, $"卡片「{pair.Key}」缺少 pitfalls");
            Check.True(value.Pitfalls.All(pitfall => pitfall.Trim().Length > 0),
                $"卡片「{pair.Key}」有空的 pitfall");
        }

        // 界面路线：写成脚本体才是自绘窗口，卡片要把模式和不可用项放在坑里。
        Check.True(KnowledgePack.Cards.TryGetValue("script.csharp", out var csharp) &&
                   csharp.Pitfalls.Any(pitfall => pitfall.Contains("normal+ui", StringComparison.Ordinal) &&
                                                  pitfall.Contains("RunStep", StringComparison.Ordinal)),
            "script.csharp 卡应写明 normal+ui 与 RunStep 不可用");
        Check.True(KnowledgePack.Cards.TryGetValue("script.dotnet", out var dotnet) &&
                   dotnet.Pitfalls.Count > 0 && dotnet.Example != null,
            "script.dotnet 应有卡（含 pitfalls 与 example）");
        Check.True(KnowledgePack.Cards.TryGetValue("flow.group", out var groupCard) &&
                   groupCard.Pitfalls.Any(pitfall => pitfall.Contains("纯可读分组", StringComparison.Ordinal) &&
                                                     pitfall.Contains("不是循环", StringComparison.Ordinal) &&
                                                     pitfall.Contains("body", StringComparison.Ordinal)) &&
                   groupCard.Pitfalls.Any(pitfall => pitfall.Contains("async", StringComparison.Ordinal) &&
                                                     pitfall.Contains("收尾", StringComparison.Ordinal) &&
                                                     pitfall.Contains("不回写", StringComparison.Ordinal)) &&
                   groupCard.KnowledgeRefs.Contains("skills/flows", StringComparer.OrdinalIgnoreCase),
            "flow.group 卡应写明默认可读分组与 async 异步语义，并引用 skills/flows");
        Check.True(KnowledgePack.Cards.TryGetValue("flow.parallel", out var parallelCard) &&
                   parallelCard.Pitfalls.Any(pitfall => pitfall.Contains("父变量 = 分支变量", StringComparison.Ordinal)) &&
                   parallelCard.Example?.ToJsonString().Contains("\"activeTitle\":\"branchTitle\"",
                       StringComparison.Ordinal) == true,
            "flow.parallel 卡应写明父变量 = 分支变量并给出分支 out 示例");
    }


    /// <summary>app#launch 的规范启动目标：exe 绝对路径或 shell:AppsFolder\AUMID，知识卡 / 参数 / 工具描述要一致。</summary>
    private static void AppLaunchTargetGuidance()
    {
        Check.True(KnowledgePack.OperationCards.TryGetValue("app#launch", out KnowledgePack.UnitCard? launch) &&
                   launch.Pitfalls.Any(pitfall => pitfall.Contains(@"shell:AppsFolder\AUMID", StringComparison.Ordinal)),
            "app#launch 卡片应写明包的规范目标是 shell:AppsFolder\\AUMID");
        Check.True(KnowledgePack.Cards.TryGetValue("app", out KnowledgePack.UnitCard? app) &&
                   app.Pitfalls.Any(pitfall => pitfall.Contains(@"shell:AppsFolder\AUMID", StringComparison.Ordinal)),
            "app 概览卡应写明包的规范目标是 shell:AppsFolder\\AUMID");

        InputSpec target = StepRegistry.Default.Get("app").Spec.Inputs.Single(input => input.Key == "target");
        Check.Contains(target.Description, @"shell:AppsFolder\", "app 的 target 参数应写明 shell:AppsFolder 写法");
        Check.Contains(target.Description, "shell:RecycleBinFolder", "app 的 target 参数应写明回收站这类 shell 目标");

        MethodInfo? search = typeof(AiTools).GetMethod(nameof(AiTools.AppsSearch));
        string description = search?.GetCustomAttribute<DescriptionAttribute>()?.Description ?? "";
        Check.Contains(description, @"shell:AppsFolder\AUMID", "ltools_apps_search 描述应写明包返回 shell:AppsFolder\\AUMID 规范目标");
        Check.Contains(description, "app#launch", "ltools_apps_search 描述应写明 target 可直接填进 app#launch");
    }

    private static void CardExamplesValidate()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-card-scripts-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        using var staging = DraftStore.UseDirectoryForTests(root);
        int examples = 0;
        try
        {
            foreach (var pair in KnowledgePack.Cards)
            {
                Check.True(StepRegistry.Default.TryGet(pair.Key, out _), $"卡片「{pair.Key}」不是已注册单元");

                var card = pair.Value;
                foreach (string reference in card.KnowledgeRefs)
                    Check.True(KnowledgePack.KnowledgeRefExists(reference),
                        $"卡片「{pair.Key}」引用了不存在的知识：{reference}");

                if (card.Example == null) continue;
                examples++;

                ActionProgram? program;
                try
                {
                    program = JsonSerializer.Deserialize<ActionProgram>(card.Example.ToJsonString(),
                        DraftStore.Json);
                }
                catch (JsonException ex)
                {
                    Check.True(false, $"卡片「{pair.Key}」的示例不是合法 ActionProgram：{ex.Message}");
                    continue;
                }

                if (program == null)
                {
                    Check.True(false, $"卡片「{pair.Key}」的示例解析为空");
                    continue;
                }

                ActionValidationResult result = ActionValidator.Validate(program, null, null, draftCheck: false);
                foreach (ActionIssue issue in result.Issues.Where(i => i.Severity == IssueSeverity.error))
                    Check.True(false, $"卡片「{pair.Key}」示例校验失败：{issue.Label}{issue.Message}");

                // 脚本示例要真的能编译：走 staging_check 同一套 ScriptIssues。
                // 只查 C# 系（csharp / 文件应用 / 程序集）：python / powershell 依赖本机解释器，门禁里不跑。
                var csharpSteps = program.Steps
                    .Where(step => CodeCheck.KindOf(step.Unit) is CodeCheckKind.csharp
                        or CodeCheckKind.csharpFile or CodeCheckKind.assembly)
                    .ToList();
                if (csharpSteps.Count == 0) continue;

                var subset = new ActionProgram { Name = program.Name };
                foreach (Step step in csharpSteps) subset.Steps.Add(step);
                foreach (ActionIssue issue in AiToolHandlers.ScriptIssues(subset, IdFactory.NewId()))
                    Check.True(issue.Severity != IssueSeverity.error,
                        $"卡片「{pair.Key}」示例脚本编译失败：{issue.Label}{issue.Message}");
            }
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* 留给系统 */ }
        }

        Check.True(examples >= 20, $"精选示例太少（实际 {examples}，计划 20–30）");
    }

    /// <summary>
    /// 速记读写的说明必须点明「不指定就取最近修改的一篇」与「追加用 append + target」，
    /// 否则 agent 会先读一篇再整篇替换，把内容写进自己没打算改的那篇。
    /// 措辞落在两个面上：声明（编辑器提示 / 校验消息）与规格卡（units(key) 的摘要 / 坑）。
    /// </summary>
    private static void NoteUnitsGuidance()
    {
        if (!StepRegistry.Default.TryGet("ltools.note", out IStepUnit notes))
        {
            Check.True(false, "速记模块 ltools.note 应注册");
            return;
        }

        UnitSpec spec = notes.Spec;
        OperationSpec read = spec.Operation("read")!;
        OperationSpec write = spec.Operation("write")!;
        OperationSpec replace = spec.Operation("replace")!;

        Check.Contains(spec.Description, "最近修改", "ltools.note 的说明应写明默认取最近修改的一篇");
        Check.Contains(spec.Description, "都留空", "ltools.note 的说明应写明分类与关键字都留空");
        Check.Contains(spec.Inputs.Single(input => input.Key == "category").Description, "都留空",
            "ltools.note 的分类说明应写明与关键字都留空");
        Check.Contains(spec.Inputs.Single(input => input.Key == "filter").Description, "都留空",
            "ltools.note 的关键字说明应写明与分类都留空");

        InputSpec target = spec.Inputs.Single(input => input.Key == "target");
        Check.Contains(target.Description, "不要读全文", "ltools.note 的追加目标应写明不要读全文再整篇替换");
        Check.Contains(target.Description, "路径", "ltools.note 的追加目标应写明是文件路径");
        InputSpec mode = spec.Inputs.Single(input => input.Key == "mode");
        Check.Contains(mode.Labels?["append"] ?? "", "target", "ltools.note 的 append 选项应写明按 target 选目标");

        Check.Contains(replace.Description, "append", "ltools.note 的 replace 说明应指向 write 的 append");
        Check.Contains(read.Description, "最近修改", "ltools.note 的 read 说明应写明默认取最近修改的一篇");
        Check.Contains(write.Description, "append", "ltools.note 的 write 说明应写明 append");

        Dictionary<string, object?> payload = KnowledgePack.CompactCard(spec);
        payload["ok"] = true;
        string card = AiToolHandlers.RenderReceipt(payload);
        Check.Contains(card, "最近修改", "速记模块概览卡应写明「最近修改」");
        Check.Contains(card, "不要读全文", "速记模块概览卡应写明「不要读全文」");
        Check.True(card.Length <= 1300, $"速记模块概览卡超过 1,300 字符（{card.Length}）");
        Check.Note($"速记模块概览卡 {card.Length}/1300");

        foreach (string operationKey in new[] { "read", "write", "replace" })
        {
            Dictionary<string, object?> opCard = KnowledgePack.CompactOperationCard(spec, spec.Operation(operationKey)!);
            opCard["ok"] = true;
            string text = AiToolHandlers.RenderReceipt(opCard);
            Check.True(text.Length <= 1300, $"速记操作卡 {operationKey} 超过 1,300 字符（{text.Length}）");
        }
    }

    /// <summary>别名必须指向存在的单元；同一别名不能指两个单元。</summary>
    private static void AliasesAndRefsExist()
    {
        var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in KnowledgePack.Cards)
        {
            foreach (string alias in pair.Value.Aliases)
            {
                Check.True(alias.Trim().Length > 0, $"卡片「{pair.Key}」有空别名");
                if (seen.TryGetValue(alias, out string? owner))
                    Check.Equal(owner, pair.Key, $"别名「{alias}」同时指向 {owner} 与 {pair.Key}");
                else
                    seen[alias] = pair.Key;

                Check.Equal(pair.Key, KnowledgePack.UnitOfAlias(alias), $"按别名「{alias}」应找到 {pair.Key}");
            }
        }

        // 别名真的能从 units 查到。
        foreach (var pair in seen.Take(5))
        {
            var rows = Rows(Units(pair.Key, null, null));
            Check.True(rows.Any(row => (string?)row["key"] == pair.Value),
                $"按别名「{pair.Key}」查不到 {pair.Value}");
        }

        Check.Equal("文本编辑器,text editor", string.Join(",", KnowledgePack.AliasesOf("ui.textWindow")),
            "ui.textWindow 卡片只保留「文本编辑器」「text editor」两个别名");
        Check.Equal("ui.textWindow", KnowledgePack.UnitOfAlias("文本编辑器"),
            "按「文本编辑器」应找到 ui.textWindow");
        Check.Equal("ui.textWindow", KnowledgePack.UnitOfAlias("text editor"),
            "按「text editor」应找到 ui.textWindow");
        if (KnowledgePack.Cards.TryGetValue("ui.textWindow", out KnowledgePack.UnitCard? card))
        {
            Check.Contains(card.Summary ?? "", "文本编辑器", "ui.textWindow 卡片摘要使用「文本编辑器」");
        }

        Dictionary<string, object?> payload = KnowledgePack.CompactCard(
            StepRegistry.Default.Get("ui.textWindow").Spec);
        payload["ok"] = true;
        string textEditorCard = AiToolHandlers.RenderReceipt(payload);
        Check.True(textEditorCard.Length <= 1300,
            $"ui.textWindow 卡片超过 1,300 字符（{textEditorCard.Length}）");
        Check.Note($"ui.textWindow 卡片 {textEditorCard.Length}/1300");
    }

    /// <summary>
    /// 体积预算：rules ≤900、12 篇技能与 9 篇字段各按单页预算、
    /// 知识目录 ≤150,000 字符、页数 41；guide 默认 / brief ≤500、命中任务 ≤600。
    /// </summary>
    /// <remarks>
    /// 知识文件按「检出的样子」计量：本机工作副本是 LF，CI 检出是 CRLF，同一份文件差一行 1 字节。
    /// 不统一的话本地绿、CI 红（v2.6.48 就是栽在 index 的 63 行差上），所以这里统一换算成 LF 再比。
    /// </remarks>
    private static void SizeBudgets()
    {
        int rulesChars = CheckedOutChars(KnowledgePack.Read("rules"));
        Check.True(rulesChars <= 900, $"rules.md 超过 900 字符（{rulesChars}）");
        Check.Note($"rules {rulesChars}/900");

        var pageSizes = new List<string>();
        foreach ((string name, int budget) in SkillBudgets())
        {
            int chars = CheckedOutChars(KnowledgePack.Read($"skills/{name}"));
            Check.True(chars <= budget, $"技能「{name}」超过预算（{chars} / {budget}）");
            pageSizes.Add($"{name} {chars}/{budget}");
        }

        foreach ((string name, int budget) in FieldBudgets())
        {
            int chars = CheckedOutChars(KnowledgePack.Read($"fields/{name}"));
            Check.True(chars <= budget, $"字段页「{name}」超过预算（{chars} / {budget}）");
            pageSizes.Add($"fields/{name} {chars}/{budget}");
        }

        Check.Note("单页：" + string.Join("；", pageSizes));

        KnowledgePack.KnowledgeManifest? manifest = KnowledgePack.Manifest();
        Check.True(manifest != null, "知识包缺少 .manifest.json");
        if (manifest != null)
        {
            int total = 0;
            foreach (string name in manifest.Files.Keys)
            {
                string path = Path.Combine(KnowledgePack.Dir, name.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(path)) total += CheckedOutChars(File.ReadAllText(path));
            }

            Check.True(total <= 150_000, $"知识目录超过 150,000 字符（{total}）");
            Check.Equal(41, manifest.Files.Count, "知识目录应有 41 个文件（12 技能 + 9 字段 + rules / api / 17 域页 / cards）");
            Check.Note($"知识目录 {total} 字符 / 150,000；文件 {manifest.Files.Count} / 41");
        }

        string guide = AiToolHandlers.Call("ltools_guide", null, () => AiToolHandlers.Guide(null, false));
        string matched = AiToolHandlers.Call("ltools_guide", null,
            () => AiToolHandlers.Guide("文本 / 表格 / 数据", false));
        string brief = AiToolHandlers.Call("ltools_guide", null, () => AiToolHandlers.Guide(null, true));
        Check.True(guide.Length <= 500, $"ltools_guide(默认) 回执超过 500 字符（{guide.Length}）");
        Check.True(matched.Length <= 600, $"ltools_guide(命中) 回执超过 600 字符（{matched.Length}）");
        Check.True(brief.Length <= 500, $"ltools_guide(brief) 回执超过 500 字符（{brief.Length}）");
        Check.Note($"guide 默认 {guide.Length}/500；命中 {matched.Length}/600；brief {brief.Length}/500");

        // 边界：任务串不回显，再长也只影响匹配，不顶破回执（两条路线同时命中的最坏情况）。
        string longTask = "文本 网页 " + new string('长', 194);
        Check.Equal(200, longTask.Length, "长任务串应是 200 字符");
        string longGuide = AiToolHandlers.Call("ltools_guide", null, () => AiToolHandlers.Guide(longTask, false));
        Check.True(longGuide.Length <= 600, $"ltools_guide(200 字任务) 回执超过 600 字符（{longGuide.Length}）");
        Check.False(longGuide.Contains("\"task\"", StringComparison.Ordinal), "长任务也不回显 task");
        Check.Note($"guide(200 字任务) {longGuide.Length}/600");

        foreach (Dictionary<string, object?> row in Rows(Units(null, null, null)))
        {
            if (row["summary"] is string summary)
                Check.True(summary.Length <= 200, $"单元「{row["key"]}」卡片摘要超过 200 字");
        }
    }

    /// <summary>
    /// 12 篇技能的单页预算（§3.2）。
    /// </summary>
    /// <remarks>
    /// P2 上调理由：每页多一行读法句 + 三句引导（§4 #8 / #11 / #12），
    /// runtimes 1,600→1,720、desktop 1,600→1,700、flows / data 1,700→1,820、forms 1,600→1,710、
    /// server 1,400→1,530、edit 1,300→1,400、browser 2,600→2,700；
    /// config 因开放 8 个设置域（面板 / 各域校验 / 密钥掩码 / 警告）预算 3,000；
    /// ui 因补齐组件 / 默认样式 / 模板速查 3,000→3,600（完整目录在 docs/ui-kit.md）。数字与实测只差余量，别再随手加。
    /// </remarks>
    private static IEnumerable<(string Name, int Budget)> SkillBudgets()
    {
        yield return ("author", 3400);
        yield return ("script", 2600);
        yield return ("runtimes", 1720);
        yield return ("edit", 1400);
        yield return ("browser", 2700);
        yield return ("ui", 3600);
        yield return ("desktop", 2100);
        yield return ("flows", 1820);
        yield return ("data", 1820);
        yield return ("forms", 1710);
        yield return ("server", 1530);
        yield return ("config", 3000);
    }

    /// <summary>
    /// 9 篇字段页的单页预算（§3.2 + P2 的 binding 与读法行）。
    /// </summary>
    /// <remarks>
    /// P2 上调理由：第 2 行多一句「只读被指向的那一节」+ 三句引导（§4 #14 / #15 / #16），
    /// conditions 1,100→1,120、failures 1,800→1,860、screen-region 700→710、json-path 650→670、http 1,100→1,120。
    /// </remarks>
    private static IEnumerable<(string Name, int Budget)> FieldBudgets()
    {
        yield return ("conditions", 1120);
        yield return ("failures", 1860);
        yield return ("special-values", 700);
        yield return ("macro-data", 800);
        yield return ("browser-locators", 1300);
        yield return ("screen-region", 710);
        yield return ("json-path", 670);
        yield return ("http", 1120);
        yield return ("binding", 1400);
    }

    /// <summary>
    /// 分层：<c>rules</c> 只给边界，任务手册按 <c>guide.read</c> 整篇读，工具名单只在 <c>tools/list</c>；
    /// 规格卡用 refs 指向真实知识页，不再有单卡指针与 index / capabilities 副本。
    /// </summary>
    private static void LayeredDocs()
    {
        string rules = KnowledgePack.Read("rules");
        Check.True(KnowledgePack.SectionsOf(rules).Any(section => section.Id == "boundary"),
            "rules 应保留 boundary 小节");
        Check.Equal("boundary,shape,ask,stop",
            string.Join(",", KnowledgePack.SectionsOf(rules).Select(section => section.Id)),
            "rules 应有边界 / 形态 / 问不问 / 何时停四节");
        Check.False(KnowledgePack.KnowledgeRefExists("tools"),
            "工具名单只在 tools/list：知识包不再有 tools 页");

        string normal = AiToolHandlers.Call("ltools_guide", null, () => AiToolHandlers.Guide("文本", false));
        Check.False(normal.Contains("\"more\"", StringComparison.Ordinal), "guide 不再带 more");
        Check.False(normal.Contains("\"toolGroups\"", StringComparison.Ordinal), "guide 不应带 toolGroups");
        Check.False(normal.Contains("\"cards\"", StringComparison.Ordinal), "guide 不应内联卡片");
        Check.Contains(normal, "\"read\":{\"page\":\"skills/script\"", "命中路线的 read 指向唯一手册");
        Check.Contains(normal, "\"when\":", "read 带 when");
        Check.Contains(normal, "\"next\":{\"tool\":\"ltools_staging_create\"", "命中路线时 next 指向 create");

        string brief = AiToolHandlers.Call("ltools_guide", null, () => AiToolHandlers.Guide("文本", true));
        Check.False(brief.Contains("\"more\"", StringComparison.Ordinal), "guide(brief) 不带隐藏工具目录");

        foreach (string key in new[] { "browser", "script.action", "clipboard" })
        {
            Dictionary<string, object?> card = CardRow(key);
            Check.True(card["refs"] is List<string> refs && refs.Count > 0,
                $"规格卡「{key}」应带真实知识页引用");
            if (card["refs"] is List<string> refs2)
                foreach (string reference in refs2)
                    Check.True(KnowledgePack.KnowledgeRefExists(reference),
                        $"规格卡「{key}」引用了不存在的页：{reference}");
            Check.False(card.ContainsKey("docs"), $"规格卡「{key}」不该再带 units/<key> 指针");
        }

        Dictionary<string, object?> index = Units(null, null, null);
        Check.True(index["categories"] is string categories &&
                   categories.Contains("流程控制", StringComparison.Ordinal) &&
                   categories.Contains("网络与浏览器", StringComparison.Ordinal),
            "units 索引顶部应带新分类计数");
        Dictionary<string, object?> row = Rows(Units(null, null, null, 5))[0];
        Check.True(row.ContainsKey("key") && row.ContainsKey("summary"), "索引行应有 key / summary");
        Check.False(row.ContainsKey("required") || row.ContainsKey("description") || row.ContainsKey("pitfalls"),
            "索引行不该带必填 / 长文 / 坑");

        string cold = AiToolHandlers.Call("ltools_guide", null, () => AiToolHandlers.Guide("冷启动未知单元", true));
        Check.Contains(cold, "\"shape\":\"script\"", "无路线命中的冷启动任务默认脚本形态");
        Check.Contains(cold, "\"shapeWhy\":\"默认脚本", "冷启动任务应带默认脚本的选择理由");
        Check.Contains(cold, "\"routes\":[]", "未命中时不给路线");
        Check.True(AiToolHandlers.Units("二维码", null, null, null, null, 10)["units"] is { } list &&
                   ((IEnumerable<Dictionary<string, object?>>)list).Any(item =>
                       (string?)item["key"] == "image"),
            "guide 未命中后应能靠 units 找到 image 模块");

        CheckAuthorKnownUnits();
    }

    /// <summary>首读面（ServerInstructions / 工具描述 / guide）与 create 回执都要能看见两种形态、默认脚本与理由。</summary>
    private static void ShapeSelection()
    {
        KnowledgePack.KnowledgeSection? section = KnowledgePack.SectionsOf(KnowledgePack.Read("rules"))
            .FirstOrDefault(item => item.Id == "shape");
        Check.True(section != null, "rules 应有 shape 小节");
        if (section != null)
            foreach (string keyword in new[]
                     {
                         "脚本动作", "组合动作", "默认脚本", "lt.Actions.RunStep", "lt.Window", "lt.Screen",
                         "ui.xaml", "不询问用户", "shapeWhy",
                     })
                Check.Contains(section.Content, keyword, $"rules#shape 应写明「{keyword}」");

        static string Desc(MemberInfo member) =>
            member.GetCustomAttribute<DescriptionAttribute>()?.Description ?? "";

        MethodInfo guideMethod = typeof(AiTools).GetMethod(nameof(AiTools.Guide))!;
        MethodInfo createMethod = typeof(AiTools).GetMethod(nameof(AiTools.StagingCreate))!;
        string guideDesc = Desc(guideMethod);
        string createDesc = Desc(createMethod);
        foreach (string keyword in new[] { "脚本动作", "组合动作", "默认脚本" })
        {
            Check.Contains(guideDesc, keyword, $"ltools_guide 描述应出现「{keyword}」");
            Check.Contains(createDesc, keyword, $"ltools_staging_create 描述应出现「{keyword}」");
        }

        Check.True(guideMethod.GetParameters()[0].GetCustomAttribute<DescriptionAttribute>()?.Description?.Contains("形态") == true,
            "ltools_guide.task 参数应有形态说明");
        Check.True(createMethod.GetParameters().Single(p => p.Name == "shape")
                .GetCustomAttribute<DescriptionAttribute>()?.Description?.Contains("脚本动作") == true,
            "ltools_staging_create.shape 参数应说明脚本动作 / 组合动作");
        Check.True(createMethod.GetParameters().Single(p => p.Name == "text")
                .GetCustomAttribute<DescriptionAttribute>()?.Description?.Contains("C#") == true,
            "ltools_staging_create.text 参数应说明脚本体 / 动作文本");

        var cases = new (string? Task, string Shape, string Why)[]
        {
            (null, "script", "默认脚本"),
            ("新建一个处理剪贴板文本的动作", "script", "默认脚本"),
            ("做一个逐步查看每一步、可单步重试的流程", "steps", "组合"),
            ("用 ui.xaml 显示消息", "steps", "组合"),
            ("做一个带界面的小工具，脚本实现", "script", "默认脚本"),
            ("用组合动作实现", "steps", "组合"),
            ("用脚本动作实现", "script", "默认脚本"),
            ("改已有动作的说明", "either", "保持原形态"),
            ("改已有动作，需要逐步查看并单步重试", "either", "保持原形态"),
            ("改已有动作，改成脚本动作", "script", "默认脚本"),
            ("改已有动作，改成组合动作", "steps", "组合"),
            ("把已有脚本动作改成组合动作", "steps", "组合"),
            ("把已有组合动作改成脚本动作", "script", "默认脚本"),
        };
        foreach ((string? task, string wantShape, string why) in cases)
        {
            Dictionary<string, object?> guide = AiToolHandlers.Guide(task, true);
            Check.Equal(wantShape, (string?)guide["shape"], $"guide 形态（{task ?? "无任务"}）应为 {wantShape}");
            Check.Contains((string)guide["shapeWhy"]!, why,
                $"guide 形态理由（{task ?? "无任务"}）应含「{why}」");
            string receipt = AiToolHandlers.Call("ltools_guide", null, () => AiToolHandlers.Guide(task, true));
            Check.True(receipt.Length <= (task == null ? 500 : 600),
                $"guide 形态探针回执超预算（{task ?? "无任务"}：{receipt.Length}）");
        }

        string root = Path.Combine(Path.GetTempPath(), "ltools-shape-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        using var staging = DraftStore.UseDirectoryForTests(root);
        string? scriptId = null, stepsId = null;
        try
        {
            Dictionary<string, object?> script = AiToolHandlers.StagingCreate("形态探针脚本", "", null,
                shape: "script");
            scriptId = (string)script["draftId"]!;
            Check.Equal("script", (string?)script["shape"], "create(shape=script) 回执形态");
            Check.Contains((string)script["shapeWhy"]!, "默认脚本", "create(shape=script) 回执理由");

            Dictionary<string, object?> steps = AiToolHandlers.StagingCreate("形态探针组合", "", null,
                shape: "steps");
            stepsId = (string)steps["draftId"]!;
            Check.Equal("steps", (string?)steps["shape"], "create(shape=steps) 回执形态");
            Check.Contains((string)steps["shapeWhy"]!, "组合", "create(shape=steps) 回执理由");
            Check.Contains(AiToolHandlers.ShapeWhyOf("script", copied: true), "保持原形态",
                "复制已有动作的理由应是保持原形态");
        }
        finally
        {
            foreach (string? id in new[] { scriptId, stepsId })
            {
                if (id == null) continue;
                try { DraftStore.Delete(id, force: true); } catch { /* 清理失败不影响断言 */ }
            }

            try { Directory.Delete(root, recursive: true); } catch { /* 留给系统 */ }
        }
    }

    /// <summary>
    /// <c>skills/author</c> 的「可直接写的单元」是模型直写的白名单：每个键都必须真的注册。
    /// 键写错时模型会照抄出一个不存在的单元，比清单缺失更难查。
    /// </summary>
    private static void CheckAuthorKnownUnits()
    {
        string content = KnowledgePack.Read("skills/author");
        KnowledgePack.KnowledgeSection? section = KnowledgePack.SectionsOf(content)
            .FirstOrDefault(item => item.Id == "可直接写的单元");
        Check.True(section != null, "skills/author 缺少「可直接写的单元」小节");
        if (section == null) return;

        var keys = Regex.Matches(section.Content, "`([a-z][A-Za-z0-9]*(?:\\.[A-Za-z0-9]+)*)`")
            .Select(match => match.Groups[1].Value)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        Check.True(keys.Count >= 18, $"「可直接写的单元」应列 ≥18 个键（实际 {keys.Count}）");
        foreach (string key in keys)
            Check.True(StepRegistry.Default.TryGet(key, out _), $"「可直接写的单元」里的「{key}」不是已注册单元");
        Check.Note($"可直接写的单元 {keys.Count} 个");
    }

    /// <summary>P1 体积红线：索引 ≤3,600、单卡 ≤1,300、keys 五张 ≤5,000、guide ≤500。</summary>
    private static void ToolTextBudgets()
    {
        string index = AiToolHandlers.Call("ltools_units", null,
            () => AiToolHandlers.Units(null, null, null, null, null, 30));
        Check.True(index.Length <= 3600, $"units 索引超过 3,600 字符（{index.Length}）");
        Check.Note($"units 索引 {index.Length} 字符 / 3600");

        string filtered = AiToolHandlers.Call("ltools_units", null,
            () => AiToolHandlers.Units("窗口", null, null, null, null, 30));
        Check.True(filtered.Length <= 4000, $"units(query) 超过 4,000 字符（{filtered.Length}）");

        string one = AiToolHandlers.Call("ltools_units", null,
            () => AiToolHandlers.Units(null, "clipboard", null, null, null, 30));
        Check.True(one.Length <= 1300, $"units(key) 单张规格卡超过 1,300 字符（{one.Length}）");
        Check.Note($"units(clipboard) {one.Length} 字符 / 1300");

        int maxCard = 0;
        string maxKey = "";
        foreach (IStepUnit unit in StepRegistry.Default.Units)
        {
            Dictionary<string, object?> payload = KnowledgePack.CompactCard(unit.Spec);
            payload["ok"] = true;
            string card = AiToolHandlers.RenderReceipt(payload);
            if (card.Length <= maxCard) continue;
            maxCard = card.Length;
            maxKey = unit.Spec.Key;
        }

        Check.True(maxCard <= 1300, $"规格卡最大 {maxCard} 字符（{maxKey}）超过 1,300");
        Check.Note($"最大规格卡 {maxKey} {maxCard} 字符 / 1300");

        Dictionary<string, object?> csharpCard = KnowledgePack.CompactCard(
            StepRegistry.Default.Get("script.csharp").Spec);
        Check.True(csharpCard["pitfalls"] is List<string> csharpTips &&
                   csharpTips.Any(tip => tip.Contains("normal+ui", StringComparison.Ordinal) &&
                                         tip.Contains("RunStep", StringComparison.Ordinal)),
            "script.csharp 规格卡要留住 normal+ui 那条坑（预算裁剪不能先删它）");

        string many = AiToolHandlers.Call("ltools_units", null,
            () => AiToolHandlers.Units(null, null,
                new[] { "clipboard#readText", "text", "data", "ui.toast", "window#find" },
                null, null, 30));
        Check.True(many.Length <= 5000, $"units keys 五张超过 5,000 字符（{many.Length}）");
        Check.Note($"units 五张 {many.Length} 字符 / 5000");

        string guideNormal = AiToolHandlers.Call("ltools_guide", null,
            () => AiToolHandlers.Guide("文本", false));
        Check.True(guideNormal.Length <= 600, $"guide(task) 超过 600 字符（{guideNormal.Length}）");
        Check.Note($"guide(task) {guideNormal.Length} 字符 / 600");
        Check.True(guideNormal.Contains("\"routes\"", StringComparison.Ordinal), "命中任务应给路线");
        Check.True(guideNormal.Contains("script.action", StringComparison.Ordinal),
            "文本类任务的路线应是 script.action");
        Check.False(guideNormal.Contains("\"cards\"", StringComparison.Ordinal),
            "guide 不该再内联卡片");
        Check.False(guideNormal.Contains("\"task\"", StringComparison.Ordinal),
            "guide 不回显 task（长度随任务串，顶破回执预算）");

        string guideDefault = AiToolHandlers.Call("ltools_guide", null,
            () => AiToolHandlers.Guide(null, false));
        Check.True(guideDefault.Length <= 500, $"guide() 默认超过 500 字符（{guideDefault.Length}）");
        Check.Note($"guide() {guideDefault.Length} 字符 / 500");
        Check.False(guideDefault.Contains("\"more\"", StringComparison.Ordinal),
            "guide 不再带隐藏工具目录");
        Check.True(guideDefault.Contains("\"ruleIds\"", StringComparison.Ordinal),
            "guide 应给规则 id");

        string guideBrief = AiToolHandlers.Call("ltools_guide", null,
            () => AiToolHandlers.Guide("网页", true));
        Check.True(guideBrief.Length <= 500, $"guide(brief) 超过 500 字符（{guideBrief.Length}）");
        Check.Note($"guide(brief) {guideBrief.Length} 字符 / 500");

        Dictionary<string, object?> slice = AiToolHandlers.Knowledge("api/window", null, "find", false);
        Check.True(((string)slice["content"]!).Contains("Find", StringComparison.Ordinal),
            "knowledge(section) 应只回那一节");

        Dictionary<string, object?> compact = CardRow("browser");
        Check.True(compact.ContainsKey("inputs") && compact.ContainsKey("outputs"),
            "规格卡应有 inputs / outputs");
        Check.False(compact.ContainsKey("description") || compact.ContainsKey("category") ||
                    compact.ContainsKey("oneLine"), "规格卡不该带 description / category / oneLine");

        int withExample = 0, withPitfalls = 0;
        foreach (IStepUnit unit in StepRegistry.Default.Units)
        {
            Dictionary<string, object?> card = KnowledgePack.CompactCard(unit.Spec);
            if (card.ContainsKey("example")) withExample++;
            if (card.ContainsKey("pitfalls")) withPitfalls++;
        }

        Check.True(withPitfalls == StepRegistry.Default.Units.Count, "每张规格卡都应带 pitfalls");
        Check.True(withExample >= 20, $"规格卡应普遍带 example（实际 {withExample}）");
        Check.Note($"规格卡：{withExample} 张带 example / {withPitfalls} 张带 pitfalls");
        Check.True(KnowledgePack.OperationCards.TryGetValue("window#wait", out var waitCard) &&
                   waitCard.Pitfalls.Count > 0, "window#wait 的操作卡应带 pitfalls");
    }


    /// <summary>字符数（UTF-16）：统一成 LF，避免本机 / CI 的行尾差异。</summary>
    private static int CheckedOutChars(string text) => text.Replace("\r\n", "\n").Length;

    /// <summary>同一个 units 索引内容：缩进 JSON vs 实际紧凑回执，字符数应至少降 30%。</summary>
    private static void CompactReceipt()
    {
        Dictionary<string, object?> content = AiToolHandlers.Units(null, null, null, null, null, 30);
        content.TryAdd("ok", true);
        var indentedOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        string indented = JsonSerializer.Serialize(content, indentedOptions);
        string compact = AiToolHandlers.Call("ltools_units", null,
            () => AiToolHandlers.Units(null, null, null, null, null, 30));
        Check.True(compact.Length <= indented.Length * 0.70,
            $"紧凑回执应比缩进至少小 30%（{compact.Length} / {indented.Length}）");
        Check.Note($"紧凑 {compact.Length} 字符 vs 缩进 {indented.Length}（-{100 - compact.Length * 100 / indented.Length}%）");
    }

    /// <summary>check 回填 usedSpecs：只列实际引用单元，含必填项与一行签名。</summary>
    private static void CheckUsedSpecs()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-usedspecs-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        using var staging = DraftStore.UseDirectoryForTests(root);
        DraftMeta? meta = null;
        try
        {
            meta = DraftStore.Create("usedSpecs 校验");
            ActionProgram program = JsonSerializer.Deserialize<ActionProgram>("""
                {
                  "name": "usedSpecs 校验",
                  "variables": [{ "key": "raw", "type": "text", "default": "" }],
                  "steps": [
                    { "unit": "clipboard", "in": { "operation": "readText" }, "out": { "text": "raw" } },
                    { "unit": "ui.toast", "in": { "text": { "var": "raw" } } }
                  ]
                }
                """, DraftStore.Json)!;
            DraftStore.WriteProgram(meta.Id, program);

            Dictionary<string, object?> compact = AiToolHandlers.StagingCheck(meta.Id);
            Check.True(!compact.ContainsKey("usedSpecs"), "默认 check 不应带 usedSpecs（按需 detail=true）");
            Check.True(!compact.ContainsKey("schema"), "默认 check 不应带 schema");

            Dictionary<string, object?> check = AiToolHandlers.StagingCheck(meta.Id, detail: true);
            var specs = (List<Dictionary<string, object?>>)check["usedSpecs"]!;
            Check.Equal(2, specs.Count, "usedSpecs 应回两个实际引用单元（同键去重）");
            Dictionary<string, object?> clipboard = specs.First(row => (string?)row["key"] == "clipboard");
            Check.True(clipboard.ContainsKey("name") && clipboard.ContainsKey("summary"),
                "usedSpecs 应带名称与摘要");
            var inputs = (List<Dictionary<string, object?>>)clipboard["inputs"]!;
            Check.True(inputs.Any(row => (string?)row["key"] == "operation"), "usedSpecs 应含实际用到的输入");
            StepRegistry.Default.TryGet("clipboard", out var clipboardUnit);
            foreach (InputSpec required in clipboardUnit.Spec.Inputs.Where(input => input.Required))
                Check.True(inputs.Any(row => (string?)row["key"] == required.Key),
                    $"usedSpecs 应含必填输入「{required.Key}」");
            Check.True(check["specHash"] is string hash && hash.Length == 12, "specHash 应是 12 位哈希");
            Check.True(Encoding.UTF8.GetByteCount(AiToolHandlers.Call("ltools_staging_check", meta.Id,
                () => check)) <= 6000, "usedSpecs 回执应 ≤6,000 字符");
        }
        finally
        {
            if (meta != null) DraftStore.Delete(meta.Id, force: true);
            try { Directory.Delete(root, recursive: true); } catch { /* 留给系统 */ }
        }
    }

    /// <summary>
    /// 回执预算：create / write / check / run 的默认大小。数字来自实测，留一点余量，
    /// 超了就是又有人往默认回执里塞东西。
    /// </summary>
    private static void DraftReceiptBudgets()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-budget-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        using var staging = DraftStore.UseDirectoryForTests(root);
        var created = new List<string>();
        string stage = "create";
        string guard = "";
        try
        {
            string create = AiToolHandlers.Call("ltools_staging_create", null,
                () => AiToolHandlers.StagingCreate("回执预算", "budget", null));
            Check.True(create.Length <= 620, $"create 回执超过 620 字符（{create.Length}）");
            Check.Note($"create 空回执 {create.Length}/620");
            using JsonDocument createDoc = JsonDocument.Parse(create);
            string id = createDoc.RootElement.GetProperty("draftId").GetString()!;
            created.Add(id);
            string revision = createDoc.RootElement.GetProperty("revision").GetString()!;

            stage = "write";
            const string text = """
                [action] name="回执预算"
                [variables]
                var raw: text = ""
                [steps]
                clipboard operation="readText" -> text=raw
                ui.toast text=${raw}
                """;
            string write = AiToolHandlers.Call("ltools_staging_write", id,
                () => AiToolHandlers.StagingWrite(id, text, revision));
            Check.True(write.Length <= 590, $"write 回执超过 590 字符（{write.Length}）");
            Check.False(write.Contains("\"diff\"", StringComparison.Ordinal), "write 不再有 diff");
            using JsonDocument writeDoc = JsonDocument.Parse(write);
            revision = writeDoc.RootElement.GetProperty("revision").GetString()!;

            stage = "cleanCheck";
            string clean = AiToolHandlers.Call("ltools_staging_check", id,
                () => AiToolHandlers.StagingCheck(id));
            Check.True(clean.Length <= 700, $"干净 check 回执超过 700 字符（{clean.Length}）");
            Check.Note($"干净 check 回执 {clean.Length}/700");
            Check.False(clean.Contains("usedSpecs", StringComparison.Ordinal), "默认 check 不应带 usedSpecs");
            Check.False(clean.Contains("\"schema\"", StringComparison.Ordinal), "默认 check 不应带 schema");
            Check.False(clean.Contains("sourceDiff", StringComparison.Ordinal), "默认 check 不应带 sourceDiff");
            using JsonDocument cleanDoc = JsonDocument.Parse(clean);
            string checkedRevision = cleanDoc.RootElement.GetProperty("revision").GetString()!;

            stage = "detail";
            string detail = AiToolHandlers.Call("ltools_staging_check", id,
                () => AiToolHandlers.StagingCheck(id, detail: true));
            Check.Contains(detail, "usedSpecs", "detail=true 应带 usedSpecs");
            Check.Contains(detail, "\"schema\"", "detail=true 应带 schema");

            stage = "badWrite";
            const string bad = """
                [action] name="坏单元"
                [steps]
                ui.progres
                """;
            string badWrite = AiToolHandlers.Call("ltools_staging_write", id,
                () => AiToolHandlers.StagingWrite(id, bad, checkedRevision));
            using JsonDocument badDoc = JsonDocument.Parse(badWrite);
            _ = badDoc.RootElement.GetProperty("revision").GetString()!;
            stage = "brokenCheck";
            string broken = AiToolHandlers.Call("ltools_staging_check", id,
                () => AiToolHandlers.StagingCheck(id));
            Check.True(broken.Length <= 1500, $"错误 check 回执超过 1,500 字符（{broken.Length}）");
            Check.Note($"错误 check 回执 {broken.Length}/1500");
            using JsonDocument brokenDoc = JsonDocument.Parse(broken);
            Check.False(brokenDoc.RootElement.GetProperty("ok").GetBoolean(), "坏单元 check.ok=false");
            Check.True(brokenDoc.RootElement.GetProperty("blocking").GetInt32() > 0, "坏单元应有 blocking");
            JsonElement firstIssue = brokenDoc.RootElement.GetProperty("issues")[0];
            Check.True(firstIssue.GetProperty("line").GetInt32() > 0, "问题应带行号");
            Check.True(firstIssue.TryGetProperty("fix", out JsonElement fix) &&
                       fix.GetProperty("edits").GetArrayLength() > 0, "问题应带可回喂的 fix.edits");

            // 保存总是先校验：坏单元不能保存。
            stage = "saveRejected";
            AiToolException saveError = Check.Throws<AiToolException>(
                () => AiToolHandlers.StagingSave(id,
                    brokenDoc.RootElement.GetProperty("revision").GetString()!, "budget"),
                "有 error 的草稿不能保存");
            Check.Equal("check_failed", saveError?.Code, "拒绝保存的错误码");

            // create(text, check=true)：建草稿 + 写 + 检一次拿完，回执也不能膨胀。
            stage = "combinedCreate";
            string combined = AiToolHandlers.Call("ltools_staging_create", null,
                () => AiToolHandlers.StagingCreate("回执预算 · check", "budget", null, text: text, check: true));
            guard = combined;
            Check.True(combined.Length <= 1100, $"create(text, check=true) 回执超过 1,100 字符（{combined.Length}）");
            Check.Note($"create(text, check) 回执 {combined.Length}/1100");
            using JsonDocument combinedDoc = JsonDocument.Parse(combined);
            string combinedId = combinedDoc.RootElement.GetProperty("draftId").GetString()!;
            created.Add(combinedId);
            Check.True(combinedDoc.RootElement.TryGetProperty("check", out JsonElement nested) &&
                       nested.GetProperty("blocking").GetInt32() == 0, "create(check=true) 的嵌套 check 应无 error");

            stage = "save";
            string combinedRevision = combinedDoc.RootElement.GetProperty("revision").GetString()!;
            string saved = AiToolHandlers.Call("ltools_staging_save", combinedId,
                () => AiToolHandlers.StagingSave(combinedId, combinedRevision, "budget"));
            Check.Contains(saved, "savedRevision", "save 应成功");

            // run 起跑回执（不真跑）：字段只有 runId / 状态 / revision / 快照。
            stage = "runReceipt";
            var run = new AiRun { Id = "run_budget", DraftId = id, Name = "回执预算", Steps = 2 };
            Dictionary<string, object?> runPayload = AiToolHandlers.RunStarted(run, id, revision,
                null, null, "workingCopy", "");
            runPayload.TryAdd("ok", true);
            string runReceipt = AiToolHandlers.RenderReceipt(runPayload);
            int whyChars = runPayload["next"] is Dictionary<string, object?> next
                ? ((string)next["why"]!).Length
                : 0;
            int rulesChars = runPayload["rules"] is List<Dictionary<string, object?>> { Count: > 0 } mounted
                ? ((string)mounted[0]["text"]!).Length
                : 0;
            Check.Note($"run 回执 {runReceipt.Length}/770（next {whyChars} / rules {rulesChars}）");
            Check.True(runReceipt.Length <= 770, $"run 起跑回执超过 770 字符（{runReceipt.Length}）");
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"回执预算用例在「{stage}」失败：{ex.Message}" +
                                                (guard.Length > 0 ? $"；回执：{guard}" : ""), ex);
        }
        finally
        {
            foreach (string id in created)
            {
                try { DraftStore.Delete(id, force: true); }
                catch { /* 清理失败不影响断言 */ }
            }

            try { Directory.Delete(root, recursive: true); } catch { /* 留给系统 */ }
        }
    }

    /// <summary>
    /// 主循环回执只有一个 <c>next</c>（tool + why），不再有三段式 pipeline；规则随回执挂一条
    /// （create / write / edit / check / run / save → 各自页的小节）。
    /// 机械错误带能原样回喂 staging_edit 的 fix；edit 一批原子，save 总是先校验。
    /// </summary>
    private static void ReceiptNextAndFix()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-pipeline-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        using var staging = DraftStore.UseDirectoryForTests(root);
        var created = new List<string>();
        string stage = "create";
        try
        {
            Dictionary<string, object?> NextOf(Dictionary<string, object?> receipt) =>
                (Dictionary<string, object?>)(receipt["next"] ??
                                               throw new InvalidOperationException("回执缺少 next"));

            void AssertNext(Dictionary<string, object?> receipt, string wantTool)
            {
                Check.False(receipt.ContainsKey("pipeline"), "回执不再有 pipeline");
                Dictionary<string, object?> next = NextOf(receipt);
                Check.Equal(2, next.Count, "next 只有 tool / why 两个键");
                Check.Equal(wantTool, (string)next["tool"]!, $"next.tool 应为 {wantTool}");
                Check.True(((string)next["why"]!).Length > 0, "next.why 应有说明");
            }

            void AssertRule(Dictionary<string, object?> receipt, string wantId)
            {
                Check.True(receipt["rules"] is List<Dictionary<string, object?>> { Count: 1 },
                    $"每次只挂 1 条规则（{wantId}）");
                var mounted = (List<Dictionary<string, object?>>)receipt["rules"]!;
                Check.Equal(wantId, (string)mounted[0]["id"]!, $"规则 id 应为 {wantId}");
                Check.True(((string)mounted[0]["text"]!).Length <= RuleAttachments.RuleChars,
                    $"规则正文不超过 {RuleAttachments.RuleChars} 字符");
            }

            JsonElement Edits(params (string Old, string New)[] rows) => JsonSerializer.SerializeToElement(
                rows.Select(row => new Dictionary<string, object?>
                {
                    ["oldText"] = row.Old,
                    ["newText"] = row.New,
                }).ToList());

            // 1. 空 create → next = write，挂 shape。
            Dictionary<string, object?> empty = AiToolHandlers.StagingCreate("pipeline", "pipeline", null);
            string id = (string)empty["draftId"]!;
            created.Add(id);
            AssertNext(empty, "ltools_staging_write");
            AssertRule(empty, "shape");

            // 2. write → next = check，挂 shape。
            stage = "write";
            const string text = """
                [action] name="pipeline"
                [steps]
                ui.toast text="x"
                """;
            Dictionary<string, object?> written = AiToolHandlers.StagingWrite(id, text,
                (string)empty["revision"]!);
            AssertNext(written, "ltools_staging_check");
            AssertRule(written, "params");

            // 3. 干净 check → next = save，挂 fix；4. save → next = run，挂 boundary。
            stage = "cleanCheck";
            Dictionary<string, object?> clean = AiToolHandlers.StagingCheck(id);
            AssertNext(clean, "ltools_staging_save");
            AssertRule(clean, "fix");
            Check.False(clean.ContainsKey("issues"), "干净 check 不再回空 issues");
            stage = "save";
            Dictionary<string, object?> saved = AiToolHandlers.StagingSave(id, (string)clean["revision"]!,
                "pipeline");
            AssertNext(saved, "ltools_staging_run");
            AssertRule(saved, "boundary");

            // 5. edit 改一步 → blocking=0，next 可直接 save。
            stage = "edit";
            string[] lines = ((string)AiToolHandlers.StagingRead(id)["text"]!).Split('\n');
            string toastLine = lines.First(line => line.StartsWith("ui.toast", StringComparison.Ordinal));
            string toastNew = toastLine.Replace("text=\"x\"", "text=\"y\"", StringComparison.Ordinal);
            Dictionary<string, object?> edited = AiToolHandlers.StagingEdit(id,
                Edits((toastLine, toastNew)), (string)clean["revision"]!);
            Check.True(edited["blocking"] is 0, "edit 无 error 时 blocking=0");
            AssertNext(edited, "ltools_staging_save");
            AssertRule(edited, "minimal");
            var applied = (List<object?>)edited["applied"]!;
            Check.Equal(1, applied.Count, "edit 应报告应用 1 项");
            int editedLine = (int)((Dictionary<string, object?>)applied[0]!)["lineStart"]!;
            Check.True(editedLine > 0 &&
                       ((string)AiToolHandlers.StagingRead(id)["text"]!).Split('\n')[editedLine - 1]
                       .Contains("text=\"y\"", StringComparison.Ordinal), "applied 的行号指向改过的那一行");
            Dictionary<string, object?> savedByEdit = AiToolHandlers.StagingSave(id,
                (string)edited["revision"]!, "edit save");
            Check.True(savedByEdit.ContainsKey("savedRevision"), "edit 后可直接保存");

            // 6. 坏 edit → blocking>0，next 回到 edit。
            stage = "badEdit";
            Dictionary<string, object?> broken = AiToolHandlers.StagingEdit(id,
                Edits((toastNew, "ui.progres")), (string)savedByEdit["savedRevision"]!);
            Check.True(broken["blocking"] is int bad && bad > 0, "未知单元应让 edit blocking>0");
            AssertNext(broken, "ltools_staging_edit");
            AssertRule(broken, "minimal");

            // 7. fix：未知单元 / 未知参数 / 缺必填都给 fix.edits，原样回喂 staging_edit 能修好。
            stage = "fixUnit";
            Dictionary<string, object?> unitCreated = AiToolHandlers.StagingCreate("fix unit", null, null,
                text: """
                    [action] name="fix unit"
                    [steps]
                    ui.progres
                    """, check: true);
            string unitId = (string)unitCreated["draftId"]!;
            created.Add(unitId);
            Dictionary<string, object?> unitCheck = (Dictionary<string, object?>)unitCreated["check"]!;
            Dictionary<string, object?>? unitIssue = IssuesOf(unitCheck).FirstOrDefault(row =>
                ((string?)row["message"])?.Contains("未知的动作单元", StringComparison.Ordinal) == true);
            Check.True(unitIssue?["fix"] is Dictionary<string, object?> &&
                       ((List<object?>)((Dictionary<string, object?>)unitIssue["fix"]!)["edits"]!).Count == 1,
                $"未知单元应带一条 fix.edit（path={unitIssue?["path"]} key={unitIssue?["key"]} " +
                $"message={unitIssue?["message"]}）");
            if (unitIssue?["fix"] is Dictionary<string, object?> unitFix)
            {
                var edit = (Dictionary<string, object?>)((List<object?>)unitFix["edits"]!)[0]!;
                Check.Equal("ui.progres", (string?)edit["oldText"], "fix 的 oldText 是那一行");
                Check.Contains((string)edit["newText"]!, "ui.progress", "fix 换成同前缀的真实单元");
                Dictionary<string, object?> fixedEdit = AiToolHandlers.StagingEdit(unitId,
                    JsonSerializer.SerializeToElement(unitFix["edits"]), (string)unitCreated["revision"]!);
                Check.True(fixedEdit["blocking"] is 0, "fix.edits 原样回喂后应无 error");
                Check.True(AiToolHandlers.StagingCheck(unitId)["ok"] is true, "修完 check 应通过");
            }

            stage = "fixParam";
            Dictionary<string, object?> paramCreated = AiToolHandlers.StagingCreate("fix param", null, null,
                text: """
                    [action] name="fix param"
                    [steps]
                    flow.set name="x" value=1 txt="y"
                    """, check: true);
            string paramId = (string)paramCreated["draftId"]!;
            created.Add(paramId);
            var paramIssues = IssuesOf((Dictionary<string, object?>)paramCreated["check"]!);
            Dictionary<string, object?>? keyIssue = paramIssues.FirstOrDefault(row =>
                string.Equals((string?)row["path"], "/steps/0/in/txt", StringComparison.Ordinal));
            Check.True(keyIssue?["fix"] is Dictionary<string, object?>, "未知参数应带 fix");
            if (keyIssue?["fix"] is Dictionary<string, object?> keyFix)
            {
                var edit = (Dictionary<string, object?>)((List<object?>)keyFix["edits"]!)[0]!;
                Check.Contains((string)edit["oldText"]!, "txt=", "fix 的 oldText 是那一行");
                Check.False(((string)edit["newText"]!).Contains("txt=", StringComparison.Ordinal),
                    "fix 去掉未知参数");
                Dictionary<string, object?> fixedEdit = AiToolHandlers.StagingEdit(paramId,
                    JsonSerializer.SerializeToElement(keyFix["edits"]), (string)paramCreated["revision"]!);
                Check.True(fixedEdit["blocking"] is 0, "参数修法回喂后应无 error");
            }

            stage = "fixEnum";
            Dictionary<string, object?> enumCreated = AiToolHandlers.StagingCreate("fix enum", null, null,
                text: """
                    [action] name="fix enum"
                    [steps]
                    clipboard operation="nosuch"
                    """, check: true);
            string enumId = (string)enumCreated["draftId"]!;
            created.Add(enumId);
            var enumIssues = IssuesOf((Dictionary<string, object?>)enumCreated["check"]!);
            Dictionary<string, object?>? badOption = enumIssues.FirstOrDefault(row =>
                ((string?)row["message"])?.Contains("未知操作", StringComparison.Ordinal) == true);
            Check.True(badOption?["fix"] is Dictionary<string, object?>, "枚举 / 操作值不合法应带 fix");
            if (badOption?["fix"] is Dictionary<string, object?> optionFix)
            {
                Check.True(((List<object?>)optionFix["edits"]!).Count == 1, "枚举修法是一条 edit");
                Dictionary<string, object?> fixedEdit = AiToolHandlers.StagingEdit(enumId,
                    JsonSerializer.SerializeToElement(optionFix["edits"]), (string)enumCreated["revision"]!);
                Check.True(fixedEdit["blocking"] is 0, "枚举修法回喂后应无 error");
            }

            // 8. run 起跑 → next = run_output，挂 run。
            stage = "run";
            var run = new AiRun { Id = "run_pipeline", DraftId = id, Name = "pipeline", Steps = 1 };
            Dictionary<string, object?> started = AiToolHandlers.RunStarted(run, id, "rev",
                null, null, "workingCopy", "");
            AssertNext(started, "ltools_run_output");
            AssertRule(started, "run");

            // 9. 没等到终态（窗口类动作）：next 说明看轨迹与停下，回执带 runId。
            stage = "runUnfinished";
            var waiting = new AiRun { Id = "run_waiting", DraftId = id, Name = "窗口", Steps = 1 };
            Dictionary<string, object?> unfinished = AiToolHandlers.RunStarted(waiting, id, "rev",
                null, null, "workingCopy", "");
            AiToolHandlers.AttachWait(unfinished, waiting, 1);
            Dictionary<string, object?> unfinishedNext = NextOf(unfinished);
            Check.Equal("ltools_run_output", (string)unfinishedNext["tool"]!, "超时回执的 next 指向 run_output");
            string why = (string)unfinishedNext["why"]!;
            Check.Contains(why, "ltools_run_stop", "超时回执的 next 要说明用 run_stop 停下");
            Check.Contains(why, "LTools.ScriptHost", "超时回执要说明不要用外部进程杀脚本宿主");
            Check.Equal("run_waiting", (string?)unfinished["runId"], "超时回执带 runId");
            Check.True(unfinished["timedOut"] is true && unfinished["finished"] is false,
                "1 毫秒等不到终态：timedOut=true");
            Check.Contains((string)unfinished["note"]!, "等待超时", "超时回执用 note 说明没等到终态");
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"pipeline / fix 用例在「{stage}」失败：{ex.Message}", ex);
        }
        finally
        {
            foreach (string id in created)
            {
                try { DraftStore.Delete(id, force: true); }
                catch { /* 清理失败不影响断言 */ }
            }

            try { Directory.Delete(root, recursive: true); } catch { /* 留给系统 */ }
        }
    }

    private static List<Dictionary<string, object?>> IssuesOf(Dictionary<string, object?> check) =>
        check.TryGetValue("issues", out object? value) && value is System.Collections.IEnumerable items
            ? items.OfType<Dictionary<string, object?>>().ToList()
            : new List<Dictionary<string, object?>>();

    /// <summary>
    /// 写作面只有一种内容参数：<c>text</c>。steps 形态是整份动作文本，script 形态是脚本体；
    /// 读按行切片，写回再读一字不差。
    /// </summary>
    private static void SingleTextRepresentation()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-one-text-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        using var staging = DraftStore.UseDirectoryForTests(root);
        var created = new List<string>();
        string stage = "create";
        try
        {
            stage = "createSteps";
            const string text = """
                [action] name="单表示"
                [variables]
                var raw: text = ""
                var clean: text = ""
                [steps]
                clipboard operation="readText" -> text=raw
                text operation="trim" text=${raw} -> text=clean
                """;
            Dictionary<string, object?> createdPayload = AiToolHandlers.StagingCreate("单表示", "text", null,
                text: text, check: true);
            string id = (string)createdPayload["draftId"]!;
            created.Add(id);
            Check.Equal(2, (int)createdPayload["steps"]!, "整份动作文本应解析出 2 步");
            Check.Equal(0, (int)((Dictionary<string, object?>)createdPayload["check"]!)["blocking"]!,
                "create(text, check=true) 应无 error");

            stage = "readWhole";
            Dictionary<string, object?> read = AiToolHandlers.StagingRead(id);
            string whole = (string)read["text"]!;
            Check.Contains(whole, "[variables]", "整份动作文本应带 [variables] 节");
            Check.Equal(1, (int)read["lineStart"]!, "默认从第 1 行读");
            Check.Equal((int)read["totalLines"]!, (int)read["lineCount"]!, "默认读整份");
            Check.False(read.ContainsKey("more"), "读整份时没有 more");

            stage = "readSlice";
            Dictionary<string, object?> slice = AiToolHandlers.StagingRead(id, 3, 2);
            Check.Equal(3, (int)slice["lineStart"]!, "切片起点");
            Check.Equal(2, (int)slice["lineCount"]!, "切片行数");
            Check.Equal(2, ((string)slice["text"]!).Split('\n').Length, "切片应只有两行");
            Check.True(slice["more"] is true, "后面还有行时 more=true");
            Check.True((int)slice["totalLines"]! > 2, "totalLines 是整份行数");

            stage = "writeBack";
            Dictionary<string, object?> written = AiToolHandlers.StagingWrite(id, whole,
                (string)read["revision"]!);
            Check.Equal(2, (int)written["steps"]!, "整份动作文本写回仍解析出 2 步");
            Check.Equal(whole, (string)AiToolHandlers.StagingRead(id)["text"]!, "写回再读一字不差");

            stage = "rejectBare";
            AiToolException error = Check.Throws<AiToolException>(
                () => AiToolHandlers.StagingWrite(id, "ui.toast text=\"没有外壳\"",
                    (string)written["revision"]!),
                "只有步骤、没有 [action] 的文本应被拒");
            Check.Equal("invalid_inputs", error?.Code, "缺外壳的错误码");

            stage = "script";
            const string body = "string Main() => \"ok\";";
            Dictionary<string, object?> script = AiToolHandlers.StagingCreate("单表示 · 脚本", null, null,
                shape: "script", text: body, check: true);
            string scriptId = (string)script["draftId"]!;
            created.Add(scriptId);
            Check.Equal("script", (string?)script["shape"], "shape=script");
            Check.Equal(0, (int)((Dictionary<string, object?>)script["check"]!)["blocking"]!,
                "脚本体应能过检查");
            Check.Equal(body, (string)AiToolHandlers.StagingRead(scriptId)["text"]!,
                "脚本形态读回脚本体");
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"单文本表示用例在「{stage}」失败：{ex.Message}", ex);
        }
        finally
        {
            foreach (string id in created)
            {
                try { DraftStore.Delete(id, force: true); }
                catch { /* 清理失败不影响断言 */ }
            }

            try { Directory.Delete(root, recursive: true); } catch { /* 留给系统 */ }
        }
    }

    /// <summary>同一个 requestId 的成功回执直接复用：断线重试不会重复建草稿 / 重复写 / 重复保存。</summary>
    private static void RequestIdempotent()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-idem-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        using var staging = DraftStore.UseDirectoryForTests(root);
        var created = new List<string>();
        try
        {
            Dictionary<string, object?> first = AiToolHandlers.StagingCreate("幂等", "idem", null,
                requestId: "create-1");
            Dictionary<string, object?> again = AiToolHandlers.StagingCreate("幂等", "idem", null,
                requestId: "create-1");
            string id = (string)first["draftId"]!;
            created.Add(id);
            Check.Equal(id, (string)again["draftId"]!, "同 requestId 的 create 应回同一个草稿");
            Check.Equal(1, DraftStore.List().Count, "同 requestId 不应建第二份草稿");

            const string text = """
                [action] name="幂等"
                [steps]
                ui.toast text="x"
                """;
            string revision = (string)first["revision"]!;
            Dictionary<string, object?> written = AiToolHandlers.StagingWrite(id, text,
                revision, requestId: "write-1");
            Dictionary<string, object?> writtenAgain = AiToolHandlers.StagingWrite(id, text,
                "stale-revision-is-ignored-on-replay", requestId: "write-1");
            Check.Equal((string)written["revision"]!, (string)writtenAgain["revision"]!,
                "同 requestId 的 write 应回同一 revision");

            string line = ((string)AiToolHandlers.StagingRead(id)["text"]!)
                .Split('\n').First(item => item.StartsWith("ui.toast", StringComparison.Ordinal));
            JsonElement edits = JsonSerializer.SerializeToElement(new[]
            {
                new Dictionary<string, object?>
                {
                    ["oldText"] = line,
                    ["newText"] = line.Replace("text=\"x\"", "text=\"幂等\"", StringComparison.Ordinal),
                },
            });
            Dictionary<string, object?> edited = AiToolHandlers.StagingEdit(id, edits,
                (string)written["revision"]!, requestId: "edit-1");
            Dictionary<string, object?> editedAgain = AiToolHandlers.StagingEdit(id, edits,
                (string)edited["revision"]!, requestId: "edit-1");
            Check.Equal((string)edited["revision"]!, (string)editedAgain["revision"]!,
                "同 requestId 的 edit 应回同一 revision");

            Dictionary<string, object?> saved = AiToolHandlers.StagingSave(id, (string)edited["revision"]!,
                "幂等", requestId: "save-1");
            Dictionary<string, object?> savedAgain = AiToolHandlers.StagingSave(id, (string)edited["revision"]!,
                "幂等", requestId: "save-1");
            Check.Equal((string)saved["savedRevision"]!, (string)savedAgain["savedRevision"]!,
                "同 requestId 的 save 应回同一保存版本");
        }
        finally
        {
            foreach (string id in created)
            {
                try { DraftStore.Delete(id, force: true); }
                catch { /* 清理失败不影响断言 */ }
            }

            try { Directory.Delete(root, recursive: true); } catch { /* 留给系统 */ }
        }
    }

    /// <summary>脚本里 lt.Actions.RunStep("字面量")：未知键 / 控制流 / 子动作 / 脚本单元 error；带 body 的键 warning。</summary>
    private static void CheckRunUnitLiteral()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-rununit-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        using var staging = DraftStore.UseDirectoryForTests(root);
        DraftMeta? meta = null;
        try
        {
            meta = DraftStore.Create("RunUnit 校验");

            static ActionProgram Program(string key) => JsonSerializer.Deserialize<ActionProgram>($$"""
                {
                  "name": "RunUnit 校验",
                  "steps": [
                    { "unit": "script.csharp", "in": { "code": "var x = lt.Actions.RunStep(\"{{key}}\");" } }
                  ]
                }
                """, DraftStore.Json)!;

            DraftStore.WriteProgram(meta.Id, Program("no.such"));
            Dictionary<string, object?> bad = AiToolHandlers.StagingCheck(meta.Id);
            var badIssues = ((List<object?>)bad["issues"]!).OfType<Dictionary<string, object?>>();
            Check.True(badIssues.Any(row => (string?)row["key"] == "runUnit" &&
                                             string.Equals((string?)row["severity"], "error", StringComparison.OrdinalIgnoreCase)),
                "lt.Actions.RunStep(\"no.such\") 应静态报 error");
            Check.False((bool)bad["ok"]!, "未知 RunUnit 键应让 check.ok=false");

            DraftStore.WriteProgram(meta.Id, Program("flow.set"));
            Dictionary<string, object?> warn = AiToolHandlers.StagingCheck(meta.Id);
            var warnIssues = ((List<object?>)warn["issues"]!).OfType<Dictionary<string, object?>>();
            Check.True(warnIssues.Any(row => (string?)row["key"] == "runUnit" &&
                                             string.Equals((string?)row["severity"], "error", StringComparison.OrdinalIgnoreCase)),
                "lt.Actions.RunStep(\"flow.set\") 应静态报 error");
            Check.False((bool)warn["ok"]!, "控制流 RunUnit 应让 check.ok=false");
        }
        finally
        {
            if (meta != null) DraftStore.Delete(meta.Id, force: true);
            try { Directory.Delete(root, recursive: true); } catch { /* 留给系统 */ }
        }
    }

    /// <summary>单卡已并入 units：卡片带 pitfalls / example；不再生成 units/*.md；检索仍覆盖 cards.json。</summary>
    private static void UnitCardsAndSearch()
    {
        string unitsRoot = Path.Combine(KnowledgePack.Dir, "units");
        string[] unitFiles = Directory.Exists(unitsRoot)
            ? Directory.GetFiles(unitsRoot, "*.md", SearchOption.AllDirectories)
            : Array.Empty<string>();
        Check.Equal(0, unitFiles.Length, "不再生成 units/<key>.md 单卡");

        Dictionary<string, object?> card = CardRow("script.action");
        Check.Equal("script.action", (string?)card["key"], "units(key) 应回对应单元");
        Check.True(card.ContainsKey("pitfalls") && card.ContainsKey("example"),
            "script.action 卡应带 pitfalls / example");
        Check.False(card.ContainsKey("docs"), "卡片不再指向 units/<key> 单卡");

        Dictionary<string, object?> grep = AiToolHandlers.Knowledge(null, "staging_run", null, false);
        Check.Equal("search", (string?)grep["kind"], "检索回执应是 search");
        var matches = (List<Dictionary<string, object?>>)grep["matches"]!;
        Check.True(matches.Count is >= 5 and <= 20, $"knowledge 检索应命中 5–20 条（实际 {matches.Count}）");
        Check.True(matches.All(row => row["name"] is string && row["line"] is int && row["text"] is string),
            "检索每条应有 name / line / text");

        // 单卡文本并进 cards.json 后仍要能被检索到（否则知识从工具面消失）。
        Dictionary<string, object?> cardHit = AiToolHandlers.Knowledge(null, "不是精确标题", null, false);
        var cardMatches = (List<Dictionary<string, object?>>)cardHit["matches"]!;
        Check.True(cardMatches.Any(row => (string?)row["name"] == "units/cards.json"),
            "knowledge 检索应扫到 units/cards.json");
    }


    /// <summary>manifest 里每个文件的哈希必须与磁盘内容一致；版本 / 单元数 / 技能数对得上。</summary>
    private static void ManifestMatches()
    {
        KnowledgePack.Ensure();
        KnowledgePack.KnowledgeManifest? manifest = KnowledgePack.Manifest();
        Check.True(manifest != null, "知识包缺少 .manifest.json");
        if (manifest == null) return;

        Check.Equal(KnowledgePack.VersionText, manifest.Version, "manifest 版本与 .version 不一致");
        Check.Equal(StepRegistry.Default.Units.Count, manifest.UnitCount, "manifest 单元数不对");
        Check.Equal(KnowledgePack.SkillCatalog.Length, manifest.SkillCount, "manifest 技能数不对");
        Check.Equal(KnowledgePack.Cards.Count, manifest.CardCount, "manifest 卡片数不对");
        int docs = 1 + KnowledgePack.SkillCatalog.Length + KnowledgePack.FieldCatalog.Length +
                   1 + 1 + LTools.Features.Script.LtApiSurface.Domains.Count;
        Check.Equal(docs, manifest.Files.Count,
            "manifest 文件数应 = rules / 技能 / 字段 / api 索引 / 卡片 / 域页");

        foreach (var pair in manifest.Files)
        {
            string path = Path.Combine(KnowledgePack.Dir, pair.Key.Replace('/', Path.DirectorySeparatorChar));
            Check.True(File.Exists(path), $"manifest 列出的文件不存在：{pair.Key}");
            if (!File.Exists(path)) continue;
            string hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
            Check.Equal(pair.Value, hash, $"manifest 哈希不一致：{pair.Key}");
        }
    }

    /// <summary>12 个任务族都能命中路线，且每条 <c>read.page</c> 真实存在、带 when。</summary>
    private static void GuideRoutesResolve()
    {
        var pages = new HashSet<string>(StringComparer.Ordinal);
        foreach (string task in RouteTasks)
        {
            Dictionary<string, object?> guide = AiToolHandlers.Guide(task, true);
            Check.True(guide["routes"] is List<Dictionary<string, object?>> { Count: > 0 },
                $"任务「{task}」应命中路线");
            if (guide["routes"] is not List<Dictionary<string, object?>> routes) continue;
            foreach (Dictionary<string, object?> route in routes)
            {
                var read = (Dictionary<string, object?>)route["read"]!;
                string page = (string)read["page"]!;
                Check.True(KnowledgePack.KnowledgeRefExists(page), $"路线页不存在：{page}");
                Check.True(((string)read["when"]!).Length > 0, $"路线页 {page} 缺 when");
                pages.Add(page);
            }
        }

        Check.Equal(KnowledgePack.SkillCatalog.Length, pages.Count,
            $"12 个任务族应各指向一篇技能页（实际 {pages.Count}）");
        foreach (var skill in KnowledgePack.SkillCatalog)
            Check.True(pages.Contains("skills/" + skill.Name), $"技能「{skill.Name}」不在任何 guide 路线里");
        Check.Note("路线页：" + string.Join(" / ", pages.OrderBy(page => page, StringComparer.Ordinal)));
    }

    /// <summary>
    /// 无孤儿页：每个知识页都要有一个入口——<c>guide.read</c>、卡片 <c>refs</c>、回执挂载，
    /// 或 <c>api</c> 索引列出的域。新页不接入口就会红。
    /// </summary>
    private static void NoOrphanPages()
    {
        KnowledgePack.Ensure();
        KnowledgePack.KnowledgeManifest? manifest = KnowledgePack.Manifest();
        Check.True(manifest != null, "知识包缺少 .manifest.json");
        if (manifest == null) return;

        var entries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (string task in RouteTasks)
        {
            if (AiToolHandlers.Guide(task, true)["routes"] is not List<Dictionary<string, object?>> routes) continue;
            foreach (Dictionary<string, object?> route in routes)
                entries.TryAdd((string)((Dictionary<string, object?>)route["read"]!)["page"]!, "guide.read");
        }

        foreach (var pair in KnowledgePack.Cards)
            foreach (string reference in pair.Value.KnowledgeRefs)
                entries.TryAdd(reference, $"卡片 {pair.Key}");

        foreach (RuleAttachments.Mount mount in RuleAttachments.All)
            entries.TryAdd(mount.Page, "回执挂载");

        // api 是入口页本身：按 ## 域分发域页。
        entries.TryAdd("api", "入口页");
        foreach (KnowledgePack.KnowledgeSection section in KnowledgePack.SectionsOf(KnowledgePack.Read("api")))
            entries.TryAdd("api/" + section.Id, "api 索引");

        int pages = 0;
        foreach (string file in manifest.Files.Keys)
        {
            if (!file.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) continue;
            pages++;
            string page = file[..^3];
            Check.True(entries.ContainsKey(page),
                $"知识页「{page}」没有入口：guide.read / 卡片 refs / 回执挂载 / api 索引都没有它");
        }

        Check.Note($"入口覆盖 {pages} 页 / {manifest.Files.Count} 文件");
    }

    /// <summary>
    /// 规则挂载：每条「工具 → 页 + 小节」都要能解析成真实小节，切片只有一条、不超 400 字符；
    /// <c>ServerInstructions</c> 与 <c>boundary</c> 同源。
    /// </summary>
    private static void MountsResolve()
    {
        foreach ((string tool, RuleAttachments.Mount mount, bool stateUnknown) in RuleAttachments.Entries)
        {
            string where = $"{mount.Page}#{mount.Section}（{mount.Id}）";
            Check.True(KnowledgePack.KnowledgeRefExists(mount.Page), $"挂载页不存在：{where}");
            List<string> sections = KnowledgePack.SectionsOf(KnowledgePack.Read(mount.Page))
                .Select(section => section.Id).ToList();
            Check.True(sections.Contains(mount.Section), $"挂载小节不存在：{where}");
            Check.True(RuleAttachments.Of(tool, stateUnknown) is { } found && found.Id == mount.Id,
                $"{tool}{(stateUnknown ? "(stateUnknown)" : "")} 应挂 {mount.Id}");

            List<Dictionary<string, object?>> slice = RuleAttachments.Slice(tool, stateUnknown);
            Check.Equal(1, slice.Count, $"挂载「{mount.Id}」应回一条");
            if (slice.Count != 1) continue;
            Check.Equal(mount.Id, (string?)slice[0]["id"], $"挂载 id 应为 {mount.Id}");
            int chars = ((string)slice[0]["text"]!).Length;
            Check.True(chars <= RuleAttachments.RuleChars,
                $"挂载「{mount.Id}」超过 {RuleAttachments.RuleChars} 字符（{chars}）");
            Check.Note($"挂载 {mount.Id} {chars}/400 → {where}");
        }

        Check.True(RuleAttachments.HasBranch("ltools_staging_run"), "run 应有 stateUnknown 分支");
        Check.Equal("stateUnknown", RuleAttachments.Of("ltools_staging_run", stateUnknown: true)?.Id,
            "stateUnknown 改挂 boundary 的第 3 句（挂载 id 仍是 stateUnknown）");

        string instructions = RuleAttachments.ServerInstructions();
        Check.True(instructions.Length <= RuleAttachments.ServerInstructionChars,
            $"ServerInstructions 超过 {RuleAttachments.ServerInstructionChars} 字符（{instructions.Length}）");
        Check.Contains(instructions, RuleAttachments.Slice("ltools_staging_save")[0]["text"] as string ?? "",
            "ServerInstructions 应复用 rules#boundary 切片");
        Check.Contains(instructions, "脚本动作", "ServerInstructions 首读应出现脚本动作");
        Check.Contains(instructions, "组合动作", "ServerInstructions 首读应出现组合动作");
        Check.Contains(instructions, "默认脚本", "ServerInstructions 首读应说明默认脚本");
        Check.Note($"ServerInstructions {instructions.Length}/300");
    }

    /// <summary>
    /// 页首读法行：技能页第 2 或第 3 行写「读法：整篇 ≤…」；字段页第 2 行写「只读被指向的那一节」。
    /// 两行都在正文之前，模型读第一屏就知道该整篇读还是按节读。
    /// </summary>
    private static void PageHeaders()
    {
        foreach (var skill in KnowledgePack.SkillCatalog)
        {
            string[] lines = KnowledgePack.Read("skills/" + skill.Name).Replace("\r\n", "\n").Split('\n');
            bool readable = lines.Length >= 3 &&
                            (lines[1].Contains("读法：整篇 ≤", StringComparison.Ordinal) ||
                             lines[2].Contains("读法：整篇 ≤", StringComparison.Ordinal));
            Check.True(readable, $"技能「{skill.Name}」第 2 或第 3 行应是读法句");
        }

        foreach (var field in KnowledgePack.FieldCatalog)
        {
            string[] lines = KnowledgePack.Read("fields/" + field.Name).Replace("\r\n", "\n").Split('\n');
            Check.True(lines.Length >= 2 &&
                       Regex.IsMatch(lines[1], "只读被指向的(?:那)?一节"),
                $"字段页「{field.Name}」第 2 行应是「只读被指向（那）一节」");
        }
    }

    /// <summary>FieldCatalog 与运行时 fields/ 目录一一对应。</summary>
    private static void FieldCatalogMatches()
    {
        KnowledgePack.Ensure();
        var files = Directory.Exists(KnowledgePack.FieldsDir)
            ? Directory.EnumerateFiles(KnowledgePack.FieldsDir, "*.md")
                .Select(Path.GetFileNameWithoutExtension)
                .Where(name => name != null)
                .Select(name => name!)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToList()
            : new List<string>();
        var catalog = KnowledgePack.FieldCatalog.Select(item => item.Name)
            .OrderBy(name => name, StringComparer.Ordinal).ToList();

        Check.Equal(string.Join(",", catalog), string.Join(",", files),
            "fields/ 目录与 FieldCatalog 必须一一对应");
    }

    /// <summary>每篇字段文档：首行检索别名、≤200 行、被至少一张卡片引用；目录固定 9 篇。</summary>
    private static void FieldDocsQuality()
    {
        Check.Equal(9, KnowledgePack.FieldCatalog.Length, "字段文档应收敛到 9 篇");

        var referenced = KnowledgePack.Cards.Values
            .SelectMany(card => card.KnowledgeRefs)
            .Where(reference => reference.StartsWith("fields/", StringComparison.OrdinalIgnoreCase))
            .Select(reference => reference["fields/".Length..])
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var field in KnowledgePack.FieldCatalog)
        {
            string content = KnowledgePack.Read("fields/" + field.Name);
            string[] lines = content.Replace("\r\n", "\n").Split('\n');
            Check.True(lines.Length <= 200, $"字段文档「{field.Name}」超过 200 行（{lines.Length}）");
            Check.True(lines.Length > 0 && lines[0].Contains("检索别名", StringComparison.Ordinal),
                $"字段文档「{field.Name}」首行应写检索别名");
            Check.True(referenced.Contains(field.Name),
                $"字段文档「{field.Name}」没有被任何卡片 refs 引用");
        }
    }

    /// <summary>技能页：固定 12 篇；≤120 行；有 ## 小节与「离开」。</summary>
    private static void SkillCardShape()
    {
        Check.Equal(12, KnowledgePack.SkillCatalog.Length, "技能应固定 12 篇");

        foreach (var skill in KnowledgePack.SkillCatalog)
        {
            string content = KnowledgePack.Read("skills/" + skill.Name);
            string[] lines = content.Replace("\r\n", "\n").Split('\n');
            Check.True(lines.Length <= 120, $"技能「{skill.Name}」超过 120 行（{lines.Length}）");
            Check.True(content.Contains("## ", StringComparison.Ordinal),
                $"技能「{skill.Name}」没有任何小节");
            Check.True(content.Contains("## 离开", StringComparison.Ordinal),
                $"技能「{skill.Name}」缺少「离开」小节");
        }
    }

    /// <summary>超过 1,200 字符的页必须有 <c>##</c> 小节，否则 <c>knowledge(section)</c> 用不了，只能整页读。</summary>
    private static void LongPagesHaveSections()
    {
        KnowledgePack.Ensure();
        KnowledgePack.KnowledgeManifest? manifest = KnowledgePack.Manifest();
        Check.True(manifest != null, "知识包缺少 .manifest.json");
        if (manifest == null) return;

        foreach (string name in manifest.Files.Keys.Where(name => name.EndsWith(".md", StringComparison.OrdinalIgnoreCase)))
        {
            string content = KnowledgePack.Read(name[..^3]);
            int chars = CheckedOutChars(content);
            if (chars <= 1200) continue;
            Check.True(KnowledgePack.SectionsOf(content).Count > 0,
                $"「{name}」{chars} 字符却没有 ## 小节");
        }
    }

    /// <summary>未知页只回最近的名字（最多三个），并指回 guide；不保留旧页别名。</summary>
    private static void UnknownDocCandidates()
    {
        foreach (string retired in new[] { "format-full", "script", "skills/author-action", "fields/script-api" })
        {
            bool failed = false;
            try { AiToolHandlers.Knowledge(retired, null, null, false); }
            catch (AiToolException ex)
            {
                failed = true;
                Check.Equal("unknown_doc", ex.Code, $"旧页「{retired}」应报 unknown_doc");
                Check.Contains(ex.Message, "最近", $"旧页「{retired}」应给最近的名字");
                Check.Contains(ex.Message, "路线用 guide", $"旧页「{retired}」应指回 guide");

                const string marker = "最近：";
                int start = ex.Message.IndexOf(marker, StringComparison.Ordinal);
                string tail = start < 0 ? "" : ex.Message[(start + marker.Length)..];
                int end = tail.IndexOf('。');
                if (end >= 0) tail = tail[..end];
                string[] candidates = tail.Split(" / ", StringSplitOptions.RemoveEmptyEntries);
                Check.True(candidates.Length is >= 2 and <= 3,
                    $"旧页「{retired}」应回 2–3 个候选（实际：{tail}）");
                foreach (string candidate in candidates)
                    Check.True(KnowledgePack.KnowledgeRefExists(candidate),
                        $"旧页「{retired}」的候选「{candidate}」不是真实知识页");
            }

            Check.True(failed, $"旧页「{retired}」不应还能读到");
        }
    }

    private static void GuideAndSkillsReadable()
    {
        Dictionary<string, object?> guide = AiToolHandlers.Guide("网页", true);
        Check.True(guide.ContainsKey("routes") && ((System.Collections.IList)guide["routes"]!).Count > 0,
            "guide 应给路线");
        Check.True(guide.ContainsKey("ruleIds") && ((System.Collections.IList)guide["ruleIds"]!).Count == 4,
            "guide 给 4 个规则 id（boundary / shape / ask / stop）");
        Check.True(((System.Collections.IList)guide["ruleIds"]!).Contains("shape"), "guide.ruleIds 应含 shape");

        foreach (var skill in KnowledgePack.SkillCatalog)
        {
            Dictionary<string, object?> payload = AiToolHandlers.Knowledge("skills/" + skill.Name, null, null, false);
            Check.True(payload["content"] is string content && content.Length > 200,
                $"技能「{skill.Name}」内容太短");
        }

        bool unknown = false;
        try { AiToolHandlers.Knowledge("skills/no-such-skill", null, null, false); }
        catch (AiToolException ex)
        {
            unknown = true;
            Check.Equal("unknown_doc", ex.Code, "未知技能的错误码");
        }

        Check.True(unknown, "未知技能应报错");

        foreach (var field in KnowledgePack.FieldCatalog)
        {
            string content = KnowledgePack.Read("fields/" + field.Name);
            Check.True(content.Length > 100, $"字段文档「{field.Name}」太短");
        }
    }

    private static void ToolSurfaceHasWritingTools()
    {
        var names = typeof(AiTools).GetMethods()
            .Select(method => method.GetCustomAttribute<McpServerToolAttribute>()?.Name)
            .Where(name => !string.IsNullOrEmpty(name))
            .Select(name => name!)
            .ToList();

        foreach (string name in new[]
                 {
                     "ltools_guide", "ltools_knowledge", "ltools_units",
                     "ltools_staging_read", "ltools_staging_edit", "ltools_staging_history", "ltools_staging_restore",
                     "ltools_staging_diff", "ltools_staging_export", "ltools_staging_adoption_preview",
                     "ltools_staging_adopt", "ltools_staging_delete",
                     "ltools_apps_search", "ltools_config_get", "ltools_config_patch",
                 })
            Check.True(names.Contains(name), $"缺少写作 / 采纳 / 配置工具：{name}");

        Check.False(names.Contains("ltools_staging_promote"), "旧名 promote 不该出现：工具名是 staging_adopt");
    }

    /// <summary>
    /// 工具面守卫：正式动作内容没有直接文本 / JSON 写入口（但可以经 ltools_actions_run 正式执行）；
    /// 采纳经 <c>staging_adopt</c>（或用户点）走同一份校验与来源哈希。
    /// </summary>
    private static void ToolSurface()
    {
        var names = typeof(AiTools).GetMethods()
            .Select(m => m.GetCustomAttribute<McpServerToolAttribute>()?.Name)
            .Where(n => !string.IsNullOrEmpty(n))
            .Select(n => n!)
            .ToList();

        Check.True(names.Count > 0, "工具面应该是空的？");
        Check.True(names.All(n => n.StartsWith("ltools_", StringComparison.Ordinal)), "工具名都以 ltools_ 开头");
        Check.Equal(names.Count, names.Distinct().Count(), "工具名不能重复");

        foreach (string banned in new[]
                 {
                     "ltools_actions_write", "ltools_actions_update", "ltools_actions_delete",
                     "ltools_subactions_write", "ltools_subactions_delete",
                     "ltools_staging_write_file", "ltools_staging_read_file", "ltools_staging_delete_file",
                     "ltools_staging_reset",
                 })
            Check.True(!names.Contains(banned), $"工具面不该有直接改正式动作内容的写工具 {banned}");

        Check.True(names.Contains("ltools_config_get") && names.Contains("ltools_config_patch"),
            "八个设置域经 config_get / config_patch 读写");
        Check.True(names.Contains("ltools_staging_adopt"), "采纳经 staging_adopt（需先 save；同 DraftPromoter / SubActionAdoption）");
        Check.True(names.Contains("ltools_staging_delete"), "删草稿经 staging_delete（任意草稿，受引用守卫）");
        foreach (string runTool in new[]
                 {
                     "ltools_actions_run", "ltools_runs_list", "ltools_run_get",
                     "ltools_runs_history", "ltools_audit_query",
                 })
            Check.True(names.Contains(runTool), $"正式执行 / 运行历史 / 审计查询工具应存在：{runTool}");

        static string Desc(MemberInfo member) =>
            member.GetCustomAttribute<DescriptionAttribute>()?.Description ?? "";
        string adoptDesc = Desc(typeof(AiTools).GetMethod(nameof(AiTools.StagingAdopt))!);
        Check.Contains(adoptDesc, "mode", "staging_adopt 描述应写 mode");
        Check.Contains(adoptDesc, "staging_save", "staging_adopt 描述应写保存前置");
        Check.Contains(adoptDesc, "groupId", "staging_adopt 描述应写 groupId 落位");
        string patchDesc = Desc(typeof(AiTools).GetMethod(nameof(AiTools.ConfigPatch))!);
        Check.Contains(patchDesc, "add", "config_patch 描述应写 JSON Patch 风格 ops");
        Check.Contains(patchDesc, "issues", "config_patch 描述应写校验失败回 issues[]");
        string deleteDesc = Desc(typeof(AiTools).GetMethod(nameof(AiTools.StagingDelete))!);
        Check.Contains(deleteDesc, "任意草稿", "staging_delete 描述应写可删任意草稿");
        Check.Contains(deleteDesc, "referencing", "staging_delete 描述应写引用守卫");
        string previewDesc = Desc(typeof(AiTools).GetMethod(nameof(AiTools.StagingAdoptionPreview))!);
        Check.Contains(previewDesc, "只读预检", "adoption_preview 描述应是只读预检");
        Check.Contains(previewDesc, "staging_adopt", "adoption_preview 描述应指向 staging_adopt");

        // 知识正文不再写旧边界（「采纳只能用户点」「只写暂存区」），并写出新采纳入口。
        string rulesPage = KnowledgePack.Read("rules");
        string configPage = KnowledgePack.Read("skills/config");
        string editPage = KnowledgePack.Read("skills/edit");
        foreach ((string page, string name) in new[] { (rulesPage, "rules"), (configPage, "skills/config"), (editPage, "skills/edit") })
        {
            Check.False(page.Contains("采纳只能由用户", StringComparison.Ordinal), $"{name} 不应再写「采纳只能由用户」");
            Check.False(page.Contains("只写暂存区", StringComparison.Ordinal), $"{name} 不应再写「只写暂存区」");
        }
        Check.Contains(rulesPage, "staging_adopt", "rules#boundary 应写采纳工具 staging_adopt");
        Check.Contains(configPage, "staging_adopt", "skills/config 应写采纳工具与前置");
        Check.Contains(editPage, "staging_adopt", "skills/edit 应写保存后可采纳");

        // docs/ai.md 文档守卫：仓库内存在才检查（测试输出目录不在仓库时跳过）。
        string? dir = AppContext.BaseDirectory;
        for (int depth = 0; depth < 8 && !string.IsNullOrEmpty(dir); depth++)
        {
            string candidate = Path.Combine(dir, "docs", "ai.md");
            if (File.Exists(candidate))
            {
                string docs = File.ReadAllText(candidate);
                Check.False(docs.Contains("采纳只能由用户", StringComparison.Ordinal),
                    "docs/ai.md 不应再写「采纳只能由用户」");
                Check.False(docs.Contains("只写暂存区", StringComparison.Ordinal),
                    "docs/ai.md 不应再写「只写暂存区」");
                Check.Contains(docs, "ltools_config_patch", "docs/ai.md 应写配置补丁工具");
                Check.Contains(docs, "ltools_staging_adopt", "docs/ai.md 应写采纳工具");
                break;
            }
            dir = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar));
        }

        Check.True(names.Contains("ltools_browser_inspect"), "浏览器只读工具应暴露给 agent（写 browser 步骤前先看页面）");
        Check.True(names.Contains("ltools_browser_open"), "浏览器导航应暴露给 agent（探索时不必建临时动作）");
        Check.True(names.Contains("ltools_browser_tabs"), "浏览器标签页应暴露给 agent（探索时不必建临时动作）");
        foreach (string name in new[]
                 {
                     "ltools_windows_list", "ltools_process_list", "ltools_probe", "ltools_http",
                 })
            Check.True(names.Contains(name), $"{name} 应暴露给 agent（探索 / 取参数）");

        Check.True(!names.Contains("ltools_subactions_check"),
            "子动作写入工具已移除，单独校验一份写不进去的定义没有可执行产出");
    }

    /// <summary>
    /// 知识页都要能通过 <c>ltools_knowledge</c> 读到：agent 只认工具回执，
    /// 文件在磁盘上但工具读不出来等于没有。顺带确认 ui / browser 的唯一手册没漏关键纪律。
    /// </summary>
    private static void DocsRead()
    {
        foreach (string name in new[] { "rules", "api" })
        {
            Dictionary<string, object?> payload = AiToolHandlers.Knowledge(name, null, null, false);
            Check.Equal(name, (string?)payload["name"], $"knowledge({name}) 返回的名字");
            string content = FullContent(name, payload);
            Check.True(content.Length > 200, $"knowledge({name}) 的内容太短：知识包没生成？");
        }

        // 工具名单只有 tools/list 一处：旧 tools 页已退役，读到它就是第二套真相复活了。
        bool toolsGone = false;
        try { AiToolHandlers.Knowledge("tools", null, null, false); }
        catch (AiToolException ex) { toolsGone = ex.Code == "unknown_doc"; }
        Check.True(toolsGone, "knowledge(tools) 应报 unknown_doc：工具名单只在 tools/list");

        // ui / browser 的唯一手册：缺了 agent 只能臆造控件与定位器。
        string ui = FullContent("skills/ui");
        Check.True(ui.Contains("ui.xaml", StringComparison.OrdinalIgnoreCase), "skills/ui 应说明 ui.xaml");
        Check.True(ui.Contains("StackPanel", StringComparison.OrdinalIgnoreCase), "skills/ui 应列出可用控件（至少 StackPanel）");
        string browser = FullContent("skills/browser");
        Check.True(browser.Contains("定位器"), "skills/browser 应说明定位器");
        Check.True(browser.Contains("allowedHosts"), "skills/browser 应说明站点白名单");
        Check.True(browser.Contains("没有干跑"), "skills/browser 应说明真实执行纪律");
        Check.True(browser.Contains("pick 操作"), "skills/browser 应标注拾取器需要人操作");
        Check.True(browser.Contains("label=") && browser.Contains("placeholder="),
            "skills/browser 应说明 label= 与 placeholder= 表单定位");
        Check.True(browser.Contains("name~="), "skills/browser 应说明 role name~= 包含匹配");
        Check.True(browser.Contains("candidates") && browser.Contains("hiddenMatches"),
            "skills/browser 应说明探针多候选与 0 命中诊断");
        Check.True(browser.Contains("lastReason"), "skills/browser 应说明等待超时的 lastReason");
        string script = FullContent("skills/script");
        Check.True(script.Contains("lt.Actions") && script.Contains("Main"),
            "skills/script 应说明 Main 与 lt.Actions");

        Check.True(KnowledgePack.KnowledgeRefExists("skills/script"), "skills/script 应能作为知识引用");
        Check.True(KnowledgePack.KnowledgeRefExists("fields/failures"), "fields/failures 应能作为知识引用");
        Check.True(KnowledgePack.Read("fields/failures").Contains("retryOn"), "fields/failures 应说明 retryOn");
    }

    /// <summary>整页内容：整页回执直接取 content；大纲则逐节读完再拼起来。</summary>
    private static string FullContent(string name, Dictionary<string, object?>? payload = null)
    {
        payload ??= AiToolHandlers.Knowledge(name, null, null, false);
        if (payload.TryGetValue("content", out object? value) && value is string content) return content;

        Check.True(payload["sections"] is List<Dictionary<string, object?>> { Count: > 0 },
            $"knowledge({name}) 既没有 content 也没有小节清单");
        if (payload["sections"] is not List<Dictionary<string, object?>> sections) return "";

        return string.Join("\n", sections.Select(section =>
            (string)AiToolHandlers.Knowledge(name, null, (string)section["id"]!, false)["content"]!));
    }

    /// <summary>按小节取：默认清单、单节、未知小节列可用、例外页仍整页、name / query 互斥。</summary>
    private static void DocsSections()
    {
        KnowledgePack.Ensure();
        var members = LTools.Features.Script.LtApiSurface.Of("window");
        Dictionary<string, object?> outline = AiToolHandlers.Knowledge("api/window", null, null, false);
        Check.Equal("outline", (string?)outline["kind"], "api/window 默认应是小节清单");
        Check.False(outline.ContainsKey("content"), "大纲不该带整页正文");
        Check.True(outline["sections"] is List<Dictionary<string, object?>> list &&
                   list.Count == members.Count,
            "api/window 的小节数应等于成员数");
        if (outline["sections"] is List<Dictionary<string, object?>> sections)
        {
            Check.True(sections.Any(item => (string?)item["id"] == "find"), "小节清单应含 find");
            Check.True(sections.All(item => item["chars"] is int), "每节应带字符数");
        }

        string page = KnowledgePack.Read("api/window");
        Dictionary<string, object?> find = AiToolHandlers.Knowledge("api/window", null, "find", false);
        Check.Equal("find", (string?)find["section"], "section 回显锚点");
        string findText = (string)find["content"]!;
        Check.True(findText.Contains("Find", StringComparison.Ordinal) && findText.Contains("示例："),
            "单节应含签名与示例");
        Check.True(findText.Length < page.Length, "单节应短于整页");

        Dictionary<string, object?> titled = AiToolHandlers.Knowledge("api/window", null, "Find", false);
        Check.Equal(findText, (string?)titled["content"], "锚点大小写不敏感");

        Dictionary<string, object?> authorSection = AiToolHandlers.Knowledge("skills/author", null, "shape", false);
        Check.True(((string)authorSection["content"]!).Contains("## 形态", StringComparison.Ordinal),
            "任务手册也能按小节取");

        bool unknown = false;
        try { AiToolHandlers.Knowledge("api/window", null, "no-such", false); }
        catch (AiToolException ex)
        {
            unknown = true;
            Check.Equal("unknown_section", ex.Code, "未知小节错误码");
            Check.Contains(ex.Message, "find", "未知小节应列出可用锚点");
        }

        Check.True(unknown, "未知小节应报错而不是空内容");

        string errorReceipt = AiToolHandlers.Call("ltools_knowledge", null,
            () => AiToolHandlers.Knowledge("api/window", null, "no-such", false));
        Check.Contains(errorReceipt, "unknown_section", "错误回执应带 unknown_section");
        Check.Contains(errorReceipt, "find", "错误回执应列出可用锚点");
        Check.Note("未知 section 回执：" + errorReceipt);

        bool noSections = false;
        try { AiToolHandlers.Knowledge("fields/json-path", null, "x", false); }
        catch (AiToolException ex)
        {
            noSections = true;
            Check.Contains(ex.Message, "整页", "无小节页应说明整页读");
        }

        Check.True(noSections, "无小节页传 section 应报错");

        // 例外：任务手册仍整页；单卡不再是知识页。
        Check.True(AiToolHandlers.Knowledge("skills/author", null, null, false)["content"] is string authorText &&
                   authorText.Contains("## ", StringComparison.Ordinal), "skills/author 应保持整页");
        bool noUnitPage = false;
        try { AiToolHandlers.Knowledge("units/script.action", null, null, false); }
        catch (AiToolException ex)
        {
            noUnitPage = true;
            Check.Equal("unknown_doc", ex.Code, "单卡不是知识页");
            Check.Contains(ex.Message, "ltools_units", "单卡错误应指向 ltools_units");
        }

        Check.True(noUnitPage, "units/<key> 不应再作为知识页");

        bool both = false;
        try { AiToolHandlers.Knowledge("rules", "retryOn", null, false); }
        catch (AiToolException ex)
        {
            both = true;
            Check.Equal("invalid_inputs", ex.Code, "name 与 query 同时给应报 invalid_inputs");
        }

        Check.True(both, "name / query 必须二选一");

        // 体积实测：单页 / 大纲 / 单节，以及一次脚本任务的知识读取总量。
        string apiIndex = AiToolHandlers.Call("ltools_knowledge", null,
            () => AiToolHandlers.Knowledge("api", null, null, false));
        string outlineText = AiToolHandlers.Call("ltools_knowledge", null,
            () => AiToolHandlers.Knowledge("api/window", null, null, false));
        string sectionText = AiToolHandlers.Call("ltools_knowledge", null,
            () => AiToolHandlers.Knowledge("api/window", null, "find", false));
        string fieldText = AiToolHandlers.Call("ltools_knowledge", null,
            () => AiToolHandlers.Knowledge("fields/http", null, null, false));
        string guideText = AiToolHandlers.Call("ltools_guide", null,
            () => AiToolHandlers.Guide("把剪贴板文字转大写写进文件", true));
        string skillText = AiToolHandlers.Call("ltools_knowledge", null,
            () => AiToolHandlers.Knowledge("skills/script", null, null, false));
        string apiSection = AiToolHandlers.Call("ltools_knowledge", null,
            () => AiToolHandlers.Knowledge("api/clipboard", null, "gettext", false));
        Check.Note($"knowledge(api) {apiIndex.Length}；api/window 大纲 {outlineText.Length} / 单节 find {sectionText.Length}；" +
                   $"fields/http {fieldText.Length}；脚本任务读取合计 {guideText.Length + skillText.Length + apiSection.Length}" +
                   $"（guide {guideText.Length} + skill {skillText.Length} + api 单节 {apiSection.Length}）");
    }

    /// <summary>索引里的 <c>requiresHuman</c> 必须和动作单元声明一致：MCP 据此在开跑前拦住等人步骤。</summary>
    private static void RequiresHumanFlag()
    {
        var expected = StepRegistry.Default.Units
            .ToDictionary(u => u.Spec.Key, u => u.Spec.AnyRequiresHuman, StringComparer.OrdinalIgnoreCase);

        foreach (Dictionary<string, object?> row in Rows(Units(null, null, null)))
        {
            string key = (string)row["key"]!;
            bool human = row.TryGetValue("requiresHuman", out object? flag) && flag is true;
            Check.Equal(expected[key], human, $"单元「{key}」的 requiresHuman 与声明不一致");
        }

        Check.True(expected["browser"], "网页元素拾取器必须标成需要人操作（模块含 pick 操作）");
        Check.True(expected["ui.confirm"], "确认框必须标成需要人操作");
        Check.False(expected["ui.textWindow"], "文本编辑器的模式相关，不能整步标成需要人操作");
    }

    /// <summary>等人判定：声明优先，条件型按字面量 mode / wait；变量模式按「会等」保守处理。</summary>
    private static void HumanStepModes()
    {
        static Step S(string unit, params (string Key, StepArg Value)[] args)
        {
            var step = new Step { Unit = unit };
            foreach (var pair in args) step.In[pair.Key] = pair.Value;
            return step;
        }

        Check.True(HumanSteps.IsHuman(S("browser", ("operation", StepArg.FromText("pick")))),
            "拾取器整步等人");
        Check.False(HumanSteps.IsHuman(S("browser")), "browser 默认 status 不等人");
        Check.True(HumanSteps.IsHuman(S("browser", ("operation", StepArg.FromVar("op")))),
            "browser 的 operation 是变量时按存在等人操作保守处理");
        Check.True(HumanSteps.IsHuman(S("file", ("operation", StepArg.FromText("select")))),
            "file 的 select 操作整步等人");
        Check.False(HumanSteps.IsHuman(S("file", ("operation", StepArg.FromText("read")))),
            "file 的 read 操作不等人");
        Check.True(HumanSteps.IsHuman(S("screen", ("operation", StepArg.FromText("pickPoint")))),
            "取点整步等人");
        Check.True(HumanSteps.IsHuman(S("ui.confirm")), "确认框整步等人");
        Check.True(HumanSteps.IsHuman(S("ui.input")), "输入框整步等人");
        Check.True(HumanSteps.IsHuman(S("ui.select")), "选择整步等人");
        Check.True(HumanSteps.IsHuman(S("ui.selectMany")), "多选整步等人");
        Check.True(HumanSteps.IsHuman(S("ui.form")), "声明式表单整步等人");
        Check.False(HumanSteps.IsHuman(S("ui.toast")), "提示不阻塞");
        Check.False(HumanSteps.IsHuman(S("ui.progress")), "进度窗不阻塞");
        Check.True(HumanSteps.IsHuman(S("keyboard", ("operation", StepArg.FromText("waitKey")))),
            "等按键操作默认一直等用户按键");
        Check.True(HumanSteps.IsHuman(S("ui.textWindow", ("mode", StepArg.FromText("read")))),
            "文本编辑器「读取」会等用户点确定");
        Check.True(HumanSteps.IsHuman(S("ui.textWindow",
                ("mode", StepArg.FromText("show")), ("wait", StepArg.FromBool(true)))),
            "文本编辑器「显示 + 等关闭」会等");
        Check.True(HumanSteps.IsHuman(S("ui.textWindow", ("wait", StepArg.FromBool(true)))),
            "不写 mode 默认「显示」，勾了 wait 也等");
        Check.False(HumanSteps.IsHuman(S("ui.textWindow",
                ("mode", StepArg.FromText("show")), ("wait", StepArg.FromBool(false)))),
            "文本编辑器「显示 + 不等关闭」不阻塞");
        Check.False(HumanSteps.IsHuman(S("ui.textWindow", ("mode", StepArg.FromText("show")))),
            "文本编辑器「显示」默认不阻塞");
        Check.True(HumanSteps.IsHuman(S("ui.textWindow",
                ("mode", StepArg.FromText("show")), ("wait", StepArg.FromVar("等关闭")))),
            "wait 是变量时按会等保守处理");
        Check.False(HumanSteps.IsHuman(S("ui.textWindow", ("mode", StepArg.FromText("close")))),
            "关窗口不等");
        Check.False(HumanSteps.IsHuman(S("ui.textWindow")), "不写 mode 默认「显示」，不阻塞");
        Check.True(HumanSteps.IsHuman(S("ui.textWindow", ("mode", StepArg.FromVar("模式")))),
            "模式是变量时按会等保守处理");
        Check.True(HumanSteps.IsHuman(S("screen", ("operation", StepArg.FromText("capture")),
                ("mode", StepArg.FromText("interactive")))),
            "交互截图会等用户框选");
        Check.True(HumanSteps.IsHuman(S("screen", ("operation", StepArg.FromText("capture")))),
            "不写 mode 默认「交互框选」");
        Check.False(HumanSteps.IsHuman(S("screen", ("operation", StepArg.FromText("capture")),
                ("mode", StepArg.FromText("screen")))),
            "整屏截图不等");
        Check.True(HumanSteps.IsHuman(S("ui.xaml", ("mode", StepArg.FromText("wait")))),
            "用户界面等待关窗");
        Check.True(HumanSteps.IsHuman(S("ui.xaml")), "不写 mode 默认「等待窗口关闭」");
        Check.False(HumanSteps.IsHuman(S("ui.xaml", ("mode", StepArg.FromText("show")))),
            "用户界面显示后继续");
        Check.False(HumanSteps.IsHuman(S("ui.xaml", ("mode", StepArg.FromText("close")))),
            "用户界面只关窗口");
    }

    /// <summary>
    /// 脚本里的调用：门面（<c>lt.Ui.Ask</c> …）与 <c>RunStep</c> 字面量键都算；
    /// 只写通知 / 进度不算；<c>wait</c> 是变量时按可能等人；<c>sourceFile</c> 读文件，读不到不报错。
    /// </summary>
    private static void ScriptHumanCalls()
    {
        static Step Script(string source)
        {
            var step = new Step { Unit = "script.action" };
            step.In["source"] = StepArg.FromText(source);
            return step;
        }

        static bool Human(string source) => HumanSteps.MayWaitForUser(Script(source), null);

        Check.True(Human("lt.Ui.Ask(\"名字\");"), "门面 lt.Ui.Ask 会等人");
        Check.True(Human("lt.Ui.Form(\"[]\");"), "门面 lt.Ui.Form 会等人");
        Check.True(Human("lt.Ui.Confirm(\"继续吗\");"), "门面 lt.Ui.Confirm 会等人");
        Check.True(Human("lt.Ui.SelectMany(\"选项\", new[] { \"a\" });"), "门面 lt.Ui.SelectMany 会等人");
        Check.False(Human("lt.Ui.Notify(\"完成\");"), "门面 lt.Ui.Notify 不等人");
        Check.False(Human("lt.Ui.Notify(\"完成\");\nlt.Ui.Progress(value: 50);"),
            "只写通知与进度不该误报");
        Check.False(Human("// lt.Ui.Ask(\"注释里\");"), "注释里的调用不算");
        Check.False(Human("string text = \"lt.Ui.Ask\";"), "字符串里的文字不算");

        Check.True(Human("lt.Actions.RunStep(\"ui.form\", new { fields = \"[]\" });"),
            "RunStep 字面量键 ui.form 会等人");
        Check.False(Human("lt.Actions.RunStep(\"ui.toast\", new { text = \"ok\" });"),
            "RunStep 字面量键 ui.toast 不等人");
        Check.True(Human("bool wait = true;\nlt.Ui.ShowText(\"内容\", wait: wait);"),
            "ShowText 的 wait 是变量时按可能等人");
        Check.False(Human("lt.Ui.ShowText(\"内容\");"), "ShowText 默认不等关窗");
        Check.False(Human("lt.Screen.Capture();"), "截图门面默认整屏，不等");
        Check.True(Human("lt.Screen.Capture(\"interactive\");"), "截图门面交互框选会等人");
        Check.True(Human("lt.Actions.RunStep(\"ui.textWindow\", new { mode = \"show\", wait = wait });"),
            "RunStep 的 wait 是变量时按可能等人");

        // sourceFile：与 ScriptActionDocument.SourceOf 同一读法；读不到按「不判定」，不抛错。
        string dir = Path.Combine(Path.GetTempPath(), "ltools-human-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "ask.csx"), "lt.Ui.Ask(\"名字\");");
            var fromFile = new Step { Unit = "script.action" };
            fromFile.In["sourceFile"] = StepArg.FromText("ask.csx");
            Check.True(HumanSteps.MayWaitForUser(fromFile, dir), "sourceFile 里的 lt.Ui.Ask 也算");

            var missing = new Step { Unit = "script.action" };
            missing.In["sourceFile"] = StepArg.FromText("missing.csx");
            bool threw = false;
            bool human = true;
            try { human = HumanSteps.MayWaitForUser(missing, dir); }
            catch { threw = true; }

            Check.False(threw, "源码文件读不到不该抛错");
            Check.False(human, "源码文件读不到按不判定处理");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* 留给系统 */ }
        }
    }

    /// <summary>
    /// 写作面端到端：<c>create(shape=script, text, check=true)</c> 与 <c>write</c> 提交脚本，
    /// 回执（顶层与 check）先标出需要人步骤；只写通知 / 进度时不标。needsHuman 只是提示，不影响 runnable。
    /// </summary>
    private static void StagingNeedsHuman()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-human-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        using var staging = DraftStore.UseDirectoryForTests(root);
        var created = new List<string>();
        string stage = "ask";
        try
        {
            const string ask = """
                void Main()
                {
                    lt.Ui.Ask("名字");
                }
                """;
            string askReceipt = AiToolHandlers.Call("ltools_staging_create", null,
                () => AiToolHandlers.StagingCreate("需要人 · 脚本", "e2e", null,
                    shape: "script", text: ask, check: true));
            using (JsonDocument doc = JsonDocument.Parse(askReceipt))
            {
                JsonElement element = doc.RootElement;
                created.Add(element.GetProperty("draftId").GetString()!);
                Check.True(element.TryGetProperty("needsHuman", out JsonElement top) &&
                           top.ValueKind == JsonValueKind.Array && top.GetArrayLength() > 0,
                    "create 回执顶层应带 needsHuman");
                JsonElement check = element.GetProperty("check");
                Check.True(check.TryGetProperty("needsHuman", out JsonElement humans) &&
                           humans.ValueKind == JsonValueKind.Array && humans.GetArrayLength() > 0,
                    "含 lt.Ui.Ask 的脚本：create(check) 回执应带 needsHuman");
                if (check.TryGetProperty("needsHuman", out JsonElement rows) && rows.GetArrayLength() > 0)
                {
                    JsonElement row = rows[0];
                    Check.Equal("script.action", row.GetProperty("unit").GetString(),
                        "needsHuman 应指到脚本动作这一步");
                    Check.Note($"create(check) 回执 {askReceipt.Length} 字符；needsHuman " +
                               $"{row.GetProperty("path").GetString()} · {row.GetProperty("unit").GetString()}");
                }

                Check.True(check.GetProperty("runnable").GetBoolean(), "needsHuman 只是提示，check 仍 runnable");
            }

            stage = "notify";
            const string notify = """
                void Main()
                {
                    lt.Ui.Notify("完成");
                    lt.Ui.Progress(value: 50);
                }
                """;
            string notifyReceipt = AiToolHandlers.Call("ltools_staging_create", null,
                () => AiToolHandlers.StagingCreate("不需要人 · 脚本", "e2e", null,
                    shape: "script", text: notify, check: true));
            using (JsonDocument doc = JsonDocument.Parse(notifyReceipt))
            {
                JsonElement element = doc.RootElement;
                created.Add(element.GetProperty("draftId").GetString()!);
                Check.False(element.TryGetProperty("needsHuman", out _),
                    "只写通知 / 进度的 create 回执不该带 needsHuman");
                JsonElement check = element.GetProperty("check");
                Check.False(check.TryGetProperty("needsHuman", out _),
                    "只写通知 / 进度的脚本不该带 needsHuman");
                Check.Note($"只通知 / 进度的 create(check) 回执 {notifyReceipt.Length} 字符");
            }

            stage = "write";
            Dictionary<string, object?> empty = AiToolHandlers.StagingCreate("需要人 · 写入", "e2e", null,
                shape: "script");
            string writeId = (string)empty["draftId"]!;
            created.Add(writeId);
            string writeReceipt = AiToolHandlers.Call("ltools_staging_write", writeId,
                () => AiToolHandlers.StagingWrite(writeId, ask, (string)empty["revision"]!));
            using (JsonDocument doc = JsonDocument.Parse(writeReceipt))
            {
                JsonElement element = doc.RootElement;
                Check.True(element.TryGetProperty("needsHuman", out JsonElement rows) &&
                           rows.ValueKind == JsonValueKind.Array && rows.GetArrayLength() > 0,
                    "staging_write 回执应带 needsHuman");
                Check.Note($"含 lt.Ui.Ask 的 staging_write 回执 {writeReceipt.Length} 字符");
            }
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"需要人回执用例在「{stage}」失败：{ex.Message}", ex);
        }
        finally
        {
            foreach (string id in created)
            {
                try { DraftStore.Delete(id, force: true); }
                catch { /* 清理失败不影响断言 */ }
            }

            try { Directory.Delete(root, recursive: true); } catch { /* 留给系统 */ }
        }
    }

    private static void TypeTags()
    {
        List<Dictionary<string, object?>> rows = Rows(Units(null, null, null));
        Check.True(rows.Count >= 63, $"索引应列出全部动作单元（实际 {rows.Count}）");

        foreach (Dictionary<string, object?> row in rows)
        {
            string where = "单元「" + row["key"] + "」";
            Check.False(row.ContainsKey("inputs") || row.ContainsKey("outputs"),
                $"{where}：in / out 已经是类型与数量，不该再返回裸计数");
            Check.False(row.ContainsKey("description") || row.ContainsKey("pitfalls") || row.ContainsKey("required"),
                $"{where}：默认索引只留 key / summary / in / out，长文与必填用 units(key)");
            Check.True(row.ContainsKey("summary") && row["summary"] is string, $"{where}：缺少 summary");

            foreach (string name in Names(row, "in").Concat(Names(row, "out")))
                Check.True(TypeNames.Contains(name), $"{where}：类型名「{name}」不在 {string.Join(" / ", TypeNames)} 里");

            Check.Equal(Names(row, "in").Distinct().Count(), Names(row, "in").Count,
                $"{where}：in 里有重复类型（去重后兼作参数个数）");
        }
    }

    private static void TypesMatchDeclarations()
    {
        var expected = new Dictionary<string, (string In, string Out)>(StringComparer.OrdinalIgnoreCase);
        foreach (IStepUnit unit in StepRegistry.Default.Units)
        {
            expected[unit.Spec.Key] =
                (string.Join(",", Types(unit.Spec.Inputs.Select(i => i.Type))),
                 string.Join(",", Types(unit.Spec.Outputs.Select(o => o.Type))));
        }

        foreach (Dictionary<string, object?> row in Rows(Units(null, null, null)))
        {
            string key = (string)row["key"]!;
            if (!expected.TryGetValue(key, out var want))
            {
                Check.True(false, $"索引里的「{key}」不在注册表里");
                continue;
            }

            Check.Equal(want.In, string.Join(",", Names(row, "in")), $"单元「{key}」的 in 与声明不一致");
            Check.Equal(want.Out, string.Join(",", Names(row, "out")), $"单元「{key}」的 out 与声明不一致");
        }
    }

    private static void FilterByType()
    {
        Dictionary<string, object?> all = Units(null, null, null);
        var allKeys = Keys(all);

        foreach (string type in TypeNames)
        {
            var produced = Rows(Units(null, type, null));
            var expectedProduced = allKeys
                .Where(key => RowOf(all, key) is { } row && Names(row, "out").Contains(type))
                .OrderBy(key => key, StringComparer.OrdinalIgnoreCase)
                .ToList();

            Check.Equal(string.Join(",", expectedProduced),
                string.Join(",", produced.Select(r => (string)r["key"]!)
                    .OrderBy(key => key, StringComparer.OrdinalIgnoreCase)),
                $"produces:\"{type}\" 与「输出里有 {type}」不一致");

            var consumed = Rows(Units(null, null, type));
            Check.True(consumed.All(r => Names(r, "in").Contains(type)),
                $"consumes:\"{type}\" 返回了不消费 {type} 的单元");

            // any 只代表「声明没限定类型」，不该混进具体类型的命中里。
            if (type != "any")
                Check.True(consumed.All(r => !Names(r, "in").Contains("any") || Names(r, "in").Contains(type)),
                    $"consumes:\"{type}\" 混进了只写 any 的单元");
        }

        Check.True(Rows(Units(null, "list", null)).Count > 0, "应该有产列表的单元（产列表 / 消费列表都查得到）");
        Check.True(Rows(Units(null, null, "number")).Count > 0, "应该有吃数字参数的单元");
    }

    /// <summary>
    /// 草稿卫生：同名未保存草稿只提示 <c>existingDraftId</c>；<c>staging_list</c> 默认只列 agent 的；
    /// <c>staging_delete</c> 可删任意草稿（含用户草稿 / 已保存 / 已采纳），被其他草稿引用的子动作草稿拒删。
    /// </summary>
    private static void DraftHygiene()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-drafts-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        using var staging = DraftStore.UseDirectoryForTests(root);
        var ids = new List<string>();
        try
        {
            const string text = """
                [action] name="卫生"
                [steps]
                ui.toast text="x"
                """;
            Dictionary<string, object?> first = AiToolHandlers.StagingCreate("卫生", null, null,
                text: text, check: true);
            string firstId = (string)first["draftId"]!;
            ids.Add(firstId);
            Check.False(first.ContainsKey("existingDraftId"), "第一份不该有同名提示");

            // 同名只提示、不阻止：第二份照样建出来。
            Dictionary<string, object?> second = AiToolHandlers.StagingCreate("卫生", null, null,
                text: text, check: true);
            string secondId = (string)second["draftId"]!;
            ids.Add(secondId);
            Check.True(secondId != firstId, "同名创建应仍建出新草稿");
            Check.Equal(firstId, (string?)second["existingDraftId"], "同名未保存草稿应回 existingDraftId");
            var next = (Dictionary<string, object?>)second["next"]!;
            Check.Equal("ltools_staging_write", (string)next["tool"]!, "同名提示的 next 应是 write");

            // 用户草稿不进默认列表，也不许 agent 删。
            DraftMeta user = DraftStore.Create("用户的草稿", origin: "user");
            ids.Add(user.Id);
            Dictionary<string, object?> mine = AiToolHandlers.StagingList();
            Check.Equal("mcp", (string)mine["scope"]!, "staging_list 默认 scope=mcp");
            Check.True(mine["drafts"] is List<Dictionary<string, object?>> list &&
                       list.All(row => (string)row["origin"]! == "mcp"), "默认列表只含 agent 的草稿");
            Dictionary<string, object?> all = AiToolHandlers.StagingList(null, "all");
            Check.True(all["drafts"] is List<Dictionary<string, object?>> every &&
                       every.Any(row => (string)row["id"]! == user.Id), "origin=all 才列出用户草稿");
            Check.True((bool)AiToolHandlers.StagingDelete(user.Id)["deleted"]!, "任意草稿：用户草稿也能删");
            ids.Remove(user.Id);

            // 保存过的也能删（P3 放宽）；没保存的照常可删。
            Dictionary<string, object?> check = AiToolHandlers.StagingCheck(firstId);
            AiToolHandlers.StagingSave(firstId, (string)check["revision"]!);
            Check.True((bool)AiToolHandlers.StagingDelete(firstId)["deleted"]!, "任意草稿：已保存草稿也能删");
            ids.Remove(firstId);
            Check.True((bool)AiToolHandlers.StagingDelete(secondId)["deleted"]!, "未保存的 agent 草稿可以删");
            ids.Remove(secondId);

            // 可选 CAS：expectedRevision 旧了回 version_conflict，草稿还在。
            string third = (string)AiToolHandlers.StagingCreate("CAS 草稿", null, null,
                text: text)["draftId"]!;
            ids.Add(third);
            string thirdRevision = DraftStore.Read(third).Revision!;
            Check.Equal("version_conflict",
                CodeOf(() => AiToolHandlers.StagingDelete(third, "deadbeefdeadbeefdeadbeefdeadbeef")),
                "staging_delete 带旧 expectedRevision 回 version_conflict");
            Check.True(DraftStore.Find(third) != null, "CAS 失败时草稿还在");
            Check.True((bool)AiToolHandlers.StagingDelete(third, thirdRevision)["deleted"]!,
                "staging_delete 带正确 expectedRevision 可删");
            ids.Remove(third);
        }
        finally
        {
            foreach (string id in ids)
            {
                try { DraftStore.Delete(id); } catch { /* 已删或残留 */ }
            }
            try { Directory.Delete(root, recursive: true); } catch { /* 留给系统 */ }
        }

        static string CodeOf(Action action)
        {
            try { action(); }
            catch (AiToolException ex) { return ex.Code; }
            return "";
        }
    }

    /// <summary>
    /// 用户说「常驻动作」/「把动作设成常驻运行」：guide 必须命中配置路线（skills/config），
    /// 技能目录带关键词，知识页写清「常驻动作」= 动作设置里的「常驻运行」（resident=true），不是另一类动作。
    /// </summary>
    private static void ResidentActionGuidance()
    {
        foreach (string task in new[] { "常驻动作", "把动作设成常驻运行" })
        {
            Dictionary<string, object?> guide = AiToolHandlers.Guide(task, true);
            Check.True(guide["routes"] is List<Dictionary<string, object?>> { Count: > 0 },
                $"guide(\"{task}\") 应命中路线");
            if (guide["routes"] is not List<Dictionary<string, object?>> routes) continue;
            Check.True(routes.Any(route =>
                    ((Dictionary<string, object?>)route["read"]!)["page"] as string == "skills/config"),
                $"guide(\"{task}\") 应指向 skills/config");
            string receipt = AiToolHandlers.Call("ltools_guide", null, () => AiToolHandlers.Guide(task, true));
            Check.True(receipt.Length <= 600, $"guide(\"{task}\") 回执超过 600 字符（{receipt.Length}）");
            Check.Contains(receipt, "skills/config", $"guide(\"{task}\") 回执应带 skills/config");
        }

        var skill = KnowledgePack.SkillCatalog.Single(item => item.Name == "config");
        Check.Contains(skill.When, "常驻动作", "技能目录 config 的关键词应含「常驻动作」");
        Check.Contains(skill.When, "常驻运行", "技能目录 config 的关键词应含「常驻运行」");

        string config = KnowledgePack.Read("skills/config");
        foreach (string keyword in new[]
                 {
                     "常驻动作", "常驻运行", "运行", "resident=true", "不是另一类动作",
                     "固定单实例", "值守", "再次运行", "试运行不受常驻",
                 })
            Check.Contains(config, keyword, $"skills/config 应写明「{keyword}」");
        Check.True(CheckedOutChars(config) <= 3000, $"skills/config 超过 3,000 字符（{CheckedOutChars(config)}）");
    }

    /// <summary>
    /// 改已有动作先查暂存区：guide 走 edit 路线并指 staging_list，skills/edit 教复用同源草稿；
    /// staging_list 带 baseActionId；复制来源的 next 指向 read，重复复制同源回 existingDraftId。
    /// </summary>
    private static void StagedDraftReuse()
    {
        Dictionary<string, object?> guide = AiToolHandlers.Guide("改动作", true);
        Check.Equal("either", (string?)guide["shape"], "改已有动作应保持原形态");
        string guideText = AiToolHandlers.Call("ltools_guide", null, () => AiToolHandlers.Guide("改动作", true));
        Check.True(guideText.Length <= 600, $"改动作 guide 回执超过 600 字符（{guideText.Length}）");
        Check.Contains(guideText, "\"next\":{\"tool\":\"ltools_staging_list\"",
            "改已有动作的 guide.next 应指向 staging_list");
        var routes = (List<Dictionary<string, object?>>)guide["routes"]!;
        var read = (Dictionary<string, object?>)routes[0]["read"]!;
        Check.Equal("skills/edit", (string?)read["page"], "改已有动作应指向 skills/edit");
        Check.Contains((string)read["when"]!, "改已有", "改已有动作应总是读 skills/edit（不只改结构时）");

        string edit = KnowledgePack.Read("skills/edit");
        Check.Contains(edit, "staging_list", "skills/edit 应教先查暂存区");
        Check.Contains(edit, "baseActionId", "skills/edit 应说明按 baseActionId 识别同源草稿");
        Check.Contains(edit, "copyFromActionId", "skills/edit 应只在没有同源草稿时复制");
        Check.Contains(edit, "原地", "skills/edit 应说明原地改已有同源草稿");

        static string Desc(MemberInfo member) =>
            member.GetCustomAttribute<DescriptionAttribute>()?.Description ?? "";
        string listDesc = Desc(typeof(AiTools).GetMethod(nameof(AiTools.ActionsList))!);
        Check.Contains(listDesc, "staging_list", "actions_list 描述应先查暂存区同源草稿");
        Check.Contains(listDesc, "baseActionId", "actions_list 描述应给出同源字段");
        Check.Contains(Desc(typeof(AiTools).GetMethod(nameof(AiTools.StagingList))!), "baseActionId",
            "staging_list 描述应说明返回 baseActionId");
        string createDesc = Desc(typeof(AiTools).GetMethod(nameof(AiTools.StagingCreate))!);
        Check.Contains(createDesc, "staging_list", "staging_create 描述应先查暂存区同源草稿");
        Check.Contains(createDesc, "copyFromActionId", "staging_create 描述应说明没有同源草稿才复制");

        string root = Path.Combine(Path.GetTempPath(), "ltools-reuse-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        using var staging = DraftStore.UseDirectoryForTests(root);
        const string actionId = "a_selftest_reuse";
        var source = new ActionDto
        {
            Id = actionId,
            Name = "复用源动作",
            Program = new ActionProgram { Id = actionId, Name = "复用源动作" },
        };
        source.Program.Steps.Add(Step.Of("ui.toast").WithText("text", "ok"));
        ActionRegistry.Register(source);
        var ids = new List<string>();
        string? userDraftId = null;
        try
        {
            Dictionary<string, object?> first = AiToolHandlers.StagingCreate("改动作草稿", null, actionId);
            string firstId = (string)first["draftId"]!;
            ids.Add(firstId);
            Check.Equal("ltools_staging_read", (string?)((Dictionary<string, object?>)first["next"]!)["tool"],
                "复制来源的 next 应指向 staging_read（不是 write）");

            var mine = (List<Dictionary<string, object?>>)AiToolHandlers.StagingList()["drafts"]!;
            Dictionary<string, object?>? row = mine.FirstOrDefault(item => (string?)item["id"] == firstId);
            Check.True(row != null && (string?)row["baseActionId"] == actionId,
                "staging_list 应返回 baseActionId，能识别同源草稿");

            Dictionary<string, object?> second = AiToolHandlers.StagingCreate("再复制一份", null, actionId);
            string secondId = (string)second["draftId"]!;
            ids.Add(secondId);
            Check.Equal(firstId, (string?)second["existingDraftId"],
                "同源草稿已存在时复制应回 existingDraftId");
            Check.Equal("ltools_staging_read", (string?)((Dictionary<string, object?>)second["next"]!)["tool"],
                "同源草稿提示的 next 应指向 staging_read");

            userDraftId = DraftStore.Create("用户的同源草稿", null, actionId, origin: "user").Id;
            var all = (List<Dictionary<string, object?>>)AiToolHandlers.StagingList(null, "all")["drafts"]!;
            Check.True(all.Any(item => (string?)item["id"] == userDraftId && (string?)item["baseActionId"] == actionId),
                "origin=all 的 staging_list 应列出用户同源草稿及其 baseActionId");
        }
        finally
        {
            ActionRegistry.Remove(actionId);
            if (userDraftId != null) ids.Add(userDraftId);
            foreach (string id in ids)
            {
                try { DraftStore.Delete(id, force: true); } catch { /* 清理失败不影响断言 */ }
            }
            try { Directory.Delete(root, recursive: true); } catch { /* 留给系统 */ }
        }
    }

    private static void FilterCombines()
    {
        Dictionary<string, object?> combined = Units("data", "list", null);
        var keys = Keys(combined);

        Check.True(keys.Count > 0, "「data」里应该有产列表的单元");
        Check.True(keys.All(k => k.Contains("data", StringComparison.OrdinalIgnoreCase)),
            "关键词过滤失效：命中了不含「data」的单元");

        var producedList = Keys(Units(null, "list", null));
        Check.True(keys.All(producedList.Contains), "关键词与类型过滤不是 AND：出现了不产列表的单元");

        Dictionary<string, object?> multi = Units(null, null, "number,list");
        Check.True(Keys(multi).All(k => Keys(Units(null, null, "number")).Contains(k)
                                       || Keys(Units(null, null, "list")).Contains(k)),
            "多值反查应取并集（命中任一）");
    }

    private static void NoMatch()
    {
        Dictionary<string, object?> none = Units(null, "nosuchtype", null);
        Check.Equal(0, (int)none["count"]!, "未知类型应返回 0 个");
        Check.Equal(0, Rows(none).Count, "未知类型不该返回行");

        Check.Equal(0, (int)Units("绝不存在的单元名", null, null)["count"]!, "查不到的关键词应返回 0 个");
    }

    /// <summary>
    /// 检索按词切分：空白 / <c>|</c> / 半角与全角逗号 / <c>、</c> 都是分隔符，任一 token 命中即入选，
    /// 命中词多的排前面。回归集取自真实会话里查空的那几条——整串匹配时它们全是 0。
    /// </summary>
    private static void TokenSearch()
    {
        foreach (string query in new[] { "窗口 列表 枚举", "菜单 选择 列表 枚举 窗口", "ui_events 事件 hover 鼠标" })
            Check.True((int)Units(query, null, null)["total"]! > 0, $"units(\"{query}\") 应该按词命中");

        // 一个词不存在不该让整条查询报废；全都不存在才是空。
        Check.True((int)Units("绝不存在的词 窗口", null, null)["total"]! > 0,
            "多词检索应任一命中即入选");
        Check.Equal(0, (int)Units("绝不存在的词", null, null)["total"]!, "全都不存在时才返回空");

        Check.Equal((int)Units("窗口 列表", null, null)["total"]!,
            (int)Units("窗口|列表", null, null)["total"]!, "竖线应与空格一样切词");

        foreach (string query in new[] { "thread=ui permission normal", "Dispatcher|STA|UI 线程", "窗口、列表" })
        {
            var hit = AiToolHandlers.Knowledge(null, query, null, false);
            var rows = (List<Dictionary<string, object?>>)hit["matches"]!;
            Check.True(rows.Count > 0, $"knowledge(\"{query}\") 应该按词命中");
            Check.True(rows.Count <= 12, $"knowledge 检索上限应为 12（实际 {rows.Count}）");
        }

        // 确实不存在的词给明确的空结果：不抛，也不说还有更多。
        var none = AiToolHandlers.Knowledge(null, "MouseEnter", null, false);
        Check.Equal(0, (int)none["total"]!, "MouseEnter 不存在时 total 应为 0");
        Check.Equal(0, (int)none["count"]!, "空结果不该带 matches");
        Check.False((bool)none["hasMore"]!, "空结果不该说还有更多");

        var ranked = (List<Dictionary<string, object?>>)AiToolHandlers
            .Knowledge(null, "脚本 权限", null, false)["matches"]!;
        Check.True(ranked.Count > 0, "「脚本 权限」应有命中");
        int lastBoth = ranked.FindLastIndex(row => Both("脚本", "权限", (string)row["text"]!));
        int firstOne = ranked.FindIndex(row => !Both("脚本", "权限", (string)row["text"]!));
        if (lastBoth >= 0 && firstOne >= 0)
            Check.True(lastBoth < firstOne, "命中两个词的行应排在只命中一个的前面");

        static bool Both(string a, string b, string text) =>
            text.Contains(a, StringComparison.OrdinalIgnoreCase) &&
            text.Contains(b, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// <c>shape=script</c> 不写 <c>permission</c> / <c>thread</c>：运行期与校验期按源码推断。
    /// 这条契约必须写在技能页与卡片里，否则 agent 会照「参数优先」的旧习惯去填或写 <c>// @permission</c> 头。
    /// </summary>
    private static void ScriptPermissionGuidance()
    {
        string page = KnowledgePack.Read("skills/script");
        Check.True(page.Contains("按源码推断", StringComparison.Ordinal),
            "skills/script 要写明 permission / thread 按源码推断");
        Check.True(page.Contains("normal+ui", StringComparison.Ordinal),
            "skills/script 要给出 WPF → normal+ui 的判据");
        Check.True(page.Contains("不写 `// @permission` 头", StringComparison.Ordinal),
            "skills/script 要明确不写 @permission 头");

        KnowledgePack.UnitCard card = KnowledgePack.Cards["script.action"];
        Check.True(card.Pitfalls.Any(text => text.Contains("permission / thread 不写", StringComparison.Ordinal)),
            "script.action 卡片要写明 permission / thread 不写");
    }

    /// <summary>
    /// 知识包里的每段动作文本示例都要真的能跑：先按 <see cref="ProgramText"/> 解析成动作，
    /// 再拿 <see cref="StepRegistry.Default"/> 现算单元键、参数键、输出键与写死的选项值。
    /// 示例写错是 agent 最容易照抄出错的地方（曾经把「选择文件」的选项写成 <c>file</c>、
    /// 给 <c>flow.stop</c> 塞 <c>reason</c>）。
    /// </summary>
    private static void ExamplesUseRealKeys()
    {
        StepRegistry registry = StepRegistry.Default;
        int blocks = 0, steps = 0;

        var sources = new List<string> { KnowledgePack.Read("rules") };
        sources.AddRange(KnowledgePack.SkillCatalog.Select(skill => KnowledgePack.Read("skills/" + skill.Name)));
        sources.AddRange(KnowledgePack.FieldCatalog.Select(field => KnowledgePack.Read("fields/" + field.Name)));

        foreach (string block in sources.SelectMany(TextBlocks))
        {
            // 只校验整份动作（带 [steps] 节）；零散片段由单元卡与 fields 各自守。
            if (!block.Contains("[steps]", StringComparison.Ordinal)) continue;
            if (!ProgramText.TryParse(block, out ActionProgram program, out string? error))
            {
                Check.True(false, $"知识包里有段动作文本解析失败：{error}");
                continue;
            }

            blocks++;
            var all = Walk(program.Steps).ToList();
            foreach (SubActionDef sub in program.SubActions)
                all.AddRange(Walk(sub.Steps));

            foreach (Step step in all)
            {
                steps++;
                string unit = step.Unit;
                if (!registry.TryGet(unit, out IStepUnit? impl))
                {
                    Check.True(false, $"示例里的动作单元不存在：{unit}");
                    continue;
                }

                UnitSpec spec = impl.Spec;
                foreach ((string name, StepArg arg) in step.In)
                {
                    InputSpec? input = spec.Inputs.FirstOrDefault(i =>
                        i.Key.Equals(name, StringComparison.OrdinalIgnoreCase));
                    if (input == null)
                    {
                        if (!spec.DynamicInputs)
                            Check.True(false, $"{unit} 没有参数「{name}」");
                        continue;
                    }

                    if (input.Options is { Count: > 0 } && arg.Kind == StepArgKind.literal &&
                        arg.Literal.Kind == ValueKind.text)
                    {
                        string value = arg.Literal.AsText();
                        if (!input.Options.Contains(value, StringComparer.OrdinalIgnoreCase))
                            Check.True(false,
                                $"{unit}.{name} 的选项「{value}」不在 [{string.Join(", ", input.Options)}]");
                    }
                }

                if (spec.DynamicInputs) continue;
                foreach (string output in step.Out.Keys)
                    if (!spec.Outputs.Any(x => x.Key.Equals(output, StringComparison.OrdinalIgnoreCase)))
                        Check.True(false, $"{unit} 没有输出「{output}」");
            }
        }

        Check.True(blocks >= 8, $"知识包里应有至少 8 段完整示例（实际 {blocks}）");
        Check.True(steps >= 28, $"示例应覆盖若干步骤（实际 {steps}）");
    }

    /// <summary>生成的知识页里，相对 `.md` 链接必须指向知识包里真实存在的文件。</summary>
    private static void KnowledgeLinksResolve()
    {
        KnowledgePack.Ensure();
        KnowledgePack.KnowledgeManifest? manifest = KnowledgePack.Manifest();
        Check.True(manifest != null, "知识包应有 manifest");
        if (manifest == null) return;

        int links = 0;
        foreach (string name in manifest.Files.Keys)
        {
            if (!name.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) continue;
            string content = KnowledgePack.Read(name[..^3]);
            string dir = Path.GetDirectoryName(name.Replace('/', Path.DirectorySeparatorChar)) ?? "";
            foreach (Match match in Regex.Matches(content, @"\]\((?!https?:|#)([^)#]+\.md)(#[^)]*)?\)"))
            {
                string target = match.Groups[1].Value.Trim();
                links++;
                string resolved = Path.GetFullPath(Path.Combine(KnowledgePack.Dir, dir, target));
                Check.True(File.Exists(resolved), $"知识页 {name} 的链接指向不存在的文件：{target}");
            }
        }

        Check.Note($"知识包 .md 链接 {links} 个（有则必须能解析）");
    }

    /// <summary>抠出 ```text 代码块（只有这种块会被校验）。</summary>
    private static IEnumerable<string> TextBlocks(string text) =>
        Regex.Matches(text, "```text\\r?\\n(.*?)```", RegexOptions.Singleline)
            .Select(m => m.Groups[1].Value);

    /// <summary>递归展开所有步骤（含 then / elif / else / body / branches 里的子步骤）。</summary>
    private static IEnumerable<Step> Walk(IEnumerable<Step> steps)
    {
        foreach (Step step in steps)
        {
            yield return step;
            foreach (Step child in Walk(step.Then)) yield return child;
            foreach (Step child in Walk(step.Else)) yield return child;
            foreach (Step child in Walk(step.Body)) yield return child;
            foreach (Branch branch in step.Elif)
                foreach (Step child in Walk(branch.Steps))
                    yield return child;
            foreach (ParallelBranch branch in step.Branches)
                foreach (Step child in Walk(branch.Steps))
                    yield return child;
        }
    }

    // ===== 小工具 =====

    private static Dictionary<string, object?> Units(string? query, string? produces, string? consumes,
        int limit = 0) =>
        AiToolHandlers.Units(query, null, null, produces, consumes, limit);

    private static Dictionary<string, object?> UnitCard(string key) =>
        AiToolHandlers.Units(null, key, null, null, null, 30);

    private static Dictionary<string, object?> CardRow(string key) => Rows(UnitCard(key))[0];

    private static List<Dictionary<string, object?>> InputsOf(Dictionary<string, object?> card) =>
        card.TryGetValue("inputs", out object? value) && value is List<Dictionary<string, object?>> inputs
            ? inputs
            : new List<Dictionary<string, object?>>();

    private static List<Dictionary<string, object?>> Rows(Dictionary<string, object?> payload) =>
        ((IEnumerable<Dictionary<string, object?>>)payload["units"]!).ToList();

    private static Dictionary<string, object?>? RowOf(Dictionary<string, object?> payload, string key) =>
        Rows(payload).FirstOrDefault(r => string.Equals((string?)r["key"], key, StringComparison.OrdinalIgnoreCase));

    private static List<string> Keys(Dictionary<string, object?> payload) =>
        Rows(payload).Select(r => (string)r["key"]!).ToList();

    private static IReadOnlyList<string> Names(Dictionary<string, object?> row, string field) =>
        row.TryGetValue(field, out object? value) && value is IEnumerable<string> names
            ? names.ToList()
            : Array.Empty<string>();

    private static IEnumerable<string> Types(IEnumerable<ValueKind?> kinds) =>
        kinds.Select(KnowledgePack.MachineName)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal);
}
