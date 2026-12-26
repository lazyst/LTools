using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace ShareSmoke;

/// <summary>
/// 界面宿主（<c>UiHost.exe</c>）的冒烟段：它是**普通权限**进程，从资源管理器拖文件进来要能落进共享区。
/// </summary>
/// <remarks>
/// 助手自己按 exe 位置解析数据根（仓库根），而冒烟进程的数据根在别处，所以这里不调
/// <c>UiHostProcess</c>，直接往 <c>&lt;仓库&gt;/ui-host/intent.txt</c> 写意图——和主程序做的是同一件事。
/// 拖放会往真实清单里加一条，跑完把 <c>items.json</c> 原样还原。
/// <para>
/// 拉起方式优先走**产品自己的那条路**（<c>LTools.Native.ShellToken</c>：复制 Explorer 的令牌），
/// 并断言它不会把资源管理器叫到前台——用户报过「第一次打开共享，资源管理器跳出来了」。
/// 冒烟不是提权运行时 <c>ShellToken</c> 起不来，退回 <c>explorer.exe &lt;exe&gt;</c>，那条断言就跳过。
/// </para>
/// </remarks>
internal static class UiHostSmoke
{
    public static void Run(Action<bool, string> check, string repo)
    {
        string exe = Path.Combine(repo, "bin", "Debug", "net10.0-windows10.0.19041.0", "UiHost.exe");
        string intentPath = Path.Combine(repo, "ui-host", "intent.txt");
        string itemsPath = Path.Combine(repo, "share", "items.json");
        string receivedPath = Path.Combine(repo, "share", "received.json");
        byte[]? backup = File.Exists(itemsPath) ? File.ReadAllBytes(itemsPath) : null;
        byte[]? receivedBackup = File.Exists(receivedPath) ? File.ReadAllBytes(receivedPath) : null;
        string temp = Path.Combine(Path.GetTempPath(), "ltools-helper-smoke");

        Directory.CreateDirectory(Path.GetDirectoryName(intentPath)!);
        Directory.CreateDirectory(temp);

        check(File.Exists(exe), "UiHost.exe 和 LTools.exe 在同一个目录");
        if (!File.Exists(exe)) return;

        try
        {
            foreach (var stale in Process.GetProcessesByName("UiHost")) stale.Kill();
            WriteIntent(intentPath, "show");

            int cabinetsBefore = CabinetWindows();
            IntPtr foregroundBefore = GetForegroundWindow();

            bool viaToken = Process.GetProcessesByName("UiHost").Length == 0 && TryLaunchViaShellToken(exe);

            if (Process.GetProcessesByName("UiHost").Length == 0)
            {
                // 老办法（会把资源管理器叫到前台）：冒烟不是提权 / 复制令牌失败时的兜底。
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{exe}\"") { UseShellExecute = true });
            }

            IntPtr hwnd = DragSmoke.WaitProcessWindow("UiHost", 12000);
            check(hwnd != IntPtr.Zero, "拉起宿主，窗口出来了");
            if (hwnd == IntPtr.Zero) return;

            check(DragSmoke.ElevationOf(hwnd) == 0, "助手跑在普通权限下（拖放能成立的前提）");

            // DPI 感知必须与执行器一致：面板 / 提示 / 悬浮都在宿主里渲染，System DPI Aware 会让缩放变化后整套界面用旧比例。
            uint hostPid = 0;
            GetWindowThreadProcessId(hwnd, out hostPid);
            check(AwarenessOf((int)hostPid) == 2, "宿主进程是 PerMonitor DPI 感知（GetProcessDpiAwareness=2）");

            // 复制令牌那条路不该碰资源管理器的窗口（有一条走 explorer 时这条不成立，跳过）。
            if (viaToken)
            {
                IntPtr foregroundAfter = GetForegroundWindow();
                bool explorerRaised = IsCabinet(foregroundAfter) && foregroundAfter != foregroundBefore;
                check(CabinetWindows() == cabinetsBefore && !explorerRaised,
                    "拉起宿主没有唤醒资源管理器窗口（前台还在原来的窗口上）");
            }

            DragSmoke.ParkRight(hwnd);
            DragSmoke.DragFileInto(check, temp, hwnd, "宿主拖我.txt");

            check(ItemsContain(itemsPath, "宿主拖我.txt"), "真资源管理器拖进宿主窗口：文件进了共享区");

