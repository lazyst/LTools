using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LTools.Core;
using LTools.Features.Guide;
using Microsoft.Win32;

namespace LTools.Views.Guide;

/// <summary>
/// 操作指南的结果窗：看步骤、改标题与说明、删误录的步骤、导出 Markdown / HTML / 给 AI。
/// </summary>
/// <remarks>
/// <para>
/// 窗口在普通权限宿主里（<c>guides/</c> 是提权进程写的，两边读同一份目录）。
/// 数据真源是 <c>guide.json</c>：改标题 / 说明只改内存 + 防抖存盘；删除步骤会连图片一起删。
/// </para>
/// <para>
/// 导出的 <c>guide.md</c> / <c>guide.html</c> 是派生物，每次保存都整体重写——别在这里手工拼文本。
/// </para>
/// </remarks>
public partial class GuideWindow : Window
{
    private static GuideWindow? _window;

    private readonly ObservableCollection<GuideStepRow> _rows = new();
    private readonly DispatcherTimer _saveTimer;
    private GuideDto _dto = new();
    private bool _loading;

    public GuideWindow()
    {
        InitializeComponent();
        StepList.ItemsSource = _rows;

        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        _saveTimer.Tick += (_, _) => Flush();

        Closing += (_, _) =>
        {
            _saveTimer.Stop();
            Flush();
        };
        Closed += (_, _) =>
        {
            if (ReferenceEquals(_window, this)) _window = null;
        };
    }

    /// <summary>打开一份指南（已在看同一份就拉到前面）。</summary>
    public static void Show(string id)
    {
        var app = Application.Current;
        if (app == null) return;
        if (!app.Dispatcher.CheckAccess())
        {
            app.Dispatcher.BeginInvoke(() => Show(id));
            return;
        }

        if (_window is { IsLoaded: true } open)
        {
            if (open._dto.Id == id)
            {
                WindowFront.Bring(open);
                return;
            }
            open.Close();
        }

        var w = new GuideWindow();
        if (!w.Load(id)) return;
        _window = w;
        WindowFront.Show(w);
    }

    private bool Load(string id)
    {
        var dto = GuideStore.Load(id);
        if (dto == null)
        {
            ToastService.Show("这份操作指南读不出来（可能已被删除）", "操作指南",
                ToastService.DefaultDurationMs, ToastKind.warning);
            return false;
        }

        _dto = dto;
        Rebuild();
        return true;
    }

    /// <summary>整份重画（打开 / 删步骤后）。</summary>
    private void Rebuild()
    {
        _loading = true;
        try
        {
            TitleBox.Text = _dto.Title;
            Title = _dto.Title.Trim() is { Length: > 0 } t ? t : "操作指南";

            _rows.Clear();
            foreach (var step in _dto.Steps)
            {
                string? path = step.Image.Length > 0 ? GuideStore.ImagePath(_dto.Id, step.Image) : null;
                _rows.Add(new GuideStepRow(step, path));
            }

            var parts = new System.Collections.Generic.List<string> { $"共 {_dto.Steps.Count} 步" };
            if (GuideDocument.When(_dto) is { Length: > 0 } when) parts.Add("录制于 " + when);
            if (GuideDocument.Duration(_dto.DurationMs) is { Length: > 0 } span) parts.Add("用时 " + span);
            MetaText.Text = string.Join(" · ", parts);
        }
        finally
        {
            _loading = false;
        }
    }

    private void MarkDirty()
    {
        if (_loading || _dto.Id.Length == 0) return;
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    /// <summary>把当前内存里的标题 / 说明落盘（同时重写 md / html）。</summary>
    private void Flush()
    {
        _saveTimer.Stop();
        if (_dto.Id.Length == 0) return;

        _dto.Title = TitleBox.Text.Trim();
        try
        {
            GuideStore.Save(_dto);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Guide", $"保存操作指南失败：{ex.Message}");
        }
    }

    private void TitleBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        Title = TitleBox.Text.Trim() is { Length: > 0 } t ? t : "操作指南";
        MarkDirty();
    }

    private void StepText_TextChanged(object sender, TextChangedEventArgs e) => MarkDirty();

