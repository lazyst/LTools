using System;
using System.Windows;
using System.Windows.Threading;
using LTools.Core;
using LTools.Core.Link;
using LTools.Views;

namespace LTools.Features;

/// <summary>
/// 设置（对应原版 lib/ConfigHelper.ahk）。CapsLock+\ 切换配置窗口；
/// UI 见 <see cref="Views.ConfigHelperWindow"/>。
/// </summary>
/// <remarks>
/// <para>
/// **窗口只在普通权限宿主里**（`docs/architecture.md`）。提权进程里的入口
/// （托盘 / CapsLock+\ / 托盘双击 / `--perf`）只发一条 <see cref="SettingsMethods.Show"/> 意图，
/// 由宿主按自己的身份开 / 切 / 定位那一页；因此下面每个公开方法两边都能调，调用点不必再判断身份。
/// </para>
/// <para>
/// 宿主里这份窗口用的是 <see cref="ConfigStore.InitializeReadOnly"/> 读进来的内存副本，
/// 写配置照旧走各自的 store（`configs/` 的物理写者就是宿主）。
/// </para>
/// </remarks>
internal static class ConfigHelper
{
    private static ConfigHelperWindow? _window;
    private static ConfigHelperWindow? _parked;
    private static bool _prewarmed;
    private static string? _configPath;

    /// <summary>启动时初始化（记录配置路径）。由 App / UiHost 调用。</summary>
    public static void Initialize(string? configPath) => _configPath = configPath;

