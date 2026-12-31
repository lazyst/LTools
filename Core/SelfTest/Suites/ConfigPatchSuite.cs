using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LTools.Config;
using LTools.Core.Ai;
using LTools.Core.Actions;
using LTools.Core.Link;
using LTools.Core.Share;
using LTools.Features;
using LTools.Features.Floating;
using LTools.Features.Panel;

namespace LTools.Core.SelfTest;

/// <summary>
/// MCP 配置读写：补丁引擎 / 版本事务 / 八个配置域的校验、归一、刷新与只读边界。
/// 只用临时配置锚点，结束恢复全局路径与运行期快照。
/// </summary>
internal static class ConfigPatchSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("config", "补丁引擎：路径转义 / @id / 字符串数组 / 事务与 Id 生成", EnginePathsAndIds));
        cases.Add(new("config", "版本、幂等与错误回执：expectedRevision / requestId / issues[]", VersionsIdempotencyAndReceipt));
        cases.Add(new("config", "触发域：完整 CRUD / 排序 / 三种触发方式 / 写后重载", TriggersCrudAndReload));
        cases.Add(new("config", "触发域：字段级校验 / 只读字段 / 同条件 warning / 失败零落盘", TriggersValidation));
        cases.Add(new("config", "热键域：绑定与预设组 CRUD / 跨组移动 / 写后重载", HotkeysCrudAndReload));
        cases.Add(new("config", "热键域：保留热键硬冲突 / 普通冲突与单键 warning / 内置组保护 / 校验失败零落盘", HotkeysValidation));
        cases.Add(new("config", "严格读：坏文件返回 config_invalid 且不改写原文件", StrictReadKeepsBrokenFile));
        cases.Add(new("config", "面板域：场景 / 分组 / 磁贴 CRUD、默认组 assigned、级联与至少一组", PanelCrudAndCascade));
        cases.Add(new("config", "面板域：父场景约束 / 磁贴引用 / match 与偏好 / superPanel / 零落盘", PanelValidation));
        cases.Add(new("config", "设置域：范围枚举校验 / 脱敏与掩码写回 / 运行期刷新", SettingsFieldsAndSecrets));
        cases.Add(new("config", "界面域：工具布局 / 快捷键布局 / 托盘菜单 / 样式与选区 / 范围", UiFieldsAndTray));
        cases.Add(new("config", "悬浮与宏域：偏好范围 / 热键保留冲突 / 回落 warning / 忙碌与范围", FloatingAndMacros));
        cases.Add(new("config", "AI 域：enabled/port 可写、allowRealRun/token 只读、脱敏与禁用 warning", AiFieldsAndReadonly));
        cases.Add(new("config", "错误口径：所有错误码 hint/docs/retryable；写失败 / 刷新失败 stateUnknown", ErrorSemantics));
    }

    private static void EnginePathsAndIds()
    {
        JsonNode root = JsonNode.Parse("""
            {"a/b":1,"m~n":{"x":2},"list":["x","y"],
             "rules":[{"id":"old","note":"n"}],"groups":[{"id":"g1","name":"工作"}]}
            """)!;
        var counter = 0;
        string Id(string kind) => kind + "-new-" + (++counter);

        PatchDocumentResult result = ConfigPatch.ApplyDocument(root, ConfigPatch.ParseOps(Ops("""
            [
              {"op":"replace","path":"/a~1b","value":3},
              {"op":"replace","path":"/m~0n/x","value":4},
              {"op":"replace","path":"/list/@y","value":"z"},
              {"op":"add","path":"/rules/-","value":{"note":"新规则"}},
              {"op":"move","from":"/rules/@old","path":"/rules/-"},
              {"op":"move","from":"/groups/@g1","path":"/groups/-"}
            ]
            """)), Id);

        Check.Equal(3, (int)root["a/b"]!, "~1 还原为 / 并替换");
        Check.Equal(4, (int)root["m~n"]!["x"]!, "~0 还原为 ~ 并替换");
        Check.Equal("z", (string?)root["list"]![1], "@id 在字符串数组里按值命中");
        JsonArray rules = (JsonArray)root["rules"]!;
        Check.Equal(2, rules.Count, "add 后 move 保持条数");
        Check.Equal("rule-new-1", (string?)rules[0]!["id"], "新增对象缺少 id 由生成器补齐");
        Check.Equal("old", (string?)rules[1]!["id"], "move 保留原 id");
        Check.Equal(1, result.Assigned.Count, "新增生成一个 id");
        Check.Equal("rule", (string?)result.Assigned[0]["kind"], "assigned 标出类型");
        Check.Equal("rule-new-1", (string?)result.Assigned[0]["id"], "assigned 回显新 id");
        Check.Equal("g1", (string?)root["groups"]![0]!["id"], "组移动保留原对象");

        AiToolException clientId = Check.Throws<AiToolException>(() =>
            ConfigPatch.ApplyDocument(JsonNode.Parse("""{"rules":[]}""")!,
                ConfigPatch.ParseOps(Ops("""[{"op":"add","path":"/rules/-","value":{"id":"bad","note":"x"}}]""")), Id),
            "add 自带非空 id");
        Check.Equal("invalid_config", clientId.Code, "自带 id 走 invalid_config");
        Check.Equal("client_id", clientId.Issues?[0].Code, "字段问题码 client_id");

        AiToolException ambiguous = Check.Throws<AiToolException>(() =>
            ConfigPatch.ApplyDocument(JsonNode.Parse("""{"rules":[{"id":"dup"},{"id":"dup"}]}""")!,
                ConfigPatch.ParseOps(Ops("""[{"op":"replace","path":"/rules/@dup/note","value":"x"}]""")), Id),
            "@id 命中多条");
        Check.Equal("ambiguous_id", ambiguous.Issues?[0].Code, "歧义路径回 ambiguous_id");

        AiToolException missing = Check.Throws<AiToolException>(() =>
            ConfigPatch.ApplyDocument(JsonNode.Parse("""{"rules":[]}""")!,
                ConfigPatch.ParseOps(Ops("""[{"op":"remove","path":"/rules/@nope"}]""")), Id),
            "目标不存在");
        Check.Equal("not_found", missing.Code, "不存在回 not_found");

        AiToolException badShape = Check.Throws<AiToolException>(() => ConfigPatch.ParseOps(
                Ops("""[{"op":"add","path":"no-slash","value":1}]""")),
            "路径必须以 / 开头");
        Check.Equal("invalid_inputs", badShape.Code, "形状错误回 invalid_inputs");
        StringBuilder many = new("[");
        for (int i = 0; i < ConfigPatch.MaxOps + 1; i++)
        {
            if (i > 0) many.Append(',');
            many.Append("""{"op":"remove","path":"/a"}""");
        }
        many.Append(']');
        AiToolException tooMany = Check.Throws<AiToolException>(() => ConfigPatch.ParseOps(Ops(many.ToString())),
            "超过 100 项");
        Check.Equal("invalid_inputs", tooMany.Code, "超过上限回 invalid_inputs");
    }

    private static void VersionsIdempotencyAndReceipt()
    {
        string anchor = SeedConfig("versions");
        RunAnchored(anchor, () =>
        {
            Dictionary<string, object?> initial = AiToolHandlers.ConfigGet("triggers", null);
            string rev0 = (string)initial["revision"]!;
            Check.Equal(64, rev0.Length, "revision 是 64 位 hex");
            Check.True(rev0.All(ch => Uri.IsHexDigit(ch) && !char.IsUpper(ch)), "revision 小写十六进制");

            Dictionary<string, object?> first = AiToolHandlers.ConfigPatch("triggers",
                Ops("""[{"op":"replace","path":"/enabled","value":true}]"""), rev0, "req-1");
            string rev1 = (string)first["revision"]!;
            Check.NotEqual(rev0, rev1, "写后 revision 变化");
            Check.Equal("req-1", (string?)first["requestId"], "回执回显 requestId");

            string conflictJson = AiToolHandlers.Call("ltools_config_patch", "triggers",
                () => AiToolHandlers.ConfigPatch("triggers",
                    Ops("""[{"op":"replace","path":"/enabled","value":false}]"""), rev0, null));
            using (JsonDocument doc = JsonDocument.Parse(conflictJson))
            {
                JsonElement root = doc.RootElement;
                Check.Equal("version_conflict", root.GetProperty("code").GetString(), "旧 revision 报 version_conflict");
                Check.False(root.TryGetProperty("error", out _), "错误回执无 error 别名");
                Check.True(root.GetProperty("hint").GetString()!.Length > 0, "错误回执带 hint");
                Check.True(root.GetProperty("docs").GetArrayLength() > 0, "错误回执带 docs");
                Check.True(root.GetProperty("docs").EnumerateArray().Any(item => item.GetString() == "skills/config"),
                    "配置错误 docs 包含 skills/config");
                Check.False(root.GetProperty("stateUnknown").GetBoolean(), "校验冲突不标 stateUnknown");
            }
            Check.Equal(rev1, AiToolHandlers.ConfigGet("triggers", null)["revision"] as string, "冲突未落盘");

            Dictionary<string, object?> replay = AiToolHandlers.ConfigPatch("triggers",
                Ops("""[{"op":"replace","path":"/enabled","value":false}]"""), null, "req-1");
            Check.Equal(rev1, (string?)replay["revision"], "同 requestId 回放上次成功回执");
            Check.True((bool)TriggerRegistry.File.Enabled, "requestId 回放不重复执行新 ops");

            // 不带 expectedRevision：对最新快照应用，别处刚改的不相关字段保留。
            TriggerStore.Modify(anchor, file =>
            {
                file.Rules.Add(new TriggerRule
                {
                    Id = "external", Note = "外部添加", Kind = TriggerKind.timer,
                    IntervalMs = 60000, ActionRef = "ltools.panel",
                });
            });
            Dictionary<string, object?> keep = AiToolHandlers.ConfigPatch("triggers",
                Ops("""[{"op":"replace","path":"/enabled","value":false}]"""), null, null);
            Check.True(keep.ContainsKey("revision"), "无 expectedRevision 也可写");
            TriggerRule? external = TriggerRegistry.File.Rules.FirstOrDefault(rule => rule.Id == "external");
            Check.True(external != null, "不带 expectedRevision 不覆盖并发新增的规则");
            Check.False((bool)TriggerRegistry.File.Enabled, "目标字段已更新");

            string errorJson = AiToolHandlers.Call("ltools_config_patch", "triggers",
                () => AiToolHandlers.ConfigPatch("triggers",
                    Ops("""[{"op":"replace","path":"/rules/@missing/note","value":"x"}]"""), null, null));
            using (JsonDocument doc = JsonDocument.Parse(errorJson))
            {
                JsonElement root = doc.RootElement;
                Check.Equal("not_found", root.GetProperty("code").GetString(), "不存在的路径回 not_found");
                Check.Equal("/rules/@missing/note", root.GetProperty("path").GetString(), "not_found 带失败路径");
            }

            string badShape = AiToolHandlers.Call("ltools_config_patch", "triggers",
                () => AiToolHandlers.ConfigPatch("triggers", Ops("""[]"""), null, null));
            using (JsonDocument doc = JsonDocument.Parse(badShape))
                Check.Equal("invalid_inputs", doc.RootElement.GetProperty("code").GetString(), "空 ops 回 invalid_inputs");
        });
    }

    private static void TriggersCrudAndReload()
    {
        string anchor = SeedConfig("triggers-crud", triggers: file =>
        {
            file.Enabled = false;
            file.Rules.Add(new TriggerRule
            {
                Id = "r1", Note = "原始", Kind = TriggerKind.timer, IntervalMs = 60000,
                ActionRef = "ltools.panel",
            });
        });
        RunAnchored(anchor, () =>
        {
            Dictionary<string, object?> got = AiToolHandlers.ConfigGet("triggers", null);
            Check.Equal("triggers", (string?)got["domain"], "config_get 回显域");
            string rev0 = (string)got["revision"]!;
            string viewJson = AiToolHandlers.RenderReceipt(got);
            Check.Contains(viewJson, "\"revision\":\"" + rev0 + "\"", "config_get 带 revision");
            Check.Contains(viewJson, "\"rules\":[", "config_get 带规则数组");
            Check.NotContains(viewJson, "canStartResident", "视图不输出计算属性");
            string rulePath = AiToolHandlers.RenderReceipt(AiToolHandlers.ConfigGet("triggers", "/rules/@r1/note"));
            Check.Contains(rulePath, "\"value\":\"原始\"", "config_get 可按 @id 取子树");

            Dictionary<string, object?> patched = AiToolHandlers.ConfigPatch("triggers", Ops("""
                [
                  {"op":"replace","path":"/enabled","value":true},
                  {"op":"replace","path":"/rules/@r1/note","value":" 改说明 "},
                  {"op":"add","path":"/rules/-","value":{
                    "note":"事件规则","kind":"event","eventType":"window.foreground",
                    "params":{"process":"notepad.exe"},"actionRef":"ltools.note",
                    "actionParam":" 参数 ","skipFurther":true,
                    "scope":{"processes":[],"titles":[],"classes":[]}
                  }},
                  {"op":"add","path":"/rules/-","value":{
                    "note":"启动规则","kind":"startup","delaySeconds":3,
                    "onlyOnAutoStart":true,"actionRef":"ltools.panel","delayMs":5
                  }}
                ]
                """), null, null);
            string rev1 = (string)patched["revision"]!;
            Check.NotEqual(rev0, rev1, "批量补丁后 revision 变化");
            Check.Equal(4, ((List<Dictionary<string, object?>>)patched["applied"]!).Count, "回执列出 4 项");
            var assigned = (List<Dictionary<string, object?>>)patched["assigned"]!;
            Check.Equal(2, assigned.Count, "新增两条规则生成两个 id");
            string eventId = (string)assigned[0]["id"]!;
            string startupId = (string)assigned[1]["id"]!;
            Check.True(eventId.Length > 10 && eventId != startupId, "生成 id 唯一且为 ULID");

            TriggersFile runtime = TriggerRegistry.File;
            Check.True(runtime.Enabled, "写后触发总开关已重载");
            Check.Equal(3, runtime.Rules.Count, "运行期规则表 = 磁盘");
            TriggerRule eventRule = runtime.Rules.First(rule => rule.Id == eventId);
            Check.Equal("window.foreground", eventRule.EventType, "事件类型保留");
            Check.True(eventRule.Scope == null, "空作用范围归一并省略");
            Check.True(eventRule.SkipFurther, "事件规则保留 skipFurther");
            Check.Equal("参数", eventRule.ActionParam, "actionParam 去空白");
            Check.Equal(1, eventRule.Params?.Count, "事件参数保留");

            Dictionary<string, object?> sorted = AiToolHandlers.ConfigPatch("triggers",
                Ops($$"""[{"op":"move","from":"/rules/@{{startupId}}","path":"/rules/0"}]"""), rev1, null);
            rev1 = (string)sorted["revision"]!;
            Check.Equal(startupId, TriggerRegistry.File.Rules[0].Id, "move 排序到首位");
            Check.True(TriggerRegistry.File.Rules[0].LastEditTimeUtc > 0, "移动规则刷新编辑时间");

            Dictionary<string, object?> removed = AiToolHandlers.ConfigPatch("triggers",
                Ops($$"""[{"op":"remove","path":"/rules/@{{eventId}}"}]"""), rev1, null);
            rev1 = (string)removed["revision"]!;
            Check.False(TriggerRegistry.File.Rules.Any(rule => rule.Id == eventId), "remove 删除规则");

            Dictionary<string, object?> replaced = AiToolHandlers.ConfigPatch("triggers",
                Ops("""
                    [{"op":"replace","path":"/rules/@r1","value":{
                      "note":"整条替换","kind":"timer","cron":"0 9 * * *",
                      "actionRef":"ltools.panel","delayMs":1
                    }}]
                    """), rev1, null);
            Check.True(replaced.ContainsKey("revision"), "整条替换成功");
            TriggerRule r1 = TriggerRegistry.File.Rules.First(rule => rule.Id == "r1");
            Check.Equal("整条替换", r1.Note, "replace 保留路径 id 并更新字段");
            Check.Equal("0 9 * * *", r1.Cron, "Cron 字段写入");
            Check.Equal(1, r1.DelayMs, "执行设置写入");
        });
    }

    private static void TriggersValidation()
    {
        string anchor = SeedConfig("triggers-validate", triggers: file =>
        {
            file.Rules.Add(new TriggerRule
            {
                Id = "r1", Note = "原始", Kind = TriggerKind.timer, IntervalMs = 60000,
                ActionRef = "ltools.panel",
            });
        });
        ActionRegistry.Register(new ActionDto
        {
            Id = "test-resident", Name = "常驻测试",
            Program = new ActionProgram { Id = "test-resident", Name = "常驻测试", Resident = true },
        });
        RunAnchored(anchor, () =>
        {
            string filePath = Path.Combine(ConfigBundle.ConfigDir(anchor), "triggers.json");
            byte[] before = File.ReadAllBytes(filePath);
            string rev = (string)AiToolHandlers.ConfigGet("triggers", null)["revision"]!;

            AiToolException Invalid(string opsJson)
            {
                AiToolException ex = Check.Throws<AiToolException>(() =>
                    AiToolHandlers.ConfigPatch("triggers", Ops(opsJson), null, null), "应拒绝无效触发补丁");
                Check.Equal("invalid_config", ex.Code, "字段校验回 invalid_config");
                Check.True(ex.Issues is { Count: > 0 }, "字段校验带 issues");
                Check.True(before.AsSpan().SequenceEqual(File.ReadAllBytes(filePath)), "失败时磁盘字节不变");
                Check.Equal(rev, AiToolHandlers.ConfigGet("triggers", null)["revision"] as string, "失败时 revision 不变");
                return ex;
            }

            AiToolException bad = Invalid("""
                [
                  {"op":"replace","path":"/enabled","value":true},
                  {"op":"add","path":"/rules/-","value":{
                    "note":"坏规则","kind":"timer","actionRef":"ltools.panel","delayMs":-1}}
                ]
                """);
            Check.True(bad.Issues!.Any(issue => issue.Code == "timer_required"), "定时规则必须且只能选一个时间源");
            Check.True(bad.Issues!.Any(issue => issue.Code == "invalid_value" && issue.Path.EndsWith("/delayMs", StringComparison.Ordinal)),
                "负数执行设置报字段错误");
            Check.False(TriggerRegistry.File.Enabled, "批内前一条有效 op 也未落盘");

            Check.True(Invalid("""
                [{"op":"add","path":"/rules/-","value":{
                  "kind":"timer","actionRef":"ltools.panel","intervalMs":60000,"dailyAt":"09:00"}}]
                """).Issues!.Any(issue => issue.Code == "timer_exclusive"), "定时三选一互斥");
            Check.True(Invalid("""
                [{"op":"add","path":"/rules/-","value":{
                  "kind":"timer","actionRef":"ltools.panel","cron":"bad cron"}}]
                """).Issues!.Any(issue => issue.Code == "cron_invalid"), "Cron 非法报 cron_invalid");
            Check.True(Invalid("""
                [{"op":"add","path":"/rules/-","value":{
                  "kind":"timer","actionRef":"ltools.panel","dailyAt":"25:00"}}]
                """).Issues!.Any(issue => issue.Code == "daily_invalid"), "HH:mm 越界报 daily_invalid");
            Check.True(Invalid("""
                [{"op":"add","path":"/rules/-","value":{"kind":"startup","actionRef":"nope"}}]
                """).Issues!.Any(issue => issue.Code == "action_missing" && issue.Path.EndsWith("/actionRef", StringComparison.Ordinal)),
                "动作引用不存在报字段错误");
            Check.True(Invalid("""
                [{"op":"add","path":"/rules/-","value":{
                  "kind":"timer","intervalMs":1000,"actionRef":"test-resident"}}]
                """).Issues!.Any(issue => issue.Code == "resident_kind"), "常驻动作只能 startup");
            Check.True(Invalid("""
                [{"op":"add","path":"/rules/-","value":{
                  "kind":"event","eventType":"file.change","actionRef":"ltools.panel",
                  "params":{"filter":"*.txt"}}}]
                """).Issues!.Any(issue => issue.Code == "path_required"), "file.change 必须给 path");
            Check.True(Invalid("""
                [{"op":"add","path":"/rules/-","value":{
                  "kind":"event","eventType":"window.foreground","actionRef":"ltools.panel",
                  "params":{"bogus":"x"}}}]
                """).Issues!.Any(issue => issue.Code == "param_unknown"), "未知事件参数键报 param_unknown");
            Check.True(Invalid("""
                [{"op":"add","path":"/rules/-","value":{
                  "kind":"event","eventType":"unknown.event","actionRef":"ltools.panel"}}]
                """).Issues!.Any(issue => issue.Code == "event_type_invalid"), "未知事件类型拒绝");
            Check.True(Invalid("""
                [{"op":"add","path":"/rules/-","value":null}]
                """).Issues!.Any(issue => issue.Code == "invalid_value" && issue.Path == "/rules/1"),
                "规则数组项为 null 回字段错误而不是内部异常");
            Check.True(Invalid("""
                [{"op":"replace","path":"/rules/@r1/lastEditTimeUtc","value":1}]
                """).Issues!.Any(issue => issue.Code == "readonly_field"), "lastEditTimeUtc 只读");
            Check.True(Invalid("""
                [{"op":"replace","path":"/schemaVersion","value":99}]
                """).Issues!.Any(issue => issue.Code == "readonly_field"), "schemaVersion 只读");
            Check.True(Invalid("""
                [{"op":"replace","path":"/rules/@r1","value":{
                  "note":"x","kind":"timer","intervalMs":1000,"actionRef":"ltools.panel","lastEditTimeUtc":1}}]
                """).Issues!.Any(issue => issue.Code == "readonly_field"), "整条替换也不能写 lastEditTimeUtc");

            Dictionary<string, object?> duplicate = AiToolHandlers.ConfigPatch("triggers", Ops("""
                [{"op":"add","path":"/rules/-","value":{
                  "note":"同条件","kind":"timer","intervalMs":60000,"actionRef":"ltools.panel"}}]
                """), rev, null);
            var warnings = (List<Dictionary<string, object?>>)duplicate["warnings"]!;
            Check.True(warnings.Any(warning => (string?)warning["code"] == "duplicate_rule"
                                               && (string?)warning["existingRuleId"] == "r1"),
                "同条件重复成功但回 warning 带 existingRuleId");
            Check.Equal(2, TriggerRegistry.File.Rules.Count, "同条件规则允许并存");

            // 事件参数大小写收拢 + 空值清除。
            Dictionary<string, object?> eventPatch = AiToolHandlers.ConfigPatch("triggers", Ops("""
                [{"op":"add","path":"/rules/-","value":{
                  "kind":"event","eventType":"clipboard.change","actionRef":"ltools.note",
                  "params":{"TEXT":"  abc  ","formats":""}}}]
                """), null, null);
            TriggerRule added = TriggerRegistry.File.Rules.Last();
            Check.Equal("clipboard.change", added.EventType, "事件类型规范化");
            Check.True(added.Params != null && added.Params.Count == 1 && added.Params.ContainsKey("text") && added.Params["text"] == "abc",
                "事件参数键收拢并去掉空值");
        });
        ActionRegistry.Remove("test-resident");
    }

    private static void HotkeysCrudAndReload()
    {
        string anchor = SeedConfig("hotkeys-crud", hotkeyTweak: file =>
        {
            file.Groups.Add(new HotkeyGroup
            {
                Id = "g1", Name = "工作", Enabled = true,
                Bindings =
                {
                    new HotkeyBinding { Id = "b1", Enabled = true, Chord = "capslock+h", ActionId = "ltools.panel" },
                },
            });
            file.Groups.Add(new HotkeyGroup
            {
                Id = "builtin", Name = "CapsLock 经典", Enabled = true, BuiltIn = true,
                Bindings =
                {
                    new HotkeyBinding { Id = "bg1", Enabled = true, Chord = "capslock+t", ActionId = "ltools.panel" },
                },
            });
            file.Normalize();
        });
        RunAnchored(anchor, () =>
        {
            Dictionary<string, object?> got = AiToolHandlers.ConfigGet("hotkeys", null);
            string rev = (string)got["revision"]!;
            Check.Contains(AiToolHandlers.RenderReceipt(got), "\"groups\":[", "config_get 回热键组");

            Dictionary<string, object?> addGroup = AiToolHandlers.ConfigPatch("hotkeys", Ops("""
                [{"op":"add","path":"/groups/-","value":{
                  "name":"新组","enabled":true,"scope":"whitelist",
                  "filter":{"processes":[" chrome.exe ",""],"titles":[],"classes":[]}}}]
                """), null, null);
            rev = (string)addGroup["revision"]!;
            string newGroup = (string)((List<Dictionary<string, object?>>)addGroup["assigned"]!)[0]["id"]!;
            HotkeyGroup addedGroup = HotkeyRegistry.File.Groups.First(group => group.Id == newGroup);
            Check.Equal("新组", addedGroup.Name, "新增预设组");
            Check.Equal("chrome.exe", addedGroup.Filter?.Processes.Single(), "组过滤名单归一去空");

            Dictionary<string, object?> addBinding = AiToolHandlers.ConfigPatch("hotkeys", Ops($$"""
                [{"op":"add","path":"/groups/@{{newGroup}}/bindings/-","value":{
                  "chord":"CapsLock + Ctrl + H","actionId":"common.capture","note":"截图"} }]
                """), rev, null);
            rev = (string)addBinding["revision"]!;
            string newBinding = (string)((List<Dictionary<string, object?>>)addBinding["assigned"]!)[0]["id"]!;
            HotkeyBinding binding = HotkeyRegistry.File.Groups.First(group => group.Id == newGroup)
                .Bindings.First(item => item.Id == newBinding);
            Check.Equal("capslock+ctrl+h", binding.Chord, "组合键写盘为 canonical 小写");

            Dictionary<string, object?> edited = AiToolHandlers.ConfigPatch("hotkeys", Ops("""
                [{"op":"replace","path":"/groups/@g1/bindings/@b1/chord","value":"F10"}]
                """), rev, null);
            rev = (string)edited["revision"]!;
            Check.Equal("f10", HotkeyRegistry.File.Groups.First(group => group.Id == "g1")
                .Bindings.First(item => item.Id == "b1").Chord, "改 chord 生效并规范化");

            Dictionary<string, object?> moved = AiToolHandlers.ConfigPatch("hotkeys", Ops($$"""
                [{"op":"move","from":"/groups/@g1/bindings/@b1","path":"/groups/@{{newGroup}}/bindings/-"}]
                """), rev, null);
            rev = (string)moved["revision"]!;
            Check.False(HotkeyRegistry.File.Groups.First(group => group.Id == "g1")
                .Bindings.Any(item => item.Id == "b1"), "原组里已移出");
            HotkeyGroup target = HotkeyRegistry.File.Groups.First(group => group.Id == newGroup);
            Check.True(target.Bindings.Any(item => item.Id == "b1" && item.Chord == "f10"), "跨组 move 保留 id 与字段");

            Dictionary<string, object?> builtInEdit = AiToolHandlers.ConfigPatch("hotkeys", Ops("""
                [
                  {"op":"replace","path":"/groups/@builtin/bindings/@bg1/chord","value":"CapsLock+K"},
                  {"op":"remove","path":"/groups/@builtin/bindings/@bg1"},
                  {"op":"add","path":"/groups/@builtin/bindings/-","value":{
                    "chord":"capslock+j","actionId":"ltools.panel"}}
                ]
                """), null, null);
            Check.True(builtInEdit.ContainsKey("revision"), "内置组内绑定可改可删、也可新增");
            HotkeyGroup builtIn = HotkeyRegistry.File.Groups.First(group => group.Id == "builtin");
            Check.Equal(1, builtIn.Bindings.Count, "内置组删除旧绑定后只剩新增一条");
            Check.Equal("capslock+j", builtIn.Bindings[0].Chord, "内置组新增绑定生效");
            Check.True(HotkeyRegistry.File.Groups.Any(group => group.Id == "builtin"), "内置组仍在");

            Dictionary<string, object?> defaults = AiToolHandlers.ConfigPatch("hotkeys", Ops("""
                [
                  {"op":"replace","path":"/defaultScope","value":"whitelist"},
                  {"op":"replace","path":"/defaultFilter/processes","value":["a.exe",""]}
                ]
                """), null, null);
            Check.Equal("whitelist", HotkeyRegistry.File.DefaultScope.ToString(), "默认生效范围可写");
            Check.Equal("a.exe", HotkeyRegistry.File.DefaultFilter.Processes.Single(), "默认名单归一");
            rev = (string)defaults["revision"]!;

            Dictionary<string, object?> removeGroup = AiToolHandlers.ConfigPatch("hotkeys", Ops("""
                [{"op":"remove","path":"/groups/@g1"}]
                """), null, null);
            Check.False(HotkeyRegistry.File.Groups.Any(group => group.Id == "g1"), "普通预设组可删除");
            Check.True(removeGroup.ContainsKey("revision"), "删除回执带新 revision");
        });
    }

    private static void HotkeysValidation()
    {
        string anchor = SeedConfig("hotkeys-validate", hotkeyTweak: file =>
        {
            file.Groups.Add(new HotkeyGroup
            {
                Id = "g1", Name = "工作", Enabled = true,
                Bindings =
                {
                    new HotkeyBinding { Id = "b1", Enabled = true, Chord = "capslock+h", ActionId = "ltools.panel" },
                },
            });
            file.Groups.Add(new HotkeyGroup
            {
                Id = "builtin", Name = "CapsLock 经典", Enabled = true, BuiltIn = true,
                Bindings =
                {
                    new HotkeyBinding { Id = "bg1", Enabled = true, Chord = "capslock+t", ActionId = "ltools.panel" },
                },
            });
            file.Groups.Add(new HotkeyGroup { Id = "g2", Name = "备用", Enabled = true });
            file.Normalize();
        });
        RunAnchored(anchor, () =>
        {
            string filePath = Path.Combine(ConfigBundle.ConfigDir(anchor), "hotkeys.json");
            byte[] before = File.ReadAllBytes(filePath);
            string rev = (string)AiToolHandlers.ConfigGet("hotkeys", null)["revision"]!;

            AiToolException Fails(string opsJson, string expectedCode)
            {
                AiToolException ex = Check.Throws<AiToolException>(() =>
                    AiToolHandlers.ConfigPatch("hotkeys", Ops(opsJson), null, null), "应拒绝无效热键补丁");
                Check.Equal(expectedCode, ex.Code, "错误码匹配");
                Check.True(ex.Issues is { Count: > 0 }, "带字段级 issues");
                Check.True(before.AsSpan().SequenceEqual(File.ReadAllBytes(filePath)), "失败时磁盘字节不变");
                Check.Equal(rev, AiToolHandlers.ConfigGet("hotkeys", null)["revision"] as string, "失败时 revision 不变");
                return ex;
            }

            AiToolException reserved = Fails("""
                [{"op":"add","path":"/groups/@g1/bindings/-","value":{
                  "chord":"CapsLock+F2","actionId":"ltools.note"}}]
                """, "reserved_hotkey");
            Check.True(reserved.Issues!.Any(issue => issue.Code == "reserved_hotkey"
                                                   && issue.Path.EndsWith("/chord", StringComparison.Ordinal)),
                "保留热键冲突定位到 chord");
            MacroConfig macros = new();
            HotkeyFile currentHotkeys = ConfigBundle.ReadHotkeysStrict(anchor);
            currentHotkeys.Normalize();
            var side = HotkeyRules.ValidateMacroHotkeys(macros, currentHotkeys);
            Check.False(side.Any(issue => issue.Code == "reserved_hotkey"),
                "当前热键与默认保留热键无冲突（F2 没被绑定）");
            macros.RecordHotkey = "capslock+h";
            Check.True(HotkeyRules.ValidateMacroHotkeys(macros, currentHotkeys)
                .Any(issue => issue.Code == "reserved_hotkey"),
                "宏热键侧对称校验也会发现与已启用绑定同键");

            Check.True(Fails("""
                [{"op":"remove","path":"/groups/@builtin"}]
                """, "not_allowed").Issues!.Any(issue => issue.Code == "built_in_group"), "内置组不可删");
            Check.True(Fails("""
                [{"op":"move","from":"/groups/@g1/bindings/@b1","path":"/groups/@builtin/bindings/-"}]
                """, "not_allowed").Issues!.Any(issue => issue.Code == "built_in_target"), "不允许移入内置组");
            Check.True(Fails("""
                [{"op":"add","path":"/groups/@g1/bindings/-","value":{
                  "chord":"ctrl+","actionId":"ltools.note"}}]
                """, "invalid_config").Issues!.Any(issue => issue.Code == "chord_invalid"), "非法组合键字段级报错");
            Check.True(Fails("""
                [{"op":"add","path":"/groups/@g1/bindings/-","value":{
                  "chord":"f8","actionId":"missing-action"}}]
                """, "invalid_config").Issues!.Any(issue => issue.Code == "action_missing"), "引用不存在报 action_missing");
            Check.True(Fails("""
                [{"op":"replace","path":"/seedVersion","value":99}]
                """, "invalid_config").Issues!.Any(issue => issue.Code == "readonly_field"), "seedVersion 只读");
            Check.True(Fails("""
                [{"op":"replace","path":"/captureSeedVersion","value":99}]
                """, "invalid_config").Issues!.Any(issue => issue.Code == "readonly_field"), "captureSeedVersion 只读");
            Check.True(Fails("""
                [{"op":"replace","path":"/groups/@builtin/builtIn","value":false}]
                """, "invalid_config").Issues!.Any(issue => issue.Code == "readonly_field"), "builtIn 不能直接改写");
            Check.True(Fails("""
                [{"op":"replace","path":"/groups/@builtin","value":{
                  "name":"改名","enabled":true,"builtIn":false,"bindings":[]}}]
                """, "invalid_config").Issues!.Any(issue => issue.Code == "readonly_field"), "整组替换不能取消 builtIn 标记");
            Check.True(Fails("""
                [{"op":"add","path":"/groups/-","value":{"id":"client-id","name":"新组"}}]
                """, "invalid_config").Issues!.Any(issue => issue.Code == "client_id"), "新增组不能自带 id");
            Check.True(Fails("""
                [{"op":"add","path":"/groups/-","value":null}]
                """, "invalid_config").Issues!.Any(issue => issue.Code == "invalid_value"),
                "热键组为 null 回字段错误");
            Check.True(Fails("""
                [{"op":"add","path":"/groups/@g1/bindings/-","value":null}]
                """, "invalid_config").Issues!.Any(issue => issue.Code == "invalid_value"),
                "热键绑定为 null 回字段错误");

            Dictionary<string, object?> emptyChord = AiToolHandlers.ConfigPatch("hotkeys", Ops("""
                [{"op":"add","path":"/groups/-","value":{"name":"空键组","bindings":[
                  {"chord":"","actionId":"ltools.panel"}]}}]
                """), null, null);
            Check.True(emptyChord.ContainsKey("revision"), "空 chord 合法写入");
            rev = (string)emptyChord["revision"]!;
            Check.True(HotkeyRegistry.File.Groups.Any(group => group.Name == "空键组"
                && group.Bindings.Single().Chord == ""), "空 chord 保留但不参与匹配");

            Dictionary<string, object?> conflict = AiToolHandlers.ConfigPatch("hotkeys", Ops("""
                [
                  {"op":"add","path":"/groups/@g1/bindings/-","value":{
                    "chord":"capslock+h","actionId":"ltools.note"}},
                  {"op":"add","path":"/groups/@g1/bindings/-","value":{
                    "chord":"f8","actionId":"ltools.note"}}
                ]
                """), rev, null);
            var warnings = (List<Dictionary<string, object?>>)conflict["warnings"]!;
            Check.True(warnings.Any(warning => (string?)warning["code"] == "hotkey_conflict"
                                               && warning["with"] is System.Collections.IList { Count: >= 1 }),
                "普通同键冲突只回 warning 并带 with");
            Check.True(warnings.Any(warning => (string?)warning["code"] == "bare_key"), "单键回 bare_key warning");
            Check.Equal(3, HotkeyRegistry.File.Groups.First(group => group.Id == "g1").Bindings.Count(binding => binding.Enabled && binding.Chord != ""),
                "冲突与单键均不拦截写入");

            Dictionary<string, object?> builtInEdit = AiToolHandlers.ConfigPatch("hotkeys", Ops("""
                [{"op":"replace","path":"/groups/@builtin","value":{
                  "name":"改名内置组","enabled":true,
                  "bindings":[{"id":"bg1","enabled":true,"chord":"capslock+t","actionId":"ltools.panel"}]}}]
                """), null, null);
            HotkeyGroup renamed = HotkeyRegistry.File.Groups.First(group => group.Id == "builtin");
            Check.Equal("改名内置组", renamed.Name, "整组替换可改名");
            Check.True(renamed.BuiltIn, "整组替换省略 builtIn 时保留内置标记");
        });
    }

    private static void StrictReadKeepsBrokenFile()
    {
        string anchor = SeedConfig("strict-read");
        RunAnchored(anchor, () =>
        {
            string path = Path.Combine(ConfigBundle.ConfigDir(anchor), "triggers.json");
            const string broken = "{ not valid json";
            File.WriteAllText(path, broken, new UTF8Encoding(false));
            byte[] before = File.ReadAllBytes(path);

            AiToolException get = Check.Throws<AiToolException>(() => AiToolHandlers.ConfigGet("triggers", null),
                "坏文件 config_get 拒绝");
            Check.Equal("config_invalid", get.Code, "严格读失败回 config_invalid");
            AiToolException patch = Check.Throws<AiToolException>(() => AiToolHandlers.ConfigPatch("triggers",
                    Ops("""[{"op":"replace","path":"/enabled","value":true}]"""), null, null),
                "坏文件 config_patch 拒绝");
            Check.Equal("config_invalid", patch.Code, "坏文件写入回 config_invalid");
            Check.True(before.AsSpan().SequenceEqual(File.ReadAllBytes(path)), "坏文件字节原样保留");
            Check.False(File.Exists(path + ".bad-1"), "严格读不产生 .bad 备份");
        });
    }

    private static void PanelCrudAndCascade()
    {
        string anchor = SeedConfig("panel-crud", panelTweak: file =>
        {
            file.Panel = new PanelConfig();
            file.Panel.Global.Scenes.Add(new PanelSceneDto
            {
                Id = "g1", Name = "全局", Icon = "app",
                Groups = new List<PanelGroupDto> { new() { Id = "gg1", Name = "开始" } },
            });
            file.Panel.Global.ActiveSceneId = "g1";
            file.Panel.Context.Scenes.Add(new PanelSceneDto
            {
                Id = "root", Name = "根", Icon = "app",
                Groups = new List<PanelGroupDto> { new() { Id = "rg1", Name = "开始" } },
            });
            file.Panel.Context.Scenes.Add(new PanelSceneDto
            {
                Id = "child", Name = "子", ParentId = "root",
                Groups = new List<PanelGroupDto> { new() { Id = "cg1", Name = "开始" } },
            });
            file.Panel.Context.ActiveSceneId = "root";
            file.Panel.Context.Common.Add(new PanelGroupDto { Id = "common1", Name = "常用" });
        });
        RunAnchored(anchor, () =>
        {
            Dictionary<string, object?> got = AiToolHandlers.ConfigGet("panel", null);
            string rev = (string)got["revision"]!;
            Check.Equal("panel", (string?)got["domain"], "panel 域可读");

            Dictionary<string, object?> first = AiToolHandlers.ConfigPatch("panel", Ops("""
                [
                  {"op":"add","path":"/panel/global/scenes/-","value":{"name":"新场景"}},
                  {"op":"add","path":"/panel/global/scenes/@g1/groups/-","value":{"name":"第二组"}},
                  {"op":"add","path":"/panel/global/scenes/@g1/groups/@gg1/actions/-","value":"ltools.panel"},
                  {"op":"add","path":"/panel/global/scenes/@g1/groups/@gg1/actions/-","value":"ltools.panel"},
                  {"op":"add","path":"/panel/global/scenes/@g1/groups/@gg1/actions/-","value":"ltools.note"},
                  {"op":"replace","path":"/panel/global/scenes/@g1/name","value":"改名场景"}
                ]
                """), rev, null);
            rev = (string)first["revision"]!;
            var assigned = (List<Dictionary<string, object?>>)first["assigned"]!;
            Dictionary<string, object?> sceneRow = assigned.First(row => (string?)row["kind"] == "scene");
            string newSceneId = (string)sceneRow["id"]!;
            Dictionary<string, object?> newGroupRow = assigned.First(row =>
                (string?)row["kind"] == "group" && (string?)row["parentId"] == "g1");
            string newGroupId = (string)newGroupRow["id"]!;
            Dictionary<string, object?> defaultGroupRow = assigned.First(row =>
                (string?)row["kind"] == "group" && (string?)row["parentId"] == newSceneId);
            string defaultGroupId = (string)defaultGroupRow["id"]!;
            Check.True(assigned.Where(row => (string?)row["kind"] == "group").All(row => row.ContainsKey("parentId")),
                "面板分组 assigned 带 parentId");

            PanelConfig after = PanelLibrary.Current;
            PanelSceneDto created = after.Global.Scenes.First(scene => scene.Id == newSceneId);
            Check.Equal("新场景", created.Name, "新建全局场景写入");
            Check.Equal(1, created.Groups.Count, "新建场景缺 groups 补默认分组");
            Check.Equal("开始", created.Groups[0].Name, "默认分组名为「开始」");
            Check.Equal(defaultGroupId, created.Groups[0].Id, "默认分组 Id 与 assigned 一致");
            Check.Equal("改名场景", after.Global.Scenes.First(scene => scene.Id == "g1").Name, "场景改名");
            PanelGroupDto addedGroup = after.Global.Scenes.First(scene => scene.Id == "g1")
                .Groups.First(group => group.Id == newGroupId);
            Check.Equal("第二组", addedGroup.Name, "新增分组");
            PanelGroupDto gg1 = after.Global.Scenes.First(scene => scene.Id == "g1")
                .Groups.First(group => group.Id == "gg1");
            Check.Equal(2, gg1.Actions.Count, "重复磁贴由 Normalize 去重");
            Check.Equal("ltools.panel", gg1.Actions[0], "磁贴引用保留");
            Check.True(PanelLibrary.FindGroup(defaultGroupId) != null, "默认分组可查找");

            Dictionary<string, object?> second = AiToolHandlers.ConfigPatch("panel", Ops($$"""
                [
                  {"op":"move","from":"/panel/global/scenes/@g1/groups/@gg1/actions/@ltools.note",
                   "path":"/panel/global/scenes/@g1/groups/@{{newGroupId}}/actions/-"},
                  {"op":"add","path":"/panel/context/scenes/-","value":{"name":"新子场景","parentId":"root"} }
                ]
                """), rev, null);
            rev = (string)second["revision"]!;
            var assigned2 = (List<Dictionary<string, object?>>)second["assigned"]!;
            string newChildId = (string)assigned2.First(row => (string?)row["kind"] == "scene")["id"]!;
            string newChildGroupId = (string)assigned2.First(row =>
                (string?)row["kind"] == "group" && (string?)row["parentId"] == newChildId)["id"]!;
            Check.Equal("ltools.note", PanelLibrary.Current.Global.Scenes.First(s => s.Id == "g1")
                .Groups.First(g => g.Id == newGroupId).Actions.Single(), "磁贴跨组移动成功");
            Check.False(PanelLibrary.Current.Global.Scenes.First(s => s.Id == "g1")
                .Groups.First(g => g.Id == "gg1").Actions.Contains("ltools.note"), "原分组已移除磁贴");
            Check.Equal("root", PanelLibrary.Current.Context.Scenes.First(s => s.Id == newChildId).ParentId,
                "父场景指向上下文根场景");

            Dictionary<string, object?> third = AiToolHandlers.ConfigPatch("panel", Ops("""
                [
                  {"op":"replace","path":"/panel/blocked","value":["chrome.exe"," CHROME.exe ",""]},
                  {"op":"replace","path":"/panel/preferences/width","value":100},
                  {"op":"replace","path":"/panel/preferences/height","value":9999},
                  {"op":"replace","path":"/panel/preferences/globalRatio","value":9},
                  {"op":"replace","path":"/panel/preferences/lastPage","value":"Stash"},
                  {"op":"replace","path":"/superPanel/longPressThresholdMs","value":300},
                  {"op":"replace","path":"/superPanel/longPressEnabled","value":false},
                  {"op":"replace","path":"/superPanel/rightDragEnabled","value":true},
                  {"op":"replace","path":"/superPanel/rightDragThresholdPx","value":18},
                  {"op":"replace","path":"/superPanel/middleClickEnabled","value":true}
                ]
                """), rev, null);
            rev = (string)third["revision"]!;
            PanelConfig normalized = PanelLibrary.Current;
            Check.Equal("chrome.exe", normalized.Blocked.Single(), "blocked 去空白去重");
            Check.Equal(560d, normalized.Preferences.Width, "偏好宽度按 Normalize 夹取");
            Check.Equal(2000d, normalized.Preferences.Height, "偏好高度按 Normalize 夹取");
            Check.Equal(0.85, normalized.Preferences.GlobalRatio, "偏好比例按 Normalize 夹取");
            Check.Equal("stash", normalized.Preferences.LastPage, "lastPage 归一");
            SuperPanelConfig diskSuper = ConfigBundle.ReadPanelStrict(anchor).SuperPanel;
            Check.Equal(300, diskSuper.LongPressThresholdMs, "superPanel 阈值写入");
            Check.False(diskSuper.LongPressEnabled, "superPanel 长按右键开关写入");
            Check.True(diskSuper.RightDragEnabled, "superPanel 按住右键移动开关写入");
            Check.Equal(18, diskSuper.RightDragThresholdPx, "superPanel 移动阈值写入");
            Check.True(diskSuper.MiddleClickEnabled, "superPanel 鼠标中键开关写入");

            Dictionary<string, object?> fourth = AiToolHandlers.ConfigPatch("panel", Ops("""
                [{"op":"remove","path":"/panel/context/scenes/@root"}]
                """), rev, null);
            rev = (string)fourth["revision"]!;
            var cascaded = (Dictionary<string, object?>)fourth["cascaded"]!;
            List<string> cascadedScenes = ((System.Collections.IEnumerable)cascaded["scenes"]!).Cast<string>().ToList();
            List<string> cascadedGroups = ((System.Collections.IEnumerable)cascaded["groups"]!).Cast<string>().ToList();
            Check.True(cascadedScenes.Contains("child") && cascadedScenes.Contains(newChildId), "删除上下文场景级联子场景");
            Check.True(cascadedGroups.Contains("cg1") && cascadedGroups.Contains(newChildGroupId), "级联报告连带删除的分组");
            Check.False(PanelLibrary.Current.Context.Scenes.Any(s => s.Id is "root" or "child" || s.Id == newChildId),
                "上下文场景树已清空");
            Check.True(PanelLibrary.Current.Context.ActiveSceneId == null, "失效上下文 activeSceneId 清掉");
            Check.Equal(1, PanelLibrary.Current.Context.Common.Count, "context.common 未被级联删除");

            Dictionary<string, object?> fifth = AiToolHandlers.ConfigPatch("panel", Ops("""
                [{"op":"remove","path":"/panel/global/scenes/@g1"}]
                """), rev, null);
            rev = (string)fifth["revision"]!;
            Check.Equal(newSceneId, PanelLibrary.Current.Global.ActiveSceneId, "删除全局活动场景后 activeSceneId 修到首个");
            Check.Equal(rev, (string)AiToolHandlers.ConfigGet("panel", null)["revision"]!, "回读 revision 一致");
            PanelFile disk = ConfigBundle.ReadPanelStrict(anchor);
            Check.Equal(300, disk.SuperPanel.LongPressThresholdMs, "磁盘 panel.json 保存 SuperPanel");
            Check.Equal(18, disk.SuperPanel.RightDragThresholdPx, "磁盘 panel.json 保存移动阈值");
            Check.Equal("新场景", disk.Panel!.Global.Scenes.Single(s => s.Id == newSceneId).Name, "磁盘 panel.json 保存场景");
        });
    }

    private static void PanelValidation()
    {
        string anchor = SeedConfig("panel-validate", panelTweak: file =>
        {
            file.Panel = new PanelConfig();
            file.Panel.Global.Scenes.Add(new PanelSceneDto
            {
                Id = "g1", Name = "全局",
                Groups = new List<PanelGroupDto> { new() { Id = "gg1", Name = "开始" } },
            });
            file.Panel.Global.ActiveSceneId = "g1";
            file.Panel.Context.Scenes.Add(new PanelSceneDto
            {
                Id = "root", Name = "根",
                Groups = new List<PanelGroupDto> { new() { Id = "rg1", Name = "开始" } },
            });
            file.Panel.Context.Scenes.Add(new PanelSceneDto
            {
                Id = "child", Name = "子", ParentId = "root",
                Groups = new List<PanelGroupDto> { new() { Id = "cg1", Name = "开始" } },
            });
            file.Panel.Context.Common.Add(new PanelGroupDto { Id = "common1", Name = "常用" });
        });
        RunAnchored(anchor, () =>
        {
            string filePath = Path.Combine(ConfigBundle.ConfigDir(anchor), "panel.json");
            byte[] before = File.ReadAllBytes(filePath);
            string rev = (string)AiToolHandlers.ConfigGet("panel", null)["revision"]!;

            AiToolException Fails(string opsJson, string code, string issueCode)
            {
                AiToolException ex = Check.Throws<AiToolException>(() =>
                    AiToolHandlers.ConfigPatch("panel", Ops(opsJson), null, null), "应拒绝无效面板补丁");
                Check.Equal(code, ex.Code, "面板错误码匹配");
                Check.True(ex.Issues is { Count: > 0 }, "面板校验带 issues");
                Check.True(ex.Issues!.Any(issue => issue.Code == issueCode),
                    $"面板 issues 包含 {issueCode}：{string.Join(",", ex.Issues!.Select(i => i.Code))}");
                Check.True(before.AsSpan().SequenceEqual(File.ReadAllBytes(filePath)), "面板失败零落盘");
                Check.Equal(rev, (string)AiToolHandlers.ConfigGet("panel", null)["revision"]!, "面板失败 revision 不变");
                return ex;
            }

            Fails("""[{"op":"remove","path":"/panel/global/scenes/@g1/groups/@gg1"}]""", "not_allowed", "last_group");
            Fails("""[{"op":"remove","path":"/panel/context/common/@common1"}]""", "not_allowed", "last_group");
            Fails("""
                [
                  {"op":"replace","path":"/superPanel/longPressThresholdMs","value":300},
                  {"op":"remove","path":"/panel/global/scenes/@g1/groups/@gg1"}
                ]
                """, "not_allowed", "last_group");
            Fails("""[{"op":"add","path":"/panel/global/scenes/@g1/groups/@gg1/actions/-","value":"missing-action"}]""",
                "invalid_config", "action_missing");
            Fails("""[{"op":"replace","path":"/panel/context/scenes/@child/parentId","value":"child"}]""",
                "invalid_config", "parent_invalid");
            Fails("""[{"op":"replace","path":"/panel/context/scenes/@child/parentId","value":"ghost"}]""",
                "invalid_config", "parent_invalid");
            Fails("""[{"op":"add","path":"/panel/context/scenes/-","value":{"name":"孙","parentId":"child"}}]""",
                "invalid_config", "parent_invalid");
            Fails("""[{"op":"add","path":"/panel/global/scenes/@g1/parentId","value":"root"}]""",
                "invalid_config", "parent_invalid");
            Fails($$"""[{"op":"replace","path":"/panel/global/scenes/@g1/match","value":{"exe":"{{new string('x', 1025)}}" } }]""",
                "invalid_config", "match_invalid");
            Fails("""[{"op":"replace","path":"/superPanel/longPressThresholdMs","value":50}]""",
                "invalid_config", "invalid_value");
            Fails("""[{"op":"replace","path":"/superPanel/rightDragThresholdPx","value":3}]""",
                "invalid_config", "invalid_value");
            Fails("""[{"op":"replace","path":"/superPanel/rightDragThresholdPx","value":25}]""",
                "invalid_config", "invalid_value");
            Fails("""[{"op":"replace","path":"/schemaVersion","value":99}]""", "invalid_config", "readonly_field");
            Fails("""[{"op":"add","path":"/panel/global/scenes/-","value":{"id":"bad","name":"x"}}]""",
                "invalid_config", "client_id");
            Fails("""[{"op":"add","path":"/panel/global/scenes/-","value":null}]""",
                "invalid_config", "invalid_value");
            Fails("""[{"op":"add","path":"/panel/global/scenes/@g1/groups/-","value":null}]""",
                "invalid_config", "invalid_value");

            Check.True(AiToolHandlers.ConfigPatch("panel", Ops("""
                [{"op":"replace","path":"/superPanel/rightDragThresholdPx","value":4}]
                """), null, null).ContainsKey("revision"), "rightDragThresholdPx 下限 4 可写");
            Check.Equal(4, ConfigBundle.ReadPanelStrict(anchor).SuperPanel.RightDragThresholdPx, "写入 4 落盘");
            Check.True(AiToolHandlers.ConfigPatch("panel", Ops("""
                [{"op":"replace","path":"/superPanel/rightDragThresholdPx","value":24}]
                """), null, null).ContainsKey("revision"), "rightDragThresholdPx 上限 24 可写");
            Check.Equal(24, ConfigBundle.ReadPanelStrict(anchor).SuperPanel.RightDragThresholdPx, "写入 24 落盘");
        });
    }

    private static void SettingsFieldsAndSecrets()
    {
        string abs = Path.Combine(Path.GetTempPath(), "ltools-inbox");
        string anchor = SeedConfig("settings-fields", settingsTweak: file =>
        {
            file.Translation = new TranslationFile
            {
                Endpoint = "https://api.example.com/v1", Model = "gpt", ApiKey = "sk-real-secret",
                Target = "zh-CN", Source = "auto", TimeoutMs = 30000,
            };
            file.Share = new ShareOptions { Token = "abcdef0123456789" };
        });
        RunAnchored(anchor, () =>
        {
            Dictionary<string, object?> got = AiToolHandlers.ConfigGet("settings", null);
            string rev = (string)got["revision"]!;
            string viewJson = AiToolHandlers.RenderReceipt(got);
            Check.Contains(viewJson, "\"apiKey\":\"***\"", "设置视图读出 ApiKey 掩码");
            Check.Contains(viewJson, "\"token\":\"***\"", "设置视图读出 Share.Token 掩码");
            Check.NotContains(viewJson, "sk-real-secret", "设置视图不泄露真实密钥");
            Check.NotContains(viewJson, "abcdef0123456789", "设置视图不泄露共享令牌");
            string keyPath = AiToolHandlers.RenderReceipt(AiToolHandlers.ConfigGet("settings", "/translation/apiKey"));
            Check.Contains(keyPath, "\"value\":\"***\"", "按路径取密钥字段也是掩码");

            Dictionary<string, object?> patched = AiToolHandlers.ConfigPatch("settings", Ops($$"""
                [
                  {"op":"replace","path":"/capsLockModifier","value":false},
                  {"op":"replace","path":"/pythonInterpreter","value":"  C:\\py\\python.exe  "},
                  {"op":"replace","path":"/browser/defaultBrowser","value":"Edge"},
                  {"op":"replace","path":"/quickSearch/engine","value":"custom"},
                  {"op":"replace","path":"/quickSearch/urlTemplate","value":"https://example.com/search?q={q}"},
                  {"op":"replace","path":"/record/outputFormat","value":"GIF"},
                  {"op":"replace","path":"/captureHistory/retentionDays","value":30},
                  {"op":"replace","path":"/share/inboxDir","value":{{JsonSerializer.Serialize(abs)}}},
                  {"op":"replace","path":"/share/maxUploadBytes","value":0},
                  {"op":"replace","path":"/share/deviceName","value":" 我的电脑 "},
                  {"op":"replace","path":"/translation/apiKey","value":"sk-new-secret"},
                  {"op":"replace","path":"/share/token","value":"ABCDEF0123456789"},
                  {"op":"replace","path":"/translation/endpoint","value":"https://api.example.com/v1/"},
                  {"op":"replace","path":"/floatingToolbar/opacity","value":80},
                  {"op":"replace","path":"/screenshot/delaySeconds","value":5},
                  {"op":"replace","path":"/textRecognition/modelType","value":"MEDIUM"}
                ]
                """), rev, null);
            rev = (string)patched["revision"]!;
            SettingsFile disk = ConfigBundle.ReadSettingsStrict(anchor);
            Check.Equal("edge", disk.Browser.DefaultBrowser, "浏览器默认归一记录");
            Check.Equal("sk-new-secret", disk.Translation!.ApiKey, "真实密钥可写");
            Check.Equal("abcdef0123456789", disk.Share!.Token, "共享令牌真实值可写并归一为小写");
            Check.Equal("https://api.example.com/v1", disk.Translation.Endpoint, "端点去尾斜杠");
            Check.Equal("gif", disk.Record!.OutputFormat, "录屏输出格式归一为小写");
            Check.Equal(30, disk.CaptureHistory!.RetentionDays, "采集历史保留天数写入");
            Check.Equal(abs, disk.Share.InboxDir, "绝对路径保留");
            Check.Equal(0L, disk.Share.MaxUploadBytes, "单文件上限可写 0 = 不限");
            Check.Equal("我的电脑", disk.Share.DeviceName, "本机临时昵称归一保留");
            Check.Equal("medium", disk.TextRecognition!.ModelType, "OCR 模型档归一");
            Check.Equal(@"C:\py\python.exe", disk.PythonInterpreter, "解释器路径去空白");
            Check.Equal(80, disk.FloatingToolbar!.Opacity, "悬浮工具条不透明度写入");
            Check.False(AppState.CapsLockModifier, "写后 ReloadRuntime 刷 AppState.CapsLockModifier");
            Check.Equal(@"C:\py\python.exe", AppState.PythonInterpreter, "写后刷新解释器缓存");
            Check.Equal(5, AppState.ScreenshotDelaySeconds, "写后刷新延时截图秒数");
            Check.Equal("custom", AppState.QuickSearch.Engine, "写后刷新快速搜索配置");

            string afterJson = AiToolHandlers.RenderReceipt(AiToolHandlers.ConfigGet("settings", null));
            Check.NotContains(afterJson, "sk-new-secret", "新密钥同样以掩码呈现");
            Check.Contains(afterJson, "\"apiKey\":\"***\"", "新密钥脱敏");

            string filePath = Path.Combine(ConfigBundle.ConfigDir(anchor), "settings.json");
            byte[] before = File.ReadAllBytes(filePath);
            AiToolException Masked(string json, string pathEnd)
            {
                AiToolException ex = Check.Throws<AiToolException>(() =>
                    AiToolHandlers.ConfigPatch("settings", Ops(json), null, null), "掩码写回应拒绝");
                Check.Equal("secret_masked", ex.Code, "掩码回写 code=secret_masked");
                Check.True(before.AsSpan().SequenceEqual(File.ReadAllBytes(filePath)), "掩码失败零落盘");
                Check.Equal(rev, (string)AiToolHandlers.ConfigGet("settings", null)["revision"]!, "掩码失败 revision 不变");
                return ex;
            }
            Masked("""[{"op":"replace","path":"/translation/apiKey","value":"***"}]""", "/apiKey");
            Masked($$""" [{"op":"replace","path":"/share/token","value":"{{TokenUtil.Mask("abcdef0123456789")}}"}] """, "/token");
            Masked("""[{"op":"replace","path":"/translation","value":{"apiKey":"***"}}]""", "/apiKey");

            void Fails(string opsJson)
            {
                AiToolException ex = Check.Throws<AiToolException>(() =>
                    AiToolHandlers.ConfigPatch("settings", Ops(opsJson), null, null),
                    "无效设置补丁应拒绝: " + opsJson);
                Check.Equal("invalid_config", ex.Code, "设置字段校验回 invalid_config: " + opsJson);
                Check.True(ex.Issues is { Count: > 0 }, "设置校验带字段 issues");
                Check.True(before.AsSpan().SequenceEqual(File.ReadAllBytes(filePath)), "设置失败零落盘");
                Check.Equal(rev, (string)AiToolHandlers.ConfigGet("settings", null)["revision"]!, "设置失败 revision 不变");
            }
            Fails("""[{"op":"replace","path":"/share/port","value":80}]""");
            Fails("""[{"op":"replace","path":"/share/maxUploadBytes","value":-1}]""");
            Fails("""[{"op":"replace","path":"/share/deviceName","value":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}]""");
            Fails("""[{"op":"replace","path":"/quickSearch/urlTemplate","value":"https://example.com/no-q"}]""");
            Fails("""[{"op":"replace","path":"/record/cameraSize","value":10}]""");
            Fails("""[{"op":"replace","path":"/captureHistory/retentionDays","value":0}]""");
            Fails("""[{"op":"replace","path":"/drawing/automaticSelectionExcludedTools","value":["bogus"]}]""");
            Fails("""[{"op":"replace","path":"/export/autoSaveAfterExecutionActions","value":["bogus"]}]""");
            Fails("""[{"op":"add","path":"/captureShortcuts/screenshot/copy_to_clipboard","value":["ctrl+bogus"]}]""");
            Fails("""[{"op":"replace","path":"/translation/timeoutMs","value":100}]""");
            Fails("""[{"op":"replace","path":"/trayDoubleClick","value":"bogus"}]""");
            Fails("""[{"op":"replace","path":"/schemaVersion","value":99}]""");

            // 整段替换省略密钥字段 = 保留原值；显式 remove 才清空。
            Dictionary<string, object?> omitted = AiToolHandlers.ConfigPatch("settings", Ops("""
                [
                  {"op":"replace","path":"/translation","value":{
                    "endpoint":"https://api.example.com/v1","model":"gpt-2"}},
                  {"op":"replace","path":"/share","value":{"port":18766,"requireToken":true,"maxUploadBytes":68719476736,"deviceName":"客厅电脑"}}
                ]
                """), rev, null);
            rev = (string)omitted["revision"]!;
            SettingsFile kept = ConfigBundle.ReadSettingsStrict(anchor);
            Check.Equal("sk-new-secret", kept.Translation!.ApiKey, "整段替换 translation 省略 apiKey 保留原值");
            Check.Equal("abcdef0123456789", kept.Share!.Token, "整段替换 share 省略 token 保留原值");
            Check.Equal(68719476736L, kept.Share.MaxUploadBytes, "整段替换 share 写 64 GiB");
            Check.Equal("客厅电脑", kept.Share.DeviceName, "整段替换 share 写主机临时昵称");
            Check.Contains(AiToolHandlers.RenderReceipt(AiToolHandlers.ConfigGet("settings", null)),
                "\"apiKey\":\"***\"", "保留后的 apiKey 仍以掩码读出");

            Dictionary<string, object?> cleared = AiToolHandlers.ConfigPatch("settings", Ops("""
                [
                  {"op":"remove","path":"/translation/apiKey"},
                  {"op":"remove","path":"/share/token"}
                ]
                """), rev, null);
            Check.True(cleared.ContainsKey("revision"), "显式删除密钥字段成功");
            SettingsFile empty = ConfigBundle.ReadSettingsStrict(anchor);
            Check.Equal("", empty.Translation!.ApiKey, "显式 remove apiKey 清空");
            Check.Equal("", empty.Share!.Token, "显式 remove token 清空");

            int changedEvents = 0;
            void OnChanged() => changedEvents++;
            ConfigStore.Changed += OnChanged;
            try
            {
                DataHost.RefreshRuntime("settings.json");
            }
            finally
            {
                ConfigStore.Changed -= OnChanged;
            }
            Check.True(changedEvents > 0, "宿主收到配置写入后刷新并通知 ConfigStore.Changed");
        });
    }

    private static void UiFieldsAndTray()
    {
        string anchor = SeedConfig("ui-fields", uiTweak: ui =>
        {
            ui.CaptureToolGroups = new List<string>();
            ui.CaptureToolHidden = new List<string>();
            ui.CaptureActionGroups = new List<string>();
            ui.CaptureActionHidden = new List<string>();
            ui.CaptureLastTool = "shape";
            ui.CaptureStyles = new CaptureStylesFile();
            ui.CaptureSelection = new CaptureSelectionFile();
            ui.TrayMenu = new TrayMenuFile();
        });
        RunAnchored(anchor, () =>
        {
            string rev = (string)AiToolHandlers.ConfigGet("ui", null)["revision"]!;
            Dictionary<string, object?> patched = AiToolHandlers.ConfigPatch("ui", Ops("""
                [
                  {"op":"replace","path":"/editorDrawerWidth","value":520},
                  {"op":"replace","path":"/editorRunPanelRatio","value":0.4},
                  {"op":"replace","path":"/editorAutoSaveOnLeave","value":false},
                  {"op":"replace","path":"/scriptEditorFontSize","value":14},
                  {"op":"replace","path":"/textWindowFontSize","value":20},
                  {"op":"replace","path":"/pinPageSize","value":50},
                  {"op":"replace","path":"/captureHistoryPageSize","value":10},
                  {"op":"replace","path":"/captureToolGroups","value":["Pen,Highlighter"]},
                  {"op":"replace","path":"/captureToolHidden","value":["Eraser"]},
                  {"op":"replace","path":"/captureActionGroups","value":["recognize,table-recognition"]},
                  {"op":"replace","path":"/captureActionHidden","value":["print"]},
                  {"op":"replace","path":"/captureLastTool","value":"pen-highlight"},
                  {"op":"replace","path":"/captureStyles","value":{"syncColors":false,"families":{"pen":{"color":"#ff0000","width":10}}}},
                  {"op":"replace","path":"/captureSelection","value":{"cornerRadius":12,"shadowWidth":8,"borderColor":"#ff0000","borderType":"border","backgroundOpacityPercent":50,"backgroundBlurPercent":20,"layoutCompactionSpacing":6,"aspectPreset":"16:9","smartSelection":"window","regionType":"curve"}},
                  {"op":"replace","path":"/trayMenu","value":{"items":[
                    {"kind":"feature","ref":" ltools.guide "},{"kind":"separator"},
                    {"kind":"command","ref":"screenshot"},{"kind":"feature","ref":"ltools.note"}]}}
                ]
                """), rev, null);
            rev = (string)patched["revision"]!;
            UiStateFile disk = ConfigBundle.ReadUiStrict(anchor);
            Check.Equal(520d, disk.EditorDrawerWidth, "抽屉宽度写入");
            Check.Equal(0.4, disk.EditorRunPanelRatio, "试运行比例写入");
            Check.False(disk.EditorAutoSaveOnLeave, "切走自动保存开关写入");
            Check.Equal(14d, disk.ScriptEditorFontSize, "脚本字号写入");
            Check.Equal(20d, disk.TextWindowFontSize, "文本编辑器正文字号写入");
            Check.Equal(50, disk.PinPageSize, "贴图页大小写入");
            Check.Equal(10, disk.CaptureHistoryPageSize, "采集历史页大小写入");
            Check.Equal("pen-highlight", disk.CaptureLastTool, "上次工具键写入");
            Check.Equal(1, disk.CaptureToolGroups!.Count, "工具布局行写入");
            Check.Equal("Eraser", disk.CaptureToolHidden!.Single(), "工具隐藏键写入");
            Check.Equal("print", disk.CaptureActionHidden!.Single(), "完成动作隐藏键写入");
            Check.Equal("#FF0000", disk.CaptureStyles!.Families["pen"].Color, "样式 JSON 校验并归一");
            Check.Equal(10d, disk.CaptureStyles.Families["pen"].Width!.Value, "样式数值保留");
            Check.Equal(12d, disk.CaptureSelection!.CornerRadius, "选区圆角写入");
            Check.Equal("border", disk.CaptureSelection.BorderType, "选区边框类型写入");
            Check.Equal("16:9", disk.CaptureSelection.AspectPreset, "选区比例预设写入");
            Check.Equal("window", disk.CaptureSelection.SmartSelection, "智能选区写入");
            Check.Equal("curve", disk.CaptureSelection.RegionType, "选区形状写入");
            Check.Equal(4, disk.TrayMenu!.Items.Count, "托盘菜单条目写入");
            Check.Equal("ltools.guide", disk.TrayMenu.Items[0].Ref, "托盘菜单引用去空白");
            Check.Equal("", disk.TrayMenu.Items[1].Ref, "分隔线条目清空引用");

            string filePath = Path.Combine(ConfigBundle.ConfigDir(anchor), "ui.json");
            byte[] before = File.ReadAllBytes(filePath);
            void Fails(string opsJson)
            {
                AiToolException ex = Check.Throws<AiToolException>(() =>
                    AiToolHandlers.ConfigPatch("ui", Ops(opsJson), null, null), "无效界面补丁应拒绝");
                Check.Equal("invalid_config", ex.Code, "界面字段校验回 invalid_config");
                Check.True(ex.Issues is { Count: > 0 }, "界面校验带 issues");
                Check.True(before.AsSpan().SequenceEqual(File.ReadAllBytes(filePath)), "界面失败零落盘");
                Check.Equal(rev, (string)AiToolHandlers.ConfigGet("ui", null)["revision"]!, "界面失败 revision 不变");
            }
            Fails("""[{"op":"replace","path":"/editorDrawerWidth","value":100}]""");
            Fails("""[{"op":"replace","path":"/editorDrawerWidth","value":800}]""");
            Fails("""[{"op":"replace","path":"/editorRunPanelRatio","value":1.5}]""");
            Fails("""[{"op":"replace","path":"/editorAutoSaveOnLeave","value":"yes"}]""");
            Fails("""[{"op":"replace","path":"/scriptEditorFontSize","value":30}]""");
            Fails("""[{"op":"replace","path":"/textWindowFontSize","value":40}]""");
            Fails("""[{"op":"replace","path":"/pinPageSize","value":25}]""");
            Fails("""[{"op":"replace","path":"/captureHistoryPageSize","value":15}]""");
            Fails("""[{"op":"replace","path":"/captureToolGroups","value":["Pen,bogus"]}]""");
            Fails("""[{"op":"replace","path":"/captureToolHidden","value":["bogus"]}]""");
            Fails("""[{"op":"replace","path":"/captureActionGroups","value":["recognize,bogus"]}]""");
            Fails("""[{"op":"replace","path":"/captureActionHidden","value":["bogus"]}]""");
            Fails("""[{"op":"replace","path":"/captureLastTool","value":"bogus"}]""");
            Fails("""[{"op":"replace","path":"/captureStyles","value":{"families":{"bogus":{}}}}]""");
            Fails("""[{"op":"replace","path":"/captureStyles","value":{"families":{"pen":{"color":"#GG0000"}}}}]""");
            Fails("""[{"op":"replace","path":"/captureSelection","value":{"cornerRadius":999}}]""");
            Fails("""[{"op":"replace","path":"/captureSelection","value":{"borderType":"weird"}}]""");
            Fails("""[{"op":"replace","path":"/captureSelection","value":{"aspectPreset":"99:1"}}]""");
            Fails("""[{"op":"replace","path":"/captureSelection","value":{"regionType":"blob"}}]""");
            Fails("""[{"op":"replace","path":"/trayMenu","value":{"items":[{"kind":"feature","ref":"ltools.guide"},{"kind":"separator"},{"kind":"separator"},{"kind":"feature","ref":"ltools.note"}]}}]""");
            Fails("""[{"op":"replace","path":"/trayMenu","value":{"items":[{"kind":"feature","ref":"ltools.guide"},{"kind":"separator"}]}}]""");
            Fails("""[{"op":"replace","path":"/trayMenu","value":{"items":[{"kind":"feature","ref":"ltools.guide"},{"kind":"feature","ref":"ltools.guide"}]}}]""");
            Fails("""[{"op":"replace","path":"/trayMenu","value":{"items":[{"kind":"feature","ref":"ltools.guide"},{"kind":"feature","ref":"ltools.notRealFeature"}]}}]""");
            Fails("""[{"op":"replace","path":"/trayMenu","value":{"items":[{"kind":"bogus","ref":"x"}]}}]""");
            Fails("""[{"op":"replace","path":"/schemaVersion","value":99}]""");
        });
    }

    private static void FloatingAndMacros()
    {
        string anchor = SeedConfig("floating-macros", floatingTweak: file =>
        {
            file.Floating = new FloatingConfig();
        }, hotkeyTweak: file =>
        {
            file.Groups.Add(new HotkeyGroup
            {
                Id = "g1", Name = "工作", Enabled = true,
                Bindings = new List<HotkeyBinding>
                {
                    new() { Id = "b1", Enabled = true, Chord = "capslock+t", ActionId = "ltools.panel" },
                },
            });
        });
        RunAnchored(anchor, () =>
        {
            FloatingLibrary.Initialize(anchor);
            string floatRev = (string)AiToolHandlers.ConfigGet("floating", null)["revision"]!;
            Dictionary<string, object?> floating = AiToolHandlers.ConfigPatch("floating", Ops("""
                [
                  {"op":"replace","path":"/floating/preferences/snapDistance","value":20},
                  {"op":"replace","path":"/floating/preferences/defaultOpacity","value":0.5},
                  {"op":"replace","path":"/floating/preferences/maxItems","value":40},
                  {"op":"replace","path":"/floating/preferences/middleClickClose","value":false},
                  {"op":"replace","path":"/floating/preferences/groupVertical","value":true}
                ]
                """), floatRev, null);
            floatRev = (string)floating["revision"]!;
            FloatingFile diskFloat = ConfigBundle.ReadFloatingStrict(anchor);
            Check.Equal(20d, diskFloat.Floating!.Preferences.SnapDistance, "悬浮吸附距离写入");
            Check.Equal(0.5, diskFloat.Floating.Preferences.DefaultOpacity, "悬浮默认不透明度写入");
            Check.True(diskFloat.Floating.Preferences.GroupVertical, "悬浮分组方向全局记忆写入");
            Check.Equal(20d, FloatingLibrary.Prefs.SnapDistance, "写后刷新悬浮偏好运行期");
            Check.False(FloatingLibrary.Prefs.MiddleClickClose, "写后刷新悬浮开关运行期");
            Check.True(FloatingLibrary.Prefs.GroupVertical, "写后刷新悬浮方向全局记忆运行期");
            Check.Equal(floatRev, (string)AiToolHandlers.ConfigGet("floating", null)["revision"]!, "悬浮回读 revision 一致");

            string floatPath = Path.Combine(ConfigBundle.ConfigDir(anchor), "floating.json");
            byte[] beforeFloat = File.ReadAllBytes(floatPath);
            AiToolException floatBad = Check.Throws<AiToolException>(() =>
                AiToolHandlers.ConfigPatch("floating", Ops("""
                    [{"op":"replace","path":"/floating/preferences/defaultOpacity","value":2}]
                    """), null, null), "悬浮范围校验");
            Check.Equal("invalid_config", floatBad.Code, "悬浮范围错误码");
            Check.True(floatBad.Issues!.Any(issue => issue.Path == "/floating/preferences/defaultOpacity"),
                "悬浮范围定位字段");
            Check.True(beforeFloat.AsSpan().SequenceEqual(File.ReadAllBytes(floatPath)), "悬浮失败零落盘");

            string macroRev = (string)AiToolHandlers.ConfigGet("macros", null)["revision"]!;
            Dictionary<string, object?> macros = AiToolHandlers.ConfigPatch("macros", Ops("""
                [
                  {"op":"replace","path":"/macros/countdownMs","value":500},
                  {"op":"replace","path":"/macros/mouseSampleMs","value":25},
                  {"op":"replace","path":"/macros/mouseSamplePx","value":3},
                  {"op":"replace","path":"/macros/maxEvents","value":50000},
                  {"op":"replace","path":"/macros/defaultSpeed","value":2.0},
                  {"op":"replace","path":"/macros/loops","value":3},
                  {"op":"replace","path":"/macros/playbackContent","value":"Keyboard"},
                  {"op":"replace","path":"/macros/enabled","value":false},
                  {"op":"replace","path":"/macros/keepHotkeysWhileRecording","value":true}
                ]
                """), macroRev, null);
            macroRev = (string)macros["revision"]!;
            MacroConfig diskMacros = ConfigBundle.ReadMacrosStrict(anchor).Macros!;
            Check.Equal(500, diskMacros.CountdownMs, "宏倒计时写入");
            Check.Equal("keyboard", diskMacros.PlaybackContent, "回放内容归一为小写");
            Check.Equal(2.0, diskMacros.DefaultSpeed, "宏默认速度写入");
            Check.Equal(500, MacroSettings.PlaybackCountdownMs, "写后刷新宏倒计时运行期");
            Check.Equal(3, MacroSettings.PlayLoops, "写后刷新宏循环次数");
            Check.False(MacroSettings.Enabled, "写后刷新宏总开关");
            Check.True(!macros.TryGetValue("warnings", out object? macroWarnings)
                      || ((List<Dictionary<string, object?>>)macroWarnings!).Count == 0,
                "合法宏补丁无 warnings");

            Dictionary<string, object?> emptyHotkey = AiToolHandlers.ConfigPatch("macros", Ops("""
                [{"op":"replace","path":"/macros/recordHotkey","value":""}]
                """), macroRev, null);
            macroRev = (string)emptyHotkey["revision"]!;
            var hotkeyWarnings = (List<Dictionary<string, object?>>)emptyHotkey["warnings"]!;
            Check.True(hotkeyWarnings.Any(row => (string?)row["code"] == "hotkey_defaulted"
                                                 && (string?)row["path"] == "/macros/recordHotkey"),
                "空热键回落默认并附 warning");
            Check.Equal(MacroSettings.DefaultRecordHotkey, ConfigBundle.ReadMacrosStrict(anchor).Macros!.RecordHotkey,
                "空热键落盘为默认值");

            Dictionary<string, object?> duplicate = AiToolHandlers.ConfigPatch("macros", Ops("""
                [{"op":"replace","path":"/macros/residentStopHotkey","value":"CapsLock+f2"}]
                """), macroRev, null);
            macroRev = (string)duplicate["revision"]!;
            var duplicateWarnings = (List<Dictionary<string, object?>>)duplicate["warnings"]!;
            Check.True(duplicateWarnings.Any(row => (string?)row["code"] == "duplicate_hotkey"),
                "宏热键互相重复只回 warning");

            string macroPath = Path.Combine(ConfigBundle.ConfigDir(anchor), "macros.json");
            byte[] beforeMacro = File.ReadAllBytes(macroPath);
            AiToolException conflict = Check.Throws<AiToolException>(() =>
                AiToolHandlers.ConfigPatch("macros", Ops("""
                    [{"op":"replace","path":"/macros/recordHotkey","value":"CapsLock+T"}]
                    """), null, null), "宏热键占用已启用绑定应拒绝");
            Check.Equal("reserved_hotkey", conflict.Code, "宏侧保留热键冲突 code=reserved_hotkey");
            Check.True(conflict.Issues!.Any(issue => issue.Code == "reserved_hotkey"
                                                    && issue.Path == "/macros/recordHotkey"),
                "宏侧保留热键冲突定位字段");
            Check.True(beforeMacro.AsSpan().SequenceEqual(File.ReadAllBytes(macroPath)), "保留冲突零落盘");
            Check.Equal(macroRev, (string)AiToolHandlers.ConfigGet("macros", null)["revision"]!, "保留冲突 revision 不变");

            AiToolException grammar = Check.Throws<AiToolException>(() =>
                AiToolHandlers.ConfigPatch("macros", Ops("""
                    [{"op":"replace","path":"/macros/playbackStopHotkey","value":"ctrl+"}]
                    """), null, null), "非法热键串拒绝");
            Check.Equal("invalid_config", grammar.Code, "非法热键串 invalid_config");
            Check.True(grammar.Issues!.Any(issue => issue.Code == "chord_invalid"
                                                   && issue.Path == "/macros/playbackStopHotkey"),
                "非法热键串字段级 chord_invalid");

            void MacroFails(string opsJson, string issueCode)
            {
                AiToolException ex = Check.Throws<AiToolException>(() =>
                    AiToolHandlers.ConfigPatch("macros", Ops(opsJson), null, null), "非法宏字段应拒绝");
                Check.Equal("invalid_config", ex.Code, "宏范围校验回 invalid_config");
                Check.True(ex.Issues!.Any(issue => issue.Code == issueCode), "宏校验 issues 含 " + issueCode);
                Check.True(beforeMacro.AsSpan().SequenceEqual(File.ReadAllBytes(macroPath)), "宏失败零落盘");
            }
            MacroFails("""[{"op":"replace","path":"/macros/countdownMs","value":10001}]""", "invalid_value");
            MacroFails("""[{"op":"replace","path":"/macros/mouseSampleMs","value":101}]""", "invalid_value");
            MacroFails("""[{"op":"replace","path":"/macros/mouseSamplePx","value":21}]""", "invalid_value");
            MacroFails("""[{"op":"replace","path":"/macros/maxEvents","value":999}]""", "invalid_value");
            MacroFails("""[{"op":"replace","path":"/macros/defaultSpeed","value":6}]""", "invalid_value");
            MacroFails("""[{"op":"replace","path":"/macros/loops","value":100}]""", "invalid_value");
            MacroFails("""[{"op":"replace","path":"/macros/playbackContent","value":"keyboard+"}]""", "invalid_value");
            MacroFails("""[{"op":"replace","path":"/macros/hotkeyDefaultsVersion","value":9}]""", "readonly_field");
            MacroFails("""[{"op":"replace","path":"/schemaVersion","value":9}]""", "readonly_field");

            var recordingField = typeof(MacroRecorder).GetField("_recording",
                BindingFlags.NonPublic | BindingFlags.Static)!;
            recordingField.SetValue(null, true);
            try
            {
                AiToolException busy = Check.Throws<AiToolException>(() =>
                    AiToolHandlers.ConfigPatch("macros", Ops("""
                        [{"op":"replace","path":"/macros/countdownMs","value":100}]
                        """), null, null), "录制中写宏配置应忙");
                Check.Equal("busy", busy.Code, "录制中回 busy");
                Check.True(beforeMacro.AsSpan().SequenceEqual(File.ReadAllBytes(macroPath)), "忙碌零落盘");
            }
            finally
            {
                recordingField.SetValue(null, false);
            }
        });
    }

    private static void AiFieldsAndReadonly()
    {
        string aiPath = AiSettings.PathOnDisk;
        byte[]? original = File.Exists(aiPath) ? File.ReadAllBytes(aiPath) : null;
        AiSettings? disk = null;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(aiPath)!);
            var seed = new AiSettings
            {
                Enabled = true, Port = 18766, AllowRealRun = true, Token = AiSettings.NewToken(),
            };
            seed.Save();
            byte[] seededBytes = File.ReadAllBytes(aiPath);

            Dictionary<string, object?> got = AiToolHandlers.ConfigGet("ai", null);
            string rev = (string)got["revision"]!;
            string viewJson = AiToolHandlers.RenderReceipt(got);
            Check.Contains(viewJson, "\"token\":\"***\"", "AI 视图 token 为掩码");
            Check.NotContains(viewJson, seed.Token, "AI 视图不泄露真实 token");
            Check.Contains(viewJson, "\"allowRealRun\":true", "AI 视图可读 allowRealRun");

            AiToolException Fails(string opsJson, string code, string issueCode)
            {
                AiToolException ex = Check.Throws<AiToolException>(() =>
                    AiToolHandlers.ConfigPatch("ai", Ops(opsJson), null, null), "无效 AI 补丁应拒绝");
                Check.Equal(code, ex.Code, "AI 错误码匹配");
                if (issueCode.Length > 0)
                    Check.True(ex.Issues!.Any(issue => issue.Code == issueCode), "AI issues 含 " + issueCode);
                Check.True(seededBytes.AsSpan().SequenceEqual(File.ReadAllBytes(aiPath)), "AI 失败零落盘");
                Check.Equal(rev, (string)AiToolHandlers.ConfigGet("ai", null)["revision"]!, "AI 失败 revision 不变");
                return ex;
            }

            Fails("""[{"op":"replace","path":"/allowRealRun","value":false}]""", "invalid_config", "readonly_field");
            Fails("""[{"op":"replace","path":"/token","value":"***"}]""", "secret_masked", "");
            Fails("""[{"op":"replace","path":"/token","value":"lt_new_token_from_ai"}]""", "invalid_config", "readonly_field");
            AiToolException portBad = Fails("""[{"op":"replace","path":"/port","value":80}]""", "invalid_config", "invalid_value");
            Check.True(portBad.Issues!.Any(issue => issue.Path == "/port"), "AI 端口错误定位 /port");
            Fails("""[{"op":"replace","path":"/encoded","value":1}]""", "not_found", "");

            Dictionary<string, object?> patched = AiToolHandlers.ConfigPatch("ai", Ops("""
                [
                  {"op":"replace","path":"/enabled","value":false},
                  {"op":"replace","path":"/port","value":18770}
                ]
                """), rev, null);
            rev = (string)patched["revision"]!;
            var warnings = (List<Dictionary<string, object?>>)patched["warnings"]!;
            Check.True(warnings.Any(row => (string?)row["code"] == "service_disabled"
                                            && (string?)row["path"] == "/enabled"),
                "禁用服务回 warning 说明连接将断开");
            disk = AiSettings.LoadStrict();
            Check.False(disk.Enabled, "AI enabled 写入 false");
            Check.Equal(18770, disk.Port, "AI port 写入");
            Check.True(disk.AllowRealRun, "AI allowRealRun 未被改动");
            Check.Equal(seed.Token, disk.Token, "AI token 未被改动");
            Check.Equal(rev, (string)AiToolHandlers.ConfigGet("ai", null)["revision"]!, "AI 回读 revision 一致");
            Check.True(McpHost.LastRestart.Wait(TimeSpan.FromSeconds(5)), "后台重启读完禁用配置");
        }
        finally
        {
            try { McpServer.Stop(); } catch { /* 测试收尾 */ }
            if (original != null) File.WriteAllBytes(aiPath, original);
            else if (File.Exists(aiPath)) File.Delete(aiPath);
        }
    }

    private static void ErrorSemantics()
    {
        MethodInfo advice = typeof(AiToolHandlers).GetMethod("Advice", BindingFlags.NonPublic | BindingFlags.Static)!;
        foreach ((string code, bool retryable) in new[]
                 {
                     ("invalid_config", true), ("not_found", true), ("version_conflict", true),
                     ("secret_masked", false), ("reserved_hotkey", false), ("not_allowed", false),
                     ("referenced_draft", false), ("draft_not_saved", false), ("adopt_blocked", true),
                     ("pending_subaction_adopt", false), ("source_changed", false),
                     ("config_invalid", false), ("busy", true), ("internal_error", false),
                 })
        {
            var row = ((string Hint, string[] Docs, bool Retryable))advice.Invoke(null, new object?[] { code })!;
            Check.True(row.Hint.Length > 0, $"{code} 应有 hint");
            Check.True(row.Docs.Length > 0, $"{code} 应有 docs");
            foreach (string doc in row.Docs)
                Check.True(KnowledgePack.KnowledgeRefExists(doc), $"{code} 的 docs 指向存在页：{doc}");
            Check.Equal(retryable, row.Retryable, $"{code} 的 retryable");
        }

        string readError = AiToolHandlers.Call("ltools_config_get", null,
            () => throw new IOException("模拟只读内部错误"));
        using (JsonDocument doc = JsonDocument.Parse(readError))
        {
            JsonElement root = doc.RootElement;
            Check.False(root.GetProperty("ok").GetBoolean(), "错误回执 ok=false");
            Check.Equal("internal_error", root.GetProperty("code").GetString(), "只读内部错误 code");
            Check.False(root.GetProperty("stateUnknown").GetBoolean(), "非写工具不标 stateUnknown");
            Check.True(root.GetProperty("hint").GetString()!.Length > 0, "错误回执带 hint");
            Check.True(root.GetProperty("docs").GetArrayLength() > 0, "错误回执带 docs");
        }

        string anchor = SeedConfig("error-semantics");
        RunAnchored(anchor, () =>
        {
            string settingsPath = Path.Combine(ConfigBundle.ConfigDir(anchor), "settings.json");
            byte[] before = File.ReadAllBytes(settingsPath);
            string rev = (string)AiToolHandlers.ConfigGet("settings", null)["revision"]!;
            Func<string, string, bool>? savedRemote = ConfigBundle.RemoteWriter;
            Action<string>? savedListener = ConfigBundle.LocalWriteListener;
            try
            {
                ConfigBundle.RemoteWriter = (_, _) => throw new IOException("模拟写盘失败");
                ConfigBundle.LocalWriteListener = null;
                string writeError = AiToolHandlers.Call("ltools_config_patch", "settings",
                    () => AiToolHandlers.ConfigPatch("settings",
                        Ops("""[{"op":"replace","path":"/capsLockModifier","value":false}]"""), rev, null));
                using (JsonDocument doc = JsonDocument.Parse(writeError))
                {
                    JsonElement root = doc.RootElement;
                    Check.False(root.GetProperty("ok").GetBoolean(), "写失败 ok=false");
                    Check.Equal("internal_error", root.GetProperty("code").GetString(), "写失败回 internal_error");
                    Check.True(root.GetProperty("stateUnknown").GetBoolean(), "写失败标 stateUnknown");
                    Check.True(root.GetProperty("hint").GetString()!.Length > 0, "写失败带 hint");
                }
                Check.True(before.AsSpan().SequenceEqual(File.ReadAllBytes(settingsPath)), "写失败时磁盘未变");
                Check.Equal(rev, (string)AiToolHandlers.ConfigGet("settings", null)["revision"]!, "写失败 revision 未变");

                ConfigBundle.RemoteWriter = null;
                ConfigBundle.LocalWriteListener = _ => throw new InvalidOperationException("模拟写后刷新失败");
                string refreshError = AiToolHandlers.Call("ltools_config_patch", "settings",
                    () => AiToolHandlers.ConfigPatch("settings",
                        Ops("""[{"op":"replace","path":"/capsLockModifier","value":false}]"""), rev, null));
                using (JsonDocument doc = JsonDocument.Parse(refreshError))
                {
                    JsonElement root = doc.RootElement;
                    Check.False(root.GetProperty("ok").GetBoolean(), "刷新失败 ok=false");
                    Check.Equal("internal_error", root.GetProperty("code").GetString(), "刷新失败回 internal_error");
                    Check.True(root.GetProperty("stateUnknown").GetBoolean(), "刷新失败标 stateUnknown");
                    Check.True(root.GetProperty("docs").GetArrayLength() > 0, "刷新失败带 docs");
                }
                SettingsFile disk = ConfigBundle.ReadSettingsStrict(anchor);
                Check.False(disk.CapsLockModifier, "刷新失败时磁盘写入已生效");
                Check.NotEqual(rev, (string)AiToolHandlers.ConfigGet("settings", null)["revision"]!,
                    "刷新失败后 revision 已变，需先 config_get 读回");
            }
            finally
            {
                ConfigBundle.RemoteWriter = savedRemote;
                ConfigBundle.LocalWriteListener = savedListener;
            }
        });
    }

    // ============ 夹具 ============

    private static JsonElement Ops(string json) => JsonSerializer.Deserialize<JsonElement>(json);

    private static string TempAnchor(string name) =>
        Path.Combine(Path.GetTempPath(), "ltools-selftest",
            "configp-" + name + "-" + Guid.NewGuid().ToString("N")[..8], "LTools.json");

    private static string SeedConfig(string name, Action<TriggersFile>? triggers = null,
        Action<HotkeyFile>? hotkeyTweak = null, Action<SettingsFile>? settingsTweak = null,
        Action<UiStateFile>? uiTweak = null, Action<PanelFile>? panelTweak = null,
        Action<FloatingFile>? floatingTweak = null, Action<MacroFile>? macrosTweak = null)
    {
        string anchor = TempAnchor(name);
        string root = Path.GetDirectoryName(anchor)!;
        Directory.CreateDirectory(ConfigBundle.ConfigDir(anchor));
        Directory.CreateDirectory(Path.Combine(root, "actions"));

        var settings = new SettingsFile();
        settingsTweak?.Invoke(settings);
        ConfigBundle.WriteSettings(anchor, settings);

        var ui = new UiStateFile();
        uiTweak?.Invoke(ui);
        ConfigBundle.WriteUi(anchor, ui);

        var hotkeys = new HotkeyFile();
        hotkeyTweak?.Invoke(hotkeys);
        hotkeys.Normalize();
        ConfigBundle.WriteHotkeys(anchor, hotkeys);

        var panel = new PanelFile();
        panelTweak?.Invoke(panel);
        ConfigBundle.WritePanel(anchor, panel);

        var floating = new FloatingFile();
        floatingTweak?.Invoke(floating);
        ConfigBundle.WriteFloating(anchor, floating);

        var macros = new MacroFile();
        macrosTweak?.Invoke(macros);
        ConfigBundle.WriteMacros(anchor, macros);

        var triggerFile = new TriggersFile();
        triggers?.Invoke(triggerFile);
        triggerFile.Normalize();
        ConfigBundle.WriteTriggers(anchor, triggerFile);
        ConfigBundle.WriteActionGroups(anchor, new ActionGroupFile());
        return anchor;
    }

    private static void RunAnchored(string anchor, Action body)
    {
        string oldPath = ConfigStore.ConfigPath;
        TriggersFile savedTriggers = TriggerRegistry.File.Clone();
        HotkeyFile savedHotkeys = HotkeyRegistry.File.Clone();
        List<ActionDto> savedActions = ActionRegistry.All.ToList();

        static FieldInfo Field(Type type, string name) =>
            type.GetField(name, BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException($"{type.Name}.{name} 不存在");
        Type panelType = typeof(PanelLibrary);
        PanelConfig savedPanel = PanelLibrary.Current;
        int savedRevision = PanelLibrary.Revision;
        object? savedPanelPath = Field(panelType, "_path").GetValue(null);
        Type floatingType = typeof(FloatingLibrary);
        FloatingConfig savedFloating = FloatingLibrary.Current;
        object? savedFloatingPath = Field(floatingType, "_path").GetValue(null);

        try
        {
            ConfigStore.UsePathOnly(anchor);
            body();
        }
        finally
        {
            ConfigStore.UsePathOnly(oldPath);
            TriggerService.Reload(savedTriggers);
            HotkeyRegistry.Load(savedHotkeys);
            ActionLibrary.ReplaceAll(savedActions);
            AppState.ApplySettings(new SettingsFile());
            AppState.ApplySuperPanel(new SuperPanelConfig());
            MacroSettings.Load(new AppConfig());

            Field(panelType, "<Current>k__BackingField").SetValue(null, savedPanel);
            Field(panelType, "<Revision>k__BackingField").SetValue(null, savedRevision);
            Field(panelType, "_path").SetValue(null, savedPanelPath);
            Field(floatingType, "<Current>k__BackingField").SetValue(null, savedFloating);
            Field(floatingType, "_path").SetValue(null, savedFloatingPath);

            try { Directory.Delete(Path.GetDirectoryName(anchor)!, recursive: true); } catch { /* 清理失败不影响断言 */ }
        }
    }
}
