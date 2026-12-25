using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using LTools.Config;
using LTools.Views;
using LTools.Views.Controls;

namespace DialogChromeSmoke;

/// <summary>
/// 弹窗统一呈现（WindowDialogs，经公开入口驱动）与录入框删除按钮的真窗口冒烟。
/// </summary>
internal static class Program
{
    private const BindingFlags Any =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    private static readonly Assembly Lt = typeof(HotkeyEditDialog).Assembly;

    private static int _pass;
    private static int _fail;

    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        if (args.Length > 0 && string.Equals(args[0], "host", StringComparison.OrdinalIgnoreCase))
        {
            Host();
            return 0;
        }

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/LTools;component/Themes/Modern.xaml", UriKind.Absolute),
        });
        Lt.GetType("LTools.Core.Ui", true)!.GetMethod("Initialize", Any)!
            .Invoke(null, new object?[] { app.Dispatcher });

        string? only = args.Length > 0 ? args[0].Trim().ToLowerInvariant() : null;
        try
        {
            if (only == null || only == "chrome") ChromeSection();
            if (only == null || only == "delete") DeleteSection();
        }
        catch (Exception ex)
        {
            Check("冒烟未抛异常", false, ex.ToString());
        }

        Console.WriteLine();
        Console.WriteLine($"结果：pass={_pass} fail={_fail}");
        return _fail == 0 ? 0 : 1;
    }

    // ============ 段一：弹窗统一呈现 ============

    private static void ChromeSection()
    {
        var blocker = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "host")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
        })!;
        IntPtr blockerHwnd = IntPtr.Zero;
        try
        {
            string? ready = blocker.StandardOutput.ReadLine();
            if (ready != null && ready.StartsWith("READY ", StringComparison.Ordinal))
                blockerHwnd = new IntPtr(long.Parse(ready.Split(' ')[1]));

            Pump(350);
            Check("子进程挡板成了前台（模拟用户正在用别的程序）",
                blockerHwnd != IntPtr.Zero && GetForegroundWindow() == blockerHwnd,
                $"挡板 {blockerHwnd}，现在的前台 {ForegroundTitle()}");

            // 钉住面板先 Hide 让开的场景：Owner 已加载但不可见（不能再挂到它上面）
            var hiddenOwner = new Window
            {
                Width = 320,
                Height = 200,
                Left = -2000,
                Top = -2000,
                WindowStartupLocation = WindowStartupLocation.Manual,
                ShowInTaskbar = false,
            };
            hiddenOwner.Show();
            hiddenOwner.Hide();
            Pump(60);
            Check("隐藏 Owner 确实没显示（模拟 StepAside 后的面板）", !hiddenOwner.IsVisible);

            // 未加载的 Owner：比如预热窗口还没 Show
            var unloadedOwner = new Window { Width = 320, Height = 200 };
            Check("未加载 Owner 不是可用宿主", !unloadedOwner.IsLoaded);

            // 1) 目标一：热键录入框；传给它的 Owner 是隐藏面板 → 按无宿主处理。
            EnsureBlockerForeground(blockerHwnd);
            EditDialogResult<HotkeyBinding> hotkeyOutcome = default;
            bool hotkeyDrove = DriveModal(typeof(HotkeyEditDialog),
                () => hotkeyOutcome = HotkeyEditDialog.Show(hiddenOwner, new HotkeyBinding
                {
                    ActionId = "act1",
                    Chord = "capslock+h",
                    Enabled = true,
                }),
                dialog =>
                {
                    AssertChrome(dialog, "热键录入框（隐藏 Owner 当无宿主）",
                        expectOwner: null, expectTaskbar: true, expectTopmost: false, expectCenteredOnOwner: false);
                    InvokePrivate(dialog, "Cancel_Click", dialog, new RoutedEventArgs());
                });
            Check("热键录入框：隐藏 Owner 路径弹出并驱动", hotkeyDrove);
            Check("热键录入框：取消返回 Cancelled", hotkeyOutcome.Outcome == EditDialogOutcome.Cancelled,
                hotkeyOutcome.Outcome.ToString());

            // 2) 目标二：自动触发规则录入框；无 Owner（面板未钉住 / 已 Close）。
            EnsureBlockerForeground(blockerHwnd);
            EditDialogResult<TriggerRule> triggerOutcome = default;
            bool triggerDrove = DriveModal(typeof(TriggerRuleEditDialog),
                () => triggerOutcome = TriggerRuleEditDialog.Show(null, new TriggerRule
                {
                    ActionRef = "act1",
                    Kind = TriggerKind.timer,
                    Enabled = true,
                }),
                dialog =>
                {
                    AssertChrome(dialog, "自动触发规则录入框（无 Owner）",
                        expectOwner: null, expectTaskbar: true, expectTopmost: false, expectCenteredOnOwner: false);
                    InvokePrivate(dialog, "Cancel_Click", dialog, new RoutedEventArgs());
                });
            Check("自动触发规则录入框：无 Owner 路径弹出并驱动", triggerDrove);
            Check("自动触发规则录入框：取消返回 Cancelled", triggerOutcome.Outcome == EditDialogOutcome.Cancelled,
                triggerOutcome.Outcome.ToString());

            // 3) 确认框走同一入口：隐藏 Owner 也按无宿主处理。
            EnsureBlockerForeground(blockerHwnd);
            bool confirmOk = true;
            bool confirmDrove = DriveModal(typeof(ConfirmDialog),
                () => confirmOk = ConfirmDialog.Confirm(hiddenOwner, "冒烟 · 确认", "无宿主确认框", danger: true),
                dialog =>
                {
                    AssertChrome(dialog, "确认框（隐藏 Owner 当无宿主）",
                        expectOwner: null, expectTaskbar: true, expectTopmost: false, expectCenteredOnOwner: false);
                    ((Button)dialog.FindName("CancelBtn")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                });
            Check("确认框：无宿主路径弹出并驱动", confirmDrove);
            Check("确认框：取消返回 false", !confirmOk);

            // 4) 输入框（ui.input / 宿主替流程弹的框）无 Owner 也在最前、有任务栏按钮。
            EnsureBlockerForeground(blockerHwnd);
            (bool ok, string value) inputOutcome = default;
            bool inputDrove = DriveModal(typeof(InputDialog),
                () => inputOutcome = InputDialog.Show(null, "冒烟 · 输入", "提示", "abc"),
                dialog =>
                {
                    AssertChrome(dialog, "输入框（无 Owner）",
                        expectOwner: null, expectTaskbar: true, expectTopmost: false, expectCenteredOnOwner: false);
                    dialog.Close();
                });
            Check("输入框：无宿主路径弹出并驱动", inputDrove);
            Check("输入框：关闭后返回未确认", !inputOutcome.ok);

            // 5) 有可见且置顶的宿主：弹窗归宿主、跟随置顶、不单独占任务栏按钮、相对宿主居中。
            var owner = new Window
            {
                Title = "冒烟宿主（置顶）",
                Width = 600,
                Height = 420,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = SystemParameters.WorkArea.Left + 160,
                Top = SystemParameters.WorkArea.Top + 120,
                Topmost = true,
                ShowInTaskbar = false,
            };
            owner.Show();
            Pump(180);
            try
            {
                EditDialogResult<HotkeyBinding> ownedOutcome = default;
                bool ownedDrove = DriveModal(typeof(HotkeyEditDialog),
                    () => ownedOutcome = HotkeyEditDialog.Show(owner, new HotkeyBinding
                    {
                        ActionId = "act1",
                        Chord = "capslock+h",
                        Enabled = true,
                    }),
                    dialog =>
                    {
                        AssertChrome(dialog, "热键录入框（可见置顶 Owner）",
                            expectOwner: owner, expectTaskbar: false, expectTopmost: true, expectCenteredOnOwner: true);
                        InvokePrivate(dialog, "Cancel_Click", dialog, new RoutedEventArgs());
                    });
                Check("热键录入框：有 Owner 路径弹出并驱动", ownedDrove);
                Check("热键录入框：有 Owner 取消返回 Cancelled",
                    ownedOutcome.Outcome == EditDialogOutcome.Cancelled, ownedOutcome.Outcome.ToString());
            }
            finally
            {
                owner.Close();
                Pump(100);
            }

            // 6) 普通非模态窗口（内置功能 → 图片编辑 / 切图 / 拼图）：公开入口在挡板占前台时
            //    也要显示到最前（WindowFront.Show），无宿主时任务栏有按钮、屏幕居中、不强制置顶。
            string configRoot = Path.Combine(Path.GetTempPath(),
                "ltools-dialog-smoke-" + Guid.NewGuid().ToString("N")[..8]);
            string anchor = Path.Combine(configRoot, "LTools.json");
            Directory.CreateDirectory(Path.Combine(configRoot, "configs"));
            Type configStore = Lt.GetType("LTools.Features.ConfigStore", true)!;
            configStore.GetMethod("UsePathOnly", Any)!.Invoke(null, new object?[] { anchor });

            CheckNonModalSession(blockerHwnd,
                "图片编辑",
                "LTools.Features.CapturePro.ImageEdit.ImageEditSession",
                "LTools.Views.CapturePro.ImageEditWindow",
                testMinimizeRestore: true);
            CheckNonModalSession(blockerHwnd,
                "切图",
                "LTools.Features.CapturePro.Split.SplitSession",
                "LTools.Views.CapturePro.ImageSplitWindow",
                testMinimizeRestore: false);
            CheckNonModalSession(blockerHwnd,
                "拼图",
                "LTools.Features.CapturePro.Collage.CollageSession",
                "LTools.Views.CapturePro.ImageCollageWindow",
                testMinimizeRestore: false);

            hiddenOwner.Close();
            Pump(60);
        }
        finally
        {
            try { blocker.Kill(entireProcessTree: true); } catch { /* 已经退出 */ }
        }
    }

    private static void CheckNonModalSession(IntPtr blockerHwnd, string label,
        string sessionTypeName, string windowTypeName, bool testMinimizeRestore)
    {
        EnsureBlockerForeground(blockerHwnd);
        Type session = Lt.GetType(sessionTypeName, true)!;
        MethodInfo open = session.GetMethod("OpenEmpty", Any)!;
        open.Invoke(null, null);
        Pump(220);

        Window? window = Application.Current.Windows.OfType<Window>()
            .FirstOrDefault(w => w.GetType().FullName == windowTypeName && w.IsVisible);
        Check($"{label}：公开入口 OpenEmpty 打开可见窗口", window != null);
        if (window == null) return;

        AssertChrome(window, $"{label}（无宿主非模态）",
            expectOwner: null, expectTaskbar: true, expectTopmost: false, expectCenteredOnOwner: false,
            expectNotTopLeft: false);

        if (testMinimizeRestore)
        {
            window.WindowState = WindowState.Minimized;
            Pump(160);
            EnsureBlockerForeground(blockerHwnd);
            open.Invoke(null, null);
            Pump(220);
            Check($"{label}：最小化后再次 OpenEmpty 还原", window.WindowState == WindowState.Normal,
                window.WindowState.ToString());
            AssertChrome(window, $"{label}（最小化恢复）",
                expectOwner: null, expectTaskbar: true, expectTopmost: false, expectCenteredOnOwner: false,
                expectNotTopLeft: false);
        }

        window.Close();
        Pump(120);
        Window? stray = Application.Current.Windows.OfType<Window>()
            .FirstOrDefault(w => w.GetType().FullName == windowTypeName && w.IsVisible);
        if (stray != null)
        {
            try { stray.Close(); } catch { /* 已经关了 */ }
            Pump(80);
        }
    }

    private static void EnsureBlockerForeground(IntPtr blockerHwnd)
    {
        if (blockerHwnd == IntPtr.Zero) return;
        Type windowAction = Lt.GetType("LTools.Features.WindowAction", true)!;
        windowAction.GetMethod("ActivateNoWait", Any)!.Invoke(null, new object?[] { blockerHwnd });
        Pump(350);
        Check("挡板仍是前台", GetForegroundWindow() == blockerHwnd, "前台 " + ForegroundTitle());
    }

    private static void AssertChrome(Window dialog, string label, Window? expectOwner,
        bool expectTaskbar, bool expectTopmost, bool expectCenteredOnOwner, bool expectNotTopLeft = true)
    {
        Pump(140);
        IntPtr hwnd = new WindowInteropHelper(dialog).Handle;

        Check($"{label}：可见", dialog.IsVisible);
        Check($"{label}：Owner 归属正确", ReferenceEquals(dialog.Owner, expectOwner),
            dialog.Owner == null ? "Owner=null" : "Owner=" + dialog.Owner.Title);
        Check($"{label}：任务栏按钮 = {expectTaskbar}", dialog.ShowInTaskbar == expectTaskbar,
            dialog.ShowInTaskbar.ToString());
        Check($"{label}：置顶 = {expectTopmost}", dialog.Topmost == expectTopmost,
            dialog.Topmost.ToString());
        Check($"{label}：已激活为系统前台", GetForegroundWindow() == hwnd,
            $"前台 {ForegroundTitle()}，对话框 {hwnd}");
        Check($"{label}：中心点命中自己（没被挡板盖住）", WindowFromPoint(CenterOf(hwnd)) == hwnd,
            $"命中 {WindowFromPoint(CenterOf(hwnd))}，自己 {hwnd}");

        if (expectCenteredOnOwner && expectOwner != null)
        {
            double cx = dialog.Left + dialog.ActualWidth / 2;
            double cy = dialog.Top + dialog.ActualHeight / 2;
            double ox = expectOwner.Left + expectOwner.ActualWidth / 2;
            double oy = expectOwner.Top + expectOwner.ActualHeight / 2;
            Check($"{label}：相对 Owner 居中", Math.Abs(cx - ox) < 90 && Math.Abs(cy - oy) < 90,
                $"弹窗中心 {cx:F0},{cy:F0} · 宿主中心 {ox:F0},{oy:F0}");
        }
        else
        {
            System.Windows.Rect work = SystemParameters.WorkArea;
            double cx = dialog.Left + dialog.ActualWidth / 2;
            double cy = dialog.Top + dialog.ActualHeight / 2;
            double wx = work.Left + work.Width / 2;
            double wy = work.Top + work.Height / 2;
            Check($"{label}：屏幕居中", Math.Abs(cx - wx) < 90 && Math.Abs(cy - wy) < 90,
                $"弹窗中心 {cx:F0},{cy:F0} · 工作区中心 {wx:F0},{wy:F0}");
            if (expectNotTopLeft)
            {
                Check($"{label}：没落在左上角", dialog.Left > work.Left + 30 && dialog.Top > work.Top + 30,
                    $"{dialog.Left:F0},{dialog.Top:F0}");
            }
        }
    }

    // ============ 段二：录入框底部删除按钮 ============

    private static void DeleteSection()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-dialog-smoke-" + Guid.NewGuid().ToString("N")[..8]);
        string anchor = Path.Combine(root, "LTools.json");
        try
        {
            // 只改路径，不扫用户数据：对话框点删除时 DeleteForAction(ConfigStore.Anchor) 写到临时目录。
            Type configStore = Lt.GetType("LTools.Features.ConfigStore", true)!;
            configStore.GetMethod("UsePathOnly", Any)!.Invoke(null, new object?[] { anchor });

            Type hotkeyOps = Lt.GetType("LTools.Features.HotkeyOps", true)!;
            Type triggerOps = Lt.GetType("LTools.Features.TriggerOps", true)!;

            void SaveHotkey(string actionId, string chord)
            {
                object result = hotkeyOps.GetMethod("Save", Any)!.Invoke(null, new object?[]
                {
                    anchor, new HotkeyBinding { ActionId = actionId, Chord = chord, Enabled = true }, null,
                })!;
                string? error = (string?)result.GetType().GetProperty("Error")!.GetValue(result);
                Check($"造数据：保存 {actionId} / {chord}", error == null, error ?? "");
            }

            void AddTrigger(string actionId, string process)
            {
                object result = triggerOps.GetMethod("Add", Any)!.Invoke(null, new object?[]
                {
                    anchor, new TriggerRule
                    {
                        ActionRef = actionId,
                        Kind = TriggerKind.@event,
                        EventType = "window.foreground",
                        Params = new Dictionary<string, string> { ["process"] = process },
                        Enabled = true,
                    },
                })!;
                string? error = (string?)result.GetType().GetProperty("Error")!.GetValue(result);
                Check($"造数据：保存规则 {actionId} / {process}", error == null, error ?? "");
            }

            SaveHotkey("act1", "capslock+h");
            SaveHotkey("act1", "capslock+j");
            SaveHotkey("act2", "capslock+k");
            AddTrigger("act1", "chrome.exe");
            AddTrigger("act1", "notepad.exe");
            AddTrigger("act2", "code.exe");

            Check("造数据：act1 有 2 条热键绑定", HotkeyCountOnDisk(anchor, "act1") == 2);
            Check("造数据：act1 有 2 条触发规则", TriggerCountOnDisk(anchor, "act1") == 2);

            Style ghostDanger = (Style)Application.Current.FindResource("BtnGhostDanger");
            Style danger = (Style)Application.Current.FindResource("BtnDanger");

            // ---- 热键录入框：取消确认框不动配置，对话框与按钮都还在 ----
            bool cancelConfirmSeen = false;
            string cancelConfirmText = "";
            string cancelOkText = "";
            bool cancelOkDanger = false;
            EditDialogResult<HotkeyBinding> hotkeyOutcome = default;
            bool hotkeyCancelDrove = DriveModal(typeof(HotkeyEditDialog),
                () => hotkeyOutcome = HotkeyEditDialog.Show(null, new HotkeyBinding
                {
                    ActionId = "act1",
                    Chord = "capslock+h",
                    Enabled = true,
                }),
                dialog =>
                {
                    Button deleteBtn = DeleteButton(dialog)!;
                    string? deleteText = deleteBtn.Content?.ToString();
                    Check("热键录入框：底部存在删除按钮", deleteBtn != null);
                    Check("热键录入框：按钮文案为删除热键绑定",
                        deleteText?.Contains("删除", StringComparison.Ordinal) == true, deleteText);
                    Check("热键录入框：复用 BtnGhostDanger 危险样式",
                        ReferenceEquals(deleteBtn!.Style, ghostDanger));
                    Check("热键录入框：按钮是红色危险字色", IsDangerRed(deleteBtn),
                        (deleteBtn?.Foreground as SolidColorBrush)?.Color.ToString() ?? "null");
                    Check("热键录入框：动作有绑定 → 按钮显示",
                        deleteBtn!.Visibility == Visibility.Visible, deleteBtn!.Visibility.ToString());

                    bool drove = DriveConfirm(() => deleteBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)),
                        confirm =>
                        {
                            cancelConfirmSeen = true;
                            cancelConfirmText = ((TextBlock)confirm.FindName("MessageText")).Text;
                            var okBtn = (Button)confirm.FindName("OkBtn");
                            cancelOkText = okBtn.Content as string ?? "";
                            cancelOkDanger = ReferenceEquals(okBtn.Style, danger);
                            ((Button)confirm.FindName("CancelBtn"))
                                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        });
                    Check("热键录入框：点删除弹出确认框", drove && cancelConfirmSeen);
                    Check("热键录入框：确认框写明「全部 2 条热键绑定」",
                        cancelConfirmText.Contains("全部 2 条", StringComparison.Ordinal), cancelConfirmText);
                    Check("热键录入框：确认框写明动作本身不受影响",
                        cancelConfirmText.Contains("动作本身", StringComparison.Ordinal), cancelConfirmText);
                    Check("热键录入框：确认按钮是危险按钮",
                        cancelOkDanger && cancelOkText == "删除全部绑定", $"{cancelOkText} / {cancelOkDanger}");

                    Check("热键录入框：确认里选取消 → 对话框没关", dialog.IsVisible);
                    Check("热键录入框：确认里选取消 → 按钮仍显示",
                        deleteBtn!.Visibility == Visibility.Visible, deleteBtn!.Visibility.ToString());
                    Check("热键录入框：确认里选取消 → 磁盘配置不动",
                        HotkeyCountOnDisk(anchor, "act1") == 2 && HotkeyCountOnDisk(anchor, "act2") == 1);
                    Check("热键录入框：确认里选取消 → 运行期表不动", HotkeyCountLive("act1") == 2);

                    InvokePrivate(dialog, "Cancel_Click", dialog, new RoutedEventArgs());
                });
            Check("热键录入框：取消确认路径驱动完成", hotkeyCancelDrove);
            Check("热键录入框：取消确认后录入框返回 Cancelled",
                hotkeyOutcome.Outcome == EditDialogOutcome.Cancelled, hotkeyOutcome.Outcome.ToString());

            // ---- 热键录入框：从设置页视图编辑入口点删除并确认 → 删光全部绑定，视图与运行期同步 ----
            var hotkeysView = new HotkeysView();
            hotkeysView.Reload();
            Pump(80);
            object? hotkeyRow = FindRowBySource(hotkeysView, "BindingGrid", "_rows", "ActionId", "act1");
            Check("热键页：能定位 act1 的绑定行", hotkeyRow != null);
            if (hotkeyRow != null)
            {
                var bindingGrid = (DataGrid?)Field(hotkeysView, "BindingGrid");
                if (bindingGrid != null) bindingGrid.SelectedItem = hotkeyRow;
                Visibility? closedDeleteVisibility = null;
                string confirmText = "";
                string okText = "";
                bool okDanger = false;
                bool deleteConfirmSeen = false;
                bool viewDeleteDrove = DriveModal(typeof(HotkeyEditDialog),
                    () => InvokePrivate(hotkeysView, "EditBinding_Click", hotkeysView, new RoutedEventArgs()),
                    dialog =>
                    {
                        Button deleteBtn = DeleteButton(dialog)!;
                        Check("热键页入口：删除按钮显示", deleteBtn!.Visibility == Visibility.Visible);
                        Check("热键页入口：按钮为红色危险样式",
                            ReferenceEquals(deleteBtn!.Style, ghostDanger) && IsDangerRed(deleteBtn));
                        dialog.Closed += (_, _) => closedDeleteVisibility = deleteBtn!.Visibility;

                        bool drove = DriveConfirm(
                            () => deleteBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)),
                            confirm =>
                            {
                                deleteConfirmSeen = true;
                                confirmText = ((TextBlock)confirm.FindName("MessageText")).Text;
                                var okBtn = (Button)confirm.FindName("OkBtn");
                                okText = okBtn.Content as string ?? "";
                                okDanger = ReferenceEquals(okBtn.Style, danger);
                                ((Button)confirm.FindName("OkBtn"))
                                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            });
                        Check("热键页入口：确认框出现并点了「删除全部绑定」",
                            drove && deleteConfirmSeen && okDanger && okText == "删除全部绑定",
                            $"{confirmText} / {okText} / {okDanger}");
                        Check("热键页入口：确认文案说明全部 2 条",
                            confirmText.Contains("全部 2 条", StringComparison.Ordinal), confirmText);
                    });
                Check("热键页入口：确认删除后录入框关闭并被驱动完成", viewDeleteDrove);
                Check("热键页入口：删除后按钮立即收起", closedDeleteVisibility == Visibility.Collapsed,
                    closedDeleteVisibility?.ToString() ?? "没收到 Closed");
                Check("热键页入口：磁盘上 act1 绑定全删、act2 保留",
                    HotkeyCountOnDisk(anchor, "act1") == 0 && HotkeyCountOnDisk(anchor, "act2") == 1);
                Check("热键页入口：运行期表里 act1 绑定全删、act2 保留",
                    HotkeyCountLive("act1") == 0 && HotkeyCountLive("act2") == 1);
                Check("热键页入口：视图已同步刷新，不再列出 act1 的绑定",
                    FindRowBySource(hotkeysView, "BindingGrid", "_rows", "ActionId", "act1") == null);
                Check("热键页入口：视图仍列出 act2 的绑定",
                    FindRowBySource(hotkeysView, "BindingGrid", "_rows", "ActionId", "act2") != null);
            }

            // ---- 无绑定的动作：按钮隐藏 ----
            EditDialogResult<HotkeyBinding> noBindOutcome = default;
            bool noBindDrove = DriveModal(typeof(HotkeyEditDialog),
                () => noBindOutcome = HotkeyEditDialog.Show(null, new HotkeyBinding
                {
                    ActionId = "act3",
                    Chord = "capslock+x",
                    Enabled = true,
                }),
                dialog =>
                {
                    var deleteBtn = DeleteButton(dialog)!;
                    Check("热键录入框：动作没有绑定 → 删除按钮隐藏",
                        deleteBtn!.Visibility == Visibility.Collapsed, deleteBtn!.Visibility.ToString());
                    InvokePrivate(dialog, "Cancel_Click", dialog, new RoutedEventArgs());
                });
            Check("热键录入框：无绑定动作路径驱动完成", noBindDrove);
            Check("热键录入框：无绑定动作取消返回 Cancelled",
                noBindOutcome.Outcome == EditDialogOutcome.Cancelled, noBindOutcome.Outcome.ToString());

            // ---- 自动触发规则录入框：取消确认框不动配置，然后从设置页触发页确认删除 ----
            bool ruleCancelSeen = false;
            string ruleCancelText = "";
            bool ruleCancelDrove = DriveModal(typeof(TriggerRuleEditDialog),
                () => _ = TriggerRuleEditDialog.Show(null, new TriggerRule
                {
                    ActionRef = "act1",
                    Kind = TriggerKind.@event,
                    EventType = "window.foreground",
                    Params = new Dictionary<string, string> { ["process"] = "chrome.exe" },
                    Enabled = true,
                }),
                dialog =>
                {
                    Button deleteBtn = DeleteButton(dialog)!;
                    string? deleteText = deleteBtn.Content?.ToString();
                    Check("规则录入框：底部存在删除按钮", deleteBtn != null);
                    Check("规则录入框：按钮文案为删除自动触发规则",
                        deleteText?.Contains("删除", StringComparison.Ordinal) == true, deleteText);
                    Check("规则录入框：复用 BtnGhostDanger 危险样式",
                        ReferenceEquals(deleteBtn!.Style, ghostDanger));
                    Check("规则录入框：按钮是红色危险字色", IsDangerRed(deleteBtn),
                        (deleteBtn?.Foreground as SolidColorBrush)?.Color.ToString() ?? "null");
                    Check("规则录入框：动作有规则 → 按钮显示",
                        deleteBtn!.Visibility == Visibility.Visible, deleteBtn!.Visibility.ToString());

                    bool drove = DriveConfirm(
                        () => deleteBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)),
                        confirm =>
                        {
                            ruleCancelSeen = true;
                            ruleCancelText = ((TextBlock)confirm.FindName("MessageText")).Text;
                            var okBtn = (Button)confirm.FindName("OkBtn");
                            Check("规则录入框：确认框按钮危险且文案正确",
                                ReferenceEquals(okBtn.Style, danger) && (okBtn.Content as string) == "删除全部规则",
                                $"{okBtn.Content} / {ReferenceEquals(okBtn.Style, danger)}");
                            ((Button)confirm.FindName("CancelBtn"))
                                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        });
                    Check("规则录入框：点删除弹出确认框", drove && ruleCancelSeen);
                    Check("规则录入框：确认框写明「全部 2 条自动触发规则」",
                        ruleCancelText.Contains("全部 2 条", StringComparison.Ordinal), ruleCancelText);
                    Check("规则录入框：确认框写明动作本身不受影响",
                        ruleCancelText.Contains("动作本身", StringComparison.Ordinal), ruleCancelText);
                    Check("规则录入框：确认选中取消 → 对话框和按钮都还在",
                        dialog.IsVisible && deleteBtn!.Visibility == Visibility.Visible);
                    Check("规则录入框：确认里选取消 → 磁盘规则不动",
                        TriggerCountOnDisk(anchor, "act1") == 2 && TriggerCountOnDisk(anchor, "act2") == 1);

                    InvokePrivate(dialog, "Cancel_Click", dialog, new RoutedEventArgs());
                });
            Check("规则录入框：取消确认路径驱动完成", ruleCancelDrove);

            var triggersView = new TriggersView();
            triggersView.Reload();
            Pump(80);
            object? ruleRow = FindRowBySource(triggersView, "RuleGrid", "_rows", "ActionRef", "act1");
            Check("触发页：能定位 act1 的规则行", ruleRow != null);
            if (ruleRow != null)
            {
                var ruleGrid = (DataGrid?)Field(triggersView, "RuleGrid");
                if (ruleGrid != null) ruleGrid.SelectedItem = ruleRow;
                Visibility? closedDeleteVisibility = null;
                string confirmText = "";
                bool viewRuleDrove = DriveModal(typeof(TriggerRuleEditDialog),
                    () => InvokePrivate(triggersView, "EditRule", ruleRow),
                    dialog =>
                    {
                        Button deleteBtn = DeleteButton(dialog)!;
                        Check("触发页入口：删除按钮显示并是危险样式",
                            deleteBtn!.Visibility == Visibility.Visible
                            && ReferenceEquals(deleteBtn!.Style, ghostDanger) && IsDangerRed(deleteBtn));
                        dialog.Closed += (_, _) => closedDeleteVisibility = deleteBtn!.Visibility;

                        bool drove = DriveConfirm(
                            () => deleteBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)),
                            confirm =>
                            {
                                confirmText = ((TextBlock)confirm.FindName("MessageText")).Text;
                                ((Button)confirm.FindName("OkBtn"))
                                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            });
                        Check("触发页入口：确认框出现并点了「删除全部规则」", drove);
                        Check("触发页入口：确认文案说明全部 2 条",
                            confirmText.Contains("全部 2 条", StringComparison.Ordinal), confirmText);
                    });
                Check("触发页入口：确认删除后录入框关闭并被驱动完成", viewRuleDrove);
                Check("触发页入口：删除后按钮立即收起", closedDeleteVisibility == Visibility.Collapsed,
                    closedDeleteVisibility?.ToString() ?? "没收到 Closed");
                Check("触发页入口：磁盘上 act1 规则全删、act2 保留",
                    TriggerCountOnDisk(anchor, "act1") == 0 && TriggerCountOnDisk(anchor, "act2") == 1);
                Check("触发页入口：运行期表里 act1 规则全删、act2 保留",
                    TriggerCountLive("act1") == 0 && TriggerCountLive("act2") == 1);
                Check("触发页入口：视图已同步刷新，不再列出 act1 的规则",
                    FindRowBySource(triggersView, "RuleGrid", "_rows", "ActionRef", "act1") == null);
                Check("触发页入口：视图仍列出 act2 的规则",
                    FindRowBySource(triggersView, "RuleGrid", "_rows", "ActionRef", "act2") != null);
            }

            // ---- 无规则的录入框：按钮隐藏 ----
            bool noRuleDrove = DriveModal(typeof(TriggerRuleEditDialog),
                () => _ = TriggerRuleEditDialog.Show(null, new TriggerRule
                {
                    ActionRef = "act3",
                    Kind = TriggerKind.timer,
                    Enabled = true,
                }),
                dialog =>
                {
                    var deleteBtn = DeleteButton(dialog)!;
                    Check("规则录入框：动作没有规则 → 删除按钮隐藏",
                        deleteBtn!.Visibility == Visibility.Collapsed, deleteBtn!.Visibility.ToString());
                    InvokePrivate(dialog, "Cancel_Click", dialog, new RoutedEventArgs());
                });
            Check("规则录入框：无规则动作路径驱动完成", noRuleDrove);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* 删不掉不影响结论 */ }
        }
    }

    // ============ 数据 / 视图辅助 ============

    private static int HotkeyCountOnDisk(string anchor, string actionId) =>
        (AppConfig.Load(anchor).Hotkeys ?? new HotkeyFile()).Groups
            .Sum(g => g.Bindings.Count(b => b.ActionId == actionId));

    private static int TriggerCountOnDisk(string anchor, string actionId) =>
        (AppConfig.Load(anchor).Triggers ?? new TriggersFile()).Rules
            .Count(r => r.ActionRef == actionId);

    private static int HotkeyCountLive(string actionId)
    {
        Type ops = Lt.GetType("LTools.Features.HotkeyOps", true)!;
        return (int)ops.GetMethod("CountForAction", Any)!.Invoke(null, new object?[] { actionId, null })!;
    }

    private static int TriggerCountLive(string actionId)
    {
        Type ops = Lt.GetType("LTools.Features.TriggerOps", true)!;
        return (int)ops.GetMethod("CountForAction", Any)!.Invoke(null, new object?[] { actionId, null })!;
    }

    private static object? FindRowBySource(object view, string gridName, string rowsField, string prop, string value)
    {
        if (Field(view, rowsField) is not IEnumerable rows) return null;
        foreach (object? row in rows)
        {
            object? source = row?.GetType().GetProperty("Source", Any)?.GetValue(row);
            object? actual = source?.GetType().GetProperty(prop, Any)?.GetValue(source);
            if (string.Equals(actual as string, value, StringComparison.Ordinal)) return row;
        }
        return null;
    }

    private static object? Field(object target, string name) =>
        target.GetType().GetField(name, Any)?.GetValue(target);

    private static Button DeleteButton(Window dialog) =>
        dialog.FindName("DeleteBtn") as Button ?? throw new InvalidOperationException("对话框缺少 DeleteBtn");

    private static bool IsDangerRed(Control control)
    {
        if (control.Foreground is not SolidColorBrush actual) return false;
        return Application.Current.TryFindResource("DangerBrush") is SolidColorBrush danger
               && actual.Color == danger.Color;
    }

    // ============ 模态驱动 ============

    private static bool DriveModal(Type dialogType, Action open, Action<Window> drive, int timeoutMs = 8000)
    {
        bool drove = false;
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);

        var driver = new DispatcherTimer(TimeSpan.FromMilliseconds(60), DispatcherPriority.Background,
            (_, _) => { }, Dispatcher.CurrentDispatcher);
        driver.Tick += (_, _) =>
        {
            Window? dialog = Application.Current.Windows.OfType<Window>()
                .FirstOrDefault(w => w.GetType() == dialogType && w.IsVisible);
            if (dialog == null)
            {
                if (DateTime.UtcNow > deadline) driver.Stop();
                return;
            }

            driver.Stop();
            drove = true;
            try
            {
                drive(dialog);
            }
            catch (Exception ex)
            {
                Check("驱动对话框未抛异常", false, ex.ToString());
                try { dialog.Close(); } catch { /* 已经关了 */ }
            }
        };

        driver.Start();
        try { open(); }
        catch (Exception ex)
        {
            Check("打开对话框未抛异常", false, ex.ToString());
        }
        while (!drove && DateTime.UtcNow < deadline) Pump(40);
        driver.Stop();

        Window? stray = Application.Current.Windows.OfType<Window>()
            .FirstOrDefault(w => w.GetType() == dialogType && w.IsVisible);
        if (stray != null)
        {
            try { stray.Close(); } catch { /* 已经关了 */ }
            Pump(80);
        }

        return drove && stray == null;
    }

    /// <summary>在录入框的删除点击里驱动第二层模态确认框：先挂监看再触发点击。</summary>
    private static bool DriveConfirm(Action clickDelete, Action<ConfirmDialog> inspect, int timeoutMs = 4000)
    {
        bool seen = false;
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);

        var guard = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Background,
            (_, _) => { }, Dispatcher.CurrentDispatcher);
        guard.Tick += (_, _) =>
        {
            ConfirmDialog? confirm = Application.Current.Windows.OfType<ConfirmDialog>()
                .FirstOrDefault(w => w.IsVisible);
            if (confirm == null)
            {
                if (DateTime.UtcNow > deadline) guard.Stop();
                return;
            }

            guard.Stop();
            seen = true;
            try
            {
                inspect(confirm);
            }
            catch (Exception ex)
            {
                Check("驱动确认框未抛异常", false, ex.ToString());
                try { confirm.Close(); } catch { /* 已经关了 */ }
            }
        };

        guard.Start();
        try { clickDelete(); }
        catch (Exception ex)
        {
            Check("触发删除未抛异常", false, ex.ToString());
        }
        while (!seen && DateTime.UtcNow < deadline) Pump(30);
        guard.Stop();
        return seen;
    }

    private static void InvokePrivate(object target, string name, params object?[] args) =>
        target.GetType().GetMethod(name, Any)!.Invoke(target, args);

    // ============ 子进程挡板 / Win32 ============

    private static void Host()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        var window = new Window
        {
            Title = "Dialog Chrome Blocker",
            WindowStyle = WindowStyle.None,
            Background = Brushes.MidnightBlue,
            Width = 1000,
            Height = 700,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ShowInTaskbar = false,
        };
        window.Show();

        Type front = Lt.GetType("LTools.Views.WindowFront", true)!;
        front.GetMethod("Bring", BindingFlags.Static | BindingFlags.Public)!
            .Invoke(null, new object?[] { window });

        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        Console.WriteLine($"READY {hwnd.ToInt64()} {GetForegroundWindow().ToInt64()}");
        Console.Out.Flush();
        app.Run(window);
    }

    private static void Pump(int ms)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(ms), DispatcherPriority.Background,
            (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
    }

    private static Point32 CenterOf(IntPtr hwnd)
    {
        GetWindowRect(hwnd, out WinRect rect);
        return new Point32 { X = (rect.Left + rect.Right) / 2, Y = (rect.Top + rect.Bottom) / 2 };
    }

    private static string ForegroundTitle()
    {
        IntPtr hwnd = GetForegroundWindow();
        var sb = new StringBuilder(256);
        GetWindowText(hwnd, sb, sb.Capacity);
        return $"{hwnd} 「{sb}」";
    }

    private static void Check(string what, bool ok, string? detail = null)
    {
        if (ok)
        {
            _pass++;
            Console.WriteLine("ok   " + what);
            return;
        }

        _fail++;
        Console.WriteLine($"FAIL {what}{(detail == null ? "" : " — " + detail)}");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point32
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out WinRect rect);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(Point32 point);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int count);
}
