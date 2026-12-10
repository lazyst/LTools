using LTools.Core.Actions;
using LTools.Features.Units.Files;

namespace LTools.Core.Ai;

/// <summary>
/// 只读动作单元的直接执行（MCP <c>ltools_probe</c>）：给 agent 在写步骤之前拿真实结果。
/// </summary>
/// <remarks>
/// <para>
/// 白名单是**人工维护**的。`UnitKind.pure` 只表示「可以内联在参数 / 条件里」，并不等于无副作用：
/// <c>app.process</c> 带 kill、<c>screen.capture</c> 写 png、<c>text.encode</c> 写文件、
/// <c>file.selection</c> 会发 Ctrl+C。所以不能按 Kind 批量放行。
/// </para>
/// <para>
/// 执行走 <see cref="ActionEngine.RunUnit"/>，与 <c>script.csharp</c> 里的 <c>lt.Actions.RunStep</c> 同一条路径：
/// 默认值 / 类型转换 / 输出清零 / 步数预算都由引擎统一处理。失败会包成
/// <see cref="StepFailureException"/>，这里必须自己翻译成 MCP 错误码，不能落到通用
/// <c>internal_error</c>（那会把可预期的「文件不存在」写进错误日志）。
/// </para>
/// <para>
/// 超时用 <see cref="CancellationTokenSource"/>：它只能打断 `ctx.Wait` 这类等待循环，
/// 打断不了已经进入的 <c>file.read</c> / OCR / UIA 调用；上限护栏必须放在调用之前。
/// </para>
/// </remarks>
internal static class AiProbe
{
    private const int DefaultTimeoutMs = 20_000;
    private const int MaxTimeoutMs = 120_000;
    private const int MaxTextChars = 20_000;
    private const int MaxListItems = 500;
    private const long MaxReadBytes = 8L * 1024 * 1024;
    private const int DefaultListLimit = 200;
    private const int MaxListLimit = 2_000;

