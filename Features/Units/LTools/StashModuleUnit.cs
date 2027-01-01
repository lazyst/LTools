using System;
using System.Collections.Generic;
using System.Linq;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Ai;
using LTools.Features.Panel;

namespace LTools.Features.Units.Tools;

/// <summary>暂存区模块（<c>ltools.stash</c>）：列出草稿 / 内联运行草稿。</summary>
public sealed class StashModuleUnit : IStepUnit
{
    private static readonly ActionErrorKind[] BasicFailures =
    {
        ActionErrorKind.unknown, ActionErrorKind.precondition,
    };

    private static readonly ActionErrorKind[] RunFailures =
    {
        ActionErrorKind.unknown, ActionErrorKind.precondition, ActionErrorKind.notFound,
    };

    public UnitSpec Spec { get; } = new()
    {
        Key = "ltools.stash",
        Name = "暂存区",
        Category = "LTools 功能",
        Icon = "stash",
        Description = "列出暂存区里的动作 / 子动作草稿，或把一份草稿当成这一步的内容内联跑完",
        Kind = UnitKind.action,
        DefaultOperation = "list",
        Operations = new[]
        {
            new OperationSpec("list", "列出暂存区", new[] { "kind" }, new[] { "list", "count", "value" },
                UnitKind.pure, false, BasicFailures, true,
                new[] { "暂存区列表", "stash list", "列出草稿" },
                "列出暂存区里的草稿：Id、名称、类型、状态、步数、更新时间（只读）",
                "{\"name\":\"列暂存区里的动作草稿\",\"steps\":[{\"unit\":\"ltools.stash\",\"in\":{\"operation\":\"list\",\"kind\":\"action\"}}]}"),
            new OperationSpec("run", "运行暂存", new[] { "target" }, new[] { "id", "name", "kind", "steps", "outputs" },
                UnitKind.action, false, RunFailures, false,
                new[] { "运行暂存", "stash run", "运行草稿" },
                "把暂存区里的一份草稿当成这一步的内容内联跑完（按 Id 或名称；子动作草稿按变量默认值跑，不另起运行、不抢互斥）",
                "{\"name\":\"运行一个暂存草稿\",\"steps\":[{\"unit\":\"ltools.stash\",\"in\":{\"operation\":\"run\",\"target\":\"draftId\"}}]}"),
        },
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
            new InputSpec("target", "草稿", ValueKind.text, Required: true,
                Description: "草稿 Id，或暂存区里显示的名称"),
        },
        Outputs = new[]
        {
            new OutputSpec("list", "草稿列表", ValueKind.list,
                Description: "每项 { id, name, kind, status, steps, updatedAt, promoted }"),
            new OutputSpec("count", "数量", ValueKind.number),
            new OutputSpec("value", "完整结果", ValueKind.@object),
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
        string raw = args.Text("operation").Trim();
        string op = raw.Length == 0 ? Spec.DefaultOperation ?? "" : Spec.Operation(raw)?.Key ?? raw;
        switch (op)
        {
            case "list": ExecuteList(ctx, args); break;
            case "run": ExecuteRun(ctx, args); break;
            default: throw new ActionException($"未知暂存区操作：{raw}");
        }
    }

    private static void ExecuteList(StepContext ctx, StepArgs args)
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

    private static void ExecuteRun(StepContext ctx, StepArgs args)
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
