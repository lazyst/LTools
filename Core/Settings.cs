using LTools.Config;
using LTools.Features;
using LTools.Features.CapturePro;
namespace LTools.Core;

/// <summary>
/// 全局功能开关（CapsLock 修饰键 / 边缘滚轮音量 / 超级面板）的统一切换入口。
/// 设置「通用」页经由此改状态 + 持久化，避免多处实现漂移。
/// </summary>
internal static class Settings
{
    /// <summary>启用 / 禁用 CapsLock 修饰键（轻按 Esc + <c>CapsLock+…</c> 绑定）。立即生效并落盘。</summary>
    public static void SetCapsLockModifier(bool enabled)
    {
        AppState.CapsLockModifier = enabled;
        AppLog.Info("Settings", $"CapsLock 修饰键 = {(enabled ? "启用" : "禁用")}");
        Save(() => SettingsStore.Modify(s => s.CapsLockModifier = enabled));
        TrayService.Notify(enabled ? "CapsLock 修饰键已启用" : "CapsLock 改用原生大小写切换");
    }

    /// <summary>切换 CapsLock 修饰键（图标菜单用）。</summary>
    public static void ToggleCapsLockModifier() => SetCapsLockModifier(!AppState.CapsLockModifier);

    /// <summary>启用 / 禁用边缘滚轮音量。立即生效并落盘。</summary>
    public static void SetEdgeWheelVolume(bool enabled)
    {
        AppState.EdgeWheelVolume = enabled;
        AppLog.Info("Settings", $"边缘滚轮音量 = {(enabled ? "启用" : "禁用")}");
        Save(() => SettingsStore.Modify(s => s.EdgeWheelVolume = enabled));
    }

    /// <summary>改边缘滚轮音量算哪条边。立即生效并落盘。</summary>
    public static void SetEdgeWheelVolumeEdge(WheelVolumeEdge edge)
    {
        AppState.EdgeWheelVolumeEdge = (int)edge;
        AppLog.Info("Settings", $"边缘滚轮音量边 = {edge}");
        Save(() => SettingsStore.Modify(s => s.EdgeWheelVolumeEdge = edge));
    }

    /// <summary>启用 / 禁用面板鼠标弹出方式。立即生效并落盘；CapsLock+T 与托盘打开不受影响。</summary>
    public static void SetSuperPanelEnabled(bool enabled)
    {
        AppState.IsSuperPanelEnabled = enabled;
        AppLog.Info("Settings", $"鼠标弹出 = {(enabled ? "启用" : "禁用")}");
        Save(() => PanelStore.Modify(p => p.SuperPanel.Enabled = enabled));
        TrayService.Notify(enabled ? "鼠标弹出已启用" : "鼠标弹出已关闭");
    }

    /// <summary>切换超级面板开关（托盘菜单用）。</summary>
    public static void ToggleSuperPanel() => SetSuperPanelEnabled(!AppState.IsSuperPanelEnabled);

    /// <summary>改「双击托盘图标」行为。立即生效（同步 <see cref="AppState.TrayDoubleClick"/>）并落盘。</summary>
    public static void SetTrayDoubleClick(TrayDoubleClickAction action)
    {
        AppState.TrayDoubleClick = action;
        AppLog.Info("Settings", $"双击托盘图标 = {action}");
        Save(() => SettingsStore.Modify(s => s.TrayDoubleClick = action));
    }

    /// <summary>
    /// 改「Python 脚本」默认解释器（空 = 自动）。立即生效（同步 <see cref="AppState.PythonInterpreter"/>）并落盘。
    /// </summary>
    public static void SetPythonInterpreter(string path)
    {
        string value = (path ?? "").Trim();
        AppState.PythonInterpreter = value;
        AppLog.Info("Settings", value.Length == 0 ? "Python 解释器 = 自动" : $"Python 解释器 = {value}");
        Save(() => SettingsStore.Modify(s => s.PythonInterpreter = value));
    }