    /// <summary>可以安全直接执行的单元：只读、不写文件、不注入键鼠、不发网络、不等人。</summary>
    internal static readonly IReadOnlySet<string> Keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "data.calc", "data.json", "data.jsonEncode", "data.list", "ltools.noteRead",
        "data.number", "data.random", "data.time",
        "crypto.encrypt", "crypto.decrypt",
        "text.hash", "text.process", "text.regex",
        "file.exists", "file.list", "file.read", "file.hash", "file.folderPath",
        "file.tempPath", "file.explorerPath",
        "path.parts",
        "image.info", "image.qrcodeRead",
        "screen.ocr", "screen.findImage", "screen.findText", "screen.pixel", "screen.table",
        "web.html",
        "window.find", "window.foreground",
        "input.cursor",
    };

    public static bool IsProbeable(string? key) =>
        !string.IsNullOrWhiteSpace(key) && Keys.Contains(key!.Trim());

    /// <summary>
    /// 执行一个白名单单元，返回它声明的全部输出（已按回执上限截断）。
    /// </summary>
    /// <param name="key">动作单元键（大小写不敏感）。</param>
    /// <param name="inputs">参数，按单元声明的输入键。</param>
    /// <param name="resourceRoot">草稿 <c>files/</c>（只影响图片类单元的相对路径）。</param>
    /// <param name="timeoutMs">等待类单元的总预算；≤ 0 用默认值。</param>
    public static Dictionary<string, object?> Run(string key, IReadOnlyDictionary<string, Value> inputs,
        string? resourceRoot, int timeoutMs)
    {
        key = (key ?? "").Trim();
        if (!StepRegistry.Default.TryGet(key, out IStepUnit unit))
            throw new AiToolException("unknown_unit", $"未知的动作单元：{key}（先用 ltools_units_list 查）");

        if (!IsProbeable(key))
            throw new AiToolException("not_probeable",
                $"「{unit.Spec.Name}」不是只读单元，不能直接执行；把它写进草稿再分步真跑。");

        if (unit.Spec.Body != BodyKind.none)
            throw new AiToolException("not_probeable",
                $"「{unit.Spec.Name}」带子步骤，不能按单个单元执行。");

        if (unit.Spec.RequiresHuman)
            throw new AiToolException("needs_human",
                $"「{unit.Spec.Name}」需要人操作，MCP 不会替你等；把它写进草稿，由用户在真跑时完成。");

        Dictionary<string, Value> args = Guard(key, inputs);
        int timeout = Math.Clamp(timeoutMs <= 0 ? DefaultTimeoutMs : timeoutMs, 1_000, MaxTimeoutMs);

        var engine = new ActionEngine();
        var program = new ActionProgram { Id = "mcp-probe", Name = "只读执行" };
        using var cts = new CancellationTokenSource(timeout);
        var options = new ActionRunOptions
        {
            Token = cts.Token,
            ResourceRoot = resourceRoot,
        };
        var state = new ActionRunState(options, program);
        var ctx = new StepContext(engine, state, new VariableScope(),
            new Step { Unit = key }) { Label = "只读执行" };

        long started = Environment.TickCount64;
        try
        {
            Dictionary<string, Value> outputs = engine.RunUnit(ctx, key, args);
            bool truncated = false;
            var payload = outputs.ToDictionary(
                pair => pair.Key,
                pair => Plain(pair.Value, ref truncated),
                StringComparer.OrdinalIgnoreCase);

            return new Dictionary<string, object?>
            {
                ["unit"] = unit.Spec.Key,
                ["name"] = unit.Spec.Name,
                ["ms"] = Environment.TickCount64 - started,
                ["outputs"] = payload,
                ["truncated"] = truncated,
            };
        }
        catch (Exception ex) when (ex is StepFailureException or ActionException
                                       or ActionAbortedException or OperationCanceledException)
        {
            throw Translate(ex, key, cts.Token, timeout);
        }
    }

    /// <summary>执行前的硬护栏：读大文件 / 列整个目录会把进程和回执一起打爆。</summary>
    private static Dictionary<string, Value> Guard(string key, IReadOnlyDictionary<string, Value> inputs)
    {
        var args = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, Value> pair in inputs) args[pair.Key] = pair.Value;

        if (string.Equals(key, "file.read", StringComparison.OrdinalIgnoreCase))
        {
            string path = FileText.Resolve(Text(args, "path"), Text(args, "workdir"));
            if (File.Exists(path))
            {
                long size = new FileInfo(path).Length;
                if (size > MaxReadBytes)
                    throw new AiToolException("precondition",
                        $"文件 {size / 1024 / 1024} MB，超过只读执行的 8 MB 上限：{path}");
            }
        }

        if (string.Equals(key, "file.list", StringComparison.OrdinalIgnoreCase))
        {
            double limit = Number(args, "limit");
            int clamped = limit <= 0 ? DefaultListLimit : (int)Math.Clamp(limit, 1, MaxListLimit);
            args["limit"] = Value.FromNumber(clamped);
        }

        return args;
    }

    private static AiToolException Translate(Exception ex, string key, CancellationToken token, int timeoutMs)
    {
        if (token.IsCancellationRequested)
            return new AiToolException("timeout", $"只读执行超时（{timeoutMs} ms）：{key}");

        ActionErrorKind kind = ActionErrors.KindOf(ex);
        string code = ActionErrors.KeyOf(kind) ?? (kind == ActionErrorKind.aborted ? "aborted" : "unknown");
        return new AiToolException(code, ex.Message.Replace(" › 脚本单元", "", StringComparison.Ordinal));
    }

    private static string Text(IReadOnlyDictionary<string, Value> args, string key) =>
        args.TryGetValue(key, out Value? value) ? value.AsText().Trim() : "";

    private static double Number(IReadOnlyDictionary<string, Value> args, string key)
    {
        if (!args.TryGetValue(key, out Value? value)) return 0;
        try { return value.AsNumber(); }
        catch (ActionException) { return 0; }
    }

    /// <summary>回执里的输出：文本 / 列表按上限截断，截断过就标出来。</summary>
    private static object? Plain(Value value, ref bool truncated)
    {
        switch (value.Kind)
        {
            case ValueKind.text:
            {
                string text = value.AsText();
                if (text.Length <= MaxTextChars) return text;
                truncated = true;
                return text[..MaxTextChars] + "…";
            }

            case ValueKind.list:
            {
                IReadOnlyList<Value> items = value.Items;
                int count = Math.Min(items.Count, MaxListItems);
                if (items.Count > count) truncated = true;

                var list = new List<object?>(count);
                for (int i = 0; i < count; i++) list.Add(Plain(items[i], ref truncated));
                return list;
            }

            case ValueKind.@object:
            {
                var members = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (KeyValuePair<string, Value> pair in value.Members)
                    members[pair.Key] = Plain(pair.Value, ref truncated);
                return members;
            }

            case ValueKind.number:
                return value.AsNumber();

            case ValueKind.@bool:
                return value.AsBool();

            default:
                return value.AsText();
        }
    }
}
