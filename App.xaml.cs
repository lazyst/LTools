using System.ComponentModel;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LTools.Config;
using LTools.Core;
using LTools.Core.Ai;
using LTools.Core.Link;
using LTools.Core.SelfTest;
using LTools.Core.Share;
using LTools.Features;
using LTools.Features.Browser;
using LTools.Features.Running;
using LTools.Features.Api;
using LTools.Features.CapturePro;
using LTools.Features.Floating;
using LTools.Hooks;
using H.NotifyIcon;

namespace LTools;

/// <summary>
/// WPF 应用入口（替代旧 WinForms <c>TrayAppContext</c>）。
/// OnStartup：单实例互斥体 → H.NotifyIcon 托盘 → 装/卸钩子 → 初始化菜单/速记/设置 → 看门狗。
/// 主 UI STA 线程由 WPF Dispatcher 泵送，只负责托盘与所有 WPF 窗口。
/// 2026-11 阶段 2 起：低级键盘 / 鼠标钩子装在另一条专用 STA 线程（<see cref="Hooks.HookDispatcher"/>），
/// 回调在那里同步派发、只做纯数据判定与吞 / 放；WPF 副作用经 <see cref="Ui.Post"/> 排回本线程。
/// 这样设置窗口首帧渲染 / 切页这类同步重活不再把输入消息顶在队列里（见 cache/perf 基线）。
/// </summary>
public partial class App : Application
{
    private const string SingleInstanceMutexName = @"Global\LTools_SingleInstance";
    private static Mutex? _singleInstanceMutex;

    private TaskbarIcon? _tray;
    private TrayMenu? _trayMenu;
    private DispatcherTimer? _watchdog;

    /// <summary>
    /// 正在跑的那份 LTools 是哪一份（版本 + 路径 + 构建时间）。
    /// </summary>
    /// <remarks>
    /// 写进单实例提示：用户常「改了新构建直接双击、跑的其实是旧进程」——提示里报路径与构建时间，
    /// 一眼就能看出测的是不是刚构建的那个 exe。
    /// </remarks>
    private static string DescribeRunningInstances()
    {
        try
        {
            int self = Environment.ProcessId;
            var parts = new System.Collections.Generic.List<string>();
            foreach (System.Diagnostics.Process process in System.Diagnostics.Process.GetProcessesByName("LTools"))
            {
                using (process)
                {
                    if (process.Id == self) continue;

                    string? path = null;
                    try { path = process.MainModule?.FileName; } catch { /* 读不到就只报 pid */ }
                    if (path == null)
                    {
                        parts.Add($"pid {process.Id}");
                        continue;
                    }

                    string version = "";
                    string built = "";
                    try
                    {
                        version = System.Diagnostics.FileVersionInfo.GetVersionInfo(path).FileVersion ?? "";
                        built = File.GetLastWriteTime(path).ToString("MM-dd HH:mm");
                    }
                    catch { /* 版本 / 时间读不到就算了 */ }

                    parts.Add($"{version}（{path}{ (built.Length > 0 ? "，" + built : "") }）");
                }
            }

            return parts.Count > 0 ? string.Join("；", parts) : "另一个 LTools 进程";
        }
        catch (Exception ex)
        {
            AppLog.Warn("App", $"读正在运行的 LTools 失败：{ex.Message}");
            return "另一个 LTools 进程";
        }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 主 UI Dispatcher 先登记：钩子专用线程上的一切 WPF 副作用都靠它投递（见 Core/Ui.cs）。
        Ui.Initialize(Dispatcher);

        // —— 自测（LTools.exe --selftest）：只跑纯逻辑，不建托盘 / 钩子 / 单实例互斥体 ——
        // 与 --mcp-stdio 同一套「分流 + Shutdown(exitCode)」模式，CI 直接跑构建产物。
        if (SelfTestRunner.IsRequested(e.Args))
        {
            int exitCode = SelfTestRunner.Run(e.Args);
            // 生成的 Main 不返回 Application.Run 的值，退出码只能靠 Environment.ExitCode 带出去（CI 只看它）。
            Environment.ExitCode = exitCode;
            Shutdown(exitCode);
            return;
        }

        // —— stdio 桥（LTools.exe --mcp-stdio）：只转发 JSON-RPC，不建托盘 / 钩子 / 单实例互斥体 ——
        // 默认入口是 asInvoker 的 UiHost.exe；这里保留同一模式，供已提权的客户端或手工调试使用。
        if (McpStdioBridge.IsRequested(e.Args))
        {
            Shutdown(McpStdioBridge.Run());
            return;
        }

        // —— UI 线程未捕获异常兑底：记录到崩溃日志并吞掉（常驻输入工具不因单次异常退出）——
        DispatcherUnhandledException += App_DispatcherUnhandledException;

        // —— 单实例 ——
        _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            // 已经有一个 LTools 在跑（常见：改了新构建直接双击，跑的还是旧进程）。
            // **这一步必须在任何副作用之前**：托盘 / 钩子 / 链路令牌 / 拉起宿主都在下面，
            // 第二个进程一旦做了那些事，正在跑的那份就会「快捷键不灵、长按右键不出面板、托盘打不开」。
            string running = DescribeRunningInstances();
            // 这里 AppLog 还没配（它排在单实例检查之后）：信息只能进提示框，别写日志。
            MessageBox.Show(
                $"LTools 已经在运行，本次启动已退出。\n\n正在运行：{running}\n\n" +
                "如果要换用新构建：请先从托盘菜单「退出 LTools」，再重新启动。",
                "LTools", MessageBoxButton.OK, MessageBoxImage.Information);

            // Shutdown 在这一拍（消息泵还没跑起来）并不可靠：必须真的结束进程，
            // 否则留一个没有托盘、没有钩子的空壳，用户会以为「点了没反应」。
            Shutdown(0);
            Environment.Exit(0);
            return;
        }

