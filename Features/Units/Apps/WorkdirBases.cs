using System.Collections.Generic;

namespace LTools.Features.Units.Apps;

/// <summary>
/// 「解析基准」参数的选项与中文名。「运行命令」与「启动程序」共用，别在各处再写一份。
/// </summary>
/// <remarks>
/// 键与 <see cref="LTools.Core.WorkdirBase"/> 一一对应（<c>auto</c> / <c>action</c> / <c>root</c>），
/// 认不出的一律按 <c>auto</c>（<see cref="LTools.Core.AppPaths.WorkdirBaseOf"/>）。
/// 界面上那个目录叫「LTools 目录」（= <c>AppPaths.DataRoot</c>：configs / actions / resources 所在的那一层）。
/// </remarks>
internal static class WorkdirBases
{
    public static readonly string[] Options = { "auto", "action", "root" };

    public static readonly IReadOnlyDictionary<string, string> Labels =
        new Dictionary<string, string>
        {
            ["auto"] = "自动（先动作目录，再 LTools 目录）",
            ["action"] = "动作目录",
            ["root"] = "LTools 目录",
        };

    /// <summary>两处参数共用的说明。</summary>
    public const string Description =
        "相对工作目录按哪里解析：自动 = 先看动作自己的目录（files 就在这里），没有再用 LTools 目录；" +
        "绝对路径和留空的工作目录都不受影响";
}
