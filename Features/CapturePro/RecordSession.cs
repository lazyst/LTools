using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using LTools.Core;
using LTools.Features;
using LTools.Hooks;
using LTools.Native;
using LTools.Views;
using LTools.Views.CapturePro;

namespace LTools.Features.CapturePro;

/// <summary>一次录屏的结果：成功时带着采集历史里的那条记录。</summary>
internal sealed class RecordOutcome
{
    public CaptureEntry? Entry { get; init; }

    public string Path { get; init; } = "";

    /// <summary>真正用上的编码器名（<c>h264_nvenc</c> / <c>libx265</c> …）：硬件开不起来时会回退。</summary>
    public string Encoder { get; init; } = "";

    public bool Saved => Entry != null;
}

/// <summary>
/// 录屏的唯一入口：定区域 → 倒计时 → 控制条 + 抓帧编码 → 进采集历史。
/// </summary>
/// <remarks>
/// <para>
/// 跑在**后台线程**（内置功能由 <c>FeatureRunner</c> 丢到线程池）：所有窗口都在
/// <c>Dispatcher</c> 上建 / 关，抓帧与编码不占 UI 线程（UI 线程还挂着低级鼠标钩子）。
/// </para>
/// <para>
/// 帧率、时长的权威在 <see cref="RecordEngine"/>；这里只管「录哪儿 / 录成什么 / 存到哪」。
/// 录屏文件先落在 <c>cache/record/</c>（运行缓存），成功后由
/// <see cref="CaptureCatalog.CreateRecord"/> 搬进 <c>captures/records/</c> 并记一条。
/// </para>
/// </remarks>
internal static class RecordSession
{
    private static int _busy;

    /// <summary>正在录（同一时间只允许一次，避免两条管道抢同一块屏幕）。</summary>
    public static bool IsRecording => Volatile.Read(ref _busy) != 0;

    /// <summary>
    /// 录一次。用户取消（框选 / 倒计时 / 控制条）时返回未保存的结果。
    /// </summary>
    /// <param name="area">
    /// 已经定好的录制区域（屏幕物理像素）。截图覆盖层的「录屏」用它——那一块就是用户刚框的选区，
    /// 不必再弹一次框选（也不该弹：覆盖层刚关掉）。null = 按 <paramref name="plan"/> 自己定区域。
    /// </param>
    public static RecordOutcome TryRun(Window? owner, RecordPlan plan, Int32Rect? area = null)
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
        {
            ToastService.Show("已经在录屏了", "录屏", 1800, ToastKind.info);
            return new RecordOutcome();
        }

