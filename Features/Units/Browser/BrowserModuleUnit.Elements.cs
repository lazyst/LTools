using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Features.Browser;

namespace LTools.Features.Units.Browser;

public sealed partial class BrowserModuleUnit
{
    private void ExecuteClick(StepContext ctx, StepArgs args)
    {
        BrowserLocator locator = BrowserLocator.Parse(args.Text("locator"))
            .WithIndex((int)Math.Round(args.Number("index")));
        int timeout = BrowserUnitHelpers.Timeout(args, AppState.Browser.DefaultTimeoutMs);
        int interval = Math.Clamp((int)Math.Round(args.Number("intervalMs")), 50, 5_000);

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        bool follow = args.Bool("follow");
        if (follow && !BrowserUnitHelpers.SupportsFollowNewTab(bridge.Host.ExtensionVersion))
        {
            throw ActionErrors.Precondition(
                "「跟随新标签页」需要浏览器扩展 1.6.3 或更新：设置 → 连接 → 浏览器连接 → 安装 / 修复扩展，再到扩展页点「重新加载」");
        }

        var parameters = new JsonObject
        {
            ["locator"] = locator.ToString(),
            ["follow"] = follow,
        };

        JsonNode? result = BrowserUnitHelpers.CallWithWait(
            bridge, "element.click", parameters, timeout, interval, ctx, locator,
            gate: InputKind.Mouse);

        ctx.SetOutput("found", Value.FromBool(true));
        ctx.SetOutput("count", Value.FromNumber(BrowserUnitHelpers.Number(result, "count")));
        ctx.SetOutput("tag", Value.FromText(BrowserUnitHelpers.Text(result, "tag")));
        ctx.SetOutput("text", Value.FromText(BrowserUnitHelpers.Text(result, "text")));
        JsonNode? rect = result?["rect"];
        ctx.SetOutput("x", Value.FromNumber(BrowserUnitHelpers.Number(rect, "x")));
        ctx.SetOutput("y", Value.FromNumber(BrowserUnitHelpers.Number(rect, "y")));
    }

    private void ExecuteHover(StepContext ctx, StepArgs args)
    {
        BrowserLocator locator = BrowserLocator.Parse(args.Text("locator"));
        int timeout = BrowserUnitHelpers.Timeout(args, AppState.Browser.DefaultTimeoutMs);
        int interval = Math.Clamp((int)Math.Round(args.Number("intervalMs")), 50, 5_000);

        var parameters = new JsonObject { ["locator"] = locator.ToString() };
        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        JsonNode? result = BrowserUnitHelpers.CallWithWait(
            bridge, "element.hover", parameters, timeout, interval, ctx, locator,
            gate: InputKind.Mouse);

        JsonNode? rect = result?["rect"];
        ctx.SetOutput("found", Value.FromBool(true));
        ctx.SetOutput("count", Value.FromNumber(BrowserUnitHelpers.Number(result, "count")));
        ctx.SetOutput("tag", Value.FromText(BrowserUnitHelpers.Text(result, "tag")));
        ctx.SetOutput("text", Value.FromText(BrowserUnitHelpers.Text(result, "text")));
        ctx.SetOutput("x", Value.FromNumber(BrowserUnitHelpers.Number(rect, "x")));
        ctx.SetOutput("y", Value.FromNumber(BrowserUnitHelpers.Number(rect, "y")));
    }

    private void ExecuteFocus(StepContext ctx, StepArgs args)
    {
        BrowserLocator locator = BrowserLocator.Parse(args.Text("locator"));
        int timeout = BrowserUnitHelpers.Timeout(args, AppState.Browser.DefaultTimeoutMs);
        int interval = Math.Clamp((int)Math.Round(args.Number("intervalMs")), 50, 5_000);

        var parameters = new JsonObject { ["locator"] = locator.ToString() };
        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        JsonNode? result = BrowserUnitHelpers.CallWithWait(
            bridge, "element.focus", parameters, timeout, interval, ctx, locator);

        bool focused = BrowserUnitHelpers.Bool(result, "focused");
        if (!focused) throw ActionErrors.Precondition("元素无法获得焦点（可能不可见或被禁用）");
        ctx.SetOutput("focused", Value.FromBool(focused));
        ctx.SetOutput("tag", Value.FromText(BrowserUnitHelpers.Text(result, "tag")));
        ctx.SetOutput("count", Value.FromNumber(BrowserUnitHelpers.Number(result, "count")));
    }

