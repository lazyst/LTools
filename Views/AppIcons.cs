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
/// 应用图标：exe 直接问 shell 要；商店 / 打包应用用 <c>shell:AppsFolder\AUMID</c> 解析成 PIDL 再取。
/// </summary>
/// <remarks>
/// <para>
/// 解一个打包应用的图标在本机要 20–40ms（第一次还要初始化 shell 命名空间），
/// 所以**不在界面线程上取**：绑定时先拿缓存（没有就先画占位方块），
/// 由一个后台 STA 线程按请求顺序解，解完把冻结的 <see cref="BitmapSource"/> 交回去换图标。
/// 这样打字过滤、滚动列表都不会卡。
/// </para>
/// <para>
/// 按目标缓存（<c>exe 路径</c> / <c>AUMID</c>），解失败也记 null，避免反复重试。
/// </para>
/// </remarks>
internal static class AppIcons
{
    private const uint ShgfiIcon = 0x000000100;
    private const uint ShgfiLargeIcon = 0x000000000;
    private const uint ShgfiPidl = 0x000000008;

    private static readonly object Gate = new();
    private static readonly Dictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, List<Action<ImageSource?>>> Waiting = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentQueue<AppEntry> Queue = new();
    private static readonly AutoResetEvent Signal = new(false);

    private static Thread? _worker;

    /// <summary>缓存里已经有就返回（没有给 null，不阻塞、不启动解析）。</summary>
    public static ImageSource? Cached(AppEntry entry)
    {
        lock (Gate)
            return Cache.TryGetValue(entry.Target, out ImageSource? icon) ? icon : null;
    }

    /// <summary>要图标：命中缓存立刻回调；否则排队让后台线程解。回调在界面线程。</summary>
    public static void Request(AppEntry entry, Action<ImageSource?> done)
    {
        lock (Gate)
        {
            if (Cache.TryGetValue(entry.Target, out ImageSource? hit))
            {
                Post(done, hit);
                return;
            }

            // 同一个应用已经在解：挂到同一个等待列表，别重复解。
            if (Waiting.TryGetValue(entry.Target, out List<Action<ImageSource?>>? list))
            {
                list.Add(done);
                return;
            }

            Waiting[entry.Target] = new List<Action<ImageSource?>> { done };
        }

        Queue.Enqueue(entry);
        EnsureWorker();
        Signal.Set();
    }

    /// <summary>同步解一个（冒烟 / 自测用；界面别调）。</summary>
    internal static ImageSource? ExtractNow(AppEntry entry)
    {
        ImageSource? icon = Extract(entry);
        lock (Gate) Cache[entry.Target] = icon;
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
            while (Queue.TryDequeue(out AppEntry? entry))
            {
                if (entry == null) continue;

                ImageSource? icon;
                try { icon = Extract(entry); }
                catch { icon = null; }

                List<Action<ImageSource?>>? waiting;
                lock (Gate)
                {
                    Cache[entry.Target] = icon;
                    Waiting.Remove(entry.Target, out waiting);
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

        // 统一异步回去：避免在绑定求值里同步触发 PropertyChanged。
        dispatcher.BeginInvoke(new Action(() => done(icon)));
    }

    private static ImageSource? Extract(AppEntry entry)
    {
        IntPtr icon = entry.IsPackage
            ? IconOfShellItem($@"shell:AppsFolder\{entry.Target}")
            : IconOfPath(entry.Target);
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

    private static IntPtr IconOfPath(string path)
    {
        var info = new SHFILEINFO();
        IntPtr result = SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(),
            ShgfiIcon | ShgfiLargeIcon);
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
}
