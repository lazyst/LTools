using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Features.Browser;
using OpenCvSharp;

namespace LTools.Features.Units.Browser;

public sealed partial class BrowserModuleUnit
{
    private void ExecuteScript(StepContext ctx, StepArgs args)
    {
        string code = args.Text("code");
        if (string.IsNullOrWhiteSpace(code))
            throw ActionErrors.Precondition("网页脚本为空");

        int timeout = BrowserUnitHelpers.Timeout(args, 15000);
        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);

        string world = args.Text("world").Trim().ToUpperInvariant();
        if (world.Length == 0) world = "MAIN";
        if (world is not ("MAIN" or "ISOLATED"))
            throw ActionErrors.Precondition("执行环境只支持 MAIN / ISOLATED");

        var parameters = new JsonObject
        {
            ["code"] = code,
            ["world"] = world,
            ["awaitPromise"] = args.Bool("awaitPromise"),
        };
        bool follow = args.Bool("follow");
        if (follow && !BrowserUnitHelpers.SupportsFollowNewTab(bridge.Host.ExtensionVersion))
        {
            throw ActionErrors.Precondition(
                "「跟随新标签页」需要浏览器扩展 1.6.3 或更新：设置 → 连接 → 浏览器连接 → 安装 / 修复扩展，再到扩展页点「重新加载」");
        }
        parameters["follow"] = follow;

        JsonNode? result = BrowserUnitHelpers.Call(
            bridge, "script.execute", parameters, timeout <= 0 ? 15000 : timeout, ctx.Token);

