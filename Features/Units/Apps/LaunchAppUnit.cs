using System;
using System.Diagnostics;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Storage;

namespace LTools.Features.Units.Apps;

/// <summary>启动程序：按工作目录 / 解析基准定位相对路径后启动，返回进程号；商店应用交给 shell。</summary>
public sealed class LaunchAppUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "app.launch",
        Name = "启动程序",
        Category = "窗口与程序",
        Icon = "play",
        Description = "启动一个可执行文件；相对路径按「工作目录」和「解析基准」定位。"
                      + "程序可以从「▾ 来源 → 选择应用/程序…」里挑（开始菜单 / 商店应用都行）",
        Inputs = new[]
        {
            new InputSpec("target", "程序", ValueKind.text, InputEditor.file, Required: true,
                Description: "exe 路径；商店 / 打包应用是 shell:AppsFolder\\包名!应用（选择器会自动填）",
                Pickers: PickerKind.variable | PickerKind.file | PickerKind.app),
            new InputSpec("args", "参数", ValueKind.text, InputEditor.multiline),
            new InputSpec("workdir", "工作目录", ValueKind.text, InputEditor.folder,
                Description: "启动程序的工作目录；留空 = LTools 目录",
                SpecialValues: SpecialValueList.Of(("LTools 目录", "", null))),
            new InputSpec("workdirBase", "解析基准", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("auto"), Options: WorkdirBases.Options, Labels: WorkdirBases.Labels,
                Description: WorkdirBases.Description),
        },
        Outputs = new[]
        {
            new OutputSpec("pid", "进程号", ValueKind.number, "pid", Description: "新进程的 ID；拿不到句柄时为 0"),
            new OutputSpec("started", "已启动", ValueKind.@bool, Description: "是否成功启动"),
            new OutputSpec("value", "完整结果", ValueKind.@object, Description: "整步结果（含以上各项），一般不需要，除非要整体传给子动作或打印调试"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string target = args.Text("target").Trim();
        if (target.Length == 0) throw new ActionException("启动程序缺少「程序」");

        // 商店 / 打包应用：shell:AppsFolder\<AUMID> 交给 explorer 激活。
        // 提权进程直接 CreateProcess 起不来商店应用，explorer 会转发给当前用户的 shell。
        if (target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
        {
            Process.Start(ProcessLauncher.BuildShell(target));
            ctx.SetOutput("pid", Value.FromNumber(0));
            ctx.SetOutput("started", Value.FromBool(true));
            ctx.SetOutput("value", Result(0));
            return;
        }

        // 相对工作目录先认动作自己的目录（与「运行命令」同一条规则）：草稿里写 files，采纳后还是 files。
        string? resourceRoot = ctx.ResourceRoot;
        string? actionDir = string.IsNullOrEmpty(resourceRoot)
            ? ActionStore.ActionDirFor(ctx.State.Program.Id)
            : Path.GetDirectoryName(resourceRoot);
        string workdir = AppPaths.ResolveWorkdir(args.Text("workdir"), actionDir,
            AppPaths.WorkdirBaseOf(args.Text("workdirBase")));
        // CreateProcess 解析相对 exe 用的是父进程 CWD，不是 WorkingDirectory；
        // 先解析成绝对路径，避免开机自启（CWD=System32）时找不到 resources\foo.exe。
        target = AppPaths.ResolveTarget(target, workdir);

        var process = Process.Start(ProcessLauncher.Build(target, args.Text("args"), workdir));
        if (process == null)
        {
            // 复用了已有进程 / 没有新进程：启动本身成功。
            ctx.SetOutput("pid", Value.FromNumber(0));
            ctx.SetOutput("started", Value.FromBool(true));
            ctx.SetOutput("value", Result(0));
            return;
        }

        try
        {
            int pid = 0;
            try { pid = process.Id; } catch { /* 进程可能瞬间退出 */ }

            ctx.SetOutput("pid", Value.FromNumber(pid));
            ctx.SetOutput("started", Value.FromBool(true));
            ctx.SetOutput("value", Result(pid));
        }
        finally
        {
            process.Dispose();
        }
    }

    private static Value Result(int pid) => Value.Object(
        ("text", Value.FromText(pid.ToString(System.Globalization.CultureInfo.InvariantCulture))),
        ("number", Value.FromNumber(pid)),
        ("pid", Value.FromNumber(pid)),
        ("found", Value.FromBool(true)));
}
