using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LTools.Views.CapturePro;

namespace CaptureOverlaySmoke;

/// <summary>
/// P7 性能与 DPI / zoom 回归探针：
/// - 4K 程序化图 + 24 行长行：首次回填后台完成耗时、UI 线程心跳最大阻塞；
/// - 真 WPF 窗口缩放 / 平移帧耗时（UI 帧工作 p95 + CompositionTarget 帧间隔）；
/// - 本地假流式端点：点击翻译到首次请求、首个 delta 到画布更新；
/// - 50 张图切换后缓存计数封顶；
/// - DPI 100/125/150/200 × zoom 0.5/1/1.25/2 真窗口矩阵：断行一致、字号比例、重新栅格、暗色、4K / 长文导出。
/// 证据写到 %TEMP%\opencode\ocr-backfill-p7\，不入仓库。
/// </summary>
internal static partial class Program
{
    private const BindingFlags ProbeStatic = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
    private const BindingFlags ProbeInst = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

    private const int Probe4KWidth = 3840;
    private const int Probe4KHeight = 2160;
    private const int Probe4KLineCount = 24;
    private const int Probe4KFrameLineCount = 12;
    private const double Probe4KFrameWidthFraction = 0.26;

    private sealed class PerfReport
    {
        public string GeneratedAt { get; set; } = "";
        public MachineInfo Machine { get; set; } = new();
        public BackfillProbe Backfill { get; set; } = new();
        public FrameProbe Frames { get; set; } = new();
        public TranslationLatencyProbe Translation { get; set; } = new();
        public CacheProbe Cache { get; set; } = new();
    }

    private sealed class MachineInfo
    {
        public string Cpu { get; set; } = "";
        public int LogicalProcessors { get; set; }
        public ulong TotalMemoryMb { get; set; }
        public string Os { get; set; } = "";
        public string Runtime { get; set; } = "";
        public double ActualDpiScale { get; set; }
        public double PrimaryScreenWidthDip { get; set; }
        public double PrimaryScreenHeightDip { get; set; }
        public double PrimaryScreenWidthPx { get; set; }
        public double PrimaryScreenHeightPx { get; set; }
        public string Display { get; set; } = "";
        public int RenderTier { get; set; }
    }

    private sealed class BackfillProbe
    {
        public int Width { get; set; }
        public int Height { get; set; }
        public int Lines { get; set; }
        public double ImageBuildMs { get; set; }
        public List<BackfillStyleProbe> Styles { get; set; } = new();
    }

    private sealed class BackfillStyleProbe
    {
        public string Style { get; set; } = "";
        public double BackfillWallMs { get; set; }
        public double FirstFrameMs { get; set; }
        public double ReadyFrameMs { get; set; }
        public double UiMaxBlockMs { get; set; }
        public double UiP95BlockMs { get; set; }
        public int Heartbeats { get; set; }
        public bool Ready { get; set; }
    }

    private sealed class FrameProbe
    {
        public string Scenario { get; set; } = "";
        public int WindowWidth { get; set; }
        public int WindowHeight { get; set; }
        public double ZoomMin { get; set; }
        public double ZoomMax { get; set; }
        public int SyncFrames { get; set; }
        public double SyncP50Ms { get; set; }
        public double SyncP95Ms { get; set; }
        public double SyncMaxMs { get; set; }
        public int WorkFrames { get; set; }
        public double WorkP50Ms { get; set; }
        public double WorkP95Ms { get; set; }
        public double WorkMaxMs { get; set; }
        public int CompositionFrames { get; set; }
        public double CompositionP50Ms { get; set; }
        public double CompositionP95Ms { get; set; }
        public double CompositionMaxMs { get; set; }
        public double RefreshHz { get; set; }
        public List<FrameCadence> Cadences { get; set; } = new();
    }

    private sealed class FrameCadence
    {
        public string Label { get; set; } = "";
        public int Frames { get; set; }
        public double P50Ms { get; set; }
        public double P95Ms { get; set; }
        public double MaxMs { get; set; }
        public double RefreshHz { get; set; }
        public double HandlerP95Ms { get; set; }
        public double WorkP50Ms { get; set; }
        public double WorkP95Ms { get; set; }
        public double WorkMaxMs { get; set; }
    }

    private sealed class TranslationLatencyProbe
    {
        public double ClickToFirstRequestMs { get; set; }
        public double FirstDeltaToCanvasMs { get; set; }
        public int Requests { get; set; }
        public bool FirstDeltaPublished { get; set; }
        public string FirstDeltaText { get; set; } = "";
    }

    private sealed class CacheProbe
    {
        public int ImagesSwitched { get; set; }
        public int GlyphCount { get; set; }
        public int ProjectedCount { get; set; }
        public int BrushCount { get; set; }
        public int MeasurerCount { get; set; }
        public int GlyphCapacity { get; set; }
        public int ProjectedCapacity { get; set; }
        public int BrushCapacity { get; set; }
        public int MeasurerCapacity { get; set; }
        public int TranslationCacheCount { get; set; }
        public int TranslationCacheCapacity { get; set; }
        public int LayoutCacheCount { get; set; }
        public int LayoutCacheCapacity { get; set; }
        public int BackfillCacheCount { get; set; }
        public int CanvasEntriesAfterRelease { get; set; }
        public long ManagedBytesAfter { get; set; }
    }

    private sealed class MatrixReport
    {
        public string GeneratedAt { get; set; } = "";
        public List<MatrixCombo> Combos { get; set; } = new();
        public bool LineBreaksIdentical { get; set; }
        public double MaxFontRatioErrorPercent { get; set; }
        public RasterProbe Raster { get; set; } = new();
        public DarkProbe Dark { get; set; } = new();
        public ExportProbe LongExport { get; set; } = new();
        public ExportProbe Export4K { get; set; } = new();
    }

    private sealed class MatrixCombo
    {
        public double Dpi { get; set; }
        public double ActualDpi { get; set; }
        public double Zoom { get; set; }
        public int Lines { get; set; }
        public string BreakSignature { get; set; } = "";
        public double MinFontSize { get; set; }
        public double MaxFontSize { get; set; }
        public int OverflowLines { get; set; }
        public bool BreaksMatchBaseline { get; set; }
        public double FontRatioErrorPercent { get; set; }
        public string Screenshot { get; set; } = "";
    }

    private sealed class RasterProbe
    {
        public double Zoom1VsZoom2MeanAbsDiff { get; set; }
        public double DirectEdgeEnergy { get; set; }
        public double UpscaledEdgeEnergy { get; set; }
        public bool DirectNotBitmapStretch { get; set; }
        public string Zoom1File { get; set; } = "";
        public string Zoom2File { get; set; } = "";
    }

    private sealed class DarkProbe
    {
        public string ContainerColor { get; set; } = "";
        public string RegionBackgroundPixel { get; set; } = "";
        public string TextPixel { get; set; } = "";
        public int LightTextPixels { get; set; }
        public bool Ok { get; set; }
        public string Screenshot { get; set; } = "";
    }

    private sealed class ExportProbe
    {
        public int Width { get; set; }
        public int Height { get; set; }
        public double ElapsedMs { get; set; }
        public int OverflowLines { get; set; }
        public bool Ok { get; set; }
        public string Preview { get; set; } = "";
    }

    // ============ 入口 ============

    private static void PerfSection()
    {
        string root = Path.Combine(Path.GetTempPath(), "opencode", "ocr-backfill-p7");
        Directory.CreateDirectory(root);
        var asm = typeof(CaptureOverlayWindow).Assembly;
        var report = new PerfReport
        {
            GeneratedAt = DateTimeOffset.Now.ToString("O"),
            Machine = ReadMachineInfo(),
        };

        ProbeBackfill4K(asm, root, report);
        ProbeFrames(asm, root, report);
        ProbeTranslationLatency(asm, root, report);
        ProbeCaches(asm, root, report);

        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        File.WriteAllText(Path.Combine(root, "perf.json"), JsonSerializer.Serialize(report, options), Encoding.UTF8);
        File.WriteAllText(Path.Combine(root, "perf.md"), BuildPerfMarkdown(report), Encoding.UTF8);
        Console.WriteLine("P7 性能证据：" + root);
    }

    private static void MatrixSection()
    {
        string root = Path.Combine(Path.GetTempPath(), "opencode", "ocr-backfill-p7");
        string matrixDir = Path.Combine(root, "matrix");
        Directory.CreateDirectory(matrixDir);
        var asm = typeof(CaptureOverlayWindow).Assembly;
        var report = new MatrixReport { GeneratedAt = DateTimeOffset.Now.ToString("O") };

        ProbeMatrix(asm, matrixDir, report);
        ProbeDarkTheme(asm, matrixDir, report);
        ProbeExports(asm, matrixDir, report);

        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        File.WriteAllText(Path.Combine(root, "matrix.json"), JsonSerializer.Serialize(report, options), Encoding.UTF8);
        File.WriteAllText(Path.Combine(root, "matrix.md"), BuildMatrixMarkdown(report), Encoding.UTF8);
        Console.WriteLine("P7 矩阵证据：" + root);
    }

    // ============ 参考机 ============