    private void DeleteStep_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.CommandParameter is not GuideStepRow row) return;

        bool ok = ConfirmDialog.Confirm(this, "删除这一步",
            $"确定删掉「步骤 {row.Model.Index}」？这一步的截图也会一起删掉。",
            danger: true, okText: "删除");
        if (!ok) return;

        string image = row.Model.Image;
        _dto.Steps.Remove(row.Model);
        if (image.Length > 0)
        {
            try { File.Delete(GuideStore.ImagePath(_dto.Id, image)); } catch { /* 删不掉也不挡 */ }
        }

        GuideStore.Renumber(_dto);
        Rebuild();
        Flush();
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        Flush();

        var dialog = new OpenFolderDialog { Title = "导出到文件夹" };
        if (dialog.ShowDialog(this) != true) return;

        string source = GuideStore.DirOf(_dto.Id);
        string target = Path.Combine(dialog.FolderName, GuideStore.SafeFolderName(_dto.Title));
        try
        {
            if (Path.GetFullPath(target).StartsWith(
                    Path.TrimEndingDirectorySeparator(Path.GetFullPath(source)) + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase))
            {
                ToastService.Show("别导出到指南自己的目录里", "操作指南",
                    ToastService.DefaultDurationMs, ToastKind.warning);
                return;
            }

            target = UniqueFolder(target);
            CopyDirectory(source, target);
            ToastService.Show("已导出到 " + target, "操作指南",
                ToastService.LongMs, ToastKind.success, onClick: () => OpenInExplorer(target));
        }
        catch (Exception ex)
        {
            AppLog.Warn("Guide", $"导出失败：{ex.Message}");
            ToastService.Show("导出失败：" + ex.Message, "操作指南",
                ToastService.LongMs, ToastKind.error, onClick: () => OpenInExplorer(GuideStore.DirOf(_dto.Id)));
        }
    }

    private void CopyMarkdown_Click(object sender, RoutedEventArgs e)
    {
        Flush();
        try
        {
            // 剪贴板里用绝对路径：贴到别处时图片还能显示（相对路径只在指南目录里有效）。
            Clipboard.SetText(GuideDocument.Markdown(_dto, GuideStore.DirOf(_dto.Id)));
            ToastService.Show("已复制 Markdown", "操作指南", 1600, ToastKind.success);
        }
        catch (Exception ex)
        {
            ToastService.Show("复制失败：" + ex.Message, "操作指南",
                ToastService.LongMs, ToastKind.error);
        }
    }

    private void CopyAi_Click(object sender, RoutedEventArgs e)
    {
        Flush();
        try
        {
            Clipboard.SetText(GuideDocument.AiText(_dto, GuideStore.DirOf(_dto.Id)));
            ToastService.Show("已复制（正文 + 操作明细），直接贴给 agent 即可", "操作指南",
                2200, ToastKind.success);
        }
        catch (Exception ex)
        {
            ToastService.Show("复制失败：" + ex.Message, "操作指南",
                ToastService.LongMs, ToastKind.error);
        }
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e) => OpenInExplorer(GuideStore.DirOf(_dto.Id));

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        bool ok = ConfirmDialog.Confirm(this, "删除这份指南",
            "整份指南（步骤、截图、导出的 md / html）都会移进回收站。",
            danger: true, okText: "删除");
        if (!ok) return;

        string id = _dto.Id;
        _dto = new GuideDto();   // 关窗时别再把它写回来
        _saveTimer.Stop();
        GuideStore.Delete(id);
        Close();
        ToastService.Show("已删除这份操作指南", "操作指南", 1800);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private static void OpenInExplorer(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch { /* 打不开就算了 */ }
    }

    private static string UniqueFolder(string path)
    {
        if (!Directory.Exists(path)) return path;
        string parent = Path.GetDirectoryName(path) ?? "";
        string name = Path.GetFileName(path);
        for (int i = 2; i < 1000; i++)
        {
            string candidate = Path.Combine(parent, $"{name} ({i})");
            if (!Directory.Exists(candidate)) return candidate;
        }
        return path;
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (string dir in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(target, Path.GetRelativePath(source, dir)));
        }
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            File.Copy(file, Path.Combine(target, Path.GetRelativePath(source, file)), overwrite: true);
        }
    }
}
