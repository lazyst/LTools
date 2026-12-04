using LTools.Core.Actions;
using LTools.Features.Browser;

namespace LTools.Features.Units.Browser;

/// <summary>浏览器状态：列出已连接的扩展实例。</summary>
public sealed class BrowserStatusUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "browser.status",
        Name = "浏览器状态",
        Category = "浏览器",
        Icon = "globe",
        Description = "列出已连接的浏览器扩展（浏览器 / profile / 版本）；没有时提示怎么安装扩展",
        Inputs = Array.Empty<InputSpec>(),
        Outputs = new[]
        {
            new OutputSpec("browsers", "已连接的浏览器", ValueKind.list, "browsers",
                Description: "每项含 browser / profile / session / version / extension / pid"),
            new OutputSpec("count", "数量", ValueKind.number, "browserCount",
                Description: "已连接的浏览器实例数"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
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
}
