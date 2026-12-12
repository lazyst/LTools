using System.Collections;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using LTools.Core.Ai;

namespace AiSmoke;

/// <summary>
/// AI 写作闭环的端到端冒烟：直接调 MCP 工具实现，覆盖
/// guide → units → create(text) → read → edit → check → run → save →
/// history / diff / export / adoption_preview → restore，以及 revision 冲突与错误包形状。
/// 可重复执行，结束时删除自己建的草稿。
/// </summary>
internal static class Program
{
    private static int _pass, _fail;

    private const string StartText = """
        [action] name="AI 冒烟"
        [steps]
        flow.set name="x" value=1
        flow.delay ms=1
        """;

    private static async Task<int> Main()
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;

        string title = "AI 冒烟 " + Guid.NewGuid().ToString("N")[..6];
        Dictionary<string, object?> created = AiToolHandlers.StagingCreate(title, "e2e smoke", null,
            text: StartText);
        string id = (string)created["draftId"]!;
        string revision = (string)created["revision"]!;
        string? exportPath = null;

        try
        {
            GuideAndUnits();
            Skills();

            // 读：整份文本 + 按行切片。
            Dictionary<string, object?> read = AiToolHandlers.StagingRead(id);
            string text = (string)read["text"]!;
            Ok(text.Contains("[steps]", StringComparison.Ordinal), "read 应回整份动作文本");
            Ok((int)read["totalLines"]! >= 4, "read 应回总行数");
            Dictionary<string, object?> slice = AiToolHandlers.StagingRead(id, 3, 2);
            Ok((int)slice["lineCount"]! == 2 && ((string)slice["text"]!).Split('\n').Length == 2,
                "read(lineStart, lineCount) 应只回两行");

            // edit：只改 delay 那一行，其余不变。
            string[] before = text.Split('\n');
            string delay = before.First(line => line.StartsWith("flow.delay", StringComparison.Ordinal));
            string delayNew = delay.Replace("ms=1", "ms=2", StringComparison.Ordinal);
            Dictionary<string, object?> edited = AiToolHandlers.StagingEdit(id, Edits((delay, delayNew)), revision);
            revision = (string)edited["revision"]!;
            Ok(revision != (string)created["revision"]!, "edit 后 revision 应变化");
            Ok(edited["applied"] is IList one && one.Count == 1, "edit 应报告应用 1 项");
            string afterEdit = (string)(AiToolHandlers.StagingRead(id)["text"]!);
            string[] after = afterEdit.Split('\n');
            bool othersSame = after.Length == before.Length;
            for (int i = 0; i < before.Length && othersSame; i++)
                if (!before[i].StartsWith("flow.delay", StringComparison.Ordinal))
                    othersSame = after[i] == before[i];
            Ok(othersSame && afterEdit.Contains(delayNew, StringComparison.Ordinal), "只改命中那一行，其余字节不变");

            // revision 冲突：旧 revision 再改必须拒绝，内容不变。
            bool conflict = false;
            try { AiToolHandlers.StagingEdit(id, Edits((delayNew, delay)), (string)created["revision"]!); }
            catch (Exception ex) when (ex.GetType().Name == "DraftConflictException") { conflict = true; }
            Ok(conflict, "旧 revision 应触发 version_conflict");

            // 歧义：两处同名整批不落盘。
            const string dup = """
                [action] name="AI 冒烟 · 歧义"
                [steps]
                flow.set name="x" value=1
                flow.set name="x" value=1
                """;
            Dictionary<string, object?> dupWritten = AiToolHandlers.StagingWrite(id, dup, revision);
            string dupRevision = (string)dupWritten["revision"]!;
            string dupText = (string)(AiToolHandlers.StagingRead(id)["text"]!);
            string dupLine = dupText.Split('\n')
                .First(line => line.StartsWith("flow.set", StringComparison.Ordinal));
            string beforeRejected = (string)(AiToolHandlers.StagingRead(id)["text"]!);
            Dictionary<string, object?> rejected = AiToolHandlers.StagingEdit(id,
                Edits((dupLine, dupLine.Replace("value=1", "value=2", StringComparison.Ordinal))), dupRevision);
            Ok(rejected["ok"] is false, "两处命中应失败");
            Ok(((Dictionary<string, object?>)((IList)rejected["failed"]!)[0]!)["code"] as string == "ambiguous_edit",
                "不唯一给 ambiguous_edit");
            Ok(rejected["revision"] as string == dupRevision, "失败时 revision 不变");
            Ok((string)(AiToolHandlers.StagingRead(id)["text"]!) == beforeRejected, "失败回执不改内容");

            // 回到合法草稿再走保存链路。
            Dictionary<string, object?> restoredText = AiToolHandlers.StagingWrite(id, StartText, dupRevision);
            revision = (string)restoredText["revision"]!;

            // check：runnable、回 shape。
            Dictionary<string, object?> check = AiToolHandlers.StagingCheck(id);
            Ok(check["runnable"] is true, $"check 应 runnable（blocking={(check["blocking"] ?? "?")}）");
            Ok(check["shape"] is "steps", "check 应回 shape=steps");

            // save → history → diff（无改动）。
            Dictionary<string, object?> saved = AiToolHandlers.StagingSave(id, revision, "smoke save");
            Ok(saved["savedRevision"] is string savedRevision0 && savedRevision0.Length > 0,
                "save 后应回 savedRevision");
            Ok(saved["check"] is Dictionary<string, object?> nested && nested["blocking"] is 0,
                "save 总是先校验，回执带 check.blocking");
            string savedRevision = (string)saved["savedRevision"]!;

            Dictionary<string, object?> history = AiToolHandlers.StagingHistory(id);
            var snapshots = (IList)history["history"]!;
            Ok(snapshots.Count >= 1, "history 至少应有一份快照");
            string snapshot = (string)((Dictionary<string, object?>)snapshots[0]!)["snapshot"]!;

            Dictionary<string, object?> diff = AiToolHandlers.StagingDiff(id, "saved");
            Ok(diff["available"] is true, "diff(saved) 应可用");
            Ok(((Dictionary<string, object?>)diff["diff"]!)["changed"] is 0, "刚保存后 diff 应无改动");

            // export：zip 里应有 program.json。
            Dictionary<string, object?> export = AiToolHandlers.StagingExport(id);
            exportPath = (string)export["path"]!;
            Ok(File.Exists(exportPath), "导出 zip 应存在");
            using (var zip = System.IO.Compression.ZipFile.OpenRead(exportPath))
                Ok(zip.Entries.Any(entry => entry.FullName == "program.json"), "导出包应含 program.json");

            // adoption preview：只读预检。
            Dictionary<string, object?> preview = AiToolHandlers.StagingAdoptionPreview(id);
            Ok(preview["canAdopt"] is true, "合法草稿应可采纳（预检）");
            Ok(preview["needsHuman"] is IList human && human.Count == 0, "普通草稿不应有需要人步骤");

            // 改一下，再恢复快照。
            Dictionary<string, object?> patched2 = AiToolHandlers.StagingEdit(id,
                Edits((delayNew, delayNew.Replace("ms=2", "ms=3", StringComparison.Ordinal))), savedRevision);
            Dictionary<string, object?> afterRestore = AiToolHandlers.StagingRestore(id, snapshot,
                (string)patched2["revision"]!);
            Ok((string?)afterRestore["revision"] == savedRevision, "restore 应回到保存版本");

            // run：AllowRealRun 关着是 real_run_disabled；开着就无害地跑一次。
            RunSmoke(id);

            // 错误包形状：过期 revision 触发冲突，验证 code / hint / docs / stateUnknown，且没有 error 别名。
            string errorJson = AiToolHandlers.Call("ltools_staging_write", id,
                () => AiToolHandlers.StagingWrite(id, StartText, "deadbeefdeadbeefdeadbeefdeadbeef"));
            using var errorDoc = JsonDocument.Parse(errorJson);
            JsonElement root = errorDoc.RootElement;
            Ok(root.GetProperty("ok").GetBoolean() == false, "错误回执 ok 应为 false");
            Ok(root.GetProperty("code").GetString() == "version_conflict", "错误回执 code 应为 version_conflict");
            Ok(!root.TryGetProperty("error", out _), "错误回执不再有 error 别名");
            Ok(root.GetProperty("hint").GetString()?.Length > 0, "错误回执应带 hint");
            Ok(root.GetProperty("docs").GetArrayLength() > 0, "错误回执应带 docs");
            Ok(root.TryGetProperty("stateUnknown", out _), "错误回执应带 stateUnknown");

            // 应用目录：至少能返回形状（首次可能触发后台扫描）。
            Dictionary<string, object?> apps = AiToolHandlers.AppsSearch("notepad", 5);
            Ok(apps["apps"] is IList, "apps_search 应返回 apps 列表");
        }
        finally
        {
            try
            {
                AiToolHandlers.StagingDelete(id);
                Ok(true, "清理冒烟草稿");
            }
            catch (Exception ex)
            {
                Ok(false, "清理冒烟草稿失败：" + ex.Message);
            }

            if (exportPath != null && File.Exists(exportPath))
            {
                try { File.Delete(exportPath); } catch { /* 清理失败不影响结果 */ }
            }
        }

