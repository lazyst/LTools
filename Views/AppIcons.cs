using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LTools.Core.Apps;

namespace LTools.Views;

/// <summary>
/// shell 图标服务：应用选择器与简单动作默认目标图标共用同一条后台 STA 串行队列。
/// </summary>
/// <remarks>
/// <para>
/// 优先 <c>IShellItemImageFactory::GetImage</c>（<c>ICONONLY | BIGGERSIZEOK</c>，请求 64/256px，
/// 适配 36px 磁贴、64px 预览与高 DPI）；失败回退 <c>SHGetFileInfo</c>（exe / .lnk / 普通文件 / 文件夹，
/// 不存在的路径按 <c>USEFILEATTRIBUTES</c> 取关联图标）；UWP / 打包应用走
/// <c>shell:AppsFolder\…</c> 的 shell 解析（解析名 + PIDL 兜底）。
/// </para>
/// <para>
/// **不在界面线程上取**：解一个打包应用的图标在本机要 20–40ms（第一次还要初始化 shell 命名空间）。
/// 界面先画缓存或占位 / 回退内置图标，后台线程解完把冻结的 <see cref="BitmapSource"/> 交回去换图标。
/// 缓存键见 <see cref="ShellIconCache"/>（文件含 mtime / size，目标更新后自动重取）；解失败记 null 负缓存。
/// </para>
/// </remarks>
internal static class AppIcons
{
    private const uint ShgfiIcon = 0x000000100;
    private const uint ShgfiLargeIcon = 0x000000000;
    private const uint ShgfiPidl = 0x000000008;
    private const uint ShgfiUseFileAttributes = 0x000000010;
    private const uint FileAttributeDirectory = 0x00000010;
    private const uint FileAttributeNormal = 0x00000080;
    private const int SiigbfIconOnly = 0x4;
    private const int SiigbfBiggerSizeOk = 0x1;
    private static readonly Guid IidShellItemImageFactory = new("bcc18b79-ba16-442f-80c4-8a59c30c463b");

    private static readonly object Gate = new();
    private static readonly Dictionary<string, ImageSource?> Cache = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, List<Action<ImageSource?>>> Waiting = new(StringComparer.Ordinal);
    private static readonly ConcurrentQueue<ShellIconQuery> Queue = new();
    private static readonly AutoResetEvent Signal = new(false);

    private static Thread? _worker;

    /// <summary>缓存里已经有就返回（没有给 null，不阻塞、不启动解析）。</summary>
    public static ImageSource? Cached(AppEntry entry) =>
        TryGetCached(ShellIconCache.ForAppEntry(entry), out ImageSource? icon) ? icon : null;

    /// <summary>查缓存，区分「没缓存」与「命中负缓存 null」。</summary>
    public static bool TryGetCached(ShellIconQuery query, out ImageSource? icon)
    {
        lock (Gate)
            return Cache.TryGetValue(query.CacheKey, out icon);
    }

    /// <summary>要应用图标：命中缓存立刻回调；否则排队让后台线程解。回调在界面线程。</summary>
    public static void Request(AppEntry entry, Action<ImageSource?> done) =>
        Request(ShellIconCache.ForAppEntry(entry), done);

    /// <summary>要一个 shell 图标查询（目标类简单动作 / 应用条目共用）。回调在界面线程。</summary>
    public static void Request(ShellIconQuery query, Action<ImageSource?> done)
    {
        lock (Gate)
        {
            if (Cache.TryGetValue(query.CacheKey, out ImageSource? hit))
            {
                Post(done, hit);
                return;
            }

            // 同一个目标已经在解：挂到同一个等待列表，别重复解。
            if (Waiting.TryGetValue(query.CacheKey, out List<Action<ImageSource?>>? list))
            {
                list.Add(done);
                return;
            }

            Waiting[query.CacheKey] = new List<Action<ImageSource?>> { done };
        }

        Queue.Enqueue(query);
        EnsureWorker();
        Signal.Set();
    }

    /// <summary>同步解一个应用图标（冒烟 / 自测用；界面别调）。</summary>
    internal static ImageSource? ExtractNow(AppEntry entry) => ExtractNow(ShellIconCache.ForAppEntry(entry));

    /// <summary>同步解一个 shell 图标查询（冒烟 / 自测用；界面别调）。</summary>
    internal static ImageSource? ExtractNow(ShellIconQuery query)
    {
        ImageSource? icon = Extract(query);
        lock (Gate) Cache[query.CacheKey] = icon;
        return icon;
    }

    private static void EnsureWorker()
    {
        lock (Gate)
        {
            if (_worker != null) return;

            _worker = new Thread(WorkerLoop)
            {
                IsBackground = true,
                Name = "ltools-app-icons",
            };
            try { _worker.SetApartmentState(ApartmentState.STA); }
            catch (PlatformNotSupportedException) { /* 非 Windows 兜底 */ }
            _worker.Start();
        }
    }

    private static void WorkerLoop()
    {
        while (true)
        {
            Signal.WaitOne();
            while (Queue.TryDequeue(out ShellIconQuery query))
            {
                ImageSource? icon;
                try { icon = Extract(query); }
                catch { icon = null; }

                List<Action<ImageSource?>>? waiting;
                lock (Gate)
                {
                    Cache[query.CacheKey] = icon;
                    Waiting.Remove(query.CacheKey, out waiting);
                }

                if (waiting == null) continue;
                foreach (Action<ImageSource?> done in waiting) Post(done, icon);
            }
        }
    }

