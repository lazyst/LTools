using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace LTools.Core.Actions;

/// <summary>
/// 步骤的文本形式（DSL）：一行一步、缩进表示子步骤，可以直接复制 / 粘贴，也方便和 AI 往返。
/// </summary>
/// <remarks>
/// <para>
/// 为什么不是 JSON：贴进对话、贴进 issue 时它又长又难读，改一个参数要数括号；而「一行一步 + 缩进」
/// 跟编辑器里看到的形状一样，AI 只要会写 <c>key=value</c> 就能写出一步。
/// </para>
/// <para>格式（<c>#</c> 之前是内容、之后到行尾是注释；写的时候会在行尾带动作单元的中文名）：</para>
/// <code>
/// screen.capture source="screen" -> file=shot            # 截图
/// flow.if left=${count} op="greaterOrEqual" right=1 and left=${count} op="lessOrEqual" right=10   # 如果
/// text operation="trim" text="  hello  "                     # 去空白
/// input operation="sendText" text="hello"                     # 短按 / 发送文本
/// elif left=${mode} op="equals" right="retry" or left=${count} op="greater" right="99"
///   ui.toast text="重试"
/// else
///   ui.toast text="空"
/// flow.repeat times="3"                                  # 重复
///   flow.delay ms="100" @note="等渲染"
/// </code>
/// <para>
/// 参数值：文本写成 JSON 字符串（<c>"a\nb"</c>，换行 / 引号自动转义）、数字与布尔直接写、
/// 列表 / 对象写紧凑 JSON、<c>${名字}</c> 是变量引用；
/// 不带引号的裸词按「数字 → true / false → 文本」依次尝试。
/// </para>
/// <para>
/// 输出写 <c>-&gt; 输出键=变量名</c>，属性写 <c>@note="…"</c> / <c>@disabled</c> /
/// <c>@onFail=continue</c> / <c>@delay=500</c> / <c>@retry=3 @retryDelay=800 @retryOn=notFound,timeout</c>。子步骤靠缩进：循环体与「如果」的真分支各缩进一级，
/// <c>else</c> 与自己那一行对齐（分支为空就不写内容）。
/// </para>
/// <para>
/// 往返（<c>TryParse(Write(x))</c>）保真：动作单元、参数三态、输出映射、五种步骤列表
/// （<c>body</c> / <c>then</c> / <c>elif</c> / <c>else</c> / <c>branches</c>）、
/// 备注 / 跳过 / 失败策略 / 延迟 / 重试。<b>唯一的例外</b>是「未知动作单元带子步骤」——它的
/// <see cref="BodyKind"/> 查不到，只能按循环体（<c>body</c>）猜。
/// </para>
/// </remarks>
public static class StepText
{
    /// <summary>写出来的缩进宽度（解析时不看宽度，只比大小）。</summary>
    public const int IndentSpaces = 2;

    /// <summary><c>else</c> 关键字（「否则」分支的标记行）。</summary>
    public const string ElseKeyword = "else";

    /// <summary><c>elif</c> 关键字：「否则如果」那一支的头。</summary>
    public const string ElifKeyword = "elif";

    /// <summary><c>branch</c> 关键字：并行分支的头（名称 + <c>out.父变量=分支变量</c>）。</summary>
    public const string BranchKeyword = "branch";

    // ============ 写 ============

    /// <summary>
    /// 长文本的参数与文件参数：复制为文本时把文件内容内联进那一行（只影响文本，不改动作）。
    /// </summary>
    private static readonly (string Unit, string Text, string File)[] InlinePairs =
    {
        ("script.action", "source", "sourceFile"),
        ("script.csharp", "code", "codeFile"),
        ("script.python", "code", "codeFile"),
        ("script.powershell", "code", "codeFile"),
        ("script.ahk", "code", "codeFile"),
        ("script.assembly", "code", "codeFile"),
        ("script.dotnet", "code", "file"),
        ("ui.xaml", "xaml", "xamlFile"),
    };

    /// <summary>
    /// 复制为文本时读文件：参数是（动作单元键，路径）。路径的解析规则随单元而定
    /// （<c>script.dotnet</c> 的「文件」相对动作目录，其余相对 <c>files/</c>），所以单元键一起传。
    /// 返回 null = 读不到，保留原路径。
    /// </summary>
    public delegate string? StepFileReader(string unitKey, string path);

    /// <summary>把一串步骤写成文本（每行以 <c>\n</c> 结尾、末尾也有一个；贴进对话或记事本都正常）。</summary>
    public static string Write(IEnumerable<Step> steps) => Write(steps, null, out _);

    /// <summary>
    /// 写成文本，并把引用文件的长文本参数换成文件内容（复制到别处后不断链）。
    /// 文件参数随之去掉：文本里是自足的内联源码，粘贴回来也是一种合法结果。
    /// </summary>
    public static string Write(IEnumerable<Step> steps, StepFileReader? readFile) =>
        Write(steps, readFile, out _);

    /// <summary>同上；<paramref name="inlined"/> 是内联了几个文件（状态栏说明用）。</summary>
    public static string Write(IEnumerable<Step> steps, StepFileReader? readFile, out int inlined)
    {
        var sb = new StringBuilder();
        int count = 0;
        WriteSteps(steps as IReadOnlyList<Step> ?? steps.ToList(), 0, readFile, sb, ref count, null, "/steps", 1);
        inlined = count;
        return sb.ToString();
    }

