using LTools.Core.Actions;
using LTools.Core.Storage;
using LTools.Features;
using LTools.Features.Panel;

namespace LTools.Core.Ai;

/// <summary>采纳结果。</summary>
internal sealed class PromoteResult
{
    public required string ActionId { get; init; }

    public required bool Created { get; init; }

    public IReadOnlyList<string> ImportedImages { get; init; } = Array.Empty<string>();
}

/// <summary>
/// 草稿 → 正式动作（promote）。
/// </summary>
/// <remarks>
/// <para>
/// 这里复刻 Quicker 的三层结构：正式动作<b>只能</b>由采纳产生（用户在面板暂存区点，或 MCP
/// <c>ltools_staging_adopt</c> 走同一份 <c>new / replace / 复用</c> 语义）；没有直接改正式动作内容的
/// 文本 / JSON 写工具。写入统一走 <see cref="ConfigStore"/>（内部按需重新加载 → 改 → 保存），
/// 避免和设置页并发保存互相覆盖。
/// </para>
/// <para>
/// 图片：草稿 <c>staging/&lt;id&gt;/files/</c> 整体复制进 <c>actions/&lt;actionId&gt;/files/</c>，
/// 步骤里的 <c>files/x.png</c> 原样保留——不再改写路径，也不再往运行期目录复制一份。
/// 删除动作时整个目录进 <c>trash/</c>，图片跟着走，不需要按引用扫描孤儿。
/// </para>
/// <para>
/// 采纳是两阶段的：先把草稿 files/ 复制到临时目录，再换目录 + 更新动作；任何一步失败都恢复原文件、
/// 撤掉内存里的动作登记。**不能先 AddAction 再复制**：复制失败会留下一个引用了不存在文件的动作。
/// </para>
/// </remarks>
internal static class DraftPromoter
{
    /// <summary>
    /// 采纳草稿。<paramref name="mode"/> 是 <c>new</c>（新建动作）或 <c>replace</c>（覆盖来源动作）。
    /// 静态校验有 error 时拒绝采纳。
    /// </summary>
    public static PromoteResult Promote(string draftId, string mode, string? expectedRevision)
    {
        draftId = draftId.Trim();
        var meta = DraftStore.Find(draftId) ?? throw new ActionException($"草稿不存在：{draftId}");
        var snapshot = DraftStore.Read(draftId);
        if (snapshot.Program == null)
            throw new ActionException(snapshot.Error ?? "草稿内容不完整，无法采纳");

        if (!string.IsNullOrWhiteSpace(expectedRevision) && snapshot.Revision != null &&
            !string.Equals(expectedRevision.Trim(), snapshot.Revision, StringComparison.OrdinalIgnoreCase))
        {
            throw new DraftConflictException(
                $"草稿内容已被改动（当前 revision {snapshot.Revision[..12]}）。先重新读取，再采纳");
        }

        var validation = ActionValidator.Validate(snapshot.Program, snapshot.Revision, DraftStore.FilesDir(draftId),
            draftCheck: true);
        var issues = validation.Issues.Concat(DraftStore.ValidateAssets(draftId)).ToList();
        if (issues.Any(i => i.Severity == IssueSeverity.error))
        {
            string detail = string.Join("；", issues
                .Where(i => i.Severity == IssueSeverity.error)
                .Take(5)
                .Select(i => $"{i.Label}{i.Message}"));
            throw new ActionException($"静态校验没通过，先修好再采纳：{detail}");
        }

        var program = snapshot.Program.Clone();
        string draftFiles = DraftStore.FilesDir(draftId);
        RequireAdoptedSubActions(snapshot.Program, draftFiles);
        string title = string.IsNullOrWhiteSpace(program.Name) ? meta.Title ?? "AI 动作" : program.Name.Trim();
        bool replace = mode.Equals("replace", StringComparison.OrdinalIgnoreCase);

        PromoteResult result = replace
            ? Replace(meta, program, title, draftFiles)
            : CreateNew(program, title, draftFiles);

        // 动作带着自己的 files/ 一起删了，用户资源目录不归我们动。
        try { DraftStore.MarkPromoted(draftId, result.ActionId); }
        catch (Exception ex) { AppLog.Warn("Ai", $"采纳草稿 {draftId} 成功，但记录采纳状态失败：{ex.Message}"); }

        return result;
    }

