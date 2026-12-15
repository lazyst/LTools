using System;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Ai;
using LTools.Views;

namespace LTools.Features.Panel;

/// <summary>
/// 暂存区的写操作（打开草稿 / 试运行 / 采纳 / 删除 / 清空）。
/// </summary>
/// <remarks>
/// <para>
/// 面板搬家的过渡期（<c>docs/architecture.md</c>）里，暂存区页（面板左栏与设置「动作 · 暂存区」）在普通权限
/// 宿主里也能看，但草稿目录的写入、编辑器、自动化试运行都只在提权进程做。为了不写两份逻辑，
/// 卡片 / 列表行背后的操作抽到这里：宿主经 <c>panel.op stash.*</c> 转给提权进程，提权侧再调同一份。
/// </para>
/// <para>
/// **本类不关面板**（谁调用谁负责）：未钉住由调用方先关面板；钉住时面板保留，模态框 / 编辑器由
/// <c>topmost</c> 参数抬到置顶面板 / 置顶设置窗上面，不拿隐藏的 Topmost 面板当 Owner。
/// </para>
/// </remarks>
internal static class StashOps
{
    /// <summary>卡片上的名字：草稿内容里的名称优先，其次元数据标题。</summary>
    public static string DisplayName(DraftMeta meta, ActionProgram? program)
    {
        if (!string.IsNullOrWhiteSpace(program?.Name)) return program!.Name.Trim();
        if (!string.IsNullOrWhiteSpace(meta.Title)) return meta.Title!.Trim();
        return "未命名草稿";
    }

    /// <summary>在动作 / 子动作编辑器里改草稿；保存后写回 <c>staging/&lt;id&gt;/program.json</c>。</summary>
    /// <param name="topmost">调用方宿主窗口置顶（钉住的面板 / 置顶设置窗）时，编辑器 / 提示框也置顶，不被盖住。</param>
    public static void Open(string id, bool topmost = false)
    {
        DraftSnapshot snapshot;
        try
        {
            snapshot = DraftStore.Read(id);
            if (snapshot.Program == null)
            {
                ConfirmDialog.Info(null, "打开草稿",
                    snapshot.Error ?? "草稿内容不完整，先让 AI 重新写一遍。", topmost);
                return;
            }
        }
        catch (Exception ex)
        {
            ConfirmDialog.Info(null, "打开草稿", ex.Message, topmost);
            return;
        }

        if (snapshot.Meta.Kind == DraftKind.subaction)
        {
            OpenSubAction(snapshot, topmost);
            return;
        }

        ActionProgram program = snapshot.Program;
        var draft = new ActionDto
        {
            Name = string.IsNullOrWhiteSpace(program.Name) ? "AI 草稿" : program.Name,
            Icon = string.IsNullOrWhiteSpace(program.Icon) ? IconCatalog.Default : program.Icon,
            Program = program.Clone(),
        };

        ActionEditor.Open(null, "编辑草稿 · " + draft.Name, draft, result =>
        {
            if (result.Program == null) return;

            try
            {
                DraftStore.WriteProgram(id, result.Program);
                DraftStore.Save(id, null, "在编辑器中修改");
            }
            catch (Exception ex)
            {
                ConfirmDialog.Info(null, "保存草稿失败", ex.Message, topmost);
            }
        }, DraftStore.FilesDir(id), topmost: topmost);
    }

    private static void OpenSubAction(DraftSnapshot snapshot, bool topmost)
    {
        ActionProgram program = snapshot.Program!;
        string id = DraftStore.SubActionIdOf(snapshot.Meta);
        SubActionDef def = SubActionDraft.ToDef(program, id);

        ActionEditor.OpenSubAction(null,
            "编辑子动作草稿 · " + DisplayName(snapshot.Meta, program), def, result =>
            {
                try
                {
                    ActionProgram updated = SubActionDraft.ToProgram(result, id);
                    DraftStore.WriteProgram(snapshot.Meta.Id, updated);
                    DraftStore.Save(snapshot.Meta.Id, null, "在编辑器中修改");
                }
                catch (Exception ex)
                {
                    ConfirmDialog.Info(null, "保存子动作草稿失败", ex.Message, topmost);
                }
            }, DraftStore.FilesDir(snapshot.Meta.Id), topmost);
    }

