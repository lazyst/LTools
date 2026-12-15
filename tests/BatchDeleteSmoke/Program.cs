using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LTools.Config;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Views;
using LTools.Views.Controls;

namespace BatchDeleteSmoke;

/// <summary>
/// 三页批量删除冒烟：动作管理 / 子动作库 / 暂存区。真开窗口、真弹确认框，
/// 临时数据根，不碰用户数据目录；截图与文字证据写到 %TEMP%\opencode\batch-delete\。
/// </summary>
internal static class Program
{
    private const BindingFlags Any =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    private static readonly Assembly Lt = typeof(PanelConfig).Assembly;
    private static readonly StringBuilder Log = new();
    private static int _pass, _fail;
    private static string _evidenceDir = "";

    [STAThread]
    private static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        _evidenceDir = Path.Combine(Path.GetTempPath(), "opencode", "batch-delete");
        Directory.CreateDirectory(_evidenceDir);

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/LTools;component/Themes/Modern.xaml", UriKind.Absolute),
        });

        string runId = Guid.NewGuid().ToString("N")[..8];
        string root = Path.Combine(_evidenceDir, "data-" + runId);
        string configPath = Path.Combine(root, "LTools.json");
        Directory.CreateDirectory(root);
        Note($"临时数据根：{root}");

        var configStore = Lt.GetType("LTools.Features.ConfigStore", true)!;
        var actionStore = Lt.GetType("LTools.Core.Storage.ActionStore", true)!;
        var drafts = Lt.GetType("LTools.Core.Ai.DraftStore", true)!;
        var subActions = Lt.GetType("LTools.Core.Actions.SubActionStore", true)!;
        var writes = Lt.GetType("LTools.Features.ActionWrites", true)!;

        string oldConfig = (string)configStore.GetProperty("ConfigPath")!.GetValue(null)!;
        string oldAnchor = (string)actionStore.GetProperty("Anchor")!.GetValue(null)!;
        IDisposable? draftScope = null;
        IDisposable? subScope = null;
        ConfigHelperWindow? settings = null;
        SuperPanelWindow? panel = null;

        try
        {
            SetStatic(actionStore, "Anchor", configPath);
            Call(configStore, "Initialize", configPath);
            draftScope = (IDisposable?)Call(drafts, "UseDirectoryForTests", Path.Combine(root, "staging"));
            subScope = (IDisposable?)Call(subActions, "UseDirectoryForTests", Path.Combine(root, "subactions"));

            Run(ref settings, ref panel, root, configPath, drafts, writes);
        }
        catch (Exception ex)
        {
            Check("没抛异常", false, ex.ToString());
            Note("异常：" + ex);
        }
        finally
        {
            try { settings?.Close(); } catch { /* 收尾 */ }
            try { panel?.Close(); } catch { /* 收尾 */ }
            try { draftScope?.Dispose(); } catch { /* 收尾 */ }
            try { subScope?.Dispose(); } catch { /* 收尾 */ }
            SetStatic(configStore, "ConfigPath", oldConfig);
            SetStatic(actionStore, "Anchor", oldAnchor);
            try { Directory.Delete(root, recursive: true); } catch { /* 临时目录 */ }
        }

        Console.WriteLine();
        Console.WriteLine($"通过 {_pass} 条 · 失败 {_fail} 条");
        Note($"结果：通过 {_pass} 条 · 失败 {_fail} 条");
        File.WriteAllText(Path.Combine(_evidenceDir, "evidence.log"), Log.ToString(), new UTF8Encoding(false));
        return _fail == 0 ? 0 : 1;
    }

    private static void Run(ref ConfigHelperWindow? settingsRef, ref SuperPanelWindow? panelRef,
        string root, string configPath, Type drafts, Type writes)
    {
        // ---- 夹具：3 个动作 / 3 个子动作 / 3 份暂存草稿 ----
        var actionIds = new List<string>();
        foreach (string name in new[] { "批量动作甲", "批量动作乙", "批量动作丙" })
        {
            var dto = new ActionDto
            {
                Name = name,
                Icon = "app",
                Program = new ActionProgram { Name = name, Icon = "app" },
            };
            object? added = Call(writes, "Add", dto, null);
            if (added is true) actionIds.Add(dto.Id);
        }
        Check(actionIds.Count == 3, "夹具：3 个动作已建好（实际 " + actionIds.Count + "）");

        foreach ((string id, string name) in new[]
                 {
                     ("batchsub-a", "批量子动作甲"),
                     ("batchsub-b", "批量子动作乙"),
                     ("batchsub-c", "批量子动作丙"),
                 })
        {
            SubActionStore.Save(new SubActionDef
            {
                Id = id,
                Name = name,
                Icon = "app",
                Steps = { Step.Of("ui.toast").WithText("text", name) },
            }, createNew: true);
        }
        Check(SubActionStore.LoadAll().Count == 3, "夹具：3 个子动作已建好");

        string stashA = CreateDraft(drafts, "批量草稿甲");
        string stashB = CreateDraft(drafts, "批量草稿乙");
        string stashKeep = CreateDraft(drafts, "留用草稿");

        // ---- 设置窗（真窗口）----
        var settings = new ConfigHelperWindow(configPath)
        {
            Width = 1240,
            Height = 820,
            Left = 30,
            Top = 30,
            ShowInTaskbar = false,
        };
        settingsRef = settings;
        settings.Show();
        Pump(180);
        settings.Activate();
        Pump(80);

        // ================= ① 动作管理 =================
        Note("—— 动作管理 ——");
        settings.NavigateTo("actions");
        Pump(120);
        settings.UpdateLayout();

        var actionList = (DataGrid)settings.FindName("ActionList")!;
        var aToggle = (Button)settings.FindName("ActionBatchToggleBtn")!;
        var aBar = (FrameworkElement)settings.FindName("ActionBatchBar")!;
        var aCount = (TextBlock)settings.FindName("ActionBatchCountText")!;
        var aAll = (Button)settings.FindName("ActionBatchAllBtn")!;
        var aDelete = (Button)settings.FindName("ActionBatchDeleteBtn")!;
        var aPickCol = actionList.Columns[0];
        var aTotal = (TextBlock)settings.FindName("ActionCountText")!;

        Check(actionList.Items.Count == 3, "动作管理：列表 3 行（实际 " + actionList.Items.Count + "）");
        Check(aBar.Visibility == Visibility.Collapsed && aPickCol.Visibility == Visibility.Collapsed,
            "动作管理：批量栏 / 勾选列默认收起");
        Check(!aDelete.IsEnabled, "动作管理：未进入批量管理时「批量删除」禁用");

        ClickButton(aToggle);
        Pump(40);
        Check((string)aToggle.Content == "完成", "动作管理：点「批量管理」变「完成」");
        Check(aBar.Visibility == Visibility.Visible && aPickCol.Visibility == Visibility.Visible,
            "动作管理：进入后露出批量栏与勾选列");
        Check(aCount.Text == "已选 0 项" && !aDelete.IsEnabled, "动作管理：刚进入已选 0 项、批量删除禁用");

        object? aRow0 = RowById(actionList, actionIds[0]);
        object? aRow1 = RowById(actionList, actionIds[1]);
        Check(aRow0 != null && aRow1 != null, "动作管理：两行夹具都在列表里");
        InvokePick(settings, "ActionPick_Click", aRow0!, true);
        InvokePick(settings, "ActionPick_Click", aRow1!, true);
        Pump(40);
        Check(aCount.Text == "已选 2 项" && aDelete.IsEnabled, "动作管理：勾两行已选 2 项，批量删除可用");
        Check(Get<bool>(aRow0!, "Selected") && Get<bool>(aRow1!, "Selected"),
            "动作管理：选中行标记为高亮");
        Capture(settings, "01-actions-selected.png");
        Note($"动作管理选中：{aCount.Text} / 按钮可用={aDelete.IsEnabled}");

        // 取消确认：不能删掉任何动作，选择保留。
        AutoConfirm("CancelBtn", "02-actions-confirm.png");
        ClickButton(aDelete);
        Pump(80);
        Check(actionList.Items.Count == 3 && RowById(actionList, actionIds[0]) != null
              && RowById(actionList, actionIds[1]) != null,
            "动作管理：取消确认后动作都还在");
        Check(aCount.Text == "已选 2 项" && aBar.Visibility == Visibility.Visible,
            "动作管理：取消确认后选择与批量态保留");
        Note("动作管理取消确认：动作数=" + actionList.Items.Count + "，仍选中 2 项");

        // 确认删除：删 2 剩 1，退出批量态，计数刷新。
        AutoConfirm("OkBtn", "03-actions-ok-confirm.png");
        ClickButton(aDelete);
        Pump(120);
        Check(actionList.Items.Count == 1 && RowById(actionList, actionIds[2]) != null,
            "动作管理：批量删除 2 项后只剩第 3 个");
        Check(aBar.Visibility == Visibility.Collapsed && (string)aToggle.Content == "批量管理"
              && aPickCol.Visibility == Visibility.Collapsed,
            "动作管理：删完退出批量管理");
        Check(aCount.Text == "已选 0 项" && !aDelete.IsEnabled, "动作管理：删完选择清空、按钮禁用");
        Check(aTotal.Text.Contains("共 1 个动作"), "动作管理：计数同步：" + aTotal.Text);
        var (aToastTitle, aToastMsg) = ReadToast();
        Check(aToastTitle.StartsWith("批量删除") && aToastMsg == "已删除 2 个动作",
            $"动作管理：提示「{aToastTitle} / {aToastMsg}」");
        CaptureToast("04-actions-toast.png");
        Capture(settings, "05-actions-after.png");
        Note($"动作管理删除后：列表={actionList.Items.Count}，{aTotal.Text}，提示={aToastTitle} / {aToastMsg}");

        // ================= ② 子动作库 =================
        Note("—— 子动作库 ——");
        settings.NavigateTo("subactions");
        Pump(180);
        settings.UpdateLayout();

        var subHost = (ContentControl)settings.FindName("Host_SubActions")!;
        var subView = (SubActionLibraryView)subHost.Content!;
        subView.Reload();
        Pump(80);
        var subList = (ListBox)subView.FindName("List")!;
        var sToggle = (Button)subView.FindName("BatchToggleButton")!;
        var sBar = (FrameworkElement)subView.FindName("BatchBar")!;
        var sCount = (TextBlock)subView.FindName("BatchCountText")!;
        var sAll = (Button)subView.FindName("BatchAllButton")!;
        var sDelete = (Button)subView.FindName("BatchDeleteButton")!;

        Check(subList.Items.Count == 3, "子动作库：列表 3 行（实际 " + subList.Items.Count + "）");
        Check(sBar.Visibility == Visibility.Collapsed && !sDelete.IsEnabled,
            "子动作库：批量栏默认收起、批量删除禁用");
        ClickButton(sToggle);
        Pump(40);
        Check((string)sToggle.Content == "完成" && sBar.Visibility == Visibility.Visible,
            "子动作库：进入批量管理");
        Check(sCount.Text == "已选 0 项" && !sDelete.IsEnabled, "子动作库：刚进入已选 0 项");

        // 全选当前列表 / 取消全选。
        ClickButton(sAll);
        Pump(30);
        Check(sCount.Text == "已选 3 项" && (string)sAll.Content == "取消全选",
            "子动作库：全选当前列表 = 3 项，按钮变「取消全选」");
        ClickButton(sAll);
        Pump(30);
        Check(sCount.Text == "已选 0 项" && (string)sAll.Content == "全选当前列表",
            "子动作库：再点一次取消全选");
        Note("子动作库全选 / 取消全选：3 → 0");

        object? sRowA = RowById(subList, "batchsub-a");
        object? sRowB = RowById(subList, "batchsub-b");
        Check(sRowA != null && sRowB != null, "子动作库：两行夹具都在列表里");
        InvokeRowClick(subView, sRowA!);
        InvokeRowClick(subView, sRowB!);
        Pump(40);
        Check(sCount.Text == "已选 2 项" && sDelete.IsEnabled, "子动作库：整行点两下已选 2 项，批量删除可用");
        Check(Get<bool>(sRowA!, "Selected") && Get<bool>(sRowB!, "Selected")
              && Get<Visibility>(sRowA!, "PickVisibility") == Visibility.Visible,
            "子动作库：选中行高亮 + 行首勾选框露出");
        Capture(settings, "06-subactions-selected.png");
        Note($"子动作库选中：{sCount.Text} / 按钮可用={sDelete.IsEnabled}");

        AutoConfirm("CancelBtn", "07-subactions-confirm.png");
        ClickButton(sDelete);
        Pump(80);
        Check(SubActionStore.LoadAll().Count == 3, "子动作库：取消确认后 3 个子动作都还在");
        Check(sCount.Text == "已选 2 项" && sBar.Visibility == Visibility.Visible,
            "子动作库：取消确认后选择与批量态保留");
        Note("子动作库取消确认：子动作数=" + SubActionStore.LoadAll().Count + "，仍选中 2 项");

        // Delete 键触发确认删除。
        AutoConfirm("OkBtn", "08-subactions-ok-confirm.png");
        Keyboard.ClearFocus();
        var source = PresentationSource.FromVisual(settings);
        var keyArgs = new KeyEventArgs(Keyboard.PrimaryDevice, source!, Environment.TickCount, Key.Delete)
        {
            RoutedEvent = UIElement.PreviewKeyDownEvent,
        };
        subList.RaiseEvent(keyArgs);
        Pump(120);
        Check(SubActionStore.LoadAll().Count == 1 && SubActionStore.Load("batchsub-c") != null,
            "子动作库：Delete 键确认后删 2 剩 1");
        Check(subList.Items.Count == 1 && sBar.Visibility == Visibility.Collapsed
              && (string)sToggle.Content == "批量管理" && sCount.Text == "已选 0 项",
            "子动作库：删完退出批量态、选择清空、列表刷新");
        var (sToastTitle, sToastMsg) = ReadToast();
        Check(sToastTitle.StartsWith("批量删除") && sToastMsg == "已删除 2 个子动作",
            $"子动作库：提示「{sToastTitle} / {sToastMsg}」");
        Capture(settings, "09-subactions-after.png");
        Note($"子动作库删除后：列表={subList.Items.Count}，剩余={SubActionStore.LoadAll().Count}，提示={sToastTitle} / {sToastMsg}");

        // ================= ③ 暂存区 =================
        Note("—— 暂存区 ——");
        settings.NavigateTo("stash");
        Pump(180);
        settings.UpdateLayout();

        var stashHost = (ContentControl)settings.FindName("Host_Stash")!;
        var stashView = (StashSettingsView)stashHost.Content!;
        stashView.Reload(force: true);
        Pump(80);
        var stashGrid = (DataGrid)stashView.FindName("DraftList")!;
        var tToggle = (Button)stashView.FindName("BatchToggleButton")!;
        var tBar = (FrameworkElement)stashView.FindName("BatchBar")!;
        var tCount = (TextBlock)stashView.FindName("BatchCountText")!;
        var tAll = (Button)stashView.FindName("BatchAllButton")!;
        var tDelete = (Button)stashView.FindName("BatchDeleteButton")!;
        var tTotal = (TextBlock)stashView.FindName("CountText")!;

        Check(stashGrid.Columns.Count == 7 && stashGrid.Columns[0].Visibility == Visibility.Collapsed,
            "暂存区：列表 7 列、勾选列默认收起");
        Check(stashGrid.Items.Count == 3, "暂存区：列表 3 份草稿（实际 " + stashGrid.Items.Count + "）");

        // 面板（超级面板窗口）先建出来：验证暂存卡片与左栏计数同步。
        var panelWinType = Lt.GetType("LTools.Views.SuperPanelWindow", true)!;
        var panel = (SuperPanelWindow)Activator.CreateInstance(panelWinType,
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null,
            new object?[] { null, 0, 0 }, null)!;
        panelRef = panel;
        panel.ShowInTaskbar = false;
        panel.Show();
        Pump(160);
        var stashPane = (StashPane)panel.FindName("StashView")!;
        var navStash = (Button)panel.FindName("NavStashBtn")!;
        CallInstance(stashPane, "Reload", true);
        Pump(40);
        int panelBefore = Get<int>(stashPane, "Count");
        string railBefore = AutomationProperties.GetHelpText(navStash);
        Check(panelBefore == 3 && railBefore == "3 份草稿",
            $"面板暂存卡片 / 左栏同步（删前）：卡片数={panelBefore}，左栏={railBefore}");
        Note($"面板删前：暂存卡片数={panelBefore}，左栏提示={railBefore}");

        ClickButton(tToggle);
        Pump(40);
        Check((string)tToggle.Content == "完成" && tBar.Visibility == Visibility.Visible
              && stashGrid.Columns[0].Visibility == Visibility.Visible,
            "暂存区：进入批量管理后露出批量栏与勾选列");
        Check(tCount.Text == "已选 0 项" && !tDelete.IsEnabled, "暂存区：刚进入已选 0 项");

        ClickButton(tAll);
        Pump(30);
        Check(tCount.Text == "已选 3 项" && (string)tAll.Content == "取消全选",
            "暂存区：全选当前列表 = 3 项，按钮变「取消全选」");
        ClickButton(tAll);
        Pump(30);
        Check(tCount.Text == "已选 0 项" && (string)tAll.Content == "全选当前列表",
            "暂存区：再点一次取消全选");
        Note("暂存区全选 / 取消全选：3 → 0");

        object? tRowA = RowById(stashGrid, stashA);
        object? tRowB = RowById(stashGrid, stashB);
        Check(tRowA != null && tRowB != null, "暂存区：两份夹具草稿都在列表里");
        InvokePick(stashView, "StashPick_Click", tRowA!, true);
        InvokePick(stashView, "StashPick_Click", tRowB!, true);
        Pump(40);
        Check(tCount.Text == "已选 2 项" && tDelete.IsEnabled, "暂存区：勾两行已选 2 项，批量删除可用");
        Check(Get<bool>(tRowA!, "Selected") && Get<bool>(tRowB!, "Selected"),
            "暂存区：选中行标记为高亮");
        Capture(settings, "10-stash-selected.png");
        Note($"暂存区选中：{tCount.Text} / 按钮可用={tDelete.IsEnabled}");

        AutoConfirm("CancelBtn", "11-stash-confirm.png");
        ClickButton(tDelete);
        Pump(80);
        Check(RowById(stashGrid, stashA) != null && RowById(stashGrid, stashB) != null
              && Directory.Exists(Path.Combine(root, "staging", stashA))
              && Directory.Exists(Path.Combine(root, "staging", stashB)),
            "暂存区：取消确认后两份草稿（列表与磁盘）都还在");
        Check(tCount.Text == "已选 2 项" && tBar.Visibility == Visibility.Visible,
            "暂存区：取消确认后选择与批量态保留");
        Note("暂存区取消确认：列表仍 3 份、磁盘仍在，仍选中 2 项");

        int stashBefore = stashGrid.Items.Count;
        AutoConfirm("OkBtn", "12-stash-ok-confirm.png");
        ClickButton(tDelete);
        Pump(120);
        Check(RowById(stashGrid, stashA) == null && RowById(stashGrid, stashB) == null
              && RowById(stashGrid, stashKeep) != null,
            "暂存区：批量删除 2 份后列表只剩留用草稿");
        Check(!Directory.Exists(Path.Combine(root, "staging", stashA))
              && !Directory.Exists(Path.Combine(root, "staging", stashB))
              && Directory.Exists(Path.Combine(root, "staging", stashKeep)),
            "暂存区：两份草稿目录从磁盘删掉，留用草稿还在");
        Check(tBar.Visibility == Visibility.Collapsed && (string)tToggle.Content == "批量管理"
              && tCount.Text == "已选 0 项" && !tDelete.IsEnabled,
            "暂存区：删完退出批量管理、选择清空");
        Check(tTotal.Text.Contains($"共 {stashBefore - 2} 份草稿"), "暂存区：列表计数同步：" + tTotal.Text);
        var (tToastTitle, tToastMsg) = ReadToast();
        Check(tToastTitle.StartsWith("批量删除") && tToastMsg == "已删除 2 份草稿",
            $"暂存区：提示「{tToastTitle} / {tToastMsg}」");
        CaptureToast("13-stash-toast.png");
        Capture(settings, "14-stash-after.png");
        Note($"暂存区删除后：列表={stashGrid.Items.Count}，{tTotal.Text}，提示={tToastTitle} / {tToastMsg}");

        // 面板同步：动作页上的超级面板调 RefreshFromConfig，暂存卡片与左栏计数一起刷新。
        CallInstance(panel, "RefreshFromConfig");
        Pump(60);
        CallInstance(stashPane, "Reload", true);
        Pump(40);
        int panelAfter = Get<int>(stashPane, "Count");
        string railAfter = AutomationProperties.GetHelpText(navStash);
        var actionGrid = (Panel)stashPane.FindName("ActionGrid")!;
        var subGrid = (Panel)stashPane.FindName("SubGrid")!;
        int cardCount = actionGrid.Children.Count + subGrid.Children.Count;
        Check(panelAfter == 1 && railAfter == "1 份草稿" && cardCount == 1,
            $"面板暂存卡片 / 左栏同步（删后）：卡片数={cardCount}，Count={panelAfter}，左栏={railAfter}");
        Note($"面板删后：暂存卡片数={cardCount}，Count={panelAfter}，左栏提示={railAfter}");

        // ---- 部分失败：选中的子动作草稿被未选中的调用方草稿引用 ----
        Note("—— 暂存区 · 部分失败 ——");
        string subDraft = CreateSubActionDraft(drafts, "被引用子动作草稿");
        string caller = CreateDraft(drafts, "调用方草稿");
        var callerProgram = new ActionProgram { Name = "调用方草稿" };
        callerProgram.Steps.Add(Step.Of("sub.run").WithText("subAction", subDraft));
        Call(drafts, "WriteProgram", caller, callerProgram, null);
        string normalDraft = CreateDraft(drafts, "部分成功草稿");

        stashView.Reload(force: true);
        Pump(60);
        Check(stashGrid.Items.Count == 4, "暂存区部分失败夹具：4 份草稿（实际 " + stashGrid.Items.Count + "）");
        ClickButton(tToggle);
        Pump(30);
        object? subRow = RowById(stashGrid, subDraft);
        object? normalRow = RowById(stashGrid, normalDraft);
        Check(subRow != null && normalRow != null, "暂存区部分失败：被引用子动作与普通草稿都在列表里");
        InvokePick(stashView, "StashPick_Click", subRow!, true);
        InvokePick(stashView, "StashPick_Click", normalRow!, true);
        Pump(40);
        Check(tCount.Text == "已选 2 项", "暂存区部分失败：已选 2 项");

        AutoConfirm("OkBtn", "15-stash-partial-confirm.png");
        ClickButton(tDelete);
        Pump(150);
        Check(RowById(stashGrid, normalDraft) == null
              && !Directory.Exists(Path.Combine(root, "staging", normalDraft)),
            "暂存区部分失败：可删的普通草稿已删掉");
        Check(RowById(stashGrid, subDraft) != null
              && Directory.Exists(Path.Combine(root, "staging", subDraft))
              && RowById(stashGrid, caller) != null,
            "暂存区部分失败：被引用的子动作草稿与调用方都还在");
        Check(tBar.Visibility == Visibility.Collapsed && (string)tToggle.Content == "批量管理",
            "暂存区部分失败：删完退出批量管理");
        Check(tTotal.Text.Contains("共 3 份草稿"), "暂存区部分失败：计数同步：" + tTotal.Text);
        var (pToastTitle, pToastMsg) = ReadToast();
        Check(pToastTitle.StartsWith("批量删除") && pToastMsg.Contains("成功 1 项，失败 1 项")
              && pToastMsg.Contains("被引用子动作草稿") && pToastMsg.Contains("调用方草稿"),
            $"暂存区部分失败：提示写明成功 / 失败与原因「{pToastMsg.Replace("\n", " / ")}」");
        CaptureToast("16-stash-partial-toast.png");
        Capture(settings, "17-stash-partial-after.png");
        Note($"暂存区部分失败结果：{pToastTitle} / {pToastMsg.Replace("\n", " | ")}");

        CallInstance(panel, "RefreshFromConfig");
        Pump(50);
        CallInstance(stashPane, "Reload", true);
        Pump(40);
        int panelPartial = Get<int>(stashPane, "Count");
        string railPartial = AutomationProperties.GetHelpText(navStash);
        Check(panelPartial == 3 && railPartial == "3 份草稿",
            $"面板暂存卡片 / 左栏同步（部分失败后）：Count={panelPartial}，左栏={railPartial}");
        Note($"面板部分失败后：Count={panelPartial}，左栏提示={railPartial}");
    }

    private static string CreateDraft(Type drafts, string title)
    {
        object meta = Call(drafts, "Create", title, null, null, "user")!;
        string id = Get<string>(meta, "Id");
        string programPath = (string)Call(drafts, "ProgramPath", id)!;
        File.WriteAllText(programPath,
            "{\"name\":\"" + title + "\",\"icon\":\"app\",\"steps\":[{\"unit\":\"ui.toast\",\"in\":{\"text\":\"hi\"}}]}",
            new UTF8Encoding(false));
        return id;
    }

    private static string CreateSubActionDraft(Type drafts, string title)
    {
        object meta = Call(drafts, "CreateSubAction", title, null, null, "user")!;
        return Get<string>(meta, "Id");
    }

    private static void InvokePick(object view, string methodName, object row, bool on)
    {
        var method = view.GetType().GetMethod(methodName, Any)
                     ?? throw new InvalidOperationException("没找到 " + methodName);
        var box = new CheckBox { DataContext = row, IsChecked = on };
        method.Invoke(view, new object?[] { box, new RoutedEventArgs() });
    }

    private static void InvokeRowClick(SubActionLibraryView view, object row)
    {
        var method = view.GetType().GetMethod("Row_Click", Any)
                     ?? throw new InvalidOperationException("没找到 SubActionLibraryView.Row_Click");
        var button = new Button { DataContext = row };
        method.Invoke(view, new object?[] { button, new RoutedEventArgs() });
    }

    private static object? RowById(ItemsControl list, string id) =>
        list.Items.Cast<object>().FirstOrDefault(r =>
            string.Equals(r.GetType().GetProperty("Id", Any)?.GetValue(r) as string, id, StringComparison.Ordinal));

    private static void ClickButton(Button button) =>
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void AutoConfirm(string buttonName, string? shotName)
    {
        DispatcherTimer? timer = null;
        timer = new DispatcherTimer(TimeSpan.FromMilliseconds(60), DispatcherPriority.Send, (_, _) =>
        {
            Window? dialog = Application.Current.Windows.OfType<Window>()
                .FirstOrDefault(w => w.GetType().Name == "ConfirmDialog" && w.IsVisible);
            if (dialog == null) return;
            timer!.Stop();
            if (shotName != null)
            {
                try { CaptureWindow(dialog, shotName); }
                catch (Exception ex) { Note($"截确认框失败（{shotName}）：{ex.Message}"); }
            }
            var target = dialog.FindName(buttonName) as Button;
            target?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }, Dispatcher.CurrentDispatcher);
        timer.Start();
    }

    private static (string Title, string Message) ReadToast()
    {
        for (int i = 0; i < 20; i++)
        {
            Window? toast = Application.Current.Windows.OfType<Window>()
                .FirstOrDefault(w => w.GetType().Name == "ToastWindow" && w.IsVisible);
            if (toast != null)
            {
                string title = (toast.FindName("TitleText") as TextBlock)?.Text ?? "";
                string msg = (toast.FindName("MessageText") as TextBlock)?.Text ?? "";
                return (title, msg);
            }
            Pump(30);
        }
        return ("", "");
    }

    private static void CaptureToast(string shotName)
    {
        Window? toast = Application.Current.Windows.OfType<Window>()
            .FirstOrDefault(w => w.GetType().Name == "ToastWindow" && w.IsVisible);
        if (toast == null) return;
        try { CaptureWindow(toast, shotName); }
        catch (Exception ex) { Note($"截提示卡片失败（{shotName}）：{ex.Message}"); }
    }

    private static void Capture(Window window, string shotName)
    {
        window.UpdateLayout();
        Pump(30);
        if (window.Content is FrameworkElement root)
            CaptureElement(root, shotName, window);
    }

    private static void CaptureWindow(Window window, string shotName)
    {
        window.UpdateLayout();
        if (window.Content is FrameworkElement root)
            CaptureElement(root, shotName, window);
    }

    private static void CaptureElement(FrameworkElement root, string shotName, Window window)
    {
        double width = root.ActualWidth > 0 ? root.ActualWidth : window.ActualWidth;
        double height = root.ActualHeight > 0 ? root.ActualHeight : window.ActualHeight;
        if (width < 1 || height < 1) return;
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(width), (int)Math.Ceiling(height),
            96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        string path = Path.Combine(_evidenceDir, shotName);
        using (FileStream fs = File.Create(path)) encoder.Save(fs);
        Note($"截图：{shotName}（{bitmap.PixelWidth}x{bitmap.PixelHeight}）");
    }

    private static void Pump(int ms = 60)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(Math.Max(1, ms)), DispatcherPriority.Background,
            (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
    }

    private static object? CallInstance(object target, string name, params object?[] args)
    {
        Type type = target.GetType();
        var methods = type.GetMethods(Any).Where(m => m.Name == name).ToList();
        var method = methods.FirstOrDefault(m => m.GetParameters().Length == args.Length)
                     ?? throw new InvalidOperationException($"{type.Name}.{name} 没有 {args.Length} 个参数的版本");
        return method.Invoke(target, args);
    }

    private static object? Call(Type type, string name, params object?[] args)
    {
        var methods = type.GetMethods(Any).Where(m => m.Name == name).ToList();
        var method = methods.FirstOrDefault(m => m.GetParameters().Length == args.Length)
                     ?? throw new InvalidOperationException($"{type.Name}.{name} 没有 {args.Length} 个参数的版本");
        return method.Invoke(null, args);
    }

    private static T Get<T>(object target, string property)
    {
        bool isStatic = target is Type;
        Type type = isStatic ? (Type)target : target.GetType();
        return (T)type.GetProperty(property, Any)!.GetValue(isStatic ? null : target)!;
    }

    private static void SetStatic(Type type, string property, object? value) =>
        type.GetProperty(property, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!
            .SetValue(null, value);

    private static void Note(string text)
    {
        string line = $"[{DateTime.Now:HH:mm:ss}] {text}";
        Log.AppendLine(line);
        Console.WriteLine(line);
    }

    private static void Check(bool ok, string name) => Check(name, ok);

    private static void Check(string name, bool ok, string? detail = null)
    {
        if (ok) _pass++;
        else _fail++;
        string line = (ok ? "[PASS] " : "[FAIL] ") + name + (ok || detail == null ? "" : "：" + detail);
        Console.WriteLine(line);
        Log.AppendLine(line);
    }
}
