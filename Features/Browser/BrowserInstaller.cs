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

    public BrowserInstaller(string? dataRoot = null, string? appDir = null)
    {
        _dataRoot = dataRoot ?? AppPaths.DataRoot;
        _appDir = appDir ?? AppPaths.AppDirectory;
    }

    public string ExtensionDir => Path.Combine(_dataRoot, "browser", "extension");

    public string FirefoxExtensionDir => Path.Combine(_dataRoot, "browser", "extension-firefox");

    public string NativeHostDir => Path.Combine(_dataRoot, "browser", "native-host");

    public BrowserInstallResult Install(bool writeRegistry = true)
    {
        string source = FindExtensionSource()
            ?? throw new InvalidOperationException("发布包里找不到 browser-extension 目录");
        CopyDirectory(source, ExtensionDir);
        WriteFirefoxExtension(source);

        string hostExe = Path.Combine(_appDir, "LTools.BrowserHost.exe");
        var warnings = new List<string>();
        if (!File.Exists(hostExe))
            warnings.Add("找不到 LTools.BrowserHost.exe，扩展会连不上。请先完整构建 / 解压发布包。");

        WriteHostConfig();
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

    private void WriteHostConfig()
    {
        Directory.CreateDirectory(_appDir);
        var node = new JsonObject { ["dataRoot"] = _dataRoot };
        File.WriteAllText(Path.Combine(_appDir, BrowserProtocol.HostConfigFile), node.ToJsonString());
    }

    private Dictionary<string, string> WriteNativeHostManifests(string hostExe)
    {
        string manifestDir = Path.Combine(_dataRoot, "browser", "native-host");
        Directory.CreateDirectory(manifestDir);

        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string origin = "chrome-extension://" + BrowserProtocol.ExtensionId + "/";

        foreach ((string browser, string _) in RegistryKeys)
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
                node["allowed_origins"] = new JsonArray(JsonValue.Create(origin));
            }

            string path = Path.Combine(manifestDir, browser + ".json");
            File.WriteAllText(path, node.ToJsonString());
            result[browser] = path;
        }

        return result;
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
