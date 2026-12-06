using System;
using System.IO;
using LTools.Core;
using LTools.Core.Actions;

namespace LTools.Features;

/// <summary>
/// 图片模板的存放约定。
/// <list type="bullet">
/// <item><c>actions/&lt;id&gt;/files/</c>——该动作独占的模板图（编辑期框选 / 选图 / 粘贴产出的都在这里，
///       采纳草稿时整体搬进来），随动作目录删除 / 复制 / 备份，没被引用的由 <c>OrphanFiles</c> 移进 trash；</item>
/// <item><c>cache/images/</c>——程序生成、随时可清理的图（「剪贴板图片」读图、MCP 试截、没有资源根的兜底），
///       按写入时间保留一段时间，不进备份；</item>
/// <item><c>cache/screenshots/</c>——「截图」步骤的运行期输出，下一次运行 / 启动时整体清空；</item>
/// <item><c>resources/</c>——<b>完全是用户自己的资源目录</b>：LTools 不往里写文件、不建子目录、不清理，
///       只在解析图片时只读地找一下；步骤里用内置变量 <c>${__resources}</c> 拼它的绝对路径。</item>
/// </list>
/// 规则只有一条：**LTools 自己产出的东西放 <c>cache/</c>，可回收；用户的东西放 <c>resources/</c>，不动。**
/// 也允许引用任意绝对路径（这类文件不参与任何自动清理）。
/// </remarks>
internal static class ImageLibrary
{
    /// <summary>程序生成、可随时清理的图（cache 下，按时间清）。</summary>
    public static string RuntimeDir => Path.Combine(AppPaths.CacheDir, "images");

    /// <summary>用户资源目录：首次启动建目录并放一份说明，之后只读解析，不写入、不删除。</summary>
    public static string ResourcesDir => AppPaths.ResourceDir;

    /// <summary>
    /// 运行期截图目录：只服务当前这次运行（「截图」步骤的 <c>.file</c>），
    /// 下一次运行开始 / 启动时整体清空，不进备份。
    /// </summary>
    public static string CaptureDir => Path.Combine(AppPaths.CacheDir, "screenshots");

    /// <summary>运行期产图保留期（按最后写入时间）。</summary>
    private static readonly TimeSpan RuntimeKeep = TimeSpan.FromDays(7);

    /// <summary>本应用生成的文件名前缀（截图 / 粘贴），只用于命名，不参与回收判断。</summary>
    private const string ShotPrefix = "shot";

    /// <summary>
    /// 把界面上填的路径解析为实际文件路径（找不到时返回最可能的候选，便于报错）。
    /// 依次尝试：绝对路径 → 资源根（动作 / 子动作 / 草稿的 <c>files/</c>）→ 用户资源目录
    /// → 数据根（兼容直接写 <c>resources/foo.png</c> 这种相对路径）。
    /// </summary>
    public static string Resolve(string? path) => Resolve(path, null);

    /// <summary>
    /// 同上，但先查一个「资源根」再走常规顺序。
    /// </summary>
    /// <param name="resourceRoot">
    /// 本次运行的额外第一查找根（编辑器的动作 / 子动作 / 草稿 <c>files/</c>）：
    /// 动作里的 <c>files/x.png</c> 与裸文件名 <c>x.png</c> 都认。
    /// 为空时行为与单参版本完全一致。
    /// </param>
    public static string Resolve(string? path, string? resourceRoot)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        path = path.Trim();

        if (Path.IsPathRooted(path)) return path;

        if (!string.IsNullOrWhiteSpace(resourceRoot))
        {
            foreach (string candidate in new[] { path, StripFilesPrefix(path) })
            {
                string under = Path.Combine(resourceRoot, candidate.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(under)) return under;
            }
        }

        // 用户资源目录：素材是用户自己放的，这里只读地找一下。
        string underResources = Path.Combine(ResourcesDir, path);
        if (File.Exists(underResources)) return underResources;

        string underDataRoot = Path.Combine(AppPaths.DataRoot, path);
        if (File.Exists(underDataRoot)) return underDataRoot;

        // 动作根下的兜底候选也要指对，否则报错会指到一个不存在的位置
        if (!string.IsNullOrWhiteSpace(resourceRoot))
            return Path.Combine(resourceRoot, StripFilesPrefix(path).Replace('/', Path.DirectorySeparatorChar));

