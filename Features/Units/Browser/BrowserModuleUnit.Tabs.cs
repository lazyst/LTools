using System.Text.Json.Nodes;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Features.Browser;

namespace LTools.Features.Units.Browser;

public sealed partial class BrowserModuleUnit
{
    private void ExecuteStatus(StepContext ctx)
    {
        IReadOnlyList<BrowserHostInfo> hosts = BrowserSessions.Hosts();

        ctx.SetOutput("browsers", Value.FromList(hosts.Select(host =>
            Value.FromObject(new Dictionary<string, Value>
            {
                ["browser"] = Value.FromText(host.Browser),
                ["profile"] = Value.FromText(host.Profile),
                ["session"] = Value.FromText(host.Pipe),
                ["version"] = Value.FromText(host.HostVersion),
                ["extension"] = Value.FromText(host.ExtensionVersion),
                ["pid"] = Value.FromNumber(host.Pid),
            }))));

        ctx.SetOutput("count", Value.FromNumber(hosts.Count));
    }

    private void ExecuteAttach(StepContext ctx, StepArgs args)
    {
        if (!AppState.Browser.Enabled)
            throw ActionErrors.Precondition("浏览器连接已在设置里关闭，动作不能连接浏览器");

        string browser = args.Text("browser").Trim();
        string profile = args.Text("profile").Trim();
        int timeout = BrowserUnitHelpers.Timeout(args, 5000);

        BrowserHostInfo? FindHost()
        {
            IReadOnlyList<BrowserHostInfo> hosts = BrowserSessions.Hosts();
            if (browser.Length > 0)
            {
                return hosts.FirstOrDefault(item =>
                    string.Equals(item.Browser, browser, StringComparison.OrdinalIgnoreCase) &&
                    (profile.Length == 0 ||
                     string.Equals(item.Profile, profile, StringComparison.OrdinalIgnoreCase)));
            }

            if (profile.Length > 0)
            {
                BrowserHostInfo? byProfile = hosts.FirstOrDefault(item =>
                    string.Equals(item.Profile, profile, StringComparison.OrdinalIgnoreCase));
                if (byProfile != null) return byProfile;
            }

            // 留空 = 设置里的默认浏览器（auto = 最近连接）；别直接取最近启动的那一个。
            BrowserHostInfo? picked = BrowserHostRegistry.Pick(
                AppState.Browser.DefaultBrowser, BrowserSessions.HostsDirOverride);
            if (picked == null) return null;
            return profile.Length == 0 ||
                   string.Equals(picked.Profile, profile, StringComparison.OrdinalIgnoreCase)
                ? picked
                : null;
        }

        BrowserBridge bridge;
        if (timeout < 0)
        {
            // -1 = 一直等：扩展可能还没连上 / Host 正在重启，按停止热键结束。
            while (true)
            {
                BrowserHostInfo? candidate = FindHost();
                if (candidate != null)
                {
                    try
                    {
                        bridge = BrowserSessions.Attach(candidate, 5_000);
                        break;
                    }
                    catch (BrowserException)
                    {
                        // 发现文件还在、Host 还没准备好：下一轮再试。
                    }
                }

                ctx.EnterIteration();
                if (!ctx.Wait(300))
                    throw new ActionAbortedException("已停止", userCancelled: true);
            }
        }
        else
        {
            BrowserHostInfo? host = FindHost();
            if (host == null)
            {
                throw ActionErrors.Precondition(
                    "没有找到已连接的浏览器。请确认 LTools 浏览器扩展已安装、启用，并且浏览器正在运行。");
            }

            try
            {
                bridge = BrowserSessions.Attach(host, timeout);
            }
            catch (BrowserException ex)
            {
                throw BrowserUnitHelpers.Translate(ex);
            }
        }

        ctx.SetOutput("session", Value.FromText(bridge.SessionId));
        ctx.SetOutput("browser", Value.FromText(bridge.Host.Browser));
        ctx.SetOutput("version", Value.FromText(bridge.Host.HostVersion));
        ctx.SetOutput("extension", Value.FromText(bridge.Host.ExtensionVersion));
    }

