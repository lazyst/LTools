using System;
using System.Runtime.InteropServices;
using System.Threading;
using LTools.Core;
using LTools.Native;
using WinRT;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;

namespace LTools.Features.CapturePro;

/// <summary>一次录制的抓屏来源：按矩形取一帧（物理像素）。</summary>
internal interface IRecordCapture : IDisposable
{
    /// <summary>开始收帧（幂等）：建好之后、真要录之前调一次。</summary>
    void Start();

    /// <summary>
    /// 把最近一帧里 <paramref name="rect"/> 那块 BGRA 直接拷进紧排的帧缓冲
    /// （省掉位图与中转数组；<paramref name="stride"/> 必须 ≥ <c>rect.Width * 4</c>）。
    /// 没有帧 / 不在这块显示器里返回 <c>false</c>（调用方回退 GDI BitBlt）。
    /// </summary>
    bool CopyTo(System.Windows.Int32Rect rect, byte[] target, int stride);

    /// <summary>
    /// 抓一块屏幕；这块不在抓取范围内 / 还没有帧时返回 <c>null</c>（调用方回退 GDI BitBlt）。
    /// 返回的位图归调用方 Dispose。
    /// </summary>
    System.Drawing.Bitmap? Grab(System.Windows.Int32Rect rect);
}

/// <summary>
/// WGC（<c>Windows.Graphics.Capture</c>）抓屏：按**显示器**抓，帧由桌面合成器按刷新率推过来。
/// </summary>
/// <remarks>
/// <para>
/// 为什么换掉 GDI：<c>GetDC(NULL)</c> + <c>BitBlt</c> 实测被量化成 1 或 2 个刷新周期
/// （1280×720 16.5 ms、1920×1080 33 ms），30fps 的预算正好被一次抓帧吃满，60fps 不可能。
/// WGC 按合成器的帧走（60 / 120Hz 都行），CPU 侧只做一次读回。
/// </para>
/// <para>
/// 读回用 <see cref="SoftwareBitmap.CreateCopyFromSurfaceAsync"/>（GPU → CPU 由系统做），
/// 再按矩形裁进位图。任一环节失败（驱动 / 远程桌面 / 老系统）都返回 <c>null</c>，
/// 调用方回退原来的 GDI 路径——抓屏是录屏的地基，不能因为换实现就录不成。
/// </para>
/// <para>
/// 帧池用 <c>CreateFreeThreaded</c>：<c>FrameArrived</c> 在线程池上回调，不依赖 UI 线程与
/// Dispatcher（抓帧线程上还挂着低级鼠标钩子，别往 UI 线程排队）。回调的参数在 19041 的
/// 投影里是 <see cref="object"/>（<c>TypedEventHandler&lt;Pool, object&gt;</c>），
/// 所以取帧走 <see cref="Direct3D11CaptureFramePool.TryGetNextFrame"/>。
/// </para>
/// </remarks>
internal sealed class WgcCapture : IRecordCapture
{
    // ---- 显示器 ----

    /// <summary>选区中心所在的显示器句柄。</summary>
    internal static IntPtr MonitorOf(System.Windows.Int32Rect area) =>
        Screens.MonitorAt(area.X + Math.Max(1, area.Width) / 2, area.Y + Math.Max(1, area.Height) / 2);

    // ---- 生命周期 ----

    private readonly object _gate = new();
    private readonly Screens.MonitorRect _bounds;      // 显示器物理矩形（虚拟桌面坐标）
    private readonly Direct3D11CaptureFramePool _pool;
    private readonly GraphicsCaptureSession _session;

    private SoftwareBitmap? _latest;
    private long _generation;
    private int _copying;
    private int _warned;
    private bool _started;
    private bool _disposed;

    private WgcCapture(Screens.MonitorRect bounds, Direct3D11CaptureFramePool pool,
        GraphicsCaptureSession session)
    {
        _bounds = bounds;
        _pool = pool;
        _session = session;
        _pool.FrameArrived += OnFrameArrived;
    }