        // —— 托盘 ——
        BuildTray();

        // 全局下拉框行为：打开时不自动下滚、关闭状态下滚轮转交给页面（见 ComboBoxAssist）
        Views.Controls.ComboBoxAssist.Register();
        // 全局滚轮平滑滚动：所有窗口的 ScrollViewer 一次注册（见 SmoothScroll）
        Views.Controls.SmoothScroll.Register();
        // 全局输入框编辑菜单：TextBox 默认右键菜单换成主题自绘（见 EditContextMenu）
        Views.Controls.EditContextMenu.Register();

        // 窗口圆角：注册一次，之后所有非分层窗口由 DWM 画小圆角（Win10 上自动不生效）
        Views.WindowCorners.Attach();

        // 统一窗口尺寸 / 位置约束：注册一次，按窗口分类（Dialog / Main / Overlay）
        // 动态夹回所在显示器工作区，切换内容 / 改缩放后都不会被任务栏挡住
        DisplayWatcher.Start(Dispatcher);
        Views.WindowSizing.Attach();

        // 启动确保 CapsLock 灯灭
        CapsLockStateMachine.EnsureLightOff();

        // —— 看门狗（对应 AHK CheckCapsLockState，2s）——
        _watchdog = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _watchdog.Tick += (_, _) =>
        {
            CapsLockStateMachine.WatchdogTick();

            // 托盘提示里带上「正在运行 N 个动作」（照 Quicker 的托盘计数）：2 秒一次，零成本。
            if (_tray != null)
            {
                string tip = TrayMenu.TooltipText();
                if (!string.Equals(_tray.ToolTipText, tip, StringComparison.Ordinal))
                    _tray.ToolTipText = tip;
            }
        };
        _watchdog.Start();

