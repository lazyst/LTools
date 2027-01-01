using System.Drawing;
using System.Drawing.Imaging;
using LTools.Core.Actions;
using LTools.Features.Units.Files;
using LTools.Native;

namespace LTools.Features.Units.Screen;

/// <summary>
/// 截取指定窗口：找到窗口 → <c>PrintWindow</c> 画到位图上 → 裁到 DWM 可见边界 → 存成 png。
/// </summary>
/// <remarks>
/// <para>
/// 与「截图」的区别是**能截被遮挡的窗口**：<c>PrintWindow(PW_RENDERFULLCONTENT)</c> 让窗口自己画一份，
/// 不依赖它在屏幕上的可见性。前台 / 整屏 / 固定区域仍然走 <c>screen.capture</c>。
/// </para>
/// <para>
/// 尺寸：<see cref="ScreenCapture.CaptureWindow"/> 按 <c>GetWindowRect</c> 出图（含不可见的阴影 / 边框），
/// 这里按 <see cref="WindowFinder.GetVisibleBounds"/> 裁掉那圈边距，所以图片尺寸 = 输出的 <c>bounds</c>，
/// 也与 <c>window</c> find 操作的 <c>width / height</c> 一致。
/// </para>
/// <para>找不到窗口直接按 <c>notFound</c> 失败，不返回空图。</para>
/// </remarks>
public sealed class CaptureWindowUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "screen.captureWindow",
        Name = "截取窗口",
        Category = "屏幕",
        Icon = "camera",
        Description = "截取指定窗口存成 png；用 PrintWindow，被别的窗口盖住也能截",
        Kind = UnitKind.pure,
        Inputs = new[]
        {
            new InputSpec("title", "标题包含", ValueKind.text,
                Pickers: PickerKind.variable | PickerKind.window | PickerKind.clear,
                Description: "按包含匹配；留空 = 不按标题过滤，三个条件都留空会失败"),
            new InputSpec("exe", "进程名", ValueKind.text,
                Pickers: PickerKind.variable | PickerKind.process | PickerKind.clear,
                Description: "如 notepad 或 notepad.exe；留空 = 不按进程名过滤"),
            new InputSpec("class", "类名", ValueKind.text,
                Pickers: PickerKind.variable | PickerKind.windowClass | PickerKind.clear,
                Description: "留空 = 不按类名过滤"),
            new InputSpec("target", "保存到", ValueKind.text, InputEditor.file,
                Description: "留空 = cache/screenshots（下次运行开始清空）；一律存成 png，没写 .png 时自动补上"),
            new InputSpec("delayMs", "截图前等待毫秒", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(0), Advanced: true,
                Description: "刚显示 / 刚切换内容的窗口给 100–300；留空 = 不等"),
        },
        Outputs = new[]
        {
            new OutputSpec("path", "图片文件", ValueKind.text, "shot", Description: "截到的 png 路径"),
            new OutputSpec("saved", "已保存", ValueKind.@bool,
                Description: "图片是否写入成功；找不到窗口 / 截不到画面会直接报错，不会返回空图"),
            new OutputSpec("bounds", "可见边界", ValueKind.@object, "windowBounds",
                Description: "窗口可见矩形（物理像素，x/y/w/h）；图片尺寸与它一致"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string title = args.Text("title").Trim();
        string exe = args.Text("exe").Trim();
        string cls = args.Text("class").Trim();
        if (title.Length == 0 && exe.Length == 0 && cls.Length == 0)
            throw new ActionException("截取窗口至少要填「标题包含」「进程名」「类名」之一");

        var query = new WindowQuery(title, cls, exe);
        IntPtr hwnd = WindowFinder.Find(query, out string matched);
        if (hwnd == IntPtr.Zero)
            throw ActionErrors.NotFound($"找不到窗口：{WindowFinder.Describe(query)}");

        int delay = (int)Math.Clamp(args.Has("delayMs") ? args.Number("delayMs") : 0, 0, 10_000);
        if (delay > 0 && !ctx.Wait(delay))
            throw new ActionAbortedException("已停止", userCancelled: true);

        using Bitmap full = Capture(hwnd, matched);
        using Bitmap shot = Cut(full, hwnd, out int x, out int y, out int w, out int h);
        string path = Save(shot, args.Text("target").Trim());

        ctx.SetOutput("path", Value.FromText(path));
        ctx.SetOutput("saved", Value.FromBool(true));
        ctx.SetOutput("bounds", UnitValues.Region(x, y, w, h, path));
    }

    private static Bitmap Capture(IntPtr hwnd, string title)
    {
        try
        {
            return ScreenCapture.CaptureWindow(hwnd);
        }
        catch (InvalidOperationException ex)
        {
            // 查找到截图之间窗口被关掉 / 没有可画尺寸：语义上是「目标不在了」。
            throw ActionErrors.NotFound($"窗口「{title}」已经关闭或没有可截的画面：{ex.Message}", ex);
        }
    }

    /// <summary>把整窗位图裁到可见边界；返回的位图归调用方释放。</summary>
    private static Bitmap Cut(Bitmap full, IntPtr hwnd, out int x, out int y, out int w, out int h)
    {
        var (vx, vy, vw, vh) = WindowFinder.GetVisibleBounds(hwnd);
        if (vw <= 0 || vh <= 0 || !Win32.GetWindowRect(hwnd, out var wr))
        {
            x = y = 0;
            w = full.Width;
            h = full.Height;
            return full.Clone(new Rectangle(0, 0, full.Width, full.Height), full.PixelFormat);
        }

        int ox = vx - wr.Left;
        int oy = vy - wr.Top;
        int x0 = Math.Clamp(ox, 0, full.Width);
        int y0 = Math.Clamp(oy, 0, full.Height);
        int x1 = Math.Clamp(ox + vw, 0, full.Width);
        int y1 = Math.Clamp(oy + vh, 0, full.Height);
        if (x1 <= x0 || y1 <= y0)
        {
            x = wr.Left;
            y = wr.Top;
            w = full.Width;
            h = full.Height;
            return full.Clone(new Rectangle(0, 0, full.Width, full.Height), full.PixelFormat);
        }

        x = wr.Left + x0;
        y = wr.Top + y0;
        w = x1 - x0;
        h = y1 - y0;
        return full.Clone(new Rectangle(x0, y0, w, h), full.PixelFormat);
    }

    private static string Save(Bitmap shot, string target)
    {
        if (target.Length == 0) return ImageLibrary.SaveCapture(shot);

        string path = FileText.Resolve(target, "");
        if (!string.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase))
            path += ".png";
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
        shot.Save(path, ImageFormat.Png);
        return path;
    }
}
