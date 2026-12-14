using System.Text.Json;
using System.Text.Json.Nodes;
using LTools.Core.Actions;
using LTools.Features.Browser;

namespace LTools.Features.Units.Browser;

/// <summary>从网页列表批量提取字段。</summary>
public sealed class BrowserExtractListUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "browser.extractList",
        Name = "提取网页列表",
        Category = "浏览器",
        Icon = "filter",
        Description = "按「一项」选择器找重复元素，再按字段映射批量取值；字段写成 JSON，如 {\"标题\":\".title\",\"链接\":\"a@href\"}",
        Inputs = new[]
        {
            BrowserInputs.Session(),
            BrowserInputs.Tab(),
            new InputSpec("itemLocator", "每一项", ValueKind.text, Required: true,
                Pickers: PickerKind.variable | PickerKind.browserElement | PickerKind.clear,
                Description: "重复元素的选择器，如 css=.card / css=table tbody tr"),
            new InputSpec("fields", "字段映射", ValueKind.text, InputEditor.multiline, Required: true,
                Description: "JSON 文本（字符串）：键 = 输出字段名，值 = 相对选择器；选择器后加 @属性 = 读属性（如 a@href），空字符串 = 元素自身文本。例：{\"标题\":\".title\",\"链接\":\"a@href\"}",
                Language: CodeLanguage.json),
            new InputSpec("limit", "最多几条", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(100), Advanced: true,
                Description: "1–5000；默认 100"),
            BrowserInputs.Timeout(5000),
        },
        Outputs = new[]
        {
            new OutputSpec("items", "提取结果", ValueKind.list, "extracted",
                Description: "每项是一个对象，键与字段映射一致"),
            new OutputSpec("count", "提取条数", ValueKind.number),
            new OutputSpec("total", "匹配总数", ValueKind.number),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        BrowserLocator locator = BrowserLocator.Parse(args.Text("itemLocator"));
        string fieldsText = args.Text("fields").Trim();
        if (fieldsText.Length == 0) throw ActionErrors.Precondition("字段映射为空");

        JsonNode? fields;
        try
        {
            fields = JsonNode.Parse(fieldsText);
        }
        catch (JsonException ex)
        {
            throw ActionErrors.Precondition("字段映射不是合法 JSON：" + ex.Message, ex);
        }

        if (fields is not JsonObject)
            throw ActionErrors.Precondition("字段映射要写成 JSON 对象，如 {\"标题\":\".title\"}");

        int timeout = BrowserUnitHelpers.Timeout(args, 5000);
        int limit = Math.Clamp((int)Math.Round(args.Number("limit")), 1, 5000);
        var parameters = new JsonObject
        {
            ["itemLocator"] = locator.ToString(),
            ["fields"] = fields.DeepClone(),
            ["limit"] = limit,
        };

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        JsonNode? result = BrowserUnitHelpers.Call(
            bridge, "element.extractList", parameters, timeout <= 0 ? 30_000 : Math.Max(timeout, 30_000),
            ctx.Token);

        ctx.SetOutput("items", BrowserUnitHelpers.JsonValue(result?["items"], Value.FromList()));
        ctx.SetOutput("count", Value.FromNumber(BrowserUnitHelpers.Number(result, "count")));
        ctx.SetOutput("total", Value.FromNumber(BrowserUnitHelpers.Number(result, "total")));
    }
}