        // —— 加载配置 + 初始化各模块（重活，须在装钩子之前完成）——
        // 低级鼠标/键盘钩子靠本线程泵消息才会被调用；OnStartup 在 Dispatcher 开始泵消息之前同步执行，
        // 若先装钩子再做下面的重活（JSON 解析 / 动作注册 / 速记文件迁移 / 弹提示窗），主线程不泵消息 →
        // 鼠标事件挂起 → 启动瞬间鼠标卡顿。故重活前置、钩子最后装：装完即返回，Dispatcher 立即泵消息，
        // 钩子回调第一时间被服务。顺带也保证 AppState / 动作清单在钩子首次回调前已就绪。
        var cfgPath = ConfigLocator.FindPath();

        var cfg = AppConfig.Load(cfgPath);

        // 运行日志：启动即按配置开启，后续设置页改动会即时生效。放在重活最前面，
        // 让启动阶段的失败也能留下记录（CrashLog 会镜像到这里）。
        var logCfg = cfg.Logging ?? new LogConfig();
        AppLog.Configure(logCfg.Enabled, logCfg.Level, logCfg.RetentionDays);
        AppLog.Info("App", $"===== LTools {typeof(App).Assembly.GetName().Version} 启动 =====");
        AppLog.Info("App",
            $"{System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription} · " +
            $"管理员={Environment.IsPrivilegedProcess} · 进程 {Environment.ProcessId} · " +
            $"DPI 感知 {DpiInitializer.ProcessAwareness()}");
        AppLog.Info("App", $"数据目录 {AppPaths.DataRoot}");
        AppLog.Info("App", $"程序目录 {AppPaths.AppDirectory}");
        if (AppPaths.IsAppLayout)
        {
            // 旧布局升级：旧的根级 exe / dll 留在数据根不自动删（不静默删用户文件），只提示清理。
            var legacyResidue = AppPaths.FindLegacyRootResidue(AppPaths.DataRoot);
            if (legacyResidue.Count > 0)
            {
                AppLog.Warn("App",
                    $"数据根下仍有旧版散落的程序文件（{string.Join("、", legacyResidue)}）：" +
                    $"当前程序位于 {AppPaths.AppDirectory}，请从数据根根部的 LTools.exe（或 app\\LTools.exe）启动；" +
                    "旧程序文件可手动删除，但不要删 configs / actions / resources / 速记 等数据目录。");
            }
        }
        AppLog.Info("App", $"配置文件 {LTools.Config.ConfigBundle.ConfigDir(cfgPath)}（锚点 {Path.GetFileName(cfgPath)}）");

        // 配置读坏时每次启动都会留一份 .bad- 副本，只保留最近 3 份，避免反复失败时越积越多。
        AppConfig.PruneBrokenBackups(cfgPath);

        // 自启任务对齐：便携版把目录挪走、或另一份拷贝抢过任务名后，任务指向的
        // exe 就不是当前程序了，登录时启动的不是这一份（甚至启动不了）。
        // 同一个任务名只服务一份程序，启动时统一改写为当前 exe。
        // 放线程池执行——COM 激活与 schtasks 都是外部调用，不占启动阶段的主线程。
        _ = Task.Run(AutoStartService.HealIfStale);

        if (cfg.LoadFailed)
        {
            AppLog.Error("App",
                $"配置文件读取失败，已备份为 .bad-* 并回退默认；本次不会覆盖原文件");
            TrayService.Notify("配置文件读取失败：原文件已保留，本次使用默认配置（详见运行日志）");
        }

