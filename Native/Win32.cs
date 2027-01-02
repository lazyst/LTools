using System.Runtime.InteropServices;
using System.Text;

namespace LTools.Native;

/// <summary>
/// 常用 Win32 P/Invoke 声明：键盘/鼠标状态查询、光标、窗口、模块、钩子结构。
/// 集中放置以避免各模块重复声明。对应原 AHK 的 GetKeyState/GetCursorPos 等。
/// </summary>
internal static class Win32
{
    // —— 键盘/鼠标状态 ——
    [DllImport("user32.dll")]
    public static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    public static extern short GetKeyState(int vKey);

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern bool GetCursorPos(out Point lpPoint);
    [DllImport("user32.dll")]
    public static extern bool SetCursorPos(int x, int y);

    /// <summary>
    /// 剪贴板序号：每次有人往剪贴板写东西就 +1。用来区分「同一次复制」与「又复制了一次」。
    /// </summary>
    [DllImport("user32.dll")]
    public static extern uint GetClipboardSequenceNumber();

    // —— 窗口圆角（Win11 22H2+）——
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;

    /// <summary><c>DWMWA_NCRENDERING_POLICY</c> + <c>DWMNCRP_DISABLED</c>：让 DWM 不画外框（= 不画窗口阴影）。</summary>
    private const int DwmwaNcRenderingPolicy = 2;
    private const int DwmncrpDisabled = 1;

