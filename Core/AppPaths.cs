using System.Security.Cryptography;
using System.Text;

namespace LTools.Core;

/// <summary>相对工作目录按哪里解析（「运行命令」「启动程序」的「解析基准」参数）。</summary>
internal enum WorkdirBase
{
    /// <summary>先动作目录（存在才算），再 LTools 目录。</summary>
    auto,

    /// <summary>就是动作目录（草稿是 staging/&lt;id&gt;，采纳后是 actions/&lt;id&gt;）。</summary>
    action,

    /// <summary>就是 LTools 目录（数据根：configs / actions / resources 所在的那一层）。</summary>
    root,
}

/// <summary>
/// 应用自身的目录约定。
/// <see cref="AppDirectory"/> 是 exe 所在目录（开发态 bin/&lt;Config&gt;/&lt;TFM&gt;/，发布态数据根下的 <c>app/</c>）；
/// <see cref="DataRoot"/> 是用户数据（配置 / 资源目录 / 速记）的共同根：
/// dev 为仓库根（与 <see cref="ConfigLocator"/> 一致），发布态为 <c>app/</c> 的上级目录。界面上叫它「LTools 目录」。
/// </summary>
internal static class AppPaths
{
    /// <summary>发布布局标记：只随发布包放在程序目录（<c>app/LTools.app.json</c>），表示其上级目录是数据根。</summary>
    public const string AppLayoutMarkerName = "LTools.app.json";

    /// <summary>发布布局的程序目录名（数据根下的 <c>app/</c>）。</summary>
    public const string AppLayoutDirName = "app";

