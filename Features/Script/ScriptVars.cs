using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using LTools.Core.Actions;

namespace LTools.Features.Script;

/// <summary>
/// 脚本与动作之间的变量交换：变量表 → <c>in.json</c>，脚本 → <c>out.json</c>。
/// </summary>
/// <remarks>
/// 任何语言都能用（读一个 JSON、写一个 JSON），所以**不用为每种语言造一套变量 API**：
/// 两个路径由环境变量 <see cref="InEnv"/> / <see cref="OutEnv"/> 给出，脚本自己挑 JSON 库。
/// 值走 <see cref="ValueJsonConverter"/>，与对象类型的变量同一套形状（字符串 / 数字 / 布尔 / 数组 / 对象），
/// 所以写回去的 <c>42</c> 是数字、<c>true</c> 是布尔，不会被压成文本。
/// </remarks>
internal static class ScriptVars
{
    public const string InEnv = "LTOOLS_VARS_IN";
    public const string OutEnv = "LTOOLS_VARS_OUT";

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new ValueJsonConverter() },
    };

    /// <summary>
    /// 把当前变量写成 <c>in.json</c>，返回要注入给命令的环境变量（含 <c>out.json</c> 的路径）。
    /// 变量为空也照写一个 <c>{}</c>：脚本不必先判断文件在不在。
    /// </summary>
    public static Dictionary<string, string> Prepare(
        IReadOnlyDictionary<string, Value> variables, out string directory)
    {
        directory = Path.Combine(Path.GetTempPath(), "LTools", "vars", Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(directory);

        string inPath = Path.Combine(directory, "in.json");
        string outPath = Path.Combine(directory, "out.json");
        File.WriteAllText(inPath, JsonSerializer.Serialize(variables, Json), new UTF8Encoding(false));

        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [InEnv] = inPath,
            [OutEnv] = outPath,
        };
    }

    /// <summary>
    /// 读 <c>out.json</c> 并写回当前作用域（与 AutoHotkey 脚本的 <c>LT_Set</c> 同一语义）。
    /// 返回写回的个数；文件不在 = 0，内容坏了 = 0 并给出 <paramref name="error"/>（调用方只记警告，不判这一步失败）。
    /// </summary>
    public static int Collect(string outPath, VariableScope scope, out string? error)
    {
        error = null;
        if (!File.Exists(outPath)) return 0;

        try
        {
            string text = File.ReadAllText(outPath, Encoding.UTF8);
            var values = JsonSerializer.Deserialize<Dictionary<string, Value>>(text, Json);
            if (values == null) return 0;

            int count = 0;
            foreach (var pair in values)
            {
                if (string.IsNullOrWhiteSpace(pair.Key)) continue;
                scope.Set(pair.Key.Trim(), pair.Value ?? Value.Empty);
                count++;
            }

            return count;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return 0;
        }
    }

    /// <summary>删掉这一轮的临时目录（in.json / out.json 都不留在盘上）。</summary>
    public static void Cleanup(string? directory)
    {
        if (string.IsNullOrEmpty(directory)) return;
        try { Directory.Delete(directory, recursive: true); }
        catch { /* 临时目录删不掉不影响结论 */ }
    }
}
