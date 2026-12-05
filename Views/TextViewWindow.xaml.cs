using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LTools.Core;
using LTools.Core.Actions;

namespace LTools.Views;

/// <summary>
/// 记事本式的文本窗口：显示一段文本 / 数据，或让用户改完再读回。
/// </summary>
/// <remarks>
/// <para>
/// 由「文本窗口」动作单元（<c>ui.textWindow</c>）经 <see cref="Features.TextWindowService"/> 打开，
/// 动作单元自己负责轮询结果——窗口**不是**模态的，这样流程停止热键仍然有效（模态对话框会卡住 UI 线程）。
/// </para>
/// <para>
/// 显示模式：只读、不抢焦点（<see cref="Window.ShowActivated"/> = false），用户点进来仍能选中复制；
/// 读取模式：可编辑，「确定」或 Ctrl+Enter 返回内容，Esc / 关闭 = 取消。
/// 两种模式的外观差别集中在 <see cref="ApplyModeChrome"/>：标题栏徽标、正文底色、底部按钮。
/// 位置尺寸由服务记住（最大化时存还原后的矩形）。
/// </para>
/// <para>
/// **是一扇普通窗口**：默认不置顶（标题栏图钉可钉，偏好记 <c>ui.json</c>），并在任务栏里有按钮
/// ——无边框窗口若没有任务栏按钮，最小化后 Windows 会把「最小化的窗口」摆在屏幕左下角，
/// 看起来就是露出一条小标题栏（踩过）。所以 <c>ShowInTaskbar</c> 保持 true，别再改回去。
/// </para>
/// </remarks>
public partial class TextViewWindow : Window
{
    private readonly bool _editable;
    private readonly bool _dialog;
    private readonly bool _markdown;
    private readonly CodeLanguage _language;
    private string _baseDirectory = "";
    private readonly Border _modeBadge = new()
    {
        CornerRadius = new CornerRadius(10),
        Padding = new Thickness(8, 2, 8, 2),
        BorderThickness = new Thickness(1),
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly TextBlock _modeGlyph = new()
    {
        FontFamily = new FontFamily("Segoe MDL2 Assets"),
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 0, 5, 0),
    };
    private readonly TextBlock _modeText = new() { VerticalAlignment = VerticalAlignment.Center };
    private string _initial = "";

    /// <summary>窗口是否可编辑（读取模式）。</summary>
    public bool IsEditable => _editable;

    /// <summary>是否把内容渲染成 Markdown（只读显示；底部可切回源码）。</summary>
    public bool IsMarkdown => _markdown;

    /// <summary>读取模式下用户是否点了「确定」。</summary>
    public bool Confirmed { get; private set; }

    /// <summary>窗口是否已经关掉（动作单元轮询它决定何时继续）。</summary>
    public bool IsClosed { get; private set; }

    /// <summary>窗口里的当前内容；只能在 UI 线程读。</summary>
    public string Text => Body.Text;

    /// <summary>读取模式下内容是否被改过（与打开 / 最后一次设置的内容比较）。</summary>
    public bool Changed => Body.Text != _initial;

    /// <summary>用户点了标题栏图钉（true = 现在置顶）。服务据此记住偏好（<c>ui.json</c> 的 <c>TextWindowTopmost</c>）。</summary>
    public event EventHandler<bool>? TopmostChanged;

    /// <summary>按偏好设置 / 取消置顶（服务在打开与复用窗口时调）。</summary>
    public void ApplyTopmost(bool pinned)
    {
        Topmost = pinned;
        Bar.IsPinned = pinned;
    }

    private void Bar_PinClicked(object? sender, EventArgs e)
    {
        ApplyTopmost(!Topmost);
        TopmostChanged?.Invoke(this, Topmost);
    }

