using LTools.Core.Actions;

namespace LTools.Features.Units.Script;

/// <summary>
/// 脚本类单元的源码入口：内联参数与文件参数二选一，**文件优先**。
/// </summary>
/// <remarks>
/// <c>script.csharp</c> / <c>script.action</c> / <c>script.python</c> / <c>script.powershell</c> /
/// <c>script.ahk</c> / <c>script.assembly</c> 都走这一处：解析 / 存在性检查 / 「两者都给」的提醒
/// 只有一份口径，改了不会只落到一半单元上。运行方式（stdin / 临时文件 / Roslyn）仍由各单元自己决定。
/// </remarks>
internal static class ScriptSource
{
    /// <summary>运行期取源码：文件参数优先，文件缺失按前置条件失败。</summary>
    public static string Read(StepContext ctx, StepArgs args, string textKey, string fileKey,
        string unitName, string textLabel, string fileLabel, string emptyMessage)
    {
        string inline = args.TryGet(textKey)?.AsText() ?? "";
        string file = (args.TryGet(fileKey)?.AsText() ?? "").Trim();
        if (file.Length == 0)
        {
            if (string.IsNullOrWhiteSpace(inline)) throw new ActionException(emptyMessage);
            return inline;
        }

        if (!string.IsNullOrWhiteSpace(inline))
            (ctx.State.Options.Warn ?? ctx.State.Options.Log)?.Invoke(
                $"「{unitName}」同时给了「{textLabel}」与「{fileLabel}」，按文件运行：{file}");

        return UnitFile.Read(file, ctx.ResourceRoot, fileLabel);
    }

    /// <summary>
    /// 校验期取源码：两者都空报 error；文件不存在 / 读不出来报 error；两者都给给 warning。
    /// 返回要检查的源码（文件路径带 <c>${…}</c> 时只有内联那段）。
    /// </summary>
    public static string? Code(StepValidationContext ctx, string textKey, string fileKey,
        string textLabel, string fileLabel, string emptyMessage)
    {
        bool textGiven = HasValue(ctx.Step, textKey);
        bool fileGiven = HasValue(ctx.Step, fileKey);
        if (!textGiven && !fileGiven)
        {
            ctx.Error(textKey, emptyMessage);
            return null;
        }

        string? text = ProgramWalker.LiteralText(ctx.Step, textKey);
        string? file = ProgramWalker.LiteralText(ctx.Step, fileKey)?.Trim();
        if (fileGiven && !string.IsNullOrEmpty(file) && !file.Contains("${", StringComparison.Ordinal))
        {
            try
            {
                string path = UnitFile.Resolve(file, ctx.ResourceRoot);
                if (!File.Exists(path))
                    ctx.Error(fileKey, $"{fileLabel}不存在：{path}（相对路径按当前作用域的资源根解析）");
                else
                    text = File.ReadAllText(path);
            }
            catch (Exception ex) when (ex is ActionException or IOException
                                           or UnauthorizedAccessException or NotSupportedException)
            {
                ctx.Error(fileKey, ex.Message);
            }
        }

        if (textGiven && fileGiven)
            ctx.Warning(fileKey,
                $"同时填了「{textLabel}」和「{fileLabel}」，运行时以文件为准；建议删掉其中一个");

        return text;
    }

    private static bool HasValue(Step step, string key) =>
        step.In.TryGetValue(key, out StepArg? arg) && !arg.IsEmpty;
}
