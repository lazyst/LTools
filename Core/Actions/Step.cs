using System.Text.Json;
using System.Text.Json.Serialization;

namespace LTools.Core.Actions;

/// <summary>步骤失败后的处理方式。</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum FailMode
{
    /// <summary>中止整个动作（默认）。</summary>
    stop,

    /// <summary>记录错误后继续下一步。</summary>
    @continue,
}

/// <summary>一个参数值的来源：字面量 / 变量。</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum StepArgKind
{
    literal,
    variable,
}

/// <summary>
/// 参数值。JSON 两态：
/// <list type="bullet">
/// <item><c>"文本"</c> / <c>42</c> / <c>true</c> / 数组 / 对象 — 字面量（文本支持 <c>${...}</c> 模板）</item>
/// <item><c>{"var": "name"}</c> — 取变量（保留类型）</item>
/// </list>
/// 要「先用一个动作单元算出值再当参数」就写一步，把结果 <c>out</c> 到变量，这里引用那个变量。
/// </summary>
[JsonConverter(typeof(StepArgConverter))]
public sealed class StepArg
{
    private StepArg(StepArgKind kind, Value? literal = null, string? variable = null)
    {
        Kind = kind;
        Literal = literal ?? Value.Empty;
        VariablePath = variable ?? "";
    }

    public StepArgKind Kind { get; }

    /// <summary>字面量值（<see cref="StepArgKind.literal"/>）。</summary>
    public Value Literal { get; }

    /// <summary>变量路径（<see cref="StepArgKind.variable"/>），支持 <c>a.b[0]</c>。</summary>
    public string VariablePath { get; }

    /// <summary>
    /// 「等于没填」：空文本、空变量名。
    /// 必填校验共用这一条，别各写一套。
    /// </summary>
    public bool IsEmpty => Kind switch
    {
        StepArgKind.variable => VariablePath.Trim().Length == 0,
        _ => Literal.Kind == ValueKind.text && Literal.AsText().Length == 0,
    };

    public static StepArg FromText(string? text) => new(StepArgKind.literal, Value.FromText(text));

    public static StepArg FromNumber(double number) => new(StepArgKind.literal, Value.FromNumber(number));

    public static StepArg FromBool(bool flag) => new(StepArgKind.literal, Value.FromBool(flag));

    public static StepArg FromValue(Value value) => new(StepArgKind.literal, value);

    public static StepArg FromVar(string path) => new(StepArgKind.variable, variable: path);

    /// <summary>深拷贝（字面量值本身不可变，直接共享）。</summary>
    public StepArg Clone() => Kind switch
    {
        StepArgKind.variable => new StepArg(StepArgKind.variable, variable: VariablePath),
        _ => new StepArg(StepArgKind.literal, literal: Literal),
    };

    /// <summary>求值。字面量文本会渲染 <c>${...}</c>（列表 / 对象里的文本也递归渲染）；其余保留原始类型。</summary>
    internal Value Resolve(StepContext ctx) => Resolve(ctx, renderLiteral: true);

    /// <summary>
    /// 求值；<paramref name="renderLiteral"/> = false 时字面量文本原样返回（代码类参数用，
    /// 脚本里的 <c>${…}</c> 不该被当模板求值）。
    /// </summary>
    internal Value Resolve(StepContext ctx, bool renderLiteral) => Kind switch
    {
        StepArgKind.literal => renderLiteral ? RenderLiteral(Literal, ctx.Scope) : Literal,
        StepArgKind.variable => ctx.Scope.Resolve(VariablePath),
        _ => Value.Empty,
    };

    /// <summary>
    /// 渲染字面量文本里的 <c>${…}</c>；整串恰好只有一个变量引用时直接取那个变量（保留列表 / 对象类型）。
    /// </summary>
    /// <remarks>
    /// 「整串只有一个 <c>${名}</c>」= 引用，不是「拼一段文本」：界面上写参数（<c>ValueField</c>）与
    /// 步骤文本（<c>StepText</c>）本来就是这么存的（`{"var": "名"}`），只有直写 JSON / 构造模板时
    /// 才会留下字面量。不认这条的话，列表会被 <see cref="Value.AsText"/> 压成 <c>[a, b, c]</c> 这种
    /// 「看着像 JSON 其实不是」的形状，再按参数类型解析就炸（列表参数当 JSON 数组解析、报的是 JSON 语法错）。
    /// 嵌套项（字面量列表 / 对象里的文本）同样按这条走，规则只有一处。
    /// </remarks>
    private static Value RenderLiteral(Value value, VariableScope scope)
    {
        if (value.Kind == ValueKind.text &&
            TextTemplate.TrySingleVariable(value.AsText(), out string path))
            return scope.Resolve(path);

        return value.Kind switch
        {
            ValueKind.text => Value.FromText(TextTemplate.Render(value.AsText(), scope)),
            ValueKind.list => Value.FromList(value.Items.Select(item => RenderLiteral(item, scope))),
            ValueKind.@object => Value.FromObject(value.Members.Select(kv =>
                new KeyValuePair<string, Value>(kv.Key, RenderLiteral(kv.Value, scope)))),
            _ => value,
        };
    }

