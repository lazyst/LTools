using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace LTools.Core.Actions;

/// <summary>
/// 整份动作的文本外壳：动作头 + 变量声明 + 一行一步的 steps（+ 动作内子动作）。
/// </summary>
/// <remarks>
/// <para>
/// <see cref="StepText"/> 只覆盖步骤；这份外壳补上「整份动作」的另外两块：动作元数据与变量。
/// 一份文本就是一份完整动作，AI 写完直接交给 MCP，不必再拼 JSON。存储格式不变：
/// 解析结果仍是 <see cref="ActionProgram"/>，写进草稿的仍是 <c>program.json</c>。
/// </para>
/// <code>
/// [action] name="剪贴板去空格写回"
/// [variables]
/// var raw: text = ""
/// var clean: text = ""
/// [steps]
/// clipboard operation="readText" -> text=raw
/// text operation="trim" text=${raw} -> text=clean
/// [sub print] name="打印"
/// [steps]
///   ui.toast text="打印完成"
/// </code>
/// <para>
/// 节头只有四种：<c>[action]</c>、<c>[variables]</c>、<c>[steps]</c>、<c>[sub 名字]</c>；
/// 变量一行一个：<c>var 名字: 类型 = 默认值 @label="…" @direction=input</c>（默认值与属性可省）。
/// 步骤里空行与 <c>#</c> 注释照 <see cref="StepText"/> 的规则忽略。
/// </para>
/// <para>
/// 往返保真：写出 → 解析 → 再写出必须一字不差。动作头只写非默认字段（id / icon / description / resident /
/// restart / restartBackoffMs / onRepeat / onRepeatAction），变量只写非默认属性，所以同一份动作每次写出的文本完全一样。
/// </para>
/// </remarks>
public static class ProgramText
{
    public const string ActionHeader = "[action]";
    public const string VariablesHeader = "[variables]";
    public const string StepsHeader = "[steps]";
    public const string SubPrefix = "[sub";

