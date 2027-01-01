using System.IO;
using System.Text.RegularExpressions;
using LTools.Config;
using LTools.Core;
using LTools.Core.Link;
using LTools.Views;

namespace LTools.Features;

/// <summary>
/// 速记协调器（对应原版 lib/QuickNote.ahk，重构后数据模型：每条速记=独立文件，分类=子目录）。
/// 数据层见 <see cref="NoteRepository"/>；UI 见 <see cref="Views.QuickNoteWindow"/>。
/// CapsLock+N 调 <see cref="Toggle"/>；设置保存后调 <see cref="Refresh"/>。
/// </summary>
internal static class QuickNote
{
    private static QuickNoteWindow? _form;
    private static string? _iniPath;
    private static NoteRepository? _repo;

    /// <summary>附件维护（草稿夹 7 天、孤儿附件与未引用图片进 trash）每天最多跑一次。</summary>
    private static readonly TimeSpan MaintainInterval = TimeSpan.FromDays(1);
    private static readonly TimeSpan DraftKeep = TimeSpan.FromDays(7);
    private static readonly object MaintainGate = new();
    private static System.Threading.Timer? _maintainTimer;

    /// <summary>上次成功维护的 UTC 时间，存在 <c>state/</c> 下。</summary>
    private const string MaintainStampName = "quicknote-maintain.txt";

    /// <summary>启动时初始化（算默认目录 + 建仓库 + 迁移根目录散落旧 .txt）。**只有宿主调**。</summary>
    public static void Initialize(string? iniPath)
    {
        _iniPath = iniPath;
        string root = ComputeDefaultDir(iniPath);
        try { if (!Directory.Exists(root)) Directory.CreateDirectory(root); }
        catch (Exception ex) { CrashLog.Write("QuickNoteInit", ex); }

        _repo = new NoteRepository(root);
        _repo.MigrateLegacyDefaultCategory();
        _repo.MigrateRootScatteredNotes();
        _repo.MigrateTxtToMd();
        StartMaintenanceTimer();
        MaintainIfDue();
    }

    /// <summary>重新扫描分类（设置保存后调用；当前仓库即时扫描，此方法主要用于通知已打开窗口刷新）。</summary>
    public static void Refresh()
    {
        if (_form != null) _form.ReloadFromRepository();
    }

    /// <summary>导入备份后把 <c>ui.json</c> 里的速记置顶 / 上次分类同步到已打开窗口。</summary>
    public static void RefreshAfterImport()
    {
        if (_form == null) return;
        _form.ApplyTopmost(ReadTopmost());
        _form.ApplyCategory(ReadCategory());
    }

    /// <summary>
    /// 宿主刚替脚本 / 动作单元写过一篇速记（新建、改、换分类、删）：通知已打开的窗口跟上。
    /// </summary>
    /// <remarks>
    /// 写速记只发生在宿主进程（<see cref="Core.Link.NoteHost"/>），所以不用文件监视器：
    /// 窗口开着就通知它，没开就什么也不做（下次打开自然读到磁盘上的版本）。
    /// 必须在 UI 线程调用。
    /// </remarks>
    public static void NotesChanged(string? path)
    {
        if (_form != null) _form.ApplyExternalChange(path);
    }

    private static QuickNoteWindow EnsureWindow()
    {
        if (_form != null) return _form;
        if (_repo == null) Initialize(_iniPath);
        var form = new QuickNoteWindow(_repo!);
        form.ApplyTopmost(ReadTopmost());
        form.ApplyCategory(ReadCategory());   // 上次退出时看的分类；没有 / 失效 = 全部
        form.TopmostChanged += (_, on) => SaveTopmost(on);
        form.Closed += (_, _) =>
        {
            if (_form != null) SaveCategory(_form.CurrentCategory);
            _form = null;
            MaintainIfDue();   // 到点才跑；窗口开着时维护一直顺延
        };
        return _form = form;
    }

    /// <summary>
    /// CapsLock+N：窗口没开就打开；开着但不在前台就提到前台；只有它已经是前台窗口时才关闭。
    /// </summary>
    /// <remarks>
    /// 窗口归**普通权限宿主**（<c>docs/architecture.md</c>）：提权进程只把「打开速记」转过去，
    /// 宿主还没连上就先记着（连上补发）——不在提权进程里开第二份，否则 <c>速记/</c> 会有两个写者。
    /// 前台判定与唤起都在宿主 UI 线程（<see cref="Views.WindowFront"/>），钩子回调只表达意图。
    /// </remarks>
    public static void Toggle()
    {
        if (!AppRole.IsUiHost)
        {
            LinkWorker.RequestNote();
            return;
        }

        if (_form != null)
        {
            // 重命名 / 删除分类这类模态框开着时，宿主窗口不算「在前台」：别把弹窗一起关掉。
            bool inFront = Views.WindowFront.IsForeground(_form) || _form.OwnedWindows.Count > 0;
            if (inFront)
            {
                _form.Close();
                _form = null;
                return;
            }
            Views.WindowFront.Bring(_form);
            return;
        }
        Views.WindowFront.Show(EnsureWindow());
    }

