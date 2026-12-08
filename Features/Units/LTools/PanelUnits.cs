using System;
using System.Collections.Generic;
using System.Linq;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Ai;
using LTools.Features.Panel;

namespace LTools.Features.Units.Tools;

/// <summary>打开超级面板（可指定停在动作 / 暂存区 / 内置功能页）。</summary>
public sealed class PanelOpenUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "ltools.panelOpen",
        Name = "打开面板",
        Category = "LTools 功能",
        Icon = "panel",
        Description = "打开超级面板；可以指定停在哪一页（面板在界面宿主里）",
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
        string page = args.Text("page").Trim().ToLowerInvariant();
        if (page == "last") page = "";
        PanelLauncher.ShowPage(page);
    }
}

/// <summary>关闭超级面板（钉住时也真关）。</summary>
public sealed class PanelCloseUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "ltools.panelClose",
        Name = "关闭面板",
        Category = "LTools 功能",
        Icon = "panel",
        Description = "关闭超级面板（即使钉住也真关）",
        Inputs = Array.Empty<InputSpec>(),
        Outputs = Array.Empty<OutputSpec>(),
    };

    public void Execute(StepContext ctx, StepArgs args) => PanelLauncher.Close();
}

/// <summary>列暂存区里的草稿（动作 / 公共子动作）。</summary>
public sealed class StashListUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "ltools.stashList",
        Name = "列出暂存区",
        Category = "LTools 功能",
        Icon = "stash",
        Description = "列出暂存区里的草稿：Id、名称、类型、状态、步数（只读）",
        Kind = UnitKind.pure,
        Inputs = new[]
        {
            new InputSpec("kind", "类型", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("all"),
                Options: new[] { "all", "action", "subaction" },
                Labels: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["all"] = "全部",
                    ["action"] = "动作",
                    ["subaction"] = "子动作",
                }),
        },
        Outputs = new[]
        {
            new OutputSpec("list", "草稿列表", ValueKind.list,
                Description: "每项 { id, name, kind, status, steps, updatedAt }"),
            new OutputSpec("count", "数量", ValueKind.number),
            new OutputSpec("value", "完整结果", ValueKind.@object),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string kind = args.Text("kind").Trim().ToLowerInvariant();
        bool wantSub = kind == "subaction";
        bool wantAction = kind == "action";

        var rows = new List<Value>();
        foreach (DraftMeta meta in DraftStore.List())
        {
            bool isSub = meta.Kind == DraftKind.subaction;
            if (wantSub != isSub && (wantSub || wantAction)) continue;

            ActionProgram? program = null;
            try { program = DraftStore.Read(meta.Id).Program; }
            catch { /* 坏草稿也列出来，至少能看到它的 Id */ }

            rows.Add(Value.Object(
                ("id", Value.FromText(meta.Id)),
                ("name", Value.FromText(StashOps.DisplayName(meta, program))),
                ("kind", Value.FromText(isSub ? "subaction" : "action")),
                ("status", Value.FromText(meta.Status.ToString())),
                ("steps", Value.FromNumber(program?.Steps.Count ?? 0)),
                ("updatedAt", Value.FromText(meta.UpdatedAt)),
                ("promoted", Value.FromBool(!string.IsNullOrWhiteSpace(meta.PromotedActionId) ||
                                           !string.IsNullOrWhiteSpace(meta.PromotedSubActionId)))));
        }

        Value list = Value.FromList(rows);
        ctx.SetOutput("list", list);
        ctx.SetOutput("count", Value.FromNumber(rows.Count));
        ctx.SetOutput("value", Value.Object(
            ("list", list), ("count", Value.FromNumber(rows.Count))));
    }
}

