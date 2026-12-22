using System;
using System.Collections.Generic;
using System.Linq;
using LTools.Core.Actions;
using LTools.Features.CapturePro;

namespace LTools.Features.Units.Text;

/// <summary>
/// 把一段文本翻译成目标语言（<c>text.translate</c>）：走设置里配好的 OpenAI 兼容端点。
/// </summary>
/// <remarks>
/// <para>
/// 端点 / 模型 / 密钥 / 超时读的是 <c>configs/settings.json</c> 的 <c>Translation</c> 段
/// （设置 → 连接 → 翻译配置），与识别结果窗的翻译共用同一份配置，本单元**不带**端点类参数。
/// </para>
/// <para>
/// 翻译本身是 <see cref="TranslationClient"/> 的事：那个客户端按行翻译、行数对齐，所以这里把输入
/// 按 <c>\n</c> 拆成行送出去、再按同样的顺序接回来（空行原样保留）。失败按性质分成
/// 前置条件（没配 / 文本超长）、超时、普通失败，方便 <c>retryOn</c> 与提示文案。
/// </para>
/// </remarks>
public sealed class TranslateUnit : IStepUnit
{
    /// <summary>单次最多翻这么多字符（按 UTF-16 长度算）：超了就让人分段，不静默截断。</summary>
    internal const int MaxChars = 4000;

    /// <summary>目标语言选项：<c>auto</c> = 用设置里的目标语言。</summary>
    private static readonly IReadOnlyList<string> TargetKeys = new[] { "auto" }
        .Concat(TranslationLanguages.All.Select(language => language.Key)).ToArray();

    /// <summary>目标语言的中文名（与设置页下拉同一套写法）。</summary>
    private static readonly IReadOnlyDictionary<string, string> TargetLabels = BuildTargetLabels();

    private static IReadOnlyDictionary<string, string> BuildTargetLabels()
    {
        var labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["auto"] = "跟随设置",
        };

        foreach (TranslationLanguage language in TranslationLanguages.All)
            labels[language.Key] = language.Label;

        return labels;
    }

    public UnitSpec Spec { get; } = new()
    {
        Key = "text.translate",
        Name = "翻译文本",
        Category = "文本与数据",
        Icon = "text",
        Description = "把一段文本译成目标语言；服务在设置 → 连接 → 翻译配置里配（可选微软免费翻译），多行按行对齐",
        Inputs = new[]
        {
            new InputSpec("text", "文本", ValueKind.text, InputEditor.multiline, Required: true,
                Description: $"要翻译的文本，可写 ${{变量}}；多行按行翻、行数对齐，最多 {MaxChars} 字"),
            new InputSpec("target", "目标语言", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("auto"), Options: TargetKeys, Labels: TargetLabels,
                Advanced: true,
                Description: "「跟随设置」= 用设置里的目标语言；选一门语言只影响这一步"),
        },
        Outputs = new[]
        {
            new OutputSpec("text", "译文", ValueKind.text, "translated",
                Description: "译好的文本；多行输入按原行数接回，空行仍是空行"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string text = args.Text("text");
        if (text.Trim().Length == 0) throw ActionErrors.Precondition("没有要翻译的内容");

        if (text.Length > MaxChars)
            throw ActionErrors.Precondition(
                $"文本有 {text.Length} 字，超过单次上限 {MaxChars} 字；请分段翻译");

        TranslationConfig config = TranslationStore.Config;
        if (!config.IsReady)
            throw ActionErrors.Precondition(
                "还没配置翻译服务：在设置 → 连接 → 翻译配置里填端点与模型，或切换到「微软翻译（免费）」");

        string target = args.Text("target").Trim();
        if (target.Length > 0 && !target.Equals("auto", StringComparison.OrdinalIgnoreCase))
            config = config with { Target = TranslationLanguages.Normalize(target) };

        IReadOnlyList<string> lines = SplitLines(text);
        TranslationResult result = TranslationClient
            .TranslateAsync(config, lines, TranslationLanguages.Detect(text), ctx.Token)
            .GetAwaiter().GetResult();

        switch (result.Failure)
        {
            case TranslationFailure.cancelled:
                throw new ActionAbortedException("已停止", userCancelled: true);
            case TranslationFailure.timeout:
                throw ActionErrors.Timeout(result.Error);
            case TranslationFailure.precondition:
                throw ActionErrors.Precondition(result.Error);
            case TranslationFailure.none:
                break;
            default:
                throw new ActionException(result.Error);
        }

        if (!result.Ok) throw new ActionException(result.Error);

        ctx.SetOutput("text", Value.FromText(string.Join("\n", result.Lines)));
    }

    /// <summary>按 <c>\n</c> 拆行（CRLF 先归一）：空行留着，行数决定译文怎么接回来。</summary>
    internal static IReadOnlyList<string> SplitLines(string text) =>
        text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
}
