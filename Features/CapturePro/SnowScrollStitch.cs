using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LTools.Core;
using LTools.Native;

namespace LTools.Features.CapturePro;

/// <summary>
/// Snow Shot 原生拼接引擎（<c>snow_stitch_images_c.dll</c>，GPL-3.0-or-later）的托管外壳。
/// </summary>
/// <remarks>
/// <para>
/// 抓帧循环抓到一帧就 <see cref="Append"/> 一次：像素直接 <c>CopyPixels</c> 进引擎的帧缓冲，
/// 由引擎做 ORB 互匹配、SSIM 候选打分、补丁细化、参考帧合成、分块画布与四方向扩展。
/// 单帧成本在 4 核笔记本上约 10–30 ms（Rust + SIMD），这是「快滚也不漏段」的关键。
/// </para>
/// <para>
/// **像素顺序**：抓帧给的是 BGRA，引擎按 RGBA 解释做灰度（R/B 权重对调，只影响特征强度、
/// 不影响位移）；它把输入字节原样存进画布，所以输出也按 BGRA 交给 WPF，颜色是对的。
/// 这样省掉每帧一次 R/B 交换（200 万像素 × 30 fps）。
/// </para>
/// </remarks>
internal sealed class SnowScrollStitch : IScrollStitch
{
    private const int MaxLines = 12000;                    // 和 C# 实现同一个长度上限
    private const long MaxBytes = 96L * 1024 * 1024;       // 同一个内存上限
    private const nuint PoolCapacity = 6;                  // 引擎会短暂持有输入帧，留几个槽位

    private static readonly object ProbeGate = new();
    private static bool _probed;
    private static bool _available;
    private static string _availability = "还没检查";

    private readonly StitchAxis _axis;
    private IntPtr _session;
    private IntPtr _pool;
    private uint _width;
    private uint _height;
    private int _outputWidth;
    private int _outputHeight;
    private bool _full;
    private bool _started;
    private bool _disposed;

    public SnowScrollStitch(StitchAxis axis)
    {
        _axis = axis;
    }

    /// <summary>原生 DLL 在不在、能不能加载（只检查一次，结果缓存）。</summary>
    public static bool Available
    {
        get
        {
            EnsureProbe();
            return _available;
        }
    }

    /// <summary>不能用的原因（能用的时是空串）；日志 / 状态行用。</summary>
    public static string Availability
    {
        get
        {
            EnsureProbe();
            return _availability;
        }
    }

    private static void EnsureProbe()
    {
        if (_probed) return;

        lock (ProbeGate)
        {
            if (_probed) return;
            _probed = true;
            try
            {
                // 加载成功就留着这个句柄：后面 P/Invoke 按名字解析的是同一份映射。
                NativeLibrary.Load(SnowStitch.Dll);
                _available = true;
                _availability = "原生 DLL 已加载";
            }
            catch (Exception ex)
            {
                _available = false;
                _availability = "原生 DLL 加载失败：" + ex.Message;
            }
        }
    }

    public int Extent => _axis == StitchAxis.Vertical ? _outputHeight : _outputWidth;

    public int OutputWidth => _outputWidth;

    public int OutputHeight => _outputHeight;

    public bool Full => _full;

    public void Start(BitmapSource frame)
    {
        ThrowIfDisposed();
        ReleaseNative();

        _width = (uint)frame.PixelWidth;
        _height = (uint)frame.PixelHeight;
        _outputWidth = 0;
        _outputHeight = 0;
        _full = false;

        if (SnowStitch.snow_stitch_config_default(out var config) == 0)
            throw new InvalidOperationException("原生拼接配置初始化失败：" + SnowStitch.LastError());

        config.Axis = _axis == StitchAxis.Vertical ? SnowStitch.Axis.Vertical : SnowStitch.Axis.Horizontal;

        // 长度上限 = 行数上限与内存上限取小；引擎自己也会在这里截住，
        // 免得拼到一半才发现内存不够（此时 _full 已经为 true，调用方会收尾）。
        int frameAlong = _axis == StitchAxis.Vertical ? frame.PixelHeight : frame.PixelWidth;
        int frameAcross = _axis == StitchAxis.Vertical ? frame.PixelWidth : frame.PixelHeight;
        long acrossBytes = Math.Max(1L, (long)frameAcross * 4);
        int byBytes = (int)Math.Min(MaxLines, MaxBytes / acrossBytes);
        config.MaxOutputHeight = (uint)Math.Max(frameAlong, byBytes);
        config.MaxOutputPixels = (ulong)((long)frameAcross * config.MaxOutputHeight);

        _session = SnowStitch.snow_stitch_session_create(in config);
        if (_session == IntPtr.Zero)
            throw new InvalidOperationException("原生拼接会话创建失败：" + SnowStitch.LastError());

        _pool = SnowStitch.snow_stitch_frame_pool_create(_width, _height, PoolCapacity);
        if (_pool == IntPtr.Zero)
        {
            ReleaseNative();
            throw new InvalidOperationException("原生拼接帧池创建失败：" + SnowStitch.LastError());
        }

        _started = true;
        Append(frame);
    }

