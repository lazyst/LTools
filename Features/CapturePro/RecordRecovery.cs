using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using LTools.Core;

namespace LTools.Features.CapturePro;

/// <summary>
/// 录屏的「抢救」：录的过程写成**分片 MP4**，进程被杀 / 断电时已经落下的分片还能播；
/// 下次启动把 <c>cache/record/</c> 里这些残片重新封装、收进采集历史。
/// </summary>
/// <remarks>
/// <para>
/// 照 Snow Shot 的 recording recovery：录制中断不等于白录。这里不做「弹框问用户」，
/// 直接收进采集历史并用一条常驻 toast 说明去处——被中断的那次用户本来就在等结果。
/// </para>
/// <para>
/// 目录约定（<see cref="TempRoot"/> 下）：**一次录制一个会话目录** <c>rec-&lt;id&gt;/</c>，
/// 里面是分片 <c>video.mp4</c> + 两路 WAV + 收尾中间产物。恢复只认会话里的
/// <c>video.mp4</c> 与老布局留在根上的 <c>rec-&lt;id&gt;.mp4</c>（<see cref="IsRecoverableFragment"/>）——
/// 裁剪 / 转格式的临时文件在 <see cref="RenderDir"/>，永远不参与恢复，也不会被开录前的清理删掉。
/// </para>
/// <para>
/// 只有**真的打不开**（ffmpeg 连尺寸 / 时长都读不出来）的残片才删；能读出来的一律留下，
/// 时长取容器里记的（分片文件可能比实际短一点，但不会凭空多出来）。
/// </para>
/// </remarks>
internal static class RecordRecovery
{
    /// <summary>录制缓存根目录：下面一个会话一个子目录。</summary>
    public static string TempRoot => Path.Combine(AppPaths.DataRoot, "cache", "record");

    /// <summary>渲染（裁剪 / 转格式 / 合并）的临时目录：与录制会话分开，恢复与清理都不碰它。</summary>
    public static string RenderDir => Path.Combine(AppPaths.DataRoot, "cache", "render");

    /// <summary>会话目录里的分片文件名（恢复白名单只认它）。</summary>
    public const string FragmentName = "video.mp4";

    /// <summary>某次录制的会话目录。</summary>
    public static string SessionDir(string sessionId) => Path.Combine(TempRoot, sessionId);