        ctx.SetOutput("result", BrowserUnitHelpers.JsonValue(result?["value"]));
        ctx.SetOutput("json", Value.FromText(BrowserUnitHelpers.Text(result, "json")));
    }

    private const int MaxFullHeight = 20000;

    private void ExecuteScreenshot(StepContext ctx, StepArgs args)
    {
        string target = (args.Text("target").Trim().Length == 0 ? "visible" : args.Text("target").Trim())
            .ToLowerInvariant();
        if (target is not ("visible" or "element" or "full"))
            throw ActionErrors.Precondition("截图方式只支持 visible / element / full");

        string format = args.Text("format").Trim().ToLowerInvariant();
        if (format.Length == 0) format = "png";
        if (format is not ("png" or "jpeg"))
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
                image = DecodeScreenshot(data);
            }

            string path = ResolveShotPath(args.Text("outputPath"), format);
            SaveScreenshot(path, image, format, quality);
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
        Mat full = DecodeScreenshot(data);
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
                Mat frame = DecodeScreenshot(data);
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

                Mat frame = DecodeScreenshot(BrowserUnitHelpers.Text(piece, "data"));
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

    private static Mat DecodeScreenshot(string base64)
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

    private static string ResolveShotPath(string requested, string format)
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

    private static void SaveScreenshot(string path, Mat image, string format, int quality)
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

    private void ExecutePick(StepContext ctx, StepArgs args)
    {
        int timeout = BrowserUnitHelpers.Timeout(args, 60000);
        // -1 = 一直等：页面里的拾取器不设超时；停止热键会通过 cancel 帧让它立刻收尾。
        var parameters = new JsonObject { ["timeoutMs"] = timeout < 0 ? 0 : timeout };

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        JsonNode? result = BrowserUnitHelpers.Call(
            bridge, "element.pick", parameters, timeout < 0 ? 600_000 : timeout, ctx.Token);

        ctx.SetOutput("locator", Value.FromText(BrowserUnitHelpers.Text(result, "locator")));
        ctx.SetOutput("css", Value.FromText(BrowserUnitHelpers.Text(result, "css")));
        ctx.SetOutput("matches", Value.FromNumber(BrowserUnitHelpers.Number(result, "matches")));
        ctx.SetOutput("tag", Value.FromText(BrowserUnitHelpers.Text(result, "tag")));
        ctx.SetOutput("text", Value.FromText(BrowserUnitHelpers.Text(result, "text")));
        ctx.SetOutput("id", Value.FromText(BrowserUnitHelpers.Text(result, "id")));
        ctx.SetOutput("className", Value.FromText(BrowserUnitHelpers.Text(result, "className")));
        ctx.SetOutput("candidates", BrowserUnitHelpers.JsonValue(result?["candidates"], Value.FromList()));
    }

    private void ExecuteGetCookies(StepContext ctx, StepArgs args)
    {
        int timeout = BrowserUnitHelpers.Timeout(args, 5000);
        var parameters = new JsonObject();
        string url = args.Text("url").Trim();
        if (url.Length > 0) parameters["url"] = url;

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        JsonNode? result = BrowserUnitHelpers.Call(
            bridge, "cookies.get", parameters, timeout <= 0 ? 15_000 : timeout, ctx.Token);

        ctx.SetOutput("cookies", BrowserUnitHelpers.JsonValue(result?["cookies"], Value.FromList()));
        ctx.SetOutput("count", Value.FromNumber(BrowserUnitHelpers.Number(result, "count")));
        ctx.SetOutput("url", Value.FromText(BrowserUnitHelpers.Text(result, "url")));
    }

    private void ExecuteSetCookie(StepContext ctx, StepArgs args)
    {
        string name = args.Text("name").Trim();
        if (name.Length == 0) throw ActionErrors.Precondition("Cookie 名为空");

        int timeout = BrowserUnitHelpers.Timeout(args, 5000);
        var parameters = new JsonObject
        {
            ["name"] = name,
            ["value"] = args.Text("value"),
            ["path"] = args.Text("path"),
            ["sameSite"] = args.Text("sameSite"),
            ["secure"] = args.Bool("secure"),
            ["httpOnly"] = args.Bool("httpOnly"),
            ["expirationDays"] = args.Number("expirationDays"),
        };

        string url = args.Text("url").Trim();
        if (url.Length > 0) parameters["url"] = url;
        string domain = args.Text("domain").Trim();
        if (domain.Length > 0) parameters["domain"] = domain;

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        JsonNode? result = BrowserUnitHelpers.Call(
            bridge, "cookies.set", parameters, timeout <= 0 ? 15_000 : timeout, ctx.Token);

        ctx.SetOutput("cookie", BrowserUnitHelpers.JsonValue(result?["cookie"]));
        ctx.SetOutput("name", Value.FromText(BrowserUnitHelpers.Text(result?["cookie"], "name")));
    }

    private void ExecuteDeleteCookies(StepContext ctx, StepArgs args)
    {
        string name = args.Text("name").Trim();
        if (name.Length == 0) throw ActionErrors.Precondition("Cookie 名为空");

        int timeout = BrowserUnitHelpers.Timeout(args, 5000);
        var parameters = new JsonObject { ["name"] = name };
        string url = args.Text("url").Trim();
        if (url.Length > 0) parameters["url"] = url;

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        JsonNode? result = BrowserUnitHelpers.Call(
            bridge, "cookies.delete", parameters, timeout <= 0 ? 15_000 : timeout, ctx.Token);

        ctx.SetOutput("removed", Value.FromBool(BrowserUnitHelpers.Bool(result, "removed")));
        ctx.SetOutput("name", Value.FromText(BrowserUnitHelpers.Text(result, "name")));
    }

    private void ExecuteExtractList(StepContext ctx, StepArgs args)
    {
        BrowserLocator locator = BrowserLocator.Parse(args.Text("itemLocator"));
        string fieldsText = args.Text("fields").Trim();
        if (fieldsText.Length == 0) throw ActionErrors.Precondition("字段映射为空");

        JsonNode? fields;
        try
        {
            fields = JsonNode.Parse(fieldsText);
        }
        catch (JsonException ex)
        {
            throw ActionErrors.Precondition("字段映射不是合法 JSON：" + ex.Message, ex);
        }

        if (fields is not JsonObject)
            throw ActionErrors.Precondition("字段映射要写成 JSON 对象，如 {\"标题\":\".title\"}");

        int timeout = BrowserUnitHelpers.Timeout(args, 5000);
        int limit = Math.Clamp((int)Math.Round(args.Number("limit")), 1, 5000);
        var parameters = new JsonObject
        {
            ["itemLocator"] = locator.ToString(),
            ["fields"] = fields.DeepClone(),
            ["limit"] = limit,
        };

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        JsonNode? result = BrowserUnitHelpers.Call(
            bridge, "element.extractList", parameters, timeout <= 0 ? 30_000 : Math.Max(timeout, 30_000),
            ctx.Token);

        ctx.SetOutput("items", BrowserUnitHelpers.JsonValue(result?["items"], Value.FromList()));
        ctx.SetOutput("count", Value.FromNumber(BrowserUnitHelpers.Number(result, "count")));
        ctx.SetOutput("total", Value.FromNumber(BrowserUnitHelpers.Number(result, "total")));
    }

    private void ExecuteFillForm(StepContext ctx, StepArgs args)
    {
        string fieldsText = args.Text("fields").Trim();
        if (fieldsText.Length == 0) throw ActionErrors.Precondition("字段映射为空");

        JsonNode? fields;
        try
        {
            fields = JsonNode.Parse(fieldsText);
        }
        catch (JsonException ex)
        {
            throw ActionErrors.Precondition("字段映射不是合法 JSON：" + ex.Message, ex);
        }

        if (fields is not JsonObject)
            throw ActionErrors.Precondition("字段映射要写成 JSON 对象，如 {\"#name\":\"张三\"}");

        int timeout = BrowserUnitHelpers.Timeout(args, 5000);
        var parameters = new JsonObject { ["fields"] = fields.DeepClone() };

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        JsonNode? result = BrowserUnitHelpers.CallGated(
            bridge, InputKind.Text, "element.fillForm", parameters,
            timeout <= 0 ? 60_000 : Math.Max(timeout, 30_000), ctx.Token);

        int count = (int)BrowserUnitHelpers.Number(result, "count");
        ctx.SetOutput("filled", BrowserUnitHelpers.JsonValue(result?["filled"], Value.FromList()));
        ctx.SetOutput("missing", BrowserUnitHelpers.JsonValue(result?["missing"], Value.FromList()));
        ctx.SetOutput("count", Value.FromNumber(count));

        if (count == 0)
        {
            JsonArray missing = result?["missing"] is JsonArray array ? array : new JsonArray();
            throw ActionErrors.Precondition(DescribeFillFailure(missing));
        }
    }

    /// <summary>全失败时的报错：列出缺失字段键（有界前 5 条），别只取第一条。</summary>
    internal static string DescribeFillFailure(JsonArray missing)
    {
        int total = missing.Count;
        if (total == 0) return "表单一个字段都没填上：没有匹配到字段";

        var parts = new List<string>();
        for (int i = 0; i < total && i < 5; i++)
        {
            JsonNode? item = missing[i];
            if (item is JsonObject obj)
            {
                string key = obj["locator"]?.GetValue<string>() ?? "";
                string error = obj["error"]?.GetValue<string>() ?? "";
                parts.Add(key.Length > 0
                    ? key + (error.Length > 0 ? "（" + error + "）" : "")
                    : error);
            }
            else if (item is JsonValue value && value.TryGetValue<string>(out string? text) &&
                     !string.IsNullOrWhiteSpace(text))
            {
                parts.Add(text.Trim());
            }
        }

        string detail = parts.Count > 0 ? string.Join("；", parts) : "没有匹配到字段";
        if (total > parts.Count) detail += $"；…等 {total} 个";
        return $"表单一个字段都没填上（{total} 个）：{detail}";
    }
}
