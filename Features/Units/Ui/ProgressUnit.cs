using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using LTools.Core.Actions;
using LTools.Core.Link;

namespace LTools.Features.Units.Ui;

/// <summary>
/// 进度窗（<c>ui.progress</c>）：一扇带百分比的窗口，显示后动作继续跑。
/// </summary>
/// <remarks>
/// <para>
/// <c>mode</c> = <c>show</c> / <c>update</c> / <c>close</c>；同一个 <c>key</c> 只开一扇窗并就地更新，
/// 循环里反复刷新不会刷出一屏。留空 = 默认那一扇。
/// </para>
/// <para>
/// 窗口归普通权限宿主：这里只经 <see cref="UiBridge"/> 发请求。宿主没连上时回退成
/// <c>shown = false</c>，动作照常往下走，不自己开窗、也不把进度当成失败。
/// </para>
/// <para>
/// 非注入类，不进输入闸；停止热键会关掉本次显示过的进度窗。
/// </para>
/// </remarks>
public sealed class ProgressUnit : IStepUnit
{
    private static readonly string[] Modes = { "show", "update", "close" };

    private static readonly IReadOnlyDictionary<string, string> ModeLabels =
        new Dictionary<string, string>
        {
            ["show"] = "显示",
            ["update"] = "更新",
            ["close"] = "关闭窗口",
        };

    /// <summary>本次运行显示过的进度键：停止热键只给每扇窗登记一次关闭回调。</summary>
    private static readonly ConditionalWeakTable<ActionRunState, ConcurrentDictionary<string, byte>> StopHooks = new();

    public UnitSpec Spec { get; } = new()
    {
        Key = "ui.progress",
        Name = "进度窗",
        Category = "界面交互",
        Icon = "refresh",
        Description = "带百分比的进度窗：显示后继续跑，同一「复用键」按 key 就地更新，不阻塞后续步骤",
        Inputs = new[]
        {
            new InputSpec("mode", "方式", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("show"), Options: Modes, Labels: ModeLabels,
                Description: "显示 = 打开或复用窗口；更新 = 同一复用键就地改百分比；关闭窗口 = 关掉那一扇"),
            new InputSpec("value", "百分比", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(0),
                Description: "0–100；越界按边界收（<0 当 0，>100 当 100）"),
            new InputSpec("text", "说明", ValueKind.text, InputEditor.multiline,
                Description: "进度条上方的说明文字；留空不显示"),
            new InputSpec("title", "标题", ValueKind.text, Default: Value.FromText("进度"),
                Description: "窗口标题；更新时留空沿用原标题"),
            new InputSpec("key", "复用键", ValueKind.text,
                Description: "同一个键只开一扇窗并就地更新；留空 = 默认那一扇",
                SpecialValues: SpecialValueList.Of(("默认那一扇", "", null))),
        },
        Outputs = new[]
        {
            new OutputSpec("shown", "已显示", ValueKind.@bool,
                Description: "显示 / 更新：窗口在显示中；关闭窗口：真的关掉了一扇（本来没有为 false）"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string mode = NormalizeMode(args.Text("mode"));
        string key = args.Text("key").Trim();
        string title = args.Text("title").Trim();
        double value = ClampPercent(args.Number("value"));
        string text = args.Text("text");

        bool? shown = UiBridge.TryProgress(mode, key, title, value, text, ctx.Token);
        ctx.SetOutput("shown", Value.FromBool(shown ?? false));

        if (shown == true && mode != "close") HookStop(ctx, key);
    }

    /// <summary>缺省 = show；只认三个同族取值，别的写法按 precondition 报。</summary>
    internal static string NormalizeMode(string? mode)
    {
        string text = (mode ?? "").Trim().ToLowerInvariant();
        if (text.Length == 0) return "show";
        if (text is "show" or "update" or "close") return text;
        throw ActionErrors.Precondition("mode 只认 show / update / close");
    }

    /// <summary>百分比按 0–100 收边；非有限数当 0。</summary>
    internal static double ClampPercent(double value) =>
        Math.Clamp(double.IsFinite(value) ? value : 0, 0, 100);

    /// <summary>
    /// 停止热键关窗：每扇进度窗只在本次运行里登记一次，避免循环里堆积回调。
    /// 关闭请求走后台，不在停止那一刻阻塞。
    /// </summary>
    private static void HookStop(StepContext ctx, string key)
    {
        ConcurrentDictionary<string, byte> keys = StopHooks.GetOrCreateValue(ctx.State);
        if (!keys.TryAdd(key, 1)) return;

        ctx.Token.Register(() => _ = Task.Run(() =>
        {
            try { UiBridge.TryProgress("close", key, "", 0, "", CancellationToken.None); }
            catch { /* 停止时宿主可能已经退出：关不掉就算了 */ }
        }));
    }
}
