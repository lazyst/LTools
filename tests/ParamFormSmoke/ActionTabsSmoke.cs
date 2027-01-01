using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LTools.Config;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Views;
using LTools.Views.Controls;

namespace ParamFormSmoke;

internal static partial class Program
{
    private const string EvidenceDirName = "action-editor-tabs";

    private static void ActionTabsHelpSection()
    {
        var program = new ActionProgram
        {
            Name = "四页签冒烟",
            Description = "原始说明",
            StepDefaults = new ActionStepDefaults
            {
                OnFail = FailMode.@continue,
                DelayMs = 180,
                Retry = 2,
                RetryDelayMs = 700,
            },
        };
        for (int i = 0; i < 60; i++)
            program.Variables.Add(new VariableDef { Key = "v" + i, Type = ValueKind.text });
        program.Steps.Add(Step.Of("flow.set").WithText("name", "v0").WithText("value", "1"));

        var editor = new ActionEditorWindow("冒烟", new ActionDto { Name = "四页签", Program = program });
        editor.Width = 1280;
        editor.Height = 760;
        editor.Show();
        editor.UpdateLayout();
        PumpFor(editor, 160);

        var live = (ActionProgram?)Field(editor, "_program");
        Check(live != null && live.Variables.Count == 60, "编辑器载入 60 个变量与 1 步");
        if (live == null) { editor.Close(); return; }

        var basicTab = (RadioButton?)Field(editor, "BasicTab");
        var variablesTab = (RadioButton?)Field(editor, "VariablesTab");
        var runTab = (RadioButton?)Field(editor, "RunTab");
        var paramsTab = (RadioButton?)Field(editor, "ParamsTab");
        Check(basicTab != null && variablesTab != null && runTab != null && paramsTab != null,
            "右栏四个页签都存在");
        if (basicTab == null || variablesTab == null || runTab == null || paramsTab == null)
        {
            editor.Close();
            return;
        }

        Check((string?)basicTab.Content == "基本" && (string?)variablesTab.Content == "变量"
              && (string?)runTab.Content == "运行" && (string?)paramsTab.Content == "参数",
            "页签顺序为 基本｜变量｜运行｜参数");
        Check(variablesTab.IsChecked == true, "默认选中「变量」页");

        var basicPage = (ScrollViewer?)Field(editor, "BasicPage");
        var variablesPage = (ScrollViewer?)Field(editor, "VariablesPage");
        var runPage = (ScrollViewer?)Field(editor, "RunPage");
        var paramsPage = (Grid?)Field(editor, "ParamsPage");
        var emptyHint = (TextBlock?)Field(editor, "ParamsEmptyHint");
        Check(basicPage != null && variablesPage != null && runPage != null && paramsPage != null
              && emptyHint != null, "四个页面与参数空状态提示都存在");
        if (basicPage == null || variablesPage == null || runPage == null || paramsPage == null
            || emptyHint == null)
        {
            editor.Close();
            return;
        }

        // 选中页签只用主色下划线与主色加粗；未选中无下划线。
        void UpdatePages() => editor.UpdateLayout();
        void CheckActive(RadioButton active, FrameworkElement page)
        {
            editor.UpdateLayout();
            var primary = Application.Current.TryFindResource("PrimaryBrush") as SolidColorBrush;
            Check(page.Visibility == Visibility.Visible, $"「{active.Content}」页显示");
            Check(active.IsChecked == true, $"「{active.Content}」页签选中");
            var underline = active.Template.FindName("Underline", active) as Border;
            var bg = underline?.Background as SolidColorBrush;
            Check(primary != null && bg != null && bg.Color == primary.Color,
                $"「{active.Content}」选中用主色下划线");
            Check(active.FontWeight == FontWeights.SemiBold, $"「{active.Content}」选中加粗");
        }

        // 基本页：名称 / 说明 / 图标，切页保留输入。
        var descBox = (TextBox?)Field(editor, "DescriptionBox");
        var nameBox = (TextBox?)Field(editor, "NameBox");
        basicTab.IsChecked = true;
        UpdatePages();
        CheckActive(basicTab, basicPage);
        Check(basicPage.Visibility == Visibility.Visible && variablesPage.Visibility == Visibility.Collapsed
              && runPage.Visibility == Visibility.Collapsed && paramsPage.Visibility == Visibility.Collapsed,
            "切「基本」只显示基本页");
        Check(nameBox != null && descBox != null, "基本页有名称与说明输入");
        if (descBox != null) descBox.Text = "改过的说明输入";
        SaveEvidence(editor, "01-basic-tab.png");

        // 变量页：长变量列表滚动位置与输入在切页后保留，且不触发校验。
        variablesTab.IsChecked = true;
        UpdatePages();
        CheckActive(variablesTab, variablesPage);
        Check(variablesPage.ScrollableHeight > 40, $"变量很多时变量页可滚动（{variablesPage.ScrollableHeight:F0}px）");
        variablesPage.ScrollToVerticalOffset(180);
        PumpFor(editor, 80);
        double scrollBefore = variablesPage.VerticalOffset;
        Check(scrollBefore > 20, $"变量页已滚动（{scrollBefore:F0}）");
        SaveEvidence(editor, "02-variables-tab-long-list.png");

        int issueBefore = RowsOf(editor).Select(r => r.IssueMark ?? "").Aggregate("", (a, b) => a + "|" + b).GetHashCode();
        runTab.IsChecked = true;
        UpdatePages();
        CheckActive(runTab, runPage);
        Check(descBox?.Text == "改过的说明输入", "切换到运行页不丢基本页输入");
        variablesTab.IsChecked = true;
        UpdatePages();
        Check(Math.Abs(variablesPage.VerticalOffset - scrollBefore) < 2,
            $"切回变量页滚动位置保留（{variablesPage.VerticalOffset:F0} vs {scrollBefore:F0}）");
        Check(descBox?.Text == "改过的说明输入", "切回基本页输入仍在");
        int issueAfter = RowsOf(editor).Select(r => r.IssueMark ?? "").Aggregate("", (a, b) => a + "|" + b).GetHashCode();
        Check(issueBefore == issueAfter, "切页不触发校验、不改行首问题标记");

        // 参数页：没有步骤时显示空状态提示，不弹回变量页。
        paramsTab.IsChecked = true;
        UpdatePages();
        CheckActive(paramsTab, paramsPage);
        Check(emptyHint.Visibility == Visibility.Visible, "未选中步骤时参数页显示空状态提示");
        Check((Field(editor, "DrawerHost") as ContentControl)?.Content == null, "参数页空状态时没有表单");
        SaveEvidence(editor, "03-params-empty.png");

        // 运行页：两组结构与帮助图标。
        runTab.IsChecked = true;
        UpdatePages();
        var residentSection = (StackPanel?)Field(editor, "ResidentSection");
        var defaultsGroup = (StackPanel?)Field(editor, "StepDefaultsGroup");
        var subHint = (TextBlock?)Field(editor, "RunSubHint");
        Check(residentSection?.Visibility == Visibility.Visible, "动作模式下显示「常驻运行」分组");
        Check(defaultsGroup?.Visibility == Visibility.Visible, "动作模式下显示「步骤默认选项」分组");
        Check(subHint?.Visibility == Visibility.Collapsed, "动作模式下不显示子动作提示");

        var runIcons = FindAll<HelpIcon>(runPage);
        Check(runIcons.Count >= 7, $"运行页各需解释项都配了帮助图标（实际 {runIcons.Count} 个）");
        Check(runIcons.All(i => !string.IsNullOrWhiteSpace(i.Tip)), "运行页帮助图标都有文案");
        Check(runIcons.All(i => i.Width == 16 && i.Height == 16 && !i.Focusable),
            "帮助图标是 16×16 圆圈问号且不抢焦点");
        Check(runIcons.Any(i => i.Tip.Contains("常驻运行", StringComparison.Ordinal)
                                && i.Tip.Contains("不随步骤覆盖", StringComparison.Ordinal)),
            "常驻运行说明语义并写清不随步骤覆盖");
        Check(runIcons.Any(i => i.Tip.Contains("值守", StringComparison.Ordinal)), "值守有说明");
        Check(runIcons.Any(i => i.Tip.Contains("退避", StringComparison.Ordinal)), "退避有说明");
        Check(runIcons.Any(i => i.Tip.Contains("动作级默认：每步执行后等待的时长", StringComparison.Ordinal)
                                && i.Tip.Contains("步骤级的执行后等待可以覆盖它", StringComparison.Ordinal)),
            "执行后等待说明包含动作级默认与步骤可覆盖两层语义");
        Check(runIcons.Any(i => i.Tip.Contains("失败时", StringComparison.Ordinal)
                                && i.Tip.Contains("步骤级", StringComparison.Ordinal)), "失败时说明写清步骤可覆盖");
        Check(runIcons.Any(i => i.Tip.Contains("失败时重试", StringComparison.Ordinal)
                                && i.Tip.Contains("覆盖", StringComparison.Ordinal)), "失败时重试说明写清步骤可覆盖");
        Check(runIcons.Any(i => i.Tip.Contains("重试间隔", StringComparison.Ordinal)
                                && i.Tip.Contains("覆盖", StringComparison.Ordinal)), "重试间隔说明写清步骤可覆盖");
        Check(runIcons.All(i => !ToolTipService.GetIsEnabled(i)), "帮助图标自行开关提示，不由 ToolTipService 重复弹出");
        Check(runIcons.All(i => (i.ToolTip as ToolTip)?.StaysOpen == true),
            "帮助图标提示保持 StaysOpen=true，不由 Popup 抢鼠标捕获");

        HelpIcon delayHelp = runIcons.First(i => i.Tip.Contains("每步执行后等待的时长", StringComparison.Ordinal));
        Check(!delayHelp.IsTipOpen, "默认不显示帮助提示");
        SaveEvidence(editor, "04-run-tab-groups.png");
        HoverIcon(editor, delayHelp);
        Check(delayHelp.IsTipOpen, "鼠标悬停帮助图标在鼠标旁显示说明");
        var delayTip = delayHelp.ToolTip as ToolTip;
        Check(delayTip != null && delayTip.Placement == PlacementMode.Mouse
              && delayTip.Content is TextBlock delayTipText && delayTipText.Text == delayHelp.Tip,
            "悬停提示内容与 Tip 一致且跟随鼠标位置");
        Check(delayTip?.Content is TextBlock wrapText && wrapText.TextWrapping == TextWrapping.Wrap
              && wrapText.MaxWidth <= 260,
            "说明自动换行，宽度不超过右栏");
        var delayPopup = delayTip == null ? null
            : delayTip.GetType().GetField("_parentPopup", Any)?.GetValue(delayTip) as Popup;
        Check(delayTip?.StaysOpen == true && delayPopup?.StaysOpen == true && Mouse.Captured == null,
            "悬停提示打开后不抢鼠标捕获（不会触发 MouseLeave→隐藏→重开的闪退循环）");
        // 超过原来「闪一下就消失」的时间窗仍保持可见。
        PumpFor(editor, 1100);
        Check(delayHelp.IsTipOpen, "鼠标停留超过 1 秒提示仍保持显示");
        if (delayTip != null)
        {
            FrameworkElement content = (FrameworkElement)editor.Content;
            Point iconCenter = delayHelp.TransformToAncestor(content)
                .Transform(new Point(delayHelp.ActualWidth / 2, delayHelp.ActualHeight / 2));
            Point paneTL = runPage.TransformToAncestor(content).Transform(new Point(0, 0));
            Point paneBR = runPage.TransformToAncestor(content)
                .Transform(new Point(runPage.ActualWidth, runPage.ActualHeight));
            double tipLeft = iconCenter.X + delayTip.HorizontalOffset;
            double tipTop = iconCenter.Y + delayTip.VerticalOffset;
            double tipRight = tipLeft + delayTip.ActualWidth;
            double tipBottom = tipTop + delayTip.ActualHeight;
            Check(tipLeft >= paneTL.X - 1 && tipTop >= paneTL.Y - 1
                  && tipRight <= paneBR.X + 1 && tipBottom <= paneBR.Y + 1,
                $"悬停说明夹在右栏内（tip {tipLeft:F0},{tipTop:F0}-{tipRight:F0},{tipBottom:F0} / 栏 {paneTL.X:F0},{paneTL.Y:F0}-{paneBR.X:F0},{paneBR.Y:F0}）");
        }
        SaveEvidence(editor, "05-run-delay-help-hover.png", delayHelp);
        LeaveIcon(editor, delayHelp);
        Check(!delayHelp.IsTipOpen, "鼠标移开帮助提示立即消失");
        PumpFor(editor, 260);
        Check(!delayHelp.IsTipOpen && delayPopup?.IsOpen != true && Mouse.Captured == null,
            "鼠标移开后提示不残留、不再补开一次");

        // 切页把图标藏起来时提示也收起（不在切页 / 重建后残留）。
        HoverIcon(editor, delayHelp);
        Check(delayHelp.IsTipOpen, "再次悬停重新显示说明");
        variablesTab.IsChecked = true;
        UpdatePages();
        PumpFor(editor, 60);
        Check(!delayHelp.IsTipOpen, "图标随页面隐藏时帮助提示收起");
        runTab.IsChecked = true;
        UpdatePages();
        editor.UpdateLayout();
        Check(!delayHelp.IsTipOpen, "切回页面不会自动补开帮助提示");

        // 步骤参数页：打开步骤自动切到参数页；没有「跟随动作」复选框，留空 / 第一项 = 跟随动作默认。
        Call(editor, "OpenRootEdit", live.Steps[0], live.Steps, 0, false);
        editor.UpdateLayout();
        PumpFor(editor, 120);
        Check(paramsTab.IsChecked == true && paramsPage.Visibility == Visibility.Visible,
            "编辑步骤自动切到「参数」页");
        Check(emptyHint.Visibility == Visibility.Collapsed, "有步骤表单时隐藏参数空状态提示");
        var form = (Field(editor, "DrawerHost") as ContentControl)?.Content as StepFormView;
        Check(form != null, "参数页显示 StepFormView");
        if (form == null) { editor.Close(); return; }

        Check(Field(form, "FailFollow") == null && Field(form, "DelayFollow") == null
              && Field(form, "RetryFollow") == null && Field(form, "RetryDelayFollow") == null,
            "步骤选项不再有「跟随动作」复选框");
        var failBox = (ComboBox)Field(form, "FailBox")!;
        var delayBox = (TextBox)Field(form, "DelayBox")!;
        var retryBox = (TextBox)Field(form, "RetryBox")!;
        var retryDelayBox = (TextBox)Field(form, "RetryDelayBox")!;
        var failHint = (TextBlock)Field(form, "FailDefaultHint")!;
        var delayHint = (TextBlock)Field(form, "DelayDefaultHint")!;
        var retryHint = (TextBlock)Field(form, "RetryDefaultHint")!;
        var retryDelayHint = (TextBlock)Field(form, "RetryDelayDefaultHint")!;
        var retryOnRow = (Grid)Field(form, "RetryOnRow")!;
        Check(failBox.SelectedIndex == 0, "未显式设置的失败时选中「跟随动作默认」（第一项）");
        Check(delayBox.Text == "" && retryBox.Text == "" && retryDelayBox.Text == "",
            "未显式设置的三个数字项输入为空（跟随动作默认）");
        Check(TextBoxPlaceholder.GetText(delayBox) == "180"
              && TextBoxPlaceholder.GetText(retryBox) == "2"
              && TextBoxPlaceholder.GetText(retryDelayBox) == "700",
            "空输入框占位显示动作级默认值（180 / 2 / 700）");
        Check(failHint.Visibility == Visibility.Visible
              && failHint.Text.Contains("记录错误后继续下一步", StringComparison.Ordinal),
            $"失败时提示写明第一项跟随的动作默认（{failHint.Text}）");
        Check(delayHint.Visibility == Visibility.Visible
              && delayHint.Text == "留空跟随动作默认：180 毫秒（填了即覆盖）",
            $"执行后等待提示写明留空跟随的动作默认（{delayHint.Text}）");
        Check(retryHint.Visibility == Visibility.Visible
              && retryHint.Text == "留空跟随动作默认：2 次（填了即覆盖）",
            $"失败时重试提示写明留空跟随的动作默认（{retryHint.Text}）");
        Check(retryDelayHint.Visibility == Visibility.Visible
              && retryDelayHint.Text == "留空跟随动作默认：700 毫秒（填了即覆盖）",
            $"重试间隔提示写明留空跟随的动作默认（{retryDelayHint.Text}）");
        Check(retryOnRow.Visibility == Visibility.Visible,
            "重试次数留空但动作默认重试 2 次时，「只重试」行仍显示");
        retryBox.Text = "0";
        PumpFor(editor, 40);
        Check(retryOnRow.Visibility == Visibility.Collapsed, "显式填重试次数 0 时收起「只重试」行");
        retryBox.Text = "";
        PumpFor(editor, 40);
        Check(retryOnRow.Visibility == Visibility.Visible, "清空重试次数回到跟随默认后「只重试」行重新显示");

        var formIcons = FindAll<HelpIcon>(form);
        Check(formIcons.Count >= 5, $"步骤选项与有继承关系的项都带帮助图标（{formIcons.Count} 个）");
        Check(formIcons.Any(i => i.Tip.Contains("步骤级「执行后等待」", StringComparison.Ordinal)
                                 && i.Tip.Contains("留空跟随动作默认", StringComparison.Ordinal)
                                 && i.Tip.Contains("覆盖动作默认", StringComparison.Ordinal)),
            "步骤执行后等待帮助写清留空跟随 / 填了覆盖");
        Check(formIcons.Any(i => i.Tip.Contains("只重试", StringComparison.Ordinal) || i.Tip.Contains("留空", StringComparison.Ordinal)),
            "只重试有说明");
        SaveEvidence(editor, "06-params-follow.png");

        // 运行页改动作默认 → 已打开表单的占位 / 提示实时刷新，且不丢输入、不丢表单。
        runTab.IsChecked = true;
        editor.UpdateLayout();
        var defaultDelayBox = (TextBox)Field(editor, "DefaultDelayBox")!;
        defaultDelayBox.Text = "350";
        editor.UpdateLayout();
        PumpFor(editor, 60);
        Check(live.StepDefaults.DelayMs == 350, $"运行页改执行后等待写入动作默认（{live.StepDefaults.DelayMs}）");
        Check(delayHint.Text == "留空跟随动作默认：350 毫秒（填了即覆盖）",
            $"已打开表单默认提示实时更新（{delayHint.Text}）");
        Check(TextBoxPlaceholder.GetText(delayBox) == "350", "已打开表单占位值同步成 350");
        Check((Field(editor, "DrawerHost") as ContentControl)?.Content is StepFormView f && ReferenceEquals(f, form),
            "改运行页默认不丢已打开的参数表单");

        paramsTab.IsChecked = true;
        editor.UpdateLayout();
        delayBox.Text = "0";
        PumpFor(editor, 60);
        Call(form, "Ok_Click", form, new RoutedEventArgs());
        editor.UpdateLayout();
        PumpFor(editor, 60);
        Step savedStep = live.Steps[0];
        Check(savedStep.DelayMs == 0, $"显式设置 0 覆盖动作默认并落回步骤（实际 {savedStep.DelayMs}）");
        Check(savedStep.OnFail == null && savedStep.Retry == null && savedStep.RetryDelayMs == null,
            "留空 / 第一项的字段仍为 null（跟随动作）");
        SaveEvidence(editor, "07-params-override.png");

        // 再清空执行后等待并保存：留空 = 回到跟随动作默认（null）。
        delayBox.Text = "";
        PumpFor(editor, 40);
        Call(form, "Ok_Click", form, new RoutedEventArgs());
        editor.UpdateLayout();
        PumpFor(editor, 60);
        Check(live.Steps[0].DelayMs == null, $"清空执行后等待再保存 = 跟随动作默认（实际 {live.Steps[0].DelayMs}）");

        // 步骤帮助图标悬停截图。
        Check(formIcons.All(i => (i.ToolTip as ToolTip)?.StaysOpen == true),
            "步骤表单帮助图标同样保持 StaysOpen=true");
        var stepDelayHelp = formIcons.First(i => i.Tip.Contains("步骤级「执行后等待」", StringComparison.Ordinal));
        HoverIcon(editor, stepDelayHelp);
        Check(stepDelayHelp.IsTipOpen, "步骤表单帮助图标悬停显示说明");
        PumpFor(editor, 500);
        Check(stepDelayHelp.IsTipOpen && Mouse.Captured == null, "步骤表单帮助提示停留时不闪退、不抢鼠标");
        SaveEvidence(editor, "08-params-help-hover.png", stepDelayHelp);
        LeaveIcon(editor, stepDelayHelp);
        Check(!stepDelayHelp.IsTipOpen, "步骤表单帮助图标移开关闭");

        editor.GetType().GetField("_saved", Any)?.SetValue(editor, true);
        editor.Close();

        // 子动作模式：隐藏常驻 / 步骤默认控件并显示提示。
        var subEditor = ActionEditorWindow.ForSubAction("冒烟", new SubActionDef { Name = "子动作冒烟" });
        subEditor.Width = 1100;
        subEditor.Height = 680;
        subEditor.Show();
        subEditor.UpdateLayout();
        PumpFor(subEditor, 120);
        var subRunTab = (RadioButton?)Field(subEditor, "RunTab");
        if (subRunTab != null)
        {
            subRunTab.IsChecked = true;
            subEditor.UpdateLayout();
        }
        Check((Field(subEditor, "ResidentSection") as StackPanel)?.Visibility == Visibility.Collapsed,
            "子动作模式隐藏常驻运行分组");
        Check((Field(subEditor, "StepDefaultsGroup") as StackPanel)?.Visibility == Visibility.Collapsed,
            "子动作模式隐藏步骤默认选项分组");
        Check((Field(subEditor, "RunSubHint") as TextBlock)?.Visibility == Visibility.Visible,
            "子动作模式显示没有动作级默认的提示");
        SaveEvidence(subEditor, "09-subaction-run-tab.png");
        subEditor.GetType().GetField("_saved", Any)?.SetValue(subEditor, true);
        subEditor.Close();

        EditorDoubleClickAndNameValidationSection();
    }

