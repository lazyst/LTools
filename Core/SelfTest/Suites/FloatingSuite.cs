using System.Reflection;
using System.Text.Json;
using LTools.Config;
using LTools.Core.Link;
using LTools.Features.Floating;

namespace LTools.Core.SelfTest;

/// <summary>
/// 悬浮项状态、分组方向全局记忆与面板菜单文字：分组悬浮 → 取消分组悬浮后，「悬浮 / 取消悬浮」必须回到真实状态。
/// </summary>
internal static class FloatingSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("floating", "菜单文案：非悬浮 / 已悬浮在桌面 / 已悬浮但未显示", MenuText));
        cases.Add(new("floating", "分组悬浮 → 取消分组悬浮：真实悬浮状态与变更通知同步", GroupToggle));
        cases.Add(new("floating", "宿主镜像：整份替换，取消后不残留", HostMirror));
        cases.Add(new("floating", "方向全局记忆：默认横向 / 任一分组切竖向全局生效 / 切回横向", DirectionGlobal));
        cases.Add(new("floating", "方向全局记忆：落盘重载读回 / 旧配置缺字段默认横向 / 单布尔无残留", DirectionGlobalPersists));
        cases.Add(new("floating", "方向全局记忆：单按钮不写记忆；Split / Merge 边界", DirectionGlobalBoundaries));
    }

    private static void MenuText()
    {
        Check.Equal("悬浮此动作", FloatingMenuText.Action(false, false), "动作非悬浮（不在桌面）显示悬浮此动作");
        Check.Equal("悬浮此动作", FloatingMenuText.Action(false, true), "动作非悬浮（在桌面）显示悬浮此动作");
        Check.Equal("取消悬浮", FloatingMenuText.Action(true, true), "动作已悬浮在桌面显示取消悬浮");
        Check.Equal("显示悬浮", FloatingMenuText.Action(true, false), "动作已悬浮但未显示显示显示悬浮");

        Check.Equal("悬浮此功能", FloatingMenuText.Feature(false, false), "功能非悬浮显示悬浮此功能");
        Check.Equal("取消悬浮", FloatingMenuText.Feature(true, true), "功能已悬浮显示取消悬浮");
        Check.Equal("显示悬浮", FloatingMenuText.Feature(true, false), "功能已悬浮但未显示显示显示悬浮");
    }

    private static void GroupToggle()
    {
        List<FloatingItemDto> saved = FloatingLibrary.Items.ToList();
        FloatingLibrary.Items.Clear();
        int changes = 0;
        void OnChanged() => changes++;
        FloatingLibrary.Changed += OnChanged;
        try
        {
            var group = new PanelGroupDto
            {
                Id = "g-float-selftest",
                Name = "冒烟分组",
                Actions = new List<string> { "a1", "a2" },
            };

            FloatingItemDto? item = FloatingLibrary.FloatGroup(group, 10, 20);
            Check.True(item != null, "分组悬浮建出悬浮项");
            Check.Equal(1, changes, "分组悬浮只推一次变更");
            Check.True(FloatingLibrary.IsFloating("a1") && FloatingLibrary.IsFloating("a2"),
                "分组内动作都进入悬浮状态");
            Check.Equal("取消悬浮", FloatingMenuText.Action(FloatingLibrary.IsFloating("a1"), true),
                "分组悬浮后磁贴菜单显示取消悬浮");

            FloatingLibrary.RemoveItem(item!.Id);
            Check.Equal(2, changes, "取消分组悬浮只推一次变更");
            Check.False(FloatingLibrary.IsFloating("a1") || FloatingLibrary.IsFloating("a2"),
                "取消分组悬浮后分组内动作都不再悬浮");
            Check.Equal("悬浮此动作", FloatingMenuText.Action(FloatingLibrary.IsFloating("a1"), true),
                "取消分组悬浮后磁贴菜单回到悬浮此动作");

            FloatingItemDto? single = FloatingLibrary.FloatAction("a1", 0, 0);
            Check.True(single != null && FloatingLibrary.IsFloating("a1"), "单个动作可再悬浮");
            Check.Equal(3, changes, "单个动作悬浮推一次变更");
            FloatingLibrary.RemoveItem(single!.Id);
            Check.Equal(4, changes, "关闭单个悬浮推一次变更");
            Check.False(FloatingLibrary.IsFloating("a1"), "关闭后真实状态为非悬浮");
        }
        finally
        {
            FloatingLibrary.Changed -= OnChanged;
            FloatingLibrary.Items.Clear();
            FloatingLibrary.Items.AddRange(saved);
        }
    }

    private static void HostMirror()
    {
        try
        {
            PanelHostBridge.SetFloating(new[] { "a1", "a2" });
            Check.True(PanelHostBridge.IsFloating("a1") && PanelHostBridge.IsFloating("a2"),
                "宿主镜像同时记住多个悬浮引用");

            PanelHostBridge.SetFloating(new[] { "a2" });
            Check.False(PanelHostBridge.IsFloating("a1"), "取消悬浮后镜像不再含旧引用");
            Check.True(PanelHostBridge.IsFloating("a2"), "仍悬浮的引用保留");

            PanelHostBridge.SetFloating(Array.Empty<string>());
            Check.False(PanelHostBridge.IsFloating("a2"), "清空后全部为非悬浮");
        }
        finally
        {
            PanelHostBridge.SetFloating(null);
        }
    }

    private static PanelGroupDto Group(string id, string name, params string[] actions) =>
        new() { Id = id, Name = name, Actions = actions.ToList() };

    private static void DirectionGlobal()
    {
        WithIsolatedFloating("direction", _ =>
        {
            var groupA = Group("g-dir-a", "方向组 A", "d1", "d2");
            var groupB = Group("g-dir-b", "方向组 B", "e1", "e2");

            FloatingItemDto first = FloatingLibrary.FloatGroup(groupA, 10, 20)!;
            Check.True(first != null, "分组悬浮成功");
            Check.False(first!.Vertical, "未记录方向的分组默认横向一排");
            Check.False(FloatingLibrary.Prefs.GroupVertical, "默认全局方向记忆为横向（false）");

            Check.True(FloatingLibrary.SetVertical(first, true), "切到竖向返回已变化");
            Check.True(first.Vertical, "当前项切成竖向");
            Check.True(FloatingLibrary.Prefs.GroupVertical, "全局方向记忆更新为竖向（true）");
            Check.False(FloatingLibrary.SetVertical(first, true), "同方向再切返回未变化");

            FloatingLibrary.RemoveItem(first.Id);
            FloatingItemDto second = FloatingLibrary.FloatGroup(groupB, 10, 20)!;
            Check.True(second.Vertical, "另一个 Id 的分组悬浮也按全局竖向创建");

            FloatingLibrary.Clear();
            Check.True(FloatingLibrary.Prefs.GroupVertical, "清空悬浮项不丢全局方向记忆");
            groupA.Name = "改名后的方向组 A";
            FloatingItemDto third = FloatingLibrary.FloatGroup(groupA, 10, 20)!;
            Check.True(third.Vertical, "改名后的分组悬浮仍按全局竖向创建");
            Check.Equal("改名后的方向组 A", third.Name, "分组名取面板当前名称");

            Check.True(FloatingLibrary.SetVertical(third, false), "切回横向返回已变化");
            Check.False(FloatingLibrary.Prefs.GroupVertical, "全局方向记忆更新为横向（false）");
            FloatingLibrary.RemoveItem(third.Id);
            FloatingItemDto fourth = FloatingLibrary.FloatGroup(groupB, 10, 20)!;
            Check.False(fourth.Vertical, "切回横向后任意分组悬浮为横向一排");
        });
    }

    private static void DirectionGlobalPersists()
    {
        WithIsolatedFloating("persist", anchor =>
        {
            var groupA = Group("g-persist-a", "持久组 A", "p1", "p2");
            var groupB = Group("g-persist-b", "持久组 B", "q1", "q2");
            string file = Path.Combine(ConfigBundle.ConfigDir(anchor), "floating.json");

            FloatingItemDto first = FloatingLibrary.FloatGroup(groupA, 0, 0)!;
            FloatingLibrary.SetVertical(first, true);
            FloatingLibrary.Clear();
            Check.True(FloatingLibrary.Prefs.GroupVertical, "关闭全部悬浮项不丢全局方向记忆");

            FloatingFile disk = ConfigBundle.ReadFloatingStrict(anchor);
            Check.True(disk.Floating!.Preferences.GroupVertical, "全局方向记忆写入 floating.json（布尔 true）");
            using (JsonDocument doc = JsonDocument.Parse(File.ReadAllText(file)))
            {
                JsonElement value = doc.RootElement.GetProperty("Floating").GetProperty("Preferences")
                    .GetProperty("GroupVertical");
                Check.Equal(JsonValueKind.True, value.ValueKind, "groupVertical 以单个布尔值落盘");
            }

            FloatingLibrary.Initialize(anchor);
            Check.True(FloatingLibrary.Prefs.GroupVertical, "从磁盘重载偏好后全局方向记忆仍为竖向");
            FloatingItemDto second = FloatingLibrary.FloatGroup(groupB, 0, 0)!;
            Check.True(second.Vertical, "重载后另一分组新建也为竖向");

            FloatingLibrary.SetVertical(second, false);
            FloatingLibrary.RemoveItem(second.Id);
            FloatingLibrary.Initialize(anchor);
            Check.False(FloatingLibrary.Prefs.GroupVertical, "横向也落盘并能在重载后读回");
            FloatingItemDto third = FloatingLibrary.FloatGroup(groupA, 0, 0)!;
            Check.False(third.Vertical, "重载横向记忆后再悬浮仍为横向一排");
            FloatingLibrary.Clear();

            Check.Equal(typeof(bool), typeof(FloatingPreferencesDto).GetProperty("GroupVertical")!.PropertyType,
                "全局方向记忆是单个布尔字段");

            // 旧配置没有 groupVertical 字段：缺失即 false，分组默认横向。
            File.WriteAllText(file, """
                {"SchemaVersion":4,"Floating":{"Preferences":{"MiddleClickClose":true,"ShowTooltip":true,"SnapToEdges":true,"SnapDistance":12,"DefaultSize":44,"DefaultOpacity":1,"MaxItems":32}}}
                """);
            FloatingLibrary.Initialize(anchor);
            Check.False(FloatingLibrary.Prefs.GroupVertical, "旧配置缺失 GroupVertical 时默认 false");
            FloatingItemDto oldConfigItem = FloatingLibrary.FloatGroup(groupA, 0, 0)!;
            Check.False(oldConfigItem.Vertical, "旧配置缺字段时悬浮分组默认横向一排");
        });
    }

    private static void DirectionGlobalBoundaries()
    {
        WithIsolatedFloating("bounds", _ =>
        {
            var group = Group("g-split", "拆分边界组", "s1", "s2", "s3");
            FloatingItemDto item = FloatingLibrary.FloatGroup(group, 0, 0)!;
            FloatingLibrary.SetVertical(item, true);

            FloatingItemDto single = FloatingLibrary.SplitMember(item.Id, "s3")!;
            Check.False(single.Vertical, "SplitMember 拆出的单按钮固定横向（Vertical=false）");
            Check.True(item.Vertical, "拆出一个成员后剩余分组保留方向");
            Check.True(FloatingLibrary.Prefs.GroupVertical, "SplitMember 不改全局方向记忆");

            FloatingLibrary.RemoveMember(item.Id, "s2");
            Check.Equal("", item.Name, "成员降为 1 时清掉组名");
            Check.True(FloatingLibrary.Prefs.GroupVertical, "成员降为 1 不改全局方向记忆");

            FloatingLibrary.Clear();
            FloatingItemDto fresh = FloatingLibrary.FloatGroup(group, 0, 0)!;
            Check.True(fresh.Vertical, "清空后再悬浮分组按全局竖向创建");
            List<FloatingItemDto> singles = FloatingLibrary.Split(fresh.Id);
            Check.Equal(3, singles.Count, "Split 拆出全部成员");
            Check.True(singles.All(x => !x.Vertical), "Split 产生的独立悬浮项都不竖排");
            Check.True(FloatingLibrary.Prefs.GroupVertical, "Split 不改全局方向记忆");
            FloatingLibrary.Clear();
            FloatingItemDto refloat = FloatingLibrary.FloatGroup(group, 0, 0)!;
            Check.True(refloat.Vertical, "Split 后再悬浮分组仍按全局记忆竖向");
            FloatingLibrary.SetVertical(refloat, false);
            Check.False(FloatingLibrary.Prefs.GroupVertical, "分组切回横向后全局记忆更新为横向");
            FloatingLibrary.Clear();

            // 单按钮忽略方向且不写全局记忆。
            FloatingItemDto actionItem = FloatingLibrary.FloatAction("s9", 0, 0)!;
            Check.False(actionItem.Vertical, "单按钮默认不竖排");
            Check.True(FloatingLibrary.SetVertical(actionItem, true), "单按钮切换本身返回方向变化");
            Check.False(FloatingLibrary.Prefs.GroupVertical, "单按钮切换方向不写全局记忆");
            FloatingLibrary.RemoveItem(actionItem.Id);
            FloatingItemDto afterSingle = FloatingLibrary.FloatGroup(Group("g-after-single", "单按钮后组", "u1", "u2"), 0, 0)!;
            Check.False(afterSingle.Vertical, "单按钮切换后分组仍按全局默认横向创建");
            FloatingLibrary.Clear();

            // 两个单按钮合并成组：保留存活项自身方向；之后对分组切方向才更新全局记忆。
            FloatingItemDto dragging = FloatingLibrary.FloatAction("m1", 0, 0)!;
            FloatingItemDto target = FloatingLibrary.FloatAction("m2", 40, 0)!;
            FloatingItemDto? merged = FloatingLibrary.Merge(dragging.Id, target.Id);
            Check.True(merged != null && merged.Members.Count == 2, "两个单按钮合并成 2 成员分组");
            Check.False(merged!.Vertical, "Merge 保留存活项自身方向（横向）");
            Check.False(FloatingLibrary.Prefs.GroupVertical, "Merge 本身不写全局方向记忆");
            Check.True(FloatingLibrary.SetVertical(merged, true), "合并成的分组切竖向生效");
            Check.True(FloatingLibrary.Prefs.GroupVertical, "对合并分组切换方向更新全局记忆");
            FloatingLibrary.Clear();

            FloatingItemDto panelGroup = FloatingLibrary.FloatGroup(Group("g-merge-next", "合并后组", "k1", "k2"), 0, 0)!;
            Check.True(panelGroup.Vertical, "合并分组切竖向后，后续悬浮分组也按全局竖向创建");
        });
    }

    private static void WithIsolatedFloating(string name, Action<string> body)
    {
        static FieldInfo Field(Type type, string field) =>
            type.GetField(field, BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException($"{type.Name}.{field} 不存在");

        Type floating = typeof(FloatingLibrary);
        string oldPath = (string)Field(floating, "_path").GetValue(null)!;
        FloatingConfig oldCurrent = FloatingLibrary.Current;
        List<FloatingItemDto> savedItems = FloatingLibrary.Items.ToList();

        string root = Path.Combine(Path.GetTempPath(), "ltools-selftest",
            "floating-" + name + "-" + Guid.NewGuid().ToString("N")[..8]);
        string anchor = Path.Combine(root, "LTools.json");
        Directory.CreateDirectory(ConfigBundle.ConfigDir(anchor));
        Directory.CreateDirectory(Path.Combine(root, "actions"));
        ConfigBundle.WriteFloating(anchor, new FloatingFile());

        try
        {
            FloatingLibrary.Items.Clear();
            FloatingLibrary.Initialize(anchor);
            FloatingLibrary.Prefs.GroupVertical = false;
            body(anchor);
        }
        finally
        {
            FloatingLibrary.Items.Clear();
            FloatingLibrary.Items.AddRange(savedItems);
            Field(floating, "<Current>k__BackingField").SetValue(null, oldCurrent);
            Field(floating, "_path").SetValue(null, oldPath);
            try { Directory.Delete(root, recursive: true); } catch { /* 清理失败不影响断言 */ }
        }
    }
}
