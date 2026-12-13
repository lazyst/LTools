using System;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using LTools.Core;
using LTools.Features;

namespace LTools.Views;

/// <summary>
/// 速记的实时监听：别的程序（资源管理器、编辑器、脚本）改了磁盘上的速记，窗口跟着更新。
/// </summary>
/// <remarks>
/// <para>监听 <c>速记/</c> 整棵树：<c>.md</c> 文件（正文 / 改名 / 删除）与速记根下一层的分类目录都算。
/// 一次外部写入常连发多个事件（写入 + 改名 + 删旧名），事件先落进 <see cref="DiskSettle"/> 的静默期，
/// 稳定后只处理一次。</para>
/// <para>「动不动编辑器」不靠事件类型判断，只看内容：磁盘正文与编辑器当前基于的那一版
/// （<see cref="NoteEntry.Body"/>）一致就只刷列表——自己保存写出的内容因此不会回灌，也不会自激。</para>
/// <para>本地有未保存改动时一律不覆盖：问一次「重新载入 / 保留我的」，同一版磁盘内容只问一次。</para>
/// </remarks>
public partial class QuickNoteWindow
{
    /// <summary>外部写入的静默期：这段时间内不再来事件才处理（一次写入 + 改名只算一次）。</summary>
    private static readonly TimeSpan DiskSettle = TimeSpan.FromMilliseconds(300);

    private FileSystemWatcher? _noteWatch;
    private DispatcherTimer? _diskTimer;

    /// <summary>窗口关了：监听与排队中的处理一律作废（关窗后不再碰控件）。</summary>
    private bool _watchClosed;

    /// <summary>用户已经做过选择的那一版磁盘正文（「重新载入 / 保留我的」只问一次）。</summary>
    private string? _externalSeenBody;

    /// <summary>外部删除当前笔记后用户选了「保留我的」：同一个「文件已不在」只问一次。</summary>
    private bool _externalGoneSeen;

    /// <summary>磁盘变化的静默重载次数（冒烟断言「自己保存不回灌」「连发只重载一次」）。</summary>
    internal int DiskReloadCount { get; private set; }

    /// <summary>「重新载入 / 保留我的」问过几次（冒烟断言同一版磁盘内容只问一次）。</summary>
    internal int DiskPromptCount { get; private set; }

