using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Ai;
using LTools.Core.Api;
using LTools.Core.Link;
using LTools.Core.Web;
using LTools.Features;
using LTools.Features.Api;
using LTools.Features.Web;

namespace LTools.Views.Controls;

/// <summary>
/// 设置 → AI：MCP 连接、暂存区入口、知识包、审计。
/// </summary>
/// <remarks>
/// <para>
/// 这个页面**不拥有** <c>ai/mcp.json</c>：MCP 服务、令牌、知识包都归执行器（它要跑服务、按动作单元
/// 生成知识包），页面只经 <see cref="McpControl"/> 看状态 / 存设置（宿主里转链路，执行器里就地调）。
/// 本进程里 `_settings` 只是执行器那份的**显示副本**，从不落盘。
/// </para>
/// <para>
/// **草稿列表不在这里**：暂存区是面板左栏的一页（照 Quicker），草稿卡片、试运行、采纳都在
/// <see cref="StashPane"/>。这一页只留连接 / 知识包 / 审计和一个「打开面板暂存区」入口。
/// </para>
/// </remarks>
public partial class AiView : UserControl
{
    private DispatcherTimer? _timer;
    private AiSettings _settings = new();
    private ApiState _api = new(false, false, ApiSettings.DefaultPort, "", false, 0, null, 0, 0);
    private bool _loading;
    private bool _loaded;
    private bool _reloading;
    private bool _applying;
    private bool _applyingApi;
    private bool _apiDirty;
    private bool _suppressApiEvents;
    private WebState? _web;
    private bool _applyingWeb;
    private bool _suppressWebEvents;
    private bool _polling;
    private string _page = "mcp";

    public AiView()
    {
        InitializeComponent();

        ShowPage("mcp");

        Loaded += (_, _) =>
        {
            if (!_loaded) Reload();
        };
        Unloaded += (_, _) => _timer?.Stop();
    }

    /// <summary>
    /// 页面是否可见：1 秒状态刷新只在「AI」页可见时跑，窗口开着但停在别的页（Collapsed）
    /// 不常驻；由 <c>ConfigHelperWindow.ApplyNavPage</c> 切页时驱动。
    /// </summary>
    public void SetActive(bool active)
    {
        if (!active) { _timer?.Stop(); return; }
        EnsureTimer();
        _timer?.Start();
    }

    /// <summary>计时器只建一次、Tick 只挂一次（照原来构造里的 1 秒设置）。</summary>
    private void EnsureTimer()
    {
        if (_timer != null) return;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => AutoRefresh();
    }

    /// <summary>当前子页（mcp / api / web / audit）。</summary>
    public string CurrentPage => _page;

    /// <summary>
    /// 设置左栏「连接」的二级导航切页：子页同层，只切可见性。
    /// 供 <c>ConfigHelperWindow.ApplyNavPage</c> 调用。
    /// </summary>
    public void ShowPage(string page)
    {
        _page = page is "api" or "web" or "audit" ? page : "mcp";

        Page_Mcp.Visibility = _page == "mcp" ? Visibility.Visible : Visibility.Collapsed;
        Page_Api.Visibility = _page == "api" ? Visibility.Visible : Visibility.Collapsed;
        Page_Web.Visibility = _page == "web" ? Visibility.Visible : Visibility.Collapsed;
        Page_Audit.Visibility = _page == "audit" ? Visibility.Visible : Visibility.Collapsed;

        // 只在看得见时刷新，免得每个子页都白干一次
        if (_page == "mcp") RefreshPrompt();
        if (_page == "audit") RefreshAudit();
    }

    /// <summary>设置搜索用：四个子页各自的逻辑树根（与可见性无关）。</summary>
    internal IEnumerable<(string Tag, FrameworkElement Root)> SearchRoots()
    {
        yield return ("link-mcp", Page_Mcp);
        yield return ("link-api", Page_Api);
        yield return ("link-web", Page_Web);
        yield return ("link-audit", Page_Audit);
    }

