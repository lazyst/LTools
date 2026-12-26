using System.IO;
using System.Text;
using System.Windows;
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
        cases.Add(new("screen", "进程 DPI 感知：当前进程 PerMonitorAware，UiHost 清单 asInvoker + PerMonitorV2（若随包构建）", ProcessAwareness));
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
