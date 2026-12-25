using System;
using System.Collections.Generic;
using LTools.Config;
using LTools.Core;

namespace LTools.Features;

/// <summary>
/// 文本编辑器正文（源码与 Markdown 预览共用一个值）的字号：默认 16，只在 12–32 的阶梯上取值。
/// </summary>
/// <remarks>
/// <c>Ctrl+滚轮</c>、<c>Ctrl+加号/减号</c>、<c>Ctrl+0</c> 都改同一个持久化值
/// （<c>configs/ui.json</c> 的 <c>TextWindowFontSize</c>），所以源码和预览不会各有一套缩放状态。
/// 文件里万一存了别的值（手工改 / 非法数据），按范围钳制再归一到最近档；0 / NaN / 缺省回落 16。
/// 阶梯在常用区间（12–16）密、放大后（18–32）逐步拉大跨度：默认 16，往上每档明显变大但不跳得离谱。
/// </remarks>
internal static class TextWindowFont
{
    /// <summary>默认字号（没有设置过、Ctrl+0 都回到它）。</summary>
    public const double Default = 16;

    public const double Min = 12;

    public const double Max = 32;

    /// <summary>字号阶梯，同时也是滚轮 / 键盘的步进档位。</summary>
    public static readonly IReadOnlyList<double> Sizes = new[] { 12d, 13d, 14d, 15d, 16d, 18d, 20d, 22d, 24d, 28d, 32d };

    /// <summary>某个文本编辑器改了字号（保存后通知其它已打开的文本编辑器同步）。</summary>
    public static event Action<double>? Changed;

    /// <summary>缺省（0 / NaN）回落 16；范围钳到 12–32；不在阶梯上就取最近档。</summary>
    public static double Normalize(double value)
    {
        if (double.IsNaN(value) || value == 0) return Default;
        double clamped = Math.Clamp(value, Min, Max);
        double best = Sizes[0];
        foreach (double size in Sizes)
            if (Math.Abs(size - clamped) < Math.Abs(best - clamped)) best = size;
        return best;
    }

    /// <summary>在阶梯上挪 <paramref name="steps"/> 档（滚轮一格 = 一档），到头即停。</summary>
    public static double Step(double current, int steps) =>
        Sizes[Math.Clamp(IndexOf(current) + steps, 0, Sizes.Count - 1)];

    private static int IndexOf(double value)
    {
        double current = Normalize(value);
        for (int i = 0; i < Sizes.Count; i++)
            if (Sizes[i] == current) return i;
        return Sizes.Count - 1;
    }

    /// <summary>读记住的字号（<c>ui.json</c>）；读不出来就用默认 16，不挡打开窗口。</summary>
    public static double Read()
    {
        string path = ConfigStore.ConfigPath;
        if (string.IsNullOrEmpty(path)) return Default;
        try
        {
            return Normalize(UiStore.Read(path).TextWindowFontSize);
        }
        catch (Exception ex)
        {
            AppLog.Warn("TextWindow", "读字号失败：" + ex.Message);
            return Default;
        }
    }

    /// <summary>把字号写回 <c>ui.json</c>；记不住不是错误，只写日志。</summary>
    public static void Save(double size)
    {
        string path = ConfigStore.ConfigPath;
        if (string.IsNullOrEmpty(path)) return;
        double normalized = Normalize(size);
        try
        {
            UiStore.Modify(path, ui => ui.TextWindowFontSize = normalized);
        }
        catch (Exception ex)
        {
            AppLog.Warn("TextWindow", "记字号失败：" + ex.Message);
        }
    }

    /// <summary>一个窗口改了字号后通知其它窗口（各窗口只应用，不再重复写盘）。</summary>
    public static void Publish(double size) => Changed?.Invoke(Normalize(size));
}
