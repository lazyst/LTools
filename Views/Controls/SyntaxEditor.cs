using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using LTools.Core.Actions;
using LTools.Features.Script;
using LTools.Views;

namespace LTools.Views.Controls;

/// <summary>
/// 长文本框：AvalonEdit + 语法高亮 + 框内按钮（清空 / 格式化 / 在文本编辑器中编辑 / 检查语法）。
/// </summary>
/// <remarks>
/// <para>
/// 按钮放在输入框内部的右侧窄列，和主题自带的清除 × 同一位置逻辑：不压正文，也不占参数行。
/// 「格式化」只在 <see cref="CodeLanguages.CanFormat"/> 为真的语言出现，避免把
/// Python / PowerShell / AHK / HTML 改坏。
/// </para>
/// <para>
/// 编辑结果始终是纯文本：高亮只影响显示，不改变 <see cref="Text"/>。
/// 语法检查不在这里做——宿主接 <see cref="CheckRequested"/>，按动作单元键分流。
/// </para>
/// </remarks>
public sealed class SyntaxEditor : UserControl
{
    private readonly Border _chrome;
    private readonly TextEditor _editor;
    private readonly StackPanel _buttons;
    private readonly Button _clearButton;
    private readonly Button _formatButton;
    private readonly Button _openButton;
    private readonly Button _checkButton;
    private CodeLanguage _language = CodeLanguage.text;
    private bool _showCheck;
    private bool _checkEnabled = true;
    private bool _showClear = true;
    private bool _showOpen = true;
    private bool? _monospace;
    private bool _showLineNumbers = true;

