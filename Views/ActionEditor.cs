using System;
using System.Windows;
using LTools.Core.Actions;
using LTools.Core.Storage;
using LTools.Features;
using LTools.Features.Script;

namespace LTools.Views;

/// <summary>
/// 动作编辑统一入口（W4 起指向 <see cref="ActionEditorWindow"/>）。
/// 所有调用点只走这里，不自行判断类型。
/// </summary>
/// <remarks>
/// <para>
/// **默认非模态**（<see cref="Open"/> / <see cref="OpenSubAction"/>）：编辑器开着时，设置页、面板、
/// 其它窗口照样能操作——以前用 <c>ShowDialog</c>，WPF 会把同一 UI 线程上的窗口全禁用。
/// 保存后由回调接管「写库 + 刷新列表」，调用点别再写「Show 完返回结果再保存」。
/// </para>
/// <para>
/// <see cref="ShowModal"/> 只给「调用方自己也是模态窗口」的入口（如动作池选择器）：在模态里再开
/// 一个非模态窗口没有意义。确认框 / 选择器这类本来就要先回答再继续的，也仍保持模态。
/// </para>
/// <para>
/// **编辑器不主动置顶**（2026-11-15 按用户要求取消）：写动作常常要切到别的程序里对照 / 取坐标，
/// 置顶的编辑器正好挡在那上面。它 <c>ShowInTaskbar</c>，被盖住也能从任务栏点回来；
/// <c>Owner</c> 仍然传，所以它至少压在宿主之上、并随宿主最小化。
/// 例外是宿主本身置顶（钉住的面板 / 钉住的设置窗）：此时编辑器跟随宿主置顶，否则会被盖住；
/// 面板关掉时由 <see cref="SuperPanel.ReleaseAdoptedWindows"/> 一起摘掉 Owner 与置顶。
/// **同一个动作只开一个编辑器**（<see cref="SingleEditor"/>）：第二个入口把已有的拉到前面，
/// 否则两边各拿一份快照、后保存的会把对方刚改的步骤盖掉。
/// **新建动作先分配 Id**：编辑期框选 / 粘贴的图要落在 <c>actions/&lt;id&gt;/files</c>，
/// 而保存（<c>ActionWrites.Add</c>）只在 Id 为空时才补一个。取消编辑留下的空壳目录由
/// 关闭时清理 + 启动时的 <c>ActionStore.SweepEmptyActionDirs</c> 收进 trash。
/// </remarks>
internal static class ActionEditor
{
    /// <summary>
    /// 非模态打开动作编辑器；点「确定」并且保存成功后回调。<paramref name="existing"/> = null 表示新建
    /// （空动作 + 工具箱）。<paramref name="onSaved"/> 在窗口关闭后按 UI 线程回调，取消不会调。
    /// </summary>
    /// <param name="resourceRoot">草稿的资源根（<c>staging/&lt;id&gt;/files</c>）：编辑草稿时传它，
    /// 编辑器里的测试与校验才认 <c>files/x.png</c>；正式动作不传，自动取它自己的
    /// <c>actions/&lt;id&gt;/files</c>。</param>
    /// <param name="shape">动作形态；不传就按 <see cref="ActionShapes.Of"/> 派生。
    /// 新建脚本动作时传 <see cref="ActionShape.script"/>，直接进脚本窗口并带上起始模板。</param>
    public static void Open(Window? owner, string title, ActionDto? existing, Action<ActionDto> onSaved,
        string? resourceRoot = null, ActionShape? shape = null, bool topmost = false,
        Func<ActionDto, string?>? autoSave = null)
    {
        existing ??= new ActionDto { Id = ActionRegistry.NextId(), Icon = IconCatalog.Default };

        if ((shape ?? ActionShapes.Of(existing.Program)) == ActionShape.script)
        {
            OpenScript(owner, title, existing, onSaved, resourceRoot, topmost, autoSave);
            return;
        }

        string? key = KeyOf(existing, resourceRoot);
        if (SingleEditor.Reveal(key)) return;

        var dlg = new ActionEditorWindow(title, existing)
        {
            Owner = owner,
            // 不强制置顶；跟随宿主（钉住面板是置顶的，编辑器也得在它上面）。没有宿主 / 宿主不置顶 => false。
            Topmost = topmost || (owner?.Topmost ?? false),
            ResourceRoot = resourceRoot ?? ActionStore.EditorResourceRootFor(existing.Id),
            AutoSaveActionHandler = autoSave,
        };
        Features.SuperPanel.AdoptWindow(dlg);

        Track(key, dlg, () =>
        {
            if (dlg.Result is { } saved) onSaved(saved);
        });
    }

