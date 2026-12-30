using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using LTools.Core.Actions;
using LTools.Core.Running;
using LTools.Core.Storage;
using LTools.Features;
using LTools.Features.Api;
using LTools.Features.Running;

namespace LTools.Core.Ai;

/// <summary>
/// MCP 正式动作执行与运行 / 审计查询（<c>ltools_actions_run</c> / <c>runs_*</c> / <c>audit_query</c>）。
/// 正式动作走 <see cref="RunCoordinator"/> 的正常准入与队列；试运行仍由 <see cref="AiRuns"/> 独占输入。
/// </summary>
internal static partial class AiToolHandlers
{
    private static readonly Dictionary<string, string> ActionRequestRuns = new(StringComparer.Ordinal);
    private static readonly object ActionRequestGate = new();

    /// <summary>执行正式动作（需真跑开关）。返回起跑或等待后的状态与输出变量。</summary>
    public static Dictionary<string, object?> ActionsRun(string actionId, JsonElement? inputs,
        bool wait = false, int timeoutMs = 30000, string? requestId = null)
    {
        if (!AiSettings.Load().AllowRealRun)
            throw new AiToolException("real_run_disabled",
                "真跑没有启用：先在 设置 → 连接 → AI 助手 打开「允许 AI 真跑」。");

        actionId = (actionId ?? "").Trim();
        if (actionId.Length == 0)
            throw new AiToolException("invalid_inputs", "actionId 不能为空；先用 ltools_actions_list 查。");

        string requestKey = (requestId ?? "").Trim();
        if (requestKey.Length > 0)
        {
            lock (ActionRequestGate)
            {
                if (ActionRequestRuns.TryGetValue(requestKey, out string? existing)
                    && RunRegistry.TryGet(existing, out RunHandle? prior) && prior != null)
                    return ActionRunResult(prior, wait, timeoutMs, requestKey, hasOutputs: null);
            }
        }

        ActionDto? action = AiUi.Run(() => ActionRegistry.FindById(actionId));
        if (action == null)
            throw new AiToolException("not_found", $"正式动作不存在：{actionId}");
        if (action.Program == null)
            throw new AiToolException("invalid_program", $"正式动作没有动作体：{actionId}");

        ActionProgram program = AiUi.Run(() => action.Program.Clone());
        if (program.Resident)
            throw new AiToolException("resident_action",
                $"常驻动作不能由 MCP 启动：{action.Name}。请由用户从面板或托盘手动管理。");

        List<string> declaredInputs = ActionParams.InputsOf(program)
            .Select(variable => (variable.Key ?? "").Trim())
            .Where(key => key.Length > 0)
            .ToList();
        var inputNames = new HashSet<string>(declaredInputs, StringComparer.OrdinalIgnoreCase);
        var values = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase);

        if (inputs is { } input)
        {
            if (input.ValueKind == JsonValueKind.Null)
            {
                // 显式 null 等同于不传。
            }
            else if (input.ValueKind != JsonValueKind.Object)
            {
                throw new AiToolException("invalid_inputs", "inputs 必须是 JSON 对象：{\"变量名\": 值}");
            }
            else
            {
                foreach (JsonProperty property in input.EnumerateObject())
                {
                    if (!inputNames.Contains(property.Name))
                    {
                        string valid = declaredInputs.Count == 0
                            ? "这个动作没有输入变量"
                            : "可用输入变量：" + string.Join(", ", declaredInputs);
                        throw new AiToolException("invalid_inputs", $"未知输入变量「{property.Name}」；{valid}");
                    }
                    values[property.Name] = JsonToValue(property.Value);
                }
            }
        }

        bool hasOutputs = program.Variables.Any(variable =>
            variable.Direction == VariableDirection.output && !string.IsNullOrWhiteSpace(variable.Key));

        var job = new RunJob
        {
            Program = program,
            Name = action.Name,
            ActionId = action.Id,
            Source = RunSource.Mcp,
            InitialVariables = values,
            NeedsAsk = false,
            Notify = false,
            ResourceRoot = ActionStore.ResourceRootFor(action.Id),
        };

        var (submission, handle) = RunCoordinator.SubmitCore(job);
        if (handle == null || submission is not (RunSubmission.Started or RunSubmission.Queued))
        {
            string why = submission switch
            {
                RunSubmission.SingleInstance =>
                    $"「{action.Name}」是单实例动作，已经在运行或等待运行；如需并发多份请在动作编辑器勾选「允许动作并发多实例」",
                RunSubmission.AlreadyQueued => "这个动作已经在运行队列里，没有重复提交。",
                RunSubmission.Rejected => "运行被拒绝：当前运行模式不允许排队，或并发 / 队列已满。",
                _ => "运行没有启动（" + submission + "）。",
            };
            throw new AiToolException("busy", why);
        }

