using System.Drawing;
using System.Drawing.Imaging;
using System.Text;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Features.Script;
using LTools.Native;

namespace LTools.Core.SelfTest;

/// <summary>跨动作单元共用的纯函数：比较、可见性、列表文本、转义、值转换、变量路径。</summary>
internal static class HelperSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("helpers", "比较方式矩阵", CompareMatrix));
        cases.Add(new("helpers", "可见性：选项门槛", VisibilityOptionGating));
        cases.Add(new("helpers", "可见性：附加条件与兜底", VisibilityFallbacks));
        cases.Add(new("helpers", "列表文本解析与显示", ListTextRules));
        cases.Add(new("helpers", "变量写法提示文案与示例", VariableHelpRules));
        cases.Add(new("helpers", "分隔符转义", TextEscapesRules));
        cases.Add(new("helpers", "值转换与真值", ValueRules));
        cases.Add(new("helpers", "变量路径解析", ScopePaths));
        cases.Add(new("helpers", "等待上限：0 / -1 / 有限", TimeoutRules));
        cases.Add(new("helpers", "路径：正斜杠统一 / 文件路径拆起始目录", PathNormalization));
        cases.Add(new("helpers", "自身进程判定：同目录的产品 exe 才算自己", OwnProcessRules));
        cases.Add(new("helpers", "选区取词：模拟复制的前台判定 / 轮询预算 / 剪贴板备份还原", SelectionFallbackRules));
        cases.Add(new("helpers", "动作工作目录：先认动作自己的目录", WorkdirResolution));
        cases.Add(new("helpers", "工作目录解析基准：自动 / 动作目录 / LTools 目录", WorkdirBasis));
        cases.Add(new("helpers", "自测数据根隔离到临时目录，不写 exe 目录", SelftestDataRootIsolated));
        cases.Add(new("helpers", "数据根布局：发布 app/ 标记 / 开发仓库根 / 无标记回退", AppLayoutDataRootResolution));
        cases.Add(new("helpers", "旧布局程序文件残留检测（只告警不删除）", LegacyRootResidueDetection));
        cases.Add(new("helpers", "发布目录实测：app 布局标记与随包资源路径", PublishedLayoutPaths));
        cases.Add(new("helpers", "命令输出解码：UTF-8 优先、OEM 兜底", CommandOutputDecoding));
        cases.Add(new("helpers", "标准输入：代码走管道（脚本单元的基础）", CommandStdin));
        cases.Add(new("helpers", "脚本变量交换：JSON 进 / JSON 出", ScriptVarBridge));
        cases.Add(new("helpers", "脚本单元地基：解释器探测 + 真 PowerShell 跑一段", ScriptHostBasics));
        cases.Add(new("helpers", "PowerShell 版本选择：自动回退 / 指定缺失是前置错误", PowerShellVersionRules));
        cases.Add(new("helpers", "Python helper：类型化变量 / flush / 超时收集", PythonHelperVariables));
        cases.Add(new("helpers", "语法检查：PowerShell 真解析、Python 按语言查", ScriptCheckRules));
        cases.Add(new("helpers", "等出现 / 等消失：done 的判定", WaitModeRules));
        cases.Add(new("helpers", "区域差异：同图 / 改一块 / 尺寸不同 / 容差", ScreenDiffRules));
        cases.Add(new("helpers", "图片参数：动作内落点 / 引用 / 重名", ActionImagePlacement));
    }

    /// <summary>
    /// 路径统一：用户 / AI 写 <c>C:/a/b</c> 与 <c>C:\a\b</c> 一样；
    /// 系统文件对话框的「起始位置」既接受目录，也接受完整目标文件（拆成父目录 + 文件名）。
    /// </summary>
    private static void PathNormalization()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-selftest", "paths-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            string downloads = Path.Combine(root, "Downloads");
            Directory.CreateDirectory(downloads);
            string file = Path.Combine(downloads, "测试数据.xlsx");

            Check.Equal(file, AppPaths.NormalizePath(file.Replace('\\', '/')), "正斜杠绝对路径统一成 Windows 形式");
            Check.Equal(file, AppPaths.NormalizePath(file.Replace('/', '\\')), "反斜杠原样");
            Check.Equal(file, AppPaths.NormalizePath(file), "已经是系统形式的路径不变");

            var target = FilePicker.SplitInitial(file.Replace('\\', '/'));
            Check.Equal(downloads, target.Dir, "完整目标文件 → 父目录");
            Check.Equal("测试数据.xlsx", target.File, "完整目标文件 → 预填文件名");

            var folder = FilePicker.SplitInitial(downloads.Replace('\\', '/'));
            Check.Equal(downloads, folder.Dir, "目录直接可用");
            Check.Equal("", folder.File, "目录不预填文件名");

            var none = FilePicker.SplitInitial("");
            Check.Equal("", none.Dir, "空起始位置");
            Check.Equal("", none.File, "空起始位置没有文件名");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* 文件可能还被占用 */ }
        }
    }

    /// <summary>
    /// 「这是我的窗口吗」：窗口都在 UiHost / ScriptHost / BrowserHost 里，只看 pid 会漏；
    /// 判据 = 同安装目录下的产品 exe（查不到路径 / 查询抛异常都当「不是我们的」）。
    /// </summary>
    private static void OwnProcessRules()
    {
        string self = Environment.ProcessPath ?? "";
        string dir = Path.GetDirectoryName(self) ?? "";
        string other = Path.Combine(Path.GetTempPath(), "ltools-other-" + Guid.NewGuid().ToString("N")[..8]);

        Check.True(SelectionCapture.IsOwnProcess((uint)Environment.ProcessId, _ => null),
            "当前进程的 pid 直接算自己（不看路径）");
        Check.True(SelectionCapture.IsOwnProcess(424242, _ => Path.Combine(dir, "UiHost.exe")),
            "同目录的 UiHost 算自己");
        Check.True(SelectionCapture.IsOwnProcess(424242, _ => Path.Combine(dir, "LTools.ScriptHost.exe")),
            "同目录的 ScriptHost 算自己");

        Check.False(SelectionCapture.IsOwnProcess(424242, _ => Path.Combine(other, "UiHost.exe")),
            "别的目录下的同名 exe 不算自己");
        Check.False(SelectionCapture.IsOwnProcess(424242, _ => Path.Combine(dir, "notepad.exe")),
            "同目录下的别的程序不算自己");
        Check.False(SelectionCapture.IsOwnProcess(424242, _ => null),
            "拿不到路径时不抛，算「不是我们的」");
        Check.False(SelectionCapture.IsOwnProcess(424242, _ => throw new InvalidOperationException("boom")),
            "路径查询抛异常时算「不是我们的」");

        Check.True(Win32.TryGetProcessPath((uint)Environment.ProcessId, out string selfPath)
                   && string.Equals(selfPath, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase),
            "真查一次进程路径：QueryFullProcessImageName 读回自己的 exe");
    }

    /// <summary>
    /// 选区取词的纯逻辑：能不能对前台模拟 Ctrl+C（没有前台窗口时不注入，本产品自己的窗口也照常注入）、
    /// 轮询预算怎么从 <c>timeoutMs</c> 里扣，「备份 → 读 → 还原」在捕获失败 / 还原失败时怎么报告，
    /// 以及真剪贴板里真的把内容放回去。
    /// </summary>
    private static void SelectionFallbackRules()
    {
        var any = new IntPtr(0x1234);
        Check.False(SelectionCapture.ShouldSimulateCopy(IntPtr.Zero), "没有前台窗口时不注入");
        Check.True(SelectionCapture.ShouldSimulateCopy(any), "有前台窗口时注入（本产品自己的窗口也照常模拟复制）");

        Check.Equal(380, SelectionCapture.DefaultTimeoutMs, "默认预算 = 注入 30ms + 停顿 50ms + 轮询 300ms");
        Check.Equal(0, SelectionCapture.PollBudget(0), "预算不足注入与停顿时没有轮询余量");
        Check.Equal(0, SelectionCapture.PollBudget(80), "预算刚好等于注入与停顿时不再轮询");
        Check.Equal(300, SelectionCapture.PollBudget(380), "默认预算用满 300ms 轮询");
        Check.Equal(920, SelectionCapture.PollBudget(1000), "timeoutMs 放大时轮询跟着放大（扣掉注入与停顿）");
        Check.Equal(5000, SelectionCapture.PollBudget(10_000), "轮询最多 5000ms");

        BackupScopeState();
        BackupScopeOnRealClipboard();
    }

    /// <summary>
    /// 捕获 / 还原换成假的，把「剪贴板被占用」与「还原失败」两条边界钉在自测里，
    /// 不靠真剪贴板碰运气。
    /// </summary>
    private static void BackupScopeState()
    {
        int reads = 0;
        var busy = SelectionCapture.WithClipboardBackup(
            () => { reads++; return "read-ok"; },
            capture: () => null);
        Check.Equal(0, reads, "快照拿不到时读回调不执行");
        Check.Equal("", busy.Text, "没执行就没有读结果");
        Check.Equal(SelectionCapture.ClipboardBackupState.Busy, busy.State, "被占用要报「没执行」，不是照样返回空串");

        var snapshot = new NativeClipboard.ClipboardSnapshot();
        var restored = SelectionCapture.WithClipboardBackup(
            () => "read-ok", capture: () => snapshot, restore: _ => true);
        Check.Equal("read-ok", restored.Text, "正常一轮把读结果带出来");
        Check.Equal(SelectionCapture.ClipboardBackupState.Restored, restored.State, "还原成功报「已还原」");

        var failed = SelectionCapture.WithClipboardBackup(
            () => "read-ok", capture: () => snapshot, restore: _ => false);
        Check.Equal("read-ok", failed.Text, "还原失败不影响读结果");
        Check.Equal(SelectionCapture.ClipboardBackupState.RestoreFailed, failed.State, "还原失败单独报出来");

        NativeClipboard.ClipboardSnapshot? seen = null;
        SelectionCapture.WithClipboardBackup(() => "", capture: () => snapshot,
            restore: s => { seen = s; return true; });
        Check.True(ReferenceEquals(snapshot, seen), "写回去的就是同一次捕获的那份快照");
    }

    /// <summary>
    /// 真剪贴板：标记的写入与校验都与 <see cref="NativeClipboard.Capture"/> / <see cref="NativeClipboard.Restore"/>
    /// 同层（Win32），作用域内清空剪贴板后必须还原成写进去的标记。
    /// </summary>
    private static void BackupScopeOnRealClipboard()
    {
        string marker = "ltools-selftest-clip-" + Guid.NewGuid().ToString("N");

        // 用户原来的整份剪贴板（文本 / 图片 / 文件列表都覆盖）：结束后用这份 OLE 数据放回去。
        System.Windows.IDataObject? before = null;
        try { before = System.Windows.Clipboard.GetDataObject(); } catch { /* 被占用：结束时不动剪贴板 */ }

        try
        {
            // 标记写不进去说明剪贴板被占着，这一轮不做，别把「没跑」判成失败。
            if (!NativeClipboard.SetText(marker))
            {
                Check.Note("剪贴板被占用：写不进标记，备份还原用例本轮未执行");
                return;
            }

            SelectionCapture.ClipboardReadResult result = SelectionCapture.WithClipboardBackup(() =>
            {
                NativeClipboard.Clear();
                return "read-ok";
            });

            if (result.State == SelectionCapture.ClipboardBackupState.Busy)
            {
                Check.Note("剪贴板被占用：备份还原用例本轮未执行");
                return;
            }

            Check.Equal("read-ok", result.Text, "备份作用域把读操作的结果带出来");
            Check.Equal(SelectionCapture.ClipboardBackupState.Restored, result.State, "读操作之后把备份还原了");

            bool got = NativeClipboard.TryGetText(out string back);
            Check.True(got, "还原后从剪贴板读得回文本");
            Check.Equal(marker, back, "读操作清空剪贴板后仍还原成用户原来的内容");
        }
        finally
        {
            try
            {
                if (before != null) System.Windows.Clipboard.SetDataObject(before, copy: true);
            }
            catch { /* 还原失败不影响自测结论 */ }
        }
    }

    /// <summary>
    /// 「草稿目录就是工作区」：相对工作目录先按动作自己的目录解析（<c>files</c> 在草稿与采纳后同一个位置），
    /// 再按数据根，最后原样返回交给 shell。
    /// </summary>
    private static void WorkdirResolution()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-selftest", "workdir-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            string actionDir = Path.Combine(root, "actions", "01abc");
            string files = Path.Combine(actionDir, "files");
            string sub = Path.Combine(files, "sub");
            Directory.CreateDirectory(sub);

            Check.Equal(files, AppPaths.ResolveWorkdir("files", actionDir), "相对路径先按动作目录解析");
            Check.Equal(sub, AppPaths.ResolveWorkdir("files/sub", actionDir), "子目录同样按动作目录解析");
            Check.Equal(files, AppPaths.ResolveWorkdir(@"files\sub\..", actionDir), "反斜杠与 .. 都走 Path.GetFullPath");

            string abs = Path.Combine(root, "elsewhere");
            Check.Equal(abs, AppPaths.ResolveWorkdir(abs, actionDir), "绝对路径原样");
            Check.Equal(AppPaths.DefaultWorkdir(), AppPaths.ResolveWorkdir("  ", actionDir), "留空 = 默认工作目录，不跟着动作走");
            Check.Equal("no-such-dir", AppPaths.ResolveWorkdir("no-such-dir", actionDir), "哪都找不到时原样返回");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* 清理失败不影响结论 */ }
        }
    }

    /// <summary>
    /// 自测的数据根必须落在 %TEMP%\ltools-selftest\ 下，不能是 exe 所在目录（发布包自测曾把
    /// configs / logs / actions 等运行期数据写进 publish，随后被打进压缩包覆盖用户配置）。
    /// </summary>
    private static void SelftestDataRootIsolated()
    {
        string root = Path.GetFullPath(AppPaths.DataRoot);
        string expectedBase = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "ltools-selftest"))
            + Path.DirectorySeparatorChar;
        string appDir = Path.GetFullPath(AppPaths.AppDirectory);

        Check.True(root.StartsWith(expectedBase, StringComparison.OrdinalIgnoreCase),
            "数据根位于临时自测目录下");
        Check.False(root.Equals(appDir, StringComparison.OrdinalIgnoreCase),
            "数据根不是 exe 所在目录");
        Check.False(root.StartsWith(appDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
            "数据根不在 exe 所在目录之下");
    }

    /// <summary>
    /// 数据根解析的唯一规则：发布包 <c>&lt;数据根&gt;/app/</c> 带 <c>LTools.app.json</c> 时取上级目录；
    /// 开发布局（仓库根含 LTools.csproj）优先；无标记的测试 / 调试输出退回 exe 目录。
    /// </summary>
    private static void AppLayoutDataRootResolution()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-selftest", "layout-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            string repo = Path.Combine(root, "repo");
            string app = Path.Combine(repo, "app");
            Directory.CreateDirectory(app);
            File.WriteAllText(Path.Combine(app, AppPaths.AppLayoutMarkerName), "{\"layout\":\"data-root/app\"}");

            string expectedRepo = Path.TrimEndingDirectorySeparator(Path.GetFullPath(repo));
            Check.Equal(expectedRepo, AppPaths.ResolveDataRoot(app, repo, isDevLayout: false, hasAppLayoutMarker: true),
                "发布布局：app/ 的上级是数据根");
            Check.Equal(expectedRepo,
                AppPaths.ResolveDataRoot(app + Path.DirectorySeparatorChar, repo, isDevLayout: false, hasAppLayoutMarker: true),
                "尾随分隔符不影响数据根");
            Check.Equal(expectedRepo, AppPaths.ResolveDataRoot(app, repo, isDevLayout: true, hasAppLayoutMarker: true),
                "开发布局优先于发布标记");
            Check.Equal(Path.TrimEndingDirectorySeparator(Path.GetFullPath(app)),
                AppPaths.ResolveDataRoot(app, repo, isDevLayout: false, hasAppLayoutMarker: false),
                "无发布标记：退回 exe 所在目录");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* 清理失败不影响结论 */ }
        }
    }

    /// <summary>旧布局残留检测只读文件名、不删除任何文件；新布局启动日志据此 WARN。</summary>
    private static void LegacyRootResidueDetection()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-selftest", "legacy-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(root);
            Check.Equal(0, AppPaths.FindLegacyRootResidue(root).Count, "干净数据根没有旧程序残留");

            // 根部的 LTools.exe 是合法入口启动器，不再算旧布局残留。
            File.WriteAllText(Path.Combine(root, "LTools.exe"), "");
            File.WriteAllText(Path.Combine(root, "UiHost.exe"), "");
            File.WriteAllText(Path.Combine(root, "LTools.dll"), "");
            File.WriteAllText(Path.Combine(root, "LTools.ScriptHost.exe"), "");
            File.WriteAllText(Path.Combine(root, "configs-marker.txt"), "");
            var found = AppPaths.FindLegacyRootResidue(root);
            Check.False(found.Contains("LTools.exe"), "根部 LTools.exe 是合法启动器，不报旧布局残留");
            Check.True(found.Contains("UiHost.exe") && found.Contains("LTools.dll") && found.Contains("LTools.ScriptHost.exe"),
                "识别数据根下的旧版散落程序文件");
            Check.Equal(3, found.Count, "只报旧版程序文件，不误报启动器 / 其它文件");
            Check.True(File.Exists(Path.Combine(root, "LTools.exe")), "检测不删除 / 不移动用户文件");
            Check.Equal(0, AppPaths.FindLegacyRootResidue(Path.Combine(root, "app")).Count, "app/ 目录内不报旧布局残留");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* 清理失败不影响结论 */ }
        }
    }

    /// <summary>
    /// 在带 <c>LTools.app.json</c> 的发布目录运行时，确认实际布局识别为 <c>app/</c> 的上级，
    /// 且随包资源（OCR / 扩展 / 许可证 / 运行时）仍从程序目录读取；开发构建跳过。
    /// </summary>
    private static void PublishedLayoutPaths()
    {
        string marker = Path.Combine(AppPaths.AppDirectory, AppPaths.AppLayoutMarkerName);
        if (!File.Exists(marker))
        {
            Check.Note("当前不是带 LTools.app.json 的发布目录（开发构建 / 测试工程），跳过发布布局实测");
            return;
        }

        Check.True(AppPaths.IsAppLayout, "带标记的程序目录识别为发布布局");
        string expected = Path.GetFullPath(Path.Combine(AppPaths.AppDirectory, ".."));
        Check.Equal(Path.TrimEndingDirectorySeparator(expected),
            AppPaths.ResolveDataRoot(AppPaths.AppDirectory, AppPaths.RepoRoot, isDevLayout: false, hasAppLayoutMarker: true),
            "发布布局数据根 = app/ 的上级目录");
        string isolatedBase = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "ltools-selftest")) + Path.DirectorySeparatorChar;
        Check.True(Path.GetFullPath(AppPaths.DataRoot).StartsWith(isolatedBase, StringComparison.OrdinalIgnoreCase),
            "自测隔离优先于发布布局");
        Check.True(Directory.Exists(Path.Combine(AppPaths.AppDirectory, "Assets", "Ocr", "ppocrv6")),
            "随包 OCR 模型在程序目录 Assets 下");
        Check.True(File.Exists(Path.Combine(AppPaths.AppDirectory, "browser-extension", "manifest.json")),
            "随包浏览器扩展在程序目录 browser-extension 下");
        Check.True(Directory.Exists(Path.Combine(AppPaths.AppDirectory, "licenses")), "许可证在程序目录 licenses 下");
        Check.True(Directory.Exists(Path.Combine(AppPaths.AppDirectory, "runtime", "autohotkey")),
            "随包运行时在程序目录 runtime 下");
        Check.True(File.Exists(Path.Combine(AppPaths.AppDirectory, "UiHost.exe")), "UiHost.exe 与 LTools.exe 同在程序目录");
        Check.True(File.Exists(Path.Combine(AppPaths.AppDirectory, "LTools.ScriptHost.exe")),
            "LTools.ScriptHost.exe 与 LTools.exe 同在程序目录");
        Check.True(File.Exists(Path.Combine(AppPaths.AppDirectory, "LTools.BrowserHost.exe")),
            "LTools.BrowserHost.exe 与 LTools.exe 同在程序目录");
        string rootDir = Path.GetFullPath(Path.Combine(AppPaths.AppDirectory, ".."));
        string launcher = Path.Combine(rootDir, "LTools.exe");
        Check.True(File.Exists(launcher), "数据根根部有入口启动器 LTools.exe");
        if (File.Exists(launcher))
        {
            string manifestText = Encoding.ASCII.GetString(File.ReadAllBytes(launcher));
            Check.True(manifestText.Contains("requireAdministrator", StringComparison.Ordinal),
                "根部启动器声明 requireAdministrator（与主程序一致，避免双重 UAC）");
            Check.False(manifestText.Contains("level=\"asInvoker\"", StringComparison.Ordinal),
                "根部启动器不能是 asInvoker");
        }
    }

    /// <summary>
    /// 「解析基准」：<c>auto</c> = 先动作目录（存在才算）再 LTools 目录；<c>action</c> / <c>root</c> 是写死的单向，
    /// 与目录存不存在无关（用户明确选了就按它算，找不到再由调用方报「工作目录不存在」）。
    /// </summary>
    private static void WorkdirBasis()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-selftest", "basis-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            string actionDir = Path.Combine(root, "actions", "01abc");
            string files = Path.Combine(actionDir, "files");
            Directory.CreateDirectory(files);

            // 动作目录里有 files：自动与「动作目录」一致。
            Check.Equal(files, AppPaths.ResolveWorkdir("files", actionDir, WorkdirBase.auto), "自动：命中动作目录");
            Check.Equal(files, AppPaths.ResolveWorkdir("files", actionDir, WorkdirBase.action), "指定动作目录");

            // 指定 LTools 目录：不再看动作目录，直接拼在数据根下。
            string underRoot = Path.GetFullPath(Path.Combine(AppPaths.DataRoot, "files"));
            Check.Equal(underRoot, AppPaths.ResolveWorkdir("files", actionDir, WorkdirBase.root), "指定 LTools 目录");

            // 动作目录里没有这个名字：自动那支退到 LTools 目录，那儿也没有就原样返回。
            Check.Equal("no-such-dir", AppPaths.ResolveWorkdir("no-such-dir", actionDir, WorkdirBase.auto),
                "自动：两处都没有就原样返回");

            // 指定动作目录时不做存在性检查，缺了也照样按动作目录拼（报错交给调用方）。
            string missing = Path.Combine(actionDir, "missing");
            Check.Equal(missing, AppPaths.ResolveWorkdir("missing", actionDir, WorkdirBase.action),
                "指定动作目录：不做存在性检查");

            // 没有动作目录时（比如从面板直接跑、资源根为空）「动作目录」退回自动，不会崩。
            Check.Equal(AppPaths.ResolveWorkdir("files", null, WorkdirBase.auto),
                AppPaths.ResolveWorkdir("files", null, WorkdirBase.action),
                "没有动作目录时「动作目录」退回自动");

            // 绝对路径永远不受基准影响。
            string abs = Path.Combine(root, "elsewhere");
            Check.Equal(abs, AppPaths.ResolveWorkdir(abs, actionDir, WorkdirBase.root), "绝对路径无视基准");

            // 参数文本 → 枚举：认不出（含空 / 变量求值失败）按自动。
            Check.Equal(WorkdirBase.auto, AppPaths.WorkdirBaseOf(""), "空 = 自动");
            Check.Equal(WorkdirBase.auto, AppPaths.WorkdirBaseOf(" AUTO "), "大小写与空白不影响自动");
            Check.Equal(WorkdirBase.action, AppPaths.WorkdirBaseOf("action"), "action");
            Check.Equal(WorkdirBase.root, AppPaths.WorkdirBaseOf("root"), "root");
            Check.Equal(WorkdirBase.auto, AppPaths.WorkdirBaseOf("whatever"), "认不出 = 自动");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* 清理失败不影响结论 */ }
        }
    }

    /// <summary>
    /// 标准输入（`CommandRequest.Stdin`）：把一段文本喂给命令，关闭管道 = EOF。
    /// </summary>
    /// <remarks>
    /// 探针用 PowerShell 的 <c>[Console]::In.ReadToEnd()</c>：它只做「把 stdin 原样读回来」，
    /// 而且必须等到 EOF 才返回——正好同时验证「喂进去了」和「末尾关掉了」。
    /// **别再用 <c>sort</c> 当探针**：CI（en-US runner）上它一声不响地什么都不输出，
    /// 而 PowerShell 是 Windows 自带的、行为与 PATH 无关。
    /// </remarks>
    private static void CommandStdin()
    {
        const string probe = "\"%SystemRoot%\\System32\\WindowsPowerShell\\v1.0\\powershell.exe\" "
            + "-NoProfile -NonInteractive -Command \"[Console]::In.ReadToEnd()\"";

        var outcome = CommandRunner.Run(new CommandRequest
        {
            Command = probe,
            Terminal = "direct",
            Capture = true,
            Stdin = "b\na\n",
        }, null);
        Check.True(outcome.Captured, "带标准输入时走捕获模式");
        Check.Equal(0, outcome.ExitCode, "探针正常退出");
        Check.Equal("", outcome.Stderr.Trim(), "探针没有报错（解释器找不到会在这里现形）");
        Check.Equal("b\na", outcome.Stdout.Replace("\r\n", "\n"),
            "标准输入原样到达子进程，且末尾管道关掉（不然 ReadToEnd 会一直等）");

        // 不填标准输入：保持以前的行为（stdin 不重定向）。
        var plain = CommandRunner.Run(new CommandRequest
        {
            Command = "echo hi",
            Terminal = "direct",
            Capture = true,
        }, null);
        Check.Equal("hi", plain.Stdout.Trim(), "没填标准输入时照旧跑");

        // 超过上限直接拒绝，不启动进程。
        bool big = false;
        try
        {
            CommandRunner.Run(new CommandRequest
            {
                Command = probe,
                Terminal = "direct",
                Capture = true,
                Stdin = new string('x', CommandRunner.MaxStdinChars + 1),
            }, null);
        }
        catch (ActionException ex)
        {
            big = true;
            Check.Contains(ex.Message, "太长");
        }
        Check.True(big, "标准输入超过上限要报错");
    }

    /// <summary>
    /// 脚本变量交换（<see cref="ScriptVars"/>）：值以 JSON 进出、类型不丢；
    /// 环境变量由 <see cref="CommandRunner"/> 注入子进程（用 cmd 自己回显路径验证）。
    /// </summary>
    private static void ScriptVarBridge()
    {
        var variables = new Dictionary<string, Value>
        {
            ["文本"] = Value.FromText("中文 ok"),
            ["n"] = Value.FromNumber(41),
            ["flag"] = Value.FromBool(true),
        };

        var env = ScriptVars.Prepare(variables, out string dir);
        try
        {
            string inPath = env[ScriptVars.InEnv];
            string outPath = env[ScriptVars.OutEnv];
            Check.True(File.Exists(inPath), "in.json 写出来了");

            string text = File.ReadAllText(inPath, Encoding.UTF8);
            Check.Contains(text, "中文 ok", "中文原样写（没转成 \\u 转义）");
            Check.Contains(text, "41", "数字按数字写");

            // 模拟脚本：读 in.json、把结果写 out.json（Python / PowerShell 各两行就是全部）。
            File.WriteAllText(outPath, """{"total": 42, "ok": true, "名字": "张三"}""", new UTF8Encoding(false));

            var scope = new VariableScope();
            int count = ScriptVars.Collect(outPath, scope, out string? error);
            Check.Equal(3, count, "三对都写回");
            Check.True(error == null, "正常读回没有错误");
            Check.True(scope.TryGet("total", out Value total) && total.Kind == ValueKind.number,
                "写回的是数字，不是文本");
            Check.True(scope.TryGet("ok", out Value flag) && flag.Kind == ValueKind.@bool,
                "写回的是布尔");
            Check.True(scope.TryGet("名字", out Value name) && name.AsText() == "张三",
                "中文变量名与值");

            // 没写 out.json = 什么都不变，也不是错误。
            File.Delete(outPath);
            Check.Equal(0, ScriptVars.Collect(outPath, new VariableScope(), out string? none),
                "脚本没写 out.json 就什么都不变");
            Check.True(none == null, "没写不算错误");

            // 坏 JSON：返回 0 + 原因（调用方只记警告，不判这一步失败）。
            File.WriteAllText(outPath, "{ 这不是 JSON", new UTF8Encoding(false));
            Check.Equal(0, ScriptVars.Collect(outPath, new VariableScope(), out string? bad), "坏 JSON 返回 0");
            Check.True(bad != null, "坏 JSON 要给出原因");

            // 环境变量真的到了子进程（脚本靠它找两个 JSON）。
            var echo = CommandRunner.Run(new CommandRequest
            {
                Command = "echo %LTOOLS_VARS_OUT%",
                Terminal = "direct",
                Capture = true,
                Env = env,
            }, null);
            Check.Equal(outPath, echo.Stdout.Trim(), "环境变量注入到了子进程");
        }
        finally
        {
            ScriptVars.Cleanup(dir);
            Check.True(!Directory.Exists(dir), "临时目录清掉了（变量里可能有密码）");
        }
    }

    /// <summary>
    /// 脚本单元的地基（<see cref="ScriptHost"/>）：PATH 查找、PowerShell 一定找得到；
    /// 并用真 PowerShell 跑一段「读 in.json → 写 out.json」的脚本，把编码 / 变量两条链路一起验证。
    /// Python 不做真跑（不保证装了），只验「指定了解释器但文件不在」的报错。
    /// </summary>
    private static void ScriptHostBasics()
    {
        string dir = Path.Combine(Path.GetTempPath(), "ltools-selftest",
            "host-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            string fake = Path.Combine(dir, "python.exe");
            File.WriteAllText(fake, "not really an exe");
            Check.Equal(fake, ScriptHost.FindOnPath("python.exe", dir), "PATH 里按名字找到");
            Check.True(ScriptHost.FindOnPath("nope-xyz.exe", dir) == null, "找不到返回 null");
            Check.True(ScriptHost.FindOnPath("python.exe", ";") == null, "空 / 非法 PATH 项跳过");

            var ps = ScriptHost.ResolvePowerShell();
            Check.True(File.Exists(ps.Exe), "PowerShell 解析出来的 exe 真的存在");

            bool missing = false;
            try { ScriptHost.ResolvePython(Path.Combine(dir, "no-python.exe")); }
            catch (ActionException ex)
            {
                missing = true;
                Check.Contains(ex.Message, "不存在");
            }
            Check.True(missing, "指定了解释器但文件不在要报错");

            // 优先级：步骤的「解释器」> 设置里的默认 > 自动。
            Check.Equal(fake, ScriptHost.ResolvePython(fake, null)!.Value.Exe, "步骤里填了就用它");
            Check.Equal(fake, ScriptHost.ResolvePython("", fake)!.Value.Exe, "步骤留空跟随设置里的默认");

            string gone = Path.Combine(dir, "gone.exe");
            (string Exe, string Args)? fallback = ScriptHost.ResolvePython("", gone);
            Check.True(fallback == null
                    || !string.Equals(fallback.Value.Exe, gone, StringComparison.OrdinalIgnoreCase),
                "设置里那条解释器没了要退回自动，不能拿着不存在的路径去跑");

            // py 启动器输出的解析：真实格式带 [-64] / [-32] 标记，路径可能带空格。
            var pyList = ScriptHost.ParsePyList(
                " -V:3.14[-64] *   C:\\Users\\someone\\AppData\\Local\\Python\\pythoncore-3.14-64\\python.exe\r\n"
                + " -V:3.13          D:\\Program Files\\Python313\\python.exe\r\n"
                + " 这一行没有解释器路径\r\n");
            Check.Equal(2, pyList.Count, "py -0p：每行取一个 .exe 路径");
            Check.Equal(@"C:\Users\someone\AppData\Local\Python\pythoncore-3.14-64\python.exe", pyList[0],
                "带 [-64] 标记与多级目录也取得对");
            Check.Equal(@"D:\Program Files\Python313\python.exe", pyList[1], "路径带空格也完整");

            // 真扫一遍本机（不假设装了什么）：每条都在、不重复、不抛。
            List<PythonCandidate> detected = ScriptHost.DetectPython();
            Check.True(detected.All(c => File.Exists(c.Path)), "检测出来的每一条路径都真的存在");
            Check.Equal(detected.Count,
                detected.Select(c => c.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                "同一条解释器不会被列两遍");

            var scope = new VariableScope();
            scope.Set("who", Value.FromText("世界"));
            // 只断言 ASCII（路径）：中文是否乱码取决于这台机器的控制台代码页，
            // 中文本身走 JSON 文件的那条路验证（值写回的作用域断言在下面）。
            var result = ScriptHost.Run(ScriptLanguage.powershell,
                "Write-Output $env:LTOOLS_VARS_OUT\n"
                + "$v = Get-Content $env:LTOOLS_VARS_IN -Raw | ConvertFrom-Json\n"
                + "@{ total = ([int]$v.who.Length + 40); who = $v.who } | ConvertTo-Json | "
                + "Set-Content $env:LTOOLS_VARS_OUT -Encoding utf8\n",
                null, dir, 60_000, scope, null);

            Check.Equal(0, result.Outcome.ExitCode, "PowerShell 脚本正常结束");
            Check.Contains(result.Outcome.Stdout, "out.json", "脚本的 stdout 收到了（代码确实从标准输入进去了）");
            Check.Equal(2, result.VariablesWritten, "out.json 里的两个变量都写回了");
            Check.True(scope.TryGet("total", out Value total) && Math.Abs(total.NumberValue - 42) < 0.001,
                "算出来的数字写回了（世界 = 2 个字，+40 = 42）");
            Check.True(scope.TryGet("who", out Value who) && who.AsText() == "世界", "中文变量值（走 UTF-8 的 JSON，不经控制台）写回了");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* 清理失败不影响结论 */ }
        }
    }

    /// <summary>
    /// <c>script.powershell</c> 的版本选项：默认自动优先 pwsh 7、其次 5.1；显式选版本但本机缺失时
    /// 校验 / 执行 / 语法检查都按前置条件报清楚，不静默换成另一个版本。路径探测用假定位器，不依赖本机安装。
    /// </summary>
    private static void PowerShellVersionRules()
    {
        UnitSpec spec = StepRegistry.Default.Get("script.powershell").Spec;
        InputSpec version = spec.Inputs.Single(input => input.Key == "version");
        Check.Equal(InputEditor.enumList, version.Editor, "PowerShell 版本用枚举下拉");
        Check.Equal("PowerShell 版本", version.Label, "参数标签是「PowerShell 版本」");
        Check.Equal("auto", version.Default?.AsText(), "版本默认是自动");
        Check.Equal("auto,pwsh7,pwsh5", string.Join(",", version.Options ?? Array.Empty<string>()),
            "版本选项只有自动 / PowerShell 7 / Windows PowerShell 5.1");
        Check.False(version.Advanced, "版本选项放在常规参数，不藏进高级参数");
        Check.Contains(version.Labels?["auto"] ?? "", "自动", "自动选项文案写清自动");
        Check.Equal("PowerShell 7（pwsh）", version.Labels?["pwsh7"] ?? "", "7 的界面文案带 pwsh");
        Check.Equal("Windows PowerShell 5.1（powershell.exe）", version.Labels?["pwsh5"] ?? "",
            "5.1 的界面文案带 powershell.exe");

        Check.Equal("auto", ScriptHost.NormalizePowerShellVersion(null), "没写版本 = 自动");
        Check.Equal("auto", ScriptHost.NormalizePowerShellVersion(""), "空字符串 = 自动");
        Check.Equal("pwsh7", ScriptHost.NormalizePowerShellVersion("PWSH7"), "版本键大小写不敏感");
        Check.Equal("pwsh5", ScriptHost.NormalizePowerShellVersion("pwsh5"), "5.1 键原样");
        ActionException badVersion = Check.Throws<ActionException>(
            () => ScriptHost.NormalizePowerShellVersion("7"), "不认识的版本值按前置条件报错");
        Check.Equal(ActionErrorKind.precondition, badVersion.Kind, "未知版本是 precondition");
        Check.Contains(badVersion.Message, "pwsh7", "未知版本提示可选英文键");

        const string path7 = @"C:\fake\pwsh.exe";
        const string path5 = @"C:\fake\powershell.exe";
        static string? Both(string key) => key == "pwsh7" ? path7 : key == "pwsh5" ? path5 : null;
        static string? Only5(string key) => key == "pwsh5" ? path5 : null;
        static string? Only7(string key) => key == "pwsh7" ? path7 : null;
        static string? None(string key) => null;

        var both = ScriptHost.ResolvePowerShell("auto", Both);
        Check.Equal(path7, both.Exe, "自动优先 PowerShell 7");
        Check.Equal("-NoProfile -NonInteractive -Command -", both.Args, "执行参数与旧版一致（stdin 走 -Command -）");
        Check.Equal(path7, ScriptHost.ResolvePowerShell("pwsh7", Both).Exe, "指定 7 用 pwsh");
        Check.Equal(path5, ScriptHost.ResolvePowerShell("pwsh5", Both).Exe, "指定 5.1 用 powershell.exe");
        Check.Equal(path5, ScriptHost.ResolvePowerShell(null, Only5).Exe, "自动在没有 7 时回退 5.1");
        Check.Equal(path5, ScriptHost.ResolvePowerShell("auto", Only5).Exe, "显式自动同样回退 5.1");

        ActionException missing7 = Check.Throws<ActionException>(
            () => ScriptHost.ResolvePowerShell("pwsh7", Only5), "指定 7 但本机只有 5.1 要报前置错误");
        Check.Equal(ActionErrorKind.precondition, missing7.Kind, "缺 PowerShell 7 是 precondition");
        Check.Contains(missing7.Message, "PowerShell 7");
        Check.Contains(missing7.Message, "改回", "提示可以改回自动");

        ActionException missing5 = Check.Throws<ActionException>(
            () => ScriptHost.ResolvePowerShell("pwsh5", Only7), "指定 5.1 但本机只有 7 要报前置错误");
        Check.Equal(ActionErrorKind.precondition, missing5.Kind, "缺 Windows PowerShell 5.1 是 precondition");
        Check.Contains(missing5.Message, "Windows PowerShell 5.1");
        Check.Contains(missing5.Message, "改回", "提示可以改回自动");

        ActionException missingBoth = Check.Throws<ActionException>(
            () => ScriptHost.ResolvePowerShell("auto", None), "自动也找不到任何 PowerShell 时报前置错误");
        Check.Equal(ActionErrorKind.precondition, missingBoth.Kind, "都没有是 precondition");

        using (ScriptHost.UsePowerShellLocatorForTests(Only5))
        {
            ActionException execMissing = Check.Throws<ActionException>(
                () => ScriptHost.Run(ScriptLanguage.powershell, "Write-Output 1", null, "", 5000,
                    new VariableScope(), null, "pwsh7"),
                "执行时选了缺失的 7 按前置条件失败");
            Check.Equal(ActionErrorKind.precondition, execMissing.Kind, "执行缺失版本是 precondition");
            Check.Contains(execMissing.Message, "PowerShell 7");

            ScriptCheckResult checkMissing = ScriptCheck.PowerShell("Write-Output 1", "pwsh7");
            Check.True(!checkMissing.Ok, "检查语法也按所选版本解析");
            Check.Contains(checkMissing.Message, "PowerShell 7", "检查语法的缺失提示与执行一致");

            ScriptCheckResult viaOptions = CodeCheck.Run(CodeCheckKind.powershell, "Write-Output 1",
                new CodeCheckOptions(null, null, false, "pwsh7"));
            Check.True(!viaOptions.Ok && viaOptions.Message.Contains("PowerShell 7", StringComparison.Ordinal),
                "CodeCheckOptions 把 PowerShell 版本传给语法检查");

            var bad = new ActionProgram { Name = "PowerShell 版本校验" };
            bad.Steps.Add(Step.Of("script.powershell")
                .WithText("code", "Write-Output 1")
                .WithText("version", "pwsh7"));
            ActionValidationResult badResult = ActionValidator.Validate(bad, null, null, draftCheck: false);
            Check.True(badResult.Issues.Any(issue => issue.Severity == IssueSeverity.error
                                                    && issue.Key == "version"
                                                    && issue.Message.Contains("PowerShell 7", StringComparison.Ordinal)),
                "步骤校验：显式选了缺失版本报 error");

            var good = new ActionProgram { Name = "PowerShell 版本校验通过" };
            good.Steps.Add(Step.Of("script.powershell")
                .WithText("code", "Write-Output 1")
                .WithText("version", "pwsh5"));
            ActionValidationResult goodResult = ActionValidator.Validate(good, null, null, draftCheck: false);
            Check.False(goodResult.Issues.Any(issue => issue.Severity == IssueSeverity.error && issue.Key == "version"),
                "步骤校验：选的版本本机存在就通过");

            var old = new ActionProgram { Name = "旧 PowerShell 动作" };
            old.Steps.Add(Step.Of("script.powershell").WithText("code", "Write-Output 1"));
            ActionValidationResult oldResult = ActionValidator.Validate(old, null, null, draftCheck: false);
            Check.False(oldResult.Issues.Any(issue => issue.Severity == IssueSeverity.error && issue.Key == "version"),
                "旧动作没写 version：校验保持原样，运行期按自动解析");
        }
    }

    /// <summary>
    /// <c>script.python</c> 的 <c>ltools</c> helper：从 <c>in.json</c> 读、类型化写、显式 flush；
    /// 超时被强杀时已 flush 的变量仍要被 <see cref="ScriptHost.Run"/> 收回来。
    /// </summary>
    private static void PythonHelperVariables()
    {
        if (ScriptHost.ResolvePython() == null)
        {
            Check.Note("跳过 Python helper：这台机器没有 Python");
            return;
        }

        string dir = Path.Combine(Path.GetTempPath(), "ltools-selftest", "python-helper-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(dir);
            string? helper = PythonHelper.EnsureDirectory();
            Check.True(helper != null && File.Exists(Path.Combine(helper, "ltools", "__init__.py")),
                "helper 落到缓存目录");
            Check.Contains(File.ReadAllText(Path.Combine(helper!, "ltools", "__init__.py"), Encoding.UTF8),
                "def flush", "helper 有 flush API");

            var scope = new VariableScope();
            scope.Set("who", Value.FromText("世界"));

            const string code = """
from ltools import vars as v
v.set("text", "多行\n中文")
v.set("num", 42.5)
v.set("flag", True)
v.set("items", [1, "two", False])
v.set("obj", {"a": 1, "b": [2, 3]})
v.set("echo", str(v.get("who")) + "!")
v.set("has_who", "who" in v.list())
v.set("item_count", len(v.items()))
print("helper-ok", v.flush())
""";
            ScriptRunResult result = ScriptHost.Run(ScriptLanguage.python, code,
                null, dir, 60_000, scope, null);

            Check.Equal(0, result.Outcome.ExitCode, "helper 脚本正常结束：" + result.Outcome.Stderr);
            Check.Contains(result.Outcome.Stdout, "helper-ok True", "flush 返回 True");
            Check.True(scope.TryGet("text", out Value text) && text.AsText() == "多行\n中文", "多行中文原样写回");
            Check.True(scope.TryGet("num", out Value num) && Math.Abs(num.NumberValue - 42.5) < 0.001,
                "数字不丢");
            Check.True(scope.TryGet("flag", out Value flag) && flag.AsBool(), "布尔不丢");
            Check.True(scope.TryGet("items", out Value items) && items.Kind == ValueKind.list
                                                              && items.Items.Count == 3
                                                              && items.Items[1].AsText() == "two",
                "列表不丢");
            Check.True(scope.TryGet("obj", out Value obj) && obj.Kind == ValueKind.@object
                                                           && obj.Members.ContainsKey("b"),
                "对象不丢");
            Check.True(scope.TryGet("echo", out Value echo) && echo.AsText() == "世界!", "读变量");
            Check.True(scope.TryGet("has_who", out Value hasWho) && hasWho.AsBool(), "list() 包含变量名");
            Check.True(result.VariablesWritten >= 8, "写回个数：" + result.VariablesWritten);

            var timed = new VariableScope();
            bool timedOut = false;
            try
            {
                ScriptHost.Run(ScriptLanguage.python,
                    "from ltools import vars\nvars.set(\"early\", \"1\")\nvars.flush()\n"
                    + "import time\ntime.sleep(30)\n",
                    null, dir, 1_500, timed, null);
            }
            catch (ActionException ex) when (ex.Kind == ActionErrorKind.timeout)
            {
                timedOut = true;
            }

            Check.True(timedOut, "超时要报 timeout");
            Check.True(timed.TryGet("early", out Value early) && early.AsText() == "1",
                "超时 / 强杀时已 flush 的变量仍要收回");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* 清理失败不影响结论 */ }
        }
    }

    /// <summary>
    /// 「检查语法」按语言分流（<see cref="ScriptCheck"/>）：PowerShell 一定在，真解析一遍；
    /// Python 有运行时就真解析，没有就给人话（两种都算通过——不把环境差异当失败）。
    /// </summary>
    private static void ScriptCheckRules()
    {
        // 分流本身（用户报过的那个 bug：Python 单元被当成 AHK 去解析）。
        Check.Equal(CodeCheckKind.python, CodeCheck.KindOf("script.python"), "Python 单元用 Python 的检查器");
        Check.Equal(CodeCheckKind.powershell, CodeCheck.KindOf("script.powershell"), "PowerShell 单元用 PowerShell 的检查器");
        Check.Equal(CodeCheckKind.ahk, CodeCheck.KindOf("script.ahk"), "AHK 单元照旧");
        Check.Equal(CodeCheckKind.csharp, CodeCheck.KindOf("script.csharp"), "C# 单元照旧");
        Check.Equal(CodeCheckKind.none, CodeCheck.KindOf("text.process"), "没有检查器的单元 = 不显示按钮");
        Check.Equal(CodeCheckKind.none, CodeCheck.KindOf(null), "空键 = 不显示按钮");

        ScriptCheckResult ok = ScriptCheck.PowerShell("Write-Output 1\n");
        Check.True(ok.Ok, "PowerShell 语法检查：正常代码通过（" + ok.Message + "）");

        ScriptCheckResult bad = ScriptCheck.PowerShell("if ( {\n");
        Check.True(!bad.Ok, "PowerShell 语法检查：坏代码要报错");
        Check.True(bad.Message.Trim().Length > 0, "坏代码要带原因");

        if (ScriptHost.ResolvePython() != null)
        {
            ScriptCheckResult pyOk = ScriptCheck.Python("import sys\nprint(sys.version)\n");
            Check.True(pyOk.Ok, "Python 语法检查：正常代码通过（" + pyOk.Message + "）");

            ScriptCheckResult pyBad = ScriptCheck.Python("def (:\n");
            Check.True(!pyBad.Ok, "Python 语法检查：坏代码要报错");
        }
        else
        {
            ScriptCheckResult py = ScriptCheck.Python("print(1)\n");
            Check.True(!py.Ok && py.Message.Contains("找不到 Python"),
                "没装 Python 时「检查语法」要给一句人话");
        }
    }

    /// <summary>捕获输出的解码：UTF-8 解不通才走 OEM；GBK 的合法-UTF-8 字节不能被解成乱码。</summary>
    private static void CommandOutputDecoding()
    {
        Check.Equal("", CommandRunner.DecodeOutput(Array.Empty<byte>()), "空输出");
        Check.Equal("ok", CommandRunner.DecodeOutput("ok"u8.ToArray()), "ASCII 原样");
        Check.Equal("中文 ok", CommandRunner.DecodeOutput(Encoding.UTF8.GetBytes("中文 ok")), "UTF-8 原样");
        Check.Equal("中文", CommandRunner.DecodeOutput([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("中文")]), "去掉 BOM");

        // 「中文」的 GBK 是 D6 D0 CE C4：这两个字节对**刚好是合法 UTF-8**（אτ），不能因此判成 UTF-8。
        // 期望值取决于本机 OEM 代码页，所以只在中文 Windows（936）上断言具体文字。
        byte[] gbk = [0xD6, 0xD0, 0xCE, 0xC4];
        if (System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage == 936)
            Check.Equal("中文", CommandRunner.DecodeOutput(gbk), "GBK 中文按 OEM 解，不被「合法 UTF-8」骗过去");

        Check.Equal("中文", CommandRunner.DecodeOutput(Encoding.UTF8.GetBytes("中文")), "真 UTF-8 中文仍按 UTF-8");
    }

    /// <summary>「最多等待毫秒」的三种语义（<see cref="Timeouts"/>）：-1 是不限，0 是只做一次。</summary>
    private static void TimeoutRules()
    {
        Check.Equal(0, Timeouts.Normalize(0), "0 = 只做一次");
        Check.Equal(Timeouts.Unlimited, Timeouts.Normalize(-1), "-1 = 一直等");
        Check.Equal(Timeouts.Unlimited, Timeouts.Normalize(-90), "任何负数都当不限");
        Check.Equal(250, Timeouts.Normalize(250), "正常值原样");
        Check.Equal(Timeouts.MaxMs, Timeouts.Normalize(9_999_999), "超过 10 分钟夹到上限");
        Check.Equal(Timeouts.MaxMs, Timeouts.Normalize(600_000), "上限本身保留");

        Check.Equal(0, Timeouts.Loop(0), "循环期限：0 立刻到点");
        Check.Equal(int.MaxValue, Timeouts.Loop(-1), "循环期限：不限不会先到");
        Check.Equal(1000, Timeouts.Loop(1000), "循环期限：有限值原样");

        Check.Contains(Timeouts.DescribeWait(-1), "一直等");
        Check.Contains(Timeouts.DescribeWait(1500), "1500");
        Check.Equal("", Timeouts.DescribeWait(0), "只做一次时不说等了多久");

        // —— 命中类动作单元的「直到找到」开关（Timeouts.FromArgs）——
        var untilFound = new StepArgs(
            new Dictionary<string, Value>
            {
                ["untilFound"] = Value.FromBool(true),
                ["timeoutMs"] = Value.FromNumber(0),
            },
            new[] { "untilFound", "timeoutMs" });
        Check.Equal(Timeouts.Unlimited, Timeouts.FromArgs(untilFound), "勾「直到找到」= 一直找（盖过 timeoutMs）");

        var timed = new StepArgs(
            new Dictionary<string, Value>
            {
                ["untilFound"] = Value.FromBool(false),
                ["timeoutMs"] = Value.FromNumber(1500),
            },
            new[] { "untilFound", "timeoutMs" });
        Check.Equal(1500, Timeouts.FromArgs(timed), "不勾「直到找到」按 timeoutMs");

        var unset = new StepArgs(new Dictionary<string, Value>(), Array.Empty<string>());
        Check.Equal(0, Timeouts.FromArgs(unset), "两个都没写 = 只查一次");
        Check.Equal(Timeouts.Unlimited, Timeouts.FromArgs(new StepArgs(
            new Dictionary<string, Value> { ["untilFound"] = Value.FromBool(true) },
            new[] { "untilFound" })), "只勾开关、没写等待时间也一直找");
    }

    private static void CompareMatrix()
    {
        // 全部 15 个比较方式，逐一断言成立 / 不成立，以及取反后翻转。
        var ctx = new StepContext(
            new ActionEngine(),
            new ActionRunState(new ActionRunOptions(), new ActionProgram()),
            new VariableScope(),
            Step.Of("flow.if"));

        bool Row(Value left, string op, Value right, bool negate = false)
        {
            var set = new ConditionSet();
            set.Rows.Add(ConditionRow.Of(StepArg.FromValue(left), op, StepArg.FromValue(right), negate));
            return FlowUnits.Compare.Satisfied(set, ctx, "如果");
        }

        // equals / notEquals / contains / notContains / startsWith / endsWith / regex
        var hello = Value.FromText("Hello");
        Check.True(FlowUnits.Compare.Test(Value.FromNumber(3), "equals", Value.FromText("3")), "equals：数字与文本宽松相等");
        Check.False(FlowUnits.Compare.Test(Value.FromNumber(3), "equals", Value.FromNumber(4)), "equals：不相等");
        Check.True(FlowUnits.Compare.Test(Value.FromNumber(3), "notEquals", Value.FromText("4")), "notEquals：不相等");
        Check.False(FlowUnits.Compare.Test(Value.FromNumber(3), "notEquals", Value.FromText("3")), "notEquals：相等不成立");
        Check.True(FlowUnits.Compare.Test(hello, "contains", Value.FromText("ell")), "contains：包含（忽略大小写）");
        Check.False(FlowUnits.Compare.Test(hello, "contains", Value.FromText("xyz")), "contains：不包含");
        Check.True(FlowUnits.Compare.Test(hello, "notContains", Value.FromText("xyz")), "notContains：不包含（忽略大小写）");
        Check.False(FlowUnits.Compare.Test(hello, "notContains", Value.FromText("ell")), "notContains：包含不成立");
        Check.True(FlowUnits.Compare.Test(Value.FromText("abc"), "startsWith", Value.FromText("AB")), "startsWith：前缀忽略大小写");
        Check.False(FlowUnits.Compare.Test(Value.FromText("abc"), "startsWith", Value.FromText("bc")), "startsWith：前缀不符");
        Check.True(FlowUnits.Compare.Test(Value.FromText("abc"), "endsWith", Value.FromText("bc")), "endsWith：后缀");
        Check.False(FlowUnits.Compare.Test(Value.FromText("abc"), "endsWith", Value.FromText("ab")), "endsWith：后缀不符");
        Check.True(FlowUnits.Compare.Test(Value.FromText("a1b2"), "regex", Value.FromText("\\d")), "regex：正则命中");
        Check.False(FlowUnits.Compare.Test(Value.FromText("abc"), "regex", Value.FromText("\\d")), "regex：不命中");

        // isEmpty / isNotEmpty（显式否定与取反都可用）
        Check.True(FlowUnits.Compare.Test(Value.FromList(), "isEmpty", Value.Empty), "isEmpty：空列表");
        Check.False(FlowUnits.Compare.Test(Value.FromText("x"), "isEmpty", Value.Empty), "isEmpty：非空文本为假");
        Check.True(FlowUnits.Compare.Test(Value.FromText("x"), "isNotEmpty", Value.Empty), "isNotEmpty：非空文本");
        Check.False(FlowUnits.Compare.Test(Value.FromList(), "isNotEmpty", Value.Empty), "isNotEmpty：空列表不成立");
        Check.True(Row(Value.FromText("x"), "isEmpty", Value.Empty, negate: true), "isEmpty + 取反 = 非空");
        Check.True(Row(Value.FromList(), "isNotEmpty", Value.Empty, negate: true), "isNotEmpty + 取反 = 为空");
        Check.True(Row(Value.FromText("a"), "equals", Value.FromText("b"), negate: true), "equals + 取反 = 不等于");
        Check.True(Row(hello, "contains", Value.FromText("xyz"), negate: true), "contains + 取反 = 不包含");

        // 数值比较
        Check.True(FlowUnits.Compare.Test(Value.FromNumber(3), "greater", Value.FromNumber(2)), "greater");
        Check.False(FlowUnits.Compare.Test(Value.FromNumber(2), "greater", Value.FromNumber(2)), "greater：相等不成立");
        Check.True(FlowUnits.Compare.Test(Value.FromNumber(2), "less", Value.FromNumber(3)), "less");
        Check.False(FlowUnits.Compare.Test(Value.FromNumber(3), "less", Value.FromNumber(3)), "less：相等不成立");
        Check.True(FlowUnits.Compare.Test(Value.FromNumber(3), "greaterOrEqual", Value.FromNumber(3)), "greaterOrEqual");
        Check.False(FlowUnits.Compare.Test(Value.FromNumber(2), "greaterOrEqual", Value.FromNumber(3)), "greaterOrEqual：小于不成立");
        Check.True(FlowUnits.Compare.Test(Value.FromNumber(3), "lessOrEqual", Value.FromNumber(3)), "lessOrEqual");
        Check.False(FlowUnits.Compare.Test(Value.FromNumber(4), "lessOrEqual", Value.FromNumber(3)), "lessOrEqual：大于不成立");

        // isTrue：布尔 / 数字 / 列表 / 对象 / 文本既有真值语义
        Check.True(FlowUnits.Compare.Test(Value.FromBool(true), "isTrue", Value.Empty), "isTrue：true");
        Check.False(FlowUnits.Compare.Test(Value.FromBool(false), "isTrue", Value.Empty), "isTrue：false");
        Check.True(FlowUnits.Compare.Test(Value.FromNumber(1), "isTrue", Value.Empty), "isTrue：非 0 数字");
        Check.False(FlowUnits.Compare.Test(Value.FromNumber(0), "isTrue", Value.Empty), "isTrue：0 为假");
        Check.True(FlowUnits.Compare.Test(Value.FromList(new[] { Value.FromText("a") }), "isTrue", Value.Empty), "isTrue：非空列表");
        Check.False(FlowUnits.Compare.Test(Value.FromList(), "isTrue", Value.Empty), "isTrue：空列表");
        Check.True(FlowUnits.Compare.Test(Value.FromText("yes"), "isTrue", Value.Empty), "isTrue：yes 算真");
        Check.False(FlowUnits.Compare.Test(Value.FromText("0"), "isTrue", Value.Empty), "isTrue：0 文本算假");
        Check.True(Row(Value.FromBool(false), "isTrue", Value.Empty, negate: true), "isTrue + 取反 = 为假");
        Check.True(FlowUnits.Compare.Test(Value.FromBool(false), "isFalse", Value.Empty), "isFalse：false");
        Check.False(FlowUnits.Compare.Test(Value.FromBool(true), "isFalse", Value.Empty), "isFalse：true 不成立");
        Check.True(FlowUnits.Compare.Test(Value.FromNumber(0), "isFalse", Value.Empty), "isFalse：0 为假");
        Check.True(FlowUnits.Compare.Test(
                Value.Object(("active", Value.FromBool(false)), ("text", Value.FromText("x"))),
                "isFalse", Value.Empty), "isFalse：active=false 富对象为假");
        Check.False(FlowUnits.Compare.Test(
                Value.Object(("active", Value.FromBool(true)), ("found", Value.FromBool(false))),
                "isFalse", Value.Empty), "isFalse：active 优先于 found");

        // 真值：对象成员优先级 active → found → flag → 非空（兼顾单元输出对象）
        Check.True(FlowUnits.Compare.Test(Value.Object(("found", Value.FromBool(true))), "isTrue", Value.Empty),
            "isTrue：对象 found 成员");
        Check.False(FlowUnits.Compare.Test(Value.Object(("found", Value.FromBool(false))), "isTrue", Value.Empty),
            "isTrue：对象 found=false");
        Check.True(FlowUnits.Compare.Test(Value.Object(("active", Value.FromBool(true))), "isTrue", Value.Empty),
            "isTrue：对象 active 成员");
        Check.False(FlowUnits.Compare.Test(Value.Object(("active", Value.FromBool(false)), ("text", Value.FromText("x"))),
            "isTrue", Value.Empty), "isTrue：active=false 不被富成员对象误判为真");
        Check.False(FlowUnits.Compare.Test(
                Value.Object(("active", Value.FromBool(false)), ("found", Value.FromBool(true))),
                "isTrue", Value.Empty), "isTrue：active 优先于 found（同时存在时不被 found 误判）");
        Check.True(FlowUnits.Compare.Test(
                Value.Object(("active", Value.FromBool(true)), ("found", Value.FromBool(false))),
                "isTrue", Value.Empty), "isTrue：active=true 优先于 found");
        Check.False(FlowUnits.Compare.Test(
                Value.Object(("flag", Value.FromBool(false)), ("text", Value.FromText("x"))),
                "isTrue", Value.Empty), "isTrue：flag=false 优先于非空");
        Check.True(FlowUnits.Compare.Test(
                Value.Object(("other", Value.FromNumber(1))), "isTrue", Value.Empty),
            "isTrue：无布尔成员的非空对象为真");
        Check.False(FlowUnits.Compare.Test(Value.Object(), "isTrue", Value.Empty), "isTrue：空对象为假");

        // 变量成员路径 ${obj.active} / ${obj.found} 可用，冲突时用它判具体成员
        var scope = new VariableScope();
        scope.Set("obj", Value.Object(
            ("active", Value.FromBool(false)), ("found", Value.FromBool(true)), ("text", Value.FromText("x"))));
        scope.Set("found", Value.FromBool(true));
        var scoped = new StepContext(new ActionEngine(),
            new ActionRunState(new ActionRunOptions(), new ActionProgram()), scope, Step.Of("flow.if"));
        bool VarRow(string path)
        {
            var set = new ConditionSet();
            set.Rows.Add(ConditionRow.Of(StepArg.FromVar(path), "isTrue"));
            return FlowUnits.Compare.Satisfied(set, scoped, "如果");
        }
        Check.False(VarRow("obj.active"), "变量成员路径 ${obj.active} 读到 false");
        Check.True(VarRow("obj.found"), "变量成员路径 ${obj.found} 读到 true");
        Check.True(VarRow("found"), "普通布尔变量仍可判断");

        ActionException bad = Check.Throws<ActionException>(
            () => FlowUnits.Compare.Test(Value.FromText("maybe"), "isTrue", Value.Empty), "非布尔文本应报错");
        Check.Contains(bad.Message, "不是布尔值");
        Check.Contains(bad.Message, "不为空", "文本非空提示改用「不为空」");

        Check.Throws<ActionException>(
            () => FlowUnits.Compare.Test(Value.FromText("a"), "weird", Value.Empty), "未知比较方式应报错");
        foreach (string retired in new[] { "found", "notFound", "active", "notActive" })
        {
            ActionException ex = Check.Throws<ActionException>(
                () => FlowUnits.Compare.Test(Value.FromText("a"), retired, Value.FromText("a")),
                $"旧比较方式「{retired}」不再被识别");
            Check.Contains(ex.Message, "未知比较方式", $"旧比较方式「{retired}」报未知");
        }
    }

    private static void VisibilityOptionGating()
    {
        UnitSpec spec = VisibilitySpec();
        var click = Args(("operation", "click"));
        var drag = Args(("operation", "drag"));

        Check.True(VisibleWhen.IsVisible(spec.Inputs[1], click, spec), "单击：x 可见");
        Check.False(VisibleWhen.IsVisible(spec.Inputs[2], click, spec), "单击：y 不可见");
        Check.True(VisibleWhen.IsVisible(spec.Inputs[2], drag, spec), "拖动：y 可见");

        var missing = Args();
        Check.False(VisibleWhen.IsVisible(spec.Inputs[2], missing, spec), "驱动键缺失时按默认值（单击）判定");

        var unknown = Args(("operation", "weird"));
        Check.True(VisibleWhen.IsVisible(spec.Inputs[2], unknown, spec), "认不出的旧值：受管参数按可见处理，不整片消失");
    }

    private static void VisibilityFallbacks()
    {
        UnitSpec spec = VisibilitySpec();
        var args = Args(("operation", "click"));

        Check.False(VisibleWhen.IsVisible(spec.Inputs[4], args, spec), "附加条件不成立时收起");
        args["flag"] = StepArg.FromBool(true);
        Check.True(VisibleWhen.IsVisible(spec.Inputs[4], args, spec), "附加条件成立时显示");

        var inArgs = Args(("operation", "drag"));
        Check.True(VisibleWhen.IsVisible(spec.Inputs[5], inArgs, spec), "in (...) 语法：命中");
        inArgs["operation"] = StepArg.FromText("weird");
        Check.False(VisibleWhen.IsVisible(spec.Inputs[5], inArgs, spec), "in (...) 语法：不命中");
    }

    private static void ListTextRules()
    {
        Check.Equal(2, ListText.Parse("a,b").Count, "逗号分隔");
        Check.Equal(2, ListText.Parse("a\nb").Count, "换行分隔");
        Check.Equal(0, ListText.Parse("   ").Count, "空白是空列表");
        Check.Equal("a\nb", ListText.Display(Value.FromList(new[] { Value.FromText("a"), Value.FromText("b") })),
            "列表每行一项");

        Check.True(ListText.TryParseDefault(ValueKind.list, "[1,2]", out Value? list, out string error),
            "JSON 数组应能解析：" + error);
        Check.Equal(2, list!.Items.Count, "JSON 数组项数");
        Check.Equal(ValueKind.number, list.Items[0].Kind, "JSON 数组保留类型");

        Check.False(ListText.TryParseDefault(ValueKind.number, "abc", out _, out string numberError), "坏数字应被拦住");
        Check.Contains(numberError, "不是数字");
    }

    private static void VariableHelpRules()
    {
        string syntax = VariableHelp.Syntax;
        Check.Contains(syntax, "${list[0]}", "提示包含列表下标写法");
        Check.Contains(syntax, "从 0 开始", "提示写清下标从 0 开始");
        Check.Contains(syntax, "${obj.name}", "提示包含对象成员写法");
        Check.Contains(syntax, "${list[0].name}", "提示包含嵌套列表项成员写法");
        Check.Contains(syntax, "${obj.items[1]}", "提示包含嵌套对象列表项写法");
        Check.Contains(syntax, ".count", "提示包含列表 .count 写法");
        Check.Contains(syntax, ".length", "提示包含文本 .length 写法");
        Check.Contains(syntax, "整串", "提示说明整串变量保留类型");
        Check.Contains(syntax, "保留列表 / 对象类型", "提示写清整串引用保留列表 / 对象类型");
        Check.Contains(syntax, "拼成字符串", "提示写清夹在文本里会拼成字符串");

        string defaults = VariableHelp.Defaults;
        Check.Contains(defaults, "每行一项或逗号分隔", "提示写清列表默认值的行 / 逗号写法");
        Check.Contains(defaults, "JSON 数组", "提示写清列表含逗号 / 换行 / 嵌套时写 JSON 数组");
        Check.Contains(defaults, "JSON 对象", "提示写清对象默认值写 JSON 对象");
        Check.Contains(defaults, "设置变量", "提示说明「设置变量」不能直接赋列表 / 对象字面量");

        // 提示里的示例必须真能按 ListText 的规则解析（文案跟实现不跑偏）。
        Check.True(ListText.TryParseDefault(ValueKind.list, "[\"a,b\", 1]", out Value? list, out string listError),
            "列表 JSON 示例应能解析：" + listError);
        Check.Equal(2, list!.Items.Count, "列表 JSON 示例项数");
        Check.Equal("a,b", list.Items[0].AsText(), "列表 JSON 示例保留带逗号的项");
        Check.Equal(ValueKind.number, list.Items[1].Kind, "列表 JSON 示例保留数字类型");

        Check.True(ListText.TryParseDefault(ValueKind.list, "a\nb,c", out Value? lines, out string lineError),
            "每行一项 / 逗号分隔示例应能解析：" + lineError);
        Check.Equal(3, lines!.Items.Count, "每行一项 + 逗号混写解析出 3 项");

        Check.True(ListText.TryParseDefault(ValueKind.@object,
                "{\"name\": \"张三\", \"age\": 18}", out Value? obj, out string objectError),
            "对象 JSON 示例应能解析：" + objectError);
        Check.Equal("张三", obj!.Members["name"].AsText(), "对象 JSON 示例成员文本");
        Check.Equal(18d, obj.Members["age"].AsNumber(), "对象 JSON 示例成员数字");
    }

    private static void TextEscapesRules()
    {
        Check.Equal(" ", TextEscapes.Unescape(" "), "空格分隔符原样保留");
        Check.Equal(",", TextEscapes.Unescape(","), "逗号分隔符原样保留");
        Check.Equal("\n", TextEscapes.Unescape(@"\n"), "\\n 是换行");
        Check.Equal("\r\n", TextEscapes.Unescape(@"\r\n"), "\\r\\n 是 Windows 换行");
        Check.Equal("\t", TextEscapes.Unescape(@"\t"), "\\t 是制表符");
        Check.Equal(@"\n", TextEscapes.Unescape(@"\\n"), "两个反斜杠是一个字面反斜杠 + n");
        Check.Equal(@"\d", TextEscapes.Unescape(@"\d"), "认不出的写法原样保留");
        Check.Equal(@"C:\new", TextEscapes.Unescape(@"C:\\new"), "路径里的转义只按约定还原");
    }

    private static void ValueRules()
    {
        Check.Equal(42d, Value.FromText("42").Coerce(ValueKind.number).AsNumber(), "文本转数字");
        Check.Equal(true, Value.FromText("yes").AsBool(), "yes 是 true");
        Check.Equal(false, Value.FromText("0").AsBool(), "0 是 false");
        Check.Equal("text-member",
            Value.Object(("text", Value.FromText("text-member")), ("x", Value.FromText("1"))).AsText(),
            "对象带 text 成员时按文本用");
        Check.Equal("1", Value.FromNumber(1).AsText(), "整数不带小数点");

        ActionException bad = Check.Throws<ActionException>(
            () => Value.FromText("abc").AsBool(), "非布尔文本转布尔应报错");
        Check.Contains(bad.Message, "不是布尔");
    }

    private static void ScopePaths()
    {
        var scope = new VariableScope();
        scope.Set("name", Value.FromText("阿呆"));
        scope.Set("obj", Value.Object(("a", Value.FromText("x"))));
        scope.Set("items", Value.FromList(new[] { Value.FromText("zero"), Value.FromText("one") }));

        Check.Equal("阿呆", scope.Resolve("name").AsText(), "直接取变量");
        Check.Equal("x", scope.Resolve("obj.a").AsText(), "对象成员");
        Check.Equal("one", scope.Resolve("items[1]").AsText(), "列表下标");
        Check.Equal(2d, scope.Resolve("items.count").AsNumber(), "列表 count");

        ActionException missing = Check.Throws<ActionException>(() => scope.Resolve("nope"), "未定义变量应报错");
        Check.Contains(missing.Message, "未定义变量");

        ActionException badIndex = Check.Throws<ActionException>(
            () => scope.Resolve("items[x]"), "下标不是整数应报错");
        Check.Contains(badIndex.Message, "下标必须是整数");

        var child = new VariableScope(scope);
        Check.Equal("阿呆", child.Resolve("name").AsText(), "子作用域能读到父作用域的变量");
        child.Set("name", Value.FromText("本地"));
        Check.Equal("本地", child.Resolve("name").AsText(), "子作用域同名变量覆盖父作用域");
        Check.Equal("阿呆", scope.Resolve("name").AsText(), "子作用域写入不影响父作用域");
    }

    // ============ 工具 ============

    // ============ 等待语义 / 区域差异 ============

    private static void WaitModeRules()
    {
        Check.True(WaitMode.Satisfied(present: true, gone: false), "等出现：还在 = 等到了");
        Check.False(WaitMode.Satisfied(present: false, gone: false), "等出现：不在 = 没等到");
        Check.True(WaitMode.Satisfied(present: false, gone: true), "等消失：不在 = 等到了");
        Check.False(WaitMode.Satisfied(present: true, gone: true), "等消失：还在 = 没等到");

        // 「找全部」那一类循环：等出现要凑够个数，等消失要一个都没有。
        Check.False(WaitMode.Reached(0, gone: false, minCount: 1), "等出现：0 个不够");
        Check.True(WaitMode.Reached(2, gone: false, minCount: 2), "等出现：凑够 2 个");
        Check.True(WaitMode.Reached(0, gone: true, minCount: 2), "等消失：一个都没有");
        Check.False(WaitMode.Reached(1, gone: true, minCount: 1), "等消失：还剩 1 个不算");
        Check.Equal("出现", WaitMode.Describe(false), "文案：不勾时说「出现」");
        Check.Equal("消失", WaitMode.Describe(true), "文案：勾了说「消失」");
    }

    private static void ScreenDiffRules()
    {
        using Bitmap a = Solid(40, 40, Color.FromArgb(30, 30, 30));
        using Bitmap b = Solid(40, 40, Color.FromArgb(30, 30, 30));

        Check.True(ScreenDiff.Ratio(a, b) < 0.0001, "同色同尺寸 = 0");
        Check.True(ScreenDiff.Ratio(a, b, tolerance: 0) < 0.0001, "容差 0 时同色仍是 0");

        // 改上面 4 行 = 40×4 / (40×40) = 10%
        using (var g = Graphics.FromImage(b)) g.FillRectangle(Brushes.White, 0, 0, 40, 4);
        double ten = ScreenDiff.Ratio(a, b);
        Check.True(Math.Abs(ten - 0.10) < 0.011, $"改 10% 的像素 → 约 0.1（实际 {ten:F3}）");
        Check.True(Math.Abs(ScreenDiff.Ratio(a, b, step: 4) - 0.10) < 0.03, "步长 4 采样仍能测到 10%");

        // 容差把「差一点点的颜色」吸收掉：差 20 × 3 = 60
        using Bitmap c = Solid(40, 40, Color.FromArgb(50, 50, 50));
        Check.True(ScreenDiff.Ratio(a, c, tolerance: 30) < 0.0001, "容差 30（=90）吸收差 60 的整块");
        Check.True(ScreenDiff.Ratio(a, c, tolerance: 5) > 0.99, "容差调到 5（=15）时整块都算变了");

        // 尺寸不同 = 变了（窗口被拉大 / 分辨率变了）
        using Bitmap d = Solid(20, 20, Color.FromArgb(30, 30, 30));
        Check.Equal(1.0, ScreenDiff.Ratio(a, d), "尺寸不同 = 1");
    }

    private static Bitmap Solid(int w, int h, Color color)
    {
        var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(color);
        return bmp;
    }

    private static UnitSpec VisibilitySpec() => new()
    {
        Key = "test.visibility",
        Name = "可见性测试",
        Inputs = new[]
        {
            new InputSpec("operation", "操作", ValueKind.text, InputEditor.enumList,
                Required: true, Default: Value.FromText("click"),
                Options: new[] { "click", "drag" },
                OptionParams: OptionMap.Of(
                    ("click", new[] { "x" }),
                    ("drag", new[] { "x", "y" }))),
            new InputSpec("x", "X", ValueKind.number, InputEditor.number),
            new InputSpec("y", "Y", ValueKind.number, InputEditor.number),
            new InputSpec("flag", "开关", ValueKind.@bool, InputEditor.boolean, Default: Value.FromBool(false)),
            new InputSpec("extra", "附加", ValueKind.text, VisibleWhen: "flag == true"),
            new InputSpec("inParam", "集合判断", ValueKind.text, VisibleWhen: "operation in ('click','drag')"),
        },
    };

    private static Dictionary<string, StepArg> Args(params (string Key, string Value)[] pairs)
    {
        var args = new Dictionary<string, StepArg>(StringComparer.OrdinalIgnoreCase);
        foreach ((string key, string value) in pairs) args[key] = StepArg.FromText(value);
        return args;
    }

    /// <summary>
    /// 编辑期产图（框选 / 选图 / 粘贴）落进动作的 <c>files/</c>，引用写 <c>files/x.png</c>：
    /// 同名同内容复用、同名不同内容加序号、已经在根里的不重复拷。
    /// </summary>
    private static void ActionImagePlacement()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-selftest",
            "img-" + Guid.NewGuid().ToString("N")[..8]);
        string source = Path.Combine(root, "source");
        string files = Path.Combine(root, "actions", "a1", "files");
        try
        {
            Directory.CreateDirectory(source);
            string template = Path.Combine(source, "模板.png");
            File.WriteAllBytes(template, [1, 2, 3, 4]);

            Check.Equal("files/模板.png", ImageLibrary.ImportActionImage(template, files),
                "外部图收进动作，引用写成 files/…");
            Check.True(File.Exists(Path.Combine(files, "模板.png")), "文件真的落进动作目录");

            Check.Equal("files/模板.png", ImageLibrary.ImportActionImage(template, files),
                "同名同内容复用同一个文件");
            Check.Equal(1, Directory.GetFiles(files).Length, "复用不额外占一份");

            File.WriteAllBytes(template, [9, 8, 7, 6, 5]);
            Check.Equal("files/模板-2.png", ImageLibrary.ImportActionImage(template, files),
                "同名不同内容加序号");
            Check.Equal(2, Directory.GetFiles(files).Length, "第二份单独存");

            Check.Equal("files/模板.png",
                ImageLibrary.ImportActionImage(Path.Combine(files, "模板.png"), files),
                "已经在动作里的图直接引用，不重复拷");

            var bitmap = System.Windows.Media.Imaging.BitmapSource.Create(
                2, 2, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null,
                new byte[2 * 2 * 4], 2 * 4);
            string shot = ImageLibrary.SaveActionImage(bitmap, files, "shot");
            string paste = ImageLibrary.SaveActionImage(bitmap, files, "paste");

            Check.True(shot.StartsWith("files/shot-", StringComparison.Ordinal),
                "框选图落动作内，引用是 files/shot-…");
            Check.True(paste.StartsWith("files/paste-", StringComparison.Ordinal),
                "粘贴图落动作内，引用是 files/paste-…");
            Check.True(File.Exists(Path.Combine(files, Path.GetFileName(shot))), "框选图文件在动作目录里");
            Check.True(File.Exists(Path.Combine(files, Path.GetFileName(paste))), "粘贴图文件在动作目录里");

            Check.Equal("files/子目录/a.png", ImageLibrary.ToStoredPath(Path.Combine(files, "子目录", "a.png"), files),
                "根下子目录的引用同样写 files/…");
            Check.Equal(Path.Combine("resources", "a.png"),
                ImageLibrary.ToStoredPath(Path.Combine(ImageLibrary.ResourcesDir, "a.png")),
                "用户资源目录里的图存成数据根相对路径");
            Check.Equal("${__resources}/logo.png",
                ActionVariables.Template(ActionVariables.Resources) + "/logo.png",
                "内置变量模板片段");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* 文件可能仍被占用 */ }
        }
    }
}
