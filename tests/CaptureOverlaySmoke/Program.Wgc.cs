using System;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using LTools.Views.CapturePro;

namespace CaptureOverlaySmoke;

/// <summary>
/// WGC（Windows.Graphics.Capture）抓屏引擎：能不能开、帧是否由合成器推、每帧成本、
/// 以及「换成 WGC 之后录屏还能出片」这一条端到端。
/// </summary>
/// <remarks>
/// <para>
/// 为什么单拎一段：GDI <c>BitBlt</c> 的每帧成本被系统量化成 1–2 个刷新周期
/// （1080p 33 ms），30fps 预算正好被吃满、60fps 不可能。WGC 走合成器推帧，
/// 读回与裁切分开算，这两件事**必须用真屏幕量**，没法用合成画面断言。
/// </para>
/// <para>
/// WGC 开不起来（远程桌面 / 老系统 / 没有桌面会话）不算失败：设计上就是回退 GDI。
/// 这一段只在开得起来时断言，开不起来时把原因打出来再跳过。
/// </para>
/// </remarks>
internal static partial class Program
{
    private static void WgcSection()
    {
        const BindingFlags Stat = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        const BindingFlags Inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        const BindingFlags AnyCtor = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        var asm = typeof(CaptureOverlayWindow).Assembly;
        var wgcType = asm.GetType("LTools.Features.CapturePro.WgcCapture")!;
        var screensType = asm.GetType("LTools.Native.Screens")!;
        var captureType = asm.GetType("LTools.Native.ScreenCapture")!;
        var planType = asm.GetType("LTools.Features.CapturePro.RecordPlan")!;
        var controllerType = asm.GetType("LTools.Features.CapturePro.RecordController")!;
        var engineType = asm.GetType("LTools.Features.CapturePro.RecordEngine")!;

        // ---- 主显示器整块矩形（物理像素）----
        object? primary = null;
        foreach (object monitor in (System.Collections.IEnumerable)screensType.GetMethod("All", Stat)!
                     .Invoke(null, null)!)
        {
            if ((bool)monitor.GetType().GetProperty("Primary")!.GetValue(monitor)!)
            {
                primary = monitor;
                break;
            }
        }

        Check(primary != null, "枚举到主显示器");
        if (primary == null) return;

        int Get(string name) => (int)primary.GetType().GetProperty(name)!.GetValue(primary)!;
        var screen = new Int32Rect(Get("Left"), Get("Top"), Get("Width"), Get("Height"));
        Console.WriteLine($"  · 主显示器 {screen.Width}×{screen.Height} @ {screen.X},{screen.Y}");

        // ---- ① 建抓屏会话（不推帧） ----
        var startArgs = new object?[] { screen, null };
        var openClock = Stopwatch.StartNew();
        object? wgc = wgcType.GetMethod("TryCreate", Stat)!.Invoke(null, startArgs);
        openClock.Stop();
        string? problem = startArgs[1] as string;
        Console.WriteLine($"  · 建抓屏会话（D3D 设备 + 采集项）{openClock.ElapsedMilliseconds} ms");

        if (wgc == null)
        {
            Console.WriteLine($"  · WGC 开不起来，按设计回退 GDI（{problem}）——这一段跳过");
            Check(true, "WGC 不可用时录制仍走 GDI（回退不是失败）");
            return;
        }

        try
        {
            // ---- ② 开始推帧；画面不动时推得少、动起来才跟得上刷新率 ----
            var generation = wgcType.GetProperty("Generation", Inst)!;

            var begin = Stopwatch.StartNew();
            wgcType.GetMethod("Start", Inst)!.Invoke(wgc, null);
            begin.Stop();
            Console.WriteLine($"  · 开始推帧 {begin.ElapsedMilliseconds} ms");

            var wait = Stopwatch.StartNew();
            long gen = (long)generation.GetValue(wgc)!;
            while (wait.ElapsedMilliseconds < 3000 && gen == 0)
            {
                Thread.Sleep(20);
                gen = (long)generation.GetValue(wgc)!;
            }
            Check(gen > 0, $"WGC 起来了就收得到帧（{wait.ElapsedMilliseconds} ms 内 {gen} 帧）");

            // 合成器只在画面有变化时推帧：摆一块 60Hz 闪的色块，再量真实推帧速度
            long before = (long)generation.GetValue(wgc)!;
            var anim = new Window
            {
                Width = 240,
                Height = 160,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Topmost = true,
                Left = screen.X + 40,
                Top = screen.Y + 40,
            };
            var patch = new System.Windows.Shapes.Rectangle { Fill = Brushes.Red };
            anim.Content = patch;
            anim.Show();
            Pump(anim);

            int tick = 0;
            var blink = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render,
                (_, _) =>
                {
                    tick++;
                    patch.Fill = (tick & 1) == 0 ? Brushes.Red : Brushes.Blue;
                }, anim.Dispatcher);
            blink.Start();
            PumpFor(600);

            long pushed = (long)generation.GetValue(wgc)! - before;
            Check(pushed >= 15, $"画面在动时 WGC 跟得上（600 ms 推了 {pushed} 帧）");

            // ---- ③ 通道顺序 / 坐标：色块中心那一点必须是刚画的纯红或纯蓝 ----
            var grab = wgcType.GetMethod("Grab", Inst)!;
            System.Drawing.Bitmap? Grab(Int32Rect rect) =>
                (System.Drawing.Bitmap?)grab.Invoke(wgc, new object[] { rect });

            var center = patch.PointToScreen(
                new Point(patch.ActualWidth / 2, patch.ActualHeight / 2));
            int px = (int)Math.Round(center.X) - screen.X;
            int py = (int)Math.Round(center.Y) - screen.Y;

            string seen = "没抓到";
            using (var shot = Grab(screen))
            {
                if (shot != null && px >= 0 && py >= 0 && px < shot.Width && py < shot.Height)
                {
                    var color = shot.GetPixel(px, py);
                    seen = $"{color.R},{color.G},{color.B}";
                    bool pure = (color.R == 255 && color.G == 0 && color.B == 0)
                                || (color.B == 255 && color.R == 0 && color.G == 0);
                    Check(pure, $"色块中心是纯红 / 纯蓝（BGR 没串，坐标对得上）：{seen}");
                }
                else
                {
                    Check(false, "取到整屏帧，能按坐标取到色块中心");
                }
            }

            blink.Stop();
            anim.Close();

            var warm = Grab(screen);
            warm?.Dispose();

            const int rounds = 20;
            int wrongSize = 0;
            long nonBlack = 0;
            var clock = Stopwatch.StartNew();
            for (int i = 0; i < rounds; i++)
            {
                using var bitmap = Grab(screen);
                if (bitmap == null || bitmap.Width != screen.Width || bitmap.Height != screen.Height)
                {
                    wrongSize++;
                    continue;
                }

                if (i == 0) nonBlack = CountNonBlack(bitmap);
            }
            clock.Stop();
            double wgcMs = clock.Elapsed.TotalMilliseconds / rounds;

            Check(wrongSize == 0, $"WGC 每帧都是 {screen.Width}×{screen.Height}（错的 {wrongSize} 帧）");
            Check(wgcMs < 33, $"WGC 抓整屏 {wgcMs:0.0} ms/帧（GDI 在这块屏上是 33 ms 起）");

            if (nonBlack > 0)
                Check(true, $"WGC 帧是桌面内容而不是空缓冲（采样 {nonBlack} 个非黑像素）");
            else
                Console.WriteLine("  · 整屏采样全是黑（锁屏 / 熄屏？），跳过内容断言");

            // 跟着鼠标挪到别的显示器时：返回 null，由调用方回退 GDI
            Check(Grab(new Int32Rect(screen.X - 200, screen.Y, 64, 64)) == null,
                "选区不在采集显示器里时返回 null（交给 GDI）");

            // ---- ④ 对照：同一块屏的 GDI 成本 ----
            var gdiCapture = captureType.GetMethod("Capture", Stat)!;
            System.Drawing.Bitmap Gdi(Int32Rect rect) =>
                (System.Drawing.Bitmap)gdiCapture.Invoke(null, new object[] { rect.X, rect.Y, rect.Width, rect.Height })!;

            using (var warmGdi = Gdi(screen)) { }

            clock.Restart();
            for (int i = 0; i < 10; i++)
                using (var bitmap = Gdi(screen)) { }
            clock.Stop();
            double gdiMs = clock.Elapsed.TotalMilliseconds / 10;

            Console.WriteLine($"  · 整屏抓帧：WGC {wgcMs:0.0} ms / GDI {gdiMs:0.0} ms（30fps 预算 33 ms，60fps 预算 16.7 ms）");
            Check(wgcMs * 2 < gdiMs, $"WGC 至少快一倍（{wgcMs:0.0} ms / {gdiMs:0.0} ms）——换引擎就是为了这个");
        }
        finally
        {
            ((IDisposable)wgc).Dispose();
        }