    /// <summary>
    /// 这份程序引用了哪些「还没有正式版本」的子动作草稿（采纳前的护栏，也给自测直接用）。
    /// </summary>
    /// <remarks>
    /// 草稿环境里草稿优先，所以试运行跑的是未采纳的版本；直接采纳动作的话，正式动作会指向
    /// 不存在（或旧版）的子动作——「试运行好好的，采纳完就不一样了」。采纳前先问一遍。
    /// </remarks>
    internal static List<string> PendingSubActionDrafts(ActionProgram program, string? resourceRoot = null)
    {
        var local = new HashSet<string>(
            program.SubActions.Select(s => (s.Id ?? "").Trim()), StringComparer.OrdinalIgnoreCase);

        var pending = new List<string>();
        foreach ((string id, string _) in SubActionRefs.Of(program, resourceRoot))
        {
            string key = (id ?? "").Trim();
            if (key.Length == 0 || key.Contains("${", StringComparison.Ordinal)) continue;
            if (local.Contains(key)) continue;        // 动作内子动作随动作一起采纳
            if (SubActionStore.Exists(key)) continue; // 已有正式版本
            if (DraftSubActions.TryLoad(key) is not { } draft) continue; // 真没有：校验已经报错了

            string name = DraftStore.Find(draft.DraftId)?.Title ?? key;
            if (!pending.Contains(name)) pending.Add(name);
        }

        return pending;
    }

    /// <summary>采纳之前先确认：这份草稿调用的子动作，都已经有正式版本。</summary>
    private static void RequireAdoptedSubActions(ActionProgram program, string? resourceRoot)
    {
        List<string> pending = PendingSubActionDrafts(program, resourceRoot);
        if (pending.Count == 0) return;

        throw new ActionException(
            "这份草稿引用了还没采纳的子动作草稿：" + string.Join("、", pending) +
            "。先到暂存区把它们采纳为正式子动作，再采纳这个动作" +
            "（否则正式动作里会指向不存在或不一致的子动作）。");
    }

    /// <summary>
    /// 采纳后的简单动作标记：没有来源（新建）时，单步目标类形状 + icon=target 认成对应简单动作；
    /// 从已有简单动作覆盖时，仍保持原种类单步形状（图标可换 custom / 内置）才保留，否则清空。
    /// </summary>
    private static string? SimpleKindFor(ActionProgram program, ActionDto? existing)
    {
        SimpleActions.Kind? existingKind = SimpleActions.KindOf(existing);
        if (existingKind != null)
            return MatchesKindShape(existingKind, program) ? existingKind.Key : null;

        SimpleActions.Kind? targetKind = SimpleActions.TargetKindOfProgram(program);
        return targetKind != null && SimpleActions.IsTargetKind(targetKind)
               && string.Equals((program.Icon ?? "").Trim(), SimpleActions.TargetIcon, StringComparison.Ordinal)
            ? targetKind.Key
            : null;
    }

    private static bool MatchesKindShape(SimpleActions.Kind kind, ActionProgram program)
    {
        if (program.Steps.Count != 1) return false;
        Step step = program.Steps[0];
        if (!string.Equals(step.Unit, kind.Unit, StringComparison.OrdinalIgnoreCase)) return false;
        if (kind.Operation.Length == 0) return true;
        return step.In.TryGetValue("operation", out StepArg? op)
            && op.Kind == StepArgKind.literal
            && string.Equals(op.Literal.AsText(), kind.Operation, StringComparison.OrdinalIgnoreCase);
    }