    /// <summary>试运行草稿（走 <see cref="AiRuns"/>，与 MCP 的试运行同一条路）。</summary>
    public static void Run(string id, bool topmost = false)
    {
        DraftSnapshot snapshot;
        try
        {
            snapshot = DraftStore.Read(id);
            if (snapshot.Program == null)
            {
                ConfirmDialog.Info(null, "试运行", snapshot.Error ?? "草稿内容不完整，无法试运行。", topmost);
                return;
            }
        }
        catch (Exception ex)
        {
            ConfirmDialog.Info(null, "试运行", ex.Message, topmost);
            return;
        }

        if (snapshot.Meta.Kind == DraftKind.subaction)
        {
            RunSubAction(snapshot, topmost);
            return;
        }

        ActionProgram program = snapshot.Program;
        string revision = snapshot.Revision ?? "";
        string filesDir = DraftStore.FilesDir(id);
        var validation = ActionValidator.Validate(program, revision.Length > 0 ? revision : null, filesDir,
            draftCheck: true);
        if (!validation.Ok && !ShowIssues(validation, "还不能试运行", topmost: topmost)) return;

        string name = string.IsNullOrWhiteSpace(program.Name) ? "AI 草稿" : program.Name;
        if (AiRuns.Start(id, name, program, null, filesDir, notify: true, source: RunSource.Panel) == null)
        {
            ToastService.Show("已有自动化在运行，等它结束再试", "试运行", 3000, ToastKind.warning);
            return;
        }
        ToastService.Show("试运行中（停止热键可中止）", name, 3000, ToastKind.info);
    }

    private static void RunSubAction(DraftSnapshot snapshot, bool topmost)
    {
        var check = SubActionDraftRunner.Check(snapshot);
        if (!check.Ok)
        {
            ShowIssues(check, "还不能试运行", allowContinue: false, topmost: topmost);
            return;
        }

        SubActionDef def = SubActionDraft.ToDef(snapshot.Program!, DraftStore.SubActionIdOf(snapshot.Meta));
        var inputs = ParamInputDialog.Ask(null,
            DisplayName(snapshot.Meta, snapshot.Program) + " · 输入", def.Variables, topmost: topmost);
        if (inputs == null) return;

        string name = string.IsNullOrWhiteSpace(snapshot.Program!.Name)
            ? "子动作草稿"
            : snapshot.Program.Name;
        try
        {
            AiRun? run = SubActionDraftRunner.Start(snapshot, inputs, null, null,
                notify: true, source: RunSource.SubAction);
            if (run == null)
            {
                ToastService.Show("已有自动化在运行，等它结束再试", "试运行", 3000, ToastKind.warning);
                return;
            }
        }
        catch (Exception ex)
        {
            ConfirmDialog.Info(null, "试运行", ex.Message, topmost);
            return;
        }

        ToastService.Show("试运行中（停止热键可中止）", name, 3000, ToastKind.info);
    }

