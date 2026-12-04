using LTools.Core.Actions;
using LTools.Features.Browser;

namespace LTools.Features.Units.Browser;

/// <summary>断开浏览器桥（不关闭浏览器）。</summary>
public sealed class BrowserCloseUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "browser.close",
        Name = "断开浏览器",
        Category = "浏览器",
        Icon = "stop",
        Description = "断开 LTools 与浏览器的连接；浏览器与标签页保持不动",
        Inputs = new[]
        {
            BrowserInputs.Session(),
        },
        Outputs = new[]
        {
            new OutputSpec("closed", "已断开", ValueKind.@bool),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        bool closed = BrowserSessions.Detach(args.Text("session").Trim());
        ctx.SetOutput("closed", Value.FromBool(closed));
    }
}
