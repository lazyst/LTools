using System.Text.Json.Serialization;

namespace LTools.Core.Actions;

/// <summary>变量在子动作里的方向（普通动作里都是 <see cref="local"/>）。</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum VariableDirection
{
    local,
    input,
    output,
}

/// <summary>变量声明：名字 + 类型 + 默认值。</summary>
public sealed class VariableDef
{
    [JsonPropertyName("key")]
    public string Key { get; set; } = "";

    [JsonPropertyName("type")]
    public ValueKind Type { get; set; } = ValueKind.text;

    /// <summary>默认值；缺省时按 <see cref="Type"/> 给空值（"" / 0 / false / [] / {}）。</summary>
    [JsonPropertyName("default")]
    public Value? Default { get; set; }

    /// <summary>界面显示名（可选）。</summary>
    [JsonPropertyName("label")]
    public string Label { get; set; } = "";

    /// <summary>参数框里输入框下方那行说明（可选；脚本动作从 <c>[ActionParameter]</c> 同步）。</summary>
    [JsonPropertyName("description")]
    public string Description { get; set; } = "";

    /// <summary>
    /// 参数框的下拉选项，每行「标题|值」（只对 text 变量有意义；空 = 普通输入框）。
    /// </summary>
    [JsonPropertyName("options")]
    public string Options { get; set; } = "";

    /// <summary>参数框用多行输入框。</summary>
    [JsonPropertyName("multiLine")]
    public bool MultiLine { get; set; }

    /// <summary>
    /// 必填（只对子动作的输入变量有意义）：调用时必须给出非空值。
    /// 缺省 false = 非必填；有显式默认值时省略不算缺失。
    /// </summary>
    [JsonPropertyName("required")]
    public bool Required { get; set; }

    [JsonPropertyName("direction")]
    public VariableDirection Direction { get; set; }

    /// <summary>实际初始值（默认值按声明类型转换；缺失时给该类型的空值）。</summary>
    public Value Seed() => Default?.Coerce(Type) ?? DefaultFor(Type);

    /// <summary>复制声明（值不可变，直接共享）。</summary>
    public VariableDef Clone() => new()
    {
        Key = Key,
        Type = Type,
        Default = Default,
        Label = Label,
        Description = Description,
        Options = Options,
        MultiLine = MultiLine,
        Required = Required,
        Direction = Direction,
    };

    public static Value DefaultFor(ValueKind kind) => kind switch
    {
        ValueKind.text => Value.FromText(""),
        ValueKind.number => Value.FromNumber(0),
        ValueKind.@bool => Value.FromBool(false),
        ValueKind.list => Value.FromList(),
        ValueKind.@object => Value.FromObject(),
        _ => Value.Empty,
    };
}

/// <summary>
/// 子动作：一段可复用的步骤 + 带方向的变量。全局子动作存在数据根 <c>subactions/&lt;id&gt;.json</c>。
/// </summary>
public sealed class SubActionDef
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("icon")]
    public string Icon { get; set; } = "";

    [JsonPropertyName("description")]
    public string Description { get; set; } = "";

    [JsonPropertyName("variables")]
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public List<VariableDef> Variables { get; } = new();

    [JsonPropertyName("steps")]
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public List<Step> Steps { get; } = new();

    /// <summary>深拷贝（变量、步骤全部复制）。</summary>
    public SubActionDef Clone()
    {
        var clone = new SubActionDef
        {
            Id = Id,
            Name = Name,
            Icon = Icon,
            Description = Description,
        };

        foreach (var variable in Variables) clone.Variables.Add(variable.Clone());
        foreach (var step in Steps) clone.Steps.Add(step.Clone());

        return clone;
    }
}

