using System;
using System.Drawing;
using LTools.Core.Actions;
using LTools.Native;
using LTools.Views;

namespace LTools.Features.Units.Screen;

/// <summary>
/// 等待一块屏幕区域发生变化（<c>screen.waitChange</c>）：先拍基线，之后按间隔比像素。
/// </summary>
/// <remarks>
/// <para>
/// 「等页面渲染完 / 等列表刷新 / 等那张图换掉」这类事，用「等文字」顶不上——每次 OCR 几百毫秒，
/// 高频轮询太贵；像素比对便宜得多，所以这里单独一个单元。
/// </para>
/// <para>
/// **超时不是失败**：返回 <c>changed = false</c>，配「如果」决定要不要当失败（与 <c>window</c> 的 wait 操作同口径）。
/// 基线在进入这一步时拍，所以它等的是「这一步之后的变化」——放在点击 / 提交之后才等得到东西。
/// </para>
/// <para>
/// 自动化指示器是置顶窗口，整段等待期间只收起一次（别每轮收放，会闪）。
/// </para>
/// </remarks>
public sealed class WaitChangeUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "screen.waitChange",
        Name = "等待区域变化",
        Category = "屏幕",
        Icon = "clock",
        Kind = UnitKind.pure,
        Description = "区域内像素变化超过阈值就继续；超时返回 changed = false，不是失败",
        Inputs = new[]
        {
            new InputSpec("region", "区域", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("foreground"), Options: ScreenArgs.Regions,
                Description: "盯哪一块；要盯某个固定位置就选「固定区域」再框一下",
                OptionParams: OptionMap.Of(
                    ("foreground", []),
                    ("screen", []),
                    ("rect", ["rect"]))),
            new InputSpec("rect", "固定区域", ValueKind.text, InputEditor.region),
            new InputSpec("timeoutMs", "最多等", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(10_000),
                Description: "最多等多久（毫秒）：0 = 只比一次；-1 = 一直等到变化（按停止热键结束）；最多 10 分钟",
                SpecialValues: SpecialValueList.Of(
                    ("只比一次", "0", null),
                    ("一直等", "-1", "按停止热键结束"))),
            new InputSpec("threshold", "变化超过百分之几", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(1),
                Description: "区域里超过这个比例的像素变了才算「变化」（0 = 任何一点变化就算，噪声也会触发；" +
                    "整块内容换掉大约是 100）",
                SpecialValues: SpecialValueList.Of(("任何一点变化", "0", "噪声也会触发"))),
            new InputSpec("intervalMs", "检查间隔", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(300), Advanced: true,
                Description: "多久比一次（毫秒），最短 50"),
            new InputSpec("tolerance", "单像素容差", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(24), Advanced: true,
                Description: "0–255：单个像素三个通道差多少以内算「没变」；调大可以忽略抗锯齿和半透明阴影的抖动"),
        },
        Outputs = new[]
        {
            new OutputSpec("changed", "变化了", ValueKind.@bool, "areaChanged",
                Description: "有没有等到变化；超时为假，不是错误"),
            new OutputSpec("diff", "变化比例", ValueKind.number, "areaDiff",
                Description: "最后这次比较的变化百分比（0–100），超时也能看还差多少"),
            new OutputSpec("elapsed", "等了多久", ValueKind.number, "waitElapsed",
                Description: "从进入这一步到变化（或超时）的毫秒数"),
            new OutputSpec("value", "完整结果", ValueKind.@object,
                Description: "整步结果（含以上各项），一般不需要，除非要整体传给子动作或打印调试"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        ImageRegion region = ScreenArgs.ParseRegion(args.Text("region"));
        int[]? rect = ScreenArgs.ParseRect(args);
        var (x, y, w, h) = ScreenRegion.Resolve(region, rect);
        if (w <= 0 || h <= 0) throw new ActionException($"等待变化的区域无效：{x},{y} · {w}×{h}");

        long started = Environment.TickCount64;
        int timeout = Timeouts.Normalize(args.Number("timeoutMs"));
        long limit = Timeouts.Loop(timeout);
        int interval = (int)Math.Clamp(args.Number("intervalMs"), 50, 5_000);
        double threshold = Math.Clamp(args.Number("threshold"), 0, 100);
        int tolerance = (int)Math.Clamp(args.Number("tolerance"), 0, 255);

        using var _ = RecordingIndicatorWindow.SuppressForCapture();
        using Bitmap baseline = ScreenCapture.Capture(x, y, w, h);

        while (true)
        {
            ctx.EnterIteration();

            double diff;
            using (Bitmap now = ScreenCapture.Capture(x, y, w, h))
                diff = Math.Round(ScreenDiff.Ratio(baseline, now, tolerance) * 100.0, 2);

            long elapsed = Environment.TickCount64 - started;
            bool changed = diff >= threshold;

            ctx.SetOutput("changed", Value.FromBool(changed));
            ctx.SetOutput("diff", Value.FromNumber(diff));
            ctx.SetOutput("elapsed", Value.FromNumber(elapsed));
            ctx.SetOutput("value", Value.Object(
                ("changed", Value.FromBool(changed)),
                ("diff", Value.FromNumber(diff)),
                ("elapsed", Value.FromNumber(elapsed)),
                ("text", Value.FromText(changed ? "已变化" : "没有变化"))));

            if (changed) return;

            // 超时只是 changed = false，不抛错：要不要当失败由调用方用「如果」决定。
            if (elapsed >= limit) return;

            int slice = (int)Math.Min(interval, Math.Max(1, limit - elapsed));
            if (!ctx.Wait(slice))
                throw new ActionAbortedException("已停止", userCancelled: true);
        }
    }
}
