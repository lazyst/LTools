using LTools.Core.Actions;
using LTools.Features.Units.Data;
using LTools.Features.Units.Text;

namespace LTools.Core.SelfTest;

/// <summary>
/// <c>data.list</c> 的聚合操作（<c>sum</c> / <c>avg</c>）：纯函数向量 + 失败语义 + 声明。
/// </summary>
/// <remarks>
/// 「一列数字求和」以前只能 <c>flow.forEach</c> + <c>data.calc</c> 或脚本；
/// 补这两个操作之后它就是一步。断言盯住两件容易改坏的事：
/// 空列表是 0（不报错），有非数字项**整步失败**并指出第几项。
/// </remarks>
internal static class ListSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("list", "data.list 求和 / 平均", Aggregate));
        cases.Add(new("list", "data.list 聚合的声明与失败语义", AggregateRules));
        cases.Add(new("list", "data.list 分组 / 分块", GroupAndChunk));
        cases.Add(new("list", "data.list 分组 / 分块的声明与输出", GroupAndChunkRules));
        cases.Add(new("list", "data.list / text.process 的拆分与拼接分隔符", SplitJoinSeparators));
    }

    private static void Aggregate()
    {
        Check.Equal(6d, ListUnit.Aggregate(Items("1", "2", "3"), "sum"), "1+2+3");
        Check.Equal(2d, ListUnit.Aggregate(Items("1", "2", "3"), "avg"), "(1+2+3)/3");
        Check.Equal(-1.5, ListUnit.Aggregate(Items("-3", "1.5"), "sum"), "负号与小数");
        Check.Equal(0.5, ListUnit.Aggregate(Items("0.25", "0.75"), "avg"), "小数平均");
        Check.Equal(0d, ListUnit.Aggregate(Array.Empty<Value>(), "sum"), "空列表求和 = 0");
        Check.Equal(0d, ListUnit.Aggregate(Array.Empty<Value>(), "avg"), "空列表平均 = 0（不报错）");

        // 数字项本身就是数字值时也要能算（正则拿到的是文本，数据步骤拿到的是数字）
        Check.Equal(3d, ListUnit.Aggregate(new[] { Value.FromNumber(1), Value.FromNumber(2) }, "sum"),
            "数字类型的项");
    }

    private static void AggregateRules()
    {
        UnitSpec spec = StepRegistry.Default.Get("data.list").Spec;
        spec.Validate();

        InputSpec op = spec.Inputs.Single(i => i.Key == "operation");
        Check.True(op.Options!.Contains("sum") && op.Options!.Contains("avg"), "下拉里有 sum / avg");
        Check.Equal("list", string.Join(",", op.OptionParams!["sum"]), "sum 只显示「列表」");
        Check.Equal("list", string.Join(",", op.OptionParams!["avg"]), "avg 只显示「列表」");
        Check.False(op.OptionParams!["sum"].Contains("separator"), "sum 不显示分隔符");

        Check.Equal("求和", OptionLabels.For(op, "sum"), "sum 的中文名");
        Check.Equal("平均值", OptionLabels.For(op, "avg"), "avg 的中文名");

        string message = "";
        try { ListUnit.Aggregate(Items("1", "12元"), "sum"); }
        catch (ActionException ex) { message = ex.Message; }

        Check.True(message.Contains("第 2 项"), "非数字项要指出第几项：" + message);
        Check.True(message.Contains("12元"), "报错要带原始文本：" + message);
    }

    private static List<Value> Items(params string[] texts) =>
        texts.Select(Value.FromText).ToList();

    /// <summary>分组按对象成员，留空按整项文本；分块每 N 项一组，最后一块可以不满。</summary>
    private static void GroupAndChunk()
    {
        var people = new[]
        {
            Person("a", "甲"), Person("a", "乙"), Person("b", "丙"), Person("a", "丁"),
        };

        var groups = ListUnit.Group(people, "team");
        Check.Equal(2, groups.Count, "按 team 分成两组");
        Check.Equal("a", groups[0].Name, "组名按首次出现排");
        Check.Equal(3, groups[0].Items.Count, "甲组 3 人");
        Check.Equal(1, groups[1].Items.Count, "乙组 1 人");

        // 键不存在：全部归到组名为空的那一组，不报错。
        var missing = ListUnit.Group(people, "nope");
        Check.Equal(1, missing.Count, "键不存在时只有一组");
        Check.Equal("", missing[0].Name, "取不到键的组名是空串");
        Check.Equal(4, missing[0].Items.Count, "键不存在的项都在那一组");

        // 留空 = 按整项文本分组（对象按它的 text 成员）。
        var byText = ListUnit.Group(new[] { Value.FromText("x"), Value.FromText("y"), Value.FromText("x") }, "");
        Check.Equal(2, byText.Count, "按整项文本分成两组");
        Check.Equal(2, byText[0].Items.Count, "x 出现两次");

        var empty = ListUnit.Group(Array.Empty<Value>(), "team");
        Check.Equal(0, empty.Count, "空列表分组 = 0 组");

        Check.Equal(0, ListUnit.Chunk(Array.Empty<Value>(), 2).Count, "空列表分块 = 0 块");

        var chunks = ListUnit.Chunk(Items("1", "2", "3", "4", "5"), 2);
        Check.Equal(3, chunks.Count, "5 项每 2 项一块 = 3 块");
        Check.Equal(2, chunks[0].Count, "第一块满");
        Check.Equal(1, chunks[2].Count, "不能整除时最后一块不满");
        Check.Equal("5", chunks[2][0].AsText(), "最后一块保留原顺序");

        string message = "";
        try { ListUnit.Chunk(Items("1"), 0); }
        catch (ActionException ex) { message = ex.Message; }
        Check.True(message.Contains("大于 0"), "每块 0 项要报错：" + message);
    }

    /// <summary>两个新操作要能被声明派发（下拉里有、只显示自己的参数），输出口也要写对。</summary>
    private static void GroupAndChunkRules()
    {
        UnitSpec spec = StepRegistry.Default.Get("data.list").Spec;
        spec.Validate();

        InputSpec op = spec.Inputs.Single(i => i.Key == "operation");
        Check.True(op.Options!.Contains("group") && op.Options!.Contains("chunk"),
            "下拉里有 group / chunk");
        Check.Equal("list,key", string.Join(",", op.OptionParams!["group"]), "group 只显示列表与分组字段");
        Check.Equal("list,size", string.Join(",", op.OptionParams!["chunk"]), "chunk 只显示列表与每组项数");
        Check.Equal("分组", OptionLabels.For(op, "group"), "group 的中文名");
        Check.Equal("分块", OptionLabels.For(op, "chunk"), "chunk 的中文名");

        var program = new ActionProgram { Name = "分组分块" };
        program.Variables.Add(new VariableDef { Key = "rows", Type = ValueKind.list });
        program.Variables.Add(new VariableDef { Key = "keys", Type = ValueKind.list });
        program.Variables.Add(new VariableDef { Key = "groups", Type = ValueKind.list });
        program.Variables.Add(new VariableDef { Key = "count", Type = ValueKind.number });
        program.Steps.Add(Step.Of("data.list")
            .With("list", StepArg.FromValue(Value.FromList(new[]
            {
                Value.Object(("team", Value.FromText("a"))),
                Value.Object(("team", Value.FromText("b"))),
            })))
            .WithText("operation", "group").WithText("key", "team")
            .Output("keys", "keys").Output("lists", "groups").Output("number", "count"));

        ActionRunResult result = new ActionEngine(TestRegistry.Create(new ListUnit())).Run(program);
        Check.True(result.Ok, "group 应能真实执行：" + result.Error);
        Check.Equal(2d, result.Variables["count"].AsNumber(), "输出组数");
        Check.Equal("a", result.Variables["keys"].Items[0].AsText(), "输出组名");
        Check.Equal(1, result.Variables["groups"].Items[0].Items.Count, "输出每组一项");
    }

    /// <summary>
    /// 拆分 / 拼接的分隔符：空格、逗号、<c>\n</c>、<c>\t</c> 在文本处理与列表操作里都能原样生效
    /// （空格只填一个空格；换行 / 制表符按 <see cref="TextEscapes"/> 还原）。
    /// </summary>
    private static void SplitJoinSeparators()
    {
        var engine = new ActionEngine(TestRegistry.Create(new ListUnit(), new ProcessTextUnit()));
        var cases = new (string Label, string Separator, char Split, string Input)[]
        {
            ("空格", " ", ' ', "a b c"),
            ("逗号", ",", ',', "a,b,c"),
            ("换行", "\\n", '\n', "a\nb\nc"),
            ("制表符", "\\t", '\t', "a\tb\tc"),
        };

        foreach (var item in cases)
        {
            int expected = item.Input.Split(item.Split).Length;

            var textProgram = new ActionProgram { Name = "文本分隔符" };
            textProgram.Variables.Add(new VariableDef { Key = "parts", Type = ValueKind.list });
            textProgram.Variables.Add(new VariableDef { Key = "joined", Type = ValueKind.text });
            textProgram.Steps.Add(Step.Of("text.process")
                .WithText("operation", "split").WithText("text", item.Input)
                .WithText("separator", item.Separator).Output("list", "parts"));
            textProgram.Steps.Add(Step.Of("text.process")
                .WithText("operation", "join").WithVar("list", "parts")
                .WithText("separator", item.Separator).Output("text", "joined"));

            ActionRunResult textResult = engine.Run(textProgram);
            Check.True(textResult.Ok, $"text.process「{item.Label}」拆分 / 拼接应成功：{textResult.Error}");
            if (textResult.Ok)
            {
                Check.Equal(expected, textResult.Variables["parts"].Items.Count,
                    $"text.process「{item.Label}」拆出 {expected} 项");
                Check.Equal(item.Input, textResult.Variables["joined"].AsText(),
                    $"text.process「{item.Label}」拼接还原");
            }

            var listProgram = new ActionProgram { Name = "列表分隔符" };
            listProgram.Variables.Add(new VariableDef { Key = "parts", Type = ValueKind.list });
            listProgram.Variables.Add(new VariableDef { Key = "joined", Type = ValueKind.text });
            listProgram.Steps.Add(Step.Of("data.list")
                .WithText("operation", "split").WithText("value", item.Input)
                .WithText("separator", item.Separator).Output("list", "parts"));
            listProgram.Steps.Add(Step.Of("data.list")
                .WithText("operation", "join").WithVar("list", "parts")
                .WithText("separator", item.Separator).Output("text", "joined"));

            ActionRunResult listResult = engine.Run(listProgram);
            Check.True(listResult.Ok, $"data.list「{item.Label}」拆分 / 拼接应成功：{listResult.Error}");
            if (listResult.Ok)
            {
                Check.Equal(expected, listResult.Variables["parts"].Items.Count,
                    $"data.list「{item.Label}」拆出 {expected} 项");
                Check.Equal(item.Input, listResult.Variables["joined"].AsText(),
                    $"data.list「{item.Label}」拼接还原");
            }
        }
    }

    private static Value Person(string team, string name) =>
        Value.Object(("team", Value.FromText(team)), ("name", Value.FromText(name)));
}
