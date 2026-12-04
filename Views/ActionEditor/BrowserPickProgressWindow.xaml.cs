using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using LTools.Core.Link;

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
/// </remarks>
public partial class BrowserPickProgressWindow : Window
{
    private readonly string _token = Guid.NewGuid().ToString("N");
    private BrowserPickResultDto? _picked;
    private bool _done;

    private BrowserPickProgressWindow(Window? owner)
    {
        InitializeComponent();
        if (owner != null) Owner = owner;
        Topmost = owner?.Topmost ?? false;
        ShowInTaskbar = owner == null;
        WindowSizing.CenterWhenNoOwner(this, owner);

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
            return;
        }

        StatusText.Text = "等待你在浏览器里点选…";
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
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
