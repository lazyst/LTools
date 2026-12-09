using System;
using System.Collections.Generic;

namespace LTools.Core.Actions;

/// <summary>
/// 参数下拉选项的文本格式：每行「标题|值」，没写 <c>|</c> 时标题就是值。
/// </summary>
/// <remarks>
/// 两个来源共用：脚本动作的 <c>[ActionParameter(Options = "大写|upper\n小写|lower")]</c>，
/// 以及变量表里的 <see cref="VariableDef.Options"/>（运行前的参数框按它画下拉）。
/// </remarks>
internal static class ParamOptions
{
    public static IReadOnlyList<(string Label, string Value)> Parse(string? raw)
    {
        var options = new List<(string Label, string Value)>();
        if (string.IsNullOrWhiteSpace(raw)) return options;

        foreach (string line in raw.Replace("\r\n", "\n").Split('\n'))
        {
            string item = line.Trim();
            if (item.Length == 0) continue;

            int bar = item.IndexOf('|');
            if (bar < 0)
            {
                options.Add((item, item));
                continue;
            }

            string label = item[..bar].Trim();
            string value = item[(bar + 1)..].Trim();
            options.Add((label.Length == 0 ? value : label, value));
        }

        return options;
    }
}
