using System.Collections;
using System.IO;
using System.Linq.Expressions;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LTools.Core.Share;

namespace ShareSmoke;

/// <summary>
/// 共享窗口的界面冒烟：真开窗口、真点按钮、真走拖放 / 粘贴。
/// 覆盖：两页签、发送 / 接收视角、光标继承、右栏紧凑布局、上限自由输入、地址打开、
/// 接收目录、本机昵称、端口失败回滚、传输任务与轻提示。
/// </summary>
internal static class UiSmoke
{
    private static readonly Type StoreType =
        typeof(ShareOptions).Assembly.GetType("LTools.Core.Share.ShareStore", true)!;

    private static readonly Type ItemType =
        typeof(ShareOptions).Assembly.GetType("LTools.Core.Share.ShareItem", true)!;

    private static readonly Type ServerType =
        typeof(ShareOptions).Assembly.GetType("LTools.Core.Share.ShareServer", true)!;

    private static Window _window = null!;
    private static string _tempRoot = "";

    public static void Run(Action<bool, string> check, string tempRoot, bool explorerDrag = false)
    {
        Exception? error = null;

        var thread = new Thread(() =>
        {
            try { RunCore(check, tempRoot, explorerDrag); }
            catch (Exception ex) { error = ex; }
        })
        {
            IsBackground = true,
        };

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (error != null)
        {
            Console.WriteLine(error);
            check(false, "界面冒烟未抛异常：" + error.Message);
        }
    }