            // 新窗口：两个页签、视角文案、本机昵称与打开接收目录入口都还在（跨进程 UiHost）。
            // 关掉共享窗不该把宿主带走：面板 / 截图 / 速记 / 设置都住在它里面
            // （用户报过：从面板打开局域网共享，关掉之后所有窗口都打不开）。
            IntPtr share = WaitWindow("局域网共享", 6000);
            check(share != IntPtr.Zero, "共享窗口找得到");
            if (share != IntPtr.Zero)
            {
                check(FindNode(share, "收发") && FindNode(share, "设置"),
                    "宿主共享窗有「收发」「设置」两个页签");
                check(FindNode(share, "发送") && FindNode(share, "接收"),
                    "宿主共享窗是主机端视角：发送 / 接收");
                check(FindNode(share, "主机：") || FindNode(share, "主机"),
                    "宿主共享窗显示主机临时昵称");
                check(FindNode(share, "打开接收目录"),
                    "宿主共享窗有「打开接收目录」入口");
                check(FindNode(share, "传输"),
                    "宿主共享窗有「传输」卡片");

                PostMessage(share, WmClose, IntPtr.Zero, IntPtr.Zero);
                for (int i = 0; i < 30 && IsWindowVisible(share); i++) Thread.Sleep(100);

                check(Process.GetProcessesByName("UiHost").Length > 0, "关掉共享窗之后宿主没有退出");

                WriteIntent(intentPath, "show");
                IntPtr again = WaitWindow("局域网共享", 8000);
                check(again != IntPtr.Zero, "关掉之后还能再打开共享窗");
            }
        }
        finally
        {
            WriteIntent(intentPath, "stop");
            for (int i = 0; i < 24 && Process.GetProcessesByName("UiHost").Length > 0; i++) Thread.Sleep(150);
            foreach (var leftover in Process.GetProcessesByName("UiHost"))
            {
                try { leftover.Kill(); } catch { /* 已经退了 */ }
            }

            try
            {
                if (backup != null) File.WriteAllBytes(itemsPath, backup);
                else if (File.Exists(itemsPath)) File.Delete(itemsPath);
                if (receivedBackup != null) File.WriteAllBytes(receivedPath, receivedBackup);
                else if (File.Exists(receivedPath)) File.Delete(receivedPath);
            }
            catch { /* 还原失败不该让整段变红 */ }
        }
    }

    /// <summary>UIA 快照里有没有名字含 <paramref name="part"/> 的节点（产品的 ControlTargets，反射调）。</summary>
    private static bool FindNode(IntPtr hwnd, string part)
    {
        try
        {
            Type targets = typeof(LTools.Core.Share.ShareOptions).Assembly
                .GetType("LTools.Features.ControlTargets", true)!;
            object tree = targets.GetMethod("Snapshot")!.Invoke(null, new object[] { hwnd, 14, 1200 })!;
            var nodes = (System.Collections.IEnumerable)tree.GetType().GetProperty("Nodes")!.GetValue(tree)!;
            foreach (object node in nodes)
            {
                if (node.GetType().GetProperty("Name")?.GetValue(node) is string name
                    && name.Contains(part, StringComparison.Ordinal)) return true;
            }
        }
        catch
        {
            // UIA 偶发失败不让冒烟抛异常
        }
        return false;
    }

    /// <summary>等一个标题包含 <paramref name="titlePart"/> 的可见顶层窗口。</summary>
    private static IntPtr WaitWindow(string titlePart, int timeoutMs)
    {
        IntPtr found = IntPtr.Zero;
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);

        while (DateTime.UtcNow < deadline)
        {
            EnumWindows((hwnd, _) =>
            {
                if (!IsWindowVisible(hwnd)) return true;

                var title = new StringBuilder(256);
                GetWindowTextW(hwnd, title, title.Capacity);
                if (!title.ToString().Contains(titlePart, StringComparison.Ordinal)) return true;

                found = hwnd;
                return false;
            }, IntPtr.Zero);

            if (found != IntPtr.Zero) return found;
            Thread.Sleep(150);
        }

        return found;
    }

    /// <summary>走产品那条路拉起宿主（复制 Explorer 的令牌）；不是提权进程时返回 false。</summary>
    private static bool TryLaunchViaShellToken(string exe)
    {
        try
        {
            Type? type = typeof(LTools.Features.ActionDto).Assembly.GetType("LTools.Native.ShellToken");
            MethodInfo? start = type?.GetMethod("Start", BindingFlags.Public | BindingFlags.Static);
            if (start == null) return false;
            return start.Invoke(null, new object[] { exe }) is true;
        }
        catch
        {
            return false;
        }
    }

    private static int CabinetWindows()
    {
        int count = 0;
        EnumWindows((h, _) =>
        {
            if (IsWindowVisible(h) && IsCabinet(h)) count++;
            return true;
        }, IntPtr.Zero);
        return count;
    }

    private static bool IsCabinet(IntPtr hwnd)
    {
        var name = new StringBuilder(64);
        GetClassNameW(hwnd, name, name.Capacity);
        return name.ToString() == "CabinetWClass";
    }

    private delegate bool EnumProc(IntPtr hwnd, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumProc callback, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr hwnd, StringBuilder text, int size);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hwnd, StringBuilder text, int size);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hwnd);

    private const uint WmClose = 0x0010;

    /// <summary>只读查询进程 DPI 感知：0 Unaware / 1 System / 2 PerMonitor；失败 -1。</summary>
    private static int AwarenessOf(int pid)
    {
        IntPtr h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (h == IntPtr.Zero) return -1;
        try { return GetProcessDpiAwareness(h, out int v) == 0 ? v : -1; }
        finally { CloseHandle(h); }
    }

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    [DllImport("shcore.dll")]
    private static extern int GetProcessDpiAwareness(IntPtr process, out int awareness);

    [DllImport("kernel32.dll")]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    private static void WriteIntent(string path, string intent)
    {
        string temp = path + ".tmp";
        File.WriteAllText(temp, intent);
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>清单里有没有这个名字（按 JSON 解析，别拿原文字符串比——中文会被转义成 \uXXXX）。</summary>
    private static bool ItemsContain(string path, string name)
    {
        try
        {
            if (!File.Exists(path)) return false;

            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                foreach (string key in new[] { "name", "Name" })
                {
                    if (item.TryGetProperty(key, out var value) && value.GetString() == name) return true;
                }
            }
        }
        catch
        {
            // 读不到就当没有（断言会红，原因写在消息里）
        }

        return false;
    }
}