    private void ExecuteType(StepContext ctx, StepArgs args)
    {
        BrowserLocator locator = BrowserLocator.Parse(args.Text("locator"));
        int timeout = BrowserUnitHelpers.Timeout(args, AppState.Browser.DefaultTimeoutMs);
        int interval = Math.Clamp((int)Math.Round(args.Number("intervalMs")), 50, 5_000);

        var parameters = new JsonObject
        {
            ["locator"] = locator.ToString(),
            ["text"] = args.Text("text"),
            ["clearFirst"] = args.Bool("clearFirst"),
        };

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        JsonNode? result = BrowserUnitHelpers.CallWithWait(
            bridge, "element.type", parameters, timeout, interval, ctx, locator,
            gate: InputKind.Text);

        ctx.SetOutput("value", Value.FromText(BrowserUnitHelpers.Text(result, "value")));
        ctx.SetOutput("tag", Value.FromText(BrowserUnitHelpers.Text(result, "tag")));
        ctx.SetOutput("count", Value.FromNumber(BrowserUnitHelpers.Number(result, "count")));
    }

    private void ExecutePress(StepContext ctx, StepArgs args)
    {
        string key = args.Text("key").Trim();
        if (key.Length == 0) throw ActionErrors.Precondition("按键为空");

        string rawLocator = args.Text("locator").Trim();
        int timeout = BrowserUnitHelpers.Timeout(args, 5000);
        int interval = Math.Clamp((int)Math.Round(args.Number("intervalMs")), 50, 5_000);

        var parameters = new JsonObject { ["key"] = key };
        BrowserLocator? locator = null;
        if (rawLocator.Length > 0)
        {
            locator = BrowserLocator.Parse(rawLocator);
            parameters["locator"] = locator.ToString();
        }

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        bool follow = args.Bool("follow");
        if (follow && !BrowserUnitHelpers.SupportsFollowNewTab(bridge.Host.ExtensionVersion))
        {
            throw ActionErrors.Precondition(
                "「跟随新标签页」需要浏览器扩展 1.6.3 或更新：设置 → 连接 → 浏览器连接 → 安装 / 修复扩展，再到扩展页点「重新加载」");
        }
        parameters["follow"] = follow;
        JsonNode? result = locator == null
            ? BrowserUnitHelpers.CallGated(bridge, InputKind.Keyboard, "element.press", parameters,
                timeout <= 0 ? 15_000 : timeout, ctx.Token)
            : BrowserUnitHelpers.CallWithWait(
                bridge, "element.press", parameters, timeout, interval, ctx, locator,
                gate: InputKind.Keyboard);

        ctx.SetOutput("key", Value.FromText(BrowserUnitHelpers.Text(result, "key")));
        ctx.SetOutput("tag", Value.FromText(BrowserUnitHelpers.Text(result, "tag")));
        ctx.SetOutput("defaultPrevented",
            Value.FromBool(BrowserUnitHelpers.Bool(result, "defaultPrevented")));
    }

    private void ExecuteSelect(StepContext ctx, StepArgs args)
    {
        BrowserLocator locator = BrowserLocator.Parse(args.Text("locator"));
        string value = args.Text("value");
        if (value.Trim().Length == 0) throw ActionErrors.Precondition("要选的值为空");

        int timeout = BrowserUnitHelpers.Timeout(args, AppState.Browser.DefaultTimeoutMs);
        int interval = Math.Clamp((int)Math.Round(args.Number("intervalMs")), 50, 5_000);

        var parameters = new JsonObject
        {
            ["locator"] = locator.ToString(),
            ["value"] = value,
        };

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        JsonNode? result = BrowserUnitHelpers.CallWithWait(
            bridge, "element.select", parameters, timeout, interval, ctx, locator,
            gate: InputKind.Mouse);

        ctx.SetOutput("value", Value.FromText(BrowserUnitHelpers.Text(result, "value")));
        ctx.SetOutput("text", Value.FromText(BrowserUnitHelpers.Text(result, "text")));
        ctx.SetOutput("index", Value.FromNumber(BrowserUnitHelpers.Number(result, "index")));
        ctx.SetOutput("count", Value.FromNumber(BrowserUnitHelpers.Number(result, "count")));
    }

