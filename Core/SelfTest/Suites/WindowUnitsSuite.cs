using System;
using System.Collections.Generic;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Native;

namespace LTools.Core.SelfTest;

/// <summary>
/// 窗口单元的纯逻辑：列表的过滤 / 截断、样式的目标解析与「不动」、调整大小的缺省值、居中坐标。
/// </summary>
/// <remarks>
/// 不建窗口、不碰真窗口：列表喂一串手写的窗口行；样式换成假的系统调用，
/// 断言「三项都不动」时一个写调用都没有；坐标与缺省值都是纯函数。
/// 真机路径在 <c>tests/WindowScreenSmoke</c>。
/// </remarks>
internal static class WindowUnitsSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("window", "window.list：三个过滤条件取交集 / 任一检索 / 上限截断", ListFilters));
        cases.Add(new("window", "window.style：句柄优先，没有目标报 precondition", StyleTarget));
        cases.Add(new("window", "window.style：三项「不动」时一个写调用都没有", StyleKeeps));
        cases.Add(new("window", "window.style：透明度往返 / 越界与未知开关", StyleValues));
        cases.Add(new("window", "window.style：读回校验，系统拒绝时不静默成功", StyleRefusals));
        cases.Add(new("window", "window.operate：只填一部分时其余保持当前值", ResizeMerge));
        cases.Add(new("window", "window.operate：居中坐标（工作区 / 负坐标显示器）", CenterMath));
    }

    /// <summary>列表：三个具名过滤是交集，<c>Any</c> 是任一字段包含；默认只列可见窗口，上限截断。</summary>
    private static void ListFilters()
    {
        var rows = new List<WindowEntry>
        {
            Row(1, "记事本 - a.txt", "notepad.exe", "Notepad"),
            Row(2, "记事本 - b.txt", "notepad.exe", "Notepad"),
            Row(3, "计算器", "Calculator.exe", "ApplicationFrameWindow"),
            Row(4, "藏着的小本", "notepad.exe", "Notepad", visible: false),
        };

        List<WindowEntry> visible = WindowLister.Take(rows, new WindowListFilter(), 50);
        Check.Equal(3, visible.Count, "默认不看隐藏窗口");
        Check.Equal(1L, visible[0].Handle, "z 序原样（最上面那个在前）");

        Check.Equal(2, WindowLister.Take(rows, new WindowListFilter(Title: "记事本"), 50).Count,
            "标题包含「记事本」命中 2 条");
        Check.Equal(2, WindowLister.Take(rows, new WindowListFilter(Exe: "NOTEPAD"), 50).Count,
            "进程名包含不分大小写、notepad 命中 notepad.exe");
        Check.Equal(1, WindowLister.Take(rows, new WindowListFilter(Class: "window"), 50).Count,
            "类名包含「window」命中 1 条（ApplicationFrameWindow）");

        Check.Equal(2, WindowLister.Take(rows,
            new WindowListFilter(Title: "记事本", Exe: "notepad", Class: "notepad"), 50).Count,
            "三个条件同时满足 = 交集（2 条）");
        Check.Equal(0, WindowLister.Take(rows,
            new WindowListFilter(Title: "记事本", Exe: "calculator"), 50).Count,
            "条件互相矛盾时交集为空");
        Check.Equal(1, WindowLister.Take(rows, new WindowListFilter(Any: "calc"), 50).Count,
            "Any 命中任一字段（MCP 的宽松检索）");
        Check.Equal(0, WindowLister.Take(rows, new WindowListFilter(Any: "没有这个词"), 50).Count,
            "Any 一条都不命中就是空列表");

        Check.Equal(4, WindowLister.Take(rows, new WindowListFilter(IncludeHidden: true), 50).Count,
            "含隐藏窗口时 4 条都在");
        Check.Equal(2, WindowLister.Take(rows, new WindowListFilter(), 2).Count, "limit=2 只给 2 条");
        Check.Equal(1, WindowLister.Take(rows, new WindowListFilter(), 1).Count, "limit=1 只给 1 条");

        Check.Equal(WindowLister.DefaultLimit, WindowLister.ClampLimit(0, WindowLister.DefaultLimit),
            "0 = 动作单元的默认上限");
        Check.Equal(WindowLister.McpDefaultLimit, WindowLister.ClampLimit(0, WindowLister.McpDefaultLimit),
            "0 = MCP 的默认上限");
        Check.Equal(WindowLister.MaxLimit, WindowLister.ClampLimit(99_999, WindowLister.DefaultLimit),
            "超过封顶就按 500");
        Check.Equal(WindowLister.DefaultLimit, WindowLister.ClampLimit(-3, WindowLister.DefaultLimit),
            "负数也按默认值");
    }

    /// <summary>目标解析：给了句柄就只认句柄；什么都没有是前置条件错误。</summary>
    private static void StyleTarget()
    {
        WindowStyleTarget byHandle = WindowStyleTargets.Resolve(12345, "记事本", "notepad", "Notepad");
        Check.True(byHandle.HasHandle, "填了句柄就用句柄");
        Check.Equal(12345L, byHandle.Handle, "句柄原样带过去");
        Check.Equal(null, byHandle.Query.Title, "有句柄时不再按标题找（同一条件不会两处生效）");

        WindowStyleTarget byTitle = WindowStyleTargets.Resolve(0, " 记事本 ", null, "");
        Check.False(byTitle.HasHandle, "没有句柄时按条件找");
        Check.Equal("记事本", byTitle.Query.Title, "标题去首尾空白");
        Check.Equal(null, byTitle.Query.Exe, "留空的进程名不进查询条件");
        Check.Equal(null, byTitle.Query.Class, "留空的类名不进查询条件");

        WindowStyleTarget byExe = WindowStyleTargets.Resolve(0, null, "notepad.exe", null);
        Check.Equal("notepad.exe", byExe.Query.Exe, "只填进程名也能定位");

        CheckThrows(ActionErrorKind.precondition,
            () => WindowStyleTargets.Resolve(0, " ", "", null),
            "句柄与三个条件都空是 precondition");
    }

    /// <summary>三项都不动：一个写调用都没有，只读回当前状态。</summary>
    private static void StyleKeeps()
    {
        var native = new FakeStyleNative();
        WindowStyleResult kept = WindowStyle.Apply(IntPtr.Zero,
            WindowStyle.Plan("keep", null, ""), native);

        Check.True(kept.Ok, "三项都不动不该失败：" + kept.Error);
        Check.Equal(0, native.Writes, "三项都不动时没有任何写调用");
        Check.True(kept.State.Topmost, "读回原来的置顶状态");
        Check.Equal(200, kept.State.Alpha, "读回原来的 alpha");
        Check.Equal(78, kept.State.Opacity, "alpha 200 ≈ 透明度 78");

        // 只改透明度：窗口已经是分层窗口，不该再写 LAYERED。
        var onlyAlpha = new FakeStyleNative();
        WindowStyleResult dim = WindowStyle.Apply(IntPtr.Zero, WindowStyle.Plan("keep", 50, "keep"), onlyAlpha);
        Check.True(dim.Ok, "只改透明度应成功：" + dim.Error);
        Check.Equal(128, dim.State.Alpha, "50% → alpha 128");
        Check.Equal(50, dim.State.Opacity, "读回的透明度还是 50");
        Check.Equal(1, onlyAlpha.Writes, "已经分层时只写一次 alpha");

        // 只是读：不写、也不改。
        WindowStyleState read = WindowStyle.Read(IntPtr.Zero, new FakeStyleNative());
        Check.True(read.Topmost && read.ClickThrough == false && read.Alpha == 200, "Read 只读不改");
    }

    /// <summary>透明度 0–100 都能原样读回；越界的透明度与不认识的开关都是前置条件错误。</summary>
    private static void StyleValues()
    {
        var mismatched = new List<int>();
        for (int percent = 0; percent <= 100; percent++)
        {
            WindowStyleResult result = WindowStyle.Apply(IntPtr.Zero,
                WindowStyle.Plan("keep", percent, "keep"), new FakeStyleNative());
            if (!result.Ok || result.State.Opacity != percent) mismatched.Add(percent);
        }

        Check.Equal(0, mismatched.Count,
            "0–100 的透明度都能原样读回（对不上：" + string.Join(",", mismatched) + "）");

        WindowStylePlan nothing = WindowStyle.Plan("", null, " ");
        Check.True(nothing.Topmost == null && nothing.Alpha == null && nothing.ClickThrough == null,
            "留空 / 空白都等于不动");

        WindowStylePlan pins = WindowStyle.Plan("on", null, "off");
        Check.True(pins.Topmost == true, "on = 置顶");
        Check.True(pins.ClickThrough == false, "off = 关穿透");

        CheckThrows(ActionErrorKind.precondition,
            () => WindowStyle.Plan("keep", 120, "keep"), "透明度超过 100 是 precondition");
        CheckThrows(ActionErrorKind.precondition,
            () => WindowStyle.Plan("keep", -1, "keep"), "透明度小于 0 是 precondition");
        CheckThrows(ActionErrorKind.precondition,
            () => WindowStyle.Plan("maybe", null, "keep"), "不认识的置顶开关是 precondition");
        CheckThrows(ActionErrorKind.precondition,
            () => WindowStyle.Plan("keep", null, "sometimes"), "不认识的穿透开关是 precondition");
    }

    /// <summary>系统拒绝（返回 false）与「答应了但没改」（读回不一致）都必须报出来。</summary>
    private static void StyleRefusals()
    {
        var refusing = new FakeStyleNative { Refuse = true };
        WindowStyleResult refused = WindowStyle.Apply(IntPtr.Zero,
            WindowStyle.Plan("on", null, null), refusing);
        Check.False(refused.Ok, "系统拒绝置顶时不能报成功");
        Check.Contains(refused.Error ?? "", "改置顶失败", "拒绝的原因写清楚：" + refused.Error);

        var stubborn = new FakeStyleNative { IgnoreWrites = true };
        WindowStyleResult silent = WindowStyle.Apply(IntPtr.Zero,
            WindowStyle.Plan("off", null, null), stubborn);
        Check.False(silent.Ok, "写调用「成功」但状态没变也不能报成功");
        Check.Contains(silent.Error ?? "", "没有生效", "没生效的原因写清楚：" + silent.Error);

        var blocked = new FakeStyleNative { Refuse = true };
        WindowStyleResult alpha = WindowStyle.Apply(IntPtr.Zero,
            WindowStyle.Plan("keep", 40, "keep"), blocked);
        Check.False(alpha.Ok, "设不了透明度时不能报成功");
        Check.Contains(alpha.Error ?? "", "透明度", "透明度失败的原因写清楚：" + alpha.Error);
    }

    /// <summary>调整大小：没填的项取当前值，宽高至少 1。</summary>
    private static void ResizeMerge()
    {
        var keep = WindowAction.Merge(10, 20, 300, 200, null, null, null, null);
        Check.Equal("10,20,300,200", $"{keep.X},{keep.Y},{keep.W},{keep.H}", "四项都留空 = 一个值都不改");

        var move = WindowAction.Merge(10, 20, 300, 200, 50, -60, null, null);
        Check.Equal("50,-60,300,200", $"{move.X},{move.Y},{move.W},{move.H}",
            "只填 X / Y：只挪位置，尺寸保持");

        var grow = WindowAction.Merge(10, 20, 300, 200, null, null, 640, 480);
        Check.Equal("10,20,640,480", $"{grow.X},{grow.Y},{grow.W},{grow.H}",
            "只填宽 / 高：位置保持");

        var zero = WindowAction.Merge(10, 20, 300, 200, 0, 0, 0, 0);
        Check.Equal("0,0,1,1", $"{zero.X},{zero.Y},{zero.W},{zero.H}", "0 是真实坐标；宽高至少 1");
    }

    /// <summary>居中坐标按工作区算，显示器原点为负也不夹回主屏。</summary>
    private static void CenterMath()
    {
        var center = WindowAction.CenterIn(0, 0, 1920, 1040, 800, 600);
        Check.Equal(560, center.X, "主屏居中 X = (1920 − 800) / 2");
        Check.Equal(220, center.Y, "Y 按工作区（1040，任务栏已排除）算");

        var leftOfMain = WindowAction.CenterIn(-1920, 0, 1920, 1040, 400, 300);
        Check.Equal(-1160, leftOfMain.X, "左侧负坐标显示器：−1920 + 760");
        Check.Equal(370, leftOfMain.Y, "负坐标显示器上的 Y 照常");

        var aboveMain = WindowAction.CenterIn(0, -1080, 1920, 1080, 400, 300);
        Check.Equal(760, aboveMain.X, "上方显示器 X 不变");
        Check.Equal(-690, aboveMain.Y, "上方负坐标显示器：−1080 + 390");

        var wider = WindowAction.CenterIn(0, 0, 1920, 1040, 2000, 400);
        Check.Equal(-40, wider.X, "窗口比工作区宽时居中会出到负坐标，不夹回");
    }

    private static WindowEntry Row(long handle, string title, string exe, string cls, bool visible = true) =>
        new(handle, title, exe, cls, 42, visible, false, false, 0, 0, 100, 100);

    private static void CheckThrows(ActionErrorKind kind, Action body, string what)
    {
        try
        {
            body();
            Check.False(true, what + "：应该报错，实际通过了");
        }
        catch (ActionException ex)
        {
            Check.Equal(kind, ex.Kind, what + "：" + ex.Message);
        }
    }

    /// <summary>
    /// 假的系统调用：记录写了几次，能模拟「拒绝」与「答应了但没改」，全在内存里。
    /// </summary>
    private sealed class FakeStyleNative : IWindowStyleNative
    {
        private long _ex = Win32.WsExTopmost | Win32.WsExLayered;
        private int _alpha = 200;

        /// <summary>写调用返回 false（系统拒绝）。</summary>
        public bool Refuse { get; init; }

        /// <summary>写调用返回 true 但什么都没改（假成功）。</summary>
        public bool IgnoreWrites { get; init; }

        /// <summary>写调用次数（自测断言「不动」时必须是 0）。</summary>
        public int Writes { get; private set; }

        public long ExStyle(IntPtr hwnd) => _ex;

        public bool TryAlpha(IntPtr hwnd, out int alpha)
        {
            alpha = _alpha;
            return true;
        }

        public bool SetTopmost(IntPtr hwnd, bool on) =>
            Write(() => _ex = on ? _ex | Win32.WsExTopmost : _ex & ~Win32.WsExTopmost);

        public bool SetLayered(IntPtr hwnd, bool on) =>
            Write(() => _ex = on ? _ex | Win32.WsExLayered : _ex & ~Win32.WsExLayered);

        public bool SetAlpha(IntPtr hwnd, int alpha) => Write(() => _alpha = alpha);

        public bool SetTransparent(IntPtr hwnd, bool on) =>
            Write(() => _ex = on ? _ex | Win32.WsExTransparent : _ex & ~Win32.WsExTransparent);

        private bool Write(Action change)
        {
            Writes++;
            if (Refuse) return false;
            if (!IgnoreWrites) change();
            return true;
        }
    }
}
