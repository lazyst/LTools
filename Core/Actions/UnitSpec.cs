using System.Text.Json.Serialization;

namespace LTools.Core.Actions;

/// <summary>动作单元种类。<see cref="pure"/> = 只算值，可以内联在任何「值」的位置。</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum UnitKind
{
    /// <summary>有副作用的普通步骤。</summary>
    action,

    /// <summary>取值动作单元：找图 / 取剪贴板 / 读窗口…可以内联在参数或条件里。</summary>
    pure,
}

/// <summary>参数编辑器形态。只描述「应该长什么样」，由 UI 层实现。</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum InputEditor
{
    text,
    multiline,

    /// <summary>
    /// 代码：等宽多行编辑器 + 「检查语法」按钮。配 <see cref="InputSpec.Raw"/> 用，
    /// 内容原样交给动作单元（不做 <c>${变量}</c> 模板渲染，否则脚本里的花括号会被当成取值）。
    /// </summary>
    code,

    number,
    boolean,
    enumList,
    file,
    folder,
    image,

    /// <summary>
    /// 按键：两级下拉（分类 → 键），候选来自 <c>Features/KeyCatalog</c>。
    /// 值仍是英文键名（<c>enter</c> / <c>f5</c> / <c>a</c> / <c>numpad0</c>），与 <c>KeyStroke</c> 一致。
    /// </summary>
    key,

    /// <summary>多选（存 <c>a+b</c>，按 <see cref="InputSpec.Options"/> 的顺序拼），画成一排勾选框。</summary>
    flags,

    /// <summary>
    /// 键鼠回放的录制数据：只读摘要 + 「录制 / 从键鼠回放复制 / 清空」，
    /// 不把那一大段文本摊进输入框（见 Views/ActionEditor/MacroDataArgEditor.cs）。
    /// </summary>
    macroData,
    /// <summary>
    /// 屏幕区域 <c>x,y,w,h</c>：文本 + 「框选…」按钮，拖一块屏幕自动填进来。
    /// 配套的枚举参数（<c>region</c> / <c>mode</c>）由参数对话框按 <c>VisibleWhen</c> 自动切到 <c>rect</c>。
    /// </summary>
    region,
    variable,
    condition,
}

/// <summary>步骤可以携带哪种子步骤。</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BodyKind
{
    none,

    /// <summary>循环体（<c>body</c>）。</summary>
    body,

    /// <summary>条件分支（<c>then</c> / <c>else</c>）。</summary>
    thenElse,

    /// <summary>并行分支（<c>branches</c>）：每一支是一个子运行，只有 <c>flow.parallel</c> 用。</summary>
    branches,

    /// <summary>可读性分组（<c>body</c>）：纯容器、不改变执行，只有 <c>flow.group</c> 用。</summary>
    group,
}

