using System.IO;
using System.Text;
using System.Windows;
using LTools.Features.CapturePro;
using LTools.Native;
using LTools.Views;

namespace LTools.Core.SelfTest;

/// <summary>
/// 屏幕几何 / DPI 换算 / 落点纯逻辑：实时显示器模型（含副屏负坐标）、
/// 面板居中夹取、提示六方向锚点与堆叠、窗口夹取，以及 DPI 历史不累积。
/// </summary>
internal static class ScreenSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("screen", "DPI 换算：96/120/144/192 下物理↔DIP 往返一致，副屏负坐标保留", Conversions));
        cases.Add(new("screen", "面板居中夹取：中心/四角/越界/窗口大于工作区/负坐标副屏都落回工作区", PanelClipping));
        cases.Add(new("screen", "提示堆叠：六个方向锚点、间距、最新贴边、任务栏换边与缩放后仍正确", ToastStacking));
        cases.Add(new("screen", "窗口夹取：整块/宽松夹取在不同缩放与工作区下保持既有语义", WindowClamping));
        cases.Add(new("screen", "DPI 历史不累积：同一 DIP 尺寸经过 96→144→192→96 物理尺寸只跟当前 DPI 走", DpiHistoryNoAccumulation));
        cases.Add(new("screen", "面板 DPI 尺寸：偏好 DIP 经 100→150→200→125→100 始终按当前缩放现算，超高只临时压进工作区、缩回恢复", PanelSizeAcrossDpi));
        cases.Add(new("screen", "进程 DPI 感知：当前进程 PerMonitorAware，UiHost 清单 asInvoker + PerMonitorV2（若随包构建）", ProcessAwareness));
        cases.Add(new("screen", "物理像素拖动：虚拟桌面并集、KeepVisible 物理换算、跨屏位移不累积、混合 DPI 整组夹取", PhysicalPinning));
        cases.Add(new("screen", "物理提示堆叠：96/120/144/192、六方向、物理边距 12×scale / 间距 8×scale、负坐标副屏", PhysicalToastStacking));
        cases.Add(new("screen", "托盘菜单物理夹取：右下翻转、负坐标副屏、菜单大于工作区、任务栏换边", ContextMenuPlacement));
    }

    private static ScreenGeometry Screen(int left, int top, int w, int h, int workLeft, int workTop, int workW, int workH, uint dpi) =>
        new(left, top, w, h, workLeft, workTop, workW, workH, dpi, Primary: false);

    private static bool Near(double a, double b, double eps = 0.001) => Math.Abs(a - b) <= eps;

    private static void Conversions()
    {
        foreach (uint dpi in new uint[] { 96, 120, 144, 192 })
        {
            var screen = Screen(0, 0, 3840, 2160, 0, 0, 3840, 2100, dpi);
            double scale = dpi / 96.0;
            Check.True(Near(screen.Scale, scale), $"{dpi} DPI 缩放={scale}");

            Point dip = screen.ToDip(1920, 1080);
            Check.True(Near(dip.X, 1920 / scale) && Near(dip.Y, 1080 / scale), $"{dpi} DPI 物理→DIP");
            Size px = screen.ToPixels(dip.X, dip.Y);
            Check.True(Near(px.Width, 1920) && Near(px.Height, 1080), $"{dpi} DPI DIP→物理往返一致");

            Rect work = screen.WorkAreaDip;
            Check.True(Near(work.Width, 3840 / scale) && Near(work.Height, 2100 / scale), $"{dpi} DPI 工作区用本屏比例换算");
        }

        // 主屏左侧副屏：负坐标不能丢、不能当主屏 0 原点处理。
        var left = Screen(-2560, -360, 2560, 1440, -2560, -360, 2560, 1400, 144);
        Rect leftWorkDip = left.WorkAreaDip;
        Check.True(Near(leftWorkDip.Left, -2560 / 1.5) && Near(leftWorkDip.Top, -360 / 1.5),
            "副屏负原点保留（-2560,-360 @144）");
        Point leftDip = left.ToDip(-2560, -360);
        Check.True(Near(leftDip.X, leftWorkDip.Left) && Near(leftDip.Y, leftWorkDip.Top), "副屏点换算与工作区同尺");

        Check.Equal(new Int32Rect(-2560, -360, 2560, 1440), left.Bounds, "Bounds 保留负原点物理矩形");
        Check.Equal(new Int32Rect(-2560, -360, 2560, 1400), left.WorkBounds, "WorkBounds 保留负原点物理矩形");
    }

    private static void PanelClipping()
    {
        var work = new Int32Rect(0, 0, 2560, 1400);
        Check.Equal(new Int32Rect(1000, 500, 800, 900),
            ScreenPlacement.PlacePanelCentered(work, 1400, 950, 800, 900),
            "屏中心附近：以光标为中心");

        // 光标贴右下角：整体平移回工作区。
        Int32Rect br = ScreenPlacement.PlacePanelCentered(work, 2559, 1399, 800, 900);
        Check.True(br.X + br.Width <= work.X + work.Width && br.Y + br.Height <= work.Y + work.Height,
            "右下角：整块不越界");
        Check.True(br.X >= work.X && br.Y >= work.Y, "右下角：不越过左上");

        Int32Rect tl = ScreenPlacement.PlacePanelCentered(work, 0, 0, 800, 900);
        Check.Equal(new Int32Rect(0, 0, 800, 900), tl, "左上角：夹回原点");

        // 面板比工作区还大：夹在左上，不出负坐标。
        Int32Rect huge = ScreenPlacement.PlacePanelCentered(new Int32Rect(0, 0, 500, 400), 250, 200, 800, 900);
        Check.Equal(new Int32Rect(0, 0, 800, 900), huge, "面板大于工作区：贴左上不产生负坐标");

        // 负坐标副屏：落点必须留在该副屏工作区内。
        var leftWork = new Int32Rect(-1920, 0, 1920, 1040);
        Int32Rect onLeft = ScreenPlacement.PlacePanelCentered(leftWork, -100, 500, 600, 700);
        Check.True(onLeft.X >= leftWork.X && onLeft.X + onLeft.Width <= leftWork.X + leftWork.Width,
            "副屏负坐标：横向留在副屏工作区");
        Check.True(onLeft.Y >= leftWork.Y && onLeft.Y + onLeft.Height <= leftWork.Y + leftWork.Height,
            "副屏负坐标：纵向留在副屏工作区");

        // 144 DPI 下 560×620 DIP → 840×930 物理，居中夹取仍是物理像素结果。
        var screen = Screen(0, 0, 2560, 1440, 0, 0, 2560, 1400, 144);
        Size px = screen.ToPixels(560, 620);
        Int32Rect rect = ScreenPlacement.PlacePanelCentered(screen.WorkBounds, 2200, 1300,
            (int)Math.Round(px.Width), (int)Math.Round(px.Height));
        Check.Equal(new Int32Rect(1720, 470, 840, 930), rect, "144 DPI 面板夹取：按目标屏物理工作区");
    }

    private static void ToastStacking()
    {
        var work = new Rect(0, 0, 1920, 1040);
        var latest = new Size(380, 100);
        var older = new Size(380, 80);
        var sizes = new[] { latest, older };

        List<Point> br = ScreenPlacement.ToastStack(sizes, ToastPosition.bottomRight, work);
        Check.Equal(new Point(1920 - 12 - 380, 1040 - 12 - 100), br[0], "右下：最新贴右下角");
        Check.Equal(new Point(1920 - 12 - 380, 1040 - 12 - 100 - 8 - 80), br[1], "右下：旧卡片往上堆，间距 8");

        List<Point> bl = ScreenPlacement.ToastStack(sizes, ToastPosition.bottomLeft, work);
        Check.Equal(new Point(12, 928), bl[0], "左下：锚左");

        List<Point> bc = ScreenPlacement.ToastStack(sizes, ToastPosition.bottomCenter, work);
        Check.Equal(new Point((1920 - 380) / 2.0, 928), bc[0], "底部居中");

        List<Point> tr = ScreenPlacement.ToastStack(sizes, ToastPosition.topRight, work);
        Check.Equal(new Point(1920 - 12 - 380, 12), tr[0], "右上：最新贴顶");
        Check.Equal(new Point(1920 - 12 - 380, 12 + 100 + 8), tr[1], "右上：旧卡片往下堆");

        List<Point> tl = ScreenPlacement.ToastStack(sizes, ToastPosition.topLeft, work);
        Check.Equal(new Point(12, 12), tl[0], "左上：锚左上");

        List<Point> tc = ScreenPlacement.ToastStack(sizes, ToastPosition.topCenter, work);
        Check.Equal(new Point((1920 - 380) / 2.0, 12), tc[0], "顶部居中");

        // 副屏负坐标 + 任务栏换边：工作区变成 (0,40,1280,900)，锚点跟着工作区走。
        var taskbarWork = new Rect(0, 40, 1280, 900);
        List<Point> tb = ScreenPlacement.ToastStack(new[] { new Size(380, 90) },
            ToastPosition.bottomRight, taskbarWork);
        Check.Equal(new Point(1280 - 12 - 380, 40 + 900 - 12 - 90), tb[0], "顶部任务栏：仍贴工作区底边");

        var leftWork = new Rect(-1920, 0, 1920, 1040);
        List<Point> neg = ScreenPlacement.ToastStack(new[] { new Size(380, 90) },
            ToastPosition.bottomLeft, leftWork);
        Check.Equal(new Point(-1920 + 12, 1040 - 12 - 90), neg[0], "负坐标副屏左下：留在该屏工作区");

        // 144 DPI 下工作区 DIP 是物理/1.5，Toast 仍按 DIP 锚定，换算到物理后边距 = 12*1.5。
        var screen = Screen(0, 0, 2560, 1440, 0, 0, 2560, 1400, 144);
        List<Point> scaled = ScreenPlacement.ToastStack(new[] { new Size(380, 80) },
            ToastPosition.bottomRight, screen.WorkAreaDip);
        Size physical = screen.ToPixels(scaled[0].X + 380, scaled[0].Y + 80);
        Check.True(Near(physical.Width, 2560 - 12 * 1.5, 2.0) && Near(physical.Height, 1400 - 12 * 1.5, 2.0),
            "144 DPI 右下提示物理边距 = 12×缩放（含像素取整）");
    }

    private static void WindowClamping()
    {
        var work = new Rect(0, 0, 1920, 1040);
        var (top, left) = WindowSizing.ClampPosition(work, 600, 400, -500, 5000);
        Check.True(Near(top, 24) && Near(left, 1920 - 600 - 24), "整块夹取：越界拉回并保留 24 留白");

        var (moveTop, moveLeft) = WindowSizing.ClampMovedPosition(work, 600, 400, 900, -2000);
        Check.True(Near(moveTop, 900) && moveLeft <= -600 + 80 + 0.001, "宽松夹取：至少留 80 DIP 可见");

        // 144 DPI 工作区 DIP（2560×1400 物理 → 1706.67×933.33 DIP），夹取仍在工作区内。
        var screen = Screen(0, 0, 2560, 1440, 0, 0, 2560, 1400, 144);
        Rect workDip = screen.WorkAreaDip;
        var (scaledTop, scaledLeft) = WindowSizing.ClampPosition(workDip, 800, 600, 5000, 5000);
        Check.True(Near(scaledTop, workDip.Bottom - 600 - 24) && Near(scaledLeft, workDip.Right - 800 - 24),
            "144 DPI：Dialog 夹取按该屏 DIP 工作区");

        // 负坐标副屏工作区同样夹在副屏。
        var leftWork = new Rect(-1920, 0, 1920, 1040);
        var (negTop, negLeft) = WindowSizing.ClampPosition(leftWork, 500, 400, 100, -3000);
        Check.True(negLeft >= leftWork.Left + 24 && negLeft <= leftWork.Right - 500 - 24 && negTop >= 24,
            "副屏负坐标：窗口夹在该屏工作区");
    }

    private static void DpiHistoryNoAccumulation()
    {
        const double panelDipW = 560, panelDipH = 620;
        var sizes = new[] { 96u, 144u, 192u, 96u, 120u, 144u };
        var screen = Screen(0, 0, 3840, 2160, 0, 0, 3840, 2100, 96);

        double trackedDipW = panelDipW;
        double trackedDipH = panelDipH;
        foreach (uint dpi in sizes)
        {
            ScreenGeometry current = screen with { Dpi = dpi };
            Size px = current.ToPixels(trackedDipW, trackedDipH);
            Check.True(Near(px.Width, panelDipW * dpi / 96.0) && Near(px.Height, panelDipH * dpi / 96.0),
                $"DPI {dpi}：物理尺寸只由当前 DPI 决定");

            // 模拟每轮都从物理值反推回偏好 DIP：比例来回切也不会累积放大。
            Point back = current.ToDip((int)Math.Round(px.Width), (int)Math.Round(px.Height));
            trackedDipW = back.X;
            trackedDipH = back.Y;
            Check.True(Near(trackedDipW, panelDipW, 0.01) && Near(trackedDipH, panelDipH, 0.01),
                $"DPI {dpi}：物理→DIP 回到偏好 DIP 不膨胀");
        }
    }

    private static void PanelSizeAcrossDpi()
    {
        const double dipW = 760, dipH = 620;
        var roomy = new Int32Rect(0, 0, 3840, 2160);

        // 100% → 150% → 200% → 125% → 100%：每次只由当前缩放与偏好 DIP 现算，不读上一档物理尺寸。
        foreach (uint dpi in new uint[] { 96, 144, 192, 120, 96 })
        {
            double scale = dpi / 96.0;
            var (w, h) = ScreenPlacement.FitPanelPixels(roomy, scale, dipW, dipH);
            Check.True(w == (int)Math.Round(dipW * scale) && h == (int)Math.Round(dipH * scale),
                $"面板 {dpi} DPI：物理尺寸 = 偏好 DIP × 当前缩放（{w}×{h}）");
            Int32Rect placed = ScreenPlacement.PlacePanelAtCursor(roomy, scale, 1920, 1080, dipW, dipH);
            Check.True(Near(placed.Width, dipW * scale, 1) && Near(placed.Height, dipH * scale, 1),
                $"面板 {dpi} DPI：唤起落点尺寸随当前缩放");
        }

        // 1080p 工作区：200% 下 620 DIP 高超出工作区 → 临时压进工作区不溢出；缩回 100% 仍是完整 760×620。
        var small = new Int32Rect(0, 0, 1920, 1020);
        var (w200, h200) = ScreenPlacement.FitPanelPixels(small, 2.0, dipW, dipH);
        Check.Equal((1520, 1020), (w200, h200), "200% 超出工作区：高度临时压到工作区，不溢出");
        Int32Rect r200 = ScreenPlacement.PlacePanelAtCursor(small, 2.0, 960, 510, dipW, dipH);
        Check.True(r200.X >= 0 && r200.Y >= 0 && r200.X + r200.Width <= small.Width && r200.Y + r200.Height <= small.Height,
            "200% 唤起：整块留在工作区内");
        var (w100, h100) = ScreenPlacement.FitPanelPixels(small, 1.0, dipW, dipH);
        Check.Equal((760, 620), (w100, h100), "缩回 100%：按偏好 DIP 恢复原尺寸（不保留 200% 的临时夹取值）");
        var (w125, h125) = ScreenPlacement.FitPanelPixels(small, 1.25, dipW, dipH);
        Check.Equal((950, 775), (w125, h125), "缩回 125%：按当前档位现算 950×775");

        // 显示期间 DPI 变化：保留位置并把整块夹回工作区（右下越界向上 / 向左收）。
        Int32Rect moved = ScreenPlacement.SizePanelKeepingPosition(small, 1.5, 100, 400, dipW, dipH);
        Check.True(moved.X == 100 && moved.Width == 1140 && moved.Height == 930 &&
                   moved.Y + moved.Height <= small.Height,
            "150% 显示中改尺寸：保留左 / 上并把整块夹回工作区");
        Int32Rect low = ScreenPlacement.SizePanelKeepingPosition(small, 1.0, 100, 400, dipW, dipH);
        Check.True(low.X == 100 && low.Y == 400 && low.Width == 760 && low.Height == 620,
            "缩回 100% 后位置保留、尺寸恢复");

        // 面板偏好比工作区还大：压到工作区尺寸贴左上，不产生负坐标 / 越界。
        var huge = ScreenPlacement.PlacePanelAtCursor(small, 1.0, 960, 510, 2000, 1500);
        Check.Equal(new Int32Rect(0, 0, 1920, 1020), huge, "偏好大于工作区：整块压进工作区");
    }

    private static void PhysicalPinning()
    {
        // 右主屏 2560×1440@144 DPI + 左侧负坐标副屏 1920×1080@96：物理并集覆盖全部，保留负原点。
        var right = Screen(0, 0, 2560, 1440, 0, 0, 2560, 1400, 144);
        var left = Screen(-1920, -200, 1920, 1080, -1920, -200, 1920, 1040, 96);
        Int32Rect union = Screens.UnionBounds(new[] { right, left });
        Check.Equal(new Int32Rect(-1920, -200, 4480, 1640), union, "物理虚拟桌面并集保留副屏负坐标（-1920,-200 → 2560,1440）");
        Check.Equal(Int32Rect.Empty, Screens.UnionBounds(Array.Empty<ScreenGeometry>()), "没有显示器时物理并集为空矩形");
        var desktop = new Rect(union.X, union.Y, union.Width, union.Height);

        // KeepVisible 40 DIP → 物理：100% = 40px（与旧 DIP 行为一致），125/150/200% 同步放大；无效缩放按 100%。
        foreach ((double scale, double expected) in new[]
                 {
                     (1.0, 40.0), (1.25, 50.0), (1.5, 60.0), (2.0, 80.0), (0.0, 40.0), (-1.0, 40.0),
                 })
            Check.True(Near(PinMath.KeepVisiblePixels(scale), expected),
                $"KeepVisible 物理换算：{scale:0.##} 倍 → {expected}px");

        // 物理像素长度折回 DIP（多选 4 DIP / 抖动 48 DIP 门槛）：100% 1:1，150% 下 72px = 48 DIP。
        Check.Equal(48d, PinMath.DipFromPixels(48, 1), "100%：物理 48px = 48 DIP");
        Check.True(Near(PinMath.DipFromPixels(72, 1.5), 48) && Near(PinMath.DipFromPixels(60, 1.25), 48),
            "125/150%：物理位移折回同一 DIP 距离");
        Check.True(Near(PinMath.DipFromPixels(6, 1.5), 4), "150%：6px 吞掉多选 4 DIP 门槛");

        // 单张物理框：150% 光标在右主屏、96% 在负坐标副屏，分别按所在屏留白 60px / 40px 可见。
        var box = new Rect(500, 300, 800, 600);
        Vector right15 = PinMath.ConstrainGroupMove(new Vector(5000, 5000), new[] { box }, desktop,
            PinMath.KeepVisiblePixels(1.5));
        Check.True(Near(right15.X, 2560 - 60 - 500) && Near(right15.Y, 1440 - 60 - 300),
            "150% 屏拖到右下：左缘贴到「桌面右缘 − 60px」（40 DIP × 1.5）");
        Vector right10 = PinMath.ConstrainGroupMove(new Vector(5000, 5000), new[] { box }, desktop,
            PinMath.KeepVisiblePixels(1.0));
        Check.True(Near(right10.X, 2560 - 40 - 500) && Near(right10.Y, 1440 - 40 - 300),
            "100% 屏拖到右下：左缘贴到「桌面右缘 − 40px」（与原 DIP 行为一致）");

        var leftBox = new Rect(-1500, 0, 600, 400);
        Vector leftClamped = PinMath.ConstrainGroupMove(new Vector(-5000, 0), new[] { leftBox }, desktop,
            PinMath.KeepVisiblePixels(1.0));
        Check.True(Near(leftClamped.X, -980) && Near(leftBox.Left + leftClamped.X + leftBox.Width, -1920 + 40),
            "负坐标副屏拖到最左：右缘贴到「副屏左缘 + 40px」（还露 40px）");

        // 物理框一个在副屏、一个在主屏：物理空间统一，整组共用一个位移、相对位置不变。
        var group = new[] { new Rect(-1500, 100, 400, 300), new Rect(800, 100, 400, 300) };
        double groupOffset = group[1].Left - group[0].Left;
        Vector groupMove = PinMath.ConstrainGroupMove(new Vector(3000, 0), group, desktop, 40);
        Check.True(Near(groupMove.X, 2560 - 40 - 800), "混合 DPI 两屏整组移动：被右屏那张卡住");
        Check.True(Near(group[1].Left + groupMove.X, 2560 - 40) &&
                   Near(group[1].Left + groupMove.X - (group[0].Left + groupMove.X), groupOffset),
            "混合 DPI 两屏整组移动：相对位置不变（左屏那张没被压扁）");

        // 跨屏路径（100% ↔ 150% 光标屏切换）位移始终是「当前物理光标 − 起点物理光标」：
        // 中途夹边不改变基准，回到起点时物理框精确回原位，不累积漂移。
        var startBox = new Rect(100, 200, 700, 500);
        foreach ((double dx, double dy) in new[]
                 {
                     (0.0, 0.0), (300.0, 150.0), (-2400.0, 120.0), (-3450.0, -180.0), (0.0, 0.0),
                 })
        {
            double scale = dx < -2000 ? 1.0 : 1.5;
            double margin = PinMath.KeepVisiblePixels(scale);
            Vector delta = PinMath.ConstrainGroupMove(new Vector(dx, dy), new[] { startBox }, desktop, margin);
            var end = new Rect(startBox.X + delta.X, startBox.Y + delta.Y, startBox.Width, startBox.Height);
            Check.True(end.Right >= desktop.Left + margin - 0.001 && end.Left <= desktop.Right - margin + 0.001 &&
                       end.Bottom >= desktop.Top + margin - 0.001 && end.Top <= desktop.Bottom - margin + 0.001,
                $"跨屏位移（{dx:0},{dy:0}）：至少 margin 宽留在物理桌面内");
            if (dx == 0 && dy == 0)
                Check.Equal(startBox, end, "光标回到起点：物理框精确回原位（跨屏缩放不累积）");
        }
    }

    private static void PhysicalToastStacking()
    {
        // ToastService 现在传物理像素：工作区 = WorkBounds，卡片尺寸 = 实际物理宽高，边距/间距 = DIP × 目标屏缩放。
        foreach (uint dpi in new uint[] { 96, 120, 144, 192 })
        {
            double scale = dpi / 96.0;
            var screen = Screen(0, 0, 1920, 1080, 0, 0, 1920, 1020, dpi);
            Int32Rect workPx = screen.WorkBounds;
            var area = new Rect(workPx.X, workPx.Y, workPx.Width, workPx.Height);
            double margin = ScreenPlacement.ToastMargin * scale;
            double gap = ScreenPlacement.ToastGap * scale;
            var newer = new Size(Math.Round(380 * scale), Math.Round(100 * scale));
            var older = new Size(Math.Round(380 * scale), Math.Round(80 * scale));
            var sizes = new[] { newer, older };

            foreach (ToastPosition position in Enum.GetValues<ToastPosition>())
            {
                List<Point> spots = ScreenPlacement.ToastStack(sizes, position, area, margin, gap);
                Point first = spots[0];
                Point second = spots[1];
                bool top = position is ToastPosition.topLeft or ToastPosition.topCenter or ToastPosition.topRight;
                bool left = position is ToastPosition.bottomLeft or ToastPosition.topLeft;
                bool center = position is ToastPosition.bottomCenter or ToastPosition.topCenter;

                // 边距 = 12×scale（允许 1px 取整差）。
                if (left)
                    Check.True(Near(first.X, workPx.X + margin, 1.0), $"{dpi} DPI {position}：左边距 = 12×scale");
                else if (center)
                    Check.True(Near(first.X + newer.Width / 2, workPx.X + workPx.Width / 2.0, 1.0),
                        $"{dpi} DPI {position}：水平居中");
                else
                    Check.True(Near(first.X + newer.Width, workPx.X + workPx.Width - margin, 1.0),
                        $"{dpi} DPI {position}：右边距 = 12×scale");

                if (top)
                {
                    Check.True(Near(first.Y, workPx.Y + margin, 1.0), $"{dpi} DPI {position}：上边距 = 12×scale");
                    Check.True(Near(second.Y - (first.Y + newer.Height), gap, 1.0),
                        $"{dpi} DPI {position}：旧卡向下堆、间距 = 8×scale");
                }
                else
                {
                    Check.True(Near(first.Y + newer.Height, workPx.Y + workPx.Height - margin, 1.0),
                        $"{dpi} DPI {position}：下边距 = 12×scale");
                    Check.True(Near(first.Y - (second.Y + older.Height), gap, 1.0),
                        $"{dpi} DPI {position}：旧卡向上堆、间距 = 8×scale");
                }
            }
        }

        // 负坐标副屏 + 任务栏换边：工作区从 -1920 开始，物理锚点仍贴该屏工作区。
        var negWork = new Int32Rect(-1920, 40, 1920, 980);
        var negArea = new Rect(negWork.X, negWork.Y, negWork.Width, negWork.Height);
        List<Point> negBr = ScreenPlacement.ToastStack(new[] { new Size(475, 125) },
            ToastPosition.bottomRight, negArea, 12 * 1.25, 8 * 1.25);
        Check.True(Near(negBr[0].X + 475, negWork.X + negWork.Width - 15, 1.0) &&
                   Near(negBr[0].Y + 125, negWork.Y + negWork.Height - 15, 1.0),
            "负坐标副屏 125%：右下物理边距 = 12×1.25");
        List<Point> negTl = ScreenPlacement.ToastStack(new[] { new Size(475, 125) },
            ToastPosition.topLeft, negArea, 12 * 1.25, 8 * 1.25);
        Check.True(Near(negTl[0].X, negWork.X + 15, 1.0) && Near(negTl[0].Y, negWork.Y + 15, 1.0),
            "负坐标副屏 125%：左上物理边距 = 12×1.25");
    }

    private static void ContextMenuPlacement()
    {
        var work = new Int32Rect(0, 0, 1920, 1020);

        // 普通位置：从光标向右下展开。
        Check.Equal(new Int32Rect(100, 120, 240, 300),
            ScreenPlacement.PlaceContextMenuPhysical(work, 100, 120, 240, 300),
            "光标在左上：菜单从光标向右下展开");

        // 右下托盘：越右 / 越下，向左上翻回工作区右下角。
        Int32Rect tray = ScreenPlacement.PlaceContextMenuPhysical(work, 1900, 1000, 240, 320);
        Check.Equal(new Int32Rect(1920 - 240, 1020 - 320, 240, 320), tray,
            "右下托盘：向左上展开贴工作区右下");

        // 负坐标副屏：留在副屏工作区内，不跑回主屏。
        var leftWork = new Int32Rect(-1920, 0, 1920, 1020);
        Int32Rect neg = ScreenPlacement.PlaceContextMenuPhysical(leftWork, -10, 1000, 240, 320);
        Check.Equal(new Int32Rect(-240, 1020 - 320, 240, 320), neg,
            "负坐标副屏右下：整块留在副屏工作区");
        Check.True(neg.X >= leftWork.X && neg.X + neg.Width <= leftWork.X + leftWork.Width &&
                   neg.Y >= leftWork.Y && neg.Y + neg.Height <= leftWork.Y + leftWork.Height,
            "负坐标副屏：菜单矩形完整在副屏工作区内");

        // 菜单大于工作区：贴左上，不产生负宽高 / 越界左上。
        var small = new Int32Rect(0, 0, 500, 400);
        Int32Rect huge = ScreenPlacement.PlaceContextMenuPhysical(small, 250, 200, 800, 600);
        Check.Equal(new Int32Rect(0, 0, 800, 600), huge, "菜单大于工作区：贴左上且尺寸不小于 1");

        // 任务栏换到顶部：工作区 y=40，光标贴近顶部向下展开不越出工作区。
        var topBar = new Int32Rect(0, 40, 1920, 980);
        Int32Rect top = ScreenPlacement.PlaceContextMenuPhysical(topBar, 1910, 1015, 240, 320);
        Check.Equal(new Int32Rect(1920 - 240, 1020 - 320, 240, 320), top,
            "顶部任务栏：越右越下仍夹回工作区右下");
        Int32Rect topEdge = ScreenPlacement.PlaceContextMenuPhysical(topBar, 10, 45, 240, 320);
        Check.Equal(new Int32Rect(10, 45, 240, 320), topEdge,
            "顶部任务栏：工作区从 y=40 起，光标在 45 向下展开不压上沿");
        Int32Rect topClamp = ScreenPlacement.PlaceContextMenuPhysical(topBar, 10, 20, 240, 320);
        Check.Equal(new Int32Rect(10, 40, 240, 320), topClamp,
            "顶部任务栏：光标在工作区上沿之外时夹回 y=40");

        // 任务栏换到左侧：工作区 x=60，光标贴左仍留在工作区内。
        var leftBar = new Int32Rect(60, 0, 1860, 1020);
        Int32Rect left = ScreenPlacement.PlaceContextMenuPhysical(leftBar, 62, 1000, 240, 320);
        Check.Equal(new Int32Rect(62, 1020 - 320, 240, 320), left,
            "左侧任务栏：贴左光标仍完整在工作区内");
        Int32Rect leftOut = ScreenPlacement.PlaceContextMenuPhysical(leftBar, 40, 100, 240, 320);
        Check.Equal(new Int32Rect(60, 100, 240, 320), leftOut,
            "左侧任务栏：光标在工作区外时夹回工作区左缘");

        Check.Equal(new Int32Rect(10, 20, 240, 300),
            ScreenPlacement.ClampPhysical(10, 20, 240, 300, work),
            "物理夹取：已完整在工作区内时位置不变");
    }

    private static void ProcessAwareness()
    {
        int awareness = DpiInitializer.ProcessAwareness();
        Check.True(awareness == 2 || awareness == -1, $"当前进程 DPI 感知 = PerMonitor（实测 {awareness}）");

        string exe = Path.Combine(AppContext.BaseDirectory, "UiHost.exe");
        if (!File.Exists(exe))
        {
            Check.Note("UiHost.exe 不在当前输出目录，跳过清单断言");
            return;
        }

        string manifestText;
        try
        {
            byte[] bytes = File.ReadAllBytes(exe);
            manifestText = Encoding.ASCII.GetString(bytes);
        }
        catch (Exception ex)
        {
            Check.Note("读取 UiHost.exe 清单失败：" + ex.Message);
            return;
        }

        Check.True(manifestText.Contains("level=\"asInvoker\"", StringComparison.Ordinal),
            "UiHost.exe 清单声明 asInvoker");
        Check.False(manifestText.Contains("level=\"requireAdministrator\"", StringComparison.Ordinal),
            "UiHost.exe 清单不是管理员提权");
        if (manifestText.Contains("dpiAware", StringComparison.Ordinal))
        {
            Check.True(manifestText.Contains("PerMonitorV2", StringComparison.Ordinal),
                "UiHost.exe 清单声明 PerMonitorV2");
        }
        else
        {
            Check.Note("UiHost.exe 为剥清单构建（Debug -p:NoWin32Manifest=true），由 DpiBootstrap 入口初始化补设");
        }
    }
}
