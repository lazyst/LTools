using System.Reflection;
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
        cases.Add(new("knowledge", "索引：requiresHuman 与声明一致", RequiresHumanFlag));
        cases.Add(new("knowledge", "真实执行：需要人操作的步骤按模式拦住", HumanStepModes));
        cases.Add(new("knowledge", "示例：单元 / 参数 / 输出 / 选项都真的存在", ExamplesUseRealKeys));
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
        foreach (string name in new[] { "format", "units", "examples", "browser", "ui" })
        {
            Dictionary<string, object?> payload = AiToolHandlers.DocsGet(name);
            Check.Equal(name, (string?)payload["name"], $"docs_get({name}) 返回的名字");
            Check.True(payload["content"] is string content && content.Length > 200,
                $"docs_get({name}) 的内容太短：知识包没生成？");
            Check.True(payload.ContainsKey("version"), $"docs_get({name}) 应带版本号");
        }

        // ui.md 是 ui.xaml 的唯一写法说明，缺了 agent 只能臆造控件。
        string ui = (string)AiToolHandlers.DocsGet("ui")["content"]!;
        Check.True(ui.Contains("ui.xaml", StringComparison.OrdinalIgnoreCase), "ui.md 应说明 ui.xaml");
        Check.True(ui.Contains("StackPanel", StringComparison.OrdinalIgnoreCase), "ui.md 应列出可用控件（至少 StackPanel）");

        // browser.md 是 agent 写 browser.* 的唯一纪律来源：定位器、会话、白名单、真实执行都要讲到。
        string browser = (string)AiToolHandlers.DocsGet("browser")["content"]!;
        Check.True(browser.Contains("定位器"), "browser.md 应说明定位器");
        Check.True(browser.Contains("allowedHosts"), "browser.md 应说明站点白名单");
        Check.True(browser.Contains("没有干跑"), "browser.md 应说明真实执行纪律");
        Check.True(browser.Contains("browser.pick"), "browser.md 应标注拾取器需要人操作");
    }

    /// <summary>索引里的 <c>requiresHuman</c> 必须和动作单元声明一致：MCP 据此在开跑前拦住等人步骤。</summary>
    private static void RequiresHumanFlag()
    {
        var expected = StepRegistry.Default.Units
            .ToDictionary(u => u.Spec.Key, u => u.Spec.RequiresHuman, StringComparer.OrdinalIgnoreCase);

        foreach (Dictionary<string, object?> row in Rows(Units(null, null, null)))
        {
            string key = (string)row["key"]!;
            Check.Equal(expected[key], (bool)row["requiresHuman"]!, $"单元「{key}」的 requiresHuman 与声明不一致");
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
            Check.True(row.ContainsKey("in") && row.ContainsKey("out"), $"{where}：缺少 in / out 类型");
            Check.False(row.ContainsKey("inputs") || row.ContainsKey("outputs"),
                $"{where}：in / out 已经是类型与数量，不该再返回裸计数");
            Check.False(row.ContainsKey("description") == false, $"{where}：缺少说明");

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

    private static Dictionary<string, object?> Units(string? query, string? produces, string? consumes) =>
        AiToolHandlers.UnitsList(query, produces, consumes);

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
