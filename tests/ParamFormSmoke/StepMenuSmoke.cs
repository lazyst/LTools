using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using LTools.Config;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Views;

namespace ParamFormSmoke;

/// <summary>
/// 步骤栏右键菜单冒烟：点击菜单项后先让 WPF 把菜单收起来，再把添加 / 重建等动作排到
/// Dispatcher 后面执行；关窗或切换目标后过期的菜单动作要丢弃。
/// 证据写到 %TEMP%\opencode\ocr-parity\editor-menu-lag\。
/// </summary>
internal static partial class Program
{
    private const string EditorMenuLagEvidenceDirName = "editor-menu-lag";

    private static void StepMenuSection()
    {
        // --- 空白区右键菜单：点「在末尾插入动作单元 › 流程 › 等待」 ---
        var program = new ActionProgram { Name = "空白菜单冒烟" };
        for (int i = 0; i < 600; i++)
            program.Steps.Add(Step.Of("flow.delay").With("ms", StepArg.FromNumber(1)));
        var editor = new ActionEditorWindow("冒烟", new ActionDto { Name = "空白菜单冒烟", Program = program });
        editor.Width = 1180;
        editor.Height = 760;
        editor.Show();
        editor.UpdateLayout();

        var live = (ActionProgram?)Field(editor, "_program");
        var stepList = (ListBox?)Field(editor, "StepList");
        Check(live != null && stepList != null, "菜单冒烟：编辑器步骤列表可用");
        if (live == null || stepList == null)
        {
            editor.Close();
            return;
        }

        int before = live.Steps.Count;
        ContextMenu menu = BuildAndOpenBlankMenu(editor, stepList);
        CheckInsertMenuGlyphs(menu, "在末尾插入动作单元");
        MenuItem delayLeaf = FindInsertUnitLeaf(editor, menu, "在末尾插入动作单元", "流程控制", "等待");

        bool closed = false;
        var sw = Stopwatch.StartNew();
        menu.Closed += (_, _) => closed = true;
        long clickReturnMs = SimulateMenuLeafClick(menu, delayLeaf);
        bool openAfterClick = menu.IsOpen;
        int countAfterClick = live.Steps.Count;
        bool closedWhenClickReturned = closed;

        Check(countAfterClick == before, "空白区菜单点击返回时还没插入步骤（重活已延后）");
        Check(!openAfterClick, "空白区菜单点击返回时菜单已经关闭");
        Check(clickReturnMs < 50, $"空白区菜单点击回调不卡（{clickReturnMs}ms）");

        bool ran = PumpUntil(editor, () => live.Steps.Count > before, 3000);
        long actionDetectedMs = sw.ElapsedMilliseconds;
        bool closedBeforeAction = closed;
        Check(ran, "空白区菜单关闭后仍能把步骤插到末尾");
        Check(closedBeforeAction, "空白区菜单动作在 Closed 之后才执行");
        if (ran)
            Check(live.Steps[^1].Unit == "flow.delay", "空白区插入的是「等待」步骤");
        editor.GetType().GetField("_saved", Any)?.SetValue(editor, true);
        editor.Close();

        // --- 步骤行右键菜单：点「在上方插入动作单元 › 流程 › 等待」 ---
        var rowProgram = new ActionProgram { Name = "行菜单冒烟" };
        Step first = Step.Of("ui.toast").WithText("text", "一");
        Step second = Step.Of("ui.toast").WithText("text", "二");
        rowProgram.Steps.Add(first);
        rowProgram.Steps.Add(second);
        var rowEditor = new ActionEditorWindow("冒烟", new ActionDto { Name = "行菜单冒烟", Program = rowProgram });
        rowEditor.Width = 1180;
        rowEditor.Height = 760;
        rowEditor.Show();
        rowEditor.Activate();
        rowEditor.UpdateLayout();
        var rowLive = (ActionProgram?)Field(rowEditor, "_program");
        var rowList = (ListBox?)Field(rowEditor, "StepList");
        StepRow? secondRow = RowsOf(rowEditor).FirstOrDefault(r => ReferenceEquals(r.Step, rowLive?.Steps[1]));
        Check(rowLive != null && rowList != null && secondRow != null, "行菜单冒烟：找到第二行");
        long rowClickReturnMs = -1;
        long rowActionDetectedMs = -1;
        bool rowClosedBeforeAction = false;
        bool rowMenuOpenBeforeClick = false;
        if (rowLive != null && rowList != null && secondRow != null)
        {
            ContextMenu rowMenu = (ContextMenu)CallResult(rowEditor, "BuildStepMenu", secondRow)!;
            rowMenu.PlacementTarget = rowList;
            rowMenu.IsOpen = true;
            rowEditor.UpdateLayout();
            PumpFor(rowEditor, 80);

            MenuItem aboveLeaf = FindInsertUnitLeaf(rowEditor, rowMenu, "在上方插入动作单元", "流程控制", "等待");
            rowMenuOpenBeforeClick = rowMenu.IsOpen;
            Check(rowMenuOpenBeforeClick, "行菜单点击前仍是打开的");
            bool rowClosed = false;
            var rowWatch = Stopwatch.StartNew();
            rowMenu.Closed += (_, _) => rowClosed = true;
            rowClickReturnMs = SimulateMenuLeafClick(rowMenu, aboveLeaf);
            int rowCountAfterClick = rowLive.Steps.Count;
            Check(rowCountAfterClick == 2, "行菜单点击返回时还没插入步骤");
            Check(!rowMenu.IsOpen, "行菜单点击返回时菜单已经关闭");
            bool rowRan = PumpUntil(rowEditor, () => rowLive.Steps.Count > 2, 3000);
            rowActionDetectedMs = rowWatch.ElapsedMilliseconds;
            rowClosedBeforeAction = rowClosed;
            Check(rowRan, "行菜单关闭后仍能把步骤插到所选行上方");
            if (rowRan)
                Check(rowLive.Steps.Count == 3
                      && rowLive.Steps[0].In.TryGetValue("text", out StepArg? firstText)
                      && firstText.Literal.AsText() == "一"
                      && rowLive.Steps[1].Unit == "flow.delay"
                      && rowLive.Steps[2].In.TryGetValue("text", out StepArg? secondText)
                      && secondText.Literal.AsText() == "二",
                    "行菜单插入位置仍是第二行上方（中间多一步等待）");
            Check(rowClosedBeforeAction, "行菜单动作在 Closed 之后才执行");
        }

        // --- 过期请求：菜单点击后马上关窗，动作要丢弃 ---
        var staleProgram = new ActionProgram { Name = "关窗丢弃" };
        var staleEditor = new ActionEditorWindow("冒烟", new ActionDto { Name = "关窗丢弃", Program = staleProgram });
        staleEditor.Show();
        staleEditor.UpdateLayout();
        var staleLive = (ActionProgram?)Field(staleEditor, "_program");
        var staleList = (ListBox?)Field(staleEditor, "StepList");
        if (staleLive != null && staleList != null)
        {
            ContextMenu staleMenu = BuildAndOpenBlankMenu(staleEditor, staleList);
            MenuItem staleLeaf = FindInsertUnitLeaf(staleEditor, staleMenu, "在末尾插入动作单元", "流程控制", "等待");
            SimulateMenuLeafClick(staleMenu, staleLeaf);
            staleEditor.GetType().GetField("_saved", Any)?.SetValue(staleEditor, true);
            staleEditor.Close();
            PumpFor(rowEditor, 450);
            Check(staleLive.Steps.Count == 0, "关窗后过期的菜单添加动作被丢弃");
        }

        // --- 过期请求：菜单点击后马上切到子动作，旧目标的动作要丢弃 ---
        var switchProgram = new ActionProgram { Name = "切目标丢弃" };
        var sub = new SubActionDef { Id = "sub-menu-stale", Name = "菜单子动作" };
        switchProgram.SubActions.Add(sub);
        var switchEditor = new ActionEditorWindow("冒烟", new ActionDto { Name = "切目标丢弃", Program = switchProgram });
        switchEditor.Show();
        switchEditor.UpdateLayout();
        var switchLive = (ActionProgram?)Field(switchEditor, "_program");
        var switchList = (ListBox?)Field(switchEditor, "StepList");
        if (switchLive != null && switchList != null)
        {
            ContextMenu switchMenu = BuildAndOpenBlankMenu(switchEditor, switchList);
            MenuItem switchLeaf = FindInsertUnitLeaf(switchEditor, switchMenu, "在末尾插入动作单元", "流程控制", "等待");
            SimulateMenuLeafClick(switchMenu, switchLeaf);
            Call(switchEditor, "OpenSub", sub, true);
            PumpFor(rowEditor, 450);
            var subProgram = (ActionProgram?)Field(switchEditor, "_program");
            Check(switchLive.Steps.Count == 0, "切到子动作后旧动作上的菜单添加被丢弃");
            Check(subProgram == null || subProgram.Steps.Count == 0, "过期菜单添加不会落到新目标子动作上");
            switchEditor.GetType().GetField("_saved", Any)?.SetValue(switchEditor, true);
            switchEditor.Close();
        }

        string evidence =
            $"blank: before={before}, clickReturn={clickReturnMs}ms, menuOpenAfterClick={openAfterClick}, " +
            $"countAfterClick={countAfterClick}, closedAtClickReturn={closedWhenClickReturned}, " +
            $"actionDetected={actionDetectedMs}ms, closedBeforeAction={closedBeforeAction}, ran={ran}\n" +
            $"row: clickReturn={rowClickReturnMs}ms, actionDetected={rowActionDetectedMs}ms, " +
            $"openBeforeClick={rowMenuOpenBeforeClick}, closedBeforeAction={rowClosedBeforeAction}\n";
        WriteEditorMenuEvidence("menu-timing.txt", evidence);

        rowEditor.GetType().GetField("_saved", Any)?.SetValue(rowEditor, true);
        rowEditor.Close();
    }

