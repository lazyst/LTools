using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using LTools.Core.Actions;

namespace LTools.Features.Script;

/// <summary>
/// 脚本能看到的变量表。进程内是 <see cref="VariableScope"/> 的适配器，普通权限宿主是字典。
/// </summary>
internal interface IScriptVariableStore
{
    bool TryGet(string name, out Value value);

    void Set(string name, Value value);
}

/// <summary>
/// 脚本上下文背后的宿主能力。进程内直接接引擎 / 状态库 / 日志；普通权限宿主走 IPC。
/// </summary>
internal interface IScriptServices
{
    string DataRoot { get; }

    /// <summary>资源根（只读）：只有 <c>files/</c> 已经存在时才非空（<c>lt.Files.ActionDir</c> 的语义）。</summary>
    string? FilesDir { get; }

    /// <summary><c>files/</c> 的候选路径：可能还不存在（动作还没有 <c>files/</c>）。</summary>
    string? FilesPath { get; }

    /// <summary>
    /// 要往动作里写产物时用的资源根：<c>files/</c> 不存在就建出来。
    /// 没有可用的动作作用域（自测 / 纯执行）时返回 null，由调用方退回运行期临时目录。
    /// </summary>
    string? EnsureFilesDir();

    string TempDir { get; }

    bool TryGetState(string key, out Value value);

    void SetState(string key, Value value);

    bool RemoveState(string key);

    void Log(string level, string message);

    IReadOnlyDictionary<string, Value> Call(string subActionId, IReadOnlyDictionary<string, Value> inputs);

    /// <summary>调用一个子动作：动作内优先，公共库按 Id / 标题兜底（<c>lt.Actions.CallSub</c>）。</summary>
    IReadOnlyDictionary<string, Value> CallSub(string reference, IReadOnlyDictionary<string, Value> inputs);

    /// <summary>调用一个动作单元（<c>lt.Actions.RunStep</c>）；只有继承权限的进程内模式支持。</summary>
    IReadOnlyDictionary<string, Value> RunUnit(string key, IReadOnlyDictionary<string, Value> inputs);
}

/// <summary>
/// 脚本里唯一能碰到的变量宿主：按名读写运行变量、写输出、检查停止。
/// 通过 <c>lt.Vars</c> 暴露；脚本不需要（也不该）直接引用引擎类型。
/// </summary>
public sealed class CSharpHost
{
    private readonly IScriptVariableStore _store;
    private readonly CancellationToken _token;
    private readonly object _printGate = new();
    private readonly List<string> _printed = new();

    /// <summary>变量写回回调（值真的变了才触发）；测试面板据此显示「变量变化」。</summary>
    public Action<VariableChange>? OnSet { get; set; }

    /// <summary>常驻脚本可能跑几天：stdout 只留最后一份有界的快照，别把内存吃掉。</summary>
    private const int MaxPrintedLines = 2000;

    internal CSharpHost(IScriptVariableStore store, CancellationToken token)
    {
        _store = store;
        _token = token;
    }

    [LtUnit(null, Summary = "读成 Value（未定义 = 空值，不报错）", Returns = "Value")]
    public Value Get(string name) => _store.TryGet(name, out Value value) ? value : Value.Empty;

    /// <summary>变量表里有没有这个名字（缺变量时用签名默认值，而不是类型的空值）。</summary>
    [LtUnit(null, Summary = "变量表里有没有这个名字（缺变量时用签名默认值）", Returns = "bool")]
    public bool Has(string name) => _store.TryGet(name, out _);

    [LtUnit(null, Summary = "按文本读变量", Returns = "string")]
    public string Text(string name) => Get(name).AsText();

    [LtUnit(null, Summary = "按数字读变量", Returns = "double")]
    public double Number(string name) => Get(name).AsNumber();

    [LtUnit(null, Summary = "按布尔读变量", Returns = "bool")]
    public bool Flag(string name) => Get(name).AsBool();

    [LtUnit(null, Summary = "按列表读变量（每项是 Value）", Returns = "IReadOnlyList<Value>")]
    public IReadOnlyList<Value> Items(string name) => Get(name).AsList();

    [LtUnit(null, Summary = "写回变量，类型保真", Returns = "void")]
    public void Set(string name, Value value)
    {
        Value old = Get(name);
        _store.Set(name, value);
        if (!ScriptValues.ValueEquals(old, value))
            OnSet?.Invoke(new VariableChange(name, old, value));
    }

    [LtUnit(null, Summary = "写文本变量", Returns = "void")]
    public void SetText(string name, string text) => Set(name, Value.FromText(text));

