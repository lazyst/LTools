using System.Diagnostics;
using System.Text.Json.Nodes;

namespace LTools.Features.Browser;

/// <summary>一次宿主副本部署的结果。</summary>
internal sealed record BrowserHostDeployResult(
    string RootDir,
    string Version,
    string HostDir,
    string HostExe,
    bool Copied,
    IReadOnlyList<string> Warnings);

/// <summary>
/// 把 <c>LTools.BrowserHost.exe</c> 及运行依赖复制到安装目录之外的版本化副本：
/// <c>%LOCALAPPDATA%\LTools\browser-host\&lt;版本&gt;\</c>。
/// </summary>
/// <remarks>
/// 浏览器通过 Native Host manifest 拉起的是这份副本，不是安装目录里的 exe，
/// 这样浏览器连着时也不会锁住安装目录，覆盖解压升级不会失败。
/// 目录名取宿主 exe 的版本（与主程序同一版本口径）；同版本已存在就不重复拷贝。
/// </remarks>
internal sealed class BrowserHostDeployer
{
    public const string HostExeName = "LTools.BrowserHost.exe";

    private readonly string _appDir;
    private readonly string _rootDir;
    private readonly string? _versionOverride;

    public BrowserHostDeployer(string appDir, string? hostRoot = null, string? version = null)
    {
        _appDir = Path.GetFullPath(appDir);
        _rootDir = Path.GetFullPath(hostRoot ?? DefaultHostRoot);
        _versionOverride = version;
    }

    /// <summary>外置副本根目录（安装目录之外，也不是用户数据根）。</summary>
    public static string DefaultHostRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LTools", "browser-host");

    public string RootDir => _rootDir;

    public string SourceHostExe => Path.Combine(_appDir, HostExeName);

    public string Version => _versionOverride ?? ResolveVersion(SourceHostExe);

    public string CurrentDir => Path.Combine(_rootDir, Version);

    public string HostExe => Path.Combine(CurrentDir, HostExeName);

    /// <summary>读宿主 exe 的版本（三段式）；读不到返回空串。</summary>
    public static string ReadHostVersion(string hostExe)
    {
        try
        {
            if (!File.Exists(hostExe)) return "";
            return NormalizeVersion(FileVersionInfo.GetVersionInfo(hostExe).FileVersion);
        }
        catch
        {
            return "";
        }
    }

    /// <summary>宿主版本：优先取宿主 exe 的版本，读不到（例如测试夹具）退回主程序程序集版本。</summary>
    public static string ResolveVersion(string hostExe)
    {
        string fromExe = ReadHostVersion(hostExe);
        if (fromExe.Length > 0) return fromExe;
        return typeof(BrowserHostDeployer).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    }

    /// <summary>把 "2.6.61.0" / "2.6.61+hash" 规整成 "2.6.61"；全零 / 无法识别返回空串。</summary>
    public static string NormalizeVersion(string? version)
    {
        if (string.IsNullOrWhiteSpace(version)) return "";
        string text = version.Trim();
        int cut = text.IndexOfAny(['+', ' ', '-']);
        if (cut >= 0) text = text[..cut];

        string[] parts = text.Split('.');
        if (parts.Length < 2) return "";
        var numbers = new List<int>(3);
        foreach (string part in parts.Take(3))
        {
            if (!int.TryParse(part, out int value) || value < 0) return "";
            numbers.Add(value);
        }

        while (numbers.Count < 3) numbers.Add(0);
        if (numbers.All(value => value == 0)) return "";
        return $"{numbers[0]}.{numbers[1]}.{numbers[2]}";
    }

    /// <summary>
    /// 确保当前版本的副本存在：不在就复制（先写到同级临时目录再整体改名）；
    /// 然后尽力清理其它版本目录，被占用就留着，不抛错、不阻塞。
    /// </summary>
    public BrowserHostDeployResult EnsureCurrent()
    {
        var warnings = new List<string>();
        string version = Version;
        string targetDir = Path.Combine(_rootDir, version);
        string targetExe = Path.Combine(targetDir, HostExeName);
        bool copied = false;

        if (!File.Exists(SourceHostExe))
        {
            if (!File.Exists(targetExe))
                warnings.Add("找不到 LTools.BrowserHost.exe，扩展会连不上。请先完整构建 / 解压发布包。");
        }
        else if (!File.Exists(targetExe))
        {
            try
            {
                Copy(currentDir: targetDir, warnings);
                copied = true;
            }
            catch (Exception ex)
            {
                warnings.Add("复制浏览器宿主副本失败：" + ex.Message);
            }
        }

        if (File.Exists(targetExe))
            CleanupOldVersions(version);

        return new BrowserHostDeployResult(_rootDir, version, targetDir, targetExe, copied, warnings);
    }

