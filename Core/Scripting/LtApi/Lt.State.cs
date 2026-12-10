using LTools.Core.Actions;

namespace LTools.Features.Script;

/// <summary>跨动作状态（<c>state/values.json</c>）；与 <c>ctx.StateGet / StateSet / StateRemove</c> 是同一张表。</summary>
public sealed class LtState
{
    private readonly LtInvoke _lt;

    internal LtState(LtInvoke lt) => _lt = lt;

    /// <summary>读一条状态；键不存在时返回默认值。</summary>
    [LtUnit(null, Summary = "读一条跨动作状态；不存在时返回默认值", Returns = "Value")]
    public Value Get(string key, object? defaultValue = null)
    {
        if (_lt.Context.StateTryGet(key, out Value? value) && value != null) return value;
        return defaultValue == null ? Value.Empty : ScriptValues.ToValue(defaultValue);
    }

    /// <summary>写一条状态（类型保真）。</summary>
    [LtUnit(null, Summary = "写一条跨动作状态（类型保真）", Returns = "void")]
    public void Set(string key, object? value) =>
        _lt.Context.StateSet(key, value == null ? Value.Empty : ScriptValues.ToValue(value));

    /// <summary>删掉一条状态；键本来不存在时返回 false。</summary>
    [LtUnit(null, Summary = "删掉一条跨动作状态", Returns = "bool")]
    public bool Remove(string key) => _lt.Context.StateRemove(key);
}