    /// <summary>
    /// 采纳草稿：<paramref name="mode"/> = <c>new</c>（新动作）/ <c>replace</c>（覆盖来源动作）。
    /// <paramref name="groupId"/> 非空时顺手把动作插进那个分组（「采纳到场景」）——
    /// 已经采纳过一次的直接复用那颗动作，不再造一个同名副本。
    /// </summary>
    public static void Promote(string id, string mode, string? groupId = null, bool topmost = false)
    {
        var meta = DraftStore.Find(id);
        if (meta == null) return;

        bool replace = string.Equals(mode, "replace", StringComparison.OrdinalIgnoreCase);
        string title = DisplayName(meta, null);

        if (meta.Kind == DraftKind.subaction)
        {
            PromoteSubAction(meta, replace, topmost);
            return;
        }


        if (replace)
        {
            // 采纳前先看清楚：草稿与来源动作的步骤级差异（同 StashPane 原来的确认框）。
            var baseAction = ActionRegistry.FindById(meta.BaseActionId ?? "");
            if (baseAction == null)
            {
                ConfirmDialog.Info(null, "覆盖原动作",
                    $"草稿的来源动作「{meta.BaseActionId}」已经不存在了，只能「采纳为新动作」。", topmost);
                return;
            }

            var draft = DraftStore.Read(id).Program;
            if (draft == null)
            {
                ConfirmDialog.Info(null, "覆盖原动作",
                    "这份草稿的内容读不出来（program.json 缺失或损坏），先刷新暂存区再试。", topmost);
                return;
            }

            var diff = new ProgramDiffDialog(null,
                "覆盖原动作",
                $"用草稿「{title}」覆盖动作「{baseAction.Name}」：",
                baseAction.Program, draft, "覆盖", topmost);
            if (diff.ShowDialog() != true) return;
        }

        try
        {
            // 采纳到场景：PromotedActionId 还在且动作没被删 → 直接把那一份放上板，别再新建一个同名的。
            if (groupId != null && !replace
                && !string.IsNullOrWhiteSpace(meta.PromotedActionId)
                && ActionRegistry.FindById(meta.PromotedActionId!) != null)
            {
                AddToGroup(groupId, meta.PromotedActionId!);
                return;
            }

            string? revision = DraftStore.Read(id).Revision;
            var result = DraftPromoter.Promote(id, replace ? "replace" : "new", revision);

            if (groupId != null) AddToGroup(groupId, result.ActionId);
        }
        catch (Exception ex)
        {
            // 采纳失败一律用常驻提示：新建时面板还开着，模态框会被 Topmost 面板挡住；按草稿 id 去重。
            ToastService.Show(ex.Message, "采纳失败", ToastService.LongMs, ToastKind.error, key: "stash:" + id);
        }
    }

    /// <summary>把动作引用插到分组末尾（「采纳到场景」）。</summary>
    private static void AddToGroup(string groupId, string actionId)
    {
        var group = PanelLibrary.FindGroup(groupId)
                    ?? throw new ActionException("目标分组已经不在了（面板刚被改过？），刷新后再试");

        if (!group.Actions.Contains(actionId))
        {
            group.Actions.Add(actionId);
            PanelLibrary.Save();
            ConfigStore.NotifyChanged();   // 面板结构变了，已打开的设置页要跟着刷
        }
    }

    /// <summary>采纳 / 覆盖一个公共子动作草稿。覆盖前列出所有调用方，别让用户不知道谁会一起变。</summary>
    private static void PromoteSubAction(DraftMeta meta, bool replace, bool topmost)
    {
        if (replace)
        {
            var refs = SubActionStore.FindReferences(meta.BaseSubActionId ?? "");
            string detail = refs.Count == 0
                ? $"用草稿「{DisplayName(meta, null)}」覆盖子动作「{SubActionName(meta.BaseSubActionId)}」？"
                : $"用草稿「{DisplayName(meta, null)}」覆盖子动作「{SubActionName(meta.BaseSubActionId)}」？\n\n" +
                  $"下面 {refs.Count} 处调用都会改用新版本：\n" +
                  string.Join("\n", refs.Take(8).Select(r =>
                      $"· {(r.Kind == SubActionOwnerKind.subaction ? "子动作" : "动作")}「{r.OwnerName}」 · {r.Where}")) +
                  (refs.Count > 8 ? $"\n…还有 {refs.Count - 8} 处" : "");

            if (!ConfirmDialog.Confirm(null, "覆盖子动作", detail, okText: "覆盖", topmost: topmost)) return;
        }

        try
        {
            SubActionAdoptionResult result = SubActionAdoption.Adopt(meta.Id, replace ? "replace" : "new");
            SubActionStore.Invalidate();
            ConfigStore.NotifyChanged();
            ToastService.Show(
                $"{(result.Created ? "已采纳为" : "已覆盖")}公共子动作「{SubActionName(result.SubActionId)}」",
                "子动作", 3000, ToastKind.success, key: "stash:" + meta.Id);
        }
        catch (Exception ex)
        {
            ToastService.Show(ex.Message, "采纳子动作失败", ToastService.LongMs, ToastKind.error,
                key: "stash:" + meta.Id);
        }
    }