    /// <summary>
    /// 给包含 <paramref name="area"/> 的显示器建好抓屏会话（**还没开始推帧**，等
    /// <see cref="Start"/>）；开不起来返回 <c>null</c> 并给出原因
    /// （调用方回退 GDI，不要把它当成录制失败）。
    /// </summary>
    /// <remarks>
    /// 建 D3D 设备 + 采集项实测要 400 ms 上下：调用方应该在「用户还在等」的时段
    /// （倒计时 / 摆面板）先建好，别让这几百毫秒挡在开录第一帧前面。
    /// </remarks>
    public static WgcCapture? TryCreate(System.Windows.Int32Rect area, out string? problem)
    {
        problem = null;

        try
        {
            IntPtr monitor = MonitorOf(area);
            if (monitor == IntPtr.Zero)
            {
                problem = "找不到选区所在显示器";
                return null;
            }

            var bounds = Screens.MonitorBounds(monitor);
            if (bounds.Width < 2 || bounds.Height < 2)
            {
                problem = "显示器矩形读不出来";
                return null;
            }

            var item = CreateItem(monitor, out problem);
            if (item == null) return null;

            var device = CreateDevice(out problem);
            if (device == null) return null;

            var size = item.Size;

            var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(
                device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 3, size);
            var session = pool.CreateCaptureSession(item);

            // 光标我们自己画（RecordCursor / 特效），别让系统再叠一个
            try { session.IsCursorCaptureEnabled = false; } catch (Exception) { /* 老系统没有这个开关 */ }

            // Win11 的采集黄框：能关就关（属性只在新 SDK 里有，用反射问一下）
            try
            {
                session.GetType().GetProperty("IsBorderRequired")?.SetValue(session, false);
            }
            catch (Exception) { /* 关不掉也不影响成品（黄框在采集内容之外） */ }

            var capture = new WgcCapture(bounds, pool, session);
            AppLog.Info("CapturePro.Record",
                $"抓屏：WGC（显示器 {bounds.Width}×{bounds.Height} @ {bounds.Left},{bounds.Top}）");
            return capture;
        }
        catch (Exception ex)
        {
            problem = ex.Message;
            return null;
        }
    }

