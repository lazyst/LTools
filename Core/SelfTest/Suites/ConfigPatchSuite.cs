using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LTools.Config;
using LTools.Core.Ai;
using LTools.Core.Actions;
using LTools.Features;

namespace LTools.Core.SelfTest;

/// <summary>
/// MCP 配置读写（P1）：补丁引擎 / 版本事务 / 触发域与热键域校验、刷新与只读边界。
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

    // ============ 夹具 ============

    private static JsonElement Ops(string json) => JsonSerializer.Deserialize<JsonElement>(json);

    private static string TempAnchor(string name) =>
        Path.Combine(Path.GetTempPath(), "ltools-selftest",
            "configp-" + name + "-" + Guid.NewGuid().ToString("N")[..8], "LTools.json");

    private static string SeedConfig(string name, Action<TriggersFile>? triggers = null,
        Action<HotkeyFile>? hotkeyTweak = null)
    {
        string anchor = TempAnchor(name);
        string root = Path.GetDirectoryName(anchor)!;
        Directory.CreateDirectory(ConfigBundle.ConfigDir(anchor));
        Directory.CreateDirectory(Path.Combine(root, "actions"));

        ConfigBundle.WriteSettings(anchor, new SettingsFile());
        ConfigBundle.WriteUi(anchor, new UiStateFile());
        var hotkeys = new HotkeyFile();
        hotkeyTweak?.Invoke(hotkeys);
        hotkeys.Normalize();
        ConfigBundle.WriteHotkeys(anchor, hotkeys);
        ConfigBundle.WritePanel(anchor, new PanelFile());
        ConfigBundle.WriteFloating(anchor, new FloatingFile());
        ConfigBundle.WriteMacros(anchor, new MacroFile());
        var triggerFile = new TriggersFile();
        triggers?.Invoke(triggerFile);
        triggerFile.Normalize();
        ConfigBundle.WriteTriggers(anchor, triggerFile);
        return anchor;
    }

    private static void RunAnchored(string anchor, Action body)
    {
        string oldPath = ConfigStore.ConfigPath;
        TriggersFile savedTriggers = TriggerRegistry.File.Clone();
        HotkeyFile savedHotkeys = HotkeyRegistry.File.Clone();
        try
        {
            ConfigStore.UsePathOnly(anchor);
            body();
        }
        finally
        {
            ConfigStore.UsePathOnly(oldPath);
            TriggerRegistry.Load(savedTriggers);
            HotkeyRegistry.Load(savedHotkeys);
            try { Directory.Delete(Path.GetDirectoryName(anchor)!, recursive: true); } catch { /* 清理失败不影响断言 */ }
        }
    }
}
