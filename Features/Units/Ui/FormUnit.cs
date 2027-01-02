using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Windows;
using LTools.Core.Actions;
using LTools.Core.Link;
using LTools.Views;

namespace LTools.Features.Units.Ui;

/// <summary>
/// 声明式表单（<c>ui.form</c>）：用一段 JSON 描述字段，宿主弹窗收集，结果写成一个对象变量。
/// </summary>
/// <remarks>
/// <para>
/// 字段类型：<c>text</c> / <c>textarea</c> / <c>number</c> / <c>integer</c> / <c>boolean</c> /
/// <c>select</c> / <c>radio</c> / <c>dateTime</c> / <c>password</c>；可选
/// <c>required</c> / <c>default</c> / <c>help</c> / <c>group</c> / <c>min</c> / <c>max</c> / <c>onlyDate</c> / <c>options</c>。
/// </para>
/// <para>
/// 窗口经 <see cref="UiBridge"/> 交给宿主（普通权限）；没连上就在本地弹。取消 / 关窗 / 超时是
/// <c>found = false</c>，不是失败。脚本侧窗口事件仍用 <c>ui.xaml</c>，这里只收一份值。
/// </para>
/// </remarks>
public sealed class FormUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "ui.form",
        Name = "声明式表单",
        Category = "界面交互",
        Icon = "input",
        Description = "用 JSON 字段清单弹一张表单；确定后把字段值写成对象变量，取消时 found = false",
        Kind = UnitKind.action,
        RequiresHuman = true,
        Inputs = new[]
        {
            new InputSpec("fields", "字段", ValueKind.text, InputEditor.multiline, Required: true,
                Description: "JSON 数组：[{\"key\":\"名字\",\"label\":\"姓名\",\"type\":\"text\",\"required\":true}]。"
                    + "type = text / textarea / number / integer / boolean / select / radio / dateTime / password；"
                    + "select / radio 需 options；可选 default / help / group / min / max / onlyDate"),
            new InputSpec("title", "标题", ValueKind.text, Default: Value.FromText("填写"),
                Description: "窗口标题"),
            new InputSpec("timeoutMs", "超时毫秒", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(0), Advanced: true,
                Description: "0 / -1 = 一直等（按停止热键结束）；到点自动关窗并返回 found = false",
                SpecialValues: SpecialValueList.Of(
                    ("一直等（0）", "0", null),
                    ("一直等（-1）", "-1", null))),
        },
        Outputs = new[]
        {
            new OutputSpec("values", "字段值", ValueKind.@object, "formValues",
                Description: "字段键 → 值；number / integer 是数字，boolean 是布尔，其余是文本"),
            new OutputSpec("found", "已确定", ValueKind.@bool,
                Description: "用户是否点了确定（取消 / 关窗 / 超时为 false）"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        IReadOnlyList<UiFormField> fields = ParseFields(args.Text("fields"));
        if (fields.Count == 0) throw ActionErrors.Precondition("表单至少要有一个字段");

        string title = args.Text("title").Trim();
        if (title.Length == 0) title = "填写";
        int timeoutMs = Timeouts.Normalize(args.Has("timeoutMs") ? args.Number("timeoutMs") : 0);

        bool ok;
        IReadOnlyDictionary<string, string> values;

        UiFormReply? remote = UiBridge.TryForm(title, fields, timeoutMs, ctx.Token);
        if (remote != null)
        {
            ok = remote.Ok;
            values = remote.Values;
        }
        else
        {
            (ok, values) = ShowLocal(ctx, title, fields, timeoutMs);
        }

        var members = new List<KeyValuePair<string, Value>>();
        if (ok)
        {
            foreach (UiFormField field in fields)
            {
                values.TryGetValue(field.Key, out string? raw);
                members.Add(new KeyValuePair<string, Value>(field.Key,
                    ToValue(field, raw ?? field.Default ?? "")));
            }
        }

        // 取消 / 关窗 / 超时给空对象：与「空表单」区分开，脚本侧只看 found 与 values 是否为空。
        ctx.SetOutput("values", Value.FromObject(members));
        ctx.SetOutput("found", Value.FromBool(ok));
    }

    /// <summary>关闭后按字段类型把文本还原成值。</summary>
    internal static Value ToValue(UiFormField field, string text)
    {
        string type = (field.Type ?? "text").Trim().ToLowerInvariant();
        if (type == "boolean") return Value.FromBool(text is "true" or "1");
        if (type is "number" or "integer")
            return double.TryParse(text, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double number)
                ? Value.FromNumber(number)
                : Value.FromText(text);
        return Value.FromText(text);
    }

    /// <summary>宿主没连上时的本地降级：同一扇 <see cref="FormDialog"/>，轮询关闭。</summary>
    private static (bool Ok, IReadOnlyDictionary<string, string> Values) ShowLocal(
        StepContext ctx, string title, IReadOnlyList<UiFormField> fields, int timeoutMs)
    {
        Application app = Application.Current
            ?? throw new ActionException("界面未初始化，无法弹出表单");

        FormDialog dialog = app.Dispatcher.Invoke(() => FormDialog.ShowNonModal(title, fields));
        DateTime? deadline = timeoutMs > 0 ? DateTime.UtcNow.AddMilliseconds(timeoutMs) : null;

        while (true)
        {
            bool closed = app.Dispatcher.Invoke(() => dialog.IsClosed);
            if (closed) break;
            if (deadline.HasValue && DateTime.UtcNow >= deadline.Value)
            {
                app.Dispatcher.Invoke(() => dialog.Close());
                return (false, new Dictionary<string, string>());
            }

            if (!ctx.Wait(50))
            {
                app.Dispatcher.Invoke(() => dialog.Close());
                throw new ActionAbortedException("已停止", userCancelled: true);
            }
        }

        return app.Dispatcher.Invoke(() => (dialog.Ok, (IReadOnlyDictionary<string, string>)dialog.Values));
    }

    /// <summary>解析字段 JSON；写法错误报 precondition，并指出第几个字段。</summary>
    internal static IReadOnlyList<UiFormField> ParseFields(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw ActionErrors.Precondition("没有字段：ui.form 需要一段 JSON 数组");

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw ActionErrors.Precondition($"字段不是合法 JSON：{ex.Message}");
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("fields", out JsonElement nested))
            {
                root = nested;
            }

            if (root.ValueKind != JsonValueKind.Array)
                throw ActionErrors.Precondition("字段要写成 JSON 数组（或 {\"fields\": [...]}）");

            var result = new List<UiFormField>();
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int index = 0;
            foreach (JsonElement item in root.EnumerateArray())
            {
                index++;
                if (item.ValueKind != JsonValueKind.Object)
                    throw ActionErrors.Precondition($"第 {index} 个字段不是对象");

                string key = Text(item, "key", "name").Trim();
                if (key.Length == 0) throw ActionErrors.Precondition($"第 {index} 个字段缺少 key");
                if (!keys.Add(key)) throw ActionErrors.Precondition($"字段 key 重复：{key}");

                string type = Text(item, "type").Trim().ToLowerInvariant();
                if (type.Length == 0) type = "text";
                if (type is not ("text" or "textarea" or "number" or "integer" or "boolean"
                    or "select" or "radio" or "datetime" or "password"))
                {
                    throw ActionErrors.Precondition($"字段「{key}」的类型「{type}」不支持");
                }

                var options = new List<string>();
                if (item.TryGetProperty("options", out JsonElement optionNode)
                    && optionNode.ValueKind == JsonValueKind.Array)
                {
                    options.AddRange(optionNode.EnumerateArray()
                        .Select(value => value.ValueKind == JsonValueKind.String
                            ? value.GetString() ?? ""
                            : value.ToString())
                        .Where(text => text.Length > 0));
                }

                if (type is "select" or "radio" && options.Count == 0)
                    throw ActionErrors.Precondition($"字段「{key}」是 {type}，必须给 options");

                result.Add(new UiFormField(
                    key,
                    Text(item, "label").Trim() is { Length: > 0 } label ? label : key,
                    type,
                    Text(item, "default"),
                    Text(item, "help"),
                    Text(item, "group"),
                    Bool(item, "required"),
                    options,
                    Number(item, "min"),
                    Number(item, "max"),
                    Bool(item, "onlyDate")));
            }

            return result;
        }
    }

    private static string Text(JsonElement element, params string[] names)
    {
        foreach (string name in names)
        {
            if (!element.TryGetProperty(name, out JsonElement value)) continue;
            return value.ValueKind switch
            {
                JsonValueKind.String => value.GetString() ?? "",
                JsonValueKind.Null or JsonValueKind.Undefined => "",
                _ => value.ToString(),
            };
        }

        return "";
    }

    private static bool Bool(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value)
        && value.ValueKind is JsonValueKind.True or JsonValueKind.False
        && value.GetBoolean();

    private static double? Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetDouble(out double number)
            ? number
            : null;
}
