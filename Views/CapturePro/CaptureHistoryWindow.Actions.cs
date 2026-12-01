using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using LTools.Config;
using LTools.Core;
using LTools.Features;
using LTools.Features.CapturePro;
using LTools.Features.CapturePro.Collage;
using LTools.Features.CapturePro.ImageEdit;
using LTools.Features.CapturePro.Split;
using LTools.Native;
using LTools.Views.Controls;

namespace LTools.Views.CapturePro;

/// <summary>
/// 采集历史的操作出口（卡片按钮 / 更多菜单 / 批量 / 页头 / 删除）。
/// </summary>
/// <remarks>
/// <para>
/// 照上游 <c>screenshothistorypagewidget</c> 的接线：卡片 = 编辑 + 复制 + 更多（贴到屏幕 / 拼接 /
/// 切图 / 图片编辑 / 复制图片路径 / 在资源管理器中显示 / 删除），双击卡片 = 编辑、中键 = 复制，
/// 选择栏 = 删除 / 批量操作（拼接图片 · 贴到屏幕）/ 全选本页 / 取消选择。
/// </para>
/// <para>
/// 本地多出来的能力放在同一套入口里：录屏卡片把「编辑 / 复制」换成「播放」，更多菜单多
/// 「裁剪 / 倍速」「另存为…」「复制识别文字」——上游没有录屏条目，这些不是假按钮，
/// 各自都落到既有的 <see cref="RecordTrimSession"/> / <see cref="CaptureSave"/> / 剪贴板。
/// </para>
/// </remarks>
public partial class CaptureHistoryWindow
{
    // ============ 卡片 ============

    /// <summary>双击卡片 = 编辑（录屏 = 播放）；中键 = 复制成品图（录屏不复制）。</summary>
    private void Card_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (RowOf(sender) is not { } row) return;

        // 行内按钮 / 勾选框自己处理鼠标，别再叠一层「双击整卡」
        if (VisualTree.FindAncestor<ButtonBase>(e.OriginalSource as DependencyObject) != null) return;

        if (e.ChangedButton == MouseButton.Middle)
        {
            e.Handled = true;
            if (row.IsRecord) PlayEntry(row.Entry);
            else CopyEntry(row.Entry);
            return;
        }

