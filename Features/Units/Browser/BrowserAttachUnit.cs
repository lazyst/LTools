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
                Description: "chrome / edge / brave / vivaldi / chromium；留空 = 设置里的默认浏览器"),
            new InputSpec("profile", "Profile", ValueKind.text,
                Description: "扩展握手里的环境名；留空 = 不限"),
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
        string browser = args.Text("browser").Trim();
        string profile = args.Text("profile").Trim();
        int timeout = BrowserUnitHelpers.Timeout(args, 5000);

        IReadOnlyList<BrowserHostInfo> hosts = BrowserSessions.Hosts();
        BrowserHostInfo? host = hosts.FirstOrDefault(item =>
            (browser.Length == 0 ||
             string.Equals(item.Browser, browser, StringComparison.OrdinalIgnoreCase)) &&
            (profile.Length == 0 ||
             string.Equals(item.Profile, profile, StringComparison.OrdinalIgnoreCase)));

        if (host == null)
        {
            throw ActionErrors.Precondition(
                "没有找到已连接的浏览器。请确认 LTools 浏览器扩展已安装、启用，并且浏览器正在运行。");
        }

        BrowserBridge bridge;
        try
        {
            bridge = BrowserSessions.Attach(host, timeout);
        }
        catch (BrowserException ex)
        {
            throw BrowserUnitHelpers.Translate(ex);
        }

        ctx.SetOutput("session", Value.FromText(bridge.SessionId));
        ctx.SetOutput("browser", Value.FromText(bridge.Host.Browser));
        ctx.SetOutput("version", Value.FromText(bridge.Host.HostVersion));
        ctx.SetOutput("extension", Value.FromText(bridge.Host.ExtensionVersion));
    }
}
