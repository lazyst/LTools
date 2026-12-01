using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using LTools.Core;
using LTools.Native;
using LTools.Views;

namespace LTools.Features.Guide;

/// <summary>
/// 操作指南的录制器：观察键鼠 → 聚成步骤 → 每步抓一张图 → 落盘 <c>guides/&lt;id&gt;/</c>。
/// </summary>
/// <remarks>
/// <para>
/// 跑在提权进程（钩子在哪它在哪），和 <see cref="MacroRecorder"/> 一样是「透明录制」：
/// 录制期间键鼠事件只观察、原样放行，LTools 自己的 CapsLock / 热键 / 手势全部让路。
/// 两者**互斥**（同一时间只能录一种）。
/// </para>
/// <para>
/// 钩子回调里只做三件事：聚类（纯内存）、BitBlt 抓一帧、把写盘 / 编码排进后台任务。
/// 图是「动作发生之前」那一帧，红圈标在点击位置（见 <see cref="GuideShot"/>）；拖动那一步
/// 在关闭时把终点补进同一帧，画成一条带箭头的线。
/// </para>
/// <para>
/// 停止有两条路：浮条上的「结束」按钮（点它不会被录成一步）和 <c>Ctrl+Shift+F2</c>。
/// 上限 500 步 / 30 分钟，到点自动停——防止误开后录一下午把磁盘写爆。
/// </para>
/// </remarks>
internal static class GuideRecorder
{
    /// <summary>最多录多少步（超了自动停）。</summary>
    public const int MaxSteps = 500;

    /// <summary>最长录多久（毫秒，超了自动停）。</summary>
    public const int MaxDurationMs = 30 * 60 * 1000;

    private static readonly object Gate = new();
    private static readonly GuideCluster Cluster = new();
    private static readonly List<GuideStep> Steps = new();
    private static readonly List<Task> Pipeline = new();
    private static readonly Stopwatch Clock = new();

    private static volatile bool _recording;
    private static string _id = "";

    /// <summary>「开始一步」那一刻拍的图与窗口，等这一步关闭时挂上去。</summary>
    private static GuideFrame? _pendingShot;
    private static GuideWindowInfo? _pendingWindow;
    private static int _pendingPid;

    private static bool _stopKeyDown;

    public static bool IsRecording => _recording;

    public static int StepCount
    {
        get { lock (Gate) return Steps.Count; }
    }

    public static int ElapsedMs => _recording ? (int)Clock.ElapsedMilliseconds : 0;

    /// <summary>开始 / 结束（面板磁贴、悬浮按钮、自绑热键都走这个）。</summary>
    public static void Toggle()
    {
        if (_recording) Stop();
        else Start();
    }

    /// <summary>开始录制。拒绝原因要说清楚——按了没反应时用户只能猜。</summary>
    public static void Start()
    {
        if (_recording) return;

        if (MacroRecorder.IsRecording)
        {
            TrayService.Notify("正在录制键鼠回放，先停掉它再录操作指南");
            return;
        }
        if (MacroPlayer.IsPlaying)
        {
            TrayService.Notify("键鼠回放正在进行，无法开始录制操作指南");
            return;
        }
        if (AutomationRunner.IsRunning)
        {
            TrayService.Notify("有动作正在运行，无法开始录制操作指南");
            return;
        }

        lock (Gate)
        {
            if (_recording) return;

            Cluster.Reset();
            Steps.Clear();
            Pipeline.Clear();
            _pendingShot = null;
            _pendingWindow = null;
            _pendingPid = 0;
            _stopKeyDown = false;

            _id = IdFactory.NewId();
            GuideStore.Ensure(_id);

            Clock.Restart();
            _recording = true;
        }

        Ui.Post(GuidePill.ShowPill);
        AppLog.Info("Guide", $"开始录制操作指南（{_id}）");
    }

    /// <summary>结束录制并生成指南（0 步则什么都不留）。</summary>
    public static void Stop() => StopCore(discard: false);

    /// <summary>放弃这次录制（删掉已经落下的图）。</summary>
    public static void Cancel() => StopCore(discard: true);

