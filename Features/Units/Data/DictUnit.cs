using LTools.Core.Actions;

namespace LTools.Features.Units.Data;

/// <summary>
/// 由键值对构造一个对象值（只做这一种语义）。
/// </summary>
/// <remarks>
/// <para>
/// 输入是一段多行文本，每行 <c>key=value</c>；空行忽略，值可以再含 <c>=</c>（只按第一个 <c>=</c> 切分）。
/// 重复的键后者覆盖前者（键不区分大小写，与 <see cref="Value.FromObject"/> 同一口径）。
/// </para>
/// <para>
/// 「建 → 改键 → 序列化」的读写入口仍然只有值模型本身：本单元只负责**建**；要序列化交给
/// <c>data.jsonEncode</c>，要取成员用 <c>${对象.键}</c>。不在这里塞增删改键的 operation。
/// </para>
/// </remarks>
public sealed class DictUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "data.dict",
        Name = "构造对象",
        Category = "文本与数据",
        Icon = "list",
        Description = "把多行 key=value 建成一个对象值；空行忽略，重复键后者覆盖",
        Kind = UnitKind.pure,
        Inputs = new[]
        {
            new InputSpec("text", "键值对", ValueKind.text, InputEditor.multiline, Required: true,
                Description: "每行一条 key=value；键与值去掉首尾空白，值可以再含 =（按第一个 = 切分）"),
        },
        Outputs = new[]
        {
            new OutputSpec("value", "对象", ValueKind.@object, "dict",
                Description: "建好的对象值，可直接给 data.jsonEncode 或按 ${对象.键} 取成员"),
            new OutputSpec("count", "键数", ValueKind.number, Description: "去重后的键数量"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        var map = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase);
        int lineNo = 0;
        foreach (string line in args.Text("text").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            lineNo++;
            if (line.Trim().Length == 0) continue;

            int eq = line.IndexOf('=');
            if (eq < 0)
                throw ActionErrors.Precondition($"第 {lineNo} 行没有等号，键值对要写成 key=value：{line}");

            string key = line[..eq].Trim();
            if (key.Length == 0)
                throw ActionErrors.Precondition($"第 {lineNo} 行的键为空：{line}");

            map[key] = Value.FromText(line[(eq + 1)..].Trim());
        }

        ctx.SetOutput("value", Value.FromObject(map));
        ctx.SetOutput("count", Value.FromNumber(map.Count));
    }
}
