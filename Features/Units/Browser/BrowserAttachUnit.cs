using LTools.Core;
using LTools.Core.Actions;
using LTools.Features.Browser;

namespace LTools.Features.Units.Browser;

/// <summary>连接一个已运行扩展的浏览器。</summary>
public sealed class BrowserAttachUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "browser.attach",
        Name = "连接浏览器",
        Category = "浏览器",
        Icon = "globe",
        Description = "连接一个已启用扩展现的浏览器；后续步骤用返回的 session，留空则自动用最近一个",
        Inputs = new[]
        {
            new InputSpec("browser", "浏览器", ValueKind.text, InputEditor.text,
                Description: "chrome / edge / brave / vivaldi / chromium；留空 = 设置里的默认浏览器",
                SpecialValues: SpecialValueList.Of(("设置里的默认浏览器", "", null))),
            new InputSpec("profile", "Profile", ValueKind.text,
                Description: "扩展握手里的环境名；留空 = 不限",
                SpecialValues: SpecialValueList.Of(("不限（任意 Profile）", "", null))),
            BrowserInputs.Timeout(5000, "连接超时毫秒"),
        },
        Outputs = new[]
        {
            new OutputSpec("session", "会话", ValueKind.text, "browserSession",
                Description: "传给后续浏览器步骤；留空时用最近一个"),
            new OutputSpec("browser", "浏览器", ValueKind.text, "browserName"),
            new OutputSpec("version", "浏览器桥版本", ValueKind.text),
            new OutputSpec("extension", "扩展版本", ValueKind.text),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        if (!AppState.Browser.Enabled)
            throw ActionErrors.Precondition("浏览器自动化已在设置里关闭，动作不能连接浏览器");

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
}