    private static void RunCore(Action<bool, string> check, string tempRoot, bool explorerDrag)
    {
        _tempRoot = tempRoot;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/LTools;component/Themes/Modern.xaml", UriKind.Absolute),
        });

        // 窗口设置保存写临时锚点，别碰仓库 configs/。
        Type configStoreType = typeof(ShareOptions).Assembly.GetType("LTools.Features.ConfigStore", true)!;
        MethodInfo usePathOnly = configStoreType.GetMethod("UsePathOnly", BindingFlags.NonPublic | BindingFlags.Static)!;
        usePathOnly.Invoke(null, new object[] { Path.Combine(tempRoot, "ltools.json") });

        LTools.Views.ShareWindow.ShowOrActivate();
        _window = Application.Current.Windows.OfType<LTools.Views.ShareWindow>().Single();
        Flush();

        var box = (TextBox)Field(_window, "ComposeBox");
        var send = (Button)Field(_window, "SendBtn");
        var clip = (Button)Field(_window, "ClipboardBtn");
        var plus = (Button)Field(_window, "PlusBtn");
        var host = (Border)Field(_window, "ComposeHost");
        var outList = (ItemsControl)Field(_window, "OutList");
        var inList = (ItemsControl)Field(_window, "InList");
        var mainTabs = (TabControl)Field(_window, "MainTabs");
        var outTab = (RadioButton)Field(_window, "OutTab");
        var inTab = (RadioButton)Field(_window, "InTab");
        var outView = (FrameworkElement)Field(_window, "OutView");
        var inView = (FrameworkElement)Field(_window, "InView");
        var side = (Border)Field(_window, "SidePanel");
        var portBox = (TextBox)Field(_window, "PortBox");
        var uploadBox = (TextBox)Field(_window, "UploadBox");
        var unitCombo = (ComboBox)Field(_window, "UploadUnitCombo");
        var inboundAllow = (RadioButton)Field(_window, "InboundAllowTab");
        var inboundConfirm = (RadioButton)Field(_window, "InboundConfirmTab");
        var inboundBlock = (RadioButton)Field(_window, "InboundBlockTab");
        var inboundHint = (TextBlock)Field(_window, "InboundHint");

        Console.WriteLine("== 界面：壳 / 两页签 / 视角 ==");
        check(_window.AllowDrop, "窗口注册了 OLE 拖放（AllowDrop=True）");
        double hostRight = host.TransformToAncestor(_window).Transform(new Point(host.ActualWidth, 0)).X;
        double sideLeft = side.TransformToAncestor(_window).Transform(new Point(0, 0)).X;
        check(hostRight <= sideLeft + 1, $"输入框在左主区，不跨进右栏（右缘 {hostRight:0} ≤ 右栏 {sideLeft:0}）");
        check(mainTabs.Items.Count == 2
              && (mainTabs.Items[0] as TabItem)?.Header as string == "收发"
              && (mainTabs.Items[1] as TabItem)?.Header as string == "设置",
            "窗口有两个页签：收发 / 设置");
        check(mainTabs.SelectedIndex == 0, "默认在「收发」页签");
        check(((TextBlock)Field(_window, "StatusText")).Text.Contains("共享中", StringComparison.Ordinal),
            "顶部状态条显示共享中：" + ((TextBlock)Field(_window, "StatusText")).Text);
        check(((Button)Field(_window, "ToggleBtn")).Content as string == "停止共享", "顶部主操作是「停止共享」");
        check(((TextBlock)Field(_window, "LocalNameText")).Text.StartsWith("主机：", StringComparison.Ordinal),
            "顶部显示主机临时昵称：" + ((TextBlock)Field(_window, "LocalNameText")).Text);
        check(((TextBlock)Field(_window, "OutTitle")).Text.StartsWith("发送", StringComparison.Ordinal),
            "自己的清单叫「发送」");
        check(((TextBlock)Field(_window, "InTitle")).Text.StartsWith("接收", StringComparison.Ordinal),
            "对方发来的清单叫「接收」");
        check((outTab.Content as string) == "发送" && (inTab.Content as string) == "接收",
            "收发页签写「发送 / 接收」");
        check(((TextBlock)Field(_window, "ComposeTargetText")).Text == "发送给连接端",
            "发送区标明发给连接端");
        check(Field(_window, "TransferCard") is Border && Field(_window, "TransferList") is ItemsControl
              && Field(_window, "TransferEmptyText") is TextBlock,
            "右栏有传输卡片（任务列表 / 空状态）");
        check(!Descendants((DependencyObject)Field(_window, "TransferCard")).OfType<TextBlock>()
                .Any(t => (t.Text ?? "").Contains("下一版", StringComparison.Ordinal)
                          || (t.Text ?? "").Contains("占位", StringComparison.Ordinal)),
            "传输卡片不再保留「下一版 / 占位」文案");

        // 页签切换：默认看「接收」，可切到「发送」
        check(inTab.IsChecked == true && outTab.IsChecked != true, "默认选中「接收」页签");
        check(inView.Visibility == Visibility.Visible && outView.Visibility == Visibility.Collapsed,
            "默认看「接收」列表");
        outTab.IsChecked = true;
        Flush();
        check(outView.Visibility == Visibility.Visible && inView.Visibility == Visibility.Collapsed,
            "切到「发送」只显示发送列表");
        inTab.IsChecked = true;
        Flush();
        check(inView.Visibility == Visibility.Visible && outView.Visibility == Visibility.Collapsed,
            "切回「接收」默认页签");

        Console.WriteLine("== 界面：光标（页签、按钮、标签统一箭头）==");
        {
            TabItem tabItem = (TabItem)mainTabs.ItemContainerGenerator.ContainerFromIndex(0);
            tabItem.ApplyTemplate();
            var headerRoot = tabItem.Template.FindName("Root", tabItem) as Grid;
            check(headerRoot != null && headerRoot.Cursor == Cursors.Arrow,
                "页签头模板根是 Arrow 光标");
            static bool Arrow(Cursor? cursor) => cursor == null || cursor == Cursors.Arrow;
            check(Arrow(inView.Cursor) && Arrow(outView.Cursor),
                $"页签内容根默认箭头：in={inView.Cursor?.ToString() ?? "默认 Arrow"}, out={outView.Cursor?.ToString() ?? "默认 Arrow"}");
            check(Arrow(((TextBlock)Field(_window, "InTitle")).Cursor)
                  && Arrow(((TextBlock)Field(_window, "QrHint")).Cursor)
                  && Arrow(side.Cursor),
                $"列表标题 / 提示文字 / 卡片默认箭头：title={((TextBlock)Field(_window, "InTitle")).Cursor?.ToString() ?? "默认 Arrow"}, qr={((TextBlock)Field(_window, "QrHint")).Cursor?.ToString() ?? "默认 Arrow"}, side={side.Cursor?.ToString() ?? "默认 Arrow"}");
            check(host.Cursor != Cursors.IBeam && box.Cursor == Cursors.IBeam,
                $"输入框 IBeam（文本框 {box.Cursor}，外框 {host.Cursor?.ToString() ?? "默认"}）");
            check(send.Cursor == Cursors.Arrow && ((Button)Field(_window, "ApplyUploadBtn")).Cursor == Cursors.Arrow
                  && ((Button)Field(_window, "OpenInboxBtn")).Cursor == Cursors.Arrow,
                "按钮统一箭头光标");
            check(((TextBlock)Field(_window, "MainUrlLink")).Cursor == Cursors.Arrow,
                "地址链接文字是箭头光标（仅点选二维码）");
            // 别处用同一主题的 PanelTabItem：页签头与内容按钮都是 Arrow。
            var probeTabs = new TabControl { Style = (Style)_window.FindResource("PanelTabControl") };
            var probeItem = new TabItem
            {
                Style = (Style)_window.FindResource("PanelTabItem"),
                Header = "探针",
                Content = new TextBlock { Text = "内容" },
            };
            var probeButtonTab = new TabItem
            {
                Style = (Style)_window.FindResource("PanelTabItem"),
                Header = "按钮",
                Content = new Button { Content = "按钮", Style = (Style)_window.FindResource("Btn") },
            };
            probeTabs.Items.Add(probeItem);
            probeTabs.Items.Add(probeButtonTab);
            var probeWindow = new Window { Width = 260, Height = 160, Content = probeTabs, ShowInTaskbar = false };
            probeWindow.Show();
            probeTabs.SelectedIndex = 0;
            Flush();
            probeItem.ApplyTemplate();
            probeTabs.UpdateLayout();
            var probeHeader = probeItem.Template.FindName("Root", probeItem) as Grid;
            var probeText = Descendants(probeTabs).OfType<TextBlock>().FirstOrDefault(t => t.Text == "内容");
            check(probeHeader != null && probeHeader.Cursor == Cursors.Arrow,
                "其他窗口的 PanelTabItem 页签头仍 Arrow");
            check(probeText != null && (probeText.Cursor == null || probeText.Cursor == Cursors.Arrow),
                $"其他窗口的 PanelTabItem 内容文字默认箭头：{probeText?.Cursor?.ToString() ?? "默认 Arrow"}");
            probeTabs.SelectedIndex = 1;
            Flush();
            probeButtonTab.ApplyTemplate();
            probeTabs.UpdateLayout();
            var probeButton = Descendants(probeTabs).OfType<Button>().FirstOrDefault();
            check(probeButton != null && probeButton.Cursor == Cursors.Arrow,
                "其他窗口的 PanelTabItem 内容按钮仍是 Arrow");
            probeWindow.Close();
            Flush();
        }

        Console.WriteLine("== 界面：设置项原位 / 图标字体 ==");
        int portInBox = int.Parse(portBox.Text);
        check(portInBox is >= 1024 and <= 65535, "端口输入框显示当前端口（" + portBox.Text + "）");
        check(uploadBox.Text.Length > 0 && uploadBox.Text.All(c => char.IsDigit(c) || c == '.'),
            "单文件上限输入框显示当前值：" + uploadBox.Text);
        List<string> unitLabels = unitCombo.Items.Cast<ComboBoxItem>().Select(i => i.Content as string ?? "").ToList();
        check(unitLabels.SequenceEqual(new[] { "B", "KB", "MB", "GB", "TB" }),
            "上限自定义单位五档：" + string.Join(" / ", unitLabels));
        check(unitCombo.SelectedIndex == 2, "上限单位默认 MB");

        var applyPortBtn = (Button)Field(_window, "ApplyPortBtn");
        portBox.Text = "123";
        Click(applyPortBtn);
        Flush();
        check(portBox.Text == portInBox.ToString(), "端口填错点「应用端口」就地退回原值（不弹窗）");
        check(((TextBlock)Field(_window, "SettingsHint")).Visibility == Visibility.Visible
              && ((TextBlock)Field(_window, "SettingsHint")).Text.Contains("1024", StringComparison.Ordinal),
            "端口填错点「应用端口」有就地红字提示");
        check(ServerOptions().Port == portInBox, "端口填错点「应用端口」端口未变");

        check((inboundAllow.Content as string) == "自动接收"
              && (inboundConfirm.Content as string) == "需要确认"
              && (inboundBlock.Content as string) == "不接受",
            "「接收方式」三档分段：自动接收 / 需要确认 / 不接受");
        check(inboundAllow.IsChecked == true && inboundConfirm.IsChecked != true && inboundBlock.IsChecked != true,
            "默认选中「自动接收」分段");
        check(inboundHint.Text.Length > 0, "分段下面有一行说明：" + inboundHint.Text);

        inboundConfirm.IsChecked = true;
        Flush();
        check(ServerOptions().Inbound == ShareInbound.confirm, "换到「需要确认」写进运行配置");
        check(inboundHint.Text.Contains("确认框", StringComparison.Ordinal), "说明跟着换成需确认：" + inboundHint.Text);
        inboundAllow.IsChecked = true;
        Flush();
        check(ServerOptions().Inbound == ShareInbound.allow, "换回「自动接收」");

        // 地址列表 / 二维码 / 备用地址折叠 / 复制 / 打开
        var urlList = (ItemsControl)Field(_window, "UrlList");
        var urlRows = ((IEnumerable)urlList.ItemsSource!).Cast<object>().ToList();
        check(urlRows.Count > 0, $"共享地址列出了 {urlRows.Count} 个网卡地址");
        string firstFull = (string)urlRows[0].GetType().GetProperty("Full")!.GetValue(urlRows[0])!;
        check(firstFull.StartsWith("http://", StringComparison.Ordinal), "地址是可打开的完整 URL：" + firstFull);
        var qrBorder = (Border)Field(_window, "QrBorder");
        check(qrBorder.ActualWidth is >= 100 and <= 120 && qrBorder.ActualHeight is >= 100 and <= 120,
            $"二维码紧凑尺寸 {qrBorder.ActualWidth:0}×{qrBorder.ActualHeight:0}（104–120 左右）");
        var mainRow = (Border)Field(_window, "MainUrlRow");
        var mainLink = (TextBlock)Field(_window, "MainUrlLink");
        var mainOpen = (Button)Field(_window, "MainUrlOpenBtn");
        var backupToggle = (Button)Field(_window, "BackupToggleBtn");
        var mainCopy = (Button)Field(_window, "MainUrlCopyBtn");
        check(mainLink.Text == firstFull && mainLink.TextTrimming != TextTrimming.None
              && mainLink.ToolTip is string mainTip && mainTip.Contains(firstFull, StringComparison.Ordinal)
              && mainOpen.Content as string == "打开" && mainOpen.CommandParameter as string == firstFull
              && mainCopy.Content as string == "复制" && mainCopy.CommandParameter as string == firstFull
              && mainRow.Tag is int mainRowIndex && mainRowIndex == 0
              && mainOpen.Cursor == Cursors.Arrow && mainCopy.Cursor == Cursors.Arrow && mainOpen.Focusable,
            "主地址单行截断 + 完整 ToolTip，带「打开」与「复制」两个箭头光标按钮（打开可聚焦）");
        check(backupToggle.Visibility == Visibility.Visible
              && (backupToggle.Content as string ?? "") == (ServerOptions().RequireToken ? "需要访问令牌 · " : "")
                  + urlRows.Count + " 个备用地址 ▾",
            "备用地址折叠成一行小字（N 个备用地址，需要令牌时带前缀）：" + backupToggle.Content);
        check(urlList.Visibility == Visibility.Collapsed, "备用地址默认折叠");
        var urlContent = (FrameworkElement)urlList.ItemTemplate.LoadContent();
        var templateButtons = LogicalDescendants(urlContent).OfType<Button>().ToList();
        check(templateButtons.Count == 2
              && templateButtons[0].Content as string == "打开"
              && templateButtons[1].Content as string == "复制",
            "每条备用地址行含「打开」+「复制」按钮");
        check(LogicalDescendants(urlContent).OfType<TextBlock>().Any(t => t.Cursor == Cursors.Arrow),
            "备用地址链接样式是箭头光标");
        Click(backupToggle);
        Flush();
        check(urlList.Visibility == Visibility.Visible && (backupToggle.Content as string ?? "").Contains("▴"),
            "点备用地址一行展开列表");
        Click(backupToggle);
        Flush();
        check(urlList.Visibility == Visibility.Collapsed && (backupToggle.Content as string ?? "").Contains("▾"),
            "再点收起备用地址");
        var qrHint = (TextBlock)Field(_window, "QrHint");
        var qrImage = (Image)Field(_window, "QrImage");
        check(qrImage.Source != null, "二维码已经画出来");
        check(qrHint.Text.Contains("手机扫码打开共享页面", StringComparison.Ordinal),
            "二维码旁提示「手机扫码打开共享页面」：" + qrHint.Text);
        if (urlRows.Count > 1)
        {
            var mouse = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            {
                RoutedEvent = Mouse.MouseDownEvent,
            };
            Invoke(_window, "Qr_Click", qrBorder, mouse);
            Flush();
            List<object> afterQr = ((IEnumerable)urlList.ItemsSource!).Cast<object>().ToList();
            check((bool)afterQr[1].GetType().GetProperty("Selected")!.GetValue(afterQr[1])!,
                "点二维码换到下一条地址");
            check(qrHint.Text.Contains("2/" + afterQr.Count, StringComparison.Ordinal),
                "换过后提示改成「第 2/N 条」：" + qrHint.Text);
            var rowBorder = new Border { Tag = 0 };
            Invoke(_window, "UrlRow_Click", rowBorder, mouse);
            Flush();
            List<object> afterRow = ((IEnumerable)urlList.ItemsSource!).Cast<object>().ToList();
            check((bool)afterRow[0].GetType().GetProperty("Selected")!.GetValue(afterRow[0])!, "点地址行切回第一条");
        }

        // 地址点击打开：可注入 launcher；带令牌路径、仅 http/https、与复制 / 选二维码分工
        {
            Type shareWindowType = typeof(LTools.Views.ShareWindow);
            PropertyInfo launcherProp = shareWindowType.GetProperty("UrlLauncher",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;
            ShareOptions beforeToken = ServerOptions();
            ShareOptions noToken = new()
            {
                Port = beforeToken.Port,
                Running = beforeToken.Running,
                Inbound = beforeToken.Inbound,
                InboxDir = beforeToken.InboxDir,
                MaxUploadBytes = beforeToken.MaxUploadBytes,
                RequireToken = false,
                Token = beforeToken.Token,
                DeviceName = beforeToken.DeviceName,
            };
            Invoke(_window, "ApplyOptions", noToken);
            Flush();
            check((backupToggle.Content as string ?? "") == $"{urlRows.Count} 个备用地址 ▾",
                "无令牌时小字只写「N 个备用地址」：" + backupToggle.Content);
            ShareOptions withToken = new()
            {
                Port = beforeToken.Port,
                Running = beforeToken.Running,
                Inbound = beforeToken.Inbound,
                InboxDir = beforeToken.InboxDir,
                MaxUploadBytes = beforeToken.MaxUploadBytes,
                RequireToken = true,
                Token = "0123456789abcdef",
                DeviceName = beforeToken.DeviceName,
            };
            Invoke(_window, "ApplyOptions", withToken);
            Flush();
            List<object> tokenRows = ((IEnumerable)urlList.ItemsSource!).Cast<object>().ToList();
            string tokenFull = (string)tokenRows[0].GetType().GetProperty("Full")!.GetValue(tokenRows[0])!;
            check(tokenFull.Contains("/s/0123456789abcdef", StringComparison.Ordinal)
                  && mainLink.Text == tokenFull,
                "开启令牌后主地址带 /s/<令牌> 路径：" + tokenFull);
            check((backupToggle.Content as string ?? "").Contains("需要访问令牌 · ", StringComparison.Ordinal)
                  && (backupToggle.Content as string ?? "").Contains("个备用地址", StringComparison.Ordinal),
                "启用令牌时备用地址小字写「需要访问令牌 · N 个备用地址」：" + backupToggle.Content);

            var opened = new List<string>();
            launcherProp.SetValue(null, (Action<string>)(u => opened.Add(u)));
            try
            {
                var mouse = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                {
                    RoutedEvent = Mouse.MouseDownEvent,
                };
                check((mainLink.ToolTip as string ?? "").Contains(tokenFull, StringComparison.Ordinal)
                      && (mainOpen.CommandParameter as string) == tokenFull
                      && (mainCopy.CommandParameter as string) == tokenFull,
                    "主地址带完整 ToolTip，打开 / 复制按钮带含令牌的完整 URL");
                Invoke(_window, "UrlRow_Click", mainRow, mouse);
                Flush();
                check(mouse.Handled && opened.Count == 0,
                    "点主地址行只选中主地址（当前二维码），不打开浏览器");

                if (tokenRows.Count > 1)
                {
                    var rowMouse = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                    {
                        RoutedEvent = Mouse.MouseDownEvent,
                    };
                    Invoke(_window, "UrlRow_Click", new Border { Tag = 1 }, rowMouse);
                    Flush();
                    List<object> selectedRows = ((IEnumerable)urlList.ItemsSource!).Cast<object>().ToList();
                    check((bool)selectedRows[1].GetType().GetProperty("Selected")!.GetValue(selectedRows[1])!
                          && mainLink.Text == (string)selectedRows[1].GetType().GetProperty("Full")!.GetValue(selectedRows[1])!
                          && opened.Count == 0,
                        "点备用地址行只把该地址选为二维码（主地址同步显示），不打开浏览器");
                    Invoke(_window, "Qr_Click", qrBorder, rowMouse);
                    Flush();
                    List<object> cycledRows = ((IEnumerable)urlList.ItemsSource!).Cast<object>().ToList();
                    check(cycledRows.Count > 2 && (bool)cycledRows[2].GetType().GetProperty("Selected")!.GetValue(cycledRows[2])!
                          && opened.Count == 0,
                        "点二维码只循环切换当前二维码地址，不打开浏览器");
                    Invoke(_window, "UrlRow_Click", new Border { Tag = 0 }, rowMouse);
                    Flush();
                    check(opened.Count == 0 && mainLink.Text == tokenFull,
                        "点回主地址行只切换二维码，不打开浏览器");
                }

                Click(mainOpen);
                check(opened.Count == 1 && opened[0] == tokenFull,
                    "点主地址「打开」按钮才调用 launcher 打开含令牌的完整 URL：" + (opened.FirstOrDefault() ?? ""));

                Click(backupToggle);
                Flush();
                urlList.UpdateLayout();
                Button? backupOpenBtn = Descendants(urlList).OfType<Button>()
                    .FirstOrDefault(b => b.Content as string == "打开" && b.CommandParameter as string == tokenFull);
                check(backupOpenBtn != null && backupOpenBtn.Focusable && backupOpenBtn.Cursor == Cursors.Arrow,
                    "展开备用地址后每行有可聚焦的「打开」按钮");
                TrySaveScreen("window-urls-expanded.png", check, "备用地址展开（打开 + 复制）截图");
                if (backupOpenBtn != null) Click(backupOpenBtn);
                else Invoke(_window, "OpenUrlRow_Click", new Button { CommandParameter = tokenFull }, new RoutedEventArgs());
                check(opened.Count == 2 && opened[1] == tokenFull,
                    "点备用地址「打开」按钮调用 launcher 打开该行含令牌的完整 URL");
                Click(backupToggle);
                Flush();

                string? oldClip = null;
                try { if (Clipboard.ContainsText()) oldClip = Clipboard.GetText(); } catch { /* 被占用 */ }
                try
                {
                    Click(mainCopy);
                    check(Clipboard.ContainsText() && Clipboard.GetText() == tokenFull && opened.Count == 2,
                        "点「复制」只复制完整地址，不触发打开");
                }
                finally
                {
                    try { if (oldClip != null) Clipboard.SetText(oldClip); else Clipboard.Clear(); } catch { /* 被占用 */ }
                }

                Invoke(_window, "OpenUrlRow_Click",
                    new Button { CommandParameter = "file:///C:/Windows/win.ini" }, new RoutedEventArgs());
                Flush();
                check(opened.Count == 2, "「打开」按钮拒绝 file:/// 等非 http/https 地址");
                MethodInfo tryOpen = shareWindowType.GetMethod("TryOpenShareUrl",
                    BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;
                object?[] badArgs = { "file:///C:/Windows/win.ini", (Action<string>)(u => opened.Add(u)), null };
                bool badOk = (bool)tryOpen.Invoke(null, badArgs)!;
                check(!badOk && opened.Count == 2 && ((string?)badArgs[2] ?? "").Contains("http", StringComparison.Ordinal),
                    "launcher 只允许 http / https 地址");
            }
            finally
            {
                launcherProp.SetValue(null, null);
                Invoke(_window, "ApplyOptions", beforeToken);
                Flush();
            }
        }

        Console.WriteLine("== 界面：二维码放大弹层 ==");
        {
            var qrZoomBtn = (Button)Field(_window, "QrZoomBtn");
            var zoomOverlay = (Grid)Field(_window, "QrZoomOverlay");
            var zoomBackdrop = (Border)Field(_window, "QrZoomBackdrop");
            var zoomCard = (Border)Field(_window, "QrZoomCard");
            var zoomImage = (Image)Field(_window, "QrZoomImage");
            var zoomTitle = (TextBlock)Field(_window, "QrZoomTitle");
            var zoomUrl = (TextBlock)Field(_window, "QrZoomUrl");
            var zoomIndex = (TextBlock)Field(_window, "QrZoomIndexText");
            var zoomSwitch = (Button)Field(_window, "QrZoomSwitchBtn");
            var zoomOpen = (Button)Field(_window, "QrZoomOpenBtn");
            var zoomCopy = (Button)Field(_window, "QrZoomCopyBtn");
            var zoomClose = (Button)Field(_window, "QrZoomCloseBtn");
            var sideScroll = (ScrollViewer)Field(_window, "SideScroll");
            double qrTop = qrBorder.TransformToAncestor(_window).Transform(new Point(0, 0)).Y;
            double qrBottom = qrBorder.TransformToAncestor(_window).Transform(new Point(0, qrBorder.ActualHeight)).Y;
            double zoomBtnTop = qrZoomBtn.TransformToAncestor(_window).Transform(new Point(0, 0)).Y;
            check((qrZoomBtn.Content as string) == "放大" && qrZoomBtn.Visibility == Visibility.Visible
                  && qrZoomBtn.Cursor == Cursors.Arrow && qrZoomBtn.Focusable
                  && zoomBtnTop >= qrBottom - 1 && zoomBtnTop - qrBottom <= 8
                  && AutomationProperties.GetName(qrZoomBtn) == "放大二维码",
                $"二维码正下方有可聚焦的箭头光标「放大」按钮（不遮挡二维码静区，间距 {zoomBtnTop - qrBottom:0.#}px）");
            check(zoomOverlay.Visibility == Visibility.Collapsed
                  && !IsInside(zoomOverlay, sideScroll)
                  && Panel.GetZIndex(zoomOverlay) >= 10,
                "放大弹层默认隐藏，位于窗口根层（不在右栏 ScrollViewer 内、不会被裁剪）");

            ShareOptions beforeZoom = ServerOptions();
            _window.Activate();
            Flush();
            ShareOptions zoomToken = new()
            {
                Port = beforeZoom.Port,
                Running = beforeZoom.Running,
                Inbound = beforeZoom.Inbound,
                InboxDir = beforeZoom.InboxDir,
                MaxUploadBytes = beforeZoom.MaxUploadBytes,
                RequireToken = true,
                Token = "0123456789abcdef",
                DeviceName = beforeZoom.DeviceName,
            };
            Invoke(_window, "ApplyOptions", zoomToken);
            Flush();
            List<object> zoomRows = ((IEnumerable)urlList.ItemsSource!).Cast<object>().ToList();
            string zoomFull = (string)zoomRows[0].GetType().GetProperty("Full")!.GetValue(zoomRows[0])!;
            try
            {
                Click(qrZoomBtn);
                Flush();
                check(zoomOverlay.Visibility == Visibility.Visible
                      && zoomCard.Visibility == Visibility.Visible
                      && zoomImage.Source != null
                      && zoomImage.ActualWidth >= 300 && zoomImage.ActualHeight >= 300
                      && RenderOptions.GetBitmapScalingMode(zoomImage) == BitmapScalingMode.NearestNeighbor,
                    $"点「放大」打开弹层，大二维码 {zoomImage.ActualWidth:0}×{zoomImage.ActualHeight:0} 且 NearestNeighbor 清晰显示");
                check(zoomTitle.Text.Contains("扫码打开共享页面", StringComparison.Ordinal)
                      && zoomUrl.Text == zoomFull && zoomUrl.Text.Contains("/s/0123456789abcdef", StringComparison.Ordinal)
                      && zoomIndex.Text == $"第 1/{zoomRows.Count} 条",
                    $"弹层显示标题、完整含令牌地址与「第 i/N 条」：{zoomIndex.Text} {zoomUrl.Text}");
                check(zoomClose.IsKeyboardFocused && zoomClose.IsFocused
                      && (AutomationProperties.GetName(zoomOverlay) ?? "").Contains("二维码", StringComparison.Ordinal)
                      && (AutomationProperties.GetName(zoomClose) ?? "").Contains("关闭", StringComparison.Ordinal),
                    "打开弹层后焦点进入关闭按钮，AutomationProperties 可读");
                TrySaveScreen("window-qr-zoom.png", check, "二维码放大弹层截图");
                check(zoomSwitch.Content as string == "换一条地址"
                      && zoomOpen.Content as string == "打开"
                      && zoomCopy.Content as string == "复制"
                      && zoomClose.Content as string == "关闭",
                    "弹层按钮为换一条地址 / 打开 / 复制 / 关闭");

                if (zoomRows.Count > 1)
                {
                    Click(zoomSwitch);
                    Flush();
                    List<object> rotated = ((IEnumerable)urlList.ItemsSource!).Cast<object>().ToList();
                    string secondFull = (string)rotated[1].GetType().GetProperty("Full")!.GetValue(rotated[1])!;
                    check(zoomOverlay.Visibility == Visibility.Visible
                          && zoomIndex.Text == $"第 2/{rotated.Count} 条"
                          && zoomUrl.Text == secondFull
                          && mainLink.Text == secondFull
                          && zoomImage.Source != null,
                        "点「换一条地址」循环更新大二维码 / 地址 / 第 i 条，并同步主窗口当前二维码");
                }

                string currentZoomUrl = zoomUrl.Text;
                var zoomOpened = new List<string>();
                PropertyInfo zoomLauncher = typeof(LTools.Views.ShareWindow).GetProperty("UrlLauncher",
                    BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;
                zoomLauncher.SetValue(null, (Action<string>)(u => zoomOpened.Add(u)));
                string? oldClip = null;
                try { if (Clipboard.ContainsText()) oldClip = Clipboard.GetText(); } catch { /* 被占用 */ }
                try
                {
                    Click(zoomOpen);
                    check(zoomOpened.Count == 1 && zoomOpened[0] == currentZoomUrl,
                        "弹层「打开」经注入 launcher 打开含令牌的完整地址：" + (zoomOpened.FirstOrDefault() ?? ""));
                    Click(zoomCopy);
                    check(Clipboard.ContainsText() && Clipboard.GetText() == currentZoomUrl && zoomOpened.Count == 1,
                        "弹层「复制」复制完整地址且不触发打开");
                }
                finally
                {
                    zoomLauncher.SetValue(null, null);
                    try { if (oldClip != null) Clipboard.SetText(oldClip); else Clipboard.Clear(); } catch { /* 被占用 */ }
                }

                var esc = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(_window)!,
                    Environment.TickCount, Key.Escape)
                {
                    RoutedEvent = Keyboard.PreviewKeyDownEvent,
                };
                Invoke(_window, "Window_PreviewKeyDown", _window, esc);
                Flush();
                check(esc.Handled && zoomOverlay.Visibility == Visibility.Collapsed
                      && qrZoomBtn.IsKeyboardFocused,
                    "Esc 关闭放大弹层并把焦点还给「放大」按钮");

                Click(qrZoomBtn);
                Flush();
                check(zoomOverlay.Visibility == Visibility.Visible && zoomClose.IsKeyboardFocused,
                    "再次点「放大」重新打开弹层");
                Click(zoomClose);
                Flush();
                check(zoomOverlay.Visibility == Visibility.Collapsed && qrZoomBtn.IsKeyboardFocused,
                    "点「关闭」关闭弹层并把焦点还给「放大」按钮");

                Click(qrZoomBtn);
                Flush();
                var backdropMouse = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                {
                    RoutedEvent = Mouse.MouseDownEvent,
                };
                Invoke(_window, "QrZoomBackdrop_Click", zoomBackdrop, backdropMouse);
                Flush();
                check(backdropMouse.Handled && zoomOverlay.Visibility == Visibility.Collapsed
                      && qrZoomBtn.IsKeyboardFocused,
                    "点遮罩空白关闭弹层并把焦点还给「放大」按钮");
            }
            finally
            {
                typeof(LTools.Views.ShareWindow).GetField("_qrIndex",
                    BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(_window, 0);
                Invoke(_window, "ApplyOptions", beforeZoom);
                Flush();
            }
        }

        Console.WriteLine("== 界面：输入框 ==");
        check(box.AcceptsReturn && box.TextWrapping == TextWrapping.Wrap, "输入框是多行、自动换行");
        check(host.ActualHeight >= 40, $"输入框有正常高度（{host.ActualHeight:0}）");
        check(IsInside(clip, host) && IsInside(plus, host), "剪贴板与加号两个按钮在输入框里面");
        check(!send.IsEnabled, "空输入时「发送」置灰");
        box.Text = "第一句";
        Flush();
        check(send.IsEnabled, "有文字后「发送」可用");
        check(IconFont(clip) == "Segoe Fluent Icons, Segoe MDL2 Assets", "图标用项目统一字形字体（Fluent 优先）");
        check(IconFont(plus) == "Segoe Fluent Icons, Segoe MDL2 Assets", "加号按钮用统一字形字体");
        var menu = box.ContextMenu?.Items.OfType<MenuItem>().ToList() ?? new List<MenuItem>();
        check(menu.Select(m => (string)m.Header).SequenceEqual(new[] { "剪切", "复制", "粘贴", "全选" }),
            "输入框右键菜单是剪切 / 复制 / 粘贴 / 全选");

        Console.WriteLine("== 界面：发送 / 视角行 ==");
        int before = Items().Count;
        send.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Flush();
        List<object> items = Items();
        check(items.Count == before + 1, "点「发送」把输入框的文字收进共享区");
        check(Str(items[^1], "Name").StartsWith("文字 ", StringComparison.Ordinal), "文字条目叫「文字 <时间>.txt」");
        check(File.ReadAllText(Str(items[^1], "Path")) == "第一句", "发送的文字原样落盘");
        check(box.Text.Length == 0, "发送后输入框清空");
        check(RowCount(outList) == items.Count, "列表跟着刷新");

        int beforeIn = RowCount(inList);
        check(beforeIn > 0, "接收列表里有对方发来的内容");
        check(Rows(inList).All(r => Prop(r, "Meta").Contains("来自 ", StringComparison.Ordinal)),
            "接收的每行都写「来自 <昵称>」：" + string.Join(" / ", Rows(inList).Select(r => Prop(r, "Meta"))));

        // 文字行：复制正文
        object textIn = Rows(inList).First(r => IsTextRow(r));
        var copyButton = new Button { CommandParameter = textIn.GetType().GetProperty("Key")!.GetValue(textIn) };
        Invoke(_window, "RowAction1_Click", copyButton, new RoutedEventArgs());
        Flush();
        check(Clipboard.ContainsText(), "接收文字行「复制」把正文放进剪贴板");

        // 接收的文字能打开只读文本窗口
        string inboxName = (string)textIn.GetType().GetProperty("Key")!.GetValue(textIn)!;
        Invoke(_window, "ViewKey", inboxName);
        Flush();
        Window? viewer = Application.Current.Windows.OfType<Window>()
            .FirstOrDefault(w => w.GetType().Name == "TextViewWindow");
        check(viewer != null, "双击接收的文字能打开只读文本编辑器");
        viewer?.Close();
        Flush();

        // 回车发送
        box.Text = "回车发送";
        var enter = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(_window)!,
            Environment.TickCount, Key.Enter)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent,
        };
        box.RaiseEvent(enter);
        Flush();
        check(enter.Handled && Items().Count == before + 2, "回车也能发送");

        // 拖放与粘贴
        Console.WriteLine("== 界面：拖放 / 粘贴 ==");
        var textDrop = new DataObject();
        textDrop.SetData(DataFormats.UnicodeText, "拖进来的文字");
        DragEventArgs textArgs = Drop(textDrop);
        Invoke(_window, "Window_PreviewDragOver", _window, textArgs);
        check(textArgs.Effects == DragDropEffects.Copy, "拖文字进来时显示「可以放」");
        Invoke(_window, "Window_PreviewDrop", _window, textArgs);
        Flush();
        check(box.Text == "拖进来的文字", "拖进来的文字落在输入框里（改完再回车）");

        string dropped = Path.Combine(tempRoot, "拖进来的文件.txt");
        File.WriteAllText(dropped, "drop-me");
        var fileDrop = new DataObject();
        fileDrop.SetData(DataFormats.FileDrop, new[] { dropped });
        DragEventArgs fileArgs = Drop(fileDrop);
        Invoke(_window, "Window_PreviewDragOver", _window, fileArgs);
        Invoke(_window, "Window_PreviewDrop", _window, fileArgs);
        Flush();
        object? added = Items().FirstOrDefault(i => Str(i, "Name") == "拖进来的文件.txt");
        check(added != null && !Bool(added, "Copied") && Bool(added, "Exists"), "拖进来的文件原地记进共享区");

        int beforeRepeat = Items().Count;
        DragEventArgs repeatArgs = Drop(fileDrop);
        Invoke(_window, "Window_PreviewDragOver", _window, repeatArgs);
        Invoke(_window, "Window_PreviewDrop", _window, repeatArgs);
        Flush();
        check(Items().Count == beforeRepeat, "同一个文件再拖一次不会多出一条（跳过并提示）");

        string? oldText = null;
        try { if (Clipboard.ContainsText()) oldText = Clipboard.GetText(); } catch { /* 被占用 */ }
        try
        {
            Clipboard.SetText("剪贴板里的文字");
            int count = Items().Count;
            clip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Flush();
            List<object> pasted = Items();
            check(pasted.Count == count + 1 && File.ReadAllText(Str(pasted[^1], "Path")) == "剪贴板里的文字",
                "剪贴板按钮把文字收进共享区");
        }
        finally
        {
            try { if (oldText != null) Clipboard.SetText(oldText); else Clipboard.Clear(); } catch { /* 被占用 */ }
        }

        Console.WriteLine("== 界面：打开文件位置按钮 ==");
        {
            var outTemplate = (DataTemplate)_window.FindResource("ShareRowTemplate");
            var textTemplate = (DataTemplate)_window.FindResource("ShareTextRowTemplate");
            var outTemplateContent = (FrameworkElement)outTemplate.LoadContent();
            var textTemplateContent = (FrameworkElement)textTemplate.LoadContent();
            var templateReveal = new[]
            {
                LogicalDescendants(outTemplateContent).OfType<Button>().FirstOrDefault(b => b.Content as string == "打开文件位置"),
                LogicalDescendants(textTemplateContent).OfType<Button>().FirstOrDefault(b => b.Content as string == "打开文件位置"),
            };
            check(templateReveal.All(b => b != null && b.Style == _window.FindResource("ShareActionBtn") && b.Cursor == Cursors.Arrow),
                "文件 / 文本行模板都有弱化样式且箭头光标的「打开文件位置」按钮");

            outTab.IsChecked = true;
            Flush();
            List<object> sendRows = Rows(outList);
            object outFileRow = sendRows.First(r => !IsTextRow(r) && File.Exists(Prop(r, "Path")));
            object outTextRow = sendRows.First(r => IsTextRow(r) && File.Exists(Prop(r, "Path")));
            int outRevealCount = Descendants(outList).OfType<Button>().Count(b => b.Content as string == "打开文件位置");
            check(outRevealCount == sendRows.Count
                  && Descendants(outList).OfType<Button>().Where(b => b.Content as string == "打开文件位置")
                      .All(b => b.Style == _window.FindResource("ShareActionBtn") && b.Cursor == Cursors.Arrow),
                $"发送列表每一行（文件 / 文本共 {sendRows.Count} 行）都有可见「打开文件位置」按钮");

            inTab.IsChecked = true;
            Flush();
            List<object> inboxRows = Rows(inList);
            object inFileRow = inboxRows.First(r => !IsTextRow(r) && File.Exists(Prop(r, "Path")));
            object inTextRow = inboxRows.First(r => IsTextRow(r) && File.Exists(Prop(r, "Path")));
            int inRevealCount = Descendants(inList).OfType<Button>().Count(b => b.Content as string == "打开文件位置");
            check(inRevealCount == inboxRows.Count,
                $"接收列表每一行（文件 / 文本共 {inboxRows.Count} 行）都有可见「打开文件位置」按钮");
            check(Prop(inFileRow, "Path") == Path.Combine(StoreInboxDir(), Prop(inFileRow, "Name"))
                  && Prop(inTextRow, "Path") == Path.Combine(StoreInboxDir(), Prop(inTextRow, "Name")),
                "接收行绑定路径 = InboxDir\\文件名");

            Type revealWindowType = typeof(LTools.Views.ShareWindow);
            PropertyInfo revealProp = revealWindowType.GetProperty("RevealLauncher",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;
            var revealed = new List<string>();
            revealProp.SetValue(null, (Action<string>)(args => revealed.Add(args)));
            try
            {
                void RevealRow(object row)
                {
                    var btn = new Button { CommandParameter = Prop(row, "Path") };
                    Invoke(_window, "RevealRowLocation_Click", btn, new RoutedEventArgs());
                }

                RevealRow(outFileRow);
                RevealRow(outTextRow);
                RevealRow(inFileRow);
                RevealRow(inTextRow);
                Flush();
                string[] expectedReveal =
                {
                    $"/select,\"{Prop(outFileRow, "Path")}\"",
                    $"/select,\"{Prop(outTextRow, "Path")}\"",
                    $"/select,\"{Prop(inFileRow, "Path")}\"",
                    $"/select,\"{Prop(inTextRow, "Path")}\"",
                };
                check(revealed.Count == 4 && revealed.SequenceEqual(expectedReveal),
                    "发送文件 / 发送文本 / 接收文件 / 接收文本传 /select,\"完整路径\" 给注入 launcher");

                string missingPath = Path.Combine(tempRoot, "不存在-打开位置.txt");
                Invoke(_window, "RevealRowLocation_Click",
                    new Button { CommandParameter = missingPath }, new RoutedEventArgs());
                Flush();
                check(revealed.Count == 4,
                    "文件不存在时不调用 launcher（不误开所在目录）");
                bool missingToast = Application.Current.Windows.OfType<Window>()
                    .Where(w => w.GetType().Name == "ToastWindow")
                    .Any(w => LogicalDescendants(w).OfType<TextBlock>()
                        .Any(t => (t.Text ?? "").Contains("文件不存在", StringComparison.Ordinal)
                                  && (t.Text ?? "").Contains("打开文件位置", StringComparison.Ordinal)));
                check(missingToast, "缺失文件给明确 Toast 提示「文件不存在，无法打开文件位置」");

                MethodInfo tryReveal = revealWindowType.GetMethod("TryRevealInExplorer",
                    BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;
                object?[] missingArgs = { missingPath, (Action<string>)(a => revealed.Add(a)), null };
                object?[] emptyArgs = { "   ", (Action<string>)(a => revealed.Add(a)), null };
                object?[] failArgs = { Prop(outFileRow, "Path"),
                    (Action<string>)(_ => throw new InvalidOperationException("explorer failed")), null };
                bool missingOk = (bool)tryReveal.Invoke(null, missingArgs)!;
                bool emptyOk = (bool)tryReveal.Invoke(null, emptyArgs)!;
                bool failOk = (bool)tryReveal.Invoke(null, failArgs)!;
                check(!missingOk && ((string?)missingArgs[2] ?? "").Contains("不存在", StringComparison.Ordinal)
                      && !emptyOk && ((string?)emptyArgs[2] ?? "").Contains("为空", StringComparison.Ordinal)
                      && !failOk && ((string?)failArgs[2] ?? "").Contains("explorer failed", StringComparison.Ordinal)
                      && revealed.Count == 4,
                    "TryRevealInExplorer 对空路径 / 文件缺失 / 启动异常给明确原因且不调用 launcher");

                // 已失效发送行仍保留按钮，点击提示文件不存在、不打开错误目录。
                string stalePath = Path.Combine(tempRoot, "失效-打开位置.txt");
                File.WriteAllText(stalePath, "stale");
                MethodInfo addStalePath = StoreType.GetMethod("AddPath")!;
                object staleItem = addStalePath.Invoke(Store, new object[] { stalePath, false })!;
                string staleId = (string)staleItem.GetType().GetProperty("Id")!.GetValue(staleItem)!;
                string staleName = (string)staleItem.GetType().GetProperty("Name")!.GetValue(staleItem)!;
                File.Delete(stalePath);
                Invoke(_window, "Refresh");
                outTab.IsChecked = true;
                Flush();
                object staleRow = Rows(outList).First(r => Prop(r, "Name") == staleName);
                check(Prop(staleRow, "Stale") == "True" && File.Exists(stalePath) == false
                      && Descendants(outList).OfType<Button>().Any(b =>
                          b.Content as string == "打开文件位置" && (b.CommandParameter as string) == stalePath),
                    "已失效发送行仍显示「打开文件位置」按钮");
                RevealRow(staleRow);
                Flush();
                check(revealed.Count == 4, "已失效发送行点「打开文件位置」不调用 launcher");
                StoreType.GetMethod("Remove")!.Invoke(Store, new object[] { staleId });
                Invoke(_window, "Refresh");
                Flush();
                inTab.IsChecked = true;
                Flush();
            }
            finally
            {
                revealProp.SetValue(null, null);
            }
        }

        Console.WriteLine("== 界面：接收目录 / 空状态入口 ==");
        check(((TextBlock)Field(_window, "InboxPathText")).Text == "share/inbox", "接收目录默认显示 share/inbox");
        check(((TextBlock)Field(_window, "InboxPathText")).TextTrimming == TextTrimming.CharacterEllipsis
              && ((TextBlock)Field(_window, "InboxPathText")).ToolTip is string inboxTip
              && inboxTip.EndsWith("inbox", StringComparison.OrdinalIgnoreCase),
            "接收目录显示单行截断并带完整路径 ToolTip");
        check(((TextBlock)Field(_window, "InboxKindText")).Text == "本机 · 默认", "默认目录右上写「本机 · 默认」");
        check(((TextBlock)Field(_window, "InboxDirHint")).Text.Contains("仅通过共享接收的文件", StringComparison.Ordinal),
            "目录说明写明仅暴露通过共享接收的文件");
        var openInboxBtn = Field(_window, "OpenInboxBtn") as Button;
        check(openInboxBtn != null && (openInboxBtn.Content as string) == "打开接收目录",
            "右栏「接收目录」卡片按钮写全「打开接收目录」");
        check(openInboxBtn!.IsVisible
              && ReferenceEquals(openInboxBtn.Style, _window.FindResource("ShareSoftPrimaryBtn")),
            "右栏「打开接收目录」是卡片里可见的主按钮（浅主色样式）");
        check((string)((Button)Field(_window, "ChooseInboxDirBtn")).Content == "更改…"
              && (string)((Button)Field(_window, "ResetInboxDirBtn")).Content == "默认",
            "「更改… / 默认」保留为卡片次要按钮");
        check(((Button)Field(_window, "ResetInboxDirBtn")).Visibility == Visibility.Collapsed,
            "默认目录时不显示「默认」按钮");
        check(Field(_window, "OpenInboxEmptyBtn") is Button && Field(_window, "OpenInboxSettingsBtn") is Button,
            "接收空状态 / 设置页也都有「打开接收目录」入口");

        Console.WriteLine("== 界面：批量管理 ==");
        MethodInfo addPath = StoreType.GetMethod("AddPath")!;
        string bulkA = Path.Combine(tempRoot, "批量-A.txt");
        string bulkB = Path.Combine(tempRoot, "批量-B.txt");
        File.WriteAllText(bulkA, "a");
        File.WriteAllText(bulkB, "b");
        addPath.Invoke(Store, new object[] { bulkA, false });
        addPath.Invoke(Store, new object[] { bulkB, false });

        // 接收的文件必须通过共享清单登记（不再扫目录）
        MethodInfo addInboxText = StoreType.GetMethod("AddInboxText")!;
        addInboxText.Invoke(Store, new object[] { "批量接收", "批量接收.txt", "bulk-client", "批量手机" });
        Invoke(_window, "Refresh");
        Flush();
        check(Rows(inList).Any(r => Prop(r, "Name") == "批量接收.txt" && Prop(r, "Meta").Contains("来自 批量手机", StringComparison.Ordinal)),
            "新增接收文件带来源昵称出现在列表");

        int beforeOut = RowCount(outList);
        outTab.IsChecked = true;
        Flush();
        Click((Button)Field(_window, "OutBatchBtn"));
        Flush();
        check((string)((Button)Field(_window, "OutBatchBtn")).Content! == "完成", "「批量管理」进去后变「完成」");
        check(Rows(outList).All(r => Vis(r, "PickVisibility") == Visibility.Visible), "每行露出勾选框");
        {
            PropertyInfo revealProp = typeof(LTools.Views.ShareWindow).GetProperty("RevealLauncher",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;
            var batchRevealed = new List<string>();
            revealProp.SetValue(null, (Action<string>)(args => batchRevealed.Add(args)));
            try
            {
                object unselected = Rows(outList).First(r => !IsSelected(r) && File.Exists(Prop(r, "Path")));
                Invoke(_window, "RevealRowLocation_Click",
                    new Button { CommandParameter = Prop(unselected, "Path") }, new RoutedEventArgs());
                Flush();
                check(batchRevealed.Count == 1 && batchRevealed[0] == $"/select,\"{Prop(unselected, "Path")}\""
                      && !IsSelected(unselected),
                    "批量勾选模式下点「打开文件位置」只打开位置、不改变勾选状态");
            }
            finally
            {
                revealProp.SetValue(null, null);
            }
        }
        check(((Button)Field(_window, "OutAllBtn")).Visibility == Visibility.Visible
              && ((Button)Field(_window, "OutDeleteBtn")).Visibility == Visibility.Visible,
            "露出「全选」与「删除选中」");
        Click((Button)Field(_window, "OutAllBtn"));
        Flush();
        check(Rows(outList).All(IsSelected), "全选把每一行都勾上");
        check(((string)((Button)Field(_window, "OutDeleteBtn")).Content!)
                .Contains("(" + RowCount(outList) + ")", StringComparison.Ordinal), "「删除选中」带上数量");

        Click((Button)Field(_window, "OutAllBtn"));
        Flush();
        check(Rows(outList).All(r => !IsSelected(r)), "再点一次 = 取消全选");

        object rowA = Rows(outList).First(r => Prop(r, "Name") == "批量-A.txt");
        Invoke(_window, "ToggleRowPick", rowA);
        Flush();
        check(IsSelected(rowA), "点整行就勾上");
        Invoke(_window, "ReloadLists");
        Flush();
        check(Rows(outList).All(r => IsSelected(r) == (Prop(r, "Name") == "批量-A.txt")),
            "列表重建后勾选还在（1 秒轮询没冲掉）");

        AutoConfirm();
        Click((Button)Field(_window, "OutDeleteBtn"));
        Flush();
        check(RowCount(outList) == beforeOut - 1, "批量删掉勾上的那一项");
        check(Rows(outList).All(r => Prop(r, "Name") != "批量-A.txt") && Rows(outList).Any(r => Prop(r, "Name") == "批量-B.txt"),
            "被删的那条不在了，没勾的还在");
        check((string)((Button)Field(_window, "OutBatchBtn")).Content! == "批量管理", "删完自动退出批量管理");

        inTab.IsChecked = true;
        Flush();
        int beforeInCount = RowCount(inList);
        Click((Button)Field(_window, "InBatchBtn"));
        Flush();
        check((string)((Button)Field(_window, "InBatchBtn")).Content! == "完成", "接收的也能进批量管理");
        object rowIn = Rows(inList).First();
        string rowInName = Prop(rowIn, "Name");
        string rowInPath = Path.Combine(StoreInboxDir(), rowInName);
        check(File.Exists(rowInPath), "批量删除前选中的接收文件落盘：" + rowInName);
        Invoke(_window, "ToggleRowPick", rowIn);
        Flush();
        TrySaveScreen("window-batch.png", check, "接收页签批量管理态截图");
        AutoConfirm();
        Click((Button)Field(_window, "InDeleteBtn"));
        Flush();
        check(RowCount(inList) == beforeInCount - 1, "接收的批量删除");
        check(!File.Exists(rowInPath), "接收的文件真的从磁盘删掉");

        Console.WriteLine("== 界面：设置页 ==");
        mainTabs.SelectedIndex = 1;
        Flush();
        check(Field(_window, "SettingsStatusText") is TextBlock, "设置页有共享服务状态说明");
        check(((TextBlock)Field(_window, "UploadLimitSummary")).Text.Contains("单文件上限", StringComparison.Ordinal),
            "上限摘要显示当前值");
        check(((TextBlock)Field(_window, "DiskFreeText")).Text.Contains("剩余空间", StringComparison.Ordinal),
            "显示磁盘剩余空间：" + ((TextBlock)Field(_window, "DiskFreeText")).Text);
        check(new[] { "Preset200Btn", "Preset1GBtn", "Preset4GBtn", "Preset16GBtn", "Preset64GBtn", "PresetUnlimitedBtn" }
                .All(n => Field(_window, n) is Button), "六档预设按钮都在：200 MB / 1 / 4 / 16 / 64 GB / 不限");
        check(((TextBlock)Field(_window, "SettingsInboundText")).Text.Contains("当前：", StringComparison.Ordinal),
            "设置页「接收方式与令牌」卡片显示当前接收方式");
        check(Field(_window, "TokenCheck") is CheckBox && Field(_window, "ResetTokenBtn") is Button,
            "设置页有令牌开关与重置按钮");
        check(((TextBlock)Field(_window, "InboxSettingsPathText")).Text == StoreInboxDir(),
            "设置页显示实际接收目录");
        check(Field(_window, "OpenShareDirBtn") is Button && Field(_window, "OpenInboxSettingsBtn") is Button
              && Field(_window, "ChooseInboxDirSettingsBtn") is Button && Field(_window, "ResetInboxDirSettingsBtn") is Button,
            "设置页有打开共享目录 / 打开接收目录 / 更改 / 默认");
        check(Field(_window, "LocalNameBox") is TextBox && Field(_window, "SaveLocalNameBtn") is Button,
            "设置页可编辑本机临时昵称");

        // 单文件上限：预设不限 -> "4mb" 保存为 4 MiB -> 轮询不覆盖未应用编辑 -> 非法保留错误 -> Esc -> 1KB -> 2TB
        var uploadSummary = (TextBlock)Field(_window, "UploadLimitSummary");
        var uploadError = (TextBlock)Field(_window, "UploadErrorText");
        var applyUpload = (Button)Field(_window, "ApplyUploadBtn");
        Click((Button)Field(_window, "PresetUnlimitedBtn"));
        Flush();
        check(ServerOptions().MaxUploadBytes == 0, "点「不限」预设立即保存为 0");
        check(uploadSummary.Text.Contains("不限", StringComparison.Ordinal), "摘要改成不限");
        check(uploadBox.Text == "0" && SelectedUnit(unitCombo) == "MB", "0 = 不限回填为 0 + 默认 MB");

        uploadBox.Text = "4mb";
        Flush();
        Click(applyUpload);
        Flush();
        check(ServerOptions().MaxUploadBytes == 4L * 1024 * 1024, "自由写法 4mb 点「应用」保存为 4 MiB");
        check(uploadBox.Text == "4" && SelectedUnit(unitCombo) == "MB",
            "保存后回填实际生效值 4 MB：" + uploadBox.Text + " " + SelectedUnit(unitCombo));
        check(uploadSummary.Text.Contains("4 MB", StringComparison.Ordinal), "摘要显示实际生效值 4 MB");
        check(uploadError.Visibility != Visibility.Visible, "合法值清掉行内错误");

        // 有未应用编辑（含切到单位下拉）时，1 秒轮询不得覆盖数字或单位。
        uploadBox.Text = "1.5GB";
        unitCombo.SelectedIndex = 3;
        Flush();
        Pump(TimeSpan.FromMilliseconds(1300));
        check(uploadBox.Text == "1.5GB" && unitCombo.SelectedIndex == 3,
            "等待 1.3 秒轮询后未应用的输入与单位未被重置：" + uploadBox.Text + " / " + SelectedUnit(unitCombo));
        check(ServerOptions().MaxUploadBytes == 4L * 1024 * 1024, "未应用的编辑不会落盘");

        uploadBox.Text = "4XB";
        unitCombo.SelectedIndex = 2;
        Flush();
        Click(applyUpload);
        Flush();
        check(ServerOptions().MaxUploadBytes == 4L * 1024 * 1024, "非法上限不落盘（保留 4 MiB）");
        check(uploadError.Visibility == Visibility.Visible && uploadError.Text.Contains("单位", StringComparison.Ordinal)
              && uploadBox.Text == "4XB",
            "非法上限保留输入并给持久行内错误：" + uploadError.Text);
        Invoke(_window, "Refresh");
        Flush();
        check(uploadError.Visibility == Visibility.Visible && uploadBox.Text == "4XB",
            "轮询刷新后错误提示与输入仍在（让用户修正）");

        var escKey = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(_window)!,
            Environment.TickCount, Key.Escape)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent,
        };
        Invoke(_window, "UploadBox_PreviewKeyDown", uploadBox, escKey);
        Flush();
        check(escKey.Handled && uploadError.Visibility != Visibility.Visible
              && uploadBox.Text == "4" && SelectedUnit(unitCombo) == "MB",
            "Esc 清掉错误并恢复已生效的 4 MB");

        uploadBox.Text = "1KB";
        Flush();
        var uploadEnter = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(_window)!,
            Environment.TickCount, Key.Enter)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent,
        };
        Invoke(_window, "UploadBox_PreviewKeyDown", uploadBox, uploadEnter);
        Flush();
        check(uploadEnter.Handled && ServerOptions().MaxUploadBytes == 1024L, "Enter 与「应用」一致：1 KB 小值可保存");
        check(uploadBox.Text == "1" && SelectedUnit(unitCombo) == "KB"
              && uploadSummary.Text.Contains("1 KB", StringComparison.Ordinal)
              && uploadError.Visibility != Visibility.Visible,
            "1 KB 保存后回填 1 KB 且无错误");

        // 无未应用编辑时服务端被其它入口改变 -> 输入同步；有编辑则不覆盖。
        ShareOptions stateNow = ServerOptions();
        ShareOptions otherEntry = new()
        {
            Port = stateNow.Port, Running = stateNow.Running, Inbound = stateNow.Inbound,
            InboxDir = stateNow.InboxDir, MaxUploadBytes = 512L * 1024,
            RequireToken = stateNow.RequireToken, Token = stateNow.Token, DeviceName = stateNow.DeviceName,
        };
        Invoke(_window, "ApplyOptions", otherEntry);
        Flush();
        check(uploadBox.Text == "512" && SelectedUnit(unitCombo) == "KB"
              && uploadSummary.Text.Contains("512 KB", StringComparison.Ordinal),
            "服务端被其它入口改变且无未应用编辑时输入同步为 512 KB");

        uploadBox.Text = "2TB";
        Flush();
        ShareOptions otherEntry2 = new()
        {
            Port = stateNow.Port, Running = stateNow.Running, Inbound = stateNow.Inbound,
            InboxDir = stateNow.InboxDir, MaxUploadBytes = 200L * 1024 * 1024,
            RequireToken = stateNow.RequireToken, Token = stateNow.Token, DeviceName = stateNow.DeviceName,
        };
        Invoke(_window, "ApplyOptions", otherEntry2);
        Flush();
        check(uploadBox.Text == "2TB" && ServerOptions().MaxUploadBytes == 200L * 1024 * 1024,
            "有未应用编辑时服务端变化不覆盖输入");
        Click(applyUpload);
        Flush();
        check(ServerOptions().MaxUploadBytes == 2L * 1024 * 1024 * 1024 * 1024
              && uploadBox.Text == "2" && SelectedUnit(unitCombo) == "TB",
            "2TB 自由写法保存成功并回填实际生效值");

        uploadBox.Text = "64";
        unitCombo.SelectedIndex = 2;
        Flush();
        Click(applyUpload);
        Flush();
        check(ServerOptions().MaxUploadBytes == 64L * 1024 * 1024, "自定义 64 MB 立即保存");

        // 端口冲突：启动失败恢复原服务与原端口，并给出原因
        int originalPort = ServerOptions().Port;
        var blocker = new TcpListener(IPAddress.Any, 0);
        blocker.Start();
        int occupiedPort;
        try { occupiedPort = ((IPEndPoint)blocker.LocalEndpoint).Port; } finally { /* 下面失败路径后再停 */ }
        portBox.Text = occupiedPort.ToString();
        Invoke(_window, "CommitPort", true);
        Flush();
        bool stillRunning = (bool)ServerType.GetProperty("IsRunning")!.GetValue(null)!;
        check(ServerOptions().Port == originalPort, "新端口绑定失败后配置恢复到原端口");
        check(stillRunning, "新端口绑定失败后原服务恢复运行（没有被留在关闭状态）");
        check(((TextBlock)Field(_window, "SettingsHint")).Visibility == Visibility.Visible
              && ((TextBlock)Field(_window, "SettingsHint")).Text.Contains("失败", StringComparison.Ordinal),
            "端口失败有就地提示：" + ((TextBlock)Field(_window, "SettingsHint")).Text);
        blocker.Stop();

        // 端口改成可用端口成功，再改回原端口
        int freePort;
        var probe = new TcpListener(IPAddress.Any, 0);
        probe.Start();
        freePort = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        portBox.Text = freePort.ToString();
        Invoke(_window, "CommitPort", true);
        Flush();
        check(ServerOptions().Port == freePort && (bool)ServerType.GetProperty("IsRunning")!.GetValue(null)!,
            "改到可用端口成功并重启共享服务");
        portBox.Text = originalPort.ToString();
        Invoke(_window, "CommitPort", true);
        Flush();
        check(ServerOptions().Port == originalPort, "改回原端口");

        // 主机临时昵称
        var localBox = (TextBox)Field(_window, "LocalNameBox");
        localBox.Text = "测试主机";
        Invoke(_window, "SaveLocalName");
        Flush();
        check(ServerOptions().DeviceName == "测试主机", "主机临时昵称可改并保存");
        check(((TextBlock)Field(_window, "LocalNameText")).Text.Contains("测试主机", StringComparison.Ordinal),
            "顶部状态条跟着显示新昵称");
        localBox.Text = new string('名', 41);
        Invoke(_window, "SaveLocalName");
        Flush();
        check(ServerOptions().DeviceName == "测试主机", "昵称超 40 字符拒绝保存");
        check(((TextBlock)Field(_window, "LocalNameHint")).Text.Contains("最多", StringComparison.Ordinal),
            "昵称超长有就地提示");
        localBox.Text = "";
        Invoke(_window, "SaveLocalName");
        Flush();
        check(ServerOptions().DeviceName.Length == 0, "留空恢复默认机器名");

        // 自定义目录 + 打开接收目录（目录不存在能重建）
        string customInbox = Path.Combine(tempRoot, "ui-inbox");
        ShareOptions withCustom = CloneWith(ServerOptions(), inboxDir: customInbox);
        Invoke(_window, "ApplyOptions", withCustom);
        Flush();
        check(((TextBlock)Field(_window, "InboxPathText")).Text == customInbox, "自定义目录显示完整路径");
        check(((TextBlock)Field(_window, "InboxKindText")).Text == "本机 · 自定义", "自定义目录右上写「本机 · 自定义」");
        check(((Button)Field(_window, "ResetInboxDirBtn")).Visibility == Visibility.Visible,
            "自定义目录时露出「默认」按钮");
        check(((TextBlock)Field(_window, "InboxDirHint")).Text.StartsWith("自定义目录", StringComparison.Ordinal),
            "换过目录后提示改口");
        check(((TextBlock)Field(_window, "InboxSettingsPathText")).Text == customInbox, "设置页同步显示自定义目录");

        // 换目录后的「刚收到」提示：只对新目录里真正新增的条目提示，切目录本身不误报
        var noticeField = typeof(LTools.Views.ShareWindow).GetField("_lastInboxNotice",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        string customInPath = (string)addInboxText.Invoke(Store, new object[]
        {
            "自定义目录接收", "自定义接收.txt", "custom-client", "自定义手机",
        })!;
        string customInName = Path.GetFileName(customInPath);
        Invoke(_window, "Refresh");
        Flush();
        check(customInName == "自定义接收.txt"
              && (string)noticeField.GetValue(_window)! == $"已接收来自「自定义手机」的 {customInName}",
            "换目录后新增接收条目提示来源临时昵称：" + noticeField.GetValue(_window));
        noticeField.SetValue(_window, "");

        try { Directory.Delete(customInbox, recursive: true); } catch { /* 不存在 */ }
        object?[] ensureArgs = { null, null };
        bool ensured = InvokeWithOut(_window, "EnsureInboxDirectory", ensureArgs) is true;
        check(ensured && Directory.Exists(customInbox), "打开接收目录前会重建不存在的目录");
        check(ensureArgs[0] as string == customInbox, "重建的是实际 InboxDir");

        Invoke(_window, "ApplyOptions", CloneWith(ServerOptions(), inboxDir: ""));
        Flush();
        check(((TextBlock)Field(_window, "InboxPathText")).Text == "share/inbox", "回到默认目录");
        check(StoreInboxDir() == Path.Combine(tempRoot, "inbox"), "服务端也回到默认目录");
        check((string)noticeField.GetValue(_window)! == "",
            "切回接收目录不把默认 inbox 既有条目误报成刚收到");
        check(Rows(inList).Any(r => Prop(r, "Meta").Contains("来自 ", StringComparison.Ordinal)),
            "默认接收的列表条目不丢来源昵称");

        TrySaveScreen("window-settings.png", check, "设置页截图");

        Console.WriteLine("== 界面：传输卡片 ==");
        mainTabs.SelectedIndex = 0;
        inTab.IsChecked = true;
        Flush();
        Type transfersType = typeof(ShareOptions).Assembly.GetType("LTools.Core.Share.ShareTransfers", true)!;
        object board = transfersType.GetProperty("Default", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
        Type boardType = board.GetType();
        object rxHandle = boardType.GetMethod("StartReceive")!.Invoke(board, new object?[]
        {
            "ui-transfer-demo", "UI 演示文件.bin", "演示手机", 10L * 1024 * 1024, 2L * 1024 * 1024,
            "sess-ui-demo", "client-ui", null,
        })!;
        rxHandle.GetType().GetMethod("Report")!.Invoke(rxHandle, new object[] { 3L * 1024 * 1024 });
        Pump(TimeSpan.FromMilliseconds(320));
        rxHandle.GetType().GetMethod("Report")!.Invoke(rxHandle, new object[] { 4L * 1024 * 1024 });
        object txHandle = boardType.GetMethod("StartSend")!.Invoke(board, new object[]
        {
            "演示共享.pdf", "演示平板", 4L * 1024 * 1024,
        })!;
        txHandle.GetType().GetMethod("Report")!.Invoke(txHandle, new object[] { 1024L * 1024 });
        object saveHandle = boardType.GetMethod("TryStartSaveAs")!.Invoke(board, new object[]
        {
            "另存报告.pdf", Path.Combine(tempRoot, "另存报告.pdf"), 8L * 1024 * 1024,
        })!;
        saveHandle.GetType().GetMethod("Report")!.Invoke(saveHandle, new object[] { 2L * 1024 * 1024 });
        Flush();

        var transferList = (ItemsControl)Field(_window, "TransferList");
        var transferRows = ((IEnumerable)transferList.ItemsSource!).Cast<object>().ToList();
        check(transferRows.Count == 3, "传输卡片列出进行中的任务：" + transferRows.Count);
        check(((TextBlock)Field(_window, "TransferCountText")).Text == "3 个进行中",
            "传输卡片右上胶囊显示「3 个进行中」：" + ((TextBlock)Field(_window, "TransferCountText")).Text);
        object? rowRx = transferRows.FirstOrDefault(r => Prop(r, "Title").StartsWith("接收 · ", StringComparison.Ordinal));
        object? rowTx = transferRows.FirstOrDefault(r => Prop(r, "Title").StartsWith("发送 · ", StringComparison.Ordinal));
        object? rowSave = transferRows.FirstOrDefault(r => Prop(r, "Title").StartsWith("另存为 · ", StringComparison.Ordinal));
        check(rowRx != null && Prop(rowRx, "KindGlyph") == "收" && Prop(rowRx, "Name") == "UI 演示文件.bin"
              && Prop(rowRx, "Title").Contains("来自 演示手机", StringComparison.Ordinal)
              && Prop(rowRx, "StatusLine").Contains("正在接收", StringComparison.Ordinal)
              && Prop(rowRx, "StatusLine").Contains("MB/s", StringComparison.Ordinal)
              && Prop(rowRx, "EtaLine").StartsWith("还剩 ", StringComparison.Ordinal)
              && Prop(rowRx, "BytesLine") == "4 / 10 MB"
              && Prop(rowRx, "CancelText") == "取消",
            "接收任务紧凑行：图标 + 名称 / 正在接收 · 速度 / 还剩 N 秒 / 4 / 10 MB / 取消："
            + (rowRx == null ? "null" : Prop(rowRx, "StatusLine") + " | " + Prop(rowRx, "EtaLine") + " | " + Prop(rowRx, "BytesLine")));
        check(rowTx != null && Prop(rowTx, "KindGlyph") == "发"
              && Prop(rowTx, "Title").Contains("发送给 演示平板", StringComparison.Ordinal)
              && Prop(rowTx, "StatusLine").Contains("正在发送", StringComparison.Ordinal)
              && Prop(rowTx, "BytesLine") == "1 / 4 MB",
            "发送任务紧凑行显示去往连接端与进度");
        check(rowSave != null && Prop(rowSave, "KindGlyph") == "存"
              && Prop(rowSave, "Title").Contains("另存为 · 另存报告.pdf", StringComparison.Ordinal)
              && Prop(rowSave, "Title").Contains("本机", StringComparison.Ordinal)
              && Prop(rowSave, "StatusLine").Contains("正在另存为", StringComparison.Ordinal),
            "另存为任务图标 / 名称 / 本机");
        check(((TextBlock)Field(_window, "TransferEmptyText")).Visibility != Visibility.Visible,
            "有任务时隐藏空状态");
        transferList.UpdateLayout();
        var containers = Enumerable.Range(0, transferList.Items.Count)
            .Select(i => transferList.ItemContainerGenerator.ContainerFromIndex(i))
            .Where(c => c != null).Cast<DependencyObject>().ToList();
        check(containers.Count == 3
              && containers.All(c => Descendants(c).OfType<ProgressBar>().Any()),
            "传输卡片每行有细进度条控件");
        check(containers.All(c => Descendants(c).OfType<Button>().Any(b => (b.Content as string) == "取消")),
            "传输卡片每行有取消按钮");
        TrySaveScreen("window-transfer.png", check, "传输任务截图");

        // 取消接收任务：立即进入取消中，实际收尾后行移除
        string rxId = Prop(rowRx!, "Id");
        var cancelBtn = new Button { CommandParameter = rxId };
        Invoke(_window, "CancelTransfer_Click", cancelBtn, new RoutedEventArgs());
        Flush();
        object? cancellingRow = ((IEnumerable)transferList.ItemsSource!).Cast<object>()
            .FirstOrDefault(r => Prop(r, "Id") == rxId);
        check(cancellingRow != null && Prop(cancellingRow, "StatusLine") == "正在取消…"
              && Prop(cancellingRow, "CancelText") == "取消中…" && Prop(cancellingRow, "CancelEnabled") == "False",
            "点击取消后任务显示正在取消");
        rxHandle.GetType().GetMethod("Cancelled")!.Invoke(rxHandle, new object?[] { "已取消" });
        txHandle.GetType().GetMethod("Complete")!.Invoke(txHandle, new object?[] { "演示共享.pdf" });
        saveHandle.GetType().GetMethod("Cancelled")!.Invoke(saveHandle, new object?[] { "已取消" });
        Flush();
        check(transferList.Items.Count == 0
              && ((TextBlock)Field(_window, "TransferEmptyText")).Visibility == Visibility.Visible
              && ((TextBlock)Field(_window, "TransferEmptyText")).Text == "当前没有进行中的传输。"
              && ((TextBlock)Field(_window, "TransferCountText")).Text == "0 个进行中",
            "任务结束后回到空状态（不误报完成）");

        Console.WriteLine("== 界面：主机取消清理残留文件与重试按钮 ==");
        {
            string residualPart = Path.Combine(tempRoot, "ui-residual.part");
            File.WriteAllBytes(residualPart, new byte[4]);
            var cleanupState = new ResidualCleanupState(residualPart);
            MethodInfo startReceiveMethod = boardType.GetMethod("StartReceive")!;
            Type cleanupDelegateType = startReceiveMethod.GetParameters()[7].ParameterType;
            Type cleanupResultType = cleanupDelegateType.GetGenericArguments()[0];
            MethodInfo runCleanup = typeof(UiSmoke).GetMethod(nameof(RunResidualCleanup),
                BindingFlags.NonPublic | BindingFlags.Static)!;
            System.Linq.Expressions.Expression cleanupBody = System.Linq.Expressions.Expression.Convert(
                System.Linq.Expressions.Expression.Call(runCleanup,
                    System.Linq.Expressions.Expression.Constant(cleanupState)), cleanupResultType);
            Delegate cleanup = System.Linq.Expressions.Expression.Lambda(cleanupDelegateType, cleanupBody).Compile();
            object resHandle = startReceiveMethod.Invoke(board, new object?[]
            {
                "ui-residual", "残留文件.bin", "演示手机", 100L, 40L, "sess-ui-res", "client-ui", cleanup,
            })!;
            string resId = Prop(resHandle, "Id");
            var resCancelBtn = new Button { CommandParameter = resId };
            Invoke(_window, "CancelTransfer_Click", resCancelBtn, new RoutedEventArgs());
            Pump(TimeSpan.FromMilliseconds(350));
            var resRows = ((IEnumerable)transferList.ItemsSource!).Cast<object>().ToList();
            object? resRow = resRows.FirstOrDefault(r => Prop(r, "Id") == resId);
            check(resRow != null && Prop(resRow, "StatusLine").Contains("残留文件待删除", StringComparison.Ordinal)
                  && Prop(resRow, "CancelText") == "删除残留文件"
                  && Prop(resRow, "CancelEnabled") == "True"
                  && Prop(resRow, "ErrorLine") == "文件被占用",
                "主机取消删除失败保留残留行与「删除残留文件」按钮");
            check(((TextBlock)Field(_window, "TransferCountText")).Text == "0 个进行中"
                  && ((TextBlock)Field(_window, "TransferResidualText")).Visibility == Visibility.Visible
                  && ((TextBlock)Field(_window, "TransferResidualText")).Text.Contains("1", StringComparison.Ordinal),
                "残留记录不计入进行中，单独显示残留提示");
            check(File.Exists(residualPart), "删除失败时半截文件仍在等待用户重试");
            cleanupState.Locked = false;
            var retryBtn = new Button { CommandParameter = resId };
            Invoke(_window, "CancelTransfer_Click", retryBtn, new RoutedEventArgs());
            Pump(TimeSpan.FromMilliseconds(350));
            check(transferList.Items.Count == 0
                  && ((TextBlock)Field(_window, "TransferResidualText")).Visibility != Visibility.Visible
                  && ((TextBlock)Field(_window, "TransferCountText")).Text == "0 个进行中"
                  && !File.Exists(residualPart),
                "点击「删除残留文件」成功后记录移除、文件删除");
        }

        Console.WriteLine("== 界面：发送方中断保留行 / 续传恢复 / 清理失败重试 ==");
        {
            Type reasonType = typeof(ShareOptions).Assembly.GetType("LTools.Core.Share.ShareTransferCancelReason", true)!;
            MethodInfo cancelPeer = boardType.GetMethod("CancelReceiveByPeer")!;
            object peerReason = Enum.Parse(reasonType, "Peer");

            void MarkPeerStopped(string uploadId, string sessionId)
            {
                object?[] args = { uploadId, sessionId, "client-ui", peerReason, null };
                cancelPeer.Invoke(board, args);
                if (args[4] is Task settled) settled.Wait(1500);
            }

            // 发送方取消后保留进度行；重新 init 同一 uploadId 恢复 Active 可继续进度。
            string resumeId = "ui-interrupt-resume";
            string resumePart = Path.Combine(tempRoot, "ui-interrupt-resume.part");
            File.WriteAllBytes(resumePart, new byte[25]);
            var resumeState = new ResidualCleanupState(resumePart) { Locked = false };
            object resumeHandle = boardType.GetMethod("StartReceive")!.Invoke(board, new object?[]
            {
                resumeId, "中断续传.bin", "演示手机", 100L, 25L, "sess-ui-resume", "client-ui",
                BuildCleanup(boardType, resumeState),
            })!;
            string resumeTaskId = Prop(resumeHandle, "Id");
            MarkPeerStopped(resumeId, "sess-ui-resume");
            Flush();
            var resumeRows = ((IEnumerable)transferList.ItemsSource!).Cast<object>().ToList();
            object? resumeRow = resumeRows.FirstOrDefault(r => Prop(r, "Id") == resumeTaskId);
            check(resumeRow != null
                  && Prop(resumeRow, "StatusLine").Contains("发送方已取消", StringComparison.Ordinal)
                  && Prop(resumeRow, "StatusLine").Contains("等待续传", StringComparison.Ordinal)
                  && Prop(resumeRow, "CancelText") == "清理已传分片"
                  && Prop(resumeRow, "CancelEnabled") == "True"
                  && Prop(resumeRow, "BytesLine") == "25 / 100 B"
                  && Prop(resumeRow, "Percent") == "25"
                  && Prop(resumeRow, "EtaLine") == "",
                "发送方取消后主机保留行：显示最后进度 / 明确中断状态 / 「清理已传分片」按钮 / 不计入进行中："
                + (resumeRow == null ? "null" : Prop(resumeRow, "StatusLine") + " | " + Prop(resumeRow, "BytesLine")));
            check(((TextBlock)Field(_window, "TransferCountText")).Text == "0 个进行中"
                  && ((TextBlock)Field(_window, "TransferResidualText")).Visibility == Visibility.Visible
                  && ((TextBlock)Field(_window, "TransferResidualText")).Text.Contains("待续传 1 项", StringComparison.Ordinal),
                "中断保留行不计入「N 个进行中」，单独提示待续传数量");

            object resumedAgain = boardType.GetMethod("StartReceive")!.Invoke(board, new object?[]
            {
                resumeId, "中断续传.bin", "演示手机", 100L, 25L, "sess-ui-resume2", "client-ui",
                BuildCleanup(boardType, resumeState),
            })!;
            string resumedTaskId = Prop(resumedAgain, "Id");
            Flush();
            var resumedRows = ((IEnumerable)transferList.ItemsSource!).Cast<object>().ToList();
            object? resumedRow = resumedRows.FirstOrDefault(r => Prop(r, "Id") == resumedTaskId);
            check(resumedRow != null && Prop(resumedRow, "StatusLine").Contains("正在接收", StringComparison.Ordinal)
                  && Prop(resumedRow, "CancelText") == "取消"
                  && Prop(resumedRow, "BytesLine") == "25 / 100 B"
                  && ((TextBlock)Field(_window, "TransferCountText")).Text == "1 个进行中"
                  && ((TextBlock)Field(_window, "TransferResidualText")).Visibility != Visibility.Visible,
                "重新 init 同一 uploadId 后主机行恢复 Active、清理按钮消失、进度保留");
            resumedAgain.GetType().GetMethod("Complete")!.Invoke(resumedAgain, new object?[] { null });
            Flush();
            if (File.Exists(resumePart)) File.Delete(resumePart);

            // 中断行点击清理失败 -> 保留原因可重试；解锁后重试成功删除文件并移除行。
            string failId = "ui-interrupt-fail";
            string failPart = Path.Combine(tempRoot, "ui-interrupt-fail.part");
            File.WriteAllBytes(failPart, new byte[30]);
            var failState = new ResidualCleanupState(failPart) { Locked = true };
            object failHandle = boardType.GetMethod("StartReceive")!.Invoke(board, new object?[]
            {
                failId, "清理失败.bin", "演示手机", 100L, 30L, "sess-ui-int-fail", "client-ui",
                BuildCleanup(boardType, failState),
            })!;
            string failTaskId = Prop(failHandle, "Id");
            MarkPeerStopped(failId, "sess-ui-int-fail");
            Flush();
            Invoke(_window, "CancelTransfer_Click", new Button { CommandParameter = failTaskId }, new RoutedEventArgs());
            Pump(TimeSpan.FromMilliseconds(350));
            var failRows = ((IEnumerable)transferList.ItemsSource!).Cast<object>().ToList();
            object? failRow = failRows.FirstOrDefault(r => Prop(r, "Id") == failTaskId);
            check(failRow != null && Prop(failRow, "StatusLine").Contains("残留文件待删除", StringComparison.Ordinal)
                  && Prop(failRow, "CancelText") == "删除残留文件"
                  && Prop(failRow, "CancelEnabled") == "True"
                  && Prop(failRow, "ErrorLine") == "文件被占用"
                  && File.Exists(failPart)
                  && ((TextBlock)Field(_window, "TransferResidualText")).Text.Contains("残留文件待删除 1 项", StringComparison.Ordinal),
                "中断行清理失败保留残留行与失败原因，按钮可重试");
            failState.Locked = false;
            Invoke(_window, "CancelTransfer_Click", new Button { CommandParameter = failTaskId }, new RoutedEventArgs());
            Pump(TimeSpan.FromMilliseconds(350));
            check(transferList.Items.Count == 0 && !File.Exists(failPart)
                  && ((TextBlock)Field(_window, "TransferResidualText")).Visibility != Visibility.Visible,
                "中断行清理重试成功后行移除、分片删除、提示消失");
        }

        Console.WriteLine("== 界面：磁盘残留分片显示 / 失败重试 / 空目录清理 ==");
        {
            string partialDir = Path.Combine(tempRoot, "inbox", ".partial");
            if (Directory.Exists(partialDir))
            {
                foreach (string f in Directory.EnumerateFiles(partialDir)) File.Delete(f);
                Directory.Delete(partialDir);
            }
            Directory.CreateDirectory(partialDir);
            string orphanPart = Path.Combine(partialDir, "ui-disk-orphan.part");
            string orphanMeta = Path.Combine(partialDir, "ui-disk-orphan.json");
            File.WriteAllBytes(orphanPart, new byte[8]);
            File.WriteAllText(orphanMeta,
                "{\"name\":\"UI 残留分片.bin\",\"size\":40,\"clientId\":\"\",\"fromName\":\"残留手机\"}");
            Invoke(_window, "Refresh");
            Flush();
            var diskRows = ((IEnumerable)transferList.ItemsSource!).Cast<object>().ToList();
            object? diskRow = diskRows.FirstOrDefault(r => Prop(r, "Title").Contains("UI 残留分片.bin", StringComparison.Ordinal));
            check(diskRow != null
                  && Prop(diskRow, "StatusLine") == "残留分片待清理"
                  && Prop(diskRow, "CancelText") == "删除残留文件"
                  && Prop(diskRow, "CancelEnabled") == "True"
                  && Prop(diskRow, "BytesLine") == "8 / 40 B"
                  && Prop(diskRow, "Percent") == "20"
                  && Prop(diskRow, "Title").Contains("来自 残留手机", StringComparison.Ordinal),
                "主机传输区域发现并展示磁盘残留分片（名称 / 大小进度 / 来源 / 残留状态 / 删除按钮）："
                + (diskRow == null ? "null" : Prop(diskRow, "StatusLine") + " | " + Prop(diskRow, "BytesLine")));
            check(((TextBlock)Field(_window, "TransferCountText")).Text == "0 个进行中"
                  && ((TextBlock)Field(_window, "TransferResidualText")).Visibility == Visibility.Visible
                  && ((TextBlock)Field(_window, "TransferResidualText")).Text.Contains("残留文件待删除 1 项", StringComparison.Ordinal)
                  && ((TextBlock)Field(_window, "TransferEmptyText")).Visibility != Visibility.Visible,
                "磁盘残留行不计入进行中，显示残留提示且不显示空状态");
            string diskTaskId = diskRow == null ? "" : Prop(diskRow, "Id");
            using (var hold = new FileStream(orphanPart, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Invoke(_window, "CancelTransfer_Click", new Button { CommandParameter = diskTaskId }, new RoutedEventArgs());
                Pump(TimeSpan.FromMilliseconds(350));
                var failedRows = ((IEnumerable)transferList.ItemsSource!).Cast<object>().ToList();
                object? failedDisk = failedRows.FirstOrDefault(r => Prop(r, "Id") == diskTaskId);
                check(failedDisk != null
                      && Prop(failedDisk, "StatusLine") == "残留分片待清理"
                      && Prop(failedDisk, "CancelText") == "删除残留文件"
                      && Prop(failedDisk, "CancelEnabled") == "True"
                      && Prop(failedDisk, "ErrorLine").Contains("ui-disk-orphan.part", StringComparison.Ordinal)
                      && File.Exists(orphanPart),
                    "磁盘残留清理失败保留行与失败原因，可点击重试");
            }
            Invoke(_window, "CancelTransfer_Click", new Button { CommandParameter = diskTaskId }, new RoutedEventArgs());
            Pump(TimeSpan.FromMilliseconds(350));
            check(transferList.Items.Count == 0
                  && !File.Exists(orphanPart) && !File.Exists(orphanMeta)
                  && !Directory.Exists(partialDir)
                  && ((TextBlock)Field(_window, "TransferResidualText")).Visibility != Visibility.Visible,
                "磁盘残留清理成功删除 .part/.json 并删掉空 .partial 目录，残留行与提示移除");
        }

        Console.WriteLine("== 界面：右栏紧凑布局（1040×700 / 3 地址 / 1 任务）==");
        {
            FieldInfo endpointsField = ServerType.GetField("_endpoints", BindingFlags.Static | BindingFlags.NonPublic)!;
            object? originalEndpoints = endpointsField.GetValue(null);
            Type lanType = typeof(ShareOptions).Assembly.GetType("LTools.Core.Share.LanEndpoint", true)!;
            var fakeEndpoints = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(lanType))!;
            foreach ((string addr, string name) in new[]
                     {
                         ("192.168.1.10", "以太网"),
                         ("192.168.56.1", "VirtualBox"),
                         ("10.8.0.2", "VPN"),
                     })
            {
                object ep = Activator.CreateInstance(lanType)!;
                lanType.GetProperty("Address")!.SetValue(ep, addr);
                lanType.GetProperty("Name")!.SetValue(ep, name);
                fakeEndpoints.Add(ep);
            }
            object layoutTask = boardType.GetMethod("StartReceive")!.Invoke(board, new object?[]
            {
                "ui-layout-task", "布局演示.bin", "布局手机", 100L * 1024 * 1024, 40L * 1024 * 1024,
                "sess-ui-layout", "client-ui", null,
            })!;
            layoutTask.GetType().GetMethod("Report")!.Invoke(layoutTask, new object[] { 60L * 1024 * 1024 });
            try
            {
                _window.Width = 1040;
                _window.Height = 700;
                endpointsField.SetValue(null, fakeEndpoints);
                Invoke(_window, "Refresh");
                Flush();

                var layoutRows = ((IEnumerable)urlList.ItemsSource!).Cast<object>().ToList();
                check(layoutRows.Count == 3, "布局测试：右栏列出 3 条地址");
                check(urlList.Visibility == Visibility.Collapsed, "布局测试：备用地址折叠不占高度");
                var layoutRevealButtons = Descendants(inList).OfType<Button>()
                    .Where(b => b.IsVisible && (b.Content as string) == "打开文件位置").ToList();
                bool revealInside = layoutRevealButtons.Count > 0 && layoutRevealButtons.All(b =>
                {
                    double right = b.TransformToAncestor(inList).Transform(new Point(b.ActualWidth, 0)).X;
                    return right <= inList.ActualWidth + 1;
                });
                check(revealInside, $"布局测试：1040×700 下 {layoutRevealButtons.Count} 个「打开文件位置」按钮不横向溢出");
                check(qrBorder.ActualWidth is >= 100 and <= 120
                      && ((TextBlock)Field(_window, "InboxPathText")).ActualHeight <= 24,
                    "布局测试：二维码约 108px、目录路径单行");
                var sideScroll = (ScrollViewer)Field(_window, "SideScroll");
                _window.UpdateLayout();
                Flush();
                double scrollable = sideScroll.ScrollableHeight;
                Console.WriteLine($"  右栏度量：窗口 {_window.ActualWidth:0}×{_window.ActualHeight:0}，"
                    + $"视口 {sideScroll.ViewportHeight:0.#}，内容 {sideScroll.ExtentHeight:0.#}，可滚动 {scrollable:0.#}");
                check(scrollable == 0,
                    $"1040×700 + 3 条地址 + 1 个进行中任务：右栏不出现纵向滚动（ScrollableHeight={scrollable:0.#}）");
                TrySaveScreen("window-main-compact.png", check, "主机窗口 1040×700 紧凑右栏截图");
            }
            finally
            {
                layoutTask.GetType().GetMethod("Cancelled")!.Invoke(layoutTask, new object?[] { "已取消" });
                endpointsField.SetValue(null, originalEndpoints);
                Invoke(_window, "Refresh");
                Flush();
            }
        }

        Console.WriteLine("== 界面：单实例 / 渲染 ==");
        mainTabs.SelectedIndex = 0;
        inTab.IsChecked = true;
        Flush();
        check(inTab.IsChecked == true && outTab.IsChecked != true
              && inView.Visibility == Visibility.Visible && outView.Visibility == Visibility.Collapsed,
            "主窗口默认停在「接收」页签");
        check(Rows(inList).Any(r => Prop(r, "Meta").Contains("来自 ", StringComparison.Ordinal)),
            "主窗口「接收」里至少有一条带来源临时昵称的内容");
        LTools.Views.ShareWindow.ShowOrActivate();
        Flush();
        check(Application.Current.Windows.OfType<LTools.Views.ShareWindow>().Count() == 1,
            "再打开一次只是激活同一个窗口");
        check(_window.GetType().GetField("EmptyText",
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public) == null,
            "旧窗口的密集右栏 / 旧 EmptyText 已移除");

        TrySaveScreen("window-main.png", check, "主窗口截图");
        check(inboundAllow.ActualWidth > 0 && inboundHint.ActualHeight > 0,
            "接收方式分段与说明可见可读");

        Console.WriteLine("== 界面：真鼠标拖放 ==");
        try { DragSmoke.Run(check, tempRoot); }
        catch (Exception ex) { check(false, "真鼠标拖放跑不通：" + ex.Message); }
        Flush();

        if (explorerDrag)
        {
            Console.WriteLine("== 界面：从资源管理器拖文件 ==");
            try { DragSmoke.RunExplorer(check, tempRoot); }
            catch (Exception ex) { check(false, "资源管理器拖放跑不通：" + ex.Message); }
            Flush();
        }

        _window.Close();
        app.Shutdown();
    }

    private static void TrySaveScreen(string fileName, Action<bool, string> check, string label)
    {
        try
        {
            string dir = Path.Combine(Path.GetTempPath(), "opencode", "share-ux-p4");
            Directory.CreateDirectory(dir);
            string png = Path.Combine(dir, fileName);
            Save(Render(), png);
            Console.WriteLine("  截图：" + png);
        }
        catch (Exception ex)
        {
            check(false, $"{label}能渲染成 png：" + ex.Message);
        }
    }

    // ============ 反射 ============

    private static object Store => StoreType.GetProperty("Default", BindingFlags.Public | BindingFlags.Static)!
        .GetValue(null)!;

    private static string StoreInboxDir() =>
        (string)StoreType.GetProperty("InboxDir")!.GetValue(Store)!;

    private static ShareOptions ServerOptions() =>
        (ShareOptions)ServerType.GetProperty("Options")!.GetValue(null)!;

    private static ShareOptions CloneWith(ShareOptions source, string? inboxDir = null) => new()
    {
        Port = source.Port,
        Running = source.Running,
        Inbound = source.Inbound,
        InboxDir = inboxDir ?? source.InboxDir,
        MaxUploadBytes = source.MaxUploadBytes,
        RequireToken = source.RequireToken,
        Token = source.Token,
        DeviceName = source.DeviceName,
    };

    private static List<object> Items() =>
        ((IEnumerable)StoreType.GetMethod("Items")!.Invoke(Store, null)!).Cast<object>().ToList();

    private static string Str(object item, string name) =>
        (string)ItemType.GetProperty(name)!.GetValue(item)!;

    private static bool Bool(object item, string name) =>
        (bool)ItemType.GetProperty(name)!.GetValue(item)!;

    private static object Field(object target, string name) =>
        target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            ?.GetValue(target)
        ?? throw new InvalidOperationException($"找不到字段 {name}");

    private static object? Invoke(object target, string name, params object?[] args) =>
        target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!
            .Invoke(target, args);

    private static object? InvokeWithOut(object target, string name, object?[] args) =>
        target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!
            .Invoke(target, args);

    private static DragEventArgs Drop(IDataObject data)
    {
        ConstructorInfo ctor = typeof(DragEventArgs)
            .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            .First(c => c.GetParameters().Length == 5);

        var args = (DragEventArgs)ctor.Invoke(new object[]
        {
            data, DragDropKeyStates.None, DragDropEffects.Copy, _window, new Point(20, 20),
        });
        args.RoutedEvent = DragDrop.PreviewDragOverEvent;
        return args;
    }

    private static string SelectedUnit(ComboBox combo) =>
        (combo.SelectedItem as ComboBoxItem)?.Content as string ?? "";

    private static void Pump(TimeSpan duration)
    {
        var frame = new DispatcherFrame();
        var stop = new DispatcherTimer(DispatcherPriority.Background) { Interval = duration };
        stop.Tick += (_, _) =>
        {
            stop.Stop();
            frame.Continue = false;
        };
        stop.Start();
        Dispatcher.PushFrame(frame);
    }

    private static void Flush()
    {
        _window.UpdateLayout();
        _window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    }

    private static bool IsTextRow(object row) =>
        (bool)row.GetType().GetProperty("IsText")!.GetValue(row)!;

    private static bool IsSelected(object row) =>
        (bool)row.GetType().GetProperty("Selected")!.GetValue(row)!;

    private sealed class ResidualCleanupState
    {
        public ResidualCleanupState(string partPath) => PartPath = partPath;
        public string PartPath { get; }
        public bool Locked { get; set; } = true;
    }

    private static Delegate BuildCleanup(Type boardType, ResidualCleanupState state)
    {
        MethodInfo startReceiveMethod = boardType.GetMethod("StartReceive")!;
        Type cleanupDelegateType = startReceiveMethod.GetParameters()[7].ParameterType;
        Type cleanupResultType = cleanupDelegateType.GetGenericArguments()[0];
        MethodInfo runCleanup = typeof(UiSmoke).GetMethod(nameof(RunResidualCleanup),
            BindingFlags.NonPublic | BindingFlags.Static)!;
        System.Linq.Expressions.Expression cleanupBody = System.Linq.Expressions.Expression.Convert(
            System.Linq.Expressions.Expression.Call(runCleanup,
                System.Linq.Expressions.Expression.Constant(state)), cleanupResultType);
        return System.Linq.Expressions.Expression.Lambda(cleanupDelegateType, cleanupBody).Compile();
    }

    private static object RunResidualCleanup(ResidualCleanupState state)
    {
        Type resultType = typeof(ShareOptions).Assembly.GetType("LTools.Core.Share.ShareFileCleanupResult", true)!;
        if (state.Locked) return resultType.GetMethod("Failed")!.Invoke(null, new object[] { "文件被占用" })!;
        try
        {
            if (File.Exists(state.PartPath)) File.Delete(state.PartPath);
            return resultType.GetProperty("Success")!.GetValue(null)!;
        }
        catch (Exception ex)
        {
            return resultType.GetMethod("Failed")!.Invoke(null, new object[] { ex.Message })!;
        }
    }

    private static string Prop(object row, string name) =>
        row.GetType().GetProperty(name)!.GetValue(row)!.ToString()!;

    private static Visibility Vis(object row, string name) =>
        (Visibility)row.GetType().GetProperty(name)!.GetValue(row)!;

    private static List<object> Rows(ItemsControl list) =>
        ((IEnumerable)list.ItemsSource!).Cast<object>().ToList();

    private static int RowCount(ItemsControl list) => list.ItemsSource is IEnumerable source
        ? source.Cast<object>().Count()
        : list.Items.Count;

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static DispatcherTimer? _answer;

    private static void AutoConfirm()
    {
        _answer?.Stop();
        _answer = new DispatcherTimer(TimeSpan.FromMilliseconds(120), DispatcherPriority.Background, (_, _) =>
        {
            Window? dialog = Application.Current.Windows.OfType<Window>()
                .FirstOrDefault(w => w.GetType().Name == "ConfirmDialog");
            if (dialog?.FindName("OkBtn") is not Button ok) return;

            _answer!.Stop();
            ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }, Dispatcher.CurrentDispatcher);
        _answer.Start();
    }

    private static bool IsInside(DependencyObject element, DependencyObject ancestor)
    {
        for (DependencyObject? node = element; node != null; node = VisualTreeHelper.GetParent(node))
            if (ReferenceEquals(node, ancestor)) return true;
        return false;
    }

    private static string IconFont(Button button)
    {
        button.ApplyTemplate();
        return Descendants(button).OfType<TextBlock>().FirstOrDefault()?.FontFamily.Source ?? "";
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (DependencyObject nested in Descendants(child)) yield return nested;
        }
    }

    private static IEnumerable<DependencyObject> LogicalDescendants(DependencyObject root)
    {
        foreach (object child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is not DependencyObject node) continue;
            yield return node;
            foreach (DependencyObject nested in LogicalDescendants(node)) yield return nested;
        }
    }

    private static BitmapSource Render()
    {
        _window.UpdateLayout();
        int width = Math.Max(1, (int)_window.ActualWidth);
        int height = Math.Max(1, (int)_window.ActualHeight);

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(_window);
        bitmap.Freeze();
        return bitmap;
    }

    private static void Save(BitmapSource bitmap, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using FileStream stream = File.Create(path);
        encoder.Save(stream);
    }
}