    /// <summary>
    /// 让窗口用系统圆角（Win11 22H2 起）。返回 false = 系统不支持（Win10）或窗口是分层的，
    /// 调用方保持方角自绘边框——**别在失败时硬画圆角边框**，那会在四角留出缺口。
    /// </summary>
    public static bool TryEnableRoundCorners(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        try
        {
            int round = DwmwcpRound;
            return DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref round, sizeof(int)) == 0;
        }
        catch (DllNotFoundException) { return false; }
        catch (EntryPointNotFoundException) { return false; }
    }

    /// <summary>
    /// 关掉 DWM 给窗口画的那圈系统阴影（浓淡没法调，只能开 / 关）。返回是否调用成功。
    /// </summary>
    /// <remarks>
    /// 速记窗口嫌阴影重时用（它是个随手记的小窗，不是主界面，平一点更好）。
    /// 与 <see cref="TryEnableRoundCorners"/> 互不影响：实测关掉非客户区渲染后 Win11 的圆角还在
    /// （<c>DWMWA_WINDOW_CORNER_PREFERENCE</c> 是单独一条属性），只是不再画外框阴影；
    /// Win10 本来没有 DWM 圆角，代价更小。失败 / 老系统直接保持原样，别硬来。
    /// </remarks>
    public static bool TryDisableWindowShadow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        try
        {
            int disabled = DwmncrpDisabled;
            return DwmSetWindowAttribute(hwnd, DwmwaNcRenderingPolicy, ref disabled, sizeof(int)) == 0;
        }
        catch (DllNotFoundException) { return false; }
        catch (EntryPointNotFoundException) { return false; }
    }

    [DllImport("user32.dll")]
    public static extern int GetSystemMetrics(int nIndex);

    // GetSystemMetrics 索引（虚拟桌面 = 所有显示器合并后的矩形，可能含负坐标）
    public const int SmXVirtualscreen = 76;
    public const int SmYVirtualscreen = 77;
    public const int SmCxVirtualscreen = 78;
    public const int SmCyVirtualscreen = 79;

    /// <summary>窗口允许被拖到的最大尺寸（含边框，物理像素；<c>SM_CXMAXTRACK</c> / <c>SM_CYMAXTRACK</c>）。</summary>
    public const int SmCxMaxTrack = 59;
    public const int SmCyMaxTrack = 60;

    [DllImport("user32.dll")]
    public static extern void mouse_event(uint dwFlags, uint dx, uint dy, uint dwData, IntPtr dwExtraInfo);

    /// <summary>
    /// 释放**本线程**当前持有的鼠标捕获（有就释放，没有是空操作）。
    /// </summary>
    /// <remarks>
    /// 全屏遮罩是「按下就走」：窗口在鼠标按下那一下里关掉，配对的那一下抬起被钩子吞掉
    /// （见 <c>Features/CapturePro/ExitInput</c>）。如果这一下按下让本线程的某个窗口
    /// （遮罩自己、或者刚被恢复的宿主窗口）拿到了 Win32 捕获，抬起又永远收不到，
    /// 捕获不会自己松——之后**全系统的左键**都送给那个窗口，看起来就是「左键点了没反应」。
    /// 所以退出遮罩时无条件补一次。
    /// </remarks>
    [DllImport("user32.dll")]
    public static extern bool ReleaseCapture();

    /// <summary>当前线程是否握着鼠标捕获（诊断 / 冒烟用）。</summary>
    [DllImport("user32.dll")]
    public static extern IntPtr GetCapture();

    [DllImport("user32.dll")]
    public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hWnd, out Rect lpRect);

    /// <summary>客户区矩形（相对窗口左上角；配合 <see cref="ClientToScreen"/> 换成屏幕坐标）。</summary>
    [DllImport("user32.dll")]
    public static extern bool GetClientRect(IntPtr hWnd, out Rect lpRect);

    [DllImport("user32.dll")]
    public static extern IntPtr MonitorFromPoint(Point pt, uint dwFlags);

    /// <summary>窗口所在显示器（窗口跨屏时取交集最大的那块；<see cref="MonitorDefaultToNearest"/> 兜底）。</summary>
    [DllImport("user32.dll")]
    public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo lpmi);

    /// <summary>显示器有效 DPI（Shcore；Win8.1+）。失败返回非 0。</summary>
    [DllImport("shcore.dll")]
    public static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    /// <summary>窗口所在显示器的 DPI（Win10 1607+）；拿不到返回 0，调用方回落 GetDpiForMonitor。</summary>
    [DllImport("user32.dll")]
    public static extern uint GetDpiForWindow(IntPtr hwnd);

    /// <summary>MonitorFromPoint：取最近的显示器（坐标不在任何显示器内时也不返回空）。</summary>
    public const uint MonitorDefaultToNearest = 2;

    /// <summary>GetDpiForMonitor 的 MDT_EFFECTIVE_DPI。</summary>
    public const int MdtEffectiveDpi = 0;

    /// <summary>MONITORINFOF_PRIMARY：这是主显示器。</summary>
    public const uint MonitorInfofPrimary = 0x00000001;

    /// <summary>枚举显示器（<paramref name="lprcMonitor"/> 是该显示器的物理矩形）。</summary>
    [DllImport("user32.dll")]
    public static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    public delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref Rect lprcMonitor, IntPtr dwData);

    [StructLayout(LayoutKind.Sequential)]
    public struct MonitorInfo
    {
        public int cbSize;
        public Rect rcMonitor;   // 物理像素
        public Rect rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetWindowText(IntPtr hWnd, System.Text.StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    public static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumCallbackFunction, IntPtr lParam);

    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    // —— 前台窗口变化事件（热键名单缓存用）——
    public delegate void WinEventProc(IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
        int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

    [DllImport("user32.dll")]
    public static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc,
        WinEventProc lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);

    [DllImport("user32.dll")]
    public static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    public const uint EventSystemForeground = 0x0003;
    public const uint EventObjectLocationChange = 0x800B;
    public const uint WineventOutofcontext = 0x0000;

    /// <summary>不关心本进程窗口发的事件（实时贴图盯别人的窗口，本进程那些是噪音）。</summary>
    public const uint WineventSkipownprocess = 0x0002;

    /// <summary>在父窗口的直接子窗口里按点查找（按 z 序），用于从顶层窗口往下钻。</summary>
    [DllImport("user32.dll")]
    public static extern IntPtr ChildWindowFromPointEx(IntPtr hWndParent, Point pt, uint flags);

    public const uint CwpSkipinvisible = 0x0001;
    public const uint CwpSkipdisabled = 0x0002;
    public const uint CwpSkiptransparent = 0x0004;

    public const uint GaRoot = 2;

    // —— z 序遍历顶层窗口（长截图的滚轮消息按「选区中心下那个窗口」找）——

    /// <summary>z 序最上面的顶层窗口（<c>hwnd</c> 传 <see cref="IntPtr.Zero"/>）。</summary>
    [DllImport("user32.dll")]
    public static extern IntPtr GetTopWindow(IntPtr hwnd);

    /// <summary>按 <c>uCmd</c> 取关联窗口；<see cref="GwHwndnext"/> = z 序下一个。</summary>
    [DllImport("user32.dll")]
    public static extern IntPtr GetWindow(IntPtr hwnd, uint uCmd);

    /// <summary>GetWindow 的 GW_HWNDNEXT。</summary>
    public const uint GwHwndnext = 2;

    /// <summary>GetWindow 的 GW_HWNDPREV（z 序上一个，贴图堆积排序用）。</summary>
    public const uint GwHwndprev = 3;

    /// <summary>GetWindow 的 GW_OWNER：有 Owner 的顶层窗口是主窗口的附属窗（弹窗 / 工具窗）。</summary>
    public const uint GwOwner = 4;

    [DllImport("user32.dll")]
    public static extern bool IsWindowEnabled(IntPtr hwnd);

    /// <summary>屏幕坐标 → 窗口客户区坐标（下钻子窗口用）。</summary>
    [DllImport("user32.dll")]
    public static extern bool ScreenToClient(IntPtr hWnd, ref Point lpPoint);

    [DllImport("kernel32.dll")]
    public static extern uint GetCurrentProcessId();

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    /// <summary>分层窗口的整体透明度（0–255，255 = 不透明）。窗口必须先带 <see cref="WsExLayered"/>。</summary>
    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SetLayeredWindowAttributes(IntPtr hWnd, uint colorKey, byte alpha, uint flags);

    /// <summary>
    /// 读回分层窗口的色键 / 透明度 / 标志。跨进程窗口也能读（窗口不是分层窗口时返回 false）。
    /// </summary>
    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool GetLayeredWindowAttributes(IntPtr hWnd, out uint colorKey,
        out byte alpha, out uint flags);

    /// <summary>LWA_ALPHA：按 <c>alpha</c> 整体透明（与 LWA_COLORKEY 的色键透明互不影响）。</summary>
    public const uint LwaAlpha = 0x00000002;

    public const int GwlExstyle = -20;
    public const long WsExTopmost = 0x00000008;
    public const long WsExTransparent = 0x00000020;
    public const long WsExToolwindow = 0x00000080;
    /// <summary>
    /// 分层窗口。**只有同时带 <see cref="WsExTransparent"/> 时**才算「鼠标全透过去」——
    /// 单独一个 WS_EX_TRANSPARENT 对非分层顶层窗口只是绘画顺序，仍然能收输入。
    /// </summary>
    public const long WsExLayered = 0x00080000;

    /// <summary>点了也不抢焦点（提示弹窗用：自动化正在往别的窗口输入时不能抢前台）。</summary>
    public const long WsExNoactivate = 0x08000000;

    /// <summary>
    /// 让这个窗口不出现在屏幕捕获里（Win10 2004+）。录屏时用：录制条 / 倒计时自己入镜就太怪了。
    /// 失败（老系统）返回 false，调用方忽略即可——那时窗口会照常被拍进去。
    /// </summary>
    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

    /// <summary>读窗口当前的抓帧亲和（长截图退出时按原值还原，不覆盖窗口原有的保护）。</summary>
    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool GetWindowDisplayAffinity(IntPtr hWnd, out uint pdwAffinity);

    /// <summary>只有这个窗口本身被排除；桌面其余部分正常捕获。</summary>
    public const uint WdaExcludeFromCapture = 0x00000011;

    /// <summary>恢复成「正常参与截图」（重新截图抓完要把排除撤掉）</summary>
    public const uint WdaNone = 0x00000000;

    /// <summary>DWM 窗口属性：实际可见边框（不含不可见的阴影边距）。</summary>
    [DllImport("dwmapi.dll")]
    public static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out Rect pvAttribute, int cbAttribute);

    public const int DwmwaExtendedFrameBounds = 9;

    /// <summary>
    /// DWM 窗口属性：窗口是否被壳隐藏（cloaked）。UWP / 输入面板这类窗口平时看不见，
    /// 但 <see cref="IsWindowVisible"/> 仍为 true、<c>GetWindowRect</c> 还给一大块矩形；
    /// 按 z 序挑窗口时不先排除它们，就会「鼠标指哪都选到同一个壳窗口」。
    /// </summary>
    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
    public static extern int DwmGetWindowAttributeInt(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    public const int DwmwaCloaked = 14;

    [DllImport("user32.dll")]
    public static extern IntPtr WindowFromPoint(Point pt);

    [DllImport("user32.dll")]
    public static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

    /// <summary>GetAncestor 取根拥有者窗口（跟随 owner 链到顶层，对应 AHK MouseGetPos 的顶层窗口）。</summary>
    public const uint GaRootOwner = 3;

    /// <summary>
    /// 光标下的顶层窗口：<see cref="WindowFromPoint"/> 取最深窗口（含子窗口）再取根祖先。
    /// 鼠标弹出唤起面板时用它当上下文——鼠标弹出不会激活后台窗口，此刻
    /// <see cref="GetForegroundWindow"/> 可能还停在别的程序上（照 Quicker 的取法）。
    /// 取不到返回 <see cref="IntPtr.Zero"/>。
    /// </summary>
    public static IntPtr TopLevelWindowAtCursor()
    {
        if (!GetCursorPos(out var pt)) return IntPtr.Zero;
        IntPtr hit = WindowFromPoint(pt);
        if (hit == IntPtr.Zero) return IntPtr.Zero;
        IntPtr root = GetAncestor(hit, GaRoot);
        return root != IntPtr.Zero ? root : hit;
    }

    /// <summary>
    /// 指定屏幕坐标下的顶层窗口（与 <see cref="TopLevelWindowAtCursor"/> 同一取法）。
    /// 实时贴图要跟住「选区中心那个窗口」，而那一刻光标可能停在面板 / 菜单上。
    /// </summary>
    public static IntPtr TopLevelWindowAtPoint(int x, int y)
    {
        IntPtr hit = WindowFromPoint(new Point { X = x, Y = y });
        if (hit == IntPtr.Zero) return IntPtr.Zero;
        IntPtr root = GetAncestor(hit, GaRoot);
        return root != IntPtr.Zero ? root : hit;
    }

    /// <summary>
    /// 把一个窗口画到指定的 DC（实时贴图抓源窗口用）。
    /// <c>PW_RENDERFULLCONTENT</c> 让 Chromium / DirectComposition 类应用也能画出内容；
    /// 返回 false 只表示窗口没按预期处理这条消息，不少程序仍会画上内容——调用方照收。
    /// </summary>
    [DllImport("user32.dll")]
    public static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

    public const uint PwRenderFullContent = 0x2;

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern IntPtr GetActiveWindow();

    [DllImport("user32.dll")]
    public static extern IntPtr SetActiveWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, IntPtr lpdwProcessId);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("kernel32.dll")]
    public static extern uint GetCurrentThreadId();

    // —— 进程可执行文件路径（快速、不做模块枚举）——

    private const uint ProcessQueryLimitedInformation = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags,
        StringBuilder name, ref int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    /// <summary>
    /// 读进程的可执行文件完整路径。打不开 / 没有权限 / 进程已退出时返回 false。
    /// </summary>
    /// <remarks>
    /// 别用 <see cref="System.Diagnostics.Process.MainModule"/>：它要枚举模块，单次可达几十毫秒；
    /// 这里每个读选区动作都会查一次，走 <c>QueryFullProcessImageName</c> 只要零点几毫秒。
    /// </remarks>
    public static bool TryGetProcessPath(uint processId, out string path)
    {
        path = "";
        if (processId == 0) return false;

        IntPtr handle = OpenProcess(ProcessQueryLimitedInformation, false, (int)processId);
        if (handle == IntPtr.Zero) return false;
        try
        {
            var buffer = new StringBuilder(1024);
            int size = buffer.Capacity;
            if (!QueryFullProcessImageName(handle, 0, buffer, ref size)) return false;
            path = buffer.ToString(0, size);
            return path.Length > 0;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    /// <summary>启用 / 禁用某个窗口（模态窗口打开时 WPF 用它禁掉同进程其它窗口）。</summary>
    [DllImport("user32.dll")]
    public static extern bool EnableWindow(IntPtr hWnd, bool bEnable);

    [DllImport("user32.dll")]
    public static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool ClientToScreen(IntPtr hWnd, ref Point lpPoint);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    /// <summary>
    /// 当前「用户通知状态」：资源管理器靠它判断是不是有全屏应用在前台。
    /// 返回 0 = 成功，<paramref name="state"/> 是下面 <c>Quns*</c> 之一。
    /// </summary>
    /// <remarks>
    /// 全屏 topmost 遮罩（点选器 / 截图覆盖层）关掉后，Explorer 可能还停在
    /// <see cref="QunsRunningD3dFullScreen"/> / <see cref="QunsBusy"/> 里——这时任务栏**看得见、
    /// 悬停有高亮、点击却不响应**，再点一次右键（Explorer 自己弹菜单）才恢复。退出遮罩时查一下，
    /// 还停在全屏态就主动让任务栏激活一次，把 Explorer 的状态踢回去。
    /// </remarks>
    [DllImport("shell32.dll")]
    public static extern int SHQueryUserNotificationState(out int state);

    public const int QunsNotPresent = 1;
    public const int QunsBusy = 2;
    public const int QunsRunningD3dFullScreen = 3;
    public const int QunsPresentationMode = 4;
    public const int QunsAcceptsNotifications = 5;
    public const int QunsQuietTime = 6;
    public const int QunsApp = 7;

    /// <summary>这个通知状态算不算「系统认为有全屏应用 / 正忙」（任务栏点击会被抑制）。</summary>
    public static bool IsFullScreenState(int state)
        => state is QunsBusy or QunsRunningD3dFullScreen or QunsPresentationMode;

    public static string DescribeUserNotificationState(int state) => state switch
    {
        QunsNotPresent => "notPresent（无人使用）",
        QunsBusy => "busy（全屏 / 演示中，任务栏点击会被抑制）",
        QunsRunningD3dFullScreen => "d3dFullScreen（全屏应用在前台）",
        QunsPresentationMode => "presentationMode（演示模式）",
        QunsAcceptsNotifications => "acceptsNotifications（正常）",
        QunsQuietTime => "quietTime（免打扰）",
        QunsApp => "app（应用在前台）",
        _ => "未知(" + state + ")",
    };

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll")]
    public static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);

    /// <summary>同步 ShowWindow：窗口状态改完立刻可读（异步版要等消息队列处理）。</summary>
    [DllImport("user32.dll")]
    public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    /// <summary>窗口是否已最大化。</summary>
    [DllImport("user32.dll")]
    public static extern bool IsZoomed(IntPtr hWnd);

    // SetWindowPos 标志（HWND_TOP = IntPtr.Zero）
    public const uint SwpNosize = 0x0001;
    public const uint SwpNomove = 0x0002;
    public const uint SwpNozorder = 0x0004;
    public const uint SwpNoactivate = 0x0010;
    public const uint SwpShowwindow = 0x0040;

    /// <summary>SetWindowPos 的 SWP_NOOWNERZORDER（挪 z 序时不连带改宿主窗口，上游堆积协调同口径）。</summary>
    public const uint SwpNoownerzorder = 0x0200;

    /// <summary>SetWindowPos 的 HWND_TOPMOST。</summary>
    public static readonly IntPtr HwndTopmost = new(-1);

    /// <summary>
    /// SetWindowPos 的 HWND_NOTOPMOST：取消置顶，并把窗口放到**所有非置顶窗口之上**
    /// （「不抢焦点但要在最前」就靠它收尾）。
    /// </summary>
    public static readonly IntPtr HwndNoTopmost = new(-2);

    /// <summary>DPI 改变（窗口迁移到异 DPI 显示器 / 系统缩放变化）；wParam = DPI，lParam = 建议物理矩形指针。</summary>
    public const uint WmDpichanged = 0x02E0;

    [DllImport("user32.dll")]
    public static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    /// <summary>发消息并在目标无响应时按超时放弃（不会无限期卡住调用线程）。</summary>
    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam,
        uint flags, uint timeout, out IntPtr result);

    /// <summary>投递消息后立刻返回（不等目标处理；目标卡死也不会拖住调用线程）。</summary>
    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    /// <summary>SendMessageTimeout 的 SMTO_ABORTIFHUNG。</summary>
    public const uint SmtoAbortIfHung = 0x0002;

    // —— 剪贴板变化监听（自动触发 P2.2 的 clipboard.change 事件源）——
    /// <summary>WM_CLIPBOARDUPDATE：剪贴板内容变化（需先 AddClipboardFormatListener）。</summary>
    public const int WmClipboardUpdate = 0x031D;

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr GetModuleHandle(string? moduleName);

    [DllImport("user32.dll")]
    public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll")]
    public static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    public delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    // —— 钩子常量 ——
    public const int WhKeyboardLl = 13;
    public const int WhMouseLl = 14;
    public const int HcAction = 0;
    public const int WmKeydown = 0x0100;
    public const int WmKeyup = 0x0101;
    public const int WmSyskeydown = 0x0104;
    public const int WmSyskeyup = 0x0105;

    // —— 常用虚拟键码 ——
    public const int VkLbutton = 0x01;   // 鼠标左键（GetAsyncKeyState 用）
    public const int VkRbutton = 0x02;
    public const int VkMbutton = 0x04;
    public const int VkCapital = 0x14;   // CapsLock
    public const int VkLshift = 0xA0;
    public const int VkRshift = 0xA1;
    public const int VkLcontrol = 0xA2;
    public const int VkRcontrol = 0xA3;
    public const int VkLmenu = 0xA4;     // Alt
    public const int VkRmenu = 0xA5;
    public const int VkLwin = 0x5B;
    public const int VkShift = 0x10;
    public const int VkControl = 0x11;
    public const int VkMenu = 0x12;
    public const int VkEscape = 0x1B;
    public const int VkSpace = 0x20;
    public const int VkReturn = 0x0D;
    public const int VkTab = 0x09;
    public const int VkBack = 0x08;
    public const int VkDelete = 0x2E;
    public const int VkVolumeUp = 0xAF;
    public const int VkVolumeDown = 0xAE;
    public const int VkVolumeMute = 0xAD;

    // —— 方向/导航键 ——
    public const int VkLeft = 0x25;
    public const int VkUp = 0x26;
    public const int VkRight = 0x27;
    public const int VkDown = 0x28;
    public const int VkHome = 0x24;
    public const int VkEnd = 0x23;
    public const int VkF2 = 0x71;   // 重命名键（资源管理器选中文件 F2）

    // —— OEM 符号键（CapsLock+ 符号动作用）——
    public const int VkOem1 = 0xBA;     // ;:
    public const int VkOemPlus = 0xBB;  // =+
    public const int VkOemComma = 0xBC;
    public const int VkOemMinus = 0xBD;
    public const int VkOemPeriod = 0xBE;
    public const int VkOem2 = 0xBF;      // /?
    public const int VkOem4 = 0xDB;      // [{
    public const int VkOem5 = 0xDC;      // \|
    public const int VkOem6 = 0xDD;      // ]}
    public const int VkOem7 = 0xDE;      // '"

    // —— 结构 ——
    [StructLayout(LayoutKind.Sequential)]
    public struct Point { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect { public int Left; public int Top; public int Right; public int Bottom; }

    /// <summary>低级键盘钩子事件数据（WH_KEYBOARD_LL）。</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Kbdllhookstruct
    {
        public uint Vk;        // vkCode，偏移 0（DWORD）
        public uint Scan;      // scanCode，偏移 4（DWORD）
        public uint Flags;     // flags，偏移 8（DWORD）
        public uint Time;      // 偏移 12
        public IntPtr ExtraInfo; // 偏移 16（x64）
    }

    /// <summary>低级鼠标钩子事件数据（WH_MOUSE_LL）。</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Msllhookstruct
    {
        public Point Pt;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    // KBDLLHOOKSTRUCT.Flags 位
    public const uint LlkhfExtended = 0x01;   // 扩展键（右 Ctrl/Alt、小键盘 Enter 等）
    public const uint LlkhfInjected = 0x10;

    // MSLLHOOKSTRUCT.Flags 位（注意与键盘不同：LLMHF_INJECTED=0x01，非 0x10）
    public const uint LlmhfInjected = 0x01;
    public const uint LlmhfLowerIlInjected = 0x02;

    /// <summary>
    /// 本产品注入鼠标事件的 dwExtraInfo 统一标记（全仓只此一处定义）。
    /// 鼠标钩子据此把自身注入与用户输入分开，防递归；不再依赖 LLMHF_INJECTED 一刀切。
    /// </summary>
    public static readonly IntPtr InjectionTag = (IntPtr)0x1234ABCD;

    // 鼠标消息
    public const int WmMousemove = 0x0200;
    public const int WmLbuttondown = 0x0201;
    public const int WmLbuttonup = 0x0202;
    public const int WmRbuttondown = 0x0204;
    public const int WmRbuttonup = 0x0205;
    public const int WmMbuttondown = 0x0207;
    public const int WmMbuttonup = 0x0208;
    public const int WmMousewheel = 0x020A;
    public const int WmXbuttondown = 0x020B;
    public const int WmXbuttonup = 0x020C;
    public const int WmMousehwheel = 0x020E;

    // mouse_event 标志
    public const uint MouseeventfMove = 0x0001;
    public const uint MouseeventfLeftdown = 0x0002;
    public const uint MouseeventfLeftup = 0x0004;
    public const uint MouseeventfRightdown = 0x0008;
    public const uint MouseeventfRightup = 0x0010;
    public const uint MouseeventfMiddledown = 0x0020;
    public const uint MouseeventfMiddleup = 0x0040;
    public const uint MouseeventfXdown = 0x0080;
    public const uint MouseeventfXup = 0x0100;
    public const uint MouseeventfWheel = 0x0800;
    public const uint MouseeventfHwheel = 0x01000;
    public const uint MouseeventfVirtualdesk = 0x4000;
    public const uint MouseeventfAbsolute = 0x8000;
    public const uint MouseeventfMoveNocoalesce = 0x2000;   // SendInput 专用：不合并相邻移动
    public const uint WheelDelta = 120;

    /// <summary>一格的滚轮量（<c>int</c> 版：要取负数表示「往下」，<c>uint</c> 取负会升成 long）。</summary>
    public const int WheelDeltaRaw = 120;

    // XBUTTON（WM_XBUTTONDOWN/UP 的 MouseData 高 16 位）
    public const int Xbutton1 = 0x0001;
    public const int Xbutton2 = 0x0002;

    // ShowWindow 命令
    public const int SwMaximize = 3;
    public const int SwShownoactivate = 4;
    public const int SwMinimize = 6;
    public const int SwRestore = 9;
    public const uint WmClose = 0x0010;

    /// <summary>窗口「被启用 / 被禁用」：模态窗口（<c>ShowDialog</c>）一开，WPF 会把同进程其它窗口禁掉。</summary>
    public const int WmEnable = 0x000A;

    // —— 专用钩子线程的消息泵（见 Hooks/HookDispatcher.cs）——
    // WH_*_LL 的回调由「安装它的那条线程」的消息循环派发，所以那条线程必须自己泵消息。
    // 用纯 Win32 泵而不是 WPF Dispatcher：钩子线程一个 WPF 对象都不碰，命令靠
    // PostThreadMessage 唤醒 + ConcurrentQueue 排空，回调与命令在同一条线程上串行执行。

    /// <summary>MSG（x64）。末尾多留一个 DWORD，保证结构不小于系统实际的 MSG，GetMessage 不会写越界。</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Msg
    {
        public IntPtr Hwnd;
        public uint Message;
        public IntPtr WParam;
        public IntPtr LParam;
        public uint Time;
        public int PtX;
        public int PtY;
        public uint LPrivate;
    }

    /// <summary>唤醒消息：PostThreadMessage 用它让阻塞在 GetMessage 的泵回来排空命令队列。</summary>
    public const uint WmAppHookCommand = 0x8001;   // WM_APP + 1
    public const uint PmNoremove = 0x0000;

    [DllImport("user32.dll", SetLastError = true)]
    public static extern int GetMessage(out Msg lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    public static extern bool PeekMessage(out Msg lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

    [DllImport("user32.dll")]
    public static extern bool TranslateMessage(ref Msg lpMsg);

    [DllImport("user32.dll")]
    public static extern IntPtr DispatchMessage(ref Msg lpMsg);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool PostThreadMessage(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern void PostQuitMessage(int nExitCode);

    // —— MCI（相机快门音，P7-g）——
    // 照上游 camerashuttersound.cpp：用 MCI 播随包 mp3，open 一个别名 → play → 几秒后 close。
    // 导出名是 mciSendStringW（上游也是直接调这个），必须写 EntryPoint：.NET 不会替它补 W。
    [DllImport("winmm.dll", EntryPoint = "mciSendStringW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    public static extern int MciSendString(string command, StringBuilder? buffer, int bufferSize, IntPtr hwnd);

    // —— 计时粒度（录屏抓帧）——
    // 系统默认计时粒度 15.6 ms：60fps 每帧 16.7 ms 的预算里只要剩 12 ms 要 Sleep，
    // 就会被拖成 15.6 ms（实测正好把 1080p60 卡在 50fps）。录制期间降到 1 ms，退出时还原。
    [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod", ExactSpelling = true)]
    public static extern uint TimeBeginPeriod(uint milliseconds);

    [DllImport("winmm.dll", EntryPoint = "timeEndPeriod", ExactSpelling = true)]
    public static extern uint TimeEndPeriod(uint milliseconds);

    // —— 拖文件进窗口（提权进程）——
    // WPF 的 AllowDrop 走 OLE，UIPI 会拦住「低完整性 → 高完整性」的拖放，所以
    // requireAdministrator 下从资源管理器拖过来的文件永远收不到。老式 WM_DROPFILES 是窗口消息，
    // 用 ChangeWindowMessageFilterEx 放行就能穿过 UIPI；shell 传文件列表还要 WM_COPYGLOBALDATA。
    public const uint WmDropFiles = 0x0233;
    public const uint WmCopyData = 0x004A;
    public const uint WmCopyGlobalData = 0x0049;
    public const uint WmNcHitTest = 0x0084;
    public const int MsgfltAllow = 1;

    /// <summary><c>WS_EX_ACCEPTFILES</c>：窗口声明接受拖入的文件（Explorer 据此走 WM_DROPFILES）。</summary>
    public const long WsExAcceptFiles = 0x00000010;

    [DllImport("shell32.dll")]
    public static extern void DragAcceptFiles(IntPtr hwnd, bool accept);

    [DllImport("shell32.dll", EntryPoint = "DragQueryFileW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    public static extern uint DragQueryFile(IntPtr hDrop, uint fileIndex, StringBuilder? buffer, uint bufferSize);

    [DllImport("shell32.dll")]
    public static extern void DragFinish(IntPtr hDrop);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool ChangeWindowMessageFilterEx(IntPtr hwnd, uint message, int action, IntPtr changeFilterStruct);
}