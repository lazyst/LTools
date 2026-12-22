using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using LTools.Config;
using LTools.Features;
using LTools.Features.Panel;
using LTools.Views.Controls;

namespace LTools.Core.SelfTest;

/// <summary>
/// 面板管理拖动增强的纯逻辑：分组落位几何、边缘自动滚动状态机、拖拽悬停切场景、移动 / 分组排序落盘。
/// 真窗口里的鼠标轨迹、滚轮和场景切换由面板冒烟覆盖。
/// </summary>
internal static class PanelDragSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("panelDrag", "分组重排：下移 / 上移 / 首尾 / 原地 / 越界", GroupDrop));
        cases.Add(new("panelDrag", "滚轮与边缘自动滚动：增量 / 限幅 / 逐帧步长", ScrollMath));
        cases.Add(new("panelDrag", "边缘自动滚动：上下区触发 / 横向范围 / 滞回 / 到顶到底停止", EdgeScroll));
        cases.Add(new("panelDrag", "悬停切场景：0.65s 阈值 / 换行重计 / 离开重置 / 切后清空", SceneHover));
        cases.Add(new("panelDrag", "移动语义：同组 / 跨组 / 跨场景 / 目标已有不重复 / 顺序落盘重读", MovesPersist));
    }

    private static void GroupDrop()
    {
        var cards = new[]
        {
            new Rect(0, 0, 300, 100),
            new Rect(0, 108, 300, 100),
            new Rect(0, 216, 300, 100),
        };

        GroupDropResult down = PanelDragLayout.GroupDrop(cards, 0, new Point(100, 160));
        Check.Equal(2, down.Boundary, "首组拖过第二组中线 → 边界 2");
        Check.Equal(1, down.FinalIndex, "首组下移一位 → 最终下标 1");
        Check.True(down.Changed, "下移有变化");

        GroupDropResult stay = PanelDragLayout.GroupDrop(cards, 0, new Point(100, 120));
        Check.Equal(1, stay.Boundary, "还没过下一组中线 → 边界 1");
        Check.Equal(0, stay.FinalIndex, "仍在原位");
        Check.False(stay.Changed, "原位不算变化");

        GroupDropResult up = PanelDragLayout.GroupDrop(cards, 2, new Point(100, 40));
        Check.Equal(0, up.Boundary, "末组拖到首组上半 → 边界 0");
        Check.Equal(0, up.FinalIndex, "末组前移到首位");
        Check.True(up.Changed, "上移有变化");

        GroupDropResult middleUp = PanelDragLayout.GroupDrop(cards, 2, new Point(100, 150));
        Check.Equal(1, middleUp.FinalIndex, "末组拖到第二组前面 → 最终 1");
        Check.True(middleUp.Changed, "末组上移一位");

        GroupDropResult end = PanelDragLayout.GroupDrop(cards, 0, new Point(100, 500));
        Check.Equal(3, end.Boundary, "拖到最下方 → 边界 Count");
        Check.Equal(2, end.FinalIndex, "拖到最下方 → 最终末位");
        Check.True(end.Changed, "首组移到最后");

        GroupDropResult top = PanelDragLayout.GroupDrop(cards, 2, new Point(100, -50));
        Check.Equal(0, top.Boundary, "拖到最上方 → 边界 0");
        Check.Equal(0, top.FinalIndex, "末组移到首位");
        Check.True(top.Changed, "末组移到首位有变化");

        GroupDropResult invalid = PanelDragLayout.GroupDrop(cards, 3, new Point(100, 50));
        Check.Equal(3, invalid.FinalIndex, "越界源下标原样返回");
        Check.False(invalid.Changed, "越界源不算变化");
        GroupDropResult empty = PanelDragLayout.GroupDrop(Array.Empty<Rect>(), 0, new Point(0, 0));
        Check.False(empty.Changed, "空列表不算变化");
    }

    private static void ScrollMath()
    {
        Check.Equal(-64.0, DragScrollMath.WheelDeltaToPixels(120), "滚轮上滚一格 = -64 DIP");
        Check.Equal(64.0, DragScrollMath.WheelDeltaToPixels(-120), "滚轮下滚一格 = +64 DIP");
        Check.Equal(0.0, DragScrollMath.WheelDeltaToPixels(0), "零滚轮 = 0");

        Check.Equal(80.0, DragScrollMath.ClampOffset(50, 30, 100), "偏移增加");
        Check.Equal(100.0, DragScrollMath.ClampOffset(90, 30, 100), "偏移不超过可滚动高度");
        Check.Equal(0.0, DragScrollMath.ClampOffset(10, -30, 100), "偏移不低于 0");
        Check.Equal(0.0, DragScrollMath.ClampOffset(10, 5, 0), "不可滚动时固定在 0");

        Check.Equal(6.0, DragScrollMath.StepForElapsed(6, DragScrollMath.FrameMs), "标准帧速度不变");
        Check.Equal(12.0, DragScrollMath.StepForElapsed(6, 32), "两帧时间 → 两倍步长");
        Check.Equal(18.0, DragScrollMath.StepForElapsed(6, 200), "卡顿时间封顶 3 帧");
        Check.Equal(0.0, DragScrollMath.StepForElapsed(6, 0), "零耗时不起步");
    }

    private static void EdgeScroll()
    {
        var bounds = new Rect(0, 100, 300, 200);   // 容器纵向 100..300，高 200
        var state = new EdgeScrollState();

        state.Update(bounds, new Point(150, 90), scrollableHeight: 500, verticalOffset: 100);
        Check.True(state.IsActive, "指针进入上边缘区 → 开始自动滚动");
        Check.Equal(-1, state.Direction, "上边缘向上滚");
        Check.True(state.SpeedPerFrame < 0, "速度带向上方向");

        state.Update(bounds, new Point(-20, 90), 500, 100);
        Check.False(state.IsActive, "指针在容器横向范围外（左侧场景栏）不触发");
        Check.Equal(0, state.Direction, "离开横向范围清方向");

        state.Update(bounds, new Point(150, 310), 500, 100);
        Check.True(state.IsActive, "指针进入下边缘区 → 自动向下滚");
        Check.Equal(1, state.Direction, "下边缘方向 +1");
        Check.True(state.SpeedPerFrame > 0, "速度带向下方向");

        state.Update(bounds, new Point(150, 250), 500, 100);
        Check.Equal(1, state.Direction, "刚进下边缘区（距底 50）激活");
        state.Update(bounds, new Point(150, 236), 500, 100);
        Check.Equal(1, state.Direction, "滞回区内（距底 64）保持激活");
        state.Update(bounds, new Point(150, 225), 500, 100);
        Check.False(state.IsActive, "离开滞回区（距底 75）停滚");

        state.Update(bounds, new Point(150, 310), 500, 500);
        Check.False(state.IsActive, "到底自动停");
        Check.Equal(0, state.Direction, "到底清方向");

        state.Update(bounds, new Point(150, 90), 500, 0);
        Check.False(state.IsActive, "到顶自动停");

        state.Update(bounds, new Point(150, 90), 0, 100);
        Check.False(state.IsActive, "没有可滚动高度不触发");

        state.Update(new Rect(0, 0, 0, 0), new Point(0, 0), 500, 100);
        Check.False(state.IsActive, "空容器不触发");
    }

    private static void SceneHover()
    {
        Check.True(SceneHoverState.SwitchDelayMs >= 500 && SceneHoverState.SwitchDelayMs <= 800,
            "切场景阈值在 0.5–0.8s 内");

        var hover = new SceneHoverState();
        Check.False(hover.Observe("a", 1000, out _), "首次进入只开始计时");
        Check.Equal("a", hover.Target, "记下悬停目标");
        Check.False(hover.Observe("a", 1649, out _), "未到 650ms 不切");
        Check.Equal(1, hover.RemainingMs(1649), "剩 1ms");
        Check.True(hover.Observe("a", 1650, out string? target), "到点请求切换");
        Check.Equal("a", target, "切到悬停的场景");
        Check.True(hover.Target == null && !hover.IsWaiting, "切完清空，避免连切");

        Check.False(hover.Observe("a", 2000, out _), "重新开始计时");
        Check.False(hover.Observe("b", 2500, out _), "换目标重新计");
        Check.Equal("b", hover.Target, "目标换成 b");
        Check.False(hover.Observe("b", 3149, out _), "50ms 后仍未到阈值");
        Check.True(hover.Observe("b", 3150, out target), "从换目标起 650ms 触发");
        Check.Equal("b", target, "切到 b");

        hover.Observe("c", 4000, out _);
        hover.Observe("c", 4300, out _);
        hover.Observe(null, 4310, out _);
        Check.False(hover.IsWaiting, "离开场景栏立即清目标");
        Check.False(hover.Observe("c", 4600, out _), "重新进入重新计时（不能用旧起点）");
        Check.False(hover.Observe("c", 5249, out _), "距新起点 649ms 不切");
        Check.True(hover.Observe("c", 5250, out target), "距新起点 650ms 才切");
        Check.Equal("c", target, "切到 c");
    }

    private static void MovesPersist()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-selftest",
            "panel-drag-" + Guid.NewGuid().ToString("N")[..8]);
        string anchor = Path.Combine(root, "LTools.json");

        Type panelType = typeof(PanelLibrary);
        PanelConfig savedPanel = PanelLibrary.Current;
        int savedRevision = PanelLibrary.Revision;
        object? savedPanelPath = Field(panelType, "_path").GetValue(null);

        try
        {
            Seed(anchor);
            PanelLibrary.Initialize(anchor);

            var scene1 = PanelLibrary.FindScene("s1")!;
            var scene2 = PanelLibrary.FindScene("s2")!;

            // 分组顺序：0→1 下移，0→2 末位，2→0 首位。
            Check.True(PanelLibrary.MoveGroup(scene1.Groups, 0, 1), "分组下移一位有变化");
            Check.Equal("gB,gA,gC", GroupIds(scene1), "下移后顺序 B / A / C");
            Check.True(PanelLibrary.MoveGroup(scene1.Groups, 0, 2), "分组从首位移到末位");
            Check.Equal("gA,gC,gB", GroupIds(scene1), "移到末位后顺序 A / C / B");
            Check.True(PanelLibrary.MoveGroup(scene1.Groups, 2, 0), "分组从末位移到首位");
            Check.Equal("gB,gA,gC", GroupIds(scene1), "移回首位后顺序 B / A / C");
            Check.False(PanelLibrary.MoveGroup(scene1.Groups, 1, 1), "原地落位不算变化");
            Check.False(PanelLibrary.MoveGroup(scene1.Groups, -1, 0), "非法源下标不写");
            Check.Equal("gB,gA,gC", GroupIds(scene1), "无变化后顺序不变");

            // 落盘重读：不能靠内存临时排序。
            PanelLibrary.Initialize(anchor);
            Check.Equal("gB,gA,gC", GroupIds(PanelLibrary.FindScene("s1")!), "分组顺序从 panel.json 重读一致");

            scene1 = PanelLibrary.FindScene("s1")!;
            scene2 = PanelLibrary.FindScene("s2")!;
            var gA = Group(scene1, "gA");
            var gB = Group(scene1, "gB");
            var gD = Group(scene2, "gD");

            // 同组重排：a1 从 0 插到末尾（TileDrag 的插入语义 to=3）。
            Check.True(PanelLibrary.MoveAction(gA, 0, gA, 3), "同组把首颗移到末尾");
            Check.Equal("a2,a3,a1", string.Join(",", gA.Actions), "同组重排结果");
            Check.False(PanelLibrary.MoveAction(gA, 0, gA, 1), "同组原地不写");
            Check.Equal("a2,a3,a1", string.Join(",", gA.Actions), "同组原地结果不变");

            // 跨组移动：a2 移到 gB 开头。
            Check.True(PanelLibrary.MoveAction(gA, 0, gB, 0), "跨组移动 a2 到 gB 开头");
            Check.Equal("a3,a1", string.Join(",", gA.Actions), "源组移除了 a2");
            Check.Equal("a2,c1", string.Join(",", gB.Actions), "目标组插入了 a2");

            // 目标已有同一动作：只移除源引用，不重复添加。
            gA.Actions.Insert(0, "a2");
            Check.True(PanelLibrary.MoveAction(gA, 0, gB, 1), "目标已有同一引用仍移除源");
            Check.Equal("a3,a1", string.Join(",", gA.Actions), "源组不再有 a2");
            Check.Equal("a2,c1", string.Join(",", gB.Actions), "目标不重复添加 a2");

            // 跨场景移动：a3 从场景一移到场景二 gD 开头。
            Check.True(PanelLibrary.MoveAction(gA, 0, gD, 0), "跨场景移动 a3 到 gD");
            Check.Equal("a1", string.Join(",", gA.Actions), "源场景分组移除 a3");
            Check.Equal("a3,x1", string.Join(",", gD.Actions), "目标场景分组插入 a3");

            PanelLibrary.Initialize(anchor);
            scene1 = PanelLibrary.FindScene("s1")!;
            scene2 = PanelLibrary.FindScene("s2")!;
            Check.Equal("gB,gA,gC", GroupIds(scene1), "再次重读分组顺序仍一致");
            Check.Equal("a1", string.Join(",", Group(scene1, "gA").Actions), "源组改动已落盘");
            Check.Equal("a2,c1", string.Join(",", Group(scene1, "gB").Actions), "目标组无重复引用已落盘");
            Check.Equal("a3,x1", string.Join(",", Group(scene2, "gD").Actions), "跨场景移动已落盘");
        }
        finally
        {
            Field(panelType, "<Current>k__BackingField").SetValue(null, savedPanel);
            Field(panelType, "<Revision>k__BackingField").SetValue(null, savedRevision);
            Field(panelType, "_path").SetValue(null, savedPanelPath);
            try { Directory.Delete(root, recursive: true); } catch { /* 清理失败不影响断言 */ }
        }
    }

    private static string GroupIds(PanelSceneDto scene) =>
        string.Join(",", scene.Groups.Select(g => g.Id));

    private static PanelGroupDto Group(PanelSceneDto scene, string id) =>
        scene.Groups.First(g => g.Id == id);

    private static FieldInfo Field(Type type, string name) =>
        type.GetField(name, BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new InvalidOperationException($"{type.Name}.{name} 不存在");

    private static void Seed(string anchor)
    {
        Directory.CreateDirectory(ConfigBundle.ConfigDir(anchor));
        Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(anchor)!, "actions"));
        ConfigBundle.WriteSettings(anchor, new SettingsFile());
        ConfigBundle.WriteUi(anchor, new UiStateFile());
        ConfigBundle.WriteHotkeys(anchor, new HotkeyFile());
        ConfigBundle.WriteFloating(anchor, new FloatingFile());
        ConfigBundle.WriteMacros(anchor, new MacroFile());
        ConfigBundle.WriteTriggers(anchor, new TriggersFile());

        var panel = new PanelConfig();
        panel.Global.Scenes.Add(new PanelSceneDto
        {
            Id = "s1",
            Name = "场景一",
            Icon = "app",
            Groups = new List<PanelGroupDto>
            {
                new() { Id = "gA", Name = "甲", Actions = new List<string> { "a1", "a2", "a3" } },
                new() { Id = "gB", Name = "乙", Actions = new List<string> { "c1" } },
                new() { Id = "gC", Name = "丙", Actions = new List<string>() },
            },
        });
        panel.Global.ActiveSceneId = "s1";
        panel.Context.Scenes.Add(new PanelSceneDto
        {
            Id = "s2",
            Name = "场景二",
            Icon = "app",
            Groups = new List<PanelGroupDto>
            {
                new() { Id = "gD", Name = "丁", Actions = new List<string> { "x1" } },
            },
        });
        panel.Context.Common.Add(new PanelGroupDto { Id = "common1", Name = "常用" });
        ConfigBundle.WritePanel(anchor, new PanelFile { Panel = panel });
    }
}
