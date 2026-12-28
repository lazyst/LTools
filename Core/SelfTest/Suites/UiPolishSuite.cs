using System.Linq;
using System.Windows.Controls;
using System.Windows.Input;
using LTools.Features;
using LTools.Views.Controls;

namespace LTools.Core.SelfTest;

/// <summary>P1 UI baseline pure logic checks (wheel, add-button, menu glyphs, icon slots, edit menu).</summary>
internal static class UiPolishSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("uiPolish", "wheel notch target math", WheelTarget));
        cases.Add(new("uiPolish", "scene add button show/debounce/touch", SceneAddLogic));
        cases.Add(new("uiPolish", "scene tabs scrollbar underline / hot pill state", SceneTabsHotLogic));
        cases.Add(new("uiPolish", "menu glyph lookup", MenuGlyphs));
        cases.Add(new("uiPolish", "icon slot metrics", IconSlotLogic));
        cases.Add(new("uiPolish", "menu builder items", MenuBuildItems));
        cases.Add(new("uiPolish", "edit context menu shape", EditMenuShape));
        cases.Add(new("uiPolish", "long text input max height", LongTextHeight));
    }

    private static void LongTextHeight()
    {
        Check.Equal(320.0, LongTextInput.MaxHeight, "embedded long text inputs share one max height");
        Check.True(LongTextInput.MaxHeight >= 200, "max height leaves enough room for multi-line reading");
    }

    private static void WheelTarget()
    {
        Check.Equal(56.0, SmoothScroll.WheelTarget(0, 500, -120, 120), "down one notch +56");
        Check.Equal(0.0, SmoothScroll.WheelTarget(0, 500, 120, 120), "at start stays 0");
        Check.Equal(20.0, SmoothScroll.WheelTarget(0, 20, -120, 120), "clamped to max");
        Check.Equal(500.0, SmoothScroll.WheelTarget(500, 500, -120, 120), "at end unchanged");
        Check.Equal(100.0, SmoothScroll.WheelTarget(100, 0, -120, 120), "not scrollable unchanged");
        Check.Equal(100.0, SmoothScroll.WheelTarget(100, 500, -120, 0), "bad deltaPerLine unchanged");
        Check.Equal(44.0, SmoothScroll.WheelTarget(100, 500, 120, 120), "up one notch -56");
    }

    private static void SceneAddLogic()
    {
        var state = new SceneAddState();
        Check.Equal(250, SceneAddState.DebounceMs, "debounce 250ms");
        Check.True(state.TryCreate(1000), "first click ok");
        Check.False(state.TryCreate(1100), "debounced");
        Check.False(state.TryCreate(1249), "1ms short debounced");
        Check.True(state.TryCreate(1250), "after 250ms ok");
        state.Reset();
        Check.True(state.TryCreate(1251), "reset ok");

        Check.False(SceneAddState.ShouldShow(false, false, false, false), "idle hidden");
        Check.True(SceneAddState.ShouldShow(true, false, false, false), "hover shown");
        Check.True(SceneAddState.ShouldShow(false, true, false, false), "focus shown");
        Check.True(SceneAddState.ShouldShow(false, false, true, false), "touch shown");
        Check.False(SceneAddState.ShouldShow(true, true, true, true), "drag hidden");

        Check.False(SceneAddState.IsTouchLatched(0, 1000), "no touch");
        Check.True(SceneAddState.IsTouchLatched(1000, 2500), "touch latched");
        Check.False(SceneAddState.IsTouchLatched(1000, 14000), "touch expired");
    }

    private static void SceneTabsHotLogic()
    {
        Check.Equal(10.0, SceneTabsHotState.HitHeight, "hit area stays 10px");
        Check.Equal(1.0, SceneTabsHotState.IdleThickness, "idle underline 1px");
        Check.Equal(0.5, SceneTabsHotState.IdleCornerRadius, "idle underline radius 0.5");
        Check.Equal(5.0, SceneTabsHotState.HotThickness, "hot pill 5px");
        Check.Equal(2.5, SceneTabsHotState.HotCornerRadius, "hot pill radius 2.5");

        var state = new SceneTabsHotState();
        Check.False(state.IsHot, "cold by default");
        Check.Equal(1.0, state.Thickness, "cold thickness 1px");
        Check.Equal(0.5, state.CornerRadius, "cold radius 0.5");

        state.HostEnter();
        Check.True(state.IsHot, "host hover makes nav hot");
        Check.Equal(5.0, state.Thickness, "host hover thickness 5px");
        Check.Equal(2.5, state.CornerRadius, "host hover radius 2.5");

        state.HostLeave();
        Check.False(state.IsHot, "leaving nav returns to underline");

        state.DragStarted();
        Check.True(state.IsHot, "dragging thumb keeps nav hot even without host hover");
        Check.Equal(5.0, state.Thickness, "dragging thickness 5px");

        state.HostLeave();
        Check.True(state.IsHot, "host leave while dragging still hot");
        state.DragCompleted(pointerInHost: false);
        Check.False(state.IsHot, "drag end outside host returns to underline");
        Check.Equal(1.0, state.Thickness, "back to 1px after drag outside");
        Check.Equal(0.5, state.CornerRadius, "back to 0.5 after drag outside");

        state.DragStarted();
        state.HostEnter();
        state.DragCompleted(pointerInHost: true);
        Check.True(state.IsHot, "drag end inside host stays hot");
        Check.Equal(5.0, state.Thickness, "stays 5px inside host");

        state.HostLeave();
        Check.False(state.IsHot, "leave after drag returns to underline");
    }

    private static void MenuGlyphs()
    {
        Check.True(MenuIcons.TryGetGlyph("edit", out string? edit) && edit == "\uE70F", "edit glyph");
        Check.True(MenuIcons.TryGetGlyph("delete", out string? del) && del == "\uE74D", "delete glyph");
        Check.True(MenuIcons.TryGetGlyph("copy", out string? copy) && copy == "\uE8C8", "copy glyph");
        Check.True(MenuIcons.TryGetGlyph("paste", out string? paste) && paste == "\uE77F", "paste glyph");
        Check.True(MenuIcons.TryGetGlyph("undo", out string? undo) && undo == "\uE7A7", "undo glyph");
        Check.True(MenuIcons.TryGetGlyph("redo", out string? redo) && redo == "\uE7A6", "redo glyph");
        Check.True(MenuIcons.TryGetGlyph("move", out string? move) && move == "\uE8DE", "move glyph");
        Check.True(MenuIcons.TryGetGlyph("up", out string? up) && up == "\uE74A", "up glyph");
        Check.True(MenuIcons.TryGetGlyph("down", out string? down) && down == "\uE74B", "down glyph");
        Check.True(MenuIcons.TryGetGlyph("stash", out _), "stash glyph");
        Check.False(MenuIcons.TryGetGlyph("no_such_menu_glyph", out _), "unknown stays null");
        Check.False(MenuIcons.TryGetGlyph("", out _), "empty stays null");
        foreach (string key in new[] { "add", "pin", "play", "settings", "folder", "script" })
            Check.True(MenuIcons.TryGetGlyph(key, out _), "catalog fallback " + key);
        foreach (string key in new[] { "ocr", "color", "findText", "pickPoint", "calc", "hourglass" })
            Check.True(MenuIcons.TryGetGlyph(key, out _), "unit glyph " + key);
        Check.True(IconCatalog.GlyphFont.Source.StartsWith("Segoe Fluent Icons", System.StringComparison.Ordinal),
            "glyph font prefers Segoe Fluent Icons (MDL2 E8B7 is not a folder on Win11 26H2)");

        // 插入动作单元子菜单直接读 UnitSpec.Icon：每个动作单元的图标键都必须能解析出字形，不能留空槽。
        var missing = LTools.Core.Actions.StepRegistry.Default.StepUnits
            .Where(u => !MenuIcons.TryGetGlyph(u.Spec.Icon, out string? glyph) || string.IsNullOrEmpty(glyph))
            .Select(u => $"{u.Spec.Key}={u.Spec.Icon}")
            .Take(5)
            .ToArray();
        Check.True(missing.Length == 0, "every unit icon resolves: " + string.Join(", ", missing));
    }

    private static void IconSlotLogic()
    {
        Check.Equal(44.0, IconMetrics.PanelTileSlot, "tile slot 44");
        Check.Equal(32.0, IconMetrics.PanelTileIcon, "tile icon 32");
        Check.Equal(18.0, IconMetrics.SceneRowSlot, "scene slot 18");
        Check.Equal(12.0, IconMetrics.SceneRowIcon, "scene icon 12");
        Check.Equal(24.0, IconMetrics.StashCardSlot, "stash slot 24");
        Check.Equal(18.0, IconMetrics.StashCardIcon, "stash icon 18");
        Check.Equal(20.0, IconMetrics.TrayRowSlot, "tray slot 20");
        Check.Equal(16.0, IconMetrics.TrayRowIcon, "tray icon 16");
        Check.Equal(18.0, IconMetrics.ActionPoolRowSlot, "pool slot 18");
        Check.Equal(14.0, IconMetrics.ActionPoolRowIcon, "pool icon 14");
        Check.Equal(36.0, IconMetrics.PreviewChipSlot, "preview chip slot kept");
        Check.Equal(22.0, IconMetrics.PreviewChipIcon, "preview chip icon kept");
    }

    private static void MenuBuildItems()
    {
        MenuItem normal = MenuBuild.Item("Edit", icon: "edit", gesture: "Ctrl+E", tooltip: "tip");
        Check.Equal("Edit", normal.Header, "header");
        Check.True(normal.Icon is TextBlock { FontFamily: { Source: "Segoe Fluent Icons, Segoe MDL2 Assets" } },
            "icon set with glyph font");
        Check.Equal("Ctrl+E", normal.InputGestureText, "gesture");
        Check.True(normal.IsEnabled, "enabled");

        MenuItem off = MenuBuild.Item("Off", enabled: false);
        Check.False(off.IsEnabled, "disabled");
        Check.True(off.Icon == null, "no icon when omitted");

        MenuItem check = MenuBuild.CheckItem("Pin", isChecked: true, icon: "pin");
        Check.True(check.IsCheckable, "checkable");
        Check.True(check.IsChecked, "checked");

        var host = new ContextMenu();
        MenuBuild.Separator(host);
        Check.Equal(1, host.Items.Count, "separator appended");
        Check.True(host.Items[0] is Separator, "separator type");
    }

    private static void EditMenuShape()
    {
        ContextMenu menu = EditContextMenu.Create();
        Check.Equal(9, menu.Items.Count, "7 commands + 2 separators");
        Check.True(menu.Items[2] is Separator && menu.Items[7] is Separator, "separator positions");
        var items = menu.Items.OfType<MenuItem>().ToList();
        Check.Equal(7, items.Count, "seven command items");
        string[] headers = { "撤销", "重做", "剪切", "复制", "粘贴", "删除", "全选" };
        string[] gestures = { "Ctrl+Z", "Ctrl+Y", "Ctrl+X", "Ctrl+C", "Ctrl+V", "Del", "Ctrl+A" };
        ICommand?[] commands =
        {
            ApplicationCommands.Undo, ApplicationCommands.Redo, ApplicationCommands.Cut,
            ApplicationCommands.Copy, ApplicationCommands.Paste, ApplicationCommands.Delete,
            ApplicationCommands.SelectAll,
        };
        for (int i = 0; i < items.Count; i++)
        {
            Check.Equal(headers[i], items[i].Header, "header " + i);
            Check.Equal(gestures[i], items[i].InputGestureText, "gesture " + i);
            Check.True(ReferenceEquals(commands[i], items[i].Command), "command " + i);
            Check.True(items[i].Icon is TextBlock, "icon " + i);
        }
    }
}