    /// <summary>
    /// 插入菜单三层 + 模块可点击：结构 / 同名去重 / 默认操作插入 / 真实鼠标与键盘 / 悬停不误触 /
    /// 叶子不冒泡 / 点箭头只展开 / 过期请求丢弃 / browser 35 项子菜单。
    /// </summary>
    private static void ModuleMenuSection()
    {
        var program = new ActionProgram { Name = "模块菜单冒烟" };
        var editor = new ActionEditorWindow("冒烟", new ActionDto { Name = "模块菜单冒烟", Program = program });
        editor.Width = 1180;
        editor.Height = 760;
        editor.Show();
        editor.UpdateLayout();

        var live = (ActionProgram?)Field(editor, "_program");
        var stepList = (ListBox?)Field(editor, "StepList");
        Check(live != null && stepList != null, "模块菜单冒烟：编辑器可用");
        if (live == null || stepList == null)
        {
            editor.Close();
            return;
        }

        static bool HasOperation(Step step, string op) =>
            step.In.TryGetValue("operation", out StepArg? arg) && arg.Literal.AsText() == op;

        ContextMenu menu = BuildAndOpenBlankMenu(editor, stepList);
        CheckInsertMenuGlyphs(menu, "在末尾插入动作单元");
        MenuItem root = FindInsertRoot(menu, "在末尾插入动作单元");
        MenuItem imageCategory = FindInsertCategory(root, "屏幕与图片");
        Check(imageCategory.Items.OfType<MenuItem>().Count() == 2,
            "屏幕与图片分类下有屏幕 / 图片两个模块项");
        MenuItem imageModule = imageCategory.Items.OfType<MenuItem>().Single(i => (string?)i.Header == "图片");
        MenuItem screenModule = imageCategory.Items.OfType<MenuItem>().Single(i => (string?)i.Header == "屏幕");
        Check((string?)imageModule.Header == "图片", "图片模块标题保持原名（分类不同名，不触发兜底）");
        Check((string?)screenModule.Header == "屏幕", "屏幕模块标题保持原名（分类不同名，不触发兜底）");
        string imageTip = imageModule.ToolTip?.ToString() ?? "";
        Check(imageTip.Contains("image", StringComparison.Ordinal) && imageTip.Contains("图片信息", StringComparison.Ordinal),
            "模块 tooltip 保留模块 key 与默认操作名");
        List<MenuItem> imageOps = imageModule.Items.OfType<MenuItem>().ToList();
        Check(imageOps.Count == 12, $"图片模块子菜单 12 个操作（实际 {imageOps.Count}）");
        Check(imageOps.All(i => !i.HasItems), "模块子项全部是操作叶子（无更深子菜单）");
        Check((string?)imageOps[0].Header == "图片信息", "模块默认操作排第一位");
        MenuItem cropLeaf = imageOps.First(i => (string?)i.Header == "裁剪");
        Check(cropLeaf.ToolTip as string == "image#crop", "操作叶子 tooltip 保留 unit#operation");

        MenuItem browserCategory = FindInsertCategory(root, "网络与浏览器");
        Check(browserCategory.Items.OfType<MenuItem>().Count() == 3,
            "网络与浏览器分类含 web / browser 两个模块与 server.http 叶子");
        MenuItem browserModule = browserCategory.Items.OfType<MenuItem>()
            .Single(i => (string?)i.Header == "浏览器");
        Check((string?)browserModule.Header == "浏览器", "浏览器模块标题保持原名（分类不同名，不触发兜底）");
        List<MenuItem> browserOps = browserModule.Items.OfType<MenuItem>().ToList();
        Check(browserOps.Count == 35 && browserOps.All(i => !i.HasItems),
            $"browser 模块子菜单 35 个操作叶子（实际 {browserOps.Count}）");
        browserModule.ApplyTemplate();
        if (browserModule.Template?.FindName("PART_Popup", browserModule) is Popup popup
            && popup.Child is DependencyObject popupRoot)
        {
            ScrollViewer? scroller = FindFirst<ScrollViewer>(popupRoot);
            Check(scroller != null && Math.Abs(scroller.MaxHeight - 520) < 0.01
                  && scroller.VerticalScrollBarVisibility == ScrollBarVisibility.Auto,
                "模块子菜单沿用 PART_Popup 内 MaxHeight=520 滚动");
        }
        else
        {
            Check(false, "模块菜单项模板含 PART_Popup");
        }

        MenuItem webModule = browserCategory.Items.OfType<MenuItem>()
            .Single(i => i.HasItems && (string?)i.Header == "网络");
        Check((string?)webModule.Header == "网络", "网络模块标题保持原名（分类不同名，不触发兜底）");
        Check(browserCategory.Items.OfType<MenuItem>().Any(i => !i.HasItems && (string?)i.Header == "本机 HTTP 服务"),
            "网络与浏览器分类里独立例外 server.http 仍是叶子");
        MenuItem inputCategory = FindInsertCategory(root, "键鼠与输入");
        MenuItem clipboardModule = inputCategory.Items.OfType<MenuItem>()
            .Single(i => i.HasItems && (string?)i.Header == "剪贴板");
        Check((string?)clipboardModule.Header == "剪贴板",
            "剪贴板模块归入键鼠与输入且标题保持原名");
        MenuItem flowCategory = FindInsertCategory(root, "流程控制");
        Check(flowCategory.Items.OfType<MenuItem>().Count() == 15 &&
              flowCategory.Items.OfType<MenuItem>().All(i => !i.HasItems),
            "流程控制分类是 15 个例外叶子（无子菜单）");
        MenuItem runCategory = FindInsertCategory(root, "运行控制");
        Check(runCategory.Items.OfType<MenuItem>().Count() == 4 &&
              runCategory.Items.OfType<MenuItem>().All(i => !i.HasItems) &&
              runCategory.Items.OfType<MenuItem>().Any(i => (string?)i.Header == "调用子动作"),
            "运行控制分类是 sub.run / run.* 4 个例外叶子");

        // --- Click 兜底路径：点模块插默认操作 + 开抽屉；一次性激活防双触发 ---
        int before = live.Steps.Count;
        bool menuClosed = false;
        menu.Closed += (_, _) => menuClosed = true;
        long clickMs = SimulateMenuLeafClick(menu, imageModule);
        Check(live.Steps.Count == before && !menu.IsOpen && clickMs < 50,
            $"Click 点模块立即关闭菜单且延后插入（{clickMs}ms）");
        imageModule.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, imageModule));
        Check(live.Steps.Count == before, "模块激活是一次性的：再次 Click 不重复插入");
        bool ran = PumpUntil(editor, () => live.Steps.Count == before + 1, 3000);
        Check(ran && menuClosed, "模块 Click 在菜单 Closed 之后插入默认操作");
        bool drawerOpened = PumpUntil(editor, () => Field(editor, "_frame") != null, 2500);
        Check(drawerOpened && live.Steps.Count == before + 1
              && live.Steps[^1].Unit == "image" && HasOperation(live.Steps[^1], "info"),
            "模块 Click 插入默认操作 image#info 并打开参数抽屉");
        Call(editor, "CloseDrawer");
        editor.UpdateLayout();
        PumpFor(editor, 40);

        // --- 悬停：只展开子菜单、不插入；点子菜单操作只插具体 operation 不冒泡默认 ---
        ContextMenu hoverMenu = BuildAndOpenBlankMenu(editor, stepList);
        MenuItem hoverModule = FindInsertModule(hoverMenu, "在末尾插入动作单元", "屏幕与图片", "图片");
        Type menuFxType = typeof(ActionEditorWindow).Assembly.GetType("LTools.Views.Controls.MenuFx", true)!;
        System.Reflection.FieldInfo hoverField = menuFxType.GetField("HoverOpenMs",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic
            | System.Reflection.BindingFlags.Public)!;
        int oldHover = (int)hoverField.GetValue(null)!;
        int beforeHover = live.Steps.Count;
        try
        {
            hoverField.SetValue(null, 0);
            hoverModule.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount)
            {
                RoutedEvent = Mouse.MouseEnterEvent,
                Source = hoverModule,
            });
            PumpFor(editor, 30);
            Check(hoverModule.IsSubmenuOpen, "悬停展开模块操作子菜单");
            Check(live.Steps.Count == beforeHover && Field(editor, "_frame") == null,
                "悬停只展开不插入默认操作、不开抽屉");
            MenuItem hoverCrop = hoverModule.Items.OfType<MenuItem>().First(i => (string?)i.Header == "裁剪");
            SimulateMenuLeafClick(hoverMenu, hoverCrop);
            bool cropRan = PumpUntil(editor, () => live.Steps.Count == beforeHover + 1, 3000);
            Check(cropRan && live.Steps.Count == beforeHover + 1
                  && live.Steps[^1].Unit == "image" && HasOperation(live.Steps[^1], "crop"),
                "点模块子菜单的「裁剪」只插 image#crop，不触发默认 image#info");
            Check(PumpUntil(editor, () => Field(editor, "_frame") != null, 2500),
                "点操作叶子打开参数抽屉");
        }
        finally
        {
            hoverField.SetValue(null, oldHover);
        }
        if (hoverMenu.IsOpen) hoverMenu.IsOpen = false;
        Call(editor, "CloseDrawer");
        editor.UpdateLayout();
        PumpFor(editor, 40);

        // --- 键盘 Enter / Space 等价点击模块默认操作 ---
        foreach (Key key in new[] { Key.Enter, Key.Space })
        {
            ContextMenu keyMenu = BuildAndOpenBlankMenu(editor, stepList);
            MenuItem keyModule = FindInsertModule(keyMenu, "在末尾插入动作单元", "屏幕与图片", "图片");
            int beforeKey = live.Steps.Count;
            bool handled = SimulateMenuPreviewKey(editor, keyModule, key);
            bool keyRan = PumpUntil(editor, () => live.Steps.Count == beforeKey + 1, 3000);
            Check(handled && keyRan && live.Steps[^1].Unit == "image" && HasOperation(live.Steps[^1], "info"),
                $"聚焦模块项按 {key} 插入默认操作 image#info");
            PumpUntil(editor, () => Field(editor, "_frame") != null, 2500);
            Call(editor, "CloseDrawer");
            editor.UpdateLayout();
            PumpFor(editor, 40);
        }

        // --- 真实鼠标路径：PreviewMouseLeftButtonDown/Up 命中头部 → 关闭菜单延后插入 ---
        ContextMenu mouseMenu = BuildAndOpenBlankMenu(editor, stepList);
        MenuItem mouseModule = FindInsertModule(mouseMenu, "在末尾插入动作单元", "屏幕与图片", "图片");
        mouseModule.ApplyTemplate();
        FrameworkElement headerRoot = mouseModule.Template?.FindName("bd", mouseModule) as FrameworkElement ?? mouseModule;
        FrameworkElement headerSource = FindFirst<TextBlock>(headerRoot) ?? headerRoot;
        mouseModule.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
        {
            RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent,
            Source = headerSource,
        });
        int beforeMouse = live.Steps.Count;
        var mouseUp = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
        {
            RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent,
            Source = headerSource,
        };
        var mouseWatch = Stopwatch.StartNew();
        mouseModule.RaiseEvent(mouseUp);
        long mouseMs = mouseWatch.ElapsedMilliseconds;
        Check(mouseUp.Handled, "头部 PreviewMouseLeftButtonUp 被模块项接管");
        Check(!mouseMenu.IsOpen && live.Steps.Count == beforeMouse && mouseMs < 50,
            $"真实鼠标路径立即关闭菜单且延后插入（{mouseMs}ms）");
        mouseModule.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, mouseModule));
        Check(PumpUntil(editor, () => live.Steps.Count == beforeMouse + 1, 3000)
              && live.Steps[^1].Unit == "image" && HasOperation(live.Steps[^1], "info"),
            "真实鼠标路径只插入一次默认操作 image#info");
        PumpUntil(editor, () => Field(editor, "_frame") != null, 2500);
        Call(editor, "CloseDrawer");
        editor.UpdateLayout();
        PumpFor(editor, 40);

        // --- 点右侧箭头只展开子菜单，不插入默认操作 ---
        ContextMenu arrowMenu = BuildAndOpenBlankMenu(editor, stepList);
        MenuItem arrowModule = FindInsertModule(arrowMenu, "在末尾插入动作单元", "屏幕与图片", "图片");
        arrowModule.ApplyTemplate();
        FrameworkElement? arrow = arrowModule.Template?.FindName("Arrow", arrowModule) as FrameworkElement;
        Check(arrow != null, "模块菜单项模板含 Arrow 箭头部件");
        if (arrow != null)
        {
            int beforeArrow = live.Steps.Count;
            arrowModule.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            {
                RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent,
                Source = arrow,
            });
            var arrowUp = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            {
                RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent,
                Source = arrow,
            };
            arrowModule.RaiseEvent(arrowUp);
            PumpFor(editor, 30);
            Check(arrowUp.Handled && arrowModule.IsSubmenuOpen, "点箭头只展开操作子菜单");
            Check(live.Steps.Count == beforeArrow && Field(editor, "_frame") == null,
                "点箭头不插入默认操作");
        }
        if (arrowMenu.IsOpen) arrowMenu.IsOpen = false;
        PumpFor(editor, 40);

        // --- 过期守卫：模块点击后马上关窗，动作丢弃 ---
        var staleProgram = new ActionProgram { Name = "模块菜单关窗丢弃" };
        var staleEditor = new ActionEditorWindow("冒烟", new ActionDto { Name = "模块菜单关窗丢弃", Program = staleProgram });
        staleEditor.Show();
        staleEditor.UpdateLayout();
        var staleLive = (ActionProgram?)Field(staleEditor, "_program");
        var staleList = (ListBox?)Field(staleEditor, "StepList");
        if (staleLive != null && staleList != null)
        {
            ContextMenu staleMenu = BuildAndOpenBlankMenu(staleEditor, staleList);
            MenuItem staleModule = FindInsertModule(staleMenu, "在末尾插入动作单元", "屏幕与图片", "图片");
            SimulateMenuLeafClick(staleMenu, staleModule);
            staleEditor.GetType().GetField("_saved", Any)?.SetValue(staleEditor, true);
            staleEditor.Close();
            PumpFor(editor, 450);
            Check(staleLive.Steps.Count == 0, "模块菜单关窗后过期添加动作被丢弃");
        }

        editor.GetType().GetField("_saved", Any)?.SetValue(editor, true);
        editor.Close();
    }

    private static ContextMenu BuildAndOpenBlankMenu(ActionEditorWindow editor, ListBox stepList)
    {
        var menu = (ContextMenu)CallResult(editor, "BuildStepMenu", (StepRow?)null)!;
        menu.PlacementTarget = stepList;
        menu.IsOpen = true;
        editor.UpdateLayout();
        PumpFor(editor, 80);
        return menu;
    }

    /// <summary>插入动作单元子菜单：父项、分类、模块、操作叶子 / 例外叶子都必须有非空字形，字体走统一图标字体。</summary>
    private static void CheckInsertMenuGlyphs(ContextMenu menu, string insertHeader)
    {
        MenuItem root = menu.Items.OfType<MenuItem>().First(i => (i.Header as string) == insertHeader);
        Check(IsGlyphIcon(root.Icon), "插入菜单父项有图标");
        int categories = 0, units = 0, leaves = 0, missing = 0;
        foreach (MenuItem category in root.Items.OfType<MenuItem>())
        {
            categories++;
            if (!IsGlyphIcon(category.Icon)) missing++;
            foreach (MenuItem unit in category.Items.OfType<MenuItem>())
            {
                units++;
                if (!IsGlyphIcon(unit.Icon)) missing++;
                if (!unit.HasItems) continue;
                foreach (MenuItem leaf in unit.Items.OfType<MenuItem>())
                {
                    leaves++;
                    if (!IsGlyphIcon(leaf.Icon)) missing++;
                    if (leaf.HasItems) missing++;
                }
            }
        }
        Check(categories > 0 && units > 0 && leaves > 0,
            $"插入菜单含分类、模块与操作叶子（分类 {categories}、模块/单元 {units}、叶子 {leaves}）");
        Check(missing == 0,
            $"插入菜单分类/模块/操作叶子图标全部就位（分类 {categories}、模块/单元 {units}、叶子 {leaves}、缺图标 {missing}）");
    }

    private static bool IsGlyphIcon(object? icon) =>
        icon is TextBlock { Text.Length: > 0 } tb && tb.FontFamily.Source == IconCatalog.GlyphFont.Source;

    /// <summary>
    /// 从已建好的菜单对象树里找「插入动作单元 › 分类 › 单元」叶子项。
    /// 不程序化展开子菜单（合成展开会触发 MenuCone 的指针预测锥，测试环境没有真实鼠标位置）；
    /// 叶子项的 Click 处理器与真实展开后点击的是同一个。
    /// </summary>
    private static MenuItem FindInsertUnitLeaf(ActionEditorWindow editor, ContextMenu menu,
        string insertHeader, string category, string unitName)
    {
        MenuItem root = FindInsertRoot(menu, insertHeader);
        MenuItem categoryItem = FindInsertCategory(root, category);
        return categoryItem.Items.OfType<MenuItem>().First(i => (i.Header as string) == unitName);
    }

    private static MenuItem FindInsertRoot(ContextMenu menu, string insertHeader) =>
        menu.Items.OfType<MenuItem>().First(i => (i.Header as string) == insertHeader);

    private static MenuItem FindInsertCategory(MenuItem root, string category) =>
        root.Items.OfType<MenuItem>().First(i => (i.Header as string) == category);

    private static MenuItem FindInsertModule(ContextMenu menu, string insertHeader, string category, string moduleTitle)
    {
        MenuItem categoryItem = FindInsertCategory(FindInsertRoot(menu, insertHeader), category);
        return categoryItem.Items.OfType<MenuItem>().Single(i => (string?)i.Header == moduleTitle);
    }

    private static bool SimulateMenuPreviewKey(ActionEditorWindow editor, MenuItem item, Key key)
    {
        PresentationSource source = PresentationSource.FromVisual(editor)
                                    ?? throw new InvalidOperationException("编辑器没有 PresentationSource");
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent,
            Source = item,
        };
        item.RaiseEvent(args);
        return args.Handled;
    }

    /// <summary>
    /// 模拟一次真实菜单项点击：WPF 在 PreviewClick 里先把菜单置为关闭（Popup 淡出中），
    /// 然后才把 Click 发给菜单项；重活如果同步跑在 Click 里就会卡住关闭动画。
    /// 返回 Click 回调本身耗时（毫秒）。
    /// </summary>
    private static long SimulateMenuLeafClick(ContextMenu menu, MenuItem item)
    {
        if (menu.IsOpen) menu.IsOpen = false;
        var watch = Stopwatch.StartNew();
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
        return watch.ElapsedMilliseconds;
    }

    private static void WriteEditorMenuEvidence(string name, string text)
    {
        string dir = Path.Combine(Path.GetTempPath(), "opencode", "ocr-parity", EditorMenuLagEvidenceDirName);
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, name);
        File.WriteAllText(file, text, Encoding.UTF8);
        Console.WriteLine("    editor-menu-lag evidence: " + file);
    }

    /// <summary>
    /// 块步骤（循环 / 如果 / 步骤组 / 并行）里的子步骤右键「插入动作单元」：
    /// 保存块步骤会换掉步骤对象，子步骤行必须跟着新对象的分支列表重建；
    /// 插入后模型、主步骤栏、右栏表单、撤销 / 重做、保存重开与工具箱添加都要一致。
    /// </summary>
    private static void NestedInsertMenuSection()
    {
        var kinds = new[] { "flow.repeat", "flow.forEach", "flow.while", "flow.if", "flow.if.elif", "flow.if.else", "flow.group", "flow.parallel" };
        foreach (string kind in kinds)
        {
            var block = BuildBlock(kind);
            var program = new ActionProgram { Name = "嵌套插入冒烟" };
            program.Steps.Add(Step.Of("ui.toast").WithText("text", "前"));
            program.Steps.Add(block);
            program.Steps.Add(Step.Of("ui.toast").WithText("text", "后"));
            var editor = new ActionEditorWindow("冒烟", new ActionDto { Name = "嵌套插入冒烟", Program = program });
            editor.Width = 1180;
            editor.Height = 760;
            editor.Show();
            editor.UpdateLayout();
            PumpFor(editor, 80);
            var live = (ActionProgram?)Field(editor, "_program");
            Check(live != null, $"{kind}：编辑器步骤模型可用");
            if (live == null)
            {
                editor.Close();
                continue;
            }

            Step liveBlock = live.Steps[1];
            // 通过右栏抽屉保存块步骤：原地更新同一个步骤对象，分支列表保持同一份。
            StepRow blockRow = RowsOf(editor).First(r => ReferenceEquals(r.Step, liveBlock));
            Call(editor, "EditInDrawer", blockRow);
            editor.UpdateLayout();
            PumpFor(editor, 120);
            var blockForm = (Field(editor, "DrawerHost") as ContentControl)?.Content as StepFormView;
            Check(blockForm != null, $"{kind}：打开块步骤参数表单");
            if (blockForm != null)
            {
                Call(blockForm, "Ok_Click", blockForm, new RoutedEventArgs());
                editor.UpdateLayout();
                PumpFor(editor, 80);
            }

            Step liveBlockAfter = live.Steps[1];
            Check(ReferenceEquals(liveBlock, liveBlockAfter), $"{kind}：保存块步骤原地更新同一个步骤对象");
            Check(BlockLists(liveBlockAfter).Any(list => list.Count > 0), $"{kind}：保存块步骤后子步骤仍在");

            var listBox = (ListBox?)Field(editor, "StepList");
            StepRow? childRow = listBox == null ? null : RowsOf(editor).FirstOrDefault(r =>
                r.Step != null && BlockLists(liveBlockAfter).Any(list => ReferenceEquals(list, r.Owner)));
            Check(childRow != null && BlockLists(liveBlockAfter).Any(list => ReferenceEquals(list, childRow.Owner)),
                $"{kind}：子步骤行指向保存后块步骤的分支列表");
            if (childRow == null || listBox == null)
            {
                editor.GetType().GetField("_saved", Any)?.SetValue(editor, true);
                editor.Close();
                continue;
            }

            List<Step> childOwner = childRow.Owner!;
            int childIndex = childRow.Index;
            int beforeTotal = CountAllSteps(live.Steps);
            int beforeInBlock = CountAllSteps(BlockRoot(liveBlockAfter));

            // 走真实右键处理（RowAt → BuildStepMenu），打开菜单后点「在下方插入动作单元 › 流程 › 等待」。
            listBox.ScrollIntoView(childRow);
            editor.UpdateLayout();
            PumpFor(editor, 40);
            var container = listBox.ItemContainerGenerator.ContainerFromItem(childRow) as ListBoxItem;
            if (container == null)
            {
                listBox.UpdateLayout();
                PumpFor(editor, 60);
                container = listBox.ItemContainerGenerator.ContainerFromItem(childRow) as ListBoxItem;
            }
            Check(container != null, $"{kind}：子步骤行已实化可右键");
            if (container == null)
            {
                editor.GetType().GetField("_saved", Any)?.SetValue(editor, true);
                editor.Close();
                continue;
            }

            var rightArgs = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Right)
            {
                RoutedEvent = UIElement.PreviewMouseRightButtonDownEvent,
                Source = container,
            };
            Call(editor, "StepList_PreviewMouseRightButtonDown", listBox, rightArgs);
            ContextMenu? menu = listBox.ContextMenu;
            Check(menu != null, $"{kind}：右键子步骤生成了菜单");
            if (menu == null)
            {
                editor.GetType().GetField("_saved", Any)?.SetValue(editor, true);
                editor.Close();
                continue;
            }

            MenuItem leaf = FindInsertUnitLeaf(editor, menu, "在下方插入动作单元", "流程控制", "等待");
            menu.PlacementTarget = listBox;
            menu.IsOpen = true;
            editor.UpdateLayout();
            PumpFor(editor, 60);
            SimulateMenuLeafClick(menu, leaf);
            bool inserted = PumpUntil(editor, () => CountAllSteps(live.Steps) == beforeTotal + 1, 3000);
            editor.UpdateLayout();
            PumpFor(editor, 120);
            Check(inserted, $"{kind}：右键子步骤插入动作单元后模型多一步");

            Step? newStep = childOwner.Count > childIndex + 1 ? childOwner[childIndex + 1] : null;
            Check(newStep?.Unit == "flow.delay",
                $"{kind}：新步骤插在子步骤下方（{newStep?.Unit ?? "无"}）");
            Check(live.Steps.Count == 3 && CountAllSteps(BlockRoot(liveBlockAfter)) == beforeInBlock + 1,
                $"{kind}：新步骤落在块内而不是顶层");
            Check(newStep != null && RowsOf(editor).Any(r =>
                    ReferenceEquals(r.Step, newStep) && ReferenceEquals(r.Owner, childOwner) && r.Depth == 1),
                $"{kind}：主步骤栏出现新步骤行且归属同一块内列表");
            var selectedRow = listBox.SelectedItem as StepRow;
            Check(newStep != null && selectedRow != null && ReferenceEquals(selectedRow.Step, newStep),
                $"{kind}：主步骤栏选中新步骤");
            var drawerForm = (Field(editor, "DrawerHost") as ContentControl)?.Content as StepFormView;
            var frame = Field(editor, "_frame");
            Check(drawerForm != null && Field(drawerForm, "_step") is Step formStep && formStep.Unit == "flow.delay"
                  && frame != null && newStep != null && ReferenceEquals(Prop(frame, "Original"), newStep),
                $"{kind}：右栏参数表单绑定新插入的步骤");

            // 撤销 / 重做：模型与主步骤栏同步。
            Call(editor, "Undo");
            editor.UpdateLayout();
            PumpFor(editor, 60);
            Check(CountAllSteps(live.Steps) == beforeTotal
                  && !RowsOf(editor).Any(r => r.Step?.Unit == "flow.delay" && r.Depth == 1),
                $"{kind}：撤销移除块内新步骤（模型与主步骤栏一致）");
            Call(editor, "Redo");
            editor.UpdateLayout();
            PumpFor(editor, 60);
            Check(CountAllSteps(live.Steps) == beforeTotal + 1
                  && RowsOf(editor).Any(r => r.Step?.Unit == "flow.delay" && r.Depth == 1),
                $"{kind}：重做恢复块内新步骤（模型与主步骤栏一致）");

            // 保存 / 重开（走实际 JSON 序列化）后块内新步骤仍在。
            var dto = new ActionDto { Id = "act-nested-" + kind.Replace('.', '-'), Name = "嵌套插入冒烟", Icon = "app", Program = live };
            string json = JsonSerializer.Serialize(dto, ConfigBundle.Options);
            ActionDto? reloaded = JsonSerializer.Deserialize<ActionDto>(json, ConfigBundle.Options);
            Check(reloaded?.Program != null && CountAllSteps(reloaded.Program.Steps) == beforeTotal + 1
                  && CountAllSteps(BlockRoot(reloaded.Program.Steps[1])) == beforeInBlock + 1,
                $"{kind}：保存重开后块内新步骤仍在模型中");
            if (reloaded?.Program != null)
            {
                var reopened = new ActionEditorWindow("冒烟", reloaded);
                reopened.Width = 1180;
                reopened.Height = 760;
                reopened.Show();
                reopened.UpdateLayout();
                PumpFor(reopened, 100);
                Check(RowsOf(reopened).Any(r => r.Step?.Unit == "flow.delay" && r.Depth == 1
                                                && BlockLists(((ActionProgram)Field(reopened, "_program")!).Steps[1])
                                                    .Any(list => ReferenceEquals(list, r.Owner))),
                    $"{kind}：重开编辑器主步骤栏仍显示块内新步骤");
                reopened.GetType().GetField("_saved", Any)?.SetValue(reopened, true);
                reopened.Close();
            }

            editor.GetType().GetField("_saved", Any)?.SetValue(editor, true);
            editor.Close();
            PumpFor(editor, 20);
        }

        // 同类路径：选中子步骤后从工具箱点击添加（InsertionTarget 也用 row.Owner）。
        var toolboxBlock = BuildBlock("flow.repeat");
        var toolboxProgram = new ActionProgram { Name = "工具箱嵌套添加" };
        toolboxProgram.Steps.Add(toolboxBlock);
        var toolboxEditor = new ActionEditorWindow("冒烟", new ActionDto { Name = "工具箱嵌套添加", Program = toolboxProgram });
        toolboxEditor.Width = 1180;
        toolboxEditor.Height = 760;
        toolboxEditor.Show();
        toolboxEditor.UpdateLayout();
        PumpFor(toolboxEditor, 80);
        var toolboxLive = (ActionProgram?)Field(toolboxEditor, "_program");
        if (toolboxLive != null)
        {
            Step toolboxLiveBlock = toolboxLive.Steps[0];
            StepRow toolboxBlockRow = RowsOf(toolboxEditor).First(r => ReferenceEquals(r.Step, toolboxLiveBlock));
            Call(toolboxEditor, "EditInDrawer", toolboxBlockRow);
            toolboxEditor.UpdateLayout();
            PumpFor(toolboxEditor, 120);
            var form = (Field(toolboxEditor, "DrawerHost") as ContentControl)?.Content as StepFormView;
            if (form != null)
            {
                Call(form, "Ok_Click", form, new RoutedEventArgs());
                toolboxEditor.UpdateLayout();
                PumpFor(toolboxEditor, 80);
            }
            Step toolboxBlockAfter = toolboxLive.Steps[0];
            StepRow? child = RowsOf(toolboxEditor).FirstOrDefault(r =>
                r.Step != null && BlockLists(toolboxBlockAfter).Any(list => ReferenceEquals(list, r.Owner)));
            var toolboxList = (ListBox?)Field(toolboxEditor, "StepList");
            if (child != null && toolboxList != null)
            {
                toolboxList.SelectedItems.Clear();
                toolboxList.SelectedItems.Add(child);
                int before = CountAllSteps(toolboxLive.Steps);
                Call(toolboxEditor, "AddStep", "ui.toast");
                toolboxEditor.UpdateLayout();
                PumpFor(toolboxEditor, 150);
                Check(CountAllSteps(toolboxLive.Steps) == before + 1
                      && RowsOf(toolboxEditor).Any(r => r.Step?.Unit == "ui.toast" && r.Depth == 1
                                                        && BlockLists(toolboxBlockAfter).Any(list => ReferenceEquals(list, r.Owner))),
                    "工具箱在子步骤后添加也落在块内并显示在主步骤栏");
            }
        }
        toolboxEditor.GetType().GetField("_saved", Any)?.SetValue(toolboxEditor, true);
        toolboxEditor.Close();
    }

    /// <summary>
    /// 精确复现：双击块步骤 → 修改参数（不先失焦 / 不等提交）→ 直接右键子步骤插入动作单元。
    /// 覆盖切走自动保存开 / 关、右键插入与等待自动保存「同时发生 / 先完成后 / 完全不等」三种时序、
    /// 工具箱插入同类路径，以及右键在上方 / 下方插入。
    /// </summary>
    private static void AutoSaveBlockEditInsertSection()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-selftest",
            "nested-autosave-" + Guid.NewGuid().ToString("N")[..8]);
        string previousConfigPath = ConfigStore.ConfigPath;
        try
        {
            ConfigStore.UsePathOnly(Path.Combine(root, "LTools.json"));

            // 自动保存开启：右键插入与自动保存交错（A）、等待自动保存完成后再插入（B）、
            // 参数输入后不等失焦 / 不等提交直接插入（C）。
            foreach (string kind in new[] { "flow.repeat", "flow.while", "flow.if", "flow.group" })
            {
                AutoSaveBlockInsertCase(kind, "race");
                AutoSaveBlockInsertCase(kind, "settled");
                AutoSaveBlockInsertCase(kind, "immediate");
            }

            // 修改块参数 → 直接工具箱插入子步骤（同类路径：自动保存已跑完 / 紧接着排队两种时序）。
            AutoSaveToolboxInsertCase("flow.repeat", preAutoSave: false);
            AutoSaveToolboxInsertCase("flow.if", preAutoSave: true);

            // 自动保存关闭：模型 / 主步骤栏不能出现「右栏有表单但模型没步骤」的分裂状态。
            AutoSaveOffBlockInsertCase("flow.repeat", cancelPrompt: true);
            AutoSaveOffBlockInsertCase("flow.if", cancelPrompt: false);
        }
        finally
        {
            ConfigStore.UsePathOnly(previousConfigPath);
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
            catch { /* 临时目录清理失败不影响断言 */ }
        }
    }

    private static ActionEditorWindow CreateAutoSaveBlockEditor(string kind, bool autoSaveOn, List<ActionDto> saved)
    {
        var block = BuildBlock(kind);
        var program = new ActionProgram { Name = "自动保存嵌套插入" };
        program.Steps.Add(block);
        var editor = new ActionEditorWindow("自动保存嵌套插入", new ActionDto { Name = "自动保存嵌套插入", Program = program });
        editor.AutoSaveActionHandler = dto =>
        {
            saved.Add(dto.Clone());
            return null;
        };
        editor.Width = 1180;
        editor.Height = 760;
        editor.Show();
        editor.UpdateLayout();
        PumpFor(editor, 80);
        var box = (CheckBox?)Field(editor, "AutoSaveOnLeaveBox");
        if (box != null && box.IsChecked != autoSaveOn) box.IsChecked = autoSaveOn;
        return editor;
    }

    private static void AutoSaveBlockInsertCase(string kind, string timing)
    {
        string label = $"{kind}/{timing}";
        var saved = new List<ActionDto>();
        var editor = CreateAutoSaveBlockEditor(kind, autoSaveOn: true, saved);
        try
        {
            Check((bool?)Field(editor, "_autoSaveOnLeave") == true, $"{label}：切走自动保存已开启");
            var live = (ActionProgram?)Field(editor, "_program");
            var listBox = (ListBox?)Field(editor, "StepList");
            Check(live != null && listBox != null, $"{label}：编辑器模型与步骤列表可用");
            if (live == null || listBox == null) return;

            Step liveBlock = live.Steps[0];
            StepFormView? form = DoubleClickBlockStep(editor, liveBlock);
            Check(form != null, $"{label}：双击块步骤打开右栏参数表单");
            if (form == null) return;
            Check(ReferenceEquals(Prop(Field(editor, "_frame")!, "Original"), liveBlock),
                $"{label}：参数表单绑定当前块步骤");

            string expected = EditBlockParameter(editor, form, kind);
            Check(Prop(form, "HasEdits") is true, $"{label}：修改块参数后表单进入未保存编辑态");

            if (timing == "settled")
            {
                TriggerDrawerFocusLoss(editor, form, listBox);
                Check(Prop(form, "HasEdits") is false && saved.Count >= 1
                      && BlockParamMatches(liveBlock, kind, expected),
                    $"{label}：等待自动保存完成后块参数已写回模型并落盘");
            }

            ContextMenu? menu = OpenChildRowMenu(editor, liveBlock, out StepRow? childRow, out int childIndex,
                settle: timing == "settled");
            Check(menu != null && childRow != null, $"{label}：右键块内子步骤打开菜单");
            if (menu == null || childRow == null) return;
            List<Step> childList = childRow.Owner!;
            Check(BlockLists(liveBlock).Any(list => ReferenceEquals(list, childList)),
                $"{label}：子步骤行归属块内实时分支列表");

            if (timing == "race")
            {
                // 菜单已建好（已捕获行 / 列表引用），随后失焦触发的自动保存先执行，
                // 再点菜单项；保存块参数不能把菜单手里的子步骤列表变成孤儿列表。
                TriggerDrawerFocusLoss(editor, form, listBox);
                Check(Prop(form, "HasEdits") is false && saved.Count == 1
                      && ReferenceEquals(live.Steps[0], liveBlock)
                      && BlockParamMatches(liveBlock, kind, expected),
                    $"{label}：菜单打开期间自动保存原地写回块参数");
            }
            else if (timing == "immediate")
            {
                Check(Prop(form, "HasEdits") is true && saved.Count == 0,
                    $"{label}：不等待失焦 / 自动保存，表单仍是待提交状态");
            }

            string header = timing == "immediate" ? "在上方插入动作单元" : "在下方插入动作单元";
            int beforeTotal = CountAllSteps(live.Steps);
            MenuItem leaf = FindInsertUnitLeaf(editor, menu, header, "流程控制", "等待");
            SimulateMenuLeafClick(menu, leaf);
            bool inserted = PumpUntil(editor, () => CountAllSteps(live.Steps) == beforeTotal + 1, 3000);
            editor.UpdateLayout();
            PumpFor(editor, 280);
            Check(inserted, $"{label}：右键插入动作单元后模型多一步");

            Step? newStep = childList.FirstOrDefault(s => s.Unit == "flow.delay");
            int expectedIndex = timing == "immediate" ? childIndex : childIndex + 1;
            Check(newStep != null && childList.IndexOf(newStep) == expectedIndex,
                $"{label}：新步骤进入块内子步骤列表的正确位置");
            Check(ReferenceEquals(live.Steps[0], liveBlock) && childList.Count == 2
                  && BlockLists(liveBlock).Any(list => ReferenceEquals(list, childList))
                  && BlockParamMatches(liveBlock, kind, expected),
                $"{label}：块步骤对象与子步骤列表保持有效，块参数修改不丢失");
            Check(newStep != null && RowsOf(editor).Any(r =>
                    ReferenceEquals(r.Step, newStep) && ReferenceEquals(r.Owner, childList) && r.Depth == 1),
                $"{label}：主步骤栏出现块内新步骤行");
            var selectedRow = listBox.SelectedItem as StepRow;
            Check(newStep != null && selectedRow != null && ReferenceEquals(selectedRow.Step, newStep),
                $"{label}：主步骤栏选中新步骤");
            var drawerForm = (Field(editor, "DrawerHost") as ContentControl)?.Content as StepFormView;
            var drawerFrame = Field(editor, "_frame");
            Check(drawerForm != null && Field(drawerForm, "_step") is Step formStep && formStep.Unit == "flow.delay"
                  && drawerFrame != null && newStep != null
                  && ReferenceEquals(Prop(drawerFrame, "Original"), newStep),
                $"{label}：右栏参数表单绑定新步骤");

            Check(saved.Count >= 1, $"{label}：自动保存回调已收到落盘快照");
            if (saved.Count >= 1)
            {
                ActionDto? reloaded = JsonSerializer.Deserialize<ActionDto>(
                    JsonSerializer.Serialize(saved[^1], ConfigBundle.Options), ConfigBundle.Options);
                Step? savedBlock = reloaded?.Program?.Steps.Count == 1 ? reloaded.Program.Steps[0] : null;
                Check(savedBlock != null && BlockParamMatches(savedBlock, kind, expected)
                      && BlockLists(savedBlock).Any(l => l.Any(s => s.Unit == "flow.delay")),
                    $"{label}：落盘 JSON 同时包含块参数修改与新插入的子步骤");
            }

            // 等自动保存 / 抽屉切换彻底收尾后仍无延迟提交覆盖新结构。
            PumpFor(editor, 140);
            Check(childList.Count == 2 && childList.Any(s => s.Unit == "flow.delay")
                  && RowsOf(editor).Any(r => r.Step?.Unit == "flow.delay" && r.Depth == 1
                                             && ReferenceEquals(r.Owner, childList)),
                $"{label}：等待自动保存收尾后主步骤栏与模型仍保留新步骤");

            if (timing == "race" && kind == "flow.repeat")
            {
                Call(editor, "Undo");
                editor.UpdateLayout();
                PumpFor(editor, 80);
                Check(live.Steps.Count == 1 && live.Steps[0].Body.Count == 1
                      && !RowsOf(editor).Any(r => r.Step?.Unit == "flow.delay"),
                    $"{label}：撤销移除新步骤且保留块参数修改");
                Check(BlockParamMatches(live.Steps[0], kind, expected),
                    $"{label}：撤销后块参数修改仍在");
                Call(editor, "Redo");
                editor.UpdateLayout();
                PumpFor(editor, 80);
                Check(live.Steps[0].Body.Count == 2 && live.Steps[0].Body.Any(s => s.Unit == "flow.delay")
                      && RowsOf(editor).Any(r => r.Step?.Unit == "flow.delay" && r.Depth == 1),
                    $"{label}：重做恢复新步骤");
            }
        }
        finally
        {
            editor.GetType().GetField("_saved", Any)?.SetValue(editor, true);
            editor.Close();
            PumpFor(editor, 30);
        }
    }

    private static void AutoSaveToolboxInsertCase(string kind, bool preAutoSave)
    {
        string label = $"工具箱/{kind}/preAutoSave={preAutoSave}";
        var saved = new List<ActionDto>();
        var editor = CreateAutoSaveBlockEditor(kind, autoSaveOn: true, saved);
        try
        {
            var live = (ActionProgram?)Field(editor, "_program");
            var listBox = (ListBox?)Field(editor, "StepList");
            if (live == null || listBox == null) { Check(false, $"{label}：编辑器可用"); return; }

            Step liveBlock = live.Steps[0];
            StepFormView? form = DoubleClickBlockStep(editor, liveBlock);
            Check(form != null, $"{label}：双击块步骤打开参数表单");
            if (form == null) return;
            string expected = EditBlockParameter(editor, form, kind);
            Check(Prop(form, "HasEdits") is true, $"{label}：块参数处于未保存编辑态");

            StepRow? childRow = RowsOf(editor).FirstOrDefault(r =>
                r.Step != null && BlockLists(liveBlock).Any(list => ReferenceEquals(list, r.Owner)));
            Check(childRow != null, $"{label}：找到块内子步骤行");
            if (childRow == null) return;
            List<Step> childList = childRow.Owner!;
            listBox.SelectedItems.Clear();
            listBox.SelectedItems.Add(childRow);

            var frame = Field(editor, "_frame")!;
            if (preAutoSave)
            {
                TriggerDrawerFocusLoss(editor, form, listBox);
                Check(BlockParamMatches(liveBlock, kind, expected) && saved.Count >= 1,
                    $"{label}：自动保存先完成后块参数已落盘");
            }
            else
            {
                // 失焦自动保存排队与工具箱点击紧挨着（还没有跑回调），直接插入。
                Call(editor, "OnDrawerFormLostKeyboardFocus", frame, listBox);
                Check(Prop(form, "HasEdits") is true, $"{label}：自动保存尚未执行");
            }

            int beforeTotal = CountAllSteps(live.Steps);
            Call(editor, "AddStep", "ui.toast");
            editor.UpdateLayout();
            bool inserted = PumpUntil(editor, () => CountAllSteps(live.Steps) == beforeTotal + 1, 3000);
            PumpFor(editor, 300);
            Check(inserted, $"{label}：工具箱插入后模型多一步");
            Check(childList.Count == 2 && childList[1].Unit == "ui.toast"
                  && BlockParamMatches(liveBlock, kind, expected),
                $"{label}：工具箱插入落在块内且块参数修改保留");
            Check(RowsOf(editor).Any(r => r.Step?.Unit == "ui.toast" && r.Depth == 1
                                          && ReferenceEquals(r.Owner, childList)),
                $"{label}：主步骤栏出现块内新步骤");
            var drawerForm = (Field(editor, "DrawerHost") as ContentControl)?.Content as StepFormView;
            Check(drawerForm != null && Field(drawerForm, "_step") is Step formStep && formStep.Unit == "ui.toast",
                $"{label}：右栏参数表单绑定新步骤");
            Check(saved.Count >= 1 && saved[^1].Program?.Steps.Count == 1
                  && BlockParamMatches(saved[^1].Program!.Steps[0], kind, expected)
                  && BlockLists(saved[^1].Program!.Steps[0]).Any(l => l.Any(s => s.Unit == "ui.toast")),
                $"{label}：自动保存快照包含块参数与新子步骤");
        }
        finally
        {
            editor.GetType().GetField("_saved", Any)?.SetValue(editor, true);
            editor.Close();
            PumpFor(editor, 30);
        }
    }

    private static void AutoSaveOffBlockInsertCase(string kind, bool cancelPrompt)
    {
        string label = $"自动保存关闭/{kind}/{ (cancelPrompt ? "取消切换" : "放弃并切换") }";
        var saved = new List<ActionDto>();
        var editor = CreateAutoSaveBlockEditor(kind, autoSaveOn: false, saved);
        try
        {
            Check((bool?)Field(editor, "_autoSaveOnLeave") == false, $"{label}：切走自动保存已关闭");
            var live = (ActionProgram?)Field(editor, "_program");
            var listBox = (ListBox?)Field(editor, "StepList");
            if (live == null || listBox == null) { Check(false, $"{label}：编辑器可用"); return; }

            Step liveBlock = live.Steps[0];
            StepFormView? form = DoubleClickBlockStep(editor, liveBlock);
            Check(form != null, $"{label}：双击块步骤打开参数表单");
            if (form == null) return;
            string expected = EditBlockParameter(editor, form, kind);
            Check(Prop(form, "HasEdits") is true, $"{label}：块参数处于未保存编辑态");

            ContextMenu? menu = OpenChildRowMenu(editor, liveBlock, out StepRow? childRow, out _);
            Check(menu != null && childRow != null, $"{label}：右键块内子步骤打开菜单");
            if (menu == null || childRow == null) return;
            List<Step> childList = childRow.Owner!;

            bool prompted = false;
            var timer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(20),
            };
            timer.Tick += (_, _) =>
            {
                if (prompted) return;
                ConfirmDialog? dialog = Application.Current.Windows.OfType<ConfirmDialog>()
                    .FirstOrDefault(w => w.IsVisible);
                if (dialog == null) return;
                prompted = true;
                Button? button = Field(dialog, cancelPrompt ? "CancelBtn" : "OkBtn") as Button;
                button?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            timer.Start();
            try
            {
                int beforeTotal = CountAllSteps(live.Steps);
                MenuItem leaf = FindInsertUnitLeaf(editor, menu, "在下方插入动作单元", "流程控制", "等待");
                SimulateMenuLeafClick(menu, leaf);
                bool inserted = PumpUntil(editor, () => CountAllSteps(live.Steps) == beforeTotal + 1, 3000);
                PumpFor(editor, 280);
                Check(inserted && childList.Count == 2 && childList[1].Unit == "flow.delay",
                    $"{label}：插入立即进入模型与块内子步骤列表");
                Check(RowsOf(editor).Any(r => ReferenceEquals(r.Step, childList[1])
                                              && ReferenceEquals(r.Owner, childList) && r.Depth == 1),
                    $"{label}：主步骤栏出现块内新步骤");
                Check(prompted, $"{label}：换到新步骤表单前弹出「放弃当前编辑？」确认框");
                Check(saved.Count == 0, $"{label}：关闭自动保存时不调用自动保存回调");

                var drawerForm = (Field(editor, "DrawerHost") as ContentControl)?.Content as StepFormView;
                if (cancelPrompt)
                {
                    Check(ReferenceEquals(drawerForm, form) && Prop(form, "HasEdits") is true,
                        $"{label}：取消切换保留块参数表单与未保存输入");
                    Check(!BlockParamMatches(liveBlock, kind, expected),
                        $"{label}：取消切换时块参数尚未写回模型");
                    Call(form, "Ok_Click", form, new RoutedEventArgs());
                    editor.UpdateLayout();
                    PumpFor(editor, 100);
                    Check(BlockParamMatches(liveBlock, kind, expected) && childList.Count == 2
                          && childList[1].Unit == "flow.delay",
                        $"{label}：手动保存块参数后新步骤仍在块内");
                    Check(RowsOf(editor).Any(r => r.Step?.Unit == "flow.delay" && r.Depth == 1),
                        $"{label}：手动保存后主步骤栏仍显示新步骤");
                }
                else
                {
                    Check(drawerForm != null && Field(drawerForm, "_step") is Step formStep
                          && formStep.Unit == "flow.delay",
                        $"{label}：放弃并切换后右栏表单绑定新步骤");
                    Check(childList.Count == 2 && childList[1].Unit == "flow.delay",
                        $"{label}：放弃块参数编辑不影响已插入的新步骤");
                }
            }
            finally
            {
                timer.Stop();
            }
        }
        finally
        {
            editor.GetType().GetField("_saved", Any)?.SetValue(editor, true);
            editor.Close();
            PumpFor(editor, 30);
        }
    }

    private static StepFormView? DoubleClickBlockStep(ActionEditorWindow editor, Step block)
    {
        var listBox = (ListBox?)Field(editor, "StepList");
        if (listBox == null) return null;
        StepRow? row = RowsOf(editor).FirstOrDefault(r => ReferenceEquals(r.Step, block));
        if (row == null) return null;
        listBox.ScrollIntoView(row);
        editor.UpdateLayout();
        PumpFor(editor, 30);
        var container = listBox.ItemContainerGenerator.ContainerFromItem(row) as ListBoxItem;
        if (container == null)
        {
            listBox.UpdateLayout();
            PumpFor(editor, 50);
            container = listBox.ItemContainerGenerator.ContainerFromItem(row) as ListBoxItem;
        }
        if (container == null) return null;
        var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
        {
            RoutedEvent = Control.MouseDoubleClickEvent,
            Source = container,
        };
        Call(editor, "StepList_MouseDoubleClick", listBox, args);
        editor.UpdateLayout();
        PumpFor(editor, 140);
        return (Field(editor, "DrawerHost") as ContentControl)?.Content as StepFormView;
    }

    private static string EditBlockParameter(ActionEditorWindow editor, StepFormView form, string kind)
    {
        var skip = new HashSet<string>(StringComparer.Ordinal)
        {
            "DelayBox", "RetryBox", "RetryDelayBox", "NoteBox",
        };
        var boxes = FindAll<TextBox>(form).Where(t => t.IsVisible && !skip.Contains(t.Name)).ToList();
        string expected;
        switch (kind)
        {
            case "flow.repeat":
                expected = "5";
                if (boxes.Count > 0) boxes[0].Text = expected;
                break;
            case "flow.group":
                expected = "自动保存分组";
                if (boxes.Count > 0) boxes[0].Text = expected;
                break;
            case "flow.while":
                expected = "while-left";
                if (boxes.Count > 0) boxes[0].Text = expected;
                if (boxes.Count > 1) boxes[1].Text = "while-right";
                break;
            case "flow.if":
                expected = "if-left";
                if (boxes.Count > 0) boxes[0].Text = expected;
                if (boxes.Count > 1) boxes[1].Text = "if-right";
                break;
            default:
                expected = "";
                break;
        }
        editor.UpdateLayout();
        PumpFor(editor, 30);
        return expected;
    }

    private static bool BlockParamMatches(Step block, string kind, string expected)
    {
        switch (kind)
        {
            case "flow.repeat":
                return block.In.TryGetValue("count", out StepArg? count)
                       && count.Literal.AsText() == expected;
            case "flow.group":
                return block.In.TryGetValue("title", out StepArg? title)
                       && title.Literal.AsText() == expected;
            case "flow.while":
                return block.When.Rows.Count > 0
                       && block.When.Rows[0].Left?.Literal.AsText() == expected
                       && block.When.Rows[0].Right?.Literal.AsText() == "while-right";
            case "flow.if":
                return block.When.Rows.Count > 0
                       && block.When.Rows[0].Left?.Literal.AsText() == expected
                       && block.When.Rows[0].Right?.Literal.AsText() == "if-right";
            default:
                return true;
        }
    }

    private static ContextMenu? OpenChildRowMenu(ActionEditorWindow editor, Step block,
        out StepRow? childRow, out int childIndex, bool settle = true)
    {
        childRow = null;
        childIndex = -1;
        var listBox = (ListBox?)Field(editor, "StepList");
        if (listBox == null) return null;
        childRow = RowsOf(editor).FirstOrDefault(r =>
            r.Step != null && BlockLists(block).Any(list => ReferenceEquals(list, r.Owner)));
        if (childRow == null) return null;
        childIndex = childRow.Index;
        listBox.ScrollIntoView(childRow);
        editor.UpdateLayout();
        PumpFor(editor, 30);
        var container = listBox.ItemContainerGenerator.ContainerFromItem(childRow) as ListBoxItem;
        if (container == null)
        {
            listBox.UpdateLayout();
            PumpFor(editor, 50);
            container = listBox.ItemContainerGenerator.ContainerFromItem(childRow) as ListBoxItem;
        }
        if (container == null) return null;
        var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Right)
        {
            RoutedEvent = UIElement.PreviewMouseRightButtonDownEvent,
            Source = container,
        };
        Call(editor, "StepList_PreviewMouseRightButtonDown", listBox, args);
        ContextMenu? menu = listBox.ContextMenu;
        if (menu == null) return null;
        menu.PlacementTarget = listBox;
        menu.IsOpen = true;
        editor.UpdateLayout();
        if (settle) PumpFor(editor, 40);
        return menu;
    }

    private static void TriggerDrawerFocusLoss(ActionEditorWindow editor, StepFormView form, FrameworkElement nextFocus)
    {
        var frame = Field(editor, "_frame");
        Call(editor, "OnDrawerFormLostKeyboardFocus", frame, nextFocus);
        PumpFor(editor, 80);
    }

    private static Step BuildBlock(string kind)
    {
        Step child = Step.Of("ui.toast").WithText("text", "块内子步骤");
        switch (kind)
        {
            case "flow.repeat":
            {
                var step = Step.Of("flow.repeat").With("count", StepArg.FromNumber(2));
                step.Body.Add(child);
                return step;
            }
            case "flow.forEach":
            {
                var step = Step.Of("flow.forEach");
                step.Body.Add(child);
                return step;
            }
            case "flow.while":
            {
                var step = Step.Of("flow.while");
                step.Body.Add(child);
                return step;
            }
            case "flow.if":
            {
                var step = Step.Of("flow.if");
                step.Then.Add(child);
                return step;
            }
            case "flow.if.elif":
            {
                var step = Step.Of("flow.if");
                step.Then.Add(Step.Of("ui.toast").WithText("text", "真"));
                var branch = new Branch();
                branch.Steps.Add(child);
                step.Elif.Add(branch);
                return step;
            }
            case "flow.if.else":
            {
                var step = Step.Of("flow.if");
                step.Then.Add(Step.Of("ui.toast").WithText("text", "真"));
                step.Else.Add(child);
                return step;
            }
            case "flow.group":
            {
                var step = Step.Of("flow.group");
                step.Body.Add(child);
                return step;
            }
            case "flow.parallel":
            {
                var step = Step.Of("flow.parallel");
                var branch = new ParallelBranch { Name = "分支 1" };
                branch.Steps.Add(child);
                step.Branches.Add(branch);
                return step;
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(kind));
        }
    }

    private static List<List<Step>> BlockLists(Step block)
    {
        var lists = new List<List<Step>> { block.Then, block.Else, block.Body };
        lists.AddRange(block.Elif.Select(b => b.Steps));
        lists.AddRange(block.Branches.Select(b => b.Steps));
        return lists;
    }

    private static Step BlockRoot(Step block) => block;

    private static int CountAllSteps(Step step) => 1 + BlockLists(step).Sum(list => list.Sum(CountAllSteps));

    private static int CountAllSteps(List<Step> steps) => steps.Sum(CountAllSteps);
}