        if (e.ChangedButton == MouseButton.Left && e.ClickCount == 2)
        {
            e.Handled = true;
            if (row.IsRecord) PlayEntry(row.Entry);
            else EditEntry(row.Entry);
        }
    }

    /// <summary>点预览 = 看大图（识别文字在大图右侧；大图停在这一张预览上）。</summary>
    private void CardPreview_Click(object sender, MouseButtonEventArgs e)
    {
        // 行内按钮（翻页箭头 / 勾选 / 更多）自己处理鼠标，别再叠一层「点预览看大图」
        if (VisualTree.FindAncestor<ButtonBase>(e.OriginalSource as DependencyObject) != null) return;

        e.Handled = true;
        if (RowOf(sender) is not { } row) return;

        CaptureViewerWindow.Show(this, row.Entry, row.SlideIndex);
    }

    /// <summary>预览左下 / 右的翻页箭头（多张预览才出现）。</summary>
    private void CardPrevSlide_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (RowOf(sender) is { } row) row.PreviousSlide();
    }

    private void CardNextSlide_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (RowOf(sender) is { } row) row.NextSlide();
    }

    private void CardEdit_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is not { } row) return;
        if (row.IsRecord) PlayEntry(row.Entry);
        else EditEntry(row.Entry);
    }

    private void CardCopy_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row) CopyEntry(row.Entry);
    }

    private void CardPlay_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row) PlayEntry(row.Entry);
    }

    /// <summary>「更多」：上游那七项 + 本地录屏 / 另存为 / 复制识别文字。</summary>
    private void CardMore_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement host || RowOf(sender) is not { } row) return;

        var menu = BuildCardMenu(row.Entry);
        menu.PlacementTarget = host;
        menu.IsOpen = true;
    }

    /// <summary>卡片「更多」菜单（单独一层便于冒烟直接检查项与可用性）。</summary>
    private ContextMenu BuildCardMenu(CaptureEntry entry)
    {
        var menu = new ContextMenu { Placement = PlacementMode.Bottom };
        var row = new CaptureHistoryRow(entry, null, 0);

        var pin = new MenuItem { Header = "贴到屏幕", IsEnabled = !entry.IsRecord };
        pin.Click += (_, _) => PinEntry(entry);
        menu.Items.Add(pin);

        var stitch = new MenuItem { Header = "拼接图片", IsEnabled = !entry.IsRecord };
        stitch.Click += (_, _) => StitchEntry(entry);
        menu.Items.Add(stitch);

        var split = new MenuItem { Header = "切图…", IsEnabled = !entry.IsRecord };
        split.Click += (_, _) => SplitEntry(entry);
        menu.Items.Add(split);

        var edit = new MenuItem { Header = "图片编辑", IsEnabled = !entry.IsRecord };
        edit.Click += (_, _) => EditEntry(entry);
        menu.Items.Add(edit);

        var reopen = new MenuItem { Header = "重新编辑截图…", IsEnabled = entry.HasDisplay };
        reopen.ToolTip = entry.HasDisplay
            ? "用当时那张整屏画面重开截图工具：选区、外观和画过的标注（连撤销）都在（会记一条新的采集）"
            : "这条记录没有整屏底图（老版本记录或录屏）";
        reopen.Click += (_, _) => ReopenEntry(entry);
        menu.Items.Add(reopen);

        var copyPath = new MenuItem { Header = "复制图片路径" };
        copyPath.Click += (_, _) => CopyPath(entry);
        menu.Items.Add(copyPath);

        var reveal = new MenuItem { Header = "在资源管理器中显示" };
        reveal.Click += (_, _) => Reveal(entry);
        menu.Items.Add(reveal);

        menu.Items.Add(new Separator());

        var save = new MenuItem { Header = "另存为…" };
        save.Click += (_, _) => SaveAs(entry);
        menu.Items.Add(save);

        if (row.HasText)
        {
            var copyText = new MenuItem { Header = "复制识别文字" };
            copyText.Click += (_, _) => CopyText(entry);
            menu.Items.Add(copyText);
        }

        if (entry.IsRecord)
        {
            var play = new MenuItem { Header = "播放" };
            play.Click += (_, _) => PlayEntry(entry);
            menu.Items.Add(play);

            var trim = new MenuItem { Header = "裁剪 / 倍速…" };
            trim.Click += (_, _) => TrimEntry(entry);
            menu.Items.Add(trim);

            // 转格式：只列「不是现在这个格式」的几种
            RecordFormat current = VideoPresets.FormatOf(entry.File);
            var convert = new MenuItem { Header = "转成其他格式" };
            foreach (RecordFormat target in VideoPresets.All)
            {
                if (target == current) continue;

                RecordFormat wanted = target;
                var item = new MenuItem { Header = RecordPlan.FormatName(wanted) };
                item.Click += (_, _) => ConvertEntry(entry, wanted);
                convert.Items.Add(item);
            }

            if (convert.Items.Count > 0) menu.Items.Add(convert);
        }

        menu.Items.Add(new Separator());

        var delete = new MenuItem { Header = "删除" };
        delete.Click += (_, _) => DeleteEntry(entry);
        menu.Items.Add(delete);

        return menu;
    }

    // ============ 单条操作 ============

    private void EditEntry(CaptureEntry entry)
    {
        if (entry.IsRecord)
        {
            PlayEntry(entry);
            return;
        }

        if (ImageEditSession.OpenCapture(entry)) return;
        ToastService.Show("图片文件不见了，没法编辑", "采集历史", 2200, ToastKind.error);
    }

    /// <summary>用当时那张整屏画面重开覆盖层重新编辑（选区 / 外观 / 标注都摆回来，记一条新的采集）。</summary>
    private static void ReopenEntry(CaptureEntry entry)
    {
        if (!entry.HasDisplay)
        {
            ToastService.Show("这条记录没有整屏底图（老版本记录或录屏），没法重新编辑",
                "采集历史", 2600, ToastKind.warning);
            return;
        }

        CaptureSession.TryReopen(entry);
    }

    private void CopyEntry(CaptureEntry entry)
    {
        if (entry.IsRecord) return;

        var image = CaptureCatalog.LoadImage(CaptureCatalog.AssetPath(entry.Id), 0);
        if (image == null)
        {
            ToastService.Show("图片文件不见了", "采集历史", 1800, ToastKind.error);
            return;
        }

        if (NativeClipboard.SetImage(image)) ToastService.Show("已复制图片", "采集历史", 1400);
        else ToastService.Show("复制失败（剪贴板被占用）", "采集历史", 0, ToastKind.error);
    }

    private void CopyText(CaptureEntry entry)
    {
        string text = entry.Text;
        if (string.IsNullOrEmpty(text))
        {
            ToastService.Show("没有识别文字", "采集历史", 1600);
            return;
        }

        if (NativeClipboard.SetText(text)) ToastService.Show("已复制识别文字", "采集历史", 1400);
        else ToastService.Show("复制失败（剪贴板被占用）", "采集历史", 0, ToastKind.error);
    }

    private void CopyPath(CaptureEntry entry)
    {
        string path = PathOf(entry);
        if (path.Length == 0 || !File.Exists(path))
        {
            ToastService.Show("文件不见了", "采集历史", 1800, ToastKind.error);
            return;
        }

        if (NativeClipboard.SetText(path)) ToastService.Show("已复制图片路径", "采集历史", 1400);
        else ToastService.Show("复制失败（剪贴板被占用）", "采集历史", 0, ToastKind.error);
    }

    private void Reveal(CaptureEntry entry)
    {
        string path = PathOf(entry);
        if (path.Length == 0 || !File.Exists(path))
        {
            ToastService.Show("文件不见了", "采集历史", 1800, ToastKind.error);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"")
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            ToastService.Show("打开资源管理器失败：" + ex.Message, "采集历史", 0, ToastKind.error);
        }
    }

    private void PlayEntry(CaptureEntry entry)
    {
        string path = PathOf(entry);
        if (path.Length == 0 || !File.Exists(path))
        {
            ToastService.Show("录制文件不见了", "采集历史", 2200, ToastKind.error);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ToastService.Show("打不开录制文件：" + ex.Message, "采集历史", 0, ToastKind.error);
        }
    }

    /// <summary>裁剪 / 倍速：导出成新文件（原片不动）。</summary>
    private void TrimEntry(CaptureEntry entry)
    {
        string path = PathOf(entry);
        if (path.Length == 0 || !File.Exists(path))
        {
            ToastService.Show("录屏文件不在了", "采集历史", 2200, ToastKind.error);
            return;
        }

        try
        {
            RecordTrimSession.Open(entry);
        }
        catch (Exception ex)
        {
            ToastService.Show("打开裁剪窗口失败：" + ex.Message, "采集历史", 3200, ToastKind.error);
            AppLog.Warn("CaptureHistory.Trim", "打开裁剪窗口失败：" + ex.Message);
        }
    }

    private void PinEntry(CaptureEntry entry)
    {
        if (CapturePinManager.PinHistory(entry) == null)
        {
            ToastService.Show("图片文件不见了，没法贴回屏幕", "采集历史", 2200, ToastKind.error);
            return;
        }

        // 按原选区贴回的会正好盖在当初那块；长截图 / 老记录居中贴到光标所在屏
        ToastService.Show(entry.CanPin ? "已按原选区贴到屏幕" : "已居中贴到屏幕",
            "采集历史", 1600);
    }

    private void StitchEntry(CaptureEntry entry)
    {
        if (CollageSession.OpenCapture(entry)) return;
        ToastService.Show("图片文件不见了，没法拼接", "采集历史", 2200, ToastKind.error);
    }

    private void SplitEntry(CaptureEntry entry)
    {
        if (SplitSession.OpenCapture(entry)) return;
        ToastService.Show("图片文件不见了，没法切图", "采集历史", 2200, ToastKind.error);
    }

    private void SaveAs(CaptureEntry entry)
    {
        string path = PathOf(entry);
        if (entry.IsRecord)
        {
            if (path.Length == 0 || !File.Exists(path))
            {
                ToastService.Show("录制文件不见了", "采集历史", 2200, ToastKind.error);
                return;
            }

            CaptureSave.TrySaveFile(this, path, CaptureCatalog.ExtensionOf(path));
            return;
        }

        var image = CaptureCatalog.LoadImage(CaptureCatalog.AssetPath(entry.Id), 0);
        if (image == null)
        {
            ToastService.Show("图片文件不见了", "采集历史", 1800, ToastKind.error);
            return;
        }

        CaptureSave.TrySave(this, image);
    }

    /// <summary>删一条（菜单 / 键盘都走这里）：弹一次确认，删完列表自己刷新。</summary>
    private void DeleteEntry(CaptureEntry entry)
    {
        if (!ConfirmDialog.Confirm(this, "删除采集记录",
                "这条记录和它的图片会被删除，不能撤销。", danger: true, okText: "删除"))
            return;

        _selected.Remove(entry.Id);
        CaptureCatalog.Remove(entry.Id);
    }

    /// <summary>成品文件：录屏是视频、其余是成品图。</summary>
    private static string PathOf(CaptureEntry entry) => entry.IsRecord
        ? CaptureCatalog.FilePath(entry)
        : CaptureCatalog.AssetPath(entry.Id);

    // ============ 页头 ============

    private void ClearAll_Click(object sender, RoutedEventArgs e)
    {
        if (_all.Count == 0) return;

        if (!ConfirmDialog.Confirm(this, "清空采集历史",
                $"会永久删除全部 {_all.Count} 条记录和它们的图片，不能撤销。", danger: true, okText: "清空"))
            return;

        _selected.Clear();
        CaptureCatalog.Clear();
    }

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        // 显式刷新：缩略图、预览轮播与文件大小都重读（别处可能换过文件）
        _thumbs.Clear();
        _bytes.Clear();
        _slides.Clear();
        Reload();
        ToastService.Show($"已刷新 · 共 {_all.Count} 条", "采集历史", 1400);
    }

    private void OpenDir_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(CaptureCatalog.Root);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{CaptureCatalog.Root}\"")
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            ToastService.Show("打开目录失败：" + ex.Message, "采集历史", 0, ToastKind.error);
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    // ============ 选择栏 ============

    private void SelectPage_Click(object sender, RoutedEventArgs e) => SelectCurrentPage();

    private void DeleteSelected_Click(object sender, RoutedEventArgs e) => DeleteSelected();

    /// <summary>批量：拼接图片 / 贴到屏幕（照上游，作用对象是全部勾选，不只本页）。</summary>
    private void Batch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement host) return;

        var menu = BuildBatchMenu();
        menu.PlacementTarget = host;
        menu.IsOpen = true;
    }

    /// <summary>批量菜单（两项可用性按当前勾选算；单独一层便于冒烟直接检查）。</summary>
    private ContextMenu BuildBatchMenu()
    {
        var menu = new ContextMenu { Placement = PlacementMode.Bottom };
        var selected = CaptureHistoryPaging.Selected(_all, _selected);
        if (selected.Count == 0) return menu;

        var stitch = new MenuItem
        {
            Header = $"拼接图片（{selected.Count} 张）",
            IsEnabled = CaptureHistoryPaging.AnyStitchable(selected, _selected),
        };
        stitch.Click += (_, _) => StitchSelected(selected);
        menu.Items.Add(stitch);

        var pin = new MenuItem
        {
            Header = $"贴到屏幕（{selected.Count} 张）",
            IsEnabled = CaptureHistoryPaging.AnyPinnable(selected, _selected),
        };
        pin.Click += (_, _) => PinSelected(selected);
        menu.Items.Add(pin);

        int records = CaptureHistoryPaging.RecordCount(selected, _selected);
        if (records > 0)
        {
            var merge = new MenuItem
            {
                Header = $"合并视频（{records} 条）",
                IsEnabled = CaptureHistoryPaging.AnyMergeable(selected, _selected),
            };
            merge.Click += (_, _) => MergeSelected(selected);
            menu.Items.Add(merge);
        }

        return menu;
    }

    /// <summary>
    /// 把选中的几条录屏接成一条：先探每路的时长 / 尺寸 / 音轨，再交给
    /// <see cref="VideoCompiler"/> 拼命令、走同一套渲染进度窗，成功后登记进采集历史。
    /// </summary>
    private void MergeSelected(List<CaptureEntry> selected)
    {
        var records = selected.Where(entry => entry.IsRecord).ToList();
        if (records.Count < 2)
        {
            ToastService.Show("合并至少要选两条录屏", "采集历史", 2200, ToastKind.warning);
            return;
        }

        var paths = records.Select(CaptureCatalog.FilePath).ToList();
        int count = records.Count;

        RunVideoTask(ffmpeg =>
        {
            var infos = paths.Select(path => RecordProbe.Read(ffmpeg, path)).ToList();

            int broken = infos.FindIndex(info => !info.HasVideo);
            if (broken >= 0)
                return (null, "这条录屏读不出来（文件可能不在了）：" + Path.GetFileName(paths[broken]));

            // 统一到最大的一块画布 + 最快的那个帧率（只缩不放，尽量不糊）
            var job = new VideoJob
            {
                Kind = VideoTaskKind.Merge,
                Inputs = paths,
                DurationsMs = infos.Select(info => info.DurationMs).ToList(),
                HasAudio = infos.Select(info => info.HasAudio).ToList(),
                Target = RecordFormat.Mp4,
                Width = infos.Max(info => info.Width),
                Height = infos.Max(info => info.Height),
                Fps = RecordPlan.NormalizeFps((int)Math.Round(infos.Max(info => info.Fps))),
                Output = RecordTrimSession.TempOutput("mp4"),
            };

            return job.MissingInput() is { } missing
                ? (null, "原片不在了：" + Path.GetFileName(missing))
                : (job, null);
        }, "录屏 · 合并", $"已合并 {count} 条录屏");
    }

    /// <summary>
    /// 把一条录屏转成另一种格式（MP4 ⇄ GIF / APNG / WebP）：动图按 15fps、宽度不超过 960；
    /// 其余交给 <see cref="VideoCompiler"/>，成功登记进采集历史。
    /// </summary>
    private void ConvertEntry(CaptureEntry entry, RecordFormat target)
    {
        string input = CaptureCatalog.FilePath(entry);
        bool animated = VideoPresets.IsAnimated(target);

        RunVideoTask(ffmpeg =>
        {
            var info = RecordProbe.Read(ffmpeg, input);
            if (!info.HasVideo)
                return (null, "这条录屏读不出来（文件可能不在了）：" + Path.GetFileName(input));

            var job = new VideoJob
            {
                Kind = VideoTaskKind.Convert,
                Inputs = new[] { input },
                DurationsMs = new[] { info.DurationMs },
                HasAudio = new[] { info.HasAudio },
                Target = target,
                Width = animated ? Math.Min(info.Width, VideoPresets.AnimatedMaxWidth) : 0,
                Fps = animated
                    ? VideoPresets.AnimatedMaxFps
                    : RecordPlan.NormalizeFps((int)Math.Round(info.Fps)),
                Output = RecordTrimSession.TempOutput(VideoPresets.Extension(target)),
            };

            return job.MissingInput() is { } missing
                ? (null, "原片不在了：" + Path.GetFileName(missing))
                : (job, null);
        }, "录屏 · 转格式", $"已转成 {RecordPlan.FormatName(target)}");
    }

    /// <summary>
    /// 跑一条视频任务：后台探片 / 拼命令 / 跑 ffmpeg（进度窗要能在 UI 线程上刷新、接取消），
    /// 成功后把成品登记进采集历史并刷新列表。<paramref name="build"/> 返回 null 表示前置没过。
    /// </summary>
    private void RunVideoTask(Func<string, (VideoJob? Job, string? Error)> build, string action, string doneText)
    {
        string? ffmpeg = RecordPlan.FindFfmpeg();
        if (ffmpeg == null)
        {
            ToastService.Show("没找到 ffmpeg，这个操作跑不了", "采集历史", 2600, ToastKind.error);
            return;
        }

        // 渲染进度窗摆在采集历史所在那块屏上（窗口只能在 UI 线程上问坐标）
        Int32Rect anchor = default;
        try { anchor = new Int32Rect((int)Left, (int)Top, (int)ActualWidth, (int)ActualHeight); }
        catch (Exception) { /* 还没布局：让它自己居中 */ }

        System.Threading.Tasks.Task.Run(() =>
        {
            string? error = null;
            string part = "";

            try
            {
                var (job, buildError) = build(ffmpeg);
                if (job == null)
                {
                    error = buildError ?? "没法开工";
                    return;
                }

                part = job.PartPath;

                var outcome = RecordRenderRunner.Run(ffmpeg,
                    Path.GetDirectoryName(job.Inputs[0]) ?? job.Output,
                    anchor, job.SourceMs, VideoCompiler.Compile(job));

                if (!outcome.Ok)
                {
                    try { File.Delete(part); } catch { /* 没有就算了 */ }

                    if (!outcome.Discarded && !outcome.Cancelled) error = "没有完成：" + outcome.Error;
                    return;
                }

                if (!File.Exists(part) || new FileInfo(part).Length == 0)
                {
                    try { File.Delete(part); } catch { /* 没有就算了 */ }
                    error = "结果是空的";
                    return;
                }

                File.Move(part, job.Output, true);

                if (RecordTrimSession.RememberFile(job.Output, action, job.Width, job.Height, job.OutputMs) == null)
                    error = "完成但没能登记进历史，文件在：" + job.Output;
            }
            catch (Exception ex)
            {
                AppLog.Warn("CapturePro.History", action + "失败：" + ex.Message);
                error = "失败：" + ex.Message;
                try { if (part.Length > 0) File.Delete(part); } catch { /* 没有就算了 */ }
            }

            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (error != null)
                {
                    ToastService.Show(error, "采集历史", 4200,
                        error.StartsWith("完成但", StringComparison.Ordinal) ? ToastKind.warning : ToastKind.error);
                    return;
                }

                Reload();
                ToastService.Show(doneText, "采集历史", 2000);
            }));
        });
    }

    private void StitchSelected(List<CaptureEntry> selected)
    {
        var paths = selected
            .Where(entry => !entry.IsRecord)
            .Select(entry => CaptureCatalog.AssetPath(entry.Id))
            .Where(File.Exists)
            .ToList();

        if (paths.Count == 0)
        {
            ToastService.Show("选中的记录里没有可拼接的图片", "采集历史", 2200, ToastKind.warning);
            return;
        }

        CollageSession.OpenFiles(paths);
    }

    private void PinSelected(List<CaptureEntry> selected)
    {
        int shown = 0;
        foreach (var entry in selected)
        {
            if (entry.IsRecord) continue;
            if (CapturePinManager.PinHistory(entry) != null) shown++;
        }

        if (shown == 0)
        {
            ToastService.Show("选中的记录里没有可贴回的图片", "采集历史", 2200, ToastKind.error);
            return;
        }

        ToastService.Show($"已贴回 {shown} 张", "采集历史", 1600);
    }

    /// <summary>删除全部勾选（键盘 Delete 与选择栏按钮共用）。</summary>
    private void DeleteSelected()
    {
        var selected = CaptureHistoryPaging.Selected(_all, _selected);
        if (selected.Count == 0) return;

        if (!ConfirmDialog.Confirm(this, "删除选中的记录",
                $"会删除选中的 {selected.Count} 条记录和它们的图片，不能撤销。",
                danger: true, okText: "删除"))
            return;

        _selected.Clear();
        foreach (var entry in selected) CaptureCatalog.Remove(entry.Id);
    }

    // ============ 小工具 ============

    /// <summary>按钮 / 卡片 → 它的行（行内按钮不会自动选中那一行，只能按 DataContext 认）。</summary>
    private static CaptureHistoryRow? RowOf(object? sender) =>
        (sender as FrameworkElement)?.DataContext as CaptureHistoryRow;

}
