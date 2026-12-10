using LTools.Core.Actions;
using LTools.Core.Scripting;
using LTools.Features.Script;

namespace LTools.Features.Units.Script;

/// <summary>
/// 运行 C# 脚本（<c>script.csharp</c>）。默认在 LTools 进程内跑；可选普通权限独立进程。
/// </summary>
/// <remarks>
/// <para>
/// 脚本通过 globals 的 <c>lt</c> 与流程交互：<c>lt.Vars.Text / Number / Flag / Get / Items</c> 读变量、
/// <c>lt.Vars.SetText / SetNumber / SetFlag / SetList / Set</c> 写回变量（类型保真）、
/// <c>lt.Vars.Print</c> 写输出、<c>lt.Vars.CheckStop()</c> / <c>lt.Stop.Check()</c> 响应停止热键。
/// <c>lt.State</c> 给跨动作状态，<c>lt.Actions</c> 调子动作 / 单元，<c>lt.Files</c> 给资源根与临时目录。
/// </para>
/// <para>
/// 失败语义与其它步骤一致：编译 / 运行错误抛 <see cref="ActionException"/>（编译错误带用户行号），
/// 超时按 <see cref="ActionErrors.Timeout"/> 标性质，停止抛 <see cref="ActionAbortedException"/>
/// （不是失败），统一走提示 / 轨迹链。
/// </para>
/// <para>
/// UI 线程只能在普通权限宿主里开：LTools.exe 是提权进程，脚本窗口留在那里会得到提权窗口，
/// 资源管理器拖放和 UiHost 自动化都会失效。
/// </para>
/// </remarks>
public sealed class CSharpScriptUnit : IStepUnit, IValidatingUnit
{
    private const int DefaultTimeoutMs = 60_000;

    private static readonly string[] Permissions = { "inherit", "normal" };

    private static readonly Dictionary<string, string> PermissionLabels = new(StringComparer.Ordinal)
    {
        ["inherit"] = "继承 LTools（管理员）",
        ["normal"] = "普通权限（独立进程）",
    };

    private static readonly string[] Threads = { "background", "mta", "sta", "ui" };

    private static readonly Dictionary<string, string> ThreadLabels = new(StringComparer.Ordinal)
    {
        ["background"] = "后台线程（跟随执行器）",
        ["mta"] = "MTA 线程（专用，仅普通权限）",
        ["sta"] = "STA 线程（消息泵，仅普通权限）",
        ["ui"] = "UI 线程（STA + WPF，仅普通权限）",
    };

    public UnitSpec Spec { get; } = new()
    {
        Key = "script.csharp",
        Name = "C# 脚本",
        Category = "脚本",
        Icon = "script",
        Description = "运行 C# 脚本；lt 是唯一入口：lt.Vars 读写变量，lt.State / lt.Actions / lt.Log 提供状态 / 子动作 / 日志；可选普通权限独立进程。零依赖：Roslyn 与普通权限宿主随 LTools 分发，不需要本机装 SDK",
        Kind = UnitKind.action,
        Inputs = new[]
        {
            new InputSpec("code", "代码", ValueKind.text, InputEditor.code,
                Raw: true,
                Description: "C# 脚本；最后一行表达式或 return 的值成为输出 value。lt.Vars.Text(\"名\") 读变量、lt.Vars.SetText(\"名\", 值) 写回；lt.State / lt.Actions 见文档。与「代码文件」都给时以文件为准"),
            new InputSpec("codeFile", "代码文件", ValueKind.text, InputEditor.file,
                Description: "相对动作 files/（资源根）的 .csx / .cs 文件；文件缺失即报前置条件错误。与「代码」至少填一个，两者都给时文件优先"),
            new InputSpec("permission", "权限", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("inherit"), Options: Permissions, Labels: PermissionLabels,
                Description: "继承 LTools：在管理员进程内跑，能调子动作、能操作提权窗口；普通权限：独立进程，可硬超时，不能操作提权窗口"),
            new InputSpec("thread", "线程", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("background"), Options: Threads, Labels: ThreadLabels,
                Description: "background：跟随执行器线程；mta / sta：独立线程；ui：STA + WPF。mta / sta / ui 只能配「普通权限」"),
            new InputSpec("references", "引用", ValueKind.text, InputEditor.multiline,
                Advanced: true,
                Description: "每行一个 DLL 路径（相对动作 files/）或框架程序集简单名（如 System.Diagnostics.Process）；" +
                             "代码里也可以写 #r。不支持 NuGet，需 NuGet 用「C# 文件应用」"),
            new InputSpec("timeoutMs", "超时毫秒", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(DefaultTimeoutMs),
                Description: "0 / -1 = 不限制；其余夹到 1–600000 毫秒。普通权限模式超时会结束脚本进程；继承模式纯 CPU 循环只能靠 lt.Vars.CheckStop / lt.Stop.Check",
                SpecialValues: SpecialValueList.Of(
                    ("不限制（0）", "0", null),
                    ("不限制（-1）", "-1", null))),
        },
        Outputs = new[]
        {
            new OutputSpec("value", "结果", Description: "脚本返回的值（保留 list / object / number / bool 类型）"),
            new OutputSpec("stdout", "输出", ValueKind.text, "output",
                Description: "lt.Vars.Print 输出的内容（每行一条）"),
            new OutputSpec("text", "文本", ValueKind.text, Description: "结果的文本形式"),
            new OutputSpec("found", "有结果", ValueKind.@bool, Description: "脚本是否返回了非空值"),
            new OutputSpec("ok", "成功", ValueKind.@bool,
                Description: "脚本是否正常结束（无编译 / 运行错误 / 超时）"),
            new OutputSpec("mode", "运行方式", ValueKind.text,
                Description: "inherit = 提权进程内；normal = 普通权限（非 UI 线程）；ui = 普通权限 UI 线程"),
            new OutputSpec("apartment", "实际公寓", ValueKind.text,
                Description: "脚本运行线程实际报告的公寓：STA / MTA"),
        },
    };