    /// <summary>脚本动作：独立窗口，写源码就是编辑动作本体（保存走同一套签名同步）。</summary>
    private static void OpenScript(Window? owner, string title, ActionDto existing,
        Action<ActionDto> onSaved, string? resourceRoot, bool topmost = false,
        Func<ActionDto, string?>? autoSave = null)
    {
        // 脚本动作窗口的保存仍走自己的确定 / 关闭流程（源码即正文）；autoSave 预留同签名，不改变脚本窗口语义。
        _ = autoSave;
        string? key = KeyOf(existing, resourceRoot);
        if (SingleEditor.Reveal(key)) return;

        ActionDto dto = existing.Clone();
        if (string.IsNullOrWhiteSpace(dto.Id)) dto.Id = ActionRegistry.NextId();
        if (string.IsNullOrWhiteSpace(dto.Name)) dto.Name = title;
        if (string.IsNullOrWhiteSpace(dto.Icon) || dto.Icon == IconCatalog.Default) dto.Icon = "script";

        ActionProgram program = ActionShapes.IsScript(dto.Program)
            ? dto.Program!.Clone()
            : ScriptActionDocument.NewProgram(dto.Name);
        program.Id = dto.Id;
        program.Name = dto.Name;
        program.Icon = dto.Icon!;
        dto.Program = program;

        var dlg = new ScriptActionWindow(dto, program, resourceRoot ?? ActionStore.EditorResourceRootFor(dto.Id))
        {
            Owner = owner,
            Topmost = topmost || (owner?.Topmost ?? false),
        };
        Features.SuperPanel.AdoptWindow(dlg);

        Track(key, dlg, () =>
        {
            if (dlg.Result is { } saved) onSaved(saved);
        });
    }

    /// <summary>
    /// 非模态编辑全局子动作；「确定」且保存后回调。<paramref name="existing"/> = null 表示新建。
    /// </summary>
    /// <param name="resourceRoot">覆盖素材根（草稿 / 复制来源）；不传就用这个子动作自己的 <c>files/</c>。</param>
    public static void OpenSubAction(Window? owner, string title, SubActionDef? existing,
        Action<SubActionDef> onSaved, string? resourceRoot = null, bool topmost = false,
        Func<SubActionDef, string?>? autoSave = null)
    {
        string? key = string.IsNullOrWhiteSpace((existing?.Id ?? "").Trim())
            ? null
            : "subaction:" + existing!.Id.Trim();
        if (SingleEditor.Reveal(key)) return;

        var dlg = ActionEditorWindow.ForSubAction(title, existing);
        dlg.Owner = owner;
        dlg.Topmost = topmost || (owner?.Topmost ?? false);
        if (!string.IsNullOrWhiteSpace(resourceRoot)) dlg.ResourceRoot = resourceRoot;
        dlg.AutoSaveSubActionHandler = autoSave;
        Features.SuperPanel.AdoptWindow(dlg);

        Track(key, dlg, () =>
        {
            if (dlg.SubResult is { } saved) onSaved(saved);
        });
    }

    /// <summary>
    /// 模态打开并返回结果：**只在调用方自己就是模态窗口时用**（在模态对话框里再开非模态没有意义）。
    /// 取消 / 已经有同一个动作的编辑器时返回 null。
    /// </summary>
    public static ActionDto? ShowModal(Window? owner, string title, ActionDto? existing,
        string? resourceRoot = null, Func<ActionDto, string?>? autoSave = null)
    {
        existing ??= new ActionDto { Id = ActionRegistry.NextId(), Icon = IconCatalog.Default };

        string? key = KeyOf(existing, resourceRoot);
        if (SingleEditor.Reveal(key)) return null;

        var dlg = new ActionEditorWindow(title, existing)
        {
            ResourceRoot = resourceRoot ?? ActionStore.EditorResourceRootFor(existing.Id),
            AutoSaveActionHandler = autoSave,
            ReturnResultOnAutoSave = true,
        };

        SingleEditor.Track(key, dlg);
        try
        {
            WindowDialogs.ShowDialog(dlg, owner);
        }
        finally
        {
            SingleEditor.Release(key, dlg);
        }

        return dlg.Result;
    }

    /// <summary>登记 + 显示 + 关窗时注销并回调（非模态路径共用）。</summary>
    private static void Track(string? key, Window window, Action onClosed)
    {
        SingleEditor.Track(key, window);
        WindowFront.Attach(window);
        window.Closed += (_, _) =>
        {
            SingleEditor.Release(key, window);
            onClosed();
        };
        window.Show();
    }

    /// <summary>
    /// 同一个动作的键：有 Id 用 Id；草稿（还没采纳，没有动作 Id）按它自己的资源根认；
    /// 连资源根都没有的调用点 → null（想同时开几个就开几个）。
    /// </summary>
    private static string? KeyOf(ActionDto? existing, string? resourceRoot)
    {
        string id = existing?.Id?.Trim() ?? "";
        if (id.Length > 0) return "action:" + id;

        string root = resourceRoot?.Trim() ?? "";
        return root.Length > 0 ? "draft:" + root : null;
    }
}