    private static void Post(Action<ImageSource?> done, ImageSource? icon)
    {
        Dispatcher? dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null)
        {
            done(icon);
            return;
        }

        // 统一异步回去：避免在绑定求值里同步触发 PropertyChanged / 重绘。
        dispatcher.BeginInvoke(new Action(() => done(icon)));
    }

    private static ImageSource? Extract(ShellIconQuery query)
    {
        return query.Kind switch
        {
            ShellIconKind.package => ExtractShellItem(query),
            ShellIconKind.folder => ExtractPath(query.Target, query.Size, query.Exists, isDirectory: true),
            _ => ExtractPath(query.Target, query.Size, query.Exists, isDirectory: false),
        };
    }

    private static ImageSource? ExtractPath(string path, int size, bool exists, bool isDirectory)
    {
        if (exists)
        {
            ImageSource? viaFactory = ExtractViaFactory(path, size);
            if (viaFactory != null) return viaFactory;

            ImageSource? viaShell = FromIcon(IconOfPath(path, 0, useAttributes: false));
            if (viaShell != null) return viaShell;
        }

        // 目标不存在（或 shell 信息失败）时按扩展名 / 目录属性取关联图标。
        return FromIcon(IconOfPath(path,
            isDirectory ? FileAttributeDirectory : FileAttributeNormal,
            useAttributes: true));
    }

    private static ImageSource? ExtractShellItem(ShellIconQuery query)
    {
        ImageSource? viaFactory = ExtractViaFactory(query.Target, query.Size);
        if (viaFactory != null) return viaFactory;

        IntPtr icon = IconOfShellItem(query.Target);
        if (icon == IntPtr.Zero) return null;

        try
        {
            BitmapSource source = Imaging.CreateBitmapSourceFromHIcon(
                icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        catch
        {
            return null;
        }
        finally
        {
            DestroyIcon(icon);
        }
    }

    private static ImageSource? ExtractViaFactory(string parsingName, int size)
    {
        IShellItemImageFactory? factory = null;
        IntPtr hBitmap = IntPtr.Zero;
        try
        {
            Guid iid = IidShellItemImageFactory;
            int hr = SHCreateItemFromParsingName(parsingName, IntPtr.Zero, ref iid, out factory);
            if (hr != 0 || factory == null) return null;

            var requested = new SIZE { cx = size, cy = size };
            hr = factory.GetImage(requested, SiigbfIconOnly | SiigbfBiggerSizeOk, out hBitmap);
            if (hr != 0 || hBitmap == IntPtr.Zero) return null;

            try
            {
                BitmapSource source = Imaging.CreateBitmapSourceFromHBitmap(
                    hBitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                return source;
            }
            catch
            {
                return null;
            }
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
            if (factory != null)
            {
                try { Marshal.ReleaseComObject(factory); } catch { /* 已释放 */ }
            }
        }
    }

    private static ImageSource? FromIcon(IntPtr icon)
    {
        if (icon == IntPtr.Zero) return null;
        try
        {
            BitmapSource source = Imaging.CreateBitmapSourceFromHIcon(
                icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        catch
        {
            return null;
        }
        finally
        {
            DestroyIcon(icon);
        }
    }

    private static IntPtr IconOfPath(string path, uint attributes, bool useAttributes)
    {
        var info = new SHFILEINFO();
        uint flags = ShgfiIcon | ShgfiLargeIcon | (useAttributes ? ShgfiUseFileAttributes : 0);
        IntPtr result = SHGetFileInfo(path, attributes, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), flags);
        return result == IntPtr.Zero ? IntPtr.Zero : info.hIcon;
    }

    private static IntPtr IconOfShellItem(string shellPath)
    {
        IntPtr pidl = IntPtr.Zero;
        try
        {
            if (SHParseDisplayName(shellPath, IntPtr.Zero, out pidl, 0, out _) != 0 || pidl == IntPtr.Zero)
                return IntPtr.Zero;

            var info = new SHFILEINFO();
            IntPtr result = SHGetFileInfo(pidl, 0, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(),
                ShgfiIcon | ShgfiLargeIcon | ShgfiPidl);
            return result == IntPtr.Zero ? IntPtr.Zero : info.hIcon;
        }
        catch
        {
            return IntPtr.Zero;
        }
        finally
        {
            if (pidl != IntPtr.Zero) CoTaskMemFree(pidl);
        }
    }

    [ComImport]
    [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(SIZE size, int flags, out IntPtr phbm);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE
    {
        public int cx;
        public int cy;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(
        string pszPath, IntPtr pbc, ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory? ppv);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string path, uint attributes, ref SHFILEINFO info,
        uint size, uint flags);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(IntPtr pidl, uint attributes, ref SHFILEINFO info,
        uint size, uint flags);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string name, IntPtr bindContext, out IntPtr pidl,
        uint attributesIn, out uint attributesOut);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern void CoTaskMemFree(IntPtr pointer);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern bool DeleteObject(IntPtr hObject);
}