    /// <summary>
    /// 空闲时先把设置窗建好、跑到第一帧再藏起来待命：第一次打开只剩「显示 + 激活」。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 设置窗的构造期是 BAML（近 250KB 的壳）+ 通用页 + 导航恢复，本机实测 300ms 上下；
    /// 这几百毫秒发生在按快捷键的那一下，用户看到的就是「开了但是空的 / 卡了一下」。
    /// 预热把这一段挪到空闲，跟面板待命窗口是同一套做法（见 <see cref="SuperPanel.Prewarm"/>）。
    /// </para>
    /// <para>
    /// 待命窗口不算「已打开」：<see cref="_parked"/> 与 <see cref="_window"/> 分开记，
    /// 所以 CapsLock+\ 的「开着就关」不会被一个隐藏窗口骗到。配置还没读完也可以先建，
    /// 读完之后再调一次即可（已建过就直接返回）。
    /// </para>
    /// </remarks>
    public static void Prewarm()
    {
        var app = Application.Current;
        if (app == null) return;

        app.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            if (_window != null || _parked != null || _prewarmed) return;
            _prewarmed = true;

            try
            {
                string configPath = _configPath ?? ConfigStore.ConfigPath;
                if (AppRole.IsUiHost) ConfigStore.EnsureReadOnly(configPath);

                var warm = new ConfigHelperWindow(configPath)
                {
                    ShowActivated = false,
                    ShowInTaskbar = false,
                    Topmost = false,
                    ParkOnClose = true,
                };
                warm.ParkRequested += () => Park(warm);
                warm.Closed += (_, _) =>
                {
                    if (_window == warm) _window = null;
                    if (_parked == warm) _parked = null;
                };

                // 先真显示一次（不激活）跑完布局与首帧，再收起来待命。
                // 同一个 Dispatcher 回调里 Show → Hide，中间不会真的呈现到屏幕上。
                warm.Show();
                warm.Hide();
                _parked = warm;
            }
            catch (Exception ex)
            {
                _prewarmed = false;   // 允许下次空闲再试
                AppLog.Warn("ConfigHelper", "预建设置窗失败：" + ex.Message);
            }
        }));
    }

    /// <summary>CapsLock+\ 切换：已打开则关闭，否则打开。</summary>
    public static void Toggle()
    {
        if (Remote(SettingsActions.Toggle)) return;

        if (_window != null)
        {
            Close();
            return;
        }
        ConfigHelperWindow window = EnsureWindow();
        window.RefreshOnPlainOpen();
    }

    /// <summary>
    /// 打开设置，停在上次记住的导航页；已经打开就激活并提到最前。
    /// 面板齿轮 / 托盘 / 功能的普通「设置」入口走这里——要强制跳页才用
    /// <see cref="OpenPanelScene"/> / <see cref="OpenAi"/>。
    /// </summary>
    public static void Open()
    {
        if (Remote(SettingsActions.Open)) return;

        // 前台锁：只 Show()/Activate() 常被压回去（第一次开窗尤其明显），统一走 WindowFront。
        ConfigHelperWindow window = EnsureWindow();
        window.RefreshOnPlainOpen();
        WindowFront.Bring(window);
    }

    /// <summary>关掉设置（没开就什么都不做）。</summary>
    public static void Close()
    {
        ConfigHelperWindow? window = _window;
        if (window == null) return;

        var app = Application.Current;
        if (app == null || app.Dispatcher.HasShutdownStarted || app.Dispatcher.HasShutdownFinished)
        {
            _window = null;
            window.Close();
            return;
        }

        Park(window);
    }

    /// <summary>关闭不销毁：停掉当前页的轮询 / 防抖，隐藏后留作下一次打开复用。</summary>
    private static void Park(ConfigHelperWindow window)
    {
        if (!ReferenceEquals(_window, window)) return;
        _window = null;
        try
        {
            window.PrepareForPark();
            window.Hide();
            _parked = window;
        }
        catch
        {
            if (ReferenceEquals(_parked, window)) _parked = null;
            try { window.Close(); } catch { /* 窗口已经没了 */ }
        }
    }

    /// <summary>
    /// 打开设置并切到「面板管理」；<paramref name="sceneId"/> 非空时选中该场景
    /// （面板的「为此程序创建场景」用）。窗口已打开则直接激活并定位。
    /// </summary>
    public static void OpenPanelScene(string? sceneId = null)
    {
        if (Remote(SettingsActions.Open, "superpanel-scenes")) return;

        EnsureWindow().NavigateToPanelScene(sceneId);
    }

    /// <summary>打开设置并切到「AI 接入」（面板 / 设置暂存区的「AI 接入设置」入口用）。</summary>
    public static void OpenAi()
    {
        if (Remote(SettingsActions.Open, "link-mcp")) return;

        EnsureWindow().NavigateToAi();
    }

    /// <summary>打开设置并切到「连接 → 翻译配置」（识别结果窗的翻译配置指路按钮用）。</summary>
    public static void OpenTranslation()
    {
        if (Remote(SettingsActions.Open, "link-translation")) return;

        EnsureWindow().NavigateTo("link-translation");
    }

    /// <summary>打开设置并切到「键鼠回放」（托盘「键鼠回放…」与录制完的提示用）。</summary>
    public static void OpenMacros()
    {
        if (Remote(SettingsActions.Open, "macros")) return;

        EnsureWindow().NavigateToMacros();
    }

    /// <summary>打开设置并切到「操作指南」（录完的指南关掉结果窗后从这里找回来）。</summary>
    public static void OpenGuides()
    {
        if (Remote(SettingsActions.Open, "guides")) return;

        EnsureWindow().NavigateTo("guides");
    }

    /// <summary>
    /// 打开设置并切到「热键」分组的某个子页（<paramref name="page"/>：<c>groups</c> / <c>macro</c> / <c>capture</c>）。
    /// 「键鼠回放 → 设置」的指路按钮用它把用户送到录制 / 停止热键。
    /// </summary>
    public static void OpenHotkeys(string page = "groups")
    {
        string tag = "hotkeys-" + page;
        if (Remote(SettingsActions.Open, tag)) return;

        EnsureWindow().NavigateTo(tag);
    }

    /// <summary>
    /// 打开设置并切到指定导航页（面板分组菜单的「在设置中管理」用；tag 取自 <see cref="SettingsNav"/>）。
    /// </summary>
    public static void OpenSettingsPage(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return;
        if (Remote(SettingsActions.Open, tag)) return;

        EnsureWindow().NavigateTo(tag);
    }

    /// <summary>
    /// 左键双击托盘图标：按 <see cref="AppState.TrayDoubleClick"/> 打开设置窗口并停到对应页。
    /// <c>settings</c> = 普通打开（停上次记住的页），其余跳到指定导航 tag；
    /// <c>superpanel</c> 是二级分组的父项 tag，<see cref="ConfigHelperWindow.NavigateTo"/> 会落在该组上次停留的子页；<c>macros</c> 是一级页。
    /// 6 个行为与设置「通用」页下拉、<see cref="TrayDoubleClickAction"/> 的枚举值一一对应，改一处要三处同步。
    /// </summary>
    public static void OpenOnTrayDoubleClick()
    {
        string? tag = AppState.TrayDoubleClick switch
        {
            TrayDoubleClickAction.actions => "actions",
            TrayDoubleClickAction.hotkeys => "hotkeys",
            TrayDoubleClickAction.macros => "macros",
            TrayDoubleClickAction.triggers => "triggers",
            TrayDoubleClickAction.superpanel => "superpanel",
            _ => null,   // settings：不强制跳页，Open() 停在上次记住的导航页
        };

        if (tag == null) Open();
        else if (!Remote(SettingsActions.Open, tag)) EnsureWindow().NavigateTo(tag);
    }

    /// <summary>
    /// 宿主收到执行器的「开设置」意图（托盘 / CapsLock+\ / 托盘双击 / `--perf` 都在提权进程里）。
    /// </summary>
    internal static void OpenRemote(SettingsOpenRequest? request)
    {
        if (!AppRole.IsUiHost) return;

        switch (request?.Action ?? SettingsActions.Open)
        {
            case SettingsActions.Close:
                Close();
                break;

            case SettingsActions.Toggle:
                Toggle();
                break;

            default:
                if (string.IsNullOrEmpty(request?.Target))
                {
                    Open();
                }
                else
                {
                    ConfigHelperWindow window = EnsureWindow();
                    window.NavigateTo(request.Target);
                    WindowFront.Bring(window);
                }
                break;
        }
    }

    /// <summary>宿主里主程序改了动作 / 草稿后，刷新已打开的设置页（不新建窗口 / 页面）。</summary>
    internal static void RefreshOpen() => _window?.RefreshFromExternalChange();

    /// <summary>执行器里没有设置窗口：把意图交给宿主并返回 true；宿主里返回 false，照常本地开。</summary>
    private static bool Remote(string action, string? target = null)
    {
        if (AppRole.IsUiHost) return false;

        LinkWorker.RequestSettings(new SettingsOpenRequest(action, target));
        return true;
    }

    private static ConfigHelperWindow EnsureWindow()
    {
        if (_window != null)
        {
            SuperPanel.AdoptWindow(_window);
            return _window;
        }

        // 宿主里第一次建窗：后台那次只读初始化可能还没跑完（主程序刚启动的一两秒），
        // 就地补上——否则会看到空的动作 / 面板列表。执行器里已经 Initialize 过，直接返回。
        string configPath = _configPath ?? ConfigStore.ConfigPath;
        if (AppRole.IsUiHost) ConfigStore.EnsureReadOnly(configPath);

        // 待命窗口（预热建好的）：构造 / BAML / 首帧都付过了，这里只接管。
        ConfigHelperWindow? parked = _parked;
        _parked = null;
        if (parked != null)
        {
            parked.ShowInTaskbar = true;
            _window = parked;
            SuperPanel.AdoptWindow(parked);
            WindowFront.Show(parked);
            return parked;
        }

        // 诊断采样：把 new + Show() 整段算作「开窗」（阶段 0 量化 / 阶段 2 复测同一把尺子）
        using var perfSeg = PerfProbe.Measure("open:total");
        var window = new ConfigHelperWindow(configPath) { ParkOnClose = true };
        window.ParkRequested += () => Park(window);
        window.Closed += (_, _) =>
        {
            if (_window == window) _window = null;
            if (_parked == window) _parked = null;
        };
        _window = window;
        SuperPanel.AdoptWindow(window);
        WindowFront.Show(window);
        return window;
    }

    // —— 诊断采样入口（仅 --perf 使用；不参与产品路径） ——
    internal static void PerfOpen()
    {
        if (Remote(SettingsActions.Open)) return;
        EnsureWindow();
    }

    internal static void PerfNavigate(string tag)
    {
        if (Remote(SettingsActions.Open, tag)) return;
        EnsureWindow().NavigateTo(tag);
    }

    internal static void PerfClose()
    {
        if (Remote(SettingsActions.Close)) return;
        Close();
    }
}