    /// <summary>
    /// 两项交互回归：① 双击（与 ✎ / Enter / 右键编辑同一入口 EditSelected）抽屉当前步骤时，
    /// 无论右栏在看哪个页签或被收起，都要展开右栏并切回「参数」，且不重建表单、不丢未保存输入；
    /// ② 名称为空保存时切到「基本」页、展开右栏、聚焦名称框并标红，输入 / 切目标后清理错误态。
    /// </summary>
    private static void EditorDoubleClickAndNameValidationSection()
    {
        // ——— ① 双击当前步骤回「参数」页 ———
        var stepProgram = new ActionProgram { Name = "交互回归" };
        stepProgram.Steps.Add(new Step { Unit = "flow.delay", In = { ["ms"] = StepArg.FromNumber(100) } });
        stepProgram.Steps.Add(new Step { Unit = "flow.delay", In = { ["ms"] = StepArg.FromNumber(200) } });
        var editor = new ActionEditorWindow("冒烟", new ActionDto { Name = "交互回归", Program = stepProgram });
        editor.Width = 1280;
        editor.Height = 760;
        editor.Show();
        editor.UpdateLayout();
        PumpFor(editor, 120);

        var basicTab = (RadioButton?)Field(editor, "BasicTab");
        var runTab = (RadioButton?)Field(editor, "RunTab");
        var paramsTab = (RadioButton?)Field(editor, "ParamsTab");
        var basicPage = (ScrollViewer?)Field(editor, "BasicPage");
        var paramsPage = (Grid?)Field(editor, "ParamsPage");
        var host = (ContentControl?)Field(editor, "DrawerHost");
        var right = (ColumnDefinition?)Field(editor, "RightColumn");
        var stepRows = RowsOf(editor);
        Check(basicTab != null && runTab != null && paramsTab != null && basicPage != null
              && paramsPage != null && host != null && right != null && stepRows.Count == 2,
            "双击 / 页签回归窗口已就绪");
        if (basicTab == null || runTab == null || paramsTab == null || basicPage == null
            || paramsPage == null || host == null || right == null || stepRows.Count < 2)
        {
            editor.GetType().GetField("_saved", Any)?.SetValue(editor, true);
            editor.Close();
            return;
        }

        // 双击步骤 → 打开抽屉并自动切「参数」。
        Call(editor, "EditSelected", stepRows[0]);
        editor.UpdateLayout();
        PumpFor(editor, 80);
        Check(paramsTab.IsChecked == true && paramsPage.Visibility == Visibility.Visible,
            "双击步骤打开抽屉切到「参数」页");
        var firstForm = host.Content as StepFormView;
        Check(firstForm != null, "参数页显示步骤表单");
        if (firstForm == null)
        {
            editor.GetType().GetField("_saved", Any)?.SetValue(editor, true);
            editor.Close();
            return;
        }

        // 在表单里留一处未保存输入，验证稍后同步骤双击不会把它重建 / 丢掉。
        var msField = FindAll<ValueField>(firstForm).FirstOrDefault(f => f.Spec?.Key == "ms");
        var msBox = msField == null ? null : (TextBox?)Field(msField, "Box");
        if (msBox != null) msBox.Text = "150";
        editor.UpdateLayout();
        Check(Prop(firstForm, "HasEdits") is true && msBox?.Text == "150", "表单里有一处未保存输入");

        // 手动切到别的页签（表单只是暂时看不见），再次双击同一步骤必须回到「参数」，且不新建表单。
        basicTab.IsChecked = true;
        editor.UpdateLayout();
        Check(basicPage.Visibility == Visibility.Visible && paramsPage.Visibility == Visibility.Collapsed,
            "手动切到「基本」页");
        Call(editor, "EditSelected", stepRows[0]);
        editor.UpdateLayout();
        Check(paramsTab.IsChecked == true && paramsPage.Visibility == Visibility.Visible
              && basicPage.Visibility == Visibility.Collapsed,
            "再次双击抽屉当前步骤：从「基本」页跳回「参数」页");
        Check(ReferenceEquals(host.Content, firstForm), "同步骤双击保留原表单实例");
        Check(Prop(firstForm, "HasEdits") is true && msBox?.Text == "150",
            "同步骤双击不丢未保存输入");

        // 切到「运行」页 + 收起右栏，再双击同一步骤：右栏自动展开、回「参数」页、表单仍在。
        runTab.IsChecked = true;
        editor.UpdateLayout();
        Call(editor, "ToggleRightPane");
        editor.UpdateLayout();
        PumpFor(editor, 220);
        Check((bool)Field(editor, "_rightCollapsed")!, "右栏已收起");
        Call(editor, "EditSelected", stepRows[0]);
        editor.UpdateLayout();
        PumpFor(editor, 240);
        Check((bool)Field(editor, "_rightCollapsed")! == false, "再次双击同步骤自动展开右栏");
        Check(paramsTab.IsChecked == true && paramsPage.Visibility == Visibility.Visible,
            "再次双击同步骤从「运行」页（右栏收起）跳回「参数」页");
        Check(ReferenceEquals(host.Content, firstForm) && msBox?.Text == "150",
            "右栏收起再展开后仍是同一份未保存表单");
        Check(Math.Abs(right.Width.Value - 440) < 0.5,
            $"抽屉展开后右栏回到抽屉宽度 440（实际 {right.Width.Value:F0}）");

        // 切到另一条步骤：保存当前表单后正常换成新表单并停在「参数」页。
        Call(firstForm, "Ok_Click", firstForm, new RoutedEventArgs());
        editor.UpdateLayout();
        PumpFor(editor, 60);
        var liveRows = RowsOf(editor);
        Call(editor, "EditSelected", liveRows[1]);
        editor.UpdateLayout();
        PumpFor(editor, 60);
        Check(paramsTab.IsChecked == true && paramsPage.Visibility == Visibility.Visible,
            "双击另一条步骤仍在「参数」页");
        Check(host.Content is StepFormView nextForm && !ReferenceEquals(nextForm, firstForm),
            "双击另一条步骤换成新表单");
        SaveEvidence(editor, "10-doubleclick-same-step-params.png");

        editor.GetType().GetField("_saved", Any)?.SetValue(editor, true);
        editor.Close();

        // ——— ② 名称为空保存：切「基本」页 + 聚焦 + 标红 ———
        var nameProgram = new ActionProgram { Name = "" };
        var localSub = new SubActionDef { Id = "sub-name-smoke", Name = "" };
        nameProgram.SubActions.Add(localSub);
        var nameEditor = new ActionEditorWindow("冒烟", new ActionDto { Name = "", Program = nameProgram });
        nameEditor.Width = 1180;
        nameEditor.Height = 700;
        nameEditor.Show();
        nameEditor.UpdateLayout();
        nameEditor.Activate();
        PumpFor(nameEditor, 120);

        var nameBasicTab = (RadioButton?)Field(nameEditor, "BasicTab");
        var nameRunTab = (RadioButton?)Field(nameEditor, "RunTab");
        var nameParamsTab = (RadioButton?)Field(nameEditor, "ParamsTab");
        var nameBasicPage = (ScrollViewer?)Field(nameEditor, "BasicPage");
        var nameErrorText = (TextBlock?)Field(nameEditor, "NameErrorText");
        var nameErrorRing = (Border?)Field(nameEditor, "NameErrorRing");
        var nameBox = (TextBox?)Field(nameEditor, "NameBox");
        var dangerBrush = Application.Current.TryFindResource("DangerBrush") as SolidColorBrush;
        Check(nameBasicTab != null && nameRunTab != null && nameParamsTab != null
              && nameBasicPage != null && nameErrorText != null && nameErrorRing != null && nameBox != null,
            "名称校验控件都在");
        if (nameBasicTab == null || nameRunTab == null || nameParamsTab == null || nameBasicPage == null
            || nameErrorText == null || nameErrorRing == null || nameBox == null)
        {
            nameEditor.GetType().GetField("_saved", Any)?.SetValue(nameEditor, true);
            nameEditor.Close();
            return;
        }

        // 从「运行」页点确定：切到「基本」页、展开错误态、聚焦名称框、原提示文案保留。
        nameRunTab.IsChecked = true;
        nameEditor.UpdateLayout();
        Call(nameEditor, "Ok_Click", nameEditor, new RoutedEventArgs());
        nameEditor.UpdateLayout();
        PumpFor(nameEditor, 80);
        Check(nameEditor.IsVisible, "名称为空保存后窗口不关闭");
        Check(nameBasicTab.IsChecked == true && nameBasicPage.Visibility == Visibility.Visible,
            "名称为空保存后切到「基本」页");
        Check(nameErrorText.Visibility == Visibility.Visible
              && nameErrorText.Text == "给动作起一个名字。",
            $"名称为空显示原来的提示文案（实际「{nameErrorText.Text}」）");
        Check(nameErrorRing.Visibility == Visibility.Visible
              && (nameErrorRing.BorderBrush as SolidColorBrush)?.Color == dangerBrush?.Color
              && (nameErrorText.Foreground as SolidColorBrush)?.Color == dangerBrush?.Color,
            "名称错误用危险色标红（红框 + 红字）");
        Check(nameBox.IsKeyboardFocusWithin,
            $"名称框获得键盘焦点（实际 {Keyboard.FocusedElement?.GetType().Name ?? "无"}）");
        Check(System.Windows.Automation.AutomationProperties.GetHelpText(nameBox) == "给动作起一个名字。",
            "名称错误写入无障碍 HelpText");
        SaveEvidence(nameEditor, "11-empty-name-save-error.png");

        // 输入非空名称：错误态与无障碍提示清掉；切标签不影响。
        nameBox.Text = "  财务报表  ";
        nameEditor.UpdateLayout();
        Check(nameErrorText.Visibility == Visibility.Collapsed
              && nameErrorRing.Visibility == Visibility.Collapsed
              && string.IsNullOrEmpty(System.Windows.Automation.AutomationProperties.GetHelpText(nameBox)),
            "输入非空名称后清掉标红与 HelpText");

        // 纯空白仍算空；并且从「参数」页 + 收起右栏点确定，要自动展开右栏并聚焦名称框。
        nameBox.Text = "";
        nameParamsTab.IsChecked = true;
        nameEditor.UpdateLayout();
        Call(nameEditor, "ToggleRightPane");
        nameEditor.UpdateLayout();
        PumpFor(nameEditor, 220);
        Check((bool)Field(nameEditor, "_rightCollapsed")!, "名称保存前右栏已收起");
        nameEditor.Activate();
        Call(nameEditor, "Ok_Click", nameEditor, new RoutedEventArgs());
        nameEditor.UpdateLayout();
        PumpFor(nameEditor, 240);
        Check((bool)Field(nameEditor, "_rightCollapsed")! == false, "名称为空保存自动展开收起的右栏");
        Check(nameBasicTab.IsChecked == true && nameErrorText.Visibility == Visibility.Visible
              && nameErrorRing.Visibility == Visibility.Visible,
            "从「参数」页（右栏收起）保存后切到「基本」页并标红");
        Check(nameBox.IsKeyboardFocusWithin, "自动展开后名称框获得键盘焦点");
        Check(CallResult(nameEditor, "Commit") is false, "Commit 入口同样拦住空名称");

        nameBox.Text = "   ";
        nameEditor.UpdateLayout();
        Check(nameErrorText.Visibility == Visibility.Visible, "纯空白名称不触发清错");
        nameBox.Text = "新名称";
        nameEditor.UpdateLayout();
        Check(nameErrorText.Visibility == Visibility.Collapsed, "填上非空名称后清错");

        // 切到空名称子动作再切回：旧目标的错误态不能串到新目标。
        nameBox.Text = "";
        Call(nameEditor, "Ok_Click", nameEditor, new RoutedEventArgs());
        nameEditor.UpdateLayout();
        PumpFor(nameEditor, 60);
        Check(nameErrorText.Visibility == Visibility.Visible, "动作空名称先进入错误态");
        var nav = (ListBox?)Field(nameEditor, "TargetNav");
        var subs = (ListBox?)Field(nameEditor, "SubActionList");
        if (nav != null)
        {
            nav.SelectedIndex = 1;
            nameEditor.UpdateLayout();
            PumpFor(nameEditor, 80);
            if (subs != null && subs.Items.Count > 0)
            {
                subs.SelectedIndex = 0;
                nameEditor.UpdateLayout();
                PumpFor(nameEditor, 120);
            }
            Check(nameErrorText.Visibility == Visibility.Collapsed
                  && nameErrorRing.Visibility == Visibility.Collapsed,
                "切目标后清掉旧目标的名称错误态");
        }
        SaveEvidence(nameEditor, "12-name-error-cleared-after-typing.png");
        nameEditor.GetType().GetField("_saved", Any)?.SetValue(nameEditor, true);
        nameEditor.Close();

        // 子动作模式：文案是「给子动作起一个名字。」。
        var subNameEditor = ActionEditorWindow.ForSubAction("冒烟", new SubActionDef { Name = "" });
        subNameEditor.Width = 1100;
        subNameEditor.Height = 680;
        subNameEditor.Show();
        subNameEditor.UpdateLayout();
        subNameEditor.Activate();
        PumpFor(subNameEditor, 100);
        Call(subNameEditor, "Ok_Click", subNameEditor, new RoutedEventArgs());
        subNameEditor.UpdateLayout();
        PumpFor(subNameEditor, 60);
        var subError = (TextBlock?)Field(subNameEditor, "NameErrorText");
        var subBasicTab = (RadioButton?)Field(subNameEditor, "BasicTab");
        Check(subError?.Text == "给子动作起一个名字。" && subError.Visibility == Visibility.Visible
              && subBasicTab?.IsChecked == true,
            $"子动作空名称使用子动作文案并切「基本」页（实际「{subError?.Text}」）");
        subNameEditor.GetType().GetField("_saved", Any)?.SetValue(subNameEditor, true);
        subNameEditor.Close();
    }