        if (requestKey.Length > 0)
        {
            lock (ActionRequestGate)
            {
                if (ActionRequestRuns.Count >= 500) ActionRequestRuns.Clear();
                ActionRequestRuns[requestKey] = handle.RunId;
            }
        }

        return ActionRunResult(handle, wait, timeoutMs, requestKey, hasOutputs);
    }

    private static Dictionary<string, object?> ActionRunResult(RunHandle handle, bool wait,
        int timeoutMs, string requestKey, bool? hasOutputs)
    {
        bool timedOut = false;
        if (wait)
        {
            int budget = Math.Clamp(timeoutMs <= 0 ? 30000 : timeoutMs, 1, 120_000);
            timedOut = !handle.Wait(TimeSpan.FromMilliseconds(budget), CancellationToken.None);
        }

        Dictionary<string, object?> payload = ActionRunPayload(handle, hasOutputs);
        if (requestKey.Length > 0) payload["requestId"] = requestKey;

        if (wait)
        {
            payload["wait"] = true;
            payload["timedOut"] = timedOut;
        }

        if (!handle.IsFinished)
        {
            payload["next"] = Next("ltools_run_get", timedOut
                ? "等待超时：用 ltools_run_get 看状态与输出；不要重复提交相同的 requestId。"
                : "运行还没结束：用 ltools_run_get 看状态与输出，必要时 ltools_run_stop。");
            payload["note"] = timedOut
                ? "等待超时：运行还没结束，state 是当时的状态。"
                : "wait=false：只回了起跑状态，输出用 ltools_run_get 看。";
        }
        else if (hasOutputs == false)
        {
            payload["note"] = "运行已结束；本动作没有声明输出变量。";
        }
        else if (hasOutputs == true && handle.Outputs.Count == 0)
        {
            payload["note"] = "运行已结束；没有非空输出变量。";
        }

        return payload;
    }

    private static Dictionary<string, object?> ActionRunPayload(RunHandle handle, bool? hasOutputs)
    {
        var payload = new Dictionary<string, object?>
        {
            ["kind"] = "action",
            ["runId"] = handle.RunId,
            ["actionId"] = handle.ActionId,
            ["name"] = handle.Label,
            ["state"] = StateOf(handle.Status),
            ["finished"] = handle.IsFinished,
            ["source"] = RunHistory.SourceKey(handle.Source),
            ["steps"] = handle.Steps,
            ["elapsedMs"] = handle.IsFinished
                ? handle.ElapsedMs
                : Math.Max(0, Environment.TickCount64 - handle.StartedTick),
        };
        if (!string.IsNullOrEmpty(handle.ParentRunId)) payload["parentRunId"] = handle.ParentRunId;
        if (handle.Resident) payload["resident"] = true;
        if (handle.StopReason != RunStopReason.none) payload["stopReason"] = handle.StopReason.ToString();
        if (!string.IsNullOrWhiteSpace(handle.Error)) payload["error"] = handle.Error;
        if (handle.Outputs.Count > 0) payload["outputs"] = handle.Outputs;
        else if (handle.IsFinished && hasOutputs == false) payload["note"] = "本动作没有声明输出变量。";
        return payload;
    }

    private static string StateOf(RunStatus status) => status switch
    {
        RunStatus.queued => "queued",
        RunStatus.running => "running",
        RunStatus.done => "ok",
        RunStatus.stopped => "stopped",
        RunStatus.failed => "failed",
        RunStatus.cancelled => "cancelled",
        _ => status.ToString(),
    };

    /// <summary>列出正式动作的活跃与最近结束运行（按开始时间倒序）。</summary>
    public static Dictionary<string, object?> RunsList(int limit = 20, bool activeOnly = false, string? actionId = null)
    {
        limit = Math.Clamp(limit <= 0 ? 20 : limit, 1, 200);
        actionId = (actionId ?? "").Trim();

        IEnumerable<RunHandle> active = RunRegistry.SnapshotActive();
        IEnumerable<RunHandle> recent = activeOnly ? Array.Empty<RunHandle>() : RunRegistry.SnapshotRecent();
        List<Dictionary<string, object?>> runs = active.Concat(recent)
            .GroupBy(handle => handle.RunId, StringComparer.Ordinal)
            .Select(group => group.First())
            .Where(handle => actionId.Length == 0
                             || string.Equals(handle.ActionId, actionId, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(handle => handle.StartedTick)
            .Take(limit)
            .Select(ActionRunRow)
            .ToList();

        var payload = new Dictionary<string, object?> { ["count"] = runs.Count };
        if (runs.Count > 0) payload["runs"] = runs;
        else payload["note"] = "没有匹配的运行。";
        return payload;
    }

    private static Dictionary<string, object?> ActionRunRow(RunHandle handle)
    {
        var row = new Dictionary<string, object?>
        {
            ["runId"] = handle.RunId,
            ["actionId"] = handle.ActionId,
            ["name"] = handle.Label,
            ["state"] = StateOf(handle.Status),
            ["finished"] = handle.IsFinished,
            ["source"] = RunHistory.SourceKey(handle.Source),
            ["steps"] = handle.Steps,
            ["elapsedMs"] = handle.IsFinished
                ? handle.ElapsedMs
                : Math.Max(0, Environment.TickCount64 - handle.StartedTick),
        };
        if (!string.IsNullOrEmpty(handle.ParentRunId)) row["parentRunId"] = handle.ParentRunId;
        if (handle.Resident) row["resident"] = true;
        if (!string.IsNullOrWhiteSpace(handle.Error)) row["error"] = handle.Error;
        return row;
    }

    /// <summary>读一次运行的状态与输出（正式运行或 AI 试运行）。</summary>
    public static Dictionary<string, object?> RunGet(string runId)
    {
        runId = (runId ?? "").Trim();
        if (runId.Length == 0)
            throw new AiToolException("invalid_inputs", "runId 不能为空。");

        if (RunRegistry.TryGet(runId, out RunHandle? handle) && handle != null)
            return ActionRunPayload(handle, hasOutputs: null);

        AiRun? trial = AiRuns.Find(runId);
        if (trial != null)
        {
            var payload = new Dictionary<string, object?>
            {
                ["kind"] = "trial",
                ["runId"] = trial.Id,
                ["draftId"] = trial.DraftId,
                ["name"] = trial.Name,
                ["state"] = trial.State,
                ["finished"] = trial.Finished,
                ["steps"] = trial.Steps,
                ["elapsedMs"] = trial.Finished
                    ? trial.ElapsedMs
                    : Math.Max(0, (DateTime.Now - trial.StartedAt).TotalMilliseconds),
            };
            if (!string.IsNullOrWhiteSpace(trial.Error)) payload["error"] = trial.Error;
            Dictionary<string, Value> outputs = AiRuns.OutputsOf(trial);
            if (outputs.Count > 0) payload["outputs"] = outputs;
            if (!trial.Finished)
                payload["note"] = "完整轨迹用 ltools_run_output。";
            return payload;
        }

        throw new AiToolException("not_found", $"运行不存在：{runId}");
    }

    /// <summary>查询持久化的运行历史（state/run-history.jsonl）。</summary>
    public static Dictionary<string, object?> RunsHistory(int limit = 20, int offset = 0,
        string? action = null, string? status = null, string? source = null,
        string? runId = null, bool stats = false)
    {
        limit = Math.Clamp(limit <= 0 ? 20 : limit, 1, 100);
        offset = Math.Max(0, offset);

        string statusFilter = (status ?? "").Trim().ToLowerInvariant();
        if (statusFilter.Length > 0 && statusFilter is not ("ok" or "failed" or "stopped"))
            throw new AiToolException("invalid_inputs", "status 只能是 ok / failed / stopped");

        string actionFilter = (action ?? "").Trim();
        string sourceFilter = (source ?? "").Trim();
        string runFilter = (runId ?? "").Trim();

        bool SourceMatches(string key) =>
            string.Equals(key, sourceFilter, StringComparison.OrdinalIgnoreCase)
            || string.Equals(RunHistory.SourceLabel(key), sourceFilter, StringComparison.OrdinalIgnoreCase);

        List<RunRecord> matched = RunHistory.Load()
            .Where(record => actionFilter.Length == 0
                             || record.Action.Contains(actionFilter, StringComparison.OrdinalIgnoreCase))
            .Where(record => statusFilter.Length == 0
                             || string.Equals(record.Status, statusFilter, StringComparison.OrdinalIgnoreCase))
            .Where(record => sourceFilter.Length == 0 || SourceMatches(record.Source))
            .Where(record => runFilter.Length == 0
                             || string.Equals(record.RunId, runFilter, StringComparison.OrdinalIgnoreCase))
            .ToList();

        List<Dictionary<string, object?>> page = matched.Skip(offset).Take(limit).Select(RunRecordRow).ToList();
        var payload = new Dictionary<string, object?>
        {
            ["total"] = matched.Count,
            ["count"] = page.Count,
            ["offset"] = offset,
            ["hasMore"] = offset + page.Count < matched.Count,
        };
        if (page.Count > 0) payload["runs"] = page;
        else payload["note"] = "没有匹配的运行历史。";

        if (stats)
        {
            RunStats summary = RunHistory.Summarize(matched);
            var row = new Dictionary<string, object?>
            {
                ["total"] = summary.Total,
                ["ok"] = summary.Ok,
                ["failed"] = summary.Failed,
                ["stopped"] = summary.Stopped,
                ["averageMs"] = summary.AverageMs,
                ["slowestMs"] = summary.SlowestMs,
            };
            if (summary.Failures.Count > 0)
                row["failures"] = summary.Failures.Select(group => (object?)new Dictionary<string, object?>
                {
                    ["count"] = group.Count,
                    ["describe"] = group.Describe,
                    ["action"] = group.Action,
                    ["step"] = group.Step,
                    ["unit"] = group.Unit,
                }).ToList();
            payload["summary"] = row;
        }

        return payload;
    }

    private static Dictionary<string, object?> RunRecordRow(RunRecord record)
    {
        var row = new Dictionary<string, object?>
        {
            ["time"] = record.Time,
            ["runId"] = record.RunId,
            ["action"] = record.Action,
            ["source"] = record.Source,
            ["status"] = record.Status,
            ["elapsedMs"] = record.ElapsedMs,
            ["steps"] = record.Steps,
        };
        if (!string.IsNullOrWhiteSpace(record.Step)) row["step"] = record.Step;
        if (!string.IsNullOrWhiteSpace(record.Path)) row["path"] = record.Path;
        if (!string.IsNullOrWhiteSpace(record.Unit)) row["unit"] = record.Unit;
        if (record.Attempts > 0) row["attempts"] = record.Attempts;
        if (!string.IsNullOrWhiteSpace(record.Error)) row["error"] = record.Error;
        return row;
    }

    /// <summary>查询审计日志：MCP 工具调用（ai/audit.log）与本地接口（api/audit.jsonl）。</summary>
    public static Dictionary<string, object?> AuditQuery(string? source = null, int limit = 20, int offset = 0,
        string? query = null, string? result = null)
    {
        string kind = (source ?? "mcp").Trim().ToLowerInvariant();
        if (kind is not ("mcp" or "api" or "all"))
            throw new AiToolException("invalid_inputs", "source 只能是 mcp / api / all");

        limit = Math.Clamp(limit <= 0 ? 20 : limit, 1, 100);
        offset = Math.Max(0, offset);
        string queryFilter = (query ?? "").Trim();
        string resultFilter = (result ?? "").Trim();

        var rows = new List<Dictionary<string, object?>>();
        if (kind is "mcp" or "all")
        {
            foreach (AuditEntry entry in AiAudit.TailEntries(500).Reverse())
            {
                var row = new Dictionary<string, object?> { ["kind"] = "mcp" };
                if (entry.Time.Length > 0) row["time"] = entry.Time;
                if (entry.Tool.Length > 0) row["tool"] = entry.Tool;
                if (entry.Draft.Length > 0 && entry.Draft != "-") row["target"] = entry.Draft;
                if (entry.Result.Length > 0) row["result"] = entry.Result;
                if (entry.ElapsedMs >= 0) row["elapsedMs"] = entry.ElapsedMs;
                if (entry.Time.Length == 0 && entry.Raw.Length > 0) row["raw"] = entry.Raw;
                rows.Add(row);
            }
        }

        if (kind is "api" or "all")
        {
            foreach (ApiAuditEntry entry in ApiAudit.TailEntries(500).Reverse())
            {
                var row = new Dictionary<string, object?> { ["kind"] = "api" };
                if (entry.Time.Length > 0) row["time"] = entry.Time;
                if (entry.Op.Length > 0) row["op"] = entry.Op;
                if (entry.Target.Length > 0) row["target"] = entry.Target;
                if (entry.Result.Length > 0) row["result"] = entry.Result;
                row["elapsedMs"] = entry.ElapsedMs;
                if (entry.Remote.Length > 0) row["remote"] = entry.Remote;
                rows.Add(row);
            }
        }

        if (kind == "all")
        {
            rows = rows.OrderByDescending(row => row.TryGetValue("time", out object? time) ? time as string ?? "" : "",
                    StringComparer.Ordinal)
                .ToList();
        }

        List<Dictionary<string, object?>> matched = rows
            .Where(row => resultFilter.Length == 0
                          || (row.TryGetValue("result", out object? value)
                              && string.Equals(value as string, resultFilter, StringComparison.OrdinalIgnoreCase)))
            .Where(row => queryFilter.Length == 0
                          || row.Values.Any(value => value != null
                              && value.ToString()!.Contains(queryFilter, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        List<Dictionary<string, object?>> page = matched.Skip(offset).Take(limit).ToList();
        var payload = new Dictionary<string, object?>
        {
            ["source"] = kind,
            ["total"] = matched.Count,
            ["count"] = page.Count,
            ["offset"] = offset,
            ["hasMore"] = offset + page.Count < matched.Count,
        };
        if (page.Count > 0) payload["entries"] = page;
        else payload["note"] = "没有匹配的审计记录。";
        return payload;
    }
}