    [StructLayout(LayoutKind.Sequential)]
    private struct ProbeMemoryStatus
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref ProbeMemoryStatus status);

    private static MachineInfo ReadMachineInfo()
    {
        string cpu = "";
        try
        {
            cpu = Microsoft.Win32.Registry.GetValue(
                @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0",
                "ProcessorNameString", "") as string ?? "";
        }
        catch
        {
            // 读不到就留空
        }

        ulong memoryMb = 0;
        try
        {
            var status = new ProbeMemoryStatus { Length = (uint)Marshal.SizeOf<ProbeMemoryStatus>() };
            if (GlobalMemoryStatusEx(ref status)) memoryMb = status.TotalPhys / (1024 * 1024);
        }
        catch
        {
            // 忽略
        }

        double dpi = 1;
        try
        {
            var probe = new Window
            {
                WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false,
                Width = 100, Height = 100, Left = -10000, Top = -10000,
            };
            probe.Show();
            dpi = VisualTreeHelper.GetDpi(probe).DpiScaleX;
            probe.Close();
        }
        catch
        {
            // 忽略
        }

        return new MachineInfo
        {
            Cpu = cpu.Trim(),
            LogicalProcessors = Environment.ProcessorCount,
            TotalMemoryMb = memoryMb,
            Os = RuntimeInformation.OSDescription,
            Runtime = RuntimeInformation.FrameworkDescription,
            ActualDpiScale = dpi,
            PrimaryScreenWidthDip = SystemParameters.PrimaryScreenWidth,
            PrimaryScreenHeightDip = SystemParameters.PrimaryScreenHeight,
            PrimaryScreenWidthPx = SystemParameters.PrimaryScreenWidth * dpi,
            PrimaryScreenHeightPx = SystemParameters.PrimaryScreenHeight * dpi,
            Display = $"{SystemParameters.PrimaryScreenWidth:0}×{SystemParameters.PrimaryScreenHeight:0} DIP @ {dpi * 100:0}%",
            RenderTier = RenderCapability.Tier >> 16,
        };
    }

    // ============ 程序化样本 ============

    private static List<(double X, double Y, double W, double H)> ProbeLineRects(int width, int height,
        int count, double widthFraction = 0.8)
    {
        var rects = new List<(double, double, double, double)>(count);
        double marginX = Math.Max(12, width * 0.04);
        double top = Math.Max(10, height * 0.03);
        double bottom = top;
        double row = (height - top - bottom) / Math.Max(1, count);
        double lineHeight = Math.Max(8, Math.Min(row * 0.72, 44));
        for (int i = 0; i < count; i++)
        {
            double w = Math.Max(40, width * widthFraction - (i % 4) * width * 0.02);
            double x = marginX + (i % 3) * width * 0.006;
            double y = top + i * row + (row - lineHeight) / 2;
            rects.Add((x, y, w, lineHeight));
        }

        return rects;
    }

    private static BitmapSource BuildProbeImage(int width, int height,
        IReadOnlyList<(double X, double Y, double W, double H)> rects, bool dark)
    {
        int stride = width * 4;
        var pixels = new byte[checked(stride * height)];
        byte baseR = dark ? (byte)28 : (byte)246;
        byte baseG = dark ? (byte)28 : (byte)246;
        byte baseB = dark ? (byte)32 : (byte)250;
        byte inkR = dark ? (byte)232 : (byte)28;
        byte inkG = dark ? (byte)232 : (byte)28;
        byte inkB = dark ? (byte)236 : (byte)32;

        for (int y = 0; y < height; y++)
        {
            byte delta = (byte)((y * 10 / Math.Max(1, height)) - 5);
            byte r = (byte)Math.Clamp(baseR + delta, 0, 255);
            byte g = (byte)Math.Clamp(baseG + delta, 0, 255);
            byte b = (byte)Math.Clamp(baseB + delta, 0, 255);
            int offset = y * stride;
            for (int x = 0; x < width; x++)
            {
                int p = offset + x * 4;
                pixels[p] = b;
                pixels[p + 1] = g;
                pixels[p + 2] = r;
                pixels[p + 3] = 255;
            }
        }

        // 每行画一串字块（给模糊 / 估色一点真实纹理，纯色模式也看得出区域）
        foreach (var rect in rects)
        {
            int x0 = (int)Math.Round(rect.X);
            int y0 = (int)Math.Round(rect.Y + rect.H * 0.18);
            int x1 = (int)Math.Round(rect.X + rect.W);
            int y1 = (int)Math.Round(rect.Y + rect.H * 0.78);
            int h = Math.Max(1, y1 - y0);
            for (int x = x0; x < x1; x++)
            {
                bool gap = ((x - x0) % 11) >= 8;
                if (gap) continue;
                for (int y = y0; y < y0 + h; y++)
                {
                    if (y < 0 || y >= height) continue;
                    int p = y * stride + x * 4;
                    pixels[p] = inkB;
                    pixels[p + 1] = inkG;
                    pixels[p + 2] = inkR;
                    pixels[p + 3] = 255;
                }
            }
        }

        BitmapSource bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null,
            pixels, stride);
        bitmap.Freeze();
        return bitmap;
    }

    private static object[] BuildProbeLines(Assembly asm, int width, int height, int count, bool dark,
        bool longText, out string[] texts, double widthFraction = 0.8)
    {
        Type lineType = asm.GetType("LTools.Features.CapturePro.OcrTextLine")!;
        Type quadType = asm.GetType("LTools.Features.TextQuad")!;
        Type rgbType = asm.GetType("LTools.Features.CapturePro.Rgb")!;
        Type dirType = asm.GetType("LTools.Features.OcrTextDirection")!;
        MethodInfo fromRect = quadType.GetMethod("FromRect", ProbeStatic, null,
            new[] { typeof(double), typeof(double), typeof(double), typeof(double) }, null)!;
        object bg = Activator.CreateInstance(rgbType, new object[] { dark ? (byte)28 : (byte)246,
            dark ? (byte)28 : (byte)246, dark ? (byte)32 : (byte)250 })!;
        object fg = Activator.CreateInstance(rgbType, new object[] { dark ? (byte)232 : (byte)28,
            dark ? (byte)232 : (byte)28, dark ? (byte)236 : (byte)32 })!;
        object horizontal = Enum.Parse(dirType, "Horizontal");
        var rects = ProbeLineRects(width, height, count, widthFraction);
        var lines = new object[count];
        texts = new string[count];
        for (int i = 0; i < count; i++)
        {
            var rect = rects[i];
            // 文本自然宽度贴近行框宽度（源行实测就是这样），避免合成样本被拉出夸张字距。
            int targetChars = Math.Clamp((int)Math.Ceiling(rect.W * 2.1 / Math.Max(1, rect.H)), 12, 140);
            var sb = new StringBuilder();
            sb.Append($"第 {i + 1} 行{(longText ? "长文本" : "文字层")}探针 Probe line {i + 1} ");
            string filler = longText
                ? "缩放与 DPI 不改变断行和字号 Sample paragraph "
                : "性能与回填验证文本 Sample text ";
            while (sb.Length < targetChars) sb.Append(filler);
            string text = sb.ToString(0, Math.Min(targetChars, sb.Length));
            texts[i] = text;
            object line = Activator.CreateInstance(lineType)!;
            lineType.GetProperty("Index", ProbeInst)!.SetValue(line, i);
            lineType.GetProperty("Text", ProbeInst)!.SetValue(line, text);
            lineType.GetProperty("Quad", ProbeInst)!.SetValue(line,
                fromRect.Invoke(null, new object[] { rect.X, rect.Y, rect.W, rect.H }));
            lineType.GetProperty("Direction", ProbeInst)!.SetValue(line, horizontal);
            lineType.GetProperty("TextColor", ProbeInst)!.SetValue(line, fg);
            lineType.GetProperty("BackgroundColor", ProbeInst)!.SetValue(line, bg);
            lineType.GetProperty("HasTextColor", ProbeInst)!.SetValue(line, true);
            lines[i] = line;
        }

        return lines;
    }

    private static Array ToTypedArray(Type elementType, IReadOnlyList<object> items)
    {
        Array array = Array.CreateInstance(elementType, items.Count);
        for (int i = 0; i < items.Count; i++) array.SetValue(items[i], i);
        return array;
    }

    // ============ 画布探针窗口 ============

    private static (Window Window, ScrollViewer Scroll, FrameworkElement Canvas, Type CanvasType)
        CreateProbeCanvasWindow(int widthDip, int heightDip)
    {
        var asm = typeof(CaptureOverlayWindow).Assembly;
        Type canvasType = asm.GetType("LTools.Views.CapturePro.CaptureOcrCanvas")!;
        var canvas = (FrameworkElement)Activator.CreateInstance(canvasType, true)!;
        canvas.HorizontalAlignment = HorizontalAlignment.Left;
        canvas.VerticalAlignment = VerticalAlignment.Top;
        var scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            CanContentScroll = false,
            Focusable = false,
            Content = canvas,
        };
        var host = new Grid { ClipToBounds = true, Background = Brushes.Transparent };
        host.Children.Add(scroll);
        var window = new Window
        {
            WindowStyle = WindowStyle.None,
            ShowInTaskbar = false,
            ShowActivated = false,
            ResizeMode = ResizeMode.NoResize,
            Width = widthDip,
            Height = heightDip,
            Left = 40,
            Top = 40,
            Content = host,
            Background = Brushes.Black,
        };
        window.Show();
        Pump(window);
        return (window, scroll, canvas, canvasType);
    }

    private static void AttachProbeCanvas(Assembly asm, FrameworkElement canvas, BitmapSource? source,
        string[] texts, IReadOnlyList<object> lines, int width, int height, bool imageBase, bool fill,
        string fillStyle, double zoom, string[]? translation = null, IReadOnlyList<object>? translationLayer = null)
    {
        Type canvasType = canvas.GetType();
        Type lineType = asm.GetType("LTools.Features.CapturePro.OcrTextLine")!;
        Type modelType = asm.GetType("LTools.Features.CapturePro.OcrTextEditModel")!;
        object model = Activator.CreateInstance(modelType, true)!;
        modelType.GetMethod("Load", ProbeInst)!.Invoke(model, new object[] { texts });
        canvasType.GetMethod("Attach", ProbeInst)!.Invoke(canvas,
            new object[] { model, ToTypedArray(lineType, lines), width, height });
        if (source != null)
            canvasType.GetMethod("SetSourceImage", ProbeInst)!.Invoke(canvas, new object?[] { source });
        canvasType.GetMethod("SetImageBase", ProbeInst)!.Invoke(canvas, new object[] { imageBase });
        canvasType.GetMethod("SetFillBackground", ProbeInst)!.Invoke(canvas, new object[] { fill });
        canvasType.GetMethod("SetFillStyle", ProbeInst)!.Invoke(canvas, new object?[] { fillStyle });
        canvasType.GetMethod("SetZoom", ProbeInst)!.Invoke(canvas, new object[] { zoom });
        if (translation != null)
        {
            object? layer = translationLayer == null ? null : ToTypedArray(lineType, translationLayer);
            canvasType.GetMethod("SetTranslation", ProbeInst)!.Invoke(canvas,
                new object?[] { translation, layer, false, null });
        }
    }

    private static object? CanvasProp(FrameworkElement canvas, string name) =>
        canvas.GetType().GetProperty(name, ProbeInst)!.GetValue(canvas);

    private static bool CanvasBackfillReady(FrameworkElement canvas) =>
        (bool)CanvasProp(canvas, "BackfillReady")!;

    private static bool WaitCanvasBackfill(FrameworkElement canvas, Window window, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            PumpFor(window, 5);
            if (CanvasBackfillReady(canvas)) return true;
        }

        Pump(window);
        return CanvasBackfillReady(canvas);
    }

    private static bool WaitCanvasPlans(FrameworkElement canvas, Window window, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (!(bool)CanvasProp(canvas, "PlansPending")!) return true;
            PumpFor(window, 5);
        }

        Pump(window);
        return !(bool)CanvasProp(canvas, "PlansPending")!;
    }

    private static bool WaitCanvasReady(FrameworkElement canvas, Window window, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            PumpFor(window, 5);
            if (CanvasBackfillReady(canvas) && !(bool)CanvasProp(canvas, "PlansPending")!)
                return true;
        }

        Pump(window);
        return CanvasBackfillReady(canvas) && !(bool)CanvasProp(canvas, "PlansPending")!;
    }

    private static BitmapSource RenderProbeWindow(Window window, double dpi = 1.0)
    {
        var content = (FrameworkElement)window.Content;
        content.UpdateLayout();
        int pixelWidth = Math.Max(1, (int)Math.Round(content.ActualWidth * dpi));
        int pixelHeight = Math.Max(1, (int)Math.Round(content.ActualHeight * dpi));
        var bitmap = new RenderTargetBitmap(pixelWidth, pixelHeight, 96 * dpi, 96 * dpi,
            PixelFormats.Pbgra32);
        bitmap.Render(content);
        bitmap.Freeze();
        return bitmap;
    }

    private static byte[] ProbePixels(BitmapSource source)
    {
        BitmapSource bgra = source.Format == PixelFormats.Bgra32
            ? source
            : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        int stride = bgra.PixelWidth * 4;
        var pixels = new byte[stride * bgra.PixelHeight];
        bgra.CopyPixels(pixels, stride, 0);
        return pixels;
    }

    private static double ProbePercentile(IReadOnlyList<double> values, double percentile)
    {
        if (values.Count == 0) return 0;
        var sorted = values.OrderBy(v => v).ToList();
        int index = (int)Math.Ceiling(percentile * sorted.Count) - 1;
        return sorted[Math.Clamp(index, 0, sorted.Count - 1)];
    }

    private sealed class ProbeUiHeartbeat : IDisposable
    {
        private readonly Dispatcher _dispatcher;
        private readonly CancellationTokenSource _cts = new();
        private readonly Thread _thread;
        private readonly object _gate = new();
        public List<double> Latencies { get; } = new();

        public (int Count, double Max) Snapshot()
        {
            lock (_gate)
                return (Latencies.Count, Latencies.Count == 0 ? 0 : Latencies.Max());
        }

        public ProbeUiHeartbeat(Dispatcher dispatcher)
        {
            _dispatcher = dispatcher;
            _thread = new Thread(Loop) { IsBackground = true, Name = "p7-ui-heartbeat" };
            _thread.Start();
        }

        private void Loop()
        {
            while (!_cts.IsCancellationRequested)
            {
                long start = Stopwatch.GetTimestamp();
                try
                {
                    _dispatcher.Invoke(new Action(() => { }), DispatcherPriority.Normal);
                }
                catch
                {
                    return;
                }

                long end = Stopwatch.GetTimestamp();
                double ms = Stopwatch.GetElapsedTime(start, end).TotalMilliseconds;
                lock (_gate) Latencies.Add(ms);
                Thread.Sleep(0);
            }
        }

        public void Stop(Window window)
        {
            _cts.Cancel();
            var sw = Stopwatch.StartNew();
            while (_thread.IsAlive && sw.ElapsedMilliseconds < 1500)
                PumpFor(window, 2);
            _thread.Join(300);
        }

        public void Dispose()
        {
            _cts.Cancel();
            _cts.Dispose();
        }
    }

    // ============ 1) 4K 回填 ============

    private static void ProbeBackfill4K(Assembly asm, string root, PerfReport report)
    {
        // 先做一次小图预热（初始化 WPF 文本栈 / JIT），再量 4K 首次回填；冷启动初始化不计入 4K 探针。
        {
            var warmRects = ProbeLineRects(320, 120, 2);
            BitmapSource warmImage = BuildProbeImage(320, 120, warmRects, dark: false);
            object[] warmLines = BuildProbeLines(asm, 320, 120, 2, false, false, out string[] warmTexts);
            var (warmWindow, _, warmCanvas, _) = CreateProbeCanvasWindow(360, 160);
            try
            {
                AttachProbeCanvas(asm, warmCanvas, warmImage, warmTexts, warmLines, 320, 120,
                    imageBase: true, fill: true, fillStyle: "background_fill", zoom: 1.0);
                WaitCanvasBackfill(warmCanvas, warmWindow, 4000);
                PumpFor(warmWindow, 30);
            }
            finally
            {
                warmWindow.Close();
                PumpFor(20);
            }
        }

        var imageWatch = Stopwatch.StartNew();
        var rects = ProbeLineRects(Probe4KWidth, Probe4KHeight, Probe4KLineCount, 0.26);
        BitmapSource image = BuildProbeImage(Probe4KWidth, Probe4KHeight, rects, dark: false);
        imageWatch.Stop();
        object[] lines = BuildProbeLines(asm, Probe4KWidth, Probe4KHeight, Probe4KLineCount, false,
            longText: false, out string[] texts, widthFraction: 0.26);

        int winW = Math.Min(1000, Math.Max(640, (int)SystemParameters.PrimaryScreenWidth - 120));
        int winH = Math.Min(700, Math.Max(420, (int)SystemParameters.PrimaryScreenHeight - 160));
        double fitZoom = Math.Min(winW / (double)Probe4KWidth, winH / (double)Probe4KHeight) * 0.92;

        report.Backfill.Width = Probe4KWidth;
        report.Backfill.Height = Probe4KHeight;
        report.Backfill.Lines = Probe4KLineCount;
        report.Backfill.ImageBuildMs = Math.Round(imageWatch.Elapsed.TotalMilliseconds, 2);

        foreach (string style in new[] { "background_fill", "blur" })
        {
            var (window, _, canvas, _) = CreateProbeCanvasWindow(winW, winH);
            try
            {
                // 先把 4K 源图画上屏（真实路径：窗口先显示原图，再准备回填），把首次 4K 贴图上传排除在回填探针外。
                AttachProbeCanvas(asm, canvas, image, Array.Empty<string>(), Array.Empty<object>(),
                    Probe4KWidth, Probe4KHeight, imageBase: true, fill: false,
                    fillStyle: "background_fill", zoom: fitZoom);
                PumpFor(window, 80);
                using var heartbeat = new ProbeUiHeartbeat(window.Dispatcher);
                Thread.Sleep(8); // 让心跳先排上一拍
                var attachWatch = Stopwatch.StartNew();
                AttachProbeCanvas(asm, canvas, image, texts, lines, Probe4KWidth, Probe4KHeight,
                    imageBase: true, fill: true, fillStyle: style, zoom: fitZoom);
                attachWatch.Stop();
                window.UpdateLayout();
                // 只泵真实 WPF 渲染（不走 RenderTargetBitmap 软件回读），量 UI 线程实际阻塞。
                var firstFrame = Stopwatch.StartNew();
                while (firstFrame.ElapsedMilliseconds < 800 && !CanvasBackfillReady(canvas) &&
                       !(bool)CanvasProp(canvas, "BackfillPending")!)
                    PumpFor(window, 5);
                firstFrame.Stop();
                var wall = Stopwatch.StartNew();
                bool ready = WaitCanvasBackfill(canvas, window, 15000);
                wall.Stop();
                bool plansReady = WaitCanvasPlans(canvas, window, 15000);
                double readyFrameMs = 0;
                {
                    var frame = new DispatcherFrame();
                    var guard = new DispatcherTimer(DispatcherPriority.Send, window.Dispatcher)
                    {
                        Interval = TimeSpan.FromMilliseconds(1000),
                    };
                    guard.Tick += (_, _) => frame.Continue = false;
                    var frameWatch = Stopwatch.StartNew();
                    EventHandler? handler = null;
                    handler = (_, _) =>
                    {
                        frameWatch.Stop();
                        readyFrameMs = frameWatch.Elapsed.TotalMilliseconds;
                        frame.Continue = false;
                    };
                    CompositionTarget.Rendering += handler;
                    canvas.InvalidateVisual();
                    guard.Start();
                    Dispatcher.PushFrame(frame);
                    guard.Stop();
                    CompositionTarget.Rendering -= handler;
                }

                heartbeat.Stop(window);
                double maxBlock = heartbeat.Latencies.Count == 0 ? 0 : heartbeat.Latencies.Max();
                double p95 = ProbePercentile(heartbeat.Latencies, 0.95);
                var probe = new BackfillStyleProbe
                {
                    Style = style,
                    BackfillWallMs = Math.Round(attachWatch.Elapsed.TotalMilliseconds +
                                                firstFrame.Elapsed.TotalMilliseconds +
                                                wall.Elapsed.TotalMilliseconds, 2),
                    FirstFrameMs = Math.Round(firstFrame.Elapsed.TotalMilliseconds, 2),
                    ReadyFrameMs = Math.Round(readyFrameMs, 2),
                    UiMaxBlockMs = Math.Round(maxBlock, 2),
                    UiP95BlockMs = Math.Round(p95, 2),
                    Heartbeats = heartbeat.Latencies.Count,
                    Ready = ready,
                };
                report.Backfill.Styles.Add(probe);
                Console.WriteLine($"4K 回填 [{style}]：后台完成 {probe.BackfillWallMs:0.0}ms（Attach {attachWatch.Elapsed.TotalMilliseconds:0.0}ms），" +
                    $"首帧启动 {probe.FirstFrameMs:0.0}ms，就绪帧 {probe.ReadyFrameMs:0.0}ms，" +
                    $"UI 最大阻塞 {probe.UiMaxBlockMs:0.0}ms（p95 {probe.UiP95BlockMs:0.0}ms，{probe.Heartbeats} 拍）");
                Check(ready && plansReady, $"4K 回填 [{style}]：后台预计算与排版计划完成并回到缓存");
                Check(probe.UiMaxBlockMs <= 50.0,
                    $"4K 回填 [{style}]：UI 线程单次阻塞 ≤50ms（实测 {probe.UiMaxBlockMs:0.0}ms）");
            }
            finally
            {
                window.Close();
                PumpFor(30);
            }
        }
    }

    // ============ 2) 缩放 / 平移帧耗时 ============

    private static void ProbeFrames(Assembly asm, string root, PerfReport report)
    {
        var rects = ProbeLineRects(Probe4KWidth, Probe4KHeight, Probe4KFrameLineCount,
            Probe4KFrameWidthFraction);
        BitmapSource image = BuildProbeImage(Probe4KWidth, Probe4KHeight, rects, dark: false);
        object[] lines = BuildProbeLines(asm, Probe4KWidth, Probe4KHeight, Probe4KFrameLineCount, false,
            longText: false, out string[] texts, widthFraction: Probe4KFrameWidthFraction);
        int winW = Math.Min(960, Math.Max(640, (int)SystemParameters.PrimaryScreenWidth - 160));
        int winH = Math.Min(640, Math.Max(400, (int)SystemParameters.PrimaryScreenHeight - 200));
        var (window, scroll, canvas, _) = CreateProbeCanvasWindow(winW, winH);
        try
        {
            AttachProbeCanvas(asm, canvas, image, texts, lines, Probe4KWidth, Probe4KHeight,
                imageBase: true, fill: true, fillStyle: "background_fill", zoom: 0.5);
            Check(WaitCanvasReady(canvas, window, 15000), "帧探针：4K 回填与排版计划就绪");
            window.UpdateLayout();
            PumpFor(window, 120);
            // 预热：把整张画布（含屏幕外文字行）完整栅格一次，避免平移首次露出某行时的首绘尖峰混进稳态帧耗时。
            {
                int warmW = Math.Max(1, (int)Math.Ceiling(canvas.ActualWidth));
                int warmH = Math.Max(1, (int)Math.Ceiling(canvas.ActualHeight));
                if (warmW <= 8192 && warmH <= 8192)
                {
                    var warm = new RenderTargetBitmap(warmW, warmH, 96, 96, PixelFormats.Pbgra32);
                    warm.Render(canvas);
                }
            }
            PumpFor(window, 40);

            double[] zooms = { 0.5, 0.75, 1.0, 1.25, 1.5, 2.0 };
            MethodInfo setZoomMethod = canvas.GetType().GetMethod("SetZoom", ProbeInst)!;
            object[] zoomArgs = new object[1];

            FrameCadence MeasureCadence(string label, bool changeZoom, bool pan, bool invalidate,
                int targetFrames = 100)
            {
                var frameIntervals = new List<double>();
                var handlerCosts = new List<double>();
                var workCosts = new List<double>();
                long lastTicks = 0;
                int frames = 0;
                var frame = new DispatcherFrame();
                var guard = new DispatcherTimer(DispatcherPriority.Send, window.Dispatcher)
                {
                    Interval = TimeSpan.FromMilliseconds(6000),
                };
                guard.Tick += (_, _) => frame.Continue = false;
                EventHandler? handler = null;
                handler = (_, _) =>
                {
                    long now = Stopwatch.GetTimestamp();
                    if (lastTicks != 0)
                        frameIntervals.Add(Stopwatch.GetElapsedTime(lastTicks, now).TotalMilliseconds);
                    lastTicks = now;
                    frames++;
                    if (frames >= targetFrames)
                    {
                        frame.Continue = false;
                        return;
                    }

                    long h0 = Stopwatch.GetTimestamp();
                    if (changeZoom)
                    {
                        // 真实缩放节奏：每帧小幅变化（0.5 ↔ 2.0 平滑往返），不是瞬间跳档。
                        int phase = frames % 120;
                        double t = phase <= 60 ? phase / 60.0 : (120 - phase) / 60.0;
                        double zoom = 0.5 + t * 1.5;
                        zoomArgs[0] = zoom;
                        setZoomMethod.Invoke(canvas, zoomArgs);
                    }

                    if (pan)
                    {
                        // 真实平移：每帧移动少量像素，不跨屏跳跃。
                        scroll.ScrollToHorizontalOffset(Math.Min(frames * 8, 900));
                        scroll.ScrollToVerticalOffset(Math.Min(frames * 5, 500));
                    }

                    if (invalidate && !changeZoom && !pan) canvas.InvalidateVisual();
                    long w0 = Stopwatch.GetTimestamp();
                    window.UpdateLayout(); // 同步做布局 + OnRender（绘制指令记录）
                    long w1 = Stopwatch.GetTimestamp();
                    handlerCosts.Add(Stopwatch.GetElapsedTime(h0).TotalMilliseconds);
                    workCosts.Add(Stopwatch.GetElapsedTime(w0, w1).TotalMilliseconds);
                };
                CompositionTarget.Rendering += handler;
                guard.Start();
                Dispatcher.PushFrame(frame);
                guard.Stop();
                CompositionTarget.Rendering -= handler;
                double p50 = ProbePercentile(frameIntervals, 0.50);
                var cadence = new FrameCadence
                {
                    Label = label,
                    Frames = frameIntervals.Count,
                    P50Ms = Math.Round(p50, 2),
                    P95Ms = Math.Round(ProbePercentile(frameIntervals, 0.95), 2),
                    MaxMs = Math.Round(frameIntervals.Count == 0 ? 0 : frameIntervals.Max(), 2),
                    RefreshHz = Math.Round(p50 > 0 ? 1000.0 / p50 : 0, 1),
                    HandlerP95Ms = Math.Round(ProbePercentile(handlerCosts, 0.95), 2),
                    WorkP50Ms = Math.Round(ProbePercentile(workCosts, 0.50), 3),
                    WorkP95Ms = Math.Round(ProbePercentile(workCosts, 0.95), 3),
                    WorkMaxMs = Math.Round(workCosts.Count == 0 ? 0 : workCosts.Max(), 3),
                };
                report.Frames.Cadences.Add(cadence);
                Console.WriteLine($"帧诊断 [{label}]：{cadence.Frames} 帧间隔 p50 {cadence.P50Ms:0.00} / " +
                    $"p95 {cadence.P95Ms:0.00} / max {cadence.MaxMs:0.00} ms（约 {cadence.RefreshHz:0.0}Hz），" +
                    $"帧工作 p50 {cadence.WorkP50Ms:0.000} / p95 {cadence.WorkP95Ms:0.000} / max {cadence.WorkMaxMs:0.000} ms");
                return cadence;
            }

            // 先量主场景：4K 长行 + 缩放/平移（真实窗口合成）
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            var primary = MeasureCadence("4K 长行 · zoom+pan", changeZoom: true, pan: true, invalidate: true);
            // 诊断：固定缩放只平移 / 只缩放 / 仅重绘，定位瓶颈
            _ = MeasureCadence("4K 长行 · pan only", changeZoom: false, pan: true, invalidate: true);
            _ = MeasureCadence("4K 长行 · zoom only", changeZoom: true, pan: false, invalidate: true);
            _ = MeasureCadence("4K 长行 · repaint only", changeZoom: false, pan: false, invalidate: true);

            // 同步渲染成本（RenderTargetBitmap 软件回读，参考记录）
            var syncCosts = new List<double>();
            for (int i = 0; i < 2; i++) _ = RenderProbeWindow(window);
            for (int i = 0; i < 24; i++)
            {
                double zoom = zooms[i % zooms.Length];
                var sw = Stopwatch.StartNew();
                canvas.GetType().GetMethod("SetZoom", ProbeInst)!.Invoke(canvas, new object[] { zoom });
                scroll.ScrollToHorizontalOffset((i * 97) % 600);
                scroll.ScrollToVerticalOffset((i * 53) % 400);
                window.UpdateLayout();
                _ = RenderProbeWindow(window);
                sw.Stop();
                syncCosts.Add(sw.Elapsed.TotalMilliseconds);
            }

            // 空文字层（只画 4K 底图）对照
            AttachProbeCanvas(asm, canvas, image, Array.Empty<string>(), Array.Empty<object>(),
                Probe4KWidth, Probe4KHeight, imageBase: true, fill: true,
                fillStyle: "background_fill", zoom: 0.5);
            WaitCanvasReady(canvas, window, 15000);
            window.UpdateLayout();
            PumpFor(window, 80);
            _ = MeasureCadence("4K 无文字 · zoom+pan", changeZoom: true, pan: true, invalidate: true);

            var probe = new FrameProbe
            {
                Scenario = "4K(3840×2160) 12 行长行文字层（行宽 26%）+ 回填底图；zoom 0.5/0.75/1/1.25/1.5/2 平滑往返 + 平移",
                WindowWidth = winW,
                WindowHeight = winH,
                ZoomMin = 0.5,
                ZoomMax = 2.0,
                SyncFrames = syncCosts.Count,
                SyncP50Ms = Math.Round(ProbePercentile(syncCosts, 0.50), 2),
                SyncP95Ms = Math.Round(ProbePercentile(syncCosts, 0.95), 2),
                SyncMaxMs = Math.Round(syncCosts.Count == 0 ? 0 : syncCosts.Max(), 2),
                WorkFrames = primary.Frames,
                WorkP50Ms = primary.WorkP50Ms,
                WorkP95Ms = primary.WorkP95Ms,
                WorkMaxMs = primary.WorkMaxMs,
                CompositionFrames = primary.Frames,
                CompositionP50Ms = primary.P50Ms,
                CompositionP95Ms = primary.P95Ms,
                CompositionMaxMs = primary.MaxMs,
                RefreshHz = primary.RefreshHz,
            };
            report.Frames = probe;
            Console.WriteLine($"帧探针主场景：帧工作 p50 {probe.WorkP50Ms:0.000} / " +
                $"p95 {probe.WorkP95Ms:0.000} / max {probe.WorkMaxMs:0.000} ms；" +
                $"合成帧间隔 p50 {probe.CompositionP50Ms:0.00} / " +
                $"p95 {probe.CompositionP95Ms:0.00} / max {probe.CompositionMaxMs:0.00} ms（约 {probe.RefreshHz:0.0}Hz）");
            Check(probe.WorkP95Ms <= 16.7,
                $"缩放 / 平移帧工作耗时 p95 ≤16.7ms（实测 {probe.WorkP95Ms:0.000}ms）");
        }
        finally
        {
            window.Close();
            PumpFor(30);
        }
    }

    // ============ 3) 翻译流式时限 ============

    private static void ProbeTranslationLatency(Assembly asm, string root, PerfReport report)
    {
        Type configStoreType = asm.GetType("LTools.Features.ConfigStore")!;
        PropertyInfo configPathProp = configStoreType.GetProperty("ConfigPath")!;
        MethodInfo configPathSet = configPathProp.GetSetMethod(true)!;
        string oldConfigPath = (string)configPathProp.GetValue(null)!;
        string configRoot = Path.Combine(root, "translate-config");
        if (Directory.Exists(configRoot)) Directory.Delete(configRoot, true);
        Directory.CreateDirectory(Path.Combine(configRoot, "configs"));
        configPathSet.Invoke(null, new object[] { Path.Combine(configRoot, "LTools.json") });

        Window? window = null;
        try
        {
            const int imageW = 360, imageH = 120;
            var rects = new List<(double, double, double, double)> { (16, 20, 320, 44) };
            BitmapSource image = BuildProbeImage(imageW, imageH, rects, dark: false);
            object[] lines = BuildProbeLines(asm, imageW, imageH, 1, false, false, out string[] texts);
            window = CreateProbeResultWindow(asm, image, texts, lines, imageW, imageH);
            Pump(window);
            var canvas = Field(window, "OcrCanvas");
            var translateBtn = (Button)Field(window, "TranslateBtn");
            Type windowType = window.GetType();

            using var gate = new ManualResetEventSlim(false);
            long requestTicks = 0;
            long deltaTicks = 0;
            var server = new FakeStreamingServer(async (body, index, stream, token) =>
            {
                await FakeStreamingServer.WriteSseHeadAsync(stream, token);
                Interlocked.CompareExchange(ref deltaTicks, Stopwatch.GetTimestamp(), 0);
                await FakeStreamingServer.WriteSseContentAsync(stream, "Apple", token);
                await Task.Run(() => gate.Wait(3000), token);
                await FakeStreamingServer.WriteSseContentAsync(stream, " 12", token);
                await FakeStreamingServer.WriteSseDoneAsync(stream, token);
            }, onAccepted: () => Interlocked.CompareExchange(ref requestTicks, Stopwatch.GetTimestamp(), 0));
            try
            {
                var translationConfigType = asm.GetType("LTools.Features.CapturePro.TranslationConfig")!;
                var translationStoreType = asm.GetType("LTools.Features.CapturePro.TranslationStore")!;
                MethodInfo normalize = translationConfigType.GetMethod("Normalize", ProbeStatic)!;
                MethodInfo save = translationStoreType.GetMethod("Save", ProbeStatic)!;
                save.Invoke(null, new[]
                {
                    normalize.Invoke(null, new object[] { server.Url, "ltools-test", "", "zh-CN", "auto", 10000, 4, "openai" })!,
                    false, false, "original", "", 60,
                });

                long clickTicks = Stopwatch.GetTimestamp();
                translateBtn.RaiseEvent(new RoutedEventArgs(
                    System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

                // 在 UI 线程用 Background 帧连续泵，尽量精确抓首次发布时刻
                long publishTicks = 0;
                string firstDelta = "";
                var wait = Stopwatch.StartNew();
                while (wait.ElapsedMilliseconds < 2500)
                {
                    var frame = new DispatcherFrame();
                    window.Dispatcher.BeginInvoke(DispatcherPriority.Background,
                        new Action(() => frame.Continue = false));
                    Dispatcher.PushFrame(frame);
                    int publishes = (int)windowType.GetProperty("TranslationPublishCount", ProbeInst)!
                        .GetValue(window)!;
                    var translated = windowType.GetProperty("TranslatedLines", ProbeInst)!
                        .GetValue(window) as IReadOnlyList<string>;
                    bool hasDelta = translated != null && translated.Count > 0 &&
                                    translated.Any(line => line.Contains("Apple", StringComparison.Ordinal));
                    if (publishes > 0 && hasDelta)
                    {
                        publishTicks = Stopwatch.GetTimestamp();
                        firstDelta = string.Join("|", translated!);
                        break;
                    }

                    Thread.Sleep(0);
                }

                gate.Set();
                var done = Stopwatch.StartNew();
                while (done.ElapsedMilliseconds < 3000)
                {
                    PumpFor(window, 10);
                    if (!(bool)windowType.GetProperty("Translating", ProbeInst)!.GetValue(window)!) break;
                }

                double clickToRequest = requestTicks == 0
                    ? -1
                    : Stopwatch.GetElapsedTime(clickTicks, requestTicks).TotalMilliseconds;
                double deltaToCanvas = deltaTicks == 0 || publishTicks == 0
                    ? -1
                    : Stopwatch.GetElapsedTime(deltaTicks, publishTicks).TotalMilliseconds;
                var probe = new TranslationLatencyProbe
                {
                    ClickToFirstRequestMs = Math.Round(clickToRequest, 2),
                    FirstDeltaToCanvasMs = Math.Round(deltaToCanvas, 2),
                    Requests = server.Requests,
                    FirstDeltaPublished = publishTicks != 0,
                    FirstDeltaText = firstDelta,
                };
                report.Translation = probe;
                Console.WriteLine($"翻译时限：点击→首次请求 {probe.ClickToFirstRequestMs:0.00}ms，" +
                    $"首个 delta→画布更新 {probe.FirstDeltaToCanvasMs:0.00}ms（{probe.FirstDeltaText}，" +
                    $"请求 {probe.Requests}）");
                Check(probe.Requests >= 1, "翻译时限：本地假端点收到请求");
                Check(probe.FirstDeltaPublished, "翻译时限：首个 delta 已发布到画布（" + probe.FirstDeltaText + "）");
                Check(probe.ClickToFirstRequestMs >= 0 && probe.ClickToFirstRequestMs <= 100.0,
                    $"翻译时限：点击到首次请求发出 ≤100ms（实测 {probe.ClickToFirstRequestMs:0.00}ms）");
                Check(probe.FirstDeltaToCanvasMs >= 0 && probe.FirstDeltaToCanvasMs <= 50.0,
                    $"翻译时限：首个 delta 到画布更新 ≤50ms（实测 {probe.FirstDeltaToCanvasMs:0.00}ms）");
            }
            finally
            {
                server.Dispose();
            }
        }
        finally
        {
            window?.Close();
            PumpFor(40);
            configPathSet.Invoke(null, new object[] { oldConfigPath });
        }
    }

    private static Window CreateProbeResultWindow(Assembly asm, BitmapSource image, string[] lineTexts,
        IReadOnlyList<object> lines, int width, int height)
    {
        Type wordType = asm.GetType("LTools.Features.OcrWordBox")!;
        Type lineType = asm.GetType("LTools.Features.OcrLineBox")!;
        Type quadType = asm.GetType("LTools.Features.TextQuad")!;
        Type tableType = asm.GetType("LTools.Features.CapturePro.OcrTable")!;
        Type resultType = asm.GetType("LTools.Features.CapturePro.RecognizeResult")!;
        Type windowType = asm.GetType("LTools.Views.CapturePro.CaptureResultWindow")!;
        MethodInfo fromRect = quadType.GetMethod("FromRect", ProbeStatic, null,
            new[] { typeof(double), typeof(double), typeof(double), typeof(double) }, null)!;
        void Set(object target, string name, object? value) =>
            target.GetType().GetProperty(name, ProbeInst)!.SetValue(target, value);

        // 用产品 OcrTextLine 的 quad 生成对应的 OcrLineBox（一行一个 word）
        Type textLineType = asm.GetType("LTools.Features.CapturePro.OcrTextLine")!;
        Type dirType = asm.GetType("LTools.Features.OcrTextDirection")!;
        var boxLines = Array.CreateInstance(lineType, lines.Count);
        for (int i = 0; i < lines.Count; i++)
        {
            object sourceLine = lines[i];
            object quad = textLineType.GetProperty("Quad", ProbeInst)!.GetValue(sourceLine)!;
            Rect bounds = (Rect)quad.GetType().GetProperty("Bounds", ProbeInst)!.GetValue(quad)!;
            var word = Activator.CreateInstance(wordType)!;
            Set(word, "Text", lineTexts[i]);
            Set(word, "Quad", fromRect.Invoke(null,
                new object[] { bounds.X, bounds.Y, bounds.Width, bounds.Height })!);
            var words = Array.CreateInstance(wordType, 1);
            words.SetValue(word, 0);
            var box = Activator.CreateInstance(lineType)!;
            Set(box, "Text", lineTexts[i]);
            Set(box, "Quad", fromRect.Invoke(null,
                new object[] { bounds.X, bounds.Y, bounds.Width, bounds.Height })!);
            Set(box, "Words", words);
            boxLines.SetValue(box, i);
        }

        object table = tableType.GetMethod("Build", ProbeStatic)!.Invoke(null, new object[] { boxLines })!;
        object result = Activator.CreateInstance(resultType)!;
        Set(result, "Text", string.Join("\r\n", lineTexts));
        Set(result, "Lines", boxLines);
        Set(result, "Table", table);
        Set(result, "QrText", "");
        Set(result, "QrType", "");
        Set(result, "Engine", "p7-probe");
        Set(result, "ElapsedMs", 1L);
        Set(result, "Error", "");
        var window = (Window)Activator.CreateInstance(windowType, ProbeInst, null,
            new object[] { result, image }, null)!;
        window.Show();
        Pump(window);
        return window;
    }

    // ============ 4) 缓存上限 / 50 图切换 ============

    private static void ProbeCaches(Assembly asm, string root, PerfReport report)
    {
        Type paintType = asm.GetType("LTools.Views.CapturePro.OcrTextPaint")!;
        Type canvasType = asm.GetType("LTools.Views.CapturePro.CaptureOcrCanvas")!;
        Type modelType = asm.GetType("LTools.Features.CapturePro.OcrTextEditModel")!;
        Type lineType = asm.GetType("LTools.Features.CapturePro.OcrTextLine")!;
        Type quadType = asm.GetType("LTools.Features.TextQuad")!;
        Type rgbType = asm.GetType("LTools.Features.CapturePro.Rgb")!;
        Type dirType = asm.GetType("LTools.Features.OcrTextDirection")!;
        MethodInfo fromRect = quadType.GetMethod("FromRect", ProbeStatic, null,
            new[] { typeof(double), typeof(double), typeof(double), typeof(double) }, null)!;
        MethodInfo clearCaches = paintType.GetMethod("ClearCaches", ProbeStatic)!;
        MethodInfo plan = paintType.GetMethods(ProbeStatic).Single(m =>
            m.Name == "Plan" && m.GetParameters().Length == 7);
        MethodInfo paint = paintType.GetMethod("Paint", ProbeStatic)!;
        clearCaches.Invoke(null, null);

        int glyphCap = (int)paintType.GetField("GlyphCacheCapacity", ProbeStatic)!.GetValue(null)!;
        int projectedCap = (int)paintType.GetField("ProjectedCacheCapacity", ProbeStatic)!.GetValue(null)!;
        int brushCap = (int)paintType.GetField("BrushCacheCapacity", ProbeStatic)!.GetValue(null)!;
        int measurerCap = (int)paintType.GetField("MeasurerCacheCapacity", ProbeStatic)!.GetValue(null)!;

        var canvas = (FrameworkElement)Activator.CreateInstance(canvasType, true)!;
        int images = 100; // 先 50 再 50，核对计数不随切换次数增长
        int[] countsAt50 = new int[4];
        const int linesPerImage = 8;
        for (int imageIndex = 0; imageIndex < images; imageIndex++)
        {
            const int w = 320, h = 200;
            var imageLines = new object[linesPerImage];
            var imageTexts = new string[linesPerImage];
            var rects = new List<(double, double, double, double)>();
            for (int lineIndex = 0; lineIndex < linesPerImage; lineIndex++)
            {
                string content = $"第 {imageIndex} 张图第 {lineIndex} 行 long paragraph sample {imageIndex}-{lineIndex}";
                imageTexts[lineIndex] = content;
                double y = 8 + lineIndex * 23;
                rects.Add((8, y, 300, 20));
                object line = Activator.CreateInstance(lineType)!;
                lineType.GetProperty("Index", ProbeInst)!.SetValue(line, lineIndex);
                lineType.GetProperty("Text", ProbeInst)!.SetValue(line, content);
                lineType.GetProperty("Quad", ProbeInst)!.SetValue(line,
                    fromRect.Invoke(null, new object[] { 8d, y, 300d, 20d })!);
                lineType.GetProperty("Direction", ProbeInst)!.SetValue(line,
                    Enum.Parse(dirType, "Horizontal"));
                lineType.GetProperty("TextColor", ProbeInst)!.SetValue(line,
                    Activator.CreateInstance(rgbType, new object[]
                    {
                        (byte)(30 + (imageIndex * 7 + lineIndex * 23) % 200),
                        (byte)(40 + (imageIndex * 5 + lineIndex * 31) % 180),
                        (byte)(50 + (imageIndex * 11 + lineIndex * 17) % 170),
                    })!);
                lineType.GetProperty("BackgroundColor", ProbeInst)!.SetValue(line,
                    Activator.CreateInstance(rgbType, new object[]
                    {
                        (byte)(200 + (imageIndex * 3 + lineIndex * 13) % 50),
                        (byte)(190 + (imageIndex * 5 + lineIndex * 19) % 60),
                        (byte)(180 + (imageIndex * 7 + lineIndex * 29) % 70),
                    })!);
                lineType.GetProperty("HasTextColor", ProbeInst)!.SetValue(line, true);
                imageLines[lineIndex] = line;
            }

            BitmapSource image = BuildProbeImage(w, h, rects, dark: imageIndex % 2 == 1);
            AttachProbeCanvas(asm, canvas, image, imageTexts, imageLines, w, h, imageBase: true, fill: true,
                fillStyle: "background_fill", zoom: 1.0);
            // 画一遍，填满字形 / 投影 / 画刷缓存
            var visual = new DrawingVisual();
            using (DrawingContext dc = visual.RenderOpen())
            {
                for (int lineIndex = 0; lineIndex < linesPerImage; lineIndex++)
                {
                    object layoutPlan = plan.Invoke(null, new object?[]
                    {
                        imageTexts[lineIndex], imageLines[lineIndex], false, (double)w, (double)h, null, null,
                    })!;
                    paint.Invoke(null, new object?[] { dc, layoutPlan });
                    paint.Invoke(null, new object?[] { dc, layoutPlan });
                }
            }

            // 换图：清画布缓存（真实换图 / 关窗走 ReleaseCaches）
            canvasType.GetMethod("ReleaseCaches", ProbeInst)!.Invoke(canvas, null);
            if (imageIndex == 49)
            {
                countsAt50[0] = (int)paintType.GetProperty("GlyphCacheCount", ProbeStatic)!.GetValue(null)!;
                countsAt50[1] = (int)paintType.GetProperty("ProjectedCacheCount", ProbeStatic)!.GetValue(null)!;
                countsAt50[2] = (int)paintType.GetProperty("BrushCacheCount", ProbeStatic)!.GetValue(null)!;
                countsAt50[3] = (int)paintType.GetProperty("MeasurerCacheCount", ProbeStatic)!.GetValue(null)!;
            }
        }

        var cacheProbe = new CacheProbe
        {
            ImagesSwitched = images,
            GlyphCount = (int)paintType.GetProperty("GlyphCacheCount", ProbeStatic)!.GetValue(null)!,
            ProjectedCount = (int)paintType.GetProperty("ProjectedCacheCount", ProbeStatic)!.GetValue(null)!,
            BrushCount = (int)paintType.GetProperty("BrushCacheCount", ProbeStatic)!.GetValue(null)!,
            MeasurerCount = (int)paintType.GetProperty("MeasurerCacheCount", ProbeStatic)!.GetValue(null)!,
            GlyphCapacity = glyphCap,
            ProjectedCapacity = projectedCap,
            BrushCapacity = brushCap,
            MeasurerCapacity = measurerCap,
            TranslationCacheCapacity = 512,
            LayoutCacheCapacity = (int)CanvasProp(canvas, "LayoutCacheCapacity")!,
            LayoutCacheCount = (int)CanvasProp(canvas, "LayoutCacheCount")!,
            BackfillCacheCount = (int)CanvasProp(canvas, "BackfillCacheCount")!,
            CanvasEntriesAfterRelease = (int)CanvasProp(canvas, "CacheEntryCount")!,
        };
        Type translationCacheType = asm.GetType("LTools.Features.CapturePro.TranslationCache")!;
        cacheProbe.TranslationCacheCount = (int)translationCacheType
            .GetProperty("Shared", ProbeStatic)!.GetValue(null)!
            .GetType().GetProperty("Count", ProbeInst)!.GetValue(translationCacheType
                .GetProperty("Shared", ProbeStatic)!.GetValue(null)!)!;
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        cacheProbe.ManagedBytesAfter = GC.GetTotalMemory(false);
        report.Cache = cacheProbe;
        Console.WriteLine($"缓存探针：切 {images} 张图后 字形 {cacheProbe.GlyphCount}/{glyphCap}、" +
            $"投影 {cacheProbe.ProjectedCount}/{projectedCap}、画刷 {cacheProbe.BrushCount}/{brushCap}、" +
            $"度量 {cacheProbe.MeasurerCount}/{measurerCap}；50 张时 {string.Join("/", countsAt50)}；" +
            $"画布排版 {cacheProbe.LayoutCacheCount}/{cacheProbe.LayoutCacheCapacity}、" +
            $"回填 {cacheProbe.BackfillCacheCount}、释放后 {cacheProbe.CanvasEntriesAfterRelease}；" +
            $"翻译缓存 {cacheProbe.TranslationCacheCount}/512");
        Check(cacheProbe.GlyphCount <= glyphCap && cacheProbe.ProjectedCount <= projectedCap &&
              cacheProbe.BrushCount <= brushCap && cacheProbe.MeasurerCount <= measurerCap,
            "缓存探针：字形 / 投影 / 画刷 / 度量计数都不超过容量上限");
        Check(countsAt50[0] == cacheProbe.GlyphCount && countsAt50[1] == cacheProbe.ProjectedCount &&
              countsAt50[2] == cacheProbe.BrushCount && countsAt50[3] == cacheProbe.MeasurerCount,
            "缓存探针：切到 50 张与 100 张时缓存计数相同（不随图片数增长）");
        Check(cacheProbe.LayoutCacheCount <= cacheProbe.LayoutCacheCapacity &&
              cacheProbe.BackfillCacheCount <= 1 && cacheProbe.CanvasEntriesAfterRelease == 0,
            "缓存探针：画布排版 / 回填缓存不超上限，释放后归零");
        Check(cacheProbe.TranslationCacheCount <= cacheProbe.TranslationCacheCapacity,
            "缓存探针：翻译缓存不超过 512 条");
        clearCaches.Invoke(null, null);
        canvasType.GetMethod("ReleaseCaches", ProbeInst)!.Invoke(canvas, null);
    }

    // ============ DPI / zoom 矩阵 ============

    private static void ProbeMatrix(Assembly asm, string matrixDir, MatrixReport report)
    {
        const int width = 640, height = 360, lineCount = 10;
        var rects = ProbeLineRects(width, height, lineCount);
        BitmapSource image = BuildProbeImage(width, height, rects, dark: false);
        object[] lines = BuildProbeLines(asm, width, height, lineCount, false, true, out string[] sourceTexts);
        string[] translations = new string[lineCount];
        for (int i = 0; i < lineCount; i++)
            translations[i] = sourceTexts[i] + " 译文追加长句用于折行验证，缩放与 DPI 变化不应改变断行。";
        object[] translationLayer = BuildProbeLines(asm, width, height, lineCount, false, true,
            out _);

        var (window, _, canvas, _) = CreateProbeCanvasWindow(width, height);
        try
        {
            double[] dpis = { 1.0, 1.25, 1.5, 2.0 };
            double[] zooms = { 0.5, 1.0, 1.25, 2.0 };
            string baseSignature = "";
            var baseFonts = new List<double>();
            bool first = true;

            foreach (double dpi in dpis)
            {
                VisualTreeHelper.SetRootDpi(window, new DpiScale(dpi, dpi));
                window.UpdateLayout();
                Pump(window);
                double actualDpi = VisualTreeHelper.GetDpi(window).DpiScaleX;
                foreach (double zoom in zooms)
                {
                    AttachProbeCanvas(asm, canvas, image, sourceTexts, lines, width, height,
                        imageBase: true, fill: true, fillStyle: "background_fill", zoom: zoom,
                        translation: translations, translationLayer: translationLayer);
                    window.UpdateLayout();
                    WaitCanvasReady(canvas, window, 4000);
                    window.UpdateLayout();
                    PumpFor(window, 20);

                    var planMethod = canvas.GetType().GetMethod("LayoutPlanAt", ProbeInst)!;
                    var signatures = new List<string>();
                    var fonts = new List<double>();
                    int overflow = 0;
                    for (int i = 0; i < lineCount; i++)
                    {
                        object? plan = planMethod.Invoke(canvas, new object[] { i });
                        if (plan == null)
                        {
                            signatures.Add("<null>");
                            continue;
                        }
                        Type planType = plan.GetType();
                        var planLines = ((System.Collections.IEnumerable)planType
                            .GetProperty("Lines", ProbeInst)!.GetValue(plan)!)
                            .Cast<object>()
                            .Select(l => (string)l.GetType().GetProperty("Text", ProbeInst)!.GetValue(l)!)
                            .ToList();
                        double fontSize = (double)planType.GetProperty("FontSize", ProbeInst)!
                            .GetValue(plan)!;
                        if ((bool)planType.GetProperty("Overflowed", ProbeInst)!.GetValue(plan)!)
                            overflow++;
                        fonts.Add(fontSize);
                        signatures.Add(string.Join("\u241F", planLines));
                    }

                    string signature = string.Join("\u241E", signatures);
                    if (first)
                    {
                        first = false;
                        baseSignature = signature;
                        baseFonts = fonts.ToList();
                    }

                    double maxFontError = 0;
                    if (fonts.Count == baseFonts.Count)
                    {
                        for (int i = 0; i < fonts.Count; i++)
                        {
                            if (baseFonts[i] <= 0) continue;
                            double error = Math.Abs(fonts[i] / baseFonts[i] - 1.0) * 100.0;
                            if (error > maxFontError) maxFontError = error;
                        }
                    }

                    BitmapSource shot = RenderProbeWindow(window, actualDpi);
                    string fileName = $"dpi{(int)Math.Round(dpi * 100)}_zoom{zoom.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)}.png";
                    string filePath = Path.Combine(matrixDir, fileName);
                    Save(shot, filePath);

                    var combo = new MatrixCombo
                    {
                        Dpi = dpi,
                        ActualDpi = Math.Round(actualDpi, 4),
                        Zoom = zoom,
                        Lines = lineCount,
                        BreakSignature = signature.GetHashCode().ToString("X8"),
                        MinFontSize = fonts.Count == 0 ? 0 : Math.Round(fonts.Min(), 3),
                        MaxFontSize = fonts.Count == 0 ? 0 : Math.Round(fonts.Max(), 3),
                        OverflowLines = overflow,
                        BreaksMatchBaseline = signature == baseSignature,
                        FontRatioErrorPercent = Math.Round(maxFontError, 4),
                        Screenshot = "matrix/" + fileName,
                    };
                    report.Combos.Add(combo);
                }
            }

            report.LineBreaksIdentical = report.Combos.All(c => c.BreaksMatchBaseline);
            report.MaxFontRatioErrorPercent = report.Combos.Count == 0
                ? 0
                : report.Combos.Max(c => c.FontRatioErrorPercent);
            Console.WriteLine($"DPI / zoom 矩阵：{report.Combos.Count} 组，断行一致 " +
                $"{report.LineBreaksIdentical}，字号比例最大误差 {report.MaxFontRatioErrorPercent:0.0000}%");
            Check(report.LineBreaksIdentical, "DPI / zoom 矩阵：所有组合断行 100% 一致");
            Check(report.MaxFontRatioErrorPercent <= 0.1,
                $"DPI / zoom 矩阵：字号比例误差 ≤0.1%（实测 {report.MaxFontRatioErrorPercent:0.0000}%）");
            Check(report.Combos.All(c => Math.Abs(c.ActualDpi - c.Dpi) < 0.01),
                "DPI / zoom 矩阵：进程内 DPI 模拟生效（GetDpi 与设定一致）");

            // 重新栅格（非位图拉伸）：同 DPI=1 下 zoom 1 与 zoom 2 对比
            VisualTreeHelper.SetRootDpi(window, new DpiScale(1, 1));
            window.UpdateLayout();
            AttachProbeCanvas(asm, canvas, image, sourceTexts, lines, width, height,
                imageBase: true, fill: true, fillStyle: "background_fill", zoom: 1.0,
                translation: translations, translationLayer: translationLayer);
            window.UpdateLayout();
            WaitCanvasReady(canvas, window, 4000);
            PumpFor(window, 20);
            BitmapSource zoom1 = RenderProbeWindow(window, 1.0);
            string zoom1Path = Path.Combine(matrixDir, "raster-zoom1.png");
            Save(zoom1, zoom1Path);

            AttachProbeCanvas(asm, canvas, image, sourceTexts, lines, width, height,
                imageBase: true, fill: true, fillStyle: "background_fill", zoom: 2.0,
                translation: translations, translationLayer: translationLayer);
            window.UpdateLayout();
            WaitCanvasReady(canvas, window, 4000);
            PumpFor(window, 20);
            BitmapSource zoom2 = RenderProbeWindow(window, 1.0);
            string zoom2Path = Path.Combine(matrixDir, "raster-zoom2.png");
            Save(zoom2, zoom2Path);

            var raster = ProbeRaster(zoom1, zoom2);
            raster.Zoom1File = "matrix/raster-zoom1.png";
            raster.Zoom2File = "matrix/raster-zoom2.png";
            report.Raster = raster;
            Console.WriteLine($"重新栅格：直接 zoom2 vs 双线性放大 zoom1 平均差 " +
                $"{raster.Zoom1VsZoom2MeanAbsDiff:0.00}，边缘能量 direct {raster.DirectEdgeEnergy:0.0} / " +
                $"upscaled {raster.UpscaledEdgeEnergy:0.0}");
            Check(raster.DirectNotBitmapStretch,
                $"DPI / zoom 矩阵：缩放后重新栅格而非位图拉伸（平均差 {raster.Zoom1VsZoom2MeanAbsDiff:0.00}，" +
                $"边缘能量 {raster.DirectEdgeEnergy:0.0} vs {raster.UpscaledEdgeEnergy:0.0}）");
        }
        finally
        {
            window.Close();
            PumpFor(30);
        }
    }

    private static RasterProbe ProbeRaster(BitmapSource zoom1, BitmapSource zoom2)
    {
        int w1 = zoom1.PixelWidth, h1 = zoom1.PixelHeight;
        int w2 = zoom2.PixelWidth, h2 = zoom2.PixelHeight;
        byte[] p1 = ProbePixels(zoom1);
        byte[] p2 = ProbePixels(zoom2);
        int cw = Math.Min(w2, w1 / 2);
        int ch = Math.Min(h2, h1 / 2);
        // 把 zoom1 左上角 (cw × ch) 双线性放大 2× 到 (2cw × 2ch)，与直接 zoom2 左上角对比
        double diffSum = 0;
        double directEdge = 0;
        double upEdge = 0;
        int samples = 0;
        byte[] up = new byte[cw * 2 * ch * 2 * 4];
        for (int y = 0; y < ch * 2; y++)
        {
            double sy = (y + 0.5) / 2.0 - 0.5;
            int y0 = Math.Clamp((int)Math.Floor(sy), 0, ch - 1);
            int y1 = Math.Clamp(y0 + 1, 0, ch - 1);
            double fy = Math.Clamp(sy - y0, 0, 1);
            for (int x = 0; x < cw * 2; x++)
            {
                double sx = (x + 0.5) / 2.0 - 0.5;
                int x0 = Math.Clamp((int)Math.Floor(sx), 0, cw - 1);
                int x1 = Math.Clamp(x0 + 1, 0, cw - 1);
                double fx = Math.Clamp(sx - x0, 0, 1);
                for (int c = 0; c < 3; c++)
                {
                    double v00 = p1[(y0 * w1 + x0) * 4 + c];
                    double v10 = p1[(y0 * w1 + x1) * 4 + c];
                    double v01 = p1[(y1 * w1 + x0) * 4 + c];
                    double v11 = p1[(y1 * w1 + x1) * 4 + c];
                    byte value = (byte)Math.Round((v00 * (1 - fx) + v10 * fx) * (1 - fy) +
                                                  (v01 * (1 - fx) + v11 * fx) * fy);
                    up[(y * cw * 2 + x) * 4 + c] = value;
                }

                up[(y * cw * 2 + x) * 4 + 3] = 255;
            }
        }

        int uw = cw * 2;
        for (int y = 0; y < ch * 2; y++)
        {
            for (int x = 0; x < cw * 2; x++)
            {
                int i2 = (y * w2 + x) * 4;
                int iu = (y * uw + x) * 4;
                for (int c = 0; c < 3; c++)
                    diffSum += Math.Abs(p2[i2 + c] - up[iu + c]);
                samples += 3;
                if (x + 1 < cw * 2)
                {
                    double l2 = 0.299 * p2[i2 + 2] + 0.587 * p2[i2 + 1] + 0.114 * p2[i2];
                    double l2r = 0.299 * p2[i2 + 6] + 0.587 * p2[i2 + 5] + 0.114 * p2[i2 + 4];
                    double lu = 0.299 * up[iu + 2] + 0.587 * up[iu + 1] + 0.114 * up[iu];
                    double lur = 0.299 * up[iu + 6] + 0.587 * up[iu + 5] + 0.114 * up[iu + 4];
                    directEdge += Math.Abs(l2 - l2r);
                    upEdge += Math.Abs(lu - lur);
                }
            }
        }

        double meanDiff = samples == 0 ? 0 : diffSum / samples;
        return new RasterProbe
        {
            Zoom1VsZoom2MeanAbsDiff = Math.Round(meanDiff, 3),
            DirectEdgeEnergy = Math.Round(directEdge, 1),
            UpscaledEdgeEnergy = Math.Round(upEdge, 1),
            DirectNotBitmapStretch = meanDiff > 0.05 && directEdge >= upEdge * 0.98,
        };
    }

    private static void ProbeDarkTheme(Assembly asm, string matrixDir, MatrixReport report)
    {
        const int width = 640, height = 360, lineCount = 10;
        var rects = ProbeLineRects(width, height, lineCount);
        BitmapSource image = BuildProbeImage(width, height, rects, dark: true);
        object[] lines = BuildProbeLines(asm, width, height, lineCount, true, false, out string[] texts);

        var app = Application.Current;
        object? oldBrush = app?.TryFindResource("SurfaceBrush");
        var darkBrush = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x1E));
        darkBrush.Freeze();
        if (app != null) app.Resources["SurfaceBrush"] = darkBrush;
        var (window, _, canvas, _) = CreateProbeCanvasWindow(width, height);
        try
        {
            AttachProbeCanvas(asm, canvas, image, texts, lines, width, height,
                imageBase: true, fill: true, fillStyle: "background_fill", zoom: 1.0);
            window.UpdateLayout();
            WaitCanvasReady(canvas, window, 4000);
            PumpFor(window, 20);
            BitmapSource shot = RenderProbeWindow(window, 1.0);
            string shotPath = Path.Combine(matrixDir, "dark.png");
            Save(shot, shotPath);
            byte[] pixels = ProbePixels(shot);
            int w = shot.PixelWidth;
            // 取第一行区域的主色（避开抗锯齿字边）作为回填底色，并统计亮字像素。
            var rect = ProbeLineRects(width, height, lineCount)[0];
            var histogram = new Dictionary<int, int>();
            int light = 0;
            Color textPixel = Color.FromRgb(0x1C, 0x1C, 0x20);
            for (int y = (int)rect.Y; y < Math.Min(height, (int)(rect.Y + rect.H)); y++)
            {
                for (int x = (int)rect.X; x < Math.Min(width, (int)(rect.X + rect.W)); x++)
                {
                    int i = (y * w + x) * 4;
                    int b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
                    int luma = (r * 299 + g * 587 + b * 114) / 1000;
                    if (luma > 140)
                    {
                        light++;
                        if (light == 1) textPixel = Color.FromRgb((byte)r, (byte)g, (byte)b);
                    }
                    else
                    {
                        int key = (r << 16) | (g << 8) | b;
                        histogram[key] = histogram.TryGetValue(key, out int count) ? count + 1 : 1;
                    }
                }
            }

            int dominantKey = histogram.Count == 0
                ? 0x1C1C20
                : histogram.OrderByDescending(pair => pair.Value).First().Key;
            Color bgPixel = Color.FromRgb((byte)(dominantKey >> 16), (byte)(dominantKey >> 8),
                (byte)dominantKey);

            Type rendererType = asm.GetType("LTools.Features.CapturePro.OcrBackfillRenderer")!;
            Color container = (Color)rendererType.GetMethod("ContainerColor", ProbeStatic)!
                .Invoke(null, null)!;
            var probe = new DarkProbe
            {
                ContainerColor = $"#{container.R:X2}{container.G:X2}{container.B:X2}",
                RegionBackgroundPixel = $"#{bgPixel.R:X2}{bgPixel.G:X2}{bgPixel.B:X2}",
                TextPixel = $"#{textPixel.R:X2}{textPixel.G:X2}{textPixel.B:X2}",
                LightTextPixels = light,
                Screenshot = "matrix/dark.png",
                Ok = container == Color.FromRgb(0x1E, 0x1E, 0x1E) &&
                     Math.Abs(bgPixel.R - 28) <= 6 && Math.Abs(bgPixel.G - 28) <= 6 &&
                     Math.Abs(bgPixel.B - 32) <= 6 && light > 50,
            };
            report.Dark = probe;
            Console.WriteLine($"暗色主题：容器 {probe.ContainerColor}，行底色像素 {probe.RegionBackgroundPixel}，" +
                $"亮字像素 {probe.LightTextPixels}（示例 {probe.TextPixel}）");
            Check(probe.Ok, "暗色主题：容器色 / 回填底色 / 亮字对比正常");
        }
        finally
        {
            window.Close();
            PumpFor(30);
            if (app != null)
            {
                if (oldBrush != null) app.Resources["SurfaceBrush"] = oldBrush;
                else app.Resources.Remove("SurfaceBrush");
            }
        }
    }

    private static void ProbeExports(Assembly asm, string matrixDir, MatrixReport report)
    {
        Type rendererType = asm.GetType("LTools.Views.CapturePro.OcrImageRenderer")!;
        MethodInfo render = rendererType.GetMethods(ProbeStatic).Single(m =>
            m.Name == "Render" && m.GetParameters().Length == 9);

        // 长文导出（1600×900，40 行，译文 2× 长度）
        {
            const int w = 1600, h = 900, count = 40;
            var rects = ProbeLineRects(w, h, count);
            BitmapSource image = BuildProbeImage(w, h, rects, dark: false);
            object[] lines = BuildProbeLines(asm, w, h, count, false, true, out string[] texts);
            string[] translations = texts.Select(t => t + " 译文长句：" + t + " 导出不裁剪。").ToArray();
            var sw = Stopwatch.StartNew();
            BitmapSource? rendered = (BitmapSource?)render.Invoke(null, new object?[]
            {
                image, ToTypedArray(asm.GetType("LTools.Features.CapturePro.OcrTextLine")!, lines),
                translations, true, true, null, false, 1.5, true,
            });
            sw.Stop();
            string previewPath = Path.Combine(matrixDir, "long-export.png");
            if (rendered != null) Save(rendered, previewPath);
            var probe = new ExportProbe
            {
                Width = rendered?.PixelWidth ?? 0,
                Height = rendered?.PixelHeight ?? 0,
                ElapsedMs = Math.Round(sw.Elapsed.TotalMilliseconds, 1),
                Ok = rendered != null && rendered.PixelWidth == w && rendered.PixelHeight == h,
                Preview = "matrix/long-export.png",
            };
            report.LongExport = probe;
            Console.WriteLine($"长文导出：{probe.Width}×{probe.Height}，{probe.ElapsedMs:0.0}ms");
            Check(probe.Ok, $"长文导出：尺寸 {w}×{h} 正常（{probe.Width}×{probe.Height}）");
        }

        // 4K 导出（3840×2160，24 行，译文 2× 长度）
        {
            const int w = Probe4KWidth, h = Probe4KHeight, count = Probe4KLineCount;
            var rects = ProbeLineRects(w, h, count);
            BitmapSource image = BuildProbeImage(w, h, rects, dark: false);
            object[] lines = BuildProbeLines(asm, w, h, count, false, true, out string[] texts);
            string[] translations = texts.Select(t => t + " 译文长句：" + t).ToArray();
            var sw = Stopwatch.StartNew();
            BitmapSource? rendered = (BitmapSource?)render.Invoke(null, new object?[]
            {
                image, ToTypedArray(asm.GetType("LTools.Features.CapturePro.OcrTextLine")!, lines),
                translations, true, true, null, false, 1.5, true,
            });
            sw.Stop();
            string previewPath = Path.Combine(matrixDir, "4k-export-preview.png");
            if (rendered != null)
            {
                var scaled = new TransformedBitmap(rendered,
                    new ScaleTransform(w / 4.0 / rendered.PixelWidth, h / 4.0 / rendered.PixelHeight));
                scaled.Freeze();
                Save(scaled, previewPath);
            }

            var probe = new ExportProbe
            {
                Width = rendered?.PixelWidth ?? 0,
                Height = rendered?.PixelHeight ?? 0,
                ElapsedMs = Math.Round(sw.Elapsed.TotalMilliseconds, 1),
                Ok = rendered != null && rendered.PixelWidth == w && rendered.PixelHeight == h,
                Preview = "matrix/4k-export-preview.png",
            };
            report.Export4K = probe;
            Console.WriteLine($"4K 导出：{probe.Width}×{probe.Height}，{probe.ElapsedMs:0.0}ms");
            Check(probe.Ok, $"4K 导出：尺寸 {w}×{h} 正常（{probe.Width}×{probe.Height}）");
        }
    }

    // ============ 报告 ============

    private static string BuildPerfMarkdown(PerfReport r)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# P7 性能实测");
        sb.AppendLine();
        sb.AppendLine($"- 生成时间：{r.GeneratedAt}");
        sb.AppendLine($"- 参考机：{r.Machine.Cpu} · {r.Machine.LogicalProcessors} 逻辑核 · " +
                      $"{r.Machine.TotalMemoryMb} MB RAM · {r.Machine.Os} · {r.Machine.Runtime}");
        sb.AppendLine($"- 显示：{r.Machine.Display} · 主屏 {r.Machine.PrimaryScreenWidthPx:0}×{r.Machine.PrimaryScreenHeightPx:0} px · WPF 渲染层级 Tier {r.Machine.RenderTier}");
        sb.AppendLine();
        sb.AppendLine("## 4K 首次回填（3840×2160，24 行长行，后台线程）");
        sb.AppendLine();
        sb.AppendLine("| 样式 | 后台完成 ms | 首帧 ms | 就绪帧 ms | UI 最大阻塞 ms | UI p95 阻塞 ms | 心跳数 |");
        sb.AppendLine("| --- | ---: | ---: | ---: | ---: | ---: | ---: |");
        foreach (var s in r.Backfill.Styles)
            sb.AppendLine($"| {s.Style} | {s.BackfillWallMs:0.0} | {s.FirstFrameMs:0.0} | {s.ReadyFrameMs:0.0} | {s.UiMaxBlockMs:0.0} | {s.UiP95BlockMs:0.0} | {s.Heartbeats} |");
        sb.AppendLine();
        sb.AppendLine($"程序化 4K 源图构建耗时：{r.Backfill.ImageBuildMs:0.0} ms（不计入回填）。");
        sb.AppendLine();
        sb.AppendLine("## 缩放 / 平移帧耗时");
        sb.AppendLine();
        sb.AppendLine($"- 场景：{r.Frames.Scenario}");
        sb.AppendLine($"- 帧工作耗时（UI 线程：缩放/平移应用 + 布局 + OnRender 绘制指令记录）{r.Frames.WorkFrames} 帧：p50 {r.Frames.WorkP50Ms:0.000} ms，p95 {r.Frames.WorkP95Ms:0.000} ms，max {r.Frames.WorkMaxMs:0.000} ms（目标 ≤16.7 ms）");
        sb.AppendLine($"- 合成帧间隔 {r.Frames.CompositionFrames} 帧：p50 {r.Frames.CompositionP50Ms:0.00} ms，p95 {r.Frames.CompositionP95Ms:0.00} ms，max {r.Frames.CompositionMaxMs:0.00} ms（约 {r.Frames.RefreshHz:0.0} Hz；60Hz 刷新下限约 16.67 ms，含偶发掉帧）");
        sb.AppendLine($"- 同步 RenderTargetBitmap 软件回读（参考）{r.Frames.SyncFrames} 帧：p50 {r.Frames.SyncP50Ms:0.00} ms，p95 {r.Frames.SyncP95Ms:0.00} ms");
        foreach (FrameCadence cadence in r.Frames.Cadences)
            sb.AppendLine($"  - {cadence.Label}：帧工作 p95 {cadence.WorkP95Ms:0.000} ms；合成间隔 p50 {cadence.P50Ms:0.00} / p95 {cadence.P95Ms:0.00} ms（约 {cadence.RefreshHz:0.0} Hz）");
        sb.AppendLine();
        sb.AppendLine("## 翻译流式时限（本地假 SSE 端点）");
        sb.AppendLine();
        sb.AppendLine($"- 点击翻译 → 首次请求到达本地端点：{r.Translation.ClickToFirstRequestMs:0.00} ms（目标 ≤100 ms）");
        sb.AppendLine($"- 首个 delta 写入 → 画布更新：{r.Translation.FirstDeltaToCanvasMs:0.00} ms（目标 ≤50 ms）");
        sb.AppendLine($"- 首个增量发布：{r.Translation.FirstDeltaPublished}（{r.Translation.FirstDeltaText}），请求数 {r.Translation.Requests}");
        sb.AppendLine();
        sb.AppendLine("## 缓存上限与 50 图切换");
        sb.AppendLine();
        sb.AppendLine($"- 切换 {r.Cache.ImagesSwitched} 张图后：字形 {r.Cache.GlyphCount}/{r.Cache.GlyphCapacity}，投影 {r.Cache.ProjectedCount}/{r.Cache.ProjectedCapacity}，画刷 {r.Cache.BrushCount}/{r.Cache.BrushCapacity}，度量 {r.Cache.MeasurerCount}/{r.Cache.MeasurerCapacity}");
        sb.AppendLine($"- 翻译缓存 {r.Cache.TranslationCacheCount}/{r.Cache.TranslationCacheCapacity}；画布排版 {r.Cache.LayoutCacheCount}/{r.Cache.LayoutCacheCapacity}，回填 {r.Cache.BackfillCacheCount}，释放后画布条目 {r.Cache.CanvasEntriesAfterRelease}");
        sb.AppendLine($"- 托管堆：{r.Cache.ManagedBytesAfter / (1024 * 1024)} MB");
        return sb.ToString();
    }

    private static string BuildMatrixMarkdown(MatrixReport r)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# P7 DPI / zoom 矩阵");
        sb.AppendLine();
        sb.AppendLine($"- 生成时间：{r.GeneratedAt}");
        sb.AppendLine($"- 断行 100% 一致：{r.LineBreaksIdentical}；字号比例最大误差：{r.MaxFontRatioErrorPercent:0.0000}%");
        sb.AppendLine();
        sb.AppendLine("| DPI | 实际 DPI | zoom | 断行一致 | 字号范围 | 溢出行 | 字号误差 % | 截图 |");
        sb.AppendLine("| ---: | ---: | ---: | --- | --- | ---: | ---: | --- |");
        foreach (var c in r.Combos)
            sb.AppendLine($"| {c.Dpi * 100:0}% | {c.ActualDpi * 100:0}% | {c.Zoom:0.##} | {c.BreaksMatchBaseline} | {c.MinFontSize:0.00}–{c.MaxFontSize:0.00} | {c.OverflowLines} | {c.FontRatioErrorPercent:0.0000} | {c.Screenshot} |");
        sb.AppendLine();
        sb.AppendLine("## 重新栅格");
        sb.AppendLine($"- zoom2 vs 双线性放大 zoom1 平均差：{r.Raster.Zoom1VsZoom2MeanAbsDiff:0.00}；边缘能量 direct {r.Raster.DirectEdgeEnergy:0.0} / upscaled {r.Raster.UpscaledEdgeEnergy:0.0}；非位图拉伸：{r.Raster.DirectNotBitmapStretch}");
        sb.AppendLine();
        sb.AppendLine("## 暗色主题");
        sb.AppendLine($"- 容器 {r.Dark.ContainerColor}，回填区域底色 {r.Dark.RegionBackgroundPixel}，亮字像素 {r.Dark.LightTextPixels}（示例 {r.Dark.TextPixel}），通过：{r.Dark.Ok}");
        sb.AppendLine();
        sb.AppendLine("## 长文 / 4K 导出");
        sb.AppendLine($"- 长文导出：{r.LongExport.Width}×{r.LongExport.Height}，{r.LongExport.ElapsedMs:0.0} ms，通过：{r.LongExport.Ok}");
        sb.AppendLine($"- 4K 导出：{r.Export4K.Width}×{r.Export4K.Height}，{r.Export4K.ElapsedMs:0.0} ms，通过：{r.Export4K.Ok}");
        return sb.ToString();
    }
}
