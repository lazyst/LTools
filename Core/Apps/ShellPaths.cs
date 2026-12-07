using System;
using System.IO;
using System.Runtime.InteropServices;

namespace LTools.Core.Apps;

/// <summary>
/// 把 shell 的「已知文件夹 GUID + 相对路径」展开成真正的文件路径。
/// </summary>
/// <remarks>
/// <c>shell:AppsFolder</c> 里的系统工具给的是 <c>{1AC14E77-…}\cmd.exe</c> 这种形式
/// （GUID 是 Known Folder，比如 System32 / Program Files）。原样拿去启动不了，
/// 先用 <c>SHGetKnownFolderPath</c> 换成目录再拼相对路径。
/// </remarks>
internal static class ShellPaths
{
    /// <summary>展开 <c>{GUID}\a\b.exe</c>；其它形状原样返回。</summary>
    public static string Expand(string path)
    {
        if (string.IsNullOrEmpty(path) || path[0] != '{' || path.Length < 39 || path[37] != '}' || path[38] != '\\')
            return path;

        if (!Guid.TryParse(path[1..37], out Guid folderId)) return path;
        string? dir = KnownFolder(folderId);
        if (string.IsNullOrWhiteSpace(dir)) return path;

        string relative = path[39..].TrimStart('\\');
        try { return Path.GetFullPath(Path.Combine(dir, relative)); }
        catch { return path; }
    }

    /// <summary>已知文件夹 → 目录；系统不认这个 GUID 时给 null。</summary>
    public static string? KnownFolder(Guid folderId)
    {
        IntPtr buffer = IntPtr.Zero;
        try
        {
            int hr = SHGetKnownFolderPath(folderId, 0, IntPtr.Zero, out buffer);
            if (hr != 0 || buffer == IntPtr.Zero) return null;
            return Marshal.PtrToStringUni(buffer);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (buffer != IntPtr.Zero) CoTaskMemFree(buffer);
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHGetKnownFolderPath(
        [MarshalAs(UnmanagedType.LPStruct)] Guid rfid, uint flags, IntPtr token, out IntPtr path);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern void CoTaskMemFree(IntPtr pointer);
}
