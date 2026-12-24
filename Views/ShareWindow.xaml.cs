using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LTools.Config;
using LTools.Core;
using LTools.Core.Share;
using LTools.Features;
using LTools.Features.Units.Screen;
using LTools.Views.Controls;

namespace LTools.Views;

/// <summary>
/// 局域网共享的管理窗口：顶部状态条 + 两个页签（收发 / 设置）。
/// </summary>
/// <remarks>
/// 关窗**不停止**共享；只有关程序或在这里点「停止」才停。列表靠 1 秒轮询，
/// 也接受资源管理器直接往 <c>share/files/</c> 放文件（清单是唯一来源）。
/// </remarks>
public partial class ShareWindow : Window
{
    private readonly ShareStore _store = ShareStore.Default;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

    private string? _qrUrl;
    private int _qrIndex;
    private string _listSignature = "";
    private bool _closed;
    private bool _dragLogged;

    /// <summary>刷新回填「接收」分段 / 上限输入时别再触发一次保存。</summary>
    private bool _syncingInbound;
    private bool _syncingLimit;

    /// <summary>上限输入框有尚未应用的编辑（含单位切换）；定时刷新不得覆盖。</summary>
    private bool _uploadDirty;
    private bool _uploadLoaded;
    private long _syncedUploadBytes;

    /// <summary>备用地址列表是否展开（默认折叠成一行）。</summary>
    private bool _urlBackupOpen;

    /// <summary>二维码放大弹层是否打开（Esc / 遮罩 / 关闭按钮退出）。</summary>
    private bool _qrZoomOpen;

    /// <summary>已见过的收到条目（首次刷新只建基线，之后新增才提示「收到」）。</summary>
    private HashSet<string>? _knownInbox;

    /// <summary>上次建基线的接收目录：换目录后先重置基线，别把新目录既有条目误报成刚收到。</summary>
    private string _knownInboxDir = "";

    /// <summary>最近一次新收到提示的文案（冒烟可断言切目录不误报；不影响界面）。</summary>
    private string _lastInboxNotice = "";

    /// <summary>文字条目的正文预览（按 路径 + 修改时间 + 大小 缓存，1 秒轮询不会反复读盘）。</summary>
    private readonly Dictionary<string, (DateTime Stamp, long Size, string Text)> _previews = new();

    private DispatcherTimer? _hintTimer;

    private static ShareWindow? _open;

    public ShareWindow()
    {
        InitializeComponent();

        ClipboardGlyph.FontFamily = IconCatalog.GlyphFont;
        PlusGlyph.FontFamily = IconCatalog.GlyphFont;

        SendBtn.IsEnabled = false;
        ComposeBox.ContextMenu = BuildComposeMenu();
        PreviewKeyDown += Window_PreviewKeyDown;

        var rows = new ShareRowSelector
        {
            Plain = (DataTemplate)FindResource("ShareRowTemplate"),
            Text = (DataTemplate)FindResource("ShareTextRowTemplate"),
        };
        OutList.ItemTemplateSelector = rows;
        InList.ItemTemplateSelector = rows;

        OutView.Visibility = Visibility.Collapsed;
        InView.Visibility = Visibility.Visible;

        // 拖放走标准 OLE（XAML 里 AllowDrop + PreviewDragOver / PreviewDrop）：共享窗口住在
        // 普通权限宿主里，资源管理器拖过来不会被 UIPI 拦。

        _timer.Tick += (_, _) => Refresh();
        Loaded += (_, _) =>
        {
            ShareServer.Changed += OnServerChanged;
            HookTransfers();
            // 窗口先出来，地址 / 接收项 / 文件列表在下一帧补上（首次打开不卡在建列表上）。
            DeferredFill.AfterPaint(this, Refresh);
            _timer.Start();
            ComposeBox.Focus();
        };
        Closed += (_, _) =>
        {
            _closed = true;
            _timer.Stop();
            ShareServer.Changed -= OnServerChanged;
            UnhookTransfers();
            if (ReferenceEquals(_open, this)) _open = null;
        };
    }

    /// <summary>
    /// 打开（或唤起）**本进程**里的共享窗口。
    /// </summary>
    /// <remarks>
    /// 只有两处会用它：界面宿主（<c>UiHost.exe</c>，普通权限）与冒烟。
    /// 主程序里别调它——主程序是提权的，在这里开的窗口收不到 Explorer 的拖放；
    /// 托盘 / 内置功能走 <see cref="UiHostProcess.ShowShareWindow"/>（把宿主拉起来 / 唤起）。
    /// </remarks>
    public static void ShowOrActivate()
    {
        if (_open is { IsLoaded: true })
        {
            WindowFront.Show(_open);
            return;
        }

        _open = new ShareWindow();
        WindowFront.Show(_open);
    }

    /// <summary>
    /// 共享窗开着就藏起来（宿主收到「运行动作」意图时用）：不关窗、不停止共享。
    /// 关窗由用户自己点，宿主不替它决定进程去留。
    /// </summary>
    public static void HideIfOpen()
    {
        if (_open is { IsLoaded: true, IsVisible: true }) _open.Hide();
    }

    private void OnServerChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Ui.Post(Refresh);
            return;
        }
        Refresh();
    }
}
