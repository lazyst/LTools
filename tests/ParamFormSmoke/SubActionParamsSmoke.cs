using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Views;

namespace ParamFormSmoke;

/// <summary>
/// 「调用子动作」右栏：被调子动作名称、必填星标、说明、找不到兜底与子动作编辑页的必填 / 说明录入。
/// </summary>
internal static partial class Program
{
    private static void SubActionParamsSection()
    {
        const string subId = "sub-01abc";
        const string serverDesc = "SMTP 服务器地址，如 smtp.qq.com";
        const string userDesc = "发件账号（完整邮箱）";

        var smtp = new SubActionDef { Id = subId, Name = "SMTP 发送" };
        smtp.Variables.Add(new VariableDef
        {
            Key = "服务器", Type = ValueKind.text, Direction = VariableDirection.input,
            Required = true, Description = serverDesc,
        });
        smtp.Variables.Add(new VariableDef
        {
            Key = "端口", Type = ValueKind.number, Direction = VariableDirection.input,
            Default = Value.FromNumber(465),
        });
        smtp.Variables.Add(new VariableDef
        {
            Key = "安全方式", Type = ValueKind.text, Direction = VariableDirection.input,
            Default = Value.FromText("auto"), Description = "auto / ssl / starttls / none",
        });
        smtp.Variables.Add(new VariableDef
        {
            Key = "用户名", Type = ValueKind.text, Direction = VariableDirection.input,
            Required = true, Description = userDesc,
        });
        smtp.Steps.Add(Step.Of("ui.toast").WithText("text", "ok"));

        var other = new SubActionDef { Id = "sub-other", Name = "其它动作" };
        other.Steps.Add(Step.Of("ui.toast").WithText("text", "other"));

        var program = new ActionProgram { Name = "调用子动作参数" };
        program.Variables.Add(new VariableDef { Key = "email", Type = ValueKind.text });
        program.SubActions.Add(smtp);
        program.SubActions.Add(other);
        var call = Step.Of("sub.run").WithText("subAction", subId);
        call.In["端口"] = StepArg.FromNumber(465);
        call.In["安全方式"] = StepArg.FromText("auto");
        call.In["用户名"] = StepArg.FromVar("email");
        program.Steps.Add(call);

        var editor = new ActionEditorWindow("冒烟", new ActionDto { Name = "调用子动作参数", Program = program });
        editor.Width = 1320;
        editor.Height = 820;
        editor.Show();
        editor.UpdateLayout();
        PumpFor(editor, 120);

        var live = (ActionProgram?)Field(editor, "_program");
        Check(live?.Steps.Count == 1, "调用子动作步骤已载入");
        if (live == null)
        {
            editor.Close();
            return;
        }

        Call(editor, "OpenRootEdit", live.Steps[0], live.Steps, 0, false);
        editor.UpdateLayout();
        PumpFor(editor, 80);

        var form = (Field(editor, "DrawerHost") as ContentControl)?.Content as StepFormView;
        Check(form != null, "参数抽屉打开 StepFormView");
        if (form == null)
        {
            editor.Close();
            return;
        }

        var fields = FindAll<ValueField>(form);
        ValueField? subField = fields.FirstOrDefault(f => f.Spec?.Key == "subAction");
        Check(subField != null, "右栏有「子动作」字段");
        if (subField == null)
        {
            editor.Close();
            return;
        }

        // 1. 子动作字段直接显示名称，Id 放状态行；仍是原 Id 存值。
        var subBox = (TextBox?)Field(subField, "Box");
        var subStatus = (TextBlock?)Field(subField, "StatusText");
        Check(subBox?.Text == "SMTP 发送", "子动作字段直接显示名称：" + subBox?.Text);
        Check(subStatus?.Text == "Id：sub-01abc · 动作内子动作",
            "状态行显示 Id 与来源：" + subStatus?.Text);
        Check(subField.Value.Kind == StepArgKind.literal && subField.Value.Literal.AsText() == subId,
            "字段值仍是原始 Id");

        // 菜单按名称与 Id 都能搜到。
        List<string> byName = MenuLabelsFor(subField, "SMTP");
        Check(byName.Any(l => l.Contains("SMTP 发送", StringComparison.Ordinal)),
            "按名称搜索候选：" + string.Join(" / ", byName));
        List<string> byId = MenuLabelsFor(subField, "01abc");
        Check(byId.Any(l => l.Contains("SMTP 发送", StringComparison.Ordinal)),
            "按 Id 搜索候选：" + string.Join(" / ", byId));

        // 2. 必填星标：必填项标签带红 *，非必填不带。
        var dynamicPanel = (Panel?)Field(form, "_dynamicPanel");
        Check(dynamicPanel != null, "动态参数面板存在");
        var labelBlocks = dynamicPanel == null
            ? new List<TextBlock>()
            : FindAll<TextBlock>(dynamicPanel);
        TextBlock? LabelOf(string key) => labelBlocks.FirstOrDefault(t =>
            PlainLabel(t).StartsWith(key + "（", StringComparison.Ordinal));
        TextBlock? serverLabel = LabelOf("服务器");
        TextBlock? portLabel = LabelOf("端口");
        TextBlock? userLabel = LabelOf("用户名");
        Check(serverLabel != null && PlainLabel(serverLabel) == "服务器（文本） *",
            "必填参数标签带 *：" + (serverLabel == null ? "<null>" : PlainLabel(serverLabel)));
        Check(portLabel != null && PlainLabel(portLabel) == "端口（数字）",
            "非必填参数不带 *：" + (portLabel == null ? "<null>" : PlainLabel(portLabel)));
        Check(userLabel != null && PlainLabel(userLabel) == "用户名（文本） *",
            "绑定变量的必填参数也带 *");
        bool starRed = serverLabel?.Inlines.OfType<Run>()
            .Any(r => r.Text == " *" && r.Foreground is SolidColorBrush b
                      && b.Color == ((SolidColorBrush)Application.Current.FindResource("DangerBrush")).Color) == true;
        Check(starRed, "必填 * 用危险色（与已有必填项一致）");

        // 3. 必填未填：标出「必填：这一项还没填」；说明写在框下。
        ValueField? serverField = fields.FirstOrDefault(f => f.Spec?.Key == "服务器");
        ValueField? portField = fields.FirstOrDefault(f => f.Spec?.Key == "端口");
        ValueField? secField = fields.FirstOrDefault(f => f.Spec?.Key == "安全方式");
        ValueField? userField = fields.FirstOrDefault(f => f.Spec?.Key == "用户名");
        Check(serverField != null && portField != null && secField != null && userField != null,
            "四个子动作输入参数都生成到右栏");
        if (serverField != null && portField != null && secField != null && userField != null)
        {
            Check(serverField.Spec?.Required == true && portField.Spec?.Required == false,
                "动态参数规格带必填标记");
            Check(((TextBlock?)Field(serverField, "StatusText"))?.Text == "必填：这一项还没填",
                "必填未填在状态行标出");
            var serverDescText = (TextBlock?)Field(serverField, "DescText");
            Check(serverDescText?.Visibility == Visibility.Visible && serverDescText.Text == serverDesc,
                "写了说明就显示在输入框下方：" + serverDescText?.Text);

            Check(((TextBlock?)Field(portField, "StatusText"))?.Text == "数字；可用 ${变量}",
                "没写说明仍显示类型提示");
            var portDescText = (TextBlock?)Field(portField, "DescText");
            Check(portDescText?.Visibility == Visibility.Collapsed && portDescText.Text == "",
                "没写说明不显示额外说明行");

            var secStatus = (TextBlock?)Field(secField, "StatusText");
            Check(secStatus?.Text == "auto / ssl / starttls / none", "非必填写了说明显示说明：" + secStatus?.Text);
            var secDescText = (TextBlock?)Field(secField, "DescText");
            Check(secDescText?.Visibility == Visibility.Collapsed, "说明已显示在状态行时不重复一行");

            var userStatus = (TextBlock?)Field(userField, "StatusText");
            Check(userStatus?.Text == "来自变量 email（文本）",
                "变量绑定提示不被说明挤掉：" + userStatus?.Text);
            var userDescText = (TextBlock?)Field(userField, "DescText");
            Check(userDescText?.Visibility == Visibility.Visible && userDescText.Text == userDesc,
                "绑定变量时说明仍在下方显示");
        }

        SavePng(editor, "subaction-params-call.png");

        // 4. 通过菜单切换子动作：显示名称跟着换，动态参数重建。
        Check(ClickMenuItem(subField, "其它动作"), "菜单里能点到「其它动作」");
        editor.UpdateLayout();
        PumpFor(editor, 30);
        Check(subBox?.Text == "其它动作", "切换后字段显示新子动作名称：" + subBox?.Text);
        Check(subField.Value.Literal.AsText() == "sub-other", "切换后存的是新子动作 Id");
        Check((TextBlock?)Field(subField, "StatusText") is { Text: "Id：sub-other · 动作内子动作" },
            "切换后状态行 Id 跟着变");
        var panelTexts = dynamicPanel == null ? "" : string.Join("\n", FindAll<TextBlock>(dynamicPanel).Select(t => t.Text));
        Check(panelTexts.Contains("这个子动作没有输入参数", StringComparison.Ordinal),
            "切换后动态参数区重建：" + panelTexts);

        // 再按 Id 搜回 SMTP 发送。
        Check(ClickMenuItem(subField, "SMTP 发送", search: "01abc"), "按 Id 搜索后能选回「SMTP 发送」");
        editor.UpdateLayout();
        PumpFor(editor, 30);
        Check(subBox?.Text == "SMTP 发送", "选回后再次显示名称：" + subBox?.Text);

        // 聚焦编辑时切回原始 Id，离开又恢复名称显示。
        subBox?.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, Environment.TickCount,
            null, subBox) { RoutedEvent = UIElement.GotKeyboardFocusEvent });
        Check(subBox?.Text == subId || subBox?.IsKeyboardFocusWithin == true, "聚焦后进入原文编辑态");
        Call(subField, "EndChoiceEdit");
        Check(subBox?.Text == "SMTP 发送", "离开编辑后恢复名称：" + subBox?.Text);

        // 清除（与框内清除 × 同一条 TextChanged 路径）：值清空、右栏回到「选一个子动作」提示。
        if (subBox != null) subBox.Text = "";
        editor.UpdateLayout();
        PumpFor(editor, 30);
        Check(subField.Value.Literal.AsText() == "", "清空后字段值为空");
        Check(subPanelHasHint(dynamicPanel, "选一个子动作后"), "清空后动态参数区回到未选择提示");

        editor.GetType().GetField("_saved", Any)?.SetValue(editor, true);
        editor.Close();

        // 5. 找不到目标：原 Id 兜底 + 状态行与动态区明确说找不到。
        MissingTargetSmoke();

        // 6. 子动作编辑页：输入行必填 / 说明录入，保存写回模型。
        SubActionEditorSmoke(smtp, serverDesc);
    }

    private static void MissingTargetSmoke()
    {
        var program = new ActionProgram { Name = "目标缺失" };
        program.Steps.Add(Step.Of("sub.run").WithText("subAction", "gone-id"));
        var editor = new ActionEditorWindow("冒烟", new ActionDto { Name = "目标缺失", Program = program });
        editor.Width = 1100;
        editor.Height = 720;
        editor.Show();
        editor.UpdateLayout();
        PumpFor(editor, 80);

        var live = (ActionProgram?)Field(editor, "_program");
        if (live == null) { editor.Close(); return; }
        Call(editor, "OpenRootEdit", live.Steps[0], live.Steps, 0, false);
        editor.UpdateLayout();
        PumpFor(editor, 40);
        var form = (Field(editor, "DrawerHost") as ContentControl)?.Content as StepFormView;
        ValueField? subField = form == null ? null : FindAll<ValueField>(form).FirstOrDefault(f => f.Spec?.Key == "subAction");
        Check(subField != null, "缺失目标时右栏仍能打开");
        if (subField != null)
        {
            Check(((TextBox?)Field(subField, "Box"))?.Text == "gone-id", "找不到目标时输入框兜底显示原 Id");
            var status = (TextBlock?)Field(subField, "StatusText");
            Check(status?.Text == "找不到子动作「gone-id」", "状态行明确提示找不到子动作：" + status?.Text);
            Check(status?.Foreground is SolidColorBrush, "找不到提示用主题提示色");
        }
        var panel = form == null ? null : (Panel?)Field(form, "_dynamicPanel");
        string texts = panel == null ? "" : string.Join("\n", FindAll<TextBlock>(panel).Select(t => t.Text));
        Check(texts.Contains("找不到子动作「gone-id」", StringComparison.Ordinal),
            "动态参数区提示找不到子动作：" + texts);
        SavePng(editor, "subaction-params-missing.png");

        // 变量 / 模板指定子动作：不把参数清空，也不误报找不到。
        var varProgram = new ActionProgram { Name = "动态子动作" };
        varProgram.Variables.Add(new VariableDef { Key = "which", Type = ValueKind.text });
        var varStep = Step.Of("sub.run").WithVar("subAction", "which");
        varStep.In["服务器"] = StepArg.FromText("smtp.qq.com");
        varProgram.Steps.Add(varStep);
        var varEditor = new ActionEditorWindow("冒烟", new ActionDto { Name = "动态子动作", Program = varProgram });
        varEditor.Width = 1100;
        varEditor.Height = 720;
        varEditor.Show();
        varEditor.UpdateLayout();
        PumpFor(varEditor, 60);
        var varLive = (ActionProgram?)Field(varEditor, "_program");
        if (varLive != null)
        {
            Call(varEditor, "OpenRootEdit", varLive.Steps[0], varLive.Steps, 0, false);
            varEditor.UpdateLayout();
            PumpFor(varEditor, 30);
            var varForm = (Field(varEditor, "DrawerHost") as ContentControl)?.Content as StepFormView;
            var varPanel = varForm == null ? null : (Panel?)Field(varForm, "_dynamicPanel");
            string varTexts = varPanel == null ? "" : string.Join("\n", FindAll<TextBlock>(varPanel).Select(t => t.Text));
            Check(varTexts.Contains("子动作由变量或模板指定", StringComparison.Ordinal),
                "变量指定子动作时给出说明：" + varTexts);
            Check(varLive.Steps[0].In.ContainsKey("服务器"), "变量目标下不清空已有参数");
        }
        varEditor.GetType().GetField("_saved", Any)?.SetValue(varEditor, true);
        varEditor.Close();

        editor.GetType().GetField("_saved", Any)?.SetValue(editor, true);
        editor.Close();
    }

    private static void SubActionEditorSmoke(SubActionDef source, string serverDesc)
    {
        var owner = new ActionProgram { Name = "所属动作" };
        var editor = ActionEditorWindow.ForLocalSubAction("冒烟", source, owner);
        editor.Width = 1180;
        editor.Height = 760;
        editor.Show();
        editor.UpdateLayout();
        PumpFor(editor, 100);

        var rows = (StackPanel?)Field(editor, "VariableRows");
        Check(rows != null && rows.Children.Count == 4, "子动作变量表列出 4 行");
        var rowList = (System.Collections.IEnumerable?)Field(editor, "_variables");
        object? serverRow = rowList?.Cast<object>().FirstOrDefault(r =>
            Field(r, "Name") is TextBox b && b.Text == "服务器");
        object? portRow = rowList?.Cast<object>().FirstOrDefault(r =>
            Field(r, "Name") is TextBox b && b.Text == "端口");
        Check(serverRow != null && portRow != null, "子动作变量行可按名字找到");
        if (serverRow != null && portRow != null)
        {
            var required = Field(serverRow, "Required") as CheckBox;
            var description = Field(serverRow, "Description") as TextBox;
            Check(required != null && (string?)required.Content == "必填" && required.IsChecked == true,
                "子动作输入行有「必填」勾选且按声明勾上");
            Check(description?.Text == serverDesc, "子动作输入行能编辑说明");
            var portRequired = Field(portRow, "Required") as CheckBox;
            Check(portRequired != null && portRequired.IsChecked != true, "非必填输入行不勾选");
            Check(Field(portRow, "ParamRow") is Grid { Visibility: Visibility.Visible }, "输入方向显示必填 / 说明行");

            // 输出行：必填 / 说明行收起（这里只检查输入行显示，输出行由方向切换决定）。
            SavePng(editor, "subaction-params-editor.png");

            // 改必填 / 说明后同步到模型。
            if (required != null) required.IsChecked = false;
            if (description != null) description.Text = "新的服务器说明";
            Call(editor, "SyncCurrentTarget");
            var savedDef = (SubActionDef?)Field(editor, "_subDef");
            VariableDef? saved = savedDef?.Variables.FirstOrDefault(v => v.Key == "服务器");
            Check(saved != null && !saved.Required && saved.Description == "新的服务器说明",
                "子动作编辑页的必填 / 说明写回模型：" +
                $"required={saved?.Required}, desc={saved?.Description}");

            // 保存后重新打开调用侧步骤：右栏动态参数按最新声明重建（说明更新、必填星标消失）。
            SubActionDef? updated = savedDef?.Clone();
            editor.GetType().GetField("_saved", Any)?.SetValue(editor, true);
            editor.Close();
            if (updated != null) ReopenCallerSmoke(updated);
            return;
        }

        editor.GetType().GetField("_saved", Any)?.SetValue(editor, true);
        editor.Close();
    }

    private static void ReopenCallerSmoke(SubActionDef updated)
    {
        var program = new ActionProgram { Name = "重新打开调用" };
        program.SubActions.Add(updated);
        var call = Step.Of("sub.run").WithText("subAction", updated.Id);
        call.In["服务器"] = StepArg.FromText("smtp.qq.com");
        program.Steps.Add(call);

        var editor = new ActionEditorWindow("冒烟", new ActionDto { Name = "重新打开调用", Program = program });
        editor.Width = 1100;
        editor.Height = 720;
        editor.Show();
        editor.UpdateLayout();
        PumpFor(editor, 80);
        var live = (ActionProgram?)Field(editor, "_program");
        if (live == null) { editor.Close(); return; }
        Call(editor, "OpenRootEdit", live.Steps[0], live.Steps, 0, false);
        editor.UpdateLayout();
        PumpFor(editor, 40);
        var form = (Field(editor, "DrawerHost") as ContentControl)?.Content as StepFormView;
        var fields = form == null ? new List<ValueField>() : FindAll<ValueField>(form).ToList();
        ValueField? serverField = fields.FirstOrDefault(f => f.Spec?.Key == "服务器");
        Check(serverField != null, "重新打开后仍有「服务器」动态参数");
        if (serverField != null)
        {
            var descText = (TextBlock?)Field(serverField, "DescText");
            var status = (TextBlock?)Field(serverField, "StatusText");
            bool descShown = (descText?.Visibility == Visibility.Visible && descText.Text == "新的服务器说明")
                             || (status?.Text.Contains("新的服务器说明", StringComparison.Ordinal) ?? false);
            Check(descShown,
                "重新打开后说明按最新声明刷新：" + (descText?.Visibility == Visibility.Visible
                    ? descText.Text : status?.Text));
            Check(status?.Text != "必填：这一项还没填", "取消必填后不再显示缺失提示");
        }
        var panel = form == null ? null : (Panel?)Field(form, "_dynamicPanel");
        TextBlock? serverLabel = panel == null
            ? null
            : FindAll<TextBlock>(panel).FirstOrDefault(t =>
                PlainLabel(t).StartsWith("服务器（", StringComparison.Ordinal));
        Check(serverLabel != null && PlainLabel(serverLabel) == "服务器（文本）",
            "取消必填后标签星标消失：" + (serverLabel == null ? "<null>" : PlainLabel(serverLabel)));

        editor.GetType().GetField("_saved", Any)?.SetValue(editor, true);
        editor.Close();
    }

    private static string PlainLabel(TextBlock block) =>
        block.Inlines.Count > 0
            ? string.Concat(block.Inlines.OfType<Run>().Select(r => r.Text))
            : block.Text;

    private static bool subPanelHasHint(Panel? panel, string part) =>
        panel != null && FindAll<TextBlock>(panel).Any(t => t.Text.Contains(part, StringComparison.Ordinal));

    private static List<string> MenuLabelsFor(ValueField field, string query)
    {
        var source = (Button?)typeof(ValueField).GetField("SourceButton", Any)?.GetValue(field);
        var menu = (System.Windows.Controls.Primitives.Popup?)typeof(ValueField).GetField("Menu", Any)?.GetValue(field);
        var list = (Panel?)typeof(ValueField).GetField("MenuList", Any)?.GetValue(field);
        var search = (TextBox?)typeof(ValueField).GetField("SearchBox", Any)?.GetValue(field);
        if (source == null || menu == null || list == null) return new List<string>();

        source.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Window.GetWindow(field)?.UpdateLayout();
        if (search != null) search.Text = query;
        Window.GetWindow(field)?.UpdateLayout();

        var labels = new List<string>();
        foreach (UIElement child in list.Children)
        {
            if (child is not Border { Visibility: Visibility.Visible, Child: Panel row }) continue;
            var texts = row.Children.OfType<TextBlock>().ToList();
            if (texts.Count >= 2) labels.Add(texts[1].Text);
        }
        menu.IsOpen = false;
        return labels;
    }

    private static bool ClickMenuItem(ValueField field, string label, string? search = null)
    {
        var source = (Button?)typeof(ValueField).GetField("SourceButton", Any)?.GetValue(field);
        var menu = (System.Windows.Controls.Primitives.Popup?)typeof(ValueField).GetField("Menu", Any)?.GetValue(field);
        var list = (Panel?)typeof(ValueField).GetField("MenuList", Any)?.GetValue(field);
        var searchBox = (TextBox?)typeof(ValueField).GetField("SearchBox", Any)?.GetValue(field);
        if (source == null || menu == null || list == null) return false;

        source.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Window.GetWindow(field)?.UpdateLayout();
        if (search != null && searchBox != null)
        {
            searchBox.Text = search;
            Window.GetWindow(field)?.UpdateLayout();
        }

        foreach (UIElement child in list.Children)
        {
            if (child is not Border { Visibility: Visibility.Visible, Child: Panel row } host) continue;
            var texts = row.Children.OfType<TextBlock>().ToList();
            if (texts.Count < 2 || texts[1].Text != label) continue;

            host.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            {
                RoutedEvent = UIElement.MouseLeftButtonUpEvent,
                Source = host,
            });
            return true;
        }

        menu.IsOpen = false;
        return false;
    }
}