        try
        {
            return RunCore(owner, plan, area);
        }
        finally
        {
            Volatile.Write(ref _busy, 0);
        }
    }

    private static RecordOutcome RunCore(Window? owner, RecordPlan plan, Int32Rect? fixedArea)
    {
        var app = Application.Current;
        if (app == null) throw new InvalidOperationException("界面未初始化，无法录屏");

        string? ffmpeg = RecordPlan.FindFfmpeg();
        if (ffmpeg == null)
            throw new InvalidOperationException(
                "没找到 ffmpeg：发布包里的 runtime\\ffmpeg\\ffmpeg.exe 不在了，也可以装一个 ffmpeg 放进 PATH"
                + "（开发环境跑 tools\\fetch-ffmpeg.ps1 重新下载）");

        // 硬件编码器探测要起六个 ffmpeg 试编（约一两秒，一次进程只跑一次）：趁框选 / 面板待命 /
        // 倒计时这些「用户还在操作」的时段先探，点「开始」时直接拿结果——否则这几秒会结结实实挡在开录前面。
        RecordEncoders.Prewarm(ffmpeg);

        var area = fixedArea ?? PickArea(app, plan, owner);
        if (area.Width < 2 || area.Height < 2) return new RecordOutcome();   // 用户取消了框选

        // 磁盘余量先看一眼：录到一半才发现写不下，是最气人的失败方式
        long free = RecordStorage.FreeBytes(AppPaths.DataRoot);
        if (free > 0 && free < RecordStorage.MinFreeBytes)
            throw new InvalidOperationException(
                "磁盘剩余空间不足 500 MB，先清理一下再录屏（录屏要先写进缓存目录）");

        if (free > 0 && free < RecordStorage.WarnFreeBytes)
        {
            int left = RecordStorage.MinutesLeft(free, plan.Options.VideoQuality,
                RecordOptions.ClarityHeight(plan.Options.Clarity), plan.EffectiveFps);
            ToastService.Show(
                $"磁盘只剩 {free / (1024.0 * 1024 * 1024):0.0} GB，按当前画质大约还能录 {left} 分钟",
                "录屏", 4200, ToastKind.warning);
        }

        // 一次录制一个会话目录（分片 / 两路 WAV / 收尾中间产物都在里面）；
        // 方法退出时整目录收掉——成品已经搬进采集历史，剩下的都是临时文件。
        using var session = SessionScope.Begin();
        string dir = session.Dir;
        string temp = Path.Combine(dir, RecordRecovery.FragmentName);

        var controller = new RecordController();
        var gate = plan.PromptStart ? new RecordStartGate() : null;
        var bar = ShowBar(area, plan, controller, gate);

        // 面板先摆着（Snow Shot 的录屏入口）：等用户点那个红圈；点 ✕ / 关窗都算取消。
        if (gate != null)
        {
            while (!gate.Started && !gate.Cancelled && !controller.Finished) Thread.Sleep(30);
            if (!gate.Started)
            {
                CloseBar(bar);
                return new RecordOutcome();
            }

            // 空闲期用户可以拖区域框改尺寸 / 挪位置：这里取定稿的选区（Area 只在 UI 线程上写）。
            var chosen = bar == null ? area : app.Dispatcher.Invoke(() => bar.Area);
            if (chosen.Width >= 2 && chosen.Height >= 2 && chosen != area)
            {
                area = chosen;
                if (bar != null) app.Dispatcher.Invoke(() => bar.ApplyArea(chosen));
            }
        }

        // 抓屏引擎也先建起来：WGC 建 D3D 设备 + 采集项实测要 400 ms 上下，
        // 让它和倒计时 / 摄像头 / 声音并行跑，别挡在开录第一帧前面（和编码器预热同一个道理）。
        var captureTask = Task.Run(() =>
        {
            var tried = WgcCapture.TryCreate(area, out string? problem);
            if (tried == null)
                AppLog.Info("CapturePro.Record", "抓屏：GDI BitBlt（WGC 不可用：" + problem + "）");
            return tried;
        });

        bool countdownOk = plan.Countdown <= 0 || RunCountdown(area, plan.Countdown);

        // 倒计时（以及上面那些等待）期间已经建好了，这里只是取结果；起不来就是 GDI
        IRecordCapture? capture = null;
        try { capture = captureTask.Result; }
        catch (Exception ex) { AppLog.Warn("CapturePro.Record", "抓屏引擎预热失败：" + ex.Message); }

        if (!countdownOk)
        {
            capture?.Dispose();
            CloseBar(bar);
            return new RecordOutcome();
        }

        // 编码器：探测在面板待命期间已经跑起来了（见上面的 Prewarm），这里通常直接拿到结果，
        // 再按意图挑一个；进程真的起不来时 RecordEngine 会换软件编码器重开一次
        string encoder = RecordEncoders.Pick(plan.Options.Codec, RecordEncoders.Probe(ffmpeg));

        // 摄像头：先要面板空闲期预览里那个（已经开着、方向也是用户刚摆好的），
        // 没有再自己开；打不开只是少个画中画，录制继续
        string? cameraProblem = null;
        RecordCamera? camera = TakeBarCamera(bar);
        if (camera == null) camera = RecordCamera.TryStart(plan.Options, out cameraProblem);
        if (cameraProblem != null)
            ToastService.Show(cameraProblem + "，只录画面", "录屏", 3200, ToastKind.warning);

        // 声音：同样「打不开就少一路」，不挡录制
        RecordAudio? audio = null;
        if (plan.Options.HasAudio)
        {
            audio = RecordAudio.Start(dir, plan.Options, controller);
            if (audio.Warning != null && !audio.Any)
                ToastService.Show("没有录到声音：" + audio.Warning, "录屏", 3600, ToastKind.warning);
            else if (audio.Warning != null)
                AppLog.Warn("CapturePro.Record", "部分声音通道打不开：" + audio.Warning);

            // 电平表：把这次的两条音轨交给控制条（增益弹层每 200ms 读一次原始峰值）。
            // 控制条是 WPF 窗口，只能从 UI 线程碰。
            if (bar != null && audio.Any)
            {
                var captured = audio;
                try { app.Dispatcher.Invoke(() => bar.AttachAudio(captured)); }
                catch (Exception ex) { AppLog.Warn("CapturePro.Record", "接上电平表失败：" + ex.Message); }
            }
        }

        var engine = new RecordEngine(ffmpeg, area, plan, temp, controller, encoder, camera);

        // 跟随鼠标：先定「第一帧抓哪儿」的视口（居中到光标、夹在显示器里）；
        // 成品尺寸仍是选区，抓到的画面按选区尺寸缩放后再编码。
        RecordFollowMotion? motion = null;
        var viewport = area;
        if (plan.FollowMouse) motion = CreateFollow(area, plan, out viewport);

        var border = ShowBorder(viewport);
        var tracker = new RecordTracker(border, controller, motion, area, viewport);
        if (motion != null) engine.FollowArea = () => tracker.CurrentArea;

        // 录制时钟与「录制中」外观都从编码器就绪那一刻才算：面板 / 编码器启动的耗时不进成品时间轴，
        // 视频开头也就不会是一段冻结画面。切界面状态要截冻结画面 + 建标注层，投递过去别挡第一帧。
        bool started = false;
        engine.OnReady = () =>
        {
            if (started) return;   // 硬件编码器失败重开时会再回调一次，只认第一次
            started = true;

            controller.Start();

            var panel = bar;
            if (panel == null) return;

            try { app.Dispatcher.BeginInvoke(new Action(panel.BeginRecording)); }
            catch (Exception ex) { AppLog.Warn("CapturePro.Record", "切换面板录制态失败：" + ex.Message); }
        };

        bool ok;
        try
        {
            RecordWheelFeed.SetActive(true);

            // 建好的抓屏交给引擎（Run 退出时由它释放）；交出去之后 capture 置空，别重复释放
            engine.UseCapture(capture);
            capture = null;

            ok = engine.Run();
        }
        finally
        {
            RecordWheelFeed.SetActive(false);

            // 还没交给引擎（上面几步抛了）：自己收掉，别留着 D3D 设备
            try { capture?.Dispose(); } catch (Exception ex) { AppLog.Warn("CapturePro.Record", "关抓屏失败：" + ex.Message); }

            // 抓帧循环不论怎么退出（完成 / 取消 / 异常），看护线程与边框都得收掉
            tracker.Stop();
            CloseBorder(border);

            // 音轨先停：停完才有完整的 WAV（收尾要按活动时长补齐）
            try { audio?.Stop(); } catch (Exception ex) { AppLog.Warn("CapturePro.Record", "停音轨失败：" + ex.Message); }
            try { camera?.Dispose(); } catch (Exception ex) { AppLog.Warn("CapturePro.Record", "关摄像头失败：" + ex.Message); }
        }

        CloseBar(bar);

        if (controller.Cancelled)
        {
            DeleteAudio(audio);
            ToastService.Show("已取消录屏", "录屏", 1600, ToastKind.info);
            return new RecordOutcome();
        }

        if (!ok || engine.Frames == 0)
        {
            // 有帧 = 录到过东西：分片本来就能播，抢救进历史，别把整段丢掉
            if (engine.Frames > 0)
                return Salvage(ffmpeg, dir, temp, area, plan, engine, audio, controller, session);

            DeleteAudio(audio);
            throw new InvalidOperationException("录屏失败：" + (engine.Error ?? "没有录到画面"));
        }

        // 音轨只是混音素材，成品出来就删；增益按当前设置按轨套（录制中拖动滑块对整条轨生效）
        var trackPaths = new List<string>();
        var trackGains = new List<int>();
        if (!plan.IsAnimated && audio != null)
        {
            foreach (var track in audio.Tracks)
            {
                trackPaths.Add(track.Path);
                trackGains.Add(track.Source == RecordAudioSource.Microphone
                    ? plan.Options.MicrophoneGainDb
                    : plan.Options.SystemAudioGainDb);
            }
        }

        // 收尾（重封装 + 混音）走渲染进度对话框：失败 / 取消停在那儿等用户选重试 / 保留源文件 / 丢弃
        string file = FinalizeWithProgress(ffmpeg, dir, temp, area, engine.DurationMs, plan,
            trackPaths, trackGains);
        if (file.Length == 0)
        {
            DeleteAudio(audio);
            ToastService.Show("已丢弃这次录屏", "录屏", 2000, ToastKind.info);
            return new RecordOutcome();
        }

        string extension = "mp4";

        if (plan.IsAnimated)
        {
            string target = Path.Combine(dir, "anim." + plan.Extension);
            if (TryConvertAnimated(ffmpeg, file, plan, target, out string convertError))
            {
                DeleteFile(temp);
                file = target;
                extension = plan.Extension;
            }
            else
            {
                AppLog.Warn("CapturePro.Record", $"{RecordPlan.FormatName(plan.Format)} 转换失败：" + convertError);
                ToastService.Show(
                    $"{RecordPlan.FormatName(plan.Format)} 转换失败，已保存为 MP4：" + convertError,
                    "录屏", 4200, ToastKind.warning);
            }
        }

        // 时长 / 尺寸以文件为准（抓帧掉过帧时「帧数 ÷ 帧率」会比文件长）
        var media = RecordProbe.Read(ffmpeg, file);
        int durationMs = media.DurationMs > 0 ? media.DurationMs : engine.DurationMs;
        int width = media.HasVideo ? media.Width : area.Width;
        int height = media.HasVideo ? media.Height : area.Height;

        var entry = CaptureCatalog.CreateRecord(width, height, "录屏", extension,
            durationMs, file, engine.Poster);

        // 音轨只是混音素材，成品出来就删
        DeleteAudio(audio);

        if (entry == null)
        {
            // 目录写不进去（磁盘满 / 权限）：保住会话目录，至少让用户知道文件在哪
            session.Keep();
            throw new InvalidOperationException(
                "录制文件保存失败（写不进 captures/records），文件还在：" + file);
        }

        var extras = new List<string>();
        string summary = plan.Options.Summary();
        if (summary.Length > 0) extras.Add(summary);
        extras.Add(RecordEncoders.Label(engine.Encoder));

        ToastService.Show(
            $"{RecordPlan.FormatClock(durationMs)} · {width} × {height} · {string.Join(" · ", extras)}"
            + " · 已存进采集历史",
            "录屏", 3600, ToastKind.success,
            onClick: OpenRecordsFolder, actionText: "打开文件夹");

        // 不是用户点的停止（磁盘快满 / 自动停止）：结果提示之外再说一句为什么停了
        if (controller.StopReason.Length > 0)
        {
            ToastService.Show(controller.StopReason + "，已自动停止并保存", "录屏", 4200, ToastKind.warning,
                onClick: OpenRecordsFolder, actionText: "打开文件夹", key: "record-stop-reason");
        }

        if (plan.Options.TrimAfterRecord && extension == "mp4") OpenTrim(entry);

        // 导出完成通知（上游 notify_after_export_completes，默认关）：另给一条带「打开文件夹」的提示，
        // 与上面那条结果提示分开（用户关掉结果提示后仍能看到导出完成）。
        if (plan.Options.NotifyAfterExport)
        {
            ToastService.Show("录屏已导出 · " + Path.GetFileName(CaptureCatalog.FilePath(entry)),
                "录屏", 4000, ToastKind.success, onClick: OpenRecordsFolder, actionText: "打开文件夹",
                key: "record-export");
        }

        // 录完自动收起面板（上游 auto_exit_after_recording_ends，默认关）
        if (plan.Options.AutoExitAfterRecording) CloseBar(bar);

        return new RecordOutcome
        {
            Entry = entry,
            Path = CaptureCatalog.FilePath(entry),
            Encoder = engine.Encoder,
        };
    }

    /// <summary>
    /// 录制中途失败（编码器挂掉 / 驱动重置 / 磁盘写满）：已经写出的分片本来就能播，
    /// 重封装后作为「录屏（编码中断）」进采集历史——不能因为收尾失败就把录到的东西删了。
    /// </summary>
    /// <remarks>
    /// 连重封装也失败就直接用分片；连登记都写不进去（磁盘满 / 目录不可写）时<b>不删</b>会话目录，
    /// 提示里给出文件路径，让人还有机会自己救。
    /// </remarks>
    private static RecordOutcome Salvage(string ffmpeg, string dir, string temp, Int32Rect area,
        RecordPlan plan, RecordEngine engine, RecordAudio? audio, RecordController controller,
        SessionScope session)
    {
        DeleteAudio(audio);

        string final = Path.Combine(dir, "salvage.mp4");
        string file = temp;
        if (RunFfmpeg(ffmpeg, RecordPlan.FinalizeArgs(temp, final), out string remuxError)
            && File.Exists(final) && new FileInfo(final).Length > 0)
        {
            file = final;
        }
        else if (remuxError.Length > 0)
        {
            AppLog.Warn("CapturePro.Record", "中断抢救重封装失败（沿用分片）：" + remuxError);
        }

        var media = RecordProbe.Read(ffmpeg, file);
        int durationMs = media.DurationMs > 0 ? media.DurationMs : engine.DurationMs;
        int width = media.HasVideo ? media.Width : area.Width;
        int height = media.HasVideo ? media.Height : area.Height;

        string reason = controller.StopReason.Length > 0 ? controller.StopReason
            : engine.Error ?? "编码中断";

        var entry = CaptureCatalog.CreateRecord(width, height, "录屏（编码中断）", "mp4",
            durationMs, file, engine.Poster);

        if (entry == null)
        {
            session.Keep();
            AppLog.Warn("CapturePro.Record", "中断抢救没能写进采集历史，保留缓存文件：" + file);
            ToastService.Show($"录制中断，没能存进采集历史；文件还在：{file}", "录屏", 6000, ToastKind.error);
            return new RecordOutcome { Path = file, Encoder = engine.Encoder };
        }

        ToastService.Show(
            $"{reason} · 已保存中断前 {RecordPlan.FormatClock(durationMs)}",
            "录屏", 4600, ToastKind.warning,
            onClick: OpenRecordsFolder, actionText: "打开文件夹", key: "record-salvaged");

        return new RecordOutcome
        {
            Entry = entry,
            Path = CaptureCatalog.FilePath(entry),
            Encoder = engine.Encoder,
        };
    }

    /// <summary>
    /// 一次录制的临时会话目录：建目录 + 清理过期会话，方法退出时整目录删掉
    /// （成品已经搬进采集历史；<see cref="Keep"/> 之后留给抢救失败时手动救）。
    /// </summary>
    private sealed class SessionScope : IDisposable
    {
        private bool _keep;

        private SessionScope(string dir) => Dir = dir;

        public string Dir { get; }

        public static SessionScope Begin()
        {
            string dir = RecordRecovery.NewSessionDir();
            RecordRecovery.CleanSessionDirs(dir, TimeSpan.FromDays(1));
            return new SessionScope(dir);
        }

        public void Keep() => _keep = true;

        public void Dispose()
        {
            if (_keep) return;

            try
            {
                if (Directory.Exists(Dir)) Directory.Delete(Dir, recursive: true);
            }
            catch (Exception ex)
            {
                AppLog.Warn("CapturePro.Record", "清理录制缓存失败：" + ex.Message);
            }
        }
    }

    /// <summary>录完直接开裁剪 / 倍速窗口（窗口只能在 UI 线程上建，这里只投递不等待）。</summary>
    private static void OpenTrim(CaptureEntry entry)
    {
        try
        {
            var app = Application.Current;
            if (app == null || app.Dispatcher.HasShutdownStarted) return;

            app.Dispatcher.BeginInvoke(() =>
            {
                try { RecordTrimSession.Open(entry); }
                catch (Exception ex) { AppLog.Warn("CapturePro.Trim", "打开裁剪窗口失败：" + ex.Message); }
            });
        }
        catch (Exception ex)
        {
            AppLog.Warn("CapturePro.Trim", "投递裁剪窗口失败：" + ex.Message);
        }
    }

    // ============ 区域 ============

    /// <summary>
    /// 定录制区域。框选会开覆盖层：先把热键挂起、鼠标钩子让路，不然单键绑定会把框选里的按键吞掉。
    /// </summary>
    private static Int32Rect PickArea(Application app, RecordPlan plan, Window? owner)
    {
        var area = Int32Rect.Empty;
        string? error = null;
        bool guard = plan.Mode == RecordMode.Region;

        bool wasSuspended = HotkeyRegistry.Suspended;
        if (guard)
        {
            MouseHook.SetWindowPickerActive(true);
            HotkeyRegistry.Suspended = true;
        }

        try
        {
            app.Dispatcher.Invoke(() =>
            {
                try { area = ResolveArea(plan, owner); }
                catch (Exception ex) { error = ex.Message; }
            });
        }
        finally
        {
            if (guard)
            {
                HotkeyRegistry.Suspended = wasSuspended;
                MouseHook.SetWindowPickerActive(false);
            }
        }

        if (area.Width >= 2 && area.Height >= 2) return area;
        if (error != null) throw new InvalidOperationException(error);
        return Int32Rect.Empty;
    }

    private static Int32Rect ResolveArea(RecordPlan plan, Window? owner)
    {
        switch (plan.Mode)
        {
            case RecordMode.Primary:
            {
                var monitor = ScreenPicker.MonitorUnderCursor();
                return new Int32Rect(monitor.X, monitor.Y, monitor.Width, monitor.Height);
            }

            case RecordMode.All:
                return new Int32Rect(ScreenCapture.VirtualLeft, ScreenCapture.VirtualTop,
                    Math.Max(1, ScreenCapture.VirtualWidth), Math.Max(1, ScreenCapture.VirtualHeight));

            case RecordMode.Window:
            {
                // 从面板 / 菜单 / 托盘触发时前台已经是 LTools 自己：用「最近一个外部前台窗口」
                // （ForegroundAppCache 在后台线程维护）当目标，别再录到自己身上。
                IntPtr hwnd = WindowTarget();

                var (x, y, w, h) = WindowFinder.GetVisibleBounds(hwnd);
                if (w <= 0 || h <= 0) throw new InvalidOperationException("前台窗口不可见，无法录制");
                return new Int32Rect(x, y, w, h);
            }

            default:
                return ScreenPicker.TryPickRegion(owner, out var area, out _) ? area : Int32Rect.Empty;
        }
    }

    /// <summary>
    /// 「窗口」录制的目标：优先用缓存里最近一个外部前台窗口（不是 LTools、不是桌面 / 任务栏），
    /// 兜底才看当前前台窗口；两边都指向自己时报错，而不是默默录到自己。
    /// </summary>
    private static IntPtr WindowTarget()
    {
        // 1) 缓存里最近一个外部前台窗口（最准：就是用户切面板之前那个）
        IntPtr hwnd = ForegroundAppCache.LastExternal?.Hwnd ?? IntPtr.Zero;
        if (hwnd != IntPtr.Zero && (!Win32.IsWindow(hwnd) || Win32.IsIconic(hwnd))) hwnd = IntPtr.Zero;

        // 2) 还没有记录（刚启动就点录屏）：按 z 序找最上面的外部窗口
        if (hwnd == IntPtr.Zero) hwnd = WindowFinder.TopExternal();

        // 3) 兜底才用当前前台窗口
        if (hwnd == IntPtr.Zero) hwnd = Win32.GetForegroundWindow();

        if (hwnd == IntPtr.Zero || ForegroundApp.IsOwnWindow(hwnd))
            throw new InvalidOperationException("没有可录的前台窗口：切到要录的窗口再试一次");

        return hwnd;
    }

    // ============ 倒计时 ============

    private static bool RunCountdown(Int32Rect area, int seconds)
    {
        var app = Application.Current;
        if (app == null) return false;

        RecordCountdownWindow? window = null;

        // 右键是倒计时的唯一逃生口：让鼠标钩子让路，否则「裸右键长按」手势会把右键吞掉。
        bool wasSuspended = HotkeyRegistry.Suspended;
        MouseHook.SetWindowPickerActive(true);
        HotkeyRegistry.Suspended = true;

        try
        {
            app.Dispatcher.Invoke(() =>
            {
                window = new RecordCountdownWindow(area, seconds);
                window.Show();
            });

            if (window == null) return false;

            // 倒计时跑在 UI 线程的 DispatcherTimer 上；这里只是等它结束
            while (!window.Finished) Thread.Sleep(40);
            return !window.Cancelled;
        }
        finally
        {
            HotkeyRegistry.Suspended = wasSuspended;
            MouseHook.SetWindowPickerActive(false);
        }
    }

    // ============ 控制条 ============

    private static CaptureRecordWindow? ShowBar(Int32Rect area, RecordPlan plan,
        RecordController controller, RecordStartGate? gate)
    {
        var app = Application.Current;
        if (app == null) return null;

        CaptureRecordWindow? bar = null;
        app.Dispatcher.Invoke(() =>
        {
            bar = new CaptureRecordWindow(area, plan, controller, gate);
            bar.Show();
        });
        return bar;
    }

    private static void CloseBar(CaptureRecordWindow? bar)
    {
        if (bar == null) return;

        try
        {
            var app = Application.Current;
            if (app != null) app.Dispatcher.Invoke(() => bar.CloseQuietly());
            else bar.CloseQuietly();
        }
        catch (Exception ex)
        {
            AppLog.Warn("CapturePro.Record", "关控制条失败：" + ex.Message);
        }
    }

    /// <summary>
    /// 取走面板空闲期预览用的摄像头（同一个设备、同一个方向，不再开第二份）。
    /// 面板是 WPF 窗口，字段只能在 UI 线程上碰。
    /// </summary>
    private static RecordCamera? TakeBarCamera(CaptureRecordWindow? bar)
    {
        if (bar == null) return null;

        try
        {
            var app = Application.Current;
            if (app == null) return bar.TakeCamera();
            return app.Dispatcher.Invoke(bar.TakeCamera);
        }
        catch (Exception ex)
        {
            AppLog.Warn("CapturePro.Record", "接管预览摄像头失败：" + ex.Message);
            return null;
        }
    }

    // ============ 区域边框 / 跟随鼠标 ============
    /// <summary>
    /// 摆出录制区域边框（照 Snow Shot：红框告诉用户正在录哪一块）。
    /// 失败只记日志——边框是提示，不该因为它录不成。
    /// </summary>
    private static RecordBorderWindow? ShowBorder(Int32Rect area)
    {
        var app = Application.Current;
        if (app == null) return null;

        RecordBorderWindow? border = null;
        try
        {
            app.Dispatcher.Invoke(() =>
            {
                border = new RecordBorderWindow();
                border.ShowFor(area);
            });
        }
        catch (Exception ex)
        {
            AppLog.Warn("CapturePro.Record", "显示录制边框失败：" + ex.Message);
        }

        return border;
    }

    private static void CloseBorder(RecordBorderWindow? border)
    {
        if (border == null) return;

        try
        {
            var app = Application.Current;
            if (app != null) app.Dispatcher.Invoke(() => border.Close());
            else border.Close();
        }
        catch (Exception ex)
        {
            AppLog.Warn("CapturePro.Record", "关录制边框失败：" + ex.Message);
        }
    }

    /// <summary>
    /// 建跟随运动：选区等比塞进**选区中心所在显示器**（放得下就原样），
    /// 再把视口居中到光标（上游「Capture starts centered on the cursor and clamps to the monitor bounds」）。
    /// </summary>
    private static RecordFollowMotion? CreateFollow(Int32Rect selection, RecordPlan plan, out Int32Rect initial)
    {
        initial = selection;

        var bounds = MonitorBounds(selection);
        if (bounds.Width <= 0 || bounds.Height <= 0) return null;

        var viewport = RecordFollowMotion.Fit(selection, bounds);
        var motion = new RecordFollowMotion(viewport, bounds, plan.FollowOptions, Environment.TickCount64);
        initial = motion.Viewport;

        if (Win32.GetCursorPos(out var cursor))
            initial = motion.Center(cursor.X, cursor.Y, Environment.TickCount64);

        return motion;
    }

    /// <summary>选区中心所在显示器的矩形（物理像素）；找不到就退回光标所在那块。</summary>
    private static Int32Rect MonitorBounds(Int32Rect area)
    {
        int cx = area.X + area.Width / 2;
        int cy = area.Y + area.Height / 2;

        foreach (var screen in Screens.All())
        {
            if (cx >= screen.Left && cx < screen.Left + screen.Width &&
                cy >= screen.Top && cy < screen.Top + screen.Height)
                return new Int32Rect(screen.Left, screen.Top, screen.Width, screen.Height);
        }

        var monitor = ScreenPicker.MonitorUnderCursor();
        if (monitor.Width > 0 && monitor.Height > 0)
            return new Int32Rect(monitor.X, monitor.Y, monitor.Width, monitor.Height);

        return new Int32Rect(ScreenCapture.VirtualLeft, ScreenCapture.VirtualTop,
            Math.Max(1, ScreenCapture.VirtualWidth), Math.Max(1, ScreenCapture.VirtualHeight));
    }

    /// <summary>
    /// 录屏期间的看护线程：跟随鼠标推进视口、把边框挪过去、暂停时把边框换成琥珀色。
    /// </summary>
    /// <remarks>
    /// 抓帧循环（<see cref="RecordEngine"/>）与它只通过 <see cref="CurrentArea"/> 说一句话：
    /// 那个值是装箱的 <see cref="Int32Rect"/>，引用赋值是原子的，抓帧那边不会读到半截坐标。
    /// 颜色与位置改动一律投递到 UI 线程（<see cref="Dispatcher.BeginInvoke(Delegate)"/>，不等待）。
    /// </remarks>
    private sealed class RecordTracker
    {
        private const int SampleMs = 15;

        private readonly RecordBorderWindow? _border;
        private readonly RecordController _controller;
        private readonly RecordFollowMotion? _motion;
        private readonly Int32Rect _selection;
        private readonly Thread _thread;

        private volatile object? _viewport;
        private volatile int _paused = -1;
        private volatile bool _stop;
        private int _warned;

        public RecordTracker(RecordBorderWindow? border, RecordController controller,
            RecordFollowMotion? motion, Int32Rect selection, Int32Rect viewport)
        {
            _border = border;
            _controller = controller;
            _motion = motion;
            _selection = selection;
            _viewport = viewport;

            _thread = new Thread(Loop) { IsBackground = true, Name = "LTools.RecordTracker" };
            _thread.Start();
        }

        /// <summary>这一帧该抓哪儿（物理像素）；跟随关闭时就是选区本身。</summary>
        public Int32Rect CurrentArea => _viewport is Int32Rect area ? area : _selection;

        public void Stop()
        {
            _stop = true;
            try { if (_thread.IsAlive) _thread.Join(800); } catch { /* 已经退出 */ }
        }

        private void Loop()
        {
            while (!_stop)
            {
                try
                {
                    SyncPause();

                    if (_motion != null && Win32.GetCursorPos(out var cursor))
                    {
                        var viewport = _motion.Advance(cursor.X, cursor.Y, Environment.TickCount64);
                        _viewport = viewport;
                        Post(() => _border?.MoveTo(viewport));
                    }
                }
                catch (Exception ex)
                {
                    if (Interlocked.Exchange(ref _warned, 1) == 0)
                        AppLog.Warn("CapturePro.Record", "跟随鼠标出错（后续只重试不刷日志）：" + ex.Message);
                }

                Thread.Sleep(SampleMs);
            }
        }

        /// <summary>暂停 ↔ 继续：边框红 ↔ 琥珀（这条不依赖跟随，固定区域也要变色）。</summary>
        private void SyncPause()
        {
            int paused = _controller.IsPaused ? 1 : 0;
            if (paused == _paused) return;
            _paused = paused;
            Post(() => _border?.SetPaused(paused == 1));
        }

        private static void Post(Action action)
        {
            var app = Application.Current;
            if (app == null) return;

            try
            {
                if (!app.Dispatcher.HasShutdownStarted) app.Dispatcher.BeginInvoke(action);
            }
            catch (Exception)
            {
                // 窗口已经关了 / 应用正在退出：这一拍丢掉就行
            }
        }
    }

    // ============ 动图转码 ============

    /// <summary>
    /// 把刚录好的 mp4 转成动图：GIF 两遍调色板，APNG / WebP 单遍。
    /// 失败时目标文件删掉、返回 false（调用方沿用 MP4）。
    /// </summary>
    private static bool TryConvertAnimated(string ffmpeg, string input, RecordPlan plan,
        string output, out string error)
    {
        error = "";

        try
        {
            if (plan.Format == RecordFormat.Gif)
            {
                // 调色板放在成品旁边（同一个会话目录，跟着会话一起清掉）
                string palette = Path.ChangeExtension(output, ".palette.png");
                int clarity = RecordOptions.AnimatedClarityHeight(plan.Options.AnimatedClarity);
                try
                {
                    if (!RunFfmpeg(ffmpeg, RecordPlan.GifPaletteArgs(input, palette, plan.GifFps, clarity),
                            out string paletteError))
                    {
                        error = "调色板：" + paletteError;
                        return false;
                    }

                    if (!RunFfmpeg(ffmpeg,
                            RecordPlan.GifEncodeArgs(input, palette, output, plan.GifFps, clarity,
                                plan.Options.LoopAnimated), out string encodeError))
                    {
                        error = "编码：" + encodeError;
                        return false;
                    }
                }
                finally
                {
                    DeleteFile(palette);
                }
            }
            else if (!RunFfmpeg(ffmpeg,
                         RecordPlan.AnimatedArgs(input, output, plan.Format, plan.GifFps,
                             RecordOptions.AnimatedClarityHeight(plan.Options.AnimatedClarity),
                             plan.Options.LoopAnimated),
                         out string convertError))
            {
                error = "编码：" + convertError;
                return false;
            }

            if (!File.Exists(output) || new FileInfo(output).Length == 0)
            {
                error = $"生成的 {RecordPlan.FormatName(plan.Format)} 是空的";
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
        finally
        {
            if (error.Length > 0) DeleteFile(output);
        }
    }

    /// <summary>跑一次 ffmpeg（GIF 转码 / 重封装共用）；超时或非 0 退出返回 false 并带上 stderr 尾巴。</summary>
    internal static bool RunFfmpeg(string ffmpeg, IReadOnlyList<string> args, out string error)
    {
        error = "";

        var info = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        foreach (string arg in args) info.ArgumentList.Add(arg);

        using var process = Process.Start(info);
        if (process == null)
        {
            error = "启动失败";
            return false;
        }

        var errorTask = process.StandardError.ReadToEndAsync();
        process.StandardOutput.ReadToEndAsync();

        if (!process.WaitForExit(180000))
        {
            try { process.Kill(entireProcessTree: true); } catch { /* 已经退出 */ }
            error = "转换超时";
            return false;
        }

        string stderr = errorTask.GetAwaiter().GetResult().Trim();
        if (process.ExitCode == 0) return true;

        error = stderr.Length <= 300 ? stderr : stderr[^300..];
        return false;
    }

    // ============ 文件 ============

    /// <summary>
    /// 把录好的分片 MP4（+ 音轨）重新封装成普通 faststart MP4，**带渲染进度对话框**。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 照上游 <c>RecordingRenderJob</c>：对话框里看得见进度、能取消；失败 / 取消后停在
    /// 「重试 / 保留源文件 / 丢弃」三选一，不再一声不吭地沿用分片文件。
    /// </para>
    /// <para>
    /// 返回成品路径；返回空串 = 用户选了「丢弃」（调用方把这轮录制整体扔掉）。
    /// 选「保留源文件」或没有界面时沿用分片 MP4——它本身是完整的，别为了「格式更好」把已经录到的东西丢了。
    /// </para>
    /// <para>中间产物都写在<paramref name="dir"/>（这次录制的会话目录）里，跟着会话一起被清掉。</para>
    /// </remarks>
    private static string FinalizeWithProgress(string ffmpeg, string dir, string temp, Int32Rect area,
        int durationMs, RecordPlan plan, IReadOnlyList<string> trackPaths, IReadOnlyList<int> trackGains)
    {
        string final = Path.Combine(dir, "final.mp4");

        var steps = new List<RecordRenderStep>
        {
            new()
            {
                Args = RecordPlan.FinalizeArgs(temp, final, trackPaths, trackGains,
                    plan.Options.SeparateAudioTracks),
                ExpectedFile = final,
            },
        };

        // 「后期处理 → 进度条」要等录完才知道总时长，所以放在收尾之后单独过一遍
        // （见 RecordPlan.ProgressBarArgs；播放时间那一档是边录边画的，不进这一步）。
        string bar = Path.Combine(dir, "bar.mp4");
        bool progressBar = plan.Options.PostProcessing && plan.Options.PostProcessingProgressBar;
        if (progressBar)
        {
            steps.Add(new RecordRenderStep
            {
                Args = RecordPlan.ProgressBarArgs(final, bar, durationMs,
                    plan.Options.ProgressBarColor, plan.Options.VideoQuality, plan.Options.EncodingPreset),
                ExpectedFile = bar,
            });
        }

        var outcome = RecordRenderRunner.Run(ffmpeg, temp, area, durationMs, steps);

        string produced = progressBar && File.Exists(bar) && new FileInfo(bar).Length > 0 ? bar : final;
        if (outcome.Ok && File.Exists(produced) && new FileInfo(produced).Length > 0)
        {
            if (!ReferenceEquals(produced, final)) DeleteFile(final);
            DeleteFile(temp);
            return produced;
        }

        if (outcome.Discarded)
        {
            DeleteFile(final);
            DeleteFile(bar);
            DeleteFile(temp);
            return "";
        }

        // 保留源文件 / 没有界面：分片 MP4 就是这次的成品
        DeleteFile(final);
        DeleteFile(bar);
        AppLog.Warn("CapturePro.Record",
            "重封装 MP4 没有完成（沿用分片文件）：" + (outcome.Error.Length > 0 ? outcome.Error : "用户取消"));
        return temp;
    }

    /// <summary>删掉这次录制的音轨（它们是混音素材，不是成品）。</summary>
    private static void DeleteAudio(RecordAudio? audio)
    {
        if (audio == null) return;

        foreach (var track in audio.Tracks) DeleteFile(track.Path);
    }

    private static void DeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) { AppLog.Warn("CapturePro.Record", "删临时文件失败：" + ex.Message); }
    }

    internal static void OpenRecordsFolder()
    {
        try
        {
            Directory.CreateDirectory(CaptureCatalog.RecordsDir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{CaptureCatalog.RecordsDir}\"")
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            AppLog.Warn("CapturePro.Record", "打开录屏目录失败：" + ex.Message);
        }
    }
}
