using System;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Features;

namespace LTools.Features.Units.Ui;

/// <summary>提示弹窗：屏幕某个角显示一段文字，投递到 UI 线程即返回，不阻塞后续步骤。</summary>
public sealed class ToastUnit : IStepUnit
{
    private static readonly string[] Positions =
    {
        "default", "bottomRight", "bottomLeft", "bottomCenter", "topRight", "topLeft", "topCenter",
    };

    public UnitSpec Spec { get; } = new()
    {
        Key = "ui.toast",
        Name = "消息提示",
        Category = "界面交互",
        Icon = "toast",
        Description = "显示一条提示，不阻塞后续步骤、不抢焦点；同一「去重键」的提示会就地更新而不是堆叠",
        Inputs = new[]
        {
            new InputSpec("text", "内容", ValueKind.text, InputEditor.multiline, Required: true),
            new InputSpec("title", "标题", ValueKind.text),
            new InputSpec("durationMs", "停留毫秒", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(ToastService.DefaultDurationMs),
                Description: "到点自动消失；0 = 一直显示（要自己点掉，模态窗口打开时点不动，尽量别用）",
                SpecialValues: SpecialValueList.Of(("一直显示", "0", "要自己点掉"))),
            new InputSpec("position", "位置", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("default"), Options: Positions),
            new InputSpec("key", "去重键", ValueKind.text),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string text = args.Text("text");
        if (text.Length == 0) return;   // 空内容没什么可看的，和旧实现一致

        string title = args.Text("title").Trim();
        int duration = (int)Math.Clamp(args.Number("durationMs"), 0, 600_000);
        string key = args.Text("key").Trim();

        ToastService.ShowExplicit(text, title.Length == 0 ? null : title, duration, ToastKind.info,
            ResolvePosition(args.Text("position")), key.Length == 0 ? null : key);
    }

    /// <summary>位置键 → 枚举；「跟随设置」交给 <c>ToastService</c> 的默认位置，不在这里二次读配置。</summary>
    private static ToastPosition ResolvePosition(string key)
    {
        key = (key ?? "").Trim();
        if (key.Length == 0 || key.Equals("default", StringComparison.OrdinalIgnoreCase))
            return ToastService.ResolveDefaultPosition();

        return Enum.TryParse<ToastPosition>(key, ignoreCase: true, out var position)
            ? position
            : ToastPosition.bottomRight;
    }
}