    /// <summary>设置页导航到「AI」时调用：重读配置（异步，绝不阻塞 UI 线程）。</summary>
    public async void Reload()
    {
        if (_reloading) return;
        _reloading = true;
        _loaded = true;
        _loading = true;
        try
        {
            McpState? state = await McpControl.StatusAsync();
            ApiState? api = await ApiControl.StatusAsync();
            (WebState? web, _) = await WebControl.StatusAsync();
            if (!IsLoaded) return;

            if (state != null) _settings = FromState(state);
            if (api != null) _api = api;
            if (web != null) _web = web;

            EnabledBox.IsChecked = _settings.Enabled;
            AllowRealRunBox.IsChecked = _settings.AllowRealRun;
            PortBox.Text = _settings.Port.ToString();
            ShowTokenBox.IsChecked = false;
            TokenBox.Text = _settings.MaskedToken;
            CopyHint.Text = "";

            ApiEnabledBox.IsChecked = _api.Enabled;
            ApiAllowExecBox.IsChecked = _api.AllowExec;
            ApiPortBox.Text = _api.Port.ToString();
            _suppressWebEvents = true;
            try
            {
                WebEnabledBox.IsChecked = _web?.Enabled == true;
                WebAllowLanBox.IsChecked = _web?.AllowLan == true;
                WebTlsBox.IsChecked = _web?.Tls == "auto";
                WebPortBox.Text = (_web?.Port ?? 0) > 0 ? _web!.Port.ToString() : "18768";
            }
            finally
            {
                _suppressWebEvents = false;
            }
            ApiShowTokenBox.IsChecked = false;
            ApiTokenBox.Text = _api.MaskedToken;
            ApiCopyHint.Text = "";

            StdioHintText.Text = $"只支持 stdio 的客户端：在上面的下拉选「stdio（命令行）」，把复制到的命令填进 command / args。" +
                                 $"桥由普通权限的 \"{AiSettings.StdioExePath}\" 拉起并转发给本机服务（所以 LTools 要先开着、服务已启用）。";

            KnowledgePathText.Text = "index.md · rules.md · format.md · units.md · examples.md · browser.md · ui.md · " +
                                     "skills/ · fields/ · units/cards.json · .manifest.json";
            KnowledgePathText.ToolTip = KnowledgePack.Dir;
            KnowledgeStatusText.Text = KnowledgeStatus();
            RefreshStatus(state);
            RefreshApiStatus(api);
            RefreshWebStatus(web);
        }
        finally
        {
            _loading = false;
            _reloading = false;
        }

        RefreshPrompt();
        RefreshAudit();
    }

    /// <summary>执行器那份配置 → 本页的显示副本（只用于打码、拼提示词 / 客户端 JSON）。</summary>
    private static AiSettings FromState(McpState state) => new()
    {
        Enabled = state.Enabled,
        AllowRealRun = state.AllowRealRun,
        Port = state.Port,
        Token = state.Token,
        LastError = state.LastError,
    };

    /// <summary>
    /// 切到本页时调用：已建页就不重复 Reload（首次建页时 Loaded 与 ApplyNavPage 只让
    /// 第一次真正 Reload）；数据真变时调用方仍直接调 <see cref="Reload"/>。
    /// </summary>
    public void RefreshIfNeeded()
    {
        if (!_loaded) Reload();
    }

    // ============ 周期刷新 ============

    /// <summary>
    /// 1 秒刷一次服务状态：**异步问**，绝不在 UI 线程上同步等往返（对端忙一下，面板就跟着卡）。
    /// 上一次还没回来就跳过这一拍，别在网络 / 链路慢时堆请求。
    /// </summary>
    private async void AutoRefresh()
    {
        if (_polling) return;
        _polling = true;
        try
        {
            McpState? state = await McpControl.StatusAsync();
            ApiState? api = await ApiControl.StatusAsync();
            (WebState? web, _) = await WebControl.StatusAsync();
            if (!_loaded) return;
            if (state != null) _settings = FromState(state);
            if (api != null) _api = api;
            if (web != null) _web = web;
            RefreshStatus(state);
            RefreshApiStatus(api);
            RefreshWebStatus(web);
        }
        finally
        {
            _polling = false;
        }
    }

