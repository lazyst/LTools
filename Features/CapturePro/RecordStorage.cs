using System;
using System.IO;

namespace LTools.Features.CapturePro;

/// <summary>
/// 录制要写的磁盘余量：开录前的门槛、体积粗估、录制中的自动停止线。
/// </summary>
/// <remarks>
/// <para>
/// 磁盘写满时编码器会直接退出，整段录制就没了（分片虽然能播，但以前会被删掉）。
/// 所以三层都要：开录前算「还能录多久」，录制中每几秒查一次余量，低于硬线就优雅停止并保留。
/// </para>
/// <para>体积只是粗估（码率随内容变化），用来给用户一句能理解的提示，不当成承诺。</para>
/// </remarks>
internal static class RecordStorage
{
    /// <summary>低于这个余量直接拒绝开录（一次录制的最小可用空间）。</summary>
    public const long MinFreeBytes = 500L * 1024 * 1024;

    /// <summary>低于这个余量提示「长时间录制可能写满」。</summary>
    public const long WarnFreeBytes = 2L * 1024 * 1024 * 1024;

    /// <summary>录制中低于这个余量就自动停止（留出收尾 / 重封装的空间）。</summary>
    public const long StopFreeBytes = 200L * 1024 * 1024;

    /// <summary>某个路径所在卷的剩余字节；读不出来返回 0（= 不知道，别据此拒绝录制）。</summary>
    public static long FreeBytes(string path)
    {
        try
        {
            string full = Path.GetFullPath(path);
            string? root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(root)) return 0;

            return new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    /// <summary>
    /// 粗估每分钟体积（MB）：先按质量档给 1080p30 的基准码率，再按面积（高度比的平方）与帧率放大。
    /// 纯函数，自测断言单调性。
    /// </summary>
    public static int EstimatedMbPerMinute(int quality, int height, int fps)
    {
        double mbps = BaseMbps(quality) * AreaScale(height) * (Math.Clamp(fps, 1, 60) / 30.0);
        return (int)Math.Max(1, Math.Round(mbps * 60 / 8));
    }

    /// <summary>按粗估体积算「这些秒大约要多少字节」（开录前的余量提示用）。</summary>
    public static long EstimatedBytes(int quality, int height, int fps, int seconds)
    {
        int perMinute = EstimatedMbPerMinute(quality, height, fps);
        return (long)perMinute * 1024 * 1024 * Math.Max(0, seconds) / 60;
    }

    /// <summary>按粗估体积算「现有余量大约还能录几分钟」（余量未知返回 0 = 不知道）。</summary>
    public static int MinutesLeft(long freeBytes, int quality, int height, int fps)
    {
        if (freeBytes <= 0) return 0;
        int perMinute = EstimatedMbPerMinute(quality, height, fps);
        return (int)Math.Max(0, freeBytes / (perMinute * 1024L * 1024L));
    }

    /// <summary>1080p30 的基准码率（Mbps）：质量 80 → 7，90+ → 12。</summary>
    private static double BaseMbps(int quality)
    {
        int q = Math.Clamp(quality, 0, 100);
        if (q >= 90) return 12;
        if (q >= 80) return 7;
        if (q >= 70) return 5;
        if (q >= 50) return 3;
        return 2;
    }

    /// <summary>面积相对 1080p 的倍数（16:9 下 ≈ 高度之比的平方）。</summary>
    private static double AreaScale(int height)
    {
        double ratio = Math.Max(1, height) / 1080.0;
        return Math.Max(0.05, ratio * ratio);
    }
}