    /// <summary>常驻动作里的脚本如果还带有限超时，跑到那个点就会自己结束——这是常驻最容易踩的坑。</summary>
    void IValidatingUnit.ValidateStep(StepValidationContext ctx)
    {
        if (ctx.Program.Resident)
        {
            double timeout = DefaultTimeoutMs;
            if (ctx.Step.In.TryGetValue("timeoutMs", out StepArg? timeoutArg)
                && timeoutArg.Kind == StepArgKind.literal)
            {
                timeout = timeoutArg.Literal.AsNumber();
            }

            if (timeout > 0)
                ctx.Warning("timeoutMs",
                    "常驻动作里的 C# 脚本会按「超时毫秒」结束，建议把超时设为 -1（不限）");
        }

        bool codeGiven = HasValue(ctx.Step, "code");
        bool fileGiven = HasValue(ctx.Step, "codeFile");
        if (!codeGiven && !fileGiven)
        {
            ctx.Error("code", "脚本内容为空：填「代码」或「代码文件」其中一个");
            return;
        }

        string? code = ProgramWalker.LiteralText(ctx.Step, "code");
        string? codeFile = ProgramWalker.LiteralText(ctx.Step, "codeFile")?.Trim();

        if (fileGiven && !string.IsNullOrEmpty(codeFile) && !codeFile.Contains("${", StringComparison.Ordinal))
        {
            try
            {
                string path = UnitFile.Resolve(codeFile, ctx.ResourceRoot);
                if (!File.Exists(path))
                {
                    ctx.Error("codeFile", $"代码文件不存在：{path}（相对路径按当前作用域的资源根解析）");
                }
                else
                {
                    // 文件内容决定 permission / thread 推断：与运行期读的是同一份文件。
                    code = File.ReadAllText(path);
                }
            }
            catch (Exception ex) when (ex is ActionException or IOException
                                           or UnauthorizedAccessException or NotSupportedException)
            {
                ctx.Error("codeFile", ex.Message);
            }
        }

        if (codeGiven && fileGiven)
            ctx.Warning("codeFile", "同时填了「代码」和「代码文件」，运行时以「代码文件」为准；建议删掉其中一个");

        if (string.IsNullOrEmpty(code)) return;

        // lt.* 的成员 / 参数在脚本里写错时，编译前就报 error（与 script.action / MCP 共用 LtUsage）。
        foreach (LtIssue issue in LtUsage.Check(code))
            ctx.Error("code", $"第 {issue.Line} 行第 {issue.Column} 列：{issue.Message}");

        string? permission = ProgramWalker.LiteralText(ctx.Step, "permission")?.Trim().ToLowerInvariant();
        string? thread = ProgramWalker.LiteralText(ctx.Step, "thread")?.Trim().ToLowerInvariant();
        bool permissionSet = ctx.Step.In.TryGetValue("permission", out StepArg? permissionArg)
                             && !permissionArg.IsEmpty;
        bool threadSet = ctx.Step.In.TryGetValue("thread", out StepArg? threadArg)
                         && !threadArg.IsEmpty;
        (string effectivePermission, string effectiveThread) =
            ScriptInference.Effective(code, permissionSet, permission, threadSet, thread);

        // 没填 = 运行期按源码推断（normal + ui），不能按 inherit 拦。
        if (ScriptInference.UsesUi(code))
        {
            if (effectivePermission == "inherit")
                ctx.Error("permission",
                    "代码里有 WPF / WinForms 界面：必须用「普通权限 + UI 线程」，否则窗口留在提权进程里，"
                    + "资源管理器拖放与 UiHost 自动化都会失效");
            else if (thread != null && thread != "ui")
                ctx.Warning("thread",
                    "代码里有界面：建议 thread = ui（STA + WPF）；background / mta / sta 下开窗口会不稳");
        }

        if (ScriptInference.AwaitCrossesContext(code)
            && (effectivePermission is "inherit" || effectiveThread is "background"))
            ctx.Warning("thread",
                "background / inherit 下 await 之后线程可能已变，再调 lt.Actions.CallSub / lt.Actions.RunStep 会报 precondition；"
                + "要这么写请用 normal + sta / ui");
    }

