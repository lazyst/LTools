using System;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LTools.Core;
using LTools.Native;

namespace LTools.Features.CapturePro;

/// <summary>
/// 抓帧 + 编码：按帧率抓屏幕，把原始 BGRA 像素灌给 ffmpeg 的 stdin，直接写成 MP4。
/// </summary>
/// <remarks>
/// <para>
/// 一帧都不落盘：<c>pipe:0</c> 是原始视频，ffmpeg 边收边编码。所以录多久都只占成品那么大，
/// 不会在磁盘上堆几万个中间帧。
/// </para>
/// <para>
/// 节奏由 <see cref="RecordController"/> 的活动时钟决定（暂停不推进）；某帧抓慢了就补写上一帧，
/// 这样成品时长和现实一致，而不是「掉帧后视频跑快」。落后太多时直接对齐，避免补帧雪崩。
/// </para>
/// <para>
/// 抓帧源是字段（<see cref="FrameSource"/>）：冒烟注入合成画面，不真录用户的桌面。
/// </para>
/// </remarks>
internal sealed class RecordEngine
{
    private readonly string _ffmpeg;
    private readonly Int32Rect _area;
    private readonly int _fps;
    private readonly string _output;
    private readonly RecordController _controller;
    private readonly RecordPlan _plan;
    private readonly RecordCamera? _camera;

    private readonly object _errGate = new();
    private readonly StringBuilder _errors = new();

    private Process? _process;
    private Stream? _input;
    private volatile string? _error;

    /// <summary>抓帧连续失败的次数：前几帧当作瞬时抖动补上一帧，别为一次失败丢掉整段。</summary>
    private int _grabFailures;

    private const int MaxGrabFailures = 10;

    /// <summary>
    /// 一次最多补几帧（补满才认「机器真的跟不上」直接对时间轴）。30 帧 = 60fps 下半秒：
    /// 开场等第一帧、系统卡一下都能靠补帧把时间轴对齐，成品时长才和真实时间一致。
    /// </summary>
    private const int MaxDuplicateFrames = 30;

    /// <summary>上次查磁盘余量的时刻（每 5s 一次，别每帧都问系统）。</summary>
    private long _diskCheckedAt;
    private int _diskWarned;

    /// <summary>跟随鼠标时缩放的目标位图 / 画笔：尺寸不变就复用（以前每帧新建，4K 下光分配就受不了）。</summary>
    private System.Drawing.Bitmap? _scaleTarget;
    private System.Drawing.Graphics? _scaleGraphics;

    /// <summary>装箱的 <see cref="Int32Rect"/>：引用赋值是原子的，跨线程读不会读到半截。</summary>
    private volatile object? _currentArea;

    /// <summary>抓一帧（默认真抓屏幕那块区域；冒烟注入合成画面）。调用方负责 Dispose。</summary>
    internal Func<Int32Rect, System.Drawing.Bitmap> FrameSource;

    /// <summary>WGC 抓屏（能用时）；null = 走 GDI BitBlt。懒启动，冒烟换掉 <see cref="FrameSource"/> 时不会碰它。</summary>
    private IRecordCapture? _capture;
    private bool _captureTried;

    /// <summary>
    /// 编码器进程起来、还没抓第一帧时回调一次（硬件编码器失败重开时会再回调，调用方自己幂等）。
    /// </summary>
    /// <remarks>
    /// 录制时钟从这里才开始走（<see cref="RecordController.Start"/>）：进程启动 / 编码器初始化的耗时不进
    /// 成品时间轴，视频开头也就不会是一段冻结画面。回调里别做重活，它挡着第一帧。
    /// </remarks>
    internal Action? OnReady { get; set; }

    /// <summary>
    /// 跟随鼠标时的「这一帧抓哪儿」（物理像素）。null = 固定抓 <c>area</c>。
    /// 返回的尺寸可以和成品不同：<see cref="CaptureLoop"/> 会缩放到 <c>area</c> 的尺寸再写进编码器。
    /// </summary>
    internal Func<Int32Rect>? FollowArea { get; set; }