    [LtUnit(null, Summary = "写数字变量", Returns = "void")]
    public void SetNumber(string name, double number) => Set(name, Value.FromNumber(number));

    [LtUnit(null, Summary = "写布尔变量", Returns = "void")]
    public void SetFlag(string name, bool flag) => Set(name, Value.FromBool(flag));

    [LtUnit(null, Summary = "写字符串列表变量", Returns = "void")]
    public void SetList(string name, params string[] items) =>
        Set(name, Value.FromList(items.Select(Value.FromText)));

    /// <summary>往标准输出写一行（对应输出的 <c>stdout</c>）。</summary>
    [LtUnit(null, Summary = "写一行到输出的 stdout（每行一条）", Returns = "void")]
    public void Print(string text)
    {
        // 脚本里的 Task.WhenAll / Parallel 会并发写；List 本身不是线程安全的。
        lock (_printGate)
        {
            if (_printed.Count >= MaxPrintedLines) return;
            _printed.Add(text ?? "");
            if (_printed.Count == MaxPrintedLines)
                _printed.Add($"…（输出超过 {MaxPrintedLines} 行，后面的不再收）");
        }
    }

    /// <summary>
    /// 协作式停止点。Roslyn 不会强制中断纯 CPU 紧密循环，脚本里的长循环要自己调它；
    /// 普通权限模式由宿主进程兜底硬杀。
    /// </summary>
    [LtUnit(null, Summary = "长循环里主动响应停止热键 / 超时", Returns = "void")]
    public void CheckStop() => _token.ThrowIfCancellationRequested();

    internal IReadOnlyList<string> Printed
    {
        get
        {
            // 超时返回后脚本线程可能还在写（宿主模式异步跑），取一份快照，别把 List 直接暴露出去。
            lock (_printGate) return _printed.ToArray();
        }
    }
}

/// <summary>
/// 脚本上下文：变量之外的宿主能力（状态、子动作、日志、路径、取消）。
/// 只经 <c>lt</c> 的成员转出；Roslyn globals 里不再有 <c>ctx</c>。
/// </summary>
public sealed class CSharpContext
{
    private readonly IScriptServices _services;

    internal CSharpContext(CSharpHost vars, IScriptServices services, CancellationToken token)
    {
        Vars = vars;
        _services = services;
        Token = token;
    }

    /// <summary>与 <c>lt.Vars</c> 是同一个对象。</summary>
    public CSharpHost Vars { get; }

    /// <summary>本次运行的停止令牌（停止热键 / 超时）。</summary>
    public CancellationToken Token { get; }

    public void CheckStop() => Token.ThrowIfCancellationRequested();

    public string DataRoot => _services.DataRoot;

    /// <summary>动作的 <c>files/</c>（草稿是资源根）；没有资源根时为空。</summary>
    public string? FilesDir => _services.FilesDir;

    /// <summary><c>files/</c> 的候选路径：可能还不存在（动作还没有 <c>files/</c>）。</summary>
    public string? FilesPath => _services.FilesPath;

    /// <summary>往动作里写产物用：<c>files/</c> 不存在就建；没有动作作用域时 null。</summary>
    internal string? EnsureFilesDir() => _services.EnsureFilesDir();

    /// <summary>本次运行专用临时目录；运行结束由宿主清理。</summary>
    public string TempDir => _services.TempDir;

    public Value StateGet(string key) =>
        _services.TryGetState(key, out Value value) ? value : Value.Empty;

    public bool StateTryGet(string key, out Value value) => _services.TryGetState(key, out value);

    public void StateSet(string key, Value value) => _services.SetState(key, value);

    public void StateSetText(string key, string text) => _services.SetState(key, Value.FromText(text));

    public bool StateRemove(string key) => _services.RemoveState(key);

    public void Log(string text) => _services.Log("info", text ?? "");

    public void Warn(string text) => _services.Log("warn", text ?? "");

    public void Error(string text) => _services.Log("error", text ?? "");

    /// <summary>
    /// 调用当前动作里的子动作。只允许动作内声明的子动作，不放开全局子动作库。
    /// 只能在脚本主线程调用（与 <see cref="RunUnit"/> 相同）；普通权限模式不支持。
    /// </summary>
    public IReadOnlyDictionary<string, Value> Call(string subActionId, object? inputs = null) =>
        _services.Call(subActionId, ScriptValues.ToValueMap(inputs));

    /// <summary>
    /// 调用一个子动作（动作内按 Id / 标题优先，公共库按 Id / 标题兜底）。
    /// <c>lt.Actions.CallSub</c> 用它；普通权限模式不支持（与 <see cref="Call"/> 同一条限制）。
    /// </summary>
    public IReadOnlyDictionary<string, Value> CallSub(string reference, object? inputs = null) =>
        _services.CallSub(reference ?? "", ScriptValues.ToValueMap(inputs));