    /// <summary>尽力删除除 <paramref name="keepVersion"/> 以外的版本目录；锁定删不掉就留到下次。</summary>
    private void CleanupOldVersions(string keepVersion)
    {
        try
        {
            if (!Directory.Exists(_rootDir)) return;
            foreach (string dir in Directory.EnumerateDirectories(_rootDir))
            {
                string name = Path.GetFileName(dir);
                if (string.Equals(name, keepVersion, StringComparison.OrdinalIgnoreCase)) continue;
                try { Directory.Delete(dir, recursive: true); } catch { /* 正被浏览器连着用，下次再清 */ }
            }
        }
        catch
        {
            // 根目录读不了 / 没权限：不影响启动或安装。
        }
    }

    private void Copy(string currentDir, List<string> warnings)
    {
        Directory.CreateDirectory(_rootDir);
        string staging = currentDir + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            Directory.CreateDirectory(staging);

            List<string> files = CollectSourceFiles(warnings);
            foreach (string relative in files)
            {
                string source = Path.Combine(_appDir, relative);
                if (!File.Exists(source))
                {
                    warnings.Add("宿主依赖缺失：" + relative);
                    continue;
                }

                string destination = Path.Combine(staging, relative);
                string? parent = Path.GetDirectoryName(destination);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                File.Copy(source, destination, overwrite: true);
            }

            if (!File.Exists(Path.Combine(staging, HostExeName)))
                throw new FileNotFoundException("没有复制到 " + HostExeName);

            // 目标目录可能已被并发（另一进程）建好，或残留了一个不完整的目录。
            if (Directory.Exists(currentDir))
            {
                if (File.Exists(Path.Combine(currentDir, HostExeName)))
                    return;
                try { Directory.Delete(currentDir, recursive: true); } catch { /* 下面 Move 会报错 */ }
            }

            try
            {
                Directory.Move(staging, currentDir);
            }
            catch (IOException) when (File.Exists(Path.Combine(currentDir, HostExeName)))
            {
                // 另一进程刚复制完同一版本，用它的即可。
            }
        }
        finally
        {
            if (Directory.Exists(staging))
            {
                try { Directory.Delete(staging, recursive: true); } catch { /* 清理失败不覆盖原始错误 */ }
            }
        }
    }

    /// <summary>列出部署副本需要的源文件（相对安装目录）。</summary>
    private List<string> CollectSourceFiles(List<string> warnings)
    {
        var files = new List<string>();
        files.Add(HostExeName);

        try
        {
            foreach (string path in Directory.EnumerateFiles(_appDir, "LTools.BrowserHost.*"))
            {
                string name = Path.GetFileName(path);
                if (name.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)) continue;
                if (!files.Any(file => string.Equals(file, name, StringComparison.OrdinalIgnoreCase)))
                    files.Add(name);
            }
        }
        catch (Exception ex)
        {
            warnings.Add("读取宿主文件失败：" + ex.Message);
        }

        string runtimeConfig = Path.Combine(_appDir, "LTools.BrowserHost.runtimeconfig.json");
        string deps = Path.Combine(_appDir, "LTools.BrowserHost.deps.json");
        if (!IsSelfContained(runtimeConfig)) return files;

        // 自包含发布（release.yml 的 self-contained 口径）：宿主运行时文件都从 deps.json 声明的
        // runtime / native 资产里取，连同 exe 一起复制到副本目录，副本才能脱离安装目录运行。
        if (!File.Exists(deps))
        {
            warnings.Add("自包含宿主缺少 LTools.BrowserHost.deps.json");
            return files;
        }

        try
        {
            JsonNode? root = JsonNode.Parse(File.ReadAllText(deps));
            if (root?["targets"] is not JsonObject targets) return files;

            foreach ((string _, JsonNode? targetNode) in targets)
            {
                if (targetNode is not JsonObject target) continue;
                foreach ((string _, JsonNode? libraryNode) in target)
                {
                    if (libraryNode is not JsonObject library) continue;
                    foreach (string section in new[] { "runtime", "native", "runtimeTargets", "resources" })
                    {
                        if (library[section] is not JsonObject assets) continue;
                        foreach ((string asset, JsonNode? _) in assets)
                            AddAsset(files, asset);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            warnings.Add("读取宿主依赖清单失败：" + ex.Message);
        }

        return files;
    }

    private void AddAsset(List<string> files, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative)) return;
        string normalized = relative.Replace('/', Path.DirectorySeparatorChar);
        if (Path.IsPathRooted(normalized)) return;
        string full = Path.GetFullPath(Path.Combine(_appDir, normalized));
        if (!full.StartsWith(_appDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return;

        string clean = Path.GetRelativePath(_appDir, full);
        if (!files.Any(file => string.Equals(file, clean, StringComparison.OrdinalIgnoreCase)))
            files.Add(clean);
    }

    private static bool IsSelfContained(string runtimeConfig)
    {
        try
        {
            if (!File.Exists(runtimeConfig)) return false;
            JsonNode? root = JsonNode.Parse(File.ReadAllText(runtimeConfig));
            return root?["runtimeOptions"]?["includedFrameworks"] is JsonArray { Count: > 0 };
        }
        catch
        {
            return false;
        }
    }
}