/// <summary>
/// 一个动作：变量表 + 步骤列表（+ 元数据）。与子动作同构，差别只是子动作的变量带输入/输出标记。
/// <para>
/// 动作还可以带 <see cref="SubActions"/>：只属于这个动作的私有子动作。它们随动作分享，
/// 不进入全局 <see cref="SubActionStore"/>，所以界面事件不会污染公共子动作库。
/// </para>
/// </summary>
public sealed class ActionProgram
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("icon")]
    public string Icon { get; set; } = "";

    [JsonPropertyName("description")]
    public string Description { get; set; } = "";

    /// <summary>
    /// 常驻运行：正式运行时不设时长 / 步数 / 循环轮次上限，单独登记、不占普通运行的准入与队列。
    /// 试运行（编辑器 / MCP / 子动作）仍受安全预算约束。缺省 false。
    /// </summary>
    [JsonPropertyName("resident")]
    public bool Resident { get; set; }

    /// <summary>
    /// 允许动作并发多实例：默认 false = 单实例（同一动作已有顶层运行或已在队列时拒绝再次提交）。
    /// 开启后完全按全局运行档位与容量决定并发 / 排队；常驻动作固定单实例，忽略此开关。
    /// </summary>
    [JsonPropertyName("allowMultipleInstances")]
    public bool AllowMultipleInstances { get; set; }

    /// <summary>
    /// 值守：常驻运行结束后要不要自动重启（见 <see cref="RestartMode"/>）。缺省 <see cref="RestartMode.off"/>。
    /// 只有 <see cref="Resident"/> 为 true 时有效。
    /// </summary>
    [JsonPropertyName("restart")]
    public RestartMode Restart { get; set; }

    /// <summary>值守重启的基础退避毫秒数（500–60000，默认 1000），失败后按 2 的幂递增到 60 秒。</summary>
    [JsonPropertyName("restartBackoffMs")]
    public int RestartBackoffMs { get; set; } = DefaultRestartBackoffMs;

    /// <summary>值守退避的默认值。</summary>
    public const int DefaultRestartBackoffMs = 1000;

    /// <summary>
    /// 再次运行策略：常驻动作已经在运行时又提交同一动作，这次提交怎么办。
    /// 缺省 <see cref="ResidentRepeat.notify"/>（维持原提示 + 拒绝）。只有 <see cref="Resident"/> 为 true 时有效。
    /// </summary>
    [JsonPropertyName("onRepeat")]
    public ResidentRepeat OnRepeat { get; set; }

    /// <summary>
    /// 再次运行策略 = <see cref="ResidentRepeat.action"/> 时要运行的普通动作 Id。
    /// 只有 <see cref="Resident"/> 为 true 且 <see cref="OnRepeat"/> 为 action 时有效。
    /// </summary>
    [JsonPropertyName("onRepeatAction")]
    public string OnRepeatAction { get; set; } = "";

    /// <summary>
    /// 步骤没有显式覆盖时沿用的动作级默认选项（失败时 / 执行后等待 / 重试次数 / 重试间隔）。
    /// 缺省即旧行为（stop / 0 / 0 / 500）。
    /// </summary>
    private ActionStepDefaults _stepDefaults = new();

    [JsonPropertyName("stepDefaults")]
    public ActionStepDefaults StepDefaults
    {
        get => _stepDefaults;
        set => _stepDefaults = value ?? new ActionStepDefaults();
    }

    /// <summary>解析一步的有效选项：显式覆盖优先，否则跟随 <see cref="StepDefaults"/>。</summary>
    public ResolvedStepOptions ResolveStepOptions(Step step) => StepOptions.Resolve(step, _stepDefaults);

    [JsonPropertyName("variables")]
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public List<VariableDef> Variables { get; } = new();

    [JsonPropertyName("steps")]
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public List<Step> Steps { get; } = new();

    /// <summary>
    /// 动作内子动作：只属于这个动作，随动作保存 / 备份 / 分享。
    /// <para>
    /// <see cref="SubActionDef.Id"/> 是**动作内的 slug**（如 <c>print</c>），不是全局 ULID；
    /// 全局子动作仍然由 <see cref="SubActionStore"/> 生成 ULID。引用时本地优先，找不到再查全局。
    /// </para>
    /// </summary>
    [JsonPropertyName("subActions")]
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public List<SubActionDef> SubActions { get; } = new();

    /// <summary>深拷贝（变量、步骤、动作内子动作全部复制）。</summary>
    public ActionProgram Clone()
    {
        var clone = new ActionProgram
        {
            Id = Id,
            Name = Name,
            Icon = Icon,
            Description = Description,
            Resident = Resident,
            AllowMultipleInstances = AllowMultipleInstances,
            Restart = Restart,
            RestartBackoffMs = RestartBackoffMs,
            OnRepeat = OnRepeat,
            OnRepeatAction = OnRepeatAction,
            StepDefaults = StepDefaults.Clone(),
        };

        foreach (var variable in Variables) clone.Variables.Add(variable.Clone());
        foreach (var step in Steps) clone.Steps.Add(step.Clone());
        foreach (var subAction in SubActions) clone.SubActions.Add(subAction.Clone());

        return clone;
    }
}