    private void ExecuteOpen(StepContext ctx, StepArgs args)
    {
        string url = args.Text("url").Trim();
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) ||
            uri.Scheme is not ("http" or "https" or "file" or "about"))
        {
            throw ActionErrors.Precondition($"网址要写成完整的 http(s)://、file: 或 about:（当前：{url}）");
        }

        int timeout = BrowserUnitHelpers.Timeout(args, 15000);
        int requestTimeout = timeout < 0 ? Timeouts.MaxMs : timeout <= 0 ? 15000 : timeout;
        bool newTab = args.Bool("newTab");
        bool background = BrowserUnitHelpers.OpenInBackground(args.Text("active"));
        bool waitLoad = args.Bool("waitLoad");

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        if (background && !BrowserUnitHelpers.SupportsBackgroundOpen(bridge.Host.ExtensionVersion))
        {
            throw ActionErrors.Precondition(
                "后台打开需要浏览器扩展 1.6.2 或更新（扩展 " +
                (bridge.Host.ExtensionVersion.Length == 0 ? "版本未知" : bridge.Host.ExtensionVersion) +
                "）：设置 → 连接 → 浏览器连接 → 安装 / 修复扩展，再到扩展页点「重新加载」");
        }

        var parameters = new JsonObject
        {
            ["url"] = url,
            ["active"] = !background,
            ["waitLoad"] = waitLoad,
            ["timeoutMs"] = requestTimeout,
        };

        JsonNode? result = BrowserUnitHelpers.Call(bridge,
            newTab ? "tabs.create" : "page.navigate", parameters, requestTimeout, ctx.Token);

        JsonNode? tab = result?["tab"];
        ctx.SetOutput("tab", Value.FromNumber(BrowserUnitHelpers.Number(tab, "id")));
        ctx.SetOutput("url", Value.FromText(BrowserUnitHelpers.Text(tab, "url")));
        ctx.SetOutput("title", Value.FromText(BrowserUnitHelpers.Text(tab, "title")));
        ctx.SetOutput("session", Value.FromText(bridge.SessionId));
    }

    private void ExecuteNewWindow(StepContext ctx, StepArgs args)
    {
        string url = args.Text("url").Trim();
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) ||
            uri.Scheme is not ("http" or "https" or "file" or "about"))
        {
            throw ActionErrors.Precondition($"网址要写成完整的 http(s)://、file: 或 about:（当前：{url}）");
        }

        int timeout = BrowserUnitHelpers.Timeout(args, 15000);
        var parameters = new JsonObject
        {
            ["url"] = url,
            ["waitLoad"] = args.Bool("waitLoad"),
            ["timeoutMs"] = timeout < 0 ? Timeouts.MaxMs : timeout <= 0 ? 15000 : timeout,
        };

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        JsonNode? result = BrowserUnitHelpers.Call(
            bridge, "tabs.newWindow", parameters,
            timeout < 0 ? Timeouts.MaxMs : timeout <= 0 ? 15000 : timeout, ctx.Token);

        BrowserUnitHelpers.SetTabOutputs(ctx, result);
        ctx.SetOutput("windowId", Value.FromNumber(BrowserUnitHelpers.Number(result, "windowId")));
        ctx.SetOutput("session", Value.FromText(bridge.SessionId));
    }

    private void ExecuteClose(StepContext ctx, StepArgs args)
    {
        bool closed = BrowserSessions.Detach(args.Text("session").Trim());
        ctx.SetOutput("closed", Value.FromBool(closed));
    }

    private void ExecuteCloseTab(StepContext ctx, StepArgs args)
    {
        int timeout = BrowserUnitHelpers.Timeout(args, 5000);
        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);

        var parameters = new JsonObject();
        string tab = args.Text("tab").Trim();
        if (tab.Length > 0)
        {
            if (int.TryParse(tab, out int id)) parameters["tab"] = id;
            else parameters["tab"] = tab;
        }

        JsonNode? result = BrowserUnitHelpers.Call(
            bridge, "tabs.close", parameters, timeout <= 0 ? 5000 : timeout, ctx.Token);

        ctx.SetOutput("closed", Value.FromBool(BrowserUnitHelpers.Bool(result, "closed")));
        ctx.SetOutput("tab", Value.FromNumber(BrowserUnitHelpers.Number(result, "id")));
    }

    private void ExecuteListTabs(StepContext ctx, StepArgs args)
    {
        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, 5000);
        JsonNode? result = BrowserUnitHelpers.Call(
            bridge, "tabs.list", new JsonObject(), 15_000, ctx.Token);

        ctx.SetOutput("tabs", BrowserUnitHelpers.JsonValue(result?["tabs"], Value.FromList()));
        ctx.SetOutput("count", Value.FromNumber(BrowserUnitHelpers.Number(result, "count")));
    }

    private void ExecuteActivateTab(StepContext ctx, StepArgs args)
    {
        int timeout = BrowserUnitHelpers.Timeout(args, 5000);
        var parameters = BrowserUnitHelpers.TabParameters(args);
        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        JsonNode? result = BrowserUnitHelpers.Call(
            bridge, "tabs.activate", parameters, timeout <= 0 ? 15_000 : timeout, ctx.Token);

        BrowserUnitHelpers.SetTabOutputs(ctx, result);
    }

    private void ExecuteReload(StepContext ctx, StepArgs args)
    {
        int timeout = BrowserUnitHelpers.Timeout(args, 15000);
        var parameters = BrowserUnitHelpers.TabParameters(args);
        parameters["bypassCache"] = args.Bool("bypassCache");
        parameters["waitLoad"] = args.Bool("waitLoad");
        parameters["timeoutMs"] = timeout < 0 ? Timeouts.MaxMs : timeout <= 0 ? 15000 : timeout;

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        JsonNode? result = BrowserUnitHelpers.Call(
            bridge, "page.reload", parameters,
            timeout < 0 ? Timeouts.MaxMs : timeout <= 0 ? 15000 : timeout, ctx.Token);

        BrowserUnitHelpers.SetTabOutputs(ctx, result);
    }

    private void ExecuteBack(StepContext ctx, StepArgs args)
    {
        int timeout = BrowserUnitHelpers.Timeout(args, 15000);
        var parameters = BrowserUnitHelpers.TabParameters(args);
        parameters["waitLoad"] = args.Bool("waitLoad");
        parameters["timeoutMs"] = timeout < 0 ? Timeouts.MaxMs : timeout <= 0 ? 15000 : timeout;

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        JsonNode? result = BrowserUnitHelpers.Call(
            bridge, "page.back", parameters,
            timeout < 0 ? Timeouts.MaxMs : timeout <= 0 ? 15000 : timeout, ctx.Token);

        BrowserUnitHelpers.SetTabOutputs(ctx, result);
    }
}