    /// <summary>
    /// 同 <see cref="Write(IEnumerable{Step})"/>，并把每一步所在的行号交给
    /// <paramref name="lineSink"/>（路径与 <c>StepLocator</c> 一致）；<paramref name="firstLine"/> 是这段文本的第一行在整份文本里的行号。
    /// </summary>
    public static string Write(IEnumerable<Step> steps, Action<string, int> lineSink, int firstLine,
        string pathPrefix = "/steps")
    {
        var sb = new StringBuilder();
        int count = 0;
        WriteSteps(steps as IReadOnlyList<Step> ?? steps.ToList(), 0, null, sb, ref count, lineSink, pathPrefix,
            firstLine);
        return sb.ToString();
    }

    private static int WriteSteps(IReadOnlyList<Step> steps, int indent, StepFileReader? readFile,
        StringBuilder sb, ref int inlined, Action<string, int>? lineSink, string pathPrefix, int line)
    {
        int start = line;
        for (int i = 0; i < steps.Count; i++)
        {
            Step step = steps[i];
            lineSink?.Invoke($"{pathPrefix}/{i}", line);

            sb.Append(' ', indent);
            WriteHead(step, sb, comment: true, InlineOf(step, readFile, ref inlined));
            sb.Append('\n');
            line++;

            line += WriteSteps(step.Body, indent + IndentSpaces, readFile, sb, ref inlined, lineSink,
                $"{pathPrefix}/{i}/body", line);
            line += WriteSteps(step.Then, indent + IndentSpaces, readFile, sb, ref inlined, lineSink,
                $"{pathPrefix}/{i}/then", line);
            for (int b = 0; b < step.Elif.Count; b++)
            {
                sb.Append(' ', indent).Append(ElifKeyword);
                WriteConditions(step.Elif[b].When, sb);
                sb.Append('\n');
                line++;
                line += WriteSteps(step.Elif[b].Steps, indent + IndentSpaces, readFile, sb, ref inlined, lineSink,
                    $"{pathPrefix}/{i}/elif{b + 1}", line);
            }
            if (step.Else.Count > 0)
            {
                sb.Append(' ', indent).Append(ElseKeyword).Append('\n');
                line++;
                line += WriteSteps(step.Else, indent + IndentSpaces, readFile, sb, ref inlined, lineSink,
                    $"{pathPrefix}/{i}/else", line);
            }
            for (int b = 0; b < step.Branches.Count; b++)
            {
                ParallelBranch branch = step.Branches[b];
                sb.Append(' ', indent + IndentSpaces).Append(BranchKeyword);
                if (!string.IsNullOrEmpty(branch.Name))
                {
                    sb.Append(' ');
                    WriteLiteral(Value.FromText(branch.Name), sb);
                }
                foreach (var pair in branch.Out.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    // 空父变量 / 空分支变量都不写：写出来是 `out.k=`，再解析会当成语法错误，文本往返就断了。
                    string parent = (pair.Key ?? "").Trim();
                    string source = (pair.Value ?? "").Trim();
                    if (parent.Length == 0 || source.Length == 0) continue;
                    sb.Append(" out.").Append(parent).Append('=').Append(source);
                }
                sb.Append('\n');
                line++;
                line += WriteSteps(branch.Steps, indent + IndentSpaces * 2, readFile, sb, ref inlined, lineSink,
                    $"{pathPrefix}/{i}/branches/{b + 1}", line);
            }
        }

        return line - start;
    }

    /// <summary>
    /// 这一个步骤要做哪些参数替换：值 = 新的参数，null = 去掉（文件参数）。
    /// 只认字面量路径；变量 / <c>${…}</c> 路径留给原样写出。
    /// </summary>
    private static Dictionary<string, StepArg?>? InlineOf(Step step, StepFileReader? readFile, ref int inlined)
    {
        if (readFile == null) return null;

        Dictionary<string, StepArg?>? replace = null;
        foreach (var (unit, textKey, fileKey) in InlinePairs)
        {
            if (!string.Equals(step.Unit, unit, StringComparison.OrdinalIgnoreCase)) continue;
            if (!step.In.TryGetValue(fileKey, out StepArg? arg) || arg.Kind != StepArgKind.literal) continue;

            string path = arg.Literal.AsText().Trim();
            if (path.Length == 0 || path.Contains("${", StringComparison.Ordinal)) continue;

            string? content = readFile(step.Unit, path);
            if (content == null) continue;

            replace ??= new Dictionary<string, StepArg?>(StringComparer.OrdinalIgnoreCase);
            replace[textKey] = StepArg.FromText(content);
            replace[fileKey] = null;
            inlined++;
        }

        return replace;
    }