    /// <summary>开始收帧（幂等）。建会话之后、真的要录之前调一次。</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_started || _disposed) return;
            _started = true;
        }

        try { _session.StartCapture(); }
        catch (Exception ex)
        {
            AppLog.Warn("CapturePro.Record", "WGC 开始抓帧失败（回退 GDI）：" + ex.Message);
        }
    }

    // ---- 取帧 ----

    /// <summary>把最近一帧里 <paramref name="rect"/> 那块直接拷进帧缓冲（录制主路径，只有这一次拷贝）。</summary>
    public bool CopyTo(System.Windows.Int32Rect rect, byte[] target, int stride)
    {
        if (rect.Width < 2 || rect.Height < 2 || stride < rect.Width * 4) return false;

        int x = rect.X - _bounds.Left;
        int y = rect.Y - _bounds.Top;
        if (x < 0 || y < 0 || x + rect.Width > _bounds.Width || y + rect.Height > _bounds.Height)
            return false;

        lock (_gate)
        {
            var frame = _latest;
            if (frame == null) return false;

            try
            {
                if (!TryLock(frame, out IntPtr data, out uint capacity, out int sourceStride))
                    return false;

                int rowBytes = rect.Width * 4;
                if (sourceStride < rowBytes ||
                    capacity < (uint)((y + rect.Height - 1) * sourceStride + rowBytes))
                    return false;

                IntPtr source = data + y * sourceStride + x * 4;

                // 行距一致时一次拷完；否则一行一行挪（目标缓冲按 stride 紧排）
                if (sourceStride == rowBytes && stride == rowBytes)
                {
                    Marshal.Copy(source, target, 0, rowBytes * rect.Height);
                }
                else
                {
                    for (int row = 0; row < rect.Height; row++)
                        Marshal.Copy(source + row * sourceStride, target, row * stride, rowBytes);
                }

                return true;
            }
            catch (Exception ex)
            {
                WarnOnce("WGC 取帧失败（后续只重试不刷日志）：", ex);
                return false;
            }
        }
    }

    /// <summary>把最近一帧裁成 <paramref name="rect"/> 大小的位图；没有帧 / 不在这块显示器里返回 null。</summary>
    public System.Drawing.Bitmap? Grab(System.Windows.Int32Rect rect)
    {
        if (rect.Width < 2 || rect.Height < 2) return null;

        int x = rect.X - _bounds.Left;
        int y = rect.Y - _bounds.Top;
        if (x < 0 || y < 0 || x + rect.Width > _bounds.Width || y + rect.Height > _bounds.Height)
            return null;   // 跟随鼠标挪到了别的显示器：这一帧交给 GDI

        // 拷贝期间挡住「换帧 / 释放旧帧」：SoftwareBitmap 的像素只有在锁内才保证有效
        lock (_gate)
        {
            var frame = _latest;
            if (frame == null) return null;

            try
            {
                if (!TryLock(frame, out IntPtr data, out uint capacity, out int sourceStride))
                    return null;

                int rowBytes = rect.Width * 4;
                if (sourceStride < rowBytes ||
                    capacity < (uint)((y + rect.Height - 1) * sourceStride + rowBytes))
                    return null;

                return CopyRows(data + y * sourceStride + x * 4, sourceStride, rect.Width, rect.Height);
            }
            catch (Exception ex)
            {
                WarnOnce("WGC 取帧失败（后续只重试不刷日志）：", ex);
                return null;
            }
        }
    }

    /// <summary>拿「最近一帧」的像素指针与行距；锁在调用方手里（调用期间帧不会被换掉）。</summary>
    private static bool TryLock(SoftwareBitmap frame, out IntPtr data, out uint capacity,
        out int sourceStride)
    {
        data = IntPtr.Zero;
        capacity = 0;
        sourceStride = 0;

        using var buffer = frame.LockBuffer(BitmapBufferAccessMode.Read);
        using var reference = buffer.CreateReference();
        reference.As<IMemoryBufferByteAccess>().GetBuffer(out data, out capacity);
        sourceStride = buffer.GetPlaneDescription(0).Stride;

        return data != IntPtr.Zero && sourceStride > 0 && capacity > 0;
    }

    private void WarnOnce(string what, Exception ex)
    {
        if (Interlocked.Exchange(ref _warned, 1) == 0) AppLog.Warn("CapturePro.Record", what + ex.Message);
    }

    /// <summary>把一块 BGRA 像素按行拷成位图（源行距可能比 宽×4 大，目标位图是紧排的）。</summary>
    private static System.Drawing.Bitmap CopyRows(IntPtr source, int sourceStride, int width, int height)
    {
        var bitmap = new System.Drawing.Bitmap(width, height,
            System.Drawing.Imaging.PixelFormat.Format32bppArgb);

        try
        {
            var box = new System.Drawing.Rectangle(0, 0, width, height);
            var target = bitmap.LockBits(box, System.Drawing.Imaging.ImageLockMode.WriteOnly,
                System.Drawing.Imaging.PixelFormat.Format32bppArgb);

            try
            {
                int stride = width * 4;
                var line = new byte[stride];
                for (int row = 0; row < height; row++)
                {
                    Marshal.Copy(source + row * sourceStride, line, 0, stride);
                    Marshal.Copy(line, 0, IntPtr.Add(target.Scan0, row * target.Stride), stride);
                }
            }
            finally
            {
                bitmap.UnlockBits(target);
            }

            return bitmap;
        }
        catch (Exception)
        {
            bitmap.Dispose();
            throw;
        }
    }

    // ---- 帧回调（线程池） ----

    private void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
    {
        Direct3D11CaptureFrame? frame = null;

        try
        {
            if (_disposed) return;

            // 不管要不要这一帧都得取走，否则帧池（3 个缓冲）占满后合成器就不再推帧
            frame = sender.TryGetNextFrame();
            if (frame == null) return;

            if (Volatile.Read(ref _copying) == 1) return;   // 上一帧还没读完：这一帧丢掉

            Volatile.Write(ref _copying, 1);
            try
            {
                // GPU → CPU：系统负责读回，拿到 BGRA8 的 SoftwareBitmap
                var bitmap = SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface)
                    .AsTask().GetAwaiter().GetResult();

                lock (_gate)
                {
                    var old = _latest;
                    _latest = bitmap;
                    _generation++;
                    old?.Dispose();
                }
            }
            finally
            {
                Volatile.Write(ref _copying, 0);
            }
        }
        catch (Exception ex)
        {
            WarnOnce("WGC 帧回调失败（后续只重试不刷日志）：", ex);
        }
        finally
        {
            frame?.Dispose();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try { _pool.FrameArrived -= OnFrameArrived; } catch { /* 已经关过 */ }
        try { _session.Dispose(); } catch { /* 已经关过 */ }
        try { _pool.Dispose(); } catch { /* 已经关过 */ }

        lock (_gate)
        {
            _latest?.Dispose();
            _latest = null;
        }
    }

    /// <summary>最新帧的代次（冒烟用它判断「有没有新帧进来」）。</summary>
    internal long Generation => Interlocked.Read(ref _generation);

    // ============ Win32 / WinRT 互操作 ============

    private static readonly Guid IidGraphicsCaptureItem = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");

    private static readonly Guid IidGraphicsCaptureItemInterop = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");

    private static readonly Guid IidDxgiDevice = new("54EC77FA-1377-44E6-8C32-88FD5F44C84C");

    private const string GraphicsCaptureItemClass = "Windows.Graphics.Capture.GraphicsCaptureItem";

    private const int D3D11DriverTypeHardware = 1;
    private const uint D3D11CreateDeviceBgraSupport = 0x20;
    private const uint D3D11SdkVersion = 7;

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software,
        uint flags, IntPtr featureLevels, uint featureLevelCount, uint sdkVersion,
        out IntPtr device, out int featureLevel, out IntPtr context);

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int RoGetActivationFactory(IntPtr activatableClassId, in Guid iid, out IntPtr factory);

    [DllImport("combase.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string source, int length, out IntPtr hstring);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int WindowsDeleteString(IntPtr hstring);

    [ComImport]
    [Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        [PreserveSig] int CreateForWindow(IntPtr window, in Guid iid, out IntPtr item);

        [PreserveSig] int CreateForMonitor(IntPtr monitor, in Guid iid, out IntPtr item);
    }

    /// <summary>WinRT 的 <c>IMemoryBufferByteAccess</c>：拿 <c>SoftwareBitmap</c> 的像素指针。</summary>
    [ComImport]
    [Guid("5B0D3235-4DBA-4D44-865E-8F1D0E4FD04D")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMemoryBufferByteAccess
    {
        void GetBuffer(out IntPtr buffer, out uint capacity);
    }

    /// <summary>按显示器句柄创建 WGC 采集项（<c>GraphicsCaptureItem</c> 没有公开的静态构造）。</summary>
    /// <remarks>
    /// 直接用 <c>RoGetActivationFactory</c> 要 <see cref="IidGraphicsCaptureItemInterop"/>：
    /// 走 CsWinRT 的 <c>ActivationFactory.Get</c> 再转指针拿到的是托管包装的 CCW，对它
    /// QI 这个接口只会得到 <c>E_NOINTERFACE</c>（0x80004002）。
    /// </remarks>
    private static GraphicsCaptureItem? CreateItem(IntPtr monitor, out string? problem)
    {
        problem = null;

        if (WindowsCreateString(GraphicsCaptureItemClass, GraphicsCaptureItemClass.Length,
                out IntPtr className) != 0)
        {
            problem = "建不出类名字符串";
            return null;
        }

        try
        {
            Guid iid = IidGraphicsCaptureItemInterop;
            int hr = RoGetActivationFactory(className, in iid, out IntPtr interopPtr);
            if (hr != 0 || interopPtr == IntPtr.Zero)
            {
                problem = "工厂没有 IGraphicsCaptureItemInterop：0x" + hr.ToString("X8");
                return null;
            }

            try
            {
                var interop = (IGraphicsCaptureItemInterop)Marshal.GetObjectForIUnknown(interopPtr);
                Guid itemIid = IidGraphicsCaptureItem;
                hr = interop.CreateForMonitor(monitor, in itemIid, out IntPtr itemPtr);
                if (hr != 0 || itemPtr == IntPtr.Zero)
                {
                    problem = "CreateForMonitor 失败：0x" + hr.ToString("X8");
                    return null;
                }

                // 拿到的这一个引用交给托管包装（FromAbi 接管，不再 Release）
                return MarshalInspectable<GraphicsCaptureItem>.FromAbi(itemPtr);
            }
            finally
            {
                Marshal.Release(interopPtr);
            }
        }
        finally
        {
            WindowsDeleteString(className);
        }
    }

    /// <summary>建一个支持 BGRA 的 D3D11 设备，包成 WGC 认的 WinRT 设备。</summary>
    private static IDirect3DDevice? CreateDevice(out string? problem)
    {
        problem = null;

        int hr = D3D11CreateDevice(IntPtr.Zero, D3D11DriverTypeHardware, IntPtr.Zero,
            D3D11CreateDeviceBgraSupport, IntPtr.Zero, 0, D3D11SdkVersion,
            out IntPtr device, out _, out IntPtr context);

        if (hr != 0 || device == IntPtr.Zero)
        {
            problem = "D3D11CreateDevice 失败：0x" + hr.ToString("X8");
            return null;
        }

        try
        {
            Guid iid = IidDxgiDevice;
            if (Marshal.QueryInterface(device, in iid, out IntPtr dxgi) != 0 || dxgi == IntPtr.Zero)
            {
                problem = "拿不到 IDXGIDevice";
                return null;
            }

            try
            {
                if (CreateDirect3D11DeviceFromDXGIDevice(dxgi, out IntPtr inspectable) != 0
                    || inspectable == IntPtr.Zero)
                {
                    problem = "CreateDirect3D11DeviceFromDXGIDevice 失败";
                    return null;
                }

                // 同上：FromAbi 接管引用，不再 Release
                return MarshalInspectable<IDirect3DDevice>.FromAbi(inspectable);
            }
            finally
            {
                Marshal.Release(dxgi);
            }
        }
        finally
        {
            if (context != IntPtr.Zero) Marshal.Release(context);
            Marshal.Release(device);
        }
    }
}