    public TextViewWindow(string title, string text, bool editable, bool monospace, bool wrap, bool activate,
        CodeLanguage language = CodeLanguage.text, bool dialog = false, bool markdown = false,
        string baseDirectory = "")
    {
        InitializeComponent();

        Title = string.IsNullOrWhiteSpace(title) ? (editable ? "输入文本" : "文本窗口") : title.Trim();
        _editable = editable;
        _dialog = dialog;
        _markdown = markdown && !editable;
        _language = language;
        _baseDirectory = BaseDir(baseDirectory);
        ShowActivated = activate;

        Body.Monospace = monospace || CodeLanguages.IsCode(language);
        Body.SyntaxLanguage = language;
        Body.WordWrap = wrap;
        WrapCheck.IsChecked = wrap;

        // Markdown 只在「显示」模式下渲染；读取模式仍是源码编辑器。
        Body.Visibility = _markdown ? Visibility.Collapsed : Visibility.Visible;
        MarkdownView.Visibility = _markdown ? Visibility.Visible : Visibility.Collapsed;
        SourceCheck.Visibility = _markdown ? Visibility.Visible : Visibility.Collapsed;
        WrapCheck.Visibility = _markdown ? Visibility.Collapsed : Visibility.Visible;

        // 标题栏徽标：图标 + 文字 + 底色三重区分，不只靠颜色。
        var badgeContent = new StackPanel { Orientation = Orientation.Horizontal };
        badgeContent.Children.Add(_modeGlyph);
        badgeContent.Children.Add(_modeText);
        _modeBadge.Child = badgeContent;
        Bar.ExtraContent = _modeBadge;
        Bar.IsPinned = Topmost;

        // 读取模式才给按钮；显示模式只有「关闭」（标题栏关闭按钮与 Esc 也行）。
        Body.IsReadOnly = !editable;
        ApplyModeChrome(editable);

        SetContent(text);
        Body.TextChanged += (_, _) => UpdateStats();
        UpdateStats();

        Loaded += (_, _) =>
        {
            if (!editable) return;
            Body.FocusEditor();
            Body.CaretIndex = Body.Text.Length;
            Body.ScrollToEnd();
        };
        Closed += (_, _) => IsClosed = true;
        PreviewKeyDown += OnPreviewKeyDown;
    }

    /// <summary>替换窗口内容（同一个 key 复用窗口时用；给 <paramref name="baseDirectory"/> 就换图片解析根）。</summary>
    public void SetContent(string text, string? baseDirectory = null)
    {
        if (baseDirectory != null) _baseDirectory = BaseDir(baseDirectory);
        Body.Text = text ?? "";
        _initial = Body.Text;
        Body.CaretIndex = 0;
        Body.ScrollToHome();
        UpdateStats();
        RenderMarkdown();
    }

    /// <summary>把一段内容接在末尾（显示模式的「追加」）。</summary>
    public void AppendContent(string text, string? baseDirectory = null)
    {
        if (string.IsNullOrEmpty(text)) return;
        if (baseDirectory != null) _baseDirectory = BaseDir(baseDirectory);
        string current = Body.Text;
        if (current.Length > 0 && !current.EndsWith('\n')) current += "\n";
        Body.Text = current + text;
        Body.CaretIndex = Body.Text.Length;
        Body.ScrollToEnd();
        UpdateStats();
        RenderMarkdown();
    }

    /// <summary>把源码渲染成只读文档；Markdown 模式下内容 / 追加 / 切回预览时调用。</summary>
    private void RenderMarkdown()
    {
        if (!_markdown) return;
        MarkdownView.Document = MarkdownRender.Build(Body.Text, _baseDirectory, this);
    }

    /// <summary>图片相对路径的缺省根：调用方没给就退数据根，别落到进程当前目录。</summary>
    private static string BaseDir(string? path) =>
        string.IsNullOrWhiteSpace(path) ? AppPaths.DataRoot : path;

    /// <summary>
    /// 给动作编辑器的参数开一扇「编辑文本」窗口：模态、居中于编辑器，确定回填 / 取消丢弃。
    /// 图标 / 语言 / 位置都按参数本身来。
    /// </summary>
    public static TextViewWindow ForEditor(Window? owner, string title, string text, CodeLanguage language) =>
        new(title, text, editable: true, monospace: CodeLanguages.IsCode(language),
            wrap: true, activate: true, language: language, dialog: true)
        {
            Owner = owner,
            WindowStartupLocation = owner == null
                ? WindowStartupLocation.CenterScreen
                : WindowStartupLocation.CenterOwner,
        };

    /// <summary>模态显示；确定返回新文本，取消 / 关闭返回 null。</summary>
    public string? ShowEditorDialog() => _dialog && ShowDialog() == true ? Text : null;

