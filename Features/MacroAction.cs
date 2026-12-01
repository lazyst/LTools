using System;
using LTools.Config;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Features.Floating;
using LTools.Features.Panel;

namespace LTools.Features;

/// <summary>
/// 键鼠回放与动作之间的唯一桥梁：**一个键鼠回放动作就是一个「1 步 · input.macro」的动作**，
/// 录制数据就在那一步的 <c>data</c> 参数里。
/// </summary>
/// <remarks>
/// <para>
/// 没有第二种形状：不存在「宏文件 + 引用它的动作」这层。识别方式是结构判定（<see cref="IsMacro(ActionDto?)"/>：
/// 单步 + <c>input.macro</c>），只用于界面（显示回放卡片、摘要、重录），执行不区分——它本来就是普通动作。
/// </para>
/// <para>
/// 复制动作会把那段数据一起带走（它只是步骤参数），删动作就是删数据；没有 Id、孤儿文件与回收。
/// 组合动作里的那一步也自带一份拷贝，要复用得先「从键鼠回放复制」。
/// </para>
/// </remarks>
internal static class MacroAction
{
    /// <summary>键鼠回放的动作单元键。</summary>
    public const string UnitKey = "input.macro";

    /// <summary>键鼠回放动作的默认图标。</summary>
    public const string Icon = "record";

    /// <summary>录制数据的参数键（与 <c>MacroUnit.DataKey</c> 同一个）。</summary>
    public const string DataKey = "data";

    /// <summary>动作是不是「一个键鼠回放」。</summary>
    public static bool IsMacro(ActionDto? action) => StepOf(action?.Program) != null;

    /// <summary>动作体是不是「一个键鼠回放」：单步 + 键鼠回放动作单元。</summary>
    public static bool IsMacro(ActionProgram? program) => StepOf(program) != null;

    /// <summary>那一步（不是键鼠回放动作时返回 null）。</summary>
    public static Step? StepOf(ActionProgram? program) =>
        program is { Steps.Count: 1 } &&
        string.Equals(program.Steps[0].Unit, UnitKey, StringComparison.OrdinalIgnoreCase)
            ? program.Steps[0]
            : null;

    /// <summary>动作里那段录制数据；没有 / 解析不出返回 null。</summary>
    public static MacroData? DataOf(ActionDto? action) => DataOf(action?.Program);

    /// <summary>动作体里那段录制数据；没有 / 解析不出返回 null。</summary>
    public static MacroData? DataOf(ActionProgram? program)
    {
        Step? step = StepOf(program);
        return step == null ? null : MacroData.Parse(ProgramWalker.LiteralText(step, DataKey));
    }

    /// <summary>动作体：一步键鼠回放（数据 + 回放参数）。</summary>
    public static ActionProgram ProgramFor(MacroData data, MacroPlayback playback)
    {
        MacroPlayback p = playback.Normalized();

        Step step = Step.Of(UnitKey);
        step.In[DataKey] = StepArg.FromText(data.Serialize());
        step.In["speed"] = StepArg.FromNumber(p.Speed);
        step.In["loops"] = StepArg.FromNumber(p.Loops);
        step.In["countdownMs"] = StepArg.FromNumber(p.CountdownMs);
        step.In["gapMs"] = StepArg.FromNumber(p.GapMs);
        step.In["content"] = StepArg.FromText(MacroPlaybackContents.Id(p.Content));

        return new ActionProgram { Steps = { step } };
    }

    /// <summary>把录好的数据挂成一个新动作（面板 / 快捷键上的引用不用重建）。</summary>
    /// <returns>动作 Id；数据为空时返回 null。</returns>
    public static string? Attach(MacroData data, string name)
    {
        if (data == null || data.IsEmpty) return null;

        var action = new ActionDto
        {
            Name = string.IsNullOrWhiteSpace(name) ? DefaultName() : name.Trim(),
            Icon = Icon,
            // 键鼠回放就是简单动作：面板 / 设置里的「编辑」开简单动作表单（数据行 + 回放参数）。
            SimpleKind = SimpleActions.ReplayMacro,
            Program = ProgramFor(data, MacroPlayback.FromSettings()),
        };

        if (!ConfigStore.AddAction(action)) return null;
        ConfigStore.Save();
        RefreshPanels();
        return action.Id;
    }

    /// <summary>没给名字时的默认名（与录制器同一个写法）。</summary>
    public static string DefaultName() => "录制 " + DateTime.Now.ToString("MM-dd HH:mm:ss");

    /// <summary>把键鼠回放动作放进面板「当前全局场景」的第一个分组；已在任意分组里就不动。</summary>
    /// <returns>放进的分组名；没放（已在别处 / 面板不可用）返回 null。</returns>
    public static string? PlaceOnPanel(string actionId)
    {
        if (string.IsNullOrWhiteSpace(actionId)) return null;
        if (PanelLibrary.FindReferences(actionId).Count > 0) return null;

        var scene = PanelLibrary.ActiveGlobalScene();
        if (scene == null)
        {
            scene = PanelLibrary.NewScene("常用", "star");
            PanelLibrary.Current.Global.Scenes.Add(scene);
            PanelLibrary.Current.Global.ActiveSceneId = scene.Id;
        }
        if (scene.Groups.Count == 0) scene.Groups.Add(PanelLibrary.NewGroup("录制"));
        var group = scene.Groups[0];
        group.Actions.Add(actionId);
        PanelLibrary.Save();
        RefreshPanels();
        return group.Name;
    }

    /// <summary>动作显示用的一行摘要，如「12.3 秒 · 428 事件」；不是键鼠回放返回 null。</summary>
    public static string? SummaryOf(ActionDto? action)
    {
        if (!IsMacro(action)) return null;
        return DataOf(action)?.Summary ?? "还没有录制数据";
    }

    /// <summary>那一步的回放参数（读不到 / 不是键鼠回放时按默认）。</summary>
    public static MacroPlayback PlaybackOf(ActionProgram? program)
    {
        Step? step = StepOf(program);
        if (step == null) return MacroPlayback.Default;

        return new MacroPlayback(
            Number(step, "speed", 1),
            (int)Number(step, "loops", 1),
            (int)Number(step, "countdownMs", 0),
            MacroPlaybackContents.Parse(Text(step, "content")),
            (int)Number(step, "gapMs", 0)).Normalized();
    }

    private static double Number(Step step, string key, double fallback)
    {
        if (!step.In.TryGetValue(key, out var arg) || arg.Kind != StepArgKind.literal) return fallback;
        return arg.Literal.Kind == ValueKind.number ? arg.Literal.AsNumber() : fallback;
    }

    private static string Text(Step step, string key) =>
        step.In.TryGetValue(key, out var arg) && arg.Kind == StepArgKind.literal
            ? arg.Literal.AsText()
            : "";

    /// <summary>面板窗口开着的时候，数据改了要把磁贴重建一次。</summary>
    private static void RefreshPanels()
    {
        try { FloatingManager.RefreshAll(); }
        catch (Exception ex) { AppLog.Warn("MacroAction", $"刷新悬浮项失败：{ex.Message}"); }
    }
}
