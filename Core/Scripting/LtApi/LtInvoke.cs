using LTools.Core.Actions;

namespace LTools.Features.Script;

/// <summary>
/// <c>lt</c> 的调度器：把成员调用翻译成 <see cref="CSharpContext.RunUnit"/> 的参数 / 输出。
/// </summary>
/// <remarks>
/// 不执行任何动作单元本身，也不复制参数默认值：参数为 <c>null</c> 的具名参数直接省略，
/// 让单元自己的 <see cref="InputSpec.Default"/> 生效；脚本里写错键 / 参数由 <c>LtUsage</c> 在编译前报。
/// </remarks>
public sealed class LtInvoke
{
    private readonly CSharpContext _context;

    internal LtInvoke(CSharpContext context) => _context = context;

    /// <summary>脚本里的 <c>ctx</c>；<c>lt.Context == ctx</c>。</summary>
    public CSharpContext Context => _context;

    /// <summary>调一个单元并返回完整输出字典（与 <c>ctx.RunUnit</c> 同一个入口）。</summary>
    public IReadOnlyDictionary<string, Value> Run(string unit, params (string Key, object? Raw)[] args)
    {
        var values = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase);
        foreach ((string key, object? raw) in args)
        {
            if (raw == null) continue;
            values[key] = ScriptValues.ToValue(raw);
        }

        return _context.RunUnit(unit, values);
    }

    /// <summary>按现成字典调一个单元（<c>lt.Actions.Call</c> 的动态参数用）。</summary>
    public IReadOnlyDictionary<string, Value> Run(
        string unit, IReadOnlyDictionary<string, Value> inputs) =>
        _context.RunUnit(unit, inputs);

    /// <summary>任意对象 → 脚本值字典（<c>lt.Actions.Call(action, new { ... })</c>）。</summary>
    public static IReadOnlyDictionary<string, Value> Map(object? inputs) => ScriptValues.ToValueMap(inputs);

    /// <summary>取某个输出的文本；没有该输出时返回空串。</summary>
    public string Text(IReadOnlyDictionary<string, Value> outputs, string key) =>
        outputs.TryGetValue(key, out Value? value) && value != null ? value.AsText() : "";

    /// <summary>取某个输出的布尔值。</summary>
    public bool Flag(IReadOnlyDictionary<string, Value> outputs, string key) =>
        outputs.TryGetValue(key, out Value? value) && value != null && value.AsBool();

    /// <summary>取某个输出的数字。</summary>
    public double Number(IReadOnlyDictionary<string, Value> outputs, string key) =>
        outputs.TryGetValue(key, out Value? value) && value != null ? value.AsNumber() : 0;

    /// <summary>取某个输出的列表（文本项）。</summary>
    public IReadOnlyList<string> Items(IReadOnlyDictionary<string, Value> outputs, string key) =>
        outputs.TryGetValue(key, out Value? value) && value != null
            ? value.AsList().Select(item => item.AsText()).ToList()
            : Array.Empty<string>();

    /// <summary>取某个输出的原始值。</summary>
    public Value Raw(IReadOnlyDictionary<string, Value> outputs, string key) =>
        outputs.TryGetValue(key, out Value? value) && value != null ? value : Value.Empty;
}