    public int? Append(BitmapSource frame)
    {
        ThrowIfDisposed();
        if (!_started)
        {
            Start(frame);
            return 0;
        }

        if (frame.PixelWidth != _width || frame.PixelHeight != _height) return null;
        if (_full) return 0;

        IntPtr buffer = SnowStitch.snow_stitch_frame_pool_acquire_for_overwrite(_pool);
        if (buffer == IntPtr.Zero)
        {
            // 引擎还拿着所有输入帧（罕见）：这一帧丢掉，等下一次抓帧；不阻塞抓帧线程。
            return 0;
        }

        try
        {
            if (SnowStitch.snow_stitch_frame_buffer_info(buffer, out var info) == 0 ||
                info.RgbaBytes == IntPtr.Zero)
            {
                return null;
            }

            CopyPixels(frame, info);

            if (SnowStitch.snow_stitch_session_push_owned(_session, ref buffer, out var outcome) == 0)
            {
                buffer = IntPtr.Zero;       // push_owned 无论成败都消费掉
                // 到这个份上只会是「拼出来的长度 / 像素数超了上限」：收尾，别每帧再失败一次。
                _full = true;
                AppLog.Info("CapturePro.Scroll", "原生拼接到上限了：" + SnowStitch.LastError());
                return 0;
            }

            buffer = IntPtr.Zero;           // 已被引擎接管
            return Apply(outcome);
        }
        finally
        {
            if (buffer != IntPtr.Zero) SnowStitch.snow_stitch_frame_buffer_destroy(buffer);
        }
    }

    public void Finish()
    {
        // 原生引擎没有「收尾」这一步：固定条 / 边界带在 push 时就处理完了。
    }

    public BitmapSource Render()
    {
        ThrowIfDisposed();
        int span = _axis == StitchAxis.Vertical ? _outputHeight : _outputWidth;
        if (_session == IntPtr.Zero || span <= 0)
            throw new InvalidOperationException("还没有拼到内容");

        IntPtr snapshot = SnowStitch.snow_stitch_session_snapshot_axis(_session, 0, (uint)span);
        if (snapshot == IntPtr.Zero)
            throw new InvalidOperationException("原生拼接取快照失败：" + SnowStitch.LastError());

        try
        {
            IntPtr image = SnowStitch.snow_stitch_snapshot_materialize(snapshot);
            return TakeOwned(image, "导出长图");
        }
        finally
        {
            SnowStitch.snow_stitch_snapshot_destroy(snapshot);
        }
    }

