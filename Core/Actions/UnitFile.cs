using System.Text;
using LTools.Core;

namespace LTools.Core.Actions;

/// <summary>
/// 动作单元参数里「一个文件」的解析：相对路径按当前作用域的资源根（<c>files/</c>）解析。
/// </summary>
/// <remarks>
/// <para>
/// 只有 <c>script.csharp</c> 的 <c>codeFile</c> 与 <c>ui.xaml</c> 的 <c>xamlFile</c> 这类
/// 「随动作保存的源文件」用它；普通文件类参数仍按各自的工作目录约定解析。
/// </para>
/// <para>
/// 查找顺序与图片素材（<c>ImageLibrary.Resolve</c>）一致：资源根（<c>files/x</c> 与裸 <c>x</c> 都认）
/// → 用户资源目录 <c>resources/</c> → 数据根。这样「模板图写 <c>files/x.png</c>」的习惯在源文件上也成立，
/// 不会因为多写一层 <c>files/</c> 就报不存在。
/// </para>
/// <para>
/// 文件缺失按 <see cref="ActionErrors.Precondition"/> 报：这是参数 / 环境不满足，不是「等不到」。
/// </para>
/// </remarks>
internal static class UnitFile
{
    /// <summary>解析成绝对路径；相对路径按资源根 → resources → 数据根找，找不到给最可能的候选（供报错）。</summary>
    public static string Resolve(string raw, string? resourceRoot)
    {
        string path = Environment.ExpandEnvironmentVariables((raw ?? "").Trim());
        if (path.Length == 0) throw ActionErrors.Precondition("文件路径为空");

        try
        {
            if (Path.IsPathRooted(path)) return Path.GetFullPath(path);

            foreach (string candidate in Candidates(path, resourceRoot))
                if (File.Exists(candidate)) return candidate;

            return MostLikely(path, resourceRoot);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw ActionErrors.Precondition($"文件路径无效：{raw}（{ex.Message}）", ex);
        }
    }

    /// <summary>解析并读取；不存在时报前置条件错误，文案带上实际找过的绝对路径。</summary>
    public static string Read(string raw, string? resourceRoot, string label)
    {
        string path = Resolve(raw, resourceRoot);
        if (!File.Exists(path))
            throw ActionErrors.Precondition(
                $"{label}不存在：{path}（相对路径按资源根解析，也查了 resources / 数据根）");

        return File.ReadAllText(path);
    }

    /// <summary>
    /// 解析并读取，读不到就返回 null（引用索引这种「扫一遍」的场合用：缺文件由校验器报，别在这里中断）。
    /// </summary>
    public static string? TryRead(string raw, string? resourceRoot)
    {
        try
        {
            string path = Resolve(raw, resourceRoot);
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (Exception ex) when (ex is ActionException or IOException
                                       or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// 读 → 改 → 原位写回（保留 UTF-8 BOM 状态）。文件读不到返回 false；
    /// <paramref name="rewrite"/> 返回相同文本也算没改（不写盘）。
    /// </summary>
    /// <remarks>
    /// 改名既要动 JSON 里的内联 XAML，也要动 <c>xamlFile</c> 指的文件，否则「按名字引用」会静默失效。
    /// </remarks>
    public static bool TryRewrite(string raw, string? resourceRoot, Func<string, string> rewrite)
    {
        ArgumentNullException.ThrowIfNull(rewrite);

        string? text = TryRead(raw, resourceRoot);
        if (text == null) return false;

        string next = rewrite(text);
        if (string.Equals(text, next, StringComparison.Ordinal)) return false;

        string path = Resolve(raw, resourceRoot);
        string temp = path + ".rewrite-" + IdFactory.ShortId(4);
        try
        {
            byte[] old = File.ReadAllBytes(path);
            bool bom = old.Length >= 3 && old[0] == 0xEF && old[1] == 0xBB && old[2] == 0xBF;

            // 先写临时文件再整体替换：中途崩了不会留下半份 XAML（那是用户的界面文件）。
            File.WriteAllText(temp, next, new UTF8Encoding(bom));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            try { File.Delete(temp); } catch { /* 临时文件删不掉就留给系统 */ }
            throw ActionErrors.Precondition($"改写文件失败：{path}（{ex.Message}）", ex);
        }

        return true;
    }

    private static IEnumerable<string> Candidates(string path, string? resourceRoot)
    {
        foreach (string variant in Variants(path))
        {
            if (!string.IsNullOrWhiteSpace(resourceRoot))
                yield return Combine(resourceRoot!, variant);

            yield return Combine(AppPaths.ResourceDir, variant);
            yield return Combine(AppPaths.DataRoot, variant);
        }
    }

    /// <summary>动作里的文件按约定可能写成 <c>files/x</c> 或裸 <c>x</c>，两种都试。</summary>
    private static IEnumerable<string> Variants(string path)
    {
        yield return path;

        string stripped = StripFilesPrefix(path);
        if (!string.Equals(stripped, path, StringComparison.Ordinal)) yield return stripped;
    }

    private static string StripFilesPrefix(string path)
    {
        foreach (string prefix in new[] { "files/", "files\\" })
            if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return path[prefix.Length..];

        return path;
    }

    private static string MostLikely(string path, string? resourceRoot)
    {
        string root = string.IsNullOrWhiteSpace(resourceRoot) ? AppPaths.DataRoot : resourceRoot!;
        return Combine(root, StripFilesPrefix(path));
    }

    private static string Combine(string root, string relative) =>
        Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
}
