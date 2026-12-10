using LTools.Core.Actions;
using LTools.Core.Scripting;
using LTools.Features.Script;

namespace LTools.Features.Units.Script;

/// <summary>
/// 脚本动作（<c>script.action</c>）：动作本身就是一份 C# 源码，<c>Main</c> 参数就是动作输入，
/// <c>return</c> 的值就是结果。
/// </summary>
/// <remarks>
/// <para>
/// 不是第二套解释器：解析出 <c>Main</c> 的签名后，在源码末尾追加一行
/// <c>return Main(...);</c>（参数从 <c>lt.Vars</c> 按名字取值并转换成声明类型），
/// 再交给 <see cref="CSharpScriptUnit"/> 的同一套执行路径——编译缓存、普通权限宿主、
/// 超时 / 停止、<c>lt</c> 能力全部复用。
/// </para>
/// <para>
/// 与 <c>script.csharp</c> 的差别只有语义：这里是「整段动作」，所以参数来自签名、返回走动作输出、
/// 菜单方法由动作级的右键菜单触发（<see cref="ActionRunOptions.ScriptEntry"/>）。
/// </para>
/// </remarks>
public sealed class ScriptActionUnit : IStepUnit, IValidatingUnit
{
    private const int DefaultTimeoutMs = 60_000;

