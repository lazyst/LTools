using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using LTools.Config;
using LTools.Core.Actions;
using LTools.Core.Ai;
using LTools.Core.Storage;
using LTools.Features;
using LTools.Features.Panel;

namespace LTools.Core.SelfTest;

/// <summary>
/// P3 采纳与草稿删除：<c>ltools_staging_adopt</c> 全状态矩阵（未保存 / 校验失败 / 子动作未采纳 / 来源已改 /
/// 无来源 / 非法分组零副作用；动作 new / 复用 / 另存 / replace 与素材替换 / 落位失败；子动作 new / replace +
/// callers；requestId 幂等）与 <c>ltools_staging_delete</c> 任意草稿 + 引用守卫。
/// </summary>
internal static class StagingAdoptSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("config", "采纳：前置与错误矩阵（未保存 / 校验失败 / CAS / 非法分组零副作用）",
            Preconditions));
        cases.Add(new("config", "采纳：动作 new 新建与落位 / 复用幂等 / 内容变更另存 / replace 与素材 / 幂等键",
            ActionAdopt));
        cases.Add(new("config", "采纳：子动作 new / replace + callers / 来源已改 / 删除任意草稿与被引用拒删",
            SubActionAndDelete));
    }

    // ============ 用例 ============

    private static void Preconditions() => Run("pre", (anchor, root, groupId) =>
    {
        // 从未保存 → draft_not_saved，零副作用；不存在的草稿 → not_found。
        Check.Equal("not_found",
            Check.Throws<AiToolException>(() => AiToolHandlers.StagingAdopt("no-such-draft"),
                "不存在的草稿要拒绝").Code,
            "草稿不存在回 not_found");
        string unsaved = CreateActionDraft("未保存", save: false);
        AiToolException notSaved = Check.Throws<AiToolException>(
            () => AiToolHandlers.StagingAdopt(unsaved), "未保存草稿不能采纳");
        Check.Equal("draft_not_saved", notSaved.Code, "未保存回 draft_not_saved");
        Check.Equal(0, CountActions(anchor), "draft_not_saved 不建动作");

        // 已保存 + expectedRevision 不符 → version_conflict。
        string saved = CreateActionDraft("已保存");
        AiToolException conflict = Check.Throws<AiToolException>(
            () => AiToolHandlers.StagingAdopt(saved, "new", "deadbeefdeadbeefdeadbeefdeadbeef"),
            "expectedRevision 不符回 version_conflict");
        Check.Equal("version_conflict", conflict.Code, "采纳 CAS 不符回 version_conflict");
        Check.Equal(0, CountActions(anchor), "version_conflict 不建动作");

        // mode 非法 → invalid_inputs。
        Check.Equal("invalid_inputs",
            Check.Throws<AiToolException>(() => AiToolHandlers.StagingAdopt(saved, "nope"), "非法 mode").Code,
            "mode 只认 new / replace");

        // 校验失败 → adopt_blocked + issues[].path；用「已保存修订号对齐当前内容」模拟外部改坏。
        string bad = CreateActionDraftWithProgram("坏草稿", program =>
        {
            program.Steps.Add(Step.Of("no.such.unit").WithText("x", "1"));
        });
        ForceSavedRevision(bad);
        AiToolException blocked = Check.Throws<AiToolException>(
            () => AiToolHandlers.StagingAdopt(bad), "静态校验不过要 adopt_blocked");
        Check.Equal("adopt_blocked", blocked.Code, "校验失败回 adopt_blocked");
        Check.True(blocked.Extra != null && blocked.Extra.TryGetValue("issues", out object? issuesObj) &&
                   issuesObj is List<Dictionary<string, object?>> { Count: > 0 } rows &&
                   rows[0].ContainsKey("path") && rows[0].ContainsKey("message"),
            "adopt_blocked 带字段级 issues[]");
        Check.Equal(0, CountActions(anchor), "adopt_blocked 不建动作");

        // 非法分组先预检：not_found 且零副作用（不新建动作、不改草稿采纳标记、panel.json 字节不变）。
        byte[] panelBefore = File.ReadAllBytes(ConfigBundle.PanelPath(anchor));
        AiToolException missingGroup = Check.Throws<AiToolException>(
            () => AiToolHandlers.StagingAdopt(saved, "new", null, "no-such-group"),
            "分组不存在要拒绝");
        Check.Equal("not_found", missingGroup.Code, "分组不存在回 not_found");
        Check.Equal(0, CountActions(anchor), "非法分组零副作用：不新建动作");
        Check.True(DraftStore.Find(saved)?.PromotedActionId == null, "非法分组零副作用：不记采纳");
        Check.True(panelBefore.AsSpan().SequenceEqual(File.ReadAllBytes(ConfigBundle.PanelPath(anchor))),
            "非法分组零副作用：panel.json 字节不变");

        // 草稿内容坏到 Program 读不出来 → adopt_blocked（不是内部异常）。
        DraftMeta broken = DraftStore.Create("坏 JSON", null, null, origin: "mcp");
        File.WriteAllText(DraftStore.ProgramPath(broken.Id), "{ not json", new UTF8Encoding(false));
        AiToolException brokenBlocked = Check.Throws<AiToolException>(
            () => AiToolHandlers.StagingAdopt(broken.Id), "坏 program.json 不能采纳");
        Check.Equal("adopt_blocked", brokenBlocked.Code, "坏草稿回 adopt_blocked");
    });

    private static void ActionAdopt() => Run("action", (anchor, root, groupId) =>
    {
        // 1) 保存 + 新建 + 落位（带素材）。
        string draftId = CreateActionDraft("采纳动作", steps: "ui.toast text=\"v1\"", fileContent: "v1");
        Dictionary<string, object?> first = AiToolHandlers.StagingAdopt(draftId, "new", null, groupId);
        string actionId = (string)first["actionId"]!;
        Check.Equal("action", (string?)first["kind"], "动作回执 kind=action");
        Check.True(first.TryGetValue("created", out object? created) && created is true, "动作 new 新建回 created=true");
        Check.False(first.ContainsKey("reused") || first.ContainsKey("replaced"), "未发生 reused / replaced 不写");
        Check.Equal(1, (int)first["files"]!, "files 只报新建时导入的素材数");
        var placed = (Dictionary<string, object?>)first["placed"]!;
        Check.Equal(groupId, (string?)placed["groupId"], "落位回执带 groupId");
        Check.Equal("开始", (string?)placed["groupName"], "落位回执带分组名");
        Check.Equal("global", (string?)placed["area"], "落位回执带 area");
        Check.Equal("g1", (string?)placed["sceneId"], "落位回执带场景 Id");
        Check.Equal("默认", (string?)placed["sceneName"], "落位回执带场景名");
        Check.Equal(0, (int)placed["index"]!, "落位 index 指向新磁贴");

        Check.Equal(1, CountActions(anchor), "新建 1 个正式动作");
        ActionDto? action = ActionRegistry.FindById(actionId);
        Check.True(action != null, "动作进入 ActionRegistry");
        Check.Equal("采纳动作", action?.Name, "动作名来自草稿 Program");
        Check.Equal("v1", File.ReadAllText(Path.Combine(ActionStore.FilesDir(anchor, actionId), "note.txt")),
            "草稿素材复制进动作 files/");
        Check.Equal(actionId, DraftStore.Find(draftId)?.PromotedActionId, "草稿记下 PromotedActionId");
        Check.True(PanelLibrary.FindGroup(groupId)!.Actions.SequenceEqual(new[] { actionId }),
            "分组末尾插进动作引用");
        Check.Contains(ReadPanel(anchor), actionId, "panel.json 已落盘磁贴");
        Check.True(first.TryGetValue("rules", out object? rules) &&
                   rules is List<Dictionary<string, object?>> { Count: 1 } ruleRows &&
                   (string?)ruleRows[0]["id"] == "adopt", "采纳回执挂 skills/config#adopt 切片");
        Check.True(first["next"] is Dictionary<string, object?> next &&
                   next.Count == 2 && next["tool"] is string && next["why"] is string,
            "采纳回执 next 保持单一 {tool,why} 形状");

        // 2) 再采纳同内容 + groupId：复用同一动作，不重复建、不重复插磁贴。
        Dictionary<string, object?> second = AiToolHandlers.StagingAdopt(draftId, "new", null, groupId);
        Check.True(second.TryGetValue("reused", out object? reused) && reused is true, "内容未变回 reused=true");
        Check.False(second.ContainsKey("created") || second.ContainsKey("replaced"), "复用时不写 created / replaced");
        Check.Equal(actionId, (string?)second["actionId"], "复用同一个 actionId");
        Check.False(second.ContainsKey("files"), "复用不带 files");
        Check.Equal(1, CountActions(anchor), "复用不新建第二个动作");
        Check.Equal(1, PanelLibrary.FindGroup(groupId)!.Actions.Count, "同一分组已有不重复加磁贴");

        // 3) 不带 groupId 复用：不碰面板；requestId 相同直接回放。
        Dictionary<string, object?> reusedNoGroup =
            AiToolHandlers.StagingAdopt(draftId, "new", null, null, "adopt-r1");
        Check.True(reusedNoGroup.TryGetValue("reused", out object? reused2) && reused2 is true, "无 groupId 仍可复用");
        Check.False(reusedNoGroup.ContainsKey("placed"), "没给 groupId 不回 placed");
        Dictionary<string, object?> replay =
            AiToolHandlers.StagingAdopt(draftId, "new", null, null, "adopt-r1");
        Check.Equal("adopt-r1", (string?)replay["requestId"], "requestId 回执原样回显");
        Check.Equal(AiToolHandlers.RenderReceipt(reusedNoGroup), AiToolHandlers.RenderReceipt(replay),
            "同一 requestId 直接回放同一回执");

        // 4) 已采纳但内容变了再用 new（无 requestId）→ 另存为新动作（同 UI「另存为新动作」）。
        string rev = DraftStore.Read(draftId).Revision!;
        AiToolHandlers.StagingWrite(draftId, """
            [action] name="采纳动作改名"
            [steps]
            ui.toast text="v2"
            """, rev);
        SaveDraft(draftId);
        Dictionary<string, object?> third = AiToolHandlers.StagingAdopt(draftId, "new");
        string secondActionId = (string)third["actionId"]!;
        Check.True(third.TryGetValue("created", out object? created3) && created3 is true,
            "已采纳内容已变 → 另存新动作 created");
        Check.NotEqual(actionId, secondActionId, "另存动作是新 Id");
        Check.Equal(2, CountActions(anchor), "另存后共 2 个动作");
        Check.Equal(secondActionId, DraftStore.Find(draftId)?.PromotedActionId, "PromotedActionId 指向最新动作");

        // 5) 复制来源正式动作 → 改内容与素材 → 保存 → replace：Id 不变、素材整目录替换。
        Dictionary<string, object?> copy = AiToolHandlers.StagingCreate("覆盖动作", null, actionId);
        string copyId = (string)copy["draftId"]!;
        string copyRev = (string)copy["revision"]!;
        AiToolHandlers.StagingWrite(copyId, """
            [action] name="覆盖后的来源动作"
            [steps]
            ui.toast text="replaced"
            """, copyRev);
        DraftStore.WriteFile(copyId, "note.txt", Encoding.UTF8.GetBytes("v2"));
        SaveDraft(copyId);

        Dictionary<string, object?> replaced = AiToolHandlers.StagingAdopt(copyId, "replace");
        Check.True(replaced.TryGetValue("replaced", out object? rep) && rep is true, "replace 回 replaced=true");
        Check.False(replaced.ContainsKey("created") || replaced.ContainsKey("reused"), "replace 不写 created / reused");
        Check.Equal(actionId, (string?)replaced["actionId"], "replace 保留来源 Id");
        Check.Equal("覆盖后的来源动作", ActionRegistry.FindById(actionId)?.Name, "replace 更新动作 Program");
        Check.Equal("v2", File.ReadAllText(Path.Combine(ActionStore.FilesDir(anchor, actionId), "note.txt")),
            "replace 用草稿素材整目录替换来源 files/");

        // 6) 来源复制后被改 → replace 回 source_changed，动作与素材不变。
        Dictionary<string, object?> copy2 = AiToolHandlers.StagingCreate("冲突覆盖", null, actionId);
        string copy2Id = (string)copy2["draftId"]!;
        string copy2Rev = (string)copy2["revision"]!;
        AiToolHandlers.StagingWrite(copy2Id, """
            [action] name="不该落地"
            [steps]
            ui.toast text="never"
            """, copy2Rev);
        SaveDraft(copy2Id);
        ActionDto source = ActionRegistry.FindById(actionId)!.Clone();
        source.Program!.Description = "复制后被改";
        ActionRegistry.Register(source);
        AiToolException sourceChanged = Check.Throws<AiToolException>(
            () => AiToolHandlers.StagingAdopt(copy2Id, "replace"), "来源复制后被改要拒绝覆盖");
        Check.Equal("source_changed", sourceChanged.Code, "来源被改回 source_changed");
        Check.Equal("覆盖后的来源动作", ActionRegistry.FindById(actionId)?.Name, "source_changed 不改正式动作");

        // 7) 无来源 + replace → source_changed。
        string fresh = CreateActionDraft("无来源动作");
        AiToolException noSource = Check.Throws<AiToolException>(
            () => AiToolHandlers.StagingAdopt(fresh, "replace"), "无来源不能 replace");
        Check.Equal("source_changed", noSource.Code, "无来源回 source_changed");
        Check.Equal(2, CountActions(anchor), "source_changed 不新建动作");

        // 8) 非法分组先预检：not_found 且零副作用（不新建动作、不改草稿采纳标记）。
        string another = CreateActionDraft("非法分组动作");
        byte[] panelBefore = File.ReadAllBytes(ConfigBundle.PanelPath(anchor));
        AiToolException missingGroup = Check.Throws<AiToolException>(
            () => AiToolHandlers.StagingAdopt(another, "new", null, "no-such-group"),
            "分组不存在要拒绝");
        Check.Equal("not_found", missingGroup.Code, "分组不存在回 not_found");
        Check.Equal(2, CountActions(anchor), "非法分组零副作用：不新建动作");
        Check.True(DraftStore.Find(another)?.PromotedActionId == null, "非法分组零副作用：不记采纳");
        Check.True(panelBefore.AsSpan().SequenceEqual(File.ReadAllBytes(ConfigBundle.PanelPath(anchor))),
            "非法分组零副作用：panel.json 字节不变");

        // 9) 落位写盘失败：采纳已成功 → 回错误带 actionId + placed:false，不回滚正式动作。
        string finalDraft = CreateActionDraft("落位失败动作");
        FieldInfo panelPathField =
            typeof(PanelLibrary).GetField("_path", BindingFlags.NonPublic | BindingFlags.Static)!;
        object? savedPanelPath = panelPathField.GetValue(null);
        string blocker = Path.Combine(root, "blocked-as-file");
        File.WriteAllText(blocker, "x");
        panelPathField.SetValue(null, Path.Combine(blocker, "LTools.json"));
        try
        {
            AiToolException placeFail = Check.Throws<AiToolException>(
                () => AiToolHandlers.StagingAdopt(finalDraft, "new", null, groupId), "落位写盘失败要回错");
            Check.Equal("internal_error", placeFail.Code, "落位失败回 internal_error");
            Check.True(placeFail.Extra != null &&
                       placeFail.Extra.TryGetValue("actionId", out object? errAction) &&
                       errAction is string id && id.Length > 0, "落位失败错误包带 actionId");
            Check.True(placeFail.Extra!.TryGetValue("placed", out object? placedOk) && placedOk is false,
                "落位失败错误包带 placed:false");
            Check.True(ActionRegistry.FindById((string)placeFail.Extra["actionId"]!) != null,
                "落位失败不回滚已采纳动作");
        }
        finally
        {
            panelPathField.SetValue(null, savedPanelPath);
            PanelLibrary.Initialize(anchor);
        }
        Check.Equal(3, CountActions(anchor), "落位失败后动作仍保留（共 3 个）");
    });

    private static void SubActionAndDelete() => Run("sub", (anchor, root, groupId) =>
    {
        // 子动作草稿：未保存、保存、带 groupId 拒绝。
        DraftMeta subDraft = DraftStore.CreateSubAction("冒烟子动作");
        string subDraftId = subDraft.Id;
        DraftStore.WriteProgram(subDraftId, SubProgram(subDraftId, "hi"));
        AiToolException notSaved = Check.Throws<AiToolException>(
            () => AiToolHandlers.StagingAdopt(subDraftId), "子动作未保存不能采纳");
        Check.Equal("draft_not_saved", notSaved.Code, "子动作未保存回 draft_not_saved");
        SaveDraft(subDraftId);

        Check.Equal("invalid_inputs",
            Check.Throws<AiToolException>(() => AiToolHandlers.StagingAdopt(subDraftId, "new", null, groupId),
                "子动作带 groupId 拒绝").Code, "子动作 groupId 回 invalid_inputs");

        // 子动作 new → created=true；正式子动作 Id 用预留 Id。
        Dictionary<string, object?> subCreated = AiToolHandlers.StagingAdopt(subDraftId, "new");
        string subActionId = (string)subCreated["subActionId"]!;
        Check.Equal("subaction", (string?)subCreated["kind"], "子动作回执 kind=subaction");
        Check.True(subCreated.TryGetValue("created", out object? subCreatedFlag) && subCreatedFlag is true,
            "子动作 new 回 created=true");
        Check.False(subCreated.ContainsKey("files"), "子动作回执不写 files");
        Check.Equal(subDraftId, subActionId, "新子动作沿用草稿预留 Id");
        Check.True(SubActionStore.Exists(subActionId), "正式子动作已落盘");
        Check.Equal(subActionId, DraftStore.Find(subDraftId)?.PromotedSubActionId, "草稿记录 PromotedSubActionId");

        // 动作引用未采纳的子动作草稿 → pending_subaction_adopt。
        DraftMeta pendingSub = DraftStore.CreateSubAction("未采纳子动作");
        DraftStore.WriteProgram(pendingSub.Id, SubProgram(pendingSub.Id, "pending"));
        SaveDraft(pendingSub.Id);
        DraftMeta callerDraft = DraftStore.Create("调用草稿");
        DraftStore.WriteProgram(callerDraft.Id, CallerProgram(callerDraft.Id, pendingSub.Id, "调用草稿"));
        SaveDraft(callerDraft.Id);
        AiToolException pending = Check.Throws<AiToolException>(
            () => AiToolHandlers.StagingAdopt(callerDraft.Id), "引用未采纳子动作草稿要拦");
        Check.Equal("pending_subaction_adopt", pending.Code, "子动作草稿未采纳回 pending_subaction_adopt");
        Check.True(pending.Extra != null &&
                   pending.Extra.TryGetValue("pending", out object? pendingNames) &&
                   pendingNames is List<string> { Count: > 0 },
            "pending_subaction_adopt 带 pending 名单");
        Check.Equal(0, CountActions(anchor), "pending_subaction_adopt 零副作用");

        // 先采纳子动作草稿，再采纳调用动作。
        Dictionary<string, object?> pendingAdopted = AiToolHandlers.StagingAdopt(pendingSub.Id, "new");
        string pendingSubId = (string)pendingAdopted["subActionId"]!;
        Dictionary<string, object?> callerAdopted = AiToolHandlers.StagingAdopt(callerDraft.Id, "new");
        string callerActionId = (string)callerAdopted["actionId"]!;
        Check.True(ActionRegistry.FindById(callerActionId) != null, "子动作采纳后动作可采纳");
        Check.Equal(1, CountActions(anchor), "动作库有 1 个调用方动作");

        // 子动作 replace：callers + callerCount；来源不变时成功。
        DraftMeta replaceSub = DraftStore.CreateSubAction("覆盖子动作", copyFromSubActionId: pendingSubId);
        DraftStore.WriteProgram(replaceSub.Id, SubProgram(pendingSubId, "replaced"));
        SaveDraft(replaceSub.Id);
        Dictionary<string, object?> subReplaced = AiToolHandlers.StagingAdopt(replaceSub.Id, "replace");
        Check.True(subReplaced.TryGetValue("replaced", out object? rep) && rep is true,
            "子动作 replace 回 replaced=true");
        Check.False(subReplaced.ContainsKey("created"), "子动作 replace 不写 created");
        Check.Equal(pendingSubId, (string?)subReplaced["subActionId"], "子动作 replace 保留来源 Id");
        Check.Equal(1, (int)subReplaced["callerCount"]!, "callerCount 列出调用方数");
        List<Dictionary<string, object?>> callers = (List<Dictionary<string, object?>>)subReplaced["callers"]!;
        Check.True(callers.Count == 1 && (string?)callers[0]["kind"] == "action" &&
                   (string?)callers[0]["owner"] == "调用草稿" && ((string?)callers[0]["where"] ?? "").Length > 0,
            "callers[] 带 kind / owner / where");
        Check.Equal("replaced", SubActionStore.Load(pendingSubId)?.Name ?? "", "子动作定义已替换");

        // 无来源 replace → source_changed。
        DraftMeta freshSub = DraftStore.CreateSubAction("无来源子动作");
        DraftStore.WriteProgram(freshSub.Id, SubProgram(freshSub.Id, "fresh"));
        SaveDraft(freshSub.Id);
        Check.Equal("source_changed",
            Check.Throws<AiToolException>(() => AiToolHandlers.StagingAdopt(freshSub.Id, "replace"),
                "子动作无来源不能 replace").Code, "子动作无来源回 source_changed");

        // 来源被改 → source_changed。
        DraftMeta subConflict = DraftStore.CreateSubAction("子动作冲突", copyFromSubActionId: pendingSubId);
        DraftStore.WriteProgram(subConflict.Id, SubProgram(pendingSubId, "conflict"));
        SaveDraft(subConflict.Id);
        SubActionDef current = SubActionStore.Load(pendingSubId)!.Clone();
        current.Description = "别处改过";
        SubActionStore.Save(current);
        Check.Equal("source_changed",
            Check.Throws<AiToolException>(() => AiToolHandlers.StagingAdopt(subConflict.Id, "replace"),
                "子动作来源已改要拒绝").Code, "子动作来源已改回 source_changed");

        // 删除任意草稿：用户草稿 / 已保存 / 已采纳均可删；正式动作与子动作不受影响。
        Check.Equal("not_found",
            Check.Throws<AiToolException>(() => AiToolHandlers.StagingDelete("no-such-draft"),
                "不存在的草稿不能删").Code,
            "删草稿不存在回 not_found");
        DraftMeta userDraft = DraftStore.Create("用户草稿", origin: "user");
        string userRevision = DraftStore.Read(userDraft.Id).Revision ?? "";
        AiToolException deleteConflict = Check.Throws<AiToolException>(
            () => AiToolHandlers.StagingDelete(userDraft.Id, "deadbeefdeadbeefdeadbeefdeadbeef"),
            "删除 CAS 不符要拒绝");
        Check.Equal("version_conflict", deleteConflict.Code, "删除 CAS 不符回 version_conflict");
        Check.True(Directory.Exists(DraftStore.DirectoryOf(userDraft.Id)), "删除 CAS 失败时草稿保留");
        Check.True((bool)AiToolHandlers.StagingDelete(userDraft.Id, userRevision)["deleted"]!,
            "可删用户草稿（CAS 匹配）");
        Check.False(Directory.Exists(DraftStore.DirectoryOf(userDraft.Id)), "用户草稿目录已删");
        Check.True((bool)AiToolHandlers.StagingDelete(subDraftId)["deleted"]!, "可删已采纳的子动作草稿");
        Check.True(SubActionStore.Exists(subActionId), "删草稿不影响已采纳正式子动作");
        Check.True((bool)AiToolHandlers.StagingDelete(callerDraft.Id)["deleted"]!, "可删已采纳的动作草稿");
        Check.True(ActionRegistry.FindById(callerActionId) != null, "删草稿不影响已采纳正式动作");

        // 引用守卫：子动作草稿被其他草稿引用拒删，回 referencing[]；先删引用方后可删。
        DraftMeta referencedSub = DraftStore.CreateSubAction("被引用子动作");
        DraftStore.WriteProgram(referencedSub.Id, SubProgram(referencedSub.Id, "ref"));
        SaveDraft(referencedSub.Id);
        DraftMeta referrer = DraftStore.Create("引用方草稿");
        DraftStore.WriteProgram(referrer.Id, CallerProgram(referrer.Id, referencedSub.Id, "引用方草稿"));
        SaveDraft(referrer.Id);

        AiToolException referenced = Check.Throws<AiToolException>(
            () => AiToolHandlers.StagingDelete(referencedSub.Id), "被引用的子动作草稿拒删");
        Check.Equal("referenced_draft", referenced.Code, "被引用回 referenced_draft");
        Check.True(referenced.Extra != null &&
                   referenced.Extra.TryGetValue("referencing", out object? refObj) &&
                   refObj is List<Dictionary<string, object?>> { Count: 1 } refRows &&
                   (string?)refRows[0]["draftId"] == referrer.Id &&
                   (string?)refRows[0]["title"] == "引用方草稿",
            "referenced_draft 带 referencing[{draftId,title}]");
        Check.True(Directory.Exists(DraftStore.DirectoryOf(referencedSub.Id)), "拒删时子动作草稿还在");
        Check.True((bool)AiToolHandlers.StagingDelete(referrer.Id)["deleted"]!, "先删引用方草稿");
        Check.True((bool)AiToolHandlers.StagingDelete(referencedSub.Id)["deleted"]!, "引用方删后可删子动作草稿");

        // requestId 幂等：同一 requestId 回放同一回执，不重复删。
        string deleteOnce = AiToolHandlers.RenderReceipt(
            AiToolHandlers.StagingDelete(freshSub.Id, null, "del-r1"));
        string deleteReplay = AiToolHandlers.RenderReceipt(
            AiToolHandlers.StagingDelete(freshSub.Id, null, "del-r1"));
        Check.Equal(deleteOnce, deleteReplay, "staging_delete 同 requestId 回放同一回执");
    });

    // ============ 夹具 ============

    private static void Run(string name, Action<string, string, string> body)
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-selftest",
            "adopt-" + name + "-" + Guid.NewGuid().ToString("N")[..8]);
        string anchor = Path.Combine(root, "LTools.json");
        const string groupId = "gg1";

        string oldPath = ConfigStore.ConfigPath;
        string oldAnchor = ActionStore.Anchor;
        List<ActionDto> savedActions = ActionRegistry.All.ToList();
        Type panelType = typeof(PanelLibrary);
        PanelConfig savedPanel = PanelLibrary.Current;
        int savedRevision = PanelLibrary.Revision;
        object? savedPanelPath = Field(panelType, "_path").GetValue(null);

        try
        {
            Seed(anchor, groupId);
            ConfigStore.UsePathOnly(anchor);
            ActionStore.Anchor = anchor;
            PanelLibrary.Initialize(anchor);
            using (SubActionStore.UseDirectoryForTests(Path.Combine(root, "subactions")))
            using (DraftStore.UseDirectoryForTests(Path.Combine(root, "staging")))
            {
                body(anchor, root, groupId);
            }
        }
        finally
        {
            ConfigStore.UsePathOnly(oldPath);
            ActionStore.Anchor = oldAnchor;
            ActionLibrary.ReplaceAll(savedActions);
            Field(panelType, "<Current>k__BackingField").SetValue(null, savedPanel);
            Field(panelType, "<Revision>k__BackingField").SetValue(null, savedRevision);
            Field(panelType, "_path").SetValue(null, savedPanelPath);
            try { Directory.Delete(root, recursive: true); } catch { /* 清理失败不影响断言 */ }
        }
    }

    private static void Seed(string anchor, string groupId)
    {
        Directory.CreateDirectory(ConfigBundle.ConfigDir(anchor));
        Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(anchor)!, "actions"));
        ConfigBundle.WriteSettings(anchor, new SettingsFile());
        ConfigBundle.WriteUi(anchor, new UiStateFile());
        ConfigBundle.WriteHotkeys(anchor, new HotkeyFile());
        var panel = new PanelFile { Panel = new PanelConfig() };
        panel.Panel.Global.Scenes.Add(new PanelSceneDto
        {
            Id = "g1", Name = "默认", Icon = "app",
            Groups = new List<PanelGroupDto> { new() { Id = groupId, Name = "开始" } },
        });
        panel.Panel.Global.ActiveSceneId = "g1";
        panel.Panel.Context.Common.Add(new PanelGroupDto { Id = "common1", Name = "常用" });
        ConfigBundle.WritePanel(anchor, panel);
        ConfigBundle.WriteFloating(anchor, new FloatingFile());
        ConfigBundle.WriteMacros(anchor, new MacroFile());
        ConfigBundle.WriteTriggers(anchor, new TriggersFile());
    }

    private static FieldInfo Field(Type type, string name) =>
        type.GetField(name, BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new InvalidOperationException($"{type.Name}.{name} 不存在");

    private static string CreateActionDraft(string title, string steps = "ui.toast text=\"hi\"",
        string? fileContent = null, bool save = true)
    {
        string text = $"""
            [action] name="{title}"
            [steps]
            {steps}
            """;
        Dictionary<string, object?> created = AiToolHandlers.StagingCreate(title, null, null, text: text);
        string id = (string)created["draftId"]!;
        if (fileContent != null)
            DraftStore.WriteFile(id, "note.txt", Encoding.UTF8.GetBytes(fileContent));
        if (save) SaveDraft(id);
        return id;
    }

    private static string CreateActionDraftWithProgram(string title, Action<ActionProgram> tweak)
    {
        DraftMeta meta = DraftStore.Create(title, null, null, origin: "mcp");
        var program = new ActionProgram { Id = meta.Id, Name = title };
        program.Steps.Add(Step.Of("ui.toast").WithText("text", "hi"));
        tweak(program);
        DraftStore.WriteProgram(meta.Id, program);
        return meta.Id;
    }

    private static void SaveDraft(string id)
    {
        string revision = DraftStore.Read(id).Revision
                          ?? throw new InvalidOperationException("草稿 revision 不可用");
        AiToolHandlers.StagingSave(id, revision);
    }

    /// <summary>模拟「已保存修订号等于当前内容」但内容其实过不了校验（外部直写 / 坏素材）。</summary>
    private static void ForceSavedRevision(string id)
    {
        string? revision = DraftStore.ComputeRevision(id)
                           ?? throw new InvalidOperationException("草稿 revision 不可用");
        string metaPath = DraftStore.MetaPath(id);
        JsonNode? node = JsonNode.Parse(File.ReadAllText(metaPath, Encoding.UTF8));
        node!["savedRevision"] = revision;
        File.WriteAllText(metaPath, node.ToJsonString(), new UTF8Encoding(false));
    }

    private static ActionProgram SubProgram(string id, string text)
    {
        var program = new ActionProgram { Id = id, Name = text };
        program.Variables.Add(new VariableDef
        {
            Key = "out", Type = ValueKind.text, Direction = VariableDirection.output,
        });
        program.Steps.Add(Step.Of("flow.set").WithText("name", "out").WithText("value", text));
        program.Steps.Add(Step.Of("flow.return"));
        return program;
    }

    private static ActionProgram CallerProgram(string id, string subActionId, string name)
    {
        var program = new ActionProgram { Id = id, Name = name };
        program.Steps.Add(Step.Of("sub.run").WithText("subAction", subActionId));
        return program;
    }

    private static int CountActions(string anchor) =>
        Directory.Exists(ActionStore.Root(anchor))
            ? Directory.GetDirectories(ActionStore.Root(anchor)).Length
            : 0;

    private static string ReadPanel(string anchor) =>
        File.ReadAllText(ConfigBundle.PanelPath(anchor), Encoding.UTF8);
}
