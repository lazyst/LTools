using System;
using System.Linq;
using System.Windows;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Link;
using LTools.Native;
using LTools.Views;

namespace LTools.Features.Units.Screen;

/// <summary>屏幕取色：弹一次取色遮罩，把用户点的那一处颜色与坐标交给流程。</summary>
/// <remarks>
/// <para>
/// 选取链路与「屏幕取点」完全同源（<see cref="ScreenPicker"/> + <see cref="ScreenPickerWindow"/>）：
/// 最小化 LTools 自己的窗口、冻结光标所在显示器、十字准线 + 放大镜；单击确认，右键 / Esc 取消。
/// 差别只有「放大镜显示、信息行先报色值」这两处既有分支，没有第二套遮罩。
/// </para>
/// <para>
/// **取消不是失败**：返回 <c>found = false</c>、<c>color</c> 为空串，由调用方用「如果」判断
/// （与取点同口径）。坐标是虚拟桌面物理像素。
/// </para>
/// </remarks>
public sealed class PickColorUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "screen.pickColor",
        Name = "屏幕取色",
        Category = "屏幕",
        Icon = "color",
        Description = "弹一次取色遮罩，输出用户点的那一处的颜色（#RRGGBB）与坐标；取消时 found = false，不报错",
        Kind = UnitKind.pure,
        RequiresHuman = true,
        Outputs = new[]
        {
            new OutputSpec("color", "颜色", ValueKind.text, "pickedColor", Description: "取到的颜色，形如 #RRGGBB"),
            new OutputSpec("x", "X", ValueKind.number, "pickX", Description: "取色点的屏幕绝对坐标 X"),
            new OutputSpec("y", "Y", ValueKind.number, "pickY", Description: "取色点的屏幕绝对坐标 Y"),
            new OutputSpec("found", "取到色", ValueKind.@bool, Description: "是否取到色；用户取消时为 false，不是错误"),
            new OutputSpec("value", "完整结果", ValueKind.@object, Description: "整步结果（含以上各项），一般不需要"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        var app = Application.Current ?? throw ActionErrors.Precondition("界面未初始化，无法在屏幕上取色");

        using var _ = RecordingIndicatorWindow.SuppressForCapture();
        using var suppressed = ToastService.SuppressForCapture();

        // 界面归宿主：转过去弹遮罩；没连上再本地弹（与取点同一条降级路径）。
        UiPickPointReply? remote = UiBridge.TryPickColor(ctx.Token);
        bool ok;
        string color;
        int x;
        int y;
        if (remote != null)
        {
            ok = remote.Ok;
            color = remote.Color;
            x = remote.X;
            y = remote.Y;
        }
        else
        {
            (ok, color, x, y) = app.Dispatcher.Invoke(() =>
            {
                Window? owner = app.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? app.MainWindow;
                bool picked = ScreenPicker.TryPickColor(owner, out string hex, out int px, out int py);
                return (picked, hex, px, py);
            });
        }

        if (!ok)
        {
            AppLog.Info("PickColor", "屏幕取色：用户取消");
            ctx.SetOutput("color", Value.FromText(""));
            ctx.SetOutput("x", Value.FromNumber(0));
            ctx.SetOutput("y", Value.FromNumber(0));
            ctx.SetOutput("found", Value.FromBool(false));
            ctx.SetOutput("value", UnitValues.NotFound());
            return;
        }

        AppLog.Info("PickColor", $"屏幕取色：{color} @ {x},{y}");
        ctx.SetOutput("color", Value.FromText(color));
        ctx.SetOutput("x", Value.FromNumber(x));
        ctx.SetOutput("y", Value.FromNumber(y));
        ctx.SetOutput("found", Value.FromBool(true));
        ctx.SetOutput("value", Value.Object(
            ("color", Value.FromText(color)),
            ("x", Value.FromNumber(x)),
            ("y", Value.FromNumber(y))));
    }
}
