using System;
using System.IO;

namespace LTools.Core.Apps;

/// <summary>
/// <c>.lnk</c> 快捷方式解析：拿真实目标（exe / 文档）与参数。
/// </summary>
/// <remarks>
/// 用 <c>WScript.Shell</c>（系统自带，不必自己啃 LNK 二进制）。
/// 「启动程序」的取值器与「路径信息」单元共用这一份，别各写一套；
/// 扫描应用列表在后台 STA 线程跑，COM 调用没问题。
/// </remarks>
internal static class Shortcuts
{
    /// <summary>解析目标；不是快捷方式 / 解析失败 → 空串（不抛）。</summary>
    public static string ResolveTarget(string lnkPath) => Resolve(lnkPath).Target;

    /// <summary>解析目标与参数；失败返回空对。</summary>
    public static (string Target, string Arguments) Resolve(string lnkPath)
    {
        if (string.IsNullOrWhiteSpace(lnkPath)) return ("", "");
        if (!string.Equals(Path.GetExtension(lnkPath), ".lnk", StringComparison.OrdinalIgnoreCase))
            return ("", "");

        object? shell = null;
        try
        {
            Type? type = Type.GetTypeFromProgID("WScript.Shell");
            if (type == null) return ("", "");

            shell = Activator.CreateInstance(type);
            if (shell == null) return ("", "");

            dynamic link = ((dynamic)shell).CreateShortcut(lnkPath);
            string target = (string?)link.TargetPath ?? "";
            string args = (string?)link.Arguments ?? "";
            return (target, args);
        }
        catch (Exception ex)
        {
            AppLog.Warn("App", $"解析快捷方式失败（{lnkPath}）：{ex.Message}");
            return ("", "");
        }
        finally
        {
            try
            {
                if (shell != null && System.Runtime.InteropServices.Marshal.IsComObject(shell))
                    System.Runtime.InteropServices.Marshal.ReleaseComObject(shell);
            }
            catch { /* 已释放 */ }
        }
    }
}
