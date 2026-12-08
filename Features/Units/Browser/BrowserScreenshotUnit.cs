using System.IO;
using System.Text.Json.Nodes;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Features.Browser;
using OpenCvSharp;

namespace LTools.Features.Units.Browser;

/// <summary>截取网页：当前视口、单个元素或整页（滚动拼接）。</summary>
public sealed class BrowserScreenshotUnit : IStepUnit
{
    private static readonly string[] Targets = { "visible", "element", "full" };
    private static readonly string[] Formats = { "png", "jpeg" };
    private const int MaxFullHeight = 20000;

    public UnitSpec Spec { get; } = new()
    {
        Key = "browser.screenshot",
        Name = "网页截图",
        Category = "浏览器",
        Icon = "camera",
        Description = "截当前视口 / 指定元素 / 整页（滚动拼接）；保存为图片并输出路径",
        Inputs = new[]
        {
            BrowserInputs.Session(),
            BrowserInputs.Tab(),
            new InputSpec("target", "截什么", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("visible"), Options: Targets,
                Labels: new Dictionary<string, string>
                {
                    ["visible"] = "当前视口",
                    ["element"] = "网页元素",
                    ["full"] = "整页（滚动拼接）",
                },
                OptionParams: OptionMap.Of(
                    ("visible", []),
                    ("element", ["locator"]),
                    ("full", []))),
            new InputSpec("locator", "网页元素", ValueKind.text,
                Pickers: PickerKind.variable | PickerKind.browserElement | PickerKind.clear,
                Description: "target = element 时必填"),
            new InputSpec("format", "格式", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("png"), Options: Formats,
                Labels: new Dictionary<string, string>
                {
                    ["png"] = "PNG",
                    ["jpeg"] = "JPEG",
                }),
            new InputSpec("quality", "JPEG 质量", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(90), Advanced: true,
                Description: "1–100，只对 jpeg 有效"),
            new InputSpec("outputPath", "保存到", ValueKind.text, InputEditor.text,
                Description: "留空 = 数据根 browser/shots/；填目录则自动命名，填文件名则直接用它",
                SpecialValues: SpecialValueList.Of(("默认目录（自动命名）", "", null))),
            BrowserInputs.Timeout(15000),
        },
        Outputs = new[]
        {
            new OutputSpec("path", "文件路径", ValueKind.text, "shotPath"),
            new OutputSpec("width", "宽", ValueKind.number),
            new OutputSpec("height", "高", ValueKind.number),
            new OutputSpec("bytes", "字节数", ValueKind.number),
            new OutputSpec("target", "截取方式", ValueKind.text),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string target = (args.Text("target").Trim().Length == 0 ? "visible" : args.Text("target").Trim())
            .ToLowerInvariant();
        if (Array.IndexOf(Targets, target) < 0)
            throw ActionErrors.Precondition("截图方式只支持 visible / element / full");

        string format = args.Text("format").Trim().ToLowerInvariant();
        if (format.Length == 0) format = "png";
        if (Array.IndexOf(Formats, format) < 0)
            throw ActionErrors.Precondition("截图格式只支持 png / jpeg");
        int quality = Math.Clamp((int)Math.Round(args.Number("quality")), 1, 100);
        int timeout = BrowserUnitHelpers.Timeout(args, 15000);

        BrowserLocator? locator = null;
        if (target == "element")
        {
            string rawLocator = args.Text("locator").Trim();
            if (rawLocator.Length == 0)
                throw ActionErrors.Precondition("截元素时要在「网页元素」里填选择器");
            locator = BrowserLocator.Parse(rawLocator);
        }

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        var capture = new JsonObject { ["format"] = format, ["quality"] = quality };

        Mat? image = null;
        try
        {
            if (target == "full")
            {
                image = CaptureFull(ctx, bridge, capture, timeout);
            }
            else if (target == "element")
            {
                image = CaptureElement(ctx, bridge, capture, locator!, timeout);
            }
            else
            {
                string data = BrowserUnitHelpers.Text(
                    BrowserUnitHelpers.Call(bridge, "page.capture", capture, 30_000, ctx.Token), "data");
                image = Decode(data);
            }

            string path = ResolvePath(args.Text("outputPath"), format);
            Save(path, image, format, quality);
            ctx.SetOutput("path", Value.FromText(path));
            ctx.SetOutput("width", Value.FromNumber(image.Width));
            ctx.SetOutput("height", Value.FromNumber(image.Height));
            ctx.SetOutput("bytes", Value.FromNumber(new FileInfo(path).Length));
            ctx.SetOutput("target", Value.FromText(target));
        }
        finally
        {
            image?.Dispose();
        }
    }

    private static Mat CaptureElement(StepContext ctx, BrowserBridge bridge, JsonObject capture,
        BrowserLocator locator, int timeout)
    {
        BrowserUnitHelpers.CallWithWait(bridge, "element.scroll", new JsonObject
        {
            ["locator"] = locator.ToString(),
            ["to"] = "center",
        }, timeout, 150, ctx, locator);

        // 滚动后等一帧，避免平滑滚动 / 懒加载还没稳定就取 rect。
        if (!ctx.Wait(100)) throw new ActionAbortedException("已停止", userCancelled: true);

        JsonNode? found = BrowserUnitHelpers.CallWithWait(bridge, "element.find", new JsonObject
        {
            ["locator"] = locator.ToString(),
        }, timeout, 150, ctx, locator);

        JsonNode? rect = found?["rect"];
        if (!BrowserUnitHelpers.Bool(found, "found"))
            throw ActionErrors.Precondition("没有找到要截图的元素");
        if (!BrowserUnitHelpers.Bool(found, "visible"))
            throw ActionErrors.Precondition("元素不可见，无法截图");

        double cssWidth = BrowserUnitHelpers.Number(rect, "width");
        double cssHeight = BrowserUnitHelpers.Number(rect, "height");
        if (cssWidth <= 0 || cssHeight <= 0)
            throw ActionErrors.Precondition("元素尺寸为 0，无法截图");

        JsonNode? metrics = BrowserUnitHelpers.Call(
            bridge, "page.metrics", new JsonObject(), 15_000, ctx.Token);
        double dpr = BrowserUnitHelpers.Number(metrics, "dpr");
        if (dpr <= 0) dpr = 1;

        string data = BrowserUnitHelpers.Text(
            BrowserUnitHelpers.Call(bridge, "page.capture", capture, 30_000, ctx.Token), "data");
        Mat full = Decode(data);
        try
        {
            int x = (int)Math.Round(BrowserUnitHelpers.Number(rect, "x") * dpr);
            int y = (int)Math.Round(BrowserUnitHelpers.Number(rect, "y") * dpr);
            int width = (int)Math.Round(cssWidth * dpr);
            int height = (int)Math.Round(cssHeight * dpr);

            x = Math.Clamp(x, 0, Math.Max(0, full.Width - 1));
            y = Math.Clamp(y, 0, Math.Max(0, full.Height - 1));
            width = Math.Clamp(width, 1, full.Width - x);
            height = Math.Clamp(height, 1, full.Height - y);

            return new Mat(full, new Rect(x, y, width, height)).Clone();
        }
        finally
        {
            full.Dispose();
        }
    }

    private static Mat CaptureFull(StepContext ctx, BrowserBridge bridge, JsonObject capture, int timeout)
    {
        JsonNode? metrics = BrowserUnitHelpers.Call(
            bridge, "page.metrics", new JsonObject(), 15_000, ctx.Token);
        int viewport = (int)Math.Round(BrowserUnitHelpers.Number(metrics, "innerHeight"));
        int scrollHeight = (int)Math.Round(BrowserUnitHelpers.Number(metrics, "scrollHeight"));
        int scrollWidth = (int)Math.Round(BrowserUnitHelpers.Number(metrics, "scrollWidth"));
        double dpr = BrowserUnitHelpers.Number(metrics, "dpr");
        int originalY = (int)Math.Round(BrowserUnitHelpers.Number(metrics, "scrollY"));
        if (dpr <= 0) dpr = 1;
        if (viewport <= 0) throw ActionErrors.Precondition("页面视口高度为 0，无法整页截图");
        if (scrollHeight > MaxFullHeight)
            throw ActionErrors.Precondition($"整页高度超过 {MaxFullHeight} CSS 像素，请改用视口 / 元素截图");

        if (scrollWidth <= 0)
            scrollWidth = (int)Math.Round(BrowserUnitHelpers.Number(metrics, "innerWidth"));
        if (scrollWidth <= 0) scrollWidth = viewport;

        // 优先用调试协议分块截：不滚动页面，也能截到视口外的内容（含整页高度）。
        // 扩展不支持（Firefox / 开发者工具占用 / 设置成 synthetic）时 available=false，回退滚动拼接。
        int firstSlice = Math.Min(viewport, scrollHeight);
        JsonNode? probe = BrowserUnitHelpers.Call(bridge, "page.captureRegion",
            RegionParams(capture, 0, scrollWidth, firstSlice), 30_000, ctx.Token);
        if (probe != null && BrowserUnitHelpers.Bool(probe, "available"))
            return StitchRegions(ctx, bridge, capture, probe, scrollWidth, scrollHeight, viewport);

        Mat? stitched = null;
        try
        {
            for (int y = 0; y < scrollHeight; y += viewport)
            {
                ctx.EnterIteration();
                // captureVisibleTab 限 2 次/秒：每次截图前先歇一下，包含上一张视口 / 元素截图。
                if (!ctx.Wait(1000))
                    throw new ActionAbortedException("已停止", userCancelled: true);

                // 最后一屏可能滚不到 y（浏览器会夹在底部），只取从 y 开始的那一段，避免重复。
                int actual = Math.Min(y, Math.Max(0, scrollHeight - viewport));
                BrowserUnitHelpers.Call(bridge, "page.scrollTo", new JsonObject { ["y"] = actual },
                    15_000, ctx.Token);
                if (!ctx.Wait(120))
                    throw new ActionAbortedException("已停止", userCancelled: true);

                string data = BrowserUnitHelpers.Text(
                    BrowserUnitHelpers.Call(bridge, "page.capture", capture, 30_000, ctx.Token), "data");
                Mat frame = Decode(data);
                try
                {
                    int offset = (int)Math.Round((y - actual) * dpr);
                    int take = (int)Math.Round(Math.Min(viewport, scrollHeight - y) * dpr);
                    offset = Math.Clamp(offset, 0, Math.Max(0, frame.Height - 1));
                    take = Math.Clamp(take, 1, frame.Height - offset);

                    using var slice = new Mat(frame, new Rect(0, offset, frame.Width, take));
                    if (stitched == null)
                    {
                        long totalPixels = (long)frame.Width *
                            (long)Math.Ceiling(scrollHeight * dpr);
                        if (totalPixels > 100_000_000)
                            throw ActionErrors.Precondition(
                                $"整页截图约 {totalPixels / 1_000_000} 百万像素，超过 1 亿上限；请改用视口 / 元素截图");
                        stitched = slice.Clone();
                    }
                    else
                    {
                        var target = new Mat(stitched.Height + slice.Height, slice.Width, stitched.Type());
                        using (var top = new Mat(target, new Rect(0, 0, stitched.Width, stitched.Height)))
                            stitched.CopyTo(top);
                        using (var bottom = new Mat(target, new Rect(0, stitched.Height, slice.Width, slice.Height)))
                            slice.CopyTo(bottom);
                        stitched.Dispose();
                        stitched = target;
                    }
                }
                finally
                {
                    frame.Dispose();
                }
            }

            if (stitched == null)
                throw ActionErrors.Precondition("整页截图没有取到画面");

            int wantedHeight = Math.Clamp((int)Math.Round(scrollHeight * dpr), 1, stitched.Height);
            if (wantedHeight < stitched.Height)
            {
                using var cropped = new Mat(stitched, new Rect(0, 0, stitched.Width, wantedHeight));
                Mat result = cropped.Clone();
                stitched.Dispose();
                return result;
            }

            return stitched;
        }
        catch
        {
            stitched?.Dispose();
            throw;
        }
        finally
        {
            try
            {
                BrowserUnitHelpers.Call(bridge, "page.scrollTo", new JsonObject { ["y"] = originalY },
                    5_000, CancellationToken.None);
            }
            catch
            {
                // 还原滚动位置失败不影响截图结果。
            }
        }
    }

    /// <summary>把调试协议按块截到的图纵向拼成整页；第一块已经由调用方取到。</summary>
    private static Mat StitchRegions(StepContext ctx, BrowserBridge bridge, JsonObject capture,
        JsonNode first, int width, int height, int sliceHeight)
    {
        Mat? stitched = null;
        try
        {
            for (int y = 0; y < height; y += sliceHeight)
            {
                ctx.EnterIteration();
                int take = Math.Min(sliceHeight, height - y);
                JsonNode? piece = y == 0
                    ? first
                    : BrowserUnitHelpers.Call(bridge, "page.captureRegion",
                        RegionParams(capture, y, width, take), 30_000, ctx.Token);
                if (!BrowserUnitHelpers.Bool(piece, "available"))
                    throw ActionErrors.Precondition("调试协议截图中途不可用，请检查是否打开了开发者工具");

                Mat frame = Decode(BrowserUnitHelpers.Text(piece, "data"));
                try
                {
                    if (stitched == null)
                    {
                        // clip 的坐标是 CSS 像素，输出可能是 dpr 倍；用第一块的宽度反推总像素。
                        double scale = frame.Width / (double)Math.Max(1, width);
                        long totalPixels = (long)frame.Width * (long)Math.Ceiling(height * scale);
                        if (totalPixels > 100_000_000)
                            throw ActionErrors.Precondition(
                                $"整页截图约 {totalPixels / 1_000_000} 百万像素，超过 1 亿上限；请改用视口 / 元素截图");
                        stitched = frame.Clone();
                    }
                    else
                    {
                        var target = new Mat(stitched.Height + frame.Height, frame.Width, stitched.Type());
                        using (var top = new Mat(target, new Rect(0, 0, stitched.Width, stitched.Height)))
                            stitched.CopyTo(top);
                        using (var bottom = new Mat(target,
                            new Rect(0, stitched.Height, frame.Width, frame.Height)))
                            frame.CopyTo(bottom);
                        stitched.Dispose();
                        stitched = target;
                    }
                }
                finally
                {
                    frame.Dispose();
                }
            }

            if (stitched == null) throw ActionErrors.Precondition("整页截图没有取到画面");
            return stitched;
        }
        catch
        {
            stitched?.Dispose();
            throw;
        }
    }

    private static JsonObject RegionParams(JsonObject capture, int y, int width, int height)
    {
        var region = (JsonObject)capture.DeepClone();
        region["x"] = 0;
        region["y"] = y;
        region["width"] = width;
        region["height"] = height;
        return region;
    }

    private static Mat Decode(string base64)
    {
        if (string.IsNullOrWhiteSpace(base64))
            throw ActionErrors.Precondition("截图没有返回数据");
        byte[] bytes;
        try { bytes = Convert.FromBase64String(base64); }
        catch (FormatException ex) { throw ActionErrors.Precondition("截图数据不是合法 base64", ex); }

        Mat image = Cv2.ImDecode(bytes, ImreadModes.Color);
        if (image.Empty())
        {
            image.Dispose();
            throw ActionErrors.Precondition("截图数据无法解码");
        }
        return image;
    }

    private static string ResolvePath(string requested, string format)
    {
        string extension = format == "jpeg" ? ".jpg" : ".png";
        string dir = AppPaths.BrowserShotsDir;
        Directory.CreateDirectory(dir);
        string defaultName = "shot-" + IdFactory.ShortId() + extension;

        string text = (requested ?? "").Trim();
        if (text.Length == 0) return Path.Combine(dir, defaultName);
        // 末尾带分隔符 / 已存在目录 / 没有扩展名：按目录处理，先建出来。
        bool isDirectory = text.EndsWith(Path.DirectorySeparatorChar) ||
                           text.EndsWith(Path.AltDirectorySeparatorChar) ||
                           Directory.Exists(text) ||
                           !Path.HasExtension(text);
        if (isDirectory)
        {
            string directory = Path.GetFullPath(text);
            Directory.CreateDirectory(directory);
            return Path.Combine(directory, defaultName);
        }

        string full = Path.GetFullPath(text);
        string? parent = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
        return full;
    }

    private static void Save(string path, Mat image, string format, int quality)
    {
        bool ok;
        try
        {
            ok = format == "jpeg"
                ? Cv2.ImWrite(path, image, new ImageEncodingParam(ImwriteFlags.JpegQuality, quality))
                : Cv2.ImWrite(path, image);
        }
        catch (OpenCVException ex)
        {
            throw ActionErrors.Precondition("截图写入失败：" + path + "（" + ex.Message + "）", ex);
        }
        if (!ok) throw ActionErrors.Precondition("截图写入失败：" + path);
    }
}
