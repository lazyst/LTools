using LTools.Config;
using LTools.Core.Link;
using LTools.Features.Floating;

namespace LTools.Core.SelfTest;

/// <summary>
/// 悬浮项状态与面板菜单文字：分组悬浮 → 取消分组悬浮后，「悬浮 / 取消悬浮」必须回到真实状态。
/// </summary>
internal static class FloatingSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("floating", "菜单文案：非悬浮 / 已悬浮在桌面 / 已悬浮但未显示", MenuText));
        cases.Add(new("floating", "分组悬浮 → 取消分组悬浮：真实悬浮状态与变更通知同步", GroupToggle));
        cases.Add(new("floating", "宿主镜像：整份替换，取消后不残留", HostMirror));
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
}
