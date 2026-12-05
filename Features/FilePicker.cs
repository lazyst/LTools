using System;
using System.Linq;
using System.Windows;
using LTools.Core;
using Microsoft.Win32;

namespace LTools.Features;

/// <summary>
/// 系统文件 / 文件夹选择框的**唯一实现**（动作单元 <c>file.select</c> 与宿主替它弹窗都用这一份）。
/// </summary>
/// <remarks>
/// <para>
/// **必须在 UI 线程调用**（<c>ShowDialog</c> 会在这里跑消息循环）。两个进程都可能用到它：
/// 动作在执行器里跑、界面归宿主，所以宿主侧 <c>UiDialogHost</c> 也调这里。
/// </para>
/// <para>
/// 系统对话框是**模态且关不掉**的：这期间宿主 UI 线程被占（面板 / 其它窗口不响应），
/// 停止热键也收不掉它——用户按 Esc 就行。这是与截图遮罩一样的已知限制，别试图用定时器硬关。
/// </para>
/// </remarks>
internal static class FilePicker
{
    /// <summary>
    /// 把「起始位置」拆成对话框认识的 目录 + 文件名：
    /// 正斜杠 / <c>%环境变量%</c> 先统一；目录就用它，文件路径用父目录并把文件名预填进对话框。
    /// </summary>
    /// <remarks>
    /// 系统对话框的 <c>InitialDirectory</c> 只接受目录，而且只认反斜杠；直接把
    /// <c>C:/Users/me/Downloads/报表.xlsx</c> 塞进去会抛「Value does not fall within the expected range」。
    /// 这里容忍用户 / AI 写成完整目标文件（保存文件时最常见），别再让这一步在运行时炸掉。
    /// </remarks>
    internal static (string Dir, string File) SplitInitial(string? initial)
    {
        string full = AppPaths.NormalizePath(initial);
        if (full.Length == 0) return ("", "");
        // 相对路径不按进程工作目录提前解析（调用方可能有自己的基准），原样交给对话框。
        if (!Path.IsPathRooted(full)) return (full, "");

        try
        {
            if (Directory.Exists(full)) return (full, "");

            string? parent = Path.GetDirectoryName(full);
            if (string.IsNullOrEmpty(parent)) return ("", "");

            string name = Path.GetFileName(full);
            bool looksFile = File.Exists(full) || Path.HasExtension(full);

            // 文件（或看起来像文件的保存目标）：用父目录，并把文件名带进对话框。
            if (looksFile && Directory.Exists(parent)) return (parent, name);

            // 目录还不存在：往上找最近一个存在的目录，避免对话框拿到不存在的 InitialDirectory。
            string probe = parent;
            while (probe.Length > 0 && !Directory.Exists(probe))
                probe = Path.GetDirectoryName(probe) ?? "";
            return (probe, looksFile ? name : "");
        }
        catch
        {
            return ("", "");
        }
    }

    /// <summary>弹框；返回 (是否选中, 路径)。取消 / 关窗时路径为空。</summary>
    public static (bool Ok, string Path) TryPick(string kind, string title, string filter, string initialDir)
    {
        Window? owner = Application.Current?.Windows.OfType<Window>()
            .FirstOrDefault(w => w.IsActive) ?? Application.Current?.MainWindow;
        var (dir, file) = SplitInitial(initialDir);

        if (string.Equals(kind, "folder", StringComparison.OrdinalIgnoreCase))
        {
            var dialog = new OpenFolderDialog();
            if (title.Length > 0) dialog.Title = title;
            if (dir.Length > 0) dialog.InitialDirectory = dir;
            bool picked = owner == null ? dialog.ShowDialog() == true : dialog.ShowDialog(owner) == true;
            return (picked, picked ? dialog.FolderName : "");
        }

        if (string.Equals(kind, "saveFile", StringComparison.OrdinalIgnoreCase))
        {
            var dialog = new SaveFileDialog
            {
                Title = title.Length > 0 ? title : "保存文件",
                Filter = filter.Length > 0 ? filter : "所有文件|*.*",
            };
            if (dir.Length > 0) dialog.InitialDirectory = dir;
            if (file.Length > 0) dialog.FileName = file;
            bool picked = owner == null ? dialog.ShowDialog() == true : dialog.ShowDialog(owner) == true;
            return (picked, picked ? dialog.FileName : "");
        }

        var open = new OpenFileDialog
        {
            Title = title.Length > 0 ? title : "选择文件",
            Filter = filter.Length > 0 ? filter : "所有文件|*.*",
        };
        if (dir.Length > 0) open.InitialDirectory = dir;
        if (file.Length > 0) open.FileName = file;
        bool ok = owner == null ? open.ShowDialog() == true : open.ShowDialog(owner) == true;
        return (ok, ok ? open.FileName : "");
    }
}
