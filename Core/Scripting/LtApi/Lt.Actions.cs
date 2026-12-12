using LTools.Core.Actions;

namespace LTools.Features.Script;

/// <summary>脚本动作互调：调用另一个动作、子动作，或单个动作单元。</summary>
public sealed class LtActions
{
    private readonly LtInvoke _lt;

    internal LtActions(LtInvoke lt) => _lt = lt;

    /// <summary>
    /// 启动并等待另一个动作（标题或 Id），返回它的状态与声明的输出变量。
    /// 走 <c>run.start</c> + <c>run.wait</c>，停止热键会停住等待。
    /// </summary>
    [LtUnit(null, Summary = "启动并等待另一个动作（标题或 Id），内部是 run.start + run.wait，返回状态与输出变量", Returns = "LtRunResult")]
    public LtRunResult Call(string action, object? args = null, int timeoutMs = -1)
    {
        var inputs = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, Value> pair in LtInvoke.Map(args)) inputs[pair.Key] = pair.Value;
        inputs["action"] = Value.FromText(action ?? "");

        string runId = _lt.Text(_lt.Run("run.start", inputs), "runId");
        IReadOnlyDictionary<string, Value> waited = _lt.Run("run.wait",
            ("run", runId), ("waitMs", timeoutMs));

        var outputs = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase);
        Value raw = _lt.Raw(waited, "outputs");
        if (raw.Kind == ValueKind.@object)
            foreach (KeyValuePair<string, Value> pair in raw.Members) outputs[pair.Key] = pair.Value;

        return new LtRunResult(
            _lt.Flag(waited, "done"),
            _lt.Text(waited, "state"),
            _lt.Text(waited, "error"),
            outputs);
    }

    /// <summary>调用一个子动作（动作内按 Id / 标题优先，公共库按 Id / 标题兜底）。</summary>
    [LtUnit(null, Summary = "调用一个子动作（动作内优先，公共库按 Id / 标题兜底）", Returns = "IReadOnlyDictionary<string, Value>")]
    public IReadOnlyDictionary<string, Value> CallSub(string name, object? args = null) =>
        _lt.Context.CallSub(name ?? "", args);

    /// <summary>调一个动作单元（与动作步骤同一条管线），返回输出字典；键与参数名先用 units(key) 查。</summary>
    [LtUnit(null, Summary = "调一个动作单元（与动作步骤同一条管线）；键与参数名先用 units(key) 查，不要猜", Returns = "IReadOnlyDictionary<string, Value>")]
    public IReadOnlyDictionary<string, Value> RunStep(string key, object? args = null) =>
        _lt.Run(key ?? "", LtInvoke.Map(args));
}
