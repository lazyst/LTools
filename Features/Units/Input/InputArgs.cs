using LTools.Core.Actions;
using LTools.Features;

namespace LTools.Features.Units.Input;

/// <summary>键鼠与点击类单元共用的参数读取 / 等待小工具（只有一份，不复制到各单元）。</summary>
internal static class InputArgs
{
    public static string TextArg(StepArgs args, string key)
    {
        Value? value = args.TryGet(key);
        return value == null ? "" : value.AsText();
    }

    public static bool BoolArg(StepArgs args, string key, bool fallback)
    {
        Value? value = args.TryGet(key);
        if (value == null) return fallback;
        if (value.Kind == ValueKind.text && value.AsText().Trim().Length == 0) return fallback;
        return value.AsBool();
    }

    public static double Num(StepArgs args, string key, double fallback = 0)
    {
        Value? value = args.TryGet(key);
        if (value == null || (value.Kind == ValueKind.text && value.AsText().Trim().Length == 0))
            return fallback;
        return value.AsNumber();
    }

    public static double PerOpDefault(StepArgs args, string key, double fallback) =>
        args.Written(key) ? Num(args, key, fallback) : fallback;

    public static void Wait(StepContext ctx, int ms)
    {
        if (!ctx.Wait(ms)) throw new ActionAbortedException("已停止", userCancelled: true);
    }

    public static MouseActionKind ParseMouse(string text) => (text ?? "").Trim().ToLowerInvariant() switch
    {
        "doubleClick" or "doubleclick" => MouseActionKind.doubleClick,
        "rightClick" or "rightclick" => MouseActionKind.rightClick,
        "middleClick" or "middleclick" => MouseActionKind.middleClick,
        _ => MouseActionKind.click,
    };
}