    /// <summary>
    /// 改「快速搜索/打开」的引擎与自定义模板。自定义模板不合法时返回 false 并给出原因，
    /// **不写盘**（半截值不覆盖好配置）。合法时同步 <see cref="AppState.QuickSearch"/> 并只写 settings 域。
    /// </summary>
    public static bool TrySetQuickSearch(string engine, string urlTemplate, out string? error)
    {
        string key = QuickSearchRules.NormalizeEngine(engine);
        string template = (urlTemplate ?? "").Trim();
        error = QuickSearchRules.TemplateError(key, template);
        if (error != null) return false;

        QuickSearchSettings next = AppState.QuickSearch with { Engine = key, UrlTemplate = template };
        AppState.QuickSearch = next;
        AppLog.Info("Settings", $"快速搜索/打开 = {key}" + (template.Length > 0 ? "；模板 " + template : ""));
        Save(() => SettingsStore.Modify(s =>
        {
            s.QuickSearch ??= new QuickSearchFile();
            s.QuickSearch.Engine = next.Engine;
            s.QuickSearch.UrlTemplate = next.UrlTemplate;
        }));
        return true;
    }

    /// <summary>
    /// 改「快速搜索/打开」的浏览器路径（空 = 系统默认）。路径不存在也允许保存，
    /// 运行时会回退系统默认；卡片里给出警告。
    /// </summary>
    public static void SetQuickSearchBrowser(string path)
    {
        string value = (path ?? "").Trim();
        AppState.QuickSearch = AppState.QuickSearch with { Browser = value };
        AppLog.Info("Settings", value.Length == 0 ? "快速搜索/打开浏览器 = 系统默认" : $"快速搜索/打开浏览器 = {value}");
        Save(() => SettingsStore.Modify(s =>
        {
            s.QuickSearch ??= new QuickSearchFile();
            s.QuickSearch.Browser = value;
        }));
    }

    /// <summary>改「延时截图」的等待秒数（1–10）。立即生效（同步 <see cref="AppState.ScreenshotDelaySeconds"/>）并落盘。</summary>
    public static void SetScreenshotDelay(int seconds)
    {
        int value = CaptureDelay.Normalize(seconds);
        AppState.ScreenshotDelaySeconds = value;
        AppLog.Info("Settings", $"延时截图 = {value} 秒");
        Save(() => SettingsStore.Modify(s =>
        {
            s.Screenshot ??= new ScreenshotFile();
            s.Screenshot.DelaySeconds = value;
        }));
    }

    /// <summary>
    /// 允许 / 禁止浏览器动作单元控制浏览器。立即生效并落盘；扩展与桥本身不断开。
    /// </summary>
    public static void SetBrowserEnabled(bool enabled)
    {
        AppState.Browser.Enabled = enabled;
        AppLog.Info("Settings", $"浏览器连接 = {(enabled ? "启用" : "禁用")}");
        Save(() => SettingsStore.Modify(s =>
        {
            s.Browser ??= new BrowserConfig();
            s.Browser.Enabled = enabled;
        }));
    }

    /// <summary>改浏览器连接的默认浏览器（auto / chrome / edge / brave / vivaldi / chromium）。</summary>
    public static void SetBrowserDefault(string browser)
    {
        string value = (browser ?? "").Trim().ToLowerInvariant();
        if (value.Length == 0) value = "auto";
        AppState.Browser.DefaultBrowser = value;
        AppLog.Info("Settings", "默认浏览器 = " + value);
        Save(() => SettingsStore.Modify(s =>
        {
            s.Browser ??= new BrowserConfig();
            s.Browser.DefaultBrowser = value;
        }));
    }