    private void ExecuteCheck(StepContext ctx, StepArgs args)
    {
        BrowserLocator locator = BrowserLocator.Parse(args.Text("locator"));
        int timeout = BrowserUnitHelpers.Timeout(args, AppState.Browser.DefaultTimeoutMs);
        int interval = Math.Clamp((int)Math.Round(args.Number("intervalMs")), 50, 5_000);

        var parameters = new JsonObject
        {
            ["locator"] = locator.ToString(),
            ["checked"] = args.Bool("checked"),
        };

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        JsonNode? result = BrowserUnitHelpers.CallWithWait(
            bridge, "element.check", parameters, timeout, interval, ctx, locator,
            gate: InputKind.Mouse);

        ctx.SetOutput("checked", Value.FromBool(BrowserUnitHelpers.Bool(result, "checked")));
        ctx.SetOutput("tag", Value.FromText(BrowserUnitHelpers.Text(result, "tag")));
        ctx.SetOutput("text", Value.FromText(BrowserUnitHelpers.Text(result, "text")));
        ctx.SetOutput("count", Value.FromNumber(BrowserUnitHelpers.Number(result, "count")));
    }

    private void ExecuteScroll(StepContext ctx, StepArgs args)
    {
        string rawLocator = args.Text("locator").Trim();
        string to = (args.Text("to").Trim().Length == 0 ? "center" : args.Text("to").Trim())
            .ToLowerInvariant();
        if (rawLocator.Length == 0 && to == "center") to = "top";
        if (to is not ("top" or "center" or "bottom"))
            throw ActionErrors.Precondition("滚到只支持 top / center / bottom");

        int timeout = BrowserUnitHelpers.Timeout(args, 5000);
        int interval = Math.Clamp((int)Math.Round(args.Number("intervalMs")), 50, 5_000);

        var parameters = new JsonObject { ["to"] = to };
        BrowserLocator? locator = null;
        if (rawLocator.Length > 0)
        {
            locator = BrowserLocator.Parse(rawLocator);
            parameters["locator"] = locator.ToString();
        }

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        JsonNode? result = locator == null
            ? BrowserUnitHelpers.Call(bridge, "element.scroll", parameters,
                timeout <= 0 ? 15_000 : timeout, ctx.Token)
            : BrowserUnitHelpers.CallWithWait(
                bridge, "element.scroll", parameters, timeout, interval, ctx, locator);

        ctx.SetOutput("scrolled", Value.FromBool(BrowserUnitHelpers.Bool(result, "scrolled")));
        ctx.SetOutput("x", Value.FromNumber(BrowserUnitHelpers.Number(result, "x")));
        ctx.SetOutput("y", Value.FromNumber(BrowserUnitHelpers.Number(result, "y")));
        ctx.SetOutput("tag", Value.FromText(BrowserUnitHelpers.Text(result, "tag")));
    }

    private const long MaxUploadBytes = 48L * 1024 * 1024;
    private const int UploadChunkBytes = 512 * 1024;