    public RecordEngine(string ffmpeg, Int32Rect area, RecordPlan plan, string output,
        RecordController controller, string encoder, RecordCamera? camera = null)
    {
        _ffmpeg = ffmpeg;
        _area = area;
        _fps = RecordPlan.NormalizeFps(plan.EffectiveFps);
        _output = output;
        _controller = controller;
        _plan = plan;
        _encoder = encoder;
        _camera = camera;

        // 默认抓屏：先用 WGC（按显示器、帧由合成器推），不可用自动回退 GDI BitBlt
        FrameSource = GrabFrame;
    }

    /// <summary>默认抓屏：懒启动 WGC，失败 / 不在同一块显示器时逐帧回退 GDI。</summary>
    private System.Drawing.Bitmap GrabFrame(Int32Rect rect)
    {
        EnsureCapture();

        return _capture?.Grab(rect)
            ?? ScreenCapture.Capture(rect.X, rect.Y, rect.Width, rect.Height);
    }

    /// <summary>
    /// 抓屏引擎就位（只建不推帧）；建不起来就一直是 GDI。
    /// 预热过的（<see cref="UseCapture"/>）什么都不做。
    /// </summary>
    private void EnsureCapture()
    {
        if (_captureTried) return;
        _captureTried = true;

        // 冒烟换掉了 FrameSource：别去碰真屏幕
        if (FrameSource != GrabFrame) return;

        _capture = WgcCapture.TryCreate(_area, out string? problem);
        if (_capture == null)
            AppLog.Info("CapturePro.Record", "抓屏：GDI BitBlt（WGC 不可用：" + problem + "）");
    }

    /// <summary>
    /// 接管一份**已经建好**的抓屏引擎（调用方在倒计时 / 摆面板的时段先建，省掉开录那 400 ms）。
    /// <c>null</c> = 已经确认只能走 GDI，别再试。所有权归引擎：<see cref="Run"/> 退出时释放。
    /// </summary>
    internal void UseCapture(IRecordCapture? capture)
    {
        _capture = capture;
        _captureTried = true;
    }

    private string _encoder;

    /// <summary>实际用上的编码器（<c>libx264</c> / <c>hevc_nvenc</c> …）。</summary>
    public string Encoder => _encoder;

    /// <summary>最近一帧实际抓的区域（跟随鼠标时会走）。</summary>
    public Int32Rect CurrentArea => _currentArea is Int32Rect area ? area : _area;

    // 每帧三段的累计耗时（Stopwatch 刻度）：冒烟用它说明「60fps 的预算花在哪儿了」。
    internal long GrabTicks;
    internal long ComposeTicks;
    internal long WriteTicks;
    internal long WaitTicks;
    internal long LoopTicks;
    internal int DupFrames;

    /// <summary>写进视频的帧数（含补帧）。</summary>
    public int Frames { get; private set; }

    /// <summary>第一帧（已 Freeze）：采集历史里的封面 / 缩略图。</summary>
    public BitmapSource? Poster { get; private set; }

    /// <summary>失败原因；成功为 null。</summary>
    public string? Error => _error;

    public int DurationMs => Frames * 1000 / Math.Max(1, _fps);

    /// <summary>跑完整段（阻塞）。返回 true = 成品写好；用户取消时返回 false。</summary>
    /// <remarks>
    /// 硬件编码器（NVENC / AMF / QSV）可能在真开的时候才失败（探测通过但驱动被占用 / 显存不够）。
    /// 这时画面还一帧都没写出去，直接换软件编码器重来一次——对用户来说只是慢了半秒，
    /// 而不是「录屏失败」。
    /// </remarks>
    public bool Run()
    {
        try
        {
            if (TryRunOnce(_encoder)) return true;

            if (!RecordEncoders.IsHardware(_encoder) || Frames > 0 || _controller.Finished) return false;

            string fallback = RecordEncoders.Fallback(_encoder);
            AppLog.Warn("CapturePro.Record", $"{_encoder} 打不开（{_error}），改用 {fallback} 重录");

            Reset();
            _encoder = fallback;
            return TryRunOnce(fallback);
        }
        finally
        {
            DisposeScaler();

            try { _capture?.Dispose(); } catch { /* 已经关过 */ }
            _capture = null;
        }
    }

    private void Reset()
    {
        _error = null;
        Frames = 0;
        Poster = null;
        GrabTicks = 0;
        ComposeTicks = 0;
        WriteTicks = 0;
        WaitTicks = 0;
        LoopTicks = 0;
        DupFrames = 0;

        lock (_errGate) _errors.Clear();
    }

