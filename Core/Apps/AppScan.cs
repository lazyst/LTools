using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

namespace LTools.Core.Apps;

/// <summary>
/// 把系统里「能启动的东西」收成候选列表：开始菜单（含商店应用）、桌面快捷方式、注册表 App Paths。
/// </summary>
/// <remarks>
/// <para>
/// 开始菜单用 <c>shell:AppsFolder</c> 一次枚举：它同时覆盖 Win32 与 UWP / 打包应用，
/// 名字还是系统本地化过的那份（就是开始菜单里看到的名字）。Win32 条目的
/// <c>Path</c> 是 exe 路径，UWP / 打包条目是 AUMID（启动时交给 <c>shell:AppsFolder</c>）。
/// </para>
/// <para>
/// 桌面快捷方式与 App Paths 补上「没在开始菜单里出现」的绿色软件 / 命令行工具。
/// 扫描只在后台 STA 线程跑（COM 要求），结果由 <see cref="AppCatalog"/> 过滤去重后缓存。
/// </para>
/// </remarks>
internal static class AppScan
{
    public static IReadOnlyList<AppCandidate> Collect() => OnSta(CollectCore);

    internal static IReadOnlyList<AppCandidate> CollectCore()
    {
        var list = new List<AppCandidate>();
        Add(list, "shell:AppsFolder", AppsFolder);
        Add(list, "桌面快捷方式", DesktopShortcuts);
        Add(list, "注册表 App Paths", RegistryAppPaths);
        return list;
    }

    private static void Add(List<AppCandidate> list, string what, Func<IEnumerable<AppCandidate>> source)
    {
        try { list.AddRange(source()); }
        catch (Exception ex) { AppLog.Warn("App", $"扫描{what}失败：{ex.Message}"); }
    }

    /// <summary>开始菜单 + 商店应用。</summary>
    private static List<AppCandidate> AppsFolder()
    {
        var list = new List<AppCandidate>();
        object? shellObject = null;
        object? folderObject = null;
        object? itemsObject = null;
        try
        {
            Type? type = Type.GetTypeFromProgID("Shell.Application");
            if (type == null) return list;

            shellObject = Activator.CreateInstance(type);
            if (shellObject == null) return list;

            dynamic shell = shellObject;
            folderObject = shell.NameSpace("shell:AppsFolder");
            if (folderObject == null) return list;

            dynamic folder = folderObject;
            itemsObject = folder.Items();
            if (itemsObject == null) return list;

            dynamic items = itemsObject;
            int count = (int)items.Count;
            for (int i = 0; i < count; i++)
            {
                try
                {
                    dynamic item = items.Item(i);
                    if (item == null) continue;
                    if ((bool)item.IsFolder) continue;

                    string name = ((string?)item.Name ?? "").Trim();
                    string path = ((string?)item.Path ?? "").Trim();
                    if (name.Length == 0 || path.Length == 0) continue;

                    list.Add(new AppCandidate(name, ShellPaths.Expand(path), "appsFolder"));
                }
                catch (Exception)
                {
                    // 单个条目坏了（有些 shell 扩展会抛）不影响整张表。
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("App", $"枚举 shell:AppsFolder 失败：{ex.Message}");
        }
        finally
        {
            Release(itemsObject);
            Release(folderObject);
            Release(shellObject);
        }

        return list;
    }

    /// <summary>桌面上的快捷方式（用户桌面 + 公共桌面）。</summary>
    private static List<AppCandidate> DesktopShortcuts()
    {
        var list = new List<AppCandidate>();
        foreach (Environment.SpecialFolder folder in new[]
                 {
                     Environment.SpecialFolder.Desktop,
                     Environment.SpecialFolder.CommonDesktopDirectory,
                 })
        {
            string? dir = Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;

            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(dir, "*.lnk", SearchOption.TopDirectoryOnly); }
            catch (Exception ex) { AppLog.Warn("App", $"枚举桌面快捷方式失败（{dir}）：{ex.Message}"); continue; }

            foreach (string lnk in files)
            {
                try
                {
                    string target = Shortcuts.ResolveTarget(lnk);
                    if (target.Length == 0) continue;
                    list.Add(new AppCandidate(Path.GetFileNameWithoutExtension(lnk), target, "desktop"));
                }
                catch (Exception ex)
                {
                    AppLog.Warn("App", $"读取桌面快捷方式失败（{lnk}）：{ex.Message}");
                }
            }
        }

        return list;
    }

    /// <summary>注册表 App Paths：命令行工具常在这里登记（32 / 64 位视图都看）。</summary>
    private static List<AppCandidate> RegistryAppPaths()
    {
        var list = new List<AppCandidate>();
        (RegistryHive Hive, RegistryView View)[] roots =
        {
            (RegistryHive.LocalMachine, RegistryView.Registry64),
            (RegistryHive.LocalMachine, RegistryView.Registry32),
            (RegistryHive.CurrentUser, RegistryView.Registry64),
            (RegistryHive.CurrentUser, RegistryView.Registry32),
        };

        foreach (var (hive, view) in roots)
        {
            try
            {
                using RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view);
                using RegistryKey? appPaths = baseKey.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths");
                if (appPaths == null) continue;

                foreach (string sub in appPaths.GetSubKeyNames())
                {
                    try
                    {
                        using RegistryKey? key = appPaths.OpenSubKey(sub);
                        if (key?.GetValue(null) is not string raw || raw.Trim().Length == 0) continue;

                        string exe = Environment.ExpandEnvironmentVariables(raw.Trim().Trim('"').Trim());
                        if (exe.Length == 0) continue;
                        list.Add(new AppCandidate(DisplayNameOf(exe, sub), exe, "appPaths"));
                    }
                    catch (Exception ex) when (ex is System.Security.SecurityException
                                                   or UnauthorizedAccessException or IOException)
                    {
                        // 单个键读不到就算了。
                    }
                }
            }
            catch (Exception ex) when (ex is System.Security.SecurityException
                                           or UnauthorizedAccessException or IOException)
            {
                AppLog.Warn("App", $"读注册表 App Paths 失败（{hive}/{view}）：{ex.Message}");
            }
        }

        return list;
    }

    /// <summary>优先用 exe 的「文件说明」（带空格、本地化），没有就用键名去扩展名。</summary>
    private static string DisplayNameOf(string exe, string registryKey)
    {
        try
        {
            FileVersionInfo info = FileVersionInfo.GetVersionInfo(exe);
            string? description = info.FileDescription?.Trim();
            if (!string.IsNullOrEmpty(description)) return description!;
        }
        catch { /* 读不到版本信息就用键名 */ }

        string name = Path.GetFileNameWithoutExtension(registryKey);
        return name.Length > 0 ? name : registryKey;
    }

    /// <summary>在后台 STA 线程里跑一次（Shell.Application / WScript.Shell 都是单元线程 COM）。</summary>
    private static T OnSta<T>(Func<T> work)
    {
        T result = default!;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { result = work(); }
            catch (Exception ex) { error = ex; }
        })
        {
            IsBackground = true,
            Name = "ltools-app-scan",
        };

        try { thread.SetApartmentState(ApartmentState.STA); }
        catch (PlatformNotSupportedException) { /* 非 Windows 兜底 */ }

        thread.Start();
        thread.Join();
        if (error != null) throw new InvalidOperationException("扫描应用列表失败", error);
        return result;
    }

    private static void Release(object? comObject)
    {
        if (comObject == null) return;
        try
        {
            if (Marshal.IsComObject(comObject)) Marshal.ReleaseComObject(comObject);
        }
        catch { /* 已释放 */ }
    }
}
