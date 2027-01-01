using System.Reflection;
using LTools.Core.Actions;
using LTools.Core.Ai;
using LTools.Core.Scripting;
using LTools.Core.Storage;
using LTools.Features.Script;
using McpServerToolAttribute = ModelContextProtocol.Server.McpServerToolAttribute;

namespace LTools.Core.SelfTest;

/// <summary>
/// <c>lt</c> 门面的漂移 / 签名 / 文档 / 报错自测：表 ↔ 注册表 ↔ 方法 ↔ 知识页四边一致。
/// </summary>
internal static class LtApiSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("lt", "成员表与单元注册表不漂移", RegistryDrift));
        cases.Add(new("lt", "成员签名与单元参数一致", SignatureDrift));
        cases.Add(new("lt", "签名渲染：= null 只给可空 / 引用类型", SignatureDefaults));
        cases.Add(new("lt", "Ui.Form / Ui.Progress 的门面映射", UiFacades));
        cases.Add(new("lt", "文档齐全且体积达标", Documentation));
        cases.Add(new("lt", "根能力：Vars / Log / Fail / Stop / Cache / Files", RootCapabilities));
        cases.Add(new("lt", "globals 只剩 lt，异步写法已去掉", GlobalsAreLtOnly));
        cases.Add(new("lt", "退役：旧全局带行列报 error 并给替换", RetiredGlobals));
        cases.Add(new("lt", "知识包里没有退役全局的调用", KnowledgeHasNoRetiredNames));
        cases.Add(new("lt", "未知成员 / 参数在编译前报 error", UsageErrors));
        cases.Add(new("lt", "lt.Actions.RunStep 键与参数名在 check 期校验", RunStepCheckPhase));
        cases.Add(new("lt", "纯函数与单元调用走同一条管线", Runtime));
        cases.Add(new("lt", "数据 / 编码 / 哈希成员：映射与真实调用", DataAndFileUnits));
        cases.Add(new("lt", "Notes 门面：成员映射与返回类型", NotesFacade));
        cases.Add(new("lt", "Notes 门面：无宿主时全部按 precondition 失败", NotesWithoutHost));
        cases.Add(new("lt", "动作数据目录：没有 files/ 时按需建出", ActionDataDirCreatesActionFiles));
        cases.Add(new("lt", "MCP：脚本形态 create / write / check", StagingScriptShape));
        cases.Add(new("lt", "MCP：常驻工具面 10 个", ToolSurface));
        cases.Add(new("lt", "脚本动作：模板可跑 / 源码读写 / 形态派生", ScriptDocument));
        cases.Add(new("lt", "MCP：guide 形态三分与隐藏工具目录", GuideShape));
        cases.Add(new("lt", "MCP：未知工具提示最近 3 个", UnknownToolHint));
        cases.Add(new("lt", "MCP：health 不再列工具目录与预算", HealthReceipt));
    }

    private static void RegistryDrift()
    {
        IReadOnlyList<LtMemberSpec> members = LtApiSurface.Members;
        Check.True(members.Count >= 50, $"lt 成员应约 55 个（当前 {members.Count}）");
        Check.Equal(LtApiSurface.Domains.Count,
            members.Select(member => member.Domain).Distinct(StringComparer.Ordinal).Count(),
            "每个域都应有成员");

        foreach (LtMemberSpec member in members)
        {
            Check.True(member.Summary.Length > 0, $"{member.Domain}.{member.Member} 缺 Summary");
            Check.True(member.Returns.Length > 0, $"{member.Domain}.{member.Member} 缺 Returns");
            if (member.Unit == null) continue;

            Check.True(StepRegistry.Default.TryGet(member.Unit, out IStepUnit? unit),
                $"{member.Domain}.{member.Member} 映射的单元「{member.Unit}」没有注册");
            if (unit == null) continue;

            Check.True(unit.Spec.Body == BodyKind.none,
                $"{member.Domain}.{member.Member} 映射了带 body 的单元「{member.Unit}」");
            Check.True(!member.Unit.StartsWith("flow.", StringComparison.OrdinalIgnoreCase) &&
                       !member.Unit.StartsWith("sub.", StringComparison.OrdinalIgnoreCase) &&
                       !member.Unit.StartsWith("script.", StringComparison.OrdinalIgnoreCase),
                $"{member.Domain}.{member.Member} 映射了脚本里不能 RunUnit 的单元「{member.Unit}」");
            if (unit.Spec.DeclaresOperations)
            {
                bool dynamic = member.Parameters.Any(parameter =>
                    string.Equals(parameter.Name, "operation", StringComparison.OrdinalIgnoreCase));
                if (string.IsNullOrWhiteSpace(member.Operation))
                {
                    Check.True(dynamic,
                        $"{member.Domain}.{member.Member} 映射模块单元「{member.Unit}」时必须标 Operation（或显式传 operation 参数）");
                }
                else
                {
                    Check.True(unit.Spec.Operation(member.Operation) != null,
                        $"{member.Domain}.{member.Member} 的 Operation「{member.Operation}」不在「{member.Unit}」操作表");
                }
            }
        }
    }

    private static void SignatureDrift()
    {
        // 门面可以有更好读的参数名（className → class、lines → text、items → list）；
        // 其余参数名必须能在单元输入里找到，拼错就红。
        var aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["className"] = "class",
            ["files"] = "list",
            ["lines"] = "text",
            ["items"] = "list",
            ["preselect"] = "checked",
        };

        var memberAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Files.List.pattern"] = "glob",
            ["Files.List.recursive"] = "subfolders",
        };

        foreach (LtMemberSpec member in LtApiSurface.Members)
        {
            Check.Equal(member.Parameters.Select(parameter => parameter.Name).Distinct(StringComparer.Ordinal).Count(),
                member.Parameters.Count, $"{member.Domain}.{member.Member} 参数名不能重复");

            if (member.Unit == null || !StepRegistry.Default.TryGet(member.Unit, out IStepUnit? unit)) continue;
            if (unit.Spec.DynamicInputs) continue;

            HashSet<string> inputs;
            if (unit.Spec.DeclaresOperations && !string.IsNullOrWhiteSpace(member.Operation))
            {
                OperationSpec? operation = unit.Spec.Operation(member.Operation);
                if (operation == null) continue;
                inputs = operation.Inputs.ToHashSet(StringComparer.OrdinalIgnoreCase);
            }
            else
            {
                inputs = unit.Spec.Inputs.Select(input => input.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            }

            foreach (LtParamSpec parameter in member.Parameters)
            {
                string qualified = $"{member.Domain}.{member.Member}.{parameter.Name}";
                string key = memberAliases.TryGetValue(qualified, out string? specific)
                    ? specific
                    : aliases.TryGetValue(parameter.Name, out string? mapped) ? mapped : parameter.Name;
                Check.True(inputs.Contains(key),
                    $"{member.Domain}.{member.Member} 的参数「{parameter.Name}」不是「{member.Unit}」" +
                    (member.Operation == null ? "" : $"#{member.Operation}") + " 的输入键");
            }
        }
    }

    /// <summary>
    /// 渲染出的签名要能编过：<c>= null</c> 只出现在引用类型与 <c>Nullable&lt;T&gt;</c> 上；
    /// 值类型可选参数写真实默认值（例如 <c>bool multiline = false</c>，不是 <c>bool multiline = null</c>）。
    /// </summary>
    private static void SignatureDefaults()
    {
        foreach (LtMemberSpec member in LtApiSurface.Members)
        {
            foreach (LtParamSpec parameter in member.Parameters)
            {
                if (!parameter.Optional || parameter.Variadic) continue;
                if (parameter.Default == null)
                    Check.True(parameter.CanBeNull,
                        $"{member.Domain}.{member.Member} 的参数「{parameter.Name}: {parameter.Type}」" +
                        "不是可空 / 引用类型，不该写 = null");
                else
                    Check.True(!parameter.CanBeNull || parameter.Default == "null",
                        $"{member.Domain}.{member.Member} 的可空参数「{parameter.Name}」应写 = null");
            }
        }

        LtMemberSpec? ask = LtApiSurface.Find("Ui", "Ask");
        Check.True(ask != null && ask.Signature.Contains("bool multiline = false", StringComparison.Ordinal),
            "lt.Ui.Ask 的值类型默认值应渲染成 false：" + (ask?.Signature ?? "缺少成员"));
        LtMemberSpec? showText = LtApiSurface.Find("Ui", "ShowText");
        Check.True(showText != null && showText.Signature.Contains("bool wait = false", StringComparison.Ordinal),
            "lt.Ui.ShowText 的值类型默认值应渲染成 false：" + (showText?.Signature ?? "缺少成员"));
    }

    /// <summary>两个新门面都映射到真实单元；表单返回记录，进度返回 bool。</summary>
    private static void UiFacades()
    {
        LtMemberSpec? form = LtApiSurface.Find("Ui", "Form");
        Check.True(form != null && form.Unit == "ui.form", "lt.Ui.Form 应映射 ui.form");
        Check.Equal("LtFormResult", form?.Returns ?? "", "lt.Ui.Form 返回 LtFormResult");
        Check.Equal("fields,title,timeoutMs",
            string.Join(",", form?.Parameters.Select(parameter => parameter.Name) ?? Array.Empty<string>()),
            "lt.Ui.Form 参数名与单元输入一致");

        LtMemberSpec? progress = LtApiSurface.Find("Ui", "Progress");
        Check.True(progress != null && progress.Unit == "ui.progress", "lt.Ui.Progress 应映射 ui.progress");
        Check.Equal("bool", progress?.Returns ?? "", "lt.Ui.Progress 返回 bool");
        Check.Equal("mode,value,text,title,key",
            string.Join(",", progress?.Parameters.Select(parameter => parameter.Name) ?? Array.Empty<string>()),
            "lt.Ui.Progress 参数名与单元输入一致");

        LtMemberSpec? many = LtApiSurface.Find("Ui", "SelectMany");
        Check.True(many != null && many.Unit == "ui.selectMany", "lt.Ui.SelectMany 应映射 ui.selectMany");
        Check.Equal("string[]?", many?.Returns ?? "", "lt.Ui.SelectMany 返回 string[]?");
        Check.Equal("title,options,preselect,text,timeoutMs",
            string.Join(",", many?.Parameters.Select(parameter => parameter.Name) ?? Array.Empty<string>()),
            "lt.Ui.SelectMany 的参数名（preselect 对应单元输入 checked）");
    }

    private static void Documentation()
    {
        KnowledgePack.Ensure();
        string index = KnowledgePack.Read("api");
        Check.True(index.Length <= 6000, $"knowledge(api) 超过 6,000 字符（{index.Length}）");
        Check.True(index.Contains("lt API", StringComparison.Ordinal), "api 索引缺少标题");
        Check.True(index.Contains("section=", StringComparison.Ordinal), "api 索引缺少 section 读法");

        foreach (string domain in LtApiSurface.Domains)
        {
            string page = KnowledgePack.Read("api/" + domain.ToLowerInvariant());
            Check.True(page.Length <= 9000, $"api/{domain} 超过 9,000 字符（{page.Length}）");
            Check.True(page.Contains($"## ", StringComparison.Ordinal), $"api/{domain} 没有小节");
            foreach (LtMemberSpec member in LtApiSurface.Of(domain))
            {
                Check.True(page.Contains(member.Member, StringComparison.Ordinal),
                    $"api/{domain} 缺成员「{member.Member}」");
                Check.True(index.Contains($"`{member.Member}`", StringComparison.Ordinal),
                    $"api 索引缺 {domain}.{member.Member} 的入口");
            }

            foreach (string key in new[] { "- 签名：", "- 参数：", "- 返回：", "- 示例：" })
                Check.True(page.Contains(key, StringComparison.Ordinal),
                    $"api/{domain} 缺「{key.Trim()}」");
            Check.Equal(KnowledgePack.SectionsOf(page).Count, LtApiSurface.Of(domain).Count,
                $"api/{domain} 的小节数应与成员数一致");
        }
    }

    private static void RootCapabilities()
    {
        (string Domain, string Member)[] required =
        {
            ("Vars", "Get"), ("Vars", "Text"), ("Vars", "Number"), ("Vars", "Flag"), ("Vars", "Items"),
            ("Vars", "Has"), ("Vars", "Set"), ("Vars", "SetText"), ("Vars", "SetNumber"),
            ("Vars", "SetFlag"), ("Vars", "SetList"), ("Vars", "Print"), ("Vars", "CheckStop"),
            ("Log", "Info"), ("Log", "Warn"), ("Log", "Error"),
            ("Root", "Fail"),
            ("Stop", "Check"), ("Stop", "Token"),
            ("Cache", "Get"), ("Cache", "Set"), ("Cache", "Remove"), ("Cache", "Clear"),
            ("Files", "TempDir"), ("Files", "ActionDir"), ("Files", "ActionDataDir"), ("Files", "DataRoot"),
        };

        foreach ((string domain, string member) in required)
            Check.True(LtApiSurface.Find(domain, member) != null, $"成员表缺少 {domain}.{member}");

        // lt.Vars 必须就是脚本变量表那个对象，不是包装。
        var scope = new VariableScope();
        var services = new MemoryScriptServices(CSharpRunner.CreateTempDirectory());
        try
        {
            var host = new CSharpHost(new ScopeVariableStore(scope), default);
            var context = new CSharpContext(host, services, default);
            var lt = new LtRoot(context);
            Check.True(ReferenceEquals(host, lt.Vars), "lt.Vars 应与变量表是同一个对象");
            Check.True(ReferenceEquals(context.Cache, lt.Cache), "lt.Cache 应是同一个缓存对象");

            scope.Set("v", Value.FromText("x"));
            Check.Equal("x", lt.Vars.Text("v"), "lt.Vars 读写同一张表");
            lt.Log.Info("lt-suite log");
            Check.True(lt.Files.TempDir.Length > 0 && lt.Files.DataRoot.Length > 0, "lt.Files 路径可用");
        }
        finally
        {
            CSharpRunner.TryDeleteDirectory(services.TempDir);
        }

        // 只用 lt 的脚本：能检查、能运行、能拿到结果。
        const string code = "lt.Vars.SetText(\"a\", \"1\"); return lt.Vars.Text(\"a\");";
        CSharpCheckResult check = CSharpRunner.Check(code);
        Check.True(check.Ok, "只用 lt 的脚本应能通过检查：" + check.Message);
        CSharpRunResult run = CSharpRunner.Run(code, new VariableScope(), 10_000, default);
        Check.True(run.Error == null, "只用 lt 的脚本应能运行：" + run.Error);
        Check.Equal("1", run.Value.AsText(), "只用 lt 的脚本应拿到结果");
    }

    private static void GlobalsAreLtOnly()
    {
        IReadOnlyList<string> names = typeof(CSharpGlobals)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(property => property.Name)
            .ToList();
        Check.Equal(1, names.Count, "Roslyn globals 只应剩 lt：" + string.Join(" / ", names));
        Check.Equal("lt", names.FirstOrDefault(), "globals 名字应是 lt");

        PropertyInfo? context = typeof(LtRoot).GetProperty("Context",
            BindingFlags.Public | BindingFlags.Instance);
        Check.True(context == null, "LtRoot 不应再公开 Context");

        foreach (string removed in new[] { "CallAsync", "RunSpAsync", "ValueOf" })
            Check.True(typeof(CSharpContext).GetMethod(removed,
                    BindingFlags.Public | BindingFlags.Instance) == null,
                $"CSharpContext.{removed} 应已去掉");
    }

    private static void RetiredGlobals()
    {
        IReadOnlyList<LtIssue> issues = LtUsage.Check(
            "ctx.RunUnit(\"data.calc\");\nvar v = vars.Text(\"a\");");
        Check.Equal(2, issues.Count, "ctx. / vars. 应各报一条：" + issues.Count);
        if (issues.Count == 2)
        {
            Check.Equal(1, issues[0].Line, "ctx. 行号");
            Check.Equal(1, issues[0].Column, "ctx. 列号");
            Check.True(issues[0].Message.Contains("lt.Actions.RunStep", StringComparison.Ordinal),
                "ctx.RunUnit 应给 lt.Actions.RunStep：" + issues[0].Message);
            Check.Equal(2, issues[1].Line, "vars. 行号");
            Check.Equal(9, issues[1].Column, "vars. 列号");
            Check.True(issues[1].Message.Contains("lt.Vars.Text", StringComparison.Ordinal),
                "vars.Text 应给 lt.Vars.Text：" + issues[1].Message);
        }

        // 单看结构校验不应把退役词算进去（调用方会与 Roslyn 结果合并，避免重复）。
        Check.Equal(0, LtUsage.CheckApi("ctx.RunUnit(\"data.calc\");").Count,
            "CheckApi 只查 lt 成员");

        CSharpCheckResult check = CSharpRunner.Check("var x = 1;\nctx.Call(\"a\");");
        Check.False(check.Ok, "check 阶段应把 ctx. 判成 error");
        CSharpDiagnostic? first = check.Diagnostics.FirstOrDefault(diagnostic => diagnostic.Blocking);
        Check.True(first != null && first.Line == 2 && first.Column == 1,
            "check 诊断应带行列：" + (first == null ? "无" : $"{first.Line}:{first.Column}"));
        Check.True(first?.Message.Contains("lt.Actions.CallSub", StringComparison.Ordinal) == true,
            "ctx.Call 应给 lt.Actions.CallSub");
        Check.Equal(1, check.Diagnostics.Count(diagnostic => diagnostic.Blocking),
            "同一位点只报一条退役 error：" + string.Join("；",
                check.Diagnostics.Select(diagnostic => diagnostic.Message)));

        // 字符串 / 注释里的同名文本不算（按语法树认成员访问）。
        Check.Equal(0, LtUsage.Retired("var s = \"ctx.Call\"; // vars.Text").Count,
            "字符串 / 注释里的 ctx. / vars. 不报");
    }

    private static void KnowledgeHasNoRetiredNames()
    {
        KnowledgePack.Ensure();
        foreach (string file in Directory.EnumerateFiles(KnowledgePack.Dir, "*", SearchOption.AllDirectories))
        {
            // .manifest.json / .version 是索引（文件名不是 API 正文），只查文档与卡片内容。
            if (Path.GetFileName(file).StartsWith(".", StringComparison.Ordinal)) continue;
            if (!file.EndsWith(".md", StringComparison.OrdinalIgnoreCase) &&
                !file.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                continue;

            string text = File.ReadAllText(file);
            string relative = Path.GetRelativePath(KnowledgePack.Dir, file);
            Check.False(text.Contains("ctx.", StringComparison.Ordinal), $"知识包「{relative}」仍含 ctx.");
            Check.False(text.Contains("vars.", StringComparison.Ordinal), $"知识包「{relative}」仍含 vars.");
        }
    }

    private static void UsageErrors()
    {
        Check.Equal(0, LtUsage.Check("return lt.Text.MarkdownCell(\"a|b\");").Count,
            "合法 lt 调用不应报错");
        Check.Equal(0, LtUsage.Check("return lt.Files.ActionDataDir();").Count,
            "纯函数成员不应报错");

        IReadOnlyList<LtIssue> typo = LtUsage.Check("return lt.Seleciton.GetText();");
        Check.True(typo.Count == 1, "未知域应报 1 条：" + typo.Count);
        Check.True(typo.Count == 0 || typo[0].Message.Contains("Selection", StringComparison.Ordinal),
            "未知域应给候选");

        IReadOnlyList<LtIssue> member = LtUsage.Check("return lt.Selection.GetTex();");
        Check.True(member.Count == 1 && member[0].Message.Contains("GetText", StringComparison.Ordinal),
            "未知成员应给最近候选");

        IReadOnlyList<LtIssue> arg = LtUsage.Check("return lt.Selection.GetText(timeout: 1);");
        Check.True(arg.Count == 1 && arg[0].Message.Contains("timeoutMs", StringComparison.Ordinal),
            "未知参数应列出可用参数");

        IReadOnlyList<LtIssue> args = LtUsage.Check("return lt.Text.Replace(\"a\", \"b\");");
        Check.True(args.Count == 1 && args[0].Message.Contains("至少要", StringComparison.Ordinal),
            "位置参数不足应报错");

        // lt.Actions.RunStep 的单元键也要在 check 阶段判。
        List<ActionIssue> runStep = AiToolHandlers
            .RunUnitIssues("lt.Actions.RunStep(\"no.such\");", "/steps/0", "测试", "script.action")
            .ToList();
        Check.True(runStep.Count == 1 && runStep[0].Message.Contains("lt.Actions.RunStep", StringComparison.Ordinal),
            "lt.Actions.RunStep 的未知键应报 error：" + string.Join("；", runStep.Select(issue => issue.Message)));
        Check.True(AiToolHandlers
                .RunUnitIssues("lt.Actions.RunStep(\"data.calc\");", "/steps/0", "测试", "script.action")
                .Count() == 0,
            "lt.Actions.RunStep 的合法键不应报错");

        // 批 2 新单元的键与参数名也要能在 check 期按字面量认出来。
        (string Key, string Args)[] newUnits =
        {
            ("file", "operation = \"info\", path = \".\""),
            ("file", "operation = \"search\", path = \".\", pattern = \"x\", maxResults = 5"),
            ("screen.findColor", "color = \"#FFFFFF\", tolerance = 4"),
            ("data.color", "color = \"#FFFFFF\""),
        };
        foreach ((string key, string input) in newUnits)
            Check.Equal(0, AiToolHandlers.RunUnitIssues(
                    $"lt.Actions.RunStep(\"{key}\", new {{ {input} }});", "/steps/0", "测试", "script.action")
                .Count(), $"{key} 的 RunStep 参数应通过 check");

        List<ActionIssue> badParam = AiToolHandlers.RunUnitIssues(
                "lt.Actions.RunStep(\"screen.findColor\", new { color = \"#FFFFFF\", tolerence = 1 });",
                "/steps/0", "测试", "script.action")
            .ToList();
        Check.True(badParam.Any(issue => issue.Message.Contains("tolerence", StringComparison.Ordinal)),
            "screen.findColor 的拼错参数应报 error：" + string.Join("；", badParam.Select(issue => issue.Message)));

        Check.Equal(0, LtUsage.Check(
                "return lt.Text.Replace(text: \"a\", find: \"b\", replace: \"c\");").Count,
            "全部用具名参数时不应误报缺参数");
        Check.Equal(0, LtUsage.Check(
                "return lt.Files.List(\"dir\", pattern: \"*.md\", recursive: true);").Count,
            "位置 + 具名混用不应误报");

        // 参数名与单元键一样在 check 期判：拼错报 error，行号指到脚本那一行。
        List<ActionIssue> misspelled = AiToolHandlers.RunUnitIssues(
                "var a = 1;\nlt.Actions.RunStep(\"data.calc\", new { a = 1, operaton = \"add\" });",
                "/steps/0", "测试", "script.action")
            .ToList();
        Check.True(misspelled.Count == 1 && misspelled[0].Severity == IssueSeverity.error &&
                   misspelled[0].Line == 2 &&
                   misspelled[0].Message.Contains("没有参数「operaton」", StringComparison.Ordinal),
            "RunStep 的拼错参数应报 error 并带脚本行号：" +
            string.Join("；", misspelled.Select(issue => issue.Message)));

        // 键或参数是变量 / 动态构造：认不出目标，跳过，不误报。
        Check.Equal(0, AiToolHandlers.RunUnitIssues(
                "var k = \"data.calc\";\nvar args = new { a = 1, operaton = \"add\" };\nlt.Actions.RunStep(k, args);",
                "/steps/0", "测试", "script.action").Count(),
            "变量键 / 变量参数应跳过");

        List<ActionIssue> flow = AiToolHandlers.RunUnitIssues(
                "lt.Actions.RunStep(\"flow.parallel\");", "/steps/0", "测试", "script.action")
            .ToList();
        Check.True(flow.Count == 1 && flow[0].Severity == IssueSeverity.error,
            "flow.parallel 应在 check 期报 error");

        List<ActionIssue> groupRun = AiToolHandlers.RunUnitIssues(
                "lt.Actions.RunStep(\"flow.group\");", "/steps/0", "测试", "script.action")
            .ToList();
        Check.True(groupRun.Count == 1 && groupRun[0].Severity == IssueSeverity.error,
            "flow.group 也应在 check 期拒绝单步调用");
    }

    /// <summary>
    /// 脚本动作里的 <c>lt.Actions.RunStep</c>：check 期就查字面量键与参数名，行号指到脚本源码；
    /// 变量 / 动态构造跳过。回执体积守预算。
    /// </summary>
    private static void RunStepCheckPhase()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-runstep-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        using var staging = DraftStore.UseDirectoryForTests(root);
        string? draftId = null;
        try
        {
            Dictionary<string, object?> created = AiToolHandlers.StagingCreate(
                "RunStep 检查", "契约自测", null, "action", null, "script");
            draftId = (string?)created["draftId"];
            if (string.IsNullOrEmpty(draftId))
            {
                Check.Fail("RunStep 检查", "应拿到 draftId");
                return;
            }

            static string Script(string body) => "string Main()\n{\n" + body + "\n}";

            AiToolHandlers.StagingWrite(draftId, Script(
                "    var r = lt.Actions.RunStep(\"data.calcc\", new { a = 1, b = 2 });\n" +
                "    return r[\"text\"].AsText();"));
            Dictionary<string, object?> badKey = AiToolHandlers.StagingCheck(draftId);
            Check.True(UnitRows(badKey).Any(row => row["severity"] is "error" &&
                        ((string)row["message"]!).Contains("不是已注册", StringComparison.Ordinal) &&
                        Convert.ToInt32(row["line"]) == 3),
                "拼错的 RunStep 键应在第 3 行报 error：" + Describe(badKey));
            Check.False((bool)badKey["ok"]!, "拼错的 RunStep 键应让 check.ok=false");

            AiToolHandlers.StagingWrite(draftId, Script(
                "    var r = lt.Actions.RunStep(\"data.calc\", new { a = 1, b = 2, operationn = \"add\" });\n" +
                "    return r[\"text\"].AsText();"));
            Dictionary<string, object?> badParam = AiToolHandlers.StagingCheck(draftId);
            Check.True(UnitRows(badParam).Any(row => row["severity"] is "error" &&
                        ((string)row["message"]!).Contains("「计算」没有参数「operationn」", StringComparison.Ordinal) &&
                        Convert.ToInt32(row["line"]) == 3),
                "拼错的 RunStep 参数名应在第 3 行报 error：" + Describe(badParam));
            Check.False((bool)badParam["ok"]!, "拼错的 RunStep 参数名应让 check.ok=false");

            string errorReceipt = AiToolHandlers.RenderReceipt(badParam);
            Check.True(errorReceipt.Length <= 1500, $"错误 check 回执超过 1,500 字符（{errorReceipt.Length}）");
            Check.Note($"RunStep 错误 check 回执 {errorReceipt.Length}/1500");

            AiToolHandlers.StagingWrite(draftId, Script(
                "    var key = \"data.calc\";\n" +
                "    var args = new { a = 1, b = 2, operationn = \"add\" };\n" +
                "    var r = lt.Actions.RunStep(key, args);\n" +
                "    return r[\"text\"].AsText();"));
            Dictionary<string, object?> dynamic = AiToolHandlers.StagingCheck(draftId);
            Check.Equal(0, UnitRows(dynamic).Count, "变量键 / 变量参数应跳过：" + Describe(dynamic));
            Check.True((bool)dynamic["ok"]!, "动态 RunStep 的 check 应通过：" + Describe(dynamic));

            string cleanReceipt = AiToolHandlers.RenderReceipt(dynamic);
            Check.True(cleanReceipt.Length <= 700, $"干净 check 回执超过 700 字符（{cleanReceipt.Length}）");
            Check.Note($"RunStep 干净 check 回执 {cleanReceipt.Length}/700");

            AiToolHandlers.StagingWrite(draftId, Script(
                "    lt.Actions.RunStep(\"flow.parallel\", new { count = 2 });\n" +
                "    return \"\";"));
            Dictionary<string, object?> flow = AiToolHandlers.StagingCheck(draftId);
            Check.True(UnitRows(flow).Any(row => row["severity"] is "error" && Convert.ToInt32(row["line"]) == 3),
                "flow.parallel 应在 check 期就在第 3 行报 error：" + Describe(flow));
            Check.False((bool)flow["ok"]!, "flow.parallel 不应通过 check");
        }
        finally
        {
            if (draftId != null) DraftStore.Delete(draftId, force: true);
            try { Directory.Delete(root, recursive: true); } catch { /* 临时目录 */ }
        }
    }

    /// <summary>回执里 <c>key = runUnit</c> 的问题行。</summary>
    private static List<Dictionary<string, object?>> UnitRows(Dictionary<string, object?> payload) =>
        payload.TryGetValue("issues", out object? raw) && raw is List<object?> rows
            ? rows.OfType<Dictionary<string, object?>>()
                .Where(row => string.Equals((string?)row["key"], "runUnit", StringComparison.Ordinal))
                .ToList()
            : new List<Dictionary<string, object?>>();

    private static string Describe(Dictionary<string, object?> payload) =>
        string.Join("；", UnitRows(payload).Select(row => (string?)row["message"]));

    private static void Runtime()
    {
        var scope = new VariableScope();
        var services = new MemoryScriptServices(CSharpRunner.CreateTempDirectory());
        try
        {
            var host = new CSharpHost(new ScopeVariableStore(scope), default);
            var context = new CSharpContext(host, services, default);
            var lt = new LtRoot(context);

            Check.Equal("a\\|b<br>c", lt.Text.MarkdownCell(" a|b\nc "), "MarkdownCell 转义");
            Check.Equal("| a | b |", lt.Text.MarkdownRow("a", "b"), "MarkdownRow 拼接");

            string dir = lt.Files.ActionDataDir("selftest");
            Check.True(Directory.Exists(dir), "ActionDataDir 缺失即建");
            Check.True(dir.StartsWith(services.TempDir, StringComparison.OrdinalIgnoreCase),
                "没有资源根时数据目录落临时目录");

            lt.State.Set("lt-suite", "x");
            Check.Equal("x", lt.State.Get("lt-suite").AsText(), "State 与状态动作单元同一张表");
            Check.True(lt.State.Remove("lt-suite"), "State.Remove");
        }
        finally
        {
            CSharpRunner.TryDeleteDirectory(services.TempDir);
        }

        // 单元成员要走动作步骤的同一条管线：放进真实动作里跑一次。
        var program = new ActionProgram { Id = "lt-suite-run" };
        var step = new Step { Unit = "script.action" };
        step.In["source"] = StepArg.FromText("""
            string Main()
            {
                return lt.Data.Calc("add", 2, 3);
            }
            """);
        step.Out["value"] = "result";
        program.Steps.Add(step);

        ActionRunResult result = new ActionEngine().Run(program, new ActionRunOptions());
        Check.True(result.Ok, "lt.Data.Calc 应成功：" + result.Error);
        Check.Equal("5", result.Variables.TryGetValue("result", out Value? value) ? value?.AsText() : "",
            "lt.Data.Calc 输出回写");
    }

    /// <summary>
    /// 数据 / 编码 / 哈希这批类型化成员：映射必须指向已注册单元（参数名等于输入键由 <see cref="SignatureDrift"/> 守），
    /// 再真跑一次，确认它们走的是单元的同一条管线。
    /// </summary>
    private static void DataAndFileUnits()
    {
        (string Domain, string Member, string Unit, string? Operation)[] expected =
        {
            ("Data", "Calc", "data.calc", null),
            ("Data", "Json", "data.json", null),
            ("Data", "JsonEncode", "data.jsonEncode", null),
            ("Data", "Time", "data.time", null),
            ("Text", "Encode", "text.encode", null),
            ("Files", "Hash", "file", "hash"),
            ("Files", "Info", "file", "info"),
            ("Files", "Search", "file", "search"),
            ("Files", "TempPath", "path", "tempPath"),
        };

        foreach ((string domain, string member, string unit, string? operation) in expected)
        {
            LtMemberSpec? spec = LtApiSurface.Find(domain, member);
            Check.True(spec != null, $"成员表缺少 {domain}.{member}");
            Check.Equal(unit, spec?.Unit ?? "", $"{domain}.{member} 应映射 {unit}");
            if (operation != null)
                Check.Equal(operation, spec?.Operation ?? "", $"{domain}.{member} 应映射 {unit}#{operation}");
        }

        var program = new ActionProgram { Id = "lt-suite-data" };
        var step = new Step { Unit = "script.action" };
        step.In["source"] = StepArg.FromText("""
            string Main()
            {
                string file = System.IO.Path.Combine(lt.Files.TempDir, "hash.txt");
                System.IO.File.WriteAllText(file, "abc", new System.Text.UTF8Encoding(false));
                return string.Join("\n",
                    lt.Data.Calc("add", 2, 3),
                    lt.Data.Calc("round", 2.567, digits: 2),
                    lt.Data.Json("{\"a\":[{\"b\":7}]}", "a[0].b").AsText(),
                    lt.Data.Json("{\"a\":1}", "nope").AsText(),
                    lt.Data.JsonEncode(new { name = "表", n = 1 }),
                    lt.Data.Time("yyyy"),
                    lt.Text.Encode("base64", "abc"),
                    lt.Text.Encode("url", "a b"),
                    lt.Text.Encode("html", "<b>"),
                    lt.Files.Hash(file, "md5"),
                    lt.Files.Hash(file, "sha256"),
                    lt.Files.Info(file).Size.ToString(),
                    lt.Files.Search(lt.Files.TempDir, "abc").Count.ToString(),
                    lt.Files.Search(lt.Files.TempDir, "abc")[0].Line.ToString());
            }
            """);
        step.Out["value"] = "result";
        program.Steps.Add(step);

        ActionRunResult result = new ActionEngine().Run(program, new ActionRunOptions());
        Check.True(result.Ok, "类型化数据成员应跑通：" + result.Error);

        string text = result.Variables.TryGetValue("result", out Value? value) ? value?.AsText() ?? "" : "";
        string[] parts = text.Split('\n');
        Check.Equal(14, parts.Length, "应拿到 14 段结果：" + string.Join(" | ", parts));
        if (parts.Length != 14) return;

        Check.Equal("5", parts[0], "Calc(operation = add)");
        Check.Equal("2.57", parts[1], "Calc(operation = round, digits = 2)");
        Check.Equal("7", parts[2], "Json 按 a[0].b 取值");
        Check.Equal("", parts[3], "Json 路径不存在给空值");
        Check.Equal("{\"name\":\"表\",\"n\":1}", parts[4], "JsonEncode 紧凑一行");
        Check.True(int.TryParse(parts[5], out int year) && Math.Abs(year - DateTime.Now.Year) <= 1,
            "Time(format) 给年份：" + parts[5]);
        Check.Equal("YWJj", parts[6], "Encode(operation = base64)");
        Check.Equal("a%20b", parts[7], "Encode(operation = url)");
        Check.Equal("&lt;b&gt;", parts[8], "Encode(operation = html)");
        Check.Equal("900150983cd24fb0d6963f7d28e17f72", parts[9], "Hash(algorithm = md5)");
        Check.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", parts[10],
            "Hash(algorithm = sha256)");
        Check.Equal("3", parts[11], "Info(Size) 读回");
        Check.Equal("1", parts[12], "Search 命中条数");
        Check.Equal("1", parts[13], "Search 行号");

        // 没有动作引擎时（普通权限宿主同一条返回）：两个新成员都要落到 RunUnit，报 precondition。
        var services = new MemoryScriptServices(CSharpRunner.CreateTempDirectory());
        try
        {
            var host = new CSharpHost(new ScopeVariableStore(new VariableScope()), default);
            var context = new CSharpContext(host, services, default);
            var lt = new LtRoot(context);
            bool precondition = false;
            try { lt.Data.Calc("add", 1, 2); }
            catch (ActionException ex) { precondition = ex.Kind == ActionErrorKind.precondition; }
            Check.True(precondition, "没有动作引擎时 lt.Data.Calc 应按 precondition 失败");

            bool infoPrecondition = false, searchPrecondition = false;
            string path = Path.Combine(services.TempDir, "x.txt");
            try { lt.Files.Info(path); }
            catch (ActionException ex) { infoPrecondition = ex.Kind == ActionErrorKind.precondition; }
            try { lt.Files.Search(services.TempDir, "x"); }
            catch (ActionException ex) { searchPrecondition = ex.Kind == ActionErrorKind.precondition; }
            Check.True(infoPrecondition, "没有动作引擎时 lt.Files.Info 应按 precondition 失败");
            Check.True(searchPrecondition, "没有动作引擎时 lt.Files.Search 应按 precondition 失败");
        }
        finally
        {
            CSharpRunner.TryDeleteDirectory(services.TempDir);
        }
    }

    /// <summary>
    /// 速记门面：每个成员对应哪个单元、参数名与顺序、必填项、不能重载；
    /// 返回记录（<see cref="LtNoteContent"/> / <see cref="LtNoteSummary"/>）的字段逐条对上单元输出键。
    /// </summary>
    private static void NotesFacade()
    {
        (string Member, string Operation, string Parameters)[] expected =
        {
            ("List", "list", "category,keyword,limit"),
            ("Get", "get", "target,category"),
            ("Read", "read", "category,filter"),
            ("Write", "write", "body,mode,title,target,category,stamp,images"),
            ("Move", "move", "target,title,category"),
            ("Replace", "replace", "target,body"),
            ("Delete", "delete", "target"),
            ("Open", "open", "target,category"),
        };

        const string Unit = "ltools.note";
        foreach ((string member, string operation, string parameters) in expected)
        {
            LtMemberSpec? spec = LtApiSurface.Find("Notes", member);
            Check.True(spec != null, $"成员表缺少 Notes.{member}");
            Check.Equal(Unit, spec?.Unit ?? "", $"Notes.{member} 应映射 {Unit}");
            Check.Equal(operation, spec?.Operation ?? "", $"Notes.{member} 应映射 {Unit}#{operation}");
            Check.Equal(parameters,
                string.Join(",", spec?.Parameters.Select(parameter => parameter.Name) ?? Array.Empty<string>()),
                $"Notes.{member} 的参数名与顺序应照单元声明");

            Check.True(StepRegistry.Default.TryGet(Unit, out IStepUnit? step), $"{Unit} 应注册");
            OperationSpec? operationSpec = step?.Spec.Operation(operation);
            Check.True(operationSpec != null, $"{Unit} 应声明 {operation} 操作");
            if (operationSpec != null)
            {
                var visible = operationSpec.Inputs.ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (LtParamSpec parameter in spec?.Parameters ?? Array.Empty<LtParamSpec>())
                    Check.True(visible.Contains(parameter.Name),
                        $"Notes.{member} 的参数「{parameter.Name}」应在 {Unit}#{operation} 的输入里");
            }

            Check.Equal(1, typeof(LtNotes)
                    .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                    .Count(method => string.Equals(method.Name, member, StringComparison.Ordinal)),
                $"Notes.{member} 不能有重载");
        }

        AssertRecordFields(typeof(LtNoteContent), "ltools.note", "get", "value");
        Check.Equal("Title,Category,Time,Path,Snippet",
            string.Join(",", typeof(LtNoteSummary).GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Select(property => property.Name)),
            "LtNoteSummary 的字段应是速记列表每项的键");
    }

    /// <summary>记录的字段名 = 单元/操作输出键（按声明顺序，<c>value</c> 是整步结果，不进记录）。</summary>
    private static void AssertRecordFields(Type record, string unit, string? operation, params string[] excluded)
    {
        Check.True(StepRegistry.Default.TryGet(unit, out IStepUnit? step), $"{unit} 应注册");
        if (step == null) return;

        IEnumerable<string> outputKeys = operation == null
            ? step.Spec.Outputs.Select(output => output.Key)
            : step.Spec.Operation(operation)?.Outputs ?? Array.Empty<string>();
        string expected = string.Join(",", outputKeys
            .Where(key => !excluded.Contains(key, StringComparer.OrdinalIgnoreCase))
            .Select(key => key.ToLowerInvariant()));
        string actual = string.Join(",", record
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(property => property.Name.ToLowerInvariant()));
        Check.Equal(expected, actual, $"{record.Name} 的字段应与 {unit} 输出键一致");
    }

    /// <summary>没有动作引擎时，每个成员都必须落到 <c>RunUnit</c> 并按 <c>precondition</c> 失败。</summary>
    private static void NotesWithoutHost()
    {
        var services = new MemoryScriptServices(CSharpRunner.CreateTempDirectory());
        try
        {
            var host = new CSharpHost(new ScopeVariableStore(new VariableScope()), default);
            var context = new CSharpContext(host, services, default);
            var lt = new LtRoot(context);

            (string Member, Func<object?> Call)[] calls =
            {
                ("List", () => lt.Notes.List()),
                ("Get", () => lt.Notes.Get("x")),
                ("Read", () => lt.Notes.Read()),
                ("Write", () => lt.Notes.Write("正文")),
                ("Move", () => lt.Notes.Move("x")),
                ("Replace", () => lt.Notes.Replace("x", "正文")),
                ("Delete", () => lt.Notes.Delete("x")),
                ("Open", () => lt.Notes.Open()),
            };

            foreach ((string member, Func<object?> call) in calls)
            {
                bool precondition = false;
                string detail = "";
                try { call(); }
                catch (ActionException exception)
                {
                    precondition = exception.Kind == ActionErrorKind.precondition;
                    detail = exception.Message;
                }
                catch (Exception exception)
                {
                    detail = exception.GetType().Name + "：" + exception.Message;
                }

                Check.True(precondition, $"没有动作引擎时 Notes.{member} 应按 precondition 失败：{detail}");
            }
        }
        finally
        {
            CSharpRunner.TryDeleteDirectory(services.TempDir);
        }
    }

    /// <summary>
    /// 动作还没有 <c>files/</c> 时，脚本写「动作数据目录」必须按需建出 <c>actions/&lt;id&gt;/files/data</c>，
    /// 不能落到运行结束就清的临时目录（新建脚本动作的模板「写表格到 records.md」就是这条路径）。
    /// </summary>
    private static void ActionDataDirCreatesActionFiles()
    {
        string root = Path.Combine(Path.GetTempPath(),
            "ltools-selftest-datadir-" + Guid.NewGuid().ToString("N")[..8]);
        string anchor = Path.Combine(root, "LTools.json");
        string previous = ActionStore.Anchor;
        const string ActionId = "01j0datadirselftest00000000";

        try
        {
            ActionStore.Anchor = anchor;
            string files = ActionStore.FilesDir(anchor, ActionId);
            Check.Equal(files, ActionStore.FilesDirFor(ActionId),
                "FilesDirFor 只给候选路径，不要求 files/ 已存在");
            Check.False(Directory.Exists(files), "开始前动作没有 files/");

            var program = new ActionProgram { Id = ActionId, Name = "数据目录" };
            var step = new Step { Unit = "script.action" };
            step.In["source"] = StepArg.FromText("""
                string Main()
                {
                    string dir = lt.Files.ActionDataDir();
                    lt.Files.WriteText(System.IO.Path.Combine(dir, "records.md"), "len=18", false);
                    return dir;
                }
                """);
            step.Out["value"] = "dir";
            program.Steps.Add(step);

            ActionRunResult result = new ActionEngine().Run(program, new ActionRunOptions());
            Check.True(result.Ok, "脚本动作应成功：" + result.Error);

            string dir = result.Variables.TryGetValue("dir", out Value? value) ? value?.AsText() ?? "" : "";
            Check.Equal(Path.Combine(files, "data"), dir, "数据目录 = actions/<id>/files/data");
            Check.True(Directory.Exists(files), "没有 files/ 时按需建出");

            string file = Path.Combine(dir, "records.md");
            Check.True(File.Exists(file), "运行结束后文件仍在动作目录");
            Check.Equal("len=18", File.Exists(file) ? File.ReadAllText(file) : "", "写入内容正确");
            Check.Equal(files, ActionStore.ResourceRootFor(ActionId),
                "写完之后 files/ 就是常规运行资源根");
        }
        finally
        {
            ActionStore.Anchor = previous;
            try { Directory.Delete(root, recursive: true); } catch { /* 临时目录 */ }
        }
    }

    private static void StagingScriptShape()
    {
        string? draftId = null;
        try
        {
            Dictionary<string, object?> created = AiToolHandlers.StagingCreate(
                "lt-suite script", "契约自测", null, "action", null, "script");
            draftId = (string?)created["draftId"];
            Check.True(!string.IsNullOrEmpty(draftId), "应拿到 draftId");
            if (string.IsNullOrEmpty(draftId)) return;
            Check.Equal("script", (string?)created["shape"], "staging_create(shape=script) 应回 shape");

            const string source = """
                string Main()
                {
                    return lt.Text.MarkdownCell("a|b");
                }
                """;
            Dictionary<string, object?> written = AiToolHandlers.StagingWrite(draftId, source);
            Check.Equal("script", (string?)written["shape"], "staging_write(脚本体) 应保持脚本形态");

            Dictionary<string, object?> checkedPayload = AiToolHandlers.StagingCheck(draftId);
            Check.Equal("script", (string?)checkedPayload["shape"], "staging_check 应回 shape");
            Check.True(!checkedPayload.ContainsKey("errors"),
                "模板 + 合法 lt 调用不应有 error（干净回执不带 errors）");

            Dictionary<string, object?> broken = AiToolHandlers.StagingWrite(draftId,
                "string Main() { return lt.Seleciton.GetText(); }");
            Check.True(broken != null, "写入错误的 lt 成员");
            Dictionary<string, object?> badCheck = AiToolHandlers.StagingCheck(draftId);
            Check.True(badCheck["ok"] is false, "lt 成员写错时 check 应为 false");
            var errors = ((List<object?>)badCheck["errors"]!).OfType<Dictionary<string, object?>>().ToList();
            Check.True(errors.Any(error => error["blocking"] is true && (int)error["line"]! >= 1),
                "errors[] 应带行列与 blocking");
        }
        finally
        {
            if (draftId != null) DraftStore.Delete(draftId);
        }
    }

    private static void ScriptDocument()
    {
        ActionProgram program = ScriptActionDocument.NewProgram("脚本动作自测");
        Check.Equal(ActionShape.script, ActionShapes.Of(program), "新建脚本动作应是 script 形态");

        string source = ScriptActionDocument.SourceOf(program, null);
        Check.True(source.Contains("lt.Selection.GetText", StringComparison.Ordinal), "模板应读取选区");
        Check.Equal(0, LtUsage.Check(source).Count, "模板里的 lt 调用应全部合法");

        ScriptSignature signature = ScriptSignature.Parse(source);
        Check.True(signature.Ok, "模板签名应合法");
        CSharpCheckResult check = CSharpRunner.Check(signature.Build(source, null), null, null);
        Check.True(check.Ok, "模板应能编译：" + check.Message);

        Check.True(ScriptActionDocument.WriteSource(program, source + "\n// 改过"), "源码应能写回");
        Check.True(ScriptActionDocument.SourceOf(program, null).Contains("改过", StringComparison.Ordinal),
            "写回的源码应读回");

        // 普通步骤不是脚本动作。
        var steps = new ActionProgram();
        steps.Steps.Add(new Step { Unit = "flow.delay" });
        Check.Equal(ActionShape.steps, ActionShapes.Of(steps), "普通步骤应是 steps 形态");
        Check.True(ActionShapes.ScriptStep(steps) == null, "普通步骤没有脚本步骤");

        // 文件优先：sourceFile 有值时窗口只读。
        var fromFile = ScriptActionDocument.NewProgram("来自文件");
        ActionShapes.ScriptStep(fromFile)!.In["sourceFile"] = StepArg.FromText("script.cs");
        Check.True(ScriptActionDocument.IsFromFile(fromFile), "sourceFile 应标成只读");
        Check.False(ScriptActionDocument.WriteSource(fromFile, "不写回去"), "来自文件时不应写回源码");
    }

    private static void GuideShape()
    {
        Dictionary<string, object?> brief = AiToolHandlers.Guide("文本", true);
        Check.Equal("script", (string?)brief["shape"], "数据变换路线应判为 script");
        Check.False(brief.ContainsKey("more"), "brief 只给核心字段，不带隐藏工具目录");

        Dictionary<string, object?> web = AiToolHandlers.Guide("网页", true);
        Check.Equal("script", (string?)web["shape"], "网页自动化新建默认脚本形态");

        // 「带界面的小工具」= 整段脚本自绘窗口；只说「界面」仍走 ui.xaml（默认组合步骤）。
        Dictionary<string, object?> tool = AiToolHandlers.Guide("做个带界面的小工具，脚本实现", true);
        Check.Equal("script", (string?)tool["shape"], "带界面的小工具应按脚本形态");
        Check.True(tool["routes"] is List<Dictionary<string, object?>> toolRoutes &&
                   toolRoutes.Any(route => (string)((Dictionary<string, object?>)route["read"]!)["page"]! ==
                                           "skills/script"),
            "带界面的小工具应给 skills/script 路线");
        Dictionary<string, object?> uiOnly = AiToolHandlers.Guide("界面", true);
        Check.Equal("steps", (string?)uiOnly["shape"], "只说「界面」仍是 ui.xaml 的 steps 形态");

        Dictionary<string, object?> unknown = AiToolHandlers.Guide("完全不存在的任务词", true);
        Check.Equal("script", (string?)unknown["shape"], "没命中路线时仍是默认脚本形态");
        Check.Contains((string)unknown["shapeWhy"]!, "默认脚本", "没命中路线时也应给默认理由");
        Check.Equal(0, ((System.Collections.IList)unknown["routes"]!).Count, "没命中时不给路线");

        Dictionary<string, object?> normal = AiToolHandlers.Guide("文本", false);
        Check.Equal("script", (string?)normal["shape"], "默认也判 script 形态");
        Check.False(normal.ContainsKey("tools"), "工具名单只在 tools/list，guide 不重复列");
        Check.False(normal.ContainsKey("script"), "guide 不再带脚本模板");
        Check.False(normal.ContainsKey("skills"), "guide 不再内联技能表");

        Check.False(normal.ContainsKey("more"), "guide 不再带隐藏工具目录");
        Check.True(normal["routes"] is List<Dictionary<string, object?>> { Count: > 0 }, "命中任务应给路线");
        var routes = (List<Dictionary<string, object?>>)normal["routes"]!;
        Check.True(routes.All(route => route["read"] is Dictionary<string, object?> read &&
                                       read["page"] is string page && page.StartsWith("skills/", StringComparison.Ordinal)),
            "每条路线的 read.page 都应是任务手册");
        Check.True(routes.All(route => route["read"] is Dictionary<string, object?> read &&
                                       read["when"] is string when && when.Length > 0),
            "每条路线的 read.when 都应非空");
    }

    private static void ToolSurface()
    {
        // tools/list 与 tools/call 共用同一份集合：列出来的名字 == 全量工具名，一个不少。
        IReadOnlyList<string> listed = McpServer.ListedToolNames();
        IReadOnlyList<string> all = McpServer.AllToolNames;
        Check.Equal(all.Count, listed.Count,
            $"tools/list 应列出全部工具（实际 {listed.Count} / {all.Count}）");
        Check.Equal(all.Count, listed.Distinct(StringComparer.Ordinal).Count(), "tools/list 不应重名");
        foreach (string name in all)
            Check.True(listed.Contains(name), $"tools/list 缺少 {name}");

        // 会话里真正用到的探索 / 草稿维护工具：普通客户端必须能在 tools/list 看见。
        foreach (string name in new[]
                 {
                     "ltools_screenshot", "ltools_windows_list", "ltools_process_list", "ltools_run_output",
                     "ltools_run_stop", "ltools_staging_list", "ltools_staging_delete", "ltools_ui_preview",
                     "ltools_uia_tree", "ltools_probe", "ltools_health",
                     "ltools_actions_run", "ltools_runs_list", "ltools_run_get", "ltools_runs_history",
                     "ltools_audit_query",
                 })
            Check.True(listed.Contains(name), $"普通客户端要能看见 {name}");

        Check.False(KnowledgePack.KnowledgeRefExists("tools"), "工具名单只有 tools/list 一处，知识包不再有 tools 页");
    }

    /// <summary>
    /// 未知工具的回执要列出最接近的三个名字：agent 把工具名写错（少一个字母 / 拼错）时，
    /// 提示要能把它带到真实工具上，而不是只回一句「未知」。
    /// </summary>
    private static void UnknownToolHint()
    {
        List<string> all = typeof(AiTools).GetMethods()
            .Select(method => method.GetCustomAttribute<McpServerToolAttribute>()?.Name)
            .Where(name => !string.IsNullOrEmpty(name))
            .Select(name => name!)
            .ToList();

        const string wrong = "ltools_staging_editt";
        IReadOnlyList<string> nearest = McpServer.NearestToolNames(wrong);
        Check.Equal(3, nearest.Count, "未知工具提示应给 3 个名字");
        Check.Equal(3, nearest.Distinct(StringComparer.Ordinal).Count(), "提示的三个名字不能重复");
        foreach (string name in nearest)
            Check.True(all.Contains(name), $"提示的名字「{name}」必须是真实工具");

        string text = McpServer.UnknownToolText(wrong);
        Check.Contains(text, wrong, "回执要带上原名字");
        foreach (string name in nearest)
            Check.Contains(text, name, "回执要列出最接近的名字");
        Check.Contains(text, "tools/list", "回执要指到 tools/list");
        Check.False(text.Contains("knowledge", StringComparison.Ordinal),
            "工具名单只在 tools/list：未知工具不再指向 knowledge 页");
        Check.Note(text);
    }

    /// <summary>health 只报环境与运行时，不再重复工具目录与预算数字。</summary>
    private static void HealthReceipt()
    {
        Dictionary<string, object?> health = AiToolHandlers.Health();
        Check.False(health.ContainsKey("toolGroups"), "health 不再列工具目录");
        Check.False(health.ContainsKey("limits"), "health 不再列预算");
        Check.True(health.ContainsKey("environment"), "health 仍要带环境");
        Check.Note($"health {AiToolHandlers.RenderReceipt(health).Length} 字符");
    }
}