    public BitmapSource Preview(int maxWidth, int maxHeight)
    {
        ThrowIfDisposed();
        int span = _axis == StitchAxis.Vertical ? _outputHeight : _outputWidth;
        if (_session == IntPtr.Zero || span <= 0 || _outputWidth <= 0 || _outputHeight <= 0)
            throw new InvalidOperationException("还没有拼到内容");
        if (maxWidth < 1 || maxHeight < 1) throw new ArgumentOutOfRangeException(nameof(maxWidth));

        Fit(_outputWidth, _outputHeight, maxWidth, maxHeight, out int width, out int height);

        IntPtr snapshot = SnowStitch.snow_stitch_session_snapshot_axis(_session, 0, (uint)span);
        if (snapshot == IntPtr.Zero)
            throw new InvalidOperationException("原生拼接取快照失败：" + SnowStitch.LastError());

        try
        {
            IntPtr image = SnowStitch.snow_stitch_snapshot_render_scaled(snapshot, (uint)width, (uint)height);
            return TakeOwned(image, "生成预览");
        }
        finally
        {
            SnowStitch.snow_stitch_snapshot_destroy(snapshot);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ReleaseNative();
    }

    ~SnowScrollStitch()
    {
        try { ReleaseNative(); } catch { }
    }

    // ============ 内部 ============

    private int? Apply(in SnowStitch.FrameOutcome outcome)
    {
        _outputWidth = (int)outcome.OutputWidth;
        _outputHeight = (int)outcome.OutputHeight;

        long bytes = (long)_outputWidth * _outputHeight * 4;
        _full = Extent >= MaxLines || bytes >= MaxBytes;

        return outcome.Event switch
        {
            SnowStitch.FrameEvent.Initial => 0,
            SnowStitch.FrameEvent.Duplicate => 0,
            SnowStitch.FrameEvent.Covered => 0,
            SnowStitch.FrameEvent.Unmatched => null,
            SnowStitch.FrameEvent.ExtendedBottom or SnowStitch.FrameEvent.ExtendedRight
                => -(int)outcome.AddedRows,
            SnowStitch.FrameEvent.ExtendedTop or SnowStitch.FrameEvent.ExtendedLeft
                => (int)outcome.AddedRows,
            _ => null,
        };
    }

    private static void CopyPixels(BitmapSource frame, in SnowStitch.MutableImageInfo info)
    {
        BitmapSource source = frame.Format == PixelFormats.Bgra32
            ? frame
            : new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);

        source.CopyPixels(
            new Int32Rect(0, 0, (int)info.Width, (int)info.Height),
            info.RgbaBytes,
            (int)info.RgbaLen,
            (int)info.StrideBytes);
    }

    private static BitmapSource TakeOwned(IntPtr image, string what)
    {
        if (image == IntPtr.Zero)
            throw new InvalidOperationException($"原生拼接{what}失败：" + SnowStitch.LastError());

        try
        {
            if (SnowStitch.snow_stitch_owned_image_info(image, out var info) == 0 ||
                info.RgbaBytes == IntPtr.Zero || info.Width == 0 || info.Height == 0)
            {
                throw new InvalidOperationException($"原生拼接{what}拿不到像素：" + SnowStitch.LastError());
            }

            int width = (int)info.Width;
            int height = (int)info.Height;
            int sourceStride = (int)info.StrideBytes;
            int stride = width * 4;
            var pixels = new byte[(long)stride * height];

            if (sourceStride == stride)
            {
                Marshal.Copy(info.RgbaBytes, pixels, 0, pixels.Length);
            }
            else
            {
                // 引擎给了带 padding 的行：按行搬成紧凑布局。
                for (int y = 0; y < height; y++)
                {
                    Marshal.Copy(info.RgbaBytes + y * sourceStride, pixels, y * stride, stride);
                }
            }

            // 输入是 BGRA、引擎原样保存，所以这里按 Bgra32 解释（不交换 R/B）。
            var bitmap = BitmapSource.Create(width, height, 96, 96,
                PixelFormats.Bgra32, null, pixels, stride);
            bitmap.Freeze();
            return bitmap;
        }
        finally
        {
            SnowStitch.snow_stitch_owned_image_destroy(image);
        }
    }

    private static void Fit(int width, int height, int maxWidth, int maxHeight,
        out int targetWidth, out int targetHeight)
    {
        double scale = Math.Min(maxWidth / (double)width, maxHeight / (double)height);
        if (scale > 1) scale = 1;
        targetWidth = Math.Max(1, (int)Math.Round(width * scale));
        targetHeight = Math.Max(1, (int)Math.Round(height * scale));
    }

    private void ReleaseNative()
    {
        _started = false;
        var pool = _pool;
        var session = _session;
        _pool = IntPtr.Zero;
        _session = IntPtr.Zero;

        if (pool != IntPtr.Zero)
        {
            try { SnowStitch.snow_stitch_frame_pool_destroy(pool); } catch { }
        }

        if (session != IntPtr.Zero)
        {
            try { SnowStitch.snow_stitch_session_destroy(session); } catch { }
        }
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(SnowScrollStitch));
    }
}
