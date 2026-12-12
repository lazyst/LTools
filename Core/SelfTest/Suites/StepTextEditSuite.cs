using System.Text.Json;
using LTools.Core.Actions;
using LTools.Core.Ai;

namespace LTools.Core.SelfTest;

/// <summary>
/// 写作面按行增量改（<c>staging_edit</c>）：整行块唯一命中、行漂移、批内一项失败全不落盘、revision 冲突。
/// </summary>
/// <remarks>
/// 断言都落在「草稿文本有没有变」与回执的 <c>applied / failed / revision</c> 上：
/// 这三项是 agent 决定下一步的依据，不能只测解析函数。
/// </remarks>
internal static class StepTextEditSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("steptext", "按行替换：唯一命中 / lineStart / replaceAll", UniqueMatch));
        cases.Add(new("steptext", "按行替换：两处命中整批不应用", AmbiguousBatch));
        cases.Add(new("steptext", "按行替换：行漂移后仍按整行命中", LineDrift));
        cases.Add(new("steptext", "staging_edit：批内一项失败全不落盘", AtomicBatch));
        cases.Add(new("steptext", "staging_edit：revision 冲突不改内容", ConflictKeepsText));
    }

    private static readonly string Fixture = string.Join('\n',
        "[action] name=\"编辑\"",
        "[steps]",
        "ui.toast text=\"一\"",
        "ui.toast text=\"一\"",
        "flow.delay ms=5",
        "");

    private static void UniqueMatch()
    {
        string root = TempDir("edit-unique");
        using var staging = DraftStore.UseDirectoryForTests(root);
        var created = new List<string>();
        try
        {
            (string id, string revision, string text) = NewDraft("编辑 · 唯一", Fixture, created);
            string[] lines = text.Split('\n');
            string toast = lines.First(line => line.StartsWith("ui.toast", StringComparison.Ordinal));
            int firstToast = Array.FindIndex(lines, line => line == toast);
            string changed = toast.Replace("text=\"一\"", "text=\"甲\"", StringComparison.Ordinal);

            // 两处同名：没给 lineStart 必须拒绝，且一个字都不改。
            Dictionary<string, object?> ambiguous = Edit(id, revision,
                (toast, changed, null, false));
            Check.Equal(false, ambiguous["ok"], "两处命中应失败");
            Check.Equal("edit_failed", (string?)ambiguous["code"], "失败回执 code=edit_failed");
            Check.Equal(revision, (string?)ambiguous["revision"], "失败时 revision 不变");
            Check.Equal(0, ((List<object?>)ambiguous["applied"]!).Count, "失败时 applied 为空");
            string failureCode = (string)((Dictionary<string, object?>)((List<object?>)ambiguous["failed"]!)[0]!)["code"]!;
            Check.Equal("ambiguous_edit", failureCode, "不唯一给 ambiguous_edit");
            Check.Equal(text, TextOf(id), "歧义时原文不变");

            // lineStart 消歧：只改选中的那一行。
            Dictionary<string, object?> at = Edit(id, revision, (toast, changed, firstToast + 2, false));
            Check.Equal(0, (int)at["blocking"]!, "消歧后成功");
            var applied = (List<object?>)at["applied"]!;
            Check.Equal(firstToast + 2, (int)((Dictionary<string, object?>)applied[0]!)["lineStart"]!,
                "applied 的行号是选中的那一行");
            string[] after = TextOf(id).Split('\n');
            Check.Equal(toast, after[firstToast], "前面的同名步骤不动");
            Check.Equal(changed.TrimEnd(), after[firstToast + 1].TrimEnd(), "选中的那一行已改");
            Check.Equal(lines.Length, after.Length, "行数不变");

            // replaceAll：另起一份草稿，两处一起换。
            (string allId, string allRevision, string allText) = NewDraft("编辑 · 全换", Fixture, created);
            string allToast = allText.Split('\n').First(line => line.StartsWith("ui.toast", StringComparison.Ordinal));
            Dictionary<string, object?> all = Edit(allId, allRevision,
                (allToast, allToast.Replace("一", "全", StringComparison.Ordinal), null, true));
            Check.Equal(0, (int)all["blocking"]!, "replaceAll 成功");
            Check.Equal(2, TextOf(allId).Split('\n')
                    .Count(line => line.Contains("text=\"全\"", StringComparison.Ordinal)),
                "两处都换");
        }
        finally
        {
            Cleanup(created, root);
        }
    }

    private static void AmbiguousBatch()
    {
        string root = TempDir("edit-ambiguous");
        using var staging = DraftStore.UseDirectoryForTests(root);
        var created = new List<string>();
        try
        {
            (string id, string revision, string text) = NewDraft("编辑 · 歧义", Fixture, created);
            string[] lines = text.Split('\n');
            string toast = lines.First(line => line.StartsWith("ui.toast", StringComparison.Ordinal));
            string delay = lines.First(line => line.StartsWith("flow.delay", StringComparison.Ordinal));

            Dictionary<string, object?> result = Edit(id, revision,
                (delay, delay.Replace("ms=5", "ms=50", StringComparison.Ordinal), null, false),
                (toast, toast.Replace("一", "二", StringComparison.Ordinal), null, false));
            Check.Equal(false, result["ok"], "批里第二项歧义应失败");
            Check.Equal(revision, (string?)result["revision"], "整批不落盘，revision 不变");
            Check.Equal(0, ((List<object?>)result["applied"]!).Count, "失败批次 applied 为空");
            var failed = (Dictionary<string, object?>)((List<object?>)result["failed"]!)[0]!;
            Check.Equal(1, (int)failed["index"]!, "失败项 index 指第二项");
            Check.Equal(text, TextOf(id), "第一项也没有落盘");
        }
        finally
        {
            Cleanup(created, root);
        }
    }

    private static void LineDrift()
    {
        string root = TempDir("edit-drift");
        using var staging = DraftStore.UseDirectoryForTests(root);
        var created = new List<string>();
        try
        {
            const string source = """
                [action] name="漂移"
                [steps]
                flow.delay ms=1
                ui.toast text="甲"
                ui.toast text="乙"
                """;
            (string id, string revision, string text) = NewDraft("编辑 · 漂移", source, created);
            string[] lines = text.Split('\n');
            string delay = lines.First(line => line.StartsWith("flow.delay", StringComparison.Ordinal));
            string second = lines.First(line => line.Contains("text=\"乙\"", StringComparison.Ordinal));

            // 第一项删掉上面的一行；第二项只按整行匹配，不靠原行号。
            Dictionary<string, object?> result = Edit(id, revision,
                (delay, "", null, false),
                (second, second.Replace("乙", "丙", StringComparison.Ordinal), null, false));
            Check.Equal(0, (int)result["blocking"]!, "两项都应应用");
            var applied = (List<object?>)result["applied"]!;
            Check.Equal(2, applied.Count, "两项都报告 applied");
            string after = TextOf(id);
            Check.False(after.Contains("flow.delay", StringComparison.Ordinal), "第一项删掉了那一行");
            Check.True(after.Contains("text=\"丙\"", StringComparison.Ordinal), "第二项在行号漂移后仍命中");
            int secondLine = (int)((Dictionary<string, object?>)applied[1]!)["lineStart"]!;
            Check.Equal(Array.FindIndex(after.Split('\n'),
                line => line.Contains("text=\"丙\"", StringComparison.Ordinal)) + 1, secondLine,
                "applied 的行号按改完后的文本算");
        }
        finally
        {
            Cleanup(created, root);
        }
    }

    private static void AtomicBatch()
    {
        string root = TempDir("edit-atomic");
        using var staging = DraftStore.UseDirectoryForTests(root);
        var created = new List<string>();
        try
        {
            (string id, string revision, string text) = NewDraft("编辑 · 原子", Fixture, created);
            string[] lines = text.Split('\n');
            string toast = lines.First(line => line.StartsWith("ui.toast", StringComparison.Ordinal));
            string delay = lines.First(line => line.StartsWith("flow.delay", StringComparison.Ordinal));

            Dictionary<string, object?> result = Edit(id, revision,
                (delay, delay.Replace("ms=5", "ms=50", StringComparison.Ordinal), null, false),
                ("没有这一行", "x", null, false),
                (toast, toast.Replace("一", "三", StringComparison.Ordinal), null, false));
            Check.Equal(false, result["ok"], "中间一项找不到应失败");
            Check.Equal(1, (int)((Dictionary<string, object?>)((List<object?>)result["failed"]!)[0]!)["index"]!,
                "失败项 index 指第二项");
            Check.Equal(revision, (string?)result["revision"], "revision 不变");
            Check.Equal(text, TextOf(id), "前一项与后一项都没落盘");
        }
        finally
        {
            Cleanup(created, root);
        }
    }

    private static void ConflictKeepsText()
    {
        string root = TempDir("edit-conflict");
        using var staging = DraftStore.UseDirectoryForTests(root);
        var created = new List<string>();
        try
        {
            (string id, string revision, string text) = NewDraft("编辑 · 冲突", Fixture, created);
            string delay = text.Split('\n').First(line => line.StartsWith("flow.delay", StringComparison.Ordinal));
            Dictionary<string, object?> first = Edit(id, revision,
                (delay, delay.Replace("ms=5", "ms=50", StringComparison.Ordinal), null, false));
            string afterFirst = TextOf(id);

            string delayNow = afterFirst.Split('\n')
                .First(line => line.StartsWith("flow.delay", StringComparison.Ordinal));
            bool conflict = false;
            try
            {
                Edit(id, revision,
                    (delayNow, delayNow.Replace("ms=50", "ms=9", StringComparison.Ordinal), null, false));
            }
            catch (Exception ex) when (ex.GetType().Name == "DraftConflictException")
            {
                conflict = true;
            }

            Check.True(conflict, "旧 revision 应触发 version_conflict");
            Check.Equal(afterFirst, TextOf(id), "冲突时草稿内容不变");
            Check.Equal((string)first["revision"]!, DraftStore.ComputeRevision(id), "revision 仍是第一次改完的值");
        }
        finally
        {
            Cleanup(created, root);
        }
    }

    private static (string Id, string Revision, string Text) NewDraft(string title, string text,
        List<string> created)
    {
        Dictionary<string, object?> payload = AiToolHandlers.StagingCreate(title, "steptext edit", null,
            text: text);
        string id = (string)payload["draftId"]!;
        created.Add(id);
        Dictionary<string, object?> read = AiToolHandlers.StagingRead(id);
        return (id, (string)read["revision"]!, (string)read["text"]!);
    }

    private static string TextOf(string id) => (string)AiToolHandlers.StagingRead(id)["text"]!;

    private static Dictionary<string, object?> Edit(string id, string revision,
        params (string Old, string New, int? LineStart, bool ReplaceAll)[] rows)
    {
        JsonElement edits = JsonSerializer.SerializeToElement(rows.Select(row =>
        {
            var item = new Dictionary<string, object?>
            {
                ["oldText"] = row.Old,
                ["newText"] = row.New,
            };
            if (row.LineStart != null) item["lineStart"] = row.LineStart;
            if (row.ReplaceAll) item["replaceAll"] = true;
            return item;
        }).ToList());
        return AiToolHandlers.StagingEdit(id, edits, revision);
    }

    private static string TempDir(string prefix)
    {
        string dir = Path.Combine(Path.GetTempPath(), "ltools-" + prefix + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void Cleanup(List<string> created, string root)
    {
        foreach (string id in created)
        {
            try { DraftStore.Delete(id, force: true); }
            catch { /* 清理失败不影响断言 */ }
        }

        try { Directory.Delete(root, recursive: true); } catch { /* 留给系统 */ }
    }
}
