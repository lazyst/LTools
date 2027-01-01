using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using LTools.Core.Actions;

namespace LTools.Features.Panel;

/// <summary>
/// 简单动作的目录：一步就能用、建完即用的常用动作。
/// </summary>
/// <remarks>
/// <para>
/// 简单动作与组合动作**执行上没有区别**：都是 <see cref="ActionDto.Program"/> 里的普通步骤，
/// 区别只在「怎么改」——简单动作带 <see cref="ActionDto.SimpleKind"/>，面板里的「编辑」开
/// <c>SimpleActionDialog</c>（只改这一个动作单元的参数与名称），要加步骤得先
/// 「转换为组合动作」（清掉标记、交给组合动作编辑器）。
/// </para>
/// <para>
/// 新增一种简单动作只加一条 <see cref="Kind"/> + 在 <see cref="Apply"/> / <see cref="ValuesOf"/>
/// 各补一个分支；**不要为新种类新建动作单元**（它只是某个既有动作单元的一步预设）。
/// </para>
/// </remarks>
internal static class SimpleActions
{
    public const string OpenFile = "openFile";
    public const string OpenFolder = "openFolder";
    public const string LaunchApp = "launchApp";
    public const string OpenUrl = "openUrl";
    public const string ReplayMacro = "replayMacro";
    public const string RunCommand = "runCommand";
    public const string SendKeys = "sendKeys";

    /// <summary>目标类简单动作（打开文件 / 文件夹 / 启动程序）的默认图标值：动态跟随目标 shell 图标。</summary>
    public const string TargetIcon = "target";

    /// <summary>一种简单动作的预设（名字 / 图标 / 步骤单元与操作）。</summary>
    internal sealed record Kind(string Key, string Name, string Icon, string Unit, string Description,
        string Operation = "");

    /// <summary>「新建简单动作」菜单里列的全部种类，顺序就是菜单顺序。</summary>
    public static readonly IReadOnlyList<Kind> Catalog = new Kind[]
    {
        new(OpenFile, "打开文件", "file", "file",
            "用默认程序打开一个文件；单击磁贴就打开", "open"),
        new(OpenFolder, "打开文件夹", "folder", "file",
            "在资源管理器里打开一个文件夹", "explorerOpen"),
        new(LaunchApp, "启动程序", "play", "app",
            "启动一个程序，可以带命令行参数", "launch"),
        new(OpenUrl, "打开网址", "globe", "web",
            "用默认浏览器打开一个网址", "open"),
        new(ReplayMacro, "键鼠回放", "record", MacroAction.UnitKey,
            "录制一段键盘 / 鼠标操作，点一下原样回放"),
        new(RunCommand, "运行命令", "terminal", "app",
            "在终端里运行一条命令（窗口 / 后台两种方式）", "runCommand"),
        new(SendKeys, "模拟按键", "keyboard", "keyboard",
            "发送一个按键或组合键，例如 Ctrl+S", "tap"),
    };