    /// <summary>应用所在目录（exe 同级）。</summary>
    public static string AppDirectory => Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);

    /// <summary>仓库根 = exe 目录上溯 3 级（bin/&lt;Config&gt;/&lt;TFM&gt;/）。</summary>
    public static string RepoRoot =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", ".."));

    /// <summary>开发布局：仓库根含 LTools.csproj。</summary>
    public static bool IsDevLayout => File.Exists(Path.Combine(RepoRoot, "LTools.csproj"));

    /// <summary>发布布局：程序目录里有 <see cref="AppLayoutMarkerName"/>（仅发布包携带），数据根取它的上级目录。</summary>
    public static bool IsAppLayout =>
        !IsDevLayout && File.Exists(Path.Combine(AppDirectory, AppLayoutMarkerName));

    /// <summary>
    /// 用户数据根：dev=仓库根；发布布局（exe 在 <c>&lt;数据根&gt;/app/</c> 且带 <c>LTools.app.json</c>）=上级目录；
    /// 其它（测试工程输出 / 独立调试拷贝）=exe 同级；自测时隔离到临时目录（见 <see cref="IsolateDataRoot"/>）。
    /// </summary>
    public static string DataRoot => _isolatedRoot
        ?? ResolveDataRoot(AppDirectory, RepoRoot, IsDevLayout,
            File.Exists(Path.Combine(AppDirectory, AppLayoutMarkerName)));

    /// <summary>
    /// 数据根解析的唯一规则（纯函数，供自测直接断言）：
    /// 开发布局优先（仓库根），其次发布标记（<c>app/</c> 的上级），无标记回退 exe 所在目录。
    /// </summary>
    internal static string ResolveDataRoot(string appDirectory, string repoRoot,
        bool isDevLayout, bool hasAppLayoutMarker)
    {
        if (isDevLayout)
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(repoRoot));

        string appDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(appDirectory));
        if (hasAppLayoutMarker)
        {
            string? parent = Path.GetDirectoryName(appDir);
            if (!string.IsNullOrEmpty(parent))
                return Path.TrimEndingDirectorySeparator(parent);
        }

        return appDir;
    }

    /// <summary>
    /// 旧布局残留检测：新布局下数据根根部若还留着旧的程序文件，只用于启动日志 WARN，绝不删除 / 移动用户文件。
    /// </summary>
    internal static List<string> FindLegacyRootResidue(string dataRoot)
    {
        // 根部的 LTools.exe 是合法入口启动器（只拉起 app\LTools.exe），不算旧布局残留。
        string[] names =
        {
            "UiHost.exe", "LTools.ScriptHost.exe", "LTools.BrowserHost.exe",
            "LTools.dll", "LTools.deps.json", "LTools.runtimeconfig.json",
            "UiHost.dll", "LTools.ScriptHost.dll", "LTools.BrowserHost.dll", "LTools.example.json",
        };
        var found = new List<string>();
        foreach (string name in names)
        {
            if (File.Exists(Path.Combine(dataRoot, name)))
                found.Add(name);
        }
        return found;
    }

    private static string? _isolatedRoot;

    /// <summary>
    /// 自测隔离：把数据根切到临时目录，后续 <c>configs/</c> / <c>logs/</c> / <c>actions/</c> /
    /// <c>ai/</c> / <c>cache/</c> 等全部落在这里，绝不写 exe 所在目录或仓库根（用户配置 / 发布包都不碰）。
    /// </summary>
    internal static void IsolateDataRoot(string root) => _isolatedRoot = Path.GetFullPath(root);

    /// <summary>
    /// 自测 / 冒烟临时切换数据根，到作用域结束还原（用于整包备份导入这类改全局数据根路径的用例）。
    /// </summary>
    internal static IDisposable UseDataRootForTests(string root)
    {
        string? previous = _isolatedRoot;
        _isolatedRoot = Path.GetFullPath(root);
        return new DataRootScope(() => _isolatedRoot = previous);
    }

    private sealed class DataRootScope(Action restore) : IDisposable
    {
        private bool _disposed;
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            restore();
        }
    }

    private static string? _instanceKey;

    /// <summary>
    /// 本数据根的运行期标识（路径哈希取 12 位十六进制）：进命名互斥体与链路管道名，
    /// 让开发版（仓库根）与发布版（安装目录）各用一套宿主，谁也不占谁的。
    /// </summary>
    public static string InstanceKey => _instanceKey ??= ComputeInstanceKey();

    private static string ComputeInstanceKey()
    {
        // Windows 路径大小写不敏感：同一个目录换个写法（C:\x 与 c:\X）要得到同一个 key。
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(DataRoot.ToUpperInvariant()));
        return Convert.ToHexString(hash.AsSpan(0, 6)).ToLowerInvariant();
    }

    /// <summary>用户资源目录（脚本 / 程序 / 素材），位于数据根下。</summary>
    public static string ResourceDir => Path.Combine(DataRoot, "resources");

    /// <summary>自定义动作图标库（<c>&lt;slug&gt;-&lt;sha16&gt;.png</c>），位于数据根下，归用户资产，随备份 / 单动作导出。</summary>
    public static string IconsDir => Path.Combine(DataRoot, "icons");

    /// <summary>速记目录，位于数据根下（速记与备份共用同一路径）。</summary>
    public static string NotesDir => Path.Combine(DataRoot, "速记");

    /// <summary>局域网共享的共享区（清单 + 文件 + 收件箱），位于数据根下，不进备份。</summary>
    public static string ShareDir => Path.Combine(DataRoot, "share");

    /// <summary>界面宿主的意图目录（<c>intent.txt</c>），位于数据根下，不进备份。</summary>
    public static string UiHostDir => Path.Combine(DataRoot, "ui-host");

    /// <summary>运行日志目录，位于数据根下（已 gitignore，按天分文件）。</summary>
    public static string LogsDir => Path.Combine(DataRoot, "logs");

    /// <summary>全局子动作库，位于数据根下（一个子动作一个 JSON 文件）。</summary>
    public static string SubActionsDir => Path.Combine(DataRoot, "subactions");

    /// <summary>跨动作状态目录（「存状态 / 读状态」动作单元），位于数据根下，进备份。</summary>
    public static string StateDir => Path.Combine(DataRoot, "state");

    /// <summary>AI 接入的配置 / 审计 / 知识包，位于数据根下：偏好字段随完整备份，令牌 / 审计 / 知识包 / 调试点志不进备份。</summary>
    public static string AiDir => Path.Combine(DataRoot, "ai");

    /// <summary>本地接口配置 / 令牌 / 审计：位于数据根；偏好字段随完整备份，令牌 / 审计不进备份。</summary>
    public static string ApiDir => Path.Combine(DataRoot, "api");

    /// <summary>AI 草稿暂存区（采纳后才进 <c>actions/</c>），位于数据根下，进备份。</summary>
    public static string StagingDir => Path.Combine(DataRoot, "staging");

    /// <summary>操作指南（一个指南一个目录：<c>guide.json</c> + <c>images/</c>），位于数据根下，进备份。</summary>
    public static string GuidesDir => Path.Combine(DataRoot, "guides");

    /// <summary>采集历史（截图 / 录屏），位于数据根下，进备份。</summary>
    public static string CapturesDir => Path.Combine(DataRoot, "captures");

    /// <summary>桌面贴图（图 + 索引），位于数据根下，进备份。</summary>
    public static string PinsDir => Path.Combine(DataRoot, "pins");

    /// <summary>可整体清空的运行缓存（截图 / 录屏临时文件 / 自动存盘），不进备份。</summary>
    public static string CacheDir => Path.Combine(DataRoot, "cache");

    /// <summary>删除 / 孤儿文件的中转站（保留 30 天），位于数据根下，不进备份。</summary>
    public static string TrashDir => Path.Combine(DataRoot, "trash");

    /// <summary>「立即备份」动作单元没指定目标时的默认导出目录（<c>backups/</c>；不进备份、可整个删）。</summary>
    public static string BackupsDir => Path.Combine(DataRoot, "backups");

    /// <summary>
    /// 完整备份导入产生的旧数据备份根目录（<c>backups/import/</c>；每次导入一组，组内按域放旧目录）。
    /// 位于 <see cref="BackupsDir"/> 下，同样不进备份；列表 / 删除经 <c>BackupService</c>。
    /// </summary>
    public static string ImportBackupsDir => Path.Combine(BackupsDir, "import");

    /// <summary>PP-OCRv6 下载模型，位于数据根下，不进备份。</summary>
    public static string OcrModelsDir => Path.Combine(DataRoot, "ocr-models");

    /// <summary>浏览器桥：扩展副本、Native Host manifest、发现文件、截图 / 下载临时产物。</summary>
    public static string BrowserDir => Path.Combine(DataRoot, "browser");

    /// <summary>随包扩展复制到这里，用户在浏览器里「加载已解压的扩展程序」选它。</summary>
    public static string BrowserExtensionDir => Path.Combine(BrowserDir, "extension");

    /// <summary>Native Host manifest（注册表指向它）。</summary>
    public static string BrowserNativeHostDir => Path.Combine(BrowserDir, "native-host");

    /// <summary>BrowserHost 的发现文件（一个进程一个 JSON）。</summary>
    public static string BrowserHostsDir => Path.Combine(BrowserDir, "hosts");

    /// <summary>网页截图 / 下载等临时产物。</summary>
    /// <summary>网页截图（browser 的 screenshot 操作）。</summary>
    public static string BrowserShotsDir => Path.Combine(BrowserDir, "shots");

    /// <summary>
    /// 动作未指定工作目录时的默认值：数据根（目录不可用时回退桌面）。
    /// launchApp / runCommand 共用，避免两个功能各自默认到不同目录。
    /// </summary>
    public static string DefaultWorkdir() => Directory.Exists(DataRoot)
        ? DataRoot
        : Environment.GetFolderPath(Environment.SpecialFolder.Desktop);

    /// <summary>
    /// 把用户 / AI 写的路径统一成 Windows 形式：展开 <c>%环境变量%</c>、正斜杠转反斜杠；
    /// 绝对路径再走 <see cref="Path.GetFullPath"/>（吃掉 <c>.</c> / <c>..</c> 与重复分隔符）。
    /// </summary>
    /// <remarks>
    /// 相对路径只换分隔符，保留相对语义，不按当前进程工作目录提前解析。
    /// 系统文件对话框（<c>InitialDirectory</c> / <c>FolderName</c>）只认反斜杠，
    /// 而用户和 AI 常写 <c>C:/…</c>；路径进入对话框前一律先过这里。
    /// </remarks>
    public static string NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        string text = Environment.ExpandEnvironmentVariables(path.Trim());
        try
        {
            return Path.IsPathFullyQualified(text)
                ? Path.GetFullPath(text)
                : text.Replace('/', '\\');
        }
        catch
        {
            return text.Replace('/', '\\');
        }
    }

    /// <summary>
    /// 解析动作的工作目录：空 → <see cref="DefaultWorkdir"/>；绝对路径原样；
    /// 相对路径按 <paramref name="basis"/> 决定基准（默认 <see cref="WorkdirBase.auto"/>：先
    /// <paramref name="actionDir"/>（动作自己的目录，<c>actions/&lt;id&gt;</c> 或 <c>staging/&lt;id&gt;</c>）存在就用，
    /// 再退到 LTools 目录）。所以 <c>files</c> / <c>files/sub</c> 在草稿与正式动作里是同一个目录。
    /// 斜杠 / 反斜杠均可（<see cref="NormalizePath"/> / <see cref="Path.GetFullPath"/> 统一为系统分隔符）。
    /// </summary>
    public static string ResolveWorkdir(string? workdir, string? actionDir = null,
        WorkdirBase basis = WorkdirBase.auto)
    {
        if (string.IsNullOrWhiteSpace(workdir)) return DefaultWorkdir();
        string w = workdir.Trim();
        if (Path.IsPathRooted(w)) return NormalizePath(w);   // 绝对路径不参与基准解析，只统一分隔符

        try
        {
            bool hasActionDir = !string.IsNullOrWhiteSpace(actionDir);

            if (basis == WorkdirBase.action && hasActionDir)
                return Path.GetFullPath(Path.Combine(actionDir!, w));

            if (basis == WorkdirBase.root)
                return Path.GetFullPath(Path.Combine(DataRoot, w));

            // auto（以及「指定动作目录但没有动作目录」）：先动作目录，存在才算；再退到 LTools 目录。
            if (hasActionDir)
            {
                string own = Path.GetFullPath(Path.Combine(actionDir!, w));
                if (Directory.Exists(own)) return own;
            }

            string candidate = Path.GetFullPath(Path.Combine(DataRoot, w));
            return Directory.Exists(candidate) ? candidate : NormalizePath(w);
        }
        catch { return NormalizePath(w); }
    }

    /// <summary>「解析基准」参数的文本 → 枚举（认不出按自动）。</summary>
    public static WorkdirBase WorkdirBaseOf(string? text) => (text ?? "").Trim().ToLowerInvariant() switch
    {
        "action" => WorkdirBase.action,
        "root" => WorkdirBase.root,
        _ => WorkdirBase.auto,
    };

    /// <summary>
    /// 解析相对目标：绝对路径原样；相对路径先按**数据根**解析（动作里自动转换出来的相对路径即相对数据根），
    /// 再按工作目录解析，任一存在则返回绝对路径，否则原样返回（裸文件名继续走 PATH，URL / 文档交给 ShellExecute 回退）。
    /// 不依赖目标里有没有 <c>\</c> / <c>/</c>——<c>foo.bat</c> 与 <c>resources/foo.bat</c> 一视同仁。
    /// </summary>
    public static string ResolveTarget(string target, string workdir)
        => ResolvePath(target, workdir, allowDirectory: false);

    /// <summary>同 <see cref="ResolveTarget"/>，但命中项也可以是**目录**（openFolder 用）。
    /// <paramref name="target"/> 为 null / 空时返回空串（调用方按空值报「缺少路径」）。</summary>
    public static string ResolvePath(string? target, string workdir, bool allowDirectory)
    {
        if (string.IsNullOrEmpty(target)) return "";
        if (Path.IsPathRooted(target)) return NormalizePath(target);
        try
        {
            foreach (string baseDir in new[] { DataRoot, workdir })
            {
                if (string.IsNullOrEmpty(baseDir)) continue;
                string candidate = Path.GetFullPath(Path.Combine(baseDir, target));
                if (File.Exists(candidate) || (allowDirectory && Directory.Exists(candidate)))
                    return candidate;
            }
        }
        catch { /* 非法路径字符等，原样返回 */ }
        return target;
    }

    /// <summary>
    /// 把数据根下的**绝对**路径转成相对路径（相对数据根）：浏览 / 保存动作时自动调用，
    /// 让「启动程序」的路径与「工作目录」在备份换机后仍可用。相对路径与数据根之外的路径原样保留；
    /// 恰好是数据根本身 → 空串（= 默认工作目录）。
    /// </summary>
    public static string ToRelativeIfUnderDataRoot(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return path;
        string p = path.Trim();
        if (!Path.IsPathRooted(p)) return p;   // 已是相对路径，原样保留
        string full;
        try { full = Path.GetFullPath(p); }
        catch { return p; }
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(DataRoot));
        if (full.Equals(root, StringComparison.OrdinalIgnoreCase)) return "";
        string prefix = root + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return p;
        return Path.GetRelativePath(root, full);
    }
}
