using System.Text.Json;
using LTools.Core.Actions;

namespace LTools.Features.UserUi;

/// <summary>
/// 界面步骤的 <c>data</c> 声明：<c>窗口键=变量名</c> 或 JSON 对象；留空 = 动作变量同名带入。
/// </summary>
/// <remarks>
/// <para>
/// <c>ui.xaml</c> 与 <c>ui.web</c> 共用这一份：两边都是「界面键 → 动作变量」的映射，
/// 规则分叉会变成「同样的 data 写法在窗口里能用、在网页里不行」。
/// </para>
/// <para>
/// 映射到的变量不存在时给 <see cref="Value.Empty"/>，不报错：界面先开着、变量后填是常见用法。
/// </para>
/// </remarks>
internal static class UiDataMap
{
    /// <summary>解析 <c>data</c>；null = 没声明（整份同名带入）。</summary>
    public static Dictionary<string, string>? Parse(Value? data)
    {
        if (data == null || data.Kind == ValueKind.text && data.AsText().Trim().Length == 0)
            return null;

        if (data.Kind == ValueKind.@object)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, Value> pair in data.Members)
                map[pair.Key] = pair.Value.AsText();
            return map;
        }

        if (data.Kind != ValueKind.text)
            throw new ActionException("data 要写对象（{\"界面键\":\"变量名\"}）或每行「键=变量名」");

        string text = data.AsText().Trim();
        if (text.Length == 0) return null;

        if (text.StartsWith('{'))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(text);
                if (parsed != null) return new Dictionary<string, string>(parsed, StringComparer.OrdinalIgnoreCase);
            }
            catch (JsonException ex)
            {
                throw new ActionException("data 的 JSON 解析失败：" + ex.Message, ex);
            }
        }

        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim().TrimEnd('\r');
            if (line.Length == 0 || line.StartsWith('#')) continue;

            int equals = line.IndexOf('=');
            if (equals <= 0)
                throw new ActionException($"data 这一行看不懂：「{line}」（要写 键=变量名）");

            result[line[..equals].Trim()] = line[(equals + 1)..].Trim();
        }

        return result;
    }

    /// <summary>把 <c>data</c> 声明的变量读成界面状态；留空就整份同名带上。</summary>
    public static Dictionary<string, Value> Build(StepContext ctx, Value? data)
    {
        var state = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string>? mapping = Parse(data);

        if (mapping == null)
        {
            foreach (KeyValuePair<string, Value> pair in ctx.Scope.Flatten())
                state[pair.Key] = pair.Value;
            return state;
        }

        foreach (KeyValuePair<string, string> pair in mapping)
        {
            string uiKey = pair.Key.Trim();
            if (uiKey.Length == 0) continue;
            string variable = pair.Value.Trim();
            if (variable.Length == 0) variable = uiKey;

            state[uiKey] = ctx.Scope.TryGet(variable, out Value? value) ? value : Value.Empty;
        }

        return state;
    }
}
