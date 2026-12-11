using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LTools.Core.Actions;
using LTools.Core.Ai;
using ModelContextProtocol.Server;

namespace LTools.Core.SelfTest;

/// <summary>
/// 动作单元索引（<c>ltools_units_list</c>）与知识包示例的自检：类型标签、按类型反查，以及示例里写的键 / 参数 / 选项是否真的存在。
/// </summary>
/// <remarks>
/// 索引是 agent 找动作单元的唯一入口（「谁产数字」「谁能吃文本」都靠它），
/// 所以断言一律拿 <see cref="StepRegistry.Default"/> 当基准现算，不给索引另留一份清单——
/// 新增单元时这里自动覆盖，写错则会红。
/// </remarks>
internal static class KnowledgeSuite
{
    /// <summary>给 agent 看的类型名（与 <c>units_get</c> 的 <c>type</c> 字段同一套）。</summary>
    private static readonly string[] TypeNames = { "any", "bool", "list", "number", "object", "text" };

    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("knowledge", "索引：每个单元都有类型标签", TypeTags));
        cases.Add(new("knowledge", "索引：类型与声明一致", TypesMatchDeclarations));
        cases.Add(new("knowledge", "索引：按类型反查", FilterByType));
        cases.Add(new("knowledge", "索引：过滤词与反查是 AND", FilterCombines));
        cases.Add(new("knowledge", "索引：无命中返回空表", NoMatch));
        cases.Add(new("knowledge", "工具面：只写草稿，碰不到正式库", ToolSurface));
        cases.Add(new("knowledge", "文档：五份知识文件都读得到", DocsRead));
        cases.Add(new("knowledge", "文档：按小节取（默认清单 / 未知小节列可用）", DocsSections));
        cases.Add(new("knowledge", "索引：requiresHuman 与声明一致", RequiresHumanFlag));
        cases.Add(new("knowledge", "真实执行：需要人操作的步骤按模式拦住", HumanStepModes));
        cases.Add(new("knowledge", "示例：单元 / 参数 / 输出 / 选项都真的存在", ExamplesUseRealKeys));
        cases.Add(new("knowledge", "知识包：卡片覆盖全部已注册单元", CardsCoverAllUnits));
        cases.Add(new("knowledge", "知识包：每张卡片都有 summary 与 pitfalls", CardsHaveSummaryAndPitfalls));
        cases.Add(new("knowledge", "知识包：卡片示例经 ActionValidator", CardExamplesValidate));
        cases.Add(new("knowledge", "知识包：别名与知识引用都存在", AliasesAndRefsExist));
        cases.Add(new("knowledge", "知识包：体积预算", SizeBudgets));
        cases.Add(new("knowledge", "知识包：分层文档与精简指针", LayeredDocs));
        cases.Add(new("knowledge", "工具面：精简卡 / 批量 / guide / 文档体积", ToolTextBudgets));
        cases.Add(new("knowledge", "工具面：紧凑 JSON 回执 ≥30%", CompactReceipt));
        cases.Add(new("knowledge", "工具面：create / write / check / run 回执预算", DraftReceiptBudgets));
        cases.Add(new("knowledge", "工具面：pipeline 阶段 / fix 修法 / patch 回 token", PipelineAndFix));
        cases.Add(new("knowledge", "工具面：stepsText 纯步骤 / 整份动作文本", StepsTextGlue));
        cases.Add(new("knowledge", "工具面：requestId 幂等", RequestIdempotent));
        cases.Add(new("knowledge", "check：usedSpecs 回填实际引用单元", CheckUsedSpecs));
        cases.Add(new("knowledge", "check：lt.Actions.RunStep 字面量静态校验", CheckRunUnitLiteral));
        cases.Add(new("knowledge", "知识包：单卡 md 与 knowledge_grep", UnitMarkdownAndGrep));
        cases.Add(new("knowledge", "知识包：manifest 哈希一致", ManifestMatches));
        cases.Add(new("knowledge", "知识包：guide / 技能 / 字段都读得到", GuideAndSkillsReadable));
        cases.Add(new("knowledge", "知识包：能力地图里的单元键都真实注册", IndexKeysRegistered));
        cases.Add(new("knowledge", "知识包：字段目录与文件一一对应", FieldCatalogMatches));
        cases.Add(new("knowledge", "参数级文档：别名 / 行数 / 被卡片引用", FieldDocsQuality));
        cases.Add(new("knowledge", "技能卡：≤120 行且固定五节齐全", SkillCardShape));
        cases.Add(new("knowledge", "工具面：路由与写作闭环工具已暴露", ToolSurfaceHasWritingTools));
    }

    /// <summary>units_list 的卡片必须覆盖注册表里的每一个单元（新单元不需要手写卡片也有摘要）。</summary>
    private static void CardsCoverAllUnits()
    {
        var rows = Rows(Units(null, null, null));
        var registered = StepRegistry.Default.Units.Select(unit => unit.Spec.Key).ToList();

        Check.Equal(registered.Count, rows.Count, "卡片数量应与注册单元一致");
        var required = Rows(Units(null, null, null, 0, 0, brief: false, fields: "key,required"))
            .ToDictionary(row => (string)row["key"]!, row => row, StringComparer.OrdinalIgnoreCase);
        foreach (string key in registered)
        {
            Dictionary<string, object?>? row = RowOf(Units(null, null, null), key);
            Check.True(row != null, $"单元「{key}」没有卡片");
            if (row == null) continue;
            Check.True(row.ContainsKey("summary") && row["summary"] is string text && text.Length > 0,
                $"单元「{key}」卡片缺少 summary");
            Check.True(!row.ContainsKey("required"), $"单元「{key}」默认行不该带 required（用 fields 取）");

            Check.True(required.TryGetValue(key, out Dictionary<string, object?>? requiredRow),
                $"单元「{key}」用 fields=key,required 取不到");
            if (requiredRow == null) continue;
            if (!StepRegistry.Default.TryGet(key, out IStepUnit unit))
            {
                Check.True(false, $"单元「{key}」不在注册表里");
                continue;
            }

            var expected = unit.Spec.Inputs.Where(input => input.Required).Select(input => input.Key).ToList();
            var actual = requiredRow.TryGetValue("required", out object? value) && value is IEnumerable<string> keys
                ? keys.ToList()
                : new List<string>();
            Check.Equal(string.Join(",", expected), string.Join(",", actual),
                $"单元「{key}」的必填参数与声明不一致");
        }

        // 分页：limit/offset 不改变 total，hasMore 能继续。
        Dictionary<string, object?> first = Units(null, null, null, 5, 0);
        Check.Equal(5, Rows(first).Count, "limit=5 应只回 5 条");
        Check.Equal(registered.Count, (int)first["total"]!, "分页不应改变 total");
        Check.True((bool)first["hasMore"]!, "还有剩余时 hasMore 应为真");
    }

    /// <summary>每张卡片都要有一句摘要和至少一条坑；卡片数必须等于注册单元数（160）。</summary>
    private static void CardsHaveSummaryAndPitfalls()
    {
        var registered = StepRegistry.Default.Units.Select(unit => unit.Spec.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        Check.Equal(registered.Count, KnowledgePack.Cards.Count, "卡片数应与注册单元数一致");
        Check.True(KnowledgePack.Cards.Count >= 160,
            $"知识包应至少 160 张卡片（实际 {KnowledgePack.Cards.Count}）");

        foreach (var pair in KnowledgePack.Cards)
        {
            Check.True(registered.Contains(pair.Key), $"卡片「{pair.Key}」不是已注册单元");
            var value = pair.Value;
            Check.True(!string.IsNullOrWhiteSpace(value.Summary), $"卡片「{pair.Key}」缺少 summary");
            Check.True(value.Pitfalls.Count > 0, $"卡片「{pair.Key}」缺少 pitfalls");
            Check.True(value.Pitfalls.All(pitfall => pitfall.Trim().Length > 0),
                $"卡片「{pair.Key}」有空的 pitfall");
        }
    }


    private static void CardExamplesValidate()
    {
        int examples = 0;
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
                program = JsonSerializer.Deserialize<ActionProgram>(card.Example.ToJsonString(), DraftStore.Json);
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
        }

        Check.True(examples >= 20, $"精选示例太少（实际 {examples}，计划 20–30）");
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

        // 别名真的能从 units_list 查到。
        foreach (var pair in seen.Take(5))
        {
            var rows = Rows(Units(pair.Key, null, null));
            Check.True(rows.Any(row => (string?)row["key"] == pair.Value),
                $"按别名「{pair.Key}」查不到 {pair.Value}");
        }
    }

    /// <summary>
    /// 体积预算（P3）：index / rules ⊖3,000 字符、format ⊖4,000、units 目录 ⊖1,500、guide 默认 ⊖2,000，
    /// 技能 ≤8 KB，卡片摘要 ≤200 字。
    /// </summary>
    /// <remarks>
    /// 知识文件按「检出的样子」计量：本机工作副本是 LF，CI 检出是 CRLF，同一份文件差一行 1 字节。
    /// 不统一的话本地绿、CI 红（v2.6.48 就是栽在 index 的 63 行差上），所以这里统一换算成 LF 再比。
    /// </remarks>
    private static void SizeBudgets()
    {
        int indexChars = CheckedOutChars(KnowledgePack.Read("index"));
        int rulesChars = CheckedOutChars(KnowledgePack.Read("rules"));
        int formatChars = CheckedOutChars(KnowledgePack.Read("format"));
        int unitsChars = CheckedOutChars(KnowledgePack.Read("units"));
        int capabilitiesChars = CheckedOutChars(KnowledgePack.Read("capabilities"));
        Check.True(indexChars <= 3000, $"index.md 超过 3,000 字符（{indexChars}）");
        Check.True(rulesChars <= 3000, $"rules.md 超过 3,000 字符（{rulesChars}）");
        Check.True(formatChars <= 4000, $"format.md 超过 4,000 字符（{formatChars}）");
        Check.True(unitsChars <= 1500, $"units.md 目录超过 1,500 字符（{unitsChars}）");
        Check.True(capabilitiesChars <= 4000, $"capabilities.md 超过 4,000 字符（{capabilitiesChars}）");
        Check.Note($"index {indexChars}/3000；rules {rulesChars}/3000；format {formatChars}/4000；" +
                   $"units 目录 {unitsChars}/1500；capabilities {capabilitiesChars}/4000");

        int widestSkill = 0;
        string widestName = "";
        foreach (var skill in KnowledgePack.Skills())
        {
            int bytes = CheckedOutBytes(KnowledgePack.Read($"skills/{skill.Name}"));
            if (bytes > widestSkill) { widestSkill = bytes; widestName = skill.Name; }
            Check.True(bytes <= 8192, $"技能「{skill.Name}」超过 8 KB（{bytes}）");
        }
        if (widestName.Length > 0) Check.Note($"最大技能 {widestName} {widestSkill} B / 8192 B");

        string guide = AiToolHandlers.Call("ltools_guide", null, () => AiToolHandlers.Guide(null, "normal"));
        int guideChars = guide.Length;
        Check.True(guideChars <= 2000, $"ltools_guide(默认 normal) 回执超过 2,000 字符（{guideChars}）");
        Check.Note($"guide 默认回执 {guideChars} 字符 / 2000");

        string brief = AiToolHandlers.Call("ltools_guide", null, () => AiToolHandlers.Guide(null, "brief"));
        Check.True(brief.Length < guideChars, $"guide(brief) 应比默认更小（{brief.Length} / {guideChars}）");

        foreach (Dictionary<string, object?> row in Rows(Units(null, null, null)))
        {
            if (row["summary"] is string summary)
                Check.True(summary.Length <= 200, $"单元「{row["key"]}」卡片摘要超过 200 字");
        }
    }

    /// <summary>
    /// P3 分层：format（摘要）/ format-full（全文）/ units（目录）/ capabilities（能力地图）；
    /// guide 默认不带 toolGroups / rules；精简卡带 docs 单卡指针；units_list 默认只回找键要用的字段。
    /// </summary>
    private static void LayeredDocs()
    {
        string format = KnowledgePack.Read("format");
        string full = KnowledgePack.Read("format-full");
        Check.True(CheckedOutChars(format) <= 4000, $"format 摘要超过 4,000 字符（{CheckedOutChars(format)}）");
        Check.True(full.Length > format.Length * 2, "format-full 应明显长于 format 摘要");
        Check.True(full.Contains("## 8.", StringComparison.Ordinal), "format-full 应保留子动作章节");

        string units = KnowledgePack.Read("units");
        Check.True(CheckedOutChars(units) <= 1500, $"units 目录超过 1,500 字符（{CheckedOutChars(units)}）");
        Check.False(units.Contains("- `flow.if`", StringComparison.Ordinal), "units 目录不应内嵌全部单元");

        string capabilities = KnowledgePack.Read("capabilities");
        Check.True(capabilities.Contains("window.wait") && capabilities.Contains("script.action"),
            "capabilities 应包含能力地图整表");
        Check.True(CheckedOutChars(KnowledgePack.Read("index")) <= 3000, "index 超过 3,000 字符");

        string normal = AiToolHandlers.Call("ltools_guide", null, () => AiToolHandlers.Guide("文本", "normal"));
        Check.False(normal.Contains("\"toolGroups\"", StringComparison.Ordinal), "guide 默认不应带 toolGroups");
        Check.False(normal.Contains("\"rules\"", StringComparison.Ordinal), "guide 默认不应带 rules");
        Check.False(normal.Contains("\"docSlice\"", StringComparison.Ordinal), "命中技能时不该再给 docSlice");

        string fullGuide = AiToolHandlers.Call("ltools_guide", null, () => AiToolHandlers.Guide("文本", "full"));
        Check.True(fullGuide.Contains("\"toolGroups\""), "guide(full) 才带工具目录");
        foreach (string gone in new[] { "index", "capabilityMap", "rules" })
            Check.False(fullGuide.Contains($"\"{gone}\"", StringComparison.Ordinal),
                $"guide(full) 不应再带 {gone}");

        foreach (string key in new[] { "browser.open", "script.action", "text.clipboard" })
        {
            Dictionary<string, object?> card = AiToolHandlers.UnitsGet(key);
            Check.True(card["docs"] is string docs && docs.StartsWith("units/" + key, StringComparison.Ordinal),
                $"精简卡「{key}」应带 docs 单卡指针");
        }

        Dictionary<string, object?> brief = AiToolHandlers.UnitsList(null, null, null, 5, 0);
        Dictionary<string, object?> row = Rows(brief)[0];
        Check.True(row.ContainsKey("key") && row.ContainsKey("summary"), "units_list 默认行应有 key / summary");
        Check.False(row.ContainsKey("required") || row.ContainsKey("description") || row.ContainsKey("pitfalls"),
            "units_list 默认行不该带必填 / 长文 / 坑");

        Dictionary<string, object?> detailed = AiToolHandlers.UnitsList(null, null, null, 5, 0, brief: false);
        Dictionary<string, object?> detailedRow = Rows(detailed)[0];
        Check.True(detailedRow.ContainsKey("name") && detailedRow.ContainsKey("category") &&
                   detailedRow.ContainsKey("required"),
            "units_list(brief=false) 应有名称 / 分类 / 必填");

        string cold = AiToolHandlers.Call("ltools_guide", null, () => AiToolHandlers.Guide("冷启动未知单元", "brief"));
        Check.Contains(cold, "\"either\"", "无路线命中的冷启动任务应是 either 形态");
        Check.True(AiToolHandlers.UnitsList("二维码", null, null, 10, 0)["units"] is { } list &&
                   ((IEnumerable<Dictionary<string, object?>>)list).Any(item =>
                       (string?)item["key"] == "image.qrcodeGen"),
            "guide 未命中后应能靠 units_list 找到 image.qrcodeGen");
    }

    /// <summary>P0/P1/P3 的体积红线：默认索引 ≤3,200、单卡 ≤1,300、keys 五张 ≤5,000、guide ≤2,000。</summary>
    private static void ToolTextBudgets()
    {
        string index = AiToolHandlers.Call("ltools_units_list", null,
            () => AiToolHandlers.UnitsList(null, null, null, 30, 0));
        Check.True(index.Length <= 3200, $"units_list 默认回执超过 3,200 字符（{index.Length}）");
        Check.Note($"units_list 默认 {index.Length} 字符 / 3200");

        string filtered = AiToolHandlers.Call("ltools_units_list", null,
            () => AiToolHandlers.UnitsList("窗口", null, null, 30, 0));
        Check.True(filtered.Length <= 4000, $"units_list(query) 超过 4,000 字符（{filtered.Length}）");

        string one = AiToolHandlers.Call("ltools_units_get", null,
            () => AiToolHandlers.UnitsGet("text.clipboard"));
        Check.True(one.Length <= 1300, $"units_get 单张精简卡超过 1,300 字符（{one.Length}）");
        Check.Note($"units_get(text.clipboard) {one.Length} 字符 / 1300");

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

        Check.True(maxCard <= 1300, $"精简卡最大 {maxCard} 字符（{maxKey}）超过 1,300");
        Check.Note($"最大精简卡 {maxKey} {maxCard} 字符 / 1300");

        string many = AiToolHandlers.Call("ltools_units_get", null,
            () => AiToolHandlers.UnitsGetBatch(null,
                new[] { "text.clipboard", "text.process", "data.list", "data.json", "ui.toast" }));
        Check.True(many.Length <= 5000, $"units_get keys 五张超过 5,000 字符（{many.Length}）");
        Check.Note($"units_get 五张 {many.Length} 字符 / 5000");

        string guideNormal = AiToolHandlers.Call("ltools_guide", null,
            () => AiToolHandlers.Guide("文本", "normal"));
        Check.True(guideNormal.Length <= 2000, $"guide(task, normal) 超过 2,000 字符（{guideNormal.Length}）");
        Check.True(guideNormal.Contains("\"cards\"", StringComparison.Ordinal),
            "guide(normal) 应直接带路线精简卡");
        Check.True(guideNormal.Contains("script.action", StringComparison.Ordinal),
            "文本类任务的路线卡应是 script.action");
        Check.False(guideNormal.Contains("\"docSlice\"", StringComparison.Ordinal),
            "命中技能路由时不该再给 docSlice");

        string guideDefault = AiToolHandlers.Call("ltools_guide", null,
            () => AiToolHandlers.Guide(null, "normal"));
        Check.True(guideDefault.Length <= 2000, $"guide() 默认超过 2,000 字符（{guideDefault.Length}）");
        Check.False(guideDefault.Contains("\"toolGroups\"", StringComparison.Ordinal),
            "guide 默认不应再带 toolGroups");
        Check.False(guideDefault.Contains("\"rules\"", StringComparison.Ordinal),
            "guide 默认不应再带 rules");

        string guideBrief = AiToolHandlers.Call("ltools_guide", null,
            () => AiToolHandlers.Guide("网页", "brief"));
        Check.True(guideBrief.Length <= 2000, $"guide(brief) 超过 2,000 字符（{guideBrief.Length}）");

        string docs = AiToolHandlers.Call("ltools_docs_get", null,
            () => AiToolHandlers.DocsGet(null, new[] { "fields/conditions", "fields/failures" }));
        Check.True(docs.Length <= 4000, $"docs_get(names) 超过 4,000 字符（{docs.Length}）");

        string formatDoc = AiToolHandlers.Call("ltools_docs_get", null,
            () => AiToolHandlers.DocsGet("format"));
        Check.True(formatDoc.Length <= 4000, $"docs_get(format) 超过 4,000 字符（{formatDoc.Length}）");
        Check.True(formatDoc.Contains("format-full", StringComparison.Ordinal),
            "format 摘要应指向 format-full");

        Dictionary<string, object?> fullDoc = AiToolHandlers.DocsGet("format-full");
        Check.True(fullDoc["content"] is string fullContent && fullContent.Length > formatDoc.Length * 2,
            "format-full 应是完整版");
        Check.True(((string)fullDoc["content"]!).Contains("## 8.", StringComparison.Ordinal),
            "format-full 应保留子动作章节");

        Dictionary<string, object?> unitsDoc = AiToolHandlers.DocsGet("units");
        Check.True(unitsDoc["content"] is string unitsContent && unitsContent.Length <= 1500,
            "units 应是目录页（≤1,500 字符）");
        Check.False(((string)unitsDoc["content"]!).Contains("- `flow.if`", StringComparison.Ordinal),
            "units 目录不应内嵌全部单元");

        Dictionary<string, object?> slice = AiToolHandlers.DocsGet("format", null, 0, 5);
        Check.Equal(5, ((string)slice["content"]!).Split('\n').Length, "docs_get(limit=5) 应只回 5 行");
        Check.True((bool)slice["hasMore"]!, "还有后续行时 hasMore=true");
        bool rangeFailed = false;
        try { AiToolHandlers.DocsGet("format", null, 999_999); }
        catch (AiToolException ex)
        {
            rangeFailed = true;
            Check.Equal("precondition", ex.Code, "越界 offset 的错误码");
            Check.Contains(ex.Message, "可用", "越界 offset 应给可用范围");
        }

        Check.True(rangeFailed, "越界 offset 应报错而不是静默空内容");

        // 默认精简、sections=full 仍保留全部旧字段。
        Dictionary<string, object?> compact = AiToolHandlers.UnitsGet("browser.open");
        Check.True(compact.ContainsKey("oneLine") && compact.ContainsKey("inputs"), "默认应是精简卡");
        Check.False(compact.ContainsKey("description"), "精简卡不该再带 description");

        Dictionary<string, object?> full = AiToolHandlers.UnitsGet("browser.open", "full");
        foreach (string field in new[]
                 {
                     "key", "name", "category", "kind", "summary", "aliases", "body", "conditions",
                     "condition", "dynamicInputs", "requiresHuman", "failures", "probeable", "description",
                     "inputs", "outputs",
                 })
            Check.True(full.ContainsKey(field), $"sections=full 缺少旧字段：{field}");

        var inputs = (List<Dictionary<string, object?>>)full["inputs"]!;
        foreach (string field in new[]
                 {
                     "key", "label", "type", "editor", "required", "default", "visibleWhen", "options",
                     "labels", "raw", "description", "hint", "specialValues", "optionParams", "enabledWhen",
                 })
            Check.True(inputs[0].ContainsKey(field), $"sections=full 的输入缺少旧字段：{field}");

        Dictionary<string, object?> example = AiToolHandlers.UnitsGet("window.wait", "full");
        Check.True(example.ContainsKey("example") && example.ContainsKey("pitfalls"),
            "window.wait 的完整卡应带 example / pitfalls");
    }

    /// <summary>按「git 检出后」的字节数算：统一成 CRLF（本机工作副本的 LF 会比 CI 少一行 1 字节）。</summary>
    private static int CheckedOutBytes(string text) =>
        Encoding.UTF8.GetByteCount(text.Replace("\r\n", "\n").Replace("\n", "\r\n"));

    /// <summary>字符数（UTF-16）：统一成 LF，避免本机 / CI 的行尾差异。</summary>
    private static int CheckedOutChars(string text) => text.Replace("\r\n", "\n").Length;

    /// <summary>同一个 units_list 内容：缩进 JSON vs 实际紧凑回执，字符数应至少降 30%。</summary>
    private static void CompactReceipt()
    {
        Dictionary<string, object?> content = AiToolHandlers.UnitsList(null, null, null, 30, 0);
        content.TryAdd("ok", true);
        var indentedOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        string indented = JsonSerializer.Serialize(content, indentedOptions);
        string compact = AiToolHandlers.Call("ltools_units_list", null,
            () => AiToolHandlers.UnitsList(null, null, null, 30, 0));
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
                    { "unit": "text.clipboard", "in": { "operation": "read" }, "out": { "text": "raw" } },
                    { "unit": "ui.toast", "in": { "text": { "var": "raw" } } }
                  ]
                }
                """, DraftStore.Json)!;
            DraftStore.WriteProgram(meta.Id, program);

            Dictionary<string, object?> compact = AiToolHandlers.StagingCheck(meta.Id, checkScripts: false);
            Check.True(!compact.ContainsKey("usedSpecs"), "默认 compact 检查不应带 usedSpecs（按需 sections=specs）");
            Check.True(!compact.ContainsKey("schema"), "默认 compact 检查不应带 schema");
            Check.True(compact.ContainsKey("checkToken"), "compact 检查应带 checkToken");

            Dictionary<string, object?> check = AiToolHandlers.StagingCheck(meta.Id, checkScripts: false,
                sections: "specs");
            var specs = (List<Dictionary<string, object?>>)check["usedSpecs"]!;
            Check.Equal(2, specs.Count, "usedSpecs 应回两个实际引用单元（同键去重）");
            Dictionary<string, object?> clipboard = specs.First(row => (string?)row["key"] == "text.clipboard");
            Check.True(((string)clipboard["oneLine"]!).StartsWith("text.clipboard(", StringComparison.Ordinal),
                "usedSpecs 应带一行签名");
            var inputs = (List<Dictionary<string, object?>>)clipboard["inputs"]!;
            Check.True(inputs.Any(row => (string?)row["key"] == "operation"), "usedSpecs 应含实际用到的输入");
            StepRegistry.Default.TryGet("text.clipboard", out var clipboardUnit);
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
    /// P0 预算：create / write / check / run 的回执大小。数字来自实测（P1 前 create 503、2 步 write 1,442、
    /// 干净 check 901、错误 check 3,295），这里留一点余量，超了就是又有人往默认回执里塞东西。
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
            Check.True(create.Length <= 450, $"create 回执超过 450 字符（{create.Length}）");
            using JsonDocument createDoc = JsonDocument.Parse(create);
            string id = createDoc.RootElement.GetProperty("draftId").GetString()!;
            created.Add(id);
            string revision = createDoc.RootElement.GetProperty("revision").GetString()!;

            stage = "write";
            using var program = JsonDocument.Parse("""
                {"name":"回执预算","variables":[{"key":"raw","type":"text","default":""}],
                 "steps":[{"unit":"text.clipboard","in":{"operation":"read"},"out":{"text":"raw"}},
                          {"unit":"ui.toast","in":{"text":"${raw}"}}]}
                """);
            string write = AiToolHandlers.Call("ltools_staging_write", id,
                () => AiToolHandlers.StagingWrite(id, program.RootElement, revision));
            Check.True(write.Length <= 350, $"write 回执超过 350 字符（{write.Length}）");
            Check.False(write.Contains("\"diff\"", StringComparison.Ordinal), "write 默认不应带 diff");
            using JsonDocument writeDoc = JsonDocument.Parse(write);
            revision = writeDoc.RootElement.GetProperty("revision").GetString()!;

            stage = "cleanCheck";
            string clean = AiToolHandlers.Call("ltools_staging_check", id,
                () => AiToolHandlers.StagingCheck(id, checkScripts: false));
            Check.True(clean.Length <= 700, $"干净 check 回执超过 700 字符（{clean.Length}）");
            Check.False(clean.Contains("usedSpecs", StringComparison.Ordinal), "check 默认不应带 usedSpecs");
            Check.False(clean.Contains("\"schema\"", StringComparison.Ordinal), "check 默认不应带 schema");
            Check.False(clean.Contains("sourceDiff", StringComparison.Ordinal), "check 默认不应带 sourceDiff");
            Check.Contains(clean, "checkToken", "check 默认应带 checkToken");
            using JsonDocument cleanDoc = JsonDocument.Parse(clean);
            string checkToken = cleanDoc.RootElement.GetProperty("checkToken").GetString()!;
            string checkedRevision = cleanDoc.RootElement.GetProperty("revision").GetString()!;

            stage = "sections";
            string withSpecs = AiToolHandlers.Call("ltools_staging_check", id,
                () => AiToolHandlers.StagingCheck(id, checkScripts: false, sections: "specs,schema,sourceDiff"));
            Check.Contains(withSpecs, "usedSpecs", "sections=specs 应带 usedSpecs");
            Check.Contains(withSpecs, "\"schema\"", "sections=schema 应带 schema");
            Check.Contains(withSpecs, "sourceDiff", "sections=sourceDiff 应带 sourceDiff");

            stage = "badWrite";
            using var bad = JsonDocument.Parse("""
                {"name":"坏单元","steps":[{"unit":"no.such.unit","in":{"x":1}}]}
                """);
            string badWrite = AiToolHandlers.Call("ltools_staging_write", id,
                () => AiToolHandlers.StagingWrite(id, bad.RootElement, checkedRevision));
            using JsonDocument badDoc = JsonDocument.Parse(badWrite);
            string badRevision = badDoc.RootElement.GetProperty("revision").GetString()!;
            stage = "brokenCheck";
            string broken = AiToolHandlers.Call("ltools_staging_check", id,
                () => AiToolHandlers.StagingCheck(id, checkScripts: false));
            Check.True(broken.Length <= 1500, $"错误 check 回执超过 1,500 字符（{broken.Length}）");
            using JsonDocument brokenDoc = JsonDocument.Parse(broken);
            Check.False(brokenDoc.RootElement.GetProperty("ok").GetBoolean(), "坏单元 check.ok=false");
            Check.True(brokenDoc.RootElement.GetProperty("blocking").GetInt32() > 0, "坏单元应有 blocking");
            _ = badRevision;

            // create(check=true)：建草稿 + 写 + 检一次拿完，回执也不能膨胀。
            stage = "combinedCreate";
            string combined = AiToolHandlers.Call("ltools_staging_create", null,
                () => AiToolHandlers.StagingCreate("回执预算 · check", "budget", null, null, null, null,
                    program.RootElement, null, null, null, check: true));
            guard = combined;
            Check.True(combined.Length <= 1000, $"create(check=true) 回执超过 1,000 字符（{combined.Length}）");
            using JsonDocument combinedDoc = JsonDocument.Parse(combined);
            string combinedId = combinedDoc.RootElement.GetProperty("draftId").GetString()!;
            created.Add(combinedId);
            Check.True(combinedDoc.RootElement.TryGetProperty("check", out JsonElement nested) &&
                       nested.TryGetProperty("checkToken", out _), "create(check=true) 应带 checkToken");

            // save 认 checkToken；过期 token 拒绝。
            stage = "save";
            string combinedRevision = combinedDoc.RootElement.GetProperty("revision").GetString()!;
            string token = combinedDoc.RootElement.GetProperty("check").GetProperty("checkToken").GetString()!;
            string saved = AiToolHandlers.Call("ltools_staging_save", combinedId,
                () => AiToolHandlers.StagingSave(combinedId, combinedRevision, "budget", token));
            Check.Contains(saved, "savedRevision", "带 checkToken 的 save 应成功");

            stage = "staleToken";
            bool rejected = false;
            try
            {
                AiToolHandlers.StagingSave(combinedId, combinedRevision, "budget", "ck_wrong");
            }
            catch (DraftConflictException ex)
            {
                rejected = true;
                Check.Contains(ex.Message, "checkToken", "过期 token 的错误说明");
            }

            Check.True(rejected, "过期 checkToken 应拒绝保存");

            // run 起跑回执（不真跑）：字段只有 runId / 状态 / revision / 快照。
            stage = "runReceipt";
            var run = new AiRun { Id = "run_budget", DraftId = id, Name = "回执预算", Steps = 2 };
            Dictionary<string, object?> runPayload = AiToolHandlers.RunStarted(run, id, revision, null,
                null, null, "workingCopy", "");
            runPayload.TryAdd("ok", true);
            string runReceipt = AiToolHandlers.RenderReceipt(runPayload);
            // P4 给每条主循环回执加了 pipeline（stage / next / canSkip）；run 起跑从 450 放到 520。
            Check.True(runReceipt.Length <= 520, $"run 起跑回执超过 520 字符（{runReceipt.Length}）");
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
    /// P4：主循环回执带 pipeline（stage / next / canSkip），机械错误带可直接 patch 的 fix，
    /// patch(blocking=0) 回 checkToken 后 save 不再重复 check。
    /// </summary>
    private static void PipelineAndFix()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-pipeline-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        using var staging = DraftStore.UseDirectoryForTests(root);
        var created = new List<string>();
        string stage = "create";
        try
        {
            Dictionary<string, object?> P(Dictionary<string, object?> receipt) =>
                (Dictionary<string, object?>)(receipt["pipeline"] ??
                                               throw new InvalidOperationException("回执缺少 pipeline"));

            void AssertPipeline(Dictionary<string, object?> receipt, string wantStage, string wantNext,
                params string[] wantSkip)
            {
                Dictionary<string, object?> pipeline = P(receipt);
                Check.Equal(wantStage, (string)pipeline["stage"]!, $"pipeline.stage 应为 {wantStage}");
                Check.Equal(wantNext, (string)pipeline["next"]!, $"pipeline.next 应为 {wantNext}");
                List<string> skip = (List<string>)pipeline["canSkip"]!;
                Check.Equal(wantSkip.Length, skip.Count, "pipeline.canSkip 条数");
                foreach (string item in wantSkip) Check.True(skip.Contains(item), $"canSkip 应包含 {item}");
            }

            // 1. 空 create → draft / write。
            Dictionary<string, object?> empty = AiToolHandlers.StagingCreate("pipeline", "pipeline", null);
            string id = (string)empty["draftId"]!;
            created.Add(id);
            AssertPipeline(empty, "draft", "write");

            // 2. write → written / check。
            stage = "write";
            using var program = JsonDocument.Parse("""
                {"name":"pipeline","steps":[{"unit":"ui.toast","in":{"text":"x"}}]}
                """);
            Dictionary<string, object?> written = AiToolHandlers.StagingWrite(id, program.RootElement,
                (string)empty["revision"]!);
            AssertPipeline(written, "written", "check");

            // 3. 干净 check → checked / save；4. save → saved / run。
            stage = "cleanCheck";
            Dictionary<string, object?> clean = AiToolHandlers.StagingCheck(id, checkScripts: false);
            AssertPipeline(clean, "checked", "save");
            stage = "save";
            Dictionary<string, object?> saved = AiToolHandlers.StagingSave(id, (string)clean["revision"]!,
                "pipeline", (string)clean["checkToken"]!);
            AssertPipeline(saved, "saved", "run");
            Check.False(saved.ContainsKey("checked"), "带 checkToken 的 save 不应再自动 check");

            // 5. patch(blocking=0) → 回 checkToken，pipeline 可直接 save；save 不再 check。
            stage = "patch";
            using var patch = JsonDocument.Parse("""
                [{"op":"set","path":"/description","value":"patched"}]
                """);
            Dictionary<string, object?> patched = AiToolHandlers.StagingPatch(id, patch.RootElement,
                (string)clean["revision"]!);
            Check.True(patched["blocking"] is 0, "patch 无 error 时 blocking=0");
            Check.True(patched.ContainsKey("checkToken"), "patch(blocking=0) 应回 checkToken");
            Check.Equal(AiToolHandlers.CheckTokenOf((string)patched["revision"]!),
                (string)patched["checkToken"]!, "patch 与 check 的 checkToken 必须同一算法");
            AssertPipeline(patched, "checked", "save", "check");
            Dictionary<string, object?> savedByPatch = AiToolHandlers.StagingSave(id,
                (string)patched["revision"]!, "patch save", (string)patched["checkToken"]!);
            Check.False(savedByPatch.ContainsKey("checked"), "patch 的 token 应能直接 save，不再二次 check");

            // 6. 坏 patch → blocking>0，不回 token，pipeline 回到 written / patch。
            stage = "badPatch";
            using var badUnit = JsonDocument.Parse("""
                [{"op":"set","path":"/steps/0/unit","value":"window.wat"}]
                """);
            Dictionary<string, object?> broken = AiToolHandlers.StagingPatch(id, badUnit.RootElement,
                (string)savedByPatch["savedRevision"]!);
            Check.True(broken["blocking"] is int bad && bad > 0, "未知单元应让 patch blocking>0");
            Check.False(broken.ContainsKey("checkToken"), "blocking>0 的 patch 不应回 checkToken");
            AssertPipeline(broken, "written", "patch");

            // 7. fix：未知单元给同前缀候选，未知参数给真实参数名，缺必填给 add。
            stage = "fix";
            using var badProgram = JsonDocument.Parse("""
                {"name":"fix","steps":[{"unit":"window.wat","in":{}}]}
                """);
            Dictionary<string, object?> badCreated = AiToolHandlers.StagingCreate("fix", null, null,
                program: badProgram.RootElement, check: true);
            string badId = (string)badCreated["draftId"]!;
            created.Add(badId);
            Dictionary<string, object?> badCheck = (Dictionary<string, object?>)badCreated["check"]!;
            var issues = ((List<object?>)badCheck["issues"]!).OfType<Dictionary<string, object?>>().ToList();

            Dictionary<string, object?>? unitIssue = issues.FirstOrDefault(row =>
                ((string?)row["message"])?.Contains("未知的动作单元", StringComparison.Ordinal) == true);
            Check.True(unitIssue != null, "坏单元应有 error issue");
            Dictionary<string, object?>? unitFix = unitIssue?["fix"] as Dictionary<string, object?>;
            Check.True(unitFix != null,
                $"未知单元应带 fix（path={unitIssue?["path"]} message={unitIssue?["message"]}）");
            if (unitFix != null)
            {
                Check.Equal("/steps/0/unit", (string)unitFix["pointer"]!, "未知单元的 fix 指针");
                Check.Equal("set", (string)unitFix["op"]!, "未知单元的 fix op");
                var options = (List<string>)unitFix["options"]!;
                Check.True(options.Count is > 0 and <= 5, "候选单元 ≤5");
                Check.True(options.Contains("window.wait"), "同前缀候选应含 window.wait");
            }

            // 未知参数要落在能解析出 spec 的单元上，否则给不出真实参数名。
            using var paramProgram = JsonDocument.Parse("""
                {"name":"fix param","steps":[{"unit":"ui.toast","in":{"txt":"x"}}]}
                """);
            Dictionary<string, object?> paramCreated = AiToolHandlers.StagingCreate("fix param", null, null,
                program: paramProgram.RootElement, check: true);
            string paramId = (string)paramCreated["draftId"]!;
            created.Add(paramId);
            var paramIssues = ((List<object?>)((Dictionary<string, object?>)paramCreated["check"]!)["issues"]!)
                .OfType<Dictionary<string, object?>>();
            Dictionary<string, object?>? keyIssue = paramIssues.FirstOrDefault(row => string.Equals((string?)row["path"], "/steps/0/in/txt",
                StringComparison.Ordinal));
            Check.True(keyIssue?["fix"] is Dictionary<string, object?>, "未知参数应带 fix");
            if (keyIssue?["fix"] is Dictionary<string, object?> keyFix)
            {
                Check.Equal("/steps/0/in/txt", (string)keyFix["pointer"]!, "未知参数的 fix 指针");
                Check.True(((List<string>)keyFix["options"]!).Contains("text"), "未知参数应给真实参数名 text");
            }

            // 缺必填：ui.toast 的 text 是必填，fix 用 add 指到同一指针。
            using var missing = JsonDocument.Parse("""
                {"name":"fix","steps":[{"unit":"ui.toast","in":{}}]}
                """);
            Dictionary<string, object?> missingCreated = AiToolHandlers.StagingCreate("fix missing", null, null,
                program: missing.RootElement, check: true);
            string missingId = (string)missingCreated["draftId"]!;
            created.Add(missingId);
            var missingIssues = ((List<object?>)((Dictionary<string, object?>)missingCreated["check"]!)["issues"]!)
                .OfType<Dictionary<string, object?>>();
            Dictionary<string, object?>? required = missingIssues.FirstOrDefault(row =>
                ((string?)row["message"])?.Contains("缺少必填参数", StringComparison.Ordinal) == true);
            Check.True(required?["fix"] is Dictionary<string, object?>, "缺必填应带 fix");
            if (required?["fix"] is Dictionary<string, object?> requiredFix)
            {
                Check.Equal("/steps/0/in/text", (string)requiredFix["pointer"]!, "缺必填的 fix 指针");
                Check.Equal("add", (string)requiredFix["op"]!, "缺必填的 fix op = add");
            }

            // 8. run 起跑 → running / run_output。
            stage = "run";
            var run = new AiRun { Id = "run_pipeline", DraftId = id, Name = "pipeline", Steps = 1 };
            Dictionary<string, object?> started = AiToolHandlers.RunStarted(run, id, "rev", null,
                null, null, "workingCopy", "");
            AssertPipeline(started, "running", "run_output");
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


    /// <summary>
    /// MCP 粘合层的 <c>stepsText</c> 两条入口：纯步骤 + <c>variables</c>，和整份动作文本
    /// （<c>[action]</c> / <c>[variables]</c> / <c>[steps]</c>）。整份文本已含变量声明时再给
    /// <c>variables</c> 必须拒绝，否则两处变量会打架。
    /// </summary>
    private static void StepsTextGlue()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-steps-text-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        using var staging = DraftStore.UseDirectoryForTests(root);
        var created = new List<string>();
        string stage = "create";
        try
        {
            stage = "createSteps";
            using var variables = JsonDocument.Parse("""
                [{"key":"raw","type":"text","default":""},{"key":"clean","type":"text","default":""}]
                """);
            const string steps = "text.clipboard operation=\"read\" -> text=raw\n" +
                                  "text.process operation=\"trim\" text=${raw} -> text=clean";
            string create = AiToolHandlers.Call("ltools_staging_create", null,
                () => AiToolHandlers.StagingCreate("步骤文本粘合", "stepsText", null,
                    stepsText: steps, variables: variables.RootElement, check: true));
            using JsonDocument createDoc = JsonDocument.Parse(create);
            Check.True(createDoc.RootElement.GetProperty("ok").GetBoolean(),
                "纯步骤 + variables 的 create 应成功");
            string id = createDoc.RootElement.GetProperty("draftId").GetString()!;
            created.Add(id);
            string revision = createDoc.RootElement.GetProperty("revision").GetString()!;
            Check.Equal(2, createDoc.RootElement.GetProperty("steps").GetInt32(),
                "纯步骤文本应解析出 2 步");
            Check.True(createDoc.RootElement.TryGetProperty("check", out JsonElement check) &&
                       check.TryGetProperty("checkToken", out _),
                "create(check=true) 应带 checkToken");

            stage = "variables";
            string opened = AiToolHandlers.Call("ltools_staging_open", id,
                () => AiToolHandlers.StagingOpen(id, "variables"));
            using JsonDocument openDoc = JsonDocument.Parse(opened);
            Check.Equal(2, openDoc.RootElement.GetProperty("program").GetProperty("variables").GetArrayLength(),
                "variables 应写进草稿");

            stage = "fullText";
            string full = AiToolHandlers.Call("ltools_staging_open", id,
                () => AiToolHandlers.StagingOpen(id, null, "text"));
            using JsonDocument fullDoc = JsonDocument.Parse(full);
            string text = fullDoc.RootElement.GetProperty("text").GetString()!;
            Check.Contains(text, "[variables]", "整份动作文本应带 [variables] 节");

            stage = "fullTextWithVariables";
            string rejected = AiToolHandlers.Call("ltools_staging_write", id,
                () => AiToolHandlers.StagingWrite(id, null, revision, stepsText: text,
                    variables: variables.RootElement));
            using JsonDocument rejectedDoc = JsonDocument.Parse(rejected);
            Check.False(rejectedDoc.RootElement.GetProperty("ok").GetBoolean(),
                "整份动作文本再带 variables 应失败");
            Check.Equal("invalid_inputs", rejectedDoc.RootElement.GetProperty("code").GetString(),
                "整份动作文本再带 variables 的错误码");

            stage = "fullTextOnly";
            string written = AiToolHandlers.Call("ltools_staging_write", id,
                () => AiToolHandlers.StagingWrite(id, null, revision, stepsText: text));
            using JsonDocument writtenDoc = JsonDocument.Parse(written);
            Check.True(writtenDoc.RootElement.GetProperty("ok").GetBoolean(),
                "只给整份动作文本应成功");
            Check.Equal(2, writtenDoc.RootElement.GetProperty("steps").GetInt32(),
                "整份动作文本应解析出 2 步");
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"stepsText 粘合用例在「{stage}」失败：{ex.Message}", ex);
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

            using var program = JsonDocument.Parse("""
                {"name":"幂等","steps":[{"unit":"ui.toast","in":{"text":"x"}}]}
                """);
            string revision = (string)first["revision"]!;
            Dictionary<string, object?> written = AiToolHandlers.StagingWrite(id, program.RootElement,
                revision, requestId: "write-1");
            Dictionary<string, object?> writtenAgain = AiToolHandlers.StagingWrite(id, program.RootElement,
                "stale-revision-is-ignored-on-replay", requestId: "write-1");
            Check.Equal((string)written["revision"]!, (string)writtenAgain["revision"]!,
                "同 requestId 的 write 应回同一 revision");

            using var patch = JsonDocument.Parse("""
                [{"op":"set","path":"/description","value":"幂等"}]
                """);
            Dictionary<string, object?> patched = AiToolHandlers.StagingPatch(id, patch.RootElement,
                (string)written["revision"]!, requestId: "patch-1");
            Dictionary<string, object?> patchedAgain = AiToolHandlers.StagingPatch(id, patch.RootElement,
                (string)patched["revision"]!, requestId: "patch-1");
            Check.Equal((string)patched["revision"]!, (string)patchedAgain["revision"]!,
                "同 requestId 的 patch 应回同一 revision");

            Dictionary<string, object?> check = AiToolHandlers.StagingCheck(id, checkScripts: false);
            string token = (string)check["checkToken"]!;
            Dictionary<string, object?> saved = AiToolHandlers.StagingSave(id, (string)patched["revision"]!,
                "幂等", token, requestId: "save-1");
            Dictionary<string, object?> savedAgain = AiToolHandlers.StagingSave(id, (string)patched["revision"]!,
                "幂等", token, requestId: "save-1");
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

    /// <summary>脚本里 lt.Actions.RunStep("字面量")：未知键 error；flow./sub./script. 或带 body 的键 warning。</summary>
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
                                             string.Equals((string?)row["severity"], "warning", StringComparison.OrdinalIgnoreCase)),
                "lt.Actions.RunStep(\"flow.set\") 应静态报 warning");
        }
        finally
        {
            if (meta != null) DraftStore.Delete(meta.Id, force: true);
            try { Directory.Delete(root, recursive: true); } catch { /* 留给系统 */ }
        }
    }

    /// <summary>单元单卡 md ≤1 KB；docs_get 能按 units/&lt;key&gt; 读；knowledge_grep 能命中文档事实。</summary>
    private static void UnitMarkdownAndGrep()
    {
        string unitsRoot = Path.Combine(KnowledgePack.Dir, "units");
        string[] unitFiles = Directory.Exists(unitsRoot)
            ? Directory.GetFiles(unitsRoot, "*.md", SearchOption.AllDirectories)
            : Array.Empty<string>();
        Check.Equal(StepRegistry.Default.Units.Count, unitFiles.Length,
            "每个注册单元都应有一份 units/<分类>/<key>.md");
        foreach (string file in unitFiles)
            Check.True(new FileInfo(file).Length <= 1024,
                $"单卡 md 超过 1 KB：{Path.GetRelativePath(KnowledgePack.Dir, file)}（{new FileInfo(file).Length}）");

        string path = Path.Combine(unitsRoot, "script", "script.action.md");
        Check.True(File.Exists(path), "应生成 units/script/script.action.md");

        Dictionary<string, object?> doc = AiToolHandlers.DocsGet("units/script.action");
        Check.True(doc["content"] is string text && text.Contains("script.action", StringComparison.Ordinal),
            "docs_get(units/script.action) 应读到单卡");
        Dictionary<string, object?> slashed = AiToolHandlers.DocsGet("units/script/script.action");
        Check.Equal((string?)doc["content"], (string?)slashed["content"],
            "docs_get(units/<分类>/<key>) 应读到同一份单卡");

        Dictionary<string, object?> grep = AiToolHandlers.KnowledgeGrep("staging_run", null, 20, false);
        var matches = (List<Dictionary<string, object?>>)grep["matches"]!;
        Check.True(matches.Count is >= 5 and <= 20, $"knowledge_grep 应命中 5–20 条（实际 {matches.Count}）");
        Check.True(matches.All(row => row["name"] is string && row["line"] is int && row["text"] is string),
            "grep 每条应有 name / line / text");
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
        int docs = 9 + KnowledgePack.SkillCatalog.Length + KnowledgePack.FieldCatalog.Length +
                   KnowledgePack.DocCatalog.Length + 1 + 1 + LTools.Features.Script.LtApiSurface.Domains.Count;
        Check.Equal(StepRegistry.Default.Units.Count + docs, manifest.Files.Count,
            "manifest 文件数应 = 单元单卡 + 文档 / 清单");

        foreach (var pair in manifest.Files)
        {
            string path = Path.Combine(KnowledgePack.Dir, pair.Key.Replace('/', Path.DirectorySeparatorChar));
            Check.True(File.Exists(path), $"manifest 列出的文件不存在：{pair.Key}");
            if (!File.Exists(path)) continue;
            string hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
            Check.Equal(pair.Value, hash, $"manifest 哈希不一致：{pair.Key}");
        }
    }

    /// <summary>能力地图 / 路由里出现的动作单元键必须真实注册（写错键 = 把 agent 指到不存在的单元）。</summary>
    private static void IndexKeysRegistered()
    {
        string index = KnowledgePack.Read("index");
        var keys = Regex.Matches(index, "`([a-z][a-zA-Z0-9]*\\.[a-z][a-zA-Z0-9.*]+)`")
            .Select(match => match.Groups[1].Value)
            .Where(key => !key.Contains('*'))
            .ToList();

        // 能力地图整表从 index 移出后，键仍来自同一份声明（KnowledgePack.CapabilityRows）。
        keys.AddRange(KnowledgePack.CapabilityRows.SelectMany(row =>
            Regex.Matches(row.Use, "([a-z][a-zA-Z0-9]*\\.[a-z][a-zA-Z0-9.*]+)")
                .Select(match => match.Groups[1].Value)
                .Where(key => !key.Contains('*'))));
        keys = keys.Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        Check.True(keys.Count >= 10, $"index / capabilities 里应提到一批单元键（实际 {keys.Count}）");
        foreach (string key in keys)
            Check.True(StepRegistry.Default.TryGet(key, out _), $"能力地图里的「{key}」不是已注册单元");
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

    /// <summary>每篇字段文档：首行检索别名、≤200 行、被至少一张卡片引用。</summary>
    private static void FieldDocsQuality()
    {
        Check.True(KnowledgePack.FieldCatalog.Length >= 9,
            $"字段文档应扩到约 10 篇（实际 {KnowledgePack.FieldCatalog.Length}）");

        var referenced = KnowledgePack.Cards.Values
            .SelectMany(card => card.KnowledgeRefs)
            .Where(reference => reference.StartsWith("fields/", StringComparison.OrdinalIgnoreCase))
            .Select(reference => reference["fields/".Length..])
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        string index = KnowledgePack.Read("index");
        foreach (var field in KnowledgePack.FieldCatalog)
        {
            string content = KnowledgePack.Read("fields/" + field.Name);
            string[] lines = content.Replace("\r\n", "\n").Split('\n');
            Check.True(lines.Length <= 200, $"字段文档「{field.Name}」超过 200 行（{lines.Length}）");
            Check.True(lines.Length > 0 && lines[0].Contains("检索别名", StringComparison.Ordinal),
                $"字段文档「{field.Name}」首行应写检索别名");
            // script-api 只是入口短引导，由 index 指到 api；其余字段文档必须被卡片引用。
            bool entryOnly = field.Name == "script-api";
            Check.True(referenced.Contains(field.Name) ||
                       (entryOnly && index.Contains("fields/script-api", StringComparison.Ordinal)),
                $"字段文档「{field.Name}」没有被任何卡片 refs 引用");
            if (entryOnly) Check.True(content.Length <= 1000, $"script-api 应 ≤1,000 字符（{content.Length}）");
        }
    }

    /// <summary>技能卡：≤120 行；不再强制「固定五节」，但生成器残留的整段模板必须清掉。</summary>
    private static void SkillCardShape()
    {
        Check.True(KnowledgePack.SkillCatalog.Length >= 8,
            $"技能应拆到 8–10 篇（实际 {KnowledgePack.SkillCatalog.Length}）");

        foreach (var skill in KnowledgePack.SkillCatalog)
        {
            string content = KnowledgePack.Read("skills/" + skill.Name);
            string[] lines = content.Replace("\r\n", "\n").Split('\n');
            Check.True(lines.Length <= 120, $"技能「{skill.Name}」超过 120 行（{lines.Length}）");
            Check.False(content.Contains("技能卡固定五节", StringComparison.Ordinal),
                $"技能「{skill.Name}」还留着生成器的「固定五节」模板");
            Check.True(content.Contains("## ", StringComparison.Ordinal),
                $"技能「{skill.Name}」没有任何小节");
        }
    }

    private static void GuideAndSkillsReadable()
    {
        Dictionary<string, object?> guide = AiToolHandlers.Guide("网页", "brief");
        Check.True(guide.ContainsKey("routes") && ((System.Collections.IList)guide["routes"]!).Count > 0,
            "guide 应给路线");
        Check.True(guide.ContainsKey("skills") && ((System.Collections.IList)guide["skills"]!).Count >= 6,
            "guide 应列技能");

        foreach (var skill in KnowledgePack.SkillCatalog)
        {
            Dictionary<string, object?> payload = AiToolHandlers.SkillLoad(skill.Name);
            Check.True(payload["content"] is string content && content.Length > 200,
                $"技能「{skill.Name}」内容太短");
        }

        bool unknown = false;
        try { AiToolHandlers.SkillLoad("no-such-skill"); }
        catch (AiToolException ex)
        {
            unknown = true;
            Check.Equal("unknown_skill", ex.Code, "未知技能的错误码");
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
                     "ltools_guide", "ltools_skill_list", "ltools_skill_load",
                     "ltools_staging_patch", "ltools_staging_history", "ltools_staging_restore",
                     "ltools_staging_diff", "ltools_staging_export", "ltools_staging_adoption_preview",
                     "ltools_apps_search",
                 })
            Check.True(names.Contains(name), $"缺少写作闭环工具：{name}");

        // 仍然没有任何能改正式库的工具。
        Check.True(!names.Contains("ltools_staging_promote"), "不能有采纳工具");
    }

    /// <summary>
    /// 「AI 只写草稿」这条规则的工具面守卫：没有任何工具能改正式动作 / 子动作。
    /// 采纳只能由用户在面板点——工具面里出现 promote 就等于把这条规则作废了。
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
                     "ltools_staging_promote", "ltools_subactions_write", "ltools_subactions_delete",
                     "ltools_staging_write_file", "ltools_staging_read_file", "ltools_staging_delete_file",
                     "ltools_staging_reset",
                 })
            Check.True(!names.Contains(banned), $"工具面不该再有 {banned}（正式库只有人能写）");

        Check.True(names.Contains("ltools_browser_inspect"), "浏览器只读工具应暴露给 agent（写 browser.* 前先看页面）");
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
    /// 五份知识文件都要能通过 <c>ltools_docs_get</c> 读到：agent 只认工具回执，
    /// 文件在磁盘上但工具读不出来等于没有。顺带确认 <c>ui</c> / <c>browser</c> 不再漏在工具说明之外。
    /// </summary>
    private static void DocsRead()
    {
        foreach (string name in new[] { "format", "format-full", "capabilities", "units", "examples", "browser", "ui", "script", "action-units" })
        {
            Dictionary<string, object?> payload = AiToolHandlers.DocsGet(name);
            Check.Equal(name, (string?)payload["name"], $"docs_get({name}) 返回的名字");
            string content = FullContent(name, payload);
            Check.True(content.Length > 200, $"docs_get({name}) 的内容太短：知识包没生成？");
            Check.True(payload.ContainsKey("version"), $"docs_get({name}) 应带版本号");
        }

        // 摘要 / 全文 / 目录的分层：format 指向 format-full，units 只是目录。
        string format = (string)AiToolHandlers.DocsGet("format")["content"]!;
        Check.True(format.Contains("format-full", StringComparison.Ordinal), "format 应指向 format-full");
        string units = (string)AiToolHandlers.DocsGet("units")["content"]!;
        Check.True(units.Contains("units_list", StringComparison.Ordinal) &&
                   !units.Contains("- `flow.if`", StringComparison.Ordinal),
            "units 应是目录页而不是全量索引");
        string capabilities = (string)AiToolHandlers.DocsGet("capabilities")["content"]!;
        Check.True(capabilities.Contains("window.wait", StringComparison.Ordinal),
            "capabilities 应包含能力地图整表");

        // ui.md 是 ui.xaml 的唯一写法说明，缺了 agent 只能臆造控件。
        string ui = FullContent("ui");
        Check.True(ui.Contains("ui.xaml", StringComparison.OrdinalIgnoreCase), "ui.md 应说明 ui.xaml");
        Check.True(ui.Contains("StackPanel", StringComparison.OrdinalIgnoreCase), "ui.md 应列出可用控件（至少 StackPanel）");

        // browser.md 是 agent 写 browser.* 的唯一纪律来源：定位器、会话、白名单、真实执行都要讲到。
        string browser = FullContent("browser");
        Check.True(browser.Contains("定位器"), "browser.md 应说明定位器");
        Check.True(browser.Contains("allowedHosts"), "browser.md 应说明站点白名单");
        Check.True(browser.Contains("没有干跑"), "browser.md 应说明真实执行纪律");
        Check.True(browser.Contains("browser.pick"), "browser.md 应标注拾取器需要人操作");

        // docs/ 的两篇长文档也必须经 docs_get 读到（agent 不读仓库文件）。
        string script = FullContent("script");
        Check.True(script.Contains("lt.Actions.CallSub") && script.Contains("permission"),
            "script.md 应说明 lt.Actions 与权限");
        string unitsDoc = FullContent("action-units");
        Check.True(unitsDoc.Contains("UnitSpec") && unitsDoc.Contains("IStepUnit"), "action-units.md 应说明单元契约");
        Check.True(KnowledgePack.KnowledgeRefExists("docs/script"), "docs/script 应能作为知识引用");
        Check.True(KnowledgePack.KnowledgeRefExists("fields/failures"), "fields/failures 应能作为知识引用");
        Check.True(KnowledgePack.Read("fields/failures").Contains("retryOn"), "fields/failures 应说明 retryOn");
    }

    /// <summary>整页内容：整页返回的直接取 content；大纲则逐节读完再拼起来。</summary>
    private static string FullContent(string name, Dictionary<string, object?>? payload = null)
    {
        payload ??= AiToolHandlers.DocsGet(name);
        if (payload.TryGetValue("content", out object? value) && value is string content) return content;

        Check.True(payload["sections"] is List<Dictionary<string, object?>> { Count: > 0 },
            $"docs_get({name}) 既没有 content 也没有小节清单");
        if (payload["sections"] is not List<Dictionary<string, object?>> sections) return "";

        return string.Join("\n", sections.Select(section =>
            (string)AiToolHandlers.DocsGet(name, section: (string)section["id"]!)["content"]!));
    }

    /// <summary>按小节取：默认清单、单节、未知小节列可用、例外页仍整页。</summary>
    private static void DocsSections()
    {
        KnowledgePack.Ensure();
        var members = LTools.Features.Script.LtApiSurface.Of("window");
        Dictionary<string, object?> outline = AiToolHandlers.DocsGet("api/window");
        Check.Equal("outline", (string?)outline["kind"], "api/window 默认应是页首 + 小节清单");
        Check.False(outline.ContainsKey("content"), "大纲不该带整页正文");
        Check.True(outline["head"] is string head && head.Contains("lt.Window", StringComparison.Ordinal),
            "大纲应带页首（lt.Window 标题）");
        Check.True(outline["sections"] is List<Dictionary<string, object?>> list &&
                   list.Count == members.Count,
            "api/window 的小节数应等于成员数");
        if (outline["sections"] is List<Dictionary<string, object?>> sections)
        {
            Check.True(sections.Any(item => (string?)item["id"] == "find"), "小节清单应含 find");
            Check.True(sections.All(item => item["chars"] is int), "每节应带字符数");
        }

        string page = KnowledgePack.Read("api/window");
        Dictionary<string, object?> find = AiToolHandlers.DocsGet("api/window", section: "find");
        Check.Equal("find", (string?)find["section"], "section 回显锚点");
        string findText = (string)find["content"]!;
        Check.True(findText.Contains("Find", StringComparison.Ordinal) && findText.Contains("示例："),
            "单节应含签名与示例");
        Check.True(findText.Length < page.Length, "单节应短于整页");

        Dictionary<string, object?> titled = AiToolHandlers.DocsGet("api/window", section: "Find");
        Check.Equal(findText, (string?)titled["content"], "锚点大小写不敏感");

        Dictionary<string, object?> limited = AiToolHandlers.DocsGet("api/window", section: "find", limit: 1);
        Check.Equal(1, ((string)limited["content"]!).Split('\n').Length, "section 内也可按行切片");

        bool unknown = false;
        try { AiToolHandlers.DocsGet("api/window", section: "no-such"); }
        catch (AiToolException ex)
        {
            unknown = true;
            Check.Equal("unknown_section", ex.Code, "未知小节错误码");
            Check.Contains(ex.Message, "find", "未知小节应列出可用锚点");
        }

        Check.True(unknown, "未知小节应报错而不是空内容");

        string errorReceipt = AiToolHandlers.Call("ltools_docs_get", null,
            () => AiToolHandlers.DocsGet("api/window", section: "no-such"));
        Check.Contains(errorReceipt, "unknown_section", "错误回执应带 unknown_section");
        Check.Contains(errorReceipt, "find", "错误回执应列出可用锚点");
        Check.Note("未知 section 回执：" + errorReceipt);

        bool noSections = false;
        try { AiToolHandlers.DocsGet("capabilities", section: "x"); }
        catch (AiToolException ex)
        {
            noSections = true;
            Check.Contains(ex.Message, "整页", "无小节页应说明整页读");
        }

        Check.True(noSections, "无小节页传 section 应报错");

        // 例外：format / units 单卡仍整页。
        Check.True(AiToolHandlers.DocsGet("format")["content"] is string formatText &&
                   formatText.Contains("## ", StringComparison.Ordinal), "format 应保持整页");
        Check.True(AiToolHandlers.DocsGet("units/script.action")["content"] is string card &&
                   card.Contains("script.action", StringComparison.Ordinal), "units/<key> 应保持整页");

        // 体积实测：单页 / 大纲 / 单节，以及一次脚本任务的知识读取总量。
        string apiIndex = AiToolHandlers.Call("ltools_docs_get", null, () => AiToolHandlers.DocsGet("api"));
        string outlineText = AiToolHandlers.Call("ltools_docs_get", null, () => AiToolHandlers.DocsGet("api/window"));
        string sectionText = AiToolHandlers.Call("ltools_docs_get", null,
            () => AiToolHandlers.DocsGet("api/window", section: "find"));
        string fieldText = AiToolHandlers.Call("ltools_docs_get", null,
            () => AiToolHandlers.DocsGet("fields/script-api"));
        string guideText = AiToolHandlers.Call("ltools_guide", null,
            () => AiToolHandlers.Guide("把剪贴板文字转大写写进文件", "brief"));
        string skillText = AiToolHandlers.Call("ltools_skill_load", null,
            () => AiToolHandlers.SkillLoad("script-action"));
        string apiSection = AiToolHandlers.Call("ltools_docs_get", null,
            () => AiToolHandlers.DocsGet("api/clipboard", section: "gettext"));
        Check.Note($"docs_get(api) {apiIndex.Length}；api/window 大纲 {outlineText.Length} / 单节 find {sectionText.Length}；" +
                   $"fields/script-api {fieldText.Length}；脚本任务读取合计 {guideText.Length + skillText.Length + apiSection.Length}" +
                   $"（guide {guideText.Length} + skill {skillText.Length} + api 单节 {apiSection.Length}）");
    }

    /// <summary>索引里的 <c>requiresHuman</c> 必须和动作单元声明一致：MCP 据此在开跑前拦住等人步骤。</summary>
    private static void RequiresHumanFlag()
    {
        var expected = StepRegistry.Default.Units
            .ToDictionary(u => u.Spec.Key, u => u.Spec.RequiresHuman, StringComparer.OrdinalIgnoreCase);

        foreach (Dictionary<string, object?> row in Rows(Units(null, null, null)))
        {
            string key = (string)row["key"]!;
            bool human = row.TryGetValue("requiresHuman", out object? flag) && flag is true;
            Check.Equal(expected[key], human, $"单元「{key}」的 requiresHuman 与声明不一致");
        }

        Check.True(expected["browser.pick"], "网页元素拾取器必须标成需要人操作");
        Check.True(expected["ui.confirm"], "确认框必须标成需要人操作");
        Check.False(expected["ui.textWindow"], "文本窗口的模式相关，不能整步标成需要人操作");
    }

    /// <summary>模式相关的单元按字面量 mode / wait 判断；变量模式按「会等」保守处理。</summary>
    private static void HumanStepModes()
    {
        static Step S(string unit, params (string Key, StepArg Value)[] args)
        {
            var step = new Step { Unit = unit };
            foreach (var pair in args) step.In[pair.Key] = pair.Value;
            return step;
        }

        Check.True(HumanSteps.IsHuman(S("browser.pick")), "拾取器整步等人");
        Check.True(HumanSteps.IsHuman(S("ui.input")), "输入框整步等人");
        Check.True(HumanSteps.IsHuman(S("ui.textWindow", ("mode", StepArg.FromText("read")))),
            "文本窗口「读取」会等用户点确定");
        Check.True(HumanSteps.IsHuman(S("ui.textWindow",
                ("mode", StepArg.FromText("show")), ("wait", StepArg.FromBool(true)))),
            "文本窗口「显示 + 等关闭」会等");
        Check.False(HumanSteps.IsHuman(S("ui.textWindow", ("mode", StepArg.FromText("show")))),
            "文本窗口「显示」默认不阻塞");
        Check.True(HumanSteps.IsHuman(S("ui.textWindow",
                ("mode", StepArg.FromText("show")), ("wait", StepArg.FromVar("等关闭")))),
            "wait 是变量时按会等保守处理");
        Check.False(HumanSteps.IsHuman(S("ui.textWindow", ("mode", StepArg.FromText("close")))),
            "关窗口不等");
        Check.False(HumanSteps.IsHuman(S("ui.textWindow")), "不写 mode 默认「显示」，不阻塞");
        Check.True(HumanSteps.IsHuman(S("ui.textWindow", ("mode", StepArg.FromVar("模式")))),
            "模式是变量时按会等保守处理");
        Check.True(HumanSteps.IsHuman(S("screen.capture", ("mode", StepArg.FromText("interactive")))),
            "交互截图会等用户框选");
        Check.False(HumanSteps.IsHuman(S("screen.capture", ("mode", StepArg.FromText("screen")))),
            "整屏截图不等");
        Check.True(HumanSteps.IsHuman(S("ui.xaml", ("mode", StepArg.FromText("wait")))),
            "用户界面等待关窗");
        Check.False(HumanSteps.IsHuman(S("ui.xaml", ("mode", StepArg.FromText("show")))),
            "用户界面显示后继续");
    }

    private static void TypeTags()
    {
        List<Dictionary<string, object?>> rows = Rows(Units(null, null, null));
        Check.True(rows.Count >= 70, $"索引应列出全部动作单元（实际 {rows.Count}）");

        foreach (Dictionary<string, object?> row in rows)
        {
            string where = "单元「" + row["key"] + "」";
            Check.False(row.ContainsKey("inputs") || row.ContainsKey("outputs"),
                $"{where}：in / out 已经是类型与数量，不该再返回裸计数");
            Check.False(row.ContainsKey("description") || row.ContainsKey("pitfalls") || row.ContainsKey("required"),
                $"{where}：默认索引只留 key / summary / in / out，长文与必填用 brief=false / fields");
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
    /// 知识包里的每段 JSON 示例都要真的能跑：单元键、参数键、<c>out</c> 键、写死的选项值都拿
    /// <see cref="StepRegistry.Default"/> 现算。示例写错是 agent 最容易照抄出错的地方
    /// （曾经把「选择文件」的选项写成 <c>file</c>、给 <c>flow.stop</c> 塞 <c>reason</c>）。
    /// </summary>
    private static void ExamplesUseRealKeys()
    {
        StepRegistry registry = StepRegistry.Default;
        int blocks = 0, steps = 0;

        foreach (string block in Blocks(KnowledgePack.FormatText)
                     .Concat(Blocks(KnowledgePack.FormatFullText))
                     .Concat(Blocks(KnowledgePack.ExamplesText))
                     .Concat(Blocks(KnowledgePack.BrowserText)))
        {
            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(block);
            }
            catch (JsonException)
            {
                // 片段（例如「参数两态」那两行）不是完整 JSON，允许；但带步骤的段落必须能解析。
                Check.False(block.Contains("\"unit\"", StringComparison.Ordinal), "知识包里有段示例不是合法 JSON");
                continue;
            }

            using (doc)
            {
                blocks++;
                foreach (JsonElement step in Steps(doc.RootElement))
                {
                    steps++;
                    string unit = step.TryGetProperty("unit", out JsonElement key) ? key.GetString() ?? "" : "";
                    if (!registry.TryGet(unit, out IStepUnit? impl))
                    {
                        Check.True(false, $"示例里的动作单元不存在：{unit}");
                        continue;
                    }

                    UnitSpec spec = impl.Spec;
                    if (step.TryGetProperty("in", out JsonElement args) && args.ValueKind == JsonValueKind.Object)
                    {
                        foreach (JsonProperty arg in args.EnumerateObject())
                        {
                            InputSpec? input = spec.Inputs.FirstOrDefault(i =>
                                i.Key.Equals(arg.Name, StringComparison.OrdinalIgnoreCase));
                            if (input == null)
                            {
                                if (!spec.DynamicInputs)
                                    Check.True(false, $"{unit} 没有参数「{arg.Name}」");
                                continue;
                            }

                            if (input.Options is { Count: > 0 } && arg.Value.ValueKind == JsonValueKind.String)
                            {
                                string value = arg.Value.GetString() ?? "";
                                if (!input.Options.Contains(value, StringComparer.OrdinalIgnoreCase))
                                    Check.True(false,
                                        $"{unit}.{arg.Name} 的选项「{value}」不在 [{string.Join(", ", input.Options)}]");
                            }
                        }
                    }

                    if (step.TryGetProperty("out", out JsonElement outs) && outs.ValueKind == JsonValueKind.Object
                        && !spec.DynamicInputs)
                    {
                        foreach (JsonProperty o in outs.EnumerateObject())
                            if (!spec.Outputs.Any(x => x.Key.Equals(o.Name, StringComparison.OrdinalIgnoreCase)))
                                Check.True(false, $"{unit} 没有输出「{o.Name}」");
                    }
                }
            }
        }

        Check.True(blocks >= 8, $"知识包里应有至少 8 段完整示例（实际 {blocks}）");
        Check.True(steps >= 28, $"示例应覆盖若干步骤（实际 {steps}）");
    }

    /// <summary>抠出 ```json 代码块（只有这种块会被校验）。</summary>
    private static IEnumerable<string> Blocks(string text) =>
        Regex.Matches(text, "```json\\r?\\n(.*?)```", RegexOptions.Singleline)
            .Select(m => m.Groups[1].Value);

    /// <summary>递归找所有带 <c>unit</c> 的对象（含 then / else / body 里的子步骤）。</summary>
    private static IEnumerable<JsonElement> Steps(JsonElement node)
    {
        if (node.ValueKind == JsonValueKind.Object)
        {
            if (node.TryGetProperty("unit", out _)) yield return node;
            foreach (JsonProperty property in node.EnumerateObject())
                foreach (JsonElement child in Steps(property.Value))
                    yield return child;
        }
        else if (node.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in node.EnumerateArray())
                foreach (JsonElement child in Steps(item))
                    yield return child;
        }
    }

    // ===== 小工具 =====

    private static Dictionary<string, object?> Units(string? query, string? produces, string? consumes,
        int limit = 0, int offset = 0, bool brief = true, string? fields = null) =>
        AiToolHandlers.UnitsList(query, produces, consumes, limit, offset, brief, fields);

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