    private bool TryRunOnce(string encoder)
    {
        try
        {
            var info = new ProcessStartInfo(_ffmpeg)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardError = true,
            };
            foreach (string arg in RecordPlan.Mp4Args(_area, _fps, _output, encoder,
                     RecordOptions.ClarityHeight(_plan.Options.Clarity),
                     _plan.Options.VideoQuality, _plan.Options.EncodingPreset))
            info.ArgumentList.Add(arg);

            _process = new Process { StartInfo = info };
            _process.ErrorDataReceived += (_, e) =>
            {
                if (!string.IsNullOrEmpty(e.Data)) AppendError(e.Data!);
            };

            if (!_process.Start())
            {
                _error = "编码器启动失败";
                return false;
            }

            _process.BeginErrorReadLine();
            _input = _process.StandardInput.BaseStream;

            // 编码器就绪：这时才开始计时 + 切界面状态，第一帧紧接着就抓
            try { OnReady?.Invoke(); }
            catch (Exception ex) { AppLog.Warn("CapturePro.Record", "录制起点回调失败：" + ex.Message); }

            CaptureLoop();

            bool ok = Finish();
            return ok && _error == null;
        }
        catch (Exception ex)
        {
            _error ??= ex.Message;
            AppLog.Warn("CapturePro.Record", "录屏失败：" + ex.Message);
            Kill();
            return false;
        }
        finally
        {
            try { _input?.Dispose(); } catch { /* 已经关过 */ }
            _input = null;
            _process?.Dispose();
            _process = null;
        }
    }

    // ============ 抓帧 ============

    private void CaptureLoop()
    {
        // 抓屏引擎到这里才开始推帧：预热的那份（倒计时里建好的）也走这一句，幂等
        EnsureCapture();
        _capture?.Start();

        // 帧节奏靠 Sleep 对齐，而系统默认的计时粒度是 15.6 ms：1080p60 每帧只剩 12 ms 要等，
        // Sleep(12) 会被拖成 15.6 ms，60fps 就卡在 50fps。录制期间把粒度降到 1 ms（退出时还原）。
        Win32.TimeBeginPeriod(1);
        try
        {
            CaptureFrames();
        }
        finally
        {
            Win32.TimeEndPeriod(1);
        }
    }

    private void CaptureFrames()
    {
        long loopStarted = Stopwatch.GetTimestamp();
        try
        {
            CaptureFramesCore();
        }
        finally
        {
            LoopTicks = Stopwatch.GetTimestamp() - loopStarted;
        }
    }

    private void CaptureFramesCore()
    {
        int width = Math.Max(2, _area.Width);
        int height = Math.Max(2, _area.Height);
        int stride = width * 4;

        var buffer = new byte[stride * height];
        byte[]? last = null;

        using var composer = RecordComposer.Create(buffer, width, height, _plan.Options, _camera);

        double ticksPerFrame = (double)Stopwatch.Frequency / _fps;
        long frame = 0;
        double nextAt = 0;

        while (!_controller.Finished)
        {
            CheckDisk();

            if (_controller.IsPaused)
            {
                Thread.Sleep(40);
                continue;
            }

            double active = _controller.ActiveTicks;
            if (active + 0.5 < nextAt)
            {
                WaitUntil(nextAt);
                continue;
            }

            // 跟随鼠标：每帧重新算抓哪儿；夹到最小尺寸，别让编码器收到空画面
            Int32Rect rect = _area;
            if (FollowArea != null)
            {
                var next = FollowArea();
                if (next.Width >= 2 && next.Height >= 2) rect = next;
            }

            long t0 = Stopwatch.GetTimestamp();

            if (!Grab(buffer, width, height, rect))
            {
                // 抓帧瞬时失败（切换分辨率 / 驱动抖动）：缓冲区里还是上一帧，当作补帧继续；
                // 连续失败太多才判这一轮失败——别为了一次抖动丢掉整段录制。
                if (++_grabFailures > MaxGrabFailures) return;
                _error = null;
            }
            else
            {
                _grabFailures = 0;
            }

            _currentArea = rect;

            long t1 = Stopwatch.GetTimestamp();

            // 摄像头画中画 + 键鼠特效都画在这一份帧上，再整帧交给编码器
            composer?.Apply(rect, (long)(frame * 1000.0 / _fps));

            Poster ??= ToSource(buffer, width, height);
            last ??= buffer;

            long t2 = Stopwatch.GetTimestamp();

            if (!Write(buffer)) return;

            long t3 = Stopwatch.GetTimestamp();
            GrabTicks += t1 - t0;
            ComposeTicks += t2 - t1;
            WriteTicks += t3 - t2;

            Frames++;
            frame++;
            nextAt = frame * ticksPerFrame;

            // 落后就补上一帧（同一张画面再写一次，比丢时间便宜得多）：开场抓不到帧、系统卡一下，
            // 都靠它把时间轴对齐，成品时长才和真实时间一致。真的补满一屏还追不上（机器彻底跟不上）
            // 才直接对时间轴——那种情况下丢几帧总比无限补帧卡死好。
            int dup = 0;
            while (dup < MaxDuplicateFrames && !_controller.Finished
                   && _controller.ActiveTicks > nextAt + ticksPerFrame)
            {
                if (!Write(last)) return;
                Frames++;
                DupFrames++;
                frame++;
                nextAt = frame * ticksPerFrame;
                dup++;
            }

            if (_controller.ActiveTicks > nextAt + ticksPerFrame)
            {
                // 机器实在跟不上：直接对齐当前时刻，别无限补帧
                frame = (long)Math.Ceiling(_controller.ActiveTicks / ticksPerFrame);
                nextAt = frame * ticksPerFrame;
            }
        }
    }

    /// <summary>
    /// 等到 <paramref name="deadline"/>（<see cref="Stopwatch"/> 刻度）：先睡到只差 1.5 ms，再自旋对齐。
    /// </summary>
    /// <remarks>
    /// 只靠 <c>Thread.Sleep</c> 对齐不了 60fps：实测每睡一次都晚 0.5–1.5 ms，
    /// 一帧晚一点点、累起来就是 1080p60 掉到 50fps（工作面其实只要 2–5 ms）。
    /// 最后那一小段用 <c>SpinWait</c>（纯用户态、不叫系统调用），误差落在 0.2 ms 以内。
    /// </remarks>
    private void WaitUntil(double deadline)
    {
        long started = Stopwatch.GetTimestamp();

        try
        {
            while (!_controller.Finished && !_controller.IsPaused)
            {
                double left = deadline - _controller.ActiveTicks;
                if (left <= 0) return;

                double ms = left * 1000 / Stopwatch.Frequency;
                if (ms > 2) Thread.Sleep(Math.Min((int)(ms - 1.5), 50));
                else Thread.SpinWait(200);
            }
        }
        finally
        {
            WaitTicks += Stopwatch.GetTimestamp() - started;
        }
    }

    /// <summary>
    /// 抓一帧塞进紧排的 BGRA 缓冲（锁定位图的 stride 可能比 <c>宽 × 4</c> 大）。
    /// 抓到的尺寸和成品不同（跟随鼠标换到更大的区域 / 显示器比选区小时）先缩放到成品尺寸。
    /// </summary>
    private bool Grab(byte[] buffer, int width, int height, Int32Rect rect)
    {
        // 常态（抓的尺寸就是成品尺寸）：让抓屏引擎直接把像素拷进帧缓冲，
        // 不建位图、不中转——1080p60 每帧 8 MB，省下的两次拷贝与两份分配就是帧率的余量。
        if (_capture != null && rect.Width == width && rect.Height == height
            && _capture.CopyTo(rect, buffer, width * 4))
            return true;

        try
        {
            using var captured = FrameSource(rect);

            // 尺寸一致就用抓到的这张（它归 using 管）；不一致才缩到复用的目标位图上（别 dispose）
            var bitmap = captured.Width == width && captured.Height == height
                ? captured
                : ScaleInto(captured, width, height);

            var box = new System.Drawing.Rectangle(0, 0, width, height);
            var data = bitmap.LockBits(box, ImageLockMode.ReadOnly,
                System.Drawing.Imaging.PixelFormat.Format32bppArgb);

            try
            {
                int stride = width * 4;
                if (data.Stride == stride)
                {
                    Marshal.Copy(data.Scan0, buffer, 0, buffer.Length);
                }
                else
                {
                    for (int y = 0; y < height; y++)
                        Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), buffer, y * stride, stride);
                }
            }
            finally
            {
                bitmap.UnlockBits(data);
            }

            return true;
        }
        catch (Exception ex)
        {
            _error = "抓帧失败：" + ex.Message;
            return false;
        }
    }

    /// <summary>
    /// 等比拉伸到成品尺寸（只在跟随鼠标跨显示器 / 选区比屏幕大时用）。
    /// 目标位图与画笔按尺寸复用：以前每帧新建，4K 选区下光分配 + 建 Graphics 就够呛。
    /// </summary>
    private System.Drawing.Bitmap ScaleInto(System.Drawing.Bitmap source, int width, int height)
    {
        if (_scaleTarget == null || _scaleGraphics == null
            || _scaleTarget.Width != width || _scaleTarget.Height != height)
        {
            DisposeScaler();
            _scaleTarget = new System.Drawing.Bitmap(width, height,
                System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            _scaleGraphics = System.Drawing.Graphics.FromImage(_scaleTarget);
            _scaleGraphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
            _scaleGraphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighSpeed;
        }

        _scaleGraphics.DrawImage(source, new System.Drawing.Rectangle(0, 0, width, height));
        return _scaleTarget;
    }

    private void DisposeScaler()
    {
        try { _scaleGraphics?.Dispose(); } catch { /* 已经释放 */ }
        try { _scaleTarget?.Dispose(); } catch { /* 已经释放 */ }
        _scaleGraphics = null;
        _scaleTarget = null;
    }

    /// <summary>
    /// 每 5s 查一次磁盘余量：低于硬线就主动收尾（剩下的交给 RecordSession 抢救 / 保存），
    /// 别等到 ffmpeg 写失败才发现——那时候连收尾空间都没有。
    /// </summary>
    private void CheckDisk()
    {
        long now = Environment.TickCount64;
        if (now - _diskCheckedAt < 5000) return;
        _diskCheckedAt = now;

        long free = RecordStorage.FreeBytes(AppPaths.DataRoot);
        if (free <= 0 || free >= RecordStorage.StopFreeBytes) return;

        _controller.StopWithReason("磁盘快满了");
        if (Interlocked.Exchange(ref _diskWarned, 1) == 0)
            AppLog.Warn("CapturePro.Record",
                $"录制中磁盘只剩 {free / (1024 * 1024)} MB，已主动停止并保存已录内容");
    }

    private bool Write(byte[] buffer)
    {
        var input = _input;
        if (input == null)
        {
            _error ??= "编码器已退出";
            return false;
        }

        try
        {
            input.Write(buffer, 0, buffer.Length);
            return true;
        }
        catch (Exception ex)
        {
            _error ??= "写入编码器失败：" + ex.Message;
            return false;
        }
    }

    // ============ 收尾 ============

    /// <summary>关管道（EOF）→ 等 ffmpeg 写完容器。</summary>
    private bool Finish()
    {
        try
        {
            _input?.Flush();
            _input?.Close();
        }
        catch (Exception ex)
        {
            AppLog.Warn("CapturePro.Record", "关闭编码器管道失败：" + ex.Message);
        }

        _input = null;

        var process = _process;
        if (process == null) return false;

        if (!process.WaitForExit(20000))
        {
            _error ??= "编码器收尾超时";
            Kill();
            return false;
        }

        if (process.ExitCode != 0)
        {
            _error ??= $"ffmpeg 退出码 {process.ExitCode}：{Tail()}";
            return false;
        }

        return !_controller.Cancelled;
    }

    private void Kill()
    {
        try
        {
            if (_process is { HasExited: false }) _process.Kill(entireProcessTree: true);
        }
        catch (Exception ex)
        {
            AppLog.Warn("CapturePro.Record", "结束编码器失败：" + ex.Message);
        }
    }

    private void AppendError(string line)
    {
        lock (_errGate)
        {
            if (_errors.Length > 8000) _errors.Remove(0, 4000);
            _errors.AppendLine(line);
        }
    }

    private string Tail()
    {
        lock (_errGate)
        {
            string text = _errors.ToString().Trim();
            return text.Length <= 400 ? text : text[^400..];
        }
    }

    private static BitmapSource ToSource(byte[] bgra, int width, int height)
    {
        // BitmapSource.Create 会保留这份数组，而缓冲每帧复用：先复制一份
        var copy = new byte[bgra.Length];
        Buffer.BlockCopy(bgra, 0, copy, 0, bgra.Length);

        var source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, copy, width * 4);
        source.Freeze();
        return source;
    }
}