    /// <summary>
    /// 调用一个动作单元：<c>lt.Actions.RunStep("keyboard", new { operation = "tap", key = "ctrl+s" })</c>。
    /// 走与编辑器步骤相同的参数解析 / 输出 / 追踪 / 预算管线，返回该单元声明的输出字典。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 只支持**单步、无 body** 的单元；控制流用 C#，子动作用 <see cref="CallSub"/>，脚本单元直接写 C#。
    /// 输出不会自动写进变量，需要就 <c>lt.Vars.Set...</c>。文本参数里的 <c>${变量}</c> 仍按本次运行解析。
    /// </para>
    /// <para>
    /// 只能在脚本主线程调用（变量作用域与运行状态不是线程安全的）；普通权限模式不支持。
    /// 稳定复用仍推荐 <see cref="CallSub"/> + 动作内子动作：编辑器能看见、校验器能检查。
    /// </para>
    /// </remarks>
    public IReadOnlyDictionary<string, Value> RunUnit(string key, object? inputs = null) =>
        _services.RunUnit(key ?? "", ScriptValues.ToValueMap(inputs));

    /// <summary>按失败性质抛错：<c>lt.Fail("notFound", "没找到")</c>（只认 ActionErrors.Keys）。</summary>
    public void Fail(string kind, string message)
    {
        ActionErrorKind parsed = ActionErrors.ParseKey(kind);
        if (parsed == ActionErrorKind.unknown && !string.Equals((kind ?? "").Trim(), "unknown",
                StringComparison.OrdinalIgnoreCase))
        {
            throw ActionErrors.Precondition(
                $"未知的失败性质「{kind}」；可用 {string.Join(" / ", ActionErrors.Keys)}");
        }

        throw new ActionException(message ?? "", parsed);
    }

    /// <summary>本次运行的键值缓存（不落盘，运行结束清空；脚本自己起线程时不是线程安全）。</summary>
    public ScriptCache Cache { get; } = new();
}

/// <summary>脚本里 <c>lt.Cache</c> 的键值缓存（本次运行内有效，不落盘）。</summary>
public sealed class ScriptCache
{
    private readonly Dictionary<string, object?> _items = new(StringComparer.OrdinalIgnoreCase);

    [LtUnit(null, Summary = "写一条运行内缓存（不落盘）", Returns = "void")]
    public void Set(string key, object? value) => _items[key ?? ""] = value;

    [LtUnit(null, Summary = "读一条运行内缓存；不存在返回 null", Returns = "object?")]
    public object? Get(string key) => _items.TryGetValue(key ?? "", out object? value) ? value : null;

    [LtUnit(null, Summary = "删掉一条运行内缓存", Returns = "bool")]
    public bool Remove(string key) => _items.Remove(key ?? "");

    [LtUnit(null, Summary = "清空运行内缓存", Returns = "void")]
    public void Clear() => _items.Clear();
}

/// <summary>Roslyn globals：脚本里只用 <c>lt</c> 访问宿主对象。</summary>
public sealed class CSharpGlobals
{
    /// <summary>按域寻址的动作单元门面；变量、日志、缓存、停止与路径都在它上面。</summary>
    public LtRoot lt { get; set; } = null!;
}

/// <summary>一次 C# 脚本执行的结果。</summary>
internal sealed class CSharpRunResult
{
    public Value Value { get; init; } = Value.Empty;

    public IReadOnlyList<string> Printed { get; init; } = Array.Empty<string>();

    /// <summary>失败说明（编译错误带用户行号）；null = 成功。</summary>
    public string? Error { get; init; }

    /// <summary>失败性质；跨宿主协议保留，动作层不再退化成 unknown。</summary>
    public ActionErrorKind Kind { get; init; } = ActionErrorKind.unknown;

    /// <summary>实际运行公寓（STA / MTA）；由执行层在返回前写入。</summary>
    public string Apartment { get; set; } = "";

    public bool TimedOut { get; init; }

    public bool Cancelled { get; init; }

    /// <summary>宿主在本次成功运行后仍可复用；false = 本轮结束应丢弃并重建宿主。</summary>
    public bool Reusable { get; set; } = true;

    /// <summary>脚本写回变量的记录（只有打开变量捕获时才有）。</summary>
    public IReadOnlyList<VariableChange> VariableChanges { get; set; } = Array.Empty<VariableChange>();
}