    public void Execute(StepContext ctx, StepArgs args)
    {
        string inline = args.TryGet("code")?.AsText() ?? "";
        string codeFile = (args.TryGet("codeFile")?.AsText() ?? "").Trim();
        string code = inline;
        if (codeFile.Length > 0)
        {
            if (!string.IsNullOrWhiteSpace(inline))
                (ctx.State.Options.Warn ?? ctx.State.Options.Log)?.Invoke(
                    "「C# 脚本」同时给了「代码」与「代码文件」，按文件运行：" + codeFile);
            code = UnitFile.Read(codeFile, ctx.ResourceRoot, "代码文件");
        }

        if (string.IsNullOrWhiteSpace(code))
            throw new ActionException("脚本内容为空：填「代码」或「代码文件」其中一个");

        bool permissionSet = args.Has("permission");
        bool threadSet = args.Has("thread");
        (string suggestedPermission, string suggestedThread) = ScriptInference.Suggest(code);

        string permission = permissionSet
            ? Normalize(args, "permission", "inherit", Permissions, "权限")
            : suggestedPermission;
        string thread = threadSet
            ? Normalize(args, "thread", "background", Threads, "线程")
            : permission == "normal" ? suggestedThread : "background";
        ScriptApartment apartment = ScriptApartments.Parse(thread);

        if (apartment == ScriptApartment.ui && permission != "normal")
            throw ActionErrors.Precondition(
                "UI 线程只能用「普通权限（独立进程）」运行：LTools 是提权进程，脚本窗口留在那里会变成提权窗口");

        if (apartment is ScriptApartment.mta or ScriptApartment.sta
            && permission != "normal")
        {
            throw ActionErrors.Precondition(
                "mta / sta 线程目前只支持「普通权限（独立进程）」；继承模式请用 background");
        }

        int timeoutMs = Timeouts.Script(args, DefaultTimeoutMs);

        IReadOnlyList<string> references = ScriptCompiler.ParseReferences(
            args.Has("references") ? args.Text("references") : null);

        string mode = permission == "normal" ? (thread == "ui" ? "ui" : "normal") : "inherit";
        ctx.SetOutput("mode", Value.FromText(mode));

        bool capture = ctx.State.Options.CaptureVariables;
        Action<VariableChange>? onVariableSet = capture ? ctx.State.Options.OnVariableChanged : null;

        CSharpRunResult result;
        if (permission == "normal")
        {
            var services = new EngineScriptServices(ctx, tempDir: "");
            // 脚本看到的 files/ 与解析 #r / #load 的基准必须是同一个目录。
            string? filesDir = services.FilesDir;
            using ScriptHostClient client = ScriptHostClient.Start(
                Guid.NewGuid().ToString("N"), services, ctx.Token);
            result = client.RunScript(
                code, references, filesDir, filesDir, apartment, timeoutMs,
                ctx.Scope, ctx.Token);
        }
        else
        {
            result = CSharpRunner.Run(
                code, ctx.Scope, timeoutMs, ctx.Token, references, ctx.ResourceRoot,
                context: ctx, apartment: ScriptApartment.background, onVariableSet: onVariableSet);
        }

        // 普通权限宿主在结束时才回传变量：变化记录由结果补发（继承模式已经在 OnSet 里回调过）。
        if (permission == "normal" && capture && onVariableSet != null)
            foreach (VariableChange change in result.VariableChanges) onVariableSet(change);

        // 失败时也写输出，方便看脚本跑到哪一步（与 script.ahk 同口径）。
        ctx.SetOutput("stdout", Value.FromText(string.Join("\n", result.Printed)));
        ctx.SetOutput("value", result.Value);
        ctx.SetOutput("text", Value.FromText(result.Value.AsText()));
        ctx.SetOutput("found", Value.FromBool(!string.IsNullOrEmpty(result.Value.AsText())));
        ctx.SetOutput("apartment", Value.FromText(result.Apartment));
        ctx.SetOutput("ok", Value.FromBool(result.Error == null));

        if (result.Cancelled)
            throw new ActionAbortedException("已停止", userCancelled: true);
        if (result.TimedOut)
            throw ActionErrors.Timeout(result.Error ?? "脚本执行超时");
        if (result.Error != null)
            throw new ActionException(result.Error, result.Kind);
    }

    private static bool HasValue(Step step, string key) =>
        step.In.TryGetValue(key, out StepArg? arg) && !arg.IsEmpty;

    private static string Normalize(
        StepArgs args, string key, string fallback, IReadOnlyList<string> allowed, string label)
    {
        string value = args.Has(key) ? args.Text(key).Trim().ToLowerInvariant() : fallback;
        if (allowed.Contains(value, StringComparer.Ordinal)) return value;
        throw ActionErrors.Precondition(
            $"{label}只能是 {string.Join(" / ", allowed)}，实际是「{value}」");
    }
}