    /// <summary>状态行（端点 / 绿点 / 说明）。<paramref name="state"/> 为 null = 拿不到执行器的状态。</summary>
    private void RefreshStatus(McpState? state)
    {
        bool running = state?.Running == true;
        int port = state?.RunningPort ?? 0;

        EndpointText.Text = running ? $"http://127.0.0.1:{port}/mcp" : "服务未运行";
        StatusDot.Fill = (Brush)FindResource(running ? "SuccessBrush" : "HintTextBrush");

        string? error = state?.LastError;
        if (state == null)
        {
            StatusText.Text = "主程序没连上，看不到 MCP 服务状态";
            StatusText.Foreground = (Brush)FindResource("DangerBrush");
        }
        else if (running)
        {
            StatusText.Text = "运行中";
            StatusText.Foreground = (Brush)FindResource("SecondaryTextBrush");
        }
        else if (!string.IsNullOrWhiteSpace(error))
        {
            StatusText.Text = "启动失败：" + error;
            StatusText.Foreground = (Brush)FindResource("DangerBrush");
        }
        else
        {
            StatusText.Text = state.Enabled ? "已启用，正在启动…" : "未启用";
            StatusText.Foreground = (Brush)FindResource("HintTextBrush");
        }
    }

    /// <summary>本地接口状态行。</summary>
    private void RefreshApiStatus(ApiState? state)
    {
        bool running = state?.Running == true;
        int port = state?.RunningPort ?? 0;
        string counts = running && state != null ? $" · 运行 {state.RunningCount} / 排队 {state.QueuedCount}" : "";

        ApiEndpointText.Text = running ? $"http://127.0.0.1:{port}/api{counts}" : "接口未运行";
        ApiStatusDot.Fill = (Brush)FindResource(running ? "SuccessBrush" : "HintTextBrush");

        if (state == null)
        {
            ApiStatusText.Text = "主程序没连上，看不到本地接口状态";
            ApiStatusText.Foreground = (Brush)FindResource("DangerBrush");
        }
        else if (running)
        {
            ApiStatusText.Text = state.AllowExec ? "运行中（可执行）" : "运行中（只读）";
            ApiStatusText.Foreground = (Brush)FindResource("SecondaryTextBrush");
        }
        else if (!string.IsNullOrWhiteSpace(state.LastError))
        {
            ApiStatusText.Text = "启动失败：" + state.LastError;
            ApiStatusText.Foreground = (Brush)FindResource("DangerBrush");
        }
        else
        {
            ApiStatusText.Text = state.Enabled ? "已启用，正在启动…" : "未启用";
            ApiStatusText.Foreground = (Brush)FindResource("HintTextBrush");
        }
    }