    /// <summary>
    /// 真跑内置单元（file 的 read/delete / flow.set）验证动作级默认四项在引擎里生效、步骤显式覆盖优先；
    /// 结果写进证据目录 runtime-defaults.log。
    /// </summary>
    private static void RuntimeDefaultsSection()
    {
        var engine = new ActionEngine();
        var log = new System.Text.StringBuilder();
        string missing = Path.Combine(Path.GetTempPath(), "opencode", "missing-" + Guid.NewGuid().ToString("N") + ".txt");

        void Record(string line)
        {
            Console.WriteLine("    [runtime] " + line);
            log.AppendLine(line);
        }

        Step MissingDelete() => new()
        {
            Unit = "file",
            In =
            {
                ["operation"] = StepArg.FromText("delete"),
                ["path"] = StepArg.FromText(missing),
            },
        };

        // A：动作级默认四项一起生效——失败继续、重试 1 次、间隔 180ms、成功步骤等待 120ms。
        var a = new ActionProgram { Name = "动作级默认真跑" };
        a.Variables.Add(new VariableDef { Key = "after", Type = ValueKind.text });
        a.StepDefaults.OnFail = FailMode.@continue;
        a.StepDefaults.DelayMs = 120;
        a.StepDefaults.Retry = 1;
        a.StepDefaults.RetryDelayMs = 180;
        a.Steps.Add(MissingDelete());
        a.Steps.Add(new Step { Unit = "flow.set", In = { ["name"] = StepArg.FromText("after"), ["value"] = StepArg.FromText("继续") } });
        var watch = Stopwatch.StartNew();
        ActionRunResult resultA = engine.Run(a);
        long elapsedA = watch.ElapsedMilliseconds;
        Record($"A 动作级默认：ok={resultA.Ok} elapsed={elapsedA}ms after={(resultA.Variables.TryGetValue("after", out var va) ? va?.AsText() ?? "空" : "无")} error={resultA.Error ?? "无"}");
        Check(resultA.Ok && resultA.Variables.TryGetValue("after", out var afterA) && afterA?.AsText() == "继续",
            "真跑：动作级默认失败继续后下一步照跑：" + (resultA.Error ?? ""));
        Check(elapsedA >= 270, $"真跑：动作级默认重试间隔 180 + 执行后等待 120 生效（实际 {elapsedA}ms）");
        Check(elapsedA < 2500, $"真跑：动作级默认等待没有异常拖长（实际 {elapsedA}ms）");

        // B：动作默认继续 + 重试 2 次 / 间隔 400ms / 等待 500ms；步骤显式覆盖为 等待 0 / 停止 / 不重试。
        var b = new ActionProgram { Name = "步骤覆盖真跑" };
        b.Variables.Add(new VariableDef { Key = "first", Type = ValueKind.text });
        b.Variables.Add(new VariableDef { Key = "tail", Type = ValueKind.text });
        b.StepDefaults.OnFail = FailMode.@continue;
        b.StepDefaults.DelayMs = 500;
        b.StepDefaults.Retry = 2;
        b.StepDefaults.RetryDelayMs = 400;
        Step first = new() { Unit = "flow.set", In = { ["name"] = StepArg.FromText("first"), ["value"] = StepArg.FromText("1") } };
        first.DelayMs = 0;
        Step bad = MissingDelete();
        bad.OnFail = FailMode.stop;
        bad.Retry = 0;
        bad.RetryDelayMs = 0;
        var tail = new Step { Unit = "flow.set", In = { ["name"] = StepArg.FromText("tail"), ["value"] = StepArg.FromText("不该跑") } };
        b.Steps.Add(first);
        b.Steps.Add(bad);
        b.Steps.Add(tail);
        watch.Restart();
        ActionRunResult resultB = engine.Run(b);
        long elapsedB = watch.ElapsedMilliseconds;
        Record($"B 步骤显式覆盖：ok={resultB.Ok} elapsed={elapsedB}ms steps={resultB.Steps} error={resultB.Error ?? "无"}");
        Check(!resultB.Ok, "真跑：步骤显式失败停止覆盖动作默认失败继续");
        Check(elapsedB < 380, $"真跑：步骤显式等待 0 / 重试 0 / 间隔 0 覆盖动作默认 500ms / 2 次 / 400ms（实际 {elapsedB}ms）");
        Check(resultB.Steps <= 2, $"真跑：显式停止后后续步骤没有执行（steps={resultB.Steps}）");

        // C：动作默认重试 1 次 / 间隔 400ms；步骤只显式覆盖间隔为 30ms，其余仍跟随动作默认。
        var c = new ActionProgram { Name = "间隔覆盖真跑" };
        c.StepDefaults.OnFail = FailMode.@continue;
        c.StepDefaults.DelayMs = 0;
        c.StepDefaults.Retry = 1;
        c.StepDefaults.RetryDelayMs = 400;
        Step badC = MissingDelete();
        badC.RetryDelayMs = 30;
        c.Steps.Add(badC);
        watch.Restart();
        ActionRunResult resultC = engine.Run(c);
        long elapsedC = watch.ElapsedMilliseconds;
        Record($"C 间隔覆盖：ok={resultC.Ok} elapsed={elapsedC}ms error={resultC.Error ?? "无"}");
        Check(resultC.Ok, "真跑：显式覆盖间隔时失败仍跟随动作默认失败继续");
        Check(elapsedC >= 25 && elapsedC < 300,
            $"真跑：显式重试间隔 30ms 覆盖动作默认 400ms，且仍跟随动作默认重试 1 次（实际 {elapsedC}ms）");

        File.WriteAllText(Path.Combine(EvidenceDir(), "runtime-defaults.log"),
            "动作级默认 / 步骤覆盖 真跑证据（内置单元 file 的 delete 操作 + flow.set）\n" + log, System.Text.Encoding.UTF8);
    }

