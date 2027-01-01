using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using LTools.Core.Actions;
using LTools.Native;

namespace LTools.Features.Units.Screen;

/// <summary>在屏幕区域里按容差找一种颜色；找不到就是这一步失败。</summary>
/// <remarks>
/// <para>
/// 坐标一律**物理像素**，与截图 / 找图 / 鼠标注入同一套虚拟桌面坐标系（见 <c>fields/screen-region</c>）。
/// 不给区域时取主屏整块；给了 <c>x / y / width / height</c> 就四个一起给，超出虚拟桌面的部分裁掉。
/// </para>
/// <para>
/// 命中口径与 <c>input</c> 模块的 <c>clickImage</c> / <c>clickText</c> 操作一致：**没找到是这一步失败**
/// （<c>notFound</c>），不是返回 <c>found = false</c> 就算过。要「等它出现」就配 <c>@retry</c> 或外层循环。
/// </para>
/// </remarks>
public sealed class FindColorUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "screen.findColor",
        Name = "找颜色",
        Category = "屏幕",
        Icon = "color",
        Description = "在屏幕区域里找一种颜色，返回第一个命中点与命中点数；找不到就是这一步失败",
        Kind = UnitKind.pure,
        Inputs = new[]
        {
            new InputSpec("color", "颜色", ValueKind.text, Required: true,
                Pickers: PickerKind.variable | PickerKind.color | PickerKind.clear,
                Description: "支持 #RRGGBB 与 RRGGBB；8 位十六进制也可以，透明通道不参与比较"),
            new InputSpec("tolerance", "容差", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(0), Advanced: true,
                Description: "0 = 完全一致；0–255，三个通道的差值都不超过它才算命中"),
            new InputSpec("x", "区域 X", ValueKind.number, InputEditor.number,
                Pickers: PickerKind.variable | PickerKind.point | PickerKind.clear,
                Description: "区域左上角 X（物理像素）；x / y / width / height 四个都不填 = 主屏整块"),
            new InputSpec("y", "区域 Y", ValueKind.number, InputEditor.number,
                Pickers: PickerKind.variable | PickerKind.point | PickerKind.clear,
                Description: "区域左上角 Y（物理像素）；四个区域值要么都不填，要么一起填"),
            new InputSpec("width", "区域宽", ValueKind.number, InputEditor.number,
                Description: "区域宽（物理像素）；超出屏幕的部分按裁剪处理"),
            new InputSpec("height", "区域高", ValueKind.number, InputEditor.number,
                Description: "区域高（物理像素）；超出屏幕的部分按裁剪处理"),
            new InputSpec("step", "采样步长", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(1), Advanced: true,
                Description: "每隔几个像素采一次（1–64）；越大越快，count 也按采样点计"),
        },
        Outputs = new[]
        {
            new OutputSpec("found", "找到", ValueKind.@bool, "colorFound",
                Description: "成功返回时一定是真；找不到颜色是这一步失败，不会给 found = false"),
            new OutputSpec("x", "X", ValueKind.number, "colorX", Description: "第一个命中点的屏幕 X（物理像素）"),
            new OutputSpec("y", "Y", ValueKind.number, "colorY", Description: "第一个命中点的屏幕 Y（物理像素）"),
            new OutputSpec("count", "命中点数", ValueKind.number, "colorCount",
                Description: "按 step 采样命中的点数；step 越大，同一块颜色的计数越小"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        RgbColor color = ColorText.Parse(args.Text("color"));

        int tolerance = (int)Math.Round(args.Number("tolerance"));
        if (tolerance is < 0 or > 255)
            throw ActionErrors.Precondition($"容差要在 0–255 之间（当前 {tolerance}）");

        int step = (int)Math.Round(args.Number("step"));
        if (step is < 1 or > 64)
            throw ActionErrors.Precondition($"采样步长要在 1–64 之间（当前 {step}）");

        var (x, y, width, height) = ResolveRegion(args);
        var (left, top, w, h) = Clip(x, y, width, height);

        var (count, firstX, firstY) = Scan(left, top, w, h, step, color, tolerance);
        if (count == 0)
            throw ActionErrors.NotFound($"区域里没有颜色 {color.Hex}（容差 {tolerance}）");

        ctx.SetOutput("found", Value.FromBool(true));
        ctx.SetOutput("x", Value.FromNumber(firstX));
        ctx.SetOutput("y", Value.FromNumber(firstY));
        ctx.SetOutput("count", Value.FromNumber(count));
    }

    private static (int X, int Y, int Width, int Height) ResolveRegion(StepArgs args)
    {
        bool given = args.Has("x") || args.Has("y") || args.Has("width") || args.Has("height");
        if (!given)
        {
            ScreenGeometry? primary = Screens.All().FirstOrDefault(screen => screen.Primary);
            if (primary is { Width: > 0, Height: > 0 })
                return (primary.Left, primary.Top, primary.Width, primary.Height);

            return (ScreenCapture.VirtualLeft, ScreenCapture.VirtualTop,
                ScreenCapture.VirtualWidth, ScreenCapture.VirtualHeight);
        }

        if (!(args.Has("x") && args.Has("y") && args.Has("width") && args.Has("height")))
            throw ActionErrors.Precondition("区域要四个值一起给：x / y / width / height（都不填 = 主屏整块）");

        return ((int)Math.Round(args.Number("x")), (int)Math.Round(args.Number("y")),
            (int)Math.Round(args.Number("width")), (int)Math.Round(args.Number("height")));
    }

    /// <summary>把区域裁到虚拟桌面内；裁完是空的就报前置条件。</summary>
    private static (int Left, int Top, int Width, int Height) Clip(int x, int y, int width, int height)
    {
        if (width <= 0 || height <= 0)
            throw ActionErrors.Precondition($"区域尺寸要大于 0（当前 {width}×{height}）");

        int screenRight = ScreenCapture.VirtualLeft + ScreenCapture.VirtualWidth;
        int screenBottom = ScreenCapture.VirtualTop + ScreenCapture.VirtualHeight;

        int left = Math.Max(x, ScreenCapture.VirtualLeft);
        int top = Math.Max(y, ScreenCapture.VirtualTop);
        int right = Math.Min(x + width, screenRight);
        int bottom = Math.Min(y + height, screenBottom);
        if (right <= left || bottom <= top)
            throw ActionErrors.Precondition($"区域完全在屏幕外：{x},{y} {width}×{height}");

        return (left, top, right - left, bottom - top);
    }

    /// <summary>截图后按 step 采样比较；返回命中点数与第一个命中点的屏幕坐标。</summary>
    private static (int Count, int X, int Y) Scan(int x, int y, int width, int height,
        int step, RgbColor color, int tolerance)
    {
        using Bitmap bitmap = ScreenCapture.Capture(x, y, width, height);
        BitmapData data = bitmap.LockBits(new Rectangle(0, 0, width, height),
            ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            if (data.Stride <= 0)
                throw ActionErrors.Precondition("截图的像素行方向读不出来（stride ≤ 0）");

            int size = data.Stride * height;
            byte[] pixels = new byte[size];
            Marshal.Copy(data.Scan0, pixels, 0, size);

            int count = 0, firstX = 0, firstY = 0;
            for (int py = 0; py < height; py += step)
            {
                int row = py * data.Stride;
                for (int px = 0; px < width; px += step)
                {
                    int i = row + px * 4;   // 32bppArgb 在内存里是 B G R A
                    if (Math.Abs(pixels[i + 2] - color.R) > tolerance ||
                        Math.Abs(pixels[i + 1] - color.G) > tolerance ||
                        Math.Abs(pixels[i] - color.B) > tolerance) continue;

                    if (count == 0) { firstX = x + px; firstY = y + py; }
                    count++;
                }
            }

            return (count, firstX, firstY);
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }
}
