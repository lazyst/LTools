using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using LTools.Core;
using LTools.Native;

namespace LTools.Features.Guide;

/// <summary>抓到的一帧：位图 + 它在屏幕上的物理矩形 + 点击点（<see cref="Mark"/> = 要不要画红圈）。</summary>
/// <remarks>
/// 拖动那一步抓的还是「按下那一刻」的画面，但终点要到抬起才知道，所以
/// <see cref="ToX"/> / <see cref="ToY"/> 是关闭这一步时补进来的（见 <see cref="HasArrow"/>）：
/// 一圈 + 一条带箭头的红线，读者一眼看清「从这儿拖到那儿」。
/// </remarks>
internal sealed record GuideFrame(Bitmap Image, int Left, int Top, double Scale, int X, int Y, bool Mark)
{
    /// <summary>拖动终点（屏幕物理像素）；非拖动为 0。</summary>
    public int ToX { get; init; }

    public int ToY { get; init; }

    /// <summary>要不要在起点之外再画一条到终点的箭头。</summary>
    public bool HasArrow => ToX != 0 || ToY != 0;
}

/// <summary>
/// 操作指南的抓图：**同步只做 BitBlt**（钩子回调里几毫秒），画圈与 PNG 编码留给后台线程。
/// </summary>
/// <remarks>
/// <para>
/// 抓的是「动作发生之前」那一帧，范围是<b>光标所在那块显示器</b>：比整屏干净，
/// 比「只截当前窗口」保真——弹出菜单是独立窗口，只截窗口会把菜单切掉。
/// </para>
/// <para>
/// 红圈画在点击位置上，是给读者看「该点哪儿」的；圈的大小按该屏 DPI 缩放。
/// </para>
/// </remarks>
internal static class GuideShot
{
    /// <summary>在钩子线程同步抓一帧。失败返回 null（这一步就没图，不打断录制）。</summary>
    /// <param name="mark">
    /// 要不要在 (x, y) 画红圈。点击 / 拖动 / 滚轮 / 快捷键传 true（告诉读者该点哪儿）；
    /// 输入那一步是「打完之后」补拍的，没有可点的目标，传 false。
    /// </param>
    public static GuideFrame? Capture(int x, int y, bool mark = true)
    {
        try
        {
            var monitor = Screens.All().FirstOrDefault(s => Contains(s, x, y));
            int left, top, width, height;
            double scale;
            if (monitor != null)
            {
                (left, top, width, height) = (monitor.Left, monitor.Top, monitor.Width, monitor.Height);
                scale = monitor.Scale;
            }
            else
            {
                (left, top) = (ScreenCapture.VirtualLeft, ScreenCapture.VirtualTop);
                (width, height) = (ScreenCapture.VirtualWidth, ScreenCapture.VirtualHeight);
                scale = 1;
            }

            if (width <= 0 || height <= 0) return null;
            return new GuideFrame(ScreenCapture.Capture(left, top, width, height), left, top, scale, x, y, mark);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Guide", $"抓图失败：{ex.Message}");
            return null;
        }
    }

    /// <summary>画红圈并写成 PNG（后台线程调用；调用后这张位图交给它释放）。</summary>
    public static void Save(GuideFrame shot, string path)
    {
        try
        {
            Draw(shot);
            string dir = System.IO.Path.GetDirectoryName(path) ?? "";
            if (dir.Length > 0) System.IO.Directory.CreateDirectory(dir);
            shot.Image.Save(path, ImageFormat.Png);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Guide", $"保存步骤截图失败：{ex.Message}");
        }
        finally
        {
            shot.Image.Dispose();
        }
    }

    private static void Draw(GuideFrame shot)
    {
        if (!shot.Mark) return;

        float cx = shot.X - shot.Left;
        float cy = shot.Y - shot.Top;
        float radius = (float)(26 * shot.Scale);

        using var g = Graphics.FromImage(shot.Image);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        // 先画箭头（起点的圈随后盖住线头，看着是「从圈里出来」）
        if (shot.HasArrow) Arrow(g, shot, cx, cy, radius);

        // 先白后红：深色界面上红圈也能看清，浅色界面上白边不明显。
        using var halo = new Pen(Color.FromArgb(210, 255, 255, 255), (float)(7 * shot.Scale));
        g.DrawEllipse(halo, cx - radius, cy - radius, radius * 2, radius * 2);

        using var ring = new Pen(Color.FromArgb(255, 59, 48), (float)(3.5 * shot.Scale));
        g.DrawEllipse(ring, cx - radius, cy - radius, radius * 2, radius * 2);

        float dot = (float)(4 * shot.Scale);
        using var brush = new SolidBrush(Color.FromArgb(255, 59, 48));
        g.FillEllipse(brush, cx - dot, cy - dot, dot * 2, dot * 2);
    }

    /// <summary>拖动：从起点圈画一条带箭头的红线到终点（终点出画面时贴到边上，方向仍看得出来）。</summary>
    private static void Arrow(Graphics g, GuideFrame shot, float cx, float cy, float radius)
    {
        float inset = (float)(18 * shot.Scale);
        float ex = Math.Clamp(shot.ToX - shot.Left, inset, Math.Max(inset, shot.Image.Width - inset));
        float ey = Math.Clamp(shot.ToY - shot.Top, inset, Math.Max(inset, shot.Image.Height - inset));

        float dx = ex - cx;
        float dy = ey - cy;
        float length = MathF.Sqrt(dx * dx + dy * dy);
        if (length <= radius * 1.2f) return;   // 拖得太短，圈本身就说明了一切
        dx /= length;
        dy /= length;

        float x1 = cx + dx * radius;
        float y1 = cy + dy * radius;
        float x2 = ex - dx * radius * 0.4f;
        float y2 = ey - dy * radius * 0.4f;

        using var halo = new Pen(Color.FromArgb(210, 255, 255, 255), (float)(7 * shot.Scale))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
        };
        using var pen = new Pen(Color.FromArgb(255, 59, 48), (float)(3.5 * shot.Scale))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
        };
        g.DrawLine(halo, x1, y1, x2, y2);
        g.DrawLine(pen, x1, y1, x2, y2);

        // 箭头两撇从终点往回画（±26°），白边 + 红芯
        float head = (float)(15 * shot.Scale);
        double back = Math.Atan2(dy, dx) + Math.PI;
        for (int side = -1; side <= 1; side += 2)
        {
            double angle = back + side * Math.PI / 7;
            float tipX = x2 + (float)(Math.Cos(angle) * head);
            float tipY = y2 + (float)(Math.Sin(angle) * head);
            g.DrawLine(halo, x2, y2, tipX, tipY);
            g.DrawLine(pen, x2, y2, tipX, tipY);
        }
    }

    private static bool Contains(ScreenGeometry s, int x, int y) =>
        x >= s.Left && x < s.Left + s.Width && y >= s.Top && y < s.Top + s.Height;
}
