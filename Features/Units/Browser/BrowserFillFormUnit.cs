using System.Text.Json;
using System.Text.Json.Nodes;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Features.Browser;

namespace LTools.Features.Units.Browser;

/// <summary>一次填写多个表单字段。</summary>
public sealed class BrowserFillFormUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "browser.fillForm",
        Name = "填写网页表单",
        Category = "浏览器",
        Icon = "edit",
        Description = "按 JSON 映射一次填多个字段；自动识别输入框 / 下拉 / 复选框，缺的字段会列在输出里",
        Inputs = new[]
        {
            BrowserInputs.Session(),
            BrowserInputs.Tab(),
            new InputSpec("fields", "字段映射", ValueKind.text, InputEditor.multiline, Required: true,
                Description: "JSON 文本（字符串）：键 = 网页元素选择器，值 = 要填的内容；例：{\"#name\":\"张三\",\"#agree\":true}"),
            BrowserInputs.Timeout(5000),
        },
        Outputs = new[]
        {
            new OutputSpec("filled", "已填字段", ValueKind.list, "filledFields"),
            new OutputSpec("missing", "失败字段", ValueKind.list),
            new OutputSpec("count", "已填数量", ValueKind.number),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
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
            throw ActionErrors.Precondition("字段映射要写成 JSON 对象，如 {\"#name\":\"张三\"}");

        int timeout = BrowserUnitHelpers.Timeout(args, 5000);
        var parameters = new JsonObject { ["fields"] = fields.DeepClone() };

        BrowserBridge bridge = BrowserUnitHelpers.Bridge(ctx, args, timeout);
        JsonNode? result = BrowserUnitHelpers.CallGated(
            bridge, InputKind.Text, "element.fillForm", parameters,
            timeout <= 0 ? 60_000 : Math.Max(timeout, 30_000), ctx.Token);

        int count = (int)BrowserUnitHelpers.Number(result, "count");
        ctx.SetOutput("filled", BrowserUnitHelpers.JsonValue(result?["filled"], Value.FromList()));
        ctx.SetOutput("missing", BrowserUnitHelpers.JsonValue(result?["missing"], Value.FromList()));
        ctx.SetOutput("count", Value.FromNumber(count));

        if (count == 0)
        {
            string detail = "没有匹配到字段";
            if (result?["missing"] is JsonArray { Count: > 0 } missing)
            {
                JsonNode? first = missing[0];
                detail = first is JsonObject item
                    ? item["error"]?.GetValue<string>() ?? detail
                    : first?.GetValue<string>() ?? detail;
            }
            throw ActionErrors.Precondition("表单一个字段都没填上：" + detail);
        }
    }
}