    private void StartNoteWatch()
    {
        StopNoteWatch();
        _watchClosed = false;

        _diskTimer = new DispatcherTimer { Interval = DiskSettle };
        _diskTimer.Tick += (_, _) =>
        {
            _diskTimer?.Stop();
            HandleDiskChange();
        };

        try
        {
            var watcher = new FileSystemWatcher(_repo.Root)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName
                               | NotifyFilters.LastWrite | NotifyFilters.Size,
            };
            watcher.Changed += (_, e) => QueueWatchEvent(e.FullPath);
            watcher.Created += (_, e) => QueueWatchEvent(e.FullPath);
            watcher.Deleted += (_, e) => QueueWatchEvent(e.FullPath);
            watcher.Renamed += (_, e) =>
            {
                QueueWatchEvent(e.OldFullPath);
                QueueWatchEvent(e.FullPath);
            };
            // 事件缓冲溢出（一次搬进来成百上千篇）：当整棵树都变了，全量重看一遍
            watcher.Error += (_, _) =>
                Dispatcher.BeginInvoke(new Action(ScheduleDiskCheck), DispatcherPriority.Background);
            watcher.EnableRaisingEvents = true;
            _noteWatch = watcher;
        }
        catch (Exception ex)
        {
            // 监听起不来只影响「实时更新」：宿主自己的写入仍会经 QuickNote.NotesChanged 通知到
            CrashLog.Write("速记文件监听启动失败", ex);
        }
    }

    private void StopNoteWatch()
    {
        _watchClosed = true;
        try
        {
            if (_noteWatch != null)
            {
                _noteWatch.EnableRaisingEvents = false;
                _noteWatch.Dispose();
            }
        }
        catch
        {
            // 关窗时监听已经失效：没有残留要清
        }
        _noteWatch = null;
        _diskTimer?.Stop();
        _diskTimer = null;
    }

    /// <summary>监听回调跑在文件监听线程：只投递，不碰控件。</summary>
    private void QueueWatchEvent(string path)
    {
        if (!IsWatchedPath(path)) return;
        Dispatcher.BeginInvoke(new Action(ScheduleDiskCheck), DispatcherPriority.Background);
    }

    /// <summary>只看 <c>.md</c> 与速记根下一层的分类目录；附件夹里的图片 / 别的文件不引起重扫。</summary>
    private bool IsWatchedPath(string path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        try
        {
            if (path.EndsWith(NoteRepository.Extension, StringComparison.OrdinalIgnoreCase)) return true;

            string trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string? parent = Path.GetDirectoryName(trimmed);
            if (parent == null) return false;
            string root = Path.GetFullPath(_repo.Root)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.Equals(Path.GetFullPath(parent)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                root, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;   // 畸形路径：不值得为它重扫
        }
    }

    /// <summary>把防抖计时重新起一遍：静默期内又来事件就顺延，稳定后才处理一次。</summary>
    private void ScheduleDiskCheck()
    {
        if (_watchClosed || _diskTimer == null) return;
        _diskTimer.Stop();
        _diskTimer.Start();
    }

    /// <summary>宿主写完速记（<c>lt.Notes</c>）后的通知：与文件监听走同一条处理。</summary>
    /// <param name="path">宿主刚落盘的那一篇（只说明来由；处理按磁盘现状整体看，分类 / 列表一并刷新）。</param>
    public void ApplyExternalChange(string? path) => HandleDiskChange();

    /// <summary>磁盘上的速记变了：先刷分类与列表，再按当前笔记决定动不动编辑器。</summary>
    private void HandleDiskChange()
    {
        if (_watchClosed) return;
        // 有模态框开着（保存确认 / 删除确认 / 本方法自己问的选择）：等它关掉再看，别在弹窗上面再叠一扇
        if (OwnedWindows.Count > 0)
        {
            ScheduleDiskCheck();
            return;
        }
        // 宿主正在写速记（lt.Notes 在链路线程上落盘）：等它写完再看，别读到半截正文
        if (!NoteActions.TryEnterWrite())
        {
            ScheduleDiskCheck();
            return;
        }
        NoteActions.ExitWrite();

        string? category = CategoryBox.SelectedItem as string;
        PopulateCategoryBox(category ?? NoteRepository.AllCategories);
        ReloadList();

        NoteEntry? current = _current;
        if (current == null || string.IsNullOrEmpty(current.Path)) return;   // 新建还没落盘：没有磁盘版本可跟

        NoteEntry? fresh = _repo.Load(current.Path);
        if (fresh == null)
        {
            OnCurrentNoteGone(current);
            return;
        }

        // 磁盘正文仍是编辑器基于的那一版（自己保存 / 同内容写回）：只刷了列表，编辑器不动
        if (string.Equals(fresh.Body, current.Body, StringComparison.Ordinal)) return;

        if (!_dirty)
        {
            ReloadFromDisk(fresh);   // 没有本地改动：静默换成磁盘版本
            return;
        }

        AskReloadOrKeep(fresh);
    }

    /// <summary>
    /// 本地有未保存改动、磁盘又被外部改过：问一次「重新载入（丢本地改动）/ 保留我的」。
    /// 同一版磁盘内容只问一次；用户选「保留我的」后保存仍走既有的覆盖确认。
    /// </summary>
    private void AskReloadOrKeep(NoteEntry fresh)
    {
        _externalPath = fresh.Path;
        StatusBar.Text = "磁盘已更新（外部写入）· 保存前会确认";
        UpdateSaveState();   // 状态区：磁盘已更新

        if (string.Equals(fresh.Body, _externalSeenBody, StringComparison.Ordinal)) return;
        _externalSeenBody = fresh.Body;
        DiskPromptCount++;

        bool reload = ConfirmDialog.Confirm(this, "速记",
            "「" + DisplayName(fresh) + "」在磁盘上已被外部修改。重新载入会用磁盘版本替换编辑区，未保存的改动将丢失；"
            + "保留我的则继续编辑，保存前再确认一次。",
            okText: "重新载入", cancelText: "保留我的");
        if (reload)
        {
            ReloadFromDisk(fresh);
            return;
        }

        StatusBar.Text = "磁盘已更新（外部写入）· 保留编辑中的内容，保存前会确认";
        UpdateSaveState();
        // 弹框期间磁盘可能又变了：同一版会被 _externalSeenBody 挡掉，新一轮才再问
        HandleDiskChange();
    }

    /// <summary>当前这篇在磁盘上没了（外部删除 / 改名 / 移走）：清空或保留，看有没有未保存改动。</summary>
    private void OnCurrentNoteGone(NoteEntry current)
    {
        if (!_dirty)
        {
            // 没有本地改动：编辑区清空，列表已经刷掉了这一条
            _current = null;
            _externalPath = null;
            _externalSeenBody = null;
            _externalGoneSeen = false;
            NewNote();
            StatusBar.Text = "这条速记已在外部删除";
            return;
        }

        // 有未保存改动：不写回、不清空；保存会按原文件名重新写出一份（不是把删除变成清空）
        _externalPath = current.Path;
        StatusBar.Text = "这条速记已在外部删除 · 保存会按原文件名重新建一份";
        UpdateSaveState();
        if (_externalGoneSeen) return;
        _externalGoneSeen = true;
        DiskPromptCount++;

        // Esc / 取消 = 保留我的（内容只有编辑器里这一份，安全的一边给取消键）
        bool close = ConfirmDialog.Confirm(this, "速记",
            "「" + DisplayName(current) + "」已在外部删除。保留我的会继续编辑，保存时按原文件名重新写出一份；"
            + "关闭这篇会清空编辑区。",
            okText: "关闭这篇", cancelText: "保留我的");
        if (!close) return;

        _current = null;
        _externalPath = null;
        _externalSeenBody = null;
        _externalGoneSeen = false;
        NewNote();
        StatusBar.Text = "这条速记已在外部删除";
    }

    /// <summary>
    /// 把编辑器换成磁盘版本（干净时的静默重载 / 用户选「重新载入」）：
    /// 保住光标的行与列、视口顶部那一行，不弹提示、不抢焦点。
    /// </summary>
    private void ReloadFromDisk(NoteEntry fresh)
    {
        int caretLine = BodyBox.TextArea.Caret.Line;
        int caretColumn = BodyBox.TextArea.Caret.Column;
        int topLine = TopSourceLine();
        bool keepPreview = _previewMode;
        // 静默重载不抢焦点：预览重渲染会把焦点给预览，先记住原来在哪，若被抢走就还回去
        IInputElement? focusedBefore = IsKeyboardFocusWithin ? Keyboard.FocusedElement : null;

        _loading = true;
        _current = fresh;
        _attachmentDir = AttachmentFolderOf(fresh.Path);
        _dirty = false;
        _externalPath = null;
        _externalSeenBody = null;
        _externalGoneSeen = false;
        TitleBox.Text = fresh.Title;
        BodyBox.Text = fresh.Body;
        _loading = false;
        UpdateBodyPlaceholder();

        // 光标按行 / 列还原：外部在上方插了行时光标仍停在同一处
        var document = BodyBox.Document;
        int line = Math.Clamp(caretLine, 1, Math.Max(1, document.LineCount));
        var documentLine = document.GetLineByNumber(line);
        BodyBox.CaretOffset = documentLine.Offset + Math.Min(Math.Max(0, caretColumn - 1), documentLine.Length);

        if (keepPreview)
        {
            EnterPreview();   // 预览里换成磁盘版本，沿用预览自己的滚动位置
        }
        else
        {
            BodyBox.UpdateLayout();
            ScrollEditorToLine(topLine);   // 按视口顶部那一行对齐：正文变了也不跳回顶部
        }

        if (focusedBefore is UIElement prior && prior.IsVisible
            && ReferenceEquals(Keyboard.FocusedElement, PreviewBox))
            prior.Focus();   // 原来在标题 / 查找框里：把焦点还回去

        StatusBar.Text = "磁盘已更新 · 已载入最新版本";
        UpdateSaveState();
        DiskReloadCount++;
    }

    /// <summary>提示框里用哪句名字：优先标题，没有标题就用文件名。</summary>
    private static string DisplayName(NoteEntry entry)
        => string.IsNullOrEmpty(entry.Title) ? Path.GetFileNameWithoutExtension(entry.Path) : entry.Title;
}