        AppState.ApplySettings(cfg);
        ConfigStore.Initialize(cfgPath);
        // 托盘在配置加载前就建好了（要尽早出图标）：动作清单这时才就绪，重解析一次菜单里的动作引用。
        _trayMenu?.Reload();
        // 进程拆分的过渡期：提权进程起链路服务端（令牌写 state/worker.token），
        // 普通权限宿主（UiHost.exe）连上来读面板 / 提交写操作。
        LinkWorker.Start();
        // 运行表（哪个动作在跑、几份）推给宿主：面板磁贴的绿色角标靠它。
        RunStatePublisher.Start();
        // 值守：常驻结束后的退避重启（只订阅运行事件，不主动拉起任何东西）。
        JobSupervisor.Start();
        // 宏录制 / 回放的生命周期要广播给宿主（热键发起的也算）：挂得比链路早没关系，
        // 没连上时通知自己会丢掉。
        MacroHost.Start();
        // configs/*.json 的物理写者是宿主（M2-a）：挂上之后运行期写入都转给它落盘，
        // 宿主没起 / 出错时 DataBridge 返回 false，ConfigBundle 照旧本地写。
        DataBridge.Attach();
        FloatingLibrary.Initialize(cfgPath);
        // 悬浮项在悬浮窗自己的菜单里增删 / 关闭时不走 panel.op：单独把变化推给宿主，
        // 否则宿主面板的「悬浮 / 取消悬浮」菜单文字会停在旧状态。
        Features.Floating.FloatingStatePublisher.Start();
        // 速记的窗口与 速记/ 的写者都在宿主（M3-1）：这里不再初始化仓库、也不建目录。
        ConfigHelper.Initialize(cfgPath);
        // 用户资源目录：首次启动建目录并放说明；之后 LTools 不往里写、不建子目录、不清理。
        ResourceDir.Ensure();
        // 旧默认热键（Ctrl+F2 / Ctrl+F3）一次性迁到 CapsLock 组合：只改仍等于旧默认的值，
        // 用户自定义过的不动。配置读坏时不写盘（原文件要留给用户恢复）。
        if (!cfg.LoadFailed && MacroSettings.NeedsLegacyDefaultMigration(cfg.Macros)
            && MacroSettings.MigrateLegacyDefaults(cfgPath))
        {
            cfg = AppConfig.Load(cfgPath);
        }
        MacroSettings.Load(cfg);
        // 录制即动作：热键 / 托盘录完直接挂成一个「键鼠回放」动作并放进面板（见 MacroAction）。
        // 编辑器发起的录制（宏数据填进那一步）由 MacroHost 经链路送回宿主，不在这里建动作。
        MacroRecorder.Recorded += OnMacroRecorded;

        // 停止录制的兜底热键：消息窗口必须在钩子安装前建好（注册时不能再建窗口）。
        MacroHotkey.Initialize();

        // —— 内部动作注册（动作系统）——

        // 运行期产图（剪贴板读图 / MCP 试截）按时间清旧：用户资源目录不归我们管，不碰。
        ImageLibrary.PruneRuntime();
        // 运行期截图只在上一轮运行里有意义：启动时整体清空 cache/screenshots（外部程序也不该跨重启依赖它）。
        ImageLibrary.ClearCaptures();

        // AI 接入：知识包随动作单元清单变化重建（后台线程，别拖住启动）；MCP 服务默认关闭，
        // 用户在设置里主动启用后才在后台起 HTTP 服务（启动失败只记配置里的 LastError）。
        // 本地接口同理：默认关、只绑环回，开关在「连接 → 本地接口」页。
        _ = Task.Run(KnowledgePack.Ensure);
        _ = Task.Run(McpServer.Apply);
        _ = Task.Run(ApiHost.Apply);
        // 局域网共享：上次开着就把共享服务拉起来（窗口保持隐藏）。只读 settings 域，不扫动作目录。
        // 界面宿主（UiHost.exe）随主程序常驻：面板 / 速记 / 设置 / 截图 / 编辑器 / 共享窗口都在它里面
        // （主程序提权后收不到 Explorer 的拖放，也不该让界面跟着提权），主程序退出时 Stop 掉。
        _ = Task.Run(UiHostProcess.Start);
        // 录屏写的是分片 MP4：进程被杀 / 断电时已经落下的分片还能播。
        // 残片恢复与采集历史的剪枝都写 `captures/`，那一片现在归宿主（截图流程在宿主里跑），
        // 所以这两件事跟宿主启动走，这里不再重复（见 UiHost 的 BootCaptureHistory）。