/// <summary>
/// 一个输入参数的声明。编辑器、参数校验、步骤摘要都由这份元数据派生。
/// </summary>
/// <param name="Key">存储键。</param>
/// <param name="Label">界面显示名。</param>
/// <param name="Type">期望的值类型；<c>null</c> = 任意类型。</param>
/// <param name="Editor">编辑器形态。</param>
/// <param name="Required">是否必填。</param>
/// <param name="Default">默认值。</param>
/// <param name="VisibleWhen">显示条件（如 <c>operation == 'write'</c>），由 UI 解释。</param>
/// <param name="Options">枚举选项（<see cref="InputEditor.enumList"/> 用），存的是英文键。</param>
/// <param name="Labels">
/// 该参数私有的选项中文名，优先于 <see cref="OptionLabels"/> 的全局表。
/// 只在同一个键于不同动作单元含义不同时才用（如 <c>add</c>：列表里是「追加一项」、计算里是「加法」）。
/// </param>
/// <param name="Raw">
/// true = 字面量**原样**传入，不做 <c>${变量}</c> 模板渲染。代码类参数（<see cref="InputEditor.code"/>）
/// 必须打开，否则脚本里的 <c>${…}</c> 会被求值，甚至因为变量不存在而整步失败。
/// </param>
/// <param name="Description">
/// 一句话说明「这个框里该填什么」：格式、单位、可填变量与否、常见取值。
/// 参数表单把它显示在输入框下方（见 <c>Core/Actions/InputHint</c>）；不填时按 <see cref="Type"/> /
/// <see cref="Editor"/> 给一句默认说明，所以必填项之外不必逐条重复「文本」「数字」这类废话。
/// </param>
/// <param name="Advanced">
/// true = 调优参数（超时、轮询间隔、相似度、焦点延时…），参数表单把它们收进「高级参数」里，
/// 默认折叠；已经设过值的会自动展开，不会把用户填过的参数藏起来。
/// </param>
/// <param name="Pickers">
/// 输入框右侧「▾ 来源」里能选的取值方式（<see cref="PickerKind"/>）。不写时按
/// <see cref="InputEditor"/> 推默认（文本 → 变量 / 取值动作单元，文件 → 再加「文件…」），
/// 只在默认不够时补，例如窗口标题加 <see cref="PickerKind.window"/>。
/// </param>
/// <param name="OptionParams">
/// 选项可见参数：写在**枚举驱动参数**上，键 = 选项值（英文键），值 = 该选项启用哪些参数键。
/// 用户选了这个选项，只显示集合里的参数输入框。一个动作单元最多一个驱动键；没被任何选项列出的
/// 参数不归它管（始终可见）。布尔 / 跨键的附加条件仍写 <see cref="VisibleWhen"/>，两者按 AND 求值。
/// 规格见 <c>docs/params.md</c>。
/// </param>
/// <param name="Language">
/// 多行文本里的语法（高亮 / 格式化 / 文本编辑器用）。代码类参数不必填，编辑器按动作单元键推导；
/// 只有 JSON / HTML 这类「编辑器形态是普通多行、但内容有语法」的参数才需要显式写。
/// </param>
public sealed record InputSpec(
    string Key,
    string Label,
    ValueKind? Type = null,
    InputEditor Editor = InputEditor.text,
    bool Required = false,
    Value? Default = null,
    string? VisibleWhen = null,
    IReadOnlyList<string>? Options = null,
    IReadOnlyDictionary<string, string>? Labels = null,
    bool Raw = false,
    string? Description = null,
    bool Advanced = false,
    PickerKind? Pickers = null,
    IReadOnlyDictionary<string, IReadOnlyList<string>>? OptionParams = null,
    CodeLanguage Language = CodeLanguage.text,
    IReadOnlyList<SpecialValue>? SpecialValues = null)
{
    /// <summary>这个输入框实际能用的来源（<see cref="Pickers"/> 为空时按编辑器形态推）。</summary>
    public PickerKind PickerSet => Pickers ?? PickerDefaults.For(this);
}

/// <summary>
/// 参数的特殊值：下拉里单独一组「特殊值」，选中后填这个字面量；
/// 当前值正好等于它时，输入框下方标一个标签（如「默认值」「一直等」）。
/// <see cref="Value"/> 原样写进步骤，空串表示「留空」这种模式。
/// </summary>
public sealed record SpecialValue(string Label, string Value, string? Description = null);

/// <summary>
/// 特殊值声明的简写：<c>SpecialValueList.Of(("默认值", "0", "用单元默认值"), ("一直等", "-1", null))</c>。
/// </summary>
internal static class SpecialValueList
{
    public static IReadOnlyList<SpecialValue> Of(
        params (string Label, string Value, string? Description)[] rows) =>
        rows.Select(row => new SpecialValue(row.Label, row.Value, row.Description)).ToArray();
}

/// <summary>
/// 「选项可见参数」（<see cref="InputSpec.OptionParams"/>）的简写构造：
/// <c>OptionMap.Of(("click", ["x", "y"]), ("drag", ["x", "y", "dx", "dy"]))</c>。
/// 键 = 选项值（英文键），值 = 该选项启用哪些参数键。
/// </summary>
internal static class OptionMap
{
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Of(
        params (string Option, string[] Keys)[] rows)
    {
        var map = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (option, keys) in rows) map[option] = keys;
        return map;
    }
}

/// <summary>一个输出参数的声明。输出要写哪个变量由步骤的 <c>out</c> 映射决定。</summary>
/// <param name="Key">输出键。</param>
/// <param name="Label">界面显示名。</param>
/// <param name="Type">输出值类型；<c>null</c> = 任意。</param>
/// <param name="DefaultVariable">新建步骤时建议的变量名。</param>
/// <param name="Description">
/// 一句话说明「这个变量装的是什么」（含空值 / 前置条件等坑）。
/// 参数表单的提示行、变量插入菜单和将来的动作单元文档都由它派生，别再另写一份文案。
/// </param>
public sealed record OutputSpec(
    string Key,
    string Label,
    ValueKind? Type = null,
    string? DefaultVariable = null,
    string? Description = null);

/// <summary>动作单元的静态声明：键、名称、分类、输入/输出规格、是否携带子步骤。</summary>
public sealed class UnitSpec
{
    public required string Key { get; init; }