    /// <summary>读取模式：拿当前内容并关窗（<see cref="Confirmed"/> 由调用方决定）。</summary>
    public void CloseWithResult(bool confirmed)
    {
        Confirmed = confirmed && _editable;

        if (_dialog)
        {
            try
            {
                DialogResult = Confirmed;
                return;
            }
            catch (InvalidOperationException)
            {
                // 不是模态打开（调试 / 冒烟）：退回普通关窗。
            }
        }

        Close();
    }

    private void UpdateStats()
    {
        string text = Body.Text ?? "";
        int lines = text.Length == 0 ? 1 : 1;
        foreach (char c in text) if (c == '\n') lines++;
        string language = _markdown
            ? "Markdown · "
            : _language == CodeLanguage.text ? "" : CodeLanguages.NameOf(_language) + " · ";
        StatsText.Text = $"{language}{lines} 行 · {text.Length} 字";
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseWithResult(false);
            return;
        }

        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) != 0 && _editable)
        {
            e.Handled = true;
            CloseWithResult(true);
        }
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => CloseWithResult(true);

    private void Cancel_Click(object sender, RoutedEventArgs e) => CloseWithResult(false);

    private void Close_Click(object sender, RoutedEventArgs e) => CloseWithResult(false);

    /// <summary>
    /// 只读 / 可编辑两套外观：标题栏徽标（图标 + 文字 + 底色）、正文底色、鼠标光标、底部按钮。
    /// 形状与文字都不同，不只靠颜色——本主题是灰阶，单靠颜色对比不牢。
    /// </summary>
    private void ApplyModeChrome(bool editable)
    {
        var fontSize = (double)FindResource("FontSizeSecondary");
        _modeGlyph.FontSize = fontSize;
        _modeText.FontSize = fontSize;

        _modeBadge.Background = (Brush)FindResource(editable ? "AccentBrush" : "SurfaceAltBrush");
        _modeBadge.BorderBrush = (Brush)FindResource(editable ? "AccentBrush" : "BorderBrush");
        var foreground = (Brush)FindResource(editable ? "BgBrush" : "SecondaryTextBrush");
        _modeGlyph.Foreground = foreground;
        _modeText.Foreground = foreground;
        _modeGlyph.Text = editable ? "\uE70F" : "\uE72E";   // 铅笔 / 锁
        _modeText.Text = editable ? "可编辑" : "只读";
        _modeBadge.ToolTip = editable
            ? "可以改：点「确定」或 Ctrl+Enter 把内容交回流程，Esc 取消"
            : "只能看：可以全选复制，但改不了内容；Esc 或「关闭」关掉";

        // 只读偏灰、不给闪烁插入符：一眼看出不是输入框（但仍能选中复制）。
        // 鼠标两种模式都给 I 形——正文是可选中的文本，箭头会让人以为选不了；
        // 两种模式靠徽标 / 底色 / 按钮区分已经够了。
        // Markdown 渲染用白底：代码块 / 引用块本身就是浅灰（SurfaceAlt），灰底会糊在一起。
        BodyHost.Background = (Brush)FindResource(editable || _markdown ? "SurfaceBrush" : "SurfaceAltBrush");
        Body.Cursor = Cursors.IBeam;

        OkBtn.Visibility = editable ? Visibility.Visible : Visibility.Collapsed;
        CancelBtn.Visibility = editable ? Visibility.Visible : Visibility.Collapsed;
        CloseBtn.Visibility = editable ? Visibility.Collapsed : Visibility.Visible;
    }

    private void WrapCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (Body == null) return;   // XAML 初始化期间 IsChecked 先于 Body 赋值
        Body.WordWrap = WrapCheck.IsChecked == true;
    }

    /// <summary>Markdown 窗口在「渲染 / 源码」之间切换；切回渲染时重排一次。</summary>
    private void SourceCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (Body == null || MarkdownView == null) return;

        bool source = _markdown && SourceCheck.IsChecked == true;
        Body.Visibility = source ? Visibility.Visible : Visibility.Collapsed;
        MarkdownView.Visibility = source ? Visibility.Collapsed : Visibility.Visible;
        WrapCheck.Visibility = source ? Visibility.Visible : Visibility.Collapsed;
        if (!source) RenderMarkdown();
    }
}
