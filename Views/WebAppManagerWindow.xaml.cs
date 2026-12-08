using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LTools.Core;
using LTools.Core.Ai;
using LTools.Core.Link;
using LTools.Features.Units.Screen;
using LTools.Features.Web;
using Drawing = System.Drawing;

namespace LTools.Views;

/// <summary>
/// 「Web 应用管理器」：看运行中的应用、复制地址 / 二维码、管令牌与访问密码、加多用户。
/// </summary>
/// <remarks>
/// <para>
/// 数据全走链路（<see cref="WebControl"/>）：配置与凭据的物理写者是执行器，宿主不直接读
/// <c>api/web.json</c>。窗口关掉不会停止应用；停止走明确按钮。
/// </para>
/// <para>
/// 明文令牌 / 密码只在用户点「显示 / 复制 / 重置」时单次取回，显示完不再缓存；
/// 二维码用同一份地址画，手机扫码就能进（局域网地址在支持后自动带上）。
/// </para>
/// </remarks>
public partial class WebAppManagerWindow : Window
{
    private static WebAppManagerWindow? _window;

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private bool _loading;
    private string _selected = "";
    private WebUsersReply? _users;

    /// <summary>列表一行。</summary>
    public sealed class AppRow
    {
        internal AppRow(WebAppSummary info)
        {
            Info = info;
            Name = info.Name;
            Subtitle = $"{info.Key} · {info.Sessions} 会话 · {info.Runs} 运行";
        }

        internal WebAppSummary Info { get; }

        public string Name { get; }

        public string Subtitle { get; }
    }

    /// <summary>用户一行。</summary>
    public sealed class UserRow
    {
        internal UserRow(WebUserInfo info)
        {
            Info = info;
            Display = $"{info.Name} · {(info.Role == "operator" ? "可执行" : "只读")}"
                      + (info.Disabled ? " · 已禁用" : "");
        }

        internal WebUserInfo Info { get; }

        public string Display { get; }

        public override string ToString() => Display;
    }

    public static void Open()
    {
        if (_window is { IsVisible: true })
        {
            _window.Activate();
            return;
        }

        _window = new WebAppManagerWindow();
        _window.Show();
    }

    public WebAppManagerWindow()
    {
        InitializeComponent();

        _timer.Tick += async (_, _) => await ReloadAsync();
        Loaded += async (_, _) =>
        {
            await ReloadAsync();
            _timer.Start();
        };
        Closed += (_, _) => _timer.Stop();
    }

    private async System.Threading.Tasks.Task ReloadAsync()
    {
        if (_loading) return;
        _loading = true;
        try
        {
            (WebState? state, string? error) = await WebControl.StatusAsync();
            if (state == null)
            {
                HeaderText.Text = "主程序没连上：" + (error ?? "不知道原因");
                return;
            }

            string status = state.Running
                ? $"运行中：{state.RunningPort} 端口，{state.Apps.Count} 个应用"
                : state.Enabled ? "已启用，暂无运行中的应用" : "总开关没开";
            HeaderText.Text = status + (state.LastError is { Length: > 0 } e ? " · 错误：" + e : "");

            string keep = _selected;
            AppList.ItemsSource = state.Apps.Select(app => new AppRow(app)).ToList();
            EmptyText.Visibility = state.Apps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            AppRow? row = state.Apps.Select(app => new AppRow(app))
                .FirstOrDefault(item => item.Info.Key == keep);

            if (row != null)
            {
                AppList.SelectedItem = AppList.Items.Cast<AppRow>().FirstOrDefault(i => i.Info.Key == keep);
            }
            else
            {
                _selected = "";
                DetailsPanel.IsEnabled = false;
                _users = null;
            }
        }
        finally
        {
            _loading = false;
        }
    }

    private async void AppList_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (AppList.SelectedItem is not AppRow row) return;

        _selected = row.Info.Key;
        DetailsPanel.IsEnabled = true;