    /// <summary>一行里的「单元 + 参数 + 条件 + 输出 + 属性」。</summary>
    private static void WriteHead(Step step, StringBuilder sb, bool comment,
        Dictionary<string, StepArg?>? replace)
    {
        sb.Append(step.Unit.Length == 0 ? "?" : step.Unit);
        WriteArgs(OrderedArgs(step, replace), sb);

        UnitSpec? spec = null;
        if (StepRegistry.Default.TryGet(step.Unit, out var unit)) spec = unit.Spec;
        if (spec?.Conditioned == true) WriteConditions(step.When, sb);

        List<string> outs = step.Out.Where(p => p.Key.Length > 0 && p.Value.Length > 0)
            .Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal).ToList();
        if (outs.Count > 0)
        {
            sb.Append(" -> ");
            for (int n = 0; n < outs.Count; n++)
            {
                if (n > 0) sb.Append(' ');
                sb.Append(outs[n]).Append('=').Append(step.Out[outs[n]]);
            }
        }

        if (!string.IsNullOrEmpty(step.Note))
        {
            sb.Append(" @note=");
            WriteLiteral(Value.FromText(step.Note), sb);
        }
        if (step.OnFail is { } onFail)
            sb.Append(" @onFail=").Append(onFail);
        if (step.DelayMs is { } delayMs)
            sb.Append(" @delay=").Append(delayMs.ToString(CultureInfo.InvariantCulture));
        if (step.Retry is { } retry)
            sb.Append(" @retry=").Append(retry.ToString(CultureInfo.InvariantCulture));
        if (step.RetryDelayMs is { } retryDelayMs)
            sb.Append(" @retryDelay=").Append(retryDelayMs.ToString(CultureInfo.InvariantCulture));
        if (!string.IsNullOrEmpty(step.RetryOn))
            sb.Append(" @retryOn=").Append(ActionErrors.Normalize(step.RetryOn));
        if (step.Disabled) sb.Append(" @disabled");