    private static string SubActionName(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return "";
        return SubActionStore.Load(id)?.Name is { Length: > 0 } name ? name : id;
    }

    /// <summary>单条删除确认框的正文（设置页与面板共用，语义只有这一份）。</summary>
    public static string DeleteConfirmMessage(DraftMeta meta)
    {
        string target = meta.Kind == DraftKind.subaction ? "正式子动作" : "正式动作";
        return $"删除草稿「{DisplayName(meta, null)}」？\n\n草稿目录（program.json / files / history）会一起删掉，" +
               $"不可恢复；已经采纳出去的{target}不受影响。";
    }

    /// <summary>批量删除确认框的正文：列出将删的草稿与不可恢复 / 引用守卫说明。</summary>
    public static string BatchDeleteConfirmMessage(IReadOnlyList<DraftMeta> metas)
    {
        var lines = new List<string>
        {
            $"将删除选中的 {metas.Count} 份草稿：",
            "",
        };
        foreach (DraftMeta meta in metas.Take(8))
            lines.Add($"· {DisplayName(meta, null)}（{(meta.Kind == DraftKind.subaction ? "子动作" : "动作")}）");
        if (metas.Count > 8) lines.Add($"…还有 {metas.Count - 8} 份");
        lines.Add("");
        lines.Add("草稿目录（program.json / files / history）会一起删掉，不可恢复；" +
                  "已经采纳出去的正式动作 / 正式子动作不受影响。");
        lines.Add("仍被未选中的草稿调用的子动作草稿会被跳过，并在结果里说明原因。");
        return string.Join("\n", lines);
    }

    /// <summary>删除一份草稿（调用方先确认）；失败时弹出原因。</summary>
    public static void Delete(string id, bool topmost = false)
    {
        if (DraftStore.Find(id) == null) return;

        try
        {
            DraftStore.Delete(id);
        }
        catch (Exception ex)
        {
            ConfirmDialog.Info(null, "删除草稿失败", ex.Message, topmost);
        }
    }

    /// <summary>
    /// 批量删除草稿（调用方先确认）：逐条走 <see cref="DraftStore.DeleteMany"/> 的同一道守卫与依赖排序，
    /// 结果汇总里带上失败原因。
    /// </summary>
    public static BatchDeleteOutcome DeleteMany(IReadOnlyList<string> ids) => DraftStore.DeleteMany(ids);

    /// <summary>清空暂存区（先确认）。</summary>
    public static void ClearAll(bool topmost = false)
    {
        var metas = DraftStore.List();
        if (metas.Count == 0)
        {
            ToastService.Show("暂存区已经是空的", "清空暂存区", 2000, ToastKind.info);
            return;
        }

        if (!AiUi.Confirm("清空暂存区",
                $"删除全部 {metas.Count} 份草稿？\n\n草稿目录会一起删掉，不可恢复；已经采纳出去的正式动作不受影响。",
                danger: true, topmost: topmost))
            return;

        foreach (var meta in metas)
        {
            try { DraftStore.Delete(meta.Id, force: true); }
            catch (Exception ex) { AppLog.Warn("Stash", $"删除草稿 {meta.Id} 失败：{ex.Message}"); }
        }
    }

    /// <summary>校验没通过时列出前几条。返回 true = 用户选择「仍然继续」。</summary>
    private static bool ShowIssues(ActionValidationResult validation, string title, bool allowContinue = true,
        bool topmost = false)
    {
        string detail = string.Join("\n", validation.Issues
            .Where(i => i.Severity == IssueSeverity.error)
            .Take(6)
            .Select(i => $"· {i.Label}{i.Message}"));

        if (!allowContinue)
        {
            ConfirmDialog.Info(null, title, detail, topmost);
            return false;
        }

        return ConfirmDialog.Confirm(null, title, $"{detail}\n\n仍然继续？", okText: "仍然继续", topmost: topmost);
    }
}
