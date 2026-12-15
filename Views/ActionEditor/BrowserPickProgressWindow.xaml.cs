using System;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using LTools.Core;
using LTools.Core.Link;
using LTools.Features;

namespace LTools.Views;

/// <summary>
/// 「拾取网页元素…」的等待窗口：浏览器会话在执行器里，这里只等结果。
/// </summary>
/// <remarks>
/// <para>
/// 窗口先显示、连接结果稍后到：连不上 / 正在跑动作 / 浏览器没开都把原因直接写在窗口里，
/// 不再叠一张提示框。成功后自己关闭，<see cref="Pick"/> 把定位器交回调用方。
/// </para>
/// <para>
/// 用户点取消 / 按 Esc / 关窗口都发一次 <c>browser.pick.cancel</c>，页面里的覆盖层立刻收尾；
/// 主程序中途断开时 <see cref="BrowserPickBridge.Lost"/> 把窗口收成一条原因。
/// </para>
/// <para>
/// 「自动跳转」默认关、开关状态记在 <c>settings.json</c> 的 <c>Browser.PickAutoJump</c>。
/// 开启时拾取开始或中途打开开关都立刻把浏览器切前台；任何结束路径按结束时的开关状态切回发起本次取值的
/// 编辑窗口。切换失败不报错阻塞，退回手动操作（见 <see cref="BrowserPickAutoJump"/>）。
/// </para>
/// </remarks>
public partial class BrowserPickProgressWindow : Window
{
    private readonly string _token = Guid.NewGuid().ToString("N");
    private readonly BrowserPickAutoJump _autoJump = new();
    private readonly IntPtr _editorHwnd;
    private BrowserPickResultDto? _picked;
    private bool _done;
    private bool _pickStarted;
    private bool _syncingAutoJump;

    private BrowserPickProgressWindow(Window? owner)
    {
        InitializeComponent();
        _editorHwnd = ResolveEditorHandle(owner);
        if (owner != null) Owner = owner;
        Topmost = owner?.Topmost ?? false;
        ShowInTaskbar = owner == null;
        WindowSizing.CenterWhenNoOwner(this, owner);

        _autoJump.Initialize(AppState.Browser.PickAutoJump);
        _syncingAutoJump = true;
        AutoJumpBox.IsChecked = _autoJump.Enabled;
        _syncingAutoJump = false;

        BrowserPickBridge.Result += OnResult;
        BrowserPickBridge.Lost += OnLost;
        Loaded += OnLoaded;
        Closing += OnClosing;
        Closed += (_, _) =>
        {
            BrowserPickBridge.Result -= OnResult;
            BrowserPickBridge.Lost -= OnLost;
        };
    }

    /// <summary>
    /// 打开等待窗口并在浏览器里点选一个元素。取消 / 超时 / 失败返回 null（原因已在窗口里显示）。
    /// </summary>
    internal static BrowserPickResultDto? Pick(Window? owner)
    {
        if (!BrowserPickBridge.IsConnected)
        {
            ConfirmDialog.Info(owner, "拾取网页元素", "界面宿主没连上主程序");
            return null;
        }

        if (BrowserPickBridge.IsBusy)
        {
            ConfirmDialog.Info(owner, "拾取网页元素", "已有拾取在进行，先完成或取消它");
            return null;
        }

        var window = new BrowserPickProgressWindow(owner);
        window.ShowDialog();
        return window._picked;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        // -1 = 一直等：页面里的拾取器不设超时，停止热键 / 取消按钮负责收尾。
        (bool ok, string? error) = await BrowserPickBridge.StartAsync(_token, null, 60000, "editor");
        if (_done) return;

        if (!ok)
        {
            _done = true;
            ShowError(error ?? "没能开始拾取");
            SwitchBackToEditor();
            return;
        }

        StatusText.Text = "等待你在浏览器里点选…";
        _pickStarted = true;
        if (_autoJump.OnPickStarted()) RequestFocusBrowser();
    }

    private void AutoJumpBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingAutoJump) return;
        bool on = AutoJumpBox.IsChecked == true;
        bool focusNow = _autoJump.SetEnabled(on);
        Settings.SetBrowserPickAutoJump(on);
        if (focusNow && _pickStarted) RequestFocusBrowser();
    }

    private void RequestFocusBrowser() => _ = BrowserPickBridge.FocusAsync(_token);

    private void SwitchBackToEditor()
    {
        if (!_autoJump.OnEnded()) return;
        IntPtr hwnd = _editorHwnd;
        if (hwnd == IntPtr.Zero) return;
        _ = Task.Run(() =>
        {
            bool ok = WindowAction.TryActivateWindow(hwnd);
            if (ok) AppLog.Info("Browser", "自动跳转：已切回编辑窗口");
            else AppLog.Warn("Browser", "自动跳转：切回编辑窗口失败（窗口可能已关闭）");
        });
    }

    /// <summary>发起本次取值的窗口（编辑器 / 面板等，传入的 Owner），不是假设的主窗口。</summary>
    private static IntPtr ResolveEditorHandle(Window? owner)
    {
        if (owner != null)
        {
            IntPtr handle = new WindowInteropHelper(owner).Handle;
            if (handle != IntPtr.Zero) return handle;
        }

        Window? main = Application.Current?.MainWindow;
        return main != null ? new WindowInteropHelper(main).Handle : IntPtr.Zero;
    }

    private void OnResult(BrowserPickEvent evt)
    {
        if (!string.Equals(evt.Token, _token, StringComparison.Ordinal)) return;
        Dispatcher.BeginInvoke(new Action(() => Apply(evt)));
    }

    private void Apply(BrowserPickEvent evt)
    {
        if (_done) return;
        _done = true;
        SwitchBackToEditor();

        if (evt.Ok && evt.Result is { } result)
        {
            _picked = result;
            Close();
            return;
        }

        // 用户自己取消：页面那边已经收尾，窗口直接关，不再弹原因。
        if (string.Equals(evt.Code, "cancel", StringComparison.OrdinalIgnoreCase))
        {
            Close();
            return;
        }

        ShowError(evt.Error ?? "拾取失败");
    }

    private void OnLost()
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_done) return;
            _done = true;
            ShowError("主程序连接已断开，这次拾取没有结果");
            SwitchBackToEditor();
        }));
    }

    private void ShowError(string message)
    {
        StatusText.Text = message;
        StatusText.Foreground = (Brush)FindResource("DangerBrush");
        HintBox.Visibility = Visibility.Collapsed;
        CloseBtn.Content = "关闭";
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_done) return;
        _done = true;
        BrowserPickBridge.Cancel(_token);
        SwitchBackToEditor();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