    public SyntaxEditor()
    {
        Focusable = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;

        _chrome = new Border
        {
            Background = Brush("SurfaceBrush", Brushes.White),
            BorderBrush = Brush("BorderBrush", Brushes.Gray),
            BorderThickness = new Thickness(1),
            CornerRadius = Corner("CornerSm"),
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _editor = new TextEditor
        {
            Background = Brushes.Transparent,
            Foreground = Brush("TextBrush", Brushes.Black),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(8, 6, 6, 6),
            FontSize = FontSizeOf("FontSizeSecondary", 13),
            ShowLineNumbers = true,
            WordWrap = true,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        _editor.TextArea.Background = Brushes.Transparent;
        _editor.TextArea.Foreground = Brush("TextBrush", Brushes.Black);
        _editor.TextArea.SelectionBrush = Brush("EditorSelectionBrush", SystemColors.HighlightBrush);
        _editor.TextArea.SelectionForeground = Brush("TextBrush", Brushes.Black);
        _editor.TextArea.SelectionBorder = null;
        _editor.TextArea.Caret.CaretBrush = Brush("TextBrush", Brushes.Black);
        _editor.LineNumbersForeground = Brush("HintTextBrush", Brushes.Gray);
        _editor.Options.ConvertTabsToSpaces = true;
        _editor.Options.IndentationSize = 4;
        // 取词会在本产品窗口里模拟 Ctrl+C：AvalonEdit 默认无选区时复制整行，读选区会误把整行当选中文本；
        // 关掉它，只复制真正的选区（没有选区就返回空）。
        _editor.Options.CutCopyWholeLine = false;
        _editor.Options.EnableHyperlinks = false;
        // AvalonEdit 的「打字时隐藏鼠标指针」走 System.Windows.Forms.Cursor.Hide / Show；发布包必须带
        // System.Windows.Forms.dll，否则鼠标移动 / 输入文字都会抛 FileNotFoundException、被宿主吞掉，
        // 表现为拖选不跟手、打不进字（见 docs/wpf.md）。本产品不需要打字时藏指针，这条仍关掉。
        _editor.Options.HideCursorWhileTyping = false;
        _editor.ContextMenu = BuildMenu();
        _editor.TextChanged += (_, _) =>
        {
            UpdateButtons();
            TextChanged?.Invoke(this, EventArgs.Empty);
        };
        _editor.GotKeyboardFocus += (_, _) =>
            _chrome.BorderBrush = Brush("SecondaryTextBrush", Brushes.Gray);
        _editor.LostKeyboardFocus += (_, _) =>
            _chrome.BorderBrush = Brush("BorderBrush", Brushes.Gray);

        grid.Children.Add(_editor);

        _clearButton = IconButton("✕", "清空", () =>
        {
            Text = "";
            FocusEditor();
        });
        _formatButton = IconButton("≡", "格式化（只改空白 / 缩进，不改语义）", () => Format());
        _openButton = IconButton("⤢", "在文本编辑器中编辑", OpenInTextWindow);
        _checkButton = IconButton("✓", "检查语法（不会执行代码）", () =>
            CheckRequested?.Invoke(this, EventArgs.Empty));

        _buttons = new StackPanel
        {
            Orientation = Orientation.Vertical,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 4, 2, 4),
            Width = 22,
        };
        _buttons.Children.Add(_clearButton);
        _buttons.Children.Add(_formatButton);
        _buttons.Children.Add(_openButton);
        _buttons.Children.Add(_checkButton);
        Grid.SetColumn(_buttons, 1);
        grid.Children.Add(_buttons);

        _chrome.Child = grid;
        Content = _chrome;

        Loaded += (_, _) => ApplyTheme();
        SyntaxLanguage = CodeLanguage.text;
    }

    /// <summary>正文变化（打字、格式化、文本编辑器回填都会触发）。</summary>
    public event EventHandler? TextChanged;

    /// <summary>框内的 ✓ 被点了；宿主自己跑语法检查并显示结果。</summary>
    public event EventHandler? CheckRequested;

    /// <summary>语法；改变时立刻重装高亮与字体。</summary>
    public CodeLanguage SyntaxLanguage
    {
        get => _language;
        set
        {
            _language = value;
            if (_editor == null) return;
            _editor.SyntaxHighlighting = CodeHighlighting.Create(this, value);
            ApplyFont();
            UpdateButtons();
        }
    }

    /// <summary>
    /// 是否显示行号。**与语言无关**：长文本框一律显示（纯文本多行也给），
    /// 语言只决定高亮 / 等宽 / 格式化。默认开。
    /// </summary>
    public bool ShowLineNumbers
    {
        get => _showLineNumbers;
        set
        {
            _showLineNumbers = value;
            _editor.ShowLineNumbers = value;
        }
    }

    /// <summary>
    /// 正文与行号栏的字号（DIP）。AvalonEdit 会按新字号重算行高 / 行号栏宽度与滚动范围；
    /// 默认跟主题（<c>FontSizeSecondary</c>），脚本动作窗口按设置改成 12–20。
    /// </summary>
    public double EditorFontSize
    {
        get => _editor.FontSize;
        set
        {
            double size = Math.Clamp(value, 8, 40);
            if (Math.Abs(_editor.FontSize - size) < 0.01) return;
            _editor.FontSize = size;
        }
    }

    public string Text
    {
        get => _editor.Text;
        set
        {
            string text = value ?? "";
            if (string.Equals(_editor.Text, text, StringComparison.Ordinal)) return;
            _editor.Text = text;
        }
    }

    public bool IsReadOnly
    {
        get => _editor.IsReadOnly;
        set
        {
            _editor.IsReadOnly = value;
            UpdateButtons();
        }
    }

    public bool WordWrap
    {
        get => _editor.WordWrap;
        set
        {
            _editor.WordWrap = value;
            _editor.HorizontalScrollBarVisibility =
                value ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        }
    }

    /// <summary>false = 不画自己的边框 / 底色（文本编辑器已有外框时用）。</summary>
    public bool ShowChrome
    {
        get => _chrome.BorderThickness.Left > 0;
        set
        {
            _chrome.BorderThickness = new Thickness(value ? 1 : 0);
            _chrome.Background = value ? Brush("SurfaceBrush", Brushes.White) : Brushes.Transparent;
            _chrome.CornerRadius = value ? Corner("CornerSm") : new CornerRadius(0);
        }
    }

    /// <summary>true / false 强制等宽或界面字体；null = 代码用等宽、纯文本用界面字体。</summary>
    public bool? Monospace
    {
        get => _monospace;
        set
        {
            _monospace = value;
            ApplyFont();
        }
    }

    /// <summary>框内是否显示 ✓（宿主有语法检查器时打开）。</summary>
    public bool ShowCheck
    {
        get => _showCheck;
        set
        {
            _showCheck = value;
            UpdateButtons();
        }
    }

    /// <summary>检查进行中时禁用 ✓，避免连点。</summary>
    public bool IsCheckEnabled
    {
        get => _checkEnabled;
        set
        {
            _checkEnabled = value;
            _checkButton.IsEnabled = value;
        }
    }

    /// <summary>框内有内容时是否显示清除 ×。</summary>
    public bool ShowClear
    {
        get => _showClear;
        set
        {
            _showClear = value;
            UpdateButtons();
        }
    }

    /// <summary>是否显示「在文本编辑器中编辑」。</summary>
    public bool ShowOpen
    {
        get => _showOpen;
        set
        {
            _showOpen = value;
            UpdateButtons();
        }
    }

    /// <summary>打开文本编辑器时用的标题。</summary>
    public string EditorTitle { get; set; } = "";

    public int CaretIndex
    {
        get => _editor.CaretOffset;
        set => _editor.CaretOffset = Math.Clamp(value, 0, _editor.Text.Length);
    }

    public int SelectionStart => _editor.SelectionStart;

    public int SelectionLength => _editor.SelectionLength;

    public bool EditorHasFocus => _editor.IsKeyboardFocusWithin;

    /// <summary>底层的 AvalonEdit 编辑器（只给同一程序集里的宿主做查找 / 缩放 / 自动配对等增强）。</summary>
    internal TextEditor Editor => _editor;

    /// <summary>
    /// 嵌入式长文本框（宿主设了有限 <see cref="FrameworkElement.MaxHeight"/>）按内容自然高度量，
    /// 再夹在 MinHeight 与 MaxHeight 之间：AvalonEdit 的模板在受限高度下会拉伸填满，短内容也会被撑到上限。
    /// 没设 MaxHeight（填满可用区域的编辑器：文本编辑器 / 源码视图 / 独立脚本窗口）保持默认拉伸。
    /// </summary>
    protected override Size MeasureOverride(Size constraint)
    {
        if (double.IsInfinity(MaxHeight))
            return base.MeasureOverride(constraint);

        Size desired = base.MeasureOverride(new Size(constraint.Width, double.PositiveInfinity));
        double cap = double.IsInfinity(constraint.Height) ? MaxHeight : Math.Min(MaxHeight, constraint.Height);
        double height = Math.Clamp(desired.Height, MinHeight, Math.Max(MinHeight, cap));
        // 再按夹好的高度量一次：让内部的 Grid / ScrollViewer 收到有限高度，长内容才会在框内滚。
        Size fitted = base.MeasureOverride(new Size(constraint.Width, height));
        return new Size(fitted.Width, height);
    }

    public void FocusEditor() => _editor.Focus();

    public void SelectAll() => _editor.SelectAll();

    public void ScrollToEnd() => _editor.ScrollToEnd();

    public void ScrollToHome() => _editor.ScrollToHome();

    /// <summary>换正文并把光标放好（插入变量 / 选择器回填用）。</summary>
    public void SetText(string text, int caret)
    {
        Text = text;
        CaretIndex = caret;
    }

    /// <summary>执行格式化；语法错误时弹一句说明，原文本保持不变。</summary>
    public bool Format()
    {
        if (!CodeFormatting.TryFormat(_language, Text, out string formatted, out string error))
        {
            ConfirmDialog.Info(Window.GetWindow(this), "格式化", error);
            return false;
        }

        if (!string.Equals(formatted, Text, StringComparison.Ordinal))
        {
            int caret = CaretIndex;
            Text = formatted;
            CaretIndex = Math.Min(caret, formatted.Length);
            FocusEditor();
        }

        return true;
    }

    /// <summary>打开文本编辑器编辑；确定回填，取消不动。</summary>
    public void OpenInTextWindow()
    {
        TextViewWindow? window = TextViewWindow.ForEditor(
            Window.GetWindow(this),
            string.IsNullOrWhiteSpace(EditorTitle)
                ? "编辑 " + CodeLanguages.NameOf(_language)
                : EditorTitle,
            Text,
            _language);
        if (window == null) return;

        string? edited = window.ShowEditorDialog();
        if (edited == null) return;

        Text = edited;
        FocusEditor();
    }

    // ============ 内部 ============

    private void UpdateButtons()
    {
        bool editable = !IsReadOnly;
        _clearButton.Visibility = ShowClear && editable && Text.Length > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        _formatButton.Visibility = editable && CodeLanguages.CanFormat(_language)
            ? Visibility.Visible
            : Visibility.Collapsed;
        _openButton.Visibility = ShowOpen ? Visibility.Visible : Visibility.Collapsed;
        _checkButton.Visibility = _showCheck ? Visibility.Visible : Visibility.Collapsed;

        bool any = _clearButton.Visibility == Visibility.Visible
                   || _formatButton.Visibility == Visibility.Visible
                   || _openButton.Visibility == Visibility.Visible
                   || _checkButton.Visibility == Visibility.Visible;
        _buttons.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ApplyFont()
    {
        bool mono = _monospace ?? CodeLanguages.IsCode(_language);
        _editor.FontFamily = mono
            ? Font("MonoFont", new FontFamily("Consolas"))
            : Font("UiFont", new FontFamily("Segoe UI"));
    }

    /// <summary>挂到视觉树后重新取一次主题色（构造时控件还没进树，资源可能取不到）。</summary>
    private void ApplyTheme()
    {
        Brush text = Brush("TextBrush", Brushes.Black);
        _editor.Foreground = text;
        _editor.TextArea.Foreground = text;
        _editor.TextArea.SelectionBrush = Brush("EditorSelectionBrush", SystemColors.HighlightBrush);
        _editor.TextArea.SelectionForeground = text;
        _editor.TextArea.Caret.CaretBrush = text;
        _editor.LineNumbersForeground = Brush("HintTextBrush", Brushes.Gray);
        _editor.SyntaxHighlighting = CodeHighlighting.Create(this, _language);

        bool chrome = _chrome.BorderThickness.Left > 0;
        _chrome.Background = chrome ? Brush("SurfaceBrush", Brushes.White) : Brushes.Transparent;
        _chrome.BorderBrush = Brush("BorderBrush", Brushes.Gray);
    }

    private Button IconButton(string glyph, string tip, Action click)
    {
        var button = new Button
        {
            Content = glyph,
            ToolTip = tip,
            Width = 20,
            Height = 20,
            Padding = new Thickness(0),
            Margin = new Thickness(0, 0, 0, 2),
            Focusable = false,
            FontSize = 12,
            FontFamily = new FontFamily("Segoe UI Symbol"),
            Style = RowButtonStyle(),
        };

        // 主题的清除按钮样式自带 TextBoxClear 命令；这里换成自己的点击语义。
        button.Command = null;
        button.CommandParameter = null;
        button.Click += (_, _) => click();
        return button;
    }

    private Style RowButtonStyle()
    {
        var style = new Style(typeof(Button), TryFindResource("TextBoxClearButton") as Style);
        style.Setters.Add(new Setter(FontFamilyProperty, new FontFamily("Segoe UI Symbol")));
        style.Setters.Add(new Setter(FontSizeProperty, 12.0));
        style.Setters.Add(new Setter(WidthProperty, 20.0));
        style.Setters.Add(new Setter(HeightProperty, 20.0));
        return style;
    }

    private ContextMenu BuildMenu()
    {
        var menu = new ContextMenu();
        menu.Items.Add(Item("撤销", ApplicationCommands.Undo));
        menu.Items.Add(Item("重做", ApplicationCommands.Redo));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("剪切", ApplicationCommands.Cut));
        menu.Items.Add(Item("复制", ApplicationCommands.Copy));
        menu.Items.Add(Item("粘贴", ApplicationCommands.Paste));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("全选", ApplicationCommands.SelectAll));
        return menu;
    }

    private static MenuItem Item(string header, ICommand command) =>
        new() { Header = header, Command = command };

    private Brush Brush(string key, Brush fallback) =>
        TryFindResource(key) as Brush ?? fallback;

    private FontFamily Font(string key, FontFamily fallback) =>
        TryFindResource(key) as FontFamily ?? fallback;

    private double FontSizeOf(string key, double fallback) =>
        TryFindResource(key) is double size ? size : fallback;

    private CornerRadius Corner(string key) =>
        TryFindResource(key) is CornerRadius radius ? radius : new CornerRadius(3);
}
