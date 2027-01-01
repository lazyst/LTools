using System;
using System.Collections.Generic;
using LTools.Core.Actions;
using LTools.Features.Panel;

namespace LTools.Features.Units.Tools;

/// <summary>超级面板模块（<c>ltools.panel</c>）：打开 / 关闭；面板窗口只在界面宿主里。</summary>
public sealed class PanelModuleUnit : IStepUnit
{
    private static readonly ActionErrorKind[] Failures =
    {
        ActionErrorKind.unknown, ActionErrorKind.precondition,
    };

    public UnitSpec Spec { get; } = new()
    {
        Key = "ltools.panel",
        Name = "超级面板",
        Category = "LTools 功能",
        Icon = "panel",
        Description = "打开（可指定停在哪一页）或关闭超级面板；面板窗口在界面宿主里",
        Kind = UnitKind.action,
        DefaultOperation = "open",
        Operations = new[]
        {
            new OperationSpec("open", "打开面板", new[] { "page" }, Array.Empty<string>(),
                UnitKind.action, false, Failures, false,
                new[] { "打开面板", "panel open", "open panel" },
                "打开超级面板；可以指定停在哪一页（动作 / 暂存区 / 内置功能），默认上次那一页",
                "{\"name\":\"打开面板到暂存区\",\"steps\":[{\"unit\":\"ltools.panel\",\"in\":{\"operation\":\"open\",\"page\":\"stash\"}}]}"),
            new OperationSpec("close", "关闭面板", Array.Empty<string>(), Array.Empty<string>(),
                UnitKind.action, false, Failures, false,
                new[] { "关闭面板", "panel close", "close panel" },
                "关闭超级面板（即使钉住也真关）",
                "{\"name\":\"关闭面板\",\"steps\":[{\"unit\":\"ltools.panel\",\"in\":{\"operation\":\"close\"}}]}"),
        },
        Inputs = new[]
        {
            new InputSpec("page", "停在哪页", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("last"),
                Options: new[] { "last", "actions", "stash", "features" },
                Labels: new Dictionary<string, string>
                {
                    ["last"] = "上次的页",
                    ["actions"] = "动作",
                    ["stash"] = "暂存区",
                    ["features"] = "内置功能",
                }),
        },
        Outputs = Array.Empty<OutputSpec>(),
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string raw = args.Text("operation").Trim();
        string op = raw.Length == 0 ? Spec.DefaultOperation ?? "" : Spec.Operation(raw)?.Key ?? raw;
        switch (op)
        {
            case "open":
                string page = args.Text("page").Trim().ToLowerInvariant();
                if (page == "last") page = "";
                PanelLauncher.ShowPage(page);
                break;
            case "close":
                PanelLauncher.Close();
                break;
            default:
                throw new ActionException($"未知面板操作：{raw}");
        }
    }
}