/// <summary>
/// 运行暂存区里的一个草稿（内联跑在本次运行里，不另起一次运行、不抢互斥）。
/// </summary>
public sealed class StashRunUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "ltools.stashRun",
        Name = "运行暂存",
        Category = "LTools 功能",
        Icon = "play",
        Description = "把暂存区里的一份草稿当成这一步的内容跑完（Id 或名称；子动作草稿按变量默认值跑）",
        Inputs = new[]
        {
            new InputSpec("target", "草稿", ValueKind.text, Required: true,
                Description: "草稿 Id，或暂存区里显示的名称"),
        },
        Outputs = new[]
        {
            new OutputSpec("id", "草稿 Id", ValueKind.text),
            new OutputSpec("name", "名称", ValueKind.text),
            new OutputSpec("kind", "类型", ValueKind.text, Description: "action / subaction"),
            new OutputSpec("steps", "步数", ValueKind.number, Description: "草稿里声明的步数"),
            new OutputSpec("outputs", "子动作输出", ValueKind.@object,
                Description: "子动作草稿声明为「输出」的变量；动作草稿为空对象"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string target = args.Text("target").Trim();
        if (target.Length == 0) throw ActionErrors.Precondition("要运行暂存区里的哪一份？填 Id 或名称");

        DraftMeta meta = FindDraft(target)
            ?? throw ActionErrors.NotFound("暂存区里没有这份草稿：" + target);
        DraftSnapshot snapshot = DraftStore.Read(meta.Id);
        if (snapshot.Program == null)
            throw ActionErrors.Precondition(snapshot.Error ?? "草稿内容不完整，无法运行");

        ActionProgram program = snapshot.Program;
        string filesDir = DraftStore.FilesDir(meta.Id);
        ActionValidationResult validation = meta.Kind == DraftKind.subaction
            ? SubActionDraftRunner.Check(snapshot)
            : ActionValidator.Validate(
                program, string.IsNullOrWhiteSpace(snapshot.Revision) ? null : snapshot.Revision,
                filesDir, draftCheck: true);
        if (!validation.Ok)
        {
            string first = string.Join("；", validation.Issues
                .Where(i => i.Severity == IssueSeverity.error)
                .Take(3)
                .Select(i => i.Message));
            throw ActionErrors.Precondition("草稿还没通过校验：" + first);
        }

        string name = StashOps.DisplayName(meta, program);
        // 子动作草稿按试运行的同一套包装跑（输入取默认值、自调用命中草稿、flow.return 正常收尾），
        // 动作草稿直接跑原程序。
        ActionProgram runProgram = meta.Kind == DraftKind.subaction
            ? SubActionDraft.BuildTestProgram(
                SubActionDraft.ToDef(program, DraftStore.SubActionIdOf(meta)))
            : program;
        IReadOnlyDictionary<string, Value> scope = ctx.Engine.RunProgramInline(
            ctx, runProgram, "暂存区「" + name + "」", filesDir);

        var outputs = new List<KeyValuePair<string, Value>>();
        foreach (VariableDef variable in runProgram.Variables)
        {
            if (variable.Direction != VariableDirection.output) continue;
            string key = (variable.Key ?? "").Trim();
            if (key.Length == 0 || !scope.TryGetValue(key, out Value? value) || value == null) continue;
            outputs.Add(new KeyValuePair<string, Value>(key, value));
        }

        ctx.SetOutput("id", Value.FromText(meta.Id));
        ctx.SetOutput("name", Value.FromText(name));
        ctx.SetOutput("kind", Value.FromText(meta.Kind == DraftKind.subaction ? "subaction" : "action"));
        ctx.SetOutput("steps", Value.FromNumber(program.Steps.Count));
        ctx.SetOutput("outputs", Value.FromObject(outputs));
    }

    private static DraftMeta? FindDraft(string target)
    {
        IReadOnlyList<DraftMeta> metas = DraftStore.List();
        foreach (DraftMeta meta in metas)
        {
            if (string.Equals(meta.Id, target, StringComparison.OrdinalIgnoreCase)) return meta;
        }

        foreach (DraftMeta meta in metas)
        {
            ActionProgram? program = null;
            try { program = DraftStore.Read(meta.Id).Program; }
            catch { /* 读不出来的跳过 */ }
            if (program == null) continue;

            if (string.Equals(StashOps.DisplayName(meta, program), target, StringComparison.OrdinalIgnoreCase))
                return meta;
            if (!string.IsNullOrWhiteSpace(program.Name) &&
                string.Equals(program.Name.Trim(), target, StringComparison.OrdinalIgnoreCase))
                return meta;
        }
        return null;
    }
}
