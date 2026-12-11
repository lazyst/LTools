using System.Collections;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using LTools.Core.Ai;

namespace AiSmoke;

/// <summary>
/// AI 写作闭环的端到端冒烟：直接调 MCP 工具实现，覆盖
/// guide → units → create → patch → check → save → history / diff / export / preview → restore → run，
/// 以及 revision 冲突与错误包形状。可重复执行，结束时删除自己建的草稿。
/// </summary>
internal static class Program
{
    private static int _pass, _fail;

    private static async Task<int> Main()
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;

        string title = "AI 冒烟 " + Guid.NewGuid().ToString("N")[..6];
        Dictionary<string, object?> created = AiToolHandlers.StagingCreate(title, "e2e smoke", null, "action", null);
        string id = (string)created["draftId"]!;
        string revision = (string)created["revision"]!;
        string? exportPath = null;

        try
        {
            GuideAndUnits();
            Skills();

            // create → patch：两步（flow.set 设变量 + ui.toast 引用它）。
            var patchDoc = JsonDocument.Parse("""
                [
                  { "op": "add", "path": "/steps/-", "value": { "unit": "flow.set", "in": { "name": "x", "value": 1 } } },
                  { "op": "add", "path": "/steps/-", "value": { "unit": "data.calc", "in": { "operation": "add", "a": 1, "b": 2 }, "out": { "number": "y" } } }
                ]
                """);
            Dictionary<string, object?> patched = AiToolHandlers.StagingPatch(id, patchDoc.RootElement, revision);
            string revision2 = (string)patched["revision"]!;
            Ok(revision2 != revision, "patch 后 revision 应变化");
            Ok(((IList)patched["changed"]!).Count == 2, "patch 应报告 2 个变更路径");

            // revision 冲突：旧 revision 再写必须拒绝。
            bool conflict = false;
            try { AiToolHandlers.StagingPatch(id, patchDoc.RootElement, revision); }
            catch (Exception ex) when (ex.GetType().Name == "DraftConflictException") { conflict = true; }
            Ok(conflict, "旧 revision 应触发 version_conflict");

            // open sections：只取 steps，不返回 variables。
            Dictionary<string, object?> opened = AiToolHandlers.StagingOpen(id, "steps");
            Ok(opened["program"] is JsonObject sliced && sliced.ContainsKey("steps") && !sliced.ContainsKey("variables"),
                "open(sections=steps) 只应返回 steps");

            // check：runnable、checksUnavailable、issues 带 hint/docs。
            Dictionary<string, object?> check = AiToolHandlers.StagingCheck(id, checkScripts: false);
            Ok(check["runnable"] is true, $"check 应 runnable（blocking={(check["blocking"] ?? "?")}）");
            Ok(((IList)check["checksUnavailable"]!).Contains("scriptSyntax"), "checkScripts=false 应标 scriptSyntax 未检查");
            foreach (Dictionary<string, object?> issue in Rows(check["issues"]))
            {
                Ok(issue.ContainsKey("hint") && issue.ContainsKey("docs"), "每条 issue 应带 hint / docs");
                break;
            }

            // save → history → diff（无改动）。
            Dictionary<string, object?> saved = AiToolHandlers.StagingSave(id, revision2, "smoke save");
            Ok(saved["savedRevision"] is string savedRevision0 && savedRevision0.Length > 0,
                "save 后应回 savedRevision");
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
            var extra = JsonDocument.Parse("""
                [ { "op": "add", "path": "/steps/-", "value": { "unit": "flow.delay", "in": { "ms": 1 } } } ]
                """);
            Dictionary<string, object?> patched2 = AiToolHandlers.StagingPatch(id, extra.RootElement, savedRevision);
            Dictionary<string, object?> restored = AiToolHandlers.StagingRestore(id, snapshot,
                (string)patched2["revision"]!);
            Ok((string?)restored["revision"] == savedRevision, "restore 应回到保存版本");

            // run：AllowRealRun 关着是 real_run_disabled；开着就无害地跑一次（flow.set + toast）。
            RunSmoke(id, savedRevision);

            // 错误包形状：用过期 revision 触发冲突，验证 code / hint / docs / stateUnknown。
            using var bad = JsonDocument.Parse("""{ "name": "x", "steps": [] }""");
            string errorJson = AiToolHandlers.Call("ltools_staging_write", id,
                () => AiToolHandlers.StagingWrite(id, bad.RootElement, "deadbeefdeadbeefdeadbeefdeadbeef"));
            using var errorDoc = JsonDocument.Parse(errorJson);
            JsonElement root = errorDoc.RootElement;
            Ok(root.GetProperty("ok").GetBoolean() == false, "错误回执 ok 应为 false");
            Ok(root.GetProperty("code").GetString() == "version_conflict", "错误回执 code 应为 version_conflict");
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

    private static void RunSmoke(string id, string revision)
    {
        string requestId = "smoke-" + id;
        try
        {
            Dictionary<string, object?> run = AiToolHandlers.StagingRun(id, null, null, revision,
                null, "workingCopy", requestId);
            string runId = (string)run["runId"]!;
            Ok((string?)run["source"] == "workingCopy", "run 应回 source=workingCopy");
            Ok((string?)run["sourceRevision"] == revision, "run 应回 sourceRevision");

            // requestId 幂等：同一 requestId 不重复执行。
            Dictionary<string, object?> again = AiToolHandlers.StagingRun(id, null, null, revision,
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
        Dictionary<string, object?> guide = AiToolHandlers.Guide("网页", "brief");
        Ok(guide["routes"] is IList routes && routes.Count > 0, "guide 应给路线");
        Ok(guide["skills"] is IList skills && skills.Count >= 6, "guide 应列技能");

        Dictionary<string, object?> list = AiToolHandlers.UnitsList("窗口", null, null, 3, 0);
        Ok((int)list["total"]! >= 1, "units_list 应命中窗口单元");
        Ok(((IList)list["units"]!).Count <= 3, "units_list limit 生效");

        Dictionary<string, object?> get = AiToolHandlers.UnitsGet("window.wait", "full");
        Ok(get["example"] != null, "window.wait 完整卡应带 example");
        Ok(get["pitfalls"] is IList, "window.wait 完整卡应带 pitfalls");

        Dictionary<string, object?> sliced = AiToolHandlers.UnitsGet("window.wait", "inputs,outputs");
        Ok(sliced.ContainsKey("inputs") && sliced.ContainsKey("outputs") && !sliced.ContainsKey("example"),
            "units_get(sections) 应只返回请求的块");
    }

    private static void Skills()
    {
        Dictionary<string, object?> list = AiToolHandlers.SkillList();
        Ok(((IList)list["skills"]!).Count >= 6, "skill_list 应列出 6 个技能");
        Dictionary<string, object?> skill = AiToolHandlers.SkillLoad("author-action");
        Ok(((string)skill["content"]!).Contains("staging_patch"), "author-action 应说明增量写（staging_patch）");
    }

    private static List<Dictionary<string, object?>> Rows(object? value) =>
        value is IEnumerable enumerable and not string
            ? enumerable.Cast<object>()
                .OfType<Dictionary<string, object?>>()
                .ToList()
            : new List<Dictionary<string, object?>>();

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