    /// <summary>
    /// 运行页「运行实例」分组：三组可见、复选框文案 / 默认值 / 帮助图标、常驻联动、
    /// 保存重开回显、子动作隐藏、切走自动保存持久化。
    /// </summary>
    private static void ActionRunInstanceSection()
    {
        string root = Path.Combine(Path.GetTempPath(), "opencode",
            "action-run-instance-" + Guid.NewGuid().ToString("N")[..8]);
        string previousConfigPath = ConfigStore.ConfigPath;
        try
        {
            ConfigStore.UsePathOnly(Path.Combine(root, "LTools.json"));

            var program = new ActionProgram { Name = "运行实例冒烟" };
            program.Steps.Add(Step.Of("flow.delay").With("ms", StepArg.FromNumber(10)));
            var dto = new ActionDto { Id = "act-run-instance-smoke", Name = "运行实例冒烟", Program = program };

            var editor = new ActionEditorWindow("冒烟", dto);
            editor.Width = 1180;
            editor.Height = 720;
            editor.Show();
            editor.UpdateLayout();
            PumpFor(editor, 120);

            var runTab = (RadioButton?)Field(editor, "RunTab");
            var runPage = (ScrollViewer?)Field(editor, "RunPage");
            if (runTab != null)
            {
                runTab.IsChecked = true;
                editor.UpdateLayout();
            }

            var instanceSection = (StackPanel?)Field(editor, "InstanceSection");
            var residentSection = (StackPanel?)Field(editor, "ResidentSection");
            var defaultsGroup = (StackPanel?)Field(editor, "StepDefaultsGroup");
            var subHint = (TextBlock?)Field(editor, "RunSubHint");
            Check(instanceSection?.Visibility == Visibility.Visible, "运行页「运行实例」分组可见");
            Check(residentSection?.Visibility == Visibility.Visible && defaultsGroup?.Visibility == Visibility.Visible,
                "动作模式下运行页三组（运行实例 / 常驻运行 / 步骤默认选项）都可见");
            Check(subHint?.Visibility == Visibility.Collapsed, "动作模式下不显示子动作提示");

            var box = (CheckBox?)Field(editor, "AllowMultipleInstancesBox");
            var residentBox = (CheckBox?)Field(editor, "ResidentBox");
            Check(box != null, "有「允许动作并发多实例」复选框");
            Check((box?.Content as string) == "允许动作并发多实例",
                $"复选框文案精确为「允许动作并发多实例」（实际「{box?.Content}」）");
            Check(box?.IsChecked == false, "默认未勾选（单实例）");
            Check(box?.IsEnabled == true, "普通动作下复选框可用");

            var instanceIcons = instanceSection == null ? new List<HelpIcon>() : FindAll<HelpIcon>(instanceSection);
            Check(instanceIcons.Count == 1 && !string.IsNullOrWhiteSpace(instanceIcons[0].Tip),
                "运行实例分组配有帮助图标且 Tip 非空");
            Check(instanceIcons.Count == 1
                  && instanceIcons[0].Tip.Contains("单实例", StringComparison.Ordinal)
                  && instanceIcons[0].Tip.Contains("允许动作并发多实例", StringComparison.Ordinal)
                  && instanceIcons[0].Tip.Contains("常驻运行固定单实例", StringComparison.Ordinal),
                "帮助图标说明单实例 / 开关 / 常驻固定单实例");
            int runPageIcons = runPage == null ? 0 : FindAll<HelpIcon>(runPage).Count;
            Check(runPage == null || runPageIcons >= 8,
                $"运行页帮助图标含新增项（{runPageIcons} 个）");
            SaveEvidence(editor, "13-run-instance-default.png");

            // 常驻联动：勾常驻 → 禁用并取消勾选；取消常驻 → 恢复可用。
            residentBox!.IsChecked = true;
            editor.UpdateLayout();
            PumpFor(editor, 60);
            Check(box?.IsEnabled == false && box?.IsChecked == false,
                "勾选常驻后多实例复选框禁用并取消勾选");
            var live = (ActionProgram?)Field(editor, "_program");
            Check(live?.AllowMultipleInstances == false, "常驻联动不写 allowMultipleInstances=true");
            residentBox.IsChecked = false;
            editor.UpdateLayout();
            PumpFor(editor, 60);
            Check(box?.IsEnabled == true && box?.IsChecked == false,
                "取消常驻后复选框恢复可用且仍未勾选");
            box!.IsChecked = true;
            editor.UpdateLayout();
            PumpFor(editor, 60);
            Check(live?.AllowMultipleInstances == true, "勾选多实例立即写进模型");

            // 保存 → 结果带字段 → 重开回显。
            ActionDto? savedResult = null;
            editor.Closed += (_, _) => savedResult = editor.Result;
            Call(editor, "Ok_Click", editor, new RoutedEventArgs());
            PumpFor(editor, 80);
            Check(!editor.IsVisible && savedResult?.Program?.AllowMultipleInstances == true,
                "保存后结果携带 allowMultipleInstances=true");

            if (savedResult != null)
            {
                var reopened = new ActionEditorWindow("冒烟", savedResult);
                reopened.Width = 1180;
                reopened.Height = 720;
                reopened.Show();
                reopened.UpdateLayout();
                PumpFor(reopened, 100);
                var reopenedRunTab = (RadioButton?)Field(reopened, "RunTab");
                if (reopenedRunTab != null)
                {
                    reopenedRunTab.IsChecked = true;
                    reopened.UpdateLayout();
                }
                var reopenedBox = (CheckBox?)Field(reopened, "AllowMultipleInstancesBox");
                Check(reopenedBox?.IsChecked == true && reopenedBox.IsEnabled,
                    "重开编辑器回显 allowMultipleInstances=true 且可用");
                SaveEvidence(reopened, "14-run-instance-checked.png");
                reopened.GetType().GetField("_saved", Any)?.SetValue(reopened, true);
                reopened.Close();
            }

            // 子动作隐藏整个「运行实例」分组，且模型不写 true。
            var subEditor = ActionEditorWindow.ForSubAction("冒烟", new SubActionDef { Name = "运行实例子动作" });
            subEditor.Width = 1100;
            subEditor.Height = 680;
            subEditor.Show();
            subEditor.UpdateLayout();
            PumpFor(subEditor, 100);
            var subRunTab = (RadioButton?)Field(subEditor, "RunTab");
            if (subRunTab != null)
            {
                subRunTab.IsChecked = true;
                subEditor.UpdateLayout();
            }
            Check((Field(subEditor, "InstanceSection") as StackPanel)?.Visibility == Visibility.Collapsed,
                "子动作模式隐藏「运行实例」分组");
            Check((Field(subEditor, "AllowMultipleInstancesBox") as CheckBox)?.IsChecked == false,
                "子动作模式多实例复选框不勾选");
            subEditor.GetType().GetField("_saved", Any)?.SetValue(subEditor, true);
            subEditor.Close();

            // 切走自动保存：勾选多实例后失活即落盘。
            var autoProgram = new ActionProgram { Name = "运行实例自动保存", Icon = "app" };
            autoProgram.Steps.Add(Step.Of("flow.delay").With("ms", StepArg.FromNumber(10)));
            var autoDto = new ActionDto
            {
                Id = "act-run-instance-auto", Name = "运行实例自动保存", Icon = "app", Program = autoProgram,
            };
            var autoSaved = new List<ActionDto>();
            var autoEditor = new ActionEditorWindow("冒烟", autoDto);
            autoEditor.Width = 1180;
            autoEditor.Height = 720;
            autoEditor.AutoSaveActionHandler = result =>
            {
                autoSaved.Add(result.Clone());
                return null;
            };
            autoEditor.Show();
            autoEditor.UpdateLayout();
            PumpFor(autoEditor, 100);
            var autoRunTab = (RadioButton?)Field(autoEditor, "RunTab");
            if (autoRunTab != null)
            {
                autoRunTab.IsChecked = true;
                autoEditor.UpdateLayout();
            }
            var autoBox = (CheckBox?)Field(autoEditor, "AllowMultipleInstancesBox");
            autoBox!.IsChecked = true;
            autoEditor.UpdateLayout();
            PumpFor(autoEditor, 60);
            Call(autoEditor, "OnAutoSaveWindowDeactivated");
            PumpFor(autoEditor, 120);
            Check(autoSaved.Count >= 1 && autoSaved[^1].Program?.AllowMultipleInstances == true,
                $"切走自动保存持久化 allowMultipleInstances=true（保存 {autoSaved.Count} 次）");
            autoEditor.Close();
        }
        finally
        {
            ConfigStore.UsePathOnly(previousConfigPath);
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
            catch { /* 临时目录清理失败不影响断言 */ }
        }
    }