        if (comment && spec != null) sb.Append("   # ").Append(spec.Name);
    }

    /// <summary>
    /// 参数按动作单元声明的顺序写（和参数表单一致），声明之外的键（动态输入 / 未知单元）
    /// 排在后面按名字排序——这样同样的步骤每次写出来的文本都一样。
    /// </summary>
    private static IEnumerable<(string Key, StepArg Arg)> OrderedArgs(Step step,
        Dictionary<string, StepArg?>? replace = null)
    {
        var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (StepRegistry.Default.TryGet(step.Unit, out var unit))
        {
            foreach (InputSpec input in unit.Spec.Inputs)
            {
                bool present = step.In.TryGetValue(input.Key, out StepArg? got);
                if (present) written.Add(input.Key);

                if (replace != null && replace.TryGetValue(input.Key, out StepArg? swapped))
                {
                    // null = 内联时去掉的文件参数；有值 = 换成文件内容。
                    if (swapped != null) yield return (input.Key, swapped);
                    continue;
                }

                if (got == null) continue;
                yield return (input.Key, got);
            }
        }

        foreach (var pair in step.In.Where(p => !written.Contains(p.Key))
                     .OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (replace != null && replace.TryGetValue(pair.Key, out StepArg? swapped))
            {
                if (swapped == null) continue;
                yield return (pair.Key, swapped);
                continue;
            }
            yield return (pair.Key, pair.Value);
        }
    }

    /// <summary>把一组参数按 <c> key=值</c> 写进一行。</summary>
    private static void WriteArgs(IEnumerable<(string Key, StepArg Arg)> args, StringBuilder sb)
    {
        foreach (var (key, arg) in args)
        {
            sb.Append(' ').Append(key).Append('=');
            WriteArg(arg, sb);
        }
    }

    /// <summary>
    /// 条件组写成 <c> left=… op=… right=… and left=… op=…</c>：一行只出现一种连接词
    /// （<c>and</c> = 全部满足、<c>or</c> = 任一满足），混着写请拆成嵌套的「如果」。
    /// </summary>
    private static void WriteConditions(ConditionSet set, StringBuilder sb)
    {
        string join = set.Match == ConditionMatch.any ? " or " : " and ";
        for (int i = 0; i < set.Rows.Count; i++)
        {
            if (i > 0) sb.Append(join);
            else sb.Append(' ');

            ConditionRow row = set.Rows[i];
            sb.Append("left=");
            WriteArg(row.Left ?? StepArg.FromText(""), sb);
            sb.Append(" op=");
            WriteArg(StepArg.FromText(row.Op ?? ""), sb);
            if (row.Right != null && !row.Right.IsEmpty)
            {
                sb.Append(" right=");
                WriteArg(row.Right, sb);
            }
            if (row.Negate) sb.Append(" negate=true");
        }
    }

    private static void WriteArg(StepArg arg, StringBuilder sb)
    {
        switch (arg.Kind)
        {
            case StepArgKind.variable:
                sb.Append("${").Append(arg.VariablePath).Append('}');
                break;

            default:
                WriteLiteral(arg.Literal, sb);
                break;
        }
    }

    private static void WriteLiteral(Value value, StringBuilder sb) => sb.Append(JsonOf(value));

    /// <summary>值的 JSON 文本（紧凑、不转义中文；文本带引号，数字 / 布尔裸写）。</summary>
    private static string JsonOf(Value value)
    {
        var buffer = new ArrayBufferWriter<byte>(64);
        using (var writer = new Utf8JsonWriter(buffer,
                   new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            ValueJsonConverter.WriteElement(writer, value);
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    // ============ 读 ============

    /// <summary>
    /// 解析文本形式的步骤。失败时 <paramref name="error"/> 里是「第 N 行：…」。
    /// </summary>
    /// <remarks>
    /// 宽容度：公共缩进会被整体去掉（从对话里贴过来时前面常带空格）、空行与注释行忽略、
    /// 参数 / 输出 / 属性的先后顺序不限（<c>-&gt;</c> 之后的 <c>key=值</c> 都算输出）。
    /// </remarks>
    public static bool TryParse(string? text, out List<Step> steps, out string? error)
    {
        steps = new List<Step>();
        error = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            error = "没有步骤文本";
            return false;
        }

        List<(int No, int Indent, string Body)> lines = SplitLines(text);
        if (lines.Count == 0)
        {
            error = "没有步骤文本（只有空行或注释）";
            return false;
        }

        // 公共缩进去掉：第一行可能不是最左边那一行（从对话里贴过来的常见形状）
        int dedent = lines.Min(l => l.Indent);
        if (dedent > 0)
            lines = lines.Select(l => (l.No, l.Indent - dedent, l.Body)).ToList();

        var stack = new List<Frame> { new(ownerIndent: -1, steps, owner: null) { ItemIndent = 0 } };
        int lastLine = -1;
        Step? lastStep = null;

        foreach (var (no, indent, body) in lines)
        {
            if (TryKeyword(body, ElifKeyword, out string elifArgs))
            {
                while (stack.Count > 1 && stack[^1].OwnerIndent > indent) stack.RemoveAt(stack.Count - 1);

                Frame frame = stack[^1];
                if (frame.Owner == null || frame.OwnerIndent != indent)
                {
                    error = $"第 {no} 行：{ElifKeyword} 前面没有它对应的「如果」";
                    return false;
                }

                BodyKind? elifKind = SpecOf(frame.Owner)?.Body;
                if (elifKind != null && elifKind != BodyKind.thenElse)
                {
                    error = $"第 {no} 行：「{frame.Owner.Unit}」没有「否则如果」分支（只有「如果」有）";
                    return false;
                }
                if (frame.ElseSeen)
                {
                    error = $"第 {no} 行：{ElifKeyword} 不能写在 {ElseKeyword} 之后";
                    return false;
                }

                if (!TryParseConditionSet(elifArgs, out ConditionSet when, out string? conditionError))
                {
                    error = $"第 {no} 行：{conditionError}";
                    return false;
                }

                var branch = new Branch();
                branch.When.CopyFrom(when);
                frame.Owner.Elif.Add(branch);

                stack[^1] = new Frame(indent, branch.Steps, frame.Owner) { ElseSeen = frame.ElseSeen };
                lastStep = null;
                continue;
            }

            if (body.Equals(ElseKeyword, StringComparison.OrdinalIgnoreCase))
            {
                while (stack.Count > 1 && stack[^1].OwnerIndent > indent) stack.RemoveAt(stack.Count - 1);

                Frame frame = stack[^1];
                if (frame.Owner == null || frame.OwnerIndent != indent)
                {
                    error = $"第 {no} 行：{ElseKeyword} 前面没有它对应的「如果」";
                    return false;
                }

                BodyKind? kind = SpecOf(frame.Owner)?.Body;
                if (kind != null && kind != BodyKind.thenElse)
                {
                    error = $"第 {no} 行：「{frame.Owner.Unit}」没有「否则」分支（只有「如果」有）";
                    return false;
                }
                if (frame.ElseSeen)
                {
                    error = $"第 {no} 行：同一个「如果」出现了两个 {ElseKeyword}";
                    return false;
                }

                stack[^1] = new Frame(indent, frame.Owner.Else, frame.Owner) { ElseSeen = true };
                lastStep = null;
                continue;
            }

            if (TryKeyword(body, BranchKeyword, out string branchArgs))
            {
                while (stack.Count > 1 && stack[^1].OwnerIndent > indent) stack.RemoveAt(stack.Count - 1);

                Frame frame = stack[^1];
                if (frame.Owner == null)
                {
                    error = $"第 {no} 行：{BranchKeyword} 前面没有对应的「并行」步骤";
                    return false;
                }

                BodyKind? branchKind = SpecOf(frame.Owner)?.Body;
                if (branchKind != BodyKind.branches)
                {
                    error = $"第 {no} 行：「{frame.Owner.Unit}」没有并行分支（只有「并行」能写 {BranchKeyword}）";
                    return false;
                }

                if (frame.IsParallel)
                {
                    if (indent <= frame.OwnerIndent)
                    {
                        error = $"第 {no} 行：{BranchKeyword} 要缩进在「并行」步骤下面";
                        return false;
                    }
                }
                else if (frame.OwnerIndent != indent)
                {
                    error = $"第 {no} 行：{BranchKeyword} 要和上一支对齐";
                    return false;
                }

                if (!TryParseBranchHead(branchArgs, out ParallelBranch branch, out string? branchError))
                {
                    error = $"第 {no} 行：{branchError}";
                    return false;
                }

                frame.Owner.Branches.Add(branch);
                stack[^1] = new Frame(indent, branch.Steps, frame.Owner) { ElseSeen = frame.ElseSeen };
                lastStep = null;
                continue;
            }

            while (stack.Count > 1)
            {
                Frame top = stack[^1];
                bool outside = top.ItemIndent >= 0 ? indent < top.ItemIndent : indent <= top.OwnerIndent;
                if (!outside) break;
                stack.RemoveAt(stack.Count - 1);
            }

            Frame target = stack[^1];
            if (target.IsParallel)
            {
                error = $"第 {no} 行：「{target.Owner?.Unit}」的子步骤要先写 branch（每支一行 branch 名称 out.父变量=分支变量）";
                return false;
            }
            if (target.ItemIndent < 0) target.ItemIndent = indent;
            else if (indent > target.ItemIndent)
            {
                string previous = lastStep == null
                    ? "上一行"
                    : $"第 {lastLine} 行「{Title(lastStep)}」";
                error = $"第 {no} 行：缩进比 {previous} 深，但那一步不能带子步骤（只有「如果」、循环和「步骤组」能带）";
                return false;
            }

            if (!TryParseStep(body, out Step step, out string? lineError))
            {
                error = $"第 {no} 行：{lineError}";
                return false;
            }

            target.Items.Add(step);
            lastStep = step;
            lastLine = no;

            // 能带子步骤的单元压一帧：下一行的缩进比它深就是它的孩子。
            // 未知单元只能按循环体猜（写的时候也是一样：Body / Then / Else 原样缩进）。
            BodyKind? children = SpecOf(step)?.Body;
            if (children == BodyKind.thenElse) stack.Add(new Frame(indent, step.Then, step));
            else if (children == BodyKind.branches)
                stack.Add(new Frame(indent, new List<Step>(), step) { IsParallel = true });
            else if (children is BodyKind.body or BodyKind.group or null)
                stack.Add(new Frame(indent, step.Body, step));
        }

        return true;
    }

    private static List<(int No, int Indent, string Body)> SplitLines(string text)
    {
        string[] raw = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var lines = new List<(int No, int Indent, string Body)>(raw.Length);

        for (int n = 0; n < raw.Length; n++)
        {
            string line = StripComment(raw[n]).TrimEnd();
            if (line.Trim().Length == 0) continue;

            int indent = 0;
            int i = 0;
            for (; i < line.Length; i++)
            {
                if (line[i] == ' ') indent++;
                else if (line[i] == '\t') indent += 4;
                else break;
            }

            lines.Add((n + 1, indent, line[Math.Min(i, line.Length)..]));
        }

        return lines;
    }

    /// <summary>去掉行尾注释。<c>#</c> 只有在行首或空白后面才算注释（别把 <c>a#b</c> 这种值切了）。</summary>
    private static string StripComment(string line)
    {
        bool inString = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (inString)
            {
                if (c == '\\') { i++; continue; }
                if (c == '"') inString = false;
                continue;
            }

            if (c == '"') { inString = true; continue; }
            if (c == '#' && (i == 0 || char.IsWhiteSpace(line[i - 1]))) return line[..i];
        }
        return line;
    }

    private static bool TryParseStep(string body, out Step step, out string? error)
    {
        step = new Step();
        error = null;

        int i = 0;
        string unit = ReadToken(body, ref i);
        if (unit.Length == 0)
        {
            error = "缺少动作单元（一行要先写单元键，如 input）";
            return false;
        }
        if (unit.Contains('='))
        {
            error = $"「{unit}」不是动作单元：一行要先写单元键，再写 key=值";
            return false;
        }
        step.Unit = unit;

        bool conditioned = StepRegistry.Default.TryGet(unit, out var unitSpec) && unitSpec.Spec.Conditioned;

        bool inOutputs = false;
        var row = new ConditionRow();
        bool rowOpen = false;
        string? join = null;

        while (true)
        {
            SkipSpaces(body, ref i);
            if (i >= body.Length) break;

            if (body[i] == '@')
            {
                if (!TryReadFlag(step, body, ref i, out error)) return false;
                continue;
            }

            if (body[i] == '-' && i + 1 < body.Length && body[i + 1] == '>')
            {
                i += 2;
                inOutputs = true;
                continue;
            }

            if (inOutputs)
            {
                if (!TryReadOutput(step, body, ref i, out error)) return false;
                continue;
            }

            // 条件组的连接词：and = 全部满足、or = 任一满足（同一行只允许一种）
            if (conditioned && TryReadJoin(body, ref i, out string separator))
            {
                if (!rowOpen)
                {
                    error = "条件连接词 and / or 前面没有条件";
                    return false;
                }
                if (join == null) join = separator;
                else if (!string.Equals(join, separator, StringComparison.Ordinal))
                {
                    error = "同一行条件只能全用 and 或者全用 or，混用请拆成嵌套的「如果」";
                    return false;
                }

                step.When.Rows.Add(row);
                row = new ConditionRow();
                rowOpen = false;
                continue;
            }

            if (!TryReadParam(step, body, ref i, out string key, out error)) return false;

            // 条件键从参数里拿走：条件不是步骤参数，不进 in
            if (!conditioned || !IsConditionKey(key)) continue;

            StepArg arg = step.In[key];
            step.In.Remove(key);
            if (!ApplyConditionKey(row, key, arg, out error)) return false;
            rowOpen = true;
        }

        if (conditioned)
        {
            if (rowOpen) step.When.Rows.Add(row);
            if (join == "or") step.When.Match = ConditionMatch.any;
        }

        return true;
    }

    private static bool IsConditionKey(string key) =>
        key.Equals("left", StringComparison.OrdinalIgnoreCase)
        || key.Equals("op", StringComparison.OrdinalIgnoreCase)
        || key.Equals("right", StringComparison.OrdinalIgnoreCase)
        || key.Equals("negate", StringComparison.OrdinalIgnoreCase);

    private static bool ApplyConditionKey(ConditionRow row, string key, StepArg arg, out string? error)
    {
        error = null;
        switch (key.ToLowerInvariant())
        {
            case "left":
                row.Left = arg;
                return true;

            case "right":
                row.Right = arg;
                return true;

            case "op":
                if (arg.Kind != StepArgKind.literal)
                {
                    error = "比较方式只能是固定值（不能是变量）";
                    return false;
                }
                row.Op = arg.Literal.AsText().Trim();
                return true;

            default:   // negate
                if (arg.Kind != StepArgKind.literal)
                {
                    error = "「negate」只能是 true / false";
                    return false;
                }
                try
                {
                    row.Negate = arg.Literal.AsBool();
                    return true;
                }
                catch (ActionException ex)
                {
                    error = ex.Message;
                    return false;
                }
        }
    }

    /// <summary>行首是不是条件连接词（<c>and</c> / <c>or</c>）；是就吃掉它。</summary>
    private static bool TryReadJoin(string body, ref int i, out string join)
    {
        join = "";
        if (i >= body.Length) return false;

        bool isAnd = body.AsSpan(i).StartsWith("and", StringComparison.OrdinalIgnoreCase);
        bool isOr = body.AsSpan(i).StartsWith("or", StringComparison.OrdinalIgnoreCase);
        if (!isAnd && !isOr) return false;

        int length = isAnd ? 3 : 2;
        if (i + length > body.Length) return false;
        if (i + length < body.Length && !char.IsWhiteSpace(body[i + length])) return false;

        join = isAnd ? "and" : "or";
        i += length;
        return true;
    }

    /// <summary>行首是不是某个关键字（后面要么结束、要么空白）；是就给出后面的内容。</summary>
    private static bool TryKeyword(string body, string keyword, out string rest)
    {
        rest = "";
        if (!body.StartsWith(keyword, StringComparison.OrdinalIgnoreCase)) return false;
        if (body.Length == keyword.Length) return true;
        if (!char.IsWhiteSpace(body[keyword.Length])) return false;
        rest = body[keyword.Length..].Trim();
        return true;
    }

    /// <summary>解析 <c>branch</c> 头：JSON 字符串名称（或裸词）+ 若干 <c>out.父变量=分支变量</c>。</summary>
    private static bool TryParseBranchHead(string text, out ParallelBranch branch, out string? error)
    {
        branch = new ParallelBranch();
        error = null;

        int i = 0;
        SkipSpaces(text, ref i);
        if (i < text.Length)
        {
            if (text[i] == '"')
            {
                if (!TryReadJsonString(text, ref i, out string name))
                {
                    error = "分支名不是合法的 JSON 字符串";
                    return false;
                }
                branch.Name = name;
            }
            else
            {
                // 裸词名称；`out.父变量=分支变量` 不是名称（未命名分支带 out 时接着往下读）。
                int start = i;
                string token = ReadToken(text, ref i);
                if (token.StartsWith("out.", StringComparison.OrdinalIgnoreCase)) i = start;
                else branch.Name = token;
            }
        }

        while (true)
        {
            SkipSpaces(text, ref i);
            if (i >= text.Length) break;

            string token = ReadToken(text, ref i);
            if (!token.StartsWith("out.", StringComparison.OrdinalIgnoreCase))
            {
                error = $"分支头只认 out.父变量=分支变量（不认识「{token}」）";
                return false;
            }

            string pair = token[4..];
            int eq = pair.IndexOf('=');
            if (eq <= 0 || eq == pair.Length - 1 || pair.IndexOf('=', eq + 1) >= 0
                || pair.Contains("->", StringComparison.Ordinal)
                || pair.Contains("→", StringComparison.Ordinal))
            {
                error = "分支输出要写成 out.父变量=分支变量";
                return false;
            }

            branch.Out[pair[..eq]] = pair[(eq + 1)..];
        }

        return true;
    }

    /// <summary>
    /// 解析「如果」/「否则如果」那一行的条件组（<c>left=… op=… right=… and …</c>），语法与步骤参数一致。
    /// </summary>
    private static bool TryParseConditionSet(string text, out ConditionSet set, out string? error)
    {
        set = new ConditionSet();
        error = null;

        var scratch = new Step();
        var row = new ConditionRow();
        bool rowOpen = false;
        string? join = null;

        int i = 0;
        while (true)
        {
            SkipSpaces(text, ref i);
            if (i >= text.Length) break;

            if (TryReadJoin(text, ref i, out string separator))
            {
                if (!rowOpen)
                {
                    error = "条件连接词 and / or 前面没有条件";
                    return false;
                }
                if (join == null) join = separator;
                else if (!string.Equals(join, separator, StringComparison.Ordinal))
                {
                    error = "同一行条件只能全用 and 或者全用 or，混用请拆成嵌套的「如果」";
                    return false;
                }

                set.Rows.Add(row);
                row = new ConditionRow();
                rowOpen = false;
                continue;
            }

            if (!TryReadParam(scratch, text, ref i, out string key, out error)) return false;
            if (!IsConditionKey(key))
            {
                error = $"「elif」只带条件，没有参数「{key}」";
                return false;
            }

            StepArg arg = scratch.In[key];
            scratch.In.Remove(key);
            if (!ApplyConditionKey(row, key, arg, out error)) return false;
            rowOpen = true;
        }

        if (rowOpen) set.Rows.Add(row);
        if (join == "or") set.Match = ConditionMatch.any;
        return true;
    }

    private static bool TryReadParam(Step step, string body, ref int i, out string key, out string? error)
    {
        error = null;
        key = ReadUntil(body, ref i, '=');
        if (key.Length == 0)
        {
            error = "参数缺少名字";
            return false;
        }
        if (i >= body.Length || body[i] != '=')
        {
            error = $"参数「{key}」缺少 =（写成 {key}=值）";
            return false;
        }
        i++;

        if (step.In.ContainsKey(key))
        {
            error = $"参数「{key}」写了两次";
            return false;
        }

        if (!TryReadArg(body, ref i, out StepArg? arg, out error)) return false;
        step.In[key] = arg!;
        return true;
    }

    private static bool TryReadOutput(Step step, string body, ref int i, out string? error)
    {
        error = null;
        string key = ReadUntil(body, ref i, '=');
        if (key.Length == 0)
        {
            error = "输出缺少键（写成 -> 输出键=变量名）";
            return false;
        }
        if (i >= body.Length || body[i] != '=')
        {
            error = $"输出「{key}」缺少 =（写成 -> {key}=变量名）";
            return false;
        }
        i++;

        string variable = ReadToken(body, ref i);
        if (variable.Length == 0)
        {
            error = $"输出「{key}」没写变量名";
            return false;
        }

        step.Out[key] = variable;
        return true;
    }

    private static bool TryReadFlag(Step step, string body, ref int i, out string? error)
    {
        error = null;
        i++;   // '@'
        string name = ReadUntil(body, ref i, '=');

        string value = "";
        bool hasValue = i < body.Length && body[i] == '=';
        if (hasValue)
        {
            i++;
            if (!TryReadArg(body, ref i, out StepArg? arg, out error)) return false;
            if (arg!.Kind != StepArgKind.literal)
            {
                error = $"属性「@{name}」只能是字面量";
                return false;
            }
            value = arg.Literal.AsText();
        }

        switch (name.ToLowerInvariant())
        {
            case "disabled":
                if (hasValue)
                {
                    error = "@disabled 不写值（写了就是跳过这一步）";
                    return false;
                }
                step.Disabled = true;
                return true;

            case "note":
                if (!hasValue)
                {
                    error = "备注要写成 @note=\"…\"";
                    return false;
                }
                step.Note = value;
                return true;

            case "onfail":
                if (!hasValue)
                {
                    error = "失败策略要写成 @onFail=continue（或 stop）";
                    return false;
                }
                switch (value.Trim().ToLowerInvariant())
                {
                    case "continue":
                    case "continueall":
                        step.OnFail = FailMode.@continue;
                        return true;
                    case "stop":
                        step.OnFail = FailMode.stop;
                        return true;
                    default:
                        error = $"@onFail 只认 continue / stop（写的是「{value}」）";
                        return false;
                }

            case "delay":
                if (!hasValue)
                {
                    error = "延迟要写成 @delay=毫秒";
                    return false;
                }
                if (!int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int delay)
                    || delay < 0)
                {
                    error = $"@delay 要写非负整数毫秒（写的是「{value}」）";
                    return false;
                }
                step.DelayMs = delay;
                return true;

            case "retry":
                if (!hasValue)
                {
                    error = "重试要写成 @retry=次数";
                    return false;
                }
                if (!int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int retry))
                {
                    error = $"@retry 要写整数（写的是「{value}」）";
                    return false;
                }
                step.Retry = retry;
                return true;

            case "retrydelay":
                if (!hasValue)
                {
                    error = "重试间隔要写成 @retryDelay=毫秒";
                    return false;
                }
                if (!int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int retryDelay))
                {
                    error = $"@retryDelay 要写整数毫秒（写的是「{value}」）";
                    return false;
                }
                step.RetryDelayMs = retryDelay;
                return true;

            case "retryon":
                if (!hasValue)
                {
                    error = "重试条件要写成 @retryOn=notFound,timeout";
                    return false;
                }
                if (!ActionErrors.TryParse(value, out _))
                {
                    error = $"@retryOn 只认 {string.Join(" / ", ActionErrors.Keys)}（用逗号分隔，写的是「{value}」）";
                    return false;
                }
                step.RetryOn = ActionErrors.Normalize(value) is { Length: > 0 } normalized ? normalized : null;
                return true;

            default:
                error = $"不认识的属性 @{name}（只有 note / disabled / onFail / delay / retry / retryDelay / retryOn）";
                return false;
        }
    }

    /// <summary>读一个参数值（字面量 / 变量）。</summary>
    private static bool TryReadArg(string body, ref int i, out StepArg? arg, out string? error)
    {
        arg = null;
        error = null;

        if (i >= body.Length || char.IsWhiteSpace(body[i]))
        {
            arg = StepArg.FromText("");
            return true;
        }

        char c = body[i];

        if (c == '"')
        {
            if (!TryReadJsonString(body, ref i, out string text))
            {
                error = "字符串写法无效（缺少收尾的引号，或转义不对）";
                return false;
            }
            arg = StepArg.FromText(text);
            return true;
        }

        if (c == '$' && i + 1 < body.Length && body[i + 1] == '{')
        {
            int close = body.IndexOf('}', i + 2);
            if (close < 0)
            {
                error = "变量引用缺少 }（写成 ${名字}）";
                return false;
            }
            string path = body[(i + 2)..close].Trim();
            i = close + 1;
            if (path.Length == 0)
            {
                error = "变量引用里没写名字";
                return false;
            }
            arg = StepArg.FromVar(path);
            return true;
        }

        if (c is '[' or '{')
        {
            if (!TryReadBalanced(body, ref i, out string chunk))
            {
                error = "列表 / 对象没有收尾的括号";
                return false;
            }
            try
            {
                using var doc = JsonDocument.Parse(chunk);
                arg = StepArg.FromValue(ValueJsonConverter.FromElement(doc.RootElement));
                return true;
            }
            catch (JsonException ex)
            {
                error = "列表 / 对象的 JSON 写法无效：" + ex.Message;
                return false;
            }
        }

        arg = ArgFromBare(ReadToken(body, ref i));
        return true;
    }

    private static StepArg ArgFromBare(string token)
    {
        if (token.Length == 0) return StepArg.FromText("");
        if (token == "true") return StepArg.FromBool(true);
        if (token == "false") return StepArg.FromBool(false);
        if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double number))
            return StepArg.FromNumber(number);
        return StepArg.FromText(token);
    }

    // ============ 小工具 ============

    private static bool TryReadJsonString(string s, ref int i, out string value)
    {
        value = "";
        int start = i;   // 指向开头引号
        i++;
        while (i < s.Length)
        {
            char c = s[i];
            if (c == '\\') { i += 2; continue; }
            if (c == '"') { i++; break; }
            i++;
        }

        int end = Math.Min(i, s.Length);
        if (end - start < 2 || s[end - 1] != '"') return false;

        try
        {
            value = JsonSerializer.Deserialize<string>(s[start..end]) ?? "";
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>读一段配平的 JSON（<c>[...]</c> 或 <c>{...}</c>，引号里的括号不算）。</summary>
    private static bool TryReadBalanced(string s, ref int i, out string chunk)
    {
        char open = s[i];
        char close = open == '[' ? ']' : '}';
        int depth = 0;
        int start = i;
        bool inString = false;

        while (i < s.Length)
        {
            char c = s[i];
            if (inString)
            {
                if (c == '\\') { i += 2; continue; }
                if (c == '"') inString = false;
                i++;
                continue;
            }

            if (c == '"') { inString = true; i++; continue; }
            if (c == open) depth++;
            else if (c == close)
            {
                depth--;
                if (depth == 0)
                {
                    i++;
                    chunk = s[start..i];
                    return true;
                }
            }
            i++;
        }

        chunk = "";
        return false;
    }

    private static void SkipSpaces(string s, ref int i)
    {
        while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
    }

    /// <summary>读到空白为止。</summary>
    private static string ReadToken(string s, ref int i)
    {
        int start = i;
        while (i < s.Length && !char.IsWhiteSpace(s[i])) i++;
        return s[start..i];
    }

    /// <summary>读到空白或 <paramref name="stop"/> 为止（不消费停下的那个字符）。</summary>
    private static string ReadUntil(string s, ref int i, char stop)
    {
        int start = i;
        while (i < s.Length && !char.IsWhiteSpace(s[i]) && s[i] != stop) i++;
        return s[start..i];
    }

    private static UnitSpec? SpecOf(Step step) =>
        StepRegistry.Default.TryGet(step.Unit, out var unit) ? unit.Spec : null;

    private static string Title(Step step) =>
        StepRegistry.Default.TryGet(step.Unit, out var unit) ? unit.Spec.Name : step.Unit;

    /// <summary>解析时的一层容器：现在往哪个列表里加步骤。</summary>
    private sealed class Frame
    {
        public Frame(int ownerIndent, List<Step> items, Step? owner)
        {
            OwnerIndent = ownerIndent;
            Items = items;
            Owner = owner;
        }

        /// <summary>容器里步骤的缩进（-1 = 还没见到第一行）。</summary>
        public int ItemIndent { get; set; } = -1;

        /// <summary>有这一层的那个步骤的缩进（<c>else</c> 靠它对齐）。</summary>
        public int OwnerIndent { get; }

        public List<Step> Items { get; }

        public Step? Owner { get; }

        /// <summary>这一层是不是已经切过 <c>else</c>（同一个如果只能有一个）。</summary>
        public bool ElseSeen { get; init; }

        /// <summary>这是并行步骤的分支容器：里面必须先写 <c>branch</c>，不能直接放步骤。</summary>
        public bool IsParallel { get; init; }
    }
}
