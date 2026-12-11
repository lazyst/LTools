using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Storage;
using LTools.Features.Script;

namespace LTools.Features.Units.Script;

/// <summary>
/// 把 C# 类库编译成 DLL（<c>script.assembly</c>）。
/// </summary>
/// <remarks>
/// <para>
/// 不执行代码，也不带 <c>permission</c>：生成物只是动作 <c>files/</c> 里的一个文件，
/// 由后续步骤（脚本 / 其它单元）按路径加载。这样权限模型仍由**执行**它的那一步决定。
/// </para>
/// <para>
/// 输出只给路径，不把活的 <c>Assembly</c> 放进 <see cref="Value"/>；进程重启 / 普通权限宿主
/// 都按 <c>Assembly.LoadFrom(path)</c> 重新加载。同名步骤重复生成时原子覆盖，不堆历史版本。
/// </para>
/// </remarks>
public sealed class AssemblyScriptUnit : IStepUnit, IValidatingUnit
{
    private const int DefaultTimeoutMs = 30_000;

    public UnitSpec Spec { get; } = new()
    {
        Key = "script.assembly",
        Name = "C# 程序集",
        Category = "脚本",
        Icon = "script",
        Description = "把 C# 类库编译成 DLL 写进动作 files/；不执行代码，加载由后续步骤负责。零依赖：编译用随包的 Roslyn，不需要本机 SDK",
        Kind = UnitKind.action,
        Inputs = new[]
        {
            new InputSpec("code", "代码", ValueKind.text, InputEditor.code,
                Raw: true,
                Description: "C# 类库代码（不能有顶层语句）；public 类型会列进 types。支持 #r \"DLL 路径\"，不支持 NuGet / #:package / #load。与「代码文件」都给时以文件为准"),
            new InputSpec("codeFile", "代码文件", ValueKind.text, InputEditor.file,
                Description: "相对动作 files/（资源根）的 .cs / .csx 文件；文件缺失即报前置条件错误。与「代码」至少填一个，两者都给时文件优先"),
            new InputSpec("references", "引用", ValueKind.text, InputEditor.multiline,
                Advanced: true,
                Description: "每行一个 DLL 路径（相对动作 files/）；等价于源码里的 #r"),
            new InputSpec("assemblyName", "程序集名", ValueKind.text,
                Description: "可选；默认 LTools.Generated.<动作Id>.<步骤 hash>。只能字母 / 数字 / _ / . / -，以字母或 _ 开头"),
            new InputSpec("outputPath", "输出目录", ValueKind.text,
                Description: "可选目录；默认 files/generated/assemblies。只允许动作 files/ 下；文件名由程序集名决定"),
            new InputSpec("timeoutMs", "超时毫秒", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(DefaultTimeoutMs), Advanced: true,
                Description: "编译超时；0 / -1 = 不限制。只约束编译，不执行生成物",
                SpecialValues: SpecialValueList.Of(
                    ("不限制（0）", "0", null),
                    ("不限制（-1）", "-1", null))),
        },
        Outputs = new[]
        {
            new OutputSpec("path", "路径", ValueKind.text,
                Description: "生成的 DLL 绝对路径，可直接交给 Assembly.LoadFrom"),
            new OutputSpec("name", "程序集名", ValueKind.text,
                Description: "DLL 文件名（不含扩展名）"),
            new OutputSpec("types", "公开类型", ValueKind.text,
                Description: "代码声明的 public 类型，每行一个；超过 200 个会截断"),
            new OutputSpec("cached", "命中缓存", ValueKind.@bool,
                Description: "代码 / 引用 / 编译器都没变时复用已有 DLL，不重新 emit"),
            new OutputSpec("ok", "成功", ValueKind.@bool,
                Description: "是否成功生成"),
            new OutputSpec("error", "错误", ValueKind.text,
                Description: "失败原因（编译 / 引用 / 目录 / 超时）"),
        },
    };

    void IValidatingUnit.ValidateStep(StepValidationContext ctx) =>
        ScriptSource.Code(ctx, "code", "codeFile", "代码", "代码文件",
            "程序集代码为空：填「代码」或「代码文件」其中一个");

    public void Execute(StepContext ctx, StepArgs args)
    {
        string code = ScriptSource.Read(ctx, args, "code", "codeFile", "C# 程序集", "代码", "代码文件",
            "程序集代码为空：填「代码」或「代码文件」其中一个");

        int timeoutMs = Timeouts.Script(args, DefaultTimeoutMs);

        IReadOnlyList<string> references = ScriptCompiler.ParseReferences(
            args.Has("references") ? args.Text("references") : null);

        string? filesRoot = ctx.ResourceRoot;
        if (string.IsNullOrWhiteSpace(filesRoot))
            filesRoot = ActionStore.EnsureResourceRootFor(ctx.State.Program.Id);

        string actionId = ctx.State.Program.Id;

        try
        {
            AssemblyBuildResult result = AssemblyCompiler.Build(
                code,
                references,
                baseDirectory: filesRoot ?? AppPaths.ResourceDir,
                assemblyName: args.Has("assemblyName") ? args.Text("assemblyName") : null,
                outputPath: args.Has("outputPath") ? args.Text("outputPath") : null,
                actionId: actionId,
                stepPath: ctx.Path,
                filesRoot: filesRoot,
                timeoutMs: timeoutMs,
                token: ctx.Token);

            ctx.SetOutput("path", Value.FromText(result.Path));
            ctx.SetOutput("name", Value.FromText(result.Name));
            ctx.SetOutput("types", Value.FromText(string.Join("\n", result.Types)));
            ctx.SetOutput("cached", Value.FromBool(result.Cached));
            ctx.SetOutput("ok", Value.FromBool(true));
            ctx.SetOutput("error", Value.FromText(""));
        }
        catch (ActionException ex)
        {
            ctx.SetOutput("path", Value.FromText(""));
            ctx.SetOutput("name", Value.FromText(""));
            ctx.SetOutput("types", Value.FromText(""));
            ctx.SetOutput("cached", Value.FromBool(false));
            ctx.SetOutput("ok", Value.FromBool(false));
            ctx.SetOutput("error", Value.FromText(ex.Message));
            throw;
        }
    }
}