    private void ExecuteUpload(StepContext ctx, StepArgs args)
    {
        BrowserLocator locator = BrowserLocator.Parse(args.Text("locator"));
        string[] paths = args.Text("paths")
            .Split(new[] { '\r', '\n', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (paths.Length == 0) throw ActionErrors.Precondition("没有要上传的文件");

        var files = new JsonArray();
        var infos = new List<(string Full, string Name, string Mime, long Length)>();
        long total = 0;
        foreach (string path in paths)
        {
            ctx.EnterIteration();
            string full = Path.GetFullPath(path);
            if (!File.Exists(full))
                throw ActionErrors.NotFound("要上传的文件不存在：" + full);

            long length = new FileInfo(full).Length;
            total += length;
            if (total > MaxUploadBytes)
                throw ActionErrors.Precondition($"上传文件总量超过 {MaxUploadBytes / 1024 / 1024} MB");

            string name = Path.GetFileName(full);
            string mime = UploadMimeOf(full);
            infos.Add((full, name, mime, length));
            files.Add(new JsonObject
            {
                ["name"] = name,
                ["type"] = mime,
                ["size"] = length,
            });
        }

        int timeout = BrowserUnitHelpers.Timeout(args, 10000);
        int interval = Math.Clamp((int)Math.Round(args.Number("intervalMs")), 50, 5_000);
        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);

        // 把标签页钉住：分片之间用户切标签时，不能让后面的片发到另一个页面。
        int tab = CurrentTabId(bridge, ctx);
        string uploadId = IdFactory.ShortId();

        var begin = new JsonObject
        {
            ["uploadId"] = uploadId,
            ["tab"] = tab,
            ["locator"] = locator.ToString(),
            ["files"] = files,
        };

        JsonNode? result = null;
        try
        {
            BrowserUnitHelpers.CallWithWait(bridge, "element.uploadBegin", begin, timeout, interval, ctx, locator);

            for (int index = 0; index < infos.Count; index++)
            {
                (string full, _, _, long length) = infos[index];
                using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read,
                    64 * 1024, FileOptions.SequentialScan);
                var buffer = new byte[UploadChunkBytes];
                long sent = 0;
                while (sent < length)
                {
                    ctx.EnterIteration();
                    int read = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, length - sent));
                    if (read <= 0) throw new IOException("读取上传文件时提前结束：" + full);

                    var chunk = new JsonObject
                    {
                        ["uploadId"] = uploadId,
                        ["tab"] = tab,
                        ["index"] = index,
                        ["data"] = Convert.ToBase64String(buffer, 0, read),
                    };
                    BrowserUnitHelpers.Call(bridge, "element.uploadChunk", chunk, 15_000, ctx.Token);
                    sent += read;
                }
            }