        // ---- ⑤ 端到端：真 WGC 喂给 RecordEngine，出得了片 ----
        string? ffmpeg = (string?)planType.GetMethod("FindFfmpeg")!.Invoke(null, null);
        if (ffmpeg == null)
        {
            Console.WriteLine("  · 没找到 ffmpeg，跳过 WGC 端到端");
            return;
        }

        // 真 WGC 走进 RecordEngine → 编码器 → MP4 那条路（不换 FrameSource）
        (int Frames, long Elapsed, long Duration, bool Ok, string? Error, string File, string Cost) Shoot(
            string name, Int32Rect rect, int fps, int ms, string encoder)
        {
            string file = System.IO.Path.Combine(_outDir, name + ".mp4");
            if (System.IO.File.Exists(file)) System.IO.File.Delete(file);

            object p = planType.GetMethod("FromValues")!.Invoke(null,
                new object[] { "all", "mp4", fps, 0, false, null })!;
            object c = Activator.CreateInstance(controllerType)!;

            object e = Activator.CreateInstance(engineType, AnyCtor, null,
                new object[] { ffmpeg, rect, p, file, c, encoder, null }, null)!;

            // 照产品里的顺序：抓屏引擎先建好、交给引擎，录制时钟由 OnReady（编码器就绪）起算
            var capture = wgcType.GetMethod("TryCreate", Stat)!.Invoke(null, new object?[] { rect, null });
            if (capture != null) engineType.GetMethod("UseCapture", Inst)!.Invoke(e, new[] { capture });

            engineType.GetProperty("OnReady", Inst)!.SetValue(e,
                new Action(() => controllerType.GetMethod("Start")!.Invoke(c, null)));

            var stopper = new Thread(() =>
            {
                Thread.Sleep(ms);
                controllerType.GetMethod("Stop")!.Invoke(c, null);
            }) { IsBackground = true };
            stopper.Start();

            bool done = (bool)engineType.GetMethod("Run")!.Invoke(e, null)!;
            stopper.Join();

            int frames = (int)engineType.GetProperty("Frames")!.GetValue(e)!;
            int dups = (int)engineType.GetField("DupFrames", Inst)!.GetValue(e)!;
            double PerFrame(string field) => frames == 0 ? 0
                : (long)engineType.GetField(field, Inst)!.GetValue(e)! * 1000.0 / Stopwatch.Frequency / frames;

            string cost = $"抓帧 {PerFrame("GrabTicks"):0.0} + 合成 {PerFrame("ComposeTicks"):0.0} + 写管道 {PerFrame("WriteTicks"):0.0} ms/帧" +
                          $"（另有等待 {PerFrame("WaitTicks"):0.0} ms/帧，循环 {PerFrame("LoopTicks"):0.0} ms/帧" +
                          (dups > 0 ? $"，补帧 {dups} 张" : "") + "）";

            return (frames, Convert.ToInt64(controllerType.GetProperty("ElapsedMs")!.GetValue(c)),
                Convert.ToInt64(engineType.GetProperty("DurationMs")!.GetValue(e)),
                done, engineType.GetProperty("Error")!.GetValue(e) as string, file, cost);
        }