/// <summary>任意 .NET 对象 → 五种值之一；脚本 API 的输入输出都经过这里。</summary>
internal static class ScriptValues
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        Converters = { new ValueJsonConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>任意 .NET 对象 → Value；类型保真，不做文本压平。</summary>
    public static Value ToValue(object? result)
    {
        if (result == null) return Value.Empty;
        if (result is Value value) return value;
        if (result is string text) return Value.FromText(text);
        if (result is bool flag) return Value.FromBool(flag);
        if (result is sbyte or byte or short or ushort or int or uint or long or ulong
            or float or double or decimal)
        {
            double number = Convert.ToDouble(result, CultureInfo.InvariantCulture);
            // NaN / ±Infinity 不是合法 JSON 数字；脚本返回值降级成文本，别让宿主回传时炸掉。
            return double.IsFinite(number)
                ? Value.FromNumber(number)
                : Value.FromText(number.ToString(CultureInfo.InvariantCulture));
        }
        if (result is JsonElement element) return ValueJsonConverter.FromElement(element);
        if (result is IDictionary<string, Value> valueMap) return Value.FromObject(valueMap);

        if (result is IDictionary dictionary)
        {
            var members = new List<KeyValuePair<string, Value>>();
            foreach (DictionaryEntry entry in dictionary)
            {
                if (entry.Key is not string key) continue;
                members.Add(new KeyValuePair<string, Value>(key, ToValue(entry.Value)));
            }

            return Value.FromObject(members);
        }

        if (result is IEnumerable sequence)
        {
            var items = new List<Value>();
            foreach (object? item in sequence) items.Add(ToValue(item));
            return Value.FromList(items);
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(result, Json));
            return ValueJsonConverter.FromElement(document.RootElement);
        }
        catch (Exception)
        {
            return Value.FromText(result.ToString() ?? "");
        }
    }

    /// <summary>值相等（含列表 / 对象递归）；宿主回传变量时用来只写回真正变了的键。</summary>
    public static bool ValueEquals(Value left, Value right)
    {
        if (ReferenceEquals(left, right)) return true;
        if (left.Kind != right.Kind) return false;

        switch (left.Kind)
        {
            case ValueKind.text:
                return string.Equals(left.AsText(), right.AsText(), StringComparison.Ordinal);
            case ValueKind.number:
                return left.NumberValue.Equals(right.NumberValue);
            case ValueKind.@bool:
                return left.BoolValue == right.BoolValue;
            case ValueKind.list:
                if (left.Items.Count != right.Items.Count) return false;
                for (int i = 0; i < left.Items.Count; i++)
                    if (!ValueEquals(left.Items[i], right.Items[i])) return false;
                return true;
            case ValueKind.@object:
                if (left.Members.Count != right.Members.Count) return false;
                foreach (KeyValuePair<string, Value> pair in left.Members)
                {
                    if (!right.Members.TryGetValue(pair.Key, out Value? other)) return false;
                    if (!ValueEquals(pair.Value, other)) return false;
                }

                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// 脚本里 <c>lt.Actions.CallSub("id", new { who = "x" })</c> 的输入 → 字典。
    /// 值为 <c>null</c> 的项视为没给：不放进字典，让单元 / 子动作走自己的默认值；空串仍是一次显式赋值。
    /// </summary>
    public static IReadOnlyDictionary<string, Value> ToValueMap(object? inputs)
    {
        var result = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase);
        if (inputs == null) return result;

        if (inputs is IReadOnlyDictionary<string, Value> readOnlyValues)
        {
            foreach (KeyValuePair<string, Value> pair in readOnlyValues)
                if (pair.Value != null) result[pair.Key] = pair.Value;
            return result;
        }

        if (inputs is IDictionary<string, Value> values)
        {
            foreach (KeyValuePair<string, Value> pair in values)
                if (pair.Value != null) result[pair.Key] = pair.Value;
            return result;
        }

        if (inputs is IDictionary dictionary)
        {
            foreach (DictionaryEntry entry in dictionary)
            {
                if (entry.Value == null) continue;
                if (entry.Key is string key) result[key] = ToValue(entry.Value);
            }

            return result;
        }

        if (inputs is IEnumerable<KeyValuePair<string, object?>> pairs)
        {
            foreach (KeyValuePair<string, object?> pair in pairs)
                if (pair.Value != null) result[pair.Key] = ToValue(pair.Value);
            return result;
        }

        foreach (PropertyInfo property in inputs.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            // 索引器（List 的 Item、字典的 indexer）需要参数，按普通属性读会抛 TargetParameterCountException。
            if (!property.CanRead || property.GetIndexParameters().Length > 0) continue;
            object? value = property.GetValue(inputs);
            if (value == null) continue;
            result[property.Name] = ToValue(value);
        }

        return result;
    }
}
