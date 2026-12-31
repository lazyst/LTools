using System.Diagnostics;
using System.Text;

namespace LTools.Core;

/// <summary>
/// 用户资源目录（数据根下的 <c>resources/</c>）。里面的一切都归用户自己管：
/// LTools 只在首次启动（或用户点「打开目录」）时建出目录并放一份 <c>README.txt</c>，
/// 之后**不写文件、不建子目录、不清理**。步骤里用内置变量 <c>${__resources}</c> 引用它。
/// </summary>
internal static class ResourceDir
{
    private const string ReadmeName = "README.txt";

    /// <summary>旧版说明里的一句独有文字：只在升级时替换掉过时的说明，不碰用户改过的内容。</summary>
    private const string LegacyMarker = "images\\ 是框选截图生成的模板图";

    private const string ReadmeText =
        "resources\\ 是 LTools 的用户资源目录\r\n" +
        "\r\n" +
        "这里的一切都归你自己管：放脚本、程序、图片、素材都行。\r\n" +
        "除了这份说明文件，LTools 不会在这里自动写入、建子目录或清理文件；\r\n" +
        "说明被删掉后，下次启动会重新放一份。\r\n" +
        "\r\n" +
        "动作里这样引用：\r\n" +
        "- 相对路径：resources\\foo.ps1（「运行命令」「启动程序」「打开文件」都认）\r\n" +
        "- 内置变量：${__resources}\\logo.png（图片参数里用「引用资源目录…」会写成这样）\r\n" +
        "\r\n" +
        "图片怎么放：\r\n" +
        "- 只给某一个动作用：编辑器里框选 / 换图 / 粘贴，图会复制进 actions\\<动作id>\\files\\，\r\n" +
        "  随动作导出、备份、删除。\r\n" +
        "- 想跨动作共用：放这里，再用 ${__resources}\\... 引用。\r\n" +
        "- 程序自己产生的临时图（剪贴板读图、试截等）在 cache\\images\\，按时间清理，不会写到这里。\r\n" +
        "\r\n" +
        "备份：设置 → 备份与恢复 勾选「包含资源目录」时，整个 resources\\ 会随备份导出。\r\n";

    /// <summary>资源目录路径（不保证存在）。</summary>
    public static string Get() => AppPaths.ResourceDir;

    /// <summary>
    /// 确保资源目录与说明文件存在：目录不存在就建，说明缺失就放一份；旧版自动生成的说明会被换成新口径。
    /// 用户自己改过 / 删掉的说明不动（删掉的会在下一次启动补回）。失败只写日志，不抛。
    /// </summary>
    public static string Ensure()
    {
        string dir = AppPaths.ResourceDir;
        try
        {
            Directory.CreateDirectory(dir);

            string readme = Path.Combine(dir, ReadmeName);
            if (!File.Exists(readme)
                || File.ReadAllText(readme).Contains(LegacyMarker, StringComparison.Ordinal))
            {
                File.WriteAllText(readme, ReadmeText, new UTF8Encoding(false));
            }
        }
        catch (Exception ex)
        {
            CrashLog.Write("ResourceDirEnsure", ex);
        }
        return dir;
    }

    /// <summary>在资源管理器里打开资源目录（不存在就先建好，并放上说明文件）。</summary>
    public static void OpenInExplorer()
    {
        string dir = Ensure();
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe")
            {
                Arguments = $"\"{dir}\"",
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            CrashLog.Write("ResourceDirOpen", ex);
            ToastService.Show("无法打开资源目录：" + ex.Message, "资源目录",
                ToastService.LongMs, ToastKind.error, key: "resource:open",
                onClick: LTools.Features.AutomationRunner.OpenLogsFolder, actionText: "查看日志");
        }
    }
}
