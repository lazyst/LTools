using LTools.Core.Actions;
using LTools.Features;
using LTools.Features.Panel;
using LTools.Features.Script;

namespace LTools.Core.Ai;

/// <summary>
/// 草稿采纳（<c>ltools_staging_adopt</c>）与任意草稿删除（<c>ltools_staging_delete</c>）。
/// </summary>
/// <remarks>
/// 采纳共用 <see cref="DraftPromoter"/> / <see cref="SubActionAdoption"/> 的同一份校验、覆盖判定与落盘；
/// 本文件只加「必须先保存」「模式前置」「groupId 预检与落位」「调用方 / 幂等回执」。
/// 删除不改正式库：被删草稿的目录整体消失，已采纳的正式动作 / 子动作不受影响。
/// </remarks>
internal static partial class AiToolHandlers
{
    // ============ 采纳 ============

    /// <summary>
    /// 采纳草稿：动作 <c>mode=new</c>（新建 / 内容未变复用 / 已采纳但内容已变另存）或 <c>replace</c>（覆盖来源）；
    /// 子动作 <c>new</c> / <c>replace</c>。前置顺序见 docs/ai.md 与 skills/config#adopt。
    /// </summary>
    public static Dictionary<string, object?> StagingAdopt(string draftId, string? mode = null,
        string? expectedRevision = null, string? groupId = null, string? requestId = null)
    {
        if (Recall("ltools_staging_adopt", draftId, requestId) is { } replay) return replay;

        string id = (draftId ?? "").Trim();
        string modeName = string.IsNullOrWhiteSpace(mode) ? "new" : mode.Trim().ToLowerInvariant();
        if (modeName is not ("new" or "replace"))
            throw new AiToolException("invalid_inputs", "mode 只能是 new 或 replace");
        bool replace = modeName == "replace";
        string? targetGroup = string.IsNullOrWhiteSpace(groupId) ? null : groupId.Trim();

        if (!DraftStore.IsValidId(id))
            throw new AiToolException("not_found", $"草稿不存在：{draftId}");
        DraftMeta meta = DraftStore.Find(id)
                        ?? throw new AiToolException("not_found", $"草稿不存在：{draftId}");
        DraftSnapshot snapshot = DraftStore.Read(id);
        if (snapshot.Program == null)
        {
            string error = snapshot.Error ?? "草稿内容不完整，无法采纳";
            throw AdoptBlocked(snapshot,
                new[]
                {
                    new ActionIssue("/", "草稿内容", "", "", error, IssueSeverity.error),
                });
        }

        if (meta.Kind == DraftKind.subaction && targetGroup != null)
            throw new AiToolException("invalid_inputs", "groupId 只适用于动作草稿：子动作草稿不挂面板分组");

        string revision = snapshot.Revision ?? "";
        if (!string.IsNullOrWhiteSpace(expectedRevision) &&
            !string.Equals(expectedRevision.Trim(), revision, StringComparison.OrdinalIgnoreCase))
        {
            throw new AiToolException("version_conflict",
                $"草稿内容已被改动（当前 revision {ShortRevision(revision)}）。先 staging_read 重读，再采纳。");
        }

        if (string.IsNullOrWhiteSpace(meta.SavedRevision) ||
            !string.Equals(meta.SavedRevision, revision, StringComparison.OrdinalIgnoreCase))
        {
            throw new AiToolException("draft_not_saved",
                $"草稿 {id} 还没保存或保存后又改过（当前 revision {ShortRevision(revision)}）。" +
                "先 ltools_staging_save 冻结这一版，再 ltools_staging_adopt。");
        }

        // 静动校验：有 error 就拦（修法可回喂 staging_edit）。
        List<ActionIssue> issues;
        if (meta.Kind == DraftKind.subaction)
        {
            ActionValidationResult check = SubActionDraftRunner.Check(snapshot);
            issues = check.Issues.Where(issue => issue.Severity == IssueSeverity.error).ToList();
        }
        else
        {
            ActionValidationResult validation = ActionValidator.Validate(snapshot.Program, revision,
                DraftStore.FilesDir(id), draftCheck: true);
            issues = validation.Issues.Concat(DraftStore.ValidateAssets(id))
                .Where(issue => issue.Severity == IssueSeverity.error)
                .ToList();
        }
        if (issues.Count > 0) throw AdoptBlocked(snapshot, issues);

        if (meta.Kind == DraftKind.action && targetGroup != null && PanelLibrary.FindGroup(targetGroup) == null)
        {
            throw new AiToolException("not_found",
                $"面板分组不存在：{targetGroup}（先 config_get(\"panel\") 核对当前分组 id）");
        }

        string filesDir = DraftStore.FilesDir(id);
        List<string> pending = DraftPromoter.PendingSubActionDrafts(snapshot.Program, filesDir);
        if (pending.Count > 0)
        {
            throw new AiToolException("pending_subaction_adopt",
                "这份草稿引用了还没采纳的子动作草稿：" + string.Join("、", pending) +
                "。先对子动作草稿调 ltools_staging_adopt(mode=new)，再采纳动作。",
                extra: new Dictionary<string, object?> { ["pending"] = pending });
        }

        string? actionId = null;
        string? subActionId = null;
        bool created = false;
        bool reused = false;
        bool replaced = false;
        int? filesCreated = null;
        List<Dictionary<string, object?>>? callers = null;
        int? callerCount = null;

        if (meta.Kind == DraftKind.subaction)
        {
            string sourceId = (meta.BaseSubActionId ?? "").Trim();
            IReadOnlyList<SubActionReference> references = Array.Empty<SubActionReference>();
            if (replace)
            {
                string? blocked = SubActionAdoption.ReplaceBlockedReason(meta);
                if (blocked != null) throw new AiToolException("source_changed", blocked);
                references = sourceId.Length > 0
                    ? SubActionStore.FindReferences(sourceId)
                    : Array.Empty<SubActionReference>();
            }

            SubActionAdoptionResult result = SubActionAdoption.Adopt(id, modeName);
            SubActionStore.Invalidate();
            ConfigStore.NotifyChanged();

            subActionId = result.SubActionId;
            if (replace)
            {
                replaced = true;
                callerCount = references.Count;
                if (references.Count > 0)
                {
                    callers = references.Take(8).Select(reference => new Dictionary<string, object?>
                    {
                        ["kind"] = reference.Kind.ToString(),
                        ["owner"] = reference.OwnerName,
                        ["where"] = reference.Where,
                    }).ToList();
                }
            }
            else
            {
                created = true;
            }
        }
        else
        {
            if (!replace)
            {
                string? promotedId = meta.PromotedActionId;
                ActionDto? existing = string.IsNullOrWhiteSpace(promotedId)
                    ? null
                    : AiUi.Run(() => ActionRegistry.FindById(promotedId));
                if (existing != null && ContentMatchesDraft(existing, snapshot.Program, filesDir))
                {
                    actionId = existing.Id;
                    reused = true;
                    DraftStore.MarkPromoted(id, actionId);
                }
            }

            if (actionId == null)
            {
                if (replace)
                {
                    string? blocked = DraftPromoter.ReplaceBlockedReason(meta);
                    if (blocked != null) throw new AiToolException("source_changed", blocked);
                }

                PromoteResult result = DraftPromoter.Promote(id, modeName, revision);
                actionId = result.ActionId;
                if (replace)
                {
                    replaced = true;
                }
                else
                {
                    created = true;
                    filesCreated = result.ImportedImages.Count;
                }
            }
        }

        Dictionary<string, object?>? placed = null;
        if (meta.Kind == DraftKind.action && targetGroup != null)
        {
            try
            {
                PanelLibrary.TilePlacement tile = PanelLibrary.AddTile(targetGroup, actionId!);
                placed = new Dictionary<string, object?>
                {
                    ["groupId"] = tile.GroupId,
                    ["groupName"] = tile.GroupName,
                    ["area"] = tile.Area,
                    ["sceneName"] = tile.SceneName,
                    ["index"] = tile.Index,
                };
                if (!string.IsNullOrEmpty(tile.SceneId)) placed["sceneId"] = tile.SceneId;
            }
            catch (Exception ex)
            {
                // 采纳已经成功：不回滚正式库，回错误回执带 actionId / placed:false 让调用方读回。
                throw new AiToolException("internal_error",
                    $"已采纳为动作 {actionId}，但落位到分组 {targetGroup} 失败：{ex.Message}（动作已保留，先 config_get(\"panel\") 核对）",
                    extra: new Dictionary<string, object?>
                    {
                        ["actionId"] = actionId,
                        ["placed"] = false,
                    });
            }
        }

        var payload = new Dictionary<string, object?>
        {
            ["kind"] = meta.Kind.ToString(),
            ["draftId"] = id,
            ["mode"] = modeName,
            ["revision"] = revision,
        };
        if (actionId != null) payload["actionId"] = actionId;
        if (subActionId != null) payload["subActionId"] = subActionId;
        if (created) payload["created"] = true;
        if (reused) payload["reused"] = true;
        if (replaced) payload["replaced"] = true;
        if (filesCreated is int files) payload["files"] = files;
        if (placed != null) payload["placed"] = placed;
        if (callers is { Count: > 0 }) payload["callers"] = callers;
        if (callerCount is int count) payload["callerCount"] = count;
        payload["next"] = meta.Kind == DraftKind.subaction
            ? Next("ltools_subactions_get", "已采纳为正式子动作：回读核对定义与调用方")
            : Next("ltools_actions_get", "已采纳为正式动作：回读核对内容与文件清单");
        if (requestId != null && requestId.Trim().Length > 0) payload["requestId"] = requestId.Trim();
        OmitEmpty(payload, "callers");
        RuleAttachments.Attach(payload, "ltools_staging_adopt");
        Remember("ltools_staging_adopt", id, requestId, payload);
        return payload;
    }

