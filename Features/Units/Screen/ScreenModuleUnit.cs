using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Link;
using LTools.Features;
using LTools.Features.CapturePro;
using LTools.Features.Units.Files;
using LTools.Native;
using LTools.Views;

namespace LTools.Features.Units.Screen;

/// <summary>
/// 屏幕模块（<c>screen</c>）：截图 / 截取窗口 / 找色 / 找图 / 找字 / OCR / 取色 / 取点 /
/// 取像素颜色 / 显示器 / 表格识别 / 等待区域变化。
/// </summary>
public sealed partial class ScreenModuleUnit : IStepUnit, IValidatingUnit
{
    private static readonly ActionErrorKind[] ScreenFailures =
    {
        ActionErrorKind.unknown, ActionErrorKind.notFound, ActionErrorKind.precondition, ActionErrorKind.timeout,
    };

    private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> CaptureHumanWhen =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["mode"] = new[] { "interactive", "" },
        };

    private static OperationSpec Op(string key, string label, string[] inputs, string[] outputs,
        bool probeable, string description, string example, params string[] keywords) => new(
        key, label, inputs, outputs, UnitKind.pure, RequiresHuman: false, ScreenFailures, probeable,
        keywords.Length > 0 ? keywords : new[] { label, key }, description, example);

    private static OperationSpec HumanOp(string key, string label, string[] inputs, string[] outputs,
        string description, string example, params string[] keywords) => new(
        key, label, inputs, outputs, UnitKind.pure, RequiresHuman: true, ScreenFailures, Probeable: false,
        keywords.Length > 0 ? keywords : new[] { label, key }, description, example);

    public UnitSpec Spec { get; } = new()
    {
        Key = "screen",
        Name = "屏幕",
        Category = "屏幕与图片",
        Icon = "camera",
        Description = "截图 / 截取窗口 / 找色 / 找图 / 找字 / OCR / 取色 / 取点 / 取像素颜色 / 显示器 / " +
                      "表格识别 / 等待区域变化；全部操作都是取值单元，可内联在参数里",
        Kind = UnitKind.pure,
        DefaultOperation = "info",
        Operations = new[]
        {
            new OperationSpec("capture", "截图",
                new[] { "mode", "rect" },
                new[] { "x", "y", "w", "h", "file", "found", "value" },
                UnitKind.pure, RequiresHuman: false, ScreenFailures, Probeable: false,
                new[] { "截图", "capture", "screenshot", "屏幕截图" },
                "取一张屏幕截图存成 png；交互框选取消时 found = false，不报错",
                "{\"name\":\"截取整个屏幕\",\"steps\":[{\"unit\":\"screen\",\"in\":{\"operation\":\"capture\",\"mode\":\"screen\"}}]}",
                CaptureHumanWhen),
            Op("captureWindow", "截取窗口",
                new[] { "title", "exe", "class", "target", "delayMs" },
                new[] { "path", "saved", "bounds" },
                false,
                "截取指定窗口存成 png；用 PrintWindow，被别的窗口盖住也能截",
                "{\"name\":\"截取记事本\",\"steps\":[{\"unit\":\"screen\",\"in\":{\"operation\":\"captureWindow\",\"title\":\"记事本\"}}]}",
                "截取窗口", "captureWindow", "截窗"),
            Op("findColor", "找颜色",
                new[] { "color", "tolerance", "x", "y", "width", "height", "step" },
                new[] { "found", "x", "y", "count" },
                false,
                "在屏幕区域里找一种颜色，返回第一个命中点与命中点数；找不到就是这一步失败",
                "{\"name\":\"找白色\",\"steps\":[{\"unit\":\"screen\",\"in\":{\"operation\":\"findColor\",\"color\":\"#FFFFFF\"}}]}",
                "找颜色", "找色", "findColor", "find color"),
            Op("findImage", "找图",
                new[] { "image", "region", "rect", "all", "limit", "order", "minScore", "gone", "untilFound", "timeoutMs", "intervalMs" },
                new[] { "x", "y", "score", "found", "done", "count", "list", "value" },
                true,
                "在区域里匹配模板图，返回中心与相似度；没找到 found = false",
                "{\"name\":\"找按钮\",\"steps\":[{\"unit\":\"screen\",\"in\":{\"operation\":\"findImage\",\"image\":\"files/button.png\",\"region\":\"screen\"}}]}",
                "找图", "findImage", "find image", "模板匹配"),
            Op("findText", "找文字",
                new[] { "text", "region", "rect", "all", "limit", "match", "engine", "gone", "untilFound", "timeoutMs", "intervalMs" },
                new[] { "text", "x", "y", "found", "done", "count", "list", "value" },
                true,
                "在区域里找指定的文字，返回命中中心；没找到只是 found = false",
                "{\"name\":\"找确定\",\"steps\":[{\"unit\":\"screen\",\"in\":{\"operation\":\"findText\",\"text\":\"确定\"}}]}",
                "找文字", "找字", "findText", "find text"),
            Op("ocr", "文字识别",
                new[] { "source", "image", "rect", "engine" },
                new[] { "text", "found", "value" },
                true,
                "识别文字（系统 OCR 或 PP-OCRv6）：图片来自「截图」或文件，也可以直接识别屏幕上的一块区域",
                "{\"name\":\"识别截图\",\"steps\":[{\"unit\":\"screen\",\"in\":{\"operation\":\"ocr\",\"source\":\"image\",\"image\":\"files/shot.png\"}}]}",
                "文字识别", "识字", "OCR", "识别文字"),
            HumanOp("pickColor", "屏幕取色", Array.Empty<string>(),
                new[] { "color", "x", "y", "found", "value" },
                "弹一次取色遮罩，输出用户点的那一处的颜色（#RRGGBB）与坐标；取消时 found = false，不报错",
                "{\"name\":\"屏幕取色\",\"steps\":[{\"unit\":\"screen\",\"in\":{\"operation\":\"pickColor\"}}]}",
                "屏幕取色", "取色器", "pickColor"),
            HumanOp("pickPoint", "屏幕取点", new[] { "hint" },
                new[] { "x", "y", "found", "value" },
                "弹一次取点遮罩，把用户点的那一处坐标作为 x / y 输出；取消时 found = false，不报错",
                "{\"name\":\"屏幕取点\",\"steps\":[{\"unit\":\"screen\",\"in\":{\"operation\":\"pickPoint\"}}]}",
                "屏幕取点", "取点", "pickPoint"),
            Op("pixel", "取像素颜色",
                new[] { "x", "y" },
                new[] { "color", "r", "g", "b", "value" },
                true,
                "读取虚拟桌面物理坐标处像素的颜色（#RRGGBB）",
                "{\"name\":\"取像素颜色\",\"steps\":[{\"unit\":\"screen\",\"in\":{\"operation\":\"pixel\",\"x\":100,\"y\":100}}]}",
                "取像素颜色", "取色", "拾色", "pixel color"),
            Op("info", "显示器",
                new[] { "index" },
                new[] { "list", "count" },
                false,
                "列出每块显示器的边界、工作区与 DPI（物理像素）；给点击 / 截图算坐标用",
                "{\"name\":\"列显示器\",\"steps\":[{\"unit\":\"screen\",\"in\":{\"operation\":\"info\"}}]}",
                "显示器", "屏幕信息", "monitor"),
            Op("table", "表格识别",
                new[] { "source", "image", "rect", "engine", "detect", "format" },
                new[] { "rows", "columns", "rowCount", "merges", "text", "found" },
                true,
                "把表格读成行与列：有表格线的按线、没有的按文字位置聚类；合并单元格只填左上角，跨度见「合并单元格」输出",
                "{\"name\":\"识别表格\",\"steps\":[{\"unit\":\"screen\",\"in\":{\"operation\":\"table\",\"source\":\"image\",\"image\":\"files/table.png\"}}]}",
                "表格识别", "table ocr", "屏幕表格"),
            Op("waitChange", "等待区域变化",
                new[] { "region", "rect", "timeoutMs", "threshold", "intervalMs", "tolerance" },
                new[] { "changed", "diff", "elapsed", "value" },
                false,
                "区域内像素变化超过阈值就继续；超时返回 changed = false，不是失败",
                "{\"name\":\"等屏幕变化\",\"steps\":[{\"unit\":\"screen\",\"in\":{\"operation\":\"waitChange\",\"region\":\"screen\",\"timeoutMs\":1000}}]}",
                "等待区域变化", "等变化", "waitChange"),
        },
        Inputs = ScreenInputs.All(),
        Outputs = new[]
        {
            new OutputSpec("x", "X", ValueKind.number, "screenX", Description: "截图左上角 / 命中中心 / 取点 / 像素的屏幕 X（物理像素）"),
            new OutputSpec("y", "Y", ValueKind.number, "screenY", Description: "截图左上角 / 命中中心 / 取点 / 像素的屏幕 Y（物理像素）"),
            new OutputSpec("w", "宽", ValueKind.number, "shotW", Description: "截图宽度"),
            new OutputSpec("h", "高", ValueKind.number, "shotH", Description: "截图高度"),
            new OutputSpec("file", "图片文件", ValueKind.text, "shot", Description: "截图的 png 路径，可交给「文字识别」「用默认程序打开文件」或剪贴板"),
            new OutputSpec("found", "找到 / 取到", ValueKind.@bool, "screenFound", Description: "是否取到 / 命中 / 识别到；找图找字没找到不算错误"),
            new OutputSpec("value", "完整结果", ValueKind.@object, "screenValue", Description: "整步结果（含以上各项），一般不需要，除非要整体传给子动作或打印调试"),
            new OutputSpec("path", "图片文件", ValueKind.text, "shot", Description: "截到的 png 路径"),
            new OutputSpec("saved", "已保存", ValueKind.@bool, Description: "图片是否写入成功；找不到窗口 / 截不到画面会直接报错，不会返回空图"),
            new OutputSpec("bounds", "可见边界", ValueKind.@object, "windowBounds", Description: "窗口可见矩形（物理像素，x/y/w/h）；图片尺寸与它一致"),
            new OutputSpec("count", "数量", ValueKind.number, "screenCount", Description: "命中点数 / 命中个数 / 显示器数量"),
            new OutputSpec("score", "相似度", ValueKind.number, "matchScore", Description: "最高相似度（0–1）"),
            new OutputSpec("done", "等到了", ValueKind.@bool, "screenDone", Description: "有没有等到你要的状态：等出现时同 found；等消失时相反"),
            new OutputSpec("list", "列表", ValueKind.list, "screenList", Description: "命中列表（找图 / 找字）或显示器列表"),
            new OutputSpec("text", "文字", ValueKind.text, "screenText", Description: "找字命中的文字 / 识别出的整段文字 / 表格文本"),
            new OutputSpec("color", "颜色", ValueKind.text, Description: "取到的颜色，形如 #RRGGBB"),
            new OutputSpec("r", "红", ValueKind.number, Description: "红色分量（0–255）"),
            new OutputSpec("g", "绿", ValueKind.number, Description: "绿色分量（0–255）"),
            new OutputSpec("b", "蓝", ValueKind.number, Description: "蓝色分量（0–255）"),
            new OutputSpec("rows", "行", ValueKind.list, "rows", Description: "每行一个列表，空格子是空串；合并单元格只在左上角有值"),
            new OutputSpec("columns", "列数", ValueKind.number, "columns"),
            new OutputSpec("rowCount", "行数", ValueKind.number, "rowCount"),
            new OutputSpec("merges", "合并单元格", ValueKind.list, "merges", Description: "每项 {row, col, rowSpan, colSpan}，行列从 0 开始；没有合并时是空列表"),
            new OutputSpec("changed", "变化了", ValueKind.@bool, "areaChanged", Description: "有没有等到变化；超时为假，不是错误"),
            new OutputSpec("diff", "变化比例", ValueKind.number, "areaDiff", Description: "最后这次比较的变化百分比（0–100），超时也能看还差多少"),
            new OutputSpec("elapsed", "等了多久", ValueKind.number, "waitElapsed", Description: "从进入这一步到变化（或超时）的毫秒数"),
        },
    };

    void IValidatingUnit.ValidateStep(StepValidationContext ctx)
    {
        string? literal = ProgramWalker.LiteralText(ctx.Step, "operation");
        if (literal == null) return;
        string op = (literal.Length == 0 ? Spec.DefaultOperation ?? "" : literal).Trim().ToLowerInvariant();
        if (op != "pixel") return;

        foreach (string key in new[] { "x", "y" })
        {
            if (!ctx.Step.In.TryGetValue(key, out StepArg? arg))
                ctx.Error(key, $"取像素颜色缺少必填参数「{key}」");
            else if (arg.IsEmpty)
                ctx.Error(key, $"取像素颜色必填参数「{key}」还是空的");
        }
    }

    public void Execute(StepContext ctx, StepArgs args)
    {
        string raw = args.Text("operation").Trim();
        string op = Spec.Operation(raw)?.Key ?? raw;
        switch (op)
        {
            case "capture": ExecuteCapture(ctx, args); break;
            case "captureWindow": ExecuteCaptureWindow(ctx, args); break;
            case "findColor": ExecuteFindColor(ctx, args); break;
            case "findImage": ExecuteFindImage(ctx, args); break;
            case "findText": ExecuteFindText(ctx, args); break;
            case "ocr": ExecuteOcr(ctx, args); break;
            case "pickColor": ExecutePickColor(ctx, args); break;
            case "pickPoint": ExecutePickPoint(ctx, args); break;
            case "pixel": ExecutePixel(ctx, args); break;
            case "info": ExecuteInfo(ctx, args); break;
            case "table": ExecuteTable(ctx, args); break;
            case "waitChange": ExecuteWaitChange(ctx, args); break;
            default: throw new ActionException($"未知屏幕操作：{raw}");
        }
    }

    // ============ 截图 / 截取窗口 ============

    private static void ExecuteCapture(StepContext ctx, StepArgs args)
    {
        ScreenshotMode mode = ParseMode(args.Text("mode"));

        var probe = new Probe
        {
            Kind = ProbeKind.screenshot,
            ScreenshotMode = mode,
            ScreenshotRect = args.Text("rect").Trim(),
        };

        var value = ProbeContext.Evaluate(ctx, legacy => ScreenshotProbe.Run(probe, legacy));

        int x = (int)MemberNumber(value, "x");
        int y = (int)MemberNumber(value, "y");
        int w = (int)MemberNumber(value, "w");
        int h = (int)MemberNumber(value, "h");
        string file = UnitValues.Member(value, "file")?.AsText() ?? "";
        bool found = UnitValues.Member(value, "found")?.AsBool() ?? false;

        ctx.SetOutput("x", Value.FromNumber(x));
        ctx.SetOutput("y", Value.FromNumber(y));
        ctx.SetOutput("w", Value.FromNumber(w));
        ctx.SetOutput("h", Value.FromNumber(h));
        ctx.SetOutput("file", Value.FromText(file));
        ctx.SetOutput("found", Value.FromBool(found));
        ctx.SetOutput("value", found
            ? UnitValues.Region(x, y, w, h, file)
            : UnitValues.NotFound());
    }

    private static ScreenshotMode ParseMode(string text) => (text ?? "").Trim().ToLowerInvariant() switch
    {
        "" or "interactive" => ScreenshotMode.interactive,
        "foreground" => ScreenshotMode.foreground,
        "screen" => ScreenshotMode.screen,
        "rect" => ScreenshotMode.rect,
        _ => throw new ActionException($"截图方式只能是 interactive / foreground / screen / rect（当前 {text}）"),
    };

    private static double MemberNumber(Value value, string name)
    {
        var member = UnitValues.Member(value, name);
        if (member == null) return 0;
        try { return member.AsNumber(); }
        catch (ActionException) { return 0; }
    }

    private static void ExecuteCaptureWindow(StepContext ctx, StepArgs args)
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

        using Bitmap full = CaptureWindowBitmap(hwnd, matched);
        using Bitmap shot = CutWindow(full, hwnd, out int x, out int y, out int w, out int h);
        string path = SaveWindowShot(shot, args.Text("target").Trim());

        ctx.SetOutput("path", Value.FromText(path));
        ctx.SetOutput("saved", Value.FromBool(true));
        ctx.SetOutput("bounds", UnitValues.Region(x, y, w, h, path));
    }

    private static Bitmap CaptureWindowBitmap(IntPtr hwnd, string title)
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
    private static Bitmap CutWindow(Bitmap full, IntPtr hwnd, out int x, out int y, out int w, out int h)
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

    private static string SaveWindowShot(Bitmap shot, string target)
    {
        if (target.Length == 0) return ImageLibrary.SaveCapture(shot);

        string path = FileText.Resolve(target, "");
        if (!string.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase))
            path += ".png";
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
        shot.Save(path, ImageFormat.Png);
        return path;
    }

    // ============ 找颜色 / 找图 / 找文字 / OCR / 表格 ============

    private static void ExecuteFindColor(StepContext ctx, StepArgs args)
    {
        RgbColor color = ColorText.Parse(args.Text("color"));

        int tolerance = (int)Math.Round(args.Number("tolerance"));
        if (tolerance is < 0 or > 255)
            throw ActionErrors.Precondition($"容差要在 0–255 之间（当前 {tolerance}）");

        int step = (int)Math.Round(args.Number("step"));
        if (step is < 1 or > 64)
            throw ActionErrors.Precondition($"采样步长要在 1–64 之间（当前 {step}）");

        var (x, y, width, height) = ResolveColorRegion(args);
        var (left, top, w, h) = ClipColorRegion(x, y, width, height);

        var (count, firstX, firstY) = ScanColor(left, top, w, h, step, color, tolerance);
        if (count == 0)
            throw ActionErrors.NotFound($"区域里没有颜色 {color.Hex}（容差 {tolerance}）");

        ctx.SetOutput("found", Value.FromBool(true));
        ctx.SetOutput("x", Value.FromNumber(firstX));
        ctx.SetOutput("y", Value.FromNumber(firstY));
        ctx.SetOutput("count", Value.FromNumber(count));
    }

    private static (int X, int Y, int Width, int Height) ResolveColorRegion(StepArgs args)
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
    private static (int Left, int Top, int Width, int Height) ClipColorRegion(int x, int y, int width, int height)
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
    private static (int Count, int X, int Y) ScanColor(int x, int y, int width, int height,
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

    private static void ExecuteFindImage(StepContext ctx, StepArgs args)
    {
        string image = ScreenArgs.ImagePath(args);
        if (image.Length == 0) throw new ActionException("找图没有指定模板图");

        bool all = args.Has("all") && args.Bool("all");
        bool gone = args.Has("gone") && args.Bool("gone");
        // 等它消失时「找全部」没有意义：只要一个都没了就算达成。
        if (gone) all = false;
        int limit = all ? (int)Math.Clamp(args.Number("limit"), 1, ImageProbe.MaxHits) : 1;
        bool byScore = string.Equals(args.Text("order").Trim(), "score", StringComparison.OrdinalIgnoreCase);

        var probe = ScreenArgs.BuildProbe(
            args, ScreenArgs.ParseRegion(args.Text("region")), ScreenArgs.ParseRect(args));
        probe.Image = image;

        ImageProbeResult result = ProbeContext.Run(ctx, run => all
            ? ImageProbe.RunAll(probe, run, limit)
            : ImageProbe.RunSingle(probe, run));

        IReadOnlyList<ImageHit> hits = result.Hits;
        if (all)
        {
            hits = byScore
                ? hits.OrderByDescending(h => h.Score).ToList()
                : hits.OrderBy(h => h.Y).ThenBy(h => h.X).ToList();
        }

        ImageHit? first = hits.Count > 0 ? hits[0] : null;
        int x = first?.X ?? 0;
        int y = first?.Y ?? 0;
        double score = first?.Score ?? result.BestScore;
        bool found = hits.Count > 0;
        bool done = WaitMode.Satisfied(found, gone);

        ctx.SetOutput("x", Value.FromNumber(x));
        ctx.SetOutput("y", Value.FromNumber(y));
        ctx.SetOutput("score", Value.FromNumber(score));
        ctx.SetOutput("found", Value.FromBool(found));
        ctx.SetOutput("done", Value.FromBool(done));
        ctx.SetOutput("count", Value.FromNumber(hits.Count));
        ctx.SetOutput("list", Value.FromList(
            hits.Select(h => UnitValues.Match(h.X, h.Y, h.Score, h.W, h.H))));
        ctx.SetOutput("value", hits.Count > 0
            ? Value.Object(
                ("text", Value.FromText($"{x},{y}")),
                ("x", Value.FromNumber(x)),
                ("y", Value.FromNumber(y)),
                ("score", Value.FromNumber(score)),
                ("found", Value.FromBool(true)),
                ("done", Value.FromBool(done)),
                ("count", Value.FromNumber(hits.Count)),
                ("list", Value.FromList(hits.Select(h =>
                    UnitValues.Match(h.X, h.Y, h.Score, h.W, h.H)))))
            : Value.Object(
                ("text", Value.FromText("")),
                ("found", Value.FromBool(false)),
                ("done", Value.FromBool(done)),
                ("score", Value.FromNumber(result.BestScore)),
                ("count", Value.FromNumber(0)),
                ("list", Value.FromList())));
    }

    private static void ExecuteFindText(StepContext ctx, StepArgs args)
    {
        string needle = args.Text("text").Trim();
        if (needle.Length == 0) throw new ActionException("找文字没有指定要找的文字");

        bool all = args.Has("all") && args.Bool("all");
        int limit = all ? (int)Math.Clamp(args.Number("limit"), 1, TextLocator.MaxHits) : 1;
        bool exact = string.Equals(args.Text("match").Trim(), "exact", StringComparison.OrdinalIgnoreCase);

        ImageRegion region = ScreenArgs.ParseRegion(args.Text("region"));
        int[]? rect = ScreenArgs.ParseRect(args);
        string engine = args.Text("engine").Trim();
        int timeoutMs = Timeouts.FromArgs(args);
        int intervalMs = (int)Math.Clamp(PerOpDefault(args, "intervalMs", 300), 50, 5_000);
        bool gone = args.Has("gone") && args.Bool("gone");

        TextLookup lookup = ProbeContext.Run(ctx, run => TextLocator.LocateAll(
            needle, region, rect, engine, timeoutMs, intervalMs, exact, limit, run, gone));

        TextHit? first = lookup.Hits.Count > 0 ? lookup.Hits[0] : null;
        string text = first?.Text ?? "";
        int x = first?.X ?? 0;
        int y = first?.Y ?? 0;
        bool found = lookup.Hits.Count > 0;
        bool done = WaitMode.Satisfied(found, gone);

        ctx.SetOutput("text", Value.FromText(text));
        ctx.SetOutput("x", Value.FromNumber(x));
        ctx.SetOutput("y", Value.FromNumber(y));
        ctx.SetOutput("found", Value.FromBool(found));
        ctx.SetOutput("done", Value.FromBool(done));
        ctx.SetOutput("count", Value.FromNumber(lookup.Hits.Count));
        ctx.SetOutput("list", Value.FromList(
            lookup.Hits.Select(h => UnitValues.TextHit(h.X, h.Y, h.W, h.H, h.Text))));
        ctx.SetOutput("value", found
            ? Value.Object(
                ("text", Value.FromText(text)),
                ("number", Value.FromNumber(0)),
                ("x", Value.FromNumber(x)),
                ("y", Value.FromNumber(y)),
                ("found", Value.FromBool(true)),
                ("done", Value.FromBool(done)),
                ("count", Value.FromNumber(lookup.Hits.Count)),
                ("list", Value.FromList(lookup.Hits.Select(h =>
                    UnitValues.TextHit(h.X, h.Y, h.W, h.H, h.Text)))))
            : Value.Object(
                ("text", Value.FromText("")),
                ("found", Value.FromBool(false)),
                ("done", Value.FromBool(done)),
                ("count", Value.FromNumber(0)),
                ("list", Value.FromList())));
    }

    private static void ExecuteOcr(StepContext ctx, StepArgs args)
    {
        string source = args.Text("source").Trim().ToLowerInvariant();
        if (source.Length == 0) source = "image";

        Value value;
        if (source == "image")
        {
            value = RecognizeImageText(ctx, args);
        }
        else
        {
            // 现截一块屏幕区域（区域语义 / 指示器收起与「表格识别」共用一份实现）
            using Bitmap bitmap = ScreenBitmap.Capture(ctx, args, source);
            value = UnitValues.FromVarValue(OcrProbe.RecognizeImage(bitmap, args.Text("engine").Trim()));
        }

        string text = UnitValues.Member(value, "text")?.AsText() ?? "";
        bool found = UnitValues.Member(value, "found")?.AsBool() ?? false;

        ctx.SetOutput("text", Value.FromText(text));
        ctx.SetOutput("found", Value.FromBool(found));
        ctx.SetOutput("value", Value.Object(
            ("text", Value.FromText(text)),
            ("found", Value.FromBool(found))));
    }

    private static Value RecognizeImageText(StepContext ctx, StepArgs args)
    {
        string image = ScreenArgs.ImagePath(args);
        if (image.Length == 0)
            throw new ActionException(
                "文字识别没有指定图片：先用「截图」取一张图，再把它的变量填进来；" +
                "也可以把「图片来源」切成前台窗口 / 整个屏幕 / 固定区域，运行时直接截取");

        var probe = new Probe
        {
            Kind = ProbeKind.ocr,
            OcrImage = image,
            OcrEngine = args.Text("engine").Trim(),
        };

        return ProbeContext.Evaluate(ctx, legacy => OcrProbe.Run(probe, legacy));
    }

    private static void ExecuteTable(StepContext ctx, StepArgs args)
    {
        string source = args.Text("source").Trim().ToLowerInvariant();
        if (source.Length == 0) source = "image";

        string format = args.Text("format").Trim().ToLowerInvariant();
        if (format.Length == 0) format = "tsv";

        using Bitmap bitmap = ScreenBitmap.Load(ctx, args, source);

        TableReadResult result = TableReader.Read(bitmap, args.Text("engine").Trim(), args.Text("detect").Trim());
        TableDocument table = result.Table;
        bool found = result.Found;

        ctx.SetOutput("rows", found ? TableRows(table, ctx) : Value.FromList());
        ctx.SetOutput("columns", Value.FromNumber(found ? table.ColumnCount : 0));
        ctx.SetOutput("rowCount", Value.FromNumber(found ? table.RowCount : 0));
        ctx.SetOutput("merges", found ? TableMerges(table, ctx) : Value.FromList());
        ctx.SetOutput("text", Value.FromText(found ? FormatTable(table, format) : ""));
        ctx.SetOutput("found", Value.FromBool(found));
    }

    /// <summary>二维列表：只写锚点（合并格覆盖的位置留空串）。</summary>
    private static Value TableRows(TableDocument table, StepContext ctx)
    {
        var rows = new List<Value>(table.RowCount);
        for (int row = 0; row < table.RowCount; row++)
        {
            ctx.EnterIteration();
            var cells = new List<Value>(table.ColumnCount);
            for (int column = 0; column < table.ColumnCount; column++)
                cells.Add(Value.FromText(table.IsAnchor(row, column) ? table.CellText(row, column) : ""));
            rows.Add(Value.FromList(cells));
        }

        return Value.FromList(rows);
    }

    /// <summary>合并单元格清单：<c>{row, col, rowSpan, colSpan}</c>（只列跨行 / 跨列的）。</summary>
    private static Value TableMerges(TableDocument table, StepContext ctx)
    {
        var list = new List<Value>();
        for (int row = 0; row < table.RowCount; row++)
        {
            ctx.EnterIteration();
            for (int column = 0; column < table.ColumnCount; column++)
            {
                if (!table.IsAnchor(row, column)) continue;

                TableRange span = table.SpanRangeAt(row, column);
                if (!span.IsValid || (span.RowCount <= 1 && span.ColumnCount <= 1)) continue;

                list.Add(Value.Object(
                    ("row", Value.FromNumber(span.Top)),
                    ("col", Value.FromNumber(span.Left)),
                    ("rowSpan", Value.FromNumber(span.RowCount)),
                    ("colSpan", Value.FromNumber(span.ColumnCount))));
            }
        }

        return Value.FromList(list);
    }

    private static string FormatTable(TableDocument table, string format) => format switch
    {
        "markdown" => table.ToMarkdown(),
        "html" => table.ToHtml(),
        "csv" => table.ToCsv(),
        "json" => table.ToJson(),
        _ => table.ToTsv(),
    };

    // ============ 取色 / 取点 / 像素 / 显示器 ============

    private static void ExecutePickColor(StepContext ctx, StepArgs args)
    {
        var app = Application.Current ?? throw ActionErrors.Precondition("界面未初始化，无法在屏幕上取色");

        using var _ = RecordingIndicatorWindow.SuppressForCapture();
        using var suppressed = ToastService.SuppressForCapture();

        // 界面归宿主：转过去弹遮罩；没连上再本地弹（与取点同一条降级路径）。
        UiPickPointReply? remote = UiBridge.TryPickColor(ctx.Token);
        bool ok;
        string color;
        int x;
        int y;
        if (remote != null)
        {
            ok = remote.Ok;
            color = remote.Color;
            x = remote.X;
            y = remote.Y;
        }
        else
        {
            (ok, color, x, y) = app.Dispatcher.Invoke(() =>
            {
                Window? owner = app.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? app.MainWindow;
                bool picked = ScreenPicker.TryPickColor(owner, out string hex, out int px, out int py);
                return (picked, hex, px, py);
            });
        }

        if (!ok)
        {
            AppLog.Info("PickColor", "屏幕取色：用户取消");
            ctx.SetOutput("color", Value.FromText(""));
            ctx.SetOutput("x", Value.FromNumber(0));
            ctx.SetOutput("y", Value.FromNumber(0));
            ctx.SetOutput("found", Value.FromBool(false));
            ctx.SetOutput("value", UnitValues.NotFound());
            return;
        }

        AppLog.Info("PickColor", $"屏幕取色：{color} @ {x},{y}");
        ctx.SetOutput("color", Value.FromText(color));
        ctx.SetOutput("x", Value.FromNumber(x));
        ctx.SetOutput("y", Value.FromNumber(y));
        ctx.SetOutput("found", Value.FromBool(true));
        ctx.SetOutput("value", Value.Object(
            ("color", Value.FromText(color)),
            ("x", Value.FromNumber(x)),
            ("y", Value.FromNumber(y))));
    }

    private static void ExecutePickPoint(StepContext ctx, StepArgs args)
    {
        var app = Application.Current ?? throw new ActionException("界面未初始化，无法在屏幕上取点");
        string hint = args.Text("hint").Trim();

        // 自动化指示器是置顶窗口，会被拍进取点画面：取点前收起，结束再恢复。
        using var _ = RecordingIndicatorWindow.SuppressForCapture();
        using var suppressed = ToastService.SuppressForCapture();
        // 界面归宿主：转过去弹遮罩；没连上再本地弹（体验降级，不卡流程）。
        UiPickPointReply? remote = UiBridge.TryPickPoint(hint, ctx.Token);
        bool ok;
        int x;
        int y;
        if (remote != null)
        {
            ok = remote.Ok;
            x = remote.X;
            y = remote.Y;
        }
        else
        {
            (ok, x, y) = app.Dispatcher.Invoke(() =>
            {
                // owner 必须在 UI 线程上找：Application.Windows 属于 UI 线程。
                Window? owner = app.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? app.MainWindow;
                bool picked = ScreenPicker.TryPickPoint(owner, hint, out int px, out int py);
                return (picked, px, py);
            });
        }

        if (!ok)
        {
            AppLog.Info("PickPoint", "屏幕取点：用户取消");
            ctx.SetOutput("x", Value.FromNumber(0));
            ctx.SetOutput("y", Value.FromNumber(0));
            ctx.SetOutput("found", Value.FromBool(false));
            ctx.SetOutput("value", UnitValues.NotFound());
            return;
        }

        AppLog.Info("PickPoint", $"屏幕取点：{x},{y}");
        ctx.SetOutput("x", Value.FromNumber(x));
        ctx.SetOutput("y", Value.FromNumber(y));
        ctx.SetOutput("found", Value.FromBool(true));
        ctx.SetOutput("value", UnitValues.Point(x, y));
    }

    private static void ExecutePixel(StepContext ctx, StepArgs args)
    {
        int x = (int)Math.Round(args.Number("x"));
        int y = (int)Math.Round(args.Number("y"));
        string color = ScreenCapture.GetPixel(x, y);

        ctx.SetOutput("color", Value.FromText(color));

        int r = 0, g = 0, b = 0;
        string hex = color.TrimStart('#');
        if (hex.Length == 6 &&
            int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb))
        {
            r = (rgb >> 16) & 0xFF;
            g = (rgb >> 8) & 0xFF;
            b = rgb & 0xFF;
            ctx.SetOutput("r", Value.FromNumber(r));
            ctx.SetOutput("g", Value.FromNumber(g));
            ctx.SetOutput("b", Value.FromNumber(b));
        }

        ctx.SetOutput("value", Value.Object(
            ("text", Value.FromText(color)),
            ("color", Value.FromText(color)),
            ("r", Value.FromNumber(r)),
            ("g", Value.FromNumber(g)),
            ("b", Value.FromNumber(b))));
    }

    private static void ExecuteInfo(StepContext ctx, StepArgs args)
    {
        List<ScreenGeometry> all = Screens.All();
        if (all.Count == 0)
            throw ActionErrors.Precondition("没有读到显示器信息（EnumDisplayMonitors 返回空）");

        int wanted = 0;
        if (args.Has("index"))
        {
            wanted = (int)Math.Round(args.Number("index"));
            if (wanted < 1 || wanted > all.Count)
                throw ActionErrors.Precondition($"显示器序号越界：{wanted}（当前共 {all.Count} 块，从 1 起）");
        }

        var list = new List<Value>();
        for (int i = 0; i < all.Count; i++)
        {
            if (wanted > 0 && i != wanted - 1) continue;
            ScreenGeometry screen = all[i];
            list.Add(Value.Object(
                ("index", Value.FromNumber(i + 1)),
                ("primary", Value.FromBool(screen.Primary)),
                ("x", Value.FromNumber(screen.Left)),
                ("y", Value.FromNumber(screen.Top)),
                ("width", Value.FromNumber(screen.Width)),
                ("height", Value.FromNumber(screen.Height)),
                ("workX", Value.FromNumber(screen.WorkLeft)),
                ("workY", Value.FromNumber(screen.WorkTop)),
                ("workWidth", Value.FromNumber(screen.WorkWidth)),
                ("workHeight", Value.FromNumber(screen.WorkHeight)),
                ("dpi", Value.FromNumber(screen.Dpi)),
                ("scale", Value.FromNumber(screen.Scale))));
        }

        ctx.SetOutput("list", Value.FromList(list));
        ctx.SetOutput("count", Value.FromNumber(list.Count));
    }

    // ============ 等待区域变化 ============

    private static void ExecuteWaitChange(StepContext ctx, StepArgs args)
    {
        ImageRegion region = ScreenArgs.ParseRegion(args.Text("region"));
        int[]? rect = ScreenArgs.ParseRect(args);
        var (x, y, w, h) = ScreenRegion.Resolve(region, rect);
        if (w <= 0 || h <= 0) throw new ActionException($"等待变化的区域无效：{x},{y} · {w}×{h}");

        long started = Environment.TickCount64;
        int timeout = Timeouts.Normalize((int)Math.Round(PerOpDefault(args, "timeoutMs", 10_000)));
        long limit = Timeouts.Loop(timeout);
        int interval = (int)Math.Clamp(PerOpDefault(args, "intervalMs", 300), 50, 5_000);
        double threshold = Math.Clamp(args.Number("threshold"), 0, 100);
        int tolerance = (int)Math.Clamp(PerOpDefault(args, "tolerance", 24), 0, 255);

        using var _ = RecordingIndicatorWindow.SuppressForCapture();
        using Bitmap baseline = ScreenCapture.Capture(x, y, w, h);

        while (true)
        {
            ctx.EnterIteration();

            double diff;
            using (Bitmap now = ScreenCapture.Capture(x, y, w, h))
                diff = Math.Round(ScreenDiff.Ratio(baseline, now, tolerance) * 100.0, 2);

            long elapsed = Environment.TickCount64 - started;
            bool changed = diff >= threshold;

            ctx.SetOutput("changed", Value.FromBool(changed));
            ctx.SetOutput("diff", Value.FromNumber(diff));
            ctx.SetOutput("elapsed", Value.FromNumber(elapsed));
            ctx.SetOutput("value", Value.Object(
                ("changed", Value.FromBool(changed)),
                ("diff", Value.FromNumber(diff)),
                ("elapsed", Value.FromNumber(elapsed)),
                ("text", Value.FromText(changed ? "已变化" : "没有变化"))));

            if (changed) return;

            // 超时只是 changed = false，不抛错：要不要当失败由调用方用「如果」决定。
            if (elapsed >= limit) return;

            int slice = (int)Math.Min(interval, Math.Max(1, limit - elapsed));
            if (!ctx.Wait(slice))
                throw new ActionAbortedException("已停止", userCancelled: true);
        }
    }

    // ============ 参数小工具 ============

    private static double PerOpDefault(StepArgs args, string key, double fallback) =>
        args.Written(key) ? args.Number(key) : fallback;
}
