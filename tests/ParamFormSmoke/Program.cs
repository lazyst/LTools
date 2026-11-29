using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Views;

namespace ParamFormSmoke;

/// <summary>
/// 参数表单冒烟：「内联取值」移除之后，值只剩两态（字面量 / 变量），
/// 「▾ 来源」弹层里不能再出现与它相关的行。
/// </summary>
internal static class Program
{
    private static int _pass, _fail;

    [STAThread]
    private static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/LTools;component/Themes/Modern.xaml", UriKind.Absolute),
        });

        try
        {
            Run();
        }
        catch (Exception ex)
        {
            Fail("冒烟本身抛异常：" + ex);
        }

        app.Shutdown();
        Console.WriteLine();
        Console.WriteLine($"通过 {_pass} · 失败 {_fail}");
        return _fail == 0 ? 0 : 1;
    }

    private static void Run()
    {
        Step step = new() { Unit = "file.openFile" };
        step.In["path"] = StepArg.FromText("C:\\a.txt");

        var dialog = new StepEditorDialog(step);
        dialog.Show();
        dialog.UpdateLayout();

        var field = FindFirst<ValueField>(dialog);
        Check(field != null, "表单里应有参数字段");
        if (field == null) return;

        // ——— 值两态：变量 / 字面量 ———
        field.Value = StepArg.FromVar("who");
        Check(field.Value.Kind == StepArgKind.variable && field.Value.VariablePath == "who",
            "变量引用读回原样");
        Check(field.LiteralText == "${who}", "变量在输入框里显示成 ${who}");

        field.Value = StepArg.FromText("hello");
        Check(field.Value.Kind == StepArgKind.literal && field.Value.Literal.AsText() == "hello",
            "字面量读回原样");

        // ——— ▾ 来源弹层：不该再有「取值动作单元」那一页 ———
        var source = (Button?)typeof(ValueField)
            .GetField("SourceButton", Any)?.GetValue(field);
        var menu = (System.Windows.Controls.Primitives.Popup?)typeof(ValueField)
            .GetField("Menu", Any)?.GetValue(field);
        var list = (Panel?)typeof(ValueField)
            .GetField("MenuList", Any)?.GetValue(field);
        Check(source != null && menu != null && list != null, "弹层与入口齐全");
        if (source == null || menu == null || list == null) return;

        source.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        dialog.UpdateLayout();

        Check(menu.IsOpen, "点 ▾ 应打开弹层");
        var labels = LabelsOf(list);
        Check(labels.Count >= 2, $"弹层里应有条目（实际 {labels.Count} 条：{string.Join(" / ", labels)}）");
        Check(labels.Contains("文件…"), "文件参数给「文件…」入口");
        Check(labels.Contains("清空"), "给「清空」入口");
        Check(!labels.Contains("取值动作单元…"), "不再有「取值动作单元…」入口");
        Check(!labels.Contains("改参数…"), "不再有「改参数…」");
        Check(!labels.Contains("切回文本"), "不再有「切回文本」");

        menu.IsOpen = false;
        dialog.Close();

        // ——— 条件表单：右值行按比较方式收起，构造不抛 ———
        Step cond = new() { Unit = "flow.if" };
        cond.In["left"] = StepArg.FromVar("x");
        cond.In["op"] = StepArg.FromText("isEmpty");
        var condDialog = new StepEditorDialog(cond);
        condDialog.Show();
        condDialog.UpdateLayout();
        var fields = FindAll<ValueField>(condDialog);
        Check(fields.Count > 0, "条件表单也建得出来");
        Check(fields.All(f => f.Value.Kind != StepArgKind.variable
                             || f.Value.VariablePath == "x"), "参数读回不串值");
        condDialog.Close();

        DrawerSection();
    }

    /// <summary>参数抽屉：开一步、改完保存 → 写回原位并收起（内联层删掉之后只剩一层）。</summary>
    private static void DrawerSection()
    {
        var program = new ActionProgram { Name = "抽屉冒烟" };
        program.Steps.Add(new Step { Unit = "flow.delay", In = { ["ms"] = StepArg.FromNumber(100) } });
        program.Steps.Add(new Step { Unit = "flow.delay", In = { ["ms"] = StepArg.FromNumber(200) } });

        var dto = new ActionDto { Name = "抽屉冒烟", Program = program };
        var editor = new ActionEditorWindow("冒烟", dto);
        editor.Show();
        editor.UpdateLayout();

        Call(editor, "OpenRootEdit", program.Steps[0], program.Steps, 0);
        editor.UpdateLayout();

        var host = (ContentControl?)Field(editor, "DrawerHost");
        var right = (ColumnDefinition?)Field(editor, "RightColumn");
        var page = (FrameworkElement?)Field(editor, "ParamsPage");
        Check(host?.Content is StepFormView, "抽屉里放的是 StepFormView");
        Check(right != null && Math.Abs(right.Width.Value - 440) < 0.5,
            $"抽屉打开时右栏 440（实际 {right?.Width.Value}）");
        Check(page?.Visibility == Visibility.Visible, "右栏切到「参数」页");

        object? frame = Field(editor, "_frame");
        Check(frame != null, "抽屉里有正在编辑的那一步");
        if (frame != null) Call(editor, "ApplyFrame", frame, true);
        editor.UpdateLayout();

        Check(program.Steps.Count == 2, "保存后步骤数不变");
        Check(host?.Content == null, "保存后抽屉收起");
        Check(right != null && Math.Abs(right.Width.Value - 360) < 0.5,
            $"收起后右栏回 360（实际 {right?.Width.Value}）");

        editor.GetType()
            .GetField("_saved", Any)?.SetValue(editor, true);   // 关窗不再问「要不要保存」
        editor.Close();
    }

    private static object? Field(object target, string name) =>
        target.GetType().GetField(name, Any)?.GetValue(target);

    private static void Call(object target, string name, params object?[] args) =>
        target.GetType()
            .GetMethod(name, Any)?
            .Invoke(target, args);

    private const System.Reflection.BindingFlags Any =
        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
        | System.Reflection.BindingFlags.Instance;

    /// <summary>弹层里的行标题（每个条目是一行 Grid：图标 + 标题 [+ 副标题]）。</summary>
    private static List<string> LabelsOf(Panel list)
    {
        var labels = new List<string>();
        foreach (UIElement child in list.Children)
        {
            if (child is not Border { Child: Panel row }) continue;
            var texts = row.Children.OfType<TextBlock>().ToList();
            if (texts.Count >= 2) labels.Add(texts[1].Text);
        }

        return labels;
    }

    private static T? FindFirst<T>(DependencyObject root) where T : DependencyObject =>
        FindAll<T>(root).FirstOrDefault();

    private static List<T> FindAll<T>(DependencyObject root) where T : DependencyObject
    {
        var found = new List<T>();
        Walk(root, found);
        return found;

        static void Walk(DependencyObject node, List<T> found)
        {
            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(node, i);
                if (child is T hit) found.Add(hit);
                Walk(child, found);
            }
        }
    }

    private static void Check(bool ok, string what)
    {
        if (ok)
        {
            _pass++;
            Console.WriteLine("  ok   " + what);
            return;
        }

        Fail(what);
    }

    private static void Fail(string what)
    {
        _fail++;
        Console.WriteLine("  FAIL " + what);
    }
}
