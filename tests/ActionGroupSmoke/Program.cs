using System.Collections;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LTools.Config;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Views;
using LTools.Views.Controls;

namespace ActionGroupSmoke;

/// <summary>动作组真窗口冒烟：管理页全流程 + 场景联动 + 窄窗可用。</summary>
internal static class Program
{
    private const BindingFlags Any =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    private const uint LeftDown = 0x0002;
    private const uint LeftUp = 0x0004;
    private static readonly Assembly Lt = typeof(PanelConfig).Assembly;
    private static int _pass, _fail;
    private static Window? _win;

    [STAThread]
    private static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        string root = Path.Combine(Path.GetTempPath(), "ltools-actiongroups-smoke-" + Guid.NewGuid().ToString("N")[..8]);
        string configPath = Path.Combine(root, "LTools.json");

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/LTools;component/Themes/Modern.xaml", UriKind.Absolute),
        });

        try
        {
            Directory.CreateDirectory(root);
            Type configStore = Lt.GetType("LTools.Features.ConfigStore", true)!;
            Type panelLibrary = Lt.GetType("LTools.Features.Panel.PanelLibrary", true)!;
            Type actionStore = Lt.GetType("LTools.Core.Storage.ActionStore", true)!;
            Type actionOps = Lt.GetType("LTools.Features.ActionGroups.ActionGroupOps", true)!;
            Type actionGroupStore = Lt.GetType("LTools.Config.ActionGroupStore", true)!;
            Type referenceIndex = Lt.GetType("LTools.Features.ActionReferenceIndex", true)!;

            Call(configStore, "Initialize", configPath);
            SetStatic(actionStore, "Anchor", configPath);

            var actions = new List<ActionDto>();
            foreach (string name in new[] { "区域截图", "贴图到屏幕", "屏幕取色", "复制文本", "删除动作甲", "删除动作乙" })
            {
                var action = new ActionDto
                {
                    Name = name, Icon = "app",
                    Program = new ActionProgram
                    {
                        Name = name, Icon = "app",
                        AllowMultipleInstances = name == "贴图到屏幕",
                    },
                };
                Call(configStore, "AddAction", action);
                actions.Add(action);
            }
            Call(configStore, "Save");

            // 面板目标：全局「默认」有「开始」，上下文通用有「通用」
            var panel = (PanelConfig)(Get(panelLibrary, "Current") ?? throw new InvalidOperationException());
            panel.Global.Scenes.Clear();
            panel.Context.Scenes.Clear();
            panel.Context.Common.Clear();
            var defaultScene = new PanelSceneDto
            {
                Id = "scene-default", Name = "默认", Icon = "app",
                Groups = { new PanelGroupDto { Id = "pg-start", Name = "开始", Actions = new List<string> { actions[0].Id } } },
            };
            panel.Global.Scenes.Add(defaultScene);
            panel.Global.ActiveSceneId = defaultScene.Id;
            panel.Context.Common.Add(new PanelGroupDto
            {
                Id = "pg-common", Name = "通用", Actions = new List<string> { actions[4].Id },
            });
            Call(panelLibrary, "Save");

            var view = new ActionGroupView();
            _win = new Window
            {
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Topmost = true,
                Left = 60,
                Top = 60,
                Width = 780,
                Height = 600,
                Background = Brushes.White,
                Content = view,
            };
            _win.Show();
            _win.Activate();
            Pump(_win, 200);
            view.Reload();
            _win.UpdateLayout();
            Pump(_win, 150);

            Button Btn(string name) => (Button)view.FindName(name)!;
            TextBlock Text(string name) => (TextBlock)view.FindName(name)!;
            StackPanel GroupList = (StackPanel)view.FindName("GroupList")!;
            StackPanel MemberList = (StackPanel)view.FindName("MemberList")!;
            TextBox SearchBox = (TextBox)view.FindName("SearchBox")!;
            TextBox DescriptionBox = (TextBox)view.FindName("DescriptionBox")!;
            TextBlock StatusText = Text("StatusText");
            TextBlock EmptyStateText = Text("EmptyStateText");

            static List<Border> Rows(StackPanel list) =>
                list.Children.OfType<Border>().Where(b => b.Tag is string s && s.Length > 0).ToList();

            ActionGroupFile ReadFile() => (ActionGroupFile)Call(actionGroupStore, "Read", configPath)!;
            void ModifyFile(Action<ActionGroupFile> change) => Call(actionGroupStore, "Modify", configPath, change);
            bool ActionExists(string id) =>
                ((IEnumerable<ActionDto>)GetStatic(Lt.GetType("LTools.Features.ActionRegistry", true)!, "All")!)
                    .Any(a => a.Id == id);

            // ============ 空状态 ============
            Check("初始空状态可见", ((FrameworkElement)view.FindName("EmptyState")!).Visibility == Visibility.Visible);
            Check("空状态文案", EmptyStateText.Text.Contains("还没有动作组", StringComparison.Ordinal), EmptyStateText.Text);

            // ============ 新建（空名校验 → 合法名） ============
            int dialogState = 0;
            string? seenEmptyError = null;
            DriveModal(() => Click(Btn("NewGroupButton")), dlg =>
            {
                if (dlg.GetType().Name != "InputDialog") return;
                var box = (TextBox)dlg.FindName("ValueBox")!;
                var ok = (Button)dlg.FindName("OkBtn")!;
                var err = (TextBlock)dlg.FindName("ErrorText")!;
                if (dialogState == 0)
                {
                    box.Text = "   ";
                    Click(ok);
                    dialogState = 1;
                }
                else if (dialogState == 1)
                {
                    seenEmptyError = err.Visibility == Visibility.Visible ? err.Text : "";
                    box.Text = "截图工具";
                    Click(ok);
                    dialogState = 2;
                }
            });
            Check("新建：空名称弹窗内提示并留在对话框", seenEmptyError == "动作组名称不能为空。", seenEmptyError ?? "(未看到)");
            Check("新建：确定后出现 1 个动作组并选中", ReadFile().Groups.Count == 1 && Rows(GroupList).Count == 1
                && Text("GroupNameText").Text == "截图工具" && Rows(GroupList)[0].Background == Application.Current.TryFindResource("SelectedBgBrush"));
            Check("新建：动作组文件已落盘", File.Exists(Path.Combine(root, "configs", "actiongroups.json")));

            // ============ 重名校验：取消关闭 / 改唯一名提交 / 清空 × / 右上角 × / Esc ============
            dialogState = 0;
            string? seenDup = null;
            bool cancelClosed = false;
            DriveModal(() => Click(Btn("NewGroupButton")), dlg =>
            {
                if (dlg.GetType().Name != "InputDialog") return;
                var box = (TextBox)dlg.FindName("ValueBox")!;
                var ok = (Button)dlg.FindName("OkBtn")!;
                var err = (TextBlock)dlg.FindName("ErrorText")!;
                if (dialogState == 0)
                {
                    box.Text = " 截图工具 ";
                    Click(ok);
                    dialogState = 1;
                }
                else if (dialogState == 1)
                {
                    seenDup = err.Visibility == Visibility.Visible ? err.Text : "";
                    Click((Button)dlg.FindName("CancelBtn")!);
                    dialogState = 2;
                }
            });
            cancelClosed = ReadFile().Groups.Count == 1;
            Check("重名校验：忽略前后空格提示已有同名动作组", seenDup == "已有同名动作组。", seenDup ?? "(未看到)");
            Check("重名校验：确定后错误提示保留、取消可关闭弹窗且零写入", cancelClosed);

            // 重名 → 改唯一名称 → 成功创建并关闭（焦点不被错误状态锁死）
            dialogState = 0;
            bool dupFocused = false;
            string? newAfterDup = null;
            DriveModal(() => Click(Btn("NewGroupButton")), dlg =>
            {
                if (dlg.GetType().Name != "InputDialog") return;
                var box = (TextBox)dlg.FindName("ValueBox")!;
                var ok = (Button)dlg.FindName("OkBtn")!;
                var err = (TextBlock)dlg.FindName("ErrorText")!;
                if (dialogState == 0)
                {
                    box.Text = "截图工具";
                    Click(ok);
                    dialogState = 1;
                }
                else if (dialogState == 1)
                {
                    dupFocused = box.IsKeyboardFocusWithin && err.Visibility == Visibility.Visible;
                    box.Text = "第二组";
                    Click(ok);
                    dialogState = 2;
                }
            });
            newAfterDup = ReadFile().Groups.FirstOrDefault(g => g.Name == "第二组")?.Id;
            Check("重名校验：错误后输入框仍聚焦可继续编辑", dupFocused);
            Check("重名校验：改名后提交成功并关闭", newAfterDup != null && ReadFile().Groups.Count == 2
                && Text("GroupNameText").Text == "第二组");

            // 输入框清除 × → 空名称错误 → 右上角 × 关闭（零写入）
            dialogState = 0;
            string? seenEmptyAfterClear = null;
            bool clearHidden = false;
            DriveModal(() => Click(Btn("NewGroupButton")), dlg =>
            {
                if (dlg.GetType().Name != "InputDialog") return;
                var box = (VariableTextBox)dlg.FindName("ValueBox")!;
                var ok = (Button)dlg.FindName("OkBtn")!;
                var err = (TextBlock)dlg.FindName("ErrorText")!;
                if (dialogState == 0)
                {
                    box.Text = "临时输入";
                    box.ApplyTemplate();
                    var clear = (Button?)box.Template.FindName("PART_ClearButton", box);
                    clear?.Command?.Execute(clear.CommandParameter);
                    clearHidden = box.Text.Length == 0
                                  && clear?.Visibility != Visibility.Visible;
                    Click(ok);
                    dialogState = 1;
                }
                else if (dialogState == 1)
                {
                    seenEmptyAfterClear = err.Visibility == Visibility.Visible ? err.Text : "";
                    TitleBar? titleBar = Descendants<TitleBar>(dlg).FirstOrDefault();
                    Button? close = titleBar?.FindName("CloseButton") as Button;
                    if (close != null) Click(close);
                    else dlg.Close();
                    dialogState = 2;
                }
            });
            Check("输入框清除 ×：清空文本并隐藏清除按钮", clearHidden);
            Check("空名称校验：清空后提交提示不能为空", seenEmptyAfterClear == "动作组名称不能为空。", seenEmptyAfterClear ?? "(未看到)");
            Check("右上角 ×：弹窗关闭且不写盘", ReadFile().Groups.Count == 2);

            // Esc 关闭：不写盘
            dialogState = 0;
            bool escClosed = false;
            DriveModal(() => Click(Btn("NewGroupButton")), dlg =>
            {
                if (dlg.GetType().Name != "InputDialog") return;
                var box = (TextBox)dlg.FindName("ValueBox")!;
                if (dialogState == 0)
                {
                    box.Text = "不保存的组";
                    dlg.Activate();
                    keybd_event(0x1B, 0, 0, UIntPtr.Zero);
                    keybd_event(0x1B, 0, 2, UIntPtr.Zero);
                    dialogState = 1;
                }
                else if (dialogState > 0 && dialogState < 5)
                {
                    dialogState++;
                    if (dialogState >= 5)
                    {
                        dlg.Close();
                    }
                }
            });
            escClosed = ReadFile().Groups.Count == 2;
            Check("Esc：弹窗可关闭且不写盘", escClosed && dialogState < 5, $"state={dialogState}");

            // 清理测试用第二组，选中回「截图工具」
            ModifyFile(f => f.Groups.RemoveAll(g => g.Name == "第二组"));
            view.Reload();
            _win.UpdateLayout();
            Pump(_win, 120);
            Click(Rows(GroupList).First(r => TextOfRow(r) == "截图工具"));
            Pump(_win, 100);

            // ============ 改名 ============
            dialogState = 0;
            DriveModal(() => Click(Btn("RenameGroupButton")), dlg =>
            {
                if (dlg.GetType().Name != "InputDialog" || dialogState > 0) return;
                var box = (TextBox)dlg.FindName("ValueBox")!;
                box.Text = "截图演示";
                Click((Button)dlg.FindName("OkBtn")!);
                dialogState = 1;
            });
            Check("改名：标题与磁盘同步", Text("GroupNameText").Text == "截图演示" && ReadFile().Groups[0].Name == "截图演示");

            // ============ 说明保存 ============
            DescriptionBox.Text = " 日常截图、标注与贴图用到的动作 ";
            DescriptionBox.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            Pump(_win, 120);
            Check("说明：失焦保存并 trim", ReadFile().Groups[0].Description == "日常截图、标注与贴图用到的动作",
                ReadFile().Groups[0].Description);
            Check("说明：状态行提示已保存", StatusText.Text == "说明已保存", StatusText.Text);

            // ============ 添加动作（多选，按勾选顺序） ============
            DriveModal(() => Click(Btn("AddActionButton")), dlg =>
            {
                if (dlg.GetType().Name != "ActionPoolPicker") return;
                PickActions(dlg, new[] { "贴图到屏幕", "区域截图" });
                Click((Button)dlg.FindName("OkButton")!);
            });
            string groupId = ReadFile().Groups[0].Id;
            string[] actionIds = ReadFile().Groups[0].ActionIds.ToArray();
            Check("加成员：多选按勾选顺序加入", actionIds.Length == 2
                && actionIds[0] == actions[1].Id && actionIds[1] == actions[0].Id,
                string.Join(",", actionIds));
            Check("加成员：列表显示 2 行", Rows(MemberList).Count == 2);
            Check("加成员：动作库本体没有复制", ((IEnumerable<ActionDto>)GetStatic(Lt.GetType("LTools.Features.ActionRegistry", true)!, "All")!).Count() == 6);

            // 已在本组的动作在选择器里标记并不重复选中
            bool sawAlready = false, toggleIgnored = false;
            DriveModal(() => Click(Btn("AddActionButton")), dlg =>
            {
                if (dlg.GetType().Name != "ActionPoolPicker") return;
                List<object> rows = PickerRows(dlg);
                object? existing = rows.FirstOrDefault(r => RowName(r) == "区域截图");
                if (existing != null)
                {
                    sawAlready = (string?)GetProp(existing, "RightText") == "已在本组"
                                 && (bool)(GetProp(existing, "Already") ?? false);
                    Invoke(dlg, "TogglePick", existing);
                    toggleIgnored = (int)(GetProp(dlg, "PickedIds") is ICollection c ? c.Count : -1) == 0;
                }
                dlg.Close();
            });
            Check("加成员：选择器标注「已在本组」", sawAlready);
            Check("加成员：已在本组的动作不可重复勾选", toggleIgnored);

            // 引用位置索引：动作管理「引用位置」包含动作组
            Call(referenceIndex, "Invalidate");
            var labels = (IReadOnlyDictionary<string, string>)Call(referenceIndex, "DescribeAll")!;
            Check("引用位置：动作管理显示「动作组 · 截图演示」",
                labels.TryGetValue(actions[0].Id, out string? refLabel) && refLabel.Contains("动作组 · 截图演示", StringComparison.Ordinal),
                refLabel ?? "(无)");
            var options = (IEnumerable<object>)Call(referenceIndex, "Options")!;
            Check("引用位置：筛选下拉含动作组选项",
                options.Any(o => (string?)GetProp(o, "Label") == "动作组 · 截图演示"));

            // ============ 多选移除（Ctrl 点两行） ============
            var memberRows = Rows(MemberList);
            if (memberRows.Count == 2)
            {
                KeyDownCtrl();
                RClickCenter(memberRows[0]);
                RClickCenter(memberRows[1], keyUpAfter: true);
            }
            Pump(_win, 150);
            Check("多选移除：按钮显示已选 2 项", Btn("RemoveSelectedButton").Visibility == Visibility.Visible
                && (string)Btn("RemoveSelectedButton").Content == "移除所选（2）",
                Btn("RemoveSelectedButton").Content?.ToString() ?? "");
            Click(Btn("RemoveSelectedButton"));
            Pump(_win, 150);
            Check("多选移除：只移引用、不删动作", ReadFile().Groups[0].ActionIds.Count == 0
                && ActionExists(actions[0].Id) && ActionExists(actions[1].Id));
            Check("多选移除：状态行提示保留动作", StatusText.Text.Contains("动作仍保留在动作库", StringComparison.Ordinal), StatusText.Text);

            // ============ 拖动排序（成员 + 组 + Esc 取消） ============
            ModifyFile(f => f.Groups[0].ActionIds.AddRange(new[] { actions[0].Id, actions[1].Id, actions[2].Id }));
            view.Reload();
            _win.UpdateLayout();
            Pump(_win, 120);
            memberRows = Rows(MemberList);
            Check("排序前 3 个成员", memberRows.Count == 3
                && ReadFile().Groups[0].ActionIds.SequenceEqual(new[] { actions[0].Id, actions[1].Id, actions[2].Id }));

            var firstGrip = GripOf(memberRows[0]);
            Rect firstRect = RectOf(memberRows[0]);
            Rect thirdRect = RectOf(memberRows[2]);
            Point from = Center(RectOf(firstGrip));
            Point to = new(thirdRect.Left + thirdRect.Width / 2, thirdRect.Top + thirdRect.Height * 0.8);
            MoveTo(from);
            Pump(_win, 80);
            MouseDown();
            MoveSteps(from, to, 16);
            Pump(_win, 150);
            MouseUp();
            Pump(_win, 220);
            Check("拖动排序：成员顺序落盘",
                ReadFile().Groups[0].ActionIds.SequenceEqual(new[] { actions[1].Id, actions[2].Id, actions[0].Id }),
                string.Join(",", ReadFile().Groups[0].ActionIds));
            Check("拖动排序：状态行提示已保存", StatusText.Text.Contains("成员顺序已保存", StringComparison.Ordinal), StatusText.Text);

            // Esc 取消：顺序不变
            memberRows = Rows(MemberList);
            var gripBack = GripOf(memberRows[0]);
            Rect row0Rect = RectOf(memberRows[0]);
            Rect row2Rect = RectOf(memberRows[2]);
            Point f2 = Center(RectOf(gripBack));
            Point t2 = new(row2Rect.Left + row2Rect.Width / 2, row2Rect.Top + row2Rect.Height * 0.8);
            MoveTo(f2);
            Pump(_win, 80);
            MouseDown();
            MoveSteps(f2, t2, 12);
            RaiseEscape(_win);
            Pump(_win, 120);
            MouseUp();
            Pump(_win, 150);
            Check("拖动排序：Esc 取消不改顺序",
                ReadFile().Groups[0].ActionIds.SequenceEqual(new[] { actions[1].Id, actions[2].Id, actions[0].Id }),
                string.Join(",", ReadFile().Groups[0].ActionIds));
            _ = row0Rect;

            // 动作组之间拖动 + 复制（更多菜单）
            ModifyFile(f =>
            {
                f.Groups.Add(new ActionGroupDto
                {
                    Id = "g-copy-src", Name = "待复制", Description = "复制用",
                    ActionIds = { actions[1].Id, actions[2].Id },
                });
            });
            view.Reload();
            _win.UpdateLayout();
            Pump(_win, 120);
            Check("准备：两个动作组", Rows(GroupList).Count == 2);
            var groupRows = Rows(GroupList);
            // 当前选中仍是 groupId「截图演示」；拖动「待复制」（第二行）到第一行上方 → 顺序互换
            var gGrip = GripOf(groupRows[1]);
            Rect g0Rect = RectOf(groupRows[0]);
            Point gf = Center(RectOf(gGrip));
            Point gt = new(g0Rect.Left + g0Rect.Width / 2, g0Rect.Top + 3);
            MoveTo(gf);
            Pump(_win, 80);
            MouseDown();
            MoveSteps(gf, gt, 12);
            Pump(_win, 120);
            MouseUp();
            Pump(_win, 220);
            Check("动作组拖动排序：顺序落盘", ReadFile().Groups[0].Id == "g-copy-src", ReadFile().Groups[0].Name);
            Check("动作组拖动排序：选中被拖的动作组", Text("GroupNameText").Text == "待复制", Text("GroupNameText").Text);

            // 复制当前选中动作组（待复制在第一位，但选中的是截图演示）
            ContextMenu groupMenu = (ContextMenu)Invoke(view, "BuildGroupMenu", groupId)!;
            var menuItems = groupMenu.Items.OfType<MenuItem>().Where(i => i.Visibility == Visibility.Visible).ToList();
            var headers = menuItems.Select(i => i.Header?.ToString() ?? "").ToList();
            Check("更多菜单：包含场景联动与复制/重命名",
                headers.Contains("添加到场景…") && headers.Contains("合并到场景分组")
                && headers.Contains("重命名动作组…") && headers.Contains("复制动作组"));
            var dissolveItem = menuItems.FirstOrDefault(i => (i.Header as string) == "解散动作组（保留动作）");
            var deleteItem = menuItems.FirstOrDefault(i => (i.Header as string) == "删除动作组（连同组内动作）");
            var dangerStyle = Application.Current.TryFindResource("MenuItemDanger") as Style;
            Check("更多菜单：两个危险操作措辞固定且红字",
                dissolveItem != null && deleteItem != null && dangerStyle != null
                && ReferenceEquals(dissolveItem.Style, dangerStyle) && ReferenceEquals(deleteItem.Style, dangerStyle));
            var copyItem = menuItems.FirstOrDefault(i => (i.Header as string) == "复制动作组");
            copyItem?.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump(_win, 200);
            Check("复制：生成「截图演示 副本」并选中", ReadFile().Groups.Any(g => g.Name == "截图演示 副本")
                && Text("GroupNameText").Text == "截图演示 副本"
                && StatusText.Text.Contains("已复制为「截图演示 副本」", StringComparison.Ordinal),
                Text("GroupNameText").Text + " / " + StatusText.Text);

            // ============ 搜索 ============
            SearchBox.Text = "没有这个组";
            Pump(_win, 260);
            Check("搜索：无匹配提示", Text("NoMatchHint").Visibility == Visibility.Visible && Rows(GroupList).Count == 0);
            Check("搜索：右侧空态文案", ((FrameworkElement)view.FindName("EmptyState")!).Visibility == Visibility.Visible
                && EmptyStateText.Text == "没有匹配的动作组。");
            SearchBox.Text = "复制用";
            Pump(_win, 260);
            Check("搜索：按说明筛选命中", Rows(GroupList).Count == 1 && Text("GroupNameText").Text == "待复制",
                Text("GroupNameText").Text);
            SearchBox.Text = "";
            Pump(_win, 260);
            Check("搜索：清空后恢复全部动作组", Rows(GroupList).Count == 3, Rows(GroupList).Count.ToString());

            // ============ 解散（取消零写入 / 确认保留动作） ============
            string copyId = ReadFile().Groups.First(g => g.Name == "截图演示 副本").Id;
            bool cancelChecked = false;
            string? dissolveMessage = null, dissolveOkStyleOk = null;
            dialogState = 0;
            DriveModal(() => Invoke(view, "DissolveGroup", copyId), dlg =>
            {
                if (dlg.GetType().Name != "ConfirmDialog") return;
                var msg = (TextBlock)dlg.FindName("MessageText")!;
                var ok = (Button)dlg.FindName("OkBtn")!;
                if (dialogState == 0)
                {
                    dissolveMessage = msg.Text;
                    dissolveOkStyleOk = (ok.Style == Application.Current.TryFindResource("BtnDanger")).ToString();
                    dlg.Close();
                    dialogState = 1;
                }
            });
            cancelChecked = ReadFile().Groups.Any(g => g.Id == copyId);
            Check("解散：确认框写明组名 / 动作数 / 动作保留 / 不可恢复",
                dissolveMessage != null && dissolveMessage.Contains("将解散动作组「截图演示 副本」并移除它对 3 个动作的引用", StringComparison.Ordinal)
                && dissolveMessage.Contains("组内动作保留在动作库", StringComparison.Ordinal)
                && dissolveMessage.Contains("无法恢复", StringComparison.Ordinal), dissolveMessage ?? "");
            Check("解散：确认按钮红字", dissolveOkStyleOk == "True", dissolveOkStyleOk ?? "");
            Check("解散：取消后零变化", cancelChecked && ActionExists(actions[1].Id) && ActionExists(actions[2].Id));

            dialogState = 0;
            DriveModal(() => Invoke(view, "DissolveGroup", copyId), dlg =>
            {
                if (dlg.GetType().Name != "ConfirmDialog" || dialogState > 0) return;
                Click((Button)dlg.FindName("OkBtn")!);
                dialogState = 1;
            });
            Check("解散：确认后组消失、动作仍保留", ReadFile().Groups.All(g => g.Id != copyId)
                && ActionExists(actions[1].Id) && ActionExists(actions[2].Id));
            Check("解散：状态行提示", StatusText.Text.Contains("已解散动作组「截图演示 副本」", StringComparison.Ordinal), StatusText.Text);

            // 清理复制出来的临时组，留「截图演示」「待复制」做后续场景联动
            string demoId = groupId;
            ModifyFile(f => f.Groups.RemoveAll(g => g.Name.StartsWith("截图演示 ", StringComparison.Ordinal)));

            // ============ 删除动作组（影响清单取消 / 确认级联清理） ============
            string delAction1 = actions[4].Id, delAction2 = actions[5].Id;
            ModifyFile(f =>
            {
                f.Groups.Add(new ActionGroupDto
                {
                    Id = "g-delete", Name = "删除测试",
                    ActionIds = { delAction1, delAction2 },
                });
                f.Groups.Add(new ActionGroupDto
                {
                    Id = "g-other", Name = "其它组",
                    ActionIds = { delAction1 },
                });
            });
            view.Reload();
            Pump(_win, 120);
            string? deleteMessage = null, deleteOkText = null, deleteOkStyle = null;
            dialogState = 0;
            DriveModal(() => Invoke(view, "DeleteGroup", "g-delete"), dlg =>
            {
                if (dlg.GetType().Name != "ConfirmDialog") return;
                var msg = (TextBlock)dlg.FindName("MessageText")!;
                var ok = (Button)dlg.FindName("OkBtn")!;
                if (dialogState == 0)
                {
                    deleteMessage = msg.Text;
                    deleteOkText = ok.Content?.ToString();
                    deleteOkStyle = (ok.Style == Application.Current.TryFindResource("BtnDanger")).ToString();
                    dlg.Close();
                    dialogState = 1;
                }
            });
            Check("删除：取消零变化", ReadFile().Groups.Any(g => g.Id == "g-delete" && g.ActionIds.Count == 2)
                && ActionExists(delAction1) && ActionExists(delAction2));
            Check("删除：影响清单含动作 / 其它动作组 / 面板 / 回收站说明",
                deleteMessage != null && deleteMessage.Contains("将删除动作组「删除测试」及其组内 2 个动作", StringComparison.Ordinal)
                && deleteMessage.Contains("删除动作甲", StringComparison.Ordinal)
                && deleteMessage.Contains("动作组：其它组", StringComparison.Ordinal)
                && deleteMessage.Contains("面板：上下文 · 通用 · 通用", StringComparison.Ordinal)
                && deleteMessage.Contains("回收站（保留 30 天", StringComparison.Ordinal)
                && deleteMessage.Contains("解散动作组（保留动作）", StringComparison.Ordinal), deleteMessage ?? "");
            Check("删除：确认按钮文案带数量且红字",
                deleteOkText == "删除动作组及 2 个动作" && deleteOkStyle == "True", $"{deleteOkText} / {deleteOkStyle}");

            dialogState = 0;
            DriveModal(() => Invoke(view, "DeleteGroup", "g-delete"), dlg =>
            {
                if (dlg.GetType().Name != "ConfirmDialog" || dialogState > 0) return;
                Click((Button)dlg.FindName("OkBtn")!);
                dialogState = 1;
            });
            Pump(_win, 350);
            ActionGroupFile afterDelete = ReadFile();
            Check("删除：组消失、动作已删、其它组变空保留",
                afterDelete.Groups.All(g => g.Id != "g-delete")
                && !ActionExists(delAction1) && !ActionExists(delAction2)
                && afterDelete.Groups.Any(g => g.Id == "g-other" && g.ActionIds.Count == 0));
            Check("删除：动作进回收站", Directory.Exists(Path.Combine(root, "trash"))
                && Directory.GetDirectories(Path.Combine(root, "trash")).Length > 0);
            Check("删除：状态行汇总", StatusText.Text.Contains("已删除动作组「删除测试」及 2 个动作", StringComparison.Ordinal), StatusText.Text);

            // ============ 添加到场景（新建 / 并入 / 全重复 / 空组） ============
            ModifyFile(f =>
            {
                f.Groups.Add(new ActionGroupDto
                {
                    Id = "g-scene", Name = "场景组",
                    ActionIds = { actions[0].Id, actions[1].Id, actions[2].Id },
                });
                f.Groups.Add(new ActionGroupDto { Id = "g-empty", Name = "空组" });
            });
            view.Reload();
            Pump(_win, 120);
            string PreviewText(ActionGroupAddToSceneDialog d) => ((TextBlock)d.FindName("PreviewText")!).Text;
            string DialogHeader(ActionGroupAddToSceneDialog d) => ((TextBlock)d.FindName("HeaderText")!).Text;
            bool DialogOkEnabled(ActionGroupAddToSceneDialog d) => ((Button)d.FindName("OkButton")!).IsEnabled;

            dialogState = 0;
            string? addPreviewNew = null, addHeader = null;
            DriveModal(() => Invoke(view, "AddToScene", "g-scene"), dlg =>
            {
                if (dlg.GetType().Name != "ActionGroupAddToSceneDialog") return;
                var d = (ActionGroupAddToSceneDialog)dlg;
                if (dialogState == 0)
                {
                    dialogState = 1;
                    addPreviewNew = PreviewText(d);
                    addHeader = DialogHeader(d);
                    Check("添加到场景：全重复/新建前按钮可用", DialogOkEnabled(d));
                    Click((Button)d.FindName("OkButton")!);
                }
            });
            PanelSceneDto scene = ((PanelConfig)(Get(panelLibrary, "Current") ?? throw new InvalidOperationException()))
                .Global.Scenes.FirstOrDefault(s => s.Id == "scene-default")!;
            PanelGroupDto? sceneGroup = scene.Groups.FirstOrDefault(g => g.Name == "场景组");
            Check("添加到场景：对话框头与预览文案", addHeader == "动作组：场景组（3 个动作）"
                && addPreviewNew != null && addPreviewNew.Contains("将在场景「默认」末尾新建分组「场景组」", StringComparison.Ordinal)
                && addPreviewNew.Contains("按顺序添加 3 个动作", StringComparison.Ordinal), addPreviewNew ?? "");
            Check("添加到场景：新建同名分组在场景末尾、顺序一致",
                sceneGroup != null && scene.Groups.Last().Id == sceneGroup.Id
                && sceneGroup.Actions.SequenceEqual(new[] { actions[0].Id, actions[1].Id, actions[2].Id }),
                sceneGroup == null ? "没建组" : string.Join(",", sceneGroup.Actions));
            Check("添加到场景：状态行文案", StatusText.Text.Contains("已添加到「默认 · 场景组」：新增 3 个动作。", StringComparison.Ordinal), StatusText.Text);

            // 再加第 4 个动作 → 同名并入，只新增 1 个
            ModifyFile(f => f.Groups.First(g => g.Id == "g-scene").ActionIds.Add(actions[3].Id));
            view.Reload();
            Pump(_win, 120);
            string? addPreviewMerge = null;
            dialogState = 0;
            DriveModal(() => Invoke(view, "AddToScene", "g-scene"), dlg =>
            {
                if (dlg.GetType().Name != "ActionGroupAddToSceneDialog" || dialogState > 0) return;
                var d = (ActionGroupAddToSceneDialog)dlg;
                dialogState = 1;
                addPreviewMerge = PreviewText(d);
                Check("添加到场景：同名并入预览按钮可用", DialogOkEnabled(d));
                Click((Button)d.FindName("OkButton")!);
            });
            scene = ((PanelConfig)(Get(panelLibrary, "Current") ?? throw new InvalidOperationException()))
                .Global.Scenes.First(g => g.Id == "scene-default");
            sceneGroup = scene.Groups.First(g => g.Name == "场景组");
            Check("添加到场景：同名并入预览文案",
                addPreviewMerge != null && addPreviewMerge.Contains("已有同名分组「场景组」", StringComparison.Ordinal)
                && addPreviewMerge.Contains("新增 1 个动作，跳过 3 个重复引用", StringComparison.Ordinal), addPreviewMerge ?? "");
            Check("添加到场景：同名并入只追加新动作",
                sceneGroup.Actions.SequenceEqual(new[] { actions[0].Id, actions[1].Id, actions[2].Id, actions[3].Id })
                && scene.Groups.Count(g => g.Name == "场景组") == 1);
            Check("添加到场景：并入状态行", StatusText.Text.Contains("已并入「默认 · 场景组」：新增 1 个，跳过重复 3 个。", StringComparison.Ordinal), StatusText.Text);

            // 全重复 → Ok 禁用
            string? addPreviewDup = null;
            bool okDisabledDup = true;
            DriveModal(() => Invoke(view, "AddToScene", "g-scene"), dlg =>
            {
                if (dlg.GetType().Name != "ActionGroupAddToSceneDialog") return;
                var d = (ActionGroupAddToSceneDialog)dlg;
                addPreviewDup = PreviewText(d);
                okDisabledDup = !DialogOkEnabled(d);
                d.Close();
            });
            Check("添加到场景：全重复预览并禁用确定",
                addPreviewDup != null && addPreviewDup.Contains("已包含全部 4 个动作，不会新增引用", StringComparison.Ordinal)
                && okDisabledDup, addPreviewDup ?? "");

            // 空组 → 提示且不建空分组
            bool sawEmptyInfo = false;
            DriveModal(() => Invoke(view, "AddToScene", "g-empty"), dlg =>
            {
                if (dlg.GetType().Name != "ConfirmDialog") return;
                sawEmptyInfo = ((TextBlock)dlg.FindName("MessageText")!).Text == "动作组为空，没有可添加的动作。";
                Click((Button)dlg.FindName("OkBtn")!);
            });
            Check("添加到场景：空组提示不写盘", sawEmptyInfo && scene.Groups.All(g => g.Name != "空组"));

            // ============ 合并到场景分组 ============
            Click(Btn("MergeGroupButton"));
            Pump(_win, 150);
            ContextMenu? mergeMenu = Btn("MergeGroupButton").ContextMenu;
            var mergeRoot = mergeMenu?.Items.OfType<MenuItem>().FirstOrDefault(i => (i.Header as string) == "合并到场景分组");
            var targetItem = mergeRoot?.Items.OfType<MenuItem>()
                .FirstOrDefault(i => (i.Header as string ?? "").Contains("默认 · 开始", StringComparison.Ordinal));
            Check("合并到场景分组：子菜单列出目标分组", targetItem != null,
                string.Join(" / ", mergeRoot?.Items.OfType<MenuItem>().Select(i => i.Header?.ToString()) ?? Array.Empty<string?>()));
            if (mergeMenu != null) mergeMenu.IsOpen = false;
            // 当前选中「场景组」（最后新建的组不在选中？确保选中场景组）
            Click(Rows(GroupList).First(r => (string)r.Tag == "g-scene"));
            Pump(_win, 100);
            ModifyFile(f => f.Groups.First(g => g.Id == "g-scene").ActionIds.Remove(actions[0].Id));
            view.Reload();
            Pump(_win, 100);
            Click(Btn("MergeGroupButton"));
            Pump(_win, 150);
            mergeMenu = Btn("MergeGroupButton").ContextMenu;
            mergeRoot = mergeMenu?.Items.OfType<MenuItem>().FirstOrDefault(i => (i.Header as string) == "合并到场景分组");
            targetItem = mergeRoot?.Items.OfType<MenuItem>()
                .FirstOrDefault(i => (i.Header as string ?? "").Contains("默认 · 开始", StringComparison.Ordinal));
            targetItem?.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump(_win, 250);
            if (mergeMenu != null) mergeMenu.IsOpen = false;
            scene = ((PanelConfig)(Get(panelLibrary, "Current") ?? throw new InvalidOperationException()))
                .Global.Scenes.First(g => g.Id == "scene-default");
            PanelGroupDto startGroup = scene.Groups.First(g => g.Id == "pg-start");
            Check("合并到场景分组：追加末尾且保留目标 Id/名称",
                startGroup.Id == "pg-start" && startGroup.Name == "开始"
                && startGroup.Actions.SequenceEqual(new[] { actions[0].Id, actions[1].Id, actions[2].Id, actions[3].Id }),
                string.Join(",", startGroup.Actions));
            Check("合并到场景分组：状态行文案", StatusText.Text.Contains("已并入「默认 · 开始」", StringComparison.Ordinal), StatusText.Text);
            Check("合并到场景分组：动作组保持不变",
                ReadFile().Groups.First(g => g.Id == "g-scene").ActionIds.SequenceEqual(new[] { actions[1].Id, actions[2].Id, actions[3].Id }));

            // ============ 导出 / 导入动作组（.ltag） ============
            Check("入口：顶部导入 / 导出按钮可见",
                Btn("ImportGroupButton").IsVisible && Btn("ExportGroupButton").IsVisible);
            Check("入口：导入 / 导出按钮文案",
                (Btn("ImportGroupButton").Content as string) == "导入动作组…"
                && (Btn("ExportGroupButton").Content as string) == "导出动作组…");
            ContextMenu exportMenu = (ContextMenu)Invoke(view, "BuildGroupMenu", "g-scene")!;
            Check("入口：右键菜单含导出动作组…",
                exportMenu.Items.OfType<MenuItem>().Any(i => (i.Header as string) == "导出动作组…"));

            // 空组导出：提示精确文案、不弹保存框、不写文件。
            string? emptyExportMessage = null;
            DriveModal(() => Invoke(view, "ExportGroup", "g-empty"), dlg =>
            {
                if (dlg.GetType().Name != "ConfirmDialog") return;
                emptyExportMessage = ((TextBlock)dlg.FindName("MessageText")!).Text;
                Click((Button)dlg.FindName("OkBtn")!);
            });
            Check("导出：空组提示精确且不写盘",
                emptyExportMessage == "动作组为空，没有可导出的动作。" && StatusText.Text == emptyExportMessage
                && !Directory.EnumerateFiles(root, "*.ltag").Any(),
                emptyExportMessage ?? "(未弹提示)");

            // 准备可导出的组，走界面「后台写临时文件再替换」导出。
            ModifyFile(f => f.Groups.Add(new ActionGroupDto
            {
                Id = "g-export", Name = "导出测试", Description = "P4 导出导入",
                ActionIds = { actions[0].Id, actions[1].Id },
            }));
            view.Reload();
            Pump(_win, 120);
            string ltagPath = Path.Combine(root, "导出测试.ltag");
            Invoke(view, "StartExport", "g-export", ltagPath);
            for (int i = 0; i < 80 && !StatusText.Text.Contains("已导出动作组", StringComparison.Ordinal); i++)
                Pump(_win, 50);
            Check("导出：后台生成 .ltag 并更新状态",
                File.Exists(ltagPath) && new FileInfo(ltagPath).Length > 0
                && StatusText.Text.Contains("已导出动作组：导出测试.ltag", StringComparison.Ordinal),
                StatusText.Text);

            // 导出文件可预检（与界面预览同一入口）。
            Type importService = Lt.GetType("LTools.Features.ActionGroups.ActionGroupImportService", true)!;
            object previewObj = Call(importService, "Inspect", ltagPath)!;
            int previewMembers = (int)GetProp(previewObj, "MemberActionCount")!;
            int previewFiles = (int)GetProp(previewObj, "FileCount")!;
            Check("导出文件可预检：组名 / 动作数 / 文件数",
                (string?)GetProp(previewObj, "GroupName") == "导出测试"
                && previewMembers == 2 && previewFiles >= 4,
                $"members={previewMembers}, files={previewFiles}");

            // 拖放识别：.ltag 归动作组导入，普通文件 / .ltact 不抢。
            Type panelActionOps = Lt.GetType("LTools.Features.Panel.PanelActionOps", true)!;
            var groupDropData = new DataObject(DataFormats.FileDrop, new[] { ltagPath });
            var textDropData = new DataObject(DataFormats.FileDrop, new[] { Path.Combine(root, "readme.txt") });
            var ltactDropData = new DataObject(DataFormats.FileDrop, new[] { Path.Combine(root, "single.ltact") });
            object?[] groupDropArgs = { groupDropData, null };
            object? groupDropResult = Call(panelActionOps, "TryGetDroppedActionGroups", groupDropArgs);
            Check("拖放识别：.ltag 判定为动作组导入",
                (bool)Call(panelActionOps, "IsActionGroupDrop", groupDropData)!
                && groupDropResult is true && groupDropArgs[1] is string[] droppedGroupPaths
                && droppedGroupPaths.Length == 1 && droppedGroupPaths[0] == ltagPath);
            Check("拖放识别：普通文件与 .ltact 不算动作组包",
                (bool)Call(panelActionOps, "IsActionGroupDrop", textDropData)! == false
                && (bool)Call(panelActionOps, "IsActionGroupDrop", ltactDropData)! == false);

            // 预览对话框 + 取消：零写入。
            int groupsBeforeCancel = ReadFile().Groups.Count;
            int actionsBeforeCancel = ((IEnumerable<ActionDto>)GetStatic(
                Lt.GetType("LTools.Features.ActionRegistry", true)!, "All")!).Count();
            string? cancelPreviewText = null;
            bool sawCancelDialog = false;
            DriveModal(() => Invoke(view, "ImportGroupFiles", new object?[] { new[] { ltagPath }, 0 }), dlg =>
            {
                if (dlg.GetType().Name != "ActionGroupImportDialog") return;
                sawCancelDialog = true;
                cancelPreviewText = ((TextBlock)dlg.FindName("PreviewText")!).Text;
                dlg.Close();
            });
            Check("导入：预览对话框展示动作 / 图标 / 可执行文件与信任提示",
                sawCancelDialog && cancelPreviewText != null
                && cancelPreviewText.Contains("动作组：导出测试", StringComparison.Ordinal)
                && cancelPreviewText.Contains("2 个动作", StringComparison.Ordinal)
                && cancelPreviewText.Contains("仅导入来源可信的动作组包", StringComparison.Ordinal),
                cancelPreviewText ?? "(未弹预览)");
            Check("导入：预览取消零写入",
                ReadFile().Groups.Count == groupsBeforeCancel
                && ((IEnumerable<ActionDto>)GetStatic(
                    Lt.GetType("LTools.Features.ActionRegistry", true)!, "All")!).Count() == actionsBeforeCancel);

            // 预览确认 + 同名副本 + 真实落盘。
            string? confirmPreviewText = null;
            DriveModal(() => Invoke(view, "ImportGroupFiles", new object?[] { new[] { ltagPath }, 0 }), dlg =>
            {
                if (dlg.GetType().Name != "ActionGroupImportDialog") return;
                confirmPreviewText = ((TextBlock)dlg.FindName("PreviewText")!).Text;
                Click((Button)dlg.FindName("OkButton")!);
            });
            Pump(_win, 250);
            ActionGroupFile afterImport = ReadFile();
            ActionGroupDto? copyGroup = afterImport.Groups.FirstOrDefault(g => g.Name == "导出测试 副本");
            Check("导入：同名组预览提示副本命名",
                confirmPreviewText != null
                && confirmPreviewText.Contains("本机已有同名动作组，导入后将命名为「导出测试 副本」。", StringComparison.Ordinal),
                confirmPreviewText ?? "");
            Check("导入：确认后新组落盘、原名保留、选中新组",
                copyGroup != null && copyGroup.ActionIds.Count == 2
                && afterImport.Groups.Any(g => g.Id == "g-export" && g.Name == "导出测试")
                && Text("GroupNameText").Text == "导出测试 副本",
                Text("GroupNameText").Text + " / " + StatusText.Text);
            Check("导入：成员动作新 Id 并登记 / 落盘",
                copyGroup != null
                && copyGroup.ActionIds.All(id => id != actions[0].Id && id != actions[1].Id
                                                 && ActionExists(id)
                                                 && File.Exists(Path.Combine(root, "actions", id, "action.json"))),
                copyGroup == null ? "无副本组" : string.Join(",", copyGroup.ActionIds));
            Check("导入：状态行提示导入成功",
                StatusText.Text.Contains("已导入动作组「导出测试 副本」", StringComparison.Ordinal), StatusText.Text);

            // .ltag 字段往返：组内两个动作一个 allowMultipleInstances=true、一个默认 false，导入后原样保留。
            IEnumerable<ActionDto> RegistryActions() =>
                (IEnumerable<ActionDto>)GetStatic(Lt.GetType("LTools.Features.ActionRegistry", true)!, "All")!;
            List<ActionDto?> importedFieldActions = copyGroup == null
                ? new List<ActionDto?>()
                : copyGroup.ActionIds.Select(id => RegistryActions().FirstOrDefault(a => a.Id == id)).ToList();
            Check(".ltag 字段往返：导入的成员保留 allowMultipleInstances true 与默认 false",
                importedFieldActions.Count == 2
                && importedFieldActions.Any(a => a?.Program?.AllowMultipleInstances == true
                                                 && (a.Name ?? "").Contains("贴图到屏幕", StringComparison.Ordinal))
                && importedFieldActions.Any(a => a?.Program?.AllowMultipleInstances == false),
                string.Join(" / ", importedFieldActions.Select(a =>
                    $"{a?.Name}:{a?.Program?.AllowMultipleInstances}")));

            // 旧 .ltag 缺 allowMultipleInstances 字段：导入后默认 false（单实例）。
            string oldLtagPath = Path.Combine(root, "旧字段.ltag");
            using (ZipArchive srcZip = ZipFile.OpenRead(ltagPath))
            using (ZipArchive dstZip = ZipFile.Open(oldLtagPath, ZipArchiveMode.Create))
            {
                foreach (ZipArchiveEntry entry in srcZip.Entries)
                {
                    if (entry.FullName.EndsWith("/", StringComparison.Ordinal)) continue;
                    ZipArchiveEntry copy = dstZip.CreateEntry(entry.FullName, CompressionLevel.Optimal);
                    using Stream input = entry.Open();
                    using Stream output = copy.Open();
                    if (entry.FullName.EndsWith("action.json", StringComparison.OrdinalIgnoreCase))
                    {
                        using var reader = new StreamReader(input, Encoding.UTF8);
                        string text = reader.ReadToEnd();
                        JsonNode? node = JsonNode.Parse(text);
                        if (node is JsonObject obj)
                        {
                            string? programKey = obj.Select(p => p.Key)
                                .FirstOrDefault(k => k.Equals("program", StringComparison.OrdinalIgnoreCase));
                            if (programKey != null && obj[programKey] is JsonObject programObj)
                            {
                                string? key = programObj.Select(p => p.Key)
                                    .FirstOrDefault(k => k.Equals("allowMultipleInstances", StringComparison.OrdinalIgnoreCase));
                                if (key != null) programObj.Remove(key);
                            }
                        }
                        byte[] bytes = Encoding.UTF8.GetBytes(node?.ToJsonString() ?? "{}");
                        output.Write(bytes, 0, bytes.Length);
                    }
                    else
                    {
                        input.CopyTo(output);
                    }
                }
            }

            Type backupType = Lt.GetType("LTools.Core.BackupService", true)!;
            object oldImportResult = Call(backupType, "ImportActionGroupAt", configPath, oldLtagPath)!;
            var oldImportedIds = GetProp(oldImportResult, "ActionIds") as IReadOnlyList<string>
                                 ?? Array.Empty<string>();
            var oldFieldOptions = new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
            };
            List<ActionDto?> oldImportedActions = oldImportedIds
                .Select(id => JsonSerializer.Deserialize<ActionDto>(
                    File.ReadAllText(Path.Combine(root, "actions", id, "action.json"), Encoding.UTF8),
                    oldFieldOptions))
                .ToList();
            Check("旧 .ltag 缺 allowMultipleInstances 字段：导入后默认 false（单实例）",
                oldImportedActions.Count == 2
                && oldImportedActions.All(a => a?.Program != null && !a.Program.AllowMultipleInstances),
                string.Join(" / ", oldImportedActions.Select(a =>
                    $"{a?.Name}:{a?.Program?.AllowMultipleInstances}")));

            // 坏包提示：不阻塞、不写盘。
            string badPath = Path.Combine(root, "坏包.ltag");
            File.WriteAllText(badPath, "not a zip");
            int groupsBeforeBad = ReadFile().Groups.Count;
            string? badMessage = null;
            DriveModal(() => Invoke(view, "ImportGroupFiles", new object?[] { new[] { badPath }, 0 }), dlg =>
            {
                if (dlg.GetType().Name != "ConfirmDialog") return;
                badMessage = ((TextBlock)dlg.FindName("MessageText")!).Text;
                Click((Button)dlg.FindName("OkBtn")!);
            });
            Check("导入：坏包给中文错误提示且不写盘",
                badMessage != null && badMessage.Contains("坏包.ltag", StringComparison.Ordinal)
                && badMessage.Contains("无法解压", StringComparison.Ordinal)
                && ReadFile().Groups.Count == groupsBeforeBad,
                badMessage ?? "(未弹提示)");

            // ============ 窄窗可用 ============
            _win.Width = 480;
            _win.Height = 420;
            _win.UpdateLayout();
            Pump(_win, 180);
            Check("窄窗：列表与详情仍可见", ((FrameworkElement)view.FindName("GroupList")!).IsVisible
                && ((FrameworkElement)view.FindName("DetailPanel")!).IsVisible);
            Check("窄窗：场景操作按钮仍可点到", Btn("AddToSceneButton").IsVisible && Btn("MergeGroupButton").IsVisible
                && Btn("AddToSceneButton").ActualWidth > 0 && Btn("MergeGroupButton").ActualWidth > 0);

            // ============ 设置导航入口与搜索索引 ============
            var settings = new ConfigHelperWindow(configPath);
            try
            {
                settings.Show();
                Pump(settings, 250);
                Invoke(settings, "ApplyNavPage", "actiongroups");
                Pump(settings, 200);
                var host = (FrameworkElement)settings.FindName("Host_ActionGroups")!;
                Check("设置入口：动作 → 动作组页可见", host.Visibility == Visibility.Visible);
                var radio = Descendants<RadioButton>(settings)
                    .FirstOrDefault(r => (r.Tag as string) == "actiongroups");
                Check("设置入口：动作组左栏项文案", radio != null && (radio.Content as string) == "动作组");
                settings.Close();
            }
            catch
            {
                try { settings.Close(); } catch { /* 收尾 */ }
            }
        }
        catch (Exception ex)
        {
            Check("未抛异常", false, ex.ToString());
        }
        finally
        {
            try { _win?.Close(); } catch { /* 收尾 */ }
            try { Directory.Delete(root, recursive: true); } catch { /* 临时目录 */ }
        }

        Console.WriteLine();
        Console.WriteLine($"通过 {_pass} 项 · 失败 {_fail} 项");
        return _fail == 0 ? 0 : 1;
    }

    // ============ 动作池选择器 ============

    private static List<object> PickerRows(Window picker)
    {
        var list = new List<object>();
        object? all = GetFieldObj(picker, "_all");
        if (all is IEnumerable items)
            foreach (object? item in items)
                if (item != null) list.Add(item);
        return list;
    }

    private static string RowName(object row) => (string?)GetProp(row, "Name") ?? "";

    private static void PickActions(Window picker, IEnumerable<string> names)
    {
        List<object> rows = PickerRows(picker);
        MethodInfo toggle = picker.GetType().GetMethod("TogglePick", Any)!;
        foreach (string name in names)
        {
            object? row = rows.FirstOrDefault(r => RowName(r) == name);
            if (row != null) toggle.Invoke(picker, new[] { row });
        }
    }

    // ============ 对话框驱动 ============

    private static void DriveModal(Action open, Action<Window> drive)
    {
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(70), DispatcherPriority.Send, (_, _) =>
        {
            Window? dlg = Application.Current.Windows.OfType<Window>()
                .FirstOrDefault(w => w.IsVisible && w != _win && w.GetType().Name is
                    "InputDialog" or "ConfirmDialog" or "ActionPoolPicker" or "ActionGroupAddToSceneDialog"
                    or "ActionGroupImportDialog");
            if (dlg == null) return;
            try { drive(dlg); }
            catch (Exception ex)
            {
                Check("驱动对话框未抛异常", false, ex.ToString());
                try { dlg.Close(); } catch { /* 收尾 */ }
            }
        }, Dispatcher.CurrentDispatcher);
        timer.Start();
        try { open(); }
        finally { timer.Stop(); }
    }

    private static void Click(Button button) =>
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));

    // ============ 反射辅助 ============

    private static object? Call(Type type, string name, params object?[] args) =>
        Find(type, name, args.Length).Invoke(null, args);

    private static MethodInfo Find(Type type, string name, int count) =>
        type.GetMethods(Any).FirstOrDefault(m => m.Name == name && m.GetParameters().Length == count)
        ?? throw new MissingMethodException(type.Name + "." + name + "/" + count);

    private static object? Invoke(object target, string name, params object?[] args) =>
        Find(target.GetType(), name, args.Length).Invoke(target, args);

    private static object? Get(Type type, string name) =>
        type.GetProperty(name, Any)!.GetValue(null);

    private static object? GetStatic(Type type, string name) =>
        type.GetProperty(name, Any)?.GetValue(null) ?? type.GetField(name, Any)?.GetValue(null);

    private static void SetStatic(Type type, string name, object? value)
    {
        MemberInfo? member = (MemberInfo?)type.GetProperty(name, Any) ?? type.GetField(name, Any);
        if (member is PropertyInfo prop) prop.SetValue(null, value);
        else if (member is FieldInfo field) field.SetValue(null, value);
    }

    private static object? GetProp(object target, string name) =>
        target.GetType().GetProperty(name, Any)?.GetValue(target);

    private static object? GetFieldObj(object target, string name) =>
        target.GetType().GetField(name, Any)?.GetValue(target);

    // ============ 几何 / 输入 ============

    private static string TextOfRow(Border row) =>
        Descendants<TextBlock>(row).Select(t => t.Text ?? "")
            .FirstOrDefault(t => t.Length > 0 && t != "≡" && !int.TryParse(t, out _)) ?? "";

    private static Border GripOf(Border row) =>
        Descendants<Border>(row).First(b => (b.Tag as string) == "DragGrip");

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (T nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static Rect RectOf(FrameworkElement e)
    {
        Point origin = e.PointToScreen(new Point(0, 0));
        DpiScale dpi = VisualTreeHelper.GetDpi(e);
        return new Rect(origin, new Size(e.ActualWidth * dpi.DpiScaleX, e.ActualHeight * dpi.DpiScaleY));
    }

    private static Point Center(Rect r) => new(r.Left + r.Width / 2, r.Top + r.Height / 2);

    private static void RClickCenter(FrameworkElement e, bool keyUpAfter = false)
    {
        Point p = Center(RectOf(e));
        MoveTo(p);
        Pump(_win, 60);
        mouse_event(LeftDown, 0, 0, 0, (IntPtr)0x1234ABCD);
        Pump(_win, 50);
        mouse_event(LeftUp, 0, 0, 0, (IntPtr)0x1234ABCD);
        Pump(_win, 60);
        if (keyUpAfter) KeyUpCtrl();
    }

    private static void Click(Border row) => RClickCenter(row);

    private static void KeyDownCtrl() => keybd_event(0x11, 0, 0, UIntPtr.Zero);
    private static void KeyUpCtrl() => keybd_event(0x11, 0, 2, UIntPtr.Zero);

    private static void MouseDown()
    {
        mouse_event(LeftDown, 0, 0, 0, (IntPtr)0x1234ABCD);
        Pump(_win, 100);
    }

    private static void MouseUp()
    {
        mouse_event(LeftUp, 0, 0, 0, (IntPtr)0x1234ABCD);
        Pump(_win, 160);
    }

    private static void MoveSteps(Point from, Point to, int steps)
    {
        for (int i = 1; i <= steps; i++)
        {
            double t = i / (double)steps;
            MoveTo(new Point(from.X + (to.X - from.X) * t, from.Y + (to.Y - from.Y) * t));
            Pump(_win, 20);
        }
        MoveTo(to);
        Pump(_win, 70);
    }

    private static void RaiseEscape(Window win)
    {
        var source = PresentationSource.FromVisual(win)!;
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.Escape)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent,
        };
        win.RaiseEvent(args);
    }

    private static void MoveTo(Point p) => SetCursorPos((int)Math.Round(p.X), (int)Math.Round(p.Y));

    private static void Pump(Window? window, int ms = 120)
    {
        Dispatcher dispatcher = window?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        var frame = new DispatcherFrame();
        var stop = new DispatcherTimer(TimeSpan.FromMilliseconds(ms), DispatcherPriority.Background,
            (_, _) => frame.Continue = false, dispatcher);
        stop.Start();
        Dispatcher.PushFrame(frame);
        stop.Stop();
    }

    private static void Check(string name, bool ok, string? detail = null)
    {
        if (ok) _pass++;
        else _fail++;
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}{(string.IsNullOrEmpty(detail) ? "" : $"  [{detail}]")}");
    }

    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, int dx, int dy, uint data, IntPtr extra);
    [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
}