    private static readonly CSharpScriptUnit Inner = new();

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
        Key = "script.action",
        Name = "脚本动作",
        Category = "脚本",
        Icon = "script",
        Description = "动作本身就是一段 C#：Main 的参数就是动作参数，return 的值就是结果；[ActionMenu] 方法挂到动作右键菜单。" +
                      "lt 是唯一入口：lt.Vars 读写变量、lt.State / lt.Actions / lt.Log 提供状态 / 子动作 / 日志；零依赖（Roslyn 随包）",
        Kind = UnitKind.action,
        Inputs = new[]
        {
            new InputSpec("source", "源码", ValueKind.text, InputEditor.code,
                Raw: true,
                Description: "C# 源码：写 Main（参数就是动作参数，返回 return 的值）与可选的 [ActionMenu] 方法。" +
                             "与「源码文件」都给时以文件为准"),
            new InputSpec("sourceFile", "源码文件", ValueKind.text, InputEditor.file,
                Description: "相对动作 files/（资源根）的 .csx / .cs 文件；文件缺失即报前置条件错误。与「源码」至少填一个，两者都给时文件优先"),
            new InputSpec("entry", "入口方法", ValueKind.text, InputEditor.text,
                Advanced: true,
                Description: "默认 Main。菜单点击时由运行时指定，一般不用改"),
            new InputSpec("permission", "权限", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("inherit"), Options: Permissions, Labels: PermissionLabels,
                Description: "继承 LTools：在管理员进程内跑，能调子动作、能操作提权窗口；普通权限：独立进程，可硬超时，不能操作提权窗口"),
            new InputSpec("thread", "线程", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("background"), Options: Threads, Labels: ThreadLabels,
                Description: "background：跟随执行器线程；mta / sta：独立线程；ui：STA + WPF。mta / sta / ui 只能配「普通权限」"),
            new InputSpec("references", "引用", ValueKind.text, InputEditor.multiline,
                Advanced: true,
                Description: "每行一个 DLL 路径（相对动作 files/）或框架程序集简单名；代码里也可以写 #r。不支持 NuGet"),
            new InputSpec("timeoutMs", "超时毫秒", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(DefaultTimeoutMs),
                Description: "0 / -1 = 不限制；其余夹到 1–600000 毫秒。普通权限模式超时会结束脚本进程",
                SpecialValues: SpecialValueList.Of(
                    ("不限制（0）", "0", null),
                    ("不限制（-1）", "-1", null))),
        },
        Outputs = Inner.Spec.Outputs,
    };

    void IValidatingUnit.ValidateStep(StepValidationContext ctx)
    {
        bool sourceGiven = HasValue(ctx.Step, "source");
        bool fileGiven = HasValue(ctx.Step, "sourceFile");
        if (!sourceGiven && !fileGiven)
        {
            ctx.Error("source", "脚本动作为空：写「源码」或指定「源码文件」");
            return;
        }

        string? source = ProgramWalker.LiteralText(ctx.Step, "source");
        string? file = ProgramWalker.LiteralText(ctx.Step, "sourceFile")?.Trim();
        if (sourceGiven && fileGiven)
            ctx.Warning("sourceFile", "同时填了「源码」和「源码文件」，运行时以文件为准；建议删掉其中一个");

        if (!string.IsNullOrEmpty(file) && !file.Contains("${", StringComparison.Ordinal))
        {
            try
            {
                string path = UnitFile.Resolve(file, ctx.ResourceRoot);
                if (!File.Exists(path)) ctx.Error("sourceFile", $"源码文件不存在：{path}");
                else source = File.ReadAllText(path);
            }
            catch (Exception ex) when (ex is ActionException or IOException
                                           or UnauthorizedAccessException or NotSupportedException)
            {
                ctx.Error("sourceFile", ex.Message);
            }
        }

        if (string.IsNullOrEmpty(source)) return;

        ScriptSignature signature = ScriptSignature.Parse(source);
        foreach (string error in signature.Errors) ctx.Error("source", error);
        if (!signature.Ok) return;

        // 成员 / 参数的拼写错误在编译前就是 error：别让它们只在运行期炸。
        foreach (LtIssue issue in LtUsage.Check(source))
            ctx.Error("source", $"第 {issue.Line} 行第 {issue.Column} 列：{issue.Message}");

        string? entry = ProgramWalker.LiteralText(ctx.Step, "entry")?.Trim();
        if (!string.IsNullOrEmpty(entry) && signature.Find(entry) == null)
            ctx.Error("entry", $"源码里没有入口方法「{entry}」：可用 "
                               + string.Join(" / ", signature.Methods.Select(m => m.Name)));

        IReadOnlyList<string> changes = ScriptParamsSync.Changes(ctx.Program, signature);
        if (changes.Count > 0)
        {
            ctx.Warning("source",
                "参数与源码不同步（保存时会自动同步，参数框才会问）："
                + string.Join("；", changes.Take(3)) + (changes.Count > 3 ? " …" : ""));
        }

        // 常驻动作里的脚本如果还带有限超时，跑到那个点会自己结束——与 script.csharp 同一条规则。
        if (ctx.Program.Resident)
        {
            double timeout = DefaultTimeoutMs;
            if (ctx.Step.In.TryGetValue("timeoutMs", out StepArg? timeoutArg)
                && timeoutArg.Kind == StepArgKind.literal)
            {
                timeout = timeoutArg.Literal.AsNumber();
            }

            if (timeout > 0)
                ctx.Warning("timeoutMs", "常驻动作里的脚本动作会按「超时毫秒」结束，建议把超时设为 -1（不限）");
        }

        SignatureWarnings(source, ctx);
    }

    /// <summary>沿用 <c>script.csharp</c> 的界面 / await 提示，避免两套判断。</summary>
    private static void SignatureWarnings(string code, StepValidationContext ctx)
    {
        string? permission = ProgramWalker.LiteralText(ctx.Step, "permission")?.Trim().ToLowerInvariant();
        string? thread = ProgramWalker.LiteralText(ctx.Step, "thread")?.Trim().ToLowerInvariant();
        bool permissionSet = HasValue(ctx.Step, "permission");
        bool threadSet = HasValue(ctx.Step, "thread");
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
        string inline = args.TryGet("source")?.AsText() ?? "";
        string file = (args.TryGet("sourceFile")?.AsText() ?? "").Trim();
        string source = inline;
        if (file.Length > 0)
        {
            if (!string.IsNullOrWhiteSpace(inline))
                (ctx.State.Options.Warn ?? ctx.State.Options.Log)?.Invoke(
                    "「脚本动作」同时给了「源码」与「源码文件」，按文件运行：" + file);
            source = UnitFile.Read(file, ctx.ResourceRoot, "源码文件");
        }

        if (string.IsNullOrWhiteSpace(source))
            throw new ActionException("脚本动作为空：写「源码」或指定「源码文件」");

        ScriptSignature signature = ScriptSignature.Parse(source);
        if (!signature.Ok)
            throw ActionErrors.Precondition("脚本源码有错：" + string.Join("；", signature.Errors));

        // 菜单点击带方法名进来；普通运行为空 = Main。
        string entry = (ctx.State.Options.ScriptEntry ?? "").Trim();
        if (entry.Length == 0) entry = (args.TryGet("entry")?.AsText() ?? "").Trim();
        string code = signature.Build(source, entry);

        // 交给 script.csharp 的同一套执行：缓存键包含追加后的代码，入口不同就是不同脚本。
        var values = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase)
        {
            ["code"] = Value.FromText(code),
        };
        var provided = new List<string> { "code" };
        foreach (string key in new[] { "permission", "thread", "references", "timeoutMs" })
        {
            if (!args.Has(key)) continue;
            values[key] = args.Get(key);
            provided.Add(key);
        }

        Inner.Execute(ctx, new StepArgs(values, provided));
    }

    private static bool HasValue(Step step, string key) =>
        step.In.TryGetValue(key, out StepArg? arg) && !arg.IsEmpty;
}
