using System;
using System.Globalization;
using System.IO;

namespace LTools.Core;

/// <summary>
/// 「每天最多一次」的维护时间戳：<c>state/&lt;文件名&gt;</c> 里存上一次成功跑完的 UTC 时间。
/// </summary>
/// <remarks>
/// 文件不存在 / 读坏 / 时间比现在还晚都当成「到期」——宁可多扫一次，不能一直不扫。
/// 速记附件维护与动作库维护各用各的文件，互不牵连。
/// </remarks>
internal static class MaintenanceStamp
{
    /// <summary>距上次成功跑完是否已经超过 <paramref name="interval"/>。</summary>
    public static bool IsDue(string fileName, TimeSpan interval)
    {
        try
        {
            string path = Path.Combine(AppPaths.StateDir, fileName);
            if (!File.Exists(path)) return true;

            string text = File.ReadAllText(path).Trim();
            return !DateTime.TryParse(text, CultureInfo.InvariantCulture,
                       DateTimeStyles.RoundtripKind, out DateTime last)
                   || DateTime.UtcNow - last.ToUniversalTime() >= interval;
        }
        catch
        {
            return true;
        }
    }

    /// <summary>记下「刚刚成功跑完」。</summary>
    public static void Mark(string fileName)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.StateDir);
            File.WriteAllText(Path.Combine(AppPaths.StateDir, fileName),
                DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        }
        catch (Exception ex)
        {
            CrashLog.Write("MaintenanceStamp", ex);
        }
    }
}