    private static readonly JsonSerializerOptions Json = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new ValueJsonConverter() },
    };

    // ============ 写 ============

    /// <summary>把整份动作写成文本（末尾带一个 <c>\n</c>）。</summary>
    public static string Write(ActionProgram program) => Write(program, null);

    /// <summary>
    /// 同上；<paramref name="stepLines"/> 收到每一步在文本里的行号（路径与 <c>StepLocator</c> 一致）。
    /// 动作内子动作的路径是 <c>/subActions/&lt;id&gt;/steps/…</c>，与根步骤路径分得开。
    /// </summary>
    public static string Write(ActionProgram program, IDictionary<string, int>? stepLines)
    {
        var sb = new StringBuilder();
        sb.Append("# LTools 动作文本：一行一步；[variables] 里一行一个变量\n");
        WriteAction(sb, program);
        WriteVariables(sb, program.Variables);
        sb.Append(StepsHeader).Append('\n');
        sb.Append(stepLines == null
            ? StepText.Write(program.Steps)
            : StepText.Write(program.Steps, (path, line) => stepLines[path] = line, LineCount(sb) + 1));

        foreach (SubActionDef sub in program.SubActions)
        {
            WriteSub(sb, sub);
            WriteVariables(sb, sub.Variables);
            sb.Append(StepsHeader).Append('\n');
            sb.Append(stepLines == null
                ? StepText.Write(sub.Steps)
                : StepText.Write(sub.Steps, (path, line) => stepLines.TryAdd(path, line), LineCount(sb) + 1,
                    $"/subActions/{sub.Id}/steps"));
        }

        return sb.ToString();
    }

    /// <summary>已经写了几行（每行都以 <c>\n</c> 收尾）。</summary>
    private static int LineCount(StringBuilder sb)
    {
        int count = 0;
        foreach (char c in sb.ToString())
            if (c == '\n') count++;
        return count;
    }

    private static void WriteAction(StringBuilder sb, ActionProgram program)
    {
        sb.Append(ActionHeader);
        if (!string.IsNullOrEmpty(program.Id)) sb.Append(" id=").Append(Quote(program.Id));
        sb.Append(" name=").Append(Quote(program.Name ?? ""));
        if (!string.IsNullOrEmpty(program.Icon)) sb.Append(" icon=").Append(Quote(program.Icon));
        if (!string.IsNullOrEmpty(program.Description))
            sb.Append(" description=").Append(Quote(program.Description));
        if (program.Resident) sb.Append(" resident=true");
        if (program.AllowMultipleInstances) sb.Append(" allowMultipleInstances=true");
        if (program.Restart != RestartMode.off) sb.Append(" restart=").Append(program.Restart);
        if (program.RestartBackoffMs != ActionProgram.DefaultRestartBackoffMs)
            sb.Append(" restartBackoffMs=").Append(program.RestartBackoffMs.ToString(CultureInfo.InvariantCulture));
        if (program.OnRepeat != ResidentRepeat.notify) sb.Append(" onRepeat=").Append(program.OnRepeat);
        if (!string.IsNullOrEmpty(program.OnRepeatAction))
            sb.Append(" onRepeatAction=").Append(Quote(program.OnRepeatAction));
        WriteStepDefaults(sb, program.StepDefaults);
        sb.Append('\n');
    }

    /// <summary>动作级默认步骤选项写成 <c>stepDefaults={...}</c>（只写非默认字段，固定顺序）。</summary>
    private static void WriteStepDefaults(StringBuilder sb, ActionStepDefaults? defaults)
    {
        if (defaults == null) return;

        var parts = new List<string>();
        if (defaults.OnFail != FailMode.stop)
            parts.Add($"\"onFail\":{Quote(defaults.OnFail.ToString())}");
        if (defaults.DelayMs != 0)
            parts.Add($"\"delayMs\":{defaults.DelayMs.ToString(CultureInfo.InvariantCulture)}");
        if (defaults.Retry != 0)
            parts.Add($"\"retry\":{defaults.Retry.ToString(CultureInfo.InvariantCulture)}");
        if (defaults.RetryDelayMs != Step.DefaultRetryDelayMs)
            parts.Add($"\"retryDelayMs\":{defaults.RetryDelayMs.ToString(CultureInfo.InvariantCulture)}");
        if (parts.Count == 0) return;

        sb.Append(" stepDefaults={").Append(string.Join(",", parts)).Append('}');
    }

    private static void WriteSub(StringBuilder sb, SubActionDef sub)
    {
        sb.Append(SubPrefix).Append(' ').Append(Word(sub.Id)).Append(']');
        if (!string.IsNullOrEmpty(sub.Name)) sb.Append(" name=").Append(Quote(sub.Name));
        if (!string.IsNullOrEmpty(sub.Icon)) sb.Append(" icon=").Append(Quote(sub.Icon));
        if (!string.IsNullOrEmpty(sub.Description)) sb.Append(" description=").Append(Quote(sub.Description));
        sb.Append('\n');
    }

    private static void WriteVariables(StringBuilder sb, IReadOnlyList<VariableDef> variables)
    {
        sb.Append(VariablesHeader).Append('\n');
        foreach (VariableDef variable in variables)
        {
            sb.Append("var ").Append(variable.Key).Append(": ").Append(variable.Type);
            if (variable.Default != null)
                sb.Append(" = ").Append(JsonSerializer.Serialize(variable.Default, Json));
            if (variable.Direction != VariableDirection.local)
                sb.Append(" @direction=").Append(variable.Direction);
            if (!string.IsNullOrEmpty(variable.Label)) sb.Append(" @label=").Append(Quote(variable.Label));
            if (!string.IsNullOrEmpty(variable.Description))
                sb.Append(" @description=").Append(Quote(variable.Description));
            if (!string.IsNullOrEmpty(variable.Options)) sb.Append(" @options=").Append(Quote(variable.Options));
            if (variable.MultiLine) sb.Append(" @multiLine");
            if (variable.Required) sb.Append(" @required");
            sb.Append('\n');
        }
    }

    /// <summary>子动作 id 是 slug：能裸写就裸写，带空白 / 括号 / 空值再退回 JSON 字符串。</summary>
    private static string Word(string? text)
    {
        string value = text ?? "";
        if (value.Length == 0) return Quote("");
        bool bare = value.All(c => !char.IsWhiteSpace(c) && c != '[' && c != ']' && c != '=' && c != '@');
        return bare ? value : Quote(value);
    }

    private static string Quote(string text) => JsonSerializer.Serialize(text, Json);

    // ============ 读 ============

    /// <summary>文本看起来是不是整份动作外壳（任一节头）。</summary>
    public static bool LooksLikeProgram(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        foreach (string raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            return line.StartsWith('[') && line.Contains(']');
        }

        return false;
    }

    /// <summary>解析整份动作文本；失败时 <paramref name="error"/> 带行号。</summary>
    public static bool TryParse(string? text, out ActionProgram program, out string? error)
    {
        program = new ActionProgram();
        error = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            error = "没有动作文本";
            return false;
        }

        string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        ActionProgram? root = null;
        SubActionDef? sub = null;
        List<VariableDef>? variables = null;   // 当前变量归属
        List<Step>? stepsTarget = null;        // 当前步骤归属
        var stepLines = new List<(int No, string Text)>();
        int stepStart = 0;
        string section = "";

        bool FlushSteps(out string? flushError)
        {
            flushError = null;
            if (stepLines.Count == 0) return true;
            string body = string.Join("\n", stepLines.Select(line => line.Text));
            if (!StepText.TryParse(body, out List<Step> steps, out string? parseError))
            {
                flushError = Offset(parseError, stepStart);
                return false;
            }

            if (stepsTarget == null)
            {
                flushError = $"第 {stepStart} 行：步骤前面缺少 [action] 或 [sub …]";
                return false;
            }

            stepsTarget.Clear();
            stepsTarget.AddRange(steps);
            stepLines.Clear();
            return true;
        }

        for (int n = 0; n < lines.Length; n++)
        {
            string raw = lines[n];
            int lineNo = n + 1;
            string line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith('#')) continue;

            if (line.StartsWith('['))
            {
                int close = line.IndexOf(']');
                if (close < 0)
                {
                    error = $"第 {lineNo} 行：节头缺少 ]";
                    return false;
                }

                // 切换节之前先把上一段步骤解析掉（行号一起带过去）。
                if (section == StepsHeader)
                {
                    if (!FlushSteps(out string? flushError))
                    {
                        error = flushError;
                        return false;
                    }
                }

                string header = line[..(close + 1)];
                string rest = line[(close + 1)..].Trim();
                section = header;
                stepStart = lineNo + 1;

                if (header.StartsWith(SubPrefix, StringComparison.Ordinal))
                {
                    if (root == null)
                    {
                        error = $"第 {lineNo} 行：[sub] 前面先写 [action]";
                        return false;
                    }

                    if (!TryParseSub(header, rest, out SubActionDef? parsed, out string? subError))
                    {
                        error = $"第 {lineNo} 行：{subError}";
                        return false;
                    }

                    sub = parsed!;
                    root.SubActions.Add(sub);
                    variables = sub.Variables;
                    stepsTarget = sub.Steps;
                    continue;
                }

                switch (header)
                {
                    case ActionHeader:
                        if (root != null)
                        {
                            error = $"第 {lineNo} 行：一份文本只能有一个 [action]";
                            return false;
                        }

                        if (!TryParseAction(rest, out ActionProgram? action, out string? actionError))
                        {
                            error = $"第 {lineNo} 行：{actionError}";
                            return false;
                        }

                        root = action!;
                        program = root;
                        variables = root.Variables;
                        stepsTarget = root.Steps;
                        sub = null;
                        break;

                    case VariablesHeader:
                    case StepsHeader:
                        if (variables == null || stepsTarget == null)
                        {
                            error = $"第 {lineNo} 行：{header} 前面缺少 [action] / [sub]";
                            return false;
                        }

                        if (header == StepsHeader) stepLines.Clear();
                        break;

                    default:
                        error = $"第 {lineNo} 行：不认识的节头 {header}（只有 [action] / [variables] / [steps] / [sub 名字]）";
                        return false;
                }

                continue;
            }

            if (section == StepsHeader)
            {
                stepLines.Add((lineNo, raw));
                continue;
            }

            if (section == VariablesHeader)
            {
                if (variables == null)
                {
                    error = $"第 {lineNo} 行：变量前面缺少 [action] / [sub]";
                    return false;
                }

                if (!TryParseVariable(line, out VariableDef? variable, out string? varError))
                {
                    error = $"第 {lineNo} 行：{varError}";
                    return false;
                }

                variables.Add(variable!);
                continue;
            }

            error = $"第 {lineNo} 行：这一行不在任何节里（先写 [action] / [variables] / [steps]）";
            return false;
        }

        if (section == StepsHeader && !FlushSteps(out string? lastError))
        {
            error = lastError;
            return false;
        }

        if (root == null)
        {
            error = "缺少 [action]";
            return false;
        }

        program = root;
        return true;
    }

    private static bool TryParseAction(string rest, out ActionProgram? program, out string? error)
    {
        program = null;
        if (!TryReadAssignments(rest, out List<(string Key, string Raw)> pairs, out error)) return false;
        var action = new ActionProgram();
        foreach ((string key, string raw) in pairs)
        {
            switch (key.ToLowerInvariant())
            {
                case "id": action.Id = Text(raw); break;
                case "name": action.Name = Text(raw); break;
                // target 原样解析；只有单步目标类简单动作合法，由 ActionValidator 统一校验。
                case "icon": action.Icon = Text(raw); break;
                case "description": action.Description = Text(raw); break;
                case "resident": action.Resident = Flag(raw); break;
                case "allowmultipleinstances": action.AllowMultipleInstances = Flag(raw); break;
                case "restart":
                    if (!Enum.TryParse(raw, true, out RestartMode restart))
                    {
                        error = $"restart 不认识：{raw}";
                        return false;
                    }
                    action.Restart = restart;
                    break;
                case "restartbackoffms":
                    if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int backoff))
                    {
                        error = "restartBackoffMs 要是整数";
                        return false;
                    }
                    action.RestartBackoffMs = backoff;
                    break;
                case "onrepeat":
                    if (!Enum.TryParse(raw, true, out ResidentRepeat repeat)
                        || !Enum.IsDefined(repeat)
                        || !string.Equals(raw, repeat.ToString(), StringComparison.OrdinalIgnoreCase))
                    {
                        error = $"onRepeat 只认 notify / ignore / action（实际是「{raw}」）";
                        return false;
                    }
                    action.OnRepeat = repeat;
                    break;
                case "onrepeataction": action.OnRepeatAction = Text(raw); break;
                case "stepdefaults":
                    if (!TryParseStepDefaults(raw, action.StepDefaults, out string? defaultsError))
                    {
                        error = defaultsError;
                        return false;
                    }
                    break;
                default:
                    error = $"动作头不认识的字段：{key}";
                    return false;
            }
        }

        program = action;
        return true;
    }

    /// <summary>解析动作头的 <c>stepDefaults={...}</c>：只认四个步骤默认字段。</summary>
    private static bool TryParseStepDefaults(string raw, ActionStepDefaults target, out string? error)
    {
        error = null;
        try
        {
            using JsonDocument document = JsonDocument.Parse(raw);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = "stepDefaults 要写成 JSON 对象";
                return false;
            }

            foreach (JsonProperty property in document.RootElement.EnumerateObject())
            {
                switch (property.Name.ToLowerInvariant())
                {
                    case "onfail":
                        if (property.Value.ValueKind != JsonValueKind.String
                            || !Enum.TryParse(property.Value.GetString(), true, out FailMode mode)
                            || !Enum.IsDefined(mode))
                        {
                            error = "stepDefaults.onFail 只认 stop / continue";
                            return false;
                        }
                        target.OnFail = mode;
                        break;
                    case "delayms":
                        if (!property.Value.TryGetInt32(out int delay))
                        {
                            error = "stepDefaults.delayMs 要是整数";
                            return false;
                        }
                        target.DelayMs = delay;
                        break;
                    case "retry":
                        if (!property.Value.TryGetInt32(out int retry))
                        {
                            error = "stepDefaults.retry 要是整数";
                            return false;
                        }
                        target.Retry = retry;
                        break;
                    case "retrydelayms":
                        if (!property.Value.TryGetInt32(out int retryDelay))
                        {
                            error = "stepDefaults.retryDelayMs 要是整数";
                            return false;
                        }
                        target.RetryDelayMs = retryDelay;
                        break;
                    default:
                        error = $"stepDefaults 不认识的字段：{property.Name}（只有 onFail / delayMs / retry / retryDelayMs）";
                        return false;
                }
            }

            return true;
        }
        catch (JsonException ex)
        {
            error = "stepDefaults 不是合法 JSON：" + ex.Message;
            return false;
        }
    }

    private static bool TryParseSub(string header, string rest, out SubActionDef? sub, out string? error)
    {
        sub = null;
        error = null;
        string inside = header[SubPrefix.Length..^1].Trim();
        if (inside.Length == 0) inside = "?";
        string id = inside.StartsWith('"') ? Text(inside) : inside;

        if (!TryReadAssignments(rest, out List<(string Key, string Raw)> pairs, out error)) return false;
        var def = new SubActionDef { Id = id };
        foreach ((string key, string raw) in pairs)
        {
            switch (key.ToLowerInvariant())
            {
                case "name": def.Name = Text(raw); break;
                case "icon": def.Icon = Text(raw); break;
                case "description": def.Description = Text(raw); break;
                default:
                    error = $"子动作头不认识的字段：{key}";
                    return false;
            }
        }

        sub = def;
        return true;
    }

    private static bool TryParseVariable(string line, out VariableDef? variable, out string? error)
    {
        variable = null;
        error = null;
        if (!line.StartsWith("var", StringComparison.Ordinal) ||
            (line.Length > 3 && !char.IsWhiteSpace(line[3])))
        {
            error = "变量要写成 var 名字: 类型 = 默认值";
            return false;
        }

        int i = 3;
        SkipSpaces(line, ref i);
        int colon = line.IndexOf(':', i);
        if (colon < 0)
        {
            error = "变量缺少类型（写成 var 名字: 类型）";
            return false;
        }

        string key = line[i..colon].Trim();
        if (key.Length == 0)
        {
            error = "变量缺少名字";
            return false;
        }

        i = colon + 1;
        SkipSpaces(line, ref i);
        int typeStart = i;
        while (i < line.Length && !char.IsWhiteSpace(line[i]) && line[i] != '=') i++;
        string typeText = line[typeStart..i].Trim();
        if (!Enum.TryParse(typeText, true, out ValueKind type))
        {
            error = $"变量类型不认识：{typeText}（text / number / bool / list / object）";
            return false;
        }

        var def = new VariableDef { Key = key, Type = type };
        SkipSpaces(line, ref i);
        if (i < line.Length && line[i] == '=')
        {
            i++;
            SkipSpaces(line, ref i);
            if (!TryReadValue(line, ref i, out string rawValue))
            {
                error = "变量默认值不是合法的 JSON / 字面量";
                return false;
            }

            try
            {
                using JsonDocument document = JsonDocument.Parse(rawValue);
                def.Default = ValueJsonConverter.FromElement(document.RootElement);
            }
            catch (JsonException ex)
            {
                error = "变量默认值解析失败：" + ex.Message;
                return false;
            }
        }

        while (true)
        {
            SkipSpaces(line, ref i);
            if (i >= line.Length) break;
            if (line[i] != '@')
            {
                error = $"变量里不认识的尾巴：{line[i..]}";
                return false;
            }

            i++;
            int nameStart = i;
            while (i < line.Length && !char.IsWhiteSpace(line[i]) && line[i] != '=') i++;
            string name = line[nameStart..i];
            string? raw = null;
            if (i < line.Length && line[i] == '=')
            {
                i++;
                SkipSpaces(line, ref i);
                if (!TryReadValue(line, ref i, out string value))
                {
                    error = $"变量属性 @{name} 的值不合法";
                    return false;
                }

                raw = value;
            }

            switch (name.ToLowerInvariant())
            {
                case "direction":
                    if (raw == null || !Enum.TryParse(raw.Trim(), true, out VariableDirection direction))
                    {
                        error = "@direction 只认 input / output / local";
                        return false;
                    }
                    def.Direction = direction;
                    break;
                case "label": def.Label = Text(raw ?? "\"\""); break;
                case "description": def.Description = Text(raw ?? "\"\""); break;
                case "options": def.Options = Text(raw ?? "\"\""); break;
                case "multiline": def.MultiLine = raw == null || Flag(raw); break;
                case "required": def.Required = raw == null || Flag(raw); break;
                default:
                    error = $"不认识的变量属性 @{name}（只有 direction / label / description / options / multiLine / required）";
                    return false;
            }
        }

        variable = def;
        return true;
    }

    /// <summary>把 <c>key=value</c> 串读成键值对（值可以是 JSON 字符串 / 数字 / 布尔 / 裸词）。</summary>
    private static bool TryReadAssignments(string text, out List<(string Key, string Raw)> pairs, out string? error)
    {
        pairs = new List<(string, string)>();
        error = null;
        int i = 0;
        while (true)
        {
            SkipSpaces(text, ref i);
            if (i >= text.Length) return true;

            int keyStart = i;
            while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] != '=') i++;
            string key = text[keyStart..i];
            if (key.Length == 0 || i >= text.Length || text[i] != '=')
            {
                error = $"字段「{key}」缺少 =（写成 {key}=值）";
                return false;
            }

            i++;
            SkipSpaces(text, ref i);
            if (!TryReadValue(text, ref i, out string raw))
            {
                error = $"字段「{key}」的值不合法";
                return false;
            }

            pairs.Add((key, raw));
        }
    }

    /// <summary>读一个 JSON 字符串 / 配平括号 / 裸词。</summary>
    private static bool TryReadValue(string s, ref int i, out string raw)
    {
        raw = "";
        if (i >= s.Length) return false;
        int start = i;
        char c = s[i];

        if (c == '"')
        {
            i++;
            while (i < s.Length)
            {
                if (s[i] == '\\') { i += 2; continue; }
                if (s[i] == '"') { i++; break; }
                i++;
            }

            if (i > s.Length || i <= start + 1 || s[i - 1] != '"') return false;
            raw = s[start..i];
            return true;
        }

        if (c is '[' or '{')
        {
            char close = c == '[' ? ']' : '}';
            int depth = 0;
            bool inString = false;
            while (i < s.Length)
            {
                char ch = s[i];
                if (inString)
                {
                    if (ch == '\\') { i += 2; continue; }
                    if (ch == '"') inString = false;
                    i++;
                    continue;
                }

                if (ch == '"') { inString = true; i++; continue; }
                if (ch == c) depth++;
                else if (ch == close)
                {
                    depth--;
                    if (depth == 0)
                    {
                        i++;
                        raw = s[start..i];
                        return true;
                    }
                }
                i++;
            }

            return false;
        }

        while (i < s.Length && !char.IsWhiteSpace(s[i])) i++;
        raw = s[start..i];
        return raw.Length > 0;
    }

    private static void SkipSpaces(string s, ref int i)
    {
        while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
    }

    /// <summary>JSON 字符串或裸词 → 文本。</summary>
    private static string Text(string raw)
    {
        raw = raw.Trim();
        if (raw.Length == 0) return "";
        if (raw[0] == '"')
        {
            try { return JsonSerializer.Deserialize<string>(raw) ?? ""; }
            catch (JsonException) { return raw.Trim('"'); }
        }

        return raw;
    }

    private static bool Flag(string raw) =>
        !string.Equals(raw.Trim(), "false", StringComparison.OrdinalIgnoreCase);

    /// <summary>把 <see cref="StepText"/> 的「第 N 行」换成整份文本里的行号。</summary>
    private static string Offset(string? error, int startLine)
    {
        if (string.IsNullOrEmpty(error) || startLine <= 1) return error ?? "";
        const string prefix = "第 ";
        if (!error.StartsWith(prefix, StringComparison.Ordinal)) return error;
        int end = error.IndexOf(' ', prefix.Length);
        if (end <= prefix.Length) return error;
        string number = error[prefix.Length..end];
        if (!int.TryParse(number, out int line)) return error;
        return $"第 {line + startLine - 1}{error[end..]}";
    }
}
