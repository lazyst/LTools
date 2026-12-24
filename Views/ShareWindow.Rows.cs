using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LTools.Config;
using LTools.Core;
using LTools.Core.Share;
using LTools.Features;
using LTools.Features.Units.Screen;

namespace LTools.Views;

/// <summary>ShareWindow 的「行操作与预览」部分。</summary>
public partial class ShareWindow : Window
{
    // ============ 行操作 ============

    /// <summary>行内第一个按钮：文字「复制」正文，文件「打开文件」。</summary>
    private void RowAction1_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { CommandParameter: string key }) return;

        string? path = PathOf(key);
        if (path == null) return;

        if (!File.Exists(path))
        {
            ToastService.Show("原文件不存在，请重新添加", "共享", 2600, ToastKind.warning);
            return;
        }

        if (IsTextName(Path.GetFileName(path))) CopyFileText(path);
        else OpenPath(path);
    }

    /// <summary>行内第二个按钮：文字「查看」全文，发送的文件「复制路径」。</summary>
    private void RowAction2_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { CommandParameter: string key }) return;

        if (key.StartsWith("item:", StringComparison.Ordinal))
        {
            ShareItem? item = _store.Find(key[5..]);
            if (item == null) return;

            if (item.Exists && item.Mime.StartsWith("text/", StringComparison.OrdinalIgnoreCase))
            {
                ShowText(item);
                return;
            }

            Copy(item.Path, "路径");
            return;
        }

        ViewKey(key);
    }

    /// <summary>行内「另存为」（只有接收内容有）。</summary>
    private void RowAction3_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { CommandParameter: string key }) return;
        if (!key.StartsWith("inbox:", StringComparison.Ordinal)) return;

        string name = key[6..];
        string path = Path.Combine(_store.InboxDir, name);
        if (File.Exists(path)) SaveInboxAs(path, name);
        else ToastService.Show("文件不存在，可能已被移动", "另存为", 2800, ToastKind.warning);
    }

    private void RowRemove_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { CommandParameter: string key }) return;

        if (key.StartsWith("item:", StringComparison.Ordinal)) RemoveItem(key[5..]);
        else if (key.StartsWith("inbox:", StringComparison.Ordinal)) RemoveInbox(key[6..]);
    }

    /// <summary>行键 → 文件路径（<c>item:&lt;id&gt;</c> / <c>inbox:&lt;name&gt;</c>）。</summary>
    private string? PathOf(string key)
    {
        if (key.StartsWith("item:", StringComparison.Ordinal))
            return _store.Find(key[5..])?.Path;

        if (key.StartsWith("inbox:", StringComparison.Ordinal))
            return Path.Combine(_store.InboxDir, key[6..]);

        return null;
    }

    /// <summary>文字条目的「复制」：整篇进剪贴板（超过 4 MB 不读，免得卡窗口）。</summary>
    private void CopyFileText(string path)
    {
        try
        {
            if (new FileInfo(path).Length > 4 * 1024 * 1024)
            {
                ToastService.Show("文本超过 4 MB，请使用「查看」打开后复制", "共享", 3000, ToastKind.warning);
                return;
            }

            Copy(File.ReadAllText(path), "文本");
        }
        catch (Exception ex)
        {
            ToastService.Show("复制失败：" + ex.Message, "共享", 3000, ToastKind.error);
        }
    }

    /// <summary>用默认程序打开文件（走 explorer，别让提权进程把目标程序也拉成提权）。</summary>
    private void OpenPath(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ToastService.Show("无法打开此文件：" + ex.Message, "共享", 3000, ToastKind.error);
        }
    }

    /// <summary>双击一行：文字打开只读窗口，其它文件在资源管理器里定位（行内按钮不算）。</summary>
    private void Row_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement element || element.Tag is not string key) return;

        DependencyObject? source = e.OriginalSource as DependencyObject;
        if (VisualTree.FindAncestor<Button>(source) != null) return;
        if (VisualTree.FindAncestor<CheckBox>(source) != null) return;

        // 批量管理：单击整行 = 勾上 / 取消，双击也不打开文件。
        if (IsBatchRow(key))
        {
            if (element.DataContext is ShareItemRow row) ToggleRowPick(row);
            e.Handled = true;
            return;
        }

        if (e.ClickCount != 2) return;
        ViewKey(key);
    }

    private void ViewKey(string key)
    {
        if (key.StartsWith("item:", StringComparison.Ordinal))
        {
            ShareItem? item = _store.Find(key[5..]);
            if (item == null) return;

            if (!item.Exists)
            {
                ConfirmDialog.Info(this, "文件已失效", "原文件已被移动或删除，请重新添加。");
                return;
            }

            if (item.Mime.StartsWith("text/", StringComparison.OrdinalIgnoreCase))
            {
                ShowText(item);
                return;
            }

            Reveal(item.Path);
            return;
        }

        if (key.StartsWith("inbox:", StringComparison.Ordinal))
        {
            string name = key[6..];
            string path = Path.Combine(_store.InboxDir, name);
            if (!File.Exists(path)) return;

            if (IsTextName(name)) ShowTextFile(path, name, key);
            else Reveal(path);
        }
    }

    private static bool IsTextName(string name) =>
        name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".log", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".json", StringComparison.OrdinalIgnoreCase);

    private void ShowText(ShareItem item) => ShowTextFile(item.Path, item.Name, "share:" + item.Id);

    /// <summary>只读文本编辑器看全文（文字条目与对方发来的 .txt 共用）。</summary>
    private void ShowTextFile(string path, string title, string cacheKey)
    {
        try
        {
            if (new FileInfo(path).Length > 4 * 1024 * 1024)
            {
                ConfirmDialog.Info(this, "文本过大", "超过 4 MB，请使用「打开位置」直接查看文件。");
                return;
            }

            TextWindowService.Open(cacheKey, title, File.ReadAllText(path),
                editable: false, monospace: false, append: false, activate: false);
        }
        catch (Exception ex)
        {
            ToastService.Show("无法读取文本：" + ex.Message, "共享", ToastService.LongMs, ToastKind.error);
        }
    }

    private void RemoveItem(string id)
    {
        ShareItem? item = _store.Find(id);
        if (item == null) return;

        string message = item.Copied
            ? $"仅从共享列表移除「{item.Name}」；副本将连同文件一并删除（原文件保持不变）。"
            : $"仅从共享列表移除「{item.Name}」，原文件保持不变。";
        if (!ConfirmDialog.Confirm(this, "移除此项？", message, okText: "移除", danger: item.Copied)) return;

        bool removed = _store.Remove(id);
        if (removed)
        {
            ToastService.Show($"已将「{item.Name}」移出发送列表", "发送", 2200, ToastKind.success);
        }
        else
        {
            ToastService.Show("移除失败：条目已不存在", "发送", 2800, ToastKind.warning);
        }
        _listSignature = "";
        Refresh();
    }

    private void RemoveInbox(string name)
    {
        if (!ConfirmDialog.Confirm(this, "删除接收文件？", $"「{name}」将从主机删除，且无法恢复。",
                danger: true, okText: "删除")) return;

        bool removed = _store.RemoveInbox(name);
        if (removed)
        {
            ToastService.Show($"已删除接收的「{name}」", "接收", 2400, ToastKind.success);
        }
        else
        {
            ToastService.Show("删除失败：文件可能被占用或已不存在", "接收", 3200, ToastKind.error);
        }
        _listSignature = "";
        Refresh();
    }

    private void SaveInboxAs(string path, string name)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "另存接收文件",
            FileName = name,
        };

        if (dialog.ShowDialog(this) != true) return;
        if (!ShareSaveAs.TryStart(path, dialog.FileName, out string error))
        {
            ToastService.Show($"无法开始另存为：{error}", "另存为", 3200, ToastKind.error);
            return;
        }

        ToastService.Show($"已开始另存为：{Path.GetFileName(dialog.FileName)}", "另存为", 2200, ToastKind.info);
    }

    /// <summary>测试可注入的「打开文件位置」启动器（参数为 explorer.exe 的 /select,"path"）。</summary>
    internal static Action<string>? RevealLauncher { get; set; }

    /// <summary>
    /// 在资源管理器中打开所在目录并选中该文件；仅接受存在的本地文件，
    /// 缺失时不打开任何目录，给出明确失败原因。
    /// </summary>
    internal static bool TryRevealInExplorer(string? path, Action<string>? launcher, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(path))
        {
            error = "路径为空";
            return false;
        }

        string full;
        try
        {
            full = Path.GetFullPath(path.Trim());
        }
        catch (Exception ex)
        {
            error = "路径无效：" + ex.Message;
            return false;
        }

        if (!File.Exists(full))
        {
            error = "文件不存在";
            return false;
        }

        string args = $"/select,\"{full}\"";
        try
        {
            Action<string> open = launcher ?? RevealLauncher ?? (a =>
                Process.Start(new ProcessStartInfo("explorer.exe", a) { UseShellExecute = true }));
            open(args);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private void RevealRowLocation_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { CommandParameter: string path }) return;
        RevealPathFromUi(path);
    }

    private void RevealPathFromUi(string? path)
    {
        if (TryRevealInExplorer(path, null, out string? error)) return;
        string message = error switch
        {
            "路径为空" => "路径为空，无法打开文件位置",
            "文件不存在" => "文件不存在，无法打开文件位置",
            _ => "无法打开文件位置：" + error,
        };
        ToastService.Show(message, "打开文件位置", 3200, ToastKind.warning);
    }

    private void Reveal(string path) => RevealPathFromUi(path);

    /// <summary>复制到剪贴板：成功 / 失败均给出轻提示。</summary>
    private void Copy(string text, string label)
    {
        try
        {
            Clipboard.SetText(text);
            ToastService.Show($"已复制{label}", "共享", 1800, ToastKind.success);
        }
        catch (Exception ex)
        {
            ToastService.Show($"复制{label}失败：剪贴板可能被占用（{ex.Message}）", "共享", 3200, ToastKind.error);
        }
    }
}