            result = BrowserUnitHelpers.CallWithWait(bridge, "element.uploadEnd", new JsonObject
            {
                ["uploadId"] = uploadId,
                ["tab"] = tab,
            }, timeout, interval, ctx, locator, gate: InputKind.Text);
        }
        catch
        {
            // 失败也要清掉页面里攒了一半的分片，避免占内存到 5 分钟过期。
            try
            {
                BrowserUnitHelpers.Call(bridge, "element.uploadAbort", new JsonObject
                {
                    ["uploadId"] = uploadId,
                    ["tab"] = tab,
                }, 3_000, CancellationToken.None);
            }
            catch { /* 桥已断 / 页面已关：过期清理会兜底 */ }
            throw;
        }

        ctx.SetOutput("count", Value.FromNumber(BrowserUnitHelpers.Number(result, "count")));
        ctx.SetOutput("names", BrowserUnitHelpers.JsonValue(result?["names"], Value.FromList()));
        ctx.SetOutput("totalBytes", Value.FromNumber(BrowserUnitHelpers.Number(result, "totalBytes")));
    }

    private static int CurrentTabId(BrowserBridge bridge, StepContext ctx)
    {
        JsonNode? info = BrowserUnitHelpers.Call(bridge, "tabs.info", new JsonObject(), 15_000, ctx.Token);
        int id = (int)BrowserUnitHelpers.Number(info?["tab"], "id");
        if (id <= 0) throw ActionErrors.Precondition("拿不到当前标签页，无法上传");
        return id;
    }

    private static string UploadMimeOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".txt" or ".log" or ".md" or ".csv" => "text/plain",
        ".json" => "application/json",
        ".xml" => "application/xml",
        ".html" or ".htm" => "text/html",
        ".css" => "text/css",
        ".js" => "text/javascript",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".svg" => "image/svg+xml",
        ".pdf" => "application/pdf",
        ".zip" => "application/zip",
        ".doc" => "application/msword",
        ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ".xls" => "application/vnd.ms-excel",
        ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        ".mp4" => "video/mp4",
        ".mp3" => "audio/mpeg",
        _ => "application/octet-stream",
    };

    private void ExecuteDownload(StepContext ctx, StepArgs args)
    {
        BrowserLocator locator = BrowserLocator.Parse(args.Text("locator"))
            .WithIndex((int)Math.Round(args.Number("index")));
        int timeout = BrowserUnitHelpers.Timeout(args, 30000);
        int interval = Math.Clamp((int)Math.Round(args.Number("intervalMs")), 50, 5_000);

        var parameters = new JsonObject
        {
            ["locator"] = locator.ToString(),
            // 扩展只等「下载开始」；完成状态由下面的 LTools 轮询查，避免在 service worker 里空转。
            ["timeoutMs"] = timeout <= 0 ? 600_000 : timeout,
        };

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        JsonNode? started = BrowserUnitHelpers.CallWithWait(
            bridge, "downloads.click", parameters, timeout, interval, ctx, locator,
            callTimeoutMs: Math.Max(timeout, 30_000), gate: InputKind.Mouse);

        int id = (int)BrowserUnitHelpers.Number(started, "id");
        if (id <= 0) throw ActionErrors.Precondition("没有拿到下载 id");

        var watch = Stopwatch.StartNew();
        JsonNode? item = started;
        while (true)
        {
            string state = BrowserUnitHelpers.Text(item, "state");
            if (state == "complete") break;
            if (state == "interrupted")
            {
                string error = BrowserUnitHelpers.Text(item, "error");
                throw ActionErrors.Precondition("下载中断：" + (error.Length > 0 ? error : "未知原因"));
            }

            if (timeout > 0 && watch.ElapsedMilliseconds >= timeout)
                throw ActionErrors.Timeout($"等待下载完成超时（{timeout}ms）");

            ctx.EnterIteration();
            if (!ctx.Wait(interval))
                throw new ActionAbortedException("已停止", userCancelled: true);

            item = BrowserUnitHelpers.Call(bridge, "downloads.get",
                new JsonObject { ["id"] = id }, 15_000, ctx.Token);
        }

        ctx.SetOutput("path", Value.FromText(BrowserUnitHelpers.Text(item, "path")));
        ctx.SetOutput("bytes", Value.FromNumber(BrowserUnitHelpers.Number(item, "bytes")));
        ctx.SetOutput("id", Value.FromNumber(id));
        ctx.SetOutput("state", Value.FromText(BrowserUnitHelpers.Text(item, "state")));
        ctx.SetOutput("url", Value.FromText(BrowserUnitHelpers.Text(item, "url")));
    }

    private static readonly string[] WaitConditions =
    {
        "exists", "visible", "hidden", "text", "url", "count",
    };

    private void ExecuteWait(StepContext ctx, StepArgs args)
    {
        string condition = args.Text("condition").Trim().ToLowerInvariant();
        if (condition.Length == 0) condition = "exists";
        if (Array.IndexOf(WaitConditions, condition) < 0)
            throw ActionErrors.Precondition("未知等待条件：" + condition);

        string rawLocator = args.Text("locator").Trim();
        bool needsLocator = condition is not "url";
        if (needsLocator && rawLocator.Length == 0)
            throw ActionErrors.Precondition("这个等待条件需要网页元素选择器");

        BrowserLocator? locator = needsLocator ? BrowserLocator.Parse(rawLocator) : null;
        string wanted = args.Text("value");

        int countWanted = 0;
        if (condition == "count" &&
            (!int.TryParse(wanted.Trim(), out countWanted) || countWanted < 0))
        {
            throw ActionErrors.Precondition("元素数量要填一个非负整数");
        }

        if (condition is "text" or "url" && wanted.Length == 0)
            throw ActionErrors.Precondition("这个等待条件需要比较值");

        int timeout = BrowserUnitHelpers.Timeout(args, AppState.Browser.DefaultTimeoutMs);
        int interval = Math.Clamp((int)Math.Round(args.Number("intervalMs")), 50, 5_000);

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        var parameters = new JsonObject();
        if (locator != null) parameters["locator"] = locator.ToString();

        bool done = false;
        int count = 0;
        string text = "";
        string url = "";
        string lastReason = "";
        var watch = Stopwatch.StartNew();

        while (true)
        {
            string iterationReason = "";
            try
            {
                switch (condition)
                {
                    case "exists":
                    case "visible":
                    {
                        JsonNode? found = BrowserUnitHelpers.Call(
                            bridge, "element.find", parameters, 15_000, ctx.Token);
                        count = (int)BrowserUnitHelpers.Number(found, "count");
                        bool exists = BrowserUnitHelpers.Bool(found, "found");
                        bool visible = BrowserUnitHelpers.Bool(found, "visible");
                        done = condition == "exists"
                            ? exists
                            : exists && visible;
                        if (!done)
                        {
                            if (!exists)
                                iterationReason = $"没有找到元素：{locator}（共 0 个匹配）";
                            else if (condition == "visible" && !visible)
                                iterationReason = BrowserUnitHelpers.Text(found, "reason") is { Length: > 0 } r
                                    ? r
                                    : $"匹配 {count} 个元素，但没有一个可见";
                            else if (condition == "visible")
                                iterationReason = $"匹配 {count} 个元素，选中的元素不可见";
                        }
                        break;
                    }

                    case "hidden":
                    {
                        JsonNode? found = BrowserUnitHelpers.Call(
                            bridge, "element.find", parameters, 15_000, ctx.Token);
                        count = (int)BrowserUnitHelpers.Number(found, "count");
                        bool exists = BrowserUnitHelpers.Bool(found, "found");
                        bool visible = BrowserUnitHelpers.Bool(found, "visible");
                        done = !exists || !visible;
                        if (!done)
                            iterationReason = $"匹配 {count} 个元素，元素仍然可见";
                        break;
                    }

                    case "text":
                    {
                        JsonNode? found = BrowserUnitHelpers.Call(
                            bridge, "element.getText", parameters, 15_000, ctx.Token);
                        count = (int)BrowserUnitHelpers.Number(found, "count");
                        text = BrowserUnitHelpers.Text(found, "text");
                        done = text.Contains(wanted, StringComparison.Ordinal);
                        if (!done)
                            iterationReason = $"文本不包含「{wanted}」（当前文本：{text}；匹配 {count} 个元素）";
                        break;
                    }

                    case "url":
                    {
                        JsonNode? info = BrowserUnitHelpers.Call(
                            bridge, "page.info", parameters, 15_000, ctx.Token);
                        url = BrowserUnitHelpers.Text(info?["tab"], "url");
                        done = url.Contains(wanted, StringComparison.OrdinalIgnoreCase);
                        if (!done)
                            iterationReason = $"地址不包含「{wanted}」（当前地址：{url}）";
                        break;
                    }

                    case "count":
                    {
                        JsonNode? found = BrowserUnitHelpers.Call(
                            bridge, "element.getCount", parameters, 15_000, ctx.Token);
                        count = (int)BrowserUnitHelpers.Number(found, "count");
                        done = count == countWanted;
                        if (!done)
                            iterationReason = $"当前匹配 {count} 个元素，要等 {countWanted} 个";
                        break;
                    }
                }
            }
            catch (ActionException ex)
                when (ex.Kind is ActionErrorKind.notFound or ActionErrorKind.timeout)
            {
                // 元素还没出现 / 单次探测超时：都按「还没达成」继续等，
                // 整体期限到了才由下面的 done=false 收尾。
                done = condition == "hidden" && ex.Kind == ActionErrorKind.notFound;
                if (!done) iterationReason = ex.Message;
            }

            if (done)
            {
                lastReason = "";
                break;
            }
            if (iterationReason.Length > 0) lastReason = iterationReason;
            if (timeout == 0) break;
            if (timeout > 0 && watch.ElapsedMilliseconds >= timeout) break;

            ctx.EnterIteration();
            if (!ctx.Wait(interval))
                throw new ActionAbortedException("已停止", userCancelled: true);
        }

        ctx.SetOutput("done", Value.FromBool(done));
        ctx.SetOutput("count", Value.FromNumber(count));
        ctx.SetOutput("text", Value.FromText(text));
        ctx.SetOutput("url", Value.FromText(url));
        ctx.SetOutput("elapsedMs", Value.FromNumber(watch.ElapsedMilliseconds));
        ctx.SetOutput("lastReason", Value.FromText(done ? "" : lastReason));
    }

    private void ExecuteWaitResponse(StepContext ctx, StepArgs args)
    {
        int timeout = BrowserUnitHelpers.Timeout(args, 15000);
        int interval = Math.Clamp((int)Math.Round(args.Number("intervalMs")), 50, 5_000);
        string urlContains = args.Text("urlContains").Trim();
        int status = Math.Max(0, (int)Math.Round(args.Number("status")));
        if (status > 0 && (status < 100 || status > 599))
            throw ActionErrors.Precondition("状态码要在 100–599 之间（0 = 任意）");

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);

        string tabText = args.Text("tab").Trim();
        int tabId;
        if (tabText.Length > 0 && int.TryParse(tabText, out int parsed))
        {
            tabId = parsed;
        }
        else
        {
            if (tabText.Length > 0)
                throw ActionErrors.Precondition("标签页 id 必须是数字：" + tabText);
            JsonNode? info = BrowserUnitHelpers.Call(bridge, "tabs.info", new JsonObject(),
                15_000, ctx.Token);
            tabId = (int)BrowserUnitHelpers.Number(info?["tab"], "id");
            if (tabId <= 0) throw ActionErrors.Precondition("拿不到当前标签页");
        }

        var query = new JsonObject { ["tab"] = tabId };
        if (urlContains.Length > 0) query["urlContains"] = urlContains;

        JsonNode? baseline = BrowserUnitHelpers.Call(bridge, "network.list", query,
            15_000, ctx.Token);
        long startSeq = (long)BrowserUnitHelpers.Number(baseline, "seq");

        var watch = Stopwatch.StartNew();
        while (true)
        {
            JsonNode? snapshot = BrowserUnitHelpers.Call(bridge, "network.list", query,
                15_000, ctx.Token);
            JsonNode? hit = FindResponse(snapshot?["items"] as JsonArray, startSeq, status);
            if (hit != null)
            {
                ctx.SetOutput("url", Value.FromText(BrowserUnitHelpers.Text(hit, "url")));
                ctx.SetOutput("status", Value.FromNumber(BrowserUnitHelpers.Number(hit, "status")));
                ctx.SetOutput("method", Value.FromText(BrowserUnitHelpers.Text(hit, "method")));
                ctx.SetOutput("type", Value.FromText(BrowserUnitHelpers.Text(hit, "type")));
                ctx.SetOutput("elapsedMs", Value.FromNumber(watch.ElapsedMilliseconds));
                return;
            }

            if (timeout > 0 && watch.ElapsedMilliseconds >= timeout) break;
            ctx.EnterIteration();
            if (!ctx.Wait(interval))
                throw new ActionAbortedException("已停止", userCancelled: true);
        }

        throw ActionErrors.Timeout(
            $"等待响应超时（{timeout}ms）：{urlContains}" +
            (status > 0 ? " 状态 " + status : ""));
    }

    private static JsonNode? FindResponse(JsonArray? items, long startSeq, int status)
    {
        if (items == null) return null;
        foreach (JsonNode? item in items)
        {
            if (item == null) continue;
            if ((long)BrowserUnitHelpers.Number(item, "seq") <= startSeq) continue;
            int code = (int)BrowserUnitHelpers.Number(item, "status");
            if (status == 0 || code == status) return item;
        }
        return null;
    }

    private void ExecuteGetText(StepContext ctx, StepArgs args)
    {
        BrowserLocator locator = BrowserLocator.Parse(args.Text("locator"))
            .WithIndex((int)Math.Round(args.Number("index")));
        int timeout = BrowserUnitHelpers.Timeout(args, AppState.Browser.DefaultTimeoutMs);
        int interval = Math.Clamp((int)Math.Round(args.Number("intervalMs")), 50, 5_000);

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        var parameters = new JsonObject { ["locator"] = locator.ToString() };

        JsonNode? result = BrowserUnitHelpers.CallWithWait(
            bridge, "element.getText", parameters, timeout, interval, ctx, locator);

        ctx.SetOutput("text", Value.FromText(BrowserUnitHelpers.Text(result, "text")));
        ctx.SetOutput("values", BrowserUnitHelpers.JsonValue(result?["values"], Value.FromList()));
        ctx.SetOutput("count", Value.FromNumber(BrowserUnitHelpers.Number(result, "count")));
    }

    private void ExecuteGetValue(StepContext ctx, StepArgs args)
    {
        BrowserLocator locator = BrowserLocator.Parse(args.Text("locator"));
        int timeout = BrowserUnitHelpers.Timeout(args, AppState.Browser.DefaultTimeoutMs);
        int interval = Math.Clamp((int)Math.Round(args.Number("intervalMs")), 50, 5_000);

        var parameters = new JsonObject { ["locator"] = locator.ToString() };
        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        JsonNode? result = BrowserUnitHelpers.CallWithWait(
            bridge, "element.getValue", parameters, timeout, interval, ctx, locator);

        ctx.SetOutput("value", Value.FromText(BrowserUnitHelpers.Text(result, "value")));
        ctx.SetOutput("count", Value.FromNumber(BrowserUnitHelpers.Number(result, "count")));
    }

    private void ExecuteGetAttribute(StepContext ctx, StepArgs args)
    {
        BrowserLocator locator = BrowserLocator.Parse(args.Text("locator"));
        string attribute = args.Text("attribute").Trim();
        if (attribute.Length == 0) throw ActionErrors.Precondition("属性名为空");

        int timeout = BrowserUnitHelpers.Timeout(args, AppState.Browser.DefaultTimeoutMs);
        int interval = Math.Clamp((int)Math.Round(args.Number("intervalMs")), 50, 5_000);

        var parameters = new JsonObject
        {
            ["locator"] = locator.ToString(),
            ["attribute"] = attribute,
            ["property"] = args.Bool("property"),
        };

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        JsonNode? result = BrowserUnitHelpers.CallWithWait(
            bridge, "element.getAttribute", parameters, timeout, interval, ctx, locator);

        ctx.SetOutput("value", Value.FromText(BrowserUnitHelpers.Text(result, "value")));
        ctx.SetOutput("values", BrowserUnitHelpers.JsonValue(result?["values"], Value.FromList()));
        ctx.SetOutput("count", Value.FromNumber(BrowserUnitHelpers.Number(result, "count")));
    }

    private void ExecuteGetCount(StepContext ctx, StepArgs args)
    {
        BrowserLocator locator = BrowserLocator.Parse(args.Text("locator"));
        int timeout = BrowserUnitHelpers.Timeout(args, AppState.Browser.DefaultTimeoutMs);

        var parameters = new JsonObject { ["locator"] = locator.ToString() };
        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        JsonNode? result = BrowserUnitHelpers.Call(
            bridge, "element.getCount", parameters, timeout <= 0 ? 15_000 : timeout, ctx.Token);

        ctx.SetOutput("count", Value.FromNumber(BrowserUnitHelpers.Number(result, "count")));
        ctx.SetOutput("found", Value.FromBool(BrowserUnitHelpers.Bool(result, "found")));
    }

    private void ExecuteGetHtml(StepContext ctx, StepArgs args)
    {
        string rawLocator = args.Text("locator").Trim();
        int timeout = BrowserUnitHelpers.Timeout(args, AppState.Browser.DefaultTimeoutMs);
        int interval = Math.Clamp((int)Math.Round(args.Number("intervalMs")), 50, 5_000);
        int maxChars = Math.Clamp((int)Math.Round(args.Number("maxChars")), 100, 4_000_000);

        var parameters = new JsonObject
        {
            ["outer"] = args.Bool("outer"),
            ["maxChars"] = maxChars,
        };

        BrowserLocator? locator = null;
        if (rawLocator.Length > 0)
        {
            locator = BrowserLocator.Parse(rawLocator);
            parameters["locator"] = locator.ToString();
        }

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        JsonNode? result = locator == null
            ? BrowserUnitHelpers.Call(bridge, "element.getHtml", parameters,
                timeout <= 0 ? 15_000 : timeout, ctx.Token)
            : BrowserUnitHelpers.CallWithWait(
                bridge, "element.getHtml", parameters, timeout, interval, ctx, locator);

        ctx.SetOutput("html", Value.FromText(BrowserUnitHelpers.Text(result, "html")));
        ctx.SetOutput("length", Value.FromNumber(BrowserUnitHelpers.Number(result, "length")));
        ctx.SetOutput("truncated", Value.FromBool(BrowserUnitHelpers.Bool(result, "truncated")));
        ctx.SetOutput("tag", Value.FromText(BrowserUnitHelpers.Text(result, "tag")));
        ctx.SetOutput("count", Value.FromNumber(BrowserUnitHelpers.Number(result, "count")));
    }
}