    private static PromoteResult CreateNew(ActionProgram program, string title, string draftFiles)
    {
        string anchor = ConfigStore.ConfigPath;
        string actionId = ActionRegistry.NextId();
        program.Id = actionId;

        var action = new ActionDto
        {
            Id = actionId,
            Name = title,
            Icon = string.IsNullOrWhiteSpace(program.Icon) ? IconCatalog.Default : program.Icon,
            SimpleKind = SimpleKindFor(program, existing: null),
            Program = program,
        };

        bool committed = false;
        try
        {
            // 先复制文件：失败时还没有任何动作登记，直接清目录即可。
            var imported = Directory.Exists(draftFiles)
                ? ActionStore.CopyFilesFrom(anchor, actionId, draftFiles)
                : new List<string>();

            AiUi.Run(() =>
            {
                if (!ConfigStore.AddAction(action)) throw new ActionException("新建动作失败（名称不能为空）");
                ConfigStore.Save();
            });

            committed = true;
            AppLog.Info("Ai", $"采纳草稿 → 新动作 {actionId}「{title}」");
            return new PromoteResult { ActionId = actionId, Created = true, ImportedImages = imported };
        }
        finally
        {
            if (!committed)
            {
                try { ActionRegistry.Remove(actionId); } catch { /* 已不在表里 */ }
                try { ConfigStore.NotifyChanged(); } catch { /* 通知失败不掩盖原异常 */ }
                try { System.IO.Directory.Delete(ActionStore.ActionDir(anchor, actionId), recursive: true); }
                catch { /* 回滚失败也别掩盖原始异常 */ }
            }
        }
    }

    /// <summary>
    /// 覆盖来源的前置判定：来源不存在 / 无来源哈希 / 复制后被改过都返回原因，可以覆盖返回 null。
    /// 覆盖采纳与 MCP <c>staging_adopt(mode=replace)</c> 共用同一份比较（<see cref="DraftStore.HashActionContent"/>）。
    /// </summary>
    internal static string? ReplaceBlockedReason(DraftMeta meta) => EvaluateReplaceSource(meta).Reason;

    private static (string? Reason, ActionDto? Existing) EvaluateReplaceSource(DraftMeta meta)
    {
        string? baseId = meta.BaseActionId?.Trim();
        if (string.IsNullOrWhiteSpace(baseId))
            return ("这个草稿不是从正式动作复制的，只能「另存为新动作」", null);

        ActionDto? existing = AiUi.Run(() => ActionRegistry.FindById(baseId));
        if (existing == null)
            return ($"原动作已删除（{baseId}），请另存为新动作", null);

        if (string.IsNullOrWhiteSpace(meta.BaseSourceHash))
            return ("草稿没有记录来源动作的内容哈希，请另存为新动作", null);

        var original = AiUi.Run(() => existing.Clone());
        string currentHash = DraftStore.HashActionContent(existing.Id, original.Program ?? new ActionProgram());
        if (!string.Equals(currentHash, meta.BaseSourceHash, StringComparison.OrdinalIgnoreCase))
            return ("原动作在你复制之后已被修改，覆盖会丢掉那些改动；请另存为新动作", null);

        return (null, existing);
    }