    private static void StopCore(bool discard)
    {
        GuideDto? doc = null;
        Task[] pending = Array.Empty<Task>();
        string id;

        lock (Gate)
        {
            if (!_recording) return;

            _recording = false;
            Clock.Stop();

            if (Cluster.Flush() is { } last) Complete(last);

            id = _id;
            int elapsed = (int)Clock.ElapsedMilliseconds;

            if (!discard && Steps.Count > 0)
            {
                doc = new GuideDto
                {
                    Id = id,
                    Title = "操作指南 " + DateTime.Now.ToString("MM-dd HH:mm"),
                    CreatedAt = DateTime.Now.ToString("O"),
                    DurationMs = elapsed,
                    Steps = new List<GuideStep>(Steps),
                };
            }

            pending = Pipeline.ToArray();
            Pipeline.Clear();
            Steps.Clear();
        }

        // ↓ 锁外：WPF 副作用、日志、后台落盘。
        Ui.Post(GuidePill.HidePill);
        Ui.Post(CapsLockStateMachine.ResyncLight);   // 录制期间 CapsLock 是放行的，可能切过灯

        if (discard)
        {
            Task.Run(() =>
            {
                // 先把还在编码的图写完，再整目录搬走（别让后台任务往已删除的目录里写）。
                try { Task.WaitAll(pending, 5000); } catch { /* 个别失败无所谓 */ }
                try { GuideStore.Delete(id); } catch { /* 下次启动还能再清 */ }
            });
            AppLog.Info("Guide", "已放弃这次操作指南录制");
            TrayService.Notify("已放弃这次录制");
            return;
        }

        if (doc == null)
        {
            Task.Run(() => GuideStore.Delete(id));
            AppLog.Info("Guide", "结束录制：没有录到操作");
            TrayService.Notify("没有录到操作，指南没有生成");
            return;
        }

        AppLog.Info("Guide", $"录制结束：{doc.Steps.Count} 步 / {doc.DurationMs} ms");

        Task.Run(() =>
        {
            try
            {
                // 等图片编码完、窗口进程名解析完：结果窗一显示就该每步都有图。
                try { Task.WaitAll(pending, 20000); } catch { /* 个别失败只丢那张图 */ }
                GuideStore.Save(doc);

                // 控制台冒烟 / 无 UI 线程的场合没有窗口可开，跳过（真机一定有）。
                if (Ui.Available) GuideWindows.Open(doc.Id);
            }
            catch (Exception ex)
            {
                AppLog.Error("Guide", "保存操作指南失败", ex);
                CrashLog.Write("GuideRecorder.Save", ex);
                ToastService.Show("操作指南保存失败，详见崩溃日志", "操作指南",
                    ToastService.LongMs, ToastKind.error);
            }
        });
    }

    /// <summary>每秒由浮条调一次：到上限就自动停。</summary>
    public static void Tick()
    {
        if (!_recording) return;

        if (StepCount >= MaxSteps)
        {
            TrayService.Notify($"已到 {MaxSteps} 步上限，自动结束录制");
            Stop();
            return;
        }
        if (ElapsedMs >= MaxDurationMs)
        {
            TrayService.Notify("已到 30 分钟上限，自动结束录制");
            Stop();
        }
    }

    // ============ 钩子回调（HookDispatcher 线程） ============

    /// <summary>
    /// 钩子回调内：识别停止组合键 <c>Ctrl+Shift+F2</c>。命中返回 true（吞掉该键）。
    /// </summary>
    /// <remarks>
    /// 只在录制中认。开始录制不占用任何全局键（由用户自己绑内置功能）——所以这里
    /// 不需要「未录制时也能启动」的分支。
    /// </remarks>
    public static bool HandleHotkey(ushort vk, bool isDown, bool isUp)
    {
        if (!_recording)
        {
            if (isUp) _stopKeyDown = false;
            return false;
        }

        if (vk != Win32.VkF2)
        {
            if (isUp) _stopKeyDown = false;
            return false;
        }

        var mods = KeyState.Modifiers();
        if ((mods & (KeyMods.Ctrl | KeyMods.Shift)) != (KeyMods.Ctrl | KeyMods.Shift))
        {
            if (isUp) _stopKeyDown = false;
            return false;
        }

        if (isDown)
        {
            if (_stopKeyDown) return true;   // 自动重复
            _stopKeyDown = true;
            Ui.Post(Stop);
            return true;
        }

        if (isUp && _stopKeyDown)
        {
            _stopKeyDown = false;
            return true;
        }
        return false;
    }

    /// <summary>钩子回调内：记一个鼠标事件（只观察，不改事件本身）。</summary>
    /// <remarks>
    /// 顺序固定：**先结束上一步，再抓新的一步**。抓图槽 <c>_pendingShot</c> 一次只放一张，
    /// 反过来先抓会把新图挂到上一步上。
    /// </remarks>
    public static void ObserveMouse(int msg, int x, int y, int data)
    {
        if (!_recording) return;
        if (GuidePill.ContainsPoint(x, y)) return;   // 点我们自己的浮条不算一步

        lock (Gate)
        {
            if (!_recording) return;
            int now = NowMs;

            int button = msg switch
            {
                Win32.WmLbuttondown or Win32.WmLbuttonup => 1,
                Win32.WmRbuttondown or Win32.WmRbuttonup => 2,
                Win32.WmMbuttondown or Win32.WmMbuttonup => 3,
                _ => 0,
            };

            if (button != 0)
            {
                long hwnd = WindowAt(x, y);
                GuideStep? closed;
                bool begin;

                if (msg is Win32.WmLbuttondown or Win32.WmRbuttondown or Win32.WmMbuttondown)
                {
                    begin = Cluster.MouseDown(now, x, y, button, hwnd, out closed);
                }
                else
                {
                    closed = Cluster.MouseUp(now, x, y, button);
                    begin = false;
                }

                if (closed != null) Complete(closed);
                if (begin) Capture(x, y, hwnd);
                return;
            }

            if (msg == Win32.WmMousemove)
            {
                Cluster.MouseMove(now, x, y);
                return;
            }

            if (msg == Win32.WmMousewheel)
            {
                int delta = data >> 16;   // 高 16 位：一格 120
                if (delta == 0) return;

                long hwnd = WindowAt(x, y);
                bool begin = Cluster.Wheel(now, x, y, delta / 120, hwnd, out GuideStep? closed);
                if (closed != null) Complete(closed);
                if (begin) Capture(x, y, hwnd);
            }
        }
    }

