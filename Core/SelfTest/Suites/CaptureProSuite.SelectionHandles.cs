using System;
using System.Windows;
using System.Windows.Media;
using LTools.Features.CapturePro;

namespace LTools.Core.SelfTest;

/// <summary>
/// 选区框的八个把手（四边 + 四角）与多选整体平移：
/// 命中优先级、最小尺寸、翻转折角的坐标归一化、框外不命中，整组平移只占一步撤销。
/// </summary>
/// <remarks>
/// 纯几何，不开窗口；真窗口 + 真鼠标在仓库外冒烟（<c>tests/CaptureOverlaySmoke</c> 的
/// <c>resizemulti</c> 段）。
/// </remarks>
internal static partial class CaptureProSuite
{
    private static void SelectionHandles()
    {
        var frame = new Rect(100, 200, 240, 160);
        const double grip = 8;

        // ============ 八个把手：四边中点 + 四角，各自命中自己 ============
        foreach (var handle in MarkGeometry.Handles)
        {
            Point at = MarkGeometry.GripPoint(frame, handle);
            Check.Equal(handle, SelectionSet.HandleAt(frame, at, grip, inGeometry: true),
                $"{handle}：把手中心命中自己");

            // 圆角 / 挖洞让「几何里没有这个点」时，**把手照样要能抓**——
            // 圆角选区的角把手本来就落在圆角外面，以前被清成「不命中」，抓角就变成了移动整框
            Check.Equal(handle, SelectionSet.HandleAt(frame, at, grip, inGeometry: false),
                $"{handle}：空角（圆角 / 挖洞）上把手仍然优先");
        }

        // ============ 角优先于边：两条判定带重叠的地方给角 ============
        Check.Equal(FrameHandle.TopLeft, SelectionSet.HandleAt(frame, new Point(102, 202), grip, true),
            "左上角的两条边带重叠 → 角");
        Check.Equal(FrameHandle.BottomRight, SelectionSet.HandleAt(frame, new Point(338, 358), grip, true),
            "右下角的两条边带重叠 → 角");
        Check.Equal(FrameHandle.Left, SelectionSet.HandleAt(frame, new Point(101, 280), grip, true),
            "左边中间（不在角的带里）→ 边");
        Check.Equal(FrameHandle.Top, SelectionSet.HandleAt(frame, new Point(220, 199), grip, true),
            "上边中间 → 边");

        // 整条边都能抓：远离把手的中点也算
        Check.Equal(FrameHandle.Right, SelectionSet.HandleAt(frame, new Point(341, 300), grip, true),
            "右边靠下那一段也能抓");

        // ============ 框内 = 移动；框内但在几何外（洞 / 圆角）= 不命中 ============
        Check.Equal(FrameHandle.Move, SelectionSet.HandleAt(frame, new Point(220, 280), grip, true),
            "框内（远离把手）= 拖动移动");
        Check.Equal(FrameHandle.None, SelectionSet.HandleAt(frame, new Point(220, 280), grip, false),
            "框内但不在几何里（减区挖掉的洞）= 按在框外");

        // ============ 框外：容差内算边，超过容差不命中 ============
        Check.Equal(FrameHandle.Right, SelectionSet.HandleAt(frame, new Point(344, 300), grip, true),
            "框外 4 DIP 的边带仍算拉右边");
        Check.Equal(FrameHandle.None, SelectionSet.HandleAt(frame, new Point(360, 300), grip, true),
            "框外超过容差 = 不命中（交给重新框选）");
        Check.Equal(FrameHandle.None, SelectionSet.HandleAt(frame, new Point(900, 900), grip, true),
            "远在框外不会被算成抓某条边");
        Check.Equal(FrameHandle.None, SelectionSet.HandleAt(Rect.Empty, new Point(0, 0), grip, true),
            "空框不命中");

        // ============ 最小尺寸 + 翻转折角：结果永远归一化，不出现 0 / 负数 ============
        var room = new Rect(0, 0, 1000, 1000);
        const double min = 4;

        Check.Equal(frame, MarkGeometry.ResizeFrame(frame, FrameHandle.Right, new Vector(-1000, 0), min, room),
            "右边往左拖过头：不翻面、原样退回");
        Check.Equal(frame, MarkGeometry.ResizeFrame(frame, FrameHandle.TopLeft, new Vector(1000, 1000), min, room),
            "左上角拖过右下角：不翻面、原样退回");

        var deltas = new[]
        {
            new Vector(1000, 1000), new Vector(-1000, -1000), new Vector(1000, -1000), new Vector(-1000, 1000),
            new Vector(-239, 0), new Vector(0, -159),
        };

        foreach (var handle in MarkGeometry.Handles)
        foreach (var delta in deltas)
        {
            Rect r = MarkGeometry.ResizeFrame(frame, handle, delta, min, room);
            Check.True(r.Width >= min && r.Height >= min,
                $"{handle} {delta}：宽高不小于最小值（{r.Width:0.#} × {r.Height:0.#}）");
            Check.True(r.Width > 0 && r.Height > 0 && r.Left <= r.Right && r.Top <= r.Bottom,
                $"{handle} {delta}：坐标归一化（不出现负宽高）");
            Check.True(r.Left >= room.Left && r.Right <= room.Right && r.Top >= room.Top && r.Bottom <= room.Bottom,
                $"{handle} {delta}：不跑出窗口");
        }

        // 夹到窗口边：右下角往外拖只到窗口边
        Check.Equal(new Rect(100, 200, 140, 100),
            MarkGeometry.ResizeFrame(frame, FrameHandle.BottomRight, new Vector(500, 500), min,
                new Rect(0, 0, 240, 300)),
            "右下角越过窗口边被夹回来");

        // ============ 多选：一个统一外框（并集），不是每条各画一圈 ============
        var a = new Rect(0, 0, 20, 20);
        var b = new Rect(60, 30, 40, 10);
        Check.Equal(new Rect(-3, -3, 106, 46), MarkGeometry.GroupFrame(new[] { a, b }),
            "多选外框 = 两条选中框（各含 3 DIP 边距）的并集");
        Check.Equal(MarkGeometry.PaddedFrame(a), MarkGeometry.GroupFrame(new[] { a }),
            "只有一条时外框就是它自己的选中框");
        Check.Equal(Rect.Empty, MarkGeometry.GroupFrame(Array.Empty<Rect>()), "空集合没有外框");

        // ============ 多选：整组平移的 delta 应用到每一条，只占一步撤销 ============
        var doc = NewDocument();        var spec = new ShapeSpec(ShapeKind.Rectangle, Colors.Red, 2, StrokeKind.Solid,
            StrokeRendering.Artist, Colors.Transparent, FillKind.None, 0, 1);
        doc.Add(new Mark.Shape(new Point(10, 10), new Point(40, 40), spec));
        doc.Add(new Mark.Shape(new Point(80, 10), new Point(120, 40), spec));

        int undoBefore = doc.UndoStack.Count;
        var delta2 = new Vector(30, -12);
        Check.True(doc.MoveMarks(new[] { 0, 1 }, delta2), "整组平移：两条都动了");
        Check.Equal(undoBefore + 1, doc.UndoStack.Count, "整组平移只占一个撤销位");
        Check.Equal(new Point(40, -2), doc.Marks[0].Frame.TopLeft, "第一条按 delta 挪");
        Check.Equal(new Point(110, -2), doc.Marks[1].Frame.TopLeft, "第二条按同一个 delta 挪");
        Check.Equal(new Vector(70, 0), doc.Marks[1].Frame.TopLeft - doc.Marks[0].Frame.TopLeft,
            "两条的相对位置不变");

        doc.Undo();
        Check.Equal(new Point(10, 10), doc.Marks[0].Frame.TopLeft, "一步撤销把整组退回原位");
        Check.Equal(new Point(80, 10), doc.Marks[1].Frame.TopLeft, "一步撤销把两条都退回原位");

        // 空集合 / 零位移 / 越界下标：不留空撤销步
        int before = doc.UndoStack.Count;
        Check.False(doc.MoveMarks(Array.Empty<int>(), delta2), "空集合什么都不做");
        Check.False(doc.MoveMarks(new[] { 0, 1 }, new Vector(0, 0)), "零位移什么都不做");
        Check.False(doc.MoveMarks(new[] { 9, -1 }, delta2), "下标全失效什么都不做");
        Check.Equal(before, doc.UndoStack.Count, "没动就不进撤销栈");
    }
}
