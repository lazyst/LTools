using System;
using System.IO;
using LTools.Config;
using LTools.Views;

namespace LTools.Core.SelfTest;

/// <summary>
/// 顶部运行指示器：鼠标穿透策略与「显示顶部运行提示」总开关（默认 / 持久化 / 即时恢复计划）。
/// 真窗口的 WS_EX_TRANSPARENT、各状态的显示与开关即时切换由 <c>tests/IndicatorSmoke</c> 验证。
/// </summary>
internal static class IndicatorSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("indicator", "运行指示器：录制 / 倒计时 / 自动化 / 宏回放的鼠标穿透判定", ClickThroughPolicy));
        cases.Add(new("indicator", "运行提示开关：默认显示，关闭后所有状态都不显示", SettingDefault));
        cases.Add(new("indicator", "运行提示开关：settings.json 读写持久化 / AppState 即时同步", SettingPersistence));
        cases.Add(new("indicator", "运行提示开关：关闭 / 开启时的即时恢复计划", RefreshPlan));
    }

    private static void ClickThroughPolicy()
    {
        Check.True(RecordingIndicatorWindow.WantsClickThrough(false, false, false),
            "录制 / 倒计时：默认穿透");
        Check.True(RecordingIndicatorWindow.WantsClickThrough(false, true, false),
            "录制 / 倒计时：指针在按钮上也穿透");

        Check.True(RecordingIndicatorWindow.WantsClickThrough(true, false, false),
            "自动化运行：指针不在按钮上时穿透");
        Check.False(RecordingIndicatorWindow.WantsClickThrough(true, true, false),
            "自动化运行：指针停在可点按钮上时可点");

        Check.True(RecordingIndicatorWindow.WantsClickThrough(true, false, true),
            "宏回放中：始终穿透");
        Check.True(RecordingIndicatorWindow.WantsClickThrough(true, true, true),
            "宏回放中：指针停在按钮上也强制穿透");
    }

    private static void SettingDefault()
    {
        Check.True(new SettingsFile().ShowRunIndicator, "SettingsFile 默认显示顶部运行提示");
        Check.True(new AppConfig().ShowRunIndicator, "AppConfig 默认显示顶部运行提示");
        Check.True(RecordingIndicatorWindow.AllowsIndicator(true), "开关打开：允许显示运行提示窗");
        Check.False(RecordingIndicatorWindow.AllowsIndicator(false), "开关关闭：所有状态都不显示运行提示窗");
    }

    private static void SettingPersistence()
    {
        string root = Path.Combine(Path.GetTempPath(),
            "ltools-indicator-setting-" + Guid.NewGuid().ToString("N")[..8]);
        string anchor = Path.Combine(root, "LTools.json");
        bool old = AppState.ShowRunIndicator;
        try
        {
            SettingsStore.Modify(anchor, s => s.ShowRunIndicator = false);
            Check.False(SettingsStore.Read(anchor).ShowRunIndicator, "关闭后写盘并读回 false");
            string json = File.ReadAllText(ConfigBundle.SettingsPath(anchor));
            Check.Contains(json, "\"ShowRunIndicator\": false", "settings.json 带 ShowRunIndicator=false");

            SettingsStore.Modify(anchor, s => s.ShowRunIndicator = true);
            Check.True(SettingsStore.Read(anchor).ShowRunIndicator, "打开后写盘并读回 true");

            AppState.ApplySettings(new SettingsFile { ShowRunIndicator = false });
            Check.False(AppState.ShowRunIndicator, "配置同步到 AppState：关闭");
            Check.False(RecordingIndicatorWindow.AllowsIndicator(AppState.ShowRunIndicator),
                "关闭后的 AppState 判定为不显示");

            AppState.ApplySettings(new SettingsFile { ShowRunIndicator = true });
            Check.True(AppState.ShowRunIndicator, "配置同步到 AppState：打开");
            Check.True(RecordingIndicatorWindow.AllowsIndicator(AppState.ShowRunIndicator),
                "打开后的 AppState 判定为显示");
        }
        finally
        {
            AppState.ShowRunIndicator = old;
            try { Directory.Delete(root, recursive: true); } catch { /* 清理失败不影响断言 */ }
        }
    }

    private static void RefreshPlan()
    {
        // 关闭优先：不论正在录制 / 倒计时 / 运行中 / 已显示，关掉后一律收起。
        Check.Equal(RecordingIndicatorWindow.IndicatorRestore.Hidden,
            RecordingIndicatorWindow.DecideRestore(false, recording: true, countdownActive: true,
                automationShowing: true, runningCount: 3, allWaitingForUser: false),
            "关闭：录制中也不显示");
        Check.Equal(RecordingIndicatorWindow.IndicatorRestore.Hidden,
            RecordingIndicatorWindow.DecideRestore(false, recording: false, countdownActive: true,
                automationShowing: false, runningCount: 2, allWaitingForUser: false),
            "关闭：倒计时中也不显示");
        Check.Equal(RecordingIndicatorWindow.IndicatorRestore.Hidden,
            RecordingIndicatorWindow.DecideRestore(false, recording: false, countdownActive: false,
                automationShowing: true, runningCount: 2, allWaitingForUser: false),
            "关闭：运行中立即隐藏");

        // 打开：按当前真实状态恢复，且不重开空窗口。
        Check.Equal(RecordingIndicatorWindow.IndicatorRestore.Recording,
            RecordingIndicatorWindow.DecideRestore(true, recording: true, countdownActive: true,
                automationShowing: false, runningCount: 0, allWaitingForUser: false),
            "打开：录制中恢复录制提示");
        Check.Equal(RecordingIndicatorWindow.IndicatorRestore.Countdown,
            RecordingIndicatorWindow.DecideRestore(true, recording: false, countdownActive: true,
                automationShowing: false, runningCount: 1, allWaitingForUser: false),
            "打开：倒计时中恢复倒计时提示");
        Check.Equal(RecordingIndicatorWindow.IndicatorRestore.Keep,
            RecordingIndicatorWindow.DecideRestore(true, recording: false, countdownActive: false,
                automationShowing: true, runningCount: 1, allWaitingForUser: true),
            "打开：已经在显示（含正在停止说明）不重画");
        Check.Equal(RecordingIndicatorWindow.IndicatorRestore.Automation,
            RecordingIndicatorWindow.DecideRestore(true, recording: false, countdownActive: false,
                automationShowing: false, runningCount: 2, allWaitingForUser: false),
            "打开：运行中恢复自动化提示");
        Check.Equal(RecordingIndicatorWindow.IndicatorRestore.Hidden,
            RecordingIndicatorWindow.DecideRestore(true, recording: false, countdownActive: false,
                automationShowing: false, runningCount: 0, allWaitingForUser: false),
            "打开：没有录制 / 倒计时 / 运行时不显示空窗口");
        Check.Equal(RecordingIndicatorWindow.IndicatorRestore.Hidden,
            RecordingIndicatorWindow.DecideRestore(true, recording: false, countdownActive: false,
                automationShowing: false, runningCount: 1, allWaitingForUser: true),
            "打开：全部在等用户操作时不显示");
    }
}