    /// <summary>
    /// 打开速记并定位到某一篇（<c>ltools.note</c> 的 open 操作）：按路径或标题找；找不到返回 false 与原因。
    /// 只开窗口（<paramref name="target"/> 为空）也走这里，等价于 <see cref="Toggle"/> 的打开分支。
    /// </summary>
    public static bool TryOpen(string target, string category,
                               out string? error, out string? title, out string? path)
    {
        error = null;
        title = null;
        path = null;
        if (!AppRole.IsUiHost)
        {
            error = "速记窗口在界面宿主里，提权进程不能直接打开";
            return false;
        }

        if (_repo == null) Initialize(_iniPath);

        NoteEntry? entry = null;
        if (!string.IsNullOrWhiteSpace(target))
        {
            entry = NoteActions.Resolve(target.Trim(), category);
            if (entry == null)
            {
                error = "找不到速记：" + target.Trim();
                return false;
            }
        }

        QuickNoteWindow form = EnsureWindow();
        Views.WindowFront.Show(form);
        if (entry == null) return true;

        if (!form.ShowNote(entry))
        {
            error = "已取消切换（当前速记有未保存的修改）";
            return false;
        }
        title = entry.Title;
        path = entry.Path;
        return true;
    }

    /// <summary>上次的置顶状态（<c>configs/ui.json</c>）；读不到 / 还没初始化就当不置顶。</summary>
    private static bool ReadTopmost()
    {
        if (string.IsNullOrEmpty(_iniPath)) return false;
        try { return UiStore.Read(_iniPath).QuickNoteTopmost; }
        catch (Exception ex) { CrashLog.Write("速记置顶状态读取失败", ex); return false; }
    }

    private static void SaveTopmost(bool value)
    {
        if (string.IsNullOrEmpty(_iniPath)) return;
        try { UiStore.Modify(_iniPath, ui => ui.QuickNoteTopmost = value); }
        catch (Exception ex) { CrashLog.Write("速记置顶状态保存失败", ex); }
    }

    /// <summary>上次退出时看的分类；没记过 = 空串 → 窗口回落到「全部」。</summary>
    private static string? ReadCategory()
    {
        if (string.IsNullOrEmpty(_iniPath)) return null;
        try { return UiStore.Read(_iniPath).QuickNoteCategory; }
        catch (Exception ex) { CrashLog.Write("速记分类读取失败", ex); return null; }
    }

    private static void SaveCategory(string category)
    {
        if (string.IsNullOrEmpty(_iniPath)) return;
        try { UiStore.Modify(_iniPath, ui => ui.QuickNoteCategory = category ?? ""); }
        catch (Exception ex) { CrashLog.Write("速记分类保存失败", ex); }
    }

    /// <summary>速记附件维护的执行记录；只在到达 24 小时时才真的扫一遍。</summary>
    private static bool IsMaintainDue() =>
        MaintenanceStamp.IsDue(MaintainStampName, MaintainInterval);

    /// <summary>起一个低频后台定时器：启动后 5 分钟检查一次，之后每小时检查是否到期。</summary>
    private static void StartMaintenanceTimer()
    {
        _maintainTimer ??= new System.Threading.Timer(
            _ => Maintain(), null, TimeSpan.FromMinutes(5), TimeSpan.FromHours(1));
    }

    /// <summary>提醒检查一次（后台跑，不阻塞调用方）；没到期 / 窗口开着 / 已有任务在跑时什么也不做。</summary>
    public static void MaintainIfDue() => _ = Task.Run(Maintain);

    /// <summary>
    /// 速记附件维护：删 7 天前的粘贴草稿夹、把没有对应速记的附件夹和正文已不引用的图片移进 trash。
    /// </summary>
    /// <remarks>
    /// 只在速记窗口没打开时跑：编辑中的正文还没落盘，这时判断「有没有引用」会误搬刚粘贴的图。
    /// 扫描途中窗口被打开也会停下（<see cref="NoteRepository.CollectAttachmentGarbage(Func{bool}?)"/>）。
    /// 同时拿着「写速记」的锁（<see cref="NoteActions.TryEnterWrite"/>）：写速记是「先落正文、再复制图片、
    /// 最后补链接」，中间那一刻图片看起来没人引用，不能在这时扫。
    /// 成功跑完才写时间戳，中途顺延的下一小时还会再来。
    /// </remarks>
    private static void Maintain()
    {
        if (_repo == null || !Monitor.TryEnter(MaintainGate)) return;
        if (!NoteActions.TryEnterWrite())
        {
            Monitor.Exit(MaintainGate);
            return;
        }

        try
        {
            if (_form != null || !IsMaintainDue()) return;

            _repo.CleanDraftAttachments(DraftKeep, () => _form != null);
            _repo.CollectAttachmentGarbage(() => _form != null);

            if (_form != null)
            {
                AppLog.Info("Note", "速记窗口已打开，附件维护顺延到窗口关闭后");
                return;
            }

            // trash 由数据根的每日维护统一清（见 HousekeepingService），这里只管速记附件。
            MaintenanceStamp.Mark(MaintainStampName);
        }
        catch (Exception ex)
        {
            CrashLog.Write("QuickNoteMaintain", ex);
        }
        finally
        {
            NoteActions.ExitWrite();
            Monitor.Exit(MaintainGate);
        }
    }

    private static string ComputeDefaultDir(string? iniPath)
    {
        string baseDir = !string.IsNullOrEmpty(iniPath) ? Path.GetDirectoryName(iniPath)! : AppContext.BaseDirectory;
        return Path.Combine(baseDir, "速记") + Path.DirectorySeparatorChar;
    }
}
