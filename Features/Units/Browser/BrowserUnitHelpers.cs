using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Features.Browser;

namespace LTools.Features.Units.Browser;

/// <summary>浏览器动作单元共用的小工具：超时、会话、错误翻译、JSON → Value。</summary>
internal static class BrowserUnitHelpers
{
    /// <summary>
    /// <c>timeoutMs</c>：0 = 用单元默认值（元素类传设置里的默认超时）；-1 = 一直等；正数 = 毫秒。
    /// </summary>
    public static int Timeout(StepArgs args, int fallback)
    {
        double raw = 0;
        if (args.Has("timeoutMs"))
        {
            // 数字输入框被清空时按 0（用默认值）处理，别抛「」不是数字。
            string text = args.Text("timeoutMs").Trim();
            if (text.Length > 0 &&
                !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out raw))
            {
                throw ActionErrors.Precondition("timeoutMs 不是数字：" + text);
            }
        }

        if (raw < 0) return -1;
        if (raw == 0) return Math.Clamp(fallback, 100, Timeouts.MaxMs);
        return (int)Math.Clamp(Math.Round(raw), 1, Timeouts.MaxMs);
    }

    /// <summary>
    /// 「打开网页」的 <c>active</c> 三态：<c>foreground</c> / <c>background</c>，
    /// 其余（含空、<c>auto</c>、拼错的值）一律跟随设置里的「打开网页默认后台」。
    /// </summary>
    public static bool OpenInBackground(string mode) => (mode ?? "").Trim().ToLowerInvariant() switch
    {
        "foreground" => false,
        "background" => true,
        _ => AppState.Browser.OpenInBackground,
    };

    /// <summary>
    /// 后台打开要求扩展 ≥ 1.6.2：只有它按运行记住「当前标签」。旧扩展不认 <c>runScope</c>，
    /// 后台打开后留空 tab 的步骤会打到用户正在看的页面上，必须提前挡住。
    /// </summary>
    public static bool SupportsBackgroundOpen(string? extensionVersion) =>
        Version.TryParse((extensionVersion ?? "").Trim(), out Version? version) &&
        version >= new Version(1, 6, 2);

    /// <summary>
    /// 「跟随新标签页」要求扩展 ≥ 1.6.3：只有它收养页面开的新标签并把活动标签还给你。
    /// 旧扩展勾了也跟不过去，还会让弹窗抢走你的标签，所以直接报错。
    /// </summary>
    public static bool SupportsFollowNewTab(string? extensionVersion) =>
        Version.TryParse((extensionVersion ?? "").Trim(), out Version? version) &&
        version >= new Version(1, 6, 3);

    /// <summary>
    /// 网页元素相关的扩展协议（表单定位、可见优先、多候选、探针诊断）要扩展 ≥ 1.7.0。
    /// 旧扩展连新程序时直接给出升级 / 重新加载提示，别让新语法与新匹配规则静默失效。
    /// </summary>
    public static bool SupportsElementV17(string? extensionVersion) =>
        Version.TryParse((extensionVersion ?? "").Trim(), out Version? version) &&
        version >= new Version(1, 7, 0);

    public static string ElementExtensionMessage(string? extensionVersion, string what = "网页元素操作")
    {
        string current = string.IsNullOrWhiteSpace(extensionVersion) ? "版本未知" : extensionVersion.Trim();
        return $"{what}需要浏览器扩展 1.7.0 或更新（当前 {current}）：" +
               "设置 → 连接 → 浏览器连接 → 安装 / 修复扩展，再到扩展页点「重新加载」";
    }

    public static void RequireElementExtension(string? extensionVersion, string what = "网页元素操作")
    {
        if (!SupportsElementV17(extensionVersion))
            throw ActionErrors.Precondition(ElementExtensionMessage(extensionVersion, what));
    }

    public static BrowserBridge Bridge(StepArgs args, int timeoutMs)
    {
        if (!AppState.Browser.Enabled)
        {
            throw ActionErrors.Precondition(
                "浏览器连接没有开启：设置 → 连接 → 浏览器连接 → 勾选「允许动作控制浏览器」。");
        }

        string session = args.Text("session").Trim();
        try
        {
            return BrowserSessions.Require(session, Math.Max(3_000, timeoutMs > 0 ? timeoutMs : 5_000));
        }
        catch (BrowserException ex)
        {
            throw Translate(ex);
        }
    }

    /// <summary>
    /// 单元执行里用这个重载：顺带把「本次运行」标到桥接上，扩展只认同一次运行记住的标签。
    /// 子动作取最外层运行的 id，父子之间共用一份「当前标签」。
    /// </summary>
    public static BrowserBridge Bridge(StepContext ctx, StepArgs args, int timeoutMs)
    {
        BrowserBridge bridge = Bridge(args, timeoutMs);
        bridge.RunScope = RootRunScope(ctx);
        // 显式 tab（单元声明了 tab 参数才有）：留空 = 扩展按「本次运行记住的标签 → 活动标签」解析。
        bridge.Tab = args.Has("tab") ? args.Text("tab").Trim() : "";
        return bridge;
    }

    private static string RootRunScope(StepContext ctx)
    {
        ActionRunOptions options = ctx.State.Options;
        return options.AncestorRunIds.Count > 0 ? options.AncestorRunIds[0] : options.RunId;
    }

    public static JsonNode? Call(BrowserBridge bridge, string method, JsonObject parameters,
        int timeoutMs, CancellationToken token)
    {
        if (method.StartsWith("element.", StringComparison.Ordinal))
            RequireElementExtension(bridge.Host.ExtensionVersion);
        try
        {
            return bridge.Call(method, parameters, timeoutMs, token);
        }
        catch (BrowserException ex)
        {
            throw Translate(ex);
        }
    }

    public static Exception Translate(BrowserException ex) => ex.Code switch
    {
        "notfound" => ActionErrors.NotFound(ex.Message, ex),
        "timeout" => ActionErrors.Timeout(ex.Message, ex),
        "precondition" => ActionErrors.Precondition(ex.Message, ex),
        // 扩展里的脚本异常 / 未知命令 / 内部错误不是前置条件，别让 @retryOn=precondition 重试。
        _ => new ActionException(ex.Message, ex),
    };

    /// <summary>真正发出页面写操作时进注入闸（点击 / 输入 / 下拉 / 上传 …）；读与 script 不进。</summary>
    public static JsonNode? CallGated(BrowserBridge bridge, InputKind kind, string method,
        JsonObject parameters, int timeoutMs, CancellationToken token)
    {
        using (InputGate.Enter(kind, token))
            return Call(bridge, method, parameters, timeoutMs, token);
    }

    /// <summary>
    /// 反复调用一个命中类命令，直到成功或超时；超时抛 <see cref="ActionErrors.Timeout"/>。
    /// </summary>
    /// <remarks>
    /// <c>timeoutMs</c>：<c>-1</c> 一直等（按停止热键结束），正数 = 毫秒；
    /// <c>0</c> 在 <see cref="Timeout"/> 里已归一成默认值，不会传到这里。
    /// 轮询走 <c>ctx.Wait</c>，停止热键能打断。
    /// </remarks>
    public static JsonNode? CallWithWait(BrowserBridge bridge, string method, JsonObject parameters,
        int timeoutMs, int intervalMs, StepContext ctx, BrowserLocator locator,
        int callTimeoutMs = 15_000, InputKind? gate = null)
    {
        var watch = Stopwatch.StartNew();
        string lastReason = "";
        while (true)
        {
            try
            {
                return gate is InputKind kind
                    ? CallGated(bridge, kind, method, parameters, callTimeoutMs, ctx.Token)
                    : Call(bridge, method, parameters, callTimeoutMs, ctx.Token);
            }
            catch (ActionException ex) when (ex.Kind == ActionErrorKind.notFound)
            {
                lastReason = ex.Message;
                if (timeoutMs == 0)
                    throw ActionErrors.NotFound(
                        DescribeFailure(bridge, parameters, locator, 0, watch.ElapsedMilliseconds,
                            lastReason, ctx), ex);
                if (timeoutMs > 0 && watch.ElapsedMilliseconds >= timeoutMs)
                    throw ActionErrors.Timeout(
                        DescribeFailure(bridge, parameters, locator, timeoutMs,
                            watch.ElapsedMilliseconds, lastReason, ctx));

                ctx.EnterIteration();
                if (!ctx.Wait(Math.Clamp(intervalMs, 50, 5_000)))
                    throw new ActionAbortedException("已停止", userCancelled: true);
            }
        }
    }

    /// <summary>
    /// 失败 / 超时收尾：只在最后一次补一次只读 <c>element.getCount</c> 与 <c>page.info</c>，
    /// 把等了多久、最后原因、当前匹配数、页面标题与地址合进错误，别在每轮轮询里多问。
    /// </summary>
    private static string DescribeFailure(BrowserBridge bridge, JsonObject parameters,
        BrowserLocator locator, int timeoutMs, long elapsedMs, string lastReason, StepContext ctx)
    {
        string reason = string.IsNullOrWhiteSpace(lastReason) ? "没有找到元素" : lastReason.Trim();
        string count = "未知";
        try
        {
            var countParams = new JsonObject { ["locator"] = locator.ToString() };
            CopyTab(parameters, countParams);
            JsonNode? result = bridge.Call("element.getCount", countParams, 3_000, ctx.Token);
            if (result?["count"] is JsonValue value &&
                value.TryGetValue<double>(out double total) && double.IsFinite(total))
                count = ((long)Math.Round(total)).ToString(CultureInfo.InvariantCulture);
        }
        catch
        {
            // 诊断本身失败不掩盖原错误。
        }

        string page = "未知";
        try
        {
            var infoParams = new JsonObject();
            CopyTab(parameters, infoParams);
            JsonNode? info = bridge.Call("page.info", infoParams, 3_000, ctx.Token);
            JsonNode? tab = info?["tab"];
            string title = BrowserBridge.Text(tab, "title").Trim();
            string url = BrowserBridge.Text(tab, "url").Trim();
            if (title.Length > 0 && url.Length > 0) page = title + "（" + url + "）";
            else if (title.Length > 0) page = title;
            else if (url.Length > 0) page = url;
        }
        catch
        {
            // 页面已关 / 桥断：保留「未知」。
        }

        string waited = timeoutMs > 0
            ? $"在 {timeoutMs}ms 内没有找到网页元素（实际等了 {elapsedMs}ms）"
            : $"没有找到网页元素（等了 {elapsedMs}ms）";
        return $"{waited}：{locator}；最后原因：{reason}；当前匹配数：{count}；页面：{page}";
    }

    private static void CopyTab(JsonObject source, JsonObject target)
    {
        if (source.TryGetPropertyValue("tab", out JsonNode? tab) && tab != null)
            target["tab"] = tab.DeepClone();
    }

    /// <summary>标签页类命令的参数：<c>tab</c> 留空 = 当前活动标签。</summary>
    public static JsonObject TabParameters(StepArgs args)
    {
        var parameters = new JsonObject();
        string tab = args.Text("tab").Trim();
        if (tab.Length == 0) return parameters;

        if (int.TryParse(tab, out int id)) parameters["tab"] = id;
        else parameters["tab"] = tab;
        return parameters;
    }

    public static void SetTabOutputs(StepContext ctx, JsonNode? result)
    {
        JsonNode? tab = result?["tab"];
        ctx.SetOutput("tab", Value.FromNumber(Number(tab, "id")));
        ctx.SetOutput("url", Value.FromText(Text(tab, "url")));
        ctx.SetOutput("title", Value.FromText(Text(tab, "title")));
        ctx.SetOutput("status", Value.FromText(Text(tab, "status")));
    }

    public static Value JsonValue(JsonNode? node, Value? fallback = null)
    {
        if (node == null) return fallback ?? Value.Empty;

        try
        {
            using JsonDocument doc = JsonDocument.Parse(node.ToJsonString());
            return ValueJsonConverter.FromElement(doc.RootElement.Clone());
        }
        catch
        {
            return Value.FromText(node.ToString());
        }
    }

    public static string Text(JsonNode? node, string key) => BrowserBridge.Text(node, key);

    public static double Number(JsonNode? node, string key) => BrowserBridge.Number(node, key);

    public static bool Bool(JsonNode? node, string key) =>
        node?[key]?.GetValue<bool>() ?? false;
}