        NameText.Text = row.Info.Name;
        string url = row.Info.LanUrl ?? row.Info.Url;
        UrlBox.Text = url;
        InfoText.Text = $"key：{row.Info.Key} · 本机：{row.Info.Url} · 登录：{AuthLabel(row.Info.Auth)} · " +
                        $"数据：{(row.Info.Shared ? "共享" : "每会话独立")} · " +
                        $"{row.Info.Sessions} 会话 · {row.Info.Runs} 运行" +
                        (row.Info.LastError is { Length: > 0 } err ? " · 错误：" + err : "");

        RenderQr(url);
        SecretText.Text = "";
        ShowTokenBox.IsChecked = false;

        (WebUsersReply? users, _) = await WebControl.UsersAsync(row.Info.Key);
        _users = users;
        TokenBox.Text = users?.MaskedToken ?? "";
        UsersPanel.Visibility = row.Info.Auth == "users" ? Visibility.Visible : Visibility.Collapsed;
        UserList.ItemsSource = users?.Users.Select(info => new UserRow(info)).ToList();
    }

    private static string AuthLabel(string auth) => auth switch
    {
        "none" => "无密码",
        "users" => "多用户",
        _ => "访问密码",
    };

    private void RenderQr(string url)
    {
        try
        {
            using Drawing.Bitmap bitmap = QrCodeAlgorithms.Generate(url, 264, 2, "M");
            QrImage.Source = ToSource(bitmap);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Web", $"管理器的二维码画不出来：{ex.Message}");
            QrImage.Source = null;
        }
    }

    private static BitmapSource ToSource(Drawing.Bitmap bitmap)
    {
        IntPtr handle = bitmap.GetHbitmap();
        try
        {
            return Imaging.CreateBitmapSourceFromHBitmap(handle, IntPtr.Zero, Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
        }
        finally
        {
            DeleteObject(handle);
        }
    }

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    private void OpenUrl_Click(object sender, RoutedEventArgs e)
    {
        string url = UrlBox.Text.Trim();
        if (url.Length == 0) return;

        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { AppLog.Warn("Web", $"打开浏览器失败：{ex.Message}"); }
    }

    private void CopyUrl_Click(object sender, RoutedEventArgs e) => Copy(UrlBox.Text);

    private async void ShowToken_Changed(object sender, RoutedEventArgs e)
    {
        if (_selected.Length == 0) return;

        if (ShowTokenBox.IsChecked != true)
        {
            TokenBox.Text = _users?.MaskedToken ?? "";
            return;
        }

        (WebRevealReply? reply, string? error) = await WebControl.RevealTokenAsync(_selected);
        TokenBox.Text = reply?.Token ?? "读不到：" + (error ?? "不知道原因");
    }

    private async void CopyToken_Click(object sender, RoutedEventArgs e)
    {
        if (_selected.Length == 0) return;

        (WebRevealReply? reply, string? error) = await WebControl.RevealTokenAsync(_selected);
        if (reply == null)
        {
            SecretText.Text = "读令牌失败：" + (error ?? "不知道原因");
            return;
        }

        Copy(reply.Token);
        SecretText.Text = "令牌已复制";
    }

    private async void ResetToken_Click(object sender, RoutedEventArgs e)
    {
        if (_selected.Length == 0) return;
        if (!AiUi.Confirm("重置应用令牌", "旧令牌立刻失效，已经写进脚本的调用会 401。继续？")) return;

        (WebRevealReply? reply, string? error) = await WebControl.ResetTokenAsync(_selected);
        if (reply == null)
        {
            SecretText.Text = "重置失败：" + (error ?? "不知道原因");
            return;
        }

        ShowTokenBox.IsChecked = true;
        TokenBox.Text = reply.Token;
        SecretText.Text = "令牌已重置，记得更新脚本";
    }

    private async void ResetPassword_Click(object sender, RoutedEventArgs e)
    {
        if (_selected.Length == 0) return;
        if (!AiUi.Confirm("重置访问密码", "旧密码立刻失效，已登录的页面要重新登录。继续？")) return;

        (WebPasswordReply? reply, string? error) = await WebControl.SetPasswordAsync(_selected, null);
        SecretText.Text = reply == null
            ? "重置失败：" + (error ?? "不知道原因")
            : "新密码（只显示这一次）：" + reply.Password;
    }

    private async void AddUser_Click(object sender, RoutedEventArgs e)
    {
        if (_selected.Length == 0) return;

        string user = UserNameBox.Text.Trim();
        if (user.Length == 0)
        {
            SecretText.Text = "先填用户名";
            return;
        }

        string? password = UserPasswordBox.Text.Length == 0 ? null : UserPasswordBox.Text;
        string role = UserRoleBox.SelectedIndex == 0 ? "viewer" : "operator";

        (WebUsersReply? reply, string? error) = await WebControl.AddUserAsync(_selected, user, password, role);
        if (reply == null)
        {
            SecretText.Text = "添加失败：" + (error ?? "不知道原因");
            return;
        }

        _users = reply;
        UserList.ItemsSource = reply.Users.Select(info => new UserRow(info)).ToList();
        UserNameBox.Text = "";
        UserPasswordBox.Text = "";
        SecretText.Text = reply.Password is { Length: > 0 } generated
            ? $"{user} 的密码（只显示这一次）：{generated}"
            : "用户已添加";
    }

    private UserRow? SelectedUser() => UserList.SelectedItem as UserRow;

    private async void ToggleUser_Click(object sender, RoutedEventArgs e)
    {
        UserRow? row = SelectedUser();
        if (row == null || _selected.Length == 0) return;

        (WebUsersReply? reply, string? error) = await WebControl.UpdateUserAsync(
            _selected, row.Info.Name, role: null, disabled: !row.Info.Disabled);

        if (reply == null) { SecretText.Text = "操作失败：" + (error ?? "不知道原因"); return; }

        _users = reply;
        UserList.ItemsSource = reply.Users.Select(info => new UserRow(info)).ToList();
        SecretText.Text = row.Info.Disabled ? "已启用" : "已禁用（会话立即失效）";
    }

    private async void ResetUserPassword_Click(object sender, RoutedEventArgs e)
    {
        UserRow? row = SelectedUser();
        if (row == null || _selected.Length == 0) return;

        (WebUsersReply? reply, string? error) = await WebControl.ResetUserPasswordAsync(_selected, row.Info.Name);
        if (reply == null) { SecretText.Text = "重置失败：" + (error ?? "不知道原因"); return; }

        _users = reply;
        UserList.ItemsSource = reply.Users.Select(info => new UserRow(info)).ToList();
        SecretText.Text = reply.Password is { Length: > 0 } generated
            ? $"{row.Info.Name} 的新密码（只显示这一次）：{generated}"
            : "密码已重置";
    }

    private async void DeleteUser_Click(object sender, RoutedEventArgs e)
    {
        UserRow? row = SelectedUser();
        if (row == null || _selected.Length == 0) return;
        if (!AiUi.Confirm("删除用户", $"删除「{row.Info.Name}」后这个账号立刻失效。继续？")) return;

        (WebUsersReply? reply, string? error) = await WebControl.DeleteUserAsync(_selected, row.Info.Name);
        if (reply == null) { SecretText.Text = "删除失败：" + (error ?? "不知道原因"); return; }

        _users = reply;
        UserList.ItemsSource = reply.Users.Select(info => new UserRow(info)).ToList();
        SecretText.Text = "用户已删除";
    }

    private async void StopAll_Click(object sender, RoutedEventArgs e)
    {
        if (!AiUi.Confirm("停止全部 Web 应用", "正在 serve 的动作会结束（closed = true）。继续？")) return;

        (WebState? state, string? error) = await WebControl.StopAllAsync();
        if (state == null) SecretText.Text = "停止失败：" + (error ?? "不知道原因");
        await ReloadAsync();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await ReloadAsync();

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Copy(string text)
    {
        try
        {
            Clipboard.SetText(text ?? "");
            SecretText.Text = "已复制";
        }
        catch (Exception ex)
        {
            SecretText.Text = "复制失败：" + ex.Message;
        }
    }
}
