using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using LTools.Core;
using Microsoft.Win32;

namespace LTools.Features.Browser;

/// <summary>安装结果。</summary>
internal sealed record BrowserInstallResult(
    string ExtensionDir,
    string NativeHostDir,
    string HostExe,
    IReadOnlyList<string> Registered,
    IReadOnlyList<string> Warnings);

/// <summary>安装状态。</summary>
internal sealed record BrowserInstallStatus(
    bool ExtensionInstalled,
    string ExtensionDir,
    string ExtensionVersion,
    IReadOnlyList<string> Registered,
    IReadOnlyList<BrowserHostInfo> Hosts);

/// <summary>启动时刷新浏览器宿主副本的结果。</summary>
internal sealed record BrowserHostRefreshResult(
    string HostExe,
    string Version,
    bool Copied,
    bool ManifestsUpdated,
    IReadOnlyList<string> Warnings);

/// <summary>
/// 随包扩展的安装器：复制扩展、写 Native Host manifest、写 HKCU 注册表、打开目录。
/// </summary>
/// <remarks>
/// 只写 HKCU，不需要管理员。扩展本身由用户在浏览器扩展页「加载已解压的扩展程序」，
/// 这里不碰浏览器的扩展目录（那是浏览器自己的数据库）。
/// </remarks>
internal sealed class BrowserInstaller
{
    private static readonly (string Browser, string SubKey)[] RegistryKeys =
    {
        ("chrome", @"Software\Google\Chrome\NativeMessagingHosts\" + BrowserProtocol.NativeHostName),
        ("edge", @"Software\Microsoft\Edge\NativeMessagingHosts\" + BrowserProtocol.NativeHostName),
        ("brave", @"Software\BraveSoftware\Brave-Browser\NativeMessagingHosts\" + BrowserProtocol.NativeHostName),
        ("vivaldi", @"Software\Vivaldi\NativeMessagingHosts\" + BrowserProtocol.NativeHostName),
        ("chromium", @"Software\Chromium\NativeMessagingHosts\" + BrowserProtocol.NativeHostName),
        ("firefox", @"Software\Mozilla\NativeMessagingHosts\" + BrowserProtocol.NativeHostName),
    };

    private readonly string _dataRoot;
    private readonly string _appDir;
    private readonly string _hostRoot;
    private readonly string? _hostVersion;

    public BrowserInstaller(string? dataRoot = null, string? appDir = null,
        string? hostRoot = null, string? hostVersion = null)
    {
        _dataRoot = dataRoot ?? AppPaths.DataRoot;
        _appDir = appDir ?? AppPaths.AppDirectory;
        _hostRoot = hostRoot ?? BrowserHostDeployer.DefaultHostRoot;
        _hostVersion = hostVersion;
    }

    public string ExtensionDir => Path.Combine(_dataRoot, "browser", "extension");

    public string FirefoxExtensionDir => Path.Combine(_dataRoot, "browser", "extension-firefox");

    public string NativeHostDir => Path.Combine(_dataRoot, "browser", "native-host");

    public string HostRootDir => Path.GetFullPath(_hostRoot);

    internal string HostDeployLockPath =>
        Path.TrimEndingDirectorySeparator(HostRootDir) + ".lock";

    public string HostVersion => CreateDeployer().Version;

    public string HostExe => CreateDeployer().HostExe;

    private BrowserHostDeployer CreateDeployer() =>
        new(_appDir, _hostRoot, _hostVersion);

    /// <summary>启动后台刷新入口：任何失败只记日志，绝不抛回启动路径。</summary>
    public static void RefreshHostAtStartup() => RefreshHostAtStartup(new BrowserInstaller());

    internal static void RefreshHostAtStartup(BrowserInstaller installer)
    {
        try
        {
            BrowserHostRefreshResult refresh = installer.EnsureHost();
            if (refresh.Copied)
                AppLog.Info("Browser", $"浏览器宿主副本已刷新到 {refresh.Version}：{refresh.HostExe}");
            else if (refresh.ManifestsUpdated)
                AppLog.Info("Browser", "浏览器 Native Host manifest 已指向宿主副本：" + refresh.HostExe);
            foreach (string warning in refresh.Warnings)
                AppLog.Warn("Browser", warning);
        }
        catch (Exception ex)
        {
            // 刷新失败不能拦住启动；已有 manifest 不动，下次启动或点「安装 / 修复扩展」再试。
            AppLog.Warn("Browser", "刷新浏览器宿主副本失败：" + ex.Message);
        }
    }

    /// <summary>
    /// 浏览器宿主部署锁：后台刷新与界面进程里的「安装 / 修复扩展」「卸载」互斥，
    /// 用共享目录旁的锁文件实现（跨 LTools.exe / UiHost.exe 两个进程，同进程同样排队）。
    /// </summary>
    private IDisposable AcquireHostDeployLock()
    {
        string lockPath = HostDeployLockPath;
        string? dir = Path.GetDirectoryName(lockPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
        while (true)
        {
            try
            {
                var stream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite,
                    FileShare.None, bufferSize: 1, FileOptions.None);
                return new HostDeployFileLock(stream);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (DateTime.UtcNow >= deadline)
                    throw new TimeoutException("等待浏览器宿主部署锁超时：" + lockPath, ex);
                Thread.Sleep(40);
            }
        }
    }

    private sealed class HostDeployFileLock(FileStream stream) : IDisposable
    {
        public void Dispose()
        {
            try { stream.Dispose(); } catch { /* 释放在即 */ }
        }
    }

    public BrowserInstallResult Install(bool writeRegistry = true)
    {
        string source = FindExtensionSource()
            ?? throw new InvalidOperationException("发布包里找不到 browser-extension 目录");
        CopyDirectory(source, ExtensionDir);
        WriteFirefoxExtension(source);

        using (AcquireHostDeployLock())
        {
            BrowserHostDeployer deployer = CreateDeployer();
            BrowserHostDeployResult deploy = deployer.EnsureCurrent();
            var warnings = new List<string>(deploy.Warnings);
            string hostExe = deploy.HostExe;
            if (File.Exists(hostExe))
                WriteHostConfig(deploy.HostDir);

            Dictionary<string, string> manifests = WriteNativeHostManifests(hostExe);
            IReadOnlyList<string> registered = writeRegistry
                ? Register(manifests, warnings)
                : Array.Empty<string>();

            return new BrowserInstallResult(
                ExtensionDir,
                NativeHostDir,
                hostExe,
                registered,
                warnings);
        }
    }

    /// <summary>
    /// 启动时刷新已安装的浏览器宿主副本：版本变了就复制新副本、覆盖现有 manifest 指向它，
    /// 并尽力清掉旧版本目录。没装过浏览器桥（没有任何 manifest）时什么都不做。
    /// </summary>
    public BrowserHostRefreshResult EnsureHost()
    {
        BrowserHostDeployer deployer = CreateDeployer();
        string version = deployer.Version;
        if (!HasNativeHostManifests())
            return new BrowserHostRefreshResult(deployer.HostExe, version, false, false,
                Array.Empty<string>());

        using (AcquireHostDeployLock())
        {
            // 等锁期间可能被卸载 / 安装改写，持锁后再确认一次。
            if (!HasNativeHostManifests())
                return new BrowserHostRefreshResult(deployer.HostExe, version, false, false,
                    Array.Empty<string>());

            BrowserHostDeployResult deploy = deployer.EnsureCurrent();
            var warnings = new List<string>(deploy.Warnings);
            bool manifestsUpdated = false;
            if (File.Exists(deploy.HostExe))
            {
                bool configWritten = true;
                try
                {
                    WriteHostConfig(deploy.HostDir);
                }
                catch (Exception ex)
                {
                    configWritten = false;
                    warnings.Add("写 browser-host.json 失败：" + ex.Message);
                }

                // 配置没写成功就不碰现有 manifest，避免把浏览器指到一个跑不起来的副本。
                if (configWritten)
                    manifestsUpdated = RefreshNativeHostManifests(deploy.HostExe, warnings);
            }

            return new BrowserHostRefreshResult(
                deploy.HostExe,
                deploy.Version,
                deploy.Copied,
                manifestsUpdated,
                warnings);
        }
    }

    private bool HasNativeHostManifests()
    {
        string manifestDir = NativeHostDir;
        if (!Directory.Exists(manifestDir)) return false;
        foreach ((string browser, string _) in RegistryKeys)
        {
            if (File.Exists(Path.Combine(manifestDir, browser + ".json"))) return true;
        }

        return false;
    }

    public BrowserInstallStatus Status()
    {
        var registered = new List<string>();
        foreach ((string browser, string subKey) in RegistryKeys)
        {
            string expected = Path.GetFullPath(Path.Combine(NativeHostDir, browser + ".json"));
            try
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(subKey);
                // 只认指向本数据根 manifest 的注册：别的副本（旧版本 / 另一个数据根）算「需要修复」，
                // 也让自测在装过浏览器桥的开发机上仍然确定。
                if (key?.GetValue(null) is string manifest
                    && File.Exists(manifest)
                    && string.Equals(Path.GetFullPath(manifest), expected,
                        StringComparison.OrdinalIgnoreCase))
                {
                    registered.Add(browser);
                }
            }
            catch
            {
                // 单个浏览器读失败不影响其它项。
            }
        }

        string manifestPath = Path.Combine(ExtensionDir, "manifest.json");
        bool installed = File.Exists(manifestPath);
        string hostsDir = Path.Combine(_dataRoot, "browser", "hosts");
        return new BrowserInstallStatus(
            installed,
            ExtensionDir,
            installed ? ReadVersion(manifestPath) : "",
            registered,
            BrowserHostRegistry.Scan(hostsDir));
    }

    private static string ReadVersion(string manifestPath)
    {
        try
        {
            return JsonNode.Parse(File.ReadAllText(manifestPath))?["version"]?.GetValue<string>() ?? "";
        }
        catch
        {
            return "";
        }
    }

    public void Uninstall(bool deleteExtension = false, bool deleteRegistry = true)
    {
        using (AcquireHostDeployLock())
            UninstallCore(deleteExtension, deleteRegistry);
    }

    private void UninstallCore(bool deleteExtension, bool deleteRegistry)
    {
        if (deleteRegistry)
        {
            foreach ((string _, string subKey) in RegistryKeys)
            {
                try
                {
                    using RegistryKey? key = Registry.CurrentUser.OpenSubKey(subKey, writable: true);
                    key?.DeleteValue("", throwOnMissingValue: false);
                    Registry.CurrentUser.DeleteSubKey(subKey, throwOnMissingSubKey: false);
                }
                catch
                {
                    // 没权限 / 键不存在都当作已清理。
                }
            }
        }

        try
        {
            Directory.Delete(NativeHostDir, recursive: true);
        }
        catch
        {
            // 目录不存在 / 被占用都当作已清理。
        }

        // 外置宿主副本也尽力清理：正在被浏览器连着用的删不掉就留着，不报错。
        try
        {
            string hostRoot = HostRootDir;
            if (Directory.Exists(hostRoot))
            {
                foreach (string dir in Directory.EnumerateDirectories(hostRoot))
                {
                    try { Directory.Delete(dir, recursive: true); } catch { /* 被占用 */ }
                }

                if (Directory.GetFileSystemEntries(hostRoot).Length == 0)
                    try { Directory.Delete(hostRoot); } catch { /* 被占用 */ }
            }
        }
        catch
        {
            // 根目录不存在 / 读不了都当作已清理。
        }

        if (deleteExtension)
        {
            try { Directory.Delete(ExtensionDir, recursive: true); } catch { /* 已被浏览器占用 */ }
            try { Directory.Delete(FirefoxExtensionDir, recursive: true); } catch { /* 已被浏览器占用 */ }
        }
    }

    public bool OpenExtensionFolder()
    {
        try
        {
            Directory.CreateDirectory(ExtensionDir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{ExtensionDir}\"")
            {
                UseShellExecute = true,
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>尝试打开浏览器的扩展页；打不开时返回 false，调用方复制地址提示。</summary>
    public static bool OpenExtensionsPage(string browser)
    {
        string? exe = FindBrowserExe(browser);
        if (exe == null) return false;

        try
        {
            string target = string.Equals(browser, "firefox", StringComparison.OrdinalIgnoreCase)
                ? "about:debugging#/runtime/this-firefox"
                : "chrome://extensions";
            Process.Start(new ProcessStartInfo(exe, target)
            {
                UseShellExecute = true,
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    private string? FindExtensionSource()
    {
        var candidates = new[]
        {
            Path.Combine(_appDir, BrowserProtocol.ExtensionFolder),
            Path.Combine(AppPaths.RepoRoot, BrowserProtocol.ExtensionFolder),
        };

        foreach (string candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (File.Exists(Path.Combine(candidate, "manifest.json"))) return candidate;
        }

        return null;
    }

    private void WriteFirefoxExtension(string source)
    {
        CopyDirectory(source, FirefoxExtensionDir);
        string manifestPath = Path.Combine(FirefoxExtensionDir, "manifest.json");

        JsonObject manifest = JsonNode.Parse(File.ReadAllText(manifestPath)) as JsonObject
            ?? throw new InvalidOperationException("扩展 manifest.json 不是对象");
        manifest.Remove("key");
        manifest["background"] = new JsonObject
        {
            ["scripts"] = new JsonArray(JsonValue.Create("background.js")),
        };
        manifest["browser_specific_settings"] = new JsonObject
        {
            ["gecko"] = new JsonObject
            {
                ["id"] = BrowserProtocol.FirefoxExtensionId,
                ["strict_min_version"] = "128.0",
            },
        };

        if (manifest["permissions"] is JsonArray permissions)
        {
            for (int i = permissions.Count - 1; i >= 0; i--)
            {
                string? permission = permissions[i]?.GetValue<string>();
                // Firefox 没有 chrome.debugger API；带上未知权限会直接装不上。
                if (permission is "identity.email" or "debugger")
                    permissions.RemoveAt(i);
            }
        }

        File.WriteAllText(manifestPath, manifest.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true,
        }));
    }

    private void WriteHostConfig(string hostDir)
    {
        Directory.CreateDirectory(hostDir);
        var node = new JsonObject { ["dataRoot"] = _dataRoot };
        string json = node.ToJsonString();
        string path = Path.Combine(hostDir, BrowserProtocol.HostConfigFile);
        if (File.Exists(path))
        {
            try
            {
                if (File.ReadAllText(path) == json) return;
            }
            catch
            {
                // 读不了就当内容不一致，下面覆盖。
            }
        }

        File.WriteAllText(path, json);
    }

    private static string BuildNativeHostManifest(string browser, string hostExe)
    {
        var node = new JsonObject
        {
            ["name"] = BrowserProtocol.NativeHostName,
            ["description"] = "LTools 浏览器桥",
            ["path"] = hostExe,
            ["type"] = "stdio",
        };

        if (browser == "firefox")
        {
            node["allowed_extensions"] = new JsonArray(
                JsonValue.Create(BrowserProtocol.FirefoxExtensionId));
        }
        else
        {
            node["allowed_origins"] = new JsonArray(
                JsonValue.Create("chrome-extension://" + BrowserProtocol.ExtensionId + "/"));
        }

        return node.ToJsonString();
    }

    private Dictionary<string, string> WriteNativeHostManifests(string hostExe)
    {
        string manifestDir = NativeHostDir;
        Directory.CreateDirectory(manifestDir);

        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach ((string browser, string _) in RegistryKeys)
        {
            string path = Path.Combine(manifestDir, browser + ".json");
            File.WriteAllText(path, BuildNativeHostManifest(browser, hostExe));
            result[browser] = path;
        }

        return result;
    }

    /// <summary>只覆盖已经存在的 manifest（升级后把旧安装目录路径改成副本路径），不新建第二份。</summary>
    private bool RefreshNativeHostManifests(string hostExe, List<string> warnings)
    {
        string manifestDir = NativeHostDir;
        if (!Directory.Exists(manifestDir)) return false;

        bool updated = false;
        foreach ((string browser, string _) in RegistryKeys)
        {
            string path = Path.Combine(manifestDir, browser + ".json");
            if (!File.Exists(path)) continue;

            try
            {
                string json = BuildNativeHostManifest(browser, hostExe);
                if (string.Equals(File.ReadAllText(path), json, StringComparison.Ordinal)) continue;
                File.WriteAllText(path, json);
                updated = true;
            }
            catch (Exception ex)
            {
                warnings.Add(browser + " manifest 刷新失败：" + ex.Message);
            }
        }

        return updated;
    }

    private static IReadOnlyList<string> Register(
        IReadOnlyDictionary<string, string> manifests, List<string> warnings)
    {
        var registered = new List<string>();
        foreach ((string browser, string subKey) in RegistryKeys)
        {
            if (!manifests.TryGetValue(browser, out string? manifest)) continue;

            try
            {
                using RegistryKey? key = Registry.CurrentUser.CreateSubKey(subKey);
                if (key == null)
                {
                    warnings.Add(browser + "：注册表键创建失败");
                    continue;
                }

                key.SetValue(null, manifest);
                registered.Add(browser);
            }
            catch (Exception ex)
            {
                warnings.Add(browser + " 注册失败：" + ex.Message);
            }
        }

        return registered;
    }

    private static void CopyDirectory(string source, string target)
    {
        string fullSource = Path.GetFullPath(source);
        string fullTarget = Path.GetFullPath(target);
        if (string.Equals(fullSource, fullTarget, StringComparison.OrdinalIgnoreCase)) return;

        // 先复制到同级临时目录，成功后再整体换名：中途失败（文件被占用 / 磁盘满）
        // 不会把用户正在加载的扩展删成半套。
        string suffix = ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        string staging = fullTarget + suffix;
        try
        {
            Directory.CreateDirectory(staging);
            foreach (string dir in Directory.GetDirectories(fullSource, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(fullSource, dir);
                Directory.CreateDirectory(Path.Combine(staging, relative));
            }

            foreach (string file in Directory.GetFiles(fullSource, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(fullSource, file);
                File.Copy(file, Path.Combine(staging, relative), true);
            }

            if (!Directory.Exists(fullTarget))
            {
                Directory.Move(staging, fullTarget);
                return;
            }

            string backup = fullTarget + ".old-" + Guid.NewGuid().ToString("N")[..8];
            Directory.Move(fullTarget, backup);
            try
            {
                Directory.Move(staging, fullTarget);
            }
            catch
            {
                // 新目录换不上去：把旧目录放回来，别让浏览器扩展直接失效。
                try { Directory.Move(backup, fullTarget); } catch { /* 尽力 */ }
                throw;
            }

            try { Directory.Delete(backup, recursive: true); } catch { /* 被占用，下次覆盖 */ }
        }
        finally
        {
            if (Directory.Exists(staging))
            {
                try { Directory.Delete(staging, recursive: true); } catch { /* 清理失败不覆盖原始错误 */ }
            }
        }
    }

    private static string? FindBrowserExe(string browser)
    {
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        string[] candidates = (browser ?? "").Trim().ToLowerInvariant() switch
        {
            "edge" => new[]
            {
                Path.Combine(programFilesX86, "Microsoft", "Edge", "Application", "msedge.exe"),
                Path.Combine(programFiles, "Microsoft", "Edge", "Application", "msedge.exe"),
            },
            "brave" => new[]
            {
                Path.Combine(programFiles, "BraveSoftware", "Brave-Browser", "Application", "brave.exe"),
                Path.Combine(programFilesX86, "BraveSoftware", "Brave-Browser", "Application", "brave.exe"),
                Path.Combine(localAppData, "BraveSoftware", "Brave-Browser", "Application", "brave.exe"),
            },
            "vivaldi" => new[]
            {
                Path.Combine(programFiles, "Vivaldi", "Application", "vivaldi.exe"),
                Path.Combine(programFilesX86, "Vivaldi", "Application", "vivaldi.exe"),
                Path.Combine(localAppData, "Vivaldi", "Application", "vivaldi.exe"),
            },
            "firefox" => new[]
            {
                Path.Combine(programFiles, "Mozilla Firefox", "firefox.exe"),
                Path.Combine(programFilesX86, "Mozilla Firefox", "firefox.exe"),
                Path.Combine(localAppData, "Mozilla Firefox", "firefox.exe"),
            },
            _ => new[]
            {
                Path.Combine(programFiles, "Google", "Chrome", "Application", "chrome.exe"),
                Path.Combine(programFilesX86, "Google", "Chrome", "Application", "chrome.exe"),
                // Chrome 默认是按用户安装：Program Files 里常常根本没有。
                Path.Combine(localAppData, "Google", "Chrome", "Application", "chrome.exe"),
            },
        };

        return candidates.FirstOrDefault(File.Exists);
    }
}
