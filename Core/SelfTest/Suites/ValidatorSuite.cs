using LTools.Core.Actions;
using LTools.Core.Ai;
using LTools.Features;

namespace LTools.Core.SelfTest;

/// <summary>
/// 静态校验器：断言「级别 + 位置」，不锁整句文案（文案会随手改，规则不该跟着红）。
/// </summary>
internal static class ValidatorSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("validator", "干净动作零问题", Clean));
        cases.Add(new("validator", "图标 target：仅单步目标类简单动作允许，子动作拦截", TargetIconRules));
        cases.Add(new("validator", "未知动作单元", UnknownUnit));
        cases.Add(new("validator", "输出键拼错", OutKeyTypo));
        cases.Add(new("validator", "当前选项不支持的参数", InvisibleParam));
        cases.Add(new("validator", "枚举参数用变量", EnumFromVariable));
        cases.Add(new("validator", "列表输出写进数字变量", ListIntoNumber));
        cases.Add(new("validator", "模板里的未知变量", UnknownTemplateVariable));
        cases.Add(new("validator", "必填参数缺失", RequiredMissing));
        cases.Add(new("validator", "草稿缺图片是错误", MissingImageDraft));
        cases.Add(new("validator", "编辑器缺图片只是提醒", MissingImageEditor));
        cases.Add(new("validator", "返回只能用在子动作里", ReturnInAction));
        cases.Add(new("validator", "子动作自调用成环", SubActionCycle));
        cases.Add(new("validator", "动作内子动作可被 sub.run 解析", LocalSubActionResolved));
        cases.Add(new("validator", "动作内子动作 id 重复", LocalSubActionDuplicate));
        cases.Add(new("validator", "动作内子动作自调用成环", LocalSubActionCycle));
        cases.Add(new("validator", "重试次数超范围", RetryOutOfRange));
        cases.Add(new("validator", "块步骤上重试给提醒", RetryOnBlock));
        cases.Add(new("validator", "动作级默认值合法通过 / 非法拒绝", StepDefaultsRules));
        cases.Add(new("validator", "步骤显式覆盖的负数与越界", StepOverrideRules));
        cases.Add(new("validator", "有效重试次数用于块步骤与重试条件提醒", EffectiveRetryWarnings));
        cases.Add(new("validator", "超大动作给提醒", LargeAction));
        cases.Add(new("validator", "常驻脚本超时给提醒", ResidentScriptTimeout));
        cases.Add(new("validator", "再次运行策略：仅常驻可设、action 目标有效且不能是常驻 / 自己", ResidentRepeatRules));
        cases.Add(new("validator", "常驻 + 允许并发多实例给 warning 不阻断", ResidentAllowMultipleWarning));
        cases.Add(new("validator", "文件夹参数写成文件路径", FolderParamLooksFile));
        cases.Add(new("validator", "单元自带校验：专属规则与普通单元互不影响", UnitOwnedRules));
        cases.Add(new("validator", "步骤组：空组提醒 / 重试提醒 / out 报错 / 深度 / 并行分支", StepGroupRules));
        cases.Add(new("validator", "并行分支输出：父变量 = 分支变量 的路径 / 重复 / 来源提醒", ParallelOutRules));
        cases.Add(new("validator", "C# 界面代码 / await 的线程权限提示", ScriptThreadRules));
        cases.Add(new("validator", "条件比较方式：保留的可用、旧键报不认识", ConditionOpsRules));
    }

    private static void Clean()
    {
        ActionValidationResult result = Validate(Program(
            Var("v", ValueKind.text),
            Step.Of("flow.set").WithText("name", "v").WithText("value", "hi")));

        Check.True(result.Ok, "干净动作应通过：" + Describe(result));
        Check.Equal(0, result.Issues.Count, "不该有任何问题：" + Describe(result));
    }

    private static void TargetIconRules()
    {
        static ActionProgram TargetProgram(string unit, string operation, string key, string value, string icon = "target")
        {
            var program = new ActionProgram { Name = "目标简单动作", Icon = icon };
            program.Steps.Add(Step.Of(unit).WithText("operation", operation).WithText(key, value));
            return program;
        }

        ActionValidationResult launch = Validate(TargetProgram("app", "launch", "target", @"C:\Tools\app.exe"));
        Check.True(launch.Ok, "单步 app#launch + target 通过：" + Describe(launch));
        Check.False(launch.Issues.Any(i => i.Key == "icon"), "单步启动程序 target 不报 icon 问题");

        ActionValidationResult openFile = Validate(TargetProgram("file", "open", "path", @"C:\Work\a.txt"));
        Check.True(openFile.Ok, "单步 file#open + target 通过：" + Describe(openFile));
        ActionValidationResult openFolder = Validate(TargetProgram("file", "explorerOpen", "path", @"C:\Work"));
        Check.True(openFolder.Ok, "单步 file#explorerOpen + target 通过：" + Describe(openFolder));

        ActionProgram multi = TargetProgram("app", "launch", "target", @"C:\Tools\app.exe");
        multi.Steps.Add(Step.Of("flow.delay").WithText("ms", "1"));
        ActionValidationResult multiResult = Validate(multi);
        ActionIssue? multiIssue = multiResult.Issues.FirstOrDefault(i => i.Key == "icon");
        Check.True(multiIssue != null && multiIssue.Severity == IssueSeverity.error && multiIssue.Path == "/icon",
            "多步动作的 target 在 /icon 报 error：" + Describe(multiResult));
        Check.Contains(multiIssue?.Message, "单步", "文案说明只能用于单步");
        Check.Contains(multiIssue?.Message, "打开文件", "文案列出打开文件");
        Check.Contains(multiIssue?.Message, "打开文件夹", "文案列出打开文件夹");
        Check.Contains(multiIssue?.Message, "启动程序", "文案列出启动程序");
        Check.Contains(multiIssue?.Message, "custom:<sha16>", "文案提示改内置图标或 custom:<sha16>");

        ActionValidationResult runCommand = Validate(TargetProgram("app", "runCommand", "command", "echo hi"));
        Check.True(runCommand.Issues.Any(i => i.Key == "icon" && i.Severity == IssueSeverity.error &&
                                             i.Path == "/icon"),
            "非目标单步 app#runCommand + target 报 /icon error：" + Describe(runCommand));

        ActionValidationResult toast = Validate(TargetProgram("ui.toast", "text", "text", "hi"));
        Check.True(toast.Issues.Any(i => i.Key == "icon" && i.Severity == IssueSeverity.error),
            "其它单步动作 + target 报 icon error：" + Describe(toast));

        var sub = new SubActionDef { Id = "target-sub", Name = "目标子动作", Icon = "target" };
        sub.Steps.Add(Step.Of("app").WithText("operation", "launch").WithText("target", @"C:\Tools\app.exe"));
        ActionValidationResult subResult = ActionValidator.ValidateSubAction(sub);
        Check.True(subResult.Issues.Any(i => i.Key == "icon" && i.Severity == IssueSeverity.error &&
                                             i.Path == "/icon"),
            "子动作不得承载 target：" + Describe(subResult));

        ActionProgram withLocalSub = TargetProgram("app", "launch", "target", @"C:\Tools\app.exe");
        var local = new SubActionDef { Id = "local-sub", Name = "本地子动作", Icon = "target" };
        local.Steps.Add(Step.Of("app").WithText("operation", "launch").WithText("target", @"C:\Tools\app.exe"));
        withLocalSub.SubActions.Add(local);
        ActionValidationResult localResult = Validate(withLocalSub);
        Check.True(localResult.Issues.Any(i => i.Key == "icon" && i.Severity == IssueSeverity.error),
            "动作内子动作也不得承载 target：" + Describe(localResult));

        ActionValidationResult unknown = Validate(TargetProgram("app", "launch", "target", @"C:\Tools\app.exe",
            icon: "no-such-key"));
        Check.False(unknown.Issues.Any(i => i.Key == "icon"), "未知内置键照旧不报错：" + Describe(unknown));
    }

    private static void UnknownUnit()
    {
        ActionValidationResult result = Validate(Program(Step.Of("nope.nothing")));

        Check.False(result.Ok, "未知单元应是错误");
        Check.True(Has(result, IssueSeverity.error, "/steps/0"), "位置应指向那一步：" + Describe(result));

        // 已退役的 ui.web：别只说「未知单元」，要说清现在该用什么。
        ActionValidationResult web = Validate(Program(Step.Of("ui.web")));
        Check.False(web.Ok, "ui.web 已移除，仍是错误");
        Check.Contains(web.Issues.FirstOrDefault(i => i.Severity == IssueSeverity.error)?.Message,
            "ui.xaml", "提示里给出替代：本机界面用 ui.xaml");
    }

    private static void OutKeyTypo()
    {
        ActionValidationResult result = Validate(Program(
            Var("v", ValueKind.text),
            Step.Of("flow.set").WithText("name", "v").WithText("value", "hi").Output("nope", "v")));

        Check.False(result.Ok, "out 键拼错应是错误");
        Check.True(Has(result, IssueSeverity.error, "/out/nope"), "位置应指向 out 键：" + Describe(result));
    }

    private static void InvisibleParam()
    {
        // 默认操作 = click，dx 只在相对移动 / 拖动时生效。
        ActionValidationResult result = Validate(Program(
            Step.Of("mouse").With("dx", StepArg.FromNumber(5))));

        Check.True(result.Ok, "不可见参数只是提醒，不该拦运行：" + Describe(result));
        Check.True(Has(result, IssueSeverity.warning, "/in/dx"), "位置应指向 dx：" + Describe(result));
    }

    private static void EnumFromVariable()
    {
        ActionValidationResult result = Validate(Program(
            Var("op", ValueKind.text),
            Step.Of("mouse").WithVar("operation", "op")));

        Check.False(result.Ok, "枚举用变量应是错误");
        Check.True(Has(result, IssueSeverity.error, "/in/operation"), "位置应指向 operation：" + Describe(result));
    }

    private static void ListIntoNumber()
    {
        ActionValidationResult result = Validate(Program(
            new[] { Var("items", ValueKind.list), Var("n", ValueKind.number) },
            Step.Of("data").WithText("operation", "count").WithVar("list", "items").Output("list", "n")));

        Check.True(result.Ok, "列表写进数字变量只是提醒：" + Describe(result));
        Check.True(Has(result, IssueSeverity.warning, "/out/list"), "位置应指向输出映射：" + Describe(result));
    }

    private static void UnknownTemplateVariable()
    {
        ActionValidationResult result = Validate(Program(
            Var("v", ValueKind.text),
            Step.Of("flow.set").WithText("name", "v").WithText("value", "${nope}")));

        Check.True(result.Ok, "模板里引用未知变量只是提醒（运行时会报错，但静态校验不拦）：" + Describe(result));
        Check.True(Has(result, IssueSeverity.warning, "/in/value"), "位置应指向 value：" + Describe(result));
    }

    private static void RequiredMissing()
    {
        ActionValidationResult result = Validate(Program(Step.Of("flow.set")));

        Check.False(result.Ok, "缺必填参数应是错误");
        Check.True(Has(result, IssueSeverity.error, "/in/name"), "位置应指向 name：" + Describe(result));
    }

    private static void MissingImageDraft()
    {
        ActionValidationResult result = Validate(
            Program(Step.Of("input.clickImage").WithText("image", "files/none.png")),
            resourceRoot: TempResourceRoot(),
            draftCheck: true);

        Check.False(result.Ok, "草稿里的模板图必须存在");
        Check.True(Has(result, IssueSeverity.error, "/in/image"), "位置应指向 image：" + Describe(result));
    }

    private static void MissingImageEditor()
    {
        ActionValidationResult result = Validate(
            Program(Step.Of("input.clickImage").WithText("image", "files/none.png")),
            resourceRoot: TempResourceRoot(),
            draftCheck: false);

        Check.True(result.Ok, "编辑器校验缺图只是提醒：" + Describe(result));
        Check.True(Has(result, IssueSeverity.warning, "/in/image"), "位置应指向 image：" + Describe(result));
    }

    private static void ReturnInAction()
    {
        ActionValidationResult result = Validate(Program(Step.Of("flow.return")));

        Check.False(result.Ok, "动作里用返回应是错误：" + Describe(result));
    }

    private static void SubActionCycle()
    {
        var def = new SubActionDef { Id = "self1", Name = "自调用" };
        def.Steps.Add(Step.Of("sub.run").WithText("subAction", "self1"));

        ActionValidationResult result = ActionValidator.ValidateSubAction(def);

        Check.False(result.Ok, "子动作调用自己应是错误：" + Describe(result));
    }

    private static void LocalSubActionResolved()
    {
        var local = new SubActionDef { Id = "print", Name = "打印" };
        local.Variables.Add(Var("x", ValueKind.text));
        local.Steps.Add(Step.Of("flow.set").WithText("name", "x").WithText("value", "1"));

        var program = Program(Step.Of("sub.run").WithText("subAction", "print"));
        program.SubActions.Add(local);

        ActionValidationResult result = ActionValidator.Validate(program);

        Check.True(result.Ok, "本地子动作应能被 sub.run 解析：" + Describe(result));
    }

    private static void LocalSubActionDuplicate()
    {
        var first = new SubActionDef { Id = "print", Name = "打印一" };
        first.Steps.Add(Step.Of("flow.set").WithText("name", "x").WithText("value", "1"));
        first.Variables.Add(Var("x", ValueKind.text));

        var second = new SubActionDef { Id = "print", Name = "打印二" };
        second.Steps.Add(Step.Of("flow.set").WithText("name", "y").WithText("value", "2"));
        second.Variables.Add(Var("y", ValueKind.text));

        var program = Program();
        program.SubActions.Add(first);
        program.SubActions.Add(second);

        ActionValidationResult result = ActionValidator.Validate(program);

        Check.False(result.Ok, "本地子动作 id 重复应是错误：" + Describe(result));
        Check.True(Has(result, IssueSeverity.error, "/subActions"), "位置应指向 subActions：" + Describe(result));
    }

    private static void LocalSubActionCycle()
    {
        var local = new SubActionDef { Id = "loop", Name = "本地递归" };
        local.Steps.Add(Step.Of("sub.run").WithText("subAction", "loop"));

        var program = Program();
        program.SubActions.Add(local);

        ActionValidationResult result = ActionValidator.Validate(program);

        Check.False(result.Ok, "本地子动作自调用应是错误：" + Describe(result));
    }

    private static void RetryOutOfRange()
    {
        Step tooMany = Step.Of("flow.set").WithText("name", "v").WithText("value", "1");
        tooMany.Retry = Step.MaxRetry + 1;

        ActionValidationResult result = Validate(Program(Var("v", ValueKind.text), tooMany));

        Check.False(result.Ok, "重试次数超上限应是错误：" + Describe(result));
        Check.True(Has(result, IssueSeverity.error, "/steps/0"), "位置应指向那一步：" + Describe(result));

        Step negative = Step.Of("flow.set").WithText("name", "v").WithText("value", "1");
        negative.RetryDelayMs = -1;

        ActionValidationResult badDelay = Validate(Program(Var("v", ValueKind.text), negative));

        Check.False(badDelay.Ok, "负的重试间隔应是错误：" + Describe(badDelay));
    }

    private static void RetryOnBlock()
    {
        Step loop = Step.Of("flow.repeat").With("count", StepArg.FromNumber(2));
        loop.Retry = 1;
        loop.Body.Add(Step.Of("flow.set").WithText("name", "v").WithText("value", "1"));

        ActionValidationResult result = Validate(Program(Var("v", ValueKind.text), loop));

        Check.True(result.Ok, "块步骤上重试只是提醒，不该拦：" + Describe(result));
        Check.True(Has(result, IssueSeverity.warning, "/steps/0"), "位置应指向那一步：" + Describe(result));
    }

    private static void StepDefaultsRules()
    {
        ActionProgram ok = Program(Step.Of("flow.set").WithText("name", "v").WithText("value", "1"));
        ok.Variables.Add(Var("v", ValueKind.text));
        ok.StepDefaults.OnFail = FailMode.@continue;
        ok.StepDefaults.DelayMs = 100;
        ok.StepDefaults.Retry = 2;
        ok.StepDefaults.RetryDelayMs = 500;

        ActionValidationResult accepted = Validate(ok);
        Check.True(accepted.Ok, "合法的动作级默认值应通过：" + Describe(accepted));
        Check.Equal(0, accepted.Issues.Count, "普通步骤跟随动作默认不该报警：" + Describe(accepted));

        ActionProgram bad = Program(Step.Of("flow.set").WithText("name", "v").WithText("value", "1"));
        bad.Variables.Add(Var("v", ValueKind.text));
        bad.StepDefaults.DelayMs = -1;
        bad.StepDefaults.Retry = Step.MaxRetry + 1;
        bad.StepDefaults.RetryDelayMs = -5;

        ActionValidationResult rejected = Validate(bad);
        Check.False(rejected.Ok, "非法的动作级默认值应是错误");
        Check.True(Has(rejected, IssueSeverity.error, "/stepDefaults/delayMs"), "负等待报 /stepDefaults/delayMs");
        Check.True(Has(rejected, IssueSeverity.error, "/stepDefaults/retry"), "重试越界报 /stepDefaults/retry");
        Check.True(Has(rejected, IssueSeverity.error, "/stepDefaults/retryDelayMs"), "负间隔报 /stepDefaults/retryDelayMs");
        Check.True(rejected.Issues.Any(i => i.Path.StartsWith("/stepDefaults", StringComparison.Ordinal)
                                            && i.Label == "步骤默认选项"),
            "动作级默认问题应标「步骤默认选项」");

        ActionProgram negative = Program(Step.Of("flow.set").WithText("name", "v").WithText("value", "1"));
        negative.Variables.Add(Var("v", ValueKind.text));
        negative.StepDefaults.Retry = -1;
        ActionValidationResult negResult = Validate(negative);
        Check.False(negResult.Ok, "动作级默认重试不能为负");
        Check.True(Has(negResult, IssueSeverity.error, "/stepDefaults/retry"), "负重试报 /stepDefaults/retry");
    }

    private static void StepOverrideRules()
    {
        Step step = Step.Of("flow.set").WithText("name", "v").WithText("value", "1");
        step.DelayMs = -10;
        ActionValidationResult delayResult = Validate(Program(Var("v", ValueKind.text), step));
        Check.False(delayResult.Ok, "步骤显式负等待应是错误：" + Describe(delayResult));
        Check.True(delayResult.Issues.Any(i => i.Path == "/steps/0" && i.Key == "delayMs"
                                               && i.Severity == IssueSeverity.error),
            "负等待问题应指向步骤 delayMs");

        Step negativeRetry = Step.Of("flow.set").WithText("name", "v").WithText("value", "1");
        negativeRetry.Retry = -2;
        ActionValidationResult retryResult = Validate(Program(Var("v", ValueKind.text), negativeRetry));
        Check.False(retryResult.Ok, "步骤显式负重试应是错误");
        Check.True(retryResult.Issues.Any(i => i.Path == "/steps/0" && i.Key == "retry"), "负重试指向 retry");

        Step zeroExplicit = Step.Of("flow.set").WithText("name", "v").WithText("value", "1");
        zeroExplicit.DelayMs = 0;
        ActionValidationResult zeroResult = Validate(Program(Var("v", ValueKind.text), zeroExplicit));
        Check.True(zeroResult.Ok, "显式 0 等待合法：" + Describe(zeroResult));
    }

    private static void EffectiveRetryWarnings()
    {
        ActionProgram program = Program(Step.Of("flow.set").WithText("name", "v").WithText("value", "1"));
        program.Variables.Add(Var("v", ValueKind.text));
        program.StepDefaults.Retry = 2;
        program.Steps[0].RetryOn = "notFound";

        ActionValidationResult follow = Validate(program);
        Check.True(follow.Ok, "动作级默认重试生效时不该有错误：" + Describe(follow));
        Check.False(follow.Issues.Any(i => i.Path.StartsWith("/steps/0", StringComparison.Ordinal)
                                           && i.Key == "retryOn"),
            "有效重试次数来自动作默认时，不提醒「重试次数是 0」：" + Describe(follow));

        program.StepDefaults.Retry = 0;
        ActionValidationResult noRetry = Validate(program);
        Check.True(noRetry.Ok, "重试条件缺次数只是提醒：" + Describe(noRetry));
        Check.True(Has(noRetry, IssueSeverity.warning, "/steps/0"), "有效重试 0 时提醒重试条件无效");

        Step loop = Step.Of("flow.repeat").With("count", StepArg.FromNumber(1));
        loop.Body.Add(Step.Of("flow.set").WithText("name", "v").WithText("value", "1"));
        ActionProgram block = Program(Var("v", ValueKind.text), loop);
        block.StepDefaults.Retry = 1;

        ActionValidationResult inheritedBlock = Validate(block);
        Check.True(inheritedBlock.Ok, "块步骤继承重试只是提醒：" + Describe(inheritedBlock));
        Check.True(inheritedBlock.Issues.Any(i => i.Path == "/steps/0" && i.Key == "retry"
                                                  && i.Severity == IssueSeverity.warning),
            "有效重试次数来自动作默认时提醒块步骤重试");

        loop.Retry = 0;
        ActionValidationResult overriddenBlock = Validate(block);
        Check.False(overriddenBlock.Issues.Any(i => i.Path == "/steps/0" && i.Key == "retry"
                                                    && i.Severity == IssueSeverity.warning),
            "步骤显式重试 0 覆盖动作默认后不再提醒块步骤重试：" + Describe(overriddenBlock));
    }

    private static void LargeAction()
    {
        var program = new ActionProgram { Name = "大动作" };
        program.Variables.Add(Var("v", ValueKind.text));
        for (int i = 0; i < 501; i++)
            program.Steps.Add(Step.Of("flow.set").WithText("name", "v").WithText("value", "x"));

        ActionValidationResult result = ActionValidator.Validate(program);

        Check.Equal(0, result.Errors, "501 步本身不该是错误：" + Describe(result));
        Check.True(result.Warnings >= 1, "501 步应给一条提醒：" + Describe(result));
    }

    private static void ResidentScriptTimeout()
    {
        Step script = Step.Of("script.csharp")
            .WithText("code", "return 1;")
            .With("timeoutMs", StepArg.FromNumber(60_000));

        var program = new ActionProgram { Name = "常驻脚本", Resident = true };
        program.Steps.Add(script);

        ActionValidationResult result = Validate(program);
        Check.True(result.Ok, "只是提醒，不该拦运行：" + Describe(result));
        Check.True(Has(result, IssueSeverity.warning, "/steps/0/in/timeoutMs"),
            "位置应指向 timeoutMs：" + Describe(result));

        var unlimited = new ActionProgram { Name = "常驻脚本（不限时）", Resident = true };
        unlimited.Steps.Add(Step.Of("script.csharp")
            .WithText("code", "return 1;")
            .With("timeoutMs", StepArg.FromNumber(-1)));

        ActionValidationResult ok = Validate(unlimited);
        Check.False(Has(ok, IssueSeverity.warning, "/in/timeoutMs"),
            "超时 -1 不该再提醒：" + Describe(ok));
    }

    /// <summary>AI 常把「起始目录」写成完整目标文件：只提醒，运行时会拆成父目录 + 文件名。</summary>
    private static void FolderParamLooksFile()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-selftest", "folder-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(root);
            string target = Path.Combine(root, "报表.xlsx").Replace('\\', '/');

            ActionValidationResult result = Validate(Program(
                Step.Of("file").WithText("operation", "select").WithText("kind", "saveFile").WithText("initialDir", target)));

            Check.True(result.Ok, "只是提醒，不该拦运行：" + Describe(result));
            Check.True(Has(result, IssueSeverity.warning, "/in/initialDir"),
                "位置应指向 initialDir：" + Describe(result));

            ActionValidationResult folder = Validate(Program(
                Step.Of("file").WithText("operation", "select").WithText("kind", "saveFile")
                    .WithText("initialDir", root.Replace('\\', '/'))));
            Check.False(Has(folder, IssueSeverity.warning, "/in/initialDir"),
                "真正的目录不该提醒：" + Describe(folder));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* 文件可能还被占用 */ }
        }
    }

    // ============ 工具 ============

    /// <summary>WPF / WinForms 代码不能留在提权进程；background + await + lt.Actions.CallSub 给提醒。</summary>
    private static void ScriptThreadRules()
    {
        ActionValidationResult ui = Validate(Program(Step.Of("script.csharp")
            .WithText("code", "var w = new System.Windows.Window();")
            .WithText("permission", "inherit")));
        Check.True(Has(ui, IssueSeverity.error, "/steps/0/in/permission"),
            "WPF + inherit 应报错：" + Describe(ui));

        ActionValidationResult awaitCall = Validate(Program(Step.Of("script.csharp")
            .WithText("code", "await Task.Delay(1); lt.Actions.CallSub(\"x\");")));
        Check.True(Has(awaitCall, IssueSeverity.warning, "/steps/0/in/thread"),
            "await + lt.Actions.CallSub 应提醒线程：" + Describe(awaitCall));

        ActionValidationResult plain = Validate(Program(Step.Of("script.csharp")
            .WithText("code", "return 1;")));
        Check.Equal(0, plain.Issues.Count, "普通脚本不该被线程规则打扰：" + Describe(plain));
    }

    /// <summary>
    /// 专属规则跟着单元走：返回 / 宏 / 条件循环 / 常驻脚本各由自己报；普通单元不受影响。
    /// </summary>
    private static void UnitOwnedRules()
    {
        ActionValidationResult clean = Validate(Program(
            Step.Of("flow.set").WithText("name", "v").WithText("value", "x")));
        Check.Equal(0, clean.Issues.Count, "普通单元不该被专属规则波及：" + Describe(clean));

        ActionValidationResult topReturn = Validate(Program(Step.Of("flow.return")));
        Check.True(Has(topReturn, IssueSeverity.error, "/steps/0"),
            "动作里用「返回」应报错：" + Describe(topReturn));

        ActionValidationResult macro = Validate(Program(Step.Of("input.macro")));
        Check.True(Has(macro, IssueSeverity.error, "/steps/0/in/data"),
            "没有录制数据应报错：" + Describe(macro));

        ActionValidationResult loop = Validate(Program(Step.Of("flow.while")));
        Check.True(Has(loop, IssueSeverity.warning, "/steps/0"),
            "条件循环应给无界提醒：" + Describe(loop));

        var resident = Program(Step.Of("script.csharp")
            .WithText("code", "1;")
            .With("timeoutMs", StepArg.FromNumber(500)));
        resident.Resident = true;
        ActionValidationResult script = Validate(resident);
        Check.True(Has(script, IssueSeverity.warning, "/steps/0/in/timeoutMs"),
            "常驻脚本有限超时应提醒：" + Describe(script));
    }

    private static void ConditionOpsRules()
    {
        foreach (string op in FlowUnits.Compare.Ops)
        {
            Step step = Step.Of("flow.if");
            step.When.Rows.Add(FlowUnits.Compare.NeedsRight(op)
                ? ConditionRow.Of(StepArg.FromVar("v"), op, StepArg.FromText("x"))
                : ConditionRow.Of(StepArg.FromVar("v"), op));
            ActionValidationResult result = Validate(Program(Var("v", ValueKind.text), step));
            Check.Equal(0, result.Issues.Count(i => i.Path.StartsWith("/steps/0/when/rows/0", StringComparison.Ordinal)),
                $"保留的比较方式「{op}」应通过校验：" + Describe(result));
        }

        foreach (string retired in new[] { "found", "notFound", "active", "notActive" })
        {
            Step step = Step.Of("flow.if");
            step.When.Rows.Add(ConditionRow.Of(StepArg.FromVar("v"), retired, StepArg.FromText("x")));
            ActionValidationResult result = Validate(Program(Var("v", ValueKind.text), step));
            ActionIssue? issue = result.Issues.FirstOrDefault(i => i.Path == "/steps/0/when/rows/0/op");
            Check.True(issue != null && issue.Severity == IssueSeverity.error,
                $"旧比较方式「{retired}」应报错：" + Describe(result));
            if (issue == null) continue;
            Check.Contains(issue.Message, "不认识", $"旧比较方式「{retired}」提示不认识");
            Check.Contains(issue.Message, "可用：", $"旧比较方式「{retired}」列出可选项");
            string candidates = issue.Message[(issue.Message.IndexOf("可用：", StringComparison.Ordinal) + 3)..];
            Check.Contains(issue.Message, "isTrue", $"旧比较方式「{retired}」候选里有 isTrue");
            Check.Contains(issue.Message, "isFalse", $"旧比较方式「{retired}」候选里有 isFalse");
            Check.False(candidates.Contains(retired, StringComparison.Ordinal),
                $"旧比较方式「{retired}」不再出现在候选里");
        }
    }

    /// <summary>步骤组：空组只提醒、重试提醒覆盖步骤组、out 按普通块报错、嵌套深度与并行分支后代扫描不变。</summary>
    private static void StepGroupRules()
    {
        ActionValidationResult empty = Validate(Program(Step.Of("flow.group")));
        Check.True(empty.Ok, "空步骤组允许通过：" + Describe(empty));
        Check.True(Has(empty, IssueSeverity.warning, "/steps/0"), "空步骤组给 warning：" + Describe(empty));
        Check.True(empty.Issues.Any(i => i.Severity == IssueSeverity.warning
                                         && i.Message.Contains("空", StringComparison.Ordinal)),
            "空组说明写明空组只占位：" + Describe(empty));

        Step cleanGroup = Step.Of("flow.group").WithText("title", "准备");
        cleanGroup.Body.Add(Step.Of("flow.set").WithText("name", "v").WithText("value", "1"));
        ActionValidationResult clean = Validate(Program(Var("v", ValueKind.text), cleanGroup));
        Check.True(clean.Ok, "非空步骤组通过：" + Describe(clean));
        Check.Equal(0, clean.Issues.Count, "非空步骤组不该有警告：" + Describe(clean));

        Step retryGroup = Step.Of("flow.group");
        retryGroup.Retry = 1;
        retryGroup.Body.Add(Step.Of("flow.set").WithText("name", "v").WithText("value", "1"));
        ActionValidationResult retry = Validate(Program(Var("v", ValueKind.text), retryGroup));
        Check.True(retry.Ok, "步骤组重试只是提醒：" + Describe(retry));
        Check.True(retry.Issues.Any(i => i.Severity == IssueSeverity.warning
                                         && i.Path == "/steps/0"
                                         && i.Key == "retry"
                                         && i.Message.Contains("步骤组", StringComparison.Ordinal)),
            "块步骤重试提醒覆盖步骤组：" + Describe(retry));

        Step stray = Step.Of("flow.group");
        stray.Then.Add(Step.Of("flow.delay"));
        ActionValidationResult strayResult = Validate(Program(stray));
        Check.False(strayResult.Ok, "步骤组带 then 是错误");
        Check.True(Has(strayResult, IssueSeverity.error, "/steps/0"), "错误挂在步骤组上：" + Describe(strayResult));

        // 同步步骤组仍允许控制信号穿透。
        Step syncStop = Step.Of("flow.group");
        syncStop.Body.Add(Step.Of("flow.stop"));
        ActionValidationResult syncStopResult = Validate(Program(syncStop));
        Check.Equal(0, syncStopResult.Errors, "同步步骤组里的控制信号不该报 error：" + Describe(syncStopResult));

        // 异步步骤组：普通组体合法；控制信号在整棵子树里都拦。
        Step asyncOk = Step.Of("flow.group").WithText("title", "后台").With("async", StepArg.FromBool(true));
        asyncOk.Body.Add(Step.Of("flow.set").WithText("name", "v").WithText("value", "1"));
        ActionValidationResult asyncOkResult = Validate(Program(Var("v", ValueKind.text), asyncOk));
        Check.True(asyncOkResult.Ok && asyncOkResult.Issues.Count == 0,
            "普通异步步骤组零问题：" + Describe(asyncOkResult));

        foreach (string control in new[] { "flow.break", "flow.continue", "flow.return", "flow.stop" })
        {
            Step asyncBad = Step.Of("flow.group").With("async", StepArg.FromBool(true));
            Step inner = Step.Of("flow.group");
            inner.Body.Add(Step.Of(control));
            asyncBad.Body.Add(inner);
            ActionValidationResult badResult = Validate(Program(asyncBad));
            Check.True(badResult.Issues.Any(i => i.Severity == IssueSeverity.error
                                                 && i.Path == "/steps/0"
                                                 && i.Message.Contains("异步步骤组", StringComparison.Ordinal)),
                $"异步组后代里的 {control} 应报 error：" + Describe(badResult));
        }

        Step asyncRetry = Step.Of("flow.group").With("async", StepArg.FromBool(true));
        asyncRetry.Retry = 1;
        asyncRetry.Body.Add(Step.Of("flow.set").WithText("name", "v").WithText("value", "1"));
        ActionValidationResult asyncRetryResult = Validate(Program(Var("v", ValueKind.text), asyncRetry));
        Check.True(asyncRetryResult.Ok, "异步组重试只是提醒：" + Describe(asyncRetryResult));
        Check.True(asyncRetryResult.Issues.Any(i => i.Severity == IssueSeverity.warning
                                                    && i.Path == "/steps/0"
                                                    && i.Key == "retry"
                                                    && i.Message.Contains("只重试启动", StringComparison.Ordinal)),
            "异步组重试提醒说明只重试启动：" + Describe(asyncRetryResult));

        Step asyncContinue = Step.Of("flow.group").With("async", StepArg.FromBool(true));
        asyncContinue.OnFail = FailMode.@continue;
        asyncContinue.Body.Add(Step.Of("flow.set").WithText("name", "v").WithText("value", "1"));
        ActionValidationResult asyncContinueResult = Validate(Program(Var("v", ValueKind.text), asyncContinue));
        Check.True(asyncContinueResult.Ok, "异步组失败继续只是提醒：" + Describe(asyncContinueResult));
        Check.True(asyncContinueResult.Issues.Any(i => i.Severity == IssueSeverity.warning
                                                       && i.Path == "/steps/0"
                                                       && i.Message.Contains("只忽略启动失败", StringComparison.Ordinal)),
            "异步组失败继续提醒说明只忽略启动失败：" + Describe(asyncContinueResult));

        Step asyncVar = Step.Of("flow.group").WithVar("async", "flag");
        asyncVar.Body.Add(Step.Of("flow.stop"));
        ActionValidationResult asyncVarResult = Validate(Program(Var("flag", ValueKind.@bool), asyncVar));
        Check.True(asyncVarResult.Ok, "变量开关不做静态 control 错误：" + Describe(asyncVarResult));
        Check.True(asyncVarResult.Issues.Any(i => i.Severity == IssueSeverity.warning
                                                  && i.Path == "/steps/0"
                                                  && i.Message.Contains("变量", StringComparison.Ordinal)),
            "变量开关 + 控制信号给保守提醒：" + Describe(asyncVarResult));

        Step badOut = Step.Of("flow.group");
        badOut.Body.Add(Step.Of("flow.delay"));
        badOut.Output("bogus", "v");
        ActionValidationResult outResult = Validate(Program(badOut));
        Check.False(outResult.Ok, "步骤组写不存在的 out 是错误");
        Check.True(Has(outResult, IssueSeverity.error, "/steps/0/out/bogus"), "out 错误路径：" + Describe(outResult));

        // 嵌套深度沿用 DeepNesting = 8：第 9 层起给 warning，不拦运行。
        Step root = Step.Of("flow.group");
        Step cursor = root;
        for (int i = 0; i < 8; i++)
        {
            var inner = Step.Of("flow.group");
            cursor.Body.Add(inner);
            cursor = inner;
        }
        cursor.Body.Add(Step.Of("flow.delay"));
        ActionValidationResult deep = Validate(Program(root));
        Check.Equal(0, deep.Errors, "嵌套深的步骤组不该报 error：" + Describe(deep));
        Check.True(deep.Issues.Any(i => i.Severity == IssueSeverity.warning
                                        && i.Message.Contains("嵌套层数较深", StringComparison.Ordinal)
                                        && i.Message.Contains("第 9 层", StringComparison.Ordinal)),
            "深度超过 8 层给 warning：" + Describe(deep));

        // 并行分支里允许步骤组；控制信号按后代扫描，组里的 continue 仍被拦。
        Step parallelOk = Step.Of("flow.parallel");
        var okBranch = new ParallelBranch { Name = "组" };
        Step okGroup = Step.Of("flow.group");
        okGroup.Body.Add(Step.Of("flow.delay"));
        okBranch.Steps.Add(okGroup);
        parallelOk.Branches.Add(okBranch);
        ActionValidationResult branchOk = Validate(Program(parallelOk));
        Check.Equal(0, branchOk.Errors, "并行分支内可用步骤组：" + Describe(branchOk));

        Step parallelBad = Step.Of("flow.parallel");
        var badBranch = new ParallelBranch { Name = "组" };
        Step signalGroup = Step.Of("flow.group");
        signalGroup.Body.Add(Step.Of("flow.continue"));
        badBranch.Steps.Add(signalGroup);
        parallelBad.Branches.Add(badBranch);
        ActionValidationResult branchBad = Validate(Program(parallelBad));
        Check.True(branchBad.Issues.Any(i => i.Severity == IssueSeverity.error
                                             && i.Path.StartsWith("/steps/0/branches/1", StringComparison.Ordinal)
                                             && i.Message.Contains("继续下一次", StringComparison.Ordinal)),
            "组内控制信号按后代扫描仍被并行分支规则拦住：" + Describe(branchBad));

        // 并行分支里的异步组：普通组体合法；带控制信号时并行与异步两条规则都报。
        Step parallelAsync = Step.Of("flow.parallel");
        var asyncBranch = new ParallelBranch { Name = "异步组" };
        Step asyncInBranch = Step.Of("flow.group").With("async", StepArg.FromBool(true));
        asyncInBranch.Body.Add(Step.Of("flow.delay"));
        asyncBranch.Steps.Add(asyncInBranch);
        parallelAsync.Branches.Add(asyncBranch);
        ActionValidationResult branchAsyncOk = Validate(Program(parallelAsync));
        Check.Equal(0, branchAsyncOk.Errors, "并行分支内可用普通异步步骤组：" + Describe(branchAsyncOk));

        Step parallelAsyncBad = Step.Of("flow.parallel");
        var asyncBadBranch = new ParallelBranch { Name = "异步组" };
        Step asyncBadInBranch = Step.Of("flow.group").With("async", StepArg.FromBool(true));
        asyncBadInBranch.Body.Add(Step.Of("flow.break"));
        asyncBadBranch.Steps.Add(asyncBadInBranch);
        parallelAsyncBad.Branches.Add(asyncBadBranch);
        ActionValidationResult branchAsyncBad = Validate(Program(parallelAsyncBad));
        Check.True(branchAsyncBad.Issues.Any(i => i.Severity == IssueSeverity.error
                                                  && i.Path.StartsWith("/steps/0/branches/1", StringComparison.Ordinal)
                                                  && i.Message.Contains("跳出循环", StringComparison.Ordinal)),
            "并行分支仍按后代扫描拦住异步组里的控制信号：" + Describe(branchAsyncBad));
        Check.True(branchAsyncBad.Issues.Any(i => i.Severity == IssueSeverity.error
                                                  && i.Path == "/steps/0/branches/1/0"
                                                  && i.Message.Contains("异步步骤组", StringComparison.Ordinal)),
            "异步组自身也报控制信号 error：" + Describe(branchAsyncBad));
    }

    /// <summary>并行分支输出：键 = 父变量、值 = 分支变量；错误与警告都挂在父变量路径并写明方向。</summary>
    private static void ParallelOutRules()
    {
        static ParallelBranch Branch(string name, string parent, string source)
        {
            var branch = new ParallelBranch { Name = name };
            branch.Out[parent] = source;
            branch.Steps.Add(Step.Of("flow.delay").WithText("ms", "1"));
            return branch;
        }

        Step valid = Step.Of("flow.parallel");
        ParallelBranch okBranch = Branch("A", "savedToken", "token");
        okBranch.Steps.Add(Step.Of("flow.set").WithText("name", "token").WithText("value", "x"));
        valid.Branches.Add(okBranch);
        ActionValidationResult ok = Validate(Program(Var("savedToken", ValueKind.text), valid));
        Check.True(ok.Ok && ok.Issues.Count == 0,
            "父变量 = 分支变量且来源写过：零问题：" + Describe(ok));

        Step emptySource = Step.Of("flow.parallel");
        emptySource.Branches.Add(Branch("A", "savedToken", ""));
        ActionValidationResult empty = Validate(Program(Var("savedToken", ValueKind.text), emptySource));
        Check.True(Has(empty, IssueSeverity.error, "/steps/0/branches/1/out/savedToken"),
            "空来源报在父变量路径：" + Describe(empty));
        Check.True(empty.Issues.Any(i => i.Severity == IssueSeverity.error
                                         && i.Message.Contains("父变量 = 分支变量", StringComparison.Ordinal)),
            "空来源错误写明父变量 = 分支变量：" + Describe(empty));

        Step duplicate = Step.Of("flow.parallel");
        duplicate.Branches.Add(Branch("A", "savedToken", "token"));
        duplicate.Branches.Add(Branch("B", "savedToken", "token"));
        ActionValidationResult dup = Validate(Program(Var("savedToken", ValueKind.text), duplicate));
        Check.True(dup.Issues.Any(i => i.Severity == IssueSeverity.error
                                       && i.Path == "/steps/0/branches/2/out/savedToken"
                                       && i.Message.Contains("父变量「savedToken」", StringComparison.Ordinal)),
            "两支写同一父变量按键比较并报在第二支路径：" + Describe(dup));

        Step ownConflict = Step.Of("flow.parallel");
        ownConflict.Out["state"] = "savedToken";
        ownConflict.Branches.Add(Branch("A", "savedToken", "token"));
        ActionValidationResult own = Validate(Program(Var("savedToken", ValueKind.text), ownConflict));
        Check.True(Has(own, IssueSeverity.error, "/steps/0/branches/1/out/savedToken"),
            "步骤自身 out 与分支父变量冲突报在分支路径：" + Describe(own));

        Step typo = Step.Of("flow.parallel");
        typo.Branches.Add(Branch("A", "savedToken", "missing"));
        ActionValidationResult warning = Validate(Program(Var("savedToken", ValueKind.text), typo));
        Check.True(warning.Issues.Any(i => i.Severity == IssueSeverity.warning
                                           && i.Path == "/steps/0/branches/1/out/savedToken"
                                           && i.Message.Contains("分支变量「missing」", StringComparison.Ordinal)
                                           && i.Message.Contains("父变量 = 分支变量", StringComparison.Ordinal)),
            "来源不是这一支写过的变量：按值检查并报在父变量路径：" + Describe(warning));
    }

    private static void ResidentAllowMultipleWarning()
    {
        ActionProgram nonresident = Program(Step.Of("flow.set").WithText("name", "v").WithText("value", "1"));
        nonresident.AllowMultipleInstances = true;
        ActionValidationResult ok = Validate(nonresident);
        Check.True(ok.Ok, "普通动作允许并发多实例不报错");
        Check.False(ok.Issues.Any(i => i.Path == "/allowMultipleInstances"),
            "普通动作允许并发多实例不警告：" + Describe(ok));

        nonresident.Resident = true;
        ActionValidationResult conflict = Validate(nonresident);
        Check.True(conflict.Ok, "常驻 + 允许并发多实例仍是 warning，不阻断");
        Check.True(conflict.Issues.Any(i => i.Severity == IssueSeverity.warning
                                            && i.Path == "/allowMultipleInstances"
                                            && i.Message.Contains("常驻", StringComparison.Ordinal)
                                            && i.Message.Contains("单实例", StringComparison.Ordinal)),
            "常驻 + 允许并发多实例给 warning 并说明固定单实例：" + Describe(conflict));
    }

    /// <summary>再次运行策略：非常驻非 notify 报错；action 目标必填且为存在的普通非自身动作；非 action 带目标报错。</summary>
    private static void ResidentRepeatRules()
    {
        const string normalId = "selftest-repeat-normal";
        const string residentId = "selftest-repeat-resident";
        const string selfId = "selftest-repeat-self";
        try
        {
            ActionRegistry.Register(new ActionDto
            {
                Id = normalId,
                Name = "普通目标",
                Program = new ActionProgram { Id = normalId, Name = "普通目标" },
            });
            ActionRegistry.Register(new ActionDto
            {
                Id = residentId,
                Name = "常驻目标",
                Program = new ActionProgram { Id = residentId, Name = "常驻目标", Resident = true },
            });

            ActionProgram program = Program(Step.Of("flow.set").WithText("name", "v").WithText("value", "1"));
            program.Id = selfId;
            program.Resident = true;

            ActionValidationResult clean = Validate(program);
            Check.False(Has(clean, IssueSeverity.error, "/onRepeat") || Has(clean, IssueSeverity.error, "/onRepeatAction"),
                "默认 notify 不该报错：" + Describe(clean));

            ActionProgram nonresident = Program(Step.Of("flow.set").WithText("name", "v").WithText("value", "1"));
            nonresident.Id = selfId;
            nonresident.OnRepeat = ResidentRepeat.ignore;
            Check.True(Has(Validate(nonresident), IssueSeverity.error, "/onRepeat"), "非常驻设非 notify 应报错");

            program.OnRepeat = ResidentRepeat.ignore;
            Check.False(Has(Validate(program), IssueSeverity.error, "/onRepeat"), "常驻 ignore 应通过");

            program.OnRepeat = ResidentRepeat.action;
            program.OnRepeatAction = "";
            Check.True(Has(Validate(program), IssueSeverity.error, "/onRepeatAction"), "action 缺目标报错");

            program.OnRepeatAction = "no-such-target";
            Check.True(Has(Validate(program), IssueSeverity.error, "/onRepeatAction"), "目标不存在报错");

            program.OnRepeatAction = selfId;
            Check.True(Has(Validate(program), IssueSeverity.error, "/onRepeatAction"), "目标是自己报错");

            program.OnRepeatAction = residentId;
            ActionValidationResult residentTarget = Validate(program);
            Check.True(Has(residentTarget, IssueSeverity.error, "/onRepeatAction"), "目标为常驻报错");
            Check.Contains(string.Join(" | ", residentTarget.Issues.Select(i => i.Message)),
                "常驻", "提示写明目标是常驻");

            program.OnRepeatAction = normalId;
            ActionValidationResult validTarget = Validate(program);
            Check.False(Has(validTarget, IssueSeverity.error, "/onRepeat"), "有效普通目标通过");
            Check.False(Has(validTarget, IssueSeverity.error, "/onRepeatAction"), "有效普通目标不报错");

            program.OnRepeat = ResidentRepeat.ignore;
            program.OnRepeatAction = normalId;
            Check.True(Has(Validate(program), IssueSeverity.error, "/onRepeatAction"), "非 action 带目标报错");

            var sub = new ActionProgram
            {
                Id = "sub",
                Name = "子动作",
                Resident = true,
                OnRepeat = ResidentRepeat.action,
                OnRepeatAction = normalId,
            };
            SubActionDraft.Normalize(sub, "sub");
            Check.Equal(ResidentRepeat.notify, sub.OnRepeat, "子动作 onRepeat 固定 notify");
            Check.Equal("", sub.OnRepeatAction, "子动作 onRepeatAction 固定空串");
        }
        finally
        {
            ActionRegistry.Remove(normalId);
            ActionRegistry.Remove(residentId);
        }
    }

    private static ActionValidationResult Validate(ActionProgram program, string? resourceRoot = null,
        bool draftCheck = false) =>
        ActionValidator.Validate(program, revision: null, resourceRoot: resourceRoot, draftCheck: draftCheck);

    private static bool Has(ActionValidationResult result, IssueSeverity severity, string pathPart) =>
        result.Issues.Any(i => i.Severity == severity && i.Path.Contains(pathPart, StringComparison.Ordinal));

    private static string Describe(ActionValidationResult result) =>
        string.Join(" | ", result.Issues.Select(i => $"{i.Severity} {i.Path} {i.Message}"));

    private static ActionProgram Program(params Step[] steps) => Program((VariableDef[]?)null, steps);

    private static ActionProgram Program(VariableDef variable, params Step[] steps) =>
        Program(new[] { variable }, steps);

    private static ActionProgram Program(VariableDef[]? variables, params Step[] steps)
    {
        var program = new ActionProgram { Name = "校验测试" };
        if (variables != null) program.Variables.AddRange(variables);
        program.Steps.AddRange(steps);
        return program;
    }

    private static VariableDef Var(string key, ValueKind kind) => new() { Key = key, Type = kind };

    private static string TempResourceRoot()
    {
        string dir = Path.Combine(Path.GetTempPath(), "ltools-selftest", "resources");
        Directory.CreateDirectory(dir);
        return dir;
    }
}
