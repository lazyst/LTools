using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using LTools.Views;
using LTools.Views.Controls;

namespace ParamFormSmoke;

internal static partial class Program
{
    private const uint MouseEventLeftDown = 0x0002;
    private const uint MouseEventLeftUp = 0x0004;

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out CursorPoint point);

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint flags, uint dx, uint dy, uint data, IntPtr extra);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorPoint
    {
        public int X;
        public int Y;
    }

    /// <summary>
    /// 全局输入框点击定位：真实鼠标点 Padding / 输入框内各位置，CaretIndex 必须跟着点击位置走；
    /// 同时守住占位、清除 ×、可编辑 ComboBox、多行、VariableTextBox 与窄搜索框。
    /// </summary>
    private static void TextBoxCaretSection()
    {
        Type? caret = typeof(ActionEditorWindow).Assembly.GetType("LTools.Views.Controls.TextBoxCaret");
        Check(caret != null, "找到全局输入框点击定位入口（TextBoxCaret）");
        if (caret == null) return;
        CallStatic(caret, "Register");

        var plain = new TextBox
        {
            Width = 300, Height = 32, Text = "abcdefghijklmnop",
            Margin = new Thickness(0, 0, 0, 10),
        };
        var narrow = new TextBox
        {
            Width = 153, Height = 30, Padding = new Thickness(8, 3, 8, 3), Text = "abcdefghij",
            Margin = new Thickness(0, 0, 0, 10),
        };
        var emptyBox = new TextBox
        {
            Width = 240, Height = 30, Text = "",
            Margin = new Thickness(0, 0, 0, 10),
        };
        TextBoxPlaceholder.SetText(emptyBox, "搜索设置");
        var clearBox = new TextBox
        {
            Width = 200, Height = 32, Text = "clear me",
            Margin = new Thickness(0, 0, 0, 10),
        };
        var multiline = new TextBox
        {
            Width = 280, Height = 96, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            Text = "alpha beta\ngamma delta\nomega",
            Margin = new Thickness(0, 0, 0, 10),
        };
        var variable = new VariableTextBox
        {
            Width = 260, Height = 32, Text = "abcdefghij",
            Margin = new Thickness(0, 0, 0, 10),
        };
        VariableSource.SetNames(variable, new[] { "who", "n" });
        var combo = new ComboBox
        {
            Width = 220, Height = 32, IsEditable = true,
            Margin = new Thickness(0, 0, 0, 10),
        };
        combo.Items.Add("alpha");
        combo.Items.Add("beta");
        combo.Text = "abcdefghij";

        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(plain);
        panel.Children.Add(narrow);
        panel.Children.Add(emptyBox);
        panel.Children.Add(clearBox);
        panel.Children.Add(multiline);
        panel.Children.Add(variable);
        panel.Children.Add(combo);

        var window = new Window
        {
            Title = "TextBoxCaretSmoke",
            Width = 380,
            Height = 430,
            Left = 120,
            Top = 60,
            WindowStartupLocation = WindowStartupLocation.Manual,
            ShowInTaskbar = false,
            Topmost = true,
            Background = Brushes.White,
            Content = panel,
        };

        GetCursorPos(out CursorPoint origin);
        try
        {
            window.Show();
            window.Activate();
            window.UpdateLayout();
            SetForegroundWindow(new WindowInteropHelper(window).Handle);
            PumpFor(window, 180);
            window.UpdateLayout();
            PumpFor(window, 80);

            // ——— 普通宽框：左内边距 / 1/4 / 正中短文本末尾 / 靠右 / 右内边距 ———
            plain.CaretIndex = plain.Text.Length;
            ClickIn(window, plain, new Point(3, plain.ActualHeight / 2));
            Check(plain.IsKeyboardFocusWithin && plain.CaretIndex == 0,
                $"宽框点左内边距：光标从末尾移到开头（实际 {plain.CaretIndex}，焦点={plain.IsKeyboardFocusWithin}）");

            plain.CaretIndex = 0;
            Point quarter = new(plain.ActualWidth * 0.25, plain.ActualHeight / 2);
            ClickIn(window, plain, quarter);
            int expectQuarter = ExpectedCaret(plain, quarter);
            Check(plain.CaretIndex == expectQuarter && plain.CaretIndex > 0 && plain.CaretIndex < plain.Text.Length,
                $"宽框点 1/4：光标落在中间位置（实际 {plain.CaretIndex} / 期望 {expectQuarter}）");

            plain.CaretIndex = 0;
            Point center = new(plain.ActualWidth * 0.5, plain.ActualHeight / 2);
            ClickIn(window, plain, center);
            Check(plain.CaretIndex == plain.Text.Length,
                $"宽框正中间点短文本：光标到内容末尾而不是开头（实际 {plain.CaretIndex} / 长度 {plain.Text.Length}）");

            plain.CaretIndex = 0;
            Point right = new(plain.ActualWidth * 0.75, plain.ActualHeight / 2);
            ClickIn(window, plain, right);
            Check(plain.CaretIndex == plain.Text.Length,
                $"宽框靠右点短文本：光标在末尾（实际 {plain.CaretIndex}）");

            plain.CaretIndex = 0;
            Point rightPad = new(plain.ActualWidth - 32, plain.ActualHeight / 2);
            ClickIn(window, plain, rightPad);
            Check(plain.CaretIndex == plain.Text.Length,
                $"宽框点右内边距：光标到末尾（实际 {plain.CaretIndex}）");

            // ——— 窄框（设置搜索栏 153px + 清除 ×）：右侧不再有死区 ———
            narrow.CaretIndex = narrow.Text.Length;
            ClickIn(window, narrow, new Point(3, narrow.ActualHeight / 2));
            Check(narrow.CaretIndex == 0,
                $"窄框点左内边距：光标回到开头（实际 {narrow.CaretIndex}）");

            narrow.CaretIndex = 0;
            Point narrowRightPad = new(narrow.ActualWidth - 30, narrow.ActualHeight / 2);
            ClickIn(window, narrow, narrowRightPad);
            Check(narrow.CaretIndex == narrow.Text.Length,
                $"窄框点右侧（清除 × 左边的内边距）：光标到末尾（实际 {narrow.CaretIndex} / 长度 {narrow.Text.Length}）");

            // ——— 占位空框：占位可见，点击中间聚焦 ———
            emptyBox.ApplyTemplate();
            window.UpdateLayout();
            var placeholder = emptyBox.Template.FindName("PART_Placeholder", emptyBox) as TextBlock;
            Check(placeholder != null && placeholder.Visibility == Visibility.Visible,
                $"空框占位文字可见（{placeholder?.Visibility}）");
            ClickIn(window, emptyBox, new Point(emptyBox.ActualWidth * 0.5, emptyBox.ActualHeight / 2));
            Check(emptyBox.IsKeyboardFocusWithin && emptyBox.CaretIndex == 0,
                $"点占位空框：聚焦且光标在 0（焦点={emptyBox.IsKeyboardFocusWithin} / 光标={emptyBox.CaretIndex}）");

            // ——— 清除 × 仍可点击清空 ———
            clearBox.ApplyTemplate();
            window.UpdateLayout();
            var clear = clearBox.Template.FindName("PART_ClearButton", clearBox) as Button;
            Check(clear != null && clear.Visibility == Visibility.Visible,
                $"清除 × 在有内容时可见（{clear?.Visibility}）");
            if (clear != null)
            {
                ClickIn(window, clear, new Point(clear.ActualWidth / 2, clear.ActualHeight / 2));
                window.UpdateLayout();
                Check(clearBox.Text.Length == 0 && clear.Visibility != Visibility.Visible,
                    $"点清除 ×：文本清空且按钮收起（文本长度 {clearBox.Text.Length} / 可见={clear.Visibility}）");
            }

            // ——— 多行框：第二行内边距的点击按该行定位 ———
            multiline.ApplyTemplate();
            window.UpdateLayout();
            Rect line2 = multiline.GetRectFromCharacterIndex(11);   // "gamma" 的 g
            Check(!line2.IsEmpty, $"多行框能取到第二行字符矩形（{line2}）");
            multiline.CaretIndex = 0;
            Point line2Left = new(3, line2.IsEmpty ? multiline.ActualHeight * 0.4 : line2.Top + line2.Height / 2);
            ClickIn(window, multiline, line2Left);
            int expectLine2 = ExpectedCaret(multiline, line2Left);
            Check(multiline.CaretIndex == expectLine2 && multiline.CaretIndex >= 11,
                $"多行框点第二行左内边距：光标进第二行（实际 {multiline.CaretIndex} / 期望 {expectLine2}）");

            multiline.CaretIndex = 0;
            Point line2Right = new(multiline.ActualWidth - 30,
                line2.IsEmpty ? multiline.ActualHeight * 0.4 : line2.Top + line2.Height / 2);
            ClickIn(window, multiline, line2Right);
            int expectLine2End = ExpectedCaret(multiline, line2Right);
            Check(multiline.CaretIndex == expectLine2End && multiline.CaretIndex == 22,
                $"多行框点第二行右侧：光标到第二行末尾（实际 {multiline.CaretIndex} / 期望 {expectLine2End}）");

            // ——— VariableTextBox：带右侧按钮的输入框同样能点内边距定位 ———
            variable.ApplyTemplate();
            window.UpdateLayout();
            var varButton = variable.Template.FindName("PART_VarButton", variable) as Button;
            Check(varButton != null && varButton.Visibility == Visibility.Visible,
                $"VariableTextBox 变量按钮可见（{varButton?.Visibility}）");
            variable.CaretIndex = variable.Text.Length;
            ClickIn(window, variable, new Point(3, variable.ActualHeight / 2));
            Check(variable.CaretIndex == 0,
                $"VariableTextBox 点左内边距：光标回到开头（实际 {variable.CaretIndex}）");

            // ——— 可编辑 ComboBox：编辑框内点击定位，右箭头仍能打开下拉 ———
            combo.ApplyTemplate();
            window.UpdateLayout();
            var edit = combo.Template.FindName("PART_EditableTextBox", combo) as TextBox;
            Check(edit != null, "可编辑 ComboBox 找到 PART_EditableTextBox");
            if (edit != null)
            {
                // 可编辑 ComboBox 首次聚焦会全选文本（原生行为）：先聚焦清选区，再点编辑框定位。
                edit.Focus();
                edit.Select(0, 0);
                PumpFor(window, 80);
                edit.CaretIndex = 0;
                Point editQuarter = new(edit.ActualWidth * 0.25, edit.ActualHeight / 2);
                ClickIn(window, edit, editQuarter);
                int expectEdit = ExpectedCaret(edit, editQuarter);
                Check(edit.CaretIndex == expectEdit && edit.CaretIndex > 0,
                    $"可编辑 ComboBox 编辑框点 1/4：光标跟随位置（实际 {edit.CaretIndex} / 期望 {expectEdit}）");

                edit.CaretIndex = 0;
                Point editMid = new(edit.ActualWidth * 0.5, edit.ActualHeight / 2);
                ClickIn(window, edit, editMid);
                Check(edit.CaretIndex == edit.Text.Length,
                    $"可编辑 ComboBox 编辑框点中间：光标到末尾（实际 {edit.CaretIndex} / 长度 {edit.Text.Length}）");
            }

            Point arrow = new(combo.ActualWidth - 12, combo.ActualHeight / 2);
            ClickIn(window, combo, arrow);
            PumpFor(window, 120);
            Check(combo.IsDropDownOpen, "可编辑 ComboBox 点右侧箭头仍能打开下拉");
            combo.IsDropDownOpen = false;
            PumpFor(window, 80);
        }
        finally
        {
            window.Close();
            SetCursorPos(origin.X, origin.Y);
        }
    }

    private static void ClickIn(Window window, FrameworkElement target, Point local)
    {
        Point screen = target.PointToScreen(local);
        SetCursorPos((int)Math.Round(screen.X), (int)Math.Round(screen.Y));
        PumpFor(window, 70);
        mouse_event(MouseEventLeftDown, 0, 0, 0, IntPtr.Zero);
        PumpFor(window, 25);
        mouse_event(MouseEventLeftUp, 0, 0, 0, IntPtr.Zero);
        PumpFor(window, 90);
    }

    /// <summary>按字符前后边界算点击位置对应的插入光标（字符左半边放前、右半边 / 之后放后）。</summary>
    private static int ExpectedCaret(TextBox box, Point point)
    {
        int index = box.GetCharacterIndexFromPoint(point, true);
        if (index < 0) return 0;
        string text = box.Text;
        if (index >= text.Length) return text.Length;
        if (text[index] is '\n' or '\r') return index;
        Rect start = box.GetRectFromCharacterIndex(index);
        if (start.IsEmpty) return index;
        Rect end = box.GetRectFromCharacterIndex(index, true);
        double left = start.X;
        double right = end.IsEmpty ? left : end.X;
        if (right < left) (left, right) = (right, left);
        return point.X >= (left + right) / 2 ? Math.Min(text.Length, index + 1) : index;
    }
}
