using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LTools.Views.Controls;

namespace LTools.Views;

/// <summary>
/// 通用输入对话框（对应 AHK InputBox）。模态；单行或多行。
/// </summary>
/// <remarks>
/// 多行模式用于「自动化 · 输入文本」要一段文字（多行内容、长文本）的场景：
/// 回车换行、Ctrl+Enter 确定。单行模式保持原来的回车即确定。
/// </remarks>
public partial class InputDialog : Window
{
    /// <summary>结果值（确定时填充）。</summary>
    public string Value { get; private set; } = "";

    /// <summary>用户是否点了确定（关窗 / 取消为 false）。</summary>
    public bool Ok => _ok;

    private bool _ok;

    /// <summary>非模态显示（流程用）：调用方等 <c>Closed</c> 再读 <see cref="Ok"/> / <see cref="Value"/>。</summary>
    private bool _nonModal;

    /// <summary>点确定前的校验：返回非空错误文案时留在对话框并显示在按钮上方。</summary>
    private readonly Func<string, string?>? _validate;

    public InputDialog(string title, string prompt, string defaultValue = "",
        IReadOnlyList<string>? variables = null, bool multiline = false,
        Func<string, string?>? validate = null)
    {
        InitializeComponent();
        Title = title;
        PromptText.Text = prompt;
        _validate = validate;
        // 传入变量时输入框右侧出现「$」按钮（流程里的文本片段可能需要 ${变量}）。
        VariableSource.SetNames(this, variables);
        ValueBox.Text = defaultValue;

        if (multiline)
        {
            Width = 520;
            ValueBox.AcceptsReturn = true;
            ValueBox.TextWrapping = TextWrapping.Wrap;
            ValueBox.VerticalContentAlignment = VerticalAlignment.Top;
            ValueBox.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            ValueBox.MinHeight = 120;
            ValueBox.MaxHeight = 280;
            MultilineHint.Visibility = Visibility.Visible;
            // 多行时 TextBox 自己吃掉 Enter，默认按钮收不到，用 Ctrl+Enter 确定。
            ValueBox.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
                {
                    Ok_Click(this, new RoutedEventArgs());
                    e.Handled = true;
                }
            };
        }

        ValueBox.TextChanged += (_, _) =>
        {
            if (ErrorText.Visibility == Visibility.Visible) ErrorText.Visibility = Visibility.Collapsed;
        };
        Loaded += (_, _) => { ValueBox.Focus(); ValueBox.SelectAll(); };
    }

    /// <summary>
    /// 弹出模态输入框。owner 可空；<paramref name="variables"/> 非空时提供变量插入按钮。
    /// </summary>
    /// <param name="topmost">
    /// 强制置顶：宿主是没有 Owner 的置顶小窗（贴图是 <c>Topmost</c> 且不抢焦点）时，
    /// 不置顶的输入框会被它自己盖住。
    /// </param>
    /// <param name="validate">点确定前校验：返回非空错误文案时留在对话框并显示提示。</param>
    public static (bool ok, string value) Show(Window? owner, string title, string prompt, string defaultValue = "",
        IReadOnlyList<string>? variables = null, bool multiline = false, bool topmost = false,
        Func<string, string?>? validate = null)
    {
        var dlg = new InputDialog(title, prompt, defaultValue, variables, multiline, validate);
        if (owner != null) { dlg.Owner = owner; dlg.Topmost = owner.Topmost; }
        if (topmost) dlg.Topmost = true;

        // 没有宿主（流程 / 托盘）：普通窗口，任务栏有按钮、能切走；靠 WindowFront 抢一次前台。
        // 居中到屏幕（CenterOwner 没 Owner 会落到左上角）。
        dlg.ShowInTaskbar = owner == null;
        WindowSizing.CenterWhenNoOwner(dlg, owner);

        // 模态框在 ShowDialog() 里跑自己的消息循环，调用方补不了「显示之后再提到最前」。
        WindowFront.Attach(dlg);
        ConfirmDialog.ShowDialogTracked(dlg, owner);
        return (dlg._ok, dlg.Value);
    }

    /// <summary>
    /// 非模态弹出（宿主替动作弹窗时用）：不用 <c>ShowDialog</c>，否则 UI 线程被自己的消息循环卡住，
    /// <c>ui.cancel</c> / 停止热键就关不掉它。调用方等 <c>Closed</c> 再读 <see cref="Ok"/> / <see cref="Value"/>。
    /// </summary>
    public static InputDialog ShowNonModal(string title, string prompt, string defaultValue = "",
        bool multiline = false)
    {
        var dlg = new InputDialog(title, prompt, defaultValue, variables: null, multiline: multiline)
        {
            _nonModal = true,
            ShowInTaskbar = true,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
        };

        // 宿主平时不在前台：第一次弹框时 Activate() 会被前台锁压回去，框开在别的程序后面。
        dlg.Show();
        WindowFront.Bring(dlg);
        dlg.Focus();
        return dlg;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        string text = ValueBox.Text;
        if (_validate != null)
        {
            string? error = _validate(text);
            if (!string.IsNullOrEmpty(error))
            {
                ErrorText.Text = error;
                ErrorText.Visibility = Visibility.Visible;
                ValueBox.Focus();
                ValueBox.SelectAll();
                return;
            }
        }
        ErrorText.Visibility = Visibility.Collapsed;
        Value = text;
        _ok = true;
        // 非模态（宿主替动作弹的那个）：Show() 显示的窗口不能设 DialogResult，只能自己关。
        if (_nonModal) Close();
        else DialogResult = true;
    }
}