    /// <summary>改网页元素的默认等待超时（100–600000 毫秒）。</summary>
    public static void SetBrowserTimeout(int milliseconds)
    {
        int value = Math.Clamp(milliseconds, 100, 600_000);
        AppState.Browser.DefaultTimeoutMs = value;
        AppLog.Info("Settings", "浏览器默认超时 = " + value + "ms");
        Save(() => SettingsStore.Modify(s =>
        {
            s.Browser ??= new BrowserConfig();
            s.Browser.DefaultTimeoutMs = value;
        }));
    }

    /// <summary>改网页输入方式（auto / synthetic / cdp）。</summary>
    public static void SetBrowserInputMode(string? mode)
    {
        string value = NormalizeInputMode(mode);
        AppState.Browser.InputMode = value;
        AppLog.Info("Settings", "浏览器输入方式 = " + value);
        Save(() => SettingsStore.Modify(s =>
        {
            s.Browser ??= new BrowserConfig();
            s.Browser.InputMode = value;
        }));
    }

    /// <summary>「打开网页」默认在后台打开（不抢焦点）。</summary>
    public static void SetBrowserOpenInBackground(bool background)
    {
        AppState.Browser.OpenInBackground = background;
        AppLog.Info("Settings", "打开网页默认后台 = " + (background ? "是" : "否"));
        Save(() => SettingsStore.Modify(s =>
        {
            s.Browser ??= new BrowserConfig();
            s.Browser.OpenInBackground = background;
        }));
    }

    /// <summary>动作编辑器「拾取网页元素」弹窗的「自动跳转」偏好（默认关）。</summary>
    public static void SetBrowserPickAutoJump(bool enabled)
    {
        AppState.Browser.PickAutoJump = enabled;
        AppLog.Info("Settings", "拾取网页元素自动跳转 = " + (enabled ? "开" : "关"));
        Save(() => SettingsStore.Modify(s =>
        {
            s.Browser ??= new BrowserConfig();
            s.Browser.PickAutoJump = enabled;
        }));
    }

    /// <summary>输入方式只认 auto / synthetic / cdp，其它值（含空）一律变回 auto。</summary>
    public static string NormalizeInputMode(string? mode) =>
        (mode ?? "").Trim().ToLowerInvariant() switch
        {
            "synthetic" => "synthetic",
            "cdp" => "cdp",
            _ => "auto",
        };

    /// <summary>改允许动作操作的站点（换行分隔；<c>*</c> = 不限制）。</summary>
    public static void SetBrowserAllowedHosts(string? text)
    {
        string value = NormalizeAllowedHosts(text);
        AppState.Browser.AllowedHosts = value;
        AppLog.Info("Settings", "浏览器站点白名单 = " + value.Replace('\n', ' '));
        Save(() => SettingsStore.Modify(s =>
        {
            s.Browser ??= new BrowserConfig();
            s.Browser.AllowedHosts = value;
        }));
    }

    /// <summary>白名单归一化：去空白 / 去重 / 统一换行；空 = <c>*</c>，有一项 <c>*</c> 就整体不限制。</summary>
    public static string NormalizeAllowedHosts(string? text)
    {
        var parts = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in (text ?? "").Split(
                     new[] { '\r', '\n', ',', ';' },
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string value = raw.Trim();
            if (value.Length == 0) continue;
            if (value == "*") return "*";
            if (seen.Add(value)) parts.Add(value);
        }

        return parts.Count == 0 ? "*" : string.Join("\n", parts);
    }

    /// <summary>把改动写回配置（读磁盘→改一个字段→只写该域）。
    /// 落盘放后台线程：这些入口可能在钩子回调路径上被调用，
    /// 钩子回调不得阻塞（&gt;300ms 系统会卸载钩子）；状态本身已同步改完。
    /// 读-改-写经 <see cref="ConfigIO"/> 加锁，避免与设置窗口的保存互相覆盖。</summary>
    private static void Save(Action write)
    {
        System.Threading.Tasks.Task.Run(() =>
        {
            try { write(); }
            catch (Exception ex) { CrashLog.Write("Settings.Save", ex); }
        });
    }
}
