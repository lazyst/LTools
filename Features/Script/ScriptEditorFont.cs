using System;
using System.Collections.Generic;

namespace LTools.Features.Script;

/// <summary>
/// 脚本动作窗口代码区 / 输出区的字号：默认 16，只在 12–20 的阶梯上取值。
/// </summary>
/// <remarks>
/// 「设置 ▾」菜单、<c>Ctrl+滚轮</c>、<c>Ctrl+加号/减号</c> 都改同一个持久化值
/// （<c>configs/ui.json</c> 的 <c>ScriptEditorFontSize</c>），所以不存在两套缩放状态。
/// 菜单只列阶梯上的档位；文件里万一存了别的值（手工改 / 旧数据），按最近档归一。
/// </remarks>
internal static class ScriptEditorFont
{
    /// <summary>默认字号（没有设置过时用它）。</summary>
    public const double Default = 16;

    public const double Min = 12;

    public const double Max = 20;

    /// <summary>菜单里的档位，也是滚轮 / 键盘的步进阶梯。</summary>
    public static readonly IReadOnlyList<double> Sizes = new[] { 12d, 13d, 14d, 15d, 16d, 18d, 20d };

    /// <summary>缺省（0 / NaN）回落 16；范围钳到 12–20；不在阶梯上就取最近档。</summary>
    public static double Normalize(double value)
    {
        if (double.IsNaN(value) || value == 0) return Default;
        double clamped = Math.Clamp(value, Min, Max);
        double best = Sizes[0];
        foreach (double size in Sizes)
            if (Math.Abs(size - clamped) < Math.Abs(best - clamped)) best = size;
        return best;
    }

    /// <summary>在阶梯上挪 <paramref name="steps"/> 格（滚轮一格 = 一档），到头即停。</summary>
    public static double Step(double current, int steps) =>
        Sizes[Math.Clamp(IndexOf(current) + steps, 0, Sizes.Count - 1)];

    private static int IndexOf(double value)
    {
        double current = Normalize(value);
        for (int i = 0; i < Sizes.Count; i++)
            if (Sizes[i] == current) return i;
        return Sizes.Count - 1;
    }
}