    private async void ApiSettings_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || _suppressApiEvents) return;
        await ApplyApiAsync();
    }

    private async Task ApplyApiAsync()
    {
        // 正在保存时又改了一次：记住，等这一轮结束再按最新界面值存一次（别把后一次改动吞掉）。
        if (_applyingApi)
        {
            _apiDirty = true;
            return;
        }

        _applyingApi = true;
        try
        {
            do
            {
                _apiDirty = false;
                int typed = int.TryParse(ApiPortBox.Text.Trim(), out int value) ? value : _api.Port;
                var request = new ApiApplyRequest(
                    ApiEnabledBox.IsChecked == true,
                    ApiAllowExecBox.IsChecked == true,
                    ApiSettings.NormalizePort(typed));

                (ApiState? state, string? error) = await ApiControl.ApplyAsync(request);
                if (state == null)
                {
                    ToastService.Show("保存本地接口设置失败：" + (error ?? "不知道原因"), "本地接口", 4000, ToastKind.error);
                    return;
                }

                _api = state;
                // 用户在这轮保存期间又改过：别用服务端结果覆盖他刚点的选项，直接再存一轮。
                if (!_apiDirty)
                {
                    _suppressApiEvents = true;
                    try
                    {
                        ApiEnabledBox.IsChecked = _api.Enabled;
                        ApiAllowExecBox.IsChecked = _api.AllowExec;
                        ApiPortBox.Text = _api.Port.ToString();
                    }
                    finally
                    {
                        _suppressApiEvents = false;
                    }
                }
                RefreshApiStatus(state);
            }
            while (_apiDirty);
        }
        finally
        {
            _applyingApi = false;
        }
    }

    private async void ApiApplyPort_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(ApiPortBox.Text.Trim(), out int port) || port is < 1024 or > 65535)
        {
            ToastService.Show("端口要填 1024–65535 之间的数字", "本地接口", 3000, ToastKind.error);
            ApiPortBox.Text = _api.Port.ToString();
            return;
        }

        await ApplyApiAsync();
    }

    private void ApiShowToken_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        ApiTokenBox.Text = ApiShowTokenBox.IsChecked == true ? _api.Token : _api.MaskedToken;
    }

    private void ApiCopyToken_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(_api.Token);
            ApiCopyHint.Text = "令牌已复制";
        }
        catch (Exception ex)
        {
            ToastService.Show("复制失败：" + ex.Message, "本地接口", 3000, ToastKind.error);
        }
    }

    private async void ApiResetToken_Click(object sender, RoutedEventArgs e)
    {
        if (!AiUi.Confirm("重置接口令牌", "换新令牌后，已经用到旧令牌的脚本都会 401。继续？")) return;

        (ApiState? state, string? error) = await ApiControl.ResetTokenAsync();
        if (state == null)
        {
            ToastService.Show("重置失败：" + (error ?? "不知道原因"), "本地接口", 3000, ToastKind.error);
            return;
        }

        _api = state;
        ApiShowTokenBox.IsChecked = false;
        ApiTokenBox.Text = _api.MaskedToken;
        ApiCopyHint.Text = "令牌已重置，记得更新脚本";
        RefreshApiStatus(state);
    }

    // ============ Web 应用 ============

    private void RefreshWebStatus(WebState? state)
    {
        bool running = state?.Running == true;
        int port = state?.RunningPort ?? 0;

        WebEndpointText.Text = running ? $"http://127.0.0.1:{port}/app/" : "服务未运行";
        WebStatusDot.Fill = (Brush)FindResource(running ? "SuccessBrush" : "HintTextBrush");

        if (state == null)
        {
            WebStatusText.Text = "主程序没连上，看不到 Web 应用状态";
            WebStatusText.Foreground = (Brush)FindResource("DangerBrush");
            return;
        }

        if (state.LastError is { Length: > 0 } error)
        {
            WebStatusText.Text = "起不来：" + error;
            WebStatusText.Foreground = (Brush)FindResource("DangerBrush");
            return;
        }

        WebStatusText.Foreground = (Brush)FindResource("HintTextBrush");
        WebStatusText.Text = running
            ? $"运行中 · {state.Apps.Count} 个应用" + (state.Port == port ? "" : $"（配置端口 {state.Port}）")
            : state.Enabled ? "已启用，暂无运行中的应用" : "未启用";
    }

    private async void WebSettings_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || _suppressWebEvents) return;
        await ApplyWebAsync();
    }

    private async void WebApplyPort_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(WebPortBox.Text.Trim(), out int port) || port is < 1024 or > 65535)
        {
            ToastService.Show("端口要填 1024–65535 之间的数字", "Web 应用", 3000, ToastKind.error);
            WebPortBox.Text = _web?.Port.ToString() ?? WebSettings.DefaultPort.ToString();
            return;
        }

        await ApplyWebAsync();
    }

    private async Task ApplyWebAsync()
    {
        if (_applyingWeb) return;
        _applyingWeb = true;
        try
        {
            int typed = int.TryParse(WebPortBox.Text.Trim(), out int value) ? value : (_web?.Port ?? WebSettings.DefaultPort);
            var request = new WebApplyRequest(
                WebEnabledBox.IsChecked == true,
                WebSettings.NormalizePort(typed),
                WebAllowLanBox.IsChecked == true,
                WebTlsBox.IsChecked == true ? "auto" : "off");

            (WebState? state, string? error) = await WebControl.ApplyAsync(request);
            if (state == null)
            {
                ToastService.Show("保存 Web 应用设置失败：" + (error ?? "不知道原因"), "Web 应用", 4000, ToastKind.error);
                return;
            }

            _web = state;
            _suppressWebEvents = true;
            try
            {
                WebEnabledBox.IsChecked = state.Enabled;
                WebPortBox.Text = state.Port.ToString();
            }
            finally
            {
                _suppressWebEvents = false;
            }

            RefreshWebStatus(state);
        }
        finally
        {
            _applyingWeb = false;
        }
    }

    private async void WebStopAll_Click(object sender, RoutedEventArgs e)
    {
        if (!AiUi.Confirm("停止全部 Web 应用", "正在 serve 的动作会结束（closed = true）。继续？")) return;

        (WebState? state, string? error) = await WebControl.StopAllAsync();
        if (state == null)
        {
            ToastService.Show("停止失败：" + (error ?? "不知道原因"), "Web 应用", 3000, ToastKind.error);
            return;
        }

        _web = state;
        RefreshWebStatus(state);
    }

    private void WebOpenManager_Click(object sender, RoutedEventArgs e) => WebAppManagerWindow.Open();
    // ============ 连接设置 ============

    private async void Settings_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        await ApplySettingsAsync();
    }

    /// <summary>
    /// 开关与端口一起保存（服务在执行器那边，保存完由它自己重启；状态靠 1 秒轮询跟上）。
    /// 失败一律把原因显示出来——别让开关看起来已经生效。异步走链路，别卡 UI。
    /// </summary>
    private async Task ApplySettingsAsync()
    {
        if (_applying) return;
        _applying = true;
        try
        {
            var request = new McpApplyRequest(
                EnabledBox.IsChecked == true,
                AllowRealRunBox.IsChecked == true,
                AiSettings.NormalizePort(int.TryParse(PortBox.Text.Trim(), out int typed) ? typed : _settings.Port));

            (McpState? state, string? error) = await McpControl.ApplyAsync(request);
            if (state == null)
            {
                ToastService.Show("保存 AI 接入设置失败：" + (error ?? "不知道原因"), "连接", 4000, ToastKind.error);
                return;
            }

            _settings = FromState(state);
            EnabledBox.IsChecked = _settings.Enabled;
            AllowRealRunBox.IsChecked = _settings.AllowRealRun;
            PortBox.Text = _settings.Port.ToString();
            RefreshStatus(state);
            RefreshPrompt();   // 端口 / 令牌变了，「让 agent 帮你连接」的说明要跟着换
        }
        finally
        {
            _applying = false;
        }
    }

    private async void ApplyPort_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(PortBox.Text.Trim(), out int port) || port is < 1024 or > 65535)
        {
            ToastService.Show("端口要填 1024–65535 之间的数字", "连接", 3000, ToastKind.error);
            PortBox.Text = _settings.Port.ToString();
            return;
        }

        await ApplySettingsAsync();
    }

    private void ShowToken_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        TokenBox.Text = ShowTokenBox.IsChecked == true ? _settings.Token : _settings.MaskedToken;
    }

    private void CopyToken_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(_settings.Token);
            CopyHint.Text = "令牌已复制";
        }
        catch (Exception ex)
        {
            ToastService.Show("复制失败：" + ex.Message, "连接", 3000, ToastKind.error);
        }
    }

    private async void ResetToken_Click(object sender, RoutedEventArgs e)
    {
        if (!AiUi.Confirm("重置令牌", "重置后已连接的 AI 客户端会立刻断开，需要重新填新令牌。继续？")) return;

        (McpState? state, string? error) = await McpControl.ResetTokenAsync();
        if (state == null)
        {
            ToastService.Show("重置失败：" + (error ?? "不知道原因"), "连接", 3000, ToastKind.error);
            return;
        }

        _settings = FromState(state);
        TokenBox.Text = ShowTokenBox.IsChecked == true ? _settings.Token : _settings.MaskedToken;
        RefreshPrompt();
        RefreshStatus(state);
        ToastService.Show("令牌已重置，记得更新 AI 客户端的配置", "连接", 3500, ToastKind.success);
    }

    private void CopyConfig_Click(object sender, RoutedEventArgs e)
    {
        string kind = SelectedClientKind();
        try
        {
            Clipboard.SetText(_settings.ClientConfigJson(kind));
            CopyHint.Text = kind == "stdio" ? "命令已复制（填 command / args）" : "配置已复制";
        }
        catch (Exception ex)
        {
            ToastService.Show("复制失败：" + ex.Message, "连接", 3000, ToastKind.error);
        }
    }

    // ============ 让 agent 帮你连接（一句提示词，直接粘给客户端） ============

    private string SelectedClientKind() =>
        (ClientKindBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "opencode";

    private void HideToken_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        RefreshPrompt();
    }

    private void RefreshPrompt()
    {
        if (PromptBox == null) return;
        PromptBox.Text = BuildPrompt(HideTokenBox.IsChecked == true);
        PromptBox.ScrollToHome();   // 换文案后别停在末尾（只读框看不到滚动条位置）
    }

    /// <summary>提示词当前是不是 stdio 版（下拉「方式」选的）。</summary>
    private bool PromptIsStdio =>
        (ModeBox.SelectedItem as ComboBoxItem)?.Tag as string == "stdio";

    private void PromptMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || PromptBox == null) return;

        bool stdio = PromptIsStdio;
        HideTokenBox.IsEnabled = !stdio;
        HideTokenBox.ToolTip = stdio ? "stdio 的提示词里没有令牌" : "截图 / 分享时勾上：令牌位置换成占位符";
        PromptHint.Text = stdio
            ? "stdio 由客户端拉起 UiHost.exe --mcp-stdio，桥自己读本机令牌。"
            : "整段粘给 AI 助手即可。这段说明含访问令牌，只粘给你信任的客户端。";
        RefreshPrompt();
    }

    /// <summary>
    /// 生成「让 agent 帮你连接」的接入提示词：连接方式（地址 / 令牌，或 stdio 命令）+ 一句入口。
    /// 具体工作指令交给 ServerInstructions 与 ltools_guide，正文里不重复整张工具表（用户要求删掉冗长的工作说明）。
    /// </summary>
    /// <param name="hideToken">截图 / 分享时用占位符替换令牌（只影响 HTTP 版）。</param>
    private string BuildPrompt(bool hideToken)
    {
        if (PromptIsStdio)
        {
            return $"""
                帮我把 LTools 的 MCP 服务接到你的客户端（stdio）。

                命令："{AiSettings.StdioExePath}" --mcp-stdio
                （客户端的 command / args 填这个；桥自己读本机令牌，不需要 URL 和 Bearer）
                接上后先调 ltools_guide(task) 拿路线，再按需读技能 / 单元卡片。
                """;
        }

        string url = $"http://127.0.0.1:{_settings.Port}/mcp";
        string token = hideToken ? "<令牌>" : _settings.Token;

        return $"""
            帮我把 LTools 的 MCP 服务接到你的客户端。

            地址：{url}（Streamable HTTP、无状态）
            令牌：Authorization: Bearer {token}（也接受 X-LTools-Token）
            接上后先调 ltools_guide(task) 拿路线，再按需读技能 / 单元卡片。
            """;
    }

    private void CopyPrompt_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(PromptBox.Text ?? "");
            PromptHint.Text = "已复制，粘给 AI 即可";
        }
        catch (Exception ex)
        {
            ToastService.Show("复制失败：" + ex.Message, "连接", 3000, ToastKind.error);
        }
    }

    // ============ 知识包 / 审计 ============

    private async void RegenerateKnowledge_Click(object sender, RoutedEventArgs e)
    {
        (bool ok, int count, string? error) = await McpControl.RegenerateKnowledgeAsync();
        if (!ok)
        {
            ToastService.Show("生成失败：" + (error ?? "不知道原因"), "知识包", 4000, ToastKind.error);
            return;
        }

        KnowledgeStatusText.Text = KnowledgeStatus();
        ToastService.Show($"知识包已重建（{count} 个动作单元；技能 / 卡片 / manifest 已更新）", "知识包", 3000, ToastKind.success);
    }

    /// <summary>知识包版本 / 生成时间 / 技能与卡片数（manifest 缺失时只显示版本）。</summary>
    private static string KnowledgeStatus()
    {
        KnowledgePack.KnowledgeManifest? manifest = KnowledgePack.Manifest();
        string version = KnowledgePack.VersionText;
        if (version.Length == 0) return "知识包还没生成：启用 MCP 服务后会自动生成，或点「重新生成知识包」。";

        if (manifest == null) return $"版本 {version} · manifest 缺失（点「重新生成知识包」修复）";
        string generated = DateTime.TryParse(manifest.GeneratedAt, out DateTime at)
            ? at.ToLocalTime().ToString("yyyy-MM-dd HH:mm")
            : manifest.GeneratedAt;
        return $"版本 {version} · 生成 {generated} · 动作单元 {manifest.UnitCount} · " +
               $"技能 {manifest.SkillCount} · 单元卡片 {manifest.CardCount} · 文件 {manifest.Files.Count}";
    }

    private void OpenKnowledge_Click(object sender, RoutedEventArgs e)
    {
        // 不在这里 Ensure（那是写盘，属主是执行器）：目录不在时 OpenPath 会建一个空目录给用户看。
        OpenPath(KnowledgePack.Dir);
    }

    private void RefreshAudit_Click(object sender, RoutedEventArgs e) => RefreshAudit();

    private void RefreshAudit()
    {
        var rows = AiAudit.TailEntries(20).Reverse().ToList();
        AuditGrid.ItemsSource = rows;
        AuditEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OpenAudit_Click(object sender, RoutedEventArgs e)
    {
        string path = AiAudit.FilePath;
        if (File.Exists(path)) OpenPath(path, selectFile: true);
        else OpenPath(Path.GetDirectoryName(path)!);
    }

    /// <summary>
    /// 把审计表格里的滚轮转交给外层页面。DataGrid 模板内的 ScrollViewer 即使纵向 Disabled，
    /// 也会在冒泡阶段把 MouseWheel 标成 Handled（自己滚 0 像素），外层 Page_Audit 就收不到，
    /// 表现为「鼠标停在表格里页面滚不动」。隧道阶段先接管（挡住内层），再从 Page_Audit
    /// 重新发一条 MouseWheel 冒泡事件，让它的 ScrollViewer 用原生滚轮逻辑滚页面。
    /// 表格外的滚轮不经过这个处理器，照常冒泡给 Page_Audit，不受影响。
    /// </summary>
    private void AuditGrid_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled) return;
        e.Handled = true;
        if (SmoothScroll.Nudge(Page_Audit, e.Delta)) return;

        Page_Audit.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
        {
            RoutedEvent = UIElement.MouseWheelEvent,
            Source = Page_Audit,
        });
    }

    // ============ 小工具 ============

    private static void OpenPath(string path, bool selectFile = false)
    {
        try
        {
            if (!File.Exists(path)) Directory.CreateDirectory(path);
            string args = selectFile && File.Exists(path) ? $"/select,\"{path}\"" : $"\"{path}\"";
            Process.Start(new ProcessStartInfo("explorer.exe", args) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ToastService.Show("打开失败：" + ex.Message, "连接", 3000, ToastKind.error);
        }
    }
}
