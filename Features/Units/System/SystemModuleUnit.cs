using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using LTools.Core.Actions;
using LTools.Features.Units.Files;
using Microsoft.Win32;

namespace LTools.Features.Units.SystemUnits;

/// <summary>系统模块（<c>system</c>）：只读读取注册表值、播放系统提示音或 .wav 文件。</summary>
public sealed partial class SystemModuleUnit : IStepUnit
{
    private const uint SndAsync = 0x0001;
    private const uint SndNoDefault = 0x0002;
    private const uint SndFilename = 0x00020000;

    private static readonly string[] SystemNames =
        { "asterisk", "beep", "exclamation", "hand", "question" };

    private static readonly ActionErrorKind[] SystemFailures =
    {
        ActionErrorKind.unknown, ActionErrorKind.notFound, ActionErrorKind.precondition,
    };

    public UnitSpec Spec { get; } = new()
    {
        Key = "system",
        Name = "系统",
        Category = "窗口与程序",
        Icon = "music",
        Description = "只读读取注册表里的一个值，播放系统提示音或 .wav 文件",
        Kind = UnitKind.action,
        DefaultOperation = "registryRead",
        Operations = new[]
        {
            new OperationSpec(
                "registryRead", "读注册表", new[] { "hive", "path", "name", "view" },
                new[] { "value", "kind", "exists" },
                UnitKind.pure, RequiresHuman: false, SystemFailures, Probeable: true,
                new[] { "读注册表", "registryRead", "注册表", "registry" },
                "只读读取注册表里的一个值；值或键不存在给 notFound，不写注册表",
                "{\"name\":\"读系统版本\",\"steps\":[{\"unit\":\"system\",\"in\":{\"operation\":\"registryRead\",\"hive\":\"HKLM\",\"path\":\"SOFTWARE\\\\Microsoft\\\\Windows NT\\\\CurrentVersion\",\"name\":\"ProductName\"}}]}"),
            new OperationSpec(
                "playSound", "播放声音", new[] { "sound" },
                new[] { "played" },
                UnitKind.action, RequiresHuman: false, SystemFailures, Probeable: false,
                new[] { "播放声音", "playSound", "提示音", "声音", "wav" },
                "播放系统提示音或 .wav 文件；异步播放，不阻塞这一步",
                "{\"name\":\"播放提示音\",\"steps\":[{\"unit\":\"system\",\"in\":{\"operation\":\"playSound\",\"sound\":\"beep\"}}]}"),
        },
        Inputs = SystemInputs.All(),
        Outputs = new[]
        {
            new OutputSpec("value", "值", ValueKind.text,
                Description: "统一成文本的值：字符串原文、expand 展开环境变量后、DWORD / QWORD 十进制、" +
                             "二进制连续大写十六进制（每字节两位）、多字符串按行用 \\n 连接"),
            new OutputSpec("kind", "类型", ValueKind.text,
                Description: "string / expand / dword / qword / binary / multi 之一"),
            new OutputSpec("exists", "存在", ValueKind.@bool,
                Description: "读到值时恒为 true；不存在时这一步以 notFound 失败"),
            new OutputSpec("played", "已播放", ValueKind.@bool,
                Description: "系统是否接受播放请求；文件不存在会先按 notFound 失败"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string raw = args.Text("operation").Trim();
        string op = Spec.Operation(raw)?.Key ?? raw;
        switch (op)
        {
            case "registryRead": ExecuteRegistryRead(ctx, args); break;
            case "playSound": ExecutePlaySound(ctx, args); break;
            default: throw new ActionException($"未知系统操作：{raw}");
        }
    }

    // ============ 读注册表 ============

    private static void ExecuteRegistryRead(StepContext ctx, StepArgs args)
    {
        RegistryHive hive = ParseHive(args.Text("hive"));
        string path = NormalizePath(args.Text("path"));
        if (path.Length == 0) throw ActionErrors.Precondition("没有填注册表键路径");

        string name = (args.TryGet("name")?.AsText() ?? "").Trim();
        RegistryView view = ParseView(args.Text("view"));

        try
        {
            using RegistryKey root = RegistryKey.OpenBaseKey(hive, view);
            using RegistryKey? key = root.OpenSubKey(path, writable: false);
            if (key == null)
                throw ActionErrors.NotFound($"注册表键不存在：{args.Text("hive").Trim()}\\{path}");

            // 先按「不展开」拿到原始值：可扩展字符串要在这里自己展开，其它类型按原样转文本。
            object? raw = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (raw == null)
            {
                string shown = name.Length == 0 ? "(默认)" : name;
                throw ActionErrors.NotFound($"注册表值不存在：{args.Text("hive").Trim()}\\{path} → {shown}");
            }

            RegistryValueKind kind = key.GetValueKind(name);
            (string text, string kindName) = ToText(raw, kind);

            ctx.SetOutput("value", Value.FromText(text));
            ctx.SetOutput("kind", Value.FromText(kindName));
            ctx.SetOutput("exists", Value.FromBool(true));
        }
        catch (UnauthorizedAccessException ex)
        {
            throw ActionErrors.Precondition("没有权限读取这个注册表项：" + ex.Message, ex);
        }
        catch (SecurityException ex)
        {
            throw ActionErrors.Precondition("没有权限读取这个注册表项：" + ex.Message, ex);
        }
    }

    private static RegistryHive ParseHive(string text) => text.Trim().ToUpperInvariant() switch
    {
        "HKCU" => RegistryHive.CurrentUser,
        "HKLM" => RegistryHive.LocalMachine,
        "HKCR" => RegistryHive.ClassesRoot,
        _ => throw ActionErrors.Precondition($"根键只能是 HKCU / HKLM / HKCR（当前「{text.Trim()}」）"),
    };

    private static RegistryView ParseView(string text) => text.Trim().ToLowerInvariant() switch
    {
        "" or "auto" => RegistryView.Default,
        "64" => RegistryView.Registry64,
        "32" => RegistryView.Registry32,
        _ => throw ActionErrors.Precondition($"位数只能是 64 / 32（当前「{text.Trim()}」）"),
    };

    /// <summary>去掉开头多余的分隔符、统一成反斜杠（键路径不含根键，所以去掉前导分隔符）。</summary>
    private static string NormalizePath(string text) =>
        text.Trim().Replace('/', '\\').TrimStart('\\');

    /// <summary>把注册表值统一成文本；返回（文本，类型名）。</summary>
    private static (string Text, string Kind) ToText(object raw, RegistryValueKind kind) => kind switch
    {
        RegistryValueKind.String => (raw as string ?? raw.ToString() ?? "", "string"),
        RegistryValueKind.ExpandString =>
            (Environment.ExpandEnvironmentVariables(raw as string ?? raw.ToString() ?? ""), "expand"),
        RegistryValueKind.DWord => ((unchecked((uint)(int)raw)).ToString(CultureInfo.InvariantCulture), "dword"),
        RegistryValueKind.QWord => ((unchecked((ulong)(long)raw)).ToString(CultureInfo.InvariantCulture), "qword"),
        RegistryValueKind.Binary => (Convert.ToHexString(raw as byte[] ?? Array.Empty<byte>()), "binary"),
        RegistryValueKind.MultiString =>
            (string.Join("\n", raw as string[] ?? Array.Empty<string>()), "multi"),
        // 未知 / 未设类型的值：能当字节读就读字节，否则按文本给；类型名仍落在 binary 上。
        _ => (raw is byte[] bytes ? Convert.ToHexString(bytes) : raw.ToString() ?? "", "binary"),
    };

    // ============ 播放声音 ============

    private static void ExecutePlaySound(StepContext ctx, StepArgs args)
    {
        string sound = args.Text("sound").Trim();
        if (sound.Length == 0)
            throw ActionErrors.Precondition("要播放的声音为空：填系统声音名或 .wav 路径");

        if (LooksLikePath(sound))
        {
            string path = FileText.Resolve(sound, "");
            if (!File.Exists(path))
                throw ActionErrors.NotFound($"找不到声音文件：{path}");

            try
            {
                if (!PlaySound(path, IntPtr.Zero, SndAsync | SndNoDefault | SndFilename))
                    throw new ActionException($"系统没有播放这个文件（可能不是有效的 wav）：{path}");
            }
            catch (ActionException) { throw; }
            catch (Exception ex) { throw new ActionException($"播放声音失败：{path}：{ex.Message}", ex); }
        }
        else
        {
            try { PlayNamed(sound); }
            catch (Exception ex) { throw new ActionException($"播放系统声音失败：{sound}：{ex.Message}", ex); }
        }

        ctx.SetOutput("played", Value.FromBool(true));
    }

    private static bool LooksLikePath(string sound) =>
        sound.Contains('\\') || sound.Contains('/') ||
        sound.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) ||
        sound.EndsWith(".wave", StringComparison.OrdinalIgnoreCase);

    private static void PlayNamed(string name)
    {
        string key = name.ToLowerInvariant();
        switch (key)
        {
            case "asterisk": System.Media.SystemSounds.Asterisk.Play(); return;
            case "beep": System.Media.SystemSounds.Beep.Play(); return;
            case "exclamation": System.Media.SystemSounds.Exclamation.Play(); return;
            case "hand": System.Media.SystemSounds.Hand.Play(); return;
            case "question": System.Media.SystemSounds.Question.Play(); return;
            default:
                throw ActionErrors.Precondition(
                    $"不认识系统声音「{name}」；可用 {string.Join(" / ", SystemNames)}，或填 .wav 路径");
        }
    }

    [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
    private static extern bool PlaySound(string sound, IntPtr module, uint flags);
}