    public override string ToString() => Kind switch
    {
        StepArgKind.literal => $"\"{Literal.AsText()}\"",
        _ => "${" + VariablePath + "}",
    };
}

/// <summary>
/// 步骤：动作单元的一次使用。纯数据，可序列化。
/// </summary>
/// <remarks>
/// 控制流不是节点图：<c>if</c> / 循环就是普通步骤，分支体放在 <see cref="Then"/> /
/// <see cref="Elif"/> / <see cref="Else"/> / <see cref="Body"/> 里，编辑器和执行器都只处理一种递归；
/// 并行是例外——<see cref="Branches"/> 里每一支交给子运行，父运行只等它们收尾。
/// </remarks>
public sealed class Step
{
    [JsonPropertyName("unit")]
    public string Unit { get; set; } = "";

    [JsonPropertyName("in")]
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public Dictionary<string, StepArg> In { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>输出键 → 变量名（不写则丢弃该输出）。</summary>
    [JsonPropertyName("out")]
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public Dictionary<string, string> Out { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 条件组：只有 <c>flow.if</c> / <c>flow.while</c>（<see cref="UnitSpec.Conditioned"/>）用；
    /// 其余单元是空组。条件和步骤参数无关，不放在 <see cref="In"/> 里。
    /// </summary>
    [JsonPropertyName("when")]
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public ConditionSet When { get; } = new();

    /// <summary>循环体。</summary>
    [JsonPropertyName("body")]
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public List<Step> Body { get; } = new();

    /// <summary>条件为真（第一支）。</summary>
    [JsonPropertyName("then")]
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public List<Step> Then { get; } = new();

    /// <summary>「否则如果…」：按顺序判定，第一个成立的执行；条件在 <see cref="Branch.When"/>。</summary>
    [JsonPropertyName("elif")]
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public List<Branch> Elif { get; } = new();

    /// <summary>条件为假（最后一支，可空）。</summary>
    [JsonPropertyName("else")]
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public List<Step> Else { get; } = new();

    /// <summary>
    /// 并行分支（只有 <c>flow.parallel</c> 用）：每一支在独立子运行里跑，
    /// 顺序固定排在 <see cref="Then"/> / <see cref="Elif"/> / <see cref="Else"/> / <see cref="Body"/> 之后。
    /// </summary>
    [JsonPropertyName("branches")]
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public List<ParallelBranch> Branches { get; } = new();

    [JsonPropertyName("note")]
    public string? Note { get; set; }

    [JsonPropertyName("disabled")]
    public bool Disabled { get; set; }

    /// <summary>失败时未显式覆盖（null）则跟随动作级默认。</summary>
    [JsonPropertyName("onFail")]
    public FailMode? OnFail { get; set; }

    /// <summary>执行完本步后等待的毫秒数（可取消）；未显式覆盖（null）则跟随动作级默认。</summary>
    [JsonPropertyName("delayMs")]
    public int? DelayMs { get; set; }

    /// <summary>
    /// 失败后最多再试几次（0 = 不重试）；未显式覆盖（null）则跟随动作级默认。
    /// 只重试**这一步自己**抛的错：被停止、<c>flow.break</c> / <c>continue</c> / <c>return</c> 这类控制信号从不重试。
    /// </summary>
    [JsonPropertyName("retry")]
    public int? Retry { get; set; }

    /// <summary>两次尝试之间等待的毫秒数（可被停止热键打断）；未显式覆盖（null）则跟随动作级默认。</summary>
    [JsonPropertyName("retryDelayMs")]
    public int? RetryDelayMs { get; set; }

    /// <summary>
    /// 只重试这几类失败（逗号分隔的 <see cref="ActionErrors.Keys"/>，如 <c>notFound,timeout</c>）；
    /// 空 = 任何失败都重试（默认）。停止 / 预算耗尽永不重试。
    /// </summary>
    [JsonPropertyName("retryOn")]
    public string? RetryOn { get; set; }

    /// <summary>解析后的有效选项：未显式覆盖的字段跟随动作级默认。</summary>
    public ResolvedStepOptions ResolveOptions(ActionStepDefaults? defaults = null) =>
        StepOptions.Resolve(this, defaults);

    /// <summary>重试间隔的默认值（`retryDelayMs` 缺省时）。</summary>
    public const int DefaultRetryDelayMs = 500;

    /// <summary>单步最多重试几次（超过就不拦、但校验会报错；引擎按它夹取）。</summary>
    public const int MaxRetry = 10;

    public static Step Of(string unit) => new() { Unit = unit };

    /// <summary>设置一个参数（链式写法，便于构造测试用例）。</summary>
    public Step With(string key, StepArg arg)
    {
        In[key] = arg;
        return this;
    }

    /// <summary>设置一个文本参数。</summary>
    public Step WithText(string key, string? text) => With(key, StepArg.FromText(text));

    /// <summary>设置一个变量参数。</summary>
    public Step WithVar(string key, string variable) => With(key, StepArg.FromVar(variable));

    /// <summary>把某个输出写到变量。</summary>
    public Step Output(string key, string variable)
    {
        Out[key] = variable;
        return this;
    }

    /// <summary>
    /// 递归枚举所有子步骤（含自身）。顺序固定为 Then → Elif → Else → Body → Branches，
    /// 与 <see cref="StepLocator"/> / 编辑器列表一致；改这里先看定位器。
    /// </summary>
    public IEnumerable<Step> SelfAndDescendants()
    {
        yield return this;
        foreach (var child in Then.Concat(Elif.SelectMany(b => b.Steps)).Concat(Else).Concat(Body)
                     .Concat(Branches.SelectMany(b => b.Steps)))
            foreach (var step in child.SelfAndDescendants())
                yield return step;
    }

    /// <summary>深拷贝（参数、输出映射、子步骤全部复制）。</summary>
    public Step Clone()
    {
        var clone = new Step
        {
            Unit = Unit,
            Note = Note,
            Disabled = Disabled,
            OnFail = OnFail,
            DelayMs = DelayMs,
            Retry = Retry,
            RetryDelayMs = RetryDelayMs,
            RetryOn = RetryOn,
        };

        foreach (var pair in In) clone.In[pair.Key] = pair.Value.Clone();
        foreach (var pair in Out) clone.Out[pair.Key] = pair.Value;
        clone.When.CopyFrom(When);

        foreach (var child in Body) clone.Body.Add(child.Clone());
        foreach (var child in Then) clone.Then.Add(child.Clone());
        foreach (Branch branch in Elif) clone.Elif.Add(branch.Clone());
        foreach (var child in Else) clone.Else.Add(child.Clone());
        foreach (ParallelBranch branch in Branches) clone.Branches.Add(branch.Clone());

        return clone;
    }

    /// <summary>
    /// 把另一份步骤的参数 / 输出 / 条件 / 选项写回当前对象，**保留当前对象的子步骤列表与内容**。
    /// 编辑器保存步骤时原地更新这一份对象，行、右键菜单、抽屉与自动保存持有的步骤引用和分支列表
    /// 始终指向树里的同一个对象，不会因为保存换对象而失效。
    /// </summary>
    public void UpdateFrom(Step source)
    {
        if (ReferenceEquals(this, source)) return;

        Unit = source.Unit;
        Note = source.Note;
        Disabled = source.Disabled;
        OnFail = source.OnFail;
        DelayMs = source.DelayMs;
        Retry = source.Retry;
        RetryDelayMs = source.RetryDelayMs;
        RetryOn = source.RetryOn;

        In.Clear();
        foreach (var pair in source.In) In[pair.Key] = pair.Value.Clone();
        Out.Clear();
        foreach (var pair in source.Out) Out[pair.Key] = pair.Value;
        When.CopyFrom(source.When);
    }
}

/// <summary>
/// 「否则如果…」的一支：条件组 + 子步骤（与「如果」本身同一套比较方式与组合方式）。
/// </summary>
public sealed class Branch
{
    [JsonPropertyName("when")]
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public ConditionSet When { get; } = new();

    [JsonPropertyName("steps")]
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public List<Step> Steps { get; } = new();

    public Branch Clone()
    {
        var clone = new Branch();
        clone.When.CopyFrom(When);
        foreach (Step step in Steps) clone.Steps.Add(step.Clone());
        return clone;
    }
}

/// <summary>
/// 「并行」的一支：名称 + 子步骤 + 输出映射。每支是一个独立子运行（<c>flow.parallel</c>）。
/// </summary>
/// <remarks>
/// <see cref="Out"/> 是「父运行的变量名 → 分支里的变量名」（父变量 = 分支变量）。
/// 只有等这一支跑完（不是超时取消 / 任一分支收尾后还在跑）才把这个变量带回父运行；
/// 未声明的输出丢弃。
/// </remarks>
public sealed class ParallelBranch
{
    /// <summary>分支名（校验唯一；为空时位置文案退回「分支 N」）。</summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("steps")]
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public List<Step> Steps { get; } = new();

    /// <summary>父运行变量名 → 分支变量名（键是父变量、值是分支变量；不写则这一支什么都不带回）。</summary>
    [JsonPropertyName("out")]
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public Dictionary<string, string> Out { get; } = new(StringComparer.OrdinalIgnoreCase);

    public ParallelBranch Clone()
    {
        var clone = new ParallelBranch { Name = Name };
        foreach (Step step in Steps) clone.Steps.Add(step.Clone());
        foreach (var pair in Out) clone.Out[pair.Key] = pair.Value;
        return clone;
    }
}

/// <summary><see cref="StepArg"/> 的三态 JSON 转换。</summary>
public sealed class StepArgConverter : JsonConverter<StepArg>
{
    /// <summary>
    /// JSON 里写 <c>null</c> 时也要走 <see cref="Read"/>（默认 <c>false</c> 会让字典里留下 null，
    /// 运行期读参数直接空引用）。手写 / AI 生成的 JSON 里 <c>"a": null</c> 很常见，按空文本收下。
    /// </summary>
    public override bool HandleNull => true;

    public override StepArg Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
            return StepArg.FromText(reader.GetString());

        if (reader.TokenType == JsonTokenType.Number)
        {
            if (reader.TryGetDouble(out double number)) return StepArg.FromNumber(number);
            using var numberDoc = JsonDocument.ParseValue(ref reader);
            return StepArg.FromText(numberDoc.RootElement.GetRawText());
        }

        if (reader.TokenType == JsonTokenType.True) return StepArg.FromBool(true);
        if (reader.TokenType == JsonTokenType.False) return StepArg.FromBool(false);
        if (reader.TokenType == JsonTokenType.Null) return StepArg.FromText("");
        if (reader.TokenType == JsonTokenType.StartArray)
        {
            using var array = JsonDocument.ParseValue(ref reader);
            return StepArg.FromValue(ValueJsonConverter.FromElement(array.RootElement));
        }

        if (reader.TokenType != JsonTokenType.StartObject)
            throw new JsonException($"参数值写法无效：{reader.TokenType}");

        using var doc = JsonDocument.ParseValue(ref reader);
        var root = doc.RootElement;

        if (root.TryGetProperty("var", out var varElement))
        {
            string? path = varElement.GetString();
            if (string.IsNullOrWhiteSpace(path))
                throw new JsonException("{\"var\": ...} 缺少变量名");
            return StepArg.FromVar(path);
        }

        if (root.TryGetProperty("unit", out _))
            throw new JsonException(
                "参数里的 {\"unit\": …} 是已移除的「内联取值」：把它挪成独立的一步，" +
                "结果用 out 写进变量，这里改成 {\"var\": \"变量名\"}");

        // 其余对象整体当字面量对象
        return StepArg.FromValue(ValueJsonConverter.FromElement(root));
    }

    public override void Write(Utf8JsonWriter writer, StepArg value, JsonSerializerOptions options)
    {
        // 条件行里「不用的那一侧」是 null（一元判断没有右值），照实写 null 就行。
        if (value == null)
        {
            writer.WriteNullValue();
            return;
        }

        switch (value.Kind)
        {
            case StepArgKind.variable:
                writer.WriteStartObject();
                writer.WriteString("var", value.VariablePath);
                writer.WriteEndObject();
                break;

            default:
                ValueJsonConverter.WriteElement(writer, value.Literal);
                break;
        }
    }
}
