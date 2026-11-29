using System.Reflection;
using System.Text;
using LTools.Core.Actions;

namespace LTools.Core.Ai;

/// <summary>
/// 随包分发的「动作单元知识」：给外部 agent 按需检索的明文文件，而不是一次性塞进它看不到的系统提示词。
/// </summary>
/// <remarks>
/// <para>
/// 目录见 <c>docs/AI_AGENT.md</c> §5.1：
/// <code>
/// ai/knowledge/
///   format.md   动作 JSON 格式与工作流（内置常量）
///   units.md    从 StepRegistry 自动生成的动作单元目录
///   examples.md 3 个完整示例（内置常量）
///   .version    生成版本（程序集版本 + 动作单元数 + units.md 正文哈希）
/// </code>
/// </para>
/// <para>
/// 三份文件都**按内容比对重写**（<see cref="Ensure"/>）：手改过的、旧版本留下的都会恢复成本程序内置的内容。
/// AI 面向的规则必须和当前二进制一致，留着旧规则只会让 agent 写出程序不再接受的步骤。
/// </para>
/// <para>
/// 动作单元目录不手写：<see cref="UnitSpec"/> 的 Input / Output / VisibleWhen / Options / OptionParams
/// 已经是机器可读的，这里只负责排版。新增动作单元时不需要改这个文件，启动后 <see cref="Ensure"/> 会自动刷新。
/// </para>
/// </remarks>
internal static class KnowledgePack
{
    public static string Dir => Path.Combine(AppPaths.AiDir, "knowledge");

    public static string FormatPath => Path.Combine(Dir, "format.md");

    public static string UnitsPath => Path.Combine(Dir, "units.md");

    public static string ExamplesPath => Path.Combine(Dir, "examples.md");

    private static string VersionPath => Path.Combine(Dir, ".version");

    /// <summary>确保知识包存在且与当前程序一致。可在后台线程调用。</summary>
    /// <remarks>
    /// 以前只写缺失的文件：手改 / 旧版本留下的 <c>format.md</c>、<c>examples.md</c> 会一直生效，
    /// agent 照着过时的规则写动作，而程序已经不再接受那套写法。现在三份都按内容比对，
    /// **内置版本永远赢**（只多一次读文件的开销，几毫秒）。
    /// </remarks>
    public static void Ensure()
    {
        try
        {
            System.IO.Directory.CreateDirectory(Dir);

            string units = BuildUnitsMarkdown();
            WriteIfDifferent(UnitsPath, units);
            WriteIfDifferent(FormatPath, FormatText);
            WriteIfDifferent(ExamplesPath, ExamplesText);

            string version = CurrentVersion(units);
            string previous = File.Exists(VersionPath) ? File.ReadAllText(VersionPath, Encoding.UTF8).Trim() : "";
            if (!string.Equals(previous, version, StringComparison.Ordinal))
                File.WriteAllText(VersionPath, version, Utf8);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Ai", $"生成动作单元知识失败：{ex.Message}");
        }
    }

    /// <summary>强制重写三份知识文件（设置页「重新生成」）。返回写入的动作单元数。</summary>
    public static int Regenerate()
    {
        System.IO.Directory.CreateDirectory(Dir);
        string units = BuildUnitsMarkdown();
        File.WriteAllText(UnitsPath, units, Utf8);
        File.WriteAllText(FormatPath, FormatText, Utf8);
        File.WriteAllText(ExamplesPath, ExamplesText, Utf8);
        File.WriteAllText(VersionPath, CurrentVersion(units), Utf8);
        return StepRegistry.Default.Units.Count;
    }

    /// <summary>内容不同才写：避免每次启动都重写三份文件（也保住文件的修改时间）。</summary>
    private static void WriteIfDifferent(string path, string content)
    {
        if (File.Exists(path))
        {
            try
            {
                if (string.Equals(File.ReadAllText(path, Encoding.UTF8), content, StringComparison.Ordinal))
                    return;
            }
            catch (IOException)
            {
                // 读不了就照写（被占用 / 权限问题时下面那次写入会给出真正的错误）。
            }
        }

        File.WriteAllText(path, content, Utf8);
    }

    /// <summary>读一个知识文件（<c>format</c> / <c>units</c> / <c>examples</c>），不存在时先补齐。</summary>
    public static string Read(string name)
    {
        Ensure();
        string path = name.Trim().ToLowerInvariant() switch
        {
            "format" => FormatPath,
            "units" => UnitsPath,
            "examples" => ExamplesPath,
            _ => throw new ArgumentException($"未知的知识文件：{name}（可用 format / units / examples）"),
        };

        return File.Exists(path)
            ? File.ReadAllText(path, Encoding.UTF8)
            : throw new FileNotFoundException($"知识文件不存在：{path}");
    }

    // ============ units.md ============