        Console.WriteLine($"AI 冒烟：通过 {_pass} / 失败 {_fail}");
        return _fail == 0 ? 0 : 1;
    }

    private static void RunSmoke(string id)
    {
        string requestId = "smoke-" + id;
        try
        {
            Dictionary<string, object?> run = AiToolHandlers.StagingRun(id, null, null,
                null, "workingCopy", requestId);
            string runId = (string)run["runId"]!;
            Ok((string?)run["source"] == "workingCopy", "run 应回 source=workingCopy");

            // requestId 幂等：同一 requestId 不重复执行。
            Dictionary<string, object?> again = AiToolHandlers.StagingRun(id, null, null,
                null, "workingCopy", requestId);
            Ok((string?)again["runId"] == runId, "同一 requestId 应复用 runId");

            for (int i = 0; i < 80; i++)
            {
                Dictionary<string, object?> overview = AiToolHandlers.RunOutput(runId, 0, 10, "overview");
                if (overview["finished"] is true) break;
                Thread.Sleep(100);
            }

            Dictionary<string, object?> final = AiToolHandlers.RunOutput(runId, 0, 10, "overview");
            Ok(final["finished"] is true, "run 应在超时内结束");
            Dictionary<string, object?> events = AiToolHandlers.RunOutput(runId, 0, 10, "events");
            Ok(events["events"] is IList list && list.Count >= 2, "events 视图应至少有 2 步");
            Dictionary<string, object?> value = AiToolHandlers.RunOutput(runId, 0, 10, "value");
            Ok(value["values"] is IList, "value 视图应返回列表");
        }
        catch (AiToolException ex) when (ex.Code is "real_run_disabled" or "busy")
        {
            Ok(true, $"真跑护栏生效：{ex.Code}");
        }
        catch (Exception ex)
        {
            Ok(false, "run 失败：" + ex.Message);
        }
    }

    private static void GuideAndUnits()
    {
        Dictionary<string, object?> guide = AiToolHandlers.Guide("网页", true);
        Ok(guide["routes"] is IList routes && routes.Count > 0, "guide 应给路线");
        Ok(guide["ruleIds"] is IList ids && ids.Count == 3, "guide 只给 3 个规则 id");
        Ok(!guide.ContainsKey("task"), "guide 不回显 task（长度随任务串）");
        Ok(!guide.ContainsKey("more"), "guide 不再带非常驻工具目录");
        var route = ((IList)guide["routes"]!).Cast<Dictionary<string, object?>>().First();
        Ok(route["read"] is Dictionary<string, object?> read &&
           (string?)read["page"] == "skills/browser" && (string?)read["when"] is { Length: > 0 },
            "命中路线的 read 指向 skills/browser 并带 when");
        Ok(guide["next"] is Dictionary<string, object?> next0 &&
           (string?)next0["tool"] == "ltools_staging_create", "guide.next 指向 staging_create");

        Dictionary<string, object?> created = AiToolHandlers.StagingCreate("冒烟 · guide", "smoke", null);
        try
        {
            Ok(created["next"] is Dictionary<string, object?> next &&
               (string?)next["tool"] == "ltools_staging_write", "create.next 指向 staging_write");
            Ok(created["rules"] is IList rules && ((IList)created["rules"]!).Cast<Dictionary<string, object?>>()
                   .Any(rule => (string?)rule["id"] == "shape"), "create 回执挂 shape");
        }
        finally
        {
            AiToolHandlers.StagingDelete((string)created["draftId"]!);
        }

        Dictionary<string, object?> list = AiToolHandlers.Units("窗口", null, null, null, null, 3);
        Ok((int)list["total"]! >= 1, "units 应命中窗口单元");
        Ok(((IList)list["units"]!).Count <= 3, "units limit 生效");

        Dictionary<string, object?> get = AiToolHandlers.Units(null, "text.clipboard", null, null, null, 30);
        var card = ((IList)get["units"]!).Cast<Dictionary<string, object?>>().First();
        Ok(card["example"] != null, "text.clipboard 规格卡应带 example");
        Ok(card["pitfalls"] is IList, "规格卡应带 pitfalls");
    }

    private static void Skills()
    {
        Dictionary<string, object?> skill = AiToolHandlers.Knowledge("skills/author", null, null, false);
        Ok(((string)skill["content"]!).Contains("staging_edit"), "skills/author 应说明增量写（staging_edit）");
        Ok(((string)skill["content"]!).Contains("## 可直接写的单元"), "skills/author 应有可直接写的单元清单");

        Dictionary<string, object?> tools = AiToolHandlers.Knowledge("tools", null, null, false);
        string content = (string)tools["content"]!;
        int hidden = KnowledgePack.HiddenToolGroups.Sum(group => group.Tools.Length);
        Ok(hidden == 25, $"非常驻工具应 25 个（实际 {hidden}）");
        foreach (var group in KnowledgePack.HiddenToolGroups)
            Ok(group.Tools.All(tool => content.Contains(tool, StringComparison.Ordinal)),
                $"tools 页应列出「{group.Name}」组的全部工具");
    }

    private static JsonElement Edits(params (string Old, string New)[] rows) =>
        JsonSerializer.SerializeToElement(rows.Select(row => new Dictionary<string, object?>
        {
            ["oldText"] = row.Old,
            ["newText"] = row.New,
        }).ToList());

    private static void Ok(bool condition, string message)
    {
        if (condition)
        {
            _pass++;
            Console.WriteLine("ok   " + message);
        }
        else
        {
            _fail++;
            Console.WriteLine("FAIL " + message);
        }
    }
}
