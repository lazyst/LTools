using System.Globalization;
using System.Text.Json;
using LTools.Core.Actions;

namespace LTools.Features.Units.Data;

/// <summary>列表处理：取项 / 拼接 / 拆分 / 查找 / 排序 / 增删。</summary>
public sealed class ListUnit : IStepUnit
{
    private static OperationSpec Op(string key, string label, string[] inputs, string[] outputs,
        string description) => new(
        key, label, inputs, outputs, UnitKind.pure, RequiresHuman: false,
        new[] { ActionErrorKind.precondition, ActionErrorKind.unknown },
        Probeable: true, new[] { label }, description);

    private static readonly string[] Found = { "found" };
    private static readonly string[] ListAndCount = { "list", "number", "found" };

    public UnitSpec Spec { get; } = new()
    {
        Key = "data.list",
        Name = "列表操作",
        Category = "文本与数据",
        Icon = "list",
        Description = "取项、拼接、拆分、查找、排序、去重、反转、追加、删除、求和 / 平均、分组、分块",
        Kind = UnitKind.pure,
        DefaultOperation = "count",
        Operations = new[]
        {
            Op("count", "计数", new[] { "list" }, ListAndCount, "返回列表项数"),
            Op("sum", "求和", new[] { "list" }, new[] { "number", "text", "list", "found" }, "对数字项求和"),
            Op("avg", "平均值", new[] { "list" }, new[] { "number", "text", "list", "found" }, "求数字项平均值"),
            Op("get", "取项", new[] { "list", "index" }, new[] { "text", "list", "found" }, "按下标取一项"),
            Op("join", "拼接", new[] { "list", "separator" }, new[] { "text", "found" }, "按分隔符拼接为文本"),
            Op("split", "拆分", new[] { "value", "separator", "list" }, ListAndCount, "按分隔符拆成列表"),
            Op("indexOf", "查找下标", new[] { "list", "value" }, new[] { "number", "found" }, "找某项下标，-1 = 没找到"),
            Op("contains", "包含", new[] { "list", "value" }, Found, "判断列表是否含某项"),
            Op("sort", "排序", new[] { "list" }, ListAndCount, "按文本排序"),
            Op("unique", "去重", new[] { "list" }, ListAndCount, "去重并保留首次出现顺序"),
            Op("reverse", "反转", new[] { "list" }, ListAndCount, "反转列表顺序"),
            Op("add", "追加一项", new[] { "list", "value" }, ListAndCount, "在末尾追加一项"),
            Op("removeAt", "删除项", new[] { "list", "index" }, ListAndCount, "按下标删除一项"),
            Op("group", "分组", new[] { "list", "key" }, new[] { "lists", "keys", "number", "found" }, "按成员字段分组"),
            Op("chunk", "分块", new[] { "list", "size" }, new[] { "lists", "number", "found" }, "每 N 项分一组"),
        },
        Inputs = new[]
        {
            new InputSpec("list", "列表", ValueKind.list,
                Description: "要处理的列表；拆分时可留空、改用下面的「值」"),
            new InputSpec("index", "下标", ValueKind.number, InputEditor.number, Default: Value.FromNumber(0),
                Description: "从 0 开始数；取项 / 删除时用"),
            new InputSpec("value", "值", Editor: InputEditor.text,
                Description: "拆分时是要拆的文本；追加 / 查找时是那一项"),
            new InputSpec("separator", "分隔符", ValueKind.text,
                Pickers: PickerKind.variable | PickerKind.separator | PickerKind.clear,
                Default: Value.FromText(","),
                Description: "拆分 / 拼接用的分隔符；换行写 \\n、制表符写 \\t，首尾空格原样保留（例如只填一个空格）"),
            new InputSpec("key", "分组字段", ValueKind.text,
                Description: "分组时按项里的哪个成员分组（项是对象时）；留空 = 按整项文本分组",
                SpecialValues: SpecialValueList.Of(("按整项文本", "", null))),
            new InputSpec("size", "每组项数", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(10),
                Description: "分块时每 N 项一组（默认 10）；最后一块可以不满，必须大于 0"),
        },
        Outputs = new[]
        {
            new OutputSpec("list", "列表", ValueKind.list, "list",
                Description: "操作后的列表：count / sum / avg / get / split / sort / unique / reverse / add / removeAt 都写"),
            new OutputSpec("text", "文本", ValueKind.text, "text",
                Description: "get 取出的那一项、join 拼出的文本、sum / avg 的结果文本；其余操作不写"),
            new OutputSpec("number", "数值", ValueKind.number,
                Description: "项数（count / split / sort / unique / reverse / add / removeAt）、分组数 / 块数（group / chunk）、indexOf 的下标（-1 = 没找到）、sum / avg 的结果；其余操作不写"),
            new OutputSpec("lists", "列表的列表", ValueKind.list, "groups",
                Description: "group / chunk 的结果：每一项是一个列表；其余操作不写"),
            new OutputSpec("keys", "组名", ValueKind.list,
                Description: "group 的组名，与「列表的列表」同序（按首次出现排）；chunk 不写"),
            new OutputSpec("found", "成立", ValueKind.@bool,
                Description: "indexOf / contains 是否命中；其余操作一律写 false"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        ctx.EnterIteration();
        string op = args.Text("operation").Trim().ToLowerInvariant();
        var items = args.Has("list") ? args.List("list").ToList() : new List<Value>();
        int index = (int)Math.Round(args.Number("index"));
        string separator = TextEscapes.Unescape(args.Text("separator"));
        if (separator.Length == 0) separator = ",";
        Value value = args.Has("value") ? args.Get("value") : Value.Empty;

        // found 只对 indexOf / contains 有意义；其余操作先写 false。
        // 引擎会把 out 映射到的变量清零（建议 8），这里再显式写一次，
        // 让轨迹的 Outputs 与嵌套取值也拿到确定的值。
        ctx.SetOutput("found", Value.FromBool(false));

        switch (op)
        {
            case "count":
                ctx.SetOutput("number", Value.FromNumber(items.Count));
                ctx.SetOutput("list", Value.FromList(items));
                return;

            case "sum":
            case "avg":
            {
                double result = Aggregate(items, op, ctx.EnterIteration);

                ctx.SetOutput("number", Value.FromNumber(result));
                ctx.SetOutput("text", Value.FromText(result.ToString("0.############", CultureInfo.InvariantCulture)));
                ctx.SetOutput("list", Value.FromList(items));
                return;
            }

            case "get":
                if (index < 0 || index >= items.Count)
                    throw new ActionException($"列表下标越界：{index}（共 {items.Count} 项）");
                ctx.SetOutput("text", Value.FromText(items[index].AsText()));
                ctx.SetOutput("list", Value.FromList(items));
                return;

            case "join":
                ctx.SetOutput("text", Value.FromText(
                    string.Join(separator, items.Select(v => v.AsText()))));
                return;

            case "split":
            {
                string text = args.Has("value") ? value.AsText() : args.Text("list");
                var split = text.Split(separator, StringSplitOptions.None)
                    .Select(part => Value.FromText(part)).ToList();
                ctx.SetOutput("list", Value.FromList(split));
                ctx.SetOutput("number", Value.FromNumber(split.Count));
                return;
            }

            case "indexof":
            {
                string needle = value.AsText();
                int found = items.FindIndex(v =>
                    string.Equals(v.AsText(), needle, StringComparison.OrdinalIgnoreCase));
                ctx.SetOutput("number", Value.FromNumber(found));
                ctx.SetOutput("found", Value.FromBool(found >= 0));
                return;
            }

            case "contains":
            {
                string needle = value.AsText();
                bool found = items.Any(v =>
                    string.Equals(v.AsText(), needle, StringComparison.OrdinalIgnoreCase));
                ctx.SetOutput("found", Value.FromBool(found));
                return;
            }

            case "sort":
                items.Sort((a, b) => string.Compare(a.AsText(), b.AsText(), StringComparison.OrdinalIgnoreCase));
                ctx.SetOutput("list", Value.FromList(items));
                ctx.SetOutput("number", Value.FromNumber(items.Count));
                return;

            case "unique":
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                items = items.Where(v => seen.Add(v.AsText())).ToList();
                ctx.SetOutput("list", Value.FromList(items));
                ctx.SetOutput("number", Value.FromNumber(items.Count));
                return;
            }

            case "reverse":
                items.Reverse();
                ctx.SetOutput("list", Value.FromList(items));
                ctx.SetOutput("number", Value.FromNumber(items.Count));
                return;

            case "add":
                items.Add(value);
                ctx.SetOutput("list", Value.FromList(items));
                ctx.SetOutput("number", Value.FromNumber(items.Count));
                return;

            case "removeat":
                if (index < 0 || index >= items.Count)
                    throw new ActionException($"列表下标越界：{index}（共 {items.Count} 项）");
                items.RemoveAt(index);
                ctx.SetOutput("list", Value.FromList(items));
                ctx.SetOutput("number", Value.FromNumber(items.Count));
                return;

            case "group":
            {
                string key = args.Text("key").Trim();
                var groups = Group(items, key);
                ctx.SetOutput("keys", Value.FromList(groups.Select(group => Value.FromText(group.Name))));
                ctx.SetOutput("lists", Value.FromList(
                    groups.Select(group => Value.FromList(group.Items))));
                ctx.SetOutput("number", Value.FromNumber(groups.Count));
                return;
            }

            case "chunk":
            {
                int size = (int)Math.Round(args.Number("size"));
                if (size <= 0) throw new ActionException($"「每组项数」必须大于 0（当前 {size}）");

                var chunks = Chunk(items, size);
                ctx.SetOutput("lists", Value.FromList(chunks.Select(chunk => Value.FromList(chunk))));
                ctx.SetOutput("number", Value.FromNumber(chunks.Count));
                return;
            }

            default:
                throw new ActionException($"未知列表操作：{op}");
        }
    }

    /// <summary>
    /// 求和 / 平均（<c>sum</c> / <c>avg</c>）：纯函数，动作单元只负责把结果写进输出。
    /// </summary>
    /// <remarks>
    /// 空列表：两者都是 0，不报错——「没数据」很常见，要不要当失败由调用方按 <c>count</c> 判断。
    /// 有非数字项：**整步失败**并指出第几项（静默跳过会给出一个错的和）。
    /// </remarks>
    internal static double Aggregate(IReadOnlyList<Value> items, string op) =>
        Aggregate(items, op, null);

    internal static double Aggregate(IReadOnlyList<Value> items, string op, Action? tick)
    {
        double total = 0;
        for (int i = 0; i < items.Count; i++)
        {
            tick?.Invoke();
            total += ItemNumber(items[i], i);
        }

        return op == "avg" && items.Count > 0 ? total / items.Count : total;
    }

    /// <summary>
    /// 分组（<c>group</c>）：键 = 项里的成员名，留空 = 整项文本；组名按首次出现排。
    /// 项不是对象 / 没有这个成员时归到组名为空串的那一组（不报错）。
    /// </summary>
    internal static IReadOnlyList<(string Name, List<Value> Items)> Group(
        IReadOnlyList<Value> items, string key)
    {
        var order = new List<string>();
        var groups = new Dictionary<string, List<Value>>(StringComparer.OrdinalIgnoreCase);

        foreach (Value item in items)
        {
            string name = key.Length == 0 ? item.AsText() : GroupKeyOf(item, key);
            if (!groups.TryGetValue(name, out List<Value>? bucket))
            {
                bucket = new List<Value>();
                groups[name] = bucket;
                order.Add(name);
            }

            bucket.Add(item);
        }

        return order.Select(name => (name, groups[name])).ToList();
    }

    /// <summary>分块（<c>chunk</c>）：每 <paramref name="size"/> 项一组，最后一块可以不满。</summary>
    internal static IReadOnlyList<List<Value>> Chunk(IReadOnlyList<Value> items, int size)
    {
        if (size <= 0) throw new ActionException($"「每组项数」必须大于 0（当前 {size}）");

        var chunks = new List<List<Value>>();
        for (int i = 0; i < items.Count; i += size)
            chunks.Add(items.Skip(i).Take(size).ToList());

        return chunks;
    }

    /// <summary>分组时取项里的成员；项不是对象 / 没有这个成员 = 空组名。</summary>
    private static string GroupKeyOf(Value item, string key)
    {
        if (item.Kind != ValueKind.@object) return "";
        return item.Members.TryGetValue(key, out Value? member) && member != null ? member.AsText() : "";
    }

    /// <summary>
    /// 列表项 → 数字（与参数绑定的隐式转换同一套规则：文本按不变文化解析，布尔 true = 1）。
    /// </summary>
    private static double ItemNumber(Value item, int position)
    {
        try { return item.AsNumber(); }
        catch (ActionException ex)
        {
            throw new ActionException($"第 {position + 1} 项「{item.AsText()}」不是数字", ex);
        }
    }
}

/// <summary>解析 JSON 文本，按 <c>a.b[0]</c> 取其中一段。</summary>
