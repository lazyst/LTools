using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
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
        MenuItem delayLeaf = FindInsertUnitLeaf(editor, menu, "在末尾插入动作单元", "流程", "等待");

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

            MenuItem aboveLeaf = FindInsertUnitLeaf(rowEditor, rowMenu, "在上方插入动作单元", "流程", "等待");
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
            MenuItem staleLeaf = FindInsertUnitLeaf(staleEditor, staleMenu, "在末尾插入动作单元", "流程", "等待");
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
            MenuItem switchLeaf = FindInsertUnitLeaf(switchEditor, switchMenu, "在末尾插入动作单元", "流程", "等待");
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

    private static ContextMenu BuildAndOpenBlankMenu(ActionEditorWindow editor, ListBox stepList)
    {
        var menu = (ContextMenu)CallResult(editor, "BuildStepMenu", (StepRow?)null)!;
        menu.PlacementTarget = stepList;
        menu.IsOpen = true;
        editor.UpdateLayout();
        PumpFor(editor, 80);
        return menu;
    }

    /// <summary>插入动作单元子菜单：父项、每个分类、每个单元都必须有非空字形，字体走统一图标字体。</summary>
    private static void CheckInsertMenuGlyphs(ContextMenu menu, string insertHeader)
    {
        MenuItem root = menu.Items.OfType<MenuItem>().First(i => (i.Header as string) == insertHeader);
        Check(IsGlyphIcon(root.Icon), "插入菜单父项有图标");
        int categories = 0, units = 0, missing = 0;
        foreach (MenuItem category in root.Items.OfType<MenuItem>())
        {
            categories++;
            if (!IsGlyphIcon(category.Icon)) missing++;
            foreach (MenuItem unit in category.Items.OfType<MenuItem>())
            {
                units++;
                if (!IsGlyphIcon(unit.Icon)) missing++;
            }
        }
        Check(categories > 0 && units > 0, "插入菜单含分类与动作单元");
        Check(missing == 0, $"插入菜单分类与单元图标全部就位（分类 {categories}、单元 {units}、缺图标 {missing}）");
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
        MenuItem root = menu.Items.OfType<MenuItem>().First(i => (i.Header as string) == insertHeader);
        MenuItem categoryItem = root.Items.OfType<MenuItem>().First(i => (i.Header as string) == category);
        return categoryItem.Items.OfType<MenuItem>().First(i => (i.Header as string) == unitName);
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
}