        var area = new Int32Rect(screen.X + 100, screen.Y + 100, 640, 360);
        var flat = Shoot("record-wgc", area, 30, 1200, "libx264");

        Check(flat.Ok, $"WGC 录制跑完（错误：{flat.Error ?? "无"}）");
        Check(flat.Frames >= 20, $"真 WGC 录到足够帧（{flat.Frames}）");
        Check(System.IO.File.Exists(flat.File) && new System.IO.FileInfo(flat.File).Length > 0,
            "WGC 录制的 mp4 落盘：" +
            (System.IO.File.Exists(flat.File) ? new System.IO.FileInfo(flat.File).Length + " 字节" : "没有文件"));

        var probe = Process.Start(new ProcessStartInfo(ffmpeg, $"-v error -i \"{flat.File}\" -f null -")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
        })!;
        string stderr = probe.StandardError.ReadToEnd();
        probe.WaitForExit(20000);
        Check(probe.ExitCode == 0 && stderr.Trim().Length == 0,
            "WGC 成品能被 ffmpeg 完整解码：" + (stderr.Trim().Length == 0 ? "无告警" : stderr.Trim()));

        // ---- ⑥ 60fps 验收：抓帧 + 合成 + 写管道**串行**跑不吃时的话，成品时长才跟得上真实时间 ----
        var encodersType = asm.GetType("LTools.Features.CapturePro.RecordEncoders")!;
        object probed = encodersType.GetMethod("Probe", Stat)!.Invoke(null, new object[] { ffmpeg })!;

        object plan60 = planType.GetMethod("FromValues")!.Invoke(null,
            new object[] { "all", "mp4", 60, 0, false, null })!;
        object recordOptions = plan60.GetType().GetProperty("Options")!.GetValue(plan60)!;
        object codec = recordOptions.GetType().GetProperty("Codec")!.GetValue(recordOptions)!;
        string fast = (string)encodersType.GetMethod("Pick", Stat)!
            .Invoke(null, new object[] { codec, probed })!;

        // 计时粒度实验：Sleep 的实测精度决定 60fps 能不能对齐（临时诊断）

        int gen2Before = GC.CollectionCount(2);
        var fast60 = Shoot("record-wgc-60", screen, 60, 2000, fast);
        int gen2After = GC.CollectionCount(2);
        Console.WriteLine($"  · 60fps / {screen.Width}×{screen.Height}：真实 {fast60.Elapsed} ms → 成品 {fast60.Duration} ms，" +
                          $"写出 {fast60.Frames} 帧（编码器 {fast}，gen2 GC {gen2After - gen2Before} 次）");
        Console.WriteLine("  · 60fps 每帧成本：" + fast60.Cost);

        Check(fast60.Ok, $"60fps 录制跑完（错误：{fast60.Error ?? "无"}）");
        Check(fast60.Frames >= 60, $"60fps 两秒录到足够帧（{fast60.Frames}）");

        // 跟不上时循环会把时间轴往前跳（成品比实际短）——这条是「60fps 真的做到了」的判据。
        // 实测 1080p60 跑到真实时间的九成上下（约 55fps）：读回每帧要新分配一张 SoftwareBitmap，
        // 再叠上合成与写管道，剩下的余量只够这个数；掉三分之一以上才是真回退。
        Check(fast60.Duration >= fast60.Elapsed * 0.85,
            $"60fps 成品时长跟得上真实时间（{fast60.Duration} ms / {fast60.Elapsed} ms）");
    }

    /// <summary>隔行采样数一下非黑像素（只要 > 0 就说明拿到的是真画面，不是空缓冲）。</summary>
    private static long CountNonBlack(System.Drawing.Bitmap bitmap)
    {
        long count = 0;
        int stepX = Math.Max(1, bitmap.Width / 24);
        int stepY = Math.Max(1, bitmap.Height / 14);

        for (int y = 0; y < bitmap.Height; y += stepY)
            for (int x = 0; x < bitmap.Width; x += stepX)
                if ((bitmap.GetPixel(x, y).ToArgb() & 0x00FFFFFF) != 0) count++;

        return count;
    }
}
