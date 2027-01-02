using System.Collections;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using LTools.Config;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Ai;
using LTools.Core.Link;
using LTools.Core.Share;
using LTools.Core.Storage;
using LTools.Features;
using LTools.Features.Floating;
using LTools.Features.Panel;
using ModelContextProtocol.Protocol;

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

    [STAThread]
    private static async Task<int> Main()
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        // 采纳走 DraftPromoter → AiUi.Run（真实 MCP 回调线程投递到 UI Dispatcher）；控制台冒烟也准备一个 Application。
        if (Application.Current == null)
            _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };

        // 试运行 / 探针要真跑：冒烟在自己的数据根里临时打开开关，结束恢复原文件。
        string? settingsBackup = EnableRealRun();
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
            ConfigSmoke();
            AdoptSmoke();
            ToolSurface(id);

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

            // 应用目录：至少能返回形状（首次可能触发后台扫描）；包应用的 target 必须是规范启动目标。
            Dictionary<string, object?> apps = AiToolHandlers.AppsSearch("notepad", 5);
            Ok(apps["apps"] is IList, "apps_search 应返回 apps 列表");
            if (apps["apps"] is System.Collections.IEnumerable appRows)
            {
                foreach (object? item in appRows)
                {
                    if (item is not Dictionary<string, object?> row) continue;
                    if ((string?)row.GetValueOrDefault("kind") != "package") continue;
                    string? target = row.GetValueOrDefault("target") as string;
                    Ok(target != null && target.StartsWith(@"shell:AppsFolder\", StringComparison.Ordinal),
                        $"apps_search 包应用 target 应为 shell:AppsFolder\\AUMID（实际「{target}」）");
                }
            }
        }
        finally
        {
            try
            {
                // 清理是测试自用：主冒烟草稿已保存过，现在工具层也能删；清理走 DraftStore 避免依赖回执。
                DraftStore.Delete(id);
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

            RestoreSettings(settingsBackup);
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
        }
        catch (AiToolException ex) when (ex.Code == "busy")
        {
            Ok(true, "已有自动化在跑：busy 是预期护栏，跳过真跑断言");
            return;
        }
        catch (AiToolException ex) when (ex.Code == "real_run_disabled")
        {
            Ok(false, "真跑没打开：AiSmoke 会在自己的数据根里临时开启真跑开关，出现 real_run_disabled 就是开关没生效");
            return;
        }
        catch (Exception ex)
        {
            Ok(false, "run 失败：" + ex.Message);
            return;
        }

        // 窗口类动作不会自己结束：超时回执要带 next 与 runId，停它用 run_stop。
        string? longId = null;
        try
        {
            Dictionary<string, object?> created = AiToolHandlers.StagingCreate("冒烟 · 长动作", "run_stop", null,
                text: """
                    [action] name="冒烟长动作"
                    [steps]
                    flow.delay ms=3000
                    """, check: true);
            longId = (string)created["draftId"]!;

            Dictionary<string, object?> started = AiToolHandlers.StagingRun(longId, null, null,
                null, "workingCopy", "smoke-long-" + longId, wait: true, timeoutMs: 300);
            string runId = (string)started["runId"]!;
            Ok(started["finished"] is false && started["timedOut"] is true,
                "wait=true 在 300 毫秒后应回 finished=false");
            Ok(!string.IsNullOrEmpty(runId), "超时回执要带 runId");
            var next = started["next"] as Dictionary<string, object?>;
            Ok((string?)next?["tool"] == "ltools_run_output", "超时回执的 next 指向 run_output");
            string why = next?["why"] as string ?? "";
            Ok(why.Contains("ltools_run_stop", StringComparison.Ordinal), "超时回执说明用 run_stop 停下");
            Ok(why.Contains("LTools.ScriptHost", StringComparison.Ordinal), "超时回执说明不要用外部进程杀脚本宿主");
            Ok((started["note"] as string ?? "").Contains("等待超时", StringComparison.Ordinal),
                "超时回执用 note 说明没等到终态");

            Dictionary<string, object?> stop = AiToolHandlers.RunStop(runId);
            Ok(stop["stopped"] is true, "run_stop 应接到这次运行");
            Ok((string?)stop["state"] == "stopped", $"run_stop 回执状态应为 stopped（实际 {stop["state"]}）");
            string state = "";
            for (int i = 0; i < 100; i++)
            {
                Dictionary<string, object?> output = AiToolHandlers.RunOutput(runId, 0, 10, "overview");
                if (output["finished"] is true) state = (string)output["state"]!;
                if (state.Length > 0) break;
                Thread.Sleep(100);
            }

            Ok(state == "stopped", $"run_stop 后状态应为 stopped（实际 {(state.Length == 0 ? "还在跑" : state)}）");
        }
        catch (Exception ex)
        {
            Ok(false, "长动作 / run_stop 失败：" + ex.Message);
        }
        finally
        {
            if (longId != null)
                try { DraftStore.Delete(longId); } catch { /* 清理失败不影响结论 */ }
        }
    }

    /// <summary>
    /// 工具面：普通客户端只看得见 <c>tools/list</c>。列出来的名字必须就是全部工具名；
    /// 会话里靠它发现不了的探索 / 草稿维护工具逐个调一次，确认实现可用。
    /// </summary>
    private static void ToolSurface(string draftId)
    {
        IReadOnlyList<string> listed = McpServer.ListedToolNames();
        IReadOnlyList<string> all = McpServer.AllToolNames;
        Ok(listed.Count == all.Count, $"tools/list 应列出全部 {all.Count} 个工具（实际 {listed.Count}）");
        foreach (string name in all)
            Ok(listed.Contains(name), $"tools/list 应含 {name}");

        // 截图会改草稿 files/ 与 revision：用一份临时草稿，不碰主冒烟草稿。
        Dictionary<string, object?> temp = AiToolHandlers.StagingCreate("冒烟 · 临时", "tools", null);
        string tempId = (string)temp["draftId"]!;
        try
        {
            Ok(AiToolHandlers.Call("ltools_health", null, AiToolHandlers.Health).Length > 50, "health 可调用");
            Ok(AiToolHandlers.Call("ltools_windows_list", null,
                    () => AiToolHandlers.WindowsList(null, false, 5, null))
                .Contains("\"windows\"", StringComparison.Ordinal), "windows_list 可调用");
            Ok(AiToolHandlers.Call("ltools_process_list", null,
                    () => AiToolHandlers.ProcessList(null, 5, null))
                .Contains("\"processes\"", StringComparison.Ordinal), "process_list 可调用");
            Ok(AiToolHandlers.Call("ltools_uia_tree", null,
                    () => AiToolHandlers.UiaTree(null, null, null, 0, 0, 0))
                .Length > 20, "uia_tree 可调用");
            Ok(AiToolHandlers.Call("ltools_staging_list", null,
                    () => AiToolHandlers.StagingList(null)).Contains(draftId, StringComparison.Ordinal),
                "staging_list 可调用且列出本冒烟的草稿");

            CallToolResult shot = AiToolHandlers.Screenshot(tempId, "screen", null, 0, "smoke-shot.png", 640);
            Ok(shot.IsError is not true && shot.Content is { Count: >= 2 },
                "screenshot 可调用并回图片（草稿 files/）");

            CallToolResult preview = AiToolHandlers.UiPreview(
                """<Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"><TextBlock Text="hi"/></Window>""",
                null);
            Ok(!ReceiptSaysUnknownTool(preview), "ui_preview 可调用（控制台没有 WPF Application 时回 ui_unavailable）");

            string probe = AiToolHandlers.Call("ltools_probe", tempId,
                () => AiToolHandlers.Probe("data",
                    JsonSerializer.SerializeToElement(new Dictionary<string, object?>
                    {
                        ["operation"] = "add", ["a"] = 1, ["b"] = 2,
                    }), null, 0));
            Ok(!probe.Contains("unknown_unit", StringComparison.Ordinal), "probe 可调用");
        }
        finally
        {
            // staging_delete：删掉临时草稿，确认删除入口真的在。
            AiToolHandlers.StagingDelete(tempId);
            Ok(!AiToolHandlers.Call("ltools_staging_list", null, () => AiToolHandlers.StagingList(null))
                .Contains(tempId, StringComparison.Ordinal), "staging_delete 可调用");
        }
    }

    private static bool ReceiptSaysUnknownTool(CallToolResult result) =>
        result.IsError is true && result.Content is { } content && content.OfType<TextContentBlock>()
            .Any(block => block.Text.Contains("未知工具", StringComparison.Ordinal));

    private static void GuideAndUnits()
    {
        Dictionary<string, object?> guide = AiToolHandlers.Guide("网页", true);
        Ok(guide["routes"] is IList routes && routes.Count > 0, "guide 应给路线");
        Ok(guide["ruleIds"] is IList ids && ids.Count == 4 && ids.Cast<string>().Contains("shape"),
            "guide 给 4 个规则 id 且含 shape");
        Ok((string?)guide["shape"] == "script" && guide["shapeWhy"] is string guideWhy &&
           guideWhy.Contains("默认脚本", StringComparison.Ordinal), "guide 给默认脚本形态与理由");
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
            Ok(created["shapeWhy"] is string createWhy && createWhy.Length > 0, "create 回执带 shapeWhy");
        }
        finally
        {
            DraftStore.Delete((string)created["draftId"]!);
        }

        Dictionary<string, object?> list = AiToolHandlers.Units("窗口", null, null, null, null, 3);
        Ok((int)list["total"]! >= 1, "units 应命中窗口单元");
        Ok(((IList)list["units"]!).Count <= 3, "units limit 生效");

        Dictionary<string, object?> get = AiToolHandlers.Units(null, "clipboard", null, null, null, 30);
        var card = ((IList)get["units"]!).Cast<Dictionary<string, object?>>().First();
        Ok(card["example"] != null, "clipboard 规格卡应带 example");
        Ok(card["pitfalls"] is IList, "规格卡应带 pitfalls");
    }

    /// <summary>P1/P2 配置读写冒烟：临时配置锚点走八域 config_get / config_patch、校验、脱敏、面板级联与冲突，结束恢复现场。</summary>
    private static void ConfigSmoke()
    {
        static JsonElement Ops(string json)
        {
            using JsonDocument document = JsonDocument.Parse(json);
            return document.RootElement.Clone();
        }

        static object? StaticField(Type type, string name) =>
            type.GetField(name, BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null);

        static void SetStaticField(Type type, string name, object? value) =>
            type.GetField(name, BindingFlags.NonPublic | BindingFlags.Static)?.SetValue(null, value);

        string anchor = Path.Combine(Path.GetTempPath(), "ltools-ai-smoke-config",
            Guid.NewGuid().ToString("N")[..8], "LTools.json");
        string oldPath = ConfigStore.ConfigPath;
        TriggersFile savedTriggers = TriggerRegistry.File.Clone();
        HotkeyFile savedHotkeys = HotkeyRegistry.File.Clone();
        List<ActionDto> savedActions = ActionRegistry.All.ToList();
        PanelConfig savedPanel = PanelLibrary.Current;
        int savedPanelRevision = PanelLibrary.Revision;
        object? savedPanelPath = StaticField(typeof(PanelLibrary), "_path");
        FloatingConfig savedFloating = FloatingLibrary.Current;
        object? savedFloatingPath = StaticField(typeof(FloatingLibrary), "_path");
        string aiPath = AiSettings.PathOnDisk;
        byte[]? savedAi = File.Exists(aiPath) ? File.ReadAllBytes(aiPath) : null;
        try
        {
            string root = Path.GetDirectoryName(anchor)!;
            Directory.CreateDirectory(ConfigBundle.ConfigDir(anchor));
            Directory.CreateDirectory(Path.Combine(root, "actions"));
            ConfigBundle.WriteSettings(anchor, new SettingsFile
            {
                Translation = new TranslationFile
                {
                    Endpoint = "https://api.example.com/v1", Model = "gpt", ApiKey = "sk-smoke-secret",
                    Target = "zh-CN", Source = "auto",
                },
                Share = new ShareOptions { Token = "abcdef0123456789" },
            });
            ConfigBundle.WriteUi(anchor, new UiStateFile());
            ConfigBundle.WriteHotkeys(anchor, new HotkeyFile());
            var panelSeed = new PanelFile { Panel = new PanelConfig() };
            panelSeed.Panel.Global.Scenes.Add(new PanelSceneDto
            {
                Id = "g1", Name = "全局", Groups = new() { new() { Id = "gg1", Name = "开始" } },
            });
            panelSeed.Panel.Global.ActiveSceneId = "g1";
            panelSeed.Panel.Context.Scenes.Add(new PanelSceneDto
            {
                Id = "root", Name = "根", Groups = new() { new() { Id = "rg1", Name = "开始" } },
            });
            panelSeed.Panel.Context.Scenes.Add(new PanelSceneDto
            {
                Id = "child", Name = "子", ParentId = "root", Groups = new() { new() { Id = "cg1", Name = "开始" } },
            });
            panelSeed.Panel.Context.ActiveSceneId = "root";
            panelSeed.Panel.Context.Common.Add(new PanelGroupDto { Id = "common1", Name = "常用" });
            ConfigBundle.WritePanel(anchor, panelSeed);
            ConfigBundle.WriteFloating(anchor, new FloatingFile { Floating = new FloatingConfig() });
            ConfigBundle.WriteMacros(anchor, new MacroFile());
            ConfigBundle.WriteTriggers(anchor, new TriggersFile());
            ConfigStore.UsePathOnly(anchor);

            foreach (string domain in new[] { "settings", "ui", "hotkeys", "panel", "floating", "macros", "triggers", "ai" })
            {
                Dictionary<string, object?> view = AiToolHandlers.ConfigGet(domain, null);
                Ok(((string)view["revision"]!).Length == 64, $"config_get({domain}) 应回 64 位 revision");
            }

            Dictionary<string, object?> got = AiToolHandlers.ConfigGet("triggers", null);
            string rev0 = (string)got["revision"]!;

            Dictionary<string, object?> ruleAdded = AiToolHandlers.ConfigPatch("triggers", JsonSerializer.SerializeToElement(
                new[] { new Dictionary<string, object?>
                {
                    ["op"] = "add", ["path"] = "/rules/-", ["value"] = new Dictionary<string, object?>
                    {
                        ["note"] = "冒烟规则", ["kind"] = "timer", ["intervalMs"] = 60000,
                        ["actionRef"] = "ltools.note",
                    },
                } }), rev0, "smoke-config-rule");
            string rev1 = (string)ruleAdded["revision"]!;
            string ruleId = (string)((List<Dictionary<string, object?>>)ruleAdded["assigned"]!)[0]["id"]!;
            Ok(rev1 != rev0 && TriggerRegistry.File.Rules.Any(rule => rule.Id == ruleId),
                "config_patch 新增触发规则应写盘并重载 TriggerRegistry");
            Ok(ConfigBundle.ReadTriggersStrict(anchor).Rules.Any(rule => rule.Id == ruleId),
                "config_patch 新规则应已落盘 triggers.json");

            Dictionary<string, object?> hotkeyAdded = AiToolHandlers.ConfigPatch("hotkeys", JsonSerializer.SerializeToElement(
                new[] { new Dictionary<string, object?>
                {
                    ["op"] = "add", ["path"] = "/groups/-", ["value"] = new Dictionary<string, object?>
                    {
                        ["name"] = "冒烟预设组", ["enabled"] = true,
                        ["bindings"] = new[] { new Dictionary<string, object?>
                        {
                            ["chord"] = "CapsLock + Alt + H", ["actionId"] = "ltools.note",
                        } },
                    },
                } }), null, "smoke-config-hotkey");
            var groups = (List<Dictionary<string, object?>>)hotkeyAdded["assigned"]!;
            Ok(groups.Count == 2, "config_patch 新增预设组与绑定应由服务端各生成一个 id");
            HotkeyGroup addedGroup = HotkeyRegistry.File.Groups.First(group => group.Id == (string)groups[0]["id"]!);
            Ok(addedGroup.Bindings.Single().Chord == "capslock+alt+h",
                "config_patch 热键组合键应 canonical 化落盘并重载 HotkeyRegistry");

            string oldRevisionJson = AiToolHandlers.Call("ltools_config_patch", "triggers",
                () => AiToolHandlers.ConfigPatch("triggers", JsonSerializer.SerializeToElement(
                    new[] { new Dictionary<string, object?> { ["op"] = "replace", ["path"] = "/enabled", ["value"] = true } }),
                    rev0, null));
            using (JsonDocument conflict = JsonDocument.Parse(oldRevisionJson))
                Ok(conflict.RootElement.GetProperty("code").GetString() == "version_conflict",
                    "旧 expectedRevision 应回 version_conflict");

            string reservedJson = AiToolHandlers.Call("ltools_config_patch", "hotkeys",
                () => AiToolHandlers.ConfigPatch("hotkeys", JsonSerializer.SerializeToElement(
                    new[] { new Dictionary<string, object?>
                    {
                        ["op"] = "add", ["path"] = $"/groups/@{addedGroup.Id}/bindings/-",
                        ["value"] = new Dictionary<string, object?> { ["chord"] = "capslock+f2", ["actionId"] = "ltools.note" },
                    } }), null, null));
            using (JsonDocument reserved = JsonDocument.Parse(reservedJson))
                Ok(reserved.RootElement.GetProperty("code").GetString() == "reserved_hotkey"
                   && reserved.RootElement.GetProperty("issues")[0].GetProperty("code").GetString() == "reserved_hotkey",
                    "保留热键冲突应回 reserved_hotkey 且带字段级 issues");

            string invalidJson = AiToolHandlers.Call("ltools_config_patch", "triggers",
                () => AiToolHandlers.ConfigPatch("triggers", JsonSerializer.SerializeToElement(
                    new[] { new Dictionary<string, object?>
                    {
                        ["op"] = "add", ["path"] = "/rules/-",
                        ["value"] = new Dictionary<string, object?>
                        {
                            ["kind"] = "timer", ["actionRef"] = "ltools.note", ["cron"] = "bad cron",
                        },
                    } }), null, null));
            using (JsonDocument invalid = JsonDocument.Parse(invalidJson))
                Ok(invalid.RootElement.GetProperty("code").GetString() == "invalid_config"
                   && invalid.RootElement.GetProperty("issues")[0].GetProperty("code").GetString() == "cron_invalid",
                    "校验失败应回 invalid_config 且按 issues[].path 定位");

            // ===== P2：settings 脱敏 / 掩码写回 / 字段校验零落盘 =====
            string settingsPath = Path.Combine(ConfigBundle.ConfigDir(anchor), "settings.json");
            Dictionary<string, object?> settingsGot = AiToolHandlers.ConfigGet("settings", null);
            string settingsRev = (string)settingsGot["revision"]!;
            string settingsView = AiToolHandlers.RenderReceipt(settingsGot);
            Ok(settingsView.Contains("\"apiKey\":\"***\"", StringComparison.Ordinal)
               && settingsView.Contains("\"token\":\"***\"", StringComparison.Ordinal)
               && !settingsView.Contains("sk-smoke-secret", StringComparison.Ordinal)
               && !settingsView.Contains("abcdef0123456789", StringComparison.Ordinal),
                "settings 域读视图对 apiKey / share.token 脱敏");
            Dictionary<string, object?> settingsPatched = AiToolHandlers.ConfigPatch("settings", Ops("""
                [
                  {"op":"replace","path":"/capsLockModifier","value":false},
                  {"op":"replace","path":"/browser/defaultBrowser","value":"Edge"},
                  {"op":"replace","path":"/translation/apiKey","value":"sk-smoke-new"},
                  {"op":"replace","path":"/share/token","value":"ABCDEF0123456789"},
                  {"op":"replace","path":"/translation/endpoint","value":"https://api.example.com/v1/"}
                ]
                """), settingsRev, "smoke-config-settings");
            settingsRev = (string)settingsPatched["revision"]!;
            SettingsFile settingsDisk = ConfigBundle.ReadSettingsStrict(anchor);
            Ok(settingsDisk.Browser.DefaultBrowser == "edge"
               && settingsDisk.Translation!.ApiKey == "sk-smoke-new"
               && settingsDisk.Share!.Token == "abcdef0123456789"
               && settingsDisk.Translation.Endpoint == "https://api.example.com/v1"
               && settingsDisk.CapsLockModifier == false && AppState.CapsLockModifier == false,
                "settings 域写入归一、真实密钥可写并刷新运行期");
            Ok(!AiToolHandlers.RenderReceipt(AiToolHandlers.ConfigGet("settings", null))
                   .Contains("sk-smoke-new", StringComparison.Ordinal),
                "settings 新密钥仍以掩码读出");
            byte[] settingsBefore = File.ReadAllBytes(settingsPath);
            string maskedJson = AiToolHandlers.Call("ltools_config_patch", "settings",
                () => AiToolHandlers.ConfigPatch("settings", Ops("""
                    [{"op":"replace","path":"/translation/apiKey","value":"***"}]
                    """), settingsRev, null));
            using (JsonDocument masked = JsonDocument.Parse(maskedJson))
                Ok(masked.RootElement.GetProperty("code").GetString() == "secret_masked",
                    "settings 掩码写回应回 secret_masked");
            string settingsBadJson = AiToolHandlers.Call("ltools_config_patch", "settings",
                () => AiToolHandlers.ConfigPatch("settings", Ops("""
                    [{"op":"replace","path":"/share/port","value":80}]
                    """), null, null));
            using (JsonDocument bad = JsonDocument.Parse(settingsBadJson))
                Ok(bad.RootElement.GetProperty("code").GetString() == "invalid_config"
                   && bad.RootElement.GetProperty("issues")[0].GetProperty("path").GetString() == "/share/port",
                    "settings 范围校验回 invalid_config 并定位字段");
            Ok(settingsBefore.AsSpan().SequenceEqual(File.ReadAllBytes(settingsPath))
               && settingsRev == (string)AiToolHandlers.ConfigGet("settings", null)["revision"]!,
                "settings 失败补丁零落盘且 revision 不变");

            // ===== P2：ui 域字段校验 =====
            Dictionary<string, object?> uiGot = AiToolHandlers.ConfigGet("ui", null);
            string uiRev = (string)uiGot["revision"]!;
            AiToolHandlers.ConfigPatch("ui", Ops("""
                [
                  {"op":"replace","path":"/editorDrawerWidth","value":520},
                  {"op":"replace","path":"/editorRunPanelRatio","value":0.4},
                  {"op":"replace","path":"/scriptEditorFontSize","value":14},
                  {"op":"replace","path":"/textWindowFontSize","value":20},
                  {"op":"replace","path":"/pinPageSize","value":50},
                  {"op":"replace","path":"/captureHistoryPageSize","value":10}
                ]
                """), uiRev, "smoke-config-ui");
            UiStateFile uiDisk = ConfigBundle.ReadUiStrict(anchor);
            Ok(uiDisk.EditorDrawerWidth == 520 && uiDisk.ScriptEditorFontSize == 14
               && uiDisk.TextWindowFontSize == 20 && uiDisk.PinPageSize == 50,
                "ui 域写入并归一");
            string uiBadJson = AiToolHandlers.Call("ltools_config_patch", "ui",
                () => AiToolHandlers.ConfigPatch("ui", Ops("""
                    [{"op":"replace","path":"/pinPageSize","value":25}]
                    """), null, null));
            using (JsonDocument uiBad = JsonDocument.Parse(uiBadJson))
                Ok(uiBad.RootElement.GetProperty("code").GetString() == "invalid_config",
                    "ui 域枚举校验回 invalid_config");

            // ===== P2：panel 场景/分组/级联/最后分组 =====
            string panelRev = (string)AiToolHandlers.ConfigGet("panel", null)["revision"]!;
            Dictionary<string, object?> panelAdded = AiToolHandlers.ConfigPatch("panel", Ops("""
                [
                  {"op":"add","path":"/panel/global/scenes/-","value":{"name":"冒烟场景"}},
                  {"op":"add","path":"/panel/context/scenes/-","value":{"name":"冒烟子场景","parentId":"root"}}
                ]
                """), panelRev, "smoke-config-panel");
            panelRev = (string)panelAdded["revision"]!;
            var panelAssigned = (List<Dictionary<string, object?>>)panelAdded["assigned"]!;
            string newSceneId = (string)panelAssigned.First(row => (string?)row["kind"] == "scene"
                && ((string?)row["path"] ?? "").StartsWith("/panel/global/scenes/", StringComparison.Ordinal))["id"]!;
            string newChildId = (string)panelAssigned.First(row => (string?)row["kind"] == "scene"
                && ((string?)row["path"] ?? "").StartsWith("/panel/context/scenes/", StringComparison.Ordinal))["id"]!;
            Ok(panelAssigned.Any(row => (string?)row["kind"] == "group"
                    && (string?)row["parentId"] == newSceneId),
                "panel 新场景补默认分组并带 parentId 进 assigned");
            Ok(PanelLibrary.Current.Global.Scenes.First(scene => scene.Id == newSceneId).Groups.Single().Name == "开始",
                "panel 新场景默认分组「开始」可读取");
            Dictionary<string, object?> panelDeleted = AiToolHandlers.ConfigPatch("panel", Ops("""
                [{"op":"remove","path":"/panel/context/scenes/@root"}]
                """), panelRev, null);
            var cascade = (Dictionary<string, object?>)panelDeleted["cascaded"]!;
            List<string> cascadedScenes = ((IEnumerable)cascade["scenes"]!).Cast<string>().ToList();
            Ok(cascadedScenes.Contains("child") && cascadedScenes.Contains(newChildId),
                "panel 删上下文场景级联子场景并回 cascaded");
            Ok(PanelLibrary.Current.Context.Scenes.All(scene =>
                    scene.Id is not ("root" or "child") && scene.Id != newChildId)
               && PanelLibrary.Current.Context.Common.Count == 1,
                "panel 级联后上下文场景清空且 common 保留");
            byte[] panelBefore = File.ReadAllBytes(Path.Combine(ConfigBundle.ConfigDir(anchor), "panel.json"));
            string lastGroupJson = AiToolHandlers.Call("ltools_config_patch", "panel",
                () => AiToolHandlers.ConfigPatch("panel", Ops("""
                    [{"op":"remove","path":"/panel/context/common/@common1"}]
                    """), null, null));
            using (JsonDocument lastGroup = JsonDocument.Parse(lastGroupJson))
                Ok(lastGroup.RootElement.GetProperty("code").GetString() == "not_allowed"
                   && lastGroup.RootElement.GetProperty("issues")[0].GetProperty("code").GetString() == "last_group",
                    "panel 删最后分组回 not_allowed(last_group)");
            Ok(panelBefore.AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(ConfigBundle.ConfigDir(anchor), "panel.json"))),
                "panel 校验失败零落盘");

            // ===== P2：floating 范围与运行期刷新 =====
            FloatingLibrary.Initialize(anchor);
            string floatRev = (string)AiToolHandlers.ConfigGet("floating", null)["revision"]!;
            AiToolHandlers.ConfigPatch("floating", Ops("""
                [
                  {"op":"replace","path":"/floating/preferences/snapDistance","value":20},
                  {"op":"replace","path":"/floating/preferences/defaultOpacity","value":0.5},
                  {"op":"replace","path":"/floating/preferences/maxItems","value":40},
                  {"op":"replace","path":"/floating/preferences/middleClickClose","value":false}
                ]
                """), floatRev, "smoke-config-floating");
            FloatingFile floatDisk = ConfigBundle.ReadFloatingStrict(anchor);
            Ok(floatDisk.Floating!.Preferences.SnapDistance == 20
               && floatDisk.Floating.Preferences.MaxItems == 40
               && FloatingLibrary.Prefs.SnapDistance == 20 && FloatingLibrary.Prefs.MiddleClickClose == false,
                "floating 域写入并刷新运行期");
            string floatBadJson = AiToolHandlers.Call("ltools_config_patch", "floating",
                () => AiToolHandlers.ConfigPatch("floating", Ops("""
                    [{"op":"replace","path":"/floating/preferences/defaultOpacity","value":2}]
                    """), null, null));
            using (JsonDocument floatBad = JsonDocument.Parse(floatBadJson))
                Ok(floatBad.RootElement.GetProperty("code").GetString() == "invalid_config"
                   && floatBad.RootElement.GetProperty("issues")[0].GetProperty("path").GetString()
                       == "/floating/preferences/defaultOpacity",
                    "floating 范围校验回 invalid_config 并定位字段");

            // ===== P2：macros 范围 / 回落 warning / 保留热键冲突 =====
            string macroRev = (string)AiToolHandlers.ConfigGet("macros", null)["revision"]!;
            Dictionary<string, object?> macroPatched = AiToolHandlers.ConfigPatch("macros", Ops("""
                [
                  {"op":"replace","path":"/macros/countdownMs","value":500},
                  {"op":"replace","path":"/macros/playbackContent","value":"Keyboard"},
                  {"op":"replace","path":"/macros/enabled","value":false}
                ]
                """), macroRev, null);
            macroRev = (string)macroPatched["revision"]!;
            MacroConfig macroDisk = ConfigBundle.ReadMacrosStrict(anchor).Macros!;
            Ok(macroDisk.CountdownMs == 500 && macroDisk.PlaybackContent == "keyboard"
               && MacroSettings.PlaybackCountdownMs == 500 && MacroSettings.Enabled == false,
                "macros 域写入归一并刷新运行期");
            Dictionary<string, object?> emptyHotkey = AiToolHandlers.ConfigPatch("macros", Ops("""
                [{"op":"replace","path":"/macros/recordHotkey","value":""}]
                """), macroRev, null);
            string macroEmptyRev = (string)emptyHotkey["revision"]!;
            Ok(emptyHotkey.TryGetValue("warnings", out object? hotkeyWarnings)
               && ((List<Dictionary<string, object?>>)hotkeyWarnings!).Any(row =>
                   (string?)row["code"] == "hotkey_defaulted")
               && ConfigBundle.ReadMacrosStrict(anchor).Macros!.RecordHotkey == MacroSettings.DefaultRecordHotkey,
                "macros 空热键回落默认并回 hotkey_defaulted warning");
            string macroPath = Path.Combine(ConfigBundle.ConfigDir(anchor), "macros.json");
            byte[] macroBefore = File.ReadAllBytes(macroPath);
            string macroConflictJson = AiToolHandlers.Call("ltools_config_patch", "macros",
                () => AiToolHandlers.ConfigPatch("macros", Ops("""
                    [{"op":"replace","path":"/macros/recordHotkey","value":"CapsLock + Alt + H"}]
                    """), null, null));
            using (JsonDocument macroConflict = JsonDocument.Parse(macroConflictJson))
                Ok(macroConflict.RootElement.GetProperty("code").GetString() == "reserved_hotkey"
                   && macroConflict.RootElement.GetProperty("issues")[0].GetProperty("code").GetString() == "reserved_hotkey",
                    "macros 热键与启用绑定冲突回 reserved_hotkey");
            string macroBadJson = AiToolHandlers.Call("ltools_config_patch", "macros",
                () => AiToolHandlers.ConfigPatch("macros", Ops("""
                    [{"op":"replace","path":"/macros/countdownMs","value":10001}]
                    """), null, null));
            using (JsonDocument macroBad = JsonDocument.Parse(macroBadJson))
                Ok(macroBad.RootElement.GetProperty("code").GetString() == "invalid_config"
                   && macroBad.RootElement.GetProperty("issues")[0].GetProperty("code").GetString() == "invalid_value",
                    "macros 范围校验回 invalid_config");
            Ok(macroBefore.AsSpan().SequenceEqual(File.ReadAllBytes(macroPath))
               && macroEmptyRev == (string)AiToolHandlers.ConfigGet("macros", null)["revision"]!,
                "macros 失败补丁零落盘且 revision 不变");

            // ===== P2：ai 域只读 / 掩码 / port 校验 / 禁用 warning =====
            Directory.CreateDirectory(Path.GetDirectoryName(aiPath)!);
            var aiSeed = new AiSettings
            {
                Enabled = true, Port = 18766, AllowRealRun = true, Token = AiSettings.NewToken(),
            };
            aiSeed.Save();
            byte[] aiSeededBytes = File.ReadAllBytes(aiPath);
            Dictionary<string, object?> aiGot = AiToolHandlers.ConfigGet("ai", null);
            string aiRev = (string)aiGot["revision"]!;
            string aiView = AiToolHandlers.RenderReceipt(aiGot);
            Ok(aiView.Contains("\"token\":\"***\"", StringComparison.Ordinal)
               && !aiView.Contains(aiSeed.Token, StringComparison.Ordinal)
               && aiView.Contains("\"allowRealRun\":true", StringComparison.Ordinal),
                "ai 域 token 读出掩码且允许只读预览开关");
            string aiReadonlyJson = AiToolHandlers.Call("ltools_config_patch", "ai",
                () => AiToolHandlers.ConfigPatch("ai", Ops("""
                    [{"op":"replace","path":"/allowRealRun","value":false}]
                    """), null, null));
            using (JsonDocument aiReadonly = JsonDocument.Parse(aiReadonlyJson))
                Ok(aiReadonly.RootElement.GetProperty("code").GetString() == "invalid_config"
                   && aiReadonly.RootElement.GetProperty("issues")[0].GetProperty("code").GetString() == "readonly_field",
                    "ai 域 allowRealRun 只读");
            string aiMaskedJson = AiToolHandlers.Call("ltools_config_patch", "ai",
                () => AiToolHandlers.ConfigPatch("ai", Ops("""
                    [{"op":"replace","path":"/token","value":"***"}]
                    """), null, null));
            using (JsonDocument aiMasked = JsonDocument.Parse(aiMaskedJson))
                Ok(aiMasked.RootElement.GetProperty("code").GetString() == "secret_masked",
                    "ai 域 token 掩码写回回 secret_masked");
            string aiPortJson = AiToolHandlers.Call("ltools_config_patch", "ai",
                () => AiToolHandlers.ConfigPatch("ai", Ops("""
                    [{"op":"replace","path":"/port","value":80}]
                    """), null, null));
            using (JsonDocument aiPort = JsonDocument.Parse(aiPortJson))
                Ok(aiPort.RootElement.GetProperty("code").GetString() == "invalid_config"
                   && aiPort.RootElement.GetProperty("issues")[0].GetProperty("path").GetString() == "/port",
                    "ai 域 port 范围校验回 invalid_config 并定位 /port");
            Ok(aiSeededBytes.AsSpan().SequenceEqual(File.ReadAllBytes(aiPath))
               && aiRev == (string)AiToolHandlers.ConfigGet("ai", null)["revision"]!,
                "ai 失败补丁零落盘且 revision 不变");
            Dictionary<string, object?> aiPatched = AiToolHandlers.ConfigPatch("ai", Ops("""
                [
                  {"op":"replace","path":"/enabled","value":false},
                  {"op":"replace","path":"/port","value":18770}
                ]
                """), aiRev, "smoke-config-ai");
            Ok(aiPatched.TryGetValue("warnings", out object? aiWarnings)
               && ((List<Dictionary<string, object?>>)aiWarnings!).Any(row =>
                   (string?)row["code"] == "service_disabled" && (string?)row["path"] == "/enabled"),
                "ai 禁用服务先回执并带 service_disabled warning");
            AiSettings aiDisk = AiSettings.LoadStrict();
            Ok(aiDisk.Enabled == false && aiDisk.Port == 18770 && aiDisk.AllowRealRun && aiDisk.Token == aiSeed.Token,
                "ai enabled / port 写入且只读字段保留");
            Ok(McpHost.LastRestart.Wait(TimeSpan.FromSeconds(5)), "ai 写后后台重启读完禁用配置");
        }
        catch (Exception ex)
        {
            Ok(false, "config 冒烟失败：" + ex.Message);
        }
        finally
        {
            ConfigStore.UsePathOnly(oldPath);
            TriggerRegistry.Load(savedTriggers);
            HotkeyRegistry.Load(savedHotkeys);
            ActionLibrary.ReplaceAll(savedActions);
            AppState.ApplySettings(new SettingsFile());
            AppState.ApplySuperPanel(new SuperPanelConfig());
            MacroSettings.Load(new AppConfig());
            ActionLibrary.ReplaceAll(savedActions);
            SetStaticField(typeof(PanelLibrary), "<Current>k__BackingField", savedPanel);
            SetStaticField(typeof(PanelLibrary), "<Revision>k__BackingField", savedPanelRevision);
            SetStaticField(typeof(PanelLibrary), "_path", savedPanelPath);
            SetStaticField(typeof(FloatingLibrary), "<Current>k__BackingField", savedFloating);
            SetStaticField(typeof(FloatingLibrary), "_path", savedFloatingPath);
            try { McpHost.LastRestart.Wait(TimeSpan.FromSeconds(5)); } catch { /* 等后台读盘收尾 */ }
            try
            {
                if (savedAi != null) File.WriteAllBytes(aiPath, savedAi);
                else if (File.Exists(aiPath)) File.Delete(aiPath);
            }
            catch { /* 恢复 ai 文件失败由主流程报告 */ }
            try { Directory.Delete(Path.GetDirectoryName(anchor)!, recursive: true); } catch { /* 清理失败不影响结论 */ }
        }
    }

    /// <summary>
    /// P3 采纳 / 删除冒烟：临时锚点 + 临时暂存区 / 子动作目录，走 staging_create / save / adopt（new 新建 + 落位、
    /// 复用幂等、编辑后另存、replace 与素材替换、来源已改）、子动作 new / replace + callers、pending / 校验失败 /
    /// 未保存守卫、非法分组零副作用、删任意草稿与被引用拒删。结束恢复现场。
    /// </summary>
    private static void AdoptSmoke()
    {
        static object? StaticField(Type type, string name) =>
            type.GetField(name, BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null);

        static void SetStaticField(Type type, string name, object? value) =>
            type.GetField(name, BindingFlags.NonPublic | BindingFlags.Static)?.SetValue(null, value);

        static void Expect(string code, Action action, string what)
        {
            try
            {
                action();
                Ok(false, what + $"（应失败 {code}，实际没抛错）");
            }
            catch (AiToolException ex)
            {
                Ok(ex.Code == code, what + $"（{ex.Code}）");
            }
            catch (Exception ex)
            {
                Ok(false, what + $"（异常类型不对：{ex.GetType().Name}：{ex.Message}）");
            }
        }

        static ActionProgram SubProgram(string id, string text)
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

        static ActionProgram CallerProgram(string id, string subActionId, string name)
        {
            var program = new ActionProgram { Id = id, Name = name };
            program.Steps.Add(Step.Of("sub.run").WithText("subAction", subActionId));
            return program;
        }

        string anchor = Path.Combine(Path.GetTempPath(), "ltools-ai-smoke-adopt",
            Guid.NewGuid().ToString("N")[..8], "LTools.json");
        string root = Path.GetDirectoryName(anchor)!;
        const string groupId = "adopt-g1";
        string oldPath = ConfigStore.ConfigPath;
        string oldAnchor = ActionStore.Anchor;
        List<ActionDto> savedActions = ActionRegistry.All.ToList();
        PanelConfig savedPanel = PanelLibrary.Current;
        int savedPanelRevision = PanelLibrary.Revision;
        object? savedPanelPath = StaticField(typeof(PanelLibrary), "_path");
        using IDisposable staging = DraftStore.UseDirectoryForTests(Path.Combine(root, "staging"));
        using IDisposable subactions = SubActionStore.UseDirectoryForTests(Path.Combine(root, "subactions"));
        try
        {
            ActionLibrary.ReplaceAll(Array.Empty<ActionDto>());
            Directory.CreateDirectory(ConfigBundle.ConfigDir(anchor));
            Directory.CreateDirectory(Path.Combine(root, "actions"));
            ConfigBundle.WriteSettings(anchor, new SettingsFile());
            ConfigBundle.WriteUi(anchor, new UiStateFile());
            ConfigBundle.WriteHotkeys(anchor, new HotkeyFile());
            var panelSeed = new PanelFile { Panel = new PanelConfig() };
            panelSeed.Panel.Global.Scenes.Add(new PanelSceneDto
            {
                Id = "g1", Name = "默认", Groups = new() { new() { Id = groupId, Name = "开始" } },
            });
            panelSeed.Panel.Global.ActiveSceneId = "g1";
            panelSeed.Panel.Context.Common.Add(new PanelGroupDto { Id = "common1", Name = "常用" });
            ConfigBundle.WritePanel(anchor, panelSeed);
            ConfigBundle.WriteFloating(anchor, new FloatingFile());
            ConfigBundle.WriteMacros(anchor, new MacroFile());
            ConfigBundle.WriteTriggers(anchor, new TriggersFile());
            ConfigStore.UsePathOnly(anchor);
            ActionStore.Anchor = anchor;
            PanelLibrary.Initialize(anchor);

            int CountActions() => Directory.Exists(Path.Combine(root, "actions"))
                ? Directory.GetDirectories(Path.Combine(root, "actions")).Length
                : 0;
            void Save(string draftId) =>
                AiToolHandlers.StagingSave(draftId, DraftStore.Read(draftId).Revision!);

            // ===== 动作：未保存 → 保存 → new + 落位 =====
            const string actionText = """
                [action] name="冒烟采纳动作"
                [steps]
                ui.toast text="v1"
                """;
            Dictionary<string, object?> created = AiToolHandlers.StagingCreate("冒烟采纳动作", "adopt smoke", null,
                text: actionText);
            string id = (string)created["draftId"]!;
            Expect("draft_not_saved", () => AiToolHandlers.StagingAdopt(id), "未保存草稿不能采纳");
            DraftStore.WriteFile(id, "note.txt", Encoding.UTF8.GetBytes("v1"));
            Save(id);

            Dictionary<string, object?> first = AiToolHandlers.StagingAdopt(id, "new", null, groupId);
            string actionId = (string)first["actionId"]!;
            var placed = (Dictionary<string, object?>)first["placed"]!;
            Ok((string?)first["kind"] == "action" && first["created"] is true && !first.ContainsKey("reused") &&
               !first.ContainsKey("replaced") && (int)first["files"]! == 1,
                "adopt(new) 新建动作并回 created + files=1，未发生标志不写");
            Ok((string?)placed["groupId"] == groupId && (string?)placed["groupName"] == "开始" &&
               (string?)placed["area"] == "global" && (string?)placed["sceneId"] == "g1" &&
               (string?)placed["sceneName"] == "默认" && (int)placed["index"]! == 0,
                "adopt(new, groupId) 落位回执带分组 / 场景 / 下标");
            Ok(ActionRegistry.FindById(actionId)?.Name == "冒烟采纳动作"
               && File.ReadAllText(Path.Combine(ActionStore.FilesDir(anchor, actionId), "note.txt")) == "v1"
               && DraftStore.Find(id)?.PromotedActionId == actionId
               && PanelLibrary.FindGroup(groupId)!.Actions.SequenceEqual(new[] { actionId }),
                "adopt(new) 正式动作 / 素材 / PromotedActionId / 分组磁贴一致");
            Ok(CountActions() == 1, "adopt(new) 只新建 1 个正式动作");

            // 再次 new：内容未变复用同一动作，不重复建、不重复插磁贴。
            Dictionary<string, object?> second = AiToolHandlers.StagingAdopt(id, "new", null, groupId);
            Ok(second["reused"] is true && !second.ContainsKey("created") && !second.ContainsKey("replaced") &&
               (string?)second["actionId"] == actionId && !second.ContainsKey("files"),
                "同内容再次 adopt(new) 复用同一动作（reused=true，不报 files）");
            Ok(CountActions() == 1 && PanelLibrary.FindGroup(groupId)!.Actions.Count == 1,
                "复用不新建动作、同分组不重复加磁贴");

            // requestId 幂等：回放同一回执。
            Dictionary<string, object?> replay1 = AiToolHandlers.StagingAdopt(id, "new", null, null, "adopt-r1");
            Dictionary<string, object?> replay2 = AiToolHandlers.StagingAdopt(id, "new", null, null, "adopt-r1");
            Ok((string?)replay2["requestId"] == "adopt-r1" &&
               AiToolHandlers.RenderReceipt(replay1) == AiToolHandlers.RenderReceipt(replay2),
                "同 requestId 回放同一采纳回执");

            // 编辑后再保存：用 new 另存为第二个动作。
            const string editedText = """
                [action] name="冒烟采纳改名"
                [steps]
                ui.toast text="v2"
                """;
            AiToolHandlers.StagingWrite(id, editedText, DraftStore.Read(id).Revision!);
            Save(id);
            Dictionary<string, object?> third = AiToolHandlers.StagingAdopt(id, "new");
            string secondActionId = (string)third["actionId"]!;
            Ok(third["created"] is true && secondActionId != actionId && CountActions() == 2 &&
               DraftStore.Find(id)?.PromotedActionId == secondActionId,
                "已采纳但内容已变 → new 另存为新动作且 PromotedActionId 指向最新");

            // replace：来源复制 → 改内容与素材 → 覆盖同一动作，Id 不变、素材整目录替换。
            Dictionary<string, object?> copy = AiToolHandlers.StagingCreate("冒烟覆盖动作", null, actionId);
            string copyId = (string)copy["draftId"]!;
            AiToolHandlers.StagingWrite(copyId, """
                [action] name="冒烟覆盖后"
                [steps]
                ui.toast text="replaced"
                """, DraftStore.Read(copyId).Revision!);
            DraftStore.WriteFile(copyId, "note.txt", Encoding.UTF8.GetBytes("v2"));
            Save(copyId);
            Dictionary<string, object?> replaced = AiToolHandlers.StagingAdopt(copyId, "replace");
            Ok(replaced["replaced"] is true && !replaced.ContainsKey("created") &&
               !replaced.ContainsKey("reused") &&
               (string?)replaced["actionId"] == actionId,
                "adopt(replace) 覆盖来源并保留 actionId");
            Ok(ActionRegistry.FindById(actionId)?.Name == "冒烟覆盖后" &&
               File.ReadAllText(Path.Combine(ActionStore.FilesDir(anchor, actionId), "note.txt")) == "v2",
                "adopt(replace) 更新动作内容并整目录替换素材");

            // 来源被改 → source_changed，不改正式动作。
            Dictionary<string, object?> copy2 = AiToolHandlers.StagingCreate("冒烟来源冲突", null, actionId);
            string copy2Id = (string)copy2["draftId"]!;
            AiToolHandlers.StagingWrite(copy2Id, """
                [action] name="不该覆盖"
                [steps]
                ui.toast text="never"
                """, DraftStore.Read(copy2Id).Revision!);
            Save(copy2Id);
            ActionDto source = ActionRegistry.FindById(actionId)!.Clone();
            source.Program!.Description = "复制后被改";
            ConfigStore.UpdateAction(source);
            ConfigStore.Save();
            Expect("source_changed", () => AiToolHandlers.StagingAdopt(copy2Id, "replace"),
                "来源已改 → adopt(replace) 回 source_changed");
            Ok(ActionRegistry.FindById(actionId)?.Name == "冒烟覆盖后", "source_changed 不改正式动作");

            // 无来源 replace → source_changed。
            Dictionary<string, object?> fresh = AiToolHandlers.StagingCreate("无来源动作", null, null,
                text: actionText);
            string freshId = (string)fresh["draftId"]!;
            Save(freshId);
            Expect("source_changed", () => AiToolHandlers.StagingAdopt(freshId, "replace"),
                "无来源草稿 replace 回 source_changed");

            // 非法分组预检：not_found 且零副作用（不建动作、不改 panel.json）。
            int actionsBeforeBadGroup = CountActions();
            byte[] panelBefore = File.ReadAllBytes(Path.Combine(ConfigBundle.ConfigDir(anchor), "panel.json"));
            Expect("not_found", () => AiToolHandlers.StagingAdopt(freshId, "new", null, "no-such-group"),
                "非法分组回 not_found");
            Ok(CountActions() == actionsBeforeBadGroup && DraftStore.Find(freshId)?.PromotedActionId == null &&
               panelBefore.AsSpan().SequenceEqual(
                   File.ReadAllBytes(Path.Combine(ConfigBundle.ConfigDir(anchor), "panel.json"))),
                "非法分组零副作用：不建动作、不记采纳、panel.json 字节不变");

            // 校验失败（模拟已保存修订号对应的那一版内容坏）→ adopt_blocked + issues[]。
            DraftMeta bad = DraftStore.Create("冒烟坏草稿", null, null, origin: "mcp");
            AiToolHandlers.StagingWrite(bad.Id,
                "[action] name=\"冒烟坏草稿\"\n[steps]\nno.such.unit x=1\n", null);
            string metaPath = DraftStore.MetaPath(bad.Id);
            JsonNode metaNode = JsonNode.Parse(File.ReadAllText(metaPath, Encoding.UTF8))!;
            metaNode["savedRevision"] = DraftStore.ComputeRevision(bad.Id);
            File.WriteAllText(metaPath, metaNode.ToJsonString(), new UTF8Encoding(false));
            try
            {
                AiToolHandlers.StagingAdopt(bad.Id);
                Ok(false, "校验失败草稿应回 adopt_blocked");
            }
            catch (AiToolException ex)
            {
                Ok(ex.Code == "adopt_blocked" && ex.Extra != null &&
                   ex.Extra.TryGetValue("issues", out object? issueObj) &&
                   issueObj is List<Dictionary<string, object?>> { Count: > 0 } rows &&
                   rows[0].ContainsKey("path") && rows[0].ContainsKey("message"),
                    "校验失败 → adopt_blocked + issues[] 带 path / message");
            }

            // ===== 子动作：未保存 → save → new；groupId 拒绝 =====
            DraftMeta subDraft = DraftStore.CreateSubAction("冒烟子动作");
            DraftStore.WriteProgram(subDraft.Id, SubProgram(subDraft.Id, "hi"));
            Expect("draft_not_saved", () => AiToolHandlers.StagingAdopt(subDraft.Id), "子动作未保存不能采纳");
            Save(subDraft.Id);
            Expect("invalid_inputs", () => AiToolHandlers.StagingAdopt(subDraft.Id, "new", null, groupId),
                "子动作带 groupId 回 invalid_inputs");
            Dictionary<string, object?> subCreated = AiToolHandlers.StagingAdopt(subDraft.Id, "new");
            string subActionId = (string)subCreated["subActionId"]!;
            Ok((string?)subCreated["kind"] == "subaction" && subCreated["created"] is true &&
               !subCreated.ContainsKey("files") && subActionId == subDraft.Id &&
               SubActionStore.Exists(subActionId) &&
               DraftStore.Find(subDraft.Id)?.PromotedSubActionId == subActionId,
                "子动作 adopt(new) 新建正式子动作（沿用预留 Id，回 created）");

            // 动作调用未采纳的子动作草稿 → pending_subaction_adopt；先采纳子动作后动作可采纳。
            DraftMeta pendingSub = DraftStore.CreateSubAction("冒烟未采纳子动作");
            DraftStore.WriteProgram(pendingSub.Id, SubProgram(pendingSub.Id, "pending"));
            Save(pendingSub.Id);
            DraftMeta callerDraft = DraftStore.Create("冒烟调用草稿");
            DraftStore.WriteProgram(callerDraft.Id, CallerProgram(callerDraft.Id, pendingSub.Id, "冒烟调用草稿"));
            Save(callerDraft.Id);
            Expect("pending_subaction_adopt", () => AiToolHandlers.StagingAdopt(callerDraft.Id),
                "引用未采纳子动作草稿 → pending_subaction_adopt");
            AiToolHandlers.StagingAdopt(pendingSub.Id, "new");
            Dictionary<string, object?> callerAdopted = AiToolHandlers.StagingAdopt(callerDraft.Id, "new");
            string callerActionId = (string)callerAdopted["actionId"]!;
            Ok(ActionRegistry.FindById(callerActionId) != null, "子动作采纳后调用动作可采纳");

            // 子动作 replace + callers / callerCount。
            DraftMeta replaceSub = DraftStore.CreateSubAction("冒烟覆盖子动作",
                copyFromSubActionId: pendingSub.Id);
            DraftStore.WriteProgram(replaceSub.Id, SubProgram(pendingSub.Id, "replaced"));
            Save(replaceSub.Id);
            Dictionary<string, object?> subReplaced = AiToolHandlers.StagingAdopt(replaceSub.Id, "replace");
            Ok(subReplaced["replaced"] is true && !subReplaced.ContainsKey("created") &&
               (string?)subReplaced["subActionId"] == pendingSub.Id &&
               (int)subReplaced["callerCount"]! >= 1 &&
               subReplaced["callers"] is List<Dictionary<string, object?>> { Count: >= 1 } callers &&
               callers[0].ContainsKey("kind") && callers[0].ContainsKey("owner") &&
               callers[0].ContainsKey("where") &&
               SubActionStore.Load(pendingSub.Id)?.Name == "replaced",
                "子动作 adopt(replace) 保留 Id + 回 callers[] / callerCount");

            DraftMeta freshSub = DraftStore.CreateSubAction("无来源子动作");
            DraftStore.WriteProgram(freshSub.Id, SubProgram(freshSub.Id, "fresh"));
            Save(freshSub.Id);
            Expect("source_changed", () => AiToolHandlers.StagingAdopt(freshSub.Id, "replace"),
                "子动作无来源 replace → source_changed");

            DraftMeta conflictSub = DraftStore.CreateSubAction("冒烟冲突子动作",
                copyFromSubActionId: pendingSub.Id);
            DraftStore.WriteProgram(conflictSub.Id, SubProgram(pendingSub.Id, "conflict"));
            Save(conflictSub.Id);
            SubActionDef currentSub = SubActionStore.Load(pendingSub.Id)!.Clone();
            currentSub.Description = "别处改过";
            SubActionStore.Save(currentSub);
            Expect("source_changed", () => AiToolHandlers.StagingAdopt(conflictSub.Id, "replace"),
                "子动作来源已改 → source_changed");

            // ===== staging_delete：任意草稿 + CAS + 引用守卫 =====
            DraftMeta userDraft = DraftStore.Create("冒烟用户草稿", origin: "user");
            Expect("version_conflict",
                () => AiToolHandlers.StagingDelete(userDraft.Id, "deadbeefdeadbeefdeadbeefdeadbeef"),
                "staging_delete 旧 revision 回 version_conflict");
            Ok(AiToolHandlers.StagingDelete(userDraft.Id)["deleted"] is true &&
               !Directory.Exists(DraftStore.DirectoryOf(userDraft.Id)),
                "staging_delete 可删用户草稿");
            Ok(AiToolHandlers.StagingDelete(id)["deleted"] is true &&
               ActionRegistry.FindById(actionId) != null && ActionRegistry.FindById(secondActionId) != null,
                "staging_delete 可删已采纳 Agent 草稿且正式动作不受影响");

            DraftMeta referencedSub = DraftStore.CreateSubAction("冒烟被引用子动作");
            DraftStore.WriteProgram(referencedSub.Id, SubProgram(referencedSub.Id, "ref"));
            Save(referencedSub.Id);
            DraftMeta referrer = DraftStore.Create("冒烟引用方草稿");
            DraftStore.WriteProgram(referrer.Id, CallerProgram(referrer.Id, referencedSub.Id, "冒烟引用方草稿"));
            Save(referrer.Id);
            try
            {
                AiToolHandlers.StagingDelete(referencedSub.Id);
                Ok(false, "被引用子动作草稿应拒删");
            }
            catch (AiToolException ex)
            {
                Ok(ex.Code == "referenced_draft" && ex.Extra != null &&
                   ex.Extra.TryGetValue("referencing", out object? refObj) &&
                   refObj is List<Dictionary<string, object?>> { Count: 1 } rows &&
                   (string?)rows[0]["draftId"] == referrer.Id &&
                   (string?)rows[0]["title"] == "冒烟引用方草稿",
                    "被引用子动作草稿拒删回 referenced_draft + referencing[]");
            }
            Ok(AiToolHandlers.StagingDelete(referrer.Id)["deleted"] is true &&
               AiToolHandlers.StagingDelete(referencedSub.Id)["deleted"] is true,
                "先删引用方后可删被引用子动作草稿");

            string delOnce = AiToolHandlers.RenderReceipt(
                AiToolHandlers.StagingDelete(freshSub.Id, null, "smoke-del-r1"));
            string delAgain = AiToolHandlers.RenderReceipt(
                AiToolHandlers.StagingDelete(freshSub.Id, null, "smoke-del-r1"));
            Ok(delOnce == delAgain, "staging_delete 同 requestId 回放同一回执");

            FormalActionSmoke();
        }
        catch (Exception ex)
        {
            Ok(false, "adopt 冒烟失败：" + ex.Message);
        }
        finally
        {
            ConfigStore.UsePathOnly(oldPath);
            ActionStore.Anchor = oldAnchor;
            ActionLibrary.ReplaceAll(savedActions);
            SetStaticField(typeof(PanelLibrary), "<Current>k__BackingField", savedPanel);
            SetStaticField(typeof(PanelLibrary), "<Revision>k__BackingField", savedPanelRevision);
            SetStaticField(typeof(PanelLibrary), "_path", savedPanelPath);
            try { Directory.Delete(root, recursive: true); } catch { /* 清理失败不影响结论 */ }
        }
    }

    /// <summary>
    /// 正式动作执行 / 运行查询 / 停止 / 运行历史 / 审计查询（在 AdoptSmoke 的临时动作库锚点里跑）。
    /// </summary>
    private static void FormalActionSmoke()
    {
        string historyPath = RunHistory.FilePath;
        string? historyBackup = File.Exists(historyPath) ? File.ReadAllText(historyPath) : null;
        var draftIds = new List<string>();

        string CreateAction(string title, string text, out string actionId)
        {
            Dictionary<string, object?> created = AiToolHandlers.StagingCreate(title, "formal run smoke", null, text: text);
            string draftId = (string)created["draftId"]!;
            draftIds.Add(draftId);
            AiToolHandlers.StagingSave(draftId, DraftStore.Read(draftId).Revision!);
            Dictionary<string, object?> adopted = AiToolHandlers.StagingAdopt(draftId, "new");
            actionId = (string)adopted["actionId"]!;
            return draftId;
        }

        static void ExpectCode(string code, Action action, string what)
        {
            try
            {
                action();
                Ok(false, what + $"（应失败 {code}，实际没抛错）");
            }
            catch (AiToolException ex)
            {
                Ok(ex.Code == code, what + $"（{ex.Code}）");
            }
            catch (Exception ex)
            {
                Ok(false, what + $"（异常类型不对：{ex.GetType().Name}：{ex.Message}）");
            }
        }

        try
        {
            CreateAction("冒烟执行正式动作", """
                [action] name="冒烟执行正式动作"
                [variables]
                var input: text = "默认" @direction=input
                var output: text = "" @direction=output
                [steps]
                flow.set name="output" value=${input}
                """, out string actionId);

            string requestId = "smoke-formal-" + Guid.NewGuid().ToString("N")[..8];
            Dictionary<string, object?> run = AiToolHandlers.ActionsRun(actionId,
                JsonSerializer.SerializeToElement(new Dictionary<string, object?> { ["input"] = "hello" }),
                wait: true, timeoutMs: 5000, requestId: requestId);
            string runId = (string)run["runId"]!;
            Ok((string?)run["state"] == "ok" && run["finished"] is true,
                $"actions_run 正式动作应跑成功（state={(run.TryGetValue("state", out object? s) ? s : "?")} " +
                $"error={(run.TryGetValue("error", out object? e) ? e : "-")}）");
            Ok((string?)run["actionId"] == actionId && run["outputs"] is Dictionary<string, Value> outputs
               && outputs.TryGetValue("output", out Value? outputValue) && outputValue.AsText() == "hello",
                "actions_run 传入 input 并返回声明的 output 变量");

            Dictionary<string, object?> replay = AiToolHandlers.ActionsRun(actionId,
                JsonSerializer.SerializeToElement(new Dictionary<string, object?> { ["input"] = "again" }),
                wait: false, timeoutMs: 1000, requestId: requestId);
            Ok((string?)replay["runId"] == runId, "actions_run 同一 requestId 复用 runId");

            ExpectCode("invalid_inputs",
                () => AiToolHandlers.ActionsRun(actionId,
                    JsonSerializer.SerializeToElement(new Dictionary<string, object?> { ["nope"] = 1 }),
                    wait: true, timeoutMs: 1000),
                "actions_run 未知输入变量应拒");

            Dictionary<string, object?> get = AiToolHandlers.RunGet(runId);
            Ok((string?)get["kind"] == "action" && (string?)get["state"] == "ok"
               && get["outputs"] is Dictionary<string, Value> getOutputs
               && getOutputs.TryGetValue("output", out Value? getOutput) && getOutput.AsText() == "hello",
                "run_get 读正式运行状态与输出");
            Dictionary<string, object?> list = AiToolHandlers.RunsList(20, false, actionId);
            Ok(list["runs"] is List<Dictionary<string, object?>> rows
               && rows.Any(row => (string?)row["runId"] == runId),
                "runs_list 列出正式运行");

            bool historyFound = false;
            for (int i = 0; i < 30 && !historyFound; i++)
            {
                Dictionary<string, object?> hist = AiToolHandlers.RunsHistory(20, 0, null, null, null, runId, true);
                if ((int)hist["total"]! > 0)
                {
                    historyFound = true;
                    Ok(hist["runs"] is List<Dictionary<string, object?>> historyRows
                       && historyRows.Any(row => (string?)row["runId"] == runId
                                                 && (string?)row["action"] == "冒烟执行正式动作"
                                                 && (string?)row["source"] == "mcp"
                                                 && (string?)row["status"] == "ok"),
                        "runs_history 按 runId 查到正式运行记录（来源 mcp）");
                    Ok(hist["summary"] is Dictionary<string, object?> summary
                       && (int)summary["total"]! >= 1 && (int)summary["ok"]! >= 1,
                        "runs_history stats=true 回统计摘要");
                }
                if (!historyFound) Thread.Sleep(100);
            }
            Ok(historyFound, "正式运行结束后写入运行历史");
            ExpectCode("invalid_inputs",
                () => AiToolHandlers.RunsHistory(20, 0, null, "bogus"),
                "runs_history 非法 status 应拒");

            CreateAction("冒烟等待正式动作", """
                [action] name="冒烟等待正式动作"
                [steps]
                flow.delay ms=5000
                """, out string longActionId);
            Dictionary<string, object?> started = AiToolHandlers.ActionsRun(longActionId, null,
                wait: true, timeoutMs: 200);
            string longRunId = (string)started["runId"]!;
            Ok(started["finished"] is false && started["timedOut"] is true
               && started["next"] is Dictionary<string, object?> next
               && (string?)next["tool"] == "ltools_run_get",
                "actions_run wait=true 超时回 finished=false + next=run_get");
            Dictionary<string, object?> stopped = AiToolHandlers.RunStop(longRunId);
            Ok(stopped["stopped"] is true && (string?)stopped["kind"] == "action"
               && (string?)stopped["state"] == "stopped",
                $"run_stop 可停正式运行（state={(stopped.TryGetValue("state", out object? ss) ? ss : "?")}）");

            CreateAction("冒烟常驻动作", """
                [action] name="冒烟常驻动作" resident=true
                [steps]
                flow.delay ms=1
                """, out string residentActionId);
            ExpectCode("resident_action",
                () => AiToolHandlers.ActionsRun(residentActionId, null, wait: false),
                "actions_run 拒绝常驻动作");

            Dictionary<string, object?> fieldCreated = AiToolHandlers.StagingCreate(
                "冒烟允许并发字段", "allowMultipleInstances field smoke", null, text: """
                    [action] name="冒烟允许并发字段" allowMultipleInstances=true
                    [steps]
                    flow.delay ms=1
                    """);
            string fieldDraftId = (string)fieldCreated["draftId"]!;
            draftIds.Add(fieldDraftId);
            Dictionary<string, object?> fieldCheck = AiToolHandlers.StagingCheck(fieldDraftId);
            object? fieldOk = fieldCheck.TryGetValue("ok", out object? okValue) ? okValue : null;
            Ok(fieldCheck["ok"] is true,
                $"staging_check 接受 allowMultipleInstances=true（ok={fieldOk}）");

            CreateAction("冒烟单实例执行", """
                [action] name="冒烟单实例执行"
                [steps]
                flow.delay ms=1200
                """, out string singleActionId);
            Dictionary<string, object?> singleFirst = AiToolHandlers.ActionsRun(singleActionId, null, wait: false);
            string singleRunId = (string)singleFirst["runId"]!;
            try
            {
                AiToolHandlers.ActionsRun(singleActionId, null, wait: false);
                Ok(false, "actions_run 默认单实例同动作第二次应 busy");
            }
            catch (AiToolException ex)
            {
                Ok(ex.Code == "busy"
                   && ex.Message.Contains("单实例", StringComparison.Ordinal)
                   && ex.Message.Contains("允许动作并发多实例", StringComparison.Ordinal),
                    "actions_run 默认单实例 busy 并说明可在动作编辑器勾选（" + ex.Code + "：" + ex.Message + "）");
            }
            AiToolHandlers.RunStop(singleRunId);

            AiToolHandlers.Call("ltools_health", null, AiToolHandlers.Health);
            Dictionary<string, object?> audit = AiToolHandlers.AuditQuery("mcp", 50, 0, "ltools_health", "ok");
            Ok((int)audit["total"]! >= 1 && audit["entries"] is List<Dictionary<string, object?>> auditRows
               && auditRows.Any(row => (string?)row["kind"] == "mcp"
                                       && (string?)row["tool"] == "ltools_health"
                                       && (string?)row["result"] == "ok"),
                "audit_query 查询 MCP 审计并过滤 query / result");
            Dictionary<string, object?> apiAudit = AiToolHandlers.AuditQuery("all", 5);
            Ok((string?)apiAudit["source"] == "all", "audit_query source=all 可调用");
            ExpectCode("invalid_inputs",
                () => AiToolHandlers.AuditQuery("bogus", 5),
                "audit_query 非法 source 应拒");
        }
        catch (Exception ex)
        {
            Ok(false, "正式动作执行冒烟失败：" + ex.Message);
        }
        finally
        {
            foreach (string draftId in draftIds)
                try { DraftStore.Delete(draftId); } catch { /* 临时目录由外层清理 */ }
            try
            {
                if (historyBackup == null) File.Delete(historyPath);
                else File.WriteAllText(historyPath, historyBackup);
            }
            catch { /* 历史恢复失败不影响结论 */ }
        }
    }

    private static void Skills()
    {
        Dictionary<string, object?> skill = AiToolHandlers.Knowledge("skills/author", null, null, false);
        string author = (string)skill["content"]!;
        Ok(author.Contains("staging_edit"), "skills/author 应说明增量写（staging_edit）");
        Ok(author.Contains("## 可直接写的单元"), "skills/author 应有可直接写的单元清单");
        Ok(author.Contains("run_stop") && author.Contains("LTools.ScriptHost"),
            "skills/author 的试跑段应说明 run_stop 与「不要杀脚本宿主」");

        // 工具名单只有 tools/list 一处：旧 tools 页读到就是第二套真相又活了。
        bool toolsGone = false;
        try { AiToolHandlers.Knowledge("tools", null, null, false); }
        catch (AiToolException ex) { toolsGone = ex.Code == "unknown_doc"; }
        Ok(toolsGone, "knowledge(tools) 应报 unknown_doc：工具名单只在 tools/list");
    }

    /// <summary>
    /// 真跑开关是用户在设置页的显式选择；冒烟只在自己的数据根里临时打开，结束把原文件写回去。
    /// </summary>
    private static string? EnableRealRun()
    {
        string path = AiSettings.PathOnDisk;
        string? backup = File.Exists(path) ? File.ReadAllText(path) : null;
        AiSettings settings = AiSettings.Load();
        settings.AllowRealRun = true;
        settings.Save();
        return backup;
    }

    private static void RestoreSettings(string? backup)
    {
        try
        {
            if (backup == null) File.Delete(AiSettings.PathOnDisk);
            else File.WriteAllText(AiSettings.PathOnDisk, backup);
        }
        catch (Exception ex)
        {
            Ok(false, "恢复 ai/mcp.json 失败：" + ex.Message);
        }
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