        return underResources;
    }

    /// <summary>动作里图片按约定写在 <c>files/x.png</c>：查资源根时去掉这层前缀。</summary>
    private static string StripFilesPrefix(string path)
    {
        foreach (string prefix in new[] { "files/", "files\\" })
        {
            if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return path[prefix.Length..];
        }
        return path;
    }

    /// <summary>保存到配置时用的路径：数据根下的存数据根相对路径，其余保持绝对路径。</summary>
    public static string ToStoredPath(string path) => ToStoredPath(path, null);

    /// <summary>
    /// 同上；在资源根（动作 / 子动作 / 草稿的 <c>files/</c>）下的写成 <c>files/x.png</c>。
    /// 这种引用跟着动作走：导出、复制、换机器都由资源根解析。
    /// </summary>
    public static string ToStoredPath(string path, string? resourceRoot)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        try
        {
            string full = Path.GetFullPath(path);

            if (!string.IsNullOrWhiteSpace(resourceRoot))
            {
                string owned = Path.TrimEndingDirectorySeparator(Path.GetFullPath(resourceRoot.Trim()))
                    + Path.DirectorySeparatorChar;
                if (full.StartsWith(owned, StringComparison.OrdinalIgnoreCase))
                    return "files/" + Path.GetRelativePath(owned, full).Replace('\\', '/');
            }

            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppPaths.DataRoot)) + Path.DirectorySeparatorChar;
            if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                return Path.GetRelativePath(AppPaths.DataRoot, full);
        }
        catch { /* 非合法路径按原样保存 */ }
        return path;
    }

    /// <summary>
    /// 把编辑期产出的位图（框选 / 粘贴）写进资源根（动作 / 子动作 / 草稿的 <c>files/</c>），
    /// 返回 <c>files/…png</c> 引用。资源根为空（没有所属动作）才写进运行期目录，绝不碰用户资源目录。
    /// </summary>
    /// <param name="prefix">文件名前缀：框选 <c>shot</c>、粘贴 <c>paste</c>。</param>
    public static string SaveActionImage(System.Windows.Media.Imaging.BitmapSource image,
        string? resourceRoot, string prefix = "shot")
    {
        string dir = EnsureRoot(resourceRoot);
        if (dir.Length == 0) return ToStoredPath(SaveGenerated(image));

        string path = SavePng(image, dir, prefix);
        return ToStoredPath(path, resourceRoot);
    }

    /// <summary>
    /// 把用户选 / 拖 / 粘贴进来的外部图片收进资源根（动作 / 子动作 / 草稿的 <c>files/</c>），
    /// 返回 <c>files/…</c> 引用：保留原文件名，重名同内容复用，重名不同内容加序号。
    /// 已经在资源根里的不重复拷；没有资源根时不复制，直接引用原路径。
    /// </summary>
    public static string ImportActionImage(string sourcePath, string? resourceRoot)
    {
        string dir = EnsureRoot(resourceRoot);
        if (dir.Length == 0) return ToStoredPath(sourcePath);

        string full = Path.GetFullPath(sourcePath);
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir));
        if (full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return ToStoredPath(full, resourceRoot);   // 已经在动作里（含子目录），直接引用

        string stem = Path.GetFileNameWithoutExtension(full);
        string ext = Path.GetExtension(full);
        string first = Path.Combine(dir, Path.GetFileName(full));

        // 反复选同一张外部图：同名同内容复用，别让动作目录越存越肥。
        if (File.Exists(first) && SameContent(full, first)) return ToStoredPath(first, resourceRoot);

        lock (ShotGate)
        {
            string dest = first;
            for (int n = 2; ; n++)
            {
                if (!File.Exists(dest)) break;
                if (SameContent(full, dest)) return ToStoredPath(dest, resourceRoot);
                dest = Path.Combine(dir, $"{stem}-{n}{ext}");
            }

            File.Copy(full, dest);
            return ToStoredPath(dest, resourceRoot);
        }
    }

    /// <summary>资源根要写图就得有目录；建不出来（只读 / 无权限）返回空，由调用方退回运行期目录。</summary>
    private static string EnsureRoot(string? resourceRoot)
    {
        string root = (resourceRoot ?? "").Trim();
        if (root.Length == 0) return "";
        try
        {
            Directory.CreateDirectory(root);
            return root;
        }
        catch (Exception ex)
        {
            CrashLog.Write("ImageLibrary.EnsureRoot", ex);
            AppLog.Warn("Resource", $"资源根写不进去：{root}：{ex.Message}");
            return "";
        }
    }

    /// <summary>
    /// 把程序生成的图写进 <see cref="RuntimeDir"/>（<c>shot-时间戳.png</c>，重名加序号），返回绝对路径。
    /// 「剪贴板图片」读图、MCP 试截与没有资源根的兜底共用；这类图按时间清理，不参与引用扫描。
    /// </summary>
    public static string SaveGenerated(System.Windows.Media.Imaging.BitmapSource image)
    {
        EnsureRuntimeDir();
        return SavePng(image, RuntimeDir);
    }

    /// <summary>同上，直接保存 GDI+ 位图（剪贴板图片 / 试截用）。</summary>
    public static string SaveGenerated(System.Drawing.Bitmap image)
    {
        EnsureRuntimeDir();
        return SavePng(image, RuntimeDir);
    }

    /// <summary>
    /// 运行期截图（「截图」步骤的输出）存进 <see cref="CaptureDir"/>：本次运行内一直可用
    /// （文字识别 / 用默认程序打开文件 / 剪贴板都还能读），下一次运行开始或程序启动时整体清空。
    /// </summary>
    public static string SaveCapture(System.Windows.Media.Imaging.BitmapSource image)
    {
        EnsureCaptureDir();
        return SavePng(image, CaptureDir);
    }

    /// <summary>同上，直接保存 GDI+ 位图（「截图」步骤的自动取图用）。</summary>
    public static string SaveCapture(System.Drawing.Bitmap image)
    {
        EnsureCaptureDir();
        return SavePng(image, CaptureDir);
    }

    private static void EnsureRuntimeDir()
    {
        try { Directory.CreateDirectory(RuntimeDir); } catch { /* 保存时会再报错 */ }
    }

    private static void EnsureCaptureDir()
    {
        try { Directory.CreateDirectory(CaptureDir); } catch { /* 保存时会再报错 */ }
    }

    private static string SavePng(System.Windows.Media.Imaging.BitmapSource image, string dir,
        string prefix = ShotPrefix)
    {
        string path = ReserveImagePath(dir, prefix);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
        using var fs = File.Create(path);
        encoder.Save(fs);
        return path;
    }

    private static string SavePng(System.Drawing.Bitmap image, string dir)
    {
        string path = ReserveImagePath(dir, ShotPrefix);
        image.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        return path;
    }

    /// <summary>
    /// 在 <paramref name="dir"/> 里占一个 <c>&lt;前缀&gt;-时间戳.png</c> 的名字并**先建成空文件**。
    /// </summary>
    /// <remarks>
    /// 并发运行会在同一秒各截一张：查存在 → 创建之间有竞态，两个线程会算到同一个名字，
    /// 后一个 File.Create 抛共享冲突（整步「截图」失败）。锁内分配并占位，谁先创建谁拿这个名字。
    /// 后缀的 <c>-2</c> 也用于同一目录里的粘贴图与同名外部图。
    /// </remarks>
    private static string ReserveImagePath(string dir, string prefix)
    {
        string head = (string.IsNullOrWhiteSpace(prefix) ? ShotPrefix : prefix.Trim()).TrimEnd('-');
        lock (ShotGate)
        {
            string stem = $"{head}-{DateTime.Now:yyyyMMdd-HHmmss}";
            string path = Path.Combine(dir, stem + ".png");
            for (int n = 2; ; n++)
            {
                try
                {
                    using (new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
                    return path;
                }
                catch (IOException) when (File.Exists(path))
                {
                    path = Path.Combine(dir, $"{stem}-{n}.png");
                }
            }
        }
    }

    private static readonly object ShotGate = new();

    /// <summary>清空运行期截图目录（下一次运行开始 / 启动时调用）；返回删除的文件数。</summary>
    public static int ClearCaptures()
    {
        try
        {
            if (!Directory.Exists(CaptureDir)) return 0;
            int removed = 0;
            foreach (string file in Directory.GetFiles(CaptureDir))
            {
                try { File.Delete(file); removed++; }
                catch (Exception ex) { CrashLog.Write("ImageLibrary.ClearCaptures", ex); }
            }
            if (removed > 0)
                AppLog.Info("Resource", $"清空运行期截图 {removed} 个");
            return removed;
        }
        catch (Exception ex)
        {
            CrashLog.Write("ImageLibrary.ClearCaptures", ex);
            return 0;
        }
    }

    /// <summary>
    /// 清掉 <see cref="RuntimeDir"/> 里过期的程序产图（默认 7 天前）。
    /// 启动与「空闲时开始下一次运行」各跑一次；用户资源目录不在清理范围内。
    /// </summary>
    /// <returns>删除的文件数。</returns>
    public static int PruneRuntime(DateTime? olderThan = null)
    {
        try
        {
            if (!Directory.Exists(RuntimeDir)) return 0;

            DateTime cutoff = olderThan ?? DateTime.Now - RuntimeKeep;
            int removed = 0;
            foreach (string file in Directory.GetFiles(RuntimeDir))
            {
                try
                {
                    if (File.GetLastWriteTime(file) >= cutoff) continue;
                    File.Delete(file);
                    removed++;
                }
                catch (Exception ex)
                {
                    CrashLog.Write("ImageLibrary.PruneRuntime", ex);
                }
            }
            if (removed > 0)
                AppLog.Info("Resource", $"清理运行期产图 {removed} 个");
            return removed;
        }
        catch (Exception ex)
        {
            CrashLog.Write("ImageLibrary.PruneRuntime", ex);
            return 0;
        }
    }

    /// <summary>两个文件内容是否完全一致（先比长度，再比 SHA-256）。读取失败按「不一致」处理。</summary>
    private static bool SameContent(string a, string b)
    {
        try
        {
            var fa = new FileInfo(a);
            var fb = new FileInfo(b);
            if (!fa.Exists || !fb.Exists || fa.Length != fb.Length) return false;

            using var sa = System.Security.Cryptography.SHA256.Create();
            using var streamA = File.OpenRead(a);
            byte[] ha = sa.ComputeHash(streamA);
            using var streamB = File.OpenRead(b);
            byte[] hb = sa.ComputeHash(streamB);
            return ha.AsSpan().SequenceEqual(hb);
        }
        catch
        {
            return false;
        }
    }
}