        // OCR 模型热启动（照上游 text_recognition/model_hot_start）：只有开着「热启动」且常驻时
        // 才在后台预热一次；默认不热启动时连 PaddleOcr 类型都不碰，避免把 RapidOcrNet / ONNX /
        // Skia 带进常驻执行器。第一次识别才按需加载。
        if (TextRecognitionStore.ModelHotStart && TextRecognitionStore.ResidentProcess)
            _ = Task.Run(PaddleOcr.OnSettingsChanged);

        // —— 悬浮项无状态：启动不恢复任何按钮（等用户从面板悬浮），只把偏好准备好 ——
        FloatingManager.Initialize();

        // —— 钩子装到专用 STA 线程：HookDispatcher 自己预热 JIT、安装两个钩子并泵消息 ——
        // 主 UI 线程从此只负责 WPF，开窗首帧 / 切页再重也不会把输入消息顶在队列里。
        // 卸载同样由该线程在泵收尾时做（见 ExitApplication → HookDispatcher.Stop）。
        HookDispatcher.Start();

        // 浏览器宿主副本刷新（升级后首次启动的自动换副本）放到钩子装好之后的后台线程：
        // 升级后第一次启动要复制几十 MB，不能堵在钩子安装 / 启动关键路径之前；
        // 没装过浏览器桥只做一次检查，同版本不拷贝；失败只记日志，已有 manifest 不动。
        _ = Task.Run(BrowserInstaller.RefreshHostAtStartup);

        // —— 启动提示：屏幕右下角的 toast（抽屉式从右侧滑入、点一下就关）。
        //    Start() 返回时两个钩子已经装好，热键从这里起就能用；提示排在 UI 空闲时投递：
        //    首个 WPF 窗口的首帧会初始化渲染栈（D3D 等，实测 400 ms 量级），放在装钩子之前
        //    会把「热键可用」整整推后这一拍；而排在普通优先级又会挡住用户启动后立刻长按 CapsLock
        //    唤出的面板 / 菜单。空闲优先级让这几件事互不遮挡：钩子先可用，提示最后出来。 ——
        Ui.PostIdle(() => ToastService.Show("LTools 已启动", null, 2500, ToastKind.success));

        // 快捷键白 / 黑名单：跟踪前台窗口变化，进程解析放在后台线程（钩子回调里只做字符串比较）。
        ForegroundAppCache.Start();

        // 自动触发：配置 / 动作库 / 前台缓存都就绪后再启动（Start 内部重新读盘拿修过引用的规则）。
        // 总开关默认关闭：即使有规则也不会投递，直到用户在「自动触发」页主动打开。
        // 只有开机自启任务拉起时才带 --autostart（「仅开机自启时」规则的判定依据）。
        bool launchedByAutoStart = Array.Exists(e.Args,
            a => string.Equals(a, AutoStartService.AutoStartArgument, StringComparison.OrdinalIgnoreCase));
        TriggerService.Start(cfgPath, launchedByAutoStart);

        // 诊断模式：钩子与各模块就绪后，自动跑「开窗 / 切页」采样，导出结果即退出。
        // 默认关闭；产品路径上只多一次 e.Args 扫描。
        if (PerfRunner.IsRequested(e.Args)) PerfRunner.Start();

        // Roslyn 脚本层不预热：一次空脚本编译实测多占 250 MB 左右（编译产物 + 符号表），
        // 而脚本只有用户真用的时候才需要。首次编译多等约 1 秒，换常驻内存。
        // 采集历史 / 贴图历史（captures/ · pins/）的启动维护也跟着宿主走（见 UiHost 的 BootCaptureHistory）：
        // 两个目录不存在时直接返回，这里不用再兜一次；贴图窗口与采集历史窗口现在都在宿主里。

        // 悬浮工具条（floating_toolbar/*）：默认关，开着就按配置建出来并订阅设置变更。
        LTools.Features.CapturePro.FloatingToolbarService.Start();