    /// <summary>钩子回调内：记一个键盘事件（只观察，不改事件本身）。</summary>
    public static void ObserveKey(ushort vk, bool down)
    {
        if (!_recording) return;

        Win32.GetCursorPos(out var pt);

        lock (Gate)
        {
            if (!_recording) return;
            int now = NowMs;
            long hwnd = ForegroundRoot();

            bool begin = Cluster.Key(now, pt.X, pt.Y, vk, down, KeyState.Modifiers(), hwnd,
                out GuideStep? closed);

            if (closed != null) Complete(closed);
            if (begin) Capture(pt.X, pt.Y, hwnd);
        }
    }

    // ============ 内部 ============

    private static int NowMs => (int)Clock.ElapsedMilliseconds;

    /// <summary>抓「这一步发生之前」那一帧（同步只做 BitBlt，编码在后台）。</summary>
    private static void Capture(int x, int y, long hwnd)
    {
        _pendingShot = GuideShot.Capture(x, y);
        _pendingWindow = Describe(hwnd, out _pendingPid);
    }

    /// <summary>把聚类交回的一步写进文档：编号、窗口、图，并排后台任务。</summary>
    private static void Complete(GuideStep step)
    {
        step.Index = Steps.Count + 1;
        step.Window = _pendingWindow;

        GuideFrame? shot = _pendingShot;
        int pid = _pendingPid;
        _pendingShot = null;
        _pendingWindow = null;
        _pendingPid = 0;

        // 输入那一步要的是「打完字之后」的画面——读者得看见输入了什么。
        // 这里补拍一张、不画红圈；关闭发生在下一次输入**交给目标程序之前**，所以还能拍到刚打完的样子。
        if (shot != null && step.Kind == GuideStepKind.Typing)
        {
            Win32.GetCursorPos(out var pt);
            if (GuideShot.Capture(pt.X, pt.Y, mark: false) is { } after)
            {
                shot.Image.Dispose();
                shot = after;
            }
        }

        // 拖动那一步抓的是「按下那一刻」，终点要到抬起才知道：补进这一帧，画成一条到终点的箭头。
        if (shot != null && step.Kind == GuideStepKind.Drag)
            shot = shot with { ToX = step.ToX, ToY = step.ToY };

        if (shot != null)
        {
            step.Image = GuideStore.ImageRel(step.Index);
            string path = GuideStore.ImagePath(_id, step.Image);
            Pipeline.Add(Task.Run(() => GuideShot.Save(shot, path)));
        }

        if (step.Window != null && pid != 0)
        {
            var info = step.Window;
            Pipeline.Add(Task.Run(() => info.Exe = ExeOf(pid)));
        }

        Steps.Add(step);

        int count = Steps.Count;
        Ui.Post(() => GuidePill.SetStepCount(count));
    }

    /// <summary>光标下的顶层根窗口（跟随 owner 链：弹出菜单也算它所属的那个程序）。</summary>
    private static long WindowAt(int x, int y) => RootOwner(Win32.TopLevelWindowAtPoint(x, y));

    private static long ForegroundRoot() => RootOwner(Win32.GetForegroundWindow());

    private static long RootOwner(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return 0;
        IntPtr owner = Win32.GetAncestor(hwnd, Win32.GaRootOwner);
        return (owner != IntPtr.Zero ? owner : hwnd).ToInt64();
    }

    /// <summary>窗口的标题 / 类名（都只读窗口元数据，钩子线程里也便宜）；进程名在后台补。</summary>
    private static GuideWindowInfo? Describe(long hwndValue, out int pid)
    {
        pid = 0;
        var hwnd = new IntPtr(hwndValue);
        if (hwnd == IntPtr.Zero) return null;

        Win32.GetWindowThreadProcessId(hwnd, out uint id);
        pid = (int)id;
        return new GuideWindowInfo
        {
            Title = WindowFinder.GetText(hwnd),
            Class = WindowFinder.GetClass(hwnd),
        };
    }

    /// <summary>pid → 进程名（<c>chrome.exe</c>），带缓存；解析不到返回空串。</summary>
    private static string ExeOf(int pid)
    {
        if (pid <= 0) return "";
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.ProcessName + ".exe";
        }
        catch
        {
            return "";
        }
    }
}
