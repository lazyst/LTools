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
                Description: "JSON 文本（字符串）：键 = 网页元素选择器，值 = 要填的内容；例：{\"#name\":\"张三\",\"#agree\":true}",
                Language: CodeLanguage.json),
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
            JsonArray missing = result?["missing"] is JsonArray array ? array : new JsonArray();
            throw ActionErrors.Precondition(DescribeFillFailure(missing));
        }
    }

    /// <summary>全失败时的报错：列出缺失字段键（有界前 5 条），别只取第一条。</summary>
    internal static string DescribeFillFailure(JsonArray missing)
    {
        int total = missing.Count;
        if (total == 0) return "表单一个字段都没填上：没有匹配到字段";

        var parts = new List<string>();
        for (int i = 0; i < total && i < 5; i++)
        {
            JsonNode? item = missing[i];
            if (item is JsonObject obj)
            {
                string key = obj["locator"]?.GetValue<string>() ?? "";
                string error = obj["error"]?.GetValue<string>() ?? "";
                parts.Add(key.Length > 0
                    ? key + (error.Length > 0 ? "（" + error + "）" : "")
                    : error);
            }
            else if (item is JsonValue value && value.TryGetValue<string>(out string? text) &&
                     !string.IsNullOrWhiteSpace(text))
            {
                parts.Add(text.Trim());
            }
        }

        string detail = parts.Count > 0 ? string.Join("；", parts) : "没有匹配到字段";
        if (total > parts.Count) detail += $"；…等 {total} 个";
        return $"表单一个字段都没填上（{total} 个）：{detail}";
    }
}