        // 拖出用的临时目录（%TEMP%\ltools-drag）与「复制为文件」的缓存（cache/pin-copy）：
        // 上次进程留下的过期目录清掉，接收方还在读的（30 分钟内）不动。
        System.Threading.Tasks.Task.Run(() =>
        {
            LTools.Features.CapturePro.PinDragRetention.CleanStale();
            LTools.Features.CapturePro.PinCopyCache.Sweep();
        });

        // 启动爆发（托盘 / 钩子 / 宿主 / 知识包）结束之后把工作集交还系统：常驻托盘时
        // 任务管理器里是几十 MB，而不是把启动阶段摸过的页一直算在这个进程上。热键 / 钩子是
        // 原生代码，不依赖这些页；第一次开窗只是软缺页回来。
        // 用不引用 Roslyn 的 MemoryTrim：别让一次工作集回收把 ScriptCompiler / 脚本层带进常驻进程。
        _ = System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(20))
            .ContinueWith(_ => Ui.Post(LTools.Core.MemoryTrim.AfterWork));
    }

    private void BuildTray()
    {
        _trayMenu = new TrayMenu(ExitApplication, ToggleTriggerEmergency);

        _tray = new TaskbarIcon
        {
            ToolTipText = "LTools",
            IconSource = LoadIconSource(),
            ContextMenu = _trayMenu.Menu,
        };
        // 左键双击托盘图标：按设置 →「通用」的行为打开设置窗口（停上次页 / 跳指定页）。
        // 右键单击仍是上面的 ContextMenu，两者互不干扰；回调只读 AppState.TrayDoubleClick（零磁盘 IO）。
        _tray.TrayLeftMouseDoubleClick += (_, _) => ConfigHelper.OpenOnTrayDoubleClick();
        // 右键菜单接管：H.NotifyIcon 的 ShowContextMenu 用启动时缓存的静态 DpiFactor 把光标折成 DIP，
        // 显示拓扑切换（UU 远程退出等）后会错位；这里 e.Handled=true 跳过库的坐标换算，改由 TrayMenu
        // 按实时物理光标 + 所在显示器工作区物理钉位。
        _tray.PreviewTrayContextMenuOpen += (_, e) =>
        {
            e.Handled = true;
            _trayMenu.OpenAtCursor();
        };
        // ⚠️ 必须显式传 false：ForceCreate 的 enablesEfficiencyMode 默认 true，
        // 会把整个进程设为 IDLE 优先级 + EcoQoS（降频/调度到能效核）。
        // 本应用是全局低级键鼠钩子工具，实时性就是生命线——进程被降级后，长时间空闲再右键托盘图标时，
        // 钩子回调/注入/菜单渲染全在 IDLE 优先级 + 降频 CPU 上跑，消息泵被拖慢 → 鼠标可见卡顿。
        _tray.ForceCreate(enablesEfficiencyMode: false);
    }

    /// <summary>托盘「暂停自动触发」：切换紧急禁用空文件（数据根下），标题随状态变化。</summary>
    private void ToggleTriggerEmergency()
    {
        TriggerService.SetEmergencyDisabled(!TriggerService.EmergencyDisabled);
        _trayMenu?.Refresh();
    }

    /// <summary>
    /// 录制完成（UI 线程）：热键 / 托盘发起的那条把它挂成动作并放进面板
    /// （见 <see cref="MacroAction.Attach"/> / <see cref="MacroAction.PlaceOnPanel"/>）；
    /// 编辑器发起的录制（<see cref="MacroRecordTarget.Step"/>）不在这里处理。
    /// <c>ConfigStore</c> / <c>ActionRegistry</c> 非线程安全，必须回到 UI 线程。
    /// </summary>
    private static void OnMacroRecorded(MacroRecordResult result)
    {
        if (result.Target != MacroRecordTarget.Action) return;

        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            try
            {
                string name = MacroAction.DefaultName();
                string? actionId = MacroAction.Attach(result.Data, name);
                if (actionId == null) return;

                string? group = MacroAction.PlaceOnPanel(actionId);
                string where = group == null ? "已在面板里" : $"已放进面板「{group}」";
                ToastService.Show($"{name}\n{where} · 单击磁贴回放，右键可编辑",
                    "键鼠回放已录好", 6000, ToastKind.success, key: "macro:saved",
                    onClick: ConfigHelper.OpenMacros, actionText: "打开键鼠回放设置");
            }
            catch (Exception ex)
            {
                CrashLog.Write("App.OnMacroRecorded", ex);
                ToastService.Show("录制已完成，但没能挂成动作：" + ex.Message, "键鼠回放",
                    ToastService.LongMs, ToastKind.error, key: "macro:saved");
            }
        });
    }

    internal static System.Windows.Media.ImageSource? LoadIconSource()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "Icon", "LTools.ico"),
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "Icon", "LTools.ico"),
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Icon", "LTools.ico"),
        };
        foreach (var p in candidates)
        {
            try
            {
                if (File.Exists(p))
                    return new System.Windows.Media.Imaging.BitmapImage(new Uri(p));
            }
            catch { /* 尝试下一个 */ }
        }
        return null;
    }

    private void App_DispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        CrashLog.Write("Dispatcher", e.Exception);
        e.Handled = true;
    }

    /// <summary>内置功能「退出 LTools」用：从任意线程安全地走一遍正常退出流程。</summary>
    internal static void RequestExit()
    {
        if (Application.Current is not App app) return;
        if (app.Dispatcher.CheckAccess()) app.ExitApplication();
        else app.Dispatcher.Invoke(app.ExitApplication);
    }

    private void ExitApplication()
    {
        AppLog.Info("App", "退出 LTools");
        _watchdog?.Stop();
        // 先停值守：退出过程中任何常驻结束都不该再拉一份起来。
        JobSupervisor.Stop();
        // 再把运行停掉（可能还在注入键鼠），再卸载钩子；不等线程——后台线程不挡退出，
        // 而且运行线程可能正卡在「等 UI 线程的参数框」上，UI 线程等它就是死锁。
        Features.Running.RunCoordinator.CancelAllAndRelease();
        // 只管「别再收请求」并把关停排到后台：绝不在 UI 线程上等 ASP.NET Core 关停（会永久卡死托盘）。
        McpServer.Stop();
        ApiHost.Stop();
        UiHostProcess.Stop();
        LinkWorker.Stop();
        FloatingManager.Shutdown();
        ForegroundAppCache.Stop();
        TriggerService.Stop();
        HookDispatcher.Stop();   // 卸载排在钩子线程自己的泵里，UI 线程不等它
        _trayMenu?.Dispose();
        _tray?.Dispose();
        _singleInstanceMutex?.ReleaseMutex();
        Shutdown();
    }

    /// <summary>无论从托盘退出还是系统注销，都确保日志队列写完（可重复调用）。</summary>
    protected override void OnExit(ExitEventArgs e)
    {
        // 系统注销 / 直接关进程也走这里：先停值守，再停运行，避免退出过程中又拉起常驻。
        JobSupervisor.Stop();
        Features.Running.RunCoordinator.CancelAll();
        InputHoldState.ReleaseAmbient();
        McpServer.Stop();
        ApiHost.Stop();
        UiHostProcess.Stop();
        LinkWorker.Stop();   // 幂等：托盘退出时已 Stop 过一次
        FloatingManager.Shutdown();
        TriggerService.Stop();   // 幂等：托盘退出时已 Stop 过一次
        HookDispatcher.Stop();   // 幂等：系统注销 / 直接关进程时也得让钩子线程收尾卸载
        DisplayWatcher.Stop();
        AppLog.Shutdown();
        base.OnExit(e);
    }
}