    private static string CurrentVersion(string unitsMarkdown)
    {
        string assembly = Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "0.0.0";
        // 直接哈希**生成出来的正文**：动作单元参数 / 说明 / 选项 / 选项参数任何一处变了都要重写。
        // 只哈希「键 + 分类」的话，给某个动作单元换了一套参数（例如「模拟按键」重构）
        // 版本号不变，units.md 就一直停在旧内容，agent 照着旧参数写步骤会全部失败。
        byte[] hash = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(unitsMarkdown));
        return $"{assembly}|{StepRegistry.Default.Units.Count}|{Convert.ToHexString(hash)[..16].ToLowerInvariant()}";
    }

    private static string BuildUnitsMarkdown()
    {
        var units = StepRegistry.Default.Units
            .OrderBy(u => UnitCategories.Rank(u.Spec.Category))
            .ThenBy(u => u.Spec.Category, StringComparer.Ordinal)
            .ThenBy(u => u.Spec.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var md = new StringBuilder();
        md.AppendLine("# 动作单元目录");
        md.AppendLine();
        md.AppendLine("> 本文件由 LTools 从 `StepRegistry` 自动生成，**不要手改**；升级后可能整份重写。");
        md.AppendLine("> 只需要查某个动作单元时，用 `ltools_units_get(key)` 拿它的完整规格；这里适合整段读 / grep。");
        md.AppendLine();
        md.AppendLine($"共 {units.Count} 个动作单元。`pure` = 取值动作单元（只算值、没有副作用，写成一步把结果 `out` 到变量）；`action` = 有副作用的普通步骤。");
        md.AppendLine();
        md.AppendLine("有选项参数的动作单元会先给一张「选项 → 生效参数」表；参数表的「可见条件」列写 " +
                      "`operation in (drag)` 这种形式。**只填当前选项那一行需要的参数**——" +
                      "别的选项的参数留着不会生效（运行按默认值，`check` 给 warning）。");
        md.AppendLine();

        // 索引
        foreach (var group in units.GroupBy(u => u.Spec.Category))
        {
            md.AppendLine($"## {group.Key}");
            md.AppendLine();
            foreach (var unit in group)
                md.AppendLine($"- `{unit.Spec.Key}` — {unit.Spec.Name}");
            md.AppendLine();
        }

        md.AppendLine("---");
        md.AppendLine();

        foreach (var unit in units)
            WriteUnit(md, unit.Spec);

        return md.ToString();
    }

    private static void WriteUnit(StringBuilder md, UnitSpec spec)
    {
        md.AppendLine($"### `{spec.Key}` — {spec.Name}");
        md.AppendLine();

        string flags = $"分类：{spec.Category} · 种类：{(spec.Kind == UnitKind.pure ? "pure（只算值）" : "action（普通步骤）")}";
        if (spec.Body == BodyKind.body) flags += " · 子步骤：`body`";
        else if (spec.Body == BodyKind.thenElse) flags += " · 子步骤：`then` / `else`";
        if (spec.DynamicInputs) flags += " · 允许声明之外的参数（按变量名传值）";
        md.AppendLine(flags);
        md.AppendLine();

        if (!string.IsNullOrWhiteSpace(spec.Description))
        {
            md.AppendLine(spec.Description.Trim());
            md.AppendLine();
        }

        WriteOptionGroups(md, spec);

        if (spec.Inputs.Count > 0)
        {
            md.AppendLine("| 参数 | 名称 | 类型 | 必填 | 默认 | 可见条件 | 说明 |");
            md.AppendLine("|---|---|---|---|---|---|---|");
            foreach (var input in spec.Inputs)
            {
                md.AppendLine("| " + string.Join(" | ", new[]
                {
                    $"`{input.Key}`",
                    Cell(input.Label),
                    MachineName(input.Type),
                    input.Required ? "是" : "",
                    input.Default == null ? "" : $"`{Cell(input.Default.AsText())}`",
                    VisibilityCell(input, spec),
                    Cell(Describe(input)),
                }) + " |");
            }
            md.AppendLine();
        }

        if (spec.Outputs.Count > 0)
        {
            md.AppendLine("输出（用步骤的 `out` 映射到变量）：");
            md.AppendLine();
            md.AppendLine("| 键 | 名称 | 类型 | 建议变量 | 说明 |");
            md.AppendLine("|---|---|---|---|---|");
            foreach (var output in spec.Outputs)
            {
                md.AppendLine("| " + string.Join(" | ", new[]
                {
                    $"`{output.Key}`",
                    Cell(output.Label),
                    MachineName(output.Type),
                    $"`{OutputNaming.Suggest(spec.Key, output)}`",
                    Cell(output.Description ?? ""),
                }) + " |");
            }
            md.AppendLine();
        }
    }

    /// <summary>
    /// 「哪个选项要哪些参数」——<see cref="InputSpec.OptionParams"/> 驱动的可见性在参数表里只有
    /// 「可见条件」一列，反过来（选了这个选项要填哪几行）看不出来。agent 会在「单击」里写
    /// <c>dx</c>、在「去空白」里写 <c>separator</c>，而运行时会直接忽略这些值。
    /// </summary>
    private static void WriteOptionGroups(StringBuilder md, UnitSpec spec)
    {
        InputSpec? driver = OptionDriver(spec);
        if (driver?.OptionParams == null) return;

        md.AppendLine($"选项「`{driver.Key}`」（{driver.Label}）决定这些参数是否生效；" +
                      "**不在表里的参数在任何选项下都可以填**（填了也不一定被用到）：");
        md.AppendLine();
        md.AppendLine("| 选项 | 生效参数 |");
        md.AppendLine("|---|---|");
        foreach (var pair in driver.OptionParams)
        {
            string option = $"`{pair.Key}`（{OptionLabels.For(driver, pair.Key)}）";
            string inputs = pair.Value.Count == 0
                ? "（无）"
                : string.Join(" / ", pair.Value.Select(key => $"`{key}`"));
            md.AppendLine($"| {option} | {inputs} |");
        }
        md.AppendLine();
    }

    /// <summary>
    /// 参数表的「可见条件」：自己的 <see cref="InputSpec.VisibleWhen"/> 原样写；
    /// 由选项参数管的写成 <c>operation in (drag)</c> 这种能直接对照选项表的形式。
    /// </summary>
    private static string VisibilityCell(InputSpec input, UnitSpec spec)
    {
        if (!string.IsNullOrWhiteSpace(input.VisibleWhen))
            return $"`{Cell(input.VisibleWhen)}`";

        IReadOnlyList<string> options = EnabledOptions(input, spec);
        if (options.Count == 0) return "";

        return $"`{OptionDriver(spec)!.Key} in ({string.Join(", ", options)})`";
    }

    /// <summary>驱动键 = 声明了 <see cref="InputSpec.OptionParams"/> 的那个枚举参数（每个动作单元最多一个）。</summary>
    internal static InputSpec? OptionDriver(UnitSpec spec) =>
        spec.Inputs.FirstOrDefault(input => input.OptionParams is { Count: > 0 });

    /// <summary>
    /// 这个参数由驱动键的哪些选项值启用（空 = 不受选项参数管，任何选项下都可见）。
    /// <c>units.md</c>、<c>ltools_units_get</c> 与校验器消息共用这一条，别再各算一遍。
    /// </summary>
    internal static IReadOnlyList<string> EnabledOptions(InputSpec input, UnitSpec spec)
    {
        InputSpec? driver = OptionDriver(spec);
        if (driver?.OptionParams == null) return Array.Empty<string>();

        return driver.OptionParams
            .Where(pair => pair.Value.Any(key =>
                string.Equals(key, input.Key, StringComparison.OrdinalIgnoreCase)))
            .Select(pair => pair.Key)
            .ToList();
    }

    private static string Describe(InputSpec input)
    {
        string hint = InputHint.Of(input);
        if (input.Options is { Count: > 0 })
        {
            string options = string.Join(" / ", input.Options.Select(o =>
                $"{o}（{OptionLabels.For(input, o)}）"));
            hint = hint.Length == 0 ? $"可选：{options}" : $"{hint}；可选：{options}";
        }

        return hint;
    }

    /// <summary>
    /// 给 agent 看的类型名（`text` / `number` / `bool` / …），写进 `units.md` 的参数表。
    /// 界面上那一套中文名在 <see cref="ValueKindText"/>，两者是给不同读者看的，别合并。
    /// </summary>
    internal static string MachineName(ValueKind? kind) => kind switch
    {
        ValueKind.text => "text",
        ValueKind.number => "number",
        ValueKind.@bool => "bool",
        ValueKind.list => "list",
        ValueKind.@object => "object",
        _ => "any",
    };

    private static string Cell(string? text) =>
        (text ?? "").Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ").Trim();

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    // ============ 手写部分 ============

    private const string FormatText = """
# LTools 动作格式

> 本文件随 LTools 分发，**每次启动按程序内置内容重写**：手改会在下次启动被覆盖。
> 规则要改请改 LTools 源码（`Core/Ai/KnowledgePack.cs` 的 `FormatText`）。

你是 LTools 动作编写助手。**动作只能通过暂存区工具产出草稿，永远不要试图改正式动作**——
正式动作没有写工具，这是结构上的限制，不是靠你自觉。
全局子动作（函数）另有 `ltools_subactions_*` 写入工具，同样要写入开关 + 审批（见 §7）。

## 1. 一个动作长什么样

```json
{
  "name": "动作名称",
  "icon": "",
  "description": "一句话说明",
  "variables": [
    { "key": "text", "type": "text", "default": "", "label": "可选显示名" }
  ],
  "steps": [
    { "unit": "ui.toast", "in": { "text": "你好 ${text}" } }
  ]
}
```

- `variables` 声明变量（`type` 是 `text` / `number` / `bool` / `list` / `object`）；运行时也能由步骤的输出创建新变量，但写进变量表更清楚。
- 变量可以写 `"direction": "input"`：这个动作就**带参数**——用户从面板 / 快捷键 / 悬浮运行前会被问一次
  （填过的值会记住），值以初始变量注入本次运行；不写就是 `local`（不问，直接用 `default`）。
  `output` 只在子动作里有意义（见 §7）。
- `steps` 是普通数组。控制流不是节点图：`flow.if` / `flow.repeat` / `flow.forEach` / `flow.while` 就是普通步骤，分支体放在 `then` / `else` / `body` 里。
- 步骤字段：`unit`（动作单元键）、`in`（参数）、`out`（输出键 → 变量名）、`body` / `then` / `else`、`note`、`disabled`、`onFail`（`stop` / `continue`）、`delayMs`（这一步跑完后等多少毫秒）、
  `retry`（失败后最多再试几次，默认 0）+ `retryDelayMs`（两次尝试之间等多少毫秒，默认 500）。
  循环步骤（`flow.repeat` / `flow.forEach` / `flow.while`）另有一个参数 `intervalMs`（每轮间隔：两轮之间等多少毫秒，
  `0` = 不等；最后一轮跑完、或本轮「跳出循环」之后都不再等）——**要让循环慢下来用它，别指望 `delayMs`。**
  「窗口 / 文字还没出来」这类问题优先用它，别手搭「循环 + 延迟 + 计数」；找图 / 找文字 / 等窗口本身就有
  `timeoutMs`（`-1` = 一直等到找到）与「直到找到」，其它条件用 `flow.repeat` + `flow.delay` + `flow.if` + `flow.break` 轮询。
- 步骤执行前，`out` 映射到的变量会先被清成**该输出类型的零值**（`bool` → false、`number` → 0、
  `list` → 空、`object` → 空、`text` → 空）。所以「这次 operation 没写」的输出读到的是空值，
  不是上一步留下的旧值；参数在清空之前求值，`${同一个变量}` 当输入照常能读到旧值。

## 2. 参数两态

`in` 里的每个值只有两种写法：

```json
{ "text": "字面量，支持 ${变量}" }
{ "text": { "var": "变量名" } }
```

- 字面量：字符串 / 数字 / 布尔 / 数组 / 对象。**文本里的 `${变量}` 会在运行时求值**（`$$` 转义成 `$`）。
  **整串只有一个 `${名字}` 时等同于 `{"var": "名字"}`**：拿到的是变量本身，列表 / 对象不会被压成文本；只有夹在文本里（`"共 ${count} 项"`）才是拼接。
- `{"var": "名字"}`：与整串 `${名字}` 等价（写哪个都行），路径可写 `a.b[0]`。
- **要先取一个值再当参数，就把它写成单独一步**：`{"unit": "screen.findText", "in": {...}, "out": {"x": "foundX"}}`，
  下一步用 `{"var": "foundX"}` 引用。参数里**不能**内联动作单元。
- 例外：`Raw: true` 的代码参数（`script.ahk` 的 `code`）原样传入，里面的 `${…}` 不要求值。

### 2.1 参数类型与隐式转换

`units.md` 参数表里的「类型」是**目标类型**，不是你写进去的值必须长成那样：引擎在绑定参数时按目标类型转换一次，
转不了才报「参数「X」类型不对」。所以**别为了凑类型多写一步转换**：

- **文本 → 数字**：纯数字文本可以直接喂数字参数（正则提取出的 `2.7` 给 `data.calc` 的 `a` 就行）。
  解析是严格的：只认不变文化的 `double.TryParse`（`NumberStyles.Float`），`12元` / `1,234` / `￥12` 会失败；
  先让正则只取数字部分（`\d+(\.\d+)?`）通常最省事。
- **文本 → 布尔**：`true/false`、`1/0`、`yes/no`、`on/off`（忽略大小写）。
- **文本 → 列表**：只在**步骤参数绑定**时发生，按换行或逗号拆、以 `[` 开头按 JSON 数组解析（`ListText`）；
  变量默认值的解析走同一套，但别把它当成「运行时会随时转换」。
- **列表 / 对象 → 文本**：`${列表}` 当文本用得到 `[a, b]`，对象是 `{k=v}` 或它的 `text` 成员——**都不是 JSON**。
  结构化互转就两个单元：`data.json`（JSON 文本 → 值，`text` + 可选 `path`）、
  `data.jsonEncode`（值 → JSON 文本，`value` + `indented`，结果在 `text`）。别为这个去写脚本。
- **整串 `${名}` / `{"var":"名"}` 保留原类型**：列表、对象不会被压成文本；夹在文本里（`"共 ${n} 项"`）才是拼接。

完整的转换表（行 = 你手上的值，列 = 那个参数声明的类型；「不转」= 这一步会报类型错）：

| 手上的值 ＼ 参数要 | text | number | bool | list | object |
|---|---|---|---|---|---|
| text | 原样 | 纯数字才成；`12元` / `1,234` / `￥12` 失败 | true/false、1/0、yes/no/y/n/on/off；空文本 = false | 按行 / 逗号拆；`[…]` = JSON 数组 | 不转（要 JSON 先用 `data.json`） |
| number | `2.7`（最多 12 位小数） | 原样 | 非 0 = true | 不转 | 不转 |
| bool | `true` / `false` | 1 / 0 | 原样 | 不转 | 不转 |
| list | `[a, b]`（**不是 JSON**，要 JSON 用 `data.jsonEncode`） | 不转（求和 / 平均用 `data.list` 的 `sum` / `avg`） | 不转 | 原样 | 不转 |
| object | 有 `text` 成员就用它，否则 `{k=v}`（要 JSON 用 `data.jsonEncode`） | 有 `number` 成员就用它 | 有 `found` / `flag` 成员就用它 | 不转 | 原样 |

反查「谁会产这个类型 / 谁能吃这个类型」用索引，别逐个 `units_get`：
`ltools_units_list(produces:"number")`、`ltools_units_list(consumes:"text")`（多值逗号，命中任一）。

三条边界先想清楚，能省掉一轮试探：

- **列表不能直接喂数字参数**（`data.calc` 的 `a` 收到列表会报「值不是数字（实际是 list）」）。
  一列数字求和 / 平均**一步就有**：`data.list(operation: "sum" / "avg")`（空列表 = 0，有非数字项整步失败）；
  别的逐项算法才用 `flow.forEach` + `data.calc` 把结果写回同一个变量，
  **别用 `flow.set` 的 `append` 当累加器**，它是文本拼接。
- **累加变量要先有值**（`flow.set` 写 0，或写进 `variables` 的默认值），否则 `${sum}` 报「未定义变量」。
- **没有通用的「类型转换」动作单元**：转换就发生在上表这些边界（绑定参数 / 变量初始化），
  结构化互转用 `data.json` / `data.jsonEncode`；
  要清洗货币符号 / 千分位，用 `script.csharp`（`vars` 直接读写变量、类型保真）。

## 3. 工作流（工具名见 MCP）

0. `ltools_health`：写**坐标类**动作（鼠标操作 / 屏幕区域 / 截图 / 图片点击）之前先看 `environment`——
   每块屏幕的物理矩形与工作区、DPI 缩放、虚拟桌面、光标位置、常用目录、默认 OCR 引擎。
   坐标一律**物理像素**（与截图 / 找图 / 鼠标注入同一套），DIP 用 `scale` 换算；多屏时 `left` / `top` 可能是负数。
   还看不清屏幕就 `ltools_screenshot`（见 §5）：整屏 / 前台窗口 / 固定区域，图片会直接回到你的上下文里。
   要知道「那个按钮叫什么 / 在哪儿」就 `ltools_uia_tree`：控件树给 name / 控件类型 / automationId / 屏幕矩形，
   把 `name` 填进「文字点击」的文本，或把 `bounds` 中心当「鼠标操作」的坐标——**别靠猜**。
   要写脚本（§5.1）先看 `environment.runtimes`：PATH 上有没有 `python` / `uv` / `node` / `pwsh` / `git` / `ffmpeg`
   （只报路径，不启动进程）——**别假设装了哪个**，没有就换一条能走的路。
1. `ltools_units_list` / `ltools_units_get`：先确认能力存在，别臆造动作单元键。
   列表每行的 `in` / `out` 是这个单元的输入 / 输出**类型**（去重后就是个数），所以先按类型把候选缩到两三个：
   「谁产数字」`produces:"number"`、「谁能吃文本」`consumes:"text"`；**不要拉全量 91 条再读**。
   `units_get` 里 `optionParams` / `enabledWhen` 说明「哪个选项要哪些参数」（`units.md` 里有同样的选项表），
   **按当前选项只填需要的参数**，别把别的操作的参数堆进去（运行会忽略，`check` 会给 warning）。
2. `ltools_staging_create(title, description?, copyFromActionId?)`：新草稿。改用户已有动作时传 `copyFromActionId`（只读复制到草稿）。
3. `ltools_staging_open(draftId)`：读 `program` + `files` + `revision` + 绝对目录。
4. 写草稿的两条路，选一条即可：
   - `ltools_staging_write(draftId, program, expectedRevision)`：整份写入；
   - 或直接编辑 `<dir>/program.json` 与 `<dir>/files/…`（agent 自己的 fs 工具）。
   哪条都行：`revision` 从文件内容重算，写之前拿最新 revision 再改。
   **草稿目录就是工作区**：动作单元拼不出来的那一段就写成脚本放进 `files/`，在 `<dir>` 里先跑通，
   再用「运行命令」复现同一条命令（见 §5.1）。
5. `ltools_staging_check(draftId)`：改到 `ok: true`（`issues` 里的 `error` 必须清零，`warning` 可以留）。
6. `ltools_staging_save(draftId, expectedRevision, summary?)`：冻结为已保存版本。
7. `ltools_staging_run(draftId, startPath?, dryRun?)`：先 `dryRun: true` 干跑——只解析参数 + 跑取值动作单元
   （找图 / 识字 / 读文件 / 截图），**会动键鼠或弹窗口的步骤跳过**（轨迹里 `status = skipped`）；
   确认参数与分支对了再去掉 `dryRun` 真跑一遍（真的动键鼠）。两种都用 `ltools_run_output` 读轨迹：
   `inputs` 是**变量展开后**的参数，`status = skipped` 的步骤输出是空的，依赖它们的步骤可能报错，那是预期。
8. 交给用户采纳：在**超级面板左栏的暂存区**右键草稿卡片选「采纳为新动作」/「覆盖原动作」
   （`ltools_staging_promote` 需要人工确认 / full 模式）。**暂存区不在设置页**——
   设置页「AI 接入」只放连接与审计，「动作管理」顶部的「暂存区（N）」只是个跳转按钮。
9. 要写**全局子动作**（可复用的函数）：`ltools_subactions_check` → `ltools_subactions_write`，见 §7。

## 4. 校验器会拦什么

`error`（必须清零才能保存草稿）：

- 未知动作单元 / 未知参数
- 必填缺失（只对可见参数）
- **字面量**类型不符（写死的字符串 / 数字 / 布尔）；枚举值不在 `options` 里
  - `${变量}` / `{"var":…}` **不**在这里查类型：运行时按参数声明类型转换（见 §2.1），
    「文本数字喂数字参数」是合法写法，不用先转一次
- **枚举 / 多选参数写了变量**：这两类只能填确定的值（要按条件选不同值，用 `flow.if` 分支写两套步骤）
- `${变量}` 引用了未声明的变量
- **`out` 的键不是该动作单元声明的输出键**（拼错时运行不会写任何东西，变量一直停在默认值）
- 条件运算符 / 正则无效；子动作 / 宏不存在；参数里内联了动作单元；引用了不存在的草稿图片

`warning`（不拦，但值得改）：

- 当前选项不支持的参数：例如「单击」里写了 `dx` / `dy`（那是「拖动」才用的）——
  运行时**根本不读它**，按默认值处理
- 列表 / 对象输出写进声明成 `number` / `bool` 的变量

位置用 `第 3 行 › 满足时 › 第 1 行`，与运行失败提示一致。

子动作另有三条：`flow.return` 只能出现在子动作里（动作 / 草稿里是 error）、
输出变量没有任何步骤赋值（warning）、子动作调用成环（error）。

## 5. 文件（图片 / 脚本 / 数据）

草稿 `files/` 接受**图片**（`.png .jpg .jpeg .bmp .gif .webp`）、**脚本**（`.py .js .mjs .cjs .ps1 .sh .bat .cmd .ahk .vbs .lua .rb .pl`）
与**文本 / 数据**（`.json .csv .tsv .txt .md .xml .yaml .yml .ini .toml .sql .html .htm .css .log`）；
单个 ≤ 4 MB、整个 `files/` ≤ 32 MB，其它类型（安装包 / dll / 模型）直接拒绝。
采纳时整个 `files/` 会复制进 `actions/<动作id>/files/`，脚本 / 图片的引用原样保留；`ltools_staging_run` /
面板试运行 / 编辑器测试都把 `files/` 当作运行期资源根，所以**不用写绝对路径**（`files/x.png` 与裸 `x.png` 都先在那里找）。

要**产出**模板图就用 `ltools_screenshot`，别自己画：传 `draftId` 时它写进草稿 `files/`（返回 `files/shot-….png`），
`source` = `screen`（整块虚拟桌面）/ `foreground`（前台窗口）/ `region`（固定区域，要 `x,y,w,h`）。
图片本身会连同「截取矩形 + 缩略比」一起回到你的上下文里：照着图里要点的东西框一块 `region` 再截一次，
就是「找图 / 图片点击」能用的模板图。坐标换算：屏幕物理像素 = 图片像素 ÷ `thumbnail.scale` + `bounds.left` / `bounds.top`。
不传 `draftId` 时写进 `resources/images/`，返回值是文件名，正式动作的 `image` 也能直接用。

### 5.1 把草稿目录当工作区（写脚本的流程）

动作单元搞不定的算法（表格、PDF、特殊格式、批量重命名…）就直接写脚本，**目录就是你平时开发的那个目录**：

1. 脚本放进 `files/`：`files/extract.py`。`<dir>` 是 `ltools_staging_open` 给的绝对目录。
2. 在 `<dir>` 里用你的 shell 跑通：`cd <dir> && python files/extract.py <参数>`。报错就改，改到输出正确。
3. 动作里用「运行命令」复现同一条命令，**工作目录写 `files`**，命令写 `python extract.py <参数>`；
   要在子目录里跑就写 `files/子目录`。这个相对路径在草稿与采纳后的 `actions/<id>/files/` 里是同一个位置。
4. 依赖不要装进 `files/`（会被复制 / 备份 / 导出）：用 `uv run --with openpyxl files/extract.py`，
   或在脚本头写 PEP 723 的 `# /// script` 依赖块；需要长期共用的大环境放 `<数据根>/state/` 下。
5. 「运行命令」勾上「捕获输出」，读 `stdout` / `stderr` / `exit` / `ok`；非 0 退出**不算这一步失败**，
   要按失败处理就加一步「如果 `ok` 为假」分支，把 `stderr` 弹给用户或写进日志。
6. 收尾删除调试产生的临时文件：`files/` 里只留动作真正要用的东西。

编码：捕获输出按「UTF-8 → 系统 OEM」自动解码，python / node 输出中文不用自己转码；
老的中文命令行程序（GBK）也不会乱码。中文 / 空格路径不需要自己加引号以外的处理（命令仍然是 shell 字符串，
路径含空格时照常写引号）。

## 6. 纪律

- **能力不够时先写脚本**（§5.1），真做不了才说不支持；永远不要臆造动作单元键，也不要写配置文件或 `actions/` 目录
  （正式动作只经用户采纳写入）。脚本是最后一块拼图，不是第一选择：能用动作单元顺起来的流程就别写脚本
  （面板里看得懂、能单独重试、拖位置）。
- 不要为了一个功能另造一套循环 / 条件 / 取值——先看 `units.md` 里现成的动作单元。
- 动作执行在后台线程；会动键鼠的步骤（点击、输入、窗口操作）要留出等待（`flow.delay` 或动作单元自带的超时 / 等待）。
- 点不动就是没找对：先用 `ltools_uia_tree` 看控件树（名字 / 类型 / 矩形），再用 `ltools_screenshot` 看形状，
  **别靠猜坐标**加偏移硬凑。
- 用户动作只能读（`ltools_actions_get`）；要改就先 `staging_create(copyFromActionId:...)`。

## 7. 子动作（函数）

全局子动作存在 `<数据根>/subactions/<id>.json`，**一个文件一个子动作、文件名就是 id**
（26 位小写 ULID，见 `Core/Ids.cs`）。它与动作同构，只多一个「方向」：

```json
{
  "id": "01j2k4m6p8q0r2s4t6v8w0x2y4",
  "name": "打招呼",
  "variables": [
    { "key": "who",  "type": "text", "default": "世界", "direction": "input" },
    { "key": "text", "type": "text", "default": "",     "direction": "output" }
  ],
  "steps": [
    { "unit": "flow.set", "in": { "name": "text", "value": "你好 ${who}" } }
  ]
}
```

- `direction`：`input`（调用方按名字传值）/ `local`（内部变量）/ `output`（按 `out` 映射写回调用方）。
- 调用方用 `sub.run`：`{"unit":"sub.run","in":{"subAction":"01j2k4m6p8q0r2s4t6v8w0x2y4","who":"LTools"},"out":{"text":"greeting"}}`
  ——**参数名就是输入变量名**，写之前先 `ltools_subactions_get(id)` 看它的签名。
- `flow.return` 结束当前子动作（已赋值的输出照常带回），**只能用在子动作里**；
  `break` / `continue` 不会穿透到调用方的循环。
- 写入：`ltools_subactions_check(program)` 先校验，再 `ltools_subactions_write(program, expectedRevision?)`
  （需要写入开关 + 审批）。`revision` 是文件内容 sha256：覆盖已有子动作时先 `ltools_subactions_get` 拿它，
  再传给 `expectedRevision`；对不上会返回 `version_conflict`，重读后再改。
- 删除：`ltools_subactions_delete(id)`，会先列出调用它的动作位置。
""";

    private const string ExamplesText = """
# 完整示例

> 本文件随 LTools 分发，**每次启动按程序内置内容重写**：手改会在下次启动被覆盖。

下面三个例子都可以直接作为草稿的 `program.json`（省略了 `id` 字段；草稿由 LTools 自己管 id）。

## 1. 打开记事本写一句话

```json
{
  "name": "打开记事本写一句话",
  "description": "启动记事本，等窗口出来，输入一行文字并回车",
  "variables": [],
  "steps": [
    { "unit": "app.launch", "in": { "target": "notepad.exe" } },
    { "unit": "flow.delay", "in": { "ms": 800 } },
    { "unit": "text.send", "in": { "text": "Hello from LTools", "appendEnter": true } }
  ]
}
```

## 2. 取前台窗口截图并识别文字

```json
{
  "name": "识别前台窗口文字",
  "description": "截前台窗口，识别其中的文字并提示",
  "variables": [
    { "key": "shot", "type": "text", "default": "" },
    { "key": "words", "type": "text", "default": "" }
  ],
  "steps": [
    { "unit": "screen.capture", "in": { "mode": "foreground" }, "out": { "file": "shot" } },
    { "unit": "screen.ocr", "in": { "image": { "var": "shot" }, "engine": "v6small" }, "out": { "text": "words" } },
    { "unit": "ui.toast", "in": { "title": "识别结果", "text": "${words}", "durationMs": 6000 } }
  ]
}
```

截图和识字是两步：`screen.capture` 产出 png 文件路径，`screen.ocr` 只读图片，自己不截屏。

## 3. 遍历列表并逐个提示

```json
{
  "name": "逐个提示列表项",
  "description": "把一个列表里的每一项弹一条提示",
  "variables": [
    { "key": "names", "type": "list", "default": ["小甲", "小乙", "小丙"] }
  ],
  "steps": [
    {
      "unit": "flow.forEach",
      "in": { "items": { "var": "names" } },
      "out": { "item": "name" },
      "body": [
        { "unit": "ui.toast", "in": { "text": "${name}", "durationMs": 1500, "key": "loop" } }
      ]
    }
  ]
}
```

`key` 相同会在原位更新（带 ×N），循环里不会刷屏。

## 4. 百分比相加并写回剪贴板

从剪贴板读一段文本，把里面的百分比数字（`2.7%` / `-3.6%`）相加，结果写回剪贴板。
`data.calc` 的 `a` / `b` 声明是数字，**正则提取出的文本直接喂进去就行**——引擎会按目标类型把 `2.7`
解析成 2.7（见 `format.md` §2.1），不用先写一步转换。`group: 1` 用来从 `2.7%` 里只取数字部分。

```json
{
  "name": "百分比相加并写回剪贴板",
  "description": "读取剪贴板文本，把其中的百分比数字相加，结果写回剪贴板",
  "variables": [
    { "key": "sum", "type": "number", "default": 0 },
    { "key": "raw", "type": "text", "default": "" },
    { "key": "nums", "type": "list", "default": [] },
    { "key": "n", "type": "text", "default": "" },
    { "key": "rounded", "type": "text", "default": "" }
  ],
  "steps": [
    { "unit": "text.clipboard", "in": { "operation": "read" }, "out": { "text": "raw" } },
    { "unit": "text.regex",
      "in": { "text": { "var": "raw" }, "pattern": "(-?\\d+(?:\\.\\d+)?)\\s*%", "group": 1 },
      "out": { "list": "nums" } },
    {
      "unit": "flow.forEach",
      "in": { "items": { "var": "nums" } },
      "out": { "item": "n" },
      "body": [
        { "unit": "data.calc",
          "in": { "operation": "add", "a": { "var": "sum" }, "b": { "var": "n" } },
          "out": { "number": "sum" } }
      ]
    },
    { "unit": "data.number",
      "in": { "value": { "var": "sum" }, "operation": "round", "digits": 1 },
      "out": { "text": "rounded" } },
    { "unit": "text.clipboard", "in": { "operation": "write", "text": "百分比合计：${rounded}%" } }
  ]
}
```

`sum` 先由 `variables` 的默认值 0 初始化；循环里 `data.calc` 把结果写回**同一个**变量实现累加
（`flow.set` 的 `append` 是文本拼接，不能当累加器）。没有百分比时 `nums` 为空列表，循环不执行，结果是 `0%`。
纯求和不需要循环：`data.list(sum)` 一步就够（见本文 §7），这个例子保留是为了演示「循环里累加」。

## 5. 安装 LTools 最新版（纯动作单元，不用脚本）

从 GitHub Release 取最新 tag、下载 zip、解压到指定目录——三段现成单元就够。

```json
{
  "name": "安装 LTools 最新版",
  "description": "取最新 release、下载 zip、解压到目标目录（覆盖同名文件）",
  "variables": [
    { "key": "repo",   "type": "text", "default": "owner/LTools", "direction": "input" },
    { "key": "target", "type": "text", "default": "", "direction": "input" },
    { "key": "tag",    "type": "text", "default": "" },
    { "key": "zip",    "type": "text", "default": "" }
  ],
  "steps": [
    {
      "unit": "web.request",
      "in": {
        "url": "https://api.github.com/repos/${repo}/releases/latest",
        "headers": "Accept: application/vnd.github+json"
      },
      "out": { "json": "release" }
    },
    {
      "unit": "web.download",
      "in": {
        "url": "https://github.com/${repo}/releases/download/${release.tag_name}/LTools-${release.tag_name}-win-x64.zip",
        "savePath": { "var": "target" }
      },
      "out": { "file": "zip" }
    },
    {
      "unit": "file.zip",
      "in": { "operation": "unzip", "path": { "var": "zip" }, "target": { "var": "target" }, "overwrite": true }
    }
  ]
}
```

`web.request` 能解析 JSON 时直接给 `json`（对象），`release.tag_name` 就是 tag；`target` 是目录，`web.download` 的
`savePath` 收目录。要「先关掉旧版再解压」，在解压前加一步 `app.process(operation: "kill", name: "LTools")`。

## 6. 用脚本处理动作单元做不了的格式（脚本 + 运行命令）

「把 Excel 里金额列 3 < 金额 < 6 的行另存一张表」——`files/extract.py`（openpyxl）是脚本，
动作只负责选文件、跑脚本、看结果。**开发时在草稿目录里 `cd <dir> && uv run --with openpyxl files/extract.py …`
先跑通；写进「运行命令」时把「工作目录」设成 `files`，命令里的 `files/` 就去掉**（§5.1）。

```json
{
  "name": "提取表格里的金额",
  "description": "选中一个 xlsx，把金额列在 3 与 6 之间的行另存为 *_out.xlsx",
  "variables": [
    { "key": "input",  "type": "text", "default": "" },
    { "key": "picked", "type": "bool", "default": false },
    { "key": "stdout", "type": "text", "default": "" },
    { "key": "stderr", "type": "text", "default": "" },
    { "key": "ok",     "type": "bool", "default": false }
  ],
  "steps": [
    {
      "unit": "file.select",
      "in": { "kind": "file", "filter": "Excel|*.xlsx", "title": "选要处理的表格" },
      "out": { "path": "input", "found": "picked" }
    },
    {
      "unit": "flow.if",
      "in": { "left": { "var": "picked" }, "op": "isFalse" },
      "then": [ { "unit": "flow.stop", "in": { "reason": "没有选文件" } } ]
    },
    {
      "unit": "app.runCommand",
      "in": {
        "command": "uv run --with openpyxl extract.py \"${input}\"",
        "workdir": "files",
        "capture": true
      },
      "out": { "stdout": "stdout", "stderr": "stderr", "ok": "ok" }
    },
    {
      "unit": "flow.if",
      "in": { "left": { "var": "ok" }, "op": "isFalse" },
      "then": [
        { "unit": "ui.toast", "in": { "title": "脚本失败", "text": "${stderr}", "durationMs": 12000 } }
      ]
    },
    { "unit": "ui.toast", "in": { "text": "完成：${stdout}", "durationMs": 6000 } }
  ]
}
```

要点：`workdir: "files"` 在草稿与采纳后是同一个目录；`capture: true` 才有 `stdout` / `stderr` / `ok`；
非 0 退出**不算这一步失败**，所以用「如果 ok 为假」把 stderr 给用户看。

## 7. 常用链路（照抄，不用先想类型）

一行一条：左是「想做的事」，右是拼法。类型转换不用插步骤（见 `format.md` §2.1）；
拿不准谁能吃 / 谁能产某个类型，用 `ltools_units_list(produces:"list")` / `(consumes:"number")` 反查。

| 想做的事 | 步骤链 | 要点 |
|---|---|---|
| 剪贴板里一列数字求和 | `text.clipboard(read)` → `text.regex(group: 1)` → `data.list(sum)` → `text.clipboard(write)` | `sum` 的 `text` 输出就是格式化好的数字；正则抓到的是文本，直接当列表用 |
| 一列数字求平均 | 同上，把 `sum` 换成 `avg` | 空列表两者都是 0，不报错；要不要当失败按 `count` 判 |
| 网页正文 → 一段文字 | `web.request(text)` → `web.html(html: ${response}, xpath: "//p")` → `ui.toast` | `xpath` 必填；`text` 输出就是拼好的正文，`list` 是每一条 |
| 接口 JSON → 取字段 | `web.request` 的 `json` 输出（object）→ `${data.user.name}` | 已经是对象，**不用**再 `data.json`；返回是纯文本时才 `data.json(text)` |
| 列表 / 对象 → JSON 文本 | `data.jsonEncode(value)` | 结果在 `text`；`indented: true` 给人看，默认紧凑一行 |
| 目录里的文件 → 逐个处理 | `file.list(path)` → `flow.forEach` → `file.read` / `path.parts` | `list` 是完整路径，`names` 只要文件名 |
| 选中的文件 → 打开第一个 | `file.selection` → `file.openFile(path: ${选中的.first})` | 没选中只是 `found = false`，不报错 |
| 等窗口 / 等文字出来 | `window.wait(title)` → `flow.if`；或直接 `screen.findText(timeoutMs: -1)` | 等待类超时是 `found = false`，要不要算失败由「如果」判 |
| 数字 → 展示文本 | `data.number(operation: "round" / "thousands" / "percent", digits)` | 数字拼进文本本来就自动成形，只有要固定小数位 / 千分位 / 进制才用它 |
| 列表去重 / 排序 / 聚合 | `data.list(operation: "unique" / "sort" / "sum" / "avg")` | 聚合结果在 `number`（格式化文本在 `text`），其余操作给 `list` |
""";
}