    /// <summary>已采纳的动作是否仍与草稿内容一致（Program 的 Id 归一为 actionId + 草稿 files/）。</summary>
    private static bool ContentMatchesDraft(ActionDto existing, ActionProgram draft, string draftFiles)
    {
        ActionProgram normalized = draft.Clone();
        normalized.Id = existing.Id;
        string draftHash = DraftStore.HashContent(normalized, draftFiles);
        string actionHash = DraftStore.HashActionContent(existing.Id, existing.Program ?? new ActionProgram());
        return string.Equals(draftHash, actionHash, StringComparison.OrdinalIgnoreCase);
    }

    private static string ShortRevision(string revision) =>
        revision.Length >= 12 ? revision[..12] : revision;

    private static AiToolException AdoptBlocked(DraftSnapshot snapshot, IReadOnlyList<ActionIssue> errors)
    {
        string detail = string.Join("；", errors.Take(5).Select(issue => $"{issue.Label}{issue.Message}"));
        return new AiToolException("adopt_blocked",
            $"采纳前校验有 {errors.Count} 个 error：{detail}",
            path: errors.Count > 0 ? errors[0].Path : null,
            extra: new Dictionary<string, object?>
            {
                ["issues"] = IssueRowsForAdopt(snapshot, errors),
            });
    }

