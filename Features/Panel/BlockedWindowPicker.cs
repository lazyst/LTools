using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace LTools.Features.Panel;

/// <summary>点选窗口加入禁止列表的结果。</summary>
internal enum BlockedPickResult
{
    /// <summary>已加入列表。</summary>
    Added,
    /// <summary>列表里已有同名程序（忽略大小写）。</summary>
    Duplicate,
    /// <summary>选到的是本产品自己的窗口，不加入。</summary>
    OwnProduct,
    /// <summary>窗口没有可用的进程信息，不写入。</summary>
    Unavailable,
}

/// <summary>点选窗口后解析出的条目与结果。</summary>
internal readonly record struct BlockedPickOutcome(BlockedPickResult Result, string Entry);

/// <summary>
/// 「禁止弹出」的点选窗口落库：把窗口信息解析成禁止列表条目，去重并忽略本产品窗口。
/// </summary>
/// <remarks>
/// <see cref="PanelLibrary.IsBlocked"/> 比的是前台 <see cref="LTools.Native.ForegroundApp.ExeName"/>
/// （带 <c>.exe</c> 的文件名）与 <c>ExePath</c>。点选写入的条目必须与前台 <c>ExeName</c> 同形
/// （优先取完整路径的文件名，拿不到路径时退回进程名补 <c>.exe</c>），否则永远命中不了。
/// 纯逻辑，selftest 直接断言。
/// </remarks>
internal static class BlockedWindowPicker
{
    /// <summary>点选窗口拿到的可执行文件路径 / 进程名 → 写进禁止列表的条目；读不到时返回 null。</summary>
    public static string? ResolveEntry(string? exePath, string? processName)
    {
        string path = Clean(exePath);
        if (path.Length > 0)
        {
            string file = Path.GetFileName(path);
            if (file.Length > 0) return WithExeSuffix(file);
        }

        string name = Clean(processName);
        if (name.Length == 0 || name == "?") return null;
        string leaf = Path.GetFileName(name);
        if (leaf.Length > 0) name = leaf;
        return WithExeSuffix(name);
    }

    /// <summary>解析并加入禁止列表（原地改 <paramref name="blocked"/>，落盘由调用方负责）。</summary>
    public static BlockedPickOutcome Add(IList<string> blocked, string? exePath, string? processName,
        bool isOwnProduct = false)
    {
        string? entry = ResolveEntry(exePath, processName);
        if (entry == null) return new(BlockedPickResult.Unavailable, "");
        if (isOwnProduct || SelectionCapture.IsOwnExeName(entry))
            return new(BlockedPickResult.OwnProduct, entry);
        if (blocked.Any(x => string.Equals(x.Trim(), entry, StringComparison.OrdinalIgnoreCase)))
            return new(BlockedPickResult.Duplicate, entry);

        blocked.Add(entry);
        return new(BlockedPickResult.Added, entry);
    }

    private static string Clean(string? value) => (value ?? "").Trim().Trim('"');

    private static string WithExeSuffix(string name) =>
        name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name : name + ".exe";
}
