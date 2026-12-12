using System.IO;
using System.Runtime.InteropServices;
using LTools.Core.Actions;
using LTools.Features.Units.Files;

namespace LTools.Features.Units.SystemUnits;

/// <summary>播放系统提示音或一个 .wav 文件；交给系统异步播放，不等待放完。</summary>
/// <remarks>
/// <para>
/// 系统声音名只认 Windows 自带的 5 个（<c>asterisk / beep / exclamation / hand / question</c>）；
/// 其余一律当 .wav 路径。文件不存在按 <c>notFound</c> 失败，不静默吞掉。
/// </para>
/// <para>
/// wav 走 <c>PlaySound(SND_ASYNC | SND_FILENAME)</c>：一次调用就把播放交给系统，步骤立即返回；
/// 不是键鼠注入，不进 <c>InputGate</c>。
/// </para>
/// <para>「已播放」= 系统接受了这次播放请求；机器静音 / 没有音频设备时听不到声音，但不算失败。</para>
/// </remarks>
public sealed class PlaySoundUnit : IStepUnit
{
    private const uint SndAsync = 0x0001;
    private const uint SndNoDefault = 0x0002;
    private const uint SndFilename = 0x00020000;

    private static readonly string[] SystemNames =
        { "asterisk", "beep", "exclamation", "hand", "question" };

    public UnitSpec Spec { get; } = new()
    {
        Key = "system.playSound",
        Name = "播放声音",
        Category = "界面",
        Icon = "music",
        Description = "播放系统提示音或 .wav 文件；异步播放，不阻塞这一步",
        Inputs = new[]
        {
            new InputSpec("sound", "声音", ValueKind.text,
                Pickers: PickerKind.variable | PickerKind.file | PickerKind.clear,
                Required: true,
                Description: "系统声音名 asterisk / beep / exclamation / hand / question，或 .wav 路径" +
                             "（相对路径按数据根解析）"),
        },
        Outputs = new[]
        {
            new OutputSpec("played", "已播放", ValueKind.@bool,
                Description: "系统是否接受播放请求；文件不存在会先按 notFound 失败"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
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
