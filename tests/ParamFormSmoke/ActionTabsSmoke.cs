using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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

        HelpIcon delayHelp = runIcons.First(i => i.Tip.Contains("每步执行后等待的时长", StringComparison.Ordinal));
        Check(!delayHelp.IsTipOpen, "默认不显示帮助提示");
        SaveEvidence(editor, "04-run-tab-groups.png");
        HoverIcon(editor, delayHelp);
        Check(delayHelp.IsTipOpen, "鼠标悬停帮助图标在鼠标旁显示说明");
        var delayTip = delayHelp.ToolTip as ToolTip;
        Check(delayTip != null && delayTip.Placement == System.Windows.Controls.Primitives.PlacementMode.Mouse
              && delayTip.Content is TextBlock delayTipText && delayTipText.Text == delayHelp.Tip,
            "悬停提示内容与 Tip 一致且跟随鼠标位置");
        Check(delayTip?.Content is TextBlock wrapText && wrapText.TextWrapping == TextWrapping.Wrap
              && wrapText.MaxWidth <= 260,
            "说明自动换行，宽度不超过右栏");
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
        var stepDelayHelp = formIcons.First(i => i.Tip.Contains("步骤级「执行后等待」", StringComparison.Ordinal));
        HoverIcon(editor, stepDelayHelp);
        Check(stepDelayHelp.IsTipOpen, "步骤表单帮助图标悬停显示说明");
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
    }

    /// <summary>
    /// 真跑内置单元（file.read / flow.set）验证动作级默认四项在引擎里生效、步骤显式覆盖优先；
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
            Unit = "file.operation",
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
            "动作级默认 / 步骤覆盖 真跑证据（内置单元 file.operation + flow.set）\n" + log, System.Text.Encoding.UTF8);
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