    private static string EvidenceDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "opencode", EvidenceDirName);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void HoverIcon(Window window, HelpIcon icon)
    {
        icon.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount)
            { RoutedEvent = UIElement.MouseEnterEvent });
        PumpFor(window, 140);
    }

    private static void LeaveIcon(Window window, HelpIcon icon)
    {
        icon.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount)
            { RoutedEvent = UIElement.MouseLeaveEvent });
        PumpFor(window, 80);
    }

    private static void SaveEvidence(Window window, string name, HelpIcon? hoverIcon = null)
    {
        if (window.Content is not FrameworkElement content) return;
        content.UpdateLayout();
        double width = content.ActualWidth;
        double height = content.ActualHeight;
        if (width <= 0 || height <= 0) return;

        const double scale = 1.5;
        const double dpi = 96 * scale;
        int pixelWidth = (int)Math.Ceiling(width * scale);
        int pixelHeight = (int)Math.Ceiling(height * scale);

        var baseBitmap = new RenderTargetBitmap(pixelWidth, pixelHeight, dpi, dpi, PixelFormats.Pbgra32);
        baseBitmap.Render(content);

        RenderTargetBitmap finalBitmap = baseBitmap;
        if (hoverIcon?.ToolTip is ToolTip { IsOpen: true } tip)
        {
            tip.UpdateLayout();
            int tipWidth = Math.Max(1, (int)Math.Ceiling(tip.ActualWidth * scale));
            int tipHeight = Math.Max(1, (int)Math.Ceiling(tip.ActualHeight * scale));
            var tipBitmap = new RenderTargetBitmap(tipWidth, tipHeight, dpi, dpi, PixelFormats.Pbgra32);
            tipBitmap.Render(tip);

            Point iconTopLeft = hoverIcon.TransformToAncestor(content).Transform(new Point(0, 0));
            double tipX = iconTopLeft.X + hoverIcon.ActualWidth / 2 + tip.HorizontalOffset;
            double tipY = iconTopLeft.Y + hoverIcon.ActualHeight / 2 + tip.VerticalOffset;
            var visual = new DrawingVisual();
            using (DrawingContext dc = visual.RenderOpen())
            {
                dc.DrawImage(baseBitmap, new Rect(0, 0, width, height));
                dc.DrawImage(tipBitmap, new Rect(tipX, tipY, tip.ActualWidth, tip.ActualHeight));
            }

            var composite = new RenderTargetBitmap(pixelWidth, pixelHeight, dpi, dpi, PixelFormats.Pbgra32);
            composite.Render(visual);
            finalBitmap = composite;
        }

        string file = Path.Combine(EvidenceDir(), name);
        using FileStream stream = File.Create(file);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(finalBitmap));
        encoder.Save(stream);
        Console.WriteLine("    evidence: " + file);
    }
}