    /// <summary>按预设键找种类；不是已知简单动作返回 null。</summary>
    public static Kind? Find(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        return Catalog.FirstOrDefault(k => string.Equals(k.Key, key.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>这个动作是不是简单动作（带已知的 <see cref="ActionDto.SimpleKind"/>）。</summary>
    public static Kind? KindOf(ActionDto? action) => Find(action?.SimpleKind);

    /// <summary>
    /// 这一类简单动作是否以目标为默认图标（打开文件 / 文件夹 / 启动程序）。
    /// 只有它们能存 <see cref="TargetIcon"/>、才有「默认（目标图标）」语义；其它预设没有文件 / 程序目标。
    /// </summary>
    public static bool IsTargetKind(Kind kind) =>
        kind.Key is OpenFile or OpenFolder or LaunchApp;

    /// <summary>新建 / 恢复默认时的图标值：目标类为 <see cref="TargetIcon"/>，其余为种类的固定内置键。</summary>
    public static string DefaultIcon(Kind kind) => IsTargetKind(kind) ? TargetIcon : kind.Icon;

    /// <summary>编辑结果归一化：空值回退默认；非目标类不接受 <see cref="TargetIcon"/>。</summary>
    public static string IconForEdit(Kind kind, string? editedIcon)
    {
        if (string.IsNullOrWhiteSpace(editedIcon)) return DefaultIcon(kind);
        string value = editedIcon.Trim();
        if (string.Equals(value, TargetIcon, StringComparison.Ordinal) && !IsTargetKind(kind))
            return kind.Icon;
        return value;
    }

    /// <summary>
    /// 离开简单动作语义（转换为组合动作 / 另存为子动作 / 复制为普通动作）时的图标：
    /// <see cref="TargetIcon"/> 没有目标步骤可跟随，按种类映射回固定内置键；没有种类时回退 app。
    /// </summary>
    public static string IconForNonSimple(Kind? kind, string? icon)
    {
        string value = (icon ?? "").Trim();
        if (string.Equals(value, TargetIcon, StringComparison.Ordinal))
        {
            if (kind == null) return IconCatalog.Default;
            return IsTargetKind(kind) ? FallbackIcon(kind, "") : kind.Icon;
        }
        return value;
    }

    /// <summary>目标类简单动作的目标值（打开文件 / 文件夹取 <c>path</c>，启动程序取 <c>target</c>）。</summary>
    public static string TargetOf(Kind kind, IReadOnlyDictionary<string, string> values) =>
        kind.Key switch
        {
            OpenFile or OpenFolder => Get(values, "path"),
            LaunchApp => Get(values, "target"),
            _ => "",
        };

    /// <summary>从单步程序读取目标值（只认目标类简单动作的对应步骤）。</summary>
    public static string TargetOf(Kind kind, Step? step) =>
        kind.Key switch
        {
            OpenFile or OpenFolder => Text(step, "path"),
            LaunchApp => Text(step, "target"),
            _ => "",
        };

    /// <summary>把一个目标值拆出显示名（文件名 / 文件夹名；shell 路径取最后一段）。</summary>
    public static string TargetDisplayName(string? target)
    {
        string text = (target ?? "").Trim().Trim('"');
        if (text.Length == 0) return "";
        try
        {
            string leaf = Path.GetFileName(text.TrimEnd('\\', '/'));
            return string.IsNullOrWhiteSpace(leaf) ? text : leaf;
        }
        catch
        {
            return text;
        }
    }

    /// <summary>
    /// 目标类简单动作取不到 shell 图标时的回退内置键：
    /// 打开文件按扩展名映射（沿用原来 <c>PanelDrop.IconFor</c> 的结果键），打开文件夹 → folder，启动程序 → app。
    /// </summary>
    public static string FallbackIcon(Kind kind, string? target)
    {
        switch (kind.Key)
        {
            case OpenFile:
                string text = (target ?? "").Trim().Trim('"');
                if (text.Length == 0) return "file";
                try { return IconForExtension(Path.GetExtension(text)); }
                catch { return "file"; }
            case OpenFolder:
                return "folder";
            case LaunchApp:
                return "app";
            default:
                return kind.Icon;
        }
    }

    /// <summary>扩展名 → 内置图标键（原 <c>PanelDrop.IconFor</c> 的唯一映射；也用于目标缺失回退链）。</summary>
    internal static string IconForExtension(string? extension)
    {
        if (string.IsNullOrEmpty(extension)) return "file";

        return extension.ToLowerInvariant() switch
        {
            ".exe" or ".com" or ".msi" or ".appx" or ".msix" => "app",
            ".bat" or ".cmd" or ".ps1" or ".ahk" or ".py" or ".js" or ".ts" or ".cs" or ".vbs" => "script",
            ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".webp" or ".tif" or ".tiff" or ".ico"
                or ".svg" or ".heic" => "image",
            ".mp4" or ".mkv" or ".avi" or ".mov" or ".wmv" or ".webm" => "video",
            ".mp3" or ".wav" or ".flac" or ".m4a" or ".ogg" => "music",
            ".md" or ".txt" or ".log" or ".rtf" => "note",
            ".lnk" or ".url" => "link",
            ".html" or ".htm" => "globe",
            ".json" or ".xml" or ".yml" or ".yaml" or ".ini" or ".toml" or ".csv" => "file",
            _ => "file",
        };
    }

    /// <summary>从单步动作程序识别目标类简单动作目标（草稿 / 暂存区展示兼容用；没有 <see cref="ActionDto.SimpleKind"/> 时按步骤单元认）。</summary>
    public static Kind? TargetKindOfProgram(ActionProgram? program)
    {
        if (program is not { Steps.Count: 1 }) return null;
        Step step = program.Steps[0];
        if (string.Equals(step.Unit, "file", StringComparison.OrdinalIgnoreCase))
        {
            string op = Text(step, "operation").Trim().ToLowerInvariant();
            return op switch
            {
                "open" => Find(OpenFile),
                "exploreropen" => Find(OpenFolder),
                _ => null,
            };
        }
        if (string.Equals(step.Unit, "app", StringComparison.OrdinalIgnoreCase))
        {
            string op = Text(step, "operation").Trim().ToLowerInvariant();
            return op switch
            {
                "launch" => Find(LaunchApp),
                _ => null,
            };
        }
        return null;
    }

    /// <summary>从动作读出这种简单动作的全部参数（读不到就是空串）。</summary>
    public static Dictionary<string, string> ValuesOf(Kind kind, ActionDto? action)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        Step? step = action?.Program is { Steps.Count: 1 } program ? program.Steps[0] : null;

        switch (kind.Key)
        {
            case OpenFile:
                values["path"] = Text(step, "path");
                values["workdir"] = Text(step, "workdir");
                break;

            case OpenFolder:
                values["path"] = Text(step, "path");
                break;

            case LaunchApp:
                values["target"] = Text(step, "target");
                values["args"] = Text(step, "args");
                values["workdir"] = Text(step, "workdir");
                break;

            case OpenUrl:
                values["url"] = Text(step, "url");
                break;

            case RunCommand:
                values["command"] = Text(step, "command");
                values["terminal"] = Or(Text(step, "terminal"), "direct");
                values["capture"] = Text(step, "capture") == "true" ? "true" : "false";
                values["workdir"] = Text(step, "workdir");
                break;

            case ReplayMacro:
            {
                // 新建时用设置页那套全局默认当初值；已有动作读它自己那一步（之后改设置不影响它）。
                MacroPlayback playback = action == null
                    ? MacroPlayback.FromSettings()
                    : MacroAction.PlaybackOf(action.Program);

                values[MacroAction.DataKey] = Text(step, MacroAction.DataKey);
                values["speed"] = playback.Speed.ToString("0.##", CultureInfo.InvariantCulture);
                values["loops"] = playback.Loops.ToString(CultureInfo.InvariantCulture);
                values["countdownMs"] = playback.CountdownMs.ToString(CultureInfo.InvariantCulture);
                values["gapMs"] = playback.GapMs.ToString(CultureInfo.InvariantCulture);
                values["content"] = MacroPlaybackContents.Id(playback.Content);
                break;
            }

            case SendKeys:
                values["key"] = Text(step, "key");
                values["mods"] = Text(step, "mods");
                break;
        }

        return values;
    }

    /// <summary>
    /// 由参数生成新的动作体（恰好一步）；<paramref name="basedOn"/> 用来保留它原有、
    /// 这个表单不管的参数（如打开文件的工作目录、运行命令的工作目录），别在编辑时丢掉。
    /// </summary>
    public static ActionProgram Build(Kind kind, IReadOnlyDictionary<string, string> values,
        ActionProgram? basedOn = null)
    {
        Step? existing = basedOn is { Steps.Count: 1 } p
                          && MatchesStep(kind, p.Steps[0])
            ? p.Steps[0]
            : null;

        Step step = existing?.Clone() ?? Step.Of(kind.Unit);
        if (kind.Operation.Length > 0) step.WithText("operation", kind.Operation);
        Apply(kind, step, values);

        var program = new ActionProgram
        {
            Id = basedOn?.Id ?? "",
            Name = basedOn?.Name ?? "",
            Icon = basedOn?.Icon ?? "",
            Description = Describe(kind, values),
        };
        program.Steps.Add(step);
        return program;
    }

    /// <summary>默认名称：路径取文件名（去扩展名）、网址取主机名、命令取第一行…</summary>
    public static string DefaultName(Kind kind, IReadOnlyDictionary<string, string> values)
    {
        string name = kind.Key switch
        {
            OpenFile => FileStem(Get(values, "path")),
            OpenFolder => Leaf(Get(values, "path")),
            LaunchApp => FileStem(Get(values, "target")),
            OpenUrl => Host(Get(values, "url")),
            RunCommand => FirstLine(Get(values, "command")),
            SendKeys => ChordText(values),
            _ => "",
        };

        return string.IsNullOrWhiteSpace(name) ? kind.Name : name.Trim();
    }

    /// <summary>动作体说明（动作选择器 / 导出 / 悬停提示都看它）。</summary>
    public static string Describe(Kind kind, IReadOnlyDictionary<string, string> values)
    {
        return kind.Key switch
        {
            OpenFile => Get(values, "path"),
            OpenFolder => Get(values, "path"),
            LaunchApp => Join(Get(values, "target"), Get(values, "args")),
            OpenUrl => Get(values, "url"),
            RunCommand => Get(values, "command"),
            SendKeys => "按键 " + ChordText(values),
            ReplayMacro => MacroData.Parse(Get(values, MacroAction.DataKey))?.Summary ?? "还没有录制数据",
            _ => "",
        };
    }

    private static void Apply(Kind kind, Step step, IReadOnlyDictionary<string, string> values)
    {
        switch (kind.Key)
        {
            case OpenFile:
                Optional(step, "path", Get(values, "path"), required: true);
                OptionalPresent(step, "workdir", values);
                break;

            case OpenFolder:
                Optional(step, "path", Get(values, "path"), required: true);
                break;

            case LaunchApp:
                Optional(step, "target", Get(values, "target"), required: true);
                Optional(step, "args", Get(values, "args"));
                OptionalPresent(step, "workdir", values);
                break;

            case OpenUrl:
                Optional(step, "url", Get(values, "url"), required: true);
                break;

            case RunCommand:
            {
                Optional(step, "command", Get(values, "command"), required: true);
                step.WithText("terminal", Or(Get(values, "terminal"), "direct"));
                bool capture = Get(values, "capture") == "true";
                step.With("capture", StepArg.FromBool(capture));
                step.With("keepWindow", StepArg.FromBool(!capture));
                OptionalPresent(step, "workdir", values);
                break;
            }

            case SendKeys:
                Optional(step, "key", Get(values, "key"), required: true);
                Optional(step, "mods", Get(values, "mods"));
                break;

            case ReplayMacro:
            {
                // 数据是一整段文本（末尾带换行，别 Trim）；空也写（交给校验器 / 运行时报「还没有录制数据」）。
                Optional(step, MacroAction.DataKey, Raw(values, MacroAction.DataKey), required: true);
                step.With("speed", StepArg.FromNumber(Math.Clamp(Num(values, "speed", 1), 0.1, 5)));
                double loops = Math.Clamp(Num(values, "loops", 1), -1, 99);
                step.With("loops", StepArg.FromNumber(loops == 0 ? 1 : loops));
                step.With("countdownMs", StepArg.FromNumber(Math.Clamp(Num(values, "countdownMs", 0), 0, 10_000)));
                step.With("gapMs", StepArg.FromNumber(Math.Clamp(Num(values, "gapMs", 0), 0, 60_000)));
                step.WithText("content", Or(Get(values, "content"), MacroPlaybackContents.AllId));
                break;
            }
        }
    }

    private static bool MatchesStep(Kind kind, Step step)
    {
        if (!string.Equals(step.Unit, kind.Unit, StringComparison.OrdinalIgnoreCase)) return false;
        if (kind.Operation.Length == 0) return true;
        return string.Equals(Text(step, "operation"), kind.Operation, StringComparison.OrdinalIgnoreCase);
    }

    private static double Num(IReadOnlyDictionary<string, string> values, string key, double fallback)
    {
        string text = Get(values, key);
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)) return value;
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value)) return value;
        return fallback;
    }

    /// <summary>必填参数永远写（空也写，交给校验器 / 运行时报「没填」）；可选参数空就不落盘。</summary>
    private static void Optional(Step step, string key, string value, bool required = false)
    {
        if (required || value.Length > 0) step.WithText(key, value);
        else step.In.Remove(key);
    }

    /// <summary>
    /// 只在表单真的提供了这个参数时才动它（写到空 = 删掉）。
    /// 表单不管的参数（解析基准、解析基准之外的单元私有参数）必须原样保留：
    /// <see cref="Build"/> 是克隆旧步骤再覆盖的，别把没读的那一项按空串写掉。
    /// </summary>
    private static void OptionalPresent(Step step, string key, IReadOnlyDictionary<string, string> values)
    {
        if (!values.ContainsKey(key)) return;
        Optional(step, key, Get(values, key));
    }

    private static string Text(Step? step, string key)
    {
        if (step == null || !step.In.TryGetValue(key, out var arg)) return "";
        return arg.Kind == StepArgKind.literal ? arg.Literal.AsText() : "";
    }

    private static string Get(IReadOnlyDictionary<string, string> values, string key) =>
        values.TryGetValue(key, out string? value) ? (value ?? "").Trim() : "";

    /// <summary>原样取值（数据文本末尾的换行有意义，别 Trim）。</summary>
    private static string Raw(IReadOnlyDictionary<string, string> values, string key) =>
        values.TryGetValue(key, out string? value) ? value ?? "" : "";

    private static string Or(string value, string fallback) => value.Length > 0 ? value : fallback;

    private static string Join(string first, string second) =>
        second.Length > 0 ? first + " " + second : first;

    private static string Leaf(string path)
    {
        string text = path.Trim().Trim('"').TrimEnd('\\', '/');
        if (text.Length == 0) return "";

        string leaf = Path.GetFileName(text);
        return string.IsNullOrWhiteSpace(leaf) ? text : leaf;
    }

    private static string FileStem(string path)
    {
        string leaf = Leaf(path);
        if (leaf.Length == 0) return "";

        string stem = Path.GetFileNameWithoutExtension(leaf);
        return string.IsNullOrWhiteSpace(stem) ? leaf : stem;
    }

    private static string Host(string url)
    {
        string text = url.Trim();
        if (text.Length == 0) return "";
        return Uri.TryCreate(text, UriKind.Absolute, out Uri? uri) && !string.IsNullOrWhiteSpace(uri.Host)
            ? uri.Host
            : text;
    }

    private static string FirstLine(string command)
    {
        string line = command
            .Split('\n')
            .Select(s => s.Trim())
            .FirstOrDefault(s => s.Length > 0) ?? "";
        if (line.Length <= 24) return line;
        return line[..24] + "…";
    }

    private static string ChordText(IReadOnlyDictionary<string, string> values)
    {
        string key = Get(values, "key");
        if (key.Length == 0) return "";

        string mods = Get(values, "mods");
        string chord = mods.Length > 0 ? mods + "+" + key : key;
        return MacroSettings.FormatHotkey(MacroSettings.NormalizeHotkey(chord));
    }
}