    /// <summary>采纳前校验问题 → issues[]（带 path / message，能定位时附 line 与可回喂 staging_edit 的 fix）。</summary>
    private static List<Dictionary<string, object?>> IssueRowsForAdopt(DraftSnapshot snapshot,
        IReadOnlyList<ActionIssue> issues)
    {
        bool script = snapshot.Program != null && ActionShapes.IsScript(snapshot.Program);
        var stepLines = new Dictionary<string, int>(StringComparer.Ordinal);
        string text = snapshot.Program == null
            ? ""
            : script
                ? ScriptActionDocument.SourceOf(snapshot.Program, DraftStore.FilesDir(snapshot.Meta.Id))
                : ProgramText.Write(snapshot.Program, stepLines);
        var steps = new Dictionary<string, Step>(StringComparer.Ordinal);
        if (snapshot.Program != null)
        {
            var located = new List<(Step Step, string Path, string Label, int Depth)>();
            ProgramWalker.CollectSteps(snapshot.Program.Steps, "/steps", "", 1, located);
            foreach (var item in located) steps[item.Path] = item.Step;
        }

        var rows = new List<Dictionary<string, object?>>();
        foreach (ActionIssue issue in issues)
        {
            var row = new Dictionary<string, object?>
            {
                ["path"] = issue.Path,
                ["label"] = issue.Label,
                ["unit"] = issue.Unit,
                ["key"] = issue.Key,
                ["message"] = issue.Message,
                ["severity"] = issue.Severity.ToString(),
            };
            if (IssueLine(issue, text, stepLines) is int line) row["line"] = line;
            if (IssueFixEdits(issue, text, stepLines, steps) is { } fix) row["fix"] = fix;
            rows.Add(row);
        }
        return rows;
    }