    /// <summary>新建一个会话目录并返回它（名字 <c>rec-&lt;12 位 hex&gt;</c>）。</summary>
    public static string NewSessionDir()
    {
        string dir = SessionDir("rec-" + IdFactory.ShortId());
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>
    /// 这个文件是不是「要恢复的录制残片」（纯函数，自检直接断言）。
    /// 只认会话目录里的 <c>video.mp4</c> 与老布局根上的 <c>rec-&lt;id&gt;.mp4</c>；
    /// <c>*.final.mp4</c> / <c>*.bar.mp4</c> / <c>trim-*.mp4</c> / WAV 都不算。
    /// </summary>
    public static bool IsRecoverableFragment(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;

        string name = Path.GetFileName(path);
        if (string.Equals(name, FragmentName, StringComparison.OrdinalIgnoreCase)) return true;

        // 老布局：分片直接躺在根上，名字是 rec-<小写 hex>.mp4（收尾产物带额外的点，匹配不上）
        if (!name.StartsWith("rec-", StringComparison.OrdinalIgnoreCase)) return false;
        if (!name.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) return false;

        string middle = name[4..^4];
        if (middle.Length is < 8 or > 32) return false;
        foreach (char c in middle)
            if (!char.IsAsciiHexDigitLower(c)) return false;

        return true;
    }

    /// <summary>从 <c>ffmpeg -i</c> 的输出里读尺寸与时长（纯函数，自检直接断言）。</summary>
    public static bool TryParseProbe(string output, out int width, out int height, out int durationMs)
    {
        if (!RecordProbe.TryParse(output, out var info))
        {
            width = 0;
            height = 0;
            durationMs = 0;
            return false;
        }

        width = info.Width;
        height = info.Height;
        durationMs = info.DurationMs;
        return true;
    }

    /// <summary>
    /// 把上次中断留下的残片收进采集历史。返回恢复条数（0 = 没什么可恢复的）。
    /// </summary>
    /// <remarks>只该在启动时调一次（正常流程里 <c>App.OnStartup</c>）。</remarks>
    public static int Sweep()
    {
        try
        {
            return SweepCore();
        }
        catch (Exception ex)
        {
            AppLog.Warn("CapturePro.Record", "抢救上次录屏失败：" + ex.Message);
            return 0;
        }
    }

    private static int SweepCore()
    {
        if (!Directory.Exists(TempRoot)) return 0;

        // 会话目录里的分片 + 老布局留在根上的分片；别的文件一概不看
        var candidates = new List<(string File, string? SessionDir)>();
        foreach (string dir in Directory.EnumerateDirectories(TempRoot))
        {
            string fragment = Path.Combine(dir, FragmentName);
            if (File.Exists(fragment)) candidates.Add((fragment, dir));
            else DeleteDir(dir);   // 崩溃在写到第一帧之前：里面只有空目录 / 音轨，直接收掉
        }
        foreach (string file in Directory.EnumerateFiles(TempRoot, "*.mp4"))
            if (IsRecoverableFragment(file)) candidates.Add((file, null));

        if (candidates.Count == 0)
        {
            CleanRootJunk();
            return 0;
        }

        string? ffmpeg = RecordPlan.FindFfmpeg();
        if (ffmpeg == null) return 0;   // 没有 ffmpeg 就读不出尺寸、也重封装不了，留给下次

        int recovered = 0;
        foreach (var (file, sessionDir) in candidates.OrderBy(c => c.File, StringComparer.OrdinalIgnoreCase))
        {
            if (!TryRecover(ffmpeg, file)) Delete(file);
            else recovered++;

            // 会话里的东西处理完整个目录收掉（WAV / 收尾中间产物都不再需要）
            if (sessionDir != null) DeleteDir(sessionDir);
        }

        CleanRootJunk();

        if (recovered > 0)
        {
            ToastService.Show(
                $"上次录屏被中断，已恢复 {recovered} 个文件到采集历史",
                "录屏", 5000, ToastKind.warning, key: "record-recovery",
                onClick: () => OpenRecordsFolder(),
                actionText: "打开文件夹");
        }

        return recovered;
    }

    /// <summary>
    /// 清掉过期的会话目录（<paramref name="keep"/> 是正在用的那个）。
    /// 只删 <see cref="TempRoot"/> 下的会话，渲染临时目录一律不碰。
    /// </summary>
    public static int CleanSessionDirs(string? keep, TimeSpan maxAge)
    {
        if (!Directory.Exists(TempRoot)) return 0;

        int removed = 0;
        DateTime limit = DateTime.UtcNow - maxAge;

        foreach (string dir in Directory.EnumerateDirectories(TempRoot))
        {
            if (keep != null && string.Equals(
                    Path.GetFullPath(dir), Path.GetFullPath(keep), StringComparison.OrdinalIgnoreCase))
                continue;

            try
            {
                if (Directory.GetLastWriteTimeUtc(dir) > limit) continue;
                Directory.Delete(dir, recursive: true);
                removed++;
            }
            catch (Exception ex)
            {
                AppLog.Warn("CapturePro.Record", "清理录制缓存失败：" + ex.Message);
            }
        }

        return removed;
    }

    /// <summary>
    /// 清掉渲染目录里过期的临时产物（取消的导出 / 登记失败留下的文件）。
    /// 只按 mtime 删文件，不删目录本身。
    /// </summary>
    public static int CleanRenderDir(TimeSpan maxAge)
    {
        if (!Directory.Exists(RenderDir)) return 0;

        int removed = 0;
        DateTime limit = DateTime.UtcNow - maxAge;

        foreach (string file in Directory.EnumerateFiles(RenderDir))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(file) > limit) continue;
                File.Delete(file);
                removed++;
            }
            catch (Exception ex)
            {
                AppLog.Warn("CapturePro.Trim", "清理渲染缓存失败：" + ex.Message);
            }
        }

        return removed;
    }

    private static bool TryRecover(string ffmpeg, string file)
    {
        long length;
        try { length = new FileInfo(file).Length; }
        catch { return false; }

        // 太小 = 只有文件头，救不回来
        if (length < 4096) return false;

        // 分片 mp4 本来就是能播的；重封装一次拿到正常的时长 / faststart
        string fixedFile = Path.ChangeExtension(file, ".fixed.mp4");
        bool remuxed = RecordSession.RunFfmpeg(ffmpeg, RecordPlan.RemuxArgs(file, fixedFile), out _)
            && File.Exists(fixedFile) && new FileInfo(fixedFile).Length > 0;

        string candidate = remuxed ? fixedFile : file;
        try
        {
            var info = RecordProbe.Read(ffmpeg, candidate);
            if (!info.HasVideo)
            {
                Delete(fixedFile);
                return false;
            }

            var entry = CaptureCatalog.CreateRecord(info.Width, info.Height, "录屏（中断后恢复）", "mp4",
                info.DurationMs, candidate, poster: RecordPoster.Grab(ffmpeg, candidate));
            if (entry == null)
            {
                Delete(fixedFile);
                return false;
            }

            if (!string.Equals(candidate, file, StringComparison.OrdinalIgnoreCase)) Delete(file);
            AppLog.Info("CapturePro.Record",
                $"恢复上次中断的录屏：{info.Width} × {info.Height} · {info.DurationMs} ms → {entry.File}");
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Warn("CapturePro.Record", "恢复录屏失败：" + ex.Message);
            Delete(fixedFile);
            return false;
        }
    }

    private static void Delete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch { /* 下次再试 */ }
    }

    /// <summary>
    /// 根目录下直接躺着的文件都是老布局的残渣（音轨 / 收尾中间产物 / 旧的裁剪临时文件）：
    /// 残片已经处理完，剩下的恢复不了也没用。
    /// </summary>
    private static void CleanRootJunk()
    {
        if (!Directory.Exists(TempRoot)) return;

        foreach (string file in Directory.EnumerateFiles(TempRoot))
        {
            try { File.Delete(file); }
            catch (Exception ex) { AppLog.Warn("CapturePro.Record", "清理录制缓存失败：" + ex.Message); }
        }
    }

    private static void DeleteDir(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
        catch (Exception ex) { AppLog.Warn("CapturePro.Record", "删除录制缓存目录失败：" + ex.Message); }
    }

    private static void OpenRecordsFolder()
    {
        try
        {
            Directory.CreateDirectory(CaptureCatalog.RecordsDir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{CaptureCatalog.RecordsDir}\"")
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            AppLog.Warn("CapturePro.Record", "打开录屏目录失败：" + ex.Message);
        }
    }
}