    public required string Name { get; init; }

    public string Category { get; init; } = "";

    public string Icon { get; init; } = "";

    public string Description { get; init; } = "";

    public UnitKind Kind { get; init; } = UnitKind.action;

    public BodyKind Body { get; init; } = BodyKind.none;

    /// <summary>
    /// 这一种步骤带条件组（<see cref="Step.When"/>）：<c>flow.if</c> / <c>flow.while</c>。
    /// 条件不是参数，所以不在 <see cref="Inputs"/> 里；编辑器凭这一位决定要不要画条件编辑器。
    /// </summary>
    public bool Conditioned { get; init; }

    /// <summary>
    /// 允许步骤携带声明之外的参数（如「调用子动作」按输入变量名传值）。
    /// 这些参数照常求值，但不在 <see cref="Inputs"/> 里，编辑器需要另行生成表单。
    /// </summary>
    public bool DynamicInputs { get; init; }

    /// <summary>
    /// 这一步必须由人操作（弹选择框 / 输入框 / 点选遮罩 / 等待关窗），AI 真跑会一直等下去。
    /// MCP 的 <c>ltools_staging_run</c> 在开跑前拦住，让 agent 写完后交给用户验证。
    /// </summary>
    public bool RequiresHuman { get; init; }

    /// <summary>
    /// 只给编辑器看的步骤（注释）：运行时直接跳过，不占步数、不进轨迹、不执行任何操作。
    /// 不能有输出、子步骤、条件或动态参数，也不能是取值单元。
    /// </summary>
    public bool EditorOnly { get; init; }

    /// <summary>
    /// 这一单元是某种**动作形态**的载体（<c>script.action</c> 之于脚本动作）：形态由程序结构派生，
    /// 载体只是它的落点，不是可插的步骤——不进工具箱与插入菜单，只能由形态自己的入口创建。
    /// 将来再有同类载体，在这一位声明即可，过滤器不必按单元键点名。
    /// </summary>
    public bool ShapeCarrier { get; init; }

    public IReadOnlyList<InputSpec> Inputs { get; init; } = Array.Empty<InputSpec>();

    public IReadOnlyList<OutputSpec> Outputs { get; init; } = Array.Empty<OutputSpec>();

    /// <summary>这个单元可能抛出的失败性质（契约表 <see cref="FailureMatrix"/>；只用于 retryOn / 文档）。</summary>
    public IReadOnlyList<ActionErrorKind> Failures => FailureMatrix.Of(this);

    /// <summary>
    /// 参数可见性模型（选项门槛 + 附加条件）：第一次求值时建一次并缓存。
    /// 声明在对象初始化器里才赋完，所以只能延迟建（<see cref="Lazy{T}"/>，线程安全）。
    /// </summary>
    private readonly Lazy<VisibilityModel> _visibility;

    internal VisibilityModel Visibility => _visibility.Value;

    public UnitSpec() => _visibility = new Lazy<VisibilityModel>(() => new VisibilityModel(this));

    /// <summary>校验声明自身是否完整；注册时调用，避免坏动作单元漏到运行时。</summary>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Key))
            throw new ActionException("动作单元缺少 Key");

