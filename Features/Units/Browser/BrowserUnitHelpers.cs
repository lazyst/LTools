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
                if (timeoutMs == 0) throw;
                if (timeoutMs > 0 && watch.ElapsedMilliseconds >= timeoutMs)
                    throw ActionErrors.Timeout($"在 {timeoutMs}ms 内没有找到网页元素：{locator}");

                ctx.EnterIteration();
                if (!ctx.Wait(Math.Clamp(intervalMs, 50, 5_000)))
                    throw new ActionAbortedException("已停止", userCancelled: true);
            }
        }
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