    // ============ 删除 ============

    /// <summary>
    /// 删除草稿：任意来源 / 是否保存 / 是否已采纳都可删，可选 CAS。保留引用守卫：
    /// 被其他草稿调用的子动作草稿拒绝并回 <c>referencing[]</c>；正式动作 / 正式子动作不受影响。
    /// </summary>
    public static Dictionary<string, object?> StagingDelete(string draftId,
        string? expectedRevision = null, string? requestId = null)
    {
        if (Recall("ltools_staging_delete", draftId, requestId) is { } replay) return replay;

        string id = (draftId ?? "").Trim();
        DraftMeta meta = DraftStore.Find(id)
                        ?? throw new AiToolException("not_found", $"草稿不存在：{draftId}");
        string? revision = DraftStore.ComputeRevision(id);
        if (!string.IsNullOrWhiteSpace(expectedRevision) &&
            !string.Equals(expectedRevision.Trim(), revision ?? "", StringComparison.OrdinalIgnoreCase))
        {
            throw new AiToolException("version_conflict",
                $"草稿 {id} 的内容已被改动（当前 revision {ShortRevision(revision ?? "不可用")}）。" +
                "先 staging_read 重读，再删。");
        }

        if (meta.Kind == DraftKind.subaction)
        {
            List<(string Id, string Name)> users =
                DraftStore.ReferencingDraftRefs(DraftStore.SubActionIdOf(meta), exceptId: id);
            if (users.Count > 0)
            {
                var referencing = new List<Dictionary<string, object?>>();
                foreach ((string userId, string userName) in users)
                {
                    referencing.Add(new Dictionary<string, object?>
                    {
                        ["draftId"] = userId,
                        ["title"] = userName,
                    });
                }
                throw new AiToolException("referenced_draft",
                    $"还有 {users.Count} 份草稿在调用这个子动作（{string.Join("、", users.Take(3).Select(user => user.Name))}" +
                    (users.Count > 3 ? " 等" : "") + "）：先删或改 referencing[] 里的引用方草稿再删它。",
                    extra: new Dictionary<string, object?> { ["referencing"] = referencing });
            }
        }

        DraftStore.Delete(id);

        var payload = new Dictionary<string, object?>
        {
            ["draftId"] = id,
            ["deleted"] = true,
            ["revision"] = revision,
        };
        OmitEmpty(payload, "revision");
        if (requestId != null && requestId.Trim().Length > 0) payload["requestId"] = requestId.Trim();
        Remember("ltools_staging_delete", id, requestId, payload);
        return payload;
    }
}
