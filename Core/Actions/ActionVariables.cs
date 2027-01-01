using System;
using System.Collections.Generic;
using LTools.Core;

namespace LTools.Core.Actions;

/// <summary>
/// 内置变量：不用在变量表里声明、运行时由引擎按当前动作注入的只读值。
/// </summary>
/// <remarks>
/// 只用绝对路径：步骤里拼 <c>${__files}/records.json</c>、<c>${__resources}/logo.png</c>，
/// 换机器 / 换数据根都还能解析。内置变量不能声明成用户变量，校验器会报错。
/// </remarks>
internal static class ActionVariables
{
    /// <summary>
    /// 当前动作的资源根（动作 / 草稿的 <c>files/</c>；子动作是自己的 <c>files/</c>）。
    /// 文件类动作单元的参数可以拼绝对路径，例如 <c>${__files}/records.json</c>。
    /// </summary>
    public const string FilesDir = "__files";

    /// <summary>
    /// 用户资源目录（<c>resources/</c>）的绝对路径。目录完全由用户自己管：
    /// LTools 不往里写、不清理，只在解析图片时只读地找一下。
    /// </summary>
    public const string Resources = "__resources";

    /// <summary>一个内置变量：名字、当前值、给人看的说明。</summary>
    public sealed record BuiltIn(string Name, string Value, string Hint);

    /// <summary>
    /// 当前可用的内置变量清单（编辑器「来源」菜单据此列出，顺序即展示顺序）。
    /// </summary>
    /// <param name="filesDir">动作资源根；为空时与运行期一致，退回数据根。</param>
    public static IReadOnlyList<BuiltIn> All(string? filesDir) =>
    [
        new(FilesDir, filesDir is { Length: > 0 } ? filesDir : AppPaths.DataRoot, "动作资源目录"),
        new(Resources, AppPaths.ResourceDir, "用户资源目录"),
    ];

    /// <summary>
    /// 把文本里的内置变量替换成当前绝对路径。
    /// 编辑器里预览 / 校验用（运行期由变量表展开，不走这里）。
    /// </summary>
    public static string Expand(string? text, string? filesDir)
    {
        if (string.IsNullOrEmpty(text) || text.IndexOf("${", StringComparison.Ordinal) < 0) return text ?? "";

        foreach (var item in All(filesDir))
            text = text.Replace("${" + item.Name + "}", item.Value, StringComparison.OrdinalIgnoreCase);
        return text;
    }

    /// <summary>把内置变量写成一个模板片段（<c>${__resources}</c>），给 UI 插入 / 拼路径用。</summary>
    public static string Template(string name) => "${" + name + "}";
}