        if (string.IsNullOrWhiteSpace(Name))
            throw new ActionException($"动作单元「{Key}」缺少 Name");

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var input in Inputs)
        {
            if (string.IsNullOrWhiteSpace(input.Key))
                throw new ActionException($"动作单元「{Key}」有输入缺少 Key");
            if (!seen.Add(input.Key))
                throw new ActionException($"动作单元「{Key}」的输入「{input.Key}」重复");
            if (input.Default != null && input.Type != null && input.Default.Kind != input.Type)
            {
                try { input.Default.Coerce(input.Type); }
                catch (ActionException ex)
                {
                    throw new ActionException(
                        $"动作单元「{Key}」的输入「{input.Key}」默认值类型不对：{ex.Message}", ex);
                }
            }
        }

        seen.Clear();
        foreach (var output in Outputs)
        {
            if (string.IsNullOrWhiteSpace(output.Key))
                throw new ActionException($"动作单元「{Key}」有输出缺少 Key");
            if (!seen.Add(output.Key))
                throw new ActionException($"动作单元「{Key}」的输出「{output.Key}」重复");
        }

        if (EditorOnly)
        {
            if (Kind != UnitKind.action)
                throw new ActionException($"动作单元「{Key}」是编辑器专用，不能是取值单元");
            if (Outputs.Count > 0)
                throw new ActionException($"动作单元「{Key}」是编辑器专用，不能声明输出");
            if (Body != BodyKind.none || Conditioned || DynamicInputs || RequiresHuman)
                throw new ActionException(
                    $"动作单元「{Key}」是编辑器专用，不能有子步骤 / 条件 / 动态参数 / 人工操作");
        }

        ValidateOptionParams();
        ValidateVisibility();
    }

    /// <summary>
    /// 校验可见性声明（P4）：<see cref="InputSpec.VisibleWhen"/> 的每一段都要能解析、
    /// 引用的键必须真实存在、带引号的枚举字面量必须在该参数的 <see cref="InputSpec.Options"/> 里。
    /// </summary>
    /// <remarks>
    /// 拼错的可见条件最难查：运行期只是「某个参数永远不显示」，不会报错。所以注册时就拦下，
    /// 和 <see cref="ValidateOptionParams"/> 同一个口径。枚举驱动的可见性请优先写
    /// <see cref="InputSpec.OptionParams"/>（它有结构、能导出成知识包表格）。
    /// </remarks>
    private void ValidateVisibility()
    {
        var byKey = new Dictionary<string, InputSpec>(StringComparer.OrdinalIgnoreCase);
        foreach (var input in Inputs)
            if (!byKey.ContainsKey(input.Key)) byKey[input.Key] = input;

        foreach (var input in Inputs)
        {
            if (string.IsNullOrWhiteSpace(input.VisibleWhen)) continue;

            string where = $"动作单元「{Key}」的参数「{input.Key}」的 VisibleWhen「{input.VisibleWhen}」";
            List<VisibilityTerm> terms = VisibilityModel.ParseRule(input.VisibleWhen, out string[] unparsed);

            if (unparsed.Length > 0)
                throw new ActionException($"{where}解析不了：「{unparsed[0]}」（支持 key == '值' / key in ('a','b') / 用 || 连接）");

            foreach (VisibilityTerm term in terms)
            {
                if (!byKey.TryGetValue(term.Key, out var driver))
                    throw new ActionException($"{where}引用了不存在的参数「{term.Key}」");

                // 带引号的枚举字面量必须在 Options 里；裸值（true / false）是布尔，不查。
                if (!term.Quoted || driver.Options is not { Count: > 0 } options) continue;

                foreach (string value in term.Values)
                    if (!options.Contains(value, StringComparer.OrdinalIgnoreCase))
                        throw new ActionException($"{where}里的「{value}」不是「{term.Key}」的选项");
            }
        }
    }

    /// <summary>
    /// 校验「选项可见参数」（<see cref="InputSpec.OptionParams"/>）声明：
    /// 只允许写在 <see cref="InputEditor.enumList"/> 参数上、键必须在该参数的 <see cref="InputSpec.Options"/> 里、
    /// 值里出现的参数键必须真实存在、一个动作单元最多一个驱动键。
    /// 拼错要在注册时就报出来，别等运行时「某个参数永远不显示」。
    /// </summary>
    private void ValidateOptionParams()
    {
        var keys = new HashSet<string>(Inputs.Select(i => i.Key), StringComparer.OrdinalIgnoreCase);
        InputSpec? driver = null;

        foreach (var input in Inputs)
        {
            if (input.OptionParams is not { Count: > 0 }) continue;

            if (input.Editor != InputEditor.enumList)
                throw new ActionException(
                    $"动作单元「{Key}」的参数「{input.Key}」写了 OptionParams，但它不是 enumList 参数");

            if (input.Options is not { Count: > 0 })
                throw new ActionException(
                    $"动作单元「{Key}」的参数「{input.Key}」写了 OptionParams，却没有声明 Options");

            if (driver != null)
                throw new ActionException(
                    $"动作单元「{Key}」有多个选项驱动键：「{driver.Key}」与「{input.Key}」（只允许一个）");
            driver = input;

            foreach (var pair in input.OptionParams!)
            {
                if (!input.Options.Contains(pair.Key, StringComparer.OrdinalIgnoreCase))
                    throw new ActionException(
                        $"动作单元「{Key}」的参数「{input.Key}」的 OptionParams 里有未知选项「{pair.Key}」");

                foreach (string target in pair.Value)
                {
                    if (string.Equals(target, input.Key, StringComparison.OrdinalIgnoreCase))
                        throw new ActionException(
                            $"动作单元「{Key}」的参数「{input.Key}」的 OptionParams 把驱动键自己列了进去");
                    if (!keys.Contains(target))
                        throw new ActionException(
                            $"动作单元「{Key}」的参数「{input.Key}」的 OptionParams 引用了不存在的参数「{target}」");
                }
            }
        }
    }
}