    private static PromoteResult Replace(DraftMeta meta, ActionProgram program, string title, string draftFiles)
    {
        (string? reason, ActionDto? existing) = EvaluateReplaceSource(meta);
        if (reason != null) throw new ActionException(reason);
        ActionDto original = AiUi.Run(() => existing!.Clone());
        SimpleActions.Kind? originalKind = SimpleActions.KindOf(original);
        string? simpleKind = SimpleKindFor(program, original);

        string anchor = ConfigStore.ConfigPath;
        string actionId = existing!.Id;
        string actionDir = ActionStore.ActionDir(anchor, actionId);
        string currentFiles = ActionStore.FilesDir(anchor, actionId);
        string suffix = Guid.NewGuid().ToString("N")[..8];
        string newFiles = Path.Combine(actionDir, ".files-new-" + suffix);
        string oldFiles = Path.Combine(actionDir, ".files-old-" + suffix);

        bool oldMoved = false;
        bool newMoved = false;
        bool committed = false;
        try
        {
            System.IO.Directory.CreateDirectory(actionDir);
            CopyDirectory(draftFiles, newFiles);

            if (System.IO.Directory.Exists(currentFiles))
            {
                System.IO.Directory.Move(currentFiles, oldFiles);
                oldMoved = true;
            }

            System.IO.Directory.Move(newFiles, currentFiles);
            newMoved = true;

            program.Id = actionId;
            string? mappedIcon = null;
            if (simpleKind == null)
            {
                string sourceIcon = !string.IsNullOrWhiteSpace(program.Icon) ? program.Icon! : original.Icon ?? "";
                mappedIcon = SimpleActions.IconForNonSimple(originalKind, sourceIcon);
                program.Icon = mappedIcon;
            }

            AiUi.Run(() =>
            {
                var update = original.Clone();
                update.Name = title;
                update.SimpleKind = simpleKind;
                if (simpleKind == null)
                {
                    if (mappedIcon is { Length: > 0 } || !string.IsNullOrWhiteSpace(program.Icon))
                        update.Icon = mappedIcon;
                }
                else if (!string.IsNullOrWhiteSpace(program.Icon))
                {
                    update.Icon = program.Icon;
                }
                update.Program = program;
                ConfigStore.UpdateAction(update);
                ConfigStore.Save();
            });

            committed = true;
            AppLog.Info("Ai", $"采纳草稿 → 覆盖动作 {actionId}「{title}」");
            return new PromoteResult
            {
                ActionId = actionId,
                Created = false,
                ImportedImages = ListFiles(currentFiles),
            };
        }
        finally
        {
            if (!committed)
            {
                // 先把文件恢复到覆盖前：原动作仍指向旧内容。
                try
                {
                    if (newMoved && System.IO.Directory.Exists(currentFiles))
                        System.IO.Directory.Delete(currentFiles, recursive: true);
                    if (oldMoved && System.IO.Directory.Exists(oldFiles))
                        System.IO.Directory.Move(oldFiles, currentFiles);
                }
                catch (Exception ex)
                {
                    AppLog.Error("Ai", $"采纳回滚 files/ 失败（{actionId}）：{ex.Message}", ex);
                }

                // 内存里的 UpdateAction 已经发过变更通知；Save 失败时把旧动作放回去。
                try { AiUi.Run(() => ConfigStore.UpdateAction(original)); }
                catch { /* 回滚通知失败不掩盖原异常 */ }
            }
            else
            {
                try
                {
                    if (System.IO.Directory.Exists(oldFiles))
                        System.IO.Directory.Delete(oldFiles, recursive: true);
                }
                catch (Exception ex)
                {
                    AppLog.Warn("Ai", $"采纳后清理旧 files/ 失败（{actionId}）：{ex.Message}");
                }
            }

            try
            {
                if (System.IO.Directory.Exists(newFiles))
                    System.IO.Directory.Delete(newFiles, recursive: true);
            }
            catch { /* 临时目录留着不影响动作 */ }
        }
    }

    private static void CopyDirectory(string source, string destination)
    {
        System.IO.Directory.CreateDirectory(destination);
        if (!System.IO.Directory.Exists(source)) return;

        foreach (string file in System.IO.Directory.EnumerateFiles(source))
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: true);
        foreach (string dir in System.IO.Directory.EnumerateDirectories(source))
            CopyDirectory(dir, Path.Combine(destination, Path.GetFileName(dir)));
    }

    private static List<string> ListFiles(string dir)
    {
        var list = new List<string>();
        if (!System.IO.Directory.Exists(dir)) return list;

        foreach (string file in System.IO.Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            list.Add("files/" + Path.GetRelativePath(dir, file).Replace('\\', '/'));
        list.Sort(StringComparer.OrdinalIgnoreCase);
        return list;
    }
}
